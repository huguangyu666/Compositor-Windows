using Compositor.Core;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// Audit and stress coverage for <see cref="VectorBadgeLibrary"/>: every badge paints real pixels on
/// a normal canvas, on both degenerate one-pixel canvases, on a thumbnail and on a 4K frame; its
/// silhouette is anti-aliased rather than thresholded; it clips strictly inside its own window with
/// every key inside it; it publishes exactly one history step; and it refuses invalid arguments
/// without touching the document.
/// <para>
/// The distance field is also pinned down on the properties a rendering regression would break
/// silently: identical arguments must bake identical bytes, the silhouette must cover the same
/// fraction of the badge at two different resolutions, and the entrance and exit curves must still
/// open small, overshoot once and reach nothing on the clip's last frame.
/// </para>
/// </summary>
public sealed class VectorBadgeLibraryTests
{
    private const int Start = 20;
    private const int Span = 14;
    private const int End = Start + Span;
    private const int Mid = Start + Span / 2;

    private static readonly VectorBadgeKind[] Kinds = Enum.GetValues<VectorBadgeKind>();

    /// <summary>Every badge on the canvases it has to hold up on: reference, square thumbnail,
    /// portrait 1080p, 4K landscape and both degenerate one-pixel sides.</summary>
    public static TheoryData<int, int, VectorBadgeKind> CanvasKinds()
    {
        var data = new TheoryData<int, int, VectorBadgeKind>();
        foreach (var (width, height) in new[] { (320, 180), (64, 64), (1080, 1920), (4000, 2250), (1, 800), (1024, 1) })
            foreach (var kind in Kinds)
                data.Add(width, height, kind);
        return data;
    }

    public static TheoryData<VectorBadgeKind> KindsData()
    {
        var data = new TheoryData<VectorBadgeKind>();
        foreach (var kind in Kinds) data.Add(kind);
        return data;
    }

    /// <summary>Applies one badge over <c>[start, end)</c> and returns the layer it created.</summary>
    private static ProjectLayerRecord? Apply(VectorBadgeKind kind, EditorDocument doc, int startFrame, int endFrame,
        double sizeFrac = VectorBadgeLibrary.DefaultSizeFraction) =>
        VectorBadgeLibrary.ApplyBadge(doc, kind, 0.5, 0.42, sizeFrac, startFrame, endFrame);

    private static Surface Frame(EditorDocument doc, int frame) =>
        new CanvasCompositor(AnimationEvaluator.Evaluate(doc.Snapshot, frame)).Render();

    private static byte[] FrameBytes(EditorDocument doc, int frame) => [.. Frame(doc, frame).Pixels];

    private static LayerAnimationTrack Track(EditorDocument doc) =>
        Assert.IsType<ProjectTimeline>(doc.Snapshot.Manifest.Timeline).Tracks.Single();

    /// <summary>The premultiplied RGBA surface the badge itself owns.</summary>
    private static Surface BadgePixels(EditorDocument doc)
    {
        Guid id = Track(doc).LayerId;
        Assert.True(doc.Snapshot.Images.TryGetValue(id, out var surface), "A generated badge must carry its pixels.");
        return surface;
    }

    private static double[] Keys(LayerAnimationTrack track, AnimationProperty property) =>
        [.. track.Keys(property).Select(key => key.Value)];

    private static (byte R, byte G, byte B, byte A) PixelAt(Surface surface, int x, int y)
    {
        int index = y * surface.Stride + x * 4;
        return (surface.Pixels[index], surface.Pixels[index + 1], surface.Pixels[index + 2], surface.Pixels[index + 3]);
    }

    /// <summary>Pixels whose alpha is neither fully clear nor fully inked, which only partial
    /// coverage — never a thresholded silhouette nor an opaque fill — can produce.</summary>
    private static int IntermediateAlphaPixels(Surface surface)
    {
        int count = 0;
        for (int index = 3; index < surface.Pixels.Length; index += 4)
            if (surface.Pixels[index] is > 0 and < 255) count++;
        return count;
    }

    /// <summary>Fraction of the surface the silhouette covers, used to compare resolutions.</summary>
    private static double InkFraction(Surface surface)
    {
        int inked = 0;
        for (int index = 3; index < surface.Pixels.Length; index += 4)
            if (surface.Pixels[index] > 127) inked++;
        return inked / (double)(surface.Width * surface.Height);
    }

