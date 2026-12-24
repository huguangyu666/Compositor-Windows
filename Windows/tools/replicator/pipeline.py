"""Video replication pipeline."""
import argparse, json
from pathlib import Path

import cv2
import numpy as np

from .assets_closed_loop import composite_score, resolve_beat_assets
from .comp_exporter import export_comp_package, validate_comp_package
from .puppet_fitter import fit_puppet_mesh_beat
from .rigid_fitter import fit_rigid_beat
from .segmentation import classify_beat, detect_persistent_ui_regions, purify_reference_frames, segment_video_beats
from .visual_diff_loop import refine_beat_closed_loop, save_diff_heatmap
from .webscene_fitter import fit_webscene_beat

DEFAULT_OUT = Path("replicator_out")

def load_video_frames(video_path: str | Path, max_frames: int | None = None) -> tuple[list[np.ndarray], float]:
    cap = cv2.VideoCapture(str(video_path))
    if not cap.isOpened(): raise ValueError(f"Cannot open video: {video_path}")
    fps = float(cap.get(cv2.CAP_PROP_FPS) or 0.0)
    if not np.isfinite(fps) or fps <= 0.0: fps = 24.0
    frames, limit = [], None if max_frames is None else max(0, int(max_frames))
    while limit is None or len(frames) < limit:
        ok, frame = cap.read()
        if not ok: break
        frames.append(cv2.cvtColor(frame, cv2.COLOR_BGR2RGB))
    cap.release()
    if not frames: raise ValueError(f"No frames decoded from: {video_path}")
    return frames, fps

def _rgb(frame, size=None):
    image = np.asarray(frame)
    if image.ndim == 2: image = cv2.cvtColor(image, cv2.COLOR_GRAY2RGB)
    elif image.shape[2] == 4: image = cv2.cvtColor(image, cv2.COLOR_RGBA2RGB)
    if size is not None and (image.shape[1], image.shape[0]) != size:
        image = cv2.resize(image, size, interpolation=cv2.INTER_AREA)
    return np.ascontiguousarray(np.clip(image, 0, 255).astype(np.uint8))

def save_contact_sheet(rendered_frames, target_frames, out_path, max_tiles=12) -> Path:
    target_frames, rendered_frames = list(target_frames), list(rendered_frames)
    count = min(len(target_frames), len(rendered_frames), max(1, int(max_tiles)))
    if count == 0: raise ValueError("No frames for contact sheet")
    picks = np.linspace(0, min(len(target_frames), len(rendered_frames)) - 1, count).round().astype(int)
    pairs = []
    for i in picks:
        target = _rgb(target_frames[int(i)])
        size = (target.shape[1], target.shape[0])
        pairs.append(np.concatenate((target, _rgb(rendered_frames[int(i)], size)), axis=1))
    tile_h, tile_w = pairs[0].shape[:2]
    cols = min(3, len(pairs)); rows = (len(pairs) + cols - 1) // cols
    sheet = np.full((rows * tile_h, cols * tile_w, 3), 255, dtype=np.uint8)
    for i, pair in enumerate(pairs):
        row, col = divmod(i, cols)
        sheet[row * tile_h:(row + 1) * tile_h, col * tile_w:(col + 1) * tile_w] = pair
    out_path = Path(out_path); out_path.parent.mkdir(parents=True, exist_ok=True)
    from PIL import Image
    Image.fromarray(sheet).save(out_path)
    return out_path

def save_comparison_video(rendered_frames, target_frames, out_path, fps=24.0) -> Path:
    target_frames, rendered_frames = list(target_frames), list(rendered_frames)
    count = min(len(target_frames), len(rendered_frames))
    if count == 0: raise ValueError("No frames for comparison video")
    first = _rgb(target_frames[0]); size = (first.shape[1], first.shape[0])
    pairs = [np.concatenate((_rgb(t, size), _rgb(r, size)), axis=1)
             for t, r in zip(target_frames[:count], rendered_frames[:count])]
    if pairs[0].shape[0] % 2:
        pairs = [cv2.copyMakeBorder(p, 0, 1, 0, 0, cv2.BORDER_REPLICATE) for p in pairs]
    pair_h, pair_w = pairs[0].shape[:2]
    out_path = Path(out_path); out_path.parent.mkdir(parents=True, exist_ok=True)
    try:
        import imageio_ffmpeg
        writer = imageio_ffmpeg.write_frames(str(out_path), size=(pair_w, pair_h), fps=float(fps), codec="libx264", pix_fmt_in="rgb24", pix_fmt_out="yuv420p")
        writer.send(None)
        for pair in pairs: writer.send(pair.tobytes())
        writer.close()
    except Exception:
        writer = cv2.VideoWriter(str(out_path), cv2.VideoWriter_fourcc(*"mp4v"), float(fps), (pair_w, pair_h))
        if not writer.isOpened(): raise RuntimeError(f"Cannot write video: {out_path}")
        for pair in pairs: writer.write(cv2.cvtColor(pair, cv2.COLOR_RGB2BGR))
        writer.release()
    return out_path

