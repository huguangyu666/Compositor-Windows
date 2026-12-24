using Compositor.Core;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// The echo and afterimage trail engine: the three moves checked as pure arithmetic first (an echo
/// stack that dims by its decay factor, a burst that grows and drains ring by ring), then the
/// document edits themselves — the exact ghost count, the opacity falloff, the per-ghost frame delay,
/// the channel separation, the placement growth, the untouched source layer, one Undo per call, and
/// every malformed request refused without touching the project or its history.
/// </summary>
public sealed class MotionEchoTrailLibraryTests
{
    private const int StageWidth = 640, StageHeight = 360;
    private const int Fps = 24;
    private const int CardWidth = 120, CardHeight = 80;

    // Every moving card is clipped to these frames and animated across them, so a delay of one frame
    // is visible in the clip window and in every key.
    private const int ClipIn = 10, ClipOut = 60;
    private const int TimelineFrames = 120;

    // ---- pure arithmetic ----

    [Fact]
    public void TimeEchoOpacityFallsAwayByTheDecayFactor()
    {
        Assert.Equal(.65, MotionEchoTrailLibrary.EchoOpacity(1, .65, 1), 12);
        Assert.Equal(.4225, MotionEchoTrailLibrary.EchoOpacity(1, .65, 2), 12);
        Assert.Equal(Math.Pow(.65, 4), MotionEchoTrailLibrary.EchoOpacity(1, .65, 4), 12);

        // A dim source stays dimmer than a bright one, and the falloff is monotonic at every step.
        double previous = 1;
        for (int index = 1; index <= MotionEchoTrailLibrary.MaxEchoCount; index++)
        {
            double opacity = MotionEchoTrailLibrary.EchoOpacity(.8, .65, index);
            Assert.InRange(opacity, 0, 1);
            Assert.True(opacity < previous, $"ghost {index} did not fall away");
            previous = opacity;
        }

        // A decay of exactly 1 is a flat stack, which is the brightest the move allows.
        Assert.Equal(.5, MotionEchoTrailLibrary.EchoOpacity(.5, 1, 9), 12);
        // Non-finite input falls back to a usable value instead of poisoning the key.
        Assert.True(double.IsFinite(MotionEchoTrailLibrary.EchoOpacity(double.NaN, double.NaN, 3)));
    }

    [Fact]
    public void ZoomBurstRingsGrowAndDimRingByRing()
    {
        Assert.Equal(1.08, MotionEchoTrailLibrary.ZoomBurstScale(.08, 1), 12);
        Assert.Equal(1.16, MotionEchoTrailLibrary.ZoomBurstScale(.08, 2), 12);
        Assert.Equal(1.32, MotionEchoTrailLibrary.ZoomBurstScale(.08, 4), 12);

        Assert.Equal(.5, MotionEchoTrailLibrary.ZoomBurstOpacity(.5, 1), 12);
        double previous = 1;
        for (int index = 1; index <= MotionEchoTrailLibrary.MaxCopyCount; index++)
        {
            double opacity = MotionEchoTrailLibrary.ZoomBurstOpacity(.5, index);
            Assert.InRange(opacity, 0, 1);
            Assert.True(opacity < previous, $"ring {index} did not fall away");
            previous = opacity;
        }
        Assert.Equal(MotionEchoTrailLibrary.ZoomBurstDecay, MotionEchoTrailLibrary.ZoomBurstOpacity(1, 2), 12);

        // The rings always grow: an index of zero or below is the first ring, not a shrunken one.
        Assert.Equal(1.08, MotionEchoTrailLibrary.ZoomBurstScale(.08, 0), 12);
        Assert.Equal(1.08, MotionEchoTrailLibrary.ZoomBurstScale(.08, -3), 12);
    }

    // ---- time echo ----

    [Fact]
    public void TimeEchoBuildsADelayedFadedStackAndLeavesTheSourceAlone()
    {
        var document = EditorDocument.Create(StageWidth, StageHeight);
        Guid hero = AddMovingCard(document);
        int layersBefore = document.LayerCount;
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);

        Assert.True(MotionEchoTrailLibrary.ApplyTimeEchoTrails(document, hero));
        Assert.Null(Record.Exception(() => ProjectValidator.Validate(document.Snapshot.Manifest)));
        Assert.Equal(layersBefore + MotionEchoTrailLibrary.DefaultEchoCount, document.LayerCount);

