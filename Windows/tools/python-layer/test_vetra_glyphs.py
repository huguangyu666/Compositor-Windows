import tempfile
import unittest
from pathlib import Path

import numpy as np
from PIL import Image, ImageFilter

from vetra_glyphs import glyph_points, text_masks
from vetra_scene import Scene, key


class GlyphTests(unittest.TestCase):
    def test_sample_hole_and_fill(self):
        image = Image.new('L', (20, 20))
        image.paste(255, (2, 2, 18, 18))
        image.paste(0, (7, 7, 13, 13))
        points = glyph_points(image, 1000, seed=23)
        np.testing.assert_array_equal(points, glyph_points(image, 1000, seed=23))
        self.assertEqual(points.dtype, np.float32)
        x, y = points.astype(int).T
        self.assertTrue((np.asarray(image)[y,x] == 255).all())
        self.assertTrue((np.asarray(image.filter(ImageFilter.MinFilter(3)))[y,x] == 0).all())
        self.assertIn((6, 9), set(zip(x, y)))
        fill = glyph_points(image, 220, edge=False)
        self.assertEqual(len(np.unique(fill, axis=0)), 220)
        with self.assertRaises(ValueError):
            glyph_points(Image.new('L',(5,5)), 10)

    def test_native_placement_and_revision(self):
        s = Scene(480, 240, 10, 30)
        s.python('Untrusted', Path('missing.py'), (12, 12))
        s.text('Letter', 'O', 'Arial Black', 90, 'FFAA00', center=[90,80],
               size=[100,100], keys=[key(0,positionX=400,opacity=0)])
        s.text('Date', '09.18', 'Arial Black', 60, 'FFFFFF', center=[345,175])
        with tempfile.TemporaryDirectory(dir=Path.cwd()) as d:
            masks = text_masks(s,workdir=d)
            self.assertEqual(set(masks), {'Letter','Date'})
            self.assertEqual(masks['Letter'].size,(480,240))
            left,top,right,bottom = masks['Letter'].getbbox()
            self.assertTrue(40 <= left < right <= 140 and 30 <= top < bottom <= 130)
            self.assertEqual(masks['Letter'].getpixel(((left+right)//2,(top+bottom)//2)),0)
            s.layers[-1]['text']['content']='10.24'
            revised = text_masks(s,workdir=d)
            self.assertNotEqual(masks['Date'].tobytes(),revised['Date'].tobytes())
            self.assertEqual(masks['Letter'].tobytes(),revised['Letter'].tobytes())
            self.assertEqual(list(Path(d).iterdir()),[])
            self.assertEqual(s.layers[1]['keys'][0]['values']['positionX'],400)

    def test_empty_and_ambiguous_names(self):
        s = Scene(64,64,10,30)
        self.assertEqual(text_masks(s),{})
        for _ in range(2):
            s.text('Same','A','Arial',16,'FFFFFF')
        with self.assertRaisesRegex(ValueError,'unique'):
            text_masks(s)
