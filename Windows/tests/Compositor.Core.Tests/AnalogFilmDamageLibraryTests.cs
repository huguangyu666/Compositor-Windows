using Compositor.Core;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// Audit and stress coverage for <see cref="AnalogFilmDamageLibrary"/>: every preset on a reference,
/// a tiny and a portrait canvas, the closed clip range, byte-identical determinism per seed, the gate
/// weave composing with animation a layer already carries, rejected arguments, and complete
/// single-step undo that puts pixels, layers and keys back exactly as they were.
/// </summary>
public sealed class AnalogFilmDamageLibraryTests
{
    /// <summary>The range every preset closes on: far enough in that a frame before it exists.</summary>
    private const int Start = 20;
    private const int End = 50;
    private const int Mid = (Start + End) / 2;

    private static readonly string[] Effects = ["scratches", "scanlines", "vhs", "weave"];

    /// <summary>The three presets that add their own generated layer.</summary>
    private static readonly string[] Overlays = ["scratches", "scanlines", "vhs"];

    public static TheoryData<string> AllEffects()
    {
        var data = new TheoryData<string>();
        foreach (string effect in Effects) data.Add(effect);
        return data;
    }

    public static TheoryData<string> OverlayEffects()
    {
        var data = new TheoryData<string>();
        foreach (string overlay in Overlays) data.Add(overlay);
        return data;
    }

    /// <summary>Canvases the library must hold up on: reference, the smallest sane frame, and a portrait shot.</summary>
    public static TheoryData<int, int, string> CanvasEffects()
    {
        var data = new TheoryData<int, int, string>();
        foreach (var (width, height) in new[] { (320, 180), (64, 64), (1080, 1920) })
            foreach (string effect in Effects)
                data.Add(width, height, effect);
        return data;
    }

    /// <summary>Canvases with one side at the minimum: a raster or a scratch has to survive a thin frame.</summary>
    public static TheoryData<int, int, string> ThinCanvases()
    {
        var data = new TheoryData<int, int, string>();
        foreach (var (width, height) in new[] { (1, 800), (1024, 1) })
            foreach (string overlay in Overlays)
                data.Add(width, height, overlay);
        return data;
    }

    /// <summary>Applies one preset over <c>[start, end)</c> on a document that already holds a shot.</summary>
    private static bool Apply(string effect, EditorDocument doc, int start = Start, int end = End) => effect switch
    {
        "scratches" => AnalogFilmDamageLibrary.ApplyFilmScratchesAndDust(doc, start, end),
        "scanlines" => AnalogFilmDamageLibrary.ApplyCrtScanlines(doc, start, end),
        "vhs" => AnalogFilmDamageLibrary.ApplyVhsTrackingGlitch(doc, start, end),
        _ => AnalogFilmDamageLibrary.ApplyFilmGateWeave(doc, Top(doc).Id, start, end),
    };

    private static Surface Frame(EditorDocument doc, int frame) =>
        new CanvasCompositor(AnimationEvaluator.Evaluate(doc.Snapshot, frame)).Render();

    private static byte[] FrameBytes(EditorDocument doc, int frame) => [.. Frame(doc, frame).Pixels];

    /// <summary>
    /// The topmost layer. On a document built by <see cref="Document"/> that is the imported shot, which
    /// is what the gate weave targets; once a preset has run it is the layer the preset just added,
    /// because every preset inserts above everything that was already there.
    /// </summary>
    private static ProjectLayerRecord Top(EditorDocument doc) => doc.Snapshot.Manifest.Layers[^1];

    /// <summary>The generated pixels of the layer a preset added, which is where its damage is measurable.</summary>
    private static Surface TopSurface(EditorDocument doc) => doc.Snapshot.Images[Top(doc).Id];

    /// <summary>Pixels carrying any ink on a generated surface; an empty sheet is a preset that did nothing.</summary>
    private static int Ink(Surface surface)
    {
        int inked = 0;
        for (int index = 3; index < surface.Pixels.Length; index += 4)
            if (surface.Pixels[index] != 0) inked++;
        return inked;
    }

    /// <summary>
    /// A detailed stand-in for a finished shot: a warm/cool checkerboard rolled off by a diagonal
    /// gradient, so a resampled, scaled or darkened frame really moves underneath the damage.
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

