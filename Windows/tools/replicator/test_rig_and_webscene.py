"""Synthetic end-to-end checks for the replicator fitters.

Only unittest, base64, cv2 and numpy are imported so the suite runs in the
same minimal environment as the production tools.
"""

import base64
import unittest

import cv2
import numpy as np

from Windows.tools.replicator.assets_closed_loop import composite_score
from Windows.tools.replicator.puppet_fitter import (
    _safe_scale,
    auto_place_control_pins,
    fit_puppet_mesh_beat,
    min_signed_area_ratio,
)
from Windows.tools.replicator.rigid_fitter import fit_rigid_beat
from Windows.tools.replicator.webscene_fitter import fit_webscene_beat

SIZE = 128


def _first(res, *keys, default=None):
    for key in keys:
        if isinstance(res, dict) and key in res:
            return res[key]
    return default


def _score(pred, target, mask=None):
    pred = np.asarray(pred, dtype=np.uint8)
    target = np.asarray(target, dtype=np.uint8)
    return float(composite_score(pred, target, mask)["score"])


def _mean_score(preds, targets, mask=None):
    return float(np.mean([_score(p, t, mask) for p, t in zip(preds, targets)]))


def _pin_xy(pin):
    if isinstance(pin, dict):
        for key in ("pos", "point", "xy", "position", "center"):
            if key in pin:
                return np.asarray(pin[key], dtype=np.float64)[:2]
        return np.array([pin.get("x", 0.0), pin.get("y", 0.0)], dtype=np.float64)
    return np.asarray(pin, dtype=np.float64).reshape(-1)[:2]


def _normalize_pins(pins):
    if isinstance(pins, np.ndarray) and pins.ndim == 1 and pins.size % 2 == 0:
        return pins.reshape(-1, 2)
    return pins


