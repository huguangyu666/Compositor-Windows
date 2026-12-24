using Compositor.Core;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// Coverage for <see cref="PaletteHarmonyLibrary"/>: a flat plate reports its own color, a two-color
/// plate keeps both colors in share order, a gradient is split into ordered neutral bands, the
/// complementary and triadic accents land the right number of degrees away, and a dark or light
/// picture is given the text color with the higher WCAG contrast.
/// <para>
/// The swatch bar is covered the way the other generated layers are: one Undo puts the document back
/// exactly as it was, the clip is closed on <c>[startFrame, endFrame)</c> with no keys at all so no
/// frame before or after the window changes, the layer is placed at the bottom of the canvas, every
/// palette color is painted somewhere opaque, and the pixels stay premultiplied. Illegal arguments,
/// unknown layers, empty layers and illegal windows are refused without writing anything.
/// </para>
/// </summary>
public sealed class PaletteHarmonyLibraryTests
{
    private const int Start = 20;
    private const int End = 44;
    private const int Mid = 32;
    private const int TimelineFrames = 180;

    /// <summary>Crimson, spelled from its 8-bit channels so its hex is unambiguous.</summary>
    private static readonly ColorRgba Crimson = Rgb(217, 31, 20);

    /// <summary>Five well-separated opaque colors, one per band of <see cref="FiveColorSurface"/>.</summary>
    private static readonly ColorRgba[] FiveColors =
    [
        Rgb(226, 59, 46),
        Rgb(242, 166, 59),
        Rgb(59, 178, 115),
        Rgb(46, 111, 217),
        Rgb(138, 79, 217),
    ];

    /// <summary>A straight sRGB color built from the bytes a test asserts about.</summary>
    private static ColorRgba Rgb(byte red, byte green, byte blue) => new(red / 255.0, green / 255.0, blue / 255.0);

    // --- Pixel helpers ---

    /// <summary>One straight channel as the byte it is painted with.</summary>
    private static byte ByteOf(double channel) =>
        (byte)Math.Clamp((int)Math.Round(Math.Clamp(channel, 0, 1) * 255, MidpointRounding.AwayFromZero), 0, 255);

    /// <summary>Writes one premultiplied pixel, the way every surface in the port stores them.</summary>
    private static void Write(Surface surface, int x, int y, ColorRgba color)
    {
        int alpha = ByteOf(color.Alpha);
        int at = y * surface.Stride + x * 4;
        surface.Pixels[at] = (byte)Math.Clamp((int)Math.Round(Math.Clamp(color.Red, 0, 1) * alpha, MidpointRounding.AwayFromZero), 0, alpha);
        surface.Pixels[at + 1] = (byte)Math.Clamp((int)Math.Round(Math.Clamp(color.Green, 0, 1) * alpha, MidpointRounding.AwayFromZero), 0, alpha);
        surface.Pixels[at + 2] = (byte)Math.Clamp((int)Math.Round(Math.Clamp(color.Blue, 0, 1) * alpha, MidpointRounding.AwayFromZero), 0, alpha);
        surface.Pixels[at + 3] = (byte)alpha;
    }

    /// <summary>A surface of one flat opaque color.</summary>
    private static Surface Solid(int width, int height, ColorRgba color)
    {
        var surface = new Surface(width, height);
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                Write(surface, x, y, color);
        return surface;
    }

    /// <summary>Sixty columns of the same vertical gray ramp, one row per sample of the ramp.</summary>
    private static Surface GradientSurface()
    {
        var surface = new Surface(60, 100);
        for (int y = 0; y < surface.Height; y++)
        {
            byte gray = (byte)Math.Round(y * 255.0 / 99, MidpointRounding.AwayFromZero);
            var color = Rgb(gray, gray, gray);
            for (int x = 0; x < surface.Width; x++) Write(surface, x, y, color);
        }
        return surface;
    }

    /// <summary>Five equal vertical bands, one per well-separated color.</summary>
    private static Surface FiveColorSurface()
    {
        var surface = new Surface(200, 80);
        for (int y = 0; y < surface.Height; y++)
            for (int x = 0; x < surface.Width; x++)
                Write(surface, x, y, FiveColors[Math.Min(FiveColors.Length - 1, x * FiveColors.Length / surface.Width)]);
        return surface;
    }

    // --- Document and frame helpers ---

