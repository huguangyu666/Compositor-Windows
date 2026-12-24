using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// Coverage for <see cref="ColorBlindnessSimulationLibrary"/>: the WCAG formula at its exact 21:1
/// and 1:1 endpoints and across the AA, AAA and large-text thresholds; the four physiological
/// matrices, their identity at severity 0, their neutral-gray invariance and their premultiplied
/// output; the per-layer text audit including per-letter colors, measured backdrops and the
/// fallback plate; and the simulation preview layer that publishes as one Undo and passes the
/// manifest validator.
/// </summary>
public sealed class ColorBlindnessSimulationLibraryTests
{
    // --- Helpers ---

    /// <summary>A straight sRGB color built from the bytes a test asserts about.</summary>
    private static ColorRgba Rgb(int red, int green, int blue) => new(red / 255.0, green / 255.0, blue / 255.0);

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

    /// <summary>A surface of one flat color.</summary>
    private static Surface Solid(int width, int height, ColorRgba color)
    {
        var surface = new Surface(width, height);
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                Write(surface, x, y, color);
        return surface;
    }

    /// <summary>An opaque red/blue test picture whose channels simulate differently in every mode.</summary>
    private static Surface Quadrants()
    {
        var surface = new Surface(16, 16);
        for (int y = 0; y < 16; y++)
            for (int x = 0; x < 16; x++)
                Write(surface, x, y, Rgb(x < 8 ? 255 : 0, y < 8 ? 0 : 255, x < 8 ? 0 : (y < 8 ? 255 : 0)));
        return surface;
    }

    private static LayerTextStyle TextStyle(
        double fontSize = 12, int red = 0, int green = 0, int blue = 0, string face = "Segoe UI") => new()
        {
            Content = "AB",
            FontName = face,
            FontSize = fontSize,
            Red = red / 255.0,
            Green = green / 255.0,
            Blue = blue / 255.0,
            Alignment = TextAlignment.Left,
            Tracking = 0,
            Leading = 0,
        };

    /// <summary>A raster layer record plus the surface its image dictionary holds.</summary>
    private static (ProjectLayerRecord Layer, Surface Image) RasterLayer(
        Surface image, string name, PointD? origin = null, LayerTextStyle? text = null, bool visible = true)
    {
        var id = Guid.NewGuid();
        var layer = new ProjectLayerRecord
        {
            Id = id,
            Name = name,
            IsVisible = visible,
            ImageFile = ProjectValidator.Uuid(id) + ".png",
            Opacity = 1,
            BlendMode = LayerBlendMode.Normal,
            IsGroup = false,
            Text = text,
            Transform = new LayerTransform { Origin = origin ?? PointD.Zero, Size = new SizeD(image.Width, image.Height) },
        };
        return (layer, image);
    }

    /// <summary>Builds a project snapshot from layers in manifest order and their decoded images.</summary>
    private static ProjectSnapshot Snapshot(
        int width, int height, IEnumerable<(ProjectLayerRecord Layer, Surface Image)> layers, double? resolution = 72)
    {
        var pairs = layers.ToList();
        return new ProjectSnapshot
        {
            Manifest = new ProjectManifest
            {
                Format = ProjectManifest.FormatIdentifier,
                Version = ProjectManifest.CurrentVersion,
                ColorSpace = "sRGB",
                DocumentId = Guid.NewGuid(),
                Width = width,
                Height = height,
                Resolution = resolution,
                Layers = pairs.Select(pair => pair.Layer).ToList(),
            },
            Images = pairs.ToDictionary(pair => pair.Layer.Id, pair => pair.Image),
            Masks = new Dictionary<Guid, MaskSurface>(),
        };
    }

    // --- WCAG contrast: the exact endpoints ---

    [Fact]
    public void BlackOnWhiteScoresTheMaximumTwentyOneToOneAndClearsEveryLevel()
    {
        var result = ColorBlindnessSimulationLibrary.ComputeWcagContrastRatio(Rgb(0, 0, 0), Rgb(255, 255, 255));

        Assert.Equal(21.0, result.Ratio, 12);
        Assert.Equal(21.0, result.RoundedRatio);
        Assert.True(result.PassesAA);
        Assert.True(result.PassesAAA);
        Assert.True(result.PassesLargeTextAA);
        Assert.True(result.PassesLargeTextAAA);
        Assert.Equal("AAA", result.Level);
        Assert.Equal("AAA", result.LargeTextLevel);
        Assert.Equal(Rgb(0, 0, 0), result.Foreground);
        Assert.Equal(Rgb(255, 255, 255), result.Background);
    }

