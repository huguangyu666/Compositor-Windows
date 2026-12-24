# The AE & AMV Replica Cookbook

**Audience:** an AI director (DeepSeek) driving Compositor v26 through the native FX libraries and the
`editor_*` MCP surface.
**Goal:** replicate a high-end After Effects anime / AMV edit — 2.5D multiplane hero shots, exponential
match-cut zooms, crimson eye glints, scope finishes — without producing a television commercial.

This book is prescriptive. Every number is a working default, not a suggestion. When a rule here
conflicts with a "cool idea," the rule wins.

---

## 0. The director loop

Run this loop for every shot. Do not skip step 2.

| # | Step | Tool / call | Exit condition |
| --- | --- | --- | --- |
| 1 | Read state | `editor_state` | You hold `appPid`, `documentToken`, `revision`, canvas `width`/`height`, layer IDs and depths |
| 2 | **Preflight gate** (§1.4) | `editor_preview` (canvas), `editor_preview` (region at the eye line) | All nine gates PASS |
| 3 | Commit the shot | one `editor_batch` (≤32 commands) or one library call | Batch returns `batchAliases`, no exception |
| 4 | Re-read state | `editor_state` | New `revision` captured; every mutation afterwards uses it |
| 5 | Inspect frames | `editor_timeline {operation:"seek"}` then `editor_preview` at the shot's first, middle and last frame | No exposed corner, no clipped forehead, no washed frame |
| 6 | Assemble | next shot | Total stays inside the frame budget in §5.1 |
| 7 | **Deliver** | `editor_export_video_hq` (§8.1) — no editor needed | Reply's `frames`, `cutFrames` and `audioMuxed` pass the five receipts in §8.6 |

**State discipline.** Every mutation requires the `documentToken` and `revision` from the *latest*
`editor_state`. A stale revision is refused, not queued. After every write, read state again and carry
the new revision forward. Two editors open means `appPid` is mandatory on every call.

**Undo discipline.** One `editor_batch` = one Undo step, and it is atomic: if command 19 of 24 fails,
nothing is published and the redo branch survives. Prefer three small batches over one 31-command
batch, so a failure costs you one batch, not the shot.

---

## 1. The Anti-TV-Ad Aesthetic Charter

The difference between a cinema-grade AMV and a television commercial is not the number of effects. It
is **restraint, optical logic, and safe framing**. Commercials fail on all three. These rules are the
difference.

### 1.1 The five NEVERs

#### NEVER 1 — Never slap huge tilted yellow text across a character's face

**The tell:** a 180 pt headline, rotated −8°, saturated yellow, dropped over a close-up, burned in for
1.2 s. It reads as a supermarket promotion.

**Why it fails:** it occludes the only thing the audience is reading (eyes and mouth), it breaks the
palette below, and rotation makes the type illegible at 24 fps for the two frames that matter.

**The compliant alternative:**
- Typography lives in the **graphic band**, never over a face: the top band `y ∈ [168, 300]` or the
  bottom band `y ∈ [780, 912]` of the 1920 × 1080 master (§1.3).
- Use `ApplyComicTitleCard` (native: `VfxPresetLibrary.ApplyComicTitleCard(document, headline,
  subtitle, startFrame, endFrame, palette)`): a solid ink/crimson/paper band with hairline rules. The
  band *is* the background, so contrast is guaranteed at any frame.
- Rotation of type is `0°`. Always. Kinetic energy comes from the slam and the scale, not the angle.
- Palette only: ink `#060609`, crimson `#E30A17`, paper `#FCFCFC`, cobalt `#2667E8` accent. **No
  yellow.** Yellow is the single most reliable tell of an ad.
- Duration 10–18 frames, headline ≤ 4 words, subtitle tracked +120 units.

#### NEVER 2 — Never blow out the frame with a 100 %-wash white `CrossFlash`

**The tell:** `CrossFlash` at `wash:1.0`, `rays:6`, `radius:900`, `strength:100` — the entire frame
goes to paper white for 4 frames, then everything is purple afterwards.

**Why it fails:** a full-frame wash destroys the grade, flattens the compositing, and — critically —
the human eye reads a full white frame as a **cut to white**, so your cut rhythm dies at exactly the
moment you wanted it to peak.

**The compliant alternative:**

| Parameter | Forbidden | Allowed |
| --- | --- | --- |
| `wash` | `0.6 – 1.0` | **`0.00 – 0.18`** |
| `strength` | `70 – 100` | **`25 – 45`** |
| `radius` | `> 700` | **`180 – 520`** |
| `rays` | `6` | **`0` or `4`** |
| coverage | full frame | **≤ 35 % of frame area** |
| duration | `4+` frames | **`2 – 3` frames** |
| count per shot | `2+` | **`1`** |

Prefer, in order: (1) `ApplyCrimsonEyeGlint`, (2) `ApplyImpactFlashCut` with a crimson tint,
(3) `CrossFlash` inside the table above.

#### NEVER 3 — Never use flat linear keyframes between cuts

**The tell:** two keys, `linear`, 24 frames apart, on a still plate. The move starts at full speed on
frame 1 and stops dead on frame 24. It reads as a PowerPoint push, not a camera.

**Why it fails:** real lenses accelerate and settle. A constant-velocity move has no weight, no
anticipation, and its derivative is discontinuous at both ends — which is exactly what the eye uses to
judge whether something is a camera or an animation.

**The compliant alternative:** every move that crosses a cut, and every move longer than 8 frames,
must be one of:

```csharp
CinemaFlowPresetLibrary.ApplySpeedGraphFlow(...)   // any in-shot move
CinemaFlowPresetLibrary.ApplyMatchCutZoom(...)     // zoom across a cut
CinemaFlowPresetLibrary.ApplyMatchCutWhipPan(...)  // pan across a cut
```

`linear` survives in exactly two places:
1. the **last 2 frames** of a whip exit, where the picture is off-screen and nothing is legible;
2. **mechanical** moves (UI, slider, typewriter caret).

**The linear audit.** Before delivering, scan every track: two adjacent keys with equal scale deltas
and `interpolation: "linear"` spanning a cut = **FAIL**. There is no artistic exception.

#### NEVER 4 — Never move a plate without 20–30 % overscan

**The tell:** a rotated close-up whose canvas corners open up to a white or transparent wedge for six
frames. Or a 3D dolly where the far background runs out of pixels before the foreground does.

**Why it fails:** the compositor is honest. A plane rotated 5° no longer covers its own bounding
rectangle; a plane panned 120 px leaves a 120 px strip; a plane at depth 2.5 under a pinhole dolly
magnifies *less* than the frame edge demands. Whatever is behind it — nothing, or the canvas — becomes
the shot.

**The law:** any plate that **rotates, pans, or participates in a 3D move** carries a base scale of
**1.20 – 1.30** baked into its first keyframe. See §1.2 for the ladder and the proof.

#### NEVER 5 — Never let the 2.39 letterbox slice a forehead or an eye

**The tell:** a beautiful 16:9 close-up, cropped to 2.39, where the top bar lands across the hero's
eyebrows and the eyes sit 4 px below the bar.

**Why it fails:** a character's eyes are the frame's subject. Any bar that touches them turns a
portrait into a mistake, and the audience cannot un-see it.

**The law:** in the 1920 × 1080 master, the active image is `y ∈ [138, 942]`. The head must clear the
bar by an inset, and the eye line must live in the upper third of the active band (`330–430`). Full
numbers in §1.3. Enforce it at camera-key time, never at delivery.

### 1.2 The overscan law

**Policy floor (non-negotiable):**
- any rotated plate: **× 1.20** minimum, **× 1.25** at 3°–8°, **× 1.30** at 8°–15°;
- any panned plate: **× 1.25**;
- any whip-pan exit: **× 1.30**;
- any 3D plane nearer than depth 0.4, or under a dolly/whip-tilt: **× 1.25**;
- any plate that will be delivered at 2.39 from a 16:9 master: **× 1.20 floor**, because the 2.39 cover
  crop removes **12.5 %** from the top and bottom (`docs/export-presets.md`: 1920 × 1080 cover on
  2560 × 1080 scales ×1.3333 and offsets `y = −180`).

**Why the floor is higher than the geometry requires.** The pure geometric requirement for a rotated
`W × H` plate is `cos θ + (H / W)·sin θ`; at 16:9 and 5° that is only ×1.045. The floor is 1.20–1.30
because four *motion* terms dominate:

| Term | Budget at 1080p, 16:9 |
| --- | --- |
| rotation over the move (3°–8° typical) | 2 %–8 % per side |
| pan travel during the move | `panTravelPx / 960` (a 120 px pan = 12.5 % on one side) |
| smooth-key overshoot past the keyed value | 1 %–3 % |
| delivery crop (2.39 cover) | 12.5 % top + bottom |
| alpha fringe / premultiply rounding | 1 px, ignored |

They add, they do not average. A 5° rotation with a 120 px pan and a 2.39 delivery needs
`1 + 0.08 + 0.125 + 0.02 ≈ 1.22` before you have any margin. Hence 1.20 as the floor and 1.25 as the
default.

**The corner test.** At the shot's mid frame, `editor_preview` with `region` on each of the four
corners, `maxSide: 512`. A corner that is transparent, paper white, or a different plate than its
neighbor is a **FAIL**. Repeat at the first and last frame; overscan failures cluster at the extremes
of smooth keys.

**The white-matte trap.** A cutout with a white matte instead of real alpha will show a white rim the
moment it rotates over a dark plate, even at ×1.40. Overscan cannot fix a matte. Fix the alpha.

### 1.3 The 2.39 safe zone (1920 × 1080 master)

`1920 / 2.39 = 803.3` px of active height, so bars are `(1080 − 803.3) / 2 = 138.3` px.

| Band | y range | Rule |
| --- | --- | --- |
| Top bar | `0 – 138` | Dead black. Nothing but the bar. |
| Top inset | `138 – 168` | Keep-out. Hair, forehead, and titles do not enter. |
| **Eye line** | **`330 – 430`** | Medium close-up target. Never above `y = 210`, never below `y = 520`. |
| Graphic band (top) | `168 – 300` | Title cards and lower-thirds may live here. |
| Graphic band (bottom) | `780 – 912` | Secondary title band. |
| Bottom inset | `912 – 942` | Keep-out. Chin and collar clear it. |
| Bottom bar | `942 – 1080` | Dead black. |

**Enforcement procedure (run before keying the camera):**

1. `editor_timeline {operation:"seek", frame: <shot mid>}`.
2. `editor_preview {view:"canvas", maxSide: 1024, region:{x:0, y:0, width:1920, height:220}}`.
3. Confirm the region contains **no skin, no hair, no eye**. If it does, the framing is wrong — lower
   the subject or pull the camera key, do not move the bar.
4. Repeat with `region:{x:0, y:860, width:1920, height:220}` for the chin.

Bars below are exact for a 1920 × 1080 master. Scale `y` by `canvasHeight / 1080` for other masters.

### 1.4 Preflight gate — nine checks, all must PASS

Run before, during, and after every hero shot.

| # | Gate | How to check | FAIL means |
| --- | --- | --- | --- |
| 1 | No type over a face | `editor_preview` canvas | Text layer's bounds intersect the head box |
| 2 | No yellow, no rainbow | palette scan of `editor_state` + preview | Any text/accent outside §1.1 palette |
| 3 | No wash `> 0.18` | `editor_state` → `crossFlashSettings.wash` | Flash reads as a cut to white |
| 4 | No linear key across a cut | track audit (§1.1 NEVER 3) | Move reads as a slideshow |
| 5 | Overscan ≥ policy | base `scaleX`/`scaleY` of every moving plate | Exposed canvas corner |
| 6 | Four corners clean | `editor_preview` region ×4, at first/mid/last frame | White wedge or plate edge |
| 7 | Eyes inside `330–430` | preview region at the eye line | Bar slices the face |
| 8 | Head clears `168 / 912` | preview region top and bottom | Bar cuts forehead or chin |
| 9 | One reader per property | §4.3 ownership table | Keyfight: a property twitches or snaps back |

---

## 2. The v26 FX surface

| Library | Role | Publishes |
| --- | --- | --- |
| `CinemaFlowPresetLibrary` | The seven director-facing moves (§3) | one history step per call |
| `TensionPresetLibrary` | Four acts on `editor_cinema_flow`: detonation, wing wipe, pop cutout, silhouette flip (§9) | one history step per call |
| `HomelanderVfxLibrary` | Seven graphic-novel plates: sunburst, bars, pillars, flood, 3D title, lightning, laser eyes (§9) | one history step per call |
| `ShutterMotionBlurRenderer` | AE sub-frame shutter blur, including the cut-safe pass inside `editor_export_video_hq` (§8.3) | render only, no document change |
| `Camera3DPresetLibrary` | Real pinhole camera: dolly, orbit, whip-tilt, card flip | one history step per call |
| `TransitionPresetLibrary` | Glitch, film burn, manga shutter, radial erupt, impact zoom, whip pan | one history step per call |
| `ColorGradePresetLibrary` | Eight studio looks as editable adjustment stacks | one history step per call |
| `PuppetPresetLibrary` | Breathing, arm raise, eye widen, cape whip on a pin mesh | one history step per call |
| `ParticleSystem` | Six emitters: sparks, snow, orbs, comic stars, rain, embers | animated `effectAmount` |
| `AudioBeatDetector` | Deterministic beat/drop frames from a WAV | data only, no document change |

**Undo contract.** Every library call is atomic and undoable with one `Undo()`. A failed call changes
nothing. Never try to "repair" a failed library call by hand-keying around it — read state, fix the
precondition (missing depth, locked layer, duration too short), and call again.

**Status of the façade.** `CinemaFlowPresetLibrary` is the v26 director surface. Each of its seven
methods is a thin, opinionated composition of the primitives in this table; on a build where the
façade is not yet linked, use the **native equivalent** column in §3 (identical pixels, identical undo
contract), or drop in the reference implementation in §10. Never invent a parameter that is not in this
book: the libraries validate ranges and will refuse the whole step.

---

## 3. The seven building blocks

All signatures are C# and all frame numbers are **24 fps**. At 30 fps multiply every frame count by
1.25 and re-detect beats with `fps: 30`.

### 3.1 `ApplySpeedGraphFlow` — the only in-shot camera move

```csharp
public static bool ApplySpeedGraphFlow(
    EditorDocument document,
    Guid layerId,
    SpeedFlow flow,            // ZoomIn | ZoomOut | WhipLeft | WhipRight | DollyRise
    int startFrame,
    int durationFrames = 24,
    double intensity = 1.0,    // 0.25 – 1.6
    double overscan = 0.24)    // 0.20 – 0.30
```

Writes a five-key velocity curve sampled from an exponential ease
`e(t) = (e^{k·t} − 1) / (e^k − 1)` with `k = 3.2`, at `t ∈ {0, 0.18, 0.40, 0.68, 1.0}`. The plate is
pre-scaled to `1 + overscan`, so the corners never open. Interpolation is `smooth` on every key; the
curve shape lives in the sample values, not in the interpolation.

| `flow` | id string | start → end | travel | default frames | use it when |
| --- | --- | --- | --- | --- | --- |
| `ZoomIn` | `zoom_in` | `s₀ → s₀·(1 + 0.14·intensity)` | none | 24 | you want pressure without moving the subject |
| `ZoomOut` | `zoom_out` | `s₀·(1 + 0.14·intensity) → s₀` | none | 24 | reveal, breath, release after an impact |
| `WhipLeft` | `whip_left` | — | `x: cx → cx − 0.42W`, `rotation: 0 → −3°` | 12 | a lateral exit you will cut on |
| `WhipRight` | `whip_right` | — | `x: cx → cx + 0.42W`, `rotation: 0 → +3°` | 12 | mirrored exit |
| `DollyRise` | `dolly_rise` | `s₀ → s₀·1.08` | `y: cy → cy − 0.055H`, `rotateX: +7° → 0°` | 48 | **low-angle establishing drift** — the hero shot's opener |

The id strings are the same five tokens in every surface: the enum name in C#, the lowercase id in
MCP arguments, a saved choice, or a menu entry. `dolly_rise` is the one the establishing shot uses;
`zoom_in` and `zoom_out` are the only two that never translate.

| Parameter | Range | Default | Notes |
| --- | --- | --- | --- |
| `intensity` | 0.25–1.6 | 1.0 | scales travel and magnification only; never the duration |
| `overscan` | 0.20–0.30 | 0.24 | baked into the first key; below 0.20 the call is refused |
| `durationFrames` | 4–240 | 24 | below 8 frames the curve is indistinguishable from linear — use a whip instead |

