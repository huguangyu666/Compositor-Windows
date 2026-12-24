import importlib.util
from pathlib import Path
import unittest

import numpy as np

spec = importlib.util.spec_from_file_location('puppet_animation', Path(__file__).with_name('puppet-animation.py'))
adapter = importlib.util.module_from_spec(spec)
spec.loader.exec_module(adapter)


class PuppetAdapterTests(unittest.TestCase):
    def request(self):
        return {'motion': 'jump', 'arms': 'both', 'speed': 1., 'joints': np.tile([4., 4., 1.], 17).tolist()}

    def test_rejects_nonfinite_and_out_of_bounds_landmarks(self):
        request = self.request(); request['joints'][0] = float('nan')
        with self.assertRaises(ValueError): adapter.validate_recipe(request, (8, 8))
        request = self.request(); request['joints'][0] = 8
        with self.assertRaises(ValueError): adapter.validate_recipe(request, (8, 8))

    def test_unanchored_jump_keeps_exact_rest_and_full_resolution_coordinates(self):
        vertices = np.array([[0., 0.], [3., 0.], [3., 3.], [0., 3.]])
        poses = np.stack([vertices, vertices + [.25, 0.]])
        rig = {'vertices': vertices, 'triangles': [[0, 1, 2], [0, 2, 3]], 'poses': poses, 'fixed_vertices': [], 'duration': 2.}
        clip = adapter.pack_clip(rig, (8, 8), np.array([2., 2.]), self.request())
        self.assertEqual(clip['pinnedVertices'], [])
        self.assertEqual(clip['vertices'], [0., 0., 6., 0., 6., 6., 0., 6.])
        self.assertEqual(clip['puppet']['motion'], 'jump')
        import base64
        decoded = np.frombuffer(base64.b64decode(clip['poses']), dtype='<f4').reshape(2, 4, 2)
        np.testing.assert_array_equal(decoded[0], vertices * 2)

    def test_rejects_collapse_between_valid_endpoint_poses(self):
        vertices = np.array([[0., 0.], [1., 0.], [0., 1.]])
        poses = np.stack([vertices, -vertices])
        rig = {'vertices': vertices, 'triangles': [[0, 1, 2]], 'poses': poses, 'fixed_vertices': [], 'duration': 2.}
        with self.assertRaises(ValueError): adapter.pack_clip(rig, (8, 8), np.array([1., 1.]), self.request())

    def test_native_preparation_reduces_range_without_weakening_area_validation(self):
        vertices = np.array([[0., 0.], [1., 0.], [0., 1.]])
        poses = np.stack([vertices, vertices * [.1, 1.]])
        rig = {'vertices': vertices, 'triangles': [[0, 1, 2]], 'poses': poses, 'fixed_vertices': [], 'duration': 2., 'quality': {}}
        with self.assertRaises(ValueError): adapter.pack_clip(rig, (8, 8), np.ones(2), self.request())
        clip = adapter.fit_native_motion(rig, (8, 8), np.ones(2), self.request(), np.zeros(2))
        self.assertEqual(rig['quality']['native_range'], .8)
        self.assertEqual(clip['poseCount'], 2)
        rig['poses'] = np.stack([vertices, -vertices])
        with self.assertRaises(ValueError): adapter.fit_native_motion(rig, (8, 8), np.ones(2), self.request(), np.zeros(2))


if __name__ == '__main__':
    unittest.main()
