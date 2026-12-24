"""CR-g golden: the Camera Raw curve's Parametric page — the two bends that make the four sliders, the dividers
that say where each region ends, the region a tone belongs to, and the two drags inside the graph.

Each number here is transcribed from the macOS original, not from the port:
Document/CameraRawColor.swift:52-74 (parametric, bend), :103-108 (region(for:)), :110-125 (normalized),
Document/Curves.swift:19-33 (the cubic Hermite the anchors are run through),
UI/CameraRawColorControls.swift:150-159 (what a press grabs), :187-199 (what a move writes).

Two implementations agreeing is the claim. The Mac was not run: this machine has no Swift toolchain.
"""
import math


def clamp(value, low, high, fallback):
    """ImageAdjustmentPixels.clamp(_:range:fallback:) — a non-finite number lands on the fallback."""
    if not math.isfinite(value):
        return fallback
    return min(high, max(low, value))


def bend(tone, lower, low, upper, high):
    """CameraRawColor.swift:64-74. Strength 1.66, and each half is a gamma across its own range."""
    strength = 1.66
    if tone < lower and lower > 0:
        return lower * (tone / lower) ** (2 ** (-low / 100 * strength))
    if tone > upper and upper < 1:
        rest = 1 - upper
        return 1 - rest * ((1 - tone) / rest) ** (2 ** (high / 100 * strength))
    return tone


def normalized_curve(shadow, dark, light):
    """CameraRawColor.swift:117-119: each divider's floor is the previous divider plus two."""
    shadow_split = clamp(shadow, 5, 90, 25)
    dark_split = clamp(dark, shadow_split + 2, 95, 50)
    light_split = clamp(light, dark_split + 2, 98, 75)
    return shadow_split, dark_split, light_split


def parametric_anchors(amounts, splits):
    """CameraRawColor.swift:52-60: thirty-three anchors, or none at all when the four amounts are all zero."""
    shadows, darks, lights, highlights = amounts
    if not any(amount != 0 for amount in amounts):
        return None
    shadow_split, dark_split, light_split = splits[0] / 100, splits[1] / 100, splits[2] / 100
    anchors = []
    for index in range(33):
        x = index / 32
        inner = bend(x, shadow_split, shadows, light_split, highlights)
        anchors.append((x, bend(inner, dark_split, darks, dark_split, lights)))
    return anchors


def value_at(points, x):
    """Curves.swift:19-33, the same Hermite the port's CurveAt mirrors. Points are in 0…255."""
    scale = [(px * 255, py * 255) for px, py in points]
    sx = x * 255
    last = 0
    for k, (px, _) in enumerate(scale):
        if px <= sx:
            last = k
    i = min(len(scale) - 2, max(0, last))
    d = [(scale[j + 1][1] - scale[j][1]) / (scale[j + 1][0] - scale[j][0]) for j in range(len(scale) - 1)]

    def slope(j):
        if j == 0:
            return d[0]
        if j == len(scale) - 1:
            return d[-1]
        if d[j - 1] * d[j] <= 0:
            return 0
        return 2 / (1 / d[j - 1] + 1 / d[j])

    h = scale[i + 1][0] - scale[i][0]
    t = min(1, max(0, (sx - scale[i][0]) / h))
    y = ((2 * t ** 3 - 3 * t ** 2 + 1) * scale[i][1]
         + (t ** 3 - 2 * t ** 2 + t) * h * slope(i)
         + (-2 * t ** 3 + 3 * t ** 2) * scale[i + 1][1]
         + (t ** 3 - t ** 2) * h * slope(i + 1))
    return min(255, max(0, y)) / 255


def parametric(tone, amounts, splits):
    anchors = parametric_anchors(amounts, splits)
    if anchors is None:
        return tone
    return value_at(anchors, tone)


def region(tone, splits):
    """CameraRawColor.swift:103-108, and CameraRawColorControls.swift:156-157 uses the same three tests
    against a pointer that was divided by the width first."""
    if tone < splits[0] / 100:
        return 'shadows'
    if tone < splits[1] / 100:
        return 'darks'
    if tone < splits[2] / 100:
        return 'lights'
    return 'highlights'


def divider_drag(index, x, splits):
    """CameraRawColorControls.swift:187-196. x is the pointer over the width, so x*100 is a percentage."""
    value = min(98, max(2, x * 100))
    out = list(splits)
    if index == 0:
        out[0] = min(value, out[1] - 2)
    elif index == 1:
        out[1] = min(out[2] - 2, max(out[0] + 2, value))
    else:
        out[2] = max(value, out[1] + 2)
    return out


def c_round(value):
    """Swift's Double.rounded(): true nearest, ties away from zero.

    Deliberately not `floor(value + 0.5)`: that trick rounds 0.49999999999999994 up to 1, because adding a half
    lands the sum on 1.0 exactly, while both Swift and C# see a value below the tie and take 0. The port got
    this right and this file got it wrong until the Core test disagreed with it. Working on the magnitude and
    restoring the sign afterwards keeps the same property for negatives, where `value - floor(value)` can
    itself land on 0.5 by rounding error."""
    magnitude = abs(value)
    down = math.floor(magnitude)
    rounded = down + 1 if magnitude - down >= 0.5 else down
    return -rounded if value < 0 and rounded else rounded


def region_drag(start, translation, height):
    """CameraRawColorControls.swift:197-199: a full graph height is 200 slider units, measured from the value
    the region had when the press landed."""
    amount = min(100, max(-100, start - translation / max(height, 1) * 200))
    return c_round(amount)


