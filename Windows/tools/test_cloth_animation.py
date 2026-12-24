import importlib.util
from pathlib import Path
import unittest
import numpy as np

spec = importlib.util.spec_from_file_location("cloth_animation", Path(__file__).with_name("cloth-animation.py"))
worker = importlib.util.module_from_spec(spec)
spec.loader.exec_module(worker)


class ClothSelectionTests(unittest.TestCase):
    def test_removes_tiny_specks_without_changing_the_main_material(self):
        mask = np.zeros((24, 40), dtype=np.uint8)
        mask[5:18, 5:25] = 200
        mask[1, 1] = 255
        result = worker.continuous_mask(mask)
        self.assertEqual(result[1, 1], 0)
        np.testing.assert_array_equal(result[5:18, 5:25], mask[5:18, 5:25])
        self.assertEqual(mask[1, 1], 255)

    def test_refuses_two_substantial_disconnected_materials(self):
        mask = np.zeros((24, 40), dtype=np.uint8)
        mask[2:10, 2:10] = 255
        mask[12:20, 20:30] = 255
        with self.assertRaisesRegex(ValueError, "continuous"):
            worker.continuous_mask(mask)


if __name__ == "__main__":
    unittest.main()
