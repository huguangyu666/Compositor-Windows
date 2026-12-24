using Compositor.Core;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// Audit and stress coverage for <see cref="AtmosphereBackdropLibrary"/>: every plate on standard and
/// degenerate canvases, the closed clip range, byte identical determinism, the single undo step, the
/// animation inside the window, extreme resolutions and the refusal of every illegal argument.
/// </summary>
public sealed class AtmosphereBackdropLibraryTests
{
    private const int Start = 20;
    private const int End = 50;
    private const int Mid = (Start + End) / 2;
    private const int LastFrameOfTimeline = 179;

    private static readonly string[] Backdrops = ["cyberpunk", "hyperspace", "smoke", "gradient"];

    /// <summary>The neon accent the cyberpunk plate is auditioned with.</summary>
    private static readonly AdjustmentColor Accent = new(.15, .95, 1.0);

    /// <summary>Top of the cinematic sky the gradient plate is auditioned with.</summary>
    private static readonly AdjustmentColor TopColor = new(.04, .07, .20);

    /// <summary>Bottom of the cinematic sky the gradient plate is auditioned with.</summary>
    private static readonly AdjustmentColor BottomColor = new(.98, .55, .30);

    public static TheoryData<string> BackdropNames()
    {
        var data = new TheoryData<string>();
        foreach (string backdrop in Backdrops) data.Add(backdrop);
        return data;
    }

    public static TheoryData<int, int, string> CanvasPresets()
    {
        var data = new TheoryData<int, int, string>();
        foreach (var (width, height) in new[] { (320, 180), (64, 64), (1080, 1920), (1, 800), (1024, 1) })
        foreach (string backdrop in Backdrops)
            data.Add(width, height, backdrop);
        return data;
    }

    /// <summary>Applies one plate over <c>[start, end)</c> and reports whether it was accepted.</summary>
    private static ProjectLayerRecord? Apply(string backdrop, EditorDocument doc, int start, int end) => backdrop switch
    {
        "cyberpunk" => AtmosphereBackdropLibrary.ApplyCyberpunkGridHorizon(doc, start, end,
            AtmosphereBackdropLibrary.DefaultHorizonFrac, Accent),
        "hyperspace" => AtmosphereBackdropLibrary.ApplyHyperspaceStarfield(doc, start, end),
        "smoke" => AtmosphereBackdropLibrary.ApplyVolumetricSmokeLayer(doc, start, end),
        "gradient" => AtmosphereBackdropLibrary.ApplyCinemaGradientSky(doc, start, end, TopColor, BottomColor),
        _ => throw new ArgumentOutOfRangeException(nameof(backdrop), backdrop, "Unknown backdrop."),
    };

    private static bool Put(string backdrop, EditorDocument doc, int start = Start, int end = End) =>
        Apply(backdrop, doc, start, end) is not null;

    private static Surface Frame(EditorDocument doc, int frame) =>
        new CanvasCompositor(AnimationEvaluator.Evaluate(doc.Snapshot, frame)).Render();

    private static byte[] FrameBytes(EditorDocument doc, int frame) => [.. Frame(doc, frame).Pixels];

    /// <summary>Pixels of a generated surface that carry any ink at all.</summary>
    private static int Inked(Surface surface)
    {
        int count = 0;
        for (int index = 3; index < surface.Pixels.Length; index += 4)
            if (surface.Pixels[index] != 0) count++;
        return count;
    }

    /// <summary>Pixels of a rendered frame that are neither the untouched white canvas nor transparent.</summary>
    private static int Painted(Surface surface)
    {
        int count = 0;
        for (int index = 0; index < surface.Pixels.Length; index += 4)
        {
            if (surface.Pixels[index + 3] != 255) count++;
            else if (surface.Pixels[index] != 255 || surface.Pixels[index + 1] != 255 || surface.Pixels[index + 2] != 255) count++;
        }
        return count;
    }

