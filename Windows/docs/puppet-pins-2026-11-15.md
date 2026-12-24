# Free puppet pins and animation

Development implementation, November 15. The primary source-authoring workflow is now
**Layer > Puppet Pins and Animation / 图层 > 人偶控制点与动画**. The existing three recorded/procedural
motions remain available under **Character Motion Presets / 人物动作预设**.

## Workflow and scope

Select a raster artwork layer in Image & Design, or enter a clip's **Edit source content** view.
Click visible source pixels to create independently named pins. Pins can control position, keep
a source point fixed, or control position/rotation/uniform scale. There is no COCO-17 requirement.
Adding, removing or moving source binding points requires **Bind mesh** again. This runs once on
the optional local backend and uses the artwork's alpha contours and holes.

After binding, seek a local frame and drag a pin to create/update its pose key. Numeric source X/Y,
rotation and scale use the same keys. The current pin's key picker jumps to a key; keys can be
deleted. Choose linear, ease-in/out or hold interpolation. Playback can loop or hold the final
pose. Source pin setup and animation time are separate, avoiding accidental rebinding during
pose edits. Applying publishes one document Undo step; Cancel discards the dialog draft.

The preview has anchored wheel zoom, zoom buttons and middle-button/Space-drag panning.
**Focus selected pin / 聚焦选中点** centers and enlarges the selected control;
**Fit / 适合窗口** restores the complete source. Pins retain fixed screen-size hit targets.
These are dialog-local view settings: they do not alter pins, keys, history or saved projects.

The editor exposes at most 32 controls and 600 local frames. Advanced pins use linear blend
skinning with bounded biharmonic weights. Fixed points constrain points, not complete rigid
regions. This is not a complete AE Puppet implementation: stiffness regions, overlap depth,
general hierarchical rigs, drawn motion recording and a tangent/graph editor remain outside this stage. Existing
layer masks remain compositor masks; this stage does not deform their own geometry.

Video & Motion keeps a clip inspector and clip timeline. Pin authoring stays inside source
editing. Saved pins/keys and native rendering share the existing project, history and exports.
The source raster is preserved; applying pin animation does not flatten neighboring artwork.

## Performance and persistence

Native document playback retains posed pixels beyond the original raster rectangle. Overflow
expands the derived frame and adjusts its placement, including rotation and flips; it does not
resize the source asset or alter keys. Existing unwarped masks retain their prior placement.

The binding adapter can request a density target of 4,500 vertices from a compatible local
Puppet Lab backend. Its Triangle area constraint scales with actual silhouette coverage as
well as image dimensions, so solid materials do not automatically exceed the native budget.
Contours, holes and source handles are retained. The hard 8,192-vertex/33,333-face limits still
apply; older backends retain their existing meshing behavior and budget checks. Four Python
binding tests cover dense material, exact handle weights, invalid pins and disconnected regions.

Optional **Skeleton assistance / 骨骼辅助** now connects three existing source pins as a two-bone
chain, or builds a new unbound draft from local person detection. Detection uses the most complete
visible candidate; low-confidence/off-alpha joints are omitted. Inspect and correct the draft.
It rebuilds the dialog's unbound pins/keys; Cancel preserves the committed document. Transparent
character artwork is expected: this workflow does not automatically extract a person from a photo.

Root and tip keys drive native analytic IK. The intermediate elbow/knee follows automatically;
both source bone lengths are preserved at each local integer pose, with a saved bend direction.
Targets outside the reach range clamp without stretching. A fixed tip can stay planted while a
movable root changes position. Intermediate joints cannot carry independent motion keys; correct
their source locations through **Edit binding pins**. Chains can be disconnected and their bend
direction reversed. The overlay reuses its line objects and shares one sampled pose per redraw.

Bone constraints save as **v20**; ordinary free pins remain **v19**. Up to ten independent chains
are allowed; roots cannot be driven by another chain, and driven points cannot be shared. This
does not add general skeleton hierarchies, 3D rotation, rigid bone-core weights or anatomical angle
limits. Existing bounded-biharmonic point weights still deform the artwork, and the existing
no-fold geometry validation still refuses invalid motion. Between local integer meshes, native
playback retains v19's linear vertex interpolation rather than an exact continuous IK curve.

The binding adapter calls the existing contour/Triangle module and libigl bounded biharmonic
weights. Preparation does not use the optional detection or segmentation models. Playback and
drag previews evaluate saved weights natively; they do not start Python per frame. Preview samples
the original texture into the visible viewport, capped at 1024 pixels on the longest edge with
display-density scaling. It does not deform a full-resolution image before cropping. One worker
coalesces pending poses/views; zoom and pan immediately transform the last completed frame while
new detail is rendered. Static, unbound and animated previews share pixel-center conventions.
Marker controls, key-list items and bitmap buffers are reused. Final export keeps its original
full-resolution rendering path.

