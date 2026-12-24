#!/usr/bin/env python3
"""Independent mirror of adjust_colored_vignette (AdjustPixels.c:461-500) and vignette_mask_at (:412-426),
used to produce the numbers VignetteFilterTests asserts. Same practice as optics-golden.py and
lens-correction-golden.py: the port's kernel and this one are written separately from the C, and a number is
worth what two derivations of it agree on — this machine cannot run the Swift/C original.

Two branches are the whole point and both are exercised: fillsClear=0 keeps a pixel's coverage and only moves
its colour, fillsClear=1 paints the colour over the pixel and lets alpha grow.
"""
import math


def clamp01(v):
    return 0.0 if v < 0 else (1.0 if v > 1 else v)


def mask_at(px, py, fw, fh, midpoint, roundness, feather):
    nx = px / fw * 2.0 - 1.0
    ny = py / fh * 2.0 - 1.0
    square = max(abs(nx), abs(ny))
    circle = math.hypot(nx, ny) / math.sqrt(2.0)
    shape = (1.0 - roundness / 100.0) * 0.5
    dist = circle + (square - circle) * shape
    start = (midpoint / 100.0) * 0.85
    soft = max(feather / 100.0, 0.05)
    t = clamp01((dist - start) / soft)
    return t * t * (3.0 - 2.0 * t)


def round_half_away(v):
    return math.floor(v + 0.5) if v >= 0 else math.ceil(v - 0.5)


def write_pm(p, r, g, b, alpha):
    p[0] = int(min(alpha, max(0.0, round_half_away(r * alpha))))
    p[1] = int(min(alpha, max(0.0, round_half_away(g * alpha))))
    p[2] = int(min(alpha, max(0.0, round_half_away(b * alpha))))


def apply(pixels, width, height, frame, fills_clear, amount, midpoint, roundness, feather, highlights, colour):
    """pixels: list of [r,g,b,a] rows-major, colour space as stored (premultiplied bytes)."""
    fx, fy, fw, fh = frame
    if amount <= 0 or width == 0 or height == 0 or fw <= 0 or fh <= 0:
        return pixels
    strength = clamp01(amount / 100.0)
    red, green, blue = (clamp01(c) for c in colour)
    for y in range(height):
        for x in range(width):
            p = pixels[y * width + x]
            alpha = p[3]
            if alpha == 0 and not fills_clear:
                continue
            mask = mask_at(x + 0.5 - fx, y + 0.5 - fy, fw, fh, midpoint, roundness, feather)
            if mask <= 0:
                continue
            r = g = b = bright = 0.0
            if alpha:
                r = min(1.0, p[0] / alpha)
                g = min(1.0, p[1] / alpha)
                b = min(1.0, p[2] / alpha)
                bright = clamp01((0.2126 * r + 0.7152 * g + 0.0722 * b - 0.45) / 0.55)
            effect = strength * mask * (1.0 - (highlights / 100.0) * bright)
            if not fills_clear:
                write_pm(p, r + (red - r) * effect, g + (green - g) * effect, b + (blue - b) * effect, alpha)
                continue
            a = alpha / 255.0
            out = a + effect * (1.0 - a)
            if out <= 0:
                continue
            r = (red * effect + r * a * (1.0 - effect)) / out
            g = (green * effect + g * a * (1.0 - effect)) / out
            b = (blue * effect + b * a * (1.0 - effect)) / out
            written = min(255.0, round_half_away(out * 255.0))
            p[3] = int(written)
            write_pm(p, r, g, b, written)
    return pixels


def field(size, value=(128, 128, 128, 255)):
    return [list(value) for _ in range(size * size)]


def at(buf, size, x, y):
    return buf[y * size + x]


S = 21
FULL = (0, 0, S, S)
print('== defaults (Filters.swift:54-60):',
      'amount 35 midpoint 50 roundness 100 feather 60 highlights 25 colour black ==')

blue = (0, 0, 1)
grey = apply(field(S), S, S, FULL, False, 100, 0, 100, 100, 0, blue)
print('amount 100, midpoint 0, feather 100, black-centre test pixels (grey 128 field):')
for xy in ((10, 10), (0, 10), (10, 0), (0, 0), (3, 3)):
    print('   ', xy, at(grey, S, *xy), 'mask %.6f' % mask_at(xy[0] + .5, xy[1] + .5, *FULL[2:], 0, 100, 100))

bright = apply([list((255, 255, 255, 255)) for _ in range(S * S)], S, S, FULL, False, 100, 0, 100, 100, 100, blue)
dark = apply([list((255, 255, 255, 255)) for _ in range(S * S)], S, S, FULL, False, 100, 0, 100, 100, 0, blue)
print('highlights protects the bright corner: with 100 ->', at(bright, S, 0, 0), ' with 0 ->', at(dark, S, 0, 0))

clear = apply([list((0, 0, 0, 0)) for _ in range(S * S)], S, S, FULL, True, 100, 0, 100, 100, 0, blue)
print('fillsClear over a fully transparent layer, blue, amount 100, midpoint 0:')
for xy in ((10, 10), (0, 10), (0, 0)):
    print('   ', xy, at(clear, S, *xy))

half = apply([list((0, 0, 0, 0)) for _ in range(S * S)], S, S, FULL, True, 50, 0, 100, 100, 0, blue)
print('same at amount 50, corner ->', at(half, S, 0, 0), ' centre ->', at(half, S, 10, 10))

# A layer twice the canvas: the falloff must follow the canvas, not the layer.
big = 41
frame_big = (10, 10, 21, 21)
outer = apply(field(big, (200, 180, 160, 255)), big, big, frame_big, False, 100, 0, 100, 100, 0, blue)
print('layer 41px with the 21px canvas at (10,10): corner of the canvas', at(outer, big, 10, 10),
      ' centre of the canvas', at(outer, big, 20, 20), ' outside the canvas', at(outer, big, 0, 0))

print('guards: amount 0 ->', at(apply(field(S), S, S, FULL, False, 0, 50, 100, 60, 25, blue), S, 0, 0),
      ' frameWidth 0 ->', at(apply(field(S), S, S, (0, 0, 0, 0), True, 100, 0, 100, 100, 0, blue), S, 0, 0))

grey_protected = apply(field(S), S, S, FULL, False, 100, 0, 100, 100, 100, blue)
print('grey 128 field with highlights 100, corner ->', at(grey_protected, S, 0, 0),
      ' centre ->', at(grey_protected, S, 10, 10))

print('roundness ends at (10,10) offset, amount 100 midpoint 50 feather 100:')
for roundness in (100, 0, -100):
    buf = apply(field(S), S, S, FULL, False, 100, 50, roundness, 100, 0, blue)
    print('   roundness %5d: edge-mid (0,10) %s corner (0,0) %s' % (roundness, at(buf, S, 0, 10), at(buf, S, 0, 0)))
