using Compositor.Core;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// Coverage for <see cref="ColorMatchTransferLibrary"/>: a flat plate reports its own color and no spread,
/// fully transparent pixels are left out of the statistics, a cool plate matched to a warm reference moves
/// its means toward the reference by the strength that was asked for, a full-strength match reproduces the
/// reference's means and luma contrast, strength 0 writes the target back byte for byte, and the alpha
/// channel survives every transfer untouched.
/// <para>
/// The layer path is covered the way the other in-place libraries are: one match publishes exactly one Undo,
/// which puts the previous asset back and leaves a manifest <see cref="ProjectValidator.Validate"/> accepts;
/// a self-match and a zero strength publish nothing at all; a soft-edged layer keeps its coverage and stays
/// premultiplied; and unknown ids, an adjustment row, a locked layer, an unsupported side and a strength
/// outside 0–1 are refused without touching the document.
/// </para>
/// </summary>
public sealed class ColorMatchTransferLibraryTests
{
    private const int Width = 16;
    private const int Height = 12;

    /// <summary>Where the cool, blue-leaning plate that is about to be graded starts and ends.</summary>
    private static (int Red, int Green, int Blue) CoolFrom => (30, 60, 140);

    /// <summary>Where the cool plate's ramp ends.</summary>
    private static (int Red, int Green, int Blue) CoolTo => (80, 120, 210);

    /// <summary>Where the warm, amber plate carrying the look starts and ends.</summary>
    private static (int Red, int Green, int Blue) WarmFrom => (170, 105, 45);

    /// <summary>Where the warm plate's ramp ends.</summary>
    private static (int Red, int Green, int Blue) WarmTo => (215, 150, 85);

    // --- Pixel helpers ---

    /// <summary>One straight RGBA pixel at the byte values a test asserts about.</summary>
    private static void Write(byte[] rgba, int index, (byte Red, byte Green, byte Blue) color, byte alpha = 255)
    {
        int at = index * 4;
        rgba[at] = color.Red;
        rgba[at + 1] = color.Green;
        rgba[at + 2] = color.Blue;
        rgba[at + 3] = alpha;
    }

    /// <summary>A tightly packed straight RGBA8 picture of one flat color.</summary>
    private static byte[] Solid(int width, int height, (byte Red, byte Green, byte Blue) color, byte alpha = 255)
    {
        var rgba = new byte[width * height * 4];
        for (int index = 0; index < width * height; index++) Write(rgba, index, color, alpha);
        return rgba;
    }

    /// <summary>A straight RGBA8 plate ramped from one color to another down the frame.</summary>
    private static byte[] Ramp(int width, int height,
        (int Red, int Green, int Blue) from, (int Red, int Green, int Blue) to)
    {
        var rgba = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        {
            double amount = height == 1 ? 0 : y / (double)(height - 1);
            var color = (Channel(from.Red, to.Red, amount), Channel(from.Green, to.Green, amount),
                Channel(from.Blue, to.Blue, amount));
            for (int x = 0; x < width; x++) Write(rgba, y * width + x, color);
        }
        return rgba;
    }

    /// <summary>One straight channel along a ramp, rounded to the byte it is stored as.</summary>
    private static byte Channel(int from, int to, double amount) =>
        (byte)Math.Clamp((int)Math.Round(from + (to - from) * amount, MidpointRounding.AwayFromZero), 0, 255);

    /// <summary>Runs the transfer over two buffers and hands back both the written bytes and the result.</summary>
    private static (byte[] Dest, ColorMatchTransferResult Result) Match(
        byte[] target, byte[] reference, int width, int height, int refWidth, int refHeight,
        double strength = ColorMatchTransferLibrary.DefaultStrength)
    {
        var dest = new byte[target.Length];
        var result = ColorMatchTransferLibrary.TransferColorRgba(
            target, reference, dest, width, height, refWidth, refHeight, strength);
        return (dest, result);
    }

    /// <summary>
    /// A measured value where the math says it should be. The tolerance is the one 8-bit rounding can spend:
    /// every written channel is rounded to its own byte, so a mean can land a fraction of a code unit off.
    /// </summary>
    private static void AssertNear(double expected, double actual, double tolerance, string what) =>
        Assert.True(Math.Abs(expected - actual) <= tolerance,
            $"{what} was expected near {expected:0.####} (±{tolerance:0.####}) but measured {actual:0.####}.");

