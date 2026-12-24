"""Read a compact comparison request on stdin and return JSON without frame dumps."""
import json
import math
from pathlib import Path
import sys

import cv2 as cv
import numpy as np

if __name__ == '__main__':
    sys.path.insert(0, str(Path(__file__).resolve().parent))
from shot_coach import analyze, corrections
from shot_motion import bounds, compare_motion


def transform(prev, curr, size):
    """Dominant feature motion, not necessarily camera motion."""
    # Suppress high-frequency texture that aliases under subpixel resampling.
    prev, curr = (cv.GaussianBlur(image, (5, 5), 1) for image in (prev, curr))
    points = cv.goodFeaturesToTrack(prev, 250, .01, 5)
    if points is None or len(points) < 8:
        return None
    dest, status, err = cv.calcOpticalFlowPyrLK(prev, curr, points, None)
    good = (status.ravel() == 1) & (err.ravel() < 18)
    if good.sum() < max(8, .45*len(points)):
        return None
    matrix, mask = cv.estimateAffinePartial2D(points[good], dest[good], ransacReprojThreshold=1.5)
    if matrix is None or mask.mean() < .6:
        return None
    a, b = matrix[:, 0]
    center = np.array(prev.shape[::-1])/2
    shift = (matrix @ [*center, 1]-center)*size/(2*center)
    return dict(xy=shift.round(2).tolist(), zoom=round(math.hypot(a, b), 5),
                degrees=round(math.degrees(math.atan2(b, a)), 3))


def measure(path, options):
    images, motion = [], []

    def observe(frame):
        h, w = frame.shape[:2]
        scale = min(1, 384/max(w, h))
        small = cv.resize(frame, (max(1, round(w*scale)), max(1, round(h*scale))), interpolation=cv.INTER_AREA)
        gray = cv.cvtColor(small, cv.COLOR_BGR2GRAY)
        motion.append(transform(images[-1][1], gray, [w, h]) if images else None)
        images.append((small, gray))

    clip = analyze(path, observe=observe, max_frames=120, **options)
    changes = [row['change'] for row in clip['frames']]
    cuts = [i for i, value in enumerate(changes) if value > max(18, 3*np.median(changes))
            and value == max(changes[max(0, i-2):i+3])]
    for i in cuts:
        motion[i] = None
    return clip, images, dict(cutCandidates=cuts, dominantMotion=motion, holds=clip['holds'])


def edge_error(first, second):
    a, b = (cv.Canny(gray, 45, 110) for gray in (first, second))
    count = cv.countNonZero(a)+cv.countNonZero(b)
    if not count:
        return 0
    kernel = np.ones((3, 3), np.uint8)
    missed = sum(cv.countNonZero(cv.subtract(x, cv.dilate(y, kernel))) for x, y in [(a, b), (b, a)])
    return round(missed/count, 5)


