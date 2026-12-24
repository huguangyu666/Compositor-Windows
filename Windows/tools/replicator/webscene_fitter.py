"""Fit animated vector/glow scenes to beat frames and rasterize them headlessly."""

from __future__ import annotations

import base64, json, os
from typing import Any
import cv2, numpy as np

from .assets_closed_loop import composite_score

_HTML_LIMIT = 262144
_BG_STRIP = 0.12
_KMEANS, _K_ITERS, _K_EPS, _K_TRIES = 6, 24, 0.1, 2
_POLY_EPS, _MIN_AREA_RATIO, _MIN_AREA_PX, _COMPACT, _MORPH = 0.006, 0.0004, 4.0, 0.008, 3
_INPAINT, _FEATURES, _QUALITY, _FEATURE_DISTANCE = 3, 600, 0.01, 8
_LK, _LEVELS, _RANSAC, _MOTION = 21, 3, 3.0, 0.001
_LK_ITERS, _LK_EPS, _SCALE_EPS, _ROT_EPS = 30, 0.01, 0.0025, 0.0025
_GLOW_PCT, _GLOW_FLOOR, _GLOW_AREA, _GLOW_MAX = 99.5, 16.0, 0.45, 8
_GLOW_ROUND, _GLOW_ALPHA, _GLOW_SCALE = 0.25, 0.15, 2.0
_BROWSER_PATHS = (
    r"C:\Program Files\Google\Chrome\Application\chrome.exe",
    r"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe",
    r"C:\Program Files\Microsoft\Edge\Application\msedge.exe",
    r"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
    r"C:\Program Files\Chromium\Application\chrome.exe",
)

_WEBSCENE_HTML = """<!doctype html><html><head><meta charset="utf-8"><style>html,body{margin:0;background:#000;overflow:hidden}canvas{display:block}</style></head><body><canvas id="scene" width="__WIDTH__" height="__HEIGHT__"></canvas><script>
"use strict";const SPEC=__SCENE__,canvas=document.getElementById("scene"),ctx=canvas.getContext("2d"),width=canvas.width,height=canvas.height;
const clamp=v=>Math.max(0,Math.min(1,Number(v)||0)),rgb=c=>"rgb("+[0,1,2].map(i=>Math.max(0,Math.min(255,Number((c||[])[i])||0))).join(",")+")";
const rgba=(c,a)=>{const s=String(c||"#fff").replace("#",""),n=parseInt(s.length===3?s.split("").map(x=>x+x).join(""):s,16);return "rgba("+((n>>16)&255)+","+((n>>8)&255)+","+(n&255)+","+clamp(a)+")";};
const hex6=c=>{const m=/^#?([0-9a-f]{6})$/i.exec(String(c||""));return m?[0,1,2].map(i=>parseInt(m[1].substr(i*2,2),16)):null;};
const mixColor=(a,b,u)=>{const p=hex6(a),q=hex6(b);if(p&&q&&(p[0]!==q[0]||p[1]!==q[1]||p[2]!==q[2]))return rgb([0,1,2].map(i=>Math.round(p[i]+(q[i]-p[i])*clamp(u))));return a;};
const mixRGB=(x,y,u,fb)=>{const p=Array.isArray(x)?x:fb,q=Array.isArray(y)?y:(Array.isArray(x)?x:fb);return [0,1,2].map(i=>{const s=Number(p&&p[i]),e=Number(q&&q[i]);return Number.isFinite(s)&&Number.isFinite(e)?s+(e-s)*u:(Number.isFinite(s)?s:0)});};
function sample(keys,frame,baseAlpha){
 const fallback={dx:0,dy:0,scale:1,rot:0,alpha:Number(baseAlpha??1)},norm=o=>({dx:Number(o.dx??0),dy:Number(o.dy??0),scale:Number(o.scale??1),rot:Number(o.rot??0),alpha:Number(o.alpha??baseAlpha??1),c0:o.color,c1:o.color,u:0});
 if(!keys||!keys.length)return fallback;
 const ks=keys.slice().sort((a,b)=>a.frame-b.frame);if(frame<=ks[0].frame)return norm(ks[0]);
 for(let i=1;i<ks.length;i++)if(frame<=ks[i].frame){const prev=ks[i-1],next=ks[i],a=norm(prev),b=norm(next),t=clamp((frame-prev.frame)/((next.frame-prev.frame)||1));return {dx:a.dx+(b.dx-a.dx)*t,dy:a.dy+(b.dy-a.dy)*t,scale:a.scale+(b.scale-a.scale)*t,rot:a.rot+(b.rot-a.rot)*t,alpha:a.alpha+(b.alpha-a.alpha)*t,c0:prev.color,c1:next.color,u:t};}
 return norm(ks[ks.length-1]);
}
function gradient(frame){
 let top=SPEC.bgTop,bottom=SPEC.bgBottom,keys=SPEC.bgKeys;
 if(Array.isArray(keys)&&keys.length){
  const ks=keys.slice().sort((a,b)=>Number(a.frame)-Number(b.frame));let a=ks[0],b=ks[0];
  if(frame>Number(ks[0].frame)){a=b=ks[ks.length-1];for(let i=1;i<ks.length;i++)if(frame<=Number(ks[i].frame)){a=ks[i-1];b=ks[i];break;}}
  const u=a===b?0:clamp((frame-Number(a.frame))/((Number(b.frame)-Number(a.frame))||1));
  top=mixRGB(a.bgTop,b.bgTop,u,SPEC.bgTop);bottom=mixRGB(a.bgBottom,b.bgBottom,u,SPEC.bgBottom);
 }
 const g=ctx.createLinearGradient(0,0,0,height);g.addColorStop(0,rgb(top));g.addColorStop(1,rgb(bottom));ctx.fillStyle=g;ctx.fillRect(0,0,width,height);
}
function speedlines(s){
 if(!s)return;const count=Math.max(0,Math.floor(Number(s.count??0)));if(!count)return;const cx=Number(s.cx??width/2),cy=Number(s.cy??height/2),r0=Number(s.inner??0),r1=Number(s.outer??Math.max(width,height)),lw=Math.max(.5,Number(s.width??1));
 ctx.save();ctx.translate(cx,cy);ctx.rotate(Number(s.rot??0));ctx.globalAlpha=clamp(s.alpha??1);ctx.strokeStyle=s.color||"#fff";ctx.lineWidth=lw;
 for(let i=0;i<count;i++){const a=(i/count)*Math.PI*2+Number(s.offset??0);ctx.beginPath();ctx.moveTo(Math.cos(a)*r0,Math.sin(a)*r0);ctx.lineTo(Math.cos(a)*r1,Math.sin(a)*r1);ctx.stroke();}ctx.restore();
}
function layers(frame){
 (SPEC.layers||[]).forEach(layer=>{const p=layer.points||[];if(p.length<3)return;const k=sample(layer.keyframes,frame,layer.alpha??1),base=layer.color||"#fff",fill=mixColor(k.c0||base,k.c1||base,k.u||0),cx=Number(layer.cx??0),cy=Number(layer.cy??0);
  ctx.save();ctx.translate(cx+k.dx,cy+k.dy);ctx.rotate(k.rot);ctx.scale(k.scale,k.scale);ctx.translate(-cx,-cy);ctx.globalAlpha=clamp(k.alpha);ctx.fillStyle=fill;
  ctx.beginPath();ctx.moveTo(Number(p[0][0]),Number(p[0][1]));for(let i=1;i<p.length;i++)ctx.lineTo(Number(p[i][0]),Number(p[i][1]));ctx.closePath();ctx.fill();ctx.restore();});
}
function glows(frame,above){
 const top=!!above;(SPEC.glows||[]).forEach(g=>{if((g.above!==false)!==top)return;const k=sample(g.keyframes,frame,g.alpha??1),radius=Math.max(0,Number(g.radius??0)*k.scale);if(!radius)return;
  ctx.save();ctx.translate(Number(g.x??0)+k.dx,Number(g.y??0)+k.dy);ctx.rotate(k.rot);const grad=ctx.createRadialGradient(0,0,0,0,0,radius);grad.addColorStop(0,rgba(g.color,1));grad.addColorStop(1,rgba(g.color,0));
  ctx.globalCompositeOperation="lighter";ctx.globalAlpha=clamp(k.alpha);ctx.fillStyle=grad;ctx.beginPath();ctx.arc(0,0,radius,0,Math.PI*2);ctx.fill();ctx.restore();});
}
function wipe(w){
 if(!w)return;const p=clamp(w.progress??0);if(p<=0)return;const slant=Number(w.slant??Math.tan(Number(w.angle??Math.PI/4))),edge=p*width;
 ctx.save();ctx.globalAlpha=clamp(w.alpha??1);ctx.fillStyle=w.color||"#000";ctx.beginPath();ctx.moveTo(0,0);ctx.lineTo(edge,0);ctx.lineTo(edge+slant*height,height);ctx.lineTo(0,height);ctx.closePath();ctx.fill();ctx.restore();
}
window.renderFrame=function(opts){
 const o=opts||{},f=Number(o.localFrame??o.frame??0);ctx.setTransform(1,0,0,1,0,0);ctx.globalAlpha=1;ctx.globalCompositeOperation="source-over";ctx.clearRect(0,0,width,height);
 gradient(f);speedlines(SPEC.speedlines);glows(f,false);layers(f);glows(f,true);wipe(SPEC.wipe);return canvas;
};
window.renderFrame({frame:0,localFrame:0});
</script></body></html>"""


