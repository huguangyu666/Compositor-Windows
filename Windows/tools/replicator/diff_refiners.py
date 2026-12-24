import copy

import cv2, numpy as np

from Windows.tools.replicator.assets_closed_loop import composite_score
from Windows.tools.replicator.diff_diagnostics import preview_webscene_frame
from Windows.tools.replicator.rigid_fitter import render_rigid_frame
from Windows.tools.replicator.puppet_fitter import min_signed_area_ratio, render_puppet_frame
from Windows.tools.replicator.webscene_fitter import build_webscene_html, render_webscene_frames

_RIGID_STEPS = (("dx", 2.0), ("dy", 2.0), ("dx", 1.0), ("dy", 1.0), ("dx", 0.5), ("dy", 0.5), ("rotationDeg", 1.5), ("rotationDeg", 0.5), ("scale", 0.02), ("scale", 0.008))
_PUPPET_STEPS = ((3.0, 0.0), (-3.0, 0.0), (0.0, 3.0), (0.0, -3.0), (1.5, 0.0), (-1.5, 0.0), (0.0, 1.5), (0.0, -1.5))
_WEB_STEPS = (("dx", 2.0), ("dy", 2.0), ("dx", 1.0), ("dy", 1.0), ("rot", 0.03), ("scale", 0.025))
_WEB_ALPHA_STEP = 0.05
_WEB_COLOR_STEP = 0.02
_PUPPET_WORST = 2
_WEB_WORST = 4
_WEB_LAYER_WORST = 4
_WEB_PREVIEW = 160.0
_MIN_AREA_RATIO = 0.22


def _score(frame, target, ui_mask):
    return float(composite_score(frame, target, ui_mask)["score"])


def _keyframe(layer, index):
    keys = layer.get("keys")
    return (keys if keys is not None else layer["keyframes"])[index]


def _shift_color(color, amount):
    if color is None:
        return color
    if isinstance(color, str):
        text = color.lstrip("#")
        if len(text) == 3:
            text = "".join(ch * 2 for ch in text)
        if len(text) != 6:
            return color
        try:
            rgb = np.array([int(text[i:i + 2], 16) for i in (0, 2, 4)], dtype=np.float32)
        except ValueError:
            return color
        rgb = np.clip(rgb + amount * 255.0, 0.0, 255.0).astype(np.uint8)
        return "#" + "".join(f"{int(channel):02x}" for channel in rgb)
    source = np.asarray(color)
    ceiling = float(np.iinfo(source.dtype).max) if np.issubdtype(source.dtype, np.integer) else 1.0
    return np.clip(source.astype(np.float32) + amount * ceiling, 0.0, ceiling).tolist()

def _has_neighbor_spike(cand_fit: dict, key: str, t: int, axis: str, cand_val: float, n_frames: int) -> bool:
    if n_frames < 5 or axis not in ("dx", "dy"):
        return False
    if t == 0:
        ref = float(cand_fit[key][1][axis])
    elif t == n_frames - 1:
        ref = float(cand_fit[key][n_frames - 2][axis])
    else:
        ref = 0.5 * (float(cand_fit[key][t - 1][axis]) + float(cand_fit[key][t + 1][axis]))
    return abs(cand_val - ref) > 1.8


def refine_rigid_round(cand_fit: dict, resolved_assets: dict, targets: list[np.ndarray], ui_mask, target_score: float) -> dict:
    frames = cand_fit["renderedFrames"]
    fg_source = resolved_assets.get("fgRgba")
    key = "fgKeyframes" if fg_source is not None else "bgKeyframes"
    for t, target in enumerate(targets):
        old_score = _score(frames[t], target, ui_mask)
        if old_score >= target_score:
            continue
        h, w = target.shape[:2]
        bg = cv2.resize(resolved_assets["bgRgb"], (w, h), interpolation=cv2.INTER_AREA)
        fg = None if fg_source is None else cv2.resize(fg_source, (w, h), interpolation=cv2.INTER_AREA)
        base, best_frame, best_score = dict(cand_fit[key][t]), frames[t], old_score
        for axis, step in _RIGID_STEPS:
            if axis not in base:
                continue
            for sign in (-1.0, 1.0):
                cand_val = base[axis] + sign * step
                if _has_neighbor_spike(cand_fit, key, t, axis, cand_val, len(targets)):
                    continue
                trial = {**base, axis: cand_val}
                if fg is not None:
                    frame = render_rigid_frame(bg, fg, cand_fit["bgKeyframes"][t], trial)
                else:
                    frame = render_rigid_frame(bg, None, trial, None)
                score = _score(frame, target, ui_mask)
                if score > best_score:
                    base, best_frame, best_score = trial, frame, score
        if best_score > old_score:
            cand_fit[key][t] = base
            frames[t] = best_frame
    return cand_fit

