#!/usr/bin/env python3
"""Independent mirror of the warp kernel behind Lens Correction (LensPixels.c:4, ported as
CameraRawOptics.Distort), used to produce the centroids that LensCorrectionFilterTests asserts.

Why a second implementation instead of just reading the C#: this machine cannot run the Swift/C original, so a
number is only worth as much as the agreement between two derivations of it. Here the C# rounds to bytes and the
test compares a red-weighted mean column with a tolerance, because quantization moves a centroid in the third
decimal.

The interesting asymmetry falls out of `scale = 1 - k * r^2`: sampling positions that land outside the image
contribute nothing and the weights are never renormalized, so a strong negative amount deletes the edge row
instead of dimming it.
"""
import math


def distort(src, w, h, k):
    dst = [[0.0] * w for _ in range(h)]
    cx, cy = w * 0.5, h * 0.5
    half = cx * cx + cy * cy
    for y in range(h):
        dy = y + 0.5 - cy
        for x in range(w):
            dx = x + 0.5 - cx
            scale = 1.0 - k * (dx * dx + dy * dy) / half
            sx, sy = cx + dx * scale - 0.5, cy + dy * scale - 0.5
            fx0, fy0 = math.floor(sx), math.floor(sy)
            fx, fy = sx - fx0, sy - fy0
            acc = 0.0
            for j in range(2):
                row = fy0 + j
                if not 0 <= row < h:
                    continue
                wy = fy if j == 1 else 1 - fy
                for i in range(2):
                    col = fx0 + i
                    if not 0 <= col < w:
                        continue
                    acc += wy * (fx if i == 1 else 1 - fx) * src[row][col]
            dst[y][x] = acc
    return dst


def centroid(row):
    total = sum(row)
    return -1.0 if total == 0 else sum(x * v for x, v in enumerate(row)) / total


STRENGTH = 0.35  # Filters.swift:178 lensStrength; a slider of 100 asks for exactly this

for size, line in ((41, 10),):
    src = [[255.0 if x == line else 0.0 for x in range(size)] for _ in range(size)]
    print('fixture %dpx, line at x=%d' % (size, line))
    for slider in (0, 100, -100, 50):
        k = slider / 100.0 * STRENGTH
        out = distort(src, size, size, k)
        for row in (0, size // 2):
            print('   slider %+4d k=%+.4f row %-2d centroid %+8.3f shift %+.3f mass %.2f'
                  % (slider, k, row, centroid(out[row]), centroid(out[row]) - line, sum(out[row]) / 255))
