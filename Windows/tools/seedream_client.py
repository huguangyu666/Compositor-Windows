#!/usr/bin/env python3
"""Kie.ai Seedream 5.5 + File Upload client (text-to-image, image-to-image, layer-decomposition)."""

from __future__ import annotations

import argparse
import base64
import http.client
import json
import mimetypes
import os
import ssl
import sys
import time
import urllib.error
import urllib.parse
import urllib.request
from pathlib import Path
from typing import Any, Callable, TypeVar

API_BASE = "https://api.kie.ai"
UPLOAD_BASE = "https://kieai.redpandaai.co"

LAYER_MODEL = "seedream/5-5-layer-decomposition"

# Transient transport failures worth retrying: 4 attempts total, 1s / 2s / 4s backoff.
RETRYABLE_ERRORS: tuple[type[BaseException], ...] = (
    ssl.SSLError,
    urllib.error.URLError,
    TimeoutError,
    ConnectionError,
    http.client.HTTPException,
)
RETRY_DELAYS: tuple[float, ...] = (1.0, 2.0, 4.0)

T = TypeVar("T")


def _retry_call(
    op: Callable[[], T],
    delays: tuple[float, ...] = RETRY_DELAYS,
    sleeper: Callable[[float], Any] | None = None,
) -> T:
    """Run op, retrying transient TLS/socket failures with exponential backoff.

    HTTPError is deliberately re-raised untouched (it is a URLError subclass but a
    definitive server answer, not a transient transport hiccup).
    """
    sleep = sleeper or time.sleep
    last: BaseException | None = None
    for attempt in range(len(delays) + 1):
        if attempt:
            sleep(delays[attempt - 1])
        try:
            return op()
        except urllib.error.HTTPError:
            raise
        except RETRYABLE_ERRORS as err:
            last = err
    if last is None:
        raise RuntimeError("retry wrapper exited without producing a result")
    raise last


def get_api_key(explicit: str | None = None) -> str:
    if explicit and explicit.strip():
        return explicit.strip()
    env_key = (os.environ.get("KIE_API_KEY") or "").strip()
    if env_key:
        return env_key
    key_file = Path.home() / ".dsh" / "kie.key"
    if key_file.is_file():
        file_key = key_file.read_text(encoding="utf-8").strip()
        if file_key:
            return file_key
    raise RuntimeError("Missing Kie API key: set KIE_API_KEY, save ~/.dsh/kie.key, or pass --api-key.")


def http_json(method: str, url: str, key: str, payload: dict[str, Any] | None = None, timeout: int = 60) -> dict[str, Any]:
    headers = {
        "Authorization": f"Bearer {key}",
        "Accept": "application/json",
    }
    data = None
    if payload is not None:
        headers["Content-Type"] = "application/json"
        data = json.dumps(payload).encode("utf-8")

    def _fetch() -> dict[str, Any]:
        req = urllib.request.Request(url, data=data, headers=headers, method=method)
        try:
            with urllib.request.urlopen(req, timeout=timeout) as resp:
                return json.loads(resp.read().decode("utf-8"))
        except urllib.error.HTTPError as err:
            body = err.read().decode("utf-8", errors="replace")
            raise RuntimeError(f"Kie HTTP {err.code} on {url}: {body}") from err

    return _retry_call(_fetch)


def download_result(url: str, target: Path, timeout: int = 120) -> Path:
    """Download one result image, retrying transient TLS/connection failures."""
    def _fetch() -> bytes:
        req = urllib.request.Request(url, headers={"User-Agent": "Compositor-Seedream/1.0"})
        with urllib.request.urlopen(req, timeout=timeout) as resp:
            return resp.read()

    data = _retry_call(_fetch)
    target.parent.mkdir(parents=True, exist_ok=True)
    target.write_bytes(data)
    return target


def query_credit(key: str) -> float | None:
    res = http_json("GET", f"{API_BASE}/api/v1/chat/credit", key)
    if res.get("code") == 200:
        return float(res["data"])
    return None


def safe_credit(key: str) -> float | None:
    try:
        return query_credit(key)
    except Exception as exc:  # balance lookup must never discard finished work
        print(f"[seedream] credit lookup failed: {exc}", file=sys.stderr)
        return None