    // --- Statistics ---

    [Fact]
    public void AFlatPlateReportsItsOwnColorAndNoSpread()
    {
        var stats = ColorMatchTransferLibrary.ComputeStats(Solid(Width, Height, (40, 120, 200)), Width, Height);

        Assert.Equal(Width * Height, stats.PixelCount);
        Assert.Equal(Width, stats.Width);
        Assert.Equal(Height, stats.Height);
        Assert.True(stats.HasVisiblePixels);
        Assert.Equal(40.0, stats.RedMean, 6);
        Assert.Equal(120.0, stats.GreenMean, 6);
        Assert.Equal(200.0, stats.BlueMean, 6);
        AssertNear(0.299 * 40 + 0.587 * 120 + 0.114 * 200, stats.LumaMean, 1e-6, "Mean luma");
        // Cb and Cr carry the conventional 128 offset, so a plate has its own chroma, not a zero one.
        AssertNear(128 - 0.168736 * 40 - 0.331264 * 120 + 0.5 * 200, stats.ChromaBlueMean, 1e-6, "Mean Cb");
        AssertNear(128 + 0.5 * 40 - 0.418688 * 120 - 0.081312 * 200, stats.ChromaRedMean, 1e-6, "Mean Cr");
        Assert.Equal(0.0, stats.RedStandardDeviation, 6);
        Assert.Equal(0.0, stats.GreenStandardDeviation, 6);
        Assert.Equal(0.0, stats.BlueStandardDeviation, 6);
        Assert.Equal(0.0, stats.LumaStandardDeviation, 6);
        Assert.Equal(0.0, stats.ChromaBlueStandardDeviation, 6);
        Assert.Equal(0.0, stats.ChromaRedStandardDeviation, 6);
    }

    [Fact]
    public void AFullyTransparentPixelIsNotPartOfThePicture()
    {
        var rgba = new byte[4 * 4];
        Write(rgba, 0, (200, 100, 50));
        Write(rgba, 1, (200, 100, 50));
        // The last two pixels keep alpha 0 and no color: an empty corner of a render.

        var stats = ColorMatchTransferLibrary.ComputeStats(rgba, 2, 2);

        Assert.Equal(2, stats.PixelCount);
        Assert.Equal(200.0, stats.RedMean, 6);
        Assert.Equal(100.0, stats.GreenMean, 6);
        Assert.Equal(50.0, stats.BlueMean, 6);
        Assert.Equal(0.0, stats.RedStandardDeviation, 6);
    }

    [Fact]
    public void APictureWithNoVisiblePixelReportsAnEmptyDistribution()
    {
        var stats = ColorMatchTransferLibrary.ComputeStats(new byte[4 * 4], 2, 2);

        Assert.False(stats.HasVisiblePixels);
        Assert.Equal(0, stats.PixelCount);
        Assert.Equal(2, stats.Width);
        Assert.Equal(2, stats.Height);
        Assert.Equal(0.0, stats.RedMean, 6);
        Assert.Equal(0.0, stats.LumaMean, 6);
        Assert.Equal(0.0, stats.LumaStandardDeviation, 6);
    }

    [Fact]
    public void TheStatisticsOfARampAreItsMidpointAndItsSpread()
    {
        var stats = ColorMatchTransferLibrary.ComputeStats(Ramp(8, 5, CoolFrom, CoolTo), 8, 5);

        Assert.Equal(40, stats.PixelCount);
        // The ramp is symmetric, so its mean is the midpoint of its two ends up to the rounding of the ramp.
        AssertNear((CoolFrom.Red + CoolTo.Red) / 2.0, stats.RedMean, 1, "Mean red");
        AssertNear((CoolFrom.Blue + CoolTo.Blue) / 2.0, stats.BlueMean, 1, "Mean blue");
        Assert.True(stats.RedStandardDeviation > 10, "A ramp has spread, not a single tone.");
        Assert.True(stats.LumaStandardDeviation > 10);
    }

    // --- Transfer ---

