using Compositor.Core;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// Audit coverage for <see cref="GlitchTransitionLibrary"/>: every transition builds a valid project
/// on a normal and on both extreme canvases, changes real pixels on the cut, clips strictly inside
/// its own window, keys its peak exactly on the cut, renders byte-identical output for identical
/// arguments, publishes one history step, and refuses bad arguments without touching the document.
/// </summary>
public sealed class GlitchTransitionLibraryTests
{
    /// <summary>The cut every test transition is anchored on: far enough in that half the span still leads in.</summary>
    private const int Cut = 20;

    private static readonly string[] Effects = ["rgb_split", "whip_zoom", "ink_splatter", "film_burn", "halftone"];

    /// <summary>Canvases the library must hold up on: reference, the smallest sane frame, and a portrait 1080x1920 shot.</summary>
    public static TheoryData<int, int, string> CanvasEffects()
    {
        var data = new TheoryData<int, int, string>();
        foreach (var (width, height) in new[] { (320, 180), (64, 64), (1080, 1920) })
            foreach (string effect in Effects)
                data.Add(width, height, effect);
        return data;
    }

    public static TheoryData<string> AllEffects()
    {
        var data = new TheoryData<string>();
        foreach (string effect in Effects) data.Add(effect);
        return data;
    }

    private static int DefaultDuration(string effect) => effect switch
    {
        "rgb_split" => 8,
        "whip_zoom" => 10,
        "ink_splatter" => 12,
        "film_burn" => 14,
        _ => 10,
    };

    private static bool Apply(string effect, EditorDocument doc, int cutFrame, int? durationFrames = null, bool crimson = true)
    {
        int duration = durationFrames ?? DefaultDuration(effect);
        return effect switch
        {
            "rgb_split" => GlitchTransitionLibrary.ApplyRgbChromaticSplit(doc, cutFrame, duration),
            "whip_zoom" => GlitchTransitionLibrary.ApplyWhipZoomFlash(doc, cutFrame, duration),
            "ink_splatter" => GlitchTransitionLibrary.ApplyInkSplatterWipe(doc, cutFrame, duration, crimson),
            "film_burn" => GlitchTransitionLibrary.ApplyFilmBurnLeak(doc, cutFrame, duration),
            _ => GlitchTransitionLibrary.ApplyHalftoneDissolve(doc, cutFrame, duration),
        };
    }

    /// <summary>The window the library promises: the span straddles the cut and never leaves the timeline.</summary>
    private static (int First, int End) Window(int cutFrame, int span)
    {
        int first = Math.Max(0, cutFrame - span / 2);
        return (first, Math.Min(ProjectTimeline.MaxFrames, first + span));
    }

    private static Surface Frame(EditorDocument doc, int frame) =>
        new CanvasCompositor(AnimationEvaluator.Evaluate(doc.Snapshot, frame)).Render();

    private static byte[] FrameBytes(EditorDocument doc, int frame) => [.. Frame(doc, frame).Pixels];

    private static byte[] FrameBytes(ProjectSnapshot snapshot, int frame) =>
        [.. new CanvasCompositor(AnimationEvaluator.Evaluate(snapshot, frame)).Render().Pixels];

    private static (byte R, byte G, byte B, byte A) PixelAt(Surface surface, int x, int y)
    {
        int index = y * surface.Stride + x * 4;
        return (surface.Pixels[index], surface.Pixels[index + 1], surface.Pixels[index + 2], surface.Pixels[index + 3]);
    }

    /// <summary>
    /// A detailed stand-in for a finished shot: a warm/cool checkerboard rolled off by a diagonal
    /// gradient, so blurred, split and screened effects all have real edges to work on.
    /// </summary>
    private static Surface Plate(int width, int height)
    {
        var surface = new Surface(width, height);
        for (int y = 0; y < height; y++)
        {
            double ramp = y / (double)Math.Max(1, height - 1);
            for (int x = 0; x < width; x++)
            {
                int index = y * surface.Stride + x * 4;
                bool high = ((x / 16) + (y / 16) & 1) == 0;
                double shade = .35 + .65 * ramp;
                surface.Pixels[index] = (byte)(high ? 214 : 24 + 70 * shade);
                surface.Pixels[index + 1] = (byte)(high ? 118 : 18 + 46 * shade);
                surface.Pixels[index + 2] = (byte)(high ? 62 : 96 + 120 * shade);
                surface.Pixels[index + 3] = 255;
            }
        }
        return surface;
    }

