using Compositor.Core;
using Xunit;

namespace Compositor.Core.Tests
{
    using CubeLut3D = Compositor.Core.Lut.CubeLut3D;
    using CubeLutLibrary = Compositor.Core.Lut.CubeLutLibrary;

/// <summary>
/// The standalone <c>.cube</c> engine: the identity table's exactness, the standard file
/// reader/writer round trip, the four built-in looks, the RGBA applier's alpha contract and the
/// layer operation's single undo step.
/// </summary>
public sealed class CubeLutLibraryTests
{
    // --- The identity table ---

    [Fact]
    public void IdentityTableLeavesEveryPixelByteUntouched()
    {
        var identity = CubeLutLibrary.CreateIdentity(17);
        var source = SampleRgba(7, 5);
        var destination = new byte[source.Length];

        CubeLutLibrary.ApplyLutToRgba(source, destination, 7, 5, identity, 1.0);

        AssertSameBytes(source, destination);
        Assert.Equal(17, identity.Size);
        Assert.Equal("Identity", identity.Title);
        Assert.Equal(17 * 17 * 17 * 3, identity.Data.Length);
    }

    [Fact]
    public void IdentityTableHasRedAsItsFastestAxis()
    {
        var identity = CubeLutLibrary.CreateIdentity(2);

        // Node order is red fastest, then green, then blue.
        Assert.Equal(0.0, identity.Data[0], 6);
        Assert.Equal(1.0, identity.Data[3], 6);
        Assert.Equal(1.0, identity.Data[7], 6);
        Assert.Equal(1.0, identity.Data[14], 6);
        AssertColor((1, 0, 0), identity.Evaluate(1, 0, 0));
        AssertColor((0, 1, 0), identity.Evaluate(0, 1, 0));
        AssertColor((0, 0, 1), identity.Evaluate(0, 0, 1));
    }

    [Fact]
    public void IdentityTableRejectsAnUnsupportedSize()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => CubeLutLibrary.CreateIdentity(1));
        Assert.Throws<ArgumentOutOfRangeException>(() => CubeLutLibrary.CreateIdentity(CubeLutLibrary.MaxSize + 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => CubeLutLibrary.CreatePreset("teal-orange", 1));
    }

    // --- Parsing the standard file ---

    [Fact]
    public void ParsesTitleSizeDomainCommentsTabsAndWindowsLines()
    {
        string text = string.Join("\r\n",
            "# written by a grading application",
            "TITLE \"Tabbed\"",
            "\tLUT_3D_SIZE\t2",
            "DOMAIN_MIN\t0.1\t0.2\t0.3",
            "DOMAIN_MAX\t0.9\t0.8\t0.7",
            "\t# a comment between the fields",
            "0 0 0            # black",
            "1 0 0",
            "0 1 0",
            "1 1 0",
            "0 0 1",
            "1 0 1",
            "0 1 1",
            "1 1 1");

        var lut = CubeLutLibrary.ParseCube("\uFEFF" + text);

        Assert.Equal(2, lut.Size);
        Assert.Equal("Tabbed", lut.Title);
        Assert.Equal(24, lut.Data.Length);
        AssertClose(0.1, lut.DomainMinRed);
        AssertClose(0.2, lut.DomainMinGreen);
        AssertClose(0.3, lut.DomainMinBlue);
        AssertClose(0.9, lut.DomainMaxRed);
        AssertClose(0.8, lut.DomainMaxGreen);
        AssertClose(0.7, lut.DomainMaxBlue);
        // The domain maps the first corner to the first node and the last corner to the last.
        AssertColor((0, 0, 0), lut.Evaluate(0.1, 0.2, 0.3));
        AssertColor((1, 0, 1), lut.Evaluate(0.9, 0.2, 0.7));
    }

