"""Small deterministic motion primitives for trusted Vetra Python layers (Pillow)."""
import math
import random
from functools import lru_cache
from PIL import Image, ImageColor, ImageDraw, ImageFont

__all__ = ["Stage", "ease", "mix", "kick"]
S = 3
FONTS = {"impact": "impact.ttf", "black": "ariblk.ttf", "mono": "consolab.ttf", "italic": "arialbi.ttf"}


def mix(a, b, t):
    return a + (b - a) * t


def ease(frame, start, end, mode="out"):
    t = max(0, min(1, (frame - start) / (end - start))) if end != start else float(frame >= start)
    return {"in": t**3, "out": 1 - (1 - t)**3, "linear": t, "smooth": t*t*(3-2*t),
            "back": 1 + (t-1)**2 * (2.70158*t - 1)}[mode]


def kick(frame, hit, duration=10):
    t = (frame - hit) / duration
    return math.cos(3*math.pi*t) * (1-t)**3 if 0 <= t < 1 else 0


@lru_cache(maxsize=24)
def _letters(s, size, font, tracking, stroke):
    face = ImageFont.truetype(FONTS.get(font, font), size)
    positions, x = [], 0
    for char in s:
        positions.append((x, char))
        x += face.getlength(char) + tracking
    margin = size + stroke
    mask = Image.new("L", (max(1, round(x - tracking)) + 2*margin, 3*margin))
    draw = ImageDraw.Draw(mask)
    for x, char in positions:
        draw.text((margin+x, margin), char, font=face, fill=0 if stroke else 255,
                  stroke_width=stroke, stroke_fill=255)
    return mask.crop(mask.getbbox() or (0, 0, 1, 1))


class Stage:
    def __init__(self, background, width=640, height=360):
        self.bg = background
        self.size = width, height
        self.image = Image.new("RGB", (width*S, height*S), background)
        self.draw = ImageDraw.Draw(self.image, "RGBA")

    @staticmethod
    def _ink(color, alpha):
        return (*ImageColor.getrgb(color)[:3], round(255*max(0, min(1, alpha))))

    def line(self, x1, y1, x2, y2, width, color, alpha=1):
        if width > 0:
            self.draw.line((x1*S, y1*S, x2*S, y2*S), self._ink(color, alpha), max(1, round(width*S)))

    def poly(self, points, color, alpha=1):
        self.draw.polygon([(x*S, y*S) for x, y in points], self._ink(color, alpha))

    def box(self, x, y, w, h, color, angle=0, alpha=1):
        a = math.radians(angle)
        c, s = math.cos(a), math.sin(a)
        self.poly([(x+u*c-v*s, y+u*s+v*c) for u, v in
                   [(-w/2, -h/2), (w/2, -h/2), (w/2, h/2), (-w/2, h/2)]], color, alpha)

    def text(self, s, x, y, size, color, font="impact", angle=0, slant=0, tracking=0,
             alpha=1, scale=1, stretch=1, stroke=0, clip=None):
        if min(scale, stretch, alpha, size) <= 0 or not str(s).strip():
            return
        mask = _letters(str(s), max(1, round(size*S)), font, tracking*S, max(0, round(stroke*S)))
        w, h = max(1, round(mask.width*scale*stretch)), max(1, round(mask.height*scale))
        if (w, h) != mask.size:
            mask = mask.resize((w, h), Image.Resampling.BICUBIC)
        if slant:
            pad = math.ceil(abs(h*slant))
            mask = mask.transform((w+pad, h), Image.Transform.AFFINE,
                                  (1, slant, -(pad+h*slant)/2, 0, 1, 0), Image.Resampling.BICUBIC)
        if angle:
            mask = mask.rotate(-angle, expand=True, resample=Image.Resampling.BICUBIC)
        left, top = round(x*S-mask.width/2), round(y*S-mask.height/2)
        if clip:
            a, b, c, d = [round(v*S) for v in clip]
            l, t = max(0, a-left), max(0, b-top)
            r, bot = min(mask.width, c-left), min(mask.height, d-top)
            if l >= r or t >= bot:
                return
            mask = mask.crop((l, t, r, bot))
            left, top = left+l, top+t
        if alpha < 1:
            mask = mask.point(lambda p: round(p*alpha))
        self.image.paste(color, (left, top, left+mask.width, top+mask.height), mask)

    def burst(self, x, y, t, color, count=30, reach=360, seed=1):
        if not 0 < t < 1:
            return
        rng = random.Random(seed)
        for _ in range(count):
            a = rng.random()*math.tau
            dx, dy = math.cos(a)*reach, math.sin(a)*reach
            tip = rng.uniform(.5, 1.25)*(1-(1-t)**3)
            tail = tip*(.2+.8*t)
            self.line(x+dx*tail, y+dy*tail, x+dx*tip, y+dy*tip, rng.uniform(.5, 3), color, 1-t)

    def finish(self, dx=0, dy=0, zoom=1, blur=0, split=0):
        w, h = self.size
        im = self.image
        if dx or dy or zoom != 1:
            im = im.transform(im.size, Image.Transform.AFFINE,
                (1/zoom, 0, S*(w/2-(w/2+dx)/zoom), 0, 1/zoom, S*(h/2-(h/2+dy)/zoom)),
                Image.Resampling.BILINEAR, fillcolor=self.bg)
        im = im.resize(self.size, Image.Resampling.LANCZOS)
        if abs(blur) >= 1:
            import numpy as np
            radius = min(w, round(abs(blur)/2))
            padded = np.pad(np.asarray(im), ((0, 0), (radius+1, radius), (0, 0)), mode="edge")
            sums = padded.cumsum(axis=1, dtype=np.int32)
            span = radius*2+1
            im = Image.fromarray(((sums[:, span:] - sums[:, :-span]) // span).astype("uint8"))
        if split:
            bands = im.split()
            im = Image.merge("RGB", [band.transform(im.size, Image.Transform.AFFINE,
                (1, 0, shift, 0, 1, 0), Image.Resampling.BILINEAR, fillcolor=ImageColor.getrgb(self.bg)[i])
                for i, (band, shift) in enumerate(zip(bands, (-split, 0, split)))])
        return im.convert("RGBA")
