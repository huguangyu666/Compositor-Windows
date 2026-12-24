using Compositor.Core;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;

var rows = new List<object>();
foreach (int side in new[] { 1024, 2048 })
foreach (int blur in new[] { 8, 40 })
{
    var source = new Surface(side, side); Array.Fill(source.Pixels, (byte)255);
    var effects = new LayerEffects { Shadow = new() { Blur = blur, Distance = 20 } };
    var baseline = Measure(() => LegacyLayerEffectsRenderer.Render(source, null, effects));
    var current = Measure(() => LayerEffectsRenderer.Render(source, null, effects));
    var doc = EditorDocument.Create(side, side); var id = doc.Snapshot.Manifest.Layers[0].Id;
    doc.SetLayerEffects(id, effects); var key = new object();
    doc.BeginStroke(key, id, new(12, .5, 1, 255, 0, 0), new(100, 100));
    var compositor = new CanvasCompositor(doc.Snapshot); compositor.Render();
    int point = 100;
    var tick = Measure(() =>
    {
        doc.ContinueStroke(key, new(++point * 2, 100));
        compositor.Render(point * 2 - 16, 84, point * 2 + 16, 116);
    });
    doc.EndStroke(key);
    rows.Add(new { side, blur, baselineRender = baseline, currentRender = current, brushAndDirtyRenderTick = tick });
}

// Isolate kernel speed at equal sigma: legacy took sigma directly; the new Mac-aligned
// helper takes a UI blur whose sigma is blur/2. Both planes and target sigma are identical.
var oldGaussian = typeof(LegacyLayerEffectsRenderer).GetMethod("ApplyGaussian", BindingFlags.Static | BindingFlags.NonPublic)!
    .CreateDelegate<Action<byte[], int, int, double>>();
var gaussianType = typeof(Surface).Assembly.GetType("Compositor.Core.EffectGaussian")!;
var newGaussian = gaussianType.GetMethod("Apply", BindingFlags.Static | BindingFlags.NonPublic)!
    .CreateDelegate<Action<byte[], int, int, double>>();
const int width = 1024; var original = new byte[width * width];
for (int y = 0; y < width; y++) for (int x = width / 2; x < width; x++) original[y * width + x] = 255;
var oldPlane = original.ToArray(); var newPlane = original.ToArray();
var oldKernel = Measure(() => { original.CopyTo(oldPlane, 0); oldGaussian(oldPlane, width, width, 20); });
var newKernel = Measure(() => { original.CopyTo(newPlane, 0); newGaussian(newPlane, width, width, 40); });
double max = 0, squared = 0;
for (int i = 0; i < original.Length; i++) { double delta = Math.Abs(newPlane[i] - oldPlane[i]); max = Math.Max(max, delta); squared += delta * delta; }
Console.WriteLine(JsonSerializer.Serialize(new { render = rows, equalSigma20Kernel = new { baseline = oldKernel, current = newKernel,
    maxByteDifference = max, rmsByteDifference = Math.Sqrt(squared / original.Length) } }, new JsonSerializerOptions { WriteIndented = true }));

static object Measure(Action operation)
{
    operation(); var times = new double[3]; var allocations = new long[3];
    for (int i = 0; i < times.Length; i++)
    {
        long before = GC.GetAllocatedBytesForCurrentThread(); var timer = Stopwatch.StartNew();
        operation(); times[i] = timer.Elapsed.TotalMilliseconds;
        allocations[i] = GC.GetAllocatedBytesForCurrentThread() - before;
    }
    Array.Sort(times); Array.Sort(allocations);
    return new { medianMs = times[1], maxMs = times[^1], allocatedMiB = allocations[1] / 1048576.0, samples = times.Length };
}