    [Fact]
    public void ParsedDomainMapsInputsBeforeInterpolation()
    {
        string text = string.Join('\n',
            "TITLE \"Domain Probe\"",
            "LUT_3D_SIZE 2",
            "DOMAIN_MIN 0.25 0.25 0.25",
            "DOMAIN_MAX 0.75 0.75 0.75",
            "0 0 0",
            "1 0 0",
            "0 1 0",
            "1 1 0",
            "0 0 1",
            "1 0 1",
            "0 1 1",
            "1 1 1");

        var lut = CubeLutLibrary.ParseCube(text);

        AssertColor((0, 0, 0), lut.Evaluate(0.25, 0.25, 0.25));
        AssertColor((0.5, 0.5, 0.5), lut.Evaluate(0.5, 0.5, 0.5));
        AssertColor((1, 1, 1), lut.Evaluate(0.75, 0.75, 0.75));
        // Inputs outside the domain clamp to its corners.
        AssertColor((1, 1, 1), lut.Evaluate(2, 2, 2));
    }

    [Fact]
    public void RejectsMalformedCubeText()
    {
        Assert.Throws<ArgumentNullException>(() => CubeLutLibrary.ParseCube(null!));
        Assert.Throws<CubeLutFormatException>(() => CubeLutLibrary.ParseCube(""));
        Assert.Throws<CubeLutFormatException>(() => CubeLutLibrary.ParseCube("# only a comment\n"));
        Assert.Throws<CubeLutFormatException>(() => CubeLutLibrary.ParseCube("LUT_3D_SIZE 2\n0 0 0\n"));
        Assert.Throws<CubeLutFormatException>(() => CubeLutLibrary.ParseCube(
            "LUT_3D_SIZE 2\n0 0 0\n1 1 1\n0 0 0\n1 1 1\n0 0 0\n1 1 1\n0 0 0\n"));
        Assert.Throws<CubeLutFormatException>(() => CubeLutLibrary.ParseCube("LUT_1D_SIZE 16\n"));
        Assert.Throws<CubeLutFormatException>(() => CubeLutLibrary.ParseCube("LUT_3D_SIZE 2\nnope 0 0\n"));
        Assert.Throws<CubeLutFormatException>(() => CubeLutLibrary.ParseCube("LUT_3D_SIZE 2\n0 0\n"));
        Assert.Throws<CubeLutFormatException>(() => CubeLutLibrary.ParseCube(
            "LUT_3D_SIZE 2\nDOMAIN_MIN 1 1 1\nDOMAIN_MAX 0 0 0\n0 0 0\n1 1 1\n0 0 0\n1 1 1\n0 0 0\n1 1 1\n0 0 0\n1 1 1\n"));
    }

    [Fact]
    public void LoadCubeRefusesABlankPathAndAMissingFile()
    {
        Assert.Throws<ArgumentException>(() => CubeLutLibrary.LoadCube("   "));
        string missing = Path.Combine(Path.GetTempPath(), "missing-" + Guid.NewGuid().ToString("N") + ".cube");
        Assert.Throws<FileNotFoundException>(() => CubeLutLibrary.LoadCube(missing));
    }

    // --- Writing the standard file ---

    [Fact]
    public void FormatsTheStandardHeaderAndReparsesTheSameTable()
    {
        var identity = CubeLutLibrary.CreateIdentity(5);
        var withDomain = identity with
        {
            DomainMinRed = 0.1,
            DomainMinGreen = 0.2,
            DomainMinBlue = 0.3,
            DomainMaxRed = 0.9,
            DomainMaxGreen = 0.8,
            DomainMaxBlue = 0.7,
        };

        string text = CubeLutLibrary.FormatCube(withDomain);
        var parsed = CubeLutLibrary.ParseCube(text);

        Assert.Contains("TITLE \"Identity\"", text);
        Assert.Contains("LUT_3D_SIZE 5", text);
        Assert.Contains("DOMAIN_MIN 0.100000000 0.200000000 0.300000000", text);
        Assert.Contains("DOMAIN_MAX 0.900000000 0.800000000 0.700000000", text);
        Assert.Equal(5, parsed.Size);
        Assert.Equal("Identity", parsed.Title);
        Assert.Equal(withDomain.Data.Length, parsed.Data.Length);
        for (int index = 0; index < withDomain.Data.Length; index++)
            AssertClose(withDomain.Data[index], parsed.Data[index], 1e-6);
        AssertClose(0.1, parsed.DomainMinRed);
        AssertClose(0.7, parsed.DomainMaxBlue);
    }

