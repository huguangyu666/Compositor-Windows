# Compositor project format, versions 1–27

A `.comp` file is a macOS document package containing `manifest.json` and an `images/` directory of `<layer UUID>.png` assets.

The manifest identifies `com.compositor.project` and the sRGB working space. New static projects use version `11`; Windows transform animation uses `12`, mesh animation `13`, managed video/audio `14`, detached audio `15`, web scenes `16`, creative effects `17`, editable character puppets `18`, free puppet pins `19`, pin bone chains `20`, element motion effects `21`, puppet pin attachments `22`, extended creative effects + 2D SDF shadow morph `23`, the Wave 2 manga/AMV effects `24`, the Wave 3 manga/glitch effects `25`, the complex particle system `26`, and layer constraints `27`. Windows reads versions `1`–`27`. The current macOS implementation reads `1`–`11` and rejects newer versions before replacing the live document. It stores document UUID, pixel dimensions, active layer UUID, and layers in bottom-to-top order. Each layer stores its UUID, name, visibility, transform (origin, size, clockwise rotation, flips, sampling), and optional image filename. Blank layers have no image asset.

Embedded PNGs preserve source pixels and transparency; transforms remain separate. Projects survive moving or deleting imported source photos. Saving uses a coordinated atomic package replacement. Unsupported versions, invalid metadata, missing assets, unsafe paths, and oversized data are rejected before replacing the live document.

## Version 27 (Windows layer constraints)

A timeline track can store a single optional `constraint` object. Its required
`anchor` and `targetAnchor` are normalized [x,y] artwork coordinates from 0 to 1.
The optional `targetLayerID` identifies another image layer. Omission fixes the
target in normalized canvas space. Optional `secondAnchor` and `secondTargetAnchor`
must occur together and must differ from the corresponding first points.

One pair translates the child. Two pairs also solve clockwise rotation and
uniform scale from the base aspect ratio. Position keys stay stored. Two-point
placement also supersedes scale and rotation keys. Mesh anchors interpolate
posed triangles at normalized coordinates times (width−1,height−1), then use
pixel centers. Layer flips apply before placement. The target clock clamps
to its clip. Opacity and visibility remain independent. Degenerate posed
segments fall back to the first attachment. Native size limits apply.

Both layers require image assets. Pin attachments, pitch/yaw keys, audio-only
tracks and morphs on either endpoint are incompatible. Chains must be acyclic
with at most 16 layer edges. Constraint creation upgrades the Windows document
to v27. Windows v26 and earlier and macOS v11 reject these packages. No change
to static projects or the macOS supported version range.

## Version 26 (Windows Complex Particle System)