    /// <summary>The pre-existing layer ids, so a test can look at only the tracks a transition added.</summary>
    private static HashSet<Guid> LayerIds(EditorDocument doc) => [.. doc.Snapshot.Manifest.Layers.Select(layer => layer.Id)];

    /// <summary>Frames whose pixels differ between two renders; a transition that does nothing scores 0.</summary>
    private static int ChangedPixels(Surface before, Surface after)
    {
        Assert.Equal(before.Pixels.Length, after.Pixels.Length);
        int changed = 0;
        for (int index = 0; index < before.Pixels.Length; index += 4)
        {
            if (before.Pixels[index] != after.Pixels[index] || before.Pixels[index + 1] != after.Pixels[index + 1]
                || before.Pixels[index + 2] != after.Pixels[index + 2] || before.Pixels[index + 3] != after.Pixels[index + 3])
                changed++;
        }
        return changed;
    }

    /// <summary>Asserts every track the transition added is clipped inside the promised window, keys included.</summary>
    private static void AssertNewTracksClipInside(EditorDocument doc, HashSet<Guid> before, int firstFrame, int endFrame)
    {
        var timeline = Assert.IsType<ProjectTimeline>(doc.Snapshot.Manifest.Timeline);
        var added = timeline.Tracks.Where(track => !before.Contains(track.LayerId)).ToArray();
        Assert.NotEmpty(added);
        foreach (var track in added)
        {
            Assert.True(track.InFrame >= firstFrame, $"A layer starts at {track.InFrame}, before the promised {firstFrame}.");
            Assert.True(track.OutFrame <= endFrame, $"A layer runs to {track.OutFrame}, past the promised {endFrame}.");
            Assert.True(track.OutFrame > track.InFrame, "A clip must stay open for at least one frame.");
            foreach (var property in Enum.GetValues<AnimationProperty>())
                foreach (var key in track.Keys(property))
                    Assert.True(key.Frame >= track.InFrame && key.Frame < track.OutFrame,
                        $"{property} key at {key.Frame} escapes the clip [{track.InFrame}, {track.OutFrame}).");
        }
    }

    /// <summary>Generated surfaces must stay premultiplied: no pixel may carry more color than alpha.</summary>
    private static void AssertPremultiplied(EditorDocument doc)
    {
        foreach (var image in doc.Snapshot.Images.Values)
            for (int index = 0; index < image.Pixels.Length; index += 4)
                Assert.True(image.Pixels[index] <= image.Pixels[index + 3] && image.Pixels[index + 1] <= image.Pixels[index + 3]
                    && image.Pixels[index + 2] <= image.Pixels[index + 3], "Generated pixels must stay premultiplied.");
    }

    [Theory]
    [MemberData(nameof(CanvasEffects))]
    public void EveryTransitionRendersOnTheCutAndUndoesInOneStep(int width, int height, string effect)
    {
        var doc = EditorDocument.Create(width, height);
        doc.ImportImage(Plate(width, height), "Shot");
        var before = LayerIds(doc);
        int images = doc.Snapshot.Images.Count;
        Surface untouched = Frame(doc, Cut);
        byte[] untouchedBytes = [.. untouched.Pixels];

        Assert.True(Apply(effect, doc, Cut), $"{effect} refused a {width}x{height} canvas.");

        ProjectValidator.Validate(doc.Snapshot.Manifest);
        var timeline = Assert.IsType<ProjectTimeline>(doc.Snapshot.Manifest.Timeline);
        Assert.True(timeline.IsValidFor(doc.Snapshot.Manifest.Layers), $"{effect} published a timeline the validator refuses.");
        Assert.True(doc.Snapshot.Manifest.Layers.Count > before.Count);

        var (first, end) = Window(Cut, DefaultDuration(effect));
        AssertNewTracksClipInside(doc, before, first, end);
        AssertPremultiplied(doc);

        // The cut must show the transition, on every canvas size and for every effect.
        Surface rendered = Frame(doc, Cut);
        Assert.NotEqual(untouchedBytes, [.. rendered.Pixels]);
        Assert.True(ChangedPixels(untouched, rendered) > width * height / 10,
            $"{effect} changed too few pixels to count as a transition at the cut.");

        Assert.True(doc.Undo());
        Assert.Equal(before.Count, doc.Snapshot.Manifest.Layers.Count);
        Assert.Equal(images, doc.Snapshot.Images.Count);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
        Assert.Equal(untouchedBytes, FrameBytes(doc, Cut));
    }

