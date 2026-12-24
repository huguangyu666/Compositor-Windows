"""Turn shot-fidelity measurements into per-shot work items for an external editor."""
import argparse
import csv
import json
from pathlib import Path
from statistics import fmean


def check_expected_tracks(manifest, expected):
    """Verify the saved edit before interpreting a render comparison."""
    if not isinstance(expected, list) or not expected:
        raise ValueError("Expected a nonempty list of track requirements")
    checked = []
    for item in expected:
        name = item["layer"]
        layers = [layer for layer in manifest["layers"] if layer["name"] == name]
        if len(layers) != 1 or not layers[0].get("isVisible", True):
            raise ValueError(f"Missing, hidden or ambiguous layer: {name}")
        tracks = [t for t in manifest["timeline"]["tracks"] if t["layerID"] == layers[0]["id"]]
        if len(tracks) != 1 or tracks[0].get("media"):
            raise ValueError(f"Expected one native track: {name}")
        track = tracks[0]
        start, end = item["in"], item["outExclusive"]
        if not 0 <= start < end <= manifest["timeline"]["durationFrames"] or (
                track["inFrame"], track["outFrame"]) != (start, end):
            raise ValueError(f"Wrong clip range: {name}")
        for channel, frames in item.get("keys", {}).items():
            actual = {key["frame"] for key in track.get(channel, [])}
            if not frames or not set(frames) <= actual.intersection(range(start, end)):
                raise ValueError(f"Missing or out-of-clip keys: {name} {channel}")
        checked.append(name)
    return checked


def attach_layers(result, project, expected=None):
    manifest = json.loads((project / "manifest.json").read_text(encoding="utf-8"))
    timeline = manifest["timeline"]
    if timeline["durationFrames"] != result["frames"] or timeline["framesPerSecond"] != result["fps"]:
        raise ValueError("Project and audit clocks differ")
    if expected is not None:
        result["verifiedTracks"] = check_expected_tracks(manifest, expected)
    names = {layer["id"]: layer["name"] for layer in manifest["layers"]}
    for shot in result["shots"]:
        targets = set(shot["inspectMotionFrames"]) | {shot["worstVisualFrame"]}
        shot["editableLayers"] = []
        for track in timeline["tracks"]:
            if track.get("media"):
                continue
            start, end = track["inFrame"], track["outFrame"]
            if start >= shot["endExclusive"] or end <= shot["start"]:
                continue
            channels = {}
            for key, keys in track.items():
                if not isinstance(keys, list) or not keys or not isinstance(keys[0], dict) or "frame" not in keys[0]:
                    continue
                # Expose authored keys only. Interpolation is owned by the native evaluator.
                frames = [k["frame"] for k in keys]
                channels[key] = {"count": len(frames), "keysAtReviewFrames": sorted(targets.intersection(frames))}
            shot["editableLayers"].append({"layer": names[track["layerID"]], "in": start,
                                           "outExclusive": end, "channels": channels})
    return result


def feedback(report, label):
    summary = json.loads((report / "summary.json").read_text(encoding="utf-8"))
    candidate, = [c for c in summary["candidates"] if c["label"] == label]
    ref = summary["reference"]
    count = ref["decoded_frames"]
    if not candidate["technical_pass"] or count != candidate["decoded_frames"]:
        raise ValueError("A complete frame-aligned render is required")
    with (report / "metrics.csv").open(encoding="utf-8-sig", newline="") as stream:
        rows = [r for r in csv.DictReader(stream) if r["candidate"] == label]
    if [int(r["frame"]) for r in rows] != list(range(count)):
        raise ValueError("Missing, duplicate or unordered measurement rows")
    items = []
    next_frame = 0
    for shot in candidate["per_shot_fidelity"]:
        start, end = shot["startFrame"], shot["endFrameExclusive"]
        if start != next_frame or not start < end <= count:
            raise ValueError("The shot plan must cover the render exactly once")
        next_frame = end
        # A cut can hide missing action inside an otherwise still shot.
        segment = rows[start:end]
        changes = segment[1:]
        ref_motion = sum(float(r["reference_motion_delta"]) for r in changes)
        motion = sum(float(r["motion_delta"]) for r in changes)
        lost = [max(0, float(r["reference_motion_delta"]) - float(r["motion_delta"])) for r in changes]
        items.append({
            "shot": shot["shotId"], "start": start, "endExclusive": end,
            "meanSSIM": shot["mean_ssim"], "edgeDice": shot["mean_edge_dice"],
            "motionRatioExcludingCut": round(motion / ref_motion, 4) if ref_motion else None,
            "missingMotion": round(sum(lost), 5),
            "inspectMotionFrames": [start + i + 1 for i in sorted(
                range(len(lost)), key=lost.__getitem__, reverse=True)[:3] if lost[i] > 0],
            "worstVisualFrame": int(min(segment, key=lambda r: float(r["ssim"]))["frame"]),
            "meanAbsoluteError": round(fmean(float(r["mae"]) for r in segment), 5),
        })
    if next_frame != count:
        raise ValueError("Incomplete shot plan")
    return {"candidate": label, "frames": count, "fps": ref["fps"],
            "visualGate": candidate["visual_gate_pass"],
            "shots": sorted(items, key=lambda item: -item["missingMotion"])}


def compare_shots(current, baseline):
    def index(result):
        return {(s["shot"], s["start"], s["endExclusive"]): s for s in result["shots"]}

    new, old = index(current), index(baseline)
    if new.keys() != old.keys() or any(current[k] != baseline[k] for k in ("fps", "frames")):
        raise ValueError("Comparison requires identical shots and clocks")
    regressions = []
    for key, shot in new.items():
        delta = {k: round(shot[k] - old[key][k], 6)
                 for k in ("meanSSIM", "edgeDice", "missingMotion", "meanAbsoluteError")}
        shot["delta"] = delta
        # Small encoding changes outside the edited cut are common with inter-frame codecs.
        if (delta["meanSSIM"] < -.01 or delta["edgeDice"] < -.01
                or delta["missingMotion"] > .02 or delta["meanAbsoluteError"] > .005):
            regressions.append(shot["shot"])
    current["baseline"] = baseline["candidate"]
    current["reviewRegressions"] = regressions
    return current


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("report", type=Path)
    parser.add_argument("label")
    parser.add_argument("--baseline", nargs=2, metavar=("REPORT", "LABEL"))
    parser.add_argument("--project", type=Path, help="Matching native .comp package")
    parser.add_argument("--expect-tracks", type=Path, help="JSON list of layer, in, outExclusive and optional keys")
    parser.add_argument("--shot", help="Return only the specified shot after full validation")
    args = parser.parse_args()
    result = feedback(args.report, args.label)
    if args.baseline:
        folder, label = args.baseline
        other = Path(folder)
        def reference(path):
            return json.loads((path / "summary.json").read_text(encoding="utf8"))["reference"]
        if reference(args.report) != reference(other):
            parser.error("Reference metadata differs between audits")
        compare_shots(result, feedback(other, label))
    if args.expect_tracks and not args.project:
        parser.error("--expect-tracks requires --project")
    if args.project:
        expected = None
        if args.expect_tracks:
            expected = json.loads(args.expect_tracks.read_text(encoding="utf-8-sig"))
            if expected is None:
                parser.error("Expected a track list")
        attach_layers(result, args.project, expected)
    if args.shot:
        result["shots"] = [shot for shot in result["shots"] if shot["shot"] == args.shot]
        if not result["shots"]:
            parser.error("Unknown shot")
    print(json.dumps(result, indent=2))
