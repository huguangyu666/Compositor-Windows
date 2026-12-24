#!/usr/bin/env python3
"""Post-processing and coordinate alignment utilities for Seedream outputs.

Normalizes `seedream/5-5-layer-decomposition` bounding boxes into target canvas
coordinates matching Compositor's `editor_layer_import` placement contract,
downscales generated stills cleanly to document dimensions, and builds
checkerboard contact sheets for rapid batch inspection.
"""

from __future__ import annotations

import hashlib
import json
import math
import os
import re
import sys
from collections.abc import Iterator
from contextlib import contextmanager
from pathlib import Path
from typing import Any

import cv2
import numpy as np

TOOLS_DIR = Path(__file__).resolve().parent
if str(TOOLS_DIR) not in sys.path:
    sys.path.insert(0, str(TOOLS_DIR))

import comic_finish as cf
import motion_retarget as mr

# Local vision stack already validated by the puppet studio on this machine.
# Everything is lazy: importing this module never imports torch/transformers.
# Weights stay in the studio checkout: BiRefNet-dynamic (MIT), ViTMatte (MIT
# code / Apache-2.0 weights), SAM 2.1 (Apache-2.0), Big-LaMa (Apache-2.0);
# PyMatting foreground estimation (MIT) is used from the installed package.
STUDIO_MODELS_DIR = TOOLS_DIR.parent / "prototypes" / "puppet" / "studio" / "models"
ML_ENV_VAR = "SEEDREAM_ASSETS_ML"
ML_ENABLED = True
# Preview-sized images (unit fixtures, thumbnails) are far cheaper and more
# predictable through the OpenCV path; production plates are 1280px long side.
ML_MIN_LONG_SIDE = 384
BIREFNET_REVISION = "280306042f57b7a33854319da62fd86aaa89ec4c"
BIREFNET_CODE = {
    "birefnet.py": "2a45b4e0ece72d7c4212bca1a988e7d7e52bfe9f98ec59c58b8809c8a8b7a831",
    "BiRefNet_config.py": "e7b8c2a74f6cea6a59553d517f71d47f2c1d90e670a13416af17c25fe2f3dc52",
    "config.json": "557f461de22ede5b0a2ff60967e579180194ded47587f6e30a3a09ad08ae248b",
}


def _parse_wh(size_text: str | None, fallback: tuple[int, int]) -> tuple[int, int]:
    if isinstance(size_text, str) and "x" in size_text.lower():
        parts = size_text.lower().split("x", 1)
        try:
            w, h = int(parts[0].strip()), int(parts[1].strip())
            if w > 0 and h > 0:
                return w, h
        except ValueError:
            pass
    return fallback


def align_decomposed_layers(
    layers_data: list[dict[str, Any]],
    layer_files: list[str | Path],
    out_dir: Path,
    stem: str,
    target_size: tuple[int, int] = (1280, 720),
    ref_path: Path | None = None,
) -> dict[str, Any]:
    """Place decomposed layer images into exact target-canvas RGBA layers and metadata."""
    out_dir.mkdir(parents=True, exist_ok=True)
    dst_w, dst_h = int(target_size[0]), int(target_size[1])

    # Determine source reference size from layer 0 (background) or reference file
    fallback_size = (dst_w, dst_h)
    if ref_path is not None and ref_path.is_file():
        ref_im = cf.read_rgba(ref_path)
        fallback_size = (ref_im.shape[1], ref_im.shape[0])
    elif layer_files and Path(layer_files[0]).is_file():
        im0 = cf.read_rgba(Path(layer_files[0]))
        fallback_size = (im0.shape[1], im0.shape[0])

    base_meta = layers_data[0] if layers_data else {}
    src_w, src_h = _parse_wh(base_meta.get("size"), fallback_size)
    sx = dst_w / float(max(1, src_w))
    sy = dst_h / float(max(1, src_h))

    aligned_entries: list[dict[str, Any]] = []
    composite = np.zeros((dst_h, dst_w, 4), dtype=np.float32)

    paired = sorted(
        zip(range(len(layer_files)), layers_data or [{} for _ in layer_files], layer_files),
        key=lambda item: int(item[1].get("z_index", item[0])),
    )

    for idx, meta, fpath in paired:
        raw_path = Path(fpath)
        if not raw_path.is_file():
            continue
        rgba = cf.read_rgba(raw_path)

        bbox_info = meta.get("bounding_box") or {}
        abs_box = bbox_info.get("absolute")
        norm_box = bbox_info.get("normalized")
        if isinstance(abs_box, list) and len(abs_box) == 4:
            x0, y0, x1, y1 = [float(v) for v in abs_box]
        elif isinstance(norm_box, list) and len(norm_box) == 4:
            x0 = float(norm_box[0]) / 1000.0 * src_w
            y0 = float(norm_box[1]) / 1000.0 * src_h
            x1 = float(norm_box[2]) / 1000.0 * src_w
            y1 = float(norm_box[3]) / 1000.0 * src_h
        else:
            x0, y0, x1, y1 = 0.0, 0.0, float(src_w), float(src_h)

        px0 = int(round(x0 * sx))
        py0 = int(round(y0 * sy))
        px1 = int(round(x1 * sx))
        py1 = int(round(y1 * sy))
        pw = max(1, px1 - px0)
        ph = max(1, py1 - py0)

        # Resize the full layer rectangle (preserving outer margins for sub-pixel registration)
        resized = cv2.resize(rgba, (pw, ph), interpolation=cv2.INTER_AREA)
        canvas = np.zeros((dst_h, dst_w, 4), dtype=np.uint8)

        # Clip placed rectangle safely against target canvas bounds
        cx0 = max(0, px0)
        cy0 = max(0, py0)
        cx1 = min(dst_w, px0 + pw)
        cy1 = min(dst_h, py0 + ph)
        if cx1 > cx0 and cy1 > cy0:
            rx0 = cx0 - px0
            ry0 = cy0 - py0
            rx1 = rx0 + (cx1 - cx0)
            ry1 = ry0 + (cy1 - cy0)
            canvas[cy0:cy1, cx0:cx1] = resized[ry0:ry1, rx0:rx1]

            fg_a = canvas[cy0:cy1, cx0:cx1, 3:4].astype(np.float32) / 255.0
            fg_rgb = canvas[cy0:cy1, cx0:cx1, :3].astype(np.float32)
            bg_rgb = composite[cy0:cy1, cx0:cx1, :3]
            composite[cy0:cy1, cx0:cx1, :3] = bg_rgb * (1.0 - fg_a) + fg_rgb * fg_a
            composite[cy0:cy1, cx0:cx1, 3:4] = np.clip(
                composite[cy0:cy1, cx0:cx1, 3:4] * (1.0 - fg_a) + 255.0 * fg_a, 0.0, 255.0
            )

        z_index = int(meta.get("z_index", idx))
        bg_inpainted_pixels = 0
        if z_index == 0 and int((canvas[:, :, 3] < 252).sum()) > 0:
            hole_mask = (canvas[:, :, 3] < 252).astype(np.uint8) * 255
            bg_inpainted_pixels = int((hole_mask > 0).sum())
            if bg_inpainted_pixels > 0 and bg_inpainted_pixels < dst_w * dst_h:
                repaired_rgb = cv2.inpaint(canvas[:, :, :3], hole_mask, 5, cv2.INPAINT_TELEA)
                canvas[:, :, :3] = repaired_rgb
            canvas[:, :, 3] = 255

        canvas_file = out_dir / f"{stem}_L{z_index:02d}_canvas.png"
        cf.write_rgba(canvas_file, canvas)

        ys_nz, xs_nz = np.nonzero(canvas[:, :, 3] > 8)
        if xs_nz.size > 0:
            tx0, tx1 = int(xs_nz.min()), int(xs_nz.max()) + 1
            ty0, ty1 = int(ys_nz.min()), int(ys_nz.max()) + 1
        else:
            tx0, ty0, tx1, ty1 = 0, 0, dst_w, dst_h
        tw, th = max(1, tx1 - tx0), max(1, ty1 - ty0)
        trim_file = out_dir / f"{stem}_L{z_index:02d}_trim.png"
        cf.write_rgba(trim_file, canvas[ty0:ty1, tx0:tx1])

        entry_obj: dict[str, Any] = {
            "zIndex": z_index,
            "name": str(meta.get("name") or f"layer_{z_index:02d}"),
            "description": str(meta.get("description") or ""),
            "rawFile": str(raw_path),
            "canvasFile": str(canvas_file),
            "trimFile": str(trim_file),
            "tightBounds": {
                "x": tx0,
                "y": ty0,
                "width": tw,
                "height": th,
                "cx": round(tx0 + tw * 0.5, 2),
                "cy": round(ty0 + th * 0.5, 2),
                "trim": False,
            },
            "placement": {
                "x": round(x0 * sx, 2),
                "y": round(y0 * sy, 2),
                "width": round((x1 - x0) * sx, 2),
                "height": round((y1 - y0) * sy, 2),
                "trim": True,
            },
        }
        if bg_inpainted_pixels > 0:
            entry_obj["bgInpaintedPixels"] = bg_inpainted_pixels
        aligned_entries.append(entry_obj)

    composite_u8 = np.clip(composite, 0, 255).astype(np.uint8)
    composite_path = out_dir / f"{stem}_composite_check.png"
    cf.write_rgba(composite_path, composite_u8)

    composite_mae: float | None = None
    if ref_path is not None and ref_path.is_file():
        ref_rgba = cf.read_rgba(ref_path)
        ref_resized = cv2.resize(ref_rgba[:, :, :3], (dst_w, dst_h), interpolation=cv2.INTER_AREA)
        composite_mae = round(
            float(np.mean(np.abs(composite_u8[:, :, :3].astype(np.float32) - ref_resized.astype(np.float32)))),
            3,
        )

    summary = {
        "stem": stem,
        "sourceSize": [src_w, src_h],
        "canvasWidth": dst_w,
        "canvasHeight": dst_h,
        "compositeFile": str(composite_path),
        "compositeMae": composite_mae,
        "layers": aligned_entries,
    }
    meta_path = out_dir / f"{stem}_layers.json"
    meta_path.write_text(json.dumps(summary, indent=2, ensure_ascii=False), encoding="utf-8")
    return summary


def normalize_generated_plate(
    src_path: Path,
    target_size: tuple[int, int] | None = None,
    finish: str | None = None,
) -> Path:
    """Resize high-res Seedream plates to document dimensions and apply optional non-destructive finish."""
    rgba = cf.read_rgba(src_path)
    changed = False
    if target_size is not None:
        tw, th = int(target_size[0]), int(target_size[1])
        if rgba.shape[1] != tw or rgba.shape[0] != th:
            raw_copy = src_path.with_name(f"{src_path.stem}_raw{src_path.suffix}")
            if not raw_copy.exists():
                raw_copy.write_bytes(src_path.read_bytes())
            rgba = cv2.resize(rgba, (tw, th), interpolation=cv2.INTER_AREA)
            changed = True

    if finish in ("cel-noir", "cel-noir-dots"):
        rgba = cf.cel_noir_finish(rgba, halftone_mid=(finish == "cel-noir-dots"))
        changed = True
    elif finish == "halftone":
        rgba = cf.halftone_comic(rgba, dot_spacing=6, angle_deg=35.0)
        changed = True

    if changed:
        cf.write_rgba(src_path, rgba)
    return src_path


def clean_reference_image(
    ref_path: Path,
    out_path: Path,
    sub_y: int | None = None,
    wm_corner: str | None = "top-left",
    wm_size: tuple[int, int] = mr.DEFAULT_WATERMARK_BOX,
) -> Path:
    """Inpaint subtitle and corner watermark bands off a single standalone reference image."""
    rgba = cf.read_rgba(ref_path)
    rgb = rgba[:, :, :3]
    h = rgb.shape[0]
    cut_y = int(sub_y) if sub_y is not None else int(round(h * mr.DEFAULT_SUBTITLE_RATIO))
    wm = (wm_corner, wm_size) if wm_corner else None
    cleaned = mr.clean_ui_frame([rgb], 0, cut_y, watermark=wm)
    out = np.dstack([cleaned, rgba[:, :, 3]])
    cf.write_rgba(out_path, out)
    return out_path


