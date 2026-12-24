"""Adaptive UI detection, reference cleaning, and visual beat segmentation.

The functions in this module operate on RGB ``uint8`` frames.  All decisions are
derived from temporal and spatial statistics of the supplied frames; subtitle
locations are never assumed from a fixed aspect ratio.
"""

from __future__ import annotations

import math
import sys
from pathlib import Path
from typing import Callable, Sequence

import cv2
import numpy as np

__all__ = [
    "detect_persistent_ui_regions",
    "purify_reference_frames",
    "segment_video_beats",
    "classify_beat",
]

_EPS = 1e-8


def _rgb(frame: np.ndarray) -> np.ndarray:
    frame = np.asarray(frame)
    if frame.ndim == 2:
        frame = frame[..., None]
    if frame.shape[2] == 4:
        frame = frame[..., :3]
    if frame.shape[2] == 1:
        frame = np.repeat(frame, 3, axis=2)
    if frame.dtype != np.uint8:
        frame = np.clip(frame, 0, 255).astype(np.uint8)
    return np.ascontiguousarray(frame[..., :3])


def _gray(frame: np.ndarray) -> np.ndarray:
    return cv2.cvtColor(_rgb(frame), cv2.COLOR_RGB2GRAY)


def _sample(items: Sequence[np.ndarray], limit: int) -> list[np.ndarray]:
    if len(items) <= limit:
        return list(items)
    pick = np.linspace(0, len(items) - 1, limit).round().astype(int)
    return [items[int(i)] for i in np.unique(pick)]


def _mad(values: np.ndarray) -> float:
    values = np.asarray(values, dtype=np.float32).ravel()
    return float(np.median(np.abs(values - np.median(values)))) if values.size else 0.0


def _norm01(values: np.ndarray) -> np.ndarray:
    values = np.asarray(values, dtype=np.float32)
    lo, hi = np.percentile(values, 5), np.percentile(values, 99)
    if hi <= lo + _EPS:
        return np.zeros_like(values) if abs(float(hi)) <= _EPS else np.ones_like(values)
    return np.clip((values - lo) / (hi - lo), 0.0, 1.0)


def _runs(mask: np.ndarray, bridge: int = 0) -> list[tuple[int, int]]:
    rows = np.flatnonzero(mask)
    if rows.size == 0:
        return []
    out, start, previous = [], int(rows[0]), int(rows[0])
    for row in rows[1:]:
        row = int(row)
        if row - previous > bridge + 1:
            out.append((start, previous + 1))
            start = row
        previous = row
    out.append((start, previous + 1))
    return out


def _valid_mask(ui_mask: np.ndarray | None, height: int, width: int) -> np.ndarray:
    if ui_mask is None:
        return np.ones((height, width), dtype=bool)
    mask = np.asarray(ui_mask, dtype=bool)
    if mask.shape != (height, width):
        mask = cv2.resize(mask.astype(np.uint8), (width, height),
                          interpolation=cv2.INTER_NEAREST).astype(bool)
    valid = ~mask
    return valid if valid.mean() > 0.03 else np.ones((height, width), dtype=bool)


_SEEDREAM_ASSETS_UNSET = object()
_SEEDREAM_ASSETS_CACHE: object = _SEEDREAM_ASSETS_UNSET


def _seedream_assets():
    """Load the shared Seedream helpers once, tolerating missing ML dependencies."""
    global _SEEDREAM_ASSETS_CACHE
    if _SEEDREAM_ASSETS_CACHE is not _SEEDREAM_ASSETS_UNSET:
        return _SEEDREAM_ASSETS_CACHE

    module = None
    try:
        from Windows.tools import seedream_assets as module
    except Exception:
        try:
            tools_dir = str(Path(__file__).resolve().parents[1])
            if tools_dir not in sys.path:
                sys.path.insert(0, tools_dir)
            import seedream_assets as module
        except Exception:
            module = None
    _SEEDREAM_ASSETS_CACHE = module
    return module


def _row_support_percentile(values: np.ndarray, quantile: float) -> np.ndarray:
    """Per-row percentile over the columns that carry glyph strokes.

    A caption fills only part of the horizontal span, so a percentile taken
    across every column collapses onto background zeros.  Ranking only the
    supported columns keeps the stroke amplitude comparable from row to row,
    which is what separates a text line from a flat solid bar.
    """
    values = np.asarray(values, dtype=np.float32)
    if values.ndim != 2 or values.shape[1] == 0:
        return np.zeros(values.shape[0] if values.ndim else 0, dtype=np.float32)
    counts = (values > 0.0).sum(axis=1)
    out = np.zeros(values.shape[0], dtype=np.float32)
    rows = np.flatnonzero(counts)
    if rows.size == 0:
        return out
    ordered = np.sort(values, axis=1)[:, ::-1]
    index = np.rint((1.0 - quantile) * (counts[rows] - 1)).astype(int)
    index = np.clip(index, 0, values.shape[1] - 1)
    out[rows] = ordered[rows, index]
    return out


