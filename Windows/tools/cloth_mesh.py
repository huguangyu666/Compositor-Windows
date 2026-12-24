"""Bake a pinned, wind-driven sheet into a native v13 raster track."""
import base64
import math

import numpy as np


def _cross(u, v):
    return u[..., 0]*v[..., 1] - u[..., 1]*v[..., 0]


def _minimum_area(rest, poses, triangles):
    """Signed area ratio over continuous linear interpolation, including wrap."""
    def edges(points):
        p, q, r = (points[..., i, :] for i in triangles.T)
        return q-p, r-p

    area = _cross(*edges(rest))
    u, v = edges(poses.astype(float))
    du, dv = np.roll(u, -1, axis=0)-u, np.roll(v, -1, axis=0)-v
    a = _cross(du, dv)/area
    b = (_cross(u, dv)+_cross(du, v))/area
    c = _cross(u, v)/area
    t = np.clip(np.divide(-b, 2*a, out=np.zeros_like(a), where=a > 0), 0, 1)
    return float(np.minimum(c, (a*t+b)*t+c).min())


def cloth_mesh(width, height, *, seconds=1.5, amplitude=.08, waves=1.0,
               curl=.3, inertia=.3, pin=.1, direction=1, controls=None, gust=0.0, gust_phase=.48, gust_width=.12):
    """Source pixels, cycle seconds, amplitude as width fraction, pin as top fraction."""
    if (any(type(n) is not int or not 1 <= n <= 30000 for n in (width, height))
            or width*height > 200_000_000):
        raise ValueError('Invalid source dimensions')
    if not (.25 <= seconds <= 60 and 0 <= amplitude <= .5 and .1 <= waves <= 4
            and 0 <= curl <= 1 and 0 <= inertia <= 1 and 0 <= pin <= .9
            and direction in (-1, 1) and 0 <= gust <= 1 and 0 < gust_width <= .5
            and 0 <= gust_phase < 1):
        raise ValueError('Invalid cloth settings')

    cols, rows, count = 17, 25, 32
    y, x = np.mgrid[0:1:complex(rows), 0:1:complex(cols)].reshape(2, -1)
    rest = np.column_stack((x*width, y*height)).astype('<f4').astype(float)
    cells = np.arange(rows*cols).reshape(rows, cols)[:-1, :-1].ravel()
    triangles = (cells[:, None] + [0, 1, cols, 1, cols+1, cols]).reshape(-1, 3)
    free = np.maximum(0, (y-pin)/(1-pin))
    edge = 2*x-1
    samples = np.arange(count)/count
    time = samples[:, None]*math.tau
    travel = np.zeros((count, len(x), 2))
    if controls is not None:
        keys = np.asarray(controls, dtype=float)
        if (keys.ndim != 2 or keys.shape[1] != 6 or not 2 <= len(keys) <= count
                or not np.isfinite(keys).all() or np.any(keys[0] != 0)
                or np.any(np.diff(keys[:, 0]) <= 0) or keys[-1, 0] >= 1
                or np.max(np.abs(keys[:, 1:5])) > 1 or np.max(np.abs(keys[:, 5])) > 32):
            raise ValueError('Expected 2-32 increasing cloth controls starting at rest')
        lx, rx, ly, ry, wind = (np.interp(samples, keys[:, 0], values)[:, None]
                                for values in keys[:, 1:].T)
        time = wind*math.tau
        # Ease away from the seam. Move each half independently about the center.
        left, right = np.maximum(-edge, 0), np.maximum(edge, 0)
        weight = 1-(1-free)**3
        travel[..., 0] = width*weight*(left*lx+right*rx)
        travel[..., 1] = height*weight*(left*ly+right*ry)
    phase = math.tau*(waves*free + .16*edge)
    # First-order drag delays the free end more than the attachment.
    lag = inertia*free*2
    def wave(harmonic, offset):
        angle = harmonic*(time-phase)+offset-np.arctan(harmonic*lag)
        response = np.sin(angle)/np.hypot(1, harmonic*lag)
        return response-response[:1]

    sway = direction*wave(1, 0)
    ripple = wave(2, 1.1+edge)
    dx = sway + curl*.35*edge*ripple
    dy = .18*wave(1, 1.3) + curl*(edge**2+.25*free)*ripple
    offset = np.stack((dx*width, dy*height), axis=-1)*free[:, None]**1.2
    if gust:
        # A periodic pressure pulse travels from the attachment toward the free edge.
        # The wrapped Gaussian keeps the cycle seam continuous while the sine term
        # produces one expansion followed by a recoil instead of random edge jitter.
        phase_delta = ((samples[:, None] - gust_phase + .5) % 1.0) - .5
        pulse = np.exp(-.5 * (phase_delta / gust_width) ** 2)
        pulse *= np.sin(math.tau * (phase_delta / max(gust_width, .02)) * .5)
        travel_wave = pulse * free[None, :] ** 1.35
        offset[..., 0] += direction * gust * width * travel_wave * (.62 + .38 * edge[None, :])
        offset[..., 1] += gust * height * travel_wave * (.12 + .18 * edge[None, :] ** 2)
        offset -= offset[:1]
    # Limit displacement before any face can flip, even between sampled poses.
    # Preserve authored travel first, then spend the remaining area budget on ripples.
    for _ in range(32):
        if _minimum_area(rest, (rest+travel).astype('<f4'), triangles) >= .22:
            break
        travel *= .85
    for _ in range(48):
        poses = (rest+travel+offset*amplitude).astype('<f4')
        if _minimum_area(rest, poses, triangles) >= .205:
            break
        amplitude *= .8
    else:
        raise ValueError('Unable to bake a nonfolding sheet')
    return dict(width=width, height=height, cycleSeconds=seconds,
                vertices=rest.ravel().tolist(), triangles=triangles.ravel().tolist(),
                pinnedVertices=np.flatnonzero(free == 0).tolist(), poseCount=count,
                poses=base64.b64encode(poses.tobytes()).decode('ascii'))