Version 19 stores `mesh.pinAnimation` in the existing bounded manifest. It contains source
controls, editable local-frame keys and binary weights; it does not store rendered frame images.
Every integer local pose and each intervening linear mesh interval must keep signed triangle
area at least 0.2 of rest. A failed motion is refused; this workflow does not silently reduce
the authored control movement. See [the format contract](../../docs/project-format.md).

## Attach separate artwork

Right-click a head or prop track and choose **Bind to Puppet Pin… / 绑定到人偶控制点…**.
Choose the puppet and its control pin, then click the artwork where it should connect.
The connection follows the posed pin while the attached layer keeps separate rotation, scale
and opacity controls. Existing X/Y keys are kept and resume after **Remove Pin Attachment**.
The constraint places the anchor before compositing. Turning a head around its neck or moving a
prop with a wrist works with one connection. Material overlap, occlusion and highlights still
come from the artwork and layer order.

The attachment uses v22 and requires a target with a free puppet mesh. Use
[`editor_timeline`](mcp.md) with `attachPin` or `detachPin` for agent authoring.

## MCP

`editor_puppet` retains `detect/create/update` for legacy presets and adds:

- `bind`: selected raster `layerId`, `pins:[{name,x,y,kind}]`, optional `durationFrames`,
  `framesPerSecond`, `loop`. Returns stable pin IDs in the resulting editor state.
- `keyframe`: `layerId`, `pinId`, local `frame`, optional `x/y/rotation/scale/interpolation`.
  Source positions are in the image's pixel grid, independent of document layer placement.
- `deleteKeyframe`: `layerId`, `pinId`, local `frame`.
- `pinSettings`: local duration, FPS and loop behavior; keys are not silently dropped.
- `skeleton`: detect a local person and bind the suggested pins/chains in one Undo. Inspect the
  result; source correction is also available through the editor's setup controls.
- `bones`: replace an existing pin mesh's constraints with `chains:[{name,root,joint,tip,bendSide}]`.
  References are exact pin UUIDs or unique names; omit bendSide to use the source bend. An empty
  array removes constraints. `bind` also accepts this array. Middle joints cannot be keyed.

`bind` and `skeleton` accept `meshDensity` with `standard` (default) or `coarse`. Coarse
binding reduces interior mesh density while preserving the requested handle coordinates and
silhouette constraints. Use it when a shot is close to the project manifest limit. If the
finished mesh exceeds the budget, the tool reports the remaining space, the proposed size
change and the mesh size in bytes. The rejected edit leaves the project and Undo intact.

All operations retain documentToken/revision guards and one Undo per publication. Ordinary
timeline clip/transform keys remain independent of internal pin keys. State returns pins and
their small key lists, not the potentially large weight matrix.

## Preview navigation verification, November 15

The local development evidence is under `Windows/artifacts/puppet-preview-20261115/`.
The Debug App build passed with zero warnings/errors; focused Core tests passed 53 cases and
CanvasViewport tests passed eight, including the unchanged main-canvas inset behavior.
The new preview tests check original-pixel sampling, native crop parity, rest/animated pixel
centers, non-square placement, transparent offscreen output and source preservation.

The skeleton native probe passed seven groups and the free-pin variant passed six, including
anchored zoom, pan roundtrips, focus, Fit, displayed previews, byte-identical recipes after
navigation, one-step Undo and saved/reopened native pixel parity. The 1011 × 255 skeleton
preview measured 5.29–19.62 ms (median 9.67 ms, 11 samples), including worker scheduling,
rasterization, color conversion and UI bitmap publication. This excludes display scanout and
is one fixture, not a universal frame-rate guarantee. The existing timeline probe passed 14 groups.

Mouse acceptance selected a wrist, focused it, zoomed from 57% to 82% around the wrist, sought
local frame 36 and dragged it with visible following elbow/deformation. Fit restored 14% while
retaining the draft pose; Cancel kept the committed timeline byte-identical and the document
clean. See `ui/acceptance.json`. The user's pre-existing unsaved editor was kept running.

## Skeleton verification, November 15

The skeleton follow-up evidence is under `Windows/artifacts/puppet-skeleton-20261115/`.
The Debug App and MCP build passed with zero warnings/errors, and stdio discovery passed with
42 tools including the new `skeleton`/`bones` operations. The focused Core run passed 49 tests,
including six two-bone target cases and three skeleton sampling/validation/persistence tests.
Existing test-analyzer warnings in unrelated tests were retained.