**When not to use it:** across a cut (use 3.2 or 3.3), or on a plate that is already keyed by another
move (§4.3).

**Native equivalent:** `editor_timeline` keyframes at the five sample frames, `interpolation: "smooth"`,
`scaleX`/`scaleY` set to `1 + overscan` at `t = 0`, plus `positionY` / `rotateX` for `DollyRise`.

### 3.2 `ApplyMatchCutZoom` — the seamless exponential zoom match-cut

```csharp
public static bool ApplyMatchCutZoom(
    EditorDocument document,
    Guid outLayerId,
    Guid inLayerId,
    int cutFrame,
    int durationFrames = 18,   // 6 – 40 total, split at the cut
    double expo = 3.2,         // 2.0 – 5.0
    double outZoom = 1.18,     // magnification gained before the cut
    double inEndZoom = 1.00,   // where the incoming plate lands
    double overscan = 0.24)
```

**The three invariants of a match-cut zoom.** All three must hold at `cutFrame`, or the cut reads as a
mistake:

1. **Optical center** — the outgoing plate's magnified point and the incoming plate's magnified point
   land on the *same canvas pixel*. Compute it once and key both plates to it; never eyeball it.
2. **Matched magnification** — `outEndScale == inStartScale`. Not "close." Equal.
3. **Matched velocity class** — the outgoing plate *accelerates into* the cut (`ease-in`, quadratic or
   cubic); the incoming plate *decelerates out of* it (`ease-out`). At the cut both are at peak speed,
   so the derivative is continuous in magnitude even though the picture changes. This is what makes
   the cut invisible: an exponential zoom that lands at zero velocity reads as a stop, not a cut.

| Parameter | Range | Default | Notes |
| --- | --- | --- | --- |
| `expo` | 2.0–5.0 | 3.2 | higher = more violent acceleration at the seam |
| `outZoom` | 1.08–1.90 | 1.18 | **must** equal `inStartScale` |
| `inEndZoom` | 0.94–1.06 | 1.00 | land on 1.0; a landing above 1.0 keeps the plate overscanned |
| split | 1/3 out, 2/3 in | — | `18` frames ≈ 6 out / 12 in |

**Hard rule:** both plates carry `1 + overscan` as their base scale, and `outEndScale` is a *product*
with that base, so the multiplication at the seam is
`outBase × outZoom = inBase × inStartScale`.

**Native equivalent:** `editor_timeline` keys on both layers, outgoing `ease-in` samples, incoming
`ease-out` samples, plus `editor_timeline {operation:"clip"}` so each plate exists only on its side of
the cut.

### 3.3 `ApplyMatchCutWhipPan` — the seamless horizontal whip-pan match-cut

```csharp
public static bool ApplyMatchCutWhipPan(
    EditorDocument document,
    Guid outLayerId,
    Guid inLayerId,
    int cutFrame,
    int durationFrames = 12,   // 8 – 20
    WhipDirection direction,   // Left | Right
    double blurPx = 96,        // 60 – 160
    double overscan = 0.30)
```

Outgoing exits to `±(W + halfWidth + 24)`; incoming enters from the opposite edge and lands on its
center; one `MotionBlur` spike covers the seam for `cutFrame − 1 … cutFrame + 2`.

**The one rule that decides success:** the whip direction must equal the direction the outgoing camera
was already travelling. A whip that reverses the previous pan reads as a bounce. If shot 2 ends with a
rightward drift, shot 3 enters from the left — `direction: Right`.

| Parameter | Range | Default | Notes |
| --- | --- | --- | --- |
| `blurPx` | 60–160 | 96 | `clamp(W × 0.12, 24, 160)`; match it on both plates |
| `durationFrames` | 8–20 | 12 | below 8 the blur spike is one frame and the seam shows |
| `direction` | — | — | must match the preceding move |

**Native equivalent:** `TransitionPresetLibrary.ApplyWhipPanTransition(document, outLayerId,
inLayerId, cutFrame, durationFrames: 10, moveRight: true)` — it writes the whip, the `linear` exit
keys, and the clipped `MotionBlur` spike in one step. Raise `durationFrames` to 12–14 for a heavier
picture, and always give both plates `× 1.30`.

### 3.4 `ApplyParallaxWindowPass` — 3D window or doorway pass-through

```csharp
public static bool ApplyParallaxWindowPass(
    EditorDocument document,
    Guid windowLayerId,      // foreground plate WITH a real transparent aperture
    Guid subjectLayerId,     // depth 1.0
    Guid backgroundLayerId,  // depth 2.5
    int startFrame,
    int durationFrames = 36,
    double nearDepth = 0.30,
    double focalDepth = 1.00,
    double farDepth = 2.50,
    double passStrength = 0.55,  // 0.35 – 0.75
    double apertureBlur = 1.0)   // extra Gaussian on the window only
```

The window plate magnifies by `d / (d − dz)` with `d = 0.30`, so it leaves the frame long before the
subject does — real `1/(depth − dz)` parallax, not a scale tween.

| Requirement | Why |
| --- | --- |
| window plate **must** have a transparent aperture | a card with an opaque hole is a black rectangle sliding over your hero. This is the #1 window-pass failure. |
| plate is `× 1.25` minimum at `t = 0` | the plate's own edge must leave the frame, not stop inside it |
| window depth `0.25 – 0.40` | lower = the plate exits faster and the effect is more violent |
| subject depth exactly `1.00` | the focal plane is where the camera orbits; anything else drifts |
| background depth `2.0 – 3.0` | a background at 1.4 turns the shot into a flat slide |
| `apertureBlur` on the window only | a sharp foreground reads as a graphic; 1–2 px of blur reads as a lens |

**The pass must end on a clean frame:** by the last frame the aperture's inner edge is fully outside
the canvas. Check `editor_preview` at `startFrame + durationFrames − 1`; if the aperture rim is still
visible, extend by 6 frames rather than shrinking the subject.

**Native equivalent:** `Camera3DPresetLibrary.Apply3DDollyPush(document, planes, startFrame,
durationFrames, dollyStrength: 0.55, enableDepthOfField: true)` with
`planes = [(window, 0.30), (subject, 1.0), (background, 2.5)]`, plus a masked `GaussianBlur` on the
window layer for `apertureBlur`.

### 3.5 `ApplyCinemaScopeFinish` — 2.39 letterbox + 35 mm grain + restrained bloom

```csharp
public static bool ApplyCinemaScopeFinish(
    EditorDocument document,
    int startFrame = 0,
    int? endFrame = null,
    double aspect = 2.39,
    double grainAmount = 10,      // 6 – 14  (GrainSettings.Amount, 0–100)
    double grainSize = 1.2,       // 1.0 – 1.8
    double bloomStrength = 0.18,  // 0.12 – 0.25 (BloomSettings.Strength, 0–5)
    double bloomRadius = 64,      // 48 – 96   (1–128)
    double bloomThreshold = 0.82, // 0.78 – 0.90 (0–1)
    bool letterbox = true)
```

Publishes, bottom to top: **bloom → grain → letterbox bars**. That order is the whole point:

- bloom *before* grain, so the grain does not get blurred into mush and the highlights keep their core;
- grain *before* the bars, so the image breathes;
- **bars on top**, so they are dead `#000000` and do not grain, flicker, or bloom. A grained bar is the
  single clearest sign of a fake letterbox.

**Bar geometry** (`barPx = round((H − W / 2.39) / 2)`):

| Master | Active | Bar (each) | Note |
| --- | --- | --- | --- |
| 1920 × 1080 | 1920 × 804 (`y 138–942`) | **138** | the default master for this book |
| 3840 × 2160 | 3840 × 1607 | 277 | 4K master |
| 2560 × 1080 | 2560 × 1071 | **4** | native `cinema_scope` canvas; bars nearly vanish |
| 2048 × 858 | 2048 × 857 | 1 | effectively native |

**Two ways to ship, choose one and never mix:**

| Route | Canvas | How the bar exists | Use when |
| --- | --- | --- | --- |
| **A. Baked bars** | 1920 × 1080 | a two-rectangle plate layer above everything | web / YouTube / AMV uploads, where the player is 16:9 |
| **B. Native scope** | 2560 × 1080 | the canvas itself is 2.39; a 4 px `ComicFrame` polishes the edge | festival/DCP paths, or any player that honors 21:9 |

Route B via native adjustment: `editor_adjustment {kind:"ComicFrame", settings:{comicFrameSettings:
{thickness:4, accentThickness:0, borderColor:{red:0,green:0,blue:0}, accentColor:{red:0,green:0,blue:0},
diagonalSplit:0}}}`.

**Native equivalents:** `Bloom` (`bloomSettings.strength 0.18`, `radius 64`, `threshold 0.82`),
`Grain` (`grainSettings.amount 10`, `size 1.2`, `roughness 45`, fixed `seed`), and the bar plate from
§3.5's SVG or the C# in §5.3.

### 3.6 `ApplyCrimsonEyeGlint` — a tight crimson glint, no screen wash

```csharp
public static bool ApplyCrimsonEyeGlint(
    EditorDocument document,
    Guid subjectLayerId,
    double eyeX,               // document pixels, measured — never guessed
    double eyeY,
    int startFrame,
    int durationFrames = 10,   // 8 – 12
    double radiusPx = 44,      // 36 – 56 (the hot core's radius)
    double rayStrength = 0.62, // 0.45 – 0.70
    double angleDeg = 6,       // 0 – 12, the streak's tilt
    double screenWash = 0.0)   // 0.00 – 0.12, hard ceiling
```

Adds a `Screen`-blended flare texture layer, crimson `#FA0A1F`-family, keyed for a 2-frame attack and
a 6–8 frame decay. `screenWash` above `0.12` is refused: that parameter exists to be zero.

**The texture-size trap.** The native `eyeFlare` MCP preset defaults `width` to **40 % of the canvas**
(`0.4 × 1920 = 768 px`). That is a face-sized white wash — the exact failure in NEVER 2. Always pass
`width` explicitly, from the radius:

`width ≈ 10 × radiusPx` → a 44 px core needs `width ≈ 440`, not 768, not 1920.

| radiusPx | `width` | reads as |
| --- | --- | --- |
| 36 | 360 | subtle key-light catch (long lens, wide shot) |
| **44** | **440** | **default; medium close-up** |
| 56 | 560 | extreme close-up only |

**Measuring the eye (never eyeball):**

1. `editor_timeline {operation:"seek", frame: <glint frame>}`.
2. `editor_preview {view:"layer", layerId:<hero>, maxSide:1024}`. Note the preview's `width`.
3. Read the eye's hot pixel in preview coordinates: `(px, py)`.
4. Convert: `eyeX = px × documentWidth / previewWidth`, same for `Y`. Rounding to 1 px is fine; a
   4 px error puts the glow on the eyelid.

**One eye, not two.** Two glints make the character look like a robot and doubles the wash. Glint the
key-light eye only, on the frame the head settles.

**Duration shape:** opacity `0 @ f0`, `1.0 @ f0+2` (`linear`), `0.85 @ f0+4` (`smooth`),
`0 @ f0+10` (`smooth`).

**Native equivalent:** `EyeFlarePreset.Add(document, "Crimson Glint", new PointD(eyeX, eyeY),
width: 440, clip: (startFrame, startFrame + 10), red: 0.98, green: 0.04, blue: 0.12, angleDeg: 6,
rayStrength: 0.62)` — `Screen` blend, clipped, one undo step.

**Never** use `laserEyeBurst` for a glint. It adds a beam, and a beam is a music-video cliché that
also breaks the 2.39 safe zone.

### 3.7 `ApplyBeatPulseChain` — refined micro pumps + alternating subtle Dutch tilt

```csharp
public static bool ApplyBeatPulseChain(
    EditorDocument document,
    Guid layerId,
    IReadOnlyList<AudioBeatDetector.BeatMarker> beats,
    double baseScale = 1.00,
    double pumpPeak = 1.028,     // 1.025 – 1.035
    double dropPeak = 1.045,     // 1.040 – 1.055, only where IsDrop
    int settleFrames = 4,        // 3 – 6
    double tiltDeg = 0.55,       // 0.35 – 0.80, alternating sign, drops only
    int tiltHoldFrames = 2,
    int minGapFrames = 6)
```

**The number that separates AMV from ad:** an AMV pump is **2.5 %–3.5 %**. A television ad pump is
**15 %** and it lands on every beat, which makes the frame throb like a speaker cone. If your pump is
visible as a pump, it is too big.

| Element | Spec | Why |
| --- | --- | --- |
| pump on every beat | `1.028` | felt, not seen |
| pump on `IsDrop` beats | `1.045` | the only place a larger move is allowed |
| attack | base key at `b − 1`, `linear` | one frame of snap; without it the "hit" ramps in and dies |
| settle | `b + 4`, `smooth` | exponential settle, never a bounce |
| Dutch tilt | `±0.55°`, drops only, hold 2 frames | alternating signs across drops; consecutive beats would strobe |
| minimum gap | 6 frames | below that, two pumps merge into one long wobble |

**Native detection.** `AudioBeatDetector.DetectFromWav(wavPath, fps: 24, maxFrames: 300,
minGapSeconds: 0.22)` returns `BeatMarker(Frame, Seconds, Strength, IsDrop)`. `IsDrop` is the downbeat
— key tilts off it, never off `Strength` thresholds you invented.

**Native equivalent:** `VfxPresetLibrary.ApplyBeatZoomPump(document, layerId, beatFrames, peakScale:
1.028, settleFrames: 4, baseScale: 1.0)` for the pumps (its default `1.14` is an ad value — always
override), then `editor_timeline` rotation keys for the alternating tilt.

---

## 4. Timing grammar

### 4.1 The beat grid

| Feel | Beat spacing @24 fps | Pump | Cut rhythm |
| --- | --- | --- | --- |
| Ballad / build | 20–26 frames | none | hold 40–72 |
| Standard AMV | 12 frames (120 BPM at 24 fps) | 1.028 | cut every 12 or 24 |
| Action peak | 6–8 frames | 1.028, drops 1.045 | cut every 6 or 8, never odd |
| Impact hit | 4 frames hold | 1.045 + `ApplyImpactFlashCut` | one frame of black, then land |

Cut only on a **beat frame, a drop frame, or a musical phrase boundary**. A cut 3 frames off a beat
reads as a lag, not as syncopation.

### 4.2 Frame budgets

| Shot type | Minimum | Default | Maximum |
| --- | --- | --- | --- |
| Establishing drift | 36 | 48 | 72 |
| Match-cut zoom (both halves) | 12 | 18 | 40 |
| Whip pan (both halves) | 8 | 12 | 20 |
| Hero hold with cape + embers | 48 | 72 | 96 |
| Window pass | 24 | 36 | 48 |
| 3-plane dolly | 36 | 54 | 84 |
| Scope finish hold | 30 | 60 | 120 |
| Title card | 10 | 14 | 18 |

A hero shot shorter than 48 frames has no time to establish depth; the cape and embers will read as
noise. A hero shot longer than 96 frames needs a second internal beat or it sags.

### 4.3 Property ownership — one writer per property

Two systems writing the same property on the same layer is the most common *invisible* bug: the track
looks fine, then the pump snaps the scale back to 1.0 mid-shot.

| Property | Allowed writer in a hero shot | Never also written by |
| --- | --- | --- |
| `scaleX` / `scaleY` | `ApplyBeatPulseChain` (or the camera move, if no pump) | camera drift, dolly, whips |
| `positionX` / `positionY` | camera move / camera library | pump |
| `rotation` | `ApplyBeatPulseChain` tilt, or 3D library | both |
| `rotateX` / `rotateY` | camera library | any 2D move |
| `opacity` | the glint layer, flash layers | the hero |
| `effectAmount` | effect animation (particles, cloth) | anything else |

If you need both a drift and a pump, the drift owns `position` and the pump owns `scale`. That is why
every shot in §5 is built that way.

---

## 5. The six-shot replica blueprint

Canvas **1920 × 1080**, **24 fps**, **300 frames** (12.5 s). Baked 2.39 bars (Route A, §3.5).
Below, `{{BG}}`, `{{MID}}`, `{{HERO}}`, `{{WINDOW}}`, `{{FG}}` are layer UUIDs from
`editor_state` — substitute the real values; placeholders are not valid arguments.

### 5.1 Shot sheet

