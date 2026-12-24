using Compositor.Core;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// Audit coverage for <see cref="TransitionPackLibrary"/>: every transition builds a valid project from
/// two adjacent shots, stays inside its own window, keys the values it promises on the window's first,
/// middle and last frames, hands the picture to the incoming shot, publishes exactly one history step,
/// and refuses bad layers, bad durations and bad parameters without touching the document.
/// </summary>
public sealed class TransitionPackLibraryTests
{
    /// <summary>The start frame every test transition is anchored on: far enough in that the whole
    /// window still fits a default timeline.</summary>
    private const int Start = 12;

    private const string Dip = "dip_to_color";
    private const string Whip = "whip_push";
    private const string Zoom = "zoom_punch";
    private const string Dissolve = "cross_dissolve";

    private static readonly string[] Actions = [Dip, Whip, Zoom, Dissolve];

    public static TheoryData<string> AllActions()
    {
        var data = new TheoryData<string>();
        foreach (string action in Actions) data.Add(action);
        return data;
    }

    // ------------------------------------------------------------------ fixtures

    /// <summary>A flat, fully opaque plate: every pixel assertion in this file can read one channel.</summary>
    private static Surface Solid(int width, int height, byte red, byte green, byte blue)
    {
        var surface = new Surface(width, height);
        for (int index = 0; index < surface.Pixels.Length; index += 4)
        {
            surface.Pixels[index] = red;
            surface.Pixels[index + 1] = green;
            surface.Pixels[index + 2] = blue;
            surface.Pixels[index + 3] = 255;
        }
        return surface;
    }

    /// <summary>
    /// Two adjacent shots: a cool incoming plate underneath a warm outgoing plate. The outgoing shot is
    /// on top, so the frame before the transition is exactly that shot — the state a cut has to leave
    /// behind and the state the transition has to hand over from.
    /// </summary>
    private static (EditorDocument Doc, Guid Outgoing, Guid Incoming) Scene(int width = 320, int height = 180)
    {
        var doc = EditorDocument.Create(width, height);
        var incoming = doc.ImportImage(Solid(width, height, 40, 90, 220), "ShotB");
        var outgoing = doc.ImportImage(Solid(width, height, 220, 40, 40), "ShotA");
        return (doc, outgoing.Id, incoming.Id);
    }

    private static int DefaultDuration(string action) => action switch
    {
        Dip => TransitionPackLibrary.DefaultDipToColorFrames,
        Whip => TransitionPackLibrary.DefaultWhipPushFrames,
        Zoom => TransitionPackLibrary.DefaultZoomPunchFrames,
        _ => TransitionPackLibrary.DefaultCrossDissolveFrames,
    };

    private static bool Apply(string action, EditorDocument doc, Guid outgoing, Guid incoming,
        int start = Start, int? durationFrames = null, string direction = "left", double peakScale = 1.45,
        ColorRgba? dipColor = null)
    {
        int frames = durationFrames ?? DefaultDuration(action);
        return action switch
        {
            Dip => TransitionPackLibrary.ApplyDipToColorTransition(doc, outgoing, incoming, start, frames, dipColor),
            Whip => TransitionPackLibrary.ApplyWhipPushTransition(doc, outgoing, incoming, start, frames, direction),
            Zoom => TransitionPackLibrary.ApplyZoomPunchTransition(doc, outgoing, incoming, start, frames, peakScale),
            _ => TransitionPackLibrary.ApplyCrossDissolveTransition(doc, outgoing, incoming, start, frames),
        };
    }

    private static LayerAnimationTrack TrackOf(EditorDocument doc, Guid layerId) =>
        Assert.IsType<ProjectTimeline>(doc.Snapshot.Manifest.Timeline).Tracks.Single(track => track.LayerId == layerId);

    /// <summary>The value a track holds on a frame, sampled exactly the way the renderer samples it.</summary>
    private static double ValueAt(LayerAnimationTrack track, AnimationProperty property, int frame, double fallback) =>
        AnimationEvaluator.Sample(track.Keys(property), frame, fallback);

