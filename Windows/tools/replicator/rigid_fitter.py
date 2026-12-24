"""Rigid (similarity) motion fitting for beat-synced frame sequences."""

from __future__ import annotations

import cv2
import numpy as np

HOLD_DX = 0.35
HOLD_DY = 0.35
HOLD_DROT = 0.15
HOLD_DSCALE = 0.003

ZERO_KEY = {"dx": 0.0, "dy": 0.0, "scale": 1.0, "rotationDeg": 0.0}


def _matrix(h: int, w: int, key: dict) -> np.ndarray:
    """Build a center-anchored similarity matrix from a keyframe."""
    m = cv2.getRotationMatrix2D((w / 2.0, h / 2.0), float(key.get("rotationDeg", 0.0)), float(key.get("scale", 1.0)))
    m[0, 2] += float(key.get("dx", 0.0))
    m[1, 2] += float(key.get("dy", 0.0))
    return m


def _decompose(m: np.ndarray, h: int, w: int) -> dict:
    """Recover (dx, dy, scale, rotationDeg) from a forward similarity matrix."""
    cx, cy = w / 2.0, h / 2.0
    mx = m[0, 0] * cx + m[0, 1] * cy + m[0, 2]
    my = m[1, 0] * cx + m[1, 1] * cy + m[1, 2]
    return {
        "dx": float(mx - cx),
        "dy": float(my - cy),
        "scale": float(np.hypot(m[0, 0], m[1, 0])),
        "rotationDeg": float(-np.degrees(np.arctan2(m[1, 0], m[0, 0]))),
    }


def render_rigid_frame(bg_rgb: np.ndarray, fg_rgba: np.ndarray | None, bg_kf: dict, fg_kf: dict | None = None) -> np.ndarray:
    """Warp background and optional foreground, then alpha-composite to RGB."""
    h, w = bg_rgb.shape[:2]
    bg = cv2.warpAffine(bg_rgb, _matrix(h, w, bg_kf), (w, h), flags=cv2.INTER_LINEAR, borderMode=cv2.BORDER_REPLICATE)
    if fg_rgba is None:
        return np.ascontiguousarray(bg.astype(np.uint8))
    fg = fg_rgba if fg_rgba.shape[:2] == (h, w) else cv2.resize(fg_rgba, (w, h), interpolation=cv2.INTER_LINEAR)
    fg = cv2.warpAffine(fg, _matrix(h, w, fg_kf or bg_kf), (w, h), flags=cv2.INTER_LINEAR,
                        borderMode=cv2.BORDER_CONSTANT, borderValue=(0, 0, 0, 0))
    alpha = fg[:, :, 3:4].astype(np.float32) / 255.0
    out = fg[:, :, :3].astype(np.float32) * alpha + bg.astype(np.float32) * (1.0 - alpha)
    return np.clip(out, 0.0, 255.0).astype(np.uint8)


def _gray(frame: np.ndarray) -> np.ndarray:
    return frame if frame.ndim == 2 else cv2.cvtColor(frame, cv2.COLOR_RGB2GRAY)


def _mask(h: int, w: int, ui_mask: np.ndarray | None, fg_alpha: np.ndarray | None, inside_fg: bool = False) -> np.ndarray:
    valid = np.full((h, w), 255, np.uint8)
    if ui_mask is not None:
        ui = cv2.resize((np.asarray(ui_mask) > 0).astype(np.uint8) * 255, (w, h), interpolation=cv2.INTER_NEAREST)
        valid[ui > 127] = 0
    if fg_alpha is not None:
        area = cv2.dilate((fg_alpha > 8).astype(np.uint8) * 255, np.ones((11, 11), np.uint8))
        if inside_fg:
            valid = cv2.bitwise_and(valid, area)
        else:
            valid[area > 0] = 0
    return valid


def _phase_shift(anchor: np.ndarray, frame: np.ndarray, valid: np.ndarray | None = None) -> dict:
    """Estimate translation inside the selected region. Hold if no signal is measurable."""
    if valid is not None:
        x, y, w, h = cv2.boundingRect(valid)
        if min(w, h) < 8:
            return dict(ZERO_KEY)
        anchor = anchor[y:y+h, x:x+w]
        frame = frame[y:y+h, x:x+w]
        valid = valid[y:y+h, x:x+w] > 0
    h, w = anchor.shape
    size = (max(2, round(w*.25)), max(2, round(h*.25)))
    win = cv2.createHanningWindow(size, cv2.CV_32F)
    signals = []
    for image in (anchor, frame):
        selected = image if valid is None else image[valid]
        if selected.size < 16 or selected.std() < 1.0:
            return dict(ZERO_KEY)
        centered = image.astype(np.float32) - np.float32(selected.mean())
        if valid is not None:
            centered[~valid] = 0
        signals.append(cv2.resize(centered, size, interpolation=cv2.INTER_AREA) * win)
    (dx, dy), confidence = cv2.phaseCorrelate(*signals)
    if not np.isfinite([dx, dy, confidence]).all() or confidence < .1:
        return dict(ZERO_KEY)
    return {"dx": float(dx*w/size[0]), "dy": float(dy*h/size[1]), "scale": 1.0, "rotationDeg": 0.0}


