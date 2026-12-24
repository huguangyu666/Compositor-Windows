#!/usr/bin/env python3
"""Fast reusable multi-shot micro-benchmark for the video -> layered-composite pipeline.

One pass, four selected shots, minutes not hours:

1. Reads ``decon/deconstruction.json`` (+ ``decon/prepared_assets/``) and builds a renderable
   ``plan.json`` for only the requested shots. The recorded ``bgParametricMotion`` /
   ``fgParametricMotion`` curves are preserved verbatim -- scale is never squeezed into a
   ``[0.94, 1.10]`` band -- and ``motionEnergyProfile`` rhythm curves and ``invertStrobes`` are
   carried through. Per-beat ``subSegments[i].parametricMotion`` drives that beat's ``bg_seg``
   layer, so a static shot-level track cannot flatten an S04/S08/S24 move. Plates are edge-padded
   (``pad-plate --mode edge``, no barcode strip) so a zoom-out never exposes canvas corners.
2. Runs ``node compositor_shot_builder.mjs analyze-plan`` and prints every separation warning
   grouped by code, failing on blockers such as ``synthetic_grain_web_scene``,
   ``clamped_scale_range``, ``incomplete_bg_removal``, ``hard_rect_cutout_edge`` and
   ``unverified_grabcut_separation``.
3. Fast-renders reference / candidate / side-by-side clips with OpenCV and runs
   ``shot-fidelity.py --clean`` for per-shot SSIM, edge, palette and ``visual_gate_pass``.

Nothing here is shot-specific: shot IDs, assets, motion and rhythm all come from the
deconstruction manifest.
"""

from __future__ import annotations

import argparse
import json
import math
import re
import shutil
import subprocess
import sys
from pathlib import Path
from typing import Any

import cv2
import numpy as np

TOOL_DIR = Path(__file__).resolve().parent
BUILDER_JS = TOOL_DIR / "compositor_shot_builder.mjs"
SHOT_FIDELITY = TOOL_DIR / "shot-fidelity.py"

# Largest edge-padded plate we are willing to materialize (a 4K plate is plenty for review).
PLATE_EXTENT_FACTOR = 3.0
# A sub-beat only swaps in another background plate when it beats the prepared clean plate by this
# margin, so a slightly better palette match cannot replace a correct cleaned plate.
BG_SWITCH_MARGIN = 0.08
# Origin bonuses. The prepared plate bonus is only a tie-breaker: a beat whose `colorSpec.redPct`
# disagrees with the prepared plate by this much (`S24` beat 2 crimson vs the pale doorway clean
# plate) must not keep the override advantage over a matching same-shot plate.
PREPARED_BG_BONUS = 0.25
PREPARED_PLATE_BONUS = 0.15
SAME_SHOT_BONUS = 0.05
# Seedream-supplemented layers are verified candidates, not blind overrides: the bonus only breaks
# a near tie after the spatial/visual terms, which still decide whether the layer belongs here.
SUPPLEMENT_BONUS = 0.30
SUPPLEMENT_SEGMENT_BONUS = 0.35
# Historical `--extra-assets-dir` drops are not generated for this beat, so a transparent layer
# with less than this share of real alpha is a fragment, not a foreground subject.
EXTRA_FG_MIN_OPAQUE_FRACTION = 0.003
# A supplement is only worth a Seedream round-trip when the beat's best plate visibly disagrees
# with its own anchor. Each correlation and the edge overlap are checked independently: a flat/dark
# beat can fake one of them, and a plate that only matches one edge pose still fails the others.
SEEDREAM_SUPPLEMENT_MIN_RGB_CORR = 0.55
SEEDREAM_SUPPLEMENT_MIN_HIST_CORR = 0.45
# 0.22 sits below the 0.28 structural-match floor in `seedream_assets._visual_match_ok`, so a plate
# that misses most subject edges (S24 seg2: edgeDice 0.068, S04 seg0: 0.1296) is still exported.
SEEDREAM_SUPPLEMENT_MIN_EDGE_DICE = 0.22
# Reference-frame clarity: a black/white flash or a flat transition frame is not a redraw reference.
SEEDREAM_SUPPLEMENT_MIN_ANCHOR_LUMA = 4.0
SEEDREAM_SUPPLEMENT_MAX_ANCHOR_LUMA = 251.0
SEEDREAM_SUPPLEMENT_MAX_LAYERS = 3
BG_COLOR_MISMATCH_RED = 15.0
# The prepared plate is actively wrong for such a beat, not merely a slightly worse tie.
BG_COLOR_MISMATCH_PENALTY = 0.35
# Independent foreground parts spread around the foreground cluster centroid. The offsets are
# deliberately small and are multiplied by the cluster's current zoom, so a static shot keeps its
# original composition while a push-in/zoom-out shows real multi-plane parallax.
PART_RADIAL_BASE_FRAC = 0.006
PART_RADIAL_ZOOM_GAIN = 0.012
PART_SCALE_DEPTH_GAIN = 0.30
# `fgParts` expansion guard. Two connected components are only independent layers when both are
# substantial objects and clearly apart; a body + wingtip split of one compact subject is not.
# S08's single flyer was split that way, expanded to opposite offsets, and read as two offset
# figures in the sky (edge 0.348 -> 0.241). Three or more components count as a dispersed group.
FG_PART_TWO_MIN_AREA_FRAC = 0.02
FG_PART_TWO_MIN_SEPARATION = 1.15
FG_PART_TWO_MIN_GAP_FRAC = 0.04
# Recorded motion outside these bounds is reported as a blocker instead of being silently clamped.
PARAM_SCALE_LIMITS = (0.05, 8.0)
PARAM_OFFSET_FRAC = 1.25
BLOCKING_BENCH_CODES = {
    "invalid_param_scale",
    "implausible_param_offset",
    "missing_bg_plate",
    "missing_source_frames",
    "invalid_motion_keyframes",
}


# --------------------------------------------------------------------------- helpers


def log(message: str) -> None:
    print(f"[bench] {message}", flush=True)


def read_json(path: Path) -> dict[str, Any]:
    return json.loads(path.read_text(encoding="utf-8"))


def write_json(path: Path, payload: Any) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(payload, indent=2, ensure_ascii=False), encoding="utf-8")


def read_image(path: Path, flags: int = cv2.IMREAD_UNCHANGED) -> np.ndarray | None:
    """CJK-path-safe image reader."""
    if not path.is_file():
        return None
    data = np.fromfile(str(path), dtype=np.uint8)
    if data.size == 0:
        return None
    return cv2.imdecode(data, flags)


def write_png(path: Path, image: np.ndarray) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    ok, buf = cv2.imencode(".png", image)
    if not ok:
        raise RuntimeError(f"could not encode PNG: {path}")
    path.write_bytes(buf.tobytes())


def resolve_path(raw: str | None, *bases: Path) -> Path | None:
    if not raw:
        return None
    candidate = Path(str(raw))
    if candidate.is_absolute():
        return candidate if candidate.is_file() else None
    for base in bases:
        if base is None:
            continue
        resolved = (Path(base) / candidate).resolve()
        if resolved.is_file():
            return resolved
    return None


def normalize_shot_id(raw: str) -> str:
    text = str(raw).strip()
    digits = "".join(ch for ch in text if ch.isdigit())
    if digits:
        return f"S{int(digits):02d}"
    return text.upper()


def parse_shot_list(raw: str) -> list[str]:
    ids: list[str] = []
    for chunk in str(raw).replace(";", ",").split(","):
        chunk = chunk.strip()
        if not chunk:
            continue
        shot_id = normalize_shot_id(chunk)
        if shot_id not in ids:
            ids.append(shot_id)
    return ids


def select_shots(decon: dict[str, Any], wanted: list[str]) -> list[dict[str, Any]]:
    by_id: dict[str, dict[str, Any]] = {}
    for shot in decon.get("shots") or []:
        for key in (shot.get("shotId"), shot.get("name")):
            if key:
                by_id[normalize_shot_id(str(key))] = shot
    selected: list[dict[str, Any]] = []
    missing: list[str] = []
    for shot_id in wanted:
        shot = by_id.get(shot_id)
        if shot is None:
            missing.append(shot_id)
        else:
            selected.append(shot)
    if missing:
        available = ", ".join(sorted(by_id)) or "(none)"
        raise SystemExit(f"[bench] unknown shot id(s): {', '.join(missing)}; available: {available}")
    return sorted(selected, key=lambda s: int(s.get("startFrame") or 0))


# --------------------------------------------------------------------- parametric motion


def _finite(value: Any, fallback: float) -> float:
    try:
        out = float(value)
    except (TypeError, ValueError):
        return fallback
    return out if math.isfinite(out) else fallback


def eval_motion(pm: dict[str, Any] | None, frames: int) -> list[dict[str, float]]:
    """Evaluate a stored parametric curve to per-frame ``{offsetX, offsetY, scale, rot}``."""
    if not pm:
        return [{"offsetX": 0.0, "offsetY": 0.0, "scale": 1.0, "rot": 0.0} for _ in range(frames)]
    raw = pm.get("trajectory")
    if isinstance(raw, list) and len(raw) >= frames and all(isinstance(r, dict) for r in raw[:frames]):
        return [
            {
                "offsetX": _finite(raw[i].get("offsetX"), 0.0),
                "offsetY": _finite(raw[i].get("offsetY"), 0.0),
                "scale": _finite(raw[i].get("scale"), 1.0),
                "rot": _finite(raw[i].get("rot"), 0.0),
            }
            for i in range(frames)
        ]
    keys = sorted(pm.get("keyframes") or [], key=lambda k: int(_finite(k.get("f"), 0)))
    keys = [k for k in keys if k.get("f") is not None]
    out: list[dict[str, float]] = []
    for f in range(frames):
        if not keys:
            out.append({"offsetX": 0.0, "offsetY": 0.0, "scale": 1.0, "rot": 0.0})
            continue
        if f <= int(_finite(keys[0].get("f"), 0)):
            src = keys[0]
            out.append(
                {
                    "offsetX": _finite(src.get("offsetX"), 0.0),
                    "offsetY": _finite(src.get("offsetY"), 0.0),
                    "scale": _finite(src.get("scale"), 1.0),
                    "rot": _finite(src.get("rot"), 0.0),
                }
            )
            continue
        if f >= int(_finite(keys[-1].get("f"), 0)):
            src = keys[-1]
            out.append(
                {
                    "offsetX": _finite(src.get("offsetX"), 0.0),
                    "offsetY": _finite(src.get("offsetY"), 0.0),
                    "scale": _finite(src.get("scale"), 1.0),
                    "rot": _finite(src.get("rot"), 0.0),
                }
            )
            continue
        k0, k1 = keys[0], keys[-1]
        for idx in range(len(keys) - 1, -1, -1):
            if int(_finite(keys[idx].get("f"), 0)) <= f:
                k0 = keys[idx]
                k1 = keys[min(len(keys) - 1, idx + 1)]
                break
        f0 = int(_finite(k0.get("f"), 0))
        f1 = int(_finite(k1.get("f"), f0 + 1))
        ease = str(k0.get("ease") or "linear")
        if ease == "hold" or f1 <= f0:
            amount = 0.0
        else:
            u = max(0.0, min(1.0, (f - f0) / float(f1 - f0)))
            amount = (u * u * (3.0 - 2.0 * u)) if ease == "smooth" else u
        row = {}
        for field, default in (("offsetX", 0.0), ("offsetY", 0.0), ("scale", 1.0), ("rot", 0.0)):
            a = _finite(k0.get(field), default)
            b = _finite(k1.get(field), a)
            row[field] = a + (b - a) * amount
        out.append(row)
    return out


def motion_validation(
    pm: dict[str, Any] | None,
    traj: list[dict[str, float]],
    frame_w: int,
    frame_h: int,
    label: str,
) -> list[tuple[str, str]]:
    """Report out-of-envelope recorded motion instead of silently repairing it."""
    issues: list[tuple[str, str]] = []
    for row in traj:
        scale = row["scale"]
        if not (PARAM_SCALE_LIMITS[0] <= scale <= PARAM_SCALE_LIMITS[1]):
            issues.append(
                (
                    "invalid_param_scale",
                    f"{label}: scale {scale:.4f} outside [{PARAM_SCALE_LIMITS[0]}, {PARAM_SCALE_LIMITS[1]}] "
                    f"(re-run video_deconstruct with the fixed solver)",
                )
            )
            break
    max_dx = max((abs(row["offsetX"]) for row in traj), default=0.0)
    max_dy = max((abs(row["offsetY"]) for row in traj), default=0.0)
    if max_dx > PARAM_OFFSET_FRAC * frame_w or max_dy > PARAM_OFFSET_FRAC * frame_h:
        issues.append(
            (
                "implausible_param_offset",
                f"{label}: offset reaches ({max_dx:.1f}, {max_dy:.1f}) px on a {frame_w}x{frame_h} frame",
            )
        )
    if pm and pm.get("keyframes") and not any(key.get("f") is not None for key in pm["keyframes"]):
        issues.append(("invalid_motion_keyframes", f"{label}: keyframes missing frame indices"))
    return issues


def clamp_motion_for_render(traj: list[dict[str, float]], frame_w: int, frame_h: int) -> list[dict[str, float]]:
    """Keep the render inside the plate envelope even if the manifest is stale."""
    out = []
    for row in traj:
        out.append(
            {
                "offsetX": float(np.clip(row["offsetX"], -PARAM_OFFSET_FRAC * frame_w, PARAM_OFFSET_FRAC * frame_w)),
                "offsetY": float(np.clip(row["offsetY"], -PARAM_OFFSET_FRAC * frame_h, PARAM_OFFSET_FRAC * frame_h)),
                "scale": float(np.clip(row["scale"], PARAM_SCALE_LIMITS[0], PARAM_SCALE_LIMITS[1])),
                "rot": float(row["rot"]),
            }
        )
    return out


def freeze_hold_rows(traj: list[dict[str, float]], holds: set[int]) -> None:
    """Match the plan's hold keys: a held frame repeats the previous pose exactly."""
    for h in sorted(holds):
        if 1 <= h < len(traj):
            traj[h] = dict(traj[h - 1])


def canvas_affine(row: dict[str, float], width: int, height: int) -> np.ndarray:
    """Forward affine mapping rest-canvas coords -> frame coords about the canvas center."""
    cx, cy = width * 0.5, height * 0.5
    matrix = cv2.getRotationMatrix2D((cx, cy), -float(row["rot"]), float(row["scale"]))
    matrix[0, 2] += float(row["offsetX"])
    matrix[1, 2] += float(row["offsetY"])
    return matrix


def plate_rect_for_motion(traj: list[dict[str, float]], width: int, height: int) -> tuple[int, int, int, int]:
    """Union of the inverse-mapped canvas corners: the plate area a shot can ever show."""
    corners = np.array([[0.0, 0.0, 1.0], [width, 0.0, 1.0], [width, height, 1.0], [0.0, height, 1.0]])
    xs: list[float] = []
    ys: list[float] = []
    for row in traj:
        inverse = cv2.invertAffineTransform(canvas_affine(row, width, height))
        mapped = corners @ inverse.T
        xs.extend(mapped[:, 0].tolist())
        ys.extend(mapped[:, 1].tolist())
    pad = 4
    x0 = min(0.0, min(xs) - pad)
    x1 = max(float(width), max(xs) + pad)
    y0 = min(0.0, min(ys) - pad)
    y1 = max(float(height), max(ys) + pad)
    limit_x = PLATE_EXTENT_FACTOR * width
    limit_y = PLATE_EXTENT_FACTOR * height
    x0 = max(-(limit_x - width), x0)
    x1 = min(limit_x, x1)
    y0 = max(-(limit_y - height), y0)
    y1 = min(limit_y, y1)
    return int(math.floor(x0)), int(math.floor(y0)), int(math.ceil(x1)), int(math.ceil(y1))


def pad_plate_edge(plate: np.ndarray, rect: tuple[int, int, int, int]) -> np.ndarray:
    """Pad a plate to `rect` with the barcode-free edge fill from `seedream_assets.pad_plate_edges`.

    Raw `BORDER_REPLICATE` stretched a 1px white strip at the plate edge into a full-height
    barcode streak (visible at 00:05 of Compare_Bench.mp4). The shared helper replicates first but
    blends the pad into blurred/median fills as distance grows, and supports the asymmetric
    (negative origin / over-wide extent) rectangles a zoom/pan track needs.
    """
    x0, y0, x1, y1 = rect
    height, width = plate.shape[:2]
    pads = (max(0, -x0), max(0, -y0), max(0, x1 - width), max(0, y1 - height))
    if not any(pads):
        return plate
    rgb = plate[:, :, :3] if plate.ndim == 3 and plate.shape[2] > 3 else plate
    return _seedream_assets().pad_plate_array_edges(rgb, pads, mode="edge")


def _seedream_assets() -> Any:
    """Load `seedream_assets` once (it pulls in motion_retarget/comic_finish)."""
    import importlib.util

    cached = globals().get("_SEEDREAM_MODULE")
    if cached is not None:
        return cached
    tools_dir = str(TOOL_DIR)
    if tools_dir not in sys.path:
        sys.path.insert(0, tools_dir)
    spec = importlib.util.spec_from_file_location("bench_seedream_assets", TOOL_DIR / "seedream_assets.py")
    if spec is None or spec.loader is None:
        raise RuntimeError("cannot load seedream_assets.py")
    module = importlib.util.module_from_spec(spec)
    sys.modules[spec.name] = module
    spec.loader.exec_module(module)
    globals()["_SEEDREAM_MODULE"] = module
    return module


# ----------------------------------------------------------------------------- plan build


def _ease(value: Any, default: str = "linear") -> str:
    text = str(value or default).lower()
    return text if text in ("hold", "linear", "smooth") else default


def hold_safe_keys(
    traj: list[dict[str, float]],
    pm: dict[str, Any] | None,
    holds: set[int],
    width: int,
    height: int,
    layer_center: tuple[float, float],
) -> list[dict[str, Any]]:
    """Emit plan keyframes that freeze on every hold and never interpolate across one."""
    frames = len(traj)
    if frames <= 0:
        return []
    times: set[int] = {0, frames - 1}
    for key in (pm or {}).get("keyframes") or []:
        f = int(_finite(key.get("f"), 0))
        if 0 <= f < frames:
            times.add(f)
    for h in sorted(holds):
        if 1 <= h < frames:
            times.add(h - 1)
            times.add(h)
    times = sorted(times)

    qx, qy = layer_center
    cx, cy = width * 0.5, height * 0.5

    def values_at(frame: int) -> dict[str, float]:
        row = traj[frame]
        scale = float(row["scale"])
        return {
            "positionX": round(cx + scale * (qx - cx) + float(row["offsetX"]), 3),
            "positionY": round(cy + scale * (qy - cy) + float(row["offsetY"]), 3),
            "scaleX": round(scale, 5),
            "scaleY": round(scale, 5),
            "rotation": round(float(row["rot"]), 3),
        }

    keys: list[dict[str, Any]] = []
    for frame in times:
        source = frame
        ease = "linear"
        for key in (pm or {}).get("keyframes") or []:
            if int(_finite(key.get("f"), -1)) == frame:
                ease = _ease(key.get("ease"), "linear")
                break
        if frame in holds and frame - 1 >= 0:
            # A held frame repeats the previous pose exactly and holds through the next gap.
            source = frame - 1
            ease = "hold"
        if frame - 1 in holds:
            ease = "hold"
        keys.append({"frame": int(frame), "values": values_at(source), "interpolation": ease})

    # Guarantee exact flatness across each held span (h-1 -> h).
    by_frame = {key["frame"]: key for key in keys}
    for h in sorted(holds):
        if not (1 <= h < frames) or h not in by_frame or (h - 1) not in by_frame:
            continue
        by_frame[h]["values"] = dict(by_frame[h - 1]["values"])
        by_frame[h]["interpolation"] = "hold"
    return keys


def _pick_fg_asset(prepared: dict[str, Any]) -> str | None:
    if prepared.get("fgCutout"):
        return str(prepared["fgCutout"])
    parts = [p for p in (prepared.get("fgParts") or []) if isinstance(p, dict) and p.get("file")]
    if not parts:
        return None
    parts.sort(key=lambda p: int(p.get("pixels") or 0), reverse=True)
    return str(parts[0]["file"])


# ------------------------------------------------------- color + sub-segment layer resolution


def _color_signature(rgb: np.ndarray, alpha: np.ndarray | None = None) -> dict[str, Any]:
    """Compact luma / saturation / crimson signature used to match assets to sub-beats.

    Input is OpenCV BGR (as returned by `read_image`); channels are reordered internally.
    """
    img = rgb
    if img.ndim == 2:
        img = cv2.cvtColor(img, cv2.COLOR_GRAY2BGR)
    bgr = cv2.resize(img[:, :, :3], (96, 54), interpolation=cv2.INTER_AREA)
    pixels = cv2.cvtColor(bgr, cv2.COLOR_BGR2RGB).reshape(-1, 3).astype(np.float32)
    if alpha is not None:
        a_small = cv2.resize(alpha, (96, 54), interpolation=cv2.INTER_AREA)
        mask = a_small.reshape(-1) > 24
        if int(np.count_nonzero(mask)) >= 32:
            pixels = pixels[mask]
    luma = pixels @ np.array([0.299, 0.587, 0.114], dtype=np.float32)
    mx = pixels.max(axis=1)
    mn = pixels.min(axis=1)
    sat = float(np.mean((mx - mn) / np.maximum(1.0, mx)))
    red = float(
        ((pixels[:, 0] > 90) & (pixels[:, 0] > pixels[:, 1] * 1.7) & (pixels[:, 0] > pixels[:, 2] * 1.7)).mean() * 100.0
    )
    finish = "cel-noir" if sat < 0.14 else ("crimson-graphic" if red > 22.0 else "color-full")
    return {
        "luma": round(float(luma.mean()), 2),
        "stdLuma": round(float(luma.std()), 2),
        "satMean": round(sat, 4),
        "redPct": round(red, 2),
        "finishMode": finish,
    }


def _color_grade(spec: dict[str, Any] | None) -> dict[str, Any]:
    """Derive simple contrast / saturation / crimson gains from a `colorSpec`-shaped block."""
    spec = spec or {}
    std_luma = _finite(spec.get("stdLuma"), 0.0)
    red_pct = _finite(spec.get("redPct"), 0.0)
    finish = str(spec.get("finishMode") or "color-full")
    contrast = 1.0
    if std_luma >= 70.0:
        contrast = 1.14
    elif std_luma >= 52.0:
        contrast = 1.08
    elif std_luma >= 40.0:
        contrast = 1.04
    elif 0.0 < std_luma <= 24.0:
        contrast = 0.94
    saturation = 1.0
    crimson = 0.0
    if finish == "crimson-graphic" or red_pct >= 18.0:
        saturation = 1.16
        crimson = min(0.42, 0.10 + red_pct / 120.0)
    elif finish == "cel-noir":
        saturation = 1.10
        crimson = min(0.16, red_pct / 200.0)
    return {
        "contrast": round(contrast, 3),
        "saturation": round(saturation, 3),
        "crimson": round(crimson, 3),
        "stdLuma": round(std_luma, 2),
        "redPct": round(red_pct, 2),
        "finishMode": finish,
    }


def apply_color_grade(frame_rgb: np.ndarray, grade: dict[str, Any] | None) -> np.ndarray:
    """Apply the simple luma / saturation / crimson match derived from `colorSpec`."""
    if not grade:
        return frame_rgb
    contrast = _finite(grade.get("contrast"), 1.0)
    saturation = _finite(grade.get("saturation"), 1.0)
    crimson = _finite(grade.get("crimson"), 0.0)
    if abs(contrast - 1.0) < 1e-3 and abs(saturation - 1.0) < 1e-3 and crimson <= 1e-3:
        return frame_rgb
    out = frame_rgb.astype(np.float32)
    out = (out - 128.0) * contrast + 128.0
    luma = out @ np.array([0.114, 0.587, 0.299], dtype=np.float32)  # BGR frame
    out = luma[..., None] + (out - luma[..., None]) * saturation
    if crimson > 0.001:
        # Crimson punch lands on dark/neutral pixels (silhouettes, noir blacks) and leaves bright
        # doorway light untouched, which is exactly the S24 doorway -> crimson silhouette beat.
        weight = np.clip(1.0 - luma / 205.0, 0.0, 1.0)
        out[..., 2] += crimson * 120.0 * weight  # red
        out[..., 1] -= crimson * 30.0 * weight
        out[..., 0] -= crimson * 30.0 * weight
    return np.clip(out, 0, 255).astype(np.uint8)


def _identity_ramp() -> dict[str, float]:
    return {"gain": 1.0, "whiteout": 0.0, "hueShift": 0.0, "crimson": 0.0}


