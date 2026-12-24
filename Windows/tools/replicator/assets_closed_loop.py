"""Closed-loop asset resolution with local compositing and optional cloud fallback."""

from __future__ import annotations

import inspect
import sys
from pathlib import Path

import cv2
import numpy as np


_SEEDREAM_ASSETS_UNSET = object()
_SEEDREAM_ASSETS_CACHE: object = _SEEDREAM_ASSETS_UNSET


def _seedream_assets():
    """Load the shared Seedream asset helpers once, tolerating missing ML deps."""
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


def _rgb(image: np.ndarray) -> np.ndarray:
    arr = np.asarray(image)
    if arr.ndim == 2:
        arr = np.repeat(arr[..., None], 3, axis=2)
    if arr.ndim != 3 or arr.shape[2] < 3:
        raise ValueError("expected an RGB image")
    return np.ascontiguousarray(arr[..., :3]).astype(np.uint8)


def _rgba(image: np.ndarray) -> np.ndarray:
    arr = np.asarray(image)
    if arr.ndim == 2:
        arr = np.repeat(arr[..., None], 3, axis=2)
    rgb = _rgb(arr)
    if arr.ndim == 3 and arr.shape[2] == 4:
        return np.ascontiguousarray(arr[..., :4]).astype(np.uint8)
    alpha = np.full((*rgb.shape[:2], 1), 255, dtype=np.uint8)
    return np.concatenate((rgb, alpha), axis=2)


def _fit(image: np.ndarray, width: int, height: int, nearest: bool = False) -> np.ndarray:
    if image.shape[:2] == (height, width):
        return image.copy()
    shrinking = width * height < image.shape[0] * image.shape[1]
    interp = cv2.INTER_NEAREST if nearest else (cv2.INTER_AREA if shrinking else cv2.INTER_LINEAR)
    return cv2.resize(image, (width, height), interpolation=interp)


def _valid_mask(ui_mask: np.ndarray | None, width: int, height: int) -> np.ndarray:
    valid = np.ones((height, width), dtype=bool)
    if ui_mask is not None:
        mask = np.asarray(ui_mask)
        mask = mask[..., 0] if mask.ndim == 3 else mask
        if mask.shape != (height, width):
            mask = cv2.resize(mask.astype(np.uint8), (width, height), interpolation=cv2.INTER_NEAREST)
        valid = mask == 0
        if int(valid.sum()) < max(64, int(0.02 * width * height)):
            valid[...] = True
    return valid


def _ui_mask_bool(ui_mask: np.ndarray | None, width: int, height: int) -> np.ndarray | None:
    if ui_mask is None:
        return None
    mask = np.asarray(ui_mask)
    mask = mask[..., 0] if mask.ndim == 3 else mask
    if mask.shape != (height, width):
        mask = cv2.resize(mask.astype(np.uint8), (width, height), interpolation=cv2.INTER_NEAREST)
    return mask > 0


def _strip_isolated_ui_from_alpha(alpha_u8: np.ndarray,
                                  ui_bool: np.ndarray | None) -> np.ndarray:
    """Zero only UI components that do not sit inside a continuous foreground.

    A repaired ``ui_mask`` zone can cross a solid character. Punching every UI
    component out of alpha then cuts a rectangular hole through the subject
    (``EB07FA23``). Isolated corner logos, background UI, and text edges have
    little foreground in their dilated outer ring; a character body spanning
    the mask has most of its ring covered by foreground and must be kept.
    """
    if ui_bool is None or not np.any(ui_bool):
        return alpha_u8
    count, labels = cv2.connectedComponents(ui_bool.astype(np.uint8))
    for label in range(1, count):
        comp = labels == label
        ring = (cv2.dilate(comp.astype(np.uint8), np.ones((5, 5), np.uint8)) > 0) & (~comp)
        fg_surround = float(np.mean(alpha_u8[ring] > 32)) if ring.any() else 0.0
        if fg_surround < 0.55:
            alpha_u8[comp] = 0
    return alpha_u8


def _local_hard_border_cut(rgba: np.ndarray) -> dict:
    """Small local copy of Seedream's interior box-edge detector."""
    alpha = rgba[..., 3] > 24
    ys, xs = np.nonzero(alpha)
    if xs.size < 64:
        return {"hardBorderCut": False, "hardBorderCutRatio": 0.0}
    x0, x1 = int(xs.min()), int(xs.max()) + 1
    y0, y1 = int(ys.min()), int(ys.max()) + 1
    box = alpha[y0:y1, x0:x1]
    if box.shape[0] < 16 or box.shape[1] < 16:
        return {"hardBorderCut": False, "hardBorderCutRatio": 0.0}

    edges = []
    if y0 > 1:
        edges.append(box[0, :])
    if y1 < alpha.shape[0] - 1:
        edges.append(box[-1, :])
    if x0 > 1:
        edges.append(box[:, 0])
    if x1 < alpha.shape[1] - 1:
        edges.append(box[:, -1])

    hard_edges = 0
    cut_px = 0
    for line in edges:
        side_len = int(line.size)
        longest = run = 0
        for value in line:
            run = run + 1 if value else 0
            if run > longest:
                longest = run
        if side_len >= 16 and longest >= max(10, int(round(0.45 * side_len))):
            hard_edges += 1
            cut_px += longest
    perimeter = float(max(1, 2 * (box.shape[0] + box.shape[1])))
    ratio = round(min(1.0, cut_px / perimeter), 4)
    return {
        "hardBorderCut": bool(hard_edges >= 2 and ratio >= 0.32),
        "hardBorderCutRatio": ratio,
    }


