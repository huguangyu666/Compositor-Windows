import importlib.util
import json
import tempfile
import unittest
from pathlib import Path

spec = importlib.util.spec_from_file_location("motion", Path(__file__).with_name("shot-motion-feedback.py"))
motion = importlib.util.module_from_spec(spec)
spec.loader.exec_module(motion)


class MotionFeedbackTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.candidate = dict(label="edit", decoded_frames=4, technical_pass=True, visual_gate_pass=False,
                              per_shot_fidelity=[dict(shotId=str(i), startFrame=i, endFrameExclusive=i+2,
                                                      mean_ssim=.8, mean_edge_dice=.7) for i in (0, 2)])
        self.csv = self.root / "metrics.csv"
        self.csv.write_text("candidate,frame,ssim,mae,motion_delta,reference_motion_delta\n"
                            "edit,0,.9,.1,0,0\nedit,1,.7,.2,0,.4\n"
                            "edit,2,.6,.3,0,.99\nedit,3,.9,.1,.5,.5\n")

    def read(self):
        (self.root / "summary.json").write_text(json.dumps(
            dict(reference=dict(decoded_frames=4, fps=30), candidates=[self.candidate])))
        return motion.feedback(self.root, "edit")

    def test_cut_is_excluded_from_motion_but_kept_for_visual_review(self):
        result = self.read()
        self.assertFalse(result["visualGate"])
        first, second = result["shots"]
        self.assertEqual(first["inspectMotionFrames"], [1])
        self.assertEqual(second["motionRatioExcludingCut"], 1)
        self.assertEqual(second["worstVisualFrame"], 2)

    def test_incomplete_candidate_is_rejected(self):
        self.candidate["decoded_frames"] = 2
        with self.assertRaises(ValueError):
            self.read()

    def test_duplicate_frame_is_rejected(self):
        self.csv.write_text(self.csv.read_text().replace("edit,3,", "edit,2,"))
        with self.assertRaises(ValueError):
            self.read()

    def test_gap_in_plan_is_rejected(self):
        self.candidate["per_shot_fidelity"][1]["startFrame"] = 3
        with self.assertRaises(ValueError):
            self.read()

    def test_active_layers_respect_out_point_and_skip_audio(self):
        manifest = {"layers": [{"id": "one", "name": "Wing"}],
                    "timeline": {"durationFrames": 4, "framesPerSecond": 30, "tracks": [
                        {"layerID": "one", "inFrame": 0, "outFrame": 2,
                         "positionX": [{"frame": 1, "value": 30}]},
                        {"layerID": "audio", "media": {"assetId": "sound"}}]}}
        (self.root / "manifest.json").write_text(json.dumps(manifest))
        first, second = motion.attach_layers(self.read(), self.root)["shots"]
        self.assertEqual(first["editableLayers"][0]["channels"]["positionX"]["keysAtReviewFrames"], [1])
        self.assertEqual(second["editableLayers"], [])

    def test_regression_survives_reordered_motion_priority(self):
        before, after = self.read(), self.read()
        after["shots"].reverse()
        after["shots"][0]["meanSSIM"] -= .1
        after["shots"][1]["meanSSIM"] += .1
        result = motion.compare_shots(after, before)
        self.assertEqual(result["reviewRegressions"], ["2"])
        self.assertEqual(result["shots"][0]["delta"]["meanSSIM"], -.1)

    def test_saved_track_contract(self):
        manifest = {"layers": [{"id": "a", "name": "Star"}],
                    "timeline": {"durationFrames": 4, "tracks": [
                        {"layerID": "a", "inFrame": 1, "outFrame": 3,
                         "scaleX": [{"frame": 1}, {"frame": 3}]}]}}
        spec = {"layer": "Star", "in": 1, "outExclusive": 3, "keys": {"scaleX": [1]}}
        self.assertEqual(motion.check_expected_tracks(manifest, [spec]), ["Star"])
        for change in [{"layer": "Missing"}, {"outExclusive": 4}, {"keys": {"scaleX": [3]}},
                       {"keys": {"scaleY": [1]}}, {"keys": {"scaleX": [2]}}]:
            with self.subTest(change=change), self.assertRaises(ValueError):
                motion.check_expected_tracks(manifest, [spec | change])
        manifest["layers"][0]["isVisible"] = False
        with self.assertRaises(ValueError):
            motion.check_expected_tracks(manifest, [spec])
        with self.assertRaises(ValueError):
            motion.check_expected_tracks(manifest, [])

    def test_comparison_rejects_cut_change(self):
        before, after = self.read(), self.read()
        after["shots"][0]["endExclusive"] -= 1
        with self.assertRaises(ValueError):
            motion.compare_shots(after, before)

    def test_mismatched_clock_is_rejected(self):
        (self.root / "manifest.json").write_text(json.dumps(
            {"timeline": {"durationFrames": 4, "framesPerSecond": 60}}))
        with self.assertRaises(ValueError):
            motion.attach_layers(self.read(), self.root)


if __name__ == "__main__":
    unittest.main()
