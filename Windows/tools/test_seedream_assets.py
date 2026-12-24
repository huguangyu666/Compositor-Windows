import importlib.util
import json
import os
import sys
import tempfile
import unittest
from pathlib import Path
from unittest import mock

import cv2
import numpy as np


def _load(name: str):
    spec = importlib.util.spec_from_file_location(name, Path(__file__).with_name(f"{name}.py"))
    mod = importlib.util.module_from_spec(spec)
    sys.modules[spec.name] = mod
    spec.loader.exec_module(mod)
    return mod


sa = _load("seedream_assets")
sc = _load("seedream_client")


class SeedreamAssetsTests(unittest.TestCase):
    def test_align_decomposed_layers_places_bounding_box_with_low_mae(self):
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            # Construct a 1280x720 synthetic reference frame with black bg and bright red foreground card at [200,100..600,400]
            ref = np.zeros((720, 1280, 3), dtype=np.uint8)
            ref[:] = [18, 22, 30]
            cv2.rectangle(ref, (200, 100), (600, 400), (220, 30, 40), -1)
            ref_path = root / "ref.png"
            cv2.imencode(".png", cv2.cvtColor(ref, cv2.COLOR_RGB2BGR))[1].tofile(str(ref_path))

            bg = np.zeros((720, 1280, 4), dtype=np.uint8)
            bg[:, :, :3] = [18, 22, 30]
            bg[:, :, 3] = 255
            f0 = root / "raw_00.png"
            sa.cf.write_rgba(f0, bg)

            # Layer 1 returned with padded size (500x400) corresponding to bbox [400,200..1200,800] in 2560x1440 space
            fg = np.zeros((400, 500, 4), dtype=np.uint8)
            fg[:, :] = [220, 30, 40, 255]
            f1 = root / "raw_01.png"
            sa.cf.write_rgba(f1, fg)

            layers_data = [
                {"z_index": 0, "size": "2560x1440", "name": "bg"},
                {"z_index": 1, "size": "500x400", "name": "card", "bounding_box": {"absolute": [400, 200, 1200, 800]}},
            ]
            summary = sa.align_decomposed_layers(
                layers_data=layers_data,
                layer_files=[f0, f1],
                out_dir=root / "aligned",
                stem="s01",
                target_size=(1280, 720),
                ref_path=ref_path,
            )
            self.assertEqual(len(summary["layers"]), 2)
            self.assertIsNotNone(summary["compositeMae"])
            self.assertLess(summary["compositeMae"], 1.0)
            self.assertEqual(summary["layers"][1]["placement"]["x"], 200.0)
            self.assertEqual(summary["layers"][1]["placement"]["y"], 100.0)
            self.assertEqual(summary["layers"][1]["placement"]["width"], 400.0)
            self.assertEqual(summary["layers"][1]["placement"]["height"], 300.0)
            self.assertTrue(Path(summary["layers"][1]["trimFile"]).is_file())
            self.assertEqual(summary["layers"][1]["tightBounds"]["cx"], 400.0)
            self.assertEqual(summary["layers"][1]["tightBounds"]["cy"], 250.0)

    def test_align_decomposed_layers_inpaints_bg_holes_and_extracts_spot_cutout(self):
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            bg = np.full((180, 320, 4), [20, 40, 80, 255], dtype=np.uint8)
            bg[60:100, 120:160, 3] = 0  # Hole left behind when fg is removed
            fg = np.zeros((40, 40, 4), dtype=np.uint8)
            fg[:, :] = [230, 20, 25, 255]
            f0, f1 = root / "b.png", root / "f.png"
            sa.cf.write_rgba(f0, bg)
            sa.cf.write_rgba(f1, fg)
            summary = sa.align_decomposed_layers(
                layers_data=[
                    {"z_index": 0, "size": "320x180", "name": "sky"},
                    {"z_index": 1, "size": "40x40", "name": "star", "bounding_box": {"absolute": [120, 60, 160, 100]}},
                ],
                layer_files=[f0, f1],
                out_dir=root / "aligned",
                stem="test",
                target_size=(320, 180),
            )
            bg_repaired = sa.cf.read_rgba(Path(summary["layers"][0]["canvasFile"]))
            self.assertEqual(int(bg_repaired[:, :, 3].min()), 255)
            self.assertGreater(summary["layers"][0].get("bgInpaintedPixels", 0), 0)

            res = sa.extract_spot_color_cutout(
                Path(summary["compositeFile"]),
                root / "red_cut.png",
                color_kind="red",
                bg_out_path=root / "bg_clean.png",
            )
            self.assertGreaterEqual(res["bounds"]["width"], 40)
            self.assertLessEqual(res["bounds"]["width"], 44)
            self.assertGreaterEqual(res["bounds"]["height"], 40)
            self.assertLessEqual(res["bounds"]["height"], 44)
            self.assertTrue((root / "bg_clean.png").is_file())

            import subprocess
            cli_fg = root / "cli_cut.png"
            proc = subprocess.run(
                [sys.executable, str(Path(__file__).with_name("seedream_assets.py")), "spot-cutout", "--src", str(Path(summary["compositeFile"])), "--fg-out", str(cli_fg), "--color", "red", "--feather", "1"],
                capture_output=True, text=True, check=True,
            )
            cli_res = json.loads(proc.stdout)
            self.assertEqual(cli_res["bounds"]["width"], 40)
            self.assertTrue(cli_fg.is_file())

    def test_normalize_generated_plate_downscales_and_keeps_raw_backup(self):
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            hi = np.full((1152, 2048, 4), [240, 240, 240, 255], dtype=np.uint8)
            p = root / "plate.png"
            sa.cf.write_rgba(p, hi)
            sa.normalize_generated_plate(p, target_size=(1280, 720), finish="cel-noir")
            out = sa.cf.read_rgba(p)
            self.assertEqual(out.shape[:2], (720, 1280))
            self.assertTrue((root / "plate_raw.png").is_file())

    def test_run_batch_runs_two_waves_and_builds_preview(self):
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            manifest = {
                "outDir": "out",
                "targetSize": [640, 360],
                "items": [
                    {
                        "stem": "shot1",
                        "model": "seedream/5-5-text-to-image",
                        "prompt": "comic panel",
                        "size": "1.5K",
                    },
                    {
                        "stem": "shot1_split",
                        "model": "seedream/5-5-layer-decomposition",
                        "image": "out/shot1.png",
                        "max_images": 2,
                    },
                ],
            }
            mpath = root / "manifest.json"
            mpath.write_text(json.dumps(manifest), encoding="utf-8")

            calls: list[str] = []

            def fake_run_seedream(*, key, model, input_payload, out_dir, stem, **kwargs):
                calls.append(model)
                out_dir.mkdir(parents=True, exist_ok=True)
                if model == "seedream/5-5-layer-decomposition":
                    f0 = out_dir / f"{stem}_00.png"
                    f1 = out_dir / f"{stem}_01.png"
                    sa.cf.write_rgba(f0, np.full((360, 640, 4), [10, 10, 10, 255], dtype=np.uint8))
                    sa.cf.write_rgba(f1, np.full((180, 320, 4), [220, 20, 20, 255], dtype=np.uint8))
                    return {
                        "taskId": "t2",
                        "model": model,
                        "files": [str(f0), str(f1)],
                        "result": {
                            "resultObject": {
                                "layers_data": [
                                    {"z_index": 0, "size": "640x360"},
                                    {"z_index": 1, "size": "320x180", "bounding_box": {"absolute": [100, 50, 420, 230]}},
                                ]
                            }
                        },
                    }
                f_out = out_dir / f"{stem}.png"
                sa.cf.write_rgba(f_out, np.full((720, 1280, 4), [200, 200, 200, 255], dtype=np.uint8))
                return {"taskId": "t1", "model": model, "files": [str(f_out)], "result": {}}

            with mock.patch.object(sc, "upload_local_file", return_value="https://example.invalid/ref.png"):
                with mock.patch.object(sc, "run_seedream", side_effect=fake_run_seedream):
                    res = sc.run_batch("dummy-key", mpath, max_workers=2)

            self.assertEqual(calls, ["seedream/5-5-text-to-image", "seedream/5-5-layer-decomposition"])
            self.assertTrue((root / "out" / "shot1.png").is_file())
            self.assertTrue((root / "out" / "shot1_split_layers" / "shot1_split_layers.json").is_file())
            self.assertTrue((root / "out" / "batch_preview.jpg").is_file())
            self.assertEqual(len(res), 2)

    def test_levels_gamma_matches_compositor_invert_exponent_and_tone_audit(self):
        # Compositor Levels applies pow(x, 1 / gamma): darkening 128 -> 24 requires gamma < 1.0
        g_dark = sa.compute_levels_gamma(24.0, 128.0)
        self.assertLess(g_dark, 1.0)
        settings = sa.levels_adjustment_settings(g_dark)
        ranges = settings["levels"]["ranges"]
        self.assertEqual(len(ranges), 4)
        self.assertAlmostEqual(ranges[0]["gamma"], g_dark, places=4)
        self.assertEqual([r["gamma"] for r in ranges[1:]], [1.0, 1.0, 1.0])

        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            # Dark reference (top black sky, red rim strip below)
            ref = np.full((180, 320, 3), 10, dtype=np.uint8)
            cv2.rectangle(ref, (40, 100), (280, 130), (200, 20, 30), -1)
            ref_path = root / "ref.png"
            sa.cf.write_rgba(ref_path, np.dstack([ref, np.full((180, 320), 255, dtype=np.uint8)]))

            # Over-bright red/white plate with painted bright top half
            plate = np.full((180, 320, 4), [140, 140, 150, 255], dtype=np.uint8)
            cv2.rectangle(plate, (40, 100), (280, 130), (235, 30, 40, 255), -1)
            plate_path = root / "plate.png"
            sa.cf.write_rgba(plate_path, plate)

            guard = sa.measure_tone_profile(ref)
            audit = sa.compare_plate_tone(plate_path, guard, ref_path=ref_path)
            self.assertIn("dark_scene_overlit", audit["flags"])
            self.assertIn("top_sky_hallucination", audit["flags"])

            toned_path = root / "plate_toned.png"
            matched = sa.match_plate_tone(plate_path, toned_path, guard)
            self.assertLess(matched["afterP50"], matched["beforeP50"])
            # Peak crimson highlight stays substantially brighter than the darkened midtones
            out_rgb = sa.cf.read_rgba(toned_path)[:, :, :3]
            self.assertGreater(float(out_rgb[115, 160, 0]), float(out_rgb[30, 30, 0]) * 3.0)

            # High-contrast B&W comic guardrail flags washed-out mid-grey plate as muddy_grey_comic
            comic_guard = {"lum_p10": 5.0, "lum_p50": 80.0, "lum_p90": 235.0, "black_under_35_pct": 42.0, "white_over_215_pct": 30.0}
            muddy_plate = np.full((120, 160, 4), [128, 128, 128, 255], dtype=np.uint8)
            muddy_path = root / "muddy.png"
            sa.cf.write_rgba(muddy_path, muddy_plate)
            muddy_audit = sa.compare_plate_tone(muddy_path, comic_guard)
            self.assertIn("muddy_grey_comic", muddy_audit["flags"])

    def test_run_batch_wave_flag_gates_wave1_before_wave2(self):
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            manifest = {
                "outDir": "out",
                "targetSize": [640, 360],
                "items": [
                    {"stem": "s1", "model": "seedream/5-5-text-to-image", "prompt": "panel", "size": "1.5K"},
                    {"stem": "s1_split", "model": "seedream/5-5-layer-decomposition", "image": "out/s1.png", "max_images": 2},
                ],
            }
            mpath = root / "manifest.json"
            mpath.write_text(json.dumps(manifest), encoding="utf-8")
            calls: list[str] = []

            def fake_run_seedream(*, key, model, input_payload, out_dir, stem, **kwargs):
                calls.append(model)
                out_dir.mkdir(parents=True, exist_ok=True)
                if model == "seedream/5-5-layer-decomposition":
                    f0 = out_dir / f"{stem}_00.png"
                    sa.cf.write_rgba(f0, np.full((360, 640, 4), [20, 20, 20, 255], dtype=np.uint8))
                    return {"taskId": "t2", "model": model, "files": [str(f0)], "result": {"resultObject": {"layers_data": [{"z_index": 0, "size": "640x360"}]}}}
                fp = out_dir / f"{stem}.png"
                sa.cf.write_rgba(fp, np.full((360, 640, 4), [220, 220, 220, 255], dtype=np.uint8))
                return {"taskId": "t1", "model": model, "files": [str(fp)], "result": {}}

            with mock.patch.object(sc, "upload_local_file", return_value="https://example.invalid/r.png"):
                with mock.patch.object(sc, "run_seedream", side_effect=fake_run_seedream):
                    res_w1 = sc.run_batch("dummy-key", mpath, max_workers=2, wave="1")
                    self.assertEqual(calls, ["seedream/5-5-text-to-image"])
                    self.assertEqual(len(res_w1), 1)
                    calls.clear()
                    res_w2 = sc.run_batch("dummy-key", mpath, max_workers=2, wave="2")
                    self.assertEqual(calls, ["seedream/5-5-layer-decomposition"])
                    self.assertEqual(len(res_w2), 1)

    def test_extract_bg_from_fg_pair_and_split_cutout_components(self):
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            # 320x180 sky-blue background with a bright yellow square subject in the center
            plate = np.full((180, 320, 4), [60, 120, 210, 255], dtype=np.uint8)
            cv2.rectangle(plate, (110, 50), (190, 130), (240, 230, 30, 255), -1)
            plate_p = root / "scene_plate.png"
            sa.cf.write_rgba(plate_p, plate)

            fg = np.zeros((180, 320, 4), dtype=np.uint8)
            cv2.rectangle(fg, (110, 50), (190, 130), (240, 230, 30, 255), -1)
            fg_p = root / "scene_fg.png"
            sa.cf.write_rgba(fg_p, fg)

            bg_out = root / "scene_bg_clean.png"
            fg_trim = root / "scene_fg_trim.png"
            res = sa.extract_bg_from_fg_pair(plate_p, fg_p, bg_out, fg_out_path=fg_trim, dilate_px=10)
            self.assertTrue(bg_out.is_file())
            self.assertTrue(fg_trim.is_file())
            self.assertEqual(res["tightBounds"]["width"], 81)
            clean_rgba = sa.cf.read_rgba(bg_out)
            # Inpainted center matches surrounding sky color rather than yellow subject
            center_px = clean_rgba[90, 150, :3].astype(np.int16)
            self.assertLess(float(np.abs(center_px - np.array([60, 120, 210])).max()), 20.0)

            # Spatial component split on a multi-part RGBA cutout (left star + right box)
            multi = np.zeros((180, 320, 4), dtype=np.uint8)
            cv2.rectangle(multi, (20, 30), (80, 110), (220, 30, 40, 255), -1)
            cv2.rectangle(multi, (180, 40), (280, 140), (25, 45, 225, 255), -1)
            multi_p = root / "multi.png"
            sa.cf.write_rgba(multi_p, multi)
            sp = sa.split_cutout_components(multi_p, root / "splits", min_area_frac=0.05)
            self.assertEqual(sp["mode"], "spatial")
            self.assertEqual(sp["partCount"], 2)
            self.assertTrue(Path(sp["parts"][0]["file"]).is_file())
            self.assertLess(sp["parts"][0]["tightBounds"]["cx"], sp["parts"][1]["tightBounds"]["cx"])

            # Tonal foreground split (dark foreground boot/silhouette over bright chromatic graphic)
            tonal = np.zeros((180, 240, 4), dtype=np.uint8)
            cv2.rectangle(tonal, (60, 15), (210, 120), (220, 215, 210, 255), -1)
            cv2.rectangle(tonal, (40, 85), (105, 165), (12, 12, 14, 255), -1)
            tonal_p = root / "tonal.png"
            sa.cf.write_rgba(tonal_p, tonal)
            sp_tonal = sa.split_cutout_components(tonal_p, root / "splits_tonal", split_tonal=True)
            self.assertEqual(sp_tonal["mode"], "tonal")
            self.assertEqual(sp_tonal["partCount"], 2)

    def test_prepare_asset_pack_blocks_cross_shot_pollution_and_pad_plate_avoids_mirror(self):
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            inp = root / "input"
            out_dir = root / "decon"
            inp.mkdir()

            # Asymmetrical portrait anchor/plate for S09 (bright left block, dark right block)
            anc = np.zeros((180, 320, 4), dtype=np.uint8)
            anc[:, :100] = [230, 230, 230, 255]
            anc[:, 100:] = [25, 25, 30, 255]
            anc_p = root / "anc_s09.png"
            sa.cf.write_rgba(anc_p, anc)

            plate_s09 = inp / "gpt_s09_eyes_plate.png"
            sa.cf.write_rgba(plate_s09, anc)

            # Unrelated bright sprite tagged s13 + untagged clashing yellow box
            bad_s13 = np.zeros((180, 320, 4), dtype=np.uint8)
            cv2.circle(bad_s13, (160, 90), 40, (20, 220, 240, 255), -1)
            bad_s13_p = inp / "gpt_s13_wrong_fg_rgba.png"
            sa.cf.write_rgba(bad_s13_p, bad_s13)

            bad_untagged = np.zeros((120, 120, 4), dtype=np.uint8)
            bad_untagged[20:100, 20:100] = [245, 220, 10, 255]
            bad_untagged_p = inp / "cape_unrelated.png"
            sa.cf.write_rgba(bad_untagged_p, bad_untagged)

            inventory = [
                {"file": plate_s09.name, "path": str(plate_s09), "width": 320, "height": 180, "hasAlpha": False, "ext": ".png"},
                {"file": bad_s13_p.name, "path": str(bad_s13_p), "width": 320, "height": 180, "hasAlpha": True, "ext": ".png"},
                {"file": bad_untagged_p.name, "path": str(bad_untagged_p), "width": 120, "height": 120, "hasAlpha": True, "ext": ".png"},
            ]
            shots = [
                {
                    "shotId": "S09",
                    "needsLayerDecomp": True,
                    "hasIndependentFgMotion": True,
                    "poseAnchors": [{"cleanPath": str(anc_p)}],
                    "matchedAssets": [
                        {"asset": bad_s13_p.name, "path": str(bad_s13_p), "inliers": 20},
                        {"asset": bad_untagged_p.name, "path": str(bad_untagged_p), "inliers": 18},
                        {"asset": plate_s09.name, "path": str(plate_s09), "inliers": 12, "visualRgbCorr": 0.9},
                    ],
                }
            ]
            res = sa.prepare_asset_pack_elements(inventory, shots, out_dir, canvas_size=(320, 180))
            s9 = res["perShot"]["S09"]
            self.assertTrue(any("gpt_s13_wrong_fg_rgba.png" in r for r in s9.get("rejectedFg", [])))
            self.assertTrue(any("cape_unrelated.png" in r for r in s9.get("rejectedFg", [])))
            self.assertEqual(s9["sameShotAssets"], ["gpt_s09_eyes_plate.png"])

            # Mixed-resolution plate (160x90) vs anchor (320x180) must never raise broadcast errors
            small_plate = root / "input" / "gpt_s09_small_plate.png"
            sa.cf.write_rgba(small_plate, cv2.resize(anc, (160, 90), interpolation=cv2.INTER_AREA))
            small_fg = root / "input" / "gpt_s09_overlay_rgba.png"
            ov = np.zeros((180, 320, 4), dtype=np.uint8)
            cv2.rectangle(ov, (20, 20), (90, 150), (220, 30, 30, 255), -1)
            sa.cf.write_rgba(small_fg, ov)
            inv2 = [
                {"file": small_plate.name, "path": str(small_plate), "width": 160, "height": 90, "hasAlpha": False, "ext": ".png"},
                {"file": small_fg.name, "path": str(small_fg), "width": 320, "height": 180, "hasAlpha": True, "ext": ".png"},
            ]
            shots2 = [{"shotId": "S09", "needsLayerDecomp": True, "hasIndependentFgMotion": True, "poseAnchors": [{"cleanPath": str(anc_p)}], "matchedAssets": []}]
            res2 = sa.prepare_asset_pack_elements(inv2, shots2, root / "decon_mixed", canvas_size=(320, 180))
            self.assertIn("S09", res2["perShot"])

            # pad_plate_edges default 'edge' extends border colors without mirroring left block to right side
            padded_p = root / "padded.png"
            pad_res = sa.pad_plate_edges(plate_s09, padded_p, pad_x=40, pad_y=20, canvas_size=(320, 180), mode="edge")
            self.assertEqual((pad_res["width"], pad_res["height"]), (400, 220))
            pad_img = sa.cf.read_rgba(padded_p)
            self.assertGreater(int(pad_img[110, 10, 0]), 200)
            self.assertLess(int(pad_img[110, 390, 0]), 50)

    def test_extract_shot_tags_multi_shot_matching(self):
        self.assertEqual(sa.extract_shot_tags("gpt_s07_s11_back_striped.png"), {7, 11})
        self.assertEqual(sa.extract_shot_tags("gpt_s04_plate.png"), {4})
        self.assertEqual(sa.extract_shot_tags("untagged_prop.png"), set())
        self.assertEqual(sa.extract_shot_tag("gpt_s07_s11_back_striped.png"), 7)

        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            inp = root / "input"
            inp.mkdir()
            plate = np.full((180, 320, 4), [30, 50, 90, 255], dtype=np.uint8)
            cv2.rectangle(plate, (0, 120), (320, 180), (210, 40, 40, 255), -1)
            shared_p = inp / "gpt_s07_s11_back_striped.png"
            sa.cf.write_rgba(shared_p, plate)
            anc_p = root / "anc.png"
            sa.cf.write_rgba(anc_p, plate)
            inv = [{"file": shared_p.name, "path": str(shared_p), "width": 320, "height": 180, "hasAlpha": False, "ext": ".png"}]
            shots = [
                {"shotId": "S07", "needsLayerDecomp": False, "poseAnchors": [{"cleanPath": str(anc_p)}], "matchedAssets": []},
                {"shotId": "S11", "needsLayerDecomp": False, "poseAnchors": [{"cleanPath": str(anc_p)}], "matchedAssets": []},
            ]
            res = sa.prepare_asset_pack_elements(inv, shots, root / "decon", canvas_size=(320, 180))
            self.assertEqual(res["perShot"]["S07"]["sameShotAssets"], ["gpt_s07_s11_back_striped.png"])
            self.assertEqual(res["perShot"]["S11"]["sameShotAssets"], ["gpt_s07_s11_back_striped.png"])

    def test_measure_hard_border_cut_and_bg_residual_diagnostics(self):
        # Rectangularly chopped overlay sprite vs clean soft circular sprite
        chopped = np.zeros((180, 320, 4), dtype=np.uint8)
        chopped[30:130, 60:220] = [200, 180, 160, 255]
        chop_diag = sa._measure_hard_border_cut(chopped)
        self.assertTrue(chop_diag["hardBorderCut"])
        self.assertGreater(chop_diag["hardBorderCutRatio"], 0.8)

        soft = np.zeros((180, 320, 4), dtype=np.uint8)
        cv2.circle(soft, (160, 90), 48, (200, 180, 160, 255), -1)
        soft[:, :, 3] = cv2.GaussianBlur(soft[:, :, 3], (5, 5), 0)
        soft_diag = sa._measure_hard_border_cut(soft)
        self.assertFalse(soft_diag["hardBorderCut"])
        self.assertLess(soft_diag["hardBorderCutRatio"], 0.2)

        # S08 regression: corner cloud overlay whose opaque alpha meets the frame top (y=0) and
        # right (x=W-1) is framed by the canvas, not a rectangular crop chop. Prepared cutouts are
        # trimmed, so the absolute placement comes from tightBounds.
        corner = np.zeros((180, 320, 4), dtype=np.uint8)
        yy, xx = np.mgrid[0:180, 0:320]
        cloud = ((xx - 300.0) / 90.0) ** 2 + ((yy - 6.0) / 96.0) ** 2 <= 1.0
        corner[cloud] = [235, 235, 238, 255]
        corner_bounds = {"x": 210, "y": 0, "width": 110, "height": 102, "canvasWidth": 320, "canvasHeight": 180}
        edge_diag = sa._measure_hard_border_cut(corner[0:102, 210:320], corner_bounds)
        self.assertFalse(edge_diag["hardBorderCut"])
        self.assertLess(edge_diag["hardBorderCutRatio"], 0.32)

        # The same interior rectangle chop still flags once its tightBounds offset is supplied.
        interior_bounds = {"x": 60, "y": 30, "width": 160, "height": 100, "canvasWidth": 320, "canvasHeight": 180}
        self.assertTrue(sa._measure_hard_border_cut(chopped[30:130, 60:220], interior_bounds)["hardBorderCut"])

        # Residual detector flags uncleaned bgClean vs clean inpainted bgClean
        rng = np.random.default_rng(42)
        plate = np.full((180, 320, 3), [55, 110, 195], dtype=np.uint8)
        tex = rng.integers(20, 240, size=(80, 80, 3), dtype=np.uint8)
        plate[50:130, 110:190] = tex
        fg_alpha = np.zeros((180, 320), dtype=np.uint8)
        fg_alpha[50:130, 110:190] = 255

        dirty_diag = sa._measure_bg_residual(plate, plate.copy(), fg_alpha)
        self.assertTrue(dirty_diag["bgResidualDetected"])
        self.assertGreater(dirty_diag["bgResidualCorr"], 0.9)

        clean_bg, _ = sa._inpaint_subject_clean_bg(plate, fg_alpha, dilate_px=12)
        clean_diag = sa._measure_bg_residual(plate, clean_bg, fg_alpha)
        self.assertFalse(clean_diag["bgResidualDetected"])
        self.assertLess(clean_diag["bgResidualCorr"], 0.35)

        # Confidence downgrade in prepare_asset_pack_elements when hardBorderCut fires
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            inp = root / "inp"
            inp.mkdir()
            plate_rgba = np.full((180, 320, 4), [55, 110, 195, 255], dtype=np.uint8)
            plate_rgba[50:130, 110:190, :3] = tex
            plate_p = inp / "gpt_s21_plate.png"
            sa.cf.write_rgba(plate_p, plate_rgba)
            fg_rgba = np.zeros((180, 320, 4), dtype=np.uint8)
            fg_rgba[50:130, 110:190, :3] = tex
            fg_rgba[50:130, 110:190, 3] = 255
            fg_p = inp / "gpt_s21_box_fg.png"
            sa.cf.write_rgba(fg_p, fg_rgba)
            anc_p = root / "anc_s21.png"
            sa.cf.write_rgba(anc_p, plate_rgba)
            inv = [
                {"file": plate_p.name, "path": str(plate_p), "width": 320, "height": 180, "hasAlpha": False, "ext": ".png"},
                {"file": fg_p.name, "path": str(fg_p), "width": 320, "height": 180, "hasAlpha": True, "ext": ".png"},
            ]
            shots = [{"shotId": "S21", "needsLayerDecomp": True, "hasIndependentFgMotion": True, "poseAnchors": [{"cleanPath": str(anc_p)}], "matchedAssets": []}]
            res = sa.prepare_asset_pack_elements(inv, shots, root / "decon", canvas_size=(320, 180))
            qual = res["perShot"]["S21"]["quality"]
            self.assertTrue(qual["hardBorderCut"])
            self.assertFalse(qual["bgResidualDetected"])
            self.assertNotEqual(qual["confidence"], "high")

    def test_pad_plate_edges_eliminates_barcode_streaks_on_textured_borders(self):
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            img = np.full((120, 240, 4), [40, 80, 130, 255], dtype=np.uint8)
            # High-variance barcode strip along top & bottom 2px borders
            stripe = np.array(([240, 240, 240, 255], [15, 15, 20, 255]) * 60, dtype=np.uint8)
            img[:4, 60:180] = stripe
            img[-4:, 60:180] = stripe
            src_p = root / "textured.png"
            out_p = root / "padded.png"
            sa.cf.write_rgba(src_p, img)

            res = sa.pad_plate_edges(src_p, out_p, pad_x=40, pad_y=60, canvas_size=(240, 120), mode="edge")
            self.assertEqual((res["width"], res["height"]), (320, 240))
            out = sa.cf.read_rgba(out_p)
            # Outer padded strip beyond 16px should have drastically lower variance than raw 1px barcode
            raw_strip_std = float(img[:2, 60:180, 0].astype(np.float32).std())
            outer_pad_std = float(out[:10, 100:220, 0].astype(np.float32).std())
            self.assertGreater(raw_strip_std, 80.0)
            self.assertLess(outer_pad_std, 12.0)
            # Inner image must stay pixel-exact
            self.assertTrue(np.array_equal(out[60:180, 40:280, :3], img[:, :, :3]))

    def test_separate_plate_border_touching_subject_and_vitmatte_refinement(self):
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            # Sky backdrop with textured character touching both bottom and top borders (no horizontal slicing!)
            plate = np.full((180, 320, 4), [160, 195, 230, 255], dtype=np.uint8)
            # Top hair/hat touching y=0 and torso extending down to y=179
            rng = np.random.default_rng(7)
            char_body = np.zeros((180, 320), dtype=bool)
            cv2.circle(char_body.view(np.uint8), (160, 52), 54, 1, -1)  # touches top edge y=0
            cv2.rectangle(char_body.view(np.uint8), (112, 85), (208, 180), 1, -1)  # touches bottom edge y=179
            tex = rng.integers(25, 95, size=(180, 320, 3), dtype=np.uint8)
            tex[:, :, 0] += 40
            plate[:, :, :3] = np.where(char_body[:, :, None], tex, plate[:, :, :3])
            plate_p = root / "half_body.png"
            sa.cf.write_rgba(plate_p, plate)

            bg_out = root / "bg_clean.png"
            fg_out = root / "fg_cut.png"
            res = sa.separate_plate_by_mask_or_saliency(plate_p, bg_out, fg_out, dilate_px=10)
            self.assertTrue(bg_out.is_file())
            self.assertTrue(fg_out.is_file())
            bounds = res["tightBounds"]
            # Subject must span from top near y=0 down to bottom edge y=180 without horizontal clipping
            self.assertLessEqual(bounds["y"], 10)
            self.assertGreaterEqual(bounds["y"] + bounds["height"], 172)

            fg_rgba = sa.cf.read_rgba(fg_out)
            self.assertGreater(int(fg_rgba[min(fg_rgba.shape[0] - 2, 165), fg_rgba.shape[1] // 2, 3]), 200)
            self.assertGreater(int(fg_rgba[min(fg_rgba.shape[0] - 2, 12), fg_rgba.shape[1] // 2, 3]), 200)

            # Verify ViTMatte trimap builder and processor/model integration path cleanly
            rough = (char_body.astype(np.uint8)) * 255
            trimap = sa._build_vitmatte_trimap(rough)
            self.assertEqual(set(np.unique(trimap).tolist()), {0, 128, 255})

            import torch

            class _FakeProc:
                def __call__(self, images, trimaps, return_tensors="pt"):
                    h, w = images.shape[:2]
                    return {"pixel_values": torch.zeros((1, 4, ((h + 31) // 32) * 32, ((w + 31) // 32) * 32))}

            class _FakeModel:
                def __call__(self, pixel_values):
                    b, _, ph, pw = pixel_values.shape
                    return type("Out", (), {"alphas": torch.full((b, 1, ph, pw), 0.6)})()

            with mock.patch.object(sa, "_get_vitmatte_pipeline", return_value=(_FakeProc(), _FakeModel(), "cpu")):
                refined = sa._refine_alpha_with_vitmatte(plate[:, :, :3], rough)
                self.assertEqual(refined.shape, (180, 320))
                self.assertEqual(int(refined[trimap == 0].max()), 0)
                self.assertEqual(int(refined[trimap == 255].min()), 255)
                band_vals = refined[trimap == 128]
                self.assertTrue(np.all((band_vals >= 145) & (band_vals <= 160)))

    def test_local_vitmatte_discovery_prefers_studio_weights_and_caches(self):
        with tempfile.TemporaryDirectory() as td:
            models = Path(td) / "models"
            local = models / "vitmatte-small"
            local.mkdir(parents=True)
            (local / "model.safetensors").write_bytes(b"stub")
            calls = []

            class _FakeModel:
                def to(self, device):
                    calls.append(("to", device))
                    return self

                def eval(self):
                    calls.append(("eval",))
                    return self

            def fake_load(source, local_files_only):
                calls.append((str(source), bool(local_files_only)))
                if str(source) != str(local):
                    raise FileNotFoundError("no HuggingFace cache")
                return object(), _FakeModel()

            with mock.patch.dict(os.environ, {sa.ML_ENV_VAR: "1"}), \
                 mock.patch.object(sa, "STUDIO_MODELS_DIR", models), \
                 mock.patch.object(sa, "ML_ENABLED", True), \
                 mock.patch.object(sa, "_load_vitmatte", side_effect=fake_load), \
                 mock.patch.object(sa, "_torch_device", return_value="cpu"):
                sa._reset_ml_caches()
                _, model, device = sa._get_vitmatte_pipeline()
                self.assertIsNotNone(model)
                self.assertEqual(device, "cpu")
                self.assertEqual(calls[0], (str(local), True))
                load_calls = [c for c in calls if len(c) == 2 and isinstance(c[1], bool)]
                self.assertEqual(len(load_calls), 1)

                # Second call is served from the per-process cache (no cold reload).
                sa._get_vitmatte_pipeline()
                load_calls = [c for c in calls if len(c) == 2 and isinstance(c[1], bool)]
                self.assertEqual(len(load_calls), 1)

                # Missing local weights fall through to the HuggingFace cache id.
                (local / "model.safetensors").unlink()
                sa._reset_ml_caches()
                _, model_hf, _ = sa._get_vitmatte_pipeline()
                self.assertIsNone(model_hf)
                hf_calls = [c for c in calls if len(c) == 2 and c[0] == "hustvl/vitmatte-small-composition-1k"]
                self.assertEqual(len(hf_calls), 1)
                self.assertIsNotNone(sa._VITMATTE_CACHE["error"])

            with mock.patch.dict(os.environ, {sa.ML_ENV_VAR: "0"}):
                sa._reset_ml_caches()
                _, disabled_model, _ = sa._get_vitmatte_pipeline()
                self.assertIsNone(disabled_model)
                self.assertEqual(sa._VITMATTE_CACHE["error"], "ml_disabled")
            sa._reset_ml_caches()

    def test_vitmatte_weights_stay_host_resident_on_cuda_machine(self):
        with tempfile.TemporaryDirectory() as td:
            models = Path(td) / "models"
            local = models / "vitmatte-small"
            local.mkdir(parents=True)
            (local / "model.safetensors").write_bytes(b"stub")
            moves = []

            class _FakeModel:
                def to(self, device):
                    moves.append(str(device))
                    return self

                def eval(self):
                    return self

            with mock.patch.dict(os.environ, {sa.ML_ENV_VAR: "1"}), \
                 mock.patch.object(sa, "STUDIO_MODELS_DIR", models), \
                 mock.patch.object(sa, "ML_ENABLED", True), \
                 mock.patch.object(sa, "_load_vitmatte", return_value=(object(), _FakeModel())), \
                 mock.patch.object(sa, "_torch_device", return_value="cuda"):
                sa._reset_ml_caches()
                _, model, device = sa._get_vitmatte_pipeline()
            self.assertIsNotNone(model)
            # Cold-loaded onto the host, never straight onto the 8 GB card.
            self.assertEqual(device, "cpu")
            self.assertEqual(moves, ["cpu"])
            sa._reset_ml_caches()

    def test_birefnet_load_disables_meta_device_and_keeps_host_weights(self):
        import torch

        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            loads = []
            moves = []

            class _FakeBirefnet:
                def eval(self):
                    return self

                def to(self, device):
                    moves.append(str(device))
                    return self

                def parameters(self):
                    return iter([torch.zeros(1, dtype=torch.float32)])

            def fake_from_pretrained(source, **kwargs):
                loads.append({"source": str(source), **kwargs})
                return _FakeBirefnet()

            fake_transformers = mock.MagicMock()
            fake_transformers.AutoModelForImageSegmentation.from_pretrained = fake_from_pretrained

            with mock.patch.dict(os.environ, {sa.ML_ENV_VAR: "1"}), \
                 mock.patch.object(sa, "ML_ENABLED", True), \
                 mock.patch.object(sa, "_birefnet_local_dir", return_value=root), \
                 mock.patch.object(sa, "_verify_birefnet_code"), \
                 mock.patch.object(sa, "_torch_device", return_value="cuda"), \
                 mock.patch.dict(sys.modules, {"transformers": fake_transformers}):
                sa._reset_ml_caches()
                model = sa._get_birefnet_model()
                self.assertIs(sa._get_birefnet_model(), model)
                slot = sa._cache_slot("birefnet")

            self.assertEqual(len(loads), 1)
            # The meta-device path (`torch.storage.__getitem__`) is what crashed natively.
            self.assertIs(loads[0]["low_cpu_mem_usage"], False)
            self.assertNotIn("torch_dtype", loads[0])
            self.assertEqual(loads[0]["dtype"], torch.float16)
            self.assertTrue(loads[0]["trust_remote_code"])
            self.assertTrue(loads[0]["local_files_only"])
            # No CUDA transfer at load time; the model waits on the host.
            self.assertEqual(moves, ["cpu"])
            self.assertEqual(slot["device"], "cpu")
            sa._reset_ml_caches()

    def test_birefnet_load_retries_legacy_signatures(self):
        import torch

        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            attempts = []

            class _FakeBirefnet:
                def eval(self):
                    return self

                def to(self, device):
                    return self

                def parameters(self):
                    return iter([torch.zeros(1, dtype=torch.float32)])

            def legacy_loader(source, **kwargs):
                attempts.append(dict(kwargs))
                if "low_cpu_mem_usage" in kwargs or "dtype" in kwargs:
                    raise TypeError("from_pretrained() got an unexpected keyword argument")
                return _FakeBirefnet()

            fake_transformers = mock.MagicMock()
            fake_transformers.AutoModelForImageSegmentation.from_pretrained = legacy_loader

            with mock.patch.dict(os.environ, {sa.ML_ENV_VAR: "1"}), \
                 mock.patch.object(sa, "ML_ENABLED", True), \
                 mock.patch.object(sa, "_birefnet_local_dir", return_value=root), \
                 mock.patch.object(sa, "_verify_birefnet_code"), \
                 mock.patch.object(sa, "_torch_device", return_value="cpu"), \
                 mock.patch.dict(sys.modules, {"transformers": fake_transformers}):
                sa._reset_ml_caches()
                model = sa._get_birefnet_model()

            self.assertIsNotNone(model)
            self.assertGreaterEqual(len(attempts), 2)
            self.assertIn("low_cpu_mem_usage", attempts[0])
            self.assertNotIn("low_cpu_mem_usage", attempts[-1])
            self.assertNotIn("dtype", attempts[-1])
            self.assertEqual(attempts[-1]["torch_dtype"], torch.float32)
            sa._reset_ml_caches()

    def test_heavy_model_residency_parks_on_cpu_between_inferences(self):
        with tempfile.TemporaryDirectory() as td:
            weights = Path(td) / "big-lama.pt"
            weights.write_bytes(b"stub")
            moves = []

            class _FakeLama:
                def eval(self):
                    return self

                def to(self, device):
                    moves.append(str(device))
                    return self

            with mock.patch.dict(os.environ, {sa.ML_ENV_VAR: "1"}), \
                 mock.patch.object(sa, "ML_ENABLED", True), \
                 mock.patch.object(sa, "_lama_local_path", return_value=weights), \
                 mock.patch.object(sa, "_load_torch_script_model", return_value=_FakeLama()):
                sa._reset_ml_caches()
                sa._get_lama_model()
                self.assertEqual(moves, ["cpu"])
                self.assertEqual(sa._cache_slot("lama")["device"], "cpu")

                # Simulate the net holding the card, then hand it back.
                sa._cache_slot("lama")["device"] = "cuda"
                self.assertTrue(sa._park_model("lama"))
                self.assertEqual(moves[-1], "cpu")
                self.assertEqual(sa._cache_slot("lama")["device"], "cpu")

                # Test doubles without `.to` must never break residency management.
                with sa._model_on_device("lama", "cpu", model=object()) as (_, device):
                    self.assertEqual(device, "cpu")
            sa._reset_ml_caches()

    def test_lama_binary_stream_load_and_multiple_of_8_padding(self):
        import torch

        with tempfile.TemporaryDirectory() as td:
            weights = Path(td) / "big-lama.pt"
            weights.write_bytes(b"not-a-real-script")
            seen = {}

            class _FakeScript:
                def eval(self):
                    return self

            def fake_jit_load(stream, map_location=None):
                seen["stream"] = stream
                seen["map"] = map_location
                return _FakeScript()

            with mock.patch.object(torch.jit, "load", side_effect=fake_jit_load):
                sa._load_torch_script_model(weights, "cpu")
            # PyTorch must receive an open Python stream, never a Unicode path string.
            self.assertTrue(hasattr(seen["stream"], "read"))
            self.assertFalse(isinstance(seen["stream"], (str, Path)))
            self.assertEqual(seen["map"], "cpu")

            class _FakeLama:
                def __call__(self, image, mask):
                    seen["image_shape"] = tuple(image.shape)
                    seen["mask_shape"] = tuple(mask.shape)
                    return image

            with mock.patch.dict(os.environ, {sa.ML_ENV_VAR: "1"}), \
                 mock.patch.object(sa, "STUDIO_MODELS_DIR", Path(td)), \
                 mock.patch.object(sa, "ML_ENABLED", True), \
                 mock.patch.object(sa, "_torch_device", return_value="cpu"), \
                 mock.patch.object(sa, "_load_torch_script_model", return_value=_FakeLama()):
                sa._reset_ml_caches()
                out = sa._lama_inpaint(
                    np.full((37, 53, 3), 128, dtype=np.uint8),
                    np.zeros((37, 53), dtype=np.uint8),
                )
            self.assertEqual(out.shape, (37, 53, 3))
            self.assertEqual(seen["image_shape"], (1, 3, 40, 56))
            self.assertEqual(seen["mask_shape"], (1, 1, 40, 56))

    def test_ml_failure_gracefully_falls_back_to_cv_and_reports_backend(self):
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            plate = np.full((180, 320, 4), [60, 120, 210, 255], dtype=np.uint8)
            cv2.rectangle(plate, (110, 50), (190, 130), (240, 230, 30, 255), -1)
            plate_p = root / "plate.png"
            sa.cf.write_rgba(plate_p, plate)

            with mock.patch.dict(os.environ, {sa.ML_ENV_VAR: "1"}), \
                 mock.patch.object(sa, "ML_ENABLED", True), \
                 mock.patch.object(sa, "_ml_size_ok", return_value=True), \
                 mock.patch.object(sa, "_birefnet_local_dir", return_value=root), \
                 mock.patch.object(sa, "_birefnet_probability", side_effect=RuntimeError("CUDA out of memory")), \
                 mock.patch.object(sa, "_get_vitmatte_pipeline", return_value=(None, None, "cpu")), \
                 mock.patch.object(sa, "_lama_local_path", return_value=None):
                sa._reset_ml_caches()
                res = sa.separate_plate_by_mask_or_saliency(
                    plate_p, root / "bg_clean.png", root / "fg_cut.png", dilate_px=10
                )

            self.assertTrue((root / "bg_clean.png").is_file())
            self.assertTrue((root / "fg_cut.png").is_file())
            self.assertEqual(res["mlBackend"], "cv_fallback")
            self.assertEqual(res["bgBackend"], "cv_fallback")
            self.assertIn("CUDA out of memory", sa._ml_status()["birefnet"]["error"] or "")

    def test_inpaint_reports_lama_backend_and_split_keeps_public_contract(self):
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            plate = np.full((180, 320, 3), [30, 60, 90], dtype=np.uint8)
            mask = np.zeros((180, 320), dtype=np.uint8)
            mask[60:120, 120:200] = 255
            with mock.patch.dict(os.environ, {sa.ML_ENV_VAR: "1"}), \
                 mock.patch.object(sa, "ML_ENABLED", True), \
                 mock.patch.object(sa, "_ml_size_ok", return_value=True), \
                 mock.patch.object(sa, "_lama_inpaint", return_value=np.full_like(plate, 200)):
                out, hole_px, backend = sa._inpaint_subject_clean_bg(
                    plate, mask, dilate_px=8, return_backend=True
                )
            self.assertGreater(hole_px, 0)
            self.assertEqual(backend, "lama")
            self.assertGreater(int(out[90, 160, 0]), 150)

            three = np.zeros((180, 320, 4), dtype=np.uint8)
            cv2.rectangle(three, (10, 30), (60, 120), (220, 30, 40, 255), -1)
            cv2.rectangle(three, (120, 30), (170, 120), (30, 220, 40, 255), -1)
            cv2.rectangle(three, (240, 30), (300, 120), (30, 40, 220, 255), -1)
            three_p = root / "three.png"
            sa.cf.write_rgba(three_p, three)
            res3 = sa.split_cutout_components(three_p, root / "split3", min_area_frac=0.05, use_sam=False)
            self.assertEqual(res3["mode"], "spatial")
            self.assertEqual(res3["partCount"], 3)
            self.assertEqual([part["index"] for part in res3["parts"]], [0, 1, 2])
            self.assertEqual({part["kind"] for part in res3["parts"]}, {"spatial_component"})
            self.assertTrue(all(Path(part["file"]).is_file() for part in res3["parts"]))

    def test_sam_instances_split_a_single_connected_blob(self):
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            blob = np.zeros((320, 320, 4), dtype=np.uint8)
            cv2.rectangle(blob, (60, 60), (260, 260), (200, 40, 40, 255), -1)
            blob_p = root / "blob.png"
            sa.cf.write_rgba(blob_p, blob)

            left = np.zeros((320, 320), dtype=bool)
            left[60:260, 60:160] = True
            right = np.zeros((320, 320), dtype=bool)
            right[60:260, 160:260] = True

            with mock.patch.dict(os.environ, {sa.ML_ENV_VAR: "1"}), \
                 mock.patch.object(sa, "ML_ENABLED", True), \
                 mock.patch.object(sa, "_ml_size_ok", return_value=True), \
                 mock.patch.object(sa, "_sam_local_path", return_value=root / "sam2.1_t.pt"), \
                 mock.patch.object(sa, "_sam_auto_masks", return_value=[left, right]):
                sa._reset_ml_caches()
                res = sa.split_cutout_components(blob_p, root / "split_sam", min_area_frac=0.05)

            self.assertEqual(res["mode"], "sam_instances")
            self.assertEqual(res["partCount"], 2)
            self.assertEqual({part["kind"] for part in res["parts"]}, {"sam_instance"})
            self.assertTrue(all(Path(part["file"]).is_file() for part in res["parts"]))

    def test_probability_trimap_marks_soft_edges(self):
        rough = np.zeros((64, 64), dtype=np.uint8)
        rough[16:48, 16:48] = 255
        prob = np.zeros((64, 64), dtype=np.float32)
        prob[16:48, 16:48] = 0.5
        prob[20:44, 20:44] = 1.0
        trimap = sa._build_probability_trimap(prob, rough)
        self.assertEqual(set(np.unique(trimap).tolist()), {0, 128, 255})
        self.assertEqual(int(trimap[0, 0]), 0)
        self.assertEqual(int(trimap[32, 32]), 255)
        self.assertEqual(int(trimap[18, 18]), 128)

    def test_prepare_asset_pack_reports_ml_status_and_backend(self):
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            inp = root / "input"
            inp.mkdir()
            plate = np.full((180, 320, 4), [55, 110, 195, 255], dtype=np.uint8)
            cv2.rectangle(plate, (120, 50), (200, 130), (230, 200, 30, 255), -1)
            plate_p = inp / "gpt_s03_plate.png"
            sa.cf.write_rgba(plate_p, plate)
            inv = [{"file": plate_p.name, "path": str(plate_p), "width": 320, "height": 180, "hasAlpha": False, "ext": ".png"}]
            shots = [{"shotId": "S03", "needsLayerDecomp": True, "matchedAssets": []}]

            with mock.patch.dict(os.environ, {sa.ML_ENV_VAR: "0"}):
                res = sa.prepare_asset_pack_elements(inv, shots, root / "decon", canvas_size=(320, 180))

            self.assertIn("mlStatus", res)
            self.assertFalse(res["mlStatus"]["enabled"])
            self.assertEqual(res["perShot"]["S03"]["mlBackend"], "cv_fallback")

    def test_align_fg_onto_plate_preserves_aspect_and_rejects_low_fit(self):
        # Tall narrow structured sprite aligned onto wide 16:9 plate without aspect distortion
        plate = np.full((180, 320, 3), 25, dtype=np.uint8)
        rng = np.random.default_rng(99)
        patch = np.zeros((120, 60, 3), dtype=np.uint8)
        patch[:, :] = [60, 110, 180]
        cv2.circle(patch, (30, 30), 18, (235, 200, 90), -1)
        cv2.rectangle(patch, (14, 58), (46, 110), (210, 50, 70), -1)
        patch = cv2.GaussianBlur(patch, (5, 5), 1.5)
        placed_h, placed_w = 88, 44
        small_patch = cv2.resize(patch, (placed_w, placed_h), interpolation=cv2.INTER_AREA)
        plate[30 : 30 + placed_h, 190 : 190 + placed_w] = small_patch

        fg = np.zeros((120, 60, 4), dtype=np.uint8)
        fg[:, :, :3] = patch
        fg[:, :, 3] = 255
        aligned, _, score = sa._align_fg_onto_plate_scored(plate, fg)
        self.assertGreater(score, 0.85)
        _, b = sa._trim_rgba_and_bounds(aligned, alpha_thresh=20)
        self.assertAlmostEqual(b["width"] / max(1.0, float(b["height"])), 0.5, delta=0.06)

        # Low plate_ncc (< 0.38) must be rejected from paired_alpha_inpaint
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            p_path = root / "p.png"
            f_path = root / "f.png"
            sa.cf.write_rgba(p_path, np.dstack([plate, np.full((180, 320), 255, dtype=np.uint8)]))
            bad_fg = np.zeros((120, 60, 4), dtype=np.uint8)
            bad_fg[:, :, :3] = rng.integers(0, 255, size=(120, 60, 3), dtype=np.uint8)
            bad_fg[:, :, 3] = 255
            sa.cf.write_rgba(f_path, bad_fg)
            fit = sa._evaluate_fg_fit(f_path, plate, anchor_rgb=None, same_shot_tag=True)
            self.assertFalse(fit["ok"])

    def test_run_seedream_reuses_task_json_without_creating_again(self):
        with tempfile.TemporaryDirectory() as td:
            out_dir = Path(td)
            (out_dir / "shot1.task.json").write_text(
                json.dumps({"taskId": "task-abc", "model": "seedream/5-5-text-to-image", "stem": "shot1"}),
                encoding="utf-8",
            )
            calls: list[tuple[str, str]] = []

            def fake_http_json(method, url, key, payload=None, timeout=60):
                calls.append((method, url))
                if "createTask" in url:
                    raise AssertionError("createTask must not be called when .task.json holds a taskId")
                return {"code": 200, "data": {"state": "success", "resultJson": json.dumps({"resultUrls": []}), "costTime": 4}}

            with mock.patch.object(sc, "http_json", side_effect=fake_http_json), \
                 mock.patch.object(sc, "download_result") as download:
                res = sc.run_seedream(
                    key="k", model="seedream/5-5-text-to-image", input_payload={"prompt": "panel"},
                    out_dir=out_dir, stem="shot1",
                )

            self.assertEqual(res["taskId"], "task-abc")
            self.assertFalse(any("createTask" in url for _, url in calls))
            download.assert_not_called()
            record = json.loads((out_dir / "shot1.task.json").read_text(encoding="utf-8"))
            self.assertEqual(record["taskId"], "task-abc")
            self.assertEqual(record["state"], "success")

            # force=True is the only way to spend on a fresh createTask.
            forced: list[str] = []

            def fake_http_json_force(method, url, key, payload=None, timeout=60):
                if "createTask" in url:
                    forced.append("createTask")
                    return {"code": 200, "data": {"taskId": "task-new"}}
                return {"code": 200, "data": {"state": "success", "resultJson": "{}"}}

            with mock.patch.object(sc, "http_json", side_effect=fake_http_json_force):
                res_forced = sc.run_seedream(
                    key="k", model="seedream/5-5-text-to-image", input_payload={"prompt": "panel"},
                    out_dir=out_dir, stem="shot1", force=True,
                )
            self.assertEqual(forced, ["createTask"])
            self.assertEqual(res_forced["taskId"], "task-new")
            self.assertEqual(json.loads((out_dir / "shot1.task.json").read_text(encoding="utf-8"))["taskId"], "task-new")

    def test_http_json_retries_transient_ssl_error_then_succeeds(self):
        import ssl

        attempts: list[int] = []
        sleeps: list[float] = []

        class _Resp:
            def __enter__(self):
                return self

            def __exit__(self, *exc_info):
                return False

            def read(self):
                return b'{"code": 200, "data": 42}'

        def fake_urlopen(req, timeout=None):
            attempts.append(len(attempts) + 1)
            if len(attempts) < 3:
                raise ssl.SSLError("SSL handshake timed out")
            return _Resp()

        with mock.patch.object(sc.urllib.request, "urlopen", side_effect=fake_urlopen), \
             mock.patch.object(sc.time, "sleep", side_effect=sleeps.append):
            res = sc.http_json("GET", "https://example.invalid/recordInfo", "k")

        self.assertEqual(res, {"code": 200, "data": 42})
        self.assertEqual(len(attempts), 3)
        self.assertEqual(sleeps, [1.0, 2.0])

    def test_visual_metrics_keeps_red_stable_across_hue_wrap(self):
        # Red straddles OpenCV's hue wheel seam (H=0 vs H=179); the red channel swap here is a
        # 2/255 edit that an HSV histogram scores near zero.
        def block(color):
            img = np.zeros((64, 64, 3), dtype=np.uint8)
            img[8:56, 8:56] = color
            return img

        red_a = block((255, 0, 2))
        red_b = block((255, 2, 0))
        m_red = sa.visual_metrics(red_a, red_b)
        self.assertGreaterEqual(m_red["histCorr"], 0.90)

        # Palette separation must survive the continuous-space histogram.
        red_bg = np.full((64, 64, 3), (255, 0, 2), dtype=np.uint8)
        blue_bg = np.full((64, 64, 3), (0, 2, 255), dtype=np.uint8)
        m_rb = sa.visual_metrics(red_bg, blue_bg)
        self.assertLess(m_rb["histCorr"], 0.25)


if __name__ == "__main__":
    unittest.main()
