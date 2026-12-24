"""Rigid, puppet-mesh and webScene fit/render engines for beat-matched reconstruction."""
from __future__ import annotations

import base64, importlib.util, json, math, os, sys
from pathlib import Path

import cv2
import numpy as np

ROOT = Path(__file__).resolve().parents[3]
PUPPET_SCRIPT = ROOT / "Windows" / "tools" / "puppet-pins.py"
PUPPET_STUDIO = ROOT / "Windows" / "prototypes" / "puppet" / "studio"
STATIC_PX, STATIC_DEG = 0.35, 0.15
MIN_AREA_RATIO, MAX_HTML_BYTES = 0.22, 262144
BROWSERS = (r"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
            r"C:\Program Files\Microsoft\Edge\Application\msedge.exe",
            r"C:\Program Files\Google\Chrome\Application\chrome.exe",
            r"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe")
def _as_rgb(frame):
    arr = np.asarray(frame)
    if arr.ndim == 2: arr = cv2.cvtColor(arr, cv2.COLOR_GRAY2RGB)
    elif arr.shape[2] == 4: arr = arr[:, :, :3]
    return np.ascontiguousarray(arr, np.uint8)
def _gray(frame): return cv2.cvtColor(_as_rgb(frame), cv2.COLOR_RGB2GRAY)
def _keep_mask(shape, ui_mask):
    keep = np.full(shape[:2], 255, np.uint8)
    if ui_mask is not None:
        ui = np.asarray(ui_mask)
        if ui.shape[:2] != shape[:2]: ui = cv2.resize(ui, (shape[1], shape[0]), interpolation=cv2.INTER_NEAREST)
        keep[ui > 0] = 0
    return keep
def _alpha_channel(fg_rgba, size):
    arr = np.asarray(fg_rgba, np.uint8)
    if arr.shape[:2] != tuple(size): arr = cv2.resize(arr, (size[1], size[0]), interpolation=cv2.INTER_LINEAR)
    return arr[:, :, 3] if arr.ndim == 3 and arr.shape[2] == 4 else np.full(tuple(size), 255, np.uint8)
def _affine(kf):
    scale = float(kf.get("scale", 1.0)); ang = math.radians(float(kf.get("rotationDeg", kf.get("rot", 0.0))))
    a, b = scale * math.cos(ang), scale * math.sin(ang)
    return np.array([[a, -b, float(kf.get("dx", 0.0))], [b, a, float(kf.get("dy", 0.0))]], np.float64)
def _similarity(mat):
    a, b = float(mat[0, 0]), float(mat[0, 1])
    return float(mat[0, 2]), float(mat[1, 2]), math.hypot(a, b), math.degrees(math.atan2(b, a))
def _track_chain(grays, keep, anchor, max_points=300):
    count = len(grays); mats = [np.eye(3)[:2].copy() for _ in range(count)]
    lk = dict(winSize=(21, 21), maxLevel=3, criteria=(cv2.TERM_CRITERIA_EPS | cv2.TERM_CRITERIA_COUNT, 30, 0.01))
    for step in (1, -1):
        cur, cum = anchor, np.eye(3)[:2]
        pts = cv2.goodFeaturesToTrack(grays[anchor], maxCorners=max_points, qualityLevel=0.01, minDistance=6, mask=keep)
        while pts is not None and 0 <= cur + step < count:
            nxt = cur + step
            fwd, st1, _ = cv2.calcOpticalFlowPyrLK(grays[cur], grays[nxt], pts, None, **lk)
            if fwd is None: break
            back, st2, _ = cv2.calcOpticalFlowPyrLK(grays[nxt], grays[cur], fwd, None, **lk)
            if back is None: break
            good = (st1.reshape(-1) == 1) & (st2.reshape(-1) == 1) & (np.linalg.norm((back - pts).reshape(-1, 2), axis=1) < 1.0)
            if int(good.sum()) < 8: break
            move, _ = cv2.estimateAffinePartial2D(pts.reshape(-1, 2)[good], fwd.reshape(-1, 2)[good], method=cv2.RANSAC, ransacReprojThreshold=2.0)
            if move is None: break
            cum = (np.vstack([move, [0.0, 0.0, 1.0]]) @ np.vstack([cum, [0.0, 0.0, 1.0]]))[:2]
            mats[nxt] = cum.copy(); pts, cur = fwd[good].reshape(-1, 1, 2), nxt
    return mats
def _snap_holds(kfs, rot_key="rotationDeg"):
    out = []
    for kf in kfs:
        cur = dict(kf)
        if out:
            prev = out[-1]
            if (abs(cur["dx"] - prev["dx"]) <= STATIC_PX and abs(cur["dy"] - prev["dy"]) <= STATIC_PX
                    and abs(cur[rot_key] - prev[rot_key]) <= STATIC_DEG and abs(cur["scale"] - prev["scale"]) <= 0.002):
                cur.update(dx=prev["dx"], dy=prev["dy"], scale=prev["scale"], holdFrame=True); cur[rot_key] = prev[rot_key]
        out.append(cur)
    return out
def _keyframe(index, mat):
    dx, dy, scale, rot = _similarity(mat)
    return {"frame": int(index), "dx": dx, "dy": dy, "scale": scale, "rotationDeg": rot, "holdFrame": False}
