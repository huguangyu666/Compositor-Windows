"""Fit a deformable puppet mesh to a beat of frames for a v19 ``.comp`` payload.

The fitter samples interior control pins from the foreground alpha, binds a
triangle mesh with the puppet-pins helper, tracks pins with dense optical flow,
and renders a stabilized frame sequence. American spelling throughout.
"""

from __future__ import annotations

import base64
import importlib.util
import sys
from pathlib import Path

import cv2
import numpy as np

try:
    from .assets_closed_loop import composite_score
    from .rigid_fitter import fit_rigid_beat
except ImportError:
    from assets_closed_loop import composite_score
    from rigid_fitter import fit_rigid_beat

_WINDOWS_ROOT = Path(__file__).resolve().parents[2]
_MESH_MODULE = _WINDOWS_ROOT / "tools" / "puppet-pins.py"
_STUDIO_DIR = _WINDOWS_ROOT / "prototypes" / "puppet" / "studio"
_BIND_MESH = None
_AREA_FLOOR = 0.22


def _load_bind_mesh():
    """Load ``bind_mesh`` from the shared puppet-pins module once."""
    global _BIND_MESH
    if _BIND_MESH is None:
        for entry in (str(_STUDIO_DIR), str(_WINDOWS_ROOT / "tools")):
            if entry not in sys.path:
                sys.path.insert(0, entry)
        spec = importlib.util.spec_from_file_location("puppet_pins_bind", str(_MESH_MODULE))
        if spec is None or spec.loader is None:
            raise ImportError(f"cannot load {_MESH_MODULE}")
        module = importlib.util.module_from_spec(spec)
        sys.modules[spec.name] = module
        spec.loader.exec_module(module)
        _BIND_MESH = module.bind_mesh
    return _BIND_MESH


def _points_to_array(points) -> np.ndarray:
    """Normalize arrays or ``[{x, y}]`` handles to an ``(N, 2)`` float array."""
    array = np.asarray(points, dtype=np.float64)
    if array.ndim == 1 and array.size == 2:
        array = array.reshape(1, 2)
    if array.ndim != 2:
        array = np.asarray([[float(p["x"]), float(p["y"])] for p in points], dtype=np.float64)
    return array[:, :2]


def _resize(image, width: int, height: int, interpolation: int = cv2.INTER_LINEAR):
    array = np.asarray(image)
    if array.shape[1] == width and array.shape[0] == height:
        return array
    return cv2.resize(array, (width, height), interpolation=interpolation)


def _b64_f32(array) -> str:
    data = np.ascontiguousarray(array, dtype=np.float32)
    return base64.b64encode(data.tobytes()).decode("ascii")


def auto_place_control_pins(alpha: np.ndarray, num_pins: int = 8) -> list[dict]:
    """Pick well-spread interior pins with farthest-point sampling."""
    arr = np.asarray(alpha)
    if arr.ndim == 3:
        arr = arr[..., 3] if arr.shape[2] >= 4 else arr[..., 0]
    mask = (arr > 200).astype(np.uint8)
    count = int(np.clip(max(3, int(num_pins)), 3, 16))
    if not mask.any():
        height, width = mask.shape[:2]
        return [{"x": width * 0.5, "y": height * 0.5}]
    distance = cv2.distanceTransform(mask, cv2.DIST_L2, 5)
    ys, xs = np.nonzero(distance >= 2.0)
    if xs.size < count:
        ys, xs = np.nonzero(distance > 0.5)
    if xs.size == 0:
        ys, xs = np.nonzero(mask)
    points = np.stack([xs, ys], axis=1).astype(np.float64)
    spread = distance[ys, xs]
    chosen = [int(np.argmax(spread))]
    nearest = np.sum((points - points[chosen[0]]) ** 2, axis=1)
    spacing = 4.0 ** 2
    while len(chosen) < min(count, len(points)):
        candidate = int(np.argmax(nearest))
        if nearest[candidate] < spacing:
            break
        chosen.append(candidate)
        np.minimum(nearest, np.sum((points - points[candidate]) ** 2, axis=1), out=nearest)
    while len(chosen) < min(3, len(points)):
        remaining = [i for i in range(len(points)) if i not in chosen]
        if not remaining:
            break
        chosen.append(max(remaining, key=lambda i: nearest[i]))
    return [{"x": float(points[i, 0]), "y": float(points[i, 1])} for i in chosen]


