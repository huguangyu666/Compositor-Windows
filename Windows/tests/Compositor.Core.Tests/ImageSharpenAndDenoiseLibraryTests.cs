using Compositor.Core;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// Coverage for <see cref="ImageSharpenAndDenoiseLibrary"/>: unsharp mask sharpening steepens an edge on both sides
/// while leaving the flat areas byte-identical, its threshold holds back detail smaller than the grain the caller
/// wants to keep, and a zero amount is the identity. The 3 × 3 median removes an isolated white and an isolated black
/// pixel exactly — the plate comes back one flat color, including the defect — while a hard step edge survives the
/// filter byte for byte. Clarity comes back identical on a flat plate at any tone, and opens up local contrast at a
/// mid-tone edge without touching the flat sides. Alpha is copied through every mode exactly, and no mode ever lets
/// a color channel exceed its pixel's coverage.
/// <para>
/// The layer path is covered the way the other in-place libraries are: one enhancement publishes exactly one Undo,
/// labelled <c>ImageEnhance</c>, which puts the previous asset back and leaves a manifest
/// <see cref="ProjectValidator.Validate"/> accepts; a plate the filter cannot improve publishes nothing; and an
/// unknown layer, an adjustment row, a locked layer, an unknown mode and every out-of-range dial are refused without
/// touching the document.
/// </para>
/// </summary>
public sealed class ImageSharpenAndDenoiseLibraryTests
{
    private const int Width = 8;
    private const int Height = 8;

    /// <summary>A dark plate, the shadow side of the test edge.</summary>
    private static readonly (byte Red, byte Green, byte Blue) Dark = (80, 80, 80);

    /// <summary>A bright plate, the highlight side of the test edge.</summary>
    private static readonly (byte Red, byte Green, byte Blue) Bright = (180, 180, 180);

    /// <summary>A dark plate for the low-contrast case, one level under its partner.</summary>
    private static readonly (byte Red, byte Green, byte Blue) Gray100 = (100, 100, 100);

    /// <summary>A light plate one level over <see cref="Gray100"/>: below any sane threshold.</summary>
    private static readonly (byte Red, byte Green, byte Blue) Gray102 = (102, 102, 102);

    /// <summary>The plate an isolated white speck sits on.</summary>
    private static readonly (byte Red, byte Green, byte Blue) Gray60 = (60, 60, 60);

    /// <summary>The plate an isolated black speck sits on.</summary>
    private static readonly (byte Red, byte Green, byte Blue) Gray220 = (220, 220, 220);

    /// <summary>Mid-gray, the tone a flat plate that no filter can improve holds.</summary>
    private static readonly (byte Red, byte Green, byte Blue) Gray128 = (128, 128, 128);

    /// <summary>A near-black plate, the tone the refusal test uses.</summary>
    private static readonly (byte Red, byte Green, byte Blue) Gray90 = (90, 90, 90);

    /// <summary>A warm, saturated color, for the alpha-preservation stripes.</summary>
    private static readonly (byte Red, byte Green, byte Blue) Warm = (200, 120, 40);

    /// <summary>Pure white, the isolated bright pixel and the flat highlight plate.</summary>
    private static readonly (byte Red, byte Green, byte Blue) White = (255, 255, 255);

    /// <summary>Pure black, the isolated dark pixel.</summary>
    private static readonly (byte Red, byte Green, byte Blue) Black = (0, 0, 0);

    // --- Pixel helpers ---

    /// <summary>One premultiplied pixel written at the grid coordinate, the layout every surface stores.</summary>
    private static void Write(byte[] rgba, int x, int y, int width,
        (byte Red, byte Green, byte Blue) color, byte alpha = 255)
    {
        int at = (y * width + x) * 4;
        rgba[at] = (byte)((color.Red * alpha + 127) / 255);
        rgba[at + 1] = (byte)((color.Green * alpha + 127) / 255);
        rgba[at + 2] = (byte)((color.Blue * alpha + 127) / 255);
        rgba[at + 3] = alpha;
    }

    /// <summary>The four bytes of one pixel, read back the way the filters write them.</summary>
    private static (byte Red, byte Green, byte Blue, byte Alpha) Read(byte[] rgba, int x, int y, int width)
    {
        int at = (y * width + x) * 4;
        return (rgba[at], rgba[at + 1], rgba[at + 2], rgba[at + 3]);
    }

