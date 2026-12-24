using Compositor.Core;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// Audit and stress coverage for <see cref="MotionShapeLibrary"/>: every graphic changes real
/// pixels on a normal and on both degenerate canvases, clips strictly inside its own window with
/// every key inside it, renders byte-identical output for identical arguments, publishes exactly
/// one history step, and refuses bad arguments without touching the document. The four motion
/// curves are also pinned down on the written tracks, so an easings regression cannot slip through
/// as "the shape still renders".
/// </summary>
public sealed class MotionShapeLibraryTests
{
    private const int Start = 20;
    private const int Span = 14;
    private const int End = Start + Span;
    private const int Mid = Start + Span / 2;

    private const string Ring = "ring";
    private const string Reticle = "reticle";
    private const string Bar = "bar";
    private const string Star = "star";

    /// <summary>The canvases the library has to hold up on: reference, thumbnail, portrait 1080p and
    /// both degenerate one-pixel sides.</summary>
    public static TheoryData<int, int, string> CanvasShapes()
    {
        var data = new TheoryData<int, int, string>();
        foreach (var (width, height) in new[] { (320, 180), (64, 64), (1080, 1920), (1, 800), (1024, 1) })
            foreach (string shape in new[] { Ring, Reticle, Bar, Star })
                data.Add(width, height, shape);
        return data;
    }

    public static TheoryData<string> Shapes() => new() { Ring, Reticle, Bar, Star };

    /// <summary>Applies one graphic over <c>[start, end)</c> and reports whether it was accepted.</summary>
    private static bool Apply(string shape, EditorDocument doc, int start, int end) => shape switch
    {
        Ring => MotionShapeLibrary.ApplyShockwaveRing(doc, 0.5, 0.42, start, end - start) is not null,
        Reticle => MotionShapeLibrary.ApplyTargetReticle(doc, 0.5, 0.42, start, end) is not null,
        Bar => MotionShapeLibrary.ApplyAnimatedProgressBar(doc, start, end) is not null,
        Star => MotionShapeLibrary.ApplyStarBurstPop(doc, 0.5, 0.42, start, end - start) is not null,
        _ => throw new ArgumentOutOfRangeException(nameof(shape), shape, "Unknown graphic."),
    };

    private static Surface Frame(EditorDocument doc, int frame) =>
        new CanvasCompositor(AnimationEvaluator.Evaluate(doc.Snapshot, frame)).Render();

    private static byte[] FrameBytes(EditorDocument doc, int frame) => [.. Frame(doc, frame).Pixels];

    private static LayerAnimationTrack Track(EditorDocument doc) =>
        Assert.IsType<ProjectTimeline>(doc.Snapshot.Manifest.Timeline).Tracks.Single();

    private static double[] Keys(LayerAnimationTrack track, AnimationProperty property) =>
        [.. track.Keys(property).Select(key => key.Value)];

    private static (byte R, byte G, byte B, byte A) PixelAt(Surface surface, int x, int y)
    {
        int index = y * surface.Stride + x * 4;
        return (surface.Pixels[index], surface.Pixels[index + 1], surface.Pixels[index + 2], surface.Pixels[index + 3]);
    }

    /// <summary>Asserts every track the graphic added clips strictly inside the requested range.</summary>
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

    /// <summary>Asserts every keyframe sits inside the clip and no property holds the same frame twice.</summary>
    private static void AssertKeysInside(EditorDocument doc, int startFrame, int endFrame)
    {
        foreach (var track in Assert.IsType<ProjectTimeline>(doc.Snapshot.Manifest.Timeline).Tracks)
            foreach (var property in Enum.GetValues<AnimationProperty>())
            {
                var frames = track.Keys(property).Select(key => key.Frame).ToArray();
                Assert.All(frames, frame => Assert.InRange(frame, startFrame, endFrame - 1));
                Assert.Equal(frames.Length, frames.Distinct().Count());
            }
    }