        // The timeline the move works inside is the one that was already there, unchanged in length.
        var timeline = Timeline(document);
        Assert.Equal(TimelineFrames, timeline.DurationFrames);
        Assert.Equal(Fps, timeline.FramesPerSecond);

        var source = Layer(document, hero);
        var sourceTrack = Track(document, hero);
        double previous = source.OpacityOrOne;

        for (int index = 1; index <= MotionEchoTrailLibrary.DefaultEchoCount; index++)
        {
            var ghost = Layer(document, $"Hero echo {index}");
            var ghostTrack = Track(document, ghost.Id);

            // Opacity: exactly the documented decay, and dimmer than every ghost before it.
            double expected = MotionEchoTrailLibrary.EchoOpacity(1, MotionEchoTrailLibrary.DefaultDecayFactor, index);
            Assert.Equal(expected, ghost.Opacity ?? 0, 12);
            Assert.True((ghost.Opacity ?? 0) < previous, $"echo {index} did not fade");
            previous = ghost.Opacity ?? 0;

            // Time: the clip window and every key arrive index * frameDelay frames late.
            int delay = MotionEchoTrailLibrary.DefaultFrameDelay * index;
            Assert.Equal(ClipIn + delay, ghostTrack.InFrame);
            Assert.Equal(ClipOut + delay, ghostTrack.OutFrame);
            Assert.Equal([ClipIn + delay, ClipIn + delay + 25, ClipOut - 1 + delay],
                ghostTrack.PositionX.Select(key => key.Frame));
            Assert.Equal([100.0, 300.0, 520.0], ghostTrack.PositionX.Select(key => key.Value));

            // The ghost replays the motion its layer had a little earlier, frame for frame.
            double late = AnimationEvaluator.Sample(ghostTrack.PositionX, 30 + delay, 0);
            Assert.Equal(AnimationEvaluator.Sample(sourceTrack.PositionX, 30, 0), late, 12);

            // The ghost is a copy of the picture and of the placement, holding the same asset.
            Assert.Same(document.Snapshot.Images.GetValueOrDefault(hero), document.Snapshot.Images.GetValueOrDefault(ghost.Id));
            Assert.Equal(source.Transform, ghost.Transform);
            Assert.True(ghost.IsVisible);
        }

        // The source kept its clip, its keys, its opacity and its placement.
        Assert.Equal(ClipIn, sourceTrack.InFrame);
        Assert.Equal(ClipOut, sourceTrack.OutFrame);
        Assert.Equal([ClipIn, ClipIn + 25, ClipOut - 1], sourceTrack.PositionX.Select(key => key.Frame));
        Assert.Equal(1.0, source.OpacityOrOne);

