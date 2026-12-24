#!/usr/bin/env python3
"""Rank source artwork against reference video anchors.

This tool finds visual correspondences between supplied artwork and a reference
clip. It is intended to prevent blind recreation when the production already
has usable source art. A match is evidence for an editor to inspect, not an
automatic instruction to trace or reuse reference pixels.
"""

from __future__ import annotations

import argparse
import json
import math
import re
import shutil
from dataclasses import dataclass, field
from pathlib import Path
from typing import Iterable

import cv2
import numpy as np
from PIL import Image, ImageDraw, ImageFont


IMAGE_SUFFIXES = {".png", ".webp", ".jpg", ".jpeg", ".bmp", ".tif", ".tiff"}
REPORT_VERSION = 1
MATCH_MAX_EDGE = 1400
PREVIEW_MAX_EDGE = 1600


@dataclass
class AssetRegion:
    index: int
    bbox: tuple[int, int, int, int]
    keypoint_indices: list[int]


@dataclass
class Asset:
    path: Path
    width: int
    height: int
    scale: float
    gray: np.ndarray
    mask: np.ndarray
    keypoints: list[cv2.KeyPoint]
    descriptors: np.ndarray | None
    regions: list[AssetRegion]


@dataclass
class Frame:
    index: int
    image: np.ndarray
    gray: np.ndarray
    keypoints: list[cv2.KeyPoint]
    descriptors: np.ndarray | None


@dataclass
class Candidate:
    asset: Asset
    region: AssetRegion
    matches: int
    inliers: int
    inlier_ratio: float
    asset_feature_ratio: float
    score: float
    confidence: str
    homography: np.ndarray | None = field(default=None, repr=False)
    inlier_mask: np.ndarray | None = field(default=None, repr=False)

    def as_json(self, reference: Path, frame_index: int) -> dict:
        return {
            "rank": 0,
            "frame": frame_index,
            "asset": relative_or_absolute(self.asset.path, reference.parent),
            "region_index": self.region.index,
            "region_bbox": list(self.region.bbox),
            "width": self.asset.width,
            "height": self.asset.height,
            "matches": self.matches,
            "inliers": self.inliers,
            "inlier_ratio": round(self.inlier_ratio, 4),
            "asset_feature_ratio": round(self.asset_feature_ratio, 4),
            "score": round(self.score, 4),
            "confidence": self.confidence,
            "homography": (
                [[round(float(value), 5) for value in row] for row in self.homography]
                if self.homography is not None
                else None
            ),
        }


def parse_anchors(value: str | None, frame_count: int, sample_count: int) -> list[int]:
    if frame_count <= 0:
        raise ValueError("reference contains no frames")
    if value:
        anchors = sorted({int(item.strip()) for item in value.split(",") if item.strip()})
    else:
        count = min(max(2, sample_count), frame_count)
        anchors = sorted(
            {
                int(round(index * (frame_count - 1) / max(1, count - 1)))
                for index in range(count)
            }
        )
    invalid = [frame for frame in anchors if frame < 0 or frame >= frame_count]
    if invalid:
        raise ValueError(
            f"anchor frames must be between 0 and {frame_count - 1}: {invalid}"
        )
    return anchors