    [Fact]
    public void FormatsAParsedTableBackToTheSameGrid()
    {
        var first = CubeLutLibrary.ParseCube(CubeLutLibrary.FormatCube(CubeLutLibrary.CreateIdentity(3)));
        string secondText = CubeLutLibrary.FormatCube(first);
        var second = CubeLutLibrary.ParseCube(secondText);

        Assert.Equal(first.Size, second.Size);
        Assert.Equal(first.Title, second.Title);
        Assert.Equal(first.Data.Length, second.Data.Length);
        for (int index = 0; index < first.Data.Length; index++)
            AssertClose(first.Data[index], second.Data[index], 1e-6);
    }

    [Fact]
    public void FormatCubeRejectsAMalformedTable()
    {
        var tooShort = new CubeLut3D("Broken", 2, new float[3]);
        var unsupported = new CubeLut3D("Broken", 1, new float[3]);
        var notFinite = new CubeLut3D("Broken", 2, Enumerable.Repeat(float.NaN, 24).ToArray());

        Assert.Throws<ArgumentException>(() => CubeLutLibrary.FormatCube(tooShort));
        Assert.Throws<ArgumentOutOfRangeException>(() => CubeLutLibrary.FormatCube(unsupported));
        Assert.Throws<ArgumentException>(() => CubeLutLibrary.FormatCube(notFinite));
        Assert.Throws<ArgumentNullException>(() => CubeLutLibrary.FormatCube(null!));
    }

    // --- The four built-in presets ---

    [Fact]
    public void PresetsExposeTheFourRequiredLooks()
    {
        Assert.Equal(4, CubeLutLibrary.Presets.Count);
        var ids = CubeLutLibrary.Presets.Select(preset => preset.Id).ToArray();
        Assert.Contains("teal-orange", ids);
        Assert.Contains("vintage-warm", ids);
        Assert.Contains("noir-contrast", ids);
        Assert.Contains("bleach-bypass", ids);

        Assert.True(CubeLutLibrary.TryParsePreset("Teal & Orange", out var display));
        Assert.Equal("teal-orange", display.Id);
        Assert.True(CubeLutLibrary.TryParsePreset("teal_orange", out var snake));
        Assert.Equal("teal-orange", snake.Id);
        Assert.False(CubeLutLibrary.TryParsePreset("not a look", out _));
        Assert.Throws<ArgumentException>(() => CubeLutLibrary.CreatePreset("not a look"));
    }

    [Theory]
    [InlineData("teal-orange")]
    [InlineData("vintage-warm")]
    [InlineData("noir-contrast")]
    [InlineData("bleach-bypass")]
    public void EachPresetChangesAColorfulPixel(string id)
    {
        var lut = CubeLutLibrary.CreatePreset(id, 9);

        Assert.Equal(9, lut.Size);
        Assert.Equal(9 * 9 * 9 * 3, lut.Data.Length);
        Assert.False(string.IsNullOrWhiteSpace(lut.Title));

        var source = new byte[] { 190, 120, 60, 255 };
        var destination = new byte[4];
        CubeLutLibrary.ApplyLutToRgba(source, destination, 1, 1, lut, 1.0);

        Assert.Equal(255, destination[3]);
        Assert.True(destination[0] != source[0] || destination[1] != source[1] || destination[2] != source[2],
            $"{id} left the pixel unchanged.");
    }

    [Fact]
    public void TheFourPresetsProduceDifferentLooks()
    {
        var source = new byte[] { 190, 120, 60, 255 };
        var looks = new List<(byte R, byte G, byte B)>();

        foreach (var preset in CubeLutLibrary.Presets)
        {
            var lut = CubeLutLibrary.CreatePreset(preset.Id, 9);
            var destination = new byte[4];
            CubeLutLibrary.ApplyLutToRgba(source, destination, 1, 1, lut, 1.0);
            looks.Add((destination[0], destination[1], destination[2]));
        }

        Assert.Equal(CubeLutLibrary.Presets.Count, looks.Distinct().Count());
    }

