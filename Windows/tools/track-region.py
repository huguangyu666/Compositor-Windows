"""Local reference tracker. JSON request on stdin, source-pixel centers on stdout."""
import json
import sys
from pathlib import Path

import cv2
import numpy as np


def track(req):
    source = Path(req["path"])
    start, count, fps = req["start"], req["count"], req["fps"]
    if not 0 <= start <= 216000 or not 1 <= count <= 300 or not 1 <= fps <= 120:
        raise ValueError("Invalid range (1–300 timeline frames).")
    if not source.is_absolute() or not source.is_file() or source.suffix.lower() not in (".mp4", ".mov", ".avi", ".mkv", ".webm"):
        raise ValueError("Choose a local video.")
    cap = cv2.VideoCapture(str(source), cv2.CAP_FFMPEG)
    try:
        rate = cap.get(cv2.CAP_PROP_FPS)
        if not 0 < rate <= 240:
            raise ValueError("Cannot read video FPS.")
        if start and not cap.set(cv2.CAP_PROP_POS_FRAMES, start):
            raise ValueError("Cannot seek to start.")
        points = []
        previous = start - 1
        for i in range(count):
            frame = start + round(i * rate / fps)
            if frame != previous:
                for _ in range(previous, frame):
                    if not cap.grab():
                        raise ValueError(f"Video ends before source frame {frame}. Shorten the range.")
                ok, image = cap.retrieve()
                if not ok:
                    raise ValueError(f"Cannot decode frame {frame}.")
                previous = frame
            h, w = image.shape[:2]
            if i == 0:
                result = dict(width=w, height=h, rate=rate, points=points)
            if (w, h) != (result["width"], result["height"]):
                raise ValueError("Variable frame size.")
            if req.get("preview"):
                scale = min(800 / w, 440 / h, 1)
                small = cv2.resize(image, None, fx=scale, fy=scale, interpolation=cv2.INTER_AREA)
                cv2.imencode(".jpg", small)[1].tofile(str(Path(req["preview"]) / f"{i}.jpg"))
            if count == 1:
                return result
            gray = cv2.cvtColor(image, cv2.COLOR_BGR2GRAY)
            if not i:
                x, y, a, b = req["roi"]
                if min(x, y) < 0 or min(a, b) < 8 or max(a, b) > 1024 or x+a > w or y+b > h:
                    raise ValueError("Select a region inside the frame, 8–1024 px per side.")
                anchor = gray[y:y+b, x:x+a].copy()
                if anchor.std() < 5:
                    raise ValueError("Select a region with more texture.")
                template, score = anchor, 1.
                lost = 0
            else:
                radius = min(240, max(32, max(a, b)//2) + lost*16)
                left, top = max(0, x-radius), max(0, y-radius)
                search = gray[top:y+b+radius, left:x+a+radius]
                response = cv2.matchTemplate(search, template, cv2.TM_CCOEFF_NORMED)
                _, score, _, (u, v) = cv2.minMaxLoc(response)
                patch = search[v:v+b, u:u+a]
                similarity = cv2.matchTemplate(patch, anchor, cv2.TM_CCOEFF_NORMED)[0, 0]
                score = min(score, float(similarity) + .15)
                if score < .62:
                    points.append(None)
                    lost += 1
                    continue
                x, y = left+u, top+v
                lost = 0
                template = cv2.addWeighted(anchor, .65, patch, .35, 0)
            points.append([x+a/2, y+b/2, round(score, 4)])
        return result
    finally:
        cap.release()


if __name__ == "__main__":
    try:
        print(json.dumps(track(json.load(sys.stdin))))
    except Exception as exc:
        sys.exit(str(exc))