    [Fact]
    public void AColorOnItselfScoresOneToOneAndFailsEveryLevel()
    {
        foreach (var color in new[] { Rgb(0, 0, 0), Rgb(255, 255, 255), Rgb(217, 31, 20) })
        {
            var result = ColorBlindnessSimulationLibrary.ComputeWcagContrastRatio(color, color);

            Assert.Equal(1.0, result.Ratio, 12);
            Assert.False(result.PassesAA);
            Assert.False(result.PassesAAA);
            Assert.False(result.PassesLargeTextAA);
            Assert.False(result.PassesLargeTextAAA);
            Assert.Equal("Fail", result.Level);
            Assert.Equal("Fail", result.LargeTextLevel);
        }
    }

    // --- WCAG contrast: the thresholds and the compositing rule ---

    [Fact]
    public void TheAaAaaAndLargeTextThresholdsAreAppliedToTheExactRatio()
    {
        // #767676 on white is 4.54:1, the classic just-past-AA gray.
        var aa = ColorBlindnessSimulationLibrary.ComputeWcagContrastRatio(Rgb(118, 118, 118), Rgb(255, 255, 255));
        Assert.Equal(4.542224959605253, aa.Ratio, 9);
        Assert.True(aa.PassesAA);
        Assert.False(aa.PassesAAA);
        Assert.True(aa.PassesLargeTextAA);
        Assert.Equal("AA", aa.Level);

        // #8C8C8C on white is 3.36:1: only large text AA is satisfied.
        var largeOnly = ColorBlindnessSimulationLibrary.ComputeWcagContrastRatio(Rgb(140, 140, 140), Rgb(255, 255, 255));
        Assert.Equal(3.36268307105211, largeOnly.Ratio, 9);
        Assert.False(largeOnly.PassesAA);
        Assert.False(largeOnly.PassesAAA);
        Assert.True(largeOnly.PassesLargeTextAA);
        Assert.False(largeOnly.PassesLargeTextAAA);
        Assert.Equal("Fail", largeOnly.Level);
        Assert.Equal("AA", largeOnly.LargeTextLevel);

        // #595959 on white is 7.005:1: AAA by a hair.
        var aaa = ColorBlindnessSimulationLibrary.ComputeWcagContrastRatio(Rgb(89, 89, 89), Rgb(255, 255, 255));
        Assert.Equal(7.004729208035935, aaa.Ratio, 9);
        Assert.True(aaa.PassesAAA);
        Assert.Equal("AAA", aaa.Level);
    }

    [Fact]
    public void TheVerdictPropertiesSwitchExactlyAtTheirThresholds()
    {
        var foreground = Rgb(0, 0, 0);
        var background = Rgb(255, 255, 255);

        Assert.True(new WcagContrastResult(4.5, foreground, background).PassesAA);
        Assert.False(new WcagContrastResult(4.4999, foreground, background).PassesAA);
        Assert.True(new WcagContrastResult(7, foreground, background).PassesAAA);
        Assert.False(new WcagContrastResult(6.9999, foreground, background).PassesAAA);
        Assert.True(new WcagContrastResult(3, foreground, background).PassesLargeTextAA);
        Assert.False(new WcagContrastResult(2.9999, foreground, background).PassesLargeTextAA);
        Assert.True(new WcagContrastResult(4.5, foreground, background).PassesLargeTextAAA);
    }

    [Fact]
    public void ATranslucentTextColorIsCompositedOverItsBackgroundBeforeScoring()
    {
        var result = ColorBlindnessSimulationLibrary.ComputeWcagContrastRatio(
            new ColorRgba(0, 0, 0, 0.5), Rgb(255, 255, 255));

        Assert.Equal(1.0, result.Foreground.Alpha, 12);
        Assert.Equal(0.5, result.Foreground.Red, 6);
        Assert.Equal(0.5, result.Foreground.Green, 6);
        Assert.Equal(0.5, result.Foreground.Blue, 6);
        Assert.Equal(3.976653024912438, result.Ratio, 9);
        Assert.False(result.PassesAA);
        Assert.True(result.PassesLargeTextAA);
    }

