"""Exercise the built stdio server without touching any editor or project."""
import json
import subprocess
import sys
import tempfile
from pathlib import Path

import cv2
import numpy as np

tools = Path(__file__).resolve().parent
art = tools.parent / "artifacts"
exe = tools / "Compositor.Mcp/bin/Debug/net9.0-windows10.0.19041.0/Compositor.Mcp.exe"


def run(method, params):
    request = dict(jsonrpc="2.0", id=1, method=method, params=params)
    server.stdin.write(json.dumps(request)+"\n")
    server.stdin.flush()
    return json.loads(server.stdout.readline())


def audit(ref, candidates, output, **options):
    args = dict(reference=str(ref), candidates=list(map(str, candidates)), output=str(output), **options)
    return run("tools/call", dict(name="motion_audit", arguments=args))


def check(response):
    assert "result" in response, response
    result = response["result"]
    assert not result.get("isError"), result
    data = result["structuredContent"]
    assert data == json.loads(result["content"][0]["text"])
    assert all(Path(data[k]).is_file() for k in ["review", "summary", "metrics"])
    assert data["clock"] == "reference"
    return data


def synthetic(folder):
    files = []
    for label, fps in [("ref", 30), ("double", 60), ("freeze", 30)]:
        path = folder / (label+"=sample.avi")
        files.append(path)
        writer = cv2.VideoWriter(str(path), cv2.VideoWriter_fourcc(*"MJPG"), fps, (320, 180))
        assert writer.isOpened()
        for i in range(fps):
            frame = np.full((180, 320, 3), 19, np.uint8)
            x = 0 if label == "freeze" else (i*30//fps)*7
            frame[30:140, x:x+85] = (210, 80, 190)
            writer.write(frame)
        writer.release()
    def feedback(candidate):
        return run("tools/call", dict(name="editor_reference_feedback", arguments=dict(
            reference=str(files[0]), candidate=str(candidate), light=True, threshold=85)))

    identity = feedback(files[0])["result"]
    assert identity["structuredContent"] == json.loads(identity["content"][0]["text"])
    assert not any(identity["structuredContent"]["meanAbsolute"].values())
    assert feedback(files[1])["result"]["isError"]
    frozen_report = feedback(files[2])["result"]["structuredContent"]
    assert frozen_report["corrections"][10]["delta"] == [70, 0]
    assert frozen_report["meanAbsolute"]["changeError"] > 0
    assert "differenceGrids" not in frozen_report
    assert "error" in feedback("relative.avi")
    print("PASS: reference feedback, identity, clock rejection and correction direction")
    out = folder / "report"
    data = check(audit(files[0], files[1:], out, anchors="0,15,29",
                       regions=[dict(name="magenta", box=[0, 0, 1, 1], color="#D250BE", tolerance=35)]))
    assert Path(data["regions"]).is_file()
    same, frozen = data["candidates"]
    assert same["mean_ssim"] > .999 and same["decoded_frames"] == 60
    assert not same["checks"]["same_frame_rate"] and same["suppressed_motion_frames"] == 0
    assert frozen["suppressed_motion_frames"] >= 25
    assert "error" in audit(files[0], files[1:], out)
    assert "error" in audit(files[0], files[1:], folder/"other", anchors="--clean")
    assert not (folder/"other").exists()
    print("PASS: mixed fps, freeze, anchors, output protection, MCP response")


with subprocess.Popen([exe], cwd=art, stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                      text=True, encoding="utf8") as server:
    try:
        run("initialize", dict(protocolVersion="2025-06-18", capabilities={}, clientInfo=dict(name="audit-test", version="1")))
        assert any(t["name"]=="motion_audit" for t in run("tools/list", {})["result"]["tools"])
        assert any(t["name"]=="editor_reference_feedback" for t in run("tools/list", {})["result"]["tools"])
        if "--benchmark" in sys.argv:
            out = Path(tempfile.mkdtemp(dir=art, prefix="verified-fidelity-")) / "report"
            print(out, flush=True)
            candidates = sorted((art/"ds-homelander-27s").glob("DS_Homelander_27s_*fps*.mp4"))
            assert len(candidates) == 2
            data = check(audit(art/"comic-intro-20261115/reference-opening.mp4", candidates, out,
                               plan=str(art/"bench_v6_decon/deconstruction.json"), anchors="208,211,233,720,770"))
            assert all(c["shotsChecked"] == 25 for c in data["candidates"])
            (out/"mcp.json").write_text(json.dumps(data, indent=2, ensure_ascii=False), encoding="utf8")
            for c in data["candidates"]:
                print(c["fps"], c["mean_ssim"], c["beat_failure_rate"], c["suppressed_motion_frames"], c["visual_gate_pass"])
        else:
            with tempfile.TemporaryDirectory(dir=art) as tmp:
                synthetic(Path(tmp))
    finally:
        server.stdin.close()

