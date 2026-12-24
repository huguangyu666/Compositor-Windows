"""Compare 2-4 equal-duration constant-frame-rate local cuts without changing their timing."""
import argparse
from contextlib import ExitStack
import hashlib
import json
import math
from pathlib import Path
from tempfile import TemporaryDirectory

import cv2
import imageio_ffmpeg
import numpy as np


def _tile(frame, width, label):
    height = width * 9 // 16
    h, w = frame.shape[:2]
    scale = min(width/w, height/h)
    x, y = max(1, round(w*scale)), max(1, round(h*scale))
    tile = np.full((height+32, width, 3), (22, 21, 20), dtype=np.uint8)
    left, top = (width-x)//2, 32+(height-y)//2
    tile[top:top+y, left:left+x] = cv2.resize(frame, (x, y), interpolation=cv2.INTER_AREA)
    cv2.putText(tile, label, (12, 22), cv2.FONT_HERSHEY_SIMPLEX, .53, (228, 228, 228), 1, cv2.LINE_AA)
    return tile


def _open(path, stack):
    video = cv2.VideoCapture(str(path))
    stack.callback(video.release)
    fps = video.get(cv2.CAP_PROP_FPS)
    count = int(video.get(cv2.CAP_PROP_FRAME_COUNT))
    if not video.isOpened() or not math.isfinite(fps) or fps <= 0 or count <= 0:
        raise ValueError(f"Unreadable video: {path}")
    with path.open('rb') as stream:
        digest = hashlib.file_digest(stream, 'sha256').hexdigest()
    return video, dict(file=path.name, fps=fps, frames=count, seconds=count/fps, sha256=digest)


def review(output, paths, interval=.5):
    """Make numbered review sheets and a silent, synchronized comparison movie."""
    output = Path(output).resolve()
    if output.exists():
        raise FileExistsError(output)
    if not 2 <= len(paths) <= 4 or not math.isfinite(interval) or interval <= 0:
        raise ValueError("Choose 2-4 cuts and a positive sampling interval")
    output.parent.mkdir(parents=True, exist_ok=True)
    with TemporaryDirectory(dir=output.parent) as temp, ExitStack() as stack:
        folder = Path(temp)/'review'
        folder.mkdir()
        readers, takes = zip(*[_open(Path(p), stack) for p in paths])
        duration = min(t['seconds'] for t in takes)
        if any(t['seconds']-duration > .001 for t in takes):
            raise ValueError("Cut durations differ. Render to the same duration before comparing.")
        rate = max(t['fps'] for t in takes)
        if interval*rate < 1:
            raise ValueError("Sampling interval is shorter than a frame")
        total = round(duration*rate)
        targets = {min(total-1, int((i+.5)*interval*rate)) for i in range(math.ceil(duration/interval))}
        width = 1920//len(takes)
        writer = imageio_ffmpeg.write_frames(str(folder/'compare.mp4'), (width*len(takes), width*9//16+32),
                    fps=rate, codec='libx264', macro_block_size=1, output_params=['-threads','3','-preset','veryfast'])
        indices = [-1]*len(takes)
        frames = [None]*len(takes)
        pages, columns = [], []
        with ExitStack() as encode:
            encode.callback(writer.close)
            writer.send(None)
            for i in range(total):
                sec = i/rate
                for j, (reader, take) in enumerate(zip(readers, takes)):
                    want = min(take['frames']-1, int(sec*take['fps']+1e-7))
                    while indices[j] < want:
                        ok, frames[j] = reader.read()
                        if not ok:
                            raise ValueError(f"Truncated video: {take['file']}")
                        indices[j] += 1
                row = [_tile(im, width, f"{j+1:02d}    /    {sec:05.2f} s") for j, im in enumerate(frames)]
                writer.send(cv2.cvtColor(np.hstack(row), cv2.COLOR_BGR2RGB))
                if i in targets:
                    columns.append(np.vstack([_tile(im, 384, f"{j+1:02d}    {sec:.2f}s    f{indices[j]}")
                                               for j, im in enumerate(frames)]))
                    pages.append(dict(seconds=sec, frames=indices.copy(), page=(len(pages)//4)+1))
                    if len(columns)==4 or len(pages)==len(targets):
                        jpg = cv2.imencode('.jpg', np.hstack(columns), [cv2.IMWRITE_JPEG_QUALITY, 94])[1]
                        (folder/f"page-{pages[-1]['page']:02d}.jpg").write_bytes(jpg.tobytes())
                        columns.clear()
        movie = cv2.VideoCapture(str(folder/'compare.mp4'))
        try:
            if movie.get(cv2.CAP_PROP_FRAME_COUNT) != total or not movie.read()[0]:
                raise RuntimeError("Comparison encode failed")
        finally:
            movie.release()
        result = dict(takes=takes, samples=pages, comparisonFps=rate)
        (folder/'index.json').write_text(json.dumps(result, indent=2, ensure_ascii=False), encoding='utf8')
        folder.rename(output)
        return result


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('output', type=Path)
    parser.add_argument('paths', type=Path, nargs='+')
    parser.add_argument('--interval', type=float, default=.5)
    args = parser.parse_args()
    review(args.output, args.paths, args.interval)