    [Fact]
    public void NoirContrastDrainsTheChromaAndVintageWarmWarmsWhite()
    {
        var noir = CubeLutLibrary.CreatePreset("noir-contrast", 9);
        var noirPixel = ApplyToPixel(noir, 190, 120, 60);
        int high = Math.Max(noirPixel.R, Math.Max(noirPixel.G, noirPixel.B));
        int low = Math.Min(noirPixel.R, Math.Min(noirPixel.G, noirPixel.B));
        Assert.True(high - low <= 3, $"noir should be monochrome; got {noirPixel}.");

        var vintage = CubeLutLibrary.CreatePreset("vintage-warm", 9);
        var white = ApplyToPixel(vintage, 255, 255, 255);
        Assert.True(white.R > white.B, $"warm white should lean red; got {white}.");

        var tealOrange = CubeLutLibrary.CreatePreset("teal-orange", 9);
        var shadow = ApplyToPixel(tealOrange, 12, 18, 60);
        Assert.True(shadow.B > shadow.R, $"a teal shadow should lean blue; got {shadow}.");
    }

    // --- Applying the table to RGBA buffers ---

    [Fact]
    public void AppliesToRgbaPreservesAlphaAndBlendsStrength()
    {
        var lut = CubeLutLibrary.CreatePreset("teal-orange", 9);
        var source = new byte[] { 30, 90, 210, 0, 30, 90, 210, 137 };

        var unchanged = new byte[source.Length];
        CubeLutLibrary.ApplyLutToRgba(source, unchanged, 2, 1, lut, 0.0);
        AssertSameBytes(source, unchanged);

        var graded = new byte[source.Length];
        CubeLutLibrary.ApplyLutToRgba(source, graded, 2, 1, lut, 1.0);
        Assert.Equal(0, graded[3]);
        Assert.Equal(137, graded[7]);
        // A fully transparent pixel has no coverage to grade, so its color bytes survive.
        Assert.Equal(source[0], graded[0]);
        Assert.Equal(source[1], graded[1]);
        Assert.Equal(source[2], graded[2]);
        Assert.True(graded[4] != source[4] || graded[5] != source[5] || graded[6] != source[6]);
    }

    [Fact]
    public void AppliesToRgbaSupportsAnInPlaceBuffer()
    {
        var lut = CubeLutLibrary.CreatePreset("bleach-bypass", 9);
        var source = SampleRgba(6, 4);
        var expected = new byte[source.Length];
        CubeLutLibrary.ApplyLutToRgba(source, expected, 6, 4, lut, 1.0);

        var inPlace = (byte[])source.Clone();
        CubeLutLibrary.ApplyLutToRgba(inPlace, inPlace, 6, 4, lut, 1.0);

        AssertSameBytes(expected, inPlace);
    }

    [Fact]
    public void AppliesToRgbaRejectsShortBuffersAndBadArguments()
    {
        var identity = CubeLutLibrary.CreateIdentity(3);

        Assert.Throws<ArgumentException>(() => CubeLutLibrary.ApplyLutToRgba(
            new byte[3], new byte[4], 1, 1, identity));
        Assert.Throws<ArgumentException>(() => CubeLutLibrary.ApplyLutToRgba(
            new byte[4], new byte[3], 1, 1, identity));
        Assert.Throws<ArgumentOutOfRangeException>(() => CubeLutLibrary.ApplyLutToRgba(
            new byte[4], new byte[4], 0, 1, identity));
        Assert.Throws<ArgumentOutOfRangeException>(() => CubeLutLibrary.ApplyLutToRgba(
            new byte[4], new byte[4], 1, 1, identity, double.NaN));
        Assert.Throws<ArgumentNullException>(() => CubeLutLibrary.ApplyLutToRgba(
            new byte[4], new byte[4], 1, 1, null!));
    }

    // --- The layer operation ---

    [Fact]
    public void LayerOperationRewritesPixelsAndUndoesInOneStep()
    {
        var document = Document();
        var id = PlateId(document);
        var before = document.Snapshot.Images[id];
        int layers = document.LayerCount;

        Assert.True(CubeLutLibrary.ApplyLutToLayer(document, id, CubeLutLibrary.CreatePreset("teal-orange", 9)));

        var graded = document.Snapshot.Images[id];
        Assert.NotSame(before, graded);
        Assert.True(Differing(before, graded) > 0);
        Assert.Equal(layers, document.LayerCount);
        Assert.Equal("CubeLut", document.HistoryStates.Single(state => state.IsCurrent).Operation);
        ProjectValidator.Validate(document.Snapshot.Manifest);

        Assert.True(document.CanUndo);
        Assert.True(document.Undo());
        Assert.Same(before, document.Snapshot.Images[id]);
        Assert.Equal(layers, document.LayerCount);
        ProjectValidator.Validate(document.Snapshot.Manifest);
    }

