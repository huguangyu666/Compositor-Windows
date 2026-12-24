"""Closed-loop visual refinement tests on synthetic frames."""

import tempfile
import unittest
from unittest.mock import patch

import cv2
import numpy as np

from Windows.tools.replicator import visual_diff_loop
from Windows.tools.replicator.diff_diagnostics import diagnose_beat_frames, save_diff_heatmap
from Windows.tools.replicator.puppet_fitter import fit_puppet_mesh_beat, min_signed_area_ratio, render_puppet_frame
from Windows.tools.replicator.rigid_fitter import fit_rigid_beat, render_rigid_frame


def _pins(track):
    return np.asarray([[p["x"], p["y"]] for p in track], dtype=np.float64)


class VisualDiffLoopTest(unittest.TestCase):
    def test_diagnose_identifies_worst_frame_and_writes_heatmap(self):
        height, width = 64, 96
        rng = np.random.default_rng(4)
        base = rng.integers(0, 256, (height, width, 3), dtype=np.uint8)
        targets = [base.copy() for _ in range(3)]
        rendered = [base.copy() for _ in range(3)]
        rendered[1][: height // 2, width // 2:] = 255 - rendered[1][: height // 2, width // 2:]

        diag = diagnose_beat_frames(rendered, targets)
        self.assertEqual(diag["worstFrameIndex"], 1)
        self.assertEqual(diag["topErrorRegion"], (width // 2, 0, width, height // 2))

        with tempfile.TemporaryDirectory() as folder:
            path = save_diff_heatmap(rendered[1], targets[1], f"{folder}/heatmap.png")
            strip = cv2.imread(str(path), cv2.IMREAD_UNCHANGED)
        self.assertIsNotNone(strip)
        self.assertEqual(strip.shape[0], height)
        self.assertEqual(strip.shape[1], 3 * width)

    def test_rigid_closed_loop_improves_shifted_keyframe(self):
        height, width = 96, 112
        rng = np.random.default_rng(7)
        plate = cv2.GaussianBlur(
            rng.integers(0, 256, (height, width, 3), dtype=np.uint8), (5, 5), 0
        )
        frames = []
        for t in range(3):
            matrix = np.float32([[1, 0, 3 * t], [0, 1, -2 * t]])
            frames.append(cv2.warpAffine(plate, matrix, (width, height), flags=cv2.INTER_LINEAR,
                                         borderMode=cv2.BORDER_REPLICATE))

        fit = fit_rigid_beat(frames, frames[1], fps=24.0)
        fit["bgKeyframes"][1]["dx"] += 4.0
        fit["renderedFrames"][1] = render_rigid_frame(frames[1], None, fit["bgKeyframes"][1], None)
        result = visual_diff_loop.refine_beat_closed_loop(
            {"frames": frames}, {"bgRgb": frames[1]}, fit,
            max_rounds=4, target_score=0.999,
        )
        self.assertTrue(result["improved"])
        self.assertGreater(result["finalScore"], result["initialScore"] + 0.03)
        self.assertGreaterEqual(result["ratchetAccepted"], 1)

    def test_puppet_closed_loop_improves_while_preserving_min_area_ratio(self):
        height, width = 140, 120
        yy, xx = np.mgrid[0:height, 0:width]
        bg = np.dstack([
            np.clip(35 + yy * 0.8, 0, 255),
            np.clip(50 + xx * 0.7, 0, 255),
            np.clip(80 + (xx + yy) * 0.4, 0, 255),
        ]).astype(np.uint8)

        def make_fg(angle):
            alpha = np.zeros((height, width), np.uint8)
            cv2.rectangle(alpha, (48, 28), (72, 92), 255, -1)
            rad = np.deg2rad(angle)
            tip = (int(round(60 + 48 * np.sin(rad))), int(round(90 + 48 * np.cos(rad))))
            cv2.line(alpha, (60, 90), tip, 255, 24, cv2.LINE_AA)
            cv2.circle(alpha, (60, 90), 15, 255, -1, cv2.LINE_AA)
            fg = np.zeros((height, width, 4), np.uint8)
            fg[..., :3] = (25, 170, 235)
            fg[..., 3] = alpha
            return fg

        def over(background, fg):
            alpha = fg[..., 3:4].astype(np.float32) / 255.0
            return np.clip(fg[..., :3].astype(np.float32) * alpha + background.astype(np.float32) * (1 - alpha),
                           0, 255).astype(np.uint8)

        fgs = [make_fg(angle) for angle in (45, 80, 115)]
        frames = [over(bg, fg) for fg in fgs]
        fit = fit_puppet_mesh_beat(frames, bg, fgs[1], num_pins=6, target_vertices=900)
        pins = _pins(fit["pinTracks"][0])
        pins[0] += (4.0, -3.0)
        fit["pinTracks"][0] = [{"x": float(x), "y": float(y)} for x, y in pins]
        key = fit["meshPayload"]["pinAnimation"]["pins"][0]["keys"][0]
        key.update({"frame": 0, "x": float(pins[0, 0]), "y": float(pins[0, 1])})
        fit["renderedFrames"][0] = render_puppet_frame(
            fgs[1], bg, fit["restVerts"], fit["faces"], fit["weights"], pins, fit["restPins"]
        )

        result = visual_diff_loop.refine_beat_closed_loop(
            {"frames": frames}, {"bgRgb": bg, "fgRgba": fgs[1]}, fit,
            max_rounds=2, target_score=0.9999,
        )
        self.assertGreaterEqual(result["finalScore"], result["initialScore"])
        refined = result["fitResult"]
        verts = np.asarray(refined["restVerts"], dtype=np.float64)
        weights = np.asarray(refined["weights"], dtype=np.float64)
        rest = np.asarray(refined["restPins"], dtype=np.float64)
        for track in refined["pinTracks"]:
            deformed = verts + weights @ (_pins(track) - rest)
            self.assertGreaterEqual(min_signed_area_ratio(verts, deformed, refined["faces"]), 0.20)
        first_key = refined["meshPayload"]["pinAnimation"]["pins"][0]["keys"][0]
        self.assertIsInstance(first_key, dict)
        self.assertIn("x", first_key)

    def test_monotone_ratchet_rejects_regression(self):
        height, width = 48, 64
        rng = np.random.default_rng(11)
        target = rng.integers(0, 256, (height, width, 3), dtype=np.uint8)
        rendered = target.copy()
        rendered[8:20, 6:22] = 0
        fit = {
            "route": "rigid",
            "bgKeyframes": [{"dx": 0.0, "dy": 0.0, "rotationDeg": 0.0, "scale": 1.0}],
            "renderedFrames": [rendered],
        }

        def degrade(cand_fit, resolved_assets, targets, ui_mask, target_score):
            cand_fit["renderedFrames"] = [np.zeros_like(targets[0])]
            return cand_fit

        with patch.object(visual_diff_loop, "refine_rigid_round", side_effect=degrade):
            result = visual_diff_loop.refine_beat_closed_loop(
                {"frames": [target]}, {"bgRgb": target}, fit,
                max_rounds=2, target_score=0.9999,
            )
        self.assertEqual(result["ratchetRejected"], 1)
        self.assertEqual(result["ratchetAccepted"], 0)
        self.assertFalse(result["improved"])
        self.assertEqual(result["finalScore"], result["initialScore"])


if __name__ == "__main__":
    unittest.main()
