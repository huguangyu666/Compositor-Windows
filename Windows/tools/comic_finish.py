#!/usr/bin/env python3
"""Graphic-novel post-processing utilities: clean solid-bg matting, comic halftone dot screens, rim strokes, and glitch blur."""

from __future__ import annotations

import argparse
from pathlib import Path
import cv2
import numpy as np


def read_rgba(path: Path) -> np.ndarray:
    data = np.fromfile(path, dtype=np.uint8)
    img = cv2.imdecode(data, cv2.IMREAD_UNCHANGED)
    if img is None:
        raise RuntimeError(f"Failed to read image: {path}")
    if img.ndim == 2:
        return cv2.cvtColor(img, cv2.COLOR_GRAY2RGBA)
    if img.shape[2] == 3:
        return cv2.cvtColor(img, cv2.COLOR_BGR2RGBA)
    return cv2.cvtColor(img, cv2.COLOR_BGRA2RGBA)


def write_rgba(path: Path, rgba: np.ndarray) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    bgra = cv2.cvtColor(rgba, cv2.COLOR_RGBA2BGRA)
    ok, buf = cv2.imencode(".png", bgra)
    if not ok:
        raise RuntimeError(f"Failed to encode PNG: {path}")
    buf.tofile(str(path))


def matte_solid_background(rgba: np.ndarray, bg: str = "white", threshold: int = 236, softness: int = 18) -> np.ndarray:
    """Remove near-uniform white or black backdrop connected to image border using flood-fill + edge decontam."""
    h, w = rgba.shape[:2]
    rgb = rgba[:, :, :3].astype(np.float32)
    lum = cv2.cvtColor(rgba[:, :, :3], cv2.COLOR_RGB2GRAY)

    # Estimate border background color from 4 corners/edges
    border = np.concatenate([rgb[0, :], rgb[-1, :], rgb[:, 0], rgb[:, -1]], axis=0)
    bg_rgb = np.median(border, axis=0)
    dist = np.linalg.norm(rgb - bg_rgb[None, None, :], axis=2)

    if bg == "white":
        candidate = (lum >= threshold) & (np.max(rgb, axis=2) - np.min(rgb, axis=2) <= 28)
    elif bg == "black":
        candidate = (lum <= (255 - threshold))
    else:
        candidate = dist <= max(18, 255 - threshold)

    # Connected component from borders only so interior highlights (white teeth/eyes/stars) stay opaque!
    flood_mask = np.zeros((h + 2, w + 2), np.uint8)
    work = (candidate.astype(np.uint8)) * 255
    seeds = []
    for x in range(0, w, max(1, w // 40)):
        if work[0, x]:
            seeds.append((x, 0))
        if work[h - 1, x]:
            seeds.append((x, h - 1))
    for y in range(0, h, max(1, h // 40)):
        if work[y, 0]:
            seeds.append((0, y))
        if work[y, w - 1]:
            seeds.append((w - 1, y))

    bg_region = np.zeros((h, w), np.uint8)
    for sx, sy in seeds:
        if bg_region[sy, sx] == 0 and work[sy, sx] == 255:
            cv2.floodFill(work, flood_mask, (sx, sy), 128)
    bg_region = (work == 128)

    fg = (~bg_region).astype(np.float32) * 255.0
    if softness > 0:
        # Soft feather slightly inward to remove 1-2px bright fringe
        fg = cv2.GaussianBlur(fg, (0, 0), max(0.8, softness / 14.0))
        fg = np.clip((fg - 36.0) / (255.0 - 36.0) * 255.0, 0.0, 255.0)
        fg[bg_region] = 0.0

    # Color decontamination near fringe on white bg
    out = rgba.copy()
    alpha_f = np.clip(fg / 255.0, 0.0, 1.0)
    if bg == "white":
        fringe = (alpha_f > 0.02) & (alpha_f < 0.92)
        for c in range(3):
            channel = rgb[:, :, c]
            unmixed = np.clip((channel - (1.0 - alpha_f) * 255.0) / np.maximum(alpha_f, 0.15), 0.0, 255.0)
            rgb[:, :, c][fringe] = unmixed[fringe]
    out[:, :, :3] = np.clip(rgb, 0, 255).astype(np.uint8)
    out[:, :, 3] = np.clip(fg, 0, 255).astype(np.uint8)
    return out


def halftone_comic(rgba: np.ndarray, dot_spacing: int = 8, angle_deg: float = 35.0, dark_clip: int = 45, light_clip: int = 225) -> np.ndarray:
    """Convert image shading to bold graphic-novel monochrome + rotated halftone dot screen preserving alpha."""
    h, w = rgba.shape[:2]
    gray = cv2.cvtColor(rgba[:, :, :3], cv2.COLOR_RGB2GRAY).astype(np.float32)
    # Increase micro contrast for crisp comic print look
    stretched = np.clip((gray - dark_clip) / max(1.0, float(light_clip - dark_clip)), 0.0, 1.0)

    # Create rotated dot lattice grid
    yy, xx = np.mgrid[0:h, 0:w].astype(np.float32)
    rad = np.deg2rad(angle_deg)
    xr = xx * np.cos(rad) + yy * np.sin(rad)
    yr = -xx * np.sin(rad) + yy * np.cos(rad)
    # Distance to nearest lattice cell center normalized in [0, 1]
    u = np.mod(xr, dot_spacing) / dot_spacing - 0.5
    v = np.mod(yr, dot_spacing) / dot_spacing - 0.5
    dist = np.sqrt(u * u + v * v) * np.sqrt(2.0)

    # Darkness drives dot radius
    darkness = 1.0 - stretched
    dot_radius = np.sqrt(np.clip(darkness, 0.0, 1.0)) * 0.92
    # Crisp anti-aliased edge
    edge = 0.09
    ink_mask = np.clip((dot_radius - dist) / edge + 0.5, 0.0, 1.0)

    # Keep deep shadows pure solid black and brightest highlights pure white
    ink_mask[stretched < 0.08] = 1.0
    ink_mask[stretched > 0.92] = 0.0

    val = np.clip((1.0 - ink_mask) * 255.0, 0, 255).astype(np.uint8)
    out = np.zeros_like(rgba)
    out[:, :, 0] = val
    out[:, :, 1] = val
    out[:, :, 2] = val
    out[:, :, 3] = rgba[:, :, 3]
    return out


def add_rim_stroke(rgba: np.ndarray, color_rgb: tuple[int, int, int], width_px: int = 10, expand_px: int = 4) -> np.ndarray:
    """Place an electric comic aura / cutout border strictly behind the opaque foreground silhouette."""
    alpha = rgba[:, :, 3]
    k_total = max(3, (width_px + expand_px) * 2 + 1)
    kernel = cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (k_total, k_total))
    dilated = cv2.dilate(alpha, kernel)
    dilated = cv2.GaussianBlur(dilated, (5, 5), 1.0)

    stroke_layer = np.zeros_like(rgba, dtype=np.float32)
    stroke_layer[:, :, 0] = color_rgb[0]
    stroke_layer[:, :, 1] = color_rgb[1]
    stroke_layer[:, :, 2] = color_rgb[2]
    stroke_layer[:, :, 3] = dilated.astype(np.float32)

    fg_a = (alpha.astype(np.float32) / 255.0)[:, :, None]
    bg_a = (stroke_layer[:, :, 3] / 255.0)[:, :, None]
    out_a = fg_a + bg_a * (1.0 - fg_a)
    out_rgb = (rgba[:, :, :3].astype(np.float32) * fg_a + stroke_layer[:, :, :3] * bg_a * (1.0 - fg_a)) / np.maximum(out_a, 1e-5)

    out = np.zeros_like(rgba)
    out[:, :, :3] = np.clip(out_rgb, 0, 255).astype(np.uint8)
    out[:, :, 3] = np.clip(out_a[:, :, 0] * 255.0, 0, 255).astype(np.uint8)
    return out


def chromatic_speed_blur(rgba: np.ndarray, shift_x: int = 24, blur_len: int = 28) -> np.ndarray:
    """Horizontal speed-blur + red/cyan chromatic aberration impact effect."""
    h, w = rgba.shape[:2]
    k = np.zeros((blur_len, blur_len), dtype=np.float32)
    k[blur_len // 2, :] = 1.0 / blur_len
    blurred = cv2.filter2D(rgba, -1, k)
    r = np.roll(blurred[:, :, 0], shift_x, axis=1)
    g = blurred[:, :, 1]
    b = np.roll(blurred[:, :, 2], -shift_x, axis=1)
    out = blurred.copy()
    out[:, :, 0] = r
    out[:, :, 1] = g
    out[:, :, 2] = b
    return out


def tone_profile(rgba_or_rgb: np.ndarray, ignore_bottom_ratio: float = 0.0) -> dict:
    """Compute contrast percentiles and white/black/red balance on opaque pixels."""
    h = rgba_or_rgb.shape[0]
    crop_h = max(1, int(round(h * (1.0 - ignore_bottom_ratio))))
    sub = rgba_or_rgb[:crop_h]
    if sub.ndim == 3 and sub.shape[2] == 4:
        mask = sub[:, :, 3] >= 16
        rgb = sub[:, :, :3]
    else:
        mask = np.ones(sub.shape[:2], dtype=bool)
        rgb = sub[:, :, :3] if sub.ndim == 3 else np.repeat(sub[:, :, None], 3, axis=2)

    if not mask.any():
        return {"p10": 0.0, "p50": 0.0, "p90": 0.0, "white_over_215_pct": 0.0, "black_under_35_pct": 100.0, "red_pct": 0.0}

    lum = cv2.cvtColor(rgb, cv2.COLOR_RGB2GRAY).astype(np.float32)[mask]
    f = rgb[mask].astype(np.int16)
    red = (f[:, 0] > 135) & ((f[:, 0] - np.maximum(f[:, 1], f[:, 2])) > 65)
    white = np.min(f, axis=1) > 215
    black = (lum < 35.0) & ~red
    p10, p50, p90 = np.percentile(lum, [10, 50, 90])
    return {
        "p10": round(float(p10), 1),
        "p50": round(float(p50), 1),
        "p90": round(float(p90), 1),
        "white_over_215_pct": round(float(np.mean(white) * 100.0), 2),
        "black_under_35_pct": round(float(np.mean(black) * 100.0), 2),
        "red_pct": round(float(np.mean(red) * 100.0), 2),
    }


def cel_noir_finish(
    rgba: np.ndarray,
    dark_cut: int = 56,
    mid_cut: int = 122,
    bright_cut: int = 178,
    paper_white: int = 248,
    mid_ash: int = 212,
    shadow_black: int = 8,
    halftone_mid: bool = False,
    dot_spacing: int = 7,
    angle_deg: float = 35.0,
    preserve_red: bool = True,
    auto_level: bool = True,
    smooth_bilateral: bool = True,
) -> np.ndarray:
    """Convert soft photographic shading into crisp 3-tone manga/comic-noir ink plates.

    Uses edge-preserving bilateral smoothing before multi-tone posterization so skin
    planes read as clean cel ink contours rather than noisy photo grain. Preserves
    source alpha and optional crimson accents.
    """
    h, w = rgba.shape[:2]
    rgb = rgba[:, :, :3]
    alpha = rgba[:, :, 3]
    gray_u8 = cv2.cvtColor(rgb, cv2.COLOR_RGB2GRAY)
    if smooth_bilateral:
        # Preserve ink edges while flattening photo skin gradients into clean cel planes
        gray_u8 = cv2.bilateralFilter(gray_u8, d=7, sigmaColor=28, sigmaSpace=7)
    gray = gray_u8.astype(np.float32)

    opaque = alpha >= 16
    if auto_level and opaque.any():
        vals = gray[opaque]
        lo = float(np.percentile(vals, 4))
        hi = float(np.percentile(vals, 88))
        if hi - lo > 24.0:
            gray = np.clip((gray - lo) / (hi - lo) * 255.0, 0.0, 255.0)

    out_val = np.full((h, w), float(mid_ash), dtype=np.float32)
    out_val[gray <= dark_cut] = float(shadow_black)
    out_val[gray >= bright_cut] = float(paper_white)

    # Shaded midtone band: either crisp comic halftone dots or flat graphic cel ash
    mid_zone = (gray > dark_cut) & (gray < bright_cut)
    if halftone_mid and mid_zone.any():
        dots = halftone_comic(
            np.dstack([gray.astype(np.uint8)] * 3 + [alpha]),
            dot_spacing=dot_spacing,
            angle_deg=angle_deg,
            dark_clip=max(10, dark_cut - 8),
            light_clip=min(245, bright_cut + 8),
        )[:, :, 0].astype(np.float32)
        upper = mid_zone & (gray >= mid_cut)
        lower = mid_zone & (gray < mid_cut)
        out_val[upper] = np.where(dots[upper] > 128.0, float(paper_white), float(mid_ash))
        out_val[lower] = np.where(dots[lower] > 128.0, float(mid_ash), float(shadow_black))
    else:
        dark_mid_ash = round(shadow_black + (mid_ash - shadow_black) * 0.42)
        lower = (gray > dark_cut) & (gray < mid_cut)
        out_val[lower] = float(dark_mid_ash)

    val_u8 = np.clip(out_val, 0, 255).astype(np.uint8)
    out = np.empty_like(rgba)
    out[:, :, 0] = val_u8
    out[:, :, 1] = val_u8
    out[:, :, 2] = val_u8
    out[:, :, 3] = alpha

    if preserve_red:
        f = rgb.astype(np.int16)
        red_mask = (f[:, :, 0] > 135) & ((f[:, :, 0] - np.maximum(f[:, :, 1], f[:, :, 2])) > 55) & opaque
        out[:, :, 0][red_mask] = 236
        out[:, :, 1][red_mask] = 18
        out[:, :, 2][red_mask] = 24
    return out


def main() -> None:
    parser = argparse.ArgumentParser(description="Apply comic-noir finishes and matting to artwork.")
    sub = parser.add_subparsers(dest="cmd", required=True)

    p_matte = sub.add_parser("matte")
    p_matte.add_argument("src", type=Path)
    p_matte.add_argument("dst", type=Path)
    p_matte.add_argument("--bg", choices=["white", "black", "auto"], default="white")
    p_matte.add_argument("--threshold", type=int, default=232)

    p_half = sub.add_parser("halftone")
    p_half.add_argument("src", type=Path)
    p_half.add_argument("dst", type=Path)
    p_half.add_argument("--spacing", type=int, default=7)
    p_half.add_argument("--angle", type=float, default=35.0)
    p_half.add_argument("--dark-clip", type=int, default=42)
    p_half.add_argument("--light-clip", type=int, default=220)

    p_rim = sub.add_parser("rim")
    p_rim.add_argument("src", type=Path)
    p_rim.add_argument("dst", type=Path)
    p_rim.add_argument("--color", default="24,108,255")
    p_rim.add_argument("--width", type=int, default=12)

    p_chrom = sub.add_parser("chromatic")
    p_chrom.add_argument("src", type=Path)
    p_chrom.add_argument("dst", type=Path)
    p_chrom.add_argument("--shift", type=int, default=26)
    p_chrom.add_argument("--blur", type=int, default=29)

    p_cut = sub.add_parser("comic-cutout")
    p_cut.add_argument("src", type=Path)
    p_cut.add_argument("dst", type=Path)
    p_cut.add_argument("--bg", choices=["white", "black", "auto"], default="white")
    p_cut.add_argument("--threshold", type=int, default=232)
    p_cut.add_argument("--halftone", action="store_true")
    p_cut.add_argument("--spacing", type=int, default=7)
    p_cut.add_argument("--rim-color", default="")
    p_cut.add_argument("--rim-width", type=int, default=14)

    p_cel = sub.add_parser("cel-noir")
    p_cel.add_argument("src", type=Path)
    p_cel.add_argument("dst", type=Path)
    p_cel.add_argument("--dark-cut", type=int, default=56)
    p_cel.add_argument("--mid-cut", type=int, default=122)
    p_cel.add_argument("--bright-cut", type=int, default=178)
    p_cel.add_argument("--paper-white", type=int, default=248)
    p_cel.add_argument("--mid-ash", type=int, default=212)
    p_cel.add_argument("--halftone", action="store_true")
    p_cel.add_argument("--spacing", type=int, default=7)
    p_cel.add_argument("--no-red", action="store_true")

    p_tone = sub.add_parser("tone-profile")
    p_tone.add_argument("src", type=Path)
    p_tone.add_argument("--ignore-bottom", type=float, default=0.0)

    p_grid = sub.add_parser("grid")
    p_grid.add_argument("dst", type=Path)
    p_grid.add_argument("inputs", nargs="+", type=Path)
    p_grid.add_argument("--cols", type=int, default=4)

    args = parser.parse_args()
    if args.cmd == "tone-profile":
        import json
        print(json.dumps(tone_profile(read_rgba(args.src), ignore_bottom_ratio=args.ignore_bottom), indent=2))
        return

    if args.cmd == "grid":
        tiles = []
        tw, th = 384, 216
        for p in args.inputs:
            im = read_rgba(p)
            # Composite checkerboard behind alpha so transparency is immediately visible!
            cb = np.zeros((th, tw, 3), dtype=np.float32)
            yy, xx = np.mgrid[0:th, 0:tw]
            chk = ((xx // 16) + (yy // 16)) % 2
            cb[chk == 0] = [56, 56, 62]
            cb[chk == 1] = [84, 84, 92]
            resized = cv2.resize(im, (tw, th), interpolation=cv2.INTER_AREA)
            a = (resized[:, :, 3:4].astype(np.float32)) / 255.0
            comp = np.clip(resized[:, :, :3].astype(np.float32) * a + cb * (1.0 - a), 0, 255).astype(np.uint8)
            cv2.putText(comp, p.stem[:26], (8, 22), cv2.FONT_HERSHEY_SIMPLEX, 0.55, (255, 255, 0), 2, cv2.LINE_AA)
            tile = np.zeros((th, tw, 4), dtype=np.uint8)
            tile[:, :, :3] = comp
            tile[:, :, 3] = 255
            tiles.append(tile)
        cols = max(1, args.cols)
        rows = (len(tiles) + cols - 1) // cols
        canvas = np.zeros((rows * th, cols * tw, 4), dtype=np.uint8)
        canvas[:, :, 3] = 255
        for idx, tile in enumerate(tiles):
            r, c = divmod(idx, cols)
            canvas[r * th:(r + 1) * th, c * tw:(c + 1) * tw] = tile
        write_rgba(args.dst, canvas)
        return

    rgba = read_rgba(args.src)
    if args.cmd == "matte":
        out = matte_solid_background(rgba, bg=args.bg, threshold=args.threshold)
    elif args.cmd == "halftone":
        out = halftone_comic(rgba, dot_spacing=args.spacing, angle_deg=args.angle, dark_clip=args.dark_clip, light_clip=args.light_clip)
    elif args.cmd == "rim":
        c = tuple(int(v) for v in args.color.split(","))
        out = add_rim_stroke(rgba, color_rgb=(c[0], c[1], c[2]), width_px=args.width)
    elif args.cmd == "comic-cutout":
        out = matte_solid_background(rgba, bg=args.bg, threshold=args.threshold)
        if args.halftone:
            out = halftone_comic(out, dot_spacing=args.spacing)
        if args.rim_color:
            c = tuple(int(v) for v in args.rim_color.split(","))
            out = add_rim_stroke(out, color_rgb=(c[0], c[1], c[2]), width_px=args.rim_width)
    elif args.cmd == "cel-noir":
        out = cel_noir_finish(
            rgba,
            dark_cut=args.dark_cut,
            mid_cut=args.mid_cut,
            bright_cut=args.bright_cut,
            paper_white=args.paper_white,
            mid_ash=args.mid_ash,
            halftone_mid=args.halftone,
            dot_spacing=args.spacing,
            preserve_red=not args.no_red,
        )
    else:
        out = chromatic_speed_blur(rgba, shift_x=args.shift, blur_len=args.blur)
    write_rgba(args.dst, out)


if __name__ == "__main__":
    main()