def upload_local_file(file_path: Path, key: str, upload_path: str = "images/compositor-refs") -> str:
    mime, _ = mimetypes.guess_type(str(file_path))
    mime = mime or "image/png"
    encoded = base64.b64encode(file_path.read_bytes()).decode("ascii")
    res = http_json("POST", f"{UPLOAD_BASE}/api/file-base64-upload", key, {
        "base64Data": f"data:{mime};base64,{encoded}",
        "uploadPath": upload_path,
        "fileName": file_path.name,
    }, timeout=120)
    if not res.get("success") and res.get("code") != 200:
        raise RuntimeError(f"Kie upload failed for {file_path}: {res}")
    url = (res.get("data") or {}).get("downloadUrl")
    if not url:
        raise RuntimeError(f"Kie upload missing downloadUrl: {res}")
    return url


def _seedream_assets():
    tools_dir = Path(__file__).resolve().parent
    if str(tools_dir) not in sys.path:
        sys.path.insert(0, str(tools_dir))
    import seedream_assets as sa

    return sa


def task_record_path(out_dir: Path, stem: str) -> Path:
    return out_dir / f"{stem}.task.json"


def read_task_record(out_dir: Path, stem: str) -> dict[str, Any]:
    path = task_record_path(out_dir, stem)
    if not path.is_file():
        return {}
    try:
        data = json.loads(path.read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return {}
    return data if isinstance(data, dict) else {}


def known_task_id(out_dir: Path, stem: str) -> str | None:
    task_id = read_task_record(out_dir, stem).get("taskId")
    return str(task_id) if task_id else None


def _write_task_record(path: Path, record: dict[str, Any]) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    tmp = path.with_name(path.name + ".tmp")
    tmp.write_text(json.dumps(record, indent=2, ensure_ascii=False), encoding="utf-8")
    tmp.replace(path)


def _update_task_record(path: Path, patch: dict[str, Any]) -> None:
    record = {}
    if path.is_file():
        try:
            loaded = json.loads(path.read_text(encoding="utf-8"))
            if isinstance(loaded, dict):
                record = loaded
        except (OSError, ValueError):
            record = {}
    record.update(patch)
    _write_task_record(path, record)


def _now() -> str:
    return time.strftime("%Y-%m-%dT%H:%M:%S")


def _persist_record(path: Path, record: dict[str, Any]) -> None:
    # A failed bookkeeping write must not throw away an already-paid taskId: warn instead.
    try:
        _write_task_record(path, record)
    except OSError as exc:
        print(f"[seedream] warning: could not write {path}: {exc}", file=sys.stderr)


def fetch_task_result(
    *,
    key: str,
    task_id: str,
    out_dir: Path,
    stem: str,
    poll_interval: float = 2.0,
    timeout_sec: float = 300.0,
) -> dict[str, Any]:
    """Poll recordInfo for a known task and download its result images."""
    started = time.monotonic()
    info: dict[str, Any] = {}
    while True:
        info = http_json("GET", f"{API_BASE}/api/v1/jobs/recordInfo?taskId={urllib.parse.quote(task_id)}", key)
        if info.get("code") != 200:
            raise RuntimeError(f"Kie recordInfo failed for {task_id}: {info}")
        data = info.get("data") or {}
        state = str(data.get("state") or "").lower()
        if state == "success":
            break
        if state in {"fail", "failed", "error", "canceled"}:
            raise RuntimeError(f"Kie task {task_id} failed: {data.get('failMsg') or data}")
        if time.monotonic() - started > timeout_sec:
            raise TimeoutError(f"Kie task {task_id} timed out after {timeout_sec}s (last state={state})")
        time.sleep(poll_interval)

    data = info["data"]
    result_raw = data.get("resultJson") or "{}"
    result_obj = json.loads(result_raw) if isinstance(result_raw, str) else result_raw
    urls: list[str] = []
    if isinstance(result_obj.get("resultUrls"), list):
        urls.extend([u for u in result_obj["resultUrls"] if isinstance(u, str)])
    elif isinstance(result_obj.get("images"), list):
        for item in result_obj["images"]:
            if isinstance(item, str):
                urls.append(item)
            elif isinstance(item, dict) and isinstance(item.get("url"), str):
                urls.append(item["url"])
    if isinstance(result_obj.get("layers"), list):
        for item in result_obj["layers"]:
            if isinstance(item, dict) and isinstance(item.get("url"), str):
                urls.append(item["url"])
    if isinstance(result_obj.get("background_url"), str):
        urls.insert(0, result_obj["background_url"])
    saved: list[str] = []
    for idx, url in enumerate(urls):
        ext = Path(urllib.parse.urlparse(url).path).suffix or ".png"
        target = out_dir / (f"{stem}{ext}" if len(urls) == 1 else f"{stem}_{idx:02d}{ext}")
        download_result(url, target)
        saved.append(str(target))
    return {"taskId": task_id, "costTime": data.get("costTime"), "files": saved, "result": result_obj}


def run_seedream(
    *,
    key: str,
    model: str,
    input_payload: dict[str, Any],
    out_dir: Path,
    stem: str,
    poll_interval: float = 2.0,
    timeout_sec: float = 300.0,
    force: bool = False,
    resume_task_id: str | None = None,
) -> dict[str, Any]:
    """Run (or resume) one generation.

    The taskId is persisted to ``out_dir/{stem}.task.json`` as soon as createTask
    returns. On a later invocation the record is reused and recordInfo is polled
    instead of paying for a second createTask, unless ``force`` is set.
    """
    out_dir.mkdir(parents=True, exist_ok=True)
    record_path = task_record_path(out_dir, stem)
    task_id: str | None = None if force else (resume_task_id or known_task_id(out_dir, stem))
    if task_id:
        task_id = str(task_id)
        record = read_task_record(out_dir, stem)
        record.update({
            "taskId": task_id,
            "model": record.get("model") or model,
            "stem": stem,
            "outDir": str(out_dir),
            "state": "resuming",
            "resumedAt": _now(),
        })
        _persist_record(record_path, record)
        print(f"[seedream] resuming task {task_id} for '{stem}' from {record_path.name} (no createTask)", file=sys.stderr)
    else:
        created = http_json("POST", f"{API_BASE}/api/v1/jobs/createTask", key, {
            "model": model,
            "input": input_payload,
        }, timeout=60)
        if created.get("code") != 200 or not (created.get("data") or {}).get("taskId"):
            raise RuntimeError(f"Kie createTask rejected ({model}): {created}")
        task_id = str(created["data"]["taskId"])
        _persist_record(record_path, {
            "taskId": task_id,
            "model": model,
            "stem": stem,
            "outDir": str(out_dir),
            "state": "created",
            "createdAt": _now(),
        })

    try:
        result = fetch_task_result(
            key=key,
            task_id=task_id,
            out_dir=out_dir,
            stem=stem,
            poll_interval=poll_interval,
            timeout_sec=timeout_sec,
        )
    except Exception as exc:
        try:
            if record_path.is_file():
                _update_task_record(record_path, {"state": "error", "error": str(exc), "updatedAt": _now()})
        except OSError as write_exc:
            print(f"[seedream] warning: could not update {record_path.name}: {write_exc}", file=sys.stderr)
        raise

    try:
        _update_task_record(record_path, {
            "state": "success",
            "files": result.get("files") or [],
            "costTime": result.get("costTime"),
            "finishedAt": _now(),
        })
    except OSError as exc:
        print(f"[seedream] warning: could not record success in {record_path.name}: {exc}", file=sys.stderr)
    return {"model": model, **result}


def _resolve_local_path(ref: str | None, base_dir: Path | None, fallback_dir: Path) -> Path | None:
    if not ref or ref.startswith(("http://", "https://")):
        return None
    path = Path(ref)
    candidates: list[Path] = []
    if path.is_absolute():
        candidates.append(path)
    else:
        if base_dir is not None:
            candidates.append(base_dir / path)
        candidates.append(fallback_dir / path)
        candidates.append(path)
    for candidate in candidates:
        try:
            resolved = candidate.resolve()
        except OSError:
            continue
        if resolved.is_file():
            return resolved
    return None


def _finish_generation(
    *,
    res: dict[str, Any],
    model: str,
    stem: str,
    out_dir: Path,
    target_wh: tuple[int, int] | None,
    item: dict[str, Any],
    local_source_ref: Path | None = None,
    base_dir: Path | None = None,
) -> tuple[dict[str, Any], list[Path]]:
    """Normalize/align a finished generation and return (entry, preview candidates)."""
    sa = _seedream_assets()
    entry: dict[str, Any] = {"stem": stem, **res}
    previews: list[Path] = []
    if model == LAYER_MODEL:
        layers_data = (res.get("result") or {}).get("resultObject", {}).get("layers_data") or []
        align_summary = sa.align_decomposed_layers(
            layers_data=layers_data,
            layer_files=res.get("files") or [],
            out_dir=out_dir / f"{stem}_layers",
            stem=stem,
            target_size=target_wh or (1280, 720),
            ref_path=local_source_ref if (local_source_ref and local_source_ref.is_file()) else None,
        )
        entry["alignedLayers"] = align_summary
        previews.extend(Path(layer["canvasFile"]) for layer in align_summary.get("layers", []))
        return entry, previews

    finish = item.get("finish")
    tone_guard = item.get("toneGuardrail") or item.get("tone_guardrail")
    local_refs = [
        path for path in (
            _resolve_local_path(ref, base_dir, out_dir) for ref in (item.get("refs") or [])
        ) if path is not None
    ]
    primary_ref = local_refs[0] if local_refs else None
    tone_checks: list[dict[str, Any]] = []
    for fp in res.get("files") or []:
        fp_path = Path(fp)
        sa.normalize_generated_plate(fp_path, target_size=target_wh, finish=finish)
        if isinstance(tone_guard, dict) and tone_guard:
            if item.get("autoToneMatch"):
                sa.match_plate_tone(fp_path, fp_path, tone_guard)
            tone_checks.append(sa.compare_plate_tone(fp_path, tone_guard, ref_path=primary_ref))
        previews.append(fp_path)
    if tone_checks:
        entry["toneCheck"] = tone_checks[0] if len(tone_checks) == 1 else tone_checks
    return entry, previews


def run_batch(
    key: str,
    manifest_path: Path,
    max_workers: int = 6,
    wave: str = "all",
) -> list[dict[str, Any]]:
    from concurrent.futures import ThreadPoolExecutor, as_completed
    import threading
    sa = _seedream_assets()

    spec = json.loads(manifest_path.read_text(encoding="utf-8"))
    raw_out = spec.get("outDir")
    out_dir = (manifest_path.parent / raw_out).resolve() if raw_out and not Path(raw_out).is_absolute() else Path(raw_out or manifest_path.parent).resolve()
    out_dir.mkdir(parents=True, exist_ok=True)
    default_target_size = spec.get("targetSize")

    upload_cache: dict[str, str] = {}
    upload_lock = threading.Lock()

    def _resolve_local(ref: str) -> Path:
        p = (manifest_path.parent / ref).resolve() if not Path(ref).is_absolute() else Path(ref).resolve()
        return p if p.is_file() else (out_dir / ref).resolve()

    def resolve_ref(ref: str, clean_ui: bool = False, stem_hint: str = "") -> str:
        if ref.startswith(("http://", "https://")):
            return ref
        local_path = _resolve_local(ref)
        if clean_ui:
            cleaned_dir = out_dir / "_cleaned_refs"
            cleaned_path = cleaned_dir / f"{stem_hint or local_path.stem}_{local_path.name}"
            local_path = sa.clean_reference_image(local_path, cleaned_path)
        cache_key = str(local_path)
        with upload_lock:
            if cache_key not in upload_cache:
                upload_cache[cache_key] = upload_local_file(local_path, key)
            return upload_cache[cache_key]

    all_items = list(spec.get("items", []))
    wave1 = [it for it in all_items if (it.get("model") or "") != LAYER_MODEL]
    wave2 = [it for it in all_items if (it.get("model") or "") == LAYER_MODEL]

    results: list[dict[str, Any]] = []
    preview_candidates: list[Path] = []

    def process_item(item: dict[str, Any]) -> dict[str, Any]:
        stem = item["stem"]
        model = item.get("model") or ("seedream/5-5-image-to-image" if item.get("refs") else "seedream/5-5-text-to-image")
        target_size_raw = item.get("target_size") or default_target_size
        target_wh = (int(target_size_raw[0]), int(target_size_raw[1])) if isinstance(target_size_raw, list) and len(target_size_raw) == 2 else None
        existing = list(out_dir.glob(f"{stem}.png")) + list(out_dir.glob(f"{stem}_layers.json"))
        if existing and not item.get("force"):
            if (out_dir / f"{stem}.png").is_file():
                preview_candidates.append(out_dir / f"{stem}.png")
            return {"stem": stem, "skipped": True, "files": [str(x) for x in existing]}

        try:
            payload: dict[str, Any] = {
                "output_format": item.get("output_format", "png"),
                "size": item.get("size", "1.5K"),
            }
            local_source_ref: Path | None = None
            if model == LAYER_MODEL:
                local_source_ref = _resolve_local(item["image"])
                payload = {
                    "image_url": resolve_ref(item["image"], clean_ui=bool(item.get("clean_ui")), stem_hint=stem),
                    "max_images": int(item.get("max_images", 3)),
                    "text_recognition": bool(item.get("text_recognition", False)),
                    "size": item.get("size", "1.5K"),
                }
                if item.get("prompt"):
                    payload["prompt"] = item["prompt"]
            else:
                payload["prompt"] = item["prompt"]
                payload["aspect_ratio"] = item.get("aspect_ratio", "16:9")
                if item.get("refs"):
                    payload["image_urls"] = [
                        resolve_ref(r, clean_ui=bool(item.get("clean_ui")), stem_hint=f"{stem}_r{idx}")
                        for idx, r in enumerate(item["refs"])
                    ]

            res = run_seedream(
                key=key,
                model=model,
                input_payload=payload,
                out_dir=out_dir,
                stem=stem,
                force=bool(item.get("force")),
            )
            entry_out, previews = _finish_generation(
                res=res,
                model=model,
                stem=stem,
                out_dir=out_dir,
                target_wh=target_wh,
                item=item,
                local_source_ref=local_source_ref,
                base_dir=manifest_path.parent,
            )
            preview_candidates.extend(previews)
            return entry_out
        except Exception as exc:
            return {"stem": stem, "error": str(exc)}

    # Wave 1 (generation/redraws) runs before Wave 2 (layer decompositions referencing Wave 1 outputs).
    # Callers can pass wave="1" first to inspect plates visually before spending Wave-2 credits.
    wave_mode = str(wave).lower()
    active_waves: tuple[list[dict[str, Any]], ...] = (
        (wave1,) if wave_mode == "1" else ((wave2,) if wave_mode == "2" else (wave1, wave2))
    )
    for w_items in active_waves:
        if not w_items:
            continue
        with ThreadPoolExecutor(max_workers=max_workers) as pool:
            futs = [pool.submit(process_item, item) for item in w_items]
            for fut in as_completed(futs):
                results.append(fut.result())

    if preview_candidates:
        sa.build_batch_preview_grid(out_dir / "batch_preview.jpg", preview_candidates)
    return results


def _resolve_out_dir(value: str | Path | None, base_dir: Path) -> Path:
    if not value:
        return base_dir.resolve()
    path = Path(value)
    return (path if path.is_absolute() else (base_dir / path)).resolve()


def _default_stem(task_id: str) -> str:
    safe = "".join(ch if (ch.isalnum() or ch in "-_") else "_" for ch in task_id)
    return safe or "task"


def collect_recover_jobs(
    *,
    out_dir: Path | None = None,
    manifest_path: Path | None = None,
    task_ids: list[str] | None = None,
    stems: list[str] | None = None,
) -> list[dict[str, Any]]:
    """Build recoverable jobs from explicit taskIds, a manifest, or *.task.json files."""
    task_ids = [str(t).strip() for t in (task_ids or []) if str(t).strip()]
    stems = [str(s).strip() for s in (stems or []) if str(s).strip()]

    spec: dict[str, Any] = {}
    manifest_dir: Path | None = None
    default_target_size: Any = None
    items_by_stem: dict[str, dict[str, Any]] = {}
    if manifest_path:
        spec = json.loads(manifest_path.read_text(encoding="utf-8"))
        manifest_dir = manifest_path.parent.resolve()
        default_target_size = spec.get("targetSize")
        items_by_stem = {it["stem"]: it for it in (spec.get("items") or []) if it.get("stem")}
    target_dir = _resolve_out_dir(out_dir, Path.cwd())
    if manifest_path and spec.get("outDir"):
        target_dir = _resolve_out_dir(spec["outDir"], manifest_dir)
    base_dir = manifest_dir or target_dir

    jobs: list[dict[str, Any]] = []

    def add_job(stem: str, task_id: str, record: dict[str, Any]) -> None:
        item = items_by_stem.get(stem, {})
        size = item.get("target_size") or default_target_size
        jobs.append({
            "taskId": str(task_id),
            "stem": stem,
            "outDir": str(target_dir),
            "baseDir": str(base_dir),
            "model": record.get("model") or item.get("model"),
            "targetSize": list(size) if isinstance(size, (list, tuple)) and len(size) == 2 else None,
            "item": item,
        })

    for idx, task_id in enumerate(task_ids):
        stem = stems[idx] if idx < len(stems) else _default_stem(task_id)
        if any(job["stem"] == stem for job in jobs):
            continue
        add_job(stem, task_id, read_task_record(target_dir, stem))

    if stems:
        wanted = stems
    elif items_by_stem:
        wanted = list(items_by_stem)
    else:
        wanted = [p.name[: -len(".task.json")] for p in sorted(target_dir.glob("*.task.json"))]

    for stem in wanted:
        if any(job["stem"] == stem for job in jobs):
            continue
        record = read_task_record(target_dir, stem)
        task_id = record.get("taskId")
        if not task_id:
            continue
        add_job(stem, str(task_id), record)
    return jobs


def run_recover(
    key: str,
    jobs: list[dict[str, Any]],
    *,
    poll_interval: float = 3.0,
    timeout_sec: float = 600.0,
) -> dict[str, Any]:
    """Re-fetch known tasks (recordInfo only) and rebuild normalized results/previews."""
    sa = _seedream_assets()
    items: list[dict[str, Any]] = []
    previews_by_dir: dict[Path, list[Path]] = {}

    for job in jobs:
        stem = job["stem"]
        out_dir = Path(job["outDir"])
        model = job.get("model") or "seedream/5-5-text-to-image"
        item = job.get("item") or {}
        size = job.get("targetSize")
        target_wh = (int(size[0]), int(size[1])) if isinstance(size, list) and len(size) == 2 else None
        local_source_ref = _resolve_local_path(item.get("image"), Path(job["baseDir"]) if job.get("baseDir") else None, out_dir)
        try:
            res = run_seedream(
                key=key,
                model=model,
                input_payload={},
                out_dir=out_dir,
                stem=stem,
                poll_interval=poll_interval,
                timeout_sec=timeout_sec,
                resume_task_id=job["taskId"],
            )
            entry, previews = _finish_generation(
                res=res,
                model=model,
                stem=stem,
                out_dir=out_dir,
                target_wh=target_wh,
                item=item,
                local_source_ref=local_source_ref,
                base_dir=Path(job["baseDir"]) if job.get("baseDir") else None,
            )
            entry["recovered"] = True
            previews_by_dir.setdefault(out_dir, []).extend(path for path in previews if path.is_file())
            items.append(entry)
        except Exception as exc:
            items.append({"stem": stem, "taskId": job["taskId"], "error": str(exc)})

    preview_paths: list[str] = []
    preview_errors: list[dict[str, str]] = []
    for preview_dir, candidates in previews_by_dir.items():
        if not candidates:
            continue
        try:
            preview_file = preview_dir / "batch_preview.jpg"
            sa.build_batch_preview_grid(preview_file, candidates)
            preview_paths.append(str(preview_file))
        except Exception as exc:
            preview_errors.append({"dir": str(preview_dir), "error": str(exc)})

    report: dict[str, Any] = {
        "items": items,
        "taskIds": [job["taskId"] for job in jobs],
        "previews": preview_paths,
    }
    if preview_errors:
        report["previewErrors"] = preview_errors
    return report


def main() -> None:
    parser = argparse.ArgumentParser(description="Run Kie Seedream 5.5 generation / edit / layer decomposition.")
    parser.add_argument("--api-key", default=None)
    sub = parser.add_subparsers(dest="cmd", required=True)

    sub.add_parser("credit")

    p_gen = sub.add_parser("gen")
    p_gen.add_argument("--prompt", required=True)
    p_gen.add_argument("--model", default="seedream/5-5-text-to-image")
    p_gen.add_argument("--aspect-ratio", default="16:9")
    p_gen.add_argument("--size", default="1.5K")
    p_gen.add_argument("--output-format", default="png")
    p_gen.add_argument("--ref", action="append", default=[])
    p_gen.add_argument("--out-dir", type=Path, required=True)
    p_gen.add_argument("--stem", required=True)
    p_gen.add_argument("--force", action="store_true", help="Ignore an existing .task.json and create a new task.")

    p_batch = sub.add_parser("batch")
    p_batch.add_argument("--manifest", type=Path, required=True)
    p_batch.add_argument("--workers", type=int, default=6)
    p_batch.add_argument("--wave", choices=["1", "2", "all"], default="all", help="Run Wave-1 redraws first, inspect, then run Wave-2 decomposition.")

    p_rec = sub.add_parser("recover", help="Re-fetch results for known taskIds via recordInfo (never createTask).")
    p_rec.add_argument("--task-id", action="append", default=[], help="Known Kie taskId; repeatable.")
    p_rec.add_argument("--stem", action="append", default=[], help="Stem matching --task-id by position, or an out-dir stem; repeatable.")
    p_rec.add_argument("--out-dir", type=Path, default=None, help="Directory holding *.task.json / output images.")
    p_rec.add_argument("--manifest", type=Path, default=None, help="Batch manifest used to resolve stems, models and target sizes.")
    p_rec.add_argument("--poll-interval", type=float, default=3.0)
    p_rec.add_argument("--timeout", type=float, default=600.0)

    args, _ = parser.parse_known_args()

    if args.cmd == "recover":
        key = get_api_key(args.api_key)
        manifest = args.manifest.resolve() if args.manifest else None
        jobs = collect_recover_jobs(
            out_dir=args.out_dir,
            manifest_path=manifest,
            task_ids=args.task_id,
            stems=args.stem,
        )
        if not jobs:
            print(json.dumps({
                "items": [],
                "error": "no recoverable taskId: pass --task-id, a --manifest whose stems have .task.json, or --out-dir containing *.task.json",
            }, indent=2, ensure_ascii=False))
            return
        report = run_recover(key, jobs, poll_interval=args.poll_interval, timeout_sec=args.timeout)
        report["creditRemaining"] = safe_credit(key)
        print(json.dumps(report, indent=2, ensure_ascii=False, default=str))
        return

    key = get_api_key(args.api_key)
    if args.cmd == "credit":
        print(json.dumps({"credit": query_credit(key)}))
        return
    if args.cmd == "batch":
        items = run_batch(key, args.manifest.resolve(), max_workers=args.workers, wave=args.wave)
        try:
            credit = query_credit(key)
        except Exception as exc:
            print(f"[seedream] credit lookup failed after batch: {exc}", file=sys.stderr)
            credit = None
        print(json.dumps({"items": items, "wave": args.wave, "creditRemaining": credit}, indent=2, ensure_ascii=False, default=str))
        return

    model = args.model
    payload: dict[str, Any] = {
        "prompt": args.prompt,
        "aspect_ratio": args.aspect_ratio,
        "output_format": args.output_format,
    }
    if args.size:
        payload["size"] = args.size

    if args.ref:
        ref_urls = [r if r.startswith(("http://", "https://")) else upload_local_file(Path(r), key) for r in args.ref]
        payload["image_urls"] = ref_urls
        if model == "seedream/5-5-text-to-image":
            model = "seedream/5-5-image-to-image"

    result = run_seedream(
        key=key,
        model=model,
        input_payload=payload,
        out_dir=args.out_dir,
        stem=args.stem,
        force=bool(args.force),
    )
    result["creditRemaining"] = safe_credit(key)
    print(json.dumps(result, indent=2, ensure_ascii=False))


if __name__ == "__main__":
    main()
