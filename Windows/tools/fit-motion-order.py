"""Estimate native position and scale corrections from a matched pair of renders."""
import argparse
import json
from pathlib import Path

import cv2
import numpy as np


def estimate(source, target):
    h, w = source.shape
    center = np.array([w / 2, h / 2])
    mask = np.zeros_like(source)
    mask[int(h*.11):int(h*.83), 6:-6] = 255
    points = cv2.goodFeaturesToTrack(source, 240, .004, 6, mask=mask)
    if points is None or len(points) < 6:
        return None
    moved, status, errors = cv2.calcOpticalFlowPyrLK(source, target, points, None,
                                                    winSize=(23, 23), maxLevel=3)
    ok = (status[:, 0] == 1) & (errors[:, 0] < 28)
    if ok.sum() < 6:
        return None
    a, b = points[ok, 0], moved[ok, 0]
    affine, inliers = cv2.estimateAffinePartial2D(a, b, ransacReprojThreshold=1.8)
    if affine is None or inliers.sum() < max(5, len(a)*.30):
        return None
    use = inliers.ravel().astype(bool)
    a, b = a[use], b[use]
    scale = float(np.hypot(*affine[:, 0]))
    # Evaluate a translation separately so a few features cannot force an unstable zoom.
    def loss(img):
        diff = np.abs(img.astype(np.float32)-target)
        return np.mean(np.minimum(diff, 65) * np.where(mask, 1., .35))

    base = loss(source)
    best, correction = base, None
    for s in (1., scale):
        if not .92 < s < 1.14:
            continue
        shift = np.median(b-center-(a-center)*s, axis=0)
        if np.any(np.abs(shift) > [w*.085, h*.12]):
            continue
        m = np.array([[s, 0, (1-s)*center[0]+shift[0]], [0, s, (1-s)*center[1]+shift[1]]])
        warped = cv2.warpAffine(source, m, (w,h), borderMode=cv2.BORDER_REPLICATE)
        score = loss(warped)
        if score < best - .04 and score < base*.982:
            best, correction = score, (s, shift)
    return correction


def make_order(project, video, reference, layers):
    manifest = json.loads((project / "manifest.json").read_text(encoding="utf-8"))
    timeline = manifest["timeline"]
    names = {l["id"]: l for l in manifest["layers"]}
    tracks = {}
    for t in timeline["tracks"]:
        layer = names[t["layerID"]]
        if layer["name"] not in layers:
            continue
        if (t.get("media") or not layer.get("imageFile") or layer["transform"].get("rotation",0)
                or any(key["value"] for key in t.get("rotation", [])) or t.get("motionEffects")):
            raise ValueError("Only unrotated image layers without motion effects are supported")
        clock = list(range(t["inFrame"], t["outFrame"]))
        for channel in ("positionX", "positionY", "scaleX", "scaleY"):
            if [k["frame"] for k in t.get(channel, [])] != clock:
                raise ValueError(f"{layer['name']} needs dense {channel} keys before fitting")
        for f in range(t["inFrame"], t["outFrame"]):
            if f in tracks:
                raise ValueError("Select a single moving plane per frame")
            tracks[f] = layer, t
    if {layer["name"] for layer,_ in tracks.values()} != layers:
        raise ValueError("Requested layer not found")
    w,h = manifest["width"],manifest["height"]
    videos = [cv2.VideoCapture(str(p)) for p in (video,reference)]
    order = []
    try:
        for cap in videos:
            if not cap.isOpened() or abs(cap.get(cv2.CAP_PROP_FPS)-timeline["framesPerSecond"]) > .001:
                raise ValueError("Video clock mismatch")
        for f in range(timeline["durationFrames"]):
            frames = [cap.read()[1] for cap in videos]
            if any(im is None or im.shape[:2] != (h,w) for im in frames):
                raise ValueError(f"Missing or mis-sized frame {f}")
            if f not in tracks:
                continue
            layer, track = tracks[f]
            small = [cv2.cvtColor(cv2.resize(im,(w//2,h//2),interpolation=cv2.INTER_AREA),
                                  cv2.COLOR_BGR2GRAY) for im in frames]
            correction = estimate(*small)
            if correction is None:
                continue
            scale, delta = correction
            values = {}
            for axis, size, dim, offset in zip("XY",layer["transform"]["size"],(w,h),delta):
                def value(channel):
                    return next(k["value"] for k in track[channel+axis] if k["frame"] == f)
                pos = dim/2 + (value("position")-dim/2)*scale + offset*dim/(dim//2)
                sc = value("scale")*scale
                if min(pos,dim-pos)+size*sc/2 < dim+1:
                    break
                values["Position"+axis] = round(float(pos),4)
                values["Scale"+axis] = round(float(sc),6)
            else:
                order.append({"layer":layer["name"], "frame":f, "values":values})
        if any(cap.read()[0] for cap in videos):
            raise ValueError("Render outlasts project")
    finally:
        for cap in videos:
            cap.release()
    return order


def overlay_margins(order, width, height):
    """Guard bands for plates with embedded captions in the 720p MV renderer."""
    if (width, height) != (1280, 720):
        raise ValueError("The current caption layout requires a 1280 x 720 canvas")
    margins = {}
    for item in order:
        key = item["values"]
        drift = max(abs(key["Position"+axis] - half) + half*abs(key["Scale"+axis]-1)
                    for axis, half in (("X", width/2), ("Y", height/2)))
        layer = item["layer"]
        margins[layer] = max(margins.get(layer, 0), min(120, round(drift+3)))
    return margins


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("project","video","reference","output"):
        parser.add_argument(name,type=Path)
    parser.add_argument("--layers",nargs="+",required=True)
    parser.add_argument("--pins", type=Path, help="Write an optional MV caption guard order")
    args = parser.parse_args()
    if args.pins and (args.pins.exists() or args.pins.resolve() == args.output.resolve()):
        parser.error("Use a new and separate pins file")
    cv2.setNumThreads(2)
    result = make_order(args.project,args.video,args.reference,set(args.layers))
    if not result:
        parser.error("No supported motion correction improved the match")
    if args.pins:
        manifest = json.loads((args.project / "manifest.json").read_text(encoding="utf-8"))
        margins = overlay_margins(result, manifest["width"], manifest["height"])
    with args.output.open("x",encoding="utf-8") as stream:
        json.dump(result,stream,indent=2)
    if args.pins:
        with args.pins.open("x",encoding="utf-8") as stream:
            json.dump(margins, stream, indent=2)
    print(len(result), "frame corrections")
