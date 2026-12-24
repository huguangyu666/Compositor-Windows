import importlib.util
import sys
import tempfile
import unittest
from pathlib import Path
from unittest import mock

import cv2
import numpy as np


spec = importlib.util.spec_from_file_location(
    "bench_4shot", Path(__file__).with_name("bench_4shot.py")
)
bench = importlib.util.module_from_spec(spec)
sys.modules[spec.name] = bench
spec.loader.exec_module(bench)


class BenchPlanTests(unittest.TestCase):
    def test_parse_shot_list_normalizes_and_dedupes(self):
        self.assertEqual(bench.parse_shot_list("S04, s8;S019,S04"), ["S04", "S08", "S19"])
        self.assertEqual(bench.parse_shot_list(""), [])

    def test_eval_motion_keeps_full_scale_range_without_clamping(self):
        pm = {
            "keyframes": [
                {"f": 0, "ease": "linear", "offsetX": 0.0, "offsetY": 0.0, "scale": 0.42, "rot": 0.0},
                {"f": 10, "ease": "hold", "offsetX": 120.0, "offsetY": -40.0, "scale": 3.4, "rot": 0.0},
            ]
        }
        traj = bench.eval_motion(pm, 11)
        self.assertAlmostEqual(traj[0]["scale"], 0.42, places=6)
        self.assertAlmostEqual(traj[-1]["scale"], 3.4, places=6)
        self.assertGreater(traj[-1]["scale"] - traj[0]["scale"], 2.5)
        self.assertAlmostEqual(traj[5]["offsetX"], 60.0, delta=0.5)

    def test_motion_validation_flags_runaway_scale_and_offset(self):
        traj = [{"offsetX": 3958.0, "offsetY": -533.0, "scale": -5.3, "rot": 0.0}]
        issues = bench.motion_validation(
            {"keyframes": [{"f": 0}]}, traj, 1280, 720, "S20 bgParametricMotion"
        )
        codes = {code for code, _ in issues}
        self.assertIn("invalid_param_scale", codes)
        self.assertIn("implausible_param_offset", codes)
        clean = bench.motion_validation(
            {"keyframes": [{"f": 0}]},
            [{"offsetX": 12.0, "offsetY": -6.0, "scale": 1.04, "rot": 0.0}],
            1280,
            720,
            "S04 bgParametricMotion",
        )
        self.assertEqual(clean, [])

    def test_solve_subsegment_motion_writes_back_to_source_segments(self):
        class FakeMotionRetarget:
            def fit_parametric_motion(self, frames, anchor_local, true_holds, sub_y):
                last = max(0, len(frames) - 1)
                return {
                    "mode": "smooth",
                    "confidence": 0.9,
                    "keyframes": [
                        {"f": 0, "ease": "linear", "offsetX": 0.0, "offsetY": 0.0, "scale": 1.0, "rot": 0.0},
                        {"f": last, "ease": "hold", "offsetX": 6.0, "offsetY": -3.0, "scale": 1.05, "rot": 0.0},
                    ],
                    "smoothness": 0.5,
                    "metrics": {"ok": True},
                }

        shot = {
            "subSegments": [
                {
                    "index": 0,
                    "startLocal": 0,
                    "endLocalExclusive": 10,
                    "anchorLocal": 1,
                    "parametricMotion": {"mode": "static", "keyframes": [{"f": 0, "scale": 1.0}]},
                },
                {
                    "index": 1,
                    "startLocal": 10,
                    "endLocalExclusive": 20,
                    "anchorLocal": 11,
                    "parametricMotion": {"mode": "low_confidence", "keyframes": [{"f": 0, "scale": 1.0}]},
                },
            ]
        }
        frames = [np.zeros((54, 96, 3), dtype=np.uint8) for _ in range(20)]
        updated = bench._solve_subsegment_motion(FakeMotionRetarget(), shot, frames, 42)
        self.assertEqual(updated, 2)
        for seg in shot["subSegments"]:
            self.assertEqual(seg["parametricMotion"]["mode"], "smooth")
            self.assertEqual(seg["parametricMotion"]["keyframes"][-1]["f"], 9)

    def test_plate_rect_covers_inverse_warped_corners_for_zoom_out(self):
        w, h = 320, 180
        traj = [{"offsetX": 0.0, "offsetY": 0.0, "scale": 0.5, "rot": 0.0} for _ in range(4)]
        rect = bench.plate_rect_for_motion(traj, w, h)
        self.assertLessEqual(rect[0], 0)
        self.assertLessEqual(rect[1], 0)
        self.assertGreaterEqual(rect[2], w)
        self.assertGreaterEqual(rect[3], h)
        # A 0.5x zoom-out must show content outside the original frame on every side.
        self.assertLess(rect[0], -w // 4)
        self.assertLess(rect[1], -h // 4)
        self.assertGreater(rect[2], w + w // 4)
        self.assertGreater(rect[3], h + h // 4)

    def test_pad_plate_edge_uses_barcode_free_edge_fill(self):
        plate = np.full((8, 6, 3), (10, 20, 30), dtype=np.uint8)
        padded = bench.pad_plate_edge(plate, (-3, -2, 9, 11))
        self.assertEqual(padded.shape[:2], (13, 12))
        # The inner plate is copied pixel-exact at the asymmetric pad offset.
        self.assertTrue(np.array_equal(padded[2:10, 3:9], plate))
        # A flat plate stays flat: the edge fill must not invent a barcode strip. The plate color is
        # (10, 20, 30), so the pooled 3-channel std is 8.165 even when every pixel is identical;
        # only the per-channel spread can tell flat from barcoded.
        self.assertLess(float(padded.astype(np.float32).std(axis=(0, 1)).max()), 1.0)

    def test_color_grade_pushes_dark_pixels_crimson_without_touching_bright_light(self):
        grade = bench._color_grade({"stdLuma": 83.8, "redPct": 24.4, "finishMode": "crimson-graphic"})
        self.assertGreater(grade["crimson"], 0.0)
        frame = np.full((8, 8, 3), (20, 20, 20), dtype=np.uint8)
        frame[:4] = (225, 225, 225)
        graded = bench.apply_color_grade(frame, grade)
        dark_delta = int(graded[-1, -1, 2]) - 20  # red channel in BGR
        self.assertGreater(dark_delta, 5)
        # Bright doorway light stays neutral (crimson weight fades out above ~205 luma).
        bright = graded[2, 2]
        self.assertGreaterEqual(int(bright[2]), 200)
        self.assertEqual(int(bright[0]), int(bright[1]))
        self.assertEqual(int(bright[1]), int(bright[2]))
        self.assertIs(bench.apply_color_grade(frame, None), frame)

    def test_shape_track_for_energy_restores_burst_acceleration(self):
        traj = [
            {"offsetX": float(t * 10.0), "offsetY": 0.0, "scale": 1.0, "rot": 0.0}
            for t in range(21)
        ]
        profile = {"recommendedCurve": "exponential_burst", "peakFramesLocal": [4, 5]}
        shaped, key_times = bench._shape_track_for_energy(traj, 0, 21, profile, uniform_knots=True)
        self.assertGreater(shaped[4]["offsetX"], traj[4]["offsetX"] + 15.0)
        self.assertIn(4, key_times)
        # Non-uniform curves keep their fitted shape untouched.
        same, no_keys = bench._shape_track_for_energy(traj, 0, 21, profile, uniform_knots=False)
        self.assertEqual(same[4]["offsetX"], traj[4]["offsetX"])
        self.assertEqual(no_keys, [])

    def test_sub_segments_parses_temporal_beats_and_ignores_single(self):
        shot = {
            "subSegments": [
                {"index": 1, "startLocal": 26, "endLocalExclusive": 44, "anchorLocal": 30},
                {"index": 0, "startLocal": 0, "endLocalExclusive": 26, "anchorLocal": 1},
            ]
        }
        segs = bench._sub_segments(shot)
        self.assertEqual([s["index"] for s in segs], [0, 1])
        self.assertEqual((segs[0]["startLocal"], segs[1]["endLocalExclusive"]), (0, 44))
        single = {"subSegments": [{"index": 0, "startLocal": 0, "endLocalExclusive": 44}]}
        self.assertEqual(bench._sub_segments(single), [])

    def test_make_bg_layer_spec_uses_rebased_segment_motion(self):
        frames = 20
        static = [{"offsetX": 0.0, "offsetY": 0.0, "scale": 1.0, "rot": 0.0} for _ in range(frames)]
        seg = {
            "index": 2,
            "startLocal": 10,
            "endLocalExclusive": 20,
            "parametricMotion": {
                "mode": "smooth",
                "keyframes": [
                    {"f": 0, "ease": "linear", "offsetX": 0.0, "offsetY": 0.0, "scale": 0.95, "rot": 0.0},
                    {"f": 9, "ease": "hold", "offsetX": -30.0, "offsetY": 20.0, "scale": 1.08, "rot": 0.0},
                ],
            },
        }
        spec = bench._make_bg_layer_spec("plate.png", 10, 20, frames, set(), static, seg=seg)
        self.assertEqual(spec["motionKey"], ("segment", 2))
        self.assertAlmostEqual(spec["traj"][10]["scale"], 0.95, places=4)
        self.assertGreater(spec["traj"][19]["scale"], 1.0)
        self.assertLess(spec["traj"][19]["offsetX"], -20.0)
        # The shot-level track is never mutated and still drives static/low-confidence beats.
        self.assertTrue(all(row["scale"] == 1.0 for row in static))
        static_seg = {
            "index": 1,
            "startLocal": 0,
            "endLocalExclusive": 10,
            "parametricMotion": {"mode": "static", "keyframes": [{"f": 0, "scale": 1.0}]},
        }
        fallback = bench._make_bg_layer_spec("plate.png", 0, 10, frames, set(), static, seg=static_seg)
        self.assertEqual(fallback["motionKey"], ("shot",))
        self.assertTrue(all(row["scale"] == 1.0 for row in fallback["traj"]))

    def test_make_bg_layer_spec_shapes_uniform_segment_curve_by_energy(self):
        frames = 20
        static = [{"offsetX": 0.0, "offsetY": 0.0, "scale": 1.0, "rot": 0.0} for _ in range(frames)]
        ramp = [{"offsetX": float(t), "offsetY": 0.0, "scale": 1.0, "rot": 0.0} for t in range(frames)]
        seg = {
            "index": 0,
            "startLocal": 0,
            "endLocalExclusive": 20,
            "parametricMotion": {
                "mode": "smooth",
                "keyframes": [
                    {"f": 0, "ease": "linear", "offsetX": 0.0, "offsetY": 0.0, "scale": 1.0, "rot": 0.0},
                    {"f": 19, "ease": "hold", "offsetX": 190.0, "offsetY": 0.0, "scale": 1.0, "rot": 0.0},
                ],
            },
        }
        profile = {"recommendedCurve": "exponential_burst", "peakFramesLocal": [6]}
        shaped = bench._make_bg_layer_spec("plate.png", 0, 20, frames, set(), static, seg=seg, profile=profile)
        self.assertGreater(shaped["traj"][6]["offsetX"], ramp[6]["offsetX"] + 20.0)
        self.assertIn(6, shaped["keyTimes"])

    def test_prepared_plate_override_is_suppressed_on_segment_color_mismatch(self):
        pale = {"redPct": 0.0}
        self.assertTrue(bench._prepared_color_mismatch("prepared_bg", pale, 60.0))
        self.assertTrue(bench._prepared_color_mismatch("prepared_plate", pale, 60.0))
        self.assertFalse(bench._prepared_color_mismatch("prepared_bg", pale, 10.0))
        self.assertFalse(bench._prepared_color_mismatch("sameShot", pale, 60.0))
        self.assertFalse(bench._prepared_color_mismatch("prepared_bg", pale, None))

    def test_resolve_bg_layers_switches_to_segment_color_matched_plate(self):
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            plates = root / "plates"
            plates.mkdir()
            grey = np.full((54, 96, 3), (24, 24, 24), dtype=np.uint8)
            crimson = np.full((54, 96, 3), (24, 18, 200), dtype=np.uint8)
            grey_path = plates / "S24_bg_clean.png"
            crimson_path = plates / "gpt_s24_crimson_silhouette_plate.png"
            anchor_grey = plates / "S24_a00_f720.png"
            anchor_crimson = plates / "S24_a02_f765.png"
            for path, image in (
                (grey_path, grey),
                (crimson_path, crimson),
                (anchor_grey, grey),
                (anchor_crimson, crimson),
            ):
                bench.write_png(path, image)
            shot = {
                "shotId": "S24",
                "startFrame": 0,
                "durationFrames": 20,
                "preparedAssets": {
                    "bgClean": str(grey_path),
                    "sourcePlate": str(grey_path),
                    "sameShotAssets": [crimson_path.name],
                },
                "colorSpec": {"p50": 68.0, "redPct": 50.0, "satMean": 0.5},
                "poseAnchors": [
                    {"index": 0, "localFrame": 1, "role": "primary", "cleanPath": str(anchor_grey)},
                    {"index": 2, "localFrame": 10, "role": "pose_change", "cleanPath": str(anchor_crimson)},
                ],
                "subSegments": [
                    {
                        "index": 0,
                        "startLocal": 0,
                        "endLocalExclusive": 10,
                        "anchorLocal": 1,
                        "colorSpec": {"p50": 24.0, "redPct": 0.0, "satMean": 0.0},
                        "midAnchorPath": str(anchor_grey),
                        "midAnchorLocal": 5,
                    },
                    {
                        "index": 1,
                        "startLocal": 10,
                        "endLocalExclusive": 20,
                        "anchorLocal": 10,
                        "colorSpec": {"p50": 68.0, "redPct": 100.0, "satMean": 0.95},
                        "midAnchorPath": str(anchor_crimson),
                        "midAnchorLocal": 15,
                    },
                ],
            }
            static = [{"offsetX": 0.0, "offsetY": 0.0, "scale": 1.0, "rot": 0.0} for _ in range(20)]
            specs = bench.resolve_bg_layers(shot, (root,), 20, static, set(), 96, 54)
            self.assertEqual(
                [Path(spec["path"]).name for spec in specs],
                ["S24_bg_clean.png", "gpt_s24_crimson_silhouette_plate.png"],
            )
            self.assertEqual((specs[0]["inFrame"], specs[0]["outFrame"]), (0, 10))
            self.assertEqual((specs[1]["inFrame"], specs[1]["outFrame"]), (10, 20))
            self.assertEqual(specs[1]["segments"], [1])
            self.assertEqual(specs[0]["origin"], "prepared_bg")
            self.assertEqual(specs[1]["origin"], "sameShot")

    def test_resolve_fg_layers_omits_source_plate_cutout_on_standalone_plate(self):
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            w, h = 96, 54
            source = np.full((h, w, 3), (30, 30, 30), dtype=np.uint8)
            crimson = np.full((h, w, 3), (30, 20, 190), dtype=np.uint8)
            disc = np.zeros((h, w), dtype=np.uint8)
            cv2.circle(disc, (48, 27), 10, 255, -1)
            yy, xx = np.mgrid[0:h, 0:w]
            texture = ((xx * 3 + yy * 5) % 120 + 90).astype(np.uint8)
            tex_rgb = np.stack([texture, texture, texture], axis=-1)
            source[disc > 0] = tex_rgb[disc > 0]
            fg = np.zeros((h, w, 4), dtype=np.uint8)
            fg[disc > 0, :3] = tex_rgb[disc > 0]
            fg[disc > 0, 3] = 255
            source_path = root / "S04_source_plate.png"
            crimson_path = root / "gpt_s04_red_star_center.png"
            fg_path = root / "S04_fg_cutout.png"
            bench.write_png(source_path, source)
            bench.write_png(crimson_path, crimson)
            bench.write_png(fg_path, fg)
            shot = {
                "shotId": "S04",
                "startFrame": 0,
                "durationFrames": 20,
                "hasIndependentFgMotion": True,
                "preparedAssets": {
                    "sourcePlate": str(source_path),
                    "bgClean": str(source_path),
                    "fgCutout": str(fg_path),
                    "tightBounds": {"x": 0, "y": 0, "width": w, "height": h, "canvasWidth": w, "canvasHeight": h},
                },
                "colorSpec": {"p50": 30.0, "redPct": 0.0, "satMean": 0.0},
                "poseAnchors": [
                    {"index": 0, "localFrame": 1, "role": "primary", "cleanPath": str(source_path)},
                    {"index": 1, "localFrame": 10, "role": "pose_change", "cleanPath": str(crimson_path)},
                ],
                "subSegments": [
                    {"index": 0, "startLocal": 0, "endLocalExclusive": 10, "anchorLocal": 1},
                    {"index": 1, "startLocal": 10, "endLocalExclusive": 20, "anchorLocal": 10},
                ],
            }
            bg_specs = [
                {"path": str(source_path), "origin": "prepared_bg", "segments": [0]},
                {"path": str(crimson_path), "origin": "sameShot", "segments": [1]},
            ]
            fg_traj = [{"offsetX": 0.0, "offsetY": 0.0, "scale": 1.0, "rot": 0.0} for _ in range(20)]
            specs = bench.resolve_fg_layers(shot, (root,), 20, None, fg_traj, set(), bg_specs)
            # Beat 0 keeps the cutout that is baked into its own source plate; beat 1 switched to a
            # standalone plate, so the same cutout is omitted instead of leaking across the cut.
            self.assertEqual(len(specs), 1)
            self.assertEqual(Path(specs[0]["path"]).name, "S04_fg_cutout.png")
            self.assertEqual(specs[0]["inFrame"], 0)
            self.assertLessEqual(specs[0]["outFrame"], 10)

    def test_compact_shot_metadata_keeps_anchors_and_prepared_assets(self):
        shot = {
            "poseAnchors": [
                {
                    "index": 2,
                    "localFrame": 46,
                    "globalFrame": 765,
                    "role": "primary",
                    "reason": "sharpest_base",
                    "corrFromPrimary": 1.0,
                    "rawPath": "raw.png",
                    "cleanPath": "clean.png",
                    "detectorNoise": [1, 2, 3],
                }
            ],
            "preparedAssets": {
                "bgClean": "bg.png",
                "sourcePlate": "src.png",
                "fgCutout": "fg.png",
                "quality": {"hardBorderCut": False},
                "sameShotAssets": [],
                "rejectedFg": ["other_shot.png: cross_shot_tag"],
            },
        }
        anchors = bench._compact_pose_anchors(shot)
        self.assertEqual(len(anchors), 1)
        self.assertEqual(anchors[0]["localFrame"], 46)
        self.assertEqual(anchors[0]["cleanPath"], "clean.png")
        self.assertNotIn("detectorNoise", anchors[0])
        prepared = bench._compact_prepared_assets(shot)
        self.assertEqual(prepared["bgClean"], "bg.png")
        self.assertIn("quality", prepared)
        self.assertNotIn("rejectedFg", prepared)
        self.assertNotIn("sameShotAssets", prepared)

    def test_hold_safe_keys_freeze_every_held_span(self):
        traj = [
            {"offsetX": float(t) * 3.0, "offsetY": 0.0, "scale": 1.0 + 0.01 * t, "rot": 0.0}
            for t in range(12)
        ]
        holds = {4, 5, 9}
        keys = bench.hold_safe_keys(traj, None, holds, 320, 180, (160.0, 90.0))
        by_frame = {key["frame"]: key for key in keys}
        for hold in holds:
            self.assertIn(hold - 1, by_frame)
            self.assertIn(hold, by_frame)
            self.assertEqual(by_frame[hold - 1]["values"], by_frame[hold]["values"])
            self.assertEqual(by_frame[hold]["interpolation"], "hold")
        for frame in (0, 11):
            self.assertIn(frame, by_frame)
        self.assertAlmostEqual(by_frame[0]["values"]["positionX"], 160.0, places=3)


    def test_frame_ramps_interpolate_exposure_and_color_ramps_smoothly(self):
        shot = {
            "exposureRamp": {
                "startLocal": 2,
                "endLocal": 10,
                "brightnessGain": 2.0,
                "whiteoutOpacity": 0.5,
            },
            "colorRamp": {"startLocal": 2, "endLocal": 10, "hueShiftDeg": 40.0, "crimsonMix": 0.30},
        }
        ramps = bench._frame_ramps(shot, 12)
        self.assertIsNotNone(ramps)
        self.assertEqual(len(ramps), 12)
        self.assertAlmostEqual(ramps[0]["gain"], 1.0)
        self.assertAlmostEqual(ramps[0]["whiteout"], 0.0)
        self.assertAlmostEqual(ramps[11]["gain"], 2.0, places=3)
        self.assertAlmostEqual(ramps[11]["whiteout"], 0.5, places=3)
        # A warm ramp converges to the plate's own hue at `endLocal`: the measured travel is
        # offset backwards onto the start of the window instead of stacked on the end state.
        self.assertAlmostEqual(ramps[0]["hueShift"], -40.0, places=3)
        self.assertAlmostEqual(ramps[2]["hueShift"], -40.0, places=3)
        self.assertAlmostEqual(ramps[11]["hueShift"], 0.0, places=3)
        self.assertAlmostEqual(ramps[11]["crimson"], 0.30, places=3)
        # The ramp is monotone and smooth: no single-frame jump larger than half the total.
        gains = [r["gain"] for r in ramps]
        self.assertEqual(gains, sorted(gains))
        self.assertLess(max(b - a for a, b in zip(gains, gains[1:])), 1.0)
        hues = [r["hueShift"] for r in ramps]
        self.assertLess(max(abs(b - a) for a, b in zip(hues, hues[1:])), 20.0)
        self.assertIsNone(bench._frame_ramps({"colorSpec": {}}, 12))

        dark = np.full((6, 6, 3), 30, dtype=np.uint8)
        self.assertIs(bench.apply_frame_ramp(dark, None), dark)
        brightened = bench.apply_frame_ramp(dark, ramps[11])
        self.assertGreater(float(brightened.astype(np.float32).mean()), 60.0)

    def test_frame_ramps_keeps_a_crimson_plate_red_instead_of_green(self):
        """Cold -> red ramp landing on a red plate: start offset only, 0 deg end state."""
        rng = np.random.default_rng(7)
        plate = np.zeros((12, 20, 3), dtype=np.uint8)
        plate[:, :, 2] = rng.integers(150, 230, size=(12, 20), dtype=np.uint8)  # BGR red star
        shot = {
            "colorRamp": {
                "startLocal": 4,
                "endLocal": 24,
                "hueShiftDeg": 145.93,
                "crimsonMixStart": 0.02,
                "crimsonMixEnd": 0.62,
                "crimsonMix": 0.60,
                "direction": "warmer",
            },
        }
        plate_info = [
            {"inFrame": 0, "outFrame": 26, "redPct": round(float(bench._color_signature(plate)["redPct"]), 2)},
            {"inFrame": 26, "outFrame": 44, "redPct": 41.0},
        ]
        self.assertGreater(plate_info[0]["redPct"], bench.RED_PLATE_PCT)
        ramps = bench._frame_ramps(shot, 44, plate_info)
        # The offset is pushed to the start of the window and relaxes onto the plate's own color.
        self.assertAlmostEqual(ramps[4]["hueShift"], -145.93, places=3)
        self.assertAlmostEqual(ramps[24]["hueShift"], 0.0, places=3)
        self.assertAlmostEqual(ramps[25]["hueShift"], 0.0, places=3)
        start = bench.apply_frame_ramp(plate, ramps[4])
        end = bench.apply_frame_ramp(plate, ramps[24])
        # Red travels toward blue at the window start...
        self.assertGreater(float(start[:, :, 0].mean()), float(start[:, :, 2].mean()))
        # ...and the settled frame keeps the red star red, never green/yellow.
        self.assertGreater(float(end[:, :, 2].mean()), float(end[:, :, 1].mean()) * 2.0)
        self.assertGreater(float(end[:, :, 2].mean()), float(end[:, :, 0].mean()) * 2.0)

        # The ramp must not keep tinting the sub-segment that cut to fresh plate material.
        identity = {"gain": 1.0, "whiteout": 0.0, "hueShift": 0.0, "crimson": 0.0}
        for f in range(26, 44):
            self.assertEqual(ramps[f], identity)

        # Control: a cold plate is still the ramp's start palette, so the forward rotation stays.
        forward = bench._frame_ramps(shot, 44, [{"inFrame": 0, "outFrame": 44, "redPct": 1.0}])
        self.assertAlmostEqual(forward[4]["hueShift"], 0.0, places=3)
        self.assertAlmostEqual(forward[24]["hueShift"], 145.93, places=2)

    def test_frame_ramps_measures_a_small_crimson_subject_without_background_dilution(self):
        """90% black around one small red star: the colored foreground is the crimson end state."""
        plate = np.zeros((60, 100, 3), dtype=np.uint8)
        plate[24:36, 44:56] = (0, 0, 220)  # BGR crimson star, ~2.4% of the frame
        signature = bench._color_signature(plate)
        # The whole-frame average is exactly the failure mode: a red star diluted into "cold".
        self.assertLess(signature["redPct"], bench.RED_PLATE_PCT)
        foreground = bench._foreground_red_share(plate)
        self.assertIsNotNone(foreground)
        self.assertGreaterEqual(foreground["redPct"], 90.0)

        shot = {
            "colorRamp": {
                "startLocal": 4,
                "endLocal": 24,
                "hueShiftDeg": 145.93,
                "crimsonMixStart": 0.02,
                "crimsonMixEnd": 0.62,
                "crimsonMix": 0.60,
                "direction": "warmer",
            },
        }
        plate_info = [
            {
                "inFrame": 0,
                "outFrame": 44,
                "redPct": signature["redPct"],
                "fgRedPct": foreground["redPct"],
                "fgCrimsonHuePct": foreground["crimsonHuePct"],
            }
        ]
        ramps = bench._frame_ramps(shot, 44, plate_info)
        # The travel belongs at the window start: cold first, back to the plate's own red at the end.
        self.assertAlmostEqual(ramps[4]["hueShift"], -145.93, places=3)
        self.assertAlmostEqual(ramps[24]["hueShift"], 0.0, places=3)
        self.assertAlmostEqual(ramps[25]["hueShift"], 0.0, places=3)
        # Never the forward path that turned red -> yellow -> green.
        self.assertTrue(all(ramps[f]["hueShift"] <= 1e-6 for f in range(4, 25)))

        # A neutral plate (no colored pixels of its own) carries no cold evidence either: the
        # crimson end state still comes from the ramp metadata.
        neutral = bench._frame_ramps(
            shot, 44, [{"inFrame": 0, "outFrame": 44, "redPct": 0.0, "fgRedPct": None}]
        )
        self.assertAlmostEqual(neutral[4]["hueShift"], -145.93, places=3)
        self.assertAlmostEqual(neutral[24]["hueShift"], 0.0, places=3)

        start = bench.apply_frame_ramp(plate, ramps[4])
        end = bench.apply_frame_ramp(plate, ramps[24])
        star = (slice(24, 36), slice(44, 56))
        start_star = start[star].astype(np.float32)
        end_star = end[star].astype(np.float32)
        # Start is cooled toward blue, the end stays crimson with no green contamination.
        self.assertGreater(float(start_star[:, :, 0].mean()), float(start_star[:, :, 2].mean()))
        self.assertGreater(float(end_star[:, :, 2].mean()), float(end_star[:, :, 1].mean()) * 2.0)
        self.assertGreater(float(end_star[:, :, 2].mean()), float(end_star[:, :, 0].mean()) * 2.0)
        for f in range(4, 25):
            frame = bench.apply_frame_ramp(plate, ramps[f])[star].astype(np.float32)
            # The star may pass through blue/magenta while it cools, never through yellow/green:
            # green is never the dominant channel on the whole window.
            self.assertLess(
                float(frame[:, :, 1].mean()),
                0.6 * max(float(frame[:, :, 0].mean()), float(frame[:, :, 2].mean())),
            )

    def test_resolve_motion_refreshes_shot_frame_ramps(self):
        """A re-solved shot must not keep the previous shot's cross-shot ramps."""
        with tempfile.TemporaryDirectory() as tmp:
            # `resolve_motion_for_shot` loads `motion_retarget.py` from the tool directory; a stub
            # keeps this a unit test of the ramp refresh instead of a real solver run.
            (Path(tmp) / "motion_retarget.py").write_text(
                "def solve_fg_bg_parametric(frames, fg_bbox=None, true_holds=None, "
                "anchor_local=0, sub_y=0):\n"
                "    return {'bgParametricMotion': None, 'fgParametricMotion': None, 'fgBbox': None}\n",
                encoding="utf-8",
            )
            shot = {
                "name": "S24",
                "colorRamp": {"startLocal": 0, "endLocal": 5, "hueShiftDeg": 40.0, "crimsonMix": 0.3},
                "exposureRamp": {
                    "startLocal": 0,
                    "endLocal": 5,
                    "brightnessGain": 0.483,
                    "direction": "down",
                },
            }
            frames = [np.full((14, 24, 3), 40, dtype=np.uint8) for _ in range(6)]
            with mock.patch.object(bench, "TOOL_DIR", Path(tmp)), mock.patch.object(
                bench, "detect_frame_ramps", return_value={}
            ):
                solved = bench.resolve_motion_for_shot(shot, frames, 11)
        # The detector found no ramp on these frames, so the stale cross-shot ramps are cleared
        # instead of grading this shot with the previous shot's transition.
        self.assertIsNone(solved["colorRamp"])
        self.assertIsNone(solved["exposureRamp"])
        self.assertIsNone(shot["colorRamp"])
        self.assertIsNone(shot["exposureRamp"])

        # A whole-shot `direction=down` ramp must not re-darken a plate already at its crimson end.
        down = {
            "exposureRamp": {
                "startLocal": 2,
                "endLocal": 10,
                "direction": "down",
                "brightnessGain": 0.483,
                "whiteoutOpacity": 0.0,
            }
        }
        settled = [{"inFrame": 0, "outFrame": 12, "redPct": 41.0}]
        self.assertTrue(bench._plate_crimson_end(settled, 11))
        ramps = bench._frame_ramps(down, 12, settled)
        # The plate already renders the ramp's dark-red end state: the 0.483x gain must not be
        # multiplied onto the composite a second time.
        self.assertAlmostEqual(ramps[9]["gain"], 1.0, places=6)
        self.assertAlmostEqual(ramps[11]["gain"], 1.0, places=6)
        # Control: a cold plate is still the ramp's start palette, so the down gain applies.
        cold = bench._frame_ramps(down, 12, [{"inFrame": 0, "outFrame": 12, "redPct": 1.0}])
        self.assertLess(cold[9]["gain"], 1.0)
        self.assertAlmostEqual(cold[11]["gain"], 0.483, places=6)

    def test_wipe_exit_skips_a_full_frame_flash_instead_of_floating_a_crop(self):
        width, height, frames = 200, 120, 8
        # The opening frame is one big bright face inside a black field: the reported box is not a
        # separable foreground block, so cutting it yields a floating rectangle with a cut line.
        ref = np.zeros((height, width, 3), dtype=np.uint8)
        ref[15:105, 25:175] = (235, 235, 235)
        wipe = {"revealedAnchorLocal": 5, "exitEndLocal": 4, "exitDx": -40.0, "exitDy": 0.0}
        self.assertIsNone(
            bench._wipe_exit_layer(
                {"wipeExit": {**wipe, "occluderBboxLocal": [25, 15, 175, 105]}},
                [ref],
                width,
                height,
                frames,
            )
        )
        # A box that covers the whole frame is the frame itself, not a layer to translate.
        self.assertIsNone(
            bench._wipe_exit_layer(
                {"wipeExit": {**wipe, "occluderBboxLocal": [0, 0, 200, 120]}},
                [ref],
                width,
                height,
                frames,
            )
        )
        # A reported large coverage vetoes even a border-attached box.
        self.assertIsNone(
            bench._wipe_exit_layer(
                {
                    "wipeExit": {
                        **wipe,
                        "occluderBboxLocal": [0, 15, 175, 105],
                        "occluderAreaFrac": 0.88,
                    }
                },
                [ref],
                width,
                height,
                frames,
            )
        )
        # Control: a thin block attached to the left border still replays the exit.
        thin = bench._wipe_exit_layer(
            {"wipeExit": {**wipe, "occluderBboxLocal": [0, 10, 70, 110]}},
            [ref],
            width,
            height,
            frames,
        )
        self.assertIsNotNone(thin)

    def test_frame_ramps_freezes_every_held_frame(self):
        shot = {
            "exposureRamp": {"startLocal": 2, "endLocal": 10, "brightnessGain": 3.0, "whiteoutOpacity": 0.4},
            "colorRamp": {"startLocal": 2, "endLocal": 10, "hueShiftDeg": 90.0, "crimsonMix": 0.4},
            "holdsLocal": [3, 7, 8],
        }
        ramps = bench._frame_ramps(shot, 12, [{"inFrame": 0, "outFrame": 12, "redPct": 4.0}])
        for hold in (3, 7, 8):
            self.assertEqual(ramps[hold], ramps[hold - 1])
            self.assertIsNot(ramps[hold], ramps[hold - 1])
        # A hold repeats the previous frame exactly, then the ramp resumes on the next frame.
        gains = [r["gain"] for r in ramps]
        self.assertLess(gains[3], gains[4])

    def test_compose_shot_applies_exposure_ramp_per_frame(self):
        width, height = 32, 18
        plate = np.full((height, width, 3), 20, dtype=np.uint8)
        bg_layers = [
            {
                "plate": plate,
                "rect": (0, 0, width, height),
                "traj": [{"offsetX": 0.0, "offsetY": 0.0, "scale": 1.0, "rot": 0.0}] * 6,
                "inFrame": 0,
                "outFrame": 6,
            }
        ]
        shot = {"exposureRamp": {"startLocal": 0, "endLocal": 5, "brightnessGain": 3.0, "whiteoutOpacity": 0.0}}
        ramps = bench._frame_ramps(shot, 6)
        frames = bench.compose_shot(6, width, height, width, height, bg_layers, [], set(), None, ramps)
        lumas = [float(frame.astype(np.float32).mean()) for frame in frames]
        self.assertLess(lumas[0], lumas[-1])
        self.assertEqual(lumas, sorted(lumas))
        self.assertGreater(lumas[-1], lumas[0] * 2.0)

    def test_wipe_exit_feathers_the_cut_apron_outside_the_occluder(self):
        width, height, frames = 200, 120, 8
        ref = np.full((height, width, 3), 60, dtype=np.uint8)
        ref[0:100, 0:160] = (210, 210, 210)
        wipe = {"revealedAnchorLocal": 5, "exitEndLocal": 4, "exitDx": -30.0, "exitDy": 0.0}
        # A separable occluder is cut by the canvas border, so the crop has an attachable edge and
        # only the interior sides need an apron.
        layer = bench._wipe_exit_layer(
            {"wipeExit": {**wipe, "occluderBboxLocal": [0, 20, 160, 100]}}, [ref], width, height, frames
        )
        self.assertIsNotNone(layer)
        self.assertEqual(layer["outFrame"], 5)
        self.assertAlmostEqual(layer["traj"][0]["offsetX"], 0.0, places=3)
        self.assertAlmostEqual(layer["traj"][-1]["offsetX"], -30.0, places=3)
        mask = layer["rgba"][:, :, 3]
        # The occluder itself stays fully solid: the apron is added outside the detected box, not
        # eroded out of the subject.
        self.assertEqual(int(mask[60, 100]), 255)
        self.assertEqual(int(mask[60, 40]), 255)
        self.assertEqual(int(mask[20, 100]), 255)
        # A side on the canvas border is the real object edge, so it stays fully opaque there.
        self.assertEqual(int(mask[60, 0]), 255)
        # The cut edges fade out instead of ending on a hard straight rectangle.
        self.assertLess(int(mask[60, 169]), 16)
        self.assertLess(int(mask[12, 100]), 16)
        self.assertLess(int(mask[12, 32]), 16)  # corners round off too
        self.assertGreater(int(mask[16, 100]), 0)
        self.assertLess(int(mask[16, 100]), 255)
        self.assertGreater(int(mask[60, 163]), 0)
        self.assertLess(int(mask[60, 163]), 255)

        # A side that lies on the canvas border is the real plate edge: never feathered there.
        edge = bench._wipe_exit_layer(
            {"wipeExit": {**wipe, "occluderBboxLocal": [0, 0, 160, 100]}}, [ref], width, height, frames
        )
        self.assertIsNotNone(edge)
        edge_mask = edge["rgba"][:, :, 3]
        self.assertEqual(int(edge_mask[50, 0]), 255)
        self.assertEqual(int(edge_mask[0, 80]), 255)
        self.assertLess(int(edge_mask[50, 169]), 16)

        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            w, h, frames = 200, 120, 14
            rng = np.random.default_rng(1234)
            bg = rng.integers(20, 60, size=(h, w, 3), dtype=np.uint8)
            part_a = np.zeros((24, 24, 4), dtype=np.uint8)
            part_a[:, :, :3] = (240, 240, 240)
            part_a[8:16, 10:14, :3] = (15, 15, 180)
            part_a[:, :, 3] = 255
            part_b = np.zeros((24, 24, 4), dtype=np.uint8)
            part_b[:, :, :3] = (30, 210, 60)
            part_b[4:20, 4:8, :3] = (200, 20, 20)
            part_b[4:20, 16:20, :3] = (20, 20, 200)
            part_b[:, :, 3] = 255
            path_a = root / "part_a.png"
            path_b = root / "part_b.png"
            bench.write_png(path_a, part_a)
            bench.write_png(path_b, part_b)

            frames_rgb = []
            for f in range(frames):
                frame = bg.copy()
                ax, ay = 20 + f * 3, 30
                bx, by = 100, 20 + f * 2
                frame[ay : ay + 24, ax : ax + 24] = part_a[:, :, :3]
                frame[by : by + 24, bx : bx + 24] = part_b[:, :, :3]
                frames_rgb.append(frame)

            shot = {
                "shotId": "S01",
                "startFrame": 0,
                "durationFrames": frames,
                "preparedAssets": {
                    "fgCutout": str(path_a),
                    "fgParts": [
                        {
                            "index": 0,
                            "kind": "spatial_component",
                            "file": str(path_a),
                            "tightBounds": {"x": 20, "y": 30, "width": 24, "height": 24},
                            "areaFraction": 0.5,
                        },
                        {
                            "index": 1,
                            "kind": "spatial_component",
                            "file": str(path_b),
                            "tightBounds": {"x": 100, "y": 20, "width": 24, "height": 24},
                            "areaFraction": 0.5,
                        },
                    ],
                },
            }
            static = [{"offsetX": 0.0, "offsetY": 0.0, "scale": 1.0, "rot": 0.0} for _ in range(frames)]
            specs = bench.resolve_fg_layers(
                shot, (root,), frames, None, static, set(), None, part_frames=frames_rgb
            )
            self.assertEqual(len(specs), 2)
            self.assertEqual([Path(s["path"]).name for s in specs], ["part_a.png", "part_b.png"])
            self.assertTrue(all(s.get("partTracked") for s in specs))
            first, second = specs[0]["traj"], specs[1]["traj"]
            self.assertGreater(first[-1]["offsetX"], 25.0)
            self.assertLess(abs(first[-1]["offsetY"]), 4.0)
            self.assertGreater(second[-1]["offsetY"], 15.0)
            self.assertLess(abs(second[-1]["offsetX"]), 4.0)
            # The two sub-parts must not be locked to one shared rigid offset.
            self.assertNotEqual(first[-1]["offsetX"], second[-1]["offsetX"])

    def test_write_dense_contact_sheet_tiles_labeled_pairs(self):
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            entries = []
            for idx in range(7):
                ref = np.full((36, 64, 3), (idx * 20) % 255, dtype=np.uint8)
                cand = np.full((36, 64, 3), (idx * 30) % 255, dtype=np.uint8)
                cv2.rectangle(ref, (4, 4), (20, 20), (250, 250, 250), -1)
                cv2.rectangle(cand, (4, 4), (20, 20), (10, 10, 10), -1)
                entries.append((f"S01 f{idx * 2}", ref, cand))
            out = root / "bench_dense_contact.png"
            info = bench.write_dense_contact(entries, out, cols=3, cell_w=160)
            self.assertIsNotNone(info)
            self.assertEqual(info["entries"], 7)
            self.assertTrue(out.is_file())
            sheet = bench.read_image(out, cv2.IMREAD_COLOR)
            self.assertIsNotNone(sheet)
            self.assertGreater(sheet.shape[1], 3 * 160)
            self.assertGreater(sheet.shape[0], 2 * 36)
            self.assertGreater(float(sheet.astype(np.float32).std()), 5.0)

    def test_render_clips_writes_dense_contact_sheet_next_to_clips(self):
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            w, h, frames = 96, 54, 12
            clip = root / "ref.mp4"
            writer = cv2.VideoWriter(str(clip), cv2.VideoWriter_fourcc(*"mp4v"), 12.0, (w, h))
            self.assertTrue(writer.isOpened())
            rng = np.random.default_rng(31)
            scene = rng.integers(40, 130, size=(h, w, 3), dtype=np.uint8)
            try:
                for _ in range(frames):
                    writer.write(scene)
            finally:
                writer.release()
            plate = root / "plate.png"
            bench.write_png(plate, scene)
            shot = {
                "shotId": "S01",
                "startFrame": 0,
                "durationFrames": frames,
                "holdsLocal": [],
                "preparedAssets": {"bgClean": str(plate), "sourcePlate": str(plate)},
                "bgParametricMotion": None,
            }
            decon = {"sourceVideo": str(clip), "width": w, "height": h, "fps": 12.0, "subY": 50}
            out_dir = root / "bench"
            out_dir.mkdir()
            render = bench.render_clips(
                decon, root / "deconstruction.json", [shot], out_dir, w, h, 12.0, []
            )
            sheet = out_dir / "bench_dense_contact.png"
            self.assertTrue(sheet.is_file())
            self.assertEqual(Path(render["clips"]["denseContact"]), sheet)
            self.assertTrue((out_dir / "Compare_Bench.mp4").is_file())
            image = bench.read_image(sheet, cv2.IMREAD_COLOR)
            self.assertIsNotNone(image)
            self.assertGreater(float(image.astype(np.float32).std()), 3.0)
            self.assertEqual(render["denseContact"]["entries"], len(range(0, frames, 2)))


    def test_wipe_box_is_separable_rejects_an_occluder_that_never_leaves(self):
        # Border-attached with a plausible opening area, but it still covers a third of the frame
        # at the reveal: a resident doorway/window, not a foreground block sliding out.
        self.assertFalse(bench._wipe_box_is_separable(0, 20, 160, 100, 200, 120, 0.30, 0.35))
        # The same box that actually clears is still accepted.
        self.assertTrue(bench._wipe_box_is_separable(0, 20, 160, 100, 200, 120, 0.30, 0.02))

        ref = np.full((120, 200, 3), 60, dtype=np.uint8)
        ref[0:100, 0:160] = (215, 215, 215)
        wipe = {
            "revealedAnchorLocal": 5,
            "exitEndLocal": 4,
            "exitDx": -30.0,
            "exitDy": 0.0,
            "occluderBboxLocal": [0, 20, 160, 100],
        }
        self.assertIsNone(
            bench._wipe_exit_layer(
                {"wipeExit": {**wipe, "occluderAreaFrac": 0.30, "occluderAreaEndFrac": 0.35}},
                [ref],
                200,
                120,
                8,
            )
        )
        self.assertIsNotNone(
            bench._wipe_exit_layer(
                {"wipeExit": {**wipe, "occluderAreaFrac": 0.30, "occluderAreaEndFrac": 0.02}},
                [ref],
                200,
                120,
                8,
            )
        )

    def test_fg_parts_keep_a_compact_two_fragment_subject_as_one_layer(self):
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            w, h, frames = 96, 54, 12
            cutout = root / "S08_fg_cutout.png"
            body = root / "S08_part_body.png"
            wing = root / "S08_part_wingtip.png"
            for path in (cutout, body, wing):
                bench.write_png(path, np.zeros((6, 6, 4), dtype=np.uint8))
            # Body + wingtip of one small flyer: two substantial but adjacent boxes. The area gate
            # passes, so only the compactness/separation gate keeps them from splitting.
            shot = {
                "shotId": "S08",
                "startFrame": 200,
                "durationFrames": frames,
                "preparedAssets": {
                    "fgCutout": str(cutout),
                    "fgParts": [
                        {
                            "index": 0,
                            "kind": "spatial_component",
                            "file": str(body),
                            "tightBounds": {"x": 40, "y": 20, "width": 14, "height": 16},
                            "areaFraction": 0.55,
                        },
                        {
                            "index": 1,
                            "kind": "spatial_component",
                            "file": str(wing),
                            "tightBounds": {"x": 54, "y": 22, "width": 10, "height": 12},
                            "areaFraction": 0.45,
                        },
                    ],
                },
            }
            static = [{"offsetX": 0.0, "offsetY": 0.0, "scale": 1.0, "rot": 0.0} for _ in range(frames)]
            specs = bench.resolve_fg_layers(
                shot, (root,), frames, None, static, set(), None, width=w, height=h
            )
            self.assertEqual(len(specs), 1)
            self.assertEqual(Path(specs[0]["path"]).name, "S08_fg_cutout.png")
            self.assertNotIn("partIndex", specs[0])

    def test_fg_parts_expand_three_dispersed_components_and_freeze_holds(self):
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            w, h, frames = 96, 54, 14
            cutout = root / "S01_fg_cutout.png"
            bench.write_png(cutout, np.zeros((6, 6, 4), dtype=np.uint8))
            parts = []
            boxes = ((6, 6), (72, 6), (36, 34))
            paths = []
            for index, (x, y) in enumerate(boxes):
                path = root / f"S01_part_{index}.png"
                bench.write_png(path, np.zeros((6, 6, 4), dtype=np.uint8))
                paths.append(path)
                parts.append(
                    {
                        "index": index,
                        "kind": "spatial_component",
                        "file": str(path),
                        "tightBounds": {"x": x, "y": y, "width": 12, "height": 12},
                        "areaFraction": 0.33,
                    }
                )
            shot = {
                "shotId": "S01",
                "startFrame": 0,
                "durationFrames": frames,
                "preparedAssets": {"fgCutout": str(cutout), "fgParts": parts},
            }
            fg_traj = [
                {"offsetX": t * 3.0, "offsetY": t * 0.5, "scale": 1.0 + 0.01 * t, "rot": 0.0}
                for t in range(frames)
            ]
            specs = bench.resolve_fg_layers(
                shot, (root,), frames, None, fg_traj, {4}, None, width=w, height=h
            )
            self.assertEqual(len(specs), 3)
            self.assertEqual([Path(s["path"]).name for s in specs], [p.name for p in paths])
            for spec in specs:
                self.assertEqual(spec["partIndex"], specs.index(spec))
                # `holdsLocal` still lands exactly on the previous pose after the radial fan-out.
                self.assertEqual(spec["traj"][4], spec["traj"][3])
                self.assertNotEqual(spec["traj"][4], spec["traj"][5])

    def test_emit_seedream_supplement_manifest_pairs_only_low_match_beats(self):
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            w, h = 96, 54
            anchor_good = root / "S08_a00_f12.png"
            anchor_low = root / "S08_a01_f22.png"
            plate = root / "S08_bg_clean.png"
            rng = np.random.default_rng(11)
            matching = rng.integers(30, 90, size=(h, w, 3), dtype=np.uint8)
            mismatched = np.zeros((h, w, 3), dtype=np.uint8)
            mismatched[:, :, 2] = 210
            bench.write_png(anchor_good, matching)
            bench.write_png(plate, matching)
            bench.write_png(anchor_low, mismatched)
            shot = {
                "shotId": "S08",
                "startFrame": 10,
                "durationFrames": 20,
                "preparedAssets": {"bgClean": str(plate), "sourcePlate": str(plate)},
                "poseAnchors": [
                    {"index": 0, "localFrame": 2, "globalFrame": 12, "role": "primary", "cleanPath": str(anchor_good)},
                    {"index": 1, "localFrame": 12, "globalFrame": 22, "role": "pose_change", "cleanPath": str(anchor_low)},
                ],
                "subSegments": [
                    {
                        "index": 0,
                        "startLocal": 0,
                        "endLocalExclusive": 10,
                        "anchorLocal": 2,
                        "midAnchorPath": str(anchor_good),
                    },
                    {
                        "index": 1,
                        "startLocal": 10,
                        "endLocalExclusive": 20,
                        "anchorLocal": 12,
                        "midAnchorPath": str(anchor_low),
                    },
                ],
            }
            decon = {"width": w, "height": h, "shots": [shot]}
            decon_path = root / "deconstruction.json"
            bench.write_json(decon_path, decon)
            manifest_path = root / "manifests" / "seedream_manifest.json"
            manifest = bench.emit_seedream_supplement_manifest(
                [shot], decon, decon_path, manifest_path
            )
            # Beat 0's plate matches its own anchor; only beat 1 is exported, as a Wave 1 + Wave 2 pair.
            self.assertTrue(manifest_path.is_file())
            self.assertEqual(len(manifest["items"]), 2)
            wave1, wave2 = manifest["items"]
            self.assertEqual(wave1["shotId"], "S08")
            self.assertEqual(wave1["segment"], 1)
            self.assertEqual(wave1["model"], "seedream/5-5-image-to-image")
            self.assertEqual(wave1["refs"], [str(anchor_low)])
            self.assertIs(wave1["clean_ui"], True)
            self.assertEqual(wave1["shotTag"], 8)
            self.assertIn("seedream_s08_seg01_f22", wave1["stem"])
            self.assertEqual(wave2["model"], "seedream/5-5-layer-decomposition")
            self.assertEqual(wave2["image"], f"{wave1['stem']}.png")
            self.assertEqual(wave2["max_images"], 3)
            self.assertEqual(wave2["stem"], f"{wave1['stem']}_decomp")
            self.assertEqual(manifest["targetSize"], [w, h])
            self.assertEqual(
                Path(manifest["outDir"]), (manifest_path.parent / "seedream_supplements").resolve()
            )

    def test_load_supplement_assets_reads_layers_json_and_feeds_layer_selection(self):
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            w, h = 96, 54
            grey = np.full((h, w, 3), (32, 32, 32), dtype=np.uint8)
            crimson = np.full((h, w, 3), (30, 20, 190), dtype=np.uint8)
            source = root / "S08_bg_clean.png"
            anchor_grey = root / "S08_a00_f12.png"
            anchor_crimson = root / "S08_a01_f22.png"
            for path, image in ((source, grey), (anchor_grey, grey), (anchor_crimson, crimson)):
                bench.write_png(path, image)

            supplement_dir = root / "supp"
            stem = "seedream_s08_seg01_f22_decomp"
            layers_dir = supplement_dir / f"{stem}_layers"
            layers_dir.mkdir(parents=True)
            bg_canvas = layers_dir / f"{stem}_L00_canvas.png"
            fg_canvas = layers_dir / f"{stem}_L01_canvas.png"
            bench.write_png(bg_canvas, crimson)
            fg = np.zeros((h, w, 4), dtype=np.uint8)
            cv2.circle(fg, (48, 27), 10, (30, 20, 190, 255), -1)
            bench.write_png(fg_canvas, fg)
            bench.write_json(
                layers_dir / f"{stem}_layers.json",
                {
                    "stem": stem,
                    "canvasWidth": w,
                    "canvasHeight": h,
                    "layers": [
                        {
                            "zIndex": 0,
                            "name": "background",
                            "canvasFile": str(bg_canvas),
                            "tightBounds": {"x": 0, "y": 0, "width": w, "height": h},
                        },
                        {
                            "zIndex": 1,
                            "name": "foreground",
                            "canvasFile": str(fg_canvas),
                            "tightBounds": {"x": 38, "y": 17, "width": 20, "height": 20},
                        },
                    ],
                },
            )
            shot = {
                "shotId": "S08",
                "startFrame": 10,
                "durationFrames": 20,
                "preparedAssets": {"bgClean": str(source), "sourcePlate": str(source)},
                "poseAnchors": [
                    {"index": 0, "localFrame": 2, "globalFrame": 12, "role": "primary", "cleanPath": str(anchor_grey)},
                    {"index": 1, "localFrame": 12, "globalFrame": 22, "role": "pose_change", "cleanPath": str(anchor_crimson)},
                ],
                "subSegments": [
                    {
                        "index": 0,
                        "startLocal": 0,
                        "endLocalExclusive": 10,
                        "anchorLocal": 2,
                        "colorSpec": {"p50": 32.0, "redPct": 0.0, "satMean": 0.0},
                        "midAnchorPath": str(anchor_grey),
                    },
                    {
                        "index": 1,
                        "startLocal": 10,
                        "endLocalExclusive": 20,
                        "anchorLocal": 12,
                        "colorSpec": {"p50": 20.0, "redPct": 100.0, "satMean": 0.9},
                        "midAnchorPath": str(anchor_crimson),
                    },
                ],
            }
            decon = {"width": w, "height": h, "shots": [shot]}
            loaded = bench.load_supplement_assets(supplement_dir, decon, [shot])
            bg_records = loaded["S08"]["bg"]
            fg_records = loaded["S08"]["fg"]
            self.assertEqual([Path(r["path"]).name for r in bg_records], [bg_canvas.name])
            self.assertEqual([Path(r["path"]).name for r in fg_records], [fg_canvas.name])
            self.assertEqual(bg_records[0]["segment"], 1)
            self.assertEqual(bg_records[0]["anchorLocal"], 12)

            static = [{"offsetX": 0.0, "offsetY": 0.0, "scale": 1.0, "rot": 0.0} for _ in range(20)]
            specs = bench.resolve_bg_layers(
                shot, (root,), 20, static, set(), w, h, supplement=loaded["S08"]
            )
            self.assertEqual(len(specs), 2)
            self.assertEqual(Path(specs[1]["path"]), bg_canvas)
            self.assertEqual(specs[1]["origin"], "supplement_bg")
            self.assertEqual(specs[1]["segments"], [1])
            fg_candidates = bench._fg_asset_candidates(shot, (root,), loaded["S08"])
            self.assertIn(str(fg_canvas), [c["path"] for c in fg_candidates])

    def test_load_supplement_assets_accepts_extra_alpha_layers_without_direct_token_filter(self):
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            w, h = 96, 54
            extra_dir = root / "extra"
            extra_dir.mkdir()
            star_path = extra_dir / "gpt_s04_blue_star_rgba.png"
            fragment_path = extra_dir / "gpt_s04_fragment_rgba.png"
            star = np.zeros((h, w, 4), dtype=np.uint8)
            cv2.circle(star, (48, 27), 10, (190, 60, 30, 255), -1)
            bench.write_png(star_path, star)
            fragment = np.zeros((h, w, 4), dtype=np.uint8)
            fragment[0:2, 0:2] = (190, 60, 30, 255)
            bench.write_png(fragment_path, fragment)

            shot = {"shotId": "S04", "startFrame": 0, "durationFrames": 20}
            decon = {"width": w, "height": h, "shots": [shot]}
            loaded = bench.load_supplement_assets(None, decon, [shot], [extra_dir])
            fg_records = loaded["S04"]["fg"]
            # `gpt_s04_blue_star_rgba.png` contains no supplement/direct token, and the tiny
            # fragment is below the extra-alpha coverage floor.
            self.assertEqual([Path(r["path"]).name for r in fg_records], [star_path.name])
            self.assertEqual(fg_records[0]["origin"], "extra_asset")
            candidates = bench._fg_asset_candidates(shot, (root,), loaded["S04"])
            self.assertEqual(
                [c["origin"] for c in candidates if Path(c["path"]).name == star_path.name],
                ["extra_asset"],
            )


if __name__ == "__main__":
    unittest.main()
