from __future__ import annotations

import base64
import json
import math
import os
import uuid
from pathlib import Path
from typing import Any

import numpy as np
from PIL import Image

MAX_MANIFEST_BYTES = 4 * 1024 * 1024
MAX_HTML_BYTES = 262_144
MIN_TRIANGLE_AREA_RATIO = 0.20


def _new_id() -> str:
    return str(uuid.uuid4()).upper()


def _rgba(value: Any) -> Image.Image:
    if isinstance(value, Image.Image):
        return value.convert("RGBA")
    if isinstance(value, (str, Path)):
        with Image.open(value) as image:
            return image.convert("RGBA")
    array = np.asarray(value)
    if array.dtype != np.uint8:
        if np.issubdtype(array.dtype, np.floating) and array.max(initial=0) <= 1:
            array = array * 255
        array = np.clip(array, 0, 255).astype(np.uint8)
    if array.ndim == 2:
        array = np.repeat(array[..., None], 3, axis=2)
    if array.shape[-1] == 3:
        array = np.dstack([array, np.full(array.shape[:2], 255, np.uint8)])
    if array.shape[-1] != 4:
        raise ValueError("expected an RGBA image")
    return Image.fromarray(array, "RGBA")


def _add_layer(root: Path, layers: list[dict], name: str, image: Any,
               width: int, height: int, **extra: Any) -> str:
    layer_id = _new_id()
    _rgba(image).save(root / "images" / f"{layer_id}.png", format="PNG")
    layer = {
        "id": layer_id,
        "name": name,
        "imageFile": f"{layer_id}.png",
        "isVisible": True,
        "isGroup": False,
        "opacity": 1.0,
        "blendMode": "Normal",
        "transform": {
            "origin": [0, 0],
            "size": [int(width), int(height)],
            "rotation": 0,
            "flipX": False,
            "flipY": False,
            "sampling": "High quality",
        },
    }
    layer.update(extra)
    layers.append(layer)
    return layer_id


def _first(beat: dict, *keys: str) -> Any:
    for key in keys:
        if beat.get(key) is not None:
            return beat[key]
    raise ValueError(f"missing image field: {keys[0]}")


def _value(mapping: Any, key: str) -> Any:
    if isinstance(mapping, dict) and mapping.get(key) is not None:
        return mapping[key]
    return None


def _beat_range(beat: dict, total_frames: int) -> tuple[int, int]:
    if "start" in beat or "end" in beat:
        start = int(beat.get("start", 0))
        end = int(beat.get("end", total_frames - 1))
        return start, min(int(total_frames), end + 1)
    return int(beat.get("inFrame", 0)), int(beat.get("outFrame", total_frames))


def _scale_value(item: dict, beat: dict, axis: str) -> float:
    key = "scaleX" if axis == "x" else "scaleY"
    for source in (item, beat):
        if source.get(key) is not None:
            return float(source[key])
        if source.get("scale") is not None:
            return float(source["scale"])
    return 1.0


def _rigid_track(layer_id: str, beat: dict, start: int, end: int,
                 width: int, height: int, keyframes: Any = None) -> dict:
    entries = keyframes if keyframes is not None else beat.get("keyframes")
    if not entries:
        entries = [{"frame": 0}, {"frame": max(0, end - start - 1)}]
    values = {name: [] for name in ("positionX", "positionY", "scaleX", "scaleY", "rotation")}
    last_frame: int | None = None
    for item in entries:
        if not isinstance(item, dict):
            raise ValueError("keyframe must be an object")
        frame = int(start + float(item.get("frame", 0)))
        frame = max(start, min(end, frame))
        if last_frame is not None and frame <= last_frame:
            frame = last_frame + 1 if last_frame < end else last_frame
        last_frame = frame
        dx = float(item.get("dx", beat.get("dx", 0.0)))
        dy = float(item.get("dy", beat.get("dy", 0.0)))
        rotation = item.get("rotationDeg")
        if rotation is None:
            rotation = item.get("rotation")
        if rotation is None:
            rotation = beat.get("rotationDeg")
        if rotation is None:
            rotation = beat.get("rotation", 0.0)
        values["positionX"].append({"frame": frame, "value": width / 2.0 + dx})
        values["positionY"].append({"frame": frame, "value": height / 2.0 + dy})
        values["scaleX"].append({"frame": frame, "value": _scale_value(item, beat, "x")})
        values["scaleY"].append({"frame": frame, "value": _scale_value(item, beat, "y")})
        values["rotation"].append({"frame": frame, "value": float(rotation)})
    return {"layerID": layer_id, "inFrame": start, "outFrame": end, **values}


