using Compositor.Core;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// Coverage for <see cref="ChromaKeyAndDespillLibrary"/>: a pure green screen is cut to nothing, a blue screen
/// follows the key color it was given rather than the one it was not, an unevenly lit cyclorama keys out in one
/// piece, red, skin, white, gray and black subjects come back byte-identical, and a screen-to-skin ramp feathers
/// monotonically with its spill suppressed. The despill knob is covered on its own: a green-lit subject keeps
/// full coverage while its green channel drops, and a strength of zero leaves the color exactly where it was.
/// <para>
/// The layer path is covered the way the other in-place libraries are: one key publishes exactly one Undo, which
/// puts the previous asset back and leaves a manifest <see cref="ProjectValidator.Validate"/> accepts; a layer
/// holding nothing of the key's hue publishes nothing; and a neutral key, a folder, an adjustment row, a locked
/// layer, an unknown id and a short buffer are refused without touching the document.
/// </para>
/// </summary>
public sealed class ChromaKeyAndDespillLibraryTests
{
    private const int Width = 8;
    private const int Height = 4;

    /// <summary>The cyclorama, as an opaque byte triple.</summary>
    private static readonly (byte Red, byte Green, byte Blue) Screen = (0, 255, 0);

    /// <summary>A blue cyclorama for the blue preset.</summary>
    private static readonly (byte Red, byte Green, byte Blue) BlueScreenPlate = (0, 0, 255);

    /// <summary>A red wardrobe, the tone a green key must never touch.</summary>
    private static readonly (byte Red, byte Green, byte Blue) RedSubject = (220, 30, 30);

    /// <summary>Skin, the tone a green screen most often bleeds into.</summary>
    private static readonly (byte Red, byte Green, byte Blue) SkinSubject = (224, 172, 138);

    /// <summary>A white shirt: neutral, so its chroma distance from any key is exactly one.</summary>
    private static readonly (byte Red, byte Green, byte Blue) WhiteSubject = (250, 250, 250);

    /// <summary>A magenta cyclorama, for the custom-key case.</summary>
    private static readonly (byte Red, byte Green, byte Blue) MagentaScreen = (255, 0, 255);

    // --- Pixel helpers ---

    /// <summary>One opaque pixel written straight: at alpha 255 premultiplied and straight are the same bytes.</summary>
    private static void Write(byte[] rgba, int index, (byte Red, byte Green, byte Blue) color)
    {
        int at = index * 4;
        rgba[at] = color.Red;
        rgba[at + 1] = color.Green;
        rgba[at + 2] = color.Blue;
        rgba[at + 3] = 255;
    }

    /// <summary>A tightly packed RGBA8 picture of one opaque color.</summary>
    private static byte[] Solid(int width, int height, (byte Red, byte Green, byte Blue) color)
    {
        var rgba = new byte[width * height * 4];
        for (int index = 0; index < width * height; index++) Write(rgba, index, color);
        return rgba;
    }

    /// <summary>A surface of one opaque color, the way a layer's pixels are stored.</summary>
    private static Surface SolidSurface(int width, int height, (byte Red, byte Green, byte Blue) color)
    {
        var surface = new Surface(width, height);
        for (int index = 0; index < width * height; index++) Write(surface.Pixels, index, color);
        return surface;
    }

    /// <summary>A straight channel recovered from a premultiplied byte; no coverage has no color.</summary>
    private static int Straight(byte channel, int alpha) =>
        alpha == 0 ? 0 : (int)Math.Round(channel * 255.0 / alpha, MidpointRounding.AwayFromZero);

    /// <summary>The color <paramref name="amount"/> of the way from <paramref name="from"/> to <paramref name="to"/>.</summary>
    private static (byte Red, byte Green, byte Blue) Blend(
        (byte Red, byte Green, byte Blue) from, (byte Red, byte Green, byte Blue) to, double amount) =>
        ((byte)Math.Round(from.Red + (to.Red - from.Red) * amount, MidpointRounding.AwayFromZero),
         (byte)Math.Round(from.Green + (to.Green - from.Green) * amount, MidpointRounding.AwayFromZero),
         (byte)Math.Round(from.Blue + (to.Blue - from.Blue) * amount, MidpointRounding.AwayFromZero));