Adds the `ParticleSystem` creative effect layer kind with `effectAmount` timeline animation. The optional `particleSystemSettings` block is `strength` (0–100, 85; the effect's animated amount), `preset` (0–5, 0: `Sparks`, 1: `Snow`, 2: `EnergyOrbs`, 3: `ComicStars`, 4: `RainStreaks`, 5: `Embers`), `count` (10–600 particles, 160), `emitterX` and `emitterY` (0–1 of the canvas, .5 and .75), `spreadX` and `spreadY` (0–1, .45 and .25), `speed` (0–1200 document pixels per second, 260), `directionDeg` (-180–180, -90), `coneDeg` (0–360, 65), `gravity` (-800–800 pixels per second squared, 180), `turbulence` (0–200, 45), `size` (2–64 document pixels, 12), `lifeSeconds` (.2–8, 2.2), `glow` (0–1, .65), `additive` (true), `colorStart` (1.0, .86, .42), `colorEnd` (.92, .08, .14) and `seed` (unsigned 32-bit, 0). Present values must be finite and within their ranges.

Every particle's birth phase, launch velocity, gravity and sinusoidal turbulence come from a per-particle hash and are evaluated in closed form at the effect time, so no simulation state is saved: scrubbing back to the same time renders bit-identical pixels while another time shows the particles moved. Each particle only touches the pixels inside its own tight bounding box, so the cost grows as the particle count times the covered area rather than with the frame. The palette runs from `colorStart` to `colorEnd` over each life with a smooth fade in and out; `additive` screens the emission and its absence alpha-blends it; both stay premultiplied RGBA8. The preset picks the silhouette (soft glowing orb, crisp six-arm flake, five-point comic star, velocity-aligned streak) and the motion character, while strength, count, emitter placement, launch geometry, size, life, glow and the palette remain the layer's own values.

Older projects retain their lower version; adding this kind or its settings upgrades the Windows manifest to v26, and Undo can restore the prior version. Current macOS readers and earlier Windows builds reject v26.

## Version 25 (Windows Wave 3 Manga & Glitch Effects)

Adds four GPU/CPU creative effect layer kinds (`InkOutline`, `FilmBurn`, `PixelSort`, `SplitScreen`) with `effectAmount` timeline animation. Optional settings blocks are `inkOutlineSettings` (`thickness` 0–40 document pixels (6), `softness` 0–1 (.15), `color`, `outerOnly` true by default), `filmBurnSettings` (`strength` 0–100 (75), `progress` 0–100 (50), `colorA`, `colorB`, `seed` unsigned 32-bit (0)), `pixelSortSettings` (`strength` 0–100 (65), `threshold` 0–1 (.45), `maxLength` 4–240 (64), `vertical`, `reverse`), and `splitScreenSettings` (`thickness` 0–40 (10), `panels` 2 or 3 (2), `angleDeg` -45–45 (-12), `offset` -.4–.4 (0), `dividerColor`, `accentColor`). Present values must be finite and within their ranges.

`InkOutline` grows a sticker band outward from the alpha silhouette and, on a fully opaque frame, inks an inset panel edge instead, so transparency gains an outer outline while an opaque frame keeps its edge. `FilmBurn` screens seeded multi-frequency noise and a drifting hot front over the frame. `PixelSort` counting-sorts each bright span of at most `maxLength` pixels along every row or column and mixes the sorted spans back at `strength`, optionally in reverse order. `SplitScreen` paints slanted divider bars at the center (two panels) or thirds (three panels), each with a crisp accent hairline. All four stay premultiplied RGBA8 and deterministic, and `effectAmount` keys (0–100) drive the effect's own thickness/strength within the documented range.

Older projects retain their lower version; adding these kinds or settings upgrades the Windows manifest to v25, and Undo can restore the prior version. Current macOS readers and earlier Windows builds reject v25.

## Version 24 (Windows Wave 2 Manga & AMV Effects)

Adds four GPU/CPU creative effect layer kinds (`SpeedLines`, `Halftone`, `VhsCrt`, `RadialZoomBlur`) with `effectAmount` timeline animation (`0–100`). Older projects retain their lower version; adding these kinds upgrades the Windows manifest to v24.

## Version 23 — Extended Creative Effects & 2D SDF Shadow Morph (Windows)

Adds six GPU/CPU creative effect layer kinds (`GlitchSlash`, `MangaShutter`, `RadialErupt`, `CrossFlash`, `ClothWave`, `ComicFrame`) with `effectAmount` timeline animation (`0–100`), plus `motionEffects.morph` (`targetLayerID`, `startFrame`, `endFrame`, `feather`, `silhouetteOnly`, RGB tint, `interpolation`, `holdSteps`) for real-time Signed Distance Field silhouette-to-silhouette morphing between two drawable layers inside the union bounds. Older projects retain their lower version; adding these fields upgrades the Windows manifest to v23.

## Version 22 — Puppet pin attachments (Windows)

An animation track can include `pinAttachment` with `targetLayerID`, `targetPinID` and
`anchor: [x, y]`. The anchor is a point in the attached layer's unflipped artwork rectangle,
normalized from 0 to 1 along each axis. The target is a free pin on another layer's mesh.
Drawable layers without a mesh or a media clip can be attached. Missing targets, missing pins,
self links and anchors outside the unit rectangle are invalid.

Animation evaluation places the child's anchor on the rendered target vertex, using the same
mesh interpolation, clip time and flips as the target. The target holds its first or last visible
pose outside its clip. The child retains its own clip, scale, rotation and opacity. Its position
keys resume on detach. Linked masks travel with the child. Deleting the target or rebinding it
without the original pin removes the link as part of that edit. A copied rig remaps links between
the copied layers.

Adding an attachment upgrades the project to v22. Projects without attachments retain their
existing version. Earlier Windows and current macOS readers reject v22.

## Version 21: element motion effects (Windows)

A timeline track may have `motionEffects` containing optional `shake` and `trail` objects.
Each has `enabled` (default true). Both can be combined without replacing source pixels,
transform keys, masks or puppet recipes. The current macOS app remains at versions 1–11
and rejects this Windows extension before replacing its document.

`shake`: `amplitudeX`/`amplitudeY` are document pixels (0–500, default 4), `frequency` is
0.1–60 Hz (default 8), `rotation` is 0–45 clockwise-degree amplitude (default 0), `scale`
is a fractional amplitude 0–0.5 (default 0), `frameStep` is 1–12 timeline frames (default 1),
and `seed` is uint32 (default 0). Evaluation uses deterministic smooth value noise sampled
at the held local frame, independently for horizontal, vertical, rotation and scale channels.
Only the track's element moves; the document camera is unaffected.

`trail`: `durationFrames` is 0.125–240 timeline frames (default 12), `samples` is 1–32
(default 12), `decay` is greater than zero through one (default 0.75), `opacity` is 0–1
(default 0.5), `taper` is 0–1 (default 0), and `blend` is `normal` or `add` (default `normal`).
Behind the current element, sample i uses its authored transform plus shake at
`frame - durationFrames * i / samples`; samples before the clip in point are omitted.
Opacity is the sampled layer opacity times `opacity * decay^i`; scale tapers toward the oldest
sample. Stationary samples identical to the current pose are omitted. Echoes use the CURRENT
source texture, including the current decoded video/web/puppet frame: this is a transform trail,
not a cache of historical video or deformation frames. Derived IDs, textures and layers are
render-only; they are never stored in the manifest or project images folder.

Creating a motion effect upgrades the Windows manifest to 21 in the same Undo step.
Deleting one effect retains the other. New static projects still start at version 11.

## Version 12: layer animation (Windows)

An optional top-level `timeline` object stores required integer `durationFrames` (1–216000),
required integer `framesPerSecond` (1–120), optional `loop` (default true), and `tracks` (default
empty). Each track has required `layerID`, inclusive `inFrame` and exclusive `outFrame` inside
the duration. A layer without a track is visible for the whole duration. A track never overrides
the layer's own hidden flag or inherited visibility.

Tracks have optional arrays `positionX`, `positionY`, `scaleX`, `scaleY`, `rotation` and `opacity`.
Each array contains strictly increasing, unique keys with required integer `frame` and finite
numeric `value`. Frames must be inside the duration. `interpolation` defaults to `linear`; `hold`
and smoothstep `smooth` are also supported. The left key controls its outgoing segment. Values
are held outside the first/last key; an empty channel uses base layer metadata.

Positions are absolute centers in document pixels (±1000000), scales are base-size multipliers
(.001–1000), rotations are absolute clockwise degrees (±1000000, multiple turns allowed), and
opacity is 0–1. Evaluated dimensions are clamped to 1–300000. Folders and adjustments support
opacity and clips only. Linked placed masks follow the evaluated layer; independent masks retain
their placement. Source PNGs and base transforms remain unchanged by playback.

At most one track may reference each existing layer, with at most 40000 keys across the timeline.
Null channels, invalid references, duplicate tracks, unordered keys and invalid values are
rejected. The existing manifest byte limit still applies. Animation metadata participates in Undo
and captured project saves; current frame, playback, panel visibility and zoom are session-only.
Clearing animation from a v12 project does not downgrade its declared version. macOS support for
v12 is not implemented; retaining its v11 reader limit prevents silently discarding animation.

## Limits and earlier versions

Limits: 30,000 pixels per canvas/image/mask side, 200 million pixels per surface, 10,000 layers, 4 MiB manifest, 512 MiB per encoded asset. Images and masks share one document pixel budget: `min(800_000_000, max(200_000_000, physicalMemoryBytes / 16))`. See `DocumentLimits.swift` and `ProjectStore.swift` for validation.

JSON whitespace is insignificant. Windows prefers indented output and uses compact JSON when
indentation alone would exceed the same 4 MiB byte limit.

Undo history and viewport are session-only. Opening fits the canvas, restores selection, and starts with clean history. Future editable features must extend the schema and round-trip tests. PNG export is a flattened derivative and does not mark project edits saved.

Image Size adds optional `resolution` (pixels/inch, 1–9600). Older manifests without it default to 72. This additive field retains version 1 compatibility. Both PNG and JPEG exports include document resolution metadata. Resampling stores the new layer pixels and bounds; undo retains the prior sources only during the current session.

Version 2 adds optional `parentID` and `isGroup` on layer records. A group has no image file. Root nodes have no parent; children refer to an existing group. Array order defines bottom-to-top sibling order; renderers traverse each group as a contiguous subtree. Visibility is inherited without changing child flags. Cycles, missing/non-group parents, image-bearing groups, and nesting beyond 64 ancestor levels are rejected. Group ancestors permit room for leaf nodes at the deepest level. Group metadata survives image/canvas resizing and cropping. Older app builds reject version 2 rather than misrender grouped documents. Collapse state is not serialized.

Version 3 adds optional per-layer `opacity` (finite 0–1) and `blendMode` (Normal, Multiply, Screen, Overlay, Darken, Lighten, Difference, Color Dodge, Color Burn). Missing fields default to full opacity and Normal. Group records required those defaults until version 8, which lets a folder carry its own opacity; a folder's opacity multiplies into every layer inside it, while its blend mode stays Normal because folders are pass-through. Effects are applied during compositing and retained as metadata when resizing sources. Files declaring older versions cannot contain non-default appearance values.

Version 4 adds optional `maskFile` and `maskEnabled` fields to individual layers. Mask filenames must be `<layer UUID>.mask.png` under `images/`; enabled defaults to true when a mask exists. Records without masks omit both fields. Groups cannot carry masks in this version. Files declaring versions 1–3 cannot contain mask metadata.

Masks store 8-bit grayscale coverage without alpha (white reveals, black hides). Their normalized extent matches the image’s local rectangle, so the same layer transform applies to both. A uniform 1×1 mask is valid and avoids allocating full-resolution pixels before painting. Nonuniform mask pixels and a thumbnail are immutable assets shared by history. Image Size resamples them with the image transform; Canvas Size and Crop preserve their pixels. Mask pixels count toward the same document budget as image pixels; masks also obey the per-surface, per-side and per-file limits above. Disabled masks remain embedded and editable but do not affect compositing. Image-versus-mask target selection is session-only and reopens on image pixels.

Version 5 adds optional `maskSourceID`: the UUID of a non-group layer supplying live alpha in document coordinates. It multiplies the target’s alpha alongside its enabled raster mask. Source pixels, transform, opacity, raster mask and upstream live masks contribute coverage; visibility and RGB color do not. Sources remain independent layers. Missing references, self-links, cycles, group endpoints and chains over 256 nodes are rejected. Deletion can bake the live coverage into dependent image pixels (retaining their raster masks) or remove the links, as one undoable operation. Links survive image/canvas resize and crop. Older versions default to no live mask; older app builds reject v5.

UI terminology: these alpha links are clipping masks. Option-click assigns the lower sibling’s base or releases the connection. Multiple clipped layers share one base, show indented above it, and release when moved outside the contiguous stack. The underlying `maskSourceID` representation is unchanged.

Version 6 allows `maskFile` and `maskEnabled` on group records. A folder has no image, so its mask covers the folder's own transform rectangle (the canvas size when the folder was created); Image Size resamples it through that transform, and Canvas Size and Crop preserve its pixels, exactly as for layer masks. Groups are pass-through, so an enabled folder mask multiplies the coverage of every descendant layer, together with that layer's own mask and any enclosing folders' masks; clipping-mask coverage is unaffected. Files declaring versions 1–5 cannot give a group a mask, and older app builds reject v6.

Version 7 adds adjustment layers: a layer record with an optional `adjustment` object and no `imageFile`. Adjustment layers cannot be groups and cannot carry `text`; like any layer they take a transform, opacity, blend mode, raster mask and clipping link, and they affect everything composited below them within their folder. `kind` is one of `Hue/Saturation`, `Levels`, `Curves`, `Exposure`, `Gradient Map`, `Grain`, `Invert`, `Black & White` and `Color Balance` (version 9 adds three more). The record carries the settings of every kind, each optional and defaulting to an identity adjustment: `hue` (±360), `saturation` and `lightness` (±100), `colorize` and `hsvSettings` for Hue/Saturation; `levels` (four channel ranges, RGB then red, green, blue); `curves` (four channel point lists); `exposureSettings`; `gradientMapSettings` (`shadows`, `highlights`, `reversed`); `grainSettings`; `blackWhiteSettings`; `colorBalanceSettings`. Out-of-range or non-finite values are rejected. Files declaring versions 1–6 cannot contain adjustment records, and older app builds reject v7. See `LayerAdjustment.swift` for the exact ranges.

Version 8 lets a folder carry its own `opacity`, which multiplies into every layer inside it; a folder's blend mode stays Normal because folders are pass-through (files declaring 1–7 require folders at full opacity). It also adds an optional top-level `guides` array of alignment guides, each with `id`, `axis` (`horizontal` or `vertical`) and `position` in document pixels (finite, at most 1,000,000 in magnitude). At most 1,000 guides are stored; files declaring 1–7 cannot contain guides. Guides survive Canvas Size and Crop by offsetting with the canvas.

Version 9 adds three adjustment kinds that sample neighboring pixels: `Gaussian Blur` (`blurRadius`, 0.1–250 document pixels), `Motion Blur` (`motionAngle`, −90 to 90 degrees, and `motionDistance`, 1–2000) and `Add Noise` (`noiseAmount`, 0.1–400, `noiseGaussian`, `noiseMonochromatic` and `noiseSeed`, so the pattern is stable between sessions). Files declaring 1–8 cannot contain these kinds; the earlier adjustment kinds remain valid at version 7 and up.

Version 10 lets a text layer color some of its letters differently: optional `colorRuns` in its `text` metadata (see Editable text). Files declaring 1–9 cannot contain it.

Version 11 lets those letters use different faces too: optional `fontRuns` in the same metadata. Files declaring 1–10 cannot contain it. `colorRuns` stays valid from version 10.

### Additive layer fields

Later fields are optional and not gated on the version, so older readers ignore them and keep the pixels or the linked mask as they were:

- `maskPlacement` and `maskLinked`: an unlinked mask (`maskLinked` false; missing means linked) keeps its own transform in `maskPlacement`, a document-space rectangle like the layer transform, and no longer follows the layer when it moves. Both require a `maskFile`.
- `shape`: a layer made with the Shape tool keeps its style (`kind`, `red`/`green`/`blue`, `cornerRadius` in document pixels, and for lines `lineWidth` plus `start` and `end` as fractions of the layer box) so it redraws cleanly when scaled. Its PNG is still an ordinary raster; once anything else changes those pixels the metadata is dropped.

### Editable text

Pixel layer records may include optional `text` metadata: content, PostScript font name, font size in pixels, RGB color, alignment, tracking, line spacing and optional `boxSize` paragraph bounds. Text wraps inside these bounds; changing them reflows the text without scaling the font. The PNG remains the display and export fallback. Older readers ignore this metadata. Transforms, duplication, masks and canvas-size changes preserve it; destructive pixel operations rasterize text and omit the metadata on the next save. Missing fonts use the system font when edited, while the saved PNG preserves the original appearance until then. From version 10, optional `colorRuns` lists letters painted in another color than the text's own `red`/`green`/`blue`: each run has `location` and `length` in UTF-16 units of the content, plus `red`, `green` and `blue` (0–1). From version 11, optional `fontRuns` lists letters set in another face than `fontName`: the same `location` and `length`, plus `fontName`. Runs of either kind are sorted, do not overlap, have a positive length and end within the content; letters outside every run use the text's color or face.

### Version 13: periodic mesh animation (Windows)

A raster timeline track may contain `mesh`: `width`/`height` define the source coordinate grid;
`cycleSeconds` is finite, 0.25–60; `vertices` is a flat xy float array (3–8192 vertices);
`triangles` is a flat index array (a multiple of 3, at most 100,000 indices);
`pinnedVertices` lists 1–8192 fixed indices; `poseCount` is 2–32; `poses` is base64 of
little-endian float32 xy pairs, pose-major, with exactly poseCount × vertices.length × 4 bytes.
Coordinates are finite and at most 1,000,000 in magnitude. Pose zero must match rest coordinates
within 0.001 source pixels; fixed vertices remain within 0.05 pixels of rest. Each triangle must
retain a signed area ratio of at least 0.2 throughout every linear pose interval, including the
periodic last-to-first interval; validators check interior quadratic minima, not only samples.
Degenerate rest faces, invalid indices and non-finite data are refused.

The track applies only to raster layers with an image, not text, groups or adjustments. Its
phase is `(frame - inFrame) / framesPerSecond / cycleSeconds`, modulo one, while ordinary track
transforms still apply. A zero phase returns the original texture exactly. Source image/mask
files keep the existing PNG contract; pose bytes live within the existing 4 MiB manifest budget.
Files declaring v1–12 cannot contain mesh tracks. Current macOS v1–11 readers and prior Windows
v12 readers reject v13 before replacing their document. New static documents remain v11.

### Version 18: editable character puppet recipes (Windows)

A raster mesh track can contain optional `mesh.puppet`: `motion` is `gesture`, `greeting` or
`jump`; `arms` is `left`, `right` or `both`; `speed` is finite and 0.5–2. `joints` is exactly
51 finite float values: COCO-17 source-pixel `[x,y,confidence]` triples. Confidence is 0–1;
nonzero-confidence coordinates must be inside the mesh source dimensions. Selected-arm shoulder,
elbow and wrist confidence must be at least 0.65; jump requires both arms and all hip/knee/ankle
landmarks at that confidence, with `arms=both`.

Only valid v18 puppet meshes may omit stationary `pinnedVertices`; ordinary cloth meshes retain
the v13 fixed-index requirement. All other v13 geometry, exact rest-pose, finite-coordinate,
pose-count, cyclic interpolation-area and manifest-budget rules still apply. The baked poses
define playback; the small recipe enables local re-authoring and is not evaluated by a model at
playback time. Mesh replacement publishes a new instance with independent recipe data.
Earlier Windows readers and current macOS readers reject v18; no macOS writer is added.

### Version 20: puppet pin bone chains (Windows)

`mesh.pinAnimation.boneChains` is an optional array, empty by default. A nonempty array requires
v20. Each of at most ten records has `name` (nonblank, at most 128 characters), `rootID`,
`jointID`, `tipID` (three different existing pin UUIDs), and `bendSide` (-1 or 1). Intermediate
joints cannot be fixed or have independent keys. Driven joint/tip IDs are unique across chains;
roots cannot themselves be driven, preventing cycles and order-dependent solving. Chains may
share an undriven root. Both source bone lengths must be at least .01 pixels.

The root and tip keys define a native analytic two-bone IK pose. Source pin coordinates define
bone lengths; the saved bend side chooses the solution. Unreachable targets are projected to the
nearest allowed reach without stretching either bone. Intermediate joint positions are derived,
never serialized as baked motion keys. A fixed tip can remain planted while its root moves.
The existing advanced rotation/scale keys remain local handle transforms; this is point-driven
mesh skinning, not rigid bone-region skinning or a 3D anatomical model.

As in v19, native integer-frame meshes are linearly interpolated between adjacent local frames;
the no-fold interval validation and loop-seam check are unchanged. Bone lengths are exact at
local integer poses; intervening raster mesh samples approximate the curved IK path. Saved
playback requires no detection model or Python process. Adding a chain upgrades that edit to v20;
ordinary free-pin animation stays v19. Older Windows and current macOS readers reject v20.

### Version 19: free puppet pins and keyframes (Windows)

`mesh.pinAnimation` adds a reusable bounded-biharmonic binding and authored source-pixel controls.
It is mutually exclusive with `mesh.puppet`. It stores `framesPerSecond` (1–120),
`durationFrames` (2–600), `loop`, `pins` (1–32), and `weights` (base64, vertex-major little-endian
float32; exactly vertexCount × pinCount values). Weight rows sum to one within 0.0001, or are all
zero for uncontrolled disconnected artwork. Values are finite and nonnegative. Each pin has a
unique UUID, a name up to 128 characters, a distinct source `vertex`, in-bounds source `x/y`,
`kind` (`position`, `advanced`, `fixed`) and sorted unique-frame `keys` (at most 4096 total).
At each handle vertex the weights interpolate that handle exactly within 0.0001.

Keys contain local `frame`, source-pixel `x/y` (finite ±1,000,000), clockwise `rotation` (±3600°),
`scale` (0.25–4) and outgoing `interpolation` (`linear`, `smooth`, `hold`). Position pins require
zero rotation and unit scale; fixed pins have no keys. Missing keys mean the source pose.
Non-looping animation holds the first/last key outside its key range. Looping wraps local time.
`cycleSeconds` equals durationFrames / framesPerSecond; v19 pin motion permits 1/120–600 seconds.

The mesh retains two identical rest poses and can omit stationary vertex indices. Native playback
evaluates handle transforms using the saved weights at integer local frames, then interpolates
vertices between neighboring local frames. Validation checks all these intervals, including the
loop seam, against the existing minimum signed-area ratio of 0.2. No neural model or Python is
needed to play saved projects. Initial binding uses the optional local libigl backend.
The existing four-MiB manifest limit still applies. Earlier readers reject v19; static documents,
legacy meshes and preset-only puppets retain their previous version requirements.

### Layer effects

An optional `effects` record contains independent `stroke`, `shadow`, `colorOverlay`, `innerShadow`, `outerGlow` and `innerGlow` records. Stroke carries a size (0–500 layer pixels), a color, an opacity and an `inside` flag choosing which side of the edge it sits on; drop shadow and inner shadow each carry an angle, a distance, a blur, a color and an opacity; color overlay carries a color and an opacity; outer glow and inner glow each carry a size (0–500 layer pixels), a color and an opacity. Each supports optional `enabled` visibility (missing means visible); hidden effects keep all parameters and remain listed under their layer. Effects, including their visibility, are saved and participate in document undo. Canvas previews run on a serial background worker with a shared pixel budget; exports render the full-resolution effects. A record omitting an effect means that layer does not have it, so older readers see the effects they understand and ignore the rest.

## Version 14: managed video and audio (Windows)

Optional top-level `media` contains at most 4096 immutable source records. Each has required
`id`, nonempty `name`, a whitelisted lowercase `extension`, and `durationTicks` (positive 100ns
units, at most seven days). `hasVideo` / `hasAudio` identify streams; video records include
positive `width` / `height` (at most 32768), and positive `frameRateNumerator` /
`frameRateDenominator`. File names are derived as `media/<UPPERCASE-UUID><extension>`; manifest
records never embed absolute source paths. The store verifies regular, nonempty files and
stream-copies assets before publishing the manifest. Sources remain portable with the package.

A raster layer track may contain `media`: required `assetID`, `sourceInTicks` (default 0),
`speed` (.125–8, default 1), `volume` (linear 0–4, default 1), `muted` (default false), and
`fadeInFrames` / `fadeOutFrames` (default 0, each within clip length). Its required-for-media
`contentOffsetFrames` is nonnegative and at most 216000. Media cannot share a mesh/text/group/
adjustment layer; its image PNG is a poster fallback. Audio-only sources use a transparent
poster and never cover the canvas. Own/inherited visibility controls sound as well as video.

Sequence FPS remains integer. Media key arrays use local frames, below 216000, evaluated at
`frame - inFrame + contentOffsetFrames`. The source time is `sourceInTicks` plus elapsed clip
frames converted to ticks at the clip's speed. Move preserves source/local content; left trim
advances both source in and content offset; split gives the right side the corresponding source
and content positions. Non-media v12/v13 keys retain their original document-time semantics.
Split clips share encoded source bytes, and decoded frame caches are never serialized.

Importing media upgrades that edit to v14. Undo can restore the preceding version. Merely opening
or saving an older project does not upgrade it. Current macOS readers reject v14; no macOS media
implementation is implied. See the Windows development implementation record for current limits.

## Version 15: detached audio (Windows)

`timeline.tracks[].media.audioOnly` is an optional boolean, omitted when false. When true the
clip references the same source asset as a video clip but contributes only sound. The source
must have an audio stream; the associated layer keeps a transparent 1×1 PNG fallback. The
clip retains source in, speed, gain, fades, range and local content time. Video evaluation hides
audio-only layers. Audio mixing uses source layer/folder visibility and mute, independently
of that render-only visibility. Detach creates the audio layer and mutes its original video
clip in one Undo, without duplicating encoded media bytes. Detached clips can be cut and moved
independently. Defining `audioOnly=true` requires v15; existing v14 readers reject that version.

## Version 16: editable web scenes (Windows)

A drawable layer may contain `webScene` with required `html` (nonempty self-contained HTML,
at most 262144 UTF-8 bytes), `width` and `height` (integer intrinsic viewport pixels, 1–4096,
at most 8847360 pixels combined). It must have its ordinary UUID image PNG as a frame-zero
poster and cannot also be text, shape, adjustment, group, mesh or managed media. The existing
whole-manifest limit still applies. Image pixels and optional masks keep the asset-first,
atomic-manifest-last contract; source is inline, with no external file paths.

Windows evaluates `window.renderFrame({frame,time,fps,width,height,localFrame,localTime})`
against the document timeline. `time=frame/fps`, `localFrame=frame-inFrame` and
`localTime=localFrame/fps`, with inFrame zero for untracked layers. CSS/Web Animations are
paused/sought to local time after that callback. Ordinary transform keys retain document-time
semantics. Arbitrary timers/randomness are not made deterministic. Transparent rendered pixels
replace only this layer's poster in transient render snapshots; source/history remain unchanged.
Painting or destructive distortion requires explicit rasterization, which removes `webScene`
and freezes the selected frame. Ordinary transforms/duplication preserve source.

Adding a web scene upgrades that edit to v16; Undo can restore the prior version. New static
documents remain v11. Existing macOS readers reject v16; no macOS browser implementation is
implied. Browser caches/runtime state are never serialized. See
[Windows web scenes](../Windows/docs/web-scenes.md) for implemented behavior and limits.


## Version 17: creative effects (Windows)

Adjustment `kind` adds `Bloom`, `ChromaticAberration` and `CameraShake`. Optional settings
blocks are `bloomSettings` (`strength` 0–5, `radius` 1–128 document pixels, `threshold` 0–1),
`chromaticAberrationSettings` (`amount` 0–100 document pixels, `angle` -180–180 degrees), and
`cameraShakeSettings` (`amount` 0–100 document pixels, `frequency` .1–30 Hz, `rotation` 0–10
degrees, `zoom` 1–1.5, `seed` unsigned 32-bit). Defaults and pixel behavior are documented in
[Windows creative effects](../Windows/docs/creative-effects.md). Present values must be finite
and within their ranges. These records or effect kinds require v17.

Tracks may contain an `effectAmount` key array with the existing keyframe/interpolation shape.
It is allowed only on these three creative adjustment kinds: 0–5 for Bloom strength, 0–100 for
Chromatic Aberration/Camera Shake displacement. Nonempty arrays require v17; missing/empty
arrays leave the base parameter unchanged. They count toward the existing total key budget.
Shake is evaluated at `(frame-inFrame)/fps` with a clip, or `frame/fps` without a track, using
its saved seed; evaluated times are transient and never serialized. Ordinary six-channel
animation remains unchanged. Preview and export do not write evaluated settings into history.

Adding an effect upgrades only that edit to v17; static documents remain v11 and Undo can
restore the prior version. Existing assets and save ordering are unchanged. Older Windows and
current macOS readers reject v17; no macOS creative-effects implementation is implied.
