using Compositor.Core;
using System.Diagnostics;
using System.Text.Json;

// What one live-preview tick costs for the three filters that came over in the VF/LC/TC slices, at the sizes the
// 4K batch cares about. The app's own tick body is what is timed — the clone of the frozen capture plus the kernel,
// which is exactly the `Task.Run` in MainWindow.Vignette.cs:99, MainWindow.LensCorrection.cs:90 and
// MainWindow.TonalContrast.cs:91 — because that is the number a drag pays on every merged tick.
//
// Each row also carries the same code run in the *shape* the Mac previews in (Filters.swift:360 sets
// previewLimit = 2048 and :431 shrinks anything larger, with the Tonal Contrast radius multiplied by job.scale at
// :243). Those rows are this port's own cost at that shape, measured with this same binary, so the ratio between a
// full-size tick and a capped one is a measurement and not an argument. It is NOT a comparison to the Mac's own
// speed: the Mac's blurred base comes from Core Image on the GPU, and the port's is a naive two-pass float
// Gaussian (AdjustmentEngine.cs:526-545) that costs per pixel per kernel tap. Nothing here can put those two on
// one ruler, and no number in this file should be quoted as "N times slower than the Mac".
//
// Measurement only: nothing in this file asserts a budget, and no gate reads its output.

const int previewLimit = 2048;
var radii = new[] { 4d, 16d, 40d, 100d };

