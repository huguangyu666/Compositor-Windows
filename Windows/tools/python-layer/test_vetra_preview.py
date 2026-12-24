from pathlib import Path
import tempfile
import unittest
from PIL import Image

from vetra_director import Timeline
from vetra_preview import preview


class PreviewTests(unittest.TestCase):
    def test_partial_redraw(self):
        with tempfile.TemporaryDirectory() as tmp:
            first, second = Path(tmp)/'one', Path(tmp)/'two'
            tl = Timeline(30, 30, [10, 20])
            frames = []

            def draw(f):
                frames.append(f)
                return Image.new('RGB', (160, 90), (f, 0, 0))

            preview(first, tl, draw, size=(160, 90))
            self.assertEqual(frames, [0, 5, 10, 15, 20, 25])
            frames.clear()
            preview(second, tl, draw, size=(160, 90), previous=first, redo=[1])
            self.assertEqual(frames, [10, 15])
            for f in (0, 5, 20, 25):
                name = f'{f:06d}.png'
                self.assertEqual((first/name).read_bytes(), (second/name).read_bytes())
            with self.assertRaises(FileExistsError):
                preview(first, tl, draw)
            with self.assertRaisesRegex(ValueError, "settings"):
                preview(Path(tmp)/'three', tl, draw, previous=first, redo=[0])

    def test_preserve_short_shots(self):
        with tempfile.TemporaryDirectory() as tmp:
            with self.assertRaisesRegex(ValueError, 'every shot'):
                preview(Path(tmp)/'test', Timeline(30, 30, [1, 2]), None)

    def test_failed_job_never_publishes(self):
        with tempfile.TemporaryDirectory() as tmp:
            out = Path(tmp)/'test'
            with self.assertRaisesRegex(ValueError, 'Bad RGB'):
                preview(out, Timeline(30, 30), lambda f: Image.new('RGB', (640, 360)) if f==0 else None)
            self.assertFalse(out.exists())