def min_signed_area_ratio(rest_verts: np.ndarray, deformed_verts: np.ndarray, faces: np.ndarray) -> float:
    """Smallest signed deformed/rest triangle area ratio (negative means flipped)."""
    rest = np.asarray(rest_verts, dtype=np.float64)
    changed = np.asarray(deformed_verts, dtype=np.float64)
    tris = np.asarray(faces, dtype=np.int64).reshape(-1, 3)
    if tris.size == 0:
        return 1.0
    r0, r1, r2 = rest[tris[:, 0]], rest[tris[:, 1]], rest[tris[:, 2]]
    d0, d1, d2 = changed[tris[:, 0]], changed[tris[:, 1]], changed[tris[:, 2]]
    rest_area = 0.5 * ((r1[:, 0] - r0[:, 0]) * (r2[:, 1] - r0[:, 1])
                       - (r1[:, 1] - r0[:, 1]) * (r2[:, 0] - r0[:, 0]))
    keep = np.abs(rest_area) > 1e-6
    if not keep.any():
        return 1.0
    deformed_area = 0.5 * ((d1[:, 0] - d0[:, 0]) * (d2[:, 1] - d0[:, 1])
                           - (d1[:, 1] - d0[:, 1]) * (d2[:, 0] - d0[:, 0]))
    return float(np.min(deformed_area[keep] / rest_area[keep]))


def render_puppet_frame(fg_rgba: np.ndarray, bg_rgb: np.ndarray, rest_verts: np.ndarray,
                        faces: np.ndarray, weights: np.ndarray, pin_positions: np.ndarray,
                        rest_pins: np.ndarray) -> np.ndarray:
    """Warp each triangle of the rest mesh and composite the result over ``bg_rgb``."""
    fg = np.asarray(fg_rgba)
    bg = np.asarray(bg_rgb)
    fg = fg if fg.dtype == np.uint8 else np.clip(fg, 0, 255).astype(np.uint8)
    bg = bg if bg.dtype == np.uint8 else np.clip(bg, 0, 255).astype(np.uint8)
    height, width = bg.shape[:2]
    fg_height, fg_width = fg.shape[:2]
    rest = np.asarray(rest_verts, dtype=np.float64)
    tris = np.asarray(faces, dtype=np.int64).reshape(-1, 3)
    weights = np.asarray(weights, dtype=np.float64)
    pins = np.asarray(pin_positions, dtype=np.float64)
    static = np.asarray(rest_pins, dtype=np.float64)
    deformed = rest + weights @ (pins - static)
    canvas = np.zeros((height, width, 4), dtype=np.uint8)
    for tri in tris:
        src, dst = rest[tri], deformed[tri]
        sx0 = max(0, int(np.floor(src[:, 0].min())))
        sy0 = max(0, int(np.floor(src[:, 1].min())))
        sx1 = min(fg_width, int(np.ceil(src[:, 0].max())) + 1)
        sy1 = min(fg_height, int(np.ceil(src[:, 1].max())) + 1)
        dx0 = max(0, int(np.floor(dst[:, 0].min())))
        dy0 = max(0, int(np.floor(dst[:, 1].min())))
        dx1 = min(width, int(np.ceil(dst[:, 0].max())) + 1)
        dy1 = min(height, int(np.ceil(dst[:, 1].max())) + 1)
        if sx1 <= sx0 or sy1 <= sy0 or dx1 <= dx0 or dy1 <= dy0:
            continue
        src_local = (src - [sx0, sy0]).astype(np.float32)
        dst_local = (dst - [dx0, dy0]).astype(np.float32)
        matrix = cv2.getAffineTransform(src_local, dst_local)
        patch = cv2.warpAffine(fg[sy0:sy1, sx0:sx1], matrix, (dx1 - dx0, dy1 - dy0),
                               flags=cv2.INTER_LINEAR, borderMode=cv2.BORDER_REPLICATE)
        center = dst_local.mean(axis=0)
        hull = np.round(center + (dst_local - center) * 1.04).astype(np.int32)
        mask = np.zeros((dy1 - dy0, dx1 - dx0), dtype=np.uint8)
        cv2.fillConvexPoly(mask, hull, 255)
        region = canvas[dy0:dy1, dx0:dx1]
        np.copyto(region, patch, where=(mask[..., None] > 0) & (patch[..., 3:4] >= region[..., 3:4]))
    alpha = canvas[..., 3:4].astype(np.float32) / 255.0
    result = canvas[..., :3].astype(np.float32) * alpha + bg.astype(np.float32) * (1.0 - alpha)
    return np.clip(result, 0, 255).astype(np.uint8)


