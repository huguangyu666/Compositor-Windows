import importlib.util
import argparse
import sys
import tempfile
import unittest
from pathlib import Path

import cv2
import numpy as np
from PIL import Image


spec = importlib.util.spec_from_file_location(
    "source_art_match", Path(__file__).with_name("source-art-match.py")
)
source_art_match = importlib.util.module_from_spec(spec)
sys.modules[spec.name] = source_art_match
spec.loader.exec_module(source_art_match)


def synthetic_asset() -> np.ndarray:
    rgba = np.zeros((220, 180, 4), dtype=np.uint8)
    cv2.rectangle(rgba, (22, 18), (158, 202), (210, 30, 30, 255), -1)
    for x, y in [(30, 40), (98, 32), (55, 112), (132, 155), (28, 186), (160, 90)]:
        cv2.circle(rgba, (x, y), 13, (245, 230, 220, 255), -1)
    cv2.putText(
        rgba,
        "MATCH",
        (25, 150),
        cv2.FONT_HERSHEY_SIMPLEX,
        0.9,
        (10, 10, 10, 255),
        2,
    )
    return rgba


def separated_asset() -> np.ndarray:
    rgba = np.zeros((220, 360, 4), dtype=np.uint8)
    cv2.rectangle(rgba, (18, 30), (128, 202), (210, 30, 30, 255), -1)
    cv2.rectangle(rgba, (232, 18), (342, 202), (30, 80, 220, 255), -1)
    for x, y in [
        (34, 48),
        (90, 42),
        (52, 120),
        (246, 44),
        (306, 72),
        (270, 150),
        (326, 176),
    ]:
        cv2.circle(rgba, (x, y), 11, (245, 230, 220, 255), -1)
    return rgba


def narrowly_bridged_asset() -> np.ndarray:
    rgba = separated_asset()
    cv2.line(rgba, (128, 100), (232, 100), (50, 50, 50, 255), 2)
    return rgba


def write_rgba(path: Path, rgba: np.ndarray) -> None:
    Image.fromarray(rgba, "RGBA").save(path)


def matched_frame(asset: np.ndarray) -> np.ndarray:
    width = 640
    height = 360
    target = np.zeros((height, width, 3), dtype=np.uint8)
    rgb = cv2.cvtColor(asset[:, :, :3], cv2.COLOR_RGB2BGR)
    alpha = asset[:, :, 3]
    matrix = np.float32([[1.15, 0.18, 175.0], [-0.12, 1.28, 62.0]])
    warped = cv2.warpAffine(rgb, matrix, (width, height))
    warped_alpha = cv2.warpAffine(alpha, matrix, (width, height))
    mask = warped_alpha[:, :, None].astype(np.float32) / 255.0
    target = (warped * mask + target * (1 - mask)).astype(np.uint8)
    return target


class SourceArtMatchTests(unittest.TestCase):
    def test_parse_anchors_samples_full_range(self):
        self.assertEqual(
            source_art_match.parse_anchors(None, 76, 5),
            [0, 19, 38, 56, 75],
        )
        self.assertEqual(source_art_match.parse_anchors("75,0,3,3", 76, 4), [0, 3, 75])

    def test_parse_anchors_rejects_out_of_range(self):
        with self.assertRaises(ValueError):
            source_art_match.parse_anchors("0,76", 76, 4)

    def test_select_motion_anchors_keeps_peaks_and_clip_edges(self):
        deltas = [0.01] * 19
        deltas[2] = 1.0
        deltas[14] = 0.8
        anchors = source_art_match.select_motion_anchors(20, 8, deltas)
        self.assertEqual(anchors[0], 0)
        self.assertEqual(anchors[-1], 19)
        self.assertIn(3, anchors)
        self.assertIn(15, anchors)
        self.assertLessEqual(len(anchors), 8)

    def test_rank_matches_finds_geometrically_mapped_asset(self):
        rgba = synthetic_asset()
        frame_image = matched_frame(rgba)
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            asset_path = root / "correct.png"
            decoy_path = root / "decoy.png"
            write_rgba(asset_path, rgba)
            decoy = np.random.default_rng(42).integers(
                0, 255, size=(220, 180, 4), dtype=np.uint8
            )
            decoy[:, :, 3] = 255
            write_rgba(decoy_path, decoy)
            assets, skipped = source_art_match.load_assets(root, 1600, None)
        self.assertFalse(skipped)
        frame = source_art_match.prepare_frame(0, frame_image, 1600)
        ranked = source_art_match.rank_matches(frame, assets)
        self.assertTrue(ranked)
        self.assertEqual(ranked[0].asset.path.name, "correct.png")
        self.assertGreaterEqual(ranked[0].inliers, 12)
        self.assertIn(ranked[0].confidence, {"medium", "strong"})

    def test_feature_mask_excludes_fully_transparent_pixels(self):
        rgba = synthetic_asset()
        rgba[:20, :20, 3] = 0
        mask = source_art_match.feature_mask(rgba)
        self.assertEqual(int(mask[0, 0]), 0)
        self.assertEqual(int(mask[100, 100]), 255)

    def test_transparent_artwork_is_split_into_object_regions(self):
        rgba = separated_asset()
        mask = source_art_match.feature_mask(rgba)
        regions = source_art_match.extract_regions(rgba, mask)
        self.assertEqual(len(regions), 2)
        self.assertLess(regions[0].bbox[2], regions[1].bbox[0])
        keypoints, _ = source_art_match.prepare_features(
            source_art_match.rgba_gray(rgba), mask, 1000
        )
        source_art_match.assign_region_keypoints(keypoints, regions, rgba.shape)
        self.assertTrue(all(len(region.keypoint_indices) >= 6 for region in regions))

    def test_narrow_bridge_does_not_merge_source_objects(self):
        rgba = narrowly_bridged_asset()
        mask = source_art_match.feature_mask(rgba)
        regions = source_art_match.extract_regions(rgba, mask)
        self.assertEqual(len(regions), 2)
        self.assertLess(regions[0].bbox[2], regions[1].bbox[0])

    def test_confidence_requires_both_volume_and_consistency(self):
        self.assertEqual(
            source_art_match.confidence_for(30, 0.55, 0.04), "strong"
        )
        self.assertEqual(
            source_art_match.confidence_for(12, 0.40, 0.02), "medium"
        )
        self.assertEqual(
            source_art_match.confidence_for(30, 0.05, 0.01), "weak"
        )

    def test_clean_refuses_to_delete_an_unmarked_directory(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            reference = root / "reference.mp4"
            reference.write_bytes(b"not decoded before the safety check")
            art = root / "art"
            art.mkdir()
            output = root / "output"
            output.mkdir()
            keep = output / "keep.txt"
            keep.write_text("keep", encoding="utf-8")
            args = argparse.Namespace(
                reference=str(reference),
                art_directory=str(art),
                output=str(output),
                clean=True,
            )
            with self.assertRaisesRegex(RuntimeError, "without a match report"):
                source_art_match.run(args)
            self.assertEqual(keep.read_text(encoding="utf-8"), "keep")


if __name__ == "__main__":
    unittest.main()