    /// <summary>Left frame of the window the library promises for a start frame and a duration.</summary>
    private static int PeakOf(int start, int duration) => start + duration / 2;

    private static Surface Render(EditorDocument doc, int frame) =>
        new CanvasCompositor(AnimationEvaluator.Evaluate(doc.Snapshot, frame)).Render();

    private static (byte R, byte G, byte B, byte A) Pixel(Surface surface, int x, int y)
    {
        int index = y * surface.Stride + x * 4;
        return (surface.Pixels[index], surface.Pixels[index + 1], surface.Pixels[index + 2], surface.Pixels[index + 3]);
    }

    private static (byte R, byte G, byte B, byte A) Center(EditorDocument doc, int frame) =>
        Pixel(Render(doc, frame), doc.Snapshot.Manifest.Width / 2, doc.Snapshot.Manifest.Height / 2);

    private static void AssertWarm((byte R, byte G, byte B, byte A) pixel) =>
        Assert.True(pixel.R > 180 && pixel.G < 100 && pixel.B < 100, $"Expected the warm outgoing shot, got {pixel}.");

    private static void AssertCool((byte R, byte G, byte B, byte A) pixel) =>
        Assert.True(pixel.B > 170 && pixel.R < 100, $"Expected the cool incoming shot, got {pixel}.");

    // ------------------------------------------------------------------ one valid project per transition

    [Theory]
    [MemberData(nameof(AllActions))]
    public void EveryTransitionBuildsAValidProjectAndUndoesInOneStep(string action)
    {
        var (doc, outgoing, incoming) = Scene();
        var before = doc.Snapshot.Manifest.Layers.Select(layer => layer.Id).ToHashSet();
        int images = doc.Snapshot.Images.Count;
        Surface untouched = Render(doc, Start);

        Assert.True(Apply(action, doc, outgoing, incoming), $"{action} refused a scene of two adjacent shots.");

        // The whole point of going through the automation draft: the published manifest is valid.
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        var timeline = Assert.IsType<ProjectTimeline>(doc.Snapshot.Manifest.Timeline);
        Assert.True(timeline.IsValidFor(doc.Snapshot.Manifest.Layers));
        Assert.True(before.IsSubsetOf(doc.Snapshot.Manifest.Layers.Select(layer => layer.Id)));

        // Exactly one history step for the whole transition, both shots and any layer it added.
        Assert.True(doc.Undo());
        Assert.Null(doc.Snapshot.Manifest.Timeline);
        Assert.Equal(before.Count, doc.Snapshot.Manifest.Layers.Count);
        Assert.Equal(images, doc.Snapshot.Images.Count);
        Assert.True(before.SetEquals(doc.Snapshot.Manifest.Layers.Select(layer => layer.Id)));
        Assert.Equal(untouched.Pixels, Render(doc, Start).Pixels);
    }

    [Theory]
    [MemberData(nameof(AllActions))]
    public void EveryTransitionKeepsEveryKeyInsideItsWindow(string action)
    {
        var (doc, outgoing, incoming) = Scene();
        int duration = DefaultDuration(action);

        Assert.True(Apply(action, doc, outgoing, incoming));

        int first = Start, end = Start + duration;
        var timeline = Assert.IsType<ProjectTimeline>(doc.Snapshot.Manifest.Timeline);
        var tracks = timeline.Tracks.Where(track => track.LayerId == outgoing || track.LayerId == incoming).ToArray();
        Assert.Equal(2, tracks.Length);

        // Both shots cover the window, and neither is shortened to make that happen.
        foreach (var track in tracks)
        {
            Assert.True(track.InFrame <= first, $"{action} clipped a shot to {track.InFrame}, past the promised {first}.");
            Assert.True(track.OutFrame >= end, $"{action} clipped a shot to {track.OutFrame}, before the promised {end}.");
        }

        // The transition keys nothing before the window and nothing after it, on any layer it touched.
        foreach (var track in timeline.Tracks)
        {
            Assert.True(track.InFrame >= 0 && track.OutFrame <= timeline.DurationFrames);
            bool shot = track.LayerId == outgoing || track.LayerId == incoming;
            foreach (var property in Enum.GetValues<AnimationProperty>())
                foreach (var key in track.Keys(property))
                {
                    Assert.True(key.Frame >= track.InFrame && key.Frame < track.OutFrame,
                        $"{action} wrote a {property} key at {key.Frame}, outside the clip [{track.InFrame}, {track.OutFrame}).");
                    if (shot)
                        Assert.True(key.Frame >= first && key.Frame < end,
                            $"{action} wrote a {property} key at {key.Frame}, outside the window [{first}, {end}).");
                }
        }
    }

