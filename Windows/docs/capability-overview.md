# Windows capability overview

Every reusable capability in the Windows port lives in one class per file under
`Windows/src/Compositor.Core`, named either `*Library.cs` or `*Service.cs`. This document
catalogs all of them — 77 classes today — with a one-sentence statement of what each one
does, and cross-references the native WinUI panels and the MCP tools that expose them.

Every class listed is **Implemented** in the sense this documentation set uses: the code is
present in the Windows port. Test and manual verification coverage are reported separately and
should not be inferred from this catalog.

Each sentence is a condensation of the class's own `<summary>` comment, never a guess. If a
summary changes, its row here is stale; regenerate the list with:

```powershell
Get-ChildItem Windows/src/Compositor.Core -Recurse -Include *Library.cs,*Service.cs -File |
    Sort-Object Name
```

## How the catalog is organized

| Area | Classes | What belongs here |
| --- | ---: | --- |
| [1. Motion and effects](#1-motion-and-effects-动效) | 30 | Animation, transitions, generated graphics, camera work, mask timing |
| [2. Color](#2-color-调色) | 11 | Grading, LUTs, keying, optical looks, film frames |
| [3. Audio](#3-audio-音频) | 8 | Mixing, mastering, analysis, synthesis |
| [4. Export and delivery](#4-export-and-delivery-导出) | 7 | Encoders, render queues, edit lists, platform specs |
| [5. Typography and layout](#5-typography-and-layout-排版) | 15 | Type, captions, titles, composition geometry |
| [6. QC and review](#6-qc-and-review-质检) | 6 | Audits, diffs, notes, backups |
| **Total** | **77** | |

Two cross-reference sections follow the catalog:

- [7. WinUI panels](#7-winui-panels-winui-面板) maps every native panel entry to the classes
  behind its cards.
- [8. MCP tools](#8-mcp-tools-mcp) maps all 70 package tool names, and the live-editor tool
  family, back to those same classes.

Rules this document follows:

- Each class appears exactly once in sections 1–6, sorted by file name. Sections 7 and 8 are
  indexes, so they repeat class names without repeating descriptions.
- Sections 1–6 cover `*Library.cs` and `*Service.cs` only. A few helpers the MCP tools and
  panels depend on — `ProjectHealthAdvisor`, `ColorHistogramAnalyzer`, `ContactSheetExporter`,
  `ProjectTemplateFactory`, `TimelineStoryboardAssembler` — do not match that file pattern and
  are therefore named but not cataloged here.
- The MCP tool names in section 8 belong to the stdio server in `Windows/tools/Compositor.Mcp`.
  The family split between live-editor and package tools is described in
  [MCP integration](mcp.md).

## 1. Motion and effects (动效)

Animation, transitions, generated graphics, camera work and mask timing.

| Class | Capability |
| --- | --- |
| `AnalogFilmDamageLibrary.cs` | Four deterministic analog-damage presets — 16 mm scratches and dust, CRT scanlines, VHS tracking failure and 35 mm gate weave — drawn as overlay layers clipped to an exact frame range. |
| `AnimationExpressionLibrary.cs` | Bakes the five everyday After Effects expressions (wiggle, loopOut, bounce drop, damped pendulum, BPM pulse) into ordinary `.comp` keyframes, so playback needs no expression engine. |
| `AtmosphereBackdropLibrary.cs` | Generates four cinematic atmosphere plates — neon grid horizon, hyperspace starfield, volumetric smoke and a two-color gradient sky — as real animated layers from seeded arithmetic. |
| `Camera3DPresetLibrary.cs` | Writes AE-grade 3D camera moves onto the timeline's native transform and perspective tracks, with true `1 / (depth - dz)` parallax between its flat planes. |
| `CameraShakeLibrary.cs` | Adds handheld, impact-trauma and breathing-drift shake on top of an authored transform track, so a shake composes with existing keys instead of replacing them. |
| `CinemaFlowPresetLibrary.cs` | The v26 director façade: speed-graph moves, match-cut zoom and whip pan, a parallax pass, a scope finish, a crimson glint and a beat pulse, all written as native motion. |
| `CubicBezierEasingLibrary.cs` | An exact cubic-bezier speed-curve solver with twelve classic velocity presets, plus the timeline edit that stamps one segment of the curve onto a keyframe track. |
| `GlitchTransitionLibrary.cs` | Five deterministic AMV/MV glitch cuts — RGB chromatic split, whip-zoom flash, ink-splatter wipe, film burn and halftone dissolve — anchored on the cut frame. |
| `HomelanderVfxLibrary.cs` | Seven 1:1 graphic-novel primitives distilled from the reference music video — sunburst floor, slanted crimson bars, stripe backdrop, silhouette flood, 3D title card, lightning split and laser eyes. |
| `KeyframeCleanupAndQuantizeLibrary.cs` | Keyframe batch work: simplify an over-keyed curve, snap keys to a beat or step grid, reverse a segment and stretch timing, rewriting frame numbers only. |
| `LayerChoreographyLibrary.cs` | Whole-stack choreography — staggered entrances, an auto-arranged animated grid, mirrored horizontal motion and back-to-back sequencing — written as ordinary transform tracks that stay editable. |
| `MangaOverlayLibrary.cs` | Four deterministic comic overlays — radial speed lines, directional action lines, a halftone dot screen and panel gutters — for live-action comic adaptations. |
| `MaskFeatherAndMorphologyLibrary.cs` | Alpha-channel refinement for masks and mattes: feather, erode, dilate, choke and invert the coverage of one raster layer. |
| `MaskRevealLibrary.cs` | Five AE-grade matte reveals — iris, diagonal slash, seven-slat Venetian blinds, split curtain and cross-star zoom — authored as real per-frame matte plates. |
| `MotionCurvePresetLibrary.cs` | Bakes four physical motion curves — spring, elastic pop, anticipation whip and S-curve settle — onto a transform track as one ordinary key per frame. |
| `MotionEchoTrailLibrary.cs` | Echo and afterimage trails for one moving layer: delayed fading echo stacks, red/cyan chromatic ghost pairs and the other trail modes. |
| `MotionGraphicsTemplateLibrary.cs` | Four broadcast and title-design templates — lower third, camera REC HUD, callout pointer and split-reveal title — stamped onto a timeline from ordinary layers and keys. |
| `MotionPathArcLibrary.cs` | Bakes arc, orbit and figure-eight motion paths into the ordinary position (and optional rotation) tracks, so a flight stays editable frame by frame. |
| `MotionShapeLibrary.cs` | Four AE Shape Layer-grade procedural graphics — shockwave ring, target reticle, animated progress bar and star-burst pop — authored as real animated layers. |
| `NeonStrokeLibrary.cs` | Three non-clipping outer finishes for a transparent cutout — sharp sticker contour, smooth neon glow and hard comic offset shadow — painted from an exact distance field. |
| `PerspectiveShowcaseLibrary.cs` | Three 3D showcase moves — floating card tilt, multi-layer orbit carousel and comic page flip — authored on the timeline's native perspective tracks. |
| `ProceduralTextureLibrary.cs` | Four deterministic material plates — brushed metal, vintage paper, comic halftone and a blueprint grid — rasterized at canvas size with no source asset. |
| `PuppetPresetLibrary.cs` | Builds the control mesh that puppet pin animation needs and ships the four one-step performances the motion panel offers: breathing, arm raise, eye-widen snap and cape whip. |
| `TensionPresetLibrary.cs` | High-tension graphic-novel motion presets — star-void detonation, foreground sweep wipe and pop-cutout impact — built to pair with real 180°–270° AE motion blur. |
| `TimeRemapLibrary.cs` | After Effects-style time remapping, an authored speed graph applied to one layer's existing keyframes. |
| `TimelineRetimeLibrary.cs` | Converts a project's frame rate (24 / 30 / 60 / 120 fps) or scales its global playback speed as one undoable, lossless time-base change. |
| `TransitionPackLibrary.cs` | Four shot-to-shot cuts — dip to color, whip push, zoom punch and cross dissolve — composed from native clips and opacity/transform keys. |
| `TransitionPresetLibrary.cs` | Five one-step-undo transitions that add a clipped creative adjustment layer whose effect amount is keyed to a sharp peak exactly on the cut frame. |
| `VfxPresetLibrary.cs` | One-step-undo high-impact animation and composite VFX presets built strictly from native keyframes, clipping masks, element motion effects and adjustment layers. |
| `WeatherAndEmbersLibrary.cs` | Five drop-in weather looks — rain storm, snowfall drift, fire embers, sakura petals and electric sparks — written as one native particle adjustment layer. |

## 2. Color (调色)

Grading, LUTs, keying, optical looks and film frames.

| Class | Capability |
| --- | --- |
| `ChromaKeyAndDespillLibrary.cs` | Chroma keying and spill suppression for green, blue or a custom key color in a single RGBA pass, measured in luma-normalized YCbCr distance. |
| `CinemaStyleBundleLibrary.cs` | Whole-delivery suites — film LUT stack, 35 mm grain, edge vignette, optical glare and an optional 2.39:1 letterbox — authored as native, re-editable rows in one undo step. |
| `ColorGradePresetLibrary.cs` | The eight built-in studio grades, each a short stack of native adjustment layers grouped into one named folder so the look undoes in a single step. |
| `ColorMatchTransferLibrary.cs` | Reinhard statistics color transfer that measures a reference's YCbCr mean and deviation and moves a target plate onto that distribution. |
| `CubeLutLibrary.cs` | The standalone `.cube` 3D LUT engine: a hand-written reader and writer for the Adobe/DaVinci interchange format, four built-in looks, a trilinear buffer applier and one undoable layer operation. |
| `FilmLutLibrary.cs` | Six cinema looks baked into 33³ cube tables, a reader for any standard `.cube` file, and one undoable operation that grades a non-destructive copy of a layer. |
| `ImageSharpenAndDenoiseLibrary.cs` | Unsharp-mask sharpening, 3×3 median denoise and mid-tone-weighted clarity in one deterministic RGBA pass. |
| `LensOpticsPresetLibrary.cs` | Four camera-lens looks — fisheye barrel or pincushion impact, edge chromatic dispersion, an anamorphic vignette and a tilt-shift focus band — written as pure C# pixel resampling. |
| `OpticalFlareLibrary.cs` | Four AE Optical Flares-style artifacts — anamorphic streak, hexagonal bokeh ghosts, prism light leak and spotlight sweep — painted procedurally inside a frame window. |
| `PaletteHarmonyLibrary.cs` | A color-harmony engine that extracts a surface's dominant colors, derives complementary, triadic and contrast-text colors, and can build a cinematic swatch bar. |
| `VignetteAndFilmFrameLibrary.cs` | Four frame and viewfinder looks — 2.39:1 cinema letterbox, perforated 35 mm film strip, instant-photo frame and a camera viewfinder HUD — as ordinary editable layers. |

## 3. Audio (音频)

Mixing, mastering, analysis and synthesis, all dependency-free on plain `float` samples.

| Class | Capability |
| --- | --- |
| `AudioBeatSyncLibrary.cs` | Reads local WAV cues, measures full-band and low-band onset strength, thins peaks into beat markers and keys a scale punch, plus an accent flash, at every hit. |
| `AudioDuckingAndFadeLibrary.cs` | Audio finishing: raised-cosine fades that reach exact silence, a voice-driven sidechain, an equal-power crossfade and peak normalization to a target dBFS. |
| `AudioEqAndLimiterLibrary.cs` | The five RBJ cookbook biquads shaped into five mastering presets, plus a zero-latency soft-knee limiter that cannot let a sample past its ceiling. |
| `AudioMixLibrary.cs` | A self-contained multitrack mixer: aligns sources to one sample rate, sums them at their offsets, ducks the bed under narration and writes one 16-bit stereo WAV. |
| `AudioPitchAndSpeedLibrary.cs` | Time shaping for cues: linear or cubic rate resampling, a frame-accurate reverse, a crossfaded seamless loop and a silence trim. |
| `AudioVisualizerLibrary.cs` | Analyzes a cue into per-frame spectra and paints spectrum bars, a radial ring or a glowing oscilloscope as one editable image layer per frame. |
| `AudioWaveformEnvelopeLibrary.cs` | Timeline audio analysis: a fixed-width peak envelope for drawing, the silent spans a jump cut removes, and the loudness figures that say whether a cue sits right. |
| `SfxSynthLibrary.cs` | Procedural sound design: five high-energy effects synthesized sample by sample, a 48 kHz 16-bit stereo WAV writer and a whole-track mixer with soft limiting. |

## 4. Export and delivery (导出)

Encoders, render queues, edit lists and the delivery specifications of the platforms.

| Class | Capability |
| --- | --- |
| `BatchRenderQueueService.cs` | An ordered, thread-safe render queue over saved `.comp` packages: enqueue, dry-run check, then render one at a time with per-job status and result. |
| `ChapterMarkerAndTocLibrary.cs` | Derives a table of contents from the timeline and round-trips it between `00:00 Title` descriptions and `;FFMETADATA1` chapter documents. |
| `ExportPresetLibrary.cs` | The six built-in export targets — YouTube, Bilibili, TikTok, Reels, cinema scope and AMV — plus the non-stretching smart reframe that carries a project onto one. |
| `LayerProxyAndDownscaleLibrary.cs` | The offline editing-proxy engine: a deterministic RGBA8 downscaler and the project pass that trades raster resolution for animation and export speed without moving anything. |
| `SocialMediaExportPresetLibrary.cs` | The mainstream platform delivery specifications, an audit of a project against one of them, and the deterministic FFmpeg argument list that renders it. |
| `TimelineEdlLibrary.cs` | Exports a timeline as a CMX 3600 EDL or a CSV cut sheet and reads either form back into timeline cuts. |
| `VideoExportService.cs` | Native MP4 export for a whole timeline: batched parallel rendering into a streaming hardware or libx264 process, optional muxed audio, live progress and cancellation. |

## 5. Typography and layout (排版)

Type, captions, titles, marks and composition geometry.

| Class | Capability |
| --- | --- |
| `AspectRatioReframeLibrary.cs` | One-click aspect-ratio reframe: the canvas becomes the target size and every placement, mask, guide and position key rides one uniform transform, with no resampling. |
| `CompositionLibrary.cs` | The local design library: publishes reusable static compositions as ordinary `.comp` packages with a preview poster, then lists and loads them under a source-byte budget. |
| `CreditsAndEndCardLibrary.cs` | Three finishing pieces: a two-column scrolling end-credit roll, a semi-transparent corner watermark and a two-frame platform end card. |
| `KineticLyricsLibrary.cs` | Parses `.srt` and `.lrc` timing and typesets a lyric stack onto the timeline, one clipped text layer per line. |
| `KineticTitleWave2Library.cs` | Four high-burn titles: a typewriter with a blinking caret, a hacker scramble that decodes, an RGB-split glitch headline and a word-by-word slam. |
| `LayerAlignmentAndDistributeLibrary.cs` | Aligns, distributes and grid-arranges selected layers on the canvas in one undoable step each, without touching a single pixel. |
| `SmartCaptionLayoutLibrary.cs` | Four caption layouts that solve the two real subtitle problems: staying inside the safe area and staying off the subject of the shot. |
| `SmartCropAndRuleOfThirdsLibrary.cs` | Finds what a raster layer is actually about, then frames it on rule-of-thirds intersections, golden-section points or the centered hero position. |
| `SplitScreenLayoutLibrary.cs` | Four multi-picture layouts — two-way split, four-quadrant grid, picture-in-picture and split divider bars — as ordinary placements and transform tracks that stay editable. |
| `SrtSubtitleImportExportLibrary.cs` | Reads, writes and typesets subtitles in the two exchange formats every player uses: SubRip `.srt` and WebVTT `.vtt`. |
| `SubtitleStylePresetLibrary.cs` | Five professional subtitle skins that restyle every text layer of a document in one undoable step, leaving the copy, alignment and boxes alone. |
| `ThumbnailPosterLibrary.cs` | Four thumbnail and poster covers — impact headline, showdown, minimal magazine and neon — built from ordinary editable layers, one undo step each. |
| `TypographyPresetLibrary.cs` | One-step-undo kinetic typography presets built from native text layers, keyframes, layer motion effects and clipped adjustment layers. |
| `VectorBadgeLibrary.cs` | Resolution-independent, anti-aliased vector badges — speech balloon, lightning bolt, neon pill label, arrow and star — one undoable layer per call. |
| `WatermarkAndBrandingLibrary.cs` | The four marks a picture carries: a broadcaster corner bug, a tiled screener watermark, a social handle bar and a review slate with version and timecode. |

## 6. QC and review (质检)

Audits, diffs, review notes and project safety.

| Class | Capability |
| --- | --- |
| `AssetDeduplicationAndCleanupLibrary.cs` | The asset inspection and slimming engine: measures the raster asset table, finds orphaned and byte-identical entries, and reclaims them in one undoable step. |
| `ColorBlindnessSimulationLibrary.cs` | Color-accessibility QC: Machado protanopia, deuteranopia and tritanopia simulation (plus achromatopsia), and WCAG 2.1 contrast scoring of every text layer. |
| `ProjectBackupAndVersionLibrary.cs` | Milestone backups of a `.comp` package that can be listed, verified by loading and restored in one call, with a cap on how many old backups are kept. |
| `ProjectMetadataAndCreditsAuditLibrary.cs` | The production delivery sheet: canvas and timeline facts, layer inventory, fonts used, a SHA-256 asset ledger, media sources and coverage in one read. |
| `TimelineMarkerAndNoteLibrary.cs` | Director review annotations: structured notes on individual frames, filtered by category and range, exported as a CSV cut sheet or a Markdown review list. |
| `TimelineSnapshotDiffLibrary.cs` | A precise structural diff between two project snapshots, the report it produces, and a comparison against a live document's newest undo baseline. |

## 7. WinUI panels (WinUI 面板)

The WinUI surface does not reimplement anything: every card picks arguments and calls one of
the classes above, usually committing exactly one Undo step. The panels below are the ones
that surface catalog classes.

### 7.1 Motion-effects library cards

The searchable, filterable effect list behind the Motion Effects menu hosts most of the
one-click work. Each suite file is a thin shell over the libraries in its row: it picks the
arguments, calls the library, and reports what the library built.

| Panel / suite file | What it adds | Classes behind it |
| --- | --- | --- |
| Cinema Suite (`MainWindow.CinemaSuite.cs`) | Film-LUT picker, two widescreen flares, storyboard contact sheet export | `FilmLutLibrary`, `OpticalFlareLibrary`, `ContactSheetExporter` |
| Delivery Suite (`MainWindow.DeliverySuite.cs`) | Offline proxies, alpha edge refinement, platform delivery audit | `LayerProxyAndDownscaleLibrary`, `MaskFeatherAndMorphologyLibrary`, `SocialMediaExportPresetLibrary` |
| Editing Power Suite (`MainWindow.EditingPowerSuite.cs`) | Scene transition, color match transfer, align / distribute / grid | `TransitionPackLibrary`, `ColorMatchTransferLibrary`, `LayerAlignmentAndDistributeLibrary` |
| Finish Suite (`MainWindow.FinishSuite.cs`) | Weather looks, non-clipping outer finishes, edit-list export | `WeatherAndEmbersLibrary`, `NeonStrokeLibrary`, `TimelineEdlLibrary` |
| Layout Suite (`MainWindow.LayoutSuite.cs`) | Multi-picture layouts, motion paths, kinetic titles | `SplitScreenLayoutLibrary`, `MotionPathArcLibrary`, `KineticTitleWave2Library` |
| Pro Toolkit (`MainWindow.ProToolkit.cs`) | Project-health dialog plus quick effects | `CameraShakeLibrary`, `GlitchTransitionLibrary`, `MangaOverlayLibrary`, `ProjectHealthAdvisor` |
| Publishing Suite (`MainWindow.PublishingSuite.cs`) | Branding marks, subtitle exchange, asset audit and cleanups | `WatermarkAndBrandingLibrary`, `SrtSubtitleImportExportLibrary`, `AssetDeduplicationAndCleanupLibrary` |
| Review Suite (`MainWindow.ReviewSuite.cs`) | Color accessibility, sharpen / denoise / clarity, director notes | `ColorBlindnessSimulationLibrary`, `ImageSharpenAndDenoiseLibrary`, `TimelineMarkerAndNoteLibrary` |
| Studio Suite (`MainWindow.StudioSuite.cs`) | Thumbnail covers, chroma key, chapter markers | `ThumbnailPosterLibrary`, `ChromaKeyAndDespillLibrary`, `ChapterMarkerAndTocLibrary` |
| Style and Expression (`MainWindow.StyleAndExpr.cs`) | Blockbuster style bundles, baked expressions | `CinemaStyleBundleLibrary`, `AnimationExpressionLibrary` |
| Template and Audit (`MainWindow.TemplateAndAudit.cs`) | One-click project templates, procedural textures, frame histogram | `ProceduralTextureLibrary`, `ProjectTemplateFactory`, `ColorHistogramAnalyzer` |
| Workflow Suite (`MainWindow.WorkflowSuite.cs`) | Smart composition, subtitle skins, milestone backups | `SmartCropAndRuleOfThirdsLibrary`, `SubtitleStylePresetLibrary`, `ProjectBackupAndVersionLibrary` |
| Card list (`MainWindow.MotionEffects.cs`) | 3D camera moves, studio grades, cut transitions, kinetic typography, puppet performances, graphic-novel VFX | `Camera3DPresetLibrary`, `ColorGradePresetLibrary`, `TransitionPresetLibrary`, `TypographyPresetLibrary`, `PuppetPresetLibrary`, `HomelanderVfxLibrary`, `TensionPresetLibrary`, `VfxPresetLibrary` |

### 7.2 Dedicated dialogs and commands

| Entry | What it does | Classes behind it |
| --- | --- | --- |
| Audio Beat Sync (WAV)… (`MainWindow.BeatSync.cs`) | Keys an impact on the selected layer at every detected hit, then reports hit count and tempo | `AudioBeatSyncLibrary` |
| Reframe Aspect Ratio… and Retime / Convert FPS… (`MainWindow.ReframeAndRetime.cs`) | One-click canvas reframe; frame-rate conversion or global speed change | `AspectRatioReframeLibrary`, `TimelineRetimeLibrary` |
| Composition library panel (`MainWindow.CompositionLibrary.cs`) | Publish, browse and insert saved designs as independent instances | `CompositionLibrary` |

## 8. MCP tools (MCP)

Two tool families share the `editor_*` prefix. Section 8.1 lists the package tools the server
registers per feature — most are backed by a catalog class, and the five that are not name
their `Compositor.Core` helper in the class column. Section 8.2 lists the live-editor tools,
which the running app answers itself. See [MCP integration](mcp.md) for parameters and the
full protocol contract.

### 8.1 Package tools (70)

| Tool | Class | Area |
| --- | --- | --- |
| `editor_analog_damage` | `AnalogFilmDamageLibrary` | Motion |
| `editor_apply_bezier_curve` | `CubicBezierEasingLibrary` | Motion |
| `editor_apply_expression` | `AnimationExpressionLibrary` | Motion |
| `editor_apply_film_lut` | `FilmLutLibrary` | Color |
| `editor_apply_style_bundle` | `CinemaStyleBundleLibrary` | Color |
| `editor_assemble_storyboard` | `TimelineStoryboardAssembler` (outside this catalog) | — |
| `editor_asset_cleanup` | `AssetDeduplicationAndCleanupLibrary` | QC |
| `editor_atmosphere_backdrop` | `AtmosphereBackdropLibrary` | Motion |
| `editor_audio_ducking` | `AudioDuckingAndFadeLibrary` | Audio |
| `editor_audio_eq` | `AudioEqAndLimiterLibrary` | Audio |
| `editor_audio_speed` | `AudioPitchAndSpeedLibrary` | Audio |
| `editor_audio_visualizer` | `AudioVisualizerLibrary` | Audio |
| `editor_audio_waveform` | `AudioWaveformEnvelopeLibrary` | Audio |
| `editor_audit_project_health` | `ProjectHealthAdvisor` (outside this catalog) | QC |
| `editor_batch_render` | `BatchRenderQueueService` | Export |
| `editor_camera_shake` | `CameraShakeLibrary` | Motion |
| `editor_chapter_markers` | `ChapterMarkerAndTocLibrary` | Export |
| `editor_choreograph_layers` | `LayerChoreographyLibrary` | Motion |
| `editor_chroma_key` | `ChromaKeyAndDespillLibrary` | Color |
| `editor_color_accessibility` | `ColorBlindnessSimulationLibrary` | QC |
| `editor_color_histogram` | `ColorHistogramAnalyzer` (outside this catalog) | QC |
| `editor_color_match` | `ColorMatchTransferLibrary` | Color |
| `editor_credits_endcard` | `CreditsAndEndCardLibrary` | Typography |
| `editor_cube_lut` | `CubeLutLibrary` | Color |
| `editor_export_contact_sheet` | `ContactSheetExporter` (outside this catalog) | Export |
| `editor_export_edl` | `TimelineEdlLibrary` | Export |
| `editor_export_video_hq` | `VideoExportService` | Export |
| `editor_extract_palette` | `PaletteHarmonyLibrary` | Color |
| `editor_film_frame` | `VignetteAndFilmFrameLibrary` | Color |
| `editor_glitch_transition` | `GlitchTransitionLibrary` | Motion |
| `editor_image_enhance` | `ImageSharpenAndDenoiseLibrary` | Color |
| `editor_import_lyrics` | `KineticLyricsLibrary` | Typography |
| `editor_keyframe_tools` | `KeyframeCleanupAndQuantizeLibrary` | Motion |
| `editor_kinetic_title_v2` | `KineticTitleWave2Library` | Typography |
| `editor_layer_align` | `LayerAlignmentAndDistributeLibrary` | Typography |
| `editor_layer_proxy` | `LayerProxyAndDownscaleLibrary` | Export |
| `editor_lens_optics` | `LensOpticsPresetLibrary` | Color |
| `editor_manga_overlay` | `MangaOverlayLibrary` | Motion |
| `editor_mask_morphology` | `MaskFeatherAndMorphologyLibrary` | Motion |
| `editor_mask_reveal` | `MaskRevealLibrary` | Motion |
| `editor_mix_audio_tracks` | `AudioMixLibrary` | Audio |
| `editor_motion_curve` | `MotionCurvePresetLibrary` | Motion |
| `editor_motion_echo` | `MotionEchoTrailLibrary` | Motion |
| `editor_motion_graphics` | `MotionGraphicsTemplateLibrary` | Motion |
| `editor_motion_path` | `MotionPathArcLibrary` | Motion |
| `editor_motion_shape` | `MotionShapeLibrary` | Motion |
| `editor_neon_stroke` | `NeonStrokeLibrary` | Motion |
| `editor_optical_flare` | `OpticalFlareLibrary` | Color |
| `editor_perspective_showcase` | `PerspectiveShowcaseLibrary` | Motion |
| `editor_procedural_texture` | `ProceduralTextureLibrary` | Motion |
| `editor_project_backup` | `ProjectBackupAndVersionLibrary` | QC |
| `editor_project_manifest_sheet` | `ProjectMetadataAndCreditsAuditLibrary` | QC |
| `editor_project_template` | `ProjectTemplateFactory` (outside this catalog) | — |
| `editor_reframe_aspect_ratio` | `AspectRatioReframeLibrary` | Typography |
| `editor_retime_timeline` | `TimelineRetimeLibrary` | Motion |
| `editor_scene_transition` | `TransitionPackLibrary` | Motion |
| `editor_smart_caption` | `SmartCaptionLayoutLibrary` | Typography |
| `editor_smart_crop` | `SmartCropAndRuleOfThirdsLibrary` | Typography |
| `editor_snapshot_diff` | `TimelineSnapshotDiffLibrary` | QC |
| `editor_social_export_preset` | `SocialMediaExportPresetLibrary` | Export |
| `editor_split_screen` | `SplitScreenLayoutLibrary` | Typography |
| `editor_srt_subtitle` | `SrtSubtitleImportExportLibrary` | Typography |
| `editor_subtitle_style` | `SubtitleStylePresetLibrary` | Typography |
| `editor_synth_sfx` | `SfxSynthLibrary` | Audio |
| `editor_thumbnail_poster` | `ThumbnailPosterLibrary` | Typography |
| `editor_timeline_notes` | `TimelineMarkerAndNoteLibrary` | QC |
| `editor_time_remap` | `TimeRemapLibrary` | Motion |
| `editor_vector_badge` | `VectorBadgeLibrary` | Typography |
| `editor_watermark_branding` | `WatermarkAndBrandingLibrary` | Typography |
| `editor_weather_particles` | `WeatherAndEmbersLibrary` | Motion |

### 8.2 Live-editor tools

These operate on the document the app has open, through `MainWindow.EditorMcp.cs` and the
automation dispatcher in `EditorAutomation.cs`.

| Tool | What it drives | Catalog classes reached |
| --- | --- | --- |
| `editor_list` | Lists the running Compositor editor processes a client can attach to | — |
| `editor_state` | Full document, timeline and history snapshot that every other call is checked against | — |
| `editor_preview` | Rendered preview of the current canvas | — |
| `editor_open`, `editor_save`, `editor_export` | Open, save and export the live document | — |
| `editor_history` | Undo and redo through the app's own history | — |
| `editor_select` | All, rectangle, ellipse, lasso, imported-mask and feathered selections, combined with replace, add or subtract | — |
| `editor_batch` | 1–32 local editing commands in one undo step, with aliases for created layers | — |
| `editor_text`, `editor_adjustment`, `editor_mask`, `editor_layout` | Text, adjustment-layer, mask and layout operations | — |
| `editor_timeline` | Clip windows, timeline length and per-effect amount keys | — |
| `editor_layer_*` | Select, rename, visibility, opacity, blend, transform, reorder, duplicate, delete, import, import SVG | — |
| `editor_trim_layer`, `editor_mask_color`, `editor_media`, `editor_shot` | Trim a clip, tint a mask, import, place, split, detach or export video and audio, insert a saved `.comp` as a shot | — |
| `editor_library` | `list`, `publish`, `newSequence`, `insert`, `openOriginal` on the local design library | `CompositionLibrary` |
| `editor_motion_effects` | Shake, trail and shadow-morph stacks, plus the six MV presets | `VfxPresetLibrary` |
| `editor_cinema_flow` | Speed-graph moves, match cuts, parallax pass, scope finish, crimson glint, beat pulse and the tension beats | `CinemaFlowPresetLibrary`, `TensionPresetLibrary`, `HomelanderVfxLibrary` |
| `editor_puppet` | Puppet pin detect, create and update, optional person rig and bone chains | — |
| `editor_web_scene` | Editable web composition layers, rasterized from local source | — |
| `editor_ai_prepare`, `editor_ai_import`, `editor_ai_start`, `editor_ai_accept`, `editor_ai_cancel` | The AI image-request lifecycle and the local input/result exchange | — |

Six classes are driven by a native panel rather than by any MCP tool: `AudioBeatSyncLibrary`
(the Audio Beat Sync command) and `Camera3DPresetLibrary`, `ColorGradePresetLibrary`,
`TransitionPresetLibrary`, `TypographyPresetLibrary` and `PuppetPresetLibrary` (the
motion-effects card list). Two more sit outside both indexes: `ExportPresetLibrary` has no
WinUI or MCP call site in the current tree — its reframe helper is used by
`AspectRatioReframeLibrary` — and `CubeLutLibrary` is reached only through `editor_cube_lut`
in section 8.1.