    [Fact]
    public void LayerOperationKeepsAlphaAndThePremultipliedInvariant()
    {
        var document = EditorDocument.Create(40, 20);
        var ramp = PremultipliedAlphaRamp(40, 20);
        var layer = document.ImportImage(ramp, "Alpha Plate");
        var before = document.Snapshot.Images[layer.Id];

        Assert.True(CubeLutLibrary.ApplyLutToLayer(document, layer.Id, CubeLutLibrary.CreatePreset("vintage-warm", 9)));

        var after = document.Snapshot.Images[layer.Id];
        Assert.NotSame(before, after);
        for (int y = 0; y < after.Height; y++)
        {
            for (int x = 0; x < after.Width; x++)
            {
                int at = y * after.Stride + x * 4;
                Assert.Equal(before.Pixels[at + 3], after.Pixels[at + 3]);
                Assert.True(after.Pixels[at] <= after.Pixels[at + 3], $"red exceeded alpha at ({x},{y}).");
                Assert.True(after.Pixels[at + 1] <= after.Pixels[at + 3], $"green exceeded alpha at ({x},{y}).");
                Assert.True(after.Pixels[at + 2] <= after.Pixels[at + 3], $"blue exceeded alpha at ({x},{y}).");
            }
        }
        ProjectValidator.Validate(document.Snapshot.Manifest);
    }

    [Fact]
    public void LayerOperationRefusesAnIdentityTableWithoutGrowingHistory()
    {
        var document = Document();
        var id = PlateId(document);
        var before = document.Snapshot.Images[id];
        int states = document.HistoryStates.Count;

        Assert.False(CubeLutLibrary.ApplyLutToLayer(document, id, CubeLutLibrary.CreateIdentity(9)));

        Assert.Same(before, document.Snapshot.Images[id]);
        Assert.Equal(states, document.HistoryStates.Count);
    }

