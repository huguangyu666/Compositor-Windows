using System.Diagnostics;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;
using Compositor.Core;

if (args.Length != 1 && !(args.Length == 2 && args[1] == "--control")) throw new ArgumentException("Pass the preserved pre-change Core DLL, optionally --control.");
string oldPath = Path.GetFullPath(args[0]), currentPath = args.Length == 2 ? oldPath : typeof(EditorDocument).Assembly.Location;
var oldContext = new AssemblyLoadContext("mask-display-before", isCollectible: true);
var currentContext = new AssemblyLoadContext("mask-display-after", isCollectible: true);
var oldAssembly = oldContext.LoadFromAssemblyPath(oldPath); var currentAssembly = currentContext.LoadFromAssemblyPath(currentPath);
var rows = new List<object>();
foreach (var scene in new[] {
    new Scene("1K HQ", 513, 507, 1024, -.375, -.875, 1026.25, 1035.125),
    new Scene("4K preview HQ", 2048, 2044, 4096, -24, -15, 4120, 4111),
    new Scene("4K preview flipped HQ", 2048, 2044, 4096, -24, -15, 4120, 4111, Flip: true),
    new Scene("4K to 1K HQ", 4096, 4096, 1024, -.125, .5, 1024.25, 1024.125),
    new Scene("4K preview at quarter scale", 2048, 2044, 1024, -24, -15, 4120, 4111, Scale: .25),
    new Scene("1K rotated fallback", 513, 507, 1024, -.375, -.875, 1026.25, 1035.125, Rotation: 33.125),
    new Scene("4K Smooth fallback", 2048, 2044, 4096, -24, -15, 4120, 4111, Sampling: "Smooth"),
    new Scene("4K Nearest fallback", 2048, 2044, 4096, -24, -15, 4120, 4111, Sampling: "Nearest"),
    new Scene("4K exact rows", 4096, 4096, 4096, 0, 0, 4096, 4096, IntegerMove: true) })
{
    var source = new byte[scene.MaskWidth * scene.MaskHeight]; new Random(7301).NextBytes(source);
    var old = new DisplayCall(oldAssembly, scene, source); var next = new DisplayCall(currentAssembly, scene, source);
    for (int i = 0; i < 2; i++) { old.Move(i); next.Move(i); old.Draw(); next.Draw(); }
    int samples = scene.Side == 4096 ? 5 : 9;
    var oldTimes = new double[samples]; var newTimes = new double[samples]; var oldBytes = new long[samples]; var newBytes = new long[samples];
    for (int i = 0; i < samples; i++)
    {
        old.Move(i + 2); next.Move(i + 2);
        if (i % 2 == 0) { Measure(old, i, oldTimes, oldBytes); Measure(next, i, newTimes, newBytes); }
        else { Measure(next, i, newTimes, newBytes); Measure(old, i, oldTimes, oldBytes); }
        if (!old.Pixels.AsSpan().SequenceEqual(next.Pixels)) throw new InvalidOperationException(scene.Name + " differs from the preserved scalar display.");
    }
    if (!source.AsSpan().SequenceEqual(old.MaskPixels) || !source.AsSpan().SequenceEqual(next.MaskPixels)) throw new InvalidOperationException("Mask display mutated its source.");
    rows.Add(new { scene, samples, byteEqual = true, sourceUnchanged = true, baselineMedianMs = Median(oldTimes), currentMedianMs = Median(newTimes),
        baselineMaxMs = oldTimes.Max(), currentMaxMs = newTimes.Max(), baselineMedianBytes = Median(oldBytes.Select(v => (double)v).ToArray()),
        currentMedianBytes = Median(newBytes.Select(v => (double)v).ToArray()), hash = Convert.ToHexString(SHA256.HashData(next.Pixels)) });
}
Console.WriteLine(JsonSerializer.Serialize(new { status = "passed", kind = "Same-process matching collectible contexts, alternated serial MaskDisplay.Draw only; no GPU/physical input",
    runtime = RuntimeInformation.FrameworkDescription, architecture = RuntimeInformation.ProcessArchitecture.ToString(), avx2 = Avx2.IsSupported,
    tieredCompilation = Environment.GetEnvironmentVariable("DOTNET_TieredCompilation"), hardwareIntrinsics = Environment.GetEnvironmentVariable("DOTNET_EnableHWIntrinsic"),
    enableAvx2 = Environment.GetEnvironmentVariable("DOTNET_EnableAVX2"),
    baselineBinarySha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(oldPath))),
    currentBinarySha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(currentPath))), rows }, new JsonSerializerOptions { WriteIndented = true }));