def render_rigid_frame(bg_rgb, fg_rgba, bg_kf, fg_kf=None):
    bg = _as_rgb(bg_rgb); height, width = bg.shape[:2]
    out = cv2.warpAffine(bg, _affine(bg_kf), (width, height), flags=cv2.INTER_LINEAR, borderMode=cv2.BORDER_REPLICATE).astype(np.float32)
    if fg_rgba is not None:
        fg = np.asarray(fg_rgba, np.uint8)
        if fg.shape[:2] != (height, width): fg = cv2.resize(fg, (width, height), interpolation=cv2.INTER_LINEAR)
        if fg.shape[2] == 3: fg = np.dstack([fg, np.full((height, width), 255, np.uint8)])
        layer = cv2.warpAffine(fg, _affine(fg_kf or bg_kf), (width, height), flags=cv2.INTER_LINEAR, borderMode=cv2.BORDER_REPLICATE).astype(np.float32)
        cover = layer[:, :, 3:4] / 255.0; out = layer[:, :, :3] * cover + out * (1.0 - cover)
    return np.clip(out, 0, 255).astype(np.uint8)
def fit_rigid_beat(beat_frames_rgb, bg_rgb, fg_rgba=None, ui_mask=None, fps=24.0):
    frames = [_as_rgb(frame) for frame in beat_frames_rgb]
    if not frames: return {"route": "rigid", "bgKeyframes": [], "fgKeyframes": [], "renderedFrames": []}
    height, width = frames[0].shape[:2]; keep = _keep_mask(frames[0].shape, ui_mask)
    grays = [_gray(frame) for frame in frames]; anchor = (len(frames) - 1) // 2
    bg_kfs = _snap_holds([_keyframe(i, mat) for i, mat in enumerate(_track_chain(grays, keep, anchor))])
    fg_kfs = []
    if fg_rgba is not None:
        alpha = _alpha_channel(fg_rgba, (height, width))
        fg_keep = cv2.bitwise_and(cv2.erode((alpha > 8).astype(np.uint8) * 255, np.ones((9, 9), np.uint8)), keep)
        fg_kfs = [_keyframe(i, mat) for i, mat in enumerate(_track_chain(grays, fg_keep, anchor))] if cv2.countNonZero(fg_keep) > 64 else [dict(kf) for kf in bg_kfs]
        fg_kfs = _snap_holds(fg_kfs)
    rendered = [render_rigid_frame(bg_rgb, fg_rgba, bg_kfs[i], fg_kfs[i] if fg_kfs else None) for i in range(len(bg_kfs))]
    return {"route": "rigid", "bgKeyframes": bg_kfs, "fgKeyframes": fg_kfs, "renderedFrames": rendered, "fps": float(fps), "anchorFrame": int(anchor)}
def _bind_mesh_module():
    if not PUPPET_SCRIPT.exists(): return None
    if str(PUPPET_STUDIO) not in sys.path: sys.path.insert(0, str(PUPPET_STUDIO))
    name = "compositor_puppet_pins"
    if name in sys.modules: return getattr(sys.modules[name], "bind_mesh", None)
    spec = importlib.util.spec_from_file_location(name, str(PUPPET_SCRIPT))
    if spec is None or spec.loader is None: return None
    module = importlib.util.module_from_spec(spec); sys.modules[name] = module
    try: spec.loader.exec_module(module)
    except Exception:
        sys.modules.pop(name, None); return None
    return getattr(module, "bind_mesh", None)
def _pins_to_array(pins):
    rows = [[pin.get("x", 0.0), pin.get("y", 0.0)] if isinstance(pin, dict) else list(np.asarray(pin, np.float64).reshape(-1)[:2]) for pin in (pins or [])]
    return np.asarray(rows, np.float64).reshape(-1, 2)
def _normalize_bind(result, pins):
    if isinstance(result, dict):
        verts = result.get("verts", result.get("vertices")); faces = result.get("faces", result.get("triangles"))
        weights = result.get("weights"); handles = result.get("handles", result.get("pins"))
    else:
        parts = list(result); verts, faces, weights = parts[0], parts[1], parts[2]; handles = parts[3] if len(parts) > 3 else None
    verts = np.asarray(verts, np.float64).reshape(-1, 2); faces = np.asarray(faces, np.int64).reshape(-1, 3); weights = np.asarray(weights, np.float64)
    if weights.ndim != 2 or weights.shape[0] != len(verts) or weights.shape[1] != len(pins):
        weights = np.full((len(verts), len(pins)), 1.0 / max(len(pins), 1))
    rest = _pins_to_array(handles) if handles is not None else None
    if rest is None or rest.shape != (len(pins), 2): rest = _pins_to_array(pins)
    return verts, faces, weights, rest
