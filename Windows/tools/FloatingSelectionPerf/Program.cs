using Compositor.Core;
using System.Diagnostics;
using System.Text.Json;

var rows = new List<object>();
foreach (int side in new[] { 1024, 4096 })
foreach (int layerCount in new[] { 1, 4 })
{
    var snapshot = new ProjectSnapshot { Manifest = new() { DocumentId = Guid.NewGuid(), Width = side, Height = side },
        Images = new Dictionary<Guid, Surface>(), Masks = new Dictionary<Guid, MaskSurface>() };
    Guid id = Guid.Empty;
    for (int i = 0; i < layerCount; i++)
    {
        id = Guid.NewGuid(); var image = new Surface(side, side);
        for (int p = 0; p < image.Pixels.Length; p += 4)
        { image.Pixels[p] = image.Pixels[p + 1] = i == layerCount - 1 ? (byte)255 : (byte)0; image.Pixels[p + 2] = image.Pixels[p + 3] = 255; }
        snapshot.Manifest.Layers.Add(new() { Id = id, Name = "Pixels " + i, IsVisible = true, ImageFile = ProjectValidator.Uuid(id) + ".png", Transform = new() { Size = new(side, side) } });
        ((Dictionary<Guid, Surface>)snapshot.Images)[id] = image;
    }
    snapshot.Manifest.ActiveLayerId = id; var doc = new EditorDocument(snapshot);
    doc.SetSelection(Selection.Rectangle(side, side, 300, 300, 32, 32));
    long allocated = GC.GetAllocatedBytesForCurrentThread(); var timer = Stopwatch.StartNew(); var edit = doc.BeginFloatingSelection(id)!; timer.Stop();
    double captureMs = timer.Elapsed.TotalMilliseconds; long captureBytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
    allocated = GC.GetAllocatedBytesForCurrentThread(); timer.Restart(); edit.Prepare(); timer.Stop();
    double prepareMs = timer.Elapsed.TotalMilliseconds; long prepareBytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
    var value = edit.Value; var first = edit.Preview(value); var compositor = new CanvasCompositor(first.Snapshot); compositor.Render();
    RectI band = default; Surface rendered = null!;
    void Tick(int x)
    {
        value.Origin = new(x, 300); var preview = edit.Preview(value); compositor.SetSnapshot(preview.Snapshot);
        band = compositor.ExpandPixelDirty(preview.DirtyBounds); rendered = compositor.Render(band.X, band.Y, band.X + band.Width, band.Y + band.Height);
    }
    for (int i = 0; i < 4; i++) Tick(350 + i);
    var times = new double[16]; var bytes = new long[16];
    for (int i = 0; i < times.Length; i++)
    {
        allocated = GC.GetAllocatedBytesForCurrentThread(); timer.Restart(); Tick(360 + i); timer.Stop();
        times[i] = timer.Elapsed.TotalMilliseconds; bytes[i] = GC.GetAllocatedBytesForCurrentThread() - allocated;
    }
    if (!rendered.Pixels.AsSpan().SequenceEqual(new CanvasCompositor(compositor.Snapshot).Render().Pixels)) throw new Exception("Warm floating frame differs from full composition.");
    allocated = GC.GetAllocatedBytesForCurrentThread(); timer.Restart(); var result = edit.PrepareCommit(value)!; timer.Stop();
    double commitMs = timer.Elapsed.TotalMilliseconds; long commitBytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
    if (!doc.CommitFloatingSelection(result) || !rendered.Pixels.AsSpan().SequenceEqual(new CanvasCompositor(doc.Snapshot).Render().Pixels)) throw new Exception("Floating merge differs from the preview.");
    Array.Sort(times); Array.Sort(bytes);
    rows.Add(new { side, layerCount, selectionSide = 32, captureMs, captureKiB = captureBytes / 1024.0, prepareMs, prepareMiB = prepareBytes / 1048576.0,
        warmCpuMedianMs = (times[7] + times[8]) / 2, warmCpuMaxMs = times[^1], warmKiB = (bytes[7] + bytes[8]) / 2048.0,
        band, commitMs, commitMiB = commitBytes / 1048576.0, samples = times.Length, byteEqual = true });
}
Console.WriteLine(JsonSerializer.Serialize(new { status = "passed", kind = "Core CPU; no GPU upload or physical input", rows }, new JsonSerializerOptions { WriteIndented = true }));
