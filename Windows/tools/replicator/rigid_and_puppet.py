"""Rigid (affine) and puppet (mesh warp) beat fitting for the replicator.

Both routes take the beat's RGB frames plus a background plate (and optionally a
foreground RGBA), fit the per-frame motion, and render frames back out. Nothing
here assumes a specific asset, shot, resolution or DPI.
"""
from __future__ import annotations

import base64
import importlib.util
import os
import sys

import cv2
import numpy as np

HOLD_PX, HOLD_DEG, HOLD_SCALE = 0.35, 0.15, 0.003
FOLD_FLOOR = 0.22
IDENT = {"dx": 0.0, "dy": 0.0, "scale": 1.0, "rotationDeg": 0.0}


def _fit(img, h, w, alpha=False):
    """Coerce an asset to (h, w) with the requested channel count."""
    a = np.asarray(img)
    if a.ndim == 2:
        a = np.repeat(a[..., None], 3, axis=2)
    if a.shape[2] == 3 and alpha:
        a = np.dstack([a, np.full(a.shape[:2], 255, np.uint8)])
    elif a.shape[2] == 4 and not alpha:
        a = a[..., :3]
    if a.shape[:2] != (h, w):
        a = cv2.resize(a, (w, h), interpolation=cv2.INTER_AREA)
    return np.ascontiguousarray(a, dtype=np.uint8)


def _fit_mask(mask, h, w):
    if mask is None:
        return None
    m = np.asarray(mask)
    m = m[..., 0] if m.ndim == 3 else m
    if m.shape[:2] != (h, w):
        m = cv2.resize(m, (w, h), interpolation=cv2.INTER_NEAREST)
    return ((m > 127).astype(np.uint8)) * 255


def _composite(fg, bg):
    a = fg[..., 3:4].astype(np.float64) / 255.0
    return np.clip(np.rint(fg[..., :3] * a + bg * (1.0 - a)), 0, 255).astype(np.uint8)


def _warp_center(img, kf, border_mode, border_value):
    """Rotate/scale about the image center, then translate."""
    h, w = img.shape[:2]
    kf = kf or IDENT
    mat = cv2.getRotationMatrix2D((w / 2.0, h / 2.0), float(kf.get("rotationDeg", 0.0)),
                                  max(1e-3, float(kf.get("scale", 1.0))))
    mat[0, 2] += float(kf.get("dx", 0.0))
    mat[1, 2] += float(kf.get("dy", 0.0))
    return cv2.warpAffine(img, mat, (w, h), flags=cv2.INTER_LINEAR, borderMode=border_mode,
                          borderValue=0 if border_value is None else border_value)


def render_rigid_frame(bg_rgb, fg_rgba, bg_kf, fg_kf=None):
    """Warp the plate (and optional foreground) by their keyframes and flatten."""
    raw = np.asarray(bg_rgb)
    h, w = raw.shape[:2]
    bg = _warp_center(_fit(raw, h, w), bg_kf, cv2.BORDER_REPLICATE, None)
    if fg_rgba is None:
        return bg
    fg = _warp_center(_fit(fg_rgba, h, w, alpha=True), fg_kf or bg_kf, cv2.BORDER_CONSTANT,
                      (0, 0, 0, 0))
    return _composite(fg, bg)


def _valid_mask(shape, ui_mask, fg, want_fg):
    """Features may not sit under UI chrome, nor on the wrong side of the cutout."""
    m = np.full(shape, 255, np.uint8)
    if ui_mask is not None:
        m[ui_mask > 0] = 0
    if fg is not None:
        inside = ((fg[..., 3] > 127).astype(np.uint8)) * 255
        m = cv2.bitwise_and(m, inside if want_fg else cv2.bitwise_not(inside))
    return m


def _bbox(mask):
    nz = cv2.findNonZero(mask)
    return None if nz is None else cv2.boundingRect(nz)


