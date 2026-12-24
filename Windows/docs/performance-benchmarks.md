# Render and serialization performance benchmarks

Date: 2026-12-05. Windows only. No production source or project-format change.

This is the first reproducible baseline of the Windows CPU render path and the `.comp` package
path. Every number below comes from
[RenderPerformanceBenchmarksTests.cs](../tests/Compositor.Core.Tests/RenderPerformanceBenchmarksTests.cs),
which builds fixed scenes, warms them, times them and writes the medians, frames per second and
GC allocation to the test output. Rerunning the command in [Reproducing](#reproducing) regenerates
the tables on the current checkout, so the report does not depend on a hand-kept measurement.

The suite also keeps the numbers honest as guardrails: each test asserts a generous ceiling, an
empty scene (one that drew nothing, or a Levels layer that changed nothing) fails before it is
timed, and the motion-blur test requires the three-sample frame to be cheaper than the five-sample
frame. A regression fails the suite instead of silently moving the table.

## Environment

| Item | Value |
| --- | --- |
| CPU | Intel Core i7-12800HX, 16 cores / 24 logical processors, 2.0 GHz reported clock |
| Memory | 15.75 GiB (16,907,505,664 bytes) |
| GPU | NVIDIA GeForce RTX 4070 Laptop GPU, 4 GiB. Not used: all numbers are the CPU compositor |
| Operating system | Windows 11 Home, 10.0.26300 (build 26300) |
| .NET SDK | 10.0.302 (builds the solution) |
| Test-host runtime | .NET 9.0.6 |
| Target | `net9.0-windows10.0.19041.0`, x64, Release |
| Test runner | xUnit 2.9.2, xUnit VSTest adapter 2.8.2 |

The machine is a laptop. The suite sets no thread affinity, process priority or power-plan
changes; numbers are single-machine medians, not a certification across hardware.

## Method

- Every scene uses fixed seeds and fixed placements, so the same pixels are measured on every run.
- Each synchronous benchmark warms the JIT, the thread pool and the pooled pixel buffers four
  times, then records seven samples and reports the median. `samples` lines in the test output
  carry all seven values, so a scheduler or GC hiccup is visible instead of averaged away.
- **Settled** frames bump every raster and mask revision first, which invalidates the layer,
  content and effect caches: the compositor re-samples and re-blends the whole stack, the frame a
  scrub, a playback tick with an edit or a tool commit pays for. **Cached** frames render again
  with no revision change, which is the steady preview frame after the caches are warm.
- FPS is `1000 / median milliseconds`. MP/s is document megapixels divided by the frame time, not
  the sum of the layer areas.
- Allocations use `GC.GetAllocatedBytesForCurrentThread()` around one extra synchronized frame.
  The save/reload benchmark uses `GC.GetTotalAllocatedBytes(precise: false)` around its first run.
- The test class belongs to a collection with `DisableParallelization = true`: a timing test
  sharing the process with another test file measures the scheduler, not the engine.
- Save and reload are measured after one complete warm round trip, then three saves and three
  reloads; the table quotes the medians. The package size is read back from disk.
- Test order inside xUnit is not controlled. On this machine the medians repeated within the
  ranges quoted in [Run-to-run variation](#run-to-run-variation) across repeated runs.
- The headline tables below are one run with no other workload on the machine. Running another
  build or test suite in the same checkout inflates these numbers noticeably; see
  [Run-to-run variation](#run-to-run-variation).

## Results

### Multi-layer composite

| Scene | Cache state | Median ms/frame | FPS | MP/s | GC bytes/frame |
| --- | --- | ---: | ---: | ---: | ---: |
| 1280x720, 10 layers | settled (revision bumped) | 72.04 | 13.88 | 12.79 | 2,872 |
| 1280x720, 10 layers | cached | 16.42 | 60.92 | 56.13 | not measured |
| 1920x1080, 5 layers + Levels | settled (revision bumped) | 321.62 | 3.11 | 6.45 | 93,424 |
| 1920x1080, 5 layers + Levels | cached | 79.51 | 12.58 | 26.08 | not measured |

The 720p scene is an opaque gradient backdrop plus nine rasters: rotated placements at high-quality
and smooth sampling, one horizontal flip, one vertical flip, two soft masks, six blend modes
(Normal, Multiply, Screen, Overlay, Soft Light, Darken) and per-layer opacity. The nine rasters plus
the backdrop carry 1.89 megapixels of source pixels. The 1080p scene is five raster layers
(4.10 megapixels of source) plus a non-identity Levels adjustment layer, applied as one full-canvas
pass.

### Shutter motion blur (180 degrees, 60 fps)

Two animated, textured layers on a 1280x720, 60 fps, 120-frame timeline. `RenderFrameAt` is timed at
seven fractional sub-frame times; both sample counts see the same window.

| Configuration | Median ms/frame | FPS | ms/sample | GC bytes/frame |
| --- | ---: | ---: | ---: | ---: |
| 3 samples | 146.53 | 6.82 | 48.84 | not measured |
| 5 samples | 227.99 | 4.39 | 45.60 | 67,407,832 |
| 60 fps sub-frame composite (evaluate + render) | 44.80 | 22.32 | 44.80 | not measured |
| 60 fps metadata evaluation only | 0.0008 | — | — | not measured |

The per-sample cost of the shutter renderer (45.6-48.8 ms) is the same as one standalone sub-frame
composite (44.80 ms): the whole cost is the N composites, not the averaging. A separate existing
test, `ShutterMotionBlurTests.SimdAverageBeatsTheScalarReference`, measured the pooled SIMD
five-sample average on this machine at 5.31 ms (0 bytes allocated) against 16.47 ms for the scalar
reference at the same 1280x720 size, so the average is a small share of the 228 ms frame.

### Particle system (300 embers, 720p)

| Measurement | Median ms/frame | FPS | GC bytes/frame |
| --- | ---: | ---: | ---: |
| Isolated emitter pass (effect time 1.3-1.9 s) | 3.42 | 292.71 | 608 |
| Composited playback frame (evaluate + composite) | 6.40 | 156.23 | not measured |

The ember preset (index 5, 300 particles, size 12, glow 0.65, seed 4501) is closed-form: every
particle evaluates its birth phase, ballistic path and turbulence from a per-particle hash, then
touches only its own bounding box. The isolated number is the emitter alone on a pristine gradient;
the composited number is the document path at 60 fps, where the emitter accounts for about 53% of
the frame and the gradient backdrop plus adjustment dispatch make up the rest.

### `.comp` save and reload

Seven layers (gradient backdrop, four textures, a 300-particle emitter and a Levels layer), two
masks, 56 keyframes across four plates and the emitter, saved as one package and reloaded three
times after a warm round trip.

| Operation | Median ms | Throughput | GC bytes |
| --- | ---: | ---: | ---: |
| Save (PNG encode, staged writes, atomic manifest) | 106.36 | 7.94 MiB/s | 3,416,256 |
| Reload (read, validate, WIC decode) | 16.07 | 52.57 MiB/s | 7,255,432 |
| Round trip | 122.42 | — | — |

Package: 0.84 MiB across 7 assets, of which the manifest is 16.96 KiB (about 2% of the bytes) and
the PNG assets are 0.83 MiB.

## Hot spots

1. **Resampling dominates a settled frame.** The 720p settled frame is 72.04 ms against 16.42 ms
   cached: about 77% of the frame is re-sampling 1.89 megapixels of source through rotated affine
   taps and re-running the masks, while the blend pass alone costs 16.42 ms. A person editing at
   720p sees roughly 14 fps while caches are invalid and about 61 fps once they are warm, so the
   resample path is the one that decides whether a scrub feels live.

2. **1080p scales with layer area, then runs into memory.** 1080p carries 2.2x the placed layer
   area and 2.25x the canvas area of the 720p scene but takes 4.5x as long settled (321.62 ms) and
   4.8x as long cached (79.51 ms). Part of that is the Levels pass over 2.07 megapixels; the rest
   is bandwidth: the compositor keeps full-canvas layer caches, 3.7 MB per layer at 720p and 8.3 MB
   at 1080p, so the ten-pass blend at 720p and the six-pass blend at 1080p stop sharing the 25 MB L3
   in the same way. Cached 1080p drops to 12.58 fps, below the 60 fps interaction target even
   before an edit.

3. **Motion blur is N full composites, and it allocates each one.** The five-sample frame is 228 ms
   and allocates 64.3 MiB; the three-sample frame is 147 ms. Cost is linear in the sample count
   (45.6-48.8 ms per sample), because each sample builds a new `CanvasCompositor` and a new
   composited `Surface`. The SIMD average is not the problem: a pooled 5-sample average is 5.31 ms
   with zero allocation. Pooling the per-sample composite surfaces would remove almost all of the
   64 MiB and the GC pauses that show up as the occasional 190 ms sample.

4. **The emitter is cheap; the frame around it is not.** 300 embers cost 3.42 ms (about 11
   microseconds per particle) and 608 bytes, so the splat loop is already in real-time territory.
   The composited playback frame is 6.40 ms, which puts the gradient backdrop and adjustment
   dispatch at about 3 ms for a 720p frame. Growing the particle count is far cheaper than adding
   another resampled layer.

5. **PNG encode, not JSON, sets the save time.** Saving 0.84 MiB takes 106.36 ms while reading and
   decoding it takes 16.07 ms: roughly 15 ms per encoded asset against 2.3 ms per decoded asset.
   The manifest is 16.96 KiB and serializes in the noise. Save allocates 3.3 MiB; reload allocates
   6.9 MiB, mostly the seven decoded surfaces. `ProjectStore.SaveAsync` already accepts
   `assetsCurrentOnDisk` to skip unchanged PNGs, but `LoadAsync` still decodes every asset
   sequentially.

### Run-to-run variation

Across seven runs on this machine the medians stayed within:

| Metric | Range | Note |
| --- | --- | --- |
| 720p 10-layer settled | 70.7-78.8 ms | about 71 ms on the first runs, 78-79 ms later in the session |
| 720p 10-layer cached | 16.1-18.9 ms | 26.9-33.1 ms when a concurrent build/test was running |
| 1080p settled | 321.6-345.6 ms | stable |
| 1080p cached | 78.9-83.6 ms | stable |
| 5-sample motion blur | 222.3-233.8 ms | stable |
| Isolated emitter | 3.11-3.42 ms | stable |
| Composited particle frame | 6.40-8.80 ms | varies with a new compositor and surfaces per frame |
| Save / reload | 102.4-118.9 / 16.1-22.4 ms | the high end overlapped another workload |

A rerun that overlapped another build and test suite in this checkout inflated the cached 720p
frame from 16.4 to 33.1 ms and the save from 106.4 to 118.9 ms; the 720p settled frame moved from
72.0 to 80.4 ms with samples that occasionally reached 140 ms. The motion-blur and
composited-particle ranges are allocation-driven even on an idle machine: both paths create a new
compositor and new full-frame surfaces per frame, so a GC generation boundary inside a sample
moves that sample (the three-sample shutter loop occasionally shows a 190-200 ms sample while its
median stays near 140 ms). Read a single run with those effects in mind, and prefer comparing runs
taken back to back on an idle machine.

## GPU acceleration and CPU follow-ups

The existing D3D11 canvas path (`GpuPreviewScene` and `GpuCanvasRenderer`, documented in
[gpu-canvas-2026-11-06.md](gpu-canvas-2026-11-06.md)) already draws transformed layers, masks,
blend modes and the supported adjustment set through a hardware path with a CPU fallback. These
numbers quantify what that path replaces and where the CPU fallback still hurts. Priorities, in
order of measured value:

1. **Motion blur on the GPU.** It is the largest measured frame cost (228 ms, 64 MiB) and the most
   regular: N sub-frames over a short shutter window, then a weighted average. Rendering the
   sub-frames into a small render-target ring and accumulating in one pixel or compute pass would
   remove both the N full CPU composites and the per-sample allocation, while keeping the CPU path
   as the pixel reference. This is a better first GPU target than the settled composite, because the
   sample count is explicit in the API and the result is an ordinary RGBA frame.

2. **1080p canvas composition.** The settled 1080p frame is 321.62 ms and the cached one is
   79.51 ms; both are below interactive rate. The GPU canvas path is the natural home for the
   affine-sampling and blend work, with the CPU compositor staying the reference for pixel
   comparisons. The texture budget and first-frame upload cost already documented for that path
   apply.

3. **Particle splatting, only if the count grows.** The CPU emitter is 3.42 ms for 300 particles,
   so it does not need acceleration today. If a scene pushes the count into the thousands, batch
   the particles as instanced quads; the closed-form per-particle math can stay on the CPU in an
   instance buffer so the output remains deterministic.

Two CPU-side changes are worth doing before or alongside the GPU work:

- **Pool the motion-blur sub-frame surfaces.** `RenderFrameAt` creates a new `CanvasCompositor`
  and a new composited `Surface` for every sample. Renting and reusing those surfaces would remove
  the 64.3 MiB per frame and most of the timing variance, without changing a byte of output.
- **Parallelize package decode.** `ProjectStore.LoadAsync` awaits one asset decode at a time. The
  seven assets here decode in 16 ms, but a package with dozens of full-size layers would scale
  linearly; decoding independent PNGs concurrently preserves the validate-then-hand-over contract.
  Saves can already skip unchanged assets through `assetsCurrentOnDisk`, so routine saves do not
  pay the full encode cost measured above.

PNG encode and decode are CPU/WIC work; moving the package path to the GPU would not help it. The
package contract (assets first, manifest last, atomic move) is unaffected by any of the above.

## Reproducing

From the repository root:

    dotnet test Windows/tests/Compositor.Core.Tests/Compositor.Core.Tests.csproj --no-restore -c Release -p:Platform=x64 --filter "FullyQualifiedName~RenderPerformanceBenchmarks" --logger "console;verbosity=detailed"

The five output blocks are prefixed `[720p 10-layer composite]`, `[720p 180-degree shutter, 60 fps]`,
`[720p 300-particle ember field]`, `[1080p 5 layers + Levels adjustment]` and `[.comp round trip]`,
each with its sample list and allocation line.

The suite's guardrails are deliberately wider than the measured medians, so they catch an
order-of-magnitude regression on slower hardware rather than a few milliseconds of drift:

| Benchmark | Budget |
| --- | ---: |
| 720p, 10 layers, settled | 500 ms |
| 720p, 180-degree, 5 samples | 900 ms |
| 300-particle emitter pass | 15 ms |
| 1080p, 5 layers + Levels, settled | 1500 ms |
| `.comp` save + reload | 2000 ms |

The package is written under the machine temp folder, or under the test output directory when a
restricted token cannot write the temp folder. Both locations are removed by the test's `Dispose`;
no test writes into the repository's source or documentation tree.
