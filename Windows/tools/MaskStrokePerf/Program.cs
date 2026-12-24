using Compositor.Core;
using Compositor.Renderer;
using System.Diagnostics;
using System.Text.Json;

if (args is ["--fixture", var directory])
{
    foreach (bool apart in new[] { false, true })
    {
        var doc = Scene(4096, 40); var layer = doc.Snapshot.Manifest.Layers[0];
        layer.Name = apart ? "独立放置蒙版：勾选 Paint mask 后绘画" : "4K效果蒙版：勾选 Paint mask 后绘画";
        if (apart) layer.MaskPlacement = new() { Origin = new(70, 80), Size = new(3916, 3956), Rotation = 17, FlipX = true };
        var path = Path.GetFullPath(Path.Combine(directory, apart ? "mask-apart-4k.comp" : "mask-linked-4k.comp"));
        await ProjectStore.SaveAsync(doc.Snapshot, path);
        var loaded = await ProjectStore.LoadAsync(path);
        var id = layer.Id;
        if (!loaded.Images[id].Pixels.AsSpan().SequenceEqual(doc.Snapshot.Images[id].Pixels)
            || !loaded.Masks[id].Pixels.AsSpan().SequenceEqual(doc.Snapshot.Masks[id].Pixels)) throw new Exception("Fixture pixels changed during save/load.");
        Console.WriteLine(path);
    }
    return;
}

var rows = new List<object>();
foreach (int side in new[] { 1024, 2048, 4096 })
foreach (int blur in new[] { 8, 40 })
{
    var doc = Scene(side, blur); var id = doc.Snapshot.Manifest.Layers[0].Id; var key = new object();
    var compositor = new CanvasCompositor(doc.Snapshot); compositor.Render();
    int x = 300; RectI band = default; byte[] staging = [];
    long before = GC.GetAllocatedBytesForCurrentThread(); var first = Stopwatch.StartNew();
    doc.BeginStroke(key, id, new(12, .5, .8, 0, 0, 0), new(x, 300), onMask: true); Present(); first.Stop();
    long firstBytes = GC.GetAllocatedBytesForCurrentThread() - before; var firstBand = band;
    Tick(); Tick(); var times = new double[5]; var allocations = new long[5];
    for (int i = 0; i < times.Length; i++)
    {
        before = GC.GetAllocatedBytesForCurrentThread(); var timer = Stopwatch.StartNew(); Tick(); timer.Stop();
        times[i] = timer.Elapsed.TotalMilliseconds; allocations[i] = GC.GetAllocatedBytesForCurrentThread() - before;
    }
    Array.Sort(times); Array.Sort(allocations);
    var expected = new CanvasCompositor(doc.Snapshot).Render();
    if (!expected.Pixels.AsSpan().SequenceEqual(compositor.Render(0, 0, 0, 0).Pixels)) throw new Exception("Regional mask pixels differ.");
    rows.Add(new { side, blur, firstDabCpuFrameMs = first.Elapsed.TotalMilliseconds, firstDabAllocatedMiB = firstBytes / 1048576.0,
        firstDabBand = firstBand, steadyMedianMs = times[2], steadyMaxMs = times[^1], allocatedKiB = allocations[2] / 1024.0, band, samples = 5, byteEqual = true });
    doc.EndStroke(key);
    void Tick() { doc.ContinueStroke(key, new(x += 2, 300)); Present(); }
    void Present()
    {
        compositor.SetSnapshot(doc.Snapshot); band = compositor.ExpandPixelDirty(new(x - 16, 284, 32, 32));
        var result = compositor.Render(band.X, band.Y, band.X + band.Width, band.Y + band.Height);
        int length = band.Width * band.Height * 4; if (staging.Length < length) staging = new byte[length];
        SurfacePresentation.FillBgra(result, staging, band.Width, band.X, band.Y, band.X + band.Width, band.Y + band.Height);
    }
}
Console.WriteLine(JsonSerializer.Serialize(new { rows }, new JsonSerializerOptions { WriteIndented = true }));

static EditorDocument Scene(int side, int blur)
{
    var doc = EditorDocument.Create(side, side); var layer = doc.Snapshot.Manifest.Layers[0];
    var image = doc.Snapshot.Images[layer.Id];
    for (int y = 0; y < side; y++)
    for (int x = 0; x < side; x++)
    {
        int p = y * image.Stride + x * 4; byte value = (byte)(((x / 32 + y / 32) & 1) == 0 ? 70 : 210);
        image.Pixels[p] = value; image.Pixels[p + 1] = (byte)(255 - value); image.Pixels[p + 2] = 120; image.Pixels[p + 3] = 255;
    }
    var mask = new MaskSurface(side, side); Array.Fill(mask.Pixels, (byte)255); doc.AddRasterMask(layer.Id, mask);
    doc.SetLayerEffects(layer.Id, new() { Shadow = new() { Blur = blur, Distance = 20 } });
    return doc;
}
