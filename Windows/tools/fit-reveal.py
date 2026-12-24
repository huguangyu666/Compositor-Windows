"""Fit editable opacity groups for a stationary reveal using two endpoint plates."""
import argparse
import json
from pathlib import Path

import cv2
import numpy as np


def fit(first, last, samples, groups):
    delta = last.astype(np.float32) - first
    energy = np.sum(delta * delta, axis=2)
    active = energy > 24**2
    if not active.any():
        raise ValueError("No visible reveal between endpoints")
    direction = delta[active]
    denom = energy[active]
    def progress(frame):
        diff = frame[active].astype(np.float32) - first[active]
        return np.clip(np.sum(diff * direction, axis=1) / denom, 0, 1)
    curves = np.stack([progress(frame) for frame in samples], axis=1)
    # Cluster by integrated exposure, keeping the fastest highlights independent.
    exposure = curves.mean(axis=1)
    labels = np.minimum((exposure * groups).astype(int), groups - 1)
    for label in np.unique(labels):
        mask = labels == label
        alpha = np.zeros(active.shape, np.uint8)
        alpha[active] = mask * 255
        keys = np.average(curves[mask], axis=0, weights=denom[mask].astype(float))
        yield alpha, keys.round(5).tolist()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("frames", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("start", type=int)
    parser.add_argument("end", type=int, help="Exclusive end frame")
    parser.add_argument("--groups", type=int, default=6)
    args = parser.parse_args()
    if not 1 <= args.groups <= 12 or args.end - args.start < 2:
        parser.error("Use 1-12 groups and at least two frames")
    def read(i):
        path = args.frames / f"f{i:03}.jpg"
        image = cv2.imread(str(path))
        if image is None:
            raise ValueError(str(path))
        return image
    first, last = read(args.start), read(args.end - 1)
    args.output.mkdir(parents=True, exist_ok=True)
    layers = []
    samples = (read(i) for i in range(args.start, args.end))
    for n, (alpha, keys) in enumerate(fit(first, last, samples, args.groups)):
        name = f"reveal_{n}.png"
        pixels = cv2.cvtColor(last, cv2.COLOR_BGR2BGRA)
        pixels[:, :, 3] = alpha
        pixels[alpha == 0] = 0
        if not cv2.imwrite(str(args.output / name), pixels):
            raise OSError(name)
        layers.append(dict(image=name, opacity=keys))
    (args.output / "keys.json").write_text(json.dumps(layers, indent=2), encoding="utf8")


if __name__ == "__main__":
    main()
