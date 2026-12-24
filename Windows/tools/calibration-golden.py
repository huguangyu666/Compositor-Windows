"""Line-for-line mirror of the Mac's calibration kernel, used only to produce goldens for the port's tests.

Sources, read 2026-10-18:
  Compositor/Rendering/AdjustPixels.c:198  camera_clamp
  Compositor/Rendering/AdjustPixels.c:293  write_premultiplied
  Compositor/Rendering/AdjustPixels.c:682  rgb_to_hsl
  Compositor/Rendering/AdjustPixels.c:695  hue_to_rgb / hsl_to_rgb
  Compositor/Rendering/AdjustPixels.c:1117 adjust_camera_raw_calibration
"""
import math


def camera_clamp(v):
    if v < 0:
        return 0.0
    if v > 1:
        return 1.0
    return v


def rgb_to_hsl(r, g, b):
    maxc = max(r, g, b)
    minc = min(r, g, b)
    l = (maxc + minc) * 0.5
    d = maxc - minc
    if d < 1e-6:
        return 0.0, 0.0, l
    s = d / (1.0 - abs(2.0 * l - 1.0))
    if maxc == r:
        h = math.fmod((g - b) / d, 6.0)
    elif maxc == g:
        h = (b - r) / d + 2.0
    else:
        h = (r - g) / d + 4.0
    h /= 6.0
    if h < 0:
        h += 1
    return h, s, l


def hue_to_rgb(p, q, t):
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
    if s <= 1e-6:
        return l, l, l
    q = l * (1 + s) if l < 0.5 else l + s - l * s
    p = 2 * l - q
    return hue_to_rgb(p, q, h + 1.0 / 3), hue_to_rgb(p, q, h), hue_to_rgb(p, q, h - 1.0 / 3)


def c_round(x):
    return math.floor(x + 0.5) if x >= 0 else math.ceil(x - 0.5)


def scale(process):
    if process <= 1:
        return 0.55
    if process == 2:
        return 0.65
    if process == 3:
        return 0.75
    if process == 4:
        return 0.85
    if process == 5:
        return 0.92
    return 1.0


def calibration(px, shadow_tint=0.0, red_hue=0.0, red_sat=0.0, green_hue=0.0, green_sat=0.0,
                blue_hue=0.0, blue_sat=0.0, process=6, alpha=255):
    k = scale(process)
    tint = shadow_tint / 100.0 * k
    rh = red_hue / 100.0 * (15.0 / 360.0) * k
    rs = red_sat / 100.0 * 0.45 * k
    gh = green_hue / 100.0 * (15.0 / 360.0) * k
    gs = green_sat / 100.0 * 0.45 * k
    bh = blue_hue / 100.0 * (15.0 / 360.0) * k
    bs = blue_sat / 100.0 * 0.45 * k
    r = min(1.0, px[0] / alpha)
    g = min(1.0, px[1] / alpha)
    b = min(1.0, px[2] / alpha)
    h, s, l = rgb_to_hsl(r, g, b)
    if l < 0.35 and tint != 0:
        h += tint * 0.06
        if h < 0:
            h += 1
        if h >= 1:
            h -= 1
    maxc = max(r, g, b)
    minc = min(r, g, b)
    if maxc - minc > 1e-5:
        if r >= g and r >= b:
            h += rh
            s = camera_clamp(s * (1 + rs))
        elif g >= r and g >= b:
            h += gh
            s = camera_clamp(s * (1 + gs))
        else:
            h += bh
            s = camera_clamp(s * (1 + bs))
        if h < 0:
            h += 1
        if h >= 1:
            h -= 1
    r, g, b = hsl_to_rgb(h, s, l)
    return tuple(min(alpha, max(0, c_round(v * alpha))) for v in (r, g, b))


CASES = [
    ("redHue100", (255, 60, 60), dict(red_hue=100)),
    ("redSat100", (200, 100, 100), dict(red_sat=100)),
    ("redSatMinus100", (200, 100, 100), dict(red_sat=-100)),
    ("redHueOnGreen", (60, 200, 60), dict(red_hue=100)),
    ("shadowTintOnDark", (30, 30, 60), dict(shadow_tint=100)),
    ("shadowTintOnLight", (200, 200, 250), dict(shadow_tint=100)),
    ("shadowTintV1", (30, 30, 60), dict(shadow_tint=100, process=1)),
    ("redHueV1", (255, 60, 60), dict(red_hue=100, process=1)),
    ("blueHueMinus100", (40, 80, 255), dict(blue_hue=-100)),
    ("greenSatMinus100", (60, 200, 60), dict(green_sat=-100)),
    ("shadowTintMinus100OnDark", (30, 30, 60), dict(shadow_tint=-100)),
    ("alphaHalfRedHue", (128, 30, 30), dict(red_hue=100)),
]

for name, px, kwargs in CASES:
    alpha = kwargs.pop("alpha", 255)
    print(f"{name}: source={px} -> {calibration(px, alpha=alpha, **kwargs)}")
