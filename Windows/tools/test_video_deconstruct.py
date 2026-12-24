import importlib.util
import json
import sys
import tempfile
import unittest
from pathlib import Path

import cv2
import numpy as np


def _load(name: str):
    spec = importlib.util.spec_from_file_location(name, Path(__file__).with_name(f"{name}.py"))
    mod = importlib.util.module_from_spec(spec)
    sys.modules[spec.name] = mod
    spec.loader.exec_module(mod)
    return mod


vd = _load("video_deconstruct")


class VideoDeconstructTests(unittest.TestCase):
    def test_deconstruct_extracts_clean_anchors_holds_and_seedream_template(self):
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            vid_path = root / "sample.mp4"
            out_dir = root / "decon"

            w, h = 320, 200
            fourcc = cv2.VideoWriter_fourcc(*"mp4v")
            writer = cv2.VideoWriter(str(vid_path), fourcc, 15.0, (w, h))
            assert writer.isOpened()
            try:
                rng = np.random.default_rng(12)
                bg0 = rng.integers(15, 45, size=(h, w, 3), dtype=np.uint8)
                for _ in range(90):
                    cx = int(rng.integers(10, w - 10))
                    cy = int(rng.integers(10, 150))
                    cv2.circle(bg0, (cx, cy), 4, (110, 120, 130), -1)
                for t in range(10):
                    fr = bg0.copy()
                    # Held for t<4, then white FG card moves independently over static BG
                    dx = 0 if t < 4 else (t - 3) * 8
                    cv2.rectangle(fr, (60 + dx, 40), (120 + dx, 100), (240, 240, 240), -1)
                    cv2.circle(fr, (78 + dx, 68), 6, (20, 20, 220), -1)
                    cv2.putText(fr, "BADGE", (8, 22), cv2.FONT_HERSHEY_SIMPLEX, 0.5, (255, 255, 255), 2)
                    cv2.putText(fr, "SUB LINE", (70, 180), cv2.FONT_HERSHEY_SIMPLEX, 0.5, (255, 255, 255), 2)
                    writer.write(fr)
                # Hard cut to crimson shot at frame 10..17
                for t in range(8):
                    fr = np.full((h, w, 3), (20, 20, 200), dtype=np.uint8)
                    cv2.circle(fr, (160, 80), 28, (250, 250, 250), -1)
                    cv2.putText(fr, "BADGE", (8, 22), cv2.FONT_HERSHEY_SIMPLEX, 0.5, (255, 255, 255), 2)
                    writer.write(fr)
            finally:
                writer.release()

            report = vd.deconstruct(vid_path, out_dir, min_shot_frames=5)
            self.assertEqual(report["totalFrames"], 18)
            self.assertEqual(report["shotCount"], 2)
            self.assertTrue((out_dir / "deconstruction.json").is_file())
            self.assertTrue((out_dir / "stage1_plan.json").is_file())
            self.assertTrue((out_dir / "shots_board.jpg").is_file())
            tmpl = json.loads((out_dir / "seedream_manifest_template.json").read_text(encoding="utf-8"))
            self.assertGreaterEqual(len(tmpl["items"]), 2)
            self.assertIn("toneGuardrail", tmpl["items"][0])
            self.assertIn("promptGuidance", tmpl["items"][0])
            for s in report["shots"]:
                self.assertIn("toneGuardrail", s)
                self.assertIn("invertStrobes", s)
                self.assertIn("poseAnchors", s)
                self.assertIn("hasIndependentFgMotion", s)
                self.assertIn("fgVsBgDeltaPx", s)
                self.assertIn("bgKeyframesLocal", s)
                self.assertIn("fgKeyframesLocal", s)
                self.assertIn("fxHints", s)
                self.assertIn("colorRamp", s)
                self.assertIn("exposureRamp", s)
                self.assertIn("wipeExit", s)
                self.assertTrue(Path(s["poseAnchors"][0]["cleanPath"]).is_file())
            s0 = report["shots"][0]
            self.assertTrue(s0["needsLayerDecomp"])
            self.assertTrue(s0["hasIndependentFgMotion"])
            self.assertGreaterEqual(s0["fgVsBgDeltaPx"], 6.0)
            self.assertIsNotNone(s0["decompLayerStem"])
            decomp_items = [it for it in tmpl["items"] if it.get("model") == "seedream/5-5-layer-decomposition"]
            self.assertGreaterEqual(len(decomp_items), 1)
            self.assertEqual(decomp_items[0]["stem"], s0["decompLayerStem"])
            self.assertTrue(decomp_items[0]["image"].startswith("assets_seedream/"))
            self.assertIn("parametricMotion", s0)
            self.assertIn("subSegments", s0)
            self.assertLessEqual(len(s0["parametricMotion"]["keyframes"]), 4)
            for seg in s0["subSegments"]:
                self.assertIn("colorSpec", seg)
                self.assertIn("redPct", seg["colorSpec"])

    def test_sub_segment_color_spec_and_midpoint_anchor(self):
        grey = np.full((60, 96, 3), (18, 18, 18), dtype=np.uint8)
        pale = np.full((60, 96, 3), (196, 170, 178), dtype=np.uint8)
        crimson = np.full((60, 96, 3), (176, 12, 24), dtype=np.uint8)

        spec = vd.compute_color_spec([crimson], 54)
        self.assertGreater(spec["redPct"], 80.0)
        self.assertEqual(spec["finishMode"], "crimson-graphic")

        # S24 scenario: the beat starts on a pale frame and only becomes crimson at the midpoint.
        shift = vd.segment_midpoint_shift(pale, crimson, 54)
        self.assertLess(shift["rgbCorr"], 0.72)
        self.assertGreaterEqual(shift["redPctDelta"], 10.0)
        steady = vd.segment_midpoint_shift(crimson, crimson, 54)
        self.assertGreaterEqual(steady["rgbCorr"], 0.72)
        self.assertEqual(steady["redPctDelta"], 0.0)

        with tempfile.TemporaryDirectory() as td:
            anchors = Path(td)
            frames = [grey] * 10 + [pale] + [crimson] * 5
            beats = [
                {"index": 0, "startLocal": 0, "endLocalExclusive": 10, "anchorLocal": 0},
                {"index": 1, "startLocal": 10, "endLocalExclusive": 16, "anchorLocal": 10},
            ]
            vd.annotate_sub_segment_colors(frames, beats, set(), 54, "S24", 755, anchors)
            self.assertEqual(beats[0]["colorSpec"]["redPct"], 0.0)
            self.assertGreater(beats[1]["colorSpec"]["redPct"], 80.0)
            self.assertEqual(beats[1]["midAnchorLocal"], 13)
            mid_path = Path(str(beats[1]["midAnchorPath"]))
            self.assertTrue(mid_path.is_file())
            self.assertEqual(mid_path.name, "S24_seg01_mid_f768.png")
            self.assertEqual(mid_path.parent, anchors)
            # The first beat is a steady grey hold: no misleading midpoint anchor is emitted.
            self.assertNotIn("midAnchorPath", beats[0])

    def test_deconstruct_asset_pack_mode_catalogs_and_skips_cloud_items(self):
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            vid_path = root / "sample.mp4"
            pack_dir = root / "input"
            out_dir = root / "decon"
            pack_dir.mkdir()

            w, h = 320, 200
            rng = np.random.default_rng(9)
            scene = rng.integers(20, 50, size=(h, w, 3), dtype=np.uint8)
            for _ in range(80):
                cx = int(rng.integers(20, w - 20))
                cy = int(rng.integers(20, 140))
                cv2.circle(scene, (cx, cy), 5, (230, 220, 190), -1)
            cv2.rectangle(scene, (90, 30), (220, 130), (240, 240, 240), -1)
            cv2.putText(scene, "HERO", (105, 85), cv2.FONT_HERSHEY_SIMPLEX, 0.9, (210, 25, 25), 2)

            # Save clean sprite asset into pack directory
            sprite = scene[30:130, 90:220].copy()
            cv2.imencode(".png", sprite)[1].tofile(str(pack_dir / "hero_card.png"))
            (pack_dir / "cape.svg").write_text("<svg xmlns='http://www.w3.org/2000/svg' width='100' height='100'></svg>", encoding="utf-8")

            writer = cv2.VideoWriter(str(vid_path), cv2.VideoWriter_fourcc(*"mp4v"), 15.0, (w, h))
            assert writer.isOpened()
            try:
                for _ in range(8):
                    writer.write(scene)
            finally:
                writer.release()

            report = vd.deconstruct(vid_path, out_dir, min_shot_frames=5, asset_pack=pack_dir)
            tmpl = json.loads((out_dir / "seedream_manifest_template.json").read_text(encoding="utf-8"))
            self.assertEqual(tmpl["mode"], "asset-pack-reuse")
            self.assertTrue(tmpl["cloudCallsSkipped"])
            self.assertEqual(tmpl["items"], [])
            self.assertTrue((out_dir / "asset_pack_matches.json").is_file())
            self.assertEqual(len(report["assetInventory"]), 2)
            self.assertEqual(report["shots"][0]["parametricMotion"]["mode"], "static")
            self.assertIn("bgParametricMotion", report["shots"][0])
            self.assertIn("fgParametricMotion", report["shots"][0])
            self.assertIn("elementMotionSummary", report["shots"][0])
            self.assertGreaterEqual(len(report["shots"][0]["matchedAssets"]), 1)
            self.assertEqual(report["shots"][0]["matchedAssets"][0]["asset"], "hero_card.png")
            self.assertIn("colorSpec", report["shots"][0])
            self.assertIn("motionEnergyProfile", report["shots"][0])
            self.assertTrue((out_dir / "prepared_assets").is_dir())

    def test_deconstruct_emits_motion_energy_profile_and_classifies_curves(self):
        # 1. Direct curve classifier checks (exponential_burst, whip_stepped, smooth, hold_dominant)
        exp_prof = vd.compute_motion_energy_profile(
            [0.2, 0.3, 0.5, 1.2, 3.8, 9.5, 22.0, 90.0],
            flash_locals={8},
            shot_holds=set(),
            duration=9,
            param_mode="smooth",
        )
        self.assertEqual(exp_prof["recommendedCurve"], "exponential_burst")
        self.assertAlmostEqual(exp_prof["peakDelta"], 22.0, places=3)
        self.assertAlmostEqual(
            exp_prof["burstRatio"],
            round(exp_prof["peakDelta"] / max(1e-4, exp_prof["meanDelta"]), 3),
            places=3,
        )
        self.assertIn(7, exp_prof["peakFramesLocal"])
        self.assertNotIn(8, exp_prof["peakFramesLocal"])

        whip_prof = vd.compute_motion_energy_profile(
            [0.05, 0.05, 16.0, 0.05, 0.05, 15.0],
            flash_locals=set(),
            shot_holds={1, 2, 4, 5},
            duration=7,
            param_mode="stepped",
        )
        self.assertEqual(whip_prof["recommendedCurve"], "whip_stepped")

        smooth_prof = vd.compute_motion_energy_profile(
            [4.0, 4.1, 3.9, 4.2, 4.0],
            flash_locals=set(),
            shot_holds=set(),
            duration=6,
            param_mode="smooth",
        )
        self.assertEqual(smooth_prof["recommendedCurve"], "smooth")

        hold_prof = vd.compute_motion_energy_profile(
            [0.02, 0.01, 0.03, 0.02, 0.01],
            flash_locals=set(),
            shot_holds={1, 2, 3, 4, 5},
            duration=6,
            param_mode="static",
        )
        self.assertEqual(hold_prof["recommendedCurve"], "hold_dominant")

        # 2. End-to-end video with centered accelerating 2.6x zoom-in shot + static hold shot
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            vid_path = root / "burst_zoom.mp4"
            out_dir = root / "decon"

            w, h = 320, 200
            hi_w, hi_h = w * 3, h * 3
            rng = np.random.default_rng(77)
            canvas = np.full((hi_h, hi_w, 3), 65, dtype=np.uint8)
            for _ in range(90):
                cx = int(rng.integers(40, hi_w - 40))
                cy = int(rng.integers(40, hi_h - 40))
                col = tuple(int(c) for c in rng.integers(85, 165, size=3))
                cv2.circle(canvas, (cx, cy), int(rng.integers(24, 58)), col, -1)
            cv2.circle(canvas, (hi_w // 2, hi_h // 2), 85, (185, 130, 110), -1)
            cv2.rectangle(canvas, (hi_w // 2 - 42, hi_h // 2 - 42), (hi_w // 2 + 42, hi_h // 2 + 42), (45, 50, 60), 6)

            writer = cv2.VideoWriter(str(vid_path), cv2.VideoWriter_fourcc(*"mp4v"), 15.0, (w, h))
            assert writer.isOpened()
            try:
                # Shot 0: exponential burst centered zoom 1.0x -> 2.5x over 14 frames
                for t in range(14):
                    u = t / 13.0
                    sc = 1.0 + 0.12 * u + 1.38 * (u ** 4.5)
                    hw_c = int(round((hi_w * 0.5) / sc))
                    hh_c = int(round((hi_h * 0.5) / sc))
                    crop = canvas[hi_h // 2 - hh_c : hi_h // 2 + hh_c, hi_w // 2 - hw_c : hi_w // 2 + hw_c]
                    fr = cv2.resize(crop, (w, h), interpolation=cv2.INTER_AREA)
                    writer.write(fr)
                # Shot 1: hard cut to static crimson card
                static_fr = np.full((h, w, 3), (20, 20, 195), dtype=np.uint8)
                cv2.circle(static_fr, (160, 100), 32, (245, 245, 245), -1)
                for _ in range(7):
                    writer.write(static_fr)
            finally:
                writer.release()

            report = vd.deconstruct(vid_path, out_dir, min_shot_frames=5)
            self.assertEqual(report["shotCount"], 2)
            s0, s1 = report["shots"][0], report["shots"][1]
            for s in (s0, s1):
                prof = s["motionEnergyProfile"]
                for key in ("peakDelta", "meanDelta", "burstRatio", "peakFramesLocal", "recommendedCurve"):
                    self.assertIn(key, prof)
            self.assertNotEqual(s0["parametricMotion"]["mode"], "low_confidence")
            self.assertGreaterEqual(s0["cameraNetMotion"]["dScale"], 0.8)
            self.assertEqual(s0["motionEnergyProfile"]["recommendedCurve"], "exponential_burst")
            self.assertEqual(s1["motionEnergyProfile"]["recommendedCurve"], "hold_dominant")


    def _ramp_scene(self, size: tuple[int, int] = (160, 96)) -> np.ndarray:
        w, h = size
        scene = np.zeros((h, w, 3), dtype=np.uint8)
        scene[:] = (46, 52, 62)
        cv2.rectangle(scene, (18, 16), (76, 62), (126, 122, 116), -1)
        cv2.circle(scene, (108, 46), 17, (92, 96, 104), -1)
        cv2.putText(scene, "ACT", (26, 48), cv2.FONT_HERSHEY_SIMPLEX, 0.6, (214, 208, 200), 2)
        return scene

    def test_detect_frame_ramps_flags_exposure_whiteout_but_not_static(self):
        scene = self._ramp_scene()
        frames = []
        for t in range(10):
            u = t / 9.0
            # Monotone relight to full white: geometry stays put, exposure does not.
            frames.append(np.clip(scene.astype(np.float32) * (1.0 - u) + 255.0 * u, 0, 255).astype(np.uint8))
        hints = vd.detect_frame_ramps(frames, 90)
        self.assertIn("exposureRamp", hints)
        ramp = hints["exposureRamp"]
        self.assertGreater(ramp["brightnessGain"], 2.0)
        self.assertGreater(ramp["whiteoutOpacity"], 0.5)
        self.assertGreaterEqual(ramp["edgeReuse"], 0.30)
        self.assertGreater(ramp["endLocal"], ramp["startLocal"])
        self.assertNotIn("colorRamp", hints)

        # A static scene (same palette, same brightness) must stay quiet.
        static = [scene.copy() for _ in range(10)]
        self.assertEqual(vd.detect_frame_ramps(static, 90), {})

    def test_detect_frame_ramps_flags_hue_ramp_with_stable_edges(self):
        scene = self._ramp_scene().astype(np.float32)
        frames = []
        for t in range(10):
            u = t / 9.0
            img = scene.copy()
            # Cyan -> crimson channel migration: the crimson share climbs monotonically while the
            # drawn geometry is untouched, so this is a relight of the same plate, not a new shot.
            img[..., 0] *= 0.40 + 1.60 * u
            img[..., 1] *= 1.00 - 0.70 * u
            img[..., 2] *= 1.00 - 0.80 * u
            frames.append(np.clip(img, 0, 255).astype(np.uint8))
        hints = vd.detect_frame_ramps(frames, 90)
        self.assertIn("colorRamp", hints)
        ramp = hints["colorRamp"]
        self.assertGreater(abs(ramp["hueShiftDeg"]), 18.0)
        self.assertGreater(ramp["crimsonMix"], 0.10)
        self.assertGreater(float(ramp["edgeReuse"]), 0.30)
        self.assertGreaterEqual(ramp["monotonic"], 0.72)
        static = [self._ramp_scene() for _ in range(10)]
        self.assertEqual(vd.detect_frame_ramps(static, 90), {})

    def test_detect_wipe_exit_flags_opening_occluder_and_ignores_static(self):
        w, h = 200, 96
        rng = np.random.default_rng(77)
        bg = rng.integers(60, 130, size=(h, w, 3), dtype=np.uint8)
        cv2.circle(bg, (w // 2, 50), 16, (230, 220, 60), -1)
        cv2.putText(bg, "REVEAL", (58, 88), cv2.FONT_HERSHEY_SIMPLEX, 0.5, (245, 245, 245), 1)
        frames = []
        for t in range(14):
            fr = bg.copy()
            if t < 3:
                x0 = 20 - t * 35
                cv2.rectangle(fr, (x0, 0), (x0 + 70, 88), (16, 16, 20), -1)
                cv2.putText(
                    fr, "TITLE", (max(2, x0 + 8), 52), cv2.FONT_HERSHEY_SIMPLEX, 0.55, (240, 240, 240), 2
                )
            frames.append(fr)
        wipe = vd.detect_wipe_exit(frames, 90)
        self.assertIsNotNone(wipe)
        self.assertGreaterEqual(wipe["revealedAnchorLocal"], 2)
        self.assertLessEqual(wipe["revealedAnchorLocal"], 6)
        self.assertEqual(wipe["exitEndLocal"], wipe["revealedAnchorLocal"] - 1)
        self.assertGreater(wipe["occluderAreaFrac"], 0.10)
        self.assertLess(wipe["exitDx"], -10.0)
        self.assertEqual(len(wipe["occluderBoxesLocal"]), wipe["exitEndLocal"] + 1)
        # Static plate with no occluder: nothing to reveal.
        self.assertIsNone(vd.detect_wipe_exit([bg.copy() for _ in range(14)], 90))


if __name__ == "__main__":
    unittest.main()
