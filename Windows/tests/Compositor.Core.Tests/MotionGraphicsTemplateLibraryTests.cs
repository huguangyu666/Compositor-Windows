using Compositor.Core;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// Audit coverage for <see cref="MotionGraphicsTemplateLibrary"/>: every template builds a valid
/// project on a normal canvas, on the smallest sane frame and on both extreme shapes, changes real
/// pixels inside its window, clips strictly inside that window, keys both ends of the clip to nothing
/// so no frame outside it moves, renders byte-identical output for identical arguments, leaves its
/// captions editable, publishes one history step, and refuses bad arguments without touching the
/// document.
/// </summary>
public sealed class MotionGraphicsTemplateLibraryTests
{
    private const int Start = 20;
    private const int End = 60;
    private const int Span = End - Start;

    private static readonly string[] Templates = ["lower_third", "rec_hud", "callout", "split_title"];

    /// <summary>Canvases the library must hold up on: reference, the smallest sane frame, a portrait
    /// 1080x1920 shot, and the degenerate one-pixel axes that used to divide by zero.</summary>
    public static TheoryData<int, int, string> CanvasTemplates()
    {
        var data = new TheoryData<int, int, string>();
        foreach (var (width, height) in new[] { (320, 180), (64, 64), (1080, 1920), (1, 800), (1024, 1), (1, 1) })
            foreach (string template in Templates)
                data.Add(width, height, template);
        return data;
    }

    public static TheoryData<string> AllTemplates()
    {
        var data = new TheoryData<string>();
        foreach (string template in Templates) data.Add(template);
        return data;
    }

    /// <summary>Applies one template over <c>[start, end)</c> and reports whether it was accepted.</summary>
    private static bool Apply(string template, EditorDocument doc, int start, int end) => template switch
    {
        "lower_third" => MotionGraphicsTemplateLibrary.ApplyLowerThird(doc, "JANE DOE", "Chief Broadcast Correspondent", start, end),
        "rec_hud" => MotionGraphicsTemplateLibrary.ApplyCameraRecHud(doc, start, end),
        "callout" => MotionGraphicsTemplateLibrary.ApplyCalloutPointer(doc, "SIGNAL ORIGIN", .62, .38, start, end),
        "split_title" => MotionGraphicsTemplateLibrary.ApplySplitRevealTitle(doc, "SPLIT", "REVEAL", start, end),
        _ => throw new ArgumentOutOfRangeException(nameof(template), template, "Unknown template."),
    };

    /// <summary>Text layers a template is expected to add, so an editable caption cannot silently become a raster.</summary>
    private static int Captions(string template) => template switch
    {
        "lower_third" => 2,
        "rec_hud" => 1,
        "callout" => 1,
        _ => 2,
    };

    /// <summary>Share of the frame a template is expected to cover at its peak, so "did nothing" fails.</summary>
    private static double Coverage(string template) => template switch
    {
        "lower_third" => .015,
        "rec_hud" => .0004,
        "callout" => .0010,
        _ => .012,
    };

    private static Surface Frame(EditorDocument doc, int frame) =>
        new CanvasCompositor(AnimationEvaluator.Evaluate(doc.Snapshot, frame)).Render();

    private static byte[] FrameBytes(EditorDocument doc, int frame) => [.. Frame(doc, frame).Pixels];

    private static byte[] FrameBytes(ProjectSnapshot snapshot, int frame) =>
        [.. new CanvasCompositor(AnimationEvaluator.Evaluate(snapshot, frame)).Render().Pixels];

    /// <summary>
    /// A detailed stand-in for a finished shot: a warm/cool checkerboard rolled off by a diagonal
    /// gradient, so a dark scrim, a thin overlay and a caption all have real edges to sit on.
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

    private static EditorDocument Stage(int width, int height)
    {
        var doc = EditorDocument.Create(width, height);
        doc.ImportImage(Plate(width, height), "Shot");
        return doc;
    }

    /// <summary>The pre-existing layer ids, so a test can look at only the tracks a template added.</summary>
    private static HashSet<Guid> LayerIds(EditorDocument doc) => [.. doc.Snapshot.Manifest.Layers.Select(layer => layer.Id)];

    /// <summary>Frames whose pixels differ between two renders; a template that does nothing scores 0.</summary>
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