| # | Shot | Frames | In → Out | Move | Signature FX |
| --- | --- | --- | --- | --- | --- |
| 1 | Low-angle drift | 0–47 | 0 → 48 | `DollyRise` (2 plates, depths 2.5 / 1.6) | faint embers at 25 % |
| 2 | Match-cut zoom | 48–77 | 48 → 78 | `ApplyMatchCutZoom` into the hero | motion-blur seam |
| 3 | Multi-plane hero | 78–149 | 78 → 150 | drift (`position`) + `ApplyBeatPulseChain` (`scale`, `rotation`) | cape breeze, bokeh embers, `ApplyCrimsonEyeGlint` |
| 4 | Window pass-through | 150–185 | 150 → 186 | `ApplyParallaxWindowPass` | aperture DoF |
| 5 | 3-plane 3D dolly | 186–239 | 186 → 240 | `Apply3DDollyPush` (0.35, DoF) | focus rack, background blur |
| 6 | Scope finish | 240–299 | 240 → 300 | `ZoomOut` 1.212 → 1.190 (settle) | grade 0.30 + `ApplyCinemaScopeFinish` |

### 5.2 Layer stack (bottom → top) and depth

| # | Layer | Depth | Blend | Role |
| --- | --- | --- | --- | --- |
| 0 | `{{BG}}` sky plate | 2.5 | Normal | slow drift only |
| 1 | `{{MID}}` city plate | 1.6 | Normal | 1.56 × the BG's screen travel |
| 2 | `{{HERO}}` subject | 1.00 | Normal | plus its clipped `ClothWave` cape pass, not a separate layer |
| 3 | `{{WINDOW}}` aperture plate | 0.30 | Normal | foreground, real alpha hole |
| 4 | `{{FG}}` grate / crowd silhouette | 0.35 | Normal | reintroduced in shot 5 |
| 5 | embers `ParticleSystem` | — | Additive | Preset 5, in front |
| 6 | `Crimson Glint` flare | — | Screen | one eye, shot 3 only |
| 7 | grade folder | — | Normal | three rows @ 0.30 folder opacity |
| 8 | bloom + grain + bars | — | Normal | `ApplyCinemaScopeFinish` order |
| 9 | title card (optional) | — | Normal | graphic band only, 14 frames on a drop |

### 5.3 C# — copy-paste score and director

Two files. `ReplicaScore.cs` is pure data and always compiles. `ReplicaDirector.cs` calls the v26
façade; on a build without it, every call in the file has a one-line native equivalent in the comment
above it.

```csharp
// ReplicaScore.cs — Compositor.Core.Samples
namespace Compositor.Core.Samples;

/// <summary>The six-shot score as data: no document access, so it can be unit-tested alone.</summary>
public static class ReplicaScore
{
    public const int Width = 1920;
    public const int Height = 1080;
    public const int Fps = 24;
    public const int TotalFrames = 300;

    /// <summary>2.39 active height and bar height for the 1920 × 1080 master.</summary>
    public const int ActiveHeight = 804;
    public const int BarPx = 138;

    public readonly record struct Shot(
        string Name, int In, int Out, double Overscan, int Depth);

    public static readonly Shot[] Shots =
    [
        new("low_angle_drift",   0,   48, 1.24, 2),
        new("match_cut_zoom",   48,   78, 1.24, 1),
        new("multi_plane_hero", 78,  150, 1.20, 1),
        new("window_pass",     150,  186, 1.30, 3),
        new("dolly_3_plane",   186,  240, 1.25, 2),
        new("scope_finish",    240,  300, 1.20, 1),
    ];

    /// <summary>Depths for the three-plane camera: near, focal, far.</summary>
    public static readonly double[] Depths = [0.30, 1.00, 2.50];

    /// <summary>Safe-zone bands (§1.3). Any head or type outside these fails the preflight gate.</summary>
    public static readonly (int Top, int Bottom) TopBand = (168, 300);
    public static readonly (int Top, int Bottom) EyeBand = (330, 430);
    public static readonly (int Top, int Bottom) BottomBand = (780, 912);
}
```

```csharp
// ReplicaDirector.cs — Compositor.Core.Samples
using System.Text.Json.Nodes;

namespace Compositor.Core.Samples;

/// <summary>
/// Builds the six-shot AMV replica on an open document. Every shot is one or two undoable steps.
/// Reviewed against the public Core surface; not compiled in the session that wrote this cookbook.
/// </summary>
public static class ReplicaDirector
{
    // ---------------------------------------------------------------- command helpers

    private static Guid? Cmd(EditorDocument doc, string tool, JsonObject args) =>
        EditorAutomation.Apply(doc, tool, args);

    private static void Key(EditorDocument doc, Guid layer, int frame, string interpolation,
        JsonObject values) =>
        Cmd(doc, "editor_timeline", new JsonObject
        {
            ["operation"] = "keyframe",
            ["layerId"] = layer.ToString(),
            ["frame"] = frame,
            ["interpolation"] = interpolation,
            ["values"] = values,
        });

    private static void Clip(EditorDocument doc, Guid layer, int inFrame, int outFrame) =>
        Cmd(doc, "editor_timeline", new JsonObject
        {
            ["operation"] = "clip",
            ["layerId"] = layer.ToString(),
            ["inFrame"] = inFrame,
            ["outFrame"] = outFrame,
        });

    private static JsonObject Values(params (string Property, double Value)[] pairs)
    {
        var values = new JsonObject();
        foreach (var (property, value) in pairs) values[property] = value;
        return values;
    }

    private static Guid? Adjustment(EditorDocument doc, string kind, JsonObject settings) =>
        Cmd(doc, "editor_adjustment", new JsonObject
        {
            ["kind"] = kind,
            ["settings"] = settings,
        });

    // ---------------------------------------------------------------- 0. session

    public static void PrepareTimeline(EditorDocument doc) =>
        Cmd(doc, "editor_timeline", new JsonObject
        {
            ["operation"] = "settings",
            ["durationFrames"] = ReplicaScore.TotalFrames,
            ["framesPerSecond"] = ReplicaScore.Fps,
            ["loop"] = true,
        });

    // ---------------------------------------------------------------- 1. low-angle drift

    /// <summary>
    /// Shot 1: a DollyRise on two plates. BG at depth 2.5 travels 0.40 × the camera; MID at 1.6
    /// travels 0.625 × — so MID moves 1.56 × as far on screen and the frame reads as 2.5D.
    /// </summary>
    public static void Shot1LowAngleDrift(EditorDocument doc, Guid background, Guid mid)
    {
        // CinemaFlowPresetLibrary.ApplySpeedGraphFlow(doc, background, SpeedFlow.DollyRise, 0, 48, 1.0, 0.24);
        DriftRise(doc, background, 0, 48, baseScale: 1.24, y0: 556, y1: 512,
            peakScale: 1.34, rotateX0: 7.0, rotateX1: 2.0);
        // CinemaFlowPresetLibrary.ApplySpeedGraphFlow(doc, mid, SpeedFlow.DollyRise, 0, 48, 1.0, 0.20);
        DriftRise(doc, mid, 0, 48, baseScale: 1.20, y0: 560, y1: 491,
            peakScale: 1.357, rotateX0: 7.0, rotateX1: 2.0);

        Clip(doc, background, 0, 48);
        Clip(doc, mid, 0, 48);
        Embers(doc, strength: 25, count: 40, size: 6, clip: (0, 48));
    }

    /// <summary>Exponential-ease rise: five samples of e(t) = (e^{3.2t} − 1) / (e^{3.2} − 1).</summary>
    private static void DriftRise(EditorDocument doc, Guid layer, int start, int frames,
        double baseScale, double y0, double y1, double peakScale, double rotateX0, double rotateX1)
    {
        double[] t = [0.0, 0.18, 0.40, 0.68, 1.0];
        double[] e = [0.0, 0.0331, 0.1104, 0.3319, 1.0];
        for (int i = 0; i < t.Length; i++)
        {
            int frame = start + (int)Math.Round(t[i] * frames);
            double scale = baseScale + (peakScale - baseScale) * e[i];
            double y = y0 + (y1 - y0) * e[i];
            double rotateX = rotateX0 + (rotateX1 - rotateX0) * e[i];
            Key(doc, layer, frame, "smooth", Values(
                ("positionY", y), ("scaleX", scale), ("scaleY", scale), ("rotateX", rotateX)));
        }
    }

    // ---------------------------------------------------------------- 2. match-cut zoom

    /// <summary>
    /// Shot 2: exponential zoom into the cut at frame 78. Outgoing accelerates (ease-in cubic),
    /// incoming decelerates (ease-out cubic); magnification is equal at the seam (1.50 == 1.50).
    /// </summary>
    public static void Shot2MatchCutZoom(EditorDocument doc, Guid outgoing, Guid incoming, int cutFrame)
    {
        // CinemaFlowPresetLibrary.ApplyMatchCutZoom(doc, outgoing, incoming, cutFrame, 18, 3.2, 1.10, 1.00, 0.24);
        const double seamScale = 1.50;
        double start = 1.357;                       // outgoing's scale at the end of shot 1
        Key(doc, outgoing, cutFrame - 30, "smooth", Values(("scaleX", start), ("scaleY", start)));
        Key(doc, outgoing, cutFrame - 22, "smooth", Values(("scaleX", 1.362), ("scaleY", 1.362)));
        Key(doc, outgoing, cutFrame - 13, "smooth", Values(("scaleX", 1.388), ("scaleY", 1.388)));
        Key(doc, outgoing, cutFrame - 6,  "smooth", Values(("scaleX", 1.441), ("scaleY", 1.441)));
        Key(doc, outgoing, cutFrame - 1,  "smooth", Values(("scaleX", seamScale), ("scaleY", seamScale), ("positionY", 470.0)));
        Clip(doc, outgoing, 48, cutFrame);

        Key(doc, incoming, cutFrame,     "linear", Values(("scaleX", seamScale), ("scaleY", seamScale)));
        Key(doc, incoming, cutFrame + 4, "smooth", Values(("scaleX", 1.195), ("scaleY", 1.195)));
        Key(doc, incoming, cutFrame + 8, "smooth", Values(("scaleX", 1.050), ("scaleY", 1.050)));
        Key(doc, incoming, cutFrame + 12, "smooth", Values(("scaleX", 1.020), ("scaleY", 1.020)));
        Key(doc, incoming, cutFrame + 18, "smooth", Values(("scaleX", 1.000), ("scaleY", 1.000)));
        Clip(doc, incoming, cutFrame, 150);
    }

    // ---------------------------------------------------------------- 3. multi-plane hero

    /// <summary>
    /// Shot 3: cape breeze (ClothWave amplitude 10), restrained bokeh embers (Preset 5, 75, size 7),
    /// one crimson eye glint, then the beat chain owns scale and rotation while the drift owns position.
    /// </summary>
    public static void Shot3MultiPlaneHero(
        EditorDocument doc, Guid hero, Guid background, double eyeX, double eyeY,
        IReadOnlyList<AudioBeatDetector.BeatMarker> beats)
    {
        // --- cape breeze. The billow preset is the ONLY writer that clips the wave to the hero.
        // A bare ClothWave adjustment is a composite pass: it would ripple the sky in that band too.
        var wave = VfxPresetLibrary.ApplyHeroFloatBillow(doc, hero, amplitude: 10); // 8–12
        if (wave is not null)
        {
            // Narrow the band to the cape and slow the cloth: a breeze, not a flag.
            Cmd(doc, "editor_adjustment", new JsonObject
            {
                ["layerId"] = wave.Id.ToString(),
                ["kind"] = "ClothWave",
                ["settings"] = new JsonObject
                {
                    ["clothWaveSettings"] = new JsonObject
                    {
                        ["amplitude"] = 10.0,
                        ["frequencyX"] = 2.4,
                        ["frequencyY"] = 3.0,
                        ["speed"] = 2.6,
                        ["maskStartY"] = 0.52,   // below the chin: the face never wobbles
                        ["maskEndY"] = 1.00,
                        ["verticalRatio"] = 0.50,
                    },
                },
            });
            Clip(doc, wave.Id, 78, 150);
        }

        // --- restrained bokeh embers: Preset 5, Count 60–90, Size 6–8
        Embers(doc, strength: 55, count: 75, size: 7, clip: (78, 150));

        // --- one crimson glint, measured coordinates, 440 px texture (not the 768 px default).
        // EyeFlarePreset is the C# route; editor_motion_effects is an app-side tool, so a Core
        // driver must not route through it (EditorAutomation refuses it outside a live editor).
        var glint = EyeFlarePreset.Add(doc, "Crimson Glint", new PointD(eyeX, eyeY), width: 440,
            clip: (100, 112), red: 0.98, green: 0.04, blue: 0.12, angleDeg: 6, rayStrength: 0.62);
        Clip(doc, glint.Id, 100, 112);
        Key(doc, glint.Id, 100, "linear", Values(("opacity", 0.0)));
        Key(doc, glint.Id, 102, "linear", Values(("opacity", 1.0)));
        Key(doc, glint.Id, 104, "smooth", Values(("opacity", 0.85)));
        Key(doc, glint.Id, 110, "smooth", Values(("opacity", 0.0)));

        // --- position drift (the pump must NOT own position)
        Key(doc, hero, 78,  "smooth", Values(("positionY", 540.0)));
        Key(doc, hero, 114, "smooth", Values(("positionY", 530.0)));
        Key(doc, hero, 149, "smooth", Values(("positionY", 524.0)));

        // --- beat chain owns scale + rotation
        BeatPulseChain(doc, hero, beats, 1.028, 1.045, settleFrames: 4, tiltDeg: 0.55);
    }

    // ---------------------------------------------------------------- 4. window pass-through

    /// <summary>
    /// Shot 4: the aperture plate (depth 0.30) magnifies by 0.30 / (0.30 − dz) and leaves frame;
    /// the background (2.5) barely breathes.
    /// </summary>
    public static void Shot4WindowPass(EditorDocument doc, Guid window, Guid hero, Guid background)
    {
        // CinemaFlowPresetLibrary.ApplyParallaxWindowPass(doc, window, hero, background, 150, 36, 0.30, 1.0, 2.5, 0.55, 1.0);
        Key(doc, window, 150, "smooth", Values(("scaleX", 1.25), ("scaleY", 1.25), ("positionY", 540.0)));
        Key(doc, window, 158, "smooth", Values(("scaleX", 1.28), ("scaleY", 1.28), ("positionY", 548.0)));
        Key(doc, window, 166, "smooth", Values(("scaleX", 1.38), ("scaleY", 1.38), ("positionY", 566.0)));
        Key(doc, window, 174, "smooth", Values(("scaleX", 1.78), ("scaleY", 1.78), ("positionY", 596.0)));
        Key(doc, window, 181, "smooth", Values(("scaleX", 2.62), ("scaleY", 2.62), ("positionY", 640.0)));
        Key(doc, window, 185, "smooth", Values(("scaleX", 3.30), ("scaleY", 3.30), ("positionY", 676.0)));
        Clip(doc, window, 150, 186);

        // The aperture alone gets a little blur so the foreground reads as a lens, not a cutout.
        var near = Adjustment(doc, "GaussianBlur", new JsonObject { ["blurRadius"] = 1.5 });
        if (near is { } nearId) Clip(doc, nearId, 150, 186);

        // Hands over at 1.030: that is exactly where the last beat settled in shot 3.
        Key(doc, hero, 150, "smooth", Values(("positionY", 524.0), ("scaleX", 1.030), ("scaleY", 1.030)));
        Key(doc, hero, 186, "smooth", Values(("positionY", 538.0), ("scaleX", 1.02), ("scaleY", 1.02)));
        Key(doc, background, 150, "smooth", Values(("positionY", 600.0), ("scaleX", 1.30), ("scaleY", 1.30)));
        Key(doc, background, 186, "smooth", Values(("positionY", 588.0), ("scaleX", 1.33), ("scaleY", 1.33)));
    }

    // ---------------------------------------------------------------- 5. 3-plane dolly with DoF

    /// <summary>
    /// Shot 5: real pinhole dolly over near / focal / far. DoF blurs every plane more than 0.12
    /// off the focal plane, so the far city goes soft as the camera closes.
    /// </summary>
    public static void Shot5Dolly(EditorDocument doc, Guid foreground, Guid hero, Guid background)
    {
        var planes = new (Guid LayerId, double DepthZ)[]
        {
            (foreground, 0.30),
            (hero, 1.00),
            (background, 2.50),
        };
        Camera3DPresetLibrary.Apply3DDollyPush(doc, planes, startFrame: 186,
            durationFrames: 54, dollyStrength: 0.35, enableDepthOfField: true);

        Clip(doc, foreground, 186, 240);
        Clip(doc, hero, 186, 240);
        Clip(doc, background, 186, 240);
    }

    // ---------------------------------------------------------------- 6. scope finish

    /// <summary>
    /// Shot 6: teal &amp; orange at 0.30 (folder opacity == strength), then bloom → grain → bars.
    /// </summary>
    public static void Shot6ScopeFinish(EditorDocument doc, Guid hero)
    {
        // CinemaFlowPresetLibrary.ApplyCinemaScopeFinish(doc, 240, 300);
        ColorGradePresetLibrary.Apply(doc, "teal_orange_blockbuster", 240, 300, strength: 0.30);

        // Bloom, restrained: 0.18 strength, radius 64, threshold 0.82 (never a glowing halo on skin).
        var bloom = Adjustment(doc, "Bloom", new JsonObject
        {
            ["bloomSettings"] = new JsonObject
            {
                ["strength"] = 0.18,
                ["radius"] = 64.0,
                ["threshold"] = 0.82,
            },
        });
        if (bloom is { } bloomId) Clip(doc, bloomId, 240, 300);

        // 35 mm grain, fixed seed so every render matches.
        var grain = Adjustment(doc, "Grain", new JsonObject
        {
            ["grainSettings"] = new JsonObject
            {
                ["amount"] = 10.0,
                ["size"] = 1.2,
                ["roughness"] = 45.0,
                ["seed"] = 0x0C69_2B01u,
            },
        });
        if (grain is { } grainId) Clip(doc, grainId, 240, 300);

        // 2.39 bars on TOP of bloom and grain, so they stay dead black. Finish the import batch
        // first: opening an automation edit while an import is pending is not a supported overlap.
        Guid barId;
        using (var import = doc.BeginFileImport())
            barId = import.AddImage(ScopeBars(ReplicaScore.Width, ReplicaScore.Height,
                ReplicaScore.BarPx), "Scope Bars 2.39").Id;

        Clip(doc, barId, 0, ReplicaScore.TotalFrames);
        Cmd(doc, "editor_layer_reorder", new JsonObject
        {
            ["layerId"] = barId.ToString(),
            ["position"] = "top",
        });

        // A 2-frame settle on the last beat, then hold still. Stillness is the ending. The scale
        // picks up exactly where the dolly left it (1.212) so no property snaps at the cut.
        Key(doc, hero, 240, "smooth", Values(("scaleX", 1.212), ("scaleY", 1.212)));
        Key(doc, hero, 268, "smooth", Values(("scaleX", 1.190), ("scaleY", 1.190)));
    }

    // ---------------------------------------------------------------- shared pieces

    /// <summary>Restrained bokeh embers: Preset 5, low strength, additive, crimson-to-amber life.</summary>
    private static Guid? Embers(EditorDocument doc, double strength, int count, double size,
        (int In, int Out) clip)
    {
        var embers = Adjustment(doc, "ParticleSystem", new JsonObject
        {
            ["particleSystemSettings"] = new JsonObject
            {
                ["preset"] = 5,             // embers
                ["strength"] = strength,    // 25 establishing, 55 hero — never 100
                ["count"] = count,          // 60–90 in a hero shot
                ["size"] = size,            // 6–8 px
                ["emitterX"] = 0.50,
                ["emitterY"] = 0.82,
                ["spreadX"] = 0.46,
                ["spreadY"] = 0.18,
                ["speed"] = 140.0,
                ["directionDeg"] = -90.0,
                ["coneDeg"] = 55.0,
                ["gravity"] = -40.0,        // negative: they float up
                ["turbulence"] = 30.0,
                ["lifeSeconds"] = 3.2,
                ["glow"] = 0.55,
                ["additive"] = true,
                ["colorStart"] = new JsonObject { ["red"] = 1.0, ["green"] = 0.55, ["blue"] = 0.20 },
                ["colorEnd"] = new JsonObject { ["red"] = 0.86, ["green"] = 0.10, ["blue"] = 0.12 },
                ["seed"] = 20261203u,
            },
        });
        if (embers is { } id) Clip(doc, id, clip.In, clip.Out);
        return embers;
    }

    /// <summary>
    /// Refined pump chain: base key one frame before each beat (linear snap), peak on the beat,
    /// exponential settle four frames later. Dutch tilt on drops only, alternating sign.
    /// </summary>
    private static void BeatPulseChain(EditorDocument doc, Guid layer,
        IReadOnlyList<AudioBeatDetector.BeatMarker> beats,
        double pumpPeak, double dropPeak, int settleFrames, double tiltDeg)
    {
        int last = -100, tiltSign = 1;
        foreach (var beat in beats.OrderBy(b => b.Frame))
        {
            if (beat.Frame - last < 6) continue;
            last = beat.Frame;
            double peak = beat.IsDrop ? dropPeak : pumpPeak;

            Key(doc, layer, beat.Frame - 1, "linear", Values(("scaleX", 1.0), ("scaleY", 1.0)));
            Key(doc, layer, beat.Frame, "smooth", Values(("scaleX", peak), ("scaleY", peak)));
            Key(doc, layer, beat.Frame + settleFrames, "smooth", Values(("scaleX", 1.0), ("scaleY", 1.0)));

            if (!beat.IsDrop) continue;
            double tilt = tiltDeg * tiltSign;
            tiltSign = -tiltSign;
            Key(doc, layer, beat.Frame, "linear", Values(("rotation", tilt)));
            Key(doc, layer, beat.Frame + 2, "smooth", Values(("rotation", tilt)));
            Key(doc, layer, beat.Frame + 2 + settleFrames, "smooth", Values(("rotation", 0.0)));
        }
    }

    /// <summary>The 2.39 letterbox plate: two opaque bands, everything between them transparent.</summary>
    private static Surface ScopeBars(int width, int height, int barPx)
    {
        var image = new Surface(width, height);
        Array.Clear(image.Pixels);
        for (int y = 0; y < height; y++)
        {
            bool inBar = y < barPx || y >= height - barPx;
            if (!inBar) continue;
            int row = y * image.Stride;
            for (int x = 0; x < width; x++)
            {
                int p = row + x * 4;
                image.Pixels[p] = 0;
                image.Pixels[p + 1] = 0;
                image.Pixels[p + 2] = 0;
                image.Pixels[p + 3] = 255;
            }
        }
        return image;
    }

    // ---------------------------------------------------------------- the reel

    public static void Build(EditorDocument doc, Guid background, Guid mid, Guid hero, Guid foreground,
        Guid window, double eyeX, double eyeY, string wavPath)
    {
        PrepareTimeline(doc);
        var beats = AudioBeatDetector.DetectFromWav(wavPath, fps: ReplicaScore.Fps,
            maxFrames: ReplicaScore.TotalFrames, minGapSeconds: 0.22);

        Shot1LowAngleDrift(doc, background, mid);
        Shot2MatchCutZoom(doc, mid, hero, cutFrame: 78);
        Shot3MultiPlaneHero(doc, hero, background, eyeX, eyeY, beats);
        Shot4WindowPass(doc, window, hero, background);
        Shot5Dolly(doc, foreground, hero, background);
        Shot6ScopeFinish(doc, hero);
    }
}
```