    /// <summary>Asserts every track the badge added clips strictly inside the requested range.</summary>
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

    /// <summary>Every generated pixel must stay premultiplied: no channel may exceed its own alpha.</summary>
    private static void AssertPremultiplied(Surface surface)
    {
        var pixels = surface.Pixels;
        for (int index = 0; index < pixels.Length; index += 4)
            Assert.True(pixels[index] <= pixels[index + 3] && pixels[index + 1] <= pixels[index + 3]
                && pixels[index + 2] <= pixels[index + 3], "Generated pixels must stay premultiplied.");
    }

    [Theory]
    [MemberData(nameof(CanvasKinds))]
    public void EveryKind_BuildsAValidProjectAndRendersOnEveryCanvas(int width, int height, VectorBadgeKind kind)
    {
        var doc = EditorDocument.Create(width, height);
        int layers = doc.Snapshot.Manifest.Layers.Count;
        byte[] untouched = FrameBytes(doc, Mid);

        var layer = Apply(kind, doc, Start, End);
        Assert.NotNull(layer);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        Assert.Equal(layers + 1, doc.Snapshot.Manifest.Layers.Count);
        Assert.StartsWith(VectorBadgeLibrary.LayerNamePrefix, layer.Name, StringComparison.Ordinal);
        AssertClipsInside(doc, Start, End);
        AssertKeysInside(doc, Start, End);

        // The badge owns a square surface whose silhouette is inked somewhere, has room that stayed
        // transparent, and stays premultiplied everywhere.
        var surface = BadgePixels(doc);
        Assert.Equal(surface.Width, surface.Height);
        Assert.Equal(layer.Transform.Size.Width, surface.Width, 6);
        AssertPremultiplied(surface);
        Assert.Contains(Enumerable.Range(0, surface.Width * surface.Height)
            .Select(index => surface.Pixels[index * 4 + 3]), alpha => alpha > 200);
        Assert.Contains(Enumerable.Range(0, surface.Width * surface.Height)
            .Select(index => surface.Pixels[index * 4 + 3]), alpha => alpha == 0);

        // The graphic has to be unmistakably visible mid-clip.
        Assert.NotEqual(untouched, FrameBytes(doc, Mid));
    }

    [Theory]
    [MemberData(nameof(KindsData))]
    public void EveryKind_AntiAliasesItsSilhouetteInsteadOfThresholdingIt(VectorBadgeKind kind)
    {
        var doc = EditorDocument.Create(320, 180);
        Assert.NotNull(Apply(kind, doc, Start, End));
        var surface = BadgePixels(doc);

        // A binary mask has only two alpha values. A smoothstep edge leaves a one-pixel band of
        // partial coverage, so a real anti-aliased silhouette has many intermediate alphas.
        int partial = IntermediateAlphaPixels(surface);
        Assert.True(partial >= 24, $"{kind} only produced {partial} partially covered pixels.");
        var distinct = Enumerable.Range(0, surface.Width * surface.Height)
            .Select(index => surface.Pixels[index * 4 + 3]).Distinct().Count();
        Assert.True(distinct >= 8, $"{kind} only produced {distinct} distinct alpha levels.");

        // The transition across the silhouette has to be gradual, not a step: walking out from the
        // center of the badge the coverage falls through partial levels before it reaches zero.
        int axis = surface.Height / 2, ramp = 0;
        for (int x = surface.Width / 2; x < surface.Width; x++)
            if (PixelAt(surface, x, axis).A is > 0 and < 255) ramp++;
        Assert.True(ramp >= 1, $"{kind} crossed its edge in a single step.");
    }

    [Theory]
    [MemberData(nameof(KindsData))]
    public void NothingRendersOutsideTheRequestedRange(VectorBadgeKind kind)
    {
        var doc = EditorDocument.Create(320, 180);
        byte[] before = FrameBytes(doc, Start - 1);
        byte[] after = FrameBytes(doc, End);
        byte[] first = FrameBytes(doc, 0);
        byte[] last = FrameBytes(doc, 179);

        Assert.NotNull(Apply(kind, doc, Start, End));

        // Frames on either side of the clip must be pixel-identical to the untouched frame: a clip
        // that leaked a key one frame past its out point would fail here.
        Assert.Equal(before, FrameBytes(doc, Start - 1));
        Assert.Equal(after, FrameBytes(doc, End));
        Assert.Equal(first, FrameBytes(doc, 0));
        Assert.Equal(last, FrameBytes(doc, 179));
        Assert.NotEqual(before, FrameBytes(doc, Mid));
    }