DEFAULT = (25.0, 50.0, 75.0)

print('== the bend, at the anchors the Mac builds (CameraRawColor.swift:54-58) ==')
# The Mac's own doc comment claims Darks -51 dips the curve about 0.1 a quarter of the way up. It lands on
# 0.14359 at x=8/32, and a quarter of the way up is exactly that anchor, so the number is checkable.
for amounts, splits in (((0, -51, 0, 0), DEFAULT),
                        ((30, 0, 0, 0), DEFAULT),
                        ((0, 0, 0, 30), DEFAULT),
                        ((0, 0, 50, 0), DEFAULT),
                        ((100, 100, 100, 100), DEFAULT),
                        ((-100, -100, -100, -100), DEFAULT),
                        ((0, -51, 0, 0), (10.0, 50.0, 90.0))):
    anchors = parametric_anchors(amounts, splits)
    printed = [f'{name}={value:.6f}' for name, value in
               (('x=0', anchors[0][1]), ('x=.25', anchors[8][1]), ('x=.5', anchors[16][1]),
                ('x=.75', anchors[24][1]), ('x=1', anchors[32][1]))]
    print(f'amounts={amounts} splits={splits} ' + ' '.join(printed))

print()
print('== the curve the graph shows, i.e. the anchors run through the smooth curve (Ctrls:74) ==')
for amounts, splits, tone in (((0, -51, 0, 0), DEFAULT, 8 / 32),
                              ((0, -51, 0, 0), DEFAULT, 0.3),
                              ((30, 0, 0, 0), DEFAULT, 0.1),
                              ((0, 0, 0, 30), DEFAULT, 0.9),
                              ((0, 0, 0, 0), DEFAULT, 0.4)):
    print(f'amounts={amounts} tone={tone:.6f} -> {parametric(tone, amounts, splits):.9f}')

print()
print('== dividers before the kernel: the floors are interdependent (CameraRawColor.swift:117-119) ==')
for raw in ((25, 50, 75), (0, 0, 0), (60, 30, 20), (100, 100, 100), (5, 6, 7), (float('nan'), 40, 60)):
    print(f'raw={raw} -> normalized={tuple(round(v, 6) for v in normalized_curve(*raw))}')

print()
print('== which region a tone belongs to: the tests are strict <, so a tone on a divider is the upper region ==')
for tone in (0.0, 0.249999, 0.25, 0.5, 0.749999, 0.75, 1.0):
    print(f'tone={tone} splits={DEFAULT} -> {region(tone, DEFAULT)}')
for tone in (0.25, 0.4):
    print(f'tone={tone} splits=(10,50,90) -> {region(tone, (10.0, 50.0, 90.0))}')

print()
print('== the drag inside the graph: a region is moved by 200 units per full height, rounded ==')
# 255 is the port's box; the Mac divides by its own height, so what matters is the ratio. The last four rows
# are the rounding boundary, printed with the raw number in full: 0.6375/255*200 comes out as
# 0.49999999999999994, which is NOT a tie and goes to 0, while 1.0/400*200 is exactly 0.5 and goes to 1.
for start, translation, height in ((0, -25.5, 255), (90, -25.5, 255), (-90, 25.5, 255), (0, -2000, 255),
                                   (0, -0.6375, 255), (0, 0.6375, 255), (0, -1.0, 400), (0, 1.0, 400)):
    raw = start - translation / max(height, 1) * 200
    print(f'start={start} translation={translation} height={height} -> '
          f'{region_drag(start, translation, height)} (raw {raw!r})')

print()
print('== the drag inside the graph: a divider keeps the order, and can be pushed under the kernel floor ==')
for index, x, splits in ((0, 0.6, DEFAULT), (1, 0.9, DEFAULT), (2, 0.1, DEFAULT),
                         (0, 0.005, DEFAULT), (2, 0.999, DEFAULT), (1, 0.5, (10.0, 50.0, 90.0))):
    moved = divider_drag(index, x, splits)
    after = tuple(round(v, 6) for v in normalized_curve(*moved))
    print(f'drag divider {index} to x={x} from {splits} -> {tuple(round(v, 6) for v in moved)}'
          f', which the kernel then reads as {after}')

print()
print('== the graph is drawn from the dividers as stored, the kernel from them as floored (Ctrls:74 vs :117-119) ==')
# reachable: divider 0 dragged to the far left is stored as 2 but the kernel floors it to 5. The two only
# disagree while the region that divider bounds is actually doing something — a zero amount bends a tone
# back to itself (2**0 == 1), so with Shadows at 0 the divider is inert either way. Hence Shadows=30 here.
STORED = (2.0, 50.0, 75.0)
FLOORED = normalized_curve(*STORED)
for tone in (0.01, 0.03, 0.045, 0.2):
    print(f'tone={tone} amounts=(30,0,0,0) graph(stored {STORED})={parametric(tone, (30, 0, 0, 0), STORED):.9f}'
          f' kernel(floored {FLOORED})={parametric(tone, (30, 0, 0, 0), FLOORED):.9f}')
for tone in (0.03, 0.045):
    print(f'inert divider, amounts=(0,0,0,0) tone={tone}: stored={parametric(tone, (0, 0, 0, 0), STORED):.9f}'
          f' floored={parametric(tone, (0, 0, 0, 0), FLOORED):.9f}')
