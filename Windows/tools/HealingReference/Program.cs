using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Compositor.Core.Tests;

if (args.Length != 2) throw new ArgumentException("Pass the reference DLL and fixture output paths.");
string dll = Path.GetFullPath(args[0]);
NativeLibrary.SetDllImportResolver(typeof(Reference).Assembly, (_, _, _) => NativeLibrary.Load(dll));
var fixtures = new List<object>();
foreach (var name in HealingTestImages.Cases)
for (int mode = 0; mode < 3; mode++)
{
    var (image, coverage) = HealingTestImages.Create(name);
    string input = Convert.ToHexString(SHA256.HashData(image.Pixels));
    uint seed = 0x13579bdu;
    float opacity = .65f;
    int status = Reference.Heal(image.Pixels, coverage.Pixels, (nuint)image.Width, (nuint)image.Height, (nuint)image.Stride, opacity, mode, seed);
    if (status != 0) throw new InvalidOperationException("The original C reference failed.");
    fixtures.Add(new { name, mode, seed, opacity, input, output = Convert.ToHexString(SHA256.HashData(image.Pixels)) });
}
File.WriteAllText(Path.GetFullPath(args[1]), JsonSerializer.Serialize(fixtures, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"Generated {fixtures.Count} fixtures from the original HealPixels.c with MSVC /O2 /fp:precise.");

static class Reference
{
    [DllImport("reference", EntryPoint = "compositor_reference_heal", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int Heal(byte[] rgba, byte[] coverage, nuint width, nuint height, nuint stride, float opacity, int mode, uint seed);
}