def validate_cutout_quality(fg_rgba: np.ndarray, bg_rgb: np.ndarray | None = None,
                            target_rgb: np.ndarray | None = None) -> tuple[bool, dict]:
    """Reject empty, nearly opaque, box-chopped, or solid-patch cutouts."""
    rgba = _rgba(fg_rgba)
    height, width = rgba.shape[:2]
    alpha = rgba[..., 3]
    opaque = alpha > 24
    coverage = float(np.mean(opaque))
    info = {
        "ok": True,
        "reason": None,
        "coverage": round(coverage, 4),
        "hardBorderCut": False,
        "hardBorderCutRatio": 0.0,
        "bboxFill": 0.0,
    }

    if coverage < 0.005 or coverage > 0.68:
        info.update(ok=False, reason="coverage_out_of_range")
        return False, info

    ys, xs = np.nonzero(opaque)
    bbox_fill = 0.0
    interior = False
    if xs.size:
        x0, x1 = int(xs.min()), int(xs.max()) + 1
        y0, y1 = int(ys.min()), int(ys.max()) + 1
        bbox = opaque[y0:y1, x0:x1]
        bbox_fill = float(np.mean(bbox)) if bbox.size else 0.0
        info["bboxFill"] = round(bbox_fill, 4)
        interior = x0 > 4 and x1 < width - 4 and y0 > 4 and y1 < height - 4

    sa = _seedream_assets()
    hard = None
    measure_hard = getattr(sa, "_measure_hard_border_cut", None) if sa is not None else None
    if callable(measure_hard):
        try:
            candidate = measure_hard(rgba)
            if isinstance(candidate, dict):
                hard = candidate
        except Exception:
            hard = None
    if hard is None:
        hard = _local_hard_border_cut(rgba)
    info["hardBorderCut"] = bool(hard.get("hardBorderCut"))
    info["hardBorderCutRatio"] = float(hard.get("hardBorderCutRatio", 0.0))
    if info["hardBorderCut"]:
        info.update(ok=False, reason="hard_border_cut")
        return False, info
    if interior and bbox_fill > 0.92:
        info.update(ok=False, reason="interior_rectangular_patch")
        return False, info

    if bg_rgb is not None and target_rgb is not None and sa is not None:
        measure_residual = getattr(sa, "_measure_bg_residual", None)
        if callable(measure_residual):
            try:
                residual = measure_residual(_rgb(target_rgb), _rgb(bg_rgb), rgba[..., 3])
            except Exception:
                residual = None
            if isinstance(residual, dict):
                info["bgResidual"] = residual
                info["bgResidualDetected"] = bool(residual.get("bgResidualDetected"))
                info["bgResidualCorr"] = float(residual.get("bgResidualCorr", 0.0))
    return bool(info["ok"]), info


def _alpha_composite(bg_rgb: np.ndarray, fg_rgba: np.ndarray) -> np.ndarray:
    bg = _rgb(bg_rgb)
    fg = _fit(_rgba(fg_rgba), bg.shape[1], bg.shape[0])
    alpha = fg[..., 3:4].astype(np.float32) / 255.0
    comp = fg[..., :3].astype(np.float32) * alpha + bg.astype(np.float32) * (1.0 - alpha)
    return np.clip(comp + 0.5, 0, 255).astype(np.uint8)


