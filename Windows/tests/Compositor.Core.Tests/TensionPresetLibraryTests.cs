using Compositor.Core;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// Audit and stress coverage for <see cref="TensionPresetLibrary"/>: extreme canvases, rejected
/// arguments, missing hero layers, closed clip ranges, byte-identical determinism and complete
/// single-step undo (including the permanent hero hide both cutout acts perform).
/// </summary>
public sealed class TensionPresetLibraryTests
{
    private const int Start = 20;
    private const int End = 60;
    private const int Flip = 40;
    private const int Mid = (Start + End) / 2;

    private static readonly string[] Presets = ["star", "wipe", "vignette", "pop", "flip"];

    public static TheoryData<int, int, string> CanvasPresets()
    {
        var data = new TheoryData<int, int, string>();
        foreach (var (width, height) in new[] { (320, 180), (64, 64), (1080, 1920), (1, 800), (1024, 1) })
        foreach (string preset in Presets)
            data.Add(width, height, preset);
        return data;
    }

    /// <summary>A cutout hero: a soft-edged rectangle inset a quarter of the way into its surface.</summary>
    private static Surface HeroSprite(int width, int height)
    {
        var s = new Surface(width, height);
        int x0 = width / 4, x1 = Math.Max(x0 + 1, width - width / 4);
        int y0 = height / 4, y1 = Math.Max(y0 + 1, height - height / 4);
        for (int y = y0; y < Math.Min(y1, height); y++)
        for (int x = x0; x < Math.Min(x1, width); x++)
        {
            int idx = y * s.Stride + x * 4;
            s.Pixels[idx] = 70; s.Pixels[idx + 1] = 60; s.Pixels[idx + 2] = 55; s.Pixels[idx + 3] = 255;
        }
        return s;
    }

    /// <summary>Imports the hero the cutout presets need; the other presets ignore the returned id.</summary>
    private static Guid Prepare(string preset, EditorDocument doc) => preset is "pop" or "flip"
        ? doc.ImportImage(HeroSprite(doc.Snapshot.Manifest.Width, doc.Snapshot.Manifest.Height), "Hero").Id
        : Guid.Empty;

    /// <summary>Applies one preset over the canonical range and reports whether it was accepted.</summary>
    private static bool Apply(string preset, EditorDocument doc, Guid heroId) => preset switch
    {
        "star" => TensionPresetLibrary.ApplyStarVoidDetonation(doc, Start, Start + 10, End),
        "wipe" => TensionPresetLibrary.ApplyForegroundSweepWipe(doc, Mid, 10) is not null,
        "vignette" => TensionPresetLibrary.ApplyDramaticVignette(doc, Start, End) is not null,
        "pop" => TensionPresetLibrary.ApplyPopCutoutImpact(doc, heroId, Start, End),
        "flip" => TensionPresetLibrary.ApplySilhouetteColorFlip(doc, heroId, Start, Flip, End),
        _ => throw new ArgumentOutOfRangeException(nameof(preset), preset, "Unknown preset."),
    };

    private static Surface Frame(EditorDocument doc, int frame) =>
        new CanvasCompositor(AnimationEvaluator.Evaluate(doc.Snapshot, frame)).Render();

    private static byte[] FrameBytes(EditorDocument doc, int frame) => [.. Frame(doc, frame).Pixels];

    private static (byte R, byte G, byte B, byte A) PixelAt(Surface surface, int x, int y)
    {
        int index = y * surface.Stride + x * 4;
        return (surface.Pixels[index], surface.Pixels[index + 1], surface.Pixels[index + 2], surface.Pixels[index + 3]);
    }

    private static double MeanGreen(EditorDocument doc, int frame)
    {
        var surface = Frame(doc, frame);
        long total = 0;
        for (int i = 1; i < surface.Pixels.Length; i += 4) total += surface.Pixels[i];
        return total / (double)(surface.Pixels.Length / 4);
    }

