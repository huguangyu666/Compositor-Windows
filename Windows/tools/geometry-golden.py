"""Line-for-line mirror of the Mac's Camera Raw geometry math, used only to produce goldens for the port's tests.

What this can and cannot claim, and why:

  Compositor/Document/CameraRawGeometryCalibration.swift:25-172  the settings, normalize, adjusts,
                                                                 effectiveCorrections, guidedCorrections,
                                                                 outputCorners
  Compositor/Document/CameraRaw.swift:234-236                    geometry replaces the source BEFORE calibration
  Compositor/Rendering/BrushPixels.c:3                           brush_alpha_bounds
  Compositor/Document/CameraRawGeometryCalibration.swift:84-99   the Constrain Crop branch

The corners and the crop arithmetic are pure double/integer math, so they are locked number for number. The
pixels are not: the Mac hands the corners to Core Image's CIPerspectiveTransform, and this machine has neither
Core Image nor a Mac to run it on. The port warps with its own inverse-homography sampler, so the only pixel
claim here is the one a sampler cannot get wrong -- a whole-pixel translation, which every sampler reproduces
exactly. Everything else about the pixels is asserted in the port as a direction, not a byte.
"""
import math


def clamp(v, lo, hi, fallback):
    if v != v or v in (float('inf'), float('-inf')):
        return fallback
    return min(hi, max(lo, v))


TONE = (-100.0, 100.0)
ROTATE = (-45.0, 45.0)
DEFAULTS = dict(upright='Off', projection='Perspective', vertical=0.0, horizontal=0.0, rotate=0.0, aspect=0.0,
                scale=0.0, offset_x=0.0, offset_y=0.0, constrain_crop=False, guides=[])


def normalize(g):
    r = dict(g)
    r['vertical'] = clamp(r['vertical'], *TONE, 0.0)
    r['horizontal'] = clamp(r['horizontal'], *TONE, 0.0)
    r['rotate'] = clamp(r['rotate'], *ROTATE, 0.0)
    r['aspect'] = clamp(r['aspect'], *TONE, 0.0)
    r['scale'] = clamp(r['scale'], *TONE, 0.0)
    r['offset_x'] = clamp(r['offset_x'], *TONE, 0.0)
    r['offset_y'] = clamp(r['offset_y'], *TONE, 0.0)
    r['guides'] = [d for d in r['guides'] if math.hypot(d[2] - d[0], d[3] - d[1]) > 0.01]
    return r


def adjusts(g):
    uses_guides = g['upright'] == 'Guided' and any(
        math.hypot(d[2] - d[0], d[3] - d[1]) > 0.01 for d in g['guides'])
    return (uses_guides or g['vertical'] != 0 or g['horizontal'] != 0 or g['rotate'] != 0 or g['aspect'] != 0
            or g['scale'] != 0 or g['offset_x'] != 0 or g['offset_y'] != 0)


def guided_corrections(guides):
    """(vertical, horizontal, rotate) read off the guide lines, CameraRawGeometryCalibration.swift:112-132."""
    if not guides:
        return 0.0, 0.0, 0.0
    first = guides[0]
    dx, dy = first[2] - first[0], first[3] - first[1]
    length = math.hypot(dx, dy)
    if length <= 1e-4:
        return 0.0, 0.0, 0.0
    angle = math.atan2(dy, dx) * 180 / math.pi
    rotate = -angle
    if rotate > 45:
        rotate -= 90
    elif rotate < -45:
        rotate += 90
    vertical = horizontal = 0.0
    if len(guides) > 1:
        second = guides[1]
        sx, sy = second[2] - second[0], second[3] - second[1]
        if math.hypot(sx, sy) > 1e-4:
            a2 = math.atan2(sy, sx) * 180 / math.pi
            vertical = 0.0 if abs(a2) <= 45 else (25.0 if a2 > 0 else -25.0)
            horizontal = (25.0 if a2 > 0 else -25.0) if abs(a2) <= 45 else 0.0
    return vertical, horizontal, rotate


def effective_corrections(g):
    if g['upright'] == 'Off':
        return g['vertical'], g['horizontal'], g['rotate']
    gv, gh, gr = guided_corrections(g['guides'])
    return g['vertical'] + gv, g['horizontal'] + gh, g['rotate'] + gr