    /// <summary>A document holding the reference plate, which is what every pixel assertion renders.</summary>
    private static EditorDocument Document(int width = 320, int height = 180)
    {
        var doc = EditorDocument.Create(width, height);
        doc.ImportImage(Plate(width, height), "Shot");
        return doc;
    }

    private static HashSet<Guid> LayerIds(EditorDocument doc) => [.. doc.Snapshot.Manifest.Layers.Select(layer => layer.Id)];

    /// <summary>
    /// Proves no refused call published a history step: one undo takes the document back to the single
    /// background layer it was created with, and nothing is left to undo after that.
    /// </summary>
    private static void AssertNothingWasPublished(EditorDocument doc)
    {
        Assert.True(doc.Undo(), "A refused call must not leave a history step behind.");
        Assert.Single(doc.Snapshot.Manifest.Layers);
        Assert.False(doc.CanUndo);
    }

    /// <summary>Pixels that differ between two renders; a preset that does nothing scores 0.</summary>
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

    /// <summary>Asserts the tracks a preset added are clipped inside <c>[firstFrame, endFrame)</c>, keys included.</summary>
    private static void AssertNewTracksClipInside(EditorDocument doc, HashSet<Guid> before, int firstFrame, int endFrame)
    {
        var timeline = Assert.IsType<ProjectTimeline>(doc.Snapshot.Manifest.Timeline);
        var added = timeline.Tracks.Where(track => !before.Contains(track.LayerId)).ToArray();
        Assert.NotEmpty(added);
        foreach (var track in added)
        {
            Assert.Equal(firstFrame, track.InFrame);
            Assert.Equal(endFrame, track.OutFrame);
            foreach (var property in Enum.GetValues<AnimationProperty>())
                foreach (var key in track.Keys(property))
                    Assert.InRange(key.Frame, firstFrame, endFrame - 1);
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
    public void EveryPresetPaintsItsWindowAndUndoesInOneStep(int width, int height, string effect)
    {
        var doc = Document(width, height);
        var before = LayerIds(doc);
        int images = doc.Snapshot.Images.Count;
        Surface untouched = Frame(doc, Mid);
        byte[] untouchedBytes = [.. untouched.Pixels];

        Assert.True(Apply(effect, doc), $"{effect} refused a {width}x{height} canvas.");

        ProjectValidator.Validate(doc.Snapshot.Manifest);
        var timeline = Assert.IsType<ProjectTimeline>(doc.Snapshot.Manifest.Timeline);
        Assert.True(timeline.IsValidFor(doc.Snapshot.Manifest.Layers), $"{effect} published a timeline the validator refuses.");
        AssertPremultiplied(doc);

        if (effect == "weave")
        {
            // The weave adds no layer: it re-poses one that was already there, and it must key both
            // frames just outside the range so nothing before or after it moves.
            Assert.Equal(before.Count, doc.Snapshot.Manifest.Layers.Count);
            Assert.Equal(images, doc.Snapshot.Images.Count);
            var track = timeline.Tracks.Single(candidate => candidate.LayerId == Top(doc).Id);
            double centerX = Top(doc).Transform.Center.X;
            for (int frame = Start; frame < End; frame++)
                Assert.Contains(track.PositionX, key => key.Frame == frame);
            if (Start > 0) Assert.Contains(track.PositionX, key => key.Frame == Start - 1 && key.Value == centerX);
            Assert.Contains(track.PositionX, key => key.Frame >= Start && key.Frame < End && key.Value != centerX);
            Assert.All(track.Keys(AnimationProperty.ScaleX), key => Assert.True(key.Value > 0));
        }
        else
        {
            Assert.True(doc.Snapshot.Manifest.Layers.Count > before.Count);
            AssertNewTracksClipInside(doc, before, Start, End);
            Assert.True(Ink(TopSurface(doc)) > 0, $"{effect} generated an empty layer on a {width}x{height} canvas.");
        }

        Surface rendered = Frame(doc, Mid);
        Assert.NotEqual(untouchedBytes, [.. rendered.Pixels]);
        Assert.True(ChangedPixels(untouched, rendered) > 0, $"{effect} changed nothing at the middle of its window.");

        Assert.True(doc.Undo());
        Assert.Equal(before.Count, doc.Snapshot.Manifest.Layers.Count);
        Assert.Equal(images, doc.Snapshot.Images.Count);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
        Assert.Equal(untouchedBytes, FrameBytes(doc, Mid));
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    [Theory]
    [MemberData(nameof(AllEffects))]
    public void NothingRendersOutsideThePresetWindow(string effect)
    {
        var doc = Document();
        byte[] leadBefore = FrameBytes(doc, Start - 1);
        byte[] trailBefore = FrameBytes(doc, End);
        byte[] midBefore = FrameBytes(doc, Mid);

        Assert.True(Apply(effect, doc));

        // Frames on either side of the clip must be pixel-identical to the untouched frame, and the
        // middle of the clip unmistakably changed.
        Assert.Equal(leadBefore, FrameBytes(doc, Start - 1));
        Assert.Equal(trailBefore, FrameBytes(doc, End));
        Assert.Equal(leadBefore, FrameBytes(doc, 0));
        Assert.Equal(trailBefore, FrameBytes(doc, End + 3));
        Assert.Equal(trailBefore, FrameBytes(doc, 179));
        Assert.NotEqual(midBefore, FrameBytes(doc, Mid));
    }

    [Theory]
    [MemberData(nameof(AllEffects))]
    public void SameArgumentsAlwaysRenderTheSameBytes(string effect)
    {
        var first = Document();
        var second = Document();

        Assert.True(Apply(effect, first));
        Assert.True(Apply(effect, second));

        foreach (int frame in new[] { Start, Mid, End - 1 })
            Assert.Equal(FrameBytes(first, frame), FrameBytes(second, frame));

        if (effect != "weave")
            Assert.Equal(TopSurface(first).Pixels, TopSurface(second).Pixels);
    }

    [Theory]
    [MemberData(nameof(AllEffects))]
    public void RepeatedCallsStackWithoutConflictingNamesOrIds(string effect)
    {
        var doc = Document();
        int before = doc.Snapshot.Manifest.Layers.Count;

        Assert.True(Apply(effect, doc));
        int once = doc.Snapshot.Manifest.Layers.Count;
        Assert.True(Apply(effect, doc));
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
    public void InvalidRangesAndArgumentsAreRefusedWithoutTouchingTheDocument(string effect)
    {
        var doc = Document();
        int layers = doc.Snapshot.Manifest.Layers.Count, images = doc.Snapshot.Images.Count;
        byte[] untouched = FrameBytes(doc, Mid);

        Assert.False(Apply(effect, doc, Start, Start), "A one-frame range must be refused.");
        Assert.False(Apply(effect, doc, Start + 5, Start), "An inverted range must be refused.");
        Assert.False(Apply(effect, doc, -1, End), "A negative in point must be refused.");
        Assert.False(Apply(effect, doc, 0, ProjectTimeline.MaxFrames + 1), "A range past the timeline must be refused.");
        Assert.False(Apply(effect, doc, int.MinValue, End), "A range starting below zero must be refused.");
        Assert.False(Apply(effect, doc, 0, int.MaxValue), "A range ending past the timeline must be refused.");

        Assert.Equal(layers, doc.Snapshot.Manifest.Layers.Count);
        Assert.Equal(images, doc.Snapshot.Images.Count);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
        Assert.Equal(untouched, FrameBytes(doc, Mid));
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        AssertNothingWasPublished(doc);
    }

    [Fact]
    public void FilmPresetRejectsBadCountsAndOpacities()
    {
        var doc = Document();
        int layers = doc.Snapshot.Manifest.Layers.Count;

        Assert.False(AnalogFilmDamageLibrary.ApplyFilmScratchesAndDust(doc, Start, End, scratchCount: -1));
        Assert.False(AnalogFilmDamageLibrary.ApplyFilmScratchesAndDust(doc, Start, End, scratchCount: 65));
        Assert.False(AnalogFilmDamageLibrary.ApplyFilmScratchesAndDust(doc, Start, End, dustCount: -1));
        Assert.False(AnalogFilmDamageLibrary.ApplyFilmScratchesAndDust(doc, Start, End, dustCount: 401));
        Assert.False(AnalogFilmDamageLibrary.ApplyFilmScratchesAndDust(doc, Start, End, scratchCount: 0, dustCount: 0));
        Assert.False(AnalogFilmDamageLibrary.ApplyFilmScratchesAndDust(doc, Start, End, opacity: 0));
        Assert.False(AnalogFilmDamageLibrary.ApplyFilmScratchesAndDust(doc, Start, End, opacity: -0.2));
        Assert.False(AnalogFilmDamageLibrary.ApplyFilmScratchesAndDust(doc, Start, End, opacity: 1.2));
        Assert.False(AnalogFilmDamageLibrary.ApplyFilmScratchesAndDust(doc, Start, End, opacity: double.NaN));
        Assert.False(AnalogFilmDamageLibrary.ApplyFilmScratchesAndDust(doc, Start, End, opacity: double.PositiveInfinity));

        Assert.Equal(layers, doc.Snapshot.Manifest.Layers.Count);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
        AssertNothingWasPublished(doc);
    }

    [Fact]
    public void CrtPresetRejectsBadPitchAndOpacity()
    {
        var doc = Document();
        int layers = doc.Snapshot.Manifest.Layers.Count;

        Assert.False(AnalogFilmDamageLibrary.ApplyCrtScanlines(doc, Start, End, lineSpacingPx: 0));
        Assert.False(AnalogFilmDamageLibrary.ApplyCrtScanlines(doc, Start, End, lineSpacingPx: 65));
        Assert.False(AnalogFilmDamageLibrary.ApplyCrtScanlines(doc, Start, End, opacity: 0));
        Assert.False(AnalogFilmDamageLibrary.ApplyCrtScanlines(doc, Start, End, opacity: 2));
        Assert.False(AnalogFilmDamageLibrary.ApplyCrtScanlines(doc, Start, End, opacity: double.NaN));
        Assert.False(AnalogFilmDamageLibrary.ApplyCrtScanlines(doc, Start, End, opacity: double.NegativeInfinity));

        Assert.Equal(layers, doc.Snapshot.Manifest.Layers.Count);
        Assert.Null(doc.Snapshot.Manifest.Timeline);

        // ...while both ends of the documented ranges are accepted.
        Assert.True(AnalogFilmDamageLibrary.ApplyCrtScanlines(doc, Start, End, lineSpacingPx: 1, opacity: 1));
        Assert.True(AnalogFilmDamageLibrary.ApplyCrtScanlines(doc, Start, End, lineSpacingPx: 64, opacity: 0.05));
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    [Fact]
    public void TapePresetRejectsBadBandsAndIntensities()
    {
        var doc = Document();
        int layers = doc.Snapshot.Manifest.Layers.Count;

        Assert.False(AnalogFilmDamageLibrary.ApplyVhsTrackingGlitch(doc, Start, End, bandCount: 0));
        Assert.False(AnalogFilmDamageLibrary.ApplyVhsTrackingGlitch(doc, Start, End, bandCount: 13));
        Assert.False(AnalogFilmDamageLibrary.ApplyVhsTrackingGlitch(doc, Start, End, intensity: 0));
        Assert.False(AnalogFilmDamageLibrary.ApplyVhsTrackingGlitch(doc, Start, End, intensity: 1.5));
        Assert.False(AnalogFilmDamageLibrary.ApplyVhsTrackingGlitch(doc, Start, End, intensity: double.NaN));

        Assert.Equal(layers, doc.Snapshot.Manifest.Layers.Count);
        Assert.Null(doc.Snapshot.Manifest.Timeline);

        Assert.True(AnalogFilmDamageLibrary.ApplyVhsTrackingGlitch(doc, Start, End, bandCount: 12, intensity: 1));
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    [Fact]
    public void WeaveRejectsBadOffsetsAndTargetsThatCannotMove()
    {
        var doc = Document();
        Guid shot = Top(doc).Id;
        int layers = doc.Snapshot.Manifest.Layers.Count;

        Assert.False(AnalogFilmDamageLibrary.ApplyFilmGateWeave(doc, shot, Start, End, maxOffsetPx: 0));
        Assert.False(AnalogFilmDamageLibrary.ApplyFilmGateWeave(doc, shot, Start, End, maxOffsetPx: -1));
        Assert.False(AnalogFilmDamageLibrary.ApplyFilmGateWeave(doc, shot, Start, End, maxOffsetPx: 51));
        Assert.False(AnalogFilmDamageLibrary.ApplyFilmGateWeave(doc, shot, Start, End, maxOffsetPx: double.NaN));
        Assert.False(AnalogFilmDamageLibrary.ApplyFilmGateWeave(doc, shot, Start, End, maxOffsetPx: double.PositiveInfinity));
        Assert.False(AnalogFilmDamageLibrary.ApplyFilmGateWeave(doc, Guid.Empty, Start, End));
        Assert.False(AnalogFilmDamageLibrary.ApplyFilmGateWeave(doc, Guid.NewGuid(), Start, End));

        // A folder and an adjustment layer move no pixels, so the weave refuses them rather than
        // keying motion nobody can see.
        Assert.True(doc.AddFolder());
        Assert.False(AnalogFilmDamageLibrary.ApplyFilmGateWeave(doc, doc.Snapshot.Manifest.Layers[^1].Id, Start, End));
        var adjustment = doc.AddAdjustment(AdjustmentKind.VhsCrt);
        Assert.False(AnalogFilmDamageLibrary.ApplyFilmGateWeave(doc, adjustment.Id, Start, End));

        // Neither the refusals nor the two setup layers may leave a timeline or a stray key behind.
        Assert.Null(doc.Snapshot.Manifest.Timeline);
        Assert.Equal(layers + 2, doc.Snapshot.Manifest.Layers.Count);

        Assert.True(AnalogFilmDamageLibrary.ApplyFilmGateWeave(doc, shot, Start, End, maxOffsetPx: AnalogFilmDamageLibrary.MaxGateOffsetPx));
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    [Theory]
    [MemberData(nameof(ThinCanvases))]
    public void ThinCanvasesStillBuildAValidOverlay(int width, int height, string effect)
    {
        var doc = Document(width, height);
        var before = LayerIds(doc);

        Assert.True(Apply(effect, doc), $"{effect} refused a {width}x{height} canvas.");
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        AssertNewTracksClipInside(doc, before, Start, End);
        AssertPremultiplied(doc);
        Assert.True(Ink(TopSurface(doc)) > 0, $"{effect} generated an empty layer on a {width}x{height} canvas.");
    }

    [Theory]
    [MemberData(nameof(OverlayEffects))]
    public void DifferentSeedsSelectDifferentDamage(string effect)
    {
        var first = Document();
        var second = Document();

        bool Seed(EditorDocument doc, int seed) => effect switch
        {
            "scratches" => AnalogFilmDamageLibrary.ApplyFilmScratchesAndDust(doc, Start, End, seed: seed),
            "scanlines" => AnalogFilmDamageLibrary.ApplyCrtScanlines(doc, Start, End),
            _ => AnalogFilmDamageLibrary.ApplyVhsTrackingGlitch(doc, Start, End, seed: seed),
        };

        Assert.True(Seed(first, 42));
        Assert.True(Seed(second, 4242));

        // The CRT preset is a fixed raster on purpose, so only the seeded presets may move.
        if (effect == "scanlines") Assert.Equal(FrameBytes(first, Mid), FrameBytes(second, Mid));
        else Assert.NotEqual(FrameBytes(first, Mid), FrameBytes(second, Mid));
    }

    [Fact]
    public void WeaveKeepsTheTimelineRateClipAndTheAnimationTheLayerAlreadyHad()
    {
        var doc = Document();
        Guid shot = Top(doc).Id;
        Assert.True(doc.SetAnimationSettings(120, 24, loop: false));
        Assert.True(doc.SetAnimationClip(shot, 0, 120));
        Assert.True(doc.SetAnimationKeys(shot, 10, new Dictionary<AnimationProperty, double>
        {
            [AnimationProperty.Opacity] = 0.5,
        }));
        byte[] lead = FrameBytes(doc, Start - 1), trail = FrameBytes(doc, End + 1);

        Assert.True(AnalogFilmDamageLibrary.ApplyFilmGateWeave(doc, shot, Start, End, maxOffsetPx: 3, seed: 7));

        var timeline = Assert.IsType<ProjectTimeline>(doc.Snapshot.Manifest.Timeline);
        Assert.Equal(120, timeline.DurationFrames);
        Assert.Equal(24, timeline.FramesPerSecond);
        Assert.False(timeline.Loop);

        var track = timeline.Tracks.Single(candidate => candidate.LayerId == shot);
        Assert.Equal(0, track.InFrame);
        Assert.Equal(120, track.OutFrame);
        var opacity = Assert.Single(track.Opacity);
        Assert.Equal(10, opacity.Frame);
        Assert.Equal(0.5, opacity.Value, 6);

        // The weave rides the range and leaves both sides of it exactly as they were.
        Assert.Equal(lead, FrameBytes(doc, Start - 1));
        Assert.Equal(trail, FrameBytes(doc, End + 1));
        Assert.NotEqual(lead, FrameBytes(doc, Mid));
        ProjectValidator.Validate(doc.Snapshot.Manifest);

        Assert.True(doc.Undo());
        var restored = doc.Snapshot.Manifest.Timeline!.Tracks.Single(candidate => candidate.LayerId == shot);
        Assert.Empty(restored.PositionX);
        Assert.Single(restored.Opacity);
        Assert.Equal(lead, FrameBytes(doc, Start - 1));
        Assert.Equal(trail, FrameBytes(doc, End + 1));
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    [Fact]
    public void WeaveOnALayerThatAlreadyMovesKeepsItsOwnMotionAsTheBasis()
    {
        var doc = Document();
        Guid shot = Top(doc).Id;
        Assert.True(doc.SetAnimationSettings(90, 30, loop: true));
        Assert.True(doc.SetAnimationClip(shot, 0, 90));
        Assert.True(doc.SetAnimationKeys(shot, 0, new Dictionary<AnimationProperty, double>
        {
            [AnimationProperty.PositionX] = 40,
        }));
        int[] outside = [0, 15, 29, 60, 80, 89];
        var before = outside.ToDictionary(frame => frame, frame => FrameBytes(doc, frame));

        Assert.True(AnalogFilmDamageLibrary.ApplyFilmGateWeave(doc, shot, 30, 60));

        var track = doc.Snapshot.Manifest.Timeline!.Tracks.Single(candidate => candidate.LayerId == shot);
        // The weave samples the forty-pixel offset the layer already carried, so both frames just
        // outside the clip hold that same pose and the range in between rides on top of it.
        var lead = track.PositionX.Single(key => key.Frame == 29);
        var trail = track.PositionX.Single(key => key.Frame == 60);
        Assert.Equal(40, lead.Value, 6);
        Assert.Equal(40, trail.Value, 6);
        Assert.Contains(track.PositionX, key => key.Frame >= 30 && key.Frame < 60 && Math.Abs(key.Value - 40) > 0.05);

        // Nothing outside the clip may move: the anchors carry the layer's own pose and the frames
        // between keep the motion the layer already had.
        foreach (int frame in outside) Assert.Equal(before[frame], FrameBytes(doc, frame));
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    [Fact]
    public void PresetsGrowATimelineThatIsTooShortAndKeepTheRateItAlreadyRanAt()
    {
        var doc = Document();
        Guid background = doc.Snapshot.Manifest.Layers[0].Id;
        Assert.True(doc.SetAnimationSettings(60, 30, loop: true));
        Assert.True(doc.SetAnimationClip(background, 0, 60));

        foreach (string effect in Effects)
            Assert.True(Apply(effect, doc, 40, 80), $"{effect} refused a range past the timeline it found.");

        var timeline = Assert.IsType<ProjectTimeline>(doc.Snapshot.Manifest.Timeline);
        Assert.Equal(30, timeline.FramesPerSecond);
        Assert.Equal(80, timeline.DurationFrames);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    [Fact]
    public void CrtOverlayCarriesItsStrengthOnTheLayerOpacity()
    {
        var doc = Document();
        Assert.True(AnalogFilmDamageLibrary.ApplyCrtScanlines(doc, Start, End, lineSpacingPx: 3, opacity: 0.4));

        Assert.Equal(0.4, Top(doc).OpacityOrOne, 6);
        var timeline = Assert.IsType<ProjectTimeline>(doc.Snapshot.Manifest.Timeline);
        var track = timeline.Tracks.Single(candidate => candidate.LayerId == Top(doc).Id);
        Assert.Equal(Start, track.InFrame);
        Assert.Equal(End, track.OutFrame);
        Assert.Empty(track.Opacity);
        Assert.True(Ink(TopSurface(doc)) > 0);
    }
}
