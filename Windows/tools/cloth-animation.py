"""Optional local maker backend. Playback is native and does not run this script.

Reuses Puppet Lab's libigl ARAP/SLIM (MPL-2.0), Triangle (separate license),
OpenCV (Apache-2.0), SciPy/NumPy (BSD-3-Clause), Pillow (HPND), and LaMa
(Apache-2.0). Algorithm attribution remains in prototypes/puppet/cape/cloth.py.
"""
import base64
import json
from pathlib import Path
import sys
import time

import cv2
import numpy as np
from PIL import Image


def continuous_mask(mask, minimum_area=20):
    """Reuse collab_api's single-material gate and tiny raster-speck cleanup."""
    _, labels, stats, _ = cv2.connectedComponentsWithStats((mask > 127).astype(np.uint8))
    if np.count_nonzero(stats[1:, cv2.CC_STAT_AREA] >= minimum_area) != 1:
        raise ValueError("Select one continuous cloth region. Erase detached islands or repair a broken connection.")
    return np.where(labels == 1 + np.argmax(stats[1:, cv2.CC_STAT_AREA]), mask, 0).astype(np.uint8)


def main():
    folder, puppet = map(Path, sys.argv[1:3])
    sys.path.insert(0, str(puppet / "studio"))
    sys.path.insert(0, str(puppet / "cape"))
    from cloth import build_cloth_motion

    request = json.loads((folder / "input.json").read_text(encoding="utf-8"))
    with Image.open(folder / "source.png") as image:
        source = np.array(image.convert("RGBA"))
    with Image.open(folder / "mask.png") as image:
        mask = np.array(image.convert("L"))
    height, width = mask.shape
    if source.shape[:2] != mask.shape or np.count_nonzero(mask > 127) < 20:
        raise ValueError("Select one continuous cloth region before generating motion.")
    mask = continuous_mask(mask)
    point = np.asarray(request["attachment"], dtype=float)
    if point.shape != (2,) or not np.isfinite(point).all() or not (0 <= point[0] < width and 0 <= point[1] < height):
        raise ValueError("Place the attachment inside the cloth selection.")
    if mask[min(height - 1, round(point[1])), min(width - 1, round(point[0]))] < 128:
        raise ValueError("The attachment must be supported by selected cloth pixels.")

    # Infer geometry at the existing prototype's working resolution, retain source texture pixels.
    scale = min(1., 960. / max(width, height))
    work_width, work_height = max(2, round(width * scale)), max(2, round(height * scale))
    working = cv2.resize(mask, (work_width, work_height), interpolation=cv2.INTER_AREA)
    if scale < 1:
        working = continuous_mask(working, max(1, round(20 * scale * scale)))
    factors = np.array([width / work_width, height / work_height])
    start = time.perf_counter()
    rig = build_cloth_motion(working, count=32, temporal_smoothing_seconds=.05,
                            attachment=point / factors, pin_radius=float(request["radius"]) / max(factors),
                            amplitude_px=min(working.shape) * .022 * float(request["strength"]))
    solve_seconds = time.perf_counter() - start
    vertices = np.asarray(rig["vertices"], dtype=np.float32) * factors
    poses = np.asarray(rig["poses"], dtype=np.float32) * factors
    if len(vertices) > 8192:
        raise ValueError("This selection produces too many mesh vertices. Remove small islands or simplify its boundary.")
    poses[0] = vertices
    clip = {"width": width, "height": height, "cycleSeconds": float(request["period"]),
            "vertices": vertices.astype(np.float32).ravel().tolist(),
            "triangles": np.asarray(rig["triangles"]).ravel().tolist(),
            "pinnedVertices": rig["fixed_vertices"], "poseCount": len(poses),
            "poses": base64.b64encode(poses.astype("<f4").tobytes()).decode("ascii")}
    start = time.perf_counter()
    foreground = source.copy()
    foreground[..., 3] = np.rint(source[..., 3].astype(float) * mask / 255).astype(np.uint8)
    background = source.copy()
    if source[..., 3].min() < 250:
        background[..., 3] = np.rint(source[..., 3].astype(float) * (1 - mask / 255.)).astype(np.uint8)
    else:
        from vision import _inpaint_rgb
        predicted = _inpaint_rgb(source[..., :3], mask)
        background[mask > 0, :3] = predicted[mask > 0]
    Image.fromarray(foreground).save(folder / "foreground.png")
    Image.fromarray(background).save(folder / "background.png")
    (folder / "clip.json").write_text(json.dumps(clip, separators=(",", ":")), encoding="utf-8")
    (folder / "result.json").write_text(json.dumps({"solveSeconds": solve_seconds,
        "preparationSeconds": time.perf_counter() - start, "quality": rig["quality"]}), encoding="utf-8")


if __name__ == "__main__":
    main()