def output_corners(g, width, height, vertical, horizontal, rotation):
    """Core Image corner positions with y upward from the bottom (:135-172)."""
    w, h = float(width), float(height)
    strength = 1.0 if g['projection'] == 'Perspective' else 0.55
    v = vertical / 100 * w * 0.18 * strength
    hz = horizontal / 100 * h * 0.18 * strength
    aspect_scale = 1 + g['aspect'] / 200
    zoom = 1 + g['scale'] / 100
    shift_x = g['offset_x'] / 100 * w * 0.15
    shift_y = g['offset_y'] / 100 * h * 0.15
    tl = (-v + shift_x, h + shift_y)
    tr = (w + v + shift_x, h + shift_y)
    br = (w + hz + shift_x, -shift_y)
    bl = (-hz + shift_x, -shift_y)
    center = (w / 2 + shift_x, h / 2 + shift_y)
    radians = rotation * math.pi / 180

    def rotated(p):
        dx, dy = p[0] - center[0], p[1] - center[1]
        cosine, sine = math.cos(radians), math.sin(radians)
        return (center[0] + dx * cosine - dy * sine, center[1] + dx * sine + dy * cosine)

    tl, tr, br, bl = rotated(tl), rotated(tr), rotated(br), rotated(bl)
    if aspect_scale != 1:
        def scaled(p):
            return (center[0] + (p[0] - center[0]) * aspect_scale, center[1] + (p[1] - center[1]) / aspect_scale)

        tl, tr, br, bl = scaled(tl), scaled(tr), scaled(br), scaled(bl)
    if zoom != 1:
        def zoomed(p):
            return (center[0] + (p[0] - center[0]) * zoom, center[1] + (p[1] - center[1]) * zoom)

        tl, tr, br, bl = zoomed(tl), zoomed(tr), zoomed(br), zoomed(bl)
    return [tl, tr, br, bl]


def geometry(g, width, height):
    """The whole Swift side in one call: normalize, corrections, corners."""
    n = normalize({**DEFAULTS, **g})
    if not adjusts(n):
        return None
    vertical, horizontal, rotation = effective_corrections(n)
    return output_corners(n, width, height, vertical, horizontal, rotation)


def show(corners):
    return " ".join(f"({x:.6f}, {y:.6f})" for x, y in corners)


CASES = [
    ("translateOnly", dict(offset_x=20, offset_y=20), 100, 100),
    ("verticalKeystone", dict(vertical=100), 100, 60),
    ("horizontalKeystone", dict(horizontal=-100), 100, 60),
    ("rectilinearHalfStrength", dict(vertical=100, projection='Rectilinear'), 100, 60),
    ("rotatePlus45", dict(rotate=45), 100, 60),
    ("rotateMinus45", dict(rotate=-45), 100, 60),
    ("aspectStretched", dict(aspect=100), 100, 60),
    ("aspectSqueezed", dict(aspect=-100), 100, 60),
    ("scaleZoomOut", dict(scale=-100), 100, 60),
    ("scaleZoomIn", dict(scale=50), 100, 60),
    ("everythingTogether", dict(vertical=30, horizontal=-20, rotate=10, aspect=-25, scale=40,
                                offset_x=-15, offset_y=25), 100, 60),
    ("rotatedThenZoomed", dict(rotate=20, scale=100), 80, 80),
]
print("== outputCorners: top-left, top-right, bottom-right, bottom-left, y upward from the bottom ==")
for name, params, w, h in CASES:
    corners = geometry(params, w, h)
    print(f"{name} {w}x{h} {params} -> {show(corners)}")

print("== the same four corners in the port's own y-down pixel coordinates (y' = height - y) ==")
for name, params, w, h in CASES:
    corners = geometry(params, w, h)
    print(f"{name} y-down -> {show([(x, h - y) for x, y in corners])}")

print("== guidedCorrections, and the corners they produce ==")
GUIDED = [
    # name, upright, manual (vertical, horizontal, rotate), guides (normalized as the Mac's picker files them —
    # y counted down from the top, CameraRaw.swift:601-607), frame
    ("guided-single-level", 'Guided', (0, 0, 0), [(0.1, 0.5, 0.9, 0.52)], (100, 100)),
    ("guided-single-steep", 'Guided', (0, 0, 0), [(0.5, 0.1, 0.52, 0.9)], (100, 100)),
    ("guided-past-forty-five", 'Guided', (0, 0, 0), [(0.0, 0.0, 1.0, 2.0)], (100, 100)),
    ("guided-level-and-vertical", 'Guided', (0, 0, 0), [(0.1, 0.5, 0.9, 0.5), (0.5, 0.1, 0.5, 0.9)], (100, 60)),
    ("guided-level-and-tilted-vertical", 'Guided', (0, 0, 0),
     [(0.1, 0.5, 0.9, 0.5), (0.4, 0.9, 0.6, 0.1)], (100, 60)),
    ("guided-adds-to-manual", 'Guided', (10, -20, 5), [(0.1, 0.5, 0.9, 0.5), (0.5, 0.1, 0.5, 0.9)], (100, 60)),
    ("off-ignores-guides", 'Off', (0, 0, 0), [(0.1, 0.5, 0.9, 0.52)], (100, 100)),
    ("guided-tiny-line-only", 'Guided', (0, 0, 0), [(0.5, 0.5, 0.5001, 0.5)], (100, 100)),
    ("guided-no-lines", 'Guided', (0, 0, 0), [], (100, 100)),
]
for name, upright, manual, guides, (w, h) in GUIDED:
    params = dict(upright=upright, vertical=manual[0], horizontal=manual[1], rotate=manual[2], guides=guides)
    n = normalize({**DEFAULTS, **params})
    corrections = effective_corrections(n)
    corners = None if not adjusts(n) else output_corners(n, w, h, *corrections)
    print(f"{name}: adjusts={adjusts(n)} kept-guides={len(n['guides'])} "
          f"corrections={tuple(round(v, 6) for v in corrections)}")
    if corners:
        print(f"  corners y-down -> {show([(x, h - y) for x, y in corners])}")