    [Fact]
    public void ATranslucentBackgroundIsCompositedOverTheWhitePlate()
    {
        var result = ColorBlindnessSimulationLibrary.ComputeWcagContrastRatio(
            Rgb(0, 0, 0), new ColorRgba(0, 0, 0, 0.5));

        Assert.Equal(1.0, result.Background.Alpha, 12);
        Assert.Equal(0.5, result.Background.Red, 6);
        Assert.Equal(5.280822809644651, result.Ratio, 9);
        Assert.True(result.PassesAA);
    }

    [Fact]
    public void InvalidColorsAreRefused()
    {
        Assert.Throws<ArgumentException>(() =>
            ColorBlindnessSimulationLibrary.ComputeWcagContrastRatio(new ColorRgba(1.1, 0, 0), Rgb(255, 255, 255)));
        Assert.Throws<ArgumentException>(() =>
            ColorBlindnessSimulationLibrary.ComputeWcagContrastRatio(Rgb(0, 0, 0), new ColorRgba(0, 0, 0, -0.1)));
        Assert.Throws<ArgumentException>(() =>
            ColorBlindnessSimulationLibrary.RelativeLuminance(new ColorRgba(double.NaN, 0, 0)));
    }

    [Fact]
    public void RelativeLuminanceFollowsTheSrgbTransferFunction()
    {
        Assert.Equal(0.0, ColorBlindnessSimulationLibrary.RelativeLuminance(Rgb(0, 0, 0)), 12);
        Assert.Equal(1.0, ColorBlindnessSimulationLibrary.RelativeLuminance(Rgb(255, 255, 255)), 12);
        Assert.Equal(0.2126, ColorBlindnessSimulationLibrary.RelativeLuminance(Rgb(255, 0, 0)), 12);
        Assert.Equal(0.7152, ColorBlindnessSimulationLibrary.RelativeLuminance(Rgb(0, 255, 0)), 12);
        Assert.Equal(0.0722, ColorBlindnessSimulationLibrary.RelativeLuminance(Rgb(0, 0, 255)), 12);
    }

    // --- Simulation: identity, matrices and premultiplied output ---

    [Fact]
    public void SeverityZeroIsAByteForByteIdentity()
    {
        var source = new byte[]
        {
            255, 0, 0, 255,
            0, 255, 0, 128,
            0, 0, 255, 64,
            0, 0, 0, 0,
        };

        foreach (string mode in ColorVisionMode.All)
        {
            var destination = new byte[source.Length];
            ColorBlindnessSimulationLibrary.SimulateColorVisionRgba(source, destination, 2, 2, mode, 0);
            Assert.Equal(source, destination);
        }
    }

    [Fact]
    public void EachModeBakesThePublishedMatrixForPureRed()
    {
        var source = new byte[] { 255, 0, 0, 255 };
        var expected = new Dictionary<string, byte[]>
        {
            [ColorVisionMode.Protanopia] = [109, 95, 0, 255],
            [ColorVisionMode.Deuteranopia] = [163, 144, 0, 255],
            [ColorVisionMode.Tritanopia] = [255, 0, 15, 255],
            [ColorVisionMode.Achromatopsia] = [127, 127, 127, 255],
        };

        var outputs = new List<byte[]>();
        foreach (string mode in ColorVisionMode.All)
        {
            var destination = new byte[4];
            ColorBlindnessSimulationLibrary.SimulateColorVisionRgba(source, destination, 1, 1, mode, 1);
            Assert.Equal(expected[mode], destination);
            outputs.Add(destination);
        }

        Assert.Equal(4, outputs.Select(output => Convert.ToHexString(output)).Distinct().Count());
    }

    [Fact]
    public void AchromatopsiaReducesEveryColorToItsNeutralLuminance()
    {
        foreach (int channel in new[] { 0, 51, 128, 200, 255 })
        {
            var source = new byte[] { (byte)channel, (byte)channel, (byte)channel, 255 };
            var destination = new byte[4];
            ColorBlindnessSimulationLibrary.SimulateColorVisionRgba(source, destination, 1, 1, ColorVisionMode.Achromatopsia, 1);
            Assert.Equal(source, destination);
        }

        var red = new byte[] { 255, 0, 0, 255 };
        var gray = new byte[4];
        ColorBlindnessSimulationLibrary.SimulateColorVisionRgba(red, gray, 1, 1, ColorVisionMode.Achromatopsia, 1);
        Assert.True(gray[0] == gray[1] && gray[1] == gray[2]);
        Assert.Equal(127, gray[0]);
    }