// FILTERPREVIEWPERF_AB=1 measures the same blur once on workers and once in bands small enough to stay on one
// thread, inside a single process. That is the only comparison this box can trust: two runs of the full matrix an
// hour apart disagreed by up to 2.4× on code this slice never touched (the clone row went 14.1→33.3 ms), so a
// before/after across runs measures the machine as much as the change. The blur itself is reached by reflection
// because it is `internal` to Core — the tool stays a tool, and the product API does not widen for a meter.
if (Environment.GetEnvironmentVariable("FILTERPREVIEWPERF_AB") == "1")
{
    var blur = typeof(AdjustmentEngine).GetMethod("ApplyGaussianBlur",
        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
    if (blur is null) throw new InvalidOperationException("Core's gaussian pass is not reachable from this tool.");
    var pairs = new List<object>();
    foreach (int side in new[] { 512, 768, 1024, 2048, 4096 })
    {
        const double radius = 16;
        var subject = MakePhoto(side);
        // A band under the parallel threshold is the sequential path by construction; the taps per pixel are the
        // same as one whole-image pass, so the two timings answer the question this slice asks.
        int band = Math.Max(1, (int)(262_144L / side) - 1);
        void Whole() => blur.Invoke(null, new object[] { radius, subject, 0, 0, side, side });
        void Banded()
        {
            for (int y = 0; y < side; y += band)
                blur.Invoke(null, new object[] { radius, subject, 0, y, side, Math.Min(side, y + band) });
        }
        Banded(); Whole();
        var watchBanded = Stopwatch.StartNew(); Banded(); watchBanded.Stop();
        var watchWhole = Stopwatch.StartNew(); Whole(); watchWhole.Stop();
        pairs.Add(new
        {
            side,
            radius,
            bandRows = band,
            bandedSequentialMs = Math.Round(watchBanded.Elapsed.TotalMilliseconds, 1),
            wholeThreadedMs = Math.Round(watchWhole.Elapsed.TotalMilliseconds, 1),
            speedup = Math.Round(watchBanded.Elapsed.TotalMilliseconds / watchWhole.Elapsed.TotalMilliseconds, 2),
        });
    }
    Console.WriteLine(JsonSerializer.Serialize(
        new { note = "one process, same pixels; banded is sequential by construction (each band is under the 262 144 px threshold)", pairs },
        new JsonSerializerOptions { WriteIndented = true }));
    return;
}

var rows = new List<object>();
Surface? sink = null;
// One synthetic layer per size, built outside every timed body: the capped-shape rows and the full-size rows have
// to run on the same pixels, or the comparison would be measuring the generator.
var captures = new Dictionary<int, Surface>();
foreach (int side in new[] { 1024, 2048, 4096 }) captures[side] = MakePhoto(side);

foreach (int side in new[] { 1024, 2048, 4096 })
{
    int samples = side switch { 1024 => 5, 2048 => 3, _ => 2 };
    var capture = captures[side];
    Log($"side={side} running, {capture.Pixels.Length / 1048576} MiB per surface");

    rows.Add(Row("clone-only", "port-full", side, null, samples,
        () => sink = capture.Clone()));
    rows.Add(Row("vignette", "port-full", side, null, samples,
        () => sink = TickVignette(capture)));
    rows.Add(Row("lens-correction", "port-full", side, null, samples,
        () => sink = TickLens(capture, 50)));
    foreach (double radius in radii)
    {
        int radiusSamples = side == 4096 && radius > 40 ? 1 : samples;
        rows.Add(Row("tonal-contrast", "port-full", side, radius, radiusSamples,
            () => sink = TickTonal(capture, radius)));
        // The same filter at the Mac's capped shape for this source size: the preview copy is what a 4096-wide
        // layer becomes (2048 at scale 0.5), and the radius arrives scaled by the same factor.
        double scale = Math.Min(1d, (double)previewLimit / side);
        int small = Math.Max(1, (int)Math.Round(side * scale));
        if (small < side)
            rows.Add(Row("tonal-contrast", "mac-preview-shape", small, radius * scale, radiusSamples,
                () => sink = TickTonal(captures[small], radius * scale)));
    }
    if (side > previewLimit)
    {
        // What the capped shape costs the port end to end: down, the vignette kernel at the small size, and back.
        var capped = captures[previewLimit];
        rows.Add(Row("preview-down-and-up", "port-cap-machinery", side, null, samples, () =>
        {
            var small = DitherEngine.AverageDown(capture, side / previewLimit);
            sink = TickVignette(small);
            var back = new Surface(side, side);
            Resampler.Draw(sink, FullFrame(side), back, 0, 0, side, side, LayerSampling.Smooth);
            sink = back;
        }));
        rows.Add(Row("lens-correction", "mac-preview-shape", previewLimit, null, samples,
            () => sink = TickLens(capped, 50)));
        rows.Add(Row("vignette", "mac-preview-shape", previewLimit, null, samples,
            () => sink = TickVignette(capped)));
    }
    sink = null;
    GC.Collect();
    GC.WaitForPendingFinalizers();
}

GC.KeepAlive(sink);
Console.WriteLine(JsonSerializer.Serialize(new
{
    note = "tick bodies as written in the app; mac-preview-shape rows are this same binary at Filters.swift:360's 2048 cap",
    machine = Environment.ProcessorCount + " logical CPUs, " + GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 1073741824 + " GiB",
    rows,
}, new JsonSerializerOptions { WriteIndented = true }));

static void Log(string line) => Console.Error.WriteLine(line);

// A photo, not a flat fill: the kernels branch on alpha and on the mask, and an all-clear or all-one picture would
// measure a path the user never drags. Deterministic, so two runs of this tool are comparable.
static Surface MakePhoto(int side)
{
    var surface = new Surface(side, side);
    var pixels = surface.Pixels;
    uint state = 0x9E3779B9;
    for (int y = 0; y < side; y++)
        for (int x = 0; x < side; x++)
        {
            int index = y * surface.Stride + x * 4;
            state ^= state << 13; state ^= state >> 17; state ^= state << 5;
            pixels[index] = (byte)((x * 255 / Math.Max(1, side - 1)) ^ (int)(state & 31));
            pixels[index + 1] = (byte)(y * 255 / Math.Max(1, side - 1));
            pixels[index + 2] = (byte)(state & 255);
            pixels[index + 3] = 255;
        }
    return surface;
}

static LayerTransform FullFrame(int side) => new()
{
    Origin = PointD.Zero,
    Size = new SizeD(side, side),
    Sampling = LayerSampling.Smooth,
};

static Surface TickVignette(Surface capture)
{
    var painted = capture.Clone();
    VignetteFilter.Apply(painted, 0, 0, capture.Width, capture.Height, true,
        VignetteFilter.DefaultAmount, VignetteFilter.DefaultMidpoint, VignetteFilter.DefaultRoundness,
        VignetteFilter.DefaultFeather, VignetteFilter.DefaultHighlights, 0, 0, 0);
    return painted;
}

static Surface TickLens(Surface capture, double amount)
{
    var warped = new Surface(capture.Width, capture.Height);
    CameraRawOptics.Distort(capture, warped, CameraRawOptics.SliderK(amount));
    return warped;
}

static Surface TickTonal(Surface capture, double radius)
{
    var painted = capture.Clone();
    TonalContrastFilter.Run(painted, TonalContrastFilter.DefaultAmount, radius,
        TonalContrastFilter.DefaultShadows, TonalContrastFilter.DefaultMidtones,
        TonalContrastFilter.DefaultHighlights);
    return painted;
}

static object Row(string filter, string shape, int side, double? radius, int samples, Action tick)
{
    tick();
    var times = new double[samples];
    var allocations = new long[samples];
    for (int i = 0; i < samples; i++)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        var timer = Stopwatch.StartNew();
        tick();
        timer.Stop();
        times[i] = timer.Elapsed.TotalMilliseconds;
        allocations[i] = GC.GetAllocatedBytesForCurrentThread() - before;
    }
    Array.Sort(times);
    Array.Sort(allocations);
    var miB = allocations.Select(a => a / 1048576.0).ToArray();
    Array.Sort(miB);
    double Median(double[] sorted) => sorted.Length % 2 == 1
        ? sorted[sorted.Length / 2]
        : (sorted[sorted.Length / 2 - 1] + sorted[sorted.Length / 2]) / 2;
    return new
    {
        filter,
        shape,
        side,
        radius,
        samples,
        medianMs = Math.Round(Median(times), 1),
        maxMs = Math.Round(times[^1], 1),
        allocatedMiB = Math.Round(Median(miB), 1),
    };
}