def export_comp_package(out_comp_dir: str | Path, width: int, height: int, fps: float,
                        total_frames: int, beat_results: list[dict]) -> Path:
    root = Path(out_comp_dir)
    (root / "images").mkdir(parents=True, exist_ok=True)
    layers: list[dict] = []
    tracks: list[dict] = []
    version = 12

    for beat in beat_results:
        start, end = _beat_range(beat, total_frames)
        if not 0 <= start < end <= total_frames:
            raise ValueError("track frame range is invalid")
        assets = beat.get("assets")
        fit = beat.get("fit")
        assets = assets if isinstance(assets, dict) else {}
        fit = fit if isinstance(fit, dict) else {}
        route = beat.get("route")
        web_scene = _value(fit, "webScene")
        if web_scene is None:
            web_scene = beat.get("webScene")
        mesh_payload = _value(fit, "meshPayload")
        if mesh_payload is None:
            mesh_payload = beat.get("meshPayload")
        keyframes = fit.get("fgKeyframes") or fit.get("bgKeyframes")
        if keyframes is None:
            keyframes = beat.get("keyframes")
        bg_rgba = assets.get("bgRgb")
        fg_rgba = assets.get("fgRgba")
        if fg_rgba is None:
            fg_rgba = beat.get("fgRgba") if beat.get("fgRgba") is not None else beat.get("foreground")
        rendered_frames = fit.get("renderedFrames")

        if route == "graphic" and web_scene:
            html = web_scene.get("html") if isinstance(web_scene, dict) else str(web_scene)
            if isinstance(rendered_frames, (list, tuple)) and rendered_frames:
                poster = rendered_frames[0]
            else:
                poster = _first(beat, "poster", "firstFrame", "renderedFrame", "frame", "rgba", "image")
            layer_id = _add_layer(root, layers, f"Graphic {len(layers) + 1}", poster, width, height,
                                  webScene={"html": html, "width": int(width), "height": int(height)})
            tracks.append({"layerID": layer_id, "inFrame": start, "outFrame": end})
            version = max(version, 16)
        elif route == "deformable" and mesh_payload is not None and fg_rgba is not None:
            if bg_rgba is None:
                bg_rgba = _first(beat, "bgRgba", "baseRgba", "background", "rgba", "image")
            _add_layer(root, layers, f"Base {len(layers) + 1}", bg_rgba, width, height)
            layer_id = _add_layer(root, layers, f"Deform {len(layers) + 1}", fg_rgba, width, height)
            track = {"layerID": layer_id, "inFrame": start, "outFrame": end,
                     "mesh": mesh_payload}
            version = max(version, 19)
            tracks.append(track)
        else:
            if bg_rgba is None:
                bg_rgba = _first(beat, "rgba", "bgRgba", "baseRgba", "background", "image")
            bg_keyframes = fit.get("bgKeyframes") or keyframes
            fg_keyframes = fit.get("fgKeyframes") or keyframes
            layer_id = _add_layer(root, layers, f"Layer {len(layers) + 1}", bg_rgba, width, height)
            tracks.append(_rigid_track(layer_id, beat, start, end, width, height, bg_keyframes))
            if fg_rgba is not None:
                fg_id = _add_layer(root, layers, f"Foreground {len(layers) + 1}", fg_rgba, width, height)
                tracks.append(_rigid_track(fg_id, beat, start, end, width, height, fg_keyframes))

    if not layers:
        raise ValueError("no layers were exported")
    manifest = {
        "format": "com.compositor.project",
        "version": version,
        "colorSpace": "sRGB",
        "resolution": 72,
        "documentID": _new_id(),
        "width": int(width),
        "height": int(height),
        "activeLayerID": layers[0]["id"],
        "layers": layers,
        "timeline": {
            "durationFrames": int(total_frames),
            "framesPerSecond": int(max(1, min(120, round(fps)))),
            "loop": True,
            "tracks": tracks,
        },
    }
    data = json.dumps(manifest, ensure_ascii=False, indent=2).encode("utf-8")
    if len(data) > MAX_MANIFEST_BYTES:
        data = json.dumps(manifest, ensure_ascii=False, separators=(",", ":")).encode("utf-8")
    if len(data) > MAX_MANIFEST_BYTES:
        raise ValueError("manifest exceeds 4 MiB")
    target = root / "manifest.json"
    temporary = root / ".manifest.json.tmp"
    temporary.write_bytes(data)
    os.replace(temporary, target)
    return root