### 5.4 MCP batch JSON — per shot

The outer envelope for every call below. `editor_batch` takes **1–32 commands**; imports are **not**
allowed inside a batch, so plates are imported first as standalone calls. `$alias` resolves to a layer
created earlier *in the same batch*.

```json
{
  "tool": "editor_batch",
  "arguments": {
    "appPid": 12345,
    "documentToken": "<token from the latest editor_state>",
    "revision": 42,
    "commands": [ ]
  }
}
```

#### Shot 0 — import the plates (standalone, outside any batch)

Five separate calls, shown as one array for readability. They are **not** a batch: `editor_batch`
refuses imports, and each call advances the revision, so send them one at a time and re-read state
between them.

```json
[
  { "tool": "editor_layer_import", "arguments": { "appPid": 12345, "documentToken": "<token>", "revision": 42, "path": "C:\\work\\plates\\bg_sky.png",  "name": "BG Sky" } },
  { "tool": "editor_layer_import", "arguments": { "appPid": 12345, "documentToken": "<token>", "revision": 43, "path": "C:\\work\\plates\\mid_city.png","name": "MID City" } },
  { "tool": "editor_layer_import", "arguments": { "appPid": 12345, "documentToken": "<token>", "revision": 44, "path": "C:\\work\\plates\\hero.png",    "name": "HERO" } },
  { "tool": "editor_layer_import", "arguments": { "appPid": 12345, "documentToken": "<token>", "revision": 45, "path": "C:\\work\\plates\\window_ap.png","name": "WINDOW" } },
  { "tool": "editor_layer_import", "arguments": { "appPid": 12345, "documentToken": "<token>", "revision": 46, "path": "C:\\work\\plates\\fg_grate.png", "name": "FG Grate" } }
]
```

`WINDOW` **must** have a transparent aperture. Verify with `editor_preview {view:"layer"}`: the hole
has to be transparent, not black.

#### Shot 1 — low-angle drift, 0–47

```json
{
  "tool": "editor_batch",
  "arguments": {
    "appPid": 12345, "documentToken": "<token>", "revision": 47,
    "commands": [
      { "tool": "editor_timeline", "arguments": { "operation": "settings", "durationFrames": 300, "framesPerSecond": 24, "loop": true } },

      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{BG}}", "frame": 0,  "interpolation": "smooth", "values": { "positionY": 556, "scaleX": 1.24,  "scaleY": 1.24,  "rotateX": 7.0 } } },
      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{BG}}", "frame": 9,  "interpolation": "smooth", "values": { "positionY": 554, "scaleX": 1.243, "scaleY": 1.243, "rotateX": 6.8 } } },
      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{BG}}", "frame": 19, "interpolation": "smooth", "values": { "positionY": 551, "scaleX": 1.251, "scaleY": 1.251, "rotateX": 6.4 } } },
      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{BG}}", "frame": 33, "interpolation": "smooth", "values": { "positionY": 541, "scaleX": 1.273, "scaleY": 1.273, "rotateX": 5.3 } } },
      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{BG}}", "frame": 47, "interpolation": "smooth", "values": { "positionY": 512, "scaleX": 1.340, "scaleY": 1.340, "rotateX": 2.0 } } },

      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{MID}}", "frame": 0,  "interpolation": "smooth", "values": { "positionY": 560, "scaleX": 1.20,  "scaleY": 1.20,  "rotateX": 7.0 } } },
      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{MID}}", "frame": 9,  "interpolation": "smooth", "values": { "positionY": 558, "scaleX": 1.204, "scaleY": 1.204, "rotateX": 6.8 } } },
      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{MID}}", "frame": 19, "interpolation": "smooth", "values": { "positionY": 552, "scaleX": 1.213, "scaleY": 1.213, "rotateX": 6.4 } } },
      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{MID}}", "frame": 33, "interpolation": "smooth", "values": { "positionY": 537, "scaleX": 1.244, "scaleY": 1.244, "rotateX": 5.3 } } },
      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{MID}}", "frame": 47, "interpolation": "smooth", "values": { "positionY": 491, "scaleX": 1.357, "scaleY": 1.357, "rotateX": 2.0 } } },

      { "tool": "editor_timeline", "arguments": { "operation": "clip", "layerId": "{{BG}}",  "inFrame": 0, "outFrame": 48 } },
      { "tool": "editor_timeline", "arguments": { "operation": "clip", "layerId": "{{MID}}", "inFrame": 0, "outFrame": 48 } },

      { "tool": "editor_adjustment", "as": "embers1", "arguments": { "kind": "ParticleSystem", "settings": { "particleSystemSettings": { "preset": 5, "strength": 25, "count": 40, "size": 6, "emitterY": 0.85, "spreadX": 0.45, "spreadY": 0.15, "speed": 120, "directionDeg": -90, "gravity": -40, "turbulence": 30, "lifeSeconds": 3.0, "glow": 0.5, "additive": true, "colorStart": { "red": 1.0, "green": 0.55, "blue": 0.20 }, "colorEnd": { "red": 0.86, "green": 0.10, "blue": 0.12 }, "seed": 20261203 } } } },
      { "tool": "editor_timeline", "arguments": { "operation": "clip", "layerId": "$embers1", "inFrame": 0, "outFrame": 48 } }
    ]
  }
}
```

#### Shot 2 — match-cut zoom, 48–77, cut at 78

```json
{
  "tool": "editor_batch",
  "arguments": {
    "appPid": 12345, "documentToken": "<new token>", "revision": 48,
    "commands": [
      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{MID}}", "frame": 48, "interpolation": "smooth", "values": { "scaleX": 1.357, "scaleY": 1.357 } } },
      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{MID}}", "frame": 56, "interpolation": "smooth", "values": { "scaleX": 1.362, "scaleY": 1.362 } } },
      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{MID}}", "frame": 65, "interpolation": "smooth", "values": { "scaleX": 1.388, "scaleY": 1.388 } } },
      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{MID}}", "frame": 72, "interpolation": "smooth", "values": { "scaleX": 1.441, "scaleY": 1.441 } } },
      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{MID}}", "frame": 77, "interpolation": "smooth", "values": { "scaleX": 1.500, "scaleY": 1.500, "positionY": 470 } } },
      { "tool": "editor_timeline", "arguments": { "operation": "clip", "layerId": "{{MID}}", "inFrame": 48, "outFrame": 78 } },

      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{HERO}}", "frame": 78, "interpolation": "linear", "values": { "scaleX": 1.500, "scaleY": 1.500 } } },
      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{HERO}}", "frame": 82, "interpolation": "smooth", "values": { "scaleX": 1.195, "scaleY": 1.195 } } },
      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{HERO}}", "frame": 86, "interpolation": "smooth", "values": { "scaleX": 1.050, "scaleY": 1.050 } } },
      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{HERO}}", "frame": 90, "interpolation": "smooth", "values": { "scaleX": 1.020, "scaleY": 1.020 } } },
      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{HERO}}", "frame": 96, "interpolation": "smooth", "values": { "scaleX": 1.000, "scaleY": 1.000 } } },
      { "tool": "editor_timeline", "arguments": { "operation": "clip", "layerId": "{{HERO}}", "inFrame": 78, "outFrame": 150 } }
    ]
  }
}
```

#### Shot 3A — cape, embers, drift (78–149)

**Cape first, standalone.** The cape is *not* a plain `ClothWave` layer: a bare adjustment is a
composite pass and would ripple the sky in the same band. The only writer that clips the wave to the
hero is the `heroFloatBillow` preset (it also adds a 2.5 / 8 px hover float, which the hero wants).

```json
{ "tool": "editor_motion_effects", "arguments": { "appPid": 12345, "documentToken": "<new token>", "revision": 49,
  "operation": "preset", "preset": "heroFloatBillow", "layerId": "{{HERO}}" } }
```

It creates the wave at amplitude 16 — too strong for a breeze. Read state, take the new `ClothWave`
adjustment's id, and tame it:

```json
{ "tool": "editor_adjustment", "arguments": { "appPid": 12345, "documentToken": "<new token>", "revision": 50,
  "layerId": "<new ClothWave layer id>", "kind": "ClothWave",
  "settings": { "clothWaveSettings": { "amplitude": 10, "frequencyX": 2.4, "frequencyY": 3.0,
    "speed": 2.6, "maskStartY": 0.52, "maskEndY": 1.0, "verticalRatio": 0.5 } } } }
```

`maskStartY: 0.52` is the whole trick: the wave starts below the chin, so the cape breathes and the
face does not.

Then the embers and the hero drift, in one batch:

```json
{
  "tool": "editor_batch",
  "arguments": {
    "appPid": 12345, "documentToken": "<new token>", "revision": 51,
    "commands": [
      { "tool": "editor_adjustment", "as": "embers3", "arguments": { "kind": "ParticleSystem", "settings": { "particleSystemSettings": { "preset": 5, "strength": 55, "count": 75, "size": 7, "emitterX": 0.5, "emitterY": 0.82, "spreadX": 0.46, "spreadY": 0.18, "speed": 140, "directionDeg": -90, "coneDeg": 55, "gravity": -40, "turbulence": 30, "lifeSeconds": 3.2, "glow": 0.55, "additive": true, "colorStart": { "red": 1.0, "green": 0.55, "blue": 0.20 }, "colorEnd": { "red": 0.86, "green": 0.10, "blue": 0.12 }, "seed": 20261204 } } } },
      { "tool": "editor_timeline", "arguments": { "operation": "clip", "layerId": "$embers3", "inFrame": 78, "outFrame": 150 } },

      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{HERO}}", "frame": 78,  "interpolation": "smooth", "values": { "positionY": 540 } } },
      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{HERO}}", "frame": 114, "interpolation": "smooth", "values": { "positionY": 530 } } },
      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{HERO}}", "frame": 149, "interpolation": "smooth", "values": { "positionY": 524 } } }
    ]
  }
}
```