def _fallback_bind_mesh(alpha, pins, target_vertices=2400):
    mask = (np.asarray(alpha) > 200).astype(np.uint8); height, width = mask.shape[:2]; rest = _pins_to_array(pins)
    verts = faces = None
    try:
        import igl
        cnts = [c.reshape(-1, 2) for c in cv2.findContours(mask, cv2.RETR_EXTERNAL, cv2.CHAIN_APPROX_NONE)[0] if len(c) >= 3]
        if cnts:
            loop = cv2.approxPolyDP(max(cnts, key=len).astype(np.float32).reshape(-1, 1, 2), 1.5, True).reshape(-1, 2).astype(np.float64)
            stride = max(2, int(round(math.sqrt(max(cv2.contourArea(loop.astype(np.float32)), 1.0) / float(max(target_vertices, 1))))))
            yy, xx = np.mgrid[0:height:stride, 0:width:stride]
            inner = np.stack([xx.ravel(), yy.ravel()], axis=1)
            inner = inner[mask[inner[:, 1].astype(int), inner[:, 0].astype(int)] > 0]
            cloud = np.vstack([loop, inner]).astype(np.float64)
            edges = np.column_stack([np.arange(len(loop)), np.roll(np.arange(len(loop)), -1)]).astype(np.int64)
            tri_v, tri_f = igl.triangle.triangulate(cloud, edges, "")
            verts, faces = np.asarray(tri_v, np.float64)[:, :2], np.asarray(tri_f, np.int64)
    except Exception:
        verts = faces = None
    if verts is None or faces is None or len(faces) == 0:
        stride = max(4, int(round(math.sqrt(max(height * width, 1) / 600.0))))
        gx, gy = np.meshgrid(np.arange(0, width, stride), np.arange(0, height, stride))
        verts = np.stack([gx.ravel(), gy.ravel()], axis=1).astype(np.float64); cols = gx.shape[1]; tris = []
        for row in range(gx.shape[0] - 1):
            for col in range(cols - 1):
                a, b, c, d = row * cols + col, row * cols + col + 1, (row + 1) * cols + col + 1, (row + 1) * cols + col
                if mask[int(verts[a, 1]), int(verts[a, 0])] or mask[int(verts[c, 1]), int(verts[c, 0])]: tris += [[a, b, c], [a, c, d]]
        faces = np.asarray(tris, np.int64).reshape(-1, 3)
    distance = np.linalg.norm(verts[:, None, :] - rest[None, :, :], axis=2)
    weights = 1.0 / np.maximum(distance, 1e-3) ** 2
    try:
        import igl
        bone = np.asarray(igl.bbw(verts, faces, rest, np.arange(len(rest)), np.eye(len(rest)), 0)[1], np.float64)
        if bone.shape == (len(verts), len(rest)): weights = bone
    except Exception:
        pass
    weights = np.maximum(weights, 0.0); total = weights.sum(axis=1, keepdims=True); total[total <= 0] = 1.0
    return verts, faces, weights / total, rest
def _bind(alpha, pins, target_vertices):
    binder = _bind_mesh_module()
    if binder is not None:
        try: return _normalize_bind(binder(alpha, pins, target_vertices=target_vertices), pins)
        except Exception: pass
    return _fallback_bind_mesh(alpha, pins, target_vertices)
def auto_place_control_pins(alpha, num_pins=8):
    mask = (np.asarray(alpha) > 200).astype(np.uint8); count = int(min(max(3, num_pins), 16))
    dist = cv2.distanceTransform(mask, cv2.DIST_L2, 5); ys, xs = np.nonzero(dist >= 2.0)
    if len(xs) == 0: ys, xs = np.nonzero(mask)
    if len(xs) == 0:
        height, width = mask.shape[:2]
        return [{"x": width * 0.5, "y": height * 0.5} for _ in range(count)]
    points = np.stack([xs, ys], axis=1).astype(np.float64); depth = dist[ys, xs].astype(np.float64)
    chosen = [points[depth >= 0.98 * depth.max()].mean(axis=0)]
    spread = np.linalg.norm(points - chosen[0], axis=1)
    for _ in range(count - 1):
        eligible = spread >= 4.0
        if not np.any(eligible): eligible = np.ones(len(points), bool)
        index = int(np.argmax(np.where(eligible, spread, -1.0)))
        chosen.append(points[index]); spread = np.minimum(spread, np.linalg.norm(points - points[index], axis=1))
    return [{"x": float(p[0]), "y": float(p[1])} for p in chosen]
def min_signed_area_ratio(rest_verts, deformed_verts, faces):
    rest = np.asarray(rest_verts, np.float64); moved = np.asarray(deformed_verts, np.float64); tri = np.asarray(faces, np.int64)
    if tri.size == 0: return 1.0
    a, b, c = tri[:, 0], tri[:, 1], tri[:, 2]
    rest_area = (rest[b, 0] - rest[a, 0]) * (rest[c, 1] - rest[a, 1]) - (rest[b, 1] - rest[a, 1]) * (rest[c, 0] - rest[a, 0])
    live_area = (moved[b, 0] - moved[a, 0]) * (moved[c, 1] - moved[a, 1]) - (moved[b, 1] - moved[a, 1]) * (moved[c, 0] - moved[a, 0])
    valid = np.abs(rest_area) > 2e-6
    return float(np.min(live_area[valid] / rest_area[valid])) if np.any(valid) else 1.0
