"""Native-editor adapter for the existing local Puppet Lab, without its HTTP server.

Calls studio/engine.py (libigl ARAP/SLIM, MPL-2.0; Triangle, separate license),
studio/full_body.py and vision.py. Their upstream credits and motion provenance
remain in Puppet Lab. No solver or neural-network implementation is copied here.
https://libigl.github.io/tutorial/ ; https://github.com/facebookresearch/AnimatedDrawings
"""
import base64
import json
import os
from pathlib import Path
import sys
import time

import cv2
import numpy as np
from PIL import Image, ImageOps


def validate_recipe(recipe, size):
    points = np.asarray(recipe.get('joints'), dtype=float)
    motion, arms = recipe.get('motion'), recipe.get('arms')
    speed = float(recipe.get('speed', 1.))
    if points.shape != (51,) or not np.isfinite(points).all():
        raise ValueError('Expected 17 finite [x, y, confidence] landmarks.')
    points = points.reshape(17, 3)
    if motion not in ('gesture', 'greeting', 'jump') or arms not in ('left', 'right', 'both') or motion == 'jump' and arms != 'both':
        raise ValueError('Choose a supported motion and arm setting.')
    if not np.isfinite(speed) or not .5 <= speed <= 2:
        raise ValueError('Playback speed must be between 0.5 and 2.')
    visible = points[:, 2] > 0
    if np.any((points[:, 2] < 0) | (points[:, 2] > 1)) or np.any((points[visible, :2] < 0) | (points[visible, :2] >= size)):
        raise ValueError('Landmarks must be inside the source image.')
    required = list(range(5, 17)) if motion == 'jump' else [5, 7, 9] if arms == 'left' else [6, 8, 10] if arms == 'right' else list(range(5, 11))
    if np.any(points[required, 2] < .65):
        raise ValueError('Mark the required shoulders, elbows and wrists; jumping also needs both hips, knees and ankles.')
    return points


class MotionAreaError(ValueError):
    pass


def pack_clip(rig, size, factors, recipe, offset=None):
    offset = np.zeros(2) if offset is None else np.asarray(offset, dtype=float)
    vertices = np.asarray(rig['vertices'], dtype=float) * factors - offset
    poses = np.asarray(rig['poses'], dtype=float) * factors - offset
    faces = np.asarray(rig['triangles'], dtype=np.int32)
    if vertices.ndim != 2 or vertices.shape[1] != 2 or not 3 <= len(vertices) <= 8192 or not 2 <= len(poses) <= 32:
        raise ValueError('The prepared puppet exceeds the native mesh limits.')
    if poses.shape != (len(poses), len(vertices), 2) or faces.ndim != 2 or faces.shape[1] != 3 or not 1 <= len(faces) <= 33333:
        raise ValueError('The prepared puppet has invalid topology.')
    if not np.isfinite(vertices).all() or not np.isfinite(poses).all() or faces.min() < 0 or faces.max() >= len(vertices):
        raise ValueError('The prepared puppet contains invalid coordinates or indices.')
    poses[0] = vertices
    # Match Core's exact interval check, including the cyclic last-to-first segment.
    rest_e = vertices[faces[:, 1]] - vertices[faces[:, 0]]
    rest_f = vertices[faces[:, 2]] - vertices[faces[:, 0]]
    cross = lambda a, b: a[..., 0] * b[..., 1] - a[..., 1] * b[..., 0]
    rest = cross(rest_e, rest_f)
    if np.any(np.abs(rest) < 1e-5):
        raise ValueError('The source mesh has degenerate triangles.')
    edge = poses[:, faces[:, 1]] - poses[:, faces[:, 0]]
    side = poses[:, faces[:, 2]] - poses[:, faces[:, 0]]
    de, df = np.roll(edge, -1, axis=0) - edge, np.roll(side, -1, axis=0) - side
    a, b, c = cross(de, df) / rest, (cross(de, side) + cross(edge, df)) / rest, cross(edge, side) / rest
    minimum = np.minimum(c, a + b + c)
    t = np.divide(-b, 2 * a, out=np.zeros_like(a), where=a > 0)
    minimum = np.where((a > 0) & (t > 0) & (t < 1), np.minimum(minimum, (a * t + b) * t + c), minimum)
    if minimum.min() < .2:
        raise MotionAreaError('The motion folds or excessively compresses this silhouette. Correct the joints or choose another motion.')
    fixed = np.asarray(rig['fixed_vertices'], dtype=int)
    if fixed.size and np.max(np.abs(poses[:, fixed] - vertices[fixed])) > .05:
        raise ValueError('A fixed body region moved during preparation.')
    return {'width': size[0], 'height': size[1], 'cycleSeconds': float(rig['duration']) / float(recipe.get('speed', 1.)),
            'vertices': vertices.astype(np.float32).ravel().tolist(), 'triangles': faces.ravel().tolist(),
            'pinnedVertices': fixed.tolist(), 'poseCount': len(poses),
            'poses': base64.b64encode(poses.astype('<f4').tobytes()).decode('ascii'), 'puppet': recipe}


