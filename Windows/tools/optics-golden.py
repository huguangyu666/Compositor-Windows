"""Line-for-line mirror of the Mac's Camera Raw optics kernels, used only to produce goldens for the port's tests.

Sources, read 2026-10-18:
  Compositor/Rendering/AdjustPixels.c:198  camera_clamp
  Compositor/Rendering/AdjustPixels.c:216  rec709
  Compositor/Rendering/AdjustPixels.c:293  write_premultiplied
  Compositor/Rendering/AdjustPixels.c:351  clamped_index
  Compositor/Rendering/AdjustPixels.c:824  pixel_hue_deg
  Compositor/Rendering/AdjustPixels.c:837  hue_in_range
  Compositor/Rendering/AdjustPixels.c:1018 optics_defringe
  Compositor/Rendering/AdjustPixels.c:1036 optics_chromatic
  Compositor/Rendering/AdjustPixels.c:1065 optics_vignette_correct
  Compositor/Rendering/AdjustPixels.c:1085 adjust_camera_raw_optics
  Compositor/Rendering/LensPixels.c:4      lens_distort
  Compositor/Document/CameraRawDetailOptics.swift:43-96  defaults, ranges, normalize, distortionK
  Compositor/Rendering/Filters.swift:178   PixelFilter.lensStrength
"""
import math


def camera_clamp(v):
    if v < 0:
        return 0.0
    if v > 1:
        return 1.0
    return v


def rec709(r, g, b):
    return 0.2126 * r + 0.7152 * g + 0.0722 * b


def c_round(x):
    return math.floor(x + 0.5) if x >= 0 else math.ceil(x - 0.5)


def write_premultiplied(px, r, g, b, alpha):
    px[0] = min(alpha, max(0, c_round(r * alpha)))
    px[1] = min(alpha, max(0, c_round(g * alpha)))
    px[2] = min(alpha, max(0, c_round(b * alpha)))


def clamped_index(index, limit):
    if index < 0:
        return 0
    if index >= limit:
        return limit - 1
    return index


def pixel_hue_deg(r, g, b):
    maxc = max(r, g, b)
    minc = min(r, g, b)
    chroma = maxc - minc
    if chroma < 1e-6:
        return 0.0
    if maxc == r:
        hue = math.fmod((g - b) / chroma, 6.0)
    elif maxc == g:
        hue = (b - r) / chroma + 2.0
    else:
        hue = (r - g) / chroma + 4.0
    hue *= 60.0
    if hue < 0:
        hue += 360.0
    return hue


def hue_in_range(hue, low, high):
    if low <= high:
        return low <= hue <= high
    return hue >= low or hue <= high


def optics_defringe(rgb, purple_amount, purple_low, purple_high, green_amount, green_low, green_high):
    r, g, b = rgb
    hue = pixel_hue_deg(r, g, b)
    maxc = max(r, g, b)
    minc = min(r, g, b)
    chroma = maxc - minc
    if chroma < 1e-6:
        return r, g, b
    sat = chroma / maxc
    reduce = 0.0
    if purple_amount > 0 and hue_in_range(hue, purple_low, purple_high):
        reduce = max(reduce, purple_amount / 100.0)
    if green_amount > 0 and hue_in_range(hue, green_low, green_high):
        reduce = max(reduce, green_amount / 100.0)
    if reduce <= 0:
        return r, g, b
    lum = rec709(r, g, b)
    factor = 1.0 - reduce * sat
    return (camera_clamp(lum + (r - lum) * factor),
            camera_clamp(lum + (g - lum) * factor),
            camera_clamp(lum + (b - lum) * factor))


def optics_vignette_correct(rgb, x, y, width, height, amount, midpoint):
    if amount == 0 or width == 0 or height == 0:
        return rgb
    nx = (x + 0.5) / width * 2.0 - 1.0
    ny = (y + 0.5) / height * 2.0 - 1.0
    dist = math.hypot(nx, ny) / math.sqrt(2.0)
    start = (midpoint / 100.0) * 0.85
    t = camera_clamp((dist - start) / 0.35)
    mask = t * t * (3.0 - 2.0 * t)
    lift = (amount / 100.0) * mask
    r, g, b = rgb
    if lift > 0:
        return (camera_clamp(r + (1.0 - r) * lift),
                camera_clamp(g + (1.0 - g) * lift),
                camera_clamp(b + (1.0 - b) * lift))
    factor = 1.0 + lift
    return r * factor, g * factor, b * factor


