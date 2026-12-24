#!/usr/bin/env python3
"""Deconstruct any reference video into cuts, camera motion curves, palette, audio beat map, and visual contact boards."""

from __future__ import annotations

import argparse
import json
import math
import subprocess
import sys
from pathlib import Path
from typing import Any

import cv2
import numpy as np
from PIL import Image, ImageDraw, ImageFont

TOOLS_DIR = Path(__file__).resolve().parent
if str(TOOLS_DIR) not in sys.path:
    sys.path.insert(0, str(TOOLS_DIR))

import motion_retarget as mr
import seedream_assets as sa


def find_ffmpeg() -> str:
    candidates = [
        Path.home() / ".vcut" / "bin" / "ffmpeg.exe",
        Path.home() / Path(r"AppData\Local\Programs\Python\Python313\Lib\site-packages\imageio_ffmpeg\binaries\ffmpeg-win-x86_64-v7.1.exe"),
    ]
    for path in candidates:
        if path.is_file():
            return str(path)
    try:
        import imageio_ffmpeg  # type: ignore
        return imageio_ffmpeg.get_ffmpeg_exe()
    except Exception:
        return "ffmpeg"


def extract_audio_and_beats(video_path: Path, out_dir: Path, fps: float, total_frames: int) -> dict[str, Any]:
    ffmpeg = find_ffmpeg()
    wav_path = out_dir / "bgm.wav"
    cmd = [
        ffmpeg, "-y", "-i", str(video_path),
        "-vn", "-acodec", "pcm_s16le", "-ar", "48000", "-ac", "2", str(wav_path),
    ]
    proc = subprocess.run(cmd, capture_output=True, text=True)
    if proc.returncode != 0 or not wav_path.is_file():
        return {"hasAudio": False, "error": proc.stderr[-500:]}

    import wave
    with wave.open(str(wav_path), "rb") as wf:
        sr = wf.getframerate()
        n_ch = wf.getnchannels()
        n_samples = wf.getnframes()
        raw = np.frombuffer(wf.readframes(n_samples), dtype=np.int16).astype(np.float32)
    if n_ch > 1:
        mono = raw.reshape(-1, n_ch).mean(axis=1)
    else:
        mono = raw
    mono = mono / (np.max(np.abs(mono)) + 1e-6)

    samples_per_frame = sr / fps
    rms_per_frame = []
    flux_per_frame = []
    prev_mag = None
    win = np.hanning(max(256, int(samples_per_frame * 2)))
    for f_idx in range(total_frames):
        s0 = max(0, int(round(f_idx * samples_per_frame)))
        s1 = min(len(mono), s0 + len(win))
        chunk = np.zeros(len(win), dtype=np.float32)
        chunk[: max(0, s1 - s0)] = mono[s0:s1]
        rms_per_frame.append(float(np.sqrt(np.mean(chunk * chunk))))
        spec = np.abs(np.fft.rfft(chunk * win))
        if prev_mag is None:
            flux_per_frame.append(0.0)
        else:
            flux_per_frame.append(float(np.sum(np.maximum(0.0, spec - prev_mag))))
        prev_mag = spec

    flux = np.array(flux_per_frame, dtype=np.float32)
    thresh = float(np.mean(flux) + 1.15 * np.std(flux))
    onset_frames = []
    for i in range(1, len(flux) - 1):
        if flux[i] > thresh and flux[i] >= flux[i - 1] and flux[i] > flux[i + 1]:
            if not onset_frames or i - onset_frames[-1] >= max(3, int(round(fps * 0.14))):
                onset_frames.append(int(i))

    return {
        "hasAudio": True,
        "wavPath": str(wav_path),
        "sampleRate": sr,
        "durationSec": round(n_samples / sr, 3),
        "onsetFrames": onset_frames,
        "peakRms": round(float(max(rms_per_frame) if rms_per_frame else 0.0), 4),
    }


def estimate_affine_motion(prev_gray: np.ndarray, curr_gray: np.ndarray) -> dict[str, float]:
    h, w = prev_gray.shape
    pts0 = cv2.goodFeaturesToTrack(prev_gray, maxCorners=160, qualityLevel=0.02, minDistance=12, blockSize=5)
    if pts0 is None or len(pts0) < 8:
        flow = cv2.calcOpticalFlowFarneback(
            cv2.resize(prev_gray, (160, 90)),
            cv2.resize(curr_gray, (160, 90)),
            None, 0.5, 2, 9, 2, 5, 1.1, 0,
        )
        return {
            "dx": float(np.median(flow[..., 0]) * (w / 160.0)),
            "dy": float(np.median(flow[..., 1]) * (h / 90.0)),
            "dScale": 0.0,
            "dRotDeg": 0.0,
            "confidence": 0.25,
        }
    pts1, status, _ = cv2.calcOpticalFlowPyrLK(prev_gray, curr_gray, pts0, None, winSize=(15, 15), maxLevel=2)
    valid = (status.ravel() == 1)
    if int(np.sum(valid)) < 6:
        return {"dx": 0.0, "dy": 0.0, "dScale": 0.0, "dRotDeg": 0.0, "confidence": 0.0}
    m, inliers = cv2.estimateAffinePartial2D(pts0[valid], pts1[valid], method=cv2.RANSAC, ransacReprojThreshold=2.5)
    if m is None:
        deltas = pts1[valid].reshape(-1, 2) - pts0[valid].reshape(-1, 2)
        return {
            "dx": float(np.median(deltas[:, 0])),
            "dy": float(np.median(deltas[:, 1])),
            "dScale": 0.0,
            "dRotDeg": 0.0,
            "confidence": 0.4,
        }
    a, b, tx = float(m[0, 0]), float(m[0, 1]), float(m[0, 2])
    c, d, ty = float(m[1, 0]), float(m[1, 1]), float(m[1, 2])
    scale = math.hypot(a, c)
    rot_deg = math.degrees(math.atan2(c, a))
    # Express translation about frame center rather than top-left origin.
    cx, cy = w * 0.5, h * 0.5
    cdx = (a * cx + b * cy + tx) - cx
    cdy = (c * cx + d * cy + ty) - cy
    conf = float(np.sum(inliers)) / max(1.0, float(np.sum(valid))) if inliers is not None else 0.6
    return {
        "dx": round(cdx, 3),
        "dy": round(cdy, 3),
        "dScale": round(scale - 1.0, 5),
        "dRotDeg": round(rot_deg, 3),
        "confidence": round(conf, 3),
    }


def palette_summary(frame_bgr: np.ndarray) -> dict[str, Any]:
    small = cv2.resize(frame_bgr, (96, 54), interpolation=cv2.INTER_AREA)
    rgb = cv2.cvtColor(small, cv2.COLOR_BGR2RGB).reshape(-1, 3).astype(np.float32)
    red_ratio = float(np.mean((rgb[:, 0] > 140) & (rgb[:, 0] > rgb[:, 1] * 1.65) & (rgb[:, 0] > rgb[:, 2] * 1.65)))
    dark_ratio = float(np.mean(np.max(rgb, axis=1) < 42))
    light_ratio = float(np.mean(np.min(rgb, axis=1) > 210))
    return {
        "redRatio": round(red_ratio, 3),
        "darkRatio": round(dark_ratio, 3),
        "lightRatio": round(light_ratio, 3),
        "meanRgb": [int(round(v)) for v in np.mean(rgb, axis=0)],
    }


def make_board(image_entries: list[tuple[str, Path]], out_path: Path, cols: int = 4, cell_w: int = 320, cell_h: int = 180) -> None:
    if not image_entries:
        return
    rows = (len(image_entries) + cols - 1) // cols
    canvas = Image.new("RGB", (cols * cell_w, rows * (cell_h + 24)), (18, 20, 24))
    draw = ImageDraw.Draw(canvas)
    font = ImageFont.load_default()
    for idx, (label, img_path) in enumerate(image_entries):
        r, c = divmod(idx, cols)
        x0, y0 = c * cell_w, r * (cell_h + 24)
        with Image.open(img_path) as im:
            resized = im.convert("RGB").resize((cell_w, cell_h), Image.Resampling.LANCZOS)
        canvas.paste(resized, (x0, y0 + 24))
        draw.text((x0 + 6, y0 + 5), label, fill=(235, 240, 248), font=font)
    canvas.save(out_path, quality=92)


def _load_source_art_matcher():
    import importlib.util
    spec = importlib.util.spec_from_file_location("source_art_match", TOOLS_DIR / "source-art-match.py")
    if spec is None or spec.loader is None:
        raise RuntimeError("Could not locate source-art-match.py")
    mod = importlib.util.module_from_spec(spec)
    sys.modules[spec.name] = mod
    spec.loader.exec_module(mod)
    return mod


