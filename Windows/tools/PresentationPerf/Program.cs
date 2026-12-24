using System.Diagnostics;
using System.Linq.Expressions;
using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;
using Compositor.Renderer;

if (args.Length != 1 && !(args.Length == 2 && args[1] == "--control")) throw new ArgumentException("Pass the preserved Renderer DLL, optionally --control.");
string oldPath = Path.GetFullPath(args[0]), currentPath = args.Length == 2 ? oldPath : typeof(SurfacePresentation).Assembly.Location;
var oldContext = new AssemblyLoadContext("presentation-before", isCollectible: true);
var newContext = new AssemblyLoadContext("presentation-after", isCollectible: true);
var oldCore = oldContext.LoadFromAssemblyPath(Path.Combine(Path.GetDirectoryName(oldPath)!, "Compositor.Core.dll"));
var newCore = newContext.LoadFromAssemblyPath(Path.Combine(Path.GetDirectoryName(currentPath)!, "Compositor.Core.dll"));
var oldRenderer = oldContext.LoadFromAssemblyPath(oldPath); var newRenderer = newContext.LoadFromAssemblyPath(currentPath);
var rows = new List<object>();
foreach (var scene in new[] {
    new Scene("1K full", 1024, 1024, 1024, 1024), new Scene("4K full", 4096, 4096, 4096, 4096),
    new Scene("4K padded rows and tail", 4100, 2051, 4093, 2047, 3, 2, 3, 5),
    new Scene("4K brush band", 4096, 4096, 205, 204, 1946, 1946),
    new Scene("4K small selection band", 4096, 4096, 37, 36, 1981, 1981),
    new Scene("small unaligned tail", 43, 7, 33, 3, 3, 2, 3, 2),
    new Scene("single pixel scalar", 9, 7, 1, 3, 3, 2, 3, 2) })
{
    int stride = scene.Width * 4 + scene.SourcePadding;
    var source = new byte[stride * scene.Height + 17]; new Random(7301).NextBytes(source);
    var old = new FillCall(oldCore, oldRenderer, scene, source); var next = new FillCall(newCore, newRenderer, scene, source);
    for (int i = 0; i < 4; i++) { old.Fill(); next.Fill(); }
    const int samples = 9;
    var oldTimes = new double[samples]; var newTimes = new double[samples]; var oldBytes = new long[samples]; var newBytes = new long[samples];
    for (int i = 0; i < samples; i++)
    {
        if (i % 2 == 0) { Measure(old, i, oldTimes, oldBytes); Measure(next, i, newTimes, newBytes); }
        else { Measure(next, i, newTimes, newBytes); Measure(old, i, oldTimes, oldBytes); }
        if (!old.Bgra.AsSpan().SequenceEqual(next.Bgra)) throw new InvalidOperationException(scene.Name + " differs from the preserved scalar presentation.");
    }
    if (!old.Source.AsSpan().SequenceEqual(source) || !next.Source.AsSpan().SequenceEqual(source)) throw new InvalidOperationException("Presentation mutated the source.");
    rows.Add(new { scene, samples, byteEqual = true, sourceUnchanged = true, baselineMedianMs = Median(oldTimes), currentMedianMs = Median(newTimes),
        baselineMaxMs = oldTimes.Max(), currentMaxMs = newTimes.Max(), baselineMedianBytes = Median(oldBytes.Select(v => (double)v).ToArray()),
        currentMedianBytes = Median(newBytes.Select(v => (double)v).ToArray()), hash = Convert.ToHexString(SHA256.HashData(next.Bgra)) });
}
Console.WriteLine(JsonSerializer.Serialize(new { status = "passed", kind = "Matching collectible contexts, alternated serial FillBgra only; no GPU or physical input",
    runtime = RuntimeInformation.FrameworkDescription, architecture = RuntimeInformation.ProcessArchitecture.ToString(), vector = Vector.IsHardwareAccelerated,
    lanes = Vector<uint>.Count, littleEndian = BitConverter.IsLittleEndian, tieredCompilation = Environment.GetEnvironmentVariable("DOTNET_TieredCompilation"),
    hardwareIntrinsics = Environment.GetEnvironmentVariable("DOTNET_EnableHWIntrinsic"), enableAvx2 = Environment.GetEnvironmentVariable("DOTNET_EnableAVX2"),
    baselineBinarySha256 = Hash(oldPath), currentBinarySha256 = Hash(currentPath), baselineCoreSha256 = Hash(oldCore.Location), currentCoreSha256 = Hash(newCore.Location),
    baselineCoreVersion = oldCore.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
    currentCoreVersion = newCore.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion, rows }, new JsonSerializerOptions { WriteIndented = true }));

static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
static void Measure(FillCall call, int index, double[] times, long[] bytes)
{
    long before = GC.GetAllocatedBytesForCurrentThread(); var watch = Stopwatch.StartNew(); call.Fill(); watch.Stop();
    times[index] = watch.Elapsed.TotalMilliseconds; bytes[index] = GC.GetAllocatedBytesForCurrentThread() - before;
}
static double Median(double[] values) => values.Order().ElementAt(values.Length / 2);
sealed record Scene(string Name, int Width, int Height, int BandWidth, int BandHeight, int X = 0, int Y = 0, int SourcePadding = 0, int TargetPadding = 0);

sealed class FillCall
{
    private readonly Action fill;
    public byte[] Source { get; }
    public byte[] Bgra { get; }
    public FillCall(Assembly core, Assembly renderer, Scene scene, byte[] source)
    {
        Source = source.ToArray(); int packedWidth = scene.BandWidth + scene.TargetPadding;
        Bgra = Enumerable.Repeat((byte)173, packedWidth * scene.BandHeight * 4 + 19).ToArray();
        var type = core.GetType("Compositor.Core.Surface", throwOnError: true)!;
        var surface = Activator.CreateInstance(type, scene.Width, scene.Height, Source, scene.Width * 4 + scene.SourcePadding)!;
        var method = renderer.GetType("Compositor.Renderer.SurfacePresentation", throwOnError: true)!.GetMethod("FillBgra")!;
        fill = Expression.Lambda<Action>(Expression.Call(method, Expression.Constant(surface), Expression.Constant(Bgra), Expression.Constant(packedWidth),
            Expression.Constant(scene.X), Expression.Constant(scene.Y), Expression.Constant(scene.X + scene.BandWidth), Expression.Constant(scene.Y + scene.BandHeight))).Compile();
    }
    public void Fill() => fill();
}