    /// <summary>Asserts every track the preset added clips strictly inside the requested range.</summary>
    private static void AssertClipsInside(EditorDocument doc, int startFrame, int endFrame)
    {
        var timeline = Assert.IsType<ProjectTimeline>(doc.Snapshot.Manifest.Timeline);
        Assert.NotEmpty(timeline.Tracks);
        foreach (var track in timeline.Tracks)
        {
            Assert.True(track.InFrame >= startFrame, $"A layer starts at {track.InFrame}, before the requested {startFrame}.");
            Assert.True(track.OutFrame <= endFrame, $"A layer runs to {track.OutFrame}, past the requested {endFrame}.");
            Assert.True(track.OutFrame > track.InFrame, "A clip must stay open for at least one frame.");
        }
    }

    [Theory]
    [MemberData(nameof(CanvasPresets))]
    public void EveryPreset_BuildsAValidProjectOnEveryCanvas(int width, int height, string preset)
    {
        var doc = EditorDocument.Create(width, height);
        Guid heroId = Prepare(preset, doc);
        int before = doc.Snapshot.Manifest.Layers.Count;

        Assert.True(Apply(preset, doc, heroId), $"{preset} refused a {width}x{height} canvas.");
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        Assert.True(doc.Snapshot.Manifest.Layers.Count > before);

        // The generated surfaces must be premultiplied: no pixel may carry more color than alpha.
        foreach (var image in doc.Snapshot.Images.Values)
            for (int i = 0; i < image.Pixels.Length; i += 4)
                Assert.True(image.Pixels[i] <= image.Pixels[i + 3] && image.Pixels[i + 1] <= image.Pixels[i + 3]
                    && image.Pixels[i + 2] <= image.Pixels[i + 3], "Generated pixels must stay premultiplied.");

        var timeline = Assert.IsType<ProjectTimeline>(doc.Snapshot.Manifest.Timeline);
        foreach (var track in timeline.Tracks)
        {
            Assert.True(track.OutFrame > track.InFrame);
            Assert.True(track.InFrame >= 0 && track.OutFrame <= timeline.DurationFrames);
        }
    }

    [Fact]
    public void StarVoidDetonation_KeepsEveryBeatInsideTheRange()
    {
        var doc = EditorDocument.Create(320, 180);
        Assert.True(TensionPresetLibrary.ApplyStarVoidDetonation(doc, Start, Start + 10, End));
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        AssertClipsInside(doc, Start, End);

        var timeline = Assert.IsType<ProjectTimeline>(doc.Snapshot.Manifest.Timeline);
        Assert.Equal(10, timeline.Tracks.Count);

        // Cobalt lone star, then the crimson one takes over exactly at the detonation frame.
        var cobalt = timeline.Tracks.Single(track => doc.Snapshot.Manifest.Layers.Single(l => l.Id == track.LayerId).Name.Contains("Cobalt"));
        var crimson = timeline.Tracks.Single(track => doc.Snapshot.Manifest.Layers.Single(l => l.Id == track.LayerId).Name.Contains("Crimson"));
        Assert.Equal(Start, cobalt.InFrame);
        Assert.Equal(Start + 10, cobalt.OutFrame);
        Assert.Equal(Start, crimson.InFrame);
        Assert.Equal(Start + 11, crimson.OutFrame);

        // Seven balloons/stars staggered after the detonation, all clipped to the same end.
        Assert.Equal(7, timeline.Tracks.Count(track => track.PositionX.Count > 0 && track.OutFrame == End));

        var opened = PixelAt(Frame(doc, Start), 160, 90);
        Assert.True(opened.B > opened.R, $"Expected a cobalt star under tension, got {opened}.");
        var detonated = Frame(doc, Start + 10);
        Assert.True(PixelAt(detonated, 160, 90).R > 120, "Expected a crimson detonation flash.");
    }

