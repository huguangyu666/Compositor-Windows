"""Full-framerate video director & comparison critic powered by Xiaomi MiMo v2.6 Flash.

Uses a 3x slow-motion 10fps remux trick with burned-in frame-number HUD banners so MiMo's
max API sampling rate (`fps=10`) decodes 100% of original 30fps frames with zero dropped frames,
and disables reasoning loops (`thinking: disabled`) for fast, low-cost visual audits.
"""

from __future__ import annotations

import argparse
import base64
import json
import os
import time
import urllib.request
from pathlib import Path

import cv2
import imageio_ffmpeg
import numpy as np

MIMO_CHAT_URL = "https://api.xiaomimimo.com/v1/chat/completions"


def build_slowmo_hud_video(
    src_mp4: str | Path,
    out_mp4: str | Path,
    mode: str = "compare",
    max_frames: int = 180,
    target_fps_playback: float = 10.0,
) -> dict:
    """Package a 30fps clip into a 10fps slow-mo HUD inspection MP4 so fps=10 sees every frame."""
    cap = cv2.VideoCapture(str(src_mp4))
    assert cap.isOpened(), f"Cannot open video: {src_mp4}"
    orig_fps = float(cap.get(cv2.CAP_PROP_FPS) or 30.0)
    src_w = int(cap.get(cv2.CAP_PROP_FRAME_WIDTH))
    src_h = int(cap.get(cv2.CAP_PROP_FRAME_HEIGHT))

    if mode == "compare":
        out_w, out_h = 1280, 368
    else:
        out_w, out_h = 640, 368

    out_path = Path(out_mp4)
    out_path.parent.mkdir(parents=True, exist_ok=True)
    writer = imageio_ffmpeg.write_frames(
        str(out_path),
        (out_w, out_h),
        fps=float(target_fps_playback),
        codec="libx264",
        pix_fmt_in="rgb24",
        pix_fmt_out="yuv420p",
        macro_block_size=16,
        output_params=["-crf", "23", "-preset", "fast"],
    )
    writer.send(None)
    count = 0
    while count < max_frames:
        ok, fr = cap.read()
        if not ok:
            break
        rgb = cv2.cvtColor(cv2.resize(fr, (out_w, out_h), interpolation=cv2.INTER_AREA), cv2.COLOR_BGR2RGB)
        cv2.rectangle(rgb, (0, 0), (out_w, 30), (15, 15, 15), -1)
        ts = count / max(1.0, orig_fps)
        if mode == "compare":
            mid = out_w // 2
            cv2.line(rgb, (mid, 0), (mid, out_h), (255, 255, 0), 4)
            cv2.putText(rgb, f"LEFT=REF   f={count:03d} ({ts:.2f}s)", (10, 22), cv2.FONT_HERSHEY_SIMPLEX, 0.6, (255, 255, 0), 2)
            cv2.putText(rgb, f"RIGHT=CAND f={count:03d} ({ts:.2f}s)", (mid + 12, 22), cv2.FONT_HERSHEY_SIMPLEX, 0.6, (0, 255, 255), 2)
        else:
            cv2.putText(rgb, f"REF f={count:03d} ({ts:.2f}s)", (10, 22), cv2.FONT_HERSHEY_SIMPLEX, 0.62, (255, 255, 0), 2)
        writer.send(np.ascontiguousarray(rgb).tobytes())
        count += 1
    cap.release()
    writer.close()
    return {
        "frameCount": count,
        "origFps": round(orig_fps, 2),
        "slowmoFps": target_fps_playback,
        "sourceSize": [src_w, src_h],
        "outputSize": [out_w, out_h],
        "bytes": out_path.stat().st_size,
        "path": str(out_path),
    }


