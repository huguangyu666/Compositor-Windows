import importlib.util
from pathlib import Path
import sys
import unittest
import numpy as np

root = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(root / 'prototypes/puppet/studio'))
spec = importlib.util.spec_from_file_location('pins', Path(__file__).with_name('puppet-pins.py'))
pins = importlib.util.module_from_spec(spec)
spec.loader.exec_module(pins)

class PinBindingTests(unittest.TestCase):
    def test_solid_material_uses_bounded_density_without_discarding_source_handles(self):
        alpha = np.zeros((640, 480), np.uint8)
        alpha[20:620, 30:450] = 255
        controls = [{'x': x, 'y': y} for x, y in [(60, 40), (420, 40), (80, 580), (400, 580)]]
        vertices, faces, weights, handles = pins.bind_mesh(alpha, controls)
        self.assertLessEqual(len(vertices), 8192)
        self.assertLessEqual(len(faces), 33333)
        np.testing.assert_allclose(vertices[handles], [[p['x'], p['y']] for p in controls], atol=.001)
        np.testing.assert_allclose(weights[handles], np.eye(4), atol=1e-5)
        np.testing.assert_allclose(weights.sum(axis=1), 1, atol=1e-5)

    def test_coarse_mesh_reduces_vertices_and_keeps_handle_positions(self):
        alpha = np.zeros((320, 320), np.uint8)
        alpha[12:-12, 12:-12] = 255
        controls = [{'x': x, 'y': y} for x, y in [(25, 30), (285, 30), (25, 285), (285, 285)]]
        standard, _, _, _ = pins.bind_mesh(alpha, controls)
        coarse, _, weights, handles = pins.bind_mesh(alpha, controls, target_vertices=1200)
        self.assertLess(len(coarse), len(standard) * .6)
        np.testing.assert_allclose(coarse[handles], [[p['x'], p['y']] for p in controls], atol=.001)
        np.testing.assert_allclose(weights.sum(axis=1), 1, atol=1e-5)

    def test_binding_interpolates_independent_handles_and_normalizes_weights(self):
        alpha = np.full((32, 32), 255, dtype=np.uint8)
        controls = [{'x': x, 'y': y, 'name': str(i)} for i, (x, y) in enumerate([(4, 4), (27, 4), (27, 27), (4, 27)])]
        vertices, faces, weights, handles = pins.bind_mesh(alpha, controls)
        self.assertTrue(np.isfinite(weights).all())
        np.testing.assert_allclose(weights.sum(axis=1), 1, atol=1e-5)
        np.testing.assert_allclose(weights[handles], np.eye(4), atol=1e-5)
        self.assertGreater(len(faces), 2)

    def test_rejects_pins_in_transparency_and_coincident_handles(self):
        alpha = np.zeros((32, 32), np.uint8); alpha[5:27, 5:27] = 255
        with self.assertRaises(ValueError): pins.bind_mesh(alpha, [{'x': 0, 'y': 0}])
        with self.assertRaises(ValueError): pins.bind_mesh(alpha, [{'x': 10, 'y': 10}, {'x': 10, 'y': 10}])

    def test_uncontrolled_disconnected_artwork_stays_at_rest(self):
        alpha = np.zeros((32, 64), np.uint8); alpha[3:29, 3:25] = 255; alpha[3:29, 42:61] = 255
        vertices, _, weights, _ = pins.bind_mesh(alpha, [{'x': 12, 'y': 12}])
        np.testing.assert_array_equal(weights[vertices[:, 0] > 40], 0)
        np.testing.assert_allclose(weights[vertices[:, 0] < 30], 1)

if __name__ == '__main__': unittest.main()