def render_puppet_frame(fg_rgba, bg_rgb, rest_verts, faces, weights, pin_positions, rest_pins):
    bg = _as_rgb(bg_rgb); height, width = bg.shape[:2]; fg = np.asarray(fg_rgba, np.uint8)
    if fg.shape[:2] != (height, width): fg = cv2.resize(fg, (width, height), interpolation=cv2.INTER_LINEAR)
    if fg.shape[2] == 3: fg = np.dstack([fg, np.full((height, width), 255, np.uint8)])
    rest = np.asarray(rest_verts, np.float64).reshape(-1, 2)
    moved = rest + np.asarray(weights, np.float64) @ (np.asarray(pin_positions, np.float64) - np.asarray(rest_pins, np.float64))
    canvas = np.zeros((height, width, 4), np.float32)
    for tri in np.asarray(faces, np.int64).reshape(-1, 3):
        src, dst = rest[tri].astype(np.float32), moved[tri].astype(np.float32)
        if abs((src[1, 0] - src[0, 0]) * (src[2, 1] - src[0, 1]) - (src[1, 1] - src[0, 1]) * (src[2, 0] - src[0, 0])) < 1.0: continue
        sx0 = max(int(np.floor(src[:, 0].min())) - 2, 0); sy0 = max(int(np.floor(src[:, 1].min())) - 2, 0)
        sx1 = min(int(np.ceil(src[:, 0].max())) + 3, width); sy1 = min(int(np.ceil(src[:, 1].max())) + 3, height)
        dx0 = max(int(np.floor(dst[:, 0].min())) - 1, 0); dy0 = max(int(np.floor(dst[:, 1].min())) - 1, 0)
        dx1 = min(int(np.ceil(dst[:, 0].max())) + 2, width); dy1 = min(int(np.ceil(dst[:, 1].max())) + 2, height)
        if min(sx1 - sx0, sy1 - sy0, dx1 - dx0, dy1 - dy0) < 1: continue
        patch = fg[sy0:sy1, sx0:sx1]
        if not patch[:, :, 3].any(): continue
        matrix = cv2.getAffineTransform(src, dst); local = matrix.copy()
        local[0, 2] += matrix[0, 0] * sx0 + matrix[0, 1] * sy0 - dx0; local[1, 2] += matrix[1, 0] * sx0 + matrix[1, 1] * sy0 - dy0
        warped = cv2.warpAffine(patch, local, (dx1 - dx0, dy1 - dy0), flags=cv2.INTER_LINEAR, borderMode=cv2.BORDER_CONSTANT, borderValue=(0, 0, 0, 0))
        region = canvas[dy0:dy1, dx0:dx1]; cover = warped[:, :, 3:4] / 255.0
        region[:, :, :3] = warped[:, :, :3] * cover + region[:, :, :3] * (1.0 - cover)
        region[:, :, 3:4] = warped[:, :, 3:4] + region[:, :, 3:4] * (1.0 - cover)
    cover = canvas[:, :, 3:4] / 255.0
    return np.clip(canvas[:, :, :3] * cover + bg.astype(np.float32) * (1.0 - cover), 0, 255).astype(np.uint8)
def _farneback(prev, nxt):
    flow = cv2.calcOpticalFlowFarneback(prev, nxt, None, 0.5, 4, 21, 3, 5, 1.2, 0)
    return np.zeros(prev.shape + (2,), np.float32) if flow is None else cv2.GaussianBlur(flow, (0, 0), 0.8)
def _sample_flow(flow, points):
    height, width = flow.shape[:2]
    xs = np.clip(points[:, 0], 0, width - 1); ys = np.clip(points[:, 1], 0, height - 1)
    x0 = np.floor(xs).astype(int); y0 = np.floor(ys).astype(int)
    x1 = np.minimum(x0 + 1, width - 1); y1 = np.minimum(y0 + 1, height - 1)
    fx = (xs - x0)[:, None]; fy = (ys - y0)[:, None]
    return (flow[y0, x0] * (1 - fx) * (1 - fy) + flow[y0, x1] * fx * (1 - fy) + flow[y1, x0] * (1 - fx) * fy + flow[y1, x1] * fx * fy)
def _track_pins(grays, pins, anchor, keep):
    count = len(grays); tracks = [None] * count; tracks[anchor] = np.asarray(pins, np.float64).copy()
    blocked = keep < 128; limit = 0.25 * min(grays[0].shape)
    for step in (1, -1):
        cur = anchor; pos = np.asarray(pins, np.float64).copy()
        while 0 <= cur + step < count:
            nxt = cur + step
            fwd = _farneback(grays[cur], grays[nxt]); bwd = _farneback(grays[nxt], grays[cur])
            fwd[blocked] = 0.0; bwd[blocked] = 0.0
            shift = _sample_flow(fwd, pos); check = _sample_flow(bwd, pos + shift)
            trust = (np.linalg.norm(shift + check, axis=1) < 1.5) & (np.linalg.norm(shift, axis=1) < limit)
            pos = pos + np.where(trust[:, None], shift, 0.0)
            tracks[nxt] = pos.copy(); cur = nxt
    return tracks