Then the glint, standalone (it creates a layer whose id you need):

```json
{ "tool": "editor_motion_effects", "arguments": { "appPid": 12345, "documentToken": "<new token>", "revision": 52,
  "operation": "preset", "preset": "eyeFlare", "centerX": 0.5333, "centerY": 0.3685,
  "width": 440, "frame": 100, "durationFrames": 12 } }
```

`centerX/centerY` are 0–1 fractions: `1024 / 1920 = 0.5333`, `398 / 1080 = 0.3685`. **Measure them**
(§3.6); these are the values used by this book's reference frame.
`width: 440` is the whole point — the preset's own default is `768`.

#### Shot 3B — beat chain (scale + rotation only)

```json
{
  "tool": "editor_batch",
  "arguments": {
    "appPid": 12345, "documentToken": "<new token>", "revision": 51,
    "commands": [
      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{HERO}}", "frame": 85,  "interpolation": "linear", "values": { "scaleX": 1.0,   "scaleY": 1.0 } } },
      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{HERO}}", "frame": 86,  "interpolation": "smooth", "values": { "scaleX": 1.028, "scaleY": 1.028 } } },
      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{HERO}}", "frame": 90,  "interpolation": "smooth", "values": { "scaleX": 1.0,   "scaleY": 1.0 } } },

      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{HERO}}", "frame": 97,  "interpolation": "linear", "values": { "scaleX": 1.0,   "scaleY": 1.0 } } },
      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{HERO}}", "frame": 98,  "interpolation": "smooth", "values": { "scaleX": 1.028, "scaleY": 1.028 } } },
      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{HERO}}", "frame": 102, "interpolation": "smooth", "values": { "scaleX": 1.0,   "scaleY": 1.0 } } },

      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{HERO}}", "frame": 109, "interpolation": "linear", "values": { "scaleX": 1.0,   "scaleY": 1.0 } } },
      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{HERO}}", "frame": 110, "interpolation": "smooth", "values": { "scaleX": 1.028, "scaleY": 1.028 } } },
      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{HERO}}", "frame": 114, "interpolation": "smooth", "values": { "scaleX": 1.0,   "scaleY": 1.0 } } },

      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{HERO}}", "frame": 121, "interpolation": "linear", "values": { "scaleX": 1.0,   "scaleY": 1.0 } } },
      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{HERO}}", "frame": 122, "interpolation": "smooth", "values": { "scaleX": 1.045, "scaleY": 1.045 } } },
      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{HERO}}", "frame": 126, "interpolation": "smooth", "values": { "scaleX": 1.0,   "scaleY": 1.0 } } },

      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{HERO}}", "frame": 122, "interpolation": "linear", "values": { "rotation": 0.55 } } },
      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{HERO}}", "frame": 124, "interpolation": "smooth", "values": { "rotation": 0.55 } } },
      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{HERO}}", "frame": 130, "interpolation": "smooth", "values": { "rotation": 0.0 } } },

      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{HERO}}", "frame": 133, "interpolation": "linear", "values": { "scaleX": 1.0,   "scaleY": 1.0 } } },
      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{HERO}}", "frame": 134, "interpolation": "smooth", "values": { "scaleX": 1.028, "scaleY": 1.028 } } },
      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{HERO}}", "frame": 138, "interpolation": "smooth", "values": { "scaleX": 1.0,   "scaleY": 1.0 } } },

      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{HERO}}", "frame": 145, "interpolation": "linear", "values": { "scaleX": 1.0,   "scaleY": 1.0 } } },
      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{HERO}}", "frame": 146, "interpolation": "smooth", "values": { "scaleX": 1.045, "scaleY": 1.045 } } },
      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{HERO}}", "frame": 149, "interpolation": "smooth", "values": { "scaleX": 1.030, "scaleY": 1.030 } } }
    ]
  }
}
```

Twenty-one commands — under the 32-command ceiling. Note how *every* pump is a 3-key group ending in a
`linear` base key one frame before the beat. Drop the base key and the hit turns into a swell.

#### Shot 4 — window pass-through, 150–185

```json
{
  "tool": "editor_batch",
  "arguments": {
    "appPid": 12345, "documentToken": "<new token>", "revision": 52,
    "commands": [
      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{WINDOW}}", "frame": 150, "interpolation": "smooth", "values": { "scaleX": 1.25, "scaleY": 1.25, "positionY": 540 } } },
      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{WINDOW}}", "frame": 158, "interpolation": "smooth", "values": { "scaleX": 1.28, "scaleY": 1.28, "positionY": 548 } } },
      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{WINDOW}}", "frame": 166, "interpolation": "smooth", "values": { "scaleX": 1.38, "scaleY": 1.38, "positionY": 566 } } },
      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{WINDOW}}", "frame": 174, "interpolation": "smooth", "values": { "scaleX": 1.78, "scaleY": 1.78, "positionY": 596 } } },
      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{WINDOW}}", "frame": 181, "interpolation": "smooth", "values": { "scaleX": 2.62, "scaleY": 2.62, "positionY": 640 } } },
      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{WINDOW}}", "frame": 185, "interpolation": "smooth", "values": { "scaleX": 3.30, "scaleY": 3.30, "positionY": 676 } } },
      { "tool": "editor_timeline", "arguments": { "operation": "clip", "layerId": "{{WINDOW}}", "inFrame": 150, "outFrame": 186 } },

      { "tool": "editor_adjustment", "as": "nearBlur", "arguments": { "kind": "GaussianBlur", "settings": { "blurRadius": 1.5 } } },
      { "tool": "editor_timeline", "arguments": { "operation": "clip", "layerId": "$nearBlur", "inFrame": 150, "outFrame": 186 } },

      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{HERO}}", "frame": 150, "interpolation": "smooth", "values": { "positionY": 524, "scaleX": 1.030, "scaleY": 1.030 } } },
      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{HERO}}", "frame": 186, "interpolation": "smooth", "values": { "positionY": 538, "scaleX": 1.02, "scaleY": 1.02 } } },

      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{BG}}", "frame": 150, "interpolation": "smooth", "values": { "positionY": 600, "scaleX": 1.30, "scaleY": 1.30 } } },
      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{BG}}", "frame": 186, "interpolation": "smooth", "values": { "positionY": 588, "scaleX": 1.33, "scaleY": 1.33 } } }
    ]
  }
}
```

#### Shot 5 — three-plane 3D dolly with DoF, 186–239

A 3-plane, 5-sample dolly is `3 × 5 = 15` key commands plus clips and DoF — comfortably inside one
batch. A 4-plane, 7-sample dolly is 28 plus clips: split it **by plane**, never by property, or the
interpolation between half-written planes will pop.

```json
{
  "tool": "editor_batch",
  "arguments": {
    "appPid": 12345, "documentToken": "<new token>", "revision": 53,
    "commands": [
      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{FG}}",   "frame": 186, "interpolation": "smooth", "values": { "positionX": 960, "positionY": 540, "scaleX": 1.25, "scaleY": 1.25 } } },
      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{FG}}",   "frame": 196, "interpolation": "smooth", "values": { "positionX": 908, "positionY": 540, "scaleX": 1.33, "scaleY": 1.33 } } },
      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{FG}}",   "frame": 212, "interpolation": "smooth", "values": { "positionX": 742, "positionY": 540, "scaleX": 1.62, "scaleY": 1.62 } } },
      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{FG}}",   "frame": 228, "interpolation": "smooth", "values": { "positionX": 432, "positionY": 540, "scaleX": 2.18, "scaleY": 2.18 } } },
      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{FG}}",   "frame": 239, "interpolation": "smooth", "values": { "positionX": 120, "positionY": 540, "scaleX": 2.92, "scaleY": 2.92 } } },

      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{HERO}}", "frame": 186, "interpolation": "smooth", "values": { "positionX": 960, "positionY": 538, "scaleX": 1.02,  "scaleY": 1.02 } } },
      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{HERO}}", "frame": 199, "interpolation": "smooth", "values": { "positionX": 960, "positionY": 536, "scaleX": 1.035, "scaleY": 1.035 } } },
      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{HERO}}", "frame": 214, "interpolation": "smooth", "values": { "positionX": 960, "positionY": 530, "scaleX": 1.087, "scaleY": 1.087 } } },
      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{HERO}}", "frame": 229, "interpolation": "smooth", "values": { "positionX": 960, "positionY": 524, "scaleX": 1.156, "scaleY": 1.156 } } },
      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{HERO}}", "frame": 239, "interpolation": "smooth", "values": { "positionX": 960, "positionY": 520, "scaleX": 1.212, "scaleY": 1.212 } } },

      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{BG}}",   "frame": 186, "interpolation": "smooth", "values": { "positionX": 960, "positionY": 588, "scaleX": 1.33,  "scaleY": 1.33 } } },
      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{BG}}",   "frame": 199, "interpolation": "smooth", "values": { "positionX": 960, "positionY": 586, "scaleX": 1.334, "scaleY": 1.334 } } },
      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{BG}}",   "frame": 214, "interpolation": "smooth", "values": { "positionX": 960, "positionY": 580, "scaleX": 1.356, "scaleY": 1.356 } } },
      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{BG}}",   "frame": 229, "interpolation": "smooth", "values": { "positionX": 960, "positionY": 574, "scaleX": 1.396, "scaleY": 1.396 } } },
      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{BG}}",   "frame": 239, "interpolation": "smooth", "values": { "positionX": 960, "positionY": 571, "scaleX": 1.428, "scaleY": 1.428 } } },

      { "tool": "editor_timeline", "arguments": { "operation": "clip", "layerId": "{{FG}}",   "inFrame": 186, "outFrame": 240 } },
      { "tool": "editor_timeline", "arguments": { "operation": "clip", "layerId": "{{HERO}}", "inFrame": 186, "outFrame": 240 } },
      { "tool": "editor_timeline", "arguments": { "operation": "clip", "layerId": "{{BG}}",   "inFrame": 186, "outFrame": 240 } },

      { "tool": "editor_adjustment", "as": "dofFar",  "arguments": { "kind": "GaussianBlur", "settings": { "blurRadius": 5.5 } } },
      { "tool": "editor_timeline", "arguments": { "operation": "clip", "layerId": "$dofFar", "inFrame": 186, "outFrame": 240 } },
      { "tool": "editor_adjustment", "as": "dofNear", "arguments": { "kind": "GaussianBlur", "settings": { "blurRadius": 3.0 } } },
      { "tool": "editor_timeline", "arguments": { "operation": "clip", "layerId": "$dofNear", "inFrame": 186, "outFrame": 240 } }
    ]
  }
}
```

The `{{FG}}` numbers are the pinhole projection `960 + (960 − 960) · m` for X — a centered plate only
translates by the rise, so a real `{{FG}}` that starts off-center needs its own
`m = 0.30 / (0.30 − dz)` projection. Compute it, do not copy the literals.

#### Shot 6 — scope finish, 240–299

```json
{
  "tool": "editor_batch",
  "arguments": {
    "appPid": 12345, "documentToken": "<new token>", "revision": 54,
    "commands": [
      { "tool": "editor_adjustment", "as": "gradeSplit", "arguments": { "kind": "ColorBalance", "settings": { "colorBalanceSettings": { "shadowCyanRed": -24, "shadowMagentaGreen": 2, "shadowYellowBlue": 22, "midCyanRed": 6, "midMagentaGreen": 0, "midYellowBlue": -2, "highlightCyanRed": 22, "highlightMagentaGreen": 4, "highlightYellowBlue": -18, "preserveLuminosity": true } } } },
      { "tool": "editor_adjustment", "as": "gradeGrain", "arguments": { "kind": "Grain", "settings": { "grainSettings": { "amount": 6, "size": 1.2, "roughness": 40, "seed": 208231169 } } } },
      { "tool": "editor_layout", "as": "grade", "arguments": { "operation": "group", "layerIds": ["$gradeSplit", "$gradeGrain"] } },
      { "tool": "editor_layer_opacity", "arguments": { "layerId": "$grade", "opacity": 0.3 } },

      { "tool": "editor_adjustment", "as": "bloom", "arguments": { "kind": "Bloom", "settings": { "bloomSettings": { "strength": 0.18, "radius": 64, "threshold": 0.82 } } } },
      { "tool": "editor_timeline", "arguments": { "operation": "clip", "layerId": "$bloom", "inFrame": 240, "outFrame": 300 } },

      { "tool": "editor_adjustment", "as": "grain", "arguments": { "kind": "Grain", "settings": { "grainSettings": { "amount": 10, "size": 1.2, "roughness": 45, "seed": 208231170 } } } },
      { "tool": "editor_timeline", "arguments": { "operation": "clip", "layerId": "$grain", "inFrame": 240, "outFrame": 300 } },

      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{HERO}}", "frame": 240, "interpolation": "smooth", "values": { "scaleX": 1.212, "scaleY": 1.212 } } },
      { "tool": "editor_timeline", "arguments": { "operation": "keyframe", "layerId": "{{HERO}}", "frame": 268, "interpolation": "smooth", "values": { "scaleX": 1.190, "scaleY": 1.190 } } }
    ]
  }
}
```

`editor_layout {operation:"group"}` returns the new folder's id, so `"as": "grade"` makes `$grade`
available to the next command — the batch groups, then dials the folder to `0.30` in the same step.
Strength `0.30` is literally folder opacity `0.30` (`ColorGradePresetLibrary` multiplies every row's
opacity by `strength`), so the batch route and the library route produce identical pixels.

**The MCP grade gap.** `ColorGradePresetLibrary` has no `editor_*` command in v26. The two rows above
reproduce the split-tone and grain of `teal_orange_blockbuster`; a full eight-look par is only
available from C# (`ColorGradePresetLibrary.Apply`) or the app's Grade menu. When the director has a
C# host, prefer the library call and skip `$gradeSplit`/`$gradeGrain` entirely.

#### Bars (standalone SVG, once, after the plates)

```json
{ "tool": "editor_layer_import_svg", "arguments": { "appPid": 12345, "documentToken": "<new token>", "revision": 55,
  "name": "Scope Bars 2.39", "width": 1920, "height": 1080,
  "svg": "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 1920 1080\"><rect x=\"0\" y=\"0\" width=\"1920\" height=\"138\" fill=\"#000000\"/><rect x=\"0\" y=\"942\" width=\"1920\" height=\"138\" fill=\"#000000\"/></svg>" } }
```

Then `editor_layer_reorder {layerId, position:"top"}` so the bars sit above grade, bloom and grain.

### 5.5 Shot anatomy — the five decisions that make each shot read

1. **Low-angle drift.** `rotateX +7° → 0°` is the whole performance: the camera starts *below* the
   subject looking up, then settles level. Without the tilt it is a slow zoom, which is a slideshow.
   Both plates share the tilt so the 2.5D holds.
2. **Match-cut zoom.** The outgoing plate accelerates and lands with *equal magnification* to the
   incoming plate's first frame. Everything visible in the last outgoing frame is still inside the
   incoming frame — that is the definition of a match cut.
3. **Multi-plane hero.** Three independent motions: background drifts (position only), hero pumps
   (scale only), cape ripples (a pixel effect, not a transform). The embers sit behind the glint in
   the stack so bloom lifts the bokeh, not the eye.
4. **Window pass.** Aperture depth `0.30` against subject depth `1.00` is a 5.5× magnification
   differential by the end of the move — the window does not "scale up," it *passes the lens*.
5. **Scope finish.** Stillness. After the dolly, the camera stops pushing and releases 1.8 %
   (1.212 → 1.190), which reads as a settle, not a move. The grade and grain carry the last 2.5
   seconds.

---

## 6. One-page parameter cheat sheet

