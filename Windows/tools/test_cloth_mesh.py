import base64
import unittest

import numpy as np

from cloth_mesh import cloth_mesh, _minimum_area


class ClothTests(unittest.TestCase):
    def unpack(self, **options):
        mesh = cloth_mesh(960, 540, **options)
        poses = np.frombuffer(base64.b64decode(mesh['poses']), '<f4').reshape(mesh['poseCount'], -1, 2)
        rest = np.array(mesh['vertices']).reshape(-1, 2)
        np.testing.assert_array_equal(rest, poses[0])
        pins = mesh['pinnedVertices']
        self.assertTrue(pins)
        self.assertTrue(np.all(poses[:, pins] == rest[pins]))
        faces = np.array(mesh['triangles']).reshape(-1, 3)
        self.assertGreaterEqual(_minimum_area(rest, poses, faces), .2)
        return poses

    def test_rest_and_extremes(self):
        self.assertGreater(np.ptp(self.unpack()[:, -1, 0]), 10)
        self.unpack(pin=.9, amplitude=.5, waves=4, curl=1, inertia=1)
        self.assertEqual(np.ptp(self.unpack(amplitude=0)[:, -1, 0]), 0)

    def test_controls(self):
        poses = self.unpack()
        for settings in [dict(direction=-1), dict(curl=0), dict(inertia=0), dict(waves=2)]:
            self.assertFalse(np.allclose(poses, self.unpack(**settings)))

    def test_invalid(self):
        for options in [dict(seconds=.1), dict(amplitude=float('nan')), dict(pin=1)]:
            with self.assertRaises(ValueError):
                self.unpack(**options)

    def test_interior_fold(self):
        rest = np.array([[0., 0.], [1., 0.], [0., 1.]])
        self.assertEqual(_minimum_area(rest, np.stack([rest, -rest]), np.array([[0, 1, 2]])), 0)

    def test_keyed_edges_and_holds(self):
        keys = [(0, 0, 0, 0, 0, 0), (.25, 0, .2, 0, -.1, .4),
                (.5, 0, .2, 0, -.1, .4), (.75, 0, .1, 0, 0, .8)]
        poses = self.unpack(controls=keys)
        np.testing.assert_array_equal(poses[8], poses[16])
        quiet = self.unpack(controls=keys, amplitude=0)
        np.testing.assert_allclose(quiet[8, -1]-quiet[0, -1], [192, -54], atol=.001)
        np.testing.assert_array_equal(quiet[8, -17], quiet[0, -17])

    def test_gust_is_smooth_and_bounded(self):
        poses = self.unpack(gust=.7, gust_phase=.48, gust_width=.12)
        self.assertGreater(np.ptp(poses[:, -1, 0]), 10)
        self.assertGreaterEqual(_minimum_area(np.array(self.unpack(amplitude=0)[0]).reshape(-1,2), poses,
                                              np.array(cloth_mesh(960,540)['triangles']).reshape(-1,3)), .2)

    def test_bad_controls(self):
        for keys in [[], [(0,)*6], [(0,)*6, (0,)*6], [(0,)*6, (1,)*6],
                     [(0,)*6, (.5, 0, 0, 0, 0, float('nan'))]]:
            with self.assertRaises(ValueError):
                self.unpack(controls=keys)