    /// <summary>Asserts every track the plate added closes exactly on the requested range.</summary>
    private static void AssertClipsInside(EditorDocument doc, int startFrame = Start, int endFrame = End)
    {
        var timeline = Assert.IsType<ProjectTimeline>(doc.Snapshot.Manifest.Timeline);
        Assert.NotEmpty(timeline.Tracks);
        foreach (var track in timeline.Tracks)
        {
            Assert.Equal(startFrame, track.InFrame);
            Assert.Equal(endFrame, track.OutFrame);
            foreach (var property in Enum.GetValues<AnimationProperty>())
                foreach (var key in track.Keys(property))
                    Assert.InRange(key.Frame, startFrame, endFrame - 1);
        }
    }

    /// <summary>A document whose canvas is legal on paper but far beyond any surface the editor can hold.</summary>
    private static EditorDocument OversizedCanvas(int width, int height) => new(new ProjectSnapshot
    {
        Manifest = new ProjectManifest { DocumentId = Guid.NewGuid(), Width = width, Height = height, Layers = [] },
        Images = new Dictionary<Guid, Surface>(),
        Masks = new Dictionary<Guid, MaskSurface>(),
    });

    [Theory]
    [MemberData(nameof(CanvasPresets))]
    public void EveryBackdrop_BuildsAValidProjectOnEveryCanvas(int width, int height, string backdrop)
    {
        var doc = EditorDocument.Create(width, height);
        int before = doc.Snapshot.Manifest.Layers.Count;

        Assert.True(Put(backdrop, doc), $"{backdrop} refused a {width}x{height} canvas.");
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        Assert.True(doc.Snapshot.Manifest.Layers.Count > before, $"{backdrop} added no layers.");
        AssertClipsInside(doc);
        Assert.True(doc.CanUndo, $"{backdrop} did not publish a history step.");

        // Every generated surface must be premultiplied: no pixel may carry more color than alpha.
        long ink = 0;
        foreach (var image in doc.Snapshot.Images.Values)
        {
            for (int index = 0; index < image.Pixels.Length; index += 4)
            {
                Assert.True(image.Pixels[index] <= image.Pixels[index + 3] && image.Pixels[index + 1] <= image.Pixels[index + 3]
                    && image.Pixels[index + 2] <= image.Pixels[index + 3], "Generated pixels must stay premultiplied.");
            }
            ink += Inked(image);
        }
        Assert.True(ink > 0, $"{backdrop} generated an empty plate on a {width}x{height} canvas.");
        // The requested frames must actually render pixels, not an untouched white canvas.
        Assert.True(Painted(Frame(doc, Mid)) > 0, $"{backdrop} rendered nothing on a {width}x{height} canvas.");
    }

    [Theory]
    [MemberData(nameof(BackdropNames))]
    public void NothingRendersOutsideTheRequestedRange(string backdrop)
    {
        var doc = EditorDocument.Create(320, 180);
        byte[] beforeStart = FrameBytes(doc, Start - 1);
        byte[] atEnd = FrameBytes(doc, End);
        byte[] atZero = FrameBytes(doc, 0);
        byte[] atLast = FrameBytes(doc, LastFrameOfTimeline);

        Assert.True(Put(backdrop, doc));
        AssertClipsInside(doc);

        // Frames on either side of the clip must be pixel identical to the untouched frame.
        Assert.Equal(beforeStart, FrameBytes(doc, Start - 1));
        Assert.Equal(atEnd, FrameBytes(doc, End));
        Assert.Equal(atZero, FrameBytes(doc, 0));
        Assert.Equal(atLast, FrameBytes(doc, LastFrameOfTimeline));
        // ...while the middle of the clip is unmistakably changed.
        Assert.NotEqual(beforeStart, FrameBytes(doc, Mid));
    }

