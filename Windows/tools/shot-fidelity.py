#!/usr/bin/env python3
"""Decode and compare a reference shot with one or more candidate videos.

The report is evidence for visual review, not an automatic approval. It keeps
the technical facts separate from frame-alignment measurements so a reviewer
can make an explicit visual decision.
"""

from __future__ import annotations

import argparse
import csv
import json
import math
import re
import shutil
from dataclasses import dataclass, field
from pathlib import Path
from typing import Iterable

import cv2
import numpy as np
from PIL import Image, ImageDraw, ImageFont, ImageOps


THUMBNAIL_SIZE = (320, 180)
SHEET_THUMBNAIL_SIZE = (256, 144)
REPORT_VERSION = 1
SIGNIFICANT_REFERENCE_MOTION = 0.005
REPRODUCED_CANDIDATE_MOTION = 0.0005
SHOT_CUT_MOTION = 0.06
SHOT_CUT_SEPARATION = 3
MIN_MOTION_AMPLITUDE_RATIO = 0.8
MAX_MOTION_AMPLITUDE_RATIO = 1.6
MIN_MOTION_AMPLITUDE_CORRELATION = 0.45


@dataclass
class Clip:
    label: str
    path: Path
    width: int
    height: int
    fps: float
    reported_frames: int
    frames: list[np.ndarray] = field(default_factory=list)

    @property
    def decoded_frames(self) -> int:
        return len(self.frames)


def sanitize_label(value: str) -> str:
    label = re.sub(r"[^A-Za-z0-9._-]+", "-", value.strip()).strip(".-")
    if not label:
        raise argparse.ArgumentTypeError("candidate label must contain a letter or digit")
    return label


def parse_candidate(value: str) -> tuple[str, Path]:
    if "=" not in value:
        path = Path(value).expanduser()
        return sanitize_label(path.stem), path
    label, raw_path = value.split("=", 1)
    return sanitize_label(label), Path(raw_path).expanduser()


def parse_anchors(value: str | None) -> list[int] | None:
    if not value:
        return None
    anchors = sorted({int(item.strip()) for item in value.split(",") if item.strip()})
    if any(frame < 0 for frame in anchors):
        raise argparse.ArgumentTypeError("anchor frame numbers must be non-negative")
    return anchors


def write_png(path: Path, frame: np.ndarray) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    ok, encoded = cv2.imencode(".png", frame)
    if not ok:
        raise RuntimeError(f"Could not encode PNG: {path}")
    encoded.tofile(str(path))


def read_png(path: Path) -> np.ndarray:
    data = np.fromfile(path, dtype=np.uint8)
    frame = cv2.imdecode(data, cv2.IMREAD_COLOR)
    if frame is None:
        raise RuntimeError(f"Could not read PNG: {path}")
    return frame


def decode_clip(path: Path, label: str, frames_dir: Path | None) -> Clip:
    if not path.is_file():
        raise FileNotFoundError(path)
    capture = cv2.VideoCapture(str(path))
    if not capture.isOpened():
        raise RuntimeError(f"Could not open video: {path}")
    clip = Clip(
        label=label,
        path=path.resolve(),
        width=int(round(capture.get(cv2.CAP_PROP_FRAME_WIDTH))),
        height=int(round(capture.get(cv2.CAP_PROP_FRAME_HEIGHT))),
        fps=float(capture.get(cv2.CAP_PROP_FPS)),
        reported_frames=int(round(capture.get(cv2.CAP_PROP_FRAME_COUNT))),
    )
    frame_index = 0
    try:
        while True:
            ok, frame = capture.read()
            if not ok:
                break
            if frames_dir is not None:
                write_png(frames_dir / f"f{frame_index:03d}.png", frame)
            clip.frames.append(
                cv2.resize(frame, THUMBNAIL_SIZE, interpolation=cv2.INTER_AREA)
            )
            frame_index += 1
    finally:
        capture.release()
    if not clip.frames:
        raise RuntimeError(f"Video contains no decodable frames: {path}")
    return clip


def on_reference_clock(clip: Clip, reference: Clip) -> Clip:
    """Sample a constant-rate clip at reference timestamps without blending frames."""
    if not (clip.fps > 0 and reference.fps > 0):
        raise ValueError("Both clips need a valid constant frame rate.")
    for item in (reference, clip):
        if item.reported_frames > 0 and item.reported_frames != item.decoded_frames:
            raise ValueError(f"Incomplete decode for {item.label}.")
    delta = abs(clip.decoded_frames / clip.fps - reference.decoded_frames / reference.fps)
    if delta > .51 / min(clip.fps, reference.fps):
        raise ValueError(f"Duration mismatch for {clip.label}. Supply matching cuts.")
    frames = [clip.frames[min(clip.decoded_frames-1, int(i*clip.fps/reference.fps+.5))]
              for i in range(reference.decoded_frames)]
    return Clip(clip.label, clip.path, clip.width, clip.height, reference.fps, len(frames), frames)


def measure_regions(clips: list[Clip], regions: list[dict]) -> dict:
    """Color centroid in normalized ROIs. Keep absent measurements explicitly missing."""
    if not isinstance(regions, list) or not 1 <= len(regions) <= 8:
        raise ValueError("Provide 1 to 8 regions.")
    w, h = THUMBNAIL_SIZE
    tracks = {}
    for region in regions:
        name, rgb, box = region["name"], region["color"], region["box"]
        if not isinstance(name, str) or not 1 <= len(name) <= 64 or name in tracks:
            raise ValueError("Region names must be unique and 1 to 64 characters.")
        if not re.fullmatch(r"#[a-fA-F0-9]{6}", rgb):
            raise ValueError("Color must be #RRGGBB.")
        if len(box) != 4 or not (0 <= box[0] < box[2] <= 1 and 0 <= box[1] < box[3] <= 1):
            raise ValueError("Use normalized [left, top, right, bottom] coordinates.")
        tolerance = region.get("tolerance", 35)
        if not isinstance(tolerance, int) or not 0 <= tolerance <= 100:
            raise ValueError("Tolerance must be an integer from 0 to 100.")
        x, y, right, bottom = [round(v*k) for v, k in zip(box, (w, h, w, h))]
        if right <= x or bottom <= y:
            raise ValueError("Region is smaller than one analysis pixel.")
        bgr = np.array(list(bytes.fromhex(rgb[1:]))[::-1], dtype=np.int16)
        lower = np.maximum(0, bgr-tolerance).astype(np.uint8)
        upper = np.minimum(255, bgr+tolerance).astype(np.uint8)
        series = {}
        for clip in clips:
            points = []
            for frame in clip.frames:
                mask = cv2.inRange(frame[y:bottom, x:right], lower, upper)
                m = cv2.moments(mask, binaryImage=True)
                if m["m00"] < 4:
                    points.append(None)
                    continue
                cx = (x + m["m10"]/m["m00"] + .5) * clips[0].width/w
                cy = (y + m["m01"]/m["m00"] + .5) * clips[0].height/h
                points.append([round(cx, 2), round(cy, 2)])
            series[clip.label] = points
        tracks[name] = dict(region=region, points=series)
    return dict(clock="reference", fps=clips[0].fps, size=[clips[0].width, clips[0].height],
                analysisSize=[w, h], tracks=tracks)


def gray_float(frame: np.ndarray) -> np.ndarray:
    gray = cv2.cvtColor(frame, cv2.COLOR_BGR2GRAY)
    return gray.astype(np.float32) / 255.0


def structural_similarity(first: np.ndarray, second: np.ndarray) -> float:
    """Return global SSIM without a SciPy/skimage dependency."""
    x = gray_float(first)
    y = gray_float(second)
    if x.shape != y.shape:
        y = cv2.resize(y, (x.shape[1], x.shape[0]), interpolation=cv2.INTER_AREA)
    c1 = 0.01**2
    c2 = 0.03**2
    mu_x = cv2.GaussianBlur(x, (11, 11), 1.5)
    mu_y = cv2.GaussianBlur(y, (11, 11), 1.5)
    mu_x2 = mu_x * mu_x
    mu_y2 = mu_y * mu_y
    mu_xy = mu_x * mu_y
    sigma_x2 = cv2.GaussianBlur(x * x, (11, 11), 1.5) - mu_x2
    sigma_y2 = cv2.GaussianBlur(y * y, (11, 11), 1.5) - mu_y2
    sigma_xy = cv2.GaussianBlur(x * y, (11, 11), 1.5) - mu_xy
    numerator = (2 * mu_xy + c1) * (2 * sigma_xy + c2)
    denominator = (mu_x2 + mu_y2 + c1) * (sigma_x2 + sigma_y2 + c2)
    return float(np.mean(numerator / np.maximum(denominator, 1e-12)))