def _point(value: Any) -> tuple[float, float]:
    if isinstance(value, dict):
        return float(value["x"]), float(value["y"])
    return float(value[0]), float(value[1])


def _points(values: Any) -> np.ndarray:
    if not isinstance(values, (list, tuple)) or not values:
        raise ValueError("mesh pins are invalid")
    try:
        points = np.asarray([_point(item) for item in values], dtype=np.float64)
    except (KeyError, IndexError, TypeError, ValueError) as exc:
        raise ValueError("mesh pins are invalid") from exc
    if points.ndim != 2 or points.shape[1] != 2:
        raise ValueError("mesh pins must have shape (K, 2)")
    return points


def _signed_area(a: tuple[float, float], b: tuple[float, float], c: tuple[float, float]) -> float:
    return ((b[0] - a[0]) * (c[1] - a[1]) - (b[1] - a[1]) * (c[0] - a[0])) / 2.0


def min_signed_area_ratio(animation: dict) -> float:
    pins = animation.get("pins") or []
    triangles = animation.get("triangles")
    if not triangles:
        triangles = [[0, index, index + 1] for index in range(1, len(pins) - 1)]
    if not triangles:
        return 1.0
    rest = [_point(pin) for pin in pins]
    poses = animation.get("poses") or animation.get("frames")
    if poses:
        poses = [pose.get("pins", pose) if isinstance(pose, dict) else pose for pose in poses]
    else:
        frames = [pin.get("frames") or pin.get("poses") for pin in pins if isinstance(pin, dict)]
        if frames and all(frame and len(frame) == len(frames[0]) for frame in frames):
            poses = [[frames[i][j] for i in range(len(frames))] for j in range(len(frames[0]))]
        else:
            poses = [rest, rest]
    minimum = 1.0
    for pose in poses:
        points = [_point(point) for point in pose]
        if len(points) != len(rest):
            raise ValueError("mesh pose has the wrong pin count")
        for triangle in triangles:
            a, b, c = (int(index) for index in triangle)
            base_area = abs(_signed_area(rest[a], rest[b], rest[c]))
            if base_area > 1e-9:
                minimum = min(minimum, _signed_area(points[a], points[b], points[c]) / base_area)
    return minimum


def _check_web_scene(scene: Any) -> None:
    if not isinstance(scene, dict) or not isinstance(scene.get("html"), str):
        raise ValueError("webScene requires HTML")
    html = scene["html"]
    if len(html.encode("utf-8")) > MAX_HTML_BYTES or "window.renderFrame" not in html:
        raise ValueError("webScene HTML is invalid")


def _puppet_area_ratio(vertices: np.ndarray, deformed: np.ndarray, faces: np.ndarray) -> float:
    try:
        from Windows.tools.replicator.puppet_fitter import min_signed_area_ratio as ratio_function
    except ImportError:
        try:
            from .puppet_fitter import min_signed_area_ratio as ratio_function
        except ImportError:
            from puppet_fitter import min_signed_area_ratio as ratio_function
    return float(ratio_function(vertices, deformed, faces))


