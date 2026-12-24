#!/usr/bin/env python3
"""Reusable Stage-1/Stage-2 video-to-layer retargeting helpers and manifest gate.

Provides:
- Reference frame loading and automatic subtitle/watermark band masking
- Stage 1 cadence analysis: shot cuts, hold frames, invert strobes, hard snaps,
  tone guardrails, and clean keyframe extraction candidates
- Stage 2 hold-gated Lucas-Kanade/RANSAC trajectory tracking and single-anchor
  cutout-to-reference fitting (zero mid-clip jitter on held frames)
- Canonical reverse-scan JS `evalKeys` runtime snippet and pre-render manifest
  sanity validator
"""

from __future__ import annotations

import argparse
import json
import math
import sys
from pathlib import Path
from typing import Iterable

import cv2
import numpy as np
from PIL import Image
from scipy.optimize import minimize


DEFAULT_SUBTITLE_RATIO = 0.8125  # y >= 585 on 720p video
DEFAULT_WATERMARK_BOX = (310, 72)  # width, height of top corner streaming badge

# Motion plausibility envelope shared by the chained tracker, direct registration and the
# parametric curve fit. These are physical limits of what one animated plate can do between
# two frames of footage, not per-shot recipes: a single frame cannot zoom by 18% and a plate
# cannot travel across three frame widths without new content entering the frame.
SCALE_FLOOR = 0.35  # matches the coarse-to-fine template search floor
SCALE_CEIL = 3.60  # matches the coarse-to-fine template search ceiling
MAX_STEP_SCALE = 1.06  # largest accepted single-frame scale step in chained tracking
MAX_TOTAL_SCALE_SPAN = 4.5  # largest accepted end-to-end zoom ratio across one shot
MAX_OFFSET_FRAC = 1.0  # largest accepted pan offset as a fraction of frame width/height
MAX_RMS_FRAC = 0.10  # largest accepted parametric residual as a fraction of frame diagonal
EXTREME_SCALE_RATIO = 2.2  # |log scale| beyond this needs much stronger photometric evidence
# A whole-frame background plate that shrinks past this exposes canvas corners (bg_canvas_underflow).
BG_WHOLE_FRAME_SCALE_FLOOR = 0.55
BG_UNDERFLOW_MIN_MAD_DROP = 0.35  # identity MAD must genuinely collapse before a big BG shrink is trusted
BG_UNDERFLOW_MIN_OVERLAP = 0.55  # and most of the plate must still overlap the frame
# Burst timing: knots land on velocity onset / peak / settle so whip-pans keep their acceleration.
BURST_MIN_DELTA = 0.35  # blurred-luma delta below this is not a burst at all
BURST_PEAK_FRAC = 0.72  # a burst frame reaches this fraction of the shot's peak delta
BURST_MAX_KNOTS = 7  # hard cap on forced burst knots (endpoints included)
# Structure registration fallback. Grayscale MAD has no dynamic range on a dark silhouette, a flat
# monochrome close-up or an in-shot hue/exposure swing, so every candidate warp ties identity and
# the track degrades to 0px. Edge maps and the foreground-mask distance field keep the *geometry* of
# the plate through those photometric changes, so the same plate move can still be measured and then
# gated by the exact same envelope as any other candidate.
STRUCTURE_MIN_EDGE_FRAC = 0.0015  # supports with less edge coverage than this carry no geometry
STRUCTURE_MIN_CHANGE = 0.010  # mean |edge_t - edge_anchor| needed before structure motion is claimed
STRUCTURE_MIN_GAIN = 0.05  # NCC gain over identity required to adopt a structure-only warp
STRUCTURE_MIN_CORR = 0.22  # absolute NCC floor, so texture noise can never become camera motion
STRUCTURE_MAX_ROT = 25.0  # degrees; a similarity beyond this is a false match, not a plate move
STRUCTURE_EDGE_BLUR = 1.6  # sigma of the soft edge ridge map used by ECC
STRUCTURE_MAX_SEEDS = 16  # deduped contour hypotheses ranked per pair
STRUCTURE_ECC_SEEDS = 3  # hypotheses that get the (expensive) full-res ECC refinement
STRUCTURE_RANK_WIDTH = 220  # reduced width used to rank hypotheses before ECC


def load_video_frames(
    video_path: Path,
    start_frame: int = 0,
    count: int | None = None,
) -> tuple[list[np.ndarray], float]:
    """Decode RGB frames from *video_path* starting at *start_frame*."""
    capture = cv2.VideoCapture(str(video_path))
    if not capture.isOpened():
        raise RuntimeError(f"Could not open video: {video_path}")
    fps = float(capture.get(cv2.CAP_PROP_FPS) or 30.0)
    if start_frame > 0:
        capture.set(cv2.CAP_PROP_POS_FRAMES, start_frame)
    frames: list[np.ndarray] = []
    while True:
        if count is not None and len(frames) >= count:
            break
        ok, bgr = capture.read()
        if not ok:
            break
        frames.append(cv2.cvtColor(bgr, cv2.COLOR_BGR2RGB))
    capture.release()
    if not frames:
        raise RuntimeError(f"Decoded 0 frames from {video_path} (start={start_frame})")
    return frames, fps


def read_rgba(path: Path) -> np.ndarray:
    """CJK-path-safe RGBA reader."""
    data = np.fromfile(str(path), dtype=np.uint8)
    img = cv2.imdecode(data, cv2.IMREAD_UNCHANGED)
    if img is None:
        raise RuntimeError(f"Could not read image: {path}")
    if img.ndim == 2:
        return cv2.cvtColor(img, cv2.COLOR_GRAY2RGBA)
    if img.shape[2] == 3:
        return cv2.cvtColor(img, cv2.COLOR_BGR2RGBA)
    return cv2.cvtColor(img, cv2.COLOR_BGRA2RGBA)


