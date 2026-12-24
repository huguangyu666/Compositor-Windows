"""Image-conditioned keyframe redraw helper for OpenAI-compatible /v1/images/edits gateways.

Defaults to `gpt-image-2.6-sunburst` (with optional fallback models) and applies 3:2 aspect-preserving
vertical edge padding before upload so 1536x1024 edits crop back cleanly to 16:9 without head/limb cutoff.
"""

from __future__ import annotations

import argparse
import base64
import json
import os
import subprocess
import tempfile
import time
from pathlib import Path
from typing import Sequence

import cv2
import numpy as np

DEFAULT_BASE_URL = "https://ai.rtoc.cc/v1/images/edits"
DEFAULT_MODELS = ("gpt-image-2.6-sunburst", "gpt-image-2.6-flare", "gpt-image-2")


def compute_3to2_crop_box(
    src_w: int,
    src_h: int,
    pad_top: int,
    pad_bot: int,
    out_w: int,
    out_h: int,
) -> tuple[int, int]:
    """Compute (y0, crop_h) to recover the exact original aspect band from a 3:2 edited image."""
    target_h = int(round(out_w * (src_h / max(1, src_w))))
    if out_h <= target_h:
        return 0, out_h
    extra = out_h - target_h
    total_pad = max(0, pad_top) + max(0, pad_bot)
    if total_pad > 0:
        y0 = int(round(extra * (pad_top / float(total_pad))))
    else:
        y0 = extra // 2
    y0 = max(0, min(extra, y0))
    return y0, target_h


def redraw_image_edit(
    img_bgr: np.ndarray,
    prompt: str,
    api_key: str | None = None,
    endpoint: str | None = None,
    models: Sequence[str] = DEFAULT_MODELS,
    pad_top: int = 96,
    pad_bot: int = 37,
    target_size: tuple[int, int] = (1280, 720),
    timeout_s: int = 110,
) -> tuple[np.ndarray, dict]:
    """Send an image-conditioned edit request and return (redrawn_bgr, metadata)."""
    key = (api_key or os.environ.get("RTOC_API_KEY", "")).strip()
    if not key:
        raise RuntimeError("Missing API key: set RTOC_API_KEY or pass api_key")
    url = (endpoint or os.environ.get("RTOC_EDITS_URL", DEFAULT_BASE_URL)).strip()

    sh, sw = img_bgr.shape[:2]
    if pad_top > 0 or pad_bot > 0:
        padded = cv2.copyMakeBorder(img_bgr, pad_top, pad_bot, 0, 0, cv2.BORDER_REPLICATE)
    else:
        padded = img_bgr

    with tempfile.NamedTemporaryFile(delete=False, suffix=".jpg") as tf_in:
        in_path = Path(tf_in.name)
    with tempfile.NamedTemporaryFile(delete=False, suffix=".json") as tf_out:
        resp_path = Path(tf_out.name)

    try:
        cv2.imwrite(str(in_path), padded, [int(cv2.IMWRITE_JPEG_QUALITY), 92])
        last_err = "no attempts"
        for mdl in models:
            t0 = time.perf_counter()
            cmd = [
                "curl.exe", "-sS", "-w", "%{http_code}",
                "-o", str(resp_path),
                "-X", "POST", url,
                "-H", f"Authorization: Bearer {key}",
                "-F", f"model={mdl}",
                "-F", f"prompt={prompt}",
                "-F", "size=1536x1024",
                "-F", "response_format=b64_json",
                "-F", f"image=@{in_path};type=image/jpeg",
            ]
            try:
                res = subprocess.run(cmd, capture_output=True, text=True, timeout=timeout_s)
            except subprocess.TimeoutExpired:
                last_err = f"{mdl} timed out after {timeout_s}s"
                continue
            code = res.stdout.strip()
            raw = resp_path.read_text(encoding="utf-8", errors="replace")
            if res.returncode == 0 and code == "200":
                payload = json.loads(raw)
                item = payload["data"][0]
                b64 = item.get("b64_json")
                if b64:
                    arr = np.frombuffer(base64.b64decode(b64), dtype=np.uint8)
                    dec = cv2.imdecode(arr, cv2.IMREAD_COLOR)
                    if dec is not None:
                        dh, dw = dec.shape[:2]
                        y0, crop_h = compute_3to2_crop_box(sw, sh, pad_top, pad_bot, dw, dh)
                        cropped = dec[y0:y0 + crop_h, :]
                        out_bgr = cv2.resize(cropped, target_size, interpolation=cv2.INTER_AREA)
                        return out_bgr, {
                            "model": mdl,
                            "elapsedSec": round(time.perf_counter() - t0, 2),
                            "rawShape": [dh, dw],
                            "cropY0": y0,
                        }
            last_err = f"{mdl} http={code} tail={raw[:200]}"
            time.sleep(1.5)
        raise RuntimeError(f"All image edit models failed: {last_err}")
    finally:
        in_path.unlink(missing_ok=True)
        resp_path.unlink(missing_ok=True)


def _cli() -> None:
    parser = argparse.ArgumentParser(description="Redraw a reference frame via OpenAI-compatible /v1/images/edits.")
    parser.add_argument("--input", required=True, help="Input reference image path")
    parser.add_argument("--output", required=True, help="Output redrawn PNG path")
    parser.add_argument("--prompt", required=True, help="Redraw prompt")
    parser.add_argument("--model", default="gpt-image-2.6-sunburst", help="Primary model ID")
    parser.add_argument("--pad-top", type=int, default=96, help="Top replicate padding pixels before 3:2 upload")
    parser.add_argument("--pad-bot", type=int, default=37, help="Bottom replicate padding pixels before 3:2 upload")
    args = parser.parse_args()

    im = cv2.imread(args.input, cv2.IMREAD_COLOR)
    assert im is not None, f"Cannot read image: {args.input}"
    models = tuple(dict.fromkeys([args.model, *DEFAULT_MODELS]))
    out_bgr, meta = redraw_image_edit(
        im,
        prompt=args.prompt,
        models=models,
        pad_top=args.pad_top,
        pad_bot=args.pad_bot,
    )
    out_p = Path(args.output)
    out_p.parent.mkdir(parents=True, exist_ok=True)
    cv2.imwrite(str(out_p), out_bgr)
    print(json.dumps({"ok": True, "output": str(out_p), **meta}))


if __name__ == "__main__":
    _cli()