def replicate_video(video_path=None, out_dir=DEFAULT_OUT, frames_rgb=None, fps=None, asset_dirs=None, allow_cloud_gen=False, max_rounds=3, target_score=0.88, max_frames=None, cloud_redraw_fn=None) -> dict:
    out_dir = Path(out_dir); out_dir.mkdir(parents=True, exist_ok=True)
    if frames_rgb is None:
        if video_path is None: raise ValueError("video_path or frames_rgb is required")
        frames, actual_fps = load_video_frames(video_path, max_frames)
    else:
        frames = [_rgb(frame) for frame in frames_rgb]
        actual_fps = float(fps or 24.0)
        if not np.isfinite(actual_fps) or actual_fps <= 0.0: actual_fps = 24.0
    if not frames: raise ValueError("No frames to replicate")
    ui_info = detect_persistent_ui_regions(frames)
    ui_mask = ui_info["uiMask"]
    clean_frames = purify_reference_frames(frames, ui_info)
    beats = segment_video_beats(clean_frames, ui_mask)
    rendered = [np.zeros_like(frame) for frame in clean_frames]
    height, width = clean_frames[0].shape[:2]
    beat_records, summaries, cloud_calls = [], [], 0; (out_dir / "diff_heatmaps").mkdir(parents=True, exist_ok=True)
    for index, beat in enumerate(beats):
        start, end = int(beat["start"]), int(beat["end"])
        target = clean_frames[start:end + 1]
        route = classify_beat(target, ui_mask)["route"]
        beat_payload = {**beat, "frames": target, "route": route}
        assets = resolve_beat_assets(beat_payload, asset_dirs=asset_dirs, ui_mask=ui_mask, allow_cloud_gen=allow_cloud_gen, cloud_redraw_fn=cloud_redraw_fn)
        cloud_calls += int(bool(assets.get("cloudCalled")))
        if route == "graphic":
            web_fit = fit_webscene_beat(target, ui_mask=ui_mask, fps=actual_fps)
            fit = web_fit
            web_frames = web_fit.get("renderedFrames") or []
            if len(target) == 1 and web_frames:
                single_score = composite_score(web_frames[0], target[0], ui_mask)["score"]
                if single_score < 0.78:
                    fit = fit_rigid_beat(target, assets["bgRgb"], assets.get("fgRgba"), ui_mask=ui_mask, fps=actual_fps)
            elif web_frames and assets.get("provenance", {}).get("source") != "target_fallback":
                count_w = min(len(target), len(web_frames))
                web_mean = float(np.mean([composite_score(web_frames[i], target[i], ui_mask)["score"] for i in range(count_w)])) if count_w else 0.0
                if assets.get("compositeScore", 0.0) >= 0.78 or web_mean < 0.74:
                    alt_fit = None
                    if assets.get("fgRgba") is not None:
                        try:
                            alt_fit = fit_puppet_mesh_beat(target, assets["bgRgb"], assets["fgRgba"], ui_mask=ui_mask, fps=actual_fps)
                        except Exception:
                            alt_fit = None
                    if alt_fit is None:
                        alt_fit = fit_rigid_beat(target, assets["bgRgb"], assets.get("fgRgba"), ui_mask=ui_mask, fps=actual_fps)
                    alt_frames = alt_fit.get("renderedFrames") or []
                    count = min(count_w, len(alt_frames))
                    if count:
                        alt_mean = float(np.mean([composite_score(alt_frames[i], target[i], ui_mask)["score"] for i in range(count)]))
                        if alt_mean > web_mean + 0.02:
                            fit = alt_fit
        elif route == "deformable" and assets.get("fgRgba") is not None:
            try:
                puppet_fit = fit_puppet_mesh_beat(target, assets["bgRgb"], assets["fgRgba"], ui_mask=ui_mask, fps=actual_fps)
                rigid_fit = fit_rigid_beat(target, assets["bgRgb"], assets["fgRgba"], ui_mask=ui_mask, fps=actual_fps)
                p_frames = puppet_fit.get("renderedFrames") or []
                r_frames = rigid_fit.get("renderedFrames") or []
                if len(target) >= 5 and p_frames and r_frames:
                    probes = sorted({0, len(target) // 2, len(target) - 1})
                    p_sc = float(np.mean([composite_score(p_frames[k], target[k], ui_mask)["score"] for k in probes]))
                    r_sc = float(np.mean([composite_score(r_frames[k], target[k], ui_mask)["score"] for k in probes]))
                    fit = rigid_fit if r_sc >= p_sc - 0.01 else puppet_fit
                else:
                    fit = puppet_fit
            except Exception:
                fit = fit_rigid_beat(target, assets["bgRgb"], assets.get("fgRgba"), ui_mask=ui_mask, fps=actual_fps)
        else: fit = fit_rigid_beat(target, assets["bgRgb"], assets.get("fgRgba"), ui_mask=ui_mask, fps=actual_fps)
        refined = refine_beat_closed_loop(beat_payload, assets, fit, ui_mask=ui_mask, fps=actual_fps, max_rounds=max_rounds, target_score=target_score)
        best_fit, diag = refined["fitResult"], refined["diagnosis"]
        beat_rendered = [_rgb(frame, (width, height)) for frame in best_fit["renderedFrames"]]
        worst = min(max(int(diag.get("worstFrameIndex", 0)), 0), len(beat_rendered) - 1, len(target) - 1)
        heat_path = save_diff_heatmap(beat_rendered[worst], target[worst], out_dir / "diff_heatmaps" / f"beat_{index:02d}_worst.png", ui_mask=ui_mask)
        for offset, frame in enumerate(beat_rendered):
            if start + offset < len(rendered): rendered[start + offset] = frame
        beat_records.append({"start": start, "end": end, "route": best_fit.get("route", route), "assets": assets, "fit": best_fit})
        summaries.append({"index": index, "start": start, "end": end, "route": route, "initialScore": refined.get("initialScore"), "finalScore": refined.get("finalScore"), "worstFrame": worst, "heatmap": str(heat_path)})
    scores_all = [float(composite_score(rendered[i], clean_frames[i], ui_mask)["score"]) for i in range(len(clean_frames))]
    comp_path = Path(export_comp_package(out_dir / "Replicated.comp", width, height, actual_fps, len(clean_frames), beat_records))
    validation = validate_comp_package(comp_path)
    contact = save_contact_sheet(rendered, clean_frames, out_dir / "dense_contact.png")
    compare = save_comparison_video(rendered, clean_frames, out_dir / "Compare_Replicator.mp4", fps=actual_fps)
    result = {
        "meanScore": float(np.mean(scores_all)), "minScore": float(np.min(scores_all)),
        "compPath": str(comp_path), "compValidation": validation,
        "contactSheetPath": str(contact), "compareVideoPath": str(compare),
        "cloudCalls": cloud_calls, "beats": summaries,
        "uiSummary": {"subtitleBandTopY": ui_info["subtitleBandTopY"],
                      "subtitleBandBottomY": ui_info["subtitleBandBottomY"],
                      "watermarkCount": len(ui_info["watermarkBoxes"])},
    }
    (out_dir / "report.json").write_text(json.dumps({**result, "scores": scores_all}, indent=2, default=str), encoding="utf-8")
    return result

def main(argv=None) -> int:
    parser = argparse.ArgumentParser(description="Replicate video to a Compositor package")
    parser.add_argument("--video", required=True); parser.add_argument("--out", default=str(DEFAULT_OUT))
    parser.add_argument("--assets-dir", action="append"); parser.add_argument("--allow-cloud-gen", action="store_true")
    parser.add_argument("--max-rounds", type=int, default=3); parser.add_argument("--target-score", type=float, default=0.88)
    parser.add_argument("--max-frames", type=int)
    args = parser.parse_args(argv)
    result = replicate_video(args.video, Path(args.out), asset_dirs=args.assets_dir, allow_cloud_gen=args.allow_cloud_gen, max_rounds=args.max_rounds, target_score=args.target_score, max_frames=args.max_frames)
    print(json.dumps(result, indent=2, default=str))
    return 0
if __name__ == "__main__": raise SystemExit(main())