def composite_score(rendered_rgb: np.ndarray, target_rgb: np.ndarray,
                    ui_mask: np.ndarray | None = None) -> dict:
    target = _rgb(target_rgb)
    height, width = target.shape[:2]
    rendered = _fit(_rgb(rendered_rgb), width, height)
    valid = _valid_mask(ui_mask, width, height)

    gray_a = cv2.cvtColor(rendered, cv2.COLOR_RGB2GRAY).astype(np.float64)
    gray_b = cv2.cvtColor(target, cv2.COLOR_RGB2GRAY).astype(np.float64)
    c1, c2 = (0.01 * 255) ** 2, (0.03 * 255) ** 2
    mu_a = cv2.GaussianBlur(gray_a, (11, 11), 1.5)
    mu_b = cv2.GaussianBlur(gray_b, (11, 11), 1.5)
    var_a = cv2.GaussianBlur(gray_a * gray_a, (11, 11), 1.5) - mu_a * mu_a
    var_b = cv2.GaussianBlur(gray_b * gray_b, (11, 11), 1.5) - mu_b * mu_b
    cov = cv2.GaussianBlur(gray_a * gray_b, (11, 11), 1.5) - mu_a * mu_b
    ssim_map = ((2 * mu_a * mu_b + c1) * (2 * cov + c2)) / (
        (mu_a * mu_a + mu_b * mu_b + c1) * (var_a + var_b + c2)
    )
    ssim = float(np.mean(ssim_map[valid]))

    edge_a = cv2.Canny(gray_a.astype(np.uint8), 50, 150) > 0
    edge_b = cv2.Canny(gray_b.astype(np.uint8), 50, 150) > 0
    kernel = np.ones((3, 3), dtype=np.uint8)
    edge_a = cv2.dilate(edge_a.astype(np.uint8), kernel) > 0
    edge_b = cv2.dilate(edge_b.astype(np.uint8), kernel) > 0
    edge_a &= valid
    edge_b &= valid
    if not edge_a.any() and not edge_b.any():
        edge_dice = 1.0
    else:
        intersection = np.count_nonzero(edge_a & edge_b)
        edge_dice = (2.0 * intersection + 1.0) / (np.count_nonzero(edge_a) + np.count_nonzero(edge_b) + 1.0)

    lab_a = cv2.cvtColor(rendered, cv2.COLOR_RGB2Lab)
    lab_b = cv2.cvtColor(target, cv2.COLOR_RGB2Lab)
    hist_mask = valid.astype(np.uint8) * 255
    hist_a = cv2.calcHist([lab_a], [1, 2], hist_mask, [24, 24], [0, 256, 0, 256])
    hist_b = cv2.calcHist([lab_b], [1, 2], hist_mask, [24, 24], [0, 256, 0, 256])
    cv2.normalize(hist_a, hist_a, alpha=1.0, beta=0.0, norm_type=cv2.NORM_L1)
    cv2.normalize(hist_b, hist_b, alpha=1.0, beta=0.0, norm_type=cv2.NORM_L1)
    distance = float(cv2.compareHist(hist_a, hist_b, cv2.HISTCMP_BHATTACHARYYA))
    lab_hist = 0.0 if not np.isfinite(distance) else max(0.0, 1.0 - distance)

    ssim = float(np.clip(ssim, 0.0, 1.0))
    edge_dice = float(np.clip(edge_dice, 0.0, 1.0))
    lab_hist = float(np.clip(lab_hist, 0.0, 1.0))
    score = float(np.clip(0.45 * ssim + 0.35 * edge_dice + 0.20 * lab_hist, 0.0, 1.0))
    return {"ssim": ssim, "edgeDice": edge_dice, "labHist": lab_hist, "score": score}


def clean_bg_under_cutout(bg_rgb: np.ndarray, fg_rgba: np.ndarray, inpaint_fn=None, use_ml: bool = True) -> tuple[np.ndarray, bool]:
    bg = _rgb(bg_rgb)
    height, width = bg.shape[:2]
    fg = _fit(_rgba(fg_rgba), width, height)
    alpha = (fg[..., 3] > 24).astype(np.uint8) * 255
    if not alpha.any():
        return bg.copy(), False

    radius = max(6, int(round(min(height, width) / 28)))
    core_kernel = cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (2 * radius + 1, 2 * radius + 1))
    core_mask = cv2.dilate(alpha, core_kernel)

    # Wider local search window for residue that escaped the core mask.
    search_radius = max(radius * 3, int(round(min(height, width) / 8)))
    search_kernel = cv2.getStructuringElement(
        cv2.MORPH_ELLIPSE, (2 * search_radius + 1, 2 * search_radius + 1)
    )
    search_mask = cv2.dilate(alpha, search_kernel)

    # One cheap Telea pass gives a smooth reference used only for color deviation.
    smooth_ref = cv2.inpaint(bg, search_mask, 5, cv2.INPAINT_TELEA)

    # Background statistics from the clean ring just outside the search window.
    outer_kernel = cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (4 * radius + 1, 4 * radius + 1))
    clean_ring = (cv2.dilate(search_mask, outer_kernel) > 0) & (search_mask == 0)
    ring_pixels = bg[clean_ring].astype(np.float32)
    ring_std = float(np.mean(np.std(ring_pixels, axis=0))) if ring_pixels.size else 0.0

    diff = np.abs(bg.astype(np.float32) - smooth_ref.astype(np.float32)).max(axis=2)
    threshold = max(28.0, ring_std * 3.0)
    deviate = ((diff > threshold) & (search_mask > 0)).astype(np.uint8)

    # Keep only deviating blobs that overlap the core mask; unrelated
    # background objects further out are never touched.
    num_labels, labels, stats, _ = cv2.connectedComponentsWithStats(deviate, connectivity=8)
    residue = np.zeros((height, width), np.uint8)
    for label in range(1, num_labels):
        if stats[label, cv2.CC_STAT_AREA] < 4:
            continue
        component = labels == label
        if np.any(core_mask[component] > 0):
            residue[component] = 255

    final_mask = cv2.bitwise_or(core_mask, residue)
    final_mask = cv2.dilate(final_mask, np.ones((3, 3), np.uint8), iterations=2)
    if not final_mask.any():
        return bg.copy(), False

    # Residual detection and repair both use final_mask only.
    inside = final_mask > 0
    gray = cv2.cvtColor(bg, cv2.COLOR_RGB2GRAY)
    grad_x = cv2.Sobel(gray, cv2.CV_32F, 1, 0, ksize=3)
    grad_y = cv2.Sobel(gray, cv2.CV_32F, 0, 1, ksize=3)
    gradient = cv2.magnitude(grad_x, grad_y)
    inside_grad = float(np.mean(gradient[inside]))
    p90_grad = float(np.percentile(gradient[inside], 90))
    ring = (cv2.dilate(final_mask, outer_kernel) > 0) & ~inside
    mean_gap, variance_ratio = 0.0, 1.0
    if ring.any():
        inside_gray = gray[inside].astype(np.float64)
        ring_gray = gray[ring].astype(np.float64)
        mean_gap = abs(float(inside_gray.mean() - ring_gray.mean()))
        variance_ratio = max(float(inside_gray.var()), float(ring_gray.var())) / max(
            1.0, min(float(inside_gray.var()), float(ring_gray.var()))
        )

    reference = cv2.inpaint(bg, final_mask, 5, cv2.INPAINT_TELEA)
    l1_gap = float(np.mean(np.abs(bg.astype(np.float32) - reference.astype(np.float32))[inside]))
    needs_cleaning = l1_gap >= 10.0 or (
        mean_gap >= 8.0 and (inside_grad >= 18.0 or p90_grad >= 45.0)
    ) or (mean_gap >= 6.0 and variance_ratio >= 6.0)
    if not needs_cleaning:
        return bg.copy(), False

    cleaned = None
    if inpaint_fn is not None:
        try:
            cleaned = inpaint_fn(bg.copy(), final_mask.copy())
            cleaned = cleaned[0] if isinstance(cleaned, tuple) else cleaned
        except Exception:
            cleaned = None
    elif use_ml and max(height, width) >= 384:
        sa = _seedream_assets()
        ml_requested = getattr(sa, "_ml_requested", None) if sa is not None else None
        inpaint_subject = getattr(sa, "_inpaint_subject_clean_bg", None) if sa is not None else None
        if callable(ml_requested) and callable(inpaint_subject):
            try:
                if ml_requested():
                    cleaned = inpaint_subject(
                        bg,
                        final_mask,
                        dilate_px=max(8, radius),
                        return_backend=True,
                    )[0]
            except Exception:
                cleaned = None
    if cleaned is None:
        cleaned = reference
    cleaned = _fit(_rgb(cleaned), width, height)
    return cleaned, True


