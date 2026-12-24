import unittest
from cloth_binding import bind_pair, solve_pair


class BindingTests(unittest.TestCase):
    def test_rotated_scaled_attachment(self):
        result = solve_pair([(1, 1), (3, 1)], [(10, 20), (10, 24)], (4, 6))
        self.assertEqual(result, (6, 22, 2, 90))

    def test_rotation_wrap_and_preservation(self):
        track = dict(inFrame=2, outFrame=4, opacity=[42], mesh={'test': True})
        bind_pair(track, (4, 4), [(0, 0), (1, 0)],
                  {2: [(0, 0), (-1, .01)], 3: [(0, 0), (-1, -.01)]})
        a, b = track['rotation']
        self.assertLess(abs(a['value']-b['value']), 2)
        self.assertEqual(track['opacity'], [42])
        self.assertEqual(track['mesh'], {'test': True})

    def test_bad_pair_does_not_write_partial_keys(self):
        track = dict(inFrame=0, outFrame=2)
        with self.assertRaises(ValueError):
            bind_pair(track, (4, 4), [(0, 0), (1, 0)],
                      [[(0, 0), (1, 0)], [(2, 2), (2, 2)]])
        self.assertNotIn('rotation', track)
