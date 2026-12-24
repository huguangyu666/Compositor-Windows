using System.Globalization;
using System.Text;
using Compositor.Core;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// The film-LUT engine: the standard <c>.cube</c> reader (metadata, ordering, domain, trilinear
/// evaluation and its exactness/monotonicity), the six baked cinema looks (each one changes the
/// picture and no two agree), the layer operation's non-destructive copy, strength blending,
/// single-step undo and the defenses that keep a malformed file from touching a document.
/// </summary>
public sealed class FilmLutLibraryTests
{
    // --- The standard .cube reader ---

    [Fact]
    public void ParsesSizeTitleDomainAndEntryCount()
    {
        var lut = CubeLut3D.Parse(IdentityCube(3));

        Assert.Equal(3, lut.Size);
        Assert.Equal("Identity", lut.Title);
        Assert.Equal(27, lut.EntryCount);
        Assert.Equal(0.0, lut.DomainMinRed);
        Assert.Equal(1.0, lut.DomainMaxBlue);
        Assert.Equal("CubeLut3D(3x3x3, Identity)", lut.ToString());
    }

    [Fact]
    public void ParsesCommentsTabsAndWindowsLineEndings()
    {
        var text = string.Join("\r\n",
            "# written by a grading app",
            "TITLE \"Tabbed\"",
            "\tLUT_3D_SIZE\t2",
            "DOMAIN_MIN\t0\t0\t0",
            "DOMAIN_MAX\t1\t1\t1",
            "\t# a comment between the fields",
            "0 0 0            # black",
            "1 0 0",
            "0 1 0",
            "1 1 0",
            "0 0 1",
            "1 0 1",
            "0 1 1",
            "1 1 1");

        var lut = CubeLut3D.Parse("\uFEFF" + text);

        Assert.Equal(2, lut.Size);
        Assert.Equal("Tabbed", lut.Title);
        AssertSameColor((1, 1, 1), lut.Evaluate(1, 1, 1));
    }

    [Fact]
    public void RedIsTheFastestAxisThenGreenThenBlue()
    {
        // A table that scales each axis by a different amount is enough to prove the node order:
        // reading the file in the wrong order would move the red output onto another channel.
        var text = Cube(
            (0, 0, 0), (0.5, 0, 0),
            (0, 0.25, 0), (0.5, 0.25, 0),
            (0, 0, 0.125), (0.5, 0, 0.125),
            (0, 0.25, 0.125), (0.5, 0.25, 0.125));

        var lut = CubeLut3D.Parse(text);

        AssertSameColor((0.5, 0.0, 0.0), lut.Evaluate(1, 0, 0));
        AssertSameColor((0.0, 0.25, 0.0), lut.Evaluate(0, 1, 0));
        AssertSameColor((0.0, 0.0, 0.125), lut.Evaluate(0, 0, 1));
        AssertSameColor((0.5, 0.25, 0.0), lut.Evaluate(1, 1, 0));
        AssertSameColor((0.0, 0.25, 0.125), lut.Evaluate(0, 1, 1));
        AssertSameColor((0.5, 0.25, 0.125), lut.Evaluate(1, 1, 1));
    }

    [Fact]
    public void ParsesTheSharedInputRangeSpelling()
    {
        var lut = CubeLut3D.Parse(string.Join('\n',
            "LUT_3D_SIZE 2",
            "LUT_3D_INPUT_RANGE 0 2",
            "0 0 0",
            "1 0 0",
            "0 1 0",
            "1 1 0",
            "0 0 1",
            "1 0 1",
            "0 1 1",
            "1 1 1"));

        Assert.Equal(2.0, lut.DomainMaxBlue);
        AssertSameColor((0.5, 0.5, 0.5), lut.Evaluate(1, 1, 1));
    }

