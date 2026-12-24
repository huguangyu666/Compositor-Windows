"""Solve sparse native timeline keys from time-aligned observations, no video synthesis."""
import argparse
import json
from pathlib import Path

import numpy as np


def fit_segment(values, tolerance, smooth=2.0):
    """Robust acceleration penalty, followed by a bounded piecewise linear fit."""
    valid = np.isfinite(values).all(axis=1)
    if not valid[0] or not valid[-1] or valid.sum() < 2:
        raise ValueError("Two measured endpoints required")
    n = len(values)
    d = np.diff(np.eye(n), n=2, axis=0)
    penalty = smooth * d.T @ d
    weights = valid.astype(float)
    data = np.nan_to_num(values)
    for _ in range(5):
        curve = np.linalg.solve(np.diag(weights) + penalty, weights[:, None]*data)
        residual = np.linalg.norm(curve-data, axis=1)
        weights = valid / np.maximum(1, residual / (2*tolerance))
    keys = {0, n-1}
    pending = [(0, n-1)]
    while pending:
        a, b = pending.pop()
        line = np.linspace(curve[a], curve[b], b-a+1)
        error = np.linalg.norm(curve[a:b+1]-line, axis=1)
        i = int(error.argmax()) + a
        if error[i-a] > tolerance:
            keys.add(i)
            pending.extend([(a, i), (i, b)])
    return [(i, np.round(curve[i], 4).tolist()) for i in sorted(keys)]


def solve(values, tolerance, max_gap=3):
    if not np.isfinite(tolerance) or tolerance <= 0 or max_gap < 0:
        raise ValueError("Invalid fit tolerance or gap")
    indices = np.flatnonzero(np.isfinite(values).all(axis=1))
    result = []
    for group in np.split(indices, np.flatnonzero(np.diff(indices) > max_gap+1)+1):
        if len(group) < 2:
            continue
        a, b = map(int, (group[0], group[-1]))
        keys = fit_segment(values[a:b+1], tolerance)
        result.append([(a+i, v) for i, v in keys])
    return result


def sample(segments, shape):
    result = np.full(shape, np.nan)
    for keys in segments:
        time, points = zip(*keys)
        frames = np.arange(time[0], time[-1]+1)
        for j, channel in enumerate(zip(*points)):
            result[frames, j] = np.interp(frames, time, channel)
    return result


def validate(values, baseline, tolerance):
    # Blocked cross-validation. Every interior pair is withheld in one fold.
    # Do not extrapolate across unsupported edges or long occlusions.
    withheld = np.zeros(len(values), dtype=bool)
    guess = np.full_like(values, np.nan)
    for first in range(1, len(values)-1, 2):
        block = slice(first, min(first+2, len(values)-1))
        train = values.copy()
        train[block] = np.nan
        withheld[block] = True
        guess[block] = sample(solve(train, tolerance), values.shape)[block]
    valid = withheld & np.isfinite(values).all(1) & np.isfinite(guess).all(1) & np.isfinite(baseline).all(1)
    def error(pred):
        distances = np.linalg.norm(pred[valid]-values[valid], axis=1)
        if not len(distances):
            return None
        return dict(mean=round(float(distances.mean()), 3), worst=round(float(distances.max()), 3))
    return dict(held=int(withheld.sum()), scored=int(valid.sum()), indices=np.flatnonzero(valid).tolist(),
                solved=error(guess), baseline=error(baseline))


def read_track(rows, name):
    dim = 1 if name == 'dark_pct' else 2
    return np.array([np.atleast_1d(r[name]) if r[name] is not None else [np.nan]*dim
                     for r in rows], dtype=float)


def solve_audit(data, first, last, candidate):
    if not (0 < candidate < len(data['clips'])):
        raise ValueError("Choose a candidate other than the reference")
    if not data.get('flight') or not (data['flight'][0] <= first < last <= data['flight'][1]):
        raise ValueError("Select a measured interval within the calibrated shot")
    tracks = {}
    for name, tolerance in [('moon', 1.0), ('figure', 1.5), ('dark_pct', .55)]:
        ref, base = [read_track(data['clips'][index][first:last+1], name) for index in (0, candidate)]
        segments = solve(ref, tolerance)
        stats = validate(ref, base, tolerance)
        stats['indices'] = [first+i for i in stats['indices']]
        tracks[name] = dict(units='percentage_points' if name == 'dark_pct' else 'px',
                            missing=(first+np.flatnonzero(~np.isfinite(ref).all(1))).tolist(),
                            validation=stats, segments=[[
                                dict(frame=first+i, values=dict(coverage=v[0]) if name == 'dark_pct'
                                     else dict(positionX=v[0], positionY=v[1]), interpolation='linear')
                                for i, v in keys] for keys in segments])
    return dict(version=1, source=data['files'][0], baseline=data['files'][candidate],
                fps=data['fps'], size=[640, 360], first=first, last=last, tracks=tracks)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('audit', type=Path)
    parser.add_argument('--first', type=int, required=True)
    parser.add_argument('--last', type=int, required=True)
    parser.add_argument('--candidate', type=int, default=2)
    parser.add_argument('--out', type=Path, required=True)
    args = parser.parse_args()
    data = json.loads(args.audit.read_text(encoding='utf8'))
    result = solve_audit(data, args.first, args.last, args.candidate)
    args.out.mkdir(exist_ok=True, parents=True)
    (args.out/'solution.json').write_text(json.dumps(result, indent=2, allow_nan=False), encoding='utf8')
    for name, track in result['tracks'].items():
        print(name, [len(s) for s in track['segments']], track['validation'])
