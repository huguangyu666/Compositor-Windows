import importlib.util
import json
import sys
import tempfile
import unittest
from pathlib import Path

import cv2
import numpy as np


spec = importlib.util.spec_from_file_location(
    "reference_board", Path(__file__).with_name("reference-board.py")
)
reference_board = importlib.util.module_from_spec(spec)
sys.modules[spec.name] = reference_board
spec.loader.exec_module(reference_board)


def write_test_video(path: Path, frame_count: int = 10) -> None:
    writer = cv2.VideoWriter(
        str(path),
        cv2.VideoWriter_fourcc(*"MJPG"),
        30.0,
        (160, 90),
    )
    if not writer.isOpened():
        raise RuntimeError("Could not create test video")
    for index in range(frame_count):
        frame = np.zeros((90, 160, 3), dtype=np.uint8)
        cv2.rectangle(
            frame,
            (10 + index * 8, 20),
            (55 + index * 8, 70),
            (0, 0, 240),
            -1,
        )
        writer.write(frame)
    writer.release()


def write_observation_template(path: Path) -> None:
    path.write_text(
        "\n".join(
            [
                "# Reference observations",
                "",
                "## reel-000-007",
                "",
                "Frames 000-007:",
                "",
                "- Composition:",
                "- Subjects and forms:",
                "- Graphics and palette:",
                "- Typography:",
                "- Motion and transitions:",
                "- Uncertainty:",
                "",
                "## reel-008-009",
                "",
                "Frames 008-009:",
                "",
                "- Composition:",
                "- Subjects and forms:",
                "- Graphics and palette:",
                "- Typography:",
                "- Motion and transitions:",
                "- Uncertainty:",
                "",
            ]
        ),
        encoding="utf-8",
    )


def write_complete_observations(path: Path) -> None:
    path.write_text(
        "\n".join(
            [
                "# Reference observations",
                "",
                "## reel-000-007",
                "",
                "Frames 000-007:",
                "",
                "- Composition: f000 opens on a centered red field; f003 moves the subject to the left third.",
                "- Subjects and forms: One black-and-white figure enters at f002 and remains through f007.",
                "- Graphics and palette: Deep red and black, with a thin white edge visible at f004.",
                "- Typography: A centered two-line subtitle is present from f000 and unchanged at f007.",
                "- Motion and transitions: A slow push runs through f004-f006, with a cut at f003.",
                "- Uncertainty: The edge at f004 may be a highlight or part of the background shape.",
                "",
                "## reel-008-009",
                "",
                "Frames 008-009:",
                "",
                "- Composition: f008 retains the left-third subject; f009 shifts the red field toward center.",
                "- Subjects and forms: The same figure remains visible in both frames without a pose change.",
                "- Graphics and palette: The red field gains a darker band along the bottom at f009.",
                "- Typography: The subtitle position is unchanged from f008 through f009.",
                "- Motion and transitions: f009 follows f008 with a small rightward drift and no cut.",
                "- Uncertainty: Compression makes the exact edge of the dark band hard to locate.",
                "",
            ]
        ),
        encoding="utf-8",
    )


