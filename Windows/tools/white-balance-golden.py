"""Line-for-line mirror of the Mac's white-balance solve, used to produce goldens for the port's tests.

Sources, read 2026-10-18:
  Compositor/Document/CameraRaw.swift:47-56   the gain constants (temperatureGain 0.35, tintRedBlue 0.15, tintGreen 0.30)
  Compositor/Document/CameraRaw.swift:265-291 neutralize(linearRed:green:blue:)
  Compositor/Document/CameraRaw.swift:292-299 neutralize(straightRed:…) and decode(_:)
  Compositor/Document/CameraRaw.swift:293-295 autoBalance(of:)
  Compositor/Document/CameraRaw.swift:301-323 averageLinear(_:)  (premultiplied bytes, alpha==0 skipped)
"""
import math


def decode(encoded):
    if encoded <= 0.04045:
        return encoded / 12.92
    return pow((encoded + 0.055) / 1.055, 2.4)


def neutralize_linear(red, green, blue):
    if not (red > 1e-4 and green > 1e-4 and blue > 1e-4):
        return None
    a1 = 0.35 * red
    b1 = 0.15 * red + 0.30 * green
    c1 = green - red
    a2 = -0.35 * blue
    b2 = 0.15 * blue + 0.30 * green
    c2 = green - blue
    det = a1 * b2 - a2 * b1
    if abs(det) <= 1e-8:
        return None
    warm = (c1 * b2 - c2 * b1) / det
    magenta = (a1 * c2 - a2 * c1) / det
    if not (math.isfinite(warm) and math.isfinite(magenta)):
        return None
    return (warm * 100, magenta * 100)


def neutralize_straight(red, green, blue):
    return neutralize_linear(decode(red), decode(green), decode(blue))


def average_linear(pixels):
    """pixels: list of (r, g, b, a) bytes, premultiplied, as the port's Surface stores them."""
    red = green = blue = count = 0.0
    for (r, g, b, a) in pixels:
        if a == 0:
            continue
        red += decode(min(1.0, r / a))
        green += decode(min(1.0, g / a))
        blue += decode(min(1.0, b / a))
        count += 1
    if count == 0:
        return None
    return (red / count, green / count, blue / count)


CASES = [
    ("neutral gray", (0.6, 0.6, 0.6)),
    ("warm straight", (0.8, 0.6, 0.5)),
    ("cool straight", (0.4, 0.5, 0.8)),
    ("green cast", (0.5, 0.8, 0.5)),
    ("magenta cast", (0.8, 0.5, 0.8)),
    ("pure red (a channel is zero)", (1.0, 0.0, 0.0)),
    ("near black", (0.00005, 0.00005, 0.00005)),
    ("extreme warm", (1.0, 0.25, 0.1)),
]

for name, px in CASES:
    solved = neutralize_straight(*px)
    print(f'{name}: straight={px} -> ' + ('None' if solved is None else f'({solved[0]:.6f}, {solved[1]:.6f})'))

# autoBalance over a small surface: half a warm plate, half transparent, plus one cool pixel
surface = [(200, 120, 90, 255), (200, 120, 90, 255), (60, 90, 200, 255), (0, 0, 0, 0)]
avg = average_linear(surface)
print('mixed surface average (linear) =', tuple(round(v, 6) for v in avg))
solved = neutralize_linear(*avg)
print('mixed surface autoBalance =', tuple(round(v, 6) for v in solved))

flat = [(180, 180, 180, 255)] * 4
print('flat gray autoBalance =', neutralize_linear(*average_linear(flat)))
print('fully transparent autoBalance =', 'None' if average_linear([(10, 10, 10, 0)]) is None else 'value')
