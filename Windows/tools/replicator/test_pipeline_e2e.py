"""End-to-end multi-genre replication test with heavy synthetic overlays."""

import tempfile
import unittest
from pathlib import Path

import cv2
import numpy as np

from Windows.tools.replicator.pipeline import replicate_video

ROOT = Path(__file__).resolve().parents[3]
W = H = 160
BEAT, FRAMES = 5, 15

def _get(obj, key):
    """Read a result field from a dict-like or attribute-based result."""
    return obj[key] if isinstance(obj, dict) else getattr(obj, key)

def fail_if_called(*args, **kwargs):
    raise AssertionError("cloud redraw must never run when allow_cloud_gen=False")

def _glow(frame, cx=80.0, cy=80.0, radius=56.0, strength=0.8):
    ys, xs = np.mgrid[0:H, 0:W]
    mask = np.exp(-((xs - cx) ** 2 + (ys - cy) ** 2) / (2.0 * radius ** 2))[..., None]
    return (frame * (1.0 - strength * mask) + 255.0 * strength * mask).astype(np.uint8)

def _beat0(t):
    # Smooth vertical deep-purple gradient backdrop, plus two high-saturation
    # rigid polygons sharing a single smooth rotation and translation. No
    # full-frame high-contrast stripes or hard horizontal seams: they would
    # smear into many mixed edge colors once mp4v YUV420 subsamples chroma,
    # which would push quantizedColors past the graphic threshold.
    frame = np.empty((H, W, 3), np.uint8)
    top = np.array((96, 30, 80), np.float32)
    bottom = np.array((44, 16, 40), np.float32)
    gradient = np.linspace(top, bottom, H, dtype=np.float32)[:, None, :]
    frame[:] = np.round(gradient).astype(np.uint8)

    angle = np.deg2rad(12.0 + 5.0 * t)
    cos_a, sin_a = np.cos(angle), np.sin(angle)
    group = np.array([[cos_a, -sin_a], [sin_a, cos_a]], np.float32)
    center = np.array([68.0 + 7.0 * t, 74.0 - 2.0 * t], np.float32)
    star_center = center
    square_center = center

    def place(points, center):
        pts = np.asarray(points, np.float32) @ group.T + center
        return np.int32(np.round(pts))

    angles = np.deg2rad(np.arange(8) * 45.0)
    radii = np.where(np.arange(8) % 2 == 0, 30.0, 13.0)
    star = np.stack([radii * np.cos(angles), radii * np.sin(angles)], axis=1)
    cv2.fillPoly(frame, [place(star, star_center)], (0, 240, 255), cv2.LINE_AA)

    square = np.float32([(-20.0, -20.0), (20.0, -20.0), (20.0, 20.0), (-20.0, 20.0)])
    cv2.fillPoly(frame, [place(square, square_center)], (255, 0, 200), cv2.LINE_AA)
    return frame