    [Theory]
    [MemberData(nameof(AllEffects))]
    public void NothingRendersOutsideTheTransitionWindow(string effect)
    {
        var doc = EditorDocument.Create(320, 180);
        doc.ImportImage(Plate(320, 180), "Shot");
        var (first, end) = Window(Cut, DefaultDuration(effect));
        byte[] leadBefore = FrameBytes(doc, first - 1);
        byte[] trailBefore = FrameBytes(doc, end);

        Assert.True(Apply(effect, doc, Cut));

        // Frames on either side of the clip must be pixel-identical to the untouched frame.
        Assert.Equal(leadBefore, FrameBytes(doc, first - 1));
        Assert.Equal(trailBefore, FrameBytes(doc, end));
        Assert.Equal(leadBefore, FrameBytes(doc, 0));
        Assert.Equal(trailBefore, FrameBytes(doc, end + 3));

        // ...while the middle of the clip is unmistakably changed.
        Assert.NotEqual(leadBefore, FrameBytes(doc, Cut));
    }

    [Theory]
    [MemberData(nameof(AllEffects))]
    public void SameArgumentsAlwaysRenderTheSameBytes(string effect)
    {
        var first = EditorDocument.Create(320, 180);
        var second = EditorDocument.Create(320, 180);
        first.ImportImage(Plate(320, 180), "Shot");
        second.ImportImage(Plate(320, 180), "Shot");

        Assert.True(Apply(effect, first, Cut));
        Assert.True(Apply(effect, second, Cut));

        var (windowStart, windowEnd) = Window(Cut, DefaultDuration(effect));
        foreach (int frame in new[] { windowStart, Cut, windowEnd - 1 })
            Assert.Equal(FrameBytes(first, frame), FrameBytes(second, frame));
    }

    [Theory]
    [MemberData(nameof(AllEffects))]
    public void TheEffectPeaksExactlyOnTheCutAndFadesToNothingOnBothEnds(string effect)
    {
        var doc = EditorDocument.Create(320, 180);
        var before = LayerIds(doc);
        var (first, end) = Window(Cut, DefaultDuration(effect));

        Assert.True(Apply(effect, doc, Cut));

        var timeline = Assert.IsType<ProjectTimeline>(doc.Snapshot.Manifest.Timeline);
        double peak = -1;
        int peakFrame = -1;
        foreach (var track in timeline.Tracks.Where(track => !before.Contains(track.LayerId)))
        {
            foreach (var key in track.EffectAmount)
            {
                if (key.Value > peak) { peak = key.Value; peakFrame = key.Frame; }
            }
        }

        Assert.True(peak > 0, $"{effect} keyed no effect amount at all.");
        Assert.Equal(Cut, peakFrame);

        // Both ends of the clip carry no effect at all, which is what stops it leaking onto a neighbor.
        foreach (var track in timeline.Tracks.Where(track => !before.Contains(track.LayerId)))
        {
            if (track.EffectAmount.Count == 0) continue;
            Assert.Equal(0d, track.EffectAmount[0].Value);
            Assert.Equal(first, track.EffectAmount[0].Frame);
            Assert.Equal(0d, track.EffectAmount[^1].Value);
            Assert.Equal(end - 1, track.EffectAmount[^1].Frame);
        }
    }

