import unittest

import cv2
import numpy as np

from motion_audit import flight_features, frame_at, summarize


class MotionAuditTests(unittest.TestCase):
    def compare(self, a, b):
        return summarize([dict(delta=x) for x in a], [dict(delta=x) for x in b], 0, len(a))

    def test_identical_and_cut(self):
        a = [250, 0, 3, 5, 16, 2, 0, 1]
        result = self.compare(a, a)
        self.assertEqual(result["flags"], [])
        self.assertEqual(result["ref_peak"], 4)
        self.assertEqual(result["active"], 4)

    def test_frozen(self):
        result = self.compare([0, 3, 9, 5, 0, 8], [0]*6)
        self.assertEqual(result["freeze_ranges"], [[1, 3], [5, 5]])
        self.assertIsNone(result["nearby_peak"])
        self.assertIn("missing_peak", result["flags"])

    def test_two_frame_delay(self):
        result = self.compare([0, 1, 30, 1, 0, 0], [0, 0, 0, 1, 30, 1])
        self.assertEqual(result["nearby_peak"] - result["ref_peak"], 2)
        self.assertIn("peak_offset", result["flags"])

    def test_reference_clock(self):
        self.assertEqual([frame_at(i, 60, 30) for i in range(813)], list(range(0, 1626, 2)))

    def test_missing_and_valid_detection(self):
        g = np.full((360, 640), 170, np.uint8)
        self.assertIsNone(flight_features(g)["moon"])
        self.assertIsNone(flight_features(g)["figure"])
        cv2.circle(g, (161, 170), 74, 255, -1)
        cv2.rectangle(g, (180, 166), (220, 186), 0, -1)
        features = flight_features(g)
        self.assertAlmostEqual(features["moon"][0], 161, delta=2)
        self.assertEqual(features["figure"], [200, 176])