    [Fact]
    public void EveryModeLeavesNeutralGrayUntouched()
    {
        foreach (int channel in new[] { 0, 1, 64, 128, 200, 254, 255 })
        {
            var source = new byte[] { (byte)channel, (byte)channel, (byte)channel, 255 };
            foreach (string mode in ColorVisionMode.All)
            {
                var destination = new byte[4];
                ColorBlindnessSimulationLibrary.SimulateColorVisionRgba(source, destination, 1, 1, mode, 1);
                Assert.Equal(source, destination);
            }
        }
    }

    [Fact]
    public void SeverityInterpolatesBetweenTheIdentityAndTheFullDeficiency()
    {
        var source = new byte[] { 255, 0, 0, 255 };
        var half = new byte[4];
        var full = new byte[4];
        ColorBlindnessSimulationLibrary.SimulateColorVisionRgba(source, half, 1, 1, ColorVisionMode.Protanopia, 0.5);
        ColorBlindnessSimulationLibrary.SimulateColorVisionRgba(source, full, 1, 1, ColorVisionMode.Protanopia, 1);

        Assert.Equal(new byte[] { 200, 68, 0, 255 }, half);
        Assert.Equal(new byte[] { 109, 95, 0, 255 }, full);
        Assert.NotEqual(Convert.ToHexString(full), Convert.ToHexString(half));
        Assert.NotEqual(Convert.ToHexString(source), Convert.ToHexString(half));
    }

    [Fact]
    public void AlphaIsCopiedUnchangedAndTheOutputStaysPremultiplied()
    {
        var source = new byte[]
        {
            255, 0, 0, 255,
            128, 0, 0, 128,
            32, 0, 0, 32,
            0, 0, 0, 0,
        };
        foreach (string mode in ColorVisionMode.All)
        {
            var destination = new byte[source.Length];
            ColorBlindnessSimulationLibrary.SimulateColorVisionRgba(source, destination, 2, 2, mode, 1);

            for (int at = 0; at < destination.Length; at += 4)
            {
                byte alpha = source[at + 3];
                Assert.Equal(alpha, destination[at + 3]);
                Assert.True(destination[at] <= alpha);
                Assert.True(destination[at + 1] <= alpha);
                Assert.True(destination[at + 2] <= alpha);
            }
            Assert.Equal(0, destination[12] + destination[13] + destination[14]);
        }
    }

    [Fact]
    public void AnInPlaceSimulationProducesTheSameBytesAsASeparateDestination()
    {
        var source = Quadrants().Pixels;
        var separate = new byte[source.Length];
        var inPlace = (byte[])source.Clone();

        ColorBlindnessSimulationLibrary.SimulateColorVisionRgba(source, separate, 16, 16, ColorVisionMode.Deuteranopia, 0.75);
        ColorBlindnessSimulationLibrary.SimulateColorVisionRgba(inPlace, inPlace, 16, 16, ColorVisionMode.Deuteranopia, 0.75);

        Assert.Equal(separate, inPlace);
    }

    [Fact]
    public void TheFourModesDifferFromOneAnotherOnTheSamePicture()
    {
        var source = Quadrants().Pixels;
        var outputs = new Dictionary<string, string>();
        foreach (string mode in ColorVisionMode.All)
        {
            var destination = new byte[source.Length];
            ColorBlindnessSimulationLibrary.SimulateColorVisionRgba(source, destination, 16, 16, mode, 1);
            outputs[mode] = Convert.ToHexString(destination);
            Assert.NotEqual(Convert.ToHexString(source), outputs[mode]);
        }

        Assert.Equal(4, outputs.Values.Distinct().Count());
    }