    [Theory]
    [MemberData(nameof(AllActions))]
    public void EveryTransitionHandsThePictureToTheIncomingShot(string action)
    {
        var (doc, outgoing, incoming) = Scene();
        AssertWarm(Center(doc, Start - 1));

        Assert.True(Apply(action, doc, outgoing, incoming));

        // The outgoing shot is still the picture the frame before the window...
        AssertWarm(Center(doc, Start - 1));
        // ...and the incoming shot is the picture from the end of it on.
        int end = Start + DefaultDuration(action);
        AssertCool(Center(doc, end));
        AssertCool(Center(doc, end + 4));
    }

    [Theory]
    [MemberData(nameof(AllActions))]
    public void SameArgumentsAlwaysRenderTheSameBytes(string action)
    {
        var (first, firstOut, firstIn) = Scene();
        var (second, secondOut, secondIn) = Scene();

        Assert.True(Apply(action, first, firstOut, firstIn));
        Assert.True(Apply(action, second, secondOut, secondIn));

        int end = Start + DefaultDuration(action);
        foreach (int frame in new[] { Start, PeakOf(Start, DefaultDuration(action)), end - 1 })
            Assert.Equal(Render(first, frame).Pixels, Render(second, frame).Pixels);
    }

    // ------------------------------------------------------------------ dip to color

    [Fact]
    public void DipToColorRisesThroughTheColorAndDrainsAway()
    {
        var (doc, outgoing, incoming) = Scene();
        int duration = TransitionPackLibrary.DefaultDipToColorFrames;
        int peak = PeakOf(Start, duration), last = Start + duration - 1;

        Assert.True(Apply(Dip, doc, outgoing, incoming));

        var card = doc.Snapshot.Manifest.Layers.Single(layer => layer.Name.StartsWith("Scene Dip Color", StringComparison.Ordinal));
        var cardTrack = TrackOf(doc, card.Id);
        Assert.Equal(0, ValueAt(cardTrack, AnimationProperty.Opacity, Start, 1), 6);
        Assert.Equal(1, ValueAt(cardTrack, AnimationProperty.Opacity, peak, 1), 6);
        Assert.Equal(0, ValueAt(cardTrack, AnimationProperty.Opacity, last, 1), 6);

        // The card is a full-canvas plate of the default black, so the dip frame is a black frame.
        var image = doc.Snapshot.Images[card.Id];
        Assert.Equal(doc.Snapshot.Manifest.Width, image.Width);
        Assert.Equal(doc.Snapshot.Manifest.Height, image.Height);
        Assert.Equal(((byte)0, (byte)0, (byte)0, (byte)255), Pixel(image, 8, 8));

        var outgoingTrack = TrackOf(doc, outgoing);
        Assert.Equal(1, ValueAt(outgoingTrack, AnimationProperty.Opacity, Start, 1), 6);
        Assert.Equal(0, ValueAt(outgoingTrack, AnimationProperty.Opacity, peak, 1), 6);
        Assert.Equal(0, ValueAt(outgoingTrack, AnimationProperty.Opacity, last, 1), 6);
        var incomingTrack = TrackOf(doc, incoming);
        Assert.Equal(0, ValueAt(incomingTrack, AnimationProperty.Opacity, Start, 1), 6);
        Assert.Equal(1, ValueAt(incomingTrack, AnimationProperty.Opacity, peak, 1), 6);

        var dip = Center(doc, peak);
        Assert.True(dip.R < 20 && dip.G < 20 && dip.B < 20 && dip.A > 240, $"The dip frame must be the flat color, got {dip}.");
    }

