# Creative effects, motion presets and beat sync

Windows ships **17 native creative effects** in four generations that share one renderer contract,
one manifest contract and one animatable amount per effect:

| Generation | Introduced | Effects |
| --- | --- | --- |
| Wave 1 core | v17 | Bloom, Chromatic Aberration, Camera Shake |
| v23 extended comic | v23 | RGB Glitch Slash, Manga Shutter Bars, Radial Shadow Eruption, Cross / Laser Flash, Cloth Wind Wave, Comic Panel Frame |
| v24 manga and AMV | v24 | Speed Lines, Halftone, VHS / CRT, Radial Zoom Blur |
| v25 manga and glitch | v25 | Comic Ink Outline, Cinema Film Burn, Cyber Pixel Sort, Manga Split Screen |

Every one has a D3D11 preview pass and a matching CPU reference used by export and hardware
fallback. Two front doors add them:

- **Layer > Creative Effects** — one submenu row per effect, grouped by generation.
- **Layer > Effects Library…** — the searchable card shelf; pick the **VFX** filter. See
  [the Effects Library](user-guide.md#effects-library).

They process the visible composite below their position in the layer stack. Images, editable text,
video and web scene output can be combined below them. Existing opacity, blend modes and
layer/folder/clipping masks remain available. This is not a complete commercial effects suite or a
general node editor.

Parameter names below are the camelCase manifest and MCP spelling. Every color is an sRGB
`{red, green, blue}` object with 0–1 channels. Ranges are the values validation accepts; the UI
occasionally exposes a narrower slider, noted where it differs.

## Wave 1: core glow and lens (v17)

| Effect | `kind` | Saved settings | Animatable amount |
| --- | --- | --- | --- |
| Bloom | `Bloom` | `bloomSettings` | `strength` 0–5 |
| Chromatic Aberration | `ChromaticAberration` | `chromaticAberrationSettings` | `amount` 0–100 |
| Camera Shake | `CameraShake` | `cameraShakeSettings` | `amount` 0–100 |

### Bloom

| Parameter | Range | Default | Behavior |
| --- | --- | --- | --- |
| `strength` | 0–5 | 1 | Weight of the combined blurred bright pass over the frame. |
| `radius` | 1–128 px | 24 | Blur reach of the widest of the three scales. |
| `threshold` | 0–1 | .35 | Linear-light luminance above which a pixel contributes. |

Bloom extracts bright pixels with a soft luminance threshold in linear light, builds three
progressively blurred scales, and blends their weighted color/coverage back into the input.
Float intermediates keep the blur/combine work from quantizing at each pass; the document and
final output remain premultiplied RGBA8 sRGB. This does not add a full HDR document pipeline.
The native outer-glow layer style remains a separate alpha-edge effect.

### Chromatic Aberration

| Parameter | Range | Default | Behavior |
| --- | --- | --- | --- |
| `amount` | 0–100 px | 4 | How far red and blue are sampled apart, in document pixels. |
| `angle` | -180–180° | 0 | Sample axis; 0 is horizontal, 90 vertical. |

Red and blue are sampled on opposite sides of the selected direction with green centered.
Bilinear samples clamp at the canvas boundary; alpha covers the displaced channels and RGB remains
premultiplied.

### Camera Shake

| Parameter | Range | Default | Behavior |
| --- | --- | --- | --- |
| `amount` | 0–100 px | 12 | Translation reach. |
| `frequency` | .1–30 Hz | 8 | Rate of the seeded value noise. |
| `rotation` | 0–10° | 1 | Rotational travel. |
| `zoom` | 1–1.5 | 1.03 | Fixed edge-safety scale. |
| `seed` | unsigned 32-bit | 0 | Locks the noise pattern. |

Camera shake uses seeded continuous value noise for translation and rotation. Edge zoom and
rotation fade toward identity with the amount, avoiding a jump when an animation begins at zero.
Increasing the zoom can reduce visible edge stretching; the first version uses clamped samples, not
generated image expansion or motion-blur sampling. **New Pattern** rolls a new `seed` without
touching the other sliders.

## v23: extended comic effects

| Effect | `kind` | Saved settings | Animatable amount |
| --- | --- | --- | --- |
| RGB Glitch Slash | `GlitchSlash` | `glitchSlashSettings` | `amount` 0–100 |
| Manga Shutter Bars | `MangaShutter` | `mangaShutterSettings` | `progress` 0–100 |
| Radial Shadow Eruption | `RadialErupt` | `radialEruptSettings` | `progress` 0–100 |
| Cross / Laser Flash | `CrossFlash` | `crossFlashSettings` | `strength` 0–100 |
| Cloth Wind Wave | `ClothWave` | `clothWaveSettings` | `amplitude` 0–100 |
| Comic Panel Frame | `ComicFrame` | `comicFrameSettings` | `thickness` 0–100 |

### RGB Glitch Slash

| Parameter | Range | Default | Behavior |
| --- | --- | --- | --- |
| `amount` | 0–100 px | 24 | Horizontal displacement distance of each cut slice. |
| `sliceCount` | 2–64 | 14 | Number of bands cut into the frame. |
| `chromaticSplit` | 0–100 | 10 | RGB offset applied inside the cuts. |
| `scanlineStrength` | 0–1 | .25 | Scanline darkening across the cuts. |
| `frequency` | .1–60 Hz | 12 | How often the cut pattern is re-rolled. |
| `frameStep` | 1–12 | 2 | Timeline frames the pattern holds before it re-rolls. |
| `seed` | unsigned 32-bit | 0 | Locks the cut layout. |

### Manga Shutter Bars

| Parameter | Range | Default | Behavior |
| --- | --- | --- | --- |
| `progress` | 0–100 | 50 | How far the shutter bars have swept across the panel. The bars enter and then retract, so 0 and 100 both leave the frame unchanged. |
| `angleDeg` | -89–89° | -13 | Slant of the bars. |
| `barCount` | 1–12 | 5 | Number of bars. |
| `borderWidth` | 0–32 px | 5 | Frame border on the panel edge. |
| `barColor` | color | .55, .02, .06 | Bar ink. |
| `borderColor` | color | .04, .02, .03 | Panel border ink. |
| `scratchStrength` | 0–1 | .75 | Print scratch and abrasion amount. |
| `seed` | unsigned 32-bit | 0 | Locks the scratch pattern. |

### Radial Shadow Eruption

| Parameter | Range | Default | Behavior |
| --- | --- | --- | --- |
| `progress` | 0–100 | 45 | Radius the eruption has reached. |
| `centerX`, `centerY` | 0–1 | .5, .5 | Eruption center in canvas fractions. |
| `jaggedness` | 0–.5 | .12 | Edge noise amplitude. |
| `spokes` | 4–48 | 16 | Spikes around the rim. |
| `feather` | 0–64 px | 8 | Softness of the rim. |
| `stepCount` | 0–16 | 4 | Quantizes `progress` into this many discrete steps; 0 is continuous. |
| `invert` | boolean | false | Keeps the outside instead of the inside of the rim. |
| `tintColor` | color | .05, .01, .02 | Eruption ink. |
| `seed` | unsigned 32-bit | 0 | Locks the jagged edge. |

### Cross / Laser Flash

| Parameter | Range | Default | Behavior |
| --- | --- | --- | --- |
| `strength` | 0–100 | 50 | Emitted light energy. |
| `centerX`, `centerY` | 0–1 | .5, .45 | Flash center in canvas fractions. |
| `radius` | 8–2000 px | 280 | Hot core radius. The UI slider stops at 1200. |
| `angleDeg` | -180–180° | 0 | Rotates the ray cross. |
| `rays` | 0, 2, 4, 6 | 4 | Ray count; 0 is a bare core with wash only. |
| `wash` | 0–1 | .25 | Broad ambient wash over the whole frame. |
| `color` | color | 1, .14, .2 | Flash color. |

### Cloth Wind Wave

| Parameter | Range | Default | Behavior |
| --- | --- | --- | --- |
| `amplitude` | 0–100 px | 14 | Displacement distance. |
| `frequencyX`, `frequencyY` | .2–12 | 2, 3.2 | Wave frequency per axis. |
| `speed` | .1–20 | 3 | How fast the wave travels with `EffectTime`. |
| `maskStartY`, `maskEndY` | 0–1 | .25, .95 | Vertical band that receives the wave; `maskEndY` must exceed `maskStartY`. |
| `verticalRatio` | 0–1 | .45 | Vertical share of the amplitude; 0 makes the cloth ripple horizontally only. |

Cloth wave is the effect to attach to a costume, cape or flag: pair it with a clipping mask or a
live mask source so it only moves that artwork instead of the whole composite below.

### Comic Panel Frame

| Parameter | Range | Default | Behavior |
| --- | --- | --- | --- |
| `thickness` | 0–100 px | 24 | Panel border width. |
| `accentThickness` | 0–24 px | 3 | Accent rule width. |
| `borderColor` | color | .03, .03, .05 | Border ink. |
| `accentColor` | color | .84, .06, .16 | Accent rule ink. |
| `diagonalSplit` | -45–45° | 0 | Tilts the frame into a diagonal panel. |

## v24: manga and AMV effects (Wave 2)

| Effect | `kind` | Saved settings | Animatable amount |
| --- | --- | --- | --- |
| Speed Lines | `SpeedLines` | `speedLinesSettings` | `strength` 0–100 |
| Halftone | `Halftone` | `halftoneSettings` | `strength` 0–100 |
| VHS / CRT | `VhsCrt` | `vhsCrtSettings` | `strength` 0–100 |
| Radial Zoom Blur | `RadialZoomBlur` | `radialZoomBlurSettings` | `strength` 0–100 |

### Speed Lines

| Parameter | Range | Default | Behavior |
| --- | --- | --- | --- |
| `strength` | 0–100 | 80 | Mix of the lines over the frame. |
| `mode` | 0 radial, 1 parallel | 0 | Radial burst or parallel lanes. |
| `density` | 8–180 | 64 | Ray count (radial) or lane count (parallel). |
| `innerRadius` | 0–.95 | .34 | Cleared safe center, as a fraction of the half-diagonal. |
| `sharpness` | .1–1 | .78 | Edge falloff of each line. |
| `angleDeg` | -180–180° | 0 | Lane direction in parallel mode; rotates the burst in radial mode. |
| `centerX`, `centerY` | 0–1 | .5, .5 | Burst center. |
| `frameStep` | 1–12 | 2 | Timeline frames the pattern holds. |
| `color` | color | .04, .04, .05 | Line ink. |
| `seed` | unsigned 32-bit | 0 | Locks the line layout. |

Speed Lines draws a seeded burst of tapered radial lines from a center (`mode` 0) or a set of
parallel speed lanes (`mode` 1). `frameStep` holds the pattern for a number of timeline frames so
lines flicker like animation cels instead of shimmering every frame.

### Halftone

| Parameter | Range | Default | Behavior |
| --- | --- | --- | --- |
| `strength` | 0–100 | 85 | Mix of the screened result with the source. |
| `mode` | 0 monochrome, 1 CMYK | 0 | One ink/paper screen, or four separated screens. |
| `dotSize` | 2–32 px | 8 | Screen cell size in document pixels. |
| `angleDeg` | -180–180° | 45 | Screen angle. |
| `contrast` | .2–3 | 1.25 | Steepens or flattens tone before screening. |
| `inkColor` | color | .06, .05, .08 | Printed ink. |
| `paperColor` | color | .96, .94, .90 | Printed paper. |

`mode` 0 prints one ink/paper screen from luminance; `mode` 1 separates cyan, magenta, yellow and
black screens at the classic screen angles.

### VHS / CRT

| Parameter | Range | Default | Behavior |
| --- | --- | --- | --- |
| `strength` | 0–100 | 70 | Scales the whole look. |
| `scanlineStrength` | 0–1 | .45 | Scanline darkening. |
| `colorBleed` | 0–40 px | 6 | RGB channel separation. |
| `trackingNoise` | 0–1 | .35 | Per-row hash jitter band. |
| `curvature` | 0–.4 | .12 | Tube warp; pulled-in pixels outside the frame are blackened. |
| `noiseStrength` | 0–1 | .22 | Snow and grain inside the tracking band. |
| `seed` | unsigned 32-bit | 0 | Locks the pattern. |

The internal time follows `EffectTime`, so seeking is deterministic. Raising `strength` scales all
of the parts; the individual sliders weight them.

### Radial Zoom Blur

| Parameter | Range | Default | Behavior |
| --- | --- | --- | --- |
| `strength` | 0–100 | 45 | Scales both the radial pull and the mix. |
| `centerX`, `centerY` | 0–1 | .5, .5 | Vanishing point. |
| `innerRadius` | 0–.8 | .15 | Radius that stays sharp. |
| `chromaticShift` | 0–1 | .25 | Red/blue offset along the same radial direction. |
| `samples` | 4–24 | 12 | Outward samples per pixel. |

Every sample clamps at the canvas edge. The blur starts beyond `innerRadius` and fades in toward
the edges.

## v25: manga and glitch effects (Wave 3)

| Effect | `kind` | Saved settings | Animatable amount |
| --- | --- | --- | --- |
| Comic Ink Outline | `InkOutline` | `inkOutlineSettings` | `thickness` 0–40 |
| Cinema Film Burn | `FilmBurn` | `filmBurnSettings` | `strength` 0–100 |
| Cyber Pixel Sort | `PixelSort` | `pixelSortSettings` | `strength` 0–100 |
| Manga Split Screen | `SplitScreen` | `splitScreenSettings` | `thickness` 0–40 |

### Comic Ink Outline

| Parameter | Range | Default | Behavior |
| --- | --- | --- | --- |
| `thickness` | 0–40 px | 6 | Border width. |
| `softness` | 0–1 | .15 | Feathers the outer edge. |
| `color` | color | .15, .40, .91 | Ink. |
| `outerOnly` | boolean | true | True paints only outside the silhouette. |

Ink Outline grows the alpha silhouette with a separable max filter and inks the band between the
grown and original coverage. A layer with any transparency receives a solid outer sticker border; a
fully opaque frame has no outside band, so it prints an inset panel edge instead. Set `outerOnly`
false to also ink the inner edge of a transparent layer. Coverage and ink stay premultiplied.

### Cinema Film Burn

| Parameter | Range | Default | Behavior |
| --- | --- | --- | --- |
| `strength` | 0–100 | 75 | Scales the screened energy. |
| `progress` | 0–100 | 50 | Drives the hot front across the frame. |
| `colorA` | color | .95, .10, .16 | Broad wash. |
| `colorB` | color | 1, .68, .18 | Hot front. |
| `seed` | unsigned 32-bit | 0 | Fixes the noise pattern. |

Film Burn screens a seeded, multi-frequency value-noise field with a light source that drifts with
`EffectTime` and a hot front driven by `progress`. Because the light is screened, dark pixels gain
color while already-white pixels stay clipped.

### Cyber Pixel Sort

| Parameter | Range | Default | Behavior |
| --- | --- | --- | --- |
| `strength` | 0–100 | 65 | Mix of the sorted spans back over the source. |
| `threshold` | 0–1 | .45 | Straight luminance that must be exceeded to sort a span. |
| `maxLength` | 4–240 px | 64 | Longest span chunk sorted at once. |
| `vertical` | boolean | false | Sorts columns instead of rows. |
| `reverse` | boolean | false | Flips the span order for a brighter or darker glitch. |

Pixel Sort finds the contiguous spans of each row (or column with `vertical`) whose straight
luminance exceeds `threshold`, counting-sorts each span chunk of at most `maxLength` pixels, and
mixes the sorted spans back at `strength`. Counting sort over 256 luminance steps is stable, linear
and identical on every run. Every pixel keeps its own premultiplied bytes.

### Manga Split Screen

| Parameter | Range | Default | Behavior |
| --- | --- | --- | --- |
| `thickness` | 0–40 px | 10 | Divider bar width. |
| `panels` | 2 or 3 | 2 | One center seam, or two seams at the thirds. |
| `angleDeg` | -45–45° | -12 | Slant of the seams. |
| `offset` | -.4–.4 | 0 | Slides the seams along the divider normal. |
| `dividerColor` | color | .03, .03, .05 | Divider fill. |
| `accentColor` | color | .89, .04, .09 | Hairline beside each divider. |

Split Screen projects each pixel onto the divider normal and paints razor-sharp bars at the panel
seams: one at the center for `panels` 2, two at the thirds for 3. Each bar carries a crisp
`accentColor` hairline beside the `dividerColor` fill. Coverage stays premultiplied.

## Animating Effect Amount

Select an effect layer. **Effect Amount** appears in its timeline properties and accepts ordinary
linear/smooth/hold keys. It drives exactly one setting per effect:

| Effect | Primary parameter | Recommended key range |
| --- | --- | --- |
| Bloom | `strength` | 0–5 |
| Chromatic Aberration | `amount` | 0–100 |
| Camera Shake | `amount` | 0–100 |
| RGB Glitch Slash | `amount` | 0–100 |
| Manga Shutter Bars | `progress` | 0–100 |
| Radial Shadow Eruption | `progress` | 0–100 |
| Cross / Laser Flash | `strength` | 0–100 |
| Cloth Wind Wave | `amplitude` | 0–100 |
| Comic Panel Frame | `thickness` | 0–100 |
| Speed Lines | `strength` | 0–100 |
| Halftone | `strength` | 0–100 |
| VHS / CRT | `strength` | 0–100 |
| Radial Zoom Blur | `strength` | 0–100 |
| Comic Ink Outline | `thickness` | 0–40 |
| Cinema Film Burn | `strength` | 0–100 |
| Cyber Pixel Sort | `strength` | 0–100 |
| Manga Split Screen | `thickness` | 0–40 |

Keys are validated as 0–100 for every creative kind, and Bloom is additionally capped at 5. A key
that runs past a kind's own parameter ceiling (Ink Outline and Split Screen above 40) saturates
rather than jumping, but keeping keys inside the ranges above is the supported authoring path.
Other settings are editable but are not independently keyframeable in this version.

Effect time is `(frame - inFrame) / fps`, or document time for an untracked layer; seeking backward
or reopening a saved project does not depend on prior playback calls. Because every effect reads the
composite below it, a fade from 0 is a clean way to reveal it without a jump.

## AMV field notes

| Effect | Best for | Watch for |
| --- | --- | --- |
| Bloom | Neon signs, highlights on a character before a drop. | Above `strength` 2.5 the whole frame lifts; raise `threshold` instead. |
| Chromatic Aberration | Lens punch on impact frames, subtle on every cut. | `amount` over 12 px reads as a broken TV, not as a lens. |
| Camera Shake | Six-frame impact punctuation on a beat. | Long clips at high `amount` are unreadable; key the tail to 0. |
| RGB Glitch Slash | Channel-surf transitions and corrupted-footage inserts. | `frameStep` 1 shimmers; 2–3 reads as cels. |
| Manga Shutter Bars | Panel slam-ins and comic teaser cuts. | `progress` mid-values leave half a panel blank; key to 0 or 100 at rest. |
| Radial Shadow Eruption | Beat-drop ink bursts behind a silhouette. | Heavy `jaggedness` plus high `spokes` turns into noise. |
| Cross / Laser Flash | Eye beams, lens flares, impact snappers. | Keep `rays` at 2 for anamorphic streaks, 4–6 for a star. |
| Cloth Wind Wave | Capes, flags, jackets and hero landing shots. | Unmasked it warps the entire composite; mask to the costume. |
| Comic Panel Frame | Graphic title beats and recap panels. | A thick border plus `diagonalSplit` eats frame edges fast. |
| Speed Lines | Chase cuts, power-up moments, manga reaction beats. | `innerRadius` under .2 buries the face in lines. |
| Halftone | Print-flash inserts and stylized stills. | A hard 0–100 flash frame reads as a mistake; fade over 3–4 frames. |
| VHS / CRT | Tape inserts, found-footage cuts, retro outros. | `curvature` clips corners; keep the subject out of them. |
| Radial Zoom Blur | Impact frames and drop punctuation. | It blurs outward only; hold it for one or two beats. |
| Comic Ink Outline | Sticker cut-outs and pop-art character intros. | Transparent PNGs only; an opaque plate shows the inset edge. |
| Cinema Film Burn | Light-leak transitions between verses and choruses. | Animate `progress` 0–100 across 10–14 frames, not a single frame. |
| Cyber Pixel Sort | Cyber glitch builds and drop-before hits. | Row sorting smears faces; use `vertical` for a different read. |
| Manga Split Screen | Multi-panel story beats and split-screen reveals. | Offsets past .2 push a seam into the subject. |

## AMV recipes

Each recipe is a stack of effects applied over the same clip; all of them animate with
**Effect Amount**.

1. **Beat-drop impact.** `RadialErupt` keyed 0 → 55 on the beat, plus `CrossFlash` `strength` 90 →
   0 over three frames, plus `CameraShake` `amount` 18 decaying to 0 over six frames.
2. **Cyber transition.** One 4–6 frame `GlitchSlash` layer with `amount` 40, `frequency` 24 and
   `frameStep` 2, keyed in and out so the cut happens inside the glitch.
3. **Manga panel reveal.** `SplitScreen` `panels` 2 with `angleDeg` -12, then `ComicFrame`
   `thickness` 16 on the same stack for the printed border.
4. **Print flash.** `Halftone` `mode` 0 at `strength` 100 for one frame, 100 → 0 across the next
   three frames, then hidden.
5. **Sticker character intro.** `InkOutline` `thickness` 8 on a transparent cut-out, then a
   [shadow silhouette morph](#shadow-silhouette-morph-sdf-and-hard_cut) into the next pose.
6. **Power-up.** `SpeedLines` `mode` 0 with `innerRadius` .3 over the shot, with `RadialZoomBlur`
   `innerRadius` .2 underneath it.
7. **Light-leak transition.** `FilmBurn` `strength` 85 with `progress` keyed 0 → 100 across
   12 frames, placed above the cut.
8. **Retro tape cut.** `VhsCrt` `strength` 100 on a two-frame insert, with `seed` fixed so the
   pattern repeats if the cut is duplicated.

## Shadow silhouette morph: `sdf` and `hard_cut`

**Shadow Silhouette Morph** lives with the element motion effects (Shake and Trail) and morphs one
raster layer's alpha silhouette into another layer's. It is a per-element effect, not an
adjustment layer, and it is additive on top of authored transform keys.

| Parameter | Range | Default | Behavior |
| --- | --- | --- | --- |
| `enabled` | boolean | true | Turns the morph off while keeping its settings. |
| `targetLayerId` | layer UUID | empty | The layer to morph into. Must be a different, non-group layer with raster pixels. |
| `mode` | `sdf` or `hard_cut` | `sdf` | Smooth silhouette interpolation, or a one-frame snap. |
| `startFrame` | 0–max | 0 | First frame of the transition. |
| `endFrame` | > `startFrame` | 15 | Last frame of the transition. |
| `feather` | .5–32 | 2.5 | Edge softness of the interpolated silhouette. |
| `silhouetteOnly` | boolean | true | Paints the result as a solid ink silhouette. |
| `red`, `green`, `blue` | 0–1 | .024, .024, .031 | Ink color used when `silhouetteOnly` is true. |
| `interpolation` | `linear`, `smooth`, `whip_in`, `whip_out` | `whip_in` | Eases the SDF blend; `whip_in` is `u²`, `whip_out` is `1-(1-u)²`. |
| `holdSteps` | 1–12 | 1 | Quantizes the blend into held steps for a stepped, cel look. |

**`sdf`** computes fast 2D chamfer signed distance fields for both silhouettes on a shared grid
inside their union bounds (capped at 768 pixels on the long side, with a 16-pair LRU cache), then
interpolates the two distance fields. Because distance fields are blended rather than pixels, the
edge stays razor-sharp at every mid-transition frame and there is **no double-exposure ghosting** —
the failure mode of stacking two half-opaque layers. `feather` widens the coverage ramp,
`holdSteps` gives the blend a stepped cadence, and `silhouetteOnly` plus the RGB channels turn the
whole transition into one flat ink shape.

**`hard_cut`** skips the distance field entirely: the layer shows its own silhouette before
`startFrame` and the target's silhouette from `startFrame` onward, with no intermediate frames.
`endFrame` no longer shapes the blend, so a true one-frame snap is
`startFrame: 15, endFrame: 16`. `silhouetteOnly` still tints whichever surface is showing. Use it
for hard comic cuts where a smooth morph would soften the beat.

The morph upgrades the project to v23. A target that is missing, is the same layer, is a group or
an adjustment layer, or has no image file is pruned when the project loads, so a saved morph never
points at artwork that cannot render.

## One-click MV presets

`VfxPresetLibrary` builds composite MV moments strictly out of native keyframes, clipping masks,
element motion effects and GPU/CPU adjustment layers. Each preset commits **one Undo step**, so a
single Ctrl+Z removes the whole stack.

| Preset | What it builds | Notes |
| --- | --- | --- |
| `ApplyStarMeteorTrail` | Four alternating crimson and white pop-art five-point stars with crisp striped ribbon tails, fan-arranged on a diagonal trajectory. | Adds eight animated image layers in one group. `name`, `startFrame`, `durationFrames` (clamped 8–600) and `tint`. Stars land with a short scale punch, then drift. |
| `ApplyBeatZoomPump` | Scale pump on every supplied beat frame: snap to `peakScale`, settle back to `baseScale`. | `beatFrames` list is required and de-duplicated. `peakScale` clamps 1.02–1.8, `settleFrames` 2–24. Preserves the layer center and any non-scale keys. |
| `ApplyComicTitleCard` | Editorial graphic title card: a full-width backdrop plate with accent rules, an Impact headline that slams in from 1.65×, an optional tracked subtitle, and stepped shake. | `headline` is required. Palettes are `noir` (ink plate, white text, crimson rule), `crimson` (red plate, white text, ink rule) and `paper` (off-white plate, ink text, crimson rule). Returns the group UUID. |
| `ApplyCrimsonNoirGrade` | High-contrast comic grade as a native Gradient Map adjustment. | `crimsonHighlights` false gives ink shadows over bone highlights at 72% opacity; true gives crimson highlights at 85%. Optional `endFrame` clips the grade. |
| `ApplyKineticTitleSlam` | Whip-in scale slam from 2.45× and 0% opacity to a 0.94× impact hold, then a settle to 1.0×, with stepped impact shake. | Needs a non-group, non-adjustment layer. Timings derive from the timeline fps. |
| `ApplyHeroFloatBillow` | Organic hover float on the subject plus a `ClothWave` adjustment layer that uses that layer as its live mask (`maskSourceId`). | Needs a raster layer. `amplitude` clamps 1–100. Returns the new wave layer so it can be selected. |
| `ApplyImpactFlashCut` | Beat-timed `CrossFlash` starburst keyed 95 → 18 → 0 over the beat window, plus a damped `CameraShake` layer over the same span. | `beatFrame` and an optional `tint`. Both adjustment layers get the beat window as their animation clip. |
| `ApplyLaserEyeBurst` | Anamorphic two-ray `CrossFlash` flare that builds 15 → 95 near the end of its span, then drops to 45. | `centerX`/`centerY` are canvas fractions, `durationFrames` defaults to 24, `angleDeg` slants the streak. |

`editor_motion_effects` exposes `starTrail`, `kineticTitleSlam`, `heroFloatBillow`,
`impactFlashCut`, `laserEyeBurst` and `eyeFlare` as presets. The title card, crimson/noir grade,
beat pump and puppet presets take structured arguments that are easier to drive from the UI. See
[the MCP reference](mcp.md#element-motion-effects-and-mv-presets) for what is reachable over MCP.

## One-click puppet acting

`PuppetPresetLibrary` builds a 14 × 8 control mesh over the layer, binds position pins with smooth
normalized inverse-distance weights, and authors pin keys — all in one Undo step. Every preset
first validates that the authored offsets cannot fold a triangle; if the layer is too small for the
requested amplitude, the motion is scaled down through 1, 0.6, 0.36 and 0.216 before the edit is
refused outright.

| Preset | Motion | Parameters |
| --- | --- | --- |
| `ApplyHeroBreathing` | Chest and shoulders rise and fall with a head bob; waist and hips hold. One breath: rest, crest, rest. | `startFrame`, `durationFrames`, `amplitude` (default 16 px, 1–400). |
| `ApplyArmRaise` | Both hands rise steeply while elbows follow halfway, so the arms bend instead of stretching, then settle. | `startFrame`, `peakFrame`, `durationFrames`, `liftPx` (default 72, 1–400). |
| `ApplyEyeWidenSnap` | Brows and cheeks squint down, then snap wide open and ease back. Nose and chin anchor the face. | `squintFrame`, `snapFrame`, `durationFrames`, `intensity` (default 24, 1–200). |
| `ApplyCapeWhip` | Lower cape whips out and back across in two alternating beats while collar and chest hold. | `startFrame`, `durationFrames`, `amplitude` (default 48 px, 1–400). |

Presets only accept raster image layers: groups, adjustment layers, editable text, shapes and web
scenes are refused, as are layers without bound pixels. Pin names, unit coordinates and the mesh
grid are all inspectable afterward; each preset remains an ordinary editable puppet clip, so keys
can be retimed or removed like any other.

Call `BuildGridMesh` directly to author a custom performance: it takes layer width/height, clip
length (2–600 frames), fps (1–120), and up to 32 pin specs of unit coordinates plus frame-indexed
pixel offsets, with grid dimensions from 1 to 64 lines per axis.

## Audio beat detection

`AudioBeatDetector` is a dependency-free RIFF WAV reader plus an onset detector. It turns a track
into beat frames for the [Beat Zoom Pump](#one-click-mv-presets) and for hand-authored keyframes.

| Input | Support |
| --- | --- |
| Container | RIFF WAV; `fmt ` is read before `data`, scanning stops at the `data` chunk, and odd-sized chunks are padded |
| Sample formats | 8-bit PCM, 16-bit PCM, 24-bit PCM, 32-bit IEEE float, any channel count |
| Rate | 8 kHz and above; shorter than 0.1 s of samples returns nothing |

| Option | Default | Meaning |
| --- | --- | --- |
| `fps` | 30 | Timeline frame rate used to convert seconds to frames. |
| `maxFrames` | 3600 | Detection stops past this frame. |
| `minGapSeconds` | 0.24 | Two peaks closer than this collapse to the stronger one. |

Detection works on 10 ms hops of a 20 ms energy window: a half-wave rectified onset novelty curve
feeds an adaptive local threshold — the moving mean plus the larger of 1.15 local standard
deviations and 1.5% of the loudest onset — and each surviving peak becomes a `BeatMarker` with
`frame`, `seconds`, normalized `strength` 0–1, and `isDrop`. A drop is any peak at or above 68% of
the strongest onset in the file, which is what makes chorus hits read differently from verse drums.
The algorithm is deterministic — the same WAV always yields the same markers — and needs no external
native library, model or upload.

In the app, select an element, open **Effects Library**, filter **MV Presets**, then choose
**Auto-Sync WAV Beats**. Pick a `.wav`; the editor detects beats across the timeline and applies the
zoom pump to the selected layer at 1.15× peak. The status line reports
`Synced N beats (M drops) onto selected layer.`, or says no clear drum beats were found. See
[the Effects Library](user-guide.md#effects-library).

## MCP

Use `editor_adjustment` with the effect's `kind` string and the nested settings above. Creation
and updates use the normal atomic automation and Undo path. Use `editor_timeline` with
`values: {effectAmount: ...}`. Bloom keys must stay within 0–5; every other creative kind permits
0–100. Non-effect layers refuse this channel. Original settings remain unchanged during preview.
Full request examples are in [the MCP reference](mcp.md#creative-effect-layers).

Adding a creative effect upgrades that edit to the effect's introduction version: v17 for Bloom,
Chromatic Aberration and Camera Shake; v23 for the extended comic effects and the shadow morph;
v24 for Wave 2; and v25 for Wave 3. Removing the effect and Undo restore the prior version. PNG
assets keep the asset-first, atomic-manifest-last save contract. Current macOS and older Windows
readers reject newer versions before replacing the live document.

`editor_motion_effects` sets Shake, Trail and Morph, and runs the MV presets. Because the morph is
a v23 field, a document carrying one saves as v23 even when the rest of the stack is older.

## Image & Design / Video & Motion

The two workspace buttons sit beside the project tabs. Both operate on the same document,
layer stack, selected object, masks and Undo history. The image layout restores the full tool
rail; the video layout exposes the media bin, larger timeline and clip/keyframe inspector.
Entering the video layout selects Move; returning restores the preceding image tool.

Switching layouts pauses playback and preserves the displayed timeline frame. Hiding the
timeline does not silently revert the canvas to its base artwork. **Edit source content** in
the preview header explicitly shows source layer content; turn it off to return to the retained
timeline frame. Existing restrictions on editing animated/media layers during preview remain.
Project tabs now park/restore workspace, frame, preview/source mode, timeline selection/zoom/
scroll, tools and inspector/history choice, alongside the existing layer selection and canvas
viewport. Workspace changes do not create content edits. These view preferences are session
state, not new fields saved in `.comp`.
Canvas picks, layer rows and successful MCP keyframe edits select the same object in the
timeline and inspector. The default timeline uses 28% of the window content height; its
96-pixel track thumbnails stay full size, and the divider remains adjustable.
**Edit layer content** in the clip inspector (or a double-click on a non-media track name)
opens image tools on the selected source layer. A **Back to Video & Motion** action restores
the original frame, track, zoom/scroll and inspector, including after switching project tabs.
Text drafts commit on return; other active operations retain their existing apply/cancel gate.
Source edits remain in the same Undo history and keep their animation keys. Encoded video/audio
sources are not offered this image-editing action.

## Rendering and verification

Every creative effect has a D3D11 preview pass and a matching CPU reference used by exports and
hardware fallback. Animated parameters update uniforms; they do not upload the source image again
each tick. Bloom reuses a budgeted float texture pyramid. CPU effects use pooled arrays and
bounded row parallelism. Multiple effect layers execute in layer order. Large GPU allocations
continue to use the existing budget/error fallback rather than omitting the effect. The shadow
morph computes and caches its distance field pairs once per source/target/placement combination,
so scrubbing a transition does not rebuild them per frame.

`CreativeEffectsTests` cover version gates (v17, v23, v24 and v25), source round trips,
zero-strength identity, transparent coverage, highlight spread, animation evaluation, parameter
rejection, Undo, save/reopen pixel identity, continuous shake onset, alternate Wave 2 modes
(parallel speed lines and CMYK halftone) and Wave 3 modes (transparent-border Ink Outline,
Pixel Sort horizontal and vertical, Split Screen two and three panels).
`LayerMotionEffectsTests.ShadowMorphSdfInterpolatesSilhouettesUpgradesToV23AndSurvivesSaveReopen`
covers SDF interpolation, the `hard_cut` snap, the v23 gate and save/reopen;
`VfxPresetsApplyCleanSingleUndoRecipesForAllCompoundEffects` covers every VFX preset and its Undo;
`AudioBeatDetectorFindsDrumImpulsesAndDropsDeterministically` covers onset and drop detection.
`PuppetPresetLibraryTests` covers all four acting presets, mesh validity, deformation and Undo.
`--creative-effects-probe` compares CPU/GPU output for all 17 creative kinds at
arbitrary/repeated frames, measures a simple 720p Bloom scene including GPU readback, checks native
presentation/fallback and save/reopen. `--motion-effects-probe` drives the library, the parameter
panel, MCP set/remove, CPU fallback and the per-layer stack. `--workspace-modes-probe` checks
frame/history/selection continuity, canvas/MCP selection synchronization, compact preview space,
per-tab restoration, source edit/return with shared Undo, text commit, and operation guards. Use
isolated preferences for probes.

These measurements apply to the tested scenes. They are not a guarantee of 60 fps for every
stack, resolution or device. This work does not remove the separate WebView2 PNG-capture cost
of producing an uncached web scene frame.

## Acknowledgements & Credits

Bloom's progressive blur-pyramid design is adapted from **three.js UnrealBloomPass and
LuminosityHighPassShader**, by mrdoob and the three.js contributors, under the MIT license.
The implementation uses three scales and matches this editor's CPU/D3D11 alpha/color contracts.
Source: [UnrealBloomPass](https://github.com/mrdoob/three.js/blob/dev/examples/jsm/postprocessing/UnrealBloomPass.js),
[LuminosityHighPassShader](https://github.com/mrdoob/three.js/blob/dev/examples/jsm/shaders/LuminosityHighPassShader.js).
The license is retained in `Windows/third-party/ThreeJS-LICENSE.txt` and copied into app output.
