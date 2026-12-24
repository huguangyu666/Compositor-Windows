#!/usr/bin/env python3
"""Turn a reference video into a mandatory chronological visual review board.

The output is designed for agents that can read still images but cannot play a
video. It keeps each reel small enough to preserve detail while making every
frame visible in order, and records frame-change evidence for motion review.
"""

from __future__ import annotations

import argparse
import csv
import hashlib
import json
import math
import re
import shutil
from dataclasses import dataclass
from pathlib import Path

import cv2
import numpy as np
from PIL import Image, ImageDraw, ImageFont


REEL_COLUMNS = 4
REEL_FRAMES = 8
REEL_SIZE = (480, 270)
CONTACT_COLUMNS = 8
CONTACT_SIZE = (240, 135)
MIN_OBSERVATION_FIELD_CHARS = 8
OBSERVATION_FIELDS = (
    "Composition",
    "Subjects and forms",
    "Graphics and palette",
    "Typography",
    "Motion and transitions",
    "Uncertainty",
)
REEL_HEADING_RE = re.compile(r"^## (reel-(\d{3})-(\d{3}))\s*$", re.MULTILINE)
FIELD_LINE_RE = re.compile(
    r"^- ("
    + "|".join(re.escape(field) for field in OBSERVATION_FIELDS)
    + r"):[ \t]*(.*)$",
    re.MULTILINE,
)
FRAME_NUMBER_RE = re.compile(r"\bf(\d{3})\b", re.IGNORECASE)
PLACEHOLDER_VALUES = {
    "n/a",
    "na",
    "none",
    "not sure",
    "tbd",
    "todo",
    "unknown",
    "无",
    "待定",
}


@dataclass
class Reference:
    path: Path
    width: int
    height: int
    fps: float
    reported_frames: int
    frames: list[np.ndarray]


@dataclass(frozen=True)
class ReelSpec:
    name: str
    start: int
    end: int


@dataclass(frozen=True)
class ReelValidation:
    name: str
    start: int
    end: int
    cited_frames: tuple[int, ...]
    outside_cited_frames: tuple[int, ...]
    errors: tuple[str, ...]


@dataclass(frozen=True)
class ObservationValidation:
    observations_path: Path
    template_path: Path
    reel_count: int
    reels: tuple[ReelValidation, ...]
    errors: tuple[str, ...]

    @property
    def passed(self) -> bool:
        return not self.errors


def read_video(path: Path) -> Reference:
    capture = cv2.VideoCapture(str(path))
    if not capture.isOpened():
        raise RuntimeError(f"Could not open video: {path}")
    reference = Reference(
        path=path.resolve(),
        width=int(round(capture.get(cv2.CAP_PROP_FRAME_WIDTH))),
        height=int(round(capture.get(cv2.CAP_PROP_FRAME_HEIGHT))),
        fps=float(capture.get(cv2.CAP_PROP_FPS)),
        reported_frames=int(round(capture.get(cv2.CAP_PROP_FRAME_COUNT))),
        frames=[],
    )
    try:
        while True:
            ok, frame = capture.read()
            if not ok:
                break
            reference.frames.append(frame)
    finally:
        capture.release()
    if not reference.frames:
        raise RuntimeError(f"Video contains no decodable frames: {path}")
    return reference


def write_png(path: Path, frame: np.ndarray) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    ok, encoded = cv2.imencode(".png", frame)
    if not ok:
        raise RuntimeError(f"Could not encode PNG: {path}")
    encoded.tofile(str(path))


def load_font(size: int) -> ImageFont.FreeTypeFont | ImageFont.ImageFont:
    for path in (
        Path("C:/Windows/Fonts/arial.ttf"),
        Path("C:/Windows/Fonts/segoeui.ttf"),
    ):
        if path.is_file():
            return ImageFont.truetype(str(path), size)
    return ImageFont.load_default()