def _affine_kf(mat, center):
    """Decompose an affine into (dx, dy, scale, rotationDeg) about the center."""
    a, b = float(mat[0, 0]), float(mat[0, 1])
    cx, cy = center
    return {"dx": float(mat[0, 2]) + a * cx + b * cy - cx,
            "dy": float(mat[1, 2]) + float(mat[1, 0]) * cx + float(mat[1, 1]) * cy - cy,
            "scale": max(1e-6, (a * a + b * b) ** 0.5),
            "rotationDeg": float(np.degrees(np.arctan2(b, a)))}


def _track_affine(ref_gray, target_gray, mask):
    pts = cv2.goodFeaturesToTrack(ref_gray, 500, 0.01, 8, mask=mask)
    if pts is None or len(pts) < 8:
        return None
    nxt, status, _ = cv2.calcOpticalFlowPyrLK(ref_gray, target_gray, pts, None,
                                              winSize=(21, 21), maxLevel=3)
    keep = (status.reshape(-1) == 1) if status is not None else np.zeros(len(pts), bool)
    if nxt is None or int(keep.sum()) < 8:
        return None
    mat, _ = cv2.estimateAffinePartial2D(pts.reshape(-1, 2)[keep], nxt.reshape(-1, 2)[keep],
                                         method=cv2.RANSAC, ransacReprojThreshold=3.0)
    return mat


def _template_shift(ref_gray, target_gray, box):
    if box is None or box[2] < 8 or box[3] < 8:
        return None
    x, y, bw, bh = box
    res = cv2.matchTemplate(target_gray, ref_gray[y:y + bh, x:x + bw], cv2.TM_CCOEFF_NORMED)
    _, score, _, loc = cv2.minMaxLoc(res)
    if score < 0.25:
        return None
    return {"dx": float(loc[0] - x), "dy": float(loc[1] - y), "scale": 1.0, "rotationDeg": 0.0}


def _fit_keys(grays, anchor_idx, mask, center, box=None):
    """Track every frame against the anchor, holding still when a beat barely moves."""
    keys = [None] * len(grays)
    keys[anchor_idx] = dict(IDENT)
    for step in (1, -1):
        prev, i = dict(IDENT), anchor_idx + step
        while 0 <= i < len(grays):
            kf = _track_affine(grays[anchor_idx], grays[i], mask)
            kf = _affine_kf(kf, center) if kf is not None else None
            if kf is None and box is not None:
                kf = _template_shift(grays[anchor_idx], grays[i], box)
            kf = kf or dict(prev)
            if (abs(kf["dx"] - prev["dx"]) < HOLD_PX and abs(kf["dy"] - prev["dy"]) < HOLD_PX
                    and abs(kf["rotationDeg"] - prev["rotationDeg"]) < HOLD_DEG
                    and abs(kf["scale"] - prev["scale"]) < HOLD_SCALE):
                kf = dict(prev)
            prev = keys[i] = kf
            i += step
    return keys


def fit_rigid_beat(beat_frames_rgb, bg_rgb, fg_rgba=None, ui_mask=None, fps=24.0):
    frames = [np.asarray(f) for f in beat_frames_rgb]
    if not frames:
        raise ValueError("beat_frames_rgb must not be empty")
    h, w = frames[0].shape[:2]
    bg = _fit(bg_rgb, h, w)
    fg = _fit(fg_rgba, h, w, alpha=True) if fg_rgba is not None else None
    ui = _fit_mask(ui_mask, h, w)
    grays = [cv2.cvtColor(f, cv2.COLOR_RGB2GRAY) for f in (_fit(x, h, w) for x in frames)]
    anchor_idx, center = len(frames) // 2, (w / 2.0, h / 2.0)
    bg_keys = _fit_keys(grays, anchor_idx, _valid_mask((h, w), ui, fg, False), center)
    fg_keys = None
    if fg is not None:
        fg_mask = _valid_mask((h, w), ui, fg, True)
        fg_keys = _fit_keys(grays, anchor_idx, fg_mask, center, _bbox(fg_mask))
    rendered = [render_rigid_frame(bg, fg, bg_keys[i], fg_keys[i] if fg_keys else None)
                for i in range(len(frames))]
    return {"route": "rigid", "bgKeyframes": bg_keys, "fgKeyframes": fg_keys,
            "renderedFrames": rendered}


