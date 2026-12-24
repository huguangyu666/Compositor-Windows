"""Frame-accurate shot, camera, light and sound helpers for external Python agents.

Use zero-based edit frames. Blender binding is lazy so audio jobs use the same timeline.
"""
from bisect import bisect_right
from math import cos, sin, radians, isfinite


class Timeline:
    def __init__(self, frames, fps, cuts=(), events=None):
        if type(frames) is not int or frames < 1 or not isfinite(fps) or fps <= 0:
            raise ValueError("Expected a positive frame count and fps")
        self.frames, self.fps = frames, fps
        self._edges = (0, *cuts, frames)
        if any(type(b) is not int or b <= a for a, b in zip(self._edges, self._edges[1:])):
            raise ValueError("Cuts must be strictly increasing interior frame numbers")
        self.events = dict(events or {})
        for name in self.events:
            self.frame(name)

    @property
    def cuts(self):
        return list(self._edges[1:-1])

    def frame(self, event, offset=0):
        f = self.events[event] if isinstance(event, str) else event
        if type(f) is not int or type(offset) is not int or not 0 <= f + offset < self.frames:
            raise ValueError("Cue outside timeline or non-integer frame")
        return f + offset

    def sample(self, event, rate=48000, offset=0):
        if type(rate) is not int or rate <= 0:
            raise ValueError("Expected positive integer sample rate")
        return round(self.frame(event, offset) * rate / self.fps)

    def shot(self, f):
        self.frame(f)
        i = bisect_right(self._edges, f) - 1
        start, end = self._edges[i:i+2]
        n = end - start
        return i, f-start, n, (f-start)/max(1, n-1)

    def markers(self, scene, first=1):
        for i, start in enumerate(self._edges[:-1]):
            scene.timeline_markers.new(f"Shot {i+1:02d}", frame=first+start)
        for name, f in self.events.items():
            scene.timeline_markers.new(name, frame=first+f)


def ramp(f, start, end, mode="smooth"):
    """Clamped progress. Slam accelerates through center with short tails."""
    if end <= start:
        raise ValueError("Ramp must have positive duration")
    t = min(1.0, max(0.0, (f-start)/(end-start)))
    if mode == "linear":
        return t
    if mode == "smooth":
        return t*t*(3-2*t)
    if mode == "smoother":
        return t**3*(10+t*(6*t-15))
    if mode == "in":
        return t**3
    if mode == "out":
        return 1-(1-t)**3
    if mode == "slam":
        return t**4/(t**4+(1-t)**4)
    raise ValueError(f"Unknown ramp mode {mode}")


def retime(f, knots, mode="linear"):
    """Map output time to source time. Equal source values hold, decreasing values reverse."""
    if not knots or any(b[0] <= a[0] for a, b in zip(knots, knots[1:])):
        raise ValueError("Expected increasing output times")
    for (a, x), (b, y) in zip(knots, knots[1:]):
        if f <= b:
            return x + (y-x)*ramp(f, a, b, mode)
    return knots[-1][1]


def orbit(target, radius, azimuth, elevation=0):
    """Z-up spherical position in degrees, starting on the negative Y axis."""
    a, e = radians(azimuth), radians(elevation)
    x, y, z = target
    return x+radius*cos(e)*sin(a), y-radius*cos(e)*cos(a), z+radius*sin(e)


def bridge(a, b, t, lift=(0, 0, 0)):
    """Smooth 3D move with a world-space offset at the halfway point."""
    u = ramp(t, 0, 1)
    return tuple(x+(y-x)*u+4*u*(1-u)*h for x, y, h in zip(a, b, lift, strict=True))


def aim(obj, target, roll=0):
    """Orient an unparented Blender camera or light toward a world point."""
    from mathutils import Quaternion, Vector
    direction = Vector(target)-obj.location
    if direction.length == 0:
        raise ValueError("Target coincides with object")
    q = direction.to_track_quat('-Z', 'Y') @ Quaternion((0, 0, 1), radians(roll))
    if obj.rotation_mode == 'QUATERNION':
        obj.rotation_quaternion = q
    elif obj.rotation_mode == 'AXIS_ANGLE':
        axis, angle = q.to_axis_angle()
        obj.rotation_axis_angle = (angle, *axis)
    else:
        obj.rotation_euler = q.to_euler(obj.rotation_mode, obj.rotation_euler)


def pulse(f, hit, attack=2, release=6):
    """Unit envelope for light energy, audio gain or an animated parameter."""
    if attack < 0 or release < 0:
        raise ValueError("Negative envelope duration")
    if f == hit:
        return 1.0
    if f < hit:
        return ramp(f, hit-attack, hit) if attack else 0.0
    return 1-ramp(f, hit, hit+release) if release else 0.0
