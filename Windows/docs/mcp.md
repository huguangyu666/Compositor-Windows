# MCP integration

## Reference motion tracking (Windows)

`editor_motion_track` requires the current appPid, documentToken and revision from `editor_state` and an existing timeline. Use a local Python environment with OpenCV and NumPy on PATH. Example arguments in addition to the target fields:

```json
{"operation":"analyze","path":"C:/Footage/take.mp4","start":0,"count":80,"x":54,"y":154,"width":52,"height":52}
```

The source start is zero-based. Count is 2–300 project frames, resampled using nominal source FPS. Use a textured rectangle with sides of 8–1024 source pixels. The result includes width, height, rate, points (source x, y and correlation score, or null) and zero-based lost indices. Scores are similarity measurements, not probabilities.

Use operation `apply` with the same inputs plus `layerId` and optional destination `frame` (default playhead). This re-reads the file. Keep the input unchanged between calls. It rejects missing matches and stale revisions. The target clip must cover the entire interval. The full reference maps to the full canvas, followed by optional canvas-pixel `offsetX` and `offsetY`. For cropped or letterboxed sources, use analyze and transform coordinates yourself. Linear position keys use a maximum sampled error of `tolerance` canvas pixels (0–20, default 1). Existing XY keys in the interval require explicit `replace: true`. Neighboring interpolation and endpoint holds follow the existing timeline rules. One Undo restores the previous track. Save separately.

For an Agent review loop, call `analyze`, inspect or correct its returned points, then call `applyPath` with `points` as exactly `count` canvas-space `[x,y]` pairs. This second operation does not invoke Python or reread the video. It still checks the current revision, layer locks, range, finite coordinates and existing-key replacement policy, then commits the corrected path as one Undo step.

The first usable Windows package is published under `Windows/artifacts/releases`. Its Release health check has verified that the packaged MCP server can import local media, write a reviewed tracking path, save a `.comp` project and export an MP4. The package includes FFmpeg and FFprobe. Python, OpenCV and NumPy remain optional runtime requirements for motion analysis itself.