    /// <summary>Every generated surface must stay premultiplied: no channel may exceed its own alpha.</summary>
    private static void AssertGeneratedPixelsArePremultiplied(EditorDocument doc)
    {
        var generated = doc.Snapshot.Manifest.Layers
            .Where(layer => layer.Name.StartsWith("MotionShape_", StringComparison.Ordinal))
            .Select(layer => layer.Id)
            .ToArray();
        Assert.NotEmpty(generated);
        foreach (var id in generated)
        {
            Assert.True(doc.Snapshot.Images.TryGetValue(id, out var surface), "A generated layer must carry its pixels.");
            var pixels = surface.Pixels;
            for (int index = 0; index < pixels.Length; index += 4)
            {
                Assert.True(pixels[index] <= pixels[index + 3] && pixels[index + 1] <= pixels[index + 3]
                    && pixels[index + 2] <= pixels[index + 3], "Generated pixels must stay premultiplied.");
            }
        }
    }

    [Theory]
    [MemberData(nameof(CanvasShapes))]
    public void EveryShape_BuildsAValidProjectAndRendersOnEveryCanvas(int width, int height, string shape)
    {
        var doc = EditorDocument.Create(width, height);
        int layers = doc.Snapshot.Manifest.Layers.Count;
        byte[] untouched = FrameBytes(doc, Mid);

        Assert.True(Apply(shape, doc, Start, End), $"{shape} refused a {width}x{height} canvas.");
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        Assert.Equal(layers + 1, doc.Snapshot.Manifest.Layers.Count);
        AssertClipsInside(doc, Start, End);
        AssertKeysInside(doc, Start, End);
        AssertGeneratedPixelsArePremultiplied(doc);

        // The graphic has to be unmistakably visible mid-clip: at least one pixel away from the
        // untouched frame, and its own pixels must not be fully transparent.
        Assert.NotEqual(untouched, FrameBytes(doc, Mid));
    }

    [Theory]
    [MemberData(nameof(Shapes))]
    public void NothingRendersOutsideTheRequestedRange(string shape)
    {
        var doc = EditorDocument.Create(320, 180);
        byte[] before = FrameBytes(doc, Start - 1);
        byte[] after = FrameBytes(doc, End);
        byte[] first = FrameBytes(doc, 0);
        byte[] last = FrameBytes(doc, 179);

        Assert.True(Apply(shape, doc, Start, End));

        // Frames on either side of the clip must be pixel-identical to the untouched frame: a clip
        // that leaked a key one frame past its out point would fail here.
        Assert.Equal(before, FrameBytes(doc, Start - 1));
        Assert.Equal(after, FrameBytes(doc, End));
        Assert.Equal(first, FrameBytes(doc, 0));
        Assert.Equal(last, FrameBytes(doc, 179));
        Assert.NotEqual(before, FrameBytes(doc, Mid));
    }

