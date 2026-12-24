"""Transparent orbital study. Render at 640 x 360, 24 fps, 48 frames with Pillow."""
from math import cos, sin, pi
from PIL import Image, ImageDraw

ACCENT = (255, 108, 54)


def render(frame, width, height, fps):
    scale = 3
    image = Image.new("RGBA", (width * scale, height * scale))
    draw = ImageDraw.Draw(image)
    phase = pi * frame / fps
    ink = (215, 234, 248)
    accent = ACCENT if frame else ink

    def point(x, y):
        return ((width / 2 + x) * scale, (height / 2 + y) * scale)

    def dot(x, y, radius, color):
        draw.ellipse([point(x - radius, y - radius), point(x + radius, y + radius)], fill=color)

    for i in range(120):
        a = i * pi / 60
        r = 144 if i % 10 else 151
        draw.line([point(141 * cos(a), 141 * sin(a)), point(r * cos(a), r * sin(a))],
                  fill=(*ink, 130 if i % 10 else 230), width=scale)
    for i in range(22):
        a = i * pi / 22 + phase * .5
        def orbit(t):
            x, y = 130 * cos(t), (34 + 15 * sin(phase + i * .28)) * sin(t)
            return point(x * cos(a) - y * sin(a), x * sin(a) + y * cos(a))
        draw.line([orbit(t * pi / 90) for t in range(181)], fill=(*ink, 105), width=scale)
        dot(130 * cos(a), 130 * sin(a), 2, ink)
    for i in range(54):
        a = phase * 2 - i * .026
        dot(105 * cos(a), 105 * sin(a), 10 * (1 - i / 54), (*accent, 255 - 4 * i))
    dot(0, 0, 12 + 4 * sin(phase * 4), accent)
    return image.resize((width, height), Image.Resampling.LANCZOS)
