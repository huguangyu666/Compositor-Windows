import importlib.util
import sys
import unittest
from pathlib import Path

import cv2
import numpy as np


spec = importlib.util.spec_from_file_location(
    "motion_retarget", Path(__file__).with_name("motion_retarget.py")
)
mr = importlib.util.module_from_spec(spec)
sys.modules[spec.name] = mr
spec.loader.exec_module(mr)


def make_textured_card_frames(
    shifts: list[tuple[float, float]],
    sub_y: int = 160,
    size: tuple[int, int] = (240, 200),
) -> list[np.ndarray]:
    w, h = size
    base = np.zeros((h, w, 3), dtype=np.uint8)
    rng = np.random.default_rng(7)
    noise = rng.integers(10, 40, size=(h, w, 3), dtype=np.uint8)
    base += noise
    frames = []
    for dx, dy in shifts:
        img = base.copy()
        cx, cy = int(round(90 + dx)), int(round(75 + dy))
        cv2.rectangle(img, (cx - 28, cy - 22), (cx + 28, cy + 22), (240, 240, 240), -1)
        cv2.circle(img, (cx - 12, cy - 8), 6, (210, 20, 20), -1)
        cv2.putText(img, "HERO", (cx - 24, cy + 12), cv2.FONT_HERSHEY_SIMPLEX, 0.45, (15, 15, 15), 2)
        # Simulated subtitle flicker in bottom band (must be ignored by cadence & tracker)
        cv2.putText(img, f"SUB {dx}", (20, sub_y + 24), cv2.FONT_HERSHEY_SIMPLEX, 0.5, (255, 255, 255), 2)
        frames.append(img)
    return frames