def _find_browser_executable() -> str | None:
    candidates = [os.environ.get("REPLICATOR_BROWSER", "")]
    local = os.environ.get("LOCALAPPDATA")
    if local:
        candidates += [os.path.join(local, *parts) for parts in (("Google", "Chrome", "Application", "chrome.exe"), ("Microsoft", "Edge", "Application", "msedge.exe"))]
    candidates += list(_BROWSER_PATHS)
    return next((path for path in candidates if path and os.path.exists(os.path.expandvars(os.path.expanduser(path)))), None)


def _hex_color(color: Any) -> str:
    values = np.clip(np.asarray(color, dtype=np.float32).reshape(-1)[:3].round(), 0, 255).astype(int)
    return "#{:02x}{:02x}{:02x}".format(*(int(v) for v in values))


def build_webscene_html(scene_spec: dict, width: int, height: int) -> str:
    width, height = int(width), int(height)
    if width <= 0 or height <= 0:
        raise ValueError("webScene dimensions must be positive")
    payload = json.dumps(scene_spec, ensure_ascii=False, separators=(",", ":")).replace("</", "<\\/")
    html = _WEBSCENE_HTML.replace("__WIDTH__", str(width)).replace("__HEIGHT__", str(height)).replace("__SCENE__", payload)
    if len(html.encode("utf-8")) >= _HTML_LIMIT:
        raise ValueError("webScene HTML exceeds the 256 KiB limit")
    return html


def render_webscene_frames(html: str, width: int, height: int, fps: float, num_frames: int) -> list[np.ndarray]:
    from playwright.sync_api import sync_playwright

    count = max(0, int(num_frames))
    if not count:
        return []
    width, height, fps = int(width), int(height), float(fps) if float(fps) > 0 else 1.0
    launch_args: dict[str, Any] = {"headless": True}
    executable = _find_browser_executable()
    if executable:
        launch_args["executable_path"] = executable
    frames: list[np.ndarray] = []
    with sync_playwright() as playwright:
        browser = playwright.chromium.launch(**launch_args)
        try:
            page = browser.new_page(viewport={"width": width, "height": height})
            page.set_content(html)
            for index in range(count):
                data_url = page.evaluate(
                    """(o) => {
                      window.renderFrame({frame:o.frame, localFrame:o.frame, time:o.frame/o.fps,
                        localTime:o.frame/o.fps, fps:o.fps, width:o.width, height:o.height});
                      return document.getElementById('scene').toDataURL('image/png');
                    }""",
                    {"frame": index, "fps": fps, "width": width, "height": height},
                )
                raw = np.frombuffer(base64.b64decode(data_url.partition(",")[2]), dtype=np.uint8)
                frame = cv2.imdecode(raw, cv2.IMREAD_COLOR)
                if frame is None:
                    raise RuntimeError(f"Could not decode rendered frame {index}")
                frames.append(cv2.cvtColor(frame, cv2.COLOR_BGR2RGB))
        finally:
            browser.close()
    return frames


