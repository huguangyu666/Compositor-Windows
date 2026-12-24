using System.Collections;
using System.Diagnostics;
using System.Linq.Expressions;
using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;
using Compositor.Core;

if (args.Length != 1 && !(args.Length == 2 && args[1] == "--control")) throw new ArgumentException("Pass the preserved pre-change Compositor.Core.dll path, optionally --control.");
string baselinePath = Path.GetFullPath(args[0]);
var baselineContext = new AssemblyLoadContext("gray-warp-baseline", isCollectible: true);
var baseline = baselineContext.LoadFromAssemblyPath(baselinePath);
// Match loading/JIT conditions. A default-context assembly and a collectible one had
// unequal small-case timings even when both binaries contained exactly the old code.
var currentContext = new AssemblyLoadContext("gray-warp-current", isCollectible: true);
string currentPath = args.Length == 2 ? baselinePath : typeof(EditorDocument).Assembly.Location;
var current = currentContext.LoadFromAssemblyPath(currentPath);
var rows = new List<object>();
foreach (var scenario in new[] {
    new Scenario(257, false, false, false, 0, null), new Scenario(257, false, true, false, 255, null),
    new Scenario(257, true, false, false, 0, null), new Scenario(257, true, true, true, 255, 2048),
    new Scenario(1024, false, false, false, 255, null), new Scenario(4096, false, false, false, 0, 2048),
    new Scenario(4096, false, false, false, 255, null) })
{
    var mask = Mask(scenario.Side, scenario.Background);
    var old = new PreparedCall(baseline, scenario, mask); var next = new PreparedCall(current, scenario, mask);
    // Separate type caches and JIT bodies are warm before alternated measurements in one process/thread.
    for (int i = 0; i < 2; i++) { old.Run(); next.Run(); }
    int samples = scenario.Side == 4096 && scenario.Limit is null ? 5 : 9;
    var oldTimes = new double[samples]; var nextTimes = new double[samples]; var oldBytes = new long[samples]; var nextBytes = new long[samples];
    Output oldOutput = null!, nextOutput = null!;
    for (int i = 0; i < samples; i++)
    {
        if (i % 2 == 0) { Measure(old, i, oldTimes, oldBytes, out oldOutput); Measure(next, i, nextTimes, nextBytes, out nextOutput); }
        else { Measure(next, i, nextTimes, nextBytes, out nextOutput); Measure(old, i, oldTimes, oldBytes, out oldOutput); }
        if (oldOutput.Width != nextOutput.Width || oldOutput.Height != nextOutput.Height || oldOutput.Placement != nextOutput.Placement
            || !oldOutput.Pixels.AsSpan().SequenceEqual(nextOutput.Pixels)) throw new InvalidOperationException("Gray warp differs from the preserved pre-change binary.");
    }
    rows.Add(new { scenario, samples, byteEqual = true, width = nextOutput.Width, height = nextOutput.Height,
        baselineMedianMs = Median(oldTimes), currentMedianMs = Median(nextTimes), baselineMaxMs = oldTimes.Max(), currentMaxMs = nextTimes.Max(),
        baselineMedianMiB = Median(oldBytes.Select(v => (double)v).ToArray()) / 1048576,
        currentMedianMiB = Median(nextBytes.Select(v => (double)v).ToArray()) / 1048576,
        hash = Convert.ToHexString(SHA256.HashData(nextOutput.Pixels)) });
}
Console.WriteLine(JsonSerializer.Serialize(new { status = "passed", kind = "Same-process, matching collectible contexts, alternated serial Core CPU; no GPU/physical input",
    runtime = RuntimeInformation.FrameworkDescription, architecture = RuntimeInformation.ProcessArchitecture.ToString(),
    vectorAccelerated = Vector.IsHardwareAccelerated, doubleLanes = Vector<double>.Count,
    tieredCompilation = Environment.GetEnvironmentVariable("DOTNET_TieredCompilation"), hardwareIntrinsics = Environment.GetEnvironmentVariable("DOTNET_EnableHWIntrinsic"),
    baselineBinarySha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(baselinePath))),
    currentBinarySha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(current.Location))), rows }, new JsonSerializerOptions { WriteIndented = true }));