    [Theory]
    [MemberData(nameof(BackdropNames))]
    public void SameArgumentsAlwaysRenderTheSameBytes(string backdrop)
    {
        var first = EditorDocument.Create(320, 180);
        var second = EditorDocument.Create(320, 180);

        Assert.True(Put(backdrop, first));
        Assert.True(Put(backdrop, second));

        foreach (int frame in new[] { Start, Mid, End - 1 })
            Assert.Equal(FrameBytes(first, frame), FrameBytes(second, frame));
    }

    [Theory]
    [MemberData(nameof(BackdropNames))]
    public void OneUndoRestoresLayersImagesTimelineAndPixels(string backdrop)
    {
        var doc = EditorDocument.Create(320, 180);
        int layers = doc.Snapshot.Manifest.Layers.Count;
        int images = doc.Snapshot.Images.Count;
        byte[] before = FrameBytes(doc, Mid);

        Assert.True(Put(backdrop, doc));
        Assert.NotEqual(before, FrameBytes(doc, Mid));

        Assert.True(doc.Undo());
        Assert.Equal(layers, doc.Snapshot.Manifest.Layers.Count);
        Assert.Equal(images, doc.Snapshot.Images.Count);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
        Assert.False(doc.CanUndo);
        Assert.Equal(before, FrameBytes(doc, Mid));
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    [Theory]
    [MemberData(nameof(BackdropNames))]
    public void RepeatedCallsStackWithoutConflictingNamesOrIds(string backdrop)
    {
        var doc = EditorDocument.Create(320, 180);
        int before = doc.Snapshot.Manifest.Layers.Count;

        Assert.True(Put(backdrop, doc));
        int once = doc.Snapshot.Manifest.Layers.Count;
        Assert.True(once > before);
        Assert.True(Put(backdrop, doc));
        Assert.Equal(before + 2 * (once - before), doc.Snapshot.Manifest.Layers.Count);

        ProjectValidator.Validate(doc.Snapshot.Manifest);
        Assert.Equal(doc.Snapshot.Manifest.Layers.Count, doc.Snapshot.Manifest.Layers.Select(layer => layer.Id).Distinct().Count());
        Assert.Equal(doc.Snapshot.Manifest.Layers.Count, doc.Snapshot.Manifest.Layers.Select(layer => layer.Name).Distinct().Count());
        AssertClipsInside(doc);

        Assert.True(doc.Undo());
        Assert.Equal(once, doc.Snapshot.Manifest.Layers.Count);
        Assert.True(doc.Undo());
        Assert.Equal(before, doc.Snapshot.Manifest.Layers.Count);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
    }

    [Theory]
    [MemberData(nameof(BackdropNames))]
    public void ThePlateMovesInsideItsWindow(string backdrop)
    {
        var doc = EditorDocument.Create(320, 180);
        Assert.True(Put(backdrop, doc));

        byte[] first = FrameBytes(doc, Start);
        byte[] middle = FrameBytes(doc, Mid);
        byte[] last = FrameBytes(doc, End - 1);

        // A backdrop is animated, not a still: the first third, the middle and the last frame of the
        // window are all different pictures.
        Assert.NotEqual(first, middle);
        Assert.NotEqual(middle, last);
    }

    [Theory]
    [MemberData(nameof(BackdropNames))]
    public void IllegalRangesAreRefusedWithoutTouchingTheDocument(string backdrop)
    {
        var doc = EditorDocument.Create(320, 180);
        int layers = doc.Snapshot.Manifest.Layers.Count, images = doc.Snapshot.Images.Count;

        Assert.Null(Apply(backdrop, doc, End, Start));                       // reversed
        Assert.Null(Apply(backdrop, doc, Start, Start));                     // empty
        Assert.Null(Apply(backdrop, doc, Start, Start + 1));                 // one frame
        Assert.Null(Apply(backdrop, doc, -1, End));                          // negative start
        Assert.Null(Apply(backdrop, doc, 0, ProjectTimeline.MaxFrames + 1)); // past the timeline ceiling

        Assert.Equal(layers, doc.Snapshot.Manifest.Layers.Count);
        Assert.Equal(images, doc.Snapshot.Images.Count);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
        Assert.False(doc.CanUndo);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    [Fact]
    public void CyberpunkRefusesInvalidAccents()
    {
        var doc = EditorDocument.Create(320, 180);
        int layers = doc.Snapshot.Manifest.Layers.Count;

        Assert.Null(AtmosphereBackdropLibrary.ApplyCyberpunkGridHorizon(doc, Start, End, .55, new AdjustmentColor(double.NaN, .5, .5)));
        Assert.Null(AtmosphereBackdropLibrary.ApplyCyberpunkGridHorizon(doc, Start, End, .55, new AdjustmentColor(.5, double.PositiveInfinity, .5)));
        Assert.Null(AtmosphereBackdropLibrary.ApplyCyberpunkGridHorizon(doc, Start, End, .55, new AdjustmentColor(.5, .5, -.1)));
        Assert.Null(AtmosphereBackdropLibrary.ApplyCyberpunkGridHorizon(doc, Start, End, .55, new AdjustmentColor(1.2, .5, .5)));

        Assert.Equal(layers, doc.Snapshot.Manifest.Layers.Count);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
        Assert.False(doc.CanUndo);
    }

    [Fact]
    public void HyperspaceRefusesStarCountsOutsideItsRange()
    {
        var doc = EditorDocument.Create(320, 180);
        int layers = doc.Snapshot.Manifest.Layers.Count;

        Assert.Null(AtmosphereBackdropLibrary.ApplyHyperspaceStarfield(doc, Start, End, 0));
        Assert.Null(AtmosphereBackdropLibrary.ApplyHyperspaceStarfield(doc, Start, End, AtmosphereBackdropLibrary.MinStarCount - 1));
        Assert.Null(AtmosphereBackdropLibrary.ApplyHyperspaceStarfield(doc, Start, End, AtmosphereBackdropLibrary.MaxStarCount + 1));
        Assert.Null(AtmosphereBackdropLibrary.ApplyHyperspaceStarfield(doc, Start, End, int.MaxValue));
        Assert.Null(AtmosphereBackdropLibrary.ApplyHyperspaceStarfield(doc, Start, End, int.MinValue));

        Assert.Equal(layers, doc.Snapshot.Manifest.Layers.Count);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
    }

    [Fact]
    public void SmokeRefusesInvalidTints()
    {
        var doc = EditorDocument.Create(320, 180);
        int layers = doc.Snapshot.Manifest.Layers.Count;

        Assert.Null(AtmosphereBackdropLibrary.ApplyVolumetricSmokeLayer(doc, Start, End, new AdjustmentColor(double.NaN, 0, 0)));
        Assert.Null(AtmosphereBackdropLibrary.ApplyVolumetricSmokeLayer(doc, Start, End, new AdjustmentColor(0, double.NegativeInfinity, 0)));
        Assert.Null(AtmosphereBackdropLibrary.ApplyVolumetricSmokeLayer(doc, Start, End, new AdjustmentColor(0, 0, 2)));

        Assert.Equal(layers, doc.Snapshot.Manifest.Layers.Count);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
    }

    [Fact]
    public void GradientRefusesMissingAndInvalidColors()
    {
        var doc = EditorDocument.Create(320, 180);
        int layers = doc.Snapshot.Manifest.Layers.Count;

        Assert.Null(AtmosphereBackdropLibrary.ApplyCinemaGradientSky(doc, Start, End, null!, BottomColor));
        Assert.Null(AtmosphereBackdropLibrary.ApplyCinemaGradientSky(doc, Start, End, TopColor, null!));
        Assert.Null(AtmosphereBackdropLibrary.ApplyCinemaGradientSky(doc, Start, End, new AdjustmentColor(double.NaN, 0, 0), BottomColor));
        Assert.Null(AtmosphereBackdropLibrary.ApplyCinemaGradientSky(doc, Start, End, TopColor, new AdjustmentColor(0, 0, 1.5)));

        Assert.Equal(layers, doc.Snapshot.Manifest.Layers.Count);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
        Assert.False(doc.CanUndo);
    }

    [Fact]
    public void EveryPresetThrowsOnAMissingDocument()
    {
        Assert.Throws<ArgumentNullException>(() => AtmosphereBackdropLibrary.ApplyCyberpunkGridHorizon(null!, Start, End));
        Assert.Throws<ArgumentNullException>(() => AtmosphereBackdropLibrary.ApplyHyperspaceStarfield(null!, Start, End));
        Assert.Throws<ArgumentNullException>(() => AtmosphereBackdropLibrary.ApplyVolumetricSmokeLayer(null!, Start, End));
        Assert.Throws<ArgumentNullException>(() => AtmosphereBackdropLibrary.ApplyCinemaGradientSky(null!, Start, End, TopColor, BottomColor));
    }

    [Fact]
    public void NonFiniteNumbersFallBackToTheirDocumentedDefaults()
    {
        var fine = EditorDocument.Create(320, 180);
        var fallback = EditorDocument.Create(320, 180);
        Assert.NotNull(AtmosphereBackdropLibrary.ApplyCyberpunkGridHorizon(fine, Start, End));
        Assert.NotNull(AtmosphereBackdropLibrary.ApplyCyberpunkGridHorizon(fallback, Start, End, double.NaN));
        Assert.Equal(FrameBytes(fine, Mid), FrameBytes(fallback, Mid));

        fine = EditorDocument.Create(320, 180);
        fallback = EditorDocument.Create(320, 180);
        Assert.NotNull(AtmosphereBackdropLibrary.ApplyVolumetricSmokeLayer(fine, Start, End));
        Assert.NotNull(AtmosphereBackdropLibrary.ApplyVolumetricSmokeLayer(fallback, Start, End, null, double.NaN));
        Assert.Equal(FrameBytes(fine, Mid), FrameBytes(fallback, Mid));

        fine = EditorDocument.Create(320, 180);
        fallback = EditorDocument.Create(320, 180);
        Assert.NotNull(AtmosphereBackdropLibrary.ApplyVolumetricSmokeLayer(fine, Start, End, null, .3));
        Assert.NotNull(AtmosphereBackdropLibrary.ApplyVolumetricSmokeLayer(fallback, Start, End, null, double.PositiveInfinity));
        Assert.NotEqual(FrameBytes(fine, Mid), FrameBytes(fallback, Mid));
    }

    [Fact]
    public void FiniteNumbersOutsideTheirRangeAreClamped()
    {
        var atMax = EditorDocument.Create(320, 180);
        var beyond = EditorDocument.Create(320, 180);
        Assert.NotNull(AtmosphereBackdropLibrary.ApplyCyberpunkGridHorizon(atMax, Start, End, AtmosphereBackdropLibrary.MaxHorizonFrac));
        Assert.NotNull(AtmosphereBackdropLibrary.ApplyCyberpunkGridHorizon(beyond, Start, End, 9));
        Assert.Equal(FrameBytes(atMax, Mid), FrameBytes(beyond, Mid));

        var opaque = EditorDocument.Create(320, 180);
        var flooded = EditorDocument.Create(320, 180);
        Assert.NotNull(AtmosphereBackdropLibrary.ApplyVolumetricSmokeLayer(opaque, Start, End, null, 1));
        Assert.NotNull(AtmosphereBackdropLibrary.ApplyVolumetricSmokeLayer(flooded, Start, End, null, 5));
        Assert.Equal(FrameBytes(opaque, Mid), FrameBytes(flooded, Mid));
    }

    [Theory]
    [MemberData(nameof(BackdropNames))]
    public void CanvasesThatCannotHoldTheSurfacesAreRefused(string backdrop)
    {
        // A legal manifest can describe a canvas nothing can be rasterized into: the plates must refuse
        // before allocating a byte, instead of throwing out of the pixel budget.
        var wide = OversizedCanvas(30_000, 30_000);
        Assert.Null(Apply(backdrop, wide, Start, End));
        Assert.Empty(wide.Snapshot.Manifest.Layers);
        Assert.Null(wide.Snapshot.Manifest.Timeline);
        Assert.False(wide.CanUndo);

        var tall = OversizedCanvas(30_000, 9_000);
        Assert.Null(Apply(backdrop, tall, Start, End));
        Assert.False(tall.CanUndo);
    }

    [Fact]
    public void FullWidthCanvasesStillRenderEveryPlate()
    {
        var doc = EditorDocument.Create(30_000, 1);
        int before = doc.Snapshot.Manifest.Layers.Count;

        Assert.True(Put("cyberpunk", doc));
        Assert.True(doc.Snapshot.Manifest.Layers.Count > before);
        AssertClipsInside(doc);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    [Fact]
    public void ExistingTimelineIsExtendedWithoutMovingTheClip()
    {
        var doc = EditorDocument.Create(320, 180);
        Assert.True(doc.SetAnimationSettings(24, 24, true));
        int duration = doc.Snapshot.Manifest.Timeline!.DurationFrames;

        Assert.True(Put("gradient", doc));
        var timeline = Assert.IsType<ProjectTimeline>(doc.Snapshot.Manifest.Timeline);
        Assert.True(timeline.DurationFrames >= End);
        AssertClipsInside(doc);
        Assert.True(Painted(Frame(doc, End - 1)) > 0);

        Assert.True(doc.Undo());
        Assert.Equal(duration, doc.Snapshot.Manifest.Timeline!.DurationFrames);
    }

    [Fact]
    public void SeedsAndColorsChangeTheArtwork()
    {
        var blue = EditorDocument.Create(320, 180);
        var magenta = EditorDocument.Create(320, 180);
        Assert.NotNull(AtmosphereBackdropLibrary.ApplyCyberpunkGridHorizon(blue, Start, End, .55, new AdjustmentColor(.15, .95, 1.0)));
        Assert.NotNull(AtmosphereBackdropLibrary.ApplyCyberpunkGridHorizon(magenta, Start, End, .55, new AdjustmentColor(1.0, .12, .72)));
        Assert.NotEqual(FrameBytes(blue, Mid), FrameBytes(magenta, Mid));

        var seeded = EditorDocument.Create(320, 180);
        var reseeded = EditorDocument.Create(320, 180);
        Assert.NotNull(AtmosphereBackdropLibrary.ApplyHyperspaceStarfield(seeded, Start, End, 160, 42));
        Assert.NotNull(AtmosphereBackdropLibrary.ApplyHyperspaceStarfield(reseeded, Start, End, 160, 43));
        Assert.NotEqual(FrameBytes(seeded, Mid), FrameBytes(reseeded, Mid));

        var sparse = EditorDocument.Create(320, 180);
        Assert.NotNull(AtmosphereBackdropLibrary.ApplyHyperspaceStarfield(sparse, Start, End, AtmosphereBackdropLibrary.MinStarCount, 42));
        Assert.NotEqual(FrameBytes(seeded, Mid), FrameBytes(sparse, Mid));

        var crimson = EditorDocument.Create(320, 180);
        var violet = EditorDocument.Create(320, 180);
        Assert.NotNull(AtmosphereBackdropLibrary.ApplyVolumetricSmokeLayer(crimson, Start, End, new AdjustmentColor(.62, .07, .12), .55, 42));
        Assert.NotNull(AtmosphereBackdropLibrary.ApplyVolumetricSmokeLayer(violet, Start, End, new AdjustmentColor(.35, .0, 1.0), .55, 42));
        Assert.NotEqual(FrameBytes(crimson, Mid), FrameBytes(violet, Mid));

        var dusk = EditorDocument.Create(320, 180);
        Assert.NotNull(AtmosphereBackdropLibrary.ApplyCinemaGradientSky(dusk, Start, End, TopColor, BottomColor));
        Assert.NotEqual(FrameBytes(dusk, Mid), FrameBytes(crimson, Mid));

        var still = EditorDocument.Create(320, 180);
        Assert.NotNull(AtmosphereBackdropLibrary.ApplyCinemaGradientSky(still, Start, End, TopColor, BottomColor, false));
        Assert.NotEqual(FrameBytes(dusk, Mid), FrameBytes(still, Mid));
        // A static sky still renders inside its window, it simply does not change from frame to frame.
        Assert.Equal(FrameBytes(still, Start), FrameBytes(still, End - 1));
        Assert.True(Painted(Frame(still, Mid)) > 0);
    }

    [Fact]
    public void HorizonControlsWhereTheFloorStarts()
    {
        var high = EditorDocument.Create(320, 180);
        var low = EditorDocument.Create(320, 180);
        Assert.NotNull(AtmosphereBackdropLibrary.ApplyCyberpunkGridHorizon(high, Start, End, AtmosphereBackdropLibrary.MinHorizonFrac));
        Assert.NotNull(AtmosphereBackdropLibrary.ApplyCyberpunkGridHorizon(low, Start, End, AtmosphereBackdropLibrary.MaxHorizonFrac));
        Assert.NotEqual(FrameBytes(high, Mid), FrameBytes(low, Mid));

        var surface = Frame(high, Mid);
        var lowSurface = Frame(low, Mid);
        // The low horizon keeps more floor in frame, so its bottom third is brighter than the high one's.
        Assert.True(Brightness(lowSurface, 2 * 180 / 3, 180) > Brightness(surface, 2 * 180 / 3, 180));
    }

    private static long Brightness(Surface surface, int top, int bottom)
    {
        long total = 0;
        for (int y = Math.Max(0, top); y < Math.Min(surface.Height, bottom); y++)
            for (int x = 0; x < surface.Width; x++)
            {
                int index = y * surface.Stride + x * 4;
                total += surface.Pixels[index] + surface.Pixels[index + 1] + surface.Pixels[index + 2];
            }
        return total;
    }

    [Theory]
    [InlineData(320, 180)]
    [InlineData(64, 64)]
    public void PlatesStackOnOneDocumentWithoutSharingNames(int width, int height)
    {
        var doc = EditorDocument.Create(width, height);
        int before = doc.Snapshot.Manifest.Layers.Count;
        foreach (string backdrop in Backdrops)
            Assert.True(Put(backdrop, doc));

        ProjectValidator.Validate(doc.Snapshot.Manifest);
        Assert.True(doc.Snapshot.Manifest.Layers.Count > before + Backdrops.Length);
        Assert.Equal(doc.Snapshot.Manifest.Layers.Count, doc.Snapshot.Manifest.Layers.Select(layer => layer.Name).Distinct().Count());
        AssertClipsInside(doc);
    }

    [Theory]
    [MemberData(nameof(BackdropNames))]
    public void TheReturnedHandleIsSelectedAndStored(string backdrop)
    {
        var doc = EditorDocument.Create(320, 180);
        var created = Apply(backdrop, doc, Start, End);
        Assert.NotNull(created);
        var layer = created!;

        // The layer a plate hands back is the one the caller works with: it is selected, its pixels are
        // in the document, and its own clip is exactly the requested window.
        Assert.Equal(layer.Id, doc.Snapshot.Manifest.ActiveLayerId);
        Assert.True(doc.Snapshot.Images.ContainsKey(layer.Id));
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        var timeline = Assert.IsType<ProjectTimeline>(doc.Snapshot.Manifest.Timeline);
        var track = Assert.Single(timeline.Tracks, candidate => candidate.LayerId == layer.Id);
        Assert.Equal(Start, track.InFrame);
        Assert.Equal(End, track.OutFrame);
    }
}