    [Fact]
    public void ForegroundSweepWipe_KeepsEveryPlumeInsideItsOwnClip()
    {
        var doc = EditorDocument.Create(320, 180);
        var plume = TensionPresetLibrary.ApplyForegroundSweepWipe(doc, cutFrame: 44, durationFrames: 10);
        Assert.NotNull(plume);
        ProjectValidator.Validate(doc.Snapshot.Manifest);

        var timeline = Assert.IsType<ProjectTimeline>(doc.Snapshot.Manifest.Timeline);
        Assert.Equal(3, timeline.Tracks.Count);
        Assert.All(timeline.Tracks, track => Assert.True(track.OutFrame - track.InFrame >= 6));
        Assert.Equal(plume.Id, timeline.Tracks[0].LayerId);

        // Nothing draws far away from the cut.
        byte[] baseline = FrameBytes(EditorDocument.Create(320, 180), 120);
        Assert.Equal(baseline, FrameBytes(doc, 120));
        Assert.NotEqual(baseline, FrameBytes(doc, 44));
        Assert.True(doc.Undo());
        Assert.Null(doc.Snapshot.Manifest.Timeline);
    }

    [Fact]
    public void DramaticVignette_ClampsStrengthAndRejectsEmptyRanges()
    {
        var doc = EditorDocument.Create(320, 180);
        Assert.Null(TensionPresetLibrary.ApplyDramaticVignette(doc, 20, 20));
        Assert.Null(TensionPresetLibrary.ApplyDramaticVignette(doc, 20, 10));
        Assert.Null(TensionPresetLibrary.ApplyDramaticVignette(doc, -1, 10));
        Assert.Null(TensionPresetLibrary.ApplyDramaticVignette(doc, 0, ProjectTimeline.MaxFrames + 1));
        Assert.Null(doc.Snapshot.Manifest.Timeline);
        Assert.False(doc.CanUndo);

        // A non-finite strength falls back to the default instead of poisoning the pixels.
        var fallback = EditorDocument.Create(320, 180);
        Assert.NotNull(TensionPresetLibrary.ApplyDramaticVignette(doc, Start, End));
        Assert.NotNull(TensionPresetLibrary.ApplyDramaticVignette(fallback, Start, End, double.NaN));
        Assert.Equal(FrameBytes(doc, Mid), FrameBytes(fallback, Mid));

        // NaN and 0.85 both darken the corners the same way, and the layer stays inside its clip.
        AssertClipsInside(doc, Start, End);
        var rendered = Frame(doc, Mid);
        var corner = PixelAt(rendered, 0, 0);
        var center = PixelAt(rendered, 160, 90);
        Assert.True(corner.R < 80 && corner.G < 80, $"Expected a dark feather at the corner, got {corner}.");
        Assert.True(center.R > 200, $"Expected the middle of the frame to stay open, got {center}.");
    }

    [Fact]
    public void CutoutActsTolerateAFullyTransparentHero()
    {
        var doc = EditorDocument.Create(320, 180);
        var hero = doc.ImportImage(new Surface(160, 160), "EmptyHero");
        int before = doc.Snapshot.Manifest.Layers.Count;

        Assert.True(TensionPresetLibrary.ApplyPopCutoutImpact(doc, hero.Id, Start, End));
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        Assert.True(doc.Undo());
        Assert.Equal(before, doc.Snapshot.Manifest.Layers.Count);

        Assert.True(TensionPresetLibrary.ApplySilhouetteColorFlip(doc, hero.Id, Start, Flip, End));
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        Assert.True(doc.Undo());
        Assert.Equal(before, doc.Snapshot.Manifest.Layers.Count);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
    }

    [Fact]
    public void PopCutoutImpact_RejectsUnusableHeroLayers()
    {
        var doc = EditorDocument.Create(320, 180);
        var hero = doc.ImportImage(HeroSprite(160, 160), "Hero");

        var adjustment = doc.AddAdjustment(AdjustmentKind.CrossFlash);
        int layers = doc.Snapshot.Manifest.Layers.Count;
        int images = doc.Snapshot.Images.Count;

        Assert.False(TensionPresetLibrary.ApplyPopCutoutImpact(doc, Guid.NewGuid(), Start, End));
        Assert.False(TensionPresetLibrary.ApplyPopCutoutImpact(doc, hero.Id, Start, Start + 4));
        Assert.False(TensionPresetLibrary.ApplyPopCutoutImpact(doc, hero.Id, -1, End));
        Assert.False(TensionPresetLibrary.ApplyPopCutoutImpact(doc, adjustment.Id, Start, End));

        Assert.Equal(layers, doc.Snapshot.Manifest.Layers.Count);
        Assert.Equal(images, doc.Snapshot.Images.Count);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
        Assert.True(doc.Snapshot.Manifest.Layers.Single(layer => layer.Id == hero.Id).IsVisible);
    }

