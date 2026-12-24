using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// The subtitle skin catalogue: its five stable presets, the look each one promises, the one-step
/// batch restyle — every text layer or a named subset — the single Undo that takes it back, and the
/// refusals that must leave the document exactly as they found it.
/// </summary>
public sealed class SubtitleStylePresetLibraryTests
{
    private static readonly string[] MenuOrder =
    [
        "netflix-crisp",
        "anime-gold",
        "tiktok-pop",
        "documentary-serif",
        "cyberpunk-neon",
    ];

    // --- The catalogue itself ---

    [Fact]
    public void GetAvailablePresetsListsTheFiveSkinsInMenuOrder()
    {
        var presets = SubtitleStylePresetLibrary.GetAvailablePresets();

        Assert.Equal(5, presets.Count);
        Assert.Equal(MenuOrder, presets.Select(preset => preset.Id).ToArray());
        Assert.Same(presets, SubtitleStylePresetLibrary.GetAvailablePresets());
    }

    [Fact]
    public void ThePresetListIsReadOnly()
    {
        var list = Assert.IsAssignableFrom<IList<SubtitleStylePreset>>(SubtitleStylePresetLibrary.GetAvailablePresets());

        Assert.Throws<NotSupportedException>(() => list.Add(
            new SubtitleStylePreset("extra", "Extra", "Extra", "No.", list[0].Skin)));
        Assert.Throws<NotSupportedException>(() => list.Clear());
        Assert.Equal(5, SubtitleStylePresetLibrary.GetAvailablePresets().Count);
    }

    [Fact]
    public void EveryPresetCarriesCompleteAndStableMetadata()
    {
        foreach (var preset in SubtitleStylePresetLibrary.GetAvailablePresets())
        {
            Assert.Matches("^[a-z][a-z0-9]*(-[a-z0-9]+)+$", preset.Id);
            Assert.False(string.IsNullOrWhiteSpace(preset.DisplayName));
            Assert.False(string.IsNullOrWhiteSpace(preset.Category));
            Assert.True(preset.Description.Length >= 40, $"{preset.Id} has no real description.");
            Assert.EndsWith(".", preset.Description);
            Assert.False(string.IsNullOrWhiteSpace(preset.Skin.FontName));
            Assert.InRange(preset.Skin.SizeFraction, 0.02, 0.2);
            Assert.InRange(preset.Skin.Tracking, 0, 10);
            Assert.InRange(preset.Skin.Fill.Red, 0, 1);
            Assert.InRange(preset.Skin.Fill.Green, 0, 1);
            Assert.InRange(preset.Skin.Fill.Blue, 0, 1);
            Assert.Equal(preset, SubtitleStylePresetLibrary.Find(preset.Id));
            Assert.Equal(preset, SubtitleStylePresetLibrary.Find(preset.DisplayName));
        }

        var presets = SubtitleStylePresetLibrary.GetAvailablePresets();
        Assert.Equal(presets.Count, presets.Select(preset => preset.DisplayName).Distinct().Count());
        Assert.Equal(presets.Count, presets.Select(preset => preset.Id).Distinct().Count());
    }