    /// <summary>Runs the key over one buffer and hands back both the result and the statistics.</summary>
    private static (byte[] Dest, ChromaKeyStats Stats) Key(
        byte[] source, int width, int height, ChromaKeyOptions options)
    {
        var dest = new byte[source.Length];
        var stats = ChromaKeyAndDespillLibrary.ApplyChromaKeyRgba(source, dest, width, height, options);
        return (dest, stats);
    }

    // --- Pure screen ---

    [Fact]
    public void APureGreenScreenIsKeyedToNothing()
    {
        var source = Solid(Width, Height, Screen);

        var (dest, stats) = Key(source, Width, Height, ChromaKeyOptions.GreenScreen());

        Assert.All(dest, value => Assert.Equal(0, value));
        Assert.Equal(Width * Height, stats.KeyedTransparentPixels);
        Assert.Equal(0, stats.EdgeFeatherPixels);
        Assert.Equal(0, stats.OpaquePixels);
        Assert.Equal(Width * Height, stats.TotalPixels);
        Assert.Equal(1.0, stats.KeyedShare);
    }

    [Fact]
    public void TheKeyColorDecidesWhichScreenIsCut()
    {
        var source = Solid(Width, Height, BlueScreenPlate);

        var (blueDest, blueStats) = Key(source, Width, Height, ChromaKeyOptions.BlueScreen());
        Assert.All(blueDest, value => Assert.Equal(0, value));
        Assert.Equal(Width * Height, blueStats.KeyedTransparentPixels);

        // The same plate under the green preset is a subject: a key only cuts the screen it was aimed at.
        var (greenDest, greenStats) = Key(source, Width, Height, ChromaKeyOptions.GreenScreen());
        Assert.Equal(Width * Height, greenStats.OpaquePixels);
        Assert.Equal(source, greenDest);
    }

    [Fact]
    public void AnUnevenlyLitScreenIsKeyedInOnePiece()
    {
        // The same cyclorama falling off toward the corner: 100%, 78%, 59% and 39% of its exposure.
        byte[] exposures = [255, 199, 150, 100];
        var source = new byte[Width * Height * 4];
        for (int index = 0; index < Width * Height; index++)
            Write(source, index, (0, exposures[index % exposures.Length], 0));

        var (dest, stats) = Key(source, Width, Height, ChromaKeyOptions.GreenScreen());

        Assert.Equal(Width * Height, stats.KeyedTransparentPixels);
        Assert.Equal(0, stats.EdgeFeatherPixels);
        Assert.Equal(0, stats.OpaquePixels);
        Assert.All(dest, value => Assert.Equal(0, value));
    }

    // --- Subject ---

    [Fact]
    public void WarmNeutralAndDarkSubjectsKeepTheirPixels()
    {
        (byte Red, byte Green, byte Blue)[] subjects =
            [RedSubject, SkinSubject, WhiteSubject, (128, 128, 128), (10, 10, 10)];
        var source = new byte[Width * Height * 4];
        for (int index = 0; index < Width * Height; index++) Write(source, index, subjects[index % subjects.Length]);

        var (dest, stats) = Key(source, Width, Height, ChromaKeyOptions.GreenScreen());

        Assert.Equal(0, stats.KeyedTransparentPixels);
        Assert.Equal(0, stats.EdgeFeatherPixels);
        Assert.Equal(Width * Height, stats.OpaquePixels);
        // Not one byte moved: nothing of the key's hue to cut and nothing of its hue to suppress.
        Assert.Equal(source, dest);
    }

