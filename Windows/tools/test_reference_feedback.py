import json
from pathlib import Path
import tempfile
import unittest

import cv2 as cv
import numpy as np

from reference_feedback import feedback, transform, project_layers


class ReferenceFeedbackTests(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name)

    def clip(self, name, offsets, fps=30):
        path = str(self.root / (name + '.avi'))
        writer = cv.VideoWriter(path, cv.VideoWriter_fourcc(*'MJPG'), fps, (160, 96))
        self.assertTrue(writer.isOpened())
        for x in offsets:
            frame = np.full((96, 160, 3), 255, np.uint8)
            frame[20:76, x:x+32] = 0
            writer.write(frame)
        writer.release()
        return path

    def test_identity_and_shift(self):
        ref = self.clip('ref', [60]*4)
        report = feedback(dict(reference=ref, candidate=ref))
        self.assertFalse(any(report['meanAbsolute'].values()))
        self.assertFalse(any(report['worstFrames'].values()))
        self.assertEqual(report['localChangePeaks'], [])
        trial = self.clip('trial', [60, 60, 72, 60])
        report = feedback(dict(reference=ref, candidate=trial))
        self.assertEqual(report['worstFrames']['colorMAE'], [2])
        row = report['corrections'][2]
        self.assertEqual(row['delta'], [-12, 0])
        self.assertTrue(row['holdDrift'])
        self.assertEqual(report['localChangePeaks'][0]['kind'], 'holdDrift')
        self.assertEqual(report['localChangePeaks'][0]['frame'], 2)
        self.assertEqual(row['scale'], 1)
        self.assertGreater(row['edgeMismatch'], 0)

    def test_clipped_and_bad_clocks(self):
        ref = self.clip('ref', [0, 0])
        self.assertTrue(feedback(dict(reference=ref, candidate=ref))['corrections'][0]['reviewOnly'])
        for trial in [self.clip('short', [0]), self.clip('slow', [0, 0], 25)]:
            with self.assertRaisesRegex(ValueError, 'Match frame count'):
                feedback(dict(reference=ref, candidate=trial))

    def test_window_validation(self):
        ref = self.clip('ref', [60]*3)
        with self.assertRaisesRegex(ValueError, 'in-frame'):
            feedback(dict(reference=ref, candidate=ref, windows=[dict(
                start=0, end=2, anchor=[0, 0, 40, 40], regions={'invalid': [150, 50, 40, 40]})]))

    def test_dominant_motion(self):
        old = np.random.default_rng(3).integers(0, 255, (200, 300), dtype=np.uint8)
        matrix = cv.getRotationMatrix2D((150, 100), -2, 1.02)
        matrix[:, 2] += [3, 1]
        motion = transform(old, cv.warpAffine(old, matrix, (300, 200)), [300, 200])
        np.testing.assert_allclose(motion['xy'], [3, 1], atol=.3)
        self.assertAlmostEqual(motion['zoom'], 1.02, delta=.005)
        self.assertAlmostEqual(motion['degrees'], 2, delta=.2)
        self.assertIsNone(transform(old*0, old, [300, 200]))

    def test_project_clock_and_ambiguous_names(self):
        doc = dict(width=160, height=96, layers=[dict(name='A')]*2,
                   timeline=dict(durationFrames=2, framesPerSecond=30, tracks=[]))
        (self.root/'manifest.json').write_text(json.dumps(doc), encoding='utf8')
        clip = dict(size=[160, 96], frames=[{}, {}], fps=30)
        with self.assertRaisesRegex(ValueError, 'ambiguous'):
            project_layers(self.root, clip, {'A'})
        with self.assertRaisesRegex(ValueError, 'clock'):
            project_layers(self.root, dict(clip, fps=25), set())