def auto_place_control_pins(alpha, num_pins=8):
    """Farthest-point sampling over the interior of the alpha silhouette."""
    a = np.asarray(alpha)
    a = a[..., 0] if a.ndim == 3 else a
    target = min(max(3, int(num_pins)), 16)
    solid = (a > 200).astype(np.uint8)
    if int(solid.sum()) == 0:
        return []
    dist = cv2.distanceTransform(solid, cv2.DIST_L2, 5)
    safe = np.argwhere(dist >= 2.0)
    if safe.shape[0] < max(target, 8):
        for floor in (1.0, 0.5 + 1e-6):
            safe = np.argwhere(dist > floor)
            if safe.shape[0] >= target:
                break
    if safe.shape[0] == 0:
        return []
    pts = safe[:, ::-1].astype(np.float64)
    first = int(np.argmax(dist[safe[:, 0], safe[:, 1]]))
    chosen = [pts[first]]
    dmin = np.linalg.norm(pts - pts[first], axis=1)
    while len(chosen) < target:
        nxt = int(np.argmax(dmin))
        if dmin[nxt] < 4.0:
            break
        chosen.append(pts[nxt])
        dmin = np.minimum(dmin, np.linalg.norm(pts - pts[nxt], axis=1))
    return [{"x": float(p[0]), "y": float(p[1])} for p in chosen]


def min_signed_area_ratio(rest_verts, deformed_verts, faces):
    """Worst per-triangle area ratio; <= 0 means a triangle turned inside out."""
    rest, defo = np.asarray(rest_verts, np.float64), np.asarray(deformed_verts, np.float64)
    tri = np.asarray(faces, np.int64).reshape(-1, 3)
    if tri.size == 0:
        return 1.0
    v0, v1, v2 = rest[tri[:, 0]], rest[tri[:, 1]], rest[tri[:, 2]]
    rest_area = 0.5 * ((v1[:, 0] - v0[:, 0]) * (v2[:, 1] - v0[:, 1])
                       - (v1[:, 1] - v0[:, 1]) * (v2[:, 0] - v0[:, 0]))
    ok = np.abs(rest_area) > 1e-6
    if not bool(ok.any()):
        return 1.0
    u0, u1, u2 = defo[tri[:, 0]], defo[tri[:, 1]], defo[tri[:, 2]]
    defo_area = 0.5 * ((u1[:, 0] - u0[:, 0]) * (u2[:, 1] - u0[:, 1])
                       - (u1[:, 1] - u0[:, 1]) * (u2[:, 0] - u0[:, 0]))
    ratio = defo_area[ok] / rest_area[ok]
    return float(np.min(ratio)) if ratio.size else 1.0


def _tri_area(t):
    return 0.5 * ((t[1][0] - t[0][0]) * (t[2][1] - t[0][1])
                  - (t[1][1] - t[0][1]) * (t[2][0] - t[0][0]))


