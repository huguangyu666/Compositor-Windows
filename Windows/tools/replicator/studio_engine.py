"""Unified Compositor Studio engine: reference skeleton analysis, built-in asset separation,
declarative Shot Spec compiler (.comp + fast headless renderer with shutter blur, edge-extend/tile,
impact shake, analytical wipes, grading, and hard-gate QA).
"""

from __future__ import annotations

import json
import math
import os
import shutil
import subprocess
import time
import uuid
from pathlib import Path
from typing import Any, Sequence

import cv2
import imageio_ffmpeg
import numpy as np
from PIL import Image, ImageDraw, ImageFont

from .amv_dynamics import (
    analyze_audio_beats,
    analyze_reference_dynamics,
    audit_standalone_quality,
    audit_temporal_fidelity,
    compute_impact_shake,
    extract_duotone_silhouette_layers,
    extract_temporal_signals,
    render_shutter_blur,
)
from .comp_exporter import validate_comp_package
from .segmentation import detect_persistent_ui_regions, segment_video_beats


# ---------------------------------------------------------------------------
# Color & Image Helpers
# ---------------------------------------------------------------------------

def _parse_color(value: Any, default: tuple[int, int, int] = (0, 0, 0)) -> tuple[int, int, int]:
    if value is None:
        return default
    if isinstance(value, str):
        s = value.strip().lstrip("#")
        if len(s) == 6:
            return int(s[0:2], 16), int(s[2:4], 16), int(s[4:6], 16)
        if len(s) == 3:
            return int(s[0] * 2, 16), int(s[1] * 2, 16), int(s[2] * 2, 16)
        return default
    if isinstance(value, (list, tuple)) and len(value) >= 3:
        return int(value[0]), int(value[1]), int(value[2])
    return default


def _load_rgba(path: str | Path) -> np.ndarray:
    p = Path(path)
    with Image.open(p) as im:
        return np.array(im.convert("RGBA"), dtype=np.uint8)


def _save_rgba(path: str | Path, rgba: np.ndarray) -> Path:
    p = Path(path)
    p.parent.mkdir(parents=True, exist_ok=True)
    arr = np.asarray(rgba, dtype=np.uint8)
    if arr.ndim == 2:
        Image.fromarray(arr, mode="L").save(p, format="PNG")
    elif arr.shape[2] == 3:
        Image.fromarray(arr, mode="RGB").save(p, format="PNG")
    else:
        Image.fromarray(arr[..., :4], mode="RGBA").save(p, format="PNG")
    return p


def _find_font(font_size: int, font_path: str | None = None) -> ImageFont.FreeTypeFont | ImageFont.ImageFont:
    candidates = []
    if font_path:
        candidates.append(font_path)
    candidates.extend([
        "C:/Windows/Fonts/msyhbd.ttc",
        "C:/Windows/Fonts/msyh.ttc",
        "C:/Windows/Fonts/simhei.ttf",
        "C:/Windows/Fonts/arialbd.ttf",
        "C:/Windows/Fonts/arial.ttf",
        "/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf",
    ])
    for c in candidates:
        if Path(c).is_file():
            try:
                return ImageFont.truetype(c, font_size)
            except Exception:
                continue
    return ImageFont.load_default()


def render_text_layer_rgba(
    width: int,
    height: int,
    lines: Sequence[str],
    font_size: int = 30,
    line_sizes: Sequence[int] | None = None,
    color: Any = (255, 255, 255),
    outline_color: Any = (0, 0, 0),
    outline_width: int = 3,
    align: str = "center",
    y_bottom: int | None = None,
    x_margin: int = 40,
    line_gap: int = 6,
    font_path: str | None = None,
) -> np.ndarray:
    """Render crisp, centered (or aligned) outlined text onto a transparent RGBA canvas."""
    canvas = Image.new("RGBA", (width, height), (0, 0, 0, 0))
    draw = ImageDraw.Draw(canvas)
    col = (*_parse_color(color, (255, 255, 255)), 255)
    ocol = (*_parse_color(outline_color, (0, 0, 0)), 235)

    clean_lines = [str(line) for line in lines if str(line).strip()]
    if not clean_lines:
        return np.array(canvas, dtype=np.uint8)

    sizes = list(line_sizes) if line_sizes else [
        font_size if idx == 0 else max(16, int(round(font_size * 0.86)))
        for idx in range(len(clean_lines))
    ]
    fonts = [_find_font(int(sz), font_path) for sz in sizes]
    boxes = [draw.textbbox((0, 0), ln, font=ft, stroke_width=outline_width) for ln, ft in zip(clean_lines, fonts)]
    heights = [b[3] - b[1] for b in boxes]
    widths = [b[2] - b[0] for b in boxes]
    total_h = sum(heights) + line_gap * max(0, len(clean_lines) - 1)
    bottom = int(height - 28) if y_bottom is None else int(y_bottom)
    cur_y = bottom - total_h

    for ln, ft, b, tw, th in zip(clean_lines, fonts, boxes, widths, heights):
        if align == "left":
            x = x_margin - b[0]
        elif align == "right":
            x = width - x_margin - tw - b[0]
        else:
            x = (width - tw) // 2 - b[0]
        draw.text(
            (x, cur_y - b[1]),
            ln,
            font=ft,
            fill=col,
            stroke_width=max(0, int(outline_width)),
            stroke_fill=ocol,
        )
        cur_y += th + line_gap
    return np.array(canvas, dtype=np.uint8)


def render_gradient_rgba(width: int, height: int, cfg: dict[str, Any]) -> np.ndarray:
    """Render a smooth vertical gradient with optional radial sun/bloom glow and angled dark corner."""
    top = np.array(_parse_color(cfg.get("top"), (20, 20, 40)), dtype=np.float32)
    bot = np.array(_parse_color(cfg.get("bottom"), (120, 150, 220)), dtype=np.float32)
    t = np.linspace(0.0, 1.0, height, dtype=np.float32)[:, None, None]
    rgb = top[None, None, :] * (1.0 - t) + bot[None, None, :] * t
    rgb = np.repeat(rgb, width, axis=1)

    glow = cfg.get("glow")
    if isinstance(glow, dict):
        gx = float(glow.get("x", 0.5)) * width
        gy = float(glow.get("y", 0.25)) * height
        rad = max(8.0, float(glow.get("radius", 0.35)) * max(width, height))
        strength = float(glow.get("strength", 0.7))
        gcol = np.array(_parse_color(glow.get("color"), (255, 255, 255)), dtype=np.float32)
        yy, xx = np.mgrid[0:height, 0:width].astype(np.float32)
        d2 = ((xx - gx) ** 2 + (yy - gy) ** 2) / (rad * rad)
        g = np.exp(-1.5 * d2) * strength
        rgb = rgb * (1.0 - g[..., None]) + gcol[None, None, :] * g[..., None]

    # Optional diagonal studio wall/floor split (e.g. angled dark shadow ceiling above bright crimson wall)
    diag = cfg.get("diagonalCut")
    if isinstance(diag, dict):
        yy, xx = np.mgrid[0:height, 0:width].astype(np.float32)
        y_left = float(diag.get("yLeft", 0.08)) * height
        y_right = float(diag.get("yRight", 0.24)) * height
        feather = max(1.0, float(diag.get("featherPx", 6.0)))
        line_y = y_left + (y_right - y_left) * (xx / max(1.0, float(width - 1)))
        above = np.clip((line_y - yy) / feather + 0.5, 0.0, 1.0)[..., None]
        dcol = np.array(_parse_color(diag.get("color"), (4, 4, 6)), dtype=np.float32)
        rgb = rgb * (1.0 - above) + dcol[None, None, :] * above

    out = np.empty((height, width, 4), dtype=np.uint8)
    out[..., :3] = np.clip(rgb, 0, 255).astype(np.uint8)
    out[..., 3] = 255
    return out


def render_shutter_bars_rgba(width: int, height: int, cfg: dict[str, Any], t: float) -> np.ndarray:
    """Render independent angled mechanical shutter/stripe bars with staggered slide-in/slide-out
    and crisp beat-synced comic action scratches.

    General-purpose motion-graphics primitive: each bar slides independently along the stripe axis
    (zero blurry gradient artifacts), holds razor sharp, and can carry animated ink/glint lines.
    """
    canvas = np.zeros((height, width, 4), dtype=np.uint8)
    bars = cfg.get("bars") or []
    if not bars:
        return canvas

    angle_deg = float(cfg.get("angleDeg", -13.0))
    rad = math.radians(angle_deg)
    # u_axis: perpendicular to stripes (across screen); v_axis: along stripe length (top-to-bottom)
    ux, uy = math.cos(rad), math.sin(rad)
    vx, vy = -math.sin(rad), math.cos(rad)
    cx, cy = width * 0.5, height * 0.5
    diag = math.hypot(width, height) * 0.72
    border_w = max(0, int(cfg.get("borderWidth", 4)))
    border_col = (*_parse_color(cfg.get("borderColor"), (10, 6, 8)), 255)

    # Determine scratch beat index (changes only on specified beat frames -> stays crisp on holds!)
    scratch_beats = sorted(int(x) for x in (cfg.get("scratchBeats") or []))
    ft = int(math.floor(t + 1e-4))
    beat_idx = -1
    if scratch_beats:
        for bi, bf in enumerate(scratch_beats):
            if ft >= bf:
                beat_idx = bi
    else:
        beat_idx = ft // 2

    def _bar_span_v(bar: dict[str, Any]) -> tuple[float, float] | None:
        # Explicit per-frame vStart/vEnd keyframes override enter/exit shorthand
        if isinstance(bar.get("vKeys"), list) and bar["vKeys"]:
            v0 = _eval_channel(t, bar["vKeys"], "v0", -1.2)
            v1 = _eval_channel(t, bar["vKeys"], "v1", 1.2)
            if v1 <= v0 + 1e-3:
                return None
            return v0, v1

        enter_s = float(bar.get("enterStart", -10.0))
        enter_e = float(bar.get("enterEnd", -9.0))
        exit_s = float(bar.get("exitStart", 1e9))
        exit_e = float(bar.get("exitEnd", 1e9 + 1.0))
        enter_from = str(bar.get("enterFrom", "top"))
        exit_to = str(bar.get("exitTo", "bottom"))
        easing = str(bar.get("easing", "linear"))

        # Progress of bar entering (0 = offscreen, 1 = fully closed [-1.15, +1.15])
        if t < enter_s:
            return None
        if enter_e > enter_s and t < enter_e:
            p_in = _ease((t - enter_s) / (enter_e - enter_s), easing)
            if enter_from == "bottom":
                v0, v1 = 1.15 - 2.30 * p_in, 1.15
            else:
                v0, v1 = -1.15, -1.15 + 2.30 * p_in
            return v0, v1

        # Fully covering bar unless exiting
        if t <= exit_s:
            return -1.15, 1.15
        if exit_e > exit_s and t < exit_e:
            p_out = _ease((t - exit_s) / (exit_e - exit_s), easing)
            if exit_to == "top":
                v0, v1 = -1.15, 1.15 - 2.30 * p_out
            else:
                v0, v1 = -1.15 + 2.30 * p_out, 1.15
            return v0, v1
        return None

    scratch_col = _parse_color(cfg.get("scratchColor"), (245, 220, 224))
    scratch_opa = float(cfg.get("scratchOpacity", 0.55))
    scratch_density = int(cfg.get("scratchDensity", 12))

    for b_idx, bar in enumerate(bars):
        span = _bar_span_v(bar)
        if span is None:
            continue
        v0, v1 = span
        u0 = float(bar.get("u0", -0.5)) * width
        u1 = float(bar.get("u1", 0.5)) * width
        sv0, sv1 = v0 * diag, v1 * diag
        pts = np.array([
            [cx + u0 * ux + sv0 * vx, cy + u0 * uy + sv0 * vy],
            [cx + u1 * ux + sv0 * vx, cy + u1 * uy + sv0 * vy],
            [cx + u1 * ux + sv1 * vx, cy + u1 * uy + sv1 * vy],
            [cx + u0 * ux + sv1 * vx, cy + u0 * uy + sv1 * vy],
        ], dtype=np.int32)

        col = _parse_color(bar.get("color"), (138, 6, 14))
        fill_rgba = (col[0], col[1], col[2], 255)
        cv2.fillPoly(canvas, [pts], fill_rgba, lineType=cv2.LINE_AA)

        # Crisp comic action scratches / speed-lines clipped strictly inside this bar
        if bar.get("scratches") and beat_idx >= 0:
            bar_mask = np.zeros((height, width), dtype=np.uint8)
            cv2.fillPoly(bar_mask, [pts], 255)
            line_layer = np.zeros((height, width, 3), dtype=np.uint8)
            rng = np.random.default_rng(seed=7919 + b_idx * 131 + beat_idx * 977)
            u_span = max(8.0, u1 - u0)
            # Subtle dark brush texture lines + bright white/pink comic glints
            n_lines = max(4, scratch_density)
            for li in range(n_lines):
                fu = float(rng.uniform(0.06, 0.94))
                u_pos = u0 + fu * u_span
                is_bright = (li % 3 != 0)
                thick = int(rng.choice([1, 1, 2, 3])) if is_bright else int(rng.choice([2, 3]))
                if is_bright:
                    gain = float(rng.uniform(0.45, 1.0)) * scratch_opa
                    lc = (
                        int(col[0] * (1.0 - gain) + scratch_col[0] * gain),
                        int(col[1] * (1.0 - gain) + scratch_col[1] * gain),
                        int(col[2] * (1.0 - gain) + scratch_col[2] * gain),
                    )
                else:
                    lc = (int(col[0] * 0.55), int(col[1] * 0.55), int(col[2] * 0.55))
                p0 = (int(round(cx + u_pos * ux + sv0 * vx)), int(round(cy + u_pos * uy + sv0 * vy)))
                p1 = (int(round(cx + u_pos * ux + sv1 * vx)), int(round(cy + u_pos * uy + sv1 * vy)))
                cv2.line(line_layer, p0, p1, lc, thick, lineType=cv2.LINE_AA)
            drawn = (bar_mask > 0) & (np.any(line_layer > 0, axis=2))
            canvas[drawn, :3] = line_layer[drawn]

        if border_w > 0:
            cv2.polylines(canvas, [pts], True, border_col, border_w, lineType=cv2.LINE_AA)

    return canvas