| Move | Call | Key numbers |
| --- | --- | --- |
| In-shot camera | `ApplySpeedGraphFlow` | `overscan 0.24`, `intensity 1.0`, `DollyRise` 48f, `Whip` 12f |
| Zoom cut | `ApplyMatchCutZoom` | `expo 3.2`, `outZoom 1.18`, equal scale at seam |
| Pan cut | `ApplyMatchCutWhipPan` | `blurPx 96`, 12f, direction matches the preceding pan |
| Window pass | `ApplyParallaxWindowPass` | depths `0.30 / 1.00 / 2.50`, `passStrength 0.55`, 36f |
| Scope finish | `ApplyCinemaScopeFinish` | bars 138, grain 10 / 1.2 / seed, bloom 0.18 / 64 / 0.82 |
| Eye glint | `ApplyCrimsonEyeGlint` | radius 44 → width 440, rays 0.62, 10f, one eye |
| Beat chain | `ApplyBeatPulseChain` | pump 1.028, drop 1.045, settle 4, tilt ±0.55° on drops |
| Grade | `ColorGradePresetLibrary.Apply` | `strength 0.25 – 0.35`, `teal_orange_blockbuster` |
| Embers | `ParticleSystem` | `preset 5`, `count 60–90`, `size 6–8`, `strength 25–55`, `additive` |
| Cape | `ClothWave` | `amplitude 8–12`, `maskStartY 0.52`, `speed 2.6` |
| Flash | `CrossFlash` | `wash ≤ 0.18`, `strength ≤ 45`, `radius ≤ 520`, 2–3f, once |

Ranges the project will refuse outside of: `ClothWave.amplitude 0–100`, `ParticleSystem.preset 0–5`,
`count 10–600`, `size 2–64`, `Bloom.strength 0–5`, `Bloom.radius 1–128`, `Grain.amount 0–100`,
`Grain.size 0.5–20`, `CrossFlash.wash 0–1`, `CrossFlash.rays ∈ {0,2,4,6}`,
`editor_timeline.scaleX 0.001–1000`, `rotateX / rotateY ±85`, `perspective 100–100000`.

### 6.1 The eleven MV calls and the delivery call

| Call (§9) | Key numbers at 30 fps | Needs |
| --- | --- | --- |
| `star_void_detonation` | `0 / 24 / 44`, 7 meteors | `cutFrame ≥ start + 5` |
| `perspective_sunburst_floor` | `0–45`, horizon `0.24`, 14 rays | hero above it |
| `foreground_sweep_wipe` | `cutFrame 44`, `halfFrames 10` | straddles a cut |
| `slanted_crimson_bars` | `0–45`, `0.13`, `−4.5°` | top of the stack |
| `pop_cutout_impact` | `82–104` | alpha cutout layer |
| `crimson_stripe_backdrop` | `0–30`, 5 stripes, `−13°` | below the subject |
| `crimson_silhouette_flood` | `0 / 30 / 60` | `flood ≥ start + 3` |
| `title_3d_perspective` | `0–30`, `THE BOYS` | `end ≥ start + 3` |
| `jagged_lightning_split` | `0–30`, split `0.34` | ≤ 1 s |
| `silhouette_color_flip` | `104 / 152 / 181` | alpha cutout layer |
| `dual_laser_eyes` | `0–24`, eyes `0.46/0.36` and `0.54/0.36`, `radiusPx 115` | clipped night plate |
| `editor_export_video_hq` (§8) | `fps 60`, `shutterAngleDeg 140`, `motionBlurSamples 3`, `crf 17` | saved `.comp` |

---

## 7. Failure catalog

| Symptom | Cause | Fix |
| --- | --- | --- |
| White wedge in a corner | base scale below 1.20, or a pan longer than the overscan | raise base scale to the §1.2 ladder; re-key with the pan in mind |
| Plate edge visible during a dolly | background depth `> 3.0` or overscan `1.0` | depth 2.5, base `1.25` |
| Cut feels like two shots | seam magnification mismatch | `outEndScale == inStartScale`, to 3 decimals |
| Cut feels like a stop | both halves ease-out, or both `linear` | outgoing ease-in, incoming ease-out |
| Zoom looks like a push | keys at equal spacing, constant delta | sample the exponential at `0, .18, .40, .68, 1` |
| Frame washes to white | `CrossFlash.wash > 0.18` | see §1.1 NEVER 2 table |
| Glint covers the face | `eyeFlare` called without `width` (defaults to 40 % of canvas) | pass `width ≈ 10 × radius` |
| Glint sits on the eyelid | coordinates eyeballed in preview pixels, not document pixels | measure, then scale by `documentWidth / previewWidth` |
| Hero scale snaps back mid-shot | two writers on `scaleX` | §4.3 ownership: pump owns scale, drift owns position |
| Beat hits feel "swelly" | missing `linear` base key at `b − 1` | 3 keys per beat, base key `linear` |
| Cape wobbles the face | `ClothWave.maskStartY` too high | `0.52` — below the chin |
| Embers look like a snowstorm | `count > 120` or `size > 10` or `strength 100` | `75 / 7 / 55` |
| Bars grain and flicker | bars below the grain row | bars **on top**, `#000000`, opaque |
| Bars cut the eyes | safe zone ignored | §1.3: eyes `330–430`, head `168–912` |
| Everything looks purple | full-frame flash + grade stacked | flash radius ≤ 520, grade `strength ≤ 0.35` |
| Batch refused | > 32 commands, or an import inside a batch | split by shot; import standalone |
| Stale revision | state not re-read after a write | read state, adapt, retry once |
| Pop cutout is a cobalt rectangle | `pop_cutout_impact` given a full-bleed layer, no alpha | pass a transparent PNG cutout (§9.8) |
| Laser eyes do nothing | `dual_laser_eyes` over a white plate, screen blend cancels | clip a night plate to the shot (§9.13) |
| Two flares on one eye | `sweepPx` / `depthRatio` treated as pixels | they are the right eye's normalized X / Y (§9.1) |
| Sunburst draws 45 rays | `halfFrames` used as a duration | it is the **ray count** here, `6–32` (§9.1) |
| Act 4's cutout vanished | one cutout layer reused by both cutout actions | one cutout layer per act (§9.12) |
| Export is 150 frames at `fps: 60` | nothing wrong — output follows `duration × 60 ÷ timelineFps` | see §8.2; 150 frames at 30 fps is 300 at 60 |
| MP4 runs long after the last frame | BGM longer than the timeline, and there is no `-shortest` | cut the track to the timeline length (§8.4) |
| One blurry frame on every cut | a cut faked with opacity keys instead of a clip boundary | end the outgoing clip, start the incoming one (§8.3) |
| `audioMuxed: false` with `audioPath` set | the path was not absolute, or the file is not WAV / MP3 / AAC | pass an absolute local audio file |

---

## 8. Delivery

| Target | Export | Note |
| --- | --- | --- |
| Web / YouTube, baked bars | 1920 × 1080 master, Route A | the bars are pixels; the player is 16:9, so nothing is re-cropped |
| Native 2.39 | `cinema_scope` preset (2560 × 1080, 24 fps) | Route B; the canvas *is* the scope, bars are 4 px |
| Platform that crops to 9:16 | none | do not deliver a 2.39 master; re-frame instead (§`docs/export-presets.md`) |

`ExportPresetLibrary` calls the scope preset `cinema_scope` (2560 × 1080, 24 fps, 2.39:1). A 1920 × 1080
master fit **cover** on it scales ×1.3333 and offsets `y = −180`, cropping 12.5 % off the top and
bottom — another reason the hero's eyes live in `330–430`, not at `y = 200`.

Export uses committed content: accept any AI preview before exporting, and remember that exporting a
PNG or MP4 does not save the editable project — `editor_save` first if the result matters.

### 8.1 `editor_export_video_hq` — the whole timeline in one call

Unlike the `editor_*` tools, this one needs **no running editor and no `documentToken`**. It opens the
saved `.comp` package through the project store, renders the timeline, and streams raw RGBA frames
into ffmpeg, so peak memory stays flat instead of holding every frame. It delivers exactly one file —
`outputPath` — and replaces an existing file there. The project is only read, never modified, and
never saved: with a live editor call `editor_save` first; in a headless flow the writes that landed
through `update_manifest` are already on disk.

```json
{
  "tool": "editor_export_video_hq",
  "arguments": {
    "projectPath": "C:\\work\\mv\\Homelander.comp",
    "outputPath": "C:\\work\\mv\\Homelander_1080p60.mp4",
    "fps": 60,
    "shutterAngleDeg": 140,
    "motionBlurSamples": 3,
    "audioPath": "C:\\work\\mv\\bgm_homelander.wav",
    "crf": 17,
    "hardwareEncoder": "auto",
    "maxThreads": 8,
    "batchSize": 8
  }
}
```

| Argument | Range | Default | What it does |
| --- | --- | --- | --- |
| `projectPath` | absolute `.comp` folder | the project already opened with `open_project` | package to render; must contain `manifest.json` |
| `outputPath` | absolute, must end `.mp4` | **required** | destination; its folder is created, an existing file is replaced |
| `fps` | 1–120 | 30 | output rate; above the timeline's rate it renders true sub-frames (§8.2) |
| `shutterAngleDeg` | 0–360 | 140 | AE shutter angle; `0` writes crisp frames and costs the least |
| `motionBlurSamples` | 1–16 | 3 | sub-frames averaged per output frame (§8.3) |
| `audioPath` | absolute local WAV / MP3 / AAC | none | muxed over a stream copy, never re-encoded (§8.4) |
| `crf` | 0–51 | 17 | libx264 CRF, NVENC CQ, AMF QP, QSV global quality |
| `hardwareEncoder` | `auto` `none` `nvenc` `amf` `qsv` | `auto` | probed once per canvas size, then falls back to libx264 |
| `maxThreads` | 1–64 | 4 | render parallelism and encoder threads |
| `batchSize` | 1–64 | 8 | frames rendered together; the memory ceiling |
| `ffmpegPath` | absolute executable | PATH, then the usual `imageio_ffmpeg` installs | which ffmpeg to run |

Output geometry is the **project canvas**, never a resize: set `width`/`height` in the project
(canvas size, crop, or an `ExportPresetLibrary` preset) before exporting. Odd canvas sides are padded
to the next even size with `pad=ceil(iw/2)*2` — no resampling — because H.264 4:2:0 needs even sides.
The container is `-pix_fmt yuv420p` with `+faststart`, so the file starts playing before it is fully
downloaded.

### 8.2 60 fps is real, not duplicated

Output length is preserved, not the source frame count:

```
outputFrames = round(timeline.DurationFrames × fps ÷ timeline.FramesPerSecond)
```

A five-second montage (150 frames at 30 fps) exports **300 frames at 60 fps**. Each output frame
evaluates a fractional source position — `0, 0.5, 1, 1.5, 2, …` — through the timeline's own
interpolation, so a keyframed camera move gets 60 genuinely different samples instead of each frame
being written twice. That is the whole point of a 60 fps master: smoother motion, not a bigger file.

The rule that follows from it: **60 fps only helps frames that actually move.** A shot keyed entirely
with `hold` interpolation, or a static plate, exports 60 identical frames per second and buys nothing
but bitrate. Export 60 fps when the shot has per-frame keys (the VFX arsenal in §9 keys every frame of
a slam or a drift); export 30 fps for a slideshow of stills.

### 8.3 Cut-safe motion blur — the shutter never averages two shots

`ShutterMotionBlurRenderer.RenderFrameAt` averages N sub-frames sampled across the shutter interval.
That is correct inside a shot and **wrong across a cut**: an outgoing frame averaged with the incoming
shot produces a one-frame dissolve that After Effects, and this exporter, must never emit.

The exporter builds the cut list from the timeline itself — every track's `InFrame` and `OutFrame` —
and any output frame whose shutter interval touches one of those boundaries renders **crisp**, from a
single `AnimationEvaluator.EvaluateAt` sample. Nothing to configure: `cutFrames` in the reply is the
number of boundaries that were protected.

| Look | `shutterAngleDeg` | `motionBlurSamples` |
| --- | --- | --- |
| Crisp motion (sports, key art) | `0` | `1` |
| 180° film | `180` | `4` |
| **Reference AMV** | `140` | `3` |
| Heavy comic smear | `270` | `6` |
| Never | `> 300` at 30 fps | `> 8` below 1080p |

Never fake a cut by keying opacity through it: the blur would survive into the transition frame and
the cut would read as a dissolve. End the outgoing clip and start the incoming one — the clip boundary
*is* the cut, and the exporter protects it for free.

### 8.4 BGM: muxed over a stream copy, never re-encoded

`audioPath` adds the soundtrack with

```
-map 0:v:0 -map 1:a:0 -c:v copy -c:a aac -b:a 192k -movflags +faststart
```

so the video bitstream is byte-identical to the silent render and only the audio is encoded. There is
**no `-shortest`**: the MP4 runs as long as the longer stream, so a three-minute track under a
five-second montage leaves 2:55 of frozen last frame. Cut the BGM to the timeline length first — a
`5.0 s` montage wants a `5.0 s` track, `cutFrames` and beats already aligned by §4.1.

`audioMuxed: true` in the reply means the mux pass ran; `false` means the file is silent even though
`audioPath` was supplied (check the path next to the project, not inside it).

### 8.5 Encoders, quality and the reply

`hardwareEncoder: "auto"` narrows the ffmpeg inventory with a real one-frame encode per candidate, so
a driver that is present but cannot encode this canvas falls back to libx264 instead of failing
mid-export. The reply names the encoder that actually ran. For a delivery master, prefer `none`:
libx264 is deterministic across machines, while a hardware encoder may differ by driver version.

| `crf` | Use | Note |
| --- | --- | --- |
| `12–14` | archive / festival master | large, effectively transparent |
| `17` | **reference delivery** | the validated default |
| `20–22` | review cut, web | about half the size, still clean |
| `28+` | proxy only | visible banding in the crimson floods |

```json
{
  "outputPath": "C:\\work\\mv\\Homelander_1080p60.mp4",
  "projectPath": "C:\\work\\mv\\Homelander.comp",
  "frames": 300,
  "fps": 60,
  "width": 1920,
  "height": 1080,
  "durationSeconds": 5.0,
  "elapsedSeconds": 41.7,
  "fileSizeBytes": 24117248,
  "fileSizeMegabytes": 23.0,
  "audioMuxed": true,
  "cutFrames": 14,
  "encoderUsed": "h264_nvenc",
  "effectiveFps": 7.19,
  "shutterAngleDeg": 140,
  "motionBlurSamples": 3
}
```

Read `frames` against §8.2's formula before trusting a delivery, `cutFrames` against the number of
clips in the timeline, and `encoderUsed` against what the machine claims to have.

### 8.6 Delivery receipts — the five checks before the file ships

1. `editor_export_video_hq` returns `frames == round(durationFrames × fps ÷ timelineFps)`.
2. `cutFrames` is at least the number of shots minus one (every clip boundary counts, so it is usually
   higher).
3. `editor_preview` three frames of the same shot — first, middle, last — none may show a corner, a
   clipped forehead, or a washed frame (§1.4).
4. `audioMuxed` is `true` when a track was requested, and the MP4's duration equals the timeline's.
5. The project still opens: run `editor_state` (live) or `get_project_state` (headless) once after the
   export. A delivery does not save, and it does not repair.

---

## 9. The eleven MV VFX actions

These are the eleven one-call graphic-novel beats that reproduce the 27-second Homelander reference
(`reference-opening.mp4`). They live on `editor_cinema_flow`, next to the seven director moves of §3,
and each is a **single undo step**: it builds several layers, keys them, and publishes atomically. A
refused call changes nothing — read the error, fix the precondition, call again.

| Action | Reference beat | Native library | Layers it adds | Returns |
| --- | --- | --- | --- | --- |
| `star_void_detonation` | 00:03.5–00:04.5 | `TensionPresetLibrary.ApplyStarVoidDetonation` | 10 (`Tension_PitchVoid`, 2 stars, 7 meteors) | no id |
| `perspective_sunburst_floor` | 00:05–00:06.5 | `HomelanderVfxLibrary.ApplyPerspectiveSunburstFloor` | 1 (`MV_PerspectiveSunburstFloor`) | layer id |
| `foreground_sweep_wipe` | 00:07–00:07.8 | `TensionPresetLibrary.ApplyForegroundSweepWipe` | 3 (`Tension_PlumeWipe_*`) | first plume id |
| `slanted_crimson_bars` | 00:08–00:10 | `HomelanderVfxLibrary.ApplySlantedCrimsonBars` | 1 (`MV_SlantedCrimsonBars`) | layer id |
| `pop_cutout_impact` | 00:10.5–00:13 | `TensionPresetLibrary.ApplyPopCutoutImpact` | 3 (`Tension_PopPaperWhite`, `Tension_PopGiantStar`, `Tension_PopCobaltHero`) | hero layer id |
| `crimson_stripe_backdrop` | 00:13.5–00:14.5 | `HomelanderVfxLibrary.ApplyCrimsonStripeBackdrop` | 1 (`MV_CrimsonStripeBackdrop`) | layer id |
| `crimson_silhouette_flood` | 00:15–00:17 | `HomelanderVfxLibrary.ApplyCrimsonSilhouetteFlood` | 3 (`MV_FloodDarkVoid`, `MV_FloodCrimsonAura`, `MV_FloodFullCrimson`) | flood layer id |
| `title_3d_perspective` | 00:19–00:20 | `HomelanderVfxLibrary.Apply3DPerspectiveTitleCard` | 2 (`MV_3DTitleVoid`, `MV_3DTitle_<text>`) | text layer id |
| `jagged_lightning_split` | 00:22–00:22.5 | `HomelanderVfxLibrary.ApplyJaggedLightningSplit` | 1 (`MV_JaggedLightningSplit`) | layer id |
| `silhouette_color_flip` | 00:23–00:25.5 | `TensionPresetLibrary.ApplySilhouetteColorFlip` | 4 (`Tension_FlipWhiteVoid`, `Tension_FlipBloodAbyss`, `Tension_FlipGlowingPortal`, `Tension_ChromaticSilhouette`) | hero layer id |
| `dual_laser_eyes` | 00:25.5–00:26.5 | `HomelanderVfxLibrary.ApplyDualLaserEyes` | 2 adjustment layers (`MV_LaserEye_Left`, `MV_LaserEye_Right`) | no id |