    [Theory]
    [MemberData(nameof(AllEffects))]
    public void InvalidArgumentsReturnFalseAndLeaveTheDocumentUntouched(string effect)
    {
        var doc = EditorDocument.Create(320, 180);
        int layers = doc.Snapshot.Manifest.Layers.Count, images = doc.Snapshot.Images.Count;

        foreach (int cut in new[] { -1, int.MinValue, ProjectTimeline.MaxFrames, int.MaxValue })
            Assert.False(Apply(effect, doc, cut), $"{effect} accepted the cut {cut}.");

        foreach (int duration in new[] { int.MinValue, -5, 0, 1, 2, 241, ProjectTimeline.MaxFrames })
            Assert.False(Apply(effect, doc, Cut, duration), $"{effect} accepted the duration {duration}.");

        Assert.Equal(layers, doc.Snapshot.Manifest.Layers.Count);
        Assert.Equal(images, doc.Snapshot.Images.Count);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
        Assert.False(doc.CanUndo);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    [Fact]
    public void ChromaticSplitRejectsNonFiniteAndOutOfRangeShifts()
    {
        var doc = EditorDocument.Create(320, 180);
        int layers = doc.Snapshot.Manifest.Layers.Count;

        Assert.False(GlitchTransitionLibrary.ApplyRgbChromaticSplit(doc, Cut, 8, double.NaN));
        Assert.False(GlitchTransitionLibrary.ApplyRgbChromaticSplit(doc, Cut, 8, double.PositiveInfinity));
        Assert.False(GlitchTransitionLibrary.ApplyRgbChromaticSplit(doc, Cut, 8, double.NegativeInfinity));
        Assert.False(GlitchTransitionLibrary.ApplyRgbChromaticSplit(doc, Cut, 8, -1));
        Assert.False(GlitchTransitionLibrary.ApplyRgbChromaticSplit(doc, Cut, 8, 100.5));

        Assert.Equal(layers, doc.Snapshot.Manifest.Layers.Count);
        Assert.Null(doc.Snapshot.Manifest.Timeline);

        // ...while both ends of the documented range, and the smallest span, are accepted.
        Assert.True(GlitchTransitionLibrary.ApplyRgbChromaticSplit(doc, Cut, 3, 0));
        Assert.True(GlitchTransitionLibrary.ApplyRgbChromaticSplit(doc, Cut, 240, 100));
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    [Fact]
    public void WhipZoomFlashUsesTheAccentAndRejectsBadChannels()
    {
        var cool = EditorDocument.Create(320, 180);
        var hot = EditorDocument.Create(320, 180);
        cool.ImportImage(Plate(320, 180), "Shot");
        hot.ImportImage(Plate(320, 180), "Shot");

        Assert.True(GlitchTransitionLibrary.ApplyWhipZoomFlash(cool, Cut, 10, new AdjustmentColor(.10, .48, 1)));
        Assert.True(GlitchTransitionLibrary.ApplyWhipZoomFlash(hot, Cut, 10, new AdjustmentColor(1, .18, .10)));
        Assert.NotEqual(FrameBytes(cool, Cut), FrameBytes(hot, Cut));

        var rejected = EditorDocument.Create(320, 180);
        int layers = rejected.Snapshot.Manifest.Layers.Count;
        Assert.False(GlitchTransitionLibrary.ApplyWhipZoomFlash(rejected, Cut, 10, new AdjustmentColor(double.NaN, .5, .5)));
        Assert.False(GlitchTransitionLibrary.ApplyWhipZoomFlash(rejected, Cut, 10, new AdjustmentColor(.5, double.PositiveInfinity, .5)));
        Assert.False(GlitchTransitionLibrary.ApplyWhipZoomFlash(rejected, Cut, 10, new AdjustmentColor(.5, .5, double.NegativeInfinity)));
        Assert.False(GlitchTransitionLibrary.ApplyWhipZoomFlash(rejected, Cut, 10, new AdjustmentColor(1.4, .5, .5)));
        Assert.Equal(layers, rejected.Snapshot.Manifest.Layers.Count);
        Assert.Null(rejected.Snapshot.Manifest.Timeline);
    }

    [Fact]
    public void InkSplatterWipePaintsTheFrameCrimsonOrBlackInkOnTheCut()
    {
        var paint = EditorDocument.Create(320, 180);
        var ink = EditorDocument.Create(320, 180);
        paint.ImportImage(Plate(320, 180), "Shot");
        ink.ImportImage(Plate(320, 180), "Shot");

        Assert.True(GlitchTransitionLibrary.ApplyInkSplatterWipe(paint, Cut, 12, isCrimson: true));
        Assert.True(GlitchTransitionLibrary.ApplyInkSplatterWipe(ink, Cut, 12, isCrimson: false));
        Assert.NotEqual(FrameBytes(paint, Cut), FrameBytes(ink, Cut));

        // The curtain holds full coverage across the cut, so the heart of the frame is the paint itself.
        Surface painted = Frame(paint, Cut), inked = Frame(ink, Cut);
        var paintPixel = PixelAt(painted, painted.Width / 2, painted.Height / 2);
        var inkPixel = PixelAt(inked, inked.Width / 2, inked.Height / 2);
        Assert.True(paintPixel.R > 120 && paintPixel.G < 90 && paintPixel.B < 110,
            $"Crimson paint expected at the cut, saw ({paintPixel.R}, {paintPixel.G}, {paintPixel.B}).");
        Assert.True(inkPixel.R < 80 && inkPixel.G < 80 && inkPixel.B < 90,
            $"Black ink expected at the cut, saw ({inkPixel.R}, {inkPixel.G}, {inkPixel.B}).");

        // The wipe really travels: the frame before the cut is only partly painted.
        Assert.NotEqual(FrameBytes(paint, Cut - 3), FrameBytes(paint, Cut));
    }

    [Theory]
    [MemberData(nameof(AllEffects))]
    public void RepeatedCallsStackWithoutConflictingNamesOrIds(string effect)
    {
        var doc = EditorDocument.Create(320, 180);
        int before = doc.Snapshot.Manifest.Layers.Count;

        Assert.True(Apply(effect, doc, Cut));
        int once = doc.Snapshot.Manifest.Layers.Count;
        Assert.True(Apply(effect, doc, Cut));
        Assert.Equal(before + 2 * (once - before), doc.Snapshot.Manifest.Layers.Count);

        ProjectValidator.Validate(doc.Snapshot.Manifest);
        var layers = doc.Snapshot.Manifest.Layers;
        Assert.Equal(layers.Count, layers.Select(layer => layer.Id).Distinct().Count());
        Assert.Equal(layers.Count, layers.Select(layer => layer.Name).Distinct().Count());

        Assert.True(doc.Undo());
        Assert.Equal(once, doc.Snapshot.Manifest.Layers.Count);
        Assert.True(doc.Undo());
        Assert.Equal(before, doc.Snapshot.Manifest.Layers.Count);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
    }

    [Theory]
    [MemberData(nameof(AllEffects))]
    public void TransitionsExtendATimelineWithoutShorteningIt(string effect)
    {
        var doc = EditorDocument.Create(320, 180);
        Assert.True(doc.SetAnimationSettings(300, 24, loop: true));
        Assert.True(doc.SetAnimationClip(doc.Snapshot.Manifest.Layers[0].Id, 0, 300));

        Assert.True(Apply(effect, doc, Cut));
        var timeline = Assert.IsType<ProjectTimeline>(doc.Snapshot.Manifest.Timeline);
        Assert.Equal(300, timeline.DurationFrames);
        Assert.Equal(24, timeline.FramesPerSecond);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    /// <summary>
    /// The MCP tool builds its layers on a copy of the saved package and writes the package back, so the
    /// generated pixels have to survive a real save and reload. This drives that exact path: save, load,
    /// apply, save again with only the pre-existing assets left untouched, then reload and re-render.
    /// </summary>
    [Theory]
    [MemberData(nameof(AllEffects))]
    public async Task SavingTheTransitionReloadsTheSameLayersAndPixels(string effect)
    {
        string folder = Path.Combine(AppContext.BaseDirectory, "glitch-save-" + Guid.NewGuid().ToString("N"));
        try
        {
            var authored = EditorDocument.Create(320, 180);
            authored.ImportImage(Plate(320, 180), "Shot");
            await ProjectStore.SaveAsync(authored.Snapshot, folder);

            var saved = await ProjectStore.LoadAsync(folder);
            var existing = saved.Manifest.Layers.Select(layer => layer.Id).ToHashSet();
            var document = new EditorDocument(saved);

            Assert.True(Apply(effect, document, Cut));
            var updated = document.Snapshot;
            ProjectValidator.Validate(updated.Manifest);

            // Everything already on disk stays untouched; the layers this call invented are the only
            // files that still have to be written. That is the same split the MCP tool saves with.
            var onDisk = updated.Manifest.Layers
                .Where(layer => existing.Contains(layer.Id))
                .Select(layer => layer.ImageFile).OfType<string>()
                .ToHashSet(StringComparer.Ordinal);
            await ProjectStore.SaveAsync(updated, folder, onDisk);

            var reloaded = await ProjectStore.LoadAsync(folder);
            ProjectValidator.Validate(reloaded.Manifest);
            Assert.Equal(updated.Manifest.Layers.Count, reloaded.Manifest.Layers.Count);
            Assert.Equal(updated.Images.Count, reloaded.Images.Count);
            Assert.True(reloaded.Manifest.Timeline is not null, $"{effect} lost its timeline across the save.");

            var (first, end) = Window(Cut, DefaultDuration(effect));
            foreach (int frame in new[] { first, Cut, end - 1 })
                Assert.Equal(FrameBytes(document, frame), FrameBytes(reloaded, frame));
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }
}