def _track_step(prev_gray: np.ndarray, next_gray: np.ndarray, positions: np.ndarray,
                blocked: np.ndarray | None) -> np.ndarray:
    """Advance pins by the 7x7 median Farneback flow, ignoring blocked UI pixels."""
    flow = cv2.calcOpticalFlowFarneback(prev_gray, next_gray, None, 0.5, 3, 21, 3, 5, 1.2, 0)
    height, width = prev_gray.shape[:2]
    moved = positions.copy()
    for index, (x, y) in enumerate(positions):
        xi = int(np.clip(round(float(x)), 3, max(3, width - 4)))
        yi = int(np.clip(round(float(y)), 3, max(3, height - 4)))
        window = flow[yi - 3:yi + 4, xi - 3:xi + 4].reshape(-1, 2)
        if blocked is not None:
            hidden = (blocked[yi - 3:yi + 4, xi - 3:xi + 4] > 0).reshape(-1)
            if hidden.any():
                visible = window[~hidden]
                if visible.size == 0:
                    continue
                window = visible
        moved[index, 0] = x + float(np.median(window[:, 0]))
        moved[index, 1] = y + float(np.median(window[:, 1]))
    return moved


def _safe_scale(verts: np.ndarray, faces: np.ndarray, weights: np.ndarray,
                offset: np.ndarray, floor: float = _AREA_FLOOR) -> float:
    """Binary-search the largest displacement scale that keeps every triangle above ``floor``."""
    def ratio(scale: float) -> float:
        return min_signed_area_ratio(verts, verts + weights @ (offset * scale), faces)

    if ratio(1.0) >= floor:
        return 1.0
    low, high = 0.0, 1.0
    for _ in range(14):
        middle = 0.5 * (low + high)
        if ratio(middle) >= floor:
            low = middle
        else:
            high = middle
    return low


def _smooth_pin_tracks(tracks: list[np.ndarray]) -> list[np.ndarray]:
    """Dampen frame-to-frame optical-flow shimmer on longer beats while preserving macro motion."""
    n = len(tracks)
    if n < 5:
        return tracks
    arr = np.asarray(tracks, dtype=np.float64)  # (T, K, 2)
    # Despike isolated 1-frame optical-flow jumps (> 2.5px from adjacent midpoint).
    despiked = arr.copy()
    for t in range(1, n - 1):
        mid = 0.5 * (arr[t - 1] + arr[t + 1])
        delta = np.linalg.norm(arr[t] - mid, axis=1, keepdims=True)
        despiked[t] = np.where(delta > 2.5, mid, arr[t])
    # Linearly-extrapolated 5-tap binomial filter preserves linear motion & endpoints while removing shimmer.
    kernel = np.array([1.0, 4.0, 6.0, 4.0, 1.0], dtype=np.float64) / 16.0
    smoothed = despiked
    for _ in range(2 if n >= 7 else 1):
        l1 = 2.0 * smoothed[0] - smoothed[1]
        l2 = 2.0 * l1 - smoothed[0]
        r1 = 2.0 * smoothed[-1] - smoothed[-2]
        r2 = 2.0 * r1 - smoothed[-1]
        padded = np.concatenate([l2[None], l1[None], smoothed, r1[None], r2[None]], axis=0)
        out = np.empty_like(smoothed)
        for offset, weight in enumerate(kernel):
            if offset == 0:
                out[...] = padded[offset:offset + n] * weight
            else:
                out += padded[offset:offset + n] * weight
        smoothed = out
    return [smoothed[t].copy() for t in range(n)]