All frame numbers are **30 fps**, the rate of the reference clip. Every call also writes the timeline
settings it needs: if the timeline is shorter than `endFrame`, the action extends `durationFrames` to
fit. The timeline is never shortened.

### 9.1 The shared arguments, and what each one really means

The tool reuses one flat argument object for all eighteen actions, so six of these eleven read a
sibling action's field name for a different purpose. This table is the contract:

| Action | Argument | Means |
| --- | --- | --- |
| `perspective_sunburst_floor` | `eyeY` | horizon line, `0.08–0.55` of the canvas height |
| `perspective_sunburst_floor` | `halfFrames` | **ray count**, `6–32` |
| `slanted_crimson_bars` | `intensity` | bar thickness as a fraction of the height, `0.05–0.28` |
| `slanted_crimson_bars` | `tiltDeg` | slant in degrees, `−18…18` |
| `crimson_stripe_backdrop` | `halfFrames` | **stripe count**, `3–12` |
| `crimson_stripe_backdrop` | `tiltDeg` | pillar angle, `−35…35` |
| `jagged_lightning_split` | `eyeX` | where the fissure splits the frame, `0.12–0.85` |
| `dual_laser_eyes` | `eyeX` / `eyeY` | left eye, normalized canvas coordinates |
| `dual_laser_eyes` | `sweepPx` / `depthRatio` | **right eye** X and Y, normalized — not pixels and not a ratio |
| `dual_laser_eyes` | `radiusPx` | glint radius, `28–320` px |
| `foreground_sweep_wipe` | `halfFrames` | total sweep length, `6–24` frames, centered on `cutFrame` |
| `foreground_sweep_wipe` | `moveLeft` | `true` sweeps left to right |

### 9.2 Act 1 — `star_void_detonation`

Pitch black void, one cobalt star contracting to crimson, then seven staggered 45° red/white
meteor streaks. Needs `cutFrame > startFrame + 4` and `endFrame > cutFrame + 4`.

```json
{
  "tool": "editor_cinema_flow",
  "arguments": {
    "appPid": 12345,
    "documentToken": "<token from the latest editor_state>",
    "revision": 42,
    "action": "star_void_detonation",
    "startFrame": 0,
    "cutFrame": 24,
    "endFrame": 44
  }
}
```

The detonation is at `cutFrame`; the meteors launch on `cutFrame + 0…5` and fly to `endFrame - 1`. On
a 30 fps timeline the defaults give 0.8 s of build and 0.67 s of impact — do not stretch it past 60
frames, and never key the void's opacity: the clip boundary is the cut.

### 9.3 Act 2 — `perspective_sunburst_floor`

Red/white perspective rays radiating from a vanishing point on the upper horizon, with a slow dolly
push from `1.0` to `1.16`.

```json
{
  "tool": "editor_cinema_flow",
  "arguments": {
    "appPid": 12345,
    "documentToken": "<token>",
    "revision": 43,
    "action": "perspective_sunburst_floor",
    "startFrame": 0,
    "endFrame": 45,
    "eyeY": 0.24,
    "halfFrames": 14
  }
}
```

`eyeY` is the horizon, and the sunburst owns everything below it. Put the hero **above** this layer
and let its feet sit on the horizon line, or the floor reads as wallpaper.

### 9.4 `foreground_sweep_wipe` — the only transition that is its own layer

Three feathered dark plumes at staggered depths sweeping across the lens, centered on `cutFrame`.

```json
{
  "tool": "editor_cinema_flow",
  "arguments": {
    "appPid": 12345,
    "documentToken": "<token>",
    "revision": 44,
    "action": "foreground_sweep_wipe",
    "cutFrame": 44,
    "halfFrames": 10,
    "moveLeft": true
  }
}
```

`halfFrames` is the **whole** sweep, not a half-width: `10` means the wipe occupies
`cutFrame − 5 … cutFrame + 5`. Use `8–12` for an AMV cut and `18–24` for a scene change. This is the
one action meant to straddle a cut: place it so the plumes cover the frame at the boundary, and the
exporter's cut-safe pass (§8.3) keeps the boundary itself crisp.

### 9.5 `slanted_crimson_bars`

Opposite-angled crimson bars at the top and bottom of the frame, slamming inward from `1.38` scale to
`1.0` over six frames.

```json
{
  "tool": "editor_cinema_flow",
  "arguments": {
    "appPid": 12345,
    "documentToken": "<token>",
    "revision": 45,
    "action": "slanted_crimson_bars",
    "startFrame": 0,
    "endFrame": 45,
    "intensity": 0.13,
    "tiltDeg": -4.5
  }
}
```

`intensity` is the bar height as a fraction of the canvas; `0.12–0.14` is the magazine-cover look, and
anything above `0.20` starts eating the hero's shoulders. Keep the bars at the very top of the stack
so they never cover a face — and keep the 2.39 safe zone of §1.3 in mind if this master is also going
to be cropped.

### 9.6 `crimson_stripe_backdrop`

Giant tilted crimson and paper-white shutter pillars behind or across the subject, drifting 6 % of the
canvas width while scaling `1.18 → 1.24`.

```json
{
  "tool": "editor_cinema_flow",
  "arguments": {
    "appPid": 12345,
    "documentToken": "<token>",
    "revision": 46,
    "action": "crimson_stripe_backdrop",
    "startFrame": 0,
    "endFrame": 30,
    "halfFrames": 5,
    "tiltDeg": -13.0
  }
}
```

`halfFrames` is the **stripe count** here. Five to seven reads as a shutter; twelve reads as a barber
pole. The drift is deliberate overscan (§1.2) — do not re-key it, and do not let a Tension plate land
on top without a clip boundary.

### 9.7 `crimson_silhouette_flood`

A pitch-black void with a pulsing crimson aura that erupts at `cutFrame` into a full-screen blood
flood over four frames. Needs `cutFrame > startFrame + 2` and `endFrame > cutFrame + 2`.

```json
{
  "tool": "editor_cinema_flow",
  "arguments": {
    "appPid": 12345,
    "documentToken": "<token>",
    "revision": 47,
    "action": "crimson_silhouette_flood",
    "startFrame": 0,
    "cutFrame": 30,
    "endFrame": 60
  }
}
```

The flood layer ramps `opacity 0 → 1` in four frames — it is a hard flash on purpose (§1.1 NEVER 2
covers the *white* flash; this one is the sanctioned blood flood). Do not add a grade on top: the
surface is already `#E00C14`-adjacent and a Look would push it into magenta.

### 9.8 `pop_cutout_impact` — needs a real alpha layer

Paper-white void, a crisp high-contrast B&W cutout of the supplied hero baked with an unclipped
electric-cobalt sticker rim, and a colossal crimson star slamming in from the right.

```json
{
  "tool": "editor_cinema_flow",
  "arguments": {
    "appPid": 12345,
    "documentToken": "<token>",
    "revision": 48,
    "action": "pop_cutout_impact",
    "layerId": "8f14e45f-ea4c-4f0d-9c1b-6a2b3f0c5d11",
    "startFrame": 82,
    "endFrame": 104
  }
}
```

`layerId` must be an ordinary pixel layer with a transparent alpha silhouette — an imported PNG
cutout, not a folder, not an adjustment, and not a full-bleed plate (a no-transparency source bakes a
flat cobalt rectangle). The action **hides the source layer** and inserts its three layers at the
source's depth, so the pop stack inherits the hero's z-order. Un-hide the source yourself if the shot
after this one needs it, or keep the two acts on two different cutout layers.

### 9.9 Putting the acts next to each other

Four rules when two acts share a timeline, in the order they bite:

1. **One cutout layer per act.** `pop_cutout_impact` and `silhouette_color_flip` both hide the layer
   they are given, and hiding is a manifest property, not a keyframe. Reuse one layer and act 3's
   sticker disappears the moment act 4 is applied.
2. **Never dissolve between two paper backgrounds.** `crimson_stripe_backdrop` for the establishing
   beat, `pop_cutout_impact` for the impact, two clear frames between them. A cross-fade between two
   full-bleed backs is the fastest way to look like a slideshow.
3. **The wipe owns the cut, not the shots.** Put `foreground_sweep_wipe` so its plumes cover the frame
   at the boundary, and end the outgoing clip where the incoming one starts (§8.3).
4. **Stack order is depth order.** Bars and titles go on top; floors and pillars go above the
   background and below the hero; the laser eyes go last, because they are adjustment layers and need
   everything they flare over beneath them.

### 9.10 `title_3d_perspective` — real 3D rotation, not a skew

A crimson impact title card (`THE` / `BOYS`) slamming out of a pitch-black void with true
`RotateX`/`RotateY` projection. Needs `endFrame > startFrame + 2`.

```json
{
  "tool": "editor_cinema_flow",
  "arguments": {
    "appPid": 12345,
    "documentToken": "<token>",
    "revision": 49,
    "action": "title_3d_perspective",
    "text": "THE BOYS",
    "startFrame": 0,
    "endFrame": 30
  }
}
```

The action keys `scaleX/scaleY`, `rotation`, `rotateX` and `rotateY` **on every frame** of the clip
(`linear`), which is exactly what §1.1 NEVER 3 forbids you to hand-key — that is why it is a library
call. Word order matters: one or two uppercase words, `Impact`, 34 % of the canvas height. The action
runs `text.Trim().ToUpperInvariant()` itself. Do not add a second text layer over it.

### 9.11 `jagged_lightning_split`

A razor-sharp crimson lightning fissure down the frame, splitting pitch-black on the left from an open
right, with an 18 px micro-drift across the cut.

```json
{
  "tool": "editor_cinema_flow",
  "arguments": {
    "appPid": 12345,
    "documentToken": "<token>",
    "revision": 50,
    "action": "jagged_lightning_split",
    "startFrame": 0,
    "endFrame": 30,
    "eyeX": 0.34
  }
}
```

`eyeX` is the split position, not an eye. Keep it between `0.28` and `0.40` so the black half still
holds a readable silhouette, and never run it longer than a second — the lightning is a punctuation
mark, not a scene.

### 9.12 `silhouette_color_flip` — needs a real alpha layer

Extreme scale contrast (a tiny figure, then a monumental 75 %-frame pitch-black silhouette with a
magenta/violet chromatic rim) followed by a four-frame world flip into a glowing blood-crimson portal.
Needs `cutFrame > startFrame + 6` and `endFrame > cutFrame + 6`.

```json
{
  "tool": "editor_cinema_flow",
  "arguments": {
    "appPid": 12345,
    "documentToken": "<token>",
    "revision": 51,
    "action": "silhouette_color_flip",
    "layerId": "c9f0f895-fb98-41c8-92b5-3d5f0a7e8b22",
    "startFrame": 104,
    "cutFrame": 152,
    "endFrame": 181
  }
}
```

Same precondition as `pop_cutout_impact`: a real alpha cutout, or the rim glow bakes around a
rectangle. This action also **hides its source layer**. Because both cutout actions hide their input,
give act 3 and act 4 **two different cutout layers** rather than reusing one — otherwise act 3's
sticker pops out of existence in act 4.

### 9.13 `dual_laser_eyes` — the last beat, and the only one that needs a dark plate

Two synchronized crimson laser-eye flares on a dark silhouette, keyed `effectAmount 0 → 94 → 72` with
a tight horizontal anamorphic streak and a `0.08` wash (no screen wash — see §1.1 NEVER 2).

```json
{
  "tool": "editor_cinema_flow",
  "arguments": {
    "appPid": 12345,
    "documentToken": "<token>",
    "revision": 52,
    "action": "dual_laser_eyes",
    "eyeX": 0.46,
    "eyeY": 0.36,
    "sweepPx": 0.54,
    "depthRatio": 0.36,
    "radiusPx": 115,
    "startFrame": 0,
    "endFrame": 24
  }
}
```

Read §9.1 twice here: `sweepPx` and `depthRatio` carry the **right eye's normalized coordinates**, so
`eyeX/eyeY = 0.46/0.36` and `sweepPx/depthRatio = 0.54/0.36` put two flares 8 % of the canvas apart on
the same eye line. The two layers are `CrossFlash` **adjustment** layers, so they affect everything
below them and they need a dark plate to read against: over a white background a screen blend is
invisible. Import a night plate, clip it to this shot with `editor_timeline {operation:"clip"}`, and
leave `wash` alone — the default is already the disciplined value.

### 9.14 The 27-second cut list at 30 fps

Every action above, laid out the way the reference cuts it. `durationFrames: 810`, `framesPerSecond: 30`.

| Shot | Frames | Call | Reference beat |
| --- | --- | --- | --- |
| 1 | 0–89 | `parallax_window` | cabin window and burning plane |
| 2 | 105–134 | `star_void_detonation` (`cutFrame: 119`) | lone star detonation |
| 3 | 150–194 | `perspective_sunburst_floor` | sunburst floor |
| 4 | 210–234 | `foreground_sweep_wipe` (`cutFrame: 222`) | wing sweep transition |
| 5 | 240–299 | `slanted_crimson_bars` | slanted framing bars |
| 6 | 315–390 | `pop_cutout_impact` | pop-art cutout impact |
| 7 | 405–434 | `crimson_stripe_backdrop` | shutter pillars |
| 8 | 450–509 | `crimson_silhouette_flood` (`cutFrame: 480`) | blood flood |
| 9 | 525–554 | `pop_cutout_impact` (second cutout layer) | second pop act |
| 10 | 570–599 | `title_3d_perspective` (`text: "THE"`) | 3D title card |
| 11 | 630–644 | `title_3d_perspective` (`text: "BOYS"`) | second card |
| 12 | 660–674 | `jagged_lightning_split` | lightning fissure |
| 13 | 690–764 | `silhouette_color_flip` (`cutFrame: 743`) | silhouette to portal |
| 14 | 765–794 | `dual_laser_eyes` | laser eyes |
| 15 | 795–809 | `cinema_scope_finish` (§3.5) | scope finish |

### 9.15 A five-second montage: all eleven calls in 150 frames

The acceptance shape behind `McpVfxIntegrationTests`: a five-second, 30 fps timeline that uses every
action once. Each row is one standalone call — one undo step, one new revision.

| Frames | Call | Note |
| --- | --- | --- |
| 0–14 | `perspective_sunburst_floor` | establishing floor |
| 14–28 | `slanted_crimson_bars` | slam-in framing |
| 28–42 | `crimson_stripe_backdrop` | pillars |
| 42–56 | `crimson_silhouette_flood` (`cutFrame: 48`) | flood |
| 56–70 | `title_3d_perspective` (`THE BOYS`) | one card, two words |
| 70–84 | `jagged_lightning_split` | punctuation |
| 84–98 | `dual_laser_eyes` on a clipped night plate | needs the dark plate (§9.13) |
| 98–112 | `pop_cutout_impact` (cutout A) | impact |
| 112–126 | `silhouette_color_flip` (`cutFrame: 119`, cutout B) | silence them |
| 126–140 | `star_void_detonation` (`cutFrame: 133`) | release |
| 136–144 | `foreground_sweep_wipe` (`cutFrame: 140`) | transition out |

Then `editor_save`, and export with §8.1 at `fps: 60` — the timeline is 150 frames at 30 fps, so the
master is 300 frames and `cutFrames` should report every clip boundary the eleven calls created.

