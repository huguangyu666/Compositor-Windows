import importlib.util
from pathlib import Path
import unittest

import numpy as np

spec = importlib.util.spec_from_file_location("fit_reveal", Path(__file__).with_name("fit-reveal.py"))
module = importlib.util.module_from_spec(spec)
spec.loader.exec_module(module)


class RevealTests(unittest.TestCase):
    def test_two_exposures_and_static_caption(self):
        first = np.array([[[0]*3, [255]*3, [100]*3]], dtype=np.uint8)
        mid = np.array([[[255]*3, [255]*3, [100]*3]], dtype=np.uint8)
        last = np.array([[[255]*3, [0]*3, [100]*3]], dtype=np.uint8)
        layers = list(module.fit(first, last, [first, mid, last], 6))
        self.assertEqual(len(layers), 2)
        for i, frame in enumerate([first, mid, last]):
            out = first.astype(float)
            for mask, keys in layers:
                alpha = mask[:, :, None] / 255 * keys[i]
                out = out * (1-alpha) + last * alpha
                self.assertEqual(mask[0, 2], 0)
            np.testing.assert_allclose(out, frame)

    def test_reject_stationary_plate(self):
        plate = np.zeros((2, 2, 3), np.uint8)
        with self.assertRaises(ValueError):
            list(module.fit(plate, plate, [plate, plate], 4))

    def test_clamp_overshoot(self):
        a = np.full((1, 1, 3), 40, np.uint8)
        b = a + 60
        _, keys = next(module.fit(a, b, [a, a - 20, b + 50, b], 3))
        self.assertEqual(keys, [0, 0, 1, 1])


if __name__ == "__main__":
    unittest.main()
