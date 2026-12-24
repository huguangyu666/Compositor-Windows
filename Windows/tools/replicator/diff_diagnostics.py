"""Diagnostics for beat-frame diffs plus a headless web-scene preview.

Kept dependency-light (pathlib / cv2 / numpy) so the replicator loop can score
frames and search parameters without the full rendering stack.
"""

from pathlib import Path

import cv2
import numpy as np

from Windows.tools.replicator.assets_closed_loop import composite_score


def _fit(frame: np.ndarray, width: int, height: int) -> np.ndarray:
    """Resize ``frame`` to (width, height) only when the shape differs."""
    if frame.shape[1] == width and frame.shape[0] == height:
        return frame
    return cv2.resize(frame, (width, height), interpolation=cv2.INTER_AREA)


def _diff(rendered: np.ndarray, target: np.ndarray, ui_mask=None):
    """Return (error map, inferno RGB heatmap, mean absolute error)."""
    height, width = target.shape[:2]
    rendered = _fit(rendered, width, height)
    error = np.abs(rendered.astype(np.float32) - target.astype(np.float32)).mean(axis=2)
    if ui_mask is not None:
        mask = _fit(ui_mask, width, height)
        if mask.ndim == 3:
            mask = mask[..., 0]
        error[mask > 0] = 0.0
    gray = np.clip(error / (float(error.max()) or 1.0) * 255.0, 0, 255).astype(np.uint8)
    heatmap = cv2.cvtColor(cv2.applyColorMap(gray, cv2.COLORMAP_INFERNO), cv2.COLOR_BGR2RGB)
    return error, heatmap, float(error.mean())


def _top_region(error: np.ndarray) -> tuple:
    """Largest-mean-error quadrant as a pixel box."""
    height, width = error.shape
    mid_x, mid_y = width // 2, height // 2
    boxes = [
        (0, 0, mid_x, mid_y),
        (mid_x, 0, width, mid_y),
        (0, mid_y, mid_x, height),
        (mid_x, mid_y, width, height),
    ]
    means = [error[y0:y1, x0:x1].mean() if y1 > y0 and x1 > x0 else 0.0
             for x0, y0, x1, y1 in boxes]
    return boxes[int(np.argmax(means))]


def diagnose_beat_frames(rendered_frames: list[np.ndarray],
                         target_frames: list[np.ndarray],
                         ui_mask: np.ndarray | None = None) -> dict:
    """Score every beat frame and profile the worst one."""
    scores = []
    for rendered, target in zip(rendered_frames, target_frames):
        aligned = _fit(rendered, target.shape[1], target.shape[0])
        scores.append(float(composite_score(aligned, target, ui_mask)["score"]))
    if not scores:
        raise ValueError("diagnose_beat_frames requires at least one frame pair")

    worst = int(np.argmin(scores))
    error, heatmap, mean_abs = _diff(rendered_frames[worst], target_frames[worst], ui_mask)
    return {
        "scores": scores,
        "meanScore": float(np.mean(scores)),
        "minScore": float(min(scores)),
        "worstFrameIndex": worst,
        "meanAbsError": mean_abs,
        "topErrorRegion": _top_region(error),
        "worstDiffHeatmap": heatmap,
    }


def save_diff_heatmap(rendered_rgb: np.ndarray, target_rgb: np.ndarray,
                      out_path: str | Path, ui_mask: np.ndarray | None = None) -> Path:
    """Write a target | rendered | diff strip and return its path."""
    height, width = target_rgb.shape[:2]
    rendered = _fit(rendered_rgb, width, height)
    _, heatmap, _ = _diff(rendered, target_rgb, ui_mask)
    strip = np.hstack([target_rgb[..., :3], rendered[..., :3], heatmap]).astype(np.uint8)
    out = Path(out_path)
    out.parent.mkdir(parents=True, exist_ok=True)
    from PIL import Image
    Image.fromarray(strip).save(out)
    return out


def _rgb(value, default: tuple = (0, 0, 0)) -> tuple:
    """Parse ``#rgb`` / ``#rrggbb`` / sequence into an RGB tuple."""
    if isinstance(value, str):
        text = value.lstrip("#")
        if len(text) == 3:
            text = "".join(ch * 2 for ch in text)
        try:
            return tuple(int(text[i:i + 2], 16) for i in (0, 2, 4))
        except (ValueError, IndexError):
            return default
    return tuple(int(c) for c in value)[:3]


