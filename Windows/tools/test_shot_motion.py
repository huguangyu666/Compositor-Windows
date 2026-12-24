import unittest

import cv2 as cv
import numpy as np

from shot_motion import residuals, summarize


class MotionTests(unittest.TestCase):
    def setUp(self):
        self.frame = np.zeros((160, 300), np.uint8)
        for x in [20, 160]:
            self.frame[30:130, x:x+100] = np.random.default_rng(x).integers(
                0, 256, (100, 100), dtype=np.uint8)
        self.anchor = [25, 35, 90, 90]
        self.regions = {'cloth': [165, 35, 90, 90]}

    def measure(self, curr):
        return residuals(self.frame, curr, self.anchor, self.regions)['cloth']

    def test_shared_transform(self):
        matrix = cv.getRotationMatrix2D((150, 80), 0.5, 1.01)
        matrix[:, 2] += [2, 1]
        self.assertLess(self.measure(cv.warpAffine(self.frame, matrix, (300, 160))), .5)

    def test_independent_motion(self):
        curr = self.frame.copy()
        curr[:, 150:] = np.roll(curr[:, 150:], 4, axis=1)
        self.assertAlmostEqual(self.measure(curr), 4, delta=.3)

    def test_blank_anchor_or_target(self):
        for x in [160, 20]:
            self.frame[:, x:x+100] = 0
            self.assertIsNone(self.measure(self.frame))

    def test_motion_during_reference_holds(self):
        result = summarize([.01, 0, 2, None], [1.4, .1, 3, 8], 30)
        self.assertEqual(result['holdDriftFrames'], [31])
        self.assertEqual(result['missedFrames'], [])

    def test_active_only(self):
        report = summarize([0, 3, 4, 0], [0, 0, .5, 0], 14)
        self.assertEqual(report['missedFrames'], [16, 17])
        self.assertEqual(report['status'], 'underMotion')
        self.assertEqual(summarize([0, 0], [0, 0], 0)['status'], 'insufficient')
        self.assertEqual(summarize([4, 4], [4, 4], 0)['status'], 'review')

    def test_opposed_motion_without_false_alarm_on_incoherent_edges(self):
        from shot_motion import compare_vectors
        a = [(3, [3, 0]), (3, [0, 3]), (4, [1, 0]), None]
        b = [(3, [-3, 0]), (3, [0, 3]), (4, [-1, 0]), (2, [2, 0])]
        report = compare_vectors(a, b, 14)
        self.assertEqual(report['opposedFrames'], [15])
        self.assertEqual(report['missedFrames'], [])
