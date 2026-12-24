using Compositor.Core;
using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

var hashes = new List<object>();
foreach (string kind in new[] { "opaque", "transparent", "mixed", "partial", "dirty-transparent" })
{
    var source = Pattern(65, 17, kind, 91, 12); var canvas = Pattern(65, 17, "partial", 73, 20);
    new CompositionBaseline.CompositeKernel(canvas).Composite(source, LayerBlendMode.Normal, 1, 3, 2, 61, 14);
    hashes.Add(new { kind, sha256 = Convert.ToHexString(SHA256.HashData(canvas.Pixels)) });
}
if (args.Contains("--hashes")) { Console.WriteLine(JsonSerializer.Serialize(hashes)); return; }

var placementRows = new List<object>(); var compositeRows = new List<object>();
foreach (int side in new[] { 1024, 2048, 4096 })
{
    var source = Pattern(side, side, "opaque", 91, 12); var old = new Surface(side, side); var current = old.Clone();
    foreach (var sampling in new[] { LayerSampling.Nearest, LayerSampling.Smooth, LayerSampling.HighQuality })
    {
        var transform = new LayerTransform { Size = new(side, side), Sampling = sampling };
        Action Old() => () => CompositionBaseline.Resampler.Draw(source, transform, old, 0, 0, side, side);
        Action New() => () => Resampler.Draw(source, transform, current, 0, 0, side, side);
        Old()(); New()(); AssertEqual(old, current);
        placementRows.Add(new { side, sampling, byteEqual = true, timings = Compare(Old(), New(), () => { }) });
    }
    foreach (string kind in new[] { "opaque", "mixed", "partial" })
    {
        source = Pattern(side, side, kind, 91, 12);
        var background = Pattern(side, side, "partial", 73, 0);
        var owner = new CanvasCompositor(EditorDocument.Create(side, side).Snapshot); current = owner.Render();
        var oldKernel = new CompositionBaseline.CompositeKernel(old);
        var newKernel = typeof(CanvasCompositor).GetMethod("Composite", BindingFlags.Instance | BindingFlags.NonPublic)!
            .CreateDelegate<Action<Surface, LayerBlendMode, float, int, int, int, int>>(owner);
        void Reset() { background.Pixels.CopyTo(old.Pixels, 0); background.Pixels.CopyTo(current.Pixels, 0); }
        void Old() => oldKernel.Composite(source, LayerBlendMode.Normal, 1, 0, 0, side, side);
        void New() => newKernel(source, LayerBlendMode.Normal, 1, 0, 0, side, side);
        Reset(); Old(); New(); AssertEqual(old, current);
        compositeRows.Add(new { side, kind, byteEqual = true, timings = Compare(Old, New, Reset) });
    }
}
Console.WriteLine(JsonSerializer.Serialize(new { baselineCommit = args.FirstOrDefault() ?? "4c9582f",
    runtime = Environment.Version.ToString(), tieredCompilation = Environment.GetEnvironmentVariable("DOTNET_TieredCompilation"),
    vectorBytes = System.Numerics.Vector<byte>.Count, hashes, placementRows, compositeRows },
    new JsonSerializerOptions { WriteIndented = true }));

static object Compare(Action old, Action current, Action reset)
{
    var oldMs = new List<double>(); var newMs = new List<double>(); long oldBytes = 0, newBytes = 0;
    for (int i = 0; i < 5; i++)
    {
        if (i % 2 == 0) { reset(); Run(old, oldMs, ref oldBytes); reset(); Run(current, newMs, ref newBytes); }
        else { reset(); Run(current, newMs, ref newBytes); reset(); Run(old, oldMs, ref oldBytes); }
    }
    oldMs.Sort(); newMs.Sort();
    return new { oldMedianMs = oldMs[2], newMedianMs = newMs[2], oldMaxMs = oldMs[^1], newMaxMs = newMs[^1],
        oldAllocatedKiB = oldBytes / 5120.0, newAllocatedKiB = newBytes / 5120.0, samples = 5 };
}
static void Run(Action operation, List<double> times, ref long bytes)
{
    long before = GC.GetAllocatedBytesForCurrentThread(); var timer = Stopwatch.StartNew();
    operation(); timer.Stop(); bytes += GC.GetAllocatedBytesForCurrentThread() - before; times.Add(timer.Elapsed.TotalMilliseconds);
}
static void AssertEqual(Surface left, Surface right)
{
    if (!left.Pixels.AsSpan().SequenceEqual(right.Pixels)) throw new Exception("Pixels changed.");
}
static Surface Pattern(int width, int height, string kind, int seed, int padding)
{
    int stride = width * 4 + padding; var image = new Surface(width, height, new byte[stride * height], stride);
    Array.Fill(image.Pixels, (byte)173); var random = new Random(seed);
    for (int y = 0; y < height; y++)
    for (int x = 0; x < width; x++)
    {
        int alpha = kind switch { "opaque" => 255, "transparent" or "dirty-transparent" => 0,
            "mixed" when x % 48 < 16 => 255, "mixed" when x % 48 < 32 => 0, _ => random.Next(1, 255) };
        int index = y * stride + x * 4; image.Pixels[index + 3] = (byte)alpha;
        for (int c = 0; c < 3; c++) image.Pixels[index + c] = (byte)random.Next(kind == "dirty-transparent" ? 256 : alpha + 1);
    }
    return image;
}
