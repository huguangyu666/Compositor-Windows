using Compositor.Core;
using System.Diagnostics;
using System.Text.Json;

// A repeatable CPU probe, independent of the App's Debug WinUI probe. One-pixel source
// images cover the full canvas; four drawn layers, followed by a Levels adjustment.
// Allocations include all managed render buffers and metadata but exclude source assets.
var results = new List<object>();
foreach (int side in new[] { 1024, 4096 })
{
    var doc = EditorDocument.Create(side, side);
    var layers = doc.Snapshot.Manifest.Layers;
    var images = (Dictionary<Guid, Surface>)doc.Snapshot.Images;
    images[layers[0].Id] = new Surface(1, 1, [60, 90, 120, 255], 4);
    for (int i = 1; i < 4; i++)
    {
        var layer = new ProjectLayerRecord { Id = Guid.NewGuid(), Name = $"Layer {i}", IsVisible = true,
            ImageFile = "image.png", Transform = new() { Size = new(side, side) } };
        layers.Add(layer); images[layer.Id] = new Surface(1, 1, [90, 120, 150, 255], 4);
    }
    doc.Snapshot.Manifest.ActiveLayerId = layers[^1].Id;
    var target = doc.AddAdjustment(AdjustmentKind.Levels).Id;
    double[][] Baseline() => LevelsHistogram.Sum(new CanvasCompositor(doc.Snapshot).RenderUntil(target), null);
    double[][] OnePass() => LevelsHistogramInput.Capture(doc.Snapshot, target).Compute().CopyBins();
    if (!Baseline().SelectMany(row => row).SequenceEqual(OnePass().SelectMany(row => row)))
        throw new InvalidOperationException("Histogram pixels changed.");
    results.Add(new { side, baseline = Measure(() => Baseline()), onePass = Measure(() => OnePass()) });
}

// Thousand-layer metadata capture and warm cache lookup on the calling thread.
var many = EditorDocument.Create(1024, 1024);
for (int i = 1; i < 1000; i++)
    many.Snapshot.Manifest.Layers.Add(new() { Id = Guid.NewGuid(), Name = $"Hidden {i}", IsVisible = false,
        Transform = new() { Size = new(1, 1) } });
many.Snapshot.Manifest.ActiveLayerId = many.Snapshot.Manifest.Layers[^1].Id;
var manyTarget = many.AddAdjustment(AdjustmentKind.Levels).Id;
var cache = new LevelsHistogramCache();
_ = await cache.GetAsync(LevelsHistogramInput.Capture(many.Snapshot, manyTarget));
var hits = new double[51];
for (int i = 0; i < hits.Length; i++)
{
    many.Snapshot.Manifest.Layers[0].Name = $"Renamed {i}";
    var watch = Stopwatch.StartNew();
    var task = cache.GetAsync(LevelsHistogramInput.Capture(many.Snapshot, manyTarget));
    if (!task.IsCompletedSuccessfully) throw new InvalidOperationException("Rename missed the cache.");
    hits[i] = watch.Elapsed.TotalMilliseconds;
}
Array.Sort(hits);
Console.WriteLine(JsonSerializer.Serialize(new { cold = results,
    thousandLayerCaptureAndHit = new { medianMs = hits[25], p95Ms = hits[48], maxMs = hits[^1], samples = hits.Length } },
    new JsonSerializerOptions { WriteIndented = true }));

static object Measure(Action operation)
{
    operation(); operation();
    var times = new double[5]; var allocations = new long[5];
    for (int i = 0; i < times.Length; i++)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        var watch = Stopwatch.StartNew(); operation();
        times[i] = watch.Elapsed.TotalMilliseconds;
        allocations[i] = GC.GetAllocatedBytesForCurrentThread() - before;
    }
    Array.Sort(times); Array.Sort(allocations);
    return new { medianMs = times[2], maxMs = times[^1], allocatedMiB = allocations[2] / 1048576.0, samples = times.Length };
}