def _track(grays: list[np.ndarray], anchor_idx: int, valid: np.ndarray) -> list[dict]:
    """Track features from the anchor frame to every other frame."""
    anchor = grays[anchor_idx]
    h, w = anchor.shape[:2]
    keys = [dict(ZERO_KEY) for _ in grays]
    pts = cv2.goodFeaturesToTrack(anchor, 400, 0.01, 8, mask=valid)
    p0 = None if pts is None else pts.reshape(-1, 1, 2)
    valid_mask = valid > 127
    for i, frame in enumerate(grays):
        if i == anchor_idx:
            continue
        if i > 0 and valid_mask.any():
            diff = float(np.abs(frame[valid_mask].astype(np.float32) - grays[i - 1][valid_mask].astype(np.float32)).mean())
            if diff < 0.85 and i - 1 != anchor_idx:
                keys[i] = dict(keys[i - 1])
                continue
        if p0 is not None:
            p1, st, _ = cv2.calcOpticalFlowPyrLK(anchor, frame, p0, None)
            if p1 is not None and st is not None:
                good = st.reshape(-1) == 1
                if int(good.sum()) >= 6:
                    m, inl = cv2.estimateAffinePartial2D(p0[good], p1[good], method=cv2.RANSAC, ransacReprojThreshold=3.0)
                    if m is not None and inl is not None and int(inl.sum()) >= 6:
                        dec = _decompose(m, h, w)
                        if 0.72 <= dec["scale"] <= 1.38 and abs(dec["rotationDeg"]) <= 30.0:
                            keys[i] = dec
                            continue
        keys[i] = _phase_shift(anchor, frame, valid)
    return _smooth_keys(keys)


def _smooth_keys(keys: list[dict]) -> list[dict]:
    """Suppress isolated RANSAC spikes and high-frequency jitter without distorting ramps."""
    n = len(keys)
    if n < 5:
        return keys
    out = [dict(k) for k in keys]
    kernel = np.array([1.0, 4.0, 6.0, 4.0, 1.0], dtype=np.float64) / 16.0
    for attr, spike_tol in (("dx", 3.5), ("dy", 3.5), ("rotationDeg", 1.2), ("scale", 0.02)):
        arr = np.array([float(k[attr]) for k in out], dtype=np.float64)
        # First pass: clamp isolated 1-frame spikes relative to neighbor midpoint (0 error on linear ramps).
        despiked = arr.copy()
        for t in range(1, n - 1):
            mid = 0.5 * (arr[t - 1] + arr[t + 1])
            if abs(arr[t] - mid) > spike_tol:
                despiked[t] = mid
        # Second pass: linear-extrapolated 5-tap binomial filter (exact on linear motion, kills shimmer).
        smoothed = despiked
        for _ in range(2 if n >= 7 else 1):
            l1 = 2.0 * smoothed[0] - smoothed[1]
            l2 = 2.0 * l1 - smoothed[0]
            r1 = 2.0 * smoothed[-1] - smoothed[-2]
            r2 = 2.0 * r1 - smoothed[-1]
            padded = np.concatenate([[l2, l1], smoothed, [r1, r2]])
            smoothed = np.convolve(padded, kernel, mode="valid")
        for t in range(n):
            out[t][attr] = float(smoothed[t])
    return out


def _snap_holds(keys: list[dict]) -> list[dict]:
    """Freeze parameters while motion stays below the hold thresholds."""
    out = [dict(keys[0])] if keys else []
    for key in keys[1:]:
        prev = out[-1]
        still = (abs(key["dx"] - prev["dx"]) <= HOLD_DX
                 and abs(key["dy"] - prev["dy"]) <= HOLD_DY
                 and abs(key["rotationDeg"] - prev["rotationDeg"]) <= HOLD_DROT
                 and abs(key["scale"] - prev["scale"]) <= HOLD_DSCALE)
        out.append(dict(prev) if still else dict(key))
    return out