static byte[] Mask(int side, byte background)
{
    var bytes = new byte[side * side]; new Random(7301).NextBytes(bytes);
    for (int y = 0; y < side; y++) for (int x = 0; x < side; x++)
        if (x < 4 || y < 4 || x >= side - 4 || y >= side - 4) bytes[y * side + x] = background;
    return bytes;
}
static void Measure(PreparedCall call, int i, double[] times, long[] bytes, out Output output)
{
    long before = GC.GetAllocatedBytesForCurrentThread(); var watch = Stopwatch.StartNew(); var result = call.Run(); watch.Stop();
    times[i] = watch.Elapsed.TotalMilliseconds; bytes[i] = GC.GetAllocatedBytesForCurrentThread() - before; output = call.Read(result);
}
static double Median(double[] values) { var sorted = values.Order().ToArray(); return (sorted[(sorted.Length - 1) / 2] + sorted[sorted.Length / 2]) / 2; }
sealed record Scenario(int Side, bool Fold, bool FlipX, bool FlipY, byte Background, int? Limit);
sealed record Output(int Width, int Height, string Placement, byte[] Pixels);

sealed class PreparedCall
{
    private readonly Func<object> invoke;
    private readonly Guid id;
    private readonly Array corners;
    private readonly Func<double, double, object> point;
    private readonly double initialX, initialY;
    private int phase;
    public PreparedCall(Assembly assembly, Scenario scenario, byte[] mask)
    {
        Type Type(string name) => assembly.GetType("Compositor.Core." + name, throwOnError: true)!;
        var documentType = Type("EditorDocument"); var doc = documentType.GetMethod("Create")!.Invoke(null, [1, 1])!;
        var snapshot = Get(doc, "Snapshot"); var manifest = Get(snapshot, "Manifest"); Set(manifest, "Width", scenario.Side); Set(manifest, "Height", scenario.Side);
        var layers = (IList)Get(manifest, "Layers"); var layer = layers[0]!; id = (Guid)Get(layer, "Id");
        var transform = Get(layer, "Transform"); Set(transform, "Size", Activator.CreateInstance(Type("SizeD"), (double)scenario.Side, (double)scenario.Side)!);
        Set(transform, "FlipX", scenario.FlipX); Set(transform, "FlipY", scenario.FlipY);
        Set(layer, "MaskFile", id.ToString().ToUpperInvariant() + ".mask.png"); Set(layer, "MaskLinked", false);
        var owned = Activator.CreateInstance(Type("MaskSurface"), scenario.Side, scenario.Side, mask)!;
        ((IDictionary)Get(snapshot, "Masks"))[id] = owned;
        var edit = documentType.GetMethod("BeginTransformDraft")!.Invoke(doc, [new[] { id }, true])!; var value = Get(edit, "Value");
        var pointType = Type("PointD"); corners = Array.CreateInstance(pointType, 4); double side = scenario.Side;
        (double X, double Y)[] positions = [(-.25, side * .1), (side * .95, -1.125), (side + .75, side * .91), (side * .06, side + .5)];
        if (scenario.Fold) positions[0] = (side * 1.1, side * 1.05);
        initialX = positions[0].X; initialY = positions[0].Y;
        var x = Expression.Parameter(typeof(double)); var y = Expression.Parameter(typeof(double));
        point = Expression.Lambda<Func<double, double, object>>(Expression.Convert(Expression.New(pointType.GetConstructor([typeof(double), typeof(double)])!, x, y), typeof(object)), x, y).Compile();
        for (int i = 0; i < 4; i++) corners.SetValue(Activator.CreateInstance(pointType, positions[i].X, positions[i].Y), i);
        var method = edit.GetType().GetMethod(scenario.Limit is null ? "PrepareDistortCommit" : "Preview")!;
        var parameters = scenario.Limit is null
            ? new Expression[] { Expression.Constant(value, value.GetType()), Expression.Constant(corners, corners.GetType()), Expression.Constant(default(CancellationToken)) }
            : [Expression.Constant(value, value.GetType()), Expression.Constant(corners, corners.GetType())];
        invoke = Expression.Lambda<Func<object>>(Expression.Convert(Expression.Call(Expression.Constant(edit), method, parameters), typeof(object))).Compile();
    }
    public object Run()
    {
        // Changing the endpoint each tick excludes the identical-corners preview cache hit.
        corners.SetValue(point(initialX + phase++ % 16 * .125, initialY), 0);
        return invoke() ?? throw new InvalidOperationException("Warp preparation failed.");
    }
    public Output Read(object result)
    {
        var snapshot = Get(result, "Snapshot"); var mask = ((IDictionary)Get(snapshot, "Masks"))[id]!;
        var layers = (IList)Get(Get(snapshot, "Manifest"), "Layers"); var placement = Get(layers[0]!, "MaskPlacement");
        return new((int)Get(mask, "Width"), (int)Get(mask, "Height"), JsonSerializer.Serialize(placement, placement.GetType()), (byte[])Get(mask, "Pixels"));
    }
    private static object Get(object value, string name) => value.GetType().GetProperty(name)!.GetValue(value)!;
    private static void Set(object value, string name, object item) => value.GetType().GetProperty(name)!.SetValue(value, item);
}