    [Fact]
    public void ModeNamesAreTrimmedAndCaseInsensitive()
    {
        var source = new byte[] { 255, 0, 0, 255 };
        var canonical = new byte[4];
        var spelled = new byte[4];
        ColorBlindnessSimulationLibrary.SimulateColorVisionRgba(source, canonical, 1, 1, ColorVisionMode.Protanopia, 1);
        ColorBlindnessSimulationLibrary.SimulateColorVisionRgba(source, spelled, 1, 1, "  PROTanopia ", 1);

        Assert.Equal(canonical, spelled);
        Assert.Equal(ColorVisionMode.Protanopia, ColorVisionMode.Normalize("  PROTanopia "));
        Assert.Equal("Tritanopia", ColorVisionMode.DisplayName("TRITANOPIA"));
        Assert.Equal(4, ColorVisionMode.All.Count);
    }

    [Fact]
    public void IllegalSimulationArgumentsAreRefused()
    {
        var source = new byte[4];
        var destination = new byte[4];

        Assert.Throws<ArgumentException>(() =>
            ColorBlindnessSimulationLibrary.SimulateColorVisionRgba(source, destination, 1, 1, "protanomaly"));
        Assert.Throws<ArgumentException>(() =>
            ColorBlindnessSimulationLibrary.SimulateColorVisionRgba(source, destination, 1, 1, "  "));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ColorBlindnessSimulationLibrary.SimulateColorVisionRgba(source, destination, 1, 1, ColorVisionMode.Protanopia, -0.01));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ColorBlindnessSimulationLibrary.SimulateColorVisionRgba(source, destination, 1, 1, ColorVisionMode.Protanopia, 1.01));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ColorBlindnessSimulationLibrary.SimulateColorVisionRgba(source, destination, 1, 1, ColorVisionMode.Protanopia, double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ColorBlindnessSimulationLibrary.SimulateColorVisionRgba(source, destination, 0, 1, ColorVisionMode.Protanopia));
        Assert.Throws<ArgumentException>(() =>
            ColorBlindnessSimulationLibrary.SimulateColorVisionRgba(new byte[3], destination, 1, 1, ColorVisionMode.Protanopia));
        Assert.Throws<ArgumentException>(() =>
            ColorBlindnessSimulationLibrary.SimulateColorVisionRgba(source, new byte[3], 1, 1, ColorVisionMode.Protanopia));
    }

    // --- Text layer audit ---

    [Fact]
    public void ATextLayerIsAuditedAgainstTheBackdropActuallyBeneathItsGlyphs()
    {
        var background = RasterLayer(Solid(32, 32, Rgb(0, 0, 0)), "Backdrop");
        var glyphs = Solid(8, 8, Rgb(255, 255, 255));
        var text = RasterLayer(glyphs, "Caption", new PointD(8, 8), TextStyle(fontSize: 24, red: 255, green: 255, blue: 255));
        var report = ColorBlindnessSimulationLibrary.AuditTextLayersContrast(
            Snapshot(32, 32, [background, text]));

        var finding = Assert.Single(report.Findings);
        Assert.Equal(text.Layer.Id, finding.LayerId);
        Assert.Equal("Caption", finding.LayerName);
        Assert.True(finding.HasMeasuredBackdrop);
        Assert.True(finding.IsVisible);
        Assert.Equal(Rgb(255, 255, 255), finding.Foreground);
        Assert.Equal(Rgb(0, 0, 0), finding.Background);
        Assert.Equal(21.0, finding.Contrast.Ratio, 9);
        Assert.True(finding.Contrast.PassesAAA);
        Assert.True(finding.IsLargeText);
        Assert.True(finding.PassesRequirement);
        Assert.Equal("AAA", finding.RequirementLevel);
        Assert.Equal(1, finding.ColorCount);
        Assert.Equal(1, report.TextLayerCount);
        Assert.Equal(1, report.PassCount);
        Assert.Equal(0, report.FailCount);
        Assert.True(report.AllPass);
        Assert.Equal(21.0, report.MinimumRatio!.Value, 9);
        Assert.Equal(finding, report.WorstFinding);
        Assert.Equal(Rgb(255, 255, 255), report.FallbackBackground);
    }

    [Fact]
    public void APerLetterColorRunIsScoredAndTheWorstColorIsReported()
    {
        var background = RasterLayer(Solid(32, 32, Rgb(255, 255, 255)), "Backdrop");
        var style = TextStyle(fontSize: 12);
        style.ColorRuns = [new LayerTextColorRun { Location = 1, Length = 1, Red = 1, Green = 0, Blue = 0 }];
        var text = RasterLayer(Solid(8, 8, Rgb(0, 0, 0)), "Caption", new PointD(8, 8), style);
        var report = ColorBlindnessSimulationLibrary.AuditTextLayersContrast(
            Snapshot(32, 32, [background, text]));

        var finding = Assert.Single(report.Findings);
        Assert.Equal(2, finding.ColorCount);
        Assert.Equal(Rgb(255, 0, 0), finding.Foreground);
        Assert.Equal(3.9984767707539985, finding.Contrast.Ratio, 9);
        Assert.False(finding.Contrast.PassesAA);
        Assert.True(finding.Contrast.PassesLargeTextAA);
        Assert.False(finding.IsLargeText);
        Assert.False(finding.PassesRequirement);
        Assert.Equal(1, report.FailCount);
        Assert.False(report.AllPass);
    }

    [Fact]
    public void TextWithNoBackdropFallsBackToTheRequestedPlate()
    {
        var text = RasterLayer(Solid(8, 8, Rgb(255, 255, 255)), "Caption", PointD.Zero,
            TextStyle(fontSize: 12, red: 255, green: 255, blue: 255));
        var report = ColorBlindnessSimulationLibrary.AuditTextLayersContrast(
            Snapshot(16, 16, [text]), Rgb(0, 0, 0));

        var finding = Assert.Single(report.Findings);
        Assert.False(finding.HasMeasuredBackdrop);
        Assert.Equal(Rgb(0, 0, 0), finding.Background);
        Assert.Equal(Rgb(0, 0, 0), report.FallbackBackground);
        Assert.Equal(21.0, finding.Contrast.Ratio, 9);
    }

    [Fact]
    public void WhiteOnWhiteFallsBackAndFailsWithTheDefaultPlate()
    {
        var text = RasterLayer(Solid(8, 8, Rgb(255, 255, 255)), "Caption", PointD.Zero,
            TextStyle(fontSize: 12, red: 255, green: 255, blue: 255));
        var report = ColorBlindnessSimulationLibrary.AuditTextLayersContrast(Snapshot(16, 16, [text]));

        var finding = Assert.Single(report.Findings);
        Assert.False(finding.HasMeasuredBackdrop);
        Assert.Equal(Rgb(255, 255, 255), finding.Background);
        Assert.Equal(1.0, finding.Contrast.Ratio, 9);
        Assert.False(finding.PassesRequirement);
        Assert.Equal(1, report.FailCount);
    }

    [Fact]
    public void AProjectWithoutTextAuditsCleanWithNoFindings()
    {
        var document = EditorDocument.Create(24, 18);

        var report = ColorBlindnessSimulationLibrary.AuditTextLayersContrast(document.Snapshot);

        Assert.Empty(report.Findings);
        Assert.Equal(0, report.TextLayerCount);
        Assert.True(report.AllPass);
        Assert.Null(report.MinimumRatio);
        Assert.Null(report.WorstFinding);
        Assert.Equal(Rgb(255, 255, 255), report.FallbackBackground);
    }

    [Fact]
    public void HiddenTextLayersAreAuditedAndReportedHidden()
    {
        var background = RasterLayer(Solid(32, 32, Rgb(0, 0, 0)), "Backdrop");
        var text = RasterLayer(Solid(8, 8, Rgb(255, 255, 255)), "Caption", new PointD(8, 8),
            TextStyle(fontSize: 24, red: 255, green: 255, blue: 255), visible: false);
        var report = ColorBlindnessSimulationLibrary.AuditTextLayersContrast(
            Snapshot(32, 32, [background, text]));

        var finding = Assert.Single(report.Findings);
        Assert.False(finding.IsVisible);
        Assert.True(finding.HasMeasuredBackdrop);
        Assert.Equal(21.0, finding.Contrast.Ratio, 9);
    }

    [Fact]
    public void TypeSizeIsConvertedToPointsBeforeTheLargeTextRuleApplies()
    {
        var background = RasterLayer(Solid(32, 32, Rgb(0, 0, 0)), "Backdrop");
        var at72 = RasterLayer(Solid(4, 4, Rgb(255, 255, 255)), "Caption", new PointD(8, 8),
            TextStyle(fontSize: 17, red: 255, green: 255, blue: 255), visible: true);
        var at144 = RasterLayer(Solid(4, 4, Rgb(255, 255, 255)), "Caption144", new PointD(12, 12),
            TextStyle(fontSize: 36, red: 255, green: 255, blue: 255), visible: true);

        var report = ColorBlindnessSimulationLibrary.AuditTextLayersContrast(
            Snapshot(32, 32, [background, at72, at144], resolution: 144));

        Assert.Equal(8.5, report.Findings[0].FontSizePoints, 9);
        Assert.False(report.Findings[0].IsLargeText);
        Assert.Equal(18.0, report.Findings[1].FontSizePoints, 9);
        Assert.True(report.Findings[1].IsLargeText);
    }

    [Fact]
    public void ABoldFaceLowersTheLargeTextThresholdToFourteenPoints()
    {
        var background = RasterLayer(Solid(32, 32, Rgb(0, 0, 0)), "Backdrop");
        var bold = RasterLayer(Solid(4, 4, Rgb(255, 255, 255)), "Bold", new PointD(8, 8),
            TextStyle(fontSize: 15, face: "Segoe UI Semibold", red: 255, green: 255, blue: 255));
        var regular = RasterLayer(Solid(4, 4, Rgb(255, 255, 255)), "Regular", new PointD(12, 12),
            TextStyle(fontSize: 15, red: 255, green: 255, blue: 255));

        var report = ColorBlindnessSimulationLibrary.AuditTextLayersContrast(Snapshot(32, 32, [background, bold, regular]));

        Assert.True(report.Findings[0].IsBold);
        Assert.True(report.Findings[0].IsLargeText);
        Assert.False(report.Findings[1].IsBold);
        Assert.False(report.Findings[1].IsLargeText);
    }

    [Fact]
    public void TheAuditRefusesANullProjectAndAnInvalidFallback()
    {
        Assert.Throws<ArgumentNullException>(() => ColorBlindnessSimulationLibrary.AuditTextLayersContrast(null!));
        Assert.Throws<ArgumentException>(() => ColorBlindnessSimulationLibrary.AuditTextLayersContrast(
            EditorDocument.Create(8, 8).Snapshot, new ColorRgba(-0.1, 0, 0)));
    }

    [Fact]
    public void TheAuditReadsARealRasterizedTextLayer()
    {
        var document = EditorDocument.Create(96, 48);
        var text = document.AddTextLayer(new LayerTextStyle
        {
            Content = "QC",
            FontName = "Segoe UI",
            FontSize = 24,
            Red = 0,
            Green = 0,
            Blue = 0,
            Alignment = TextAlignment.Left,
            Tracking = 0,
            Leading = 0,
        }, new PointD(8, 8));
        Assert.NotNull(text);

        var finding = Assert.Single(ColorBlindnessSimulationLibrary.AuditTextLayersContrast(document.Snapshot).Findings);

        Assert.True(finding.HasMeasuredBackdrop);
        Assert.Equal(21.0, finding.Contrast.Ratio, 9);
        Assert.Equal(Rgb(255, 255, 255), finding.Background);
    }

    // --- Preview layer: one Undo, a valid manifest, exact pixels ---

    [Fact]
    public void ThePreviewIsOneUndoableLayerThatMakesAValidManifest()
    {
        var document = EditorDocument.Create(16, 16);
        var source = document.ImportImage(Quadrants(), "Source");
        int beforeLayers = document.LayerCount;
        Assert.True(document.CanUndo);

        var preview = ColorBlindnessSimulationLibrary.CreateSimulationPreviewLayer(
            document, source.Id, ColorVisionMode.Protanopia, 1);

        Assert.NotNull(preview);
        Assert.Equal(beforeLayers + 1, document.LayerCount);
        Assert.Equal(source.Id, preview.SourceLayerId);
        Assert.Equal(ColorVisionMode.Protanopia, preview.Mode);
        Assert.Equal(1.0, preview.Severity, 9);
        Assert.Equal(16, preview.Width);
        Assert.Equal(16, preview.Height);
        Assert.StartsWith(ColorBlindnessSimulationLibrary.PreviewLayerNamePrefix, preview.LayerName);

        var layer = Assert.Single(document.Snapshot.Manifest.Layers, candidate => candidate.Id == preview.LayerId);
        Assert.Null(layer.Text);
        Assert.True(layer.IsVisible);
        Assert.Equal(1.0, layer.OpacityOrOne, 9);
        Assert.Equal(LayerBlendMode.Normal, layer.BlendMode);
        Assert.Equal(source.Transform.Origin, layer.Transform.Origin);
        Assert.Equal(source.Transform.Size, layer.Transform.Size);
        Assert.Equal(source.Transform.Rotation, layer.Transform.Rotation);
        Assert.Equal(source.Transform.FlipX, layer.Transform.FlipX);
        Assert.Equal(source.Transform.FlipY, layer.Transform.FlipY);

        var expected = new Surface(16, 16);
        ColorBlindnessSimulationLibrary.SimulateColorVisionRgba(
            Quadrants().Pixels, expected.Pixels, 16, 16, ColorVisionMode.Protanopia, 1);
        Assert.Equal(expected.Pixels, document.Snapshot.Images[preview.LayerId].Pixels);

        var validation = Record.Exception(() => ProjectValidator.Validate(document.Snapshot.Manifest));
        Assert.Null(validation);

        Assert.True(document.Undo());
        Assert.Equal(beforeLayers, document.LayerCount);
        Assert.DoesNotContain(document.Snapshot.Manifest.Layers, candidate => candidate.Id == preview.LayerId);
        Assert.False(document.Snapshot.Images.ContainsKey(preview.LayerId));
    }

    [Fact]
    public void ASeverityZeroPreviewIsTheSourcePictureUnchanged()
    {
        var document = EditorDocument.Create(16, 16);
        var source = document.ImportImage(Quadrants(), "Source");

        var preview = ColorBlindnessSimulationLibrary.CreateSimulationPreviewLayer(
            document, source.Id, ColorVisionMode.Achromatopsia, 0);

        Assert.NotNull(preview);
        Assert.Equal(document.Snapshot.Images[source.Id].Pixels, document.Snapshot.Images[preview.LayerId].Pixels);
    }

    [Fact]
    public void ThePreviewRefusesAnUnknownLayerWithoutTouchingHistory()
    {
        var document = EditorDocument.Create(16, 16);
        Guid history = document.CurrentHistoryId;
        int layers = document.LayerCount;

        Assert.Null(ColorBlindnessSimulationLibrary.CreateSimulationPreviewLayer(
            document, Guid.NewGuid(), ColorVisionMode.Deuteranopia, 1));
        Assert.Equal(history, document.CurrentHistoryId);
        Assert.Equal(layers, document.LayerCount);
    }

    [Fact]
    public void ThePreviewRefusesAFolderWithoutTouchingHistory()
    {
        var document = EditorDocument.Create(16, 16);
        var folder = document.GroupLayers(document.Snapshot.Manifest.Layers[0].Id);
        Assert.NotNull(folder);
        Guid history = document.CurrentHistoryId;
        int layers = document.LayerCount;

        Assert.Null(ColorBlindnessSimulationLibrary.CreateSimulationPreviewLayer(
            document, folder.Id, ColorVisionMode.Tritanopia, 0.5));
        Assert.Equal(history, document.CurrentHistoryId);
        Assert.Equal(layers, document.LayerCount);
    }

    [Fact]
    public void ThePreviewRefusesAnUnknownModeAndAnIllegalSeverityBeforeWriting()
    {
        var document = EditorDocument.Create(8, 8);
        var source = document.Snapshot.Manifest.Layers[0];
        Guid history = document.CurrentHistoryId;

        Assert.Throws<ArgumentException>(() => ColorBlindnessSimulationLibrary.CreateSimulationPreviewLayer(
            document, source.Id, "deuteranomaly"));
        Assert.Throws<ArgumentOutOfRangeException>(() => ColorBlindnessSimulationLibrary.CreateSimulationPreviewLayer(
            document, source.Id, ColorVisionMode.Protanopia, 1.5));
        Assert.Throws<ArgumentOutOfRangeException>(() => ColorBlindnessSimulationLibrary.CreateSimulationPreviewLayer(
            document, source.Id, ColorVisionMode.Protanopia, double.NaN));
        Assert.Throws<ArgumentNullException>(() => ColorBlindnessSimulationLibrary.CreateSimulationPreviewLayer(
            null!, source.Id, ColorVisionMode.Protanopia));
        Assert.Equal(history, document.CurrentHistoryId);
    }
}
