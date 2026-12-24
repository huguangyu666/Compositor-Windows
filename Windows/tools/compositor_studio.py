#!/usr/bin/env python3
"""Compositor Studio — Unified 3-command director CLI (analyze / prepare / build).

Decouples deterministic video engineering (shot skeleton, AMV speed spikes, clean matting,
duotone silhouette extraction, edge-extend/tile anti-cutoff, shutter motion blur, validated .comp
packaging, and fast headless rendering) from creative/director decisions in a concise Shot Spec.

Zero agent-specific coupling: uses only explicit flags and standard environment variables.
"""

from __future__ import annotations

import argparse
import json
import sys
from pathlib import Path

# Ensure repo root is on sys.path whether invoked as `python Windows/tools/compositor_studio.py`
# or `python -m Windows.tools.compositor_studio`.
_REPO_ROOT = Path(__file__).resolve().parents[2]
if str(_REPO_ROOT) not in sys.path:
    sys.path.insert(0, str(_REPO_ROOT))

from Windows.tools.replicator.amv_dynamics import analyze_audio_beats
from Windows.tools.replicator.rtoc_redraw import DEFAULT_MODELS, redraw_image_edit
from Windows.tools.replicator.studio_engine import (
    analyze_reference_skeleton,
    audit_video_pair,
    build_from_spec,
    separate_asset_plate,
)


def _cmd_analyze(args: argparse.Namespace) -> int:
    report = analyze_reference_skeleton(
        video_path=args.reference,
        out_dir=args.out,
        assets_dir=args.assets_dir,
        max_frames=args.max_frames,
    )
    print(json.dumps({
        "ok": True,
        "width": report["width"],
        "height": report["height"],
        "fps": report["fps"],
        "frameCount": report["frameCount"],
        "shotCount": len(report["shots"]),
        "whipFrames": report["whipFrames"],
        "holdCount": len(report["holdFrames"]),
        "colorDropFrames": report["colorDropFrames"],
        "contactBoardPath": report["contactBoardPath"],
        "skeletonPath": str(Path(args.out) / "analysis" / "skeleton.json"),
        "specDraftPath": report["specDraftPath"],
    }, indent=2))
    return 0


def _cmd_prepare(args: argparse.Namespace) -> int:
    if args.mode == "redraw":
        import cv2
        if not args.prompt:
            raise SystemExit("--prompt is required when --mode redraw")
        im = cv2.imread(args.input, cv2.IMREAD_COLOR)
        if im is None:
            raise SystemExit(f"Cannot read input image: {args.input}")
        models = tuple(dict.fromkeys([args.model, *DEFAULT_MODELS])) if args.model else DEFAULT_MODELS
        out_bgr, meta = redraw_image_edit(
            im,
            prompt=args.prompt,
            api_key=args.api_key,
            models=models,
            pad_top=args.pad_top,
            pad_bot=args.pad_bot,
        )
        out_p = Path(args.out)
        if out_p.suffix.lower() != ".png":
            out_p.mkdir(parents=True, exist_ok=True)
            out_p = out_p / f"{Path(args.input).stem}_redrawn.png"
        else:
            out_p.parent.mkdir(parents=True, exist_ok=True)
        cv2.imwrite(str(out_p), out_bgr)
        print(json.dumps({"ok": True, "mode": "redraw", "output": str(out_p), **meta}, indent=2))
        return 0

    info = separate_asset_plate(
        input_path=args.input,
        out_dir=args.out,
        mode=args.mode,
        chroma_channel=args.chroma_channel,
        feather_px=args.feather,
    )
    print(json.dumps({"ok": True, **info}, indent=2))
    return 0


def _cmd_build(args: argparse.Namespace) -> int:
    frame_range = None
    if args.range:
        parts = args.range.replace("..", "-").split("-")
        if len(parts) == 2:
            frame_range = (int(parts[0]), int(parts[1]))
    report = build_from_spec(
        spec_path=args.spec,
        out_dir=args.out,
        preview_only=args.preview_only,
        reference_path=args.reference,
        audio_path=args.audio,
        frame_range=frame_range,
    )
    print(json.dumps(report, indent=2))
    return 0


def _cmd_audit(args: argparse.Namespace) -> int:
    report = audit_video_pair(
        reference_path=args.reference,
        candidate_path=args.candidate,
        out_dir=args.out,
        name=args.name,
    )
    print(json.dumps(report, indent=2))
    return 0