    [Fact]
    public void AKeyedPixelKeepsTheCoverageItArrivedWith()
    {
        // A half-covered red subject: premultiplied 220/30/30 at alpha 128 is 110/15/15.
        var source = new byte[8];
        source[0] = 110;
        source[1] = 15;
        source[2] = 15;
        source[3] = 128;
        source[6] = 128;
        source[7] = 128; // a fully covered gray pixel beside it

        var (dest, stats) = Key(source, 2, 1, ChromaKeyOptions.GreenScreen());

        Assert.Equal(2, stats.OpaquePixels);
        Assert.Equal(0, stats.EdgeFeatherPixels);
        Assert.Equal(0, stats.KeyedTransparentPixels);
        // The unpremultiply/premultiply round trip is exact, so coverage survives the key untouched.
        Assert.Equal(source[3], dest[3]);
        Assert.Equal(source[0], dest[0]);
        Assert.Equal(source[1], dest[1]);
        Assert.Equal(source[2], dest[2]);
    }

    [Fact]
    public void AnAlreadyTransparentPixelStaysTransparent()
    {
        var source = new byte[4];

        var (dest, stats) = Key(source, 1, 1, ChromaKeyOptions.GreenScreen());

        Assert.All(dest, value => Assert.Equal(0, value));
        Assert.Equal(1, stats.KeyedTransparentPixels);
        Assert.Equal(0, stats.OpaquePixels);
    }

    // --- Feather ---

    [Fact]
    public void TheFeatheredEdgeRampsFromTheScreenToTheSubjectAndLosesItsSpill()
    {
        const int columns = 17;
        var source = new byte[columns * 4];
        for (int column = 0; column < columns; column++)
            Write(source, column, Blend(Screen, SkinSubject, column / 16.0));

        var (dest, stats) = Key(source, columns, 1, ChromaKeyOptions.GreenScreen());

        int[] alphas = [.. Enumerable.Range(0, columns).Select(column => (int)dest[column * 4 + 3])];
        Assert.Equal(0, alphas[0]);
        Assert.Equal(255, alphas[^1]);
        Assert.Contains(alphas, alpha => alpha is > 0 and < 255);
        Assert.True(stats.EdgeFeatherPixels > 0);
        Assert.Equal(columns, stats.TotalPixels);
        // Every column is at least as opaque as the one nearer the screen, so the edge never reverses.
        for (int column = 1; column < columns; column++)
            Assert.True(alphas[column] >= alphas[column - 1],
                $"alpha fell from {alphas[column - 1]} to {alphas[column]} at column {column}");

        for (int column = 0; column < columns; column++)
        {
            int at = column * 4, alpha = alphas[column];
            // The premultiplication promise: no channel is ever brighter than the coverage it carries.
            Assert.True(dest[at] <= alpha && dest[at + 1] <= alpha && dest[at + 2] <= alpha);
            if (alpha is 0 or 255) continue;
            // Despill runs on the feathered edge too: what is left of it is skin, not a green rim.
            Assert.True(Straight(dest[at + 1], alpha) < source[at + 1],
                $"column {column} kept its green: {Straight(dest[at + 1], alpha)} of {source[at + 1]}");
        }
    }

    // --- Despill ---

    [Fact]
    public void DespillPullsTheGreenChannelDownWithoutCuttingTheSubject()
    {
        var source = new byte[4];
        Write(source, 0, (150, 190, 120));

        var (dest, stats) = Key(source, 1, 1, ChromaKeyOptions.GreenScreen());

        Assert.Equal(1, stats.OpaquePixels);
        Assert.Equal(255, dest[3]);
        int red = Straight(dest[0], 255), green = Straight(dest[1], 255), blue = Straight(dest[2], 255);
        // The green bounce goes: the 40 code values it sat above the red beside it are pulled down to it, and
        // the two channels that were not carrying the cast are left exactly where they were.
        Assert.Equal(150, green);
        Assert.Equal(150, red);
        Assert.Equal(120, blue);
        Assert.True(green <= Math.Max(red, blue), "no channel of the key's hue may stay brighter than its neighbors");
    }

