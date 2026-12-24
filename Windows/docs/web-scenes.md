# Editable web scene layers

Implemented on Windows: a self-contained HTML/CSS/SVG/Canvas scene is an ordinary composited
layer with editable source. It uses the installed Microsoft Edge WebView2 runtime, without
bundling Node or another Chromium distribution. Layer placement, opacity, masks, effects,
blend modes, native text, images and video continue to use the existing compositor.

## Creating and editing

Choose **Layer > Add Web Scene…**. Set intrinsic dimensions and paste HTML with inline styles
and scripts. **Layer > Edit Web Scene Source…** edits the selected source. Apply renders the
poster before publishing one Undo step; a script error leaves the document unchanged. Source
changes, duplication and ordinary transforms retain editability. **Rasterize Web Scene** freezes
the currently previewed frame and removes source metadata in one Undo step. Painting, cutting,
transparent-margin trimming and destructive corner distortion require rasterization first;
layer masks and ordinary position/size/rotation remain available.

Create/show the existing timeline and enable preview to animate. Source dimensions describe the
browser viewport, independently of the layer's document-space transform. Without timeline
preview the layer shows its frame-zero poster. Source is saved inline with a PNG poster in a
v16 `.comp`; opening/saving other projects does not upgrade them. Current macOS readers reject
v16. External network resources and local file references are unavailable: inline images/fonts
as data URLs, or combine the scene with ordinary managed media/image layers.

## Frame contract

```html
<canvas id="scene" width="640" height="360"></canvas>
<script>
window.renderFrame = ({frame, time, fps, width, height, localFrame, localTime}) => {
  const ctx = document.getElementById('scene').getContext('2d');
  ctx.clearRect(0, 0, width, height);
  ctx.fillStyle = '#63d6ca';
  ctx.beginPath();
  ctx.arc(width / 2 + Math.sin(localTime * 2) * 120, height / 2, 40, 0, Math.PI * 2);
  ctx.fill();
};
</script>
```

`frame` is the integer document frame and `time = frame / fps`. `localFrame = frame - inFrame`
and `localTime = localFrame / fps`; an untracked layer starts at zero. Ordinary transform keys
retain the existing document-time semantics. Do not depend on previous render calls: frames
can be requested in any order, revisited from a cache, or skipped during playback. Assign all
animated properties from the input, clear/redraw canvas pixels, and seed any random values.
Wall clocks, timers and unseeded randomness do not become deterministic automatically.

CSS/Web Animations are paused and set to `localTime * 1000` milliseconds after the callback.
The callback may return a Promise, with a bounded rendering deadline. There is no editor host
object or privileged script bridge. Network/file resource requests, additional navigation,
subframes, permissions, downloads and new windows are blocked; browser audio is muted. The
profile is separate from the user's interactive browser. Browser security does not make
arbitrary inefficient JavaScript inexpensive: keep per-frame work bounded.

## MCP

Timeline evaluation renders only effectively visible web scenes, including the current clip
range and ancestor-folder visibility. Inactive sources retain their posters; their scripts are
not executed. A faulty future or hidden scene cannot interrupt the current shot. This also
avoids creating and evicting browser pages for every other shot on every playback tick.
The native probe includes an inactive scene whose callback throws if it is evaluated.

`editor_web_scene` supports `create`, `update`, `get` and `rasterize`, with the usual `appPid`,
`documentToken` and `revision` targeting. `create` takes `html`, optional `name`, `width` and
`height`; `update` also requires `layerId` and defaults dimensions to the existing source.
`get` returns `source: {html,width,height}`. `editor_state` reports `kind: "webScene"` and a
compact dimension/source-size summary. Use `editor_timeline` to seek and animate transforms,
`editor_preview` / `editor_export` to inspect the selected frame, `editor_media` to export MP4,
and `editor_save` to preserve editable source. It is not an `editor_batch` command.

Limits: 256 KiB UTF-8 per source, sides 1–4096, at most 8,847,360 intrinsic pixels, plus the
existing 4 MiB whole-manifest and document pixel budgets. Two browser pages are retained;
decoded frames have a 64 MiB pixel budget and at most 48 entries. Browser process/texture memory
is separate from this pixel cache. Pages and captured frames are reused, never serialized.

## Rendering and current limits

Each cached page retains both its controller and its `CoreWebView2` WinRT projection. The
projection owns event subscriptions and must survive asynchronous navigation; otherwise a
collection can lose completion events even though the scene has finished loading.

The browser renders offscreen; PNG capture/decode supplies premultiplied RGBA to the existing
GPU scene or CPU compositor. Browser calls stay on its STA owner; image decoding/composition
runs off the UI thread. This is not a zero-copy browser-to-GPU path. MP4, PNG sequences and
current-frame PNG export use the same frame evaluator. A later-frame script error stops
timeline preview and returns to the poster; export reports an error instead of silently
exporting that poster.

The development probe verifies transparency/half alpha, random seeks and repeat pixels, page
reuse/cache bounds, loading eight fresh pages during repeated garbage collection, native GPU
presentation and CPU fallback, save/reopen, exact PNG-sequence
pixels, MP4 output and later-frame error recovery. On this development machine, its simple
720p scene measured approximately 42 ms median for an uncached frame and 0.04 ms per cached
lookup. These are browser-capture measurements, not a guarantee for arbitrary HTML or 60 fps.
Interactive browser previews use a longest edge of up to 768 pixels during playback and 576
pixels while dragging the timeline. Canvas-only scenes can transfer their rendered pixels directly;
other layouts use browser screenshots. The browser still runs each scene at its intrinsic size.
Releasing the playhead, pausing, and exporting use full-resolution captures. Large or complex
scene scripts can still drop frames during live playback.

Run the Debug probe using `--web-scene-probe`, isolated `COMPOSITOR_PREFERENCES_DIRECTORY`,
and a fresh output folder (the PNG sequence intentionally refuses an existing directory).
The executable writes `web-scene-probe.json` beside itself. Core `WebSceneTests` cover source
round trips, validation, one-step edits/undo, save/load, copy/transform preservation and the
rasterization boundary.

WebView2 API documentation: [WinRT environment/controller](https://learn.microsoft.com/microsoft-edge/webview2/reference/winrt/),
[capture preview](https://learn.microsoft.com/dotnet/api/microsoft.web.webview2.core.corewebview2.capturepreviewasync).
