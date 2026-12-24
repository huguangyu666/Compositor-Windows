using Compositor.Core;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

var hashes = new List<object>();
string baselineCommit = args.FirstOrDefault(arg => !arg.StartsWith('-')) ?? "29c4b02";
foreach (var (width, height, blur, referenceWidth, referenceHeight) in new[] {
    (201, 179, 8, 201, 179), (377, 293, 40, 377, 293), (181, 7, 500, 181, 7),
    (1, 171, 40, 1, 171), (179, 1, 8, 179, 1), (51, 47, 40, 1024, 1024) })
{
    var input = new byte[width * height]; new Random(7301).NextBytes(input);
    ColdBaseline.EffectGaussian.ApplyWindow(input, width, height, blur, referenceWidth, referenceHeight);
    hashes.Add(new { width, height, blur, referenceWidth, referenceHeight, sha256 = Convert.ToHexString(SHA256.HashData(input)) });
}
if (args.Contains("--hashes")) { Console.WriteLine(JsonSerializer.Serialize(hashes)); return; }

var rows = new List<object>();
foreach (int side in new[] { 1024, 2048, 4096 })
foreach (int blur in new[] { 8, 40 })
{
    var source = new Surface(side, side); Array.Fill(source.Pixels, (byte)255);
    var effects = new LayerEffects { Shadow = new() { Blur = blur, Distance = 20 } };
    Surface Old() => ColdBaseline.LayerEffectsRenderer.Render(source, null, effects).Result;
    Surface New() => LayerEffectsRenderer.Render(source, null, effects).Result;
    var old = Old(); var current = New();
    if (!old.Pixels.AsSpan().SequenceEqual(current.Pixels)) throw new Exception("Output changed.");
    var oldSamples = new List<double>(); var newSamples = new List<double>(); long oldBytes = 0, newBytes = 0;
    for (int i = 0; i < 5; i++)
    {
        if (i % 2 == 0) { Measure(Old, oldSamples, ref oldBytes); Measure(New, newSamples, ref newBytes); }
        else { Measure(New, newSamples, ref newBytes); Measure(Old, oldSamples, ref oldBytes); }
    }
    oldSamples.Sort(); newSamples.Sort();
    rows.Add(new { side, blur, baselineCommit, byteEqual = true,
        oldMedianMs = oldSamples[2], newMedianMs = newSamples[2], oldMaxMs = oldSamples[^1], newMaxMs = newSamples[^1],
        oldAllocatedMiB = oldBytes / 1048576.0 / 5, newAllocatedMiB = newBytes / 1048576.0 / 5, samples = 5 });
}
Console.WriteLine(JsonSerializer.Serialize(new { hashes, rows }, new JsonSerializerOptions { WriteIndented = true }));

static void Measure(Func<Surface> render, List<double> times, ref long bytes)
{
    long allocated = GC.GetAllocatedBytesForCurrentThread(); var timer = Stopwatch.StartNew();
    var frame = render(); timer.Stop(); bytes += GC.GetAllocatedBytesForCurrentThread() - allocated;
    times.Add(timer.Elapsed.TotalMilliseconds); GC.KeepAlive(frame);
}