    [Fact]
    public void TheFiveSkinsCarryTheLookEachNamePromises()
    {
        var netflix = SubtitleStylePresetLibrary.Find("netflix-crisp")!.Skin;
        Assert.Equal(1.0, netflix.Fill.Red);
        Assert.Equal(1.0, netflix.Fill.Green);
        Assert.Equal(1.0, netflix.Fill.Blue);
        Assert.Null(netflix.Stroke);
        Assert.NotNull(netflix.Shadow);
        Assert.Null(netflix.Glow);
        Assert.True(netflix.Shadow!.Opacity < 0.7, "the platform default must stay quiet.");

        var anime = SubtitleStylePresetLibrary.Find("anime-gold")!.Skin;
        Assert.True(anime.Fill.Red > 0.9 && anime.Fill.Blue < 0.3, "anime subtitles are yellow.");
        Assert.NotNull(anime.Stroke);
        Assert.True(anime.Stroke!.Ink.Red < 0.1 && anime.Stroke.Ink.Blue < 0.1, "the contour is black ink.");
        Assert.False(anime.Stroke.Inside);
        Assert.True(anime.Stroke.SizeFractionOfFontSize >= 0.08, "the contour is heavy enough to read over a cel.");

        var tiktok = SubtitleStylePresetLibrary.Find("tiktok-pop")!.Skin;
        Assert.NotNull(tiktok.Stroke);
        Assert.True(tiktok.Stroke!.SizeFractionOfFontSize >= 0.1, "the feed band is a thick highlight, not a hairline.");
        Assert.True(tiktok.Stroke.Ink.Red < 0.1, "the band is ink.");
        Assert.NotNull(tiktok.Glow);
        Assert.True(tiktok.Glow!.Opacity > 0.5, "the highlight has to pop.");

        var documentary = SubtitleStylePresetLibrary.Find("documentary-serif")!.Skin;
        Assert.StartsWith("Georgia", documentary.FontName, StringComparison.Ordinal);
        Assert.NotNull(documentary.Shadow);
        Assert.True(documentary.SizeFraction < netflix.SizeFraction, "a bottom-bar caption is set smaller than a platform line.");

        var cyberpunk = SubtitleStylePresetLibrary.Find("cyberpunk-neon")!.Skin;
        Assert.True(cyberpunk.Fill.Green > 0.85 && cyberpunk.Fill.Blue > 0.9, "the neon tube is electric cyan.");
        Assert.NotNull(cyberpunk.Glow);
        Assert.True(cyberpunk.Glow!.Opacity > 0.5);
        Assert.True(cyberpunk.Tracking > netflix.Tracking, "neon signage is tracked wide.");
    }