    [Fact]
    public void DomainLinesMapTheInputRange()
    {
        var lut = CubeLut3D.Parse(string.Join('\n',
            "TITLE \"Halved\"",
            "LUT_3D_SIZE 2",
            "DOMAIN_MIN 0 0 0",
            "DOMAIN_MAX 2 2 2",
            "0 0 0",
            "1 0 0",
            "0 1 0",
            "1 1 0",
            "0 0 1",
            "1 0 1",
            "0 1 1",
            "1 1 1"));

        Assert.Equal(2.0, lut.DomainMaxGreen);
        // Input 1 is the middle of a 0–2 domain, so the identity table reads half its top value.
        AssertSameColor((0.5, 0.5, 0.5), lut.Evaluate(1, 1, 1));
        AssertSameColor((1, 1, 1), lut.Evaluate(2, 2, 2));
        AssertSameColor((0, 0, 0), lut.Evaluate(0, 0, 0));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   \n# only comments\n")]
    [InlineData("LUT_3D_SIZE 2\n")]
    [InlineData("0 0 0\n1 1 1\n")]
    [InlineData("LUT_1D_SIZE 4\n0\n0\n1\n1\n")]
    [InlineData("LUT_3D_SIZE 1\n0 0 0\n")]
    [InlineData("LUT_3D_SIZE 300\n")]
    [InlineData("LUT_3D_SIZE 2\n0 0 0\n0 0\n")]
    [InlineData("LUT_3D_SIZE 2\nFOO 1 2 3\n0 0 0\n")]
    [InlineData("LUT_3D_SIZE 2\n0 0 0\n0 0 0\n0 0 0\n0 0 0\n0 0 0\n0 0 0\n0 0 0\n0 0 0\n0 0 0\n")]
    [InlineData("LUT_3D_SIZE 2\n0 0 NaN\n0 0 0\n0 0 0\n0 0 0\n0 0 0\n0 0 0\n0 0 0\n0 0 0\n")]
    [InlineData("LUT_3D_SIZE 2\nDOMAIN_MIN 1 0 0\nDOMAIN_MAX 0 1 1\n0 0 0\n1 0 0\n0 1 0\n1 1 0\n0 0 1\n1 0 1\n0 1 1\n1 1 1\n")]
    [InlineData("LUT_3D_SIZE 2\nLUT_3D_SIZE 3\n")]
    [InlineData("LUT_3D_SIZE 2\nDOMAIN_MIN 0 0 0\nDOMAIN_MIN 0 0 0\n")]
    public void MalformedCubeTextIsRejected(string text) =>
        Assert.IsAssignableFrom<FormatException>(Assert.Throws<CubeLutFormatException>(() => CubeLut3D.Parse(text)));

    [Fact]
    public void ParseReportsTheLineThatFailed()
    {
        var error = Assert.Throws<CubeLutFormatException>(() => CubeLut3D.Parse(string.Join('\n',
            "TITLE \"Broken\"",
            "LUT_3D_SIZE 2",
            "0 0 0",
            "not-a-number 0 0")));

        Assert.Equal(4, error.LineNumber);
        Assert.Contains("Line 4", error.Message);
    }

    [Fact]
    public void ParseRejectsNull() =>
        Assert.Throws<ArgumentNullException>(() => CubeLut3D.Parse(null!));

    [Fact]
    public void LoadReportsMissingAndBlankPaths()
    {
        Assert.Throws<ArgumentException>(() => CubeLut3D.Load("   "));
        Assert.Throws<FileNotFoundException>(() =>
            CubeLut3D.Load(Path.Combine(Path.GetTempPath(), "missing-" + Guid.NewGuid().ToString("N") + ".cube")));
    }

    // --- Trilinear evaluation ---

    [Fact]
    public void IdentityCubeEvaluatesWithoutError()
    {
        var lut = CubeLut3D.Parse(IdentityCube(2));

        foreach (var value in new[] { 0.0, 0.125, 0.25, 0.5, 0.625, 0.75, 1.0 })
        {
            var color = lut.Evaluate(value, 1 - value, value / 2);
            AssertClose(value, color.Red);
            AssertClose(1 - value, color.Green);
            AssertClose(value / 2, color.Blue);
        }
    }

    [Fact]
    public void IdentityCubeRoundTripsPremultipliedPixelsExactly()
    {
        var source = PremultipliedAlphaRamp(17, 3);

        var graded = CubeLut3D.Parse(IdentityCube(2)).Apply(source, 1);

        Assert.NotSame(source, graded);
        AssertSamePixels(source, graded);
    }

    [Fact]
    public void TrilinearInterpolationIsExactForALinearTable()
    {
        var lut = CubeLut3D.Parse(IdentityCube(2));

        // Between two nodes of a straight line the interpolant has to reproduce the line exactly.
        var color = lut.Evaluate(0.3, 0.6, 0.9);
        AssertClose(0.3, color.Red, 1e-12);
        AssertClose(0.6, color.Green, 1e-12);
        AssertClose(0.9, color.Blue, 1e-12);
    }

    [Fact]
    public void TrilinearInterpolationIsMonotonicAlongEveryAxis()
    {
        // A strictly increasing per-channel table; trilinear interpolation of it cannot sag.
        int size = 5;
        var builder = new StringBuilder("LUT_3D_SIZE ").Append(size).Append('\n');
        for (int b = 0; b < size; b++)
        {
            for (int g = 0; g < size; g++)
            {
                for (int r = 0; r < size; r++)
                {
                    builder.Append(Format(Curve(r, size))).Append(' ')
                        .Append(Format(Curve(g, size))).Append(' ')
                        .Append(Format(Curve(b, size))).Append('\n');
                }
            }
        }
        var lut = CubeLut3D.Parse(builder.ToString());

        foreach (var axis in new[] { 0, 1, 2 })
        {
            double previous = double.NegativeInfinity;
            for (int step = 0; step <= 100; step++)
            {
                double value = step / 100.0;
                var color = axis switch
                {
                    0 => lut.Evaluate(value, 0.42, 0.17),
                    1 => lut.Evaluate(0.42, value, 0.17),
                    _ => lut.Evaluate(0.42, 0.17, value),
                };
                double sample = axis switch
                {
                    0 => color.Red,
                    1 => color.Green,
                    _ => color.Blue,
                };
                Assert.True(sample >= previous - 1e-12, $"axis {axis} fell from {previous} to {sample} at {value}.");
                previous = sample;
            }
        }
    }

    [Fact]
    public void EvaluateClampsOutsideTheDomain()
    {
        var lut = CubeLut3D.Parse(IdentityCube(2));

        AssertSameColor(lut.Evaluate(0, 0.5, 1), lut.Evaluate(-2, 0.5, 3));
        AssertSameColor((0, 0.5, 1), lut.Evaluate(-2, 0.5, 3));
    }

    [Fact]
    public void BakedTableSurvivesCubeTextRoundTrip()
    {
        var surface = Gradient(24, 16);
        foreach (var preset in FilmLutLibrary.All)
        {
            var baked = FilmLutLibrary.Preset(preset);
            var reparsed = CubeLut3D.Parse(baked.ToCubeText());

            Assert.Equal(baked.Size, reparsed.Size);
            AssertSamePixels(baked.Apply(surface), reparsed.Apply(surface));

            var sample = baked.Evaluate(0.31, 0.62, 0.83);
            var other = reparsed.Evaluate(0.31, 0.62, 0.83);
            AssertClose(sample.Red, other.Red, 1e-5);
            AssertClose(sample.Green, other.Green, 1e-5);
            AssertClose(sample.Blue, other.Blue, 1e-5);
        }
    }

    // --- The six cinema looks ---

    [Fact]
    public void CatalogListsSixStableLooksInDeclarationOrder()
    {
        Assert.Equal(6, FilmLutLibrary.All.Count);
        Assert.Equal(
            new[]
            {
                FilmLutPreset.Kodak2383,
                FilmLutPreset.TealOrangeBlockbuster,
                FilmLutPreset.BleachedNoir,
                FilmLutPreset.BloodCrimsonComic,
                FilmLutPreset.CyberpunkNeon,
                FilmLutPreset.WarmGoldenHour,
            },
            FilmLutLibrary.All);
        Assert.Equal(
            new[] { "Kodak2383", "TealOrangeBlockbuster", "BleachedNoir", "BloodCrimsonComic", "CyberpunkNeon", "WarmGoldenHour" },
            FilmLutLibrary.All.Select(preset => preset.ToString()).ToArray());
    }

    [Fact]
    public void EveryLookCarriesCompleteMetadata()
    {
        foreach (var preset in FilmLutLibrary.All)
        {
            Assert.False(string.IsNullOrWhiteSpace(FilmLutLibrary.DisplayName(preset)));
            Assert.False(string.IsNullOrWhiteSpace(FilmLutLibrary.Description(preset)));
            Assert.True(FilmLutLibrary.Description(preset).Length >= 40);
            Assert.EndsWith(".", FilmLutLibrary.Description(preset));

            var lut = FilmLutLibrary.Preset(preset);
            Assert.Equal(FilmLutLibrary.PresetGridSize, lut.Size);
            Assert.Equal(lut.Size * lut.Size * lut.Size, lut.EntryCount);
            Assert.Same(lut, FilmLutLibrary.Preset(preset));
        }
        Assert.Equal(FilmLutLibrary.All.Count,
            FilmLutLibrary.All.Select(FilmLutLibrary.DisplayName).Distinct(StringComparer.Ordinal).Count());
    }

    [Theory]
    [InlineData("Kodak2383", FilmLutPreset.Kodak2383)]
    [InlineData("kodak_2383", FilmLutPreset.Kodak2383)]
    [InlineData("Kodak 2383", FilmLutPreset.Kodak2383)]
    [InlineData("teal-orange-blockbuster", FilmLutPreset.TealOrangeBlockbuster)]
    [InlineData("Teal & Orange Blockbuster", FilmLutPreset.TealOrangeBlockbuster)]
    [InlineData("  BLEACHED NOIR  ", FilmLutPreset.BleachedNoir)]
    [InlineData("blood crimson comic", FilmLutPreset.BloodCrimsonComic)]
    [InlineData("Cyberpunk_Neon", FilmLutPreset.CyberpunkNeon)]
    [InlineData("WarmGoldenHour", FilmLutPreset.WarmGoldenHour)]
    public void TryParsePresetAcceptsNamesIdsAndDisplaySpellings(string text, FilmLutPreset expected)
    {
        Assert.True(FilmLutLibrary.TryParsePreset(text, out var preset));
        Assert.Equal(expected, preset);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("vintage super 8")]
    public void TryParsePresetRejectsUnknownNames(string? text)
    {
        Assert.False(FilmLutLibrary.TryParsePreset(text, out _));
    }

    [Fact]
    public void EveryPresetChangesThePlate()
    {
        foreach (var preset in FilmLutLibrary.All)
        {
            var document = Document();
            var before = Render(document);
            var id = PlateId(document);

            var copy = FilmLutLibrary.ApplyPresetLut(document, id, preset);

            Assert.NotNull(copy);
            var after = Render(document);
            Assert.Equal(before.Width, after.Width);
            Assert.Equal(before.Height, after.Height);
            int differing = 0;
            for (int index = 0; index < after.Pixels.Length; index += 4)
            {
                Assert.Equal(255, after.Pixels[index + 3]);
                if (before.Pixels[index] != after.Pixels[index]
                    || before.Pixels[index + 1] != after.Pixels[index + 1]
                    || before.Pixels[index + 2] != after.Pixels[index + 2]) differing++;
            }
            Assert.True(differing > 0, $"{preset} left the picture untouched.");
        }
    }

    [Fact]
    public void AllSixPresetsRenderDifferentlyFromEachOther()
    {
        var frames = new Dictionary<FilmLutPreset, Surface>();
        foreach (var preset in FilmLutLibrary.All)
        {
            var document = Document();
            Assert.NotNull(FilmLutLibrary.ApplyPresetLut(document, PlateId(document), preset, strength: 1));
            frames[preset] = Render(document);
        }

        foreach (var left in FilmLutLibrary.All)
        {
            foreach (var right in FilmLutLibrary.All)
            {
                if (left >= right) continue;
                int differing = Differing(frames[left], frames[right]);
                Assert.True(differing > 32, $"{left} and {right} render almost the same ({differing} differing pixels).");
            }
        }
    }

    [Fact]
    public void BleachedNoirDrainsTheColor()
    {
        var reference = Document();
        var source = Render(reference);
        var noir = Document();
        FilmLutLibrary.ApplyPresetLut(noir, PlateId(noir), FilmLutPreset.BleachedNoir, strength: 1);

        Assert.True(MeanChroma(Render(noir)) < MeanChroma(source) * 0.75,
            "Bleach bypass did not drain the color.");
    }

    [Fact]
    public void TealOrangeKeepsShadowsCoolAndHighlightsWarm()
    {
        var document = EditorDocument.Create(64, 36);
        var ramp = new Surface(64, 36);
        for (int y = 0; y < 36; y++)
        {
            for (int x = 0; x < 64; x++)
            {
                byte level = (byte)(x < 32 ? 34 : 224);
                int index = y * ramp.Stride + x * 4;
                ramp.Pixels[index] = level;
                ramp.Pixels[index + 1] = level;
                ramp.Pixels[index + 2] = level;
                ramp.Pixels[index + 3] = 255;
            }
        }
        var imported = document.ImportImage(ramp, "Ramp");

        Assert.NotNull(FilmLutLibrary.ApplyPresetLut(document, imported.Id,
            FilmLutPreset.TealOrangeBlockbuster, strength: 1));
        var frame = Render(document);

        var shadow = Pixel(frame, 8, 18);
        var highlight = Pixel(frame, 56, 18);
        Assert.True(shadow.B > shadow.R, $"shadow ({shadow.R},{shadow.G},{shadow.B}) is not cool.");
        Assert.True(highlight.R > highlight.B, $"highlight ({highlight.R},{highlight.G},{highlight.B}) is not warm.");
    }

    // --- Strength blending ---

    [Fact]
    public void StrengthZeroIsAnExactCopyOfTheSource()
    {
        var document = Document();
        var id = PlateId(document);
        var source = document.Snapshot.Images[id];
        var before = Render(document);

        var copy = FilmLutLibrary.ApplyPresetLut(document, id, FilmLutPreset.CyberpunkNeon, strength: 0);

        Assert.NotNull(copy);
        AssertSamePixels(source, document.Snapshot.Images[copy!.Id]);
        AssertSamePixels(before, Render(document));
    }

    [Fact]
    public void StrengthOneIsTheLutInFull()
    {
        var document = Document();
        var id = PlateId(document);
        var source = document.Snapshot.Images[id];

        var copy = FilmLutLibrary.ApplyPresetLut(document, id, FilmLutPreset.Kodak2383, strength: 1)!;

        AssertSamePixels(FilmLutLibrary.Preset(FilmLutPreset.Kodak2383).Apply(source, 1),
            document.Snapshot.Images[copy.Id]);
    }

    [Fact]
    public void PartialStrengthLiesBetweenTheEndpoints()
    {
        var source = Gradient(48, 24);
        var lut = FilmLutLibrary.Preset(FilmLutPreset.WarmGoldenHour);

        var none = lut.Apply(source, 0);
        var half = lut.Apply(source, 0.5);
        var full = lut.Apply(source, 1);

        for (int index = 0; index < source.Pixels.Length; index += 4)
        {
            for (int channel = 0; channel < 3; channel++)
            {
                int low = Math.Min(none.Pixels[index + channel], full.Pixels[index + channel]);
                int high = Math.Max(none.Pixels[index + channel], full.Pixels[index + channel]);
                Assert.InRange(half.Pixels[index + channel], low, high);
            }
            Assert.Equal(none.Pixels[index + 3], half.Pixels[index + 3]);
            Assert.Equal(none.Pixels[index + 3], full.Pixels[index + 3]);
        }
    }

    [Fact]
    public void StrengthIsClampedAndMustBeFinite()
    {
        var document = Document();
        var id = PlateId(document);

        var over = FilmLutLibrary.ApplyPresetLut(document, id, FilmLutPreset.CyberpunkNeon, strength: 4);
        Assert.NotNull(over);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            FilmLutLibrary.ApplyPresetLut(document, id, FilmLutPreset.CyberpunkNeon, strength: double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            FilmLutLibrary.ApplyPresetLut(document, id, "Cyberpunk Neon", strength: double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            FilmLutLibrary.Preset(FilmLutPreset.CyberpunkNeon).Apply(Gradient(4, 4), double.NaN));
    }

    [Fact]
    public void PartialAlphaIsPreservedAndStaysPremultiplied()
    {
        var source = PremultipliedAlphaRamp(16, 4);
        var graded = FilmLutLibrary.Preset(FilmLutPreset.BloodCrimsonComic).Apply(source, 1);

        for (int index = 0; index < source.Pixels.Length; index += 4)
        {
            byte alpha = source.Pixels[index + 3];
            Assert.Equal(alpha, graded.Pixels[index + 3]);
            for (int channel = 0; channel < 3; channel++)
            {
                Assert.True(graded.Pixels[index + channel] <= alpha,
                    $"channel {channel} of pixel {index / 4} exceeds its alpha ({graded.Pixels[index + channel]} > {alpha}).");
            }
        }
    }

    // --- The layer operation ---

    [Fact]
    public void PresetGradeCreatesOneSelectedCopyAboveTheTarget()
    {
        var document = Document();
        var id = PlateId(document);
        int before = document.LayerCount;

        var copy = FilmLutLibrary.ApplyPresetLut(document, id, FilmLutPreset.Kodak2383);

        Assert.NotNull(copy);
        Assert.Equal(before + 1, document.LayerCount);
        Assert.Equal(copy!.Id, document.Snapshot.Manifest.ActiveLayerId);
        Assert.True(copy.IsVisible);
        Assert.Equal(1.0, copy.Opacity);
        Assert.Equal(LayerBlendMode.Normal, copy.BlendMode);
        Assert.StartsWith("Plate - Kodak 2383", copy.Name);
        Assert.True(copy.ParentId is null);

        var layers = document.Snapshot.Manifest.Layers;
        Assert.Equal(layers.FindIndex(layer => layer.Id == id) + 1, layers.FindIndex(layer => layer.Id == copy.Id));
        ProjectValidator.Validate(document.Snapshot.Manifest);
    }

    [Fact]
    public void GradeLeavesTheSourceSurfaceUntouched()
    {
        var document = Document();
        var id = PlateId(document);
        var source = document.Snapshot.Images[id];
        var pixels = (byte[])source.Pixels.Clone();

        var copy = FilmLutLibrary.ApplyPresetLut(document, id, FilmLutPreset.TealOrangeBlockbuster)!;

        Assert.Same(source, document.Snapshot.Images[id]);
        Assert.Equal(pixels, source.Pixels);
        Assert.NotSame(source, document.Snapshot.Images[copy.Id]);
    }

    [Fact]
    public void GradeIsOneUndoStep()
    {
        var document = Document();
        var id = PlateId(document);
        var source = document.Snapshot.Images[id];
        int layersBefore = document.LayerCount;
        int imagesBefore = document.Snapshot.Images.Count;

        var copy = FilmLutLibrary.ApplyPresetLut(document, id, FilmLutPreset.WarmGoldenHour)!;

        Assert.True(document.Undo());
        Assert.Equal(layersBefore, document.LayerCount);
        Assert.Equal(imagesBefore, document.Snapshot.Images.Count);
        Assert.DoesNotContain(document.Snapshot.Manifest.Layers, layer => layer.Id == copy.Id);
        Assert.Same(source, document.Snapshot.Images[id]);
        Assert.True(document.CanRedo);
    }

    [Fact]
    public void GradeCopiesPlacementParentOpacityBlendAndMask()
    {
        var document = EditorDocument.Create(80, 40);
        var imported = document.ImportImage(Gradient(20, 12), "Plate");
        Assert.NotNull(document.GroupLayers(imported.Id));
        var parentId = document.Snapshot.Manifest.Layers.Single(layer => layer.Id == imported.Id).ParentId;
        Assert.NotNull(parentId);
        Assert.True(document.MoveLayerBy(imported.Id, 6, 3));
        Assert.True(document.SetOpacity(imported.Id, 0.8));
        Assert.True(document.SetBlendMode(imported.Id, LayerBlendMode.Multiply));

        var mask = new MaskSurface(20, 12);
        for (int index = 0; index < mask.Pixels.Length; index++) mask.Pixels[index] = (byte)(index % 255);
        Assert.True(document.AddRasterMask(imported.Id, mask));
        var target = document.Snapshot.Manifest.Layers.Single(layer => layer.Id == imported.Id);

        var copy = FilmLutLibrary.ApplyPresetLut(document, imported.Id, FilmLutPreset.BleachedNoir)!;

        Assert.Equal(target.Transform, copy.Transform);
        Assert.Equal(target.ParentId, copy.ParentId);
        Assert.Equal(target.Opacity, copy.Opacity);
        Assert.Equal(target.BlendMode, copy.BlendMode);
        Assert.Equal(target.MaskEnabled, copy.MaskEnabled);
        Assert.Equal(target.MaskLinked, copy.MaskLinked);
        Assert.Equal(target.MaskPlacement, copy.MaskPlacement);
        Assert.Equal(target.MaskFile is not null, copy.MaskFile is not null);
        AssertSameMask(mask, document.Snapshot.Masks[copy.Id]);
        ProjectValidator.Validate(document.Snapshot.Manifest);
    }

    [Fact]
    public void GradeRefusesLayersThatCannotBeBaked()
    {
        var document = Document();
        var id = PlateId(document);

        Assert.Null(FilmLutLibrary.ApplyPresetLut(document, Guid.NewGuid(), FilmLutPreset.Kodak2383));
        Assert.Null(FilmLutLibrary.ApplyPresetLut(document, id, "not a look"));

        var adjustment = document.AddAdjustment(AdjustmentKind.Exposure);
        Assert.Null(FilmLutLibrary.ApplyPresetLut(document, adjustment.Id, FilmLutPreset.Kodak2383));

        Assert.NotNull(FilmLutLibrary.ApplyPresetLut(document, id, FilmLutPreset.Kodak2383));
    }

    [Fact]
    public void GradeRefusesAFolder()
    {
        var document = Document();
        Assert.NotNull(document.GroupLayers(PlateId(document)));
        var folder = document.Snapshot.Manifest.Layers.Single(layer => layer.IsGroupOrFalse);

        Assert.Null(FilmLutLibrary.ApplyPresetLut(document, folder.Id, FilmLutPreset.Kodak2383));
    }

    [Fact]
    public void GradeRefusesLockedPixels()
    {
        var document = Document();
        var id = PlateId(document);
        Assert.True(document.SetLayerLocks(id, LayerLocks.Pixels));

        Assert.Null(FilmLutLibrary.ApplyPresetLut(document, id, FilmLutPreset.Kodak2383));
        Assert.True(document.SetLayerLocks(id, LayerLocks.None));
        Assert.NotNull(FilmLutLibrary.ApplyPresetLut(document, id, FilmLutPreset.Kodak2383));
    }

    // --- .cube files on disk ---

    [Fact]
    public void ApplyCubeFileGradesACopyAndNamesItAfterTheTitle()
    {
        var document = Document();
        var id = PlateId(document);
        string path = WriteCube("Titled Print", IdentityCube(2));

        var copy = FilmLutLibrary.ApplyCubeFile(document, id, path, strength: 1);

        Assert.NotNull(copy);
        Assert.Contains("Titled Print", copy!.Name);
        AssertSamePixels(document.Snapshot.Images[id], document.Snapshot.Images[copy.Id]);
        ProjectValidator.Validate(document.Snapshot.Manifest);
    }

    [Fact]
    public void ApplyCubeLutGradesWithAnAlreadyParsedTable()
    {
        var document = Document();
        var id = PlateId(document);
        var lut = CubeLut3D.Parse(IdentityCube(2));

        var copy = FilmLutLibrary.ApplyCubeLut(document, id, lut, strength: 1);

        Assert.NotNull(copy);
        Assert.Contains("Identity", copy!.Name);
        AssertSamePixels(document.Snapshot.Images[id], document.Snapshot.Images[copy.Id]);
        Assert.Throws<ArgumentNullException>(() => FilmLutLibrary.ApplyCubeLut(document, id, null!));
    }

    [Fact]
    public void ApplyCubeFileRejectsAMalformedFileWithoutEditing()
    {
        var document = Document();
        var id = PlateId(document);
        int layers = document.LayerCount;
        int images = document.Snapshot.Images.Count;
        string path = WriteCube(null, "LUT_3D_SIZE 2\n0 0 0\n");

        Assert.Throws<CubeLutFormatException>(() => FilmLutLibrary.ApplyCubeFile(document, id, path));

        Assert.Equal(layers, document.LayerCount);
        Assert.Equal(images, document.Snapshot.Images.Count);
    }

    [Fact]
    public void ApplyCubeFileRejectsABlankPath()
    {
        var document = Document();

        Assert.Throws<ArgumentException>(() => FilmLutLibrary.ApplyCubeFile(document, PlateId(document), "  "));
        Assert.Throws<ArgumentNullException>(() => FilmLutLibrary.ApplyCubeFile(null!, PlateId(document), "x.cube"));
    }

    [Fact]
    public void ApplyCubeFileRejectsAMissingFile()
    {
        var document = Document();
        string path = Path.Combine(Path.GetTempPath(), "missing-" + Guid.NewGuid().ToString("N") + ".cube");

        Assert.Throws<FileNotFoundException>(() => FilmLutLibrary.ApplyCubeFile(document, PlateId(document), path));
    }

    // --- Helpers ---

    private static EditorDocument Document()
    {
        var document = EditorDocument.Create(64, 36);
        document.ImportImage(Gradient(64, 36), "Plate");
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

    private static Surface Render(EditorDocument document) => new CanvasCompositor(document.Snapshot).Render();

    private static (byte R, byte G, byte B) Pixel(Surface surface, int x, int y)
    {
        int index = y * surface.Stride + x * 4;
        return (surface.Pixels[index], surface.Pixels[index + 1], surface.Pixels[index + 2]);
    }

    private static double MeanChroma(Surface surface)
    {
        double total = 0;
        int pixels = 0;
        for (int index = 0; index < surface.Pixels.Length; index += 4)
        {
            byte r = surface.Pixels[index], g = surface.Pixels[index + 1], b = surface.Pixels[index + 2];
            total += Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b));
            pixels++;
        }
        return pixels == 0 ? 0 : total / pixels;
    }

    private static int Differing(Surface left, Surface right)
    {
        int count = 0;
        for (int index = 0; index < left.Pixels.Length; index += 4)
        {
            if (left.Pixels[index] != right.Pixels[index]
                || left.Pixels[index + 1] != right.Pixels[index + 1]
                || left.Pixels[index + 2] != right.Pixels[index + 2]) count++;
        }
        return count;
    }

    private static double Curve(int node, int size)
    {
        double value = node / (double)(size - 1);
        return Math.Pow(value, 1.4);
    }

    private static string Format(double value) => value.ToString("0.00000000", CultureInfo.InvariantCulture);

    /// <summary>Standard .cube text for an identity table of the requested size.</summary>
    private static string IdentityCube(int size)
    {
        var builder = new StringBuilder();
        builder.AppendLine("TITLE \"Identity\"");
        builder.AppendLine("# a perfect identity table");
        builder.AppendLine("LUT_3D_SIZE " + size.ToString(CultureInfo.InvariantCulture));
        builder.AppendLine("DOMAIN_MIN 0 0 0");
        builder.AppendLine("DOMAIN_MAX 1 1 1");
        for (int blue = 0; blue < size; blue++)
        {
            for (int green = 0; green < size; green++)
            {
                for (int red = 0; red < size; red++)
                {
                    builder.Append(Format(red / (double)(size - 1))).Append(' ')
                        .Append(Format(green / (double)(size - 1))).Append(' ')
                        .Append(Format(blue / (double)(size - 1))).Append('\n');
                }
            }
        }
        return builder.ToString();
    }

    /// <summary>A size-2 cube from eight explicit RGB triples in red-fastest order.</summary>
    private static string Cube(params (double R, double G, double B)[] entries)
    {
        var builder = new StringBuilder();
        builder.AppendLine("TITLE \"Order Probe\"");
        builder.AppendLine("LUT_3D_SIZE 2");
        foreach (var (red, green, blue) in entries)
        {
            builder.Append(Format(red)).Append(' ').Append(Format(green)).Append(' ').Append(Format(blue)).Append('\n');
        }
        return builder.ToString();
    }

    /// <summary>
    /// Somewhere the tests may write a <c>.cube</c> file: the system temp folder normally, or a
    /// scratch folder beside the test assembly when a locked-down CI sandbox denies it.
    /// </summary>
    private static readonly string ScratchRoot = CreateScratchRoot();

    private static string CreateScratchRoot()
    {
        string[] candidates =
        [
            Path.Combine(Path.GetTempPath(), "compositor-film-lut-tests"),
            Path.Combine(AppContext.BaseDirectory, "film-lut-scratch"),
        ];
        foreach (string candidate in candidates)
        {
            try
            {
                Directory.CreateDirectory(candidate);
                string probe = Path.Combine(candidate, "probe-" + Guid.NewGuid().ToString("N") + ".tmp");
                File.WriteAllText(probe, "probe");
                File.Delete(probe);
                return candidate;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // Try the next candidate.
            }
        }
        throw new InvalidOperationException("No writable scratch directory is available for the film-LUT tests.");
    }

    private static string WriteCube(string? title, string body)
    {
        string path = Path.Combine(ScratchRoot, "look-" + Guid.NewGuid().ToString("N") + ".cube");
        string text = body;
        if (title is not null)
        {
            // Drop the sample's own TITLE line so the header names the look under test.
            text = "TITLE \"" + title + "\"\n" + string.Join('\n', body.Split('\n')
                .Where(line => !line.TrimStart().StartsWith("TITLE", StringComparison.OrdinalIgnoreCase)));
        }
        File.WriteAllText(path, text);
        return path;
    }

    private static void AssertClose(double expected, double actual, double tolerance = 1e-9) =>
        Assert.True(Math.Abs(expected - actual) <= tolerance, $"expected {expected}, got {actual}");

    private static void AssertSameColor((double R, double G, double B) expected, (double R, double G, double B) actual)
    {
        AssertClose(expected.R, actual.R);
        AssertClose(expected.G, actual.G);
        AssertClose(expected.B, actual.B);
    }

    private static void AssertSameMask(MaskSurface expected, MaskSurface actual)
    {
        Assert.Equal(expected.Width, actual.Width);
        Assert.Equal(expected.Height, actual.Height);
        for (int index = 0; index < expected.Pixels.Length; index++)
            Assert.True(expected.Pixels[index] == actual.Pixels[index],
                $"mask pixel {index}: expected {expected.Pixels[index]}, got {actual.Pixels[index]}");
    }

    private static void AssertSamePixels(Surface expected, Surface actual)    {
        Assert.Equal(expected.Width, actual.Width);
        Assert.Equal(expected.Height, actual.Height);
        for (int y = 0; y < expected.Height; y++)
        {
            for (int x = 0; x < expected.Width; x++)
            {
                int expectedIndex = y * expected.Stride + x * 4;
                int actualIndex = y * actual.Stride + x * 4;
                for (int channel = 0; channel < 4; channel++)
                {
                    Assert.True(expected.Pixels[expectedIndex + channel] == actual.Pixels[actualIndex + channel],
                        $"pixel ({x},{y}) channel {channel}: expected {expected.Pixels[expectedIndex + channel]}, "
                        + $"got {actual.Pixels[actualIndex + channel]}");
                }
            }
        }
    }
}