    [Fact]
    public void DipToColorHonorsACustomColorAndKeepsATitleAboveItPlaying()
    {
        var (doc, outgoing, incoming) = Scene();
        var title = doc.ImportImage(Solid(320, 180, 30, 210, 60), "Title");
        int duration = TransitionPackLibrary.DefaultDipToColorFrames;
        int peak = PeakOf(Start, duration);
        Surface titleBefore = Render(doc, Start - 1);

        Assert.True(Apply(Dip, doc, outgoing, incoming, dipColor: new ColorRgba(.82, .10, .08)));

        var card = doc.Snapshot.Manifest.Layers.Single(layer => layer.Name.StartsWith("Scene Dip Color", StringComparison.Ordinal));
        Assert.Equal(((byte)209, (byte)26, (byte)20, (byte)255), Pixel(doc.Snapshot.Images[card.Id], 0, 0));

        // The card is inserted above the two shots, not above the third layer: the title still plays.
        Assert.Equal(title.Id, doc.Snapshot.Manifest.Layers[^1].Id);
        var above = Center(doc, peak);
        Assert.True(above.G > 150 && above.R < 100, $"The title above the dip must keep playing, got {above}.");
        Assert.Equal(titleBefore.Pixels, Render(doc, Start - 1).Pixels);
    }

    [Fact]
    public void DipToColorRefusesAnImpossibleColor()
    {
        var (doc, outgoing, incoming) = Scene();
        Assert.False(Apply(Dip, doc, outgoing, incoming, dipColor: new ColorRgba(1.4, 0, 0)));
        Assert.False(Apply(Dip, doc, outgoing, incoming, dipColor: new ColorRgba(0, double.NaN, 0)));
        Assert.Null(doc.Snapshot.Manifest.Timeline);
    }

    // ------------------------------------------------------------------ whip push

    [Theory]
    [InlineData("left", true, -1)]
    [InlineData("right", true, 1)]
    [InlineData("up", false, -1)]
    [InlineData("down", false, 1)]
    public void WhipPushMovesBothShotsTheSameDistanceInTheRequestedDirection(string direction, bool horizontal, int sign)
    {
        var (doc, outgoing, incoming) = Scene();
        int duration = TransitionPackLibrary.DefaultWhipPushFrames;
        int last = Start + duration - 1;
        var axis = horizontal ? AnimationProperty.PositionX : AnimationProperty.PositionY;
        double extent = horizontal ? 320 : 180, half = extent / 2, rest = half;

        Assert.True(Apply(Whip, doc, outgoing, incoming, direction: direction));

        var outTrack = TrackOf(doc, outgoing);
        var inTrack = TrackOf(doc, incoming);
        double outFirst = ValueAt(outTrack, axis, Start, rest), outLast = ValueAt(outTrack, axis, last, rest);
        double inFirst = ValueAt(inTrack, axis, Start, rest), inLast = ValueAt(inTrack, axis, last, rest);

        // The outgoing shot starts where it was and ends clear of the frame on the travel side.
        Assert.Equal(rest, outFirst, 6);
        Assert.Equal(rest, inLast, 6);
        Assert.True(sign < 0 ? outLast <= -half : outLast >= extent + half,
            $"{direction}: the outgoing shot ends at {outLast}, not clear of the frame.");

        // The incoming shot waits beyond the opposite edge before it rides in.
        Assert.True(sign < 0 ? inFirst >= extent + half : inFirst <= -half,
            $"{direction}: the incoming shot starts at {inFirst}, not beyond the opposite edge.");

        // A push is rigid: both plates travel the same distance on one progress curve.
        Assert.Equal(outLast - outFirst, inLast - inFirst, 6);
        Assert.True(Math.Abs(outLast - outFirst) > half, $"{direction}: the whip only moved {outLast - outFirst}px.");
    }