print("== the guard the Swift puts in front of all of it ==")
print("zero is not an adjustment:", adjusts(normalize({**DEFAULTS})))
print("constrainCrop alone is not:", adjusts(normalize({**DEFAULTS, 'constrain_crop': True})))
print("projection alone is not:", adjusts(normalize({**DEFAULTS, 'projection': 'Rectilinear'})))
print("offset alone is:", adjusts(normalize({**DEFAULTS, 'offset_x': 1})))
print("rotate clamps to +/-45:", normalize({**DEFAULTS, 'rotate': 90})['rotate'],
      normalize({**DEFAULTS, 'rotate': -90})['rotate'], "NaN ->", normalize({**DEFAULTS, 'rotate': float('nan')})['rotate'])
print("vertical clamps to +/-100:", normalize({**DEFAULTS, 'vertical': 400})['vertical'])

print("== guidedCorrections (the next slice, recorded now) ==")
GUIDES = [
    ("single level line", [(0.1, 0.5, 0.9, 0.52)]),
    ("single steep line", [(0.5, 0.1, 0.52, 0.9)]),
    ("line past 45 folds back", [(0.0, 0.0, 1.0, 2.0)]),
    ("level plus vertical", [(0.1, 0.5, 0.9, 0.5), (0.5, 0.1, 0.5, 0.9)]),
    ("level plus steep right", [(0.1, 0.5, 0.9, 0.5), (0.4, 0.9, 0.6, 0.1)]),
    ("tiny first line ignored", [(0.5, 0.5, 0.5001, 0.5)]),
    ("no guides", []),
]
for name, guides in GUIDES:
    print(f"{name}: (vertical, horizontal, rotate) = {guided_corrections(guides)}")

print("== brush_alpha_bounds on a 100x100 frame carrying a (+3,+3) translation ==")


def alpha_bounds(pixels, width, height, stride):
    """AdjustPixels.c:3 BrushPixels.c:3 — memory order, rows scanned top first."""
    left, right, top, bottom = width, 0, height, 0
    for y in range(height):
        row = y * stride
        first = 0
        while first < width and pixels[row + first * 4 + 3] == 0:
            first += 1
        if first == width:
            continue
        last = width
        while last > first and pixels[row + (last - 1) * 4 + 3] == 0:
            last -= 1
        left = min(left, first)
        right = max(right, last)
        top = min(top, y)
        bottom = y + 1
    return [left if right else 0, top if right else 0, right, bottom]


frame = [0] * (100 * 100 * 4)
for y in range(3, 100):
    for x in range(3, 100):
        at = (y * 100 + x) * 4
        frame[at:at + 4] = [200, 60, 220, 255]
print("bounds of a (+3,+3) shifted full frame:", alpha_bounds(frame, 100, 100, 400))
empty = [0] * (100 * 100 * 4)
print("bounds of nothing:", alpha_bounds(empty, 100, 100, 400))


def constrain_crop(bounds, width, height):
    """CameraRawGeometryCalibration.swift:90-97 — the rect, the gate, the fit and where it lands."""
    crop = (bounds[0], bounds[1], bounds[2] - bounds[0], bounds[3] - bounds[1])
    if not (crop[2] >= 1 and crop[3] >= 1 and (crop[2] < width or crop[3] < height)):
        return None
    scale = min(width / crop[2], height / crop[3])
    draw = ((width - crop[2] * scale) / 2, (height - crop[3] * scale) / 2, crop[2] * scale, crop[3] * scale)
    return crop, scale, draw


print("crop/fit for that frame:", constrain_crop(alpha_bounds(frame, 100, 100, 400), 100, 100))
print("crop/fit when nothing moved:", constrain_crop([0, 0, 100, 100], 100, 100))
print("crop/fit on an empty frame:", constrain_crop(alpha_bounds(empty, 100, 100, 400), 100, 100))
print("crop/fit for a thin band:", constrain_crop([10, 20, 90, 30], 100, 100))

print("== the whole-pixel translation the port must reproduce byte for byte ==")
print("offset_x=20 offset_y=20 on 100x100: shiftX =", 20 / 100 * 100 * 0.15, " shiftY =", 20 / 100 * 100 * 0.15)
print("offset_x=10 on 100x100: shiftX =", 10 / 100 * 100 * 0.15, "(not whole: no byte claim)")