    /// <summary>Imports one plate as a normal raster layer and returns its id.</summary>
    private static Guid Import(EditorDocument doc, Surface surface) => doc.ImportImage(surface, "PaletteSource").Id;

    private static Surface Frame(EditorDocument doc, int frame) =>
        new CanvasCompositor(AnimationEvaluator.Evaluate(doc.Snapshot, frame)).Render();

    private static byte[] FrameBytes(EditorDocument doc, int frame) => [.. Frame(doc, frame).Pixels];

    /// <summary>True when somewhere in the surface this exact color is painted at full alpha.</summary>
    private static bool HasOpaqueColor(Surface surface, ColorRgba color)
    {
        int red = ByteOf(color.Red), green = ByteOf(color.Green), blue = ByteOf(color.Blue);
        for (int index = 0; index < surface.Pixels.Length; index += 4)
            if (surface.Pixels[index + 3] == 255 && surface.Pixels[index] == red
                && surface.Pixels[index + 1] == green && surface.Pixels[index + 2] == blue)
                return true;
        return false;
    }

    private static bool HasTransparentPixel(Surface surface)
    {
        for (int index = 3; index < surface.Pixels.Length; index += 4)
            if (surface.Pixels[index] == 0) return true;
        return false;
    }

    private static bool HasTranslucentPixel(Surface surface)
    {
        for (int index = 3; index < surface.Pixels.Length; index += 4)
            if (surface.Pixels[index] is > 0 and < 255) return true;
        return false;
    }

    private static bool HasAnyPaintedPixel(Surface surface)
    {
        for (int index = 3; index < surface.Pixels.Length; index += 4)
            if (surface.Pixels[index] != 0) return true;
        return false;
    }

    /// <summary>Every generated pixel must stay premultiplied: no channel may exceed its own alpha.</summary>
    private static void AssertPremultiplied(Surface surface)
    {
        var pixels = surface.Pixels;
        for (int index = 0; index < pixels.Length; index += 4)
            Assert.True(pixels[index] <= pixels[index + 3] && pixels[index + 1] <= pixels[index + 3]
                && pixels[index + 2] <= pixels[index + 3], "Generated pixels must stay premultiplied.");
    }

    // --- WCAG contrast, the same definition the library recommends text by ---

    private static double Luminance(ColorRgba color) =>
        0.2126 * Linearize(color.Red) + 0.7152 * Linearize(color.Green) + 0.0722 * Linearize(color.Blue);

    private static double Linearize(double channel) =>
        channel <= 0.04045 ? channel / 12.92 : Math.Pow((channel + 0.055) / 1.055, 2.4);

    private static double Contrast(ColorRgba first, ColorRgba second)
    {
        double left = Luminance(first), right = Luminance(second);
        return (Math.Max(left, right) + 0.05) / (Math.Min(left, right) + 0.05);
    }

    // --- Extraction ---

    [Fact]
    public void ThePaletteOfAFlatPlateIsItsOwnColorWithTheWholeShare()
    {
        var palette = PaletteHarmonyLibrary.ExtractPalette(Solid(48, 32, Crimson));

        var swatch = Assert.Single(palette.Swatches);
        Assert.Equal("#D91F14", swatch.Hex);
        Assert.Equal(1.0, swatch.Share, 9);
        Assert.Equal(Crimson.Red, swatch.Color.Red, 9);
        Assert.Equal(Crimson.Green, swatch.Color.Green, 9);
        Assert.Equal(Crimson.Blue, swatch.Color.Blue, 9);
    }

    [Fact]
    public void ATwoColorPlateKeepsBothColorsInShareOrder()
    {
        var first = Rgb(26, 140, 217);
        var second = Rgb(217, 124, 26);
        var surface = new Surface(60, 40);
        for (int y = 0; y < surface.Height; y++)
            for (int x = 0; x < surface.Width; x++)
                Write(surface, x, y, y < 30 ? first : second);

        var palette = PaletteHarmonyLibrary.ExtractPalette(surface);

        Assert.Equal(2, palette.Swatches.Count);
        Assert.Equal("#1A8CD9", palette.Swatches[0].Hex);
        Assert.Equal("#D97C1A", palette.Swatches[1].Hex);
        Assert.Equal(0.75, palette.Swatches[0].Share, 9);
        Assert.Equal(0.25, palette.Swatches[1].Share, 9);
        Assert.Equal(1.0, palette.Swatches.Sum(swatch => swatch.Share), 9);
    }