def compute_motion_energy_profile(
    frame_deltas: list[float],
    flash_locals: set[int],
    shot_holds: set[int],
    duration: int,
    param_mode: str | None = None,
    hard_snaps_local: list[int] | None = None,
) -> dict[str, Any]:
    """Summarize per-shot motion energy (`peakDelta`, `meanDelta`, `burstRatio`, `peakFramesLocal`, `recommendedCurve`)."""
    valid_pairs = [
        (t, float(d))
        for t, d in enumerate(frame_deltas, start=1)
        if t not in flash_locals and (t - 1) not in flash_locals
    ]
    if not valid_pairs:
        return {
            "peakDelta": 0.0,
            "meanDelta": 0.0,
            "burstRatio": 0.0,
            "peakFramesLocal": [],
            "recommendedCurve": "hold_dominant",
        }
    peak_t, peak_delta = max(valid_pairs, key=lambda item: item[1])
    mean_delta = sum(d for _, d in valid_pairs) / float(len(valid_pairs))
    burst_ratio = peak_delta / max(1e-4, mean_delta)

    peak_thresh = max(0.35, mean_delta * 1.45, peak_delta * 0.72)
    peak_frames_local = [t for t, d in valid_pairs if d >= peak_thresh]
    if not peak_frames_local and peak_delta >= 0.35:
        peak_frames_local = [peak_t]
    if len(peak_frames_local) > 6:
        top_set = {
            t
            for t, _ in sorted(
                [(t, d) for t, d in valid_pairs if t in set(peak_frames_local)],
                key=lambda item: item[1],
                reverse=True,
            )[:6]
        }
        peak_frames_local = sorted(top_set)

    n_steps = max(1, duration - 1)
    hold_frac = len([t for t in shot_holds if 1 <= t < duration]) / float(n_steps)
    if peak_delta < 0.35 or (hold_frac >= 0.65 and burst_ratio < 2.1):
        rec_curve = "hold_dominant"
    elif (hold_frac >= 0.30 or param_mode == "stepped") and burst_ratio >= 1.85:
        rec_curve = "whip_stepped"
    elif hold_frac >= 0.55:
        rec_curve = "hold_dominant"
    elif burst_ratio >= 1.95:
        rec_curve = "exponential_burst"
    else:
        rec_curve = "smooth"

    return {
        "peakDelta": round(peak_delta, 4),
        "meanDelta": round(mean_delta, 4),
        "burstRatio": round(burst_ratio, 3),
        "peakFramesLocal": peak_frames_local,
        "recommendedCurve": rec_curve,
    }


def _color_spec_from_pixels(cs_arr: np.ndarray) -> dict[str, Any]:
    """Luma / saturation / crimson guardrail from an ``(N, 3)`` RGB sample array."""
    cs_luma = cs_arr @ np.array([0.299, 0.587, 0.114], dtype=np.float32)
    cs_mx = cs_arr.max(axis=1)
    cs_mn = cs_arr.min(axis=1)
    cs_sat = float(np.mean((cs_mx - cs_mn) / np.maximum(1.0, cs_mx)))
    cs_red = float(((cs_arr[:, 0] > 90) & (cs_arr[:, 0] > cs_arr[:, 1] * 1.7) & (cs_arr[:, 0] > cs_arr[:, 2] * 1.7)).mean())
    return {
        "p10": round(float(np.percentile(cs_luma, 10)), 1),
        "p50": round(float(np.percentile(cs_luma, 50)), 1),
        "p90": round(float(np.percentile(cs_luma, 90)), 1),
        "stdLuma": round(float(np.std(cs_luma)), 2),
        "satMean": round(cs_sat, 4),
        "redPct": round(cs_red * 100.0, 2),
        "whitePct": round(float((cs_luma > 210).mean() * 100.0), 2),
        "blackPct": round(float((cs_luma < 35).mean() * 100.0), 2),
        "finishMode": "cel-noir" if cs_sat < 0.14 else ("crimson-graphic" if cs_red > 0.22 else "color-full"),
    }


def compute_color_spec(frames_rgb: list[np.ndarray], sub_y: int) -> dict[str, Any]:
    """Calibrate the color guardrail over the given frames (shot body or one sub-segment)."""
    if not frames_rgb:
        return {
            "p10": 0.0,
            "p50": 0.0,
            "p90": 0.0,
            "stdLuma": 0.0,
            "satMean": 0.0,
            "redPct": 0.0,
            "whitePct": 0.0,
            "blackPct": 0.0,
            "finishMode": "color-full",
        }
    cs_arr = np.concatenate(
        [cv2.resize(f[: max(1, sub_y)], (96, 54)).reshape(-1, 3) for f in frames_rgb], axis=0
    ).astype(np.float32)
    return _color_spec_from_pixels(cs_arr)


def frame_red_pct(frame_rgb: np.ndarray, sub_y: int) -> float:
    """Crimson-pixel share of one frame, matching the shot `colorSpec.redPct` measure."""
    arr = cv2.resize(frame_rgb[: max(1, sub_y)], (96, 54), interpolation=cv2.INTER_AREA).reshape(-1, 3).astype(np.float32)
    return float(((arr[:, 0] > 90) & (arr[:, 0] > arr[:, 1] * 1.7) & (arr[:, 0] > arr[:, 2] * 1.7)).mean() * 100.0)


def segment_midpoint_shift(start_rgb: np.ndarray, mid_rgb: np.ndarray, sub_y: int) -> dict[str, float]:
    """Compare a beat's first frame with its midpoint: structure correlation + crimson delta.

    S24's beat 2 starts at f765 (still pale pink) while the crimson stamps arrive at f768, so the
    beat's *start* anchor is the wrong plate reference. A midpoint that no longer correlates with
    the start (or moves >= 10 red points) means the beat needs its own clean anchor.
    """

    def small(frame: np.ndarray) -> np.ndarray:
        return cv2.resize(
            cv2.cvtColor(frame[: max(1, sub_y)], cv2.COLOR_RGB2GRAY),
            (96, 54),
            interpolation=cv2.INTER_AREA,
        ).astype(np.float32)

    a, b = small(start_rgb), small(mid_rgb)
    if float(a.std()) < 1e-3 or float(b.std()) < 1e-3:
        corr = 1.0 if float(np.mean(np.abs(a - b))) < 1e-3 else 0.0
    else:
        corr = float(np.corrcoef(a.ravel(), b.ravel())[0, 1])
        if not math.isfinite(corr):
            corr = 0.0
    start_red = frame_red_pct(start_rgb, sub_y)
    mid_red = frame_red_pct(mid_rgb, sub_y)
    return {
        "rgbCorr": round(corr, 4),
        "startRedPct": round(start_red, 2),
        "midRedPct": round(mid_red, 2),
        "redPctDelta": round(abs(mid_red - start_red), 2),
    }


