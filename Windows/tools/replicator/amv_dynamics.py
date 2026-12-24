"""Generic AMV velocity-curve analysis, shutter motion blur, impact shake, and crisp duotone silhouette layering."""

from __future__ import annotations

import argparse
import json
import math
import subprocess
import wave
from pathlib import Path
from typing import Any, Callable, Sequence

import cv2
import numpy as np


def analyze_reference_dynamics(frames_rgb: Sequence[np.ndarray]) -> dict:
    """Measure frame-by-frame optical-flow speed spikes, holds, and luma/crimson beat drops.

    Returns a JSON-serializable summary usable to drive speed-graph keyframes,
    shutter motion blur intensity, cut-point impact shake, and stepped hold cadence.
    """
    n = len(frames_rgb)
    if n == 0:
        return {"frameCount": 0, "frames": [], "whipFrames": [], "holdFrames": [], "colorDropFrames": []}

    records: list[dict] = []
    prev_g = None
    for i, fr in enumerate(frames_rgb):
        small = cv2.resize(fr, (320, 180), interpolation=cv2.INTER_AREA)
        g = cv2.cvtColor(small, cv2.COLOR_RGB2GRAY)
        luma = float(np.mean(g))
        red_excess = float(np.mean(small[..., 0].astype(np.float32) - small[..., 1].astype(np.float32)))
        if prev_g is not None:
            flow = cv2.calcOpticalFlowFarneback(prev_g, g, None, 0.5, 3, 15, 3, 5, 1.2, 0)
            mag = np.hypot(flow[..., 0], flow[..., 1])
            flow50 = float(np.median(mag))
            flow90 = float(np.percentile(mag, 90))
            diff = float(np.mean(np.abs(g.astype(np.float32) - prev_g.astype(np.float32))))
        else:
            flow50 = flow90 = diff = 0.0
        prev_g = g
        records.append({
            "frame": i,
            "luma": round(luma, 2),
            "redExcess": round(red_excess, 2),
            "diff": round(diff, 2),
            "flow50": round(flow50, 3),
            "flow90": round(flow90, 3),
        })

    flow90_vals = np.array([r["flow90"] for r in records], dtype=np.float32)
    whip_thresh = max(4.5, float(np.median(flow90_vals)) * 2.5) if n >= 5 else 4.5
    whip_frames = [r["frame"] for r in records if r["flow90"] >= whip_thresh]
    hold_frames = [r["frame"] for r in records if r["frame"] > 0 and r["diff"] <= 0.35 and r["flow90"] <= 0.25]

    color_drop_frames: list[int] = []
    for i in range(1, n):
        d_red = abs(records[i]["redExcess"] - records[i - 1]["redExcess"])
        d_luma = abs(records[i]["luma"] - records[i - 1]["luma"])
        if d_red >= 8.0 or d_luma >= 14.0:
            color_drop_frames.append(i)

    return {
        "frameCount": n,
        "whipThreshold": round(whip_thresh, 3),
        "whipFrames": whip_frames,
        "holdFrames": hold_frames,
        "colorDropFrames": color_drop_frames,
        "frames": records,
    }


def eval_piecewise_smooth(t: float, knots: Sequence[tuple[float, float]]) -> float:
    """Evaluate a cubic-eased piecewise speed-graph curve defined by (frame, value) knots."""
    if not knots:
        return 0.0
    if t <= knots[0][0]:
        return float(knots[0][1])
    if t >= knots[-1][0]:
        return float(knots[-1][1])
    for i in range(len(knots) - 1):
        t0, v0 = knots[i]
        t1, v1 = knots[i + 1]
        if t0 <= t <= t1:
            u = (t - t0) / max(1e-6, t1 - t0)
            u_s = u * u * (3.0 - 2.0 * u)
            return float(v0 + (v1 - v0) * u_s)
    return float(knots[-1][1])


def compute_impact_shake(
    dt: float,
    amp_xy: float = 10.0,
    amp_rot: float = 1.4,
    decay: float = 0.95,
) -> tuple[float, float, float]:
    """Return damped (dx, dy, rot_deg) micro-shake triggered on a cut or beat impact (dt >= 0)."""
    if dt < 0.0 or dt > 6.0:
        return 0.0, 0.0, 0.0
    env = math.exp(-dt * decay)
    dx = amp_xy * env * math.sin(dt * 3.7 + 0.4)
    dy = amp_xy * 0.85 * env * math.cos(dt * 4.3)
    rot = amp_rot * env * math.sin(dt * 3.1)
    return float(dx), float(dy), float(rot)


def render_shutter_blur(
    render_fn: Callable[[float], np.ndarray],
    f_center: float,
    velocity_hint: float,
    shutter_angle: float = 0.65,
    max_samples: int = 5,
) -> np.ndarray:
    """Render silky triangular-weighted sub-frame shutter motion blur during fast velocity spikes.

    Stays single-sample razor sharp whenever velocity_hint < 0.04 (hard brake / hold frames).
    """
    if velocity_hint < 0.04 or shutter_angle <= 0.0:
        return render_fn(f_center)
    hi = max(3, int(max_samples))
    mid = max(3, min(hi, 5))
    lo = 3
    n_samples = hi if velocity_hint > 0.14 else (mid if velocity_hint > 0.07 else lo)
    first = render_fn(f_center)
    acc = np.zeros(first.shape, dtype=np.float32)
    half_span = 0.5 * shutter_angle
    w_sum = 0.0
    for k in range(n_samples):
        frac = (k / (n_samples - 1)) - 0.5
        w = 1.0 - 0.55 * abs(frac * 2.0)
        sample = first if abs(frac) < 1e-6 else render_fn(f_center + frac * 2.0 * half_span)
        acc += sample.astype(np.float32) * w
        w_sum += w
    return np.clip(acc / w_sum, 0, 255).astype(np.uint8)


