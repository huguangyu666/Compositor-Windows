# Export presets, smart reframe and beat sync

`ExportPresetLibrary` owns the built-in delivery targets and the smart reframe that carries an
open project onto one of them. `AudioBeatDetector` finds the drum hits and drops in a WAV file so
animation can land on the music. Together with `VfxPresetLibrary.ApplyBeatZoomPump` they make a
one-click vertical AMV delivery without an external audio or video library.

The three types are implemented in `Compositor.Core`:

- `Windows/src/Compositor.Core/Editing/ExportPresetLibrary.cs`
- `Windows/src/Compositor.Core/Editing/AudioBeatDetector.cs`
- `Windows/src/Compositor.Core/Editing/VfxPresetLibrary.cs`

Unit coverage is in `Windows/tests/Compositor.Core.Tests/ExportPresetLibraryTests.cs` for the
preset table and reframe, and in
`Windows/tests/Compositor.Core.Tests/AudioBeatDetectorTests.cs` for synthesized RIFF WAVs.

## Built-in presets

`ExportPresetLibrary.All` returns the six presets in menu order; the ids are the stable keys used
by storage and automation, and the canvas is exactly what the encoder renders.

| Id | Menu name | Canvas | Frame rate | Video bitrate | Aspect | Typical delivery |
| --- | --- | --- | --- | --- | --- | --- |
| `youtube_1080p60` | YouTube 1080p60 | 1920 × 1080 | 60 fps | 12,000 kbps | 16:9 | Standard YouTube upload |
| `bilibili_4k30` | Bilibili 4K30 | 3840 × 2160 | 30 fps | 24,000 kbps | 16:9 | 4K Bilibili upload |
| `tiktok_vertical` | TikTok Vertical | 1080 × 1920 | 30 fps | 10,000 kbps | 9:16 | TikTok / Douyin vertical |
| `reels_vertical60` | Reels Vertical 60 | 1080 × 1920 | 60 fps | 14,000 kbps | 9:16 | Reels / Douyin, 60 fps |
| `cinema_scope` | Cinema Scope | 2560 × 1080 | 24 fps | 16,000 kbps | 2.39:1 | 2.39:1 scope presentation |
| `amv_720p30` | AMV 720p30 | 1280 × 720 | 30 fps | 8,000 kbps | 16:9 | Lightweight AMV master |

`cinema_scope` renders a 2560 × 1080 raster, which is 2.37:1, and labels it with the nominal
2.39:1 scope aspect; every other label matches its canvas ratio exactly. The 1080-high raster keeps
scope delivery compatible with a standard 1080 pipeline at a small, deliberate difference from the
nominal ratio.

### Looking a preset up

`Find` trims whitespace and ignores case, and returns the very instance the menu enumerates, so a
stored or typed id resolves without a copy:

```csharp
var preset = ExportPresetLibrary.Find("  TikTok_Vertical ");
if (preset is not null)
{
    Console.WriteLine($"{preset.Name}: {preset.Width}×{preset.Height} @ {preset.Fps} fps");
}
```

`Find` returns `null` for empty, whitespace or unknown ids. `All` is read-only.

## Smart reframe

`ReframeCopy(source, targetWidth, targetHeight, coverFill)` clones the manifest through
`ManifestJson` — the source project is never mutated — and maps every placement through one
canvas-to-canvas transform:

```
x' = x · scale + offsetX      y' = y · scale + offsetY
```

A single factor does both axes. Scaling them separately is exactly the stretch that turns a wide
subject into a tall one, so it never happens. The same map is applied to each artwork layer's
transform, an attached mask's placement, the guides, and the `PositionX` / `PositionY` animation
keys, which store absolute document centers.

### Cover versus contain

| | Cover (`coverFill: true`, default) | Contain (`coverFill: false`) |
| --- | --- | --- |
| Scale | `max(targetW/sourceW, targetH/sourceH)` | `min(targetW/sourceW, targetH/sourceH)` |
| Frame | Filled edge to edge | Whole picture visible |
| Offset | Zero or negative — artwork overflows and is cropped | Zero or positive — letterbox or pillarbox |
| Use when | The delivery must be full-bleed | Cropping would cut the subject, title or credits |

A 1920 × 1080 master lands on each target like this:

| Target | Fit | Scale | Artwork after reframe | Offset | Visible result |
| --- | --- | --- | --- | --- | --- |
| 1080 × 1920 (TikTok / Reels) | Cover | 1.7778 | 3413.3 × 1920 | −1166.7, 0 | Full height, 68% of the width cropped |
| 1080 × 1920 (TikTok / Reels) | Contain | 0.5625 | 1080 × 607.5 | 0, 656.25 | Full frame, letterboxed top and bottom |
| 2560 × 1080 (Cinema Scope) | Cover | 1.3333 | 2560 × 1440 | 0, −180 | Full width, 12.5% cropped from top and bottom |
| 2560 × 1080 (Cinema Scope) | Contain | 1.0 | 1920 × 1080 | 320, 0 | Full frame, pillarboxed left and right |
| 3840 × 2160 (Bilibili 4K) | Either | 2.0 | 3840 × 2160 | 0, 0 | Exact 2× enlargement |
| 1280 × 720 (AMV) | Either | 0.6667 | 1280 × 720 | 0, 0 | Exact 2/3 reduction |

