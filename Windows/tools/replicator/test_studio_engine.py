"""Unit tests for the unified Compositor Studio engine (analyze / prepare / build)."""

from __future__ import annotations

import json
import tempfile
import unittest
from pathlib import Path

import cv2
import imageio_ffmpeg
import numpy as np
from PIL import Image

from Windows.tools.replicator.amv_dynamics import audit_temporal_fidelity
from Windows.tools.replicator.studio_engine import (
    analyze_reference_skeleton,
    build_from_spec,
    separate_asset_plate,
)


class StudioEngineTests(unittest.TestCase):
    def test_separate_asset_plate_sky_clean_and_duotone_silhouette(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            td_p = Path(td)
            # 1. Sky + subject + tiny corner speck that should be pruned
            sky_im = np.full((180, 320, 3), (120, 170, 245), dtype=np.uint8)
            cv2.rectangle(sky_im, (110, 45), (210, 175), (30, 35, 50), -1)
            cv2.circle(sky_im, (160, 75), 14, (245, 240, 235), -1)  # enclosed bright face must stay
            cv2.rectangle(sky_im, (14, 14), (17, 17), (20, 20, 20), -1)  # tiny speck -> pruned
            sky_path = td_p / "sky_plate.png"
            Image.fromarray(sky_im).save(sky_path)

            res_sky = separate_asset_plate(sky_path, td_p / "sep_sky", mode="sky_clean")
            fg = np.array(Image.open(res_sky["fgPath"]))
            self.assertGreater(int(fg[75, 160, 3]), 200)  # enclosed bright face preserved
            self.assertLess(int(fg[15, 15, 3]), 30)  # tiny corner speck pruned
            self.assertLess(int(fg[5, 300, 3]), 20)  # sky border transparent

            # 2. Duotone red-on-black silhouette separation
            duo = np.zeros((160, 240, 3), dtype=np.uint8)
            duo[:, 120:] = (235, 8, 16)
            duo[40:150, 95:145] = (35, 35, 38)
            duo_path = td_p / "duo_plate.png"
            Image.fromarray(duo).save(duo_path)

            res_duo = separate_asset_plate(duo_path, td_p / "sep_duo", mode="duotone_silhouette", chroma_channel=0)
            sil = np.array(Image.open(res_duo["silhouettePath"]))
            # Sealed solid red behind subject perimeter touching red, pure transparent in black sky
            self.assertGreater(int(sil[90, 140, 3]), 220)
            self.assertEqual(int(sil[10, 10, 3]), 0)
            self.assertTrue(Path(res_duo["bgWallPath"]).is_file())

    def test_analyze_and_build_spec_with_tile_shutter_blur_and_valid_comp(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            td_p = Path(td)
            # Create a 20-frame 2-shot synthetic reference video
            ref_mp4 = td_p / "ref.mp4"
            w, h = 320, 180
            writer = imageio_ffmpeg.write_frames(
                str(ref_mp4), (w, h), fps=30.0, codec="libx264", pix_fmt_in="rgb24", pix_fmt_out="yuv420p", macro_block_size=1
            )
            writer.send(None)
            for i in range(20):
                if i < 10:
                    fr = np.full((h, w, 3), (40, 80, 190), dtype=np.uint8)
                    cv2.circle(fr, (140 + i * 4, 90), 30, (240, 210, 60), -1)
                else:
                    fr = np.full((h, w, 3), (180, 15, 25), dtype=np.uint8)
                    cv2.rectangle(fr, (40 + (i - 10) * 6, 30), (140 + (i - 10) * 6, 150), (245, 245, 245), -1)
                writer.send(fr.tobytes())
            writer.close()

            # Create a matching stripe plate to test edgeMode="tile" under rotation (zero black corners)
            assets_dir = td_p / "assets"
            assets_dir.mkdir()
            stripes = np.full((h, w, 3), (245, 245, 245), dtype=np.uint8)
            for x0 in range(0, w, 80):
                stripes[:, x0:x0 + 40] = (150, 10, 20)
            stripe_path = assets_dir / "asset_01.png"
            Image.fromarray(stripes).save(stripe_path)

            skel = analyze_reference_skeleton(ref_mp4, td_p / "work", assets_dir=assets_dir)
            self.assertEqual(skel["frameCount"], 20)
            self.assertGreaterEqual(len(skel["shots"]), 2)
            self.assertTrue(Path(skel["contactBoardPath"]).is_file())
            self.assertTrue(Path(skel["specDraftPath"]).is_file())

            # Build a custom declarative Shot Spec exercising tile, whip_in, impactShake, wipe, text, and shutter blur
            spec = {
                "projectName": "UnitStudio",
                "width": w,
                "height": h,
                "fps": 30,
                "durationFrames": 12,
                "shutterAngle": 0.65,
                "layers": [
                    {
                        "name": "TiledStripes",
                        "image": str(stripe_path),
                        "inFrame": 0,
                        "outFrame": 12,
                        "edgeMode": "tile",
                        "keyframes": [
                            {"frame": 0, "x": 0.0, "y": 0.0, "scale": 1.0, "rotation": -25.0, "easing": "whip_in"},
                            {"frame": 4, "x": 60.0, "y": 0.0, "scale": 1.1, "rotation": -15.0, "easing": "hold"},
                            {"frame": 11, "x": 60.0, "y": 0.0, "scale": 1.1, "rotation": -15.0},
                        ],
                        "impactShake": {"frame": 4, "ampXY": 6.0, "ampRot": 1.0, "decay": 0.9},
                    },
                    {
                        "name": "CenteredTitle",
                        "text": {"lines": ["Studio Test", "居中字幕"], "fontSize": 20, "align": "center"},
                        "inFrame": 0,
                        "outFrame": 12,
                    },
                ],
            }
            spec_path = td_p / "spec.json"
            spec_path.write_text(json.dumps(spec), encoding="utf-8")

            prev = build_from_spec(spec_path, td_p / "out_prev", preview_only=True)
            self.assertTrue(prev["ok"])
            self.assertTrue(prev["compValidation"]["ok"])
            self.assertTrue(Path(prev["previewPath"]).is_file())

            full = build_from_spec(spec_path, td_p / "out_full", preview_only=False, reference_path=ref_mp4)
            self.assertTrue(full["ok"])
            self.assertTrue(full["compValidation"]["ok"])
            self.assertEqual(full["frameCount"], 12)
            self.assertGreater(full["shutterBlurredFrames"], 0)
            self.assertTrue(Path(full["videoPath"]).is_file())
            self.assertTrue(Path(full["compareVideoPath"]).is_file())

            # Verify edgeMode="tile" under -25 deg rotation produced ZERO black corner pixels!
            cap = cv2.VideoCapture(full["videoPath"])
            ok, fr0 = cap.read()
            cap.release()
            self.assertTrue(ok)
            for cy, cx in ((2, 2), (2, w - 3), (h - 3, 2), (h - 3, w - 3)):
                self.assertGreater(int(fr0[cy, cx].sum()), 60)

    def test_temporal_audit_flags_static_shadows_and_weak_shakes(self) -> None:
        h, w = 180, 320
        ref_frames = []
        cand_static = []
        for i in range(16):
            # Reference: growing vivid crimson shadow behind static center figure + sharp beat shake at f=5, 11
            r = np.zeros((h, w, 3), dtype=np.uint8)
            rad = 18 + i * 7
            dx = 14 if i in (5, 11) else (-10 if i in (6, 12) else 0)
            cv2.circle(r, (160 + dx, 90), min(140, rad), (235, 8, 14), -1)
            cv2.rectangle(r, (130 + dx, 55), (190 + dx, 145), (210, 210, 210), -1)
            ref_frames.append(r)

            # Candidate: completely static shadow + zero shake
            c = np.zeros((h, w, 3), dtype=np.uint8)
            cv2.circle(c, (160, 90), 50, (235, 8, 14), -1)
            cv2.rectangle(c, (130, 55), (190, 145), (210, 210, 210), -1)
            cand_static.append(c)

        with tempfile.TemporaryDirectory() as td:
            plot_bad = Path(td) / "bad.png"
            rep_bad = audit_temporal_fidelity(ref_frames, cand_static, out_plot_path=plot_bad)
            self.assertFalse(rep_bad["temporalGatePass"])
            self.assertIn("STATIC_SHADOW_OR_CHROMA", rep_bad["flags"])
            self.assertIn("WEAK_SHAKE_RHYTHM", rep_bad["flags"])
            self.assertTrue(plot_bad.is_file())

            rep_good = audit_temporal_fidelity(ref_frames, ref_frames)
            self.assertTrue(rep_good["temporalGatePass"])
            self.assertEqual(rep_good["flags"], [])

    def test_shutter_bars_reveal_and_cadence_holds(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            td_p = Path(td)
            w, h = 320, 180
            spec = {
                "projectName": "DynamicPrimitives",
                "width": w,
                "height": h,
                "fps": 30,
                "durationFrames": 12,
                "shutterAngle": 0.0,
                "cadenceHoldFrames": [1, 5, 9],
                "layers": [
                    {
                        "name": "Bg",
                        "solid": "#102030",
                        "inFrame": 0,
                        "outFrame": 12,
                    },
                    {
                        "name": "RevealLayer",
                        "solid": "#E01020",
                        "inFrame": 0,
                        "outFrame": 12,
                        "reveal": {
                            "mode": "radial_burst",
                            "center": [0.5, 0.5],
                            "startFrame": 4,
                            "endFrame": 8,
                            "minRadius": 0.0,
                            "maxRadius": 1.1,
                            "steppedFrames": [4, 6, 8],
                        },
                    },
                    {
                        "name": "ShutterBars",
                        "inFrame": 0,
                        "outFrame": 6,
                        "shutterBars": {
                            "angleDeg": -12.0,
                            "borderWidth": 3,
                            "scratchBeats": [2, 4],
                            "bars": [
                                {"u0": -0.5, "u1": -0.1, "color": "#88040C", "enterStart": 0, "enterEnd": 2, "exitStart": 4, "exitEnd": 6, "scratches": True},
                                {"u0": -0.1, "u1": 0.3, "color": "#FFFFFF", "enterStart": 1, "enterEnd": 3, "exitStart": 4, "exitEnd": 6},
                            ],
                        },
                    },
                ],
            }
            spec_p = td_p / "spec.json"
            spec_p.write_text(json.dumps(spec), encoding="utf-8")
            rng = build_from_spec(spec_p, td_p / "out_rng", frame_range=(0, 8))
            self.assertTrue(rng["ok"])
            self.assertEqual(rng["mode"], "range")
            self.assertTrue(Path(rng["previewPath"]).is_file())

            full = build_from_spec(spec_p, td_p / "out_full")
            self.assertTrue(full["ok"])
            cap = cv2.VideoCapture(full["videoPath"])
            frames = []
            while True:
                ok, fr = cap.read()
                if not ok:
                    break
                frames.append(fr)
            cap.release()
            self.assertEqual(len(frames), 12)
            # Held frame 9 must be identical to frame 8
            self.assertLess(float(np.mean(np.abs(frames[9].astype(np.float32) - frames[8].astype(np.float32)))), 0.5)
            # RevealLayer must be hidden before frame 4 and visible at frame 8+
            self.assertGreater(float(frames[8][h // 2, w // 2, 2]), 180.0)

    def test_shape_morph_puppet_pins_cloth_wave_and_optical_flare(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            td_p = Path(td)
            w, h = 320, 180
            # Source circle silhouette -> target tall rectangle silhouette (tests SDF shapeMorph + puppetPins + clothWave)
            src = np.zeros((h, w, 4), dtype=np.uint8)
            cv2.circle(src, (160, 90), 34, (10, 10, 12, 255), -1)
            tgt = np.zeros((h, w, 4), dtype=np.uint8)
            cv2.rectangle(tgt, (110, 40), (210, 140), (10, 10, 12, 255), -1)
            src_p, tgt_p = td_p / "src.png", td_p / "tgt.png"
            Image.fromarray(src).save(src_p)
            Image.fromarray(tgt).save(tgt_p)

            spec = {
                "projectName": "TrueAnim",
                "width": w,
                "height": h,
                "fps": 30,
                "durationFrames": 10,
                "shutterAngle": 0.0,
                "layers": [
                    {"name": "Bg", "solid": "#E8EEF2", "inFrame": 0, "outFrame": 10},
                    {
                        "name": "MorphBody",
                        "image": str(src_p),
                        "inFrame": 0,
                        "outFrame": 10,
                        "shapeMorph": {"targetImage": str(tgt_p), "startFrame": 2, "endFrame": 6, "color": "#08080A"},
                        "clothWave": {"ampX": 5.0, "ampY": 3.0, "yMaskStart": 0.4, "yMaskEnd": 0.95},
                        "puppetPins": {
                            "radius": 0.25,
                            "pins": [
                                {"id": "root", "rest": [0.5, 0.5]},
                                {"id": "arm", "rest": [0.38, 0.35], "keys": [{"frame": 6, "dx": 0, "dy": 0}, {"frame": 9, "dx": -14, "dy": -22}]},
                            ],
                        },
                    },
                    {
                        "name": "LaserEyes",
                        "inFrame": 4,
                        "outFrame": 10,
                        "blendMode": "Screen",
                        "flare": {
                            "points": [
                                {"x": 0.46, "y": 0.42, "angleDeg": 12.0, "coreRadius": 0.02, "haloRadius": 0.14, "streakLen": 0.4, "streakWidth": 0.008, "color": "#FF0A20"},
                                {"x": 0.54, "y": 0.44, "angleDeg": 12.0, "coreRadius": 0.02, "haloRadius": 0.14, "streakLen": 0.4, "streakWidth": 0.008, "color": "#FF0A20"},
                            ],
                            "intensityKeys": [{"frame": 4, "value": 0.2}, {"frame": 8, "value": 1.4}],
                        },
                    },
                ],
            }
            sp = td_p / "spec.json"
            sp.write_text(json.dumps(spec), encoding="utf-8")
            res = build_from_spec(sp, td_p / "out")
            self.assertTrue(res["ok"])
            cap = cv2.VideoCapture(res["videoPath"])
            frames = []
            while True:
                ok, fr = cap.read()
                if not ok:
                    break
                frames.append(fr)
            cap.release()
            self.assertEqual(len(frames), 10)
            # Frame 9 must differ substantially from frame 0 (morphed + deformed + twin red flares!)
            self.assertGreater(float(np.mean(np.abs(frames[9].astype(np.float32) - frames[0].astype(np.float32)))), 15.0)
            # Flare adds strong bright red/white near eye point at frame 8
            self.assertGreater(float(frames[8][int(h * 0.42), int(w * 0.46), 2]), 200.0)
            # Reference-free build automatically emits reviewStripPath + selfAudit
            self.assertIn("reviewStripPath", res)
            self.assertTrue(Path(res["reviewStripPath"]).is_file())
            self.assertIn("selfAudit", res)
            self.assertTrue(res["selfAudit"]["selfGatePass"])

    def test_analyze_audio_beats_and_standalone_static_flag(self):
        import wave
        from Windows.tools.replicator.amv_dynamics import analyze_audio_beats, audit_standalone_quality

        with tempfile.TemporaryDirectory() as td:
            wav_p = Path(td) / "pulse.wav"
            sr = 16000
            dur_s = 3.0
            n_samp = int(sr * dur_s)
            t_arr = np.arange(n_samp, dtype=np.float32) / float(sr)
            sig = np.zeros(n_samp, dtype=np.float32)
            # Inject 3 clean bass hits at 0.5s (f15), 1.5s (f45), and 2.3s (f69)
            for hit_s in (0.5, 1.5, 2.3):
                m = (t_arr >= hit_s) & (t_arr < hit_s + 0.08)
                env = np.exp(-(t_arr[m] - hit_s) * 30.0)
                sig[m] += 0.9 * env * np.sin(2.0 * np.pi * 90.0 * (t_arr[m] - hit_s))
            pcm = np.clip(sig * 32767.0, -32768, 32767).astype(np.int16)
            with wave.open(str(wav_p), "wb") as wf:
                wf.setnchannels(1)
                wf.setsampwidth(2)
                wf.setframerate(sr)
                wf.writeframes(pcm.tobytes())

            rep = analyze_audio_beats(wav_p, fps=30.0, total_frames=90, out_json_path=Path(td) / "beats.json")
            self.assertTrue((Path(td) / "beats.json").is_file())
            self.assertEqual(rep["frameCount"], 90)
            beats = rep["beatFrames"]
            for expected in (15, 45, 69):
                self.assertTrue(any(abs(b - expected) <= 2 for b in beats), f"Expected beat near {expected}, got {beats}")
            self.assertGreaterEqual(len(rep["suggestedShots"]), 2)

            # Verify standalone audit flags a dead static slideshow cleanly
            static_frames = [np.full((90, 160, 3), 80, dtype=np.uint8) for _ in range(20)]
            sa = audit_standalone_quality(static_frames)
            self.assertFalse(sa["selfGatePass"])
            self.assertIn("STATIC_SLIDESHOW", sa["flags"])


if __name__ == "__main__":
    unittest.main()
