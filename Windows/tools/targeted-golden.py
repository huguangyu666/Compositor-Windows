"""CR-e golden: the Color Mixer's targeted points, mirrored line for line from
Compositor/Rendering/AdjustPixels.c:682-814 (rgb_to_hsl, hue_to_rgb, hsl_to_rgb, circular_distance,
point_weight, adjust_camera_raw_curve_color) plus the packing and normalization rules in
Compositor/Document/CameraRawColor.swift:151-221 and the visualize threading in
Compositor/Document/Filters.swift:319-323 and Compositor/Document/CameraRaw.swift:221-246.

This is a second implementation of the same arithmetic, not a run of the Mac: no C or Swift toolchain
exists on this machine, so what a matching number proves is that two independent readings of the source
agree, never that the port equals Core Image.

Only the mixer + point + visualize part of the step is mirrored. The curve LUTs are identity, refine
saturation is 0, and the grading floats are all zero, which the C skips at
`if (w <= 0 || (ws <= 0 && wl == 0)) continue` (AdjustPixels.c:800), so the grade cannot hide in the
numbers. The port's CameraRawEngine applies the same step with the same inputs, so the bytes are
comparable.
"""
import math


def c_round(x):
    """C's round(): true nearest, ties away from zero, which is what AdjustPixels.c:293-296 hands to the buffer.
    Python's own round() is half-to-even and would differ on the exact .5 a dimmed channel can land on.
    Not `floor(x + 0.5)`: that pushes 0.49999999999999994 up to 1 because the sum lands on 1.0. Found by the
    CR-g Core test that disagrees with this file's first version; no number printed below moves with the fix."""
    magnitude = abs(x)
    down = math.floor(magnitude)
    rounded = down + 1 if magnitude - down >= 0.5 else down
    return -rounded if x < 0 and rounded else rounded


def camera_clamp(v):
    return 0.0 if v < 0 else (1.0 if v > 1 else v)


def rgb_to_hsl(r, g, b):
    """AdjustPixels.c:682-693."""
    maxc = max(r, g, b)
    minc = min(r, g, b)
    l = (maxc + minc) * 0.5
    d = maxc - minc
    if d < 1e-6:
        return 0.0, 0.0, l
    s = d / (1.0 - abs(2.0 * l - 1.0))
    if maxc == r:
        h = ((g - b) / d) % 6.0
    elif maxc == g:
        h = (b - r) / d + 2.0
    else:
        h = (r - g) / d + 4.0
    h /= 6.0
    if h < 0:
        h += 1
    return h, s, l


def hue_to_rgb(p, q, t):
    """AdjustPixels.c:695-702."""
    if t < 0:
        t += 1
    if t > 1:
        t -= 1
    if t < 1.0 / 6:
        return p + (q - p) * 6 * t
    if t < 0.5:
        return q
    if t < 2.0 / 3:
        return p + (q - p) * (2.0 / 3 - t) * 6
    return p


def hsl_to_rgb(h, s, l):
    """AdjustPixels.c:704-711."""
    if s <= 1e-6:
        return l, l, l
    q = l * (1 + s) if l < 0.5 else l + s - l * s
    p = 2 * l - q
    return (hue_to_rgb(p, q, h + 1.0 / 3), hue_to_rgb(p, q, h), hue_to_rgb(p, q, h - 1.0 / 3))


def circular_distance(a, b):
    """AdjustPixels.c:713-716 — a and b are both 0…1 turns of the wheel."""
    d = abs(a - b)
    return 1 - d if d > 0.5 else d


MIXER_CENTERS = [0, 30 / 360, 60 / 360, 120 / 360, 180 / 360, 240 / 360, 270 / 360, 300 / 360]


def point_weight(h, s, l, point):
    """AdjustPixels.c:720-729. point is the nine floats of pointFloats: hue, sat, lum, the three
    shifts, then the three ranges. Every half-width is floored at 0.01, and a single negative
    lobe kills the weight — the product is only taken when all three are >= 0."""
    hue_half = max(point[6], 0.01)
    sat_half = max(point[7], 0.01)
    lum_half = max(point[8], 0.01)
    hue_w = 1 - circular_distance(h, point[0]) / hue_half
    sat_w = 1 - abs(s - point[1]) / sat_half
    lum_w = 1 - abs(l - point[2]) / lum_half
    if hue_w < 0 or sat_w < 0 or lum_w < 0:
        return 0.0
    return hue_w * sat_w * lum_w