    [Fact]
    public void AGrayscaleGradientIsSplitIntoOrderedNeutralBands()
    {
        var palette = PaletteHarmonyLibrary.ExtractPalette(GradientSurface());

        Assert.Equal(PaletteHarmonyLibrary.DefaultColorCount, palette.Swatches.Count);
        Assert.Equal(1.0, palette.Swatches.Sum(swatch => swatch.Share), 6);
        Assert.All(palette.Swatches, swatch =>
        {
            Assert.Equal(swatch.Color.Red, swatch.Color.Green, 9);
            Assert.Equal(swatch.Color.Green, swatch.Color.Blue, 9);
            Assert.InRange(swatch.Share, 0.15, 0.25);
        });
        for (int index = 1; index < palette.Swatches.Count; index++)
            Assert.True(palette.Swatches[index - 1].Share >= palette.Swatches[index].Share,
                "Swatches have to be ordered by share.");

        // The bands have to span the ramp instead of collapsing onto one gray.
        double darkest = palette.Swatches.Min(swatch => swatch.Color.Red);
        double brightest = palette.Swatches.Max(swatch => swatch.Color.Red);
        Assert.True(brightest - darkest > 0.5, "A black-to-white ramp has to report both ends.");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(8)]
    public void TheColorCountControlsHowManySwatchesComeBack(int colorCount)
    {
        var palette = PaletteHarmonyLibrary.ExtractPalette(GradientSurface(), colorCount);

        Assert.Equal(colorCount, palette.Swatches.Count);
        Assert.Equal(1.0, palette.Swatches.Sum(swatch => swatch.Share), 6);
        Assert.Equal(palette.Swatches.Count, palette.Swatches.Select(swatch => swatch.Hex).Distinct().Count());
    }

    [Fact]
    public void TranslucentPixelsContributeTheirOwnColorNotTransparentBlack()
    {
        var surface = new Surface(20, 20);
        var color = new ColorRgba(0.2, 0.4, 0.8, 0.5);
        for (int y = 0; y < surface.Height; y++)
            for (int x = 0; x < surface.Width; x++)
                Write(surface, x, y, color);

        var swatch = Assert.Single(PaletteHarmonyLibrary.ExtractPalette(surface).Swatches);

        // 26/51/102 is the premultiplied pixel; un-premultiplying it gives #3466CB, the color the
        // author actually painted instead of a half-darkened blue.
        Assert.Equal("#3466CB", swatch.Hex);
    }

    [Fact]
    public void TheSameSurfaceAlwaysReportsTheSamePalette()
    {
        var first = PaletteHarmonyLibrary.ExtractPalette(GradientSurface());
        var second = PaletteHarmonyLibrary.ExtractPalette(GradientSurface());

        Assert.Equal(first.Swatches.Select(swatch => swatch.Hex), second.Swatches.Select(swatch => swatch.Hex));
        Assert.Equal(first.Swatches.Select(swatch => swatch.Share), second.Swatches.Select(swatch => swatch.Share));
        Assert.Equal(first.ComplementaryAccentHex, second.ComplementaryAccentHex);
        Assert.Equal(first.RecommendedTextColorHex, second.RecommendedTextColorHex);
    }

    [Fact]
    public void ExtractionReadsTheNamedLayerInsteadOfTheWhiteCanvas()
    {
        var doc = EditorDocument.Create(120, 80);
        var source = Import(doc, Solid(40, 40, Crimson));

        var palette = PaletteHarmonyLibrary.ExtractLayerPalette(doc, source);

        Assert.NotNull(palette);
        Assert.Equal("#D91F14", Assert.Single(palette!.Swatches).Hex);
        Assert.Null(PaletteHarmonyLibrary.ExtractLayerPalette(doc, Guid.NewGuid()));
    }

    // --- Harmony ---

    [Theory]
    [InlineData(255, 0, 0, "#00FFFF")]
    [InlineData(0, 255, 0, "#FF00FF")]
    [InlineData(0, 0, 255, "#FFFF00")]
    [InlineData(255, 128, 0, "#007FFF")]
    public void TheComplementaryAccentSitsHalfATurnAway(byte red, byte green, byte blue, string expected)
    {
        var palette = PaletteHarmonyLibrary.ExtractPalette(Solid(24, 24, Rgb(red, green, blue)));

        Assert.Equal(expected, palette.ComplementaryAccentHex);
    }

