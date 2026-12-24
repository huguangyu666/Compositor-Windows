"""Analyze constant-rate cuts on the reference clock without altering either video."""
import argparse
import json
import os
from urllib.parse import quote
from pathlib import Path

import cv2
import numpy as np


def frame_at(index, source_fps, clock):
    return int(index * source_fps / clock + .5)


def decode(path, clock, count):
    video = cv2.VideoCapture(str(path))
    try:
        rate = video.get(cv2.CAP_PROP_FPS)
        if not video.isOpened() or rate <= 0:
            raise ValueError(f"Cannot read {path}")
        if abs(video.get(cv2.CAP_PROP_FRAME_COUNT)/rate - count/clock) > .51/clock:
            raise ValueError(f"Duration differs from reference: {path}")
        current = -1
        for i in range(count):
            target = frame_at(i, rate, clock)
            if current != target:
                while current < target:
                    if not video.grab():
                        raise ValueError(f"{path}: missing frame {target}")
                    current += 1
                ok, frame = video.retrieve()
                if not ok:
                    raise ValueError(f"{path}: decode failed at {target}")
                gray = cv2.cvtColor(frame, cv2.COLOR_BGR2GRAY)
            yield target, gray
    finally:
        video.release()


def flight_features(gray):
    # Calibrated for the moon shot only. The foreground is a dark-area proxy.
    g = cv2.resize(gray, (640, 360), interpolation=cv2.INTER_AREA)
    dark = round(float((g[20:300] < 65).mean()) * 100, 2)
    roi = g[145:215, 110:290]
    _, _, stats, centers = cv2.connectedComponentsWithStats((roi < 115).astype('uint8'))
    parts = [(area, pt) for (x, y, w, h, area), pt in zip(stats[1:], centers[1:])
             if x > 0 and y > 0 and x+w < 180 and y+h < 70 and area > 20]
    area = sum(int(a) for a, _ in parts)
    figure = None
    if 150 <= area <= 3000:
        figure = [round(float(v), 2) for v in
                  np.average([p for _, p in parts], axis=0, weights=[a for a, _ in parts]) + [110, 145]]
    # Estimate the disk center using inside/outside contrast along its edge.
    # Ignore the central band where the moving silhouette crosses the disk.
    bright = (g[55:300, 0:320] >= 246).astype('float32')
    best = (0, None)
    for radius, template in RINGS:
        scores = cv2.matchTemplate(bright, template, cv2.TM_CCORR)
        _, score, _, (x, y) = cv2.minMaxLoc(scores)
        if score > best[0]:
            best = score, [x+radius+8, y+radius+8+55]
    return dict(dark_pct=dark, figure=figure, moon=best[1] if best[0] >= .42 else None,
                moon_support=round(best[0], 3))


def ring(r):
    y, x = np.mgrid[-r-8:r+9, -r-8:r+9]
    d = np.hypot(y, x)
    inside = (d >= r-8) & (d <= r-2) & (abs(y) > 23)
    outside = (d >= r+2) & (d <= r+8) & (abs(y) > 23)
    return (inside/inside.sum() - outside/outside.sum()).astype('float32')


RINGS = [(r, ring(r)) for r in range(68, 94, 2)]


def measure(path, clock, count, flight):
    rows, last = [], None
    for i, (native, gray) in enumerate(decode(path, clock, count)):
        small = cv2.resize(gray, (320, 180), interpolation=cv2.INTER_AREA)[10:150]
        delta = float(cv2.absdiff(last, small).mean()) if last is not None else 0
        row = dict(frame=i, native=native, delta=round(delta, 4))
        if flight and flight[0] <= i < flight[1]:
            row.update(flight_features(gray))
        rows.append(row)
        last = small
    return rows


def ranges(mask, offset, minimum=2):
    edges = np.flatnonzero(np.diff(np.r_[0, mask, 0]))
    return [[int(a+offset), int(b-1+offset)] for a, b in edges.reshape(-1, 2) if b-a >= minimum]


