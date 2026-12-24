"""Bind free 2D pins once; saved weights are evaluated by the native editor.

Open-source attribution: libigl bounded biharmonic weights, Alec Jacobson et al.,
MPL-2.0, https://github.com/libigl/libigl/blob/main/include/igl/bbw.h .
Calls Puppet Lab's existing contour/holes/Triangle adapter; does not copy its solvers.
Runtime evaluation follows libigl tutorial 403's linear blend skinning.
"""
import base64
import json
from pathlib import Path
import sys
import numpy as np
from PIL import Image


def bind_mesh(alpha, pins, target_vertices=4500):
    import igl
    from scipy.sparse import coo_matrix
    from scipy.sparse.csgraph import connected_components
    from scipy.spatial import cKDTree
    from engine import _mesh
    if not 1 <= len(pins) <= 32:
        raise ValueError('Place between 1 and 32 source pins.')
    points = np.array([[pin['x'], pin['y']] for pin in pins], dtype=float)
    if not np.isfinite(points).all():
        raise ValueError('Pin positions must be finite.')
    for x, y in points:
        if x < 0 or y < 0 or x >= alpha.shape[1] or y >= alpha.shape[0] or alpha[int(y), int(x)] <= 1:
            raise ValueError('Place each pin on visible artwork.')
    if len(points) > 1 and min(np.linalg.norm(a-b) for i, a in enumerate(points) for b in points[i+1:]) < .5:
        raise ValueError('Separate overlapping source pins.')
    import inspect
    supports_density = 'target_vertices' in inspect.signature(_mesh).parameters
    if not supports_density and target_vertices != 4500:
        raise ValueError('Update Puppet Lab to choose a coarser mesh.')
    options = {'target_vertices': target_vertices} if supports_density else {}
    vertices, faces = _mesh(alpha, points, **options)
    if len(vertices) > 8192 or len(faces) > 33333:
        raise ValueError('This artwork exceeds the native mesh budget.')
    distances, handles = cKDTree(vertices).query(points)
    if distances.max() > .001 or len(np.unique(handles)) != len(points):
        raise ValueError('The silhouette could not bind these pins. Move them inside the artwork.')
    edges = np.vstack([faces[:, [0, 1]], faces[:, [1, 2]], faces[:, [2, 0]]])
    graph = coo_matrix((np.ones(len(edges)), (edges[:, 0], edges[:, 1])), shape=(len(vertices), len(vertices))).tocsr()
    _, components = connected_components(graph, directed=False)
    weights = np.zeros((len(vertices), len(pins)))
    for component in np.unique(components[handles]):
        chosen = np.flatnonzero(components[handles] == component)
        rows = np.flatnonzero(components == component)
        if len(chosen) == 1:
            weights[rows, chosen[0]] = 1
            continue
        local = np.full(len(vertices), -1, dtype=int); local[rows] = np.arange(len(rows))
        triangles = local[faces[components[faces[:, 0]] == component]]
        bound = igl.bbw(vertices[rows], triangles.astype(np.int64), local[handles[chosen]].astype(np.int64), np.eye(len(chosen)), max_iter=32)
        if not np.isfinite(bound).all() or bound.min() < -1e-5:
            raise ValueError('The binding solver did not converge.')
        bound = np.clip(bound, 0, 1)
        sums = bound.sum(axis=1, keepdims=True)
        if np.any(sums < 1e-8):
            raise ValueError('The binding has an uncontrolled region.')
        weights[np.ix_(rows, chosen)] = bound / sums
    weights[handles] = np.eye(len(pins))
    return vertices, faces, weights, handles


def main():
    folder, backend = Path(sys.argv[1]), Path(sys.argv[2])
    sys.path.insert(0, str(backend / 'studio'))
    image = Image.open(folder / 'source.png').convert('RGBA')
    recipe = json.loads((folder / 'input.json').read_text(encoding='utf-8'))
    small = image.copy(); small.thumbnail((640, 640), Image.Resampling.LANCZOS)
    factors = np.array([image.width / small.width, image.height / small.height])
    working = [dict(pin, x=pin['x']/factors[0], y=pin['y']/factors[1]) for pin in recipe['pins']]
    target_vertices = recipe.pop('targetVertices', 4500)
    vertices, faces, weights, handles = bind_mesh(np.asarray(small)[..., 3], working, target_vertices=target_vertices)
    vertices = (vertices * factors).astype(np.float32)
    for pin, handle in zip(recipe['pins'], handles):
        pin['vertex'] = int(handle)
        # The mesh stores float32 coordinates; keep exact source-handle agreement.
        pin['x'], pin['y'] = map(float, vertices[handle])
    recipe['weights'] = base64.b64encode(weights.astype('<f4').tobytes()).decode('ascii')
    clip = dict(width=image.width, height=image.height, cycleSeconds=recipe['durationFrames']/recipe['framesPerSecond'],
                vertices=vertices.ravel().tolist(), triangles=faces.ravel().tolist(), pinnedVertices=[], poseCount=2,
                poses=base64.b64encode(np.stack([vertices, vertices]).astype('<f4').tobytes()).decode('ascii'), pinAnimation=recipe)
    (folder / 'clip.json').write_text(json.dumps(clip, separators=(',', ':')), encoding='utf-8')


if __name__ == '__main__': main()
