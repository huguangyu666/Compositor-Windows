"""Explicitly run trusted local Python to create an inert Vetra animation bundle."""
import argparse
import json
import sys
from pathlib import Path


def render_bundle(source, output, width, height, frames, fps):
    if not (1 <= width <= 4096 and 1 <= height <= 4096 and 1 <= fps <= 120
            and 1 <= frames <= 600 and width * height * frames * 4 <= 256 * 1024**2):
        raise ValueError("Invalid dimensions, frame count, fps or 256 MiB cache budget")
    with source.open("rb") as file:
        raw = file.read(256 * 1024 + 1)
    if len(raw) > 256 * 1024:
        raise ValueError("Source exceeds 256 KiB")
    code = raw.decode("utf-8-sig")
    if not code.strip():
        raise ValueError("Empty source")
    output.mkdir()
    namespace = {"__file__": str(source.resolve()), "__name__": "vetra_layer"}
    exec(compile(code, str(source), "exec"), namespace)
    render = namespace.get("render")
    if not callable(render):
        raise ValueError("Define render(frame, width, height, fps)")
    (output / "source.py").write_bytes(raw)
    for i in range(frames):
        try:
            pixels = render(i, width, height, fps)
            if getattr(pixels, "mode", None) == "RGBA" and pixels.size == (width, height):
                pixels = pixels.tobytes()
            elif getattr(pixels, "shape", None) == (height, width, 4) and str(pixels.dtype) == "uint8":
                pixels = pixels.tobytes()
            if not isinstance(pixels, (bytes, bytearray)) or len(pixels) != width * height * 4:
                raise ValueError("Expected straight RGBA8 bytes, Pillow RGBA or uint8 H x W x 4")
            (output / f"{i:06d}.rgba").write_bytes(pixels)
        except Exception as exc:
            raise RuntimeError(f"Frame {i}: {exc}") from exc
    metadata = dict(version=1, width=width, height=height, frames=frames, fps=fps)
    temp = output / ".layer.json.tmp"
    temp.write_text(json.dumps(metadata), encoding="utf-8")
    temp.replace(output / "layer.json")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("source", type=Path)
    parser.add_argument("output", type=Path)
    for option in ("width", "height", "frames", "fps"):
        parser.add_argument("--" + option, type=int, required=True)
    try:
        render_bundle(**vars(parser.parse_args()))
    except Exception as exc:
        sys.exit(f"Render failed: {exc}")