    [Theory]
    [MemberData(nameof(KindsData))]
    public void OneUndoRestoresLayersImagesTimelineAndPixels(VectorBadgeKind kind)
    {
        var doc = EditorDocument.Create(320, 180);
        int layers = doc.Snapshot.Manifest.Layers.Count;
        int images = doc.Snapshot.Images.Count;
        byte[] before = FrameBytes(doc, Mid);

        Assert.NotNull(Apply(kind, doc, Start, End));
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
    [MemberData(nameof(KindsData))]
    public void SameArgumentsAlwaysBakeTheSameBytes(VectorBadgeKind kind)
    {
        var first = EditorDocument.Create(320, 180);
        var second = EditorDocument.Create(320, 180);

        Assert.NotNull(Apply(kind, first, Start, End));
        Assert.NotNull(Apply(kind, second, Start, End));

        Assert.Equal(BadgePixels(first).Pixels, BadgePixels(second).Pixels);
        foreach (int frame in new[] { Start, Mid, End - 1 })
            Assert.Equal(FrameBytes(first, frame), FrameBytes(second, frame));
    }

    [Theory]
    [MemberData(nameof(KindsData))]
    public void SilhouettesCoverTheSameFractionAtEveryResolution(VectorBadgeKind kind)
    {
        var small = EditorDocument.Create(200, 200);
        var large = EditorDocument.Create(800, 800);

        Assert.NotNull(Apply(kind, small, Start, End, 0.5));
        Assert.NotNull(Apply(kind, large, Start, End, 0.5));

        var tiny = BadgePixels(small);
        var big = BadgePixels(large);
        Assert.True(big.Width > 3 * tiny.Width, "A larger canvas has to rasterize the badge at a higher resolution.");

        // The field is evaluated in the same normalized square at both resolutions, so the silhouette
        // covers the same share of its surface; only the one-pixel anti-aliased rim may differ.
        double tinyInk = InkFraction(tiny), bigInk = InkFraction(big);
        Assert.InRange(Math.Abs(tinyInk - bigInk), 0, 0.02);
    }

    [Theory]
    [MemberData(nameof(KindsData))]
    public void RepeatedCallsStackWithoutConflictingNamesOrIds(VectorBadgeKind kind)
    {
        var doc = EditorDocument.Create(320, 180);
        int before = doc.Snapshot.Manifest.Layers.Count;

        Assert.NotNull(Apply(kind, doc, Start, End));
        Assert.NotNull(Apply(kind, doc, Start, End));

        ProjectValidator.Validate(doc.Snapshot.Manifest);
        Assert.Equal(before + 2, doc.Snapshot.Manifest.Layers.Count);
        Assert.Equal(doc.LayerCount, doc.Snapshot.Manifest.Layers.Select(layer => layer.Id).Distinct().Count());
        Assert.Equal(doc.LayerCount, doc.Snapshot.Manifest.Layers.Select(layer => layer.Name).Distinct().Count());
        foreach (var track in Assert.IsType<ProjectTimeline>(doc.Snapshot.Manifest.Timeline).Tracks)
            Assert.InRange(track.InFrame, Start, End - 1);

        Assert.True(doc.Undo());
        Assert.Equal(before + 1, doc.Snapshot.Manifest.Layers.Count);
        Assert.True(doc.Undo());
        Assert.Equal(before, doc.Snapshot.Manifest.Layers.Count);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
    }

    [Theory]
    [MemberData(nameof(KindsData))]
    public void TheBadgePopsInAndHasLeftByTheLastFrame(VectorBadgeKind kind)
    {
        var doc = EditorDocument.Create(320, 180);
        Assert.NotNull(Apply(kind, doc, Start, End));
        var track = Track(doc);
        Assert.Equal(Start, track.InFrame);
        Assert.Equal(End, track.OutFrame);

        double[] scale = Keys(track, AnimationProperty.ScaleX);
        double[] opacity = Keys(track, AnimationProperty.Opacity);
        Assert.Equal(Span, scale.Length);
        Assert.Equal(Span, opacity.Length);

        // The entrance opens small, swells past the final size once and settles back on it.
        Assert.InRange(scale[0], 0.4, 0.9);
        Assert.True(scale.Max() > 1.0, $"{kind} never overshoots its pop-in.");
        Assert.InRange(scale.Max(), 1.0, 1.2);
        // The exit has shrunk and faded to nothing on the last frame the badge draws.
        Assert.InRange(scale[^1], 0.7, 0.95);
        Assert.InRange(opacity[0], 0.05, 0.9);
        Assert.Equal(0, opacity[^1], 6);

        double[] scaleY = Keys(track, AnimationProperty.ScaleY);
        Assert.Equal(scale, scaleY);
    }

    [Fact]
    public void TheArrowSlidesAlongItsAxisAndTheTwistingKindsUnwind()
    {
        var arrow = EditorDocument.Create(320, 180);
        Assert.NotNull(Apply(VectorBadgeKind.DirectionalArrow, arrow, Start, End));
        var arrowTrack = Track(arrow);
        double[] position = Keys(arrowTrack, AnimationProperty.PositionX);
        Assert.Equal(Span, position.Length);
        Assert.True(position[0] < 160, "The arrow has to fly in from the left of its resting place.");
        Assert.True(position[^1] > 160, "The arrow has to leave to the right on its exit.");
        for (int index = 1; index < position.Length; index++)
            Assert.True(position[index] >= position[index - 1], "The arrow only ever travels one way.");
        Assert.Empty(Keys(arrowTrack, AnimationProperty.Rotation));
        Assert.Empty(Keys(arrowTrack, AnimationProperty.PositionY));

        foreach (var kind in new[] { VectorBadgeKind.LightningBolt, VectorBadgeKind.StarburstStamp })
        {
            var doc = EditorDocument.Create(320, 180);
            Assert.NotNull(Apply(kind, doc, Start, End));
            var track = Track(doc);
            double[] rotation = Keys(track, AnimationProperty.Rotation);
            Assert.Equal(Span, rotation.Length);
            Assert.True(rotation[0] < 0, $"{kind} has to start wound up.");
            Assert.Equal(0, rotation[^1], 6);
            Assert.Empty(Keys(track, AnimationProperty.PositionX));
        }

        foreach (var kind in new[]
        {
            VectorBadgeKind.ComicSpeechBubble, VectorBadgeKind.NeonPillBadge,
        })
        {
            var doc = EditorDocument.Create(320, 180);
            Assert.NotNull(Apply(kind, doc, Start, End));
            Assert.Empty(Keys(Track(doc), AnimationProperty.Rotation));
            Assert.Empty(Keys(Track(doc), AnimationProperty.PositionX));
        }
    }

    [Fact]
    public void LongClipsSampleTheirCurvesInsteadOfFloodingTheTimeline()
    {
        var doc = EditorDocument.Create(320, 180);
        Assert.NotNull(Apply(VectorBadgeKind.StarburstStamp, doc, 5, 1_005));
        var track = Track(doc);
        var frames = track.Keys(AnimationProperty.Opacity).Select(key => key.Frame).ToArray();

        Assert.InRange(frames.Length, 2, 240);
        Assert.Equal(5, frames[0]);
        Assert.Equal(1_004, frames[^1]);
        Assert.Equal(frames.Length, frames.Distinct().Count());
        Assert.Equal(0, Keys(track, AnimationProperty.Opacity)[^1], 6);
        Assert.True(Keys(track, AnimationProperty.ScaleX).Max() > 1.0, "A sampled pop still overshoots.");
    }

    [Fact]
    public void ExtremeSizeFractionsStillRender()
    {
        foreach (double sizeFrac in new[] { VectorBadgeLibrary.MinimumSizeFraction, VectorBadgeLibrary.MaximumSizeFraction })
            foreach (var kind in Kinds)
            {
                var doc = EditorDocument.Create(320, 180);
                var layer = Apply(kind, doc, Start, End, sizeFrac);
                Assert.NotNull(layer);
                ProjectValidator.Validate(doc.Snapshot.Manifest);
                var surface = BadgePixels(doc);
                Assert.True(surface.PixelCount <= Limits.MaxSurfacePixels);
                Assert.Equal(layer.Transform.Size.Width, surface.Width, 6);
                Assert.True(surface.Pixels.Where((_, index) => index % 4 == 3).Any(alpha => alpha > 200),
                    $"{kind} at {sizeFrac} painted nothing.");
            }

        // The smallest accepted fraction still grows a readable badge on a 1-pixel-wide canvas
        // instead of collapsing to a sub-pixel smudge.
        var thin = EditorDocument.Create(1, 800);
        Assert.NotNull(Apply(VectorBadgeKind.LightningBolt, thin, Start, End, VectorBadgeLibrary.MinimumSizeFraction));
        Assert.True(BadgePixels(thin).Width >= 8);
    }

    [Fact]
    public void InvalidArgumentsAreRefusedWithoutTouchingTheDocument()
    {
        var doc = EditorDocument.Create(320, 180);
        int layers = doc.Snapshot.Manifest.Layers.Count, images = doc.Snapshot.Images.Count;

        // An undefined kind.
        Assert.Null(VectorBadgeLibrary.ApplyBadge(doc, (VectorBadgeKind)99, 0.5, 0.5, 0.34, Start, End));

        // Centers outside 0-1 and non-finite ones.
        foreach (double bad in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity, -0.01, 1.01 })
        {
            Assert.Null(VectorBadgeLibrary.ApplyBadge(doc, VectorBadgeKind.ComicSpeechBubble, bad, 0.5, 0.34, Start, End));
            Assert.Null(VectorBadgeLibrary.ApplyBadge(doc, VectorBadgeKind.ComicSpeechBubble, 0.5, bad, 0.34, Start, End));
        }

        // Size fractions outside the advertised range.
        foreach (double bad in new[] { double.NaN, double.PositiveInfinity, 0.0, 0.01, 0.96, 12.0 })
            Assert.Null(VectorBadgeLibrary.ApplyBadge(doc, VectorBadgeKind.NeonPillBadge, 0.5, 0.5, bad, Start, End));

        // Inverted, empty, negative and over-long windows.
        Assert.Null(Apply(VectorBadgeKind.DirectionalArrow, doc, End, Start));
        Assert.Null(Apply(VectorBadgeKind.DirectionalArrow, doc, Start, Start));
        Assert.Null(Apply(VectorBadgeKind.DirectionalArrow, doc, Start, Start + 1));
        Assert.Null(Apply(VectorBadgeKind.DirectionalArrow, doc, -1, End));
        Assert.Null(Apply(VectorBadgeKind.DirectionalArrow, doc, 0, ProjectTimeline.MaxFrames + 1));
        Assert.Null(Apply(VectorBadgeKind.DirectionalArrow, doc, ProjectTimeline.MaxFrames - 1, ProjectTimeline.MaxFrames + 1));

        // Colors the library cannot premultiply.
        foreach (var bad in new[]
        {
            new ColorRgba(double.NaN, 0.5, 0.5), new ColorRgba(1.5, 0.5, 0.5),
            new ColorRgba(0.5, 0.5, 0.5, double.PositiveInfinity), new ColorRgba(0.5, -0.5, 0.5),
        })
        {
            Assert.Null(VectorBadgeLibrary.ApplyBadge(doc, VectorBadgeKind.StarburstStamp, 0.5, 0.5, 0.34, Start, End, bad, null));
            Assert.Null(VectorBadgeLibrary.ApplyBadge(doc, VectorBadgeKind.StarburstStamp, 0.5, 0.5, 0.34, Start, End, null, bad));
        }

        Assert.Equal(layers, doc.Snapshot.Manifest.Layers.Count);
        Assert.Equal(images, doc.Snapshot.Images.Count);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
        Assert.False(doc.CanUndo);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    [Fact]
    public void NullDocumentsAreRejected()
    {
        Assert.Throws<ArgumentNullException>(() =>
            VectorBadgeLibrary.ApplyBadge(null!, VectorBadgeKind.LightningBolt, 0.5, 0.5, 0.34, Start, End));
    }

    [Fact]
    public void ColorsAreHonoredAndKeepTheLayerPremultiplied()
    {
        foreach (var kind in Kinds)
        {
            var doc = EditorDocument.Create(320, 180);
            var layer = VectorBadgeLibrary.ApplyBadge(doc, kind, 0.5, 0.5, 0.5, Start, End,
                new ColorRgba(1.0, 0.0, 0.0), new ColorRgba(0.0, 0.0, 1.0));
            Assert.NotNull(layer);
            var surface = BadgePixels(doc);
            AssertPremultiplied(surface);

            // The middle of every silhouette is the caller's fill color.
            var center = PixelAt(surface, surface.Width / 2, surface.Height / 2);
            Assert.Equal(255, center.A);
            Assert.True(center.R > 240 && center.G < 8 && center.B < 8,
                $"{kind} did not honor the red fill: {center}.");

            // The rim is the caller's stroke color somewhere along the outline.
            bool sawStroke = false;
            for (int index = 0; index < surface.Pixels.Length && !sawStroke; index += 4)
                sawStroke = surface.Pixels[index] < 8 && surface.Pixels[index + 2] > 200
                    && surface.Pixels[index + 3] > 200;
            Assert.True(sawStroke, $"{kind} did not honor the blue stroke.");
        }

        // A half-transparent fill stays half transparent, and premultiplication scales the channels
        // with it rather than leaving them at full strength.
        var translucent = EditorDocument.Create(320, 180);
        Assert.NotNull(VectorBadgeLibrary.ApplyBadge(translucent, VectorBadgeKind.NeonPillBadge, 0.5, 0.5, 0.5,
            Start, End, new ColorRgba(1.0, 0.0, 0.0, 0.5), new ColorRgba(0.0, 0.0, 1.0, 0.5)));
        var pixels = BadgePixels(translucent);
        var middle = PixelAt(pixels, pixels.Width / 2, pixels.Height / 2);
        Assert.InRange(middle.A, 126, 130);
        Assert.InRange(middle.R, 126, 130);
        AssertPremultiplied(pixels);
    }

    [Fact]
    public void TheBadgeSitsWhereTheCallerAsksAndGrowsWithItsSizeFraction()
    {
        var small = EditorDocument.Create(320, 180);
        var large = EditorDocument.Create(320, 180);
        var smallLayer = VectorBadgeLibrary.ApplyBadge(small, VectorBadgeKind.StarburstStamp, 0.25, 0.75, 0.1, Start, End);
        var largeLayer = VectorBadgeLibrary.ApplyBadge(large, VectorBadgeKind.StarburstStamp, 0.25, 0.75, 0.6, Start, End);
        Assert.NotNull(smallLayer);
        Assert.NotNull(largeLayer);

        // The layer is centered on the requested fraction of the canvas...
        Assert.Equal(0.25 * 320, smallLayer.Transform.Center.X, 6);
        Assert.Equal(0.75 * 180, smallLayer.Transform.Center.Y, 6);
        // ...and a larger fraction paints a larger surface.
        Assert.True(largeLayer.Transform.Size.Width > 4 * smallLayer.Transform.Size.Width);
        Assert.Equal(largeLayer.Transform.Size.Width, largeLayer.Transform.Size.Height, 6);
        ProjectValidator.Validate(small.Snapshot.Manifest);
        ProjectValidator.Validate(large.Snapshot.Manifest);
    }

    [Fact]
    public void TheTimelineGrowsOnlyFarEnoughToHoldTheClip()
    {
        var fresh = EditorDocument.Create(320, 180);
        Assert.NotNull(Apply(VectorBadgeKind.ComicSpeechBubble, fresh, 0, 24));
        var timeline = Assert.IsType<ProjectTimeline>(fresh.Snapshot.Manifest.Timeline);
        Assert.Equal(180, timeline.DurationFrames);
        Assert.Equal(30, timeline.FramesPerSecond);

        var shortClip = EditorDocument.Create(320, 180);
        Assert.True(shortClip.SetAnimationSettings(30, 24, true));
        Assert.NotNull(Apply(VectorBadgeKind.ComicSpeechBubble, shortClip, 10, 40));
        timeline = Assert.IsType<ProjectTimeline>(shortClip.Snapshot.Manifest.Timeline);
        Assert.Equal(40, timeline.DurationFrames);
        Assert.Equal(24, timeline.FramesPerSecond);
        Assert.Equal(40, Track(shortClip).OutFrame);
        ProjectValidator.Validate(shortClip.Snapshot.Manifest);
    }

    [Fact]
    public void TwoFrameClipsAreStillVisibleAndClosed()
    {
        var doc = EditorDocument.Create(320, 180);
        byte[] before = FrameBytes(doc, Start - 1);
        Assert.NotNull(Apply(VectorBadgeKind.NeonPillBadge, doc, Start, Start + VectorBadgeLibrary.MinimumClipFrames));
        var track = Track(doc);

        Assert.Equal(Start, track.InFrame);
        Assert.Equal(Start + VectorBadgeLibrary.MinimumClipFrames, track.OutFrame);
        Assert.NotEqual(before, FrameBytes(doc, Start));
        Assert.Equal(before, FrameBytes(doc, Start + VectorBadgeLibrary.MinimumClipFrames));
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }
}