    [Fact]
    public void TheTriadicAccentsTurnAThirdAndTwoThirds()
    {
        var palette = PaletteHarmonyLibrary.ExtractPalette(Solid(24, 24, Rgb(255, 0, 0)));

        Assert.Equal(new[] { "#00FF00", "#0000FF" }, palette.TriadicAccentHexes);
        Assert.NotEqual(palette.ComplementaryAccentHex, palette.TriadicAccentHexes[0]);
        Assert.NotEqual(palette.ComplementaryAccentHex, palette.TriadicAccentHexes[1]);
    }

    [Fact]
    public void AnAchromaticPlateGetsAValuePoleInsteadOfAHue()
    {
        var dark = PaletteHarmonyLibrary.ExtractPalette(Solid(16, 16, Rgb(10, 10, 10)));
        Assert.Equal("#FFFFFF", dark.ComplementaryAccentHex);
        Assert.Empty(dark.TriadicAccents);

        var light = PaletteHarmonyLibrary.ExtractPalette(Solid(16, 16, Rgb(250, 250, 250)));
        Assert.Equal("#111111", light.ComplementaryAccentHex);
        Assert.Empty(light.TriadicAccents);
    }

    [Theory]
    [InlineData(0, 0, 0, "#FFFFFF")]
    [InlineData(13, 13, 13, "#FFFFFF")]
    [InlineData(242, 242, 242, "#111111")]
    [InlineData(255, 255, 255, "#111111")]
    public void TheRecommendedTextColorHasTheHigherContrast(byte red, byte green, byte blue, string expected)
    {
        var background = Rgb(red, green, blue);
        var palette = PaletteHarmonyLibrary.ExtractPalette(Solid(24, 24, background));

        Assert.Equal(expected, palette.RecommendedTextColorHex);
        Assert.True(Contrast(background, palette.RecommendedTextColor) >= 4.5,
            "The recommended text color has to clear 4.5:1 against the picture's tone.");
    }

    [Fact]
    public void ATransparentSurfaceYieldsAnEmptyPaletteInsteadOfAThrow()
    {
        var palette = PaletteHarmonyLibrary.ExtractPalette(new Surface(16, 16));

        Assert.Empty(palette.Swatches);
        Assert.Empty(palette.TriadicAccents);
        Assert.Equal("#FFFFFF", palette.ComplementaryAccentHex);
        Assert.Equal("#FFFFFF", palette.RecommendedTextColorHex);
    }

    // --- Swatch bar ---

