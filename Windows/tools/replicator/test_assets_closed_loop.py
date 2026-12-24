"""Tests for the closed-loop asset resolver."""

from pathlib import Path
import tempfile
import unittest
from unittest import mock

import cv2
import numpy as np

from Windows.tools.replicator import assets_closed_loop
from Windows.tools.replicator.assets_closed_loop import (
    clean_bg_under_cutout,
    composite_score,
    default_local_decompose,
    resolve_beat_assets,
    validate_cutout_quality,
)


SIZE = 128
MODE = "mode"
WAS_BG_CLEANED = "wasBgCleaned"
COMPOSITE_SCORE = "compositeScore"
PROVENANCE = "provenance"
ASSET = "asset"
CLOUD_CALLED = "cloudCalled"
FG_RGBA = "fgRgba"


def _star(center, outer=20, inner=9):
    points = []
    for index in range(10):
        angle = -np.pi / 2.0 + index * np.pi / 5.0
        radius = outer if index % 2 == 0 else inner
        points.append((
            int(round(center[0] + radius * np.cos(angle))),
            int(round(center[1] + radius * np.sin(angle))),
        ))
    return np.asarray(points, dtype=np.int32)


def _background():
    bg = np.zeros((SIZE, SIZE, 3), dtype=np.uint8)
    bg[..., 0] = 20
    bg[..., 1] = 45
    bg[..., 2] = np.linspace(150, 235, SIZE, dtype=np.uint8)[None, :]
    return bg


def _foreground(center):
    fg = np.zeros((SIZE, SIZE, 4), dtype=np.uint8)
    cv2.fillPoly(fg, [_star(center)], (255, 215, 20, 255))
    return fg


def _over(bg, fg):
    alpha = fg[..., 3:4].astype(np.float32) / 255.0
    out = fg[..., :3].astype(np.float32) * alpha + bg.astype(np.float32) * (1.0 - alpha)
    return np.clip(out + 0.5, 0, 255).astype(np.uint8)


def _write(path, image):
    if image.ndim == 3 and image.shape[2] == 4:
        image = cv2.cvtColor(image, cv2.COLOR_RGBA2BGRA)
    elif image.ndim == 3:
        image = cv2.cvtColor(image, cv2.COLOR_RGB2BGR)
    if not cv2.imwrite(str(path), image):
        raise RuntimeError(f"failed to write {path}")


