import json
import tempfile
import unittest
from pathlib import Path

from vetra_render import render_bundle


class RenderTests(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.source = Path(folder.name) / "input.py"
        self.output = Path(folder.name) / "bundle"

    def run_layer(self):
        render_bundle(self.source, self.output, 1, 1, 2, 24)

    def test_bytes_bom_and_no_overwrite(self):
        self.source.write_text("def render(i,w,h,fps): return bytes([i,w,h,fps])", encoding="utf-8-sig")
        self.run_layer()
        self.assertEqual((self.output / "000001.rgba").read_bytes(), bytes([1, 1, 1, 24]))
        self.assertEqual((self.output / "source.py").read_bytes(), self.source.read_bytes())
        self.assertEqual(json.loads((self.output / "layer.json").read_text())["frames"], 2)
        with self.assertRaises(FileExistsError):
            self.run_layer()

    def test_bad_frame_is_not_published(self):
        self.source.write_text("def render(i,w,h,fps): return bytes(4-i)")
        with self.assertRaisesRegex(RuntimeError, "Frame 1"):
            self.run_layer()
        self.assertFalse((self.output / "layer.json").exists())

    def test_budget_before_execution(self):
        self.source.write_text("raise AssertionError()")
        with self.assertRaises(ValueError):
            render_bundle(self.source, self.output, 4096, 4096, 5, 24)
        self.assertFalse(self.output.exists())