    [Fact]
    public void TealOliveAndBlueSubjectsAreNotDespilledAway()
    {
        // A teal prop, an olive jacket and a blue coat: green can be bright in all three, but it never sits above
        // both of the other channels, so there is no spill for the rule to find and every byte survives.
        (byte Red, byte Green, byte Blue)[] wardrobe = [(0, 128, 128), (128, 128, 0), (60, 120, 200)];
        var source = new byte[wardrobe.Length * 4];
        for (int index = 0; index < wardrobe.Length; index++) Write(source, index, wardrobe[index]);

        var (dest, stats) = Key(source, wardrobe.Length, 1, ChromaKeyOptions.GreenScreen());

        Assert.Equal(wardrobe.Length, stats.OpaquePixels);
        Assert.Equal(source, dest);
    }

    [Fact]
    public void ADespillStrengthOfZeroLeavesTheColorExactlyAlone()
    {
        var source = new byte[4];
        Write(source, 0, (150, 190, 120));

        var (dest, stats) = Key(source, 1, 1, ChromaKeyOptions.GreenScreen() with { DespillStrength = 0 });

        Assert.Equal(1, stats.OpaquePixels);
        Assert.Equal(source, dest);
    }

    // --- Custom key colors and presets ---

    [Fact]
    public void ACustomKeyColorCutsItsOwnHue()
    {
        var source = new byte[Width * Height * 4];
        for (int index = 0; index < Width * Height; index++)
            Write(source, index, index % 2 == 0 ? MagentaScreen : WhiteSubject);

        var (dest, stats) = Key(source, Width, Height, new ChromaKeyOptions { KeyColor = new ColorRgba(1, 0, 1) });

        Assert.Equal(Width * Height / 2, stats.KeyedTransparentPixels);
        Assert.Equal(Width * Height / 2, stats.OpaquePixels);
        Assert.Equal(0, stats.EdgeFeatherPixels);
        for (int index = 0; index < Width * Height; index++)
        {
            int at = index * 4;
            Assert.Equal(index % 2 == 0 ? 0 : 255, dest[at + 3]);
        }
    }

    [Fact]
    public void ThePresetsCarryTheScreenColorAndTheDocumentedTuning()
    {
        var green = ChromaKeyOptions.GreenScreen();
        Assert.Equal(ChromaKeyAndDespillLibrary.GreenKeyColor, green.KeyColor);
        Assert.Equal(ChromaKeyAndDespillLibrary.DefaultSimilarity, green.Similarity);
        Assert.Equal(ChromaKeyAndDespillLibrary.DefaultSmoothness, green.Smoothness);
        Assert.Equal(ChromaKeyAndDespillLibrary.DefaultDespillStrength, green.DespillStrength);

        var blue = ChromaKeyOptions.BlueScreen();
        Assert.Equal(ChromaKeyAndDespillLibrary.BlueKeyColor, blue.KeyColor);
        // The matte is measured in the key's own chrominance, so one set of dials serves both screens.
        Assert.Equal(green.Similarity, blue.Similarity);
        Assert.Equal(green.Smoothness, blue.Smoothness);
        Assert.Equal(green.DespillStrength, blue.DespillStrength);

        Assert.Equal(green.KeyColor, new ChromaKeyOptions().KeyColor);
        Assert.InRange(green.Similarity, ChromaKeyAndDespillLibrary.MinSimilarity, ChromaKeyAndDespillLibrary.MaxSimilarity);
        Assert.InRange(green.Smoothness, ChromaKeyAndDespillLibrary.MinSmoothness, ChromaKeyAndDespillLibrary.MaxSmoothness);
        Assert.InRange(green.DespillStrength,
            ChromaKeyAndDespillLibrary.MinDespillStrength, ChromaKeyAndDespillLibrary.MaxDespillStrength);
    }