        // One Undo puts the whole stack back, layer list and all.
        Assert.True(document.Undo());
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
        Assert.Equal(layersBefore, document.LayerCount);
    }

    [Fact]
    public void TimeEchoClampsItsTailToTheEndOfTheShotInsteadOfGrowingIt()
    {
        var document = EditorDocument.Create(StageWidth, StageHeight);
        // A clip that ends two frames before the shot does, so the delayed windows run off the end.
        Guid late = AddMovingCard(document, clipIn: 100, clipOut: 118, name: "Late");
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);

        Assert.True(MotionEchoTrailLibrary.ApplyTimeEchoTrails(document, late, echoCount: 2, frameDelay: 2, decayFactor: .5));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        // The duration is never rewritten; the ghosts simply end where the shot ends.
        Assert.Equal(TimelineFrames, Timeline(document).DurationFrames);
        var first = Track(document, Layer(document, "Late echo 1").Id);
        var second = Track(document, Layer(document, "Late echo 2").Id);
        Assert.Equal(102, first.InFrame);
        Assert.Equal(TimelineFrames, first.OutFrame);
        Assert.Equal(104, second.InFrame);
        Assert.Equal(TimelineFrames, second.OutFrame);

        // Keys that a delay would push past the end are dropped rather than left illegal.
        Assert.All(first.PositionX, key => Assert.InRange(key.Frame, 102, TimelineFrames - 1));
        Assert.All(second.PositionX, key => Assert.InRange(key.Frame, 104, TimelineFrames - 1));
        Assert.NotEmpty(second.PositionX);

        Assert.True(document.Undo());
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
    }

    // ---- chromatic ghosts ----

    [Fact]
    public void ChromaticGhostsSeparateRedAndCyanOneDelayApart()
    {
        var document = EditorDocument.Create(StageWidth, StageHeight);
        Guid hero = AddMovingCard(document);
        int layersBefore = document.LayerCount;
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);

        Assert.True(MotionEchoTrailLibrary.ApplyChromaticGhostTrails(document, hero));
        Assert.Null(Record.Exception(() => ProjectValidator.Validate(document.Snapshot.Manifest)));
        Assert.Equal(layersBefore + MotionEchoTrailLibrary.ChromaticGhostCount, document.LayerCount);

        var red = Layer(document, "Hero chroma red");
        var cyan = Layer(document, "Hero chroma cyan");
        var sourceImage = document.Snapshot.Images[hero];
        var redImage = document.Snapshot.Images[red.Id];
        var cyanImage = document.Snapshot.Images[cyan.Id];

        // The separation is a pixel operation, so each ghost owns its own surface and the source keeps
        // the picture it started with.
        Assert.NotSame(sourceImage, redImage);
        Assert.NotSame(sourceImage, cyanImage);
        Assert.NotSame(redImage, cyanImage);
        AssertRedOnly(redImage);
        AssertCyanOnly(cyanImage);
        for (int index = 0; index < sourceImage.Pixels.Length; index += 4)
        {
            Assert.Equal((byte)255, sourceImage.Pixels[index + 1]);
            Assert.Equal((byte)255, sourceImage.Pixels[index + 2]);
        }

        // Both ghosts render at the requested opacity, one delay then two delays late.
        Assert.Equal(.45, red.Opacity ?? 0, 12);
        Assert.Equal(.45, cyan.Opacity ?? 0, 12);
        var redTrack = Track(document, red.Id);
        var cyanTrack = Track(document, cyan.Id);
        Assert.Equal(ClipIn + MotionEchoTrailLibrary.DefaultFrameDelay, redTrack.InFrame);
        Assert.Equal(ClipOut + MotionEchoTrailLibrary.DefaultFrameDelay, redTrack.OutFrame);
        Assert.Equal(ClipIn + 2 * MotionEchoTrailLibrary.DefaultFrameDelay, cyanTrack.InFrame);
        Assert.Equal(ClipOut + 2 * MotionEchoTrailLibrary.DefaultFrameDelay, cyanTrack.OutFrame);
        Assert.Equal(ClipOut - ClipIn, cyanTrack.OutFrame - cyanTrack.InFrame);

        // The keys travelled with the clip, exactly as they did for the time echo.
        Assert.Equal([ClipIn + 2, ClipIn + 27, ClipOut - 1 + 2], redTrack.PositionX.Select(key => key.Frame));

        // The source's own clip and image are untouched.
        var sourceTrack = Track(document, hero);
        Assert.Equal(ClipIn, sourceTrack.InFrame);
        Assert.Equal(ClipOut, sourceTrack.OutFrame);
        Assert.Equal(1.0, Layer(document, hero).OpacityOrOne);

        Assert.True(document.Undo());
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
        Assert.Equal(layersBefore, document.LayerCount);
        Assert.False(document.Snapshot.Images.ContainsKey(red.Id));
        Assert.False(document.Snapshot.Images.ContainsKey(cyan.Id));
    }

    // ---- zoom burst ----

    [Fact]
    public void ZoomBurstRingsGrowAroundTheSameCenterAndFade()
    {
        var document = EditorDocument.Create(StageWidth, StageHeight);
        var anchor = new PointD(StageWidth * .5, StageHeight * .5);
        Guid hero = AddMovingCard(document, center: anchor);
        int layersBefore = document.LayerCount;
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);

        Assert.True(MotionEchoTrailLibrary.ApplyZoomBurstAfterimages(document, hero));
        Assert.Null(Record.Exception(() => ProjectValidator.Validate(document.Snapshot.Manifest)));
        Assert.Equal(layersBefore + MotionEchoTrailLibrary.DefaultCopyCount, document.LayerCount);
        var sourceTrack = Track(document, hero);

        double previousOpacity = double.MaxValue, previousWidth = 0;
        for (int index = 1; index <= MotionEchoTrailLibrary.DefaultCopyCount; index++)
        {
            var ring = Layer(document, $"Hero burst {index}");
            var ringTrack = Track(document, ring.Id);

            // Each ring is one scaleStep larger than the one before it, about the same center.
            double expectedScale = 1 + MotionEchoTrailLibrary.DefaultScaleStep * index;
            Assert.Equal(CardWidth * expectedScale, ring.Transform.Size.Width, 9);
            Assert.Equal(CardHeight * expectedScale, ring.Transform.Size.Height, 9);
            Assert.Equal(anchor.X, ring.Transform.Center.X, 9);
            Assert.Equal(anchor.Y, ring.Transform.Center.Y, 9);
            Assert.True(ring.Transform.Size.Width > previousWidth, $"ring {index} did not grow");
            previousWidth = ring.Transform.Size.Width;

            // Each ring is dimmer than the one before it, at the documented falloff.
            double expectedOpacity = MotionEchoTrailLibrary.ZoomBurstOpacity(
                MotionEchoTrailLibrary.DefaultStartOpacity, index);
            Assert.Equal(expectedOpacity, ring.Opacity ?? 0, 12);
            Assert.True((ring.Opacity ?? 0) < previousOpacity, $"ring {index} did not fade");
            previousOpacity = ring.Opacity ?? 0;

            // A burst has no time offset: the rings share the source's clip and key times.
            Assert.Equal(sourceTrack.InFrame, ringTrack.InFrame);
            Assert.Equal(sourceTrack.OutFrame, ringTrack.OutFrame);
            Assert.Equal(sourceTrack.PositionX.Select(key => key.Frame), ringTrack.PositionX.Select(key => key.Frame));

            // The rings share the source's immutable raster, so a burst costs no pixels.
            Assert.Same(document.Snapshot.Images.GetValueOrDefault(hero), document.Snapshot.Images.GetValueOrDefault(ring.Id));
        }

        // The source keeps its own size and opacity.
        Assert.Equal(CardWidth, Layer(document, hero).Transform.Size.Width, 9);
        Assert.Equal(1.0, Layer(document, hero).OpacityOrOne);

        Assert.True(document.Undo());
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
        Assert.Equal(layersBefore, document.LayerCount);
    }

    // ---- history ----

    [Fact]
    public void EveryMoveIsExactlyOneUndoStep()
    {
        var document = EditorDocument.Create(StageWidth, StageHeight);
        Guid hero = AddMovingCard(document);
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);

        Assert.True(MotionEchoTrailLibrary.ApplyTimeEchoTrails(document, hero, echoCount: 2));
        string echoed = ManifestJson.Serialize(document.Snapshot.Manifest);
        Assert.True(MotionEchoTrailLibrary.ApplyChromaticGhostTrails(document, hero));
        Assert.True(MotionEchoTrailLibrary.ApplyZoomBurstAfterimages(document, hero, copyCount: 2));

        Assert.True(document.Undo());
        Assert.True(document.Undo());
        Assert.Equal(echoed, ManifestJson.Serialize(document.Snapshot.Manifest));
        Assert.True(document.Undo());
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
        Assert.True(document.CanRedo);
    }

    // ---- refusals ----

    [Fact]
    public void InvalidInputIsRefusedWithoutTouchingTheDocumentOrTheHistory()
    {
        var document = EditorDocument.Create(StageWidth, StageHeight);
        Guid moving = AddMovingCard(document);
        Guid locked = AddMovingCard(document, name: "Locked");
        Guid folder = document.GroupLayers(AddMovingCard(document, name: "Grouped"))?.Id
            ?? throw new InvalidOperationException("The folder was not created.");
        Guid adjustment = document.AddAdjustment(AdjustmentKind.Exposure).Id;
        Assert.True(document.SetLayerLocks(locked, LayerLocks.Position));

        string before = ManifestJson.Serialize(document.Snapshot.Manifest);
        int layersBefore = document.LayerCount;

        // The time echo: no target, no such layer, a folder, an adjustment layer, a locked layer, and
        // every parameter outside its advertised range.
        Assert.False(MotionEchoTrailLibrary.ApplyTimeEchoTrails(document, Guid.Empty));
        Assert.False(MotionEchoTrailLibrary.ApplyTimeEchoTrails(document, Guid.NewGuid()));
        Assert.False(MotionEchoTrailLibrary.ApplyTimeEchoTrails(document, folder));
        Assert.False(MotionEchoTrailLibrary.ApplyTimeEchoTrails(document, adjustment));
        Assert.False(MotionEchoTrailLibrary.ApplyTimeEchoTrails(document, locked));
        Assert.False(MotionEchoTrailLibrary.ApplyTimeEchoTrails(document, moving, echoCount: 0));
        Assert.False(MotionEchoTrailLibrary.ApplyTimeEchoTrails(document, moving,
            echoCount: MotionEchoTrailLibrary.MaxEchoCount + 1));
        Assert.False(MotionEchoTrailLibrary.ApplyTimeEchoTrails(document, moving, frameDelay: 0));
        Assert.False(MotionEchoTrailLibrary.ApplyTimeEchoTrails(document, moving,
            frameDelay: MotionEchoTrailLibrary.MaxFrameDelay + 1));
        Assert.False(MotionEchoTrailLibrary.ApplyTimeEchoTrails(document, moving,
            decayFactor: MotionEchoTrailLibrary.MinDecayFactor / 2));
        Assert.False(MotionEchoTrailLibrary.ApplyTimeEchoTrails(document, moving,
            decayFactor: MotionEchoTrailLibrary.MaxDecayFactor + .5));
        Assert.False(MotionEchoTrailLibrary.ApplyTimeEchoTrails(document, moving, decayFactor: double.NaN));
        Assert.False(MotionEchoTrailLibrary.ApplyTimeEchoTrails(document, moving, decayFactor: double.PositiveInfinity));

        // The chromatic pair: the same refusals, plus an opacity that is not an opacity.
        Assert.False(MotionEchoTrailLibrary.ApplyChromaticGhostTrails(document, Guid.Empty));
        Assert.False(MotionEchoTrailLibrary.ApplyChromaticGhostTrails(document, Guid.NewGuid()));
        Assert.False(MotionEchoTrailLibrary.ApplyChromaticGhostTrails(document, folder));
        Assert.False(MotionEchoTrailLibrary.ApplyChromaticGhostTrails(document, adjustment));
        Assert.False(MotionEchoTrailLibrary.ApplyChromaticGhostTrails(document, locked));
        Assert.False(MotionEchoTrailLibrary.ApplyChromaticGhostTrails(document, moving, frameDelay: 0));
        Assert.False(MotionEchoTrailLibrary.ApplyChromaticGhostTrails(document, moving,
            frameDelay: MotionEchoTrailLibrary.MaxFrameDelay + 1));
        Assert.False(MotionEchoTrailLibrary.ApplyChromaticGhostTrails(document, moving, opacity: 0));
        Assert.False(MotionEchoTrailLibrary.ApplyChromaticGhostTrails(document, moving, opacity: 1.5));
        Assert.False(MotionEchoTrailLibrary.ApplyChromaticGhostTrails(document, moving, opacity: double.NaN));

        // The zoom burst: no rings, too many rings, a step that does not grow, an opacity out of range.
        Assert.False(MotionEchoTrailLibrary.ApplyZoomBurstAfterimages(document, Guid.Empty));
        Assert.False(MotionEchoTrailLibrary.ApplyZoomBurstAfterimages(document, Guid.NewGuid()));
        Assert.False(MotionEchoTrailLibrary.ApplyZoomBurstAfterimages(document, folder));
        Assert.False(MotionEchoTrailLibrary.ApplyZoomBurstAfterimages(document, adjustment));
        Assert.False(MotionEchoTrailLibrary.ApplyZoomBurstAfterimages(document, locked));
        Assert.False(MotionEchoTrailLibrary.ApplyZoomBurstAfterimages(document, moving, copyCount: 0));
        Assert.False(MotionEchoTrailLibrary.ApplyZoomBurstAfterimages(document, moving,
            copyCount: MotionEchoTrailLibrary.MaxCopyCount + 1));
        Assert.False(MotionEchoTrailLibrary.ApplyZoomBurstAfterimages(document, moving, scaleStep: 0));
        Assert.False(MotionEchoTrailLibrary.ApplyZoomBurstAfterimages(document, moving,
            scaleStep: MotionEchoTrailLibrary.MaxScaleStep + .5));
        Assert.False(MotionEchoTrailLibrary.ApplyZoomBurstAfterimages(document, moving, scaleStep: double.NaN));
        Assert.False(MotionEchoTrailLibrary.ApplyZoomBurstAfterimages(document, moving, startOpacity: 0));
        Assert.False(MotionEchoTrailLibrary.ApplyZoomBurstAfterimages(document, moving, startOpacity: 1.5));
        Assert.False(MotionEchoTrailLibrary.ApplyZoomBurstAfterimages(document, moving,
            startOpacity: double.PositiveInfinity));

        // Nothing was written, nothing was invented, and no history step was pushed for a refusal.
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
        Assert.Equal(layersBefore, document.LayerCount);
        Assert.True(document.Undo());
        Assert.NotEqual(before, ManifestJson.Serialize(document.Snapshot.Manifest));
        Assert.True(document.CanRedo);
    }

    [Fact]
    public void ADelayThatWouldStartAfterTheShotEndsIsRefused()
    {
        var document = EditorDocument.Create(StageWidth, StageHeight);
        Guid late = AddMovingCard(document, clipIn: 100, clipOut: 118, name: "Late");
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);

        // Four echoes five frames apart would start twenty frames after a clip that only begins at 100 of 120.
        Assert.False(MotionEchoTrailLibrary.ApplyTimeEchoTrails(document, late, echoCount: 4, frameDelay: 5));
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));

        // The same layer with a delay that just fits is accepted.
        Assert.True(MotionEchoTrailLibrary.ApplyTimeEchoTrails(document, late, echoCount: 4, frameDelay: 4));
        ProjectValidator.Validate(document.Snapshot.Manifest);
        Assert.Equal(100 + 16, Track(document, Layer(document, "Late echo 4").Id).InFrame);
    }

    // ---- fixtures ----

    private static Surface Opaque(int width, int height)
    {
        var image = new Surface(width, height);
        Array.Fill(image.Pixels, (byte)255);
        return image;
    }

    /// <summary>
    /// A moving hero: a white card placed on the canvas, clipped to
    /// <paramref name="clipIn"/>–<paramref name="clipOut"/> and animated sideways across it, so every
    /// echo has both a clip window and three keys to travel.
    /// </summary>
    private static Guid AddMovingCard(
        EditorDocument document,
        int clipIn = ClipIn,
        int clipOut = ClipOut,
        PointD? center = null,
        string name = "Hero")
    {
        Assert.True(document.SetAnimationSettings(TimelineFrames, Fps, loop: true));
        var imported = document.ImportImage(Opaque(CardWidth, CardHeight), name);
        var placement = center ?? new PointD(StageWidth * .5, StageHeight * .5);
        var start = imported.Transform.Center;
        Assert.True(document.MoveLayerBy(imported.Id, placement.X - start.X, placement.Y - start.Y));
        Assert.True(document.SetAnimationClip(imported.Id, clipIn, clipOut));

        int middle = clipIn + (clipOut - clipIn) / 2;
        Assert.True(document.SetAnimationKeys(imported.Id, clipIn, Keys((AnimationProperty.PositionX, 100))));
        Assert.True(document.SetAnimationKeys(imported.Id, middle, Keys((AnimationProperty.PositionX, 300))));
        Assert.True(document.SetAnimationKeys(imported.Id, clipOut - 1, Keys((AnimationProperty.PositionX, 520))));
        return imported.Id;
    }

    private static Dictionary<AnimationProperty, double> Keys(params (AnimationProperty Property, double Value)[] values)
        => values.ToDictionary(entry => entry.Property, entry => entry.Value);

    private static ProjectTimeline Timeline(EditorDocument document) =>
        document.Snapshot.Manifest.Timeline ?? throw new InvalidOperationException("The fixture should have a timeline.");

    private static LayerAnimationTrack Track(EditorDocument document, Guid layerId) =>
        Timeline(document).Tracks.Single(track => track.LayerId == layerId);

    private static ProjectLayerRecord Layer(EditorDocument document, Guid layerId) =>
        document.Snapshot.Manifest.Layers.Single(layer => layer.Id == layerId);

    private static ProjectLayerRecord Layer(EditorDocument document, string name) =>
        document.Snapshot.Manifest.Layers.Single(layer => layer.Name == name);

    /// <summary>A red separation keeps the red channel and nothing else, at 255 on this white card.</summary>
    private static void AssertRedOnly(Surface surface)
    {
        for (int index = 0; index < surface.Pixels.Length; index += 4)
        {
            Assert.Equal((byte)0, surface.Pixels[index + 1]);
            Assert.Equal((byte)0, surface.Pixels[index + 2]);
            Assert.Equal((byte)255, surface.Pixels[index]);
        }
        Assert.Equal((byte)255, surface.Pixels[3]);
    }

    /// <summary>A cyan separation keeps green and blue and drops red.</summary>
    private static void AssertCyanOnly(Surface surface)
    {
        for (int index = 0; index < surface.Pixels.Length; index += 4)
        {
            Assert.Equal((byte)0, surface.Pixels[index]);
            Assert.Equal((byte)255, surface.Pixels[index + 1]);
            Assert.Equal((byte)255, surface.Pixels[index + 2]);
        }
        Assert.Equal((byte)255, surface.Pixels[3]);
    }
}