class RigidAndWebSceneTest(unittest.TestCase):
    def test_featureless_region_does_not_invent_camera_motion(self):
        blank = np.zeros((128, 128, 3), np.uint8)
        for level in [0, 120]:
            image = blank + level
            result = fit_rigid_beat([image] * 9, image)
            self.assertTrue(all(key["dx"] == key["dy"] == 0 for key in result["bgKeyframes"]))

    def test_masked_out_motion_does_not_drive_phase_fallback(self):
        image = np.zeros((128, 128, 3), np.uint8)
        image[5:25, 5:25] = 255
        mask = np.ones(image.shape[:2], np.uint8)
        mask[48:112, 48:112] = 0
        result = fit_rigid_beat([np.roll(image, i*4, axis=1) for i in range(9)], image, ui_mask=mask)
        self.assertTrue(all(key["dx"] == key["dy"] == 0 for key in result["bgKeyframes"]))


    def test_rigid_similarity_tracking_ignores_ui_mask(self):
        yy, xx = np.mgrid[0:SIZE, 0:SIZE]
        plate = np.dstack(
            [
                (xx * 2) % 256,
                (yy * 2) % 256,
                ((xx + yy) * 3) % 256,
            ]
        ).astype(np.uint8)
        cv2.rectangle(plate, (16, 16), (60, 60), (255, 255, 255), -1)
        cv2.circle(plate, (94, 42), 17, (0, 255, 255), -1)
        cv2.line(plate, (8, 112), (120, 72), (10, 10, 10), 5)
        cv2.putText(plate, "A7", (26, 100), cv2.FONT_HERSHEY_SIMPLEX, 1.0, (0, 0, 0), 2, cv2.LINE_AA)

        def warp(t):
            matrix = cv2.getRotationMatrix2D((SIZE / 2, SIZE / 2), t * 3.0, 1.0)
            matrix[:, 2] += (t * 3.0, -t * 2.0)
            return cv2.warpAffine(
                plate, matrix, (SIZE, SIZE),
                flags=cv2.INTER_LINEAR, borderMode=cv2.BORDER_REFLECT,
            )

        ui_mask = np.zeros((SIZE, SIZE), np.uint8)
        ui_mask[0:26, 86:128] = 255
        frames = []
        for t in range(5):
            frame = warp(t)
            frame[2:24, 90:126] = (30, 30, 200)
            cv2.putText(frame, "UI", (94, 19), cv2.FONT_HERSHEY_SIMPLEX, 0.45, (255, 255, 255), 1, cv2.LINE_AA)
            frames.append(frame)

        clean_mid = warp(2)
        res = fit_rigid_beat(frames, clean_mid, ui_mask=ui_mask, fps=24.0)
        preds = _first(res, "predictedFrames", "renderedFrames", "frames", "rigidFrames")
        self.assertIsNotNone(preds)
        self.assertEqual(len(preds), 5)
        self.assertGreater(_mean_score(preds, frames, ui_mask), 0.88)

    def test_puppet_auto_pins_bbw_render_and_v19_no_fold_guard(self):
        height = width = 160
        yy, xx = np.mgrid[0:height, 0:width]
        bg = np.dstack(
            [
                np.clip(40 + yy * 0.9, 0, 255),
                np.clip(60 + xx * 0.6, 0, 255),
                np.clip(90 + (xx + yy) * 0.4, 0, 255),
            ]
        ).astype(np.uint8)

        def make_fg(angle_deg):
            alpha = np.zeros((height, width), np.uint8)
            cv2.rectangle(alpha, (64, 34), (98, 102), 255, -1)
            elbow = (81, 100)
            rad = np.deg2rad(angle_deg)
            tip = (int(round(elbow[0] + 54 * np.sin(rad))), int(round(elbow[1] + 54 * np.cos(rad))))
            cv2.line(alpha, elbow, tip, 255, 30, cv2.LINE_AA)
            cv2.circle(alpha, elbow, 16, 255, -1, cv2.LINE_AA)
            fg = np.zeros((height, width, 4), np.uint8)
            fg[..., :3] = (30, 180, 240)
            fg[..., 3] = alpha
            return fg

        def over(background, fg):
            alpha = fg[..., 3:4].astype(np.float32) / 255.0
            out = fg[..., :3].astype(np.float32) * alpha + background.astype(np.float32) * (1.0 - alpha)
            return np.clip(out, 0, 255).astype(np.uint8)

        fgs = [make_fg(i * 15.0) for i in range(5)]
        frames = [over(bg, fg) for fg in fgs]
        fg_mid = fgs[2]

        res = fit_puppet_mesh_beat(frames, bg, fg_mid, num_pins=6, target_vertices=900)
        pins = _normalize_pins(auto_place_control_pins(fg_mid, num_pins=6))
        self.assertGreaterEqual(len(pins), 4)
        for pin in pins:
            px, py = np.round(_pin_xy(pin)).astype(int)
            self.assertGreater(int(fg_mid[py, px, 3]), 200)

        verts = np.asarray(res["restVerts"], dtype=np.float64)
        faces = np.asarray(res["faces"], dtype=np.int32)
        weights_mat = np.asarray(res["weights"], dtype=np.float64)
        payload = res["meshPayload"]
        self.assertEqual(len(payload["vertices"]), len(verts) * 2)

        large_pin_offset = np.zeros_like(np.asarray(res["restPins"], dtype=np.float64))
        large_pin_offset[0] = (80.0, -80.0)
        scale = float(_safe_scale(verts, faces, weights_mat, large_pin_offset, floor=0.21))
        self.assertGreaterEqual(
            min_signed_area_ratio(verts, verts + weights_mat @ (large_pin_offset * scale), faces),
            0.21,
        )

        self.assertEqual(int(payload["poseCount"]), 2)
        pin_anim = payload["pinAnimation"]
        weights = base64.b64decode(pin_anim["weights"])
        self.assertEqual(len(weights), len(verts) * len(res["restPins"]) * 4)
        self.assertEqual(len(pin_anim["pins"][0]["keys"]), 5)

        rendered = _first(res, "renderedFrames", "predictedFrames", "frames")
        self.assertEqual(len(rendered), 5)
        self.assertGreater(_mean_score(rendered, frames), 0.82)

    def test_webscene_vector_glow_and_edge_canvas_render(self):
        yy, xx = np.mgrid[0:SIZE, 0:SIZE]
        ramp = (yy / float(SIZE - 1))[..., None]
        backgrounds = []
        base = np.zeros((SIZE, SIZE, 3), np.float32)
        base[..., 0] = 140 + 90 * ramp[..., 0]
        base[..., 1] = 40 + 55 * ramp[..., 0]
        base[..., 2] = 175 + 60 * ramp[..., 0]
        backgrounds.append(base)

        dist = np.sqrt((xx - SIZE / 2) ** 2 + (yy - SIZE / 2) ** 2)
        glow = (np.clip(1.0 - dist / 40.0, 0.0, 1.0) ** 2 * 110.0)[..., None]
        frames = []
        for i in range(5):
            frame = backgrounds[0] + glow
            center = (34 + i * 11, 66 - i * 2)
            points = []
            for k in range(6):
                angle = np.deg2rad(i * 8.0 + k * 60.0)
                points.append(
                    [
                        int(round(center[0] + 23 * np.cos(angle))),
                        int(round(center[1] + 23 * np.sin(angle))),
                    ]
                )
            frame = np.clip(frame, 0, 255).astype(np.uint8)
            cv2.fillPoly(frame, [np.asarray(points, np.int32)], (0, 235, 255), cv2.LINE_AA)
            frames.append(frame)

        res = fit_webscene_beat(frames, fps=24.0)
        scene = res["webScene"]
        html = scene["html"]
        rendered = res["renderedFrames"]
        self.assertLess(len(html.encode("utf-8")), 262144)
        self.assertEqual(len(rendered), 5)
        self.assertIn("window.renderFrame", html)
        self.assertGreater(_mean_score(rendered, frames), 0.80)

    def test_webscene_independent_multi_object_motion_and_color_shift(self):
        frames = []
        for t in range(6):
            frame = np.full((SIZE, SIZE, 3), (16, 22, 42), np.uint8)
            mix = t / 5.0
            color_a = tuple(
                int(round(start + (end - start) * mix))
                for start, end in zip((40, 120, 250), (245, 50, 40))
            )
            cv2.circle(frame, (30 + 9 * t, 36), 14, color_a, -1, cv2.LINE_AA)
            cv2.circle(frame, (96 - 7 * t, 84 + 3 * t), 13, (250, 220, 40), -1, cv2.LINE_AA)
            frames.append(frame)

        res = fit_webscene_beat(frames, fps=24.0)
        rendered = res["renderedFrames"]
        self.assertEqual(len(rendered), 6)
        self.assertGreater(_mean_score(rendered, frames), 0.78)


if __name__ == "__main__":
    unittest.main()