    [Fact]
    public void TheKeyCanRunInPlaceOnOneBuffer()
    {
        var buffer = Solid(Width, Height, Screen);

        var stats = ChromaKeyAndDespillLibrary.ApplyChromaKeyRgba(
            buffer, buffer.AsSpan(), Width, Height, ChromaKeyOptions.GreenScreen());

        Assert.Equal(Width * Height, stats.KeyedTransparentPixels);
        Assert.All(buffer, value => Assert.Equal(0, value));
    }

    // --- Layer integration ---

    /// <summary>A screen plate: the left half is the cyclorama, the right half a red subject.</summary>
    private static Surface ScreenPlate(int width, int height)
    {
        var plate = new Surface(width, height);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                var color = x < width / 2 ? Screen : RedSubject;
                int at = y * plate.Stride + x * 4;
                plate.Pixels[at] = color.Red;
                plate.Pixels[at + 1] = color.Green;
                plate.Pixels[at + 2] = color.Blue;
                plate.Pixels[at + 3] = 255;
            }
        }
        return plate;
    }

    [Fact]
    public void OneUndoPutsTheKeyedAssetBack()
    {
        var doc = EditorDocument.Create(64, 48);
        var layer = doc.ImportImage(ScreenPlate(64, 48), "ScreenPlate");
        var before = doc.Snapshot.Images[layer.Id];
        var beforeBytes = (byte[])before.Pixels.Clone();
        int layers = doc.Snapshot.Manifest.Layers.Count;

        var result = ChromaKeyAndDespillLibrary.ApplyChromaKeyToLayer(doc, layer.Id, ChromaKeyOptions.GreenScreen());

        Assert.NotNull(result);
        Assert.True(result!.Changed);
        Assert.Equal(layer.Id, result.LayerId);
        Assert.Equal(64, result.Width);
        Assert.Equal(48, result.Height);
        Assert.Equal(32 * 48, result.Stats.KeyedTransparentPixels);
        Assert.Equal(32 * 48, result.Stats.OpaquePixels);
        Assert.Equal(0, result.Stats.EdgeFeatherPixels);

        var keyed = doc.Snapshot.Images[layer.Id];
        Assert.NotSame(before, keyed);
        Assert.Equal(0, keyed.Pixels[3]); // top-left: the screen
        int subject = 10 * keyed.Stride + 40 * 4;
        Assert.Equal(255, keyed.Pixels[subject + 3]); // a subject pixel keeps its coverage
        Assert.Equal(RedSubject.Red, keyed.Pixels[subject]);
        Assert.Equal(RedSubject.Green, keyed.Pixels[subject + 1]);
        Assert.Equal(RedSubject.Blue, keyed.Pixels[subject + 2]);
        // One published step, labelled for what it did.
        Assert.Equal("ChromaKey", doc.HistoryStates.Single(state => state.IsCurrent).Operation);
        ProjectValidator.Validate(doc.Snapshot.Manifest);

        Assert.True(doc.CanUndo);
        Assert.True(doc.Undo());
        Assert.Equal(layers, doc.Snapshot.Manifest.Layers.Count);
        Assert.Same(before, doc.Snapshot.Images[layer.Id]);
        Assert.Equal(beforeBytes, doc.Snapshot.Images[layer.Id].Pixels);
        Assert.Equal("ImportImage", doc.HistoryStates.Single(state => state.IsCurrent).Operation);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    [Fact]
    public void AKeyOnASubjectWithNothingToCutPublishesNothing()
    {
        var doc = EditorDocument.Create(32, 24);
        var layer = doc.ImportImage(SolidSurface(32, 24, RedSubject), "RedPlate");
        var before = doc.Snapshot.Images[layer.Id];
        int states = doc.HistoryStates.Count;

        var result = ChromaKeyAndDespillLibrary.ApplyChromaKeyToLayer(doc, layer.Id, ChromaKeyOptions.GreenScreen());

        Assert.NotNull(result);
        Assert.False(result!.Changed);
        Assert.Equal(32 * 24, result.Stats.OpaquePixels);
        Assert.Same(before, doc.Snapshot.Images[layer.Id]);
        Assert.Equal(states, doc.HistoryStates.Count);
        Assert.Equal("ImportImage", doc.HistoryStates.Single(state => state.IsCurrent).Operation);
    }

    [Fact]
    public void RefusalsLeaveTheDocumentAlone()
    {
        var doc = EditorDocument.Create(16, 16);
        var layer = doc.ImportImage(ScreenPlate(16, 16), "ScreenPlate");
        var before = doc.Snapshot.Images[layer.Id];
        var adjustment = doc.AddAdjustment(AdjustmentKind.Bloom);

        Assert.Null(ChromaKeyAndDespillLibrary.ApplyChromaKeyToLayer(doc, Guid.NewGuid(), ChromaKeyOptions.GreenScreen()));
        Assert.Null(ChromaKeyAndDespillLibrary.ApplyChromaKeyToLayer(doc, adjustment.Id, ChromaKeyOptions.GreenScreen()));

        doc.SetLayerLocks(layer.Id, LayerLocks.Pixels);
        Assert.Null(ChromaKeyAndDespillLibrary.ApplyChromaKeyToLayer(doc, layer.Id, ChromaKeyOptions.GreenScreen()));
        doc.SetLayerLocks(layer.Id, LayerLocks.None);

        // A key needs a chrominance to cut: neutral gray is refused before any pixel is read.
        Assert.Throws<ArgumentException>(() => ChromaKeyAndDespillLibrary.ApplyChromaKeyToLayer(
            doc, layer.Id, new ChromaKeyOptions { KeyColor = new ColorRgba(0.5, 0.5, 0.5) }));

        Assert.Same(before, doc.Snapshot.Images[layer.Id]);
        Assert.Equal((byte[])before.Pixels.Clone(), doc.Snapshot.Images[layer.Id].Pixels);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    [Fact]
    public void IllegalArgumentsAreRefusedWithTheFieldThatIsWrong()
    {
        var source = Solid(2, 2, Screen);
        var dest = new byte[source.Length];
        var options = ChromaKeyOptions.GreenScreen();

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ChromaKeyAndDespillLibrary.ApplyChromaKeyRgba(source, dest, 0, 2, options));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ChromaKeyAndDespillLibrary.ApplyChromaKeyRgba(source, dest, 2, 0, options));
        Assert.Throws<ArgumentException>(() =>
            ChromaKeyAndDespillLibrary.ApplyChromaKeyRgba(source.AsSpan(1), dest, 2, 2, options));
        Assert.Throws<ArgumentException>(() =>
            ChromaKeyAndDespillLibrary.ApplyChromaKeyRgba(source, dest.AsSpan(1), 2, 2, options));
        Assert.Throws<ArgumentOutOfRangeException>(() => ChromaKeyAndDespillLibrary.ApplyChromaKeyRgba(
            source, dest, 2, 2, options with { Similarity = 1.5 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => ChromaKeyAndDespillLibrary.ApplyChromaKeyRgba(
            source, dest, 2, 2, options with { Smoothness = double.NaN }));
        Assert.Throws<ArgumentOutOfRangeException>(() => ChromaKeyAndDespillLibrary.ApplyChromaKeyRgba(
            source, dest, 2, 2, options with { DespillStrength = -0.01 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => ChromaKeyAndDespillLibrary.ApplyChromaKeyRgba(
            source, dest, 2, 2, new ChromaKeyOptions { KeyColor = new ColorRgba(double.PositiveInfinity, 0, 0) }));

        // A hard edge (no feather at all) is legal, and a tolerance of zero still cuts the exact screen color.
        var (hardDest, hardStats) = Key(source, 2, 2, options with { Similarity = 0, Smoothness = 0 });
        Assert.Equal(4, hardStats.KeyedTransparentPixels);
        Assert.All(hardDest, value => Assert.Equal(0, value));
    }
}