def _beat1(t):
    yy, xx = np.mgrid[0:H, 0:W].astype(np.float32)
    xn = xx / max(W - 1, 1)
    yn = yy / max(H - 1, 1)

    # Deep green grass backdrop with soft, deterministic particle texture. The
    # fine local detail keeps most of the background above local_std 3.0, so
    # the flat-area ratio stays below the graphic/deformable split.
    top = np.array([26.0, 74.0, 44.0], np.float32)
    low = np.array([18.0, 108.0, 52.0], np.float32)
    frame = top[None, None, :] * (1.0 - yn[..., None]) + low[None, None, :] * yn[..., None]
    rng = np.random.default_rng(17)
    grain = cv2.GaussianBlur(rng.normal(0.0, 8.0, (H, W)).astype(np.float32), (0, 0), 0.6)
    speck = rng.random((H, W)).astype(np.float32)
    grain += np.where(speck > 0.94, 14.0, 0.0) - np.where(speck < 0.04, 9.0, 0.0)
    grass = 2.0 * np.sin(19.0 * xn + 2.6 * np.sin(7.0 * yn))
    frame += (grain + grass)[..., None] * np.array([0.55, 1.0, 0.45], np.float32)
    frame = np.clip(frame, 0, 255).astype(np.uint8)

    a1 = np.deg2rad(-96.0 + 5.0 * t)
    a2 = a1 + np.deg2rad(34.0 + 15.0 * t)
    p0 = np.array([56.0, 102.0])
    p1 = p0 + 32.0 * np.array([np.cos(a1), np.sin(a1)])
    p2 = p1 + 28.0 * np.array([np.cos(a2), np.sin(a2)])

    arm = np.zeros((H, W), np.uint8)
    for a, b in ((p0, p1), (p1, p2)):
        cv2.line(arm, tuple(np.int32(a)), tuple(np.int32(b)), 255, 24, cv2.LINE_AA)
    for p in (p0, p1, p2):
        cv2.circle(arm, tuple(np.int32(p)), 12, 255, -1, cv2.LINE_AA)

    # Warm gold-orange arm with gentle 3D shading, kept well separated from the cool background.
    alpha = arm.astype(np.float32) / 255.0
    shade = 0.72 + 0.28 * np.clip(
        0.55 + 0.25 * np.sin(11.0 * xn - 9.0 * yn) + 0.20 * (1.0 - yn), 0.0, 1.0
    )
    shadow = np.array([28.0, 132.0, 210.0], np.float32)
    highlight = np.array([88.0, 224.0, 255.0], np.float32)
    arm_color = shadow + (highlight - shadow) * shade[..., None]
    frame = frame.astype(np.float32) * (1.0 - alpha[..., None]) + arm_color * alpha[..., None]
    return np.clip(frame, 0, 255).astype(np.uint8)

def _beat2(t):
    rng = np.random.default_rng(7)
    yy, xx = np.mgrid[0:H, 0:W].astype(np.float32)
    ripple = (18.0 * np.sin(0.19 * xx + 0.11 * yy) +
              11.0 * np.cos(0.07 * xx - 0.23 * yy))
    grain = cv2.GaussianBlur(rng.normal(0.0, 7.0, (H, W)).astype(np.float32), (0, 0), 1.1)
    grain += rng.normal(0.0, 2.5, (H, W)).astype(np.float32)
    blend = (0.5 * (xx / max(W - 1, 1) + yy / max(H - 1, 1)))[..., None]
    start = np.array((48.0, 36.0, 78.0), np.float32)
    end = np.array((96.0, 112.0, 84.0), np.float32)
    frame = start + (end - start) * blend
    frame += (ripple + grain)[..., None] * np.array((1.0, 0.9, 1.1), np.float32)
    frame = np.clip(frame, 0, 255).astype(np.uint8)

    card = np.empty((74, 74, 3), np.float32)
    card[:] = (60.0, 190.0, 250.0)
    cv2.circle(card, (24, 24), 17, (60.0, 60.0, 240.0), -1)
    cv2.rectangle(card, (38, 40), (68, 68), (245.0, 120.0, 60.0), -1)
    cv2.line(card, (0, 73), (73, 0), (255.0, 255.0, 255.0), 3, cv2.LINE_AA)
    cy, cx = np.mgrid[0:74, 0:74].astype(np.float32)
    card_texture = (4.0 * np.sin(0.31 * cx + 0.23 * cy) +
                    2.0 * np.cos(0.13 * cx - 0.37 * cy))
    card_texture += cv2.GaussianBlur(
        rng.normal(0.0, 6.0, (74, 74)).astype(np.float32), (0, 0), 0.9)
    card = np.clip(card + card_texture[..., None], 0, 255).astype(np.uint8)

    scene = frame.copy()
    scene[43:117, 43:117] = card
    motion = cv2.getRotationMatrix2D((W / 2.0, H / 2.0), 0.85 * t, 1.0)
    motion[0, 2] += 0.45 * t
    motion[1, 2] -= 0.30 * t
    return cv2.warpAffine(scene, motion, (W, H), flags=cv2.INTER_LINEAR,
                          borderMode=cv2.BORDER_REFLECT)