    [Fact]
    public void LayerOperationRefusesLayersAndArgumentsItCannotGrade()
    {
        var document = Document();
        var id = PlateId(document);
        var before = document.Snapshot.Images[id];
        var preset = CubeLutLibrary.CreatePreset("bleach-bypass", 9);

        Assert.False(CubeLutLibrary.ApplyLutToLayer(document, Guid.NewGuid(), preset));
        Assert.False(CubeLutLibrary.CanApplyLutToLayer(document, Guid.NewGuid()));
        Assert.True(CubeLutLibrary.CanApplyLutToLayer(document, id));
        var adjustment = document.AddAdjustment(AdjustmentKind.Exposure);
        Assert.False(CubeLutLibrary.ApplyLutToLayer(document, adjustment.Id, preset));
        Assert.False(CubeLutLibrary.CanApplyLutToLayer(document, adjustment.Id));

        Assert.True(document.SetLayerLocks(id, LayerLocks.Pixels));
        Assert.False(CubeLutLibrary.ApplyLutToLayer(document, id, preset));
        Assert.False(CubeLutLibrary.CanApplyLutToLayer(document, id));
        Assert.True(document.SetLayerLocks(id, LayerLocks.None));

        Assert.True(document.SetLayerLocks(id, LayerLocks.Transparency));
        Assert.False(CubeLutLibrary.ApplyLutToLayer(document, id, preset));
        Assert.False(CubeLutLibrary.CanApplyLutToLayer(document, id));
        Assert.True(document.SetLayerLocks(id, LayerLocks.None));

        // A zero strength has nothing to publish, even for an otherwise gradable layer.
        Assert.False(CubeLutLibrary.ApplyLutToLayer(document, id, preset, 0.0));
        Assert.Same(before, document.Snapshot.Images[id]);

        Assert.Throws<ArgumentNullException>(() => CubeLutLibrary.ApplyLutToLayer(null!, id, preset));
        Assert.Throws<ArgumentNullException>(() => CubeLutLibrary.ApplyLutToLayer(document, id, null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => CubeLutLibrary.ApplyLutToLayer(document, id, preset, double.NaN));

        Assert.True(CubeLutLibrary.ApplyLutToLayer(document, id, preset));
        Assert.NotSame(before, document.Snapshot.Images[id]);
        ProjectValidator.Validate(document.Snapshot.Manifest);
    }

    // --- Helpers ---

    private static EditorDocument Document()
    {
        var document = EditorDocument.Create(48, 32);
        document.ImportImage(Gradient(48, 32), "Plate");
        return document;
    }

    private static Guid PlateId(EditorDocument document) =>
        document.Snapshot.Manifest.Layers.Single(layer => layer.Name == "Plate").Id;

    private static Surface Gradient(int width, int height)
    {
        var surface = new Surface(width, height);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int index = y * surface.Stride + x * 4;
                surface.Pixels[index] = (byte)(17 + x * 220 / Math.Max(1, width - 1));
                surface.Pixels[index + 1] = (byte)(9 + y * 240 / Math.Max(1, height - 1));
                surface.Pixels[index + 2] = (byte)(40 + (x * 7 + y * 11) % 200);
                surface.Pixels[index + 3] = 255;
            }
        }
        return surface;
    }

    private static Surface PremultipliedAlphaRamp(int width, int height)
    {
        var surface = new Surface(width, height);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int index = y * surface.Stride + x * 4;
                byte alpha = (byte)(x * 255 / Math.Max(1, width - 1));
                surface.Pixels[index] = (byte)(220 * alpha / 255);
                surface.Pixels[index + 1] = (byte)(90 * alpha / 255);
                surface.Pixels[index + 2] = (byte)(160 * alpha / 255);
                surface.Pixels[index + 3] = alpha;
            }
        }
        return surface;
    }

    private static byte[] SampleRgba(int width, int height)
    {
        var bytes = new byte[width * height * 4];
        for (int pixel = 0; pixel < width * height; pixel++)
        {
            int at = pixel * 4;
            bytes[at] = (byte)((pixel * 37) % 256);
            bytes[at + 1] = (byte)((pixel * 59 + 11) % 256);
            bytes[at + 2] = (byte)((pixel * 83 + 23) % 256);
            bytes[at + 3] = (byte)((pixel * 29) % 256);
        }
        return bytes;
    }

    private static (byte R, byte G, byte B) ApplyToPixel(CubeLut3D lut, byte red, byte green, byte blue)
    {
        var source = new byte[] { red, green, blue, 255 };
        var destination = new byte[4];
        CubeLutLibrary.ApplyLutToRgba(source, destination, 1, 1, lut, 1.0);
        return (destination[0], destination[1], destination[2]);
    }

    private static int Differing(Surface left, Surface right)
    {
        int count = 0;
        for (int y = 0; y < left.Height; y++)
        {
            for (int x = 0; x < left.Width; x++)
            {
                int leftIndex = y * left.Stride + x * 4;
                int rightIndex = y * right.Stride + x * 4;
                if (left.Pixels[leftIndex] != right.Pixels[rightIndex]
                    || left.Pixels[leftIndex + 1] != right.Pixels[rightIndex + 1]
                    || left.Pixels[leftIndex + 2] != right.Pixels[rightIndex + 2]) count++;
            }
        }
        return count;
    }

    private static void AssertClose(double expected, double actual, double tolerance = 1e-9) =>
        Assert.True(Math.Abs(expected - actual) <= tolerance, $"expected {expected}, got {actual}");

    private static void AssertSameBytes(ReadOnlySpan<byte> expected, ReadOnlySpan<byte> actual)
    {
        Assert.Equal(expected.Length, actual.Length);
        for (int index = 0; index < expected.Length; index++)
            Assert.True(expected[index] == actual[index],
                $"byte {index}: expected {expected[index]}, got {actual[index]}.");
    }

    private static void AssertColor((double R, double G, double B) expected, (double R, double G, double B) actual)
    {
        AssertClose(expected.R, actual.R);
        AssertClose(expected.G, actual.G);
        AssertClose(expected.B, actual.B);
    }
}
}