def detect_frame_ramps(
    shot_rgb: list[np.ndarray],
    sub_y: int,
    flash_locals: set[int] | None = None,
) -> dict[str, Any]:
    """Detect an in-shot exposure/color ramp whose geometry stays put (not a static palette).

    A beat that ramps from a dim room to a blown-out white, or slides a hue from blue to crimson,
    has to be keyed as a smooth ramp. Detecting it by palette alone cannot distinguish "the same
    plate, relit" from "a new shot", so the geometry is measured too: edges are re-drawn every
    sampled frame and their symmetric recall (1 px tolerance) must stay high while luma / hue /
    crimson share move monotonically over most of the beat. Static frames never trigger because
    neither the span nor the monotone window is there, and a wipe (change confined to the opening
    frames) is rejected by the window-length rule.

    The color window is bounded on the continuous chromaticity path in addition to the hue and
    crimson series: both of those quantize a migration that crosses the neutral point, so they
    would place the ramp's start only after most of it has already happened.

    Both windows are then tightened to the frames where the change really happens (see `_window`).
    A multi-beat shot can hold a stable plate for most of its length and only ramp at the tail -- 30
    bright daylight frames, then 15 sliding into crimson. Anchoring the ramp on frame one there
    makes the compositor grade the stable prefix as if it were already mid-ramp, darkening or
    reddening footage that should stay untouched.
    """
    n = len(shot_rgb)
    if n < 4 or sub_y < 8:
        return {}
    flashes = {int(v) for v in (flash_locals or set())}
    sample = (
        list(range(n))
        if n <= 32
        else sorted({int(round(v)) for v in np.linspace(0, n - 1, 32)})
    )
    body = [i for i in sample if i not in flashes]
    if len(body) < 4:
        body = sample

    smalls = [_body_small(shot_rgb[i], sub_y) for i in body]
    grays = [cv2.cvtColor(s, cv2.COLOR_RGB2GRAY) for s in smalls]
    edge_keep = [_edge_reuse(a_gray, b_gray) for a_gray, b_gray in zip(grays, grays[1:])]
    structure_keep = _mean_edge_reuse(edge_keep)

    lumas = np.array([float(g.mean()) for g in grays], dtype=np.float64)
    whites = np.array([float(np.mean(g >= 244)) for g in grays], dtype=np.float64)
    reds = np.array([_crimson_share(s) for s in smalls], dtype=np.float64)
    raw_hues = [_hue_centroid(s) for s in smalls]

    out: dict[str, Any] = {}

    def _monotone(series: np.ndarray, epsilon: float) -> tuple[float, int]:
        if len(series) < 3:
            return 0.0, 1
        steps = np.diff(series)
        up = float(np.mean(steps >= -epsilon))
        down = float(np.mean(steps <= epsilon))
        return max(up, down), (1 if up >= down else -1)

    def _window(series: np.ndarray) -> tuple[int, int]:
        last = len(series) - 1
        span = float(series[-1] - series[0])
        if abs(span) < 1e-6:
            return 0, last
        rng = max(1e-6, float(np.max(series)) - float(np.min(series)))
        head = np.abs(series - series[0])
        # A multi-beat shot holds a stable plate and only ramps at the tail, so the opening
        # sample says nothing about where the change starts. A few percent of codec/grade
        # wobble is enough to cross a 5% threshold and drag the start back onto frames 2..7,
        # so the onset is the first sample that clears 15% of the range *and* whose whole
        # remaining path stays outside the 8% band: a wobble falls back inside it, a ramp
        # does not. The settle is the last sample that has left the closing value by 15%.
        floor_ahead = np.minimum.accumulate(head[::-1])[::-1]
        i0 = next(
            (
                i
                for i, dev in enumerate(head)
                if float(dev) >= 0.15 * rng and float(floor_ahead[i]) >= 0.08 * rng
            ),
            0,
        )
        i1 = next(
            (
                i
                for i in range(last, -1, -1)
                if abs(float(series[i]) - float(series[-1])) >= 0.15 * rng
            ),
            last,
        )
        return int(i0), int(max(i0, i1))

    def _active_frames(series: np.ndarray) -> int:
        """Local frames spent crossing the middle (15% -> 85%) of the series' total travel.

        A smooth relight spends a long run inside that band. A cut, a strobe, or a stable
        plate that snaps at its tail flips the normalized progress from under 15% to over 85%
        within a frame or two; this is what separates them when both move the palette by the
        same total amount.
        """
        if len(series) < 2:
            return 0
        total = float(series[-1] - series[0])
        if abs(total) < 1e-9:
            return 0
        progress = (series - series[0]) / total
        i15 = next((i for i, v in enumerate(progress) if float(v) >= 0.15), None)
        i85 = next((i for i, v in enumerate(progress) if float(v) >= 0.85), None)
        if i15 is None or i85 is None or i85 <= i15:
            return 0
        return int(body[i85] - body[i15])

    min_span = max(3, int(round(0.5 * len(body))))
    # A palette that moves by the same total amount in one or two frames is a cross-cut, not a
    # whole-shot ramp. Require one measured series to spend a real run between 15% and 85% of
    # its travel; a continuous gradient of 25+ frames always passes, and a tail snap never does.
    min_active = max(4, min_span // 2)

    luma_event = abs(float(lumas[-1] - lumas[0]))
    luma_mono, luma_dir = _monotone(lumas, 0.75)
    w0, w1 = _window(lumas)
    luma_active = _active_frames(lumas)
    if (
        structure_keep >= 0.30
        and luma_event >= 26.0
        and luma_mono >= 0.72
        and luma_active >= min_active
        and ((w1 - w0) >= min_span or luma_active >= 25)
    ):
        start_l, end_l = body[w0], body[w1]
        luma_start = float(lumas[w0])
        luma_end = float(lumas[-1])
        white_gain = float(np.clip(whites[-1] - whites[w0], 0.0, 1.0))
        out["exposureRamp"] = {
            "startLocal": int(start_l),
            "endLocal": int(end_l),
            "brightnessGain": round((luma_end + 1.0) / max(1.0, luma_start + 1.0), 3),
            "whiteoutOpacity": round(white_gain, 3),
            "lumaStart": round(luma_start, 2),
            "lumaEnd": round(luma_end, 2),
            "direction": "up" if luma_dir > 0 else "down",
            "edgeReuse": round(structure_keep, 3),
            "monotonic": round(luma_mono, 3),
            "sampleCount": len(body),
        }

    hue_shift = _hue_travel(raw_hues)
    hue_event = float(hue_shift[-1])
    hue_mono, _ = _monotone(hue_shift, 0.6)
    red_event = float(reds[-1] - reds[0])
    red_mono, _ = _monotone(reds, 0.004)
    # Both discrete series quantize a migration that crosses the neutral point: the hue centroid
    # snaps when the dominant cluster flips, and crimson share stays at zero until red actually
    # overtakes G/B, which is already halfway through a cyan -> crimson slide. The body's
    # chromaticity path has no threshold, so it bounds the ramp's real onset and settle. The event
    # gates below still decide *whether* this is a color ramp; the path only says where it runs.
    chroma_shift = _chroma_travel(smalls)
    chroma_event = abs(float(chroma_shift[-1] - chroma_shift[0]))
    hue_ok = abs(hue_event) >= 18.0
    red_ok = abs(red_event) >= 0.12
    chroma_ok = chroma_event >= 0.05
    color_mono = max(hue_mono if hue_ok else 0.0, red_mono if red_ok else 0.0)
    # Union of the windows each qualifying series can bound: a series that is still flat when the
    # migration starts must not pull the start forward, and one that saturates early must not pull
    # the end back. `_window` on an unmoving series is meaningless (it returns the full range), so
    # a series only contributes once its own event cleared the gate.
    bounds = [
        _window(series)
        for series, active in ((hue_shift, hue_ok), (reds, red_ok), (chroma_shift, chroma_ok))
        if active
    ]
    c0 = min((start for start, _ in bounds), default=0)
    c1 = max((end for _, end in bounds), default=0)
    # The union above can still start early when one series is noisy, so the middle-of-ramp run
    # is checked independently: at least one qualifying series must show a real gradient rather
    # than a one-frame flip. A 25+ frame run is a genuine ramp even on a long beat where it
    # covers less than half the samples.
    color_active = max(
        (
            _active_frames(series)
            for series, active in ((hue_shift, hue_ok), (reds, red_ok), (chroma_shift, chroma_ok))
            if active
        ),
        default=0,
    )
    if (
        structure_keep >= 0.30
        and (hue_ok or red_ok)
        and color_mono >= 0.72
        and color_active >= min_active
        and ((c1 - c0) >= min_span or color_active >= 25)
    ):
        out["colorRamp"] = {
            "startLocal": int(body[c0]),
            "endLocal": int(body[c1]),
            "hueShiftDeg": round(hue_event, 2),
            "crimsonMixStart": round(float(reds[c0]), 4),
            "crimsonMixEnd": round(float(reds[c1]), 4),
            "crimsonMix": round(float(reds[c1] - reds[c0]), 4),
            "lumaStart": round(float(lumas[c0]), 2),
            "lumaEnd": round(float(lumas[c1]), 2),
            "direction": "warmer" if hue_event >= 0.0 else "cooler",
            "edgeReuse": round(structure_keep, 3),
            "monotonic": round(color_mono, 3),
            "sampleCount": len(body),
        }
    return out


def _body_small(frame_rgb: np.ndarray, sub_y: int, width: int = 96, height: int = 54) -> np.ndarray:
    """Downsample the shot body (everything above the subtitle band) for cheap statistics."""
    body = frame_rgb[: max(1, int(sub_y))]
    return cv2.resize(body, (width, height), interpolation=cv2.INTER_AREA)


_MIN_EDGE_PIXELS = 24


def _edge_reuse(gray_a: np.ndarray, gray_b: np.ndarray) -> float | None:
    """Symmetric edge recall with a 1 px tolerance: 1.0 when both frames share the same geometry.

    Both sides of the ratio must live in the same units: the hits are *thin* edge pixels of one
    frame that fall inside the tolerance mask of the other, so the denominator is the plain sum of
    the thin edge counts. Counting dilated pixels on the bottom (as this once did) caps an
    identical pair at roughly the inverse of the mask area -- about 0.21 for a 5x5 dilation -- so
    the 0.30 structure gate was unreachable no matter how well the geometry held.

    Each frame is contrast-normalized on its own before Canny, so a brightness/exposure ramp does
    not erase the geometry: the same silhouette still draws the same edge at 40% or 220% exposure.

    Returns None when either frame has too little edge structure to compare (a full-white whiteout
    or a flat fade frame). Callers average the comparable pairs only, so a degenerate tail does not
    read as "the geometry changed".
    """

    def _edges(gray: np.ndarray) -> np.ndarray:
        norm = cv2.normalize(gray, None, 0, 255, cv2.NORM_MINMAX)
        norm = cv2.medianBlur(norm.astype(np.uint8), 3)
        eq = cv2.createCLAHE(clipLimit=2.0, tileGridSize=(4, 4)).apply(norm)
        return cv2.Canny(cv2.GaussianBlur(eq, (3, 3), 0), 32, 90)

    edges_a = _edges(gray_a)
    edges_b = _edges(gray_b)
    count_a = int(np.count_nonzero(edges_a))
    count_b = int(np.count_nonzero(edges_b))
    if count_a < _MIN_EDGE_PIXELS or count_b < _MIN_EDGE_PIXELS:
        return None
    # A 3x3 mask buys +/- 1 px of slack for re-grade and resample jitter while still separating a
    # real relight (mostly coincident edges) from a cut (mostly unrelated edges).
    kernel = np.ones((3, 3), np.uint8)
    dil_a = cv2.dilate(edges_a, kernel) > 0
    dil_b = cv2.dilate(edges_b, kernel) > 0
    hit = float(np.count_nonzero(dil_a & (edges_b > 0)) + np.count_nonzero(dil_b & (edges_a > 0)))
    union = float(count_a + count_b)
    return float(np.clip(hit / max(1.0, union), 0.0, 1.0))


def _mean_edge_reuse(pairs: list[float | None]) -> float:
    """Average only the frame pairs where both frames still carry geometry.

    A ramp that ends on a full-white (or fully faded) frame loses its edges for the last
    transition. Scoring that pair 0.0 would drag the mean under the structure gate even though
    every measurable pair kept its geometry, so degenerate pairs are skipped instead. Requiring
    at least a quarter of the transitions (and no fewer than two) to be comparable keeps one lucky
    pair from carrying the whole judgement.
    """
    comparable = [value for value in pairs if value is not None]
    if not comparable or len(comparable) < max(2, int(math.ceil(0.25 * len(pairs)))):
        return 0.0
    return float(np.mean(comparable))


def _crimson_share(small_rgb: np.ndarray) -> float:
    """Crimson (red-dominant, genuinely saturated) pixel share in 0..1."""
    pixels = small_rgb.reshape(-1, 3).astype(np.float32)
    mask = (
        (pixels[:, 0] > 90)
        & (pixels[:, 0] > pixels[:, 1] * 1.7)
        & (pixels[:, 0] > pixels[:, 2] * 1.7)
    )
    return float(np.mean(mask))


def _hue_centroid(small_rgb: np.ndarray) -> float | None:
    """Saturation-weighted circular mean hue in degrees, or None when the frame has no real hue.

    A whiteout/fade frame carries almost no saturation, so its "hue" is quantization noise. Reporting
    that as a hue instead of `None` used to fabricate a 145 degree color ramp out of an exposure fade.
    """
    hsv = cv2.cvtColor(small_rgb, cv2.COLOR_RGB2HSV)
    hue = hsv[..., 0].astype(np.float32) * 2.0
    weight = np.clip(hsv[..., 1].astype(np.float32) / 255.0 - 0.10, 0.0, 1.0) * (
        hsv[..., 2].astype(np.float32) / 255.0
    )
    total = float(weight.sum())
    if total < 0.01 * float(weight.size):
        return None
    angle = np.radians(hue)
    cx = float((np.cos(angle) * weight).sum())
    cy = float((np.sin(angle) * weight).sum())
    if math.hypot(cx, cy) < 0.15 * total:
        return None
    return float(math.degrees(math.atan2(cy, cx)) % 360.0)


def _hue_travel(raw_hues: list[float | None]) -> np.ndarray:
    """Cumulative circular hue travel in degrees, one entry per sampled frame.

    Consecutive hues are unwrapped through the 0/360 boundary, so a blue-to-crimson slide reads as a
    steady run instead of a wrap-around jump. Frames without a genuine hue (whiteout, fade to black,
    loss of saturation) inherit the previous measurement: treating their quantization noise as a hue
    used to manufacture a color ramp out of a pure exposure fade. Frames with no valid hue yet carry
    zero travel, which keeps the series monotone for the very first steps.
    """
    travel = np.zeros(len(raw_hues), dtype=np.float64)
    prev: float | None = None
    for i, hue in enumerate(raw_hues):
        if hue is None:
            travel[i] = travel[i - 1] if i else 0.0
            continue
        if prev is not None:
            step = (float(hue) - prev + 180.0) % 360.0 - 180.0
            travel[i] = travel[i - 1] + step
        prev = float(hue)
    return travel


def _chroma_travel(smalls: list[np.ndarray]) -> np.ndarray:
    """Distance of the body's mean chromaticity from the shot's opening frame, per sampled frame.

    Dividing the mean RGB by its own sum removes luma, so scaling every channel together (a pure
    exposure move) leaves this path flat while a channel migration moves it from the first shifted
    frame. That makes it the continuous counterpart to `_hue_centroid`, which snaps between dominant
    color clusters, and `_crimson_share`, which is a hard threshold at zero until red overtakes
    G/B -- neither can report *when* a ramp through the neutral point starts, so their windows come
    out short even though every frame is part of the migration.

    A near-black frame carries no meaningful chromaticity (the ratio is quantization noise), so it
    inherits the previous measurement instead of injecting a fake jump; frames before the first
    measurable one carry zero travel and no invented reference point.
    """
    travel = np.zeros(len(smalls), dtype=np.float64)
    point = np.array([1.0 / 3.0, 1.0 / 3.0], dtype=np.float64)
    origin: np.ndarray | None = None
    for i, small in enumerate(smalls):
        mean = small.reshape(-1, 3).mean(axis=0).astype(np.float64)
        total = float(mean.sum())
        if total >= 3.0:
            point = mean[:2] / total
            if origin is None:
                origin = point.copy()
            travel[i] = float(np.linalg.norm(point - origin))
        elif i:
            travel[i] = travel[i - 1]
    return travel


def _diff_threshold(diff: np.ndarray) -> float:
    """Cut between the static plate and the changed block, anchored on the block's own spread.

    A single high percentile self-destructs on a large occluder: once the block covers more than a
    few percent of the body the percentile lands *inside* the block, so only its brightest tail
    survives and the occluder measures far smaller than it is (and a title card covering a third of
    the frame disappears entirely). The 70th percentile sits at the noise floor for a compact block
    and climbs into the block once it dominates the frame; capping that at a fraction of the 99th
    percentile keeps a broad global change (grain, re-grade) from flooding the mask.
    """
    values = np.asarray(diff, dtype=np.float64).reshape(-1)
    if values.size == 0:
        return 12.0
    p70 = float(np.percentile(values, 70.0))
    p99 = float(np.percentile(values, 99.0))
    return max(12.0, min(p70, 0.6 * p99))


def detect_wipe_exit(
    shot_rgb: list[np.ndarray],
    sub_y: int,
    flash_locals: set[int] | None = None,
) -> dict[str, Any] | None:
    """Detect a large foreground occluder that slides out and reveals the real base plate.

    The opening of a beat can be one big silhouette/title card covering the plate and sliding away.
    Treated as normal footage, the plate matcher then locks onto the *occluded* composition. The
    discriminator here is generic: a large connected block appears in the opening frames, its
    centroid travels steadily while its area shrinks to nothing, and the frames after it clears are
    quiet. The revealed frame is reported as `revealedAnchorLocal` so downstream can use it as the
    base/subject frame while still replaying the exit animation.
    """
    n = len(shot_rgb)
    if n < 6 or sub_y < 8:
        return None
    flashes = {int(v) for v in (flash_locals or set())}
    h_body = max(8, int(sub_y))
    frame_h, frame_w = shot_rgb[0].shape[:2]
    smalls = [_body_small(f, sub_y) for f in shot_rgb]
    grays = [cv2.cvtColor(s, cv2.COLOR_RGB2GRAY).astype(np.float32) for s in smalls]
    deltas = np.array(
        [0.0] + [float(np.mean(np.abs(grays[i] - grays[i - 1]))) for i in range(1, n)],
        dtype=np.float64,
    )
    for f in flashes:
        if 0 < f < n:
            deltas[f] = 0.0
    settle_thresh = max(0.8, 0.30 * float(np.max(deltas)))

    settle: int | None = None
    for s in range(3, n - 1):
        tail = deltas[s + 1 :]
        if tail.size and float(np.mean(tail)) <= settle_thresh and float(np.max(tail)) <= settle_thresh * 2.2:
            settle = s
            break
    if settle is None:
        return None

    areas: list[float] = []
    centroids: list[tuple[float, float]] = []
    boxes: list[list[int]] = []
    for t in range(settle):
        diff = np.abs(grays[t] - grays[settle])
        block = (diff > _diff_threshold(diff)).astype(np.uint8)
        block = cv2.morphologyEx(block, cv2.MORPH_CLOSE, np.ones((3, 3), np.uint8))
        count, labels, stats, cents = cv2.connectedComponentsWithStats(block, connectivity=8)
        if count <= 1:
            areas.append(0.0)
            centroids.append((0.0, 0.0))
            boxes.append([0, 0, 0, 0])
            continue
        best = max(range(1, count), key=lambda lid: int(stats[lid, cv2.CC_STAT_AREA]))
        area = float(stats[best, cv2.CC_STAT_AREA]) / float(block.size)
        areas.append(area)
        centroids.append((float(cents[best][0]), float(cents[best][1])))
        sx = frame_w / float(smalls[0].shape[1])
        sy = h_body / float(smalls[0].shape[0])
        bx = int(stats[best, cv2.CC_STAT_LEFT])
        by = int(stats[best, cv2.CC_STAT_TOP])
        bw = int(stats[best, cv2.CC_STAT_WIDTH])
        bh = int(stats[best, cv2.CC_STAT_HEIGHT])
        boxes.append(
            [
                int(round(bx * sx)),
                int(round(by * sy)),
                int(round(min(frame_w, (bx + bw) * sx))),
                int(round(min(h_body, (by + bh) * sy))),
            ]
        )

    if not areas or areas[0] < 0.10:
        return None
    if areas[-1] > 0.60 * areas[0]:
        return None
    sx = frame_w / float(smalls[0].shape[1])
    sy = h_body / float(smalls[0].shape[0])
    travel_x = (centroids[-1][0] - centroids[0][0]) * sx
    travel_y = (centroids[-1][1] - centroids[0][1]) * sy
    travel = math.hypot(travel_x, travel_y)
    if travel < 0.04 * frame_w:
        return None
    steps = np.diff(np.array(centroids, dtype=np.float64), axis=0) if len(centroids) > 1 else np.zeros((0, 2))
    if steps.size:
        step_mag = np.hypot(steps[:, 0] * sx, steps[:, 1] * sy)
        if float(np.mean(step_mag)) < 0.012 * frame_w:
            return None
        dominant = max(abs(float(np.sum(steps[:, 0]))), abs(float(np.sum(steps[:, 1]))))
        aligned = max(
            abs(float(np.sum(np.where(np.sign(steps[:, 0]) == np.sign(travel_x or 1.0), steps[:, 0], 0.0)))),
            abs(float(np.sum(np.where(np.sign(steps[:, 1]) == np.sign(travel_y or 1.0), steps[:, 1], 0.0)))),
        )
        if dominant > 0 and aligned < 0.55 * dominant:
            return None
    tail_mean = float(np.mean(deltas[settle:])) if settle < n else 0.0
    # Comparisons where the revealed plate goes flat (no edges on either side) carry no evidence
    # of a structure change, so they read as quiet rather than as a failed match.
    exit_pairs = [_edge_reuse(grays[i], grays[i + 1]) for i in range(settle, n - 1)]
    exit_keep = [value for value in exit_pairs if value is not None]
    edge_keep_after_exit = float(np.mean(exit_keep)) if exit_keep else 1.0
    return {
        "startLocal": 0,
        "exitEndLocal": int(settle - 1),
        "revealedAnchorLocal": int(settle),
        "exitDx": round(travel_x, 2),
        "exitDy": round(travel_y, 2),
        "exitSpeedPxPerFrame": round(travel / max(1, settle - 1), 2),
        "occluderAreaFrac": round(float(areas[0]), 4),
        "occluderAreaEndFrac": round(float(areas[-1]), 4),
        "occluderBboxLocal": boxes[0],
        "occluderBoxesLocal": boxes,
        "occluderCentroidsLocal": [
            [round(cx * sx, 2), round(cy * sy, 2)] for cx, cy in centroids
        ],
        "settleDelta": round(tail_mean, 3),
        "edgeKeepAfterExit": round(edge_keep_after_exit, 3),
    }


def annotate_sub_segment_colors(
    shot_rgb: list[np.ndarray],
    sub_beats: list[dict[str, Any]],
    flash_locals: set[int],
    sub_y: int,
    shot_id: str,
    shot_start: int,
    anchors_dir: Path,
    watermark: Any = None,
) -> None:
    """Attach a per-beat `colorSpec` and (when the beat changes internally) a midpoint anchor.

    Every `subSegment` gets its own guardrail measured over non-strobe body frames, skipping the
    first frame of 4+ frame beats (the boundary frame still belongs to the previous look). Beats of
    5+ frames also save a cleaned midpoint anchor under `anchors_clean/` when that midpoint no
    longer matches the beat start, so plate/FG matching can reference the look the beat settles on.
    """
    for beat in sub_beats:
        if not isinstance(beat, dict):
            continue
        seg_start = int(beat.get("startLocal") or 0)
        seg_end = int(beat.get("endLocalExclusive") or 0)
        if seg_end <= seg_start:
            continue
        body_start = seg_start + (1 if seg_end - seg_start >= 4 else 0)
        body_locals = [k for k in range(body_start, seg_end) if k not in flash_locals]
        if not body_locals:
            body_locals = list(range(body_start, seg_end)) or [seg_start]
        beat["colorSpec"] = compute_color_spec([shot_rgb[k] for k in body_locals], sub_y)
        if seg_end - seg_start < 5:
            continue
        mid_local = seg_start + (seg_end - seg_start) // 2
        shift = segment_midpoint_shift(shot_rgb[seg_start], shot_rgb[mid_local], sub_y)
        beat["midpointShift"] = shift
        if shift["rgbCorr"] >= 0.72 and shift["redPctDelta"] < 10.0:
            continue
        cleaned = mr.clean_ui_frame(shot_rgb, mid_local, sub_y, watermark=watermark)
        ok, buf = cv2.imencode(".png", cv2.cvtColor(cleaned, cv2.COLOR_RGB2BGR))
        if not ok:
            continue
        mid_global = shot_start + mid_local
        mid_path = anchors_dir / f"{shot_id}_seg{int(beat.get('index') or 0):02d}_mid_f{mid_global:03d}.png"
        mid_path.write_bytes(buf.tobytes())
        beat["midAnchorPath"] = str(mid_path)
        beat["midAnchorLocal"] = int(mid_local)


def _build_asset_inventory(asset_pack: Path) -> list[dict[str, Any]]:
    exts = {".png", ".webp", ".jpg", ".jpeg", ".svg"}
    items: list[dict[str, Any]] = []
    for p in sorted(asset_pack.iterdir()):
        if not p.is_file() or p.suffix.lower() not in exts:
            continue
        entry: dict[str, Any] = {"name": p.name, "path": str(p), "ext": p.suffix.lower()}
        if p.suffix.lower() != ".svg":
            try:
                with Image.open(p) as im:
                    entry["width"], entry["height"] = im.size
                    entry["hasAlpha"] = "A" in im.getbands()
            except Exception:
                pass
        items.append(entry)
    return items


def deconstruct(
    video_path: Path,
    out_dir: Path,
    cut_thresh: float = 0.24,
    min_shot_frames: int = 6,
    asset_pack: Path | None = None,
    allow_cloud: bool = False,
) -> dict[str, Any]:
    out_dir.mkdir(parents=True, exist_ok=True)
    shots_dir = out_dir / "shots"
    shots_dir.mkdir(parents=True, exist_ok=True)

    cap = cv2.VideoCapture(str(video_path))
    if not cap.isOpened():
        raise RuntimeError(f"Could not open video: {video_path}")
    fps = float(cap.get(cv2.CAP_PROP_FPS) or 30.0)
    frames: list[np.ndarray] = []
    while True:
        ok, frame = cap.read()
        if not ok:
            break
        frames.append(frame)
    cap.release()
    if not frames:
        raise RuntimeError(f"No frames decoded from {video_path}")

    h, w = frames[0].shape[:2]
    total = len(frames)

    frames_rgb = [cv2.cvtColor(f, cv2.COLOR_BGR2RGB) for f in frames]
    sub_y = mr.detect_subtitle_band(frames_rgb)
    wm_info = mr.detect_watermark_info(frames_rgb)
    shot_segs = mr.detect_shot_segments(
        frames_rgb,
        sub_y,
        min_shot_len=max(4, min_shot_frames),
    )
    stage1 = mr.analyze_reference_cadence(frames_rgb, shots=shot_segs, sub_y=sub_y)
    stage1["fps"] = fps
    stage1["start_frame"] = 0
    stage1["sub_y"] = sub_y
    stage1["watermark"] = {"corner": wm_info[0], "size": list(wm_info[1])} if wm_info else None
    stage1_path = out_dir / "stage1_plan.json"
    stage1_path.write_text(json.dumps(stage1, indent=2), encoding="utf-8")

    clean_anchors_dir = out_dir / "anchors_clean"
    clean_anchors_dir.mkdir(parents=True, exist_ok=True)

    asset_inventory: list[dict[str, Any]] = []
    matcher_mod = None
    matcher_assets = []
    visual_cache: list[tuple[dict[str, Any], np.ndarray, np.ndarray]] = []
    if asset_pack is not None:
        asset_pack = Path(asset_pack).resolve()
        if not asset_pack.is_dir():
            raise FileNotFoundError(f"Asset pack directory not found: {asset_pack}")
        asset_inventory = _build_asset_inventory(asset_pack)
        for it in asset_inventory:
            if it.get("ext") == ".svg" or not it.get("path"):
                continue
            try:
                rgba = sa.cf.read_rgba(Path(it["path"]))
                rgb_base = rgba[:, :, :3].astype(np.float32)
                vecs: list[np.ndarray] = []
                hists: list[np.ndarray] = []
                backdrops = ([0.0, 255.0] if it.get("hasAlpha") else [0.0])
                for bg_val in backdrops:
                    if it.get("hasAlpha"):
                        a_f = rgba[:, :, 3:4].astype(np.float32) / 255.0
                        comp = np.clip(rgb_base * a_f + bg_val * (1.0 - a_f), 0, 255).astype(np.uint8)
                    else:
                        comp = rgb_base.astype(np.uint8)
                    sm = cv2.resize(comp, (64, 36), interpolation=cv2.INTER_AREA)
                    vec = cv2.GaussianBlur(sm, (5, 5), 1.0).astype(np.float32).ravel()
                    vec = vec - vec.mean()
                    nrm = float(np.linalg.norm(vec))
                    if nrm > 1e-6:
                        vec = vec / nrm
                    hsv = cv2.cvtColor(sm, cv2.COLOR_RGB2HSV)
                    hist = cv2.calcHist([hsv], [0, 1], None, [18, 16], [0, 180, 0, 256])
                    cv2.normalize(hist, hist)
                    vecs.append(vec)
                    hists.append(hist)
                visual_cache.append((it, vecs, hists, sa.extract_shot_tag(it.get("name") or it.get("path"))))
            except Exception:
                pass
        try:
            matcher_mod = _load_source_art_matcher()
            matcher_assets, _ = matcher_mod.load_assets(asset_pack, feature_limit=1200, max_assets=None)
        except Exception:
            matcher_mod = None
            matcher_assets = []

    shots: list[dict[str, Any]] = []
    board_entries: list[tuple[str, Path]] = []
    seedream_items: list[dict[str, Any]] = []
    decomp_candidates: list[tuple[float, int, dict[str, Any]]] = []
    hold_set_global = set(stage1.get("holds", []))

    for s_idx, (shot_id, start, last) in enumerate(shot_segs):
        end = last + 1
        mid = start + (end - start) // 2
        shot_rgb = frames_rgb[start:end]
        shot_holds = {int(g - start) for g in hold_set_global if start <= g <= last}

        flashes = mr.detect_shot_flash_beats(shot_rgb, sub_y)
        flash_locals = {int(fl["localFrame"]) for fl in flashes}
        invert_strobes = [int(fl["localFrame"]) for fl in flashes if fl.get("kind") == "invert_strobe"]
        fx_hints = mr.detect_shot_effects(shot_rgb, sub_y)
        # Two generic in-shot transition primitives, measured on the same body frames the cadence
        # pass saw: a relit plate (`colorRamp` / `exposureRamp`) and an opening occluder that
        # slides away to reveal the real base (`wipeExit`). Neither is shot-specific.
        ramp_hints = detect_frame_ramps(shot_rgb, sub_y, flash_locals)
        wipe_hint = detect_wipe_exit(shot_rgb, sub_y, flash_locals)
        if wipe_hint is not None:
            # The occluder-free frame is the real base/subject: save it cleaned so plate/FG work
            # downstream starts from what the wipe reveals instead of the covered opening.
            reveal_local = max(0, min(len(shot_rgb) - 1, int(wipe_hint["revealedAnchorLocal"])))
            reveal_global = start + reveal_local
            reveal_rgb = mr.clean_ui_frame(shot_rgb, reveal_local, sub_y, watermark=wm_info)
            ok_reveal, buf_reveal = cv2.imencode(".png", cv2.cvtColor(reveal_rgb, cv2.COLOR_RGB2BGR))
            if ok_reveal:
                reveal_path = clean_anchors_dir / f"{shot_id}_reveal_f{reveal_global:03d}.png"
                reveal_path.write_bytes(buf_reveal.tobytes())
                wipe_hint["revealAnchorPath"] = str(reveal_path)
                wipe_hint["revealAnchorLocal"] = int(reveal_local)
                wipe_hint["revealFrameGlobal"] = int(reveal_global)
        tone_guard = stage1.get("tone_guardrails", {}).get(shot_id, {})
        eval_local = stage1.get("eval_local", {}).get(shot_id, [0])
        pose_anchors = mr.select_shot_pose_anchors(shot_rgb, sub_y, flash_locals=flash_locals)
        sub_beats = mr.segment_shot_subbeats(shot_rgb, pose_anchors, sub_y)
        primary_loc = int(pose_anchors[0]["localFrame"]) if pose_anchors else 0
        # Stage-1 blur MAE, remapped to `frame_deltas[t]` = delta *into* local frame t, lets the
        # parametric fit place knots on real velocity onset/peak/settle instead of guessing.
        shot_frame_deltas = [float(v) for v in (stage1.get("blur_mae") or [])[start + 1 : end]]
        param_motion = mr.fit_parametric_motion(
            shot_rgb,
            anchor_local=primary_loc,
            true_holds=shot_holds,
            sub_y=sub_y,
            frame_deltas=([0.0] + shot_frame_deltas) if shot_frame_deltas else None,
        )
        for sb in sub_beats:
            s_loc = int(sb["startLocal"])
            e_loc = int(sb["endLocalExclusive"])
            if len(sub_beats) > 1 and e_loc - s_loc >= 4:
                sb_holds = {int(h - s_loc) for h in shot_holds if s_loc <= h < e_loc}
                sb_anc = max(0, min(e_loc - s_loc - 1, int(sb.get("anchorLocal", s_loc)) - s_loc))
                sb_pm = mr.fit_parametric_motion(
                    shot_rgb[s_loc:e_loc],
                    anchor_local=sb_anc,
                    true_holds=sb_holds,
                    sub_y=sub_y,
                    frame_deltas=([0.0] + shot_frame_deltas[s_loc + 1 : e_loc]) if shot_frame_deltas else None,
                )
                sb["parametricMotion"] = {
                    "mode": sb_pm.get("mode"),
                    "confidence": sb_pm.get("confidence"),
                    "keyframes": sb_pm.get("keyframes"),
                    "metrics": sb_pm.get("metrics"),
                }
        annotate_sub_segment_colors(
            shot_rgb, sub_beats, flash_locals, sub_y, shot_id, start, clean_anchors_dir, wm_info
        )

        def _scale_traj(rows: list[dict[str, Any]], inv_scale: float) -> list[dict[str, Any]]:
            if inv_scale == 1.0:
                return rows
            return [
                {
                    **row,
                    "px": round(float(row["px"]) * inv_scale, 3),
                    "py": round(float(row["py"]) * inv_scale, 3),
                }
                for row in rows
            ]

        # Downscale flow input to <=640px wide for fast FG vs BG separation signal
        flow_scale = min(1.0, 640.0 / max(1, w))
        if flow_scale < 1.0:
            fw, fh = max(64, int(round(w * flow_scale))), max(36, int(round(h * flow_scale)))
            flow_frames = [cv2.resize(fr, (fw, fh), interpolation=cv2.INTER_AREA) for fr in shot_rgb]
            flow_sub_y = max(1, int(round(sub_y * flow_scale)))
            inv_s = 1.0 / flow_scale
        else:
            flow_frames = shot_rgb
            flow_sub_y = sub_y
            inv_s = 1.0

        fg_bg_raw = mr.track_foreground_vs_background(flow_frames, holds=shot_holds, sub_y=flow_sub_y)
        bg_traj = _scale_traj(fg_bg_raw.get("bgTraj", []), inv_s)
        fg_traj = _scale_traj(fg_bg_raw.get("fgTraj", []), inv_s)
        raw_bbox = fg_bg_raw.get("fgBbox")
        fg_bbox = (
            [
                max(0, min(w, int(round(raw_bbox[0] * inv_s)))),
                max(0, min(h, int(round(raw_bbox[1] * inv_s)))),
                max(0, min(w, int(round(raw_bbox[2] * inv_s)))),
                max(0, min(h, int(round(raw_bbox[3] * inv_s)))),
            ]
            if raw_bbox
            else None
        )
        if len(bg_traj) > 1 and len(fg_traj) > 1:
            bg_dx_full = bg_traj[-1]["px"] - bg_traj[0]["px"]
            bg_dy_full = bg_traj[-1]["py"] - bg_traj[0]["py"]
            fg_dx_full = fg_traj[-1]["px"] - fg_traj[0]["px"]
            fg_dy_full = fg_traj[-1]["py"] - fg_traj[0]["py"]
            fg_delta_full = round(
                math.hypot(fg_dx_full - bg_dx_full, fg_dy_full - bg_dy_full)
                + abs(fg_traj[-1]["scale"] - bg_traj[-1]["scale"]) * 150.0,
                2,
            )
        else:
            fg_delta_full = 0.0
        fg_bg_pm = mr.solve_fg_bg_parametric(
            shot_rgb,
            fg_bbox=fg_bbox,
            true_holds=shot_holds,
            anchor_local=primary_loc,
            sub_y=sub_y,
            bg_traj_hint=bg_traj,
        )
        if fg_bbox is None and fg_bg_pm.get("fgBbox"):
            fg_bbox = fg_bg_pm["fgBbox"]
        pm_rel_delta = float(fg_bg_pm.get("relativeDeltaPx") or 0.0)
        combined_fg_delta = round(max(float(fg_delta_full), pm_rel_delta), 2)
        has_indep_fg = bool(fg_bbox is not None and combined_fg_delta >= 6.0)
        bg_sparse = mr.build_sparse_keyframes(bg_traj)
        fg_sparse = mr.build_sparse_keyframes(fg_traj)

        def _compact_pm(pm_obj: dict[str, Any] | None) -> dict[str, Any] | None:
            if not pm_obj:
                return None
            return {
                "mode": pm_obj.get("mode"),
                "confidence": pm_obj.get("confidence"),
                "keyframes": pm_obj.get("keyframes"),
                "smoothness": pm_obj.get("smoothness"),
                "metrics": pm_obj.get("metrics"),
            }

        p_traj = param_motion.get("trajectory") or []
        dx_net = round(float(p_traj[-1]["offsetX"] - p_traj[0]["offsetX"]), 2) if len(p_traj) > 1 else 0.0
        dy_net = round(float(p_traj[-1]["offsetY"] - p_traj[0]["offsetY"]), 2) if len(p_traj) > 1 else 0.0
        scale_ratio = round(float(p_traj[-1]["scale"] / max(1e-4, p_traj[0]["scale"])), 4) if len(p_traj) > 1 else 1.0
        rot_net = round(float(p_traj[-1]["rot"] - p_traj[0]["rot"]), 2) if len(p_traj) > 1 else 0.0

        shot_dir = shots_dir / f"shot_{s_idx:02d}_f{start:03d}-{last:03d}"
        shot_dir.mkdir(parents=True, exist_ok=True)
        for tag, f_num in [("start", start), ("mid", mid), ("end", last)]:
            p = shot_dir / f"{tag}_f{f_num:03d}.png"
            ok_enc, buf = cv2.imencode(".png", frames[f_num])
            if ok_enc:
                buf.tofile(str(p))

        saved_anchors: list[dict[str, Any]] = []
        for a_idx, anc in enumerate(pose_anchors):
            loc = int(anc["localFrame"])
            g_frame = start + loc
            raw_anc_path = shot_dir / f"anchor_raw_{a_idx:02d}_f{g_frame:03d}.png"
            clean_anc_path = shot_dir / f"anchor_clean_{a_idx:02d}_f{g_frame:03d}.png"
            global_clean_path = clean_anchors_dir / f"{shot_id}_a{a_idx:02d}_f{g_frame:03d}.png"

            ok_raw, buf_raw = cv2.imencode(".png", frames[g_frame])
            if ok_raw:
                buf_raw.tofile(str(raw_anc_path))
            cleaned_rgb = mr.clean_ui_frame(shot_rgb, loc, sub_y, watermark=wm_info)
            cleaned_bgr = cv2.cvtColor(cleaned_rgb, cv2.COLOR_RGB2BGR)
            ok_cln, buf_cln = cv2.imencode(".png", cleaned_bgr)
            if ok_cln:
                data_bytes = buf_cln.tobytes()
                clean_anc_path.write_bytes(data_bytes)
                global_clean_path.write_bytes(data_bytes)

            saved_anchors.append(
                {
                    "index": a_idx,
                    "localFrame": loc,
                    "globalFrame": g_frame,
                    "role": anc["role"],
                    "reason": anc["reason"],
                    "corrFromPrimary": anc["corrFromPrimary"],
                    "rawPath": str(raw_anc_path),
                    "cleanPath": str(global_clean_path),
                }
            )
            seedream_items.append(
                {
                    "stem": f"{shot_id}_a{a_idx:02d}_f{g_frame:03d}",
                    "shotId": shot_id,
                    "globalFrame": g_frame,
                    "localFrame": loc,
                    "role": anc["role"],
                    "model": "seedream/5-5-image-to-image",
                    "aspect_ratio": f"{w}:{h}" if w == 1280 and h == 720 else "16:9",
                    "size": "1.5K",
                    "output_format": "png",
                    "target_size": [w, h],
                    "toneGuardrail": tone_guard,
                    "refs": [str(global_clean_path.relative_to(out_dir)).replace("\\", "/")],
                    "promptGuidance": (
                        "Dark silhouette/low-key shot: preserve >=75% deep ink shadows and rim contrast."
                        if float(tone_guard.get("black_under_35_pct", 0.0)) >= 75.0
                        else "Match reference anchor lighting, palette, and stylized title/logo artwork if present; exclude only bottom subtitles and corner watermark."
                    ),
                    "prompt": "",
                }
            )

        motion_mag = math.hypot(dx_net, dy_net) + abs(scale_ratio - 1.0) * 200.0
        if len(saved_anchors) > 1:
            archetype = "multi-pose-beat"
        elif flashes:
            archetype = "strobe-impact"
        elif abs(scale_ratio - 1.0) >= 0.04:
            archetype = "push-zoom"
        elif math.hypot(dx_net, dy_net) >= 10.0:
            archetype = "pan-track"
        else:
            archetype = "hold-panel"

        needs_decomp = bool(
            (end - start) >= 10
            and (motion_mag >= 14.0 or combined_fg_delta >= 6.0 or bool(fx_hints.get("pointFlares")))
        )
        decomp_score = combined_fg_delta * math.log1p(end - start) + motion_mag * 0.35 + (25.0 if fx_hints.get("pointFlares") else 0.0)
        decomp_stem: str | None = None
        if needs_decomp and saved_anchors:
            primary_stem = f"{shot_id}_a00_f{saved_anchors[0]['globalFrame']:03d}"
            decomp_stem = f"{primary_stem}_decomp"
            decomp_candidates.append(
                (
                    decomp_score,
                    s_idx,
                    {
                        "stem": decomp_stem,
                        "shotId": shot_id,
                        "globalFrame": saved_anchors[0]["globalFrame"],
                        "localFrame": saved_anchors[0]["localFrame"],
                        "role": "layer_decomposition",
                        "model": "seedream/5-5-layer-decomposition",
                        "image": f"assets_seedream/{primary_stem}.png",
                        "max_images": 3,
                    },
                )
            )
        shot_matches: list[dict[str, Any]] = []
        if matcher_mod is not None and matcher_assets and saved_anchors:
            anc_global = int(saved_anchors[0]["globalFrame"])
            f_obj = matcher_mod.prepare_frame(anc_global, frames[anc_global], 1200)
            cands = matcher_mod.rank_matches(f_obj, matcher_assets, ratio_threshold=0.78, minimum_matches=5)
            for cand in cands[:6]:
                item = cand.as_json(video_path, anc_global)
                item["asset"] = cand.asset.path.name
                item["path"] = str(cand.asset.path)
                shot_matches.append(item)
        if visual_cache and saved_anchors:
            cur_shot_num = s_idx + 1
            anchor_probes: list[tuple[int, int, np.ndarray, np.ndarray]] = []
            for anc in saved_anchors:
                ag = int(anc["globalFrame"])
                al = int(anc["localFrame"])
                a_sm = cv2.resize(frames_rgb[ag][: max(1, sub_y)], (64, 36), interpolation=cv2.INTER_AREA)
                a_vec = cv2.GaussianBlur(a_sm, (5, 5), 1.0).astype(np.float32).ravel()
                a_vec = a_vec - a_vec.mean()
                nrm = float(np.linalg.norm(a_vec))
                if nrm > 1e-6:
                    a_vec = a_vec / nrm
                a_hsv = cv2.cvtColor(a_sm, cv2.COLOR_RGB2HSV)
                a_hist = cv2.calcHist([a_hsv], [0, 1], None, [18, 16], [0, 180, 0, 256])
                cv2.normalize(a_hist, a_hist)
                anchor_probes.append((ag, al, a_vec, a_hist))

            by_name = {m["asset"]: m for m in shot_matches}
            vis_ranked = []
            for it, p_vecs, p_hists, asset_tag in visual_cache:
                best_row = None
                for ag, al, a_vec, a_hist in anchor_probes:
                    for p_vec, p_hist in zip(p_vecs, p_hists):
                        rgb_c = float(np.dot(a_vec, p_vec))
                        hist_c = float(cv2.compareHist(a_hist, p_hist, cv2.HISTCMP_CORREL))
                        vis_score = 0.65 * rgb_c + 0.35 * hist_c
                        if best_row is None or vis_score > best_row[0]:
                            best_row = (vis_score, rgb_c, hist_c, ag, al)
                if best_row is None:
                    continue
                vis_score, rgb_c, hist_c, ag, al = best_row
                same_tag = (asset_tag is not None and asset_tag == cur_shot_num)
                cross_tag = (asset_tag is not None and asset_tag != cur_shot_num)
                vis_ranked.append((vis_score + (0.28 if same_tag else (-0.35 if cross_tag and rgb_c < 0.72 else 0.0)), vis_score, rgb_c, hist_c, ag, al, asset_tag, it))
                if it["name"] in by_name:
                    m_obj = by_name[it["name"]]
                    m_obj["visualRgbCorr"] = round(rgb_c, 3)
                    m_obj["visualHistCorr"] = round(hist_c, 3)
                    m_obj["visualScore"] = round(vis_score, 3)
                    m_obj["matchedAnchorLocal"] = al
                    if asset_tag is not None:
                        m_obj["shotTag"] = asset_tag
            vis_ranked.sort(key=lambda row: row[0], reverse=True)
            for adj_s, vis_s, rgb_c, hist_c, ag, al, asset_tag, it in vis_ranked:
                same_tag = (asset_tag is not None and asset_tag == cur_shot_num)
                if (same_tag or (vis_s >= 0.42 and len([x for x in by_name.values() if x.get("confidence") == "visual_layout"]) < 5)) and it["name"] not in by_name:
                    cand_entry: dict[str, Any] = {
                        "rank": len(shot_matches),
                        "frame": ag,
                        "matchedAnchorLocal": al,
                        "asset": it["name"],
                        "path": it["path"],
                        "width": it.get("width"),
                        "height": it.get("height"),
                        "matches": 0,
                        "inliers": 0,
                        "confidence": "same_shot_tag" if same_tag else ("visual_layout" if vis_s >= 0.55 else "weak"),
                        "score": round(max(0.0, adj_s) * 50.0, 2),
                        "visualRgbCorr": round(rgb_c, 3),
                        "visualHistCorr": round(hist_c, 3),
                        "visualScore": round(vis_s, 3),
                    }
                    if asset_tag is not None:
                        cand_entry["shotTag"] = asset_tag
                    shot_matches.append(cand_entry)
                    by_name[it["name"]] = cand_entry
            # Sort same-shot & strong visual+ORB matches ahead of mismatched cross-shot edges
            def _rank_key(m: dict[str, Any]) -> tuple[int, int, float]:
                tag = m.get("shotTag") if m.get("shotTag") is not None else sa.extract_shot_tag(m.get("asset"))
                rgb_c = float(m.get("visualRgbCorr", 0.0))
                is_same = 1 if (tag is not None and tag == cur_shot_num) else 0
                is_cross_penalty = -1 if (tag is not None and tag != cur_shot_num and rgb_c < 0.72) else 0
                vis_ok = 1 if rgb_c >= 0.45 else 0
                return (
                    is_same if is_same else is_cross_penalty,
                    vis_ok,
                    float(m.get("visualScore", 0.0)) * 40.0 + float(m.get("inliers", 0)),
                )

            shot_matches.sort(key=_rank_key, reverse=True)

        # Calibrated shot color/contrast guardrail (computed on non-strobe body frames)
        strobe_set = {int(f) for f in invert_strobes}
        body_locals = [k for k in range(len(shot_rgb)) if k not in strobe_set] or list(range(len(shot_rgb)))
        sample_idx = sorted({body_locals[min(len(body_locals) - 1, int(round(u * (len(body_locals) - 1))))] for u in (0.15, 0.35, 0.55, 0.75, 0.9)})
        color_spec = compute_color_spec([shot_rgb[k] for k in sample_idx], sub_y)

        board_label = f"{shot_id} f{start}..{last} ({end - start}f) [{archetype}]"
        primary_clean = Path(saved_anchors[0]["cleanPath"]) if saved_anchors else (shot_dir / f"start_f{start:03d}.png")
        board_entries.append((board_label, primary_clean))

        hard_snaps_local = stage1.get("hard_snaps", {}).get(shot_id, [])
        motion_energy_profile = compute_motion_energy_profile(
            shot_frame_deltas,
            flash_locals=flash_locals,
            shot_holds=shot_holds,
            duration=end - start,
            param_mode=param_motion.get("mode"),
            hard_snaps_local=hard_snaps_local,
        )

        shots.append({
            "shotIndex": s_idx,
            "shotId": shot_id,
            "startFrame": start,
            "endFrameExclusive": end,
            "durationFrames": end - start,
            "startSec": round(start / fps, 3),
            "endSec": round(end / fps, 3),
            "paletteStart": palette_summary(frames[start]),
            "paletteMid": palette_summary(frames[mid]),
            "paletteEnd": palette_summary(frames[last]),
            "toneGuardrail": tone_guard,
            "colorSpec": color_spec,
            "recommendedArchetype": archetype,
            "needsLayerDecomp": needs_decomp,
            "decompLayerStem": decomp_stem,
            "hasIndependentFgMotion": has_indep_fg,
            "fgVsBgDeltaPx": combined_fg_delta,
            "fgBbox": fg_bbox,
            "fxHints": fx_hints,
            "colorRamp": ramp_hints.get("colorRamp"),
            "exposureRamp": ramp_hints.get("exposureRamp"),
            "wipeExit": wipe_hint,
            "holdsLocal": sorted(shot_holds),
            "evalLocal": eval_local,
            "hardSnapsLocal": hard_snaps_local,
            "flashBeats": flashes,
            "invertStrobes": invert_strobes,
            "poseAnchors": saved_anchors,
            "subSegments": sub_beats,
            "parametricMotion": _compact_pm(param_motion),
            "bgParametricMotion": _compact_pm(fg_bg_pm.get("bgParametricMotion")),
            "fgParametricMotion": _compact_pm(fg_bg_pm.get("fgParametricMotion")),
            "motionEnergyProfile": motion_energy_profile,
            "elementMotionSummary": {
                "relativeDeltaPx": pm_rel_delta,
                "relativeMotion": fg_bg_pm.get("relativeMotion"),
            },
            "matchedAssets": shot_matches,
            "cameraNetMotion": {
                "dxPx640": round(dx_net * (640.0 / max(1, w)), 2),
                "dyPx640": round(dy_net * (360.0 / max(1, h)), 2),
                "dxPxFull": dx_net,
                "dyPxFull": dy_net,
                "dScale": round(scale_ratio - 1.0, 4),
                "dRotDeg": rot_net,
            },
            "keyframesSparse": param_motion.get("keyframes", []),
            "bgKeyframesLocal": bg_sparse,
            "fgKeyframesLocal": fg_sparse,
            "bgKeyframesSparse": bg_sparse,
            "fgKeyframesSparse": fg_sparse,
            "folder": str(shot_dir),
        })

    # Keep highest-impact multi-plane shots within Wave-2 layer-decomposition credit budget;
    # remaining shots separate via $0 spot-cutout / type:'svg' / vfx_template overlays.
    skip_cloud = asset_pack is not None and not allow_cloud
    prepared_summary: dict[str, Any] | None = None
    if skip_cloud:
        for s in shots:
            s["decompLayerStem"] = None
        try:
            prepared_summary = sa.prepare_asset_pack_elements(
                asset_inventory,
                shots,
                out_dir,
                canvas_size=(w, h),
            )
            per_shot_prep = prepared_summary.get("perShot", {})
            for s in shots:
                if s["shotId"] in per_shot_prep:
                    s["preparedAssets"] = per_shot_prep[s["shotId"]]
        except Exception as prep_err:
            prepared_summary = {"error": str(prep_err), "perShot": {}, "splitAssets": {}}
        template_manifest = {
            "mode": "asset-pack-reuse",
            "cloudCallsSkipped": True,
            "assetPackDir": str(asset_pack),
            "assetInventory": asset_inventory,
            "preparedDir": prepared_summary.get("preparedDir") if prepared_summary else None,
            "outDir": "assets_seedream",
            "targetSize": [w, h],
            "items": [],
        }
        (out_dir / "asset_pack_matches.json").write_text(
            json.dumps(
                {
                    "assetPackDir": str(asset_pack),
                    "inventory": asset_inventory,
                    "preparedAssets": prepared_summary,
                    "shotMatches": {s["shotId"]: s["matchedAssets"] for s in shots},
                },
                indent=2,
                ensure_ascii=False,
            ),
            encoding="utf-8",
        )
    else:
        selected_decomp = sorted(decomp_candidates, key=lambda item: item[0], reverse=True)[:12]
        selected_indices = {s_idx for _, s_idx, _ in selected_decomp}
        for s in shots:
            if s["shotIndex"] not in selected_indices:
                s["decompLayerStem"] = None
        for _, _, item in sorted(selected_decomp, key=lambda it: it[1]):
            seedream_items.append(item)
        template_manifest = {
            "mode": "cloud-seedream",
            "cloudCallsSkipped": False,
            "outDir": "assets_seedream",
            "targetSize": [w, h],
            "items": seedream_items,
        }

    make_board(board_entries, out_dir / "shots_board.jpg", cols=4)
    (out_dir / "seedream_manifest_template.json").write_text(
        json.dumps(template_manifest, indent=2, ensure_ascii=False), encoding="utf-8"
    )
    audio = extract_audio_and_beats(video_path, out_dir, fps, total)

    report = {
        "sourceVideo": str(video_path),
        "width": w,
        "height": h,
        "fps": fps,
        "totalFrames": total,
        "durationSec": round(total / fps, 3),
        "cutThreshold": cut_thresh,
        "subY": sub_y,
        "watermark": {"corner": wm_info[0], "size": list(wm_info[1])} if wm_info else None,
        "stage1PlanPath": str(stage1_path),
        "cleanAnchorsDir": str(clean_anchors_dir),
        "seedreamTemplatePath": str(out_dir / "seedream_manifest_template.json"),
        "assetPackDir": str(asset_pack) if asset_pack else None,
        "assetInventory": asset_inventory,
        "preparedAssetsDir": prepared_summary.get("preparedDir") if prepared_summary else None,
        "shotCount": len(shots),
        "audio": audio,
        "shots": shots,
    }
    report_path = out_dir / "deconstruction.json"
    report_path.write_text(json.dumps(report, indent=2, ensure_ascii=False), encoding="utf-8")
    return report


def main() -> None:
    parser = argparse.ArgumentParser(description="Deconstruct reference video into shots, camera curves, beats, and contact sheets.")
    parser.add_argument("video", type=Path)
    parser.add_argument("--out", "-o", type=Path, required=True)
    parser.add_argument("--cut-thresh", type=float, default=0.22)
    parser.add_argument("--min-shot-frames", type=int, default=6)
    parser.add_argument("--asset-pack", type=Path, default=None, help="Optional folder of pre-existing clean artwork ($0 cloud reuse mode).")
    parser.add_argument("--allow-cloud", action="store_true", help="Keep Seedream template items even when --asset-pack is supplied.")
    args = parser.parse_args()
    report = deconstruct(
        args.video.resolve(),
        args.out.resolve(),
        cut_thresh=args.cut_thresh,
        min_shot_frames=args.min_shot_frames,
        asset_pack=args.asset_pack,
        allow_cloud=args.allow_cloud,
    )
    print(json.dumps({
        "shotCount": report["shotCount"],
        "totalFrames": report["totalFrames"],
        "fps": report["fps"],
        "hasAudio": report["audio"].get("hasAudio", False),
        "onsetCount": len(report["audio"].get("onsetFrames", [])),
        "shots": [
            {
                "shotIndex": s["shotIndex"],
                "range": f"{s['startFrame']}..{s['endFrameExclusive'] - 1}",
                "frames": s["durationFrames"],
                "netMotion": s["cameraNetMotion"],
            }
            for s in report["shots"]
        ],
    }, indent=2, ensure_ascii=False))


if __name__ == "__main__":
    main()