def _prune_tracks(tracks, anchor, extent, window=5):
    base = np.asarray(tracks[anchor], np.float64)
    seq = np.stack([base if item is None else np.asarray(item, np.float64) for item in tracks]) - base
    cap = max(2.0, 0.1 * float(extent))
    for i in range(1, len(seq)):
        delta = seq[i] - seq[i - 1]; norm = np.linalg.norm(delta, axis=1, keepdims=True)
        seq[i] = seq[i - 1] + delta * np.minimum(1.0, cap / np.maximum(norm, 1e-6))
    half = max(1, int(window) // 2); smooth = seq.copy()
    for i in range(len(seq)): smooth[i] = seq[max(0, i - half):min(len(seq), i + half + 1)].mean(axis=0)
    smooth[anchor] = seq[anchor]
    return [smooth[i] + base for i in range(len(seq))]
def _guard(verts, faces, weights, rest_pins, target, previous, floor=MIN_AREA_RATIO):
    def ratio(pos): return min_signed_area_ratio(verts, verts + weights @ (pos - rest_pins), faces)
    if ratio(target) >= floor: return target.astype(np.float64)
    lo_pos = previous if ratio(previous) >= floor else rest_pins
    lo, hi, best = 0.0, 1.0, lo_pos
    for _ in range(14):
        mid = 0.5 * (lo + hi); trial = lo_pos + mid * (target - lo_pos)
        if ratio(trial) >= floor: lo, best = mid, trial
        else: hi = mid
    return best.astype(np.float64)
def fit_puppet_mesh_beat(beat_frames_rgb, bg_rgb, fg_rgba, ui_mask=None, fps=24.0, num_pins=8, target_vertices=2400):
    frames = [_as_rgb(frame) for frame in beat_frames_rgb]
    if not frames: return {"route": "puppet", "meshPayload": {}, "renderedFrames": [], "pinTracks": [], "restPins": [], "verts": [], "faces": [], "weights": []}
    height, width = frames[0].shape[:2]; alpha = _alpha_channel(fg_rgba, (height, width))
    verts, faces, weights, rest_pins = _bind(alpha, auto_place_control_pins(alpha, num_pins), target_vertices)
    grays = [_gray(frame) for frame in frames]; keep = _keep_mask(frames[0].shape, ui_mask); anchor = (len(frames) - 1) // 2
    tracks = _prune_tracks(_track_pins(grays, rest_pins, anchor, keep), anchor, min(height, width))
    guarded, previous = [], rest_pins.copy()
    for pos in tracks:
        previous = _guard(verts, faces, weights, rest_pins, np.asarray(pos, np.float64), previous); guarded.append(previous)
    tracks = guarded; flat = np.ascontiguousarray(np.asarray(verts, np.float64).reshape(-1), "<f4")
    payload = {"width": int(width), "height": int(height), "cycleSeconds": float(len(frames) / float(fps or 24.0)),
               "vertices": [float(v) for v in np.asarray(verts, np.float64).reshape(-1)],
               "triangles": [int(t) for t in np.asarray(faces, np.int64).reshape(-1)],
               "pinnedVertices": [], "poseCount": 2, "poses": base64.b64encode(np.concatenate([flat, flat]).tobytes()).decode("ascii"),
               "pinAnimation": {"framesPerSecond": float(fps or 24.0), "durationFrames": int(len(frames)), "loop": False,
                                "pins": [{"index": k, "rest": {"x": float(rest_pins[k][0]), "y": float(rest_pins[k][1])},
                                          "keyframes": [{"frame": i, "x": float(tracks[i][k][0]), "y": float(tracks[i][k][1])} for i in range(len(tracks))]}
                                         for k in range(len(rest_pins))],
                                "weights": base64.b64encode(np.ascontiguousarray(np.asarray(weights, np.float64), "<f4")).tobytes()).decode("ascii")}}
    return {"route": "puppet", "meshPayload": payload, "pinTracks": [np.asarray(t).tolist() for t in tracks],
            "restPins": rest_pins.tolist(), "verts": np.asarray(verts).tolist(), "faces": np.asarray(faces).tolist(),
            "weights": np.asarray(weights).tolist(),
            "renderedFrames": [render_puppet_frame(fg_rgba, bg_rgb, verts, faces, weights, tracks[i], rest_pins) for i in range(len(tracks))]}
def _rgb(value, default=(255, 255, 255)):
    arr = np.asarray(value, np.float64).reshape(-1)
    return list(default) if arr.size < 3 else [int(max(0, min(255, round(float(v))))) for v in arr[:3]]
def _hex(value, default="#ffffff"):
    if isinstance(value, str):
        text = value.strip()
        if text.startswith("#") and len(text) in (4, 7):
            return text if len(text) == 7 else "#" + "".join(ch * 2 for ch in text[1:])
        return default
    red, green, blue = _rgb(value)
    return "#%02x%02x%02x" % (red, green, blue)
def _resample(points, limit):
    pts = np.asarray(points, np.float64).reshape(-1, 2)
    if len(pts) > limit: pts = pts[np.unique(np.linspace(0, len(pts) - 1, limit).round().astype(int))]
    return [[round(float(p[0]), 1), round(float(p[1]), 1)] for p in pts[:limit]]
def _compact_kfs(kfs):
    out = [{"frame": float(kf.get("frame", 0)), "dx": round(float(kf.get("dx", 0.0)), 2), "dy": round(float(kf.get("dy", 0.0)), 2),
            "scale": round(float(kf.get("scale", 1.0)), 5), "rot": round(float(kf.get("rot", kf.get("rotationDeg", 0.0))), 4),
            "alpha": round(float(kf.get("alpha", 1.0)), 4)} for kf in sorted(list(kfs or []), key=lambda k: float(k.get("frame", 0)))]
    return out or [{"frame": 0.0, "dx": 0.0, "dy": 0.0, "scale": 1.0, "rot": 0.0, "alpha": 1.0}]