    private static LayerAnimationTrack Track(EditorDocument doc, string name)
    {
        var timeline = Assert.IsType<ProjectTimeline>(doc.Snapshot.Manifest.Timeline);
        var layer = doc.Snapshot.Manifest.Layers.Single(candidate => candidate.Name == name);
        return timeline.Tracks.Single(track => track.LayerId == layer.Id);
    }

    private static double KeyAt(LayerAnimationTrack track, AnimationProperty property, int frame) =>
        track.Keys(property).Single(key => key.Frame == frame).Value;

    /// <summary>Asserts every track the template added is clipped inside the promised window, keys included.</summary>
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
    [MemberData(nameof(CanvasTemplates))]
    public void EveryTemplateRendersInsideItsWindowAndUndoesInOneStep(int width, int height, string template)
    {
        var doc = Stage(width, height);
        var before = LayerIds(doc);
        int images = doc.Snapshot.Images.Count;
        Surface untouched = Frame(doc, (Start + End) / 2);
        byte[] untouchedBytes = [.. untouched.Pixels];

        Assert.True(Apply(template, doc, Start, End), $"{template} refused a {width}x{height} canvas.");

        ProjectValidator.Validate(doc.Snapshot.Manifest);
        var timeline = Assert.IsType<ProjectTimeline>(doc.Snapshot.Manifest.Timeline);
        Assert.True(timeline.IsValidFor(doc.Snapshot.Manifest.Layers), $"{template} published a timeline the validator refuses.");
        Assert.True(doc.Snapshot.Manifest.Layers.Count > before.Count);

        AssertNewTracksClipInside(doc, before, Start, End);
        AssertPremultiplied(doc);

        // The middle of the clip must show the template, on every canvas size. A canvas too small to
        // hold a caption can only carry the part of the design that fits in it, so it is asked for a
        // single changed pixel rather than for a share of a frame it does not have.
        Surface rendered = Frame(doc, (Start + End) / 2);
        Assert.NotEqual(untouchedBytes, [.. rendered.Pixels]);
        int changed = ChangedPixels(untouched, rendered);
        int minimum = width * height < 4096 ? 1 : Math.Max(24, (int)(width * height * Coverage(template)));
        Assert.True(changed >= minimum,
            $"{template} changed {changed} pixels at {width}x{height}, under the {minimum} it needs to count as a motion graphic.");

        Assert.True(doc.Undo());
        Assert.Equal(before.Count, doc.Snapshot.Manifest.Layers.Count);
        Assert.Equal(images, doc.Snapshot.Images.Count);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
        Assert.Equal(untouchedBytes, FrameBytes(doc, (Start + End) / 2));
    }

    [Theory]
    [MemberData(nameof(AllTemplates))]
    public void NothingRendersOutsideTheTemplateWindow(string template)
    {
        var doc = Stage(320, 180);
        byte[] leadBefore = FrameBytes(doc, Start - 1);
        byte[] trailBefore = FrameBytes(doc, End);

        Assert.True(Apply(template, doc, Start, End));

        // Frames on either side of the clip must be pixel-identical to the untouched frame.
        Assert.Equal(leadBefore, FrameBytes(doc, Start - 1));
        Assert.Equal(trailBefore, FrameBytes(doc, End));
        Assert.Equal(leadBefore, FrameBytes(doc, 0));
        Assert.Equal(trailBefore, FrameBytes(doc, End + 3));

        // ...while the middle of the clip is unmistakably changed.
        Assert.NotEqual(leadBefore, FrameBytes(doc, (Start + End) / 2));
    }

    [Theory]
    [MemberData(nameof(AllTemplates))]
    public void EveryAddedTrackIsKeyedToNothingOnBothEndsOfItsClip(string template)
    {
        var doc = Stage(320, 180);
        var before = LayerIds(doc);

        Assert.True(Apply(template, doc, Start, End));

        var timeline = Assert.IsType<ProjectTimeline>(doc.Snapshot.Manifest.Timeline);
        var added = timeline.Tracks.Where(track => !before.Contains(track.LayerId)).ToArray();
        foreach (var track in added)
        {
            Assert.NotEmpty(track.Opacity);
            Assert.Equal(track.InFrame, track.Opacity[0].Frame);
            Assert.Equal(0d, track.Opacity[0].Value);
            Assert.Equal(track.OutFrame - 1, track.Opacity[^1].Frame);
            Assert.Equal(0d, track.Opacity[^1].Value);
            // The hold in the middle is really visible, or the clip would be a fade through nothing.
            Assert.True(track.Opacity.Any(key => key.Value > .5), "A track never becomes visible inside its own clip.");
        }
    }

