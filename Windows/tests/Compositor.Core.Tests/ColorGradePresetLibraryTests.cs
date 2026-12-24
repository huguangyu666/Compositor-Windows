using Compositor.Core;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// The studio grade catalog: its contract (eight stable looks, complete metadata, read-only
/// listing), the shape of the adjustment stack each look builds, and the color it actually
/// puts on the canvas.
/// </summary>
public sealed class ColorGradePresetLibraryTests
{
    private static readonly string[] MenuOrder =
    [
        "sin_city_crimson",
        "teal_orange_blockbuster",
        "bleach_bypass_war",
        "neon_noir_night",
        "golden_hour_film",
        "matrix_phosphor_green",
        "wes_pastel_symmetry",
        "moonlight_blue",
    ];

    // --- The catalog itself ---

    [Fact]
    public void AllListsTheEightStudioLooksInMenuOrder()
    {
        Assert.Equal(8, ColorGradePresetLibrary.All.Count);
        Assert.Equal(MenuOrder, ColorGradePresetLibrary.All.Select(preset => preset.Id).ToArray());
        Assert.Equal("sin_city_crimson", ColorGradePresetLibrary.All[0].Id);
        Assert.Same(ColorGradePresetLibrary.All, ColorGradePresetLibrary.All);
    }

    [Fact]
    public void EveryPresetCarriesCompleteAndStableMetadata()
    {
        foreach (var preset in ColorGradePresetLibrary.All)
        {
            Assert.Matches("^[a-z][a-z0-9]*(_[a-z0-9]+)*$", preset.Id);
            Assert.False(string.IsNullOrWhiteSpace(preset.DisplayName));
            Assert.False(string.IsNullOrWhiteSpace(preset.Category));
            Assert.False(string.IsNullOrWhiteSpace(preset.Description));
            Assert.True(preset.Description.Length >= 20, $"{preset.Id} has no real description.");
            Assert.EndsWith(".", preset.Description);
            Assert.Equal(preset, ColorGradePresetLibrary.Find(preset.Id));
        }
        Assert.Equal(ColorGradePresetLibrary.All.Count,
            ColorGradePresetLibrary.All.Select(preset => preset.DisplayName).Distinct().Count());
        Assert.Equal(ColorGradePresetLibrary.All.Count,
            ColorGradePresetLibrary.All.Select(preset => preset.Id).Distinct().Count());
    }

    [Fact]
    public void AllIsReadOnly()
    {
        var list = Assert.IsAssignableFrom<IList<ColorGradePresetLibrary.ColorGradePresetInfo>>(ColorGradePresetLibrary.All);
        Assert.Throws<NotSupportedException>(() => list.Add(
            new ColorGradePresetLibrary.ColorGradePresetInfo("extra", "Extra", "Extra", "No.")));
        Assert.Throws<NotSupportedException>(() => list.Clear());
        Assert.Equal(8, ColorGradePresetLibrary.All.Count);
    }

