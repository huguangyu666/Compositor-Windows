import importlib.util
import unittest
from pathlib import Path

import cv2
import numpy as np

spec = importlib.util.spec_from_file_location("fit", Path(__file__).with_name("fit-motion-order.py"))
fit = importlib.util.module_from_spec(spec)
spec.loader.exec_module(fit)


class FitOrderTests(unittest.TestCase):
    def setUp(self):
        self.image = np.zeros((180,320), np.uint8)
        rng = np.random.default_rng(51)
        for x,y in rng.integers([20,30],[300,140],(55,2)):
            cv2.circle(self.image,(int(x),int(y)),4,221,-1)

    def test_no_motion_on_hold(self):
        self.assertIsNone(fit.estimate(self.image,self.image.copy()))

    def test_featureless_region_has_no_motion(self):
        self.assertIsNone(fit.estimate(np.zeros_like(self.image),self.image))

    def test_recovers_position_and_zoom(self):
        matrix = cv2.getRotationMatrix2D((160,90),0,1.045)
        matrix[:,2] += [5,-3]
        scale, shift = fit.estimate(self.image,cv2.warpAffine(self.image,matrix,(320,180)))
        self.assertAlmostEqual(scale,1.045,delta=.005)
        np.testing.assert_allclose(shift,[5,-3],atol=.35)

    def test_overlay_margin_covers_both_axes_and_zoom(self):
        order = [{"layer": "sky", "values": dict(PositionX=640, PositionY=346, ScaleX=1., ScaleY=1.)},
                 {"layer": "sky", "values": dict(PositionX=650, PositionY=360, ScaleX=1.05, ScaleY=1.05)}]
        self.assertEqual(fit.overlay_margins(order,1280,720), {"sky": 45})
        with self.assertRaises(ValueError):
            fit.overlay_margins(order,720,1280)


if __name__ == "__main__":
    unittest.main()