def fit_puppet_mesh_beat(beat_frames_rgb: list[np.ndarray], bg_rgb: np.ndarray, fg_rgba: np.ndarray,
                         ui_mask: np.ndarray | None = None, fps: float = 24.0, num_pins: int = 8,
                         target_vertices: int = 2400) -> dict:
    """Track pins across a beat, stabilize deformation, and build a v19 mesh payload."""
    bg = np.asarray(bg_rgb, dtype=np.uint8)
    height, width = bg.shape[:2]
    frames = [np.asarray(_resize(frame, width, height), dtype=np.uint8) for frame in beat_frames_rgb]
    if not frames:
        frames = [bg.copy()]
    foreground = np.asarray(_resize(fg_rgba, width, height), dtype=np.uint8)
    blocked = None
    if ui_mask is not None:
        blocked = (_resize(ui_mask, width, height, cv2.INTER_NEAREST) > 0).astype(np.uint8)

    pins = auto_place_control_pins(foreground[..., 3], num_pins)
    bind_mesh = _load_bind_mesh()
    try:
        verts, faces, weights, handles = bind_mesh(foreground[..., 3], pins, target_vertices=target_vertices)
    except (TypeError, AttributeError, KeyError):
        pin_array = np.asarray([[p["x"], p["y"]] for p in pins], dtype=np.float32)
        verts, faces, weights, handles = bind_mesh(foreground[..., 3], pin_array, target_vertices=target_vertices)

    verts = np.asarray(verts, dtype=np.float64)[:, :2]
    faces = np.asarray(faces, dtype=np.int64).reshape(-1, 3)
    weights = np.asarray(weights, dtype=np.float64)
    if weights.shape[0] != verts.shape[0] and weights.shape[1] == verts.shape[0]:
        weights = weights.T
    handle_ids = np.asarray(handles, dtype=np.int64).reshape(-1)
    if handle_ids.size == len(pins):
        rest_pins = verts[handle_ids]
    else:
        rest_pins = np.asarray([[p["x"], p["y"]] for p in pins], dtype=np.float64)
        handle_ids = np.argmin(((verts[:, None, :] - rest_pins[None, :, :]) ** 2).sum(axis=2), axis=0).astype(np.int64)

    clahe = cv2.createCLAHE(clipLimit=2.0, tileGridSize=(8, 8))
    grays = [cv2.cvtColor(frame, cv2.COLOR_RGB2GRAY) for frame in frames]
    norm_grays = [cv2.addWeighted(g, 0.5, clahe.apply(g), 0.5, 0) for g in grays]
    middle = len(frames) // 2
    tracks = [rest_pins.copy() for _ in frames]
    for index in range(middle + 1, len(frames)):
        if float(np.abs(grays[index].astype(np.float32) - grays[index - 1].astype(np.float32)).mean()) < 0.75:
            tracks[index] = tracks[index - 1].copy()
        else:
            tracks[index] = _track_step(norm_grays[index - 1], norm_grays[index], tracks[index - 1], blocked)
    for index in range(middle - 1, -1, -1):
        if float(np.abs(grays[index].astype(np.float32) - grays[index + 1].astype(np.float32)).mean()) < 0.75:
            tracks[index] = tracks[index + 1].copy()
        else:
            tracks[index] = _track_step(norm_grays[index + 1], norm_grays[index], tracks[index + 1], blocked)

    tracks = _smooth_pin_tracks(tracks)

    # Guard against rubber-sheet optical-flow jelly on solid silhouettes or flat/dark regions.
    nonrigid_rejected = False
    if len(frames) >= 5:
        try:
            fg_fit = fit_rigid_beat(frames, bg, fg_rgba=foreground, ui_mask=ui_mask, fps=fps)
            fg_keys = fg_fit.get("fgKeyframes") or []
            if len(fg_keys) == len(frames):
                rigid_pins = []
                for key in fg_keys:
                    mat = cv2.getRotationMatrix2D(
                        (width / 2.0, height / 2.0),
                        float(key.get("rotationDeg", 0.0)),
                        float(key.get("scale", 1.0)),
                    )
                    mat[0, 2] += float(key.get("dx", 0.0))
                    mat[1, 2] += float(key.get("dy", 0.0))
                    rp = np.column_stack([rest_pins, np.ones(len(rest_pins))]) @ mat.T
                    rigid_pins.append(rp)
                track_arr = np.asarray(tracks, dtype=np.float64)
                rigid_arr = np.asarray(rigid_pins, dtype=np.float64)
                max_stretch = float(np.max(np.linalg.norm(track_arr - rigid_arr, axis=2)))
                if max_stretch > max(8.0, 0.012 * float(np.hypot(height, width))):
                    probes = sorted({0, middle, len(frames) - 1})
                    p_scores = [
                        float(composite_score(
                            render_puppet_frame(foreground, bg, verts, faces, weights, tracks[p], rest_pins),
                            frames[p], ui_mask,
                        )["score"])
                        for p in probes
                    ]
                    r_scores = [
                        float(composite_score(fg_fit["renderedFrames"][p], frames[p], ui_mask)["score"])
                        for p in probes
                    ]
                    if float(np.mean(p_scores)) <= float(np.mean(r_scores)) + 0.015:
                        tracks = rigid_pins
                        nonrigid_rejected = True
        except Exception:
            pass

    for index, track in enumerate(tracks):
        offset = track - rest_pins
        scale = _safe_scale(verts, faces, weights, offset)
        tracks[index] = rest_pins + offset * scale

    bg_frames = [bg for _ in frames]
    bg_tracks = None
    bg_transforms = None
    fg_dilated = cv2.dilate((foreground[..., 3] > 24).astype(np.uint8) * 255,
                            np.ones((11, 11), np.uint8))
    bg_ui = fg_dilated > 0
    if blocked is not None:
        bg_ui |= blocked > 0
    if len(frames) >= 2 and float(np.mean(~bg_ui)) >= 0.25:
        try:
            bg_fit = fit_rigid_beat(frames, bg, fg_rgba=None,
                                    ui_mask=bg_ui.astype(np.uint8) * 255, fps=fps)
        except Exception:
            bg_fit = {}
        transforms = bg_fit.get("transforms") or []
        tracks_cand = bg_fit.get("tracks") or []
        # The shared rigid fitter exposes snapped keys; convert them to affine matrices.
        if not transforms and bg_fit.get("bgKeyframes"):
            keys = bg_fit["bgKeyframes"]
            transforms = []
            for key in keys:
                matrix = cv2.getRotationMatrix2D(
                    (width / 2.0, height / 2.0),
                    float(key.get("rotationDeg", 0.0)),
                    float(key.get("scale", 1.0)),
                )
                matrix[0, 2] += float(key.get("dx", 0.0))
                matrix[1, 2] += float(key.get("dy", 0.0))
                transforms.append(matrix)
            if not tracks_cand:
                tracks_cand = keys
        matrices = np.asarray(transforms, dtype=np.float64)
        if (matrices.ndim == 3 and matrices.shape[0] == len(frames)
                and matrices.shape[1] >= 2 and matrices.shape[2] >= 3):
            translations = matrices[:, :2, 2]
            scales = np.hypot(matrices[:, 0, 0], matrices[:, 1, 0])
            max_shift = float(np.max(np.linalg.norm(translations - translations[middle], axis=1)))
            scale_delta = float(np.max(np.abs(scales - scales[middle])))
            if max_shift >= 1.2 or scale_delta >= 0.015:
                warped_bgs = [
                    cv2.warpAffine(bg, np.asarray(matrix, dtype=np.float64)[:2], (width, height),
                                   flags=cv2.INTER_LINEAR, borderMode=cv2.BORDER_REPLICATE)
                    for matrix in transforms
                ]
                probe_indices = sorted({0, middle, len(frames) - 1})
                warped_scores, static_scores = [], []
                for probe in probe_indices:
                    warped_scores.append(float(composite_score(
                        render_puppet_frame(foreground, warped_bgs[probe], verts, faces, weights,
                                            tracks[probe], rest_pins),
                        frames[probe], ui_mask,
                    )["score"]))
                    static_scores.append(float(composite_score(
                        render_puppet_frame(foreground, bg, verts, faces, weights,
                                            tracks[probe], rest_pins),
                        frames[probe], ui_mask,
                    )["score"]))
                warped_mean = float(np.mean(warped_scores))
                static_mean = float(np.mean(static_scores))
                if warped_mean > static_mean + 0.005:
                    bg_frames = warped_bgs
                    bg_tracks = tracks_cand
                    bg_transforms = transforms

    rendered = [
        render_puppet_frame(foreground, bg_frames[index], verts, faces, weights,
                            tracks[index], rest_pins)
        for index in range(len(frames))
    ]

    pin_tracks = [[{"x": float(x), "y": float(y)} for x, y in frame] for frame in tracks]
    track_array = np.asarray(tracks, dtype=np.float64)
    payload = {
        "width": int(width),
        "height": int(height),
        "cycleSeconds": float(len(frames) / max(fps, 1e-6)),
        "vertices": verts.reshape(-1).astype(float).tolist(),
        "triangles": faces.reshape(-1).astype(int).tolist(),
        "pinnedVertices": [],
        "poseCount": 2,
        "poses": _b64_f32(np.stack([verts.reshape(-1), verts.reshape(-1)])),
        "pinAnimation": {
            "framesPerSecond": float(fps),
            "durationFrames": int(len(frames)),
            "loop": False,
            "pins": [
                {
                    "id": f"fpin-{i}",
                    "name": f"fpin_{i}",
                    "vertex": int(handle_ids[i]),
                    "x": float(rx),
                    "y": float(ry),
                    "kind": "position",
                    "keys": [
                        {
                            "frame": int(t),
                            "x": float(track_array[t, i, 0]),
                            "y": float(track_array[t, i, 1]),
                            "rotation": 0.0,
                            "scale": 1.0,
                            "interpolation": "linear",
                        }
                        for t in range(len(frames))
                    ],
                }
                for i, (rx, ry) in enumerate(rest_pins)
            ],
            "weights": _b64_f32(weights),
        },
    }
    return {
        "route": "deformable",
        "meshPayload": payload,
        "pinTracks": pin_tracks,
        "restPins": rest_pins,
        "restVerts": verts,
        "faces": faces,
        "weights": weights,
        "renderedFrames": rendered,
        "bgTracks": bg_tracks,
        "bgTransforms": bg_transforms,
    }