class MotionRetargetTests(unittest.TestCase):
    def test_stage1_cadence_ignores_subtitle_flicker_and_detects_holds(self):
        # Holds on t=1, 2, 4, 5 while subtitle text changes every frame
        shifts = [(0, 0), (0, 0), (0, 0), (24, 0), (24, 0), (24, 0), (48, 0)]
        frames = make_textured_card_frames(shifts, sub_y=160)
        plan = mr.analyze_reference_cadence(frames, shots=[("S01", 0, 6)], sub_y=160)
        self.assertEqual(plan["holds"], [1, 2, 4, 5])
        self.assertEqual(plan["eval_local"]["S01"], [0, 3, 6])

    def test_hold_gated_flow_keeps_held_frames_exact_and_tracks_pan(self):
        shifts = [(0.0, 0.0), (0.0, 0.0), (14.0, 6.0), (14.0, 6.0), (28.0, 12.0)]
        frames = make_textured_card_frames(shifts, sub_y=160)
        traj = mr.track_hold_gated_flow(frames, holds={1, 3}, seed_box=(90.0, 75.0, 120.0, 100.0), sub_y=160)
        self.assertEqual(len(traj), 5)
        self.assertEqual(traj[1]["px"], traj[0]["px"])
        self.assertEqual(traj[1]["py"], traj[0]["py"])
        self.assertEqual(traj[3]["px"], traj[2]["px"])
        self.assertEqual(traj[3]["py"], traj[2]["py"])
        self.assertGreater(traj[2]["px"] - traj[0]["px"], 8.0)
        self.assertGreater(traj[4]["px"] - traj[2]["px"], 8.0)

    def test_verify_retarget_manifest_flags_hold_jitter_and_reversal(self):
        eval_local = {"S01": [0, 2]}
        holds = {"S01": {1, 3}}
        bad_tracks = {
            "S01_cam": [
                {"f": 0, "px": 100.0, "scale": 1.0},
                {"f": 1, "px": 105.0, "scale": 1.0},
                {"f": 2, "px": 115.0, "scale": 1.0},
                {"f": 3, "px": 110.0, "scale": 1.0},
            ]
        }
        viols = mr.verify_retarget_manifest(
            eval_local,
            bad_tracks,
            holds_by_shot=holds,
            monotonic_checks={"S01_cam": ("px", 1)},
        )
        self.assertTrue(any("HOLD" in v for v in viols))
        self.assertTrue(any("non-monotonic" in v for v in viols))

    def test_verify_retarget_manifest_passes_clean_stepped_track(self):
        frames = make_textured_card_frames([(0, 0), (0, 0), (18, 0), (18, 0), (36, 0)], sub_y=160)
        plan = mr.analyze_reference_cadence(frames, shots=[("S01", 0, 4)], sub_y=160)
        traj = mr.track_hold_gated_flow(frames, holds=plan["holds"], sub_y=160)
        viols = mr.verify_retarget_manifest(
            plan["eval_local"],
            {"S01_hero": traj},
            holds_by_shot={"S01": set(plan["holds"])},
            monotonic_checks={"S01_hero": ("px", 1)},
        )
        self.assertEqual(viols, [])

    def test_emit_eval_keys_js_uses_reverse_scan(self):
        js = mr.emit_eval_keys_js()
        self.assertIn("for (let i = keys.length - 1; i >= 0; i--)", js)
        self.assertIn("k0.ease === 'hold'", js)

    def test_fit_cutout_to_frame_recovers_placed_sprite_center_and_scale(self):
        sprite = np.zeros((80, 100, 4), dtype=np.uint8)
        cv2.rectangle(sprite, (10, 10), (90, 70), (220, 20, 25, 255), -1)
        frame = np.zeros((180, 320, 3), dtype=np.uint8)
        cv2.rectangle(frame, (150, 40), (230, 100), (220, 20, 25), -1)
        fit = mr.fit_cutout_to_frame(sprite, frame, sub_y=150, scale_bounds=(0.7, 1.4), mask_mode="crimson")
        self.assertAlmostEqual(fit["px"], 190.0, delta=12.0)
        self.assertAlmostEqual(fit["py"], 70.0, delta=12.0)
        self.assertAlmostEqual(fit["scale"], 1.0, delta=0.25)

    def test_fit_cutout_to_frame_respects_zero_rot_bounds_and_cli_arg(self):
        sprite = np.zeros((80, 100, 4), dtype=np.uint8)
        cv2.rectangle(sprite, (10, 10), (90, 70), (220, 20, 25, 255), -1)
        frame = np.zeros((180, 320, 3), dtype=np.uint8)
        cv2.rectangle(frame, (150, 40), (230, 100), (220, 20, 25), -1)
        fit = mr.fit_cutout_to_frame(
            sprite,
            frame,
            sub_y=150,
            scale_bounds=(0.7, 1.4),
            rot_bounds=(0.0, 0.0),
            mask_mode="crimson",
        )
        self.assertEqual(fit["rot"], 0.0)
        parsed = mr.parse_args(
            [
                "fit-cutout",
                "--cutout",
                "c.png",
                "--reference",
                "r.mp4",
                "--rot-bounds",
                "-5,5",
            ]
        )
        self.assertEqual(parsed.rot_bounds, "-5,5")

    def test_cli_emit_js_runs_cleanly(self):
        import subprocess
        script = Path(__file__).with_name("motion_retarget.py")
        proc = subprocess.run([sys.executable, str(script), "emit-js"], capture_output=True, text=True, check=True)
        self.assertIn("function evalKeys(keys, f)", proc.stdout)
        self.assertIn("function clampLocalFrame(totalFrames)", proc.stdout)

    def test_clean_ui_frame_removes_persistent_corner_watermark_and_subtitle(self):
        frames = make_textured_card_frames([(0, 0), (8, 0), (16, 0), (24, 0), (32, 0), (40, 0)], sub_y=160)
        for idx, fr in enumerate(frames):
            # Burn persistent top-left watermark across every frame over uniform upper sky band
            cv2.rectangle(fr, (0, 0), (240, 52), (180, 180, 210), -1)
            cv2.putText(fr, "WATERMARK", (10, 26), cv2.FONT_HERSHEY_SIMPLEX, 0.5, (255, 255, 255), 2)
        wm = mr.detect_watermark_info(frames, wm_size=(150, 40))
        self.assertIsNotNone(wm)
        self.assertEqual(wm[0], "top-left")
        cleaned = mr.clean_ui_frame(frames, 0, sub_y=160, watermark=wm)
        gray_clean = cv2.cvtColor(cleaned[:36, :140], cv2.COLOR_RGB2GRAY)
        self.assertLess(float(np.std(gray_clean)), 4.0)

    def test_detect_shot_flash_beats_and_pose_anchors(self):
        frames = make_textured_card_frames([(0, 0)] * 5 + [(35, 10)] * 5, sub_y=160)
        # Insert 1-frame white flash at local frame 3
        frames[3] = np.full_like(frames[0], 245)
        flashes = mr.detect_shot_flash_beats(frames, sub_y=160)
        self.assertTrue(any(f["localFrame"] == 3 and f["kind"] == "white_flash" for f in flashes))
        anchors = mr.select_shot_pose_anchors(frames, sub_y=160, flash_locals={3})
        self.assertGreaterEqual(len(anchors), 2)
        self.assertTrue(all(a["localFrame"] != 3 for a in anchors))

    def test_detect_shot_flash_beats_flags_frame_zero_invert_and_flow_ignores_strobe(self):
        frames = make_textured_card_frames([(0, 0)] * 6, sub_y=160)
        # Replace local frame 0 with RGB negative (simulating S03 f80 invert opening beat)
        frames[0] = 255 - frames[1]
        flashes = mr.detect_shot_flash_beats(frames, sub_y=160)
        inverts = [f["localFrame"] for f in flashes if f["kind"] == "invert_strobe"]
        self.assertEqual(inverts, [0])
        self.assertFalse(any(f["localFrame"] == 1 and f["kind"] == "dark_flash" for f in flashes))

        traj = mr.track_hold_gated_flow(frames, holds=[], sub_y=160)
        # Optical flow across f0 (invert) -> f1 (normal) must remain zero instead of spiking
        self.assertAlmostEqual(traj[1]["px"], traj[0]["px"], delta=0.5)
        self.assertAlmostEqual(traj[1]["py"], traj[0]["py"], delta=0.5)

    def _make_split_fg_bg_frames(
        self,
        bg_shifts: list[tuple[int, int]],
        fg_shifts: list[tuple[int, int]],
        size: tuple[int, int] = (320, 200),
        sub_y: int = 165,
    ) -> list[np.ndarray]:
        w, h = size
        # Richly textured large canvas so BG can translate cleanly without border artifacts
        canvas = np.full((h + 80, w + 80, 3), 30, dtype=np.uint8)
        rng = np.random.default_rng(42)
        for _ in range(180):
            px = int(rng.integers(10, w + 70))
            py = int(rng.integers(10, h + 70))
            col = tuple(int(c) for c in rng.integers(80, 180, size=3))
            cv2.circle(canvas, (px, py), int(rng.integers(3, 7)), col, -1)
        frames = []
        for (bdx, bdy), (fdx, fdy) in zip(bg_shifts, fg_shifts):
            ox, oy = 40 - bdx, 40 - bdy
            img = canvas[oy : oy + h, ox : ox + w].copy()
            cx, cy = int(160 + fdx), int(85 + fdy)
            cv2.rectangle(img, (cx - 28, cy - 26), (cx + 28, cy + 26), (242, 242, 242), -1)
            cv2.putText(img, "FG", (cx - 20, cy + 8), cv2.FONT_HERSHEY_SIMPLEX, 0.7, (15, 25, 220), 2)
            cv2.circle(img, (cx + 12, cy - 10), 6, (10, 10, 10), -1)
            frames.append(img)
        return frames

    def test_track_foreground_vs_background_separates_independent_fg_motion(self):
        # Hold on frame 2; BG pans left (-4/step -> -16), FG card moves right (+6/step -> +24)
        bg_shifts = [(0, 0), (-4, 0), (-4, 0), (-8, 0), (-12, 0), (-16, 0)]
        fg_shifts = [(0, 0), (6, 2), (6, 2), (12, 4), (18, 6), (24, 8)]
        frames = self._make_split_fg_bg_frames(bg_shifts, fg_shifts)
        res = mr.track_foreground_vs_background(frames, holds={2}, sub_y=165)
        self.assertTrue(res["hasIndependentFgMotion"])
        self.assertGreaterEqual(res["fgVsBgDeltaPx"], 6.0)
        self.assertIsNotNone(res["fgBbox"])
        x0, y0, x1, y1 = res["fgBbox"]
        self.assertLess(x0, 190)
        self.assertGreater(x1, 130)
        bg_dx = res["bgTraj"][-1]["px"] - res["bgTraj"][0]["px"]
        fg_dx = res["fgTraj"][-1]["px"] - res["fgTraj"][0]["px"]
        self.assertLess(bg_dx, -5.0)
        self.assertGreater(fg_dx, 8.0)

    def test_solve_decomposed_layer_tracks_and_cli_fit_layers(self):
        import json
        import subprocess
        import tempfile

        bg_shifts = [(0, 0), (-5, 0), (-10, 0), (-15, 0), (-20, 0)]
        fg_shifts = [(0, 0), (5, 0), (10, 0), (15, 0), (20, 0)]
        frames = self._make_split_fg_bg_frames(bg_shifts, fg_shifts)
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            w, h = 320, 200
            l0_rgba = np.full((h, w, 4), [60, 60, 60, 255], dtype=np.uint8)
            l1_rgba = np.zeros((h, w, 4), dtype=np.uint8)
            # Anchor at local frame 2 => FG sits near cx = 170, cy = 85
            l1_rgba[55:115, 138:202] = [240, 240, 240, 255]
            l0_path = root / "S01_L00_canvas.png"
            l1_path = root / "S01_L01_canvas.png"
            for p, rgba in ((l0_path, l0_rgba), (l1_path, l1_rgba)):
                ok, buf = cv2.imencode(".png", cv2.cvtColor(rgba, cv2.COLOR_RGBA2BGRA))
                assert ok
                p.write_bytes(buf.tobytes())

            layers_json = root / "S01_layers.json"
            layers_summary = {
                "canvasWidth": w,
                "canvasHeight": h,
                "layers": [
                    {"zIndex": 0, "name": "L00_bg", "canvasFile": str(l0_path), "trimFile": str(l0_path), "tightBounds": {"x": 0, "y": 0, "width": w, "height": h, "cx": 160, "cy": 100}},
                    {"zIndex": 1, "name": "L01_fg", "canvasFile": str(l1_path), "trimFile": str(l1_path), "tightBounds": {"x": 138, "y": 55, "width": 64, "height": 60, "cx": 170, "cy": 85}},
                ],
            }
            layers_json.write_text(json.dumps(layers_summary), encoding="utf-8")

            solved = mr.solve_decomposed_layer_tracks(frames, layers_summary, holds=set(), anchor_local=2, sub_y=165)
            self.assertEqual(solved["anchorLocal"], 2)
            self.assertEqual(len(solved["layers"]), 2)
            bg_end_x = solved["layers"][0]["keyframes"][-1]["values"]["offsetX"]
            fg_end_x = solved["layers"][1]["keyframes"][-1]["values"]["offsetX"]
            self.assertLess(bg_end_x, -2.0)
            self.assertGreater(fg_end_x, 2.0)
            # Anchor frame offset should evaluate close to zero
            bg_mid = next((k for k in solved["layers"][0]["keyframes"] if k["frame"] == 2), None)
            if bg_mid is not None:
                self.assertAlmostEqual(bg_mid["values"]["offsetX"], 0.0, delta=0.5)

            vid_path = root / "ref.mp4"
            writer = cv2.VideoWriter(str(vid_path), cv2.VideoWriter_fourcc(*"mp4v"), 15.0, (w, h))
            assert writer.isOpened()
            try:
                for fr in frames:
                    writer.write(cv2.cvtColor(fr, cv2.COLOR_RGB2BGR))
            finally:
                writer.release()

            out_tracks = root / "tracks.json"
            script = Path(__file__).with_name("motion_retarget.py")
            subprocess.run(
                [sys.executable, str(script), "fit-layers", "--layers", str(layers_json), "--reference", str(vid_path), "--start", "0", "--count", "5", "--anchor-local", "2", "--output", str(out_tracks)],
                check=True,
                capture_output=True,
                text=True,
            )
            cli_data = json.loads(out_tracks.read_text(encoding="utf-8"))
            self.assertEqual(len(cli_data["layers"]), 2)
            self.assertNotEqual(cli_data["layers"][0]["keyframes"][-1]["values"]["offsetX"], cli_data["layers"][1]["keyframes"][-1]["values"]["offsetX"])

    def test_detect_shot_effects_captures_flares_color_ramps_and_smears(self):
        w, h = 240, 200
        frames = []
        for idx in range(6):
            if idx < 3:
                fr = np.full((h, w, 3), [15, 35, 165], dtype=np.uint8)
            else:
                fr = np.full((h, w, 3), [215, 25, 25], dtype=np.uint8)
            # Add compact bright lens flare core on frames 1..4
            if 1 <= idx <= 4:
                cv2.circle(fr, (120, 60), 5, (255, 255, 255), -1)
            # Add horizontal whip-smear bars on frame 2
            if idx == 2:
                for y in range(20, 140, 8):
                    cv2.line(fr, (0, y), (w - 1, y), (240, 240, 240), 2)
            frames.append(fr)
        fx = mr.detect_shot_effects(frames, sub_y=165)
        self.assertIsNotNone(fx["colorTransition"])
        self.assertGreater(fx["colorTransition"]["start"]["blueFrac"], 0.8)
        self.assertGreater(fx["colorTransition"]["end"]["redFrac"], 0.8)
        self.assertIsNotNone(fx["pointFlares"])
        self.assertEqual(fx["pointFlares"]["onsetLocal"], 1)
        self.assertIn(2, fx["motionSmearFrames"])

    def test_analyze_reference_cadence_ignores_24fps_pulldown_in_smooth_pan(self):
        # 24->30fps pulldown: mostly 2-4 consecutive moving frames interspersed with single duplicates
        shifts = [(0, 0), (3, 0), (3, 0), (6, 0), (9, 0), (12, 0), (12, 0), (15, 0), (18, 0)]
        frames = make_textured_card_frames(shifts, sub_y=160)
        plan = mr.analyze_reference_cadence(frames, shots=[("S01", 0, len(shifts) - 1)], sub_y=160)
        self.assertEqual(plan["holds"], [])
        self.assertEqual(plan["pulldown_duplicates"], [2, 6])
        self.assertEqual(plan["shots"][0]["cadence"], "smooth_pulldown")
        self.assertEqual(plan["eval_local"]["S01"], list(range(len(shifts))))

    def test_fit_parametric_motion_static_ignores_blink_and_flash(self):
        frames = make_textured_card_frames([(0, 0)] * 8, sub_y=160)
        # Localized "eyelid blink" on frames 3-4 plus white flash frame 5
        for idx in (3, 4):
            cv2.rectangle(frames[idx], (74, 62), (104, 74), (20, 20, 20), -1)
        frames[5] = np.full_like(frames[0], 245)
        fit = mr.fit_parametric_motion(frames, anchor_local=0, sub_y=160)
        self.assertEqual(fit["mode"], "static")
        self.assertGreaterEqual(fit["confidence"], 0.7)
        self.assertEqual(fit["smoothness"]["maxStepPx"], 0.0)
        self.assertEqual(fit["keyframes"][0]["offsetX"], 0.0)

    def test_fit_parametric_motion_smooth_pulldown_pan_fits_sparse_linear_keys(self):
        # Large richly-textured canvas panning smoothly with pulldown duplicates
        rng = np.random.default_rng(11)
        w, h = 320, 200
        canvas = np.full((h + 120, w + 160, 3), 25, dtype=np.uint8)
        for _ in range(220):
            px = int(rng.integers(10, w + 150))
            py = int(rng.integers(10, h + 110))
            col = tuple(int(c) for c in rng.integers(70, 230, size=3))
            cv2.circle(canvas, (px, py), int(rng.integers(4, 9)), col, -1)
        xs = [0, 4, 4, 8, 12, 16, 16, 20, 24, 28, 28, 32]
        frames = [canvas[50 : 50 + h, 80 - x : 80 - x + w].copy() for x in xs]
        fit = mr.fit_parametric_motion(frames, anchor_local=0, true_holds=set(), sub_y=170)
        self.assertEqual(fit["mode"], "smooth")
        self.assertGreaterEqual(fit["confidence"], 0.7)
        self.assertLessEqual(len(fit["keyframes"]), 3)
        self.assertEqual(fit["smoothness"]["reversalsX"], 0)
        self.assertLess(fit["smoothness"]["maxRotStepDeg"], 0.5)
        self.assertAlmostEqual(fit["trajectory"][-1]["offsetX"], 32.0, delta=3.0)

    def test_fit_parametric_motion_zoom_tracks_scale_without_rotation_spike(self):
        rng = np.random.default_rng(19)
        w, h = 320, 200
        base = np.full((h, w, 3), 20, dtype=np.uint8)
        for _ in range(180):
            px = int(rng.integers(16, w - 16))
            py = int(rng.integers(16, h - 16))
            col = tuple(int(c) for c in rng.integers(80, 235, size=3))
            cv2.circle(base, (px, py), int(rng.integers(3, 7)), col, -1)
        scales = [1.0 + 0.24 * (t / 9.0) for t in range(10)]
        frames = []
        for sc in scales:
            M = cv2.getRotationMatrix2D((w * 0.5, h * 0.5), 0.0, sc)
            frames.append(cv2.warpAffine(base, M, (w, h), borderMode=cv2.BORDER_REPLICATE))
        fit = mr.fit_parametric_motion(frames, anchor_local=0, sub_y=175)
        self.assertEqual(fit["mode"], "smooth")
        self.assertGreaterEqual(fit["confidence"], 0.65)
        self.assertAlmostEqual(fit["trajectory"][-1]["scale"], 1.24, delta=0.05)
        self.assertLess(abs(fit["trajectory"][-1]["rot"]), 0.8)

    def test_fit_parametric_motion_stepped_beats(self):
        shifts = [(0, 0), (0, 0), (20, 0), (20, 0), (40, 0)]
        frames = make_textured_card_frames(shifts, sub_y=160)
        plan = mr.analyze_reference_cadence(frames, shots=[("S01", 0, 4)], sub_y=160)
        fit = mr.fit_parametric_motion(frames, anchor_local=0, true_holds=plan["holds"], sub_y=160)
        self.assertEqual(fit["mode"], "stepped")
        self.assertAlmostEqual(fit["trajectory"][2]["offsetX"], 20.0, delta=3.0)
        self.assertAlmostEqual(fit["trajectory"][4]["offsetX"], 40.0, delta=3.0)

    def test_fit_planar_perspective_3d_recovers_tilted_floor_logo_from_single_asset(self):
        # Single flat crimson "THE BOYS" logo plaque tilted onto a 3D floor plane (rotateX=55, rot=-24)
        logo = np.zeros((110, 220, 4), dtype=np.uint8)
        cv2.rectangle(logo, (10, 10), (210, 100), (220, 20, 25, 255), -1)
        cv2.rectangle(logo, (35, 32), (95, 78), (0, 0, 0, 0), -1)
        cv2.rectangle(logo, (125, 32), (185, 78), (0, 0, 0, 0), -1)

        w, h = 480, 270
        true_cx, true_cy, true_sc, true_rz, true_rx, true_ry = 240.0, 135.0, 1.0, -24.0, 55.0, 0.0
        trim_logo = logo[10:100, 10:210]
        th, tw = trim_logo.shape[:2]
        src_rect = np.array([[0, 0], [tw, 0], [tw, th], [0, th]], dtype=np.float32)
        dst_corners = mr.project_3d_corners(
            true_cx, true_cy, tw * true_sc, th * true_sc,
            rot_z_deg=true_rz, rotate_x_deg=true_rx, rotate_y_deg=true_ry, perspective=320.0,
        )
        M = cv2.getPerspectiveTransform(src_rect, dst_corners)
        warped_rgba = cv2.warpPerspective(trim_logo, M, (w, h))
        frame = np.zeros((h, w, 3), dtype=np.uint8)
        mask = warped_rgba[:, :, 3] > 20
        frame[mask] = warped_rgba[mask, :3]

        fit = mr.fit_planar_perspective_3d(
            logo,
            frame,
            sub_y=245,
            mask_mode="crimson",
            scale_bounds=(0.75, 1.35),
            rot_bounds=(-45.0, 15.0),
            pitch_bounds=(0.0, 72.0),
            yaw_bounds=(0.0, 0.0),
            perspective=320.0,
        )
        self.assertGreater(fit["iou"], 0.80)
        self.assertAlmostEqual(fit["px"], true_cx, delta=12.0)
        self.assertAlmostEqual(fit["py"], true_cy, delta=12.0)
        self.assertAlmostEqual(fit["rot"], true_rz, delta=6.0)
        self.assertAlmostEqual(fit["rotateX"], true_rx, delta=8.0)

    def test_solve_fg_bg_parametric_and_exposure_fade_pan(self):
        # 1. Exposure fade-in across a pan must still solve clean smooth parametric curve
        rng = np.random.default_rng(77)
        w, h = 320, 200
        canvas = np.full((h + 80, w + 160, 3), 25, dtype=np.uint8)
        for _ in range(180):
            cv2.circle(
                canvas,
                (int(rng.integers(10, w + 150)), int(rng.integers(10, h + 70))),
                5,
                tuple(int(c) for c in rng.integers(80, 220, size=3)),
                -1,
            )
        fade_frames = []
        for idx in range(10):
            dx = idx * 4
            gain = 0.35 + 0.65 * (idx / 9.0)
            crop = np.clip(canvas[40 : 40 + h, 80 - dx : 80 - dx + w].astype(np.float32) * gain, 0, 255).astype(np.uint8)
            fade_frames.append(crop)
        fade_pm = mr.fit_parametric_motion(fade_frames, anchor_local=5, sub_y=175)
        self.assertEqual(fade_pm["mode"], "smooth")
        net_dx = fade_pm["trajectory"][-1]["offsetX"] - fade_pm["trajectory"][0]["offsetX"]
        self.assertGreater(net_dx, 24.0)

        # 2. Separate parametric BG vs FG curves on opposite motions
        bg_shifts = [(-4 * t, 0) for t in range(8)]
        fg_shifts = [(9 * t, 0) for t in range(8)]
        split_frames = self._make_split_fg_bg_frames(bg_shifts, fg_shifts)
        fb = mr.solve_fg_bg_parametric(split_frames, fg_bbox=[115, 45, 250, 125], true_holds=set(), anchor_local=0, sub_y=165)
        self.assertGreaterEqual(fb["relativeDeltaPx"], 35.0)
        bg_dx = fb["bgParametricMotion"]["trajectory"][-1]["offsetX"]
        fg_dx = fb["fgParametricMotion"]["trajectory"][-1]["offsetX"]
        self.assertLess(bg_dx, -15.0)
        self.assertGreater(fg_dx, 25.0)

    def test_fit_parametric_motion_centered_3x_zoom_in_and_zoom_out(self):
        # High-resolution richly textured canvas so 3.0x centered zoom retains crisp interior detail
        rng = np.random.default_rng(103)
        w, h = 320, 200
        hi_w, hi_h = w * 3, h * 3
        canvas = np.full((hi_h, hi_w, 3), 24, dtype=np.uint8)
        for _ in range(500):
            px = int(rng.integers(20, hi_w - 20))
            py = int(rng.integers(20, hi_h - 20))
            col = tuple(int(c) for c in rng.integers(75, 240, size=3))
            cv2.circle(canvas, (px, py), int(rng.integers(8, 22)), col, -1)
        for _ in range(80):
            p1 = (int(rng.integers(20, hi_w - 20)), int(rng.integers(20, hi_h - 20)))
            p2 = (int(rng.integers(20, hi_w - 20)), int(rng.integers(20, hi_h - 20)))
            cv2.line(canvas, p1, p2, (235, 220, 180), 3)

        def _render_zoom(sc: float) -> np.ndarray:
            crop_w = hi_w / (3.0 * sc) * 3.0 / 3.0  # full canvas at sc=1.0 -> 1/3 at sc=3.0
            half_cw = (hi_w * 0.5) / sc
            half_ch = (hi_h * 0.5) / sc
            x0 = int(round(hi_w * 0.5 - half_cw))
            y0 = int(round(hi_h * 0.5 - half_ch))
            x1 = int(round(hi_w * 0.5 + half_cw))
            y1 = int(round(hi_h * 0.5 + half_ch))
            if x0 >= 0 and y0 >= 0 and x1 <= hi_w and y1 <= hi_h:
                crop = canvas[y0:y1, x0:x1]
                return cv2.resize(crop, (w, h), interpolation=cv2.INTER_AREA)
            M = cv2.getRotationMatrix2D((w * 0.5, h * 0.5), 0.0, sc)
            base = cv2.resize(canvas, (w, h), interpolation=cv2.INTER_AREA)
            return cv2.warpAffine(base, M, (w, h), borderMode=cv2.BORDER_REPLICATE)

        # Centered 3.0x zoom-in
        scales_in = [1.0 + 2.0 * (t / 11.0) for t in range(12)]
        frames_in = [_render_zoom(sc) for sc in scales_in]
        fit_in = mr.fit_parametric_motion(frames_in, anchor_local=0, sub_y=175)
        self.assertNotEqual(fit_in["mode"], "low_confidence")
        self.assertEqual(fit_in["mode"], "smooth")
        scale_span = fit_in["trajectory"][-1]["scale"] / max(1e-4, fit_in["trajectory"][0]["scale"])
        self.assertGreaterEqual(scale_span, 1.5)
        self.assertAlmostEqual(scale_span, 3.0, delta=0.4)

        # Centered 0.42x zoom-out
        scales_out = [1.0 - 0.58 * (t / 9.0) for t in range(10)]
        frames_out = [_render_zoom(sc) for sc in scales_out]
        fit_out = mr.fit_parametric_motion(frames_out, anchor_local=0, sub_y=175)
        self.assertNotEqual(fit_out["mode"], "low_confidence")
        self.assertLessEqual(fit_out["trajectory"][-1]["scale"], 0.55)

    def test_halftone_screentone_pan_and_zoom_recovers_true_displacement(self):
        rng = np.random.default_rng(202)
        w, h = 320, 200
        canvas = np.full((h + 120, w + 160, 3), 185, dtype=np.uint8)
        for _ in range(45):
            px = int(rng.integers(30, w + 130))
            py = int(rng.integers(25, h + 95))
            r = int(rng.integers(14, 28))
            col = tuple(int(c) for c in rng.integers(20, 95, size=3))
            cv2.circle(canvas, (px, py), r, col, -1)
        cv2.rectangle(canvas, (150, 75), (270, 175), (20, 20, 25), -1)
        cv2.circle(canvas, (210, 125), 26, (225, 35, 35), -1)

        # Overlay screen-locked 4px periodic halftone dot grid (traps unblurred PyrLK at 0,0)
        yy, xx = np.mgrid[0:h, 0:w]
        dot_mask = ((xx % 4) < 2) & ((yy % 4) < 2)
        frames = []
        for t in range(10):
            dx = t * 4
            dy = t * 1
            fr = canvas[50 - dy : 50 - dy + h, 80 - dx : 80 - dx + w].copy()
            fr[dot_mask] = np.clip(fr[dot_mask].astype(np.int16) - 85, 0, 255).astype(np.uint8)
            frames.append(fr)

        fit = mr.fit_parametric_motion(frames, anchor_local=0, sub_y=175)
        self.assertNotEqual(fit["mode"], "low_confidence")
        self.assertNotEqual(fit["mode"], "static")
        net_dx = fit["trajectory"][-1]["offsetX"] - fit["trajectory"][0]["offsetX"]
        net_dy = fit["trajectory"][-1]["offsetY"] - fit["trajectory"][0]["offsetY"]
        self.assertAlmostEqual(net_dx, 36.0, delta=4.0)
        self.assertAlmostEqual(net_dy, 9.0, delta=3.5)

    def test_fit_parametric_motion_excludes_ramped_flash_spikes(self):
        rng = np.random.default_rng(305)
        w, h = 320, 200
        canvas = np.full((h + 80, w + 160, 3), 35, dtype=np.uint8)
        for _ in range(160):
            cv2.circle(
                canvas,
                (int(rng.integers(10, w + 150)), int(rng.integers(10, h + 70))),
                6,
                tuple(int(c) for c in rng.integers(85, 225, size=3)),
                -1,
            )
        frames = []
        bloom = {4: 35.0, 5: 72.0, 6: 36.0}
        for t in range(10):
            dx = t * 4
            crop = canvas[40 : 40 + h, 80 - dx : 80 - dx + w].astype(np.float32)
            if t in bloom:
                crop = np.clip(crop + bloom[t], 0, 255)
            frames.append(crop.astype(np.uint8))

        fit = mr.fit_parametric_motion(frames, anchor_local=0, sub_y=175)
        self.assertEqual(fit["mode"], "smooth")
        self.assertGreaterEqual(fit["confidence"], 0.60)
        self.assertAlmostEqual(fit["trajectory"][-1]["offsetX"], 36.0, delta=4.0)

    def test_solve_fg_bg_parametric_dynamic_fg_mask_adapts_large_sweep_and_zoom(self):
        rng = np.random.default_rng(409)
        w, h = 320, 200
        bg_canvas = np.full((h + 80, w + 160, 3), 24, dtype=np.uint8)
        for _ in range(200):
            cv2.circle(
                bg_canvas,
                (int(rng.integers(10, w + 150)), int(rng.integers(10, h + 70))),
                4,
                tuple(int(c) for c in rng.integers(55, 130, size=3)),
                -1,
            )

        sprite = np.zeros((54, 54, 3), dtype=np.uint8)
        cv2.rectangle(sprite, (4, 4), (50, 50), (235, 235, 240), -1)
        cv2.circle(sprite, (27, 27), 14, (220, 30, 30), -1)
        cv2.rectangle(sprite, (14, 14), (24, 24), (25, 25, 30), -1)

        frames = []
        for t in range(10):
            bg_dx = -3 * t
            fr = bg_canvas[40 : 40 + h, 80 - bg_dx : 80 - bg_dx + w].copy()
            sc = 1.0 + 1.4 * (t / 9.0)  # 1.0x -> 2.4x scale-up
            sw_s, sh_s = int(round(54 * sc)), int(round(54 * sc))
            sp_s = cv2.resize(sprite, (sw_s, sh_s), interpolation=cv2.INTER_LINEAR)
            cx = int(round(68 + t * 17))  # sweeps far outside initial bbox [40..96]
            cy = 82
            x0, y0 = cx - sw_s // 2, cy - sh_s // 2
            x1, y1 = x0 + sw_s, y0 + sh_s
            sx0, sy0 = max(0, x0), max(0, y0)
            sx1, sy1 = min(w, x1), min(165, y1)
            if sx1 > sx0 and sy1 > sy0:
                fr[sy0:sy1, sx0:sx1] = sp_s[sy0 - y0 : sy1 - y0, sx0 - x0 : sx1 - x0]
            frames.append(fr)

        # Pass narrow anchor-only bbox so static fg_mask fails on far frames, forcing adaptive FG mask
        fb = mr.solve_fg_bg_parametric(frames, fg_bbox=[40, 54, 96, 110], true_holds=set(), anchor_local=0, sub_y=165)
        self.assertIsNotNone(fb["fgParametricMotion"])
        self.assertNotEqual(fb["fgParametricMotion"]["mode"], "low_confidence")
        self.assertGreaterEqual(fb["relativeDeltaPx"], 60.0)
        fg_traj = fb["fgParametricMotion"]["trajectory"]
        self.assertGreater(fg_traj[-1]["offsetX"] - fg_traj[0]["offsetX"], 70.0)

    def test_hold_gated_flow_never_accumulates_scale_on_textureless_frames(self):
        # Real S20-style failure: 55 black/smoke frames with periodic flashes. No texture means no
        # scale evidence, so the chained tracker must not creep (1.18^50 used to reach 2438x).
        rng = np.random.default_rng(515)
        frames = []
        for t in range(56):
            fr = np.full((200, 320, 3), 6, dtype=np.uint8)
            if t % 9 == 4:
                fr[:] = 235  # one-frame flash
            frames.append(fr)
        frames[0][40:120, 60:240] = rng.integers(40, 90, size=(80, 180, 3), dtype=np.uint8)
        traj = mr.track_hold_gated_flow(frames, holds={0}, sub_y=175)
        scales = [row["scale"] for row in traj]
        self.assertTrue(all(mr.SCALE_FLOOR <= s <= mr.SCALE_CEIL for s in scales), scales)
        self.assertLessEqual(max(scales), 1.05)
        self.assertGreaterEqual(min(scales), 0.95)

    def test_hold_gated_flow_clamps_cumulative_and_per_step_zoom(self):
        # A real 1.06x/frame push would reach 4.5x after 26 frames; the tracker must saturate at the
        # plate envelope instead of compounding without bound.
        rng = np.random.default_rng(616)
        w, h = 320, 200
        hi_w, hi_h = 1400, 900
        canvas = np.full((hi_h, hi_w, 3), 26, dtype=np.uint8)
        for _ in range(700):
            cv2.circle(
                canvas,
                (int(rng.integers(10, hi_w - 10)), int(rng.integers(10, hi_h - 10))),
                int(rng.integers(3, 9)),
                tuple(int(c) for c in rng.integers(70, 240, size=3)),
                -1,
            )
        frames = []
        sc = 1.0
        for _ in range(26):
            half_w, half_h = hi_w / (2.0 * sc), hi_h / (2.0 * sc)
            x0 = int(round(hi_w * 0.5 - half_w))
            y0 = int(round(hi_h * 0.5 - half_h))
            crop = canvas[y0 : y0 + int(round(hi_h / sc)), x0 : x0 + int(round(hi_w / sc))]
            frames.append(cv2.resize(crop, (w, h), interpolation=cv2.INTER_AREA))
            sc *= mr.MAX_STEP_SCALE
        traj = mr.track_hold_gated_flow(frames, holds={0}, sub_y=175)
        scales = [row["scale"] for row in traj]
        self.assertTrue(all(np.isfinite(s) for s in scales))
        self.assertTrue(all(mr.SCALE_FLOOR <= s <= mr.SCALE_CEIL for s in scales), scales)
        for prev, curr in zip(scales, scales[1:]):
            self.assertLessEqual(curr / prev, mr.MAX_STEP_SCALE + 5e-3)

    def test_fit_conditioned_delta_rejects_out_of_band_scale_step(self):
        grid_x, grid_y = np.meshgrid(np.linspace(20, 180, 12), np.linspace(20, 80, 8))
        pts0 = np.stack([grid_x.ravel(), grid_y.ravel()], axis=1).astype(np.float32)
        cx, cy = 100.0, 50.0
        step_deg = 0.0
        for sc, expected_ok in ((1.18, False), (0.85, False), (1.03, True)):
            rad = np.radians(step_deg)
            M = np.array(
                [
                    [sc * np.cos(rad), -sc * np.sin(rad), (1 - sc * np.cos(rad)) * cx + sc * np.sin(rad) * cy],
                    [sc * np.sin(rad), sc * np.cos(rad), -sc * np.sin(rad) * cx + (1 - sc * np.cos(rad)) * cy],
                ],
                dtype=np.float32,
            )
            pts1 = (pts0 @ M[:, :2].T + M[:, 2]).astype(np.float32)
            inliers = np.ones(len(pts0), dtype=np.uint8)
            _, _, dscale, _, *_ = mr._fit_conditioned_delta(
                pts0, pts1, inliers, M, cx, cy, 200.0, 100.0, scale_range=(0.85, 1.18)
            )
            if expected_ok:
                self.assertAlmostEqual(dscale, sc, delta=0.01)
            else:
                self.assertEqual(dscale, 1.0)

    def test_multiscale_template_search_scale_is_target_over_source(self):
        # Pin the sign convention: sc is applied to the source template to reach the target, i.e.
        # the same direction as cv2.warpAffine/getRotationMatrix2D and the offsetX/scale keyframes.
        rng = np.random.default_rng(717)
        w, h = 320, 200
        base = np.full((h, w, 3), 22, dtype=np.uint8)
        for _ in range(220):
            cv2.circle(
                base,
                (int(rng.integers(12, w - 12)), int(rng.integers(12, h - 12))),
                int(rng.integers(4, 11)),
                tuple(int(c) for c in rng.integers(60, 245, size=3)),
                -1,
            )
        gray_a = cv2.cvtColor(base, cv2.COLOR_RGB2GRAY).astype(np.float32)
        blur_a = cv2.GaussianBlur(gray_a, (0, 0), sigmaX=1.4, sigmaY=1.4)
        M = cv2.getRotationMatrix2D((w * 0.5, h * 0.5), 0.0, 2.0)
        zoomed = cv2.warpAffine(base, M, (w, h), borderMode=cv2.BORDER_REPLICATE)
        gray_b = cv2.cvtColor(zoomed, cv2.COLOR_RGB2GRAY).astype(np.float32)
        blur_b = cv2.GaussianBlur(gray_b, (0, 0), sigmaX=1.4, sigmaY=1.4)
        cands = mr._multiscale_template_search(
            blur_a, blur_b, (40, 24, 280, 176), False, w, h, min_ncc=0.30
        )
        self.assertTrue(cands, "expected at least one coarse-to-fine candidate")
        best = max(cands, key=lambda c: c[0])
        self.assertAlmostEqual(best[3], 2.0, delta=0.22)
        self.assertLess(abs(best[1]), 14.0)
        self.assertLess(abs(best[2]), 14.0)

    def _make_dark_smoke_zoom_frames(self, count: int = 14, size: tuple[int, int] = (320, 200)) -> list[np.ndarray]:
        w, h = size
        rng = np.random.default_rng(818)
        yy, xx = np.mgrid[0:h, 0:w].astype(np.float32)
        smoke = 10.0 + 9.0 * np.sin(xx / 37.0) * np.cos(yy / 29.0)
        frames = []
        for t in range(count):
            img = np.dstack([smoke + 2.0, smoke, smoke + 1.0]).astype(np.float32)
            scale = 1.0 + 1.1 * (t / max(1, count - 1))
            face_w, face_h = 34.0 * scale, 44.0 * scale
            cx, cy = 160.0, 96.0
            mask = ((xx - cx) / face_w) ** 2 + ((yy - cy) / face_h) ** 2 <= 1.0
            img[mask] = np.array([72.0, 54.0, 52.0], dtype=np.float32)
            img[mask & (xx > cx)] += 22.0
            img += rng.normal(0.0, 1.2, size=img.shape).astype(np.float32)
            frames.append(np.clip(img, 0, 255).astype(np.uint8))
        return frames

    def test_fit_parametric_motion_keeps_dark_smoke_zoom_inside_envelope(self):
        frames = self._make_dark_smoke_zoom_frames()
        fit = mr.fit_parametric_motion(frames, anchor_local=0, sub_y=175)
        diag = float(np.hypot(frames[0].shape[1], 175))
        for key in fit["keyframes"]:
            self.assertGreaterEqual(key["scale"], mr.SCALE_FLOOR)
            self.assertLessEqual(key["scale"], mr.SCALE_CEIL)
            self.assertLessEqual(abs(key["offsetX"]), frames[0].shape[1])
            self.assertLessEqual(abs(key["offsetY"]), 175)
        self.assertLessEqual(fit["smoothness"]["netDispPx"], diag)

    def test_fit_parametric_motion_rejects_negative_or_runaway_scale_keys(self):
        # S20 regression: textureless frames + flashes used to fit scale=-5.3 and dx=3958 on a
        # 1280x720 shot (dScale 2438). Every emitted key must stay inside the plate envelope.
        frames = []
        rng = np.random.default_rng(919)
        for t in range(30):
            fr = np.full((180, 320, 3), 8, dtype=np.uint8)
            if t % 7 == 3:
                fr[:] = 250
            frames.append(fr)
        frames[0] = rng.integers(0, 60, size=(180, 320, 3), dtype=np.uint8)
        fit = mr.fit_parametric_motion(frames, anchor_local=0, sub_y=160)
        spans = [k["scale"] for k in fit["keyframes"]]
        self.assertTrue(all(s > 0 for s in spans), spans)
        self.assertTrue(all(mr.SCALE_FLOOR <= s <= mr.SCALE_CEIL for s in spans), spans)
        self.assertLessEqual(max(spans) / max(1e-6, min(spans)), mr.MAX_TOTAL_SCALE_SPAN)
        self.assertLessEqual(abs(fit["smoothness"]["netDispPx"]), float(np.hypot(320.0, 160.0)) * 1.01)

    def test_burst_transition_frames_marks_onset_peak_and_settle(self):
        deltas = np.zeros(30, dtype=np.float64)
        deltas[12:16] = [2.0, 18.0, 24.0, 3.0]
        frames = mr._burst_transition_frames(deltas, flash_set=set(), hold_set=set())
        # The burst run is [13, 14] (18.0, 24.0 clear the 17.28 threshold), so the knots are the
        # onset before the run (12), the run peak (14), and the settle right after it (15).
        self.assertEqual(frames, [12, 14, 15])
        # A uniform delta profile (steady pan) is not a burst.
        steady = np.full(30, 4.0, dtype=np.float64)
        self.assertEqual(mr._burst_transition_frames(steady, flash_set=set(), hold_set=set()), [])
        # Kinks nudged off held frames so hold-gate validation never sees motion on a hold.
        nudged = mr._burst_transition_frames(deltas, flash_set=set(), hold_set={14})
        self.assertNotIn(14, nudged)

    def test_calc_fg_bg_relative_ignores_degenerate_scale_ratio(self):
        bg_pm = {
            "mode": "smooth",
            "trajectory": [
                {"offsetX": 0.0, "offsetY": 0.0, "scale": 0.0003, "rot": 0.0},
                {"offsetX": 4.0, "offsetY": 2.0, "scale": 0.00027, "rot": 0.0},
            ],
        }
        fg_pm = {
            "mode": "smooth",
            "trajectory": [
                {"offsetX": 0.0, "offsetY": 0.0, "scale": 1.0, "rot": 0.0},
                {"offsetX": 1907.0, "offsetY": 1875.0, "scale": 2.79, "rot": 0.0},
            ],
        }
        rel_delta, rel_dx, rel_dy, rel_scale = mr._calc_fg_bg_relative(bg_pm, fg_pm)
        self.assertEqual((rel_delta, rel_dx, rel_dy, rel_scale), (0.0, 0.0, 0.0, 1.0))


    def test_register_structure_pair_recovers_scale_rotation_and_shift_on_dark_plate(self):
        # Edge/mask structure must carry the warp even when the grayscale residual is nearly flat.
        rng = np.random.default_rng(505)
        base = np.full((200, 320, 3), 11, dtype=np.uint8)
        for _ in range(26):
            x, y = int(rng.integers(26, 270)), int(rng.integers(20, 150))
            cv2.rectangle(base, (x, y), (x + 42, y + 30), (86, 86, 96), -1)
            cv2.line(base, (x, y + 30), (x + 42, y), (150, 150, 160), 2)
        matrix = cv2.getRotationMatrix2D((160.0, 100.0), 5.0, 1.22)
        matrix[0, 2] += 7.0
        matrix[1, 2] -= 5.0
        moved = cv2.warpAffine(base, matrix, (320, 200), borderMode=cv2.BORDER_REPLICATE)
        gray_a = cv2.cvtColor(base, cv2.COLOR_RGB2GRAY)
        gray_b = cv2.cvtColor(moved, cv2.COLOR_RGB2GRAY)
        mask = np.full((200, 320), 255, dtype=np.uint8)
        res = mr._register_structure_pair(gray_a, gray_b, mask, (0, 0, 320, 175))
        self.assertIsNotNone(res)
        self.assertAlmostEqual(res["scale"], 1.22, delta=0.06)
        # Keyframe rotation is applied as getRotationMatrix2D(center, -rot), so a +5 degree warp
        # reads back as rot = -5 here.
        self.assertAlmostEqual(res["rot"], -5.0, delta=1.6)
        self.assertAlmostEqual(res["dx"], 7.0, delta=3.5)
        self.assertAlmostEqual(res["dy"], -5.0, delta=3.5)
        self.assertGreater(res["gain"], 0.05)

    def _make_dark_silhouette_zoom_frames(self, count: int = 9) -> list[np.ndarray]:
        """Dark silhouette push-in with a strong in-shot hue swing (grayscale stays featureless)."""
        w, h = 320, 200
        rng = np.random.default_rng(4242)
        base = np.full((h, w, 3), 12, dtype=np.uint8)
        base = np.clip(
            base.astype(np.int16) + rng.integers(-2, 3, size=(h, w, 1), dtype=np.int16), 0, 255
        ).astype(np.uint8)
        cv2.ellipse(base, (160, 100), (56, 72), 0, 0, 360, (26, 24, 30), -1)
        cv2.ellipse(base, (160, 100), (56, 72), 0, 0, 360, (58, 52, 66), 3)
        cv2.circle(base, (160, 74), 24, (30, 26, 34), -1)
        cv2.rectangle(base, (124, 128), (196, 162), (22, 20, 26), -1)
        cv2.putText(base, "EXIT", (126, 152), cv2.FONT_HERSHEY_SIMPLEX, 0.5, (70, 62, 78), 2)
        frames = []
        for t in range(count):
            u = t / max(1, count - 1)
            matrix = cv2.getRotationMatrix2D((w * 0.5, h * 0.5), 5.0 * u, 1.0 + 0.32 * u)
            img = cv2.warpAffine(base, matrix, (w, h), borderMode=cv2.BORDER_REPLICATE).astype(np.float32)
            # Dim blue -> dim crimson: hue swings hard while luma stays inside a narrow band, so the
            # photometric residual cannot rank the motion but the silhouette edges still can.
            img[..., 0] *= 0.70 + 1.70 * u
            img[..., 1] *= 1.00 - 0.30 * u
            img[..., 2] *= 1.00 - 0.55 * u
            frames.append(np.clip(img, 0, 255).astype(np.uint8))
        return frames

    def test_fit_parametric_motion_recovers_dark_silhouette_zoom_under_hue_swing(self):
        frames = self._make_dark_silhouette_zoom_frames(9)
        fit = mr.fit_parametric_motion(frames, anchor_local=0, sub_y=175)
        self.assertNotIn(fit["mode"], ("static", "low_confidence"))
        final = fit["trajectory"][-1]
        self.assertGreater(final["scale"], 1.16)
        self.assertLess(final["scale"], 1.60)
        self.assertLess(abs(final["rot"]), 9.0)
        for key in fit["keyframes"]:
            self.assertGreaterEqual(key["scale"], mr.SCALE_FLOOR)
            self.assertLessEqual(key["scale"], mr.SCALE_CEIL)
        self.assertLessEqual(fit["smoothness"]["maxRotStepDeg"], 6.0)

    def test_structure_fallback_keeps_static_dark_plate_at_identity(self):
        # No photometric OR structural change: the fallback must not invent motion.
        frames = []
        rng = np.random.default_rng(616)
        plate = np.full((200, 320, 3), 14, dtype=np.uint8)
        cv2.ellipse(plate, (160, 100), (52, 70), 0, 0, 360, (34, 30, 38), -1)
        cv2.ellipse(plate, (160, 100), (52, 70), 0, 0, 360, (60, 56, 66), 3)
        plate = np.clip(plate.astype(np.int16) + rng.integers(-1, 2, size=plate.shape, dtype=np.int16), 0, 255).astype(np.uint8)
        for _ in range(7):
            frames.append(plate.copy())
        fix = mr.fit_parametric_motion(frames, anchor_local=0, sub_y=175)
        self.assertEqual(fix["mode"], "static")
        self.assertEqual(fix["smoothness"]["maxStepPx"], 0.0)

    def test_structure_curve_support_rescores_on_full_frame_when_roi_overlap_collapses(self):
        # A small corner ROI under a strong push-in moves off itself, so the masked structure NCC
        # collapses for identity *and* for the curve. The pair must be re-scored on the full frame
        # instead of reporting (0.0, 0.0), which would read as "no structural evidence" and let the
        # photometric gate veto a geometrically correct zoom.
        w, h = 320, 200
        rng = np.random.default_rng(2727)
        base = np.full((h, w, 3), 22, dtype=np.uint8)
        for _ in range(180):
            cv2.circle(
                base,
                (int(rng.integers(8, w - 8)), int(rng.integers(8, h - 8))),
                int(rng.integers(3, 9)),
                tuple(int(c) for c in rng.integers(70, 240, size=3)),
                -1,
            )
        frames = []
        for t in range(5):
            matrix = cv2.getRotationMatrix2D((w * 0.5, h * 0.5), 0.0, 1.0 + 0.30 * t)
            frames.append(cv2.warpAffine(base, matrix, (w, h), borderMode=cv2.BORDER_REPLICATE))
        grays = [cv2.cvtColor(f, cv2.COLOR_RGB2GRAY) for f in frames]
        mask = np.zeros((h, w), dtype=np.uint8)
        mask[0:26, 0:26] = 255
        traj = [
            {"offsetX": 0.0, "offsetY": 0.0, "scale": 1.0 + 0.30 * t, "rot": 0.0} for t in range(5)
        ]
        support = mr._structure_curve_support(grays, mask, traj, [1, 2, 3, 4], 0, 1.0)
        self.assertIsNotNone(support)
        id_corr, curve_corr = support
        self.assertNotEqual((id_corr, curve_corr), (0.0, 0.0))
        self.assertGreater(curve_corr, id_corr + 0.02)

    def _make_hue_swing_zoom_frames(self, count: int = 9) -> list[np.ndarray]:
        """Whole-plate push-in (0.65x -> 1.35x) under a global blue -> red grade.

        The grade drives R up and B down, so every pixel's luma moves by tens of levels and the
        raw photometric residual stays large no matter how well the geometry is warped. Mean
        exposure is normalized per frame, so this never reads as a flash or a fade.
        """
        w, h = 320, 200
        rng = np.random.default_rng(5150)
        scene = np.full((h, w, 3), (34, 44, 118), dtype=np.uint8)
        for _ in range(90):
            cv2.circle(
                scene,
                (int(rng.integers(0, w)), int(rng.integers(0, h))),
                int(rng.integers(3, 9)),
                tuple(int(c) for c in rng.integers(20, 150, size=3)),
                -1,
            )
        # Subject is red-dominant (dims as B drops) with hue-neutral internal marks, so its outline
        # and internal edges survive the grade even while the whole palette swings.
        fg = np.full((120, 160, 3), (196, 62, 48), dtype=np.uint8)
        cv2.rectangle(fg, (10, 10), (149, 109), (232, 232, 228), 3)
        cv2.circle(fg, (52, 58), 20, (18, 18, 22), -1)
        cv2.rectangle(fg, (86, 38), (138, 90), (250, 250, 246), -1)
        cv2.putText(fg, "PUSH", (76, 84), cv2.FONT_HERSHEY_SIMPLEX, 0.55, (16, 16, 18), 2)
        scene[40:160, 80:240] = fg

        target_luma = 92.0
        frames = []
        for t in range(count):
            u = t / max(1, count - 1)
            sc = 0.65 + 0.70 * u
            matrix = cv2.getRotationMatrix2D((w * 0.5, h * 0.5), 0.0, sc)
            img = cv2.warpAffine(scene, matrix, (w, h), borderMode=cv2.BORDER_REPLICATE)
            graded = img.astype(np.float32)
            graded[..., 0] *= 0.55 + 1.90 * u
            graded[..., 1] *= 1.05 - 0.30 * u
            graded[..., 2] *= 1.90 - 1.35 * u
            graded = np.clip(graded, 0, 255)
            mean_luma = float(cv2.cvtColor(graded.astype(np.uint8), cv2.COLOR_RGB2GRAY).mean())
            graded += target_luma - mean_luma
            frames.append(np.clip(graded, 0, 255).astype(np.uint8))
        return frames

    def test_fit_parametric_motion_recovers_zoom_across_blue_to_red_grade(self):
        frames = self._make_hue_swing_zoom_frames(9)
        fit = mr.fit_parametric_motion(frames, anchor_local=0, sub_y=175)
        # The color swing must not be allowed to veto a geometrically correct curve.
        self.assertNotIn(fit["mode"], ("static", "low_confidence"))
        self.assertNotEqual(
            fit["metrics"].get("note"), "photometric_curve_did_not_improve_identity"
        )
        traj = fit["trajectory"]
        span = traj[-1]["scale"] / max(1e-6, traj[0]["scale"])
        # 0.65x -> 1.35x about the anchor is a 2.08x span.
        self.assertAlmostEqual(span, 1.35 / 0.65, delta=0.45)
        self.assertGreater(span, 1.55)
        for key in fit["keyframes"]:
            self.assertGreaterEqual(key["scale"], mr.SCALE_FLOOR)
            self.assertLessEqual(key["scale"], mr.SCALE_CEIL)

    def _make_dark_aperture_roll_frames(self, count: int = 9) -> list[np.ndarray]:
        """Dark plate whose only geometry is a bright doorway: roll 0 -> +12 deg, 1.0x -> 1.30x."""
        w, h = 320, 200
        rng = np.random.default_rng(6161)
        base = np.full((h, w, 3), 13, dtype=np.uint8)
        base = np.clip(
            base.astype(np.int16) + rng.integers(-2, 3, size=(h, w, 1), dtype=np.int16), 0, 255
        ).astype(np.uint8)
        cv2.rectangle(base, (96, 38), (202, 162), (46, 42, 52), -1)  # door frame slab
        cv2.rectangle(base, (110, 50), (188, 150), (214, 208, 196), -1)  # bright aperture
        cv2.line(base, (110, 84), (188, 84), (150, 146, 138), 2)
        cv2.rectangle(base, (134, 100), (164, 140), (20, 18, 24), -1)  # figure in the opening

        frames = []
        for t in range(count):
            u = t / max(1, count - 1)
            matrix = cv2.getRotationMatrix2D((w * 0.5, h * 0.5), 12.0 * u, 1.0 + 0.30 * u)
            frames.append(cv2.warpAffine(base, matrix, (w, h), borderMode=cv2.BORDER_REPLICATE))
        return frames

    def test_fit_parametric_motion_recovers_doorway_roll_and_push(self):
        frames = self._make_dark_aperture_roll_frames(9)
        fit = mr.fit_parametric_motion(frames, anchor_local=0, sub_y=175)
        self.assertNotIn(fit["mode"], ("static", "low_confidence"))
        final = fit["trajectory"][-1]
        # A +12 degree image-space roll reads back as rot = -12 under the keyframe convention
        # (getRotationMatrix2D(center, -rot, scale)); only the magnitude matters here.
        self.assertGreater(abs(final["rot"]), 5.0)
        self.assertLess(final["rot"], -5.0)
        self.assertGreater(final["scale"], 1.12)
        self.assertLessEqual(fit["smoothness"]["maxRotStepDeg"], 8.0)
        for key in fit["keyframes"]:
            self.assertGreaterEqual(key["scale"], mr.SCALE_FLOOR)
            self.assertLessEqual(key["scale"], mr.SCALE_CEIL)

    def _make_pan_push_frames(self, count: int = 8) -> list[np.ndarray]:
        """Textured plate panning (3, 2)px/frame and pushing in 2%/frame, on an oversized canvas."""
        w, h = 320, 200
        rng = np.random.default_rng(8181)
        canvas = np.full((h + 160, w + 200, 3), 24, dtype=np.uint8)
        for _ in range(320):
            px = int(rng.integers(6, w + 194))
            py = int(rng.integers(6, h + 154))
            col = tuple(int(c) for c in rng.integers(80, 235, size=3))
            cv2.circle(canvas, (px, py), int(rng.integers(4, 9)), col, -1)
        frames = []
        for t in range(count):
            matrix = cv2.getRotationMatrix2D((220.0, 140.0), 0.0, 1.0 + 0.02 * t)
            zoomed = cv2.warpAffine(canvas, matrix, (w + 200, h + 160), borderMode=cv2.BORDER_REPLICATE)
            x0, y0 = 60 + 3 * t, 40 + 2 * t
            frames.append(zoomed[y0 : y0 + h, x0 : x0 + w].copy())
        return frames

    def test_fit_parametric_motion_final_key_holds_last_registered_frame(self):
        # Frames 8-9 are blown-out flashes, so frame 7 is the last measured sample. The fit window
        # must end there: an endpoint knot past the sampled support is unconstrained, so it used
        # to evaluate back to identity and snap the plate to (0, 0, 1.0) on the shot's last frame.
        frames = self._make_pan_push_frames(8)
        frames.extend(np.full_like(frames[0], 246) for _ in range(2))
        fit = mr.fit_parametric_motion(frames, anchor_local=0, sub_y=160)
        self.assertEqual(len(fit["trajectory"]), 10)
        self.assertNotIn(fit["mode"], ("static", "low_confidence"))
        last_key = fit["keyframes"][-1]
        self.assertEqual(last_key["f"], 7)
        # `_smooth_keys_for` marks the final knot `ease: hold`, so it must carry through to n - 1.
        final = fit["trajectory"][-1]
        self.assertAlmostEqual(final["offsetX"], float(last_key["offsetX"]), places=3)
        self.assertAlmostEqual(final["offsetY"], float(last_key["offsetY"]), places=3)
        self.assertAlmostEqual(final["scale"], float(last_key["scale"]), places=5)
        self.assertAlmostEqual(final["rot"], float(last_key["rot"]), places=3)
        # And it must still hold the measured pan/push instead of falling back to identity.
        self.assertGreater(abs(final["offsetX"]) + abs(final["offsetY"]), 5.0)
        self.assertGreater(final["scale"], 1.02)
        self.assertNotEqual((final["offsetX"], final["offsetY"], final["scale"]), (0.0, 0.0, 1.0))


if __name__ == "__main__":
    unittest.main()