    [Theory]
    [MemberData(nameof(AllTemplates))]
    public void SameArgumentsAlwaysRenderTheSameBytes(string template)
    {
        var first = Stage(320, 180);
        var second = Stage(320, 180);

        Assert.True(Apply(template, first, Start, End));
        Assert.True(Apply(template, second, Start, End));

        foreach (int frame in new[] { Start, (Start + End) / 2, End - 1 })
            Assert.Equal(FrameBytes(first, frame), FrameBytes(second, frame));
    }

    [Theory]
    [MemberData(nameof(AllTemplates))]
    public void InvalidWindowsReturnFalseAndLeaveTheDocumentUntouched(string template)
    {
        var doc = Stage(320, 180);
        int layers = doc.Snapshot.Manifest.Layers.Count, images = doc.Snapshot.Images.Count;

        foreach (int start in new[] { -1, int.MinValue })
            Assert.False(Apply(template, doc, start, End), $"{template} accepted the start frame {start}.");

        foreach (int end in new[] { ProjectTimeline.MaxFrames + 1, int.MaxValue })
            Assert.False(Apply(template, doc, Start, end), $"{template} accepted the end frame {end}.");

        // Shorter than the shortest readable window, and longer than the keyframe budget allows.
        Assert.False(Apply(template, doc, Start, Start + MotionGraphicsTemplateLibrary.MinSpanFrames - 1));
        Assert.False(Apply(template, doc, Start, Start + MotionGraphicsTemplateLibrary.MaxSpanFrames + 1));
        Assert.False(Apply(template, doc, End, Start));
        Assert.False(Apply(template, doc, Start, Start));

        Assert.Equal(layers, doc.Snapshot.Manifest.Layers.Count);
        Assert.Equal(images, doc.Snapshot.Images.Count);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
        ProjectValidator.Validate(doc.Snapshot.Manifest);

        // ...while both ends of the documented window, and the smallest span, are accepted.
        Assert.True(Apply(template, doc, Start, Start + MotionGraphicsTemplateLibrary.MinSpanFrames));
        Assert.True(Apply(template, doc, Start, Start + MotionGraphicsTemplateLibrary.MaxSpanFrames));
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    [Theory]
    [MemberData(nameof(AllTemplates))]
    public void BlankCaptionsAreRefusedAndLeaveTheDocumentUntouched(string template)
    {
        var doc = Stage(320, 180);
        int layers = doc.Snapshot.Manifest.Layers.Count;

        foreach (string blank in new[] { "", "   ", "\n\t", new string('x', 500) })
            Assert.False(ApplyBlank(template, doc, blank), $"{template} accepted the caption \"{blank[..Math.Min(8, blank.Length)]}\".");

        Assert.Equal(layers, doc.Snapshot.Manifest.Layers.Count);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
    }

    private static bool ApplyBlank(string template, EditorDocument doc, string caption) => template switch
    {
        "lower_third" => MotionGraphicsTemplateLibrary.ApplyLowerThird(doc, caption, "subtitle", Start, End),
        "rec_hud" => MotionGraphicsTemplateLibrary.ApplyCameraRecHud(doc, Start, End, caption),
        "callout" => MotionGraphicsTemplateLibrary.ApplyCalloutPointer(doc, caption, .5, .5, Start, End),
        _ => MotionGraphicsTemplateLibrary.ApplySplitRevealTitle(doc, caption, "bottom", Start, End),
    };

    [Theory]
    [MemberData(nameof(AllTemplates))]
    public void CaptionsStayEditableTextLayers(string template)
    {
        var doc = Stage(320, 180);
        var before = LayerIds(doc);

        Assert.True(Apply(template, doc, Start, End));

        var added = doc.Snapshot.Manifest.Layers.Where(layer => !before.Contains(layer.Id)).ToArray();
        Assert.Equal(Captions(template), added.Count(layer => layer.Text is not null));
        foreach (var caption in added.Where(layer => layer.Text is not null))
        {
            Assert.False(string.IsNullOrWhiteSpace(caption.Text!.Content));
            Assert.True(doc.Snapshot.Images.ContainsKey(caption.Id), "A caption layer must still carry its rasterized pixels.");
        }
    }

    [Theory]
    [MemberData(nameof(AllTemplates))]
    public void RepeatedCallsStackWithoutConflictingNamesOrIds(string template)
    {
        var doc = Stage(320, 180);
        int before = doc.Snapshot.Manifest.Layers.Count;

        Assert.True(Apply(template, doc, Start, End));
        int once = doc.Snapshot.Manifest.Layers.Count;
        Assert.True(Apply(template, doc, Start, End));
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
    [MemberData(nameof(AllTemplates))]
    public void TemplatesExtendATimelineWithoutShorteningIt(string template)
    {
        var doc = Stage(320, 180);
        Assert.True(doc.SetAnimationSettings(300, 24, loop: true));
        Assert.True(doc.SetAnimationClip(doc.Snapshot.Manifest.Layers[0].Id, 0, 300));

        Assert.True(Apply(template, doc, Start, End));
        var timeline = Assert.IsType<ProjectTimeline>(doc.Snapshot.Manifest.Timeline);
        Assert.Equal(300, timeline.DurationFrames);
        Assert.Equal(24, timeline.FramesPerSecond);
        ProjectValidator.Validate(doc.Snapshot.Manifest);

        // A window past the current duration grows it instead of being refused or clamped away.
        Assert.True(Apply(template, doc, 400, 460));
        timeline = Assert.IsType<ProjectTimeline>(doc.Snapshot.Manifest.Timeline);
        Assert.Equal(460, timeline.DurationFrames);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    [Fact]
    public void LowerThirdSlidesInFromTheDockedSideAndUsesTheAccent()
    {
        var left = Stage(320, 180);
        var right = Stage(320, 180);
        Assert.True(MotionGraphicsTemplateLibrary.ApplyLowerThird(left, "JANE DOE", "Correspondent", Start, End));
        Assert.True(MotionGraphicsTemplateLibrary.ApplyLowerThird(right, "JANE DOE", "Correspondent", Start, End, alignRight: true));

        int mid = (Start + End) / 2;
        var leftBar = Track(left, "MG_LowerThirdAccentBar");
        var rightBar = Track(right, "MG_LowerThirdAccentBar");
        Assert.True(KeyAt(leftBar, AnimationProperty.PositionX, mid) < 160, "The left-docked bar belongs on the left.");
        Assert.True(KeyAt(rightBar, AnimationProperty.PositionX, mid) > 160, "The right-docked bar belongs on the right.");

        // The entrance really comes from the outside: the first frame is further out than the rest pose.
        Assert.True(KeyAt(leftBar, AnimationProperty.PositionX, Start) < KeyAt(leftBar, AnimationProperty.PositionX, mid));
        Assert.True(KeyAt(rightBar, AnimationProperty.PositionX, Start) > KeyAt(rightBar, AnimationProperty.PositionX, mid));
        Assert.NotEqual(FrameBytes(left, mid), FrameBytes(right, mid));

        var warm = Stage(320, 180);
        var cool = Stage(320, 180);
        Assert.True(MotionGraphicsTemplateLibrary.ApplyLowerThird(warm, "JANE DOE", "Correspondent", Start, End,
            new AdjustmentColor(1, .55, .10)));
        Assert.True(MotionGraphicsTemplateLibrary.ApplyLowerThird(cool, "JANE DOE", "Correspondent", Start, End,
            new AdjustmentColor(.10, .55, 1)));
        Assert.NotEqual(FrameBytes(warm, mid), FrameBytes(cool, mid));
    }

    [Fact]
    public void LowerThirdRejectsBadAccentChannels()
    {
        var doc = Stage(320, 180);
        int layers = doc.Snapshot.Manifest.Layers.Count;

        Assert.False(MotionGraphicsTemplateLibrary.ApplyLowerThird(doc, "A", "B", Start, End, new AdjustmentColor(double.NaN, .5, .5)));
        Assert.False(MotionGraphicsTemplateLibrary.ApplyLowerThird(doc, "A", "B", Start, End, new AdjustmentColor(.5, double.PositiveInfinity, .5)));
        Assert.False(MotionGraphicsTemplateLibrary.ApplyLowerThird(doc, "A", "B", Start, End, new AdjustmentColor(.5, .5, double.NegativeInfinity)));
        Assert.False(MotionGraphicsTemplateLibrary.ApplyLowerThird(doc, "A", "B", Start, End, new AdjustmentColor(1.4, .5, .5)));

        Assert.Equal(layers, doc.Snapshot.Manifest.Layers.Count);
        Assert.Null(doc.Snapshot.Manifest.Timeline);

        // Both ends of the documented range are accepted.
        Assert.True(MotionGraphicsTemplateLibrary.ApplyLowerThird(doc, "A", "B", Start, End, new AdjustmentColor(0, 0, 0)));
        Assert.True(MotionGraphicsTemplateLibrary.ApplyLowerThird(doc, "A", "B", Start, End, new AdjustmentColor(1, 1, 1)));
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    [Fact]
    public void CameraRecHudPulsesTheRecordDot()
    {
        var doc = Stage(320, 180);
        Assert.True(MotionGraphicsTemplateLibrary.ApplyCameraRecHud(doc, Start, End));

        var dot = Track(doc, "MG_RecDot");
        var scales = dot.ScaleX.Select(key => key.Value).ToArray();
        Assert.True(scales.Count() > 1, "The record dot must be keyed at all.");
        Assert.True(scales.Max() - scales.Min() > .1, "The record dot must actually pulse.");

        var frame = Track(doc, "MG_RecFrameBrackets");
        Assert.NotEmpty(frame.ScaleX);
        // The brackets settle from a hair of push-in, and land on their authored frame.
        Assert.True(frame.ScaleX[0].Value > frame.ScaleX[^1].Value);

        // A custom label reaches the picture instead of being ignored.
        var labeled = Stage(320, 180);
        Assert.True(MotionGraphicsTemplateLibrary.ApplyCameraRecHud(labeled, Start, End, "REC 24FPS"));
        Assert.NotEqual(FrameBytes(doc, (Start + End) / 2), FrameBytes(labeled, (Start + End) / 2));
    }

    [Fact]
    public void CalloutSitsOnTheTargetAndRefusesNonFiniteTargets()
    {
        var doc = Stage(320, 180);
        Assert.True(MotionGraphicsTemplateLibrary.ApplyCalloutPointer(doc, "ORIGIN", .75, .25, Start, End));
        var ring = doc.Snapshot.Manifest.Layers.Single(layer => layer.Name == "MG_CalloutRing");
        Assert.Equal(320 * .75, ring.Transform.Center.X, 3);
        Assert.Equal(180 * .25, ring.Transform.Center.Y, 3);

        // Finite fractions outside the frame are clamped to the edge margin instead of being refused.
        Assert.True(MotionGraphicsTemplateLibrary.ApplyCalloutPointer(doc, "EDGE", -4, 9, Start, End));
        var clamped = doc.Snapshot.Manifest.Layers.Single(layer => layer.Name == "MG_CalloutRing 2");
        Assert.Equal(320 * .02, clamped.Transform.Center.X, 3);
        Assert.Equal(180 * .98, clamped.Transform.Center.Y, 3);

        var rejected = Stage(320, 180);
        int layers = rejected.Snapshot.Manifest.Layers.Count;
        Assert.False(MotionGraphicsTemplateLibrary.ApplyCalloutPointer(rejected, "BAD", double.NaN, .5, Start, End));
        Assert.False(MotionGraphicsTemplateLibrary.ApplyCalloutPointer(rejected, "BAD", .5, double.NaN, Start, End));
        Assert.False(MotionGraphicsTemplateLibrary.ApplyCalloutPointer(rejected, "BAD", double.PositiveInfinity, .5, Start, End));
        Assert.False(MotionGraphicsTemplateLibrary.ApplyCalloutPointer(rejected, "BAD", .5, double.NegativeInfinity, Start, End));
        Assert.False(MotionGraphicsTemplateLibrary.ApplyCalloutPointer(rejected, "BAD", .5, .5, Start, End,
            new AdjustmentColor(.5, .5, 2)));
        Assert.Equal(layers, rejected.Snapshot.Manifest.Layers.Count);
        Assert.Null(rejected.Snapshot.Manifest.Timeline);
    }

    [Fact]
    public void SplitRevealTearsTheSeamOpenFromTheCenterLine()
    {
        var doc = Stage(320, 180);
        Assert.True(MotionGraphicsTemplateLibrary.ApplySplitRevealTitle(doc, "SPLIT", "REVEAL", Start, End));

        var seam = Track(doc, "MG_SplitRevealSeam");
        // A hairline on the first visible frame, the full frame width by the time the tear settles,
        // and back to nothing on the last frame of the clip.
        Assert.Equal(Start, seam.ScaleX[0].Frame);
        Assert.True(seam.ScaleX[0].Value < .1);
        Assert.True(seam.ScaleX.Max(key => key.Value) > .99);
        Assert.Equal(0d, seam.Opacity[^1].Value);

        var canvas = doc.Snapshot.Manifest.Layers.Single(layer => layer.Name == "MG_SplitRevealSeam");
        Assert.Equal(160, canvas.Transform.Center.X, 3);

        // The two rows start on the seam, travel apart for the reveal and fall back onto it on the exit.
        var tracks = Assert.IsType<ProjectTimeline>(doc.Snapshot.Manifest.Timeline).Tracks
            .Where(track => track.PositionY.Count > 0).ToArray();
        Assert.Equal(2, tracks.Length);
        foreach (var track in tracks)
        {
            Assert.Equal(90, track.PositionY[0].Value, 1);
            Assert.Equal(90, track.PositionY[^1].Value, 1);
            Assert.True(track.PositionY.Max(key => Math.Abs(key.Value - 90)) > 10, "The row must travel away from the seam.");
        }
        Assert.True(tracks[0].PositionY.Max(key => key.Value) > 90 && tracks[1].PositionY.Min(key => key.Value) < 90
            || tracks[1].PositionY.Max(key => key.Value) > 90 && tracks[0].PositionY.Min(key => key.Value) < 90,
            "The rows must settle on opposite sides of the seam.");

        var warm = Stage(320, 180);
        var cool = Stage(320, 180);
        Assert.True(MotionGraphicsTemplateLibrary.ApplySplitRevealTitle(warm, "SPLIT", "REVEAL", Start, End,
            new AdjustmentColor(1, .70, .15)));
        Assert.True(MotionGraphicsTemplateLibrary.ApplySplitRevealTitle(cool, "SPLIT", "REVEAL", Start, End,
            new AdjustmentColor(.15, .70, 1)));
        Assert.NotEqual(FrameBytes(warm, (Start + End) / 2), FrameBytes(cool, (Start + End) / 2));
    }

    /// <summary>
    /// The MCP tool builds its layers on a copy of the saved package and writes the package back, so the
    /// generated pixels have to survive a real save and reload. This drives that exact path: save, load,
    /// apply, save again with only the pre-existing assets left untouched, then reload and re-render.
    /// </summary>
    [Theory]
    [MemberData(nameof(AllTemplates))]
    public async Task SavingTheTemplateReloadsTheSameLayersAndPixels(string template)
    {
        string folder = Path.Combine(AppContext.BaseDirectory, "mg-save-" + Guid.NewGuid().ToString("N"));
        try
        {
            var authored = EditorDocument.Create(320, 180);
            authored.ImportImage(Plate(320, 180), "Shot");
            await ProjectStore.SaveAsync(authored.Snapshot, folder);

            var saved = await ProjectStore.LoadAsync(folder);
            var existing = saved.Manifest.Layers.Select(layer => layer.Id).ToHashSet();
            var document = new EditorDocument(saved);

            Assert.True(Apply(template, document, Start, End));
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
            Assert.True(reloaded.Manifest.Timeline is not null, $"{template} lost its timeline across the save.");
            Assert.Equal(Captions(template), reloaded.Manifest.Layers.Count(layer => layer.Text is not null));

            foreach (int frame in new[] { Start, (Start + End) / 2, End - 1 })
                Assert.Equal(FrameBytes(document, frame), FrameBytes(reloaded, frame));
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }
}