    [Fact]
    public void SilhouetteColorFlip_RejectsUnusableHeroLayers()
    {
        var doc = EditorDocument.Create(320, 180);
        var hero = doc.ImportImage(HeroSprite(160, 160), "Hero");

        Assert.False(TensionPresetLibrary.ApplySilhouetteColorFlip(doc, Guid.NewGuid(), Start, Flip, End));
        Assert.False(TensionPresetLibrary.ApplySilhouetteColorFlip(doc, hero.Id, Start, Start + 6, End));
        Assert.False(TensionPresetLibrary.ApplySilhouetteColorFlip(doc, hero.Id, Start, Flip, Flip + 6));
        var adjustment = doc.AddAdjustment(AdjustmentKind.CrossFlash);
        Assert.False(TensionPresetLibrary.ApplySilhouetteColorFlip(doc, adjustment.Id, Start, Flip, End));
        Assert.Null(doc.Snapshot.Manifest.Timeline);
        Assert.True(doc.Snapshot.Manifest.Layers.Single(layer => layer.Id == hero.Id).IsVisible);
    }

    [Fact]
    public void StarVoidDetonation_RejectsInvertedAndOutOfBoundsRanges()
    {
        var doc = EditorDocument.Create(320, 180);
        int layers = doc.Snapshot.Manifest.Layers.Count;

        Assert.False(TensionPresetLibrary.ApplyStarVoidDetonation(doc, -1, 24, 44));
        Assert.False(TensionPresetLibrary.ApplyStarVoidDetonation(doc, 0, 4, 44));
        Assert.False(TensionPresetLibrary.ApplyStarVoidDetonation(doc, 0, 40, 44));
        Assert.False(TensionPresetLibrary.ApplyStarVoidDetonation(doc, 0, 24, 28));
        Assert.False(TensionPresetLibrary.ApplyStarVoidDetonation(doc, 40, 24, 44));
        Assert.False(TensionPresetLibrary.ApplyStarVoidDetonation(doc, 0, 24, ProjectTimeline.MaxFrames + 1));

        Assert.Equal(layers, doc.Snapshot.Manifest.Layers.Count);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
        Assert.False(doc.CanUndo);
    }

    [Theory]
    [InlineData("star")]
    [InlineData("wipe")]
    [InlineData("vignette")]
    [InlineData("pop")]
    [InlineData("flip")]
    public void NothingRendersOutsideTheRequestedRange(string preset)
    {
        var doc = EditorDocument.Create(320, 180);
        Guid heroId = Prepare(preset, doc);

        // Both cutout acts hide the original hero permanently, so the untouched reference hides it too.
        var reference = EditorDocument.Create(320, 180);
        Guid referenceHero = Prepare(preset, reference);
        if (referenceHero != Guid.Empty) reference.SetVisible(referenceHero, false);

        byte[] outsideBefore = FrameBytes(reference, Start - 1);
        Assert.True(Apply(preset, doc, heroId));
        AssertClipsInside(doc, Start, End);

        Assert.Equal(outsideBefore, FrameBytes(doc, Start - 1));
        Assert.Equal(FrameBytes(reference, End), FrameBytes(doc, End));
        Assert.Equal(FrameBytes(reference, 0), FrameBytes(doc, 0));
        Assert.Equal(FrameBytes(reference, 180), FrameBytes(doc, 180));

        // ...while the middle of the clip is unmistakably changed.
        Assert.NotEqual(FrameBytes(reference, Mid), FrameBytes(doc, Mid));
    }