def lens_distort(source, width, height, k):
    """source: flat premultiplied RGBA bytes. Returns a new flat buffer, the Mac's destination."""
    out = [0] * (width * height * 4)
    cx = width * 0.5
    cy = height * 0.5
    half_diagonal2 = cx * cx + cy * cy
    for y in range(height):
        dy = y + 0.5 - cy
        for x in range(width):
            dx = x + 0.5 - cx
            scale = 1.0 - k * (dx * dx + dy * dy) / half_diagonal2
            sx = cx + dx * scale - 0.5
            sy = cy + dy * scale - 0.5
            fx0 = math.floor(sx)
            fy0 = math.floor(sy)
            fx = sx - fx0
            fy = sy - fy0
            x0 = int(fx0)
            y0 = int(fy0)
            sums = [0.0, 0.0, 0.0, 0.0]
            for j in range(2):
                row = y0 + j
                if row < 0 or row >= height:
                    continue
                wy = fy if j else 1 - fy
                if wy == 0:
                    continue
                for i in range(2):
                    column = x0 + i
                    if column < 0 or column >= width:
                        continue
                    weight = wy * (fx if i else 1 - fx)
                    if weight == 0:
                        continue
                    at = (row * width + column) * 4
                    for c in range(4):
                        sums[c] += weight * source[at + c]
            at = (y * width + x) * 4
            for c in range(4):
                out[at + c] = c_round(sums[c])
    return out


def optics_chromatic(rgba, width, height, strength):
    """In place on a flat premultiplied buffer, exactly as the C kernel does."""
    if strength <= 0:
        return rgba
    copy = list(rgba)
    cx = width * 0.5
    cy = height * 0.5
    max_r = math.hypot(cx, cy)
    for y in range(height):
        for x in range(width):
            at = (y * width + x) * 4
            alpha = rgba[at + 3]
            if not alpha:
                continue
            dx = x + 0.5 - cx
            dy = y + 0.5 - cy
            radial = math.hypot(dx, dy) / max_r
            shift = strength * radial * radial * 2.5
            rx = c_round(x - shift)
            bx = c_round(x + shift)
            row_at = y * width * 4
            red_at = row_at + clamped_index(rx, width) * 4
            blue_at = row_at + clamped_index(bx, width) * 4
            g = min(1.0, copy[at + 1] / alpha)
            r = min(1.0, copy[red_at] / max(1.0, copy[red_at + 3]))
            b = min(1.0, copy[blue_at + 2] / max(1.0, copy[blue_at + 3]))
            rgba[at] = min(alpha, max(0, c_round(r * alpha)))
            rgba[at + 1] = min(alpha, max(0, c_round(g * alpha)))
            rgba[at + 2] = min(alpha, max(0, c_round(b * alpha)))
    return rgba


# --- the Swift side: defaults, normalization, the combined k, and the composed entry point ---

DEFAULTS = dict(remove_chromatic=False, lens_profile=False, profile_distortion=100.0, profile_vignetting=100.0,
                distortion=0.0, purple_amount=0.0, purple_low=270.0, purple_high=310.0,
                green_amount=0.0, green_low=60.0, green_high=120.0, vignette_amount=0.0, vignette_midpoint=50.0)
LENS_STRENGTH = 0.35


def normalize(o):
    r = dict(o)
    r["profile_distortion"] = min(100.0, max(0.0, r["profile_distortion"]))
    r["profile_vignetting"] = min(100.0, max(0.0, r["profile_vignetting"]))
    r["distortion"] = min(100.0, max(-100.0, r["distortion"]))
    r["purple_amount"] = min(100.0, max(0.0, r["purple_amount"]))
    r["green_amount"] = min(100.0, max(0.0, r["green_amount"]))
    r["vignette_amount"] = min(100.0, max(-100.0, r["vignette_amount"]))
    r["vignette_midpoint"] = min(100.0, max(0.0, r["vignette_midpoint"]))
    r["purple_low"] = min(360.0, max(0.0, r["purple_low"]))
    r["purple_high"] = min(360.0, max(0.0, r["purple_high"]))
    r["green_low"] = min(360.0, max(0.0, r["green_low"]))
    r["green_high"] = min(360.0, max(0.0, r["green_high"]))
    if r["purple_low"] > r["purple_high"]:
        r["purple_low"], r["purple_high"] = r["purple_high"], r["purple_low"]
    if r["green_low"] > r["green_high"]:
        r["green_low"], r["green_high"] = r["green_high"], r["green_low"]
    return r