    [Theory]
    [InlineData("LEFT")]
    [InlineData("Right")]
    public void WhipPushAcceptsAnyCasing(string direction)
    {
        var (doc, outgoing, incoming) = Scene();
        Assert.True(Apply(Whip, doc, outgoing, incoming, direction: direction));
    }

    [Theory]
    [InlineData("sideways")]
    [InlineData("")]
    [InlineData("diagonal")]
    public void WhipPushRefusesAnUnknownDirection(string direction)
    {
        var (doc, outgoing, incoming) = Scene();
        Assert.False(Apply(Whip, doc, outgoing, incoming, direction: direction));
        Assert.Null(doc.Snapshot.Manifest.Timeline);
    }

    [Fact]
    public void WhipPushCrossesTheSeamOnTheHalfwayFrame()
    {
        var (doc, outgoing, incoming) = Scene();
        int duration = TransitionPackLibrary.DefaultWhipPushFrames;
        int peak = PeakOf(Start, duration);

        Assert.True(Apply(Whip, doc, outgoing, incoming, direction: "left"));

        // Halfway through a rigid push the boundary between the shots sits on the frame's center, so
        // the left half still shows the outgoing plate and the right half already shows the incoming.
        Surface seam = Render(doc, peak);
        AssertWarm(Pixel(seam, 20, 90));
        AssertCool(Pixel(seam, 300, 90));

        // The plates meet: the push never uncovers the white background between them.
        foreach (int x in new[] { 130, 145, 155, 160, 165, 175, 190 })
        {
            var pixel = Pixel(seam, x, 90);
            Assert.True(!(pixel.R > 240 && pixel.G > 240 && pixel.B > 240),
                $"The push left a hole at x = {x} on the seam frame: {pixel}.");
        }
    }

    [Fact]
    public void WhipPushClipsAMotionBlurOntoTheSeam()
    {
        var (doc, outgoing, incoming) = Scene();
        int duration = TransitionPackLibrary.DefaultWhipPushFrames;
        int peak = PeakOf(Start, duration);

        Assert.True(Apply(Whip, doc, outgoing, incoming));

        var blur = doc.Snapshot.Manifest.Layers.Single(layer => layer.Adjustment is { Kind: AdjustmentKind.MotionBlur });
        Assert.Equal(0, blur.Adjustment!.MotionAngle);
        var track = TrackOf(doc, blur.Id);
        Assert.Equal(peak - 1, track.InFrame);
        Assert.Equal(peak + 2, track.OutFrame);
        // A motion blur carries no keyable amount: its clip is what places it, so it has no keys.
        Assert.Empty(track.EffectAmount);
    }

    // ------------------------------------------------------------------ zoom punch