def build_batch_preview_grid(dst_path: Path, image_paths: list[Path], cols: int = 4) -> Path | None:
    """Create a checkerboard-backed contact grid for generated assets."""
    valid = [p for p in image_paths if p.is_file() and p.suffix.lower() in (".png", ".jpg", ".jpeg", ".webp")]
    if not valid:
        return None
    tw, th = 384, 216
    yy, xx = np.mgrid[0:th, 0:tw]
    chk = ((xx // 16) + (yy // 16)) % 2
    cb = np.zeros((th, tw, 3), dtype=np.float32)
    cb[chk == 0] = [56, 56, 62]
    cb[chk == 1] = [84, 84, 92]

    tiles = []
    for p in valid:
        im = cf.read_rgba(p)
        resized = cv2.resize(im, (tw, th), interpolation=cv2.INTER_AREA)
        a = resized[:, :, 3:4].astype(np.float32) / 255.0
        comp = np.clip(resized[:, :, :3].astype(np.float32) * a + cb * (1.0 - a), 0, 255).astype(np.uint8)
        cv2.putText(comp, p.stem[:30], (8, 22), cv2.FONT_HERSHEY_SIMPLEX, 0.52, (255, 255, 0), 2, cv2.LINE_AA)
        tiles.append(cv2.cvtColor(comp, cv2.COLOR_RGB2BGR))

    c_count = max(1, min(cols, len(tiles)))
    r_count = (len(tiles) + c_count - 1) // c_count
    canvas = np.zeros((r_count * th, c_count * tw, 3), dtype=np.uint8)
    for idx, tile in enumerate(tiles):
        r, c = divmod(idx, c_count)
        canvas[r * th : (r + 1) * th, c * tw : (c + 1) * tw] = tile
    dst_path.parent.mkdir(parents=True, exist_ok=True)
    ok, enc = cv2.imencode(".jpg", canvas, [int(cv2.IMWRITE_JPEG_QUALITY), 90])
    if ok:
        enc.tofile(str(dst_path))
        return dst_path
    return None


def measure_tone_profile(src_or_rgb: Path | np.ndarray, sub_ratio: float = mr.DEFAULT_SUBTITLE_RATIO) -> dict[str, float]:
    """Measure luminance percentiles and dark/bright ratios outside the subtitle band."""
    if isinstance(src_or_rgb, Path):
        rgb = cf.read_rgba(src_or_rgb)[:, :, :3]
    else:
        arr = np.asarray(src_or_rgb)
        rgb = arr[:, :, :3]
    h = rgb.shape[0]
    sub_y = max(1, int(round(h * sub_ratio)))
    roi = rgb[:sub_y].astype(np.float32)
    lum = 0.299 * roi[:, :, 0] + 0.587 * roi[:, :, 1] + 0.114 * roi[:, :, 2]
    top_lum = lum[: max(1, lum.shape[0] // 2)]
    return {
        "lum_p10": round(float(np.percentile(lum, 10)), 2),
        "lum_p50": round(float(np.percentile(lum, 50)), 2),
        "lum_p90": round(float(np.percentile(lum, 90)), 2),
        "white_over_215_pct": round(float((lum >= 215.0).mean() * 100.0), 2),
        "black_under_35_pct": round(float((lum <= 35.0).mean() * 100.0), 2),
        "top_half_dark_pct": round(float((top_lum <= 35.0).mean() * 100.0), 2),
    }


def compute_levels_gamma(
    ref_p50: float,
    plate_p50: float,
    clamp: tuple[float, float] = (0.35, 2.8),
) -> float:
    """Compute Compositor Levels gamma so out = in ** (1 / gamma) maps plate_p50 -> ref_p50.

    Matches `LevelRange.Apply` in Compositor.Core (`gamma < 1.0` darkens; `gamma > 1.0` brightens).
    """
    t = float(ref_p50)
    m = float(plate_p50)
    if abs(t - m) < 4.0 or t <= 1.0 or m <= 1.0 or t >= 254.0 or m >= 254.0:
        return 1.0
    exponent = math.log(t / 255.0) / math.log(m / 255.0)
    if exponent <= 1e-4:
        return 1.0
    gamma = 1.0 / exponent
    lo, hi = float(clamp[0]), float(clamp[1])
    return round(max(lo, min(hi, gamma)), 4)


def levels_adjustment_settings(gamma: float) -> dict[str, Any]:
    """Build Compositor MCP `editor_adjustment` Levels settings applying gamma on RGB only."""
    identity = {"black": 0.0, "gamma": 1.0, "white": 255.0, "outputBlack": 0.0, "outputWhite": 255.0}
    rgb = dict(identity, gamma=round(float(gamma), 4))
    return {"levels": {"channel": "RGB", "ranges": [rgb, dict(identity), dict(identity), dict(identity)]}}


def compare_plate_tone(
    plate_path: Path,
    tone_guardrail: dict[str, Any],
    ref_path: Path | None = None,
) -> dict[str, Any]:
    """Audit generated plate tone and top-half darkness against reference guardrails."""
    plate_prof = measure_tone_profile(plate_path)
    ref_p50 = float(tone_guardrail.get("lum_p50", plate_prof["lum_p50"]))
    ref_p90 = float(tone_guardrail.get("lum_p90", plate_prof["lum_p90"]))
    delta_p50 = round(plate_prof["lum_p50"] - ref_p50, 2)
    delta_p90 = round(plate_prof["lum_p90"] - ref_p90, 2)

    flags: list[str] = []
    if ref_p50 <= 32.0 and plate_prof["lum_p50"] >= ref_p50 + 28.0:
        flags.append("dark_scene_overlit")
    if ref_p50 >= 165.0 and plate_prof["lum_p50"] <= ref_p50 - 35.0:
        flags.append("high_key_too_dark")
    if abs(delta_p50) >= 35.0 and "dark_scene_overlit" not in flags and "high_key_too_dark" not in flags:
        flags.append("tone_drift")
    ref_black_pct = float(tone_guardrail.get("black_under_35_pct", 0.0))
    if ref_p90 >= 180.0 and ref_black_pct >= 25.0:
        plate_contrast = float(plate_prof["lum_p90"] - plate_prof["lum_p10"])
        if plate_prof["black_under_35_pct"] < 10.0 or plate_prof["white_over_215_pct"] < 5.0 or plate_contrast < 85.0:
            flags.append("muddy_grey_comic")

    ref_top_dark: float | None = None
    if ref_path is not None and ref_path.is_file():
        ref_prof = measure_tone_profile(ref_path)
        ref_top_dark = ref_prof["top_half_dark_pct"]
        if ref_top_dark >= 80.0 and plate_prof["top_half_dark_pct"] < 50.0:
            flags.append("top_sky_hallucination")

    suggested_gamma = compute_levels_gamma(ref_p50, plate_prof["lum_p50"])
    return {
        "plateProfile": plate_prof,
        "refGuardrail": {
            "lum_p50": ref_p50,
            "lum_p90": ref_p90,
            "black_under_35_pct": tone_guardrail.get("black_under_35_pct"),
            "top_half_dark_pct": ref_top_dark,
        },
        "deltaP50": delta_p50,
        "deltaP90": delta_p90,
        "suggestedLevelsGamma": suggested_gamma,
        "flags": flags,
    }


def match_plate_tone(
    src_path: Path,
    dst_path: Path,
    tone_guardrail: dict[str, Any],
) -> dict[str, Any]:
    """Adjust plate midtone luminance toward `tone_guardrail['lum_p50']` while preserving chroma rims."""
    rgba = cf.read_rgba(src_path).astype(np.float32)
    rgb = rgba[:, :, :3]
    before = measure_tone_profile(rgba[:, :, :3].astype(np.uint8))
    ref_p50 = float(tone_guardrail.get("lum_p50", before["lum_p50"]))
    ref_p90 = float(tone_guardrail.get("lum_p90", before["lum_p90"]))

    gamma = compute_levels_gamma(ref_p50, max(2.0, before["lum_p50"]), clamp=(0.15, 3.0))
    exponent = 1.0 / gamma if gamma > 1e-4 else 1.0

    lum = np.maximum(1.0, 0.299 * rgb[:, :, 0] + 0.587 * rgb[:, :, 1] + 0.114 * rgb[:, :, 2])
    lum_target = 255.0 * np.power(np.clip(lum / 255.0, 0.0, 1.0), exponent)

    # Protect saturated peak-channel rim highlights (crimson/cyan) even when Rec.601 luma is modest,
    # while letting desaturated flat background areas pull all the way down to target lum_p50.
    mx = np.max(rgb, axis=2)
    mn = np.min(rgb, axis=2)
    sat = (mx - mn) / np.maximum(mx, 1e-3)
    peak_gate = np.maximum(
        np.clip((lum - max(20.0, ref_p90)) / 80.0, 0.0, 1.0),
        np.clip((mx - 120.0) / 100.0, 0.0, 1.0),
    )
    rim_protect = np.clip((sat - 0.35) / 0.45, 0.0, 1.0) * peak_gate * 0.72

    scale = lum_target / lum
    effective_scale = scale * (1.0 - rim_protect) + np.clip(scale, 0.50, 1.35) * rim_protect
    out_rgb = np.clip(rgb * effective_scale[:, :, None], 0.0, 255.0)
    out = np.dstack([out_rgb, rgba[:, :, 3]]).astype(np.uint8)
    cf.write_rgba(dst_path, out)
    after = measure_tone_profile(out[:, :, :3])
    return {"gamma": gamma, "exponent": round(exponent, 4), "beforeP50": before["lum_p50"], "afterP50": after["lum_p50"]}


def extract_spot_color_cutout(
    src_path: Path,
    fg_out_path: Path,
    color_kind: str = "red",
    bg_out_path: Path | None = None,
    feather: int = 3,
) -> dict[str, Any]:
    """Separate a flat spot-color or dark-ink graphic shape into a standalone trimmed cutout + clean background."""
    rgba = cf.read_rgba(src_path)
    rgb = rgba[:, :, :3].astype(np.float32)
    r, g, b = rgb[:, :, 0], rgb[:, :, 1], rgb[:, :, 2]
    lum = 0.299 * r + 0.587 * g + 0.114 * b

    if color_kind == "red":
        mask_bool = (r >= 95.0) & (r >= g * 1.45) & (r >= b * 1.45)
    elif color_kind == "blue":
        mask_bool = (b >= 95.0) & (b >= r * 1.35) & (b >= g * 1.05)
    elif color_kind == "dark_ink":
        mask_bool = lum <= 62.0
    elif color_kind == "bright":
        mask_bool = lum >= 200.0
    else:
        raise ValueError(f"Unsupported color_kind: {color_kind}")

    alpha = mask_bool.astype(np.uint8) * 255
    if feather >= 3 and feather % 2 == 1:
        alpha = cv2.GaussianBlur(alpha, (feather, feather), 0)
    fg_rgba = np.dstack([rgba[:, :, :3], np.minimum(rgba[:, :, 3], alpha)])
    ys, xs = np.nonzero(fg_rgba[:, :, 3] > 8)
    if xs.size > 0:
        x0, x1 = int(xs.min()), int(xs.max()) + 1
        y0, y1 = int(ys.min()), int(ys.max()) + 1
    else:
        x0, y0, x1, y1 = 0, 0, fg_rgba.shape[1], fg_rgba.shape[0]
    cf.write_rgba(fg_out_path, fg_rgba[y0:y1, x0:x1])

    if bg_out_path is not None:
        inpaint_mask = cv2.dilate((mask_bool.astype(np.uint8) * 255), np.ones((5, 5), dtype=np.uint8), iterations=1)
        bg_rgb = cv2.inpaint(rgba[:, :, :3], inpaint_mask, 5, cv2.INPAINT_TELEA)
        cf.write_rgba(bg_out_path, np.dstack([bg_rgb, np.full(bg_rgb.shape[:2], 255, dtype=np.uint8)]))

    return {
        "colorKind": color_kind,
        "fgFile": str(fg_out_path),
        "bgFile": str(bg_out_path) if bg_out_path else None,
        "bounds": {"x": x0, "y": y0, "width": x1 - x0, "height": y1 - y0, "cx": round((x0 + x1) * 0.5, 2), "cy": round((y0 + y1) * 0.5, 2)},
        "fgPixels": int(mask_bool.sum()),
    }


def _trim_rgba_and_bounds(rgba: np.ndarray, alpha_thresh: int = 8) -> tuple[np.ndarray, dict[str, Any]]:
    ys, xs = np.nonzero(rgba[:, :, 3] > alpha_thresh)
    h, w = rgba.shape[:2]
    if xs.size > 0:
        x0, x1 = int(xs.min()), int(xs.max()) + 1
        y0, y1 = int(ys.min()), int(ys.max()) + 1
    else:
        x0, y0, x1, y1 = 0, 0, w, h
    tw, th = max(1, x1 - x0), max(1, y1 - y0)
    bounds = {
        "x": x0,
        "y": y0,
        "width": tw,
        "height": th,
        "cx": round(x0 + tw * 0.5, 2),
        "cy": round(y0 + th * 0.5, 2),
        "canvasWidth": w,
        "canvasHeight": h,
        "trim": False,
    }
    return rgba[y0:y1, x0:x1], bounds


def _masked_gray_ncc(plate_rgb: np.ndarray, fg_rgba: np.ndarray) -> float:
    p_g = cv2.cvtColor(plate_rgb, cv2.COLOR_RGB2GRAY).astype(np.float32)
    f_g = cv2.cvtColor(fg_rgba[:, :, :3], cv2.COLOR_RGB2GRAY).astype(np.float32)
    fg_idx = fg_rgba[:, :, 3] > 24
    if int(np.count_nonzero(fg_idx)) < 25:
        return 0.0
    pv = p_g[fg_idx] - float(p_g[fg_idx].mean())
    fv = f_g[fg_idx] - float(f_g[fg_idx].mean())
    dn = float(np.linalg.norm(pv) * np.linalg.norm(fv))
    return round(float(np.dot(pv, fv) / dn), 4) if dn > 1e-6 else 0.0


def _align_fg_onto_plate_scored(plate_rgb: np.ndarray, fg_rgba: np.ndarray) -> tuple[np.ndarray, np.ndarray, float]:
    """Align a foreground RGBA sprite onto *plate_rgb*, returning `(aligned_fg_rgba, fg_mask_u8, ncc_score)`."""
    ph, pw = plate_rgb.shape[:2]
    fh, fw = fg_rgba.shape[:2]
    if fh == ph and fw == pw:
        mask = (fg_rgba[:, :, 3] > 20).astype(np.uint8) * 255
        return fg_rgba.copy(), mask, _masked_gray_ncc(plate_rgb, fg_rgba)

    best_direct: tuple[np.ndarray, np.ndarray, float] | None = None
    plate_aspect = pw / max(1.0, float(ph))
    fg_aspect = fw / max(1.0, float(fh))
    if abs(plate_aspect - fg_aspect) <= 0.05:
        interp = cv2.INTER_AREA if (fw >= pw and fh >= ph) else cv2.INTER_CUBIC
        resized = cv2.resize(fg_rgba, (pw, ph), interpolation=interp)
        mask = (resized[:, :, 3] > 20).astype(np.uint8) * 255
        score = _masked_gray_ncc(plate_rgb, resized)
        if score >= 0.50:
            return resized, mask, score
        best_direct = (resized, mask, score)

    # Trim transparent margins and align via aspect-preserving multi-scale template matching + local refinement.
    trimmed, _ = _trim_rgba_and_bounds(fg_rgba, alpha_thresh=16)
    th, tw = trimmed.shape[:2]
    det_scale = min(1.0, 480.0 / max(1.0, float(pw)))
    dpw, dph = max(32, int(round(pw * det_scale))), max(24, int(round(ph * det_scale)))
    plate_gray = cv2.resize(cv2.cvtColor(plate_rgb, cv2.COLOR_RGB2GRAY), (dpw, dph), interpolation=cv2.INTER_AREA)
    fg_gray = cv2.cvtColor(trimmed[:, :, :3], cv2.COLOR_RGB2GRAY)
    t_alpha = (trimmed[:, :, 3] > 24).astype(np.uint8) * 255

    base_scale = min(dpw / max(1.0, float(tw)), dph / max(1.0, float(th)))
    max_scale = min((dpw - 2) / max(1.0, float(tw)), (dph - 2) / max(1.0, float(th)))
    best = (-1.0, 0, 0, max(1, tw), max(1, th), base_scale / det_scale, 1.0)
    seen_sizes: set[tuple[int, int]] = set()

    def _eval_mult(mult: float) -> None:
        nonlocal best
        sc = min(base_scale * mult, max_scale)
        rw = max(12, int(round(tw * sc)))
        rh = max(12, int(round(th * sc)))
        if rw > dpw - 2 or rh > dph - 2 or rw < 12 or rh < 12:
            return
        if (rw, rh) in seen_sizes:
            return
        seen_sizes.add((rw, rh))
        tpl = cv2.resize(fg_gray, (rw, rh), interpolation=cv2.INTER_AREA if sc < 1.0 else cv2.INTER_CUBIC)
        tpl_m = cv2.resize(t_alpha, (rw, rh), interpolation=cv2.INTER_NEAREST)
        nz = int(np.count_nonzero(tpl_m))
        if nz < 25:
            return
        use_mask = nz < int(0.95 * tpl_m.size)
        try:
            if use_mask:
                res = cv2.matchTemplate(plate_gray, tpl, cv2.TM_CCOEFF_NORMED, mask=tpl_m)
            else:
                res = cv2.matchTemplate(plate_gray, tpl, cv2.TM_CCOEFF_NORMED)
        except cv2.error:
            res = cv2.matchTemplate(plate_gray, tpl, cv2.TM_CCOEFF_NORMED)
        res = np.nan_to_num(res, nan=-1.0, posinf=-1.0, neginf=-1.0)
        _, max_val, _, max_loc = cv2.minMaxLoc(res)
        if np.isfinite(max_val) and float(max_val) > best[0]:
            full_sc = float(sc / det_scale)
            full_ox = int(round(max_loc[0] / det_scale))
            full_oy = int(round(max_loc[1] / det_scale))
            full_rw = max(1, int(round(tw * full_sc)))
            full_rh = max(1, int(round(th * full_sc)))
            best = (float(max_val), full_ox, full_oy, full_rw, full_rh, full_sc, mult)

    for mult in (0.35, 0.45, 0.55, 0.65, 0.75, 0.85, 0.95, 1.05, 1.18, 1.32, 1.48, 1.64, 1.80):
        _eval_mult(mult)

    best_mult = best[6]
    for delta in (0.88, 0.92, 0.95, 0.98, 1.02, 1.05, 1.08, 1.12):
        _eval_mult(best_mult * delta)

    _, ox, oy, rw, rh, _, _ = best
    canvas = np.zeros((ph, pw, 4), dtype=np.uint8)
    placed = cv2.resize(trimmed, (rw, rh), interpolation=cv2.INTER_AREA if (rw < tw or rh < th) else cv2.INTER_CUBIC)
    x0, y0 = max(0, ox), max(0, oy)
    x1, y1 = min(pw, ox + rw), min(ph, oy + rh)
    if x1 > x0 and y1 > y0:
        canvas[y0:y1, x0:x1] = placed[y0 - oy : y1 - oy, x0 - ox : x1 - ox]
    mask = (canvas[:, :, 3] > 20).astype(np.uint8) * 255
    ncc = _masked_gray_ncc(plate_rgb, canvas)
    if best_direct is not None and best_direct[2] > ncc:
        return best_direct
    return canvas, mask, ncc


def _align_fg_onto_plate(plate_rgb: np.ndarray, fg_rgba: np.ndarray) -> tuple[np.ndarray, np.ndarray]:
    """Align a foreground RGBA sprite onto *plate_rgb* dimensions, returning `(aligned_fg_rgba, fg_mask_u8)`."""
    canvas, mask, _ = _align_fg_onto_plate_scored(plate_rgb, fg_rgba)
    return canvas, mask


def _cv_inpaint_hole(plate_rgb: np.ndarray, hole_mask: np.ndarray, dilate_px: int) -> np.ndarray:
    """Two-pass OpenCV hole fill with an interior blur and a feathered seam (pure-CV fallback)."""
    k = max(5, int(round(dilate_px * 1.25)) | 1)
    rad_ns = max(7, k // 2 + 4)
    rad_telea = max(5, k // 2 + 2)
    pass1 = cv2.inpaint(plate_rgb, hole_mask, rad_ns, cv2.INPAINT_NS)
    pass2 = cv2.inpaint(pass1, hole_mask, rad_telea, cv2.INPAINT_TELEA)
    interior_blur = cv2.GaussianBlur(pass2, (9, 9), 0)
    dist_in = cv2.distanceTransform(hole_mask, cv2.DIST_L2, 3)
    deep_w = np.clip((dist_in - 2.0) / max(4.0, float(rad_ns)), 0.0, 0.55)[..., None]
    repaired = np.clip(
        pass2.astype(np.float32) * (1.0 - deep_w) + interior_blur.astype(np.float32) * deep_w,
        0,
        255,
    ).astype(np.uint8)

    soft_zone = cv2.dilate(hole_mask, cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (9, 9)), iterations=1) > 0
    blurred_rep = cv2.GaussianBlur(repaired, (5, 5), 0)
    seam_ring = soft_zone & (hole_mask == 0)
    out = plate_rgb.copy()
    hole_bool = hole_mask > 0
    out[hole_bool] = repaired[hole_bool]
    out[seam_ring] = np.clip(
        0.55 * repaired[seam_ring].astype(np.float32) + 0.45 * blurred_rep[seam_ring].astype(np.float32),
        0,
        255,
    ).astype(np.uint8)
    return out


def _blend_lama(original: np.ndarray, predicted: np.ndarray, hole_mask: np.ndarray) -> np.ndarray:
    """Composite a LaMa prediction inside the hole and ease the seam from the background side inward."""
    hole = hole_mask > 0
    if not hole.any():
        return original.copy()
    out = original.astype(np.float32).copy()
    out[hole] = predicted[hole].astype(np.float32)
    dist = cv2.distanceTransform(hole.astype(np.uint8), cv2.DIST_L2, 3)
    weight = np.clip(dist / 3.0, 0.0, 1.0)[..., None]
    out = original.astype(np.float32) * (1.0 - weight) + out * weight
    return np.clip(np.rint(out), 0, 255).astype(np.uint8)


def _inpaint_subject_clean_bg(
    plate_rgb: np.ndarray,
    subject_mask_u8: np.ndarray,
    dilate_px: int = 14,
    return_backend: bool = False,
) -> tuple[np.ndarray, int] | tuple[np.ndarray, int, str]:
    """Dilate *subject_mask_u8* and erase it: Big-LaMa when available, otherwise OpenCV inpainting."""
    h, w = plate_rgb.shape[:2]
    total_px = max(1, h * w)
    raw_mask = (subject_mask_u8 > 16).astype(np.uint8) * 255
    raw_px = int(np.count_nonzero(raw_mask))
    if raw_px <= 0:
        return (plate_rgb.copy(), 0, "none") if return_backend else (plate_rgb.copy(), 0)

    k = max(5, int(round(dilate_px * 1.25)) | 1)
    kernel = cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (k, k))
    hole_mask = cv2.dilate(raw_mask, kernel, iterations=1)
    hole_mask = cv2.morphologyEx(hole_mask, cv2.MORPH_CLOSE, np.ones((5, 5), dtype=np.uint8))
    hole_px = int(np.count_nonzero(hole_mask))

    if hole_px >= int(0.94 * total_px):
        if raw_px < int(0.94 * total_px):
            small_k = max(3, (k // 2) | 1)
            hole_mask = cv2.dilate(raw_mask, cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (small_k, small_k)), iterations=1)
        else:
            hole_mask = cv2.erode(raw_mask, np.ones((5, 5), dtype=np.uint8), iterations=1)
        hole_px = int(np.count_nonzero(hole_mask))
        if hole_px <= 0:
            return (plate_rgb.copy(), 0, "none") if return_backend else (plate_rgb.copy(), 0)

    backend = "cv_fallback"
    repaired: np.ndarray | None = None
    if _ml_requested() and _ml_size_ok((h, w)):
        try:
            repaired = _lama_inpaint(plate_rgb, hole_mask)
            if repaired.shape != plate_rgb.shape:
                raise ValueError(f"LaMa returned {repaired.shape}, expected {plate_rgb.shape}")
            backend = "lama"
        except Exception as exc:
            _note_model_error("lama", exc)
            repaired = None

    out = _cv_inpaint_hole(plate_rgb, hole_mask, dilate_px) if repaired is None else _blend_lama(plate_rgb, repaired, hole_mask)
    return (out, hole_px, backend) if return_backend else (out, hole_px)


def extract_bg_from_fg_pair(
    plate_path: Path,
    fg_rgba_path: Path,
    bg_out_path: Path,
    fg_out_path: Path | None = None,
    dilate_px: int = 14,
) -> dict[str, Any]:
    """Remove a foreground sprite's silhouette from an opaque scene plate via aligned mask inpainting."""
    plate_rgba = cf.read_rgba(plate_path)
    plate_rgb = plate_rgba[:, :, :3]
    fg_rgba = cf.read_rgba(fg_rgba_path)

    aligned_fg, mask_u8, align_score = _align_fg_onto_plate_scored(plate_rgb, fg_rgba)
    bg_rgb, inpainted_px, bg_backend = _inpaint_subject_clean_bg(
        plate_rgb, mask_u8, dilate_px=dilate_px, return_backend=True
    )
    bg_rgba = np.dstack([bg_rgb, np.full(bg_rgb.shape[:2], 255, dtype=np.uint8)])
    cf.write_rgba(bg_out_path, bg_rgba)

    fg_bounds = None
    if fg_out_path is not None:
        trimmed_fg, fg_bounds = _trim_rgba_and_bounds(aligned_fg, alpha_thresh=8)
        cf.write_rgba(fg_out_path, trimmed_fg)

    return {
        "platePath": str(plate_path),
        "fgPath": str(fg_rgba_path),
        "bgCleanFile": str(bg_out_path),
        "fgTrimFile": str(fg_out_path) if fg_out_path else None,
        "tightBounds": fg_bounds,
        "alignScore": align_score,
        "inpaintedPixels": inpainted_px,
        "inpaintedFraction": round(inpainted_px / float(max(1, plate_rgb.shape[0] * plate_rgb.shape[1])), 4),
        "bgBackend": bg_backend,
        "mlBackend": bg_backend,
    }


def _new_model_slot() -> dict[str, Any]:
    return {
        "attempted": False,
        "processor": None,
        "model": None,
        "device": "cpu",
        "error": None,
        "source": None,
        "last_backend": None,
    }


# One slot per network; weights are cold-loaded at most once per process.
_MODEL_CACHE: dict[str, dict[str, Any]] = {
    name: _new_model_slot() for name in ("vitmatte", "birefnet", "sam", "lama")
}
_VITMATTE_CACHE = _MODEL_CACHE["vitmatte"]


def _cache_slot(name: str) -> dict[str, Any]:
    return _MODEL_CACHE.setdefault(name, _new_model_slot())


def _reset_ml_caches() -> None:
    """Clear per-process model caches (used by tests and after a backend failure drill)."""
    for slot in _MODEL_CACHE.values():
        slot.clear()
        slot.update(_new_model_slot())
    _empty_cuda_cache()


def _note_model_error(name: str, exc: BaseException) -> None:
    _cache_slot(name)["error"] = f"{type(exc).__name__}: {exc}"


def _ml_requested() -> bool:
    """ML is opt-out through `SEEDREAM_ASSETS_ML=0`; tests can also patch `ML_ENABLED`."""
    env = os.environ.get(ML_ENV_VAR, "").strip().lower()
    if env in {"0", "false", "no", "off", "disabled"}:
        return False
    if env in {"1", "true", "yes", "on", "enabled"}:
        return True
    return bool(ML_ENABLED)


def _ml_size_ok(shape: tuple[int, ...] | list[int] | np.ndarray) -> bool:
    """Tiny previews and unit fixtures stay on the deterministic OpenCV path."""
    return len(shape) >= 2 and max(int(shape[0]), int(shape[1])) >= int(ML_MIN_LONG_SIDE)


def _models_dir() -> Path:
    return Path(STUDIO_MODELS_DIR)


def _torch_device() -> str:
    import torch

    return "cuda" if torch.cuda.is_available() else "cpu"


# The studio card is an 8 GB RTX 4070 Laptop GPU. Four heavyweight nets do not
# fit side by side, so weights stay cold-cached on the host after the single
# disk load and only the net that is actively inferring owns CUDA. This is the
# same budget the puppet studio protects in `studio/vision.py`.
_GPU_RESIDENT_MODELS = ("birefnet", "vitmatte", "sam", "lama")


def _move_model(model: Any, device: str) -> bool:
    """Best-effort `.to(device)`; test doubles and opaque wrappers may not expose it."""
    mover = getattr(model, "to", None)
    if not callable(mover):
        return False
    try:
        mover(device)
    except Exception:
        return False
    return True


def _empty_cuda_cache() -> None:
    try:
        import torch

        if torch.cuda.is_available():
            torch.cuda.empty_cache()
    except Exception:
        pass


def _park_model(name: str, *, empty_cache: bool = True) -> bool:
    """Send one cached net back to host memory so another net can take the card."""
    slot = _cache_slot(name)
    model = slot.get("model")
    moved = model is not None and _move_model(model, "cpu")
    if moved:
        slot["device"] = "cpu"
    if empty_cache:
        _empty_cuda_cache()
    return moved


@contextmanager
def _model_on_device(
    name: str, device: str | None = None, model: Any | None = None
) -> Iterator[tuple[Any, str]]:
    """Exclusive CUDA residency for a single inference.

    Every other heavyweight net is parked on the host first, then the active net
    is moved onto the compute device; the `finally` block always returns it to
    the host and drops the CUDA allocator cache. Models without `.to` (unit-test
    doubles, non-torch wrappers) are yielded untouched and report the requested
    device so callers can still place their tensors.
    """
    slot = _cache_slot(name)
    net = slot.get("model") if model is None else model
    target = str(device or _torch_device())
    if net is not None and target != "cpu":
        for other in _GPU_RESIDENT_MODELS:
            if other != name:
                _park_model(other, empty_cache=False)
        _empty_cuda_cache()
    if net is not None and _move_model(net, target) and slot.get("model") is net:
        slot["device"] = target
    try:
        yield net, target
    finally:
        if net is not None and _move_model(net, "cpu") and slot.get("model") is net:
            slot["device"] = "cpu"
        _empty_cuda_cache()


def _model_usable(name: str) -> bool:
    slot = _cache_slot(name)
    return not slot.get("attempted") or slot.get("model") is not None


def _ml_status() -> dict[str, Any]:
    """Report which local engines loaded, where they came from, and any fallback cause."""
    status: dict[str, Any] = {}
    for name, slot in _MODEL_CACHE.items():
        status[name] = {
            "attempted": bool(slot.get("attempted")),
            "loaded": slot.get("model") is not None,
            "device": str(slot.get("device") or "cpu"),
            "source": str(slot["source"]) if slot.get("source") else None,
            "lastBackend": slot.get("last_backend"),
            "error": str(slot["error"])[:240] if slot.get("error") else None,
        }
    status["enabled"] = _ml_requested()
    status["minLongSide"] = int(ML_MIN_LONG_SIDE)
    return status


# --------------------------------------------------------------------------- #
# ViTMatte + PyMatting foreground decontamination
# --------------------------------------------------------------------------- #


def _vitmatte_local_dir() -> Path | None:
    path = _models_dir() / "vitmatte-small"
    return path if (path / "model.safetensors").is_file() else None


def _from_pretrained_compat(loader: Any, source: Any, dtype: Any = None, **kwargs: Any) -> Any:
    """Load weights straight into real tensors, never through the meta-device path.

    `transformers` defaults to `low_cpu_mem_usage=True`, which streams the
    checkpoint through `torch.storage.__getitem__`; that path crashed natively
    (access violation) while materializing BiRefNet. Passing an explicit
    `low_cpu_mem_usage=False` restores the classic load. Older `transformers`
    builds, and test doubles with a tight signature, reject the flag (or the
    `dtype` alias), so each variant is retried without it instead of failing.
    """
    variants: list[dict[str, Any]] = []
    if dtype is not None:
        variants.append({"dtype": dtype, "low_cpu_mem_usage": False})
        variants.append({"torch_dtype": dtype, "low_cpu_mem_usage": False})
    variants.append({"low_cpu_mem_usage": False})
    if dtype is not None:
        variants.append({"dtype": dtype})
        variants.append({"torch_dtype": dtype})
    variants.append({})
    last_error: TypeError | None = None
    for extra in variants:
        try:
            return loader(source, **extra, **kwargs)
        except TypeError as exc:
            last_error = exc
    raise last_error if last_error is not None else TypeError("from_pretrained rejected every signature variant")


def _load_vitmatte(source: str | Path, local_files_only: bool) -> tuple[Any, Any]:
    from transformers import VitMatteForImageMatting, VitMatteImageProcessor

    processor = VitMatteImageProcessor.from_pretrained(str(source), local_files_only=local_files_only)
    model = _from_pretrained_compat(
        VitMatteForImageMatting.from_pretrained, str(source), local_files_only=local_files_only
    )
    return processor, model


def _get_vitmatte_pipeline() -> tuple[Any | None, Any | None, str]:
    """Load `studio/models/vitmatte-small` first, then the HuggingFace cache; cache per process."""
    cache = _VITMATTE_CACHE
    if cache["attempted"]:
        return cache["processor"], cache["model"], str(cache["device"])
    cache["attempted"] = True
    if not _ml_requested():
        cache["error"] = "ml_disabled"
        return None, None, "cpu"
    try:
        candidates: list[tuple[str | Path, bool, str]] = []
        local = _vitmatte_local_dir()
        if local is not None:
            candidates.append((local, True, f"local:{local}"))
        candidates.append(("hustvl/vitmatte-small-composition-1k", True, "huggingface_cache"))
        errors: list[str] = []
        for source, local_only, label in candidates:
            try:
                processor, model = _load_vitmatte(source, local_only)
                # Host-resident weights; `_model_on_device` owns CUDA residency.
                _move_model(model, "cpu")
                model.eval()
                cache.update(
                    {"processor": processor, "model": model, "device": "cpu", "error": None, "source": label}
                )
                return processor, model, "cpu"
            except Exception as exc:
                errors.append(f"{label}: {type(exc).__name__}: {exc}")
        raise RuntimeError(" || ".join(errors))
    except Exception as exc:
        cache.update({"processor": None, "model": None, "device": "cpu", "error": f"{type(exc).__name__}: {exc}"})
        return None, None, "cpu"


def _build_vitmatte_trimap(rough_mask_u8: np.ndarray) -> np.ndarray:
    """Construct a crisp 3-value trimap (`0` sure BG, `128` transition band, `255` sure FG)."""
    h, w = rough_mask_u8.shape[:2]
    fg_bin = (rough_mask_u8 > 127).astype(np.uint8) * 255
    band = max(5, min(21, int(round(min(h, w) * 0.025)) | 1))
    k_band = cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (band, band))
    sure_fg = cv2.erode(fg_bin, k_band, iterations=1) > 0
    if int(np.count_nonzero(sure_fg)) < 8:
        sure_fg = cv2.erode(fg_bin, np.ones((3, 3), dtype=np.uint8), iterations=1) > 0
    outer_fg = cv2.dilate(fg_bin, k_band, iterations=1) > 0
    trimap = np.full((h, w), 128, dtype=np.uint8)
    trimap[~outer_fg] = 0
    trimap[sure_fg] = 255
    return trimap


def _build_probability_trimap(prob_map: np.ndarray, rough_mask_u8: np.ndarray) -> np.ndarray:
    """Trimap from a soft foreground probability map; falls back when either seed region is tiny."""
    h, w = rough_mask_u8.shape[:2]
    prob = np.asarray(prob_map, dtype=np.float32)
    if prob.shape[:2] != (h, w):
        prob = cv2.resize(prob, (w, h), interpolation=cv2.INTER_LINEAR)
    trimap = np.full((h, w), 128, dtype=np.uint8)
    trimap[prob <= 0.03] = 0
    trimap[prob >= 0.97] = 255
    if int(np.count_nonzero(trimap == 0)) < 8 or int(np.count_nonzero(trimap == 255)) < 8:
        return _build_vitmatte_trimap(rough_mask_u8)
    return trimap


def _morphological_alpha_fallback(rough_mask_u8: np.ndarray) -> np.ndarray:
    """Clean speckles and feather alpha gently when offline ViTMatte weights are unavailable."""
    fg_bin = (rough_mask_u8 > 127).astype(np.uint8) * 255
    cleaned = cv2.morphologyEx(fg_bin, cv2.MORPH_OPEN, np.ones((3, 3), dtype=np.uint8))
    cleaned = cv2.morphologyEx(cleaned, cv2.MORPH_CLOSE, np.ones((3, 3), dtype=np.uint8))
    return cv2.GaussianBlur(cleaned, (3, 3), 0)


def _estimate_foreground_colors(rgb_u8: np.ndarray, alpha_u8: np.ndarray) -> np.ndarray:
    """Estimate pure foreground color on the semi-transparent rim, killing white/grey matte spill.

    Opaque pixels keep their exact source color; only the transition band is re-solved.
    """
    alpha = alpha_u8.astype(np.float64) / 255.0
    if not np.any((alpha > 0.0) & (alpha < 254.5 / 255.0)):
        return rgb_u8
    try:
        from pymatting import estimate_foreground_ml
    except Exception:
        return rgb_u8

    h, w = alpha_u8.shape[:2]
    ys, xs = np.nonzero(alpha > 0.0)
    if not xs.size:
        return rgb_u8
    pad = 8
    x0, x1 = max(0, int(xs.min()) - pad), min(w, int(xs.max()) + pad + 1)
    y0, y1 = max(0, int(ys.min()) - pad), min(h, int(ys.max()) + pad + 1)
    crop_rgb = rgb_u8[y0:y1, x0:x1]
    crop_alpha = np.ascontiguousarray(alpha[y0:y1, x0:x1])
    if min(crop_alpha.shape) < 2:
        return rgb_u8
    try:
        estimated = estimate_foreground_ml(crop_rgb.astype(np.float64) / 255.0, crop_alpha)
        estimated = np.clip(np.rint(np.asarray(estimated, dtype=np.float64) * 255.0), 0, 255).astype(np.uint8)
    except Exception:
        return rgb_u8
    if estimated.shape != crop_rgb.shape:
        return rgb_u8

    opaque = crop_alpha >= 254.5 / 255.0
    estimated[opaque] = crop_rgb[opaque]
    out = rgb_u8.copy()
    out[y0:y1, x0:x1] = estimated
    return out


def _refine_alpha_with_vitmatte(
    rgb_u8: np.ndarray,
    rough_mask_u8: np.ndarray,
    prob_map: np.ndarray | None = None,
    with_foreground: bool = False,
) -> np.ndarray | tuple[np.ndarray, np.ndarray]:
    """Refine a rough mask with ViTMatte + PyMatting, with graceful feathering fallback.

    Returns alpha only by default. With ``with_foreground=True`` returns
    ``(alpha, decontaminated_rgb)`` so callers never reassemble white-fringed edges.
    """
    h, w = rgb_u8.shape[:2]
    _VITMATTE_CACHE["last_backend"] = None
    if int(np.count_nonzero(rough_mask_u8 > 127)) < 16:
        alpha = np.zeros((h, w), dtype=np.uint8)
        _VITMATTE_CACHE["last_backend"] = "empty"
        return (alpha, rgb_u8.copy()) if with_foreground else alpha

    processor, model, resident = _get_vitmatte_pipeline()
    if processor is None or model is None:
        alpha = _morphological_alpha_fallback(rough_mask_u8)
        _VITMATTE_CACHE["last_backend"] = "morphological_fallback"
        return (alpha, rgb_u8.copy()) if with_foreground else alpha

    foreground = rgb_u8
    try:
        import torch

        trimap = (
            _build_probability_trimap(prob_map, rough_mask_u8)
            if prob_map is not None
            else _build_vitmatte_trimap(rough_mask_u8)
        )
        # ViTMatte runs between BiRefNet and LaMa; it gets the card alone.
        with _model_on_device("vitmatte", resident, model=model) as (active_model, device):
            inputs = processor(images=rgb_u8, trimaps=trimap, return_tensors="pt")
            inputs = {k: v.to(device) if hasattr(v, "to") else v for k, v in inputs.items()}
            with torch.no_grad():
                outputs = active_model(**inputs)
            alphas = outputs.alphas if hasattr(outputs, "alphas") else outputs[0]
            alpha_f = alphas[0, 0, :h, :w].detach().float().cpu().numpy()
        alpha_f[alpha_f < 3.0 / 255.0] = 0.0
        alpha_f[alpha_f > 252.0 / 255.0] = 1.0
        alpha_u8 = np.clip(np.round(alpha_f * 255.0), 0, 255).astype(np.uint8)
        alpha_u8 = np.where(trimap == 0, 0, np.where(trimap == 255, 255, alpha_u8)).astype(np.uint8)
        if with_foreground:
            foreground = _estimate_foreground_colors(rgb_u8, alpha_u8)
        _VITMATTE_CACHE["last_backend"] = "vitmatte"
    except Exception as exc:
        _note_model_error("vitmatte", exc)
        if "out of memory" in str(exc).lower():
            # Release the weights; later shots use the deterministic fallback.
            _VITMATTE_CACHE.update({"model": None, "device": "cpu"})
            _empty_cuda_cache()
        alpha_u8 = _morphological_alpha_fallback(rough_mask_u8)
        foreground = rgb_u8
        _VITMATTE_CACHE["last_backend"] = "morphological_fallback"
    return (alpha_u8, foreground) if with_foreground else alpha_u8


# --------------------------------------------------------------------------- #
# BiRefNet-dynamic general foreground probability
# --------------------------------------------------------------------------- #


def _birefnet_local_dir() -> Path | None:
    path = _models_dir() / "birefnet-dynamic"
    return path if (path / "model.safetensors").is_file() else None


def _verify_birefnet_code(path: Path) -> None:
    """Never execute a changed remote architecture; the studio pinned these hashes."""
    for name, digest in BIREFNET_CODE.items():
        code = path / name
        if not code.is_file():
            raise FileNotFoundError(str(code))
        if hashlib.sha256(code.read_bytes()).hexdigest() != digest:
            raise ValueError(f"BiRefNet 模型代码版本不匹配（要求 revision {BIREFNET_REVISION}），请恢复固定版本后重试。")


def _get_birefnet_model() -> Any:
    cache = _cache_slot("birefnet")
    if cache["attempted"]:
        if cache["model"] is None:
            raise RuntimeError(cache["error"] or "BiRefNet unavailable")
        return cache["model"]
    cache["attempted"] = True
    if not _ml_requested():
        cache["error"] = "ml_disabled"
        raise RuntimeError("ML disabled")
    path = _birefnet_local_dir()
    if path is None:
        cache["error"] = f"weights_missing: {_models_dir() / 'birefnet-dynamic'}"
        raise FileNotFoundError(cache["error"])
    try:
        import torch
        from transformers import AutoModelForImageSegmentation

        _verify_birefnet_code(path)
        device = _torch_device()
        dtype = torch.float16 if device == "cuda" else torch.float32
        # Explicit `low_cpu_mem_usage=False` avoids the meta-device load that
        # crashed inside `torch.storage.__getitem__` on this machine.
        model = _from_pretrained_compat(
            AutoModelForImageSegmentation.from_pretrained,
            str(path),
            dtype,
            trust_remote_code=True,
            local_files_only=True,
        )
        # Weights are cold-cached on the host; `_model_on_device` moves them to
        # CUDA for one inference and parks them again right after.
        _move_model(model, "cpu")
        model.eval()
        cache.update({"model": model, "device": "cpu", "source": str(path), "error": None})
        return model
    except Exception as exc:
        cache.update({"model": None, "error": f"{type(exc).__name__}: {exc}"})
        raise


def _model_weight_dtype(model: Any) -> Any:
    """Read the loaded dtype; opaque wrappers fall back to fp32."""
    try:
        return next(model.parameters()).dtype
    except (AttributeError, StopIteration, TypeError):
        import torch

        return torch.float32


def _birefnet_probability(
    rgb_u8: np.ndarray,
    fg_bbox: tuple[int, int, int, int] | list[int] | None = None,
    long_side: int = 1280,
) -> np.ndarray:
    """Soft foreground probability at a 1280px long side, aspect preserved and stride-aligned."""
    import torch

    model = _get_birefnet_model()
    slot = _cache_slot("birefnet")
    dtype = _model_weight_dtype(model)
    h, w = rgb_u8.shape[:2]
    x0, y0, x1, y1 = 0, 0, w, h
    if fg_bbox is not None and len(fg_bbox) == 4:
        bx0, by0, bx1, by1 = (int(round(float(v))) for v in fg_bbox)
        if bx1 - bx0 >= 8 and by1 - by0 >= 8:
            mx = max(4, int(round((bx1 - bx0) * 0.10)))
            my = max(4, int(round((by1 - by0) * 0.10)))
            x0, y0 = max(0, bx0 - mx), max(0, by0 - my)
            x1, y1 = min(w, bx1 + mx), min(h, by1 + my)
    crop = rgb_u8[y0:y1, x0:x1]
    ch, cw = crop.shape[:2]
    if ch < 8 or cw < 8:
        raise ValueError(f"foreground crop too small: {cw}x{ch}")

    scale = float(long_side) / float(max(ch, cw))
    nw = max(32, int(math.ceil(cw * scale / 32.0)) * 32)
    nh = max(32, int(math.ceil(ch * scale / 32.0)) * 32)
    interp = cv2.INTER_AREA if scale < 1.0 else cv2.INTER_LINEAR
    resized = cv2.resize(crop, (nw, nh), interpolation=interp)
    arr = resized.astype(np.float32) / 255.0
    mean = np.array([0.485, 0.456, 0.406], dtype=np.float32)
    std = np.array([0.229, 0.224, 0.225], dtype=np.float32)
    arr = (arr - mean) / std
    try:
        with _model_on_device("birefnet", model=model) as (active_model, device):
            tensor = torch.from_numpy(arr.transpose(2, 0, 1).copy())[None].to(device, dtype=dtype)
            with torch.inference_mode():
                outputs = active_model(tensor)
            logits = outputs[-1] if isinstance(outputs, (tuple, list)) else outputs
            if isinstance(logits, dict):
                logits = logits.get("logits", next(iter(logits.values())))
            prob = logits.sigmoid().float().cpu()[0, 0].numpy()
    except Exception as exc:
        if "out of memory" in str(exc).lower():
            # Drop the weights so the next shot goes straight to GrabCut.
            slot.update({"model": None, "device": "cpu", "error": f"{type(exc).__name__}: {exc}"})
            _empty_cuda_cache()
        raise

    prob = cv2.resize(prob, (cw, ch), interpolation=cv2.INTER_LINEAR)
    full = np.zeros((h, w), dtype=np.float32)
    full[y0:y1, x0:x1] = np.clip(prob, 0.0, 1.0)
    return full


def _foreground_from_birefnet(
    rgb: np.ndarray,
    fg_bbox: tuple[int, int, int, int] | list[int] | None,
) -> tuple[np.ndarray, np.ndarray, str]:
    """BiRefNet probability -> ViTMatte/PyMatting RGBA; raises so the caller can fall back."""
    prob = _birefnet_probability(rgb, fg_bbox=fg_bbox)
    coverage = float(np.mean(prob >= 0.5))
    if not np.isfinite(prob).all() or coverage < 0.001 or coverage > 0.985:
        raise ValueError(f"BiRefNet foreground coverage out of range: {coverage:.4f}")
    rough = (prob >= 0.5).astype(np.uint8) * 255
    rough = cv2.morphologyEx(rough, cv2.MORPH_OPEN, np.ones((3, 3), dtype=np.uint8))
    rough = cv2.morphologyEx(rough, cv2.MORPH_CLOSE, np.ones((5, 5), dtype=np.uint8))
    if int(np.count_nonzero(rough)) < 16:
        raise ValueError("BiRefNet foreground mask is empty")

    _, model, _ = _get_vitmatte_pipeline()
    if model is not None:
        alpha, foreground = _refine_alpha_with_vitmatte(
            rgb, rough, prob_map=prob, with_foreground=True
        )
        backend = "birefnet+vitmatte" if _VITMATTE_CACHE.get("last_backend") == "vitmatte" else "birefnet"
    else:
        alpha = np.clip(np.rint(prob * 255.0), 0, 255).astype(np.uint8)
        foreground = _estimate_foreground_colors(rgb, alpha)
        backend = "birefnet"
    if int(np.count_nonzero(alpha > 12)) < 16:
        raise ValueError("BiRefNet foreground alpha is empty")
    return foreground, alpha, backend


# --------------------------------------------------------------------------- #
# Big-LaMa generative background fill
# --------------------------------------------------------------------------- #


def _lama_local_path() -> Path | None:
    path = _models_dir() / "big-lama.pt"
    return path if path.is_file() else None


def _load_torch_script_model(path: str | Path, device: str) -> Any:
    """Load TorchScript through a Python file object; PyTorch's C++ loader cannot open Unicode paths."""
    import torch

    with Path(path).open("rb") as stream:
        return torch.jit.load(stream, map_location=device).eval()


def _get_lama_model() -> Any:
    cache = _cache_slot("lama")
    if cache["attempted"]:
        if cache["model"] is None:
            raise RuntimeError(cache["error"] or "Big-LaMa unavailable")
        return cache["model"]
    cache["attempted"] = True
    if not _ml_requested():
        cache["error"] = "ml_disabled"
        raise RuntimeError("ML disabled")
    path = _lama_local_path()
    if path is None:
        cache["error"] = f"weights_missing: {_models_dir() / 'big-lama.pt'}"
        raise FileNotFoundError(str(_models_dir() / "big-lama.pt"))
    try:
        # Host-resident TorchScript weights; `_model_on_device` owns CUDA residency.
        model = _load_torch_script_model(path, "cpu")
        _move_model(model, "cpu")
        cache.update({"model": model, "device": "cpu", "source": str(path), "error": None})
        return model
    except Exception as exc:
        cache.update({"model": None, "error": f"{type(exc).__name__}: {exc}"})
        raise


def _lama_inpaint(rgb_u8: np.ndarray, hole_mask_u8: np.ndarray) -> np.ndarray:
    """Big-LaMa hole fill with symmetric padding to a multiple of 8 (TorchScript stride)."""
    import torch

    model = _get_lama_model()
    h, w = rgb_u8.shape[:2]
    pad_y, pad_x = (-h) % 8, (-w) % 8
    rgb = np.pad(rgb_u8.astype(np.float32) / 255.0, ((0, pad_y), (0, pad_x), (0, 0)), mode="symmetric")
    padded_mask = np.pad((hole_mask_u8 > 0).astype(np.float32), ((0, pad_y), (0, pad_x)), mode="symmetric")
    try:
        with _model_on_device("lama", model=model) as (active_model, device):
            tensor = torch.from_numpy(rgb.transpose(2, 0, 1).copy())[None].to(device)
            mask_tensor = torch.from_numpy(padded_mask.copy())[None, None].to(device)
            with torch.inference_mode():
                result = active_model(tensor, mask_tensor)
            if isinstance(result, (tuple, list)):
                result = result[0]
            result = result[0].detach().float().cpu().permute(1, 2, 0).numpy()
    except Exception as exc:
        if "out of memory" in str(exc).lower():
            _cache_slot("lama").update(
                {"model": None, "device": "cpu", "error": f"{type(exc).__name__}: {exc}"}
            )
            _empty_cuda_cache()
        raise
    peak = float(np.nanmax(result)) if result.size else 0.0
    if peak <= 1.5:
        result = result * 255.0
    return np.clip(np.rint(result[:h, :w]), 0, 255).astype(np.uint8)


# --------------------------------------------------------------------------- #
# SAM 2.1 automatic multi-instance masks
# --------------------------------------------------------------------------- #


def _sam_local_path() -> Path | None:
    path = _models_dir() / "sam2.1_t.pt"
    return path if path.is_file() else None


def _sam_auto_masks(rgb_u8: np.ndarray) -> list[np.ndarray]:
    """Automatic (prompt-free) SAM 2.1 instance masks, resized to the source frame."""
    cache = _cache_slot("sam")
    if cache["attempted"] and cache["model"] is None:
        raise RuntimeError(cache["error"] or "SAM 2.1 unavailable")
    if not cache["attempted"]:
        cache["attempted"] = True
        if not _ml_requested():
            cache["error"] = "ml_disabled"
            raise RuntimeError("ML disabled")
        path = _sam_local_path()
        if path is None:
            cache["error"] = f"weights_missing: {_models_dir() / 'sam2.1_t.pt'}"
            raise FileNotFoundError(cache["error"])
        try:
            from ultralytics import SAM

            cache["model"] = SAM(str(path))
            cache["source"] = str(path)
            cache["error"] = None
        except Exception as exc:
            cache["error"] = f"{type(exc).__name__}: {exc}"
            raise

    # Ultralytics treats numpy sources as BGR; the tool works in RGB throughout.
    bgr = cv2.cvtColor(rgb_u8, cv2.COLOR_RGB2BGR)
    device = _torch_device()
    # SAM is a third heavyweight net: park BiRefNet/LaMa/ViTMatte before it runs.
    if device != "cpu":
        for other in _GPU_RESIDENT_MODELS:
            if other != "sam":
                _park_model(other, empty_cache=False)
        _empty_cuda_cache()
    try:
        results = cache["model"](bgr, device=device, verbose=False)
        if not results:
            return []
        masks = getattr(results[0], "masks", None)
        data = getattr(masks, "data", None) if masks is not None else None
        if data is None:
            return []
        data = (
            data.detach().float().cpu().numpy() if hasattr(data, "detach") else np.asarray(data, dtype=np.float32)
        )
    except Exception as exc:
        if "out of memory" in str(exc).lower():
            cache.update({"model": None, "device": "cpu", "error": f"{type(exc).__name__}: {exc}"})
        raise
    finally:
        # Park Ultralytics' weights and hand the card back to the allocator.
        _park_model("sam")
    # Automatic mode can return hundreds of overlapping masks; a bounded prefix
    # keeps the resized copies cheap without changing the greedy selection.
    data = data[:64]
    h, w = rgb_u8.shape[:2]
    out: list[np.ndarray] = []
    for mask in data:
        resized = cv2.resize(np.asarray(mask, dtype=np.float32), (w, h), interpolation=cv2.INTER_LINEAR)
        out.append(resized >= 0.5)
    return out


def _sam_split_alpha_parts(
    rgba: np.ndarray,
    fg_bool: np.ndarray,
    min_px: int,
    max_parts: int,
) -> list[np.ndarray]:
    """Select disjoint SAM instances that tile the foreground; empty when SAM cannot split it."""
    rgb = rgba[:, :, :3].astype(np.float32)
    alpha = rgba[:, :, 3:4].astype(np.float32) / 255.0
    canvas = np.clip(rgb * alpha + 255.0 * (1.0 - alpha), 0, 255).astype(np.uint8)
    masks = _sam_auto_masks(canvas)
    fg_total = max(1, int(np.count_nonzero(fg_bool)))

    candidates: list[tuple[int, np.ndarray]] = []
    for mask in masks:
        area = int(np.count_nonzero(mask))
        covered = int(np.count_nonzero(mask & fg_bool))
        if area < min_px or covered < max(min_px, int(0.45 * area)):
            continue
        if area > int(0.92 * fg_total):
            continue
        candidates.append((area, mask))
    candidates.sort(key=lambda item: item[0])

    selected: list[tuple[int, np.ndarray]] = []
    for area, mask in candidates:
        if any(np.count_nonzero(mask & other) > 0.75 * min(area, other_area) for other_area, other in selected):
            continue
        selected.append((area, mask))
    if len(selected) < 2:
        return []

    assigned = np.zeros_like(fg_bool)
    parts: list[np.ndarray] = []
    for _, mask in selected:
        part = mask & fg_bool & ~assigned
        if int(np.count_nonzero(part)) < min_px:
            continue
        parts.append(part)
        assigned |= part
    if len(parts) < 2:
        return []
    parts.sort(key=lambda part: (float(np.nonzero(part)[1].mean()), float(np.nonzero(part)[0].mean())))
    return parts[:max_parts]


def _build_fg_likelihood_and_grabcut_seeds(
    rgb: np.ndarray,
    fg_bbox: tuple[int, int, int, int] | list[int] | None = None,
) -> tuple[np.ndarray, np.ndarray, tuple[int, int, int, int]]:
    """Build multi-cue foreground likelihood and explicit GrabCut seeds without clipping border-touching subjects."""
    h, w = rgb.shape[:2]
    bw = max(4, min(10, min(h, w) // 24))
    rgb_f = rgb.astype(np.float32)
    lab = cv2.cvtColor(rgb, cv2.COLOR_RGB2LAB).astype(np.float32)

    edges_lab = [
        lab[:bw, :, :].reshape(-1, 3),
        lab[h - bw :, :, :].reshape(-1, 3),
        lab[:, :bw, :].reshape(-1, 3),
        lab[:, w - bw :, :].reshape(-1, 3),
    ]
    edges_rgb = [
        rgb_f[:bw, :, :].reshape(-1, 3),
        rgb_f[h - bw :, :, :].reshape(-1, 3),
        rgb_f[:, :bw, :].reshape(-1, 3),
        rgb_f[:, w - bw :, :].reshape(-1, 3),
    ]
    edge_meds_lab = [np.median(e, axis=0) for e in edges_lab]
    # Pick the consensus background cluster across the 4 borders so a subject touching 1-2 borders doesn't skew BG.
    med_dists = [sum(float(np.linalg.norm(edge_meds_lab[i] - edge_meds_lab[j])) for j in range(4)) for i in range(4)]
    anchor_idx = int(np.argmin(med_dists))
    bg_cluster_idx = [i for i in range(4) if float(np.linalg.norm(edge_meds_lab[i] - edge_meds_lab[anchor_idx])) <= 28.0] or [anchor_idx]
    bg_samples_lab = np.concatenate([edges_lab[i] for i in bg_cluster_idx], axis=0)
    bg_samples_rgb = np.concatenate([edges_rgb[i] for i in bg_cluster_idx], axis=0)
    bg_lab = np.median(bg_samples_lab, axis=0)
    bg_rgb = np.median(bg_samples_rgb, axis=0)

    dist_lab = np.linalg.norm(lab - bg_lab[None, None, :], axis=2)
    dist_rgb = np.linalg.norm(rgb_f - bg_rgb[None, None, :], axis=2)
    color_dist = 0.6 * dist_lab + 0.4 * dist_rgb

    bg_sample_dist = (
        0.6 * np.linalg.norm(bg_samples_lab - bg_lab[None, :], axis=1)
        + 0.4 * np.linalg.norm(bg_samples_rgb - bg_rgb[None, :], axis=1)
    )
    bg_thresh = max(16.0, float(np.percentile(bg_sample_dist, 78)) + 8.0)
    hi_ref = max(bg_thresh + 16.0, float(np.percentile(color_dist, 88)))
    c_score = np.clip((color_dist - bg_thresh * 0.65) / max(12.0, hi_ref - bg_thresh * 0.65), 0.0, 1.0)

    gray = cv2.cvtColor(rgb, cv2.COLOR_RGB2GRAY).astype(np.float32)
    gx = cv2.Sobel(gray, cv2.CV_32F, 1, 0, ksize=3)
    gy = cv2.Sobel(gray, cv2.CV_32F, 0, 1, ksize=3)
    grad_smooth = cv2.GaussianBlur(np.hypot(gx, gy), (11, 11), 3.0)
    e_score = np.clip(grad_smooth / max(12.0, float(np.percentile(grad_smooth, 92))), 0.0, 1.0)

    fg_score = np.clip(0.75 * c_score + 0.25 * e_score, 0.0, 1.0)

    box_mask = np.ones((h, w), dtype=bool)
    if fg_bbox is not None and len(fg_bbox) == 4:
        bx0, by0, bx1, by1 = [int(v) for v in fg_bbox]
        bx0 = max(0, min(w - 4, bx0))
        by0 = max(0, min(h - 4, by0))
        bx1 = max(bx0 + 4, min(w, bx1))
        by1 = max(by0 + 4, min(h, by1))
        rect = (bx0, by0, bx1 - bx0, by1 - by0)
        box_mask = np.zeros((h, w), dtype=bool)
        box_mask[by0:by1, bx0:bx1] = True
        fg_score = np.clip(fg_score + np.where(box_mask, 0.14, -0.20), 0.0, 1.0)
    else:
        sal = fg_score >= 0.45
        ys, xs = np.nonzero(sal)
        if xs.size >= max(32, int(0.01 * w * h)):
            x0, y0 = max(0, int(xs.min()) - 4), max(0, int(ys.min()) - 4)
            x1, y1 = min(w, int(xs.max()) + 5), min(h, int(ys.max()) + 5)
            rect = (x0, y0, max(4, x1 - x0), max(4, y1 - y0))
        else:
            rect = (0, 0, w, h)

    gc_mask = np.full((h, w), cv2.GC_PR_BGD, dtype=np.uint8)
    ring_w = max(3, min(8, min(h, w) // 32))
    border_ring = np.zeros((h, w), dtype=bool)
    border_ring[:ring_w, :] = True
    border_ring[h - ring_w :, :] = True
    border_ring[:, :ring_w] = True
    border_ring[:, w - ring_w :] = True

    sure_bg = (border_ring & (color_dist <= max(20.0, bg_thresh * 1.10)) & (e_score < 0.35)) | (
        (color_dist <= bg_thresh * 0.55) & (e_score < 0.20)
    )
    if fg_bbox is not None and len(fg_bbox) == 4:
        margin = max(10, min(h, w) // 16)
        outer_box = np.zeros((h, w), dtype=bool)
        outer_box[max(0, by0 - margin) : min(h, by1 + margin), max(0, bx0 - margin) : min(w, bx1 + margin)] = True
        sure_bg = sure_bg | ((~outer_box) & (c_score < 0.35))

    pr_fg = (~sure_bg) & (fg_score >= (0.30 if fg_bbox is not None else 0.38))
    hi_fg = (~sure_bg) & (fg_score >= 0.62) & (color_dist >= max(22.0, bg_thresh * 1.25)) & box_mask
    core_fg = cv2.erode(hi_fg.astype(np.uint8) * 255, np.ones((3, 3), dtype=np.uint8), iterations=1) > 0
    if int(np.count_nonzero(core_fg)) < 24:
        core_fg = hi_fg

    # Guarantee valid GC_BGD and GC_FGD seed sets for GC_INIT_WITH_MASK
    if int(np.count_nonzero(sure_bg)) < 16:
        low_thresh = float(np.percentile(fg_score, 8))
        sure_bg = border_ring & (fg_score <= max(0.22, low_thresh))
        if int(np.count_nonzero(sure_bg)) < 16:
            sure_bg = fg_score <= low_thresh
    if int(np.count_nonzero(core_fg)) < 16:
        hi_thresh = float(np.percentile(fg_score, 90))
        core_fg = (~sure_bg) & (fg_score >= max(0.45, hi_thresh))

    gc_mask[pr_fg] = cv2.GC_PR_FGD
    gc_mask[sure_bg] = cv2.GC_BGD
    gc_mask[core_fg] = cv2.GC_FGD
    return fg_score, gc_mask, rect


def separate_plate_by_mask_or_saliency(
    plate_path: Path,
    bg_out_path: Path,
    fg_out_path: Path,
    fg_bbox: tuple[int, int, int, int] | list[int] | None = None,
    dilate_px: int = 14,
) -> dict[str, Any]:
    """Separate an opaque plate into a clean BG and a trimmed FG cutout.

    With local weights present the foreground comes from BiRefNet-dynamic at a
    1280px long side, refined by ViTMatte + PyMatting; the background is erased
    with Big-LaMa. Any failure (VRAM, missing weights, ML disabled) falls back to
    GrabCut + morphological alpha + OpenCV inpainting. The backend actually used
    is reported as ``mlBackend``.
    """
    plate_rgba = cf.read_rgba(plate_path)
    rgb = plate_rgba[:, :, :3]
    h, w = rgb.shape[:2]
    use_ml = _ml_requested() and _ml_size_ok((h, w))

    rect: list[int] = [0, 0, w, h]
    foreground_rgb = rgb
    fg_alpha: np.ndarray | None = None
    fg_backend = "grabcut"

    if use_ml and _birefnet_local_dir() is not None and _model_usable("birefnet"):
        try:
            foreground_rgb, fg_alpha, fg_backend = _foreground_from_birefnet(rgb, fg_bbox)
        except Exception as exc:
            _note_model_error("birefnet", exc)
            fg_alpha = None
            foreground_rgb = rgb
            fg_backend = "grabcut"

    if fg_alpha is None:
        fg_score, gc_mask, rect_tuple = _build_fg_likelihood_and_grabcut_seeds(rgb, fg_bbox=fg_bbox)
        rect = list(rect_tuple)
        bgd_model = np.zeros((1, 65), dtype=np.float64)
        fgd_model = np.zeros((1, 65), dtype=np.float64)
        fg_bin = np.zeros((h, w), dtype=np.uint8)
        has_bgd = int(np.count_nonzero(gc_mask == cv2.GC_BGD)) >= 8
        has_fgd = int(np.count_nonzero(gc_mask == cv2.GC_FGD)) >= 8
        if has_bgd and has_fgd:
            try:
                cv2.grabCut(rgb, gc_mask, None, bgd_model, fgd_model, 5, cv2.GC_INIT_WITH_MASK)
                fg_bin = ((gc_mask == cv2.GC_FGD) | (gc_mask == cv2.GC_PR_FGD)).astype(np.uint8) * 255
            except cv2.error:
                fg_bin = np.zeros((h, w), dtype=np.uint8)

        if int(np.count_nonzero(fg_bin)) < 16:
            fg_bin = (fg_score >= 0.45).astype(np.uint8) * 255

        fg_bin = cv2.morphologyEx(fg_bin, cv2.MORPH_OPEN, np.ones((3, 3), dtype=np.uint8))
        fg_bin = cv2.morphologyEx(fg_bin, cv2.MORPH_CLOSE, np.ones((5, 5), dtype=np.uint8))
        if use_ml:
            fg_alpha, foreground_rgb = _refine_alpha_with_vitmatte(rgb, fg_bin, with_foreground=True)
            fg_backend = "grabcut+vitmatte" if _VITMATTE_CACHE.get("last_backend") == "vitmatte" else "grabcut"
        else:
            fg_alpha = _morphological_alpha_fallback(fg_bin)
            foreground_rgb = rgb
            fg_backend = "grabcut"

        if int(np.count_nonzero(fg_alpha > 12)) < 16:
            # Soft saliency is still a generic cue; never emit an empty cutout.
            fg_alpha = np.clip(np.rint(fg_score * 255.0), 0, 255).astype(np.uint8)
            foreground_rgb = rgb
            fg_backend = "saliency"

    fg_full = np.dstack([foreground_rgb, fg_alpha])
    trimmed_fg, fg_bounds = _trim_rgba_and_bounds(fg_full, alpha_thresh=12)
    cf.write_rgba(fg_out_path, trimmed_fg)

    inpaint_mask = (fg_alpha > 20).astype(np.uint8) * 255
    bg_rgb, inpainted_px, bg_backend = _inpaint_subject_clean_bg(
        rgb, inpaint_mask, dilate_px=dilate_px, return_backend=True
    )
    cf.write_rgba(bg_out_path, np.dstack([bg_rgb, np.full((h, w), 255, dtype=np.uint8)]))

    if fg_backend == "grabcut" and bg_backend == "cv_fallback":
        ml_backend = "cv_fallback"
    else:
        ml_backend = f"{fg_backend}+{'lama' if bg_backend == 'lama' else 'cv'}"
    matting_method = {
        "birefnet+vitmatte": "birefnet+vitmatte",
        "birefnet": "birefnet_probability",
        "grabcut+vitmatte": "vitmatte",
    }.get(fg_backend, "morphological_fallback")
    return {
        "platePath": str(plate_path),
        "bgCleanFile": str(bg_out_path),
        "fgFile": str(fg_out_path),
        "tightBounds": fg_bounds,
        "initRect": list(rect),
        "inpaintedPixels": inpainted_px,
        "mattingMethod": matting_method,
        "bgBackend": bg_backend,
        "mlBackend": ml_backend,
    }


def split_cutout_components(
    src_path: Path,
    out_dir: Path,
    prefix: str | None = None,
    min_area_frac: float = 0.06,
    max_parts: int = 5,
    gap_px: int = 6,
    split_tonal: bool = False,
    min_tonal_centroid_sep: float = 0.14,
    use_sam: bool = True,
) -> dict[str, Any]:
    """Split a composite RGBA cutout into independent spatial (or tonal) sub-layers.

    Spatial splitting starts from connected components. When a single component
    still contains obviously separate parts (for example spokes joined at a hub),
    SAM 2.1 automatic masks are tried before giving up.
    """
    rgba = cf.read_rgba(src_path)
    h, w = rgba.shape[:2]
    stem = prefix or src_path.stem
    alpha = rgba[:, :, 3]
    fg_bool = alpha > 16
    fg_total = int(np.count_nonzero(fg_bool))
    out_dir.mkdir(parents=True, exist_ok=True)
    if fg_total < 64:
        return {"sourcePath": str(src_path), "mode": "empty", "partCount": 0, "parts": []}

    work = fg_bool.astype(np.uint8) * 255
    if gap_px >= 2:
        k = int(gap_px) | 1
        work = cv2.morphologyEx(work, cv2.MORPH_CLOSE, cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (k, k)))

    num_labels, labels, stats, _ = cv2.connectedComponentsWithStats(work)
    min_px = max(96, int(round(fg_total * float(min_area_frac))))
    comps: list[tuple[int, int, int]] = []  # (area, label_id, x0)
    for lid in range(1, num_labels):
        # Measure actual original alpha pixels falling inside this component
        real_area = int(np.count_nonzero(fg_bool & (labels == lid)))
        if real_area >= min_px:
            comps.append((real_area, lid, int(stats[lid, cv2.CC_STAT_LEFT])))

    parts: list[dict[str, Any]] = []
    if len(comps) >= 2:
        comps.sort(key=lambda item: item[0], reverse=True)
        kept = comps[:max_parts]
        kept.sort(key=lambda item: item[2])  # left-to-right spatial order
        for idx, (area, lid, _) in enumerate(kept):
            mask_part = fg_bool & (labels == lid)
            part_rgba = rgba.copy()
            part_rgba[:, :, 3] = np.where(mask_part, rgba[:, :, 3], 0)
            trimmed, bounds = _trim_rgba_and_bounds(part_rgba, alpha_thresh=12)
            p_path = out_dir / f"{stem}_part_{idx:02d}.png"
            cf.write_rgba(p_path, trimmed)
            parts.append(
                {
                    "index": idx,
                    "kind": "spatial_component",
                    "file": str(p_path),
                    "tightBounds": bounds,
                    "pixels": area,
                    "areaFraction": round(area / float(fg_total), 4),
                }
            )
        return {
            "sourcePath": str(src_path),
            "mode": "spatial",
            "partCount": len(parts),
            "parts": parts,
        }

    # One connected blob can still be several independent moving parts. SAM's
    # prompt-free instance masks usually separate spokes/limbs that touch at a hub.
    if (
        use_sam
        and _ml_requested()
        and _ml_size_ok((h, w))
        and _sam_local_path() is not None
        and _model_usable("sam")
    ):
        try:
            sam_parts = _sam_split_alpha_parts(rgba, fg_bool, min_px, max_parts)
        except Exception as exc:
            _note_model_error("sam", exc)
            sam_parts = []
        if len(sam_parts) >= 2:
            for idx, mask_part in enumerate(sam_parts):
                part_rgba = rgba.copy()
                part_rgba[:, :, 3] = np.where(mask_part, rgba[:, :, 3], 0)
                trimmed, bounds = _trim_rgba_and_bounds(part_rgba, alpha_thresh=12)
                p_path = out_dir / f"{stem}_part_{idx:02d}.png"
                cf.write_rgba(p_path, trimmed)
                area = int(np.count_nonzero(mask_part))
                parts.append(
                    {
                        "index": idx,
                        "kind": "sam_instance",
                        "file": str(p_path),
                        "tightBounds": bounds,
                        "pixels": area,
                        "areaFraction": round(area / float(fg_total), 4),
                    }
                )
            return {
                "sourcePath": str(src_path),
                "mode": "sam_instances",
                "partCount": len(parts),
                "parts": parts,
            }

    # Optional tonal foreground separation (ONLY when dark foreground & bright back occupy distinct positions,
    # e.g. overlapping boot+cape, rather than shading/shadows on a single centered character face/body).
    if split_tonal:
        rgb_f = rgba[:, :, :3].astype(np.float32)
        lum = 0.299 * rgb_f[:, :, 0] + 0.587 * rgb_f[:, :, 1] + 0.114 * rgb_f[:, :, 2]
        chroma = np.max(rgb_f, axis=2) - np.min(rgb_f, axis=2)
        dark_mask = fg_bool & (lum <= 48.0) & (chroma <= 45.0)
        light_mask = fg_bool & ((lum >= 92.0) | (chroma >= 55.0))
        dark_px = int(np.count_nonzero(dark_mask))
        light_px = int(np.count_nonzero(light_mask))
        if dark_px >= int(0.14 * fg_total) and light_px >= int(0.14 * fg_total):
            dy, dx = np.nonzero(dark_mask)
            ly, lx = np.nonzero(light_mask)
            diag = math.hypot(w, h)
            c_sep = math.hypot(float(dx.mean() - lx.mean()), float(dy.mean() - ly.mean())) / max(1.0, diag)
            if c_sep >= float(min_tonal_centroid_sep):
                back_rgba = rgba.copy()
                # Inpaint the light/chromatic back layer across dark foreground cutouts inside FG silhouette
                hole_u8 = (dark_mask.astype(np.uint8) * 255)
                repaired_rgb = cv2.inpaint(rgba[:, :, :3], hole_u8, 7, cv2.INPAINT_TELEA)
                back_rgba[:, :, :3] = np.where((light_mask | dark_mask)[:, :, None], repaired_rgb, back_rgba[:, :, :3])
                back_rgba[:, :, 3] = np.where(fg_bool & ~dark_mask, rgba[:, :, 3], np.where(dark_mask, 220, 0)).astype(np.uint8)
                back_trim, back_bounds = _trim_rgba_and_bounds(back_rgba, alpha_thresh=12)
                p_back = out_dir / f"{stem}_tonal_back.png"
                cf.write_rgba(p_back, back_trim)

                front_rgba = rgba.copy()
                front_alpha = cv2.GaussianBlur((dark_mask.astype(np.uint8) * 255), (3, 3), 0)
                front_rgba[:, :, 3] = np.minimum(rgba[:, :, 3], front_alpha)
                front_trim, front_bounds = _trim_rgba_and_bounds(front_rgba, alpha_thresh=12)
                p_front = out_dir / f"{stem}_tonal_front.png"
                cf.write_rgba(p_front, front_trim)
                parts = [
                    {
                        "index": 0,
                        "kind": "tonal_back",
                        "file": str(p_back),
                        "tightBounds": back_bounds,
                        "pixels": light_px,
                        "areaFraction": round(light_px / float(fg_total), 4),
                    },
                    {
                        "index": 1,
                        "kind": "tonal_front",
                        "file": str(p_front),
                        "tightBounds": front_bounds,
                        "pixels": dark_px,
                        "areaFraction": round(dark_px / float(fg_total), 4),
                    },
                ]
                return {
                    "sourcePath": str(src_path),
                    "mode": "tonal",
                    "centroidSeparation": round(c_sep, 4),
                    "partCount": len(parts),
                    "parts": parts,
                }

    return {"sourcePath": str(src_path), "mode": "single_body", "partCount": 0, "parts": []}


_SHOT_TAG_RE = re.compile(r"(?<![a-z0-9])s(\d{2})(?![a-z0-9])", re.IGNORECASE)


def extract_shot_tags(name_or_path: str | Path | None) -> set[int]:
    """Return all numeric shot tags (e.g. `{7, 11}` from `gpt_s07_s11_back_striped.png`)."""
    if not name_or_path:
        return set()
    stem = Path(str(name_or_path)).stem
    return {int(m.group(1)) for m in _SHOT_TAG_RE.finditer(stem)}


def extract_shot_tag(name_or_path: str | Path | None) -> int | None:
    """Return the first numeric shot tag (e.g. `4` from `gpt_s04_plate.png`) or None when untagged."""
    if not name_or_path:
        return None
    stem = Path(str(name_or_path)).stem
    m = _SHOT_TAG_RE.search(stem)
    return int(m.group(1)) if m else None


def parse_shot_number(shot_id: str | None) -> int | None:
    if not shot_id:
        return None
    m = re.search(r"(\d+)", str(shot_id))
    return int(m.group(1)) if m else None


def _to_rgb_array(src: Path | np.ndarray) -> np.ndarray:
    if isinstance(src, np.ndarray):
        if src.ndim == 3 and src.shape[2] >= 3:
            return src[:, :, :3]
        return cv2.cvtColor(src, cv2.COLOR_GRAY2RGB)
    rgba = cf.read_rgba(src)
    if rgba.shape[2] >= 4 and int(rgba[:, :, 3].min()) < 250:
        a = rgba[:, :, 3:4].astype(np.float32) / 255.0
        return np.clip(rgba[:, :, :3].astype(np.float32) * a, 0, 255).astype(np.uint8)
    return rgba[:, :, :3]


def _lab_histograms(rgb: np.ndarray) -> tuple[np.ndarray, np.ndarray]:
    """Return ``(a/b chroma, lightness)`` histograms for a compact RGB sample.

    Chroma is sampled in Lab, where hue forms a continuous plane. OpenCV's hue wheel instead wraps
    red across bins 0 and 17, so a hue histogram tears the same red into two unrelated bins and
    understates red-vs-red similarity. Samples are weighted by saturation so a black backdrop
    cannot swamp the color signature with a neutral spike.
    """
    lab = cv2.cvtColor(rgb, cv2.COLOR_RGB2LAB)
    a_axis = lab[:, :, 1].astype(np.float32) - 128.0
    b_axis = lab[:, :, 2].astype(np.float32) - 128.0
    weight = np.clip(np.sqrt(a_axis * a_axis + b_axis * b_axis) / 24.0, 0.0, 1.0).ravel()
    a_bin = np.clip(lab[:, :, 1].astype(np.int32) // 16, 0, 15).ravel()
    b_bin = np.clip(lab[:, :, 2].astype(np.int32) // 16, 0, 15).ravel()
    chroma_hist = np.bincount(a_bin * 16 + b_bin, weights=weight, minlength=256).reshape(16, 16)
    # Smooth across bin borders so a few units of Lab drift cannot push a color into a new bin.
    chroma_hist = cv2.GaussianBlur(chroma_hist.astype(np.float32), (3, 3), 0.8)
    light_hist = cv2.calcHist([lab], [0], None, [16], [0, 256]).ravel()
    return chroma_hist, light_hist


def _hist_corr(a: np.ndarray, b: np.ndarray) -> float:
    """Pearson correlation of two histograms; 0 when only one of them carries mass."""
    a = np.asarray(a, dtype=np.float64).ravel()
    b = np.asarray(b, dtype=np.float64).ravel()
    a_sum = float(a.sum())
    b_sum = float(b.sum())
    if a_sum <= 1e-9 and b_sum <= 1e-9:
        return 1.0
    if a_sum <= 1e-9 or b_sum <= 1e-9:
        return 0.0
    a = a / a_sum - 1.0 / a.size
    b = b / b_sum - 1.0 / b.size
    denom = float(np.linalg.norm(a) * np.linalg.norm(b))
    return float(np.dot(a, b) / denom) if denom > 1e-9 else 1.0


def visual_metrics(img_a: Path | np.ndarray, img_b: Path | np.ndarray) -> dict[str, float]:
    """Compute compact 64x36 RGB layout correlation, Lab chroma/lightness histogram correlation, and 128x72 edge Dice."""
    a_rgb_full = _to_rgb_array(img_a)
    b_rgb_full = _to_rgb_array(img_b)
    a_sm = cv2.resize(a_rgb_full, (64, 36), interpolation=cv2.INTER_AREA)
    b_sm = cv2.resize(b_rgb_full, (64, 36), interpolation=cv2.INTER_AREA)

    a_chroma_hist, a_light_hist = _lab_histograms(a_sm)
    b_chroma_hist, b_light_hist = _lab_histograms(b_sm)
    light_corr = _hist_corr(a_light_hist, b_light_hist)
    if float(a_chroma_hist.sum()) + float(b_chroma_hist.sum()) > 1e-6:
        hist_corr = 0.65 * _hist_corr(a_chroma_hist, b_chroma_hist) + 0.35 * light_corr
    else:
        # Both samples are neutral, so lightness is the only palette evidence available.
        hist_corr = light_corr

    a_vec = cv2.GaussianBlur(a_sm, (5, 5), 1.0).astype(np.float32).ravel()
    b_vec = cv2.GaussianBlur(b_sm, (5, 5), 1.0).astype(np.float32).ravel()
    a_vec -= a_vec.mean()
    b_vec -= b_vec.mean()
    denom = float(np.linalg.norm(a_vec) * np.linalg.norm(b_vec))
    rgb_corr = float(np.dot(a_vec, b_vec) / denom) if denom > 1e-6 else 0.0

    ae = cv2.Canny(cv2.resize(cv2.cvtColor(a_rgb_full, cv2.COLOR_RGB2GRAY), (128, 72)), 50, 150) > 0
    be = cv2.Canny(cv2.resize(cv2.cvtColor(b_rgb_full, cv2.COLOR_RGB2GRAY), (128, 72)), 50, 150) > 0
    esum = int(ae.sum() + be.sum())
    edge_dice = float((2.0 * np.logical_and(ae, be).sum()) / esum) if esum > 0 else 1.0
    return {
        "rgbCorr": round(rgb_corr, 4),
        "histCorr": round(hist_corr, 4),
        "edgeDice": round(edge_dice, 4),
    }


def _visual_match_ok(plate_path: Path, anchor_path: Path | None) -> bool:
    """Reject repeated-edge ORB false positives whose global palette/layout disagrees with the shot anchor."""
    if anchor_path is None or not anchor_path.is_file():
        return True
    m = visual_metrics(plate_path, anchor_path)
    if m["rgbCorr"] >= 0.58:
        return True
    if m["rgbCorr"] >= 0.45 and m["histCorr"] >= 0.35:
        return True
    # Allow high-contrast/monochrome plates whose structure aligns strongly even under dark/tinted lighting
    return m["edgeDice"] >= 0.28 and m["histCorr"] >= 0.30 and m["rgbCorr"] >= 0.25


def pad_plate_array_edges(
    rgb: np.ndarray,
    pads: tuple[int, int, int, int],
    mode: str = "edge",
    halftone: float = 0.0,
    pitch: float = 3.2,
) -> np.ndarray:
    """Edge-extend an RGB plate by ``(left, top, right, bottom)`` without barcode seams.

    The border is replicated first, then blended into blurred / far-blurred / median fills as the
    distance from the inner plate grows. A 1-2px high-contrast strip at the plate edge therefore
    cannot stretch into a barcode streak across the padded area. Asymmetric pads are supported so
    motion plate rectangles (negative origin, over-wide extent) pad exactly where they need to.
    """
    left, top, right, bottom = (max(0, int(v)) for v in pads)
    rh, rw = rgb.shape[:2]
    border_type = cv2.BORDER_REFLECT_101 if mode == "reflect" else cv2.BORDER_REPLICATE
    padded = cv2.copyMakeBorder(rgb, top, bottom, left, right, border_type)
    if mode != "reflect" and (left > 0 or top > 0 or right > 0 or bottom > 0):
        strips = {
            "top": rgb[: min(2, rh), :, :],
            "bot": rgb[max(0, rh - 2) :, :, :],
            "left": rgb[:, : min(2, rw), :],
            "right": rgb[:, max(0, rw - 2) :, :],
        }
        side_stds = {
            side: float(np.max(np.std(arr.astype(np.float32), axis=(0, 1))))
            for side, arr in strips.items()
        }
        if any(s > 12.0 for s in side_stds.values()):
            ph, pw = padded.shape[:2]
            padded_f = padded.astype(np.float32)
            blur_mid = cv2.GaussianBlur(padded_f, (0, 0), sigmaX=7.0, sigmaY=7.0)
            blur_far = cv2.GaussianBlur(padded_f, (0, 0), sigmaX=24.0, sigmaY=24.0)
            yy, xx = np.mgrid[0:ph, 0:pw].astype(np.float32)
            d_top = np.maximum(0.0, float(top) - yy) if side_stds["top"] > 12.0 else np.zeros((ph, pw), dtype=np.float32)
            d_bot = np.maximum(0.0, yy - float(top + rh - 1)) if side_stds["bot"] > 12.0 else np.zeros((ph, pw), dtype=np.float32)
            d_left = np.maximum(0.0, float(left) - xx) if side_stds["left"] > 12.0 else np.zeros((ph, pw), dtype=np.float32)
            d_right = np.maximum(0.0, xx - float(left + rw - 1)) if side_stds["right"] > 12.0 else np.zeros((ph, pw), dtype=np.float32)
            dist = np.maximum.reduce([d_top, d_bot, d_left, d_right])
            if float(dist.max()) > 0.0:
                meds = {
                    side: np.median(arr.reshape(-1, 3).astype(np.float32), axis=0)
                    for side, arr in strips.items()
                }
                d_sum = np.maximum(1e-5, d_top + d_bot + d_left + d_right)[..., None]
                med_canvas = (
                    d_top[..., None] * meds["top"][None, None, :]
                    + d_bot[..., None] * meds["bot"][None, None, :]
                    + d_left[..., None] * meds["left"][None, None, :]
                    + d_right[..., None] * meds["right"][None, None, :]
                ) / d_sum
                w1 = np.clip(dist / 16.0, 0.0, 1.0)[..., None]
                w2 = np.clip((dist - 12.0) / 28.0, 0.0, 1.0)[..., None]
                w_med = np.clip((dist - 16.0) / 48.0, 0.0, 0.72)[..., None]
                soft = padded_f * (1.0 - w1) + blur_mid * w1
                soft = soft * (1.0 - w2) + blur_far * w2
                soft = soft * (1.0 - w_med) + med_canvas * w_med
                out_f = np.where(dist[..., None] > 0.0, soft, padded_f)
                # Ensure inner plate stays pixel-exact
                out_f[top : top + rh, left : left + rw] = padded_f[top : top + rh, left : left + rw]
                padded = np.clip(out_f, 0, 255).astype(np.uint8)

    if float(halftone) > 0.001:
        ph, pw = padded.shape[:2]
        yy, xx = np.mgrid[0:ph, 0:pw].astype(np.float32)
        theta = math.pi / 4.0
        u = xx * math.cos(theta) + yy * math.sin(theta)
        v = -xx * math.sin(theta) + yy * math.cos(theta)
        screen = np.sin(2.0 * math.pi * u / float(pitch)) * np.sin(2.0 * math.pi * v / float(pitch))
        mod = 1.0 + float(halftone) * screen[..., None]
        padded = np.clip(padded.astype(np.float32) * mod, 0, 255).astype(np.uint8)
    return padded


def pad_plate_edges(
    src_path: Path,
    out_path: Path,
    pad_x: int,
    pad_y: int,
    canvas_size: tuple[int, int] = (1280, 720),
    mode: str = "edge",
    halftone: float = 0.0,
    pitch: float = 3.2,
) -> dict[str, Any]:
    """Extend a plate cleanly by *pad_x*, *pad_y* without introducing mirror seams on asymmetrical art."""
    w, h = int(canvas_size[0]), int(canvas_size[1])
    im_rgba = cf.read_rgba(src_path)
    rgb = im_rgba[:, :, :3]
    ih, iw = rgb.shape[:2]
    if (iw, ih) != (w, h):
        # Contain or center without hard black halos by scaling uniform plates or centering cleanly
        if abs((iw / max(1.0, float(ih))) - (w / max(1.0, float(h)))) <= 0.12:
            rgb = cv2.resize(rgb, (w, h), interpolation=cv2.INTER_AREA if iw >= w else cv2.INTER_CUBIC)
        else:
            bg_col = np.median(
                np.concatenate([rgb[0, :], rgb[-1, :], rgb[:, 0], rgb[:, -1]], axis=0),
                axis=0,
            ).astype(np.uint8)
            canvas = np.broadcast_to(bg_col[None, None, :], (h, w, 3)).copy()
            if iw > w or ih > h:
                sc = min(w / float(iw), h / float(ih))
                rw, rh = max(1, int(round(iw * sc))), max(1, int(round(ih * sc)))
                rgb_fit = cv2.resize(rgb, (rw, rh), interpolation=cv2.INTER_AREA)
            else:
                rgb_fit = rgb
                rw, rh = iw, ih
            ox, oy = (w - rw) // 2, (h - rh) // 2
            canvas[oy : oy + rh, ox : ox + rw] = rgb_fit
            rgb = canvas

    py, px = int(pad_y), int(pad_x)
    padded = pad_plate_array_edges(rgb, (px, py, px, py), mode=mode, halftone=halftone, pitch=pitch)

    out_rgba = np.dstack([padded, np.full(padded.shape[:2], 255, dtype=np.uint8)])
    cf.write_rgba(out_path, out_rgba)
    return {
        "outFile": str(out_path),
        "width": int(padded.shape[1]),
        "height": int(padded.shape[0]),
        "mode": "reflect" if mode == "reflect" else "edge",
    }


def _evaluate_fg_fit(
    fg_rgba_path: Path,
    plate_rgb: np.ndarray,
    anchor_rgb: np.ndarray | None,
    same_shot_tag: bool,
) -> dict[str, Any]:
    """Validate whether *fg_rgba_path* belongs either baked inside *plate_rgb* or cleanly composited over it."""
    fg_rgba = cf.read_rgba(fg_rgba_path)
    _, _, plate_ncc = _align_fg_onto_plate_scored(plate_rgb, fg_rgba)
    if anchor_rgb is None:
        ok = plate_ncc >= 0.38
        return {"ok": ok, "mode": "paired_alpha_inpaint" if ok else "reject", "plateNcc": plate_ncc, "anchorNcc": 0.0}

    aligned_anc, _, anchor_ncc = _align_fg_onto_plate_scored(anchor_rgb, fg_rgba)
    ah, aw = anchor_rgb.shape[:2]
    plate_eval = plate_rgb if plate_rgb.shape[:2] == (ah, aw) else cv2.resize(plate_rgb, (aw, ah), interpolation=cv2.INTER_AREA)
    alpha_f = aligned_anc[:, :, 3:4].astype(np.float32) / 255.0
    comp = np.clip(
        plate_eval.astype(np.float32) * (1.0 - alpha_f) + aligned_anc[:, :, :3].astype(np.float32) * alpha_f,
        0,
        255,
    ).astype(np.uint8)
    sim_before = visual_metrics(plate_eval, anchor_rgb)["rgbCorr"]
    sim_after = visual_metrics(comp, anchor_rgb)["rgbCorr"]

    if plate_ncc >= 0.38 and (anchor_ncc >= 0.28 or same_shot_tag):
        return {
            "ok": True,
            "mode": "paired_alpha_inpaint",
            "plateNcc": plate_ncc,
            "anchorNcc": anchor_ncc,
            "simBefore": sim_before,
            "simAfter": sim_after,
        }
    if (anchor_ncc >= 0.40 or (same_shot_tag and anchor_ncc >= 0.25)) and sim_after >= sim_before - 0.10:
        return {
            "ok": True,
            "mode": "clean_bg_with_overlay",
            "plateNcc": plate_ncc,
            "anchorNcc": anchor_ncc,
            "simBefore": sim_before,
            "simAfter": sim_after,
        }
    return {
        "ok": False,
        "mode": "reject",
        "plateNcc": plate_ncc,
        "anchorNcc": anchor_ncc,
        "simBefore": sim_before,
        "simAfter": sim_after,
        "reason": f"low_fit(plate_ncc={plate_ncc:.2f}, anchor_ncc={anchor_ncc:.2f}, sim={sim_before:.2f}->{sim_after:.2f})",
    }


def _longest_true_run(line: np.ndarray) -> int:
    best = 0
    cur = 0
    for v in line:
        if v:
            cur += 1
            if cur > best:
                best = cur
        else:
            cur = 0
    return best


def _measure_hard_border_cut(fg_rgba: np.ndarray, bounds: dict[str, Any] | None = None) -> dict[str, Any]:
    """Detect whether *fg_rgba* terminates abruptly along straight flat rectangular box edges.

    Only *interior* straight cuts are rectangular crop chops. A cutout whose opaque alpha
    naturally meets the outer canvas border -- e.g. the S08 corner cloud that reaches frame y=0
    and x=W-1 -- is framed by the canvas, not chopped. Prepared cutouts are trimmed, so the
    placement must come from *bounds* (`tightBounds`: x/y/canvasWidth/canvasHeight); edges whose
    absolute position is within 1-2px of the full-canvas border are ignored. Synthetic GrabCut
    box clips and interior patch rectangles still expose two or more hard interior sides.
    """
    if fg_rgba.ndim < 3 or fg_rgba.shape[2] < 4:
        return {"hardBorderCut": False, "hardBorderCutRatio": 0.0}
    fg_bool = fg_rgba[:, :, 3] > 24
    ys, xs = np.nonzero(fg_bool)
    if xs.size < 64:
        return {"hardBorderCut": False, "hardBorderCutRatio": 0.0}
    x0, x1 = int(xs.min()), int(xs.max()) + 1
    y0, y1 = int(ys.min()), int(ys.max()) + 1
    bw, bh = x1 - x0, y1 - y0
    if bw < 16 or bh < 16:
        return {"hardBorderCut": False, "hardBorderCutRatio": 0.0}

    # Absolute placement on the shot canvas: trimmed cutouts are stored relative to tightBounds.
    offset_x = int(bounds.get("x") or 0) if bounds else 0
    offset_y = int(bounds.get("y") or 0) if bounds else 0
    canvas_w = int(bounds.get("canvasWidth") or fg_bool.shape[1]) if bounds else fg_bool.shape[1]
    canvas_h = int(bounds.get("canvasHeight") or fg_bool.shape[0]) if bounds else fg_bool.shape[0]
    left_abs, right_abs = offset_x + x0, offset_x + x1
    top_abs, bottom_abs = offset_y + y0, offset_y + y1

    box_fg = fg_bool[y0:y1, x0:x1]
    # Canvas-flush sides (within 1px of the frame border) are frame edges, never crop chops.
    edges: list[np.ndarray] = []
    if top_abs > 1:
        edges.append(box_fg[0, :])
    if bottom_abs < canvas_h - 1:
        edges.append(box_fg[-1, :])
    if left_abs > 1:
        edges.append(box_fg[:, 0])
    if right_abs < canvas_w - 1:
        edges.append(box_fg[:, -1])

    hard_edges = 0
    cut_px = 0
    for line in edges:
        side_len = int(line.size)
        run = _longest_true_run(line)
        min_run = max(10, int(round(0.45 * side_len)))
        if side_len >= 16 and run >= min_run:
            hard_edges += 1
            cut_px += run
    perim = float(max(1, 2 * (bw + bh)))
    ratio = round(min(1.0, cut_px / perim), 4)
    detected = bool(hard_edges >= 2 and ratio >= 0.32)
    return {"hardBorderCut": detected, "hardBorderCutRatio": ratio}


def _measure_bg_residual(
    plate_rgb: np.ndarray,
    bg_clean_rgb: np.ndarray,
    fg_alpha_u8: np.ndarray,
) -> dict[str, Any]:
    """Check whether *bg_clean_rgb* retains correlated subject contrast inside *fg_alpha_u8*."""
    ph, pw = plate_rgb.shape[:2]
    if bg_clean_rgb.shape[:2] != (ph, pw):
        bg_eval = cv2.resize(bg_clean_rgb, (pw, ph), interpolation=cv2.INTER_AREA)
    else:
        bg_eval = bg_clean_rgb
    if fg_alpha_u8.shape[:2] != (ph, pw):
        alpha_eval = cv2.resize(fg_alpha_u8, (pw, ph), interpolation=cv2.INTER_NEAREST)
    else:
        alpha_eval = fg_alpha_u8

    mask = alpha_eval > 32
    if int(np.count_nonzero(mask)) < 25:
        return {"bgResidualDetected": False, "bgResidualCorr": 0.0}

    p_g = cv2.cvtColor(plate_rgb, cv2.COLOR_RGB2GRAY).astype(np.float32)
    b_g = cv2.cvtColor(bg_eval, cv2.COLOR_RGB2GRAY).astype(np.float32)
    p_vals = p_g[mask]
    b_vals = b_g[mask]
    p_std = float(p_vals.std())
    b_std = float(b_vals.std())
    lum_corr = 0.0
    if p_std >= 3.0 and b_std >= 3.0:
        pv = p_vals - float(p_vals.mean())
        bv = b_vals - float(b_vals.mean())
        dn = float(np.linalg.norm(pv) * np.linalg.norm(bv))
        if dn > 1e-6:
            lum_corr = float(np.dot(pv, bv) / dn)

    mask_u8 = mask.astype(np.uint8) * 255
    outer = cv2.dilate(mask_u8, np.ones((17, 17), dtype=np.uint8), iterations=1) > 0
    inner_buf = cv2.dilate(mask_u8, np.ones((5, 5), dtype=np.uint8), iterations=1) > 0
    ring = outer & (~inner_buf)
    retention = 0.0
    if int(np.count_nonzero(ring)) >= 16:
        ring_med = np.median(plate_rgb[ring].astype(np.float32), axis=0)
        p_fg = plate_rgb[mask].astype(np.float32)
        b_fg = bg_eval[mask].astype(np.float32)
        subj_contrast = float(np.mean(np.linalg.norm(p_fg - ring_med[None, :], axis=1)))
        bg_unchanged = float(np.mean(np.linalg.norm(p_fg - b_fg, axis=1)))
        bg_still_contrasts = float(np.mean(np.linalg.norm(b_fg - ring_med[None, :], axis=1)))
        if subj_contrast >= 18.0:
            retention = max(0.0, 1.0 - bg_unchanged / max(1e-3, subj_contrast)) * min(
                1.0, bg_still_contrasts / max(1e-3, subj_contrast)
            )

    score = round(float(max(0.0, min(1.0, max(lum_corr, retention)))), 4)
    detected = bool((lum_corr >= 0.62 and b_std >= 0.35 * max(1.0, p_std)) or retention >= 0.65)
    return {"bgResidualDetected": detected, "bgResidualCorr": score}


def prepare_asset_pack_elements(
    asset_inventory: list[dict[str, Any]],
    decon_shots: list[dict[str, Any]],
    out_dir: Path,
    canvas_size: tuple[int, int] = (1280, 720),
) -> dict[str, Any]:
    """Non-destructively generate clean subject-free backgrounds and spatial/tonal sub-part cutouts for a pack.

    Never modifies the caller's source files; all derived clean BG plates and split cutouts are
    written inside *out_dir* (`prepared_assets/`) and returned keyed by `shotId`.
    """
    prep_dir = out_dir / "prepared_assets"
    splits_dir = prep_dir / "splits"
    prep_dir.mkdir(parents=True, exist_ok=True)
    splits_dir.mkdir(parents=True, exist_ok=True)

    inv_by_path = {str(Path(it["path"]).resolve()): it for it in asset_inventory if it.get("path")}
    split_cache: dict[str, dict[str, Any]] = {}
    per_shot: dict[str, Any] = {}

    for item in asset_inventory:
        if item.get("ext") == ".svg" or not item.get("hasAlpha"):
            continue
        src_p = Path(item["path"])
        if not src_p.is_file():
            continue
        res = split_cutout_components(
            src_p,
            splits_dir,
            prefix=src_p.stem,
            min_area_frac=0.06,
            max_parts=5,
            gap_px=6,
            split_tonal=True,
            min_tonal_centroid_sep=0.14,
        )
        if res["partCount"] >= 2:
            split_cache[str(src_p.resolve())] = res

    for shot in decon_shots:
        sid = str(shot.get("shotId") or "")
        sid_num = parse_shot_number(sid)
        matches = shot.get("matchedAssets") or []
        anchors = shot.get("poseAnchors") or []
        anchor_paths = [Path(a["cleanPath"]) for a in anchors if a.get("cleanPath") and Path(a["cleanPath"]).is_file()]
        anchor_path = anchor_paths[0] if anchor_paths else None
        anchor_rgb = _to_rgb_array(anchor_path) if anchor_path is not None else None
        needs_sep = bool(shot.get("needsLayerDecomp") or shot.get("hasIndependentFgMotion"))

        same_shot_opaque: list[dict[str, Any]] = []
        same_shot_alpha: list[dict[str, Any]] = []
        same_shot_all: list[str] = []
        if sid_num is not None:
            for it in asset_inventory:
                if sid_num in extract_shot_tags(it.get("file") or it.get("path")):
                    same_shot_all.append(str(it.get("file") or Path(it["path"]).name))
                    if it.get("hasAlpha"):
                        same_shot_alpha.append(it)
                    elif it.get("ext") != ".svg":
                        same_shot_opaque.append(it)

        def _is_cross_shot_allowed(cand_info: dict[str, Any], match_meta: dict[str, Any]) -> bool:
            tags = extract_shot_tags(cand_info.get("file") or cand_info.get("path"))
            if sid_num is None or not tags or sid_num in tags:
                return True
            if cand_info.get("hasAlpha"):
                return False
            vis_rgb = float(match_meta.get("visualRgbCorr", 0.0))
            vis_hist = float(match_meta.get("visualHistCorr", 0.0))
            return vis_rgb >= 0.72 and vis_hist >= 0.65 and not same_shot_opaque

        # Pick best opaque plate (same-shot tagged visual match first, else matchedAssets passing _visual_match_ok)
        opaque_match = None
        opaque_vis_score = 0.0
        cand_opaques: list[tuple[dict[str, Any], dict[str, Any]]] = []
        seen_op: set[str] = set()
        for it in same_shot_opaque:
            rp = str(Path(it["path"]).resolve())
            seen_op.add(rp)
            cand_opaques.append((it, {"visualRgbCorr": 1.0}))
        for m in matches:
            mp = m.get("path")
            if not mp:
                continue
            rp = str(Path(mp).resolve())
            info = inv_by_path.get(rp)
            if not info or info.get("hasAlpha") or info.get("ext") == ".svg" or rp in seen_op:
                continue
            if not _is_cross_shot_allowed(info, m):
                continue
            seen_op.add(rp)
            cand_opaques.append((info, m))

        best_anchor_for_plate = anchor_path
        for info, meta in cand_opaques:
            cand_p = Path(info["path"])
            if "_bg_clean" in cand_p.stem or cand_p.stem.endswith("_bg"):
                continue
            same_tag = sid_num is not None and sid_num in extract_shot_tags(cand_p.name)
            if anchor_paths:
                best_vm = None
                best_ap = anchor_paths[0]
                best_sc = -999.0
                best_ok = False
                for ap_item in anchor_paths:
                    vm = visual_metrics(cand_p, ap_item)
                    cand_sc = 0.65 * vm["rgbCorr"] + 0.35 * max(0.0, vm["histCorr"]) + (0.30 if same_tag else 0.0)
                    cand_ok = _visual_match_ok(cand_p, ap_item) or (
                        same_tag and (vm["rgbCorr"] >= 0.40 or vm["histCorr"] >= 0.25)
                    )
                    if best_vm is None or (cand_ok and not best_ok) or (cand_ok == best_ok and cand_sc > best_sc):
                        best_vm, best_ap, best_sc, best_ok = vm, ap_item, cand_sc, cand_ok
                sc, ok = best_sc, best_ok
            else:
                best_ap = None
                sc = float(meta.get("visualScore") or 0.5)
                ok = True
            if ok and (opaque_match is None or sc > opaque_vis_score):
                opaque_match = info
                opaque_vis_score = sc
                best_anchor_for_plate = best_ap
        if best_anchor_for_plate is not None and best_anchor_for_plate.is_file():
            anchor_rgb = _to_rgb_array(best_anchor_for_plate)

        shot_prep: dict[str, Any] = {}
        rejected_fg: list[str] = []
        alpha_match = None
        alpha_fit: dict[str, Any] | None = None

        if opaque_match is not None:
            plate_p = Path(opaque_match["path"])
            plate_rgb = _to_rgb_array(plate_p)
            cand_alphas: list[tuple[dict[str, Any], dict[str, Any]]] = []
            seen_al: set[str] = set()
            for it in same_shot_alpha:
                rp = str(Path(it["path"]).resolve())
                seen_al.add(rp)
                cand_alphas.append((it, {"inliers": 99}))
            for m in matches:
                mp = m.get("path")
                if not mp:
                    continue
                rp = str(Path(mp).resolve())
                info = inv_by_path.get(rp)
                if not info or not info.get("hasAlpha") or info.get("ext") == ".svg" or rp in seen_al:
                    continue
                if not _is_cross_shot_allowed(info, m):
                    rejected_fg.append(f"{Path(rp).name}: cross_shot_tag")
                    continue
                if int(m.get("inliers", 0)) < 8 and float(m.get("visualRgbCorr", 0.0)) < 0.48:
                    continue
                seen_al.add(rp)
                cand_alphas.append((info, m))

            for info, _ in cand_alphas:
                ap = Path(info["path"])
                same_tag = sid_num is not None and sid_num in extract_shot_tags(ap.name)
                fit = _evaluate_fg_fit(ap, plate_rgb, anchor_rgb, same_shot_tag=same_tag)
                if fit["ok"]:
                    alpha_match = info
                    alpha_fit = fit
                    break
                rejected_fg.append(f"{ap.name}: {fit.get('reason', 'rejected')}")

        if needs_sep and opaque_match is not None:
            plate_p = Path(opaque_match["path"])
            bg_out = prep_dir / f"{sid}_bg_clean.png"
            fg_trim_out = prep_dir / f"{sid}_fg_cutout.png"
            used_paired_inpaint = False
            if (
                alpha_match is not None
                and alpha_fit is not None
                and alpha_fit["mode"] == "paired_alpha_inpaint"
                and float(alpha_fit.get("plateNcc", 0.0)) >= 0.38
            ):
                pair_res = extract_bg_from_fg_pair(
                    plate_p,
                    Path(alpha_match["path"]),
                    bg_out,
                    fg_out_path=fg_trim_out,
                    dilate_px=14,
                )
                if float(pair_res.get("alignScore", 0.0)) >= 0.38:
                    shot_prep["bgClean"] = pair_res["bgCleanFile"]
                    shot_prep["fgCutout"] = pair_res["fgTrimFile"]
                    shot_prep["tightBounds"] = pair_res["tightBounds"]
                    shot_prep["sourcePlate"] = str(plate_p)
                    shot_prep["method"] = "paired_alpha_inpaint"
                    shot_prep["mlBackend"] = pair_res.get("mlBackend", "cv_fallback")
                    used_paired_inpaint = True
                else:
                    rejected_fg.append(f"{Path(alpha_match['path']).name}: low_alignScore({pair_res.get('alignScore', 0.0):.2f})")

            if not used_paired_inpaint:
                if alpha_match is not None and alpha_fit is not None and alpha_fit["mode"] == "clean_bg_with_overlay":
                    plate_rgba = cf.read_rgba(plate_p)
                    cf.write_rgba(bg_out, plate_rgba)
                    fg_rgba = cf.read_rgba(Path(alpha_match["path"]))
                    ref_rgb = anchor_rgb if anchor_rgb is not None else plate_rgba[:, :, :3]
                    aligned_fg, _, _ = _align_fg_onto_plate_scored(ref_rgb, fg_rgba)
                    trimmed_fg, fg_bounds = _trim_rgba_and_bounds(aligned_fg, alpha_thresh=8)
                    cf.write_rgba(fg_trim_out, trimmed_fg)
                    shot_prep["bgClean"] = str(bg_out)
                    shot_prep["fgCutout"] = str(fg_trim_out)
                    shot_prep["tightBounds"] = fg_bounds
                    shot_prep["sourcePlate"] = str(plate_p)
                    shot_prep["method"] = "clean_bg_with_overlay"
                    shot_prep["mlBackend"] = "paired_alpha"
                else:
                    fg_bbox = shot.get("fgBbox")
                    plate_w = int(opaque_match.get("width") or canvas_size[0])
                    plate_h = int(opaque_match.get("height") or canvas_size[1])
                    scaled_box = None
                    if fg_bbox and len(fg_bbox) == 4:
                        sx = plate_w / max(1.0, float(canvas_size[0]))
                        sy = plate_h / max(1.0, float(canvas_size[1]))
                        scaled_box = [
                            int(round(fg_bbox[0] * sx)),
                            int(round(fg_bbox[1] * sy)),
                            int(round(fg_bbox[2] * sx)),
                            int(round(fg_bbox[3] * sy)),
                        ]
                    sep_res = separate_plate_by_mask_or_saliency(
                        plate_p,
                        bg_out,
                        fg_trim_out,
                        fg_bbox=scaled_box,
                        dilate_px=14,
                    )
                    shot_prep["bgClean"] = sep_res["bgCleanFile"]
                    shot_prep["fgCutout"] = sep_res["fgFile"]
                    shot_prep["tightBounds"] = sep_res["tightBounds"]
                    shot_prep["sourcePlate"] = str(plate_p)
                    shot_prep["method"] = "saliency_grabcut_inpaint"
                    shot_prep["mlBackend"] = sep_res.get("mlBackend", "cv_fallback")
        elif opaque_match is not None:
            shot_prep["sourcePlate"] = str(opaque_match["path"])
            if alpha_match is not None:
                shot_prep["fgSource"] = str(alpha_match["path"])

        if alpha_match is not None:
            resolved_a = str(Path(alpha_match["path"]).resolve())
            if resolved_a in split_cache:
                shot_prep["fgParts"] = split_cache[resolved_a]["parts"]
                shot_prep["fgSplitMode"] = split_cache[resolved_a]["mode"]

        # The derived cutout can itself contain several moving parts even when no
        # supplied alpha sprite matched; split it with the same generic algorithm.
        derived_cut = shot_prep.get("fgCutout")
        if derived_cut and Path(derived_cut).is_file():
            resolved_cut = str(Path(derived_cut).resolve())
            if resolved_cut not in split_cache:
                cut_res = split_cutout_components(
                    Path(derived_cut),
                    splits_dir,
                    prefix=Path(derived_cut).stem,
                    min_area_frac=0.06,
                    max_parts=5,
                    gap_px=6,
                    split_tonal=True,
                    min_tonal_centroid_sep=0.14,
                )
                if cut_res["partCount"] >= 2:
                    split_cache[resolved_cut] = cut_res
            if resolved_cut in split_cache:
                shot_prep["fgParts"] = split_cache[resolved_cut]["parts"]
                shot_prep["fgSplitMode"] = split_cache[resolved_cut]["mode"]

        if same_shot_all:
            shot_prep["sameShotAssets"] = same_shot_all
        if rejected_fg:
            shot_prep["rejectedFg"] = rejected_fg
        if opaque_match is not None:
            hard_cut = False
            hard_cut_ratio = 0.0
            bg_res_detected = False
            bg_res_corr = 0.0

            fg_cut_p = Path(shot_prep["fgCutout"]) if shot_prep.get("fgCutout") else None
            bg_clean_p = Path(shot_prep["bgClean"]) if shot_prep.get("bgClean") else None
            if fg_cut_p is not None and fg_cut_p.is_file():
                fg_cut_rgba = cf.read_rgba(fg_cut_p)
                cut_diag = _measure_hard_border_cut(fg_cut_rgba, shot_prep.get("tightBounds"))
                hard_cut = bool(cut_diag["hardBorderCut"])
                hard_cut_ratio = float(cut_diag["hardBorderCutRatio"])

                if bg_clean_p is not None and bg_clean_p.is_file():
                    bg_clean_rgb = cf.read_rgba(bg_clean_p)[:, :, :3]
                    tb = shot_prep.get("tightBounds") or {}
                    cw = int(tb.get("canvasWidth") or bg_clean_rgb.shape[1])
                    ch = int(tb.get("canvasHeight") or bg_clean_rgb.shape[0])
                    bx, by = int(tb.get("x") or 0), int(tb.get("y") or 0)
                    bw_t, bh_t = int(tb.get("width") or fg_cut_rgba.shape[1]), int(tb.get("height") or fg_cut_rgba.shape[0])
                    alpha_canvas = np.zeros((ch, cw), dtype=np.uint8)
                    x1 = min(cw, bx + min(bw_t, fg_cut_rgba.shape[1]))
                    y1 = min(ch, by + min(bh_t, fg_cut_rgba.shape[0]))
                    if x1 > bx and y1 > by:
                        alpha_canvas[by:y1, bx:x1] = fg_cut_rgba[: y1 - by, : x1 - bx, 3]
                    ref_for_res = (
                        anchor_rgb
                        if (shot_prep.get("method") == "clean_bg_with_overlay" and anchor_rgb is not None)
                        else (_to_rgb_array(Path(shot_prep["sourcePlate"])) if shot_prep.get("method") != "clean_bg_with_overlay" else None)
                    )
                    if ref_for_res is not None:
                        res_diag = _measure_bg_residual(ref_for_res, bg_clean_rgb, alpha_canvas)
                        bg_res_detected = bool(res_diag["bgResidualDetected"])
                        bg_res_corr = float(res_diag["bgResidualCorr"])

            conf = "high" if (alpha_fit or opaque_vis_score >= 0.65) else ("medium" if opaque_vis_score >= 0.45 else "low")
            if bg_res_detected and hard_cut:
                conf = "low"
            elif bg_res_detected:
                conf = "low"
            elif hard_cut:
                conf = "medium" if conf == "high" else "low"

            shot_prep["quality"] = {
                "plateScore": round(float(opaque_vis_score), 3),
                "fgAnchorNcc": alpha_fit.get("anchorNcc") if alpha_fit else None,
                "fgPlateNcc": alpha_fit.get("plateNcc") if alpha_fit else None,
                "sameShotCount": len(same_shot_all),
                "hardBorderCut": hard_cut,
                "hardBorderCutRatio": hard_cut_ratio,
                "bgResidualDetected": bg_res_detected,
                "bgResidualCorr": bg_res_corr,
                "confidence": conf,
            }

        if shot_prep:
            per_shot[sid] = shot_prep

    return {
        "preparedDir": str(prep_dir),
        "splitAssets": {Path(k).name: {"mode": v["mode"], "partCount": v["partCount"], "parts": v["parts"]} for k, v in split_cache.items()},
        "perShot": per_shot,
        "mlStatus": _ml_status(),
    }


def _main() -> int:
    import argparse

    ap = argparse.ArgumentParser(description="Seedream post-processing and element-separation utilities.")
    sub = ap.add_subparsers(dest="cmd", required=True)
    p_sc = sub.add_parser("spot-cutout", help="Separate flat spot-color or dark-ink shapes + clean background.")
    p_sc.add_argument("--src", type=Path, required=True)
    p_sc.add_argument("--fg-out", type=Path, required=True)
    p_sc.add_argument("--bg-out", type=Path, default=None)
    p_sc.add_argument("--color", choices=["red", "blue", "dark_ink", "bright"], default="red")
    p_sc.add_argument("--feather", type=int, default=3)

    p_cb = sub.add_parser("clean-bg", help="Erase a foreground alpha sprite cleanly from an opaque plate via inpainting.")
    p_cb.add_argument("--plate", type=Path, required=True)
    p_cb.add_argument("--fg", type=Path, default=None, help="Optional foreground RGBA sprite; if omitted, uses saliency GrabCut.")
    p_cb.add_argument("--bg-out", type=Path, required=True)
    p_cb.add_argument("--fg-out", type=Path, default=None)
    p_cb.add_argument("--bbox", default="", help="Optional x0,y0,x1,y1 foreground bbox when --fg is omitted.")
    p_cb.add_argument("--dilate", type=int, default=14)

    p_sp = sub.add_parser("split-cutout", help="Split a multi-part transparent RGBA sprite into trimmed sub-parts.")
    p_sp.add_argument("--src", type=Path, required=True)
    p_sp.add_argument("--out-dir", type=Path, required=True)
    p_sp.add_argument("--prefix", default=None)
    p_sp.add_argument("--min-area-frac", type=float, default=0.02)
    p_sp.add_argument("--max-parts", type=int, default=5)
    p_sp.add_argument("--gap", type=int, default=4)
    p_sp.add_argument("--split-tonal", action="store_true")

    p_pad = sub.add_parser("pad-plate", help="Extend plate bounds safely (edge replication by default, no mirror seams).")
    p_pad.add_argument("--src", type=Path, required=True)
    p_pad.add_argument("--out", type=Path, required=True)
    p_pad.add_argument("--pad-x", type=int, default=120)
    p_pad.add_argument("--pad-y", type=int, default=90)
    p_pad.add_argument("--width", type=int, default=1280)
    p_pad.add_argument("--height", type=int, default=720)
    p_pad.add_argument("--mode", choices=["edge", "reflect"], default="edge")
    p_pad.add_argument("--halftone", type=float, default=0.0)
    p_pad.add_argument("--pitch", type=float, default=3.2)

    args = ap.parse_args()
    if args.cmd == "spot-cutout":
        res = extract_spot_color_cutout(
            args.src,
            args.fg_out,
            color_kind=args.color,
            bg_out_path=args.bg_out,
            feather=args.feather,
        )
        print(json.dumps(res, indent=2))
        return 0
    if args.cmd == "clean-bg":
        if args.fg is not None:
            res = extract_bg_from_fg_pair(args.plate, args.fg, args.bg_out, fg_out_path=args.fg_out, dilate_px=args.dilate)
        else:
            fg_out = args.fg_out or args.bg_out.with_name(f"{args.plate.stem}_fg_cutout.png")
            bbox = [int(v.strip()) for v in args.bbox.split(",")] if args.bbox.strip() else None
            res = separate_plate_by_mask_or_saliency(args.plate, args.bg_out, fg_out, fg_bbox=bbox, dilate_px=args.dilate)
        print(json.dumps(res, indent=2))
        return 0
    if args.cmd == "split-cutout":
        res = split_cutout_components(
            args.src,
            args.out_dir,
            prefix=args.prefix,
            min_area_frac=args.min_area_frac,
            max_parts=args.max_parts,
            gap_px=args.gap,
            split_tonal=args.split_tonal,
        )
        print(json.dumps(res, indent=2))
        return 0
    if args.cmd == "pad-plate":
        res = pad_plate_edges(
            args.src,
            args.out,
            pad_x=args.pad_x,
            pad_y=args.pad_y,
            canvas_size=(args.width, args.height),
            mode=args.mode,
            halftone=args.halftone,
            pitch=args.pitch,
        )
        print(json.dumps(res, indent=2))
        return 0
    return 1


if __name__ == "__main__":
    raise SystemExit(_main())