# Above this red share a plate already carries the ramp's crimson end state, so the measured hue
# travel must relax to 0 deg on it instead of being stacked on top of it.
RED_PLATE_PCT = 8.0
# A plate is only judged on the pixels that actually carry color: pure black backgrounds, white
# flashes and grey padding say nothing about its hue. Averaging them in diluted a single small
# crimson star on a black field below `RED_PLATE_PCT` (6.4% instead of ~100%), so the plate read as
# cold, the forward hue rotation landed on the star itself, and the red ramp walked red -> yellow ->
# green. `S >= 50` / `V >= 45` is the same effective-foreground rule the separation pass uses.
FG_SAT_MIN = 50
FG_VAL_MIN = 45
FG_MIN_PIXELS = 16
# OpenCV hue is 0..180 for 0..360 degrees and red wraps at both ends of that range.
FG_CRIMSON_HUE_BAND = 12
# Among colored foreground pixels a crimson plurality already is the settled end state. Only real
# colors dilute this share, never the background, so it is a stronger test than `RED_PLATE_PCT`.
FG_RED_PLATE_PCT = 40.0


def _foreground_red_share(img: np.ndarray) -> dict[str, float] | None:
    """Red statistics of the saturated, non-dark foreground pixels in *img* (OpenCV BGR).

    Returns None when the frame has no meaningful colored foreground (fewer than
    `FG_MIN_PIXELS` pixels with `S >= FG_SAT_MIN` and `V >= FG_VAL_MIN`), so all-black, all-white
    and grey-padding plates keep using their whole-frame `redPct`.
    """
    if img is None or getattr(img, "ndim", 0) != 3 or img.shape[2] < 3:
        return None
    bgr = np.ascontiguousarray(img[:, :, :3])
    hsv = cv2.cvtColor(bgr, cv2.COLOR_BGR2HSV)
    valid = (hsv[..., 1] >= FG_SAT_MIN) & (hsv[..., 2] >= FG_VAL_MIN)
    count = int(np.count_nonzero(valid))
    if count < FG_MIN_PIXELS:
        return None
    hue = hsv[..., 0][valid].astype(np.float32)
    rgb = bgr[..., ::-1][valid].astype(np.float32)
    channel_red = (rgb[:, 0] > 90.0) & (rgb[:, 0] > rgb[:, 1] * 1.7) & (rgb[:, 0] > rgb[:, 2] * 1.7)
    hue_red = (hue <= FG_CRIMSON_HUE_BAND) | (hue >= 180.0 - FG_CRIMSON_HUE_BAND)
    return {
        "pixels": float(count),
        "redPct": round(float(np.mean(channel_red | hue_red)) * 100.0, 2),
        "crimsonHuePct": round(float(np.mean(hue_red)) * 100.0, 2),
    }


def _plate_crimson_end(plate_info: list[dict[str, Any]] | None, frame: int) -> bool | None:
    """Whether the plate rendering at *frame* already is the ramp's crimson end state.

    None means no plate covers *frame*, or the plate carries no hue evidence at all. When the plate
    has a colored foreground (`fgRedPct`), that measure wins: background pixels cannot dilute it, so
    a solid crimson majority is enough even if the subject is small. Its crimson-hue plurality
    (`fgCrimsonHuePct`) counts as the same evidence, so a dark-red subject that never clears the
    channel-ratio test still reads as the settled end state. A plate with no saturated, non-dark
    pixels (all black, all white, neutral padding) cannot claim the material is cold, so it is
    treated as missing evidence instead of a negative vote. Only callers that pass no `fgRedPct`
    key fall back to the original whole-frame share.
    """
    found: dict[str, Any] | None = None
    for item in plate_info or []:
        try:
            in_frame = int(item.get("inFrame", 0))
            out_frame = int(item.get("outFrame", 0))
        except (TypeError, ValueError):
            continue
        # Later layers paint over earlier ones in `compose_shot`, so the last match wins.
        if in_frame <= frame < out_frame:
            found = item
    if found is None:
        return None
    if "fgRedPct" in found:
        fg_red = _finite(found.get("fgRedPct"), None)
        # A dull or dark crimson subject can fail the channel-ratio test (`R > G * 1.7`) while its
        # hue is unambiguously in the crimson band: a saturated plurality on the red hue is the same
        # evidence, so either measure can prove the plate is already the settled end state.
        fg_hue = _finite(found.get("fgCrimsonHuePct"), None)
        if fg_red is None and fg_hue is None:
            return None
        if fg_hue is not None and fg_hue >= FG_RED_PLATE_PCT:
            return True
        return fg_red is not None and fg_red >= FG_RED_PLATE_PCT
    return _finite(found.get("redPct"), 0.0) >= RED_PLATE_PCT


def _ramp_hue_converges(
    color: dict[str, Any],
    plate_info: list[dict[str, Any]] | None,
    end: int,
) -> bool:
    """True when `hueShift` has to reach 0 deg at `endLocal` instead of peaking there.

    The bench resolves every background sub-segment from a plate cut out of that beat, so the
    material under the ramp already carries the beat's *settled* palette: the crimson star, the red
    streak plate, the deep-red silhouette slab. A ramp measured as "cold start -> crimson end" is
    therefore already applied by the plate, and adding `hueShiftDeg` on top of it rotates red into
    green/yellow. The offset belongs at the window start: `(u - 1) * hueShiftDeg` cools the red
    material on frame one and lands back on its own color at `endLocal`.

    The exception is a plate that is still the *start* palette (cold, no crimson foreground):
    there the forward rotation `hueShiftDeg * u` is what walks the plate toward the reference's
    end hue, so it stays.
    """
    hue_end = _finite(color.get("hueShiftDeg"), 0.0)
    if abs(hue_end) < 0.5:
        return False
    crimson_start = _finite(color.get("crimsonMixStart"), 0.0)
    crimson_end = _finite(color.get("crimsonMixEnd"), crimson_start + _finite(color.get("crimsonMix"), 0.0))
    crimson_mix = _finite(color.get("crimsonMix"), crimson_end - crimson_start)
    toward_red = (crimson_end - crimson_start) > 0.01 or (
        str(color.get("direction") or "") == "warmer" and crimson_mix > 0.01
    )
    if not toward_red:
        return False
    crimson_end_plate = _plate_crimson_end(plate_info, end)
    if crimson_end_plate is not None:
        return crimson_end_plate
    # No plate evidence (plan-only / unit use): the prepared plates this bench renders track the
    # reference's settled palette, so converging at the end is the safe default.
    return True


def _frame_ramps(
    shot: dict[str, Any],
    frames: int,
    plate_info: list[dict[str, Any]] | None = None,
) -> list[dict[str, float]] | None:
    """Per-frame exposure/color ramp rows derived from `exposureRamp` / `colorRamp` metadata.

    The deconstruction pass reports a ramp as start/end frames plus end-state gains, never as a
    static palette. Rendering it as one hard grade would replace the reference's smooth relight with
    a pop, so the ramp is interpolated per frame (smoothstep inside the window, identity outside).

    `plate_info` describes the background sub-segments that will really render (`inFrame`,
    `outFrame`, `redPct`, plus `fgRedPct` for the saturated-foreground share). It drives two
    corrections:

    * hue direction (`_ramp_hue_converges`): a cold -> crimson ramp landing on crimson material
      has to converge to 0 deg at `endLocal`, never stack the full rotation on the red plate.
    * cross-segment leakage: once a ramp has settled, a later sub-segment that cut to fresh plate
      material (`inFrame > endLocal`) starts from an identity ramp, so the old plate's end state is
      not baked into an unrelated asset.

    Held frames are frozen last, because the hold gate compares a candidate frame to its
    predecessor: a ramp row on a hold has to be the previous row verbatim.
    """
    color = shot.get("colorRamp") if isinstance(shot.get("colorRamp"), dict) else None
    exposure = shot.get("exposureRamp") if isinstance(shot.get("exposureRamp"), dict) else None
    if frames <= 0 or (not color and not exposure):
        return None
    rows: list[dict[str, float]] = [_identity_ramp() for _ in range(frames)]
    segments = _sub_segments(shot)

    def _ramp_segment(meta: dict[str, Any]) -> dict[str, Any] | None:
        """The beat a ramp is scoped to, if the ramp carries a `segment` marker."""
        raw = meta.get("segment")
        if raw is None:
            return None
        index = int(_finite(raw, -1))
        return next(
            (seg for seg in segments if int(_finite(seg.get("index"), -1)) == index),
            None,
        )

    def _active(meta: dict[str, Any], frame: int) -> bool:
        segment = _ramp_segment(meta)
        if segment is not None and not (
            int(segment["startLocal"]) <= frame < int(segment["endLocalExclusive"])
        ):
            return False
        return True

    def _window(meta: dict[str, Any]) -> tuple[int, int]:
        start = int(_finite(meta.get("startLocal"), 0))
        end = int(_finite(meta.get("endLocal"), frames - 1))
        segment = _ramp_segment(meta)
        if segment is not None:
            # A beat-scoped ramp never reaches into a neighboring beat, even if its detected
            # window (or a stale recorded one) was expressed on the whole shot timeline.
            start = max(start, int(segment["startLocal"]))
            end = min(end, int(segment["endLocalExclusive"]) - 1)
        start = max(0, min(frames - 1, start))
        end = max(start, min(frames - 1, end))
        return start, end

    def _progress(frame: int, start: int, end: int) -> float:
        if frame <= start:
            return 0.0
        if frame >= end or end <= start:
            return 1.0
        u = (frame - start) / float(end - start)
        return u * u * (3.0 - 2.0 * u)

    color_crimson_end = 0.0
    if color:
        crimson_start = _finite(color.get("crimsonMixStart"), 0.0)
        color_crimson_end = _finite(
            color.get("crimsonMixEnd"), crimson_start + _finite(color.get("crimsonMix"), 0.0)
        )
    exposure_down = bool(exposure) and str(exposure.get("direction") or "") == "down"
    color_to_red = bool(color) and color_crimson_end >= 0.25
    # A whole-shot ramp can be detected across a stable bright neutral opening beat simply
    # because the later beat is dark/red. That opening beat did not participate in the
    # transition, so it must keep an identity grade instead of being pre-darkened/pre-reddened.
    # A large black door frame can pull the median below 80 even in daylight; a bright p90 with
    # almost no red still proves the beat is neutral rather than the start of the red/dark ramp.
    stable_neutral = [
        seg
        for seg in segments
        if (
            _finite((seg.get("colorSpec") or {}).get("p50"), 0.0) >= 80.0
            or _finite((seg.get("colorSpec") or {}).get("p90"), 0.0) >= 160.0
        )
        and _finite((seg.get("colorSpec") or {}).get("redPct"), 0.0) < 0.01
    ]
    guard_stable = bool(segments) and (
        (exposure_down and exposure is not None and exposure.get("segment") is None)
        or (color_to_red and color is not None and color.get("segment") is None)
    )
    protected_frames: set[int] = set()
    stable_prefix_end = 0
    if guard_stable:
        for seg in stable_neutral:
            protected_frames.update(
                range(
                    max(0, int(seg["startLocal"])),
                    min(frames, int(seg["endLocalExclusive"])),
                )
            )
        # Only a contiguous stable prefix shifts the ramp's onset. A stable beat in the middle
        # of the shot is still protected frame-by-frame below, but does not move the window.
        for seg in segments:
            if int(seg["startLocal"]) > stable_prefix_end:
                break
            if seg not in stable_neutral:
                break
            stable_prefix_end = max(stable_prefix_end, int(seg["endLocalExclusive"]))

    ramp_end = 0
    if exposure:
        start, end = _window(exposure)
        if guard_stable and exposure.get("segment") is None:
            start = max(start, stable_prefix_end)
        if end >= start:
            ramp_end = max(ramp_end, end)
            gain_end = max(0.05, _finite(exposure.get("brightnessGain"), 1.0))
            white_end = float(np.clip(_finite(exposure.get("whiteoutOpacity"), 0.0), 0.0, 1.0))
            # A whole-shot "down" ramp can be detected only because the later beats already cut to
            # settled crimson plate material. Multiplying `brightnessGain < 1.0` onto that plate
            # darkens an already dark-red end state twice, so the plate's settled crimson terminal
            # frame (and a protected bright neutral prefix) keeps an identity gain.
            whole_shot_down = exposure_down and exposure.get("segment") is None
            for f in range(frames):
                if not _active(exposure, f) or f in protected_frames:
                    continue
                if (
                    whole_shot_down
                    and gain_end < 1.0
                    and (f in protected_frames or _plate_crimson_end(plate_info, f) is True)
                ):
                    continue
                u = _progress(f, start, end)
                rows[f]["gain"] *= 1.0 + (gain_end - 1.0) * u
                rows[f]["whiteout"] = max(rows[f]["whiteout"], white_end * u)
    if color:
        start, end = _window(color)
        if guard_stable and color.get("segment") is None:
            start = max(start, stable_prefix_end)
        if end >= start:
            ramp_end = max(ramp_end, end)
            hue_end = _finite(color.get("hueShiftDeg"), 0.0)
            crimson_start = _finite(color.get("crimsonMixStart"), 0.0)
            crimson_end = _finite(color.get("crimsonMixEnd"), crimson_start + _finite(color.get("crimsonMix"), 0.0))
            crimson_mix = _finite(color.get("crimsonMix"), crimson_end - crimson_start)
            converge = _ramp_hue_converges(color, plate_info, end)
            for f in range(frames):
                if not _active(color, f) or f in protected_frames:
                    continue
                u = _progress(f, start, end)
                rows[f]["hueShift"] += hue_end * ((u - 1.0) if converge else u)
                rows[f]["crimson"] = max(rows[f]["crimson"], crimson_mix * u)

    # A ramp belongs to the plate it was measured on. A sub-segment that starts at or after the
    # ramp settled is different material and must render without the old end state on top of it.
    cuts = sorted(
        {
            int(_finite(item.get("inFrame"), 0))
            for item in (plate_info or [])
            if int(_finite(item.get("inFrame"), 0)) > 0
            and int(_finite(item.get("inFrame"), 0)) >= ramp_end
        }
    )
    if cuts:
        for f in range(cuts[0], frames):
            rows[f] = _identity_ramp()

    holds = {int(h) for h in (shot.get("holdsLocal") or []) if str(h).lstrip("-").isdigit()}
    for h in sorted(holds):
        if 1 <= h < frames:
            rows[h] = dict(rows[h - 1])
    return rows


def apply_frame_ramp(frame_bgr: np.ndarray, ramp: dict[str, float] | None) -> np.ndarray:
    """Apply one interpolated ramp row: exposure gain, whiteout, hue rotation, crimson mix."""
    if not ramp:
        return frame_bgr
    gain = _finite(ramp.get("gain"), 1.0)
    white = float(np.clip(_finite(ramp.get("whiteout"), 0.0), 0.0, 1.0))
    hue = _finite(ramp.get("hueShift"), 0.0)
    crimson = _finite(ramp.get("crimson"), 0.0)
    if abs(gain - 1.0) < 1e-3 and white <= 1e-3 and abs(hue) < 0.5 and crimson <= 1e-3:
        return frame_bgr
    out = frame_bgr.astype(np.float32)
    if abs(gain - 1.0) >= 1e-3:
        out = out * gain
    if abs(hue) >= 0.5:
        hsv = cv2.cvtColor(np.clip(out, 0, 255).astype(np.uint8), cv2.COLOR_BGR2HSV).astype(np.float32)
        # OpenCV hue is 0..180 for 0..360 degrees.
        hsv[..., 0] = np.mod(hsv[..., 0] + hue * 0.5, 180.0)
        out = cv2.cvtColor(np.clip(hsv, 0, 255).astype(np.uint8), cv2.COLOR_HSV2BGR).astype(np.float32)
    if crimson > 1e-3:
        luma = out @ np.array([0.114, 0.587, 0.299], dtype=np.float32)
        weight = np.clip(1.0 - luma / 205.0, 0.0, 1.0)
        out[..., 2] += crimson * 120.0 * weight
        out[..., 1] -= crimson * 30.0 * weight
        out[..., 0] -= crimson * 30.0 * weight
    if white > 1e-3:
        out = out * (1.0 - white) + 255.0 * white
    return np.clip(out, 0, 255).astype(np.uint8)


def _sub_segments(shot: dict[str, Any]) -> list[dict[str, Any]]:
    """Return well-formed temporal sub-beats sorted by start frame (empty for single-beat shots)."""
    segments: list[dict[str, Any]] = []
    for seg in shot.get("subSegments") or []:
        if not isinstance(seg, dict):
            continue
        try:
            start = int(seg.get("startLocal") or 0)
            end = int(seg.get("endLocalExclusive") or 0)
        except (TypeError, ValueError):
            continue
        if end - start >= 1:
            segments.append({**seg, "startLocal": start, "endLocalExclusive": end})
    segments.sort(key=lambda s: s["startLocal"])
    return segments if len(segments) > 1 else []


def _segment_anchor(seg: dict[str, Any], anchors: list[dict[str, Any]]) -> dict[str, Any] | None:
    """Pick the pose anchor that describes *seg* (declared anchor, else first inside the range)."""
    anchor_local = seg.get("anchorLocal")
    for anchor in anchors:
        if anchor_local is not None and int(_finite(anchor.get("localFrame"), -1)) == int(_finite(anchor_local, -2)):
            return anchor
    for anchor in anchors:
        local = int(_finite(anchor.get("localFrame"), -1))
        if seg["startLocal"] <= local < seg["endLocalExclusive"]:
            return anchor
    return None


def _trim_bounds(start: int, end: int, frames: int, holds: set[int]) -> tuple[int, int]:
    """Clamp a layer span into the shot and off held frames so the hold gate stays clean."""
    start = max(0, min(max(0, frames - 1), int(start)))
    end = max(start + 1, min(frames, int(end)))
    for _ in range(3):
        if start in holds and start + 1 < end:
            start += 1
        if (end - 1) in holds and end - 1 > start:
            end -= 1
    return start, end


def _shift_pm(pm: dict[str, Any] | None, offset: int) -> dict[str, Any] | None:
    """Rebase a sub-segment parametric curve (local f=0 at segment start) onto the shot timeline."""
    if not pm or not offset:
        return pm
    keys = []
    for key in pm.get("keyframes") or []:
        keys.append({**key, "f": int(_finite(key.get("f"), 0)) + int(offset)})
    # Drop any segment-local evaluated trajectory: it is not on the shot timeline.
    return {**pm, "keyframes": keys, "trajectory": None}


def _is_uniform_knot(pm: dict[str, Any] | None, in_frame: int, out_frame: int) -> bool:
    """True when the curve is just two endpoints spanning the whole layer (a constant-velocity ramp)."""
    if not pm:
        return False
    frames = sorted({int(_finite(k.get("f"), 0)) for k in (pm.get("keyframes") or []) if k.get("f") is not None})
    if len(frames) != 2:
        return False
    return frames[0] <= in_frame and frames[1] >= max(in_frame, out_frame - 1)