def _anchor_clipped_fg_keys(fg_alpha: np.ndarray, fg_keys: list[dict], h: int, w: int) -> list[dict]:
    """Keep edge-clipped foreground cutouts flush against their clipped borders so limbs/torsos don't detach."""
    if not fg_keys:
        return fg_keys
    solid = fg_alpha > 128
    touches_top = bool(solid[0, :].any())
    touches_bottom = bool(solid[-1, :].any())
    touches_left = bool(solid[:, 0].any())
    touches_right = bool(solid[:, -1].any())
    if not (touches_top or touches_bottom or touches_left or touches_right):
        return fg_keys
    ys, xs = np.nonzero(solid)
    # Sample clipped boundary extremes to guarantee transformed clipped edges stay outside/on canvas border.
    corners = []
    if touches_top:
        tx = xs[ys == 0]
        corners.extend([(float(tx.min()), 0.0), (float(tx.max()), 0.0)])
    if touches_bottom:
        bx = xs[ys == h - 1]
        corners.extend([(float(bx.min()), float(h - 1)), (float(bx.max()), float(h - 1))])
    if touches_left:
        ly = ys[xs == 0]
        corners.extend([(0.0, float(ly.min())), (0.0, float(ly.max()))])
    if touches_right:
        ry = ys[xs == w - 1]
        corners.extend([(float(w - 1), float(ry.min())), (float(w - 1), float(ry.max()))])

    out = []
    for key in fg_keys:
        k = dict(key)
        # Disallow shrinking below 1.0 when cutout spans across frame borders.
        if (touches_left and touches_right) or (touches_top and touches_bottom) or touches_bottom:
            k["scale"] = max(1.0, float(k.get("scale", 1.0)))
        if touches_left and touches_right:
            k["rotationDeg"] = 0.0 if abs(float(k.get("rotationDeg", 0.0))) < 6.0 else float(k["rotationDeg"])
        m = _matrix(h, w, k)
        # Adjust dx/dy just enough so clipped boundary edges stay flush at border (never float inside).
        if touches_left:
            pts_l = np.array([[0.0, float(ys[xs == 0].min())], [0.0, float(ys[xs == 0].max())]])
            tx_l = pts_l @ m[:, :2].T + m[:, 2]
            if tx_l[:, 0].max() > 0.0:
                k["dx"] -= float(tx_l[:, 0].max())
        if touches_right:
            pts_r = np.array([[float(w - 1), float(ys[xs == w - 1].min())], [float(w - 1), float(ys[xs == w - 1].max())]])
            m = _matrix(h, w, k)
            tx_r = pts_r @ m[:, :2].T + m[:, 2]
            if tx_r[:, 0].min() < float(w - 1):
                k["dx"] += float((w - 1) - tx_r[:, 0].min())
        if touches_bottom:
            pts_b = np.array([[float(xs[ys == h - 1].min()), float(h - 1)], [float(xs[ys == h - 1].max()), float(h - 1)]])
            m = _matrix(h, w, k)
            ty_b = pts_b @ m[:, :2].T + m[:, 2]
            if ty_b[:, 1].min() < float(h - 1):
                k["dy"] += float((h - 1) - ty_b[:, 1].min())
        if touches_top:
            pts_t = np.array([[float(xs[ys == 0].min()), 0.0], [float(xs[ys == 0].max()), 0.0]])
            m = _matrix(h, w, k)
            ty_t = pts_t @ m[:, :2].T + m[:, 2]
            if ty_t[:, 1].max() > 0.0:
                k["dy"] -= float(ty_t[:, 1].max())
        out.append(k)
    return _smooth_keys(out)


def fit_rigid_beat(beat_frames_rgb: list[np.ndarray], bg_rgb: np.ndarray, fg_rgba: np.ndarray | None = None,
                   ui_mask: np.ndarray | None = None, fps: float = 24.0) -> dict:
    """Fit per-frame rigid keys against a background plate and render the beat."""
    if not beat_frames_rgb:
        raise ValueError("beat_frames_rgb must contain at least one frame")
    h, w = beat_frames_rgb[0].shape[:2]
    frames = [f if f.shape[:2] == (h, w) else cv2.resize(f, (w, h), interpolation=cv2.INTER_AREA) for f in beat_frames_rgb]
    bg = bg_rgb if bg_rgb.shape[:2] == (h, w) else cv2.resize(bg_rgb, (w, h), interpolation=cv2.INTER_AREA)
    fg = None
    if fg_rgba is not None:
        fg = fg_rgba if fg_rgba.shape[:2] == (h, w) else cv2.resize(fg_rgba, (w, h), interpolation=cv2.INTER_AREA)
    fg_alpha = fg[:, :, 3] if fg is not None else None

    anchor_idx = len(frames) // 2
    grays = [_gray(f) for f in frames]
    bg_keys = _snap_holds(_track(grays, anchor_idx, _mask(h, w, ui_mask, fg_alpha)))
    fg_keys = _snap_holds(_track(grays, anchor_idx, _mask(h, w, ui_mask, fg_alpha, inside_fg=True))) if fg is not None else []
    if fg is not None and fg_alpha is not None:
        fg_keys = _anchor_clipped_fg_keys(fg_alpha, fg_keys, h, w)
    for i, key in enumerate(bg_keys):
        key["frame"], key["t"] = i, i / float(fps or 24.0)
    for i, key in enumerate(fg_keys):
        key["frame"], key["t"] = i, i / float(fps or 24.0)

    rendered = [render_rigid_frame(bg, fg, bg_keys[i], fg_keys[i] if fg_keys else None) for i in range(len(frames))]
    return {"route": "rigid", "bgKeyframes": bg_keys, "fgKeyframes": fg_keys, "renderedFrames": rendered}
