import importlib.util
import sys
import unittest
from pathlib import Path

import cv2
import numpy as np


spec = importlib.util.spec_from_file_location(
    "shot_fidelity", Path(__file__).with_name("shot-fidelity.py")
)
fidelity = importlib.util.module_from_spec(spec)
sys.modules[spec.name] = fidelity
spec.loader.exec_module(fidelity)


class ShotFidelityMetricTests(unittest.TestCase):
    def test_identical_frames_score_one(self):
        frame = np.zeros((90, 160, 3), np.uint8)
        frame[18:72, 40:120] = (15, 20, 210)
        self.assertAlmostEqual(fidelity.structural_similarity(frame, frame), 1.0, places=5)
        self.assertAlmostEqual(fidelity.edge_similarity(frame, frame), 1.0, places=5)
        self.assertAlmostEqual(
            fidelity.color_histogram_correlation(frame, frame), 1.0, places=5
        )

    def test_palette_metrics_report_red_and_black_regions(self):
        frame = np.zeros((100, 200, 3), np.uint8)
        frame[:, 100:] = (0, 0, 220)
        metrics = fidelity.palette_metrics(frame)
        self.assertAlmostEqual(metrics["red_percent"], 50.0)
        self.assertGreaterEqual(metrics["black_percent"], 49.9)
        self.assertIsNotNone(metrics["red_geometry"])
        self.assertEqual(metrics["red_geometry"]["bbox"], [100, 0, 199, 99])

    def test_geometry_iou_is_relative_to_the_union(self):
        first = {"bbox": [0, 0, 9, 9]}
        second = {"bbox": [5, 0, 14, 9]}
        self.assertAlmostEqual(fidelity.geometry_iou(first, second), 1 / 3, places=5)

    def test_phase_shift_estimates_translation(self):
        image = np.zeros((90, 160, 3), np.uint8)
        cv2.rectangle(image, (30, 20), (70, 60), (255, 255, 255), -1)
        translated = np.zeros_like(image)
        translated[5:, 7:, :] = image[:-5, :-7, :]
        x, y = fidelity.phase_shift(image, translated)
        self.assertAlmostEqual(x, 7.0, delta=0.5)
        self.assertAlmostEqual(y, 5.0, delta=0.5)

    def test_parse_candidate_accepts_explicit_label(self):
        label, path = fidelity.parse_candidate("maker-a=some/video.mp4")
        self.assertEqual(label, "maker-a")
        self.assertEqual(path.as_posix(), "some/video.mp4")

    def test_sanitize_label_removes_unsafe_path_characters(self):
        self.assertEqual(fidelity.sanitize_label("../ Maker A "), "Maker-A")

    def test_motion_statistics_identifies_suppressed_reference_motion(self):
        rows = [
            {"frame": 0, "reference_motion_delta": 0.0, "motion_delta": 0.0},
            {"frame": 1, "reference_motion_delta": 0.2, "motion_delta": 0.2},
            {"frame": 2, "reference_motion_delta": 0.02, "motion_delta": 0.0},
            {"frame": 3, "reference_motion_delta": 0.03, "motion_delta": 0.002},
            {"frame": 4, "reference_motion_delta": 0.001, "motion_delta": 0.001},
        ]

        stats = fidelity.motion_statistics(rows)

        self.assertEqual(stats["reference_motion_frames"], 3)
        self.assertEqual(stats["reproduced_motion_frames"], 2)
        self.assertEqual(stats["suppressed_motion_frames"], 1)
        self.assertAlmostEqual(stats["motion_frame_coverage"], 2 / 3, places=6)
        self.assertEqual(
            [item["frame"] for item in stats["worst_motion_misses"]],
            [2],
        )

    def test_shot_motion_beats_split_at_cuts_and_measure_amplitude(self):
        rows = [
            {"frame": 0, "reference_motion_delta": 0.0, "motion_delta": 0.0},
            {"frame": 1, "reference_motion_delta": 0.01, "motion_delta": 0.01},
            {"frame": 2, "reference_motion_delta": 0.2, "motion_delta": 0.2},
            {"frame": 3, "reference_motion_delta": 0.02, "motion_delta": 0.005},
            {"frame": 4, "reference_motion_delta": 0.04, "motion_delta": 0.032},
            {"frame": 5, "reference_motion_delta": 0.2, "motion_delta": 0.2},
            {"frame": 6, "reference_motion_delta": 0.03, "motion_delta": 0.03},
            {"frame": 7, "reference_motion_delta": 0.001, "motion_delta": 0.001},
        ]

        beats = fidelity.shot_motion_beats(rows)

        self.assertEqual([(beat["start"], beat["end"]) for beat in beats], [(0, 1), (2, 4), (5, 7)])
        self.assertEqual(beats[1]["reference_moving_frames"], 2)
        self.assertAlmostEqual(beats[1]["motion_amplitude_ratio"], 0.616667, places=6)
        self.assertAlmostEqual(beats[1]["motion_amplitude_correlation"], 1.0, places=6)

    def test_motion_beat_flags_require_reference_amplitude_and_timing(self):
        beats = [
            {
                "start": 3,
                "end": 50,
                "reference_moving_frames": 29,
                "motion_amplitude_ratio": 0.62,
                "motion_amplitude_correlation": 0.92,
            },
            {
                "start": 60,
                "end": 75,
                "reference_moving_frames": 8,
                "motion_amplitude_ratio": 2.1,
                "motion_amplitude_correlation": 0.2,
            },
            {
                "start": 80,
                "end": 82,
                "reference_moving_frames": 2,
                "motion_amplitude_ratio": 0.2,
                "motion_amplitude_correlation": None,
            },
            {
                "start": 90,
                "end": 92,
                "reference_moving_frames": 1,
                "motion_amplitude_ratio": 3.0,
                "motion_amplitude_correlation": None,
            },
        ]

        flags = fidelity.motion_beat_flags(beats)

        self.assertEqual(len(flags), 3)
        self.assertIn("amplitude is below", flags[0]["message"])
        self.assertIn("amplitude is above", flags[1]["message"])
        self.assertIn("timing correlation is below", flags[1]["message"])
        self.assertIn("amplitude is below", flags[2]["message"])


    def test_flags_candidate_jitter_on_held_reference_frames(self):
        # Reference holds on frames 1..3; candidate shakes horizontally on held frame 2.
        ref_frames = [np.zeros((280, 320, 3), dtype=np.uint8) for _ in range(5)]
        for idx, frame in enumerate(ref_frames):
            x = 80 if idx < 4 else 140
            cv2.rectangle(frame, (x, 60), (x + 60, 140), (235, 235, 235), -1)
        cand_frames = [frame.copy() for frame in ref_frames]
        cand_frames[2] = np.zeros((280, 320, 3), dtype=np.uint8)
        cv2.rectangle(cand_frames[2], (115, 60), (175, 140), (235, 235, 235), -1)

        reference = fidelity.Clip("reference", Path("ref.mp4"), 320, 280, 30.0, 5, ref_frames)
        candidate = fidelity.Clip("jitter", Path("cand.mp4"), 320, 280, 30.0, 5, cand_frames)
        _, summary = fidelity.compare_clips(reference, candidate)
        self.assertGreaterEqual(summary["hold_frames_count"], 2)
        self.assertGreaterEqual(summary["hold_violations_count"], 1)
        self.assertTrue(any("hold-frame jitter" in flag for flag in summary["automated_flags"]))

    def _make_pan_clip(self, xs: list[int], label: str) -> "fidelity.Clip":
        w, h = 320, 180
        rng = np.random.default_rng(31)
        canvas = np.full((h, w + 160, 3), 25, dtype=np.uint8)
        for _ in range(140):
            px = int(rng.integers(10, w + 150))
            py = int(rng.integers(10, h - 10))
            col = tuple(int(c) for c in rng.integers(80, 235, size=3))
            cv2.circle(canvas, (px, py), int(rng.integers(3, 7)), col, -1)
        frames = [canvas[:, 80 - x : 80 - x + w].copy() for x in xs]
        return fidelity.Clip(label, Path(f"{label}.mp4"), w, h, 30.0, len(frames), frames)

    def test_flags_moving_frame_jitter_and_direction_reversals_when_holds_zero(self):
        # Reference pans steadily (+6px/f), zero hold frames at all; candidate oscillates wildly (+18, -18, +20, -20).
        ref_xs = [0, 6, 12, 18, 24, 30, 36, 42]
        cand_xs = [0, 18, 0, 22, -2, 24, 4, 42]
        reference = self._make_pan_clip(ref_xs, "ref")
        candidate = self._make_pan_clip(cand_xs, "shaky")
        _, summary = fidelity.compare_clips(reference, candidate)
        self.assertEqual(summary["hold_violations_count"], 0)
        self.assertGreaterEqual(summary["jitter_reversal_count"], 3)
        self.assertGreater(summary["mean_jerk_px"], 12.0)
        self.assertTrue(
            any("direction reversals" in flag or "excessive motion jerk" in flag for flag in summary["automated_flags"])
        )

    def test_smooth_candidate_pan_has_zero_jitter_reversal_flags(self):
        xs = [0, 6, 12, 18, 24, 30, 36, 42]
        reference = self._make_pan_clip(xs, "ref")
        candidate = self._make_pan_clip(xs, "smooth")
        _, summary = fidelity.compare_clips(reference, candidate)
        self.assertEqual(summary["jitter_reversal_count"], 0)
        self.assertLess(summary["mean_jerk_px"], 1.5)
        self.assertEqual(summary["excessive_jerk_shots"], [])

    def test_matched_authentic_shake_in_both_ref_and_cand_has_zero_excess_reversals(self):
        shake_xs = [0, 16, -12, 18, -14, 16, 0]
        reference = self._make_pan_clip(shake_xs, "ref")
        candidate = self._make_pan_clip(shake_xs, "cand")
        _, summary = fidelity.compare_clips(reference, candidate)
        self.assertEqual(summary["jitter_reversal_count"], 0)
        self.assertEqual(summary["excessive_jerk_shots"], [])

    def test_smooth_candidate_pan_against_24fps_pulldown_reference_has_zero_hold_violations(self):
        # Reference has 24->30fps single-frame pulldown duplicates at f=2 and f=6 inside a smooth pan;
        # candidate glides smoothly with constant velocity without freezing on pulldown duplicates.
        ref_xs = [0, 5, 5, 10, 15, 20, 20, 25, 30]
        cand_xs = [int(round(30 * t / 8.0)) for t in range(9)]
        reference = self._make_pan_clip(ref_xs, "ref_pulldown")
        candidate = self._make_pan_clip(cand_xs, "cand_smooth")
        _, summary = fidelity.compare_clips(reference, candidate)
        self.assertEqual(summary["hold_frames_count"], 0)
        self.assertEqual(summary["pulldown_frames_count"], 2)
        self.assertEqual(summary["hold_violations_count"], 0)

    def test_analyze_element_motion_fidelity_detects_suppressed_interior_element(self):
        w, h = 320, 240
        bg = np.full((h, w, 3), 24, dtype=np.uint8)
        rng = np.random.default_rng(5)
        for _ in range(120):
            cv2.circle(bg, (int(rng.integers(10, w - 10)), int(rng.integers(10, 180))), 5, (75, 85, 95), -1)

        ref_frames = []
        cand_frames = []
        for t in range(12):
            rf = bg.copy()
            cx = 40 + t * 20
            cv2.rectangle(rf, (cx, 55), (cx + 48, 125), (240, 240, 240), -1)
            cv2.putText(rf, "FLY", (cx + 4, 98), cv2.FONT_HERSHEY_SIMPLEX, 0.5, (20, 20, 220), 2)
            ref_frames.append(rf)

            # Candidate leaves foreground rectangle frozen while camera/BG stays still
            cf = bg.copy()
            cv2.rectangle(cf, (120, 55), (168, 125), (240, 240, 240), -1)
            cv2.putText(cf, "FLY", (124, 98), cv2.FONT_HERSHEY_SIMPLEX, 0.5, (20, 20, 220), 2)
            cand_frames.append(cf)

        reference = fidelity.Clip("ref", Path("r.mp4"), w, h, 30.0, 12, ref_frames)
        candidate = fidelity.Clip("frozen", Path("c.mp4"), w, h, 30.0, 12, cand_frames)
        rows, summary = fidelity.compare_clips(reference, candidate)
        self.assertGreaterEqual(summary["element_motion_beats_checked"], 1)
        self.assertIsNotNone(summary["mean_element_motion_ratio"])
        self.assertLess(summary["mean_element_motion_ratio"], 0.25)
        self.assertEqual(len(summary["suppressed_element_beats"]), 1)

    def test_per_shot_fidelity_flags_washed_out_flat_and_missing_crimson_shots(self):
        w, h = 320, 180
        ref_frames = []
        cand_frames = []
        # Shot 1 (0..7): high-contrast black & crimson red punch
        for _ in range(8):
            rf = np.zeros((h, w, 3), dtype=np.uint8)
            cv2.rectangle(rf, (40, 20), (280, 160), (20, 20, 225), -1)  # BGR crimson
            ref_frames.append(rf)
            cf = np.full((h, w, 3), 125, dtype=np.uint8)  # flat washed-out gray!
            cand_frames.append(cf)

        reference = fidelity.Clip("ref", Path("r.mp4"), w, h, 30.0, 8, ref_frames)
        candidate = fidelity.Clip("washed", Path("c.mp4"), w, h, 30.0, 8, cand_frames)
        spans = [{"shotId": "S24", "startFrame": 0, "endFrameExclusive": 8}]
        _, summary = fidelity.compare_clips(reference, candidate, shot_spans=spans)
        self.assertFalse(summary["visual_gate_pass"])
        self.assertEqual(summary["flat_washed_out_shots"], ["S24"])
        self.assertEqual(summary["missing_crimson_shots"], ["S24"])
        self.assertEqual(summary["per_shot_fidelity"][0]["shotId"], "S24")
        self.assertIn("flat_washed_out_shot", summary["per_shot_fidelity"][0]["flags"])
        self.assertIn("missing_crimson_punch", summary["per_shot_fidelity"][0]["flags"])

    def test_summarize_motion_beats_and_compare_clips_fail_on_systematic_beat_failures(self):
        # 10 checked motion beats with negative correlation and collapsed amplitude.
        beats = [
            {
                "start": i * 10,
                "end": i * 10 + 9,
                "reference_moving_frames": 5,
                "motion_amplitude_ratio": 0.35,
                "motion_amplitude_correlation": -0.65,
            }
            for i in range(10)
        ]
        gate = fidelity.summarize_motion_beats(
            beats,
            reference_motion_frames=50,
            motion_frame_coverage=0.90,
            mean_motion_vector_error=2.0,
        )
        self.assertEqual(gate["motion_beats_checked"], 10)
        self.assertEqual(gate["bad_timing_beats"], 10)
        self.assertEqual(gate["bad_amp_beats"], 10)
        self.assertEqual(gate["negative_corr_beats"], 10)
        self.assertAlmostEqual(gate["beat_failure_rate"], 1.0, places=5)
        self.assertAlmostEqual(gate["mean_beat_correlation"], -0.65, places=5)
        self.assertTrue(gate["motion_beats_blocker"])

        # End-to-end clip test with 10 hard-cut beats where reference moves smoothly in each beat
        # and candidate reverses/collapses timing across beats -> visual_gate_pass must be False.
        w, h = 160, 90
        ref_frames = []
        cand_frames = []
        for b in range(10):
            base_color = (20, 20, 210) if b % 2 == 0 else (210, 20, 20)
            #Accelerating x shifts per beat in reference: 0, 2, 7, 17
            ref_xs = [20, 22, 27, 37]
            #Decelerating/static in candidate: 20, 30, 31, 31 (negative corr + wrong amplitude)
            cand_xs = [20, 32, 33, 33]
            for rx, cx in zip(ref_xs, cand_xs):
                rf = np.zeros((h, w, 3), dtype=np.uint8)
                cf = np.zeros((h, w, 3), dtype=np.uint8)
                cv2.rectangle(rf, (rx, 15), (rx + 50, 75), base_color, -1)
                cv2.rectangle(cf, (cx, 15), (cx + 50, 75), base_color, -1)
                ref_frames.append(rf)
                cand_frames.append(cf)

        reference = fidelity.Clip("ref", Path("r.mp4"), w, h, 30.0, len(ref_frames), ref_frames)
        candidate = fidelity.Clip("bad_beats", Path("c.mp4"), w, h, 30.0, len(cand_frames), cand_frames)
        _, summary = fidelity.compare_clips(reference, candidate)
        self.assertGreaterEqual(summary["motion_beats_checked"], 4)
        self.assertGreater(summary["beat_failure_rate"], 0.50)
        self.assertIn("negative_corr_beats", summary)
        self.assertIn("mean_beat_correlation", summary)
        self.assertTrue(summary["motion_beats_blocker"])
        self.assertFalse(summary["visual_gate_pass"])

    def test_compare_clips_fails_gate_when_many_moving_frames_have_collapsed_coverage(self):
        # 16 moving frames in reference (>= 12), candidate frozen -> coverage < 0.65 -> blocker & fail.
        import tempfile

        ref_xs = [i * 5 for i in range(16)]
        cand_xs = [0] * 16
        reference = self._make_pan_clip(ref_xs, "ref")
        candidate = self._make_pan_clip(cand_xs, "frozen")
        _, summary = fidelity.compare_clips(reference, candidate)
        self.assertGreaterEqual(summary["reference_motion_frames"], 12)
        self.assertLess(summary["motion_frame_coverage"], 0.65)
        self.assertTrue(summary["motion_beats_blocker"])
        self.assertFalse(summary["visual_gate_pass"])

        with tempfile.TemporaryDirectory() as tmp:
            out_dir = Path(tmp)
            fidelity.render_report(out_dir, reference, [candidate], [summary])
            review_md = (out_dir / "review.md").read_text(encoding="utf-8")
            self.assertIn("motion_beats_blocker=YES", review_md)
            self.assertIn("Visual quality gate: FAIL", review_md)


if __name__ == "__main__":
    unittest.main()