def extract_duotone_silhouette_layers(
    art_rgb: np.ndarray,
    fg_alpha: np.ndarray,
    chroma_channel: int = 0,
    threshold: float = 38.0,
    ramp: float = 48.0,
    seal_radius: int = 15,
) -> tuple[np.ndarray, np.ndarray]:
    """Extract a crisp hard-edged graphic color-on-black silhouette mask without inpainting fog.

    Returns (silhouette_mask_f32 [0..1], clean_bg_rgb) with the red/chroma-touching perimeter
    under fg_alpha sealed cleanly so independent foreground/background zoom never reveals
    a hollow dark outline ring.
    """
    h, w = art_rgb.shape[:2]
    other_idx = [c for c in range(3) if c != chroma_channel]
    other_max = np.maximum(art_rgb[..., other_idx[0]], art_rgb[..., other_idx[1]]).astype(np.float32)
    chroma_diff = art_rgb[..., chroma_channel].astype(np.float32) - other_max
    raw_mask = np.clip((chroma_diff - threshold) / max(1.0, ramp), 0.0, 1.0)

    k_fg = cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (seal_radius, seal_radius))
    k_near = cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (seal_radius + 4, seal_radius + 4))
    fg_dil = cv2.dilate((fg_alpha > 35).astype(np.uint8), k_fg) > 0
    near_chroma = cv2.dilate((raw_mask > 0.45).astype(np.uint8), k_near) > 0

    sealed = raw_mask.copy()
    sealed[fg_dil & near_chroma] = 1.0

    # Build clean pure graphic RGB plate using median vivid color of chroma pixels
    vivid = art_rgb[raw_mask > 0.7]
    if len(vivid) > 0:
        base_col = np.median(vivid, axis=0).astype(np.float32)
    else:
        base_col = np.array([240.0, 4.0, 10.0], dtype=np.float32)
    bg_rgb = np.clip(sealed[..., None] * base_col[None, None, :], 0, 255).astype(np.uint8)
    return sealed.astype(np.float32), bg_rgb


def extract_temporal_signals(frames_rgb: Sequence[np.ndarray]) -> dict:
    """Extract per-frame temporal motion, affine camera trajectory, stepped hold cadence,
    non-rigid local animation residual, shadow/chroma evolution, and outer backdrop motion.

    Designed to make temporal rhythm, stepped 2s cadence, beat jolts, transitions, and
    dynamic background/shadow eruptions explicitly measurable and auditable.
    """
    n = len(frames_rgb)
    if n == 0:
        return {
            "frameCount": 0,
            "speed": [],
            "tx": [],
            "ty": [],
            "camTx": [],
            "camTy": [],
            "camScaleD": [],
            "diffMean": [],
            "nonRigid": [],
            "holdMask": [],
            "jerk": [],
            "chromaPct": [],
            "chromaDelta": [],
            "bgDelta": [],
            "shakeBeats": [],
        }

    h_s, w_s = 180, 320
    orig_h, orig_w = frames_rgb[0].shape[:2]
    scale_x_to_full = orig_w / float(w_s)
    scale_y_to_full = orig_h / float(h_s)
    # Outer perimeter backdrop ring (top 24% + left/right 18% strips, excluding bottom subtitle zone)
    ring = np.zeros((h_s, w_s), dtype=bool)
    ring[:int(h_s * 0.24), :] = True
    ring[:int(h_s * 0.82), :int(w_s * 0.18)] = True
    ring[:int(h_s * 0.82), int(w_s * 0.82):] = True

    speed = [0.0] * n
    tx = [0.0] * n
    ty = [0.0] * n
    cam_tx = [0.0] * n
    cam_ty = [0.0] * n
    cam_sc = [0.0] * n
    diff_mean = [0.0] * n
    non_rigid = [0.0] * n
    hold_mask = [False] * n
    chroma_pct = [0.0] * n
    chroma_delta = [0.0] * n
    bg_delta = [0.0] * n

    prev_g = None
    prev_cmask = None
    for i, fr in enumerate(frames_rgb):
        small = cv2.resize(fr, (w_s, h_s), interpolation=cv2.INTER_AREA)
        g = cv2.cvtColor(small, cv2.COLOR_RGB2GRAY)
        # Vivid chroma accent mask (captures crimson drop-shadows, graphic wipes, etc.)
        r_ch = small[..., 0].astype(np.int16)
        other = np.maximum(small[..., 1], small[..., 2]).astype(np.int16)
        cmask = ((r_ch - other) > 42).astype(np.float32)
        chroma_pct[i] = round(float(np.mean(cmask) * 100.0), 3)

        if prev_g is not None:
            diff_g = np.abs(g.astype(np.float32) - prev_g.astype(np.float32))
            mad = float(np.mean(diff_g))
            diff_mean[i] = round(mad, 3)
            bg_delta[i] = round(float(np.mean(diff_g[ring])), 3)
            chroma_delta[i] = round(float(np.mean(np.abs(cmask - prev_cmask)) * 100.0), 3)

            if mad <= 0.45:
                # Exact or near-exact held frame (anime/comic stepped cadence)
                hold_mask[i] = True
                non_rigid[i] = round(mad, 3)
            else:
                flow = cv2.calcOpticalFlowFarneback(prev_g, g, None, 0.5, 3, 15, 3, 5, 1.2, 0)
                mag = np.hypot(flow[..., 0], flow[..., 1])
                sp = float(np.percentile(mag, 90))
                speed[i] = round(sp, 3)
                tx[i] = round(float(np.median(flow[..., 0])), 3)
                ty[i] = round(float(np.median(flow[..., 1])), 3)
                if sp <= 0.25 and mad <= 0.65:
                    hold_mask[i] = True

                # Robust sparse-LK RANSAC affine estimate to separate camera shift vs local animation
                nr = mad
                pts = cv2.goodFeaturesToTrack(prev_g, maxCorners=140, qualityLevel=0.015, minDistance=10)
                if pts is not None and len(pts) >= 6:
                    pts2, st, _ = cv2.calcOpticalFlowPyrLK(prev_g, g, pts, None)
                    ok = (st.ravel() == 1)
                    if int(ok.sum()) >= 6:
                        M, _ = cv2.estimateAffinePartial2D(
                            pts[ok], pts2[ok], method=cv2.RANSAC, ransacReprojThreshold=1.5
                        )
                        if M is not None:
                            sc_d = float(math.hypot(M[0, 0], M[0, 1]) - 1.0)
                            ctx = float(M[0, 2] + (M[0, 0] - 1.0) * (w_s * 0.5) + M[0, 1] * (h_s * 0.5))
                            cty = float(M[1, 2] + M[1, 0] * (w_s * 0.5) + (M[1, 1] - 1.0) * (h_s * 0.5))
                            cam_tx[i] = round(ctx * scale_x_to_full, 2)
                            cam_ty[i] = round(cty * scale_y_to_full, 2)
                            cam_sc[i] = round(sc_d, 5)
                            warped = cv2.warpAffine(prev_g, M, (w_s, h_s), borderMode=cv2.BORDER_REPLICATE)
                            nr = float(np.mean(np.abs(g.astype(np.float32) - warped.astype(np.float32))))
                non_rigid[i] = round(nr, 3)
        prev_g = g
        prev_cmask = cmask

    # High-frequency camera shake / acceleration jerk
    jerk = [0.0] * n
    for i in range(1, n):
        dtx = abs(tx[i] - tx[i - 1])
        dty = abs(ty[i] - ty[i - 1])
        dv = abs(speed[i] - speed[i - 1])
        jerk[i] = round(float(dtx + dty + 0.55 * dv), 3)

    # Detect distinct beat-shake impulses (local peaks separated by >= 3 frames)
    jerk_arr = np.array(jerk, dtype=np.float32)
    j_thresh = max(1.8, float(np.median(jerk_arr)) * 2.2) if n >= 5 else 1.8
    shake_beats: list[dict] = []
    last_peak = -10
    for i in range(1, n - 1):
        if jerk[i] >= j_thresh and jerk[i] >= jerk[i - 1] and jerk[i] >= jerk[i + 1]:
            if i - last_peak >= 3:
                amp_xy = round(min(22.0, max(5.0, jerk[i] * 2.2)), 2)
                amp_rot = round(min(2.8, max(0.5, jerk[i] * 0.28)), 2)
                shake_beats.append({"frame": i, "jerk": jerk[i], "ampXY": amp_xy, "ampRot": amp_rot})
                last_peak = i

    return {
        "frameCount": n,
        "speed": speed,
        "tx": tx,
        "ty": ty,
        "camTx": cam_tx,
        "camTy": cam_ty,
        "camScaleD": cam_sc,
        "diffMean": diff_mean,
        "nonRigid": non_rigid,
        "holdMask": hold_mask,
        "jerk": jerk,
        "chromaPct": chroma_pct,
        "chromaDelta": chroma_delta,
        "bgDelta": bg_delta,
        "shakeBeats": shake_beats,
    }


