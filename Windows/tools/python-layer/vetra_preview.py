"""Incremental, constant-rate silent animatics from local frame callbacks."""
from pathlib import Path
from tempfile import TemporaryDirectory

import imageio_ffmpeg
import numpy as np


def preview(output, timeline, draw, *, fps=6, size=(640, 360), previous=None, redo=None):
    """Draw RGB frames at sampled edit times, optionally reusing unchanged shot frames.

    draw(frame) returns a PIL RGB image or uint8 RGB array. previous points to a
    prior preview folder. redo contains zero-based shot numbers. A changed cut
    list, cadence or size requires a fresh preview. External dependencies are
    caller-controlled, so include every affected shot in redo.
    """
    import json
    from PIL import Image

    output = Path(output).resolve()
    if output.exists():
        raise FileExistsError(output)
    w, h = size
    if any(type(v) is not int or v <= 0 or v % 2 for v in (w, h)):
        raise ValueError("Expected positive even dimensions")
    if type(fps) is not int or fps <= 0 or fps > timeline.fps:
        raise ValueError("Expected a positive integer preview rate up to the edit fps")
    count = round(timeline.frames*fps/timeline.fps)
    if not count or abs(count/fps-timeline.frames/timeline.fps) > .000001:
        raise ValueError("Choose a rate that preserves the exact duration")
    settings = dict(frames=timeline.frames, editFps=timeline.fps, cuts=timeline.cuts,
                    width=w, height=h, fps=fps)
    shots = set(range(len(timeline.cuts)+1))
    if (previous is None) != (redo is None):
        raise ValueError("Specify both previous and redo or neither")
    changed = shots if redo is None else set(redo)
    if not changed <= shots:
        raise ValueError("Unknown shot")
    if previous is not None:
        previous = Path(previous)
        if json.loads((previous/'settings.json').read_text(encoding='utf8')) != settings:
            raise ValueError("Preview settings differ")
    schedule = [int(i*timeline.fps/fps) for i in range(count)]
    if {timeline.shot(f)[0] for f in schedule} != shots:
        raise ValueError("Increase preview fps to include every shot")
    output.parent.mkdir(parents=True, exist_ok=True)
    with TemporaryDirectory(dir=output.parent) as temp:
        folder = Path(temp)/'take'
        folder.mkdir()
        writer = imageio_ffmpeg.write_frames(str(folder/'preview.mp4'), size, fps=fps,
                    codec='libx264', macro_block_size=1, output_params=['-threads','3','-preset','veryfast'])
        try:
            writer.send(None)
            for f in schedule:
                name = f'{f:06d}.png'
                if timeline.shot(f)[0] in changed:
                    rgb = np.asarray(draw(f))
                    if rgb.shape != (h, w, 3) or rgb.dtype != np.uint8:
                        raise ValueError(f"Bad RGB frame at {f}")
                    Image.fromarray(rgb).save(folder/name, compress_level=1)
                else:
                    import shutil
                    shutil.copyfile(previous/name, folder/name)
                    with Image.open(folder/name) as saved:
                        rgb = np.asarray(saved)
                writer.send(np.ascontiguousarray(rgb))
        finally:
            writer.close()
        if imageio_ffmpeg.count_frames_and_secs(str(folder/'preview.mp4'))[0] != count:
            raise RuntimeError("Preview encode failed")
        (folder/'settings.json').write_text(json.dumps(settings), encoding='utf8')
        folder.rename(output)
    return output/'preview.mp4'