    [Theory]
    [MemberData(nameof(Shapes))]
    public void OneUndoRestoresLayersImagesTimelineAndPixels(string shape)
    {
        var doc = EditorDocument.Create(320, 180);
        int layers = doc.Snapshot.Manifest.Layers.Count;
        int images = doc.Snapshot.Images.Count;
        byte[] before = FrameBytes(doc, Mid);

        Assert.True(Apply(shape, doc, Start, End));
        Assert.NotEqual(before, FrameBytes(doc, Mid));
        Assert.True(doc.CanUndo);

        Assert.True(doc.Undo());
        Assert.Equal(layers, doc.Snapshot.Manifest.Layers.Count);
        Assert.Equal(images, doc.Snapshot.Images.Count);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
        Assert.Equal(before, FrameBytes(doc, Mid));
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    [Theory]
    [MemberData(nameof(Shapes))]
    public void SameArgumentsAlwaysRenderTheSameBytes(string shape)
    {
        var first = EditorDocument.Create(320, 180);
        var second = EditorDocument.Create(320, 180);

        Assert.True(Apply(shape, first, Start, End));
        Assert.True(Apply(shape, second, Start, End));

        foreach (int frame in new[] { Start, Mid, End - 1 })
            Assert.Equal(FrameBytes(first, frame), FrameBytes(second, frame));
    }

    [Theory]
    [MemberData(nameof(Shapes))]
    public void RepeatedCallsStackWithoutConflictingNamesOrIds(string shape)
    {
        var doc = EditorDocument.Create(320, 180);
        int before = doc.Snapshot.Manifest.Layers.Count;

        Assert.True(Apply(shape, doc, Start, End));
        Assert.True(Apply(shape, doc, Start, End));

        ProjectValidator.Validate(doc.Snapshot.Manifest);
        Assert.Equal(before + 2, doc.Snapshot.Manifest.Layers.Count);
        Assert.Equal(doc.LayerCount, doc.Snapshot.Manifest.Layers.Select(layer => layer.Id).Distinct().Count());
        Assert.Equal(doc.LayerCount, doc.Snapshot.Manifest.Layers.Select(layer => layer.Name).Distinct().Count());
        AssertClipsInside(doc, Start, End);

        Assert.True(doc.Undo());
        Assert.Equal(before + 1, doc.Snapshot.Manifest.Layers.Count);
        Assert.True(doc.Undo());
        Assert.Equal(before, doc.Snapshot.Manifest.Layers.Count);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
    }

    [Fact]
    public void RangesThatCannotBeAnimatedAreRefusedWithoutTouchingTheDocument()
    {
        var doc = EditorDocument.Create(320, 180);
        int layers = doc.Snapshot.Manifest.Layers.Count, images = doc.Snapshot.Images.Count;

        // Ring and star: a one-frame pop, a negative start, and a window past the frame ceiling.
        Assert.Null(MotionShapeLibrary.ApplyShockwaveRing(doc, 0.5, 0.5, Start, 1));
        Assert.Null(MotionShapeLibrary.ApplyShockwaveRing(doc, 0.5, 0.5, -1, Span));
        Assert.Null(MotionShapeLibrary.ApplyShockwaveRing(doc, 0.5, 0.5, ProjectTimeline.MaxFrames - 1, Span));
        Assert.Null(MotionShapeLibrary.ApplyShockwaveRing(doc, 0.5, 0.5, ProjectTimeline.MaxFrames, int.MaxValue));
        Assert.Null(MotionShapeLibrary.ApplyStarBurstPop(doc, 0.5, 0.5, Start, 1));
        Assert.Null(MotionShapeLibrary.ApplyStarBurstPop(doc, 0.5, 0.5, -1, Span));
        Assert.Null(MotionShapeLibrary.ApplyStarBurstPop(doc, 0.5, 0.5, ProjectTimeline.MaxFrames - 1, Span));

        // Reticle and bar: inverted, empty, and past the ceiling.
        Assert.Null(MotionShapeLibrary.ApplyTargetReticle(doc, 0.5, 0.5, End, Start));
        Assert.Null(MotionShapeLibrary.ApplyTargetReticle(doc, 0.5, 0.5, Start, Start));
        Assert.Null(MotionShapeLibrary.ApplyTargetReticle(doc, 0.5, 0.5, Start, Start + 1));
        Assert.Null(MotionShapeLibrary.ApplyTargetReticle(doc, 0.5, 0.5, 0, ProjectTimeline.MaxFrames + 1));
        Assert.Null(MotionShapeLibrary.ApplyAnimatedProgressBar(doc, End, Start));
        Assert.Null(MotionShapeLibrary.ApplyAnimatedProgressBar(doc, Start, Start + 1));
        Assert.Null(MotionShapeLibrary.ApplyAnimatedProgressBar(doc, -1, End));
        Assert.Null(MotionShapeLibrary.ApplyAnimatedProgressBar(doc, 0, ProjectTimeline.MaxFrames + 1));

        Assert.Equal(layers, doc.Snapshot.Manifest.Layers.Count);
        Assert.Equal(images, doc.Snapshot.Images.Count);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
        Assert.False(doc.CanUndo);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    [Fact]
    public void NonFiniteCentersAreRefused()
    {
        var doc = EditorDocument.Create(320, 180);
        int layers = doc.Snapshot.Manifest.Layers.Count;

        foreach (double bad in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity })
        {
            Assert.Null(MotionShapeLibrary.ApplyShockwaveRing(doc, bad, 0.5, Start, Span));
            Assert.Null(MotionShapeLibrary.ApplyShockwaveRing(doc, 0.5, bad, Start, Span));
            Assert.Null(MotionShapeLibrary.ApplyTargetReticle(doc, bad, 0.5, Start, End));
            Assert.Null(MotionShapeLibrary.ApplyTargetReticle(doc, 0.5, bad, Start, End));
            Assert.Null(MotionShapeLibrary.ApplyStarBurstPop(doc, bad, 0.5, Start, Span));
            Assert.Null(MotionShapeLibrary.ApplyStarBurstPop(doc, 0.5, bad, Start, Span));
        }

        Assert.Equal(layers, doc.Snapshot.Manifest.Layers.Count);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
        Assert.False(doc.CanUndo);
    }

    [Fact]
    public void NonFiniteSizingParametersFallBackToTheirDefaults()
    {
        var fine = EditorDocument.Create(320, 180);
        var fallback = EditorDocument.Create(320, 180);

        Assert.NotNull(MotionShapeLibrary.ApplyShockwaveRing(fine, 0.5, 0.42, Start, Span));
        Assert.NotNull(MotionShapeLibrary.ApplyShockwaveRing(fallback, 0.5, 0.42, Start, Span, double.NaN, 12));
        Assert.Equal(FrameBytes(fine, Mid), FrameBytes(fallback, Mid));

        fine = EditorDocument.Create(320, 180);
        fallback = EditorDocument.Create(320, 180);
        Assert.NotNull(MotionShapeLibrary.ApplyTargetReticle(fine, 0.5, 0.42, Start, End));
        Assert.NotNull(MotionShapeLibrary.ApplyTargetReticle(fallback, 0.5, 0.42, Start, End, double.PositiveInfinity));
        Assert.Equal(FrameBytes(fine, Mid), FrameBytes(fallback, Mid));

        fine = EditorDocument.Create(320, 180);
        fallback = EditorDocument.Create(320, 180);
        Assert.NotNull(MotionShapeLibrary.ApplyAnimatedProgressBar(fine, Start, End));
        Assert.NotNull(MotionShapeLibrary.ApplyAnimatedProgressBar(fallback, Start, End, double.NaN, 8));
        Assert.Equal(FrameBytes(fine, Mid), FrameBytes(fallback, Mid));

        // A color with a non-finite channel falls back per channel instead of poisoning the pixels.
        fine = EditorDocument.Create(320, 180);
        fallback = EditorDocument.Create(320, 180);
        Assert.NotNull(MotionShapeLibrary.ApplyStarBurstPop(fine, 0.5, 0.42, Start, Span));
        Assert.NotNull(MotionShapeLibrary.ApplyStarBurstPop(fallback, 0.5, 0.42, Start, Span, 8,
            new AdjustmentColor(double.NaN, 0.78, double.NegativeInfinity)));
        Assert.Equal(FrameBytes(fine, Mid), FrameBytes(fallback, Mid));
    }

    [Fact]
    public void OutOfRangeSizesAreClampedInsteadOfRefused()
    {
        var doc = EditorDocument.Create(320, 180);

        Assert.NotNull(MotionShapeLibrary.ApplyShockwaveRing(doc, 4, -3, Start, Span, 99, 9_000));
        Assert.NotNull(MotionShapeLibrary.ApplyTargetReticle(doc, -2, 5, Start, End, 99));
        Assert.NotNull(MotionShapeLibrary.ApplyAnimatedProgressBar(doc, Start, End, 42, 9_000));
        Assert.NotNull(MotionShapeLibrary.ApplyStarBurstPop(doc, 0.5, 0.5, Start, Span, 9_000));

        ProjectValidator.Validate(doc.Snapshot.Manifest);
        Assert.Equal(5, doc.Snapshot.Manifest.Layers.Count);
        Assert.All(doc.Snapshot.Manifest.Layers.Select(layer => layer.Transform),
            transform => Assert.InRange(transform.Size.Height, 1, 300_000));

        // Every generated surface still fits the single-surface ceiling the library advertises.
        Assert.All(doc.Snapshot.Images.Values, image => Assert.True(image.PixelCount <= Limits.MaxSurfacePixels));
    }

    [Fact]
    public void NullDocumentsAreRejected()
    {
        Assert.Throws<ArgumentNullException>(() => { MotionShapeLibrary.ApplyShockwaveRing(null!, 0.5, 0.5, 0); });
        Assert.Throws<ArgumentNullException>(() => { MotionShapeLibrary.ApplyTargetReticle(null!, 0.5, 0.5, 0, 10); });
        Assert.Throws<ArgumentNullException>(() => { MotionShapeLibrary.ApplyAnimatedProgressBar(null!, 0, 10); });
        Assert.Throws<ArgumentNullException>(() => { MotionShapeLibrary.ApplyStarBurstPop(null!, 0.5, 0.5, 0); });
    }

    [Fact]
    public void ShockwaveRing_EasesOutOfItsOriginAndDissolves()
    {
        var doc = EditorDocument.Create(320, 180);
        Assert.NotNull(MotionShapeLibrary.ApplyShockwaveRing(doc, 0.5, 0.5, Start, Span));
        var track = Track(doc);
        Assert.Equal(Start, track.InFrame);
        Assert.Equal(End, track.OutFrame);

        double[] scale = Keys(track, AnimationProperty.ScaleX);
        Assert.Equal(Span, scale.Length);
        Assert.Equal(0.04, scale[0], 6);
        Assert.Equal(1.0, scale[^1], 6);
        for (int index = 1; index < scale.Length; index++) Assert.True(scale[index] >= scale[index - 1]);
        // Ease Out Expo spends its travel up front: the first step dwarfs the last one.
        Assert.True(scale[1] - scale[0] > 5 * (scale[^1] - scale[^2]),
            $"The ring must ease out, got {scale[1] - scale[0]} then {scale[^1] - scale[^2]}.");

        double[] opacity = Keys(track, AnimationProperty.Opacity);
        Assert.Equal(1.0, opacity[0], 6);
        Assert.Equal(0.0, opacity[^1], 6);
        for (int index = 1; index < opacity.Length; index++) Assert.True(opacity[index] <= opacity[index - 1]);

        // The halo is centered on the requested point, and the ring's stroke really lands on the
        // radius the caller asked for: the first inked pixel along the center row is the outer edge.
        var layer = doc.Snapshot.Manifest.Layers.Single(candidate => candidate.Id == track.LayerId);
        Assert.Equal(160, layer.Transform.Center.X, 6);
        Assert.Equal(90, layer.Transform.Center.Y, 6);
        Assert.True(doc.Snapshot.Images.TryGetValue(track.LayerId, out var surface), "The ring must carry its pixels.");
        int axis = surface.Height / 2, ink = -1;
        for (int x = surface.Width / 2 + 2; x < surface.Width && ink < 0; x++)
        {
            if (surface.Pixels[axis * surface.Stride + x * 4 + 3] > 200) ink = x;
        }
        Assert.True(ink > 0, "The ring must paint ink on its own surface.");
        double outerRadius = MotionShapeLibrary.DefaultShockwaveMaxRadiusFrac * 180;
        Assert.InRange(ink - surface.Width / 2, outerRadius - MotionShapeLibrary.DefaultShockwaveStrokePixels, outerRadius + 1);
    }

    [Fact]
    public void TargetReticle_WindsInAndTightens()
    {
        var doc = EditorDocument.Create(320, 180);
        Assert.NotNull(MotionShapeLibrary.ApplyTargetReticle(doc, 0.5, 0.5, Start, End));
        var track = Track(doc);

        double[] rotation = Keys(track, AnimationProperty.Rotation);
        Assert.Equal(46, rotation[0], 6);
        Assert.Equal(0, rotation[^1], 6);
        for (int index = 1; index < rotation.Length; index++) Assert.True(rotation[index] <= rotation[index - 1]);

        double[] scale = Keys(track, AnimationProperty.ScaleX);
        Assert.Equal(1.28, scale[0], 6);
        Assert.Equal(1.0, scale[^1], 6);
        for (int index = 1; index < scale.Length; index++) Assert.True(scale[index] <= scale[index - 1]);

        // A lock-on is fully opaque by the end of its wind-in, not faded out like a one-shot.
        double[] opacity = Keys(track, AnimationProperty.Opacity);
        Assert.Equal(1.0, opacity[^1], 6);
        Assert.True(opacity[0] > 0, "The first frame must already show part of the reticle.");
    }

    [Fact]
    public void AnimatedProgressBar_AdvancesWithItsLeftEdgePinned()
    {
        var doc = EditorDocument.Create(320, 180);
        Assert.NotNull(MotionShapeLibrary.ApplyAnimatedProgressBar(doc, Start, End));
        var track = Track(doc);

        double[] scale = Keys(track, AnimationProperty.ScaleX);
        double[] position = Keys(track, AnimationProperty.PositionX);
        Assert.Equal(Span, scale.Length);
        Assert.Equal(Span, position.Length);
        // The bar opens on the thinnest capsule the resampler can still place: a pixel and a half.
        Assert.Equal(1.5 / 320, scale[0], 9);
        Assert.Equal(1.0, scale[^1], 6);
        for (int index = 1; index < scale.Length; index++) Assert.True(scale[index] >= scale[index - 1]);

        // The capsule spans the canvas, so a pinned left edge means the center tracks half the
        // scaled width on every single frame.
        double width = doc.Snapshot.Manifest.Layers.Single(layer => layer.Id == track.LayerId).Transform.Size.Width;
        Assert.Equal(320, width, 6);
        for (int index = 0; index < scale.Length; index++)
            Assert.Equal(width * scale[index] / 2, position[index], 6);

        // It sits where a cinema progress bar belongs: across the bottom of the frame.
        double centerY = doc.Snapshot.Manifest.Layers.Single(layer => layer.Id == track.LayerId).Transform.Center.Y;
        Assert.Equal(180 * 0.94, centerY, 6);
        Assert.NotEqual(PixelAt(Frame(doc, Start - 1), 10, 169), PixelAt(Frame(doc, Mid), 10, 169));
    }

    [Fact]
    public void StarBurstPop_OvershootsThenSettles()
    {
        var doc = EditorDocument.Create(320, 180);
        Assert.NotNull(MotionShapeLibrary.ApplyStarBurstPop(doc, 0.5, 0.5, Start, Span));
        var track = Track(doc);

        double[] scale = Keys(track, AnimationProperty.ScaleX);
        Assert.Equal(0.20, scale[0], 6);
        Assert.Equal(1.0, scale[^1], 6);
        Assert.True(scale.Max() > 1.1, $"The pop must overshoot, got a peak of {scale.Max()}.");
        Assert.True(Array.IndexOf(scale, scale.Max()) < scale.Length / 2, "The overshoot belongs in the first half.");

        double[] rotation = Keys(track, AnimationProperty.Rotation);
        Assert.Equal(-16, rotation[0], 6);
        Assert.Equal(0, rotation[^1], 6);
        for (int index = 1; index < rotation.Length; index++) Assert.True(rotation[index] >= rotation[index - 1]);

        // The burst is fully open in the middle and gone by the last frame.
        double[] opacity = Keys(track, AnimationProperty.Opacity);
        Assert.Equal(1.0, opacity.Max(), 6);
        Assert.Equal(0.0, opacity[^1], 6);
        Assert.True(opacity[0] > 0, "The first frame must already show part of the star.");
    }

    [Fact]
    public void TwoFrameClipsStillShowTheirShape()
    {
        // The shortest legal clip has one visible animation step; the fades are built so it still
        // draws a silhouette on its first frame instead of spending it at zero opacity. The
        // shockwave is the one exception on its second frame: a wave that has fully travelled and
        // fully dissolved is the point of the move.
        foreach (string shape in new[] { Ring, Reticle, Bar, Star })
        {
            var doc = EditorDocument.Create(320, 180);
            byte[] untouched = FrameBytes(doc, Start);

            Assert.True(Apply(shape, doc, Start, Start + 2), $"{shape} refused a two-frame clip.");
            Assert.Equal(Start, Track(doc).InFrame);
            Assert.Equal(Start + 2, Track(doc).OutFrame);
            Assert.NotEqual(untouched, FrameBytes(doc, Start));
            if (shape != Ring) Assert.NotEqual(untouched, FrameBytes(doc, Start + 1));
        }
    }

    [Fact]
    public void ClipsCanOpenInsideAnExistingTimeline()
    {
        var doc = EditorDocument.Create(320, 180);
        Assert.True(doc.SetAnimationSettings(240, 24, loop: true));
        ProjectValidator.Validate(doc.Snapshot.Manifest);

        Assert.NotNull(MotionShapeLibrary.ApplyShockwaveRing(doc, 0.3, 0.3, 0, 20));
        Assert.NotNull(MotionShapeLibrary.ApplyAnimatedProgressBar(doc, 0, 240));

        var timeline = Assert.IsType<ProjectTimeline>(doc.Snapshot.Manifest.Timeline);
        Assert.Equal(240, timeline.DurationFrames);
        Assert.Equal(24, timeline.FramesPerSecond);
        Assert.Equal(2, timeline.Tracks.Count);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }
}
