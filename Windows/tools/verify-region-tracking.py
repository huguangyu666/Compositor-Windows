"""Make a deterministic 24fps clip or check an exported marker against ground truth."""
import json
import sys
from pathlib import Path

import cv2
import numpy as np

out = Path(__file__).resolve().parents[1] / "artifacts" / "tracking-test"
out.mkdir(parents=True, exist_ok=True)
centers = [(80 + i*6, round(180 - 92*np.sin(i/12))) for i in range(80)]
if len(sys.argv) > 1:
    cap = cv2.VideoCapture(sys.argv[1])
    errors = []
    for x, y in centers:
        ok, frame = cap.read()
        assert ok
        b, g, r = cv2.split(frame)
        yy, xx = np.where((g > 170) & (b > 135) & (r < 95))
        assert len(xx) > 60
        errors.append(float(np.hypot(xx.mean()-x, yy.mean()-y)))
    assert not cap.read()[0]
    print("frames", len(errors), "mean", np.mean(errors), "max", max(errors))
    assert max(errors) < 3
    sys.exit()

marker = np.zeros((96, 96, 4), np.uint8)
for angle in range(0, 360, 90):
    cv2.ellipse(marker, (48, 48), (38, 38), 0, angle+16, angle+74, (215, 255, 16, 255), 3, cv2.LINE_AA)
(out / "marker.png").write_bytes(cv2.imencode(".png", marker)[1].tobytes())
for hidden in (False, True):
    movie = cv2.VideoWriter(str(out / ("hidden.mp4" if hidden else "source.mp4")), cv2.VideoWriter_fourcc(*"mp4v"), 24, (640, 360))
    assert movie.isOpened()
    for i, (x, y) in enumerate(centers):
        image = np.full((360, 640, 3), (36, 25, 18), np.uint8)
        for k in range(0, 640, 32):
            cv2.line(image, (k, 0), (k, 360), (47, 36, 29))
        if not hidden or i not in (20, 21, 22):
            cv2.circle(image, (x, y), 22, (34, 98, 246), -1, cv2.LINE_AA)
            cv2.circle(image, (x-6, y-7), 7, (204, 242, 255), -1, cv2.LINE_AA)
        movie.write(image)
    movie.release()
(out / "trial.tracking.json").write_text(json.dumps(dict(video=str(out/"source.mp4"), hidden=str(out/"hidden.mp4"),
    marker=str(out/"marker.png"), centers=centers, roi=dict(x=54, y=154, width=52, height=52))), encoding="utf-8")