def distortion_k(o, profile_strength=LENS_STRENGTH):
    manual = o["distortion"] / 100.0 * profile_strength
    profile = o["profile_distortion"] / 100.0 * profile_strength if o["lens_profile"] else 0.0
    return manual + profile


def adjusts(o):
    return (o["remove_chromatic"] or o["lens_profile"] or o["distortion"] != 0 or o["purple_amount"] != 0
            or o["green_amount"] != 0 or o["vignette_amount"] != 0)


def apply_optics(rgba, width, height, settings):
    o = normalize({**DEFAULTS, **settings})
    k = distortion_k(o)
    if k != 0:
        copy = list(rgba)
        rgba = lens_distort(copy, width, height, k)
    if o["remove_chromatic"]:
        optics_chromatic(rgba, width, height, 0.45)
    profile_vignette = o["profile_vignetting"] / 100.0 if o["lens_profile"] else 0.0
    vignette = o["vignette_amount"] + profile_vignette * 35.0
    if o["purple_amount"] == 0 and o["green_amount"] == 0 and vignette == 0:
        return rgba
    for y in range(height):
        for x in range(width):
            at = (y * width + x) * 4
            alpha = rgba[at + 3]
            if not alpha:
                continue
            r = min(1.0, rgba[at] / alpha)
            g = min(1.0, rgba[at + 1] / alpha)
            b = min(1.0, rgba[at + 2] / alpha)
            r, g, b = optics_defringe((r, g, b), o["purple_amount"], o["purple_low"], o["purple_high"],
                                      o["green_amount"], o["green_low"], o["green_high"])
            r, g, b = optics_vignette_correct((r, g, b), x, y, width, height, vignette, o["vignette_midpoint"])
            rgba[at] = min(alpha, max(0, c_round(r * alpha)))
            rgba[at + 1] = min(alpha, max(0, c_round(g * alpha)))
            rgba[at + 2] = min(alpha, max(0, c_round(b * alpha)))
    return rgba


def scene(width, height, paint):
    buf = [0] * (width * height * 4)
    for y in range(height):
        for x in range(width):
            r, g, b, a = paint(x, y)
            at = (y * width + x) * 4
            buf[at:at + 4] = [r, g, b, a]
    return buf


def show(buf, width, height):
    return ";".join(f"{buf[at]}:{buf[at + 1]}:{buf[at + 2]}:{buf[at + 3]}" for at in range(0, width * height * 4, 4))


def premul(rgb, alpha=255):
    out = [0, 0, 0, alpha]
    write_premultiplied(out, *rgb, alpha)
    return tuple(out[:3])


# --- the cases the tests read ---

print("== defringe, per pixel (straight 0..1, then premultiplied at alpha 255) ==")
FRINGE = [
    ("purpleFringe", (200, 60, 220), dict(purple_amount=50)),
    ("purpleFringeFull", (200, 60, 220), dict(purple_amount=100)),
    ("greenFringe", (100, 200, 60), dict(green_amount=100)),
    ("purpleOutsideBand", (100, 200, 60), dict(purple_amount=100)),
    ("greenAmountIgnoresAPurplePixel", (200, 60, 220), dict(green_amount=100)),
    ("bandsOverlapTakeTheBigger", (200, 60, 220), dict(purple_amount=20, green_amount=80,
                                                       purple_low=60, purple_high=310)),
    ("grayStays", (140, 140, 140), dict(purple_amount=100, green_amount=100)),
    ("zeroAmountStays", (200, 60, 220), dict(purple_amount=0)),
    ("reversedBandIsSwappedNotWrapped", (100, 200, 60), dict(purple_amount=100, purple_low=300, purple_high=60)),
]
for name, px, kwargs in FRINGE:
    o = normalize({**DEFAULTS, **kwargs})
    rgb = optics_defringe(tuple(v / 255.0 for v in px), o["purple_amount"], o["purple_low"], o["purple_high"],
                          o["green_amount"], o["green_low"], o["green_high"])
    print(f"{name}: hue={pixel_hue_deg(*[v / 255 for v in px]):.6f} band=({o['purple_low']},{o['purple_high']})"
          f"/({o['green_low']},{o['green_high']}) -> {premul(rgb)}")

