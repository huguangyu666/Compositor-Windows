"""Measure motion in a shot relative to an independently selected anchor."""
import cv2 as cv
import numpy as np


def bounds(box, shape):
    x, y, w, h = box
    if min(x, y) < 0 or min(w, h) < 8 or x+w > shape[1] or y+h > shape[0]:
        raise ValueError("Expected an in-frame x,y,width,height box at least 8x8")
    return np.s_[y:y+h, x:x+w]


def residuals(prev, curr, anchor, regions, *, vectors=False):
    """Fit translation, uniform zoom and rotation on anchor edges only."""
    anchor_slice = bounds(anchor, prev.shape)
    slices = {name: bounds(box, prev.shape) for name, box in regions.items()}
    flow = cv.calcOpticalFlowFarneback(prev, curr, None, .5, 4, 25, 4, 7, 1.5, 0)

    def edges(box, sl):
        y, x = np.nonzero(cv.Canny(prev[sl], 35, 80))
        points = np.column_stack((x+box[0], y+box[1])).astype(np.float32)
        return points, flow[sl][y, x]

    p, delta = edges(anchor, anchor_slice)
    unknown = dict.fromkeys(regions)
    if len(p) < 20 or min(np.ptp(p, axis=0)) < 6:
        return unknown
    matrix, mask = cv.estimateAffinePartial2D(p, p+delta, ransacReprojThreshold=1.5)
    if matrix is None or mask.mean() < .55:
        return unknown
    result = {}
    for name, sl in slices.items():
        q, motion = edges(regions[name], sl)
        if len(q) < 12:
            result[name] = None
            continue
        predicted = q @ (matrix[:, :2]-np.eye(2)).T + matrix[:, 2]
        delta = motion-predicted
        magnitude = round(float(np.median(np.linalg.norm(delta, axis=1))), 3)
        result[name] = (magnitude, np.median(delta, axis=0).round(3).tolist()) if vectors else magnitude
    return result


def summarize(reference, candidate, start):
    pairs = [(start+i+1, a, b) for i, (a, b) in enumerate(zip(reference, candidate))
             if a is not None and b is not None]
    active = [(i, a, b) for i, a, b in pairs if a >= 1]
    missed = [i for i, a, b in active if b < .35*a]
    # Keep motion during reference holds separate from weak motion on active beats.
    drift = [i for i, a, b in pairs if a < .25 and b >= 1]
    status = 'insufficient'
    if len(pairs) >= .7*len(reference) and len(active) >= 2:
        status = 'underMotion' if len(missed) >= .5*len(active) else 'review'
    return dict(referencePx=reference, candidatePx=candidate, validPairs=len(pairs),
                missedFrames=missed, holdDriftFrames=drift, status=status)


def compare_vectors(reference, candidate, start):
    """Only compare headings when the median indicates coherent motion."""
    def split(rows):
        return ([r[0] if r else None for r in rows], [r[1] if r else None for r in rows])

    a, av = split(reference)
    b, bv = split(candidate)
    result = summarize(a, b, start)
    opposed = []
    for i, (u, v) in enumerate(zip(av, bv)):
        if u is None or v is None:
            continue
        left, right = np.linalg.norm(u), np.linalg.norm(v)
        if (left >= max(1, .5*a[i]) and right >= max(1, .5*b[i])
                and np.dot(u, v) < -.5*left*right):
            opposed.append(start+i+1)
    result.update(referenceXY=av, candidateXY=bv, opposedFrames=opposed)
    return result


def compare_motion(reference, candidate, windows, count):
    results = []
    for window in windows:
        start, end = window['start'], window['end']
        regions = window['regions']
        if not 0 <= start < end < count or not regions:
            raise ValueError("Expected inclusive frame window within shot and named regions")

        def measure(path):
            cap = cv.VideoCapture(str(path))
            values = {key: [] for key in regions}
            try:
                if start and not cap.set(cv.CAP_PROP_POS_FRAMES, start):
                    raise ValueError(f"Cannot seek to frame {start}")
                for i in range(start, end+1):
                    ok, frame = cap.read()
                    if not ok:
                        raise ValueError(f"Cannot read frame {i} from {path}")
                    gray = cv.cvtColor(frame, cv.COLOR_BGR2GRAY)
                    if i > start:
                        row = residuals(prev, gray, window['anchor'], regions, vectors=True)
                        for key, value in row.items():
                            values[key].append(value)
                    prev = gray
            finally:
                cap.release()
            return values

        a, b = measure(reference), measure(candidate)
        results.append(dict(window=window, measurements={
            key: compare_vectors(a[key], b[key], start) for key in regions}))
    return results
