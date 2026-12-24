"""CR-j golden: the two Option-drag views, transcribed from the macOS kernel.

Sections:
  1. the Light kernel's clipping branch (AdjustPixels.c:333-344) on a grade of zeros and on a grade that
     moves the pixel first,
  2. the paint rules (CameraRaw.swift:229-241) as a table of what runs,
  3. adjust_camera_raw_sharpen_mask_overlay (AdjustPixels.c:859-891) on an 8x8 black/white step,
     including the radius chain, the alpha multiplication and the denominator floor.

Float32 is spelled out where the C stores a plane in float (luma, edge) so the numbers match what the
kernel actually computes, not what a double would."""
import math
import struct


def f32(value):
    return struct.unpack('<f', struct.pack('<f', value))[0]


def c_round(x):
    """C's lround: half away from zero, on magnitude (not floor(x+0.5))."""
    return math.floor(abs(x) + 0.5) * (1 if x >= 0 else -1)


def camera_clamp(v):
    if v < 0:
        return 0.0
    if v > 1:
        return 1.0
    return v


def rec709(r, g, b):
    return 0.2126 * r + 0.7152 * g + 0.0722 * b


def srgb_to_linear(e):
    return e / 12.92 if e <= 0.04045 else ((e + 0.055) / 1.055) ** 2.4


def linear_to_srgb(v):
    if v <= 0:
        return 0.0
    if v >= 1:
        return 1.0
    if v <= 0.0031308:
        return v * 12.92
    return 1.055 * (v ** (1 / 2.4)) - 0.055


CLIP_LOW = 0.5 / 255.0
CLIP_HIGH = 254.5 / 255.0


def light_pass(rgb, exposure=0.0):
    """adjust_camera_raw with everything but exposure at zero, as the port's own chain."""
    r, g, b = [v / 255.0 for v in rgb]
    light = 2 ** exposure
    return [camera_clamp(linear_to_srgb(srgb_to_linear(v) * light)) for v in (r, g, b)]


def clipping_view(rgb, mode, exposure=0.0):
    r, g, b = light_pass(rgb, exposure)
    if mode == 1:
        return [1.0 if v >= CLIP_HIGH else 0.0 for v in (r, g, b)]
    if mode == 2:
        clipped = [v <= CLIP_LOW for v in (r, g, b)]
        if any(clipped):
            return [0.0 if c else 1.0 for c in clipped]
        return [1.0, 1.0, 1.0]
    return [r, g, b]


def byte_view(rgb):
    return tuple(int(c_round(v * 255)) for v in rgb)


def detail_radius(slider, scale=1.0):
    base = 0.5 + (slider / 100.0) * 2.5
    radius = base * (scale if scale > 0 else 1.0)
    return min(64.0, max(0.5, radius))


def effects_radius(base, scale=1.0):
    radius = base * (scale if scale > 0 else 1.0)
    return int(c_round(min(64.0, max(1.0, radius))))


def sharpen_edge_at(luma, width, height, x, y, radius):
    if radius < 1:
        radius = 1
    center = luma[y * width + x]
    total, count = 0.0, 0
    for dy in range(-radius, radius + 1, radius):
        for dx in range(-radius, radius + 1, radius):
            if dx == 0 and dy == 0:
                continue
            sx, sy = x + dx, y + dy
            if sx < 0 or sy < 0 or sx >= width or sy >= height:
                continue
            total += abs(f32(luma[sy * width + sx] - center))
            count += 1
    return f32(total / count) if count else 0.0


def mask_overlay(width, height, pixels, sharpen_radius, sharpen_detail, sharpen_masking):
    """Returns [(x, y, gray, alpha)] straight out of the C's own arithmetic."""
    luma = [f32(rec709(r / 255.0, g / 255.0, b / 255.0)) if a else 0.0 for (r, g, b, a) in pixels]
    radius = effects_radius(detail_radius(sharpen_radius), 1)
    threshold = (sharpen_masking / 100.0) * 0.35
    boost = 0.5 + sharpen_detail / 100.0
    out = []
    for y in range(height):
        for x in range(width):
            alpha = pixels[y * width + x][3]
            if not alpha:
                continue
            edge = sharpen_edge_at(luma, width, height, x, y, radius)
            mask = camera_clamp((edge * boost - threshold) / max(0.04, 0.35 - threshold * 0.5))
            out.append((x, y, int(c_round(mask * alpha)), alpha))
    return radius, out