    [Theory]
    [InlineData("star")]
    [InlineData("wipe")]
    [InlineData("vignette")]
    [InlineData("pop")]
    [InlineData("flip")]
    public void SameArgumentsAlwaysRenderTheSameBytes(string preset)
    {
        var first = EditorDocument.Create(320, 180);
        var second = EditorDocument.Create(320, 180);
        Guid firstHero = Prepare(preset, first);
        Guid secondHero = Prepare(preset, second);

        Assert.True(Apply(preset, first, firstHero));
        Assert.True(Apply(preset, second, secondHero));

        foreach (int frame in new[] { Start, Mid, End - 1 })
            Assert.Equal(FrameBytes(first, frame), FrameBytes(second, frame));
    }

    [Theory]
    [InlineData("star")]
    [InlineData("wipe")]
    [InlineData("vignette")]
    [InlineData("pop")]
    [InlineData("flip")]
    public void OneUndoRestoresLayersImagesTimelinePixelsAndHeroVisibility(string preset)
    {
        var doc = EditorDocument.Create(320, 180);
        Guid heroId = Prepare(preset, doc);
        int layers = doc.Snapshot.Manifest.Layers.Count;
        int images = doc.Snapshot.Images.Count;
        byte[] before = FrameBytes(doc, Mid);

        Assert.True(Apply(preset, doc, heroId));
        Assert.NotEqual(before, FrameBytes(doc, Mid));
        if (heroId != Guid.Empty)
            Assert.False(doc.Snapshot.Manifest.Layers.Single(layer => layer.Id == heroId).IsVisible);

        Assert.True(doc.Undo());
        Assert.Equal(layers, doc.Snapshot.Manifest.Layers.Count);
        Assert.Equal(images, doc.Snapshot.Images.Count);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
        Assert.Equal(before, FrameBytes(doc, Mid));
        if (heroId != Guid.Empty)
            Assert.True(doc.Snapshot.Manifest.Layers.Single(layer => layer.Id == heroId).IsVisible);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    [Theory]
    [InlineData("star")]
    [InlineData("wipe")]
    [InlineData("vignette")]
    [InlineData("pop")]
    [InlineData("flip")]
    public void RepeatedCallsStackWithoutConflictingNamesOrIds(string preset)
    {
        var doc = EditorDocument.Create(320, 180);
        Guid heroId = Prepare(preset, doc);
        int before = doc.Snapshot.Manifest.Layers.Count;

        Assert.True(Apply(preset, doc, heroId));
        int once = doc.Snapshot.Manifest.Layers.Count;
        // The hero stays importable after the first act hid it, so the second act can reuse it.
        Assert.True(Apply(preset, doc, heroId));
        Assert.Equal(before + 2 * (once - before), doc.Snapshot.Manifest.Layers.Count);

        ProjectValidator.Validate(doc.Snapshot.Manifest);
        Assert.Equal(doc.Snapshot.Manifest.Layers.Count, doc.Snapshot.Manifest.Layers.Select(layer => layer.Id).Distinct().Count());
        Assert.Equal(doc.Snapshot.Manifest.Layers.Count, doc.Snapshot.Manifest.Layers.Select(layer => layer.Name).Distinct().Count());

        Assert.True(doc.Undo());
        Assert.Equal(once, doc.Snapshot.Manifest.Layers.Count);
        Assert.True(doc.Undo());
        Assert.Equal(before, doc.Snapshot.Manifest.Layers.Count);
    }

    [Fact]
    public void PopCutoutImpact_BakesACobaltStickerRimOverPaperWhite()
    {
        var doc = EditorDocument.Create(320, 180);
        var hero = doc.ImportImage(HeroSprite(160, 160), "Hero");
        int before = doc.Snapshot.Manifest.Layers.Count;

        Assert.True(TensionPresetLibrary.ApplyPopCutoutImpact(doc, hero.Id, Start, End));
        ProjectValidator.Validate(doc.Snapshot.Manifest);

        var paper = PixelAt(Frame(doc, Mid), 319, 0);
        Assert.True(paper.R > 200 && paper.G > 200 && paper.B > 200, $"Expected a paper-white void, got {paper}.");

        var rendered = Frame(doc, Mid);
        bool hasCobaltRim = false, hasInk = false;
        for (int i = 0; i < rendered.Pixels.Length; i += 4)
        {
            if (rendered.Pixels[i + 2] > 200 && rendered.Pixels[i] < 80) hasCobaltRim = true;
            if (rendered.Pixels[i] < 120 && rendered.Pixels[i + 1] < 120 && rendered.Pixels[i + 2] < 120) hasInk = true;
        }
        Assert.True(hasCobaltRim, "Expected the vivid unclipped electric-cobalt sticker outline around the hero.");
        Assert.True(hasInk, "Expected the mid-gray hero to crush into dark ink through the contrast curve.");

        Assert.True(doc.Undo());
        Assert.Equal(before, doc.Snapshot.Manifest.Layers.Count);
        Assert.True(doc.Snapshot.Manifest.Layers.Single(layer => layer.Id == hero.Id).IsVisible);
    }

    [Fact]
    public void SilhouetteColorFlip_FlipsTheWorldFromStarkWhiteToBloodCrimson()
    {
        var doc = EditorDocument.Create(320, 180);
        var hero = doc.ImportImage(HeroSprite(160, 160), "Hero");
        int before = doc.Snapshot.Manifest.Layers.Count;

        Assert.True(TensionPresetLibrary.ApplySilhouetteColorFlip(doc, hero.Id, Start, Flip, End));
        ProjectValidator.Validate(doc.Snapshot.Manifest);

        // The bottom-right corner stays clear of the silhouette, so it reads the backdrop directly.
        var white = PixelAt(Frame(doc, Start + 5), 319, 179);
        var crimson = PixelAt(Frame(doc, End - 1), 319, 179);
        Assert.True(white.R > 190 && white.G > 190 && white.B > 190, $"Expected a stark white void before the flip, got {white}.");
        Assert.True(crimson.R > 90 && crimson.G < 40 && crimson.R > crimson.G * 3, $"Expected a blood-crimson abyss after the flip, got {crimson}.");

        // The whole frame darkens from a bright white void into the crimson abyss.
        Assert.True(MeanGreen(doc, Start + 5) > 120, "Expected a bright world before the flip.");
        Assert.True(MeanGreen(doc, End - 1) < 60, "Expected a dark crimson world after the flip.");

        Assert.True(doc.Undo());
        Assert.Equal(before, doc.Snapshot.Manifest.Layers.Count);
        Assert.True(doc.Snapshot.Manifest.Layers.Single(layer => layer.Id == hero.Id).IsVisible);
    }

    [Fact]
    public void SilhouetteColorFlip_ClipsTheIncomingBackdropsToTheirOwnStarts()
    {
        var doc = EditorDocument.Create(320, 180);
        var hero = doc.ImportImage(HeroSprite(160, 160), "Hero");
        Assert.True(TensionPresetLibrary.ApplySilhouetteColorFlip(doc, hero.Id, Start, Flip, End));

        var timeline = Assert.IsType<ProjectTimeline>(doc.Snapshot.Manifest.Timeline);
        var abyss = timeline.Tracks.Single(track => doc.Snapshot.Manifest.Layers.Single(l => l.Id == track.LayerId).Name.Contains("Abyss"));
        var portal = timeline.Tracks.Single(track => doc.Snapshot.Manifest.Layers.Single(l => l.Id == track.LayerId).Name.Contains("Portal"));

        Assert.Equal(Flip - 2, abyss.InFrame);
        Assert.Equal(Flip - 1, portal.InFrame);
        Assert.Equal(End, abyss.OutFrame);
        Assert.Equal(End, portal.OutFrame);
        Assert.Equal(0, abyss.Opacity[0].Value, 6);
        Assert.Equal(1, abyss.Opacity[^1].Value, 6);
    }
}
