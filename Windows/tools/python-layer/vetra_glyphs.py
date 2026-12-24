"""Sample native text at its authored placement for particle effects."""
import json
from pathlib import Path
from tempfile import TemporaryDirectory


def text_masks(scene, *, workdir=None):
    """Return {layer name: Pillow L mask} in canvas pixels, ignoring animation keys."""
    from PIL import Image

    text = [layer for layer in scene.layers if 'text' in layer]
    if not text:
        return {}
    if len(set(layer['name'] for layer in text)) != len(text):
        raise ValueError('Give each text layer a unique name')
    probe = type(scene)(**scene.options, server=scene.server)
    probe.layers = [{k: v for k, v in layer.items() if k in ('name', 'text', 'size', 'center')}
                    for layer in text]
    result = {}
    with TemporaryDirectory(dir=Path.cwd() if workdir is None else workdir) as folder:
        project = Path(folder).resolve()/'type.comp'
        receipt = probe.save(project)
        manifest = json.loads((project/'manifest.json').read_text(encoding='utf-8-sig'))
        layers = {layer['id'].lower(): layer for layer in manifest['layers']}
        for spec, row in zip(text, receipt['layers'], strict=True):
            layer = layers[row['layerId'].lower()]
            with Image.open(project/'images'/layer['imageFile']) as image:
                alpha = image.getchannel('A')
            transform = layer['transform']
            x, y = transform['origin']
            w, h = transform['size']
            sx, sy = alpha.width/w, alpha.height/h
            result[spec['name']] = alpha.transform(
                (manifest['width'], manifest['height']), Image.Transform.AFFINE,
                (sx, 0, -x*sx, 0, sy, -y*sy), resample=Image.Resampling.BILINEAR)
    return result


def glyph_points(mask, count, *, seed=0, edge=True):
    """Return deterministic float32 (x,y) pixel centers along glyph edges or inside ink."""
    import numpy as np
    from PIL import ImageFilter

    if mask.mode != 'L' or count < 1:
        raise ValueError('Expected a grayscale L mask and a positive sample count')
    ink = np.asarray(mask) >= 128
    if edge:
        ink &= np.asarray(mask.filter(ImageFilter.MinFilter(3))) < 128
    y, x = np.nonzero(ink)
    if not len(x):
        raise ValueError('No visible text pixels to sample')
    indices = np.random.default_rng(seed).choice(len(x), count, replace=count > len(x))
    return np.column_stack((x[indices], y[indices])).astype(np.float32) + .5