static void Measure(DisplayCall call, int index, double[] times, long[] bytes)
{
    long before = GC.GetAllocatedBytesForCurrentThread(); var watch = Stopwatch.StartNew(); call.Draw(); watch.Stop();
    times[index] = watch.Elapsed.TotalMilliseconds; bytes[index] = GC.GetAllocatedBytesForCurrentThread() - before;
}
static double Median(double[] values) { var sorted = values.Order().ToArray(); return (sorted[(sorted.Length - 1) / 2] + sorted[sorted.Length / 2]) / 2; }
sealed record Scene(string Name, int MaskWidth, int MaskHeight, int Side, double X, double Y, double Width, double Height,
    bool Flip = false, double Rotation = 0, double Scale = 1, string Sampling = "HighQuality", bool IntegerMove = false);

sealed class DisplayCall
{
    private readonly Action draw;
    private readonly Action<double> setX;
    private readonly Scene scene;
    public byte[] Pixels { get; }
    public byte[] MaskPixels { get; }
    public DisplayCall(Assembly assembly, Scene scene, byte[] source)
    {
        this.scene = scene;
        Type Type(string name) => assembly.GetType("Compositor.Core." + name, throwOnError: true)!;
        var mask = Activator.CreateInstance(Type("MaskSurface"), scene.MaskWidth, scene.MaskHeight, source.ToArray())!;
        MaskPixels = (byte[])Get(mask, "Pixels"); var output = Activator.CreateInstance(Type("Surface"), scene.Side, scene.Side)!;
        Pixels = (byte[])Get(output, "Pixels");
        var transform = Activator.CreateInstance(Type("LayerTransform"))!;
        Set(transform, "Size", Activator.CreateInstance(Type("SizeD"), scene.Width, scene.Height)!);
        Set(transform, "Sampling", Enum.Parse(Type("LayerSampling"), scene.Sampling));
        Set(transform, "Rotation", scene.Rotation); Set(transform, "FlipX", scene.Flip); Set(transform, "FlipY", scene.Flip);
        var x = Expression.Parameter(typeof(double)); var origin = Expression.New(Type("PointD").GetConstructor([typeof(double), typeof(double)])!, x, Expression.Constant(scene.Y));
        setX = Expression.Lambda<Action<double>>(Expression.Call(Expression.Constant(transform), transform.GetType().GetProperty("Origin")!.SetMethod!, origin), x).Compile();
        var band = Activator.CreateInstance(Type("RectI"), 0, 0, scene.Side, scene.Side)!;
        draw = Expression.Lambda<Action>(Expression.Call(Type("MaskDisplay").GetMethod("Draw")!, Expression.Constant(mask), Expression.Constant(transform),
            Expression.Constant(output), Expression.Constant(band), Expression.Constant(scene.Scale))).Compile();
    }
    public void Move(int phase) => setX(scene.X + phase % 16 * (scene.IntegerMove ? 1 : .125));
    public void Draw() => draw();
    private static object Get(object value, string name) => value.GetType().GetProperty(name)!.GetValue(value)!;
    private static void Set(object value, string name, object item) => value.GetType().GetProperty(name)!.SetValue(value, item);
}