    [Fact]
    public void ZoomPunchHitsThePeakScaleOnTheSeamAndSettlesBack()
    {
        var (doc, outgoing, incoming) = Scene();
        int duration = TransitionPackLibrary.DefaultZoomPunchFrames;
        int peak = PeakOf(Start, duration), last = Start + duration - 1;
        const double peakScale = 1.45;

        Assert.True(Apply(Zoom, doc, outgoing, incoming, peakScale: peakScale));

        var outTrack = TrackOf(doc, outgoing);
        var inTrack = TrackOf(doc, incoming);

        // The outgoing plate starts at its own framing and is punched to the peak exactly on the seam.
        Assert.Equal(1, ValueAt(outTrack, AnimationProperty.ScaleX, Start, 1), 6);
        Assert.Equal(peakScale, ValueAt(outTrack, AnimationProperty.ScaleX, peak, 1), 6);
        Assert.Equal(peakScale, ValueAt(outTrack, AnimationProperty.ScaleY, peak, 1), 6);

        // The incoming plate starts on the seam at that same magnification and settles back to its own.
        Assert.Equal(peakScale, ValueAt(inTrack, AnimationProperty.ScaleX, peak, 1), 6);
        Assert.Equal(peakScale, ValueAt(inTrack, AnimationProperty.ScaleY, peak, 1), 6);
        Assert.Equal(1, ValueAt(inTrack, AnimationProperty.ScaleX, last, 1), 6);
        Assert.Equal(1, ValueAt(inTrack, AnimationProperty.ScaleY, last, 1), 6);

        // The two shots swap on that one frame, under the punch itself.
        Assert.Equal(1, ValueAt(outTrack, AnimationProperty.Opacity, peak - 1, 1), 6);
        Assert.Equal(0, ValueAt(outTrack, AnimationProperty.Opacity, peak, 1), 6);
        Assert.Equal(0, ValueAt(inTrack, AnimationProperty.Opacity, peak - 1, 1), 6);
        Assert.Equal(1, ValueAt(inTrack, AnimationProperty.Opacity, peak, 1), 6);

        // A punch only magnifies: neither plate is ever smaller than its own framing.
        for (int frame = Start; frame < Start + duration; frame++)
        {
            Assert.True(ValueAt(outTrack, AnimationProperty.ScaleX, frame, 1) >= .999);
            Assert.True(ValueAt(inTrack, AnimationProperty.ScaleX, frame, 1) >= .999);
        }

        AssertCool(Center(doc, peak));
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(1.0)]
    [InlineData(4.5)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void ZoomPunchRefusesAnImpossiblePeakScale(double peakScale)
    {
        var (doc, outgoing, incoming) = Scene();
        Assert.False(Apply(Zoom, doc, outgoing, incoming, peakScale: peakScale));
        Assert.Null(doc.Snapshot.Manifest.Timeline);
    }

    [Fact]
    public void ZoomPunchClipsAZoomBlurThatPeaksOnTheSeam()
    {
        var (doc, outgoing, incoming) = Scene();
        int duration = TransitionPackLibrary.DefaultZoomPunchFrames;
        int peak = PeakOf(Start, duration);

        Assert.True(Apply(Zoom, doc, outgoing, incoming));

        var blur = doc.Snapshot.Manifest.Layers.Single(layer => layer.Adjustment is { Kind: AdjustmentKind.RadialZoomBlur });
        var track = TrackOf(doc, blur.Id);
        Assert.Equal(peak - 1, track.InFrame);
        Assert.Equal(peak + 2, track.OutFrame);
        Assert.Equal(0, ValueAt(track, AnimationProperty.EffectAmount, track.InFrame, 0), 6);
        Assert.Equal(32, ValueAt(track, AnimationProperty.EffectAmount, peak, 0), 6);
        Assert.Equal(0, ValueAt(track, AnimationProperty.EffectAmount, track.OutFrame - 1, 0), 6);
    }

    // ------------------------------------------------------------------ cross dissolve

    [Fact]
    public void CrossDissolveMixIsARealCrossfadeFromTheFirstFrameToTheLast()
    {
        var (doc, outgoing, incoming) = Scene();
        int duration = TransitionPackLibrary.DefaultCrossDissolveFrames;
        int last = Start + duration - 1, middle = Start + duration / 2;

        Assert.True(Apply(Dissolve, doc, outgoing, incoming));

        var outTrack = TrackOf(doc, outgoing);
        var inTrack = TrackOf(doc, incoming);
        Assert.Equal(1, ValueAt(outTrack, AnimationProperty.Opacity, Start, 1), 6);
        Assert.Equal(0, ValueAt(inTrack, AnimationProperty.Opacity, Start, 1), 6);
        Assert.Equal(0, ValueAt(outTrack, AnimationProperty.Opacity, last, 1), 6);
        Assert.Equal(1, ValueAt(inTrack, AnimationProperty.Opacity, last, 1), 6);

        // The two weights always sum to one exposure, so the blend never darkens in the middle.
        foreach (int frame in new[] { Start, middle, last })
            Assert.Equal(1, ValueAt(outTrack, AnimationProperty.Opacity, frame, 1)
                + ValueAt(inTrack, AnimationProperty.Opacity, frame, 1), 6);
        Assert.InRange(ValueAt(outTrack, AnimationProperty.Opacity, middle, 1), .4, .6);

        // Both plates breathe outward across the blend and land back on their own framing.
        Assert.Equal(1, ValueAt(outTrack, AnimationProperty.ScaleX, Start, 1), 6);
        Assert.Equal(1.06, ValueAt(outTrack, AnimationProperty.ScaleX, last, 1), 6);
        Assert.Equal(1.06, ValueAt(inTrack, AnimationProperty.ScaleX, Start, 1), 6);
        Assert.Equal(1, ValueAt(inTrack, AnimationProperty.ScaleX, last, 1), 6);

        // Halfway through, the frame is the two shots mixed, not one of them.
        var mix = Center(doc, middle);
        Assert.True(mix.R > 60 && mix.B > 60, $"The middle of the dissolve must show both shots, got {mix}.");
        Assert.NotEqual(Center(doc, Start), mix);
        Assert.NotEqual(Center(doc, last), mix);
    }

    // ------------------------------------------------------------------ refusals

    [Theory]
    [MemberData(nameof(AllActions))]
    public void EveryTransitionRefusesLayersItCannotAnimate(string action)
    {
        var (doc, outgoing, incoming) = Scene();
        var adjustment = doc.AddAdjustment(AdjustmentKind.Bloom);
        int layers = doc.Snapshot.Manifest.Layers.Count;

        // Unknown, empty, the same shot twice, and a layer that is not a drawable shot.
        Assert.False(Apply(action, doc, Guid.NewGuid(), incoming));
        Assert.False(Apply(action, doc, outgoing, Guid.NewGuid()));
        Assert.False(Apply(action, doc, Guid.Empty, incoming));
        Assert.False(Apply(action, doc, outgoing, outgoing));
        Assert.False(Apply(action, doc, adjustment.Id, incoming));
        Assert.False(Apply(action, doc, outgoing, adjustment.Id));

        // A position lock is enough to refuse the move instead of half-applying it.
        Assert.True(doc.SetLayerLocks(incoming, LayerLocks.Position));
        Assert.False(Apply(action, doc, outgoing, incoming));
        Assert.True(doc.SetLayerLocks(incoming, LayerLocks.None));

        Assert.Equal(layers, doc.Snapshot.Manifest.Layers.Count);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
    }

    [Theory]
    [MemberData(nameof(AllActions))]
    public void EveryTransitionRefusesADurationOrWindowItCannotHonor(string action)
    {
        var (doc, outgoing, incoming) = Scene();
        int layers = doc.Snapshot.Manifest.Layers.Count;

        Assert.False(Apply(action, doc, outgoing, incoming, durationFrames: TransitionPackLibrary.MinDurationFrames - 1));
        Assert.False(Apply(action, doc, outgoing, incoming, durationFrames: TransitionPackLibrary.MaxDurationFrames + 1));
        Assert.False(Apply(action, doc, outgoing, incoming, durationFrames: 0));
        Assert.False(Apply(action, doc, outgoing, incoming, durationFrames: -16));
        Assert.False(Apply(action, doc, outgoing, incoming, start: -1));
        Assert.False(Apply(action, doc, outgoing, incoming, start: ProjectTimeline.MaxFrames));
        // A legal duration that would run past the end of the timeline is refused, not clamped.
        Assert.False(Apply(action, doc, outgoing, incoming, start: ProjectTimeline.MaxFrames - 4, durationFrames: 16));

        Assert.Equal(layers, doc.Snapshot.Manifest.Layers.Count);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
    }

    [Fact]
    public void TheShortestAndLongestWindowsStillBuildValidProjects()
    {
        foreach (string action in Actions)
        {
            foreach (int duration in new[] { TransitionPackLibrary.MinDurationFrames, TransitionPackLibrary.MaxDurationFrames })
            {
                var (doc, outgoing, incoming) = Scene();
                Assert.True(Apply(action, doc, outgoing, incoming, durationFrames: duration),
                    $"{action} refused a {duration}-frame window.");
                ProjectValidator.Validate(doc.Snapshot.Manifest);
                Assert.True(doc.Undo());
                Assert.Null(doc.Snapshot.Manifest.Timeline);
            }
        }
    }
}