def _safe_corr(a: Sequence[float], b: Sequence[float]) -> float:
    x = np.asarray(a, dtype=np.float64)
    y = np.asarray(b, dtype=np.float64)
    if x.size < 3 or y.size < 3:
        return 0.0
    m = min(x.size, y.size)
    x, y = x[:m], y[:m]
    sx, sy = float(np.std(x)), float(np.std(y))
    if sx < 1e-6 or sy < 1e-6:
        return 0.0
    return float(np.corrcoef(x, y)[0, 1])


def render_motion_audit_chart(
    ref_sig: dict,
    cand_sig: dict,
    summary: dict,
    out_path: str | Path,
    shots: Sequence[dict] | None = None,
) -> Path:
    """Render a 4-track temporal diagnostic chart comparing REF (red) vs CAND (cyan)."""
    w, h = 1280, 880
    canvas = np.full((h, w, 3), (18, 20, 26), dtype=np.uint8)
    n = max(1, min(int(ref_sig["frameCount"]), int(cand_sig["frameCount"])))

    # Header banner (BGR for cv2)
    passed = bool(summary.get("temporalGatePass", False))
    banner_col = (72, 138, 26) if passed else (48, 38, 195)
    cv2.rectangle(canvas, (0, 0), (w, 54), banner_col, -1)
    status_txt = "TEMPORAL GATE: PASS" if passed else f"TEMPORAL GATE: FAIL  ({', '.join(summary.get('flags', []))})"
    cv2.putText(canvas, status_txt[:115], (18, 36), cv2.FONT_HERSHEY_SIMPLEX, 0.78, (255, 255, 255), 2, cv2.LINE_AA)
    cv2.putText(canvas, "RED = REF   |   CYAN = CAND", (w - 310, 35), cv2.FONT_HERSHEY_SIMPLEX, 0.62, (245, 245, 245), 2, cv2.LINE_AA)

    tracks = [
        ("1. Optical-Flow Speed v(t) [whips vs holds]", "speed",
         f"ratio={summary['speedRatio']:.2f}x  corr={summary['speedCorr']:.2f}"),
        ("2. Camera Shake / Jerk(t) [beat rhythm & impacts]", "jerk",
         f"ratio={summary['jerkRatio']:.2f}x  beatRecall={summary['shakeBeatRecall']:.0%}"),
        ("3. Shadow / Vivid-Chroma Delta(t) [detects static shadows!]", "chromaDelta",
         f"ratio={summary['chromaChangeRatio']:.2f}x  corr={summary['chromaChangeCorr']:.2f}"),
        ("4. Outer Backdrop Motion bgDelta(t) [detects static sky/bg]", "bgDelta",
         f"ratio={summary['bgChangeRatio']:.2f}x  corr={summary['bgChangeCorr']:.2f}"),
    ]

    pad_l, pad_r = 62, 24
    plot_w = w - pad_l - pad_r
    panel_h = 186
    top0 = 66

    # Collect failed shot intervals for subtle crimson background shading
    failed_spans: list[tuple[int, int]] = []
    for sr in summary.get("perShot", []):
        if sr.get("flags"):
            failed_spans.append((int(sr["start"]), int(sr["end"])))

    for idx, (title, key, subtitle) in enumerate(tracks):
        y0 = top0 + idx * (panel_h + 14)
        y1 = y0 + panel_h
        cv2.rectangle(canvas, (pad_l, y0 + 24), (pad_l + plot_w, y1 - 14), (28, 31, 40), -1)
        cv2.rectangle(canvas, (pad_l, y0 + 24), (pad_l + plot_w, y1 - 14), (60, 66, 82), 1)

        # Shade flagged shot intervals
        for fs, fe in failed_spans:
            x_s = pad_l + int(round((fs / max(1, n - 1)) * plot_w))
            x_e = pad_l + int(round((fe / max(1, n - 1)) * plot_w))
            cv2.rectangle(canvas, (x_s, y0 + 25), (max(x_s + 2, x_e), y1 - 15), (48, 24, 30), -1)

        # Draw shot boundaries & frame ticks
        if shots:
            for sh in shots:
                xs = pad_l + int(round((int(sh["start"]) / max(1, n - 1)) * plot_w))
                cv2.line(canvas, (xs, y0 + 24), (xs, y1 - 14), (78, 84, 102), 1, cv2.LINE_AA)
                if idx == 0:
                    cv2.putText(canvas, str(sh.get("id", f"f{sh['start']}")), (xs + 4, y0 + 40),
                                cv2.FONT_HERSHEY_SIMPLEX, 0.45, (185, 195, 215), 1, cv2.LINE_AA)

        ref_vals = np.asarray(ref_sig[key][:n], dtype=np.float32)
        cand_vals = np.asarray(cand_sig[key][:n], dtype=np.float32)
        ymax = max(1.0, float(np.percentile(np.concatenate([ref_vals, cand_vals]), 98)) * 1.18, float(np.max(ref_vals)) * 1.05)

        py0, py1 = y0 + 28, y1 - 18
        ph = max(10, py1 - py0)

        def _pts(vals: np.ndarray) -> np.ndarray:
            xs = pad_l + np.round(np.arange(n) / max(1, n - 1) * plot_w).astype(np.int32)
            ys = py1 - np.clip(vals / ymax, 0.0, 1.0) * ph
            return np.stack([xs, ys.astype(np.int32)], axis=1).reshape(-1, 1, 2)

        cv2.polylines(canvas, [_pts(ref_vals)], False, (70, 75, 255), 2, cv2.LINE_AA)   # BGR red-orange for REF
        cv2.polylines(canvas, [_pts(cand_vals)], False, (255, 225, 40), 2, cv2.LINE_AA)  # BGR cyan for CAND

        cv2.putText(canvas, title, (pad_l, y0 + 17), cv2.FONT_HERSHEY_SIMPLEX, 0.56, (235, 240, 250), 1, cv2.LINE_AA)
        cv2.putText(canvas, subtitle, (w - 370, y0 + 17), cv2.FONT_HERSHEY_SIMPLEX, 0.52, (165, 230, 255), 1, cv2.LINE_AA)
        cv2.putText(canvas, f"{ymax:.1f}", (8, py0 + 12), cv2.FONT_HERSHEY_SIMPLEX, 0.42, (150, 160, 180), 1, cv2.LINE_AA)
        cv2.putText(canvas, "0", (28, py1), cv2.FONT_HERSHEY_SIMPLEX, 0.42, (150, 160, 180), 1, cv2.LINE_AA)

    # Frame index ruler at bottom
    step_f = max(5, (n // 12 // 5) * 5 or 10)
    for f in range(0, n, step_f):
        xf = pad_l + int(round((f / max(1, n - 1)) * plot_w))
        cv2.putText(canvas, f"f{f:03d}", (xf - 12, h - 10), cv2.FONT_HERSHEY_SIMPLEX, 0.44, (175, 185, 205), 1, cv2.LINE_AA)

    out_p = Path(out_path)
    out_p.parent.mkdir(parents=True, exist_ok=True)
    # Note: canvas is BGR for cv2.imwrite
    cv2.imwrite(str(out_p), canvas)
    return out_p


def _count_border_smear_frames(frames_rgb: Sequence[np.ndarray]) -> int:
    """Count frames exhibiting artificial BORDER_REPLICATE barcode smear stripes along top/bottom/sides."""
    smeared = 0
    for fr in frames_rgb:
        g = cv2.cvtColor(fr, cv2.COLOR_RGB2GRAY).astype(np.float32)
        h, w = g.shape[:2]
        band = min(20, max(10, h // 32))
        # Check top & bottom horizontal bands: high horizontal variance (stripes) + near-zero vertical diff (repeated rows)
        found = False
        for strip in (g[:band, :], g[h - band:, :]):
            if float(np.std(strip.mean(axis=0))) >= 22.0 and float(np.mean(np.abs(np.diff(strip, axis=0)))) <= 0.85:
                found = True
                break
        if not found:
            band_x = min(20, max(10, w // 48))
            for strip in (g[:, :band_x], g[:, w - band_x:]):
                if float(np.std(strip.mean(axis=1))) >= 22.0 and float(np.mean(np.abs(np.diff(strip, axis=1)))) <= 0.85:
                    found = True
                    break
        if found:
            smeared += 1
    return smeared


def audit_temporal_fidelity(
    ref_frames: Sequence[np.ndarray],
    cand_frames: Sequence[np.ndarray],
    out_plot_path: str | Path | None = None,
    shots: Sequence[dict] | None = None,
) -> dict:
    """Compare temporal velocity, beat-shake rhythm, shadow/chroma evolution, and backdrop motion.

    Catches the exact failures invisible in static keyframe contact sheets:
      - STATIC_SHADOW_OR_CHROMA: shadows/red layers glued static when REF evolves.
      - WEAK_SHAKE_RHYTHM: missing beat shakes / overly damped jerk.
      - FLAT_PACING: linear drift replacing AMV whips and holds.
      - STATIC_BACKGROUND: frozen sky/backdrop when REF backdrop moves.
    """
    n = min(len(ref_frames), len(cand_frames))
    ref_sig = extract_temporal_signals(ref_frames[:n])
    cand_sig = extract_temporal_signals(cand_frames[:n])

    ref_sp = np.asarray(ref_sig["speed"], dtype=np.float32)
    cand_sp = np.asarray(cand_sig["speed"], dtype=np.float32)
    ref_jk = np.asarray(ref_sig["jerk"], dtype=np.float32)
    cand_jk = np.asarray(cand_sig["jerk"], dtype=np.float32)
    ref_cd = np.asarray(ref_sig["chromaDelta"], dtype=np.float32)
    cand_cd = np.asarray(cand_sig["chromaDelta"], dtype=np.float32)
    ref_cp = np.asarray(ref_sig["chromaPct"], dtype=np.float32)
    cand_cp = np.asarray(cand_sig["chromaPct"], dtype=np.float32)
    ref_bg = np.asarray(ref_sig["bgDelta"], dtype=np.float32)
    cand_bg = np.asarray(cand_sig["bgDelta"], dtype=np.float32)
    ref_dm = np.asarray(ref_sig["diffMean"], dtype=np.float32)
    cand_dm = np.asarray(cand_sig["diffMean"], dtype=np.float32)
    ref_ctx = np.asarray(ref_sig["camTx"], dtype=np.float32)
    cand_ctx = np.asarray(cand_sig["camTx"], dtype=np.float32)
    ref_cty = np.asarray(ref_sig["camTy"], dtype=np.float32)
    cand_cty = np.asarray(cand_sig["camTy"], dtype=np.float32)
    ref_nr = np.asarray(ref_sig["nonRigid"], dtype=np.float32)
    cand_nr = np.asarray(cand_sig["nonRigid"], dtype=np.float32)
    ref_holds = np.asarray(ref_sig["holdMask"], dtype=bool)

    # Pixel-artifact check: artificial BORDER_REPLICATE smear stripes on candidate edges (not present in REF)
    ref_smear_cnt = _count_border_smear_frames(ref_frames[:n])
    cand_smear_cnt = _count_border_smear_frames(cand_frames[:n])
    edge_smear_excess = max(0, cand_smear_cnt - ref_smear_cnt)

    speed_ratio = float(np.mean(cand_sp) / max(1e-4, float(np.mean(ref_sp)))) if n > 1 else 1.0
    jerk_ratio = float(np.mean(cand_jk) / max(1e-4, float(np.mean(ref_jk)))) if n > 1 else 1.0
    chroma_ratio = float(np.mean(cand_cd) / max(1e-4, float(np.mean(ref_cd)))) if float(np.mean(ref_cd)) > 0.15 else 1.0
    bg_ratio = float(np.mean(cand_bg) / max(1e-4, float(np.mean(ref_bg)))) if float(np.mean(ref_bg)) > 0.25 else 1.0

    speed_corr = _safe_corr(ref_sp, cand_sp)
    chroma_corr = _safe_corr(ref_cd, cand_cd)
    chroma_pct_corr = _safe_corr(ref_cp, cand_cp)
    bg_corr = _safe_corr(ref_bg, cand_bg)
    tx_corr = _safe_corr(ref_ctx, cand_ctx)
    ty_corr = _safe_corr(ref_cty, cand_cty)

    # Anti-Goodhart check 1: Hold-frame stillness (prevent fake continuous jitter/flicker on crisp held frames)
    hold_idxs = [i for i in range(1, n) if bool(ref_holds[i])]
    hold_jitter_count = sum(1 for i in hold_idxs if float(cand_dm[i]) > 3.2)
    hold_still_ratio = float(1.0 - hold_jitter_count / len(hold_idxs)) if hold_idxs else 1.0

    # Beat-shake recall: for every strong REF shake beat, did CAND produce >= 40% of REF jerk within ±1 frame?
    ref_beats = ref_sig["shakeBeats"]
    matched_beats = 0
    for b in ref_beats:
        f = int(b["frame"])
        win = cand_jk[max(0, f - 1):min(n, f + 2)]
        if win.size and float(np.max(win)) >= max(1.2, float(b["jerk"]) * 0.40):
            matched_beats += 1
    shake_recall = float(matched_beats / len(ref_beats)) if ref_beats else 1.0

    # Per-shot temporal audit
    shot_list = list(shots) if shots else [{"id": "FULL", "start": 0, "end": max(0, n - 1)}]
    per_shot: list[dict] = []
    flags: list[str] = []

    if speed_ratio < 0.50 or speed_corr < 0.35:
        flags.append("FLAT_PACING")
    if jerk_ratio < 0.45 or (len(ref_beats) >= 2 and shake_recall < 0.50):
        flags.append("WEAK_SHAKE_RHYTHM")
    if len(hold_idxs) >= 6 and hold_still_ratio < 0.55:
        flags.append("HOLD_FRAME_JITTER")
    if edge_smear_excess >= 3:
        flags.append("EDGE_SMEAR_UNDERFLOW")

    static_shadow_shots: list[str] = []
    static_bg_shots: list[str] = []
    premature_reveal_shots: list[str] = []
    misaligned_motion_shots: list[str] = []
    rigid_cardboard_shots: list[str] = []
    teleport_jump_count = 0
    excess_reversals = 0

    for sh in shot_list:
        s = max(0, int(sh["start"]))
        e = min(n - 1, int(sh["end"]))
        if e - s < 2:
            continue
        # Exclude cut frame s itself so interior shot dynamics are measured cleanly
        sl = slice(s + 1, e + 1)
        r_sp_m, c_sp_m = float(np.mean(ref_sp[sl])), float(np.mean(cand_sp[sl]))
        r_jk_m, c_jk_m = float(np.mean(ref_jk[sl])), float(np.mean(cand_jk[sl]))
        r_cd_m, c_cd_m = float(np.mean(ref_cd[sl])), float(np.mean(cand_cd[sl]))
        r_bg_m, c_bg_m = float(np.mean(ref_bg[sl])), float(np.mean(cand_bg[sl]))
        shot_sp_corr = _safe_corr(ref_sp[sl], cand_sp[sl]) if (e - s) >= 6 else 1.0

        # Anti-Goodhart check 3: Detect seizure teleport jumps (e.g. +-20px back-and-forth hacks)
        # and excess unmotivated direction reversals (e.g. non-integrated raw camTx velocity-as-position)
        shot_teleports = 0
        shot_reversals = 0
        prev_cv: tuple[float, float] | None = None
        prev_rv: tuple[float, float] | None = None
        for fi in range(s + 2, e):
            c_step = math.hypot(float(cand_ctx[fi]), float(cand_cty[fi]))
            r_step = math.hypot(float(ref_ctx[fi]), float(ref_cty[fi]))
            if c_step >= 18.0 and c_step > max(18.0, r_step * 2.4):
                shot_teleports += 1
            if c_step >= 4.0:
                if prev_cv is not None:
                    dot_c = prev_cv[0] * float(cand_ctx[fi]) + prev_cv[1] * float(cand_cty[fi])
                    norm_c = math.hypot(*prev_cv) * c_step
                    cos_c = dot_c / max(1e-6, norm_c)
                    ref_rev = False
                    if prev_rv is not None and r_step >= 3.0:
                        dot_r = prev_rv[0] * float(ref_ctx[fi]) + prev_rv[1] * float(ref_cty[fi])
                        cos_r = dot_r / max(1e-6, math.hypot(*prev_rv) * r_step)
                        ref_rev = cos_r < -0.35
                    if cos_c < -0.55 and not ref_rev:
                        shot_reversals += 1
                prev_cv = (float(cand_ctx[fi]), float(cand_cty[fi]))
            if r_step >= 3.0:
                prev_rv = (float(ref_ctx[fi]), float(ref_cty[fi]))
        teleport_jump_count += shot_teleports
        # Only count direction reversals on genuine camera/subject shots (not high-jerk abstract texture/stripe flashes)
        if r_jk_m < 4.0:
            excess_reversals += shot_reversals

        s_flags: list[str] = []
        if r_sp_m >= 1.2 and (c_sp_m / max(1e-4, r_sp_m)) < 0.42:
            s_flags.append("FLAT_SHOT_SPEED")
        if r_jk_m >= 1.0 and (c_jk_m / max(1e-4, r_jk_m)) < 0.38:
            s_flags.append("MISSING_SHOT_SHAKE")
        # Active shadow / red chroma evolution in REF, flat in CAND -> caught!
        if r_cd_m >= 0.45 and (c_cd_m / max(1e-4, r_cd_m)) < 0.40:
            s_flags.append("STATIC_SHADOW_OR_CHROMA")
            static_shadow_shots.append(str(sh.get("id", f"f{s}-{e}")))
        if r_bg_m >= 1.2 and (c_bg_m / max(1e-4, r_bg_m)) < 0.35:
            s_flags.append("STATIC_BACKGROUND")
            static_bg_shots.append(str(sh.get("id", f"f{s}-{e}")))
        # Anti-Goodhart check 2: Strict chroma/shadow reveal onset timing (blocks minRadius=0.86 hacks!)
        if e - s >= 12:
            q1_end = s + max(3, (e - s) // 3)
            q3_start = s + max(q1_end - s + 1, (2 * (e - s)) // 3)
            r_early = float(np.median(ref_cp[s:q1_end]))
            r_late = float(np.median(ref_cp[q3_start:e + 1]))
            c_early = float(np.median(cand_cp[s:q1_end]))
            c_late = float(np.median(cand_cp[q3_start:e + 1]))
            if (r_late - r_early) >= 6.0 and (c_late - c_early) < (r_late - r_early) * 0.55:
                s_flags.append("PREMATURE_OR_STATIC_REVEAL")
                premature_reveal_shots.append(str(sh.get("id", f"f{s}-{e}")))
        if shot_teleports >= 3:
            s_flags.append("EXCESS_TELEPORT_JUMPS")
        if (e - s) >= 12 and r_sp_m >= 0.5 and shot_sp_corr < 0.25:
            s_flags.append("MISALIGNED_SHOT_RHYTHM")
            misaligned_motion_shots.append(str(sh.get("id", f"f{s}-{e}")))
        # Non-rigid deformation check: catch dead rigid cardboard scaling when REF has real limb/cloth/shape morph animation!
        r_nr_m = float(np.median(ref_nr[s + 2:e])) if (e - s) >= 15 else 0.0
        c_nr_m = float(np.median(cand_nr[s + 2:e])) if (e - s) >= 15 else 0.0
        if (e - s) >= 15 and r_nr_m >= 1.0 and (c_nr_m / max(1e-4, r_nr_m)) < 0.38:
            s_flags.append("STATIC_RIGID_CARDBOARD")
            rigid_cardboard_shots.append(str(sh.get("id", f"f{s}-{e}")))

        per_shot.append({
            "id": str(sh.get("id", f"f{s}-{e}")),
            "start": s,
            "end": e,
            "refSpeed": round(r_sp_m, 2),
            "candSpeed": round(c_sp_m, 2),
            "shotSpeedCorr": round(shot_sp_corr, 3),
            "refJerk": round(r_jk_m, 2),
            "candJerk": round(c_jk_m, 2),
            "refNonRigid": round(r_nr_m, 2),
            "candNonRigid": round(c_nr_m, 2),
            "refChromaDelta": round(r_cd_m, 2),
            "candChromaDelta": round(c_cd_m, 2),
            "refBgDelta": round(r_bg_m, 2),
            "candBgDelta": round(c_bg_m, 2),
            "teleportJumps": shot_teleports,
            "excessReversals": shot_reversals,
            "flags": s_flags,
        })

    if static_shadow_shots and "STATIC_SHADOW_OR_CHROMA" not in flags:
        flags.append("STATIC_SHADOW_OR_CHROMA")
    if static_bg_shots and "STATIC_BACKGROUND" not in flags:
        flags.append("STATIC_BACKGROUND")
    if premature_reveal_shots and "PREMATURE_OR_STATIC_REVEAL" not in flags:
        flags.append("PREMATURE_OR_STATIC_REVEAL")
    if teleport_jump_count >= 3 and "EXCESS_TELEPORT_JUMPS" not in flags:
        flags.append("EXCESS_TELEPORT_JUMPS")
    if excess_reversals >= 4 and "DIRECTION_REVERSAL_JITTER" not in flags:
        flags.append("DIRECTION_REVERSAL_JITTER")
    if misaligned_motion_shots and "MISALIGNED_SHOT_RHYTHM" not in flags:
        flags.append("MISALIGNED_SHOT_RHYTHM")
    if rigid_cardboard_shots and "STATIC_RIGID_CARDBOARD" not in flags:
        flags.append("STATIC_RIGID_CARDBOARD")

    summary = {
        "frameCount": n,
        "temporalGatePass": len(flags) == 0,
        "flags": flags,
        "speedRatio": round(speed_ratio, 3),
        "speedCorr": round(speed_corr, 3),
        "jerkRatio": round(jerk_ratio, 3),
        "shakeBeatRecall": round(shake_recall, 3),
        "refShakeBeatCount": len(ref_beats),
        "holdFrameCount": len(hold_idxs),
        "holdStillRatio": round(hold_still_ratio, 3),
        "edgeSmearExcess": edge_smear_excess,
        "teleportJumpCount": teleport_jump_count,
        "excessReversals": excess_reversals,
        "camTxCorr": round(tx_corr, 3),
        "camTyCorr": round(ty_corr, 3),
        "chromaChangeRatio": round(chroma_ratio, 3),
        "chromaChangeCorr": round(chroma_corr, 3),
        "chromaPctCorr": round(chroma_pct_corr, 3),
        "bgChangeRatio": round(bg_ratio, 3),
        "bgChangeCorr": round(bg_corr, 3),
        "staticShadowShots": static_shadow_shots,
        "staticBgShots": static_bg_shots,
        "prematureRevealShots": premature_reveal_shots,
        "misalignedMotionShots": misaligned_motion_shots,
        "rigidCardboardShots": rigid_cardboard_shots,
        "perShot": per_shot,
    }

    if out_plot_path is not None:
        chart = render_motion_audit_chart(ref_sig, cand_sig, summary, out_plot_path, shots=shot_list)
        summary["chartPath"] = str(chart)
    return summary


def analyze_audio_beats(
    audio_path: str | Path,
    fps: float = 30.0,
    total_frames: int | None = None,
    out_json_path: str | Path | None = None,
) -> dict[str, Any]:
    """Detect musical onset beats, major bass/energy drops, and suggested cut anchors aligned to video frames.

    Designed for original/creative direction without a reference video: locks cuts, whip-ins, flares,
    shutter bars, and shapeMorph transformations to real musical rhythm using pure NumPy STFT flux.
    """
    ap = Path(audio_path)
    if not ap.is_file():
        raise FileNotFoundError(f"Audio file not found: {ap}")

    sr = 16000
    samples: np.ndarray | None = None
    if ap.suffix.lower() == ".wav":
        try:
            with wave.open(str(ap), "rb") as wf:
                nch = wf.getnchannels()
                sw = wf.getsampwidth()
                wav_sr = wf.getframerate()
                raw = wf.readframes(wf.getnframes())
            if sw == 2 and raw:
                arr = np.frombuffer(raw, dtype=np.int16).astype(np.float32) / 32768.0
                if nch > 1:
                    arr = arr.reshape(-1, nch).mean(axis=1)
                sr = int(wav_sr)
                samples = arr
        except Exception:
            samples = None

    if samples is None:
        import imageio_ffmpeg
        ffmpeg_exe = imageio_ffmpeg.get_ffmpeg_exe()
        cmd = [
            ffmpeg_exe, "-hide_banner", "-loglevel", "error",
            "-i", str(ap), "-ac", "1", "-ar", str(sr), "-f", "f32le", "pipe:1",
        ]
        res = subprocess.run(cmd, capture_output=True, timeout=60)
        if res.returncode != 0 or not res.stdout:
            raise RuntimeError(f"Failed to decode audio {ap}: {res.stderr.decode('utf-8', 'ignore')[:200]}")
        samples = np.frombuffer(res.stdout, dtype=np.float32)

    dur_sec = float(len(samples)) / max(1.0, float(sr))
    n_frames = int(total_frames) if total_frames and total_frames > 0 else max(1, int(round(dur_sec * fps)))
    hop = max(1, int(round(float(sr) / max(1e-3, fps))))
    win = max(256, min(2048, 1 << int(math.ceil(math.log2(hop * 2)))))
    hann = np.hanning(win).astype(np.float32)
    freqs = np.fft.rfftfreq(win, d=1.0 / float(sr))
    low_mask = (freqs >= 30.0) & (freqs <= 240.0)

    energy = np.zeros(n_frames, dtype=np.float32)
    flux = np.zeros(n_frames, dtype=np.float32)
    low_flux = np.zeros(n_frames, dtype=np.float32)
    prev_mag: np.ndarray | None = None

    for f in range(n_frames):
        center = int(round((f + 0.5) * sr / max(1e-3, fps)))
        s0 = center - win // 2
        e0 = s0 + win
        seg = np.zeros(win, dtype=np.float32)
        src_s = max(0, s0)
        src_e = min(len(samples), e0)
        if src_e > src_s:
            seg[src_s - s0:src_e - s0] = samples[src_s:src_e]
        energy[f] = float(np.sqrt(np.mean(seg * seg) + 1e-12))
        mag = np.abs(np.fft.rfft(seg * hann)).astype(np.float32)
        if prev_mag is not None:
            diff = np.maximum(0.0, mag - prev_mag)
            flux[f] = float(np.mean(diff))
            low_flux[f] = float(np.mean(diff[low_mask])) if np.any(low_mask) else flux[f]
        prev_mag = mag

    # Normalize curves cleanly to [0, 1] for director readability
    e_norm = energy / max(1e-6, float(np.max(energy)))
    f_norm = flux / max(1e-6, float(np.max(flux)))
    lf_norm = low_flux / max(1e-6, float(np.max(low_flux)))
    impact = 0.55 * f_norm + 0.35 * lf_norm + 0.10 * np.maximum(0.0, np.diff(e_norm, prepend=e_norm[0]))

    min_gap = max(3, int(round(fps * 0.22)))
    med_i = float(np.median(impact))
    std_i = float(np.std(impact))
    thresh = max(0.18, med_i + 1.05 * std_i)

    beat_frames: list[int] = []
    beat_strengths: list[float] = []
    last_b = -min_gap
    for f in range(1, n_frames - 1):
        if impact[f] >= thresh and impact[f] >= impact[f - 1] and impact[f] >= impact[f + 1]:
            if f - last_b >= min_gap:
                beat_frames.append(int(f))
                beat_strengths.append(round(float(impact[f]), 3))
                last_b = f

    # Major drop frames: strongest well-separated peaks (spaced >= ~0.65s apart)
    drop_gap = max(8, int(round(fps * 0.65)))
    ranked = sorted(zip(beat_frames, beat_strengths), key=lambda x: x[1], reverse=True)
    drop_frames: list[int] = []
    for bf, _st in ranked:
        if all(abs(bf - df) >= drop_gap for df in drop_frames):
            drop_frames.append(bf)
        if len(drop_frames) >= max(2, min(6, int(round(dur_sec * 1.1)))):
            break
    drop_frames.sort()

    # Estimate BPM from median inter-beat interval
    bpm = 120.0
    if len(beat_frames) >= 2:
        ibis = np.diff(beat_frames) / max(1e-3, fps)
        valid = ibis[(ibis >= 0.25) & (ibis <= 1.25)]
        if len(valid) > 0:
            est = 60.0 / float(np.median(valid))
            while est < 70.0:
                est *= 2.0
            while est > 190.0:
                est *= 0.5
            bpm = round(est, 1)

    # Build clean suggested shot boundaries from drop frames
    cut_anchors = [0] + [d for d in drop_frames if 10 <= d <= n_frames - 10] + [n_frames]
    suggested_shots = [
        {"id": f"S{i + 1:02d}", "start": int(cut_anchors[i]), "end": int(cut_anchors[i + 1] - 1)}
        for i in range(len(cut_anchors) - 1)
    ]

    report: dict[str, Any] = {
        "audioPath": str(ap),
        "sampleRate": sr,
        "durationSec": round(dur_sec, 3),
        "fps": fps,
        "frameCount": n_frames,
        "estimatedBpm": bpm,
        "beatFrames": beat_frames,
        "dropFrames": drop_frames,
        "suggestedShots": suggested_shots,
        "frameEnergy": [round(float(v), 3) for v in e_norm],
        "onsetImpact": [round(float(v), 3) for v in impact],
    }
    if out_json_path is not None:
        op = Path(out_json_path)
        op.parent.mkdir(parents=True, exist_ok=True)
        op.write_text(json.dumps(report, indent=2), encoding="utf-8")
        report["jsonPath"] = str(op)
    return report


def audit_standalone_quality(frames: Sequence[np.ndarray]) -> dict[str, Any]:
    """Reference-free craft & technical hygiene check for original/creative productions.

    Checks ONLY universal rendering artifacts (border replicate smear, dead static slideshow,
    excessive back-and-forth jitter) — never constrains creative pacing, palette, or composition.
    """
    n = len(frames)
    if n < 2:
        return {"frameCount": n, "selfGatePass": True, "flags": []}

    sig = extract_temporal_signals(frames)
    sp = np.asarray(sig["speed"][1:], dtype=np.float32)
    nr = np.asarray(sig["nonRigid"][1:], dtype=np.float32)
    tx = np.asarray(sig["tx"], dtype=np.float32)
    ty = np.asarray(sig["ty"], dtype=np.float32)
    ch = np.asarray(sig["chromaPct"], dtype=np.float32)

    smear_frames = _count_border_smear_frames(frames)
    mean_sp = float(np.mean(sp))
    med_sp = float(np.median(sp))
    max_sp = float(np.max(sp))
    pacing_contrast = max_sp / (med_sp + 0.15)
    active_pct = float(np.mean(sp > 0.25) * 100.0)

    # Count rapid back-and-forth lateral/vertical oscillation reversals
    reversals = 0
    for i in range(2, n):
        if (tx[i] * tx[i - 1] < 0 and min(abs(tx[i]), abs(tx[i - 1])) >= 2.5) or (
            ty[i] * ty[i - 1] < 0 and min(abs(ty[i]), abs(ty[i - 1])) >= 2.5
        ):
            reversals += 1

    flags: list[str] = []
    if smear_frames > max(3, int(0.04 * n)):
        flags.append("EDGE_SMEAR_UNDERFLOW")
    if n >= 15 and (mean_sp < 0.12 or max_sp < 0.75):
        flags.append("STATIC_SLIDESHOW")
    if reversals > max(10, int(0.18 * n)):
        flags.append("DIRECTION_REVERSAL_JITTER")

    return {
        "frameCount": n,
        "selfGatePass": len(flags) == 0,
        "flags": flags,
        "edgeSmearFrames": int(smear_frames),
        "meanSpeed": round(mean_sp, 3),
        "medianSpeed": round(med_sp, 3),
        "maxSpeed": round(max_sp, 3),
        "pacingContrast": round(pacing_contrast, 2),
        "activeMotionPct": round(active_pct, 1),
        "nonRigidMean": round(float(np.mean(nr)), 3),
        "chromaDynamicRange": round(float(np.max(ch) - np.min(ch)), 2),
        "excessReversals": int(reversals),
        "detectedShakeBeats": len(sig.get("shakeBeats", [])),
    }


def _cli() -> None:
    parser = argparse.ArgumentParser(description="Analyze reference video AMV dynamics (whip spikes, holds, color drops).")
    parser.add_argument("--reference", required=True, help="Path to reference video file")
    parser.add_argument("--start", type=int, default=0, help="Start frame index")
    parser.add_argument("--count", type=int, default=0, help="Number of frames (0 = all remaining)")
    parser.add_argument("--output", required=True, help="Output JSON report path")
    args = parser.parse_args()

    cap = cv2.VideoCapture(args.reference)
    assert cap.isOpened(), f"Cannot open video: {args.reference}"
    if args.start > 0:
        cap.set(cv2.CAP_PROP_POS_FRAMES, args.start)
    frames = []
    while True:
        if args.count > 0 and len(frames) >= args.count:
            break
        ok, fr = cap.read()
        if not ok:
            break
        frames.append(cv2.cvtColor(fr, cv2.COLOR_BGR2RGB))
    cap.release()

    report = analyze_reference_dynamics(frames)
    out_p = Path(args.output)
    out_p.parent.mkdir(parents=True, exist_ok=True)
    out_p.write_text(json.dumps(report, indent=2), encoding="utf-8")
    print(json.dumps({
        "frameCount": report["frameCount"],
        "whipFrames": report["whipFrames"],
        "holdCount": len(report["holdFrames"]),
        "colorDropFrames": report["colorDropFrames"],
        "output": str(out_p),
    }))


if __name__ == "__main__":
    _cli()
