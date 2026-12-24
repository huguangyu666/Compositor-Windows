#!/usr/bin/env python3
"""Independent mirror of adjust_tonal_contrast (AdjustPixels.c:641-672) and tonal_smooth (:636-639), used to
produce the numbers TonalContrastFilterTests asserts. Same practice as vignette-golden.py: two separate
derivations of the C agree on a byte, which is the strongest thing available on a machine that cannot run the
original — the blurred *base* here is handed in by hand, so the kernel's own arithmetic is tested without
depending on which Gaussian produced a base in the app.
"""
import math


def clamp01(v):
    return 0.0 if v < 0 else (1.0 if v > 1 else v)


def smooth(low, high, value):
    t = clamp01((value - low) / (high - low))
    return t * t * (3.0 - 2.0 * t)


def rec709(r, g, b):
    return 0.2126 * r + 0.7152 * g + 0.0722 * b


def weights(base_lum):
    shadow = 1.0 - smooth(0.15, 0.5, base_lum)
    highlight = smooth(0.5, 0.85, base_lum)
    return shadow, 1.0 - shadow - highlight, highlight


def round_half_away(v):
    return math.floor(v + 0.5) if v >= 0 else math.ceil(v - 0.5)


def write_pm(p, r, g, b, alpha):
    p[0] = int(min(alpha, max(0.0, round_half_away(r * alpha))))
    p[1] = int(min(alpha, max(0.0, round_half_away(g * alpha))))
    p[2] = int(min(alpha, max(0.0, round_half_away(b * alpha))))


def apply(px, base, amount, shadows, midtones, highlights):
    """px/base: [r,g,b,a] premultiplied bytes, straight from a Surface."""
    if amount <= 0 or (shadows == 0 and midtones == 0 and highlights == 0):
        return px
    strength = amount / 50.0
    alpha, base_alpha = px[3], base[3]
    if alpha == 0 or base_alpha == 0:
        return px
    r, g, b = (min(1.0, px[i] / alpha) for i in range(3))
    lum = rec709(r, g, b)
    base_lum = rec709(*(min(1.0, base[i] / base_alpha) for i in range(3)))
    sw, mw, hw = weights(base_lum)
    weight = (shadows * sw + midtones * mw + highlights * hw) / 100.0
    detail = lum - base_lum
    delta = 0.18 * math.tanh(detail * 6.0) * weight * strength * (4.0 * lum * (1.0 - lum))
    out = list(px)
    write_pm(out, clamp01(r + delta), clamp01(g + delta), clamp01(b + delta), alpha)
    return out


print('== weights off the base luminance ==')
for value in (0.10, 0.15, 0.325, 0.5, 0.675, 0.85, 0.95):
    s, m, h = weights(value)
    print('   baseLum %.3f -> shadows %.6f midtones %.6f highlights %.6f' % (value, s, m, h))

print('== one pixel, mid grey with detail ==')
grey = [128, 128, 128, 255]
blurred = [110, 110, 110, 255]
for label, args in (('defaults amount 50, 40/60/30', (50, 40, 60, 30)),
                    ('amount 100, all three at 100', (100, 100, 100, 100)),
                    ('amount 50, shadows only 100', (50, 100, 0, 0)),
                    ('amount 50, highlights only 100', (50, 0, 0, 100)),
                    ('amount 50, midtones -100', (50, 0, -100, 0))):
    print('   %-30s ->' % label, apply(list(grey), blurred, *args))

print('== the 4*lum*(1-lum) term kills pure black and pure white ==')
for value in (0, 10, 64, 128, 192, 245, 255):
    px = [value, value, value, 255]
    print('   level %3d with base 110 ->' % value, apply(list(px), blurred, 50, 40, 60, 30)[0])

print('== tanh saturation: detail beyond the knee stops paying ==')
for base_level in (128, 110, 90, 60, 20):
    px = [128, 128, 128, 255]
    b = [base_level] * 3 + [255]
    print('   base %3d (detail %+.3f) ->' % (base_level, (128 - base_level) / 255), apply(list(px), b, 50, 40, 60, 30)[0])

print('== guards and skips ==')
print('   amount 0      ->', apply(list(grey), blurred, 0, 40, 60, 30))
print('   tones all 0   ->', apply(list(grey), blurred, 50, 0, 0, 0))
print('   clear pixel   ->', apply([0, 0, 0, 0], blurred, 50, 40, 60, 30))
print('   clear base    ->', apply(list(grey), [0, 0, 0, 0], 50, 40, 60, 30))
print('   half coverage ->', apply([64, 64, 64, 128], [55, 55, 55, 128], 50, 40, 60, 30))
