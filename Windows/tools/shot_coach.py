"""Analyze high-contrast subjects and return canvas-space corrections, without frame dumps."""
import argparse
import json
import math
from pathlib import Path

import cv2 as cv
import numpy as np


def subject(frame, threshold=90, light=False, focus=(.5, .5)):
    """Choose a coherent component near a normalized focus point."""
    h, w = frame.shape[:2]
    mono = cv.cvtColor(frame, cv.COLOR_BGR2GRAY)
    # Saturated bright colors can read as ink under luma alone.
    mask = np.uint8(mono >= threshold if light else
                    ((mono <= threshold) & (frame.max(axis=2) < min(256, threshold*2.2))))
    radius = max(1, round(min(w, h) / 260))
    kernel = cv.getStructuringElement(cv.MORPH_ELLIPSE, (2*radius+1,)*2)
    mask = cv.morphologyEx(mask, cv.MORPH_CLOSE, kernel)
    _, labels, stats, centers = cv.connectedComponentsWithStats(mask)
    candidates = []
    for i, (x, y, width, height, area) in enumerate(stats[1:], 1):
        if area < max(12, w*h*.00012) or area > w*h*.93:
            continue
        cx, cy = centers[i]
        dist = math.hypot(cx/w-focus[0], cy/h-focus[1])
        score = math.sqrt(area) / (1 + 45*dist**2)
        candidates.append((score, i))
    if not candidates:
        return None
    _, i = max(candidates)
    x, y, width, height, area = map(int, stats[i])
    roi = labels[y:y+height, x:x+width] == i
    # Horizontal spread by thirds, robust to thin outliers and minor ink specks.
    bands = []
    for band in np.array_split(roi, 3):
        xs = np.nonzero(band)[1]
        bands.append([round(float(v+x), 1) for v in np.percentile(xs, [2, 98])] if len(xs) else None)
    return dict(box=[x,y,width,height], center=[x+width/2,y+height/2],
                area=area, bands=bands, clipped=[x==0,y==0,x+width==w,y+height==h])


def analyze(path, *, observe=None, max_frames=None, **options):
    cap = cv.VideoCapture(str(path))
    try:
        fps = cap.get(cv.CAP_PROP_FPS)
        rows, last = [], None
        while True:
            ok, frame = cap.read()
            if not ok:
                break
            if max_frames and len(rows) >= max_frames:
                raise ValueError(f"Use a clip with at most {max_frames} frames")
            if observe:
                observe(frame)
            small = cv.resize(frame, (160,90), interpolation=cv.INTER_AREA)
            energy = 0 if last is None else round(float(cv.absdiff(last, small).mean()), 3)
            top = np.median(small[:18, :, ::-1], axis=(0,1)).astype(int).tolist()
            rows.append(dict(frame=len(rows), subject=subject(frame, **options),
                             change=energy, topRGB=top))
            last = small
        if not rows or not fps > 0:
            raise ValueError(f"Unreadable video or clock: {path}")
        return dict(size=[int(cap.get(cv.CAP_PROP_FRAME_WIDTH)), int(cap.get(cv.CAP_PROP_FRAME_HEIGHT))],
                    fps=fps, frames=rows, holds=[r['frame'] for r in rows[1:] if r['change'] < .65],
                    strongestChanges=sorted(range(1,len(rows)), key=lambda i:-rows[i]['change'])[:6])
    finally:
        cap.release()


def corrections(ref, trial):
    if (ref['size'] != trial['size'] or abs(ref['fps']-trial['fps']) > .001 or
            len(ref['frames']) != len(trial['frames'])):
        raise ValueError("Match frame count, fps and resolution before comparing")
    result = []
    for r, t in zip(ref['frames'], trial['frames']):
        a, b = r['subject'], t['subject']
        row = dict(frame=r['frame'], changeError=round(t['change']-r['change'], 3),
                   holdDrift=r['frame'] in ref['holds'] and t['change'] > 1,
                   topRGBDelta=[x-y for x,y in zip(r['topRGB'], t['topRGB'])])
        if a and b:
            ratios = [a['box'][j+2]/b['box'][j+2] for j in range(2)
                      if not any(a['clipped'][j::2]+b['clipped'][j::2])]
            scale = float(np.median(ratios)) if ratios else None
            row.update(pivot=b['center'], delta=[x-y for x,y in zip(a['center'],b['center'])],
                       scale=round(scale,5) if scale else None,
                       areaRatio=round(a['area']/b['area'],4),
                       clipped=any(a['clipped']+b['clipped']))
        else:
            row['untracked'] = 'reference' if not a else 'candidate'
        result.append(row)
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('reference', type=Path)
    parser.add_argument('--candidate', type=Path)
    parser.add_argument('--output', required=True, type=Path)
    parser.add_argument('--threshold', type=int, default=90)
    parser.add_argument('--light', action='store_true')
    parser.add_argument('--focus', type=float, nargs=2, default=(.5,.5))
    parser.add_argument('--motion', type=Path, help='JSON list of local motion windows')
    args = parser.parse_args()
    if args.motion and not args.candidate:
        parser.error('--motion requires --candidate')
    if not 0 <= args.threshold <= 255 or not all(0 <= x <= 1 for x in args.focus):
        parser.error('Expected threshold 0..255 and normalized focus x y')
    options = dict(threshold=args.threshold, light=args.light, focus=args.focus)
    report = dict(reference=analyze(args.reference, **options))
    if args.candidate:
        report['candidate'] = analyze(args.candidate, **options)
        report['corrections'] = corrections(report['reference'], report['candidate'])
    if args.motion:
        from shot_motion import compare_motion
        windows = json.loads(args.motion.read_text(encoding='utf-8-sig'))
        report['localMotion'] = compare_motion(args.reference, args.candidate, windows,
                                               len(report['reference']['frames']))
    args.output.write_text(json.dumps(report, indent=2, allow_nan=False), encoding='utf8')


if __name__ == '__main__':
    main()