def default_local_decompose(frame_rgb: np.ndarray,
                            ui_mask: np.ndarray | None = None) -> tuple[np.ndarray, np.ndarray]:
    frame = _rgb(frame_rgb)
    height, width = frame.shape[:2]
    ui = _ui_mask_bool(ui_mask, width, height)
    work_frame = frame.copy()

    if ui is not None and ui.any():
        ui_u8 = ui.astype(np.uint8) * 255
        repaired = None
        if max(height, width) >= 384:
            sa = _seedream_assets()
            inpaint_subject = getattr(sa, "_inpaint_subject_clean_bg", None) if sa is not None else None
            ml_requested = getattr(sa, "_ml_requested", None) if sa is not None else None
            if callable(inpaint_subject) and (
                not callable(ml_requested) or bool(ml_requested())
            ):
                try:
                    repaired = inpaint_subject(
                        work_frame,
                        ui_u8,
                        dilate_px=8,
                        return_backend=True,
                    )[0]
                except Exception:
                    repaired = None
        if repaired is None:
            repaired = cv2.inpaint(work_frame, ui_u8, 5, cv2.INPAINT_TELEA)
        work_frame = _fit(_rgb(repaired), width, height)

    if max(height, width) >= 384:
        sa = _seedream_assets()
        foreground_fn = getattr(sa, "_foreground_from_birefnet", None) if sa is not None else None
        ml_requested = getattr(sa, "_ml_requested", None) if sa is not None else None
        ml_available = callable(foreground_fn) and (
            not callable(ml_requested) or bool(ml_requested())
        )
        if ml_available:
            try:
                fg_est, alpha_arr, _ = foreground_fn(work_frame, None)
            except ValueError as exc:
                raise ValueError("no clean foreground object") from exc
            except Exception:
                pass
            else:
                try:
                    fg_est = _fit(_rgb(fg_est), width, height)
                    alpha_arr = np.asarray(alpha_arr)
                    alpha_arr = alpha_arr[..., 0] if alpha_arr.ndim == 3 else alpha_arr
                    if alpha_arr.shape[:2] != (height, width):
                        alpha_arr = cv2.resize(
                            alpha_arr.astype(np.uint8),
                            (width, height),
                            interpolation=cv2.INTER_NEAREST,
                        )
                    alpha_arr = np.clip(alpha_arr, 0, 255).astype(np.uint8)
                except Exception as exc:
                    raise ValueError("no clean foreground object") from exc
                if ui is not None:
                    alpha_arr = _strip_isolated_ui_from_alpha(alpha_arr, ui)
                fg_rgba = np.dstack((fg_est, alpha_arr))
                valid, _ = validate_cutout_quality(fg_rgba)
                if not valid:
                    raise ValueError("no clean foreground object")
                try:
                    bg_rgb = sa._inpaint_subject_clean_bg(
                        work_frame,
                        alpha_arr,
                        dilate_px=14,
                        return_backend=True,
                    )[0]
                    bg_rgb = _fit(_rgb(bg_rgb), width, height)
                except Exception:
                    inpaint_radius = max(3, int(round(min(height, width) / 120)))
                    kernel = cv2.getStructuringElement(
                        cv2.MORPH_ELLIPSE,
                        (2 * inpaint_radius + 1, 2 * inpaint_radius + 1),
                    )
                    bg_rgb = cv2.inpaint(
                        work_frame,
                        cv2.dilate((alpha_arr > 24).astype(np.uint8) * 255, kernel),
                        5,
                        cv2.INPAINT_TELEA,
                    )
                return bg_rgb, fg_rgba

    bgr = cv2.cvtColor(work_frame, cv2.COLOR_RGB2BGR)
    margin = max(2, int(round(min(height, width) * 0.06)))
    x, y = margin, margin
    rect_w, rect_h = max(1, width - 2 * margin), max(1, height - 2 * margin)
    mask = np.full((height, width), cv2.GC_BGD, dtype=np.uint8)
    mask[y:y + rect_h, x:x + rect_w] = cv2.GC_PR_FGD
    foreground = None
    try:
        bgd_model, fgd_model = np.zeros((1, 65), np.float64), np.zeros((1, 65), np.float64)
        cv2.grabCut(bgr, mask, None, bgd_model, fgd_model, 3, cv2.GC_INIT_WITH_MASK)
        candidate = (mask == cv2.GC_FGD) | (mask == cv2.GC_PR_FGD)
        if ui is not None:
            candidate &= ~ui
        ratio = float(candidate.mean())
        if 0.01 <= ratio <= 0.78:
            foreground = candidate
    except cv2.error:
        foreground = None

    if foreground is None:
        gray = cv2.cvtColor(work_frame, cv2.COLOR_RGB2GRAY)
        gx = cv2.Sobel(gray, cv2.CV_32F, 1, 0, ksize=3)
        gy = cv2.Sobel(gray, cv2.CV_32F, 0, 1, ksize=3)
        edges = cv2.magnitude(gx, gy)
        edges /= max(float(edges.max()), 1.0)
        yy, xx = np.mgrid[0:height, 0:width]
        weight = np.exp(-(((xx - width / 2) / max(width * 0.38, 1.0)) ** 2
                          + ((yy - height / 2) / max(height * 0.38, 1.0)) ** 2))
        central = (((xx - width / 2) / max(width * 0.48, 1.0)) ** 2
                   + ((yy - height / 2) / max(height * 0.48, 1.0)) ** 2) <= 1.0
        saliency = 0.7 * edges + 0.3 * weight
        threshold = float(np.percentile(saliency[central], 60)) if central.any() else 0.0
        foreground = (saliency >= threshold) & central
        if float(foreground.mean()) < 0.01:
            foreground = central
        if ui is not None:
            foreground &= ~ui

    binary = foreground.astype(np.uint8) * 255
    binary = cv2.morphologyEx(binary, cv2.MORPH_CLOSE, np.ones((5, 5), dtype=np.uint8))
    binary = cv2.morphologyEx(binary, cv2.MORPH_OPEN, np.ones((3, 3), dtype=np.uint8))
    sigma = max(1.0, min(height, width) / 240.0)
    soft_alpha = cv2.GaussianBlur(binary, (0, 0), sigma)
    alpha = np.clip(soft_alpha.astype(np.float32) * 1.08 - 8.0, 0, 255).astype(np.uint8)
    if ui is not None:
        alpha = _strip_isolated_ui_from_alpha(alpha, ui)
        binary[ui] = 0
    fg_rgba = np.dstack((work_frame, alpha))
    valid, _ = validate_cutout_quality(fg_rgba)
    if not valid:
        raise ValueError("no clean foreground object")

    inpaint_radius = max(3, int(round(min(height, width) / 120)))
    inpaint_kernel = cv2.getStructuringElement(
        cv2.MORPH_ELLIPSE, (2 * inpaint_radius + 1, 2 * inpaint_radius + 1)
    )
    bg_rgb = cv2.inpaint(work_frame, cv2.dilate(binary, inpaint_kernel), 5, cv2.INPAINT_TELEA)
    return bg_rgb, fg_rgba