def _shape_track_for_energy(
    traj: list[dict[str, float]],
    in_frame: int,
    out_frame: int,
    profile: dict[str, Any] | None,
    uniform_knots: bool,
) -> tuple[list[dict[str, float]], list[int]]:
    """Bend a 2-knot uniform ramp into the burst rhythm recorded in `motionEnergyProfile`.

    With only two uniform knots a beat plays as a constant-velocity ramp, which reads as a slow
    drift instead of the reference's whip. Sampling the recorded peak frames with an energy-shaped
    progress restores acceleration while keeping the same start/end pose.
    """
    if not profile or not uniform_knots:
        return traj, []
    curve = str(profile.get("recommendedCurve") or "")
    if curve not in ("exponential_burst", "whip_stepped", "smooth"):
        return traj, []
    peaks = sorted(
        {
            int(_finite(p, -1))
            for p in (profile.get("peakFramesLocal") or [])
            if in_frame < int(_finite(p, -1)) < out_frame
        }
    )
    if not peaks:
        return traj, []
    a = max(0, int(in_frame))
    b = min(len(traj) - 1, int(out_frame) - 1)
    if b - a < 6:
        return traj, []
    start_row, end_row = traj[a], traj[b]
    shaped = [dict(row) for row in traj]
    key_times: set[int] = {a, b}
    fields = ("offsetX", "offsetY", "scale", "rot")
    for peak in peaks:
        u = (peak - a) / float(b - a)
        if curve == "exponential_burst":
            progress = 1.0 - (1.0 - u) ** 2.2
        elif curve == "whip_stepped":
            progress = max(0.0, min(1.0, (u - 0.12) / 0.5))
        else:
            progress = u * u * (3.0 - 2.0 * u)
        peak_row = {
            field: start_row[field] + (end_row[field] - start_row[field]) * progress for field in fields
        }
        shaped[peak] = peak_row
        settle = min(b, peak + max(2, (b - peak) // 3))
        if settle > peak:
            for field in fields:
                shaped[settle][field] = peak_row[field] + (traj[settle][field] - peak_row[field]) * 0.5
            key_times.add(settle)
        key_times.add(peak)
    return shaped, sorted(k for k in key_times if 0 <= k < len(traj))


def _shot_number(shot: dict[str, Any]) -> int | None:
    """Numeric shot id (`S24` -> 24) used to reject raw assets tagged for another shot."""
    match = re.search(r"(\d+)", str(shot.get("shotId") or shot.get("name") or ""))
    return int(match.group(1)) if match else None


def _shot_tag_allowed(path: str | Path, shot_number: int | None) -> bool:
    """False when a raw asset is explicitly tagged for a different shot.

    `gpt_s25_hughie_cutout.png` is never an S04 layer, however well its global luma happens to
    match; untagged files make no cross-shot claim and stay eligible.
    """
    if shot_number is None:
        return True
    tags = _seedream_assets().extract_shot_tags(Path(str(path)).name)
    return not tags or int(shot_number) in tags


def _read_rgb(path: Path) -> np.ndarray | None:
    """Read an image as RGB, the channel order `seedream_assets` metrics expect."""
    image = read_image(path, cv2.IMREAD_COLOR)
    return None if image is None else cv2.cvtColor(image, cv2.COLOR_BGR2RGB)


def _stem_global_frame(stem: str) -> int | None:
    """Anchor frame encoded in a supplement stem (`S04_a00_f719_decomp` -> 719)."""
    matches = re.findall(r"_f(\d{2,6})(?:_|$)", str(stem))
    return int(matches[-1]) if matches else None


def _segment_index_for_local(shot: dict[str, Any], local: int | None) -> int | None:
    """Map a shot-local frame onto the sub-beat that contains it."""
    if local is None:
        return None
    for seg in _sub_segments(shot):
        if int(seg["startLocal"]) <= int(local) < int(seg["endLocalExclusive"]):
            return int(_finite(seg.get("index"), 0))
    return None


def _supplement_segment(
    shot: dict[str, Any],
    summary: dict[str, Any] | None,
    stem: str,
) -> tuple[int | None, int | None]:
    """Resolve `(segment index, anchor local)` from layer metadata or the stem's frame token."""
    summary = summary or {}
    local: int | None = None
    for key in ("anchorLocal", "localFrame", "midAnchorLocal"):
        if summary.get(key) is not None:
            local = int(_finite(summary.get(key), -1))
            break
    start = int(shot.get("startFrame") or 0)
    if local is None:
        global_frame = summary.get("globalFrame")
        if global_frame is None:
            global_frame = _stem_global_frame(stem)
        if global_frame is not None:
            local = int(_finite(global_frame, -1)) - start
    segment = None
    for key in ("segment", "subSegment", "subSegmentIndex"):
        if summary.get(key) is not None:
            segment = int(_finite(summary.get(key), -1))
            break
    if segment is None:
        segment = _segment_index_for_local(shot, local)
    if local is not None and not (0 <= local < int(shot.get("durationFrames") or 0)):
        local = None
    return segment, local


def _supplement_record(
    path: Path,
    kind: str,
    stem: str,
    segment: int | None,
    anchor_local: int | None,
    bounds: dict[str, Any] | None,
    pixels: int,
    z_index: int | None = None,
    origin: str | None = None,
) -> dict[str, Any]:
    return {
        "path": str(path),
        "origin": origin or ("supplement_bg" if kind == "bg" else "supplement_fg"),
        "kind": kind,
        "stem": stem,
        "segment": segment,
        "anchorLocal": anchor_local,
        "bounds": bounds,
        "pixels": int(pixels),
        "zIndex": z_index,
    }


def load_supplement_assets(
    supplement_dir: Path | None,
    decon: dict[str, Any],
    shots: list[dict[str, Any]],
    extra_dirs: list[Path] | None = None,
) -> dict[str, dict[str, list[dict[str, Any]]]]:
    """Load Seedream-supplemented layers from `<stem>_layers/<stem>_layers.json` or `<stem>.png`.

    The loader is shot-agnostic: a supplement belongs to a shot only through an explicit `shotId`
    or a numeric shot tag in its stem/parent directory, and to a sub-beat through metadata or the
    `_fNNN` anchor-frame token. Untagged files are ignored rather than guessed into a shot.

    `extra_dirs` are additional asset drops scanned for shot-tagged PNGs without the
    `direct_tokens` name filter, so historical names such as `gpt_s04_blue_star_rgba.png` still
    load. A real alpha channel there is a foreground sprite at any size, while an opaque file must
    still be exactly the canvas to count as a plate. Extra records are marked `extra_asset` so they
    get the same-shot bonus, not the Seedream verification bonus, and tiny alpha fragments are
    dropped rather than competing with a prepared part.
    """
    empty: dict[str, dict[str, list[dict[str, Any]]]] = {}
    supplement_dir = Path(supplement_dir) if supplement_dir is not None else None
    if supplement_dir is not None and not supplement_dir.is_dir():
        supplement_dir = None
    extras = [Path(d) for d in (extra_dirs or []) if d is not None]
    extras = [d for d in extras if d.is_dir()]
    if supplement_dir is None and not extras:
        return empty
    meta_roots = [supplement_dir] if supplement_dir is not None else []
    width = int(decon.get("width") or 0)
    height = int(decon.get("height") or 0)
    by_id = {normalize_shot_id(str(s.get("shotId") or s.get("name"))): s for s in shots}
    seedream = _seedream_assets()
    loaded: dict[str, dict[str, list[dict[str, Any]]]] = {
        shot_id: {"bg": [], "fg": []} for shot_id in by_id
    }
    seen: set[tuple[str, str]] = set()

    def resolve_shot(
        summary: dict[str, Any] | None,
        stem: str,
        parent_names: list[str],
    ) -> tuple[str, dict[str, Any]] | None:
        explicit = (summary or {}).get("shotId") or (summary or {}).get("shot")
        tags: set[int] = set()
        if explicit:
            tags |= seedream.extract_shot_tags(str(explicit))
        for text in (stem, *parent_names):
            tags |= seedream.extract_shot_tags(str(text))
        for tag in sorted(tags):
            shot_id = normalize_shot_id(f"S{tag:02d}")
            if shot_id in by_id:
                return shot_id, by_id[shot_id]
        return None

    def add(shot_id: str, record: dict[str, Any]) -> None:
        # Resolved paths keep `--extra-assets-dir` from re-adding a file `--supplement-dir` already
        # loaded when one root is nested in the other or passed with a different spelling.
        key = (shot_id, str(Path(record["path"]).resolve()))
        if key in seen:
            return
        seen.add(key)
        loaded[shot_id][record["kind"]].append(record)

    # Standard Seedream output: `<stem>_layers/<stem>_layers.json` with per-layer canvas files.
    for meta_root in meta_roots:
        for meta_path in sorted(meta_root.rglob("*.json")):
            name = meta_path.name
            if name.endswith("_layers.json"):
                stem = name[: -len("_layers.json")]
            elif name.endswith(".json"):
                stem = meta_path.stem
            else:
                continue
            try:
                summary = read_json(meta_path)
            except (OSError, json.JSONDecodeError):
                continue
            resolved = resolve_shot(summary, stem, [meta_path.parent.name, meta_path.parent.parent.name])
            if resolved is None:
                continue
            shot_id, shot = resolved
            segment, anchor_local = _supplement_segment(shot, summary, stem)
            layers = [row for row in (summary.get("layers") or []) if isinstance(row, dict)]
            for index, layer in enumerate(layers):
                raw_path = layer.get("canvasFile") or layer.get("trimFile") or layer.get("rawFile")
                if not raw_path:
                    continue
                path = resolve_path(str(raw_path), meta_root, meta_path.parent, *((meta_path.parent.parent,)))
                if path is None:
                    path = Path(str(raw_path))
                    if not path.is_absolute():
                        path = (meta_path.parent / path).resolve()
                    if not path.is_file():
                        continue
                z_index = int(_finite(layer.get("zIndex"), index))
                kind = "bg" if z_index <= 0 else "fg"
                bounds = layer.get("tightBounds") if isinstance(layer.get("tightBounds"), dict) else None
                pixels = int(_finite(bounds.get("width"), 0)) * int(_finite(bounds.get("height"), 0)) if bounds else 0
                add(
                    shot_id,
                    _supplement_record(path, kind, stem, segment, anchor_local, bounds, pixels, z_index),
                )

    # A directly returned plate/cutout (`<stem>.png`) is eligible only at exact target size.
    direct_tokens = ("seedream", "supplement", "clean", "decomp", "layers", "plate", "fg", "cutout", "background")
    skip_suffixes = ("_canvas.png", "_trim.png", "_raw.png", "_composite_check.png")

    def add_png(
        png_path: Path,
        require_canvas: bool,
        token_filter: tuple[str, ...] | None,
        origin: str | None = None,
        drop_tiny_alpha: bool = False,
    ) -> None:
        """Record one loose PNG, or skip it when it cannot be a layer of a target shot.

        `require_canvas` is the `--supplement-dir` contract: those files are canvas-registered
        layers, so even a cutout has to cover the frame. Extra asset dirs pass False, where an alpha
        sprite may be any size (`gpt_s04_blue_star_rgba.png` is a star, not a 1280x720 plate) but an
        opaque file still has to be exactly the canvas or it would stretch across the frame.
        """
        lower = png_path.name.lower()
        if lower.endswith(skip_suffixes):
            return
        if token_filter is not None and not any(token in lower for token in token_filter):
            return
        resolved = resolve_shot(None, png_path.stem, [png_path.parent.name, png_path.parent.parent.name])
        if resolved is None:
            return
        shot_id, shot = resolved
        image = read_image(png_path, cv2.IMREAD_UNCHANGED)
        if image is None:
            return
        if require_canvas and width > 0 and height > 0 and (image.shape[1] != width or image.shape[0] != height):
            return
        has_alpha = image.ndim == 3 and image.shape[2] >= 4 and float(np.mean(image[:, :, 3] < 250)) > 0.002
        if not has_alpha and width > 0 and height > 0 and (image.shape[1] != width or image.shape[0] != height):
            return
        segment, anchor_local = _supplement_segment(shot, None, png_path.stem)
        bounds = None
        pixels = int(image.shape[0] * image.shape[1])
        if has_alpha:
            alpha = image[:, :, 3]
            if (
                drop_tiny_alpha
                and float(np.count_nonzero(alpha > 8)) / float(alpha.size)
                < EXTRA_FG_MIN_OPAQUE_FRACTION
            ):
                return
            ys, xs = np.nonzero(alpha > 8)
            if xs.size > 0:
                bx0, bx1 = int(xs.min()), int(xs.max()) + 1
                by0, by1 = int(ys.min()), int(ys.max()) + 1
                bounds = {
                    "x": bx0,
                    "y": by0,
                    "width": max(1, bx1 - bx0),
                    "height": max(1, by1 - by0),
                    "canvasWidth": int(image.shape[1]),
                    "canvasHeight": int(image.shape[0]),
                }
                pixels = int((bx1 - bx0) * (by1 - by0))
        add(
            shot_id,
            _supplement_record(
                png_path,
                "fg" if has_alpha else "bg",
                png_path.stem,
                segment,
                anchor_local,
                bounds,
                pixels,
                origin=origin,
            ),
        )

    for meta_root in meta_roots:
        for png_path in sorted(meta_root.rglob("*.png")):
            add_png(png_path, True, direct_tokens)

    # Extra asset drops keep the shot-tag isolation but not the historical name filter: a
    # `gpt_s04_*_rgba.png` cutout belongs to S04 even though its name never says "seedream".
    for extra_dir in extras:
        for png_path in sorted(extra_dir.rglob("*.png")):
            add_png(
                png_path.resolve(),
                False,
                None,
                origin="extra_asset",
                drop_tiny_alpha=True,
            )
    return loaded


def _supplement_for_shot(
    supplements: dict[str, dict[str, list[dict[str, Any]]]] | None,
    shot: dict[str, Any],
) -> dict[str, list[dict[str, Any]]]:
    if not supplements:
        return {}
    return supplements.get(normalize_shot_id(str(shot.get("shotId") or shot.get("name"))), {})


# ------------------------------------------------------ Seedream supplement manifest


def _shot_needs_fg_supplement(shot: dict[str, Any]) -> bool:
    """True for a shot that declares an independent foreground but never got one separated.

    A beat without a color-separated cutout can only render as a plate, so it is a valid Seedream
    layer-decomposition candidate even when the plate itself matches its anchor.
    """
    if not (shot.get("hasIndependentFgMotion") or shot.get("needsLayerDecomp")):
        return False
    prepared = shot.get("preparedAssets") or {}
    return not (prepared.get("fgCutout") or prepared.get("fgParts"))


def _segment_reference_frames(
    seg: dict[str, Any],
    anchors: list[dict[str, Any]],
    bases: tuple[Path, ...],
) -> list[dict[str, Any]]:
    """Every frame that describes a beat, midpoint anchor first.

    One beat is not described by one lucky frame: `midAnchorPath` shows what the beat actually looks
    like, while the declared anchor and the first/last pose inside the span show its ends. A plate can
    match an end pose and still be wrong for the middle, so all of them are kept for matching.
    """
    frames: list[dict[str, Any]] = []
    seen: set[str] = set()

    def add(raw: Any, local: int, role: str, is_mid: bool) -> None:
        path = resolve_path(str(raw) if raw else None, *bases)
        if path is None or str(path) in seen:
            return
        seen.add(str(path))
        frames.append({"path": str(path), "local": int(local), "role": role, "mid": is_mid})

    add(seg.get("midAnchorPath"), int(_finite(seg.get("midAnchorLocal"), -1)), "mid", True)
    declared = _segment_anchor(seg, anchors)
    if declared is not None:
        add(
            declared.get("cleanPath"),
            int(_finite(declared.get("localFrame"), -1)),
            str(declared.get("role") or "anchor"),
            False,
        )
    primary = next((a for a in anchors if str(a.get("role")) == "primary"), None)
    if primary is not None:
        add(
            primary.get("cleanPath"),
            int(_finite(primary.get("localFrame"), -1)),
            "primary",
            False,
        )
    inside = sorted(
        (
            anchor
            for anchor in anchors
            if seg["startLocal"] <= int(_finite(anchor.get("localFrame"), -1)) < seg["endLocalExclusive"]
        ),
        key=lambda anchor: int(_finite(anchor.get("localFrame"), 0)),
    )
    if inside:
        for edge, role in ((inside[0], "start"), (inside[-1], "end")):
            add(edge.get("cleanPath"), int(_finite(edge.get("localFrame"), -1)), role, False)
    return frames


def _segment_anchor_paths(
    seg: dict[str, Any],
    anchors: list[dict[str, Any]],
    bases: tuple[Path, ...],
) -> list[str]:
    """The beat's reference frames, midpoint anchor first (what the beat actually looks like)."""
    return [frame["path"] for frame in _segment_reference_frames(seg, anchors, bases)]


def _anchor_frame_is_clear(path: str) -> bool:
    """Reject a black/white flash or an empty transition frame as a redraw reference."""
    image = read_image(Path(path), cv2.IMREAD_COLOR)
    if image is None or image.size == 0:
        return False
    small = cv2.resize(image, (64, 36), interpolation=cv2.INTER_AREA)
    luma = float(cv2.cvtColor(small, cv2.COLOR_BGR2GRAY).mean())
    return SEEDREAM_SUPPLEMENT_MIN_ANCHOR_LUMA <= luma <= SEEDREAM_SUPPLEMENT_MAX_ANCHOR_LUMA


def _supplement_reference_frame(
    readings: list[dict[str, Any]],
    clear: dict[str, bool],
) -> dict[str, Any]:
    """Frame a Wave 1 redraw should reference for one beat.

    `midAnchorPath` is what the beat actually looks like, so it wins whenever it is a clear frame.
    Otherwise the clear frame the plate matches worst is used: redrawing the pose the plate already
    resembles would just reproduce the current mistake.
    """
    usable = [reading for reading in readings if clear.get(reading["path"], False)]
    mid = next((reading for reading in usable if reading["mid"]), None)
    if mid is not None:
        return mid
    pool = usable or readings
    return min(pool, key=lambda reading: (reading["score"], reading["edgeDice"], reading["histCorr"]))


def _segment_anchor_local(
    seg: dict[str, Any],
    anchors: list[dict[str, Any]],
    frames: int,
) -> int:
    """Shot-local frame that best represents the beat, used in the supplement stem."""
    anchor = _segment_anchor(seg, anchors)
    candidates = [
        _finite((anchor or {}).get("localFrame"), -1),
        _finite(seg.get("anchorLocal"), -1),
        _finite(seg.get("midAnchorLocal"), -1),
    ]
    for raw in candidates:
        local = int(raw)
        if 0 <= local < max(1, frames):
            return local
    return max(0, min(max(0, frames - 1), int(seg["startLocal"])))


def _best_segment_plate_match(
    shot: dict[str, Any],
    seg: dict[str, Any],
    bases: tuple[Path, ...],
    supplement: dict[str, list[dict[str, Any]]],
    width: int,
    height: int,
) -> dict[str, Any] | None:
    """Best opaque plate for one beat, scored against every reference frame of that beat.

    Only canvas-shaped opaque plates are compared (an alpha cutout has no full-frame layout to
    correlate), and a supplement resolved for another beat is never counted as covering this one.
    The plate is still chosen by its strongest single-frame score, but the beat's reported match is
    the worst per-metric reading across `midAnchorPath` and the beat's own pose anchors: a plate that
    only resembles one edge pose is not covering the beat, and must not pass as a match.
    """
    anchors = [a for a in (shot.get("poseAnchors") or []) if isinstance(a, dict)]
    frames = _segment_reference_frames(seg, anchors, bases)
    if not frames:
        return None
    clear = {frame["path"]: _anchor_frame_is_clear(frame["path"]) for frame in frames}
    seg_index = int(_finite(seg.get("index"), 0))
    seedream = _seedream_assets()
    best: dict[str, Any] | None = None
    for candidate in _bg_asset_candidates(shot, bases, supplement):
        if candidate.get("segment") is not None and int(candidate["segment"]) != seg_index:
            continue
        if _load_plate_asset(candidate["path"], width, height) is None:
            continue
        readings: list[dict[str, Any]] = []
        for frame in frames:
            try:
                metrics = seedream.visual_metrics(Path(candidate["path"]), Path(frame["path"]))
            except (cv2.error, OSError, RuntimeError, ValueError):
                continue
            rgb = _finite(metrics.get("rgbCorr"), 0.0)
            hist = _finite(metrics.get("histCorr"), 0.0)
            readings.append(
                {
                    **frame,
                    "rgbCorr": rgb,
                    "histCorr": hist,
                    "edgeDice": _finite(metrics.get("edgeDice"), 0.0),
                    "score": round(0.65 * rgb + 0.35 * max(0.0, hist), 4),
                }
            )
        if not readings:
            continue
        top = max(readings, key=lambda reading: reading["score"])
        if best is not None and top["score"] <= best["score"]:
            continue
        worst = min(readings, key=lambda reading: (reading["score"], reading["edgeDice"], reading["histCorr"]))
        reference = _supplement_reference_frame(readings, clear)
        keys = ("path", "role", "local", "rgbCorr", "histCorr", "edgeDice", "score")
        best = {
            "path": candidate["path"],
            "origin": candidate.get("origin"),
            "anchor": reference["path"],
            "anchorRole": reference["role"],
            # Worst per-metric reading across the beat's own anchors: the gate must see the frame the
            # plate fails, not only the one it happens to match.
            "rgbCorr": round(min(reading["rgbCorr"] for reading in readings), 4),
            "histCorr": round(min(reading["histCorr"] for reading in readings), 4),
            "edgeDice": round(min(reading["edgeDice"] for reading in readings), 4),
            "score": top["score"],
            "best": {key: top[key] for key in keys},
            "worst": {key: worst[key] for key in keys},
            "anchors": [
                {
                    key: reading[key]
                    for key in ("path", "role", "local", "mid", "rgbCorr", "histCorr", "edgeDice", "score")
                }
                for reading in readings
            ],
        }
    return best


def _supplement_stem(shot: dict[str, Any], seg_index: int, global_frame: int) -> str:
    """Stem that `load_supplement_assets` can map back: `sNN` shot tag plus the `_fNNN` anchor."""
    number = _shot_number(shot)
    if number is not None:
        tag = f"s{number:02d}"
    else:
        raw_id = str(shot.get("shotId") or shot.get("name") or "shot").lower()
        tag = re.sub(r"[^a-z0-9]+", "_", raw_id).strip("_") or "shot"
    return f"seedream_{tag}_seg{seg_index:02d}_f{int(global_frame)}"


def _supplement_prompt(shot_id: str, seg_index: int, anchor_local: int, role: str) -> str:
    if role == "redraw":
        return (
            "Redraw this video beat as a clean compositing plate. Preserve the exact camera framing, "
            "composition, palette, lighting and every visible subject of the reference frame; remove "
            "subtitles, captions, logos, watermarks and UI overlays. Do not add new subjects or text. "
            f"Shot {shot_id}, sub-beat {seg_index}, anchor local frame {anchor_local}."
        )
    return (
        "Decompose this frame into aligned compositing layers: one fully opaque background plate plus "
        "separate foreground layers for each independently moving subject. Keep the original framing, "
        "colors and lighting, keep every layer registered to the source frame, and remove subtitles, "
        "logos and UI overlays. "
        f"Shot {shot_id}, sub-beat {seg_index}, anchor local frame {anchor_local}."
    )


def emit_seedream_supplement_manifest(
    shots: list[dict[str, Any]],
    decon: dict[str, Any],
    decon_path: Path,
    manifest_path: Path,
    supplement_dir: Path | None = None,
    supplements: dict[str, dict[str, list[dict[str, Any]]]] | None = None,
) -> dict[str, Any]:
    """Write a `seedream_client.py batch` manifest for beats that need better visual coverage.

    A sub-beat is exported when its best opaque plate disagrees with any reference frame of the beat
    - `midAnchorPath`, the declared anchor, or the first/last pose inside the span - on ``rgbCorr
    < 0.55``, ``histCorr < 0.45`` or ``edgeDice < 0.22``, or when no plate is usable at all, or when
    the shot declares an independent foreground that was never separated. Each exported beat gets the
    standard two-stage pair:

    * Wave 1 - ``seedream/5-5-image-to-image`` redraw of the beat's reference frame (`refs:
      [reference_path]`, ``clean_ui: true``), saved as ``<stem>.png``;
    * Wave 2 - ``seedream/5-5-layer-decomposition`` for ``<stem>.png`` with ``max_images: 3``.

    The reference is the beat's clear `midAnchorPath` when it has one, otherwise the clear frame the
    plate matches worst, so the redraw targets the pose/palette the current plate misses rather than
    the one it already reproduces. The stem's `_fNNN` token follows that reference frame because
    `load_supplement_assets` maps supplements back to a beat through it.

    Every item keeps the fields `seedream_client.run_batch()` reads (`stem`, `model`, `prompt`,
    `refs`/`image`, `clean_ui`, `max_images`, `target_size`), plus `shotId`/`segment` metadata.
    `outDir` defaults to `--supplement-dir` so a later bench run picks the layers up automatically.
    """
    manifest_path = Path(manifest_path)
    width = int(decon.get("width") or 1280)
    height = int(decon.get("height") or 720)
    decon_dir = decon_path.parent
    bases = (decon_dir, decon_dir.parent, TOOL_DIR.parent)
    out_dir = (
        Path(supplement_dir).resolve()
        if supplement_dir is not None
        else (manifest_path.parent / "seedream_supplements").resolve()
    )
    items: list[dict[str, Any]] = []
    for shot in shots:
        shot_id = str(shot.get("shotId") or shot.get("name"))
        shot_number = _shot_number(shot)
        start_frame = int(shot.get("startFrame") or 0)
        frames = int(
            shot.get("durationFrames")
            or (int(shot.get("endFrameExclusive") or 0) - start_frame)
            or 0
        )
        anchors = [a for a in (shot.get("poseAnchors") or []) if isinstance(a, dict)]
        segments = _sub_segments(shot)
        if not segments:
            segments = [
                {
                    "index": 0,
                    "startLocal": 0,
                    "endLocalExclusive": max(1, frames),
                    "anchorLocal": next(
                        (int(_finite(a.get("localFrame"), 0)) for a in anchors if str(a.get("role")) == "primary"),
                        0,
                    ),
                }
            ]
        supplement = _supplement_for_shot(supplements, shot)
        needs_fg = _shot_needs_fg_supplement(shot)
        for seg in segments:
            seg_index = int(_finite(seg.get("index"), 0))
            anchor_local = _segment_anchor_local(seg, anchors, frames)
            anchor_paths = _segment_anchor_paths(seg, anchors, bases)
            if not anchor_paths:
                continue
            match = _best_segment_plate_match(shot, seg, bases, supplement, width, height)
            low_match = (
                match is None
                or match["rgbCorr"] < SEEDREAM_SUPPLEMENT_MIN_RGB_CORR
                or match["histCorr"] < SEEDREAM_SUPPLEMENT_MIN_HIST_CORR
                or match["edgeDice"] < SEEDREAM_SUPPLEMENT_MIN_EDGE_DICE
            )
            if not (low_match or needs_fg):
                continue
            reference = (match or {}).get("anchor") or anchor_paths[0]
            # Keep the `_fNNN` stem token on the frame that was actually redrawn: `load_supplement_assets`
            # maps a supplement back to a beat through it, and the mid anchor can differ from the
            # beat's declared anchor frame.
            reference_local = next(
                (
                    int(reading["local"])
                    for reading in (match or {}).get("anchors") or []
                    if reading["path"] == reference
                ),
                -1,
            )
            if 0 <= reference_local < max(1, frames):
                anchor_local = reference_local
            stem = _supplement_stem(shot, seg_index, start_frame + anchor_local)
            target_size = [width, height]
            items.append(
                {
                    "stem": stem,
                    "shotId": shot_id,
                    "shotTag": shot_number,
                    "segment": seg_index,
                    "anchorLocal": anchor_local,
                    "model": "seedream/5-5-image-to-image",
                    "prompt": _supplement_prompt(shot_id, seg_index, anchor_local, "redraw"),
                    "refs": [reference],
                    "clean_ui": True,
                    "size": "1.5K",
                    "target_size": target_size,
                    "wave": 1,
                    "reason": "missing_fg" if not low_match else "low_match",
                    "match": match,
                }
            )
            items.append(
                {
                    "stem": f"{stem}_decomp",
                    "shotId": shot_id,
                    "shotTag": shot_number,
                    "segment": seg_index,
                    "anchorLocal": anchor_local,
                    "model": "seedream/5-5-layer-decomposition",
                    "prompt": _supplement_prompt(shot_id, seg_index, anchor_local, "decompose"),
                    "image": f"{stem}.png",
                    "max_images": SEEDREAM_SUPPLEMENT_MAX_LAYERS,
                    "size": "1.5K",
                    "target_size": target_size,
                    "wave": 2,
                }
            )
    manifest = {
        "generatedBy": "bench_4shot.py",
        "decon": str(decon_path),
        "outDir": str(out_dir),
        "targetSize": [width, height],
        "shotIds": [str(s.get("shotId") or s.get("name")) for s in shots],
        "items": items,
    }
    write_json(manifest_path, manifest)
    return manifest


def _fg_asset_candidates(
    shot: dict[str, Any],
    bases: tuple[Path, ...],
    supplement: dict[str, list[dict[str, Any]]] | None = None,
) -> list[dict[str, Any]]:
    """Collect prepared / supplement / same-shot / matched assets that could cover one sub-beat.

    Shot tags are enforced on every raw asset, and `matchedAssets` is only a fallback when the
    shot has no prepared or same-shot material of its own: `finale-chin.png`, `plane.png` and
    `boots-cape.png` are layout look-alikes from other beats, not layers of this shot.
    """
    prepared = shot.get("preparedAssets") or {}
    shot_number = _shot_number(shot)
    asset_dirs: list[Path] = []
    source_plate = resolve_path(prepared.get("sourcePlate"), *bases)
    if source_plate is not None:
        asset_dirs.append(source_plate.parent)
    bg_clean = resolve_path(prepared.get("bgClean"), *bases)
    if bg_clean is not None:
        asset_dirs.append(bg_clean.parent)
    match_meta: dict[str, dict[str, Any]] = {}
    for meta in shot.get("matchedAssets") or []:
        if not isinstance(meta, dict) or not meta.get("path"):
            continue
        resolved = resolve_path(str(meta["path"]), *bases)
        if resolved is not None:
            match_meta[str(resolved)] = meta
            asset_dirs.append(resolved.parent)

    same_shot = [str(name) for name in (prepared.get("sameShotAssets") or []) if name]
    own_cutouts = [prepared.get("fgCutout")] + [
        part for part in (prepared.get("fgParts") or []) if isinstance(part, dict)
    ]
    allow_matched = not (same_shot or any(own_cutouts))

    candidates: list[dict[str, Any]] = []
    seen: set[str] = set()

    def add(
        raw: Any,
        origin: str,
        meta: dict[str, Any] | None = None,
        pixels: int = 0,
        bounds: dict[str, Any] | None = None,
        segment: int | None = None,
        anchor_local: int | None = None,
    ) -> None:
        path = resolve_path(str(raw) if raw else None, *asset_dirs, *bases)
        if path is None:
            return
        key = str(path)
        if key in seen:
            return
        seen.add(key)
        candidates.append(
            {
                "path": key,
                "origin": origin,
                "meta": meta or {},
                "pixels": int(pixels),
                "bounds": bounds,
                "segment": segment,
                "anchorLocal": anchor_local,
            }
        )

    add(prepared.get("fgCutout"), "prepared", bounds=prepared.get("tightBounds"))
    for part in prepared.get("fgParts") or []:
        if isinstance(part, dict):
            add(
                part.get("file") or part.get("path"),
                "prepared_part",
                pixels=int(part.get("pixels") or 0),
                bounds=part.get("tightBounds"),
            )
    for record in (supplement or {}).get("fg", []):
        add(
            record.get("path"),
            str(record.get("origin") or "supplement_fg"),
            {
                "supplement": record.get("stem"),
                "supplementSegment": record.get("segment"),
                "matchedAnchorLocal": record.get("anchorLocal"),
            },
            pixels=int(record.get("pixels") or 0),
            bounds=record.get("bounds"),
            segment=record.get("segment"),
            anchor_local=record.get("anchorLocal"),
        )
    for name in same_shot:
        if _shot_tag_allowed(name, shot_number):
            add(name, "sameShot")
    if allow_matched:
        for key, meta in match_meta.items():
            if _shot_tag_allowed(key, shot_number):
                add(key, "matched", meta)
    return candidates


def _bg_asset_candidates(
    shot: dict[str, Any],
    bases: tuple[Path, ...],
    supplement: dict[str, list[dict[str, Any]]] | None = None,
) -> list[dict[str, Any]]:
    """Collect this shot's own opaque plates that could carry one sub-beat's background.

    Same policy as the foreground: cross-shot tags are rejected, and `matchedAssets` never fills in
    for a shot that already has a prepared or same-shot plate (`finale-chin` on S08).
    """
    prepared = shot.get("preparedAssets") or {}
    shot_number = _shot_number(shot)
    asset_dirs: list[Path] = []
    for key in ("sourcePlate", "bgClean", "fgCutout"):
        resolved = resolve_path(prepared.get(key), *bases)
        if resolved is not None:
            asset_dirs.append(resolved.parent)
    match_meta: dict[str, dict[str, Any]] = {}
    for meta in shot.get("matchedAssets") or []:
        if not isinstance(meta, dict) or not meta.get("path"):
            continue
        resolved = resolve_path(str(meta["path"]), *bases)
        if resolved is not None:
            match_meta[str(resolved)] = meta
            asset_dirs.append(resolved.parent)

    same_shot = [str(name) for name in (prepared.get("sameShotAssets") or []) if name]
    allow_matched = not (same_shot or prepared.get("bgClean") or prepared.get("sourcePlate"))

    candidates: list[dict[str, Any]] = []
    seen: set[str] = set()

    def add(
        raw: Any,
        origin: str,
        meta: dict[str, Any] | None = None,
        segment: int | None = None,
        anchor_local: int | None = None,
    ) -> None:
        path = resolve_path(str(raw) if raw else None, *asset_dirs, *bases)
        if path is None or str(path) in seen:
            return
        seen.add(str(path))
        candidates.append(
            {
                "path": str(path),
                "origin": origin,
                "meta": meta or {},
                "segment": segment,
                "anchorLocal": anchor_local,
            }
        )

    add(prepared.get("bgClean"), "prepared_bg")
    add(prepared.get("sourcePlate"), "prepared_plate")
    for record in (supplement or {}).get("bg", []):
        add(
            record.get("path"),
            str(record.get("origin") or "supplement_bg"),
            {
                "supplement": record.get("stem"),
                "supplementSegment": record.get("segment"),
                "matchedAnchorLocal": record.get("anchorLocal"),
            },
            segment=record.get("segment"),
            anchor_local=record.get("anchorLocal"),
        )
    for name in same_shot:
        if _shot_tag_allowed(name, shot_number):
            add(name, "sameShot")
    if allow_matched:
        for key, meta in match_meta.items():
            if _shot_tag_allowed(key, shot_number):
                add(key, "matched", meta)
    return candidates


def _load_alpha_asset(path: str) -> tuple[np.ndarray, np.ndarray] | None:
    """Read an image only when it carries real transparency (never overlay an opaque plate)."""
    image = read_image(Path(path), cv2.IMREAD_UNCHANGED)
    if image is None or image.ndim < 3 or image.shape[2] < 4:
        return None
    alpha = image[:, :, 3]
    if float(np.mean(alpha < 250)) < 0.002:
        return None
    return image, alpha


def _load_plate_asset(path: str, width: int, height: int) -> tuple[np.ndarray, dict[str, Any]] | None:
    """Read a candidate background plate and its color signature, rejecting sprites/crops.

    A background layer is opaque and canvas-shaped: an alpha sprite or a tall cutout crop composited
    as BG is what stretched `gpt_s02_shoulder_back.png` across S24.
    """
    image = read_image(Path(path), cv2.IMREAD_UNCHANGED)
    if image is None:
        return None
    if image.ndim == 2:
        image = cv2.cvtColor(image, cv2.COLOR_GRAY2BGR)
    if image.shape[2] not in (3, 4):
        return None
    if image.shape[2] == 4:
        if float(np.mean(image[:, :, 3] < 250)) > 0.02:
            return None
        image = image[:, :, :3]
    else:
        image = image[:, :, :3]
    plate_h, plate_w = image.shape[:2]
    if plate_h < 16 or plate_w < 16 or width <= 0 or height <= 0:
        return None
    aspect = (plate_w / float(plate_h)) / (width / float(height))
    if not (0.6 <= aspect <= 1.67):
        return None
    return image, _color_signature(image)


def _asset_match_score(
    signature: dict[str, Any],
    anchor_signature: dict[str, Any] | None,
    meta: dict[str, Any],
    origin: str,
    shot_start: int,
    seg: dict[str, Any],
    spatial: dict[str, float] | None = None,
) -> float:
    """Score one asset against one sub-beat: spatial visual similarity + color + anchor metadata.

    The spatial terms dominate. Global luma / redPct averages alone handed a grey doorway plate to
    S24's crimson beat (`missing_crimson_punch`) and let `plane.png` beat a shot's own cutout; masked
    NCC (FG) and layout/histogram/edge correlation (BG) are what actually tell the beats apart.
    """
    score = 0.0
    if spatial:
        score += 1.20 * (
            0.55 * _finite(spatial.get("rgbCorr"), 0.0)
            + 0.20 * _finite(spatial.get("histCorr"), 0.0)
            + 0.25 * _finite(spatial.get("edgeDice"), 0.0)
        )
        score += 0.45 * _finite(spatial.get("anchorNcc"), 0.0)
        score += 0.20 * _finite(spatial.get("simAfter"), 0.0)
        if spatial.get("ok") is False:
            score -= 0.30
    if anchor_signature is not None:
        score -= min(0.55, abs(_finite(signature.get("luma"), 0.0) - _finite(anchor_signature.get("luma"), 0.0)) / 70.0)
        score -= min(0.55, abs(_finite(signature.get("redPct"), 0.0) - _finite(anchor_signature.get("redPct"), 0.0)) / 45.0)
        score -= min(0.20, abs(_finite(signature.get("satMean"), 0.0) - _finite(anchor_signature.get("satMean"), 0.0)) * 0.4)
    matched_anchor = meta.get("matchedAnchorLocal")
    if matched_anchor is not None:
        local = int(_finite(matched_anchor, -1))
        if seg["startLocal"] <= local < seg["endLocalExclusive"]:
            score += 2.5
    if (
        origin in ("supplement_fg", "supplement_bg")
        and meta.get("supplement")
        and meta.get("supplementSegment") is not None
    ):
        if int(_finite(meta.get("supplementSegment"), -2)) == int(_finite(seg.get("index"), -1)):
            score += SUPPLEMENT_SEGMENT_BONUS
    if meta.get("frame") is not None:
        local = int(_finite(meta.get("frame"), -1)) - int(shot_start)
        if seg["startLocal"] <= local < seg["endLocalExclusive"]:
            score += 1.0
    if origin == "prepared":
        score += 0.35
    elif origin == "prepared_part":
        score -= 0.10
    elif origin == "prepared_bg":
        score += PREPARED_BG_BONUS
    elif origin == "prepared_plate":
        score += PREPARED_PLATE_BONUS
    elif origin in ("supplement_fg", "supplement_bg"):
        score += SUPPLEMENT_BONUS
    elif origin in ("sameShot", "extra_asset"):
        score += SAME_SHOT_BONUS
    return score


def _segment_color_prior(seg: dict[str, Any], shot: dict[str, Any]) -> dict[str, Any] | None:
    """Beat-level palette prior: the segment `colorSpec`, else the shot `colorSpec`."""
    spec = seg.get("colorSpec") if isinstance(seg.get("colorSpec"), dict) else shot.get("colorSpec")
    if not isinstance(spec, dict) or not spec:
        return None
    return {
        "luma": _finite(spec.get("p50"), _finite(spec.get("luma"), 0.0)),
        "redPct": _finite(spec.get("redPct"), 0.0),
        "satMean": _finite(spec.get("satMean"), 0.0),
    }


def _prepared_color_mismatch(origin: str, signature: dict[str, Any], seg_red: float | None) -> bool:
    """True when a prepared plate's crimson share contradicts the beat's own palette."""
    if origin not in ("prepared_bg", "prepared_plate") or seg_red is None:
        return False
    return abs(_finite(signature.get("redPct"), 0.0) - float(seg_red)) >= BG_COLOR_MISMATCH_RED


def _segment_mid_anchor_path(seg: dict[str, Any], bases: tuple[Path, ...]) -> str | None:
    """Resolved clean midpoint anchor for a beat (`video_deconstruct` emits it for changing beats)."""
    raw = seg.get("midAnchorPath")
    if not raw:
        return None
    path = resolve_path(str(raw), *bases)
    return str(path) if path is not None else None


def _fg_fit_ok(fit: dict[str, Any] | None) -> bool:
    """An alpha candidate only belongs on a standalone plate when it explicitly fits it."""
    if not fit or fit.get("ok") is not True:
        return False
    before = _finite(fit.get("simBefore"), 0.0)
    after = _finite(fit.get("simAfter"), 0.0)
    return after >= before - 0.02


def _segment_bg_plates(bg_specs: list[dict[str, Any]] | None) -> dict[int, dict[str, str]]:
    """Map sub-segment index -> the background plate `resolve_bg_layers` chose (path + origin)."""
    plates: dict[int, dict[str, str]] = {}
    for spec in bg_specs or []:
        indices = spec.get("segments")
        if indices is None and spec.get("segment") is not None:
            indices = [spec["segment"]]
        for index in indices or []:
            plates[int(index)] = {"path": str(spec["path"]), "origin": str(spec.get("origin") or "")}
    return plates


def _cutout_to_canvas(
    fg: np.ndarray,
    bounds: dict[str, Any] | None,
    width: int,
    height: int,
) -> np.ndarray:
    """Place a (possibly trimmed) cutout onto the full canvas at its tightBounds offset.

    Cutouts already stored at full canvas size are used verbatim; tighter trimmed files are
    re-seated at `bounds` instead of being stretched across the frame (which distorted S24's
    doorway/silhouette cutout and washed out the crimson beat).
    """
    if fg.shape[1] == width and fg.shape[0] == height:
        return fg
    if not bounds:
        return cv2.resize(fg, (width, height), interpolation=cv2.INTER_AREA)
    bx = int(bounds.get("x") or 0)
    by = int(bounds.get("y") or 0)
    bw = int(bounds.get("width") or fg.shape[1])
    bh = int(bounds.get("height") or fg.shape[0])
    piece = fg
    if bw > 0 and bh > 0 and (fg.shape[1] != bw or fg.shape[0] != bh):
        piece = cv2.resize(fg, (bw, bh), interpolation=cv2.INTER_AREA)
    canvas = np.zeros((height, width, 4), dtype=np.uint8)
    x0, y0 = max(0, bx), max(0, by)
    x1, y1 = min(width, bx + piece.shape[1]), min(height, by + piece.shape[0])
    if x1 <= x0 or y1 <= y0:
        return canvas
    canvas[y0:y1, x0:x1] = piece[y0 - by : y1 - by, x0 - bx : x1 - bx]
    return canvas


def _anchor_change_signature(anchor_rgb: np.ndarray, primary_rgb: np.ndarray) -> dict[str, Any]:
    """Signature of what a beat adds/changes relative to the shot's primary anchor.

    The whole frame is mostly shared background, so comparing a cutout's colors against it is
    noisy. Restricting the signature to pixels that actually change on this beat (star appears,
    doorway turns to silhouette) makes the asset match far more specific.
    """
    if anchor_rgb.shape[:2] != primary_rgb.shape[:2]:
        primary_rgb = cv2.resize(primary_rgb, (anchor_rgb.shape[1], anchor_rgb.shape[0]))
    diff = np.abs(anchor_rgb.astype(np.float32) - primary_rgb.astype(np.float32)).mean(axis=2)
    mask = diff > max(14.0, float(np.percentile(diff, 92)))
    if int(np.count_nonzero(mask)) < 64:
        return _color_signature(anchor_rgb)
    return _color_signature(anchor_rgb, alpha=(mask.astype(np.uint8) * 255))


def _track_part_offsets(
    frames_rgb: list[np.ndarray],
    bounds: dict[str, Any] | None,
    base_traj: list[dict[str, float]] | None,
    px_scale: float = 1.0,
    search_pad: int = 24,
    min_score: float = 0.34,
) -> list[dict[str, float]] | None:
    """Track one foreground *part* through the source frames (template match per part).

    `preparedAssets.fgParts` is a set of independently moving sub-parts of one cutout (spatial
    components, SAM instances, tonal front/back). Driving all of them with one rigid offset locks
    parts that visibly move differently onto the same pose. Each part is therefore matched against
    its own anchor pixels and gets its own offsets; the group track still supplies scale/rotation
    (a shared camera zoom) so the composite stays coherent.
    """
    if not frames_rgb or not bounds:
        return None
    total = len(frames_rgb)
    ref = frames_rgb[0]
    if ref.ndim == 3:
        ref_gray = cv2.cvtColor(ref, cv2.COLOR_BGR2GRAY).astype(np.float32)
    else:
        ref_gray = ref.astype(np.float32)
    rh, rw = ref_gray.shape[:2]
    bx = int(_finite(bounds.get("x"), 0))
    by = int(_finite(bounds.get("y"), 0))
    bw = max(8, int(_finite(bounds.get("width"), rw)))
    bh = max(8, int(_finite(bounds.get("height"), rh)))
    x0 = max(0, min(rw - 8, bx))
    y0 = max(0, min(rh - 8, by))
    x1 = min(rw, x0 + bw)
    y1 = min(rh, y0 + bh)
    template = ref_gray[y0:y1, x0:x1]
    if template.size == 0 or template.shape[0] < 6 or template.shape[1] < 6:
        return None
    if float(template.std()) < 2.5:
        return None
    th, tw = template.shape[:2]
    prev = (float(x0), float(y0))
    offsets: list[tuple[float, float]] = [(0.0, 0.0)]
    for f in range(1, total):
        frame = frames_rgb[f]
        gray = (
            cv2.cvtColor(frame, cv2.COLOR_BGR2GRAY).astype(np.float32)
            if frame.ndim == 3
            else frame.astype(np.float32)
        )
        sx0 = int(max(0, round(prev[0]) - search_pad))
        sy0 = int(max(0, round(prev[1]) - search_pad))
        sx1 = min(rw, sx0 + tw + 2 * search_pad)
        sy1 = min(rh, sy0 + th + 2 * search_pad)
        patch = gray[sy0:sy1, sx0:sx1]
        if patch.shape[0] < th or patch.shape[1] < tw:
            offsets.append(offsets[-1])
            continue
        res = cv2.matchTemplate(patch, template, cv2.TM_CCOEFF_NORMED)
        _, score, _, loc = cv2.minMaxLoc(res)
        if np.isfinite(score) and score >= min_score:
            prev = (float(sx0 + loc[0]), float(sy0 + loc[1]))
        offsets.append(((prev[0] - x0) * px_scale, (prev[1] - y0) * px_scale))
    base0 = base_traj[0] if base_traj else {"offsetX": 0.0, "offsetY": 0.0, "scale": 1.0, "rot": 0.0}
    rows: list[dict[str, float]] = []
    for f in range(total):
        base = base_traj[f] if base_traj and f < len(base_traj) else base0
        dx, dy = offsets[f]
        rows.append(
            {
                "offsetX": round(_finite(base0.get("offsetX"), 0.0) + dx, 4),
                "offsetY": round(_finite(base0.get("offsetY"), 0.0) + dy, 4),
                "scale": float(base.get("scale", 1.0)),
                "rot": float(base.get("rot", 0.0)),
            }
        )
    return rows


def _part_center(bounds: dict[str, Any] | None, width: int, height: int) -> tuple[float, float] | None:
    if not bounds:
        return None
    x = _finite(bounds.get("x"), 0.0)
    y = _finite(bounds.get("y"), 0.0)
    w = max(1.0, _finite(bounds.get("width"), float(width) or 1.0))
    h = max(1.0, _finite(bounds.get("height"), float(height) or 1.0))
    return (x + w * 0.5, y + h * 0.5)


def _part_cluster_center(
    parts: list[dict[str, Any]],
    width: int,
    height: int,
) -> tuple[float, float] | None:
    """Area-weighted centroid of the independent foreground parts (the foreground cluster)."""
    total = 0.0
    sx = 0.0
    sy = 0.0
    for part in parts:
        center = _part_center(part.get("tightBounds"), width, height)
        if center is None:
            continue
        weight = max(1.0, _finite(part.get("pixels"), 0.0))
        sx += center[0] * weight
        sy += center[1] * weight
        total += weight
    if total <= 0.0:
        return None
    return (sx / total, sy / total)


def _part_box(part: dict[str, Any]) -> tuple[float, float, float, float] | None:
    """Axis-aligned box of one `fgParts` component, in its own canvas coordinates."""
    bounds = part.get("tightBounds")
    if isinstance(bounds, dict):
        x = _finite(bounds.get("x"), 0.0)
        y = _finite(bounds.get("y"), 0.0)
        w = _finite(bounds.get("width"), 0.0)
        h = _finite(bounds.get("height"), 0.0)
        if w > 0.0 and h > 0.0:
            return (x, y, x + w, y + h)
    pixels = _finite(part.get("pixels"), 0.0)
    if pixels > 0.0:
        side = math.sqrt(pixels)
        x = _finite(part.get("x"), 0.0)
        y = _finite(part.get("y"), 0.0)
        return (x, y, x + side, y + side)
    return None


def _fg_parts_are_separate(
    parts: list[dict[str, Any]],
    width: int,
    height: int,
) -> bool:
    """True only when `fgParts` are genuinely dispersed objects, not fragments of one subject.

    Connected components split a compact subject at weak necks (S08's flyer: body + wingtip), and
    rendering those as independent layers with opposite radial offsets turns one figure into two.
    The decision is geometric and shot-agnostic:

    * three or more components are treated as a dispersed group and expanded;
    * exactly two components need both a substantial footprint (each `>= 2%` of the canvas) and a
      centroid separation of at least `1.15x` the larger component diagonal, plus a real gap
      between their boxes (`>= 4%` of the canvas diagonal). Two halves of one body stay merged.

    Without frame dimensions the union of the boxes is used as the normalization extent.
    """
    if len(parts) < 2:
        return False
    if len(parts) >= 3:
        return True
    boxes = [box for box in (_part_box(part) for part in parts) if box is not None]
    if len(boxes) < 2:
        return False
    first, second = boxes[0], boxes[1]
    if width > 0 and height > 0:
        frame_w, frame_h = float(width), float(height)
    else:
        frame_w = max(first[2], second[2]) - min(first[0], second[0])
        frame_h = max(first[3], second[3]) - min(first[1], second[1])
    frame_area = max(1.0, frame_w * frame_h)
    area_first = max(0.0, first[2] - first[0]) * max(0.0, first[3] - first[1])
    area_second = max(0.0, second[2] - second[0]) * max(0.0, second[3] - second[1])
    if min(area_first, area_second) < FG_PART_TWO_MIN_AREA_FRAC * frame_area:
        return False
    center_first = ((first[0] + first[2]) * 0.5, (first[1] + first[3]) * 0.5)
    center_second = ((second[0] + second[2]) * 0.5, (second[1] + second[3]) * 0.5)
    distance = math.hypot(center_first[0] - center_second[0], center_first[1] - center_second[1])
    max_diagonal = max(
        math.hypot(first[2] - first[0], first[3] - first[1]),
        math.hypot(second[2] - second[0], second[3] - second[1]),
    )
    if distance < FG_PART_TWO_MIN_SEPARATION * max(1.0, max_diagonal):
        return False
    gap_x = max(0.0, max(first[0], second[0]) - min(first[2], second[2]))
    gap_y = max(0.0, max(first[1], second[1]) - min(first[3], second[3]))
    gap = math.hypot(gap_x, gap_y)
    return gap >= FG_PART_TWO_MIN_GAP_FRAC * math.hypot(frame_w, frame_h)


def _scale_part_bounds(bounds: dict[str, Any] | None, scale: float) -> dict[str, Any] | None:
    if not bounds or abs(scale - 1.0) < 1e-6:
        return bounds
    scaled = dict(bounds)
    for key in ("x", "y", "width", "height"):
        if scaled.get(key) is not None:
            scaled[key] = float(_finite(scaled.get(key), 0.0)) * scale
    return scaled


def _radial_part_traj(
    base_traj: list[dict[str, float]],
    bounds: dict[str, Any] | None,
    cluster: tuple[float, float] | None,
    width: int,
    height: int,
    holds: set[int],
    area_fraction: float,
) -> list[dict[str, float]]:
    """Add a small radial/parallax offset from the cluster centroid toward each part's centroid.

    The direction is the generic geometric split of the cutout, not a shot rule: parts farther from
    the cluster center get a slightly stronger depth scale, and both the radial spread and that
    differential scale are multiplied by the foreground track's current zoom. Static beats thus
    stay almost exactly on the composite, while a push-in visibly fans the parts apart. Hold rows
    are frozen last so `holdsLocal` remains exact.
    """
    rows = [dict(row) for row in base_traj]
    center = _part_center(bounds, width, height)
    if center is None or cluster is None or width <= 0 or height <= 0:
        freeze_hold_rows(rows, holds)
        return rows
    dx = center[0] - cluster[0]
    dy = center[1] - cluster[1]
    distance = math.hypot(dx, dy)
    if distance < 1e-3:
        freeze_hold_rows(rows, holds)
        return rows
    ux, uy = dx / distance, dy / distance
    diagonal = math.hypot(width, height)
    depth = max(0.0, min(1.0, distance / max(1.0, diagonal * 0.5)))
    area = max(0.0, min(1.0, float(area_fraction)))
    # Small components read as farther away and are allowed a touch more travel.
    area_gain = 1.05 - 0.25 * area
    for row in rows:
        zoom = max(-0.75, min(0.75, _finite(row.get("scale"), 1.0) - 1.0))
        radial = diagonal * (PART_RADIAL_BASE_FRAC + PART_RADIAL_ZOOM_GAIN * zoom) * depth * area_gain
        row["offsetX"] = round(_finite(row.get("offsetX"), 0.0) + ux * radial, 4)
        row["offsetY"] = round(_finite(row.get("offsetY"), 0.0) + uy * radial, 4)
        depth_scale = 0.85 + PART_SCALE_DEPTH_GAIN * depth
        row["scale"] = round(1.0 + zoom * depth_scale, 6)
    freeze_hold_rows(rows, holds)
    return rows


def _fg_part_specs(
    prepared: dict[str, Any],
    frames: int,
    holds: set[int],
    fg_pm: dict[str, Any] | None,
    fg_traj: list[dict[str, float]] | None,
    profile: dict[str, Any],
    part_frames: list[np.ndarray] | None = None,
    px_scale: float = 1.0,
    bases: tuple[Path, ...] = (),
    seg: dict[str, Any] | None = None,
    width: int = 0,
    height: int = 0,
) -> list[dict[str, Any]]:
    """One layer spec per split foreground part (never one shared rigid offset).

    When the chosen beat asset is the prepared composite cutout, its `fgParts` are expanded into
    independent sub-layers. Each part is either tracked against the source frames or, without
    frames, driven by the generic radial/parallax helper above. `_fg_parts_are_separate` vetoes the
    expansion for fragments of one compact subject, so the caller keeps the composite cutout as a
    single foreground layer instead of splitting it into two offset copies.
    """
    raw_parts = [
        p
        for p in (prepared.get("fgParts") or [])
        if isinstance(p, dict)
        and (p.get("file") or p.get("path"))
        and _finite(p.get("areaFraction"), 1.0) >= 0.03
    ]
    if len(raw_parts) < 2:
        return []
    parts: list[dict[str, Any]] = []
    for part in raw_parts:
        raw = part.get("file") or part.get("path")
        resolved = resolve_path(str(raw), *bases) if bases else None
        if resolved is None:
            candidate = Path(str(raw))
            resolved = candidate if candidate.is_file() else None
        if resolved is None:
            continue
        parts.append({**part, "file": str(resolved)})
    if len(parts) < 2:
        return []
    if not _fg_parts_are_separate(parts, width, height):
        return []
    cluster = _part_cluster_center(parts, width, height)
    start = int(seg["startLocal"]) if seg is not None else 0
    end = int(seg["endLocalExclusive"]) if seg is not None else frames
    specs: list[dict[str, Any]] = []
    for part in sorted(parts, key=lambda p: int(_finite(p.get("index"), 0))):
        layer = _make_fg_layer_spec(
            str(part["file"]),
            part.get("tightBounds"),
            start,
            end,
            frames,
            holds,
            fg_pm,
            fg_traj,
            seg,
            profile,
        )
        if layer is None:
            continue
        layer["partIndex"] = int(_finite(part.get("index"), 0))
        layer["partKind"] = part.get("kind")
        layer["partAreaFraction"] = round(_finite(part.get("areaFraction"), 0.0), 4)
        part_center = _part_center(part.get("tightBounds"), width, height)
        if part_center is not None and cluster is not None:
            depth = math.hypot(part_center[0] - cluster[0], part_center[1] - cluster[1]) / max(
                1.0, math.hypot(width, height) * 0.5
            )
            layer["partDepth"] = round(max(0.0, min(1.0, depth)), 4)
        if part_frames and len(part_frames) >= end:
            frame_scale = (
                part_frames[start].shape[1] / float(width)
                if width > 0 and part_frames[start].ndim >= 2
                else 1.0
            )
            track_bounds = _scale_part_bounds(part.get("tightBounds"), frame_scale)
            seg_frames = part_frames[start:end] if seg is not None else part_frames
            base_slice = layer["traj"][start:end] if seg is not None else layer["traj"]
            tracked = _track_part_offsets(seg_frames, track_bounds, base_slice, px_scale)
            if tracked and len(tracked) >= 2:
                if len(tracked) < len(base_slice):
                    tracked = tracked + [dict(tracked[-1]) for _ in range(len(base_slice) - len(tracked))]
                merged = [dict(row) for row in layer["traj"]]
                for offset, row in enumerate(tracked[: len(base_slice)]):
                    merged[start + offset] = row
                layer["traj"] = merged
                layer["partTracked"] = True
        if width > 0 and height > 0:
            layer["traj"] = _radial_part_traj(
                layer["traj"],
                part.get("tightBounds"),
                cluster,
                width,
                height,
                holds,
                _finite(part.get("areaFraction"), 0.0),
            )
        else:
            freeze_hold_rows(layer["traj"], holds)
        specs.append(layer)
    return specs if len(specs) >= 2 else []


def resolve_fg_layers(
    shot: dict[str, Any],
    bases: tuple[Path, ...],
    frames: int,
    fg_pm: dict[str, Any] | None,
    fg_traj: list[dict[str, float]] | None,
    holds: set[int],
    bg_specs: list[dict[str, Any]] | None = None,
    part_frames: list[np.ndarray] | None = None,
    px_scale: float = 1.0,
    supplement: dict[str, list[dict[str, Any]]] | None = None,
    width: int = 0,
    height: int = 0,
) -> list[dict[str, Any]]:
    """Resolve foreground overlays per temporal sub-beat: asset, trim range, and own track.

    Multi-beat shots (S04 star -> trails, S24 doorway -> crimson silhouette) must not replay the
    first beat's cutout across the whole shot. Each sub-segment picks the prepared / same-shot asset
    whose *spatial* fit against that segment's pose anchor is best (masked NCC from
    `seedream_assets._evaluate_fg_fit`) plus its color signature and anchor metadata, and the layer is
    trimmed to the segment's `inFrame`/`outFrame`.

    Isolation: when `resolve_bg_layers` gave a beat a standalone plate that is *not*
    `preparedAssets.sourcePlate` (S04 red star, S24 crimson silhouette), the prepared cutout was
    extracted from the old plate and cannot be pasted over the new one. Such a beat only keeps an
    alpha candidate that explicitly fits the new plate (`_evaluate_fg_fit(...)[ok]` and
    `simAfter >= simBefore - 0.02`); otherwise it renders plate-only instead of leaking trails or a
    doorway shadow across the cut.
    """
    prepared = shot.get("preparedAssets") or {}
    fallback = _pick_fg_asset(prepared)
    fallback_bounds = prepared.get("tightBounds")
    shot_start = int(shot.get("startFrame") or 0)
    profile = shot.get("motionEnergyProfile") or {}
    segments = _sub_segments(shot)
    source_plate = resolve_path(prepared.get("sourcePlate"), *bases)
    fg_cutout_path = resolve_path(prepared.get("fgCutout"), *bases)
    segment_plates = _segment_bg_plates(bg_specs)
    standalone_origins = {"sameShot", "extra_asset", "supplement_bg"}
    isolated_beats = [
        index
        for index, plate in segment_plates.items()
        if plate["origin"] in standalone_origins
        and source_plate is not None
        and Path(plate["path"]) != source_plate
    ]
    if not segments:
        part_specs = _fg_part_specs(
            prepared,
            frames,
            holds,
            fg_pm,
            fg_traj,
            profile,
            part_frames,
            px_scale,
            bases=bases,
            width=width,
            height=height,
        )
        if part_specs:
            return part_specs
        if not fallback:
            return []
        layer = _make_fg_layer_spec(
            fallback, fallback_bounds, 0, frames, frames, holds, fg_pm, fg_traj, None, profile
        )
        return [layer] if layer else []

    scored: list[dict[str, Any]] = []
    for candidate in _fg_asset_candidates(shot, bases, supplement):
        loaded = _load_alpha_asset(candidate["path"])
        if loaded is None:
            continue
        image, alpha = loaded
        scored.append({**candidate, "signature": _color_signature(image[:, :, :3], alpha)})
    if not scored:
        if not fallback or isolated_beats:
            return []
        layer = _make_fg_layer_spec(
            fallback, fallback_bounds, 0, frames, frames, holds, fg_pm, fg_traj, None, profile
        )
        return [layer] if layer else []

    anchors = [a for a in (shot.get("poseAnchors") or []) if isinstance(a, dict)]
    primary_anchor = next((a for a in anchors if str(a.get("role")) == "primary"), anchors[0] if anchors else None)
    primary_image = None
    if primary_anchor:
        primary_path = resolve_path(str(primary_anchor.get("cleanPath") or ""), *bases)
        primary_image = read_image(primary_path, cv2.IMREAD_COLOR) if primary_path is not None else None
    plate_path = resolve_path(prepared.get("bgClean"), *bases) or source_plate
    plate_rgb = _read_rgb(plate_path) if plate_path is not None else None
    shot_number = _shot_number(shot)
    seedream = _seedream_assets()
    rgb_cache: dict[str, np.ndarray | None] = {}
    fit_cache: dict[tuple[str, str, str], dict[str, Any]] = {}
    plate_rgb_cache: dict[str, np.ndarray | None] = {}
    used: set[str] = set()
    specs: list[dict[str, Any]] = []
    for seg in segments:
        seg_index = int(_finite(seg.get("index"), 0))
        anchor = _segment_anchor(seg, anchors)
        anchor_signature = None
        anchor_key = ""
        anchor_image = None
        anchor_rgb = None
        if anchor:
            mid_path = _segment_mid_anchor_path(seg, bases)
            anchor_path = resolve_path(mid_path or str(anchor.get("cleanPath") or ""), *bases)
            anchor_image = read_image(anchor_path, cv2.IMREAD_COLOR) if anchor_path is not None else None
            anchor_key = str(anchor_path or "")
            if anchor_path is not None:
                if anchor_key not in rgb_cache:
                    rgb_cache[anchor_key] = _read_rgb(anchor_path)
                anchor_rgb = rgb_cache[anchor_key]
            if anchor_image is not None:
                anchor_signature = (
                    _anchor_change_signature(anchor_image, primary_image)
                    if primary_image is not None
                    else _color_signature(anchor_image)
                )
        chosen_bg = segment_plates.get(seg_index)
        chosen_plate = chosen_bg["path"] if chosen_bg else None
        seg_plate_rgb = plate_rgb
        # Only a *standalone* same-shot plate breaks the prepared cutout's provenance; the prepared
        # `bgClean` is the cleaned version of `sourcePlate` and still owns that cutout.
        isolated = bool(
            chosen_bg
            and chosen_bg["origin"] in standalone_origins
            and source_plate is not None
            and Path(chosen_bg["path"]) != source_plate
        )
        if isolated:
            if chosen_plate not in plate_rgb_cache:
                plate_rgb_cache[str(chosen_plate)] = _read_rgb(Path(str(chosen_plate)))
            seg_plate_rgb = plate_rgb_cache[str(chosen_plate)]
        best: tuple[float, dict[str, Any]] | None = None
        for candidate in scored:
            if candidate.get("segment") is not None and int(candidate["segment"]) != seg_index:
                continue
            spatial: dict[str, Any] | None = None
            if anchor_rgb is not None and seg_plate_rgb is not None:
                cache_key = (candidate["path"], anchor_key, str(chosen_plate or ""))
                fit = fit_cache.get(cache_key)
                if fit is None:
                    same_tag = shot_number is not None and shot_number in seedream.extract_shot_tags(
                        Path(candidate["path"]).name
                    )
                    try:
                        fit = seedream._evaluate_fg_fit(Path(candidate["path"]), seg_plate_rgb, anchor_rgb, same_tag)
                    except (cv2.error, OSError, RuntimeError, ValueError):
                        fit = None
                    if fit is not None:
                        fit_cache[cache_key] = fit
                spatial = fit
            # A cutout from the old plate never crosses a standalone-plate cut unless it fits the new
            # plate better than leaving it alone.
            if isolated and not _fg_fit_ok(spatial):
                continue
            score = _asset_match_score(
                candidate["signature"], anchor_signature, candidate.get("meta") or {},
                candidate["origin"], shot_start, seg, spatial,
            )
            if candidate["path"] in used and len(scored) > len(segments):
                score -= 1.5
            if best is None or score > best[0]:
                best = (score, candidate)
        if best is None:
            continue
        chosen = best[1]
        used.add(chosen["path"])
        # A beat that selected the composite cutout expands its independent parts instead of
        # replaying one rigid sprite. This is what makes `preparedAssets.fgParts` reach the plan.
        if fg_cutout_path is not None and Path(chosen["path"]) == fg_cutout_path:
            part_specs = _fg_part_specs(
                prepared,
                frames,
                holds,
                fg_pm,
                fg_traj,
                profile,
                part_frames,
                px_scale,
                bases=bases,
                seg=seg,
                width=width,
                height=height,
            )
            if part_specs:
                for part_layer in part_specs:
                    used.add(str(part_layer["path"]))
                    specs.append({**part_layer, "segment": seg_index})
                continue
        layer = _make_fg_layer_spec(
            chosen["path"], chosen.get("bounds"), seg["startLocal"], seg["endLocalExclusive"], frames, holds,
            fg_pm, fg_traj, seg, profile,
        )
        if layer:
            specs.append({**layer, "segment": seg_index})
    if not specs:
        if not fallback or isolated_beats:
            return []
        layer = _make_fg_layer_spec(
            fallback, fallback_bounds, 0, frames, frames, holds, fg_pm, fg_traj, None, profile
        )
        return [layer] if layer else []
    return _merge_contiguous_layers(specs)


def _make_bg_layer_spec(
    path: str,
    start: int,
    end: int,
    frames: int,
    holds: set[int],
    bg_traj: list[dict[str, float]],
    seg: dict[str, Any] | None = None,
    profile: dict[str, Any] | None = None,
) -> dict[str, Any] | None:
    """Build one trimmed background layer spec, preferring the segment's own solved motion.

    The shot-level `bg_traj` was `0.0 px static` on S04/S08/S24 even though `deconstruction.json`
    already carries per-beat `subSegments[i].parametricMotion` (S04 scale 0.947->1.071, S08
    -102px->+49px, S24 scale 0.955->1.075). A `smooth`/`stepped` beat curve drives that segment's
    `bg_seg` layer; only an absent, `static` or `low_confidence` curve falls back to the shot track.
    """
    if frames <= 0:
        return None
    in_frame, out_frame = _trim_bounds(start, end, frames, holds)
    pm: dict[str, Any] | None = None
    traj = bg_traj
    seg_pm = (seg or {}).get("parametricMotion") if seg else None
    if isinstance(seg_pm, dict) and str(seg_pm.get("mode") or "") in ("smooth", "stepped"):
        if len(seg_pm.get("keyframes") or []) >= 2:
            # The beat has its own solved curve: rebase it onto the shot timeline.
            pm = _shift_pm(seg_pm, int(seg["startLocal"]))
            traj = eval_motion(pm, frames)
    if traj is None:
        traj = eval_motion(pm, frames)
    uniform = _is_uniform_knot(pm, in_frame, out_frame)
    traj, key_times = _shape_track_for_energy(traj, in_frame, out_frame, profile, uniform)
    extra = sorted({in_frame, max(in_frame, out_frame - 1), *key_times})
    return {
        "path": path,
        "inFrame": int(in_frame),
        "outFrame": int(out_frame),
        "traj": traj,
        "keyTimes": extra,
        "uniformKnots": bool(uniform),
        "pm": pm,
        # Static beats keep the shot-level key so identical plates still collapse into one layer.
        "motionKey": ("segment", int(_finite(seg.get("index"), 0))) if pm is not None else ("shot",),
    }


def _merge_bg_specs(specs: list[dict[str, Any]], frames: int) -> list[dict[str, Any]]:
    """Merge adjacent beats sharing a plate *and* a motion curve, then make coverage gapless."""
    merged: list[dict[str, Any]] = []
    for spec in sorted(specs, key=lambda s: int(s["inFrame"])):
        prev = merged[-1] if merged else None
        if (
            prev is not None
            and prev["path"] == spec["path"]
            and prev.get("motionKey") == spec.get("motionKey")
        ):
            # The same plate continues across a beat boundary; a hold nudge may leave a 1-frame gap.
            prev["outFrame"] = max(int(prev["outFrame"]), int(spec["outFrame"]))
            prev["segments"] = sorted(set(prev["segments"]) | set(spec["segments"]))
            continue
        merged.append({**spec, "segments": list(spec["segments"])})
    # The background must cover every frame: trimming a beat off a hold may not leave a hole.
    cursor = 0
    for index, spec in enumerate(merged):
        spec["inFrame"] = cursor
        if index == len(merged) - 1:
            spec["outFrame"] = frames
        cursor = int(spec["outFrame"])
    return merged


def resolve_bg_layers(
    shot: dict[str, Any],
    bases: tuple[Path, ...],
    frames: int,
    bg_traj: list[dict[str, float]],
    holds: set[int],
    width: int,
    height: int,
    supplement: dict[str, list[dict[str, Any]]] | None = None,
) -> list[dict[str, Any]]:
    """Resolve the background plate *and motion* per temporal sub-beat.

    A shot whose composition changes mid-shot must not keep beat 0's plate to the end. S24 switches
    from a bright doorway (0..46) to a crimson silhouette beat (46..77) and S04 from a black star
    field (0..26) to red/white trails (26..44); staying locked on the doorway plate is what left
    `missing_crimson_punch` in the render, because the crimson grade only reaches dark pixels.
    Each sub-segment therefore picks the plate whose layout/histogram/edge correlation *and* its own
    `colorSpec` match the segment's midpoint anchor, preferring the prepared clean plate only while
    that plate still agrees with the beat's palette.
    """
    prepared = shot.get("preparedAssets") or {}
    fallback = prepared.get("bgClean") or prepared.get("sourcePlate")
    segments = _sub_segments(shot)
    profile = shot.get("motionEnergyProfile") or {}
    if not segments:
        spec = _make_bg_layer_spec(str(fallback), 0, frames, frames, holds, bg_traj) if fallback else None
        return [spec] if spec else []

    loaded: list[dict[str, Any]] = []
    for candidate in _bg_asset_candidates(shot, bases, supplement):
        asset = _load_plate_asset(candidate["path"], width, height)
        if asset is None:
            continue
        loaded.append({**candidate, "signature": asset[1]})
    if len(loaded) < 2:
        # Nothing to choose between: keep the prepared plate (or the only plate that loaded), but
        # still let every beat drive its own trimmed layer with the beat's solved motion.
        chosen = str(fallback) if fallback else (loaded[0]["path"] if loaded else None)
        if chosen is None:
            return []
        origin = next((c["origin"] for c in loaded if c["path"] == chosen), "prepared_bg")
        specs: list[dict[str, Any]] = []
        for seg in segments:
            spec = _make_bg_layer_spec(
                chosen, int(seg["startLocal"]), int(seg["endLocalExclusive"]), frames, holds, bg_traj,
                seg=seg, profile=profile,
            )
            if spec is not None:
                specs.append(
                    {
                        **spec,
                        "origin": origin,
                        "segments": [int(_finite(seg.get("index"), 0))],
                    }
                )
        return _merge_bg_specs(specs, frames)

    shot_start = int(shot.get("startFrame") or 0)
    anchors = [a for a in (shot.get("poseAnchors") or []) if isinstance(a, dict)]
    primary_anchor = next((a for a in anchors if str(a.get("role")) == "primary"), anchors[0] if anchors else None)
    seedream = _seedream_assets()
    signature_cache: dict[str, dict[str, Any] | None] = {}
    metric_cache: dict[tuple[str, str], dict[str, float]] = {}

    def anchor_state(anchor: dict[str, Any] | None) -> tuple[str, dict[str, Any] | None]:
        if not anchor:
            return "", None
        path = resolve_path(str(anchor.get("cleanPath") or ""), *bases)
        if path is None:
            return "", None
        key = str(path)
        if key not in signature_cache:
            image = read_image(path, cv2.IMREAD_COLOR)
            signature_cache[key] = _color_signature(image) if image is not None else None
        return key, signature_cache[key]

    specs: list[dict[str, Any]] = []
    for seg in segments:
        seg_index = int(_finite(seg.get("index"), 0))
        if specs and int(seg["endLocalExclusive"]) - int(seg["startLocal"]) < 2:
            # A one-frame sub-beat (S04's primary snap) is a transition, not a new composition.
            continue
        anchor = _segment_anchor(seg, anchors) or primary_anchor
        anchor_key, anchor_signature = anchor_state(anchor)
        mid_path = _segment_mid_anchor_path(seg, bases)
        mid_key, _ = anchor_state({"cleanPath": mid_path} if mid_path else None)
        spatial_key = mid_key or anchor_key
        prior = _segment_color_prior(seg, shot)
        # The override gate only trusts the beat's *own* measured palette. A shot-level spec on a
        # multi-look shot (S24 doorway + crimson) would wrongly mark the doorway beat as crimson.
        seg_spec = seg.get("colorSpec") if isinstance(seg.get("colorSpec"), dict) else None
        seg_red = _finite(seg_spec.get("redPct"), None) if seg_spec else None
        best: tuple[float, dict[str, Any]] | None = None
        prepared_best: tuple[float, dict[str, Any]] | None = None
        for candidate in loaded:
            if candidate.get("segment") is not None and int(candidate["segment"]) != seg_index:
                continue
            spatial: dict[str, float] = {}
            if spatial_key:
                cache_key = (candidate["path"], spatial_key)
                metrics = metric_cache.get(cache_key)
                if metrics is None:
                    metrics = seedream.visual_metrics(Path(candidate["path"]), Path(spatial_key))
                    metric_cache[cache_key] = metrics
                if candidate["origin"] == "matched" and not seedream._visual_match_ok(
                    Path(candidate["path"]), Path(spatial_key)
                ):
                    continue
                spatial = metrics
            color_mismatch = _prepared_color_mismatch(
                candidate["origin"], candidate["signature"], seg_red
            )
            score = _asset_match_score(
                candidate["signature"], prior or anchor_signature, candidate.get("meta") or {},
                candidate["origin"], shot_start, seg, spatial,
            )
            if color_mismatch:
                # The pale doorway clean plate must not outrank the crimson beat's own plate just
                # because it is "prepared": withdraw the origin bonus, add a mismatch penalty and
                # drop it out of the `BG_SWITCH_MARGIN` override.
                score -= (
                    PREPARED_BG_BONUS if candidate["origin"] == "prepared_bg" else PREPARED_PLATE_BONUS
                ) + BG_COLOR_MISMATCH_PENALTY
            if candidate["origin"] in ("prepared_bg", "prepared_plate") and not color_mismatch:
                if prepared_best is None or score > prepared_best[0]:
                    prepared_best = (score, candidate)
            if best is None or score > best[0]:
                best = (score, candidate)
        if best is None:
            continue
        if (
            prepared_best is not None
            and best[1]["path"] != prepared_best[1]["path"]
            and best[0] < prepared_best[0] + BG_SWITCH_MARGIN
        ):
            best = prepared_best
        chosen = best[1]
        spec = _make_bg_layer_spec(
            chosen["path"], int(seg["startLocal"]), int(seg["endLocalExclusive"]), frames, holds, bg_traj,
            seg=seg, profile=profile,
        )
        if spec is None:
            continue
        specs.append({**spec, "origin": chosen["origin"], "segments": [seg_index]})

    if not specs:
        chosen = str(fallback) if fallback else loaded[0]["path"]
        spec = _make_bg_layer_spec(chosen, 0, frames, frames, holds, bg_traj)
        return [spec] if spec else []
    return _merge_bg_specs(specs, frames)


def _make_fg_layer_spec(
    path: str,
    bounds: dict[str, Any] | None,
    start: int,
    end: int,
    frames: int,
    holds: set[int],
    fg_pm: dict[str, Any] | None,
    fg_traj: list[dict[str, float]] | None,
    seg: dict[str, Any] | None,
    profile: dict[str, Any],
) -> dict[str, Any] | None:
    """Build one trimmed foreground layer spec, preferring the segment's own solved motion."""
    if frames <= 0:
        return None
    in_frame, out_frame = _trim_bounds(start, end, frames, holds)
    seg_pm = (seg or {}).get("parametricMotion") if seg else None
    pm = fg_pm
    traj = fg_traj
    if seg_pm:
        seg_mode = str(seg_pm.get("mode") or "")
        if seg_mode != "low_confidence" and seg_mode != "static" and len(seg_pm.get("keyframes") or []) >= 2:
            # The beat has its own solved curve: rebase it onto the shot timeline.
            pm = _shift_pm(seg_pm, int(seg["startLocal"]))
            traj = eval_motion(pm, frames)
    if traj is None:
        traj = eval_motion(pm, frames)
    uniform = _is_uniform_knot(pm, in_frame, out_frame)
    traj, key_times = _shape_track_for_energy(traj, in_frame, out_frame, profile, uniform)
    extra = sorted({in_frame, max(in_frame, out_frame - 1), *key_times})
    return {
        "path": path,
        "bounds": bounds,
        "inFrame": int(in_frame),
        "outFrame": int(out_frame),
        "traj": traj,
        "keyTimes": extra,
        "uniformKnots": bool(uniform),
        "motionKey": ("segment", int(_finite((seg or {}).get("index"), 0))) if seg is not None else ("shot",),
    }


def _merge_contiguous_layers(specs: list[dict[str, Any]]) -> list[dict[str, Any]]:
    """Merge adjacent beats that resolved to the same asset and the same motion curve."""
    merged: list[dict[str, Any]] = []
    for spec in sorted(specs, key=lambda s: (s["inFrame"], s["outFrame"])):
        prev = merged[-1] if merged else None
        if (
            prev is not None
            and prev["path"] == spec["path"]
            and prev.get("motionKey") == spec.get("motionKey")
            and spec["inFrame"] <= prev["outFrame"]
        ):
            prev["outFrame"] = max(prev["outFrame"], spec["outFrame"])
            prev["keyTimes"] = sorted(set(prev["keyTimes"]) | set(spec["keyTimes"]))
            prev["segments"] = sorted(set(prev.get("segments") or []) | {spec.get("segment")})
            continue
        merged.append({**spec, "segments": [spec.get("segment")]})
    return merged


def _frame_color_grades(
    shot: dict[str, Any],
    bases: tuple[Path, ...],
    frames: int,
) -> list[dict[str, Any]]:
    """Per-frame color grade: the active sub-segment's own colorSpec, else the shot's."""
    shot_grade = _color_grade(shot.get("colorSpec"))
    wipe = shot.get("wipeExit") if isinstance(shot.get("wipeExit"), dict) else None
    if wipe:
        # Calibrate on the frame the wipe reveals, not the occluded opening: a title card sliding
        # away says nothing about the plate's palette.
        reveal_path = resolve_path(str(wipe.get("revealAnchorPath") or ""), *bases)
        reveal_image = read_image(reveal_path, cv2.IMREAD_COLOR) if reveal_path is not None else None
        if reveal_image is not None:
            reveal_signature = _color_signature(reveal_image)
            if reveal_signature["stdLuma"] >= 4.0 or reveal_signature["redPct"] >= 1.0:
                shot_grade = _color_grade(reveal_signature)
    segments = _sub_segments(shot)
    if not segments:
        return [shot_grade] * frames
    anchors = [a for a in (shot.get("poseAnchors") or []) if isinstance(a, dict)]
    seg_grades: list[dict[str, Any]] = []
    for seg in segments:
        grade = shot_grade
        anchor = _segment_anchor(seg, anchors)
        if anchor:
            anchor_path = resolve_path(str(anchor.get("cleanPath") or ""), *bases)
            anchor_image = read_image(anchor_path, cv2.IMREAD_COLOR) if anchor_path is not None else None
            if anchor_image is not None:
                signature = _color_signature(anchor_image)
                # Flat/dark anchors carry no color evidence; keep the shot-level finish there.
                if signature["stdLuma"] >= 4.0 or signature["redPct"] >= 1.0:
                    grade = _color_grade(signature)
        seg_grades.append(grade)
    grades: list[dict[str, Any]] = []
    for f in range(frames):
        grade = shot_grade
        for seg, seg_grade in zip(segments, seg_grades):
            if seg["startLocal"] <= f < seg["endLocalExclusive"]:
                grade = seg_grade
                break
        grades.append(grade)
    return grades


def _compact_pm(pm: dict[str, Any] | None) -> dict[str, Any] | None:
    if not pm:
        return None
    return {
        "mode": pm.get("mode"),
        "confidence": pm.get("confidence"),
        "keyframes": pm.get("keyframes"),
        "smoothness": pm.get("smoothness"),
        "metrics": pm.get("metrics"),
    }


_VIDEO_DECONSTRUCT_MODULE: Any | None = None


def _video_deconstruct_module() -> Any:
    """Load `video_deconstruct.py` without depending on the caller's `sys.path`."""
    global _VIDEO_DECONSTRUCT_MODULE
    if _VIDEO_DECONSTRUCT_MODULE is None:
        import importlib.util

        spec = importlib.util.spec_from_file_location("bench_video_deconstruct", TOOL_DIR / "video_deconstruct.py")
        if spec is None or spec.loader is None:
            raise RuntimeError("cannot load video_deconstruct.py")
        module = importlib.util.module_from_spec(spec)
        sys.modules[spec.name] = module
        spec.loader.exec_module(module)
        _VIDEO_DECONSTRUCT_MODULE = module
    return _VIDEO_DECONSTRUCT_MODULE


def detect_frame_ramps(
    shot_rgb: list[np.ndarray],
    sub_y: int,
    flash_locals: set[int] | None = None,
) -> dict[str, Any]:
    """Thin wrapper around `video_deconstruct.detect_frame_ramps` (patchable in tests)."""
    return _video_deconstruct_module().detect_frame_ramps(shot_rgb, sub_y, flash_locals)


def _flash_locals(shot: dict[str, Any]) -> set[int]:
    flashes: set[int] = set()
    for row in shot.get("flashBeats") or []:
        raw = row.get("localFrame") if isinstance(row, dict) else row
        if raw is None:
            continue
        try:
            flashes.add(int(raw))
        except (TypeError, ValueError):
            continue
    return flashes


def _shift_ramp_to_segment(
    ramp: dict[str, Any],
    seg: dict[str, Any],
    seg_index: int,
) -> dict[str, Any]:
    """Rebase a locally detected ramp onto the shot timeline and tag its beat."""
    shifted = dict(ramp)
    offset = int(seg["startLocal"])
    shifted["startLocal"] = int(_finite(shifted.get("startLocal"), 0)) + offset
    shifted["endLocal"] = int(_finite(shifted.get("endLocal"), 0)) + offset
    shifted["segment"] = seg_index
    return shifted


def _refresh_shot_frame_ramps(
    shot: dict[str, Any],
    frames: list[np.ndarray],
    sub_y: int,
) -> dict[str, Any]:
    """Re-detect shot-level ramps, then try a beat-local ramp when the whole shot did not ramp.

    A long stable opening beat can hide a short relight in one later beat: the whole-shot detector
    refuses the one/two-frame flip but the beat itself is a genuine 12+ frame transition. In that
    case the beat result is rebased onto the shot timeline and tagged with `segment`, so
    `_frame_ramps` can keep it out of every other beat.
    """
    if not frames:
        shot["colorRamp"] = None
        shot["exposureRamp"] = None
        return {}
    shot_rgb = [np.ascontiguousarray(frame[:, :, ::-1]) for frame in frames]
    flashes = _flash_locals(shot)
    hints = detect_frame_ramps(shot_rgb, sub_y, flashes) or {}
    shot["colorRamp"] = hints.get("colorRamp")
    shot["exposureRamp"] = hints.get("exposureRamp")
    if shot["colorRamp"] is not None:
        return hints

    for fallback_index, seg in enumerate(_sub_segments(shot)):
        start = max(0, min(len(frames), int(seg["startLocal"])))
        end = max(start, min(len(frames), int(seg["endLocalExclusive"])))
        if end - start < 12:
            continue
        seg_flashes = {frame - start for frame in flashes if start <= frame < end}
        seg_hints = detect_frame_ramps(shot_rgb[start:end], sub_y, seg_flashes) or {}
        color = seg_hints.get("colorRamp")
        exposure = seg_hints.get("exposureRamp")
        if not color and not exposure:
            continue
        seg_index = int(_finite(seg.get("index"), fallback_index))
        if color:
            shot["colorRamp"] = _shift_ramp_to_segment(color, seg, seg_index)
        if exposure and shot.get("exposureRamp") is None:
            shot["exposureRamp"] = _shift_ramp_to_segment(exposure, seg, seg_index)
        if shot.get("colorRamp") is not None:
            break
    return hints


def _solve_subsegment_motion(
    mr: Any,
    shot: dict[str, Any],
    frames: list[np.ndarray],
    sub_y: int,
) -> int:
    """Re-fit every temporal sub-beat with the current solver; returns how many were updated.

    `resolve_motion_for_shot` used to refresh only the shot-level curves, leaving each
    `subSegments[i].parametricMotion` on the stale deconstruction cache (often `static`). The bench
    then rendered the shot-level static track for every beat, so a freshly solved 2x push-in never
    reached the plan. The solved curve is stored on the original `shot["subSegments"]` dictionary,
    not on the normalized copy `_sub_segments` returns. Beats shorter than four frames carry no
    reliable registration evidence and are left alone.
    """
    segments = _sub_segments(shot)
    if not segments:
        return 0
    # `_sub_segments` returns normalized copies. Keep the source dictionaries alongside them so
    # the fresh curves are written into `shot["subSegments"]` instead of a temporary copy that is
    # discarded when this function returns.
    sources: list[tuple[int, int, dict[str, Any]]] = []
    for raw in shot.get("subSegments") or []:
        if not isinstance(raw, dict):
            continue
        try:
            raw_start = int(raw.get("startLocal") or 0)
            raw_end = int(raw.get("endLocalExclusive") or 0)
        except (TypeError, ValueError):
            continue
        if raw_end - raw_start >= 1:
            sources.append((raw_start, raw_end, raw))
    sources.sort(key=lambda item: item[0])
    holds = {int(h) for h in (shot.get("holdsLocal") or []) if str(h).lstrip("-").isdigit()}
    updated = 0
    frame_count = len(frames)
    frame_h = int(frames[0].shape[0]) if frames else 0
    tight_sub_y = int(round(frame_h * 0.77))
    for position, seg in enumerate(segments):
        start = max(0, min(frame_count, int(seg["startLocal"])))
        end = max(start, min(frame_count, int(seg["endLocalExclusive"])))
        if end - start < 4:
            continue
        seg_frames = frames[start:end]
        raw_anchor = seg.get("anchorLocal")
        if raw_anchor is None:
            anchor_local = 0
        else:
            anchor_local = int(_finite(raw_anchor, start)) - start
        anchor_local = max(0, min(len(seg_frames) - 1, anchor_local))
        seg_holds = {h - start for h in holds if 0 < h - start < len(seg_frames)}
        try:
            fitted = mr.fit_parametric_motion(
                seg_frames,
                anchor_local=anchor_local,
                true_holds=seg_holds,
                sub_y=sub_y,
            )
            # Two-line bilingual subtitles reach above the default single-line mask (0.8125h),
            # which locks the registration onto the text instead of the plate. Retry with a
            # tighter body crop only when the first pass found no usable motion.
            if (
                isinstance(fitted, dict)
                and str(fitted.get("mode") or "") == "low_confidence"
                and frame_h > 0
                and sub_y > tight_sub_y
            ):
                retry = mr.fit_parametric_motion(
                    seg_frames,
                    anchor_local=anchor_local,
                    true_holds=seg_holds,
                    sub_y=tight_sub_y,
                )
                if isinstance(retry, dict) and str(retry.get("mode") or "") in ("smooth", "stepped"):
                    fitted = retry
        except (cv2.error, OSError, RuntimeError, ValueError):
            continue
        compact = _compact_pm(fitted)
        if compact is None:
            continue
        target = sources[position][2] if position < len(sources) else seg
        if target is not seg:
            try:
                same_range = (
                    int(target.get("startLocal") or 0) == int(seg["startLocal"])
                    and int(target.get("endLocalExclusive") or 0) == int(seg["endLocalExclusive"])
                )
            except (TypeError, ValueError):
                same_range = False
            if not same_range:
                target = seg
        target["parametricMotion"] = compact
        updated += 1
    return updated


def resolve_motion_for_shot(
    shot: dict[str, Any],
    frames: list[np.ndarray],
    sub_y: int,
) -> dict[str, Any]:
    """Re-solve one shot's bg/fg parametric motion (and every sub-beat) with the current solver."""
    import importlib.util

    spec = importlib.util.spec_from_file_location("bench_motion_retarget", TOOL_DIR / "motion_retarget.py")
    if spec is None or spec.loader is None:
        raise RuntimeError("cannot load motion_retarget.py")
    mr = importlib.util.module_from_spec(spec)
    sys.modules[spec.name] = mr
    spec.loader.exec_module(mr)

    holds = {int(h) for h in (shot.get("holdsLocal") or []) if str(h).lstrip("-").isdigit()}
    anchors = shot.get("poseAnchors") or []
    anchor = int(anchors[0].get("localFrame") or 0) if anchors else 0
    frame_count = len(frames)
    anchor = max(0, min(frame_count - 1, anchor))
    fg_bbox = shot.get("fgBbox") if shot.get("hasIndependentFgMotion") else None
    solved = mr.solve_fg_bg_parametric(
        frames,
        fg_bbox=fg_bbox,
        true_holds=holds,
        anchor_local=anchor,
        sub_y=sub_y,
    )
    updated_segments = _solve_subsegment_motion(mr, shot, frames, sub_y)
    # Re-detect the frame ramps against the freshly decoded frames and return them, so a stale
    # cross-shot `colorRamp`/`exposureRamp` is refreshed or cleared instead of grading this shot
    # with the previous shot's transition. The helper writes the result back onto `shot`.
    _refresh_shot_frame_ramps(shot, frames, sub_y)
    return {
        "bgParametricMotion": _compact_pm(solved.get("bgParametricMotion")),
        "fgParametricMotion": _compact_pm(solved.get("fgParametricMotion")),
        "fgBbox": solved.get("fgBbox") or fg_bbox,
        "anchorLocal": anchor,
        "colorRamp": shot.get("colorRamp"),
        "exposureRamp": shot.get("exposureRamp"),
        "subSegmentsResolved": updated_segments,
    }


STALE_MOTION_CODES = {"invalid_param_scale", "implausible_param_offset"}


def _moving_pm(pm: Any) -> bool:
    return (
        isinstance(pm, dict)
        and str(pm.get("mode") or "") in ("smooth", "stepped")
        and len(pm.get("keyframes") or []) >= 2
    )


def _subsegment_motion_stale(shot: dict[str, Any]) -> bool:
    """True when a beat curve is still the old cached `static` while the shot/other beat moves."""
    segments = [seg for seg in _sub_segments(shot) if int(seg["endLocalExclusive"]) - int(seg["startLocal"]) >= 4]
    if not segments:
        return False
    shot_moving = _moving_pm(shot.get("bgParametricMotion") or shot.get("parametricMotion")) or _moving_pm(
        shot.get("fgParametricMotion")
    )
    any_segment_moving = any(_moving_pm(seg.get("parametricMotion")) for seg in segments)
    for seg in segments:
        pm = seg.get("parametricMotion")
        if not isinstance(pm, dict) or not pm.get("mode"):
            return True
        if not _moving_pm(pm) and (shot_moving or any_segment_moving):
            return True
    return False


def _recorded_motion_issues(
    shot: dict[str, Any],
    frames: int,
    width: int,
    height: int,
) -> list[tuple[str, str]]:
    """Run `motion_validation` over the recorded bg AND fg curves of one shot."""
    shot_id = str(shot.get("shotId") or shot.get("name"))
    issues: list[tuple[str, str]] = []
    bg_pm = shot.get("bgParametricMotion") or shot.get("parametricMotion")
    issues.extend(motion_validation(bg_pm, eval_motion(bg_pm, frames), width, height, f"{shot_id} bgParametricMotion"))
    fg_pm = shot.get("fgParametricMotion")
    if fg_pm:
        issues.extend(motion_validation(fg_pm, eval_motion(fg_pm, frames), width, height, f"{shot_id} fgParametricMotion"))
    return issues


def maybe_resolve_motion(
    decon: dict[str, Any],
    decon_path: Path,
    shots: list[dict[str, Any]],
    reference: Path,
    mode: str,
    render_size: tuple[int, int],
    warnings: list[tuple[str, str]],
) -> dict[str, str]:
    """Refresh stale recorded motion with the current solver (`auto` only where needed)."""
    outcome: dict[str, str] = {}
    if mode == "reuse":
        return {str(s.get("shotId") or s.get("name")): "recorded" for s in shots}
    width = int(decon.get("width") or 1280)
    height = int(decon.get("height") or 720)
    sub_y = int(decon.get("subY") or round(height * 0.8125))
    capture = cv2.VideoCapture(str(reference))
    if not capture.isOpened():
        warnings.append(("missing_source_frames", f"cannot open {reference} to re-solve motion"))
        return {str(s.get("shotId") or s.get("name")): "recorded" for s in shots}
    try:
        for shot in shots:
            shot_id = str(shot.get("shotId") or shot.get("name"))
            start = int(shot.get("startFrame") or 0)
            frames = int(shot.get("durationFrames") or (int(shot["endFrameExclusive"]) - start))
            # `motion_validation` is the single source of truth: it already flags both runaway
            # scales and implausible offsets on bg and fg. S24 used to be reused because only the
            # fg scale was checked while its stale fg offset (1907px) and bg 0.2643x slipped by.
            recorded_issues = _recorded_motion_issues(shot, frames, width, height)
            stale_codes = sorted({code for code, _ in recorded_issues if code in STALE_MOTION_CODES})
            stale_segments = _subsegment_motion_stale(shot)
            if mode != "always" and not stale_codes and not stale_segments:
                outcome[shot_id] = "recorded"
                continue
            capture.set(cv2.CAP_PROP_POS_FRAMES, max(0, start))
            decoded: list[np.ndarray] = []
            for _ in range(frames):
                ok, frame = capture.read()
                if not ok:
                    break
                decoded.append(frame)
            if len(decoded) < 2:
                warnings.append(("missing_source_frames", f"{shot_id}: only {len(decoded)} frames for re-solve"))
                outcome[shot_id] = "recorded"
                continue
            solved = resolve_motion_for_shot(shot, decoded, sub_y)
            shot["bgParametricMotion"] = solved["bgParametricMotion"]
            shot["fgParametricMotion"] = solved["fgParametricMotion"]
            if "colorRamp" in solved:
                shot["colorRamp"] = solved.get("colorRamp")
            if "exposureRamp" in solved:
                shot["exposureRamp"] = solved.get("exposureRamp")
            if solved.get("fgBbox") and not shot.get("fgBbox"):
                shot["fgBbox"] = solved["fgBbox"]
            shot["_benchMotionSource"] = "resolved"
            if solved.get("subSegmentsResolved"):
                shot["_benchSubSegmentsResolved"] = int(solved["subSegmentsResolved"])
            outcome[shot_id] = "resolved"
            stale_label = ",".join(stale_codes) or ("subSegments" if stale_segments else mode)
            log(
                f"re-solved motion for {shot_id} with the current solver "
                f"(stale={stale_label}, "
                f"bg={(shot['bgParametricMotion'] or {}).get('mode')}, "
                f"fg={(shot['fgParametricMotion'] or {}).get('mode')}, "
                f"beats={solved.get('subSegmentsResolved', 0)})"
            )
    finally:
        capture.release()
    return outcome


def build_layers(
    shot: dict[str, Any],
    decon: dict[str, Any],
    decon_dir: Path,
    out_dir: Path,
    width: int,
    height: int,
    warnings: list[tuple[str, str]],
    supplement: dict[str, list[dict[str, Any]]] | None = None,
) -> tuple[list[dict[str, Any]], dict[str, Any]]:
    """Build plan layers for one shot from its prepared assets and recorded motion."""
    shot_id = str(shot.get("shotId") or shot.get("name"))
    frames = int(shot.get("durationFrames") or (int(shot["endFrameExclusive"]) - int(shot["startFrame"])))
    holds = {int(h) for h in (shot.get("holdsLocal") or []) if str(h).lstrip("-").isdigit()}
    bases = (decon_dir, decon_dir.parent, TOOL_DIR.parent)

    bg_pm = shot.get("bgParametricMotion") or shot.get("parametricMotion")
    fg_pm = shot.get("fgParametricMotion")
    bg_raw = eval_motion(bg_pm, frames)
    fg_raw = eval_motion(fg_pm, frames) if fg_pm else None
    bg_traj = clamp_motion_for_render(bg_raw, width, height)
    fg_traj = clamp_motion_for_render(fg_raw, width, height) if fg_raw is not None else None

    warnings.extend(motion_validation(bg_pm, bg_raw, width, height, f"{shot_id} bgParametricMotion"))
    if fg_pm and fg_raw is not None:
        warnings.extend(motion_validation(fg_pm, fg_raw, width, height, f"{shot_id} fgParametricMotion"))

    # Background plates are resolved first: foreground isolation depends on which beat switched to a
    # standalone plate that the prepared cutout no longer belongs to.
    bg_specs = resolve_bg_layers(shot, bases, frames, bg_traj, holds, width, height, supplement)
    fg_specs = (
        resolve_fg_layers(
            shot,
            bases,
            frames,
            fg_pm,
            fg_traj,
            holds,
            bg_specs,
            supplement=supplement,
            width=width,
            height=height,
        )
        if fg_pm
        else []
    )
    if len(bg_specs) > 1:
        log(
            f"{shot_id} background switches: "
            + ", ".join(f"{Path(s['path']).name}[{s['inFrame']}:{s['outFrame']}]" for s in bg_specs)
        )

    layers: list[dict[str, Any]] = []
    info: dict[str, Any] = {
        "bgPlate": None,
        "bgLayers": [],
        "fgCutout": None,
        "fgLayers": [],
        "fgParts": 0,
        "plateRect": None,
        "padding": "edge",
        "subSegments": [int(s.get("index") or i) for i, s in enumerate(_sub_segments(shot))],
    }

    multiple_bg = len(bg_specs) > 1
    for index, spec in enumerate(bg_specs):
        plate = read_image(Path(spec["path"]), cv2.IMREAD_COLOR)
        if plate is None:
            warnings.append(("missing_bg_plate", f"{shot_id}: unreadable plate {spec['path']}"))
            continue
        if plate.shape[1] != width or plate.shape[0] != height:
            plate = cv2.resize(plate, (width, height), interpolation=cv2.INTER_AREA)
        rect = plate_rect_for_motion(spec["traj"], width, height)
        padded = pad_plate_edge(plate, rect)
        out_name = f"{shot_id}_bg_plate_edge.png" if not multiple_bg else f"{shot_id}_bg_seg{index:02d}.png"
        plate_out = out_dir / "plates" / out_name
        write_png(plate_out, padded)
        info["bgLayers"].append(
            {
                "path": str(plate_out),
                "sourcePlate": str(spec["path"]),
                "origin": spec.get("origin"),
                "inFrame": int(spec["inFrame"]),
                "outFrame": int(spec["outFrame"]),
            }
        )
        if info["bgPlate"] is None:
            info["bgPlate"] = str(plate_out)
            info["plateRect"] = list(rect)
            info["platePixels"] = [int(padded.shape[1]), int(padded.shape[0])]
        center = ((rect[0] + rect[2]) * 0.5, (rect[1] + rect[3]) * 0.5)
        # Keep the energy-shaped peaks as plan keyframes too, not just in the evaluated `traj`.
        key_pm = spec.get("pm") or bg_pm
        extra_times = [int(t) for t in spec.get("keyTimes") or []]
        if extra_times:
            keyframes = list((key_pm or {}).get("keyframes") or [])
            known = {int(_finite(key.get("f"), -1)) for key in keyframes}
            keyframes.extend({"f": t, "ease": "linear"} for t in extra_times if t not in known)
            key_pm = {**(key_pm or {}), "keyframes": keyframes}
        layer: dict[str, Any] = {
            "type": "image",
            "role": "bg",
            "name": f"bg_{shot_id}" if not multiple_bg else f"bg_{shot_id}_seg{index:02d}",
            "path": str(plate_out),
            "x": int(rect[0]),
            "y": int(rect[1]),
            "width": int(rect[2] - rect[0]),
            "height": int(rect[3] - rect[1]),
            "trim": False,
            "padMode": "edge",
            "sourcePlate": str(spec["path"]),
            "keyframes": hold_safe_keys(spec["traj"], key_pm, holds, width, height, center),
        }
        if multiple_bg or int(spec["inFrame"]) > 0 or int(spec["outFrame"]) < frames:
            layer["inFrame"] = int(spec["inFrame"])
            layer["outFrame"] = int(spec["outFrame"])
        layers.append(layer)
    if not bg_specs:
        warnings.append(
            (
                "missing_bg_plate",
                f"{shot_id}: no preparedAssets.bgClean / sourcePlate on disk (checked {decon_dir})",
            )
        )

    multiple_fg = len(fg_specs) > 1
    for index, spec in enumerate(fg_specs):
        fg = read_image(Path(spec["path"]), cv2.IMREAD_UNCHANGED)
        if fg is None:
            warnings.append(("missing_fg_cutout", f"{shot_id}: unreadable cutout {spec['path']}"))
            continue
        if fg.ndim == 2:
            fg = cv2.cvtColor(fg, cv2.COLOR_GRAY2BGRA)
        elif fg.shape[2] == 3:
            fg = cv2.cvtColor(fg, cv2.COLOR_BGR2BGRA)
        fg = _cutout_to_canvas(fg, spec.get("bounds"), width, height)
        part_index = int(spec["partIndex"]) if "partIndex" in spec else None
        part_tag = f"_part{part_index:02d}" if part_index is not None else ""
        out_name = (
            f"{shot_id}_fg_cutout.png"
            if not multiple_fg
            else f"{shot_id}_fg_seg{index:02d}{part_tag}.png"
        )
        fg_out = out_dir / "plates" / out_name
        write_png(fg_out, fg)
        info["fgLayers"].append(
            {
                "path": str(fg_out),
                "sourcePlate": str(spec["path"]),
                "inFrame": int(spec["inFrame"]),
                "outFrame": int(spec["outFrame"]),
                **({"partIndex": part_index, "partKind": spec.get("partKind")} if part_index is not None else {}),
            }
        )
        if part_index is not None:
            info["fgParts"] = int(info.get("fgParts") or 0) + 1
        if info["fgCutout"] is None:
            info["fgCutout"] = str(fg_out)
        key_times = sorted(
            {
                0,
                frames - 1,
                int(spec["inFrame"]),
                max(0, int(spec["outFrame"]) - 1),
                *[int(t) for t in spec.get("keyTimes") or []],
            }
        )
        key_pm = {"keyframes": [{"f": int(t), "ease": "linear"} for t in key_times if 0 <= int(t) < frames]}
        layer: dict[str, Any] = {
            "type": "image",
            "role": "foreground",
            "name": (
                f"fg_{shot_id}"
                if not multiple_fg
                else f"fg_{shot_id}_seg{index:02d}{part_tag}"
            ),
            "path": str(fg_out),
            "x": 0,
            "y": 0,
            "width": int(width),
            "height": int(height),
            "trim": False,
            "sourcePlate": str(spec["path"]),
            "keyframes": hold_safe_keys(
                spec["traj"], key_pm, holds, width, height, (width * 0.5, height * 0.5)
            ),
        }
        if part_index is not None:
            layer["partIndex"] = part_index
            if spec.get("partKind"):
                layer["partKind"] = spec["partKind"]
            layer["partDepth"] = spec.get("partDepth")
        if multiple_fg or int(spec["inFrame"]) > 0 or int(spec["outFrame"]) < frames:
            layer["inFrame"] = int(spec["inFrame"])
            layer["outFrame"] = int(spec["outFrame"])
        layers.append(layer)
    if not fg_specs and bool(shot.get("hasIndependentFgMotion")):
        warnings.append(
            (
                "missing_fg_cutout",
                f"{shot_id}: hasIndependentFgMotion but no prepared cutout; rendering background only",
            )
        )
    return layers, info


def _compact_pose_anchors(shot: dict[str, Any]) -> list[dict[str, Any]]:
    """Keep the anchors bench actually matched against, without raw detector noise."""
    anchors: list[dict[str, Any]] = []
    for anchor in shot.get("poseAnchors") or []:
        if not isinstance(anchor, dict):
            continue
        anchors.append(
            {
                "index": int(_finite(anchor.get("index"), len(anchors))),
                "localFrame": int(_finite(anchor.get("localFrame"), 0)),
                "globalFrame": int(_finite(anchor.get("globalFrame"), 0)),
                "role": anchor.get("role"),
                "reason": anchor.get("reason"),
                "corrFromPrimary": anchor.get("corrFromPrimary"),
                "rawPath": anchor.get("rawPath"),
                "cleanPath": anchor.get("cleanPath"),
            }
        )
    return anchors


def _compact_prepared_assets(shot: dict[str, Any]) -> dict[str, Any]:
    """Prepared plate/cutout metadata carried into `bench_deconstruction.json`."""
    prepared = shot.get("preparedAssets") or {}
    keys = (
        "sourcePlate",
        "bgClean",
        "fgCutout",
        "method",
        "tightBounds",
        "sameShotAssets",
        "quality",
        "fgParts",
        "fgSplitMode",
    )
    compact: dict[str, Any] = {}
    for key in keys:
        value = prepared.get(key)
        if value not in (None, [], {}):
            compact[key] = value
    return compact


def build_plan(
    decon: dict[str, Any],
    shots: list[dict[str, Any]],
    decon_path: Path,
    out_dir: Path,
    width: int,
    height: int,
    fps: float,
    warnings: list[tuple[str, str]],
    supplements: dict[str, dict[str, list[dict[str, Any]]]] | None = None,
) -> tuple[dict[str, Any], dict[str, Any]]:
    decon_dir = decon_path.parent
    plan_shots: list[dict[str, Any]] = []
    timeline: list[dict[str, Any]] = []
    plate_info: dict[str, Any] = {}
    cursor = 0
    for shot in shots:
        frames = int(shot.get("durationFrames") or (int(shot["endFrameExclusive"]) - int(shot["startFrame"])))
        shot_id = str(shot.get("shotId") or shot.get("name"))
        layers, info = build_layers(
            shot,
            decon,
            decon_dir,
            out_dir,
            width,
            height,
            warnings,
            _supplement_for_shot(supplements, shot),
        )
        plan_shots.append(
            {
                "name": shot_id,
                "shotId": shot_id,
                "project": f"shots/{shot_id}.comp",
                "start": cursor,
                "frames": frames,
                "sourceStartFrame": int(shot.get("startFrame") or 0),
                "holdsLocal": sorted({int(h) for h in (shot.get("holdsLocal") or []) if str(h).lstrip("-").isdigit()}),
                "hardSnapsLocal": shot.get("hardSnapsLocal") or [],
                "needsLayerDecomp": bool(shot.get("needsLayerDecomp")),
                "hasIndependentFgMotion": bool(shot.get("hasIndependentFgMotion")),
                "fgVsBgDeltaPx": shot.get("fgVsBgDeltaPx"),
                "invertStrobes": [int(v) for v in (shot.get("invertStrobes") or []) if str(v).lstrip("-").isdigit()],
                "flashBeats": shot.get("flashBeats") or [],
                "motionEnergyProfile": shot.get("motionEnergyProfile") or {},
                "bgParametricMotion": shot.get("bgParametricMotion"),
                "fgParametricMotion": shot.get("fgParametricMotion"),
                "motionSource": shot.get("_benchMotionSource", "recorded"),
                "colorSpec": shot.get("colorSpec") or {},
                "colorGrade": _color_grade(shot.get("colorSpec")),
                "colorRamp": shot.get("colorRamp"),
                "exposureRamp": shot.get("exposureRamp"),
                "wipeExit": shot.get("wipeExit"),
                "subSegments": _sub_segments(shot),
                "preparedQuality": (shot.get("preparedAssets") or {}).get("quality") or {},
                "layers": layers,
            }
        )
        timeline.append(
            {
                "shotId": shot_id,
                "startFrame": cursor,
                "endFrameExclusive": cursor + frames,
                "durationFrames": frames,
                "sourceStartFrame": int(shot.get("startFrame") or 0),
                # Re-solved tracks must land in bench_deconstruction.json too, so the recorded
                # bench plan is self-describing and fidelity can see the same curves it rendered.
                "bgParametricMotion": shot.get("bgParametricMotion"),
                "fgParametricMotion": shot.get("fgParametricMotion"),
                "motionSource": shot.get("_benchMotionSource", "recorded"),
                "fgBbox": shot.get("fgBbox"),
                "colorSpec": shot.get("colorSpec") or {},
                "colorRamp": shot.get("colorRamp"),
                "exposureRamp": shot.get("exposureRamp"),
                "wipeExit": shot.get("wipeExit"),
                # Segment beats carry their own `colorSpec` + `midAnchor*` so the recorded bench
                # manifest explains every plate/FG switch the renderer made.
                "subSegments": _sub_segments(shot),
                "poseAnchors": _compact_pose_anchors(shot),
                "preparedAssets": _compact_prepared_assets(shot),
                "motionEnergyProfile": shot.get("motionEnergyProfile") or {},
            }
        )
        plate_info[shot_id] = info
        cursor += frames
    plan = {
        "width": width,
        "height": height,
        "fps": fps,
        "frames": cursor,
        "audio": None,
        "project": "Bench.comp",
        "video": "Candidate_Bench.mp4",
        "strictSeparation": True,
        "deconstruction": str(decon_path),
        "assets": {},
        "shots": plan_shots,
    }
    bench_decon = {
        "sourceVideo": decon.get("sourceVideo"),
        "width": width,
        "height": height,
        "fps": fps,
        "totalFrames": cursor,
        "shots": timeline,
        "sourceTotalFrames": decon.get("totalFrames"),
        "subY": decon.get("subY"),
        "selectedShots": [t["shotId"] for t in timeline],
    }
    return plan, {"deconstruction": bench_decon, "plates": plate_info, "timeline": timeline}


# --------------------------------------------------------------------------- analysis pass


def refresh_separation_diagnostics(
    decon: dict[str, Any],
    shots: list[dict[str, Any]],
    decon_path: Path,
    out_dir: Path,
) -> Path:
    """Re-measure `hardBorderCut` with the current seedream code and write a corrected decon copy.

    `analyze-plan` reads separation quality flags from the deconstruction manifest, so a manifest
    produced by an older detector keeps flagging a canvas-flush corner overlay (S08) even though
    the current detector ignores frame edges. Re-check the actual prepared cutouts (with their
    tightBounds placement) and hand the analysis a corrected copy; the original manifest is never
    modified.
    """
    updated = json.loads(json.dumps(decon))
    by_id: dict[str, dict[str, Any]] = {}
    for row in updated.get("shots") or []:
        if isinstance(row, dict) and row.get("shotId"):
            by_id[normalize_shot_id(str(row["shotId"]))] = row
    seedream = None
    changed = False
    for shot in shots:
        shot_id = normalize_shot_id(str(shot.get("shotId") or shot.get("name")))
        target = by_id.get(shot_id)
        prepared = shot.get("preparedAssets") or {}
        quality = prepared.get("quality") or {}
        if target is None or not quality or "hardBorderCut" not in quality:
            continue
        cutout = resolve_path(
            prepared.get("fgCutout"), decon_path.parent, decon_path.parent.parent, TOOL_DIR.parent
        )
        if cutout is None:
            continue
        rgba = read_image(cutout, cv2.IMREAD_UNCHANGED)
        if rgba is None or rgba.ndim < 3 or rgba.shape[2] < 4:
            continue
        if seedream is None:
            seedream = _seedream_assets()
        diag = seedream._measure_hard_border_cut(rgba, prepared.get("tightBounds"))
        target_quality = dict((target.get("preparedAssets") or {}).get("quality") or {})
        if bool(target_quality.get("hardBorderCut")) != bool(diag["hardBorderCut"]):
            changed = True
        target_quality["hardBorderCut"] = bool(diag["hardBorderCut"])
        target_quality["hardBorderCutRatio"] = float(diag["hardBorderCutRatio"])
        target.setdefault("preparedAssets", {})["quality"] = target_quality
    if not changed:
        return decon_path
    refreshed = out_dir / "bench_source_decon.json"
    write_json(refreshed, updated)
    log(f"separation diagnostics refreshed with current detectors: {refreshed}")
    return refreshed


def run_analyze_plan(plan_path: Path, decon_path: Path, node: str | None) -> dict[str, Any]:
    if node is None:
        return {"available": False, "warnings": [], "blocking": False, "codes": {}, "error": "node not found on PATH"}
    cmd = [
        node,
        str(BUILDER_JS),
        "analyze-plan",
        "--plan",
        str(plan_path),
        "--decon",
        str(decon_path),
        "--json",
    ]
    try:
        proc = subprocess.run(cmd, capture_output=True, text=True, timeout=300)
    except (OSError, subprocess.SubprocessError) as exc:
        return {"available": False, "warnings": [], "blocking": False, "codes": {}, "error": str(exc)}
    if proc.returncode not in (0, 1):
        return {
            "available": False,
            "warnings": [],
            "blocking": False,
            "codes": {},
            "error": (proc.stderr or proc.stdout or f"exit {proc.returncode}").strip()[-1200:],
        }
    try:
        payload = json.loads(proc.stdout)
    except json.JSONDecodeError:
        return {
            "available": False,
            "warnings": [],
            "blocking": False,
            "codes": {},
            "error": (proc.stderr or proc.stdout).strip()[-1200:],
        }
    payload["available"] = True
    payload["exitCode"] = proc.returncode
    return payload


# ---------------------------------------------------------------------------- render pass


class ClipWriter:
    def __init__(self, path: Path, fps: float, size: tuple[int, int]):
        self.path = path
        path.parent.mkdir(parents=True, exist_ok=True)
        self.writer = cv2.VideoWriter(str(path), cv2.VideoWriter_fourcc(*"mp4v"), fps, size)
        if not self.writer.isOpened():
            raise RuntimeError(f"could not open video writer: {path}")
        self.frames = 0

    def write(self, frame: np.ndarray) -> None:
        self.writer.write(frame)
        self.frames += 1

    def close(self) -> None:
        self.writer.release()


def decode_shot_frames(capture: cv2.VideoCapture, start: int, count: int, size: tuple[int, int]) -> list[np.ndarray]:
    capture.set(cv2.CAP_PROP_POS_FRAMES, max(0, int(start)))
    out: list[np.ndarray] = []
    for _ in range(count):
        ok, frame = capture.read()
        if not ok:
            break
        out.append(cv2.resize(frame, size, interpolation=cv2.INTER_AREA))
    return out


# A wipe exit is only replayed when the canvas border cuts the occluder: a block that enters or
# leaves past the frame edge has a separable silhouette. A box floating inside the frame has no such
# evidence, and cutting it out produced a rectangular billboard with a black cut line drifting over
# the plate (the S24 f719 opening bright face filled most of the frame). Those beats keep the
# full-frame plate instead of gaining a floating crop.
WIPE_EXIT_MAX_AREA_FRAC = 0.80
WIPE_EXIT_MIN_EDGE_SPAN = 0.25
WIPE_EXIT_EDGE_TOL_PX = 2
# A real wipe exit either leaves the frame or collapses to a sliver by the reveal. An occluder that
# still covers a quarter of the frame at the end is a resident doorway/letterbox opening: cutting it
# out and sliding it produces the floating white rectangle instead of a reveal.
WIPE_EXIT_END_MAX_AREA_FRAC = 0.10
WIPE_EXIT_END_MAX_REMAINING_RATIO = 0.35


def _wipe_box_is_separable(
    bx0: int,
    by0: int,
    bx1: int,
    by1: int,
    rw: int,
    rh: int,
    reported_area: float = 0.0,
    reported_end_area: float | None = None,
) -> bool:
    """True when the occluder box is a local block the canvas border cuts, not a floating crop.

    Three generic guards, all in reference-pixel space:

    * area: a box covering most of the frame is the frame's own bright face / flash, not a layer
      that can be cut out and translated without exposing a straight cut;
    * attachment: the box has to lie on a canvas border along a meaningful span, so it can enter or
      leave past the edge like a real foreground block. A detached box only leaves a rectangle
      floating over the plate once it slides;
    * exit: the occluder must actually go away. A box that still covers `>10%` of the frame at the
      reveal, and has not shrunk below `35%` of its opening area, is a persistent opening (a
      doorway/window around the subject), not a foreground block sliding out. `None` means the
      deconstruction pass did not measure an end area, so only the first two guards apply.
    """
    bw = max(1, int(bx1) - int(bx0))
    bh = max(1, int(by1) - int(by0))
    area = (bw * bh) / float(max(1, int(rw) * int(rh)))
    try:
        hint = float(reported_area)
    except (TypeError, ValueError):
        hint = 0.0
    if math.isfinite(hint):
        area = max(area, hint)
    if area > WIPE_EXIT_MAX_AREA_FRAC:
        return False
    if reported_end_area is not None:
        try:
            end_area = float(reported_end_area)
        except (TypeError, ValueError):
            end_area = None
        if end_area is not None and math.isfinite(end_area):
            end_area = max(0.0, min(1.0, end_area))
            shrunk = end_area <= WIPE_EXIT_END_MAX_REMAINING_RATIO * max(area, 1e-6)
            if end_area > WIPE_EXIT_END_MAX_AREA_FRAC and not shrunk:
                return False
    min_w = WIPE_EXIT_MIN_EDGE_SPAN * int(rw)
    min_h = WIPE_EXIT_MIN_EDGE_SPAN * int(rh)
    tol = WIPE_EXIT_EDGE_TOL_PX
    return (
        (bx0 <= tol and bh >= min_h)
        or (bx1 >= int(rw) - tol and bh >= min_h)
        or (by0 <= tol and bw >= min_w)
        or (by1 >= int(rh) - tol and bw >= min_w)
    )


def _wipe_exit_layer(
    shot: dict[str, Any],
    ref_frames: list[np.ndarray],
    width: int,
    height: int,
    frames: int,
) -> dict[str, Any] | None:
    """Rebuild the opening occluder as its own layer so it slides out and reveals the plate.

    The deconstruction pass reports the occluder's first-frame box, its travel and when the plate
    settles. Cutting that box out of the reference's first frame and translating it by the measured
    `exitDx/exitDy` before `revealedAnchorLocal` keeps the opening animation instead of starting the
    composite on the revealed frame and dropping the exit entirely.

    The cut is feathered *outward*, into an apron sampled around the box, rather than eroded inward
    inside it. The apron holds the plate the occluder has not covered, so blending it into the
    revealed plate is invisible, while the occluder's own silhouette stays fully solid. Eroding the
    mask inside the box left a hard straight-edged rectangle that read as a floating white/black
    billboard once it slid out (S08 f207).

    Only separable occluders are rebuilt: a box that fills most of the frame or floats free of the
    canvas border is not a local foreground block (`_wipe_box_is_separable`). Cropping it produced a
    rectangular cut with a black frame around the opening bright face, so that beat keeps the
    full-frame plate and a smooth reveal instead.
    """
    wipe = shot.get("wipeExit") if isinstance(shot.get("wipeExit"), dict) else None
    if not wipe or not ref_frames or frames <= 1:
        return None
    box = wipe.get("occluderBboxLocal")
    reveal_raw = int(_finite(wipe.get("revealedAnchorLocal"), 0))
    if not box or len(box) != 4 or reveal_raw <= 0:
        return None
    reveal = max(1, min(frames, reveal_raw))
    ref = ref_frames[0]
    rh, rw = ref.shape[:2]
    if rw <= 0 or rh <= 0 or width <= 0 or height <= 0:
        return None
    kx, ky = rw / float(width), rh / float(height)
    bx0 = max(0, min(rw - 2, int(round(float(box[0]) * kx))))
    by0 = max(0, min(rh - 2, int(round(float(box[1]) * ky))))
    bx1 = min(rw, max(bx0 + 2, int(round(float(box[2]) * kx))))
    by1 = min(rh, max(by0 + 2, int(round(float(box[3]) * ky))))
    if not _wipe_box_is_separable(
        bx0,
        by0,
        bx1,
        by1,
        rw,
        rh,
        _finite(wipe.get("occluderAreaFrac"), 0.0),
        _finite(wipe.get("occluderAreaEndFrac"), None),
    ):
        return None
    cx0 = int(round(bx0 / max(1e-6, kx)))
    cy0 = int(round(by0 / max(1e-6, ky)))
    cw = max(2, int(round((bx1 - bx0) / max(1e-6, kx))))
    ch = max(2, int(round((by1 - by0) / max(1e-6, ky))))
    # Feather only the sides the crop cuts through the occluder. A side that sits on the canvas
    # border is the real end of the plate: feathering it would punch a translucent gap at the frame
    # edge, so it stays fully opaque.
    #
    # One apron pixel per dozen pixels of the short side keeps the band thin: the ramp is opaque at
    # the box edge and reaches 0 at the apron rim, so a sample a few pixels outside the box is
    # already down in the single digits. A wider band (it used to be 10% of the short side, up to 48
    # px) leaves the pixel just inside the rim at ~9% alpha, which reads as a plate-colored frame
    # sliding out with the occluder rather than a soft cut.
    feather = max(2, min(48, min(cw, ch) // 12))
    pad_l = feather if cx0 > 0 else 0
    pad_t = feather if cy0 > 0 else 0
    pad_r = feather if cx0 + cw < width else 0
    pad_b = feather if cy0 + ch < height else 0
    rx0 = max(0, bx0 - int(round(pad_l * kx)))
    ry0 = max(0, by0 - int(round(pad_t * ky)))
    rx1 = min(rw, bx1 + int(round(pad_r * kx)))
    ry1 = min(rh, by1 + int(round(pad_b * ky)))
    crop = ref[ry0:ry1, rx0:rx1]
    if crop.size == 0:
        return None
    px0 = int(round(rx0 / max(1e-6, kx)))
    py0 = int(round(ry0 / max(1e-6, ky)))
    pw = max(2, int(round(crop.shape[1] / max(1e-6, kx))))
    ph = max(2, int(round(crop.shape[0] / max(1e-6, ky))))
    piece = cv2.resize(crop, (pw, ph), interpolation=cv2.INTER_LINEAR)
    if piece.ndim == 2:
        piece = cv2.cvtColor(piece, cv2.COLOR_GRAY2BGR)
    # Ramp widths in piece pixels: opaque at the detected box edge, transparent at the apron rim.
    apron_l = max(0, cx0 - px0)
    apron_t = max(0, cy0 - py0)
    apron_r = max(0, (px0 + pw) - (cx0 + cw))
    apron_b = max(0, (py0 + ph) - (cy0 + ch))
    xs = np.arange(pw, dtype=np.float32)[None, :] + 0.5
    ys = np.arange(ph, dtype=np.float32)[:, None] + 0.5

    def _apron_ramp(distance: np.ndarray, apron: int) -> np.ndarray:
        if apron <= 0:
            return np.ones_like(distance)
        r = np.clip(distance / float(apron), 0.0, 1.0)
        return r * r * (3.0 - 2.0 * r)

    alpha = np.ones((ph, pw), dtype=np.float32)
    alpha *= _apron_ramp(xs, apron_l)
    alpha *= _apron_ramp(pw - xs, apron_r)
    alpha *= _apron_ramp(ys, apron_t)
    alpha *= _apron_ramp(ph - ys, apron_b)
    mask = np.clip(alpha * 255.0, 0, 255).astype(np.uint8)
    rgba = np.zeros((height, width, 4), dtype=np.uint8)
    qx0, qy0 = max(0, px0), max(0, py0)
    qx1, qy1 = min(width, px0 + pw), min(height, py0 + ph)
    if qx1 <= qx0 or qy1 <= qy0:
        return None
    rgba[qy0:qy1, qx0:qx1, :3] = piece[qy0 - py0 : qy1 - py0, qx0 - px0 : qx1 - px0]
    rgba[qy0:qy1, qx0:qx1, 3] = mask[qy0 - py0 : qy1 - py0, qx0 - px0 : qx1 - px0]
    exit_dx = _finite(wipe.get("exitDx"), 0.0)
    exit_dy = _finite(wipe.get("exitDy"), 0.0)
    exit_end = max(1, min(reveal, int(_finite(wipe.get("exitEndLocal"), reveal - 1))))
    traj: list[dict[str, float]] = []
    for f in range(frames):
        u = 1.0 if f >= reveal else min(1.0, f / float(exit_end))
        # Ease out: the occluder leaves fast and settles, matching a thrown/slid foreground.
        eased = 1.0 - (1.0 - float(np.clip(u, 0.0, 1.0))) ** 1.8
        traj.append({"offsetX": exit_dx * eased, "offsetY": exit_dy * eased, "scale": 1.0, "rot": 0.0})
    return {"rgba": rgba, "traj": traj, "inFrame": 0, "outFrame": int(reveal)}


def write_dense_contact(
    entries: list[tuple[str, np.ndarray, np.ndarray]],
    out_path: Path,
    cols: int = 3,
    cell_w: int = 320,
    max_entries: int = 240,
) -> dict[str, Any] | None:
    """Write `bench_dense_contact.png`: every 2nd-3rd frame as reference | candidate pairs."""
    if not entries:
        return None
    if len(entries) > max_entries:
        stride = int(math.ceil(len(entries) / float(max_entries)))
        entries = entries[::stride]
    sample = entries[0][1]
    if sample.ndim == 2:
        sample = cv2.cvtColor(sample, cv2.COLOR_GRAY2BGR)
    src_h, src_w = sample.shape[:2]
    cell_w = max(64, int(cell_w))
    cell_h = max(36, int(round(cell_w * src_h / max(1, src_w))))
    header = 16
    gap = 4
    rows = int(math.ceil(len(entries) / float(cols)))
    sheet_w = cols * (cell_w * 2 + gap) + gap
    sheet_h = rows * (cell_h + header + gap) + gap
    sheet = np.full((sheet_h, sheet_w, 3), 18, dtype=np.uint8)
    for idx, (label, ref_img, cand_img) in enumerate(entries):
        row, col = divmod(idx, cols)
        y0 = gap + row * (cell_h + header + gap)
        x0 = gap + col * (cell_w * 2 + gap)
        for slot, img in enumerate((ref_img, cand_img)):
            if img is None or getattr(img, "size", 0) == 0:
                continue
            thumb = cv2.resize(img, (cell_w, cell_h), interpolation=cv2.INTER_AREA)
            if thumb.ndim == 2:
                thumb = cv2.cvtColor(thumb, cv2.COLOR_GRAY2BGR)
            sheet[y0 + header : y0 + header + cell_h, x0 + slot * cell_w : x0 + (slot + 1) * cell_w] = thumb
        cv2.putText(
            sheet,
            str(label)[:48],
            (x0 + 2, y0 + header - 4),
            cv2.FONT_HERSHEY_SIMPLEX,
            0.38,
            (232, 238, 246),
            1,
            cv2.LINE_AA,
        )
    write_png(out_path, sheet)
    return {
        "path": str(out_path),
        "entries": len(entries),
        "cols": int(cols),
        "cell": [cell_w, cell_h],
        "size": [int(sheet_w), int(sheet_h)],
    }


def compose_shot(
    frames: int,
    width: int,
    height: int,
    render_w: int,
    render_h: int,
    bg_layers: list[dict[str, Any]],
    fg_layers: list[dict[str, Any]] | None,
    invert_frames: set[int],
    color_grades: list[dict[str, Any]] | None = None,
    ramps: list[dict[str, float]] | None = None,
) -> list[np.ndarray]:
    """Render one shot: each time-trimmed BG plate, then each time-trimmed FG layer, then grade.

    Backgrounds are trimmed per sub-beat (S24 doorway 0..46 -> crimson silhouette 46..77), so the
    plate is resolved per frame instead of once per shot. `ramps` carries the per-frame
    exposure/color ramp so a relit plate is relit smoothly instead of popped.
    """
    scale = render_w / float(width)
    per_frame_grades = color_grades or []
    per_frame_ramps = ramps or []
    bg = bg_layers or []
    layers = fg_layers or []
    out: list[np.ndarray] = []
    for f in range(frames):
        base = np.zeros((render_h, render_w, 3), dtype=np.float32)
        for layer in bg:
            in_frame = int(layer.get("inFrame", 0))
            out_frame = int(layer.get("outFrame", frames))
            if not (in_frame <= f < out_frame):
                continue
            matrix = canvas_affine(layer["traj"][f], width, height)
            # Shift from padded-plate coords into canvas coords, then scale to render size.
            matrix[:, 2] = matrix[:, :2] @ np.array(
                [layer["rect"][0], layer["rect"][1]], dtype=np.float32
            ) + matrix[:, 2]
            matrix = np.asarray(matrix * np.float32(scale), dtype=np.float32)
            warped = cv2.warpAffine(
                layer["plate"], matrix, (render_w, render_h),
                flags=cv2.INTER_LINEAR, borderMode=cv2.BORDER_REPLICATE,
            )
            base = warped.astype(np.float32)
        for layer in layers:
            in_frame = int(layer.get("inFrame", 0))
            out_frame = int(layer.get("outFrame", frames))
            if not (in_frame <= f < out_frame):
                continue
            matrix = canvas_affine(layer["traj"][f], width, height) * scale
            warped_fg = cv2.warpAffine(
                layer["rgba"], matrix, (render_w, render_h),
                flags=cv2.INTER_LINEAR, borderMode=cv2.BORDER_CONSTANT, borderValue=(0, 0, 0, 0),
            )
            rgb = warped_fg[:, :, :3].astype(np.float32)
            alpha = (warped_fg[:, :, 3:4].astype(np.float32) / 255.0)
            base = rgb * alpha + base * (1.0 - alpha)
        frame = np.clip(base, 0, 255).astype(np.uint8)
        frame = apply_color_grade(frame, per_frame_grades[f] if f < len(per_frame_grades) else None)
        if per_frame_ramps and f < len(per_frame_ramps):
            frame = apply_frame_ramp(frame, per_frame_ramps[f])
        if f in invert_frames:
            frame = 255 - frame
        out.append(frame)
    return out


def render_clips(
    decon: dict[str, Any],
    decon_path: Path,
    shots: list[dict[str, Any]],
    out_dir: Path,
    render_w: int,
    render_h: int,
    fps: float,
    warnings: list[tuple[str, str]],
    supplements: dict[str, dict[str, list[dict[str, Any]]]] | None = None,
) -> dict[str, Any]:
    source = resolve_path(decon.get("sourceVideo"), decon_path.parent, decon_path.parent.parent)
    if source is None:
        raise SystemExit(f"[bench] reference video not found: {decon.get('sourceVideo')}")
    width = int(decon.get("width") or 1280)
    height = int(decon.get("height") or 720)
    capture = cv2.VideoCapture(str(source))
    if not capture.isOpened():
        raise SystemExit(f"[bench] cannot decode reference video: {source}")

    decon_dir = decon_path.parent
    bases = (decon_dir, decon_dir.parent, TOOL_DIR.parent)
    ref_writer = ClipWriter(out_dir / "Reference_Bench.mp4", fps, (render_w, render_h))
    cand_writer = ClipWriter(out_dir / "Candidate_Bench.mp4", fps, (render_w, render_h))
    cmp_writer = ClipWriter(out_dir / "Compare_Bench.mp4", fps, (render_w * 2, render_h))
    per_shot: list[dict[str, Any]] = []
    # High-density frame-by-frame sheet: one reference|candidate pair every 2nd frame, labelled
    # with the global frame number and its shot so a visual regression can be located by eye.
    contact_step = 2
    contact_w = 320
    contact_h = max(36, int(round(contact_w * render_h / max(1, render_w))))
    contact_entries: list[tuple[str, np.ndarray, np.ndarray]] = []
    try:
        for shot in shots:
            shot_id = str(shot.get("shotId") or shot.get("name"))
            start = int(shot.get("startFrame") or 0)
            frames = int(shot.get("durationFrames") or (int(shot["endFrameExclusive"]) - start))
            ref_frames = decode_shot_frames(capture, start, frames, (render_w, render_h))
            if len(ref_frames) < frames:
                warnings.append(
                    ("missing_source_frames", f"{shot_id}: decoded {len(ref_frames)}/{frames} reference frames from {source}")
                )
            bg_pm = shot.get("bgParametricMotion") or shot.get("parametricMotion")
            fg_pm = shot.get("fgParametricMotion")
            bg_traj = clamp_motion_for_render(eval_motion(bg_pm, frames), width, height)
            fg_raw = eval_motion(fg_pm, frames) if fg_pm else None
            fg_traj = clamp_motion_for_render(fg_raw, width, height) if fg_raw is not None else None
            holds = {int(h) for h in (shot.get("holdsLocal") or []) if str(h).lstrip("-").isdigit()}
            freeze_hold_rows(bg_traj, holds)
            if fg_traj is not None:
                freeze_hold_rows(fg_traj, holds)

            supplement = _supplement_for_shot(supplements, shot)
            bg_specs = resolve_bg_layers(shot, bases, frames, bg_traj, holds, width, height, supplement)
            bg_layers: list[dict[str, Any]] = []
            for spec in bg_specs:
                plate = read_image(Path(spec["path"]), cv2.IMREAD_COLOR)
                if plate is None:
                    warnings.append(("missing_bg_plate", f"{shot_id}: unreadable plate {spec['path']}"))
                    continue
                if plate.shape[1] != width or plate.shape[0] != height:
                    plate = cv2.resize(plate, (width, height), interpolation=cv2.INTER_AREA)
                layer_traj = clamp_motion_for_render(spec["traj"], width, height)
                freeze_hold_rows(layer_traj, holds)
                layer_rect = plate_rect_for_motion(layer_traj, width, height)
                bg_layers.append(
                    {
                        "plate": pad_plate_edge(plate, layer_rect),
                        "rect": layer_rect,
                        "traj": layer_traj,
                        "inFrame": int(spec["inFrame"]),
                        "outFrame": int(spec["outFrame"]),
                    }
                )

            fg_layers: list[dict[str, Any]] = []
            for spec in (
                resolve_fg_layers(
                    shot,
                    bases,
                    frames,
                    fg_pm,
                    fg_traj,
                    holds,
                    bg_specs,
                    part_frames=ref_frames,
                    px_scale=width / float(render_w),
                    supplement=supplement,
                    width=width,
                    height=height,
                )
                if fg_pm
                else []
            ):
                fg = read_image(Path(spec["path"]), cv2.IMREAD_UNCHANGED)
                if fg is None:
                    warnings.append(("missing_fg_cutout", f"{shot_id}: unreadable cutout {spec['path']}"))
                    continue
                if fg.ndim == 2:
                    fg = cv2.cvtColor(fg, cv2.COLOR_GRAY2BGRA)
                elif fg.shape[2] == 3:
                    fg = cv2.cvtColor(fg, cv2.COLOR_BGR2BGRA)
                fg = _cutout_to_canvas(fg, spec.get("bounds"), width, height)
                layer_traj = clamp_motion_for_render(spec["traj"], width, height)
                freeze_hold_rows(layer_traj, holds)
                fg_layers.append(
                    {
                        "rgba": fg,
                        "traj": layer_traj,
                        "inFrame": int(spec["inFrame"]),
                        "outFrame": int(spec["outFrame"]),
                        **({"partIndex": spec["partIndex"]} if "partIndex" in spec else {}),
                    }
                )
            if not bg_layers:
                warnings.append(
                    (
                        "missing_bg_plate",
                        f"{shot_id}: no preparedAssets.bgClean / sourcePlate on disk (checked {decon_dir})",
                    )
                )
            # A detected opening occluder is replayed above everything else: it must cover the calm
            # plate until its measured exit, which is what makes the reveal read like the reference.
            wipe_layer = _wipe_exit_layer(shot, ref_frames, width, height, frames)
            if wipe_layer is not None:
                fg_layers.append(wipe_layer)
                log(
                    f"{shot_id} wipe exit: occluder leaves by local f{wipe_layer['outFrame']} "
                    f"(dx={_finite((shot.get('wipeExit') or {}).get('exitDx'), 0.0):.1f}, "
                    f"dy={_finite((shot.get('wipeExit') or {}).get('exitDy'), 0.0):.1f})"
                )
            rect = tuple(bg_layers[0]["rect"]) if bg_layers else (0, 0, width, height)
            padded = bg_layers[0]["plate"] if bg_layers else np.zeros((height, width, 3), dtype=np.uint8)
            invert_frames = {int(v) for v in (shot.get("invertStrobes") or [])}
            grades = _frame_color_grades(shot, bases, frames)
            # What the ramp will land on: each background sub-segment's own plate palette. The hue
            # direction and the sub-segment cut both depend on it, not on the shot-level finish.
            # `fgRedPct` measures only saturated, non-dark pixels so a mostly black/white plate
            # cannot dilute a small crimson subject into the "cold plate" branch.
            plate_info: list[dict[str, Any]] = []
            for layer in bg_layers:
                foreground = _foreground_red_share(layer["plate"])
                info: dict[str, Any] = {
                    "inFrame": int(layer["inFrame"]),
                    "outFrame": int(layer["outFrame"]),
                    "redPct": _color_signature(layer["plate"])["redPct"],
                    # Present (even as None) whenever the foreground was measured, so a neutral
                    # plate is "no evidence" rather than a cold vote.
                    "fgRedPct": foreground["redPct"] if foreground is not None else None,
                }
                if foreground is not None:
                    info["fgCrimsonHuePct"] = foreground["crimsonHuePct"]
                plate_info.append(info)
            ramps = _frame_ramps(shot, frames, plate_info)
            if ramps is not None:
                log(f"{shot_id} ramp: {len([r for r in ramps if r != ramps[0]])} ramped frames")
            cand_frames = compose_shot(
                frames, width, height, render_w, render_h, bg_layers,
                fg_layers, invert_frames, grades, ramps,
            )
            for index in range(min(len(ref_frames), len(cand_frames))):
                ref = ref_frames[index]
                cand = cand_frames[index]
                ref_writer.write(ref)
                cand_writer.write(cand)
                cmp_writer.write(np.hstack([ref, cand]))
                if index % contact_step == 0:
                    contact_entries.append(
                        (
                            f"{shot_id} f{start + index}",
                            cv2.resize(ref, (contact_w, contact_h), interpolation=cv2.INTER_AREA),
                            cv2.resize(cand, (contact_w, contact_h), interpolation=cv2.INTER_AREA),
                        )
                    )
            # Span the beats really rendered, not the (often static) shot-level track: S04/S08/S24
            # report 0.0 only when every segment curve is static too.
            bg_span = 0.0
            for layer in bg_layers:
                traj = layer["traj"]
                if traj:
                    bg_span = max(bg_span, max(r["scale"] for r in traj) - min(r["scale"] for r in traj))
            fg_span = 0.0
            for layer in fg_layers:
                traj = layer["traj"]
                if traj:
                    fg_span = max(fg_span, max(r["scale"] for r in traj) - min(r["scale"] for r in traj))
            per_shot.append(
                {
                    "shotId": shot_id,
                    "frames": min(len(ref_frames), len(cand_frames)),
                    "plateRect": list(rect),
                    "platePixels": [int(padded.shape[1]), int(padded.shape[0])],
                    "invertStrobes": sorted(invert_frames),
                    "motionEnergyCurve": ((shot.get("motionEnergyProfile") or {}).get("recommendedCurve")),
                    "bgScaleSpan": round(bg_span, 4),
                    "fgScaleSpan": round(fg_span, 4),
                    "bgLayers": len(bg_layers),
                    "fgLayers": len(fg_layers),
                    "colorGrade": grades[0] if grades else None,
                    "colorRamp": bool(shot.get("colorRamp")),
                    "exposureRamp": bool(shot.get("exposureRamp")),
                    "wipeExit": bool(wipe_layer is not None),
                    "fgParts": sum(1 for layer_ in fg_layers if "partIndex" in layer_),
                }
            )
            log(f"rendered {shot_id}: {per_shot[-1]['frames']} frames, plate {padded.shape[1]}x{padded.shape[0]}")
    finally:
        capture.release()
        ref_writer.close()
        cand_writer.close()
        cmp_writer.close()
    dense = write_dense_contact(contact_entries, out_dir / "bench_dense_contact.png", cols=3, cell_w=contact_w)
    if dense is not None:
        log(f"dense contact: {dense['path']} ({dense['entries']} pairs, {dense['size'][0]}x{dense['size'][1]})")
    return {
        "source": str(source),
        "clips": {
            "reference": str(out_dir / "Reference_Bench.mp4"),
            "candidate": str(out_dir / "Candidate_Bench.mp4"),
            "compare": str(out_dir / "Compare_Bench.mp4"),
            "denseContact": dense["path"] if dense else None,
        },
        "renderSize": [render_w, render_h],
        "totalFrames": ref_writer.frames,
        "perShot": per_shot,
        "denseContact": dense,
    }


# -------------------------------------------------------------------------- fidelity pass


def run_fidelity(
    out_dir: Path,
    reference_clip: Path,
    candidate_clip: Path,
    bench_decon: Path,
    python: str,
    warnings: list[tuple[str, str]],
) -> dict[str, Any]:
    if not SHOT_FIDELITY.is_file():
        return {"available": False, "error": f"missing {SHOT_FIDELITY}"}
    output = out_dir / "fidelity"
    cmd = [
        python,
        str(SHOT_FIDELITY),
        "--reference",
        str(reference_clip),
        "--candidate",
        f"candidate={candidate_clip}",
        "--output",
        str(output),
        "--plan",
        str(bench_decon),
        "--clean",
    ]
    try:
        proc = subprocess.run(cmd, capture_output=True, text=True, timeout=1800)
    except (OSError, subprocess.SubprocessError) as exc:
        warnings.append(("fidelity_failed", str(exc)))
        return {"available": False, "error": str(exc)}
    summary_path = output / "summary.json"
    if proc.returncode != 0 or not summary_path.is_file():
        detail = (proc.stderr or proc.stdout or "").strip()[-1600:]
        warnings.append(("fidelity_failed", f"shot-fidelity exit {proc.returncode}: {detail}"))
        return {"available": False, "error": detail, "returncode": proc.returncode}
    summary = read_json(summary_path)
    candidates = summary.get("candidates") or []
    primary = candidates[0] if candidates else {}
    return {
        "available": True,
        "outputDir": str(output),
        "summaryPath": str(summary_path),
        "reportPath": str(output / "review.md"),
        "visualGatePass": bool(primary.get("visual_gate_pass")),
        "meanSsim": primary.get("mean_ssim"),
        "minSsim": primary.get("min_ssim"),
        "meanEdgeDice": primary.get("mean_edge_dice"),
        "meanHistogramCorrelation": primary.get("mean_histogram_correlation"),
        "meanRedGeometryIou": primary.get("mean_red_geometry_iou"),
        "meanMotionVectorError": primary.get("mean_motion_vector_error"),
        "motionFrameCoverage": primary.get("motion_frame_coverage"),
        "flatWashedOutShots": primary.get("flat_washed_out_shots") or [],
        "missingCrimsonShots": primary.get("missing_crimson_shots") or [],
        "severeMismatchShots": primary.get("severe_mismatch_shots") or [],
        "holdViolationsCount": primary.get("hold_violations_count"),
        "jitterReversalCount": primary.get("jitter_reversal_count"),
        "motionBeatsBlocker": primary.get("motion_beats_blocker"),
        "automatedFlags": primary.get("automated_flags") or [],
        "perShot": [
            {
                "shotId": row.get("shotId"),
                "frames": f"{row.get('startFrame')}-{row.get('endFrameExclusive')}",
                "ssim": row.get("mean_ssim"),
                "edge": row.get("mean_edge_dice"),
                "hist": row.get("mean_histogram_correlation"),
                "redPct": row.get("cand_red_pct"),
                "refRedPct": row.get("ref_red_pct"),
                "flags": row.get("flags") or [],
            }
            for row in (primary.get("per_shot_fidelity") or [])
        ],
        "summary": summary,
    }


# ------------------------------------------------------------------------------------- main


def default_reference(decon: dict[str, Any], decon_path: Path) -> Path | None:
    return resolve_path(decon.get("sourceVideo"), decon_path.parent, decon_path.parent.parent)


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(
        description="Fast general multi-shot benchmark: plan -> separation report -> compare clip -> fidelity."
    )
    parser.add_argument("--decon", type=Path, required=True, help="decon/deconstruction.json produced by video_deconstruct.py")
    parser.add_argument("--reference", type=Path, default=None, help="Reference video (defaults to deconstruction.sourceVideo)")
    parser.add_argument("--shots", default="S04,S08,S19,S24", help="Comma-separated shot ids, e.g. S04,S08,S19,S24")
    parser.add_argument("--out", type=Path, required=True, help="Output directory (replaced)")
    parser.add_argument("--width", type=int, default=640, help="Per-side render width (default 640, height follows 16:9)")
    parser.add_argument("--fps", type=float, default=None, help="Override fps (defaults to deconstruction.fps)")
    parser.add_argument("--node", default=None, help="Path to node executable (defaults to PATH)")
    parser.add_argument("--python", default=sys.executable, help="Python used for shot-fidelity.py")
    parser.add_argument(
        "--supplement-dir",
        type=Path,
        default=None,
        help="Directory of Seedream-supplemented layers (<stem>_layers/<stem>_layers.json or <stem>.png)",
    )
    parser.add_argument(
        "--extra-assets-dir",
        action="append",
        type=Path,
        default=[],
        help="Extra directory of shot-tagged layer PNGs, scanned without the direct-name filter (repeatable)",
    )
    parser.add_argument(
        "--emit-seedream-manifest",
        type=Path,
        default=None,
        help="Write a seedream_client.py batch manifest (Wave 1 redraw + Wave 2 layers) for low-match sub-beats",
    )
    parser.add_argument("--no-fidelity", action="store_true", help="Render only; skip shot-fidelity.py")
    parser.add_argument("--allow-gate-fail", action="store_true", help="Exit 0 even when visual_gate_pass is false")
    parser.add_argument(
        "--resolve-motion",
        choices=("auto", "always", "reuse"),
        default="auto",
        help="auto: re-solve only shots whose recorded parametric motion is out of envelope (default)",
    )
    args = parser.parse_args(argv)

    decon_path = args.decon.resolve()
    if not decon_path.is_file():
        raise SystemExit(f"[bench] deconstruction not found: {decon_path}")
    decon = read_json(decon_path)
    wanted = parse_shot_list(args.shots)
    if not wanted:
        raise SystemExit("[bench] --shots is empty")
    shots = select_shots(decon, wanted)

    out_dir = args.out.resolve()
    if out_dir.exists():
        if out_dir == Path(out_dir.anchor):
            raise SystemExit("[bench] refusing to clean a filesystem root")
        shutil.rmtree(out_dir)
    out_dir.mkdir(parents=True, exist_ok=True)

    width = int(decon.get("width") or 1280)
    height = int(decon.get("height") or 720)
    fps = float(args.fps or decon.get("fps") or 30.0)
    render_w = max(160, min(width, int(args.width)))
    render_h = int(round(render_w * height / max(1, width)))
    render_h -= render_h % 2
    render_w -= render_w % 2

    warnings: list[tuple[str, str]] = []
    reference = args.reference.resolve() if args.reference else default_reference(decon, decon_path)
    if reference is None:
        raise SystemExit("[bench] no --reference and deconstruction.sourceVideo is not on disk")
    decon["sourceVideo"] = str(reference)

    extra_asset_dirs = [p.resolve() for p in args.extra_assets_dir]
    supplements = load_supplement_assets(
        args.supplement_dir.resolve() if args.supplement_dir else None,
        decon,
        shots,
        extra_dirs=extra_asset_dirs,
    )
    if supplements is not None:
        sources = ([args.supplement_dir.resolve()] if args.supplement_dir else []) + extra_asset_dirs
        loaded_layers = sum(len(rows["bg"]) + len(rows["fg"]) for rows in supplements.values())
        if sources:
            log(
                f"supplements: {loaded_layers} layer(s) from {', '.join(str(p) for p in sources)}"
                if loaded_layers
                else f"supplements: none found under {', '.join(str(p) for p in sources)}"
            )

    seedream_manifest: dict[str, Any] | None = None
    if args.emit_seedream_manifest:
        manifest_path = args.emit_seedream_manifest.resolve()
        seedream_manifest = emit_seedream_supplement_manifest(
            shots,
            decon,
            decon_path,
            manifest_path,
            supplement_dir=args.supplement_dir,
            supplements=supplements,
        )
        log(
            f"seedream manifest: {manifest_path} "
            f"({len(seedream_manifest['items'])} entries -> {seedream_manifest['outDir']})"
        )

    motion_sources = maybe_resolve_motion(
        decon, decon_path, shots, reference, args.resolve_motion, (render_w, render_h), warnings
    )
    if any(source == "resolved" for source in motion_sources.values()):
        log(
            "motion re-solved: "
            + ", ".join(f"{shot}={source}" for shot, source in motion_sources.items())
        )

    plan, extras = build_plan(
        decon, shots, decon_path, out_dir, width, height, fps, warnings, supplements=supplements
    )
    plan_path = out_dir / "plan.json"
    write_json(plan_path, plan)
    bench_decon_path = out_dir / "bench_deconstruction.json"
    write_json(bench_decon_path, extras["deconstruction"])
    log(f"plan: {plan_path} ({len(plan['shots'])} shots, {plan['frames']} frames, {width}x{height})")

    node = args.node or shutil.which("node")
    analysis_decon = refresh_separation_diagnostics(decon, shots, decon_path, out_dir)
    analysis = run_analyze_plan(plan_path, analysis_decon, node)
    codes = analysis.get("codes") or {}
    log(
        "separation: "
        + (
            f"{analysis.get('warningCount', 0)} warning(s) across {len(codes)} code(s)"
            if analysis.get("available")
            else f"analyze-plan unavailable ({analysis.get('error', 'unknown')})"
        )
    )
    for code, lines in codes.items():
        severity = "BLOCK" if analysis.get("blockers") and code in analysis["blockers"] else "notice"
        log(f"  [{severity}] {code} ({len(lines)})")
        for line in lines:
            print(f"[bench]      {line}", flush=True)

    render = render_clips(
        decon, decon_path, shots, out_dir, render_w, render_h, fps, warnings, supplements=supplements
    )
    log(f"clips: {render['clips']['compare']} ({render['totalFrames']} frames)")
    if render.get("clips", {}).get("denseContact"):
        log(f"dense contact sheet: {render['clips']['denseContact']}")

    fidelity: dict[str, Any]
    if args.no_fidelity:
        fidelity = {"available": False, "skipped": True}
    else:
        fidelity = run_fidelity(
            out_dir,
            Path(render["clips"]["reference"]),
            Path(render["clips"]["candidate"]),
            bench_decon_path,
            args.python,
            warnings,
        )

    bench_codes: dict[str, list[str]] = {}
    for code, message in warnings:
        bench_codes.setdefault(code, []).append(message)
    separation_blockers = list(analysis.get("blockers") or []) if analysis.get("available") else []
    bench_blockers = [code for code in bench_codes if code in BLOCKING_BENCH_CODES]
    blockers = sorted(set(separation_blockers) | set(bench_blockers))

    report = {
        "decon": str(decon_path),
        "reference": str(reference),
        "outDir": str(out_dir),
        "shots": [str(s.get("shotId") or s.get("name")) for s in shots],
        "renderSize": [render_w, render_h],
        "fps": fps,
        "plan": str(plan_path),
        "benchDeconstruction": str(bench_decon_path),
        "clips": render["clips"],
        "denseContact": render.get("denseContact"),
        "render": render,
        "seedreamManifest": str(args.emit_seedream_manifest.resolve()) if args.emit_seedream_manifest else None,
        "seedreamManifestItems": len(seedream_manifest["items"]) if seedream_manifest else 0,
        "separation": {
            "available": analysis.get("available"),
            "error": analysis.get("error"),
            "decon": str(analysis_decon),
            "warningCount": analysis.get("warningCount", 0),
            "codes": codes,
            "blockers": separation_blockers,
            "perShot": analysis.get("perShot") or [],
        },
        "benchWarnings": bench_codes,
        "blockers": blockers,
        "fidelity": fidelity,
        "pass": not blockers and (args.allow_gate_fail or bool(fidelity.get("visualGatePass")) or not fidelity.get("available")),
    }
    write_json(out_dir / "bench_report.json", report)

    if fidelity.get("available"):
        log(
            "fidelity: visual_gate_pass={gate} mean_ssim={ssim} edge={edge} hist={hist} "
            "red_iou={red} mve={mve} coverage={cov}".format(
                gate=fidelity.get("visualGatePass"),
                ssim=fidelity.get("meanSsim"),
                edge=fidelity.get("meanEdgeDice"),
                hist=fidelity.get("meanHistogramCorrelation"),
                red=fidelity.get("meanRedGeometryIou"),
                mve=fidelity.get("meanMotionVectorError"),
                cov=fidelity.get("motionFrameCoverage"),
            )
        )
        for row in fidelity.get("perShot") or []:
            flags = ", ".join(row.get("flags") or []) or "ok"
            log(
                f"  {row['shotId']} f{row['frames']}: ssim={row.get('ssim')} edge={row.get('edge')} "
                f"hist={row.get('hist')} flags={flags}"
            )
        for flag in fidelity.get("automatedFlags") or []:
            log(f"  flag: {flag}")
    elif not args.no_fidelity:
        log(f"fidelity unavailable: {fidelity.get('error')}")

    if blockers:
        log("BLOCKED: " + ", ".join(blockers))
        return 1
    if not args.allow_gate_fail and fidelity.get("available") and not fidelity.get("visualGatePass"):
        log("gate FAIL (rerun with --allow-gate-fail to keep exit 0)")
        return 1
    log(f"pass: report {out_dir / 'bench_report.json'}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