Two consequences are worth planning for: cover on a 16:9 → 9:16 delivery keeps only about 31.6% of
the original width, and cover on a 16:9 → 2.39:1 delivery crops the top and bottom. Keep the
subject near the center of the 16:9 frame, or pick contain when the composition cannot lose an
edge.

### What the reframe moves

| Element | Reframed? | Notes |
| --- | --- | --- |
| Image, text, shape, video and web-scene layers | Yes | Transform origin and size through the same map |
| Mask placement (linked or detached) | Yes | Stays on the artwork it belongs to |
| Canvas guides | Yes | Position scaled, then the axis-appropriate offset |
| `PositionX` / `PositionY` keys | Yes | Absolute document centers, so they take the same map |
| `ScaleX` / `ScaleY`, rotation, opacity keys | No | Ratios and rotations are frame-independent |
| Rotation, flips and sampling | Preserved | Only origin and size move |
| Groups and adjustment layers | No | They carry no artwork; their children move |
| Layer pixels | Shared by reference | A reframed copy costs no image memory until edited |

An axis that would fall below the format's one-pixel floor grows to one pixel; ordinary artwork
keeps its exact ratio.

### Contract and errors

- The source is validated before and after the reframe, so a damaged manifest cannot be scaled
  into a plausible-looking snapshot.
- Images, masks and media files are shared, not copied; saving the copy writes its own assets.
- Reframing to the same size returns an independent copy and does no arithmetic.
- `ArgumentNullException` for a null snapshot.
- `ArgumentOutOfRangeException` when a target side is below 1 or above `Limits.MaxSide` (30,000).
- `ProjectFormatException` when the source, or the reframed result, is not a valid project.

```csharp
var preset = ExportPresetLibrary.Find("tiktok_vertical")!;
var source = document.CaptureSave().Snapshot;
ProjectSnapshot vertical = ExportPresetLibrary.ReframeCopy(source, preset.Width, preset.Height);
ProjectValidator.Validate(vertical.Manifest);
```

## Beat detection from WAV

`AudioBeatDetector` reads a standard RIFF/WAVE file and returns one `BeatMarker` per onset. It
needs no native library, so detection is deterministic and identical on every run.

| Member | Input |
| --- | --- |
| `DetectFromWav(path, fps, maxFrames, minGapSeconds)` | A file path. A missing path returns an empty list instead of throwing. |
| `DetectFromWavBytes(wav, fps, maxFrames, minGapSeconds)` | In-memory RIFF bytes. |
| `DetectFromMonoSamples(mono, sampleRate, fps, maxFrames, minGapSeconds)` | Normalized mono samples in `[-1, 1]`. |

| Parameter | Default | Meaning |
| --- | --- | --- |
| `fps` | 30 | Frame rate the reported frames are counted in. Detect at the timeline's frame rate. |
| `maxFrames` | 3600 | Analysis budget. Markers at or beyond this frame are dropped. |
| `minGapSeconds` | 0.24 | Deduplication window; the stronger of two onsets inside it survives. |

### Supported sample layouts

| Format tag | Sample size | Decoding |
| --- | --- | --- |
| PCM (1) | 8-bit | Unsigned samples centered on 128 |
| PCM (1) | 16-bit | Signed little-endian, normalized by 32768 |
| PCM (1) | 24-bit | Signed 24-bit little-endian, normalized by 8388608 |
| IEEE float (3) | 32-bit | Little-endian single precision |
| Any | Any channel count | Channels are averaged into mono |

32-bit integer PCM is not decoded; export it as 32-bit IEEE float or as 16/24-bit PCM instead.
Sample rates are clamped to at least 8,000 Hz, and audio shorter than 100 ms cannot produce a
marker.

### The markers

| Field | Type | Meaning |
| --- | --- | --- |
| `Frame` | `int` | `round(Seconds × fps)`; the frame to key animation on |
| `Seconds` | `double` | Time of the onset window that triggered the marker |
| `Strength` | `double` | Rise normalized against the strongest onset in the file, in `(0, 1]`; the strongest is exactly 1.0 |
| `IsDrop` | `bool` | True when the onset reaches 68% of the strongest one |

Detection works on overlapping RMS energy windows: the hop is one hundredth of the sample rate
(10 ms at 44.1 kHz, never under 128 samples) and each window spans two hops. The novelty curve is
the half-wave rectified positive energy difference, so loud sustained audio does not register —
only a rise does. A local maximum is accepted when it clears an adaptive threshold of the local
mean plus the larger of 1.5% of the strongest onset and 1.15 local standard deviations taken over
25 hops each way (about ±250 ms at 44.1 kHz). That keeps quiet passages usable without turning
room noise into beats.