def local_changes(a, b, size, cuts):
    """Find mismatched temporal activity without assuming a rigid anchor."""
    cols, rows = 8, 5
    width, height = size
    peaks = []
    for i in range(1, len(a)):
        if i in cuts:
            continue
        def energy(images):
            delta = cv.absdiff(images[i][0], images[i-1][0]).mean(axis=2)
            return cv.resize(delta, (cols, rows), interpolation=cv.INTER_AREA)

        ref, trial = energy(a), energy(b)
        error = np.abs(ref-trial)
        y, x = map(int, np.unravel_index(error.argmax(), error.shape))
        if error[y, x] < 2:
            continue
        left, top = x*width//cols, y*height//rows
        box = [left, top, (x+1)*width//cols-left, (y+1)*height//rows-top]
        kind = ('holdDrift' if ref[y, x] < 1 else 'missedChange' if trial[y, x] < 1
                else 'excessChange' if trial[y, x] > ref[y, x] else 'weakChange')
        peaks.append(dict(frame=i, box=box, kind=kind, referenceChange=round(float(ref[y, x]), 2),
                          candidateChange=round(float(trial[y, x]), 2)))
    return sorted(peaks, key=lambda p: -abs(p['candidateChange']-p['referenceChange']))


def check_windows(windows, clip):
    if not isinstance(windows, list) or len(windows) > 4:
        raise ValueError('Use at most four motion windows')
    for window in windows:
        start, end, regions = window['start'], window['end'], window['regions']
        if (type(start) != int or type(end) != int or not 0 <= start < end < len(clip['frames'])
                or not isinstance(regions, dict) or not 1 <= len(regions) <= 8):
            raise ValueError('Expected inclusive frame range and 1..8 named regions')
        for box in [window['anchor'], *regions.values()]:
            if not isinstance(box, list) or len(box) != 4 or any(type(x) != int for x in box):
                raise ValueError('Expected integer pixel boxes')
            bounds(box, clip['size'][::-1])


def project_layers(path, clip, names):
    doc = json.loads((Path(path)/'manifest.json').read_text(encoding='utf-8-sig'))
    timeline = doc['timeline']
    if ([doc['width'], doc['height']] != clip['size'] or timeline['durationFrames'] != len(clip['frames'])
            or abs(timeline['framesPerSecond']-clip['fps']) > .001):
        raise ValueError('Project canvas or clock differs from render')
    result = {}
    for name in sorted(names):
        layers = [x for x in doc['layers'] if x['name'] == name]
        if len(layers) != 1 or not layers[0].get('isVisible', True):
            raise ValueError(f'Missing, hidden or ambiguous layer: {name}')
        uid = layers[0]['id']
        tracks = [t for t in timeline['tracks'] if t['layerID'] == uid]
        result[name] = dict(layerID=uid, spans=[[t['inFrame'], t['outFrame']] for t in tracks],
                            channels=sorted({k for t in tracks for k, v in t.items()
                                             if isinstance(v, list) and v and isinstance(v[0], dict) and 'frame' in v[0]}))
    return result


def feedback(args):
    options = dict(threshold=args.get('threshold', 90), light=args.get('light', False),
                   focus=args.get('focus', [.5, .5]))
    if (type(options['threshold']) != int or not 0 <= options['threshold'] <= 255
            or type(options['light']) != bool or len(options['focus']) != 2
            or not all(type(v) in (int, float) and 0 <= v <= 1 for v in options['focus'])):
        raise ValueError('Expected threshold 0..255, boolean light and normalized focus [x,y]')
    ref, a, ref_motion = measure(args['reference'], options)
    trial, b, trial_motion = measure(args['candidate'], options)
    rows = corrections(ref, trial)
    windows = args.get('windows', [])
    check_windows(windows, ref)
    subject = args.get('subjectLayer')
    names = {name for w in windows for name in w['regions']}
    if subject is not None:
        if not args.get('projectPath'):
            raise ValueError('subjectLayer requires projectPath')
        names.add(subject)
    layers = project_layers(args['projectPath'], ref, names) if args.get('projectPath') else {}
    cuts = set(ref_motion['cutCandidates'] + trial_motion['cutCandidates'])
    for i, row in enumerate(rows):
        row['colorMAE'] = round(float(cv.absdiff(a[i][0], b[i][0]).mean()), 3)
        row['edgeMismatch'] = edge_error(a[i][1], b[i][1])
        row['reviewOnly'] = bool(i in cuts or row.get('clipped') or 'untracked' in row)
        if subject:
            spans = layers[subject]['spans']
            if spans and not any(lo <= i < hi for lo, hi in spans):
                row['reviewOnly'] = True
                row['inactive'] = True
        if 'delta' in row:
            row['bandDelta'] = [[round(x-y, 1) for x, y in zip(r, t)] if r and t else None
                                for r, t in zip(ref['frames'][i]['subject']['bands'], trial['frames'][i]['subject']['bands'])]
    local = compare_motion(args['reference'], args['candidate'], windows, len(rows))
    for entry in local:
        w = entry['window']
        entry['cutCandidatesInside'] = sorted(i for i in cuts if w['start'] < i <= w['end'])
    metrics = ('colorMAE', 'edgeMismatch', 'changeError')
    worst = {k: sorted([r['frame'] for r in rows if r[k]], key=lambda i: -abs(rows[i][k]))[:6]
             for k in metrics}
    grids = {}
    if args.get('projectPath'):
        for i in sorted({f for frames in worst.values() for f in frames[:3]}):
            diff = cv.absdiff(a[i][0], b[i][0]).mean(axis=2)
            grids[str(i)] = cv.resize(diff, (48, 27), interpolation=cv.INTER_AREA).round(3).ravel().tolist()
    return dict(size=ref['size'], fps=ref['fps'], frames=len(rows), reference=ref_motion, candidate=trial_motion,
                meanAbsolute={k: round(float(np.mean([abs(r[k]) for r in rows])), 5) for k in metrics},
                worstFrames=worst, differenceGrids=grids, subjectLayer=subject, layers=layers, corrections=rows, localMotion=local,
                localChangePeaks=local_changes(a, b, ref['size'], cuts),
                limitations=['Dominant motion can follow the subject. Cuts are estimates.',
                             'Check foreground identity. Band deltas measure silhouette, not joints.',
                             'Layer names are caller mappings. Review cuts and clipping before edits.'])


if __name__ == '__main__':
    try:
        print(json.dumps(feedback(json.load(sys.stdin)), allow_nan=False))
    except (ValueError, KeyError, TypeError, OSError, cv.error) as exc:
        sys.exit(str(exc))