def _compact_wipe(wipe):
    if not wipe: return None
    out = {"type": "radial" if str(wipe.get("type", "")).lower() == "radial" else "linear", "angle": round(float(wipe.get("angle", 35.0)), 2),
           "softness": round(float(wipe.get("softness", 0.6)), 3), "alpha": round(float(wipe.get("alpha", 0.35)), 3),
           "color": _rgb(wipe.get("color", [255, 255, 255])), "keyframes": _compact_kfs(wipe.get("keyframes"))}
    for key in ("x", "y", "radius"):
        if wipe.get(key) is not None: out[key] = round(float(wipe[key]), 2)
    return out
def _compact_spec(spec, width, height, max_points=96):
    spec = spec or {}
    out = {"bgTop": _rgb(spec.get("bgTop", [10, 10, 14])), "bgBottom": _rgb(spec.get("bgBottom", [28, 26, 40])),
           "layers": [], "glows": [], "wipe": _compact_wipe(spec.get("wipe"))}
    for lay in list(spec.get("layers", []))[:24]:
        pts = _resample(lay.get("points", []), max_points)
        if len(pts) < 3: continue
        out["layers"].append({"points": pts, "color": _hex(lay.get("color", "#ffffff")), "alpha": round(float(lay.get("alpha", 1.0)), 4),
                              "blur": round(float(lay.get("blur", 0.0)), 2), "keyframes": _compact_kfs(lay.get("keyframes"))})
    for item in list(spec.get("glows", []))[:8]:
        out["glows"].append({"x": round(float(item.get("x", 0.0)), 2), "y": round(float(item.get("y", 0.0)), 2),
                             "radius": round(float(item.get("radius", 16.0)), 2), "color": _rgb(item.get("color", [255, 255, 255])),
                             "alpha": round(float(item.get("alpha", 0.55)), 3), "keyframes": _compact_kfs(item.get("keyframes"))})
    return out
_HTML = ('<!DOCTYPE html><html><head><meta charset="utf-8">'
         '<style>html,body{margin:0;background:#000;overflow:hidden}canvas{display:block}</style></head>'
         '<body><canvas id="__CID__" width="__W__" height="__H__"></canvas><script>'
         'var W=__W__,H=__H__,SPEC=__SPEC__,cv=document.getElementById("__CID__"),ctx=cv.getContext("2d");'
         'function rgba(c,a){a=(a===undefined)?1:a;return "rgba("+c[0]+","+c[1]+","+c[2]+","+Math.max(0,Math.min(1,a))+")";}'
         'function sample(k,f){if(!k||!k.length)return{dx:0,dy:0,scale:1,rot:0,alpha:1};if(f<=k[0].frame)return k[0];'
         'for(var i=0;i<k.length-1;i++){var a=k[i],b=k[i+1];if(f<=b.frame){var t=(b.frame>a.frame)?(f-a.frame)/(b.frame-a.frame):0,u=t*t*(3-2*t);'
         'return{dx:a.dx+(b.dx-a.dx)*u,dy:a.dy+(b.dy-a.dy)*u,scale:a.scale+(b.scale-a.scale)*u,rot:a.rot+(b.rot-a.rot)*u,alpha:a.alpha+(b.alpha-a.alpha)*u};}}'
         'return k[k.length-1];}'
         'function centroid(p){var x=0,y=0,i;for(i=0;i<p.length;i++){x+=p[i][0];y+=p[i][1];}return[x/p.length,y/p.length];}'
         'function layer(L,f){var p=sample(L.keyframes,f);if(p.alpha<=0.002)return;var pts=L.points,c=centroid(pts);ctx.save();'
         'ctx.translate(c[0]+p.dx,c[1]+p.dy);ctx.scale(p.scale,p.scale);ctx.rotate(p.rot*Math.PI/180);ctx.translate(-c[0],-c[1]);'
         'ctx.globalAlpha=Math.max(0,Math.min(1,L.alpha*p.alpha));ctx.fillStyle=L.color;if(L.blur>0)ctx.filter="blur("+L.blur+"px)";'
         'ctx.beginPath();ctx.moveTo(pts[0][0],pts[0][1]);for(var i=1;i<pts.length;i++)ctx.lineTo(pts[i][0],pts[i][1]);'
         'ctx.closePath();ctx.fill();ctx.filter="none";ctx.restore();}'
         'function glow(G,f){var p=sample(G.keyframes,f),a=(G.alpha===undefined?1:G.alpha)*p.alpha;if(a<=0.002)return;'
         'var x=G.x+p.dx,y=G.y+p.dy,r=Math.max((G.radius||16)*p.scale,1),g=ctx.createRadialGradient(x,y,0,x,y,r);'
         'g.addColorStop(0,rgba(G.color,a));g.addColorStop(1,rgba(G.color,0));ctx.fillStyle=g;ctx.beginPath();'
         'ctx.arc(x,y,r,0,Math.PI*2);ctx.fill();}'
         'function wipe(w,f){var p=sample(w.keyframes,f),a=(w.alpha===undefined?0.35:w.alpha)*p.alpha;if(a<=0.002)return;'
         'var col=w.color||[255,255,255];ctx.save();'
         'if(w.type==="radial"){var cx=(w.x===undefined?W*0.5:w.x)+p.dx,cy=(w.y===undefined?H*0.5:w.y)+p.dy,'
         'rr=Math.max((w.radius||Math.max(W,H))*p.scale,1),g=ctx.createRadialGradient(cx,cy,0,cx,cy,rr),s=(w.softness===undefined?0.6:w.softness);'
         'g.addColorStop(0,rgba(col,a));g.addColorStop(Math.max(0,Math.min(1,s)),rgba(col,0));g.addColorStop(1,rgba(col,0));'
         'ctx.fillStyle=g;ctx.fillRect(0,0,W,H);}else{var ang=(w.angle===undefined?35:w.angle)*Math.PI/180,l=Math.hypot(W,H);'
         'ctx.translate(W*0.5+p.dx,H*0.5+p.dy);ctx.rotate(ang);var lg=ctx.createLinearGradient(-l*0.5,0,l*0.5,0);'
         'lg.addColorStop(0,rgba(col,0));lg.addColorStop(0.5,rgba(col,a));lg.addColorStop(1,rgba(col,0));'
         'ctx.fillStyle=lg;ctx.fillRect(-l,-l,l*2,l*2);}ctx.restore();}'
         'window.renderFrame=function(opts){opts=opts||{};var f=(opts.localFrame===undefined)?(opts.frame||0):opts.localFrame,i;'
         'ctx.setTransform(1,0,0,1,0,0);ctx.globalCompositeOperation="source-over";ctx.globalAlpha=1;ctx.filter="none";'
         'var g=ctx.createLinearGradient(0,0,0,H);g.addColorStop(0,rgba(SPEC.bgTop));g.addColorStop(1,rgba(SPEC.bgBottom));'
         'ctx.fillStyle=g;ctx.fillRect(0,0,W,H);for(i=0;i<SPEC.layers.length;i++)layer(SPEC.layers[i],f);'
         'if(SPEC.glows.length){ctx.globalCompositeOperation="lighter";for(i=0;i<SPEC.glows.length;i++)glow(SPEC.glows[i],f);'
         'ctx.globalCompositeOperation="source-over";}if(SPEC.wipe)wipe(SPEC.wipe,f);'
         'ctx.globalAlpha=1;ctx.filter="none";ctx.globalCompositeOperation="source-over";return true;};'
         'window.renderFrame({localFrame:0});</script></body></html>')
