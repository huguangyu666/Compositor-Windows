import unittest
import numpy as np
from shot_coach import subject, corrections


class CoachTests(unittest.TestCase):
    def setUp(self):
        self.image = np.full((100, 200, 3), 255, np.uint8)
        self.image[20:80, 75:125] = 0

    def test_red_field(self):
        self.image[self.image[:,:,0] == 255] = [6, 8, 245]
        self.assertEqual(subject(self.image)['box'], [75, 20, 50, 60])

    def test_blank(self):
        self.assertIsNone(subject(np.zeros_like(self.image)))

    def test_light(self):
        self.assertEqual(subject(255-self.image, 190, True)['center'], [100, 50])

    def report(self, image):
        return dict(size=[200,100], fps=30, holds=[], frames=[
            dict(frame=0, subject=subject(image), change=0, topRGB=[0,0,0])])

    def test_correction(self):
        trial = np.full_like(self.image, 255)
        trial[25:55,85:110] = 0
        row = corrections(self.report(self.image), self.report(trial))[0]
        self.assertEqual(row['scale'], 2)
        self.assertEqual(row['delta'], [2.5,10])

    def test_untracked_and_clock(self):
        r = self.report(self.image)
        t = self.report(np.zeros_like(self.image))
        self.assertEqual(corrections(r, t)[0]['untracked'], 'candidate')
        t['fps'] = 24
        with self.assertRaises(ValueError):
            corrections(r, t)

    def test_clipping(self):
        self.image[:,:90] = 0
        self.assertIsNone(corrections(self.report(self.image), self.report(self.image))[0]['scale'])


if __name__ == '__main__':
    unittest.main()