print("== hue band order after normalize (the swap the Mac does before the pixels ever see it) ==")
for name, kwargs in [("purpleReversed", dict(purple_low=310, purple_high=270)),
                    ("greenReversed", dict(green_low=120, green_high=60)),
                    ("purpleClamped", dict(purple_low=-15, purple_high=385))]:
    o = normalize({**DEFAULTS, **kwargs})
    print(f"{name}: ({o['purple_low']},{o['purple_high']}) / ({o['green_low']},{o['green_high']})")

print("== the kernel's own wrap branch, called past normalize (the panel can never ask for it) ==")
STRADDLES = (200, 60, 120)
rgb = optics_defringe(tuple(v / 255.0 for v in STRADDLES), 100.0, 300.0, 60.0, 0.0, 60.0, 120.0)
print(f"wrapBandFires: hue={pixel_hue_deg(*[v / 255 for v in STRADDLES]):.6f} -> {premul(rgb)}")
rgb = optics_defringe(tuple(v / 255.0 for v in STRADDLES), 100.0, 60.0, 300.0, 0.0, 60.0, 120.0)
print(f"swappedBandStays: -> {premul(rgb)}")

print("== vignette, per pixel on a flat mid gray (amount, midpoint, x, y) ==")
for name, (amount, midpoint, x, y) in [
    ("centerUntouched", (100, 50, 4, 4)),
    ("cornerFullLift", (100, 50, 7, 7)),
    ("cornerFlattened", (-100, 50, 7, 7)),
    ("midpointZeroReachesCenter", (100, 0, 4, 4)),
    ("midpointFullKeepsCorner", (100, 100, 7, 7)),
    ("quarterMidpoint", (100, 25, 7, 7)),
]:
    o = normalize({**DEFAULTS, **dict(vignette_amount=amount, vignette_midpoint=midpoint)})
    rgb = optics_vignette_correct((0.5, 0.5, 0.5), x, y, 8, 8, o["vignette_amount"], o["vignette_midpoint"])
    print(f"{name}: -> {premul(rgb)}")

print("== the composed vignette sum: amount 100 with the profile on and vignetting at 100 ==")
o = normalize({**DEFAULTS, "lens_profile": True, "vignette_amount": 100.0})
vignette = o["vignette_amount"] + (o["profile_vignetting"] / 100.0) * 35.0
rgb = optics_vignette_correct((0.5, 0.5, 0.5), 7, 7, 8, 8, vignette, o["vignette_midpoint"])
print(f"summed: amount={vignette:.1f} -> {premul(rgb)}")
o = normalize({**DEFAULTS, "lens_profile": True, "vignette_amount": -100.0})
vignette = o["vignette_amount"] + (o["profile_vignetting"] / 100.0) * 35.0
rgb = optics_vignette_correct((0.5, 0.5, 0.5), 7, 7, 8, 8, vignette, o["vignette_midpoint"])
print(f"summed negative: amount={vignette:.1f} -> {premul(rgb)}")

print("== lens_distort on 8x8: white left half, black right half, alpha 255 ==")
EDGE = scene(8, 8, lambda x, y: (255, 255, 255, 255) if x < 4 else (0, 0, 0, 255))
FRINGEY = scene(8, 8, lambda x, y: (200, 60, 220, 255) if x < 4 else (100, 200, 60, 255))
for name, k in [("k035", 0.35), ("kMinus035", -0.35), ("k0", 0.0), ("k070", 0.7)]:
    print(f"distort {name}: {show(lens_distort(list(EDGE), 8, 8, k), 8, 8)}")