def label_box(
    frame: np.ndarray,
    size: tuple[int, int],
    label: str,
    font: ImageFont.FreeTypeFont | ImageFont.ImageFont,
) -> Image.Image:
    image = Image.fromarray(cv2.cvtColor(frame, cv2.COLOR_BGR2RGB))
    image.thumbnail(size, Image.Resampling.LANCZOS)
    tile = Image.new("RGB", size, "#111111")
    tile.paste(image, ((size[0] - image.width) // 2, (size[1] - image.height) // 2))
    draw = ImageDraw.Draw(tile)
    draw.rectangle((0, 0, 120, 22), fill="#111111")
    draw.text((5, 3), label, fill="#ffe55c", font=font)
    return tile


def render_reel(reference: Reference, start: int, end: int, path: Path) -> None:
    frames = reference.frames[start:end]
    rows = math.ceil(len(frames) / REEL_COLUMNS)
    margin = 8
    label_height = 28
    width = margin + REEL_COLUMNS * (REEL_SIZE[0] + margin)
    height = label_height + rows * (REEL_SIZE[1] + margin) + margin
    sheet = Image.new("RGB", (width, height), "#18191b")
    draw = ImageDraw.Draw(sheet)
    font = load_font(15)
    draw.text(
        (margin, 6),
        f"Reference frames {start:03d}-{end - 1:03d} at {reference.fps:g} fps",
        fill="white",
        font=load_font(16),
    )
    for offset, frame in enumerate(frames):
        row, column = divmod(offset, REEL_COLUMNS)
        x = margin + column * (REEL_SIZE[0] + margin)
        y = label_height + row * (REEL_SIZE[1] + margin)
        index = start + offset
        timecode = index / reference.fps if reference.fps > 0 else 0.0
        sheet.paste(
            label_box(
                frame,
                REEL_SIZE,
                f"f{index:03d}  {timecode:.3f}s",
                font,
            ),
            (x, y),
        )
    path.parent.mkdir(parents=True, exist_ok=True)
    sheet.save(path, format="PNG", optimize=True)


def render_contact(reference: Reference, path: Path) -> None:
    rows = math.ceil(len(reference.frames) / CONTACT_COLUMNS)
    margin = 5
    label_height = 26
    width = margin + CONTACT_COLUMNS * (CONTACT_SIZE[0] + margin)
    height = label_height + rows * (CONTACT_SIZE[1] + margin)
    sheet = Image.new("RGB", (width, height), "#18191b")
    draw = ImageDraw.Draw(sheet)
    font = load_font(12)
    draw.text(
        (margin, 5),
        f"Overview only: {len(reference.frames)} frames. Do not use this as complete frame evidence.",
        fill="white",
        font=load_font(15),
    )
    for index, frame in enumerate(reference.frames):
        row, column = divmod(index, CONTACT_COLUMNS)
        tile = label_box(frame, CONTACT_SIZE, f"f{index:03d}", font)
        sheet.paste(
            tile,
            (
                margin + column * (CONTACT_SIZE[0] + margin),
                label_height + row * (CONTACT_SIZE[1] + margin),
            ),
        )
    path.parent.mkdir(parents=True, exist_ok=True)
    sheet.save(path, format="PNG", optimize=True)


def frame_deltas(reference: Reference) -> list[dict]:
    rows: list[dict] = []
    previous: np.ndarray | None = None
    for index, frame in enumerate(reference.frames):
        small = cv2.resize(frame, (160, 90), interpolation=cv2.INTER_AREA)
        delta = 0.0 if previous is None else float(
            np.mean(cv2.absdiff(small, previous))
        )
        rows.append(
            {
                "frame": index,
                "time_seconds": round(index / reference.fps, 6)
                if reference.fps > 0
                else 0.0,
                "delta_from_previous": round(delta, 4),
                "identical_to_previous": delta < 0.05,
            }
        )
        previous = small
    return rows


def prepare_output(output: Path, clean: bool) -> None:
    if not output.exists():
        output.mkdir(parents=True)
        return
    if not clean:
        raise RuntimeError(f"Output directory already exists: {output}")
    if output.parent == output:
        raise RuntimeError("Refusing to clean a filesystem root")
    if output.is_symlink():
        raise RuntimeError(f"Refusing to clean a symbolic-link directory: {output}")
    if not (output / "review.md").is_file():
        raise RuntimeError(
            f"Refusing to clean a directory without a review report: {output}"
        )
    shutil.rmtree(output)
    output.mkdir(parents=True)


def _reel_sections(text: str) -> list[tuple[re.Match[str], str]]:
    headings = list(REEL_HEADING_RE.finditer(text))
    sections: list[tuple[re.Match[str], str]] = []
    for index, heading in enumerate(headings):
        end = headings[index + 1].start() if index + 1 < len(headings) else len(text)
        sections.append((heading, text[heading.end() : end]))
    return sections


def _parse_template(path: Path) -> tuple[list[ReelSpec], list[str]]:
    text = path.read_text(encoding="utf-8-sig")
    sections = _reel_sections(text)
    errors: list[str] = []
    specs: list[ReelSpec] = []
    if not sections:
        return [], [f"Template has no reel headings: {path}"]

    for heading, body in sections:
        name = heading.group(1)
        start = int(heading.group(2))
        end = int(heading.group(3))
        specs.append(ReelSpec(name=name, start=start, end=end))
        if start > end:
            errors.append(f"Template {name}: start frame is after end frame")
        expected_frames_line = f"Frames {start:03d}-{end:03d}:"
        if expected_frames_line not in body:
            errors.append(f"Template {name}: missing exact line '{expected_frames_line}'")

        fields = FIELD_LINE_RE.findall(body)
        names = [field for field, _ in fields]
        for field in OBSERVATION_FIELDS:
            count = names.count(field)
            if count != 1:
                errors.append(
                    f"Template {name}: field '{field}' appears {count} times; expected 1"
                )
    names = [spec.name for spec in specs]
    if len(names) != len(set(names)):
        errors.append("Template contains duplicate reel headings")
    return specs, errors


def _is_placeholder(value: str) -> bool:
    normalized = " ".join(value.strip().lower().rstrip(".").split())
    return normalized in PLACEHOLDER_VALUES or normalized.startswith("todo")


def validate_observations(
    observations_path: Path, template_path: Path
) -> ObservationValidation:
    observations_path = observations_path.resolve()
    template_path = template_path.resolve()
    expected, template_errors = _parse_template(template_path)
    text = observations_path.read_text(encoding="utf-8-sig")
    sections = _reel_sections(text)
    actual_names = [heading.group(1) for heading, _ in sections]
    expected_names = [spec.name for spec in expected]
    errors = list(template_errors)

    if actual_names != expected_names:
        errors.append(
            "Reel headings differ from the generated template: "
            f"expected {expected_names}, found {actual_names}"
        )

    by_name = {heading.group(1): body for heading, body in sections}
    reel_results: list[ReelValidation] = []
    for spec in expected:
        body = by_name.get(spec.name)
        reel_errors: list[str] = []
        cited_frames: tuple[int, ...] = ()
        outside_frames: tuple[int, ...] = ()
        if body is None:
            reel_errors.append(f"{spec.name}: missing reel section")
        else:
            expected_frames_line = f"Frames {spec.start:03d}-{spec.end:03d}:"
            if expected_frames_line not in body:
                reel_errors.append(
                    f"{spec.name}: missing exact line '{expected_frames_line}'"
                )

            fields = FIELD_LINE_RE.findall(body)
            fields_by_name: dict[str, list[str]] = {
                field: [] for field in OBSERVATION_FIELDS
            }
            for field, value in fields:
                fields_by_name[field].append(value.strip())
            for field in OBSERVATION_FIELDS:
                values = fields_by_name[field]
                if len(values) != 1:
                    reel_errors.append(
                        f"{spec.name}: field '{field}' appears {len(values)} times; "
                        "expected 1"
                    )
                    continue
                value = values[0]
                if len(value) < MIN_OBSERVATION_FIELD_CHARS:
                    reel_errors.append(
                        f"{spec.name}: field '{field}' is empty or too short"
                    )
                elif _is_placeholder(value):
                    reel_errors.append(
                        f"{spec.name}: field '{field}' is still a placeholder"
                    )

            all_citations = tuple(
                sorted({int(frame) for frame in FRAME_NUMBER_RE.findall(body)})
            )
            cited = tuple(
                frame for frame in all_citations if spec.start <= frame <= spec.end
            )
            outside = tuple(
                frame for frame in all_citations if not spec.start <= frame <= spec.end
            )
            cited_frames = cited
            outside_frames = outside
            if not cited:
                reel_errors.append(
                    f"{spec.name}: does not cite any frame in this reel "
                    f"(expected f{spec.start:03d} through f{spec.end:03d})"
                )

        errors.extend(reel_errors)
        reel_results.append(
            ReelValidation(
                name=spec.name,
                start=spec.start,
                end=spec.end,
                cited_frames=cited_frames,
                outside_cited_frames=outside_frames,
                errors=tuple(reel_errors),
            )
        )

    extra_names = [
        name for name in actual_names if name not in set(expected_names)
    ]
    if extra_names:
        errors.append(f"Unexpected reel headings: {extra_names}")

    return ObservationValidation(
        observations_path=observations_path,
        template_path=template_path,
        reel_count=len(sections),
        reels=tuple(reel_results),
        errors=tuple(dict.fromkeys(errors)),
    )


def _sha256(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as handle:
        for chunk in iter(lambda: handle.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest()


def write_validation_report(
    validation: ObservationValidation, path: Path
) -> None:
    path = path.resolve()
    path.parent.mkdir(parents=True, exist_ok=True)
    report = {
        "passed": validation.passed,
        "observations": str(validation.observations_path),
        "observations_sha256": _sha256(validation.observations_path),
        "template": str(validation.template_path),
        "template_sha256": _sha256(validation.template_path),
        "reel_count": validation.reel_count,
        "reels": [
            {
                "name": reel.name,
                "start": reel.start,
                "end": reel.end,
                "cited_frames": list(reel.cited_frames),
                "outside_cited_frames": list(reel.outside_cited_frames),
                "passed": not reel.errors,
                "errors": list(reel.errors),
            }
            for reel in validation.reels
        ],
        "errors": list(validation.errors),
    }
    path.write_text(
        json.dumps(report, ensure_ascii=False, indent=2) + "\n",
        encoding="utf-8",
    )


def build(args: argparse.Namespace) -> Path:
    reference = read_video(Path(args.reference).expanduser())
    output = Path(args.output).expanduser().resolve()
    prepare_output(output, args.clean)
    frame_dir = output / "frames"
    for index, frame in enumerate(reference.frames):
        write_png(frame_dir / f"f{index:03d}.png", frame)

    reel_paths: list[Path] = []
    reel_step = max(1, int(getattr(args, "reel_frames", REEL_FRAMES) or REEL_FRAMES))
    for start in range(0, len(reference.frames), reel_step):
        end = min(start + reel_step, len(reference.frames))
        path = output / "reels" / f"reel-{start:03d}-{end - 1:03d}.png"
        render_reel(reference, start, end, path)
        reel_paths.append(path)
    render_contact(reference, output / "contact-overview.png")

    deltas = frame_deltas(reference)
    with (output / "frame-deltas.csv").open("w", newline="", encoding="utf-8") as handle:
        writer = csv.DictWriter(handle, fieldnames=list(deltas[0]))
        writer.writeheader()
        writer.writerows(deltas)
    peaks = sorted(
        deltas[1:],
        key=lambda row: row["delta_from_previous"],
        reverse=True,
    )[:12]
    (output / "summary.json").write_text(
        json.dumps(
            {
                "reference": str(reference.path),
                "width": reference.width,
                "height": reference.height,
                "fps": reference.fps,
                "reported_frames": reference.reported_frames,
                "decoded_frames": len(reference.frames),
                "identical_frames": sum(
                    row["identical_to_previous"] for row in deltas
                ),
                "change_peaks": peaks,
                "reels": [path.relative_to(output).as_posix() for path in reel_paths],
            },
            ensure_ascii=False,
            indent=2,
        )
        + "\n",
        encoding="utf-8",
    )

    lines = [
        "# Reference review board",
        "",
        f"- Source: `{reference.path}`",
        f"- Decoded: {len(reference.frames)} frames, {reference.width}x{reference.height}, {reference.fps:g} fps",
        f"- Identical-to-previous frames: {sum(row['identical_to_previous'] for row in deltas)}",
        "",
        "The contact overview is only an index. A reviewer must open every reel below",
        "in chronological order. These reels preserve enough detail to inspect poses,",
        "cuts, typography and graphic changes; they do not replace intended-speed playback",
        "when a playback-capable reviewer is available.",
        "",
        "## Frame-change peaks",
        "",
        "| Frame | Time | Delta from previous |",
        "| ---: | ---: | ---: |",
    ]
    lines.extend(
        f"| {item['frame']} | {item['time_seconds']:.3f}s | {item['delta_from_previous']:.3f} |"
        for item in peaks
    )
    lines.extend(["", "## Mandatory chronological reels", ""])
    for path in reel_paths:
        lines.extend(
            [
                f"### {path.stem}",
                "",
                f"![{path.stem}](reels/{path.name})",
                "",
            ]
        )
    lines.extend(
        [
            "## Evidence rule",
            "",
            "Do not claim whole-video review from the overview image or a few sampled",
            "frames. Open every reel above, then cite frame numbers for composition,",
            "subject changes, cuts, motion and typography.",
            "",
            f"Full PNG frames: `{frame_dir}`",
            f"Per-frame deltas: `{output / 'frame-deltas.csv'}`",
            "",
        ]
    )
    review = output / "review.md"
    review.write_text("\n".join(lines), encoding="utf-8")
    observation_lines = [
        "# Reference observations",
        "",
        "Record what is visible in every reel before beginning production.",
        "For each reel, cite frame numbers and describe composition, subject",
        "identity or form, graphic layout, typography, motion or change, and",
        "remaining uncertainty. A heading by itself is not evidence.",
        "",
        "Before editing or exporting, validate this completed file:",
        "",
        "```",
        "python Windows/tools/reference-board.py --validate-observations <this-file> "
        f"--template \"{output / 'observations-template.md'}\" "
        "--validation-report <gate-report.json>",
        "```",
        "",
        "The command must exit 0. It checks exact reel coverage, all six fields,",
        "placeholders and at least one in-reel frame citation per section.",
        "",
    ]
    for path in reel_paths:
        start, end = path.stem.removeprefix("reel-").split("-", 1)
        observation_lines.extend(
            [
                f"## {path.stem}",
                "",
                f"Frames {start}-{end}:",
                "",
                "- Composition:",
                "- Subjects and forms:",
                "- Graphics and palette:",
                "- Typography:",
                "- Motion and transitions:",
                "- Uncertainty:",
                "",
            ]
        )
    (output / "observations-template.md").write_text(
        "\n".join(observation_lines), encoding="utf-8"
    )
    return review


def build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(
        description="Create chronological reference reels for agent review."
    )
    parser.add_argument("--reference")
    parser.add_argument("--output")
    parser.add_argument("--clean", action="store_true")
    parser.add_argument("--reel-frames", type=int, default=REEL_FRAMES)
    parser.add_argument(
        "--validate-observations",
        type=Path,
        help="Validate a completed observations.md against a generated template.",
    )
    parser.add_argument(
        "--template",
        type=Path,
        help="Template used by --validate-observations.",
    )
    parser.add_argument(
        "--validation-report",
        type=Path,
        help="Optional JSON evidence written by --validate-observations.",
    )
    return parser


def main() -> int:
    parser = build_parser()
    args = parser.parse_args()
    if args.validate_observations:
        if not args.template:
            parser.error("--template is required with --validate-observations")
        validation = validate_observations(
            args.validate_observations, args.template
        )
        if args.validation_report:
            write_validation_report(validation, args.validation_report)
        if validation.passed:
            citation_count = sum(
                len(reel.cited_frames) for reel in validation.reels
            )
            print(
                "PASS: "
                f"{validation.reel_count} reels, {citation_count} in-reel "
                "frame citations, all observation fields filled."
            )
            return 0
        for error in validation.errors:
            print(f"FAIL: {error}")
        return 1

    if not args.reference or not args.output:
        parser.error(
            "--reference and --output are required unless "
            "--validate-observations is used"
        )
    report = build(args)
    print(report)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