# ---------------------------------------------------------------------------
# Built-In Deterministic Asset Separation (Zero Hand-Rolled Flood-Fill)
# ---------------------------------------------------------------------------

def _prune_small_components(mask_bool: np.ndarray, min_frac: float = 0.0025) -> np.ndarray:
    """Remove tiny stray floating specks while keeping all genuine subject parts."""
    h, w = mask_bool.shape[:2]
    min_px = max(32, int(round(h * w * min_frac)))
    n_labels, labels, stats, _ = cv2.connectedComponentsWithStats(mask_bool.astype(np.uint8), connectivity=8)
    if n_labels <= 1:
        return mask_bool
    kept = np.zeros_like(mask_bool, dtype=bool)
    largest_idx = 1 + int(np.argmax(stats[1:, cv2.CC_STAT_AREA]))
    for i in range(1, n_labels):
        area = int(stats[i, cv2.CC_STAT_AREA])
        if i == largest_idx or area >= min_px:
            kept |= labels == i
    return kept


def _clean_inpaint_bg(rgb: np.ndarray, fg_mask: np.ndarray) -> np.ndarray:
    """Produce a clean subject-free background plate via multi-scale blur/Telea inpainting."""
    h, w = rgb.shape[:2]
    dil_k = cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (17, 17))
    hole = cv2.dilate((fg_mask > 0).astype(np.uint8) * 255, dil_k)
    bgr = cv2.cvtColor(rgb, cv2.COLOR_RGB2BGR)
    # Downscale inpaint for smooth large-hole sky/backdrop fill, then blend back cleanly
    scale = 0.5 if max(h, w) > 800 else 1.0
    if scale < 1.0:
        sw, sh = max(64, int(round(w * scale))), max(64, int(round(h * scale)))
        bgr_s = cv2.resize(bgr, (sw, sh), interpolation=cv2.INTER_AREA)
        hole_s = cv2.resize(hole, (sw, sh), interpolation=cv2.INTER_NEAREST)
        inp_s = cv2.inpaint(bgr_s, hole_s, 9, cv2.INPAINT_TELEA)
        inp_s = cv2.GaussianBlur(inp_s, (9, 9), 0)
        inp = cv2.resize(inp_s, (w, h), interpolation=cv2.INTER_LINEAR)
    else:
        inp = cv2.inpaint(bgr, hole, 9, cv2.INPAINT_TELEA)
    soft_hole = cv2.GaussianBlur((hole > 0).astype(np.float32), (11, 11), 0)[..., None]
    out_bgr = np.clip(bgr.astype(np.float32) * (1.0 - soft_hole) + inp.astype(np.float32) * soft_hole, 0, 255).astype(np.uint8)
    return cv2.cvtColor(out_bgr, cv2.COLOR_BGR2RGB)