def query_mimo_video(
    hud_mp4: str | Path,
    prompt: str,
    model: str = "mimo-v2.6-flash",
    api_key: str | None = None,
    fps: float = 10.0,
    max_tokens: int = 2500,
    disable_thinking: bool = True,
) -> dict:
    """Send a prepared slow-mo HUD MP4 to Xiaomi MiMo and return parsed content and usage."""
    key = (api_key or os.environ.get("MIMO_API_KEY", "")).strip()
    if not key:
        raise RuntimeError("Missing MIMO_API_KEY")
    b64 = base64.b64encode(Path(hud_mp4).read_bytes()).decode("ascii")
    payload = {
        "model": model,
        "messages": [{
            "role": "user",
            "content": [
                {
                    "type": "video_url",
                    "video_url": {"url": f"data:video/mp4;base64,{b64}"},
                    "fps": min(10.0, max(0.1, float(fps))),
                    "media_resolution": "default",
                },
                {"type": "text", "text": prompt},
            ],
        }],
        "temperature": 0.15,
        "max_tokens": int(max_tokens),
    }
    if disable_thinking:
        payload["thinking"] = {"type": "disabled"}

    t0 = time.perf_counter()
    req = urllib.request.Request(
        MIMO_CHAT_URL,
        data=json.dumps(payload).encode("utf-8"),
        method="POST",
        headers={
            "Content-Type": "application/json",
            "Authorization": f"Bearer {key}",
            "api-key": key,
        },
    )
    with urllib.request.urlopen(req, timeout=120) as resp:
        raw = json.loads(resp.read().decode("utf-8", "replace"))
    msg = raw["choices"][0]["message"]
    content = msg.get("content") or msg.get("reasoning_content") or ""
    return {
        "model": model,
        "elapsedSec": round(time.perf_counter() - t0, 2),
        "usage": raw.get("usage", {}),
        "content": content,
    }


def default_prompt_for_mode(mode: str) -> str:
    if mode == "director":
        return (
            "This is a 3x slow-motion full-framerate inspection copy of a reference 2D animation clip "
            "(played at 10fps so every single original frame f=000..N is visible without skipping). "
            "Use ONLY the burned-in original frame numbers f=XXX in the top banner. "
            "Write a concise, strictly factual technical shot breakdown covering each shot's:\n"
            "1. Exact cut frame range (f=start..end).\n"
            "2. Camera angle and subject orientation (explicitly state front-view vs rear-view, pose, and foreground parallax elements).\n"
            "3. Motion speed graph (fast 2-3 frame whip-in/out vs hard brake hold vs smooth drift), transition direction (wipe down/up/left/right), and lighting/shadow change frames.\n"
            "4. Art finish style (cel-shaded vs halftone print vs graphic duotone) and color palette separation."
        )
    return (
        "This is a 3x slow-motion full-framerate split-screen VFX comparison "
        "(played at 10fps so every original frame f=000..N is visible). "
        "A bright YELLOW vertical divider splits the screen: LEFT=REF is the reference animation, RIGHT=CAND is our 2D layered recreation. "
        "Use ONLY the burned-in frame numbers f=XXX in the top banner.\n"
        "As a senior motion-graphics & compositing TD, write a strictly factual technical audit:\n"
        "1. Verify every shot's alignment (cut frame numbers, subject orientation front vs rear, foreground/background separation).\n"
        "2. List ONLY real directly observed differences in motion pacing (cut-point slams, brake holds, shutter blur), transition timing/direction, lighting/shadow timing, and art finish.\n"
        "3. Give the Top 4 concrete parameter adjustments referencing exact frame numbers f=XXX."
    )


def _cli() -> None:
    parser = argparse.ArgumentParser(description="Full-framerate MiMo v2.6 Flash video director & comparison critic.")
    parser.add_argument("--video", required=True, help="Input reference or side-by-side comparison MP4")
    parser.add_argument("--mode", choices=("director", "compare"), default="compare", help="Single-screen director or split-screen critic")
    parser.add_argument("--output", required=True, help="Output Markdown review path")
    parser.add_argument("--hud-out", default="", help="Optional path to save intermediate slow-mo HUD MP4")
    parser.add_argument("--model", default="mimo-v2.6-flash", help="MiMo model ID")
    parser.add_argument("--max-frames", type=int, default=180, help="Maximum frames to encode at 10fps slow-mo")
    parser.add_argument("--prompt", default="", help="Optional custom audit prompt")
    args = parser.parse_args()

    out_md = Path(args.output)
    out_md.parent.mkdir(parents=True, exist_ok=True)
    hud_path = Path(args.hud_out) if args.hud_out else out_md.with_suffix(".hud.mp4")

    prep = build_slowmo_hud_video(args.video, hud_path, mode=args.mode, max_frames=args.max_frames)
    prompt = args.prompt.strip() or default_prompt_for_mode(args.mode)
    result = query_mimo_video(hud_path, prompt, model=args.model, fps=10.0)
    out_md.write_text(
        f"# MiMo Video Audit (`{args.model}`, mode=`{args.mode}`, frames=`{prep['frameCount']}`)\n\n"
        f"Usage: `{result['usage']}`\n\n{result['content']}\n",
        encoding="utf-8",
    )
    print(json.dumps({
        "ok": True,
        "output": str(out_md),
        "hudVideo": str(hud_path),
        "frameCount": prep["frameCount"],
        "elapsedSec": result["elapsedSec"],
        "usage": result["usage"],
    }))


if __name__ == "__main__":
    _cli()