    [Fact]
    public void ACoolPlateTakesTheWarmReferenceMeansByTheStrength()
    {
        var target = Ramp(Width, Height, CoolFrom, CoolTo);
        var reference = Ramp(Width, Height, WarmFrom, WarmTo);
        var targetBefore = (byte[])target.Clone();
        var referenceBefore = (byte[])reference.Clone();

        var (dest, result) = Match(target, reference, Width, Height, Width, Height);

        // The two plates really are far apart, or the rest of the assertions would say nothing.
        Assert.True(result.Reference.RedMean - result.Target.RedMean > 100);
        Assert.True(result.Target.BlueMean - result.Reference.BlueMean > 80);

        // Every channel lands the strength of the way from the target's mean toward the reference's.
        double strength = result.Strength;
        Assert.Equal(ColorMatchTransferLibrary.DefaultStrength, strength);
        AssertNear(result.Target.RedMean + (result.Reference.RedMean - result.Target.RedMean) * strength,
            result.Matched.RedMean, 1, "Matched mean red");
        AssertNear(result.Target.GreenMean + (result.Reference.GreenMean - result.Target.GreenMean) * strength,
            result.Matched.GreenMean, 1, "Matched mean green");
        AssertNear(result.Target.BlueMean + (result.Reference.BlueMean - result.Target.BlueMean) * strength,
            result.Matched.BlueMean, 1, "Matched mean blue");
        AssertNear(result.Target.LumaMean + (result.Reference.LumaMean - result.Target.LumaMean) * strength,
            result.Matched.LumaMean, 1, "Matched mean luma");

        // The graded plate is warmer than it was: more red, much less blue, and close to the reference.
        Assert.True(result.Matched.RedMean > result.Target.RedMean);
        Assert.True(result.Matched.BlueMean < result.Target.BlueMean);
        Assert.True(Math.Abs(result.Matched.RedMean - result.Reference.RedMean)
            < Math.Abs(result.Target.RedMean - result.Reference.RedMean) * 0.25);
        Assert.True(Math.Abs(result.Matched.BlueMean - result.Reference.BlueMean)
            < Math.Abs(result.Target.BlueMean - result.Reference.BlueMean) * 0.25);

        // Neither source plate was touched, and the picture really was written.
        Assert.Equal(targetBefore, target);
        Assert.Equal(referenceBefore, reference);
        Assert.NotEqual(target, dest);
    }

    [Fact]
    public void AFullStrengthMatchReproducesTheReferenceMeansAndLumaContrast()
    {
        var target = Ramp(Width, Height, CoolFrom, CoolTo);
        var reference = Ramp(Width, Height, WarmFrom, WarmTo);

        var (_, result) = Match(target, reference, Width, Height, Width, Height, strength: 1);

        AssertNear(result.Reference.RedMean, result.Matched.RedMean, 1, "Matched mean red");
        AssertNear(result.Reference.GreenMean, result.Matched.GreenMean, 1, "Matched mean green");
        AssertNear(result.Reference.BlueMean, result.Matched.BlueMean, 1, "Matched mean blue");
        AssertNear(result.Reference.LumaMean, result.Matched.LumaMean, 1, "Matched mean luma");
        AssertNear(result.Reference.ChromaBlueMean, result.Matched.ChromaBlueMean, 1, "Matched mean Cb");
        AssertNear(result.Reference.ChromaRedMean, result.Matched.ChromaRedMean, 1, "Matched mean Cr");
        // Contrast comes along with the mean: the reference's luma spread is what the plate now has.
        AssertNear(result.Reference.LumaStandardDeviation, result.Matched.LumaStandardDeviation, 1,
            "Matched luma deviation");
    }

    [Fact]
    public void AStrengthOfZeroWritesTheTargetBackByteForByte()
    {
        var target = Ramp(Width, Height, CoolFrom, CoolTo);
        var reference = Ramp(Width, Height, WarmFrom, WarmTo);

        var (dest, result) = Match(target, reference, Width, Height, Width, Height, strength: 0);

        Assert.Equal(target, dest);
        Assert.Equal(result.Target.RedMean, result.Matched.RedMean, 9);
        Assert.Equal(result.Target.BlueMean, result.Matched.BlueMean, 9);
        Assert.Equal(result.Target.LumaMean, result.Matched.LumaMean, 9);
        Assert.Equal(result.Target.LumaStandardDeviation, result.Matched.LumaStandardDeviation, 9);
    }