def build_webscene_html(scene_spec, width, height):
    limit = 96
    while True:
        body = json.dumps(_compact_spec(scene_spec, width, height, limit), separators=(",", ":"))
        html = (_HTML.replace("__W__", str(int(width))).replace("__H__", str(int(height)))
                .replace("__CID__", "scene").replace("__SPEC__", body))
        if len(html.encode("utf-8")) <= MAX_HTML_BYTES or limit <= 12: return html
        limit = max(12, limit // 2)
def _browser_path():
    for path in BROWSERS:
        if os.path.exists(path): return path
    return None
def _launch_browser(playwright):
    args = ["--disable-gpu", "--hide-scrollbars"]
    path = _browser_path()
    if path:
        try: return playwright.chromium.launch(executable_path=path, args=args)
        except Exception: pass
    try: return playwright.chromium.launch(args=args)
    except Exception: pass
    for channel in ("msedge", "chrome"):
        try: return playwright.chromium.launch(channel=channel, args=args)
        except Exception: continue
    raise RuntimeError("no Chromium/Edge/Chrome executable is available for Playwright")
def _decode_data_url(url):
    if "," not in url: return np.zeros((1, 1, 3), np.uint8)
    bgr = cv2.imdecode(np.frombuffer(base64.b64decode(url.split(",", 1)[1]), np.uint8), cv2.IMREAD_COLOR)
    return cv2.cvtColor(bgr, cv2.COLOR_BGR2RGB) if bgr is not None else np.zeros((1, 1, 3), np.uint8)
def render_webscene_frames(html, width, height, fps, num_frames):
    from playwright.sync_api import sync_playwright
    frames = []
    with sync_playwright() as playwright:
        browser = _launch_browser(playwright)
        try:
            page = browser.new_page(viewport={"width": int(width), "height": int(height)}, device_scale_factor=1)
            page.set_content(html, wait_until="load")
            page.wait_for_function("() => typeof window.renderFrame === 'function'", timeout=20000)
            for index in range(int(num_frames)):
                page.evaluate("(opts) => window.renderFrame(opts)", {"localFrame": int(index), "frame": int(index), "fps": float(fps)})
                frames.append(_decode_data_url(page.evaluate("() => document.getElementById('scene').toDataURL('image/png')")))
        finally:
            try: browser.close()
            except Exception: pass
    return frames
def _scene_keyframes(grays, keep, anchor):
    kfs = []
    for index, mat in enumerate(_track_chain(grays, keep, anchor)):
        dx, dy, scale, rot = _similarity(mat)
        kfs.append({"frame": int(index), "dx": round(dx, 3), "dy": round(dy, 3), "scale": round(scale, 5), "rot": round(rot, 4), "alpha": 1.0})
    kfs = _snap_holds(kfs, rot_key="rot")
    moving = (max(abs(k["dx"]) for k in kfs) > STATIC_PX or max(abs(k["dy"]) for k in kfs) > STATIC_PX
              or max(abs(k["rot"]) for k in kfs) > STATIC_DEG)
    if moving: return kfs
    still = {"dx": 0.0, "dy": 0.0, "scale": 1.0, "rot": 0.0, "alpha": 1.0}
    return [dict(still, frame=0), dict(still, frame=int(len(kfs) - 1))]
def _find_glows(base, keep):
    gray = cv2.cvtColor(base, cv2.COLOR_RGB2GRAY)
    hot = cv2.morphologyEx(((gray >= 224) & (keep > 0)).astype(np.uint8) * 255, cv2.MORPH_OPEN, np.ones((3, 3), np.uint8))
    height, width = gray.shape[:2]; glows = []
    for contour in sorted(cv2.findContours(hot, cv2.RETR_EXTERNAL, cv2.CHAIN_APPROX_SIMPLE)[0], key=cv2.contourArea, reverse=True):
        area = cv2.contourArea(contour)
        if area < 12 or area > 0.02 * width * height: continue
        (cx, cy), radius = cv2.minEnclosingCircle(contour)
        stamp = np.zeros((height, width), np.uint8); cv2.drawContours(stamp, [contour], -1, 255, -1)
        color = np.round(base[stamp > 0].reshape(-1, 3).mean(axis=0)).astype(int).tolist()
        glows.append({"x": round(float(cx), 2), "y": round(float(cy), 2), "radius": round(float(max(radius * 2.2, 8.0)), 2),
                      "color": color, "alpha": 0.55, "keyframes": []})
        if len(glows) >= 4: break
    return glows
def _quantize_scene(base, keep, width, height, max_layers):
    stride = max(1, int(math.sqrt(max(width * height, 1) / 6000.0)))
    ys, xs = np.mgrid[0:height:stride, 0:width:stride]
    pixels = base[ys, xs].reshape(-1, 3).astype(np.float32); rows = ys.reshape(-1).astype(np.float64)
    usable = keep[ys, xs].reshape(-1) > 0
    if int(usable.sum()) >= 16: pixels, rows = pixels[usable], rows[usable]
    clusters = int(max(2, min(6, max_layers, len(pixels))))
    _, labels, centers = cv2.kmeans(pixels, clusters, None, (cv2.TERM_CRITERIA_EPS | cv2.TERM_CRITERIA_COUNT, 12, 0.5), 3, cv2.KMEANS_PP_CENTERS)
    labels = labels.reshape(-1); grid = ys.shape
    means = [rows[labels == c].mean() if np.any(labels == c) else float(rows.mean()) for c in range(clusters)]
    top, bottom = int(np.argmin(means)), int(np.argmax(means)); layers = []
    for cluster in range(clusters):
        if cluster in (top, bottom): continue
        stamp = ((labels == cluster).astype(np.uint8) * 255).reshape(grid)
        stamp = cv2.resize(stamp, (width, height), interpolation=cv2.INTER_NEAREST)
        found = sorted(cv2.findContours(stamp, cv2.RETR_EXTERNAL, cv2.CHAIN_APPROX_SIMPLE)[0], key=cv2.contourArea, reverse=True)[:2]
        for contour in found:
            area = cv2.contourArea(contour)
            if area < 0.0004 * width * height: continue
            poly = cv2.approxPolyDP(contour, max(1.0, 0.012 * cv2.arcLength(contour, True)), True).reshape(-1, 2)
            if len(poly) < 3: continue
            layers.append({"points": poly.astype(np.float64).tolist(), "color": _hex(centers[cluster]), "alpha": 1.0, "blur": 0.6, "area": float(area)})
    layers.sort(key=lambda item: -item.pop("area"))
    return {"bgTop": _rgb(centers[top]), "bgBottom": _rgb(centers[bottom]), "layers": layers[:max_layers], "glows": [], "wipe": None}
def fit_webscene_beat(beat_frames_rgb, ui_mask=None, fps=24.0, max_layers=18):
    frames = [_as_rgb(frame) for frame in beat_frames_rgb]
    if not frames: return {"route": "graphic", "webScene": {"html": "", "width": 0, "height": 0}, "sceneSpec": {}, "renderedFrames": []}
    height, width = frames[0].shape[:2]; keep = _keep_mask(frames[0].shape, ui_mask); anchor = (len(frames) - 1) // 2
    spec = _quantize_scene(frames[anchor], keep, width, height, max_layers)
    kfs = _scene_keyframes([_gray(frame) for frame in frames], keep, anchor)
    for lay in spec["layers"]: lay["keyframes"] = kfs
    spec["glows"] = [dict(glow, keyframes=kfs) for glow in _find_glows(frames[anchor], keep)]
    html = build_webscene_html(spec, width, height)
    return {"route": "graphic", "webScene": {"html": html, "width": int(width), "height": int(height), "framesPerSecond": float(fps)},
            "sceneSpec": spec, "renderedFrames": render_webscene_frames(html, width, height, fps, len(frames))}