`editor_motion_effects` adds, patches and removes reusable per-element **shake**, **trail** and
**shadow morph** effects, and runs one-click MV presets. It preserves authored transform keys and
exposes the same effects in the native library. Use `operation:list` for the catalog and read
`editor_state.timeline.tracks[].motionEffects` for the current stack. See
[parameters, rendering scope and examples](layer-motion-effects.md) and
[the morph modes and presets](#element-motion-effects-and-mv-presets).

`editor_puppet` also supports v19 free pin binding and native local-frame keys; see
[the pin operations and coordinates](puppet-pins-2026-11-15.md#mcp).
`skeleton` detects and binds an optional local v20 person rig in one Undo. `bones` replaces
constraints on an existing pin mesh; `chains:[]` removes them. `bind` also accepts `chains`,
whose `root/joint/tip` refer to exact UUIDs or unique pin names. A derived middle joint cannot
be independently keyed. State includes saved bone links; no weight bytes are returned.

`editor_puppet` adds local `detect`, `create` and `update` for character puppets. Joint input is
51 flat COCO-17 `[x,y,confidence]` values in source pixels. Motion is `gesture`, `greeting` or
`jump`; arms are `left`, `right` or `both`; speed is 0.5–2. Detection is a suggestion, so inspect
and correct landmarks before creating. Creation/update needs the optional local maker backend;
saved v18 playback does not. No upload. See [the native workflow](puppet-animation-2026-11-14.md).

The [shared native design library](asset-library.md#mcp) exposes `editor_library` with `list`,
`publish`, `newSequence`, `insert` and `openOriginal`. It preserves native layers/text/masks,
uses independent instances and stays local. Use `target: "canvas"` for image reuse without a
timeline, or `target: "timeline"` with optional frame/duration for a composition clip. Read fresh
editor state before each call. Animated/media/web design publishing remains unsupported.

See [real MCP-made samples](../samples/README.md) for editable poster typography and local
photography grading with Curves, Color Balance, a soft exposure mask and Undo. The guide includes
actual window captures, before/after exports and consolidated tool parameters.

Compositor.Mcp is a standalone stdio server with two tool families: live editor tools operate on
the running window's document, selection, AI session and undo history; the original package tools
operate on saved .comp folders. Image generation can use the editor's configured API/account,
or the external agent's own image tools through a local input/result exchange. MCP itself does
not supply a reasoning or image model. See [external-agent image generation](agent-image-mcp.md).

## AI mainline offline tools (Windows)

The following saved-package tools implement the current AI editing loop without a running editor
and without a visual model:

| Tool | Purpose |
| --- | --- |
| `editor_review` | Deterministic read-only review of a saved `.comp`: specs, sampled black/still/change frames, cuts, text bounds/contrast, end branding, audio peaks near cuts and editable structure. |
| `editor_replace_range` | Replace a range inside one native video clip, embed the replacement, preserve the original layer identity/base transform, and publish atomically. |
| `editor_project_version` | Append-only candidate versions under `<project>.versions/0001`, `0002`, ... with package copy, review, preview when available and metadata; `list`, `restore`, `compare`. |
| `editor_project_state` | Structured layers, tracks, global/source ranges, text typography, keyframes, media hashes, package revision and latest review. |

Example review:

```json
{"projectPath":"C:/work/Film.comp","maxSamples":96,"maximumEdge":720}
```

Example replacement:

```json
{"projectPath":"C:/work/Film.comp","startFrame":48,"endFrame":72,"videoPath":"C:/renders/shot07.mp4","sourceStartFrame":0}
```

The replacement result includes `rollbackVersionId`, `revision`, `beforeMediaSha256` and
`afterMediaSha256`. `editor_project_version` with `operation:"restore"` and that version ID
republishes the pre-change package. Version `create` records `modelName`, `generationScript`,
`selectionReason`, input hashes, cut points and the review summary. See
[the implementation and limits](ai-mainline-2026-12-24.md).

## Companion skill

`editor_adjustment` also creates native creative effect layers — Wave 1 (Bloom, ChromaticAberration,
CameraShake), the v23 comic set, the v24 manga/AMV set and the v25 set — and `editor_timeline`
accepts `effectAmount` keys for every one of them. `editor_motion_effects` adds per-element shake,
trail and the dual-mode `sdf`/`hard_cut` shadow morph, and runs the MV presets. See
[effect settings and ranges](creative-effects.md).

`editor_web_scene` creates, updates, reads and rasterizes editable web composition layers.
The source runs locally at an explicit timeline frame and is saved in the project; it supports
transparent HTML/CSS/SVG/Canvas alongside native layers. See [the contract and limits](web-scenes.md).

The repository includes [compositor-mcp](../skills/compositor-mcp/SKILL.md), an installable agent
skill for live editing, photo grading, editable layouts, masks and AI preview/accept workflows.
It includes focused examples and works without the app's source tree after installation. Configure
the MCP server separately as described below; installing instructions does not connect a server.

For Codex, copy the complete skill directory into the user skill directory. Run from the repository
root; the check preserves any existing installation for review:

```powershell
$taskSkillRoot = Join-Path $env:USERPROFILE '.agents/skills'
$taskSkillPath = Join-Path $taskSkillRoot 'compositor-mcp'
if (Test-Path -LiteralPath $taskSkillPath) { throw 'Review the existing compositor-mcp skill before replacing it.' }
New-Item -ItemType Directory -Path $taskSkillRoot -Force | Out-Null
Copy-Item -LiteralPath './Windows/skills/compositor-mcp' -Destination $taskSkillRoot -Recurse
```

Invoke it with, for example, “Use $compositor-mcp to grade the current photo with editable
adjustment layers, compare before/after and save the project.” Codex can also select it for matching
requests. If it does not appear, restart the client. See [official skill discovery guidance](https://learn.chatgpt.com/docs/build-skills).
Other clients supporting Agent Skills can install the same folder in their own skill location;
otherwise explicitly provide `SKILL.md` and its linked reference. The optional `agents/openai.yaml`
declares the `compositor` server name used by our installer; adapt it if your connection has a different name.

## Live editor connection

Build the App and the MCP server, then run the normal editor. Connect the stdio executable below
from an MCP client. For this computer, `tools/install-editor-mcp.ps1` adds only the `compositor`
server table to the user's Codex configuration; it does not store keys there. Restart that MCP
connection after installing. The [official client setup](https://learn.chatgpt.com/docs/extend/mcp)
describes shared Codex configuration.

The bridge is a same-Windows-user named pipe (`Compositor.Editor.<PID>`), with no TCP listener,
proxy process, downloaded server or extra NuGet dependency. All commands run through the editor's
existing operations on its dispatcher; rendering and image encoding use captured inputs on workers.

Live `editor_state` layer records also expose `locks` (effective inherited protection) and
`ownLocks` (that layer's own flags). Native editing and live tools respect the Windows editor's
local All/Position/Pixels/Transparency protection, including atomic batch/layout checks.
Locks are changed in the Layers pane and remembered on this computer; they are not serialized
into shared `.comp` packages and saved-package tools do not have this local editor state.

| Tool | Behavior |
| --- | --- |
| `editor_list` | List running editor PIDs; supply `appPid` if more than one is open. |
| `editor_state` | Read the live document token/revision, dimensions, layers, selection, undo/redo and AI status. |
| `editor_motion_effects` | `list` the catalog, `set` or `remove` per-element `shake`, `trail` and `morph`, or run an MV `preset`. A `set` patches only the supplied settings and keeps authored transform keys. See [element motion effects](#element-motion-effects-and-mv-presets). |
| `editor_shot` | Insert or replace an independent saved shot timeline, preserving editable layers and media. Requires a matching canvas and FPS. Replacement uses the existing top-level group ID and the same range. One Undo. See [Agent Teams](agent-teams.md). |
| `editor_motion_scene` | Inspect live or saved scene tracks, coverage, attachments, and motion continuity. Read-only. See [motion scene](#motion-scene). |
| `editor_reference_feedback` | Compare two synchronized local clips and locate visual differences in a saved project. [Reference feedback](#reference-feedback). |
| `editor_timeline` | Create/update `settings`, `seek` a frame, toggle `preview`, add `keyframe`, trim `clip`, `deleteKeyframe`, `moveKeyframe`, `shiftTrack`, `attachPin`, `detachPin`, `constrain`, `unconstrain` or `clear`. Positions are absolute layer centers; scales are base-size multipliers. Content edits are one Undo. Seeking/preview do not add history. Current animation frame is used by preview and export. |
| `editor_media` | Import managed local video/audio, `add` or `append` a source, `split` / `delete` a clip, `removeAsset` for an unused library source, set `audio` gain/mute/fades, `play` / `pause`, `export` a new H.264/AAC MP4, or `cancelExport`. Existing timeline tools move and trim clips. No upload. |

Media `export` starts a background job and returns its `requestId` immediately. Poll
`editor_state.mediaExport` for `status` (`running`, `completed`, `cancelled`, `failed`), progress
and error. Completion, rather than the initial tool response, confirms the MP4 exists. Import
can stream-copy large files and has a five-minute local preparation deadline. Restart an older
MCP server connection to discover the new media tool.

An external agent can render a video with its own tools and call `editor_media` with
`operation=import`, its absolute local `path`, and an optional zero-based timeline `frame`.
The editor copies the source into managed storage and creates a new layer and track in one
Undo step. Omitting `frame` uses the playhead. Explicit placement does not seek or overwrite
existing clips. Use the current document token and revision from `editor_state`.

### External video workflow

The agent controls generation. Only the rendered local file crosses into the editor.
For example, an agent can use Python, Blender, or FFmpeg to produce a silent 24 fps
one-second MP4 and place it on a 24 fps timeline as follows.

1. Target the editor by `appPid`. Read `editor_state` and `editor_preview` for the current
   playhead, document identity, frame rate and composition.
2. Render outside the editor. Before importing, check the document token and revision
   against the original state. Review any intervening edits before writing.
3. Call `editor_media` with `operation=import`, `path` and `frame=17`. Supply the PID,
   document token and revision on every mutation. Inspect the returned layer and track IDs.
   This creates a new track spanning frames 17 through 40 inclusive. It does not target
   a preexisting track or keep a live link to the outside renderer.
4. Use `editor_timeline` with `operation=seek` at 17 and 29, calling `editor_preview`
   after each seek. Seek enables preview and changes the playhead without adding history.
5. To discard the import, confirm that the import is still the last edit before calling
   `editor_history` with `action=undo` once. Seek back to the original frame if needed.
   Never retry a timed-out mutation blindly.

To verify this workflow without opening a user project, build the x64 win-x64 Debug app
and Debug MCP server, then run `./tools/verify-agent-media.ps1` from Windows with Node.js,
FFmpeg and FFprobe available. The script starts a dedicated Debug window and writes evidence
to a new directory under `artifacts/agent-media/`. The test requires no model credentials.

Built-in media and Python probes keep the latest two completed runs per mode and outcome under
`artifacts/agent-media`. The Python probe discards its temporary raw frame files when the app exits.
Use `-KeepEvidence` to retain everything, including those frames. Runs using `-RenderedBundle`
are always retained. A `.keep` file in an existing run, modified outputs, unmarked legacy folders
and folders containing filesystem links are excluded from automatic rotation. Do not store working
projects inside disposable probe folders.

For a short review clip, call editor_media with operation=export, a new MP4 path, and
optional inFrame (inclusive) and outFrame (exclusive). The job's totalFrames is the range
length. The clip starts at timestamp zero and the renderer, keyframes and audio still use
the requested source timeline interval. A partial export is not reused for full-timeline playback.

`editor_media` operation `detachAudio` takes a video clip `layerId` and creates an independent
audio-only clip referencing the same source. It mutes the video's original audio in the same
Undo. Existing `split`, timeline `clip` and `shiftTrack`, plus `audio` gain/mute/fades work on
the detached clip. `editor_state.timeline.tracks[].media.audioOnly=true` identifies it. This
operation upgrades the project to v15; ordinary media import stays v14.
| `editor_preview` | Return an MCP PNG image: `view=canvas`, `result`, `original`, `layer`, or `mask`. Layer/mask views require `layerId`. `maxSide=64..2048`, default 1024. Optional `region={x,y,width,height}` crops document pixels, or raw mask-grid pixels for mask view. Mask previews are opaque grayscale. No upload or disk write. |
| `editor_mask` | Refine a raster mask through native document-space `paint` points, mask-pixel `feather/expand/contract`, `invert`, opaque grayscale PNG `import`, `enable/disable` or `remove`. Gray values retain partial coverage. Brush value 0 hides, 255 reveals; radius .5–250, opacity greater than 0 through 1, hardness 0–1. Filters take amount 1–250. Import preserves the current mask grid and placement. The active selection constrains pixel edits by default (`respectSelection=false` ignores it). One Undo; source image pixels stay unchanged. |
| `editor_mask_color` | Add an editable raster mask revealing matching colors. Requires `layerId`, 1–16 flat RGB triplets in `colors`, and optional `fuzziness=0..200` (default 40). Uses the existing binary Color Range algorithm, preserves source pixels, refuses an existing mask, and adds one undo step. |
| `editor_select` | Undoable rectangle/ellipse (`x/y/width/height`), polygon (`points=[[x,y],…]`), canvas-sized opaque grayscale PNG (`mode=mask`, `path`; black protects, white selects), or local AI object selection (`mode=object`, `foregroundPoints`/`backgroundPoints`, optional `box`). Object mode uses document pixel coordinates, at most 64 points total, and `softEdges=true` by default. Original-image colors refine the boundary; soft edges estimate local boundary alpha. Additional object feather defaults to 0 and can be set explicitly. Install the optional model in the app first; MCP never downloads it or uploads image pixels. Each correction supplies all prompts and reuses unchanged image features. `combine=replace/add/subtract`, `feather=0..250`; `mode=feather` softens the current selection. `all` and `clear` remain available. Preparation runs on a worker. |
| `editor_batch` | Atomically apply 1–32 local layer, text, adjustment, layout, geometric selection or content-editing timeline commands as one Undo, without recording intermediate full-document history. Timeline operations are `settings`, `clear`, `clip`, `keyframe`, `deleteKeyframe`, `moveKeyframe`, `shiftTrack`, `attachPin`, `detachPin`, `constrain` and `unconstrain`; `seek` and `preview` stay standalone. Each item has `tool`, `arguments`, and optional unique `as` alias; later layer IDs, including `layerId`, `targetLayerId` and entries of `layerIds`, can use `$alias`. Returns `batchAliases`. Failure or a net-zero batch preserves content and redo. Import, mask-file reads, cloud jobs, history, save/open/export and nested batches are excluded. |
| `editor_layout` | `group`, `ungroup`, `align`, `distribute` or `crop`, one Undo. Non-crop operations take 1–256 distinct `layerIds`; selected descendants of selected folders are carried once. Group accepts `name`; ungroup takes one folder and discards its own opacity/blend/mask, as the native command does. Align uses `alignment=left/center/right/top/middle/bottom`, `relativeTo=layers` (2+ roots, default) or `canvas` (1+). Distribute requires 3+ roots, `axis=horizontal/vertical`, `spacing=gaps` (default) or `centers`, keeping endpoints fixed. Geometry uses rotated placement bounds, includes hidden folder content and excludes effects. Linked masks follow; independent masks stay fixed. Crop takes integer `x/y/width/height` inside the canvas, preserving source image pixels and shifting guides, masks and selection. |
| `editor_text` | Omit `layerId` and supply `content` to create editable text; otherwise edit existing text. Optional fontName/fontSize, sRGB `color=[r,g,b]` in 0–1, alignment Left/Center/Right, tracking/leading and boxWidth/boxHeight. x/y place new text. Existing text preserves placement and omitted style fields. One Undo. |
| `editor_adjustment` | Create with an advertised `kind`, or update an existing `layerId`. `settings` patches the exact camelCase adjustment fields in state, including nested objects. Omitted fields are retained; invalid values publish nothing. One Undo. All 17 creative effect kinds are accepted, including the v23, v24 and v25 generations; see [creative effect layers](#creative-effect-layers). |
| `editor_ai_prepare` | Capture the full canvas and frozen selection/expansion mask for an external agent. `operation=remove/replace/expand`, default replace; expand accepts `left/right/top/bottom`. Returns `ai.source=agent`, `status=waiting`, `requestId` and `input` paths/dimensions. Temporary files only; no editor API key, network request or Undo. |
| `editor_ai_import` | Read a local generated PNG `path` for the exact prepared `requestId`. Reapply frozen coverage and show up to three review candidates; no history or cloud request. The PNG represents the full prepared canvas and is resized if needed. Review and use the existing accept/cancel tools. |
| `editor_ai_start` | Start one `remove`, `replace` or `expand` request. Required `model` is an exact advertised ID. Uses saved `connection=api` by default; `account` must be explicit. Resolution is automatic (`resolution=auto`). Accepts prompt and left/right/top/bottom expansion pixels. Uploads inputs and can incur provider charges. |
| `editor_ai_accept` | Accept matching `requestId` and optional zero-based `candidateIndex` as one layer/undo step. |
| `editor_ai_cancel` | Cancel local waiting for matching `requestId`; `discard=true` also closes the preview. |
| `editor_history` | One `action=undo` or `redo`. |
| `editor_save` | Use the editor's captured, conflict-checked save; a first save needs an absolute new `.comp` path. No folder picker. |
| `editor_open` | Open an absolute `.comp` path. Save the current dirty document first. |
| `editor_export` | Export the committed canvas or an isolated raster `layerId` on transparency to a new absolute `.png` in an existing folder. Set `sourcePixels: true` with `layerId` to write its full stored raster at native dimensions, bypassing canvas clipping, layer transforms, masks, and timeline effects. For media and Web Scenes this is the stored poster. |
| `editor_trim_layer` | Crop a raster layer's transparent margins, including a same-grid attached mask, with unchanged placement and one Undo. Editable text/shapes, effects and independent masks are refused. |
| `editor_layer_select` | Select `layerId`, expand its ancestor rows and target its content. Clears mask/effect targeting without creating content history. |
| `editor_layer_import` | Import an absolute local PNG `path`, with optional `name`, in the current folder. Optional `x/y/width/height` place the full input rectangle; supply both dimensions or neither. Defaults to source size, centered. `trim=true` (default) crops fully transparent margins without moving visible artwork; false retains the full grid. One Undo; no cloud request or save. |
| `editor_layer_import_svg` | Render model-authored `svg` code or an absolute UTF-8 `.svg` `path` into a transparent raster layer. Exactly one input is required, with integer output `width`/`height`; optional viewport `x`/`y`, `name` and `trim` (default true). Crops transparent margins without moving visible content. Uses the current folder, creation animation and one Undo. No cloud request or save; SVG source/vector nodes are not retained. |
| `editor_layer_transform` | Set any of `x`, `y`, `width`, `height`, `rotation` for `layerId` in one Undo. Omitted fields retain their values. Uses the normal visible-layer/folder transform and linked-mask behavior. |
| `editor_layer_reorder` | Place `layerId` at `position=top/bottom/above`; `above` requires `aboveLayerId`. Omitted `parentId` keeps the current folder; explicit null moves to the root. Selects the moved layer; one Undo. |
| `editor_layer_duplicate` | Copy `layerId`, including folder descendants, editable content and masks; select the copied root. One Undo. |
| `editor_layer_delete` | Delete `layerId` and its descendants in one Undo. Refuses surviving clipping/live-mask dependents; resolve those links in the editor first. |
| `editor_layer_rename` | Rename `layerId` with nonempty `name` of at most 512 characters; one Undo. |
| `editor_layer_visibility` | Set `visible` for `layerId`; one Undo. |
| `editor_layer_opacity` | Set `opacity=0..1` for `layerId`; out-of-range values are refused. One Undo. |
| `editor_layer_blend` | Set an advertised `blendMode` for a non-folder `layerId`, such as `Multiply` or `Soft Light`. Exact case-sensitive manifest names; one Undo. |

For a v13 cloth track, `editor_state.timeline.tracks[].mesh` contains dimensions, cycle duration,
vertex/triangle counts and pose count, omitting packed poses. Use `editor_timeline` with
`operation: "clothMesh"`, `layerId`, and `mesh` to bind or replace baked cloth on an editable
raster in one undo step. Supply the normal document token and revision. Existing track keys
and clip bounds survive. Media and character rigs are refused. Use source PNG dimensions,
not display size. The editor pipe accepts up to 1 MiB of request text. Use a programmatic
client to pass the returned dictionary directly, without copying pose text into a prompt.

```python
from cloth_mesh import cloth_mesh  # Windows/tools, requires NumPy
args = dict(operation="clothMesh", layerId=layer_id, documentToken=token,
            revision=revision, mesh=cloth_mesh(width, height))
```

The same dictionary works as a raster track's `mesh` in a v13+ project. Optional arguments
are `seconds` (0.25-60), `amplitude` (0-0.5 of width), `waves` (0.1-4), `curl` and
`inertia` (0-1), `pin` (fixed top fraction, 0-0.9) and `direction` (-1 or 1 for lateral sway).
The generator reduces excessive displacement to prevent inverted triangles. The 32 baked
poses repeat from the track start. Edge curl is a projected warp, without self-occlusion.
For directed motion, pass `controls` as 2-32 rows of
`(phase, leftX, rightX, leftY, rightY, windTime)`. Start with six zeros. Phase increases
strictly in [0, 1). X and Y are signed offsets from rest in fractions of source width
and height, respectively, bounded to [-1, 1]. Wind time is measured in cycles (-32 to 32).
Repeat offsets and wind time at successive keys to hold still. The 32 native poses sample
the linear curves at i/32. Values hold after the last key until the final interpolation
back to rest. Displacement may be reduced to preserve triangle orientation.

`editor_state.timeline` includes duration, frame rate, loop, current frame, preview/playback state
and serialized tracks (or null for a static document). `editor_timeline` uses integer frames;
`inFrame` is inclusive and `outFrame` exclusive. `values` accepts `positionX`, `positionY`,
`scaleX`, `scaleY`, `rotation` and `opacity`; interpolation is `linear`, `smooth` or `hold`.
Folders and adjustments support opacity/clip only. `properties` optionally limits key removal or
movement; moving to an occupied property frame replaces that key. Settings default to 120 frames,
24 fps and loop enabled. Frame-rate changes preserve seconds. Disable animation preview with
`operation=preview, enabled=false` before ordinary pixel/layer edits. Save, history and export work
with preview enabled; seek and playback leave document history and source pixels untouched.

Example, with fresh token/revision on each dependent call:

```json
{"operation":"settings","durationFrames":120,"framesPerSecond":24}
{"operation":"keyframe","layerId":"<id>","frame":0,"values":{"positionX":100,"positionY":200,"opacity":0},"interpolation":"smooth"}
{"operation":"keyframe","layerId":"<id>","frame":48,"values":{"positionX":500,"positionY":200,"opacity":1}}
{"operation":"seek","frame":24}
```

Then use `editor_preview` to inspect the middle frame. Build many clips and keyframes with `editor_batch`; this creates one atomic Undo and avoids one MCP round trip per layer. Only `seek` and `preview` remain standalone because they change review state without adding history.

Use `editor_timeline` with `operation: "attachPin"`, a child `layerId`, `targetLayerId` and
`pinId` to bind a part to another layer's free puppet mesh. Read pin UUIDs from
`editor_state.timeline.tracks[].mesh.pinAnimation.pins`. The optional `anchorX` and `anchorY`
are normalized in the child artwork and default to `.5` and `1`. The child retains rotation,
scale and opacity keys. `detachPin` with the same child `layerId` restores position key playback.
The saved link is returned as `pinAttachment` in the child's timeline track.
No animation operation uploads an image or requests a cloud model.

All write tools require the latest `documentToken` and integer `revision` returned by
`editor_state`. Read again after each write. A stale target is refused before changing anything.
Active document drafts/dialogs are refused; an AI preview must be accepted or discarded before an
unrelated edit. These tools do not expose credentials or alter login settings.

Live layer commands join the serial canvas input queue so a rendering worker finishes reading its
inputs before a mutation. PNG reading/decoding runs on a worker; document identity, revision and
idle state are checked again before publishing it. A timed-out queued layer command is retired
and cannot apply later. None of these layer commands uploads images or starts a cloud job.
History uses the same selection synchronization as the editor's Undo/Redo commands, so the layer
rows and transform controls follow the restored active layer.

The editor displays local MCP operation feedback without extra tool parameters: a virtual cursor
draws the exact creation bounds before publication, transforms show their destination, and batches
use compact feedback. **View > AI Operation Animation** controls the overlay; Windows reduced-motion
settings suppress movement and delay. Feedback adds no document layers or history. Targets are
revalidated after the preview, so an intervening document edit or switch refuses stale publication.

`editor_state` includes `selectedLayerIds`; each layer also reports `kind`, `hasMask` and
`blendModeName`. The existing numeric `blendMode` field is retained. Layer arrays are in manifest
order (bottom to top among siblings). Transform x/y describe the unrotated bounds; rotation is
clockwise around the center. Width/height must be 1–300000 and x/y must be within ±1000000.
For a folder, these values address its visible drawable descendants' group bounds. Editable
text/shapes keep the normal editor transform behavior. Text and adjustment metadata are returned
as camelCase `text` and `adjustment` objects. Video tasks are not exposed.

Typical workflow: state → select → state → AI start → poll state until `ai.status=ready` → preview
result/original → accept → undo/redo if needed → save/export. AI start returns `requestId`
immediately, so polling and cancellation need no foreground window. A failed/cancelled job is not
automatically retried or applied; discarding leaves the document intact. Expansion requests opaque
generated output, while the original canvas remains protected by the local coverage mask. Nonempty
AI result layers automatically trim fully transparent margins in preview and on acceptance; the
canvas size, subject position and all nonzero alpha edges remain unchanged. Existing masked cutouts
can be trimmed with `editor_trim_layer` after reviewing the layer.

Live tool failures return MCP `isError=true`. After a connection timeout, read state to learn the
outcome before repeating a write. Cancelling local waiting does not promise to cancel provider billing.

For `connection=api/account`, model IDs remain `gpt-image-2.5-flare` and `gpt-image-2.5-sunburst`.
Invalid connections, unadvertised models and nonautomatic resolution are refused before opening
a draft or uploading. Custom API addresses and credentials are configured in the editor; MCP never
accepts keys. Image edits use a native mask and also protect unselected pixels locally.

`editor_ai_start` accepts up to four `references=[{path,role}]` and `preserve` instructions of at
most 1000 characters. Roles are `general/identity/clothing/style/composition`. Files are bounded
to 14 MiB and 16 megapixels, decoded locally and reduced to at most 1600 pixels before upload.
The canvas is always image 1; reference images follow it. Roles use those actual image numbers. The combined encoded input
budget is 48 MiB, with the selected model's count and size limits checked before uploads. These
constraints guide the model; they do not guarantee identity preservation inside the editable area.

`editor_state.layers[].mask` reports grid dimensions, enable/link flags and placement. Use mask
and layer detail previews to compare edge coverage before and after a refinement. Disabled masks
remain disabled during filter/import operations; enable them explicitly before painting. A stale
target is refused after worker preparation. Square max/min grow/shrink retains gray coverage.

## Creative effect layers

`editor_adjustment` takes one of the 17 creative `kind` strings and the matching nested settings
object. Omit `layerId` to add a new effect layer — canvas-sized, in the active layer's folder,
directly above the selection — or pass `layerId` to patch an existing one, where `kind` is optional
but must match the layer's existing kind. `settings` is a partial patch — omit a field to keep it,
and supply colors as sRGB objects with 0–1 channels.

| `kind` | Settings object | Primary amount | Introduced |
| --- | --- | --- | --- |
| `Bloom` | `bloomSettings` | `strength` 0–5 | v17 |
| `ChromaticAberration` | `chromaticAberrationSettings` | `amount` 0–100 | v17 |
| `CameraShake` | `cameraShakeSettings` | `amount` 0–100 | v17 |
| `GlitchSlash` | `glitchSlashSettings` | `amount` 0–100 | v23 |
| `MangaShutter` | `mangaShutterSettings` | `progress` 0–100 | v23 |
| `RadialErupt` | `radialEruptSettings` | `progress` 0–100 | v23 |
| `CrossFlash` | `crossFlashSettings` | `strength` 0–100 | v23 |
| `ClothWave` | `clothWaveSettings` | `amplitude` 0–100 | v23 |
| `ComicFrame` | `comicFrameSettings` | `thickness` 0–100 | v23 |
| `SpeedLines` | `speedLinesSettings` | `strength` 0–100 | v24 |
| `Halftone` | `halftoneSettings` | `strength` 0–100 | v24 |
| `VhsCrt` | `vhsCrtSettings` | `strength` 0–100 | v24 |
| `RadialZoomBlur` | `radialZoomBlurSettings` | `strength` 0–100 | v24 |
| `InkOutline` | `inkOutlineSettings` | `thickness` 0–40 | v25 |
| `FilmBurn` | `filmBurnSettings` | `strength` 0–100 | v25 |
| `PixelSort` | `pixelSortSettings` | `strength` 0–100 | v25 |
| `SplitScreen` | `splitScreenSettings` | `thickness` 0–40 | v25 |

Every field, range and default is listed in
[the creative effects reference](creative-effects.md). `editor_state.layers[].adjustment`
returns the saved values after a write, so a second call can patch only what changed.

Wave 1, one new layer:

```json
{"documentToken":"<token>","revision":12,"kind":"Bloom","settings":{"bloomSettings":{"strength":1.4,"radius":32,"threshold":0.62}}}
```

v23, one new layer:

```json
{"documentToken":"<token>","revision":18,"kind":"CrossFlash","settings":{"crossFlashSettings":{"strength":90,"centerX":0.5,"centerY":0.45,"radius":620,"rays":4,"wash":0.7,"color":{"red":1.0,"green":0.16,"blue":0.22}}}}
```

v23, patching an existing layer (`kind` is optional here but must match):

```json
{"documentToken":"<token>","revision":19,"layerId":"<effectLayerId>","kind":"GlitchSlash","settings":{"glitchSlashSettings":{"amount":40,"sliceCount":18,"chromaticSplit":16,"frameStep":2}}}
```

v24, one new layer:

```json
{"documentToken":"<token>","revision":24,"kind":"Halftone","settings":{"halftoneSettings":{"strength":100,"mode":1,"dotSize":10,"angleDeg":45,"contrast":1.3,"inkColor":{"red":0.06,"green":0.05,"blue":0.08},"paperColor":{"red":0.96,"green":0.94,"blue":0.9}}}}
```

v25, one new layer:

```json
{"documentToken":"<token>","revision":31,"kind":"SplitScreen","settings":{"splitScreenSettings":{"thickness":10,"panels":2,"angleDeg":-12,"offset":0.0,"dividerColor":{"red":0.03,"green":0.03,"blue":0.05},"accentColor":{"red":0.89,"green":0.04,"blue":0.09}}}}
```

v25, a transparent cut-out sticker border, then a cyber glitch pass:

```json
{"documentToken":"<token>","revision":32,"kind":"InkOutline","settings":{"inkOutlineSettings":{"thickness":8,"softness":0.2,"outerOnly":true,"color":{"red":0.15,"green":0.4,"blue":0.91}}}}
{"documentToken":"<token>","revision":33,"kind":"PixelSort","settings":{"pixelSortSettings":{"strength":70,"threshold":0.45,"maxLength":80,"vertical":false,"reverse":false}}}
```

Adding a creative effect upgrades the document to that effect's introduction version and one Undo
removes it and restores the prior version.

## Element motion effects and MV presets

`editor_motion_effects` is layer-scoped: `layerId` must name a raster layer or a video clip. Groups,
adjustment layers and audio-only or non-video media clips are refused. Operations are `list`, `set`,
`remove` and `preset`. The three effects combine on one layer, and a `set` patch touches only the
fields you send. Shake or trail alone upgrades the document to v21; adding a morph makes it v23.

| `effect` | Fields |
| --- | --- |
| `shake` | `enabled`, `amplitudeX`/`amplitudeY` 0–500 px, `frequency` .1–60 Hz, `rotation` 0–45°, `scale` 0–.5, `frameStep` 1–12, `seed` |
| `trail` | `enabled`, `durationFrames` .125–240, `samples` 1–32, `decay` 0–1, `opacity` 0–1, `taper` 0–1, `blend` `normal` or `add` |
| `morph` | `enabled`, `targetLayerId`, `mode` `sdf` or `hard_cut`, `startFrame`, `endFrame` > `startFrame`, `feather` .5–32, `silhouetteOnly`, `red`/`green`/`blue` 0–1, `interpolation` `linear`/`smooth`/`whip_in`/`whip_out`, `holdSteps` 1–12 |

**The morph mode is `settings.mode`** (`sdf` or `hard_cut`) — the inspector labels it *Transition
mode (sdf / hard_cut)*. It is not a separate top-level `morphMode` key; send it inside `settings`.
`sdf` interpolates signed distance fields between the two silhouettes, so the edge stays sharp and
there is no double-exposure ghosting; `hard_cut` is a one-frame snap at `startFrame` with no
intermediate frames, which makes `startFrame: 15, endFrame: 16` a true cut.
`targetLayerId` must be a different layer with raster pixels: groups, adjustment layers, editable
text, shapes, web scenes and the layer itself are refused, and a target that later disappears is
pruned on load.

Shake and trail on one layer, leaving the untagged fields alone:

```json
{"documentToken":"<token>","revision":21,"operation":"set","layerId":"<id>","effect":"shake","settings":{"amplitudeX":9,"amplitudeY":11,"frequency":18,"rotation":2.2,"frameStep":2,"seed":47}}
```

```json
{"documentToken":"<token>","revision":22,"operation":"set","layerId":"<id>","effect":"trail","settings":{"durationFrames":14,"samples":16,"decay":0.83,"opacity":0.65,"taper":0.7,"blend":"add"}}
```

The smooth silhouette morph:

```json
{"documentToken":"<token>","revision":23,"operation":"set","layerId":"<sourceLayerId>","effect":"morph","settings":{"mode":"sdf","targetLayerId":"<targetLayerId>","startFrame":12,"endFrame":24,"feather":3,"silhouetteOnly":true,"red":0.024,"green":0.024,"blue":0.031,"interpolation":"whip_in","holdSteps":1}}
```

The one-frame `hard_cut` snap at the same beat:

```json
{"documentToken":"<token>","revision":24,"operation":"set","layerId":"<sourceLayerId>","effect":"morph","settings":{"mode":"hard_cut","startFrame":15,"endFrame":16}}
```

Removing an effect keeps the other two:

```json
{"documentToken":"<token>","revision":25,"operation":"remove","layerId":"<id>","effect":"morph"}
```

`list` needs the same token and revision and returns the effect catalog, the preset names and the
`stackable`/`layerScoped` flags:

```json
{"documentToken":"<token>","revision":25,"operation":"list"}
```

`operation:"preset"` builds a complete one-Undo MV moment. The accepted names are
`starTrail`, `kineticTitleSlam`, `heroFloatBillow`, `impactFlashCut`, `laserEyeBurst` and
`eyeFlare`:

```json
{"documentToken":"<token>","revision":26,"operation":"preset","preset":"impactFlashCut","frame":48}
```

```json
{"documentToken":"<token>","revision":27,"operation":"preset","preset":"laserEyeBurst","centerX":0.5,"centerY":0.42,"angleDeg":10,"durationFrames":24,"frame":48}
```

```json
{"documentToken":"<token>","revision":28,"operation":"preset","preset":"kineticTitleSlam","layerId":"<titleLayerId>","frame":0}
```

`kineticTitleSlam` and `heroFloatBillow` require `layerId`; `impactFlashCut` builds its own
adjustment layers and needs none. Optional preset arguments are `frame` (defaults to the current
playhead), `centerX`/`centerY`, `angleDeg`, `durationFrames` and `width` (`eyeFlare`). Write
presets before authoring that layer's own keyframes: `impactFlashCut` and `laserEyeBurst` set the
timeline duration and fps, so a later `editor_timeline` `settings` call can change them again.

Four of the ten MV presets stay UI-only because they take structured input a caller cannot usefully
guess: **Editorial Title Card** (headline, subtitle and palette), **Crimson Noir Grade** (a Gradient
Map layer — the same result is reachable with `editor_adjustment` `kind: "GradientMap"` and
`gradientMapSettings`), **Beat Zoom Pump** (reproducible by keying `scaleX`/`scaleY` on your own beat
list) and **Auto-Sync WAV Beats** (which needs a file picker). Puppet acting presets (Hero Breathing,
Arm Raise Cheer, Eye Widen Snap, Cape Whip) are native UI commands and have no MCP operation.

## Animating a creative effect

`editor_timeline` keys the primary amount with `values: {effectAmount: …}`. Keys are validated as
0–100 for every creative kind, and Bloom is additionally capped at 5. Ink Outline and Split Screen
saturate at 40 because their parameter ceiling is 40; keep keys inside that range for predictable
results. Other settings are not independently keyframeable in this version.

```json
{"documentToken":"<token>","revision":34,"operation":"keyframe","layerId":"<effectLayerId>","frame":0,"values":{"effectAmount":0},"interpolation":"linear"}
{"documentToken":"<token>","revision":35,"operation":"keyframe","layerId":"<effectLayerId>","frame":4,"values":{"effectAmount":100},"interpolation":"hold"}
{"documentToken":"<token>","revision":36,"operation":"keyframe","layerId":"<effectLayerId>","frame":8,"values":{"effectAmount":0},"interpolation":"linear"}
```

Animating the amount never rewrites the saved settings, so removing the keys returns the effect to
its authored look. Non-effect layers refuse `effectAmount`.

Verification: `node tools/verify-editor-mcp.mjs <Compositor.Mcp.exe> [appPid]` checks discovery and
optionally an actual editor state/image. `--ai-image-probe` now has six groups; its final group
drives a real stdio MCP process against a real App using simulated image responses, including
UTF-8 paths, protected pixels, stale targets, wrong request IDs, accept/history, save/reopen,
color masks and their undo/transparent previews, expansion, cancellation, and invalid connection/resolution rejection before uploading. The live group also drives PNG layer import, selection,
rename, visibility, opacity, blend mode, combined transform/linked mask, reorder, duplication and
deletion; it checks exact Undo/Redo metadata, restored UI selection, invalid/stale requests,
AI-preview exclusion and saved pixels. A separate custom API group checks editable endpoints,
settings persistence, saved credentials, preview and Undo. All cloud responses are simulated.
Discovery exposes 36 tools: 30 live tools and six package tools. Original package/watcher interoperability remains
a separate probe.

## Build and launch

From the repository root:

    dotnet build Windows\tools\Compositor.Mcp\Compositor.Mcp.csproj

Use the built executable as the MCP client's command. Its output path is:

    Windows\tools\Compositor.Mcp\bin\Debug\net9.0-windows10.0.19041.0\Compositor.Mcp.exe

The server reads one JSON-RPC message per line from stdin and writes responses to stdout. Startup
status goes to stderr so it does not corrupt protocol output. It is normally launched and managed
by the MCP client, not by a user shell.

Client configuration formats differ. A common stdio shape is shown below; use the equivalent
fields in the MCP client you actually run:

    {
      "mcpServers": {
        "compositor-windows": {
          "command": "C:\\Users\\YOUR_NAME\\path\\Compositor.Mcp.exe",
          "args": []
        }
      }
    }

There are no server command-line arguments or environment variables. Start the MCP client after
saving configuration. Live tools find a running editor; package tools start with open_project.

## Protocol surface

Previews share settled immutable assets and render at the requested scale instead of composing
the full document and then resizing it. Up to four PNGs, totaling at most 16 MiB, are cached by
document token/revision, view, size, layer and AI request state; `cached` reports a hit. Pixel output
for reduced previews follows the compositor's scaled sampling; full-resolution export is unchanged.

API/account adapters do not expose provider task IDs and do not support interrupted-task recovery.
The retired provider task tools are no longer advertised or accepted. Existing local recovery files
are left untouched.

The server identifies as compositor-windows version 1.1.0, negotiates 2024-11-05 or 2025-06-18,
and declares the tools capability. It handles initialize, ping, tools/list, and tools/call. It
does not expose resources or prompts, and it does not use the official .NET MCP SDK. Treat this as
a narrow protocol implementation; broader client compatibility has not yet been established.

The package tool family holds one current project path at a time and requires open_project first.
Those calls reload the package from disk. Live tools instead use the currently shown in-memory
document, including unsaved edits, and require no package-tool open_project call.

## Saved-package tools

### open_project

Required arguments:

| Name | Type | Meaning |
| --- | --- | --- |
| path | string | Existing .comp project directory containing manifest.json |

Loads and validates the project. Returns canvas dimensions, layer count, and manifest version.

### get_project_state

No arguments. Returns text containing canvas dimensions, resolution, format version, document
UUID, and each layer's UUID, name, kind, transform, visibility, opacity, blend mode, and parent.
Layers are described bottom to top.

### add_layer

| Name | Type | Required | Meaning |
| --- | --- | --- | --- |
| name | string | yes | Layer name |
| pngPath | string | no | PNG file to import |

Adds a visible, normal-blend raster layer above the active layer. Without pngPath, it creates a
blank record covering the canvas. With a PNG, the layer starts at origin 0,0 with natural pixel
size. Sets the new layer active and saves.

### replace_layer_image

| Name | Type | Required | Meaning |
| --- | --- | --- | --- |
| layerId | string | yes | Existing layer UUID |
| pngPath | string | yes | Source PNG path |
| resizeToImage | boolean | no | Use the PNG's pixel width and height as the layer display size. Defaults to false. |

Replaces that layer's raster pixels and saves the project. The layer retains its UUID and display
transform by default.

### update_manifest

Top-level arguments:

| Name | Type | Meaning |
| --- | --- | --- |
| activeLayerId | string | Set the active UUID; it must identify an existing layer |
| layers | array | Partial layer updates; each item must include id |

Each layers item may include:

| Name | Type | Behavior |
| --- | --- | --- |
| id | string | Required layer UUID |
| name | string | Replace name |
| isVisible | boolean | Replace visibility |
| opacity | number | Clamped to 0–1 |
| blendMode | string | Exact Compositor manifest blend-mode name |
| originX, originY | number | Replace one or both origin coordinates |
| width, height | number | Replace one or both transform dimensions |
| rotation | number | Replace clockwise rotation in degrees |
| parentId | string or null | Move under an existing folder, or clear the parent |

This tool does not alter layer order, pixels, masks, or adjustment settings. It validates the
result and saves it. A value that creates metadata forbidden by the manifest's current version
fails validation; there is no automatic format upgrade.

### export_image

| Name | Type | Required | Meaning |
| --- | --- | --- | --- |
| path | string | yes | Destination file path; its folder must already exist — the server writes the file but never creates the folder it was given |
| format | string | yes | png, jpeg, or jpg |
| quality | number | no | JPEG quality 0–100; default 90 |

Renders the current project into the existing destination directory. JPEG transparency is
flattened over white. Export does not change project dirty state.

## Example interaction

The exact client UI varies, but a typical agent sequence is:

1. Call open_project with an absolute path such as C:\Art\Poster.comp.
2. Call get_project_state and keep the existing layer UUIDs.
3. Create or obtain a PNG with the external image tool.
4. Call add_layer with its name and pngPath, or replace a known layer with replace_layer_image.
5. Use update_manifest to set the layer opacity, blend mode, or transform.
6. Call export_image for a flattened preview or deliverable.

An open editor watches the same package and normally reloads after a complete external save. If
the UI contains unsaved edits, it asks before touching them (revert takes the disk, keep mine
declines, closing without an answer leaves the change pending; a stroke, transform commit or
open sheet defers the question with backoff rather than pulling pixels out mid-edit).
The window keeps ONE watcher, bound to the tab currently shown, and it baselines its digest
when it attaches - so a package an agent rewrote while its tab was parked fires no event. The
tab-switch door (rebind) closes that: on arrival it compares the tab document's saved digest
against the disk, and on a mismatch runs the same reload/ask flow the watcher uses (a clean tab
reloads, a dirty one asks), matching the Mac's resume-time check on its per-tab controllers
(`resumeExternalChangeCheck`, IO/ProjectController+ExternalChanges.swift:28-30). The surface is
at ARRIVAL, not live: a background tab shows the change when you switch to it, not while you
look elsewhere - which is the same moment the Mac's dirty-tab ASK waits for.

## Errors and limits

The server answers every request line, including one it cannot parse, and separates which side
failed by JSON-RPC code: `-32700` for a line that is not JSON (its `id` is null, because the id
could not be read), `-32601` for a method the server does not implement, `-32602` for an argument
problem the caller can fix — a missing or mis-typed parameter, an unknown tool name, an export path
whose folder does not exist — and `-32000` for file or project state the server could not read or
validate (`IOException`, `ProjectFormatException`). Clients can key retry behavior off the code
instead of only the message. The server handles one line at a time and is intended for one
client process. MCP calls are not a substitute for concurrent multi-writer locking.

Only PNG is accepted by package layer-image tools. They operate on local paths accessible to the
server process and do not expose image generation, live selections or undo. Use the `editor_*`
family for live image previews, AI status/cancellation and undo. Neither family exposes a remote
network listener or a general resource URI transport.

## Security and workflow

Treat tool arguments as trusted automation input: calls can overwrite project layers and exported
files. Use a working copy for experiments. Each mutation goes through the same project validator
and atomic store as the app. Package writes compare the acknowledged disk digest and refuse
conflicts; read get_project_state before reviewing/repeating a refused change. Live writes also
check document identity and revision. Prefer live tools while sharing a document with a person.

## Python animation layers (Windows preview)

An external agent writes Python, runs it locally, and submits a finished frame bundle.
The native editor never runs the source. Only run trusted code in the helper, which is
a normal Python process with the caller's permissions. Inspect retrieved code before running it.

From Windows/ with Python and Pillow installed for this example, choose a new output directory.

```powershell
python tools/python-layer/vetra_render.py tools/python-layer/orbit.py "$PWD/orbit-bundle" --width 640 --height 360 --frames 48 --fps 24
```

Choose **Import Python Animation…** and select the generated layer.json, or use
`editor_python_layer` with the live appPid, documentToken and revision from editor_state.

- `create` takes an absolute bundle directory in path, optional name and start frame (frame).
- `get` takes layerId and returns source, width, height, frames and fps. The state kind is python.
- `update` takes layerId and a fresh bundle path. Keep dimensions, frame count and fps unchanged.
  Placement, transforms and track timing survive. Each successful edit is one Undo.
- Use editor_timeline preview and seek, editor_preview, then editor_media export for a timeline range.

The function render(frame, width, height, fps) receives a zero-based integer frame. Return
straight RGBA8 bytes, a Pillow RGBA image or a uint8 NumPy H × W × 4 array. Bundle v1
contains UTF-8 source.py (up to 256 KiB), six-digit .rgba files and a final layer.json
with integer version, width, height, frames and fps. Limits are 4096 per side, 600 frames,
120 fps and 256 MiB of uncompressed frames across the project. The cache is memory resident.

The shared manifest stays unchanged. Windows stores source and compressed frames in a
private PNG ancillary chunk (vpYL v1) in the project poster. Sharing the project or its
original layer PNG shares source code. Other readers display frame zero and may strip
the extension when re-encoding. Keep the original project. Normal canvas PNG exports
do not carry this chunk. Run tools/verify-agent-media.ps1 -PythonLayer for the end-to-end probe.

### Motion helper for external Python authors (experimental)

The runner can import `vetra_motion` from the same directory. Install Pillow and NumPy
in the external interpreter. The font aliases use Windows Impact, Arial Black,
Consolas Bold and Arial Bold Italic. The helper is an authoring dependency. Keep a copy
alongside the runner when sharing source for re-rendering. Saved frames play without it.

```python
from vetra_motion import Stage, ease, kick, mix

def render(frame, width, height, fps):
    c = Stage("#171717", width, height)
    arrival = ease(frame, 0, 15, "back")
    c.text("GO", mix(-180, width / 2, arrival), height / 2, 160, "#ff5722", slant=.18)
    return c.finish(dx=kick(frame, 12) * 12)
```

The stage defaults to an opaque 640 × 360 canvas. Text and boxes are center-anchored.
Units are pixels and clockwise degrees. Alpha runs from 0 to 1. Text uses visible ink
bounds. Pass clip=(left, top, right, bottom) to reveal a word within screen coordinates.
Use stroke for outline-only text, tracking for inter-letter spacing and stretch for
horizontal scaling. Drawing order controls overlap. The stage supersamples at 3×.
The underlying Python runner still supports transparent RGBA layers.

`ease` takes frame, start, end and mode (linear, smooth, in, out or back).
`kick` is a damped oscillation starting at the specified hit frame.
`burst` takes normalized progress and a fixed seed so frames can be sampled out of order.
`finish` applies camera position, zoom, horizontal box blur and RGB separation.
Use `tools/verify-agent-media.ps1 -RenderedBundle <directory>` to import and export
a trusted, already rendered 640 × 360, 24 fps bundle via the isolated native probe.

## Local video comparison with motion_audit

Implemented in the Windows stdio MCP server. No running editor, open project or network
connection is needed. Rebuild and restart the server after updating it. The server runs
the bundled shot-fidelity.py using python.exe on PATH in isolated mode. Install NumPy,
OpenCV and Pillow in that interpreter's environment.

Pass an absolute local reference video path in reference, one to eight absolute video paths
in candidates, and a new absolute folder path in output. Existing folders are refused.
Optional plan accepts a deconstruction.json with contiguous shot spans covering the reference.
Optional anchors takes comma-separated zero-based reference frames such as "208,211,233".
Use equal-duration constant-frame-rate cuts. Allow several minutes for longer comparisons.
Each run writes review.md, summary.json, metrics.csv and preview sheets. Source files and
editor projects are untouched. Choose a fresh output path for a retry.

The text result and structuredContent contain the same JSON. Technical checks report native
frame rates and counts. Visual scores and frame indices use the reference clock with nearest
frame sampling. Differences between source file specs can fail technical_pass even if the
images match. Inspect visual_gate_pass separately. A completed audit can report a failed cut.
motionReview identifies shots overlapping flagged beats, including beats spanning a cut.
visualFlaggedShots contains image-based warnings. Each list returns up to 25 shots per video.
The full JSON report includes all flags. Check worst_motion_misses and worst_frames before
editing. Measurements use 320 × 180 thumbnails and cannot establish subject identity or pose.

Run python tools/verify-motion-mcp.py from Windows/ for a synthetic stdio test, or append
--benchmark to use the local 27-second reference and both historical candidates.


## Motion scene

`editor_motion_scene` reads a saved absolute `projectPath` without opening the editor.
For the live document, omit the path and pass `appPid`. The editor returns its token and
revision and rejects a result if the document changed during inspection. No frame dumps
or project writes occur. Use a short range on large live projects.

```json
{"projectPath":"C:/work/Mixed.comp","start":0,"end":30,"jumpPixels":40}
```

The existing .comp layer ID is the common identity. The response includes a bottom-to-top
`tracks` list with a node for every layer and folder, including static artwork.
`hasTimelineTrack` distinguishes authored tracks from implied full-length spans.
`parentID`, `order`, `transform`, `maskSourceID`, `hasMask`, `attachment`, `channels`,
`media`, and `assetID` describe the graph and base placement. Optional fields are omitted.
The clock uses integer frames in [start,end), defaulting to one frame, up to 120 frames.
Use overlapping windows of two extra frames when checking long shots for velocity changes.

Use the same layer UUID for timeline clip, shift and keyframe edits. Bind a puppet via
`editor_puppet`, submit a baked cloth or procedural grid via `editor_timeline` operation
`clothMesh`, or import a rendered or generated clip via `editor_media`. Cloth and custom
grids share backend `mesh` because their native data is identical. A rendered video is
editable as a clip, without reconstructing the generating model's internals. Recheck after
edits and use `editor_export_video_hq` for saved projects. Video textures are decoded at
the host frame before transform sampling. Audio muxing uses the export tool's audioPath.

Native pin attachments are checked automatically. To check an intended alignment without
adding a binding, include `links` with up to 64 objects containing `child`, `target` UUIDs,
`anchor` and `targetAnchor` normalized [x,y] pairs, and optional `tolerance` in pixels
(default 2). Raster points use placed bounds. Mesh points use source pixel centers and
barycentric interpolation inside the posed source triangle. Outside points are reported.

`findings` combines consecutive hits into inclusive `frame` through `lastFrame` intervals.
`value` is the peak within that interval. `occluded` estimates at least 90% alpha coverage
by higher layers and gives a likely blocker in `other`. `noCoverage` can also mean that a
small object fell between samples. Clipping, blend modes, web posters and effects can affect
the estimate. `anchorDrift`, `anchorTargetHidden`, `anchorMissing`, `anchorOutsideMesh`
and `positionOverridden` describe anchor issues. `motionJump` and `velocityChange` check
placed corners or mesh vertices on consecutive visible frames against `jumpPixels`
(default 8% of canvas diagonal, minimum 8 px). They do not measure motion inside video
pixels. Use shot_coach for optical flow. Review intentional cuts and occlusions visually.
The report caps intervals at 512 and counts omitted hits in `omitted`.

## Reference feedback

`editor_reference_feedback` runs offline with Python, NumPy and OpenCV on PATH.
Pass absolute local paths to two constant-rate clips of equal resolution, fps and
decoded length (1–120 frames). Omit `appPid`. No upload, frame dumps or edits.
Only `reference` and `candidate` are required. For example

```json
{
  "reference": "C:/shots/reference.mp4",
  "candidate": "C:/shots/render.mp4",
  "projectPath": "C:/shots/shot.comp",
  "subjectLayer": "Actor",
  "windows": [
    {"start": 12, "end": 20, "anchor": [490,195,290,245],
     "regions": {"Fabric": [865,483,200,132]}}
  ]
}
```

* Inspect `worstFrames` separately for color MAE (0–255), unmatched edge fraction
  (0–1, one analysis pixel tolerance) and absolute error in successive-frame change.
  Color and edges use a preview up to 384 px on its long side. Compare `meanAbsolute`
  on successive exports with the same settings. These measures do not rate aesthetics.
* Frame indices start at zero. Each clip's `dominantMotion[i]` estimates translation
  of the canvas center in pixels, zoom ratio and clockwise degrees from i−1 to i.
  A moving foreground may dominate. Null means unavailable. Fast effects can trigger
  `cutCandidates`. Review the image before treating a candidate as a cut.
* `corrections[i]` gives reference minus candidate center `delta` (right/down),
  upper-region `topRGBDelta`, horizontal outline changes in thirds (`bandDelta`)
  and scale about the measured candidate pivot. Positive `changeError` means excess
  change. Check identity and skip automatic changes on `reviewOnly` or missing values.
  Use normalized `focus`, `threshold` (default 90) and `light` for contrasting subjects.
  See [shot coach](../tools/shot_coach.md) for transform math and flow thresholds.
* With a matching saved project, `differenceCoverage` ranks up to four visible
  artwork layers by their share of sampled absolute color error across a 48×27 grid
  on the top three frames per metric. Alpha, opacity and masks affect the estimate.
  Missing artwork, adjustment layers and blending can put error on the background.
  The caller must supply the actual render of this project.
* `localChangePeaks` always checks an 8×5 grid, even without windows. For each
  non-cut transition it reports the tile with the largest discrepancy in mean
  absolute RGB change (minimum 2/255), ranked by magnitude. Use its pixel box
  to investigate holds, effects or movement. It includes camera and lighting
  changes. Use anchored flow below for relative displacement in pixels.
* Optional `subjectLayer` requires a project. If a project is supplied, region
  names and subject must match unique visible layer names. `layers` lists IDs,
  channels and half-open spans. Up to four inclusive windows accept up to eight
  fixed pixel boxes [x,y,width,height] each, minimum 8×8. Choose a textured rigid
  anchor. Split windows at cuts. `localMotion` starts at start+1 and compares
  residual motion after anchor compensation. Check `validPairs` and `cutCandidatesInside`.

The external agent decides which keys or source code to edit, exports a separate
candidate and repeats the call. This tool never overwrites the project or clips.

## Live layer constraints

Use `editor_timeline` with the latest documentToken and revision. For a two-point
binding, supply these additional arguments with actual UUIDs from editor_state.

```json
{
  "operation": "constrain", "layerId": "<cloth UUID>", "targetLayerId": "<body UUID>",
  "anchor": [0.40, 0.065], "targetAnchor": [0.42, 0.16],
  "secondAnchor": [0.56, 0.058], "secondTargetAnchor": [0.58, 0.15]
}
```

Omit both second points for translation only. Replace targetLayerId with
`"canvas": true` to pin to stationary canvas points. Coordinates are normalized
in the original artwork. Choose points inside the mesh. Use `unconstrain`
with layerId to restore the stored keys. Both operations also work in editor_batch.
The saved track uses `constraint.targetLayerID`. The read-only `editor_motion_scene`
reports saved constraints and automatically checks their anchors at 0.1 px
tolerance. Hidden targets are flagged even though their pose remains available.
See the [v27 contract](../../docs/project-format.md#version-27-windows-layer-constraints)
for limits. Python and externally rendered media participate as imported layers.

For external Python or Blender scripts, pass an optional probes array to
`editor_motion_scene` with up to 16 entries of the form
`{"layerID":"<UUID>","anchor":[0.4,0.1]}`. The returned `samples` are ordered
by frame then zero-based probe index. Each visible sample has `position: [x,y]`
in canvas pixels (top-left origin, positive y down). Missing position means
hidden, inactive or outside the mesh. These are 2D points. The consuming script
owns conversion to its own units and camera coordinates.

## Python motion references and offline composition

Build the Windows MCP server and restart the client connection to discover the new tools.
`list_motion_looks` accepts an optional whitespace-separated `query` (all terms must match
the id, title or tags) and `previews: true` for one four-phase JPEG per match in result order.
It returns absolute source and preview paths, suggested colors, typeface and placement notes.
Listing never runs the sources. The local Python equivalent is
`python tools/python-layer/vetra_looks.py metal`, optionally with `--catalog <catalog.json>`.
Custom catalogs use the same structure as [the built-in catalog](../tools/python-layer/looks/catalog.json).

`compose_scene` creates a new absolute local `.comp` directory. Use a writable project folder.
It accepts width, height, fps, frames, optional six-digit RGB background and 1–64 layers
in bottom-to-top order above the background. Each layer needs a name and exactly one of
`text` (new editor_text fields), `png` (absolute file), `video` (absolute local MP4 path) or `bundle` (absolute rendered Python
bundle directory). Optional center and size are pixel pairs. Clips use global [start, end)
frames. Keys use global frame, values such as positionX or scaleY, and optional interpolation.
The server consumes cached pixels and never evaluates Python. Use `editor_motion_scene` with
the new projectPath to inspect tracks, then `editor_export_video_hq` to render.

### Reproduce the six-second example

From Windows with a Debug MCP build, Python with numpy, opencv-python and Pillow,
FFmpeg, Arial Black and Barlow Condensed Black installed, run the following. Supply a
six-second 120 BPM WAV and a fresh output directory.

```powershell
dotnet build tools/Compositor.Mcp
python tools/python-layer/pulse_example.py music.wav artifacts/my-pulse --date 09.18
python -m unittest discover -s tools/python-layer -p 'test_vetra*.py'
```

[The example](../tools/python-layer/pulse_example.py) uses a 576-square animation layer,
animated placement and native text. The date argument supplies both title cards. Inside
the editor the two text layers are independent. Audio is muxed at export and stays external
to the project. Keep the WAV for re-export. The local Scene client executes trusted sources
with normal Python privileges. Review code before rendering. The raw Python layer budget is
256 MiB per project, calculated as the sum of width × height × frame count × 4 bytes.
Temporary bundles are released after saving. The project embeds the cached frames.

### Sample native type for Python effects

The [glyph helper](../tools/python-layer/vetra_glyphs.py) uses the existing Windows
`compose_scene` tool to measure only the native text layers of a Scene. Install Pillow
and NumPy in the local authoring environment. Use a writable current directory or pass
`workdir=...` for the temporary project. The call does not render any Python layers.

```python
from vetra_glyphs import text_masks, glyph_points

# After adding the text layers, before scene.save(...)
masks = text_masks(scene)
edge_xy = glyph_points(masks["Date"], 8000, seed=1)
fill_xy = glyph_points(masks["Date"], 8000, seed=2, edge=False)
```

Each unique text layer name maps to a full-canvas Pillow L image at its base center
and display size. Animation keys and clip timing are ignored. Points are float32
canvas pixel centers in (x, y) order. Scale by the animation resolution divided by
the canvas resolution for a lower resolution full-frame layer. Sampling uses an
alpha threshold of 128 and includes inner edges. Samples repeat if the requested
count exceeds the available pixels. Empty masks cannot be sampled.

Rerun the authoring script after editing text or placement to regenerate particle
targets and the cached Python effect. Changing a native text layer inside an existing
project does not automatically invalidate the baked particles.

### Embed a rendered video from an external tool

The Windows Python client supports `scene.video("Product", path, start=0, end=360)`.
This adds a native media track using the existing project media format. Pass an absolute
local MP4 path as the `video` field when using `compose_scene` directly. The server needs
FFmpeg and FFprobe in MediaTools, ~/.vcut/bin, PATH or the FRAMESTAGE_FFMPEG and
FRAMESTAGE_FFPROBE environment variables. The original file is copied into the project.
Each clip plays from source time zero. Start is inclusive and end is exclusive in timeline
frames. Omit end to use the source duration rounded down to whole timeline frames.
Use an explicit end to trim the tail. For shots rendered into a single file, pass
`cuts=[48,108,128]` to `Scene.video` or the MCP layer. Each global cut frame starts a
new editable clip sharing the same embedded file. Cuts must increase strictly inside
the clip. The 64-layer budget includes all split clips. The receipt lists each
resulting layer and its interval.
For a silent Blender render, pass a WAV to `Scene.export` and retain that WAV for re-export.
The external Blender scene remains separate from the project.