    [Fact]
    public void TheWrittenStatisticsDescribeTheWrittenBytes()
    {
        var target = Ramp(Width, Height, CoolFrom, CoolTo);
        var reference = Ramp(Width, Height, WarmFrom, WarmTo);

        var (dest, result) = Match(target, reference, Width, Height, Width, Height);

        var measured = ColorMatchTransferLibrary.ComputeStats(dest, Width, Height);
        Assert.Equal(measured.PixelCount, result.Matched.PixelCount);
        Assert.Equal(measured.RedMean, result.Matched.RedMean, 9);
        Assert.Equal(measured.GreenMean, result.Matched.GreenMean, 9);
        Assert.Equal(measured.BlueMean, result.Matched.BlueMean, 9);
        Assert.Equal(measured.LumaMean, result.Matched.LumaMean, 9);
        Assert.Equal(measured.ChromaBlueMean, result.Matched.ChromaBlueMean, 9);
        Assert.Equal(measured.ChromaRedMean, result.Matched.ChromaRedMean, 9);
        Assert.Equal(measured.LumaStandardDeviation, result.Matched.LumaStandardDeviation, 9);
    }

    [Fact]
    public void TheTransferRunsInPlaceOnOneBuffer()
    {
        var buffer = Ramp(Width, Height, CoolFrom, CoolTo);
        var reference = Ramp(Width, Height, WarmFrom, WarmTo);
        var (outside, _) = Match((byte[])buffer.Clone(), reference, Width, Height, Width, Height);

        var result = ColorMatchTransferLibrary.TransferColorRgba(
            buffer, reference, buffer, Width, Height, Width, Height);

        Assert.Equal(outside, buffer);
        Assert.Equal(result.Matched.RedMean, ColorMatchTransferLibrary.ComputeStats(buffer, Width, Height).RedMean, 9);
    }

    [Fact]
    public void TheAlphaChannelSurvivesTheTransfer()
    {
        var target = Ramp(Width, Height, CoolFrom, CoolTo);
        for (int index = 0; index < Width * Height; index++)
            target[index * 4 + 3] = (byte)(index % 5 == 0 ? 0 : 40 + index * 7 % 200);
        var reference = Ramp(Width, Height, WarmFrom, WarmTo);

        var (dest, result) = Match(target, reference, Width, Height, Width, Height);

        int visible = 0;
        for (int index = 0; index < Width * Height; index++)
        {
            int at = index * 4;
            Assert.Equal(target[at + 3], dest[at + 3]);
            if (target[at + 3] == 0)
            {
                // A fully transparent pixel carries no color: it comes back exactly as it arrived.
                Assert.Equal(target[at], dest[at]);
                Assert.Equal(target[at + 1], dest[at + 1]);
                Assert.Equal(target[at + 2], dest[at + 2]);
            }
            else
            {
                visible++;
            }
        }
        Assert.Equal(visible, result.Target.PixelCount);
        Assert.Equal(visible, result.Matched.PixelCount);
        Assert.NotEqual(target, dest);
    }

    [Fact]
    public void AReferenceOfAnotherSizeStillMatches()
    {
        var target = Ramp(Width, Height, CoolFrom, CoolTo);
        var reference = Ramp(31, 7, WarmFrom, WarmTo);

        var (_, result) = Match(target, reference, Width, Height, 31, 7);

        Assert.Equal(Width, result.Matched.Width);
        Assert.Equal(Height, result.Matched.Height);
        Assert.Equal(31, result.Reference.Width);
        Assert.Equal(7, result.Reference.Height);
        Assert.True(result.Matched.RedMean > result.Target.RedMean);
    }

    [Fact]
    public void AFlatTargetTakesTheReferenceToneWithoutInventingASpread()
    {
        var target = Solid(Width, Height, (64, 64, 64));
        var reference = Ramp(Width, Height, WarmFrom, WarmTo);

        var (_, result) = Match(target, reference, Width, Height, Width, Height, strength: 1);

        // A plate with no color of its own moves to the reference's mean without amplifying its own dither.
        AssertNear(result.Reference.RedMean, result.Matched.RedMean, 1, "Matched mean red");
        AssertNear(result.Reference.BlueMean, result.Matched.BlueMean, 1, "Matched mean blue");
        Assert.Equal(0.0, result.Matched.RedStandardDeviation, 6);
        Assert.Equal(0.0, result.Matched.LumaStandardDeviation, 6);
    }

