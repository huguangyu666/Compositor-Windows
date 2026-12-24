"""Bake two source-pixel attachments into native transform keys for a cloth layer."""
import cmath
import math


def solve_pair(source, target, size):
    """Map two artwork points to canvas points with a similarity transform."""
    a, b = (complex(*p) for p in source)
    u, v = (complex(*p) for p in target)
    if abs(b-a) < 1e-6 or abs(v-u) < 1e-6:
        raise ValueError('Both pairs must contain distinct points')
    factor = (v-u)/(b-a)
    center = u + (complex(*size)/2-a)*factor
    if not (.001 <= abs(factor) <= 1000 and abs(center.real) <= 1e6 and abs(center.imag) <= 1e6):
        raise ValueError('Attachment exceeds native transform limits')
    return center.real, center.imag, abs(factor), math.degrees(cmath.phase(factor))


def bind_pair(track, size, source, targets):
    """targets maps each active frame to two evaluated canvas points. Preserve opacity and mesh."""
    if track.get('pinAttachment') or track.get('media') or track.get('motionEffects'):
        raise ValueError('Use an independent raster or cloth track without motion effects')
    if any(not (0 <= x < size[0] and 0 <= y < size[1]) for x, y in source):
        raise ValueError('Attachment outside source artwork')
    channels = {k: [] for k in ('positionX', 'positionY', 'scaleX', 'scaleY', 'rotation')}
    previous = None
    for i in range(track['inFrame'], track['outFrame']):
        x, y, scale, angle = solve_pair(source, targets[i], size)
        if previous is not None:
            angle = previous + math.remainder(angle-previous, 360)
        previous = angle
        for keys, value in zip(channels.values(), (x, y, scale, scale, angle)):
            keys.append(dict(frame=i, value=value, interpolation='linear'))
    track.update(channels)