    [Fact]
    public void OneUndoRestoresTheLayerPixelsAndTimeline()
    {
        var doc = EditorDocument.Create(320, 180);
        var source = Import(doc, GradientSurface());
        int layers = doc.Snapshot.Manifest.Layers.Count;
        int images = doc.Snapshot.Images.Count;
        byte[] before = FrameBytes(doc, Mid);

        var result = PaletteHarmonyLibrary.ApplyPaletteSwatchBar(doc, source, Start, End);

        Assert.NotNull(result);
        Assert.NotEqual(before, FrameBytes(doc, Mid));
        Assert.True(doc.CanUndo);
        Assert.True(doc.Undo());
        Assert.Equal(layers, doc.Snapshot.Manifest.Layers.Count);
        Assert.Equal(images, doc.Snapshot.Images.Count);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
        Assert.DoesNotContain(doc.Snapshot.Manifest.Layers, layer => layer.Id == result!.LayerId);
        Assert.Equal(before, FrameBytes(doc, Mid));
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    [Fact]
    public void TheBarLivesOnlyInsideItsWindow()
    {
        var doc = EditorDocument.Create(320, 180);
        var source = Import(doc, GradientSurface());
        int[] frames = [0, Start - 1, Start, Mid, End - 1, End, TimelineFrames - 1];
        var before = frames.ToDictionary(frame => frame, frame => FrameBytes(doc, frame));

        var result = PaletteHarmonyLibrary.ApplyPaletteSwatchBar(doc, source, Start, End);

        Assert.NotNull(result);
        Assert.Equal(Start, result!.StartFrame);
        Assert.Equal(End, result.EndFrame);
        var timeline = Assert.IsType<ProjectTimeline>(doc.Snapshot.Manifest.Timeline);
        Assert.Equal(TimelineFrames, timeline.DurationFrames);
        var track = Assert.Single(timeline.Tracks);
        Assert.Equal(result.LayerId, track.LayerId);
        Assert.Equal(Start, track.InFrame);
        Assert.Equal(End, track.OutFrame);
        foreach (var property in Enum.GetValues<AnimationProperty>())
            Assert.Empty(track.Keys(property));

        foreach (int frame in new[] { 0, Start - 1, End, TimelineFrames - 1 })
            Assert.Equal(before[frame], FrameBytes(doc, frame));
        foreach (int frame in new[] { Start, Mid, End - 1 })
            Assert.NotEqual(before[frame], FrameBytes(doc, frame));
    }

    [Fact]
    public void TheBarSitsAtTheBottomAndPaintsEverySwatch()
    {
        var doc = EditorDocument.Create(320, 180);
        var source = Import(doc, FiveColorSurface());
        var expected = PaletteHarmonyLibrary.ExtractLayerPalette(doc, source);
        Assert.NotNull(expected);
        Assert.Equal(5, expected!.Swatches.Count);

        var result = PaletteHarmonyLibrary.ApplyPaletteSwatchBar(doc, source, Start, End);

        Assert.NotNull(result);
        Assert.Equal(expected.Swatches.Select(swatch => swatch.Hex),
            result!.Palette.Swatches.Select(swatch => swatch.Hex));
        var layer = doc.Snapshot.Manifest.Layers.Single(candidate => candidate.Id == result.LayerId);
        var surface = doc.Snapshot.Images[result.LayerId];
        Assert.Equal(surface.Width, layer.Transform.Size.Width, 6);
        Assert.Equal(surface.Height, layer.Transform.Size.Height, 6);
        Assert.True(layer.Transform.Origin.Y > 90, "The bar belongs in the lower half of the canvas.");
        Assert.True(layer.Transform.Origin.Y + surface.Height <= 180, "The bar has to stay on the canvas.");
        Assert.True(Math.Abs(layer.Transform.Origin.X + surface.Width / 2.0 - 160) <= 1,
            "The bar has to be horizontally centered.");
        Assert.StartsWith(PaletteHarmonyLibrary.LayerNamePrefix, layer.Name, StringComparison.Ordinal);
        Assert.All(result.Palette.Swatches, swatch =>
            Assert.True(HasOpaqueColor(surface, swatch.Color), swatch.Hex + " has to be painted somewhere."));
        Assert.True(HasTransparentPixel(surface), "The rounded corners have to cut through to the plate.");
        Assert.True(HasTranslucentPixel(surface), "The plate itself has to stay translucent.");
        AssertPremultiplied(surface);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    [Fact]
    public void AFlatSourceProducesOneWideChip()
    {
        var doc = EditorDocument.Create(200, 200);
        var source = Import(doc, Solid(50, 50, Crimson));

        var result = PaletteHarmonyLibrary.ApplyPaletteSwatchBar(doc, source, Start, End);

        Assert.NotNull(result);
        var swatch = Assert.Single(result!.Palette.Swatches);
        var surface = doc.Snapshot.Images[result.LayerId];
        Assert.True(HasOpaqueColor(surface, swatch.Color));

        int middle = surface.Height / 2;
        int painted = 0;
        for (int x = 0; x < surface.Width; x++)
            if (surface.Pixels[middle * surface.Stride + x * 4 + 3] == 255) painted++;
        Assert.True(painted > surface.Width * 0.7,
            $"A one-color palette has to fill the bar, but only {painted} of {surface.Width} pixels are opaque.");
    }

    [Theory]
    [InlineData(1, 600)]
    [InlineData(640, 1)]
    [InlineData(48, 48)]
    public void BarsPublishOnDegenerateCanvases(int width, int height)
    {
        var doc = EditorDocument.Create(width, height);
        var source = Import(doc, GradientSurface());

        var result = PaletteHarmonyLibrary.ApplyPaletteSwatchBar(doc, source, Start, End);

        Assert.NotNull(result);
        var surface = doc.Snapshot.Images[result!.LayerId];
        Assert.True(surface.Width >= 1 && surface.Height >= 1);
        Assert.True(HasAnyPaintedPixel(surface), "Even a one-pixel bar has to carry the palette.");
        AssertPremultiplied(surface);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    [Fact]
    public void RepeatedBarsStackAsSeparateUndoStepsWithoutNameCollisions()
    {
        var doc = EditorDocument.Create(160, 90);
        var source = Import(doc, GradientSurface());
        int layers = doc.Snapshot.Manifest.Layers.Count;

        var first = PaletteHarmonyLibrary.ApplyPaletteSwatchBar(doc, source, Start, End);
        var second = PaletteHarmonyLibrary.ApplyPaletteSwatchBar(doc, source, Start, End);

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.NotEqual(first!.LayerId, second!.LayerId);
        Assert.Equal(layers + 2, doc.Snapshot.Manifest.Layers.Count);
        Assert.Equal(doc.LayerCount, doc.Snapshot.Manifest.Layers.Select(layer => layer.Name).Distinct().Count());
        Assert.True(doc.Undo());
        Assert.Equal(layers + 1, doc.Snapshot.Manifest.Layers.Count);
        Assert.True(doc.Undo());
        Assert.Equal(layers, doc.Snapshot.Manifest.Layers.Count);
    }

    // --- Refusals ---

    [Fact]
    public void ExtractionRefusesNullSurfacesAndOutOfRangeCounts()
    {
        Assert.Throws<ArgumentNullException>(() => PaletteHarmonyLibrary.ExtractPalette(null!));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            PaletteHarmonyLibrary.ExtractPalette(Solid(2, 2, Crimson), PaletteHarmonyLibrary.MinimumColorCount - 1));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            PaletteHarmonyLibrary.ExtractPalette(Solid(2, 2, Crimson), PaletteHarmonyLibrary.MaximumColorCount + 1));

        var doc = EditorDocument.Create(16, 16);
        Assert.Throws<ArgumentNullException>(() => PaletteHarmonyLibrary.ExtractLayerPalette(null!, Guid.NewGuid()));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            PaletteHarmonyLibrary.ExtractLayerPalette(doc, doc.Snapshot.Manifest.Layers[0].Id, 0));
    }