def _horizontal_transitions(rows: np.ndarray) -> np.ndarray:
    """Count horizontal stroke transitions per row of a binarized glyph map."""
    rows = np.asarray(rows, dtype=bool)
    if rows.ndim != 2 or rows.shape[1] < 2:
        return np.zeros(rows.shape[0] if rows.ndim == 2 else 0, dtype=np.float32)
    return (rows[:, 1:] != rows[:, :-1]).sum(axis=1).astype(np.float32)


def _glyph_subtitle_band(grays: np.ndarray, height: int, width: int) -> tuple[int, int]:
    """Locate compact bottom caption lines from morphological glyph strokes.

    The temporal row signal alone cannot see captions that hold for many
    frames, so stroke response inside the center span supplies the evidence.
    Rows must be both strong (``p75``/``p35``) and stroke-like (enough
    horizontal transitions) which rejects solid landscape or letterbox bars.
    """
    x0, x1 = int(0.12 * width), int(0.88 * width)
    if x1 - x0 < 8 or height < 8 or grays.ndim != 3 or grays.shape[0] == 0:
        return height, height

    k_sz = max(5, int(round(height / 52.0)) | 1)
    kernel = cv2.getStructuringElement(cv2.MORPH_RECT, (k_sz, k_sz))
    # Pool strokes horizontally so letters and word gaps read as one text line.
    pool = np.ones((1, k_sz), dtype=np.uint8)
    p75_rows, p35_rows, transition_rows, glyph_rows = [], [], [], []
    for gray in grays:
        base = np.clip(gray, 0, 255).astype(np.uint8)
        glyph = np.maximum(cv2.morphologyEx(base, cv2.MORPH_TOPHAT, kernel),
                           cv2.morphologyEx(base, cv2.MORPH_BLACKHAT, kernel))
        center = glyph[:, x0:x1]
        glyph_rows.append(center)
        pooled = cv2.dilate(center, pool)
        p75_rows.append(_row_support_percentile(pooled, 0.75))
        p35_rows.append(_row_support_percentile(pooled, 0.35))
        transition_rows.append(_horizontal_transitions(center > 24))
    if not p75_rows:
        return height, height

    p75_all = np.mean(np.stack(p75_rows), axis=0)
    p35_all = np.mean(np.stack(p35_rows), axis=0)
    mid = p75_all[int(0.35 * height):int(0.68 * height)]
    # The lower quartile of the mid-band stroke response ignores upper-background
    # halftone/comic texture, which would otherwise mask a real caption underneath.
    mid_p75 = float(np.percentile(mid, 25)) if mid.size else 0.0

    persistent = np.median(np.stack(glyph_rows), axis=0)
    stroke_transitions = np.maximum(_horizontal_transitions(persistent > 24),
                                    np.median(np.stack(transition_rows), axis=0))

    ys = np.arange(height)
    active = ((ys >= int(0.75 * height)) &
              (p75_all > max(22.0, mid_p75 * 5.0)) &
              (p35_all > max(10.0, mid_p75 * 3.0)) &
              (stroke_transitions >= 6.0))
    if not active.any():
        return height, height

    max_line = max(2, int(0.09 * height))
    bridge = max(1, int(0.08 * height))
    lines = [run for run in _runs(active) if run[1] - run[0] <= max_line]
    if not lines:
        return height, height
    groups: list[list[tuple[int, int]]] = []
    for run in lines:
        if groups and run[0] - groups[-1][-1][1] <= bridge:
            groups[-1].append(run)
        else:
            groups.append([run])
    # A merged group taller than a caption is scene content (halftone texture or
    # a comic panel edge), not a subtitle line.
    max_group = max(2, int(0.18 * height))
    groups = [group for group in groups
              if group[-1][1] - group[0][0] <= max_group]
    if not groups:
        return height, height
    best = max(groups, key=lambda group: float(p75_all[group[0][0]:group[-1][1]].sum()))
    top = max(int(0.68 * height), best[0][0] - 3)
    bottom = min(height, best[-1][1] + 3)
    return (top, bottom) if bottom > top else (height, height)


def _box_overlap_ratio(first: tuple[int, int, int, int],
                       second: tuple[int, int, int, int]) -> float:
    """Share of the smaller box covered by the intersection of both boxes."""
    x0, y0 = max(first[0], second[0]), max(first[1], second[1])
    x1, y1 = min(first[2], second[2]), min(first[3], second[3])
    if x1 <= x0 or y1 <= y0:
        return 0.0
    intersection = float((x1 - x0) * (y1 - y0))
    smaller = min(float(max(1, (first[2] - first[0]) * (first[3] - first[1]))),
                  float(max(1, (second[2] - second[0]) * (second[3] - second[1]))))
    return intersection / smaller


def _dedupe_boxes(boxes: list[tuple[int, int, int, int]],
                  overlap: float = 0.6) -> list[tuple[int, int, int, int]]:
    kept: list[tuple[int, int, int, int]] = []
    for box in boxes:
        if any(_box_overlap_ratio(box, other) >= overlap for other in kept):
            continue
        kept.append(box)
    return kept