def normalize_points(points):
    """CameraRawColor.swift:190 `Array(points.prefix(8)).map(\\.normalized)` and :208-220."""
    def one(p):
        hue, sat, lum, hs, ss, ls, hr, sr, lr, visualize = p
        return (clamp(hue, 0, 360, 0) / 360, clamp(sat, 0, 1, 0), clamp(lum, 0, 1, 0),
                clamp(hs, -100, 100, 0) / 100, clamp(ss, -100, 100, 0) / 100, clamp(ls, -100, 100, 0) / 100,
                clamp(hr, 5, 180, 30) / 360, clamp(sr, 0.05, 1, 0.4), clamp(lr, 0.05, 1, 0.4), visualize)
    return [one(p) for p in points[:8]]


def clamp(v, low, high, default):
    """ImageAdjustmentPixels.clamp: not-a-number falls back to the default, otherwise it is limited."""
    if v != v:
        return default
    return low if v < low else (high if v > high else v)


def step(px, mixer, points, visualize):
    """adjust_camera_raw_curve_color's path for one pixel: identity tone and channel LUTs,
    refine 0, grade all zero."""
    alpha = px[3]
    if alpha == 0:
        return tuple(px)
    r, g, b = (min(1.0, px[i] / alpha) for i in range(3))
    h, s, l = rgb_to_hsl(r, g, b)
    source = (h, s, l)
    hue_delta = sat_delta = lum_delta = weight_sum = 0.0
    for i in range(8):
        w = 1 - circular_distance(h, MIXER_CENTERS[i]) / (40.0 / 360)
        if w <= 0:
            continue
        hue_delta += mixer[i] * w * (30.0 / 360)
        sat_delta += mixer[8 + i] * w
        lum_delta += mixer[16 + i] * w * 0.25
        weight_sum += w
    if weight_sum > 1:
        hue_delta /= weight_sum
        sat_delta /= weight_sum
        lum_delta /= weight_sum
    h += hue_delta
    if h < 0:
        h += 1
    if h >= 1:
        h -= 1
    s = camera_clamp(s * (1 + sat_delta))
    l = camera_clamp(l + lum_delta)
    for point in points:
        w = point_weight(h, s, l, point)
        if w <= 0:
            continue
        h += point[3] * w * (30.0 / 360)
        s = camera_clamp(s * (1 + point[4] * w))
        l = camera_clamp(l + point[5] * w * 0.25)
    if h < 0:
        h += 1
    if h >= 1:
        h -= 1
    r, g, b = hsl_to_rgb(h, s, l)
    # AdjustPixels.c:808-810, with Filters.swift:319-323's index: only the selected point whose
    # own visualize flag is on gets a number, and the test reads the *source* hsl, before any delta.
    if 0 <= visualize < len(points) and point_weight(*source, points[visualize]) <= 0.05:
        r *= 0.35
        g *= 0.35
        b *= 0.35
    # AdjustPixels.c:293-297 — each channel is rounded onto the alpha it already has.
    return (int(min(alpha, max(0.0, c_round(r * alpha)))), int(min(alpha, max(0.0, c_round(g * alpha)))),
            int(min(alpha, max(0.0, c_round(b * alpha)))), alpha)


GREEN = (60, 220, 90, 255)
RED = (220, 70, 70, 255)
BLUE = (70, 90, 220, 255)
# 0.35 of an even channel value is an exact rounding tie (0.35 * 70 = 24.5), and a tie's byte depends on
# the last ULP of the curve table the C stores as float32 while this mirror and the port keep doubles.
# The dimming assertions therefore read a pixel whose channels are odd: 24.85, 31.85 and 77.35 are not ties.
DEEP_BLUE = (71, 91, 221, 255)
EMPTY = (0, 0, 0, 0)