def separate_asset_plate(
    input_path: str | Path,
    out_dir: str | Path,
    mode: str = "subject",
    chroma_channel: int = 0,
    feather_px: float = 1.5,
) -> dict[str, Any]:
    """Deterministically separate a full-frame illustration into clean reusable RGBA layers.

    Modes:
      - ``subject``: Foreground subject cutout + clean inpainted background.
      - ``sky_clean``: Border-connected sky removal (preserves enclosed bright subject details) + clean sky plate.
      - ``duotone_silhouette``: Three-layer separation for graphic color-on-black silhouette shots:
        ``fg.png`` (characters), ``silhouette.png`` (razor-sharp sealed red/chroma silhouette, zero dark rim),
        and ``bg_clean.png`` (pure base backdrop).
    """
    out_p = Path(out_dir)
    out_p.mkdir(parents=True, exist_ok=True)
    rgba = _load_rgba(input_path)
    rgb = rgba[..., :3]
    h, w = rgb.shape[:2]

    if mode == "duotone_silhouette":
        # Separate vivid chroma backdrop from high-contrast B&W/ink foreground subjects.
        # Bright highlights/faces/rim-lines (~is_vivid & gray > 36) define the subject envelope;
        # closing that envelope keeps dark jackets/hair/sunglasses 100% solid while excluding
        # distant pure-black backdrop sky.
        other_idx = [c for c in range(3) if c != chroma_channel]
        other_max = np.maximum(rgb[..., other_idx[0]], rgb[..., other_idx[1]]).astype(np.float32)
        chroma_excess = rgb[..., chroma_channel].astype(np.float32) - other_max
        is_vivid = chroma_excess > 40.0
        gray = cv2.cvtColor(rgb, cv2.COLOR_RGB2GRAY)

        bright_fg = (gray > 32) & (~is_vivid)
        k_rad = max(15, int(round(min(h, w) * 0.08)) | 1)
        k_close = cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (k_rad, k_rad))
        k_dil = cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (max(9, k_rad // 2 | 1), max(9, k_rad // 2 | 1)))
        envelope = cv2.morphologyEx(bright_fg.astype(np.uint8), cv2.MORPH_CLOSE, k_close)
        envelope = cv2.dilate(envelope, k_dil) > 0
        # Flood-fill ONLY pure-black sky reachable from the top/upper corners without crossing bright features
        pure_black = (gray < 16) & (~is_vivid) & (~cv2.dilate(bright_fg.astype(np.uint8), cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (11, 11))).astype(bool))
        ff_sky = pure_black.astype(np.uint8)
        ff_mask = np.zeros((h + 2, w + 2), dtype=np.uint8)
        for sx in range(0, w, max(1, w // 32)):
            if ff_sky[0, sx] == 1:
                cv2.floodFill(ff_sky, ff_mask, (sx, 0), 2)
        for sy in (0, h // 8, h // 4):
            for sx in (0, w - 1):
                if ff_sky[sy, sx] == 1:
                    cv2.floodFill(ff_sky, ff_mask, (sx, sy), 2)
        fg_bool = (~is_vivid) & (ff_sky != 2)
        # Fill any residual interior holes inside the foreground silhouette
        fg_u8 = fg_bool.astype(np.uint8)
        inv = (1 - fg_u8).copy()
        inv_mask = np.zeros((h + 2, w + 2), dtype=np.uint8)
        for sx in range(0, w, max(1, w // 32)):
            for sy in (0, h - 1):
                if inv[sy, sx] == 1:
                    cv2.floodFill(inv, inv_mask, (sx, sy), 2)
        for sy in range(0, h, max(1, h // 16)):
            for sx in (0, w - 1):
                if inv[sy, sx] == 1:
                    cv2.floodFill(inv, inv_mask, (sx, sy), 2)
        fg_bool = fg_bool | ((inv == 1) & (~is_vivid))
        fg_bool = _prune_small_components(fg_bool, min_frac=0.004)
        fg_alpha = (fg_bool.astype(np.float32) * 255.0)
        if feather_px > 0:
            fg_alpha = cv2.GaussianBlur(fg_alpha, (0, 0), feather_px * 0.65)
        fg_alpha_u8 = np.clip(fg_alpha, 0, 255).astype(np.uint8)

        sil_mask, sil_rgb = extract_duotone_silhouette_layers(rgb, fg_alpha_u8, chroma_channel=chroma_channel)
        fg_rgba = np.dstack([rgb, fg_alpha_u8])
        sil_rgba = np.dstack([sil_rgb, np.clip(sil_mask * 255.0, 0, 255).astype(np.uint8)])
        base_bg = np.zeros((h, w, 4), dtype=np.uint8)
        base_bg[..., 3] = 255

        # Also synthesize a clean noir-to-accent studio backdrop wall (no cast silhouette!)
        # Dark outer side + glowing accent spotlight keeps early chromaPct low so silhouette eruption pops cleanly.
        vivid_px = rgb[sil_mask > 0.7]
        dom_col = np.median(vivid_px, axis=0) if len(vivid_px) > 0 else np.array([235.0, 10.0, 18.0])
        dark_top = np.clip(dom_col * 0.05, 0, 255).astype(int)
        dark_bot = np.clip(dom_col * 0.14, 0, 255).astype(int)
        bright_col = np.clip(dom_col * 1.05, 0, 255).astype(int)
        bg_wall = render_gradient_rgba(
            w, h,
            {
                "top": [int(dark_top[0]), int(dark_top[1]), int(dark_top[2])],
                "bottom": [int(dark_bot[0]), int(dark_bot[1]), int(dark_bot[2])],
                "glow": {
                    "x": 0.90, "y": 0.72, "radius": 0.48, "strength": 0.96,
                    "color": [int(bright_col[0]), int(bright_col[1]), int(bright_col[2])],
                },
                "diagonalCut": {"yLeft": 0.03, "yRight": 0.16, "featherPx": 8.0, "color": "#040305"},
            },
        )

        fg_path = _save_rgba(out_p / "fg.png", fg_rgba)
        sil_path = _save_rgba(out_p / "silhouette.png", sil_rgba)
        bg_path = _save_rgba(out_p / "bg_clean.png", base_bg)
        wall_path = _save_rgba(out_p / "bg_wall.png", bg_wall)
        return {
            "mode": mode,
            "width": w,
            "height": h,
            "fgCoverage": round(float(np.mean(fg_alpha_u8 > 127)), 4),
            "silhouetteCoverage": round(float(np.mean(sil_mask > 0.5)), 4),
            "fgPath": str(fg_path),
            "silhouettePath": str(sil_path),
            "bgPath": str(bg_path),
            "bgWallPath": str(wall_path),
        }

    # sky_clean or subject separation
    lab = cv2.cvtColor(rgb, cv2.COLOR_RGB2LAB).astype(np.float32)
    border_strip = np.concatenate([
        lab[0:min(16, h), :, :].reshape(-1, 3),
        lab[:, 0:min(16, w), :].reshape(-1, 3),
        lab[:, max(0, w - 16):w, :].reshape(-1, 3),
    ], axis=0)
    bg_med = np.median(border_strip, axis=0)
    dist = np.linalg.norm(lab - bg_med[None, None, :], axis=2)

    if mode == "sky_clean":
        # Border-connected region similar to sky/border color (preserves interior whites!)
        thresh = max(24.0, float(np.percentile(dist[0:min(24, h), :], 85)) * 1.45)
        sky_cand = (dist <= thresh).astype(np.uint8)
        ff = sky_cand.copy()
        ff_mask = np.zeros((h + 2, w + 2), dtype=np.uint8)
        for sx in range(0, w, max(1, w // 16)):
            if ff[0, sx] == 1:
                cv2.floodFill(ff, ff_mask, (sx, 0), 2)
        for sy in range(0, h // 2, max(1, h // 16)):
            for sx in (0, w - 1):
                if ff[sy, sx] == 1:
                    cv2.floodFill(ff, ff_mask, (sx, sy), 2)
        fg_bool = ff != 2
        fg_bool = cv2.morphologyEx(fg_bool.astype(np.uint8), cv2.MORPH_CLOSE,
                                   cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (5, 5))) > 0
        fg_bool = _prune_small_components(fg_bool, min_frac=0.0025)
    else:
        # Use GrabCut seeded by border-dist + central foreground prior (fast & robust)
        gc_mask = np.full((h, w), cv2.GC_PR_BGD, dtype=np.uint8)
        thresh_bg = max(18.0, float(np.percentile(dist, 28)))
        thresh_fg = max(36.0, float(np.percentile(dist, 68)))
        gc_mask[dist <= thresh_bg] = cv2.GC_BGD
        gc_mask[dist >= thresh_fg] = cv2.GC_PR_FGD
        gc_mask[0:6, :] = cv2.GC_BGD
        gc_mask[:, 0:6] = cv2.GC_BGD
        gc_mask[:, max(0, w - 6):] = cv2.GC_BGD
        cy0, cy1 = int(h * 0.25), int(h * 0.85)
        cx0, cx1 = int(w * 0.22), int(w * 0.78)
        high_in_center = (dist[cy0:cy1, cx0:cx1] >= thresh_fg)
        if int(high_in_center.sum()) > 64:
            sub = gc_mask[cy0:cy1, cx0:cx1]
            sub[high_in_center] = cv2.GC_FGD
        bgd_model = np.zeros((1, 65), np.float64)
        fgd_model = np.zeros((1, 65), np.float64)
        bgr = cv2.cvtColor(rgb, cv2.COLOR_RGB2BGR)
        try:
            cv2.grabCut(bgr, gc_mask, None, bgd_model, fgd_model, 3, cv2.GC_INIT_WITH_MASK)
            fg_bool = (gc_mask == cv2.GC_FGD) | (gc_mask == cv2.GC_PR_FGD)
        except Exception:
            fg_bool = dist > thresh_bg
        fg_bool = _prune_small_components(fg_bool, min_frac=0.003)
        # Fill enclosed interior holes inside foreground subjects (e.g. bright chest highlights/logos)
        inv = (1 - fg_bool.astype(np.uint8)).copy()
        inv_mask = np.zeros((h + 2, w + 2), dtype=np.uint8)
        for sx in range(0, w, max(1, w // 32)):
            for sy in (0, h - 1):
                if inv[sy, sx] == 1:
                    cv2.floodFill(inv, inv_mask, (sx, sy), 2)
        for sy in range(0, h, max(1, h // 16)):
            for sx in (0, w - 1):
                if inv[sy, sx] == 1:
                    cv2.floodFill(inv, inv_mask, (sx, sy), 2)
        fg_bool = fg_bool | (inv == 1)

    alpha = fg_bool.astype(np.float32) * 255.0
    if feather_px > 0:
        alpha = cv2.GaussianBlur(alpha, (0, 0), feather_px * 0.75)
    # Zero out tiny faint outer halo values so scaled cutouts never show a rectangular bounding box
    alpha[alpha < 14.0] = 0.0
    alpha_u8 = np.clip(alpha, 0, 255).astype(np.uint8)
    fg_rgba = np.dstack([rgb, alpha_u8])
    bg_rgb = _clean_inpaint_bg(rgb, fg_bool)
    bg_rgba = np.dstack([bg_rgb, np.full((h, w), 255, dtype=np.uint8)])

    fg_path = _save_rgba(out_p / "fg.png", fg_rgba)
    bg_path = _save_rgba(out_p / "bg_clean.png", bg_rgba)

    # Save compact visual QA preview (original | fg on checkerboard | bg_clean)
    chk = ((np.indices((h, w)).sum(axis=0) // 16) % 2 * 40 + 180).astype(np.uint8)
    chk_rgb = np.repeat(chk[..., None], 3, axis=2)
    a_f = alpha_u8.astype(np.float32)[..., None] / 255.0
    fg_vis = np.clip(rgb.astype(np.float32) * a_f + chk_rgb.astype(np.float32) * (1.0 - a_f), 0, 255).astype(np.uint8)
    tw, th = 426, 240
    strip = np.hstack([
        cv2.resize(rgb, (tw, th), interpolation=cv2.INTER_AREA),
        cv2.resize(fg_vis, (tw, th), interpolation=cv2.INTER_AREA),
        cv2.resize(bg_rgb, (tw, th), interpolation=cv2.INTER_AREA),
    ])
    prev_path = out_p / "preview.jpg"
    Image.fromarray(strip).save(prev_path, quality=88)

    return {
        "mode": mode,
        "width": w,
        "height": h,
        "fgCoverage": round(float(np.mean(alpha_u8 > 127)), 4),
        "fgPath": str(fg_path),
        "bgPath": str(bg_path),
        "previewPath": str(prev_path),
    }


# ---------------------------------------------------------------------------
# Reference Skeleton Analysis & Asset Auto-Matching
# ---------------------------------------------------------------------------

def _match_assets_to_shots(
    frames_rgb: Sequence[np.ndarray],
    shots: list[dict[str, Any]],
    assets_dir: Path,
) -> list[dict[str, Any]]:
    asset_files = sorted(
        p for p in assets_dir.iterdir()
        if p.is_file() and p.suffix.lower() in {".png", ".jpg", ".jpeg", ".webp"}
    )
    if not asset_files:
        return []

    def _feat(rgb: np.ndarray) -> tuple[np.ndarray, np.ndarray]:
        small = cv2.resize(rgb, (160, 90), interpolation=cv2.INTER_AREA)
        hsv = cv2.cvtColor(small, cv2.COLOR_RGB2HSV)
        hist = cv2.calcHist([hsv], [0, 1], None, [18, 8], [0, 180, 0, 256]).flatten()
        hist /= (np.linalg.norm(hist) + 1e-6)
        gray = cv2.cvtColor(small, cv2.COLOR_RGB2GRAY)
        edges = cv2.Canny(gray, 60, 150).astype(np.float32) / 255.0
        edges = cv2.GaussianBlur(edges, (5, 5), 0)
        return hist.astype(np.float32), edges

    asset_feats = []
    for af in asset_files:
        im = _load_rgba(af)[..., :3]
        asset_feats.append((af, *_feat(im)))

    matches: list[dict[str, Any]] = []
    for sh in shots:
        mid = (int(sh["start"]) + int(sh["end"])) // 2
        ref_hist, ref_edges = _feat(frames_rgb[mid])
        ranked = []
        for af, ah, ae in asset_feats:
            h_sim = float(np.dot(ref_hist, ah))
            e_sim = float(np.sum(ref_edges * ae) / (np.linalg.norm(ref_edges) * np.linalg.norm(ae) + 1e-6))
            score = 0.45 * h_sim + 0.55 * e_sim
            ranked.append({"asset": str(af.resolve()), "name": af.name, "score": round(score, 4)})
        ranked.sort(key=lambda x: x["score"], reverse=True)
        matches.append({
            "shotId": sh["id"],
            "start": sh["start"],
            "end": sh["end"],
            "topMatch": ranked[0] if ranked else None,
            "candidates": ranked[:3],
        })
    return matches


def analyze_reference_skeleton(
    video_path: str | Path,
    out_dir: str | Path,
    assets_dir: str | Path | None = None,
    max_frames: int | None = None,
) -> dict[str, Any]:
    """Extract reference video skeleton: shots, AMV speed spikes, holds, color stats,
    reference contact board, synced BGM wav, asset matches, and starter Shot Spec draft.
    """
    vpath = Path(video_path)
    out_p = Path(out_dir)
    analysis_dir = out_p / "analysis"
    analysis_dir.mkdir(parents=True, exist_ok=True)

    cap = cv2.VideoCapture(str(vpath))
    if not cap.isOpened():
        raise ValueError(f"Cannot open video: {vpath}")
    fps = float(cap.get(cv2.CAP_PROP_FPS) or 30.0)
    frames: list[np.ndarray] = []
    while max_frames is None or len(frames) < max_frames:
        ok, bgr = cap.read()
        if not ok:
            break
        frames.append(cv2.cvtColor(bgr, cv2.COLOR_BGR2RGB))
    cap.release()
    if not frames:
        raise ValueError(f"No frames decoded from {vpath}")

    h, w = frames[0].shape[:2]
    n = len(frames)

    # Extract audio if present
    bgm_path = analysis_dir / "bgm.wav"
    ffmpeg_exe = imageio_ffmpeg.get_ffmpeg_exe()
    has_audio = False
    try:
        res = subprocess.run(
            [ffmpeg_exe, "-y", "-hide_banner", "-loglevel", "error",
             "-i", str(vpath), "-vn", "-acodec", "pcm_s16le", "-ar", "44100", "-ac", "2", str(bgm_path)],
            capture_output=True, text=True, timeout=30,
        )
        has_audio = res.returncode == 0 and bgm_path.is_file() and bgm_path.stat().st_size > 100
    except Exception:
        has_audio = False

    # UI/watermark mask + beat segmentation + AMV dynamics + temporal curves
    ui_info = detect_persistent_ui_regions(frames)
    ui_mask = ui_info["uiMask"]
    beats = segment_video_beats(frames, ui_mask)
    dynamics = analyze_reference_dynamics(frames)
    temporal = extract_temporal_signals(frames)

    shots: list[dict[str, Any]] = []
    for idx, b in enumerate(beats):
        s, e = int(b["start"]), int(b["end"])
        mid = (s + e) // 2
        fr = frames[mid]
        mean_rgb = [round(float(np.mean(fr[..., c])), 1) for c in range(3)]
        luma = cv2.cvtColor(fr, cv2.COLOR_RGB2GRAY)
        red_pct = round(float(np.mean((fr[..., 0].astype(np.int16) - np.maximum(fr[..., 1], fr[..., 2]).astype(np.int16)) > 45)) * 100.0, 1)
        shot_whips = [f for f in dynamics["whipFrames"] if s <= f <= e]
        shot_holds = [f for f in dynamics["holdFrames"] if s <= f <= e]
        shot_shakes = [sb for sb in temporal["shakeBeats"] if s <= int(sb["frame"]) <= e]
        sl_cd = temporal["chromaDelta"][s + 1:e + 1] if e > s else [0.0]
        sl_bg = temporal["bgDelta"][s + 1:e + 1] if e > s else [0.0]
        mean_cd = round(float(np.mean(sl_cd)), 2) if sl_cd else 0.0
        mean_bg = round(float(np.mean(sl_bg)), 2) if sl_bg else 0.0
        # Detect mid-shot chroma/shadow eruption window (e.g. clean wall early -> expanding shadow late)
        chroma_reveal: dict[str, Any] | None = None
        if e - s >= 10:
            cp_arr = np.asarray(temporal["chromaPct"][s:e + 1], dtype=np.float32)
            cd_arr = np.asarray(temporal["chromaDelta"][s:e + 1], dtype=np.float32)
            q1 = max(3, len(cp_arr) // 3)
            q3 = max(q1 + 1, (2 * len(cp_arr)) // 3)
            early_p = float(np.median(cp_arr[:q1]))
            late_p = float(np.median(cp_arr[q3:]))
            if (late_p - early_p) >= 6.0:
                burst_idxs = [s + i for i in range(1, len(cd_arr)) if cd_arr[i] >= max(1.5, float(np.percentile(cd_arr[1:], 85)))]
                onset_f = burst_idxs[0] if burst_idxs else (s + q1)
                peak_f = burst_idxs[-1] if burst_idxs else (s + q3)
                chroma_reveal = {
                    "onsetFrame": int(onset_f),
                    "peakFrame": int(peak_f),
                    "earlyPct": round(early_p, 1),
                    "latePct": round(late_p, 1),
                }
        shots.append({
            "id": f"S{idx + 1:02d}",
            "start": s,
            "end": e,
            "frameCount": e - s + 1,
            "midFrame": mid,
            "meanRgb": mean_rgb,
            "lumaStd": round(float(np.std(luma)), 1),
            "redPct": red_pct,
            "whipFrames": shot_whips,
            "holdCount": len(shot_holds),
            "shakeBeats": shot_shakes,
            "meanChromaDelta": mean_cd,
            "meanBgDelta": mean_bg,
            "needsDynamicShadow": mean_cd >= 0.45 and red_pct >= 8.0,
            "needsDynamicBackground": mean_bg >= 1.2,
            "chromaRevealWindow": chroma_reveal,
        })

    # Compact chronological contact board (4 frames per row)
    tile_w, tile_h = 320, 180
    step = max(1, n // 32) if n > 64 else max(1, n // 24)
    picks = sorted(set(list(range(0, n, step)) + [sh["start"] for sh in shots] + [sh["midFrame"] for sh in shots] + [n - 1]))
    cols = 4
    rows_n = (len(picks) + cols - 1) // cols
    board = np.zeros((rows_n * tile_h, cols * tile_w, 3), dtype=np.uint8)
    for i, fidx in enumerate(picks):
        r, c = divmod(i, cols)
        tile = cv2.resize(frames[fidx], (tile_w, tile_h), interpolation=cv2.INTER_AREA)
        cv2.rectangle(tile, (0, 0), (88, 24), (0, 0, 0), -1)
        cv2.putText(tile, f"f={fidx:03d}", (6, 18), cv2.FONT_HERSHEY_SIMPLEX, 0.6, (255, 235, 60), 2, cv2.LINE_AA)
        board[r * tile_h:(r + 1) * tile_h, c * tile_w:(c + 1) * tile_w] = tile
    board_path = analysis_dir / "contact_board.jpg"
    Image.fromarray(board).save(board_path, quality=88)

    # Save an X-ray event contact strip covering EVERY shot's transitions AND mid-shot non-rigid/chroma eruptions
    nr_arr = np.array(temporal["nonRigid"], dtype=np.float32)
    cd_full = np.array(temporal["chromaDelta"], dtype=np.float32)
    xray_set: set[int] = set()
    for sh in shots:
        s, e = int(sh["start"]), int(sh["end"])
        # Always include entry/exit transition frames for every shot
        for df in (-1, 0, 1):
            xray_set.add(max(0, min(n - 1, s + df)))
        if e - s >= 6:
            xray_set.add(max(0, min(n - 1, e - 1)))
            xray_set.add(e)
        # Always include each shot's top non-rigid/chroma eruption peak + neighbors
        if e - s >= 5:
            interior = list(range(s + 2, max(s + 2, e - 1)))
            if interior:
                best_cd = max(interior, key=lambda fi: float(cd_full[fi]))
                if float(cd_full[best_cd]) >= 1.5:
                    for df in (-1, 0, 1, 2):
                        xray_set.add(max(s, min(e, best_cd + df)))
                best_nr = max(interior, key=lambda fi: float(nr_arr[fi]))
                if float(nr_arr[best_nr]) >= 5.0:
                    for df in (-1, 0, 1):
                        xray_set.add(max(s, min(e, best_nr + df)))
                # On long shots (>=20f), also capture a secondary interior non-rigid peak (e.g. silhouette morph!)
                if e - s >= 20:
                    far_int = [fi for fi in interior if abs(fi - best_nr) >= 8]
                    if far_int:
                        sec_nr = max(far_int, key=lambda fi: float(nr_arr[fi]))
                        if float(nr_arr[sec_nr]) >= 4.0:
                            for df in (-1, 0, 1):
                                xray_set.add(max(s, min(e, sec_nr + df)))
        rev = sh.get("chromaRevealWindow")
        if isinstance(rev, dict):
            for fi in range(max(s, int(rev["onsetFrame"]) - 1), min(e, int(rev["peakFrame"]) + 1) + 1):
                xray_set.add(fi)
    xray_frames = sorted(xray_set)
    if len(xray_frames) > 48:
        # Downsample evenly across the full timeline (never truncate the ending!)
        idxs = np.linspace(0, len(xray_frames) - 1, 48).round().astype(int)
        xray_frames = [xray_frames[i] for i in sorted(set(idxs.tolist()))]
    xray_path = analysis_dir / "xray_events.jpg"
    if xray_frames:
        xcols = 6
        xrows = (len(xray_frames) + xcols - 1) // xcols
        xtw, xth = 256, 144
        xboard = np.zeros((xrows * xth, xcols * xtw, 3), dtype=np.uint8)
        for i, fidx in enumerate(xray_frames):
            r, c = divmod(i, xcols)
            tile = cv2.resize(frames[fidx], (xtw, xth), interpolation=cv2.INTER_AREA)
            cv2.rectangle(tile, (0, 0), (156, 22), (0, 0, 0), -1)
            tag = f"f{fidx:03d}" + (" HOLD" if temporal["holdMask"][fidx] else f" nr={nr_arr[fidx]:.0f} c={cd_full[fidx]:.0f}")
            cv2.putText(tile, tag, (5, 16), cv2.FONT_HERSHEY_SIMPLEX, 0.45, (255, 235, 60), 1, cv2.LINE_AA)
            xboard[r * xth:(r + 1) * xth, c * xtw:(c + 1) * xtw] = tile
        Image.fromarray(xboard).save(xray_path, quality=86)

    # Optional asset matching
    asset_matches = []
    if assets_dir and Path(assets_dir).is_dir():
        asset_matches = _match_assets_to_shots(frames, shots, Path(assets_dir))

    hold_frames_all = [i for i, h_flag in enumerate(temporal["holdMask"]) if h_flag]
    skeleton = {
        "reference": str(vpath),
        "width": w,
        "height": h,
        "fps": round(fps, 3),
        "frameCount": n,
        "durationSec": round(n / max(1e-6, fps), 3),
        "audioPath": str(bgm_path) if has_audio else None,
        "uiSummary": {
            "subtitleBandTopY": ui_info["subtitleBandTopY"],
            "subtitleBandBottomY": ui_info["subtitleBandBottomY"],
            "watermarkCount": len(ui_info["watermarkBoxes"]),
        },
        "whipFrames": dynamics["whipFrames"],
        "holdFrames": hold_frames_all,
        "colorDropFrames": dynamics["colorDropFrames"],
        "shakeBeats": temporal["shakeBeats"],
        "cameraTrack": {
            "camTx": temporal["camTx"],
            "camTy": temporal["camTy"],
            "camScaleD": temporal["camScaleD"],
            "nonRigid": temporal["nonRigid"],
        },
        "shots": shots,
        "assetMatches": asset_matches,
        "contactBoardPath": str(board_path),
        "xrayEventsPath": str(xray_path) if xray_frames else None,
    }
    skel_path = analysis_dir / "skeleton.json"
    skel_path.write_text(json.dumps(skeleton, indent=2), encoding="utf-8")

    # Emit a kinetic starter Shot Spec wired to real stepped cadence holds, integrated camera tracks,
    # and automatic 3-layer reveal staging for any shot with a detected chroma/shadow eruption window.
    match_map = {m["shotId"]: m["topMatch"]["asset"] for m in asset_matches if m.get("topMatch")}
    used_assets = set(match_map.values())
    all_assets = (
        [str(p.resolve()) for p in sorted(Path(assets_dir).iterdir()) if p.is_file() and p.suffix.lower() in {".png", ".jpg", ".jpeg", ".webp"}]
        if assets_dir and Path(assets_dir).is_dir() else []
    )
    skeleton["unusedAssets"] = [a for a in all_assets if a not in used_assets]

    use_stepped_cadence = len(hold_frames_all) >= 4
    draft_layers: list[dict[str, Any]] = []
    per_shot_tracks: dict[str, list[dict[str, Any]]] = {}
    for sh in shots:
        s, e = sh["start"], sh["end"]
        src = match_map.get(sh["id"])

        # Integrate per-frame cameraTrack velocities into cumulative stepped offsets per shot
        jkeys: list[dict[str, Any]] = [{"frame": s, "dx": 0.0, "dy": 0.0, "easing": "hold"}]
        cx_acc, cy_acc = 0.0, 0.0
        for fi in range(s + 1, e + 1):
            if temporal["holdMask"][fi]:
                continue
            dtx = float(temporal["camTx"][fi])
            dty = float(temporal["camTy"][fi])
            if abs(dtx) < 1.2 and abs(dty) < 1.2:
                continue
            if abs(dtx) > 45.0 or abs(dty) > 45.0:
                continue
            cx_acc = max(-42.0, min(42.0, cx_acc + dtx))
            cy_acc = max(-42.0, min(42.0, cy_acc + dty))
            jkeys.append({"frame": fi, "dx": round(cx_acc, 1), "dy": round(cy_acc, 1), "easing": "hold"})
        per_shot_tracks[sh["id"]] = jkeys

        rev = sh.get("chromaRevealWindow")
        if isinstance(rev, dict) and src and Path(src).is_file():
            # Automatically pre-separate clean wall + silhouette + foreground so shadows never appear prematurely!
            sep_dir = out_p / "plates" / f"auto_{sh['id'].lower()}"
            sep = separate_asset_plate(src, sep_dir, mode="duotone_silhouette", chroma_channel=0)
            onset_f = max(s + 2, int(rev["onsetFrame"]))
            peak_f = max(onset_f + 2, min(e, int(rev["peakFrame"])))
            step_fs = sorted({
                fi for fi in range(onset_f, peak_f + 1)
                if not temporal["holdMask"][fi]
            } | {onset_f, peak_f})
            draft_layers.append({
                "name": f"{sh['id']}_CleanWall",
                "inFrame": s,
                "outFrame": e + 1,
                "edgeMode": "replicate",
                "shutterBlur": False,
                "image": sep["bgWallPath"],
                "keyframes": [
                    {"frame": s, "x": 0.0, "y": 0.0, "scale": 1.02, "opacity": 1.0, "easing": "linear"},
                    {"frame": e, "x": 0.0, "y": 0.0, "scale": 1.02, "opacity": 1.0},
                ],
            })
            sil_layer: dict[str, Any] = {
                "name": f"{sh['id']}_ShadowReveal",
                "inFrame": s,
                "outFrame": e + 1,
                "edgeMode": "replicate",
                "shutterBlur": False,
                "image": sep["silhouettePath"],
                "reveal": {
                    "mode": "radial_burst",
                    "center": [0.50, 0.54],
                    "startFrame": onset_f,
                    "endFrame": peak_f,
                    "minRadius": 0.16,
                    "maxRadius": 1.25,
                    "featherPx": 12,
                    "jaggedAmp": 0.08,
                    "easing": "linear",
                    "steppedFrames": step_fs,
                },
                "keyframes": [
                    {"frame": onset_f, "x": 0.0, "y": 0.0, "scale": 0.90, "opacity": 1.0, "easing": "linear"},
                    {"frame": peak_f, "x": 0.0, "y": 0.0, "scale": 1.00, "opacity": 1.0, "easing": "linear"},
                    {"frame": e, "x": 4.0, "y": 14.0, "scale": 1.04, "opacity": 1.0},
                ],
            }
            fg_layer: dict[str, Any] = {
                "name": f"{sh['id']}_Figures",
                "inFrame": s,
                "outFrame": e + 1,
                "edgeMode": "clamp",
                "shutterBlur": False,
                "image": sep["fgPath"],
                "keyframes": [
                    {"frame": s, "x": 0.0, "y": -6.0, "scale": 0.90, "opacity": 1.0, "easing": "linear"},
                    {"frame": e, "x": 0.0, "y": 18.0, "scale": 0.95, "opacity": 1.0},
                ],
            }
            if len(jkeys) >= 2:
                fg_layer["jitterKeys"] = jkeys
                sil_layer["jitterKeys"] = [
                    {"frame": k["frame"], "dx": round(k["dx"] * 1.08, 1), "dy": round(k["dy"] * 1.05, 1), "easing": "hold"}
                    for k in jkeys if k["frame"] >= onset_f
                ] or [{"frame": onset_f, "dx": 0.0, "dy": 0.0}]
            draft_layers.extend([sil_layer, fg_layer])
            continue

        kfs = [
            {"frame": s, "x": 0.0, "y": 0.0, "scale": 1.04, "rotation": 0.0, "opacity": 1.0, "easing": "linear"},
            {"frame": e, "x": 0.0, "y": 0.0, "scale": 1.06, "rotation": 0.0, "opacity": 1.0},
        ]
        layer: dict[str, Any] = {
            "name": f"{sh['id']}_Main",
            "inFrame": s,
            "outFrame": e + 1,
            "edgeMode": "replicate",
            "shutterBlur": not use_stepped_cadence,
            "keyframes": kfs,
        }
        if src:
            layer["image"] = src
        else:
            layer["solid"] = [int(round(c)) for c in sh["meanRgb"]]

        if len(jkeys) >= 2:
            layer["jitterKeys"] = jkeys
        elif sh.get("shakeBeats") and not use_stepped_cadence:
            layer["impactShakes"] = [
                {"frame": int(sb["frame"]), "ampXY": float(sb["ampXY"]), "ampRot": float(sb["ampRot"]), "decay": 0.9}
                for sb in sh["shakeBeats"][:4]
            ]
        draft_layers.append(layer)

    skeleton["integratedShotTracks"] = per_shot_tracks
    skel_path.write_text(json.dumps(skeleton, indent=2), encoding="utf-8")

    spec_draft: dict[str, Any] = {
        "projectName": "StudioProject",
        "width": w,
        "height": h,
        "fps": round(fps, 3),
        "durationFrames": n,
        "shutterAngle": 0.45 if use_stepped_cadence else 0.65,
        "audio": str(bgm_path) if has_audio else None,
        "layers": draft_layers,
    }
    if use_stepped_cadence:
        spec_draft["cadenceHoldFrames"] = hold_frames_all
    draft_path = analysis_dir / "spec_draft.json"
    draft_path.write_text(json.dumps(spec_draft, indent=2), encoding="utf-8")
    skeleton["specDraftPath"] = str(draft_path)
    return skeleton


# ---------------------------------------------------------------------------
# Declarative Shot Spec Compiler + High-Speed Renderer (Shutter Blur + Tile/Replicate)
# ---------------------------------------------------------------------------

def _ease(u: float, mode: str) -> float:
    u = max(0.0, min(1.0, float(u)))
    if mode == "hold":
        return 0.0 if u < 1.0 else 1.0
    if mode == "linear":
        return u
    if mode == "whip_in":
        return 1.0 - (1.0 - u) ** 3
    if mode == "whip_out":
        return u ** 3
    if mode == "whip_both":
        return 4.0 * u * u * u if u < 0.5 else 1.0 - ((-2.0 * u + 2.0) ** 3) / 2.0
    # default smoothstep
    return u * u * (3.0 - 2.0 * u)


def _eval_channel(t: float, keys: Sequence[dict[str, Any]], field: str, default: float) -> float:
    pts = [(float(k["frame"]), float(k[field]), str(k.get("easing", "smooth"))) for k in keys if field in k and k[field] is not None]
    if not pts:
        return default
    pts.sort(key=lambda x: x[0])
    if t <= pts[0][0]:
        return pts[0][1]
    if t >= pts[-1][0]:
        return pts[-1][1]
    for i in range(len(pts) - 1):
        t0, v0, e0 = pts[i]
        t1, v1, _ = pts[i + 1]
        if t0 <= t <= t1:
            u = (t - t0) / max(1e-6, t1 - t0)
            return v0 + (v1 - v0) * _ease(u, e0)
    return pts[-1][1]


def _eval_layer_state(layer: dict[str, Any], t: float) -> dict[str, float]:
    keys = layer.get("keyframes") or []
    x = _eval_channel(t, keys, "x", float(layer.get("x", 0.0)))
    y = _eval_channel(t, keys, "y", float(layer.get("y", 0.0)))
    sx = _eval_channel(t, keys, "scaleX", _eval_channel(t, keys, "scale", float(layer.get("scale", 1.0))))
    sy = _eval_channel(t, keys, "scaleY", _eval_channel(t, keys, "scale", float(layer.get("scale", 1.0))))
    rot = _eval_channel(t, keys, "rotation", float(layer.get("rotation", 0.0)))
    opa = _eval_channel(t, keys, "opacity", float(layer.get("opacity", 1.0)))

    shakes: list[dict[str, Any]] = []
    if isinstance(layer.get("impactShake"), dict):
        shakes.append(layer["impactShake"])
    if isinstance(layer.get("impactShakes"), list):
        shakes.extend(s for s in layer["impactShakes"] if isinstance(s, dict))
    for shake in shakes:
        s_frame = float(shake.get("frame", layer.get("inFrame", 0)))
        dx_s, dy_s, dr_s = compute_impact_shake(
            t - s_frame,
            amp_xy=float(shake.get("ampXY", 9.0)),
            amp_rot=float(shake.get("ampRot", 1.2)),
            decay=float(shake.get("decay", 0.95)),
        )
        x += dx_s
        y += dy_s
        rot += dr_s

    cshake = layer.get("continuousShake")
    if isinstance(cshake, dict):
        cs_s = float(cshake.get("startFrame", layer.get("inFrame", 0)))
        cs_e = float(cshake.get("endFrame", layer.get("outFrame", 10_000)))
        if cs_s <= t <= cs_e:
            amp_xy = float(cshake.get("ampXY", 4.0))
            amp_rot = float(cshake.get("ampRot", 0.4))
            freq = float(cshake.get("freq", 1.45))
            seed = float(cshake.get("seed", 0.7))
            x += amp_xy * (0.65 * math.sin(t * freq + seed) + 0.35 * math.cos(t * freq * 2.13 + seed * 1.7))
            y += amp_xy * (0.65 * math.cos(t * freq * 1.17 + seed) + 0.35 * math.sin(t * freq * 2.41))
            rot += amp_rot * math.sin(t * freq * 0.93 + seed * 2.3)

    # Evaluate optional stepped/keyframed jitter track (e.g. comic-book on-2s punch shakes)
    jkeys = layer.get("jitterKeys") or []
    if jkeys:
        x += _eval_channel(t, jkeys, "dx", 0.0)
        y += _eval_channel(t, jkeys, "dy", 0.0)
        rot += _eval_channel(t, jkeys, "drot", 0.0)
        dsc = _eval_channel(t, jkeys, "dscale", 0.0)
        sx += dsc
        sy += dsc

    return {"x": x, "y": y, "scaleX": sx, "scaleY": sy, "rotation": rot, "opacity": max(0.0, min(1.0, opa))}


def _apply_grade(rgb_f: np.ndarray, grade: dict[str, Any], t: float) -> np.ndarray:
    if not grade:
        return rgb_f
    out = rgb_f.copy()
    if "exposure" in grade:
        exp = float(grade["exposure"])
        out *= 2.0 ** exp
    if "contrast" in grade:
        c = float(grade["contrast"])
        out = (out - 127.5) * c + 127.5
    if "saturation" in grade:
        sat = float(grade["saturation"])
        luma = (0.299 * out[..., 0] + 0.587 * out[..., 1] + 0.114 * out[..., 2])[..., None]
        out = luma + (out - luma) * sat
    duotone = grade.get("duotone")
    if isinstance(duotone, dict):
        mix = float(duotone.get("mix", 1.0))
        if isinstance(duotone.get("mixKeys"), list):
            mix = _eval_channel(t, duotone["mixKeys"], "value", mix)
        if mix > 1e-3:
            dark = np.array(_parse_color(duotone.get("dark"), (12, 8, 12)), dtype=np.float32)
            light = np.array(_parse_color(duotone.get("light"), (240, 20, 35)), dtype=np.float32)
            luma = np.clip((0.299 * out[..., 0] + 0.587 * out[..., 1] + 0.114 * out[..., 2]) / 255.0, 0.0, 1.0)[..., None]
            duo = dark[None, None, :] * (1.0 - luma) + light[None, None, :] * luma
            out = out * (1.0 - mix) + duo * mix
    tints = grade.get("tint")
    if isinstance(tints, list) and tints:
        amt = _eval_channel(t, tints, "amount", 0.0)
        if amt > 1e-3:
            # Interpolate RGB target color across tint keyframes
            r = _eval_channel(t, [{"frame": k["frame"], "v": _parse_color(k["color"])[0]} for k in tints], "v", 255.0)
            g = _eval_channel(t, [{"frame": k["frame"], "v": _parse_color(k["color"])[1]} for k in tints], "v", 255.0)
            b = _eval_channel(t, [{"frame": k["frame"], "v": _parse_color(k["color"])[2]} for k in tints], "v", 255.0)
            tcol = np.array([r, g, b], dtype=np.float32)
            out = out * (1.0 - amt) + tcol[None, None, :] * amt
    return np.clip(out, 0.0, 255.0)


def _warp_rgba_layer(
    src_rgba: np.ndarray,
    width: int,
    height: int,
    state: dict[str, float],
    edge_mode: str = "clamp",
) -> np.ndarray:
    sh, sw = src_rgba.shape[:2]
    cx, cy = width * 0.5 + state["x"], height * 0.5 + state["y"]
    rad = math.radians(state["rotation"])
    cos_a, sin_a = math.cos(rad), math.sin(rad)
    sx = max(1e-4, float(state["scaleX"]))
    sy = max(1e-4, float(state["scaleY"]))

    # Map source center (sw/2, sh/2) -> destination (cx, cy) with rotation & scale
    a00 = cos_a * sx
    a01 = -sin_a * sy
    a10 = sin_a * sx
    a11 = cos_a * sy
    tx = cx - (a00 * sw * 0.5 + a01 * sh * 0.5)
    ty = cy - (a10 * sw * 0.5 + a11 * sh * 0.5)
    M = np.array([[a00, a01, tx], [a10, a11, ty]], dtype=np.float32)

    if edge_mode == "tile":
        border = cv2.BORDER_WRAP
    elif edge_mode == "replicate":
        border = cv2.BORDER_REPLICATE
    else:
        border = cv2.BORDER_CONSTANT

    warped = cv2.warpAffine(
        src_rgba,
        M,
        (width, height),
        flags=cv2.INTER_LINEAR,
        borderMode=border,
        borderValue=(0, 0, 0, 0),
    )
    return warped


def _apply_wipe_alpha(alpha_f: np.ndarray, wipe: dict[str, Any], t: float) -> np.ndarray:
    s = float(wipe.get("startFrame", 0.0))
    e = float(wipe.get("endFrame", s + 3.0))
    if e <= s:
        return alpha_f
    u = max(0.0, min(1.0, (t - s) / (e - s)))
    u = _ease(u, str(wipe.get("easing", "whip_in")))
    h, w = alpha_f.shape[:2]
    angle_rad = math.radians(float(wipe.get("angleDeg", -16.0)))
    feather = max(1.0, float(wipe.get("featherPx", 6.0)))
    mode = str(wipe.get("mode", "close_in"))

    yy, xx = np.mgrid[0:h, 0:w].astype(np.float32)
    nx, ny = math.cos(angle_rad), math.sin(angle_rad)
    proj = (xx - w * 0.5) * nx + (yy - h * 0.5) * ny
    half_span = abs(w * 0.5 * nx) + abs(h * 0.5 * ny)

    if mode == "close_in":
        # Two curtains sweep inward from opposite sides to cover center at u=1
        gap = (1.0 - u) * half_span
        mask = np.clip((np.abs(proj) - gap) / feather + 0.5, 0.0, 1.0)
    elif mode == "open_out":
        gap = u * half_span
        mask = np.clip((np.abs(proj) - gap) / feather + 0.5, 0.0, 1.0)
    else:
        # left_to_right sweep
        pos = -half_span + u * 2.0 * half_span
        mask = np.clip((pos - proj) / feather + 0.5, 0.0, 1.0)
    return alpha_f * mask


def _apply_reveal_alpha(alpha_f: np.ndarray, reveal: dict[str, Any], t: float) -> np.ndarray:
    """Apply a procedural radial or directional expansion reveal mask (e.g. erupting cast shadows)."""
    s = float(reveal.get("startFrame", 0.0))
    e = float(reveal.get("endFrame", s + 4.0))
    if t < s - 1e-4:
        return np.zeros_like(alpha_f)
    if e <= s or t >= e:
        return alpha_f

    # Optional stepped reveal progression (holds cleanly between discrete comic beat frames)
    stepped_frames = reveal.get("steppedFrames")
    t_eval = t
    if isinstance(stepped_frames, list) and stepped_frames:
        sfs = sorted(float(x) for x in stepped_frames)
        t_eval = sfs[0]
        for sf in sfs:
            if t >= sf - 1e-4:
                t_eval = sf

    u = max(0.0, min(1.0, (t_eval - s) / max(1e-6, e - s)))
    u = _ease(u, str(reveal.get("easing", "whip_in")))
    h, w = alpha_f.shape[:2]
    mode = str(reveal.get("mode", "radial_burst"))
    feather = max(2.0, float(reveal.get("featherPx", 20.0)))

    if mode == "radial_burst":
        center = reveal.get("center") or [0.5, 0.5]
        cx = float(center[0]) * w
        cy = float(center[1]) * h
        max_r = math.hypot(max(cx, w - cx), max(cy, h - cy))
        r_min = float(reveal.get("minRadius", 0.0)) * max_r
        r_max = float(reveal.get("maxRadius", 1.1)) * max_r
        cur_r = r_min + (r_max - r_min) * u
        yy, xx = np.mgrid[0:h, 0:w].astype(np.float32)
        dx, dy = xx - cx, yy - cy
        dist = np.hypot(dx, dy)
        jagged = float(reveal.get("jaggedAmp", 0.0))
        if jagged > 1e-3:
            ang = np.arctan2(dy, dx)
            dist = dist - jagged * max_r * (0.55 * np.sin(ang * 7.0 + 0.6) + 0.45 * np.cos(ang * 13.0 - 0.3))
        mask = np.clip((cur_r - dist) / feather + 0.5, 0.0, 1.0)
        return alpha_f * mask
    return alpha_f * u


def _grade_is_animated(grade: dict[str, Any] | None) -> bool:
    if not isinstance(grade, dict) or not grade:
        return False
    duo = grade.get("duotone")
    if isinstance(duo, dict) and isinstance(duo.get("mixKeys"), list) and duo["mixKeys"]:
        return True
    tints = grade.get("tint")
    if isinstance(tints, list) and len(tints) > 0:
        return True
    return False


def render_optical_flare_rgba(width: int, height: int, cfg: dict[str, Any], t: float) -> np.ndarray:
    """Render razor-sharp cinema optical lens flares: white-hot core + saturated halo + anamorphic streak(s).

    Supports one or multiple flare emitters (e.g., single laser eye or twin glowing eyes) with
    keyframed intensity, position, core radius, and streak length.
    """
    points = cfg.get("points") or []
    if not points:
        return np.zeros((height, width, 4), dtype=np.uint8)

    global_int = float(cfg.get("intensity", 1.0))
    if isinstance(cfg.get("intensityKeys"), list) and cfg["intensityKeys"]:
        global_int = _eval_channel(t, cfg["intensityKeys"], "value", global_int)
    if global_int <= 1e-4:
        return np.zeros((height, width, 4), dtype=np.uint8)

    # Compute at half-res for speed when large, or full-res for crisp streaks (< 2ms!)
    yy, xx = np.mgrid[0:height, 0:width].astype(np.float32)
    diag = float(max(width, height))
    acc_rgb = np.zeros((height, width, 3), dtype=np.float32)
    acc_a = np.zeros((height, width), dtype=np.float32)

    for pt in points:
        px_n = float(pt.get("x", 0.5))
        py_n = float(pt.get("y", 0.5))
        p_int = float(pt.get("intensity", 1.0))
        core_r = float(pt.get("coreRadius", 0.018))
        halo_r = float(pt.get("haloRadius", 0.14))
        streak_len = float(pt.get("streakLen", 0.38))
        streak_w = float(pt.get("streakWidth", 0.007))
        angle_deg = float(pt.get("angleDeg", 0.0))

        if isinstance(pt.get("keys"), list) and pt["keys"]:
            ks = pt["keys"]
            px_n = _eval_channel(t, ks, "x", px_n)
            py_n = _eval_channel(t, ks, "y", py_n)
            p_int = _eval_channel(t, ks, "intensity", p_int)
            core_r = _eval_channel(t, ks, "coreRadius", core_r)
            halo_r = _eval_channel(t, ks, "haloRadius", halo_r)
            streak_len = _eval_channel(t, ks, "streakLen", streak_len)
            angle_deg = _eval_channel(t, ks, "angleDeg", angle_deg)

        eff_int = max(0.0, global_int * p_int)
        if eff_int <= 1e-4:
            continue

        cx, cy = px_n * width, py_n * height
        dx, dy = xx - cx, yy - cy
        r2 = dx * dx + dy * dy
        col = np.array(_parse_color(pt.get("color"), (255, 10, 28)), dtype=np.float32)
        core_col = np.array(_parse_color(pt.get("coreColor"), (255, 255, 255)), dtype=np.float32)

        # 1. Atmospheric bloom halo
        hr = max(4.0, halo_r * diag)
        halo = np.exp(-r2 / (hr * hr)) * min(1.8, eff_int * 0.95)

        # 2. Razor-sharp anamorphic streak(s) along angleDeg (plus optional crossAngleDeg for X-flare)
        streak = np.zeros((height, width), dtype=np.float32)
        angles = [angle_deg]
        if pt.get("crossAngleDeg") is not None:
            angles.append(float(pt["crossAngleDeg"]))
        slen = max(6.0, streak_len * diag)
        sw = max(1.2, streak_w * diag)
        for adeg in angles:
            ar = math.radians(adeg)
            ca, sa = math.cos(ar), math.sin(ar)
            along = dx * ca + dy * sa
            perp = -dx * sa + dy * ca
            st_i = np.exp(-np.abs(perp) / sw) * np.exp(-(along * along) / (slen * slen))
            streak = np.maximum(streak, st_i)
        streak *= min(2.2, eff_int * 1.15)

        # 3. Blinding white-hot circular core
        cr = max(2.0, core_r * diag)
        core = np.exp(-r2 / (cr * cr)) * min(2.6, eff_int * 1.55)

        # Composite colored halo + streak + white core
        tint_w = np.clip(halo + streak * 0.85, 0.0, 1.8)
        white_w = np.clip(core + streak * 0.55 * np.exp(-r2 / max(16.0, (cr * 2.8) ** 2)), 0.0, 1.8)
        acc_rgb += col[None, None, :] * tint_w[..., None] + core_col[None, None, :] * white_w[..., None]
        acc_a = np.maximum(acc_a, np.clip(tint_w * 0.85 + white_w, 0.0, 1.0))

    out = np.empty((height, width, 4), dtype=np.uint8)
    out[..., :3] = np.clip(acc_rgb, 0.0, 255.0).astype(np.uint8)
    out[..., 3] = np.clip(acc_a * 255.0, 0.0, 255.0).astype(np.uint8)
    return out


def _apply_puppet_pins_rgba(rgba: np.ndarray, cfg: dict[str, Any], t: float) -> np.ndarray:
    """Deform an RGBA layer smoothly using declarative anchor + movable puppet pins (fast RBF remap)."""
    pins = cfg.get("pins") or []
    if not pins:
        return rgba
    h, w = rgba.shape[:2]
    # Evaluate all pin displacements at time t
    rest_pts = []
    disp_pts = []
    max_move = 0.0
    for pin in pins:
        rest = pin.get("rest") or [0.5, 0.5]
        rx, ry = float(rest[0]) * w, float(rest[1]) * h
        dx = float(pin.get("dx", 0.0))
        dy = float(pin.get("dy", 0.0))
        if isinstance(pin.get("keys"), list) and pin["keys"]:
            dx = _eval_channel(t, pin["keys"], "dx", dx)
            dy = _eval_channel(t, pin["keys"], "dy", dy)
        rest_pts.append((rx, ry))
        disp_pts.append((dx, dy))
        max_move = max(max_move, abs(dx), abs(dy))
    if max_move < 0.25:
        return rgba

    # Fast coarse displacement grid (80x45) -> cubic upsample -> cv2.remap (inverse warp)
    gw, gh = 80, 45
    gx = np.linspace(0.0, w - 1.0, gw, dtype=np.float32)
    gy = np.linspace(0.0, h - 1.0, gh, dtype=np.float32)
    XX, YY = np.meshgrid(gx, gy)
    rad = max(24.0, float(cfg.get("radius", 0.24)) * max(w, h))
    inv_2r2 = 1.0 / (2.0 * rad * rad)

    num_x = np.zeros((gh, gw), dtype=np.float32)
    num_y = np.zeros((gh, gw), dtype=np.float32)
    den = np.full((gh, gw), 1e-4, dtype=np.float32)
    for (rx, ry), (dx, dy) in zip(rest_pts, disp_pts):
        # Evaluate distance to deformed pin center (rx+dx, ry+dy) for smooth inverse mapping
        d2 = (XX - (rx + dx)) ** 2 + (YY - (ry + dy)) ** 2
        w_pin = np.exp(-d2 * inv_2r2)
        num_x += w_pin * dx
        num_y += w_pin * dy
        den += w_pin

    # Soft global weight falloff so far-away regions stay anchored
    total_w = np.clip(den, 0.0, 1.0)
    dx_g = (num_x / den) * total_w
    dy_g = (num_y / den) * total_w
    dx_full = cv2.resize(dx_g, (w, h), interpolation=cv2.INTER_CUBIC)
    dy_full = cv2.resize(dy_g, (w, h), interpolation=cv2.INTER_CUBIC)

    map_x = (np.arange(w, dtype=np.float32)[None, :] - dx_full).astype(np.float32)
    map_y = (np.arange(h, dtype=np.float32)[:, None] - dy_full).astype(np.float32)
    return cv2.remap(rgba, map_x, map_y, interpolation=cv2.INTER_LINEAR, borderMode=cv2.BORDER_CONSTANT, borderValue=(0, 0, 0, 0))


def _apply_cloth_wave_rgba(rgba: np.ndarray, cfg: dict[str, Any], t: float) -> np.ndarray:
    """Apply organic traveling wind/billow wave deformation to robes, capes, or hair."""
    amp_x = float(cfg.get("ampX", 8.0))
    amp_y = float(cfg.get("ampY", 4.0))
    if abs(amp_x) < 0.1 and abs(amp_y) < 0.1:
        return rgba
    h, w = rgba.shape[:2]
    freq_x = float(cfg.get("freqX", 2.0))
    freq_y = float(cfg.get("freqY", 3.2))
    speed = float(cfg.get("speed", 0.24))
    phase = float(cfg.get("phase", 0.0))
    y0 = float(cfg.get("yMaskStart", 0.25))
    y1 = float(cfg.get("yMaskEnd", 0.95))

    gw, gh = 80, 45
    un = np.linspace(0.0, 1.0, gw, dtype=np.float32)[None, :]
    vn = np.linspace(0.0, 1.0, gh, dtype=np.float32)[:, None]
    mask_v = np.clip((vn - y0) / max(1e-4, y1 - y0), 0.0, 1.0)
    # Smooth S-curve weight so upper anchor stays crisp while lower cloak billows
    mask_v = mask_v * mask_v * (3.0 - 2.0 * mask_v)

    ang = vn * (2.0 * math.pi * freq_y) + un * (2.0 * math.pi * freq_x) - t * speed + phase
    dx_g = (np.sin(ang) * amp_x * mask_v).astype(np.float32)
    dy_g = (np.cos(ang * 1.15) * amp_y * mask_v).astype(np.float32)
    dx_full = cv2.resize(dx_g, (w, h), interpolation=cv2.INTER_CUBIC)
    dy_full = cv2.resize(dy_g, (w, h), interpolation=cv2.INTER_CUBIC)
    map_x = (np.arange(w, dtype=np.float32)[None, :] - dx_full).astype(np.float32)
    map_y = (np.arange(h, dtype=np.float32)[:, None] - dy_full).astype(np.float32)
    return cv2.remap(rgba, map_x, map_y, interpolation=cv2.INTER_LINEAR, borderMode=cv2.BORDER_CONSTANT, borderValue=(0, 0, 0, 0))


def _compute_alpha_sdf(alpha_u8: np.ndarray) -> np.ndarray:
    """Compute signed distance field (positive inside silhouette, negative outside) for crisp shape morphing."""
    inside = (alpha_u8 > 127).astype(np.uint8)
    outside = 1 - inside
    d_in = cv2.distanceTransform(inside, cv2.DIST_L2, 5)
    d_out = cv2.distanceTransform(outside, cv2.DIST_L2, 5)
    return (d_in - d_out).astype(np.float32)


def _apply_shape_morph_rgba(
    src_rgba: np.ndarray,
    morph_cache: dict[str, Any],
    cfg: dict[str, Any],
    t: float,
) -> np.ndarray:
    """Morph a source silhouette into a target silhouette smoothly via Signed Distance Field interpolation."""
    s = float(cfg.get("startFrame", 0.0))
    e = float(cfg.get("endFrame", s + 6.0))
    if t <= s - 1e-4:
        return src_rgba
    tgt_rgba = morph_cache["targetRgba"]
    if e <= s or t >= e:
        return tgt_rgba
    u = _ease((t - s) / max(1e-6, e - s), str(cfg.get("easing", "smooth")))
    sdf_u = (1.0 - u) * morph_cache["sdfA"] + u * morph_cache["sdfB"]
    feather = max(1.0, float(cfg.get("featherPx", 2.5)))
    alpha_f = np.clip(0.5 + sdf_u / feather, 0.0, 1.0)
    out = np.empty_like(src_rgba)
    if cfg.get("color"):
        col = _parse_color(cfg["color"], (6, 6, 8))
        out[..., 0], out[..., 1], out[..., 2] = col[0], col[1], col[2]
    else:
        rgb = src_rgba[..., :3].astype(np.float32) * (1.0 - u) + tgt_rgba[..., :3].astype(np.float32) * u
        out[..., :3] = np.clip(rgb, 0.0, 255.0).astype(np.uint8)
    out[..., 3] = np.clip(alpha_f * 255.0, 0.0, 255.0).astype(np.uint8)
    return out


def _blend_over(dst: np.ndarray, src_rgb: np.ndarray, alpha_f: np.ndarray, blend_mode: str) -> np.ndarray:
    a = alpha_f[..., None]
    if blend_mode == "Multiply":
        blended = (dst * src_rgb) / 255.0
    elif blend_mode == "Screen":
        blended = 255.0 - ((255.0 - dst) * (255.0 - src_rgb)) / 255.0
    elif blend_mode in ("Linear Dodge (Add)", "Add"):
        blended = np.clip(dst + src_rgb, 0.0, 255.0)
    elif blend_mode == "Overlay":
        low = 2.0 * dst * src_rgb / 255.0
        high = 255.0 - 2.0 * (255.0 - dst) * (255.0 - src_rgb) / 255.0
        blended = np.where(dst < 127.5, low, high)
    else:
        blended = src_rgb
    return dst * (1.0 - a) + blended * a


def _resolve_input_path(raw: str | Path, base_dir: Path) -> Path:
    p = Path(raw)
    if p.is_absolute():
        return p
    cand = (base_dir / p)
    if cand.is_file():
        return cand.resolve()
    if p.is_file():
        return p.resolve()
    return cand.resolve()


def _resolve_layer_rgba(layer: dict[str, Any], width: int, height: int, base_dir: Path) -> np.ndarray:
    if layer.get("shutterBars"):
        in_f = float(layer.get("inFrame", 0))
        out_f = float(layer.get("outFrame", in_f + 10))
        mid_t = 0.5 * (in_f + out_f)
        return render_shutter_bars_rgba(width, height, layer["shutterBars"], mid_t)
    if layer.get("flare"):
        in_f = float(layer.get("inFrame", 0))
        out_f = float(layer.get("outFrame", in_f + 10))
        mid_t = 0.5 * (in_f + out_f)
        return render_optical_flare_rgba(width, height, layer["flare"], mid_t)
    if layer.get("image"):
        p = _resolve_input_path(layer["image"], base_dir)
        rgba = _load_rgba(p)
        if layer.get("fitCanvas", True) and (rgba.shape[1] != width or rgba.shape[0] != height):
            rgba = cv2.resize(rgba, (width, height), interpolation=cv2.INTER_AREA)
        return rgba
    if layer.get("gradient"):
        return render_gradient_rgba(width, height, layer["gradient"])
    if layer.get("text"):
        tcfg = layer["text"]
        return render_text_layer_rgba(
            width,
            height,
            lines=tcfg.get("lines", []),
            font_size=int(tcfg.get("fontSize", 30)),
            line_sizes=tcfg.get("lineSizes"),
            color=tcfg.get("color", (255, 255, 255)),
            outline_color=tcfg.get("outlineColor", (0, 0, 0)),
            outline_width=int(tcfg.get("outlineWidth", 3)),
            align=str(tcfg.get("align", "center")),
            y_bottom=tcfg.get("yBottom"),
            font_path=tcfg.get("fontPath"),
        )
    col = _parse_color(layer.get("solid"), (0, 0, 0))
    out = np.empty((height, width, 4), dtype=np.uint8)
    out[..., 0], out[..., 1], out[..., 2], out[..., 3] = col[0], col[1], col[2], 255
    return out


def _export_studio_comp(
    comp_dir: Path,
    width: int,
    height: int,
    fps: float,
    total_frames: int,
    prepared_layers: list[tuple[dict[str, Any], np.ndarray]],
) -> tuple[Path, dict[str, Any]]:
    """Write a native, validated v12 Compositor `.comp` package with all PNG layers and tracks."""
    if comp_dir.exists():
        shutil.rmtree(comp_dir)
    (comp_dir / "images").mkdir(parents=True, exist_ok=True)

    manifest_layers: list[dict[str, Any]] = []
    tracks: list[dict[str, Any]] = []

    for idx, (layer, rgba) in enumerate(prepared_layers):
        lid = str(uuid.uuid4()).upper()
        _save_rgba(comp_dir / "images" / f"{lid}.png", rgba)
        in_f = max(0, int(layer.get("inFrame", 0)))
        out_f = min(total_frames, int(layer.get("outFrame", total_frames)))
        if out_f <= in_f:
            out_f = min(total_frames, in_f + 1)

        blend = str(layer.get("blendMode", "Normal"))
        valid_blends = {
            "Normal", "Darken", "Multiply", "Color Burn", "Linear Burn", "Lighten", "Screen",
            "Color Dodge", "Linear Dodge (Add)", "Overlay", "Soft Light", "Hard Light",
            "Vivid Light", "Linear Light", "Pin Light", "Hard Mix", "Difference",
            "Exclusion", "Subtract", "Divide", "Hue", "Saturation", "Color", "Luminosity",
        }
        if blend not in valid_blends:
            blend = "Normal"

        ml: dict[str, Any] = {
            "id": lid,
            "name": str(layer.get("name", f"Layer_{idx + 1:02d}")),
            "imageFile": f"{lid}.png",
            "isVisible": True,
            "isGroup": False,
            "opacity": float(layer.get("opacity", 1.0)),
            "blendMode": blend,
            "transform": {
                "origin": [0, 0],
                "size": [int(rgba.shape[1]), int(rgba.shape[0])],
                "rotation": 0,
                "flipX": False,
                "flipY": False,
                "sampling": "High quality",
            },
        }
        manifest_layers.append(ml)

        # Build timeline keyframes covering layer range (preserves exact speed curves in .comp!)
        raw_keys = layer.get("keyframes") or []
        key_frames = sorted({in_f, max(in_f, out_f - 1), *[max(in_f, min(out_f - 1, int(round(k["frame"])))) for k in raw_keys]})
        # Sample denser around active impactShakes or continuousShake for faithful GUI playback
        all_shakes = []
        if isinstance(layer.get("impactShake"), dict):
            all_shakes.append(layer["impactShake"])
        if isinstance(layer.get("impactShakes"), list):
            all_shakes.extend(s for s in layer["impactShakes"] if isinstance(s, dict))
        for sk in all_shakes:
            sf = int(round(float(sk.get("frame", in_f))))
            key_frames = sorted(set(key_frames) | {f for f in range(sf, min(out_f, sf + 7)) if in_f <= f < out_f})
        if isinstance(layer.get("continuousShake"), dict):
            cs_s = max(in_f, int(round(float(layer["continuousShake"].get("startFrame", in_f)))))
            cs_e = min(out_f - 1, int(round(float(layer["continuousShake"].get("endFrame", out_f - 1)))))
            key_frames = sorted(set(key_frames) | set(range(cs_s, cs_e + 1, 2)))

        track: dict[str, Any] = {
            "layerID": lid,
            "inFrame": in_f,
            "outFrame": out_f,
            "positionX": [],
            "positionY": [],
            "scaleX": [],
            "scaleY": [],
            "rotation": [],
            "opacity": [],
        }
        for kf in key_frames:
            st = _eval_layer_state(layer, float(kf))
            track["positionX"].append({"frame": kf, "value": round(width * 0.5 + st["x"], 3)})
            track["positionY"].append({"frame": kf, "value": round(height * 0.5 + st["y"], 3)})
            track["scaleX"].append({"frame": kf, "value": round(st["scaleX"], 4)})
            track["scaleY"].append({"frame": kf, "value": round(st["scaleY"], 4)})
            track["rotation"].append({"frame": kf, "value": round(st["rotation"], 3)})
            track["opacity"].append({"frame": kf, "value": round(st["opacity"], 4)})
        tracks.append(track)

    manifest = {
        "format": "com.compositor.project",
        "version": 12,
        "colorSpace": "sRGB",
        "resolution": 72,
        "documentID": str(uuid.uuid4()).upper(),
        "width": int(width),
        "height": int(height),
        "activeLayerID": manifest_layers[0]["id"],
        "layers": manifest_layers,
        "timeline": {
            "durationFrames": int(total_frames),
            "framesPerSecond": int(max(1, min(120, round(fps)))),
            "loop": True,
            "tracks": tracks,
        },
    }
    tmp = comp_dir / ".manifest.json.tmp"
    tmp.write_bytes(json.dumps(manifest, ensure_ascii=False, indent=2).encode("utf-8"))
    os.replace(tmp, comp_dir / "manifest.json")
    validation = validate_comp_package(comp_dir)
    return comp_dir, validation


def build_from_spec(
    spec_path: str | Path,
    out_dir: str | Path,
    preview_only: bool = False,
    reference_path: str | Path | None = None,
    audio_path: str | Path | None = None,
    frame_range: tuple[int, int] | None = None,
) -> dict[str, Any]:
    """Compile a declarative Shot Spec into a validated `.comp` package and rendered video/preview."""
    t0 = time.perf_counter()
    sp = Path(spec_path)
    raw_text = sp.read_text(encoding="utf-8")
    if sp.suffix.lower() in {".yml", ".yaml"}:
        import yaml
        spec = yaml.safe_load(raw_text)
    else:
        spec = json.loads(raw_text)

    out_p = Path(out_dir)
    out_p.mkdir(parents=True, exist_ok=True)
    base_dir = sp.parent

    width = int(spec.get("width", 1280))
    height = int(spec.get("height", 720))
    fps = float(spec.get("fps", 30.0))
    total_frames = int(spec.get("durationFrames", 120))
    shutter_angle = float(spec.get("shutterAngle", 0.65))
    project_name = str(spec.get("projectName", "StudioProject"))
    global_holds = {int(x) for x in (spec.get("cadenceHoldFrames") or [])}
    spec_layers = list(spec.get("layers") or [])
    if not spec_layers:
        raise ValueError("Shot Spec has no layers")

    # Resolve all layer textures once in memory; pre-apply static grades & precompute SDF caches for shapeMorph!
    prepared: list[tuple[dict[str, Any], np.ndarray]] = []
    render_prepared: list[tuple[dict[str, Any], np.ndarray, bool, dict[str, Any] | None]] = []
    for layer in spec_layers:
        rgba = _resolve_layer_rgba(layer, width, height, base_dir)
        prepared.append((layer, rgba))
        grade = layer.get("grade")
        anim_grade = _grade_is_animated(grade)
        morph_cache: dict[str, Any] | None = None
        sm = layer.get("shapeMorph")
        if isinstance(sm, dict) and sm.get("targetImage"):
            tp = _resolve_input_path(sm["targetImage"], base_dir)
            tgt = _load_rgba(tp)
            if tgt.shape[1] != rgba.shape[1] or tgt.shape[0] != rgba.shape[0]:
                tgt = cv2.resize(tgt, (rgba.shape[1], rgba.shape[0]), interpolation=cv2.INTER_AREA)
            morph_cache = {
                "targetRgba": tgt,
                "sdfA": _compute_alpha_sdf(rgba[..., 3]),
                "sdfB": _compute_alpha_sdf(tgt[..., 3]),
            }
        if grade and not anim_grade and not layer.get("shutterBars") and not layer.get("flare") and morph_cache is None:
            graded = rgba.copy()
            graded[..., :3] = _apply_grade(rgba[..., :3].astype(np.float32), grade, 0.0).astype(np.uint8)
            render_prepared.append((layer, graded, False, morph_cache))
        else:
            render_prepared.append((layer, rgba, bool(grade), morph_cache))

    # 1. Always emit native validated `.comp` package (skip redundant rewrite on quick range preview)
    comp_dir, comp_val = _export_studio_comp(
        out_p / f"{project_name}.comp",
        width,
        height,
        fps,
        total_frames,
        prepared,
    )

    def _effective_time(t: float, layer_holds: set[int]) -> float:
        holds = global_holds | layer_holds
        if not holds:
            return t
        fi = int(round(t))
        if fi in holds and abs(t - fi) < 0.45:
            prev = fi - 1
            while prev > 0 and prev in holds:
                prev -= 1
            return float(max(0, prev))
        return t

    def _render_instant(t: float) -> np.ndarray:
        canvas = np.zeros((height, width, 3), dtype=np.float32)
        for layer, src_rgba, needs_dyn_grade, morph_cache in render_prepared:
            in_f = float(layer.get("inFrame", 0))
            out_f = float(layer.get("outFrame", total_frames))
            if t < in_f - 0.5 or t >= out_f - 0.5:
                continue
            l_holds = {int(x) for x in (layer.get("holdFrames") or [])}
            t_eff = _effective_time(t, l_holds)
            st = _eval_layer_state(layer, t_eff)
            if st["opacity"] <= 1e-4:
                continue

            if layer.get("shutterBars"):
                cur_rgba = render_shutter_bars_rgba(width, height, layer["shutterBars"], t_eff)
            elif layer.get("flare"):
                cur_rgba = render_optical_flare_rgba(width, height, layer["flare"], t_eff)
            else:
                cur_rgba = src_rgba
                if morph_cache is not None and isinstance(layer.get("shapeMorph"), dict):
                    cur_rgba = _apply_shape_morph_rgba(cur_rgba, morph_cache, layer["shapeMorph"], t_eff)
                if isinstance(layer.get("clothWave"), dict):
                    cur_rgba = _apply_cloth_wave_rgba(cur_rgba, layer["clothWave"], t_eff)
                if isinstance(layer.get("puppetPins"), dict):
                    cur_rgba = _apply_puppet_pins_rgba(cur_rgba, layer["puppetPins"], t_eff)

            is_identity = (
                cur_rgba.shape[1] == width
                and cur_rgba.shape[0] == height
                and abs(st["x"]) < 1e-3
                and abs(st["y"]) < 1e-3
                and abs(st["scaleX"] - 1.0) < 1e-4
                and abs(st["scaleY"] - 1.0) < 1e-4
                and abs(st["rotation"]) < 1e-3
            )
            if is_identity:
                warped = cur_rgba
            else:
                edge_mode = str(layer.get("edgeMode", "clamp"))
                warped = _warp_rgba_layer(cur_rgba, width, height, st, edge_mode=edge_mode)

            rgb_f = warped[..., :3].astype(np.float32)
            alpha_f = (warped[..., 3].astype(np.float32) / 255.0) * st["opacity"]

            if needs_dyn_grade and layer.get("grade"):
                rgb_f = _apply_grade(rgb_f, layer["grade"], t_eff)
            if layer.get("wipe"):
                alpha_f = _apply_wipe_alpha(alpha_f, layer["wipe"], t_eff)
            if layer.get("reveal"):
                alpha_f = _apply_reveal_alpha(alpha_f, layer["reveal"], t_eff)
            if layer.get("blur"):
                rad = _eval_channel(t_eff, layer["blur"], "radius", 0.0)
                if rad >= 0.6:
                    k = max(3, int(round(rad * 2.0)) | 1)
                    rgb_f = cv2.GaussianBlur(rgb_f, (k, k), rad * 0.5)
                    alpha_f = cv2.GaussianBlur(alpha_f, (k, k), rad * 0.5)

            canvas = _blend_over(canvas, rgb_f, alpha_f, str(layer.get("blendMode", "Normal")))

        # Optional global flashes / mosaic beats
        for fl in spec.get("flashes") or []:
            ff = float(fl.get("frame", -999))
            dur = max(0.5, float(fl.get("duration", 2.0)))
            dist = abs(t - ff)
            if dist < dur:
                k = (1.0 - dist / dur) * float(fl.get("peakOpacity", 0.6))
                fcol = np.array(_parse_color(fl.get("color"), (255, 255, 255)), dtype=np.float32)
                canvas = canvas * (1.0 - k) + fcol[None, None, :] * k

        mosaic = spec.get("mosaic")
        if isinstance(mosaic, dict):
            m_frames = set(int(x) for x in mosaic.get("frames", []))
            if int(round(t)) in m_frames:
                bs = max(4, int(mosaic.get("blockSize", 28)))
                small = cv2.resize(canvas, (max(1, width // bs), max(1, height // bs)), interpolation=cv2.INTER_AREA)
                canvas = cv2.resize(small, (width, height), interpolation=cv2.INTER_NEAREST)

        return np.clip(canvas, 0, 255).astype(np.uint8)

    def _velocity_hint(f: int) -> float:
        if f in global_holds:
            return 0.0
        vmax = 0.0
        for layer, _ in prepared:
            in_f = int(layer.get("inFrame", 0))
            out_f = int(layer.get("outFrame", total_frames))
            if not (in_f <= f < out_f):
                continue
            if layer.get("shutterBlur") is False or layer.get("shutterBars"):
                continue
            if f in set(int(x) for x in (layer.get("holdFrames") or [])):
                continue
            # Never shutter-blur across a stepped `hold` keyframe discontinuity (prevents double-exposure cut ghosts!)
            kfs = layer.get("keyframes") or []
            has_hold_step = any(
                str(k.get("easing", "")) == "hold" and abs(float(k.get("frame", -999)) - (f - 1)) <= 1.0
                for k in kfs
            )
            if has_hold_step:
                continue
            s0 = _eval_layer_state(layer, max(float(in_f), f - 0.5))
            s1 = _eval_layer_state(layer, min(float(out_f - 1), f + 0.5))
            dv = (
                math.hypot(s1["x"] - s0["x"], s1["y"] - s0["y"]) / max(1.0, width * 0.25)
                + abs(s1["scaleX"] - s0["scaleX"]) * 2.5
                + abs(s1["rotation"] - s0["rotation"]) / 18.0
            )
            if layer.get("wipe"):
                w_s = float(layer["wipe"].get("startFrame", -9))
                w_e = float(layer["wipe"].get("endFrame", -9))
                if w_s <= f <= w_e:
                    dv = max(dv, 0.12)
            vmax = max(vmax, dv)
        return vmax

    # 2. Fast Preview Mode (< 1s!) or Single-Shot Range Strip Mode
    if preview_only or frame_range is not None:
        if frame_range is not None:
            r0 = max(0, int(frame_range[0]))
            r1 = min(total_frames - 1, int(frame_range[1]))
            step_r = max(1, (r1 - r0 + 1) // 16)
            picks = list(range(r0, r1 + 1, step_r))[:20]
        else:
            picks = sorted(set(
                list(range(0, total_frames, max(1, total_frames // 12)))
                + [max(0, min(total_frames - 1, int(l.get("inFrame", 0)))) for l in spec_layers]
                + [total_frames - 1]
            ))[:16]
        tw, th = 320, 180
        cols = 4
        rows_n = (len(picks) + cols - 1) // cols
        strip = np.zeros((rows_n * th, cols * tw, 3), dtype=np.uint8)
        for i, fidx in enumerate(picks):
            fr = render_shutter_blur(_render_instant, float(fidx), _velocity_hint(fidx), shutter_angle=shutter_angle)
            r, c = divmod(i, cols)
            tile = cv2.resize(fr, (tw, th), interpolation=cv2.INTER_AREA)
            cv2.rectangle(tile, (0, 0), (88, 24), (0, 0, 0), -1)
            cv2.putText(tile, f"f={fidx:03d}", (6, 18), cv2.FONT_HERSHEY_SIMPLEX, 0.6, (255, 235, 60), 2, cv2.LINE_AA)
            strip[r * th:(r + 1) * th, c * tw:(c + 1) * tw] = tile
        suffix = f"_f{picks[0]:03d}_{picks[-1]:03d}" if frame_range is not None and picks else "_preview"
        prev_path = out_p / f"{project_name}{suffix}.jpg"
        Image.fromarray(strip).save(prev_path, quality=90)
        return {
            "ok": True,
            "mode": "range" if frame_range is not None else "preview",
            "compPath": str(comp_dir),
            "compValidation": comp_val,
            "previewPath": str(prev_path),
            "elapsedSec": round(time.perf_counter() - t0, 2),
        }

    # 3. Full Render (with automatic velocity-driven shutter motion blur & crisp hold reuse!)
    frames_out: list[np.ndarray] = []
    blurred_frames = 0
    for f in range(total_frames):
        if f > 0 and f in global_holds:
            frames_out.append(frames_out[-1].copy())
            continue
        vh = _velocity_hint(f)
        if vh >= 0.04 and shutter_angle > 0.0:
            blurred_frames += 1
        fr = render_shutter_blur(_render_instant, float(f), vh if shutter_angle > 0.0 else 0.0, shutter_angle=shutter_angle)
        frames_out.append(fr)

    raw_video = out_p / f".{project_name}_noaudio.mp4"
    final_video = out_p / f"{project_name}.mp4"
    writer = imageio_ffmpeg.write_frames(
        str(raw_video),
        size=(width, height),
        fps=fps,
        codec="libx264",
        pix_fmt_in="rgb24",
        pix_fmt_out="yuv420p",
        macro_block_size=1,
        output_params=["-crf", "16", "-preset", "fast"],
    )
    writer.send(None)
    for fr in frames_out:
        writer.send(fr.tobytes())
    writer.close()

    # Mux exact frame-0 synced audio when provided
    resolved_audio = audio_path or spec.get("audio")
    if resolved_audio:
        ap = _resolve_input_path(resolved_audio, base_dir)
        if ap.is_file():
            ffmpeg_exe = imageio_ffmpeg.get_ffmpeg_exe()
            dur_s = total_frames / max(1e-6, fps)
            res = subprocess.run(
                [ffmpeg_exe, "-y", "-hide_banner", "-loglevel", "error",
                 "-i", str(raw_video), "-i", str(ap),
                 "-map", "0:v:0", "-map", "1:a:0",
                 "-c:v", "copy", "-c:a", "aac", "-b:a", "192k", "-t", f"{dur_s:.6f}",
                 str(final_video)],
                capture_output=True, text=True, timeout=60,
            )
            if res.returncode == 0 and final_video.is_file():
                raw_video.unlink(missing_ok=True)
            else:
                shutil.move(str(raw_video), str(final_video))
        else:
            shutil.move(str(raw_video), str(final_video))
    else:
        shutil.move(str(raw_video), str(final_video))

    result: dict[str, Any] = {
        "ok": True,
        "mode": "full",
        "compPath": str(comp_dir),
        "compValidation": comp_val,
        "videoPath": str(final_video),
        "frameCount": total_frames,
        "fps": fps,
        "shutterBlurredFrames": blurred_frames,
        "elapsedSec": round(time.perf_counter() - t0, 2),
    }

    # 4. Optional side-by-side comparison video + quick guardrail QA
    if reference_path and Path(reference_path).is_file():
        cap = cv2.VideoCapture(str(reference_path))
        ref_frames = []
        while len(ref_frames) < total_frames:
            ok, bgr = cap.read()
            if not ok:
                break
            rgb_r = cv2.cvtColor(bgr, cv2.COLOR_BGR2RGB)
            if (rgb_r.shape[1], rgb_r.shape[0]) != (width, height):
                rgb_r = cv2.resize(rgb_r, (width, height), interpolation=cv2.INTER_AREA)
            ref_frames.append(rgb_r)
        cap.release()

        if ref_frames:
            cnt = min(len(ref_frames), len(frames_out))
            cmp_raw = out_p / f".Compare_{project_name}_noaudio.mp4"
            cmp_final = out_p / f"Compare_{project_name}.mp4"
            cw = imageio_ffmpeg.write_frames(
                str(cmp_raw),
                size=(width * 2, height),
                fps=fps,
                codec="libx264",
                pix_fmt_in="rgb24",
                pix_fmt_out="yuv420p",
                macro_block_size=1,
                output_params=["-crf", "18", "-preset", "fast"],
            )
            cw.send(None)
            for i in range(cnt):
                pair = np.concatenate((ref_frames[i], frames_out[i]), axis=1)
                cw.send(pair.tobytes())
            cw.close()
            if final_video.is_file():
                ffmpeg_exe = imageio_ffmpeg.get_ffmpeg_exe()
                res = subprocess.run(
                    [ffmpeg_exe, "-y", "-hide_banner", "-loglevel", "error",
                     "-i", str(cmp_raw), "-i", str(final_video),
                     "-map", "0:v:0", "-map", "1:a?", "-c:v", "copy", "-c:a", "copy", str(cmp_final)],
                    capture_output=True, text=True, timeout=60,
                )
                if res.returncode == 0 and cmp_final.is_file():
                    cmp_raw.unlink(missing_ok=True)
                else:
                    shutil.move(str(cmp_raw), str(cmp_final))
            else:
                shutil.move(str(cmp_raw), str(cmp_final))
            result["compareVideoPath"] = str(cmp_final)

            # Quick RGB delta + full temporal rhythm/shake/shadow audit ("motion_audit.png")
            deltas = [float(np.mean(np.abs(ref_frames[i].astype(np.float32) - frames_out[i].astype(np.float32)))) for i in range(cnt)]
            result["quickMetrics"] = {
                "meanAbsRgbDelta": round(float(np.mean(deltas)), 2),
                "maxAbsRgbDelta": round(float(np.max(deltas)), 2),
                "comparedFrames": cnt,
            }
            ref_ui = detect_persistent_ui_regions(ref_frames[:cnt])
            ref_beats = segment_video_beats(ref_frames[:cnt], ref_ui["uiMask"])
            audit_shots = [{"id": f"S{idx + 1:02d}", "start": int(b["start"]), "end": int(b["end"])} for idx, b in enumerate(ref_beats)]
            t_audit = audit_temporal_fidelity(
                ref_frames[:cnt],
                frames_out[:cnt],
                out_plot_path=out_p / f"motion_audit_{project_name}.png",
                shots=audit_shots,
            )
            (out_p / f"motion_audit_{project_name}.json").write_text(json.dumps(t_audit, indent=2), encoding="utf-8")
            result["temporalAudit"] = t_audit

            # Auto-emit side-by-side REF (left) vs CAND (right) inspection strip covering every shot & transition!
            pick_set: set[int] = {0, max(0, cnt - 1)}
            for sh in audit_shots:
                s, e = int(sh["start"]), int(sh["end"])
                for fi in (s, min(cnt - 1, s + 1), (s + e) // 2, max(0, e - 1), e):
                    if 0 <= fi < cnt:
                        pick_set.add(fi)
            strip_picks = sorted(pick_set)
            if len(strip_picks) > 16:
                idxs = np.linspace(0, len(strip_picks) - 1, 16).round().astype(int)
                strip_picks = [strip_picks[i] for i in sorted(set(idxs.tolist()))]
            rows_cmp = []
            for fi in strip_picks:
                pair_rgb = np.concatenate((ref_frames[fi], frames_out[fi]), axis=1)
                row_im = cv2.resize(pair_rgb, (1024, 288), interpolation=cv2.INTER_AREA)
                cv2.rectangle(row_im, (0, 0), (310, 24), (0, 0, 0), -1)
                cv2.putText(row_im, f"f{fi:03d}  REF (left) vs {project_name} (right)", (8, 17),
                            cv2.FONT_HERSHEY_SIMPLEX, 0.52, (255, 235, 60), 1, cv2.LINE_AA)
                rows_cmp.append(row_im)
            if rows_cmp:
                cmp_strip_path = out_p / f"compare_strips_{project_name}.jpg"
                Image.fromarray(np.vstack(rows_cmp)).save(cmp_strip_path, quality=85)
                result["compareStripPath"] = str(cmp_strip_path)
    else:
        # 5. Creative / Reference-Free Mode: auto-emit 4x4 director storyboard review strip + standalone craft audit
        self_audit = audit_standalone_quality(frames_out)
        (out_p / f"self_audit_{project_name}.json").write_text(json.dumps(self_audit, indent=2), encoding="utf-8")
        result["selfAudit"] = self_audit

        pick_set: set[int] = {0, max(0, total_frames - 1)}
        for lyr in spec_layers:
            inf = max(0, min(total_frames - 1, int(lyr.get("inFrame", 0))))
            pick_set.add(inf)
            if inf + 2 < total_frames:
                pick_set.add(inf + 2)
        for fi in range(0, total_frames, max(1, total_frames // 14)):
            pick_set.add(fi)
        picks = sorted(pick_set)
        if len(picks) > 16:
            idxs = np.linspace(0, len(picks) - 1, 16).round().astype(int)
            picks = [picks[i] for i in sorted(set(idxs.tolist()))]
        tw, th = 320, 180
        cols = 4
        rows_n = max(1, (len(picks) + cols - 1) // cols)
        board = np.zeros((rows_n * th, cols * tw, 3), dtype=np.uint8)
        for i, fi in enumerate(picks):
            r, c = divmod(i, cols)
            tile = cv2.resize(frames_out[fi], (tw, th), interpolation=cv2.INTER_AREA)
            cv2.rectangle(tile, (0, 0), (88, 24), (0, 0, 0), -1)
            cv2.putText(tile, f"f={fi:03d}", (6, 18), cv2.FONT_HERSHEY_SIMPLEX, 0.58, (255, 235, 60), 2, cv2.LINE_AA)
            board[r * th:(r + 1) * th, c * tw:(c + 1) * tw] = tile
        review_strip_path = out_p / f"review_strip_{project_name}.jpg"
        Image.fromarray(board).save(review_strip_path, quality=90)
        result["reviewStripPath"] = str(review_strip_path)

    return result


def audit_video_pair(
    reference_path: str | Path,
    candidate_path: str | Path,
    out_dir: str | Path,
    name: str = "audit",
) -> dict[str, Any]:
    """Run standalone temporal rhythm, shake, and shadow-evolution audit on any REF vs CAND video pair."""
    def _read_rgb(vp: Path) -> list[np.ndarray]:
        cap = cv2.VideoCapture(str(vp))
        if not cap.isOpened():
            raise ValueError(f"Cannot open video: {vp}")
        out = []
        while True:
            ok, bgr = cap.read()
            if not ok:
                break
            out.append(cv2.cvtColor(bgr, cv2.COLOR_BGR2RGB))
        cap.release()
        return out

    ref_frames = _read_rgb(Path(reference_path))
    cand_frames = _read_rgb(Path(candidate_path))
    n = min(len(ref_frames), len(cand_frames))
    if n == 0:
        raise ValueError("One of the videos had 0 frames")

    out_p = Path(out_dir)
    out_p.mkdir(parents=True, exist_ok=True)
    ref_ui = detect_persistent_ui_regions(ref_frames[:n])
    ref_beats = segment_video_beats(ref_frames[:n], ref_ui["uiMask"])
    shots = [{"id": f"S{idx + 1:02d}", "start": int(b["start"]), "end": int(b["end"])} for idx, b in enumerate(ref_beats)]

    report = audit_temporal_fidelity(
        ref_frames[:n],
        cand_frames[:n],
        out_plot_path=out_p / f"motion_audit_{name}.png",
        shots=shots,
    )
    json_path = out_p / f"motion_audit_{name}.json"
    json_path.write_text(json.dumps(report, indent=2), encoding="utf-8")
    report["jsonPath"] = str(json_path)
    return report
