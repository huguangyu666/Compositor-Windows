using Compositor.Core;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

if (args.Contains("--compare"))
{
    var rows = new List<object>();
    foreach (int size in new[] { 1024, 2048, 4096 })
    foreach (double sigma in new[] { 3.0, 10 })
    {
        var doc = EditorDocument.Create(size, size); var id = doc.Snapshot.Manifest.Layers[0].Id;
        var source = Pattern(size, size, 0); ((Dictionary<Guid, Surface>)doc.Snapshot.Images)[id] = source;
        Surface oldResult = source;
        double Old()
        {
            var timer = Stopwatch.StartNew(); var old = new BlurBaseline.Stroke(source, sigma);
            foreach (var p in new[] { new PointD(300, 300), new(302, 300), new(340, 302), new(1, 1) }) old.Stamp(p, 12, .5);
            timer.Stop(); oldResult = old.Working;
            return timer.Elapsed.TotalMilliseconds;
        }
        double Current()
        {
            var timer = Stopwatch.StartNew(); doc.BeginBlurStroke(id, sigma, new object());
            foreach (var p in new[] { new PointD(300, 300), new(302, 300), new(340, 302), new(1, 1) }) doc.BlurStampApply(id, p, 12, .5);
            doc.EndBlurStroke(); timer.Stop(); return timer.Elapsed.TotalMilliseconds;
        }
        Current(); Old(); AssertEqual(); doc.Undo();
        var oldMs = new List<double>(3); var newMs = new List<double>(3); long oldBytes = 0, newBytes = 0;
        for (int i = 0; i < 3; i++)
        {
            if (i % 2 == 0)
            {
                RunCurrent(); RunOld();
            }
            else
            {
                RunOld(); RunCurrent();
            }
            AssertEqual(); doc.Undo();
        }
        oldMs.Sort(); newMs.Sort();
        rows.Add(new { side = size, sigma, byteEqual = true, samples = 3,
            oldMedianMs = oldMs[1], newMedianMs = newMs[1], oldMaxMs = oldMs[^1], newMaxMs = newMs[^1],
            oldAllocatedMiB = oldBytes / (3.0 * 1048576), newAllocatedMiB = newBytes / (3.0 * 1048576) });
        Console.Error.WriteLine($"Measured {size} blur {sigma}.");
        void AssertEqual() { if (!oldResult.Pixels.AsSpan().SequenceEqual(doc.Snapshot.Images[id].Pixels)) throw new Exception("Blur pixels changed."); }
        void RunCurrent() { long before = GC.GetAllocatedBytesForCurrentThread(); newMs.Add(Current()); newBytes += GC.GetAllocatedBytesForCurrentThread() - before; }
        void RunOld() { long before = GC.GetAllocatedBytesForCurrentThread(); oldMs.Add(Old()); oldBytes += GC.GetAllocatedBytesForCurrentThread() - before; }
    }
    Console.WriteLine(JsonSerializer.Serialize(new { baselineCommit = args.Last(), runtime = Environment.Version.ToString(),
        tieredCompilation = Environment.GetEnvironmentVariable("DOTNET_TieredCompilation"), rows }, new JsonSerializerOptions { WriteIndented = true }));
    return;
}

if (args.Contains("--hashes"))
{
    var hashes = new List<object>();
    foreach (double sigma in new[] { .5, 3, 10, 50 })
    {
        var doc = EditorDocument.Create(79, 61); var id = doc.Snapshot.Manifest.Layers[0].Id;
        var source = Pattern(79, 61, 12);
        ((Dictionary<Guid, Surface>)doc.Snapshot.Images)[id] = source;
        var key = new object(); doc.BeginBlurStroke(id, sigma, key);
        foreach (var point in new[] { new PointD(0, 0), new(78, 60), new(40, 31), new(43, 32), new(40, 31) })
            doc.BlurStampApply(id, point, 9.5, .37);
        doc.EndBlurStroke();
        hashes.Add(new { sigma, sha256 = Convert.ToHexString(SHA256.HashData(doc.Snapshot.Images[id].Pixels)) });
    }
    Console.WriteLine(JsonSerializer.Serialize(hashes)); return;
}

int side = args.Contains("--first") ? 1024 : 4096;
var document = EditorDocument.Create(side, side); var layer = document.Snapshot.Manifest.Layers[0].Id;
var strokeKey = new object();
var ordinary = Measure(() => document.BeginStroke(strokeKey, layer, new(12, .5, .8, 200, 30, 50), new(300, 300)));
document.EndStroke(strokeKey); document.Undo();
var first = Measure(() => { document.BeginBlurStroke(layer, 10, strokeKey); document.BlurStampApply(layer, new(300, 300), 12, .5); });
document.EndBlurStroke();
Console.WriteLine(JsonSerializer.Serialize(new { side, ordinaryFirst = ordinary, blurFirst = first }));

static object Measure(Action operation)
{
    long before = GC.GetAllocatedBytesForCurrentThread(); var timer = Stopwatch.StartNew();
    operation(); timer.Stop();
    return new { ms = timer.Elapsed.TotalMilliseconds, allocatedMiB = (GC.GetAllocatedBytesForCurrentThread() - before) / 1048576.0 };
}
static Surface Pattern(int width, int height, int padding)
{
    int stride = width * 4 + padding; var source = new Surface(width, height, new byte[stride * height], stride);
    Array.Fill(source.Pixels, (byte)173); var random = new Random(3701);
    for (int y = 0; y < height; y++)
    for (int x = 0; x < width; x++)
    {
        int index = y * stride + x * 4; byte alpha = (byte)random.Next(256); source.Pixels[index + 3] = alpha;
        for (int c = 0; c < 3; c++) source.Pixels[index + c] = (byte)random.Next(alpha + 1);
    }
    return source;
}