### Empty answers

These all return an empty list rather than throwing, so a background scan can call the detector
without a guard:

| Condition | Result |
| --- | --- |
| The path does not exist | Empty |
| Fewer than 44 bytes, or no `RIFF` signature | Empty |
| A chunk header with a negative size, or one that overruns the file | Empty |
| No `data` chunk, or a zero-length payload | Empty |
| Less than 100 ms of audio | Empty |
| Silence, or a steady tone with no onsets | Empty |
| No onset clears the adaptive threshold | Empty |

```csharp
var beats = AudioBeatDetector.DetectFromWav(@"C:\music\amv-track.wav", fps: 30);
foreach (var beat in beats.Where(beat => beat.IsDrop))
{
    Console.WriteLine($"drop at frame {beat.Frame} ({beat.Seconds:0.00}s), strength {beat.Strength:0.00}");
}
```

## One-click vertical AMV delivery

The pipeline authors motion on the 16:9 master, then reframes a copy for the vertical platform. The
reframe goes last so every key, guide and mask placement is mapped by one canvas transform, and the
master project on disk is never touched.

| Stage | Call | Result |
| --- | --- | --- |
| 1. Beat grid | `AudioBeatDetector.DetectFromWav(path, fps)` | `BeatMarker` list with frames, strengths and drops |
| 2. Motion | `VfxPresetLibrary.ApplyBeatZoomPump(doc, layerId, beatFrames)` | Scale peak on every beat, settle back, one undo step |
| 3. Delivery | `ExportPresetLibrary.ReframeCopy(snapshot, 1080, 1920)` | 9:16 snapshot that shares the master's pixels |

```csharp
using Compositor.Core;

// 1. Detect the beat grid at the project's frame rate. Drop the weakest ghost onsets.
var beats = AudioBeatDetector.DetectFromWav(@"C:\music\amv-track.wav", fps: 30);
int[] beatFrames = beats
    .Where(beat => beat.Strength >= 0.5)
    .Select(beat => beat.Frame)
    .ToArray();

// 2. Pump the hero art on every hit. This is one undo step and leaves position keys alone.
if (!VfxPresetLibrary.ApplyBeatZoomPump(
        document, heroLayerId, beatFrames, peakScale: 1.14, settleFrames: 6))
{
    throw new InvalidOperationException("The hero layer cannot take the beat pump.");
}

// 3. Reframe the finished 16:9 edit onto the vertical delivery preset.
var preset = ExportPresetLibrary.Find("tiktok_vertical")!;
ProjectSnapshot vertical = ExportPresetLibrary.ReframeCopy(
    document.CaptureSave().Snapshot, preset.Width, preset.Height, coverFill: true);
ProjectValidator.Validate(vertical.Manifest);

string path = Path.Combine(exportFolder, "amv-vertical.comp");
await ProjectStore.SaveAsync(vertical, path);
```

`ApplyBeatZoomPump` clamps `peakScale` to `[1.02, 1.8]` and `settleFrames` to `[2, 24]`, settles
back to `baseScale` (default 1.0), ignores frames outside `[0, duration)`, sorts and deduplicates
them, and adds a base-scale key just before a beat when there is room to settle. It grows the
timeline duration if the last beat would fall past the current end.
`ApplyImpactFlashCut(document, beat.Frame)` is the optional second accent for the markers where
`IsDrop` is true.

### Recipe notes

- Detect at the timeline's frame rate. A 30 fps beat grid placed on a 60 fps timeline lands every
  key at half its intended time, so supply the timeline rate to `DetectFromWav`.
- Cover fill on 16:9 → 9:16 keeps the full height and crops about 68% of the width. Center the
  subject, or switch to `coverFill: false` when titles or full-width compositions must survive.
- Reels Vertical 60 uses the same 1080 × 1920 canvas at 60 fps, so the reframe geometry is
  identical; only the export frame rate changes.
- The reframed copy shares its surfaces with the master, so saving it writes a new project and its
  assets without duplicating pixels in memory.
- Cinema Scope is a 2.39:1 target; the same cover default crops the top and bottom rather than
  stretching the plate.

### Verification

```powershell
dotnet test Windows\Compositor.Windows.slnx --verbosity minimal --filter "FullyQualifiedName~AudioBeatDetectorTests"
dotnet test Windows\Compositor.Windows.slnx --verbosity minimal --filter "FullyQualifiedName~ExportPresetLibraryTests"
```

The beat tests synthesize real RIFF WAV byte streams in 8, 16, 24 and 32-bit float layouts, and
cover stereo downmixing, deduplication, `maxFrames` clamping, truncated headers, silence and a
missing file. The export tests cover the preset table, cover versus contain geometry, guides,
masks, position keys, validation and rendering.