def step_scene(size=8, alpha=255):
    return [((0 if x < size // 2 else 255),) * 3 + (alpha,) for y in range(size) for x in range(size)]


print('== 1. the clipping branch on a grade of zeros ==')
for mode, name in ((1, 'highlights'), (2, 'shadows')):
    for rgb in ((255, 250, 128), (255, 255, 255), (0, 30, 30), (1, 1, 1), (0, 0, 0), (254, 254, 254)):
        print(f'  mode {mode} {name}: {rgb} -> {byte_view(clipping_view(rgb, mode))}')
print('  the threshold sits between 254 and 255, and between 0 and 1, so one step off pure is clean:',
      byte_view(clipping_view((254, 254, 254), 1)), byte_view(clipping_view((1, 1, 1), 2)))

print('== 2. the grade runs before the clip map is read (exposure moves the same pixel) ==')
for exposure in (0.0, -0.5, 1.0):
    print(f'  highlights after exposure {exposure:+.1f} on (255,128,128): '
          f'light={tuple(round(v, 6) for v in light_pass((255, 128, 128), exposure))} '
          f'view={byte_view(clipping_view((255, 128, 128), 1, exposure))}')

print('== 3. the mask on the 8x8 black/white step, alpha 255 ==')
for (radius, detail, masking) in ((0, 0, 0), (10, 0, 0), (10, 100, 0), (10, 0, 100), (100, 25, 50), (10, 0, 70)):
    r, rows = mask_overlay(8, 8, step_scene(), radius, detail, masking)
    edge_cols = [g for (x, y, g, a) in rows if x in (3, 4)]
    inside = [g for (x, y, g, a) in rows if x in (0, 7) and y in (3, 4)]
    print(f'  radius {radius} detail {detail} masking {masking}: kernel radius={r} '
          f'edge column={sorted(set(edge_cols))} flat interior={sorted(set(inside))} '
          f'corner={( next(g for (x, y, g, a) in rows if (x, y) == (3, 0)))}')

print('== 3b. the same step at the default detail the panel starts with (25), which is what a slider-only test really sets ==')
for (radius, detail, masking) in ((10, 25, 0), (10, 25, 70), (10, 25, 100)):
    r, rows = mask_overlay(8, 8, step_scene(), radius, detail, masking)
    print(f'  radius {radius} detail {detail} masking {masking}: kernel radius={r} '
          f'edge column={sorted(set(g for (x, y, g, a) in rows if x in (3, 4)))} '
          f'corner={next(g for (x, y, g, a) in rows if (x, y) == (3, 0))}')

print('== 3c. a straight step is blind to the ring radius; a 3x3 block is not ==')
blob = [((255 if abs(x - 8) <= 1 and abs(y - 8) <= 1 else 0),) * 3 + (255,) for y in range(16) for x in range(16)]
for radius in (10, 100):
    r, rows = mask_overlay(16, 16, blob, radius, 0, 0)
    at = {(x, y): g for (x, y, g, a) in rows}
    print(f'  radius {radius} -> kernel {r}: block centre (8,8)={at[(8, 8)]}, '
          f'one out (7,8)={at[(7, 8)]}, two out (6,8)={at[(6, 8)]}')

print('== 4. the mask carries the layer alpha (same step, alpha 128) ==')
r, rows = mask_overlay(8, 8, step_scene(alpha=128), 10, 0, 0)
print('  gray at the edge =', sorted({g for (x, y, g, a) in rows if x in (3, 4)}), 'of alpha 128')

print('== 5. a flat field is unsharpened, and masking 100 still shows the denominator floor ==')
flat = [(200, 90, 40, 255)] * 16
r, rows = mask_overlay(4, 4, flat, 10, 50, 0)
print('  flat 4x4, masking 0 ->', sorted({g for (x, y, g, a) in rows}))
r, rows = mask_overlay(4, 4, flat, 10, 50, 100)
print('  flat 4x4, masking 100 ->', sorted({g for (x, y, g, a) in rows}), 'kernel radius', r)

print('== 6. what each view leaves in (CameraRaw.swift:229-241) ==')
flags = {
    'clipping': dict(geometry=False, calibration=False, light=True, color=False, effects=False, detailOptics=False),
    'sharpenMask': dict(geometry=False, calibration=False, light=True, color=False, effects=False, detailOptics='mask only'),
    'plain': dict(geometry=True, calibration=True, light=True, color=True, effects=True, detailOptics=True),
}
for name, table in flags.items():
    print(f'  {name}: {table}')
