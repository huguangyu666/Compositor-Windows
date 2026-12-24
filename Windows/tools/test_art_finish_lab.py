import importlib.util
import sys
import unittest
from pathlib import Path

import cv2
import numpy as np


spec = importlib.util.spec_from_file_location(
    "art_finish_lab", Path(__file__).with_name("art-finish-lab.py")
)
finish = importlib.util.module_from_spec(spec)
sys.modules[spec.name] = finish
spec.loader.exec_module(finish)


class ArtFinishLabTests(unittest.TestCase):
    def test_threshold_variant_preserves_source_alpha(self):
        image = np.zeros((1, 4, 4), np.uint8)
        image[0, :, 0] = [0, 100, 200, 255]
        image[0, :, 1] = [0, 100, 200, 255]
        image[0, :, 2] = [0, 100, 200, 255]
        image[0, :, 3] = [0, 255, 255, 255]

        variants = finish.finish_variants(image)
        threshold = variants["ink-50"]

        self.assertEqual(threshold[0, :, 0].tolist(), [0, 0, 255, 255])
        self.assertEqual(threshold[0, :, 1].tolist(), [0, 0, 255, 255])
        self.assertEqual(threshold[0, :, 2].tolist(), [0, 0, 255, 255])
        self.assertEqual(threshold[0, :, 3].tolist(), [0, 255, 255, 255])

    def test_cel_noir_variant_lifts_highlights_and_keeps_alpha(self):
        image = np.zeros((2, 4, 4), np.uint8)
        image[:, :, 3] = [0, 255, 255, 255]
        # BGRA: dark shadow, muted grey midtone, dull highlight (all 170)
        image[:, 1, :3] = [16, 16, 16]
        image[:, 2, :3] = [95, 95, 95]
        image[:, 3, :3] = [170, 170, 170]
        variants = finish.finish_variants(image)
        cel = variants["cel-noir"]
        self.assertEqual(cel[:, :, 3].tolist(), image[:, :, 3].tolist())
        self.assertGreaterEqual(int(cel[0, 3, 0]), 240)
        self.assertLessEqual(int(cel[0, 1, 0]), 16)


if __name__ == "__main__":
    unittest.main()