def _overlay(frame, idx):
    out = frame.copy()

    # Compact white station badge with a crisp edge, like a real TV corner logo.
    cv2.rectangle(out, (124, 14), (148, 28), (255, 255, 255), -1)
    cv2.rectangle(out, (124, 14), (148, 28), (30, 30, 35), 1, cv2.LINE_AA)
    cv2.putText(out, "TV", (129, 25), cv2.FONT_HERSHEY_SIMPLEX, 0.38,
                (20, 20, 24), 1, cv2.LINE_AA)

    # Full-width left-aligned subtitles: clear white glyphs with a thin dark outline. No dark
    # band, so the lower third stays visible and only the two caption lines read as UI.
    captions = (("ALPHA LINE ONE", "SECOND CAPTION"),
                ("GAMMA WORD TWO", "NEXT SUBTITLE"))
    top_text, bottom_text = captions[(idx // 2) % 2]
    for text, baseline in ((top_text, 130), (bottom_text, 144)):
        cv2.putText(out, text, (10, baseline), cv2.FONT_HERSHEY_SIMPLEX, 0.42,
                    (18, 18, 22), 3, cv2.LINE_AA)
        cv2.putText(out, text, (10, baseline), cv2.FONT_HERSHEY_SIMPLEX, 0.42,
                    (255, 255, 255), 1, cv2.LINE_AA)
    return out

def _render(idx):
    t = idx % BEAT
    frame = _beat0(t) if idx < BEAT else _beat1(t) if idx < 2 * BEAT else _beat2(t)
    return _overlay(frame, idx)

def _write_video(path):
    writer = cv2.VideoWriter(str(path), cv2.VideoWriter_fourcc(*"mp4v"), 24.0, (W, H))
    assert writer.isOpened(), "VideoWriter could not open the mp4v writer"
    for idx in range(FRAMES):
        writer.write(_render(idx))
    writer.release()

def _artifact(out_dir, name):
    """Locate an artifact, searching both the output root and the comp directory."""
    for base in (out_dir, out_dir / "Replicated.comp"):
        path = base / name
        if path.is_file() and path.stat().st_size > 0:
            return path
    return out_dir / name

class MultiGenreVideoReplicationE2E(unittest.TestCase):
    def test_multi_genre_video_replication_e2e(self):
        with tempfile.TemporaryDirectory() as tmp:
            out_dir = Path(tmp) / "Replicated"
            out_dir.mkdir(parents=True, exist_ok=True)
            mp4_path = Path(tmp) / "multi_genre_15f.mp4"
            _write_video(mp4_path)
            self.assertGreater(mp4_path.stat().st_size, 0)
            res = replicate_video(video_path=str(mp4_path), out_dir=str(out_dir), allow_cloud_gen=False,
                                  max_rounds=2, target_score=0.90, cloud_redraw_fn=fail_if_called)
            self.assertEqual(_get(res, "cloudCalls"), 0)
            ui = _get(res, "uiSummary")
            self.assertGreaterEqual(_get(ui, "watermarkCount"), 1)
            self.assertGreater(_get(ui, "subtitleBandBottomY"), _get(ui, "subtitleBandTopY"))
            comp = _get(res, "compValidation")
            self.assertIs(_get(comp, "ok"), True)
            self.assertGreaterEqual(_get(comp, "minTriangleAreaRatio"), 0.20)
            beats = _get(res, "beats")
            self.assertGreaterEqual(len(beats), 3)
            routes = {str(_get(b, "route")) for b in beats}
            self.assertTrue({"graphic", "deformable", "rigid"}.issubset(routes))
            self.assertGreaterEqual(_get(res, "meanScore"), 0.85)
            for name in ("Replicated.comp/manifest.json", "dense_contact.png", "Compare_Replicator.mp4"):
                path = _artifact(out_dir, name)
                self.assertTrue(path.is_file(), "missing artifact: %s" % name)
                self.assertGreater(path.stat().st_size, 0)
            heats = [p for base in (out_dir, out_dir / "Replicated.comp")
                     for p in sorted(base.glob("diff_heatmaps/*.png")) if p.stat().st_size > 0]
            self.assertGreaterEqual(len(heats), 3, "expected >= 3 diff heatmaps")