print("== optics_chromatic, strength 0.45, on 8x8 ==")
buf = list(EDGE)
optics_chromatic(buf, 8, 8, 0.45)
print(f"chromaticOnNeutralEdge: {show(buf, 8, 8)}")
buf = list(FRINGEY)
optics_chromatic(buf, 8, 8, 0.45)
print(f"chromaticOnChromaEdge: {show(buf, 8, 8)}")
VOID = scene(8, 8, lambda x, y: (0, 0, 0, 0) if x == 0 else (200, 60, 220, 255))
buf = list(VOID)
optics_chromatic(buf, 8, 8, 0.45)
print(f"chromaticAgainstAnEmptyColumn: {show(buf, 8, 8)}")
buf = list(FRINGEY)
optics_chromatic(buf, 8, 8, 0.0)
print(f"chromaticOff: {show(buf, 8, 8)}")

print("== optics_chromatic on 32x32, where the shift reaches a whole pixel ==")
BIG = scene(32, 32, lambda x, y: (200, 60, 220, 255) if x < 16 else (100, 200, 60, 255))


def chromatic_live(rgba, width, height, strength):
    """The same loop reading the buffer it is writing — the mistake the row copy exists to prevent.
    Used only to print what the copy is buying; its numbers belong in no assertion."""
    cx, cy = width * 0.5, height * 0.5
    max_r = math.hypot(cx, cy)
    for y in range(height):
        for x in range(width):
            at = (y * width + x) * 4
            alpha = rgba[at + 3]
            if not alpha:
                continue
            dx, dy = x + 0.5 - cx, y + 0.5 - cy
            radial = math.hypot(dx, dy) / max_r
            shift = strength * radial * radial * 2.5
            rx = c_round(x - shift)
            bx = c_round(x + shift)
            red_at = y * width * 4 + clamped_index(rx, width) * 4
            blue_at = y * width * 4 + clamped_index(bx, width) * 4
            g = min(1.0, rgba[at + 1] / alpha)
            r = min(1.0, rgba[red_at] / max(1.0, rgba[red_at + 3]))
            b = min(1.0, rgba[blue_at + 2] / max(1.0, rgba[blue_at + 3]))
            rgba[at] = min(alpha, max(0, c_round(r * alpha)))
            rgba[at + 1] = min(alpha, max(0, c_round(g * alpha)))
            rgba[at + 2] = min(alpha, max(0, c_round(b * alpha)))
    return rgba


for label, run in (("copy", lambda buf: optics_chromatic(buf, 32, 32, 0.45)),
                   ("live", lambda buf: chromatic_live(buf, 32, 32, 0.45))):
    buf = list(BIG)
    run(buf)
    for x, y in [(15, 0), (16, 0), (17, 0), (14, 31), (15, 31), (16, 31)]:
        at = (y * 32 + x) * 4
        radial = math.hypot(x + 0.5 - 16, y + 0.5 - 16) / math.hypot(16, 16)
        print(f"chromatic32_{label} ({x},{y}) shift={0.45 * radial * radial * 2.5:.4f} -> "
              f"{buf[at]}:{buf[at + 1]}:{buf[at + 2]}:{buf[at + 3]}")

print("== composed adjust_camera_raw_optics on 8x8 ==")
for name, kwargs in [
    ("defringeOnly", dict(purple_amount=100, green_amount=100)),
    ("vignetteOnly", dict(vignette_amount=100)),
    ("distortThenDefringe", dict(distortion=100, purple_amount=100, green_amount=100)),
    ("chromaticThenVignette", dict(remove_chromatic=True, vignette_amount=-100)),
    ("everything", dict(remove_chromatic=True, lens_profile=True, distortion=100, purple_amount=100,
                        green_amount=100, vignette_amount=50)),
]:
    print(f"composed {name}: {show(apply_optics(list(FRINGEY), 8, 8, kwargs), 8, 8)}")

print("== selected pixels of the composed runs ==")
def pick(name, kwargs, points):
    buf = apply_optics(list(FRINGEY), 8, 8, kwargs)
    for x, y in points:
        at = (y * 8 + x) * 4
        print(f"{name} ({x},{y}) -> {buf[at]}:{buf[at + 1]}:{buf[at + 2]}:{buf[at + 3]}")


