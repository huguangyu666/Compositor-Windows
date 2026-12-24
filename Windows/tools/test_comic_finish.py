import importlib.util
import sys
import unittest
from pathlib import Path

import numpy as np


spec = importlib.util.spec_from_file_location(
    "comic_finish", Path(__file__).with_name("comic_finish.py")
)
cf = importlib.util.module_from_spec(spec)
sys.modules[spec.name] = cf
spec.loader.exec_module(cf)


class ComicFinishTests(unittest.TestCase):
    def test_cel_noir_lifts_muddy_grey_and_preserves_alpha_and_red(self):
        rgba = np.zeros((32, 48, 4), dtype=np.uint8)
        # Background transparent row, left ink shadow, mid grey muddy cheek, highlight, and red eye
        rgba[4:28, 4:16] = [18, 18, 18, 255]
        rgba[4:28, 16:30] = [110, 110, 110, 255]
        rgba[4:28, 30:44] = [165, 165, 165, 255]
        rgba[12:16, 8:12] = [215, 20, 25, 255]

        out = cf.cel_noir_finish(rgba, halftone_mid=False)
        self.assertEqual(out[0, :, 3].tolist(), [0] * 48)
        self.assertEqual(out[:, :, 3].tolist(), rgba[:, :, 3].tolist())
        # Highlight lifted cleanly to paper white (>= 240)
        self.assertGreaterEqual(int(out[10, 38, 0]), 240)
        # Shadow stays ink dark (<= 16)
        self.assertLessEqual(int(out[6, 6, 0]), 16)
        # Saturated red accent stays crimson
        self.assertGreater(int(out[14, 10, 0]) - int(out[14, 10, 1]), 150)

    def test_tone_profile_reports_white_black_red(self):
        img = np.zeros((20, 20, 3), dtype=np.uint8)
        img[:10, :] = [250, 250, 250]
        img[10:15, :] = [10, 10, 10]
        img[15:, :] = [230, 15, 20]
        prof = cf.tone_profile(img)
        self.assertAlmostEqual(prof["white_over_215_pct"], 50.0, delta=0.5)
        self.assertAlmostEqual(prof["black_under_35_pct"], 25.0, delta=0.5)
        self.assertAlmostEqual(prof["red_pct"], 25.0, delta=0.5)


if __name__ == "__main__":
    unittest.main()
