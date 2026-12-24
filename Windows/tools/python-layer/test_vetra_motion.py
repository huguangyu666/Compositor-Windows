import unittest

from vetra_motion import Stage, ease, kick, mix


class MotionTests(unittest.TestCase):
    def test_timing(self):
        for mode in ("linear", "in", "smooth", "out", "back"):
            self.assertAlmostEqual(ease(1, 2, 5, mode), 0)
            self.assertEqual(ease(6, 2, 5, mode), 1)
        self.assertGreater(ease(8, 0, 10, "back"), 1)
        self.assertEqual(mix(5, 15, .5), 10)
        self.assertEqual([kick(f, 3) for f in (2, 3, 13)], [0, 1, 0])

    def test_centered_clipped_type(self):
        stage = Stage("#000000")
        stage.text("TEST", 320, 180, 84, "#ffffff", slant=.2, clip=(0, 0, 320, 360))
        x0, y0, x1, y1 = stage.finish().convert("L").getbbox()
        self.assertLess(x0, 300)
        self.assertLessEqual(x1, 323)
        self.assertAlmostEqual((y0+y1)/2, 180, delta=2)

    def test_reproducible_composite(self):
        def render():
            stage = Stage("#101010")
            stage.box(200, 170, 320, 80, "#ed6321", angle=15, alpha=.9)
            stage.burst(310, 180, .4, "#ffffff")
            stage.text("V", 320, 180, 170, "#ffff00", stroke=3, angle=-10)
            return stage.finish(dx=-10, zoom=1.2, blur=8, split=5)
        frame = render()
        self.assertEqual(frame.size, (640, 360))
        self.assertEqual(frame.mode, "RGBA")
        self.assertEqual(frame.tobytes(), render().tobytes())