def _gradient_corner_boxes(grays: np.ndarray, subtitle_top: int,
                           subtitle_bottom: int) -> list[tuple[int, int, int, int]]:
    """Find persistent gradient glyphs in the corner bands.

    Translucent watermarks keep their edge geometry while the scene behind them
    changes luma, so a low temporal percentile of gradient magnitude survives
    motion that defeats a static-pixel detector.  The scene-change gate keeps
    completely static clean footage from ever producing a watermark.
    """
    if grays.ndim != 3 or grays.shape[0] < 2:
        return []
    height, width = int(grays.shape[1]), int(grays.shape[2])
    if height < 16 or width < 16:
        return []
    if float(np.percentile(np.abs(np.diff(grays, axis=0)), 90)) <= 2.5:
        return []

    samples = grays
    if grays.shape[0] > 24:
        pick = np.linspace(0, grays.shape[0] - 1, 24).round().astype(int)
        samples = grays[np.unique(pick)]
    gradients = []
    for gray in samples:
        dx = np.abs(cv2.Sobel(gray, cv2.CV_32F, 1, 0, ksize=3))
        dy = np.abs(cv2.Sobel(gray, cv2.CV_32F, 0, 1, ksize=3))
        gradients.append(np.hypot(dx, dy))
    p40_grad = np.percentile(np.stack(gradients), 40, axis=0)

    rows = np.arange(height)
    cols = np.arange(width)
    top_rows = rows < int(0.22 * height)
    bottom_rows = rows >= int(0.78 * height)
    if subtitle_top < subtitle_bottom and subtitle_top < height:
        bottom_rows &= ~((rows >= subtitle_top) & (rows < subtitle_bottom))
    side_cols = (cols < int(0.35 * width)) | (cols >= int(0.65 * width))
    search = (top_rows | bottom_rows)[:, None] & side_cols[None, :]

    raw_edges = (p40_grad > 16.0)
    edges = (raw_edges & search).astype(np.uint8)
    if int(np.count_nonzero(edges)) < 40:
        return []
    grown = cv2.dilate(edges, np.ones((3, 3), np.uint8), iterations=1)
    count, _, stats, _ = cv2.connectedComponentsWithStats(grown, 8)

    max_w = max(8, int(0.34 * width))
    max_h = max(36, int(0.16 * height))
    seam_x = int(0.35 * width)
    seam_y = int(0.22 * height)
    flush_w = 0.20 * width
    flush_h = 0.09 * height
    found: list[tuple[int, float, tuple[int, int, int, int]]] = []
    for label in range(1, count):
        x, y, box_w, box_h, area = (int(value) for value in stats[label])
        if area < 40 or box_w < 3 or box_h < 3:
            continue
        if area > height * width * 0.025:
            continue
        if box_w > max_w or box_h > max_h:
            continue
        if x < 0.45 * width and x + box_w > 0.55 * width:
            continue
        x0, y0, x1, y1 = x, y, x + box_w, y + box_h
        # A box that touches the interior seam of a corner search zone is
        # foreground (hair, cape, scenery) running out of the search band.
        if x0 == seam_x or x1 == seam_x or y0 == seam_y or y1 == seam_y:
            continue
        # A huge block flush with the frame corner is scene art, not a badge.
        if ((x0 == 0 or x1 == width) and (y0 == 0 or y1 == height) and
                box_w > flush_w and box_h > flush_h):
            continue
        inner = edges[y0:y1, x0:x1]
        if inner.size == 0:
            continue
        hx0, hy0 = max(0, x0 - 6), max(0, y0 - 6)
        hx1, hy1 = min(width, x1 + 6), min(height, y1 + 6)
        # The halo samples the unmasked gradient map so foreground overrunning
        # the seam counts against the box instead of being clipped away with it.
        halo = raw_edges[hy0:hy1, hx0:hx1].copy()
        halo[y0 - hy0:y1 - hy0, x0 - hx0:x1 - hx0] = 0
        inner_density = float(inner.mean())
        halo_density = float(halo.mean()) if halo.size else 0.0
        if inner_density < max(0.06, 1.8 * halo_density):
            continue
        if halo_density >= min(0.05, inner_density * 0.45):
            continue
        found.append((area, halo_density, (x0, y0, x1, y1)))
    found.sort(key=lambda item: item[0], reverse=True)
    if len(found) > 4:
        # Dense textured foliage/halftone corners: keep only the three strongest
        # boxes with an almost clean halo.
        found = [item for item in found if item[1] < 0.03][:3]
    return [box for _, _, box in found[:6]]