    [Theory]
    [InlineData("NETFLIX_CRISP", "netflix-crisp")]
    [InlineData("  anime gold  ", "anime-gold")]
    [InlineData("TikTok-Pop", "tiktok-pop")]
    [InlineData("documentary_serif", "documentary-serif")]
    [InlineData("Cyberpunk Neon", "cyberpunk-neon")]
    [InlineData("netflix", "netflix-crisp")]
    [InlineData("anime", "anime-gold")]
    [InlineData("tiktok", "tiktok-pop")]
    [InlineData("documentary", "documentary-serif")]
    [InlineData("cyberpunk", "cyberpunk-neon")]
    public void FindResolvesIdsIgnoringCaseAndPaddingAndSeparators(string text, string expectedId) =>
        Assert.Equal(expectedId, SubtitleStylePresetLibrary.Find(text)!.Id);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("vhs-80s")]
    [InlineData("netflix-crispy")]
    [InlineData("--")]
    public void FindReturnsNullForBlankOrUnknownIds(string? id) =>
        Assert.Null(SubtitleStylePresetLibrary.Find(id));

    // --- The batch restyle ---

    [Theory]
    [InlineData("netflix-crisp")]
    [InlineData("anime-gold")]
    [InlineData("tiktok-pop")]
    [InlineData("documentary-serif")]
    [InlineData("cyberpunk-neon")]
    public void EveryPresetRestylesEveryTextLayerAsOneUndoableStep(string id)
    {
        var doc = Document();
        var first = AddLine(doc, "First line");
        var second = AddLine(doc, "Second line");
        var plate = doc.Snapshot.Manifest.Layers.Last(layer => layer.Text is null);
        var firstPixels = doc.Snapshot.Images[first.Id];
        var preset = SubtitleStylePresetLibrary.Find(id)!;
        double expectedSize = Math.Clamp(
            Math.Round(720 * preset.Skin.SizeFraction, MidpointRounding.AwayFromZero),
            SubtitleStylePresetLibrary.MinFontSize, SubtitleStylePresetLibrary.MaxFontSize);

        int updated = SubtitleStylePresetLibrary.ApplyStyleToTextLayers(doc, id);

        Assert.Equal(2, updated);
        foreach (var layer in doc.Snapshot.Manifest.Layers.Where(layer => layer.Text is not null))
        {
            var text = layer.Text!;
            Assert.Equal(preset.Skin.FontName, text.FontName);
            Assert.Equal(expectedSize, text.FontSize, 6);
            Assert.Equal(preset.Skin.Tracking, text.Tracking, 6);
            Assert.Equal(preset.Skin.Fill.Red, text.Red, 6);
            Assert.Equal(preset.Skin.Fill.Green, text.Green, 6);
            Assert.Equal(preset.Skin.Fill.Blue, text.Blue, 6);
            Assert.Equal(0, text.Leading);

            var effects = LayerEffects.Parse(layer.Effects);
            Assert.Equal(preset.Skin.Stroke is not null, effects?.Stroke is not null);
            Assert.Equal(preset.Skin.Shadow is not null, effects?.Shadow is not null);
            Assert.Equal(preset.Skin.Glow is not null, effects?.OuterGlow is not null);
            if (preset.Skin.Stroke is { } stroke)
            {
                Assert.Equal(Scaled(expectedSize, stroke.SizeFractionOfFontSize, 500), effects!.Stroke!.Size, 6);
                Assert.Equal(stroke.Ink.Red, effects.Stroke.Red, 6);
                Assert.Equal(stroke.Opacity, effects.Stroke.Opacity, 6);
                Assert.Equal(stroke.Inside, effects.Stroke.Inside);
                Assert.True(effects.Stroke.IsValid);
            }
            if (preset.Skin.Shadow is { } shadow)
            {
                Assert.Equal(90, effects!.Shadow!.Angle, 6);
                Assert.Equal(Scaled(expectedSize, shadow.DistanceFractionOfFontSize, 5000), effects.Shadow.Distance, 6);
                Assert.True(effects.Shadow.IsValid);
            }
            if (preset.Skin.Glow is { } glow)
            {
                Assert.Equal(Scaled(expectedSize, glow.SizeFractionOfFontSize, 500), effects!.OuterGlow!.Size, 6);
                Assert.Equal(glow.Opacity, effects.OuterGlow.Opacity, 6);
                Assert.True(effects.OuterGlow.IsValid);
            }
        }
        Assert.NotNull(doc.Snapshot.Manifest.Layers.Single(layer => layer.Id == plate.Id));
        Assert.Null(doc.Snapshot.Manifest.Layers.Single(layer => layer.Id == plate.Id).Effects);
        ProjectValidator.Validate(doc.Snapshot.Manifest);

        // The pixels were re-set, not merely re-described.
        Assert.NotSame(firstPixels, doc.Snapshot.Images[first.Id]);

        Assert.True(doc.Undo(), "the whole batch is one step.");
        foreach (var id2 in new[] { first.Id, second.Id })
        {
            var restored = doc.Snapshot.Manifest.Layers.Single(layer => layer.Id == id2);
            Assert.Equal("Segoe UI", restored.Text!.FontName);
            Assert.Equal(24, restored.Text.FontSize);
            Assert.Equal(0.5, restored.Text.Red);
            Assert.Null(restored.Effects);
        }
        Assert.Same(firstPixels, doc.Snapshot.Images[first.Id]);
        Assert.Equal(2, doc.Snapshot.Manifest.Layers.Count(layer => layer.Text is not null));

        Assert.True(doc.Redo());
        Assert.All(doc.Snapshot.Manifest.Layers.Where(layer => layer.Text is not null),
            layer => Assert.Equal(preset.Skin.FontName, layer.Text!.FontName));
    }

    [Fact]
    public void ApplyOnlyRestylesTheNamedSubset()
    {
        var doc = Document();
        var kept = AddLine(doc, "Kept");
        var restyled = AddLine(doc, "Restyled");
        var plate = doc.Snapshot.Manifest.Layers.Last(layer => layer.Text is null);
        var keptStyle = doc.Snapshot.Manifest.Layers.Single(layer => layer.Id == kept.Id).Text!;
        var keptPixels = doc.Snapshot.Images[kept.Id];

        int updated = SubtitleStylePresetLibrary.ApplyStyleToTextLayers(doc, "anime-gold",
            [restyled.Id, plate.Id, Guid.NewGuid(), restyled.Id]);

        Assert.Equal(1, updated);
        Assert.Equal("Arial Black", doc.Snapshot.Manifest.Layers.Single(layer => layer.Id == restyled.Id).Text!.FontName);
        var untouched = doc.Snapshot.Manifest.Layers.Single(layer => layer.Id == kept.Id);
        Assert.Equal(keptStyle, untouched.Text);
        Assert.Null(untouched.Effects);
        Assert.Same(keptPixels, doc.Snapshot.Images[kept.Id]);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    [Fact]
    public void NullAndEmptyTargetsMeanEveryTextLayer()
    {
        var doc = Document();
        AddLine(doc, "One");
        AddLine(doc, "Two");

        Assert.Equal(2, SubtitleStylePresetLibrary.ApplyStyleToTextLayers(doc, "documentary-serif", Array.Empty<Guid>()));
        Assert.Equal(2, SubtitleStylePresetLibrary.ApplyStyleToTextLayers(doc, "netflix-crisp", null));
        Assert.All(doc.Snapshot.Manifest.Layers.Where(layer => layer.Text is not null),
            layer => Assert.Equal("Segoe UI", layer.Text!.FontName));
    }

    [Fact]
    public void TheOutParameterReportsTheRestyledLayersInOrder()
    {
        var doc = Document();
        var first = AddLine(doc, "One");
        var second = AddLine(doc, "Two");

        int updated = SubtitleStylePresetLibrary.ApplyStyleToTextLayers(doc, "cyberpunk-neon", null, out var ids);

        Assert.Equal(2, updated);
        Assert.Equal(new[] { first.Id, second.Id }, ids.ToArray());
    }

    [Fact]
    public void ARestyleKeepsTheLayersCopyAlignmentBoxAndClip()
    {
        var doc = Document();
        var layer = doc.AddTextLayer(new LayerTextStyle
        {
            Content = "Archival caption",
            FontName = "Segoe UI",
            FontSize = 24,
            Red = 0.1,
            Green = 0.1,
            Blue = 0.1,
            Alignment = TextAlignment.Center,
            Tracking = 0,
            BoxSize = new TextBoxSize(520, 120),
        }, new PointD(320, 500))!;
        Assert.True(doc.SetAnimationSettings(120, 30, loop: true));
        Assert.True(doc.SetAnimationClip(layer.Id, 10, 60));

        Assert.Equal(1, SubtitleStylePresetLibrary.ApplyStyleToTextLayers(doc, "documentary-serif"));

        var text = doc.Snapshot.Manifest.Layers.Single(record => record.Id == layer.Id).Text!;
        Assert.Equal("Archival caption", text.Content);
        Assert.Equal(TextAlignment.Center, text.Alignment);
        Assert.Equal(new TextBoxSize(520, 120), text.BoxSize);
        Assert.Equal(0, text.Leading);
        var track = doc.Snapshot.Manifest.Timeline!.Tracks.Single(candidate => candidate.LayerId == layer.Id);
        Assert.Equal(10, track.InFrame);
        Assert.Equal(60, track.OutFrame);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    [Fact]
    public void SwitchingPresetsReplacesThePreviousSkin()
    {
        var doc = Document();
        var layer = AddLine(doc, "Switch");

        Assert.Equal(1, SubtitleStylePresetLibrary.ApplyStyleToTextLayers(doc, "anime-gold"));
        Assert.NotNull(LayerEffects.Parse(doc.Snapshot.Manifest.Layers.Single(row => row.Id == layer.Id).Effects)!.Stroke);

        Assert.Equal(1, SubtitleStylePresetLibrary.ApplyStyleToTextLayers(doc, "netflix-crisp"));

        var effects = LayerEffects.Parse(doc.Snapshot.Manifest.Layers.Single(row => row.Id == layer.Id).Effects);
        Assert.Null(effects?.Stroke);
        Assert.Null(effects?.OuterGlow);
        Assert.NotNull(effects?.Shadow);
    }

    [Fact]
    public void OtherEffectKindsTheArtistAddedSurvive()
    {
        var doc = Document();
        var layer = AddLine(doc, "Overlay");
        Assert.True(doc.SetLayerEffects(layer.Id, new LayerEffects
        {
            ColorOverlay = new ColorOverlayEffect { Red = 0.2, Green = 0.4, Blue = 0.6, Opacity = 0.5 },
        }));

        Assert.Equal(1, SubtitleStylePresetLibrary.ApplyStyleToTextLayers(doc, "tiktok-pop"));

        var effects = LayerEffects.Parse(doc.Snapshot.Manifest.Layers.Single(row => row.Id == layer.Id).Effects)!;
        Assert.Equal(0.2, effects.ColorOverlay!.Red, 6);
        Assert.Equal(0.5, effects.ColorOverlay.Opacity, 6);
        Assert.NotNull(effects.Stroke);
        Assert.NotNull(effects.OuterGlow);
    }

    [Fact]
    public void ALockedTextLayerIsSkippedInsteadOfBroken()
    {
        var doc = Document();
        var locked = AddLine(doc, "Locked");
        var free = AddLine(doc, "Free");
        Assert.True(doc.SetLayerLocks(locked.Id, LayerLocks.Pixels));
        var lockedPixels = doc.Snapshot.Images[locked.Id];

        int updated = SubtitleStylePresetLibrary.ApplyStyleToTextLayers(doc, "cyberpunk-neon", null, out var ids);

        Assert.Equal(1, updated);
        Assert.Equal(new[] { free.Id }, ids.ToArray());
        var protectedRow = doc.Snapshot.Manifest.Layers.Single(row => row.Id == locked.Id);
        Assert.Equal("Segoe UI", protectedRow.Text!.FontName);
        Assert.Null(protectedRow.Effects);
        Assert.Same(lockedPixels, doc.Snapshot.Images[locked.Id]);
        Assert.NotNull(doc.Snapshot.Manifest.Layers.Single(row => row.Id == free.Id).Effects);
    }

    [Fact]
    public void ReapplyingTheSamePresetChangesNothingAndPushesNoHistory()
    {
        var doc = Document();
        var layer = AddLine(doc, "Stable");

        Assert.Equal(1, SubtitleStylePresetLibrary.ApplyStyleToTextLayers(doc, "tiktok-pop"));
        var styled = ManifestJson.Serialize(doc.Snapshot.Manifest);

        Assert.Equal(0, SubtitleStylePresetLibrary.ApplyStyleToTextLayers(doc, "tiktok-pop"));
        Assert.Equal(styled, ManifestJson.Serialize(doc.Snapshot.Manifest));

        Assert.True(doc.Undo());
        Assert.Equal("Segoe UI", doc.Snapshot.Manifest.Layers.Single(row => row.Id == layer.Id).Text!.FontName);
    }

    [Fact]
    public void AnUnknownPresetWritesNothingAndLeavesNoHistory()
    {
        var doc = Document();
        var layer = AddLine(doc, "Untouched");
        var before = ManifestJson.Serialize(doc.Snapshot.Manifest);
        var pixels = doc.Snapshot.Images[layer.Id];

        Assert.Equal(0, SubtitleStylePresetLibrary.ApplyStyleToTextLayers(doc, "vhs-80s"));
        Assert.Equal(0, SubtitleStylePresetLibrary.ApplyStyleToTextLayers(doc, "vhs-80s", null, out var ids));
        Assert.Empty(ids);
        Assert.Equal(0, SubtitleStylePresetLibrary.ApplyStyleToTextLayers(doc, "   "));
        Assert.Equal(0, SubtitleStylePresetLibrary.ApplyStyleToTextLayers(doc, ""));
        Assert.Equal(before, ManifestJson.Serialize(doc.Snapshot.Manifest));
        Assert.Same(pixels, doc.Snapshot.Images[layer.Id]);

        // The only step left is still the text layer's own creation, so no restyle was recorded.
        Assert.True(doc.Undo());
        Assert.DoesNotContain(doc.Snapshot.Manifest.Layers, row => row.Id == layer.Id);
    }

    [Fact]
    public void ADocumentWithoutTextLayersIsLeftAlone()
    {
        var doc = EditorDocument.Create(64, 36);
        doc.ImportImage(Plate(64, 36, 10, 20, 30), "Plate");
        var before = ManifestJson.Serialize(doc.Snapshot.Manifest);

        Assert.Equal(0, SubtitleStylePresetLibrary.ApplyStyleToTextLayers(doc, "anime-gold"));
        Assert.Equal(before, ManifestJson.Serialize(doc.Snapshot.Manifest));
    }

    [Fact]
    public void ANullDocumentIsRejected() =>
        Assert.Throws<ArgumentNullException>(() =>
            SubtitleStylePresetLibrary.ApplyStyleToTextLayers(null!, "netflix-crisp"));

    [Fact]
    public void TypeSizeFollowsTheCanvasAndIsClamped()
    {
        var small = Document(64, 36);
        var tiny = AddLine(small, "a");
        Assert.Equal(1, SubtitleStylePresetLibrary.ApplyStyleToTextLayers(small, "netflix-crisp"));
        Assert.Equal(SubtitleStylePresetLibrary.MinFontSize,
            small.Snapshot.Manifest.Layers.Single(row => row.Id == tiny.Id).Text!.FontSize, 6);

        var large = Document(1920, 1080);
        var big = AddLine(large, "b");
        Assert.Equal(1, SubtitleStylePresetLibrary.ApplyStyleToTextLayers(large, "netflix-crisp"));
        Assert.Equal(56, large.Snapshot.Manifest.Layers.Single(row => row.Id == big.Id).Text!.FontSize, 6);
    }

    // --- Helpers ---

    private static EditorDocument Document(int width = 1280, int height = 720)
    {
        var doc = EditorDocument.Create(width, height);
        doc.ImportImage(Plate(width, height, 24, 28, 34), "Plate");
        return doc;
    }

    /// <summary>A plain gray line, the un-skinned state every restyle starts from.</summary>
    private static ProjectLayerRecord AddLine(EditorDocument doc, string content)
    {
        var layer = doc.AddTextLayer(new LayerTextStyle
        {
            Content = content,
            FontName = "Segoe UI",
            FontSize = 24,
            Red = 0.5,
            Green = 0.5,
            Blue = 0.5,
            Alignment = TextAlignment.Center,
            Tracking = 0,
        }, new PointD(20, 20));
        Assert.NotNull(layer);
        return layer!;
    }

    /// <summary>The library's own rounding for an effect size: a fraction of the type size, inside the ceiling.</summary>
    private static double Scaled(double fontSize, double fraction, double ceiling) =>
        Math.Round(Math.Clamp(fontSize * fraction, 0, ceiling), 3);

    private static Surface Plate(int width, int height, byte red, byte green, byte blue)
    {
        var surface = new Surface(width, height);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int index = y * surface.Stride + x * 4;
                surface.Pixels[index] = red;
                surface.Pixels[index + 1] = green;
                surface.Pixels[index + 2] = blue;
                surface.Pixels[index + 3] = 255;
            }
        }
        return surface;
    }
}