def detect_subtitle_band(
    frames_rgb: list[np.ndarray],
    default_ratio: float = DEFAULT_SUBTITLE_RATIO,
) -> int:
    """Return vertical pixel cutoff `sub_y` above the bottom subtitle zone."""
    height = frames_rgb[0].shape[0]
    width = frames_rgb[0].shape[1]
    base_y = max(1, min(height, int(round(height * default_ratio))))
    if height < 120 or len(frames_rgb) < 4:
        return base_y

    # Look for persistent high-contrast small bright pixels in lower band
    strip_start = int(height * 0.78)
    bright_freq = np.zeros(height - strip_start, dtype=np.float32)
    step = max(1, len(frames_rgb) // 16)
    samples = frames_rgb[::step]
    for frame in samples:
        gray = cv2.cvtColor(frame[strip_start:, width // 5 : 4 * width // 5], cv2.COLOR_RGB2GRAY)
        edges = cv2.Canny(gray, 110, 220) > 0
        bright = gray > 205
        bright_freq += np.mean(edges | bright, axis=1).astype(np.float32)
    bright_freq /= float(len(samples))
    active = np.where((bright_freq > 0.02) & (bright_freq < 0.45))[0]
    if active.size:
        detected = strip_start + int(active.min()) - 6
        return max(int(height * 0.75), min(base_y, detected))
    return base_y


def _resolve_wm_box(w: int, h: int, wm_size: tuple[int, int]) -> tuple[int, int]:
    """Scale corner watermark bounds proportionally to resolution so small clips stay unmasked."""
    if wm_size == DEFAULT_WATERMARK_BOX:
        return (
            max(24, min(w // 3, int(round(w * DEFAULT_WATERMARK_BOX[0] / 1280.0)))),
            max(16, min(h // 6, int(round(h * DEFAULT_WATERMARK_BOX[1] / 720.0)))),
        )
    return (min(w // 2, wm_size[0]), min(h // 4, wm_size[1]))


def mask_ui_bands(
    frame_rgb: np.ndarray,
    sub_y: int,
    top_left_watermark: tuple[int, int] | None = DEFAULT_WATERMARK_BOX,
) -> np.ndarray:
    """Copy *frame_rgb* with subtitle and optional corner watermark regions zeroed."""
    out = frame_rgb.copy()
    h, w = out.shape[:2]
    if 0 < sub_y < h:
        out[sub_y:] = 0
    if top_left_watermark is not None:
        wm_w, wm_h = _resolve_wm_box(w, h, top_left_watermark)
        if wm_w < w and wm_h < h:
            out[:wm_h, :wm_w] = 0
    return out


def detect_watermark_box(
    frames_rgb: list[np.ndarray],
    wm_size: tuple[int, int] = DEFAULT_WATERMARK_BOX,
) -> tuple[str, tuple[int, int]] | None:
    """Detect persistent top-left or top-right corner streaming watermark across clips."""
    info = detect_watermark_info(frames_rgb, wm_size=wm_size)
    if info is None:
        return None
    return (info[0], info[1])


def detect_watermark_info(
    frames_rgb: list[np.ndarray],
    wm_size: tuple[int, int] = DEFAULT_WATERMARK_BOX,
) -> tuple[str, tuple[int, int], np.ndarray] | None:
    """Detect corner watermark side, bounds, and filled cross-shot badge mask."""
    if len(frames_rgb) < 4:
        return None
    h, w = frames_rgb[0].shape[:2]
    wm_w, wm_h = _resolve_wm_box(w, h, wm_size)
    step = max(1, len(frames_rgb) // 24)
    samples = frames_rgb[::step]
    best_corner = ""
    best_score = 0.0
    best_mask: np.ndarray | None = None
    for corner, x0, x1 in (
        ("top-left", 0, wm_w),
        ("top-right", max(0, w - wm_w), w),
    ):
        acc = np.zeros((wm_h, x1 - x0), dtype=np.float32)
        for fr in samples:
            patch = cv2.cvtColor(fr[:wm_h, x0:x1], cv2.COLOR_RGB2GRAY)
            edges = cv2.dilate((cv2.Canny(patch, 28, 90) > 0).astype(np.uint8), np.ones((3, 3), np.uint8))
            acc += edges.astype(np.float32)
        acc /= float(len(samples))
        persistent = (acc >= 0.35).astype(np.uint8)
        ratio = float(np.mean(persistent))
        if ratio > best_score:
            best_score = ratio
            best_corner = corner
            # Fill tight dilated rectangle around persistent glyphs so inpaint samples pure outer background
            ys, xs = np.nonzero(persistent)
            filled = np.zeros_like(persistent, dtype=np.uint8)
            if ys.size > 0:
                y0_t = max(0, int(ys.min()) - 8)
                y1_t = min(wm_h, int(ys.max()) + 10)
                x0_t = max(0, int(xs.min()) - 8)
                x1_t = min(x1 - x0, int(xs.max()) + 14)
                filled[y0_t:y1_t, x0_t:x1_t] = 255
            best_mask = filled
    if best_score >= 0.02 and best_mask is not None and best_mask.any():
        return (best_corner, (wm_w, wm_h), best_mask)
    return None


def clean_ui_frame(
    frames_rgb: list[np.ndarray],
    target_idx: int,
    sub_y: int,
    watermark: tuple[str, tuple[int, int]] | tuple[str, tuple[int, int], np.ndarray] | tuple[int, int] | None = ("top-left", DEFAULT_WATERMARK_BOX),
) -> np.ndarray:
    """Return a clean RGB copy of frames_rgb[target_idx] with subtitle & watermark pixels inpainted."""
    frame = frames_rgb[target_idx].copy()
    h, w = frame.shape[:2]
    mask = np.zeros((h, w), dtype=np.uint8)

    if 0 < sub_y < h:
        sub_patch = frame[sub_y:h]
        sub_gray = cv2.cvtColor(sub_patch, cv2.COLOR_RGB2GRAY)
        sub_sat = np.max(sub_patch, axis=2).astype(np.int16) - np.min(sub_patch, axis=2).astype(np.int16)
        # Bilingual subtitles exhibit bright high-contrast strokes or dark outlines inside center-lower band
        x_pad = max(16, int(w * 0.12))
        text_core = ((sub_gray > 192) & (sub_sat < 55))
        # Also detect dark outlined stroke glyphs over bright plates (edges inside subtitle band)
        edges = cv2.Canny(sub_gray, 110, 230) > 0
        stroke_dil = cv2.dilate((edges & text_core).astype(np.uint8) * 255, np.ones((7, 13), np.uint8))
        if len(frames_rgb) >= 3:
            stack = np.stack([cv2.cvtColor(fr[sub_y:h], cv2.COLOR_RGB2GRAY) for fr in frames_rgb[:: max(1, len(frames_rgb) // 8)]], axis=0)
            med = np.median(stack, axis=0).astype(np.float32)
            diff_med = np.abs(sub_gray.astype(np.float32) - med) > 22.0
            bright_txt = text_core & (diff_med | (cv2.dilate(edges.astype(np.uint8), np.ones((3, 3), np.uint8)) > 0))
        else:
            bright_txt = text_core & (cv2.dilate(edges.astype(np.uint8), np.ones((3, 3), np.uint8)) > 0)
        sub_mask = ((stroke_dil > 0) | bright_txt).astype(np.uint8) * 255
        sub_mask = cv2.dilate(sub_mask, cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (9, 9)))
        sub_mask[:, :x_pad] = 0
        sub_mask[:, max(x_pad, w - x_pad) :] = 0
        mask[sub_y:h] = np.maximum(mask[sub_y:h], sub_mask)

    if watermark is not None:
        persistent_mask: np.ndarray | None = None
        if len(watermark) == 3 and isinstance(watermark[0], str):
            corner, (wm_w, wm_h), persistent_mask = watermark  # type: ignore[misc]
        elif len(watermark) == 2 and isinstance(watermark[0], str):
            corner, (wm_w, wm_h) = watermark  # type: ignore[misc]
        else:
            corner, (wm_w, wm_h) = "top-left", watermark  # type: ignore[misc]
        wm_w = min(w, wm_w)
        wm_h = min(h, wm_h)
        if wm_w > 4 and wm_h > 4:
            x0, x1 = (0, wm_w) if corner == "top-left" else (max(0, w - wm_w), w)
            if persistent_mask is not None and persistent_mask.shape == (wm_h, x1 - x0):
                mask[:wm_h, x0:x1] = np.maximum(mask[:wm_h, x0:x1], persistent_mask)
            else:
                patch = frame[:wm_h, x0:x1]
                p_gray = cv2.cvtColor(patch, cv2.COLOR_RGB2GRAY)
                p_edges = cv2.Canny(p_gray, 75, 180) > 0
                wm_mask = cv2.dilate(p_edges.astype(np.uint8) * 255, cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (9, 9)))
                mask[:wm_h, x0:x1] = np.maximum(mask[:wm_h, x0:x1], wm_mask)

    if mask.any():
        bgr = cv2.cvtColor(frame, cv2.COLOR_RGB2BGR)
        inpainted = cv2.inpaint(bgr, mask, 5, cv2.INPAINT_TELEA)
        return cv2.cvtColor(inpainted, cv2.COLOR_BGR2RGB)
    return frame


def detect_shot_flash_beats(
    shot_frames_rgb: list[np.ndarray],
    sub_y: int,
) -> list[dict]:
    """Detect 1-3 frame white flashes, dark flashes, or invert strobes inside a shot."""
    n = len(shot_frames_rgb)
    if n < 3:
        return []
    crops = [f[:sub_y] for f in shot_frames_rgb]
    lumas = [float(np.mean(cv2.cvtColor(c, cv2.COLOR_RGB2GRAY))) for c in crops]
    order = sorted(range(n), key=lambda idx: lumas[idx])
    med_idx = order[n // 2]
    med_luma = lumas[med_idx]
    med_crop = crops[med_idx]

    def _nearest_baseline(idx: int) -> int:
        best_i = med_idx
        best_dist = abs(idx - med_idx)
        for off in range(1, min(6, n)):
            for cand in (idx + off, idx - off):
                if 0 <= cand < n and abs(lumas[cand] - med_luma) < 35.0:
                    if off < best_dist or best_i == med_idx:
                        return cand
        return best_i

    beats: list[dict] = []
    invert_frames: set[int] = set()
    for t in range(n):
        base_idx = _nearest_baseline(t)
        base_crop = crops[base_idx]
        base_luma = lumas[base_idx]
        if _is_invert_strobe(base_crop, crops[t], base_luma, lumas[t]) or _is_invert_strobe(
            med_crop, crops[t], med_luma, lumas[t]
        ):
            invert_frames.add(t)
            beats.append({"localFrame": t, "kind": "invert_strobe", "deltaLuma": round(lumas[t] - base_luma, 2)})

    for t in range(1, n):
        if t in invert_frames:
            continue
        if (t - 1) in invert_frames and abs(lumas[t] - med_luma) < 35.0:
            # Returning to baseline after an invert strobe is not a separate dark flash.
            continue
        dl = lumas[t] - lumas[t - 1]
        if _is_invert_strobe(crops[t - 1], crops[t], lumas[t - 1], lumas[t]):
            invert_frames.add(t)
            beats.append({"localFrame": t, "kind": "invert_strobe", "deltaLuma": round(dl, 2)})
        elif abs(dl) >= 42.0:
            if dl < 0 and (lumas[t - 1] - med_luma) >= 42.0 and abs(lumas[t] - med_luma) < 30.0:
                # Returning to baseline after a transient white flash.
                continue
            kind = "white_flash" if dl > 0 else "dark_flash"
            beats.append({"localFrame": t, "kind": kind, "deltaLuma": round(dl, 2)})
    beats.sort(key=lambda b: int(b["localFrame"]))
    return beats


def select_shot_pose_anchors(
    shot_frames_rgb: list[np.ndarray],
    sub_y: int,
    blur_maes: list[float] | None = None,
    flash_locals: set[int] | None = None,
    max_anchors: int = 3,
    corr_drop_threshold: float = 0.62,
) -> list[dict]:
    """Select the clearest primary frame plus significant intra-shot pose/state transitions."""
    n = len(shot_frames_rgb)
    if n == 0:
        return []
    flash_set = set(flash_locals or set())
    small = [cv2.resize(f[:sub_y], (160, 90), interpolation=cv2.INTER_AREA) for f in shot_frames_rgb]
    grays = [cv2.cvtColor(s, cv2.COLOR_RGB2GRAY).astype(np.float32) for s in small]
    means = [float(np.mean(g)) for g in grays]
    med_mean = float(np.median(means)) if means else 0.0

    # Treat extreme whiteouts/blackouts relative to the shot median as transient flashes, not primary poses
    non_flash = [
        t
        for t in range(n)
        if t not in flash_set and not (abs(means[t] - med_mean) > 55.0 and n >= 6)
    ]
    usable = non_flash or [t for t in range(n) if t not in flash_set] or list(range(n))

    def sharpness(t: int) -> float:
        g = grays[t]
        gx = cv2.Sobel(g, cv2.CV_32F, 1, 0, ksize=3)
        gy = cv2.Sobel(g, cv2.CV_32F, 0, 1, ksize=3)
        mb = blur_maes[t] if (blur_maes and t < len(blur_maes)) else 0.0
        # Slight bonus for informative contrast away from pure black/white fade extremes
        contrast_bonus = min(18.0, float(g.std()) * 0.25)
        return float(np.sqrt(gx * gx + gy * gy).mean()) + contrast_bonus - 2.0 * mb

    # Favor well-exposed early/mid frames for the primary base keyframe
    mid_cap = max(2, int(n * 0.7))
    early = [t for t in usable if t <= mid_cap] or usable
    primary = max(early, key=sharpness)
    anchors = [{"localFrame": int(primary), "role": "primary", "reason": "sharpest_base", "corrFromPrimary": 1.0}]

    if max_anchors <= 1 or n < 6:
        return anchors

    def _frame_corr(a_idx: int, b_idx: int) -> float:
        a = grays[a_idx].ravel()
        b = grays[b_idx].ravel()
        # Near-flat dark/bright frames are vulnerable to compression noise in Pearson r
        if a.std() < 12.0 or b.std() < 12.0:
            mae = float(np.mean(np.abs(a - b)))
            return max(0.0, 1.0 - mae / 48.0)
        return float(np.corrcoef(a, b)[0, 1])

    def _red_share(idx: int) -> float:
        s = small[idx].astype(np.int16)
        red = (s[..., 0] > 135) & ((s[..., 0] - np.maximum(s[..., 1], s[..., 2])) > 55)
        return float(np.mean(red))

    base_red = _red_share(primary)
    for t in usable:
        if len(anchors) >= max_anchors:
            break
        if any(abs(t - int(a["localFrame"])) < 4 for a in anchors):
            continue
        corr = _frame_corr(primary, t)
        mae_from_prev = min(float(np.mean(np.abs(grays[int(a["localFrame"])] - grays[t]))) for a in anchors)
        red_delta = abs(_red_share(t) - base_red)
        prev_corr = min(_frame_corr(int(a["localFrame"]), t) for a in anchors)
        if ((corr < corr_drop_threshold and prev_corr < corr_drop_threshold and mae_from_prev >= 14.0) or red_delta >= 0.11):
            win = [k for k in usable if abs(k - t) <= 2 and all(abs(k - int(a["localFrame"])) >= 4 for a in anchors)]
            best_k = max(win, key=sharpness) if win else t
            reason = "red_surge" if red_delta >= 0.11 else "pose_or_framing_shift"
            anchors.append(
                {
                    "localFrame": int(best_k),
                    "role": "pose_change",
                    "reason": reason,
                    "corrFromPrimary": round(_frame_corr(primary, best_k), 3),
                }
            )
    anchors.sort(key=lambda a: a["localFrame"])
    return anchors


def segment_shot_subbeats(
    shot_frames_rgb: list[np.ndarray],
    pose_anchors: list[dict[str, Any]],
    sub_y: int,
) -> list[dict[str, Any]]:
    """Assign each frame in a multi-anchor shot to contiguous persistent visual sub-segments."""
    n = len(shot_frames_rgb)
    if n == 0 or not pose_anchors:
        return []
    anchors_sorted = sorted(pose_anchors, key=lambda a: int(a["localFrame"]))
    if len(anchors_sorted) == 1:
        a0 = anchors_sorted[0]
        return [{
            "index": 0,
            "startLocal": 0,
            "endLocalExclusive": n,
            "anchorLocal": int(a0["localFrame"]),
            "role": a0.get("role", "primary"),
        }]

    small = [
        cv2.resize(cv2.cvtColor(f[:sub_y], cv2.COLOR_RGB2GRAY), (96, 54), interpolation=cv2.INTER_AREA).astype(np.float32)
        for f in shot_frames_rgb
    ]
    a_idxs = [int(a["localFrame"]) for a in anchors_sorted]
    # Enforce chronological partitioning via cut midpoint that minimizes summed L1 distance to respective anchors
    cuts = [0]
    for k in range(len(a_idxs) - 1):
        lo = a_idxs[k]
        hi = a_idxs[k + 1]
        best_split = hi
        best_cost = float("inf")
        for split in range(lo + 1, hi + 1):
            cost_l = sum(float(np.mean(np.abs(small[t] - small[lo]))) for t in range(lo, split))
            cost_r = sum(float(np.mean(np.abs(small[t] - small[hi]))) for t in range(split, hi + 1))
            tot = cost_l + cost_r
            if tot < best_cost:
                best_cost = tot
                best_split = split
        cuts.append(best_split)
    cuts.append(n)

    segments: list[dict[str, Any]] = []
    for idx, anc in enumerate(anchors_sorted):
        st, en = cuts[idx], cuts[idx + 1]
        if en > st:
            segments.append({
                "index": len(segments),
                "startLocal": int(st),
                "endLocalExclusive": int(en),
                "anchorLocal": int(anc["localFrame"]),
                "role": anc.get("role", "primary" if idx == 0 else "pose_change"),
            })
    return segments


def extract_channel_masks(frame_rgb: np.ndarray, sub_y: int | None = None) -> dict[str, np.ndarray]:
    """Extract luma, saturation, crimson red, paper-white, and deep-noir masks."""
    region = frame_rgb[:sub_y] if sub_y is not None and 0 < sub_y < frame_rgb.shape[0] else frame_rgb
    f = region.astype(np.int16)
    lum = (0.299 * f[..., 0] + 0.587 * f[..., 1] + 0.114 * f[..., 2]).astype(np.float32)
    mx = np.maximum(np.maximum(f[..., 0], f[..., 1]), f[..., 2]).astype(np.float32)
    mn = np.minimum(np.minimum(f[..., 0], f[..., 1]), f[..., 2]).astype(np.float32)
    sat = (mx - mn) / np.maximum(mx, 1.0)
    red = (f[..., 0] > 135) & ((f[..., 0] - np.maximum(f[..., 1], f[..., 2])) > 65)
    white = mn > 215
    black = (lum < 35) & ~red
    return {
        "lum": lum,
        "sat": sat,
        "red": red,
        "white": white,
        "black": black,
    }


def _blurred_mae(a_rgb: np.ndarray, b_rgb: np.ndarray, sigma: float = 2.5) -> float:
    a_blur = cv2.GaussianBlur(a_rgb.astype(np.float32), (0, 0), sigma)
    b_blur = cv2.GaussianBlur(b_rgb.astype(np.float32), (0, 0), sigma)
    return float(np.mean(np.abs(a_blur - b_blur)))


def _is_invert_strobe(prev_rgb: np.ndarray, curr_rgb: np.ndarray, prev_mean: float, curr_mean: float) -> bool:
    """Detect intentional RGB-negative invert strobe frames while ignoring flat white flashes and smears."""
    if abs(curr_mean - prev_mean) < 60.0:
        return False
    g0 = cv2.cvtColor(prev_rgb, cv2.COLOR_RGB2GRAY).astype(np.float32)
    g1 = cv2.cvtColor(curr_rgb, cv2.COLOR_RGB2GRAY).astype(np.float32)
    if float(g0.std()) < 5.0 or float(g1.std()) < 5.0:
        return False
    inv_g1 = 255.0 - g1
    mae_norm = float(np.mean(np.abs(g0 - g1)))
    mae_inv = float(np.mean(np.abs(g0 - inv_g1)))
    if mae_inv > 55.0 or mae_inv > 0.40 * max(1.0, mae_norm):
        return False
    corr = float(np.corrcoef(g0.ravel(), inv_g1.ravel())[0, 1])
    return corr > 0.02


def detect_shot_segments(
    frames_rgb: list[np.ndarray],
    sub_y: int,
    hist_cut_threshold: float = 0.36,
    blur_cut_threshold: float = 42.0,
    min_shot_len: int = 5,
) -> list[tuple[str, int, int]]:
    """Detect contiguous shot boundaries using histogram, spatial delta, and luma correlation."""
    n = len(frames_rgb)
    if n == 0:
        return []
    h0, w0 = frames_rgb[0].shape[:2]
    scale = min(1.0, 320.0 / max(1, w0))
    sw = max(48, int(round(w0 * scale)))
    sh = max(32, int(round(h0 * scale)))
    small_sub_y = max(1, min(sh, int(round(sub_y * sh / h0))))
    wm_scaled = (
        max(1, int(round(DEFAULT_WATERMARK_BOX[0] * sw / w0))),
        max(1, int(round(DEFAULT_WATERMARK_BOX[1] * sh / h0))),
    )
    hists = []
    grays = []
    means = []
    cropped_list = []
    for f in frames_rgb:
        sm = cv2.resize(f, (sw, sh), interpolation=cv2.INTER_AREA) if scale < 1.0 else f
        m = mask_ui_bands(sm, small_sub_y, wm_scaled)[:small_sub_y]
        cropped_list.append(m)
        hsv = cv2.cvtColor(m, cv2.COLOR_RGB2HSV)
        hist = cv2.calcHist([hsv], [0, 1], None, [16, 16], [0, 180, 0, 256])
        cv2.normalize(hist, hist)
        hists.append(hist)
        grays.append(cv2.cvtColor(m, cv2.COLOR_RGB2GRAY).astype(np.float32).ravel())
        means.append(float(np.mean(m)))

    cuts = [0]
    for t in range(1, n):
        if n - t < min_shot_len:
            continue
        if _is_invert_strobe(cropped_list[t - 1], cropped_list[t], means[t - 1], means[t]):
            if t - cuts[-1] >= min_shot_len:
                cuts.append(t)
            continue
        # Skip the return edge right after a 1-2 frame bright strobe flash
        if t - cuts[-1] <= 3 and abs(means[t] - means[t - 1]) > 55.0:
            continue
        hist_dist = float(cv2.compareHist(hists[t - 1], hists[t], cv2.HISTCMP_BHATTACHARYYA))
        b_mae = _blurred_mae(cropped_list[t - 1], cropped_list[t])
        g0, g1 = grays[t - 1], grays[t]
        corr = float(np.corrcoef(g0, g1)[0, 1]) if g0.std() > 2.0 and g1.std() > 2.0 else 0.0
        # Combine color histogram shift or moderate blur shift with structural decorrelation to separate real cuts from camera shakes/zooms
        is_cut = (
            b_mae >= blur_cut_threshold
            or (hist_dist >= hist_cut_threshold and b_mae >= 15.0 and corr < 0.60)
            or (b_mae >= 24.0 and corr < 0.50)
        )
        if is_cut and t - cuts[-1] >= min_shot_len:
            cuts.append(t)

    shots: list[tuple[str, int, int]] = []
    for idx, start in enumerate(cuts):
        end = (cuts[idx + 1] - 1) if idx + 1 < len(cuts) else (n - 1)
        shots.append((f"S{idx + 1:02d}", start, end))
    return shots


def _detect_fidelity_hold_frames(
    frames_rgb: list[np.ndarray],
    ref_hold_blur_threshold: float = 0.25,
    subtitle_ignore_ratio: float = 0.1875,
    min_hold_run: int = 2,
) -> set[int]:
    """Match `shot-fidelity.analyze_hold_fidelity` at 320x180 so Stage-1 holds agree 100% with QA."""
    count = len(frames_rgb)
    if count < 2 or frames_rgb[0].shape[0] < 240:
        return set()
    tw, th = 320, 180
    crop_h = max(1, int(round(th * (1.0 - subtitle_ignore_ratio))))
    prev = cv2.GaussianBlur(
        cv2.resize(frames_rgb[0], (tw, th), interpolation=cv2.INTER_AREA)[:crop_h].astype(np.float32),
        (0, 0),
        2.0,
    )
    maes = [0.0]
    for idx in range(1, count):
        curr = cv2.GaussianBlur(
            cv2.resize(frames_rgb[idx], (tw, th), interpolation=cv2.INTER_AREA)[:crop_h].astype(np.float32),
            (0, 0),
            2.0,
        )
        maes.append(float(np.mean(np.abs(curr - prev))))
        prev = curr

    def _runs(indices: list[int]) -> list[tuple[int, int]]:
        if not indices:
            return []
        res: list[tuple[int, int]] = []
        rs = re = indices[0]
        for idx in indices[1:]:
            if idx == re + 1:
                re = idx
            else:
                res.append((rs, re))
                rs = re = idx
        res.append((rs, re))
        return res

    cuts = [t for t in range(1, count) if maes[t] >= 42.0]
    starts = [0, *cuts]
    ends = [c - 1 for c in cuts] + [count - 1]
    held: set[int] = set()
    for s0, s1 in zip(starts, ends):
        if s1 <= s0:
            continue
        raw_holds = [t for t in range(s0 + 1, s1 + 1) if maes[t] < ref_hold_blur_threshold]
        raw_set = set(raw_holds)
        moves = [t for t in range(s0 + 1, s1 + 1) if t not in raw_set]
        hold_runs = _runs(raw_holds)
        move_runs = _runs(moves)
        max_move_run = max((me - ms + 1 for ms, me in move_runs), default=0)
        single_move_frac = sum(1 for ms, me in move_runs if ms == me) / max(1, len(move_runs))
        dup_ratio = len(raw_holds) / max(1, s1 - s0)
        is_all_static = len(moves) == 0
        is_stepped_on_2s = bool(hold_runs) and (
            max_move_run <= 1 or (single_move_frac >= 0.70 and dup_ratio >= 0.35)
        )
        for rs, re in hold_runs:
            run_len = re - rs + 1
            if is_all_static or is_stepped_on_2s or run_len >= max(1, int(min_hold_run)):
                held.update(range(rs, re + 1))
    return held


def analyze_reference_cadence(
    frames_rgb: list[np.ndarray],
    shots: list[tuple[str, int, int]] | None = None,
    sub_y: int | None = None,
    hold_blur_threshold: float = 0.25,
    hard_snap_threshold: float = 12.0,
    top_k_extracts: int = 5,
    min_hold_run: int = 2,
) -> dict:
    """Stage-1 reference analyzer: cadence, true holds vs pulldown duplicates, strobes, and tone guardrails."""
    n = len(frames_rgb)
    if n == 0:
        raise ValueError("frames_rgb must not be empty")

    if sub_y is None:
        sub_y = detect_subtitle_band(frames_rgb)

    if shots is None:
        shots = detect_shot_segments(frames_rgb, sub_y)

    fidelity_holds_global = _detect_fidelity_hold_frames(
        frames_rgb, ref_hold_blur_threshold=hold_blur_threshold, min_hold_run=min_hold_run
    )

    # Small working size for fast deterministic metrics
    h, w = frames_rgb[0].shape[:2]
    scale = min(1.0, 480.0 / max(1, w))
    sw, sh = max(64, int(round(w * scale))), max(36, int(round(h * scale)))
    small_sub_y = max(1, int(round(sub_y * sh / h)))
    wm_scaled = (
        max(1, int(round(DEFAULT_WATERMARK_BOX[0] * sw / w))),
        max(1, int(round(DEFAULT_WATERMARK_BOX[1] * sh / h))),
    )

    small_masked = []
    blur_maes = [0.0]
    raw_maes = [0.0]
    cut_starts = {s[1] for s in shots}
    invert_strobes = []

    for t, fr in enumerate(frames_rgb):
        sm = cv2.resize(fr, (sw, sh), interpolation=cv2.INTER_AREA)
        sm = mask_ui_bands(sm, small_sub_y, wm_scaled)
        small_masked.append(sm)
        if t > 0:
            prev = small_masked[t - 1][:small_sub_y]
            curr = sm[:small_sub_y]
            raw_maes.append(round(float(np.mean(np.abs(curr.astype(np.float32) - prev.astype(np.float32)))), 4))
            blur_maes.append(round(_blurred_mae(prev, curr, sigma=2.0), 4))
            if _is_invert_strobe(prev, curr, float(prev.mean()), float(curr.mean())):
                invert_strobes.append(t)

    strobe_set = set(invert_strobes)
    holds: list[int] = []
    pulldown_duplicates: list[int] = []

    eval_local: dict[str, list[int]] = {}
    hard_snaps: dict[str, list[int]] = {}
    tone_guardrails: dict[str, dict] = {}
    shot_summaries: list[dict] = []

    def _group_runs(indices: list[int]) -> list[tuple[int, int]]:
        if not indices:
            return []
        runs = []
        rs = re = indices[0]
        for idx in indices[1:]:
            if idx == re + 1:
                re = idx
            else:
                runs.append((rs, re))
                rs = re = idx
        runs.append((rs, re))
        return runs

    for shot_id, s0, s1 in shots:
        raw_shot_holds = [
            g
            for g in range(s0 + 1, s1 + 1)
            if blur_maes[g] < hold_blur_threshold and g not in cut_starts and g not in strobe_set
        ]
        raw_hold_set = set(raw_shot_holds)
        move_indices = [
            g for g in range(s0 + 1, s1 + 1) if g not in raw_hold_set and g not in strobe_set
        ]
        hold_runs = _group_runs(raw_shot_holds)
        move_runs = _group_runs(move_indices)

        total_deltas = max(1, s1 - s0)
        max_move_run = max((me - ms + 1 for ms, me in move_runs), default=0)
        single_move_frac = sum(1 for ms, me in move_runs if ms == me) / max(1, len(move_runs))
        dup_ratio = len(raw_shot_holds) / total_deltas

        # Distinguish genuine static/stepped-on-2s holds from 24->30 pulldown single-frame duplicates
        is_all_static = len(move_indices) == 0 and s1 > s0
        is_stepped_on_2s = bool(hold_runs) and (
            max_move_run <= 1 or (single_move_frac >= 0.70 and dup_ratio >= 0.35)
        )

        shot_true_holds: list[int] = []
        shot_pulldown: list[int] = []
        for rs, re in hold_runs:
            run_len = re - rs + 1
            if is_all_static or is_stepped_on_2s or run_len >= max(1, int(min_hold_run)):
                shot_true_holds.extend(range(rs, re + 1))
            else:
                shot_pulldown.extend(range(rs, re + 1))

        # Merge any exact shot-fidelity 320x180 holds inside this shot so hold-gate never surprises later.
        extra_fid = sorted(g for g in fidelity_holds_global if (s0 + 1) <= g <= s1 and g not in cut_starts and g not in strobe_set)
        if extra_fid:
            merged_set = set(shot_true_holds) | set(extra_fid)
            shot_true_holds = sorted(merged_set)
            shot_pulldown = [g for g in shot_pulldown if g not in merged_set]

        if is_all_static:
            shot_cadence = "static"
        elif is_stepped_on_2s:
            shot_cadence = "stepped_on_2s"
        elif shot_true_holds:
            shot_cadence = "stepped_pauses" if not shot_pulldown else "mixed_pauses_pulldown"
        elif shot_pulldown:
            shot_cadence = "smooth_pulldown"
        else:
            shot_cadence = "smooth"

        holds.extend(shot_true_holds)
        pulldown_duplicates.extend(shot_pulldown)
        shot_hold_set = set(shot_true_holds)

        steps = [0]
        snaps = []
        frame_scores = []

        lum_vals = []
        white_pcts = []
        black_pcts = []
        red_pcts = []

        for g in range(s0, s1 + 1):
            loc = g - s0
            if loc > 0 and g not in shot_hold_set:
                steps.append(loc)
            if loc > 0 and g not in cut_starts and blur_maes[g] >= hard_snap_threshold:
                snaps.append(loc)

            ch = extract_channel_masks(small_masked[g], small_sub_y)
            lum = ch["lum"]
            lum_vals.append(np.percentile(lum, [10, 50, 90]))
            white_pcts.append(float(np.mean(ch["white"])))
            black_pcts.append(float(np.mean(ch["black"])))
            red_pcts.append(float(np.mean(ch["red"])))

            gx = cv2.Sobel(lum, cv2.CV_32F, 1, 0, ksize=3)
            gy = cv2.Sobel(lum, cv2.CV_32F, 0, 1, ksize=3)
            sharp = float(np.sqrt(gx * gx + gy * gy).mean())
            # Favor crisp low-motion-blur frames with rich graphic silhouette
            score = blur_maes[g] - 0.15 * sharp
            frame_scores.append((score, loc, g))

        eval_local[shot_id] = steps
        hard_snaps[shot_id] = snaps

        p10, p50, p90 = np.mean(lum_vals, axis=0)
        w_pct = float(np.mean(white_pcts))
        b_pct = float(np.mean(black_pcts))
        r_pct = float(np.mean(red_pcts))

        if w_pct >= 0.20 and b_pct >= 0.22:
            rec_finish = "cel-noir"
        elif r_pct >= 0.14:
            rec_finish = "crimson-graphic"
        else:
            rec_finish = "balanced-halftone"

        tone_guardrails[shot_id] = {
            "lum_p10": round(float(p10), 1),
            "lum_p50": round(float(p50), 1),
            "lum_p90": round(float(p90), 1),
            "white_over_215_pct": round(w_pct * 100.0, 2),
            "black_under_35_pct": round(b_pct * 100.0, 2),
            "red_pct": round(r_pct * 100.0, 2),
            "recommended_finish": rec_finish,
        }

        frame_scores.sort(key=lambda item: item[0])
        shot_summaries.append(
            {
                "id": shot_id,
                "start": s0,
                "end": s1,
                "length": s1 - s0 + 1,
                "cadence": shot_cadence,
                "hold_count": len(shot_true_holds),
                "pulldown_count": len(shot_pulldown),
                "step_count": len(steps),
                "recommended_extract_local": [item[1] for item in frame_scores[:top_k_extracts]],
                "recommended_extract_global": [item[2] for item in frame_scores[:top_k_extracts]],
            }
        )

    hold_set = set(holds)
    even_moves = sum(1 for t in range(1, n) if t not in hold_set and t % 2 == 0)
    odd_moves = sum(1 for t in range(1, n) if t not in hold_set and t % 2 == 1)

    return {
        "frame_count": n,
        "width": w,
        "height": h,
        "sub_y": sub_y,
        "shots": shot_summaries,
        "cuts": [s[1] for s in shots],
        "holds": holds,
        "pulldown_duplicates": pulldown_duplicates,
        "invert_strobes": invert_strobes,
        "hard_snaps": hard_snaps,
        "eval_local": eval_local,
        "blur_mae": blur_maes,
        "raw_mae": raw_maes,
        "tone_guardrails": tone_guardrails,
        "step_parity": {
            "even_moves": even_moves,
            "odd_moves": odd_moves,
            "hold_frames": len(holds),
            "pulldown_frames": len(pulldown_duplicates),
        },
    }


def _suppress_small_reversals(values: list[float], eps: float) -> list[float]:
    """Remove sub-threshold opposing jitter along monotonic camera pushes/pans."""
    if len(values) < 3:
        return values
    net = values[-1] - values[0]
    if abs(net) < max(4.0, eps * 2.0):
        return values
    sign = 1.0 if net > 0 else -1.0
    out = [values[0]]
    for val in values[1:]:
        prev = out[-1]
        delta = val - prev
        # Clamp tiny backward optical-flow noise that fights the dominant trend
        if delta * sign < 0 and abs(delta) <= eps:
            out.append(prev)
        else:
            out.append(val)
    return out


def _has_periodic_halftone(gray: np.ndarray, mask_u8: np.ndarray | None = None) -> bool:
    """Detect elevated periodic high-frequency halftone/screentone dot energy via 2D FFT."""
    h, w = gray.shape[:2]
    if h < 24 or w < 24:
        return False
    if mask_u8 is not None:
        ys, xs = np.nonzero(mask_u8 > 127)
        if xs.size < 256:
            return False
        x0, x1 = int(xs.min()), int(xs.max()) + 1
        y0, y1 = int(ys.min()), int(ys.max()) + 1
    else:
        x0, y0, x1, y1 = 0, 0, w, h
    if x1 - x0 < 24 or y1 - y0 < 24:
        return False
    cx, cy = (x0 + x1) // 2, (y0 + y1) // 2
    cw = min(256, x1 - x0)
    ch = min(256, y1 - y0)
    px0 = max(x0, min(x1 - cw, cx - cw // 2))
    py0 = max(y0, min(y1 - ch, cy - ch // 2))
    patch = gray[py0 : py0 + ch, px0 : px0 + cw].astype(np.float32)

    hp = patch - cv2.GaussianBlur(patch, (0, 0), sigmaX=2.2, sigmaY=2.2)
    if float(np.std(hp)) < 3.5:
        return False
    hann = cv2.createHanningWindow((cw, ch), cv2.CV_32F)
    spec = np.abs(np.fft.fftshift(np.fft.fft2(hp * hann))) ** 2
    fy = np.arange(ch, dtype=np.float32)[:, None] - (ch * 0.5)
    fx = np.arange(cw, dtype=np.float32)[None, :] - (cw * 0.5)
    r = np.hypot(fx / max(1.0, cw), fy / max(1.0, ch))
    hf_mask = (r >= 0.10) & (r <= 0.48) & (np.abs(fx) > 2.5) & (np.abs(fy) > 2.5)
    hf_vals = spec[hf_mask]
    if hf_vals.size < 32:
        return False
    mean_hf = float(np.mean(hf_vals))
    if mean_hf <= 1e-6:
        return False
    peak_ratio = float(np.max(hf_vals)) / mean_hf
    top_k = np.sort(hf_vals)[-min(8, hf_vals.size):]
    top_ratio = float(np.mean(top_k)) / mean_hf
    return peak_ratio >= 45.0 and top_ratio >= 18.0


def _is_strobe_pair(gray_a: np.ndarray, gray_b: np.ndarray, sub_y: int) -> bool:
    """Return True when two adjacent frames have a flash, polarity invert, or hidden hard cut."""
    a_roi = gray_a[:sub_y] if sub_y > 0 else gray_a
    b_roi = gray_b[:sub_y] if sub_y > 0 else gray_b
    a_mean = float(np.mean(a_roi))
    b_mean = float(np.mean(b_roi))
    if abs(b_mean - a_mean) >= 45.0:
        return True
    a_f = a_roi.astype(np.float32).ravel()
    b_f = b_roi.astype(np.float32).ravel()
    if a_f.std() >= 5.0 and b_f.std() >= 5.0:
        corr = float(np.corrcoef(a_f, b_f)[0, 1])
        if corr < -0.20:
            return True
        b_mae = float(np.mean(np.abs(cv2.GaussianBlur(a_roi.astype(np.float32), (0, 0), 2.0) - cv2.GaussianBlur(b_roi.astype(np.float32), (0, 0), 2.0))))
        if b_mae >= 32.0 and corr < 0.32:
            return True
    return False


def _warp_patch_mad(
    gray_a: np.ndarray,
    gray_b: np.ndarray,
    ddx: float,
    ddy: float,
    dscale: float,
    drot_deg: float,
    cx: float,
    cy: float,
    eval_mask: np.ndarray | None = None,
) -> tuple[float, float, float]:
    """Compare identity MAD vs candidate warp MAD over valid overlap pixels inside eval_mask."""
    h, w = gray_a.shape[:2]
    rad = math.radians(drot_deg)
    ca = math.cos(rad) * dscale
    sa = math.sin(rad) * dscale
    M = np.array(
        [
            [ca, -sa, (1.0 - ca) * cx + sa * cy + ddx],
            [sa, ca, -sa * cx + (1.0 - ca) * cy + ddy],
        ],
        dtype=np.float32,
    )
    warped = cv2.warpAffine(gray_a, M, (w, h), flags=cv2.INTER_LINEAR, borderMode=cv2.BORDER_CONSTANT, borderValue=0)
    ones = np.full((h, w), 255, dtype=np.uint8)
    valid = cv2.warpAffine(ones, M, (w, h), flags=cv2.INTER_NEAREST) > 200
    if eval_mask is not None:
        m = eval_mask > 0
        # If tight cutout mask is tiny, dilate moderately to include silhouette edge gradient
        if 0 < int(m.sum()) < max(400, int(0.05 * h * w)):
            m = cv2.dilate((m.astype(np.uint8) * 255), np.ones((11, 11), dtype=np.uint8), iterations=1) > 0
        if m.any():
            valid &= m
            total_area = float(m.sum())
        else:
            total_area = float(h * w)
    else:
        total_area = float(h * w)

    ov_px = int(valid.sum())
    if ov_px < 64:
        return 1.0, 1.0, 0.0
    ga = gray_a[valid].astype(np.float32)
    gb = gray_b[valid].astype(np.float32)
    gw = warped[valid].astype(np.float32)
    id_mad = float(np.mean(np.abs(ga - gb)))
    warp_mad = float(np.mean(np.abs(gw - gb)))
    return id_mad, warp_mad, ov_px / max(1.0, total_area)


def _fit_conditioned_delta(
    pts0: np.ndarray,
    pts1: np.ndarray,
    inliers: np.ndarray | None,
    M: np.ndarray | None,
    cur_x: float,
    cur_y: float,
    span_w: float,
    span_h: float,
    max_trans: float = 48.0,
    max_rot: float = 3.0,
    scale_range: tuple[float, float] = (0.92, 1.08),
    min_inlier_frac: float = 0.50,
) -> tuple[float, float, float, float, np.ndarray, np.ndarray, np.ndarray]:
    """Compute well-conditioned translation + optional scale/rot without center-extrapolation spikes."""
    inlier_mask = (inliers.ravel() == 1) if (inliers is not None and len(inliers) == len(pts0)) else np.ones(len(pts0), dtype=bool)
    in0, in1 = pts0[inlier_mask], pts1[inlier_mask]
    out0, out1 = pts0[~inlier_mask], pts1[~inlier_mask]
    if len(in0) < 3:
        in0, in1 = pts0, pts1
    inlier_frac = float(len(in0)) / max(1.0, float(len(pts0)))

    diffs = in1 - in0
    med_dx = float(np.median(diffs[:, 0]))
    med_dy = float(np.median(diffs[:, 1]))
    ddx = float(np.clip(med_dx, -max_trans, max_trans))
    ddy = float(np.clip(med_dy, -max_trans, max_trans))
    dscale, drot = 1.0, 0.0

    if M is not None and len(in0) >= 12:
        sx = float(np.std(in0[:, 0]))
        sy = float(np.std(in0[:, 1]))
        mx = float(np.mean(in0[:, 0]))
        my = float(np.mean(in0[:, 1]))
        well_spread = sx >= 0.14 * max(1.0, span_w) and sy >= 0.12 * max(1.0, span_h)
        center_bracketed = abs(mx - cur_x) <= 0.25 * max(1.0, span_w) and abs(my - cur_y) <= 0.25 * max(1.0, span_h)
        if well_spread and center_bracketed:
            a, b, tx = float(M[0, 0]), float(M[0, 1]), float(M[0, 2])
            c, d, ty = float(M[1, 0]), float(M[1, 1]), float(M[1, 2])
            sc_cand = math.hypot(a, c)
            rot_cand = math.degrees(math.atan2(c, a))
            # A single-frame scale step outside the step band is a texture/aliasing artifact, not
            # a camera move; keeping the band tight stops 1.18^50 exponential drift in the chain.
            step_lo = max(float(scale_range[0]), 1.0 / MAX_STEP_SCALE)
            step_hi = min(float(scale_range[1]), MAX_STEP_SCALE)
            if step_lo <= sc_cand <= step_hi and abs(rot_cand) <= max_rot and inlier_frac >= min_inlier_frac:
                pred_aff = in0 @ np.array([[a, c], [b, d]], dtype=np.float32) + np.array([[tx, ty]], dtype=np.float32)
                aff_err = float(np.median(np.linalg.norm(pred_aff - in1, axis=1)))
                trans_err = float(np.median(np.linalg.norm((in0 + np.array([[med_dx, med_dy]], dtype=np.float32)) - in1, axis=1)))
                if aff_err < 0.80 * max(trans_err, 0.25) and (abs(sc_cand - 1.0) >= 0.004 or abs(rot_cand) >= 0.25):
                    nx = a * cur_x + b * cur_y + tx
                    ny = c * cur_x + d * cur_y + ty
                    if math.hypot(nx - cur_x - med_dx, ny - cur_y - med_dy) <= 18.0:
                        ddx = float(np.clip(nx - cur_x, -max_trans, max_trans))
                        ddy = float(np.clip(ny - cur_y, -max_trans, max_trans))
                        dscale = sc_cand
                        drot = rot_cand
    return ddx, ddy, dscale, drot, in0, out0, out1, float(np.clip(med_dx, -max_trans, max_trans)), float(np.clip(med_dy, -max_trans, max_trans))


def _estimate_affine_pair(
    gray_a: np.ndarray,
    gray_b: np.ndarray,
    roi_mask: np.ndarray | None,
    cur_x: float,
    cur_y: float,
    lk_params: dict,
    sub_y: int,
    max_corners: int = 180,
) -> tuple[float, float, float, float, np.ndarray, np.ndarray, np.ndarray]:
    """Estimate conditioned, photometrically verified delta around (cur_x, cur_y) plus outlier clusters."""
    empty = np.empty((0, 2), dtype=np.float32)
    if _is_strobe_pair(gray_a, gray_b, sub_y):
        return 0.0, 0.0, 1.0, 0.0, empty, empty, empty

    p0 = cv2.goodFeaturesToTrack(gray_a, maxCorners=max_corners, qualityLevel=0.02, minDistance=8, mask=roi_mask)
    if p0 is None or len(p0) < 6:
        return 0.0, 0.0, 1.0, 0.0, empty, empty, empty

    p1, st1, _ = cv2.calcOpticalFlowPyrLK(gray_a, gray_b, p0, None, **lk_params)
    if p1 is None or st1 is None:
        return 0.0, 0.0, 1.0, 0.0, empty, empty, empty

    p0_back, st2, _ = cv2.calcOpticalFlowPyrLK(gray_b, gray_a, p1, None, **lk_params)
    good = (st1.ravel() == 1) & (st2.ravel() == 1)
    if p0_back is not None:
        fb_err = np.linalg.norm(p0.reshape(-1, 2) - p0_back.reshape(-1, 2), axis=1)
        good &= fb_err < 1.5
    pts0 = p0.reshape(-1, 2)[good]
    pts1 = p1.reshape(-1, 2)[good]
    if len(pts0) < 4:
        return 0.0, 0.0, 1.0, 0.0, empty, empty, empty

    M, inliers = cv2.estimateAffinePartial2D(
        pts0,
        pts1,
        method=cv2.RANSAC,
        ransacReprojThreshold=2.2,
        maxIters=500,
    )
    h, w = gray_a.shape[:2]
    roi_h = min(h, max(1, int(sub_y)))
    ddx, ddy, dscale, drot, in0, out0, out1, med_dx, med_dy = _fit_conditioned_delta(
        pts0, pts1, inliers, M, cur_x, cur_y, float(w), float(roi_h)
    )

    # Photometric verification gate: reject motion hallucinations (blinks, dim flicker, halftone aliasing)
    # that do not actually reduce image MAD compared to staying still. A non-unit scale step must
    # additionally clear the affine-vs-translation residual test in `_fit_conditioned_delta`, so a
    # textureless patch can never creep the scale by a few tenths of a percent per frame.
    eval_sub = roi_mask[:roi_h] if (roi_mask is not None and roi_h > 0) else None
    if math.hypot(ddx, ddy) >= 1.5 or abs(dscale - 1.0) >= 0.008 or abs(drot) >= 0.35:
        a_roi, b_roi = gray_a[:roi_h], gray_b[:roi_h]
        id_mad, warp_mad, ov = _warp_patch_mad(a_roi, b_roi, ddx, ddy, dscale, drot, cur_x, cur_y, eval_sub)
        need_ratio = 0.965 if abs(dscale - 1.0) < 0.02 else 0.94
        if ov < 0.40 or warp_mad >= id_mad * need_ratio:
            if abs(dscale - 1.0) > 1e-4 or abs(drot) > 1e-3:
                id_t, warp_t, ov_t = _warp_patch_mad(a_roi, b_roi, med_dx, med_dy, 1.0, 0.0, cur_x, cur_y, eval_sub)
                if ov_t >= 0.40 and warp_t < id_t * 0.965:
                    return med_dx, med_dy, 1.0, 0.0, in0, out0, out1
            return 0.0, 0.0, 1.0, 0.0, in0, out0, out1

    return ddx, ddy, dscale, drot, in0, out0, out1


def _regularize_trajectory(
    traj: list[dict[str, Any]],
    hold_set: set[int],
    dampen_reversals: bool = True,
    reversal_eps_px: float = 2.5,
) -> None:
    """Remove transient 1-frame snap glitches and oscillatory halftone jitter while locking holds."""
    n = len(traj)
    if n < 3:
        return

    # 1. Remove single-frame ping-pong glitches (>= 12px jump immediately snapping >= 55% back)
    moving_indices = [i for i in range(1, n) if i not in hold_set]
    for pos in range(len(moving_indices) - 1):
        i = moving_indices[pos]
        j = moving_indices[pos + 1]
        dx1 = traj[i]["px"] - traj[i - 1]["px"]
        dy1 = traj[i]["py"] - traj[i - 1]["py"]
        dx2 = traj[j]["px"] - traj[j - 1]["px"]
        dy2 = traj[j]["py"] - traj[j - 1]["py"]
        mag1 = math.hypot(dx1, dy1)
        if mag1 >= 12.0 and (dx1 * dx2 + dy1 * dy2) <= -0.55 * (mag1 * mag1):
            # Collapse round-trip glitch cleanly across [i..j)
            net_dx = (traj[j]["px"] - traj[i - 1]["px"]) * 0.5
            net_dy = (traj[j]["py"] - traj[i - 1]["py"]) * 0.5
            for k in range(i, j):
                if k not in hold_set:
                    traj[k]["px"] = round(traj[i - 1]["px"] + net_dx, 3)
                    traj[k]["py"] = round(traj[i - 1]["py"] + net_dy, 3)
            # Re-lock holds inside [i..j)
            for k in range(i, n):
                if k in hold_set:
                    traj[k]["px"] = traj[k - 1]["px"]
                    traj[k]["py"] = traj[k - 1]["py"]

    # 2. Suppress anti-trend directional noise across monotonic pans/pushes
    if dampen_reversals and n >= 4:
        net_x = abs(traj[-1]["px"] - traj[0]["px"])
        net_y = abs(traj[-1]["py"] - traj[0]["py"])
        eps_x = max(reversal_eps_px, min(14.0, net_x * 0.14))
        eps_y = max(reversal_eps_px, min(14.0, net_y * 0.14))
        pxs = _suppress_small_reversals([row["px"] for row in traj], eps_x)
        pys = _suppress_small_reversals([row["py"] for row in traj], eps_y)
        rots = _suppress_small_reversals([row["rot"] for row in traj], 1.2)
        for idx, row in enumerate(traj):
            if idx > 0 and idx in hold_set:
                row["px"] = traj[idx - 1]["px"]
                row["py"] = traj[idx - 1]["py"]
                row["scale"] = traj[idx - 1]["scale"]
                row["rot"] = traj[idx - 1]["rot"]
            else:
                row["px"] = round(pxs[idx], 3)
                row["py"] = round(pys[idx], 3)
                row["rot"] = round(rots[idx], 3)

    # 3. Gentle [0.25, 0.5, 0.25] binomial velocity filter on contiguous moving runs (>= 4 frames)
    #    ONLY affects non-held steps; endpoints & held pauses remain strictly fixed.
    px_steps = [0.0] + [traj[t]["px"] - traj[t - 1]["px"] for t in range(1, n)]
    py_steps = [0.0] + [traj[t]["py"] - traj[t - 1]["py"] for t in range(1, n)]
    rot_steps = [0.0] + [traj[t]["rot"] - traj[t - 1]["rot"] for t in range(1, n)]
    run_start = None
    for t in range(1, n + 1):
        is_mov = (t < n) and (t not in hold_set) and bool(traj[t].get("moved"))
        if is_mov and run_start is None:
            run_start = t
        elif not is_mov and run_start is not None:
            run_end = t
            if run_end - run_start >= 4:
                sm_x = px_steps[run_start:run_end]
                sm_y = py_steps[run_start:run_end]
                sm_r = rot_steps[run_start:run_end]
                for idx in range(1, len(sm_x) - 1):
                    px_steps[run_start + idx] = 0.25 * sm_x[idx - 1] + 0.5 * sm_x[idx] + 0.25 * sm_x[idx + 1]
                    py_steps[run_start + idx] = 0.25 * sm_y[idx - 1] + 0.5 * sm_y[idx] + 0.25 * sm_y[idx + 1]
                    rot_steps[run_start + idx] = 0.25 * sm_r[idx - 1] + 0.5 * sm_r[idx] + 0.25 * sm_r[idx + 1]
            run_start = None

    cur_px, cur_py, cur_r = traj[0]["px"], traj[0]["py"], traj[0]["rot"]
    for t in range(1, n):
        if t in hold_set:
            traj[t]["px"] = traj[t - 1]["px"]
            traj[t]["py"] = traj[t - 1]["py"]
            traj[t]["rot"] = traj[t - 1]["rot"]
            cur_px, cur_py, cur_r = traj[t]["px"], traj[t]["py"], traj[t]["rot"]
        else:
            cur_px += px_steps[t]
            cur_py += py_steps[t]
            cur_r += rot_steps[t]
            traj[t]["px"] = round(cur_px, 3)
            traj[t]["py"] = round(cur_py, 3)
            traj[t]["rot"] = round(cur_r, 3)


def track_hold_gated_flow(
    frames_rgb: list[np.ndarray],
    holds: Iterable[int],
    seed_box: tuple[float, float, float, float] | None = None,
    sub_y: int | None = None,
    dampen_reversals: bool = True,
    reversal_eps_px: float = 2.5,
    mask_seq: list[np.ndarray] | None = None,
    anchor_local: int = 0,
    seed_mask: np.ndarray | None = None,
) -> list[dict]:
    """Track element (px, py, scale, rot) using photometrically gated flow strictly locked on holds.

    Args:
        frames_rgb: Shot-local RGB frames.
        holds: Shot-local frame indices that are held still (`dx=dy=dscale=drot=0`).
        seed_box: `(cx, cy, w, h)` in pixels at `anchor_local`. Defaults to full masked canvas.
        sub_y: Bottom subtitle cutoff row.
        mask_seq: Optional per-frame uint8 mask restricting tracked features (e.g. background minus cutout).
        anchor_local: Local index where offset is 0 (tracks forward and backward when > 0).
        seed_mask: Optional uint8 mask at `anchor_local` dynamically shifted with tracked `(px, py)`.
    """
    n = len(frames_rgb)
    if n == 0:
        return []
    h, w = frames_rgb[0].shape[:2]
    if sub_y is None:
        sub_y = detect_subtitle_band(frames_rgb)

    if seed_box is None:
        cx, cy, bw, bh = w * 0.5, sub_y * 0.5, float(w), float(sub_y)
    else:
        cx, cy, bw, bh = seed_box

    anchor_local = max(0, min(n - 1, int(anchor_local)))
    hold_set = set(holds)
    grays = [cv2.cvtColor(mask_ui_bands(f, sub_y), cv2.COLOR_RGB2GRAY) for f in frames_rgb]
    if _has_periodic_halftone(grays[anchor_local]):
        grays = [cv2.GaussianBlur(g, (0, 0), sigmaX=2.5, sigmaY=2.5) for g in grays]
    lk_params = dict(
        winSize=(21, 21),
        maxLevel=3,
        criteria=(cv2.TERM_CRITERIA_EPS | cv2.TERM_CRITERIA_COUNT, 30, 0.01),
    )

    def _build_mask(t_idx: int, px_c: float, py_c: float, sc_c: float) -> np.ndarray:
        if mask_seq is not None and 0 <= t_idx < len(mask_seq):
            m = mask_seq[t_idx].copy()
            if sub_y < h:
                m[sub_y:, :] = 0
            return m
        if seed_mask is not None:
            dx_m = px_c - cx
            dy_m = py_c - cy
            M_shift = np.array([[1.0, 0.0, dx_m], [0.0, 1.0, dy_m]], dtype=np.float32)
            m = cv2.warpAffine(seed_mask, M_shift, (w, h), flags=cv2.INTER_NEAREST, borderValue=0)
            if sub_y < h:
                m[sub_y:, :] = 0
            return m
        roi_mask = np.zeros((h, w), dtype=np.uint8)
        half_w = max(24.0, 0.55 * bw * sc_c)
        half_h = max(24.0, 0.55 * bh * sc_c)
        x0, x1 = max(0, int(px_c - half_w)), min(w, int(px_c + half_w))
        y0, y1 = max(0, int(py_c - half_h)), min(sub_y, int(py_c + half_h))
        if x1 > x0 and y1 > y0:
            roi_mask[y0:y1, x0:x1] = 255
        return roi_mask

    states: dict[int, tuple[float, float, float, float, bool]] = {
        anchor_local: (float(cx), float(cy), 1.0, 0.0, False)
    }

    # Track forward from anchor_local -> n-1
    cur_x, cur_y, cur_s, cur_r = float(cx), float(cy), 1.0, 0.0
    for t in range(anchor_local + 1, n):
        if t in hold_set:
            states[t] = (cur_x, cur_y, cur_s, cur_r, False)
            continue
        roi = _build_mask(t - 1, cur_x, cur_y, cur_s)
        ddx, ddy, dscale, drot, *_ = _estimate_affine_pair(grays[t - 1], grays[t], roi, cur_x, cur_y, lk_params, sub_y)
        cur_x += ddx
        cur_y += ddy
        cur_s = float(np.clip(cur_s * dscale, SCALE_FLOOR, SCALE_CEIL))
        cur_r += drot
        states[t] = (cur_x, cur_y, cur_s, cur_r, True)

    # Track backward from anchor_local -> 0 when anchor is mid-shot
    cur_x, cur_y, cur_s, cur_r = float(cx), float(cy), 1.0, 0.0
    for t in range(anchor_local - 1, -1, -1):
        if (t + 1) in hold_set:
            states[t] = (cur_x, cur_y, cur_s, cur_r, False)
            continue
        roi = _build_mask(t + 1, cur_x, cur_y, cur_s)
        ddx, ddy, dscale, drot, *_ = _estimate_affine_pair(grays[t + 1], grays[t], roi, cur_x, cur_y, lk_params, sub_y)
        cur_x += ddx
        cur_y += ddy
        cur_s = float(np.clip(cur_s * dscale, SCALE_FLOOR, SCALE_CEIL))
        cur_r += drot
        states[t] = (cur_x, cur_y, cur_s, cur_r, True)

    traj = [
        {
            "f": t,
            "px": round(states[t][0], 3),
            "py": round(states[t][1], 3),
            "scale": round(states[t][2], 4),
            "rot": round(states[t][3], 3),
            "moved": bool(states[t][4]),
            "ease": "hold",
        }
        for t in range(n)
    ]

    if dampen_reversals and len(traj) >= 4:
        _regularize_trajectory(traj, hold_set, dampen_reversals=True, reversal_eps_px=reversal_eps_px)

    return traj


def track_foreground_vs_background(
    frames_rgb: list[np.ndarray],
    holds: Iterable[int],
    sub_y: int | None = None,
) -> dict[str, Any]:
    """Detect independent foreground object motion vs dominant background camera flow."""
    n = len(frames_rgb)
    if n < 2:
        return {"hasIndependentFgMotion": False, "fgVsBgDeltaPx": 0.0, "fgBbox": None, "bgTraj": [], "fgTraj": []}
    h, w = frames_rgb[0].shape[:2]
    if sub_y is None:
        sub_y = detect_subtitle_band(frames_rgb)
    hold_set = set(holds)
    grays = [cv2.cvtColor(mask_ui_bands(f, sub_y), cv2.COLOR_RGB2GRAY) for f in frames_rgb]
    if _has_periodic_halftone(grays[0]):
        grays = [cv2.GaussianBlur(g, (0, 0), sigmaX=2.5, sigmaY=2.5) for g in grays]
    lk_params = dict(winSize=(21, 21), maxLevel=3, criteria=(cv2.TERM_CRITERIA_EPS | cv2.TERM_CRITERIA_COUNT, 30, 0.01))

    outlier_pts: list[np.ndarray] = []
    step_pairs: dict[int, tuple[np.ndarray, np.ndarray, float, float]] = {}
    full_mask = np.zeros((h, w), dtype=np.uint8)
    full_mask[:sub_y, :] = 255
    for t in range(1, n):
        if t in hold_set:
            continue
        bdx, bdy, _, _, _, out0, out1 = _estimate_affine_pair(grays[t - 1], grays[t], full_mask, w * 0.5, sub_y * 0.5, lk_params, sub_y)
        if len(out0) >= 3:
            # Exclude residual vectors identical to background motion
            rel_disps = np.linalg.norm((out1 - out0) - np.array([[bdx, bdy]], dtype=np.float32), axis=1)
            keep = rel_disps >= 2.0
            if keep.any():
                ko0 = out0[keep]
                ko1 = out1[keep]
                outlier_pts.append(ko0)
                step_pairs[t] = (ko0, ko1, bdx, bdy)

    fg_bbox: list[int] | None = None
    if outlier_pts:
        all_out = np.vstack(outlier_pts)
        # Compact quantile bbox so sporadic boundary noise doesn't swallow the whole canvas
        x0 = max(0, int(np.percentile(all_out[:, 0], 10)) - 20)
        x1 = min(w, int(np.percentile(all_out[:, 0], 90)) + 20)
        y0 = max(0, int(np.percentile(all_out[:, 1], 10)) - 20)
        y1 = min(sub_y, int(np.percentile(all_out[:, 1], 90)) + 20)
        if (x1 - x0) >= 20 and (y1 - y0) >= 20 and (x1 - x0) * (y1 - y0) <= 0.72 * w * sub_y:
            fg_bbox = [x0, y0, x1, y1]

    if fg_bbox is None:
        bg_traj = track_hold_gated_flow(frames_rgb, holds=hold_set, sub_y=sub_y)
        return {"hasIndependentFgMotion": False, "fgVsBgDeltaPx": 0.0, "fgBbox": None, "bgTraj": bg_traj, "fgTraj": bg_traj}

    x0, y0, x1, y1 = fg_bbox
    bg_mask = full_mask.copy()
    bg_mask[y0:y1, x0:x1] = 0
    bg_traj = track_hold_gated_flow(frames_rgb, holds=hold_set, sub_y=sub_y, mask_seq=[bg_mask] * n)

    # Track foreground strictly from RANSAC-rejected outlier clusters inside fg_bbox,
    # conditioned and photometrically verified so random speedlines/blinks never throw wild spikes
    fg_cx, fg_cy = (x0 + x1) * 0.5, (y0 + y1) * 0.5
    fg_w, fg_h = float(max(24, x1 - x0)), float(max(24, y1 - y0))
    fg_box_mask = np.zeros((sub_y, w), dtype=np.uint8)
    fg_box_mask[y0:y1, x0:x1] = 255
    fg_cur_x, fg_cur_y, fg_cur_s, fg_cur_r = fg_cx, fg_cy, 1.0, 0.0
    fg_traj = [{"f": 0, "px": round(fg_cur_x, 3), "py": round(fg_cur_y, 3), "scale": 1.0, "rot": 0.0, "moved": False, "ease": "hold"}]
    for t in range(1, n):
        moved = False
        if t not in hold_set and t in step_pairs:
            o0, o1, _, _ = step_pairs[t]
            dyn_hw = max(24.0, 0.65 * fg_w * fg_cur_s)
            dyn_hh = max(24.0, 0.65 * fg_h * fg_cur_s)
            dx0 = min(x0, max(0, int(round(fg_cur_x - dyn_hw))))
            dx1 = max(x1, min(w, int(round(fg_cur_x + dyn_hw))))
            dy0 = min(y0, max(0, int(round(fg_cur_y - dyn_hh))))
            dy1 = max(y1, min(sub_y, int(round(fg_cur_y + dyn_hh))))
            inside = (o0[:, 0] >= dx0) & (o0[:, 0] <= dx1) & (o0[:, 1] >= dy0) & (o0[:, 1] <= dy1)
            if int(inside.sum()) >= 3:
                io0, io1 = o0[inside], o1[inside]
                ddx, ddy, dsc, drt = 0.0, 0.0, 1.0, 0.0
                if len(io0) >= 4:
                    M_fg, inl_fg = cv2.estimateAffinePartial2D(io0, io1, method=cv2.RANSAC, ransacReprojThreshold=2.5, maxIters=300)
                    ddx, ddy, dsc, drt, _, _, _, med_fg_x, med_fg_y = _fit_conditioned_delta(
                        io0, io1, inl_fg, M_fg, fg_cur_x, fg_cur_y, fg_w, fg_h,
                        max_trans=42.0, max_rot=2.5, scale_range=(0.94, 1.06),
                    )
                else:
                    delta = np.median(io1 - io0, axis=0)
                    ddx = float(np.clip(delta[0], -42.0, 42.0))
                    ddy = float(np.clip(delta[1], -42.0, 42.0))
                    med_fg_x, med_fg_y = ddx, ddy

                # Photometric sanity check over dynamic foreground box
                if math.hypot(ddx, ddy) >= 2.0 or abs(dsc - 1.0) >= 0.01 or abs(drt) >= 0.4:
                    cur_box_mask = np.zeros((sub_y, w), dtype=np.uint8)
                    cx0 = max(0, int(round(fg_cur_x - 0.55 * fg_w * fg_cur_s)))
                    cx1 = min(w, int(round(fg_cur_x + 0.55 * fg_w * fg_cur_s)))
                    cy0 = max(0, int(round(fg_cur_y - 0.55 * fg_h * fg_cur_s)))
                    cy1 = min(sub_y, int(round(fg_cur_y + 0.55 * fg_h * fg_cur_s)))
                    if cx1 - cx0 >= 12 and cy1 - cy0 >= 12:
                        cur_box_mask[cy0:cy1, cx0:cx1] = 255
                    else:
                        cur_box_mask = fg_box_mask
                    id_f, warp_f, ov_f = _warp_patch_mad(
                        grays[t - 1][:sub_y], grays[t][:sub_y], ddx, ddy, dsc, drt, fg_cur_x, fg_cur_y, cur_box_mask
                    )
                    if ov_f < 0.35 or warp_f >= id_f * 0.975:
                        ddx, ddy, dsc, drt = med_fg_x, med_fg_y, 1.0, 0.0
                        id_t, warp_t, ov_t = _warp_patch_mad(
                            grays[t - 1][:sub_y], grays[t][:sub_y], ddx, ddy, 1.0, 0.0, fg_cur_x, fg_cur_y, cur_box_mask
                        )
                        if ov_t < 0.35 or warp_t >= id_t * 0.975:
                            ddx, ddy = 0.0, 0.0

                if abs(ddx) > 1e-3 or abs(ddy) > 1e-3 or abs(dsc - 1.0) > 1e-3 or abs(drt) > 1e-3:
                    fg_cur_x += ddx
                    fg_cur_y += ddy
                    fg_cur_s = float(np.clip(fg_cur_s * dsc, SCALE_FLOOR, SCALE_CEIL))
                    fg_cur_r += drt
                    moved = True
        fg_traj.append(
            {
                "f": t,
                "px": round(fg_cur_x, 3),
                "py": round(fg_cur_y, 3),
                "scale": round(fg_cur_s, 4),
                "rot": round(fg_cur_r, 3),
                "moved": moved,
                "ease": "hold",
            }
        )

    _regularize_trajectory(fg_traj, hold_set, dampen_reversals=True, reversal_eps_px=2.5)

    bg_dx = bg_traj[-1]["px"] - bg_traj[0]["px"]
    bg_dy = bg_traj[-1]["py"] - bg_traj[0]["py"]
    fg_dx = fg_traj[-1]["px"] - fg_traj[0]["px"]
    fg_dy = fg_traj[-1]["py"] - fg_traj[0]["py"]
    delta_px = round(math.hypot(fg_dx - bg_dx, fg_dy - bg_dy) + abs(fg_traj[-1]["scale"] - bg_traj[-1]["scale"]) * 150.0, 2)
    return {
        "hasIndependentFgMotion": bool(delta_px >= 6.0),
        "fgVsBgDeltaPx": delta_px,
        "fgBbox": fg_bbox,
        "bgTraj": bg_traj,
        "fgTraj": fg_traj,
    }


def solve_decomposed_layer_tracks(
    frames_rgb: list[np.ndarray],
    layers_summary: dict[str, Any],
    holds: Iterable[int],
    anchor_local: int = 0,
    sub_y: int | None = None,
    base_dir: Path | None = None,
) -> dict[str, Any]:
    """Solve independent per-layer tracks (bg vs separated fg alpha cutouts) aligned to resting pivots."""
    n = len(frames_rgb)
    if n == 0:
        return {"layers": []}
    h, w = frames_rgb[0].shape[:2]
    if sub_y is None:
        sub_y = detect_subtitle_band(frames_rgb)
    canvas_w = float(layers_summary.get("canvasWidth") or w)
    canvas_h = float(layers_summary.get("canvasHeight") or h)
    sx, sy = canvas_w / max(1, w), canvas_h / max(1, h)
    hold_set = set(holds)

    fg_union = np.zeros((h, w), dtype=np.uint8)
    layer_masks: dict[int, np.ndarray] = {}
    for entry in layers_summary.get("layers", []):
        z = int(entry.get("zIndex", 0))
        if z == 0:
            continue
        cfile = Path(entry["canvasFile"])
        if not cfile.is_file() and base_dir is not None and not cfile.is_absolute():
            cfile = base_dir / cfile
        if not cfile.is_file():
            continue
        rgba = read_rgba(cfile)
        alpha_bin = (rgba[:, :, 3] > 32).astype(np.uint8) * 255
        if alpha_bin.shape[:2] != (h, w):
            alpha_bin = cv2.resize(alpha_bin, (w, h), interpolation=cv2.INTER_NEAREST)
        dil = cv2.dilate(alpha_bin, np.ones((7, 7), dtype=np.uint8), iterations=1)
        layer_masks[z] = dil
        fg_union = np.maximum(fg_union, dil)

    bg_mask = np.zeros((h, w), dtype=np.uint8)
    bg_mask[:sub_y, :] = 255
    bg_mask[fg_union > 0] = 0
    if int((bg_mask > 0).sum()) < max(128, int(0.05 * w * sub_y)):
        bg_mask[:sub_y, :] = 255

    solved: list[dict[str, Any]] = []
    for entry in layers_summary.get("layers", []):
        z = int(entry.get("zIndex", 0))
        tb = entry.get("tightBounds") or {}
        if z == 0:
            traj = track_hold_gated_flow(
                frames_rgb,
                holds=hold_set,
                sub_y=sub_y,
                mask_seq=[bg_mask] * n,
                anchor_local=anchor_local,
            )
        else:
            cx_full = float(tb.get("cx", canvas_w * 0.5)) / max(1e-4, sx)
            cy_full = float(tb.get("cy", canvas_h * 0.5)) / max(1e-4, sy)
            bw_full = float(tb.get("width", canvas_w * 0.4)) / max(1e-4, sx)
            bh_full = float(tb.get("height", canvas_h * 0.4)) / max(1e-4, sy)
            m = layer_masks.get(z)
            traj = track_hold_gated_flow(
                frames_rgb,
                holds=hold_set,
                seed_box=(cx_full, cy_full, bw_full, bh_full),
                sub_y=sub_y,
                anchor_local=anchor_local,
                seed_mask=m,
            )

        sparse = build_adaptive_keyframes(traj, holds=hold_set)
        a_row = traj[max(0, min(n - 1, anchor_local))]
        kfs = []
        for row in sparse:
            dx = round((row["px"] - a_row["px"]) * sx, 2)
            dy = round((row["py"] - a_row["py"]) * sy, 2)
            sc = round(row["scale"] / max(1e-4, a_row["scale"]), 4)
            rot = round(row["rot"] - a_row["rot"], 3)
            kfs.append(
                {
                    "frame": int(row["f"]),
                    "values": {"offsetX": dx, "offsetY": dy, "scaleX": sc, "scaleY": sc, "rotation": rot},
                    "interpolation": row["ease"],
                }
            )
        solved.append(
            {
                "zIndex": z,
                "name": entry.get("name"),
                "role": "background" if z == 0 else "foreground",
                "trimFile": entry.get("trimFile"),
                "canvasFile": entry.get("canvasFile"),
                "tightBounds": tb,
                "keyframes": kfs,
            }
        )
    return {"anchorLocal": anchor_local, "layers": solved}


def detect_shot_effects(shot_frames_rgb: list[np.ndarray], sub_y: int) -> dict[str, Any]:
    """Detect point lens flares, mid-shot color ramps, whip-pan smears, and chromatic splits."""
    n = len(shot_frames_rgb)
    if n == 0:
        return {}
    h, w = shot_frames_rgb[0].shape[:2]
    roi_h = max(1, min(h, int(sub_y)))

    # 1. Color/luminance transition across shot quarters
    def _band_stats(rgb: np.ndarray) -> dict[str, float]:
        crop = rgb[:roi_h].astype(np.float32)
        lum = 0.299 * crop[:, :, 0] + 0.587 * crop[:, :, 1] + 0.114 * crop[:, :, 2]
        red_mask = (crop[:, :, 0] > 95.0) & (crop[:, :, 0] > crop[:, :, 1] * 1.5) & (crop[:, :, 0] > crop[:, :, 2] * 1.5)
        blue_mask = (crop[:, :, 2] > 75.0) & (crop[:, :, 2] > crop[:, :, 0] * 1.25)
        return {
            "meanLum": round(float(lum.mean()), 2),
            "redFrac": round(float(red_mask.mean()), 4),
            "blueFrac": round(float(blue_mask.mean()), 4),
            "meanRgb": [round(float(crop[:, :, c].mean()), 1) for c in range(3)],
        }

    st0 = _band_stats(shot_frames_rgb[0])
    st1 = _band_stats(shot_frames_rgb[min(n - 1, n // 2)])
    st2 = _band_stats(shot_frames_rgb[-1])
    color_transition = None
    if abs(st2["meanLum"] - st0["meanLum"]) >= 35.0 or abs(st2["redFrac"] - st0["redFrac"]) >= 0.20 or abs(st2["blueFrac"] - st0["blueFrac"]) >= 0.20:
        color_transition = {"start": st0, "mid": st1, "end": st2}

    # 2. Compact bright or saturated red point flares (eyes, star cores, burning jet engines)
    flare_samples: list[tuple[int, float, float]] = []
    for t in range(n):
        crop = shot_frames_rgb[t][:roi_h]
        lum = cv2.cvtColor(crop, cv2.COLOR_RGB2GRAY)
        hot = ((lum >= 242) | ((crop[:, :, 0] >= 210) & (crop[:, :, 1] < 90) & (crop[:, :, 2] < 90))).astype(np.uint8)
        frac = float(hot.mean())
        if 0.0002 <= frac <= 0.025:
            num, _, stats, cents = cv2.connectedComponentsWithStats(hot)
            best_area = 0
            best_c = None
            for cid in range(1, num):
                area = int(stats[cid, cv2.CC_STAT_AREA])
                if 6 <= area <= 0.015 * w * roi_h and area > best_area:
                    best_area = area
                    best_c = cents[cid]
            if best_c is not None:
                flare_samples.append((t, round(float(best_c[0]) / w, 4), round(float(best_c[1]) / h, 4)))

    point_flares = None
    if flare_samples:
        point_flares = {
            "onsetLocal": flare_samples[0][0],
            "lastLocal": flare_samples[-1][0],
            "medianOriginNorm": [
                round(float(np.median([x[1] for x in flare_samples])), 4),
                round(float(np.median([x[2] for x in flare_samples])), 4),
            ],
            "sampleCount": len(flare_samples),
        }

    # 3. Directional motion smear & RGB channel split score across sampled frames
    smear_frames: list[int] = []
    chroma_split_frames: list[int] = []
    step = max(1, n // 16)
    for t in range(0, n, step):
        crop = shot_frames_rgb[t][:roi_h].astype(np.float32)
        g = cv2.cvtColor(crop.astype(np.uint8), cv2.COLOR_RGB2GRAY).astype(np.float32)
        gx = float(np.mean(np.abs(cv2.Sobel(g, cv2.CV_32F, 1, 0, ksize=3))))
        gy = float(np.mean(np.abs(cv2.Sobel(g, cv2.CV_32F, 0, 1, ksize=3))))
        # Horizontal streak dominance (gy >> gx means long horizontal bars blurred vertically, strong horizontal streaks)
        if gy >= 8.0 and (gy / max(1.0, gx)) >= 1.85:
            smear_frames.append(t)
        # Spatial RGB aberration split: large shifted R vs B difference around edges
        rb_shift_diff = float(np.mean(np.abs(crop[:, 3:, 0] - crop[:, :-3, 2])))
        rb_same_diff = float(np.mean(np.abs(crop[:, :, 0] - crop[:, :, 2])))
        if rb_same_diff > 25.0 and rb_shift_diff + 1.5 < rb_same_diff:
            chroma_split_frames.append(t)

    return {
        "colorTransition": color_transition,
        "pointFlares": point_flares,
        "motionSmearFrames": smear_frames,
        "chromaticSplitFrames": chroma_split_frames,
    }


def fit_cutout_to_frame(
    cutout_rgba: np.ndarray,
    ref_rgb: np.ndarray,
    sub_y: int | None = None,
    scale_bounds: tuple[float, float] = (0.35, 2.2),
    rot_bounds: tuple[float, float] = (-20.0, 20.0),
    mask_mode: str = "alpha",
    work_width: int = 360,
) -> dict:
    """Fit an RGBA sprite once to a single reference frame using IoU + distance-transform loss."""
    ref_h, ref_w = ref_rgb.shape[:2]
    if sub_y is None:
        sub_y = detect_subtitle_band([ref_rgb])
    w_scale = min(1.0, work_width / float(ref_w))
    sw = max(64, int(round(ref_w * w_scale)))
    sh = max(36, int(round(ref_h * w_scale)))
    s_sub = max(1, int(round(sub_y * w_scale)))

    ref_small = cv2.resize(ref_rgb, (sw, sh), interpolation=cv2.INTER_AREA)
    ch = extract_channel_masks(ref_small, s_sub)
    if mask_mode == "crimson":
        target_mask = ch["red"].astype(np.float32)
    elif mask_mode == "bright":
        target_mask = (ch["lum"] > 125).astype(np.float32)
    else:
        # Union of non-black silhouette edges & distinct foreground luminance
        gray = cv2.cvtColor(ref_small[:s_sub], cv2.COLOR_RGB2GRAY)
        edges = (cv2.Canny(gray, 70, 170) > 0).astype(np.float32)
        fg = ((ch["lum"] > 70) | ch["red"]).astype(np.float32)
        target_mask = np.clip(fg + 0.5 * edges, 0.0, 1.0)

    target_full = np.zeros((sh, sw), dtype=np.float32)
    target_full[:s_sub] = target_mask
    dist_map = cv2.distanceTransform((target_full < 0.5).astype(np.uint8), cv2.DIST_L2, 3)

    spr_alpha = (cutout_rgba[:, :, 3] > 64).astype(np.uint8)
    ys, xs = np.nonzero(spr_alpha)
    if not xs.size:
        raise ValueError("Cutout alpha mask is completely empty")
    spr_small = cv2.resize(
        spr_alpha.astype(np.float32),
        (max(8, int(round(cutout_rgba.shape[1] * w_scale))), max(8, int(round(cutout_rgba.shape[0] * w_scale)))),
        interpolation=cv2.INTER_AREA,
    )
    sh_s, sw_s = spr_small.shape

    def loss(params: np.ndarray) -> float:
        px, py, sc, rot = params
        if not (scale_bounds[0] <= sc <= scale_bounds[1]) or not (rot_bounds[0] <= rot <= rot_bounds[1]):
            return 1e6
        if not (-0.2 * ref_w <= px <= 1.2 * ref_w and -0.2 * ref_h <= py <= 1.15 * ref_h):
            return 1e6
        ang = math.radians(rot)
        ca, sa = math.cos(ang) * sc, math.sin(ang) * sc
        cx_s, cy_s = sw_s * 0.5, sh_s * 0.5
        px_s, py_s = px * w_scale, py * w_scale
        M = np.array(
            [
                [ca, -sa, px_s - ca * cx_s + sa * cy_s],
                [sa, ca, py_s - sa * cx_s - ca * cy_s],
            ],
            dtype=np.float32,
        )
        warped = cv2.warpAffine(spr_small, M, (sw, sh), flags=cv2.INTER_LINEAR)
        w_bin = warped[:s_sub] > 0.35
        t_bin = target_full[:s_sub] > 0.35
        inter = float(np.sum(w_bin & t_bin))
        union = float(np.sum(w_bin | t_bin)) + 1e-6
        iou = inter / union
        dt_err = float(np.mean(dist_map[:s_sub][w_bin])) if w_bin.any() else 50.0
        return (1.0 - iou) + 0.015 * dt_err

    # Coarse grid search for robust initialization
    ty, tx = np.nonzero(target_full > 0.4)
    init_px = float(tx.mean() / w_scale) if tx.size else ref_w * 0.5
    init_py = float(ty.mean() / w_scale) if ty.size else sub_y * 0.5
    best_x = np.array([init_px, init_py, 0.5 * (scale_bounds[0] + scale_bounds[1]), 0.0], dtype=np.float64)
    best_loss = loss(best_x)
    for sc_try in np.linspace(scale_bounds[0], scale_bounds[1], 5):
        for dx_try in (-0.12 * ref_w, 0.0, 0.12 * ref_w):
            cand = np.array([init_px + dx_try, init_py, sc_try, 0.0], dtype=np.float64)
            val = loss(cand)
            if val < best_loss:
                best_loss = val
                best_x = cand

    res = minimize(loss, best_x, method="Powell", options={"maxiter": 140, "ftol": 1e-4})
    px, py, sc, rot = [float(v) for v in res.x]
    return {
        "px": round(px, 3),
        "py": round(py, 3),
        "scale": round(sc, 4),
        "rot": round(rot, 3),
        "score": round(float(res.fun), 4),
    }


def measure_foreground_occlusion(
    frames_rgb: list[np.ndarray],
    boxes: list[tuple[float, float, float, float]],
    sub_y: int,
    right_column_x_ratio: float = 0.78,
) -> dict:
    """Measure crimson occlusion inside tracked boxes and right-edge wall eruption."""
    rows = []
    for idx, frame in enumerate(frames_rgb):
        ch = extract_channel_masks(frame, sub_y)
        red = ch["red"]
        cx, cy, bw, bh = boxes[idx]
        x0 = max(0, int(cx - 0.5 * bw))
        x1 = min(red.shape[1], int(cx + 0.5 * bw))
        y0 = max(0, int(cy - 0.5 * bh))
        y1 = min(red.shape[0], int(cy + 0.5 * bh))
        inside = float(np.mean(red[y0:y1, x0:x1])) if x1 > x0 and y1 > y0 else 0.0
        col_x = int(red.shape[1] * right_column_x_ratio)
        col_occ = float(np.mean(red[:, col_x:]))
        rows.append({"local": idx, "red_in_box": round(inside, 4), "right_col_red": round(col_occ, 4)})
    peak_col = max((r["right_col_red"] for r in rows), default=0.0)
    erupt_frame = next(
        (r["local"] for r in rows if r["right_col_red"] > max(0.18, 0.55 * peak_col)),
        0,
    )
    return {
        "per_frame": rows,
        "peak_right_col_red": round(peak_col, 4),
        "erupt_frame": int(erupt_frame),
    }


def build_sparse_keyframes(
    track: list[dict],
    fields: tuple[str, ...] = ("px", "py", "scale", "rot"),
    eps: float = 1e-3,
) -> list[dict]:
    """Emit minimal `'hold'` keyframes only at transition frames where values change."""
    if not track:
        return []
    keys = []
    last_row: dict | None = None
    for row in track:
        if last_row is None or any(abs(float(row[k]) - float(last_row[k])) > eps for k in fields if k in row):
            item = {"f": int(row["f"]), "ease": "hold"}
            for k in fields:
                if k in row:
                    item[k] = row[k]
            keys.append(item)
            last_row = item
    return keys


def _rdp_simplify_run(rows: list[dict], fields: tuple[str, ...], tols: dict[str, float]) -> list[int]:
    """Select simplified indices [0 .. len(rows)-1] preserving trajectory within tolerance."""
    m = len(rows)
    if m <= 2:
        return list(range(m))
    f0, f1 = float(rows[0]["f"]), float(rows[-1]["f"])
    span = max(1.0, f1 - f0)
    worst_i = -1
    worst_norm = 0.0
    for idx in range(1, m - 1):
        u = (float(rows[idx]["f"]) - f0) / span
        for k in fields:
            if k not in rows[0] or k not in rows[-1]:
                continue
            pred = float(rows[0][k]) + (float(rows[-1][k]) - float(rows[0][k])) * u
            err = abs(float(rows[idx][k]) - pred) / max(1e-6, tols.get(k, 0.6))
            if err > worst_norm:
                worst_norm = err
                worst_i = idx
    if worst_norm > 1.0 and worst_i > 0:
        left = _rdp_simplify_run(rows[: worst_i + 1], fields, tols)
        right = [worst_i + r for r in _rdp_simplify_run(rows[worst_i:], fields, tols)]
        return left[:-1] + right
    return [0, m - 1]


def build_adaptive_keyframes(
    track: list[dict],
    holds: Iterable[int] = (),
    fields: tuple[str, ...] = ("px", "py", "scale", "rot"),
    eps: float = 1e-3,
) -> list[dict]:
    """Emit `'linear'` keys on contiguous non-held motion runs and `'hold'` on held pauses."""
    if not track:
        return []
    hold_set = {int(h) for h in holds}
    tols = {"px": 0.65, "py": 0.65, "scale": 0.004, "rot": 0.25}
    n = len(track)

    def _same(a: dict, b: dict) -> bool:
        return all(abs(float(a.get(k, 0.0)) - float(b.get(k, 0.0))) <= eps for k in fields)

    def _make_key(row: dict, ease: str) -> dict:
        item = {"f": int(row["f"]), "ease": ease}
        for k in fields:
            if k in row:
                item[k] = row[k]
        return item

    # Detect contiguous moving runs where step deltas occur on >=3 consecutive non-held frames
    is_moving = [False] * n
    for t in range(1, n):
        if t not in hold_set and not _same(track[t], track[t - 1]):
            is_moving[t] = True

    smooth_runs: list[tuple[int, int]] = []
    t = 1
    while t < n:
        if is_moving[t]:
            s = t
            while t < n and is_moving[t]:
                t += 1
            e = t - 1
            if e - s + 1 >= 3:
                # Start linear glide cleanly from previous resting frame (s - 1) -> ends with hold at e
                smooth_runs.append((s - 1, e))
        else:
            t += 1

    smooth_map: dict[int, str] = {}
    keep_frames: set[int] = {0}
    in_smooth = [False] * n
    for rs, re in smooth_runs:
        for k in range(rs, re + 1):
            in_smooth[k] = True
        sub = track[rs : re + 1]
        picked = _rdp_simplify_run(sub, fields, tols)
        for p_idx in picked[:-1]:
            f_idx = rs + p_idx
            keep_frames.add(f_idx)
            smooth_map[f_idx] = "linear"
        keep_frames.add(re)
        smooth_map[re] = "hold"

    keys: list[dict] = []
    last_emitted: dict | None = None
    for idx in range(n):
        row = track[idx]
        if idx in keep_frames:
            ease = smooth_map.get(idx, "hold")
            key = _make_key(row, ease)
            if last_emitted is not None and int(last_emitted["f"]) == int(key["f"]):
                last_emitted.update(key)
            else:
                keys.append(key)
                last_emitted = key
        elif not in_smooth[idx] and idx not in hold_set:
            if last_emitted is None or not _same(row, last_emitted):
                key = _make_key(row, "hold")
                keys.append(key)
                last_emitted = key
    return keys


def measure_track_smoothness(track: list[dict]) -> dict[str, Any]:
    """Measure max step jump, direction reversals, and rotation spike risk for a trajectory."""
    if len(track) < 2:
        return {"maxStepPx": 0.0, "reversalsX": 0, "reversalsY": 0, "maxRotStepDeg": 0.0, "netDispPx": 0.0}
    dxs = [float(track[i]["px"]) - float(track[i - 1]["px"]) for i in range(1, len(track))]
    dys = [float(track[i]["py"]) - float(track[i - 1]["py"]) for i in range(1, len(track))]
    dro = [abs(float(track[i]["rot"]) - float(track[i - 1]["rot"])) for i in range(1, len(track))]
    mov_x = [d for d in dxs if abs(d) >= 1.5]
    mov_y = [d for d in dys if abs(d) >= 1.5]
    rev_x = sum(1 for i in range(1, len(mov_x)) if mov_x[i] * mov_x[i - 1] < 0)
    rev_y = sum(1 for i in range(1, len(mov_y)) if mov_y[i] * mov_y[i - 1] < 0)
    net = math.hypot(float(track[-1]["px"]) - float(track[0]["px"]), float(track[-1]["py"]) - float(track[0]["py"]))
    return {
        "maxStepPx": round(max(math.hypot(dx, dy) for dx, dy in zip(dxs, dys)), 2),
        "reversalsX": rev_x,
        "reversalsY": rev_y,
        "maxRotStepDeg": round(max(dro), 2),
        "netDispPx": round(net, 2),
    }


def eval_parametric_keyframes(keys: list[dict], frame_count: int) -> list[dict]:
    """Evaluate parametric `{f, ease, offsetX, offsetY, scale, rot}` keyframes over `0..frame_count-1`."""
    if frame_count <= 0:
        return []
    if not keys:
        return [
            {"f": t, "offsetX": 0.0, "offsetY": 0.0, "scale": 1.0, "rot": 0.0}
            for t in range(frame_count)
        ]
    ordered = sorted(keys, key=lambda k: int(k["f"]))
    out: list[dict] = []
    for f in range(frame_count):
        if f <= int(ordered[0]["f"]):
            k = ordered[0]
            out.append({
                "f": f,
                "offsetX": round(float(k.get("offsetX", 0.0)), 3),
                "offsetY": round(float(k.get("offsetY", 0.0)), 3),
                "scale": round(float(k.get("scale", 1.0)), 5),
                "rot": round(float(k.get("rot", 0.0)), 3),
            })
            continue
        last = ordered[-1]
        if f >= int(last["f"]):
            out.append({
                "f": f,
                "offsetX": round(float(last.get("offsetX", 0.0)), 3),
                "offsetY": round(float(last.get("offsetY", 0.0)), 3),
                "scale": round(float(last.get("scale", 1.0)), 5),
                "rot": round(float(last.get("rot", 0.0)), 3),
            })
            continue
        k0 = ordered[0]
        k1 = ordered[-1]
        for idx in range(len(ordered) - 1, -1, -1):
            if int(ordered[idx]["f"]) <= f:
                k0 = ordered[idx]
                k1 = ordered[min(len(ordered) - 1, idx + 1)]
                break
        ease = str(k0.get("ease", "linear"))
        f0 = int(k0["f"])
        f1 = int(k1["f"])
        if ease == "hold" or f1 <= f0:
            amt = 0.0
        else:
            u = max(0.0, min(1.0, (f - f0) / float(f1 - f0)))
            amt = (u * u * (3.0 - 2.0 * u)) if ease == "smooth" else u
        ox = float(k0.get("offsetX", 0.0)) + (float(k1.get("offsetX", 0.0)) - float(k0.get("offsetX", 0.0))) * amt
        oy = float(k0.get("offsetY", 0.0)) + (float(k1.get("offsetY", 0.0)) - float(k0.get("offsetY", 0.0))) * amt
        sc = float(k0.get("scale", 1.0)) + (float(k1.get("scale", 1.0)) - float(k0.get("scale", 1.0))) * amt
        rt = float(k0.get("rot", 0.0)) + (float(k1.get("rot", 0.0)) - float(k0.get("rot", 0.0))) * amt
        out.append({
            "f": f,
            "offsetX": round(ox, 3),
            "offsetY": round(oy, 3),
            "scale": round(sc, 5),
            "rot": round(rt, 3),
        })
    return out


def _photometric_warp_mad(
    blur_src: np.ndarray,
    blur_dst: np.ndarray,
    mask_src_u8: np.ndarray,
    mask_dst_bool: np.ndarray,
    dx: float,
    dy: float,
    scale: float = 1.0,
    rot_deg: float = 0.0,
    min_overlap_frac: float = 0.40,
    same_support_id: bool = False,
) -> tuple[float, float, float]:
    """Compare identity MAD vs candidate warp MAD over valid pixels (exposure-ramp aware)."""
    h, w = blur_src.shape[:2]
    cx, cy = w * 0.5, h * 0.5
    M = cv2.getRotationMatrix2D((cx, cy), -float(rot_deg), float(scale))
    M[0, 2] += float(dx)
    M[1, 2] += float(dy)
    warped_src = cv2.warpAffine(
        blur_src, M, (w, h), flags=cv2.INTER_LINEAR, borderMode=cv2.BORDER_REPLICATE
    )
    warped_mask = cv2.warpAffine(
        mask_src_u8, M, (w, h), flags=cv2.INTER_NEAREST, borderMode=cv2.BORDER_CONSTANT, borderValue=0
    )
    overlap_w = (warped_mask > 127) & mask_dst_bool
    src_area = max(1, int(np.count_nonzero(mask_src_u8 > 127)))
    expected_area = max(1.0, float(src_area) * min(1.0, float(scale) * float(scale)))
    ov_area = int(np.count_nonzero(overlap_w))
    ov_frac = ov_area / expected_area
    if ov_area < 80 or ov_frac < min_overlap_frac:
        return 1e9, 1e9, ov_frac
    w_vals = warped_src[overlap_w]
    d_vals = blur_dst[overlap_w]
    overlap_id = overlap_w if same_support_id else ((mask_src_u8 > 127) & mask_dst_bool)
    s_id = blur_src[overlap_id] if np.any(overlap_id) else None
    d_id = blur_dst[overlap_id] if np.any(overlap_id) else None
    mad_warp = float(np.mean(np.abs(w_vals - d_vals)))
    mad_id = float(np.mean(np.abs(s_id - d_id))) if s_id is not None else 1e9

    # When lighting fades/brightens monotonically between frames, normalize patch DC/gain so true motion aligns.
    if s_id is not None and (abs(float(np.mean(w_vals)) - float(np.mean(d_vals))) >= 5.0 or mad_warp > 14.0):
        std_w, std_d = float(np.std(w_vals)), float(np.std(d_vals))
        std_si, std_di = float(np.std(s_id)), float(np.std(d_id))
        if std_w >= 4.0 and std_d >= 4.0 and std_si >= 4.0 and std_di >= 4.0:
            nw = (w_vals - float(np.mean(w_vals))) / std_w
            nd = (d_vals - float(np.mean(d_vals))) / std_d
            nsi = (s_id - float(np.mean(s_id))) / std_si
            ndi = (d_id - float(np.mean(d_id))) / std_di
            zn_warp = float(np.mean(np.abs(nw - nd))) * std_d
            zn_id = float(np.mean(np.abs(nsi - ndi))) * std_di
            if zn_id > 0.0 and zn_warp < zn_id * 0.92:
                mad_warp = min(mad_warp, zn_warp)
                mad_id = min(mad_id, zn_id) if zn_id > zn_warp else zn_id
    return mad_warp, mad_id, ov_frac


def _subpixel_match_peak(res: np.ndarray, max_loc: tuple[int, int]) -> tuple[float, float]:
    """Refine discrete cv2.matchTemplate peak via 1D quadratic interpolation."""
    mx, my = float(max_loc[0]), float(max_loc[1])
    rh_res, rw_res = res.shape[:2]
    if 0 < max_loc[0] < rw_res - 1:
        denom = float(res[max_loc[1], max_loc[0] - 1] - 2.0 * res[max_loc[1], max_loc[0]] + res[max_loc[1], max_loc[0] + 1])
        if abs(denom) > 1e-6:
            mx += max(-0.5, min(0.5, 0.5 * float(res[max_loc[1], max_loc[0] - 1] - res[max_loc[1], max_loc[0] + 1]) / denom))
    if 0 < max_loc[1] < rh_res - 1:
        denom = float(res[max_loc[1] - 1, max_loc[0]] - 2.0 * res[max_loc[1], max_loc[0]] + res[max_loc[1] + 1, max_loc[0]])
        if abs(denom) > 1e-6:
            my += max(-0.5, min(0.5, 0.5 * float(res[max_loc[1] - 1, max_loc[0]] - res[max_loc[1] + 1, max_loc[0]]) / denom))
    return mx, my


def _grad_map(blur_img: np.ndarray) -> np.ndarray:
    """Compute smooth Sobel gradient magnitude map for illumination-invariant matching."""
    gx = cv2.Sobel(blur_img, cv2.CV_32F, 1, 0, ksize=3)
    gy = cv2.Sobel(blur_img, cv2.CV_32F, 0, 1, ksize=3)
    return cv2.magnitude(gx, gy)


def _multiscale_template_search(
    map_a: np.ndarray,
    map_b: np.ndarray,
    roi_bbox: tuple[int, int, int, int],
    is_localized_roi: bool,
    w: int,
    h: int,
    search_bounds: tuple[int, int, int, int] | None = None,
    min_ncc: float = 0.38,
) -> list[tuple[float, float, float, float]]:
    """Coarse-to-fine scale+translation search across [0.35, 3.60] for BG and FG.

    Scale convention (must match the keyframe schema): ``sc`` is *target over source*, i.e. a
    source template of size ``(w, h)`` is resized to ``(sc*w, sc*h)`` before matching in the
    target, and the returned offset is the residual after ``p_target = c + sc*(p_src - c) + d``
    about the canvas center -- exactly the transform applied by ``cv2.warpAffine`` /
    ``cv2.getRotationMatrix2D`` in `_photometric_warp_mad`. So a 2x push-in returns ``sc = 2.0``
    (never 0.5) and the same numbers can be written straight into ``offsetX/offsetY/scale/rot``.
    """
    x0, y0, x1, y1 = roi_bbox
    rw, rh = max(8, x1 - x0), max(8, y1 - y0)
    cx, cy = w * 0.5, h * 0.5

    if is_localized_roi:
        px_pad = max(2, min(8, rw // 12))
        py_pad = max(2, min(8, rh // 12))
    else:
        px_pad = max(8, int(round(0.16 * rw)))
        py_pad = max(8, int(round(0.16 * rh)))
    tx0, ty0, tx1, ty1 = x0 + px_pad, y0 + py_pad, x1 - px_pad, y1 - py_pad
    tw_base, th_base = tx1 - tx0, ty1 - ty0
    if tw_base < 12 or th_base < 12:
        return []

    if search_bounds is not None:
        sx0, sy0, sx1, sy1 = search_bounds
    elif is_localized_roi:
        margin_x = max(56, int(round(0.48 * w)))
        margin_y = max(44, int(round(0.42 * h)))
        sx0, sy0 = max(0, x0 - margin_x), max(0, y0 - margin_y)
        sx1, sy1 = min(w, x1 + margin_x), min(h, y1 + margin_y)
    else:
        sx0, sy0, sx1, sy1 = 0, 0, w, h

    tpl_a = map_a[ty0:ty1, tx0:tx1]
    pcx_a, pcy_a = (tx0 + tx1) * 0.5, (ty0 + ty1) * 0.5
    s_patch_b = map_b[sy0:sy1, sx0:sx1]

    # Reverse interior B crop for large BG zoom-in (>= 1.15x) so template always fits in A
    bx_pad = max(4, int(round(0.14 * rw)))
    by_pad = max(4, int(round(0.14 * rh)))
    bx0, by0, bx1, by1 = x0 + bx_pad, y0 + by_pad, x1 - bx_pad, y1 - by_pad
    if bx1 - bx0 < 24 or by1 - by0 < 24:
        bx0, by0, bx1, by1 = x0, y0, x1, y1
    bw_base, bh_base = bx1 - bx0, by1 - by0
    tpl_b_full = map_b[by0:by1, bx0:bx1]
    pcx_b_rev, pcy_b_rev = (bx0 + bx1) * 0.5, (by0 + by1) * 0.5
    a_search = map_a[y0:y1, x0:x1]

    def _eval_scale(sc_try: float) -> tuple[float, float, float, float] | None:
        sc_try = max(0.35, min(3.60, float(sc_try)))
        sw_t, sh_t = int(round(tw_base * sc_try)), int(round(th_base * sc_try))
        use_reverse = (not is_localized_roi) and (sc_try >= 1.15 or sw_t >= (sx1 - sx0) - 4 or sh_t >= (sy1 - sy0) - 4)
        if use_reverse:
            sw_r, sh_r = int(round(bw_base / sc_try)), int(round(bh_base / sc_try))
            if sw_r < 12 or sh_r < 12:
                # Expand B crop up to full ROI if needed for extreme 3.6x zoom on compact frames
                bw_exp, bh_exp = x1 - x0, y1 - y0
                sw_r, sh_r = int(round(bw_exp / sc_try)), int(round(bh_exp / sc_try))
                if sw_r < 10 or sh_r < 10 or sw_r >= rw - 2 or sh_r >= rh - 2:
                    return None
                tpl_r = cv2.resize(map_b[y0:y1, x0:x1], (sw_r, sh_r), interpolation=cv2.INTER_AREA)
                pcx_br, pcy_br = (x0 + x1) * 0.5, (y0 + y1) * 0.5
            else:
                if sw_r >= rw - 2 or sh_r >= rh - 2:
                    return None
                tpl_r = cv2.resize(tpl_b_full, (sw_r, sh_r), interpolation=cv2.INTER_AREA)
                pcx_br, pcy_br = pcx_b_rev, pcy_b_rev
            if float(np.std(tpl_r)) < 1.5:
                return None
            res_r = cv2.matchTemplate(a_search, tpl_r, cv2.TM_CCOEFF_NORMED)
            _, mv_r, _, ml_r = cv2.minMaxLoc(res_r)
            if not np.isfinite(mv_r):
                return None
            mx, my = _subpixel_match_peak(res_r, ml_r)
            pcx_ar = x0 + mx + sw_r * 0.5
            pcy_ar = y0 + my + sh_r * 0.5
            dx_c = pcx_br - (cx + sc_try * (pcx_ar - cx))
            dy_c = pcy_br - (cy + sc_try * (pcy_ar - cy))
            return (float(mv_r), dx_c, dy_c, sc_try)

        # Forward path (zoom-out, mild zoom-in, or localized FG zoom)
        cur_tpl = tpl_a
        cur_pcx_a, cur_pcy_a = pcx_a, pcy_a
        cur_s_patch = s_patch_b
        cur_sx0, cur_sy0 = sx0, sy0
        if sw_t >= (sx1 - sx0) - 2 or sh_t >= (sy1 - sy0) - 2:
            if not is_localized_roi:
                return None
            cur_s_patch = map_b
            cur_sx0, cur_sy0 = 0, 0
            if sw_t >= w - 2 or sh_t >= h - 2:
                # Sub-crop central 55% of localized template when zooming >3x on a large cutout
                sub_w = max(12, int(round(tw_base * 0.55)))
                sub_h = max(12, int(round(th_base * 0.55)))
                ox0 = tx0 + (tw_base - sub_w) // 2
                oy0 = ty0 + (th_base - sub_h) // 2
                cur_tpl = map_a[oy0 : oy0 + sub_h, ox0 : ox0 + sub_w]
                cur_pcx_a, cur_pcy_a = ox0 + sub_w * 0.5, oy0 + sub_h * 0.5
                sw_t, sh_t = int(round(sub_w * sc_try)), int(round(sub_h * sc_try))
                if sw_t >= w - 2 or sh_t >= h - 2:
                    return None
        if sw_t < 10 or sh_t < 10:
            return None
        tpl_s = cv2.resize(cur_tpl, (sw_t, sh_t), interpolation=cv2.INTER_AREA if sc_try < 1.0 else cv2.INTER_LINEAR)
        if float(np.std(tpl_s)) < 1.5:
            return None
        res_s = cv2.matchTemplate(cur_s_patch, tpl_s, cv2.TM_CCOEFF_NORMED)
        _, mv_s, _, ml_s = cv2.minMaxLoc(res_s)
        if not np.isfinite(mv_s):
            return None
        mx, my = _subpixel_match_peak(res_s, ml_s)
        pcx_b = cur_sx0 + mx + sw_t * 0.5
        pcy_b = cur_sy0 + my + sh_t * 0.5
        dx_c = pcx_b - (cx + sc_try * (cur_pcx_a - cx))
        dy_c = pcy_b - (cy + sc_try * (cur_pcy_a - cy))
        return (float(mv_s), dx_c, dy_c, sc_try)

    coarse_scales = (0.36, 0.46, 0.58, 0.72, 0.86, 1.16, 1.36, 1.62, 1.95, 2.35, 2.85, 3.45)
    best_down: tuple[float, float, float, float] | None = None
    best_up: tuple[float, float, float, float] | None = None
    for sc in coarse_scales:
        cand = _eval_scale(sc)
        if cand is None or cand[0] < min_ncc:
            continue
        if sc < 1.0:
            if best_down is None or cand[0] > best_down[0]:
                best_down = cand
        else:
            if best_up is None or cand[0] > best_up[0]:
                best_up = cand

    seeds: list[tuple[float, float, float, float]] = []
    if best_up is not None and best_down is not None:
        if best_up[0] >= best_down[0] - 0.08:
            seeds.append(best_up)
        if best_down[0] >= best_up[0] - 0.08:
            seeds.append(best_down)
    elif best_up is not None:
        seeds.append(best_up)
    elif best_down is not None:
        seeds.append(best_down)

    refined: list[tuple[float, float, float, float]] = []
    for seed in seeds:
        best_med = seed
        sc0 = seed[3]
        for mult in (0.90, 0.94, 0.97, 1.03, 1.06, 1.10):
            sc_m = max(0.35, min(3.60, sc0 * mult))
            if abs(sc_m - 1.0) < 0.02:
                continue
            cand = _eval_scale(sc_m)
            if cand is not None and cand[0] > best_med[0]:
                best_med = cand
        best_fine = best_med
        sc1 = best_med[3]
        for mult in (0.98, 0.99, 1.01, 1.02):
            sc_f = max(0.35, min(3.60, sc1 * mult))
            if abs(sc_f - 1.0) < 0.02:
                continue
            cand = _eval_scale(sc_f)
            if cand is not None and cand[0] > best_fine[0]:
                best_fine = cand
        refined.append(best_fine)
    return refined


def _as_u8_gray(gray: np.ndarray) -> np.ndarray:
    """Clamp any numeric grayscale buffer to the uint8 domain CLAHE/Canny expect."""
    g = np.asarray(gray)
    if g.dtype != np.uint8:
        g = np.clip(g, 0, 255).astype(np.uint8)
    return g


def _otsu_foreground(
    eq: np.ndarray,
    support_u8: np.ndarray | None = None,
    invert: bool = False,
) -> np.ndarray:
    """Binary foreground (bright, or dark when `invert`) from an equalized frame.

    Otsu is measured over *support* only so a subtitle/watermark band cannot drag the split.
    Returning both polarities is what lets a bright doorway and a dark silhouette be handled by
    the same contour matcher: whichever side carries the object boundary becomes "foreground".
    """
    eq = np.asarray(eq)
    support = (support_u8 > 127) if support_u8 is not None else np.ones(eq.shape[:2], dtype=bool)
    support_px = int(np.count_nonzero(support))
    if support_px < 64:
        return np.zeros(eq.shape[:2], dtype=np.uint8)
    vals = np.clip(eq[support], 0, 255).astype(np.uint8).reshape(-1, 1)
    thr, _ = cv2.threshold(vals, 0, 255, cv2.THRESH_BINARY + cv2.THRESH_OTSU)
    fg = ((eq > float(thr)) if not invert else (eq <= float(thr))) & support
    frac = float(np.count_nonzero(fg)) / float(support_px)
    if frac < 0.02 or frac > 0.98:
        med = float(np.median(eq[support]))
        fg = ((eq > med) if not invert else (eq <= med)) & support
    return cv2.morphologyEx(fg.astype(np.uint8), cv2.MORPH_CLOSE, np.ones((5, 5), np.uint8))


def _structure_map(gray: np.ndarray) -> np.ndarray:
    """Illumination-invariant structure map: soft Canny ridges + foreground-mask distance field.

    A dark silhouette only spans 6..30 luma and a monochrome close-up has a handful of levels, so
    grayscale residuals (and KLT support) collapse. Equalizing first, then keeping *edges* and the
    silhouette boundary band, preserves the plate's geometry while discarding the brightness and
    hue that changed, which is what makes the registration survive a color/exposure swing.
    """
    g = _as_u8_gray(gray)
    if g.size == 0 or float(g.std()) < 1e-3:
        return np.zeros(g.shape, dtype=np.float32)
    eq = cv2.createCLAHE(clipLimit=3.0, tileGridSize=(8, 8)).apply(g)
    smooth = cv2.GaussianBlur(eq, (5, 5), 0)
    edges = cv2.Canny(smooth, 28, 84)
    soft = cv2.GaussianBlur(edges.astype(np.float32) / 255.0, (0, 0), STRUCTURE_EDGE_BLUR)
    # Foreground binary mask (Otsu on the equalized frame) -> distance-to-boundary band. The band is
    # what still pins a silhouette that has no interior texture at all.
    fg = _otsu_foreground(eq)
    fg_px = int(np.count_nonzero(fg))
    if fg_px <= 0 or fg_px >= fg.size:
        band = np.zeros_like(soft)
    else:
        dist_in = cv2.distanceTransform(fg, cv2.DIST_L2, 3)
        dist_out = cv2.distanceTransform(1 - fg, cv2.DIST_L2, 3)
        dist = np.minimum(dist_in, dist_out)
        band = np.exp(-((dist / 3.0) ** 2)).astype(np.float32)
    return np.clip(0.62 * soft + 0.38 * band, 0.0, 1.0).astype(np.float32)


def _structure_energy(map_a: np.ndarray, map_b: np.ndarray, support: np.ndarray) -> tuple[float, float]:
    """Return (min edge coverage, mean structure change) inside *support*."""
    if not np.any(support):
        support = np.ones(map_a.shape[:2], dtype=bool)
    cover_a = float(np.mean(map_a[support] > 0.05))
    cover_b = float(np.mean(map_b[support] > 0.05))
    change = float(np.mean(np.abs(map_b[support] - map_a[support])))
    return min(cover_a, cover_b), change


def _structure_ncc(
    map_a: np.ndarray,
    map_b: np.ndarray,
    mask_u8: np.ndarray,
    dx: float = 0.0,
    dy: float = 0.0,
    scale: float = 1.0,
    rot: float = 0.0,
    min_overlap_px: int = 80,
) -> float:
    """Zero-mean NCC of two structure maps under the shared keyframe warp convention."""
    h, w = map_a.shape[:2]
    cx, cy = w * 0.5, h * 0.5
    matrix = cv2.getRotationMatrix2D((cx, cy), -float(rot), float(scale))
    matrix[0, 2] += float(dx)
    matrix[1, 2] += float(dy)
    warped = cv2.warpAffine(
        map_a, matrix, (w, h), flags=cv2.INTER_LINEAR, borderMode=cv2.BORDER_CONSTANT, borderValue=0
    )
    warped_mask = cv2.warpAffine(
        (mask_u8 > 127).astype(np.uint8), matrix, (w, h),
        flags=cv2.INTER_NEAREST, borderMode=cv2.BORDER_CONSTANT, borderValue=0,
    )
    overlap = (warped_mask > 0) & (mask_u8 > 127)
    if int(np.count_nonzero(overlap)) < min_overlap_px:
        return 0.0
    a = warped[overlap]
    b = map_b[overlap]
    std_a, std_b = float(a.std()), float(b.std())
    if std_a < 1e-4 or std_b < 1e-4:
        return 0.0
    return float(np.mean((a - float(a.mean())) * (b - float(b.mean()))) / (std_a * std_b))


def _ecc_align_pyramid(
    map_a: np.ndarray,
    map_b: np.ndarray,
    mask_u8: np.ndarray,
    levels: tuple[int, ...] = (4, 2, 1),
    seed: tuple[float, float, float, float] | None = None,
) -> tuple[np.ndarray, float] | None:
    """Coarse-to-fine affine ECC of *map_a* onto *map_b*; returns the full-res 2x3 warp + score.

    `seed` is an optional keyframe-convention similarity ``(dx, dy, scale, rot)`` that initializes
    the coarsest level. ECC only captures a few percent of scale/roll from identity, so a
    contour-derived seed is what carries a 2x push-in or a 12 degree roll into its basin.
    """
    h, w = map_a.shape[:2]
    if min(h, w) < 32:
        return None
    warp = np.eye(2, 3, dtype=np.float32)
    score = 0.0
    criteria = (cv2.TERM_CRITERIA_EPS | cv2.TERM_CRITERIA_COUNT, 60, 1e-5)
    for li, level in enumerate(levels):
        lw, lh = max(32, int(round(w / level))), max(24, int(round(h / level)))
        a_s = cv2.resize(map_a, (lw, lh), interpolation=cv2.INTER_AREA)
        b_s = cv2.resize(map_b, (lw, lh), interpolation=cv2.INTER_AREA)
        m_s = cv2.resize(mask_u8, (lw, lh), interpolation=cv2.INTER_NEAREST)
        if int(np.count_nonzero(m_s > 127)) < 64:
            m_s = np.full((lh, lw), 255, dtype=np.uint8)
        if li == 0 and seed is not None and not np.allclose(seed, (0.0, 0.0, 1.0, 0.0)):
            sdx, sdy, ssc, srt = seed
            init = cv2.getRotationMatrix2D((lw * 0.5, lh * 0.5), -float(srt), float(ssc))
            init[0, 2] += float(sdx) / float(level)
            init[1, 2] += float(sdy) / float(level)
        else:
            init = warp.copy()
            # The warp is always expressed in full-res coordinates, so only the translation rescales.
            init[0, 2] = warp[0, 2] / float(level)
            init[1, 2] = warp[1, 2] / float(level)
        try:
            score, refined = cv2.findTransformECC(
                a_s, b_s, init, cv2.MOTION_AFFINE, criteria, m_s, 5
            )
        except cv2.error:
            return None
        if refined is None or not np.all(np.isfinite(refined)):
            return None
        warp = np.asarray(refined, dtype=np.float32).copy()
        warp[0, 2] = refined[0, 2] * float(level)
        warp[1, 2] = refined[1, 2] * float(level)
    return warp, float(score)


def _similarity_from_affine(
    matrix: np.ndarray, cx: float, cy: float
) -> tuple[float, float, float, float] | None:
    """Project a 2x3 affine onto the plate's (dx, dy, scale, rot) similarity parameterization."""
    affine = np.asarray(matrix, dtype=np.float64)[:2, :2]
    if not np.all(np.isfinite(affine)) or abs(float(np.linalg.det(affine))) <= 1e-4:
        return None
    u, s, vt = np.linalg.svd(affine)
    scale = float(np.mean(s))
    rot_matrix = u @ vt
    if float(np.linalg.det(rot_matrix)) < 0.0:
        # Reflection cannot come from a photographed plate; keep the dominant rotation instead.
        rot = math.degrees(math.atan2(float(affine[1, 0]), float(affine[0, 0])))
    else:
        rot = math.degrees(math.atan2(float(rot_matrix[1, 0]), float(rot_matrix[0, 0])))
    cos_r, sin_r = math.cos(math.radians(rot)), math.sin(math.radians(rot))
    a, b = scale * cos_r, -scale * sin_r
    c, d = scale * sin_r, scale * cos_r
    tx, ty = float(matrix[0, 2]), float(matrix[1, 2])
    return (
        tx - cx + a * cx + b * cy,
        ty - cy + c * cx + d * cy,
        scale,
        rot,
    )


def _similarity_matrix_from_points(
    src: np.ndarray, dst: np.ndarray
) -> np.ndarray | None:
    """Closed-form least-squares similarity (Umeyama) mapping `src` points onto `dst` (2x3)."""
    a = np.asarray(src, dtype=np.float64).reshape(-1, 2)
    b = np.asarray(dst, dtype=np.float64).reshape(-1, 2)
    if a.shape != b.shape or len(a) < 3:
        return None
    ca, cb = a.mean(axis=0), b.mean(axis=0)
    ac, bc = a - ca, b - cb
    var_a = float(np.mean(np.sum(ac * ac, axis=1)))
    if not np.isfinite(var_a) or var_a < 1e-6:
        return None
    cov = (bc.T @ ac) / float(len(a))
    u, s, vt = np.linalg.svd(cov)
    flip = 1.0 if float(np.linalg.det(u @ vt)) >= 0.0 else -1.0
    rot = u @ np.diag([1.0, flip]) @ vt
    scale = float(s[0] + flip * s[1]) / var_a
    if not np.isfinite(scale) or scale <= 1e-4:
        return None
    t = cb - scale * (rot @ ca)
    return np.array(
        [
            [scale * rot[0, 0], scale * rot[0, 1], t[0]],
            [scale * rot[1, 0], scale * rot[1, 1], t[1]],
        ],
        dtype=np.float64,
    )


def _ranked_foreground_contours(
    fg_u8: np.ndarray, support_u8: np.ndarray | None, max_count: int = 2
) -> list[np.ndarray]:
    """Largest external contours of a binary foreground mask, biggest first."""
    support_px = (
        int(np.count_nonzero(support_u8 > 127))
        if support_u8 is not None
        else int(fg_u8.size)
    )
    contours, _ = cv2.findContours(fg_u8.astype(np.uint8), cv2.RETR_EXTERNAL, cv2.CHAIN_APPROX_SIMPLE)
    min_area = max(24.0, 0.0008 * float(max(1, support_px)))
    keep: list[tuple[float, np.ndarray]] = []
    for c in contours:
        area = float(cv2.contourArea(c))
        if area < min_area:
            continue
        _, _, bw, bh = cv2.boundingRect(c)
        if bw < 6 or bh < 6:
            continue
        # A contour that already fills the support is the plate border, not an object boundary.
        if area >= 0.88 * float(max(1, support_px)):
            continue
        keep.append((area, c))
    keep.sort(key=lambda item: -item[0])
    return [c for _, c in keep[:max_count]]


def _structure_contour_seeds(
    gray_a: np.ndarray,
    gray_b: np.ndarray,
    mask_u8: np.ndarray,
) -> list[tuple[float, float, float, float]]:
    """Similarity hypotheses from matched foreground contours (door frame, silhouette, aperture).

    An oriented bounding box carries both the scale (side ratio) and the roll (corner
    correspondence), which is the prior ECC cannot invent on a dark, low-texture plate. Bright and
    dark polarities are both tried, so a silhouette and a bright hole are the same case. Nothing
    here is trusted: every hypothesis is ranked by structure NCC and re-checked against the plate
    envelope, exactly like a photometric candidate.
    """
    h, w = gray_a.shape[:2]
    if min(h, w) < 32:
        return []
    clahe = cv2.createCLAHE(clipLimit=3.0, tileGridSize=(8, 8))
    eq_a = clahe.apply(_as_u8_gray(gray_a))
    eq_b = clahe.apply(_as_u8_gray(gray_b))
    seeds: list[tuple[float, float, float, float]] = []

    def _add(params: tuple[float, float, float, float] | None) -> None:
        if params is None:
            return
        dx, dy, sc, rt = params
        if not (SCALE_FLOOR <= sc <= SCALE_CEIL):
            return
        if abs(rt) > STRUCTURE_MAX_ROT:
            return
        if abs(dx) > MAX_OFFSET_FRAC * w or abs(dy) > MAX_OFFSET_FRAC * h:
            return
        for ox, oy, os, ort in seeds:
            if abs(ox - dx) < 2.0 and abs(oy - dy) < 2.0 and abs(os - sc) < 0.04 and abs(ort - rt) < 1.5:
                return
        seeds.append((float(dx), float(dy), float(sc), float(rt)))

    for invert in (False, True):
        polarity_start = len(seeds)
        fg_a = _otsu_foreground(eq_a, mask_u8, invert)
        fg_b = _otsu_foreground(eq_b, mask_u8, invert)
        con_a = _ranked_foreground_contours(fg_a, mask_u8)
        con_b = _ranked_foreground_contours(fg_b, mask_u8)
        for ca, cb in zip(con_a, con_b):
            if len(seeds) - polarity_start >= STRUCTURE_MAX_SEEDS // 2:
                break
            box_a = cv2.boxPoints(cv2.minAreaRect(ca))
            box_b = cv2.boxPoints(cv2.minAreaRect(cb))
            for shift in range(4):
                affine = _similarity_matrix_from_points(np.roll(box_a, shift, axis=0), box_b)
                if affine is not None:
                    _add(_similarity_from_affine(affine, w * 0.5, h * 0.5))
            # Moments seed: area ratio -> scale, principal axes -> roll, centroids -> shift.
            m_a, m_b = cv2.moments(ca), cv2.moments(cb)
            if m_a["m00"] > 0 and m_b["m00"] > 0:
                sc = math.sqrt(max(1e-6, float(m_b["m00"]) / float(m_a["m00"])))
                theta_a = 0.5 * math.atan2(2.0 * m_a["mu11"], m_a["mu20"] - m_a["mu02"])
                theta_b = 0.5 * math.atan2(2.0 * m_b["mu11"], m_b["mu20"] - m_b["mu02"])
                rot = 0.5 * math.degrees(
                    math.atan2(
                        math.sin(2.0 * (theta_b - theta_a)),
                        math.cos(2.0 * (theta_b - theta_a)),
                    )
                )
                cxa, cya = m_a["m10"] / m_a["m00"], m_a["m01"] / m_a["m00"]
                cxb, cyb = m_b["m10"] / m_b["m00"], m_b["m01"] / m_b["m00"]
                rad = math.radians(rot)
                a11, a12 = sc * math.cos(rad), -sc * math.sin(rad)
                a21, a22 = sc * math.sin(rad), sc * math.cos(rad)
                tx = cxb - (a11 * cxa + a12 * cya)
                ty = cyb - (a21 * cxa + a22 * cya)
                _add(
                    _similarity_from_affine(
                        np.array([[a11, a12, tx], [a21, a22, ty]], dtype=np.float64),
                        w * 0.5,
                        h * 0.5,
                    )
                )
    return seeds[:STRUCTURE_MAX_SEEDS]


def _structure_change_hint(
    gray_a: np.ndarray, gray_b: np.ndarray, mask_u8: np.ndarray, max_width: int = 200
) -> bool:
    """True when both frames carry edges and those edges materially moved (cheap pre-ECC check)."""
    h, w = gray_a.shape[:2]
    s = min(1.0, float(max_width) / float(max(1, w)))
    if s < 0.999:
        size = (max(48, int(round(w * s))), max(36, int(round(h * s))))
        ga = cv2.resize(gray_a, size, interpolation=cv2.INTER_AREA)
        gb = cv2.resize(gray_b, size, interpolation=cv2.INTER_AREA)
        ms = cv2.resize(mask_u8, size, interpolation=cv2.INTER_NEAREST)
    else:
        ga, gb, ms = gray_a, gray_b, mask_u8
    map_a = _structure_map(ga)
    map_b = _structure_map(gb)
    energy, change = _structure_energy(map_a, map_b, ms > 127)
    return bool(energy >= STRUCTURE_MIN_EDGE_FRAC and change >= STRUCTURE_MIN_CHANGE * 1.5)


def _register_structure_pair(
    gray_a: np.ndarray,
    gray_b: np.ndarray,
    mask_u8: np.ndarray,
    roi_bbox: tuple[int, int, int, int],
) -> dict[str, Any] | None:
    """Recover (dx, dy, scale, rot) from edge/mask structure when photometric matching is blind.

    MAD cannot rank a warp on a dark silhouette or across a hue swing, and ECC from identity only
    captures a few percent of scale/roll. The pair is therefore seeded with contour similarity
    hypotheses, ranked on reduced structure maps, then refined by pyramid ECC from the best seeds.
    Every hypothesis and every refinement stays inside the shared plate envelope.
    """
    h, w = gray_a.shape[:2]
    map_a = _structure_map(gray_a)
    map_b = _structure_map(gray_b)
    support = mask_u8 > 127
    energy, change = _structure_energy(map_a, map_b, support)
    if energy < STRUCTURE_MIN_EDGE_FRAC or change < STRUCTURE_MIN_CHANGE:
        return None

    seeds: list[tuple[float, float, float, float]] = [(0.0, 0.0, 1.0, 0.0)]
    seeds.extend(_structure_contour_seeds(gray_a, gray_b, mask_u8))

    # Rank all hypotheses cheaply, then spend the ECC budget on the best couple only.
    eval_scale = min(1.0, STRUCTURE_RANK_WIDTH / float(max(1, w)))
    if eval_scale < 0.999:
        ew = max(48, int(round(w * eval_scale)))
        eh = max(36, int(round(h * eval_scale)))
        map_a_s = cv2.resize(map_a, (ew, eh), interpolation=cv2.INTER_AREA)
        map_b_s = cv2.resize(map_b, (ew, eh), interpolation=cv2.INTER_AREA)
        mask_s = cv2.resize(mask_u8, (ew, eh), interpolation=cv2.INTER_NEAREST)
        coarse_scale = float(ew) / float(max(1, w))
    else:
        ew, eh = w, h
        map_a_s, map_b_s, mask_s = map_a, map_b, mask_u8
        coarse_scale = 1.0

    scored: list[tuple[float, tuple[float, float, float, float]]] = []
    for seed in seeds:
        corr = _structure_ncc(
            map_a_s,
            map_b_s,
            mask_s,
            seed[0] * coarse_scale,
            seed[1] * coarse_scale,
            seed[2],
            seed[3],
        )
        if np.isfinite(corr):
            scored.append((float(corr), seed))
    if not scored:
        return None
    scored.sort(key=lambda item: -item[0])

    sdx, sdy, ssc, srt = scored[0][1]
    best_seed = (sdx, sdy, ssc, srt)
    best_corr = _structure_ncc(map_a, map_b, mask_u8, sdx, sdy, ssc, srt)
    identity_seed = (0.0, 0.0, 1.0, 0.0)
    refine: list[tuple[float, float, float, float]] = [best_seed]
    # Identity is the historical fallback: keep it in the budget whenever the contour prior is
    # not already explaining the edges, so a bad contour match can never make things worse.
    if best_corr < 0.72 and best_seed != identity_seed:
        refine.append(identity_seed)
    if best_corr < 0.60:
        for _, cand in scored[1:]:
            if cand not in refine:
                refine.append(cand)
                break
    refine = refine[:STRUCTURE_ECC_SEEDS]
    ecc_best = 0.0
    for seed in refine:
        aligned = _ecc_align_pyramid(map_a, map_b, mask_u8, seed=seed)
        if aligned is None:
            continue
        warp, ecc_score = aligned
        params = _similarity_from_affine(warp, w * 0.5, h * 0.5)
        if params is None:
            continue
        dx, dy, scale, rot = params
        if not (SCALE_FLOOR <= scale <= SCALE_CEIL) or abs(rot) > STRUCTURE_MAX_ROT:
            continue
        if abs(dx) > MAX_OFFSET_FRAC * w or abs(dy) > MAX_OFFSET_FRAC * h:
            continue
        corr = _structure_ncc(map_a, map_b, mask_u8, dx, dy, scale, rot)
        if corr > best_corr + 1e-3:
            best_corr = corr
            best_seed = (dx, dy, scale, rot)
            ecc_best = float(ecc_score)

    dx, dy, scale, rot = best_seed
    corr_id = _structure_ncc(map_a, map_b, mask_u8, 0.0, 0.0, 1.0, 0.0)
    corr_curve = _structure_ncc(map_a, map_b, mask_u8, dx, dy, scale, rot)
    return {
        "dx": float(dx),
        "dy": float(dy),
        "scale": float(scale),
        "rot": float(rot),
        "corrId": round(corr_id, 4),
        "corr": round(corr_curve, 4),
        "gain": round(corr_curve - corr_id, 4),
        "ecc": round(ecc_best, 4),
        "energy": round(energy, 4),
        "change": round(change, 4),
        "roi": [int(v) for v in roi_bbox],
        "seeds": len(seeds),
    }


def _register_pair_direct(
    gray_a: np.ndarray,
    blur_a: np.ndarray,
    gray_b: np.ndarray,
    blur_b: np.ndarray,
    mask_u8: np.ndarray,
    roi_bbox: tuple[int, int, int, int],
    is_localized_roi: bool = False,
    dst_mask_u8: np.ndarray | None = None,
    is_halftone: bool | None = None,
) -> dict[str, Any]:
    """Directly register frame `a` to frame `b` and gate every shift against identity MAD."""
    h, w = gray_a.shape[:2]
    x0, y0, x1, y1 = roi_bbox
    rw, rh = max(8, x1 - x0), max(8, y1 - y0)

    if is_halftone is None:
        is_halftone = _has_periodic_halftone(gray_a, mask_u8)
    if is_halftone:
        lk_gray_a = cv2.GaussianBlur(gray_a, (0, 0), sigmaX=2.5, sigmaY=2.5)
        lk_gray_b = cv2.GaussianBlur(gray_b, (0, 0), sigmaX=2.5, sigmaY=2.5)
        eval_blur_a = cv2.GaussianBlur(gray_a.astype(np.float32), (0, 0), sigmaX=2.5, sigmaY=2.5)
        eval_blur_b = cv2.GaussianBlur(gray_b.astype(np.float32), (0, 0), sigmaX=2.5, sigmaY=2.5)
    else:
        lk_gray_a = gray_a
        lk_gray_b = gray_b
        eval_blur_a = blur_a
        eval_blur_b = blur_b

    dst_search_bounds: tuple[int, int, int, int] | None = None
    if dst_mask_u8 is not None and is_localized_roi:
        dys, dxs = np.where(dst_mask_u8 > 127)
        if len(dxs) >= 32:
            mask_dst = dst_mask_u8 > 127
            dx0, dy0 = int(dxs.min()), int(dys.min())
            dx1, dy1 = int(dxs.max()) + 1, int(dys.max()) + 1
            pad_x = max(48, int(round(0.35 * w)))
            pad_y = max(36, int(round(0.30 * h)))
            dst_search_bounds = (
                max(0, min(x0, dx0) - pad_x),
                max(0, min(y0, dy0) - pad_y),
                min(w, max(x1, dx1) + pad_x),
                min(h, max(y1, dy1) + pad_y),
            )
        else:
            mask_dst = np.ones((h, w), dtype=bool)
    else:
        mask_dst = (mask_u8 > 127) if not is_localized_roi else np.ones((h, w), dtype=bool)

    min_ov = 0.55 if is_localized_roi else 0.35

    mad_id_base, _, _ = _photometric_warp_mad(
        eval_blur_a, eval_blur_b, mask_u8, mask_dst, 0.0, 0.0, 1.0, 0.0, min_overlap_frac=0.25
    )

    candidates: list[tuple[str, float, float, float, float]] = [("identity", 0.0, 0.0, 1.0, 0.0)]

    # Candidate 1: Interior template match on blurred image (robust to halftones & large pans)
    if dst_search_bounds is not None:
        px_pad = max(2, min(8, rw // 12))
        py_pad = max(2, min(8, rh // 12))
        tx0, ty0, tx1, ty1 = x0 + px_pad, y0 + py_pad, x1 - px_pad, y1 - py_pad
        sx0, sy0, sx1, sy1 = dst_search_bounds
    elif is_localized_roi:
        px_pad = max(2, min(8, rw // 12))
        py_pad = max(2, min(8, rh // 12))
        tx0, ty0, tx1, ty1 = x0 + px_pad, y0 + py_pad, x1 - px_pad, y1 - py_pad
        search_margin_x = max(56, int(round(0.48 * w)))
        search_margin_y = max(44, int(round(0.42 * h)))
        sx0, sy0 = max(0, x0 - search_margin_x), max(0, y0 - search_margin_y)
        sx1, sy1 = min(w, x1 + search_margin_x), min(h, y1 + search_margin_y)
    else:
        px_pad = max(8, int(round(0.18 * rw)))
        py_pad = max(8, int(round(0.18 * rh)))
        tx0, ty0, tx1, ty1 = x0 + px_pad, y0 + py_pad, x1 - px_pad, y1 - py_pad
        sx0, sy0, sx1, sy1 = 0, 0, w, h

    if tx1 - tx0 >= 16 and ty1 - ty0 >= 16 and (sx1 - sx0) > (tx1 - tx0) + 4 and (sy1 - sy0) > (ty1 - ty0) + 4:
        tpl = eval_blur_a[ty0:ty1, tx0:tx1]
        tpl_std = float(np.std(tpl))
        s_patch = eval_blur_b[sy0:sy1, sx0:sx1]
        if not is_localized_roi or tpl_std >= 3.5:
            res = cv2.matchTemplate(s_patch, tpl, cv2.TM_CCOEFF_NORMED)
            _, max_val, _, max_loc = cv2.minMaxLoc(res)
            min_ncc = 0.42 if is_localized_roi else 0.25
            if np.isfinite(max_val) and max_val > min_ncc:
                mx, my = _subpixel_match_peak(res, max_loc)
                dx_t = (sx0 + mx) - tx0
                dy_t = (sy0 + my) - ty0
                candidates.append(("template", dx_t, dy_t, 1.0, 0.0))

    # Candidate 2: Hann-windowed masked phase correlation over full ROI
    if rw >= 32 and rh >= 32 and not is_localized_roi:
        pa = eval_blur_a[y0:y1, x0:x1].copy()
        pb = eval_blur_b[y0:y1, x0:x1].copy()
        rm = mask_u8[y0:y1, x0:x1] > 127
        if np.any(rm):
            pa = np.where(rm, pa - float(pa[rm].mean()), 0.0).astype(np.float32)
            pb = np.where(rm, pb - float(pb[rm].mean()), 0.0).astype(np.float32)
            hann = cv2.createHanningWindow((rw, rh), cv2.CV_32F)
            (sdx, sdy), resp = cv2.phaseCorrelate(pa * hann, pb * hann)
            if np.isfinite(sdx) and np.isfinite(sdy) and resp > 0.05:
                candidates.append(("phase_pos", float(sdx), float(sdy), 1.0, 0.0))
                candidates.append(("phase_neg", -float(sdx), -float(sdy), 1.0, 0.0))

    # Candidate 3: Direct anchor->target sparse LK with forward-backward consistency check
    lk_scale_val: float | None = None
    pts_a = cv2.goodFeaturesToTrack(
        lk_gray_a, maxCorners=180, qualityLevel=0.015, minDistance=6, mask=mask_u8, blockSize=7
    )
    if pts_a is not None and len(pts_a) >= 6:
        pts_b, st1, _ = cv2.calcOpticalFlowPyrLK(
            lk_gray_a, lk_gray_b, pts_a, None, winSize=(21, 21), maxLevel=3
        )
        pts_back, st2, _ = cv2.calcOpticalFlowPyrLK(
            lk_gray_b, lk_gray_a, pts_b, None, winSize=(21, 21), maxLevel=3
        )
        fb_err = np.linalg.norm((pts_back - pts_a).reshape(-1, 2), axis=1)
        good = (st1.reshape(-1) == 1) & (st2.reshape(-1) == 1) & (fb_err <= 1.5)
        ga = pts_a[good].reshape(-1, 2)
        gb = pts_b[good].reshape(-1, 2)
        if len(ga) >= 6:
            dxy = gb - ga
            dx_lk = float(np.median(dxy[:, 0]))
            dy_lk = float(np.median(dxy[:, 1]))
            candidates.append(("lk_trans", dx_lk, dy_lk, 1.0, 0.0))
            if len(ga) >= 10:
                span_x = float(np.ptp(ga[:, 0]))
                span_y = float(np.ptp(ga[:, 1]))
                if span_x >= 0.25 * rw and span_y >= 0.25 * rh:
                    M_sim, inliers = cv2.estimateAffinePartial2D(
                        ga, gb, method=cv2.RANSAC, ransacReprojThreshold=2.0
                    )
                    if M_sim is not None and inliers is not None and int(np.sum(inliers)) >= 8:
                        sc = float(math.hypot(M_sim[0, 0], M_sim[1, 0]))
                        rt = float(math.degrees(math.atan2(M_sim[1, 0], M_sim[0, 0])))
                        cx, cy = w * 0.5, h * 0.5
                        if 0.30 <= sc <= 3.80 and abs(rt) <= 18.0:
                            lk_scale_val = sc
                            dx_s = float(M_sim[0, 0] * cx + M_sim[0, 1] * cy + M_sim[0, 2] - cx)
                            dy_s = float(M_sim[1, 0] * cx + M_sim[1, 1] * cy + M_sim[1, 2] - cy)
                            # Always test zero-rotation zoom+pan before allowing rotation
                            candidates.append(("lk_scale", dx_s, dy_s, sc, 0.0))
                            if abs(rt) >= 0.8:
                                candidates.append(("lk_sim", dx_s, dy_s, sc, rt))

    # Evaluate fast candidates before deciding whether BG needs coarse-to-fine multi-scale pyramid search
    best_name = "identity"
    best_params = (0.0, 0.0, 1.0, 0.0)
    best_mad = mad_id_base
    best_id_mad = mad_id_base
    scale_best_mad = 1e9
    sim_candidate: tuple[float, float, tuple[float, float, float, float]] | None = None

    def _eval_candidate(name: str, cdx: float, cdy: float, csc: float, crt: float) -> None:
        nonlocal best_mad, best_id_mad, best_name, best_params, scale_best_mad, sim_candidate
        # A warp that parks the plate more than a frame away from its anchor is a corner
        # false-positive (repeated texture, black borders), not a camera move.
        if not (SCALE_FLOOR <= float(csc) <= SCALE_CEIL):
            return
        if abs(float(cdx)) > MAX_OFFSET_FRAC * w or abs(float(cdy)) > MAX_OFFSET_FRAC * h:
            return
        mw, mi, _ = _photometric_warp_mad(
            eval_blur_a, eval_blur_b, mask_u8, mask_dst, cdx, cdy, csc, crt,
            min_overlap_frac=min_ov, same_support_id=(not is_localized_roi),
        )
        if mw >= mi or mw >= 1e8:
            return
        c_drop = mi - mw
        c_rel = c_drop / max(1e-3, mi)
        # Extreme zoom factors (2.2x+, or 0.45x-) are easy to fake by matching a small interior
        # patch against a large plate, so they must explain far more of the residual than a
        # normal pan/zoom before they are allowed into the fit.
        extreme = abs(math.log(max(1e-3, abs(float(csc))))) > math.log(EXTREME_SCALE_RATIO)
        need_abs = 0.9 if extreme else 0.05
        need_rel = 0.18 if extreme else 0.06
        # A jump beyond a third of the frame in one step is either a genuine whip pan or a false
        # corner match; only a decisive residual drop may carry it into the curve fit.
        if abs(float(cdx)) > 0.35 * w or abs(float(cdy)) > 0.35 * h:
            need_abs = max(need_abs, 1.2)
            need_rel = max(need_rel, 0.22)
        if c_drop < need_abs or c_rel < need_rel:
            return
        if name == "lk_sim":
            sim_candidate = (mw, mi, (cdx, cdy, csc, crt))
            return
        if mw < best_mad:
            best_mad = mw
            best_id_mad = mi if mi < 1e8 else mad_id_base
            best_name = name
            best_params = (cdx, cdy, csc, crt)
        if name in ("template", "template_scale", "template_scale_grad", "phase_pos", "phase_neg", "lk_trans", "lk_scale"):
            scale_best_mad = min(scale_best_mad, mw)

    for name, cdx, cdy, csc, crt in candidates:
        if name == "identity":
            continue
        _eval_candidate(name, cdx, cdy, csc, crt)

    # Multi-scale coarse-to-fine scale+translation registration across [0.35, 3.60]
    need_multiscale = (
        is_localized_roi
        or (lk_scale_val is not None and abs(lk_scale_val - 1.0) >= 0.04)
        or (best_mad > max(1.8, mad_id_base * 0.40))
    )
    if need_multiscale:
        ms_cands = _multiscale_template_search(
            eval_blur_a,
            eval_blur_b,
            roi_bbox,
            is_localized_roi,
            w,
            h,
            search_bounds=dst_search_bounds,
            min_ncc=0.40 if is_localized_roi else 0.35,
        )
        for _, mdx, mdy, msc in ms_cands:
            _eval_candidate("template_scale", mdx, mdy, msc, 0.0)
        # Fallback / complement with gradient magnitude map when luminance matching is weak or illumination shifts
        if not ms_cands or best_mad > max(2.2, mad_id_base * 0.55):
            grad_a = _grad_map(eval_blur_a)
            grad_b = _grad_map(eval_blur_b)
            ms_grad = _multiscale_template_search(
                grad_a,
                grad_b,
                roi_bbox,
                is_localized_roi,
                w,
                h,
                search_bounds=dst_search_bounds,
                min_ncc=0.32 if is_localized_roi else 0.28,
            )
            for _, gdx, gdy, gsc in ms_grad:
                _eval_candidate("template_scale_grad", gdx, gdy, gsc, 0.0)

    # Only adopt rotation if it improves MAD meaningfully (>= 12%) over non-rotated models
    if sim_candidate is not None:
        mw_sim, mi_sim, p_sim = sim_candidate
        if mw_sim < min(best_mad, scale_best_mad) * 0.88:
            best_mad = mw_sim
            best_id_mad = mi_sim if mi_sim < 1e8 else mad_id_base
            best_name = "lk_sim"
            best_params = p_sim

    mad_drop = best_id_mad - best_mad
    rel_drop = mad_drop / max(1e-3, best_id_mad)
    motion_mag = max(math.hypot(best_params[0], best_params[1]), abs(best_params[2] - 1.0) * 80.0)
    accepted = best_name != "identity" and (
        (mad_drop >= 0.35 and rel_drop >= 0.06)
        or (mad_drop >= 0.15 and rel_drop >= 0.15)
        or (mad_drop >= 0.05 and rel_drop >= 0.22 and motion_mag >= 1.5)
    )

    # Structure fallback. Photometric MAD only ranks candidates when the residual has dynamic range;
    # on a dark silhouette / flat monochrome close-up / hue-exposure swing it does not, so every
    # candidate ties identity and the plate reads as a 0px hold. When photo evidence is weak but the
    # frames still carry edges *and* those edges changed, measure the move on the structure maps and
    # gate it with the same scale/offset/rotation envelope as every other candidate.
    # Whether the winning model actually solved roll matters: the template / phase / translation-LK
    # families are zero-rotation by construction, so on a rolling plate they explain only the
    # pan+zoom part and leave the roll residual in `best_mad`. A large residual under a model that
    # cannot express rotation is exactly the case the structure pass exists to answer.
    rot_unsolved = abs(float(best_params[3])) < 0.5
    need_structure = (not accepted) or rel_drop < 0.10
    if not need_structure:
        if rot_unsolved and rel_drop < 0.70 and best_mad > max(3.5, mad_id_base * 0.25):
            need_structure = True
        elif best_mad > max(6.0, mad_id_base * 0.55):
            # A global grade/relight keeps a large residual under *any* warp, so a MAD win no
            # longer proves the geometry: let structure re-measure the same pair.
            need_structure = True
        elif motion_mag < 1.2 and abs(best_params[2] - 1.0) < 0.02 and abs(best_params[3]) < 0.5:
            # Near-identity photo answer: only worth overriding when the edges really changed.
            need_structure = _structure_change_hint(gray_a, gray_b, mask_u8)
    structure: dict[str, Any] | None = None
    if need_structure:
        structure = _register_structure_pair(gray_a, gray_b, mask_u8, roi_bbox)
    # Score the structure warp on the same photometric residual every candidate used. Edge NCC can be
    # fooled by a repeating contour, while a solved roll can only be trusted if the gray warp that
    # carries it explains clearly more of the residual than the zero-rotation answer did.
    structure_mad: float | None = None
    if structure is not None:
        s_mad, _, _ = _photometric_warp_mad(
            eval_blur_a,
            eval_blur_b,
            mask_u8,
            mask_dst,
            float(structure["dx"]),
            float(structure["dy"]),
            float(structure["scale"]),
            float(structure["rot"]),
            min_overlap_frac=min_ov,
            same_support_id=(not is_localized_roi),
        )
        if np.isfinite(s_mad) and s_mad < 1e8:
            structure_mad = float(s_mad)
    structure_ok = bool(
        structure is not None
        and structure["gain"] >= STRUCTURE_MIN_GAIN
        and structure["corr"] >= STRUCTURE_MIN_CORR
        and structure["corr"] > structure["corrId"]
    )
    # A photometric candidate can lower MAD while pointing at the wrong geometry, because the
    # color change contributes a residual that the warp cannot touch. Structure only outvotes it
    # when it explains clearly more of the edges and the photo residual is still large.
    structure_decisive = bool(
        structure_ok
        and (
            (
                structure["corr"] >= 0.40
                and structure["gain"] >= 0.12
                and best_mad > max(4.5, best_id_mad * 0.45)
            )
            # Roll the winning zero-rotation model structurally cannot carry: the structure warp
            # adds a real rotation and collapses the gray residual, so it wins on both channels.
            or (
                structure_mad is not None
                and abs(float(structure["rot"])) >= 2.0
                and abs(float(structure["rot"]) - float(best_params[3])) >= 2.0
                and structure["corr"] >= 0.35
                and best_mad > max(3.5, best_id_mad * 0.25)
                and structure_mad <= best_mad * 0.82
            )
        )
    )
    if structure is not None and structure_ok and (not accepted or structure_decisive):
        return {
            "dx": float(structure["dx"]),
            "dy": float(structure["dy"]),
            "scale": float(structure["scale"]),
            "rot": float(structure["rot"]),
            "madId": round(mad_id_base, 3),
            "madBest": round(
                structure_mad
                if structure_mad is not None
                else (best_mad if best_name != "identity" else mad_id_base),
                3,
            ),
            "improved": True,
            "method": "edge_structure",
            "conf": round(max(0.30, min(0.90, 0.38 + structure["gain"] * 1.2)), 3),
            "structureGain": structure["gain"],
            "structureCorr": structure["corr"],
        }
    if not accepted:
        return {
            "dx": 0.0,
            "dy": 0.0,
            "scale": 1.0,
            "rot": 0.0,
            "madId": round(mad_id_base, 3),
            "madBest": round(mad_id_base, 3),
            "improved": False,
            "method": "identity",
            "conf": 0.85 if mad_id_base <= 4.0 else 0.40,
        }

    bdx, bdy, bsc, brt = best_params
    conf = max(0.2, min(1.0, rel_drop * 1.4 + (0.2 if best_mad < 4.5 else 0.0)))
    return {
        "dx": float(bdx),
        "dy": float(bdy),
        "scale": float(bsc),
        "rot": float(brt),
        "madId": round(mad_id_base, 3),
        "madBest": round(best_mad, 3),
        "improved": True,
        "method": best_name,
        "conf": round(conf, 3),
    }


def _fit_curve_endpoints(
    ts: np.ndarray,
    vals: np.ndarray,
    weights: np.ndarray,
    f0: int,
    f1: int,
    ease: str,
) -> tuple[float, float, float]:
    """Weighted least-squares endpoint fit for `[f0..f1]` under `linear` or Hermite `smooth`."""
    span = float(max(1, f1 - f0))
    u = np.clip((ts - f0) / span, 0.0, 1.0)
    phi = (u * u * (3.0 - 2.0 * u)) if ease == "smooth" else u
    A = np.stack([1.0 - phi, phi], axis=1)
    sw = np.sqrt(np.maximum(1e-4, weights))
    Aw = A * sw[:, None]
    vw = vals * sw
    coef, _, _, _ = np.linalg.lstsq(Aw, vw, rcond=None)
    v0, v1 = float(coef[0]), float(coef[1])
    pred = (1.0 - phi) * v0 + phi * v1
    rms = float(np.sqrt(np.average((vals - pred) ** 2, weights=np.maximum(1e-4, weights))))
    return v0, v1, rms


def _fit_piecewise_knots(
    ts: np.ndarray,
    vals: np.ndarray,
    weights: np.ndarray,
    knots: list[int],
) -> tuple[list[float], float]:
    """Fit piecewise-linear knot values `[v_k]` minimizing weighted squared error."""
    k = len(knots)
    B = np.zeros((len(ts), k), dtype=np.float64)
    for j in range(k - 1):
        a, b = float(knots[j]), float(knots[j + 1])
        span = max(1.0, b - a)
        mask = (ts >= a) & (ts <= b if j == k - 2 else ts < b)
        u = np.clip((ts[mask] - a) / span, 0.0, 1.0)
        B[mask, j] += 1.0 - u
        B[mask, j + 1] += u
    sw = np.sqrt(np.maximum(1e-4, weights))
    coef, _, _, _ = np.linalg.lstsq(B * sw[:, None], vals * sw, rcond=None)
    pred = B @ coef
    rms = float(np.sqrt(np.average((vals - pred) ** 2, weights=np.maximum(1e-4, weights))))
    return [float(c) for c in coef], rms


def _detect_flash_spike_indices(grays_small: list[np.ndarray], s_sub_y: int) -> set[int]:
    """Identify transient flash/bloom spike frames (|mean - median| >= 28) without flagging gentle fades."""
    n = len(grays_small)
    if n < 3:
        return set()
    lumas = np.array([float(np.mean(g[:s_sub_y])) for g in grays_small], dtype=np.float64)
    med = float(np.median(lumas))
    dls = np.diff(lumas)
    max_abs_dl = float(np.max(np.abs(dls))) if len(dls) > 0 else 0.0
    is_steady_fade = False
    if n >= 5 and max_abs_dl < 22.0 and float(np.std(lumas)) > 1.0:
        pos_frac = float(np.mean(dls >= -1.0))
        neg_frac = float(np.mean(dls <= 1.0))
        ts_idx = np.arange(n, dtype=np.float64)
        corr = abs(float(np.corrcoef(ts_idx, lumas)[0, 1]))
        if (pos_frac >= 0.80 or neg_frac >= 0.80) and corr >= 0.94:
            is_steady_fade = True
    if is_steady_fade:
        return set()
    return {t for t in range(n) if abs(float(lumas[t]) - med) >= 28.0}


def _normalize_low_light_gray(gray: np.ndarray) -> np.ndarray:
    """Contrast-stretch very dark, low-dynamic-range frames before registration.

    Smoke/underlit coverage carries real structure inside a 10..40 luma band. Without a stretch
    the KLT support collapses, so a genuine push-in reads as static (S12) or as random noise.
    Only low-range dark frames are touched, so normally exposed footage passes through unchanged.
    """
    if gray.size == 0:
        return gray
    lo, hi = np.percentile(gray, (2.0, 98.0))
    if float(gray.mean()) >= 60.0 or float(hi - lo) >= 90.0 or float(gray.std()) < 2.0:
        return gray
    stretched = (gray.astype(np.float32) - float(lo)) * (255.0 / max(1.0, float(hi - lo)))
    return np.clip(stretched, 0.0, 255.0).astype(np.uint8)


def _coerce_frame_deltas(raw: Iterable[float], n: int) -> np.ndarray:
    """Map a caller-supplied delta profile onto `frame_deltas[t]` (delta *into* frame `t`)."""
    vals = np.asarray([float(v) for v in raw], dtype=np.float64)
    out = np.zeros(n, dtype=np.float64)
    if vals.size >= n:
        out[:] = vals[:n]
    elif vals.size == n - 1:
        out[1:] = vals
    elif vals.size > 0:
        idx = np.linspace(0.0, float(vals.size - 1), num=n)
        out[:] = np.interp(idx, np.arange(vals.size, dtype=np.float64), vals)
    return np.nan_to_num(out, nan=0.0, posinf=0.0, neginf=0.0)


def _photometric_frame_deltas(blurs: list[np.ndarray], mask_bool: np.ndarray) -> np.ndarray:
    """Per-frame blurred-luma delta inside the tracked region (ignores subtitle/watermark bands)."""
    n = len(blurs)
    deltas = np.zeros(n, dtype=np.float64)
    if n <= 1:
        return deltas
    support = mask_bool if np.any(mask_bool) else np.ones(blurs[0].shape[:2], dtype=bool)
    for t in range(1, n):
        diff = blurs[t][support] - blurs[t - 1][support]
        deltas[t] = float(np.mean(np.abs(diff))) if diff.size else 0.0
    return deltas


def _burst_transition_frames(
    frame_deltas: np.ndarray,
    flash_set: set[int],
    hold_set: set[int],
) -> list[int]:
    """Return velocity onset / peak / settle frames of rapid motion bursts.

    A whip-pan or acceleration burst shows up as a short run of large frame-to-frame deltas.
    Fitting only the shot endpoints turns that run into a constant-velocity ramp, so the fit
    needs explicit knots where the velocity rises, peaks, and settles.
    """
    n = len(frame_deltas)
    if n < 4:
        return []
    candidates = [t for t in range(1, n) if t not in flash_set and (t - 1) not in flash_set]
    if not candidates:
        return []
    vals = np.asarray([frame_deltas[t] for t in candidates], dtype=np.float64)
    mean_d = float(vals.mean())
    peak_d = float(vals.max())
    if peak_d < BURST_MIN_DELTA:
        return []
    thresh = max(BURST_MIN_DELTA, mean_d * 1.45, peak_d * BURST_PEAK_FRAC)
    peak_set = {t for t in candidates if frame_deltas[t] >= thresh}
    # A burst is a *minority* event. A steady pan (or 24fps pulldown cadence) has most frames at
    # the peak delta; treating that as a burst would slice a constant-velocity move into knots.
    if len(peak_set) > max(2, (n - 1) // 3):
        return []

    def _free(frame: int) -> int | None:
        """Nudge a knot off a true hold/flash so hold-gate validation never sees motion on a held frame."""
        for cand in (frame, frame - 1, frame + 1):
            if 0 < cand < n and cand not in hold_set and cand not in flash_set:
                return cand
        return None

    frames: list[int] = []
    for t in sorted(peak_set):
        if (t - 1) in peak_set:
            continue  # only start at a run onset
        run = [t]
        while run[-1] + 1 in peak_set:
            run.append(run[-1] + 1)
        peak_t = max(run, key=lambda k: float(frame_deltas[k]))
        for cand in (run[0] - 1, peak_t, run[-1] + 1):
            snapped = _free(int(cand))
            if snapped is not None and snapped not in frames:
                frames.append(snapped)
    return sorted(frames)


def _limit_knots(knots: list[int], burst_frames: list[int], max_knots: int) -> list[int]:
    """Keep endpoints plus the highest-priority interior knots (burst frames outrank RMS knots)."""
    ordered = sorted({int(k) for k in knots})
    if len(ordered) <= max_knots:
        return ordered
    keep = {ordered[0], ordered[-1]}
    burst = set(int(k) for k in burst_frames)
    ranked = sorted(ordered[1:-1], key=lambda k: (0 if k in burst else 1, k))
    for k in ranked:
        if len(keep) >= max_knots:
            break
        keep.add(k)
    return sorted(keep)


def _structure_curve_support(
    grays: list[np.ndarray],
    mask_u8: np.ndarray,
    traj: list[dict[str, Any]],
    sample_frames: list[int],
    anchor_local: int,
    work_scale: float,
) -> tuple[float, float] | None:
    """Mean structure NCC of identity vs the fitted curve (identity_corr, curve_corr).

    The last honesty gate in `fit_parametric_motion` rejects a curve that does not improve on
    identity photometrically. On a hue/exposure swing the grayscale residual cannot show that
    improvement even when the geometry clearly moved, so the same comparison is made on structure
    maps and only that gate is allowed to be satisfied by geometry.

    Both scores are always measured on the same support: when the tracked ROI's edge overlap
    collapses (a strong push or roll moving a small mask off itself), the pair is re-scored on the
    full frame instead of reporting a pair of zeros as "no evidence".
    """
    if not sample_frames:
        return None
    anchor_map = _structure_map(grays[anchor_local])
    if float(anchor_map.mean()) < STRUCTURE_MIN_EDGE_FRAC * 0.5:
        return None
    full_mask = np.full(mask_u8.shape, 255, dtype=np.uint8)
    id_vals: list[float] = []
    curve_vals: list[float] = []
    for t in sample_frames:
        if t == anchor_local:
            continue
        frame_map = _structure_map(grays[t])
        id_corr = _structure_ncc(anchor_map, frame_map, mask_u8)
        point = traj[t]
        curve_corr = _structure_ncc(
            anchor_map,
            frame_map,
            mask_u8,
            float(point["offsetX"]) * work_scale,
            float(point["offsetY"]) * work_scale,
            float(point["scale"]),
            float(point["rot"]),
        )
        # A localized ROI that shrinks past the mask (or a strong push that moves it out from under
        # itself) collapses *both* scores to 0.0, which would read as "no structural evidence" for a
        # geometrically correct curve. Re-measure the pair on the full frame so the two scores stay
        # normalized to the same support and only the geometry can decide between them.
        if id_corr <= 1e-6 or curve_corr <= 1e-6:
            id_full = _structure_ncc(anchor_map, frame_map, full_mask)
            curve_full = _structure_ncc(
                anchor_map,
                frame_map,
                full_mask,
                float(point["offsetX"]) * work_scale,
                float(point["offsetY"]) * work_scale,
                float(point["scale"]),
                float(point["rot"]),
            )
            if id_full > 1e-6 or curve_full > 1e-6:
                id_corr, curve_corr = id_full, curve_full
        id_vals.append(id_corr)
        curve_vals.append(curve_corr)
    if not id_vals:
        return None
    return float(np.mean(id_vals)), float(np.mean(curve_vals))


def fit_parametric_motion(
    frames_rgb: list[np.ndarray],
    anchor_local: int = 0,
    true_holds: Iterable[int] = (),
    sub_y: int | None = None,
    mask: np.ndarray | None = None,
    anchor_zero: bool = True,
    dst_masks: list[np.ndarray] | None = None,
    frame_deltas: Iterable[float] | None = None,
) -> dict[str, Any]:
    """Direct anchor-relative parametric motion solver (`static`, `2-4 key smooth/linear`, `stepped`, `low_confidence`).

    Avoids chained `t-1 -> t` optical-flow accumulation jitter by aligning sample frames directly to
    `anchor_local` (with single-hop bridging only for large low-overlap shifts), photometrically gating
    every candidate warp against identity, and fitting the simplest curve (`static`, `smooth`, `stepped`).

    ``frame_deltas`` may carry the shot's per-frame photometric delta profile; when omitted it is
    measured inside the shot. Either way, burst transition frames (velocity onset / peak / settle) are
    sampled and forced into the knot set so rapid acceleration survives instead of being smoothed
    into a constant-velocity ramp.
    """
    n = len(frames_rgb)
    if n == 0:
        return {
            "mode": "static",
            "confidence": 1.0,
            "keyframes": [],
            "trajectory": [],
            "metrics": {"sampleCount": 0, "rmsPx": 0.0},
        }
    anchor_local = max(0, min(n - 1, int(anchor_local)))
    h, w = frames_rgb[0].shape[:2]
    if sub_y is None:
        sub_y = detect_subtitle_band(frames_rgb)

    # Work at <= 640px wide for fast deterministic registration
    work_scale = min(1.0, 640.0 / max(1, w))
    sw, sh = max(64, int(round(w * work_scale))), max(48, int(round(h * work_scale)))
    s_sub_y = max(1, min(sh, int(round(sub_y * sh / max(1, h)))))
    inv_scale = 1.0 / work_scale

    grays = []
    for fr in frames_rgb:
        small = cv2.resize(fr, (sw, sh), interpolation=cv2.INTER_AREA)
        grays.append(_normalize_low_light_gray(cv2.cvtColor(small, cv2.COLOR_RGB2GRAY)))

    flashes = detect_shot_flash_beats(frames_rgb, sub_y=sub_y)
    flash_set = {int(fl["localFrame"]) for fl in flashes} | _detect_flash_spike_indices(grays, s_sub_y)
    if anchor_local in flash_set:
        clean_candidates = [t for t in range(n) if t not in flash_set]
        if clean_candidates:
            anchor_local = min(clean_candidates, key=lambda t: (abs(t - anchor_local), t))

    if mask is not None:
        m_resized = cv2.resize(mask.astype(np.uint8), (sw, sh), interpolation=cv2.INTER_NEAREST)
        mask_bool = m_resized > 0
    else:
        mask_bool = np.ones((sh, sw), dtype=bool)
    mask_bool[s_sub_y:, :] = False
    # Exclude default top-left corner watermark zone on unmasked full-frame tracking
    is_localized = mask is not None and float(np.count_nonzero(mask_bool)) < 0.55 * (s_sub_y * sw)
    if mask is None:
        wm_w = max(1, int(round(DEFAULT_WATERMARK_BOX[0] * sw / max(1, w))))
        wm_h = max(1, int(round(DEFAULT_WATERMARK_BOX[1] * sh / max(1, h))))
        mask_bool[:wm_h, :wm_w] = False

    mask_u8 = (mask_bool.astype(np.uint8) * 255)
    ys_m, xs_m = np.where(mask_bool)
    if len(xs_m) < 40:
        return {
            "mode": "static",
            "confidence": 0.9,
            "keyframes": [{"f": 0, "ease": "hold", "offsetX": 0.0, "offsetY": 0.0, "scale": 1.0, "rot": 0.0}],
            "trajectory": eval_parametric_keyframes([], n),
            "metrics": {"sampleCount": 0, "rmsPx": 0.0, "note": "empty_mask"},
        }
    roi_bbox = (int(xs_m.min()), int(ys_m.min()), int(xs_m.max()) + 1, int(ys_m.max()) + 1)

    dst_masks_small: list[np.ndarray] | None = None
    if dst_masks is not None and len(dst_masks) == n:
        dst_masks_small = []
        for dm in dst_masks:
            dm_s = cv2.resize(dm.astype(np.uint8), (sw, sh), interpolation=cv2.INTER_NEAREST)
            dm_s[s_sub_y:, :] = 0
            dst_masks_small.append((dm_s > 0).astype(np.uint8) * 255)

    is_halftone = _has_periodic_halftone(grays[anchor_local], mask_u8)
    blur_sigma = 2.5 if is_halftone else 1.4
    blurs = [cv2.GaussianBlur(g.astype(np.float32), (0, 0), sigmaX=blur_sigma, sigmaY=blur_sigma) for g in grays]

    hold_set = {int(t) for t in true_holds if 0 < int(t) < n and int(t) not in flash_set}
    valid_frames = [t for t in range(n) if t not in flash_set]
    if not valid_frames:
        valid_frames = list(range(n))

    # Burst transitions must be measured, not extrapolated: sample the velocity onset, peak and
    # settle frames before choosing knots.
    if frame_deltas is not None:
        delta_profile = _coerce_frame_deltas(frame_deltas, n)
    else:
        delta_profile = _photometric_frame_deltas(blurs, mask_bool)
    burst_frames = _burst_transition_frames(delta_profile, flash_set, hold_set)

    # Select dense or ~16 representative sample frames including endpoints & hold transitions
    if len(valid_frames) <= 20:
        sample_idx = list(valid_frames)
    else:
        grid = np.linspace(0, len(valid_frames) - 1, num=16)
        sample_set = {valid_frames[int(round(pos))] for pos in grid}
        sample_set.add(anchor_local)
        # Burst frames come before hold transitions: a held frame carries no motion evidence,
        # while the burst run is exactly what the knot set must measure.
        for b_f in burst_frames:
            for cand in (b_f - 1, b_f, b_f + 1):
                if cand in valid_frames and len(sample_set) < 34:
                    sample_set.add(cand)
        for h_f in hold_set:
            if h_f - 1 in valid_frames:
                sample_set.add(h_f - 1)
            if h_f in valid_frames:
                sample_set.add(h_f)
        sample_idx = sorted(sample_set)

    # Direct alignment against anchor_local (ordered outward from anchor so single-hop bridge works cleanly)
    samples: dict[int, dict[str, Any]] = {}
    samples[anchor_local] = {
        "dx": 0.0, "dy": 0.0, "scale": 1.0, "rot": 0.0,
        "madId": 0.0, "madBest": 0.0, "improved": True, "conf": 1.0, "method": "anchor",
    }

    ordered_targets = sorted(
        [t for t in sample_idx if t != anchor_local],
        key=lambda t: (abs(t - anchor_local), t),
    )
    bridge_pool = [anchor_local]
    for t in ordered_targets:
        dst_m_t = dst_masks_small[t] if dst_masks_small is not None else None
        res = _register_pair_direct(
            grays[anchor_local], blurs[anchor_local], grays[t], blurs[t],
            mask_u8, roi_bbox, is_localized_roi=is_localized,
            dst_mask_u8=dst_m_t, is_halftone=is_halftone,
        )
        # Single-hop bridge if far frame moved or scaled too far for direct ROI overlap
        big_shift = (
            abs(res["dx"]) > 0.22 * sw
            or abs(res["dy"]) > 0.22 * sh
            or abs(res["scale"] - 1.0) >= 0.08
        )
        if (not res["improved"] or big_shift) and len(bridge_pool) > 1:
            ref = min(bridge_pool[1:], key=lambda r: abs(r - t))
            ref_s = samples[ref]
            if is_localized:
                M_ref = cv2.getRotationMatrix2D((sw * 0.5, sh * 0.5), -float(ref_s["rot"]), float(ref_s["scale"]))
                M_ref[0, 2] += float(ref_s["dx"])
                M_ref[1, 2] += float(ref_s["dy"])
                hop_mask = cv2.warpAffine(mask_u8, M_ref, (sw, sh), flags=cv2.INTER_NEAREST, borderValue=0)
                hys, hxs = np.where(hop_mask > 127)
                if len(hxs) < 32 and dst_masks_small is not None:
                    hop_mask = dst_masks_small[ref]
                    hys, hxs = np.where(hop_mask > 127)
                if len(hxs) >= 32:
                    hop_bbox = (int(hxs.min()), int(hys.min()), int(hxs.max()) + 1, int(hys.max()) + 1)
                    res_hop = _register_pair_direct(
                        grays[ref], blurs[ref], grays[t], blurs[t],
                        hop_mask, hop_bbox, is_localized_roi=True,
                        dst_mask_u8=dst_m_t, is_halftone=is_halftone,
                    )
                else:
                    res_hop = {"improved": False}
            else:
                res_hop = _register_pair_direct(
                    grays[ref], blurs[ref], grays[t], blurs[t],
                    mask_u8, roi_bbox, is_localized_roi=False,
                    is_halftone=is_halftone,
                )
            if res_hop["improved"] and (not res["improved"] or res_hop["madBest"] < res["madBest"]):
                # Compose canvas-center transforms: (dx2, sc2, rt2) o (dx1, sc1, rt1)
                rt_rad = math.radians(float(res_hop["rot"]))
                cos_r, sin_r = math.cos(rt_rad), math.sin(rt_rad)
                c_dx = res_hop["scale"] * (ref_s["dx"] * cos_r - ref_s["dy"] * sin_r) + res_hop["dx"]
                c_dy = res_hop["scale"] * (ref_s["dx"] * sin_r + ref_s["dy"] * cos_r) + res_hop["dy"]
                c_scale = float(ref_s["scale"]) * float(res_hop["scale"])
                max_loc_disp = 0.65 * math.hypot(sw, sh)
                # Bridging compounds two registrations, so it needs its own envelope check: three
                # chained 3.6x hops are 46x, which is how a textureless clip used to reach 2400x.
                bridge_ok = (
                    SCALE_FLOOR <= c_scale <= SCALE_CEIL
                    and abs(c_dx) <= MAX_OFFSET_FRAC * sw
                    and abs(c_dy) <= MAX_OFFSET_FRAC * sh
                    and math.hypot(c_dx, c_dy) <= max_loc_disp
                    and res_hop["conf"] >= 0.25
                )
                if bridge_ok:
                    res = {
                        "dx": c_dx,
                        "dy": c_dy,
                        "scale": c_scale,
                        "rot": ref_s["rot"] + res_hop["rot"],
                        "madId": res["madId"],
                        "madBest": res_hop["madBest"],
                        "improved": True,
                        "method": f"bridge({ref})",
                        "conf": round(res_hop["conf"] * 0.85, 3),
                    }
        samples[t] = res
        if (
            res["improved"]
            and (not is_localized or res["conf"] >= 0.35)
            and (abs(res["dx"]) > 1.0 or abs(res["dy"]) > 1.0 or abs(res["scale"] - 1.0) >= 0.08)
        ):
            bridge_pool.append(t)

    # Convert to full-res coordinates
    rows = []
    methods: list[str] = []
    for t in sorted(samples.keys()):
        s = samples[t]
        rows.append((
            t,
            s["dx"] * inv_scale,
            s["dy"] * inv_scale,
            s["scale"],
            s["rot"],
            s["conf"],
            s["improved"],
            s["madId"],
            s["madBest"],
        ))
        methods.append(str(s.get("method", "")))

    ts = np.array([r[0] for r in rows], dtype=np.float64)
    dxs = np.array([r[1] for r in rows], dtype=np.float64)
    dys = np.array([r[2] for r in rows], dtype=np.float64)
    scs = np.array([r[3] for r in rows], dtype=np.float64)
    rts = np.array([r[4] for r in rows], dtype=np.float64)
    wts = np.array([r[5] for r in rows], dtype=np.float64)
    imps = np.array([r[6] for r in rows], dtype=bool)
    mads = np.array([r[8] for r in rows], dtype=np.float64)

    # Reject samples that violate the plate envelope before they can drag the least-squares curve
    # endpoints (a single 0.26x or 2.79x sample at the last knot used to extrapolate the whole
    # shot into a 2400x "zoom"). Neutralize the sample and zero its fit weight.
    max_off_x_full = MAX_OFFSET_FRAC * float(w)
    max_off_y_full = MAX_OFFSET_FRAC * float(sub_y or h)
    for i in range(len(ts)):
        if int(ts[i]) == anchor_local:
            continue
        outside = (
            not (SCALE_FLOOR <= float(scs[i]) <= SCALE_CEIL)
            or abs(float(dxs[i])) > max_off_x_full
            or abs(float(dys[i])) > max_off_y_full
        )
        if outside:
            dxs[i], dys[i], scs[i], rts[i] = 0.0, 0.0, 1.0, 0.0
            wts[i] = 1e-3  # effectively excluded, but keeps weighted averages well defined
            imps[i] = False

    # Roll is fitted from its own evidence. Template / phase / translation-only LK answers are
    # zero-rotation by construction, so their 0 deg means "roll not solved", not "no roll": when the
    # frames carrying a solved roll agree on a consistent curve and such a sample's own photo
    # residual is far worse, its 0 must not flatten the fitted rotation endpoint. Only the rot
    # channel is down-weighted; pan and scale keep their own weights.
    rot_w = wts.copy()
    roll_solved = np.array(
        [any(m.startswith(p) for p in ("lk_sim", "edge_structure", "bridge")) for m in methods],
        dtype=bool,
    )
    roll_ref = roll_solved & imps & (wts > 1e-2) & (np.abs(rts) >= 0.8)
    degenerate_roll = np.zeros(len(ts), dtype=bool)
    if int(np.sum(roll_ref)) >= 2:
        ref_ts, ref_rt, ref_w = ts[roll_ref], rts[roll_ref], np.maximum(1e-3, wts[roll_ref])
        sref = np.sqrt(ref_w)
        if len(ref_ts) >= 3:
            design = np.stack([np.ones_like(ref_ts), ref_ts], axis=1) * sref[:, None]
            coef, _, _, _ = np.linalg.lstsq(design, ref_rt * sref, rcond=None)
            roll_pred = float(coef[0]) + float(coef[1]) * ts
        else:
            roll_pred = np.full(len(ts), float(np.mean(ref_rt)))
        ref_mad = float(np.median(mads[roll_ref]))
        degenerate_roll = (
            (~roll_solved)
            & (ts != anchor_local)
            & (np.abs(rts) < 0.5)
            & (np.abs(roll_pred) >= 1.2)
            & (mads > max(3.5, ref_mad * 1.5))
        )
        rot_w[degenerate_roll] = 1e-3

    moving_sig = (np.hypot(dxs, dys) >= 1.8) | (np.abs(scs - 1.0) >= 0.015) | (np.abs(rts) >= 0.6)
    non_anchor_moving = int(np.sum(moving_sig & (ts != anchor_local)))

    def _emit_static(mode_name: str, conf: float, note: str = "") -> dict[str, Any]:
        keys = [{"f": 0, "ease": "hold", "offsetX": 0.0, "offsetY": 0.0, "scale": 1.0, "rot": 0.0}]
        traj = eval_parametric_keyframes(keys, n)
        return {
            "mode": mode_name,
            "confidence": round(conf, 3),
            "keyframes": keys,
            "trajectory": traj,
            "smoothness": measure_track_smoothness(
                [{"px": p["offsetX"], "py": p["offsetY"], "rot": p["rot"]} for p in traj]
            ),
            "metrics": {"sampleCount": len(rows), "rmsPx": 0.0, "note": note},
        }

    if non_anchor_moving < 2 and not (len(rows) == 2 and non_anchor_moving == 1):
        static_mads = [r[7] for r in rows if r[0] != anchor_local]
        mean_static_mad = float(np.mean(static_mads)) if static_mads else 0.0
        conf = 0.95 if mean_static_mad < 4.5 else 0.72
        return _emit_static("static", conf, "below_motion_threshold")

    # Detect contiguous smooth-active window (excluding leading/trailing holds)
    # Also check if stepped holds split the shot cleanly without long moving spans
    active_steps = [t for t in range(1, n) if t not in hold_set and t not in flash_set]
    move_runs = 0
    cur_run = 0
    max_move_run = 0
    for t in range(1, n):
        if t not in hold_set:
            cur_run += 1
            max_move_run = max(max_move_run, cur_run)
        else:
            if cur_run > 0:
                move_runs += 1
            cur_run = 0
    if cur_run > 0:
        move_runs += 1

    # Candidate A: Stepped plateaus along true_holds
    stepped_keys: list[dict] | None = None
    rms_stepped = 1e9
    if hold_set and max_move_run <= 2:
        beats = [0] + sorted(t for t in range(1, n) if t not in hold_set)
        stepped_keys = []
        pred_step = np.zeros(len(ts), dtype=np.float64)
        pred_step_y = np.zeros(len(ts), dtype=np.float64)
        pred_step_s = np.ones(len(ts), dtype=np.float64)
        pred_step_r = np.zeros(len(ts), dtype=np.float64)
        for bi, b0 in enumerate(beats):
            b1 = (beats[bi + 1] - 1) if bi + 1 < len(beats) else (n - 1)
            in_p = (ts >= b0) & (ts <= b1)
            if np.any(in_p):
                vx = float(np.median(dxs[in_p]))
                vy = float(np.median(dys[in_p]))
                vs = float(np.median(scs[in_p]))
                vr = float(np.median(rts[in_p]))
                pred_step[in_p] = vx
                pred_step_y[in_p] = vy
                pred_step_s[in_p] = vs
                pred_step_r[in_p] = vr
            else:
                prev_k = stepped_keys[-1] if stepped_keys else {"offsetX": 0.0, "offsetY": 0.0, "scale": 1.0, "rot": 0.0}
                vx, vy, vs, vr = prev_k["offsetX"], prev_k["offsetY"], prev_k["scale"], prev_k["rot"]
            stepped_keys.append({
                "f": int(b0), "ease": "hold",
                "offsetX": round(vx, 3), "offsetY": round(vy, 3), "scale": round(vs, 5), "rot": round(vr, 3),
            })
        rms_stepped = float(np.sqrt(np.average((dxs - pred_step) ** 2 + (dys - pred_step_y) ** 2, weights=wts)))

    # Candidate B: Smooth/linear parametric fit over active window [m0..m1]
    m0 = 0
    while m0 + 1 < n and (m0 + 1) in hold_set:
        m0 += 1
    m1 = n - 1
    while m1 > m0 + 1 and m1 in hold_set:
        m1 -= 1

    in_win = (ts >= m0) & (ts <= m1)
    if np.sum(in_win) < 2:
        m0, m1 = 0, n - 1
        in_win = np.ones(len(ts), dtype=bool)
    wt_ts = ts[in_win]
    wt_w = wts[in_win]
    wt_rw = rot_w[in_win]

    # Both endpoint knots must be supported by a measured sample. A knot past the last sampled
    # frame has nothing pulling on it in the least-squares solve, so it keeps the design default
    # (0, 0, 1.0, 0.0) and the plate would snap back to the origin on the shot's final frame.
    # Trailing frames that never registered (bloom/flash) or were never sampled therefore end the
    # fit window here; `_smooth_keys_for` holds that last solved value through to `n - 1`.
    if len(wt_ts) > 0:
        m0 = max(m0, int(wt_ts[0]))
        if m1 > m0:
            m1 = min(m1, int(wt_ts[-1]))

    best_ease = "linear"
    best_knots = [m0, m1]
    kx_0, kx_1, rms_lin_x = _fit_curve_endpoints(wt_ts, dxs[in_win], wt_w, m0, m1, "linear")
    ky_0, ky_1, rms_lin_y = _fit_curve_endpoints(wt_ts, dys[in_win], wt_w, m0, m1, "linear")
    ks_0, ks_1, rms_lin_s = _fit_curve_endpoints(wt_ts, scs[in_win], wt_w, m0, m1, "linear")
    kr_0, kr_1, _ = _fit_curve_endpoints(wt_ts, rts[in_win], wt_rw, m0, m1, "linear")
    rms_lin = math.sqrt(rms_lin_x ** 2 + rms_lin_y ** 2 + (rms_lin_s * 250.0) ** 2)

    hx_0, hx_1, rms_sm_x = _fit_curve_endpoints(wt_ts, dxs[in_win], wt_w, m0, m1, "smooth")
    hy_0, hy_1, rms_sm_y = _fit_curve_endpoints(wt_ts, dys[in_win], wt_w, m0, m1, "smooth")
    hs_0, hs_1, rms_sm_s = _fit_curve_endpoints(wt_ts, scs[in_win], wt_w, m0, m1, "smooth")
    hr_0, hr_1, _ = _fit_curve_endpoints(wt_ts, rts[in_win], wt_rw, m0, m1, "smooth")
    rms_sm = math.sqrt(rms_sm_x ** 2 + rms_sm_y ** 2 + (rms_sm_s * 250.0) ** 2)

    if rms_sm + 0.15 < rms_lin:
        best_ease = "smooth"
        knot_vals = [(hx_0, hy_0, hs_0, hr_0), (hx_1, hy_1, hs_1, hr_1)]
        best_rms = rms_sm
    else:
        knot_vals = [(kx_0, ky_0, ks_0, kr_0), (kx_1, ky_1, ks_1, kr_1)]
        best_rms = rms_lin

    # Keep the simplest fitted curve. The 3rd/4th-knot and forced burst-knot passes are optional
    # refinements; when one of them pins a single noisy sample it must not invalidate a curve the
    # 2-knot fit already holds (the envelope retry below falls back to this state).
    base_knots, base_vals = list(best_knots), list(knot_vals)
    base_ease, base_rms = best_ease, best_rms

    # Only refine 2 -> 3 knots when an interior breakpoint cuts RMS dramatically (>= 28% AND >= 1.2px)
    min_seg = max(3, (m1 - m0) // 6)
    lo_int = max(m0 + min_seg, int(wt_ts[0]) + 1)
    hi_int = min(m1 - min_seg, int(wt_ts[-1]) - 1)
    interior = [int(t) for t in wt_ts if lo_int <= t <= hi_int]
    if best_rms > 1.2 and interior:
        best_3 = None
        for tk in interior:
            ks3 = [m0, tk, m1]
            vx3, rx = _fit_piecewise_knots(wt_ts, dxs[in_win], wt_w, ks3)
            vy3, ry = _fit_piecewise_knots(wt_ts, dys[in_win], wt_w, ks3)
            vs3, rs = _fit_piecewise_knots(wt_ts, scs[in_win], wt_w, ks3)
            vr3, _ = _fit_piecewise_knots(wt_ts, rts[in_win], wt_rw, ks3)
            r3 = math.sqrt(rx ** 2 + ry ** 2 + (rs * 250.0) ** 2)
            if best_3 is None or r3 < best_3[0]:
                best_3 = (r3, ks3, list(zip(vx3, vy3, vs3, vr3)))
        if best_3 is not None and best_3[0] <= best_rms * 0.72 and (best_rms - best_3[0]) >= 1.2:
            best_rms, best_knots, knot_vals = best_3
            best_ease = "linear"

            # Optional 3 -> 4 knot refinement under equally strict gate
            if best_rms > 1.2 and len(interior) >= 2:
                best_4 = None
                tk_mid = best_knots[1]
                for tk2 in interior:
                    if abs(tk2 - tk_mid) < min_seg:
                        continue
                    ks4 = sorted([m0, tk_mid, tk2, m1])
                    vx4, rx = _fit_piecewise_knots(wt_ts, dxs[in_win], wt_w, ks4)
                    vy4, ry = _fit_piecewise_knots(wt_ts, dys[in_win], wt_w, ks4)
                    vs4, rs = _fit_piecewise_knots(wt_ts, scs[in_win], wt_w, ks4)
                    vr4, _ = _fit_piecewise_knots(wt_ts, rts[in_win], wt_rw, ks4)
                    r4 = math.sqrt(rx ** 2 + ry ** 2 + (rs * 250.0) ** 2)
                    if best_4 is None or r4 < best_4[0]:
                        best_4 = (r4, ks4, list(zip(vx4, vy4, vs4, vr4)))
                if best_4 is not None and best_4[0] <= best_rms * 0.72 and (best_rms - best_4[0]) >= 1.2:
                    best_rms, best_knots, knot_vals = best_4

    # Burst timing pass: a whip-pan / acceleration burst is a short run of large deltas. Two
    # endpoint knots can only describe it as a constant-velocity ramp, which is why fitted beats
    # correlated negatively with the reference. Force knots at velocity onset, peak and settle so
    # the linear/ease segments change slope exactly where the footage does.
    burst_knots = sorted({int(k) for k in burst_frames if m0 < int(k) < m1})
    # Only force knots that have measured support nearby; an unsampled breakpoint would be left
    # unconstrained by the least-squares fit and inject a bogus zero-offset spike.
    sampled_t = [int(t) for t in wt_ts]
    if sampled_t and burst_knots:
        burst_knots = [
            k
            for k in burst_knots
            if sampled_t[0] <= k <= sampled_t[-1] and min(abs(k - s) for s in sampled_t) <= 3
        ]
    # A hold-stepped fit already reproduces frame-exact beats; forcing burst knots there would
    # replace the correct stepped mode with an equivalent smooth curve (and break step timing).
    stepped_explains = stepped_keys is not None and rms_stepped <= best_rms + 0.25
    if burst_knots and not stepped_explains and len(wt_ts) >= 4:
        merged = _limit_knots(sorted(set(best_knots) | set(burst_knots)), burst_knots, BURST_MAX_KNOTS)
        if len(merged) > len(best_knots):
            vx_b, rx_b = _fit_piecewise_knots(wt_ts, dxs[in_win], wt_w, merged)
            vy_b, ry_b = _fit_piecewise_knots(wt_ts, dys[in_win], wt_w, merged)
            vs_b, rs_b = _fit_piecewise_knots(wt_ts, scs[in_win], wt_w, merged)
            vr_b, _ = _fit_piecewise_knots(wt_ts, rts[in_win], wt_rw, merged)
            rms_burst = math.sqrt(rx_b ** 2 + ry_b ** 2 + (rs_b * 250.0) ** 2)
            # More knots cannot increase the least-squares residual, so accept unless the forced
            # breakpoints genuinely destabilize the curve (they never should by more than noise).
            if rms_burst <= best_rms * 1.15 + 0.5:
                best_rms = rms_burst
                best_knots = merged
                knot_vals = list(zip(vx_b, vy_b, vs_b, vr_b))
                best_ease = "linear"

    def _smooth_keys_for(
        knots: list[int],
        values: list[tuple[float, float, float, float]],
        ease: str,
    ) -> list[dict]:
        """Assemble keyframes from a knot set (endpoints, optional lead-in, and knot values)."""
        keys: list[dict] = []
        if m0 > 0:
            vx0, vy0, vs0, vr0 = values[0]
            keys.append({
                "f": 0, "ease": "hold",
                "offsetX": round(vx0, 3), "offsetY": round(vy0, 3), "scale": round(vs0, 5), "rot": round(vr0, 3),
            })
        for idx, (kf, (vx, vy, vs, vr)) in enumerate(zip(knots, values)):
            keys.append({
                "f": int(kf),
                "ease": "hold" if idx == len(knots) - 1 else ease,
                "offsetX": round(vx, 3), "offsetY": round(vy, 3), "scale": round(vs, 5), "rot": round(vr, 3),
            })
        return keys

    smooth_keys = _smooth_keys_for(best_knots, knot_vals, best_ease)

    if stepped_keys is not None and rms_stepped + 0.25 < best_rms:
        chosen_mode = "stepped"
        chosen_keys = stepped_keys
        final_rms = rms_stepped
    else:
        chosen_mode = "smooth"
        chosen_keys = smooth_keys
        final_rms = best_rms

    def _anchor_aligned(keys: list[dict]) -> list[dict]:
        """Shift/scale a key set so the pose anchor evaluates to identity (never mutates `keys`)."""
        if not anchor_zero:
            return [dict(k) for k in keys]
        probe = eval_parametric_keyframes(keys, n)[anchor_local]
        ax, ay, asc, art = probe["offsetX"], probe["offsetY"], max(1e-4, probe["scale"]), probe["rot"]
        return [
            {
                **k,
                "offsetX": round(float(k["offsetX"]) - ax, 3),
                "offsetY": round(float(k["offsetY"]) - ay, 3),
                "scale": round(float(k["scale"]) / asc, 5),
                "rot": round(float(k["rot"]) - art, 3),
            }
            for k in keys
        ]

    def _envelope_break(keys: list[dict]) -> str:
        """Name what makes `keys` impossible as this plate's track ('' when they are plausible)."""
        scales = [float(k["scale"]) for k in keys]
        if not scales:
            return ""
        if max(scales) / max(1e-6, min(scales)) > MAX_TOTAL_SCALE_SPAN:
            return "scale_span"
        for k in keys:
            if not (SCALE_FLOOR <= float(k["scale"]) <= SCALE_CEIL):
                return "scale"
            if abs(float(k["offsetX"])) > MAX_OFFSET_FRAC * float(w):
                return "offset_x"
            if abs(float(k["offsetY"])) > MAX_OFFSET_FRAC * float(sub_y or h):
                return "offset_y"
        return ""

    chosen_keys = _anchor_aligned(chosen_keys)

    # Envelope validation: least-squares endpoints are unconstrained, so a noisy sample set can
    # extrapolate to a negative scale or a pan several frame widths wide. Such a curve is a
    # registration hallucination; report it as low confidence rather than baking it into keys.
    refinement_note = ""
    if _envelope_break(chosen_keys):
        # A refinement that pins one bad sample (S19's snap frame read 0.36x where the 2-knot fit
        # saw a steady 11.8px drift) used to collapse the whole shot to `static`, which the planner
        # then reported as duplicate_layer_motion. Fall back to the simple fit when *it* is sane.
        refined = chosen_mode == "smooth" and (best_knots, knot_vals) != (base_knots, base_vals)
        if refined:
            fallback_keys = _anchor_aligned(_smooth_keys_for(base_knots, base_vals, base_ease))
            if not _envelope_break(fallback_keys):
                chosen_keys = fallback_keys
                final_rms = base_rms
                refinement_note = "refinement_outside_plate_envelope"
    if _envelope_break(chosen_keys):
        return _emit_static("low_confidence", 0.15, "implausible_parametric_envelope")

    key_scales = [float(k["scale"]) for k in chosen_keys]
    traj = eval_parametric_keyframes(chosen_keys, n)

    # Honesty & photometric curve verification against identity MAD
    mad_curve_vals = []
    mad_id_vals = []
    mad_overlap_vals = []
    for t in [int(r[0]) for r in rows if r[0] != anchor_local]:
        pt = traj[t]
        dst_bool_t = (
            (dst_masks_small[t] > 127)
            if (dst_masks_small is not None and is_localized and int(np.count_nonzero(dst_masks_small[t] > 127)) >= 32)
            else ((mask_u8 > 127) if not is_localized else np.ones((sh, sw), dtype=bool))
        )
        mw, mi, ov = _photometric_warp_mad(
            blurs[anchor_local], blurs[t], mask_u8,
            dst_bool_t,
            pt["offsetX"] * work_scale, pt["offsetY"] * work_scale,
            pt["scale"], pt["rot"],
            min_overlap_frac=0.55 if is_localized else 0.30,
            same_support_id=(not is_localized),
        )
        if mw < 1e8 and mi < 1e8:
            mad_curve_vals.append(mw)
            mad_id_vals.append(mi)
            mad_overlap_vals.append(float(ov))

    avg_mad_c = float(np.mean(mad_curve_vals)) if mad_curve_vals else 0.0
    avg_mad_id = float(np.mean(mad_id_vals)) if mad_id_vals else 0.0
    avg_overlap = float(np.mean(mad_overlap_vals)) if mad_overlap_vals else 0.0
    rel_curve_drop = (avg_mad_id - avg_mad_c) / max(1e-3, avg_mad_id)
    non_anchor_imps = sum(1 for r in rows if r[0] != anchor_local and r[6])
    inlier_frac = non_anchor_imps / max(1, len(rows) - 1)

    # Structure verification is only measured when the photometric one is inconclusive: on a hue or
    # exposure swing the grayscale residual has no dynamic range left to reward a correct curve.
    structure_support: tuple[float, float] | None = None
    if rel_curve_drop < 0.35:
        structure_support = _structure_curve_support(
            grays,
            mask_u8,
            traj,
            [int(r[0]) for r in rows if r[0] != anchor_local],
            anchor_local,
            work_scale,
        )
    structure_gain = (
        float(structure_support[1] - structure_support[0]) if structure_support is not None else 0.0
    )
    # Structure may satisfy this gate *instead of* photometry: a hue/relight swing leaves a large
    # irreducible grayscale residual, so a correct geometric curve can legitimately show almost no
    # MAD drop while clearly improving edge/contour alignment.
    structure_ok = bool(
        structure_support is not None
        and structure_support[1] >= 0.22
        and (
            structure_gain >= 0.04
            or (structure_support[1] >= 0.45 and structure_gain > 0.0)
        )
    )

    # Whole-frame BG underflow guard: a full-frame plate that shrinks below the canvas floor
    # (S24 reached 0.2643x) exposes every canvas corner. Only trust such a shrink when the curve
    # demonstrably explains the footage -- identity MAD must collapse by >= 35% over a large
    # overlap; otherwise fall back to a static BG instead of publishing an underflowing plate.
    whole_frame_track = (not is_localized) and float(np.count_nonzero(mask_bool)) >= 0.55 * (s_sub_y * sw)
    min_key_scale = min(key_scales) if key_scales else 1.0
    if whole_frame_track and min_key_scale < BG_WHOLE_FRAME_SCALE_FLOOR:
        if rel_curve_drop < BG_UNDERFLOW_MIN_MAD_DROP or avg_overlap < BG_UNDERFLOW_MIN_OVERLAP:
            return _emit_static(
                "low_confidence",
                max(0.15, min(0.42, rel_curve_drop)),
                "bg_canvas_underflow",
            )

    max_disp = max(
        max((math.hypot(p["offsetX"], p["offsetY"]) for p in traj), default=0.0),
        max((abs(p["scale"] - 1.0) * 100.0 for p in traj), default=0.0),
    )
    # A curve that still leaves a residual larger than a tenth of the frame, while explaining
    # almost none of the identity error, is a bad rig rather than hard footage.
    residual_outside_envelope = (
        final_rms > max(12.0, MAX_RMS_FRAC * math.hypot(float(w), float(sub_y or h)))
        and rel_curve_drop < 0.35
        and not structure_ok
    )
    if residual_outside_envelope:
        return _emit_static("low_confidence", 0.15, "residual_exceeds_frame_fraction")
    if max_disp >= 2.0 and avg_mad_id > 0.0 and not structure_ok and (
        rel_curve_drop < 0.03
        or (final_rms > 35.0 and rel_curve_drop < 0.12)
        or (rel_curve_drop < 0.06 and inlier_frac < 0.45)
    ):
        return _emit_static("low_confidence", max(0.15, min(0.42, inlier_frac)), "photometric_curve_did_not_improve_identity")

    res_score = max(0.0, 1.0 - final_rms / 10.0)
    mad_score = max(0.0, min(1.0, rel_curve_drop * 1.8))
    conf = max(0.25, min(1.0, 0.45 * inlier_frac + 0.35 * mad_score + 0.20 * res_score))
    if structure_ok and structure_support is not None:
        # Geometry verified on edges is evidence too, even when the grayscale residual stays flat.
        conf = max(conf, min(0.82, 0.40 + 0.45 * float(structure_support[1])))

    smooth_stats = measure_track_smoothness(
        [{"px": p["offsetX"], "py": p["offsetY"], "rot": p["rot"]} for p in traj]
    )
    metrics = {
        "sampleCount": len(rows),
        "inlierFrac": round(inlier_frac, 3),
        "rmsPx": round(final_rms, 3),
        "madIdMean": round(avg_mad_id, 3),
        "madCurveMean": round(avg_mad_c, 3),
        "madDropRatio": round(rel_curve_drop, 3),
    }
    if structure_support is not None:
        metrics["structureIdCorr"] = round(structure_support[0], 3)
        metrics["structureCurveCorr"] = round(structure_support[1], 3)
        metrics["structureGain"] = round(structure_gain, 3)
        metrics["structureSupport"] = structure_ok
    if refinement_note:
        metrics["note"] = refinement_note
    return {
        "mode": chosen_mode,
        "confidence": round(conf, 3),
        "keyframes": chosen_keys,
        "trajectory": traj,
        "smoothness": smooth_stats,
        "metrics": metrics,
    }


def project_3d_corners(
    cx: float,
    cy: float,
    w: float,
    h: float,
    rot_z_deg: float = 0.0,
    rotate_x_deg: float = 0.0,
    rotate_y_deg: float = 0.0,
    perspective: float = 900.0,
) -> np.ndarray:
    """Project a 2D plane of size `(w, h)` centered at `(cx, cy)` with 3D pitch/yaw/roll into 4 corners (TL, TR, BR, BL).

    Matches `AnimationEvaluator.Project3DCorners` in `Compositor.Core` verbatim.
    """
    rz = math.radians(float(rot_z_deg))
    cos_z, sin_z = math.cos(rz), math.sin(rz)
    rx = math.radians(max(-85.0, min(85.0, float(rotate_x_deg))))
    cos_x, sin_x = math.cos(rx), math.sin(rx)
    ry = math.radians(max(-85.0, min(85.0, float(rotate_y_deg))))
    cos_y, sin_y = math.cos(ry), math.sin(ry)
    focal = max(100.0, min(100_000.0, float(perspective)))
    locals_xy = [(-w * 0.5, -h * 0.5), (w * 0.5, -h * 0.5), (w * 0.5, h * 0.5), (-w * 0.5, h * 0.5)]
    out = np.zeros((4, 2), dtype=np.float32)
    for idx, (lx, ly) in enumerate(locals_xy):
        x1 = lx * cos_z - ly * sin_z
        y1 = lx * sin_z + ly * cos_z
        x2 = x1 * cos_y
        y2 = y1
        z2 = x1 * sin_y
        x3 = x2
        y3 = y2 * cos_x - z2 * sin_x
        z3 = -y2 * sin_x + z2 * cos_x
        depth = max(focal * 0.12, focal + z3)
        scale = focal / depth
        out[idx, 0] = cx + x3 * scale
        out[idx, 1] = cy + y3 * scale
    return out


def fit_planar_perspective_3d(
    cutout_rgba: np.ndarray,
    frame_rgb: np.ndarray,
    sub_y: int | None = None,
    mask_mode: str = "crimson",
    scale_bounds: tuple[float, float] = (0.35, 2.4),
    rot_bounds: tuple[float, float] = (-65.0, 65.0),
    pitch_bounds: tuple[float, float] = (0.0, 75.0),
    yaw_bounds: tuple[float, float] = (-45.0, 45.0),
    perspective: float = 900.0,
) -> dict[str, Any]:
    """Fit a single 2D asset (`cutout_rgba`) onto a 3D perspective-tilted target in `frame_rgb`.

    Recovers `{px, py, scale, rot, rotateX, rotateY, perspective, iou, corners}` so a single
    flat graphic (e.g. a title logo or floor emblem) can be animated in 3D via native Compositor
    `rotateX`/`rotateY`/`rotation`/`scaleX`/`scaleY` keyframes instead of stitching multiple images.
    """
    fh, fw = frame_rgb.shape[:2]
    if sub_y is None:
        sub_y = int(round(fh * DEFAULT_SUBTITLE_RATIO))

    alpha = cutout_rgba[:, :, 3] if cutout_rgba.ndim == 3 and cutout_rgba.shape[2] == 4 else np.max(cutout_rgba, axis=2)
    ys, xs = np.where(alpha > 20)
    if len(xs) < 16:
        return {
            "px": fw * 0.5, "py": fh * 0.5, "scale": 1.0,
            "rot": 0.0, "rotateX": 0.0, "rotateY": 0.0, "perspective": float(perspective),
            "iou": 0.0, "corners": [],
        }
    x0, y0, x1, y1 = int(xs.min()), int(ys.min()), int(xs.max()) + 1, int(ys.max()) + 1
    crop_mask = (alpha[y0:y1, x0:x1] > 20).astype(np.uint8) * 255
    src_h, src_w = crop_mask.shape[:2]

    ch = extract_channel_masks(frame_rgb, None)
    if mask_mode == "crimson":
        target_bool = ch["red"]
    elif mask_mode == "bright":
        target_bool = ch["white"]
    else:
        target_bool = ch["lum"] > 40
    target_bool = target_bool.copy()
    target_bool[sub_y:, :] = False

    ty, tx = np.where(target_bool)
    if len(tx) < 16:
        return {
            "px": fw * 0.5, "py": fh * 0.5, "scale": 1.0,
            "rot": 0.0, "rotateX": 0.0, "rotateY": 0.0, "perspective": float(perspective),
            "iou": 0.0, "corners": [],
        }

    tcx = float(np.mean(tx))
    tcy = float(np.mean(ty))
    target_area = float(len(tx))
    src_fill_area = float(max(1, np.count_nonzero(crop_mask)))
    base_scale = math.sqrt(target_area / src_fill_area)

    work_s = min(1.0, 240.0 / max(1, fw))
    sw, sh = max(64, int(round(fw * work_s))), max(40, int(round(fh * work_s)))
    target_small = cv2.resize(target_bool.astype(np.uint8) * 255, (sw, sh), interpolation=cv2.INTER_NEAREST) > 127
    target_blur = cv2.GaussianBlur(target_small.astype(np.float32), (0, 0), sigmaX=2.2, sigmaY=2.2)
    t_sum = float(np.count_nonzero(target_small))

    src_small_w = max(8, int(round(src_w * work_s)))
    src_small_h = max(8, int(round(src_h * work_s)))
    src_small = cv2.resize(crop_mask, (src_small_w, src_small_h), interpolation=cv2.INTER_NEAREST)
    src_rect = np.array(
        [[0, 0], [src_small_w, 0], [src_small_w, src_small_h], [0, src_small_h]],
        dtype=np.float32,
    )
    focal_s = float(perspective) * work_s

    def _score_pose(cx_f: float, cy_f: float, sc: float, rz: float, rx: float, ry: float) -> tuple[float, float]:
        sc = max(scale_bounds[0], min(scale_bounds[1], sc))
        rz = max(rot_bounds[0], min(rot_bounds[1], rz))
        rx = max(pitch_bounds[0], min(pitch_bounds[1], rx))
        ry = max(yaw_bounds[0], min(yaw_bounds[1], ry))
        dst_c = project_3d_corners(
            cx_f * work_s, cy_f * work_s,
            src_w * work_s * sc, src_h * work_s * sc,
            rz, rx, ry, focal_s,
        )
        M = cv2.getPerspectiveTransform(src_rect, dst_c)
        warped = cv2.warpPerspective(src_small, M, (sw, sh), flags=cv2.INTER_LINEAR, borderValue=0) > 127
        w_sum = float(np.count_nonzero(warped))
        if w_sum < 4:
            return -1.0, 0.0
        inter = float(np.count_nonzero(warped & target_small))
        union = w_sum + t_sum - inter
        iou = inter / max(1.0, union)
        soft = float(np.sum(target_blur[warped])) / max(1.0, max(w_sum, t_sum))
        return 0.75 * iou + 0.25 * soft, iou

    rz_grid = np.linspace(rot_bounds[0], rot_bounds[1], num=7) if rot_bounds[1] > rot_bounds[0] else [rot_bounds[0]]
    rx_grid = np.linspace(pitch_bounds[0], pitch_bounds[1], num=5) if pitch_bounds[1] > pitch_bounds[0] else [pitch_bounds[0]]
    ry_grid = np.linspace(yaw_bounds[0], yaw_bounds[1], num=3) if yaw_bounds[1] > yaw_bounds[0] else [yaw_bounds[0]]

    candidates: list[tuple[float, float, tuple[float, float, float, float, float, float]]] = []
    for rx in rx_grid:
        cos_rx = max(0.22, math.cos(math.radians(float(rx))))
        for ry in ry_grid:
            cos_ry = max(0.25, math.cos(math.radians(float(ry))))
            comp_s = base_scale / math.sqrt(cos_rx * cos_ry)
            for s_mult in (0.85, 1.0, 1.18):
                sc = max(scale_bounds[0], min(scale_bounds[1], comp_s * s_mult))
                for rz in rz_grid:
                    probe_c = project_3d_corners(
                        0.0, 0.0, src_w * sc, src_h * sc, float(rz), float(rx), float(ry), float(perspective)
                    )
                    seed_cx = tcx - float(np.mean(probe_c[:, 0]))
                    seed_cy = tcy - float(np.mean(probe_c[:, 1]))
                    sc_val, iou_val = _score_pose(seed_cx, seed_cy, sc, float(rz), float(rx), float(ry))
                    candidates.append((sc_val, iou_val, (seed_cx, seed_cy, sc, float(rz), float(rx), float(ry))))

    candidates.sort(key=lambda item: item[0], reverse=True)
    top_seeds = [item[2] for item in candidates[:3]]

    best_score = -1.0
    best_iou = 0.0
    best_pose = top_seeds[0]
    for seed in top_seeds:
        cx_cur, cy_cur, sc_cur, rz_cur, rx_cur, ry_cur = seed
        sc_best, iou_best = _score_pose(cx_cur, cy_cur, sc_cur, rz_cur, rx_cur, ry_cur)
        steps = [
            (10.0, 10.0, 0.10, 6.0, 6.0, 5.0),
            (4.0, 4.0, 0.04, 2.5, 2.5, 2.0),
            (1.5, 1.5, 0.015, 1.0, 1.0, 1.0),
        ]
        for d_xy, _, d_sc, d_rz, d_rx, d_ry in steps:
            for _ in range(4):
                improved = False
                deltas = [
                    (d_xy, 0, 0, 0, 0, 0), (-d_xy, 0, 0, 0, 0, 0),
                    (0, d_xy, 0, 0, 0, 0), (0, -d_xy, 0, 0, 0, 0),
                    (0, 0, d_sc, 0, 0, 0), (0, 0, -d_sc, 0, 0, 0),
                    (0, 0, 0, d_rz, 0, 0), (0, 0, 0, -d_rz, 0, 0),
                    (0, 0, 0, 0, d_rx, 0), (0, 0, 0, 0, -d_rx, 0),
                    (0, 0, 0, 0, 0, d_ry), (0, 0, 0, 0, 0, -d_ry),
                ]
                for dcx, dcy, dsc, drz, drx, dry in deltas:
                    ncx = max(0.0, min(float(fw), cx_cur + dcx))
                    ncy = max(0.0, min(float(fh), cy_cur + dcy))
                    nsc = max(scale_bounds[0], min(scale_bounds[1], sc_cur + dsc))
                    nrz = max(rot_bounds[0], min(rot_bounds[1], rz_cur + drz))
                    nrx = max(pitch_bounds[0], min(pitch_bounds[1], rx_cur + drx))
                    nry = max(yaw_bounds[0], min(yaw_bounds[1], ry_cur + dry))
                    val, iou_v = _score_pose(ncx, ncy, nsc, nrz, nrx, nry)
                    if val > sc_best + 1e-4:
                        sc_best, iou_best = val, iou_v
                        cx_cur, cy_cur, sc_cur, rz_cur, rx_cur, ry_cur = ncx, ncy, nsc, nrz, nrx, nry
                        improved = True
                if not improved:
                    break
        if sc_best > best_score:
            best_score = sc_best
            best_iou = iou_best
            best_pose = (cx_cur, cy_cur, sc_cur, rz_cur, rx_cur, ry_cur)

    bcx, bcy, bsc, brz, brx, bry = best_pose
    full_corners = project_3d_corners(bcx, bcy, src_w * bsc, src_h * bsc, brz, brx, bry, perspective)
    return {
        "px": round(bcx, 2),
        "py": round(bcy, 2),
        "scale": round(bsc, 4),
        "rot": round(brz, 2),
        "rotateX": round(brx, 2),
        "rotateY": round(bry, 2),
        "perspective": round(float(perspective), 1),
        "iou": round(best_iou, 4),
        "trimmedWidth": int(src_w),
        "trimmedHeight": int(src_h),
        "corners": [[round(float(pt[0]), 2), round(float(pt[1]), 2)] for pt in full_corners],
    }


def _bg_pair_warp_matrix(
    bg_traj: list[dict[str, Any]] | None,
    t_src: int,
    t_dst: int,
    w: int,
    h: int,
    work_s: float,
) -> np.ndarray | None:
    """Build 2x3 affine matrix warping frame `t_src` into `t_dst` according to `bg_traj`."""
    if not bg_traj or t_src < 0 or t_dst < 0 or t_src >= len(bg_traj) or t_dst >= len(bg_traj):
        return None
    r0 = bg_traj[0]
    rs = bg_traj[t_src]
    rd = bg_traj[t_dst]

    def _vals(row: dict[str, Any]) -> tuple[float, float, float, float]:
        if "offsetX" in row:
            ox = float(row.get("offsetX", 0.0)) * work_s
            oy = float(row.get("offsetY", 0.0)) * work_s
        else:
            ox = float(row.get("px", 0.0) - r0.get("px", 0.0)) * work_s
            oy = float(row.get("py", 0.0) - r0.get("py", 0.0)) * work_s
        sc = max(1e-4, float(row.get("scale", 1.0)))
        rt = float(row.get("rot", 0.0))
        return ox, oy, sc, rt

    dx_s, dy_s, sc_s, rt_s = _vals(rs)
    dx_d, dy_d, sc_d, rt_d = _vals(rd)
    ds = sc_d / sc_s
    dr = rt_d - rt_s
    cx, cy = (w * 0.5) * work_s, (h * 0.5) * work_s
    M = cv2.getRotationMatrix2D((cx, cy), -dr, ds)
    # p_dst = A * p_src + (c - A * c) + d_dst - A * d_src
    M[0, 2] += dx_d - (M[0, 0] * dx_s + M[0, 1] * dy_s)
    M[1, 2] += dy_d - (M[1, 0] * dx_s + M[1, 1] * dy_s)
    return M.astype(np.float32)


def compute_foreground_motion_mask(
    frames_rgb: list[np.ndarray],
    bg_traj: list[dict[str, Any]] | None,
    sub_y: int | None = None,
) -> tuple[np.ndarray | None, list[int] | None]:
    """Stabilize frames by *bg_traj* and locate compact foreground region(s) with sustained motion residual."""
    n = len(frames_rgb)
    if n < 3:
        return None, None
    h, w = frames_rgb[0].shape[:2]
    if sub_y is None:
        sub_y = int(round(h * DEFAULT_SUBTITLE_RATIO))
    work_s = min(1.0, 320.0 / max(1, w))
    sw, sh = max(64, int(round(w * work_s))), max(36, int(round(h * work_s)))
    s_sub = max(1, min(sh, int(round(sub_y * sh / max(1, h)))))

    grays = [cv2.cvtColor(cv2.resize(f, (sw, sh), interpolation=cv2.INTER_AREA), cv2.COLOR_RGB2GRAY).astype(np.float32) for f in frames_rgb]
    flash_set = _detect_flash_spike_indices(grays, s_sub)
    acc = np.zeros((s_sub, sw), dtype=np.float32)
    counts = np.zeros((s_sub, sw), dtype=np.float32)
    ones_full = np.ones((s_sub, sw), dtype=np.float32)

    for t in range(1, n):
        if t in flash_set or (t - 1) in flash_set:
            continue
        g_prev, g_curr = grays[t - 1][:s_sub], grays[t][:s_sub]
        if abs(float(g_curr.mean()) - float(g_prev.mean())) >= 28.0:
            continue
        M = _bg_pair_warp_matrix(bg_traj, t - 1, t, w, h, work_s)
        if M is not None:
            warped_prev = cv2.warpAffine(g_prev, M, (sw, s_sub), flags=cv2.INTER_LINEAR, borderMode=cv2.BORDER_REPLICATE)
            valid_w = cv2.warpAffine(ones_full, M, (sw, s_sub), flags=cv2.INTER_NEAREST, borderMode=cv2.BORDER_CONSTANT, borderValue=0) > 0.5
        else:
            warped_prev = g_prev
            valid_w = np.ones((s_sub, sw), dtype=bool)
        diff = np.where(valid_w, np.abs(g_curr - warped_prev), 0.0)
        acc += diff
        counts += valid_w.astype(np.float32)

    if float(np.max(counts)) < 1.0:
        return None, None
    mean_res = acc / np.maximum(1.0, counts)
    # Ignore global baseline changes
    thresh = max(6.0, float(np.percentile(mean_res, 82)))
    hot = (mean_res > thresh).astype(np.uint8) * 255
    hot = cv2.morphologyEx(hot, cv2.MORPH_OPEN, np.ones((3, 3), dtype=np.uint8))
    hot = cv2.morphologyEx(hot, cv2.MORPH_CLOSE, np.ones((9, 9), dtype=np.uint8))
    ys, xs = np.nonzero(hot)
    frac = float(xs.size) / float(max(1, sw * s_sub))
    if frac < 0.015 or frac > 0.65:
        return None, None
    x0 = max(0, int(round(float(xs.min()) / work_s)) - 18)
    x1 = min(w, int(round(float(xs.max()) / work_s)) + 18)
    y0 = max(0, int(round(float(ys.min()) / work_s)) - 18)
    y1 = min(sub_y, int(round(float(ys.max()) / work_s)) + 18)
    if (x1 - x0) < 32 or (y1 - y0) < 28:
        return None, None
    full_mask = np.zeros((h, w), dtype=np.uint8)
    full_mask[y0:y1, x0:x1] = 255
    return full_mask, [x0, y0, x1, y1]


def _compute_adaptive_fg_masks(
    frames_rgb: list[np.ndarray],
    bg_traj: list[dict[str, Any]] | None,
    anchor_local: int,
    sub_y: int,
    initial_bbox: list[int] | None = None,
) -> tuple[np.ndarray | None, list[np.ndarray] | None, list[int] | None, tuple[int, int] | None]:
    """Build per-frame dilated foreground masks centered on BG-stabilized motion energy."""
    n = len(frames_rgb)
    if n < 3:
        return None, None, None, None
    h, w = frames_rgb[0].shape[:2]
    work_s = min(1.0, 320.0 / max(1, w))
    sw, sh = max(64, int(round(w * work_s))), max(36, int(round(h * work_s)))
    s_sub = max(1, min(sh, int(round(sub_y * sh / max(1, h)))))

    grays = [
        cv2.GaussianBlur(
            cv2.cvtColor(cv2.resize(f, (sw, sh), interpolation=cv2.INTER_AREA), cv2.COLOR_RGB2GRAY).astype(np.float32),
            (0, 0),
            sigmaX=1.2,
        )
        for f in frames_rgb
    ]
    flash_set = _detect_flash_spike_indices(grays, s_sub)
    ones_full = np.ones((s_sub, sw), dtype=np.float32)

    def _stabilized_diff(src_idx: int, dst_idx: int) -> np.ndarray | None:
        if src_idx in flash_set or dst_idx in flash_set:
            return None
        gs, gd = grays[src_idx][:s_sub], grays[dst_idx][:s_sub]
        M = _bg_pair_warp_matrix(bg_traj, src_idx, dst_idx, w, h, work_s)
        if M is not None:
            ws = cv2.warpAffine(gs, M, (sw, s_sub), flags=cv2.INTER_LINEAR, borderMode=cv2.BORDER_REPLICATE)
            valid = cv2.warpAffine(ones_full, M, (sw, s_sub), flags=cv2.INTER_NEAREST, borderMode=cv2.BORDER_CONSTANT, borderValue=0) > 0.5
        else:
            ws = gs
            valid = np.ones((s_sub, sw), dtype=bool)
        if int(np.count_nonzero(valid)) < 64:
            return None
        diff = np.where(valid, np.abs(gd - ws), 0.0)
        return diff

    # Compute per-frame residual against nearest non-flash neighbor (localizes moving FG AT frame t)
    clean_frames = [t for t in range(n) if t not in flash_set]
    if len(clean_frames) < 2:
        return None, None, None, None

    per_frame_boxes: dict[int, tuple[int, int, int, int]] = {}
    per_frame_energy: dict[int, float] = {}
    pad_s = max(10, int(round(0.08 * min(sw, s_sub))))

    for t in range(n):
        diffs: list[np.ndarray] = []
        # Prefer adjacent clean frames to capture object footprint at time t without ghosting at anchor
        prev_c = max((c for c in clean_frames if c < t), default=None)
        next_c = min((c for c in clean_frames if c > t), default=None)
        if prev_c is not None:
            d1 = _stabilized_diff(prev_c, t)
            if d1 is not None:
                diffs.append(d1)
        if next_c is not None:
            d2 = _stabilized_diff(next_c, t)
            if d2 is not None:
                diffs.append(d2)
        if not diffs:
            continue
        res_t = np.maximum.reduce(diffs) if len(diffs) > 1 else diffs[0]
        # Suppress static background residuals and extract compact hotspot
        thr = max(7.0, float(np.percentile(res_t, 84)))
        hot = (res_t > thr).astype(np.uint8) * 255
        hot = cv2.morphologyEx(hot, cv2.MORPH_OPEN, np.ones((3, 3), dtype=np.uint8))
        hot = cv2.morphologyEx(hot, cv2.MORPH_CLOSE, np.ones((7, 7), dtype=np.uint8))
        ys, xs = np.nonzero(hot)
        frac = float(xs.size) / float(max(1, sw * s_sub))
        if 0.008 <= frac <= 0.65 and xs.size >= 16:
            bx0 = max(0, int(np.percentile(xs, 5)) - pad_s)
            bx1 = min(sw, int(np.percentile(xs, 95)) + pad_s)
            by0 = max(0, int(np.percentile(ys, 5)) - pad_s)
            by1 = min(s_sub, int(np.percentile(ys, 95)) + pad_s)
            if (bx1 - bx0) >= 16 and (by1 - by0) >= 14 and (bx1 - bx0) * (by1 - by0) <= 0.68 * sw * s_sub:
                per_frame_boxes[t] = (bx0, by0, bx1, by1)
                per_frame_energy[t] = float(np.mean(res_t[hot > 0]))

    if not per_frame_boxes and initial_bbox is None:
        return None, None, None, None

    def _to_full_box(sb: tuple[int, int, int, int]) -> list[int]:
        return [
            max(0, int(round(sb[0] / work_s))),
            max(0, int(round(sb[1] / work_s))),
            min(w, int(round(sb[2] / work_s))),
            min(sub_y, int(round(sb[3] / work_s))),
        ]

    # Resolve anchor mask: prefer localized residual at anchor_local, else dilated initial_bbox
    if anchor_local in per_frame_boxes:
        anc_box = _to_full_box(per_frame_boxes[anchor_local])
    elif per_frame_boxes:
        nearest_t = min(per_frame_boxes.keys(), key=lambda k: abs(k - anchor_local))
        anc_box = _to_full_box(per_frame_boxes[nearest_t])
    else:
        assert initial_bbox is not None
        pad_f = max(16, int(round(0.05 * min(w, sub_y))))
        anc_box = [
            max(0, initial_bbox[0] - pad_f),
            max(0, initial_bbox[1] - pad_f),
            min(w, initial_bbox[2] + pad_f),
            min(sub_y, initial_bbox[3] + pad_f),
        ]

    # Blend with initial_bbox center if anchor residual box is tiny
    if (anc_box[2] - anc_box[0]) < 24 or (anc_box[3] - anc_box[1]) < 24:
        if initial_bbox is not None:
            anc_box = list(initial_bbox)
        else:
            return None, None, None, None

    anchor_mask = np.zeros((h, w), dtype=np.uint8)
    anchor_mask[anc_box[1] : anc_box[3], anc_box[0] : anc_box[2]] = 255

    fg_masks: list[np.ndarray] = []
    dil_f = max(20, int(round(0.07 * min(w, sub_y))))
    for t in range(n):
        if t in per_frame_boxes:
            fb = _to_full_box(per_frame_boxes[t])
        elif per_frame_boxes:
            nt = min(per_frame_boxes.keys(), key=lambda k: abs(k - t))
            fb = _to_full_box(per_frame_boxes[nt])
        else:
            fb = anc_box
        x0 = max(0, fb[0] - dil_f)
        y0 = max(0, fb[1] - dil_f)
        x1 = min(w, fb[2] + dil_f)
        y1 = min(sub_y, fb[3] + dil_f)
        m = np.zeros((h, w), dtype=np.uint8)
        m[y0:y1, x0:x1] = 255
        fg_masks.append(m)

    # Identify active moving subspan
    subspan: tuple[int, int] | None = None
    if len(per_frame_boxes) >= max(4, n // 3):
        active_ts = sorted(per_frame_boxes.keys())
        s_act, e_act = active_ts[0], active_ts[-1] + 1
        if (e_act - s_act) >= max(4, n // 3) and (s_act > 0 or e_act < n):
            subspan = (s_act, e_act)

    return anchor_mask, fg_masks, anc_box, subspan


def _calc_fg_bg_relative(
    bg_pm: dict[str, Any] | None,
    fg_pm: dict[str, Any] | None,
    frame_size: tuple[int, int] | None = None,
) -> tuple[float, float, float, float]:
    """Compute relative displacement and scale delta between BG and FG parametric trajectories.

    Returns identity ``(0, 0, 0, 1)`` whenever either curve is degenerate: a background that
    collapses (or explodes) outside the plate envelope, a relative pan larger than one frame,
    or a relative zoom outside ``MAX_TOTAL_SCALE_SPAN`` cannot describe real footage, and a
    single bad pair used to publish a 3000px / 3.1x "relative motion" out of pure noise.
    """
    if not bg_pm or not fg_pm or fg_pm.get("mode") == "low_confidence":
        return 0.0, 0.0, 0.0, 1.0
    bg_t = bg_pm.get("trajectory") or []
    fg_t = fg_pm.get("trajectory") or []
    if len(bg_t) <= 1 or len(fg_t) <= 1:
        return 0.0, 0.0, 0.0, 1.0
    # A plate scale outside [SCALE_FLOOR, SCALE_CEIL] is a registration hallucination, not a zoom:
    # dividing by its ratio turns any foreground zoom into a thousands-of-x "relative" value.
    for row in bg_t:
        if not (SCALE_FLOOR <= float(row.get("scale", 1.0)) <= SCALE_CEIL):
            return 0.0, 0.0, 0.0, 1.0
    for row in fg_t:
        if not (SCALE_FLOOR <= float(row.get("scale", 1.0)) <= SCALE_CEIL):
            return 0.0, 0.0, 0.0, 1.0
    bdx = float(bg_t[-1]["offsetX"] - bg_t[0]["offsetX"])
    bdy = float(bg_t[-1]["offsetY"] - bg_t[0]["offsetY"])
    bsc = float(bg_t[-1]["scale"] / max(1e-4, bg_t[0]["scale"]))
    fdx = float(fg_t[-1]["offsetX"] - fg_t[0]["offsetX"])
    fdy = float(fg_t[-1]["offsetY"] - fg_t[0]["offsetY"])
    fsc = float(fg_t[-1]["scale"] / max(1e-4, fg_t[0]["scale"]))
    if not (1.0 / MAX_TOTAL_SCALE_SPAN <= bsc <= MAX_TOTAL_SCALE_SPAN):
        return 0.0, 0.0, 0.0, 1.0
    if not (1.0 / MAX_TOTAL_SCALE_SPAN <= fsc <= MAX_TOTAL_SCALE_SPAN):
        return 0.0, 0.0, 0.0, 1.0
    rel_dx = round(fdx - bdx, 2)
    rel_dy = round(fdy - bdy, 2)
    rel_sc = round(fsc / max(1e-4, bsc), 4)
    # A relative pan bigger than the frame (or the default 1280px envelope when the caller has
    # no frame size) cannot be content that stays inside one plate.
    frame_w = float(frame_size[0]) if frame_size else 1280.0
    frame_h = float(frame_size[1]) if frame_size else 720.0
    max_disp = MAX_OFFSET_FRAC * max(frame_w, frame_h)
    if abs(rel_dx) > max_disp or abs(rel_dy) > max_disp:
        return 0.0, 0.0, 0.0, 1.0
    if not (1.0 / MAX_TOTAL_SCALE_SPAN <= rel_sc <= MAX_TOTAL_SCALE_SPAN):
        return 0.0, 0.0, 0.0, 1.0
    rel_delta = round(math.hypot(rel_dx, rel_dy) + abs(rel_sc - 1.0) * 180.0, 2)
    return rel_delta, rel_dx, rel_dy, rel_sc


def solve_fg_bg_parametric(
    frames_rgb: list[np.ndarray],
    fg_bbox: list[int] | tuple[int, int, int, int] | None = None,
    true_holds: Iterable[int] = (),
    anchor_local: int = 0,
    sub_y: int | None = None,
    bg_traj_hint: list[dict[str, Any]] | None = None,
) -> dict[str, Any]:
    """Solve separate 2-4 key parametric curves for background and localized foreground region."""
    n = len(frames_rgb)
    if n == 0:
        return {"bgParametricMotion": None, "fgParametricMotion": None, "fgBbox": None, "relativeDeltaPx": 0.0}
    h, w = frames_rgb[0].shape[:2]
    if sub_y is None:
        sub_y = detect_subtitle_band(frames_rgb)

    fg_mask = None
    resolved_bbox = list(fg_bbox) if fg_bbox and len(fg_bbox) == 4 else None
    if resolved_bbox is None:
        fg_mask, resolved_bbox = compute_foreground_motion_mask(frames_rgb, bg_traj_hint, sub_y=sub_y)
    else:
        x0, y0, x1, y1 = [int(v) for v in resolved_bbox]
        x0, y0 = max(0, x0), max(0, y0)
        x1, y1 = min(w, x1), min(sub_y, y1)
        if (x1 - x0) >= 24 and (y1 - y0) >= 24 and (x1 - x0) * (y1 - y0) <= 0.72 * w * sub_y:
            fg_mask = np.zeros((h, w), dtype=np.uint8)
            fg_mask[y0:y1, x0:x1] = 255
        else:
            resolved_bbox = None

    if fg_mask is None or resolved_bbox is None:
        bg_pm = fit_parametric_motion(frames_rgb, anchor_local=anchor_local, true_holds=true_holds, sub_y=sub_y)
        # Retry foreground mask detection using solved BG parametric curve (handles zooming BG)
        fg_mask, resolved_bbox = compute_foreground_motion_mask(frames_rgb, bg_pm.get("trajectory"), sub_y=sub_y)
        if fg_mask is None or resolved_bbox is None:
            adap_mask, adap_masks, adap_bbox, subspan = _compute_adaptive_fg_masks(
                frames_rgb, bg_pm.get("trajectory") or bg_traj_hint, anchor_local, sub_y
            )
            if adap_mask is not None and adap_masks is not None and adap_bbox is not None:
                fg_pm_adap = fit_parametric_motion(
                    frames_rgb, anchor_local=anchor_local, true_holds=true_holds, sub_y=sub_y,
                    mask=adap_mask, dst_masks=adap_masks,
                )
                rel_d, rel_x, rel_y, rel_s = _calc_fg_bg_relative(bg_pm, fg_pm_adap, (w, h))
                if fg_pm_adap.get("mode") != "low_confidence" and rel_d >= 6.0:
                    return {
                        "bgParametricMotion": bg_pm,
                        "fgParametricMotion": fg_pm_adap,
                        "fgBbox": adap_bbox,
                        "relativeDeltaPx": rel_d,
                        "relativeMotion": {"dx": rel_x, "dy": rel_y, "dScale": round(rel_s - 1.0, 4)},
                    }
            return {
                "bgParametricMotion": bg_pm,
                "fgParametricMotion": None,
                "fgBbox": None,
                "relativeDeltaPx": 0.0,
            }

    bg_mask = np.zeros((h, w), dtype=np.uint8)
    bg_mask[:sub_y, :] = 255
    bg_mask[fg_mask > 0] = 0
    union_fg_mask, _ = compute_foreground_motion_mask(frames_rgb, bg_traj_hint, sub_y=sub_y)
    if union_fg_mask is not None:
        bg_cand = bg_mask.copy()
        bg_cand[union_fg_mask > 0] = 0
        if int(np.count_nonzero(bg_cand)) >= max(256, int(0.15 * w * sub_y)):
            bg_mask = bg_cand
    if int(np.count_nonzero(bg_mask)) < max(256, int(0.08 * w * sub_y)):
        bg_mask[:sub_y, :] = 255

    bg_pm = fit_parametric_motion(frames_rgb, anchor_local=anchor_local, true_holds=true_holds, sub_y=sub_y, mask=bg_mask)
    fg_pm = fit_parametric_motion(frames_rgb, anchor_local=anchor_local, true_holds=true_holds, sub_y=sub_y, mask=fg_mask)
    rel_delta, rel_dx, rel_dy, rel_sc = _calc_fg_bg_relative(bg_pm, fg_pm, (w, h))

    # Adaptive per-frame / subspan dilated fg_mask fallback when static mask fails or collapses
    if fg_pm.get("mode") == "low_confidence" or (fg_pm.get("mode") == "static" and rel_delta < 6.0):
        adap_mask, adap_masks, adap_bbox, subspan = _compute_adaptive_fg_masks(
            frames_rgb, bg_pm.get("trajectory") or bg_traj_hint, anchor_local, sub_y, initial_bbox=resolved_bbox
        )
        if adap_mask is not None and adap_masks is not None:
            cand_pm = fit_parametric_motion(
                frames_rgb, anchor_local=anchor_local, true_holds=true_holds, sub_y=sub_y,
                mask=adap_mask, dst_masks=adap_masks,
            )
            if cand_pm.get("mode") == "low_confidence" and subspan is not None:
                s_act, e_act = subspan
                sub_holds = {int(hf - s_act) for hf in true_holds if s_act <= int(hf) < e_act}
                sub_anc = max(0, min(e_act - s_act - 1, anchor_local - s_act))
                sub_pm = fit_parametric_motion(
                    frames_rgb[s_act:e_act], anchor_local=sub_anc, true_holds=sub_holds, sub_y=sub_y,
                    mask=adap_masks[s_act], dst_masks=adap_masks[s_act:e_act],
                )
                if sub_pm.get("mode") not in ("low_confidence", "static"):
                    remapped_keys: list[dict[str, Any]] = []
                    for idx_k, k in enumerate(sub_pm.get("keyframes", [])):
                        kf = int(k["f"]) + s_act
                        if idx_k == 0 and s_act > 0:
                            remapped_keys.append({**k, "f": 0, "ease": "hold"})
                        remapped_keys.append({**k, "f": kf})
                    if remapped_keys:
                        probe = eval_parametric_keyframes(remapped_keys, n)[anchor_local]
                        ax, ay = probe["offsetX"], probe["offsetY"]
                        asc, art = max(1e-4, probe["scale"]), probe["rot"]
                        for k in remapped_keys:
                            k["offsetX"] = round(float(k["offsetX"]) - ax, 3)
                            k["offsetY"] = round(float(k["offsetY"]) - ay, 3)
                            k["scale"] = round(float(k["scale"]) / asc, 5)
                            k["rot"] = round(float(k["rot"]) - art, 3)
                        cand_pm = {
                            **sub_pm,
                            "keyframes": remapped_keys,
                            "trajectory": eval_parametric_keyframes(remapped_keys, n),
                        }

            c_delta, c_dx, c_dy, c_sc = _calc_fg_bg_relative(bg_pm, cand_pm, (w, h))
            improved_mode = (
                cand_pm.get("mode") != "low_confidence"
                and (
                    fg_pm.get("mode") == "low_confidence"
                    or (fg_pm.get("mode") == "static" and cand_pm.get("mode") != "static" and c_delta >= 6.0)
                    or c_delta > rel_delta + 4.0
                )
            )
            if improved_mode:
                fg_pm = cand_pm
                rel_delta, rel_dx, rel_dy, rel_sc = c_delta, c_dx, c_dy, c_sc
                if adap_bbox is not None:
                    resolved_bbox = adap_bbox

    return {
        "bgParametricMotion": bg_pm,
        "fgParametricMotion": fg_pm,
        "fgBbox": resolved_bbox,
        "relativeDeltaPx": rel_delta,
        "relativeMotion": {"dx": rel_dx, "dy": rel_dy, "dScale": round(rel_sc - 1.0, 4)},
    }


def fit_planar_perspective_track(
    cutout_rgba: np.ndarray,
    frames_rgb: list[np.ndarray],
    true_holds: Iterable[int] = (),
    sub_y: int | None = None,
    mask_mode: str = "crimson",
    scale_bounds: tuple[float, float] = (0.35, 2.4),
    rot_bounds: tuple[float, float] = (-65.0, 65.0),
    pitch_bounds: tuple[float, float] = (0.0, 75.0),
    yaw_bounds: tuple[float, float] = (-45.0, 45.0),
    perspective: float = 900.0,
) -> dict[str, Any]:
    """Fit a single 2D asset (`cutout_rgba`) in continuous 3D plane perspective across a shot range."""
    n = len(frames_rgb)
    if n == 0:
        return {"mode": "empty", "keyframes": []}
    if sub_y is None:
        sub_y = detect_subtitle_band(frames_rgb)
    hold_set = {int(h) for h in true_holds if 0 < int(h) < n}
    flashes = detect_shot_flash_beats(frames_rgb, sub_y=sub_y)
    flash_set = {int(f["localFrame"]) for f in flashes}

    valid = [t for t in range(n) if t not in flash_set]
    if not valid:
        valid = list(range(n))
    if len(valid) <= 3:
        sample_frames = valid
    else:
        sample_frames = sorted({valid[0], valid[len(valid) // 2], valid[-1]})
        # Nudge boundary frames off true holds cleanly so hold-gate never fails
        nudged: list[int] = []
        for sf in sample_frames:
            if sf in hold_set and sf == valid[-1]:
                prev = next((v for v in reversed(valid) if v not in hold_set), sf)
                nudged.append(prev)
            else:
                nudged.append(sf)
        sample_frames = sorted(set(nudged))

    fits: list[tuple[int, dict[str, Any]]] = []
    for lf in sample_frames:
        pose = fit_planar_perspective_3d(
            cutout_rgba,
            frames_rgb[lf],
            sub_y=sub_y,
            mask_mode=mask_mode,
            scale_bounds=scale_bounds,
            rot_bounds=rot_bounds,
            pitch_bounds=pitch_bounds,
            yaw_bounds=yaw_bounds,
            perspective=perspective,
        )
        fits.append((lf, pose))

    kfs: list[dict[str, Any]] = []
    for idx, (lf, pose) in enumerate(fits):
        vals = {
            "positionX": pose["px"],
            "positionY": pose["py"],
            "scaleX": pose["scale"],
            "scaleY": pose["scale"],
            "rotation": pose["rot"],
            "rotateX": pose["rotateX"],
            "rotateY": pose["rotateY"],
            "perspective": pose["perspective"],
        }
        kfs.append({
            "frame": int(lf),
            "interpolation": "hold" if idx == len(fits) - 1 else "smooth",
            "values": vals,
            "iou": pose["iou"],
        })

    # If leading or trailing holds touch a smooth segment, insert hold clamp boundaries
    last_hold_head = 0
    while last_hold_head + 1 in hold_set:
        last_hold_head += 1
    if last_hold_head > 0 and kfs and kfs[0]["frame"] == 0 and kfs[0]["interpolation"] != "hold":
        kfs.insert(1, {
            "frame": last_hold_head,
            "interpolation": kfs[0]["interpolation"],
            "values": dict(kfs[0]["values"]),
        })
        kfs[0]["interpolation"] = "hold"

    return {
        "mode": "perspective_3d",
        "perspective": float(perspective),
        "trimmedWidth": fits[0][1]["trimmedWidth"],
        "trimmedHeight": fits[0][1]["trimmedHeight"],
        "meanIou": round(float(np.mean([p["iou"] for _, p in fits])), 4),
        "keyframes": kfs,
    }


def verify_retarget_manifest(
    eval_local: dict[str, list[int]],
    tracks: dict[str, list[dict]],
    holds_by_shot: dict[str, set[int]] | None = None,
    hold_eps: float = 1e-4,
    monotonic_checks: dict[str, tuple[str, int]] | None = None,
) -> list[str]:
    """Pre-render sanity gate verifying zero hold jitter, valid bounds, and monotonicity.

    Args:
        eval_local: Mapping `{shot_id: [valid local transition frames...]}`.
        tracks: Mapping `{track_id: [frame rows with 'f', 'px', 'py', 'scale', ...]}`
                or `{track_id: {"shot": shot_id, "frames": [...]}}`.
        holds_by_shot: Optional mapping `{shot_id: set_of_held_local_frames}`.
        monotonic_checks: Optional `{track_id: (field_name, sign)}` (+1 or -1).
    """
    violations: list[str] = []
    for name, payload in tracks.items():
        if isinstance(payload, dict):
            shot_id = str(payload["shot"])
            rows = list(payload["frames"])
        else:
            shot_id = name.split("_", 1)[0]
            rows = list(payload)

        if not rows:
            violations.append(f"{name}: empty track")
            continue

        allowed_steps = set(eval_local.get(shot_id, []))
        held_locals = set(holds_by_shot.get(shot_id, set())) if holds_by_shot else set()

        prev = None
        for row in rows:
            f = int(row["f"])
            for field, value in row.items():
                if field in ("f", "ease", "moved"):
                    continue
                if isinstance(value, (int, float)) and not math.isfinite(float(value)):
                    violations.append(f"{name}@{f}: non-finite {field}={value}")
            if "scale" in row and float(row["scale"]) <= 0.0:
                violations.append(f"{name}@{f}: non-positive scale={row['scale']}")

            if prev is not None and f in held_locals:
                for field, value in row.items():
                    if field in ("f", "ease", "moved") or not isinstance(value, (int, float)):
                        continue
                    prev_val = prev.get(field)
                    if isinstance(prev_val, (int, float)) and abs(float(value) - float(prev_val)) > hold_eps:
                        violations.append(
                            f"{name}@{f}: moved during HOLD on {field} ({prev_val} -> {value})"
                        )
            elif prev is not None and allowed_steps and f not in allowed_steps:
                for field, value in row.items():
                    if field in ("f", "ease", "moved") or not isinstance(value, (int, float)):
                        continue
                    prev_val = prev.get(field)
                    if isinstance(prev_val, (int, float)) and abs(float(value) - float(prev_val)) > hold_eps:
                        violations.append(
                            f"{name}@{f}: unscheduled key delta outside eval_local on {field}"
                        )
            prev = row

        if monotonic_checks and name in monotonic_checks:
            field, direction = monotonic_checks[name]
            vals = [float(r[field]) for r in rows if field in r]
            for idx in range(1, len(vals)):
                delta = vals[idx] - vals[idx - 1]
                if direction > 0 and delta < -1e-3:
                    violations.append(f"{name}@{rows[idx]['f']}: non-monotonic +{field} ({vals[idx-1]}->{vals[idx]})")
                elif direction < 0 and delta > 1e-3:
                    violations.append(f"{name}@{rows[idx]['f']}: non-monotonic -{field} ({vals[idx-1]}->{vals[idx]})")

    return violations


def emit_eval_keys_js() -> str:
    """Return canonical reverse-scan JS `evalKeys` + `localFrame` helper snippet.

    Avoids off-by-one forward-scan lag on `'hold'` steps when `f === k1.f`.
    """
    return """function evalKeys(keys, f) {
  if (!keys || !keys.length) return {};
  if (f <= keys[0].f) return keys[0];
  const last = keys[keys.length - 1];
  if (f >= last.f) return last;
  for (let i = keys.length - 1; i >= 0; i--) {
    if (keys[i].f <= f) {
      const k0 = keys[i];
      const k1 = keys[Math.min(keys.length - 1, i + 1)];
      if (i === keys.length - 1 || k0.ease === 'hold' || k1.f <= k0.f) return k0;
      const u = Math.max(0, Math.min(1, (f - k0.f) / (k1.f - k0.f)));
      const easeAmt = k0.ease === 'smooth' ? (u * u * (3 - 2 * u)) : u;
      const out = { f };
      for (const prop of Object.keys(k0)) {
        if (prop === 'f' || prop === 'ease') continue;
        const v0 = k0[prop], v1 = k1[prop];
        out[prop] = (typeof v0 === 'number' && typeof v1 === 'number') ? (v0 + (v1 - v0) * easeAmt) : v0;
      }
      return out;
    }
  }
  return keys[0];
}
function clampLocalFrame(totalFrames) {
  const qs = new URLSearchParams(location.search);
  const raw = qs.get('localFrame');
  const parsed = raw !== null ? Number(raw) : (typeof window.localFrame === 'number' ? window.localFrame : 0);
  const idx = Number.isFinite(parsed) ? Math.round(parsed) : 0;
  return Math.max(0, Math.min(Math.max(0, totalFrames - 1), idx));
}"""


def parse_args(argv: list[str] | None = None) -> argparse.Namespace:
    raw_argv = list(sys.argv[1:] if argv is None else argv)
    norm_argv: list[str] = []
    i = 0
    while i < len(raw_argv):
        tok = raw_argv[i]
        # Allow negative lower bounds like `--rot-bounds -5,5` without argparse mistaking them for options.
        if tok in ("--rot-bounds", "--scale-bounds", "--pitch-bounds", "--yaw-bounds") and i + 1 < len(raw_argv):
            norm_argv.append(f"{tok}={raw_argv[i + 1]}")
            i += 2
            continue
        norm_argv.append(tok)
        i += 1

    ap = argparse.ArgumentParser(description="Analyze reference cadence, track motion, or validate manifests.")
    sub = ap.add_subparsers(dest="cmd", required=True)

    p_plan = sub.add_parser("plan", help="Stage 1: extract cadence, holds, cuts, and tone guardrails.")
    p_plan.add_argument("--reference", type=Path, required=True)
    p_plan.add_argument("--start", type=int, default=0)
    p_plan.add_argument("--count", type=int, default=None)
    p_plan.add_argument("--output", type=Path, required=True)

    p_fit = sub.add_parser("fit-cutout", help="Fit an RGBA sprite once to a single reference frame.")
    p_fit.add_argument("--cutout", type=Path, required=True)
    p_fit.add_argument("--reference", type=Path, required=True)
    p_fit.add_argument("--frame", type=int, default=0)
    p_fit.add_argument("--mode", choices=["alpha", "crimson", "bright"], default="alpha")
    p_fit.add_argument("--scale-bounds", default="0.25,2.8", help="Min,max sprite scale bounds.")
    p_fit.add_argument("--rot-bounds", default="-20,20", help="Min,max sprite rotation bounds in degrees.")
    p_fit.add_argument("--sub-y", type=int, default=None)
    p_fit.add_argument("--output", type=Path, default=None)

    p_trk = sub.add_parser("track-flow", help="Track hold-gated motion across a shot range.")
    p_trk.add_argument("--reference", type=Path, required=True)
    p_trk.add_argument("--start", type=int, default=0)
    p_trk.add_argument("--count", type=int, required=True)
    p_trk.add_argument("--plan", type=Path, default=None, help="Optional Stage-1 plan JSON for holds/sub_y.")
    p_trk.add_argument("--shot", default=None, help="Shot id in --plan whose local holds map to this range.")
    p_trk.add_argument("--seed-box", default="", help="Optional cx,cy,w,h box at anchor frame.")
    p_trk.add_argument("--sparse", action="store_true", help="Emit sparse transition-only keyframes.")
    p_trk.add_argument("--output", type=Path, required=True)

    p_chk = sub.add_parser("check-manifest", help="Verify zero hold jitter, reversals, or out-of-range keys.")
    p_chk.add_argument("--plan", type=Path, required=True)
    p_chk.add_argument("--manifest", type=Path, required=True)

    p_fl = sub.add_parser("fit-layers", help="Track independent bg vs fg trajectories for decomposed *_layers.json stacks.")
    p_fl.add_argument("--layers", type=Path, required=True)
    p_fl.add_argument("--reference", type=Path, required=True)
    p_fl.add_argument("--start", type=int, default=0)
    p_fl.add_argument("--count", type=int, required=True)
    p_fl.add_argument("--anchor-local", type=int, default=0)
    p_fl.add_argument("--plan", type=Path, default=None)
    p_fl.add_argument("--shot", default=None)
    p_fl.add_argument("--output", type=Path, required=True)

    p_fp = sub.add_parser("fit-parametric", help="Fit low-keyframe parametric camera/object curve (`static|smooth|stepped`) directly from an anchor.")
    p_fp.add_argument("--reference", type=Path, required=True)
    p_fp.add_argument("--start", type=int, default=0)
    p_fp.add_argument("--count", type=int, required=True)
    p_fp.add_argument("--anchor-local", type=int, default=0)
    p_fp.add_argument("--plan", type=Path, default=None)
    p_fp.add_argument("--shot", default=None)
    p_fp.add_argument("--output", type=Path, required=True)

    p_3d = sub.add_parser("fit-perspective", help="Fit a single 2D asset in 3D perspective (rotateX/pitch, rotateY/yaw, rotation, scale) onto a reference frame.")
    p_3d.add_argument("--cutout", type=Path, required=True)
    p_3d.add_argument("--reference", type=Path, required=True)
    p_3d.add_argument("--frame", type=int, default=0)
    p_3d.add_argument("--mode", choices=["alpha", "crimson", "bright"], default="crimson")
    p_3d.add_argument("--scale-bounds", default="0.35,2.4")
    p_3d.add_argument("--rot-bounds", default="-65,65")
    p_3d.add_argument("--pitch-bounds", default="0,75")
    p_3d.add_argument("--yaw-bounds", default="-45,45")
    p_3d.add_argument("--perspective", type=float, default=900.0)
    p_3d.add_argument("--sub-y", type=int, default=None)
    p_3d.add_argument("--output", type=Path, default=None)

    p_3dt = sub.add_parser("fit-perspective-track", help="Fit a single 2D asset in continuous 3D perspective across a shot range.")
    p_3dt.add_argument("--cutout", type=Path, required=True)
    p_3dt.add_argument("--reference", type=Path, required=True)
    p_3dt.add_argument("--start", type=int, default=0)
    p_3dt.add_argument("--count", type=int, required=True)
    p_3dt.add_argument("--mode", choices=["alpha", "crimson", "bright"], default="crimson")
    p_3dt.add_argument("--scale-bounds", default="0.35,2.4")
    p_3dt.add_argument("--rot-bounds", default="-65,65")
    p_3dt.add_argument("--pitch-bounds", default="0,75")
    p_3dt.add_argument("--yaw-bounds", default="-45,45")
    p_3dt.add_argument("--perspective", type=float, default=900.0)
    p_3dt.add_argument("--plan", type=Path, default=None)
    p_3dt.add_argument("--shot", default=None)
    p_3dt.add_argument("--sub-y", type=int, default=None)
    p_3dt.add_argument("--output", type=Path, default=None)

    p_js = sub.add_parser("emit-js", help="Print canonical bug-free evalKeys JS helper.")
    p_js.add_argument("--output", type=Path, default=None)

    return ap.parse_args(norm_argv)


def main() -> int:
    args = parse_args()
    if args.cmd == "emit-js":
        snippet = emit_eval_keys_js() + "\n"
        if args.output:
            args.output.parent.mkdir(parents=True, exist_ok=True)
            args.output.write_text(snippet, encoding="utf-8")
        else:
            print(snippet)
        return 0

    if args.cmd == "fit-cutout":
        frames, _ = load_video_frames(args.reference, args.frame, 1)
        lo_s, hi_s = [float(v) for v in args.scale_bounds.split(",")]
        lo_r, hi_r = [float(v) for v in args.rot_bounds.split(",")]
        fit = fit_cutout_to_frame(
            read_rgba(args.cutout),
            frames[0],
            sub_y=args.sub_y,
            scale_bounds=(lo_s, hi_s),
            rot_bounds=(lo_r, hi_r),
            mask_mode=args.mode,
        )
        payload = json.dumps(fit, indent=2)
        if args.output:
            args.output.parent.mkdir(parents=True, exist_ok=True)
            args.output.write_text(payload, encoding="utf-8")
        else:
            print(payload)
        return 0

    if args.cmd == "fit-perspective":
        frames, _ = load_video_frames(args.reference, args.frame, 1)
        lo_s, hi_s = [float(v) for v in args.scale_bounds.split(",")]
        lo_r, hi_r = [float(v) for v in args.rot_bounds.split(",")]
        lo_p, hi_p = [float(v) for v in args.pitch_bounds.split(",")]
        lo_y, hi_y = [float(v) for v in args.yaw_bounds.split(",")]
        fit = fit_planar_perspective_3d(
            read_rgba(args.cutout),
            frames[0],
            sub_y=args.sub_y,
            mask_mode=args.mode,
            scale_bounds=(lo_s, hi_s),
            rot_bounds=(lo_r, hi_r),
            pitch_bounds=(lo_p, hi_p),
            yaw_bounds=(lo_y, hi_y),
            perspective=args.perspective,
        )
        payload = json.dumps(fit, indent=2)
        if args.output:
            args.output.parent.mkdir(parents=True, exist_ok=True)
            args.output.write_text(payload, encoding="utf-8")
        else:
            print(payload)
        return 0

    if args.cmd == "fit-perspective-track":
        frames, _ = load_video_frames(args.reference, args.start, args.count)
        holds: set[int] = set()
        sub_y = args.sub_y
        if args.plan:
            plan = json.loads(args.plan.read_text(encoding="utf-8"))
            if sub_y is None:
                sub_y = plan.get("sub_y")
            shot_start = args.start
            if args.shot:
                match = next((s for s in plan.get("shots", []) if s["id"] == args.shot), None)
                if match:
                    shot_start = int(match["start"])
            holds = {int(g - shot_start) for g in plan.get("holds", []) if 0 <= (g - shot_start) < len(frames)}
        lo_s, hi_s = [float(v) for v in args.scale_bounds.split(",")]
        lo_r, hi_r = [float(v) for v in args.rot_bounds.split(",")]
        lo_p, hi_p = [float(v) for v in args.pitch_bounds.split(",")]
        lo_y, hi_y = [float(v) for v in args.yaw_bounds.split(",")]
        res = fit_planar_perspective_track(
            read_rgba(args.cutout),
            frames,
            true_holds=holds,
            sub_y=sub_y,
            mask_mode=args.mode,
            scale_bounds=(lo_s, hi_s),
            rot_bounds=(lo_r, hi_r),
            pitch_bounds=(lo_p, hi_p),
            yaw_bounds=(lo_y, hi_y),
            perspective=args.perspective,
        )
        payload = json.dumps(res, indent=2)
        if args.output:
            args.output.parent.mkdir(parents=True, exist_ok=True)
            args.output.write_text(payload, encoding="utf-8")
        else:
            print(payload)
        return 0

    if args.cmd == "track-flow":
        frames, _ = load_video_frames(args.reference, args.start, args.count)
        holds: set[int] = set()
        sub_y = None
        if args.plan:
            plan = json.loads(args.plan.read_text(encoding="utf-8"))
            sub_y = plan.get("sub_y")
            shot_start = args.start
            if args.shot:
                match = next((s for s in plan.get("shots", []) if s["id"] == args.shot), None)
                if match:
                    shot_start = int(match["start"])
            holds = {int(g - shot_start) for g in plan.get("holds", []) if 0 <= (g - shot_start) < len(frames)}
        seed = tuple(float(v) for v in args.seed_box.split(",")) if args.seed_box else None
        traj = track_hold_gated_flow(frames, holds=holds, seed_box=seed, sub_y=sub_y)
        out_data = build_sparse_keyframes(traj) if args.sparse else traj
        args.output.parent.mkdir(parents=True, exist_ok=True)
        args.output.write_text(json.dumps(out_data, indent=2), encoding="utf-8")
        print(f"Wrote {args.output} ({len(traj)} frames -> {len(out_data)} keys)")
        return 0

    if args.cmd == "fit-layers":
        frames, _ = load_video_frames(args.reference, args.start, args.count)
        layers_summary = json.loads(args.layers.read_text(encoding="utf-8"))
        holds: set[int] = set()
        sub_y = None
        if args.plan:
            plan = json.loads(args.plan.read_text(encoding="utf-8"))
            sub_y = plan.get("sub_y")
            shot_start = args.start
            if args.shot:
                match = next((s for s in plan.get("shots", []) if s["id"] == args.shot), None)
                if match:
                    shot_start = int(match["start"])
            holds = {int(g - shot_start) for g in plan.get("holds", []) if 0 <= (g - shot_start) < len(frames)}
        solved = solve_decomposed_layer_tracks(
            frames,
            layers_summary=layers_summary,
            holds=holds,
            anchor_local=args.anchor_local,
            sub_y=sub_y,
            base_dir=args.layers.parent,
        )
        args.output.parent.mkdir(parents=True, exist_ok=True)
        args.output.write_text(json.dumps(solved, indent=2), encoding="utf-8")
        print(f"Wrote {args.output} ({len(solved['layers'])} layer tracks)")
        return 0

    if args.cmd == "fit-parametric":
        frames, _ = load_video_frames(args.reference, args.start, args.count)
        holds: set[int] = set()
        sub_y = None
        if args.plan:
            plan = json.loads(args.plan.read_text(encoding="utf-8"))
            sub_y = plan.get("sub_y")
            shot_start = args.start
            if args.shot:
                match = next((s for s in plan.get("shots", []) if s["id"] == args.shot), None)
                if match:
                    shot_start = int(match["start"])
            holds = {int(g - shot_start) for g in plan.get("holds", []) if 0 <= (g - shot_start) < len(frames)}
        res = fit_parametric_motion(
            frames,
            anchor_local=args.anchor_local,
            true_holds=holds,
            sub_y=sub_y,
        )
        args.output.parent.mkdir(parents=True, exist_ok=True)
        args.output.write_text(json.dumps(res, indent=2), encoding="utf-8")
        print(
            f"Wrote {args.output} (mode={res['mode']}, conf={res['confidence']}, keys={len(res['keyframes'])})"
        )
        return 0

    if args.cmd == "check-manifest":
        plan = json.loads(args.plan.read_text(encoding="utf-8"))
        tracks = json.loads(args.manifest.read_text(encoding="utf-8"))
        hold_set = set(plan.get("holds", []))
        holds_by_shot = {
            s["id"]: {g - s["start"] for g in hold_set if s["start"] <= g <= s["end"]}
            for s in plan.get("shots", [])
        }
        viols = verify_retarget_manifest(plan["eval_local"], tracks, holds_by_shot=holds_by_shot)
        if viols:
            for item in viols:
                print(f"VIOLATION: {item}")
            return 2
        print("Manifest sanity gate: PASS (0 violations)")
        return 0

    frames, fps = load_video_frames(args.reference, args.start, args.count)
    plan = analyze_reference_cadence(frames)
    plan["fps"] = fps
    plan["start_frame"] = args.start
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(plan, indent=2), encoding="utf-8")
    print(f"Wrote {args.output} ({len(frames)} frames, {len(plan['shots'])} shots, {len(plan['holds'])} holds)")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
