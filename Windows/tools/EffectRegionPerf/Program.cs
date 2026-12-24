using Compositor.Core;
using Compositor.Renderer;
using System.Diagnostics;
using System.Text.Json;

// Complete serial CPU frames: real TileStroke, effect update, composition and BGRA band
// staging. GPU upload and pointer/focus dispatch are separate WinUI acceptance work.
var rows = new List<object>();
foreach (int side in new[] { 1024, 2048, 4096 })
foreach (int blur in new[] { 8, 40 })
{
    var doc = EditorDocument.Create(side, side); var id = doc.Snapshot.Manifest.Layers[0].Id;
    doc.SetLayerEffects(id, new() { Shadow = new() { Blur = blur, Distance = 20 } });
    var key = new object();
    var compositor = new CanvasCompositor(doc.Snapshot);
    long allocated = GC.GetAllocatedBytesForCurrentThread(); var cold = Stopwatch.StartNew();
    compositor.Render(); cold.Stop(); long coldBytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
    byte[] staging = []; int x = 300; RectI band = default;
    allocated = GC.GetAllocatedBytesForCurrentThread(); var first = Stopwatch.StartNew();
    doc.BeginStroke(key, id, new(12, .5, .8, 200, 30, 50), new(300, 300), erase: true);
    Present(); first.Stop(); long firstBytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
    var firstBand = band;
    var tick = Measure(() =>
    {
        doc.ContinueStroke(key, new(x += 2, 300));
        Present();
    });
    void Present()
    {
        compositor.SetSnapshot(doc.Snapshot);
        band = compositor.ExpandPixelDirty(new(x - 16, 284, 32, 32));
        var surface = compositor.Render(band.X, band.Y, band.X + band.Width, band.Y + band.Height);
        int length = band.Width * band.Height * 4;
        if (staging.Length < length) staging = new byte[length];
        SurfacePresentation.FillBgra(surface, staging, band.Width, band.X, band.Y, band.X + band.Width, band.Y + band.Height);
    }
    rows.Add(new { side, blur, coldFrameMs = cold.Elapsed.TotalMilliseconds, coldAllocatedMiB = coldBytes / 1048576.0,
        firstDabCpuFrameMs = first.Elapsed.TotalMilliseconds, firstDabAllocatedMiB = firstBytes / 1048576.0,
        firstDabBand = new { firstBand.Width, firstBand.Height },
        steadyCpuFrame = tick, band = new { band.Width, band.Height },
        cachedOutputEligible = (long)(side + (20 + blur * 3 + 2) * 2) * (side + (20 + blur * 3 + 2) * 2) * 4 <= 64 * 1024 * 1024 });
    doc.EndStroke(key);
}

var guard = EditorDocument.Create(1024, 1024); var guardId = guard.Snapshot.Manifest.Layers[0].Id; var guardKey = new object();
guard.BeginStroke(guardKey, guardId, new(12, .5, .8, 200, 30, 50), new(100, 100));
var guardCompositor = new CanvasCompositor(guard.Snapshot); guardCompositor.Render(); int point = 100;
var brushGuard = Measure(() => { guard.ContinueStroke(guardKey, new(point += 2, 100)); guardCompositor.Render(point - 16, 84, point + 16, 116); });
guard.EndStroke(guardKey);
Console.WriteLine(JsonSerializer.Serialize(new { rows, noEffectBrushGuard = brushGuard }, new JsonSerializerOptions { WriteIndented = true }));

static object Measure(Action operation)
{
    operation(); operation(); var times = new double[5]; var allocations = new long[5];
    for (int i = 0; i < times.Length; i++)
    {
        long before = GC.GetAllocatedBytesForCurrentThread(); var timer = Stopwatch.StartNew();
        operation(); times[i] = timer.Elapsed.TotalMilliseconds;
        allocations[i] = GC.GetAllocatedBytesForCurrentThread() - before;
    }
    Array.Sort(times); Array.Sort(allocations);
    return new { medianMs = times[2], maxMs = times[^1], allocatedKiB = allocations[2] / 1024.0, samples = times.Length };
}