def render_puppet_frame(fg_rgba, bg_rgb, rest_verts, faces, weights, pin_positions, rest_pins):
    """Warp every mesh triangle by its pin-driven affine and flatten over the plate."""
    raw = np.asarray(bg_rgb)
    h, w = raw.shape[:2]
    bg, fg = _fit(raw, h, w), _fit(fg_rgba, h, w, alpha=True)
    rv = np.asarray(rest_verts, np.float64).reshape(-1, 2)
    wts = np.asarray(weights, np.float64)
    wts = wts.reshape(rv.shape[0], -1) if wts.ndim == 1 else wts
    rp = np.asarray(rest_pins, np.float64).reshape(-1, 2)
    dp = np.asarray(pin_positions, np.float64).reshape(-1, 2)
    k = min(rp.shape[0], dp.shape[0], wts.shape[1])
    deformed = rv + wts[:, :k] @ (dp[:k] - rp[:k])
    canvas = np.zeros((h, w, 4), np.uint8)
    for tri in np.asarray(faces, np.int64).reshape(-1, 3):
        src, dst = rv[tri], deformed[tri]
        if abs(_tri_area(src)) < 1e-6 or abs(_tri_area(dst)) < 1e-6:
            continue
        s0 = np.clip(np.floor(src.min(0)).astype(int), 0, (w - 1, h - 1))
        s1 = np.clip(np.ceil(src.max(0)).astype(int), 0, (w - 1, h - 1))
        d0 = np.clip(np.floor(dst.min(0)).astype(int), 0, (w - 1, h - 1))
        d1 = np.clip(np.ceil(dst.max(0)).astype(int), 0, (w - 1, h - 1))
        if min(s1[0] - s0[0], s1[1] - s0[1], d1[0] - d0[0], d1[1] - d0[1]) < 1:
            continue
        patch = fg[s0[1]:s1[1] + 1, s0[0]:s1[0] + 1]
        mat = cv2.getAffineTransform(src - s0, dst - d0)
        size = (int(d1[0] - d0[0] + 1), int(d1[1] - d0[1] + 1))
        warped = cv2.warpAffine(patch, mat, size, flags=cv2.INTER_LINEAR,
                                borderMode=cv2.BORDER_CONSTANT, borderValue=(0, 0, 0, 0))
        src_mask = np.zeros(patch.shape[:2], np.uint8)
        cv2.fillConvexPoly(src_mask, np.round(src - s0).astype(np.int32), 255)
        dst_mask = cv2.warpAffine(src_mask, mat, size, flags=cv2.INTER_NEAREST)
        region = canvas[d0[1]:d1[1] + 1, d0[0]:d1[0] + 1]
        take = (dst_mask > 0) & (warped[..., 3] >= region[..., 3])
        region[take] = warped[take]
    return _composite(canvas, bg)


def _track_pins(grays, anchor, pins, ui_mask):
    """Recurse pin positions out of the anchor with adjacent-frame dense flow."""
    tracks = [None] * len(grays)
    tracks[anchor] = np.asarray(pins, np.float64).reshape(-1, 2).copy()
    h, w = grays[0].shape[:2]
    for step in (1, -1):
        pos, i = tracks[anchor].copy(), anchor + step
        while 0 <= i < len(grays):
            flow = cv2.calcOpticalFlowFarneback(grays[i - step], grays[i], None,
                                                0.5, 4, 21, 3, 7, 1.5, 0)
            if ui_mask is not None:
                flow[ui_mask > 0] = 0.0
            x = np.clip(pos[:, 0], 0, w - 1.001)
            y = np.clip(pos[:, 1], 0, h - 1.001)
            x0, y0 = np.floor(x).astype(int), np.floor(y).astype(int)
            x1, y1 = np.minimum(x0 + 1, w - 1), np.minimum(y0 + 1, h - 1)
            fx, fy = (x - x0)[:, None], (y - y0)[:, None]
            top = flow[y0, x0] * (1.0 - fx) + flow[y0, x1] * fx
            bot = flow[y1, x0] * (1.0 - fx) + flow[y1, x1] * fx
            pos = np.clip(pos + top * (1.0 - fy) + bot * fy, 0, (w - 1, h - 1))
            tracks[i] = pos.copy()
            i += step
    return tracks


def _limit_pins(rest_pins, target, verts, faces, weights):
    """Bisect the pin delta until no triangle folds past the area floor."""
    delta = target - rest_pins
    if min_signed_area_ratio(verts, verts + weights @ delta, faces) >= FOLD_FLOOR:
        return target
    lo, hi = 0.0, 1.0
    for _ in range(14):
        mid = 0.5 * (lo + hi)
        if min_signed_area_ratio(verts, verts + weights @ (delta * mid), faces) >= FOLD_FLOOR:
            lo = mid
        else:
            hi = mid
    return rest_pins + delta * lo


_BIND_MESH = None