    [Fact]
    public void AnEmptyReferenceLeavesTheTargetAlone()
    {
        var target = Ramp(Width, Height, CoolFrom, CoolTo);

        var (dest, result) = Match(target, new byte[4 * 4], Width, Height, 2, 2);

        Assert.Equal(target, dest);
        Assert.False(result.Reference.HasVisiblePixels);
        Assert.Equal(result.Target.RedMean, result.Matched.RedMean, 9);
    }

    // --- Argument refusals ---

    [Fact]
    public void BuffersAndGridsAreValidated()
    {
        var source = Solid(2, 2, (10, 20, 30));
        var dest = new byte[source.Length];

        Assert.Throws<ArgumentOutOfRangeException>(() => ColorMatchTransferLibrary.ComputeStats(source, 0, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => ColorMatchTransferLibrary.ComputeStats(source, 2, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ColorMatchTransferLibrary.ComputeStats(source, Limits.MaxSide + 1, 1));
        Assert.Throws<ArgumentException>(() => ColorMatchTransferLibrary.ComputeStats(new byte[15], 2, 2));

        Assert.Throws<ArgumentException>(() => ColorMatchTransferLibrary.TransferColorRgba(
            new byte[15], source, dest, 2, 2, 2, 2));
        Assert.Throws<ArgumentException>(() => ColorMatchTransferLibrary.TransferColorRgba(
            source, new byte[15], dest, 2, 2, 2, 2));
        Assert.Throws<ArgumentException>(() => ColorMatchTransferLibrary.TransferColorRgba(
            source, source, new byte[15], 2, 2, 2, 2));
    }

    [Fact]
    public void AStrengthOutsideTheRangeIsRefused()
    {
        var source = Solid(2, 2, (10, 20, 30));
        var dest = new byte[source.Length];

        Assert.Throws<ArgumentOutOfRangeException>(() => ColorMatchTransferLibrary.TransferColorRgba(
            source, source, dest, 2, 2, 2, 2, ColorMatchTransferLibrary.MinStrength - 0.01));
        Assert.Throws<ArgumentOutOfRangeException>(() => ColorMatchTransferLibrary.TransferColorRgba(
            source, source, dest, 2, 2, 2, 2, ColorMatchTransferLibrary.MaxStrength + 0.01));
        Assert.Throws<ArgumentOutOfRangeException>(() => ColorMatchTransferLibrary.TransferColorRgba(
            source, source, dest, 2, 2, 2, 2, double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => ColorMatchTransferLibrary.TransferColorRgba(
            source, source, dest, 2, 2, 2, 2, double.PositiveInfinity));
    }

    // --- Layer integration ---

    /// <summary>An opaque plate: a ramp stored the way a layer holds its pixels, premultiplied.</summary>
    private static Surface Plate(int width, int height,
        (int Red, int Green, int Blue) from, (int Red, int Green, int Blue) to)
    {
        var surface = new Surface(width, height);
        for (int y = 0; y < height; y++)
        {
            double amount = height == 1 ? 0 : y / (double)(height - 1);
            int row = y * surface.Stride;
            byte red = Channel(from.Red, to.Red, amount);
            byte green = Channel(from.Green, to.Green, amount);
            byte blue = Channel(from.Blue, to.Blue, amount);
            for (int x = 0; x < width; x++)
            {
                int at = row + x * 4;
                surface.Pixels[at] = red;
                surface.Pixels[at + 1] = green;
                surface.Pixels[at + 2] = blue;
                surface.Pixels[at + 3] = 255;
            }
        }
        return surface;
    }

    /// <summary>A soft-edged plate: color varies down the frame, coverage ramps across it.</summary>
    private static Surface SoftPlate(int width, int height,
        (int Red, int Green, int Blue) from, (int Red, int Green, int Blue) to)
    {
        var surface = new Surface(width, height);
        for (int y = 0; y < height; y++)
        {
            double amount = height == 1 ? 0 : y / (double)(height - 1);
            int row = y * surface.Stride;
            int red = Channel(from.Red, to.Red, amount);
            int green = Channel(from.Green, to.Green, amount);
            int blue = Channel(from.Blue, to.Blue, amount);
            for (int x = 0; x < width; x++)
            {
                int alpha = width == 1 ? 255
                    : (int)Math.Round(255.0 * x / (width - 1), MidpointRounding.AwayFromZero);
                int at = row + x * 4;
                surface.Pixels[at] = (byte)Math.Round(red * alpha / 255.0, MidpointRounding.AwayFromZero);
                surface.Pixels[at + 1] = (byte)Math.Round(green * alpha / 255.0, MidpointRounding.AwayFromZero);
                surface.Pixels[at + 2] = (byte)Math.Round(blue * alpha / 255.0, MidpointRounding.AwayFromZero);
                surface.Pixels[at + 3] = (byte)alpha;
            }
        }
        return surface;
    }

    [Fact]
    public void OneUndoPutsTheMatchedAssetBack()
    {
        var doc = EditorDocument.Create(64, 48);
        var plate = doc.ImportImage(Plate(64, 48, CoolFrom, CoolTo), "CoolShot");
        var look = doc.ImportImage(Plate(64, 48, WarmFrom, WarmTo), "WarmShot");
        var before = doc.Snapshot.Images[plate.Id];
        var beforeBytes = (byte[])before.Pixels.Clone();
        var referenceBytes = (byte[])doc.Snapshot.Images[look.Id].Pixels.Clone();
        int layers = doc.Snapshot.Manifest.Layers.Count;

        var result = ColorMatchTransferLibrary.ApplyColorMatchToLayer(doc, plate.Id, look.Id);

        Assert.NotNull(result);
        Assert.True(result!.Changed);
        Assert.Equal(plate.Id, result.LayerId);
        Assert.Equal(64, result.Width);
        Assert.Equal(48, result.Height);
        Assert.Equal(ColorMatchTransferLibrary.DefaultStrength, result.Strength);
        Assert.True(result.Matched.RedMean > result.Target.RedMean);
        Assert.True(Math.Abs(result.Matched.RedMean - result.Reference.RedMean)
            < Math.Abs(result.Target.RedMean - result.Reference.RedMean) * 0.25);

        var matched = doc.Snapshot.Images[plate.Id];
        Assert.NotSame(before, matched);
        Assert.NotEqual(beforeBytes, matched.Pixels);
        // The reference layer is only read: it keeps the very same asset, byte for byte.
        Assert.Equal(referenceBytes, doc.Snapshot.Images[look.Id].Pixels);
        Assert.Equal(layers, doc.Snapshot.Manifest.Layers.Count);
        // One published step, labelled for what it did.
        Assert.Equal("ColorMatch", doc.HistoryStates.Single(state => state.IsCurrent).Operation);
        ProjectValidator.Validate(doc.Snapshot.Manifest);

        Assert.True(doc.CanUndo);
        Assert.True(doc.Undo());
        Assert.Same(before, doc.Snapshot.Images[plate.Id]);
        Assert.Equal(beforeBytes, doc.Snapshot.Images[plate.Id].Pixels);
        Assert.Equal("ImportImage", doc.HistoryStates.Single(state => state.IsCurrent).Operation);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    [Fact]
    public void AStrengthOfZeroOnALayerPublishesNothing()
    {
        var doc = EditorDocument.Create(32, 24);
        var plate = doc.ImportImage(Plate(32, 24, CoolFrom, CoolTo), "CoolShot");
        var look = doc.ImportImage(Plate(32, 24, WarmFrom, WarmTo), "WarmShot");
        var before = doc.Snapshot.Images[plate.Id];
        var beforeBytes = (byte[])before.Pixels.Clone();
        int states = doc.HistoryStates.Count;

        var result = ColorMatchTransferLibrary.ApplyColorMatchToLayer(doc, plate.Id, look.Id, strength: 0);

        Assert.NotNull(result);
        Assert.False(result!.Changed);
        Assert.Equal(result.Target.PixelCount, result.Matched.PixelCount);
        Assert.Same(before, doc.Snapshot.Images[plate.Id]);
        Assert.Equal(beforeBytes, doc.Snapshot.Images[plate.Id].Pixels);
        Assert.Equal(states, doc.HistoryStates.Count);
        Assert.Equal("ImportImage", doc.HistoryStates.Single(state => state.IsCurrent).Operation);
    }

    [Fact]
    public void ASelfMatchChangesNothing()
    {
        var doc = EditorDocument.Create(24, 16);
        var plate = doc.ImportImage(Plate(24, 16, CoolFrom, CoolTo), "CoolShot");
        var before = doc.Snapshot.Images[plate.Id];
        int states = doc.HistoryStates.Count;

        var result = ColorMatchTransferLibrary.ApplyColorMatchToLayer(doc, plate.Id, plate.Id);

        Assert.NotNull(result);
        Assert.False(result!.Changed);
        Assert.Same(before, doc.Snapshot.Images[plate.Id]);
        Assert.Equal(states, doc.HistoryStates.Count);
    }

    [Fact]
    public void ASoftEdgedLayerKeepsItsCoverageAndStaysPremultiplied()
    {
        var doc = EditorDocument.Create(32, 32);
        var soft = doc.ImportImage(SoftPlate(32, 32, CoolFrom, CoolTo), "SoftShot");
        var look = doc.ImportImage(Plate(32, 32, WarmFrom, WarmTo), "WarmShot");
        var before = doc.Snapshot.Images[soft.Id];
        var alphas = new byte[32 * 32];
        for (int y = 0; y < 32; y++)
            for (int x = 0; x < 32; x++)
                alphas[y * 32 + x] = before.Pixels[y * before.Stride + x * 4 + 3];

        var result = ColorMatchTransferLibrary.ApplyColorMatchToLayer(doc, soft.Id, look.Id);

        Assert.NotNull(result);
        Assert.True(result!.Changed);
        var matched = doc.Snapshot.Images[soft.Id];
        Assert.NotSame(before, matched);
        for (int y = 0; y < 32; y++)
        {
            for (int x = 0; x < 32; x++)
            {
                int at = y * matched.Stride + x * 4;
                int alpha = matched.Pixels[at + 3];
                Assert.Equal(alphas[y * 32 + x], alpha);
                // A premultiplied channel can never exceed its own coverage.
                Assert.True(matched.Pixels[at] <= alpha && matched.Pixels[at + 1] <= alpha
                    && matched.Pixels[at + 2] <= alpha);
            }
        }
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    [Fact]
    public void LayerRefusalsLeaveTheDocumentAlone()
    {
        var doc = EditorDocument.Create(16, 16);
        var plate = doc.ImportImage(Plate(16, 16, CoolFrom, CoolTo), "CoolShot");
        var look = doc.ImportImage(Plate(16, 16, WarmFrom, WarmTo), "WarmShot");
        var before = doc.Snapshot.Images[plate.Id];
        var beforeBytes = (byte[])before.Pixels.Clone();
        var adjustment = doc.AddAdjustment(AdjustmentKind.Bloom);
        int states = doc.HistoryStates.Count;

        Assert.Null(ColorMatchTransferLibrary.ApplyColorMatchToLayer(doc, Guid.NewGuid(), look.Id));
        Assert.Null(ColorMatchTransferLibrary.ApplyColorMatchToLayer(doc, plate.Id, Guid.NewGuid()));
        // Only a raster layer can be graded, and only a raster layer can carry a look.
        Assert.Null(ColorMatchTransferLibrary.ApplyColorMatchToLayer(doc, adjustment.Id, look.Id));
        Assert.Null(ColorMatchTransferLibrary.ApplyColorMatchToLayer(doc, plate.Id, adjustment.Id));

        doc.SetLayerLocks(plate.Id, LayerLocks.Pixels);
        Assert.Null(ColorMatchTransferLibrary.ApplyColorMatchToLayer(doc, plate.Id, look.Id));
        doc.SetLayerLocks(plate.Id, LayerLocks.Transparency);
        Assert.Null(ColorMatchTransferLibrary.ApplyColorMatchToLayer(doc, plate.Id, look.Id));
        doc.SetLayerLocks(plate.Id, LayerLocks.None);

        Assert.Throws<ArgumentNullException>(() =>
            ColorMatchTransferLibrary.ApplyColorMatchToLayer(null!, plate.Id, look.Id));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ColorMatchTransferLibrary.ApplyColorMatchToLayer(doc, plate.Id, look.Id, 1.5));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ColorMatchTransferLibrary.ApplyColorMatchToLayer(doc, plate.Id, look.Id, double.NaN));

        Assert.Same(before, doc.Snapshot.Images[plate.Id]);
        Assert.Equal(beforeBytes, doc.Snapshot.Images[plate.Id].Pixels);
        Assert.Equal(states, doc.HistoryStates.Count);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }
}