def select_motion_anchors(
    frame_count: int,
    sample_count: int,
    deltas: Iterable[float],
) -> list[int]:
    if frame_count <= 0:
        raise ValueError("reference contains no frames")
    count = min(max(2, sample_count), frame_count)
    if count == frame_count:
        return list(range(frame_count))
    selected = {0, frame_count - 1}
    ranked = sorted(
        ((float(delta), index) for index, delta in enumerate(deltas, start=1)),
        reverse=True,
    )
    minimum_distance = max(1, frame_count // max(6, count * 3))
    peak_slots = max(1, count // 2)
    for _, index in ranked:
        if len(selected) >= 2 + peak_slots:
            break
        if all(abs(index - existing) >= minimum_distance for existing in selected):
            selected.add(index)
    while len(selected) < count:
        best_index = None
        best_distance = -1
        for index in range(frame_count):
            if index in selected:
                continue
            distance = min(abs(index - existing) for existing in selected)
            if distance > best_distance:
                best_index = index
                best_distance = distance
        if best_index is None:
            break
        selected.add(best_index)
    return sorted(selected)


def detect_motion_anchors(
    capture: cv2.VideoCapture, frame_count: int, sample_count: int
) -> list[int]:
    capture.set(cv2.CAP_PROP_POS_FRAMES, 0)
    deltas: list[float] = []
    previous: np.ndarray | None = None
    while True:
        ok, frame = capture.read()
        if not ok:
            break
        small = cv2.resize(frame, (160, 90), interpolation=cv2.INTER_AREA)
        if previous is not None:
            deltas.append(
                float(np.mean(np.abs(small.astype(np.int16) - previous.astype(np.int16))))
            )
        previous = small
    return select_motion_anchors(len(deltas) + 1, sample_count, deltas)


def sanitize_name(value: str) -> str:
    name = re.sub(r"[^A-Za-z0-9._-]+", "-", value.strip()).strip(".-")
    return name or "asset"


def relative_or_absolute(path: Path, base: Path) -> str:
    try:
        return path.resolve().relative_to(base.resolve()).as_posix()
    except ValueError:
        return str(path.resolve())


def read_rgba(path: Path, max_edge: int | None = None) -> tuple[np.ndarray, float]:
    with Image.open(path) as source:
        image = source.convert("RGBA")
        original_width, original_height = image.size
        scale = 1.0
        if max_edge and max(image.size) > max_edge:
            scale = max_edge / max(image.size)
            resized = (
                max(1, round(image.width * scale)),
                max(1, round(image.height * scale)),
            )
            image = image.resize(resized, Image.Resampling.LANCZOS)
        rgba = np.asarray(image, dtype=np.uint8)
    return rgba, scale


def rgba_gray(rgba: np.ndarray) -> np.ndarray:
    rgb = cv2.cvtColor(rgba[:, :, :3], cv2.COLOR_RGB2BGR)
    return cv2.cvtColor(rgb, cv2.COLOR_BGR2GRAY)


def feature_mask(rgba: np.ndarray) -> np.ndarray:
    alpha = rgba[:, :, 3]
    if int(alpha.min(initial=255)) == 255:
        return np.full(alpha.shape, 255, dtype=np.uint8)
    mask = np.where(alpha > 16, 255, 0).astype(np.uint8)
    if cv2.countNonZero(mask) < 16:
        return mask
    kernel = np.ones((3, 3), np.uint8)
    return cv2.morphologyEx(mask, cv2.MORPH_OPEN, kernel)


def prepare_features(
    gray: np.ndarray, mask: np.ndarray | None, feature_limit: int
) -> tuple[list[cv2.KeyPoint], np.ndarray | None]:
    detector = cv2.SIFT_create(
        nfeatures=feature_limit,
        contrastThreshold=0.012,
        edgeThreshold=12,
    )
    keypoints, descriptors = detector.detectAndCompute(gray, mask)
    return keypoints or [], descriptors


def extract_regions(rgba: np.ndarray, mask: np.ndarray) -> list[AssetRegion]:
    height, width = mask.shape
    if int(rgba[:, :, 3].min(initial=255)) == 255:
        return [AssetRegion(index=1, bbox=(0, 0, width, height), keypoint_indices=[])]
    eroded = cv2.erode(mask, np.ones((5, 5), np.uint8))
    count, _, stats, _ = cv2.connectedComponentsWithStats(eroded, 8)
    if count <= 2:
        closed = cv2.morphologyEx(
            mask, cv2.MORPH_CLOSE, np.ones((5, 5), np.uint8)
        )
        count, _, stats, _ = cv2.connectedComponentsWithStats(closed, 8)
    bounds: list[tuple[int, int, int, int]] = []
    minimum_area = max(24, int(width * height * 0.0005))
    for label in range(1, count):
        x, y, region_width, region_height, area = stats[label]
        if (
            int(area) >= minimum_area
            and region_width >= 8
            and region_height >= 8
        ):
            bounds.append(
                (
                    max(0, int(x) - 2),
                    max(0, int(y) - 2),
                    min(width, int(x + region_width) + 2),
                    min(height, int(y + region_height) + 2),
                )
            )
    if not bounds:
        return [AssetRegion(index=1, bbox=(0, 0, width, height), keypoint_indices=[])]
    bounds.sort(key=lambda box: (box[0], box[1]))
    return [
        AssetRegion(index=index, bbox=bbox, keypoint_indices=[])
        for index, bbox in enumerate(bounds, start=1)
    ]


def assign_region_keypoints(
    keypoints: list[cv2.KeyPoint], regions: list[AssetRegion], image_shape: tuple[int, ...]
) -> None:
    height, width = image_shape[:2]
    whole_image = (
        len(regions) == 1
        and regions[0].bbox == (0, 0, width, height)
    )
    if whole_image:
        regions[0].keypoint_indices = list(range(len(keypoints)))
        return
    for region_index, region in enumerate(regions):
        left, top, right, bottom = region.bbox
        indices = [
            index
            for index, keypoint in enumerate(keypoints)
            if (
                left <= keypoint.pt[0] < right
                and top <= keypoint.pt[1] < bottom
            )
        ]
        if len(indices) < 6:
            continue
        region.keypoint_indices = indices


def load_assets(
    directory: Path, feature_limit: int, max_assets: int | None
) -> tuple[list[Asset], list[str]]:
    if not directory.is_dir():
        raise FileNotFoundError(directory)
    paths = sorted(
        path
        for path in directory.iterdir()
        if path.is_file() and path.suffix.lower() in IMAGE_SUFFIXES
    )
    if max_assets:
        paths = paths[:max_assets]
    assets: list[Asset] = []
    skipped: list[str] = []
    for path in paths:
        try:
            rgba, scale = read_rgba(path, MATCH_MAX_EDGE)
            gray = rgba_gray(rgba)
            mask = feature_mask(rgba)
            if cv2.countNonZero(mask) < 16:
                skipped.append(f"{path.name}: transparent or empty")
                continue
            keypoints, descriptors = prepare_features(gray, mask, feature_limit)
            if descriptors is None or len(keypoints) < 6:
                skipped.append(f"{path.name}: fewer than six usable features")
                continue
            regions = extract_regions(rgba, mask)
            assign_region_keypoints(keypoints, regions, gray.shape)
            regions = [region for region in regions if len(region.keypoint_indices) >= 6]
            if not regions:
                skipped.append(f"{path.name}: no object region has six usable features")
                continue
            assets.append(
                Asset(
                    path=path,
                    width=int(round(gray.shape[1] / scale)),
                    height=int(round(gray.shape[0] / scale)),
                    scale=scale,
                    gray=gray,
                    mask=mask,
                    keypoints=keypoints,
                    descriptors=descriptors,
                    regions=regions,
                )
            )
        except Exception as error:
            skipped.append(f"{path.name}: {error}")
    return assets, skipped


def decode_frame(capture: cv2.VideoCapture, index: int) -> np.ndarray:
    capture.set(cv2.CAP_PROP_POS_FRAMES, index)
    ok, frame = capture.read()
    if not ok:
        raise RuntimeError(f"Could not decode reference frame {index}")
    return frame


def prepare_frame(index: int, image: np.ndarray, feature_limit: int) -> Frame:
    gray = cv2.cvtColor(image, cv2.COLOR_BGR2GRAY)
    keypoints, descriptors = prepare_features(gray, None, feature_limit)
    return Frame(
        index=index,
        image=image,
        gray=gray,
        keypoints=keypoints,
        descriptors=descriptors,
    )


def homography_is_plausible(
    matrix: np.ndarray, source_shape: tuple[int, int], target_shape: tuple[int, int]
) -> bool:
    if not np.isfinite(matrix).all() or abs(float(np.linalg.det(matrix))) < 1e-8:
        return False
    source_height, source_width = source_shape
    target_height, target_width = target_shape
    corners = np.float32(
        [[0, 0], [source_width, 0], [source_width, source_height], [0, source_height]]
    ).reshape(-1, 1, 2)
    projected = cv2.perspectiveTransform(corners, matrix).reshape(-1, 2)
    if not np.isfinite(projected).all():
        return False
    width = max(float(np.ptp(projected[:, 0])), 1.0)
    height = max(float(np.ptp(projected[:, 1])), 1.0)
    if width > target_width * 8 or height > target_height * 8:
        return False
    center = projected.mean(axis=0)
    margin_x = target_width * 3
    margin_y = target_height * 3
    return bool(
        -margin_x <= center[0] <= target_width + margin_x
        and -margin_y <= center[1] <= target_height + margin_y
    )


def confidence_for(inliers: int, inlier_ratio: float, feature_ratio: float) -> str:
    if (inliers >= 30 and inlier_ratio >= 0.50) or (
        inliers >= 60 and inlier_ratio >= 0.35
    ):
        return "strong"
    if inliers >= 12 and inlier_ratio >= 0.34:
        return "medium"
    if inliers >= 28 and inlier_ratio >= 0.25 and feature_ratio >= 0.025:
        return "medium"
    return "weak"


def rank_matches(
    frame: Frame,
    assets: Iterable[Asset],
    ratio_threshold: float = 0.74,
    minimum_matches: int = 6,
) -> list[Candidate]:
    if frame.descriptors is None:
        return []
    matcher = cv2.BFMatcher(cv2.NORM_L2)
    candidates: list[Candidate] = []
    for asset in assets:
        if asset.descriptors is None:
            continue
        for region in asset.regions:
            region_descriptors = asset.descriptors[region.keypoint_indices]
            if len(region_descriptors) < minimum_matches:
                continue
            pairs = matcher.knnMatch(region_descriptors, frame.descriptors, k=2)
            good = [
                first
                for first, second in pairs
                if first.distance < ratio_threshold * second.distance
            ]
            if len(good) < minimum_matches:
                continue
            source_points = np.float32(
                [
                    asset.keypoints[
                        region.keypoint_indices[match.queryIdx]
                    ].pt
                    for match in good
                ]
            ).reshape(-1, 1, 2)
            target_points = np.float32(
                [frame.keypoints[match.trainIdx].pt for match in good]
            ).reshape(-1, 1, 2)
            matrix, inlier_mask = cv2.findHomography(
                source_points,
                target_points,
                cv2.RANSAC,
                4.0,
                maxIters=3000,
                confidence=0.995,
            )
            if matrix is None or inlier_mask is None:
                continue
            inliers = int(inlier_mask.sum())
            if inliers < minimum_matches:
                continue
            if not homography_is_plausible(
                matrix, asset.gray.shape, frame.gray.shape
            ):
                continue
            denominator = max(1, len(good))
            inlier_ratio = inliers / denominator
            asset_feature_ratio = inliers / max(
                1, min(len(region.keypoint_indices), 200)
            )
            score = (
                inliers * (0.5 + inlier_ratio)
                + 4.0 * math.sqrt(inliers)
                + 12.0 * min(1.0, asset_feature_ratio)
                + 0.1 * len(good)
            )
            candidates.append(
                Candidate(
                    asset=asset,
                    region=region,
                    matches=len(good),
                    inliers=inliers,
                    inlier_ratio=inlier_ratio,
                    asset_feature_ratio=asset_feature_ratio,
                    score=score,
                    confidence=confidence_for(
                        inliers, inlier_ratio, asset_feature_ratio
                    ),
                    homography=matrix,
                    inlier_mask=inlier_mask.astype(bool).reshape(-1),
                )
            )
    candidates.sort(
        key=lambda item: (
            item.score,
            item.inliers,
            item.inlier_ratio,
            item.asset.path.name,
        ),
        reverse=True,
    )
    if (
        len(candidates) >= 2
        and candidates[0].confidence != "weak"
        and candidates[1].confidence != "weak"
        and candidates[0].score - candidates[1].score
        <= candidates[0].score * 0.10
    ):
        candidates[0].confidence = "ambiguous"
    return candidates


def full_resolution_homography(candidate: Candidate) -> np.ndarray:
    if candidate.homography is None:
        raise ValueError("candidate has no homography")
    scale = candidate.asset.scale
    source_scale = np.array(
        [[scale, 0.0, 0.0], [0.0, scale, 0.0], [0.0, 0.0, 1.0]],
        dtype=np.float64,
    )
    left, top, _, _ = candidate.region.bbox
    region_translation = np.array(
        [[1.0, 0.0, -left], [0.0, 1.0, -top], [0.0, 0.0, 1.0]],
        dtype=np.float64,
    )
    return candidate.homography @ region_translation @ source_scale


def write_png(path: Path, image: np.ndarray) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    ok, encoded = cv2.imencode(".png", image)
    if not ok:
        raise RuntimeError(f"Could not encode PNG: {path}")
    encoded.tofile(str(path))


def render_match_preview(
    frame: Frame, candidate: Candidate, output: Path
) -> Path:
    rgba, _ = read_rgba(candidate.asset.path, None)
    scale = candidate.asset.scale
    left, top, right, bottom = candidate.region.bbox
    original_left = max(0, int(round(left / scale)))
    original_top = max(0, int(round(top / scale)))
    original_right = min(rgba.shape[1], int(round(right / scale)))
    original_bottom = min(rgba.shape[0], int(round(bottom / scale)))
    rgba = rgba[original_top:original_bottom, original_left:original_right]
    rgb = cv2.cvtColor(rgba[:, :, :3], cv2.COLOR_RGB2BGR)
    alpha = rgba[:, :, 3]
    matrix = full_resolution_homography(candidate)
    size = (frame.image.shape[1], frame.image.shape[0])
    warped = cv2.warpPerspective(
        rgb,
        matrix,
        size,
        flags=cv2.INTER_LINEAR,
        borderMode=cv2.BORDER_CONSTANT,
        borderValue=(0, 0, 0),
    )
    warped_alpha = cv2.warpPerspective(
        alpha,
        matrix,
        size,
        flags=cv2.INTER_LINEAR,
        borderMode=cv2.BORDER_CONSTANT,
        borderValue=0,
    )
    alpha_float = (warped_alpha.astype(np.float32) / 255.0)[:, :, None]
    overlay = (
        warped.astype(np.float32) * alpha_float
        + frame.image.astype(np.float32) * (1.0 - alpha_float)
    ).clip(0, 255).astype(np.uint8)
    warped_mask = warped_alpha > 16
    if warped_mask.any():
        contours, _ = cv2.findContours(
            warped_mask.astype(np.uint8), cv2.RETR_EXTERNAL, cv2.CHAIN_APPROX_SIMPLE
        )
        cv2.drawContours(overlay, contours, -1, (0, 255, 255), 2)

    panel_height = frame.image.shape[0]
    panel_width = max(1, round(panel_height * frame.image.shape[1] / frame.image.shape[0]))
    target_width = min(960, panel_width)
    panels = [frame.image, overlay]
    resized = [
        cv2.resize(image, (target_width, panel_height), interpolation=cv2.INTER_AREA)
        for image in panels
    ]
    preview = np.hstack(resized)
    label_height = 44
    canvas = np.zeros((preview.shape[0] + label_height, preview.shape[1], 3), np.uint8)
    canvas[label_height:] = preview
    pil = Image.fromarray(cv2.cvtColor(canvas, cv2.COLOR_BGR2RGB))
    draw = ImageDraw.Draw(pil)
    draw.text((12, 12), f"Reference f{frame.index:03d}", fill=(255, 255, 255))
    draw.text(
        (target_width + 12, 12),
        (
            f"{candidate.asset.path.name} | {candidate.confidence} | "
            f"{candidate.inliers}/{candidate.matches} inliers"
        ),
        fill=(255, 255, 255),
    )
    final = cv2.cvtColor(np.asarray(pil), cv2.COLOR_RGB2BGR)
    if max(final.shape[:2]) > PREVIEW_MAX_EDGE:
        resize_scale = PREVIEW_MAX_EDGE / max(final.shape[:2])
        final = cv2.resize(
            final,
            None,
            fx=resize_scale,
            fy=resize_scale,
            interpolation=cv2.INTER_AREA,
        )
    write_png(output, final)
    return output


def render_asset_catalog(assets: list[Asset], output: Path) -> Path:
    columns = 8
    cell_width = 220
    cell_height = 170
    label_height = 34
    rows = math.ceil(len(assets) / columns)
    sheet = Image.new(
        "RGB",
        (columns * cell_width, max(1, rows) * cell_height),
        (20, 20, 20),
    )
    draw = ImageDraw.Draw(sheet)
    font = ImageFont.load_default()
    for index, asset in enumerate(assets):
        row, column = divmod(index, columns)
        cell_x = column * cell_width
        cell_y = row * cell_height
        try:
            rgba, _ = read_rgba(asset.path, 320)
            preview = Image.fromarray(rgba, "RGBA")
            checker = Image.new("RGB", preview.size, (48, 48, 48))
            checker.paste(preview, mask=preview.getchannel("A"))
            checker.thumbnail(
                (cell_width - 12, cell_height - label_height - 8),
                Image.Resampling.LANCZOS,
            )
            sheet.paste(
                checker,
                (
                    cell_x + (cell_width - checker.width) // 2,
                    cell_y + (cell_height - label_height - checker.height) // 2,
                ),
            )
        except Exception:
            draw.rectangle(
                (
                    cell_x + 8,
                    cell_y + 8,
                    cell_x + cell_width - 8,
                    cell_y + cell_height - label_height - 8,
                ),
                outline=(100, 100, 100),
            )
        name = asset.path.name
        if len(name) > 31:
            name = name[:28] + "..."
        draw.text(
            (cell_x + 5, cell_y + cell_height - label_height + 2),
            f"{index + 1}: {name}",
            fill=(220, 220, 220),
            font=font,
        )
        draw.text(
            (cell_x + 5, cell_y + cell_height - 16),
            f"regions: {len(asset.regions)}",
            fill=(120, 220, 160),
            font=font,
        )
    path = output / "catalog" / "source-art.png"
    path.parent.mkdir(parents=True, exist_ok=True)
    sheet.save(path, format="PNG", optimize=True)
    return path


def build_report(
    reference: Path,
    art_directory: Path,
    frame_count: int,
    assets: list[Asset],
    skipped: list[str],
    frame_matches: dict[int, list[Candidate]],
    output: Path,
) -> None:
    rows: list[dict] = []
    catalog_path = render_asset_catalog(assets, output)
    for frame_number, candidates in frame_matches.items():
        for rank, candidate in enumerate(candidates[:10], start=1):
            item = candidate.as_json(reference, frame_number)
            item["rank"] = rank
            rows.append(item)
    (output / "matches.json").write_text(
        json.dumps(
            {
                "report_version": REPORT_VERSION,
                "reference": str(reference.resolve()),
                "art_directory": str(art_directory.resolve()),
                "frame_count": frame_count,
                "asset_count": len(assets),
                "skipped": skipped,
                "matches": rows,
            },
            ensure_ascii=False,
            indent=2,
        )
        + "\n",
        encoding="utf-8",
    )

    lines = [
        "# Source art match report",
        "",
        (
            "This report ranks supplied artwork by geometric feature "
            "correspondence with reference frames."
        ),
        "It is evidence for an editor to inspect. It does not authorize tracing reference pixels.",
        "One frame may combine several assets; each ranking lists candidate correspondences, not a complete asset map.",
        "Flat, repeated or heavily transformed artwork can produce false correspondences. Inspect every preview before using a match.",
        "",
        f"- Reference: `{reference}`",
        f"- Artwork directory: `{art_directory}`",
        f"- Decoded frames: {frame_count}",
        f"- Comparable assets: {len(assets)}",
        f"- Skipped assets: {len(skipped)}",
        "",
        "## Source artwork catalog",
        "",
        "![Source artwork catalog](catalog/source-art.png)",
        "",
        f"Catalog path: `{catalog_path}`",
        "",
        "## Anchor rankings",
        "",
    ]
    for frame_number in sorted(frame_matches):
        candidates = frame_matches[frame_number]
        lines.append(f"### Frame {frame_number}")
        lines.append("")
        if not candidates:
            lines.extend(
                [
                    "No supplied artwork produced a plausible geometric match.",
                    "",
                ]
            )
            continue
        preview_name = f"f{frame_number:03d}-match.png"
        lines.append(f"![Frame {frame_number} match](previews/{preview_name})")
        lines.append("")
        lines.extend(
            [
                "| Rank | Asset | Confidence | Inliers / good matches | Inlier ratio | Asset feature ratio |",
                "| ---: | --- | --- | ---: | ---: | ---: |",
            ]
        )
        for rank, candidate in enumerate(candidates[:10], start=1):
            region = candidate.region.bbox
            lines.append(
                (
                    f"| {rank} | `{candidate.asset.path.name}` "
                    f"region {candidate.region.index} "
                    f"({region[0]},{region[1]})-({region[2]},{region[3]}) | "
                    f"{candidate.confidence} | {candidate.inliers} / "
                    f"{candidate.matches} | {candidate.inlier_ratio:.2%} | "
                    f"{candidate.asset_feature_ratio:.2%} |"
                )
            )
        lines.append("")
        lead_confidence = candidates[0].confidence
        if lead_confidence == "weak":
            lines.append(
                "The best match is weak. Build the missing artwork instead of forcing this correspondence."
            )
        elif lead_confidence == "ambiguous":
            lines.append(
                "The top matches are too close to distinguish automatically. Inspect the ranked artwork before choosing."
            )
        else:
            lines.append(
                "Inspect the top previews and test the mapped asset in the editable project before accepting the match."
            )
        lines.append("")
    if skipped:
        lines.extend(["## Skipped assets", ""])
        lines.extend(f"- {item}" for item in skipped)
        lines.append("")
    (output / "report.md").write_text("\n".join(lines), encoding="utf-8")


def run(args: argparse.Namespace) -> Path:
    reference = Path(args.reference).expanduser()
    art_directory = Path(args.art_directory).expanduser()
    output = Path(args.output).expanduser().resolve()
    if not reference.is_file():
        raise FileNotFoundError(reference)
    if output.exists():
        if not args.clean:
            raise RuntimeError(f"Output directory already exists: {output}")
        if output.parent == output:
            raise RuntimeError("Refusing to clean a filesystem root")
        if output.is_symlink():
            raise RuntimeError(f"Refusing to clean a symbolic-link directory: {output}")
        if not (output / "report.md").is_file():
            raise RuntimeError(
                f"Refusing to clean a directory without a match report: {output}"
            )
        shutil.rmtree(output)
    output.mkdir(parents=True)

    assets, skipped = load_assets(
        art_directory, args.feature_limit, args.max_assets or None
    )
    if not assets:
        raise RuntimeError("No supplied artwork has enough visual features to compare")

    capture = cv2.VideoCapture(str(reference))
    if not capture.isOpened():
        raise RuntimeError(f"Could not open reference video: {reference}")
    frame_count = int(round(capture.get(cv2.CAP_PROP_FRAME_COUNT)))
    try:
        anchors = (
            parse_anchors(args.anchors, frame_count, args.sample_count)
            if args.anchors
            else detect_motion_anchors(capture, frame_count, args.sample_count)
        )
        frame_matches: dict[int, list[Candidate]] = {}
        preview_directory = output / "previews"
        preview_directory.mkdir(parents=True, exist_ok=True)
        for index in anchors:
            image = decode_frame(capture, index)
            frame = prepare_frame(index, image, args.feature_limit)
            candidates = rank_matches(
                frame,
                assets,
                ratio_threshold=args.ratio_threshold,
                minimum_matches=args.minimum_matches,
            )
            frame_matches[index] = candidates
            if candidates:
                render_match_preview(
                    frame,
                    candidates[0],
                    preview_directory / f"f{index:03d}-match.png",
                )
            print(
                f"f{index:03d}: "
                + (
                    f"{candidates[0].asset.path.name} "
                    f"{candidates[0].confidence} "
                    f"{candidates[0].inliers}/{candidates[0].matches}"
                    if candidates
                    else "no plausible match"
                ),
                flush=True,
            )
    finally:
        capture.release()

    build_report(
        reference,
        art_directory,
        frame_count,
        assets,
        skipped,
        frame_matches,
        output,
    )
    return output / "report.md"


def build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(
        description="Rank supplied source artwork against reference video anchors."
    )
    parser.add_argument("--reference", required=True, help="Reference video")
    parser.add_argument("--art-directory", required=True, help="Folder of source artwork")
    parser.add_argument("--output", required=True, help="Report output directory")
    parser.add_argument(
        "--anchors",
        help="Comma-separated frame numbers. Default: sample motion peaks plus broad coverage.",
    )
    parser.add_argument(
        "--sample-count",
        type=int,
        default=12,
        help="Number of automatic anchors when --anchors is omitted (default: 12).",
    )
    parser.add_argument(
        "--feature-limit",
        type=int,
        default=1200,
        help="SIFT features retained per image (default: 1200).",
    )
    parser.add_argument(
        "--ratio-threshold",
        type=float,
        default=0.74,
        help="Lowe ratio-test threshold (default: 0.74).",
    )
    parser.add_argument(
        "--minimum-matches",
        type=int,
        default=6,
        help="Minimum RANSAC inliers required to rank an asset (default: 6).",
    )
    parser.add_argument(
        "--max-assets",
        type=int,
        default=0,
        help="Optional asset cap after sorting names; zero means all (default: 0).",
    )
    parser.add_argument(
        "--clean",
        action="store_true",
        help="Replace an existing report directory.",
    )
    return parser


def main() -> int:
    args = build_parser().parse_args()
    if args.sample_count < 2:
        raise ValueError("--sample-count must be at least 2")
    if not 0.1 <= args.ratio_threshold <= 0.95:
        raise ValueError("--ratio-threshold must be between 0.1 and 0.95")
    if args.minimum_matches < 4:
        raise ValueError("--minimum-matches must be at least 4")
    report = run(args)
    print(report)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