def _check_mesh(mesh: Any) -> float:
    if not isinstance(mesh, dict):
        raise ValueError("mesh must be an object")
    pose_count = mesh.get("poseCount")
    if pose_count != 2 or isinstance(pose_count, bool):
        raise ValueError("poseCount must be 2")
    animation = mesh.get("pinAnimation")
    if not isinstance(animation, dict):
        raise ValueError("mesh requires pinAnimation")

    try:
        vertices = np.asarray(mesh.get("vertices"), dtype=np.float64)
    except (TypeError, ValueError) as exc:
        raise ValueError("mesh vertices are invalid") from exc
    if vertices.ndim == 1:
        if vertices.size % 2 != 0:
            raise ValueError("mesh vertices must have shape (V, 2)")
        vertices = vertices.reshape(-1, 2)
    if vertices.ndim != 2 or vertices.shape[1] != 2 or vertices.shape[0] < 3:
        raise ValueError("mesh vertices must have shape (V, 2)")
    if not np.all(np.isfinite(vertices)):
        raise ValueError("mesh vertices are invalid")

    try:
        raw_faces = np.asarray(mesh.get("triangles"), dtype=np.float64)
    except (TypeError, ValueError) as exc:
        raise ValueError("mesh triangles are invalid") from exc
    if raw_faces.ndim == 1:
        if raw_faces.size % 3 != 0:
            raise ValueError("mesh triangles must have shape (F, 3)")
        raw_faces = raw_faces.reshape(-1, 3)
    if raw_faces.ndim != 2 or raw_faces.shape[1] != 3 or raw_faces.shape[0] < 1:
        raise ValueError("mesh triangles must have shape (F, 3)")
    if not np.all(np.isfinite(raw_faces)) or not np.all(raw_faces == np.floor(raw_faces)):
        raise ValueError("mesh triangles must contain integer indices")
    faces = raw_faces.astype(np.int64)
    if faces.min() < 0 or faces.max() >= vertices.shape[0]:
        raise ValueError("mesh triangle index is out of range")

    pins = animation.get("pins")
    if not isinstance(pins, (list, tuple)) or not 1 <= len(pins) <= 32:
        raise ValueError("pin count is invalid")
    rest_pins = _points(pins)
    pin_count = rest_pins.shape[0]
    if rest_pins.shape != (pin_count, 2):
        raise ValueError("mesh pins are invalid")

    encoded_weights = animation.get("weights")
    if not isinstance(encoded_weights, str):
        raise ValueError("pin weights are invalid")
    try:
        weight_bytes = base64.b64decode(encoded_weights, validate=True)
    except Exception as exc:
        raise ValueError("pin weights are not valid base64") from exc
    if len(weight_bytes) != vertices.shape[0] * pin_count * 4:
        raise ValueError("pin weights have the wrong byte length")
    weights = np.frombuffer(weight_bytes, dtype="<f4").reshape(vertices.shape[0], pin_count)
    weights = weights.astype(np.float64)
    if not np.all(np.isfinite(weights)):
        raise ValueError("pin weights are invalid")

    poses_value = mesh.get("poses")
    if isinstance(poses_value, str):
        try:
            pose_bytes = base64.b64decode(poses_value, validate=True)
        except Exception as exc:
            raise ValueError("mesh poses are not valid base64") from exc
        if len(pose_bytes) != pose_count * vertices.shape[0] * 8:
            raise ValueError("mesh poses have the wrong byte length")

        keyed_pins = []
        for pin in pins:
            keys = pin.get("keys") if isinstance(pin, dict) else None
            keyed_pins.append(keys if isinstance(keys, (list, tuple)) else [])

        def key_point(key: Any) -> np.ndarray:
            return _point(key.get("point", key) if isinstance(key, dict) else key)

        frames = {}
        for pin_index, keys in enumerate(keyed_pins):
            for key in keys:
                if not isinstance(key, dict):
                    continue
                frame = key.get("frame")
                if isinstance(frame, bool) or not isinstance(frame, int):
                    continue
                frames.setdefault(frame, []).append((pin_index, key))
        if frames:
            poses = []
            for frame in sorted(frames):
                points = rest_pins.copy()
                for pin_index, key in frames[frame]:
                    points[pin_index] = key_point(key)
                poses.append(points)
        elif keyed_pins and all(keyed_pins) and all(
            len(keys) == len(keyed_pins[0]) for keys in keyed_pins
        ):
            poses = [
                _points([key_point(keys[index]) for keys in keyed_pins])
                for index in range(len(keyed_pins[0]))
            ]
        else:
            raise ValueError("mesh poses are invalid")
        if not poses:
            raise ValueError("mesh poses are invalid")
    else:
        poses = poses_value
        if poses is None:
            poses = animation.get("poses")
        if poses is None:
            poses = mesh.get("frames")
        if poses is None:
            poses = animation.get("frames")
        if not isinstance(poses, (list, tuple)) or len(poses) != pose_count:
            raise ValueError("mesh poses are invalid")

    minimum = 1.0
    for pose in poses:
        if isinstance(pose, dict):
            pose = pose.get("pins")
        points = pose if isinstance(pose, np.ndarray) else _points(pose)
        if points.shape != (pin_count, 2):
            raise ValueError("mesh pose has the wrong pin count")
        deformed = vertices + weights @ (points - rest_pins)
        if not np.all(np.isfinite(deformed)):
            raise ValueError("mesh deformation is invalid")
        ratio = _puppet_area_ratio(vertices, deformed, faces)
        if not math.isfinite(ratio) or ratio < MIN_TRIANGLE_AREA_RATIO:
            raise ValueError("mesh triangle area ratio is too small")
        minimum = min(minimum, ratio)
    return minimum