def _extract_frame_shapes(frame: np.ndarray, valid: np.ndarray | None, min_area: float, max_area: float):
    """Segment one frame against its own vertical gradient and vectorize the blobs."""
    image = np.asarray(frame, dtype=np.uint8)
    if image.ndim == 2:
        image = cv2.cvtColor(image, cv2.COLOR_GRAY2RGB)
    elif image.shape[2] > 3:
        image = image[..., :3]
    height, width = image.shape[:2]
    allowed = np.ones((height, width), bool)
    if valid is not None:
        candidate = np.asarray(valid)
        if candidate.shape[:2] == (height, width):
            allowed = candidate > 0
    strip = max(1, int(round(height * _BG_STRIP)))
    strip = min(strip, max(1, height // 3))

    def _edge_color(rows: np.ndarray) -> np.ndarray:
        samples = image[rows][allowed[rows]]
        if not len(samples):
            samples = image[rows].reshape(-1, 3)
        return np.median(samples, axis=0).round().astype(np.uint8)

    bg_top, bg_bottom = _edge_color(np.arange(strip)), _edge_color(np.arange(height - strip, height))
    gradient_col = np.linspace(bg_top, bg_bottom, height, dtype=np.float32).reshape(height, 1, 3)
    raw_dist = np.linalg.norm(image.astype(np.float32) - gradient_col, axis=2)
    raw_dist[~allowed] = 0.0
    scaled = cv2.normalize(raw_dist, None, 0, 255, cv2.NORM_MINMAX).astype(np.uint8) if raw_dist.max() > 0 else np.zeros((height, width), np.uint8)
    threshold, _ = cv2.threshold(scaled, 0, 255, cv2.THRESH_BINARY + cv2.THRESH_OTSU)
    foreground = ((scaled > threshold) & (raw_dist >= 16.0) & allowed).astype(np.uint8) * 255
    kernel = cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (_MORPH, _MORPH))
    foreground = cv2.morphologyEx(foreground, cv2.MORPH_OPEN, kernel)
    foreground = cv2.morphologyEx(foreground, cv2.MORPH_CLOSE, kernel)
    foreground[~allowed] = 0

    min_area = max(0.0, float(min_area))
    max_area = float(max_area) if max_area is not None else float("inf")
    samples = image[foreground > 0].astype(np.float32)
    label_map = np.full((height, width), -1, np.int32)
    centers = np.empty((0, 3), np.float32)
    if len(samples) >= 3:
        count = min(_KMEANS, len(samples))
        try:
            _, labels, centers = cv2.kmeans(
                samples,
                count,
                None,
                (cv2.TERM_CRITERIA_EPS | cv2.TERM_CRITERIA_COUNT, _K_ITERS, _K_EPS),
                _K_TRIES,
                cv2.KMEANS_PP_CENTERS,
            )
            label_map[foreground > 0] = labels.reshape(-1)
        except cv2.error:
            centers = np.empty((0, 3), np.float32)

    shapes: list[list[Any]] = []

    def _make_shape(contour: np.ndarray) -> list[Any] | None:
        area = float(cv2.contourArea(contour))
        perimeter = float(cv2.arcLength(contour, True))
        if area < min_area or area > max_area or perimeter <= 0.0:
            return None
        if 4.0 * np.pi * area / (perimeter * perimeter) < _COMPACT:
            return None
        polygon = cv2.approxPolyDP(contour, _POLY_EPS * perimeter, True).reshape(-1, 2).astype(np.int32)
        if len(polygon) < 3:
            return None
        raster = np.zeros((height, width), np.uint8)
        cv2.fillPoly(raster, [polygon], 255)
        pixels = image[(raster > 0) & allowed]
        ys, xs = np.where((raster > 0) & allowed)
        if not len(pixels) or not len(xs):
            return None
        color = np.median(pixels.astype(np.float32), axis=0).astype(np.float32)
        return [polygon, color, np.array([float(xs.mean()), float(ys.mean())], np.float32), area]

    # Whole connected silhouettes first, so shaded polygons stay one shape instead of splitting per color.
    base_shapes: list[list[Any]] = []
    if foreground.any():
        base_contours, _ = cv2.findContours(foreground, cv2.RETR_EXTERNAL, cv2.CHAIN_APPROX_SIMPLE)
        for contour in base_contours:
            shape = _make_shape(contour)
            if shape is not None:
                base_shapes.append(shape)
                shapes.append(shape)

    # Cluster contours only survive outside every base silhouette or as a contrasty, clearly smaller inner detail.
    if len(centers):
        for cluster_index in range(len(centers)):
            cluster = ((label_map == cluster_index) & (foreground > 0)).astype(np.uint8) * 255
            contours, _ = cv2.findContours(cluster, cv2.RETR_EXTERNAL, cv2.CHAIN_APPROX_SIMPLE)
            for contour in contours:
                shape = _make_shape(contour)
                if shape is None:
                    continue
                point = (float(shape[2][0]), float(shape[2][1]))
                enclosing = next((base for base in base_shapes if cv2.pointPolygonTest(base[0], point, False) > 0), None)
                if enclosing is None:
                    shapes.append(shape)
                    continue
                distinct = shape[3] < 0.78 * enclosing[3] and float(np.linalg.norm(shape[1] - enclosing[1])) > 28.0
                if distinct:
                    shapes.append(shape)
    shapes.sort(key=lambda item: item[3], reverse=True)
    return bg_top, bg_bottom, gradient_col, foreground, shapes


def fit_webscene_beat(beat_frames_rgb: list[np.ndarray], ui_mask: np.ndarray | None = None, fps: float = 24.0, max_layers: int = 28) -> dict:
    frames = [np.asarray(frame, dtype=np.uint8) for frame in beat_frames_rgb]
    if not frames:
        raise ValueError("beat_frames_rgb must contain at least one frame")
    height, width = frames[0].shape[:2]
    if any(frame.shape[:2] != (height, width) for frame in frames):
        raise ValueError("beat_frames_rgb frames must share one size")
    middle = len(frames) // 2
    layer_cap = max(0, min(24, int(max_layers)))
    mask = None
    if ui_mask is not None and np.asarray(ui_mask).shape[:2] == (height, width):
        mask = np.where(np.asarray(ui_mask) > 0, 255, 0).astype(np.uint8)
    valid = np.ones((height, width), np.uint8) if mask is None else np.where(mask > 0, 0, 255).astype(np.uint8)
    valid_bool = valid > 0
    anchor = frames[middle].copy()
    if mask is not None and mask.any():
        anchor = cv2.inpaint(anchor, mask, _INPAINT, cv2.INPAINT_TELEA)

    min_area = max(_MIN_AREA_PX, width * height * _MIN_AREA_RATIO)
    max_area = max(min_area + 1.0, width * height * _GLOW_AREA)
    discovery_order = [middle]
    for index in (0, len(frames) - 1):
        if index not in discovery_order:
            discovery_order.append(index)
    if len(frames) >= 12:
        for index in (len(frames) // 4, (3 * len(frames)) // 4):
            if index not in discovery_order:
                discovery_order.append(index)
    discoveries: dict[int, tuple] = {}

    def _discover(index: int) -> tuple:
        if index not in discoveries:
            discoveries[index] = _extract_frame_shapes(frames[index], valid, min_area, max_area)
        return discoveries[index]

    def _sobel_edges(image: np.ndarray) -> np.ndarray:
        gray = image.astype(np.float32) if image.ndim == 2 else cv2.cvtColor(image, cv2.COLOR_RGB2GRAY).astype(np.float32)
        return cv2.magnitude(cv2.Sobel(gray, cv2.CV_32F, 1, 0, ksize=3), cv2.Sobel(gray, cv2.CV_32F, 0, 1, ksize=3))

    def _polygon_mask(polygon: Any) -> np.ndarray:
        raster = np.zeros((height, width), np.uint8)
        cv2.fillPoly(raster, [np.asarray(polygon, dtype=np.int32)], 255)
        return raster

    edge_cache: dict[int, np.ndarray] = {}

    def _edges_at(index: int) -> np.ndarray:
        if index not in edge_cache:
            edge_cache[index] = _sobel_edges(frames[index])
        return edge_cache[index]

    def _record(shape: list, t0: int) -> dict:
        polygon, color, centroid, area = shape
        polygon = np.asarray(polygon, dtype=np.int32)
        color = np.asarray(color, dtype=np.float32)
        cx, cy = float(centroid[0]), float(centroid[1])
        layer = {"points": polygon.tolist(), "color": _hex_color(color), "alpha": 1.0, "cx": cx, "cy": cy, "keyframes": []}
        return {
            "layer": layer,
            "t0": int(t0),
            "mask_t0": _polygon_mask(polygon),
            "edges_t0": _edges_at(t0),
            "color_rgb": color,
            "center": (cx, cy),
            "area": float(area),
            "last_color": layer["color"],
            "keys": [],
        }

    start = _discover(middle)
    gradient = start[2]
    feature_mask = cv2.dilate(start[3], np.ones((3, 3), np.uint8), iterations=1)
    records: list[dict] = []
    for shape in start[4]:
        if len(records) >= layer_cap:
            break
        records.append(_record(shape, middle))
    crisp_mask = np.zeros((height, width), np.uint8)
    for record in records:
        crisp_mask = cv2.bitwise_or(crisp_mask, record["mask_t0"])
    if crisp_mask.any():
        crisp_mask = cv2.dilate(crisp_mask, np.ones((3, 3), np.uint8), iterations=1)
    track_mask = crisp_mask if crisp_mask.any() else feature_mask
    frame_matrices = [np.array([[1.0, 0.0, 0.0], [0.0, 1.0, 0.0]], dtype=np.float64) for _ in frames]

    bg_cache: dict[int, np.ndarray] = {}
    bg_strip = min(max(1, int(round(height * _BG_STRIP))), max(1, height // 3))

    def _bg_grad(index: int) -> np.ndarray:
        if index not in bg_cache:
            if index in discoveries:
                grad = discoveries[index][2]
            else:
                top_pixels = frames[index][:bg_strip][valid_bool[:bg_strip]]
                bottom_pixels = frames[index][height - bg_strip:][valid_bool[height - bg_strip:]]
                if not top_pixels.size:
                    top_pixels = frames[index][:bg_strip].reshape(-1, 3)
                if not bottom_pixels.size:
                    bottom_pixels = frames[index][height - bg_strip:].reshape(-1, 3)
                top_color = np.median(top_pixels.reshape(-1, 3), axis=0)
                bottom_color = np.median(bottom_pixels.reshape(-1, 3), axis=0)
                grad = np.linspace(top_color, bottom_color, height, dtype=np.float32).reshape(height, 1, 3)
            bg_cache[index] = np.asarray(grad, dtype=np.float32)
        return bg_cache[index]

    contrast_cache: dict[int, np.ndarray] = {}

    def _contrast_gray(index: int) -> np.ndarray:
        """Foreground-vs-background distance: hue-invariant, so color flips still match."""
        if index not in contrast_cache:
            distance = np.linalg.norm(frames[index].astype(np.float32) - _bg_grad(index), axis=2)
            contrast = np.clip(distance, 0, 255).astype(np.uint8)
            contrast[~valid_bool] = 0
            contrast_cache[index] = contrast
        return contrast_cache[index]

    def _template_step(previous_contrast: np.ndarray, current_contrast: np.ndarray, mask: np.ndarray) -> np.ndarray:
        ys, xs = np.where(mask > 0)
        if not len(xs):
            return np.array([[1.0, 0.0, 0.0], [0.0, 1.0, 0.0]], dtype=np.float64)
        x0, y0 = int(xs.min()), int(ys.min())
        x1, y1 = int(xs.max()) + 1, int(ys.max()) + 1
        template = np.ascontiguousarray(previous_contrast[y0:y1, x0:x1])
        if template.size == 0 or float(template.std()) < 1.0:
            return np.array([[1.0, 0.0, 0.0], [0.0, 1.0, 0.0]], dtype=np.float64)
        response = cv2.matchTemplate(current_contrast, template, cv2.TM_CCOEFF_NORMED)
        _, score, _, location = cv2.minMaxLoc(response)
        if not np.isfinite(score) or score < 0.05:
            return np.array([[1.0, 0.0, 0.0], [0.0, 1.0, 0.0]], dtype=np.float64)
        return np.array([[1.0, 0.0, float(location[0] - x0)], [0.0, 1.0, float(location[1] - y0)]], dtype=np.float64)

    def _estimate_step(previous_index: int, current_index: int) -> np.ndarray:
        previous_gray = cv2.cvtColor(frames[previous_index], cv2.COLOR_RGB2GRAY)
        current_gray = cv2.cvtColor(frames[current_index], cv2.COLOR_RGB2GRAY)
        warped_mask = cv2.warpAffine(track_mask, frame_matrices[previous_index], (width, height), flags=cv2.INTER_NEAREST)
        if warped_mask.any():
            warped_mask = cv2.dilate(warped_mask, np.ones((3, 3), np.uint8), iterations=1)
        else:
            warped_mask = feature_mask
        points = cv2.goodFeaturesToTrack(previous_gray, maxCorners=_FEATURES, qualityLevel=_QUALITY, minDistance=_FEATURE_DISTANCE, mask=warped_mask)
        if points is not None and len(points) >= 3:
            moved, status, _ = cv2.calcOpticalFlowPyrLK(previous_gray, current_gray, points, None, winSize=(_LK, _LK), maxLevel=_LEVELS, criteria=(cv2.TERM_CRITERIA_EPS | cv2.TERM_CRITERIA_COUNT, _LK_ITERS, _LK_EPS))
            if moved is not None:
                valid = status.reshape(-1) == 1
                if valid.sum() >= 3:
                    step, _ = cv2.estimateAffinePartial2D(points[valid], moved[valid], method=cv2.RANSAC, ransacReprojThreshold=_RANSAC)
                    if step is not None:
                        return np.asarray(step, dtype=np.float64)
        return _template_step(_contrast_gray(previous_index), _contrast_gray(current_index), warped_mask)

    def _compose(step: np.ndarray, previous: np.ndarray) -> np.ndarray:
        step3 = np.vstack((step, [0.0, 0.0, 1.0]))
        previous3 = np.vstack((previous, [0.0, 0.0, 1.0]))
        return (step3 @ previous3)[:2]

    def _decompose(matrix: np.ndarray, center: tuple[float, float]) -> tuple[float, float, float, float]:
        cx, cy = center
        a, b, m_tx = float(matrix[0, 0]), float(matrix[0, 1]), float(matrix[0, 2])
        c, d, m_ty = float(matrix[1, 0]), float(matrix[1, 1]), float(matrix[1, 2])
        return float(a * cx + b * cy + m_tx - cx), float(c * cx + d * cy + m_ty - cy), float(np.hypot(a, c)), float(np.arctan2(c, a))

    def _mask_matrix(tx: float, ty: float, scale: float, rot: float, center: tuple[float, float]) -> np.ndarray:
        cos_r, sin_r = float(scale) * np.cos(rot), float(scale) * np.sin(rot)
        cx, cy = center
        return np.array(
            [
                [cos_r, -sin_r, tx + cx - (cos_r * cx - sin_r * cy)],
                [sin_r, cos_r, ty + cy - (sin_r * cx + cos_r * cy)],
            ],
            dtype=np.float64,
        )

    refine_mask = cv2.dilate(crisp_mask, np.ones((5, 5), np.uint8), iterations=1)
    refine_angles = (-14.0, -8.0, -4.0, 0.0, 4.0, 8.0, 14.0)

    def _mask_centroid(mask: np.ndarray) -> tuple[float, float]:
        ys, xs = np.where(mask > 0)
        if not len(xs):
            return width / 2.0, height / 2.0
        return float(xs.mean()), float(ys.mean())

    def _foreground_score(target_contrast: np.ndarray, target_edges: np.ndarray, matrix: np.ndarray, cache: dict) -> float:
        key = tuple(np.round(matrix[:2].reshape(-1), 4).tolist())
        if key in cache:
            return cache[key]
        warped = cv2.warpAffine(anchor, matrix, (width, height), flags=cv2.INTER_LINEAR, borderMode=cv2.BORDER_REPLICATE)
        warped_contrast = cv2.warpAffine(_contrast_gray(middle), matrix, (width, height), flags=cv2.INTER_LINEAR, borderMode=cv2.BORDER_REPLICATE)
        projected = cv2.warpAffine(refine_mask, matrix, (width, height), flags=cv2.INTER_NEAREST)
        region = projected > 0
        if int(np.count_nonzero(region)) < 32:
            score = float("inf")
        else:
            contrast_error = np.abs(warped_contrast.astype(np.float32) - target_contrast.astype(np.float32))
            edge_error = np.abs(_sobel_edges(warped) - target_edges)
            score = float(contrast_error[region].mean()) + 0.5 * float(edge_error[region].mean()) / 8.0
        cache[key] = score
        return score

    def _seeded_matrix(target_contrast: np.ndarray, scale: float, rot: float, center: tuple[float, float], fallback: np.ndarray) -> np.ndarray:
        seed = _mask_matrix(0.0, 0.0, scale, rot, center)
        warped_contrast = cv2.warpAffine(_contrast_gray(middle), seed, (width, height), flags=cv2.INTER_LINEAR, borderMode=cv2.BORDER_REPLICATE)
        projected = cv2.warpAffine(refine_mask, seed, (width, height), flags=cv2.INTER_NEAREST)
        ys, xs = np.where(projected > 0)
        if len(xs) < 32:
            return fallback
        x0, y0, x1, y1 = int(xs.min()), int(ys.min()), int(xs.max()) + 1, int(ys.max()) + 1
        if x1 - x0 < 4 or y1 - y0 < 4 or x1 - x0 >= width or y1 - y0 >= height:
            return fallback
        patch = np.ascontiguousarray(warped_contrast[y0:y1, x0:x1])
        patch_mask = np.where(projected[y0:y1, x0:x1] > 0, 255, 0).astype(np.uint8)
        if not patch_mask.any() or float(patch.std()) < 1.0:
            return fallback
        try:
            response = cv2.matchTemplate(target_contrast, patch, cv2.TM_CCORR_NORMED, mask=patch_mask)
        except cv2.error:
            return fallback
        _, _, _, location = cv2.minMaxLoc(response)
        return _mask_matrix(float(location[0] - x0), float(location[1] - y0), scale, rot, center)

    def _refine_frame_matrix(
        target_frame: np.ndarray,
        target_contrast: np.ndarray,
        crisp_mask: np.ndarray,
        init_matrix: np.ndarray,
        previous_matrix: np.ndarray | None = None,
    ) -> np.ndarray:
        target = np.asarray(target_frame, dtype=np.uint8)
        if target.shape[:2] != (height, width):
            return np.asarray(init_matrix, dtype=np.float64)
        base = np.asarray(init_matrix, dtype=np.float64)
        if not refine_mask.any():
            return base
        target_contrast = np.asarray(target_contrast, dtype=np.uint8)
        target_edges = _sobel_edges(target)
        center = _mask_centroid(refine_mask)
        level_scale, level_rot = 1.0, 0.0
        if previous_matrix is not None:
            _, _, level_scale, level_rot = _decompose(previous_matrix, center)
        cache: dict = {}
        candidates = [base]
        for delta in refine_angles:
            candidates.append(_seeded_matrix(target_contrast, level_scale, level_rot + float(np.deg2rad(delta)), center, base))
        best, best_score = base, _foreground_score(target_contrast, target_edges, base, cache)
        for candidate in candidates[1:]:
            score = _foreground_score(target_contrast, target_edges, candidate, cache)
            if score < best_score:
                best, best_score = candidate, score
        if not np.isfinite(best_score):
            return base
        tx, ty, scale, rot = _decompose(best, center)
        for translation_step, angle_step, scale_step in ((2.0, 2.0, 0.03), (1.0, 1.0, 0.015)):
            angle_rad = float(np.deg2rad(angle_step))
            for d_tx, d_ty, d_scale, d_angle in (
                (-translation_step, 0.0, 0.0, 0.0),
                (translation_step, 0.0, 0.0, 0.0),
                (0.0, -translation_step, 0.0, 0.0),
                (0.0, translation_step, 0.0, 0.0),
                (0.0, 0.0, -scale_step, 0.0),
                (0.0, 0.0, scale_step, 0.0),
                (0.0, 0.0, 0.0, -angle_rad),
                (0.0, 0.0, 0.0, angle_rad),
            ):
                candidate = _mask_matrix(
                    tx + d_tx,
                    ty + d_ty,
                    float(np.clip(scale + d_scale, 0.5, 2.0)),
                    rot + d_angle,
                    center,
                )
                score = _foreground_score(target_contrast, target_edges, candidate, cache)
                if score < best_score - 1e-6:
                    best, best_score = candidate, score
                    tx, ty, scale, rot = _decompose(best, center)
        return best

    for direction in (1, -1):
        index = middle
        while 0 <= index + direction < len(frames):
            next_index = index + direction
            init_matrix = _compose(_estimate_step(index, next_index), frame_matrices[index])
            frame_matrices[next_index] = _refine_frame_matrix(frames[next_index], _contrast_gray(next_index), crisp_mask, init_matrix, frame_matrices[index])
            index = next_index

    def _inv_affine(matrix: np.ndarray) -> np.ndarray:
        return np.linalg.inv(np.vstack([matrix, [0.0, 0.0, 1.0]]))[:2]

    for t0 in discovery_order[1:]:
        _, _, _, _, delta_shapes = _discover(t0)
        covered = np.zeros((height, width), np.uint8)
        projected_centers: list[tuple[float, float]] = []
        for record in records:
            matrix = _compose(frame_matrices[t0], _inv_affine(frame_matrices[record["t0"]]))
            warped = cv2.warpAffine(record["mask_t0"], matrix, (width, height), flags=cv2.INTER_NEAREST)
            covered = cv2.bitwise_or(covered, warped)
            ys, xs = np.where(warped > 0)
            if len(xs):
                projected_centers.append((float(xs.mean()), float(ys.mean())))
            else:
                cx0, cy0 = record["center"]
                projected_centers.append(
                    (float(matrix[0, 0] * cx0 + matrix[0, 1] * cy0 + matrix[0, 2]), float(matrix[1, 0] * cx0 + matrix[1, 1] * cy0 + matrix[1, 2]))
                )
        for shape in delta_shapes:
            if len(records) >= layer_cap:
                break
            candidate = _polygon_mask(shape[0])
            candidate_pixels = int(np.count_nonzero(candidate > 0))
            overlap = float(np.count_nonzero((candidate > 0) & (covered > 0))) / max(1, candidate_pixels)
            sx, sy = float(shape[2][0]), float(shape[2][1])
            min_dist = min((float(np.hypot(sx - px, sy - py)) for px, py in projected_centers), default=float("inf"))
            if overlap < 0.25 and min_dist > 14.0:
                records.append(_record(shape, t0))
                covered = cv2.bitwise_or(covered, candidate)

    layers = [record["layer"] for record in records]
    bg_top, bg_bottom = start[0], start[1]
    bg_samples = [(index, *_discover(index)[:2]) for index in sorted({0, middle, len(frames) - 1})]
    bg_top_colors = [top for _, top, _ in bg_samples]
    bg_bottom_colors = [bottom for _, _, bottom in bg_samples]
    bg_changed = any(
        max(abs(int(a) - int(b)) for a, b in zip(first, second)) > 12
        for colors in (bg_top_colors, bg_bottom_colors)
        for index, first in enumerate(colors)
        for second in colors[index + 1:]
    )
    bg_keys = (
        [{"frame": index, "bgTop": [int(v) for v in top], "bgBottom": [int(v) for v in bottom]} for index, top, bottom in bg_samples]
        if bg_changed
        else None
    )

    edge_map_cache: dict[int, np.ndarray] = {}

    def _edge_map(index: int) -> np.ndarray:
        if index not in edge_map_cache:
            edge_map_cache[index] = cv2.dilate(_edges_at(index), np.ones((3, 3), np.uint8))
        return edge_map_cache[index]

    for record in records:
        t0 = record["t0"]
        cx, cy = record["center"]
        mask_t0 = record["mask_t0"]
        border_t0 = cv2.morphologyEx(mask_t0, cv2.MORPH_GRADIENT, np.ones((3, 3), np.uint8)) > 0
        border_ys, border_xs = np.where(border_t0)
        border_xf, border_yf = border_xs.astype(np.float32), border_ys.astype(np.float32)
        m_total = max(1, int(np.count_nonzero(mask_t0 > 0)))
        inv_t0 = _inv_affine(frame_matrices[t0])

        def _refine_translation(tx: float, ty: float, scale_val: float, rot_val: float, index: int) -> tuple[float, float]:
            if len(records) <= 1:
                return tx, ty
            if not len(border_xs):
                return tx, ty
            target_edges = _edge_map(index)
            contrast_map = _contrast_gray(index)
            count = len(border_xs)
            color = np.asarray(record["color_rgb"], dtype=np.float32)
            bg_grad = _bg_grad(index)
            cos_r, sin_r = scale_val * np.cos(rot_val), scale_val * np.sin(rot_val)
            rel_x, rel_y = border_xf - cx, border_yf - cy
            transformed_x = cos_r * rel_x - sin_r * rel_y + cx
            transformed_y = sin_r * rel_x + cos_r * rel_y + cy

            interior = cv2.erode(mask_t0, np.ones((3, 3), np.uint8)) > 0
            interior_ys, interior_xs = np.where(interior)
            if len(interior_xs):
                stride = max(1, len(interior_xs) // 23)
                sample_x = np.concatenate(([cx], interior_xs[::stride][:23].astype(np.float32)))
                sample_y = np.concatenate(([cy], interior_ys[::stride][:23].astype(np.float32)))
            else:
                sample_x = np.asarray([cx], dtype=np.float32)
                sample_y = np.asarray([cy], dtype=np.float32)
            sample_count = len(sample_x)
            sample_rel_x, sample_rel_y = sample_x - cx, sample_y - cy
            sample_x = cos_r * sample_rel_x - sin_r * sample_rel_y + cx
            sample_y = sin_r * sample_rel_x + cos_r * sample_rel_y + cy

            def _score(offset_x: float, offset_y: float) -> float:
                xs = np.rint(transformed_x + offset_x).astype(np.int32)
                ys = np.rint(transformed_y + offset_y).astype(np.int32)
                in_canvas = (xs >= 0) & (xs < width) & (ys >= 0) & (ys < height)
                good = np.zeros(count, bool)
                good[in_canvas] = valid_bool[ys[in_canvas], xs[in_canvas]]
                if not good.any():
                    return -1e6
                edge_sum = float(target_edges[ys[good], xs[good]].sum())
                edge_score = edge_sum / count - 12.0 * (1.0 - float(good.sum()) / count)
                # Silhouette energy: a hue flip keeps the shape's contrast with the
                # background, so this still peaks at the true translation.
                contrast_energy = float(contrast_map[ys[good], xs[good]].mean()) / 255.0

                sample_xs = np.rint(sample_x + offset_x).astype(np.int32)
                sample_ys = np.rint(sample_y + offset_y).astype(np.int32)
                sample_in_canvas = (sample_xs >= 0) & (sample_xs < width) & (sample_ys >= 0) & (sample_ys < height)
                sample_good = np.zeros(sample_count, bool)
                sample_good[sample_in_canvas] = valid_bool[sample_ys[sample_in_canvas], sample_xs[sample_in_canvas]]
                sample_coverage = float(sample_good.sum()) / sample_count
                interior_score = 0.0
                if sample_good.any():
                    pixels = frames[index][sample_ys[sample_good], sample_xs[sample_good]].astype(np.float32)
                    bg_pixels = bg_grad[sample_ys[sample_good], 0]
                    foreground = np.linalg.norm(pixels - bg_pixels, axis=1) > 16.0
                    color_error = np.linalg.norm(pixels - color, axis=1)
                    color_match = foreground & (color_error <= 72.0)
                    soft_match = np.clip(1.0 - color_error / 96.0, 0.0, 1.0)
                    interior_score = 28.0 * float(color_match.mean()) + 8.0 * float(soft_match.mean())
                return edge_score + 22.0 * contrast_energy + interior_score * sample_coverage - 12.0 * (1.0 - sample_coverage)

            best_dx, best_dy = tx, ty
            best_score = _score(best_dx, best_dy)
            initial_score = best_score
            for step in (8.0, 4.0, 2.0, 1.0):
                for ox in (-1.0, 0.0, 1.0):
                    for oy in (-1.0, 0.0, 1.0):
                        if ox == 0.0 and oy == 0.0:
                            continue
                        candidate_dx, candidate_dy = best_dx + ox * step, best_dy + oy * step
                        candidate_score = _score(candidate_dx, candidate_dy)
                        if candidate_score > best_score + 1e-6:
                            best_dx, best_dy, best_score = candidate_dx, candidate_dy, candidate_score
            if best_score > initial_score * 1.02 + 1e-4:
                return best_dx, best_dy
            return tx, ty

        keyframes = []
        for index in range(len(frames)):
            rel = _compose(frame_matrices[index], inv_t0)
            dx_i, dy_i, scale_i, rot_i = _decompose(rel, (cx, cy))
            dx_i, dy_i = _refine_translation(dx_i, dy_i, scale_i, rot_i, index)
            matrix_i = _mask_matrix(dx_i, dy_i, scale_i, rot_i, (cx, cy))
            warped = cv2.warpAffine(mask_t0, matrix_i, (width, height), flags=cv2.INTER_NEAREST)
            in_bounds = (warped > 0) & valid_bool
            in_frac = float(np.count_nonzero(in_bounds)) / m_total
            contrast = in_bounds & (_contrast_gray(index) > 20)
            contrast_frac = float(np.count_nonzero(contrast)) / max(1, int(np.count_nonzero(in_bounds)))
            if in_frac < 0.20 or contrast_frac < 0.22:
                alpha_val = 0.0
                color_hex = record["last_color"]
            else:
                alpha_val = 1.0
                color_hex = _hex_color(np.median(frames[index][contrast].astype(np.float32), axis=0))
                record["last_color"] = color_hex
            keyframes.append(
                {
                    "frame": index,
                    "dx": round(float(dx_i), 4),
                    "dy": round(float(dy_i), 4),
                    "scale": round(float(scale_i), 4),
                    "rot": round(float(rot_i), 4),
                    "alpha": alpha_val,
                    "color": color_hex,
                }
            )
        record["layer"]["keyframes"] = keyframes
        record["keys"] = keyframes

    def _layer_keyframes(cx: float, cy: float) -> list[dict]:
        tracks = []
        for index, matrix in enumerate(frame_matrices):
            a, b, tx = float(matrix[0, 0]), float(matrix[0, 1]), float(matrix[0, 2])
            c, d, ty = float(matrix[1, 0]), float(matrix[1, 1]), float(matrix[1, 2])
            dx = float(a * cx + b * cy + tx - cx)
            dy = float(c * cx + d * cy + ty - cy)
            scale = float(np.hypot(a, c))
            rot = float(np.arctan2(c, a))
            still = abs(dx) <= width * _MOTION and abs(dy) <= height * _MOTION and abs(scale - 1) <= _SCALE_EPS and abs(rot) <= _ROT_EPS
            if still:
                tracks.append({"frame": index, "dx": 0.0, "dy": 0.0, "scale": 1.0, "rot": 0.0, "alpha": 1.0})
            else:
                tracks.append({"frame": index, "dx": round(dx, 5), "dy": round(dy, 5), "scale": round(scale, 5), "rot": round(rot, 5), "alpha": 1.0})
        return tracks

    approx = np.repeat(gradient.astype(np.float32), width, axis=1)
    for record in records:
        if record["t0"] != middle:
            continue
        polygon = np.asarray(record["layer"]["points"], dtype=np.int32)
        color = np.asarray(record["color_rgb"], dtype=np.float32)
        cv2.fillPoly(approx, [polygon], tuple(float(v) for v in color), lineType=cv2.LINE_AA)

    def _add_glow(image: np.ndarray, glow: dict) -> None:
        radius, gx, gy = float(glow["radius"]), float(glow["x"]), float(glow["y"])
        if radius <= 0.0:
            return
        x0, y0 = max(0, int(np.floor(gx - radius))), max(0, int(np.floor(gy - radius)))
        x1, y1 = min(width, int(np.ceil(gx + radius)) + 1), min(height, int(np.ceil(gy + radius)) + 1)
        if x0 >= x1 or y0 >= y1:
            return
        yy, xx = np.mgrid[y0:y1, x0:x1]
        falloff = np.clip(1.0 - np.hypot(xx - gx, yy - gy) / radius, 0.0, 1.0)
        falloff *= falloff
        hex_color = str(glow["color"]).lstrip("#")
        color = np.array([int(hex_color[i:i + 2], 16) for i in (0, 2, 4)], dtype=np.float32)
        source = falloff * float(glow["alpha"])
        image[y0:y1, x0:x1] += color[None, None, :] * source[..., None]

    def _key_at(keys: list[dict], frame_index: int) -> dict | None:
        key = None
        for candidate in keys:
            if int(candidate.get("frame", -1)) == frame_index:
                key = candidate
                break
        if key is None and keys:
            key = min(keys, key=lambda k: abs(int(k.get("frame", 0)) - frame_index))
        return key

    def _glow_at(glow: dict, frame_index: int) -> dict:
        key = _key_at(glow.get("keyframes") or [], frame_index)
        if key is None:
            return glow
        return {
            **glow,
            "x": float(glow["x"]) + float(key.get("dx", 0.0)),
            "y": float(glow["y"]) + float(key.get("dy", 0.0)),
            "radius": float(glow["radius"]) * float(key.get("scale", 1.0)),
            "alpha": float(key.get("alpha", glow["alpha"])),
        }

    def _glow_scene_at(frame_index: int, candidate_glows: list[dict]) -> np.ndarray:
        scene = np.repeat(np.asarray(_bg_grad(frame_index), dtype=np.float32), width, axis=1)
        poses: list[tuple[np.ndarray, tuple[float, float, float]]] = []
        for record in records:
            key = _key_at(record.get("keys") or [], frame_index)
            if key is None or float(key.get("alpha", 1.0)) < 0.5:
                continue
            position = _mask_matrix(float(key.get("dx", 0.0)), float(key.get("dy", 0.0)), float(key.get("scale", 1.0)), float(key.get("rot", 0.0)), record["center"])
            points = np.asarray(record["layer"]["points"], dtype=np.float32).reshape(-1, 1, 2)
            color = np.asarray(record["color_rgb"], dtype=np.float32)
            hex_color = str(key.get("color") or "").lstrip("#")
            if len(hex_color) == 6:
                try:
                    color = np.array([int(hex_color[i:i + 2], 16) for i in (0, 2, 4)], dtype=np.float32)
                except ValueError:
                    pass
            poses.append((cv2.transform(points, position.astype(np.float32)), tuple(float(v) for v in color)))
        for glow in candidate_glows:
            if not glow["above"]:
                _add_glow(scene, _glow_at(glow, frame_index))
        for points, color in poses:
            cv2.fillPoly(scene, [np.rint(points).astype(np.int32)], color, lineType=cv2.LINE_AA)
        for glow in candidate_glows:
            if glow["above"]:
                _add_glow(scene, _glow_at(glow, frame_index))
        return np.clip(scene + 0.5, 0, 255).astype(np.uint8)

    residual = np.maximum(0.0, anchor.astype(np.float32) - approx)
    glow_raw = residual.max(axis=2)
    sigma = max(2.0, min(width, height) / 32.0)
    blocked = crisp_mask > 0
    if blocked.any():
        valid = (~blocked).astype(np.float32)
        weights = cv2.GaussianBlur(valid, (0, 0), sigma)
        nearby = cv2.GaussianBlur(glow_raw * valid, (0, 0), sigma)
        filled = glow_raw.copy()
        filled[blocked] = nearby[blocked] / np.maximum(weights[blocked], 1e-6)
        glow_raw = filled
    glow_res = cv2.GaussianBlur(glow_raw, (0, 0), sigma)
    glow_kernel = cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (_MORPH, _MORPH))
    bright = cv2.morphologyEx((glow_res >= _GLOW_FLOOR).astype(np.uint8) * 255, cv2.MORPH_OPEN, glow_kernel)
    count, labels, stats, _ = cv2.connectedComponentsWithStats(bright, 8)

    def _glow_is_static(gx: float, gy: float, radius: float) -> bool:
        patch_radius = int(np.clip(radius, 4.0, min(width, height) * 0.25))
        x0, y0 = max(0, int(gx) - patch_radius), max(0, int(gy) - patch_radius)
        x1, y1 = min(width, int(gx) + patch_radius + 1), min(height, int(gy) + patch_radius + 1)
        first = frames[0][y0:y1, x0:x1].astype(np.float32)
        middle_patch = anchor[y0:y1, x0:x1].astype(np.float32)
        if first.size == 0 or middle_patch.size == 0:
            return True
        warped0 = cv2.warpAffine(crisp_mask, frame_matrices[0], (width, height), flags=cv2.INTER_NEAREST) > 0
        visible = ~(blocked[y0:y1, x0:x1].astype(bool) | warped0[y0:y1, x0:x1])
        if not np.any(visible):
            return False
        mean_abs_diff = float(np.mean(np.abs(first - middle_patch)[visible]))
        return mean_abs_diff <= 10.0

    def _still_keys(alpha: float) -> list[dict]:
        return [{"frame": index, "dx": 0.0, "dy": 0.0, "scale": 1.0, "rot": 0.0, "alpha": alpha} for index in range(len(frames))]

    glows = []
    for label in range(1, count):
        area = int(stats[label, cv2.CC_STAT_AREA])
        if not (_MIN_AREA_PX <= area <= width * height * _GLOW_AREA):
            continue
        component = labels == label
        ys, xs = np.where(component)
        if len(xs) < 3:
            continue
        (gx, gy), radius = cv2.minEnclosingCircle(np.column_stack((xs, ys)).astype(np.int32))
        center_blocked = bool(blocked[int(np.clip(gy, 0, height - 1)), int(np.clip(gx, 0, width - 1))])
        valid_comp = component & ~blocked.astype(bool)
        sample = valid_comp if np.any(valid_comp) else component
        peak = float(np.percentile(residual[sample].max(axis=1), 95))
        if center_blocked:
            peak *= 1.65
        direction = np.median(residual[sample], axis=0)
        direction = direction / max(float(direction.max()), 1e-6)
        color = np.clip(direction * float(anchor[sample].max()), 0.0, 255.0)
        alpha = float(np.clip(peak / 255.0, 0.25, 0.95))
        glow_radius = min(float(radius * 1.55), 0.22 * float(min(width, height)))
        glow_is_static = _glow_is_static(float(gx), float(gy), float(radius))
        keyframes = _still_keys(alpha) if glow_is_static else [{**k, "alpha": alpha} for k in _layer_keyframes(float(gx), float(gy))]
        above = not (glow_is_static or center_blocked)
        glows.append({"x": float(gx), "y": float(gy), "radius": glow_radius, "color": _hex_color(color), "alpha": alpha, "above": above, "keyframes": keyframes})
        if len(glows) >= _GLOW_MAX:
            break

    if glows:
        key_frames: list[int] = []
        for index in (0, middle, len(frames) - 1):
            if index not in key_frames:
                key_frames.append(index)
        current_scores = {index: float(composite_score(_glow_scene_at(index, []), frames[index], mask)["score"]) for index in key_frames}
        accepted_glows: list[dict] = []
        for glow in glows:
            trial_scores = {index: float(composite_score(_glow_scene_at(index, [*accepted_glows, glow]), frames[index], mask)["score"]) for index in key_frames}
            gains = {index: trial_scores[index] - current_scores[index] for index in key_frames}
            mean_gain = float(np.mean([gains[index] for index in key_frames]))
            if mean_gain < 0.005:
                continue
            if any(gains[index] < -0.01 for index in key_frames if index != middle):
                continue
            accepted_glows.append(glow)
            current_scores = trial_scores
        glows = accepted_glows

    spec = {"bgTop": [int(v) for v in bg_top], "bgBottom": [int(v) for v in bg_bottom], "layers": layers, "glows": glows, "speedlines": None, "wipe": None}
    if bg_keys is not None:
        spec["bgKeys"] = bg_keys

    def _html_size() -> int:
        payload = json.dumps(spec, ensure_ascii=False, separators=(",", ":")).replace("</", "<\\/")
        page = _WEBSCENE_HTML.replace("__WIDTH__", str(width)).replace("__HEIGHT__", str(height)).replace("__SCENE__", payload)
        return len(page.encode("utf-8"))

    if _html_size() >= 240 * 1024:
        for layer in layers:
            base_color = layer.get("color")
            for keyframe in layer.get("keyframes", []):
                if keyframe.get("color") == base_color:
                    keyframe.pop("color", None)

    def _stride_keys(keys: list[dict], stride: int) -> list[dict]:
        if len(keys) <= 2 or stride <= 1:
            return keys
        reduced = keys[::stride]
        if reduced[-1] is not keys[-1]:
            reduced = [*reduced, keys[-1]]
        return reduced

    stride = 2
    while _html_size() >= 240 * 1024 and stride <= len(frames):
        for layer in layers:
            layer["keyframes"] = _stride_keys(layer.get("keyframes", []), stride)
        for glow in glows:
            glow["keyframes"] = _stride_keys(glow.get("keyframes", []), stride)
        stride *= 2

    while _html_size() >= 240 * 1024 and glows:
        glows.pop()
    while _html_size() >= 240 * 1024 and layers:
        layers.pop()

    html = build_webscene_html(spec, width, height)
    rendered = render_webscene_frames(html, width, height, float(fps), len(frames))
    return {"route": "graphic", "webScene": {"html": html, "width": width, "height": height}, "sceneSpec": spec, "renderedFrames": rendered}