    /// <summary>A tightly packed RGBA8 picture of one opaque color.</summary>
    private static byte[] Solid(int width, int height, (byte Red, byte Green, byte Blue) color)
    {
        var rgba = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++) Write(rgba, x, y, width, color);
        return rgba;
    }

    /// <summary>
    /// A vertical step edge: every column left of <paramref name="split"/> is <paramref name="left"/> and every
    /// column from it on is <paramref name="right"/>. A straight edge is the cleanest case to reason about: away
    /// from it the picture is flat, and at it exactly two columns have mixed neighborhoods.
    /// </summary>
    private static byte[] Step(int width, int height, int split,
        (byte Red, byte Green, byte Blue) left, (byte Red, byte Green, byte Blue) right)
    {
        var rgba = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++) Write(rgba, x, y, width, x < split ? left : right);
        return rgba;
    }

    /// <summary>A surface of one opaque color, the way a layer's pixels are stored.</summary>
    private static Surface SolidSurface(int width, int height, (byte Red, byte Green, byte Blue) color)
    {
        var surface = new Surface(width, height);
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++) Write(surface.Pixels, x, y, width, color);
        return surface;
    }

    /// <summary>A surface holding the same vertical step edge the buffer tests use.</summary>
    private static Surface StepSurface(int width, int height, int split,
        (byte Red, byte Green, byte Blue) left, (byte Red, byte Green, byte Blue) right)
    {
        var surface = new Surface(width, height);
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++) Write(surface.Pixels, x, y, width, x < split ? left : right);
        return surface;
    }

    /// <summary>Runs one buffer filter into a fresh destination and hands both back.</summary>
    private static (byte[] Source, byte[] Dest) Run(byte[] source, Action<byte[], byte[]> filter)
    {
        var dest = new byte[source.Length];
        filter(source, dest);
        return (source, dest);
    }

    // --- Unsharp mask ---

    [Fact]
    public void SharpeningSteepensBothSidesOfAnEdgeAndLeavesTheFlatSidesAlone()
    {
        var (source, dest) = Run(Step(Width, Height, 4, Dark, Bright),
            (src, dst) => ImageSharpenAndDenoiseLibrary.ApplyUnsharpMaskRgba(
                src, dst, Width, Height, amount: 1.0, radiusPx: 1, threshold: 0));

        // The plate away from the edge is flat, so the blurred copy agrees with it and nothing moves: a radius-one
        // window at x = 2 holds exactly three dark pixels, and at x = 5 exactly three bright ones.
        Assert.Equal(Dark, ColorOf(Read(dest, 2, 0, Width)));
        Assert.Equal(Dark, ColorOf(Read(dest, 0, 0, Width)));
        Assert.Equal(Bright, ColorOf(Read(dest, 5, 0, Width)));
        Assert.Equal(Bright, ColorOf(Read(dest, 7, 0, Width)));

        // At the edge the mask adds its own difference back: the dark side gets darker and the bright side brighter.
        var left = ColorOf(Read(dest, 3, 0, Width));
        var right = ColorOf(Read(dest, 4, 0, Width));
        Assert.True(left.Red < Dark.Red, $"The dark side came out at {left.Red}, not darker than {Dark.Red}.");
        Assert.True(right.Red > Bright.Red, $"The bright side came out at {right.Red}, not brighter than {Bright.Red}.");

        // That is the definition of the enhancement: the step the eye reads is wider than the one that went in.
        int before = Bright.Red - Dark.Red;
        int enhanced = right.Red - left.Red;
        Assert.True(enhanced > before, $"The contrast went from {before} to {enhanced} levels instead of up.");

        // Sharpening changes how the pixel looks, never how much of it there is.
        for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++) Assert.Equal(255, Read(dest, x, y, Width).Alpha);
        Assert.Equal(source.Length, dest.Length);
    }

    [Fact]
    public void TheThresholdHoldsBackDetailSmallerThanTheGrainItKeeps()
    {
        var source = Step(Width, Height, 4, Gray100, Gray102);

        var (_, held) = Run(source, (src, dst) => ImageSharpenAndDenoiseLibrary.ApplyUnsharpMaskRgba(
            src, dst, Width, Height, amount: 1.0, radiusPx: 1, threshold: 4));
        // A two-level step is a 0.67-level difference at the edge: under the threshold nothing is touched at all.
        Assert.Equal(source, held);

        var (_, pushed) = Run(source, (src, dst) => ImageSharpenAndDenoiseLibrary.ApplyUnsharpMaskRgba(
            src, dst, Width, Height, amount: 1.0, radiusPx: 1, threshold: 0));
        // With the threshold off, the same edge moves by the one level the mask finds.
        Assert.Equal(99, Read(pushed, 3, 0, Width).Red);
        Assert.Equal(103, Read(pushed, 4, 0, Width).Red);
    }

    [Fact]
    public void AZeroAmountLeavesThePictureExactlyAsItWas()
    {
        var source = Step(Width, Height, 4, Dark, Bright);

        var (_, dest) = Run(source, (src, dst) => ImageSharpenAndDenoiseLibrary.ApplyUnsharpMaskRgba(
            src, dst, Width, Height, amount: 0, radiusPx: 3, threshold: 0));

        Assert.Equal(source, dest);
    }

    // --- Median denoising ---

    [Fact]
    public void AnIsolatedWhiteSpeckIsRemovedExactly()
    {
        var source = Solid(Width, Height, Gray60);
        Write(source, 4, 4, Width, White);

        var (_, dest) = Run(source, (src, dst) =>
            ImageSharpenAndDenoiseLibrary.ApplyMedianDenoise3x3Rgba(src, dst, Width, Height));

        // Eight of the nine samples in the defect's neighborhood are the plate, so the median is the plate exactly
        // and the whole picture comes back flat — the speck is gone, not dimmed.
        Assert.Equal(Solid(Width, Height, Gray60), dest);
        Assert.Equal(60, Read(dest, 4, 4, Width).Red);
    }

    [Fact]
    public void AnIsolatedBlackSpeckIsRemovedExactly()
    {
        var source = Solid(Width, Height, Gray220);
        Write(source, 2, 6, Width, Black);

        var (_, dest) = Run(source, (src, dst) =>
            ImageSharpenAndDenoiseLibrary.ApplyMedianDenoise3x3Rgba(src, dst, Width, Height));

        Assert.Equal(Solid(Width, Height, Gray220), dest);
        Assert.Equal(220, Read(dest, 2, 6, Width).Red);
    }

    [Fact]
    public void AHardEdgeSurvivesTheMedianExactly()
    {
        var source = Step(Width, Height, 4, Dark, Gray220);

        var (_, dest) = Run(source, (src, dst) =>
            ImageSharpenAndDenoiseLibrary.ApplyMedianDenoise3x3Rgba(src, dst, Width, Height));

        // Six of the nine samples across a straight edge sit on one side, so the median is that side's value and
        // the edge does not blur, move or dim: the denoise is the identity on a clean plate.
        Assert.Equal(source, dest);
    }

    // --- Clarity ---

    [Fact]
    public void ClarityLeavesAFlatColorExactlyAsItWas()
    {
        foreach (var color in new[]
        {
            ((byte)32, (byte)32, (byte)32),
            ((byte)128, (byte)128, (byte)128),
            ((byte)250, (byte)250, (byte)250),
        })
        {
            var source = Solid(Width, Height, color);

            var (_, dest) = Run(source, (src, dst) => ImageSharpenAndDenoiseLibrary.ApplyClarityBoostRgba(
                src, dst, Width, Height, strength: 0.35, radiusPx: 3));

            // A flat picture has no difference from its own blur at any tone, so clarity is a true identity there.
            Assert.Equal(source, dest);
        }
    }

    [Fact]
    public void ClarityOpensUpLocalContrastAtAMidtoneEdge()
    {
        var leftPlate = ((byte)100, (byte)100, (byte)100);
        var rightPlate = ((byte)160, (byte)160, (byte)160);
        var source = Step(Width, Height, 4, leftPlate, rightPlate);

        var (_, dest) = Run(source, (src, dst) => ImageSharpenAndDenoiseLibrary.ApplyClarityBoostRgba(
            src, dst, Width, Height, strength: 0.35, radiusPx: 3));

        var left = Read(dest, 3, 0, Width);
        var right = Read(dest, 4, 0, Width);
        Assert.True(left.Red < 100, $"The dark side came out at {left.Red}, not darker than 100.");
        Assert.True(right.Red > 160, $"The bright side came out at {right.Red}, not brighter than 160.");
        // The flat side of the same step is outside the seven-pixel window of the edge, so it keeps its own value.
        Assert.Equal(100, Read(dest, 0, 0, Width).Red);
        Assert.Equal(160, Read(dest, 7, 0, Width).Red);
        Assert.Equal(255, left.Alpha);
    }

    // --- Alpha ---

    [Fact]
    public void AlphaIsCopiedThroughEveryMode()
    {
        // Vertical coverage stripes: fully transparent, quarter, half, three quarters and opaque. The colors are
        // written premultiplied, the layout the filters run on, so a partly covered pixel really is dimmer.
        byte[] alphas = [0, 64, 128, 191, 255];
        var source = new byte[Width * Height * 4];
        for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
                Write(source, x, y, Width, Warm, alphas[x % alphas.Length]);

        var (_, sharpened) = Run(source, (src, dst) => ImageSharpenAndDenoiseLibrary.ApplyUnsharpMaskRgba(
            src, dst, Width, Height, amount: 2.0, radiusPx: 1, threshold: 0));
        var (_, denoised) = Run(source, (src, dst) =>
            ImageSharpenAndDenoiseLibrary.ApplyMedianDenoise3x3Rgba(src, dst, Width, Height));
        var (_, opened) = Run(source, (src, dst) => ImageSharpenAndDenoiseLibrary.ApplyClarityBoostRgba(
            src, dst, Width, Height, strength: 1.5, radiusPx: 2));

        foreach (var result in new[] { sharpened, denoised, opened })
        {
            for (int y = 0; y < Height; y++)
            {
                for (int x = 0; x < Width; x++)
                {
                    var pixel = Read(result, x, y, Width);
                    Assert.Equal(Read(source, x, y, Width).Alpha, pixel.Alpha);
                    // Premultiplied color never carries more than its own coverage, whatever the filter did.
                    Assert.InRange(pixel.Red, 0, pixel.Alpha);
                    Assert.InRange(pixel.Green, 0, pixel.Alpha);
                    Assert.InRange(pixel.Blue, 0, pixel.Alpha);
                }
            }
        }
    }

    [Fact]
    public void EveryModeRunsInPlaceOnOneBuffer()
    {
        foreach (var mode in ImageSharpenAndDenoiseLibrary.Modes)
        {
            var source = Step(Width, Height, 4, Dark, Gray220);
            Write(source, 2, 3, Width, White);
            Write(source, 5, 6, Width, Black);

            var expected = new byte[source.Length];
            var inPlace = (byte[])source.Clone();
            switch (mode)
            {
                case ImageSharpenAndDenoiseLibrary.UnsharpMode:
                    ImageSharpenAndDenoiseLibrary.ApplyUnsharpMaskRgba(source, expected, Width, Height);
                    ImageSharpenAndDenoiseLibrary.ApplyUnsharpMaskRgba(inPlace, inPlace, Width, Height);
                    break;
                case ImageSharpenAndDenoiseLibrary.DenoiseMode:
                    ImageSharpenAndDenoiseLibrary.ApplyMedianDenoise3x3Rgba(source, expected, Width, Height);
                    ImageSharpenAndDenoiseLibrary.ApplyMedianDenoise3x3Rgba(inPlace, inPlace, Width, Height);
                    break;
                default:
                    ImageSharpenAndDenoiseLibrary.ApplyClarityBoostRgba(source, expected, Width, Height);
                    ImageSharpenAndDenoiseLibrary.ApplyClarityBoostRgba(inPlace, inPlace, Width, Height);
                    break;
            }

            // An in-place call reads the picture as it arrived, so it must land on the same bytes as a separate
            // destination buffer.
            Assert.Equal(expected, inPlace);
        }
    }

    // --- Layer integration ---

    [Fact]
    public void OneUndoPutsTheEnhancedPixelsBack()
    {
        var doc = EditorDocument.Create(32, 24);
        var layer = doc.ImportImage(StepSurface(32, 24, 16, Dark, Bright), "EdgePlate");
        var before = doc.Snapshot.Images[layer.Id];
        var beforeBytes = (byte[])before.Pixels.Clone();
        int layers = doc.Snapshot.Manifest.Layers.Count;

        var result = ImageSharpenAndDenoiseLibrary.ApplyEnhancementToLayer(
            doc, layer.Id, ImageSharpenAndDenoiseLibrary.UnsharpMode, amount: 1.0, radiusPx: 1, threshold: 4);

        Assert.NotNull(result);
        Assert.True(result!.Changed);
        Assert.Equal(layer.Id, result.LayerId);
        Assert.Equal(ImageSharpenAndDenoiseLibrary.UnsharpMode, result.Mode);
        Assert.Equal(32, result.Width);
        Assert.Equal(24, result.Height);
        Assert.Equal(32 * 24, result.TotalPixels);
        // Exactly the two columns whose neighborhoods straddle the step change.
        Assert.Equal(2 * 24, result.ChangedPixels);
        Assert.Equal(2 * 24 / (32.0 * 24), result.ChangedShare);

        var enhanced = doc.Snapshot.Images[layer.Id];
        Assert.NotSame(before, enhanced);
        // Row 0: x = 15 is the dark column beside the step and x = 16 the bright one; both are pushed outward.
        Assert.True(enhanced.Pixels[15 * 4] < Dark.Red);
        Assert.True(enhanced.Pixels[16 * 4] > Bright.Red);
        Assert.Equal(255, enhanced.Pixels[3]); // alpha survived the filter
        Assert.Equal(ImageSharpenAndDenoiseLibrary.OperationName,
            doc.HistoryStates.Single(state => state.IsCurrent).Operation);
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
    public void DenoisingALayerRemovesTheDefectInOneStep()
    {
        var doc = EditorDocument.Create(32, 24);
        var plate = SolidSurface(32, 24, Gray60);
        Write(plate.Pixels, 16, 12, 32, White);
        var layer = doc.ImportImage(plate, "SpeckledPlate");
        var before = doc.Snapshot.Images[layer.Id];

        var result = ImageSharpenAndDenoiseLibrary.ApplyEnhancementToLayer(
            doc, layer.Id, ImageSharpenAndDenoiseLibrary.DenoiseMode);

        Assert.NotNull(result);
        Assert.True(result!.Changed);
        Assert.Equal(1, result.ChangedPixels);
        var cleaned = doc.Snapshot.Images[layer.Id];
        Assert.Equal((byte)60, cleaned.Pixels[(12 * 32 + 16) * 4]);
        Assert.Equal((byte)255, cleaned.Pixels[(12 * 32 + 16) * 4 + 3]);
        // The rest of the plate is untouched, so it is exactly the one pixel that moved.
        for (int index = 0; index < 32 * 24; index++)
        {
            int at = index * 4;
            if (index == 12 * 32 + 16) continue;
            Assert.Equal(60, cleaned.Pixels[at]);
        }
        Assert.Equal(ImageSharpenAndDenoiseLibrary.OperationName,
            doc.HistoryStates.Single(state => state.IsCurrent).Operation);
        ProjectValidator.Validate(doc.Snapshot.Manifest);

        Assert.True(doc.Undo());
        Assert.Same(before, doc.Snapshot.Images[layer.Id]);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    [Fact]
    public void APlateNoFilterCanImproveCostsNoHistoryStep()
    {
        var doc = EditorDocument.Create(40, 30);
        var layer = doc.ImportImage(SolidSurface(40, 30, Gray128), "FlatPlate");
        var before = doc.Snapshot.Images[layer.Id];
        int states = doc.HistoryStates.Count;

        foreach (var mode in ImageSharpenAndDenoiseLibrary.Modes)
        {
            var result = ImageSharpenAndDenoiseLibrary.ApplyEnhancementToLayer(doc, layer.Id, mode);

            Assert.NotNull(result);
            Assert.False(result!.Changed);
            Assert.Equal(0, result.ChangedPixels);
            Assert.Same(before, doc.Snapshot.Images[layer.Id]);
        }

        // Three refusals to invent a change add up to no history at all.
        Assert.Equal(states, doc.HistoryStates.Count);
        Assert.Equal("ImportImage", doc.HistoryStates.Single(state => state.IsCurrent).Operation);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    [Fact]
    public void RefusalsLeaveTheDocumentAlone()
    {
        var doc = EditorDocument.Create(16, 16);
        var layer = doc.ImportImage(SolidSurface(16, 16, Gray90), "Plate");
        var before = doc.Snapshot.Images[layer.Id];
        var adjustment = doc.AddAdjustment(AdjustmentKind.Bloom);

        Assert.Null(ImageSharpenAndDenoiseLibrary.ApplyEnhancementToLayer(doc, Guid.NewGuid(),
            ImageSharpenAndDenoiseLibrary.UnsharpMode));
        Assert.Null(ImageSharpenAndDenoiseLibrary.ApplyEnhancementToLayer(doc, adjustment.Id,
            ImageSharpenAndDenoiseLibrary.UnsharpMode));

        doc.SetLayerLocks(layer.Id, LayerLocks.Pixels);
        Assert.Null(ImageSharpenAndDenoiseLibrary.ApplyEnhancementToLayer(doc, layer.Id,
            ImageSharpenAndDenoiseLibrary.DenoiseMode));
        doc.SetLayerLocks(layer.Id, LayerLocks.Transparency);
        Assert.Null(ImageSharpenAndDenoiseLibrary.ApplyEnhancementToLayer(doc, layer.Id,
            ImageSharpenAndDenoiseLibrary.ClarityMode));
        doc.SetLayerLocks(layer.Id, LayerLocks.None);

        Assert.Same(before, doc.Snapshot.Images[layer.Id]);
        Assert.Equal((byte[])before.Pixels.Clone(), doc.Snapshot.Images[layer.Id].Pixels);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    // --- Arguments and published surface ---

    [Fact]
    public void ThePublishedDefaultsAreThePhotographicOnes()
    {
        Assert.Equal(1.0, ImageSharpenAndDenoiseLibrary.DefaultAmount);
        Assert.Equal(0.35, ImageSharpenAndDenoiseLibrary.DefaultStrength);
        Assert.Equal(1, ImageSharpenAndDenoiseLibrary.DefaultUnsharpRadiusPx);
        Assert.Equal(3, ImageSharpenAndDenoiseLibrary.DefaultClarityRadiusPx);
        Assert.Equal(4, ImageSharpenAndDenoiseLibrary.DefaultThreshold);
        Assert.Equal(3, ImageSharpenAndDenoiseLibrary.Modes.Count);
        Assert.Equal(ImageSharpenAndDenoiseLibrary.UnsharpMode, ImageSharpenAndDenoiseLibrary.Modes[0]);
        Assert.Equal(ImageSharpenAndDenoiseLibrary.DenoiseMode, ImageSharpenAndDenoiseLibrary.Modes[1]);
        Assert.Equal(ImageSharpenAndDenoiseLibrary.ClarityMode, ImageSharpenAndDenoiseLibrary.Modes[2]);
    }

    [Fact]
    public void ModeNamesAreMatchedCaseInsensitivelyAndTrimmed()
    {
        Assert.True(ImageSharpenAndDenoiseLibrary.TryParseMode("UNSHARP", out string unsharp));
        Assert.Equal(ImageSharpenAndDenoiseLibrary.UnsharpMode, unsharp);
        Assert.True(ImageSharpenAndDenoiseLibrary.TryParseMode("  Denoise ", out string denoise));
        Assert.Equal(ImageSharpenAndDenoiseLibrary.DenoiseMode, denoise);
        Assert.True(ImageSharpenAndDenoiseLibrary.TryParseMode("clarity", out string clarity));
        Assert.Equal(ImageSharpenAndDenoiseLibrary.ClarityMode, clarity);

        Assert.False(ImageSharpenAndDenoiseLibrary.TryParseMode("sharpen", out _));
        Assert.False(ImageSharpenAndDenoiseLibrary.TryParseMode("", out _));
        Assert.False(ImageSharpenAndDenoiseLibrary.TryParseMode(null, out _));
    }

    [Fact]
    public void IllegalBuffersAndDialsAreRefusedWithTheFieldThatIsWrong()
    {
        var source = Solid(2, 2, Dark);
        var dest = new byte[2 * 2 * 4];

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ImageSharpenAndDenoiseLibrary.ApplyUnsharpMaskRgba(source, dest, 0, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ImageSharpenAndDenoiseLibrary.ApplyUnsharpMaskRgba(source, dest, 2, 0));
        Assert.Throws<ArgumentException>(() =>
            ImageSharpenAndDenoiseLibrary.ApplyUnsharpMaskRgba(new byte[15], dest, 2, 2));
        Assert.Throws<ArgumentException>(() =>
            ImageSharpenAndDenoiseLibrary.ApplyUnsharpMaskRgba(source, new byte[15], 2, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ImageSharpenAndDenoiseLibrary.ApplyUnsharpMaskRgba(source, dest, 2, 2, amount: -1));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ImageSharpenAndDenoiseLibrary.ApplyUnsharpMaskRgba(source, dest, 2, 2, amount: double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ImageSharpenAndDenoiseLibrary.ApplyUnsharpMaskRgba(source, dest, 2, 2, amount: 6));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ImageSharpenAndDenoiseLibrary.ApplyUnsharpMaskRgba(source, dest, 2, 2, radiusPx: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ImageSharpenAndDenoiseLibrary.ApplyUnsharpMaskRgba(source, dest, 2, 2, radiusPx: 65));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ImageSharpenAndDenoiseLibrary.ApplyUnsharpMaskRgba(source, dest, 2, 2, threshold: 256));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ImageSharpenAndDenoiseLibrary.ApplyClarityBoostRgba(source, dest, 2, 2, strength: 4));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ImageSharpenAndDenoiseLibrary.ApplyClarityBoostRgba(source, dest, 2, 2, radiusPx: 0));
        Assert.Throws<ArgumentException>(() =>
            ImageSharpenAndDenoiseLibrary.ApplyMedianDenoise3x3Rgba(source, new byte[15], 2, 2));
    }

    [Fact]
    public void BadLayerArgumentsAreRefusedBeforeAnythingIsWritten()
    {
        var doc = EditorDocument.Create(16, 16);
        var layer = doc.ImportImage(SolidSurface(16, 16, Gray128), "Plate");
        var before = doc.Snapshot.Images[layer.Id];

        Assert.Throws<ArgumentNullException>(() =>
            ImageSharpenAndDenoiseLibrary.ApplyEnhancementToLayer(null!, layer.Id, ImageSharpenAndDenoiseLibrary.UnsharpMode));
        Assert.Throws<ArgumentNullException>(() =>
            ImageSharpenAndDenoiseLibrary.ApplyEnhancementToLayer(doc, layer.Id, null!));
        Assert.Throws<ArgumentException>(() =>
            ImageSharpenAndDenoiseLibrary.ApplyEnhancementToLayer(doc, layer.Id, "vibrance"));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ImageSharpenAndDenoiseLibrary.ApplyEnhancementToLayer(doc, layer.Id,
                ImageSharpenAndDenoiseLibrary.UnsharpMode, amount: 6));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ImageSharpenAndDenoiseLibrary.ApplyEnhancementToLayer(doc, layer.Id,
                ImageSharpenAndDenoiseLibrary.ClarityMode, amount: 4));

        // Denoising has no dials, so the ones a caller happens to pass are not read and cannot fail it.
        var denoised = ImageSharpenAndDenoiseLibrary.ApplyEnhancementToLayer(doc, layer.Id,
            ImageSharpenAndDenoiseLibrary.DenoiseMode, amount: double.NaN, radiusPx: 999, threshold: -5);

        Assert.NotNull(denoised);
        Assert.False(denoised!.Changed);
        Assert.Same(before, doc.Snapshot.Images[layer.Id]);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    /// <summary>The three channels of one readback, for comparing against a plate color.</summary>
    private static (byte Red, byte Green, byte Blue) ColorOf((byte Red, byte Green, byte Blue, byte Alpha) pixel) =>
        (pixel.Red, pixel.Green, pixel.Blue);
}
