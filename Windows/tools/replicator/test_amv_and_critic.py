"""Unit tests for AMV dynamics analysis, shutter blur, duotone silhouette extraction, redraw crop math, and MiMo HUD packaging."""

from __future__ import annotations

import tempfile
import unittest
from pathlib import Path

import cv2
import imageio_ffmpeg
import numpy as np

from Windows.tools.replicator.amv_dynamics import (
    analyze_reference_dynamics,
    compute_impact_shake,
    eval_piecewise_smooth,
    extract_duotone_silhouette_layers,
    render_shutter_blur,
)
from Windows.tools.replicator.mimo_video_critic import build_slowmo_hud_video
from Windows.tools.replicator.rtoc_redraw import compute_3to2_crop_box


class AmvAndCriticTests(unittest.TestCase):
    def test_analyze_reference_dynamics_detects_whip_holds_and_color_drop(self) -> None:
        h, w = 180, 320
        frames = []
        base = np.zeros((h, w, 3), dtype=np.uint8)
        for gx in range(0, w, 24):
            cv2.rectangle(base, (gx, 0), (gx + 10, h), (70, 90, 120), -1)
        cv2.circle(base, (160, 90), 34, (180, 180, 220), -1)
        # Frames 0..4: hold; Frame 5..6: fast horizontal whip; Frame 7..9: hold; Frame 10: crimson color drop
        for i in range(12):
            if i <= 4:
                fr = base.copy()
            elif i == 5:
                fr = np.roll(base, 14, axis=1)
            elif i == 6:
                fr = np.roll(base, 28, axis=1)
            elif i <= 9:
                fr = np.roll(base, 28, axis=1)
            else:
                fr = np.roll(base, 28, axis=1)
                fr[..., 0] = 240
                fr[..., 1] = 10
                fr[..., 2] = 10
            frames.append(fr)

        report = analyze_reference_dynamics(frames)
        self.assertEqual(report["frameCount"], 12)
        self.assertIn(5, report["whipFrames"])
        self.assertIn(1, report["holdFrames"])
        self.assertIn(8, report["holdFrames"])
        self.assertIn(10, report["colorDropFrames"])

    def test_shutter_blur_sharp_on_hold_and_smooth_on_fast_motion(self) -> None:
        def render_box(tf: float) -> np.ndarray:
            canvas = np.zeros((64, 128, 3), dtype=np.uint8)
            x0 = int(round(20 + tf * 24.0))
            cv2.rectangle(canvas, (max(0, x0), 16), (min(127, x0 + 24), 48), (255, 255, 255), -1)
            return canvas

        sharp = render_shutter_blur(render_box, 1.0, velocity_hint=0.0)
        blurred = render_shutter_blur(render_box, 1.0, velocity_hint=0.25, shutter_angle=0.8)
        # Sharp frame has binary 0/255 values; blurred frame has intermediate gray trail pixels
        self.assertEqual(int(np.sum((sharp[..., 0] > 10) & (sharp[..., 0] < 245))), 0)
        self.assertGreater(int(np.sum((blurred[..., 0] > 10) & (blurred[..., 0] < 245))), 200)

    def test_duotone_silhouette_seals_red_perimeter_without_bleeding_black(self) -> None:
        h, w = 120, 160
        art = np.zeros((h, w, 3), dtype=np.uint8)
        # Right half red wall, left half pure black sky
        art[:, 80:] = (240, 4, 10)
        # Black/white character standing across boundary x=60..100, y=30..100
        fg_alpha = np.zeros((h, w), dtype=np.uint8)
        fg_alpha[30:100, 60:100] = 255
        art[30:100, 60:100] = (20, 20, 20)

        mask, bg_rgb = extract_duotone_silhouette_layers(art, fg_alpha, chroma_channel=0)
        # Perimeter touching red on right (x=95, y=60) must be sealed solid red (1.0)
        self.assertGreater(float(mask[60, 95]), 0.95)
        # Far upper-left pure black sky (x=10, y=10) must remain strictly black (0.0)
        self.assertEqual(float(mask[10, 10]), 0.0)
        self.assertEqual(tuple(int(c) for c in bg_rgb[10, 10]), (0, 0, 0))

    def test_compute_3to2_crop_box_and_impact_shake(self) -> None:
        y0, crop_h = compute_3to2_crop_box(1280, 720, pad_top=96, pad_bot=37, out_w=1536, out_h=1024)
        self.assertEqual(crop_h, 864)
        self.assertGreater(y0, 95)
        self.assertLess(y0, 130)

        self.assertEqual(eval_piecewise_smooth(0.0, [(0.0, 1.0), (10.0, 2.0)]), 1.0)
        self.assertAlmostEqual(eval_piecewise_smooth(5.0, [(0.0, 1.0), (10.0, 2.0)]), 1.5, places=4)
        self.assertEqual(compute_impact_shake(-1.0), (0.0, 0.0, 0.0))
        dx, dy, rot = compute_impact_shake(0.5, amp_xy=10.0, amp_rot=1.5)
        self.assertGreater(abs(dx) + abs(dy) + abs(rot), 0.1)

    def test_build_slowmo_hud_video_preserves_every_frame(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            src = Path(td) / "src.mp4"
            hud = Path(td) / "hud.mp4"
            writer = imageio_ffmpeg.write_frames(
                str(src), (320, 180), fps=30.0, codec="libx264", pix_fmt_in="rgb24", pix_fmt_out="yuv420p"
            )
            writer.send(None)
            for i in range(15):
                fr = np.full((180, 320, 3), i * 10, dtype=np.uint8)
                writer.send(fr.tobytes())
            writer.close()

            meta = build_slowmo_hud_video(src, hud, mode="compare", max_frames=30, target_fps_playback=10.0)
            self.assertEqual(meta["frameCount"], 15)
            self.assertEqual(meta["slowmoFps"], 10.0)
            cap = cv2.VideoCapture(str(hud))
            self.assertEqual(int(cap.get(cv2.CAP_PROP_FRAME_COUNT)), 15)
            cap.release()


if __name__ == "__main__":
    unittest.main()