def _cmd_beats(args: argparse.Namespace) -> int:
    out_json = Path(args.out) / "audio_beats.json" if args.out else None
    report = analyze_audio_beats(
        audio_path=args.audio,
        fps=args.fps,
        total_frames=args.frames,
        out_json_path=out_json,
    )
    summary = {k: v for k, v in report.items() if k not in ("frameEnergy", "onsetImpact")}
    print(json.dumps(summary, indent=2))
    return 0


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(
        prog="compositor_studio.py",
        description="Unified Compositor Studio CLI (analyze / prepare / build / audit).",
    )
    sub = parser.add_subparsers(dest="command", required=True)

    p_an = sub.add_parser("analyze", help="Extract reference shot skeleton, AMV speed spikes, contact board, and starter Shot Spec.")
    p_an.add_argument("--reference", required=True, help="Reference video path")
    p_an.add_argument("--out", required=True, help="Working/output directory")
    p_an.add_argument("--assets-dir", default=None, help="Optional folder of artwork plates to auto-match")
    p_an.add_argument("--max-frames", type=int, default=None, help="Optional frame cap")
    p_an.set_defaults(func=_cmd_analyze)

    p_pr = sub.add_parser("prepare", help="Deterministically separate or redraw an artwork plate.")
    p_pr.add_argument("--input", required=True, help="Input image path")
    p_pr.add_argument("--out", required=True, help="Output directory (or PNG path for redraw)")
    p_pr.add_argument("--mode", choices=["subject", "sky_clean", "duotone_silhouette", "redraw"], default="subject")
    p_pr.add_argument("--chroma-channel", type=int, default=0, help="Chroma channel for duotone_silhouette (0=R,1=G,2=B)")
    p_pr.add_argument("--feather", type=float, default=1.5, help="Alpha edge feather radius in pixels")
    p_pr.add_argument("--prompt", default="", help="Redraw prompt (required for --mode redraw)")
    p_pr.add_argument("--model", default="gpt-image-2.6-sunburst", help="Primary model for --mode redraw")
    p_pr.add_argument("--api-key", default=None, help="Explicit API key (otherwise uses RTOC_API_KEY env var)")
    p_pr.add_argument("--pad-top", type=int, default=96, help="Top replicate pad before 3:2 redraw upload")
    p_pr.add_argument("--pad-bot", type=int, default=37, help="Bottom replicate pad before 3:2 redraw upload")
    p_pr.set_defaults(func=_cmd_prepare)

    p_bd = sub.add_parser("build", help="Compile Shot Spec -> validated .comp + fast render/preview.")
    p_bd.add_argument("--spec", required=True, help="Shot Spec JSON or YAML path")
    p_bd.add_argument("--out", required=True, help="Output directory")
    p_bd.add_argument("--preview-only", action="store_true", help="Render <1s keyframe contact preview instead of full video")
    p_bd.add_argument("--range", default=None, help="Optional single-shot frame range preview (e.g. 80..119)")
    p_bd.add_argument("--reference", default=None, help="Optional reference video for side-by-side Compare video + temporal motion audit")
    p_bd.add_argument("--audio", default=None, help="Optional audio WAV/MP3 path to mux at frame 0")
    p_bd.set_defaults(func=_cmd_build)

    p_au = sub.add_parser("audit", help="Run temporal speed/shake/shadow-evolution audit and render motion_audit.png.")
    p_au.add_argument("--reference", required=True, help="Reference video path")
    p_au.add_argument("--candidate", required=True, help="Candidate rendered video path")
    p_au.add_argument("--out", required=True, help="Output directory for motion_audit_<name>.png and .json")
    p_au.add_argument("--name", default="audit", help="Output filename stem suffix")
    p_au.set_defaults(func=_cmd_audit)

    p_bt = sub.add_parser("beats", help="Detect music onset beats, bass drops, and suggested cut frames for creative/original edits.")
    p_bt.add_argument("--audio", required=True, help="Audio file path (.wav, .mp3, .aac, or video with audio)")
    p_bt.add_argument("--fps", type=float, default=30.0, help="Target video FPS (default 30)")
    p_bt.add_argument("--frames", type=int, default=None, help="Optional target frame count")
    p_bt.add_argument("--out", default=None, help="Optional directory to write audio_beats.json")
    p_bt.set_defaults(func=_cmd_beats)

    args = parser.parse_args(argv)
    return int(args.func(args))


if __name__ == "__main__":
    raise SystemExit(main())