def hsl_of(px):
    """What the kernel reads the pixel as (AdjustPixels.c:682-693)."""
    alpha = px[3]
    r, g, b = (px[i] / alpha for i in range(3))
    return rgb_to_hsl(r, g, b)


def picked(px):
    """What the eyedropper files (CameraRaw.swift:609-637): the same hue and the same (max+min)/2 lightness,
    but saturation as chroma over the max channel, not the HSL fraction the kernel compares against. The
    Mac writes that number into the point and reads this one at the pixel, so a point picked on a color is
    not centered on it in the kernel's own space — by a hair, and by design of the original."""
    alpha = px[3]
    r, g, b = (min(1.0, px[i] / alpha) for i in range(3))
    maxc, minc = max(r, g, b), min(r, g, b)
    chroma = maxc - minc
    hue = 0.0
    if chroma > 1e-6:
        segment = ((g - b) / chroma) % 6.0 if maxc == r else ((b - r) / chroma + 2.0 if maxc == g else (r - g) / chroma + 4.0)
        hue = segment * 60.0
        if hue < 0:
            hue += 360.0
    return hue, (0.0 if maxc == 0 else chroma / maxc), (maxc + minc) / 2


def point_at(px, hue_shift=0, sat_shift=0, lum_shift=0, hue_range=30, sat_range=0.4, lum_range=0.4,
             visualize=False):
    """A point that covers this pixel from the inside out: picked where the eyedropper would pick it
    (CameraRaw.swift:562-576 stores the clicked pixel's own hue, saturation and luminance)."""
    h, s, l = picked(px)
    return (h, s, l, hue_shift, sat_shift, lum_shift, hue_range, sat_range, lum_range, visualize)


def families(hue=(), saturation=(), luminance=()):
    """The 24 floats mixerFloats packs: eight hue, eight saturation, eight luminance sliders,
    each divided by 100 (CameraRawColor.swift:173-175). Cases below name the slider number."""
    row = [0.0] * 24
    for index, value in hue:
        row[index] = value / 100
    for index, value in saturation:
        row[8 + index] = value / 100
    for index, value in luminance:
        row[16 + index] = value / 100
    return row


NO_MIX = [0.0] * 24