def validate_comp_package(comp_dir: str | Path) -> dict:
    root = Path(comp_dir)
    path = root / "manifest.json"
    if not path.is_file():
        raise ValueError("manifest.json is missing")
    manifest_bytes = path.stat().st_size
    if manifest_bytes > MAX_MANIFEST_BYTES:
        raise ValueError("manifest exceeds 4 MiB")
    try:
        manifest = json.loads(path.read_text("utf-8"))
    except Exception as exc:
        raise ValueError("manifest.json is invalid") from exc
    if manifest.get("format") != "com.compositor.project":
        raise ValueError("unsupported manifest format")

    layers = manifest.get("layers")
    if not isinstance(layers, list):
        raise ValueError("layers must be a list")
    layer_ids: set[str] = set()
    root_path = root.resolve()
    images_root = (root / "images").resolve()
    for layer in layers:
        layer_id = layer.get("id") if isinstance(layer, dict) else None
        if not isinstance(layer_id, str) or not layer_id or layer_id != layer_id.upper() or layer_id in layer_ids:
            raise ValueError("layer IDs must be unique and uppercase")
        layer_ids.add(layer_id)
        image_name = layer.get("imageFile")
        if not isinstance(image_name, str) or not image_name:
            raise ValueError("layer imageFile is missing")
        image_path = (images_root / image_name).resolve()
        if root_path not in image_path.parents or images_root not in image_path.parents:
            raise ValueError("layer image is missing")
        if not image_path.is_file():
            raise ValueError("layer image is missing")
        try:
            with Image.open(image_path) as image:
                image.verify()
            with Image.open(image_path) as image:
                image.convert("RGBA").load()
        except Exception as exc:
            raise ValueError("layer image is unreadable") from exc
        if "webScene" in layer:
            _check_web_scene(layer["webScene"])

    timeline = manifest.get("timeline")
    if not isinstance(timeline, dict):
        raise ValueError("timeline is missing")
    duration = timeline.get("durationFrames")
    if not isinstance(duration, int) or isinstance(duration, bool) or duration < 0:
        raise ValueError("durationFrames is invalid")
    tracks = timeline.get("tracks")
    if not isinstance(tracks, list):
        raise ValueError("tracks must be a list")
    used_layers: set[str] = set()
    minimum_ratio = 1.0
    for track in tracks:
        layer_id = track.get("layerID") if isinstance(track, dict) else None
        if layer_id not in layer_ids or layer_id in used_layers:
            raise ValueError("track layer is missing or duplicated")
        used_layers.add(layer_id)
        start, end = track.get("inFrame"), track.get("outFrame")
        if (not isinstance(start, int) or isinstance(start, bool) or
                not isinstance(end, int) or isinstance(end, bool) or
                not 0 <= start < end <= duration):
            raise ValueError("track frame range is invalid")
        if "webScene" in track:
            _check_web_scene(track["webScene"])
        if "mesh" in track:
            minimum_ratio = min(minimum_ratio, _check_mesh(track["mesh"]))

    return {
        "ok": True,
        "version": manifest.get("version"),
        "layerCount": len(layers),
        "trackCount": len(tracks),
        "manifestBytes": manifest_bytes,
        "minTriangleAreaRatio": minimum_ratio,
    }
