#!/usr/bin/env python3
"""Create editable-source finish variants without copying reference pixels.

The lab keeps each supplied artwork's alpha channel, then offers thresholded
ink treatments and a three-tone posterization for visual comparison. Authors
remain responsible for matching the reference's finish and geometry.
"""

from __future__ import annotations

import argparse
import importlib.util
from pathlib import Path

import cv2
import numpy as np
from PIL import Image, ImageDraw, ImageFont


def _load_cel_noir_finish():
    spec = importlib.util.spec_from_file_location(
        "comic_finish", Path(__file__).with_name("comic_finish.py")
    )
    mod = importlib.util.module_from_spec(spec)
    assert spec and spec.loader
    spec.loader.exec_module(mod)
    return mod.cel_noir_finish


DEFAULT_THRESHOLDS = (25, 35, 50, 65)
LABEL_HEIGHT = 30
PREVIEW_SIZE = (320, 320)


def read_bgra(path: Path) -> np.ndarray:
    data = np.fromfile(path, dtype=np.uint8)
    image = cv2.imdecode(data, cv2.IMREAD_UNCHANGED)
    if image is None:
        raise RuntimeError(f"Could not read artwork: {path}")
    if image.ndim == 2:
        image = cv2.cvtColor(image, cv2.COLOR_GRAY2BGRA)
    elif image.shape[2] == 3:
        image = cv2.cvtColor(image, cv2.COLOR_BGR2BGRA)
    elif image.shape[2] != 4:
        raise RuntimeError(f"Unsupported channel count: {image.shape[2]}")
    return image


def write_bgra(path: Path, image: np.ndarray) -> None:
    ok, encoded = cv2.imencode(".png", image)
    if not ok:
        raise RuntimeError(f"Could not encode PNG: {path}")
    path.parent.mkdir(parents=True, exist_ok=True)
    encoded.tofile(str(path))


def finish_variants(
    image: np.ndarray,
    thresholds: tuple[int, ...] = DEFAULT_THRESHOLDS,
) -> dict[str, np.ndarray]:
    if image.ndim != 3 or image.shape[2] != 4:
        raise ValueError("Expected a BGRA image.")
    alpha = image[:, :, 3]
    luminance = cv2.cvtColor(image[:, :, :3], cv2.COLOR_BGR2GRAY)
    variants: dict[str, np.ndarray] = {}
    for threshold in thresholds:
        if threshold <= 0 or threshold >= 100:
            raise ValueError("thresholds must be between 1 and 99")
        high = luminance >= round(threshold * 255 / 100)
        output = np.zeros_like(image)
        for channel in range(3):
            output[:, :, channel][high] = 255
        output[:, :, 3] = alpha
        variants[f"ink-{threshold:02d}"] = output

    levels = np.digitize(
        luminance,
        bins=np.array([40, 105, 170, 220], dtype=np.uint8),
        right=True,
    )
    palette = np.array([0, 48, 128, 205, 255], dtype=np.uint8)
    poster = np.zeros_like(image)
    for channel in range(3):
        poster[:, :, channel] = palette[levels]
    poster[:, :, 3] = alpha
    variants["poster-5"] = poster

    cel_noir = _load_cel_noir_finish()
    rgba = cv2.cvtColor(image, cv2.COLOR_BGRA2RGBA)
    variants["cel-noir"] = cv2.cvtColor(cel_noir(rgba, halftone_mid=False), cv2.COLOR_RGBA2BGRA)
    variants["cel-noir-dots"] = cv2.cvtColor(cel_noir(rgba, halftone_mid=True), cv2.COLOR_RGBA2BGRA)
    return variants


def preview_on_checker(image: np.ndarray, size: tuple[int, int]) -> Image.Image:
    background = Image.new("RGB", image.shape[1::-1], (232, 232, 232))
    draw = ImageDraw.Draw(background)
    tile = 16
    for y in range(0, image.shape[0], tile):
        for x in range(0, image.shape[1], tile):
            if (x // tile + y // tile) % 2:
                draw.rectangle((x, y, x + tile - 1, y + tile - 1), fill=(198, 198, 198))
    rgba = cv2.cvtColor(image, cv2.COLOR_BGRA2RGBA)
    foreground = Image.fromarray(rgba, "RGBA")
    background.paste(foreground, (0, 0), foreground)
    background.thumbnail(size, Image.Resampling.LANCZOS)
    return background


def load_font(size: int = 16):
    for path in (
        Path("C:/Windows/Fonts/segoeui.ttf"),
        Path("C:/Windows/Fonts/arial.ttf"),
    ):
        if path.is_file():
            return ImageFont.truetype(str(path), size)
    return ImageFont.load_default()


def write_contact_sheet(
    path: Path,
    original: np.ndarray,
    variants: dict[str, np.ndarray],
) -> None:
    entries = [("source", original), *variants.items()]
    width = PREVIEW_SIZE[0] * 3
    height = (PREVIEW_SIZE[1] + LABEL_HEIGHT) * 2
    sheet = Image.new("RGB", (width, height), (38, 38, 42))
    draw = ImageDraw.Draw(sheet)
    font = load_font()
    for index, (label, image) in enumerate(entries):
        column, row = index % 3, index // 3
        left = column * PREVIEW_SIZE[0]
        top = row * (PREVIEW_SIZE[1] + LABEL_HEIGHT)
        preview = preview_on_checker(image, PREVIEW_SIZE)
        x = left + (PREVIEW_SIZE[0] - preview.width) // 2
        y = top + (PREVIEW_SIZE[1] - preview.height) // 2
        sheet.paste(preview, (x, y))
        draw.text((left + 10, top + PREVIEW_SIZE[1] + 6), label, fill="white", font=font)
    sheet.save(path)


def main() -> int:
    parser = argparse.ArgumentParser(
        description="Create alpha-preserving ink and poster finish variants."
    )
    parser.add_argument("--source", required=True, type=Path)
    parser.add_argument("--output", required=True, type=Path)
    parser.add_argument(
        "--thresholds",
        default=",".join(str(value) for value in DEFAULT_THRESHOLDS),
        help="Comma-separated dark-ink thresholds from 1 to 99.",
    )
    args = parser.parse_args()
    source = args.source.resolve()
    output = args.output.resolve()
    if output.exists():
        parser.error(f"output already exists: {output}")
    thresholds = tuple(int(value.strip()) for value in args.thresholds.split(","))
    image = read_bgra(source)
    variants = finish_variants(image, thresholds)
    output.mkdir(parents=True)
    write_bgra(output / "source.png", image)
    for name, variant in variants.items():
        write_bgra(output / f"{name}.png", variant)
    write_contact_sheet(output / "contact.png", image, variants)
    print(output / "contact.png")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
