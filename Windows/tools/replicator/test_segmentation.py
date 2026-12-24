"""Synthetic-frame tests for the replicator segmentation helpers."""

from __future__ import annotations

import math
import unittest

import cv2
import numpy as np

from .segmentation import (
    classify_beat,
    detect_persistent_ui_regions,
    purify_reference_frames,
    segment_video_beats,
)

_HEIGHT = 256
_WIDTH = 384
_BACKGROUND = np.array([32, 48, 64], dtype=np.uint8)
_UPPER_BASELINE = 206
_LOWER_BASELINE = 234
_FONT = cv2.FONT_HERSHEY_SIMPLEX
_FONT_SCALE = 0.7
_THICKNESS = 2
_SUBTITLES = (("SUBTITLE ALPHA", "CAPTION BRAVO"),
              ("CAPTION BRAVO", "SUBTITLE ALPHA"))


def _solid_frame(color: np.ndarray | tuple[int, int, int] = _BACKGROUND) -> np.ndarray:
    frame = np.empty((_HEIGHT, _WIDTH, 3), dtype=np.uint8)
    frame[:] = color
    return frame


def _draw_watermark(frame: np.ndarray, x0: int = 12, y0: int = 12,
                    size: int = 22) -> None:
    """Draw a static high-frequency corner mark (a checkerboard badge)."""
    cell = 4
    for y in range(0, size, cell):
        for x in range(0, size, cell):
            bright = ((x // cell) + (y // cell)) % 2 == 0
            color = (240, 240, 240) if bright else (4, 4, 4)
            frame[y0 + y:y0 + y + cell, x0 + x:x0 + x + cell] = color


def _draw_subtitles(frame: np.ndarray, alternate: int) -> None:
    upper, lower = _SUBTITLES[alternate % len(_SUBTITLES)]
    for text, baseline in ((upper, _UPPER_BASELINE), (lower, _LOWER_BASELINE)):
        (text_width, _), _ = cv2.getTextSize(text, _FONT, _FONT_SCALE, _THICKNESS)
        origin = ((_WIDTH - text_width) // 2, baseline)
        cv2.putText(frame, text, origin, _FONT, _FONT_SCALE, (255, 255, 255),
                    _THICKNESS, cv2.LINE_AA)


def _overlay_video(frame_count: int = 48) -> list[np.ndarray]:
    frames = []
    for index in range(frame_count):
        frame = _solid_frame()
        _draw_watermark(frame)
        _draw_subtitles(frame, index)
        frames.append(frame)
    return frames


def _clean_video(frame_count: int = 48) -> list[np.ndarray]:
    return [_solid_frame() for _ in range(frame_count)]


def _texture(height: int, width: int, seed: int = 7) -> np.ndarray:
    """Deterministic structured texture with strong ORB/flow support."""
    rng = np.random.default_rng(seed)
    coarse = rng.integers(0, 256, (height // 8, width // 8, 3), dtype=np.uint8)
    texture = cv2.resize(coarse, (width, height), interpolation=cv2.INTER_CUBIC)
    yy, xx = np.mgrid[0:height, 0:width]
    waves = (48.0 * np.sin(xx / 13.0) + 36.0 * np.cos(yy / 9.0) +
             24.0 * np.sin((xx + yy) / 17.0))
    texture = texture.astype(np.float32) + waves[..., None]
    texture = np.clip(texture, 0, 255).astype(np.uint8)
    return cv2.GaussianBlur(texture, (3, 3), 0)


def _curved_arm_frames(count: int = 8) -> list[np.ndarray]:
    """A textured arm bends nonlinearly from its straight rest pose."""
    height = width = 320
    texture = _texture(height, width, seed=11)
    yy, xx = np.mgrid[0:height, 0:width].astype(np.float32)
    frames = []
    for index in range(count):
        phase = 2.0 * math.pi * index / count
        # The lower half is fixed; the bend grows toward the free end at the top.
        lift = (height - yy) / float(height)
        dx = 14.0 * lift ** 2 * np.sin(phase + yy / 45.0)
        dy = 4.0 * lift * np.sin(phase * 1.5 + xx / 60.0)
        map_x = (xx + dx).astype(np.float32)
        map_y = (yy + dy).astype(np.float32)
        frames.append(cv2.remap(texture, map_x, map_y, cv2.INTER_LINEAR,
                                borderMode=cv2.BORDER_REFLECT))
    return frames


def _rigid_texture_frames(count: int = 8) -> list[np.ndarray]:
    """Smooth scale and translation of one textured image."""
    height = width = 320
    texture = _texture(height, width, seed=23)
    center = (width / 2.0, height / 2.0)
    frames = []
    for index in range(count):
        scale = 1.0 + 0.01 * index
        shift_x = 2.0 * index - 7.0
        shift_y = 1.2 * index - 4.0
        transform = cv2.getRotationMatrix2D(center, 0.0, scale)
        transform[0, 2] += shift_x
        transform[1, 2] += shift_y
        frames.append(cv2.warpAffine(texture, transform, (width, height),
                                     flags=cv2.INTER_LINEAR,
                                     borderMode=cv2.BORDER_REFLECT))
    return frames


def _graphic_frames(count: int = 8) -> list[np.ndarray]:
    """Flat vector scene: several stars and diagonal stripes in motion."""
    height = width = 280
    frames = []
    background = (18, 24, 48)
    stripe_colors = ((235, 72, 96), (64, 196, 220))
    star_colors = ((255, 214, 64), (255, 255, 255), (126, 96, 255))
    for index in range(count):
        frame = np.empty((height, width, 3), dtype=np.uint8)
        frame[:] = background
        for stripe in range(-height, width + height, 56):
            offset = int(14 * index)
            points = np.array([
                [stripe + offset, 0],
                [stripe + 18 + offset, 0],
                [stripe + 18 - height + offset, height],
                [stripe - height + offset, height],
            ], dtype=np.int32)
            cv2.fillConvexPoly(frame, points, stripe_colors[(stripe // 56) % 2],
                               lineType=cv2.LINE_8)
        for star in range(3):
            cx = 55 + 85 * star + int(9 * math.sin(index + star))
            cy = 65 + 70 * star + int(8 * math.cos(index * 0.8 + star))
            cv2.fillPoly(frame, [np.array(_star_points(cx, cy, 24, 10), dtype=np.int32)],
                         star_colors[star], lineType=cv2.LINE_8)
        frames.append(frame)
    return frames


def _star_points(cx: int, cy: int, outer: int, inner: int) -> list[tuple[int, int]]:
    points = []
    for step in range(10):
        angle = -math.pi / 2.0 + step * math.pi / 5.0
        radius = outer if step % 2 == 0 else inner
        points.append((int(round(cx + radius * math.cos(angle))),
                       int(round(cy + radius * math.sin(angle)))))
    return points


class DetectPersistentUiTests(unittest.TestCase):
    def test_detects_corner_mark_and_two_line_subtitle_band(self) -> None:
        overlay_frames = _overlay_video()
        info = detect_persistent_ui_regions(overlay_frames)

        self.assertGreater(len(info["watermarkBoxes"]), 0)
        self.assertLess(info["subtitleBandTopY"], info["subtitleBandBottomY"])

        text_size, _ = cv2.getTextSize("SUBTITLE ALPHA", _FONT, _FONT_SCALE,
                                       _THICKNESS)
        upper_text_top = _UPPER_BASELINE - text_size[1]
        self.assertLessEqual(info["subtitleBandTopY"], upper_text_top)
        self.assertGreaterEqual(info["subtitleBandBottomY"], _LOWER_BASELINE)

        mask = info["uiMask"]
        self.assertTrue(mask[16:30, 16:30].all(), "corner mark is not masked")
        band = mask[info["subtitleBandTopY"]:info["subtitleBandBottomY"] + 1, :]
        self.assertTrue(np.all(band), "subtitle band is not fully masked")

        clean_info = detect_persistent_ui_regions(_clean_video())
        self.assertEqual(clean_info["subtitleBandTopY"], _HEIGHT)
        self.assertEqual(clean_info["subtitleBandBottomY"], _HEIGHT)
        self.assertEqual(clean_info["watermarkBoxes"], [])
        self.assertFalse(clean_info["uiMask"].any())

    def test_purify_repairs_corner_mark_and_subtitle_pixels(self) -> None:
        frames = _overlay_video(frame_count=24)
        info = detect_persistent_ui_regions(frames)
        cleaned = purify_reference_frames(frames, info)
        self.assertEqual(len(cleaned), len(frames))

        mask = info["uiMask"]
        reference = _solid_frame().astype(np.float32)
        before = np.abs(frames[3].astype(np.float32) - reference)[mask].mean()
        after = np.abs(cleaned[3].astype(np.float32) - reference)[mask].mean()
        self.assertGreater(before, 8.0)
        self.assertLess(after, 1.5)
        self.assertLess(after, before * 0.1)

    def test_detects_translucent_watermark_across_luma_flip(self) -> None:
        text_mask = np.zeros((_HEIGHT, _WIDTH), dtype=np.uint8)
        cv2.putText(text_mask, "CHANNEL", (14, 24), _FONT, _FONT_SCALE,
                    255, _THICKNESS, cv2.LINE_AA)
        alpha = (text_mask.astype(np.float32) / 255.0)[..., None] * 0.55
        frames = []
        for index in range(24):
            color = (15, 20, 35) if index % 2 == 0 else (215, 225, 240)
            frame = _solid_frame(color)
            frame = np.clip(
                frame.astype(np.float32) * (1.0 - alpha) + 255.0 * alpha + 0.5,
                0, 255,
            ).astype(np.uint8)
            frames.append(frame)
        info = detect_persistent_ui_regions(frames)

        self.assertGreater(len(info["watermarkBoxes"]), 0)
        self.assertTrue(info["uiMask"][12:30, 12:70].any())

        clean_frames = [
            _solid_frame((15, 20, 35) if index % 2 == 0 else (215, 225, 240))
            for index in range(24)
        ]
        cleaned = purify_reference_frames(frames, info)
        x0 = min(box[0] for box in info["watermarkBoxes"])
        y0 = min(box[1] for box in info["watermarkBoxes"])
        x1 = max(box[2] for box in info["watermarkBoxes"])
        y1 = max(box[3] for box in info["watermarkBoxes"])
        before = np.mean([
            np.abs(frame[y0:y1, x0:x1].astype(np.float32)
                   - clean[y0:y1, x0:x1].astype(np.float32)).mean()
            for frame, clean in zip(frames, clean_frames)
        ])
        after = np.mean([
            np.abs(frame[y0:y1, x0:x1].astype(np.float32)
                   - clean[y0:y1, x0:x1].astype(np.float32)).mean()
            for frame, clean in zip(cleaned, clean_frames)
        ])
        self.assertLess(after, before)

    def test_detects_sparse_slow_subtitle_near_bottom(self) -> None:
        texture = _texture(128, _WIDTH, seed=37)
        frames = []
        for index in range(48):
            frame = _solid_frame((20, 28, 44))
            frame[:112] = np.roll(texture[:112], 3 * index, axis=1)
            text = ("SPARSE SLOW CAPTION" if index < 24
                    else "SPARSE SLOW SUBTITLE")
            (text_width, _), _ = cv2.getTextSize(text, _FONT, _FONT_SCALE,
                                                 _THICKNESS)
            origin = ((_WIDTH - text_width) // 2, 226)
            cv2.putText(frame, text, origin, _FONT, _FONT_SCALE,
                        (8, 8, 8), 4, cv2.LINE_AA)
            cv2.putText(frame, text, origin, _FONT, _FONT_SCALE,
                        (255, 255, 255), _THICKNESS, cv2.LINE_AA)
            frames.append(frame)

        info = detect_persistent_ui_regions(frames)
        self.assertLess(info["subtitleBandTopY"], info["subtitleBandBottomY"])
        self.assertLessEqual(info["subtitleBandTopY"], 216)
        self.assertGreaterEqual(info["subtitleBandBottomY"], 230)

        clean_info = detect_persistent_ui_regions(_clean_video())
        self.assertEqual(clean_info["watermarkBoxes"], [])
        self.assertFalse(clean_info["uiMask"].any())


class SegmentVideoBeatsTests(unittest.TestCase):
    def test_hard_style_change_is_one_precise_cut(self) -> None:
        warm = np.empty((180, 320, 3), dtype=np.uint8)
        warm[:] = (205, 150, 70)
        cv2.circle(warm, (90, 95), 48, (150, 52, 32), -1, cv2.LINE_8)
        cv2.rectangle(warm, (190, 30), (280, 85), (245, 225, 130), -1)

        cool = np.empty((180, 320, 3), dtype=np.uint8)
        cool[:] = (18, 32, 82)
        for x in range(-180, 320, 28):
            cv2.line(cool, (x, 179), (x + 180, 0), (52, 120, 205), 9, cv2.LINE_8)
        cv2.circle(cool, (255, 120), 34, (230, 245, 255), -1, cv2.LINE_8)

        first_count, second_count = 12, 12
        frames = [warm.copy() for _ in range(first_count)]
        frames += [cool.copy() for _ in range(second_count)]
        beats = segment_video_beats(frames)

        self.assertEqual(len(beats), 2)
        self.assertEqual([beat["start"] for beat in beats], [0, first_count])
        self.assertEqual([beat["end"] for beat in beats], [first_count - 1,
                                                          len(frames) - 1])
        self.assertNotEqual(beats[0]["cutReason"], "end")
        self.assertEqual(beats[1]["cutReason"], "end")


class ClassifyBeatTests(unittest.TestCase):
    def test_vector_stars_and_stripes_are_graphic(self) -> None:
        result = classify_beat(_graphic_frames())
        self.assertEqual(result["route"], "graphic")
        self.assertGreaterEqual(result["metrics"]["flatAreaFrac"], 0.38)
        self.assertLessEqual(result["metrics"]["quantizedColors"], 12)

    def test_curved_arm_is_deformable_and_smooth_texture_is_rigid(self) -> None:
        curved = classify_beat(_curved_arm_frames())
        self.assertEqual(curved["route"], "deformable")
        self.assertGreater(curved["rigidResidualPx"],
                           curved["metrics"]["deformThresholdPx"])

        smooth = classify_beat(_rigid_texture_frames())
        self.assertEqual(smooth["route"], "rigid")
        self.assertLessEqual(smooth["rigidResidualPx"],
                             smooth["metrics"]["deformThresholdPx"])


if __name__ == "__main__":
    unittest.main()