def refine_puppet_round(cand_fit: dict, resolved_assets: dict, targets: list[np.ndarray], ui_mask, target_score: float) -> dict:
    frames = cand_fit["renderedFrames"]
    scores = [_score(f, t, ui_mask) for f, t in zip(frames, targets)]
    verts = np.asarray(cand_fit["restVerts"], dtype=np.float32)
    faces = np.asarray(cand_fit["faces"])
    weights = np.asarray(cand_fit["weights"], dtype=np.float32)
    rest_pins = np.asarray(cand_fit["restPins"], dtype=np.float32)
    for t in np.argsort(scores)[:_PUPPET_WORST]:
        t = int(t)
        if scores[t] >= target_score:
            continue
        h, w = targets[t].shape[:2]
        bg = cv2.resize(resolved_assets["bgRgb"], (w, h), interpolation=cv2.INTER_AREA)
        fg = cv2.resize(resolved_assets["fgRgba"], (w, h), interpolation=cv2.INTER_AREA)
        raw_pins = cand_fit["pinTracks"][t]
        if len(raw_pins) and isinstance(raw_pins[0], dict):
            pins = np.array([[p["x"], p["y"]] for p in raw_pins], dtype=np.float64, copy=True)
        else:
            pins = np.array(raw_pins, dtype=np.float64, copy=True).reshape(-1, 2)
        best_frame, best_score = frames[t], scores[t]
        # Only the pins whose neighborhood mismatch is largest can move the
        # score on high-resolution frames; static pins would just burn raster
        # passes, so refine the four hottest ones.
        diff = np.abs(frames[t].astype(np.int16) - targets[t].astype(np.int16)).mean(axis=2)
        radius = max(12, min(h, w) // 12)
        pin_errors = []
        for k, (px, py) in enumerate(pins):
            x0, y0 = max(0, int(px) - radius), max(0, int(py) - radius)
            x1, y1 = min(w, int(px) + radius + 1), min(h, int(py) + radius + 1)
            window = diff[y0:y1, x0:x1]
            if window.size:
                pin_errors.append((float(window.mean()), k))
        pin_errors.sort(key=lambda item: item[0], reverse=True)
        for _, k in pin_errors[:4]:
            for dx, dy in _PUPPET_STEPS:
                trial = pins.copy()
                trial[k] += (dx, dy)
                if len(targets) >= 5:
                    if t == 0:
                        ref_x = float(cand_fit["pinTracks"][1][k]["x"])
                        ref_y = float(cand_fit["pinTracks"][1][k]["y"])
                    elif t == len(targets) - 1:
                        ref_x = float(cand_fit["pinTracks"][len(targets) - 2][k]["x"])
                        ref_y = float(cand_fit["pinTracks"][len(targets) - 2][k]["y"])
                    else:
                        prev_p = cand_fit["pinTracks"][t - 1][k]
                        next_p = cand_fit["pinTracks"][t + 1][k]
                        ref_x = 0.5 * (float(prev_p["x"]) + float(next_p["x"]))
                        ref_y = 0.5 * (float(prev_p["y"]) + float(next_p["y"]))
                    if np.hypot(trial[k, 0] - ref_x, trial[k, 1] - ref_y) > 2.0:
                        continue
                deformed = verts + weights @ (trial - rest_pins)
                if min_signed_area_ratio(verts, deformed, faces) < _MIN_AREA_RATIO:
                    continue
                frame = render_puppet_frame(fg, bg, verts, faces, weights, trial, rest_pins)
                score = _score(frame, targets[t], ui_mask)
                if score > best_score:
                    pins, best_frame, best_score = trial, frame, score
        if best_score > scores[t]:
            cand_fit["pinTracks"][t] = [{"x": float(x), "y": float(y)} for x, y in pins]
            frames[t] = best_frame
            mesh_pins = cand_fit["meshPayload"]["pinAnimation"]["pins"]
            for k in range(len(pins)):
                mesh_pins[k]["keys"][t] = {
                    "frame": int(t),
                    "x": float(pins[k, 0]),
                    "y": float(pins[k, 1]),
                    "rotation": 0.0,
                    "scale": 1.0,
                    "interpolation": "linear",
                }
    return cand_fit

def _layer_area(layer) -> float:
    points = layer.get("points") or layer.get("polygon") or []
    if len(points) < 3:
        return 0.0
    pts = np.asarray(points, dtype=np.float32).reshape(-1, 2)
    span = pts.max(axis=0) - pts.min(axis=0)
    return float(max(0.0, float(span[0])) * max(0.0, float(span[1])))


def _layer_keyframe(layer, index):
    try:
        return _keyframe(layer, index)
    except (KeyError, IndexError, TypeError):
        return None


def _scale_web_spec(spec: dict, scale: float) -> dict:
    """Copy the scene with the geometry the OpenCV preview draws scaled down."""
    preview = copy.deepcopy(spec)
    for layer in preview.get("layers") or []:
        points = layer.get("points") or layer.get("polygon")
        if points:
            layer["points" if layer.get("points") else "polygon"] = (
                np.asarray(points, dtype=np.float64).reshape(-1, 2) * scale).tolist()
        for axis in ("cx", "cy"):
            if layer.get(axis) is not None:
                layer[axis] = float(layer[axis]) * scale
        for kf in layer.get("keyframes") or layer.get("keys") or []:
            for axis in ("dx", "dy"):
                if axis in kf:
                    kf[axis] = float(kf[axis]) * scale
    for glow in preview.get("glows") or []:
        for axis in ("x", "y", "radius"):
            if glow.get(axis) is not None:
                glow[axis] = float(glow[axis]) * scale
        for kf in glow.get("keyframes") or []:
            for axis in ("dx", "dy"):
                if axis in kf:
                    kf[axis] = float(kf[axis]) * scale
    return preview


def _apply_web_preview(preview: dict, spec: dict, t: int, scale: float) -> None:
    """Write the preview-scale edits back to the full-resolution scene spec."""
    inverse = 1.0 / scale
    for name in ("bgTop", "bgBottom"):
        if preview.get(name) is not None:
            spec[name] = preview[name]
    for layer, preview_layer in zip(spec.get("layers") or [], preview.get("layers") or []):
        for axis in ("alpha", "color"):
            if axis in preview_layer:
                layer[axis] = preview_layer[axis]
        src, dst = _layer_keyframe(preview_layer, t), _layer_keyframe(layer, t)
        if src is None or dst is None:
            continue
        for axis in ("dx", "dy"):
            if axis in src:
                dst[axis] = float(src[axis]) * inverse
        for axis in ("rot", "scale"):
            if axis in src:
                dst[axis] = float(src[axis])


def _preview_score(preview: dict, t: int, pw: int, ph: int, target, mask) -> float:
    frame = preview_webscene_frame(preview, t, pw, ph)
    if frame.shape[1] != pw or frame.shape[0] != ph:
        frame = cv2.resize(frame, (pw, ph), interpolation=cv2.INTER_AREA)
    return _score(frame, target, mask)


def _try_move(preview, t, pw, ph, target, mask, holder, key, change, best):
    base = holder[key]
    best_val = base
    for sign in (-1.0, 1.0):
        holder[key] = change(base, sign)
        score = _preview_score(preview, t, pw, ph, target, mask)
        if score > best:
            best = score
            best_val = holder[key]
    holder[key] = best_val
    return best


def _try_group_move(preview, t, pw, ph, target, mask, holders, axis, delta, best):
    saved = [(holder, holder[axis]) for holder in holders]
    for holder, _ in saved:
        holder[axis] = holder[axis] + delta
    score = _preview_score(preview, t, pw, ph, target, mask)
    if score > best:
        return score
    for holder, value in saved:
        holder[axis] = value
    return best


def refine_webscene_round(cand_fit: dict, targets: list[np.ndarray], ui_mask, fps: float, target_score: float) -> dict:
    if not targets:
        return cand_fit
    spec, frames = cand_fit["sceneSpec"], cand_fit["renderedFrames"]
    h, w = targets[0].shape[:2]
    layers = spec.get("layers") or []
    scores = [_score(frame, target, ui_mask) for frame, target in zip(frames, targets)]
    # Full-resolution search of 18 frames x 28 layers x 14 steps is what made
    # this take minutes. Search a 160 px preview of only the four worst frames,
    # then rerender the winning spec once at full resolution.
    scale_p = min(1.0, _WEB_PREVIEW / max(w, h))
    pw, ph = max(1, int(round(w * scale_p))), max(1, int(round(h * scale_p)))
    # Keep translations at half a preview pixel or more: smaller steps vanish
    # in the preview's integer rasterization.
    steps = [(axis, max(step * scale_p, 0.5) if axis in ("dx", "dy") else step) for axis, step in _WEB_STEPS]
    mask_small = ui_mask
    if ui_mask is not None and (pw, ph) != (w, h):
        mask_small = cv2.resize(np.asarray(ui_mask, dtype=np.float32), (pw, ph), interpolation=cv2.INTER_NEAREST)
    worst = [int(index) for index in np.argsort(scores)[:_WEB_WORST] if int(index) < len(frames)]
    for t in worst:
        if scores[t] >= target_score:
            continue
        target = targets[t]
        target_small = target if (pw, ph) == (w, h) else cv2.resize(target, (pw, ph), interpolation=cv2.INTER_AREA)
        preview = _scale_web_spec(spec, scale_p)
        base_score = best_score = _preview_score(preview, t, pw, ph, target_small, mask_small)
        if not layers:
            for name in ("bgTop", "bgBottom"):
                if preview.get(name) is None:
                    continue
                for sign in (-1.0, 1.0):
                    best_score = _try_move(preview, t, pw, ph, target_small, mask_small, preview, name,
                                           lambda old, sign: _shift_color(old, sign * _WEB_COLOR_STEP), best_score)
        else:
            # Group move: every layer shifts/rotates/scales together, so a
            # whole-scene correction costs 12 previews instead of 28x that.
            for axis, step in steps:
                holders = [kf for kf in (_layer_keyframe(layer, t) for layer in layers)
                           if kf is not None and axis in kf]
                for sign in (-1.0, 1.0):
                    if holders:
                        best_score = _try_group_move(preview, t, pw, ph, target_small, mask_small,
                                                     holders, axis, sign * step, best_score)
            # Then micro-adjust only the four layers covering the most area.
            for layer in sorted(layers, key=_layer_area, reverse=True)[:_WEB_LAYER_WORST]:
                kf = _layer_keyframe(layer, t)
                for axis, step in steps:
                    if kf is None or axis not in kf:
                        continue
                    for sign in (-1.0, 1.0):
                        best_score = _try_move(preview, t, pw, ph, target_small, mask_small, kf, axis,
                                               lambda old, sign, step=step: old + sign * step, best_score)
                if "alpha" in layer:
                    for sign in (-1.0, 1.0):
                        best_score = _try_move(preview, t, pw, ph, target_small, mask_small, layer, "alpha",
                                               lambda old, sign: float(np.clip(old + sign * _WEB_ALPHA_STEP, 0.0, 1.0)),
                                               best_score)
                if layer.get("color") is not None:
                    for sign in (-1.0, 1.0):
                        best_score = _try_move(preview, t, pw, ph, target_small, mask_small, layer, "color",
                                               lambda old, sign: _shift_color(old, sign * _WEB_COLOR_STEP), best_score)
        if best_score > base_score:
            _apply_web_preview(preview, spec, t, scale_p)
    html = build_webscene_html(spec, w, h)
    cand_fit["renderedFrames"] = render_webscene_frames(html, w, h, fps, len(targets))
    cand_fit["webScene"] = {"html": html, "width": int(w), "height": int(h)}
    return cand_fit