def _interp(keyframes, frame_idx: int) -> dict:
    """Linear interpolation of (dx, dy, scale, rot) across keyframes."""
    base = {"dx": 0.0, "dy": 0.0, "scale": 1.0, "rot": 0.0}
    keys = sorted(keyframes or [], key=lambda k: float(k.get("frame", 0.0)))
    if not keys:
        return base
    at = [float(k.get("frame", 0.0)) for k in keys]
    if frame_idx <= at[0]:
        return {**base, **keys[0]}
    if frame_idx >= at[-1]:
        return {**base, **keys[-1]}
    for index, (start, end) in enumerate(zip(at, at[1:])):
        if start <= frame_idx <= end:
            mix = 0.0 if end == start else (frame_idx - start) / (end - start)
            return {field: float(keys[index].get(field, default)) * (1 - mix)
                    + float(keys[index + 1].get(field, default)) * mix
                    for field, default in base.items()}
    return base


def _draw_polygon(canvas: np.ndarray, layer: dict, frame_idx: int) -> None:
    points = np.asarray(layer.get("points") or layer.get("polygon") or [], dtype=np.float32)
    if points.ndim != 2 or points.shape[0] < 3:
        return
    state = _interp(layer.get("keyframes"), frame_idx)
    scale, rot = float(state["scale"]), float(state["rot"])
    center = np.array((float(layer.get("cx", points[:, 0].mean())),
                       float(layer.get("cy", points[:, 1].mean()))), dtype=np.float32)
    matrix = np.array([[np.cos(rot), -np.sin(rot)], [np.sin(rot), np.cos(rot)]], dtype=np.float32) * scale
    moved = (points - center) @ matrix.T + center + np.array([state["dx"], state["dy"]], dtype=np.float32)
    cv2.fillPoly(canvas, [np.round(moved).astype(np.int32)],
                 _rgb(layer.get("color") or layer.get("fill") or "#ffffff"), lineType=cv2.LINE_AA)


def _draw_glow(canvas: np.ndarray, glow: dict, frame_idx: int) -> None:
    state = _interp(glow.get("keyframes"), frame_idx)
    radius = int(round(float(glow.get("radius", 64))))
    if radius <= 0:
        return
    cx = int(round(float(glow.get("x", canvas.shape[1] / 2)) + float(state["dx"])))
    cy = int(round(float(glow.get("y", canvas.shape[0] / 2)) + float(state["dy"])))
    yy, xx = np.mgrid[-radius:radius + 1, -radius:radius + 1]
    falloff = np.clip(1.0 - np.sqrt(xx ** 2 + yy ** 2) / radius, 0.0, 1.0) ** 2
    patch = falloff[..., None] * np.asarray(_rgb(glow.get("color") or "#ffffff"), dtype=np.float32)
    patch *= float(glow.get("alpha", state.get("alpha", 1.0)))
    x0, y0 = max(cx - radius, 0), max(cy - radius, 0)
    x1 = min(cx + radius + 1, canvas.shape[1])
    y1 = min(cy + radius + 1, canvas.shape[0])
    if x1 <= x0 or y1 <= y0:
        return
    sub = patch[y0 - (cy - radius):y1 - (cy - radius), x0 - (cx - radius):x1 - (cx - radius)]
    canvas[y0:y1, x0:x1] = np.clip(canvas[y0:y1, x0:x1].astype(np.float32) + sub, 0, 255).astype(np.uint8)


def preview_webscene_frame(scene_spec: dict, frame_idx: int, width: int, height: int) -> np.ndarray:
    """Approximate a web scene frame with OpenCV drawing only."""
    top = np.asarray(_rgb(scene_spec.get("bgTop", "#000000")), dtype=np.float32)
    bottom = np.asarray(_rgb(scene_spec.get("bgBottom", "#ffffff")), dtype=np.float32)
    ramp = np.linspace(0.0, 1.0, max(height, 1), dtype=np.float32)[:, None, None]
    canvas = np.repeat(top[None, None, :] * (1 - ramp) + bottom[None, None, :] * ramp, width, axis=1)
    canvas = np.clip(canvas, 0, 255).astype(np.uint8)

    glows = list(scene_spec.get("glows") or [])
    for glow in glows:
        if not glow.get("above"):
            _draw_glow(canvas, glow, frame_idx)
    for layer in scene_spec.get("layers") or []:
        _draw_polygon(canvas, layer, frame_idx)
    for glow in glows:
        if glow.get("above"):
            _draw_glow(canvas, glow, frame_idx)
    return canvas