CASES = [
    # name, pixel, mixer (24), points, visualize
    ('families-only-unchanged', RED, NO_MIX, [], -1),
    ('families-hue-red-50', RED, families(hue=[(0, 50)]), [], -1),
    ('point-hue-shift-plus50', GREEN, NO_MIX, [point_at(GREEN, hue_shift=50)], -1),
    ('point-sat-shift-minus60', GREEN, NO_MIX, [point_at(GREEN, sat_shift=-60)], -1),
    ('point-lum-shift-plus80', GREEN, NO_MIX, [point_at(GREEN, lum_shift=80)], -1),
    ('point-outside-saturation-range', GREEN, NO_MIX,
     [(0.33, 0.05, 0.5, 50, 0, 0, 30, 0.05, 0.4, False)], -1),
    # The narrowest range the panel allows is 5 degrees of hue. Four degrees away the lobe is still
    # positive and the shift lands at a fraction of its size; six degrees away it is gone.
    ('narrowest-range-reaches-four-degrees', GREEN, NO_MIX,
     [(picked(GREEN)[0] + 4, picked(GREEN)[1], picked(GREEN)[2], 50, 0, 0, 5, 0.4, 0.4, False)], -1),
    ('narrowest-range-misses-six-degrees', GREEN, NO_MIX,
     [(picked(GREEN)[0] + 6, picked(GREEN)[1], picked(GREEN)[2], 50, 0, 0, 5, 0.4, 0.4, False)], -1),
    # Half way to the edge of its own reach, the lobe is 0.5, so a point asking for the full 100 of hue
    # moves the pixel exactly as much as one asking for 50 dead center. Both rows are written in the
    # kernel's space (the pixel's own HSL) so the saturation lobe is 1 and only the hue lobe is varied.
    ('half-reach-full-shift', GREEN, NO_MIX,
     [(131.25 + 15, 0.6956521739130435, 0.5490196078431373, 100, 0, 0, 30, 0.4, 0.4, False)], -1),
    ('edge-reach-full-shift', GREEN, NO_MIX,
     [(131.25 + 30, 0.6956521739130435, 0.5490196078431373, 100, 0, 0, 30, 0.4, 0.4, False)], -1),
    ('full-shift-dead-center-kernel-space', GREEN, NO_MIX,
     [(131.25, 0.6956521739130435, 0.5490196078431373, 50, 0, 0, 30, 0.4, 0.4, False)], -1),
    # A hue range under 0.01 turns is floored in the kernel (:721), but normalization will not let the
    # panel get there (5 degrees is 0.0139 turns), so this row exists to show the floor is defensive only:
    # the same point with the range asked for below the floor reads exactly as the floor does.
    ('range-below-the-kernel-floor-is-the-floor', GREEN, NO_MIX,
     [(picked(GREEN)[0] + 0.008 * 360, picked(GREEN)[1], picked(GREEN)[2], 50, 0, 0, 0.005, 0.4, 0.4, False)], -1),
    ('range-at-the-kernel-floor', GREEN, NO_MIX,
     [(picked(GREEN)[0] + 0.008 * 360, picked(GREEN)[1], picked(GREEN)[2], 50, 0, 0, 0.01, 0.4, 0.4, False)], -1),
    ('two-points-stack-order-matters', GREEN, NO_MIX,
     [point_at(GREEN, hue_shift=60), point_at(GREEN, hue_shift=-60, sat_shift=40)], -1),
    ('two-points-reversed-order', GREEN, NO_MIX,
     [point_at(GREEN, hue_shift=-60, sat_shift=40), point_at(GREEN, hue_shift=60)], -1),
    ('point-with-families-both-run', GREEN, families(luminance=[(3, 30)]), [point_at(GREEN, lum_shift=-50)], -1),
    ('visualize-inside-range-no-dim', GREEN, NO_MIX, [point_at(GREEN, hue_shift=30, visualize=True)], 0),
    # The dim decision reads the color the pixel *was*, before the point moved it (:808 passes sourceH,
    # sourceS, sourceL). A point whose center is 15 degrees off this pixel covers it with weight 0.5, and its
    # full hue shift carries the pixel to exactly the edge of that coverage — where a post-grade reading would
    # find weight zero and dim it. These two rows are the difference.
    ('dim-reads-the-source-not-the-shifted-color', GREEN, NO_MIX,
     [(131.25 - 15, 0.6956521739130435, 0.5490196078431373, 100, 0, 0, 30, 0.4, 0.4, True)], 0),
    ('point-on-deep-blue-hue-shift-50', DEEP_BLUE, NO_MIX, [point_at(DEEP_BLUE, hue_shift=50)], -1),
    # The tie, printed rather than asserted: two implementations of the same formula disagree by one byte here.
    ('visualize-outside-range-dims-TIE-not-asserted', BLUE, NO_MIX, [point_at(GREEN, hue_shift=30, visualize=True)], 0),
    ('visualize-outside-range-dims', DEEP_BLUE, NO_MIX, [point_at(GREEN, hue_shift=30, visualize=True)], 0),
    ('visualize-index-past-count', BLUE, NO_MIX, [point_at(GREEN, visualize=True)], 5),
    ('visualize-minus-one', BLUE, NO_MIX, [point_at(GREEN, visualize=True)], -1),
    ('empty-pixel-skipped', EMPTY, NO_MIX, [point_at(GREEN, hue_shift=50)], 0),
    ('nine-points-only-eight-kept', GREEN, NO_MIX,
     [point_at(GREEN, hue_shift=10)] * 8 + [point_at(GREEN, hue_shift=-90)], -1),
    # The C converts to HSL and back on every pixel it touches, whether or not anything is set
    # (AdjustPixels.c:759-785). Whether that costs a byte is measured, not assumed. Each row is
    # forced by a point picked on the pixel itself with no shift and its visualize flag on: the weight at
    # the center is 1, so nothing dims, and the only thing left that can move a byte is the conversion.
    # The deep-blue row keeps no index at all, and is what the dimming rows below compare against.
    ('round-trip-green-forced-by-an-idle-point', GREEN, NO_MIX, [point_at(GREEN, visualize=True)], 0),
    ('round-trip-deep-blue-forced-by-an-idle-point', DEEP_BLUE, NO_MIX, [point_at(DEEP_BLUE, visualize=True)], -1),
    ('families-five-families-overlap', BLUE, families(hue=[(4, 40), (5, -40)], saturation=[(5, 60)]), [], -1),
    ('round-trip-red-forced-by-an-idle-point', RED, NO_MIX, [point_at(RED, visualize=True)], 0),
    ('round-trip-blue-forced-by-an-idle-point', BLUE, NO_MIX, [point_at(BLUE, visualize=True)], 0),
]