def fit_native_motion(rig, size, factors, recipe, offset):
    # Puppet Lab accepts endpoint areas above .05; native playback requires .2
    # throughout every interval. Bound the motion range instead of relaxing that
    # contract. Report any reduction so the native preview can explain it.
    rest, poses = np.asarray(rig['vertices']), np.asarray(rig['poses'])
    for amplitude in (1., .8, .64, .512):
        candidate = dict(rig, poses=rest + (poses - rest) * amplitude)
        try:
            clip = pack_clip(candidate, size, factors, recipe, offset)
            rig['quality']['native_range'] = amplitude
            return clip
        except MotionAreaError:
            if amplitude == .512:
                raise


def main():
    folder, puppet, operation = Path(sys.argv[1]), Path(sys.argv[2]), sys.argv[3]
    os.environ['HF_HUB_OFFLINE'] = '1'
    os.environ['TRANSFORMERS_OFFLINE'] = '1'
    sys.path.insert(0, str(puppet / 'studio'))
    image = Image.open(folder / 'source.png').convert('RGBA')
    width, height = image.size
    # Match the proven studio ingestion: transparent artwork gets motion space
    # before its 960-edge working image is inferred. Map every result back to
    # the editor's unchanged, full-resolution source coordinates.
    transparent = image.getchannel('A').getextrema()[0] < 250
    padding = (max(1, round(width * .15)), max(1, round(height * .15))) if transparent else (0, 0)
    padded = ImageOps.expand(image, (*padding, *padding), fill=(0, 0, 0, 0))
    padded_size = padded.size
    padded.thumbnail((960, 960), Image.Resampling.LANCZOS)
    factors = np.array([padded_size[0] / padded.width, padded_size[1] / padded.height])
    if operation == 'detect':
        if not (puppet / 'bolt/models/yolo11s-pose.pt').is_file():
            raise ValueError('The local pose model is missing. Mark joints manually or configure Puppet Lab.')
        from vision import detect_people
        people = detect_people(padded)
        for person in people:
            points = np.asarray(person['keypoints'], dtype=float)
            points[:, :2] = points[:, :2] * factors - padding
            person['keypoints'] = points.tolist()
            box = np.asarray(person['box'], dtype=float).reshape(2, 2) * factors - padding
            person['box'] = box.ravel().tolist()
        (folder / 'people.json').write_text(json.dumps(people[:16]), encoding='utf-8')
        return
    if operation != 'build':
        raise ValueError('Unsupported puppet operation.')
    recipe = json.loads((folder / 'input.json').read_text(encoding='utf-8'))
    points = validate_recipe(recipe, image.size)
    arms = ('left', 'right') if recipe['arms'] == 'both' else (recipe['arms'],)
    source = np.asarray(image).copy()
    mask_file = folder / 'mask.png'
    start = time.perf_counter()
    if mask_file.exists():
        mask = np.asarray(Image.open(mask_file).convert('L'))
        if mask.shape != source.shape[:2] or np.count_nonzero(mask > 127) < 120:
            raise ValueError('The confirmed person selection is empty or too small.')
        foreground = source.copy()
        foreground[..., 3] = np.rint(source[..., 3].astype(float) * mask / 255).astype(np.uint8)
    elif np.any(source[..., 3] < 250):
        foreground = source.copy()
    else:
        if not (puppet / 'studio/models/sam2.1_t.pt').is_file():
            raise ValueError('Select the person before opening Puppet, or configure the local segmentation backend.')
        from vision import extract_subject
        visible = points[points[:, 2] >= .5, :2]
        lo, hi = visible.min(axis=0), visible.max(axis=0)
        margin = np.maximum((hi - lo) * .15, 4)
        box = [*np.maximum(lo - margin, 0), *np.minimum(hi + margin, image.size)]
        foreground = extract_subject(image, box, points, arms, include_legs=recipe['motion'] == 'jump')
    if np.any(source[..., 3] < 250):
        background = source.copy()
        background[..., 3] = np.maximum(0, source[..., 3].astype(int) - foreground[..., 3]).astype(np.uint8)
    else:
        if not (puppet / 'studio/models/big-lama.pt').is_file():
            raise ValueError('The local background repair model is missing.')
        from vision import repair_background
        background, _ = repair_background(image, foreground)
    preparation_seconds = time.perf_counter() - start
    alpha_image = ImageOps.expand(Image.fromarray(foreground[..., 3]), (*padding, *padding), fill=0)
    alpha = np.asarray(alpha_image.resize(padded.size, Image.Resampling.LANCZOS))
    work_points = points.copy(); work_points[:, :2] = (work_points[:, :2] + padding) / factors
    from engine import build_rig
    start = time.perf_counter()
    rig = build_rig(alpha, work_points, arms=arms, count=32, motion=recipe['motion'])
    solve_seconds = time.perf_counter() - start
    clip = fit_native_motion(rig, image.size, factors, recipe, padding)
    Image.fromarray(foreground).save(folder / 'foreground.png')
    Image.fromarray(background).save(folder / 'background.png')
    (folder / 'clip.json').write_text(json.dumps(clip, separators=(',', ':')), encoding='utf-8')
    (folder / 'result.json').write_text(json.dumps({'preparationSeconds': preparation_seconds, 'solveSeconds': solve_seconds,
        'vertices': len(rig['vertices']), 'poses': len(rig['poses']), 'quality': rig['quality']}), encoding='utf-8')


if __name__ == '__main__':
    main()