class ReferenceBoardTests(unittest.TestCase):
    def test_read_video_decodes_all_frames(self):
        with tempfile.TemporaryDirectory() as temporary:
            path = Path(temporary) / "reference.avi"
            write_test_video(path, 10)
            reference = reference_board.read_video(path)
            self.assertEqual(len(reference.frames), 10)
            self.assertEqual(reference.width, 160)
            self.assertEqual(reference.height, 90)

    def test_build_writes_reels_and_report(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            video = root / "reference.avi"
            output = root / "board"
            write_test_video(video, 10)
            args = type(
                "Args",
                (),
                {"reference": str(video), "output": str(output), "clean": False},
            )()
            report = reference_board.build(args)
            self.assertTrue(report.is_file())
            self.assertEqual(len(list((output / "reels").glob("*.png"))), 2)
            self.assertTrue((output / "frames" / "f009.png").is_file())
            self.assertTrue((output / "contact-overview.png").is_file())
            self.assertTrue((output / "frame-deltas.csv").is_file())
            observations = (output / "observations-template.md").read_text(
                encoding="utf-8"
            )
            self.assertIn("## reel-000-007", observations)
            self.assertIn("## reel-008-009", observations)
            self.assertIn("--validate-observations", observations)
            self.assertIn("exit 0", observations)

    def test_clean_refuses_unmarked_directory(self):
        with tempfile.TemporaryDirectory() as temporary:
            output = Path(temporary) / "board"
            output.mkdir()
            keep = output / "keep.txt"
            keep.write_text("keep", encoding="utf-8")
            with self.assertRaisesRegex(RuntimeError, "without a review report"):
                reference_board.prepare_output(output, clean=True)
            self.assertTrue(keep.is_file())

    def test_validation_accepts_complete_observations(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            template = root / "observations-template.md"
            observations = root / "observations.md"
            write_observation_template(template)
            write_complete_observations(observations)

            result = reference_board.validate_observations(observations, template)

            self.assertTrue(result.passed)
            self.assertEqual(result.reel_count, 2)
            self.assertEqual(result.errors, ())
            self.assertEqual(result.reels[0].cited_frames, (0, 2, 3, 4, 6, 7))

    def test_validation_rejects_unfilled_template(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            template = root / "observations-template.md"
            write_observation_template(template)

            result = reference_board.validate_observations(template, template)

            self.assertFalse(result.passed)
            self.assertTrue(
                any("empty or too short" in error for error in result.errors)
            )

    def test_validation_requires_exact_reel_order(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            template = root / "observations-template.md"
            observations = root / "observations.md"
            write_observation_template(template)
            complete = write_complete_observations
            complete(observations)
            text = observations.read_text(encoding="utf-8")
            first = text.index("## reel-000-007")
            second = text.index("## reel-008-009")
            observations.write_text(
                text[:first] + text[second:] + text[first:second],
                encoding="utf-8",
            )

            result = reference_board.validate_observations(observations, template)

            self.assertFalse(result.passed)
            self.assertTrue(
                any("Reel headings differ" in error for error in result.errors)
            )

    def test_validation_requires_a_citation_from_the_reel(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            template = root / "observations-template.md"
            observations = root / "observations.md"
            write_observation_template(template)
            complete = write_complete_observations
            complete(observations)
            text = observations.read_text(encoding="utf-8")
            text = text.replace(
                "- Composition: f008 retains the left-third subject; f009 shifts the red field toward center.",
                "- Composition: The left-third subject remains while the red field shifts toward center.",
            )
            text = text.replace(
                "- Graphics and palette: The red field gains a darker band along the bottom at f009.",
                "- Graphics and palette: The red field gains a darker band along the bottom.",
            )
            text = text.replace(
                "- Typography: The subtitle position is unchanged from f008 through f009.",
                "- Typography: The subtitle position is unchanged.",
            )
            text = text.replace(
                "- Motion and transitions: f009 follows f008 with a small rightward drift and no cut.",
                "- Motion and transitions: A small rightward drift occurs with no cut.",
            )
            observations.write_text(text, encoding="utf-8")

            result = reference_board.validate_observations(observations, template)

            self.assertFalse(result.passed)
            self.assertTrue(
                any(
                    "does not cite any frame in this reel" in error
                    for error in result.errors
                )
            )

    def test_validation_report_is_machine_readable(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            template = root / "observations-template.md"
            observations = root / "observations.md"
            report_path = root / "gate.json"
            write_observation_template(template)
            write_complete_observations(observations)
            result = reference_board.validate_observations(observations, template)

            reference_board.write_validation_report(result, report_path)

            report = json.loads(report_path.read_text(encoding="utf-8"))
            self.assertTrue(report["passed"])
            self.assertEqual(report["reel_count"], 2)
            self.assertEqual(len(report["observations_sha256"]), 64)
            self.assertEqual(report["reels"][0]["name"], "reel-000-007")


if __name__ == "__main__":
    unittest.main()