    [Theory]
    [InlineData("SIN_CITY_CRIMSON", "sin_city_crimson")]
    [InlineData("  teal_orange_blockbuster  ", "teal_orange_blockbuster")]
    [InlineData("Golden_Hour_Film", "golden_hour_film")]
    public void FindResolvesKnownIdsIgnoringCaseAndPadding(string text, string expectedId) =>
        Assert.Equal(expectedId, ColorGradePresetLibrary.Find(text)!.Id);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("vintage_super8")]
    public void FindReturnsNullForBlankOrUnknownIds(string? id) =>
        Assert.Null(ColorGradePresetLibrary.Find(id));

    [Fact]
    public void CategoriesAreDistinctAndFollowMenuOrder()
    {
        var expected = ColorGradePresetLibrary.All.Select(preset => preset.Category)
            .Distinct(StringComparer.Ordinal).ToArray();
        Assert.Equal(expected, ColorGradePresetLibrary.Categories);
        Assert.Equal(expected.Length, ColorGradePresetLibrary.Categories.Distinct().Count());
    }

    // --- Applying a look ---

    [Theory]
    [InlineData("sin_city_crimson")]
    [InlineData("teal_orange_blockbuster")]
    [InlineData("bleach_bypass_war")]
    [InlineData("neon_noir_night")]
    [InlineData("golden_hour_film")]
    [InlineData("matrix_phosphor_green")]
    [InlineData("wes_pastel_symmetry")]
    [InlineData("moonlight_blue")]
    public void EveryLookAppliesAsOneUndoableGroup(string id)
    {
        var doc = Document();
        var info = ColorGradePresetLibrary.Find(id)!;
        int before = doc.LayerCount;

        var look = ColorGradePresetLibrary.Apply(doc, id);

        Assert.NotNull(look);
        Assert.True(look!.IsGroupOrFalse);
        Assert.Equal(info.DisplayName, look.Name);
        Assert.Equal(look.Id, doc.Snapshot.Manifest.ActiveLayerId);
        var rows = GradeRows(doc, look);
        Assert.True(rows.Count >= 3);
        Assert.All(rows, row => Assert.NotNull(row.Adjustment));
        Assert.All(rows, row => Assert.StartsWith(info.DisplayName + " - ", row.Name));
        Assert.All(rows, row => Assert.True(row.IsVisible));
        Assert.All(rows, row => Assert.Equal(1.0, row.Opacity));
        Assert.All(rows, row => Assert.Equal(look.Id, row.ParentId));
        Assert.Equal(before + rows.Count + 1, doc.LayerCount);

        Assert.True(doc.Undo());
        Assert.Equal(before, doc.LayerCount);
        Assert.True(doc.Redo());
        Assert.Equal(before + rows.Count + 1, doc.LayerCount);
    }

    [Theory]
    [InlineData("sin_city_crimson")]
    [InlineData("teal_orange_blockbuster")]
    [InlineData("bleach_bypass_war")]
    [InlineData("neon_noir_night")]
    [InlineData("golden_hour_film")]
    [InlineData("matrix_phosphor_green")]
    [InlineData("wes_pastel_symmetry")]
    [InlineData("moonlight_blue")]
    public void EveryLookBuildsTheNativeAdjustmentsItsRecipeNames(string id)
    {
        var doc = Document();
        var look = ColorGradePresetLibrary.Apply(doc, id)!;
        var rows = GradeRows(doc, look);

        Assert.Equal(ExpectedKinds(id), rows.Select(row => row.Adjustment!.Kind).ToArray());
        Assert.All(rows, row => Assert.True(row.Adjustment!.IsValid, $"{row.Name} carries invalid settings."));
        Assert.All(rows, row => Assert.Equal(doc.Snapshot.Manifest.Width, row.Transform.Size.Width));
        Assert.All(rows, row => Assert.Equal(doc.Snapshot.Manifest.Height, row.Transform.Size.Height));
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    [Fact]
    public void ApplyRejectsANullDocument() =>
        Assert.Throws<ArgumentNullException>(() => ColorGradePresetLibrary.Apply(null!, "sin_city_crimson"));

    [Fact]
    public void UnknownPresetsAreANoOpThatDoesNotPushHistory()
    {
        var doc = Document();
        string before = ManifestJson.Serialize(doc.Snapshot.Manifest);

        Assert.Null(ColorGradePresetLibrary.Apply(doc, "vintage_super8"));
        Assert.False(ColorGradePresetLibrary.ApplyGrade(doc, "vintage_super8"));
        Assert.Equal(before, ManifestJson.Serialize(doc.Snapshot.Manifest));

        // The single undo step still belongs to the plate import, so no grade step was recorded.
        Assert.True(doc.Undo());
        Assert.Single(doc.Snapshot.Manifest.Layers);
    }

    [Fact]
    public void ApplyGradeReportsTheSameOutcome()
    {
        var doc = Document();
        Assert.True(ColorGradePresetLibrary.ApplyGrade(doc, "moonlight_blue"));
        Assert.True(doc.CanUndo);
        Assert.True(doc.Undo());
        Assert.Null(ColorGradePresetLibrary.Find("moonlight-blue"));
    }

    [Fact]
    public void TheStackLandsAboveEveryLayerWhateverIsSelected()
    {
        var doc = EditorDocument.Create(64, 36);
        var plate = doc.ImportImage(Plate(64, 36, 96, 118, 140), "Plate");
        var top = doc.ImportImage(Plate(64, 36, 180, 150, 120), "Top");
        doc.SetActiveLayer(plate.Id);

        var look = ColorGradePresetLibrary.Apply(doc, "moonlight_blue")!;

        int groupIndex = doc.Snapshot.Manifest.Layers.FindIndex(layer => layer.Id == look.Id);
        int plateIndex = doc.Snapshot.Manifest.Layers.FindIndex(layer => layer.Id == plate.Id);
        int topIndex = doc.Snapshot.Manifest.Layers.FindIndex(layer => layer.Id == top.Id);
        Assert.True(groupIndex > plateIndex);
        Assert.True(groupIndex > topIndex);
        Assert.Equal(look.Id, doc.Snapshot.Manifest.ActiveLayerId);
    }

    [Fact]
    public void ExistingLayersAndTheirPixelsAreLeftAlone()
    {
        var doc = Document();
        var plate = doc.Snapshot.Manifest.Layers.Single(layer => layer.Name == "Plate");
        var pixels = doc.Snapshot.Images[plate.Id];
        string before = ManifestJson.Serialize(doc.Snapshot.Manifest);

        ColorGradePresetLibrary.Apply(doc, "bleach_bypass_war");

        var after = doc.Snapshot.Manifest.Layers.Single(layer => layer.Id == plate.Id);
        Assert.Same(pixels, doc.Snapshot.Images[plate.Id]);
        Assert.Equal(plate.Name, after.Name);
        Assert.Equal(plate.ImageFile, after.ImageFile);
        Assert.Equal(plate.Transform.Origin.X, after.Transform.Origin.X);
        Assert.Equal(plate.Transform.Origin.Y, after.Transform.Origin.Y);
        Assert.Equal(plate.Transform.Size.Width, after.Transform.Size.Width);
        Assert.Equal(plate.Transform.Size.Height, after.Transform.Size.Height);
        Assert.Equal(plate.Transform.Rotation, after.Transform.Rotation);
        Assert.Equal(plate.Opacity, after.Opacity);
        Assert.Null(after.ParentId);
        Assert.NotEqual(before, ManifestJson.Serialize(doc.Snapshot.Manifest));
    }

    [Fact]
    public void TwoApplicationsStackWithoutTouchingTheFirstGrade()
    {
        var doc = Document();
        var first = ColorGradePresetLibrary.Apply(doc, "teal_orange_blockbuster")!;
        var firstRows = GradeRows(doc, first).Select(row => row.Id).ToArray();

        var second = ColorGradePresetLibrary.Apply(doc, "golden_hour_film")!;

        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal(firstRows, GradeRows(doc, first).Select(row => row.Id).ToArray());
        Assert.Equal(second.Id, doc.Snapshot.Manifest.ActiveLayerId);
        Assert.True(doc.Undo());
        Assert.DoesNotContain(doc.Snapshot.Manifest.Layers, layer => layer.Id == second.Id);
        Assert.Contains(doc.Snapshot.Manifest.Layers, layer => layer.Id == first.Id);
    }

    [Fact]
    public void StrengthScalesEveryRowOpacity()
    {
        var full = Document();
        var half = Document();

        var whole = ColorGradePresetLibrary.Apply(full, "golden_hour_film")!;
        var weak = ColorGradePresetLibrary.Apply(half, "golden_hour_film", strength: 0.4)!;

        Assert.All(GradeRows(full, whole), row => Assert.Equal(1.0, row.Opacity));
        Assert.All(GradeRows(half, weak), row => Assert.Equal(0.4, row.OpacityOrOne, 6));
        Assert.Equal(GradeRows(full, whole).Count, GradeRows(half, weak).Count);
    }

    [Fact]
    public void StrengthIsClampedAndMustBeFinite()
    {
        var doc = Document();
        var over = ColorGradePresetLibrary.Apply(doc, "neon_noir_night", strength: 4)!;
        Assert.All(GradeRows(doc, over), row => Assert.Equal(1.0, row.Opacity));

        var zero = ColorGradePresetLibrary.Apply(doc, "neon_noir_night", strength: 0)!;
        Assert.All(GradeRows(doc, zero), row => Assert.Equal(0.0, row.Opacity));
        Assert.True(zero.IsGroupOrFalse);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ColorGradePresetLibrary.Apply(doc, "neon_noir_night", strength: double.NaN));
    }

    [Fact]
    public void AStillGradeDoesNotInventATimeline()
    {
        var doc = Document();
        ColorGradePresetLibrary.Apply(doc, "moonlight_blue");
        Assert.Null(doc.Snapshot.Manifest.Timeline);
    }

    [Fact]
    public void AFrameWindowClipsEveryRowAndExtendsTheTimeline()
    {
        var doc = Document();

        var look = ColorGradePresetLibrary.Apply(doc, "bleach_bypass_war", startFrame: 6, endFrame: 28)!;

        var timeline = doc.Snapshot.Manifest.Timeline;
        Assert.NotNull(timeline);
        Assert.True(timeline!.DurationFrames >= 29);
        var rows = GradeRows(doc, look);
        Assert.NotEmpty(rows);
        foreach (var row in rows)
        {
            var track = timeline.Tracks.Single(candidate => candidate.LayerId == row.Id);
            Assert.Equal(6, track.InFrame);
            Assert.Equal(28, track.OutFrame);
        }
    }

    [Fact]
    public void ApplyingTheSameLookTwiceProducesTheSameGrade()
    {
        var firstDoc = Document();
        var secondDoc = Document();
        var first = ColorGradePresetLibrary.Apply(firstDoc, "matrix_phosphor_green")!;
        var second = ColorGradePresetLibrary.Apply(secondDoc, "matrix_phosphor_green")!;

        var firstRows = GradeRows(firstDoc, first);
        var secondRows = GradeRows(secondDoc, second);

        Assert.Equal(firstRows.Count, secondRows.Count);
        Assert.Equal(firstRows.Select(row => row.Name), secondRows.Select(row => row.Name));
        Assert.Equal(firstRows.Select(row => row.Adjustment), secondRows.Select(row => row.Adjustment));
    }

    // --- What the grade does to the picture ---

    [Theory]
    [InlineData("sin_city_crimson")]
    [InlineData("teal_orange_blockbuster")]
    [InlineData("bleach_bypass_war")]
    [InlineData("neon_noir_night")]
    [InlineData("golden_hour_film")]
    [InlineData("matrix_phosphor_green")]
    [InlineData("wes_pastel_symmetry")]
    [InlineData("moonlight_blue")]
    public void EveryLookChangesThePlateAndKeepsTheFrameOpaque(string id)
    {
        var doc = Document();
        var before = new CanvasCompositor(doc.Snapshot).Render();

        ColorGradePresetLibrary.Apply(doc, id);

        var after = new CanvasCompositor(doc.Snapshot).Render();
        Assert.Equal(before.Width, after.Width);
        Assert.Equal(before.Height, after.Height);
        int differing = 0;
        for (int i = 0; i < after.Pixels.Length; i += 4)
        {
            Assert.Equal(255, after.Pixels[i + 3]);
            if (before.Pixels[i] != after.Pixels[i]
                || before.Pixels[i + 1] != after.Pixels[i + 1]
                || before.Pixels[i + 2] != after.Pixels[i + 2]) differing++;
        }
        Assert.True(differing > 0, $"{id} left the picture untouched.");
    }

    [Fact]
    public void SinCityCrimsonIsACrimsonMonochrome()
    {
        var doc = Document();
        ColorGradePresetLibrary.Apply(doc, "sin_city_crimson");

        var mean = Mean(new CanvasCompositor(doc.Snapshot).Render());

        // The plate starts blue (96, 118, 140); the crimson duotone has to flip that order.
        Assert.True(mean.R > mean.B, $"the crimson look came out {mean}.");
        Assert.True(mean.R > mean.G, $"the crimson look came out {mean}.");
        Assert.True(mean.R - mean.B > 10, $"the crimson tint is too weak: {mean}.");
    }

    [Fact]
    public void TealOrangeKeepsShadowsCoolAndHighlightsWarm()
    {
        var doc = EditorDocument.Create(64, 36);
        var plate = new Surface(64, 36);
        for (int y = 0; y < 36; y++)
        {
            for (int x = 0; x < 64; x++)
            {
                byte level = (byte)(x < 32 ? 28 : 230);
                int index = y * plate.Stride + x * 4;
                plate.Pixels[index] = level;
                plate.Pixels[index + 1] = level;
                plate.Pixels[index + 2] = level;
                plate.Pixels[index + 3] = 255;
            }
        }
        doc.ImportImage(plate, "Ramp");

        ColorGradePresetLibrary.Apply(doc, "teal_orange_blockbuster");
        var frame = new CanvasCompositor(doc.Snapshot).Render();

        var shadow = Pixel(frame, 8, 18);
        var highlight = Pixel(frame, 56, 18);
        Assert.True(shadow.B > shadow.R, $"shadow ({shadow.R},{shadow.G},{shadow.B}) is not cool.");
        Assert.True(highlight.R > highlight.B, $"highlight ({highlight.R},{highlight.G},{highlight.B}) is not warm.");
    }

    [Fact]
    public void MatrixPhosphorIsAGreenMonochrome()
    {
        var doc = Document();
        ColorGradePresetLibrary.Apply(doc, "matrix_phosphor_green");

        var mean = Mean(new CanvasCompositor(doc.Snapshot).Render());

        Assert.True(mean.G > mean.R, $"the green look came out {mean}.");
        Assert.True(mean.G > mean.B, $"the green look came out {mean}.");
    }

    // --- Helpers ---

    private static EditorDocument Document()
    {
        var doc = EditorDocument.Create(64, 36);
        doc.ImportImage(Plate(64, 36, 96, 118, 140), "Plate");
        return doc;
    }

    private static Surface Plate(int width, int height, byte r, byte g, byte b)
    {
        var surface = new Surface(width, height);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int index = y * surface.Stride + x * 4;
                surface.Pixels[index] = r;
                surface.Pixels[index + 1] = g;
                surface.Pixels[index + 2] = b;
                surface.Pixels[index + 3] = 255;
            }
        }
        return surface;
    }

    private static List<ProjectLayerRecord> GradeRows(EditorDocument doc, ProjectLayerRecord look) =>
        doc.Snapshot.Manifest.Layers.Where(layer => layer.ParentId == look.Id).ToList();

    private static (double R, double G, double B) Mean(Surface surface)
    {
        double r = 0, g = 0, b = 0;
        int count = surface.Width * surface.Height;
        for (int y = 0; y < surface.Height; y++)
        {
            for (int x = 0; x < surface.Width; x++)
            {
                int index = y * surface.Stride + x * 4;
                r += surface.Pixels[index];
                g += surface.Pixels[index + 1];
                b += surface.Pixels[index + 2];
            }
        }
        return (r / count, g / count, b / count);
    }

    private static (byte R, byte G, byte B) Pixel(Surface surface, int x, int y)
    {
        int index = y * surface.Stride + x * 4;
        return (surface.Pixels[index], surface.Pixels[index + 1], surface.Pixels[index + 2]);
    }

    private static AdjustmentKind[] ExpectedKinds(string id) => id switch
    {
        "sin_city_crimson" => [AdjustmentKind.BlackWhite, AdjustmentKind.Curves, AdjustmentKind.ColorBalance, AdjustmentKind.Grain],
        "teal_orange_blockbuster" => [AdjustmentKind.ColorBalance, AdjustmentKind.HueSaturation, AdjustmentKind.Curves],
        "bleach_bypass_war" => [AdjustmentKind.HueSaturation, AdjustmentKind.Curves, AdjustmentKind.ColorBalance, AdjustmentKind.Grain],
        "neon_noir_night" => [AdjustmentKind.ColorBalance, AdjustmentKind.HueSaturation, AdjustmentKind.Curves, AdjustmentKind.Bloom],
        "golden_hour_film" => [AdjustmentKind.ColorBalance, AdjustmentKind.HueSaturation, AdjustmentKind.Curves, AdjustmentKind.Grain],
        "matrix_phosphor_green" => [AdjustmentKind.BlackWhite, AdjustmentKind.GradientMap, AdjustmentKind.Curves, AdjustmentKind.Grain],
        "wes_pastel_symmetry" => [AdjustmentKind.Curves, AdjustmentKind.ColorBalance, AdjustmentKind.HueSaturation],
        "moonlight_blue" => [AdjustmentKind.ColorBalance, AdjustmentKind.HueSaturation, AdjustmentKind.Curves, AdjustmentKind.Grain],
        _ => throw new ArgumentOutOfRangeException(nameof(id), id, "Unknown look."),
    };
}