    [Fact]
    public void SwatchBarRefusesIllegalWindowsAndUnknownLayersWithoutTouchingTheDocument()
    {
        var doc = EditorDocument.Create(160, 90);
        var source = Import(doc, GradientSurface());
        int layers = doc.Snapshot.Manifest.Layers.Count;
        int images = doc.Snapshot.Images.Count;
        bool canUndo = doc.CanUndo;

        Assert.Null(PaletteHarmonyLibrary.ApplyPaletteSwatchBar(doc, source, End, Start));                 // reversed
        Assert.Null(PaletteHarmonyLibrary.ApplyPaletteSwatchBar(doc, source, Start, Start));               // empty
        Assert.Null(PaletteHarmonyLibrary.ApplyPaletteSwatchBar(doc, source, Start, Start + 1));           // one frame
        Assert.Null(PaletteHarmonyLibrary.ApplyPaletteSwatchBar(doc, source, -1, End));                    // negative start
        Assert.Null(PaletteHarmonyLibrary.ApplyPaletteSwatchBar(doc, source, 0, ProjectTimeline.MaxFrames + 1));
        Assert.Null(PaletteHarmonyLibrary.ApplyPaletteSwatchBar(doc, Guid.NewGuid(), Start, End));         // unknown layer
        Assert.Throws<ArgumentNullException>(() => PaletteHarmonyLibrary.ApplyPaletteSwatchBar(null!, source, Start, End));

        Assert.Equal(layers, doc.Snapshot.Manifest.Layers.Count);
        Assert.Equal(images, doc.Snapshot.Images.Count);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
        Assert.Equal(canUndo, doc.CanUndo);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    [Fact]
    public void ALayerWithNoVisiblePixelsIsRefusedByTheBar()
    {
        var doc = EditorDocument.Create(160, 90);
        var empty = Import(doc, new Surface(32, 32));
        int layers = doc.Snapshot.Manifest.Layers.Count;
        int images = doc.Snapshot.Images.Count;

        var palette = PaletteHarmonyLibrary.ExtractLayerPalette(doc, empty);
        Assert.NotNull(palette);
        Assert.Empty(palette!.Swatches);
        Assert.Null(PaletteHarmonyLibrary.ApplyPaletteSwatchBar(doc, empty, Start, End));

        Assert.Equal(layers, doc.Snapshot.Manifest.Layers.Count);
        Assert.Equal(images, doc.Snapshot.Images.Count);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
    }
}