def color_histogram_correlation(first: np.ndarray, second: np.ndarray) -> float:
    first_hsv = cv2.cvtColor(first, cv2.COLOR_BGR2HSV)
    second_hsv = cv2.cvtColor(second, cv2.COLOR_BGR2HSV)
    first_hist = cv2.calcHist([first_hsv], [0, 1], None, [48, 32], [0, 180, 0, 256])
    second_hist = cv2.calcHist([second_hsv], [0, 1], None, [48, 32], [0, 180, 0, 256])
    cv2.normalize(first_hist, first_hist)
    cv2.normalize(second_hist, second_hist)
    return float(cv2.compareHist(first_hist, second_hist, cv2.HISTCMP_CORREL))


def edge_similarity(first: np.ndarray, second: np.ndarray) -> float:
    first_gray = cv2.cvtColor(first, cv2.COLOR_BGR2GRAY)
    second_gray = cv2.cvtColor(second, cv2.COLOR_BGR2GRAY)
    first_edges = cv2.Canny(first_gray, 70, 160) > 0
    second_edges = cv2.Canny(second_gray, 70, 160) > 0
    first_edges = cv2.dilate(first_edges.astype(np.uint8), np.ones((3, 3), np.uint8)) > 0
    second_edges = cv2.dilate(second_edges.astype(np.uint8), np.ones((3, 3), np.uint8)) > 0
    denominator = int(first_edges.sum() + second_edges.sum())
    if denominator == 0:
        return 1.0
    return float(2 * np.logical_and(first_edges, second_edges).sum() / denominator)


def mask_geometry(mask: np.ndarray) -> dict | None:
    ys, xs = np.nonzero(mask)
    if xs.size == 0:
        return None
    return {
        "bbox": [int(xs.min()), int(ys.min()), int(xs.max()), int(ys.max())],
        "centroid": [float(xs.mean()), float(ys.mean())],
        "pixels": int(xs.size),
    }


def palette_metrics(frame: np.ndarray) -> dict:
    blue = frame[:, :, 0].astype(np.int16)
    green = frame[:, :, 1].astype(np.int16)
    red = frame[:, :, 2].astype(np.int16)
    gray = 0.114 * blue + 0.587 * green + 0.299 * red
    red_mask = (red > 140) & (green < 70) & (blue < 70)
    red_loose = (red > 80) & ((red - green) > 35) & ((red - blue) > 35)
    white_mask = gray > 200
    black_mask = gray < 40
    result = {
        "red_percent": round(float(red_mask.mean() * 100), 3),
        "red_loose_percent": round(float(red_loose.mean() * 100), 3),
        "white_percent": round(float(white_mask.mean() * 100), 3),
        "black_percent": round(float(black_mask.mean() * 100), 3),
        "mean_gray": round(float(gray.mean()), 3),
        "red_geometry": mask_geometry(red_loose),
        "white_geometry": mask_geometry(white_mask),
    }
    if int(red_loose.sum()) > 100:
        mean_bgr = frame[red_loose].mean(axis=0)
        result["red_mean_rgb"] = [
            round(float(mean_bgr[2]), 2),
            round(float(mean_bgr[1]), 2),
            round(float(mean_bgr[0]), 2),
        ]
    return result


def geometry_iou(first: dict | None, second: dict | None) -> float:
    if first is None or second is None:
        return 1.0 if first is second else 0.0
    a = first["bbox"]
    b = second["bbox"]
    left = max(a[0], b[0])
    top = max(a[1], b[1])
    right = min(a[2], b[2])
    bottom = min(a[3], b[3])
    intersection = max(0, right - left + 1) * max(0, bottom - top + 1)
    union = (
        (a[2] - a[0] + 1) * (a[3] - a[1] + 1)
        + (b[2] - b[0] + 1) * (b[3] - b[1] + 1)
        - intersection
    )
    return float(intersection / union) if union else 1.0


def frame_difference(first: np.ndarray | None, second: np.ndarray | None) -> float:
    if first is None or second is None:
        return 0.0
    return float(np.mean(np.abs(first.astype(np.int16) - second.astype(np.int16))))


def phase_shift(first: np.ndarray | None, second: np.ndarray | None) -> tuple[float, float]:
    if first is None or second is None:
        return 0.0, 0.0
    first_gray = cv2.cvtColor(first, cv2.COLOR_BGR2GRAY).astype(np.float32) / 255.0
    second_gray = cv2.cvtColor(second, cv2.COLOR_BGR2GRAY).astype(np.float32) / 255.0
    window = cv2.createHanningWindow(
        (first_gray.shape[1], first_gray.shape[0]), cv2.CV_32F
    )
    shift, _ = cv2.phaseCorrelate(first_gray, second_gray, window)
    return float(shift[0]), float(shift[1])


def nearest_reference_frame(
    frames: list[np.ndarray], frame_index: int, window: int = 4
) -> tuple[int, float]:
    if not frames:
        return frame_index, math.inf
    start = max(0, frame_index - window)
    end = min(len(frames), frame_index + window + 1)
    target = frames[min(frame_index, len(frames) - 1)]
    candidates = [
        (index, float(np.mean(np.abs(target.astype(np.int16) - frames[index].astype(np.int16)))))
        for index in range(start, end)
    ]
    return min(candidates, key=lambda item: item[1])


def analyze_hold_fidelity(
    reference: Clip,
    candidate: Clip,
    count: int,
    ref_hold_blur_threshold: float = 0.25,
    cand_jitter_blur_threshold: float = 0.50,
    subtitle_ignore_ratio: float = 0.1875,
    min_hold_run: int = 2,
) -> dict:
    """Detect unintended candidate motion/jitter on frames where the reference truly holds still.

    Distinguishes genuine static pauses (contiguous held runs >= `min_hold_run` or stepped-on-2s
    cadence) from isolated single-frame 24->30fps pulldown duplicates inside smooth pans.
    """
    if count < 2:
        return {
            "hold_frames_count": 0,
            "pulldown_frames_count": 0,
            "hold_violations_count": 0,
            "hold_blur_mae_max": 0.0,
            "hold_blur_mae_mean": 0.0,
            "hold_violations": [],
        }

    h = reference.frames[0].shape[0]
    crop_h = max(1, int(round(h * (1.0 - subtitle_ignore_ratio)))) if h >= 240 else h
    ref_prev = cv2.GaussianBlur(reference.frames[0][:crop_h].astype(np.float32), (0, 0), 2.0)
    cand_prev = cv2.GaussianBlur(candidate.frames[0][:crop_h].astype(np.float32), (0, 0), 2.0)

    ref_maes = [0.0]
    cand_maes = [0.0]
    for frame_index in range(1, count):
        ref_curr = cv2.GaussianBlur(
            reference.frames[frame_index][:crop_h].astype(np.float32), (0, 0), 2.0
        )
        cand_curr = cv2.GaussianBlur(
            candidate.frames[frame_index][:crop_h].astype(np.float32), (0, 0), 2.0
        )
        ref_maes.append(float(np.mean(np.abs(ref_curr - ref_prev))))
        cand_maes.append(float(np.mean(np.abs(cand_curr - cand_prev))))
        ref_prev = ref_curr
        cand_prev = cand_curr

    def _group_runs(indices: list[int]) -> list[tuple[int, int]]:
        if not indices:
            return []
        runs = []
        rs = re = indices[0]
        for idx in indices[1:]:
            if idx == re + 1:
                re = idx
            else:
                runs.append((rs, re))
                rs = re = idx
        runs.append((rs, re))
        return runs

    # Split at hard cuts (ref_mae >= 42.0, matching detect_shot_segments) so cadence is evaluated per shot
    cut_frames = [t for t in range(1, count) if ref_maes[t] >= 42.0]
    shot_starts = [0, *cut_frames]
    shot_ends = [c - 1 for c in cut_frames] + [count - 1]

    hold_frames: list[int] = []
    pulldown_frames: list[int] = []
    for s0, s1 in zip(shot_starts, shot_ends):
        if s1 <= s0:
            continue
        raw_holds = [t for t in range(s0 + 1, s1 + 1) if ref_maes[t] < ref_hold_blur_threshold]
        raw_hold_set = set(raw_holds)
        moves = [t for t in range(s0 + 1, s1 + 1) if t not in raw_hold_set]
        hold_runs = _group_runs(raw_holds)
        move_runs = _group_runs(moves)
        max_move_run = max((me - ms + 1 for ms, me in move_runs), default=0)
        single_move_frac = sum(1 for ms, me in move_runs if ms == me) / max(1, len(move_runs))
        dup_ratio = len(raw_holds) / max(1, s1 - s0)
        is_all_static = len(moves) == 0
        is_stepped_on_2s = bool(hold_runs) and (
            max_move_run <= 1 or (single_move_frac >= 0.70 and dup_ratio >= 0.35)
        )
        for rs, re in hold_runs:
            run_len = re - rs + 1
            if is_all_static or is_stepped_on_2s or run_len >= max(1, int(min_hold_run)):
                hold_frames.extend(range(rs, re + 1))
            else:
                pulldown_frames.extend(range(rs, re + 1))

    hold_cand_maes: list[float] = []
    violations: list[dict] = []
    for frame_index in hold_frames:
        ref_mae = ref_maes[frame_index]
        cand_mae = cand_maes[frame_index]
        hold_cand_maes.append(cand_mae)
        if cand_mae > cand_jitter_blur_threshold:
            violations.append(
                {
                    "frame": frame_index,
                    "ref_blur_mae": round(ref_mae, 4),
                    "cand_blur_mae": round(cand_mae, 4),
                }
            )

    violations.sort(key=lambda item: item["cand_blur_mae"], reverse=True)
    return {
        "hold_frames_count": len(hold_frames),
        "pulldown_frames_count": len(pulldown_frames),
        "hold_violations_count": len(violations),
        "hold_blur_mae_max": round(max(hold_cand_maes, default=0.0), 4),
        "hold_blur_mae_mean": round(
            float(np.mean(hold_cand_maes)) if hold_cand_maes else 0.0, 4
        ),
        "hold_violations": violations[:12],
    }


