from pathlib import Path
import tempfile
import unittest

import cv2
import numpy as np
from vetra_takes import review


class TakeTests(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name)
        self.out = self.root/'review'

    def clip(self, rate, n):
        path = self.root/f'take-{rate}-{n}.avi'
        writer = cv2.VideoWriter(str(path), cv2.VideoWriter_fourcc(*'MJPG'), rate, (160, 90))
        try:
            for i in range(n):
                writer.write(np.full((90, 160, 3), (12, 15, i*10), dtype=np.uint8))
        finally:
            writer.release()
        return path

    def test_alignment(self):
        files = [self.clip(rate, rate) for rate in (6, 8, 12)]
        result = review(self.out, files, .25)
        self.assertEqual([s['frames'] for s in result['samples']], [[0,0,1],[2,2,4],[3,4,7],[5,6,10]])
        self.assertTrue((self.out/'page-01.jpg').is_file())
        self.assertEqual(len(set(t['sha256'] for t in result['takes'])), 3)
        with self.assertRaises(FileExistsError):
            review(self.out, files)

    def test_different_durations(self):
        with self.assertRaisesRegex(ValueError, 'durations'):
            review(self.out, [self.clip(6, 6), self.clip(6, 5)])
        self.assertFalse(self.out.exists())

    def test_incomplete_page(self):
        result = review(self.out, [self.clip(10, 10), self.clip(5, 5)], .2)
        self.assertEqual(len(result['samples']), 5)
        self.assertTrue((self.out/'page-02.jpg').is_file())

    def test_invalid_interval(self):
        with self.assertRaises(ValueError):
            review(self.out, ['a','b'], 0)