class AssetsClosedLoopTests(unittest.TestCase):
    def test_anti_ghosting_cleans_residual_star_on_bg(self):
        bg = _background()
        target = bg.copy()
        cv2.fillPoly(target, [_star((72, 64))], (255, 215, 20))

        dirty_bg = bg.copy()
        cv2.fillPoly(dirty_bg, [_star((62, 64))], (255, 215, 20))
        fg = _foreground((72, 64))
        dirty_comp = _over(dirty_bg, fg)
        dirty_score = composite_score(dirty_comp, target)["score"]

        with tempfile.TemporaryDirectory() as tmp:
            _write(Path(tmp) / "dirty_bg.png", dirty_bg)
            _write(Path(tmp) / "star_fg.png", fg)
            res = resolve_beat_assets(
                {"midFrame": target, "route": "graphic"},
                asset_dirs=[Path(tmp)],
                allow_cloud_gen=False,
            )

        self.assertEqual(res[MODE], "layered")
        self.assertIs(res[WAS_BG_CLEANED], True)
        self.assertGreater(res[COMPOSITE_SCORE], dirty_score + 0.05)

    def test_closed_loop_filters_tiny_fragment_and_picks_best_match(self):
        bg = _background()
        target = bg.copy()
        cv2.fillPoly(target, [_star((72, 64))], (255, 215, 20))

        good = bg.copy()
        cv2.fillPoly(good, [_star((72, 64))], (248, 211, 24))
        wrong = np.zeros((SIZE, SIZE, 3), dtype=np.uint8)
        fragment = np.zeros((SIZE, SIZE, 4), dtype=np.uint8)
        fragment[64:67, 64:67] = (255, 255, 255, 255)

        with tempfile.TemporaryDirectory() as tmp:
            frag_path = Path(tmp) / "frag.png"
            wrong_path = Path(tmp) / "wrong.png"
            good_path = Path(tmp) / "good.png"
            _write(frag_path, fragment)
            _write(wrong_path, wrong)
            _write(good_path, good)
            res = resolve_beat_assets(
                {"midFrame": target, "route": "graphic"},
                asset_dirs=[Path(tmp)],
                allow_cloud_gen=False,
            )

        provenance = res[PROVENANCE]
        self.assertEqual(res[MODE], "plate")
        self.assertNotEqual(Path(provenance.get(ASSET, "")).name, frag_path.name)
        self.assertEqual(Path(provenance[ASSET]).resolve(), good_path.resolve())
        self.assertGreater(res[COMPOSITE_SCORE], 0.88)

    def test_cloud_generation_disabled_by_default_and_gated(self):
        bg = _background()
        target = bg.copy()
        cv2.fillPoly(target, [_star((72, 64))], (255, 215, 20))
        calls = []

        def cloud_fn(beat, current=None):
            calls.append(beat)
            return target.copy()

        beat = {"midFrame": target, "route": "graphic"}
        off = resolve_beat_assets(beat, asset_dirs=[], allow_cloud_gen=False,
                                  cloud_redraw_fn=cloud_fn)
        self.assertEqual(len(calls), 0)
        self.assertIs(off[CLOUD_CALLED], False)

        on = resolve_beat_assets(beat, asset_dirs=[], allow_cloud_gen=True,
                                 cloud_redraw_fn=cloud_fn, quality_threshold=0.95)
        self.assertEqual(len(calls), 1)
        self.assertIs(on[CLOUD_CALLED], True)

    def test_local_decompose_injected_for_non_graphic_beat(self):
        bg = _background()
        target = bg.copy()
        cv2.fillPoly(target, [_star((72, 64))], (255, 215, 20))
        fg = _foreground((72, 64))

        def decompose(frame):
            self.assertTrue(np.array_equal(frame, target))
            return bg.copy(), fg.copy()

        res = resolve_beat_assets(
            {"midFrame": target, "route": "deformable"},
            asset_dirs=[],
            allow_cloud_gen=False,
            local_decompose_fn=decompose,
        )

        self.assertEqual(res[MODE], "local_split")
        self.assertIsNotNone(res[FG_RGBA])
        self.assertGreater(res[COMPOSITE_SCORE], 0.9)

    def test_validate_cutout_quality_rejects_box_chop_and_accepts_star(self):
        chopped = np.zeros((SIZE, SIZE, 4), dtype=np.uint8)
        chopped[30:100, 35:95] = (190, 95, 40, 255)
        chopped_ok, chopped_info = validate_cutout_quality(chopped)

        self.assertFalse(chopped_ok)
        self.assertIn(chopped_info["reason"], {"hard_border_cut", "interior_rectangular_patch"})
        self.assertGreater(chopped_info["hardBorderCutRatio"], 0.3)

        star_ok, star_info = validate_cutout_quality(_foreground((64, 64)))
        self.assertTrue(star_ok, star_info)
        self.assertFalse(star_info["hardBorderCut"])
        self.assertLess(star_info["bboxFill"], 0.92)

    def test_rigid_route_keeps_clean_plate_over_torn_layered_pair(self):
        bg = _background()
        target = bg.copy()
        cv2.fillPoly(target, [_star((72, 64))], (255, 215, 20))
        clean_plate = target.copy()

        torn_fg = _foreground((50, 64))
        torn_fg[..., 3][72:, :] = 0

        with tempfile.TemporaryDirectory() as tmp:
            plate_path = Path(tmp) / "clean_plate.png"
            fg_path = Path(tmp) / "torn_fg.png"
            _write(plate_path, clean_plate)
            _write(fg_path, torn_fg)
            res = resolve_beat_assets(
                {"midFrame": target, "route": "rigid"},
                asset_dirs=[Path(tmp)],
                allow_cloud_gen=False,
            )

        self.assertEqual(res[MODE], "plate")
        self.assertIsNone(res[FG_RGBA])
        self.assertEqual(Path(res[PROVENANCE][ASSET]).resolve(), plate_path.resolve())
        self.assertGreaterEqual(res[COMPOSITE_SCORE], 0.85)

    def test_default_local_decompose_excludes_ui_mask_with_mocked_ml(self):
        size = 384
        frame = np.zeros((size, size, 3), dtype=np.uint8)
        frame[..., 0] = 18
        frame[..., 1] = 42
        frame[..., 2] = np.linspace(120, 230, size, dtype=np.uint8)[None, :]
        cv2.fillPoly(frame, [_star((192, 192), outer=82, inner=36)], (255, 215, 20))

        alpha = np.zeros((size, size), dtype=np.uint8)
        cv2.fillPoly(alpha, [_star((192, 192), outer=82, inner=36)], 255)
        ui_mask = np.zeros((size, size), dtype=np.uint8)
        ui_mask[8:52, 8:52] = 255
        alpha[ui_mask > 0] = 255

        class FakeSeedreamAssets:
            def __init__(self):
                self.inpaint_calls = []
                self.foreground_calls = []

            def _ml_requested(self):
                return True

            def _foreground_from_birefnet(self, rgb, fg_bbox):
                self.foreground_calls.append((rgb.shape, fg_bbox))
                return rgb.copy(), alpha.copy(), "birefnet"

            def _inpaint_subject_clean_bg(self, plate, mask, dilate_px=14, return_backend=False):
                self.inpaint_calls.append((int(np.count_nonzero(mask)), int(dilate_px)))
                return plate.copy(), int(np.count_nonzero(mask)), "lama"

        fake = FakeSeedreamAssets()
        with mock.patch.object(assets_closed_loop, "_seedream_assets", return_value=fake):
            local_bg, local_fg = default_local_decompose(frame, ui_mask=ui_mask)

        self.assertEqual(local_bg.shape, (size, size, 3))
        self.assertEqual(local_fg.shape, (size, size, 4))
        self.assertEqual(int(np.count_nonzero(local_fg[..., 3][ui_mask > 0])), 0)
        self.assertEqual(len(fake.foreground_calls), 1)
        self.assertEqual([call[1] for call in fake.inpaint_calls], [8, 14])


if __name__ == "__main__":
    unittest.main()