def motion_statistics(rows: list[dict]) -> dict:
    motion_rows = rows[1:]
    moving = [
        row
        for row in motion_rows
        if row["reference_motion_delta"] >= SIGNIFICANT_REFERENCE_MOTION
    ]
    reproduced = [
        row
        for row in moving
        if row["motion_delta"] >= REPRODUCED_CANDIDATE_MOTION
    ]
    suppressed = [row for row in moving if row not in reproduced]
    misses = sorted(
        suppressed,
        key=lambda row: row["reference_motion_delta"] - row["motion_delta"],
        reverse=True,
    )[:8]
    return {
        "reference_motion_frames": len(moving),
        "reproduced_motion_frames": len(reproduced),
        "suppressed_motion_frames": len(suppressed),
        "motion_frame_coverage": round(len(reproduced) / len(moving), 6)
        if moving
        else 1.0,
        "candidate_identical_frames": sum(
            row["motion_delta"] < REPRODUCED_CANDIDATE_MOTION
            for row in motion_rows
        ),
        "reference_identical_frames": sum(
            row["reference_motion_delta"] < REPRODUCED_CANDIDATE_MOTION
            for row in motion_rows
        ),
        "worst_motion_misses": [
            {
                "frame": row["frame"],
                "reference_delta": row["reference_motion_delta"],
                "candidate_delta": row["motion_delta"],
            }
            for row in misses
        ],
    }


def shot_motion_beats(rows: list[dict]) -> list[dict]:
    """Split the clip at hard cuts and compare motion amplitude inside each shot."""
    cut_candidates = sorted(
        (
            row
            for row in rows[1:]
            if row["reference_motion_delta"] >= SHOT_CUT_MOTION
        ),
        key=lambda row: row["reference_motion_delta"],
        reverse=True,
    )
    cuts: list[int] = []
    for row in cut_candidates:
        frame = row["frame"]
        if all(abs(frame - chosen) >= SHOT_CUT_SEPARATION for chosen in cuts):
            cuts.append(frame)
    cuts.sort()

    starts = [0, *cuts]
    ends = [cut - 1 for cut in cuts] + [rows[-1]["frame"]]
    beats: list[dict] = []
    for start, end in zip(starts, ends):
        moving = [
            row
            for row in rows
            if start < row["frame"] <= end
            and row["reference_motion_delta"] >= SIGNIFICANT_REFERENCE_MOTION
        ]
        reference = np.array(
            [row["reference_motion_delta"] for row in moving], dtype=np.float64
        )
        candidate = np.array(
            [row["motion_delta"] for row in moving], dtype=np.float64
        )
        reference_mean = float(reference.mean()) if reference.size else 0.0
        candidate_mean = float(candidate.mean()) if candidate.size else 0.0
        ratio = (
            candidate_mean / reference_mean
            if reference_mean > 0
            else None
        )
        correlation = None
        if reference.size >= 2 and candidate.size >= 2:
            if float(reference.std()) > 1e-12 and float(candidate.std()) > 1e-12:
                correlation = float(np.corrcoef(reference, candidate)[0, 1])
        beats.append(
            {
                "start": start,
                "end": end,
                "reference_moving_frames": int(reference.size),
                "reference_motion_mean": round(reference_mean, 6),
                "candidate_motion_mean": round(candidate_mean, 6),
                "motion_amplitude_ratio": round(ratio, 6) if ratio is not None else None,
                "motion_amplitude_correlation": (
                    round(correlation, 6) if correlation is not None else None
                ),
            }
        )
    return beats


def motion_beat_flags(beats: list[dict]) -> list[dict]:
    """Flag shots whose motion is present but does not match the reference beat."""
    flags: list[dict] = []
    for beat in beats:
        if beat["reference_moving_frames"] < 2:
            continue
        reasons: list[str] = []
        codes: list[str] = []
        ratio = beat["motion_amplitude_ratio"]
        if ratio is not None and ratio < MIN_MOTION_AMPLITUDE_RATIO:
            codes.append("amplitude-low")
            reasons.append(
                f"amplitude is below {MIN_MOTION_AMPLITUDE_RATIO:.2f}x "
                f"({ratio:.2f}x retained)"
            )
        elif ratio is not None and ratio > MAX_MOTION_AMPLITUDE_RATIO:
            codes.append("amplitude-high")
            reasons.append(
                f"amplitude is above {MAX_MOTION_AMPLITUDE_RATIO:.2f}x "
                f"({ratio:.2f}x retained)"
            )
        correlation = beat["motion_amplitude_correlation"]
        if (
            correlation is not None
            and correlation < MIN_MOTION_AMPLITUDE_CORRELATION
        ):
            codes.append("timing-low")
            reasons.append(
                f"timing correlation is below "
                f"{MIN_MOTION_AMPLITUDE_CORRELATION:.2f} ({correlation:.2f})"
            )
        if reasons:
            flags.append(
                {
                    "start": beat["start"],
                    "end": beat["end"],
                    "codes": codes,
                    "message": "; ".join(reasons),
                }
            )
    return flags