def detect_persistent_ui_regions(frames_rgb: list[np.ndarray]) -> dict:
    """Find near-constant overlays and intermittent edge-dense subtitle rows."""
    if not frames_rgb:
        return {"subtitleBandTopY": 0, "subtitleBandBottomY": 0,
                "watermarkBoxes": [], "uiMask": np.zeros((0, 0), dtype=bool),
                "height": 0, "width": 0}

    frames = [_rgb(frame) for frame in frames_rgb]
    height, width = frames[0].shape[:2]
    temporal = _sample(frames, 40)
    stack = np.stack([_gray(frame) for frame in temporal]).astype(np.float32)

    diff = np.abs(np.diff(stack, axis=0))
    if diff.shape[0]:
        noise = float(np.percentile(diff, 35))
        change = diff > max(1.5, noise * 2.5)
        strength_rows = diff.mean(axis=(0, 2))
        change_rows = change.mean(axis=(0, 2))
    else:
        strength_rows = np.zeros(height, dtype=np.float32)
        change_rows = np.zeros(height, dtype=np.float32)

    horizontal_edge = np.zeros((height, width), dtype=np.float32)
    for frame in _sample(temporal, 16):
        horizontal_edge = np.maximum(
            horizontal_edge, np.abs(cv2.Sobel(_gray(frame), cv2.CV_32F, 0, 1, ksize=3)))
    edge_cut = max(2.0, float(np.percentile(horizontal_edge, 92)))
    edge_rows = (horizontal_edge > edge_cut).mean(axis=1)

    score = np.sqrt(_norm01(strength_rows) * _norm01(edge_rows))
    score *= np.clip(1.0 - 0.45 * change_rows, 0.35, 1.0)
    kernel = max(3, int(round(height / 180.0)) | 1)
    score = np.convolve(score, np.ones(kernel, dtype=np.float32) / kernel, mode="same")

    threshold = max(0.06, float(np.percentile(score, 90)),
                    float(np.median(score) + 2.5 * _mad(score)))
    runs = _runs(score >= threshold, bridge=max(1, height // 360))
    min_height = max(2, height // 250)
    runs = [run for run in runs if run[1] - run[0] >= min_height]

    def near_edge(run: tuple[int, int]) -> bool:
        return (run[0] <= max(6, int(round(0.12 * height))) or
                run[1] >= int(round(0.74 * height)))

    candidates = [run for run in runs if near_edge(run)]
    diff_top, diff_bottom = height, height
    if candidates:
        line_height = float(np.median([run[1] - run[0] for run in candidates]))
        gap_limit = max(3, int(round(1.8 * line_height)))
        groups: list[list[tuple[int, int]]] = []
        for run in candidates:
            if groups and run[0] - groups[-1][-1][1] <= gap_limit:
                groups[-1].append(run)
            else:
                groups.append([run])
        best = max(groups, key=lambda group: sum(float(score[a:b].sum())
                                                 for a, b in group))
        diff_top, diff_bottom = best[0][0], best[-1][1]
        # Hysteresis expansion: grow the confident band outward over contiguous
        # rows that still carry subtitle signal at a much lower threshold, so the
        # faint top/bottom of the glyphs is not cut away by the high threshold.
        low = max(0.012, threshold * 0.22)
        max_band_h = max(24, int(round(0.18 * height)))
        while (diff_top > 0 and score[diff_top - 1] >= low and
               diff_bottom - diff_top < max_band_h):
            diff_top -= 1
        while (diff_bottom < height and score[diff_bottom] >= low and
               diff_bottom - diff_top < max_band_h):
            diff_bottom += 1
        pad = max(4, int(round(height / 64.0)))
        diff_top = max(0, diff_top - pad)
        diff_bottom = min(height, diff_bottom + pad)

    # Subtitles are localized before any corner scan so a wide bottom caption
    # cannot seed a false bottom-left/bottom-right watermark box.
    glyph_top, glyph_bottom = _glyph_subtitle_band(stack, height, width)
    subtitle_top, subtitle_bottom = height, height
    if glyph_top < glyph_bottom:
        subtitle_top, subtitle_bottom = glyph_top, glyph_bottom
        if diff_top < diff_bottom and diff_top >= int(0.72 * height):
            gap = max(0, max(diff_top - subtitle_bottom, subtitle_top - diff_bottom))
            if gap <= max(1, int(round(0.08 * height))):
                subtitle_top = min(subtitle_top, diff_top)
                subtitle_bottom = max(subtitle_bottom, diff_bottom)
    elif (diff_top < diff_bottom and
          diff_top >= int(0.75 * height) and
          diff_bottom - diff_top <= int(0.16 * height)):
        # Without glyph stroke evidence, a diff-only band is only credible near
        # the bottom and short enough to be a caption line, never panning scene
        # content such as a moving cloud or torso.
        subtitle_top, subtitle_bottom = diff_top, diff_bottom

    std_map = stack.std(axis=0)
    median_gray = np.median(stack, axis=0).astype(np.uint8)
    edge_map = np.abs(cv2.Sobel(median_gray, cv2.CV_32F, 1, 0, ksize=3))
    edge_map += np.abs(cv2.Sobel(median_gray, cv2.CV_32F, 0, 1, ksize=3))
    edge_map = cv2.GaussianBlur(edge_map, (3, 3), 0)
    spatial_edges = edge_map > max(3.0, float(np.percentile(edge_map, 92)))
    box = max(3, int(round(min(height, width) / 80.0)) | 1)
    edge_density = cv2.boxFilter(spatial_edges.astype(np.float32), -1, (box, box),
                                 normalize=True)
    low_motion = std_map <= max(1.0, float(np.percentile(std_map, 20)))
    if subtitle_top < subtitle_bottom:
        low_motion[subtitle_top:subtitle_bottom] = False

    watermark_boxes: list[tuple[int, int, int, int]] = []
    ui_mask = np.zeros((height, width), dtype=bool)
    if np.any(spatial_edges) and np.any(low_motion):
        density_cut = max(0.02, float(np.percentile(edge_density[low_motion], 90)))
        seed = (low_motion & (edge_density >= density_cut)).astype(np.uint8)
        close_size = max(3, int(round(min(height, width) / 80.0)))
        seed = cv2.morphologyEx(seed, cv2.MORPH_CLOSE,
                                cv2.getStructuringElement(cv2.MORPH_RECT,
                                                          (close_size, 1)))
        seed = cv2.dilate(seed, np.ones((3, 3), np.uint8), iterations=1)
        count, labels, stats, centroids = cv2.connectedComponentsWithStats(seed, 8)
        accepted: list[tuple[int, int, int, int]] = []
        halo_densities: list[float] = []
        max_area = height * width * 0.025
        max_w = max(8, int(0.34 * width))
        max_h = max(36, int(0.16 * height))
        seam_x = int(0.35 * width)
        seam_y = int(0.22 * height)
        flush_w = 0.20 * width
        flush_h = 0.09 * height
        for label in range(1, count):
            x, y, box_w, box_h, area = stats[label]
            if area < max(12, int(height * width * 0.00004)):
                continue
            if area > max_area or not (0.15 <= box_w / max(box_h, 1) <= 12.0):
                continue
            if box_w > max_w or box_h > max_h:
                continue
            if subtitle_top < subtitle_bottom and y < subtitle_bottom and y + box_h > subtitle_top:
                continue
            # A wide component bridging the horizontal center is a caption-like
            # band, never a corner badge.
            if box_w >= 0.18 * width and x < 0.45 * width and x + box_w > 0.55 * width:
                continue
            x0, y0, x1, y1 = int(x), int(y), int(x + box_w), int(y + box_h)
            # A component that touches the interior seam of a corner search zone
            # is scene content crossing the band, not a persistent overlay.
            if x0 == seam_x or x1 == seam_x or y0 == seam_y or y1 == seam_y:
                continue
            # A huge block flush with the frame corner is scene art.
            if ((x0 == 0 or x1 == width) and (y0 == 0 or y1 == height) and
                    box_w > flush_w and box_h > flush_h):
                continue
            cx, cy = centroids[label]
            near_corner = ((cx < 0.35 * width or cx > 0.65 * width) and
                           (cy < 0.25 * height or cy > 0.75 * height))
            inner_e = spatial_edges[y0:y1, x0:x1]
            halo_y0, halo_x0 = max(0, y0 - 6), max(0, x0 - 6)
            halo_e = spatial_edges[halo_y0:min(height, y1 + 6),
                                   halo_x0:min(width, x1 + 6)].copy()
            halo_e[y0 - halo_y0:y1 - halo_y0, x0 - halo_x0:x1 - halo_x0] = False
            halo_value = float(halo_e.mean())
            if halo_value >= min(0.06, float(inner_e.mean()) * 0.5):
                continue
            if near_corner:
                accepted.append((x0, y0, x1, y1))
                halo_densities.append(halo_value)
                ui_mask |= labels == label
        if len(accepted) > 4:
            accepted = [box for _, box in sorted(
                zip(halo_densities, accepted), key=lambda item: item[0])[:3]]
        watermark_boxes = accepted[:6]
    watermark_boxes = _dedupe_boxes(
        watermark_boxes + _gradient_corner_boxes(stack, subtitle_top, subtitle_bottom))[:8]

    if watermark_boxes:
        clean = np.zeros_like(ui_mask)
        for x0, y0, x1, y1 in watermark_boxes:
            clean[max(0, y0):min(height, y1), max(0, x0):min(width, x1)] = True
        pad = max(5, int(round(min(height, width) / 24.0)))
        kernel = cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (pad, pad))
        ui_mask = cv2.dilate(clean.astype(np.uint8), kernel) > 0
        margin = pad // 2
        for x0, y0, x1, y1 in watermark_boxes:
            ui_mask[max(0, y0 - margin):min(height, y1 + margin),
                    max(0, x0 - margin):min(width, x1 + margin)] = True
    else:
        ui_mask[:] = False
    if subtitle_top < subtitle_bottom:
        ui_mask[max(0, subtitle_top - 2):min(height, subtitle_bottom + 2), :] = True

    return {
        "subtitleBandTopY": int(subtitle_top),
        "subtitleBandBottomY": int(subtitle_bottom),
        "watermarkBoxes": watermark_boxes,
        "uiMask": ui_mask.astype(bool),
        "height": int(height),
        "width": int(width),
    }


def purify_reference_frames(frames_rgb: list[np.ndarray], ui_info: dict | None = None,
                            inpaint_fn: Callable[[np.ndarray, np.ndarray], np.ndarray] | None = None
                            ) -> list[np.ndarray]:
    """Inpaint persistent UI pixels to produce clean reference frames."""
    if not frames_rgb:
        return []
    frames = [_rgb(frame).copy() for frame in frames_rgb]
    info = ui_info if ui_info is not None else detect_persistent_ui_regions(frames)
    mask = info.get("uiMask") if info else None
    if mask is None or not np.any(mask):
        return frames
    mask = np.asarray(mask, dtype=bool)
    if mask.shape != frames[0].shape[:2]:
        mask = cv2.resize(mask.astype(np.uint8), (frames[0].shape[1], frames[0].shape[0]),
                          interpolation=cv2.INTER_NEAREST).astype(bool)
    mask_u8 = cv2.dilate(mask.astype(np.uint8) * 255, np.ones((3, 3), np.uint8))
    height, width = frames[0].shape[:2]
    assets = None
    if inpaint_fn is None and max(height, width) >= 384:
        assets = _seedream_assets()
    cleaned: list[np.ndarray] = []
    for frame in frames:
        result: np.ndarray | None = None
        if inpaint_fn is not None:
            result = np.asarray(inpaint_fn(frame.copy(), mask_u8))
        elif assets is not None:
            try:
                result = np.asarray(assets._inpaint_subject_clean_bg(
                    frame, mask_u8, dilate_px=3, return_backend=True)[0])
                if result.shape != frame.shape:
                    result = None
            except Exception:
                result = None
        if result is None:
            result = cv2.inpaint(frame, mask_u8, 3, cv2.INPAINT_TELEA)
        result = np.asarray(result)
        if result.shape != frame.shape:
            result = frame
        cleaned.append(np.clip(result, 0, 255).astype(np.uint8))
    return cleaned


def _masked_ssim(first: np.ndarray, second: np.ndarray, valid: np.ndarray) -> float:
    x = first[valid].astype(np.float64)
    y = second[valid].astype(np.float64)
    if x.size < 2:
        return 1.0
    mx, my = x.mean(), y.mean()
    vx, vy = x.var(), y.var()
    covariance = ((x - mx) * (y - my)).mean()
    c1, c2 = (0.01 * 255) ** 2, (0.03 * 255) ** 2
    return float(((2 * mx * my + c1) * (2 * covariance + c2)) /
                 ((mx * mx + my * my + c1) * (vx + vy + c2) + _EPS))


def _ab_histogram(frame: np.ndarray, valid: np.ndarray) -> np.ndarray:
    lab = cv2.cvtColor(frame, cv2.COLOR_RGB2LAB)
    mask = valid.astype(np.uint8) * 255
    hist = cv2.calcHist([lab], [1, 2], mask, [16, 16], [0, 256, 0, 256])
    total = float(hist.sum())
    return hist / total if total > _EPS else np.zeros((16, 16), dtype=np.float32)


def _hist_correlation(first: np.ndarray, second: np.ndarray) -> float:
    a, b = first.ravel(), second.ravel()
    if a.std() <= _EPS or b.std() <= _EPS:
        return 1.0 if np.allclose(a, b) else 0.0
    return float(np.clip(np.corrcoef(a, b)[0, 1], -1.0, 1.0))


def _edge_map(gray: np.ndarray, valid: np.ndarray) -> np.ndarray:
    gx = cv2.Sobel(gray, cv2.CV_32F, 1, 0, ksize=3)
    gy = cv2.Sobel(gray, cv2.CV_32F, 0, 1, ksize=3)
    magnitude = cv2.magnitude(gx, gy)
    if float(magnitude.max()) <= _EPS:
        return np.zeros_like(valid, dtype=bool)
    cutoff = max(8.0, float(np.percentile(magnitude[valid], 85)))
    return (magnitude > cutoff) & valid


def _edge_dice(first: np.ndarray, second: np.ndarray) -> float:
    denom = int(first.sum() + second.sum())
    if denom == 0:
        return 1.0
    return float(2.0 * np.logical_and(first, second).sum() / denom)


def _color_spec(frame: np.ndarray, valid: np.ndarray) -> dict:
    pixels = frame[valid]
    if pixels.size == 0:
        return {"meanRgb": [0, 0, 0], "palette": []}
    stride = max(1, pixels.shape[0] // 20000)
    sample = pixels[::stride].astype(np.int32)
    quantized, counts = np.unique(sample // 32, axis=0, return_counts=True)
    order = np.argsort(counts)[::-1]
    palette = []
    for index in order[:5]:
        rgb = (quantized[index] * 32 + 16).clip(0, 255).astype(int).tolist()
        palette.append({"rgb": rgb, "hex": "#%02x%02x%02x" % tuple(rgb),
                        "fraction": round(float(counts[index] / counts.sum()), 4)})
    mean = np.rint(sample.mean(axis=0)).astype(int).tolist()
    return {"meanRgb": mean, "palette": palette}


def segment_video_beats(frames_rgb: list[np.ndarray],
                        ui_mask: np.ndarray | None = None) -> list[dict]:
    """Split frames at hard visual discontinuities and describe each beat."""
    if not frames_rgb:
        return []
    frames = [_rgb(frame) for frame in frames_rgb]
    height, width = frames[0].shape[:2]
    valid = _valid_mask(ui_mask, height, width)
    grays = [_gray(frame) for frame in frames]
    edge_maps = [_edge_map(gray, valid) for gray in grays]

    pair_metrics: list[dict] = []
    for index in range(len(frames) - 1):
        ssim = _masked_ssim(grays[index], grays[index + 1], valid)
        mae = float(np.abs(grays[index][valid].astype(np.float32) -
                           grays[index + 1][valid].astype(np.float32)).mean())
        corr = _hist_correlation(_ab_histogram(frames[index], valid),
                                 _ab_histogram(frames[index + 1], valid))
        dice = _edge_dice(edge_maps[index], edge_maps[index + 1])
        score = (1.4 * (1.0 - ssim) + 2.0 * (mae / 255.0) +
                 1.3 * (1.0 - corr) + 0.8 * (1.0 - dice))
        pair_metrics.append({"ssim": ssim, "mae": mae, "hist": corr,
                             "edgeDice": dice, "score": score})

    scores = np.array([item["score"] for item in pair_metrics], dtype=np.float32)
    if scores.size >= 3:
        threshold = max(0.55, float(np.median(scores) +
                                    max(4.0 * _mad(scores), 0.22)))
    else:
        threshold = 0.55

    cuts: list[tuple[int, str]] = []
    for index, metric in enumerate(pair_metrics):
        evidence = [metric["ssim"] < 0.72, metric["mae"] > 19.0,
                    metric["hist"] < 0.55, metric["edgeDice"] < 0.45]
        if metric["score"] > threshold and (sum(evidence) >= 2 or metric["score"] > 1.15):
            names = ["ssim", "mae", "labHist", "edgeDice"]
            reasons = [names[i] for i, fired in enumerate(evidence) if fired]
            cuts.append((index, "+".join(reasons) or "composite"))

    starts = [0] + [cut + 1 for cut, _ in cuts]
    ends = [cut for cut, _ in cuts] + [len(frames) - 1]
    reasons = [reason for _, reason in cuts] + ["end"]
    beats = []
    for beat_index, (start, end, reason) in enumerate(zip(starts, ends, reasons)):
        midpoint = (start + end) // 2
        beats.append({
            "index": beat_index,
            "start": int(start),
            "end": int(end),
            "cutReason": reason,
            "colorSpec": _color_spec(frames[midpoint], valid),
            "midFrame": frames[midpoint],
        })
    return beats


def _quantized_color_count(frame: np.ndarray, valid: np.ndarray) -> int:
    pixels = frame[valid]
    if pixels.size == 0:
        return 0
    quantized = pixels[::max(1, len(pixels) // 30000)] // 32
    _, counts = np.unique(quantized, axis=0, return_counts=True)
    return int(np.count_nonzero(counts >= max(2, int(0.005 * counts.sum()))))


def _texture_entropy(gray: np.ndarray, valid: np.ndarray) -> float:
    values = gray[valid]
    if values.size == 0:
        return 0.0
    histogram = np.bincount(values, minlength=256).astype(np.float64)
    probabilities = histogram / histogram.sum()
    probabilities = probabilities[probabilities > 0]
    return float(-np.sum(probabilities * np.log2(probabilities)))


def _flow_residual(reference: np.ndarray, current: np.ndarray, valid: np.ndarray,
                   diagonal: float) -> float:
    flow = cv2.calcOpticalFlowFarneback(reference, current, None, 0.5, 4, 21, 3, 7, 1.5, 0)
    height, width = reference.shape
    step = max(4, min(height, width) // 64)
    ys, xs = np.mgrid[step:height - step:step, step:width - step:step]
    sample_valid = valid[ys, xs]
    gx = cv2.Sobel(reference, cv2.CV_32F, 1, 0, ksize=3)
    gy = cv2.Sobel(reference, cv2.CV_32F, 0, 1, ksize=3)
    gradient = cv2.magnitude(gx, gy)[ys, xs]
    if np.count_nonzero(sample_valid) >= 24:
        gradient_cut = float(np.percentile(gradient[sample_valid], 55))
        sample_valid &= gradient > gradient_cut
    if np.count_nonzero(sample_valid) < 24:
        return 0.0
    source = np.column_stack((xs[sample_valid], ys[sample_valid])).astype(np.float32)
    target = source + flow[ys[sample_valid], xs[sample_valid]]
    keep = np.linalg.norm(target - source, axis=1) < diagonal * 0.25
    source, target = source[keep], target[keep]
    if len(source) < 12:
        return 0.0
    transform, _ = cv2.estimateAffine2D(source, target, method=cv2.RANSAC,
                                         ransacReprojThreshold=2.0)
    if transform is None:
        return 0.0
    predicted = source @ transform[:, :2].T + transform[:, 2]
    return float(np.percentile(np.linalg.norm(predicted - target, axis=1), 88))


def _feature_residual(reference: np.ndarray, current: np.ndarray, valid: np.ndarray,
                      diagonal: float) -> float:
    orb = cv2.ORB_create(nfeatures=1800, fastThreshold=6)
    mask = valid.astype(np.uint8) * 255
    keypoints_ref, descriptors_ref = orb.detectAndCompute(reference, mask)
    keypoints_cur, descriptors_cur = orb.detectAndCompute(current, mask)
    if descriptors_ref is None or descriptors_cur is None:
        return 0.0
    matches = cv2.BFMatcher(cv2.NORM_HAMMING).knnMatch(descriptors_cur, descriptors_ref, k=2)
    good = [pair[0] for pair in matches if len(pair) == 2 and pair[0].distance < 0.76 * pair[1].distance]
    if len(good) < 16:
        return 0.0
    destination = np.float32([keypoints_cur[item.queryIdx].pt for item in good])
    source = np.float32([keypoints_ref[item.trainIdx].pt for item in good])
    transform, _ = cv2.findHomography(destination, source, cv2.RANSAC, 2.5)
    if transform is None:
        return 0.0
    projected = cv2.perspectiveTransform(destination[None], transform)[0]
    errors = np.linalg.norm(projected - source, axis=1)
    errors = errors[np.isfinite(errors) & (errors < diagonal * 0.2)]
    return float(np.percentile(errors, 75)) if errors.size else 0.0


def _alignment_residual(frames: list[np.ndarray], valid: np.ndarray) -> float:
    if len(frames) < 2:
        return 0.0
    grays = [_gray(frame) for frame in frames]
    reference = grays[len(grays) // 2]
    height, width = reference.shape
    diagonal = math.hypot(height, width)
    residuals = []
    for current in grays:
        if float(np.abs(reference.astype(np.float32) - current.astype(np.float32)).mean()) < 0.5:
            continue
        feature = _feature_residual(reference, current, valid, diagonal)
        flow = _flow_residual(reference, current, valid, diagonal)
        residuals.append(max(feature, flow))
    return float(np.percentile(residuals, 75)) if residuals else 0.0


def classify_beat(beat_frames_rgb: list[np.ndarray],
                  ui_mask: np.ndarray | None = None) -> dict:
    """Classify a beat as graphic, deformable, or rigid from visual metrics."""
    if not beat_frames_rgb:
        return {"route": "rigid", "metrics": {"quantizedColors": 0,
                "flatAreaFrac": 0.0, "textureEntropy": 0.0}, "rigidResidualPx": 0.0}
    frames = [_rgb(frame) for frame in beat_frames_rgb]
    height, width = frames[0].shape[:2]
    valid = _valid_mask(ui_mask, height, width)
    sampled = _sample(frames, 10)
    flat_fractions, entropies, color_counts, edge_densities = [], [], [], []
    for frame in sampled:
        gray = _gray(frame)
        local_mean = cv2.blur(gray.astype(np.float32), (5, 5))
        local_square = cv2.blur(gray.astype(np.float32) ** 2, (5, 5))
        local_std = np.sqrt(np.maximum(local_square - local_mean ** 2, 0.0))
        flat_fractions.append(float(np.mean(local_std[valid] < 3.0)))
        entropies.append(_texture_entropy(gray, valid))
        color_counts.append(_quantized_color_count(frame, valid))
        edge_densities.append(float(np.mean(_edge_map(gray, valid)[valid])))

    flat_fraction = float(np.mean(flat_fractions))
    entropy = float(np.mean(entropies))
    colors = int(np.percentile(color_counts, 75))
    edge_density = float(np.mean(edge_densities))
    residual = _alignment_residual(sampled, valid)
    deform_threshold = max(2.25, 0.0075 * math.hypot(height, width))

    smooth_vector = (flat_fraction >= 0.85 and entropy <= 6.6 and residual <= deform_threshold) or (
        flat_fraction >= 0.75 and entropy <= 4.2
    )
    graphic = smooth_vector or (flat_fraction >= 0.55 and colors <= 12 and entropy <= 5.8) or (
        flat_fraction >= 0.38 and colors <= 8 and entropy <= 6.5
    )
    if residual > deform_threshold and (flat_fraction < 0.45 or (flat_fraction < 0.72 and entropy >= 4.5)):
        route = "deformable"
    elif graphic:
        route = "graphic"
    elif residual > deform_threshold:
        route = "deformable"
    else:
        route = "rigid"

    metrics = {
        "quantizedColors": colors,
        "flatAreaFrac": round(flat_fraction, 4),
        "textureEntropy": round(entropy, 4),
        "edgeDensity": round(edge_density, 4),
        "deformThresholdPx": round(deform_threshold, 3),
    }
    return {"route": route, "metrics": metrics, "rigidResidualPx": round(residual, 4)}