pick("defringeOnly", dict(purple_amount=100, green_amount=100), [(0, 0), (4, 0), (0, 7)])
pick("vignetteOnly", dict(vignette_amount=100), [(3, 3), (4, 4), (7, 7), (0, 0)])
pick("distortThenDefringe", dict(distortion=100, purple_amount=100, green_amount=100), [(3, 0), (4, 0), (0, 0), (3, 4)])
pick("chromaticThenVignette", dict(remove_chromatic=True, vignette_amount=-100), [(1, 0), (2, 2), (5, 6)])
pick("everything", dict(remove_chromatic=True, lens_profile=True, distortion=100, purple_amount=100,
                        green_amount=100, vignette_amount=50), [(0, 0), (2, 2), (3, 2), (5, 2), (7, 7)])

print("== the two things the composed path must not do ==")
o = normalize({**DEFAULTS, "profile_distortion": 50.0, "profile_vignetting": 50.0})
print(f"profile sliders alone adjust: {adjusts({**DEFAULTS, 'profile_distortion': 50.0, 'profile_vignetting': 50.0})}"
      f" k={distortion_k(o):.6f}")
o = normalize({**DEFAULTS, "distortion": 100.0, "lens_profile": True, "profile_distortion": 100.0})
print(f"manual 100 with profile 100: k={distortion_k(o):.6f}")
o = normalize({**DEFAULTS, "distortion": 100.0, "lens_profile": False})
print(f"manual 100 with profile off: k={distortion_k(o):.6f}")
buf = list(EDGE)
apply_optics(buf, 8, 8, dict(purple_amount=0, green_amount=0, vignette_amount=0))
print(f"midpoint alone is not an adjustment: {show(apply_optics(list(EDGE), 8, 8, dict(vignette_midpoint=0)), 8, 8) == show(EDGE, 8, 8)}")

print("== the 32x32 fringe scene the app probe grades at full size ==")


def pick32(name, kwargs, points, live=None):
    buf = apply_optics(list(BIG), 32, 32, kwargs)
    for x, y in points:
        at = (y * 32 + x) * 4
        print(f"{name} ({x},{y}) -> {buf[at]}:{buf[at + 1]}:{buf[at + 2]}:{buf[at + 3]}")


POINTS = [(0, 0), (15, 0), (16, 0), (17, 0), (31, 0), (16, 16), (0, 16), (31, 31), (15, 31), (16, 31)]
pick32("fringe32DistortionOnly", dict(distortion=100), POINTS)
pick32("fringe32ChromaticOnly", dict(remove_chromatic=True), POINTS)
pick32("fringe32VignetteOnly", dict(vignette_amount=100), POINTS)
pick32("fringe32ProfileVignetteOnly", dict(lens_profile=True, profile_distortion=0.0), POINTS)
pick32("fringe32ProfileOn", dict(lens_profile=True), POINTS)
pick32("fringe32Everything", dict(distortion=100, remove_chromatic=True, purple_amount=100, green_amount=100,
                                  vignette_amount=100), POINTS)

print("== the defringe eyedropper (CameraRaw.swift:461-494) ==")
# Not a tie worth locking: hue 190 comes out of the arithmetic as 190.00000000000003, so `abs(hue-290) <
# abs(hue-90)` on the Mac's line resolves to purple by a floating-point whisker, not by a rule.
for name, px in [("purplePick", (200, 60, 220)), ("greenPick", (100, 200, 60)), ("redPick", (220, 60, 60)),
                 ("cyanPick", (60, 200, 220))]:
    hue = pixel_hue_deg(*[v / 255.0 for v in px])
    purple_center, green_center, span = 290.0, 90.0, 25.0
    if abs(hue - purple_center) < abs(hue - green_center):
        picked = ("purple", hue - span, hue + span)
    else:
        picked = ("green", hue - span, hue + span)
    o = normalize({**DEFAULTS, f"{picked[0]}_low": picked[1], f"{picked[0]}_high": picked[2]})
    print(f"{name}: hue={hue:.6f} -> {picked[0]} band ({o[f'{picked[0]}_low']:.0f},{o[f'{picked[0]}_high']:.0f})"
          f" amount 0->50")