def summarize_motion_beats(
    motion_beats: list[dict],
    reference_motion_frames: int,
    motion_frame_coverage: float,
    mean_motion_vector_error: float,
) -> dict:
    """Summarize checked motion-beat failures and compute the motion-beat gate blocker."""
    checked_beats = [
        beat for beat in motion_beats if beat.get("reference_moving_frames", 0) >= 2
    ]
    beat_count = len(checked_beats)
    bad_timing_beats = 0
    bad_amp_beats = 0
    negative_corr_beats = 0
    failed_beats = 0
    beat_corrs: list[float] = []

    for beat in checked_beats:
        ratio = beat.get("motion_amplitude_ratio")
        corr = beat.get("motion_amplitude_correlation")
        if corr is not None:
            beat_corrs.append(float(corr))
            if corr < 0.0:
                negative_corr_beats += 1
        timing_bad = corr is not None and corr < MIN_MOTION_AMPLITUDE_CORRELATION
        if timing_bad:
            bad_timing_beats += 1
        if ratio is not None and (ratio < 0.70 or ratio > 2.20):
            bad_amp_beats += 1
        amp_fail = ratio is not None and (
            ratio < MIN_MOTION_AMPLITUDE_RATIO or ratio > MAX_MOTION_AMPLITUDE_RATIO
        )
        if timing_bad or amp_fail:
            failed_beats += 1

    beat_failure_rate = round(failed_beats / beat_count, 6) if beat_count else 0.0
    mean_beat_correlation = (
        round(float(np.mean(beat_corrs)), 6) if beat_corrs else None
    )
    motion_beats_blocker = (
        (
            beat_count >= 4
            and (
                beat_failure_rate > 0.50
                or negative_corr_beats >= max(3, beat_count // 3)
            )
        )
        or (
            reference_motion_frames >= 12
            and (motion_frame_coverage < 0.65 or mean_motion_vector_error > 8.0)
        )
    )
    return {
        "motion_beats_checked": beat_count,
        "bad_timing_beats": bad_timing_beats,
        "bad_amp_beats": bad_amp_beats,
        "negative_corr_beats": negative_corr_beats,
        "mean_beat_correlation": mean_beat_correlation,
        "beat_failure_rate": beat_failure_rate,
        "motion_beats_blocker": motion_beats_blocker,
    }


def _peak_tile_nonrigid_residual(
    frames: list[np.ndarray],
    shifts: list[tuple[float, float]],
    start: int,
    end: int,
    crop_h: int,
) -> float:
    """Measure non-background local element motion energy over a shot on a 3x2 grid after global camera warp."""
    if end - start < 4:
        return 0.0
    h, w = frames[0].shape[:2]
    row_h = max(1, crop_h // 2)
    col_w = max(1, w // 3)
    tile_means: list[float] = []
    # Mask 12px outer border after global warp to ignore border replication edges
    pad = min(12, max(2, min(crop_h, w) // 16))
    for f in range(start + 1, end + 1):
        prev = cv2.GaussianBlur(frames[f - 1][:crop_h], (3, 3), 0).astype(np.float32)
        curr = cv2.GaussianBlur(frames[f][:crop_h], (3, 3), 0).astype(np.float32)
        dx, dy = shifts[f]
        M = np.array([[1.0, 0.0, dx], [0.0, 1.0, dy]], dtype=np.float32)
        warped = cv2.warpAffine(prev, M, (w, crop_h), flags=cv2.INTER_LINEAR, borderMode=cv2.BORDER_REPLICATE)
        diff = np.mean(np.abs(curr - warped), axis=2) / 255.0
        for r in range(2):
            for c in range(3):
                y0 = max(pad, r * row_h)
                y1 = min(crop_h - pad, (r + 1) * row_h if r == 0 else crop_h)
                x0 = max(pad, c * col_w)
                x1 = min(w - pad, (c + 1) * col_w if c < 2 else w)
                if y1 > y0 and x1 > x0:
                    tile_means.append(float(np.mean(diff[y0:y1, x0:x1])))
    if not tile_means:
        return 0.0
    # Top quartile tile energy captures active localized FG elements without diluting across static BG tiles
    arr = np.sort(np.array(tile_means, dtype=np.float32))
    top_k = max(1, len(arr) // 4)
    return float(np.mean(arr[-top_k:]))


def analyze_element_motion_fidelity(
    reference: Clip,
    candidate: Clip,
    rows: list[dict],
    beats: list[dict],
    subtitle_ignore_ratio: float = 0.1875,
) -> dict:
    """Compare non-rigid interior element motion energy per shot after global camera shift compensation."""
    count = min(reference.decoded_frames, candidate.decoded_frames, len(rows))
    if count < 6 or not beats:
        return {
            "element_motion_beats_checked": 0,
            "mean_element_motion_ratio": None,
            "suppressed_element_beats": [],
        }
    h = reference.frames[0].shape[0]
    crop_h = max(1, int(round(h * (1.0 - subtitle_ignore_ratio)))) if h >= 240 else h
    ref_shifts = [(float(r["reference_shift_x"]), float(r["reference_shift_y"])) for r in rows[:count]]
    cand_shifts = [(float(r["candidate_shift_x"]), float(r["candidate_shift_y"])) for r in rows[:count]]

    ratios: list[float] = []
    suppressed: list[dict] = []
    checked = 0
    for beat in beats:
        s0, s1 = int(beat["start"]), min(count - 1, int(beat["end"]))
        if s1 - s0 < 6 or int(beat.get("reference_moving_frames", 0)) < 4:
            continue
        ref_e = _peak_tile_nonrigid_residual(reference.frames, ref_shifts, s0, s1, crop_h)
        if ref_e < 0.045:
            continue
        checked += 1
        cand_e = _peak_tile_nonrigid_residual(candidate.frames, cand_shifts, s0, s1, crop_h)
        ratio = cand_e / max(1e-4, ref_e)
        ratios.append(ratio)
        if ratio < 0.35:
            suppressed.append(
                {
                    "start": s0,
                    "end": s1,
                    "ref_element_energy": round(ref_e, 4),
                    "cand_element_energy": round(cand_e, 4),
                    "element_motion_ratio": round(ratio, 3),
                }
            )
    return {
        "element_motion_beats_checked": checked,
        "mean_element_motion_ratio": round(float(np.mean(ratios)), 3) if ratios else None,
        "suppressed_element_beats": suppressed,
    }


def analyze_temporal_smoothness(
    rows: list[dict],
    beats: list[dict] | None = None,
    px_scale: float = 1.0,
    min_flip_mag_px: float = 4.0,
    flip_cos_threshold: float = -0.5,
) -> dict:
    """Detect high-frequency direction reversals and 2nd-difference jerk spikes in moving shots."""
    empty = {
        "jitter_reversal_count": 0,
        "ref_reversal_count": 0,
        "mean_jerk_px": 0.0,
        "ref_mean_jerk_px": 0.0,
        "max_jerk_spike_px": 0.0,
        "excessive_jerk_shots": [],
        "reversal_spikes": [],
    }
    if len(rows) < 3:
        return empty
    if beats is None:
        beats = [{"start": int(rows[0]["frame"]), "end": int(rows[-1]["frame"])}]

    row_by_frame = {int(row["frame"]): row for row in rows}
    cand_jerks: list[float] = []
    ref_jerks: list[float] = []
    reversal_spikes: list[dict] = []
    excessive_jerk_shots: list[dict] = []
    total_excess_flips = 0
    total_ref_flips = 0
    max_jerk = 0.0

    def _count_flips(vecs: list[tuple[int, float, float]]) -> list[tuple[int, float, float, float]]:
        active = [
            (f, vx, vy, math.hypot(vx, vy))
            for f, vx, vy in vecs
            if math.hypot(vx, vy) >= min_flip_mag_px
        ]
        found: list[tuple[int, float, float, float]] = []
        for idx in range(1, len(active)):
            f0, vx0, vy0, m0 = active[idx - 1]
            f1, vx1, vy1, m1 = active[idx]
            if f1 - f0 > 2:
                continue
            cos_theta = (vx0 * vx1 + vy0 * vy1) / max(1e-9, m0 * m1)
            if cos_theta <= flip_cos_threshold:
                ang = math.degrees(math.acos(max(-1.0, min(1.0, cos_theta))))
                found.append((f1, round(ang, 1), round(m0, 2), round(m1, 2)))
        return found

    for beat in beats:
        start = int(beat["start"])
        end = int(beat["end"])
        interior = [row_by_frame[f] for f in range(start + 1, end + 1) if f in row_by_frame]
        if len(interior) < 2:
            continue

        c_vecs = [
            (int(r["frame"]), float(r["candidate_shift_x"]) * px_scale, float(r["candidate_shift_y"]) * px_scale)
            for r in interior
        ]
        r_vecs = [
            (int(r["frame"]), float(r["reference_shift_x"]) * px_scale, float(r["reference_shift_y"]) * px_scale)
            for r in interior
        ]

        shot_c_jerks = [
            math.hypot(c_vecs[i][1] - c_vecs[i - 1][1], c_vecs[i][2] - c_vecs[i - 1][2])
            for i in range(1, len(c_vecs))
        ]
        shot_r_jerks = [
            math.hypot(r_vecs[i][1] - r_vecs[i - 1][1], r_vecs[i][2] - r_vecs[i - 1][2])
            for i in range(1, len(r_vecs))
        ]
        cand_jerks.extend(shot_c_jerks)
        ref_jerks.extend(shot_r_jerks)
        if shot_c_jerks:
            max_jerk = max(max_jerk, max(shot_c_jerks))

        c_flips = _count_flips(c_vecs)
        r_flips = _count_flips(r_vecs)
        total_ref_flips += len(r_flips)
        excess = max(0, len(c_flips) - len(r_flips))
        if excess > 0:
            total_excess_flips += excess
            for f1, ang, m0, m1 in c_flips[: max(1, excess)]:
                reversal_spikes.append(
                    {
                        "shot_start": start,
                        "shot_end": end,
                        "frame": f1,
                        "angle_deg": ang,
                        "mag_prev_px": m0,
                        "mag_curr_px": m1,
                    }
                )

        c_mean = float(np.mean(shot_c_jerks)) if shot_c_jerks else 0.0
        r_mean = float(np.mean(shot_r_jerks)) if shot_r_jerks else 0.0
        if c_mean > max(6.0, r_mean * 1.8):
            excessive_jerk_shots.append(
                {
                    "shot_start": start,
                    "shot_end": end,
                    "cand_mean_jerk_px": round(c_mean, 3),
                    "ref_mean_jerk_px": round(r_mean, 3),
                }
            )

    reversal_spikes.sort(key=lambda item: max(item["mag_prev_px"], item["mag_curr_px"]), reverse=True)
    excessive_jerk_shots.sort(key=lambda item: item["cand_mean_jerk_px"], reverse=True)
    return {
        "jitter_reversal_count": total_excess_flips,
        "ref_reversal_count": total_ref_flips,
        "mean_jerk_px": round(float(np.mean(cand_jerks)) if cand_jerks else 0.0, 4),
        "ref_mean_jerk_px": round(float(np.mean(ref_jerks)) if ref_jerks else 0.0, 4),
        "max_jerk_spike_px": round(max_jerk, 4),
        "excessive_jerk_shots": excessive_jerk_shots[:8],
        "reversal_spikes": reversal_spikes[:12],
    }


def load_shot_spans(plan_path: Path | None, total_frames: int) -> list[dict] | None:
    """Load `S01..Sxx` shot frame spans from a deconstruction.json or stage1_plan.json file."""
    if plan_path is None or not plan_path.is_file():
        return None
    try:
        data = json.loads(plan_path.read_text(encoding="utf-8"))
    except Exception:
        return None
    raw_shots = data.get("shots") or []
    spans: list[dict] = []
    for idx, sh in enumerate(raw_shots):
        if isinstance(sh, dict):
            sf = int(sh.get("startFrame") if sh.get("startFrame") is not None else sh.get("start", 0))
            ef = int(sh.get("endFrameExclusive") if sh.get("endFrameExclusive") is not None else sh.get("end", total_frames))
            sid = str(sh.get("shotId") or sh.get("name") or f"S{idx + 1:02d}")
        elif isinstance(sh, (list, tuple)) and len(sh) >= 2:
            sf, ef = int(sh[0]), int(sh[1])
            sid = f"S{idx + 1:02d}"
        else:
            continue
        sf = max(0, min(total_frames, sf))
        ef = max(sf + 1, min(total_frames, ef))
        if sf < total_frames:
            spans.append({"shotId": sid, "startFrame": sf, "endFrameExclusive": ef})
    return spans or None


def _infer_shot_spans(rows: list[dict]) -> list[dict]:
    if not rows:
        return []
    cuts = [0]
    for i in range(1, len(rows)):
        if float(rows[i].get("reference_motion_delta") or 0.0) >= 0.20 and (i - cuts[-1]) >= 6:
            cuts.append(i)
    cuts.append(len(rows))
    return [
        {"shotId": f"S{idx + 1:02d}", "startFrame": cuts[idx], "endFrameExclusive": cuts[idx + 1]}
        for idx in range(len(cuts) - 1)
    ]


def analyze_per_shot_fidelity(
    reference: Clip,
    candidate: Clip,
    rows: list[dict],
    reference_palette: list[dict],
    shot_spans: list[dict] | None = None,
) -> dict:
    spans = shot_spans or _infer_shot_spans(rows)
    count = len(rows)
    per_shot: list[dict] = []
    flat_shots: list[str] = []
    crimson_shots: list[str] = []
    mismatch_shots: list[str] = []

    for sp in spans:
        sid = str(sp["shotId"])
        sf = max(0, int(sp["startFrame"]))
        ef = min(count, int(sp["endFrameExclusive"]))
        if ef <= sf:
            continue
        sub_rows = rows[sf:ef]
        mean_ssim = float(np.mean([r["ssim"] for r in sub_rows]))
        mean_edge = float(np.mean([r["edge_dice"] for r in sub_rows]))
        mean_hist = float(np.mean([r["histogram_correlation"] for r in sub_rows]))
        mean_red_iou = float(np.mean([r["red_geometry_iou"] for r in sub_rows]))

        ref_stds = [float(np.std(cv2.cvtColor(reference.frames[k], cv2.COLOR_BGR2GRAY))) for k in range(sf, ef)]
        cand_stds = [float(np.std(cv2.cvtColor(candidate.frames[k], cv2.COLOR_BGR2GRAY))) for k in range(sf, ef)]
        ref_luma_std = float(np.median(ref_stds)) if ref_stds else 0.0
        cand_luma_std = float(np.median(cand_stds)) if cand_stds else 0.0
        ref_red_pct = float(np.mean([reference_palette[k]["red_loose_percent"] for k in range(sf, ef)]))
        cand_red_pct = float(np.mean([r["red_loose_percent"] for r in sub_rows]))

        flags: list[str] = []
        if ref_luma_std >= 28.0 and cand_luma_std < max(10.0, ref_luma_std * 0.35):
            flags.append("flat_washed_out_shot")
            flat_shots.append(sid)
        if ref_red_pct >= 8.0 and cand_red_pct < max(1.5, ref_red_pct * 0.25):
            flags.append("missing_crimson_punch")
            crimson_shots.append(sid)
        if (ef - sf) >= 6 and (
            (mean_ssim < 0.25 and mean_edge < 0.22)
            or (mean_hist < 0.15 and mean_edge < 0.36)
            or mean_edge < 0.18
        ):
            flags.append("severe_visual_mismatch")
            mismatch_shots.append(sid)

        per_shot.append(
            {
                "shotId": sid,
                "startFrame": sf,
                "endFrameExclusive": ef,
                "mean_ssim": round(mean_ssim, 4),
                "mean_edge_dice": round(mean_edge, 4),
                "mean_histogram_correlation": round(mean_hist, 4),
                "mean_red_geometry_iou": round(mean_red_iou, 4),
                "ref_luma_std": round(ref_luma_std, 2),
                "cand_luma_std": round(cand_luma_std, 2),
                "ref_red_pct": round(ref_red_pct, 2),
                "cand_red_pct": round(cand_red_pct, 2),
                "flags": flags,
            }
        )

    return {
        "per_shot_fidelity": per_shot,
        "flat_washed_out_shots": flat_shots,
        "missing_crimson_shots": crimson_shots,
        "severe_mismatch_shots": mismatch_shots,
    }


def compare_clips(
    reference: Clip,
    candidate: Clip,
    shot_spans: list[dict] | None = None,
) -> tuple[list[dict], dict]:
    rows: list[dict] = []
    previous_candidate: np.ndarray | None = None
    previous_reference: np.ndarray | None = None
    reference_palette = [palette_metrics(frame) for frame in reference.frames]
    count = min(reference.decoded_frames, candidate.decoded_frames)
    for frame_index in range(count):
        reference_frame = reference.frames[frame_index]
        candidate_frame = candidate.frames[frame_index]
        palette = palette_metrics(candidate_frame)
        reference_colors = reference_palette[frame_index]
        best_index, best_mae = nearest_reference_frame(reference.frames, frame_index)
        reference_shift = phase_shift(previous_reference, reference_frame)
        candidate_shift = phase_shift(previous_candidate, candidate_frame)
        motion_vector_error = math.hypot(
            candidate_shift[0] - reference_shift[0],
            candidate_shift[1] - reference_shift[1],
        )
        row = {
            "candidate": candidate.label,
            "frame": frame_index,
            "ssim": round(structural_similarity(reference_frame, candidate_frame), 6),
            "mae": round(
                float(np.mean(np.abs(reference_frame.astype(np.int16) - candidate_frame.astype(np.int16))))
                / 255.0,
                6,
            ),
            "edge_dice": round(edge_similarity(reference_frame, candidate_frame), 6),
            "histogram_correlation": round(
                color_histogram_correlation(reference_frame, candidate_frame), 6
            ),
            "motion_delta": round(
                frame_difference(previous_candidate, candidate_frame) / 255.0, 6
            ),
            "reference_motion_delta": round(
                frame_difference(previous_reference, reference_frame) / 255.0, 6
            ),
            "reference_shift_x": round(reference_shift[0], 4),
            "reference_shift_y": round(reference_shift[1], 4),
            "candidate_shift_x": round(candidate_shift[0], 4),
            "candidate_shift_y": round(candidate_shift[1], 4),
            "motion_vector_error": round(motion_vector_error, 4),
            "nearest_reference_frame": best_index,
            "nearest_reference_mae": round(best_mae / 255.0, 6),
            "red_geometry_iou": round(
                geometry_iou(reference_colors["red_geometry"], palette["red_geometry"]), 6
            ),
            "white_geometry_iou": round(
                geometry_iou(reference_colors["white_geometry"], palette["white_geometry"]), 6
            ),
            "red_delta": round(
                palette["red_loose_percent"] - reference_colors["red_loose_percent"], 3
            ),
            "white_delta": round(
                palette["white_percent"] - reference_colors["white_percent"], 3
            ),
            "black_delta": round(
                palette["black_percent"] - reference_colors["black_percent"], 3
            ),
            **{key: palette[key] for key in (
                "red_percent",
                "red_loose_percent",
                "white_percent",
                "black_percent",
                "mean_gray",
            )},
            "candidate_red_mean_rgb": palette.get("red_mean_rgb"),
            "reference_red_mean_rgb": reference_colors.get("red_mean_rgb"),
        }
        rows.append(row)
        previous_candidate = candidate_frame
        previous_reference = reference_frame

    if rows:
        ssim_values = [row["ssim"] for row in rows]
        edge_values = [row["edge_dice"] for row in rows]
        histogram_values = [row["histogram_correlation"] for row in rows]
        geometry_values = [row["red_geometry_iou"] for row in rows]
        motion_errors = [row["motion_vector_error"] for row in rows]
        color_delta = [
            abs(row["red_delta"]) + abs(row["white_delta"]) + abs(row["black_delta"])
            for row in rows
        ]
        alignment = (
            0.45 * float(np.mean(ssim_values))
            + 0.20 * float(np.mean(edge_values))
            + 0.15 * max(0.0, float(np.mean(histogram_values)))
            + 0.10 * float(np.mean(geometry_values))
            + 0.10 * max(0.0, 1.0 - float(np.mean(color_delta)) / 60.0)
        )
        worst_frames = sorted(rows, key=lambda row: (row["ssim"], row["edge_dice"]))[:8]
        motion_peaks = sorted(
            rows, key=lambda row: row["reference_motion_delta"], reverse=True
        )[:8]
        motion = motion_statistics(rows)
        motion_beats = shot_motion_beats(rows)
        beat_flags = motion_beat_flags(motion_beats)
        mean_mve = round(float(np.mean(motion_errors)), 6)
        beat_gate_metrics = summarize_motion_beats(
            motion_beats,
            motion["reference_motion_frames"],
            motion["motion_frame_coverage"],
            mean_mve,
        )
        hold_metrics = analyze_hold_fidelity(reference, candidate, count)
        frame_w = max(1, int(reference.frames[0].shape[1]))
        px_scale = max(1.0, float(reference.width) / float(frame_w))
        smooth_metrics = analyze_temporal_smoothness(rows, beats=motion_beats, px_scale=px_scale)
        element_metrics = analyze_element_motion_fidelity(reference, candidate, rows, motion_beats)
        per_shot_metrics = analyze_per_shot_fidelity(reference, candidate, rows, reference_palette, shot_spans=shot_spans)
        summary = {
            "label": candidate.label,
            "alignment_score": round(alignment, 6),
            "mean_ssim": round(float(np.mean(ssim_values)), 6),
            "median_ssim": round(float(np.median(ssim_values)), 6),
            "min_ssim": round(float(np.min(ssim_values)), 6),
            "frames_below_0_45_ssim": sum(value < 0.45 for value in ssim_values),
            "mean_edge_dice": round(float(np.mean(edge_values)), 6),
            "median_edge_dice": round(float(np.median(edge_values)), 6),
            "mean_histogram_correlation": round(float(np.mean(histogram_values)), 6),
            "mean_red_geometry_iou": round(float(np.mean(geometry_values)), 6),
            "mean_motion_vector_error": mean_mve,
            "mean_coverage_delta_points": round(float(np.mean(color_delta)), 6),
            "worst_frames": [
                {"frame": row["frame"], "ssim": row["ssim"], "edge_dice": row["edge_dice"]}
                for row in worst_frames
            ],
            "motion_peaks": [
                {
                    "frame": row["frame"],
                    "reference_delta": row["reference_motion_delta"],
                    "candidate_delta": row["motion_delta"],
                }
                for row in motion_peaks
            ],
            **motion,
            **beat_gate_metrics,
            **hold_metrics,
            **smooth_metrics,
            **element_metrics,
            **per_shot_metrics,
            "motion_beats": motion_beats,
            "motion_beat_flags": beat_flags,
            "automated_flags": [],
        }
        if summary["mean_ssim"] < 0.55:
            summary["automated_flags"].append("mean SSIM is below 0.55")
        if summary["mean_edge_dice"] < 0.35:
            summary["automated_flags"].append("edge overlap is below 0.35")
        if summary["frames_below_0_45_ssim"] > max(2, math.ceil(count * 0.15)):
            summary["automated_flags"].append("too many frames have SSIM below 0.45")
        if summary["mean_red_geometry_iou"] < 0.45:
            summary["automated_flags"].append("red-mask geometry overlap is below 0.45")
        if summary["mean_motion_vector_error"] > 8.0:
            summary["automated_flags"].append("camera-motion vector error exceeds 8 pixels")
        if (
            summary["reference_motion_frames"] >= 3
            and summary["motion_frame_coverage"] < 0.65
        ):
            summary["automated_flags"].append(
                "candidate suppresses reference motion: "
                f"{summary['reproduced_motion_frames']} of "
                f"{summary['reference_motion_frames']} moving frames reproduced"
            )
        static_excess = (
            summary["candidate_identical_frames"]
            - summary["reference_identical_frames"]
        )
        if static_excess > max(10, math.ceil(count * 0.15)):
            summary["automated_flags"].append(
                f"candidate has {static_excess} more static frame changes than the reference"
            )
        for flag in beat_flags:
            summary["automated_flags"].append(
                f"motion beat f{flag['start']:03d}-f{flag['end']:03d}: "
                f"{flag['message']}"
            )
        if hold_metrics["hold_violations_count"] > 0:
            summary["automated_flags"].append(
                f"hold-frame jitter on {hold_metrics['hold_violations_count']} of "
                f"{hold_metrics['hold_frames_count']} held frames "
                f"(max blur MAE {hold_metrics['hold_blur_mae_max']:.3f} > 0.50)"
            )
        max_spike_mag = max(
            (max(sp["mag_prev_px"], sp["mag_curr_px"]) for sp in smooth_metrics["reversal_spikes"]),
            default=0.0,
        )
        if smooth_metrics["jitter_reversal_count"] >= 2 or (
            smooth_metrics["jitter_reversal_count"] >= 1 and max_spike_mag >= 12.0
        ):
            summary["automated_flags"].append(
                f"temporal jitter/direction reversals on {smooth_metrics['jitter_reversal_count']} step pairs "
                f"(mean jerk {smooth_metrics['mean_jerk_px']:.2f} vs ref {smooth_metrics['ref_mean_jerk_px']:.2f} px)"
            )
        if smooth_metrics["excessive_jerk_shots"]:
            summary["automated_flags"].append(
                f"excessive motion jerk on {len(smooth_metrics['excessive_jerk_shots'])} shot(s) "
                f"(mean {smooth_metrics['mean_jerk_px']:.2f} vs ref {smooth_metrics['ref_mean_jerk_px']:.2f} px)"
            )
        checked_eb = element_metrics.get("element_motion_beats_checked", 0)
        sup_eb = element_metrics.get("suppressed_element_beats", [])
        elem_suppressed_blocker = checked_eb >= 3 and len(sup_eb) >= max(2, (checked_eb + 2) // 3)
        if elem_suppressed_blocker:
            spans = ", ".join(f"f{b['start']:03d}-f{b['end']:03d} ({b['element_motion_ratio']:.2f}x)" for b in sup_eb[:4])
            summary["automated_flags"].append(
                f"suppressed non-rigid element motion on {len(sup_eb)} of {checked_eb} active beats: {spans}"
            )
        flat_shots = per_shot_metrics["flat_washed_out_shots"]
        crimson_shots = per_shot_metrics["missing_crimson_shots"]
        mismatch_shots = per_shot_metrics["severe_mismatch_shots"]
        motion_beats_blocker = bool(beat_gate_metrics["motion_beats_blocker"])
        if motion_beats_blocker:
            summary["automated_flags"].append(
                f"motion beats blocker: failure rate {beat_gate_metrics['beat_failure_rate']:.1%} "
                f"across {beat_gate_metrics['motion_beats_checked']} beats "
                f"(negative corr {beat_gate_metrics['negative_corr_beats']}, "
                f"coverage {summary['motion_frame_coverage']:.1%} across {summary['reference_motion_frames']} moving frames, "
                f"mean MVE {summary['mean_motion_vector_error']:.2f} px)"
            )
        if flat_shots:
            summary["automated_flags"].append(f"flat washed-out contrast on shots: {', '.join(flat_shots)}")
        if crimson_shots:
            summary["automated_flags"].append(f"missing crimson palette punch on shots: {', '.join(crimson_shots)}")
        if mismatch_shots:
            summary["automated_flags"].append(f"severe visual mismatch on shots: {', '.join(mismatch_shots)}")
        shot_count = max(1, len(per_shot_metrics["per_shot_fidelity"]))
        summary["visual_gate_pass"] = (
            not flat_shots
            and not crimson_shots
            and len(mismatch_shots) <= max(0, shot_count // 10)
            and hold_metrics["hold_violations_count"] == 0
            and smooth_metrics["jitter_reversal_count"] == 0
            and not smooth_metrics["excessive_jerk_shots"]
            and not elem_suppressed_blocker
            and not motion_beats_blocker
        )
        return rows, summary
    return rows, {
        "label": candidate.label,
        "alignment_score": 0,
        "automated_flags": ["no overlapping decodable frames"],
    }


def load_font(size: int = 16):
    for path in (
        Path("C:/Windows/Fonts/arial.ttf"),
        Path("C:/Windows/Fonts/segoeui.ttf"),
    ):
        if path.is_file():
            return ImageFont.truetype(str(path), size)
    return ImageFont.load_default()


def pil_from_bgr(frame: np.ndarray) -> Image.Image:
    return Image.fromarray(cv2.cvtColor(frame, cv2.COLOR_BGR2RGB))


def fit_image(frame: np.ndarray, size: tuple[int, int]) -> Image.Image:
    return ImageOps.contain(pil_from_bgr(frame), size, Image.Resampling.LANCZOS)


def comparison_image(
    reference_frame: np.ndarray,
    candidates: Iterable[tuple[Clip, np.ndarray]],
    frame_index: int,
) -> Image.Image:
    items = list(candidates)
    card_size = (THUMBNAIL_SIZE[0], THUMBNAIL_SIZE[1])
    margin = 12
    label_height = 28
    columns = 1 + len(items) * 2
    width = margin + columns * (card_size[0] + margin)
    height = label_height + card_size[1] + 2 * margin
    canvas = Image.new("RGB", (width, height), "#18191b")
    draw = ImageDraw.Draw(canvas)
    font = load_font(17)
    small_font = load_font(14)

    def paste(frame: np.ndarray, column: int, label: str) -> None:
        x = margin + column * (card_size[0] + margin)
        y = label_height + margin
        canvas.paste(fit_image(frame, card_size), (x, y))
        draw.text((x, 7), label, font=font, fill="white")

    paste(reference_frame, 0, f"Reference f{frame_index:03d}")
    for index, (clip, frame) in enumerate(items, start=1):
        paste(frame, index * 2 - 1, f"{clip.label} f{frame_index:03d}")
        difference = cv2.absdiff(reference_frame, frame)
        amplified = np.clip(difference.astype(np.float32) * 3.0, 0, 255).astype(np.uint8)
        color = cv2.applyColorMap(cv2.cvtColor(amplified, cv2.COLOR_BGR2GRAY), cv2.COLORMAP_TURBO)
        paste(color, index * 2, f"Difference x3")
        draw.text(
            (margin + (index * 2) * (card_size[0] + margin), height - 22),
            "Brighter/redder means a larger mismatch.",
            font=small_font,
            fill="#c9c9c9",
        )
    return canvas


def contact_sheet(clip: Clip, output_path: Path, columns: int = 8) -> None:
    if not clip.frames:
        return
    margin = 8
    label_height = 28
    rows = math.ceil(len(clip.frames) / columns)
    cell_width, cell_height = SHEET_THUMBNAIL_SIZE
    canvas = Image.new(
        "RGB",
        (margin + columns * (cell_width + margin), label_height + rows * (cell_height + margin)),
        "#18191b",
    )
    draw = ImageDraw.Draw(canvas)
    font = load_font(14)
    draw.text((margin, 6), f"{clip.label} — {len(clip.frames)} frames", font=font, fill="white")
    for frame_index, frame in enumerate(clip.frames):
        row, column = divmod(frame_index, columns)
        x = margin + column * (cell_width + margin)
        y = label_height + row * (cell_height + margin)
        canvas.paste(fit_image(frame, SHEET_THUMBNAIL_SIZE), (x, y))
        draw.text((x + 3, y + 3), f"{frame_index:03d}", font=font, fill="yellow")
    output_path.parent.mkdir(parents=True, exist_ok=True)
    canvas.save(output_path)


def strip_sheet(
    reference: Clip, candidate: Clip, output_path: Path, start: int, end: int
) -> None:
    start = max(0, start)
    end = min(end, reference.decoded_frames, candidate.decoded_frames)
    if start >= end:
        return
    count = end - start
    margin = 6
    label_height = 30
    card_size = SHEET_THUMBNAIL_SIZE
    canvas = Image.new(
        "RGB",
        (margin + count * (card_size[0] + margin), label_height + 2 * (card_size[1] + margin)),
        "#18191b",
    )
    draw = ImageDraw.Draw(canvas)
    font = load_font(14)
    for offset, frame_index in enumerate(range(start, end)):
        x = margin + offset * (card_size[0] + margin)
        canvas.paste(fit_image(reference.frames[frame_index], card_size), (x, label_height))
        canvas.paste(
            fit_image(candidate.frames[frame_index], card_size),
            (x, label_height + card_size[1] + margin),
        )
        draw.text((x, 5), f"f{frame_index:03d} R / {candidate.label}", font=font, fill="white")
    output_path.parent.mkdir(parents=True, exist_ok=True)
    canvas.save(output_path)


def technical_record(clip: Clip, reference: Clip | None = None) -> dict:
    record = {
        "label": clip.label,
        "path": str(clip.path),
        "width": clip.width,
        "height": clip.height,
        "fps": round(clip.fps, 6),
        "reported_frames": clip.reported_frames,
        "decoded_frames": clip.decoded_frames,
    }
    if reference is not None:
        record["checks"] = {
            "same_dimensions": [clip.width, clip.height] == [reference.width, reference.height],
            "same_frame_rate": abs(clip.fps - reference.fps) < 0.01,
            "same_frame_count": clip.decoded_frames == reference.decoded_frames,
        }
        record["technical_pass"] = all(record["checks"].values())
    return record


def write_csv(path: Path, rows: list[dict]) -> None:
    if not rows:
        return
    path.parent.mkdir(parents=True, exist_ok=True)
    with path.open("w", newline="", encoding="utf-8") as handle:
        writer = csv.DictWriter(handle, fieldnames=list(rows[0]))
        writer.writeheader()
        writer.writerows(rows)


def format_motion_beat(beat: dict) -> str:
    ratio = beat["motion_amplitude_ratio"]
    correlation = beat["motion_amplitude_correlation"]
    ratio_text = f"{ratio:.2f}x" if ratio is not None else "n/a"
    correlation_text = f"{correlation:.2f}" if correlation is not None else "n/a"
    return (
        f"f{beat['start']:03d}-f{beat['end']:03d} "
        f"(ratio {ratio_text}, correlation {correlation_text})"
    )


def render_report(
    output_dir: Path,
    reference: Clip,
    candidates: list[Clip],
    summaries: list[dict],
) -> None:
    lines = [
        "# Shot fidelity report",
        "",
        "This is frame-alignment evidence. It does not replace whole-clip visual review.",
        "",
        "## Technical",
        "",
        f"- Reference: {reference.width}x{reference.height}, {reference.fps:g} fps, "
        f"{reference.decoded_frames} decoded frames.",
    ]
    for clip, summary in zip(candidates, summaries, strict=True):
        checks = technical_record(clip, reference)["checks"]
        lines.append(
            f"- {clip.label}: {clip.width}x{clip.height}, {clip.fps:g} fps, "
            f"{clip.decoded_frames} decoded frames; "
            f"dimensions={checks['same_dimensions']}, frame_rate={checks['same_frame_rate']}, "
            f"frame_count={checks['same_frame_count']}."
        )
    lines.extend(
        [
            "",
            "## Alignment measurements",
            "",
            "| Candidate | Alignment | Mean SSIM | Min SSIM | Edge Dice | Histogram | Red bbox IoU | Coverage delta |",
            "| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |",
        ]
    )
    for summary in summaries:
        lines.append(
            "| {label} | {alignment_score:.3f} | {mean_ssim:.3f} | {min_ssim:.3f} | "
            "{mean_edge_dice:.3f} | {mean_histogram_correlation:.3f} | "
            "{mean_red_geometry_iou:.3f} | {mean_coverage_delta_points:.2f} pts |".format(
                **summary
            )
        )
    for summary in summaries:
        lines.extend(
            [
                "",
                f"### {summary['label']}",
                "",
                f"- Automated flags: {', '.join(summary['automated_flags']) or 'none'}.",
                f"- Mean per-frame camera-shift error: {summary['mean_motion_vector_error']:.4f} px.",
                "- Worst frames: "
                + ", ".join(
                    f"f{item['frame']:03d} (SSIM {item['ssim']:.3f}, edge {item['edge_dice']:.3f})"
                    for item in summary["worst_frames"]
                ),
                "- Reference motion peaks: "
                + ", ".join(
                    f"f{item['frame']:03d} ({item['reference_delta']:.3f})"
                    for item in summary["motion_peaks"]
                ),
                f"- Motion-frame coverage: {summary['reproduced_motion_frames']}/"
                f"{summary['reference_motion_frames']} "
                f"({summary['motion_frame_coverage']:.1%}); "
                f"{summary['suppressed_motion_frames']} reference-moving frames suppressed.",
                "- Motion beats: "
                + (
                    ", ".join(
                        format_motion_beat(beat)
                        for beat in summary["motion_beats"]
                        if beat["reference_moving_frames"] >= 2
                    )
                    or "none"
                ),
                "- Motion-beat flags: "
                + (
                    "; ".join(
                        f"f{flag['start']:03d}-f{flag['end']:03d}: {flag['message']}"
                        for flag in summary["motion_beat_flags"]
                    )
                    or "none"
                ),
                "- Motion-beat summary: "
                + f"failure rate {summary.get('beat_failure_rate', 0.0):.1%}, "
                + f"negative corr {summary.get('negative_corr_beats', 0)}, "
                + (
                    f"mean corr {summary['mean_beat_correlation']:.3f}, "
                    if summary.get("mean_beat_correlation") is not None
                    else "mean corr n/a, "
                )
                + f"motion_beats_blocker={'YES' if summary.get('motion_beats_blocker') else 'no'}.",
                "- Worst suppressed motion: "
                + (
                    ", ".join(
                        f"f{item['frame']:03d} "
                        f"(reference {item['reference_delta']:.3f}, "
                        f"candidate {item['candidate_delta']:.3f})"
                        for item in summary["worst_motion_misses"]
                    )
                    or "none"
                ),
                "- Hold-frame stillness: "
                + f"{summary.get('hold_violations_count', 0)} violations across "
                + f"{summary.get('hold_frames_count', 0)} held frames "
                + f"(max blur MAE {summary.get('hold_blur_mae_max', 0.0):.3f})"
                + (
                    "; worst: "
                    + ", ".join(
                        f"f{item['frame']:03d} ({item['cand_blur_mae']:.2f})"
                        for item in summary.get("hold_violations", [])[:5]
                    )
                    if summary.get("hold_violations")
                    else ""
                )
                + ".",
                "- Temporal smoothness & jitter: "
                + f"{summary.get('jitter_reversal_count', 0)} excess direction reversals; "
                + f"mean jerk {summary.get('mean_jerk_px', 0.0):.2f} px "
                + f"(ref {summary.get('ref_mean_jerk_px', 0.0):.2f} px, max spike {summary.get('max_jerk_spike_px', 0.0):.2f} px)"
                + (
                    "; worst reversals: "
                    + ", ".join(
                        f"f{sp['frame']:03d} ({sp['angle_deg']:.0f}deg, {sp['mag_prev_px']:.1f}<->{sp['mag_curr_px']:.1f}px)"
                        for sp in summary.get("reversal_spikes", [])[:4]
                    )
                    if summary.get("reversal_spikes")
                    else ""
                )
                + ".",
                "- Element non-rigid motion fidelity: "
                + (
                    f"mean ratio {summary['mean_element_motion_ratio']:.2f}x across {summary.get('element_motion_beats_checked', 0)} active beats"
                    if summary.get("mean_element_motion_ratio") is not None
                    else "n/a"
                )
                + (
                    "; suppressed: "
                    + ", ".join(
                        f"f{b['start']:03d}-f{b['end']:03d} ({b['element_motion_ratio']:.2f}x)"
                        for b in summary.get("suppressed_element_beats", [])[:5]
                    )
                    if summary.get("suppressed_element_beats")
                    else ""
                )
                + ".",
                f"- Visual quality gate: {'PASS' if summary.get('visual_gate_pass') else 'FAIL'}"
                + (
                    f" (flat_washed_out={summary.get('flat_washed_out_shots')}, "
                    f"missing_crimson={summary.get('missing_crimson_shots')}, "
                    f"severe_mismatch={summary.get('severe_mismatch_shots')}, "
                    f"motion_beats_blocker={summary.get('motion_beats_blocker')})."
                    if not summary.get("visual_gate_pass")
                    else "."
                ),
            ]
        )
        per_shot_list = summary.get("per_shot_fidelity") or []
        if per_shot_list:
            lines.extend(
                [
                    "",
                    "#### Per-shot fidelity",
                    "",
                    "| Shot | Frames | SSIM | Edge | Hist | Red% (cand/ref) | LumaStd (cand/ref) | Flags |",
                    "| --- | --- | ---: | ---: | ---: | --- | --- | --- |",
                ]
            )
            for ps in per_shot_list:
                flags_txt = ", ".join(ps.get("flags") or []) or "ok"
                lines.append(
                    f"| {ps['shotId']} | f{ps['startFrame']:03d}-f{ps['endFrameExclusive'] - 1:03d} | "
                    f"{ps['mean_ssim']:.3f} | {ps['mean_edge_dice']:.3f} | {ps['mean_histogram_correlation']:.3f} | "
                    f"{ps['cand_red_pct']:.1f}/{ps['ref_red_pct']:.1f} | {ps['cand_luma_std']:.1f}/{ps['ref_luma_std']:.1f} | {flags_txt} |"
                )
    lines.extend(
        [
            "",
            "## Review requirements",
            "",
            "- Inspect the full contact sheets, transition strips, and worst-frame comparisons.",
            "- Treat a technical pass as separate from visual approval.",
            "- A visible mismatch in subject identity, silhouette geometry, motion beat, typography, "
            "or palette is a blocker unless the creative owner explicitly accepts it.",
            "- Cite frame numbers and the observable symptom in the final decision.",
            "",
            f"Machine-readable metrics: `{output_dir / 'metrics.csv'}`",
            f"Technical report: `{output_dir / 'summary.json'}`",
        ]
    )
    (output_dir / "review.md").write_text("\n".join(lines) + "\n", encoding="utf-8")


def main() -> int:
    parser = argparse.ArgumentParser(
        description="Extract and compare reference/candidate videos for shot review."
    )
    parser.add_argument("--reference", required=True, type=Path)
    parser.add_argument(
        "--candidate",
        required=True,
        action="append",
        type=parse_candidate,
        metavar="[LABEL=]VIDEO",
    )
    parser.add_argument("--output", required=True, type=Path)
    parser.add_argument(
        "--plan",
        type=Path,
        default=None,
        help="Optional deconstruction.json or stage1_plan.json for exact per-shot boundaries.",
    )
    parser.add_argument(
        "--anchors",
        type=parse_anchors,
        help="Comma-separated frame numbers for full-size side-by-side comparisons.",
    )
    parser.add_argument(
        "--strip-size",
        type=int,
        default=8,
        help="Number of frames per transition strip (default: 8).",
    )
    parser.add_argument(
        "--clean",
        action="store_true",
        help="Replace an existing output directory after validating it has a report.",
    )
    parser.add_argument("--reference-clock", action="store_true",
                        help="Compare equal-duration constant-rate clips at reference timestamps.")
    parser.add_argument("--no-frame-dump", action="store_true", help="Skip lossless per-frame PNG copies.")
    parser.add_argument("--regions", type=json.loads, help="Color centroid regions as a JSON array.")
    args = parser.parse_args()
    if args.regions is not None and not args.reference_clock:
        parser.error("--regions requires --reference-clock")

    output_dir = args.output.resolve()
    if output_dir.exists():
        if not args.clean:
            parser.error(f"output already exists; pass --clean to replace it: {output_dir}")
        if output_dir == Path(output_dir.anchor):
            parser.error("refusing to clean a filesystem root")
        shutil.rmtree(output_dir)
    output_dir.mkdir(parents=True, exist_ok=False)

    reference = decode_clip(args.reference.resolve(), "reference", None if args.no_frame_dump else output_dir / "frames/reference")
    candidates = [
        decode_clip(path.resolve(), label, None if args.no_frame_dump else output_dir / "frames" / label)
        for label, path in args.candidate
    ]
    originals = candidates
    if args.reference_clock:
        candidates = [on_reference_clock(c, reference) for c in originals]
    if args.regions is not None:
        region_data = measure_regions([reference, *candidates], args.regions)
        (output_dir / "regions.json").write_text(json.dumps(region_data, ensure_ascii=False), encoding="utf8")
    labels = [clip.label for clip in candidates]
    if len(labels) != len(set(labels)):
        parser.error("candidate labels must be unique")

    plan_path = args.plan
    if plan_path is None and not args.reference_clock:
        ref_dir = args.reference.resolve().parent
        for cand_p in (ref_dir / "decon" / "deconstruction.json", ref_dir / "decon" / "stage1_plan.json"):
            if cand_p.is_file():
                plan_path = cand_p
                break
    shot_spans = load_shot_spans(plan_path, reference.decoded_frames)

    if args.reference_clock and plan_path is not None:
        cursor = 0
        for span in shot_spans or []:
            if span["startFrame"] != cursor:
                raise ValueError("Shot plan has a gap or overlap.")
            cursor = span["endFrameExclusive"]
        if cursor != reference.decoded_frames:
            raise ValueError("Shot plan must cover the reference timeline.")
    all_rows: list[dict] = []
    summaries: list[dict] = []
    for clip in candidates:
        rows, summary = compare_clips(reference, clip, shot_spans=shot_spans)
        all_rows.extend(rows)
        summaries.append(summary)

    anchors = args.anchors
    if anchors is None:
        if reference.decoded_frames <= 16:
            anchors = list(range(reference.decoded_frames))
        else:
            anchors = sorted(
                {
                    round(index * (reference.decoded_frames - 1) / 15)
                    for index in range(16)
                }
            )
    if args.reference_clock and any(frame >= reference.decoded_frames for frame in anchors):
        raise ValueError("Anchor outside the reference timeline.")
    anchors = [frame for frame in anchors if 0 <= frame < reference.decoded_frames]

    strip_size = max(2, args.strip_size)
    for start in range(0, reference.decoded_frames, strip_size):
        end = min(start + strip_size, reference.decoded_frames)
        for clip in candidates:
            strip_sheet(
                reference,
                clip,
                output_dir / "strips" / f"{clip.label}-{start:03d}-{end - 1:03d}.png",
                start,
                end,
            )

    (output_dir / "compare").mkdir(parents=True, exist_ok=True)
    for frame_index in anchors:
        available = [
            (clip, clip.frames[frame_index])
            for clip in candidates
            if frame_index < clip.decoded_frames
        ]
        if available:
            comparison_image(
                reference.frames[frame_index],
                available,
                frame_index,
            ).save(output_dir / "compare" / f"f{frame_index:03d}.png")
    for clip in [reference, *candidates]:
        contact_sheet(clip, output_dir / "contact" / f"{clip.label}.png")

    write_csv(output_dir / "metrics.csv", all_rows)
    summary = {
        "report_version": REPORT_VERSION,
        "clock": "reference" if args.reference_clock else "frame-index",
        "reference": technical_record(reference),
        "candidates": [
            {**technical_record(clip, reference), **alignment}
            for clip, alignment in zip(originals, summaries, strict=True)
        ],
        "anchors": anchors,
        "note": "Alignment metrics are evidence. Whole-clip visual review is still required.",
    }
    (output_dir / "summary.json").write_text(
        json.dumps(summary, indent=2, ensure_ascii=False) + "\n",
        encoding="utf-8",
    )
    render_report(output_dir, reference, originals, summaries)
    if args.reference_clock:
        with (output_dir / "review.md").open("a", encoding="utf-8") as report:
            report.write("\nAll measurements and comparison sheets use nearest frames on the reference clock. Technical checks describe the original files.\n")
    print(output_dir / "review.md")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