### 9.16 What the eleven calls refuse to do

| You asked for | Why it was refused | Do this instead |
| --- | --- | --- |
| `pop_cutout_impact` on a folder, a text layer, or an adjustment layer | the bake needs source alpha | import the cutout PNG as a pixel layer and pass that id |
| `pop_cutout_impact` / `silhouette_color_flip` with `endFrame − startFrame ≤ 4` / `≤ 12` | there is no room for the impact and the flip | give the act its documented 22 / 77 frames |
| `dual_laser_eyes` over a white plate | screen blend against white changes nothing | clip a night plate to the shot (§9.13) |
| `title_3d_perspective` with `endFrame − startFrame ≤ 2` | the slam needs frames to land on | 24–30 frames at 30 fps |
| `star_void_detonation` with `cutFrame` too close to either end | the build and the impact both need room | `cutFrame ≥ start + 5`, `endFrame ≥ cutFrame + 5` |
| A second `apply` of the same act on the same layers | the first call hid its source | keep one cutout layer per act, not per call |
| 60 fps export of a `hold`-keyed card | 60 identical frames per second | export 30 fps, or key per frame like the library does |

---

## 10. Reference implementation of the v26 façade

Drop this file into the Core project when the packaged façade is not available. It is a literal
binding of §3's signatures onto the primitives that already exist, so the same director code runs
either way. Reviewed against the public Core surface; it was **not compiled** in the session that
wrote this book.

**One honest difference from the shipped library.** `EditorDocument.SetAnimationKeys` and
`SetAnimationClip` are public but each commits its own history step, and the atomic draft
(`PrepareAutomation`) is internal. So this out-of-tree binding publishes **one undo step per property
write**, not one per move. Two consequences:

- for a single-step move, build the writes into one `editor_batch` (MCP) or accept N undos;
- place the file *inside* the Core project and route the writes through `PrepareAutomation` to restore
  the true one-step contract.

The signatures, the ranges, the math and the refusal behavior are identical either way.

```csharp
namespace Compositor.Core;

/// <summary>
/// v26 director surface: seven moves. Signatures, ranges and refusals match the packaged library;
/// history granularity is one step per property write (see the note above).
/// </summary>
public static class CinemaFlowPresetLibrary
{
    public enum SpeedFlow { ZoomIn, ZoomOut, WhipLeft, WhipRight, DollyRise }
    public enum WhipDirection { Left, Right }

    public static bool ApplySpeedGraphFlow(EditorDocument document, Guid layerId, SpeedFlow flow,
        int startFrame, int durationFrames = 24, double intensity = 1.0, double overscan = 0.24)
    {
        if (document.Snapshot.Manifest.Layers.All(l => l.Id != layerId)) return false;
        if (durationFrames is < 4 or > 240 || intensity is < 0.25 or > 1.6 || overscan is < 0.20 or > 0.30)
            return false;

        var manifest = document.Snapshot.Manifest;
        double cx = manifest.Width * 0.5, cy = manifest.Height * 0.5;
        double baseScale = 1.0 + overscan;
        double zoom = 1.0 + 0.14 * intensity;
        double[] t = [0.0, 0.18, 0.40, 0.68, 1.0];
        double[] e = [0.0, 0.0331, 0.1104, 0.3319, 1.0];
        bool ok = true;

        bool Set(int frame, Dictionary<AnimationProperty, double> values) =>
            ok &= document.SetAnimationKeys(layerId, frame, values, "smooth");

        for (int i = 0; i < t.Length; i++)
        {
            int frame = Math.Max(0, startFrame + (int)Math.Round(t[i] * durationFrames));
            var values = new Dictionary<AnimationProperty, double>();
            switch (flow)
            {
                case SpeedFlow.ZoomIn:
                    values[AnimationProperty.ScaleX] = values[AnimationProperty.ScaleY] =
                        baseScale * (1.0 + (zoom - 1.0) * e[i]);
                    break;
                case SpeedFlow.ZoomOut:
                    values[AnimationProperty.ScaleX] = values[AnimationProperty.ScaleY] =
                        baseScale * (zoom - (zoom - 1.0) * e[i]);
                    break;
                case SpeedFlow.WhipLeft:
                case SpeedFlow.WhipRight:
                    double sign = flow == SpeedFlow.WhipLeft ? -1.0 : 1.0;
                    values[AnimationProperty.PositionX] = cx + sign * 0.42 * manifest.Width * e[i];
                    values[AnimationProperty.Rotation] = sign * 3.0 * e[i];
                    values[AnimationProperty.ScaleX] = values[AnimationProperty.ScaleY] = baseScale;
                    break;
                case SpeedFlow.DollyRise:
                    values[AnimationProperty.PositionY] = cy - 0.055 * manifest.Height * e[i];
                    values[AnimationProperty.ScaleX] = values[AnimationProperty.ScaleY] =
                        baseScale * (1.0 + 0.08 * e[i]);
                    values[AnimationProperty.RotateX] = 7.0 * (1.0 - e[i]);
                    break;
            }
            Set(frame, values);
        }
        return ok;
    }

    public static bool ApplyMatchCutZoom(EditorDocument document, Guid outLayerId, Guid inLayerId,
        int cutFrame, int durationFrames = 18, double expo = 3.2, double outZoom = 1.18,
        double inEndZoom = 1.00, double overscan = 0.24)
    {
        if (outLayerId == inLayerId || cutFrame < 1 || durationFrames is < 6 or > 40) return false;
        if (expo is < 2.0 or > 5.0 || outZoom is < 1.08 or > 1.90) return false;

        var outgoing = document.Snapshot.Manifest.Layers.FirstOrDefault(l => l.Id == outLayerId);
        var incoming = document.Snapshot.Manifest.Layers.FirstOrDefault(l => l.Id == inLayerId);
        if (outgoing is null || incoming is null || outgoing.IsGroupOrFalse || incoming.IsGroupOrFalse
            || outgoing.Adjustment is not null || incoming.Adjustment is not null) return false;

        int half = Math.Max(2, durationFrames / 3);
        int start = Math.Max(0, cutFrame - half);
        double baseScale = 1.0 + overscan;
        double startScale = baseScale;
        double seam = baseScale * outZoom;
        bool ok = true;

        for (int i = 0; i <= 4; i++)
        {
            double u = i / 4.0;
            int frame = start + (int)Math.Round(u * (cutFrame - 1 - start));
            double eased = u * u * u; // ease-in: accelerate into the cut
            double scale = startScale + (seam - startScale) * eased;
            ok &= document.SetAnimationKeys(outLayerId, frame,
                new Dictionary<AnimationProperty, double>
                {
                    [AnimationProperty.ScaleX] = scale,
                    [AnimationProperty.ScaleY] = scale,
                }, "smooth");
        }

        for (int i = 0; i <= 4; i++)
        {
            double u = i / 4.0;
            int frame = cutFrame + (int)Math.Round(u * (durationFrames - half));
            double eased = 1.0 - Math.Pow(1.0 - u, 3.0); // ease-out: land
            double scale = seam + (inEndZoom - seam) * eased;
            ok &= document.SetAnimationKeys(inLayerId, frame,
                new Dictionary<AnimationProperty, double>
                {
                    [AnimationProperty.ScaleX] = scale,
                    [AnimationProperty.ScaleY] = scale,
                }, i == 0 ? "linear" : "smooth");
        }

        ok &= document.SetAnimationClip(outLayerId, start, cutFrame);
        ok &= document.SetAnimationClip(inLayerId, cutFrame, Math.Max(cutFrame + 1,
            document.Snapshot.Manifest.Timeline?.DurationFrames ?? cutFrame + durationFrames));
        return ok;
    }

    public static bool ApplyMatchCutWhipPan(EditorDocument document, Guid outLayerId, Guid inLayerId,
        int cutFrame, int durationFrames = 12, WhipDirection direction = WhipDirection.Right,
        double blurPx = 96, double overscan = 0.30) =>
        blurPx is >= 60 and <= 160 && direction is WhipDirection.Left or WhipDirection.Right
        && TransitionPresetLibrary.ApplyWhipPanTransition(document, outLayerId, inLayerId, cutFrame,
            durationFrames, moveRight: direction == WhipDirection.Right);

    public static bool ApplyParallaxWindowPass(EditorDocument document, Guid windowLayerId,
        Guid subjectLayerId, Guid backgroundLayerId, int startFrame, int durationFrames = 36,
        double nearDepth = 0.30, double focalDepth = 1.00, double farDepth = 2.50,
        double passStrength = 0.55, double apertureBlur = 1.0) =>
        nearDepth is >= 0.20 and <= 0.40 && passStrength is >= 0.35 and <= 0.75
        && Camera3DPresetLibrary.Apply3DDollyPush(document,
            [(windowLayerId, nearDepth), (subjectLayerId, focalDepth), (backgroundLayerId, farDepth)],
            startFrame, durationFrames, dollyStrength: passStrength, enableDepthOfField: true);

    public static bool ApplyCinemaScopeFinish(EditorDocument document, int startFrame = 0,
        int? endFrame = null, double aspect = 2.39, double grainAmount = 10, double grainSize = 1.2,
        double bloomStrength = 0.18, double bloomRadius = 64, double bloomThreshold = 0.82,
        bool letterbox = true)
    {
        if (grainAmount is < 6 or > 14 || bloomStrength is < 0.12 or > 0.25) return false;
        var manifest = document.Snapshot.Manifest;
        int outFrame = endFrame ?? manifest.Timeline?.DurationFrames ?? 120;
        bool ok = true;

        if (document.AddAdjustment(AdjustmentKind.Bloom) is { } bloom)
        {
            document.MutateAdjustment(bloom.Id, a => a.BloomSettings = new BloomSettings
            {
                Strength = bloomStrength,
                Radius = bloomRadius,
                Threshold = bloomThreshold,
            });
            ok &= document.SetAnimationClip(bloom.Id, startFrame, outFrame);
        }
        if (document.AddAdjustment(AdjustmentKind.Grain) is { } grain)
        {
            document.MutateAdjustment(grain.Id, a => a.GrainSettings = new GrainSettings
            {
                Amount = grainAmount,
                Size = grainSize,
                Roughness = 45,
                Seed = 0x0C69_2B01u,
            });
            ok &= document.SetAnimationClip(grain.Id, startFrame, outFrame);
        }
        if (!letterbox) return ok;

        int bar = (int)Math.Round((manifest.Height - manifest.Width / aspect) * 0.5);
        if (bar < 1) return ok;
        var image = new Surface(manifest.Width, manifest.Height);
        Array.Clear(image.Pixels);
        for (int y = 0; y < manifest.Height; y++)
        {
            if (y >= bar && y < manifest.Height - bar) continue;
            int row = y * image.Stride;
            for (int x = 0; x < manifest.Width; x++)
            {
                int p = row + x * 4;
                image.Pixels[p] = 0;
                image.Pixels[p + 1] = 0;
                image.Pixels[p + 2] = 0;
                image.Pixels[p + 3] = 255;
            }
        }
        using var import = document.BeginFileImport();
        var bars = import.AddImage(image, "Scope Bars 2.39");
        return ok & document.SetAnimationClip(bars.Id, startFrame, outFrame);
    }

    public static bool ApplyCrimsonEyeGlint(EditorDocument document, Guid subjectLayerId,
        double eyeX, double eyeY, int startFrame, int durationFrames = 10, double radiusPx = 44,
        double rayStrength = 0.62, double angleDeg = 6, double screenWash = 0.0)
    {
        if (screenWash is < 0 or > 0.12 || radiusPx is < 36 or > 56) return false;
        if (document.Snapshot.Manifest.Layers.All(l => l.Id != subjectLayerId)) return false;

        var flare = EyeFlarePreset.Add(document, "Crimson Glint", new PointD(eyeX, eyeY),
            Math.Clamp(radiusPx * 10.0, 320, 640), (startFrame, startFrame + durationFrames),
            0.98, 0.04, 0.12, angleDeg, rayStrength);
        return document.SetAnimationClip(flare.Id, startFrame, startFrame + durationFrames);
    }

    public static bool ApplyBeatPulseChain(EditorDocument document, Guid layerId,
        IReadOnlyList<AudioBeatDetector.BeatMarker> beats, double baseScale = 1.00,
        double pumpPeak = 1.028, double dropPeak = 1.045, int settleFrames = 4, double tiltDeg = 0.55,
        int tiltHoldFrames = 2, int minGapFrames = 6)
    {
        if (pumpPeak is < 1.02 or > 1.035 || dropPeak is < 1.03 or > 1.06) return false;
        var frames = beats.Where(b => b.Frame >= 0).OrderBy(b => b.Frame).ToList();
        int last = int.MinValue, sign = 1;
        bool ok = true;

        foreach (var beat in frames)
        {
            if (last != int.MinValue && beat.Frame - last < minGapFrames) continue;
            last = beat.Frame;
            double peak = beat.IsDrop ? dropPeak : pumpPeak;
            ok &= document.SetAnimationKeys(layerId, Math.Max(0, beat.Frame - 1),
                new Dictionary<AnimationProperty, double>
                {
                    [AnimationProperty.ScaleX] = baseScale,
                    [AnimationProperty.ScaleY] = baseScale,
                }, "linear");
            ok &= document.SetAnimationKeys(layerId, beat.Frame,
                new Dictionary<AnimationProperty, double>
                {
                    [AnimationProperty.ScaleX] = baseScale * peak,
                    [AnimationProperty.ScaleY] = baseScale * peak,
                }, "smooth");
            ok &= document.SetAnimationKeys(layerId, beat.Frame + settleFrames,
                new Dictionary<AnimationProperty, double>
                {
                    [AnimationProperty.ScaleX] = baseScale,
                    [AnimationProperty.ScaleY] = baseScale,
                }, "smooth");

            if (!beat.IsDrop) continue;
            double tilt = tiltDeg * sign;
            sign = -sign;
            ok &= document.SetAnimationKeys(layerId, beat.Frame,
                new Dictionary<AnimationProperty, double> { [AnimationProperty.Rotation] = tilt }, "linear");
            ok &= document.SetAnimationKeys(layerId, beat.Frame + tiltHoldFrames,
                new Dictionary<AnimationProperty, double> { [AnimationProperty.Rotation] = tilt }, "smooth");
            ok &= document.SetAnimationKeys(layerId, beat.Frame + tiltHoldFrames + settleFrames,
                new Dictionary<AnimationProperty, double> { [AnimationProperty.Rotation] = 0 }, "smooth");
        }
        return ok;
    }
}
```

Two notes on the binding: `document.SetAnimationKeys(layerId, frame, values, interpolation)` and
`document.SetAnimationClip(layerId, inFrame, outFrame)` are public on the current build — if a future
build closes them, route the same writes through `EditorAutomation.Apply(document, "editor_timeline",
args)` as §5.3 does. And remember the history granularity caveat at the top of this section: without
`PrepareAutomation`, each property write is its own undo step.

---

## 11. Appendix

### A. Measuring a hero's eye line, exactly

1. `editor_timeline {operation:"seek", frame: <settle frame>}`.
2. `editor_preview {view:"canvas", maxSide:1024}` → note `width`.
3. `editor_preview {view:"canvas", maxSide:1024, region:{x:800, y:250, width:400, height:300}}` →
   zoomed region; read the eye center in **region-local** coordinates, then add the region origin.
4. Scale: `documentX = previewX × documentWidth / previewWidth`.
5. Confirm the result against §1.3 (`y ∈ 330–430`). If it fails the band, move the camera, not the eye.

### B. Glossary

- **Overscan** — extra plate scale beyond 1.0 so camera motion never exposes the plate's edge.
- **Match cut** — a cut where a shape, center or velocity carries across the seam so the eye reads one
  continuous move.
- **Exponential velocity** — a speed profile sampled from `e^{kt}`, so acceleration is progressive
  rather than linear.
- **Pinhole magnification** — `d / (d − dz)`; the only honest way to fake 3D on flat cards.
- **Pump** — a 2.5–3.5 % scale hit on a beat. Above 6 % it becomes a throb.
- **Baked bars** — letterbox rendered into the pixels, as opposed to a player-side crop.
- **Property ownership** — exactly one system keying a given property on a given layer per shot.

### C. What this book deliberately does not do

- No yellow. No tilted display type. No full-frame flash. No `linear` move across a cut. No bare plate
  edges. No bar across a face. No effect stack deeper than five rows.
- No claim that any of this replaces an editor's judgment: the numbers are defaults, and a shot that
  breaks one of them on purpose should be able to name the reason in one sentence. If it cannot, it is
  an ad.