def _load_bind_mesh():
    """Import Windows/tools/puppet-pins.py without requiring it on sys.path."""
    global _BIND_MESH
    if _BIND_MESH is not None:
        return _BIND_MESH
    here = os.path.dirname(os.path.abspath(__file__))
    root = os.path.abspath(os.path.join(here, os.pardir, os.pardir, os.pardir))
    studio = os.path.join(root, "Windows", "prototypes", "puppet", "studio")
    if os.path.isdir(studio) and studio not in sys.path:
        sys.path.insert(0, studio)
    path = os.path.join(root, "Windows", "tools", "puppet-pins.py")
    spec = importlib.util.spec_from_file_location("puppet_pins", path)
    module = importlib.util.module_from_spec(spec)
    sys.modules.setdefault("puppet_pins", module)
    spec.loader.exec_module(module)
    _BIND_MESH = module.bind_mesh
    return _BIND_MESH


def _b64_f32(arr):
    return base64.b64encode(np.asarray(arr, "<f4").reshape(-1).tobytes()).decode("ascii")


def fit_puppet_mesh_beat(beat_frames_rgb, bg_rgb, fg_rgba, ui_mask=None, fps=24.0,
                         num_pins=8, target_vertices=2400):
    frames = [np.asarray(f) for f in beat_frames_rgb]
    if not frames:
        raise ValueError("beat_frames_rgb must not be empty")
    h, w = frames[0].shape[:2]
    bg = _fit(bg_rgb, h, w)
    fg = _fit(fg_rgba, h, w, alpha=True)
    ui = _fit_mask(ui_mask, h, w)
    grays = [cv2.cvtColor(f, cv2.COLOR_RGB2GRAY) for f in (_fit(x, h, w) for x in frames)]
    pins = auto_place_control_pins(fg[..., 3], num_pins)
    if not pins:
        raise ValueError("foreground alpha has no interior pixels for control pins")
    verts, faces, weights, handles = _load_bind_mesh()(fg[..., 3], pins,
                                                       target_vertices=target_vertices)
    verts = np.asarray(verts, np.float64).reshape(-1, 2)
    faces = np.asarray(faces, np.int64).reshape(-1, 3)
    weights = np.asarray(weights, np.float64)
    weights = weights.reshape(verts.shape[0], -1) if weights.ndim == 1 else weights
    if handles:
        rest_pins = np.array([[float(ph["x"]), float(ph["y"])] for ph in handles], np.float64)
    else:
        rest_pins = np.array([[float(ph["x"]), float(ph["y"])] for ph in pins], np.float64)
    k = min(rest_pins.shape[0], weights.shape[1])
    rest_pins, weights = rest_pins[:k], weights[:, :k]
    anchor = len(frames) // 2
    tracks = _track_pins(grays, anchor, rest_pins, ui)
    safe = [_limit_pins(rest_pins, tracks[i], verts, faces, weights) for i in range(len(frames))]
    rendered = [render_puppet_frame(fg, bg, verts, faces, weights, safe[i], rest_pins)
                for i in range(len(frames))]
    pin_tracks = [{"index": i, "rest": [float(rest_pins[i][0]), float(rest_pins[i][1])],
                   "positions": [[float(p[i][0]), float(p[i][1])] for p in safe]}
                  for i in range(rest_pins.shape[0])]
    payload = {
        "width": int(w),
        "height": int(h),
        "cycleSeconds": round(len(frames) / float(fps), 4),
        "vertices": verts.reshape(-1).round(3).tolist(),
        "triangles": faces.reshape(-1).astype(int).tolist(),
        "pinnedVertices": [],
        "poseCount": 2,
        "poses": _b64_f32(np.concatenate([verts.reshape(-1), verts.reshape(-1)])),
        "pinAnimation": {
            "framesPerSecond": float(fps),
            "durationFrames": len(frames),
            "loop": False,
            "pins": pin_tracks,
            "weights": _b64_f32(weights),
        },
    }
    return {"route": "deformable", "meshPayload": payload, "pinTracks": pin_tracks,
            "restPins": rest_pins, "restVerts": verts, "faces": faces, "weights": weights,
            "renderedFrames": rendered}