_ASSET_POOL_CACHE: dict = {}


def resolve_beat_assets(beat: dict, asset_dirs: list[Path] | None = None,
                        ui_mask: np.ndarray | None = None, inpaint_fn=None,
                        local_decompose_fn=None, cloud_redraw_fn=None,
                        allow_cloud_gen: bool = False, quality_threshold: float = 0.72) -> dict:
    target = _rgb(beat["midFrame"])
    height, width = target.shape[:2]
    route = str(beat.get("route", "rigid")).lower()
    ui = _ui_mask_bool(ui_mask, width, height)
    paths: list[Path] = []

    for directory in asset_dirs or []:
        root = Path(directory)
        if root.is_dir():
            paths.extend(p for p in root.rglob("*") if p.is_file() and p.suffix.lower() == ".png")
    paths.sort(key=lambda p: str(p).lower())

    # Pools only ever hold lightweight screening records, never full frames:
    # (path_str, is_opaque, thumbnail), with 3-channel plate thumbs and
    # 4-channel cutout thumbs. Full-resolution pixels are decoded later for the
    # small set of finalists that actually need scoring or compositing.
    screen_max, thumb_max = 320, 160
    top_plates, top_fgs = 8, 8
    top_k, max_pairs = 16, 48

    def _shrink(image: np.ndarray, max_side: int) -> np.ndarray:
        height_px, width_px = image.shape[:2]
        longest = max(height_px, width_px)
        if longest <= max_side:
            return np.ascontiguousarray(image)
        scale = float(max_side) / float(longest)
        thumb_w = max(1, int(round(width_px * scale)))
        thumb_h = max(1, int(round(height_px * scale)))
        return cv2.resize(image, (thumb_w, thumb_h), interpolation=cv2.INTER_AREA)

    def _screen_file(path: Path):
        raw = np.fromfile(str(path), dtype=np.uint8)
        image = cv2.imdecode(raw, cv2.IMREAD_UNCHANGED) if raw.size else None
        if image is None:
            return None, None
        if image.ndim == 3 and image.shape[2] == 4:
            # Screen and validate on a shrunk copy, then drop the full decode.
            small = _shrink(cv2.cvtColor(image, cv2.COLOR_BGRA2RGBA), screen_max)
            del image, raw
            alpha = small[..., 3]
            opaque_ratio = float(np.mean(alpha > 24))
            if opaque_ratio < 0.003:
                return None, None
            fg_entry = None
            if opaque_ratio <= 0.85:
                valid, _ = validate_cutout_quality(small)
                if valid:
                    fg_entry = (str(path), False, _shrink(small[..., :4], thumb_max))
            is_opaque = float(np.mean(alpha <= 24)) < 0.02
            plate_entry = None
            if is_opaque:
                plate_entry = (str(path), True, _shrink(small[..., :3], thumb_max))
            return plate_entry, fg_entry
        rgb = cv2.cvtColor(image, cv2.COLOR_BGR2RGB) if image.ndim == 3 else cv2.cvtColor(
            image, cv2.COLOR_GRAY2RGB
        )
        del image, raw
        # Opaque plates skip the 320px screen step: one shrink straight to the
        # thumbnail is enough for ranking.
        return (str(path), True, _shrink(rgb, thumb_max)), None

    cache_key = None
    if paths:
        cache_key = (
            tuple(str(Path(d).resolve()) for d in (asset_dirs or [])),
            len(paths),
            max((p.stat().st_mtime_ns for p in paths), default=0),
        )
    if cache_key is not None and cache_key in _ASSET_POOL_CACHE:
        cached_plates, cached_fgs = _ASSET_POOL_CACHE[cache_key]
        plate_entries = list(cached_plates)
        fg_entries = list(cached_fgs)
    else:
        plate_entries, fg_entries = [], []
        for path in paths:
            plate_entry, fg_entry = _screen_file(path)
            if plate_entry is not None:
                plate_entries.append(plate_entry)
            if fg_entry is not None:
                fg_entries.append(fg_entry)
        if cache_key is not None:
            if len(_ASSET_POOL_CACHE) >= 8:
                _ASSET_POOL_CACHE.pop(next(iter(_ASSET_POOL_CACHE)))
            _ASSET_POOL_CACHE[cache_key] = (list(plate_entries), list(fg_entries))

    base_fill = np.median(target.reshape(-1, 3), axis=0).astype(np.uint8)
    if fg_entries and not plate_entries:
        fill_scale = min(1.0, float(thumb_max) / float(max(height, width)))
        solid_w = max(1, int(round(width * fill_scale)))
        solid_h = max(1, int(round(height * fill_scale)))
        plate_entries.append(
            ("<solid>", True, np.full((solid_h, solid_w, 3), base_fill, dtype=np.uint8))
        )

    best = None
    best_plate = None
    best_layered_raw_plate = None

    def consider(mode: str, bg, fg, metrics: dict, provenance: dict, cleaned: bool) -> None:
        nonlocal best, best_plate
        if bg is None:
            return
        bg = _fit(_rgb(bg), width, height)
        fg = None if fg is None else _fit(_rgba(fg), width, height)
        candidate = {
            "mode": mode, "bgRgb": bg, "fgRgba": fg,
            "compositeScore": float(metrics["score"]), "metrics": metrics,
            "provenance": provenance, "wasBgCleaned": bool(cleaned),
        }
        if mode == "plate" and (
            best_plate is None or candidate["compositeScore"] > best_plate["compositeScore"]
        ):
            best_plate = candidate
        if (
            mode in {"layered", "local_split"}
            and route == "rigid"
            and best_plate is not None
            and best_plate["compositeScore"] >= 0.85
        ):
            if candidate["compositeScore"] <= best_plate["compositeScore"] + 0.035:
                return
            if fg is None:
                return
            valid, info = validate_cutout_quality(fg, bg, target)
            if not valid or info.get("bgResidualDetected"):
                return
        if best is None or candidate["compositeScore"] > best["compositeScore"]:
            best = candidate

    # Thumbnail-scale targets are reused across every entry that shares a size.
    target_thumb_cache: dict = {}

    def _screen_target(thumb_w: int, thumb_h: int):
        cached = target_thumb_cache.get((thumb_w, thumb_h))
        if cached is None:
            cached = (
                _fit(target, thumb_w, thumb_h),
                None if ui_mask is None else _ui_mask_bool(ui_mask, thumb_w, thumb_h),
            )
            target_thumb_cache[(thumb_w, thumb_h)] = cached
        return cached

    plate_rank = []
    for index, (_, _, plate_thumb) in enumerate(plate_entries):
        thumb_h, thumb_w = plate_thumb.shape[:2]
        small_target, small_mask = _screen_target(thumb_w, thumb_h)
        metrics = composite_score(plate_thumb, small_target, small_mask)
        plate_rank.append((float(metrics["score"]), index))
    plate_rank.sort(key=lambda item: item[0], reverse=True)

    full_plates: dict[int, np.ndarray | None] = {}
    full_fgs: dict[int, np.ndarray | None] = {}

    def _load_plate(index: int):
        if index in full_plates:
            return full_plates[index]
        plate_path = plate_entries[index][0]
        if plate_path == "<solid>":
            full = np.full((height, width, 3), base_fill, dtype=np.uint8)
        else:
            raw = np.fromfile(plate_path, dtype=np.uint8)
            image = cv2.imdecode(raw, cv2.IMREAD_UNCHANGED) if raw.size else None
            if image is None:
                full = None
            elif image.ndim == 3 and image.shape[2] == 4:
                full = _fit(cv2.cvtColor(image, cv2.COLOR_BGRA2RGBA)[..., :3], width, height)
            elif image.ndim == 3:
                full = _fit(cv2.cvtColor(image, cv2.COLOR_BGR2RGB), width, height)
            else:
                full = _fit(cv2.cvtColor(image, cv2.COLOR_GRAY2RGB), width, height)
        full_plates[index] = full
        return full

    def _load_fg(index: int):
        if index in full_fgs:
            return full_fgs[index]
        raw = np.fromfile(fg_entries[index][0], dtype=np.uint8)
        image = cv2.imdecode(raw, cv2.IMREAD_UNCHANGED) if raw.size else None
        if image is None:
            full = None
        elif image.ndim == 3 and image.shape[2] == 4:
            full = _fit(cv2.cvtColor(image, cv2.COLOR_BGRA2RGBA), width, height)
        else:
            full = _fit(_rgba(image), width, height)
        full_fgs[index] = full
        return full

    # Only the strongest plates are ever decoded at full resolution.
    plate_index = {index for _, index in plate_rank[:top_plates]}
    # Rank order keeps ties deterministic across runs.
    for _, index in plate_rank[:top_plates]:
        plate = _load_plate(index)
        if plate is None:
            continue
        metrics = composite_score(plate, target, ui_mask)
        consider("plate", plate, None, metrics,
                 {"source": "plate", "asset": plate_entries[index][0], "route": route}, False)

    # Two-stage coarse screen: layered candidates only need the strongest
    # plates and foregrounds, so large pools avoid a full product. Pools of 8
    # or fewer keep every entry, so their pairing set is unchanged.
    fg_rank = []
    for index, (_, _, fg_thumb) in enumerate(fg_entries):
        thumb_h, thumb_w = fg_thumb.shape[:2]
        small_target, small_mask = _screen_target(thumb_w, thumb_h)
        solid_thumb = np.empty((thumb_h, thumb_w, 3), dtype=np.uint8)
        solid_thumb[...] = base_fill
        metrics = composite_score(
            _alpha_composite(solid_thumb, fg_thumb), small_target, small_mask
        )
        fg_rank.append((float(metrics["score"]), index))
    fg_rank.sort(key=lambda item: item[0], reverse=True)
    fg_index = {index for _, index in fg_rank[:top_fgs]}

    # Same-directory pairings stay eligible only while both assets survive the
    # wider top-k screen; cap the total so a large pool cannot explode into a
    # full product of plate/foreground combinations.
    top_k_plates = {index for _, index in plate_rank[:top_k]}
    top_k_fgs = {index for _, index in fg_rank[:top_k]}
    pairs = {(plate_i, fg_i) for plate_i in plate_index for fg_i in fg_index}
    for plate_i, (plate_path, _, _) in enumerate(plate_entries):
        if plate_i not in top_k_plates:
            continue
        plate_dir = Path(plate_path).parent
        for fg_i, (fg_path, _, _) in enumerate(fg_entries):
            if fg_i in top_k_fgs and Path(fg_path).parent == plate_dir:
                pairs.add((plate_i, fg_i))

    for plate_i, fg_i in sorted(pairs)[:max_pairs]:
        plate = _load_plate(plate_i)
        rgba = _load_fg(fg_i)
        if plate is None or rgba is None:
            continue
        plate_path = plate_entries[plate_i][0]
        fg_path = fg_entries[fg_i][0]
        # Coarse screen on the uncleaned composite: inpainting is expensive and
        # only worth running for candidates close to the best score so far.
        coarse = composite_score(_alpha_composite(plate, rgba), target, ui_mask)
        if best is not None and float(coarse["score"]) <= best["compositeScore"] - 0.18:
            continue
        cleaned_bg, was_cleaned = clean_bg_under_cutout(
            plate, rgba, inpaint_fn=inpaint_fn, use_ml=False
        )
        comp = _alpha_composite(cleaned_bg, rgba)
        metrics = composite_score(comp, target, ui_mask)
        previous_best = best
        consider("layered", cleaned_bg, rgba, metrics,
                 {"source": "layered", "plate": plate_path, "foreground": fg_path,
                  "route": route}, was_cleaned)
        if best is not previous_best and best is not None and best["mode"] == "layered":
            best_layered_raw_plate = plate

    # Release the pair loop's last full-resolution references before later stages.
    plate = rgba = cleaned_bg = comp = None

    ml_invoked = False
    if (best is not None and best["mode"] == "layered" and best["wasBgCleaned"]
            and best.get("fgRgba") is not None and inpaint_fn is None
            and max(height, width) >= 384 and best_layered_raw_plate is not None):
        ml_invoked = True
        ml_bg, _ = clean_bg_under_cutout(
            best_layered_raw_plate, best["fgRgba"], inpaint_fn=None, use_ml=True
        )
        ml_metrics = composite_score(
            _alpha_composite(ml_bg, best["fgRgba"]), target, ui_mask
        )
        best["bgRgb"] = ml_bg
        best["metrics"] = ml_metrics
        best["compositeScore"] = float(ml_metrics["score"])

    low_confidence = best is None or best["compositeScore"] < 0.85
    missing_foreground = route == "deformable" and best is not None and best.get("fgRgba") is None
    if route == "deformable" and (low_confidence or missing_foreground):
        decompose = local_decompose_fn or default_local_decompose
        if local_decompose_fn is None and max(height, width) >= 384:
            # The default decomposition may run ML cleanup on large frames.
            ml_invoked = True
        accepts_ui = False
        try:
            accepts_ui = any(
                parameter.name == "ui_mask"
                or parameter.kind == inspect.Parameter.VAR_KEYWORD
                for parameter in inspect.signature(decompose).parameters.values()
            )
        except (TypeError, ValueError):
            accepts_ui = False
        try:
            if accepts_ui:
                try:
                    local_bg, local_fg = decompose(target, ui_mask=ui_mask)
                except TypeError:
                    local_bg, local_fg = decompose(target)
            else:
                local_bg, local_fg = decompose(target)
            if local_fg is not None:
                local_fg = _fit(_rgba(local_fg), width, height)
                if ui is not None:
                    local_fg[..., 3] = _strip_isolated_ui_from_alpha(local_fg[..., 3], ui)
                valid, _ = validate_cutout_quality(local_fg)
                if valid:
                    comp = _alpha_composite(local_bg, local_fg)
                    metrics = composite_score(comp, target, ui_mask)
                    consider("local_split", local_bg, local_fg, metrics,
                             {"source": "local_split", "route": route}, True)
        except Exception:
            pass

    cloud_called = False
    if allow_cloud_gen and cloud_redraw_fn is not None and (
        best is None or best["compositeScore"] < quality_threshold
    ):
        cloud_called = True
        try:
            result = cloud_redraw_fn(beat, dict(best) if best is not None else None)
            if isinstance(result, tuple):
                cloud_bg, cloud_fg = result[0], (result[1] if len(result) > 1 else None)
            elif isinstance(result, dict):
                cloud_bg = result.get("bgRgb", result.get("bg_rgb"))
                cloud_fg = result.get("fgRgba", result.get("fg_rgba"))
            else:
                cloud_bg, cloud_fg = result, None
            if cloud_bg is not None:
                comp = _alpha_composite(cloud_bg, cloud_fg) if cloud_fg is not None else _rgb(cloud_bg)
                metrics = composite_score(comp, target, ui_mask)
                consider("cloud", cloud_bg, cloud_fg, metrics,
                         {"source": "cloud_redraw", "route": route}, False)
        except Exception:
            pass

    if best is None or best["compositeScore"] < 0.65:
        metrics = composite_score(target, target, ui_mask)
        best = {
            "mode": "plate", "bgRgb": target.copy(), "fgRgba": None,
            "compositeScore": float(metrics["score"]), "metrics": metrics,
            "provenance": {"source": "target_fallback", "route": route},
            "wasBgCleaned": False,
        }

    best["cloudCalled"] = cloud_called
    if ui is not None and best.get("fgRgba") is not None:
        best["fgRgba"][..., 3] = _strip_isolated_ui_from_alpha(
            best["fgRgba"][..., 3], ui
        )
    if ml_invoked:
        # Best keeps its own copies; release the transient pools and collect.
        full_plates.clear()
        full_fgs.clear()
        plate_entries.clear()
        fg_entries.clear()
        target_thumb_cache.clear()
        best_layered_raw_plate = None
        import gc
        gc.collect()
    return best