def summarize(ref, test, start, end):
    # Exclude the transition into this shot and never look into the next one.
    a, b = (np.array([r['delta'] for r in rows[start+1:end]]) for rows in (ref, test))
    if not len(a):
        return {}
    active = a >= 2
    frozen = active & (b < .5)
    peak = int(a.argmax())
    lo, hi = max(0, peak-4), min(len(b), peak+5)
    match = int(b[lo:hi].argmax()) + lo
    strong = a[peak] >= 8
    found = strong and b[match] >= max(2, .25*a[peak])
    flags = []
    if frozen.sum() >= 2:
        flags.append("freeze")
    if active.sum() >= 3 and b[active].sum() < .5*a[active].sum():
        flags.append("weak")
    if strong and not found:
        flags.append("missing_peak")
    elif found and abs(match-peak) >= 2:
        flags.append("peak_offset")
    return dict(active=int(active.sum()), frozen=int(frozen.sum()), freeze_ranges=ranges(frozen, start+1, 1),
                ref_mean=round(float(a.mean()), 3), mean=round(float(b.mean()), 3),
                ref_peak=start+1+peak if strong else None, nearby_peak=start+1+match if found else None,
                peak_ratio=round(float(b[match]/a[peak]), 3) if strong else None, flags=flags)


def displacement(rows, start, end):
    first, last = rows[start], rows[end]
    def dx(key):
        if first[key] is None or last[key] is None:
            return None
        return round(last[key][0] - first[key][0], 2)
    return dict(dark_pp=round(last['dark_pct'] - first['dark_pct'], 2),
                moon_dx=dx('moon'), figure_dx=dx('figure'))


def flight_check(clips, start, end):
    shifts = [displacement(rows, start, end) for rows in clips]
    findings = []
    for shift in shifts[1:]:
        flags = {}
        for key, baseline in shifts[0].items():
            value = shift[key]
            if baseline is None or value is None:
                flags[key] = 'unobserved'
            elif abs(baseline) >= 5:
                if value * baseline < 0 and abs(value) >= 2:
                    flags[key] = 'opposite'
                elif abs(value) < abs(baseline) * .5:
                    flags[key] = 'weak'
                elif abs(value) > abs(baseline) * 1.5:
                    flags[key] = 'excess'
        findings.append(flags)
    return dict(start=start, end=end, shifts=shifts, findings=findings)


def audit(reference, candidates, plan, flight=None):
    clock, count = plan['fps'], plan['totalFrames']
    spans = [(s['shotId'], s['startFrame'], s['endFrameExclusive']) for s in plan['shots']]
    if flight and not 0 <= flight[0] < flight[1] <= count:
        raise ValueError("Invalid flight range")
    cursor = 0
    for name, start, end in spans:
        if start != cursor or end <= start:
            raise ValueError(f"Shot plan gap or overlap at {name}")
        cursor = end
    if cursor != count:
        raise ValueError("Shot plan does not cover reference")
    clips = [measure(p, clock, count, flight) for p in [reference, *candidates]]
    shots = []
    for name, start, end in spans:
        shots.append(dict(name=name, start=start, end=end,
                          results=[summarize(clips[0], c, start, end) for c in clips[1:]]))
    check = flight_check(clips, flight[0]+4, flight[0]+26) if flight and flight[1]-flight[0] > 26 else None
    return dict(fps=clock, count=count, shots=shots, clips=clips, flight_check=check,
                files=[p.name for p in [reference, *candidates]], flight=flight)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('reference', type=Path)
    parser.add_argument('candidates', nargs='+', type=Path)
    parser.add_argument('--plan', type=Path, required=True)
    parser.add_argument('--out', type=Path, required=True)
    parser.add_argument('--flight', nargs=2, type=int, help='Moon-shot ROI calibration, start and exclusive end')
    args = parser.parse_args()
    report = audit(args.reference, args.candidates, json.loads(args.plan.read_text(encoding='utf-8-sig')), args.flight)
    args.out.mkdir(exist_ok=True, parents=True)
    (args.out/'audit.json').write_text(json.dumps(report, ensure_ascii=False), encoding='utf-8')
    paths = [args.reference, *args.candidates]
    urls = []
    for p in paths:
        try:
            urls.append(quote(Path(os.path.relpath(p, args.out)).as_posix()))
        except ValueError:
            urls.append(p.resolve().as_uri())
    labels = ['原片'] + [f'版本 {i}' for i in range(1, len(paths))]
    if [p.name for p in args.candidates] == ['DS_Homelander_27s_30fps_smooth.mp4', 'DS_Homelander_27s_60fps.mp4']:
        labels = ['原片', '30 fps 版', '60 fps 版']
    page = Path(__file__).with_suffix('.html').read_text(encoding='utf-8')
    page = page.replace('__PATHS__', json.dumps(urls)).replace('__LABELS__', json.dumps(labels))
    page = page.replace('__AUDIT__', json.dumps(report, ensure_ascii=False).replace('<', r'\u003c'))
    (args.out/'review.html').write_text(page, encoding='utf-8')
    for path, results in zip(args.candidates, zip(*(s['results'] for s in report['shots']))):
        print(path.name, sum(r.get('frozen', 0) for r in results), 'frozen transitions')