`native-2` passed six probe groups: real Layer-menu invocation, local person detection, manual
source-joint correction, binding, displayed IK pose, exact source bone lengths, one-step history,
v20 saved/reopened pixel parity, MCP tip keys and clip/source separation. On the same final App
bytes, `final-puppet-pins` passed five groups, `final-timeline` 14 and `final-workspace-modes` seven.

A separate source-built MCP session exercised automatic detection/binding, Undo/Redo, explicit
root/joint/tip references, removing constraints/Undo, tip keys, rejection of independently keyed
middle joints without a history change, save, native image preview and fresh-process reopen.
See `live/mcp-live.json`. The combined automatic detection/binding call took about 5.8 seconds
on this fixture; the first native binding portion took about 2.5 seconds. Native mesh evaluation
samples were 0.35–0.63 ms, excluding rasterization and presentation.

The final mouse acceptance used a separate clean process (`final-ui-2/acceptance.json`): select
frame 36, drag the left wrist, observe deformation and the following elbow, verify that dragging
the elbow retains IK ownership, then Cancel and compare saved pin keys exactly. Native playback
advanced and paused without dirtying the document. The pre-existing editor had unsaved user
changes and was left running. This remains a local development checkout, not a full-suite or
clean-machine release certification.

## Free-pin verification before skeleton integration, November 15

Evidence is local under `Windows/artifacts/puppet-pins-20261115/`; this is a dirty development
checkout, not a published release or a clean-commit certification.

- Final Debug and Release App builds: zero warnings/errors. MCP build and source-built stdio
  discovery passed with 42 tools.
- Focused Core tests: 40 passed, including five new free-pin tests; Python binding tests: three
  passed; shortcut label tests: 12 passed. An earlier full Core run encountered the watcher retry
  timing test and was interrupted. That watcher test passed when rerun alone. No full-suite
  green result is claimed for this change.
- `native-4`: five native probe groups passed, including opening the real Layer menu and invoking
  its pin command, eight-pin binding, displayed pose preview, one-step Undo/Redo, saved/reopened
  pixel equality, MCP key/Undo and source/clip separation.
- On those final Debug bytes, `final-preset` passed five groups, `final-timeline` 14,
  `final-workspace-modes` seven and `final-media` 11. Existing gesture/greeting/jump presets,
  timeline behavior and media editing remained usable in these fixtures.
- A separate source-built stdio session exercised bind/Undo/Redo, advanced position/rotation/scale
  keys, key deletion/Undo, timing/Undo and save. A fresh Release process reopened the saved pins
  and keys exactly and returned a native MCP image (`live/mcp-live.json`).
- The final Release window was also operated with the mouse: Layer menu, free-pin dialog, seek
  to frame 36, drag the advanced hand control, visible deformation, play through frame 119 and
  hold, then Cancel. Saved keys and clean state were unchanged. A further MCP key/Undo on that
  process passed (`final-ui/acceptance.json`).

The orange-shirt fixture has 6,071 vertices and 11,309 triangles. The final native run bound it
in about 4.8 seconds and sampled native pin evaluation at 0.26–0.29 ms. These are mesh evaluation
measurements, not complete rasterization/presentation frame times or a universal latency guarantee.
The initial solve still needs the optional local backend; saved playback does not.

Acceptance found and fixed two issues: typed integer JSON values in an internal MCP request,
and a native WinUI fail-fast while formatting unnamed OEM shortcut keys (`Ctrl+]`/`Ctrl+[`)
when the Layer menu opens. Menus now use the editor's existing chord labels, refreshed with
rebinding/default restoration. Earlier failed probe reports and symbolized crash logs are
retained; the final probe opens the menu rather than calling the pin handler directly.

## Acknowledgements & Credits

- Native two-bone IK: [Ryan Juckett, Analytic Two-Bone IK in 2D](https://www.ryanjuckett.com/analytic-two-bone-ik-in-2d/),
  Copyright 2008–2009 Ryan Juckett, zlib-style license. The C# world-space adaptation follows the
  existing Puppet Lab implementation and retains the [license](../third-party/RyanJuckett-IK-LICENSE.txt).

- [libigl bounded biharmonic weights](https://github.com/libigl/libigl/blob/main/include/igl/bbw.h),
  Alec Jacobson and contributors, MPL-2.0. Native evaluation follows the matrix skinning model
  in [tutorial 403](https://github.com/libigl/libigl/blob/main/tutorial/403_BoundedBiharmonicWeights/main.cpp).
- The existing Puppet Lab alpha contour/hole/Triangle adapter is called rather than duplicated;
  its OpenCV, SciPy and Triangle license/provenance requirements still apply.

When an MCP motion edit would fold or over-compress the mesh, the error reports the first rejected local frame interval, triangle index, source-pixel center and minimum area ratio.