print('== mixer families and targeted points, one pixel each (bytes out) ==')
for name, pixel, mixer, points, visualize in CASES:
    normalized = normalize_points(points)
    stored = step(pixel, mixer, normalized, visualize)
    print(f'{name}: in={pixel} points_kept={len(normalized)} visualize={visualize} out={stored}')

print()
print('== the numbers a point is stored from (CameraRaw.swift:609-637 samples the clicked pixel) ==')
for name, pixel in (('GREEN', GREEN), ('RED', RED), ('BLUE', BLUE), ('DEEP_BLUE', DEEP_BLUE)):
    h, s, l = picked(pixel)
    kh, ks, kl = hsl_of(pixel)
    print(f'{name}: picked hue={h:.6f} sat={s:.6f} lum={l:.6f} | kernel hsl hue={kh * 360:.6f} '
          f'sat={ks:.6f} lum={kl:.6f} | sat lobe={1 - abs(ks - s) / 0.4:.6f}')

print()
print('== range floors (AdjustPixels.c:721-723) and the 0.05 visualize cut (:808) ==')
wide = (120, 0.6, 0.55, 0, 0, 0, 180, 1, 1, False)
narrow = (120, 0.6, 0.55, 0, 0, 0, 0.004, 0.004, 0.004, False)
probe = hsl_of(BLUE)
print(f'wide-weight-on-blue={point_weight(*probe, normalize_points([wide])[0]):.6f}')
print(f'narrow-weight-on-blue={point_weight(*probe, normalize_points([narrow])[0]):.6f}')

print()
print('== targeted drag: the press snapshot, the 0.35, the forty-degree window, the nearest curve point ==')
# CameraRaw.swift:536 delta = (startY - currentY) * 0.35, in document pixels; :546-557 scales each family by
# weights(forHue:) and clamps to +-100; :544 hands delta/100 to curve.nudged (CameraRawColor.swift:79-100).
TONE_GREEN = 0.2126 * 60 / 255 + 0.7152 * 220 / 255 + 0.0722 * 90 / 255
for hue, start, current in ((150.0, 30.0, 50.0), (131.25, 30.0, 50.0), (0.0, 30.0, 50.0),
                            (100.0, 30.0, 50.0), (150.0, 30.0, 70.0), (350.0, 30.0, 50.0)):
    delta = (start - current) * 0.35
    # The drag works in degrees, exactly as the Mac's own weights(forHue:) does: the centers of :153,
    # folded around the wheel, over a forty-degree window (:165-171). MIXER_CENTERS above is the kernel's
    # copy of the same eight, in turns.
    weights = [max(0.0, 1 - min(abs(hue - c), 360 - abs(hue - c)) / 40.0) for c in [0, 30, 60, 120, 180, 240, 270, 300]]
    moved = [(index, round(weight, 6), round(delta * weight, 6)) for index, weight in enumerate(weights) if weight > 0]
    print(f'hue={hue} delta={delta} moved={moved}')
print(f'green tone={TONE_GREEN:.9f}')
for delta in (-7.0, 7.0, -70.0):
    points = [(0.0, 0.0), (1.0, 1.0)]
    index = min(range(len(points)), key=lambda i: abs(points[i][0] - TONE_GREEN))
    y = min(1.0, max(0.0, points[index][1] + delta / 100))
    result = [(x, y if i == index else p) for i, (x, p) in enumerate(points)]
    print(f'nudge tone={TONE_GREEN:.6f} delta={delta / 100} -> {result}')
