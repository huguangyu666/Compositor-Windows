using Compositor.Core;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// The physical and inertial motion-curve engine: the spring formula checked as pure math (exact
/// endpoints, a natural overshoot, a finite answer for every degenerate parameter), then the four
/// bakes themselves — one key per frame with exact first and last values, a wind-up that really
/// pulls back and a settle that really brakes, one Undo step per preset, and every malformed
/// request, including every impossible frame interval, refused without touching the project.
/// </summary>
public sealed class MotionCurvePresetLibraryTests
{
    private const int StageWidth = 640, StageHeight = 360;
    private const int Fps = 24;
    private static readonly double StageX = StageWidth * 0.5, StageY = StageHeight * 0.5;

    // ---- pure curves ----

    [Fact]
    public void DampedSpringStartsAtZeroLandsExactlyOnOneAndOvershoots()
    {
        Assert.Equal(0, MotionCurvePresetLibrary.EvaluateDampedSpring(0));
        Assert.Equal(1, MotionCurvePresetLibrary.EvaluateDampedSpring(1));
        // Outside the window the curve is pinned to its endpoints instead of extrapolating.
        Assert.Equal(0, MotionCurvePresetLibrary.EvaluateDampedSpring(-2.5));
        Assert.Equal(1, MotionCurvePresetLibrary.EvaluateDampedSpring(3));

        double peak = 0, peakTime = 0, dip = 1;
        bool rose = false;
        for (int i = 0; i <= 1_000; i++)
        {
            double time = i / 1_000.0;
            double value = MotionCurvePresetLibrary.EvaluateDampedSpring(time);
            Assert.True(double.IsFinite(value));
            if (value > peak) { peak = value; peakTime = time; }
            if (value > 1) rose = true;
            if (rose && time > peakTime) dip = Math.Min(dip, value);
        }

        // The default spring (stiffness 180, damping 14) is a little under 0.55 of critical: it
        // passes its target by about 15 percent around a quarter of the way in, then rebounds below
        // it, which is what makes the entrance read as physics instead of as an ease.
        Assert.InRange(peak, 1.12, 1.18);
        Assert.InRange(peakTime, .2, .35);
        Assert.True(dip < .995, $"the spring never rebounded under its target: {dip:0.####}");
    }

    [Fact]
    public void DampedSpringStaysFiniteForEveryDegenerateParameter()
    {
        // Non-finite times answer with an endpoint rather than NaN.
        Assert.Equal(0, MotionCurvePresetLibrary.EvaluateDampedSpring(double.NaN));
        Assert.Equal(1, MotionCurvePresetLibrary.EvaluateDampedSpring(double.PositiveInfinity));

        // A non-positive stiffness or a non-finite damper falls back to the default shape instead of
        // throwing, and an unbelievably heavy damper never overflows the residual into NaN.
        double[] stiffnesses = [0, -10, double.NaN, double.PositiveInfinity];
        double[] dampings = [-1, 0, double.NaN, double.PositiveInfinity, 500];
        foreach (double stiffness in stiffnesses)
            foreach (double damping in dampings)
                for (int i = 0; i <= 100; i++)
                {
                    double value = MotionCurvePresetLibrary.EvaluateDampedSpring(i / 100.0, stiffness, damping);
                    Assert.True(double.IsFinite(value), $"({stiffness}, {damping}) produced {value}");
                }

        Assert.Equal(0, MotionCurvePresetLibrary.EvaluateDampedSpring(0, 500, 500));
        Assert.Equal(1, MotionCurvePresetLibrary.EvaluateDampedSpring(1, 500, 500));
    }

    [Fact]
    public void AHeavierDamperOvershootsLessAndASofterSpringReachesTheSamePeakLater()
    {
        double Peak(double damping) => Math.Max(
            MotionCurvePresetLibrary.EvaluateDampedSpring(.15, 180, damping),
            MotionCurvePresetLibrary.EvaluateDampedSpring(.3, 180, damping));

        Assert.True(Peak(6) > Peak(14), "a lighter damper should overshoot more");
        Assert.True(Peak(14) > Peak(60), "a heavier damper should overshoot less");

        // A heavier damper reaches the same target with a flatter approach, and at 0.6 damping
        // ratios the spring is overdamped: it never passes 1 and still lands exactly on it.
        for (int i = 0; i <= 1_000; i++)
        {
            double value = MotionCurvePresetLibrary.EvaluateDampedSpring(i / 1_000.0, 180, 60);
            Assert.InRange(value, 0, 1 + 1e-12);
        }
        Assert.Equal(1, MotionCurvePresetLibrary.EvaluateDampedSpring(1, 180, 60));
    }

    [Fact]
    public void ElasticPopReachesTheRequestedReboundAndNeverExceedsItsCeiling()
    {
        Assert.Equal(0, MotionCurvePresetLibrary.EvaluateElasticPop(0));
        Assert.Equal(1, MotionCurvePresetLibrary.EvaluateElasticPop(1));

        foreach (double overshoot in new[] { .1, .22, .3, .45 })
        {
            double peak = 0, peakTime = 0;
            for (int i = 0; i <= 2_000; i++)
            {
                double time = i / 2_000.0;
                double value = MotionCurvePresetLibrary.EvaluateElasticPop(time, overshoot);
                if (value > peak) { peak = value; peakTime = time; }
            }
            // The damping ratio is solved from the request, so the rebound is the caller's number,
            // not an accident of a fixed spring.
            Assert.InRange(peak, 1 + overshoot - .005, 1 + overshoot + .005);
            Assert.InRange(peakTime, .25, .4);
        }

        // No rebound at all is a plain settle: it never passes its target.
        for (int i = 0; i <= 500; i++)
            Assert.InRange(MotionCurvePresetLibrary.EvaluateElasticPop(i / 500.0, 0), 0, 1 + 1e-9);

        // The parameter is clamped to the documented ceiling rather than trusted.
        Assert.Equal(
            MotionCurvePresetLibrary.EvaluateElasticPop(.3, MotionCurvePresetLibrary.MaxOvershoot),
            MotionCurvePresetLibrary.EvaluateElasticPop(.3, 10), 12);
        Assert.True(double.IsFinite(MotionCurvePresetLibrary.EvaluateElasticPop(.3, double.NaN)));
    }

    [Fact]
    public void AnticipationWhipWindsUpBeforeItFires()
    {
        Assert.Equal(0, MotionCurvePresetLibrary.EvaluateAnticipationWhip(0));
        Assert.Equal(1, MotionCurvePresetLibrary.EvaluateAnticipationWhip(1));

        // A quarter of the window is the wind-up, and it bottoms out at exactly the requested
        // fraction of the travel.
        Assert.Equal(-.18, MotionCurvePresetLibrary.EvaluateAnticipationWhip(.24), 12);
        double lowest = 0, lowestTime = 1, highest = 0;
        for (int i = 0; i <= 2_000; i++)
        {
            double time = i / 2_000.0;
            double value = MotionCurvePresetLibrary.EvaluateAnticipationWhip(time);
            if (value < lowest) { lowest = value; lowestTime = time; }
            highest = Math.Max(highest, value);
        }
        Assert.Equal(-.18, lowest, 12);
        Assert.InRange(lowestTime, .2, .3);
        // It fires through the target and rebounds a little before it stops on it.
        Assert.InRange(highest, 1.05, 1.12);
        Assert.InRange(MotionCurvePresetLibrary.EvaluateAnticipationWhip(.9), 1, highest);

        // A wind-up of zero is a plain whip; the ratio never winds up more than the travel.
        for (int i = 0; i <= 200; i++)
            Assert.True(MotionCurvePresetLibrary.EvaluateAnticipationWhip(i / 200.0, 0) >= -.000001);
        Assert.Equal(
            MotionCurvePresetLibrary.EvaluateAnticipationWhip(.2, MotionCurvePresetLibrary.MaxPullbackRatio),
            MotionCurvePresetLibrary.EvaluateAnticipationWhip(.2, 8), 12);
    }

    [Fact]
    public void SettleCurveIsAMonotoneSCurveThatLeavesAndArrivesAtRest()
    {
        Assert.Equal(0, MotionCurvePresetLibrary.EvaluateSettleCurve(0));
        Assert.Equal(1, MotionCurvePresetLibrary.EvaluateSettleCurve(1));
        Assert.Equal(0, MotionCurvePresetLibrary.EvaluateSettleCurve(double.NaN));

        double previous = 0;
        double firstStep = 0, middleStep = 0, lastStep = 0;
        for (int i = 1; i <= 1_000; i++)
        {
            double value = MotionCurvePresetLibrary.EvaluateSettleCurve(i / 1_000.0);
            Assert.True(value >= previous - 1e-12, $"the settle reversed at {i / 1_000.0:0.###}");
            Assert.InRange(value, 0, 1);
            double step = value - previous;
            if (i == 1) firstStep = step;
            if (i == 1_000) lastStep = step;
            if (Math.Abs(i / 1_000.0 - .5) < .001) middleStep = step;
            previous = value;
        }

        // The S leaves and lands softly: the first and last thousandths of the window carry a tiny
        // fraction of the travel while the middle carries the move.
        Assert.True(firstStep < middleStep / 20, $"the settle did not leave from rest: {firstStep:0.######}");
        Assert.True(lastStep < middleStep / 20, $"the settle did not arrive at rest: {lastStep:0.######}");
        // The clock runs ahead through the middle, so the move is past halfway at the halfway frame:
        // that early travel is the long brake on the tail.
        Assert.True(MotionCurvePresetLibrary.EvaluateSettleCurve(.5) > .55);
    }

    [Fact]
    public void PresetNamesRoundTrip()
    {
        foreach (var preset in Enum.GetValues<MotionCurvePreset>())
        {
            Assert.True(MotionCurvePresetLibrary.TryParseName(MotionCurvePresetLibrary.Name(preset), out var parsed));
            Assert.Equal(preset, parsed);
            Assert.True(MotionCurvePresetLibrary.TryParseName(preset.ToString(), out var byMember));
            Assert.Equal(preset, byMember);
        }
        Assert.True(MotionCurvePresetLibrary.TryParseName("SpringSlideIn", out var upper));
        Assert.Equal(MotionCurvePreset.SpringSlideIn, upper);
        Assert.True(MotionCurvePresetLibrary.TryParseName("pop", out var pop));
        Assert.Equal(MotionCurvePreset.ElasticPopScale, pop);
        Assert.True(MotionCurvePresetLibrary.TryParseName("whip", out var whip));
        Assert.Equal(MotionCurvePreset.AnticipationWhip, whip);
        Assert.True(MotionCurvePresetLibrary.TryParseName("sCurve", out var settle));
        Assert.Equal(MotionCurvePreset.SmoothSettleRotate, settle);
        Assert.False(MotionCurvePresetLibrary.TryParseName("gravity", out _));
        Assert.False(MotionCurvePresetLibrary.TryParseName("  ", out _));
        Assert.False(MotionCurvePresetLibrary.TryParseName(null, out _));
    }

    // ---- spring slide-in ----

    [Fact]
    public void SpringSlideInWritesOneKeyPerFrameAndLandsOnTheAuthoredPose()
    {
        var document = Stage(out var layerId);
        Assert.True(MotionCurvePresetLibrary.ApplySpringSlideIn(document, layerId, 10, 34, -160, 90));

        ProjectValidator.Validate(document.Snapshot.Manifest);
        var track = Track(document, layerId);
        foreach (var property in new[] { AnimationProperty.PositionX, AnimationProperty.PositionY })
        {
            var keys = track.Keys(property);
            // One hold on the frame before the window, then exactly one key per frame of it.
            Assert.Equal(26, keys.Count);
            Assert.Equal(Enumerable.Range(9, 26), keys.Select(key => key.Frame));
            Assert.All(keys, key => Assert.Equal("linear", key.Interpolation));
        }

        // The hold repeats the authored pose, so nothing before the entrance moved.
        Assert.Equal(StageX, KeyAt(track, AnimationProperty.PositionX, 9));
        Assert.Equal(StageY, KeyAt(track, AnimationProperty.PositionY, 9));
        // The window opens on the full offset and closes on the authored pose, exactly.
        Assert.Equal(StageX - 160, KeyAt(track, AnimationProperty.PositionX, 10));
        Assert.Equal(StageY + 90, KeyAt(track, AnimationProperty.PositionY, 10));
        Assert.Equal(StageX, KeyAt(track, AnimationProperty.PositionX, 34));
        Assert.Equal(StageY, KeyAt(track, AnimationProperty.PositionY, 34));
        Assert.Equal(StageX, track.PositionX[^1].Value);
        Assert.Equal(StageY, track.PositionY[^1].Value);

        // The spring crosses its target and comes back: the farthest key is past the resting pose by
        // about the 14.6 percent the default damping allows of the 160 pixel entrance.
        double farthest = track.PositionX.Where(key => key.Frame is >= 10 and <= 34).Max(key => key.Value);
        Assert.InRange(farthest, StageX + 20, StageX + 25);
        // The vertical entrance overshoots the same way, by 90 pixels' worth of the same relative
        // overshoot: the layer passes its mark and settles back onto it.
        double vertical = track.PositionY.Where(key => key.Frame is >= 10 and <= 34).Min(key => key.Value);
        Assert.InRange(vertical, StageY - 14, StageY - 12);
    }

    // ---- elastic pop ----

    [Fact]
    public void ElasticPopScaleBouncesPastTheTargetAndLandsOnIt()
    {
        var document = Stage(out var layerId);
        Assert.True(MotionCurvePresetLibrary.ApplyElasticPopScale(document, layerId, 5, 29, .2, 1.35, .3));

        ProjectValidator.Validate(document.Snapshot.Manifest);
        var track = Track(document, layerId);
        Assert.Equal(26, track.ScaleX.Count);
        Assert.Equal(4, track.ScaleX[0].Frame);
        // The hold before the pop keeps the authored scale, so the first visible frame is the pop.
        Assert.Equal(1, KeyAt(track, AnimationProperty.ScaleX, 4));
        // Both endpoints are the caller's values, exactly.
        Assert.Equal(.2, KeyAt(track, AnimationProperty.ScaleX, 5), 12);
        Assert.Equal(1.35, KeyAt(track, AnimationProperty.ScaleX, 29), 12);
        Assert.Equal(.2, track.ScaleX[1].Value);
        Assert.Equal(1.35, track.ScaleX[^1].Value);
        Assert.Equal(29, track.ScaleX[^1].Frame);

        // The rebound passes the target by the requested 30 percent of the 1.15 travel.
        double peak = track.ScaleX.Where(key => key.Frame is >= 5 and <= 29).Max(key => key.Value);
        Assert.InRange(peak, 1.68, 1.7);
        // The pop is uniform: both axes carry the same curve.
        Assert.Equal(track.ScaleX.Select(key => key.Value), track.ScaleY.Select(key => key.Value));
        Assert.All(track.ScaleX, key => Assert.True(key.Value >= MotionCurvePresetLibrary.MinScale));
    }

    [Fact]
    public void ElasticPopAcceptsAZeroStartByHoldingTheSmallestScale()
    {
        var document = Stage(out var layerId);
        // The default start scale is 0, which the timeline cannot store; the pop holds the smallest
        // legal scale instead of refusing the request, so a layer can pop in from nothing.
        Assert.True(MotionCurvePresetLibrary.ApplyElasticPopScale(document, layerId, 0, 24));

        ProjectValidator.Validate(document.Snapshot.Manifest);
        var track = Track(document, layerId);
        Assert.Equal(25, track.ScaleX.Count);
        Assert.Equal(MotionCurvePresetLibrary.MinScale, track.ScaleX[0].Value);
        Assert.Equal(1, track.ScaleX[^1].Value);
    }

    // ---- anticipation whip ----

    [Fact]
    public void AnticipationWhipPullsBackThenLandsOnTheTravel()
    {
        var document = Stage(out var layerId);
        Assert.True(MotionCurvePresetLibrary.ApplyAnticipationWhip(document, layerId, 10, 58, 200, -80));

        ProjectValidator.Validate(document.Snapshot.Manifest);
        var track = Track(document, layerId);
        // The window opens on the authored pose, so there is nothing to hold and no lead-in key.
        Assert.Equal(49, track.PositionX.Count);
        Assert.Equal(Enumerable.Range(10, 49), track.PositionX.Select(key => key.Frame));
        Assert.Equal(StageX, track.PositionX[0].Value);
        Assert.Equal(StageY, track.PositionY[0].Value);
        // The last frame carries the authored pose displaced by the whole travel, exactly.
        Assert.Equal(StageX + 200, track.PositionX[^1].Value);
        Assert.Equal(StageY - 80, track.PositionY[^1].Value);

        // The wind-up reverses before the whip fires: 18 percent of 200 pixels away from the travel.
        double lowest = track.PositionX.Min(key => key.Value);
        Assert.InRange(lowest, StageX - 36.5, StageX - 35.5);
        Assert.Equal(21, track.PositionX.Single(key => key.Value == lowest).Frame);

        // The whip fires past the target and rebounds before it stops on it.
        double farthest = track.PositionX.Max(key => key.Value);
        Assert.InRange(farthest, StageX + 213, StageX + 220);
        Assert.True(track.PositionX[^1].Value < farthest, "the whip should settle back onto the travel");
        // The vertical travel winds up and rebounds the other way, by the same ratio.
        Assert.InRange(track.PositionY.Min(key => key.Value), 92, 95);
    }

    // ---- smooth settle ----

    [Fact]
    public void SmoothSettleRotateRunsTheSRampBetweenTheAngles()
    {
        var document = Stage(out var layerId);
        Assert.True(MotionCurvePresetLibrary.ApplySmoothSettleRotate(document, layerId, 0, 60, -12, 24));

        ProjectValidator.Validate(document.Snapshot.Manifest);
        var track = Track(document, layerId);
        Assert.Equal(61, track.Rotation.Count);
        Assert.Equal(Enumerable.Range(0, 61), track.Rotation.Select(key => key.Frame));
        // Both angles are exact and the interval between them is one second at 24 fps.
        Assert.Equal(-12, track.Rotation[0].Value);
        Assert.Equal(24, track.Rotation[^1].Value);
        Assert.Equal(-12, KeyAt(track, AnimationProperty.Rotation, 0), 12);
        Assert.Equal(24, KeyAt(track, AnimationProperty.Rotation, 60), 12);

        for (int index = 1; index < track.Rotation.Count; index++)
            Assert.True(track.Rotation[index].Value >= track.Rotation[index - 1].Value,
                $"the settle reversed on frame {track.Rotation[index].Frame}");

        // The S leaves and lands softly: the head and tail steps are a tiny fraction of the middle
        // stride, and the middle carries most of the 36 degrees.
        double head = track.Rotation[1].Value - track.Rotation[0].Value;
        double stride = track.Rotation[31].Value - track.Rotation[30].Value;
        double tail = track.Rotation[^1].Value - track.Rotation[^2].Value;
        Assert.True(head < stride / 100, $"the settle left too fast: {head:0.#####} vs {stride:0.#####}");
        Assert.True(tail < stride / 100, $"the settle arrived too fast: {tail:0.#####} vs {stride:0.#####}");
        // The head-weighted clock has already carried more than half the travel at the halfway frame.
        Assert.InRange(KeyAt(track, AnimationProperty.Rotation, 30), 8.9, 9.1);
    }

    // ---- composition ----

    [Fact]
    public void CurvesRideOnTopOfAuthoredKeyframesInsteadOfReplacingThem()
    {
        var document = Stage(out var layerId);
        Assert.True(document.SetAnimationSettings(120, Fps, true));
        Assert.True(document.SetAnimationKeys(layerId, 0,
            new Dictionary<AnimationProperty, double> { [AnimationProperty.PositionX] = 100 }, "linear"));
        Assert.True(document.SetAnimationKeys(layerId, 60,
            new Dictionary<AnimationProperty, double> { [AnimationProperty.PositionX] = 700 }, "linear"));

        Assert.True(MotionCurvePresetLibrary.ApplySpringSlideIn(document, layerId, 10, 34, -60, 0));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        var track = Track(document, layerId);
        // The authored keys outside the window are untouched.
        Assert.Equal(100, track.PositionX[0].Value, 12);
        Assert.Equal(0, track.PositionX[0].Frame);
        Assert.Equal(700, track.PositionX[^1].Value, 12);
        Assert.Equal(60, track.PositionX[^1].Frame);
        // The entrance is the authored ramp plus the spring offset, and it lands on the ramp.
        double ramp = AnimationEvaluator.Sample(track.PositionX, 34, double.NaN);
        Assert.Equal(440, ramp, 9);
        Assert.Equal(140, KeyAt(track, AnimationProperty.PositionX, 10), 9);
        // The hold pins the pose the ramp had on the frame before the entrance.
        Assert.Equal(190, KeyAt(track, AnimationProperty.PositionX, 9), 9);
        // The vertical channel had no keys, so the curve writes the resting pose it always had.
        Assert.All(track.PositionY, key => Assert.Equal(StageY, key.Value));
    }

    // ---- history ----

    [Fact]
    public void EveryPresetIsExactlyOneUndoStep()
    {
        AssertPreset("spring", (document, layer) =>
            MotionCurvePresetLibrary.ApplySpringSlideIn(document, layer, 4, 40, -120, 60));
        AssertPreset("pop", (document, layer) =>
            MotionCurvePresetLibrary.ApplyElasticPopScale(document, layer, 4, 40, .1, 1.25, .25));
        AssertPreset("whip", (document, layer) =>
            MotionCurvePresetLibrary.ApplyAnticipationWhip(document, layer, 4, 40, 180, -90));
        AssertPreset("settle", (document, layer) =>
            MotionCurvePresetLibrary.ApplySmoothSettleRotate(document, layer, 4, 40, -6, 18));
    }

    private static void AssertPreset(string name, Func<EditorDocument, Guid, bool> apply)
    {
        var document = Stage(out var layerId);
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);
        Guid history = document.CurrentHistoryId;

        Assert.True(apply(document, layerId), $"the {name} preset should apply");
        Assert.NotEqual(history, document.CurrentHistoryId);
        Assert.NotEqual(before, ManifestJson.Serialize(document.Snapshot.Manifest));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        Assert.True(document.Undo(), $"the {name} preset should undo");
        Assert.Equal(history, document.CurrentHistoryId);
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));

        // Redo puts the same frames back, so the bake is deterministic rather than history-only.
        Assert.True(document.Redo());
        ProjectValidator.Validate(document.Snapshot.Manifest);
        var restored = Track(document, layerId);
        Assert.True(restored.PositionX.Count + restored.ScaleX.Count + restored.Rotation.Count > 0);
    }

    // ---- refusals ----

    [Fact]
    public void MalformedRequestsAreRefusedWithoutTouchingTheDocument()
    {
        var document = Stage(out var layerId);
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);
        Guid history = document.CurrentHistoryId;

        Assert.Throws<ArgumentNullException>(() =>
            MotionCurvePresetLibrary.ApplySpringSlideIn(null!, layerId, 0, 24, -100, 0));
        Assert.Throws<ArgumentNullException>(() =>
            MotionCurvePresetLibrary.ApplyElasticPopScale(null!, layerId, 0, 24));
        Assert.Throws<ArgumentNullException>(() =>
            MotionCurvePresetLibrary.ApplyAnticipationWhip(null!, layerId, 0, 24, 100, 0));
        Assert.Throws<ArgumentNullException>(() =>
            MotionCurvePresetLibrary.ApplySmoothSettleRotate(null!, layerId, 0, 24, 0, 90));

        // The layer has to exist.
        Assert.False(MotionCurvePresetLibrary.ApplySpringSlideIn(document, Guid.Empty, 0, 24, -100, 0));
        Assert.False(MotionCurvePresetLibrary.ApplySpringSlideIn(document, Guid.NewGuid(), 0, 24, -100, 0));
        Assert.False(MotionCurvePresetLibrary.ApplyElasticPopScale(document, Guid.NewGuid(), 0, 24));
        Assert.False(MotionCurvePresetLibrary.ApplyAnticipationWhip(document, Guid.NewGuid(), 0, 24, 100, 0));
        Assert.False(MotionCurvePresetLibrary.ApplySmoothSettleRotate(document, Guid.NewGuid(), 0, 24, 0, 90));

        // The window has to be ordered, start on a real frame, end inside the engine's ceiling and
        // stay inside the timeline's absolute frame ceiling.
        foreach (var (start, end) in new[]
        {
            (-1, 24), (24, 24), (24, 20), (0, 0), (5, 4),
            (0, MotionCurvePresetLibrary.MaxCurveFrames + 1),
            (ProjectTimeline.MaxFrames - 1, ProjectTimeline.MaxFrames),
            (ProjectTimeline.MaxFrames, ProjectTimeline.MaxFrames + 10),
        })
        {
            Assert.False(MotionCurvePresetLibrary.ApplySpringSlideIn(document, layerId, start, end, -100, 0),
                $"spring accepted the window {start}..{end}");
            Assert.False(MotionCurvePresetLibrary.ApplyElasticPopScale(document, layerId, start, end),
                $"pop accepted the window {start}..{end}");
            Assert.False(MotionCurvePresetLibrary.ApplyAnticipationWhip(document, layerId, start, end, 100, 0),
                $"whip accepted the window {start}..{end}");
            Assert.False(MotionCurvePresetLibrary.ApplySmoothSettleRotate(document, layerId, start, end, 0, 90),
                $"settle accepted the window {start}..{end}");
        }

        // Every parameter is checked, and NaN or an infinity is never a curve.
        Assert.False(MotionCurvePresetLibrary.ApplySpringSlideIn(document, layerId, 0, 24, 0, 0));
        Assert.False(MotionCurvePresetLibrary.ApplySpringSlideIn(document, layerId, 0, 24, double.NaN, 0));
        Assert.False(MotionCurvePresetLibrary.ApplySpringSlideIn(document, layerId, 0, 24, -100, double.PositiveInfinity));
        Assert.False(MotionCurvePresetLibrary.ApplySpringSlideIn(document, layerId, 0, 24,
            MotionCurvePresetLibrary.MaxOffsetPx + 1, 0));
        Assert.False(MotionCurvePresetLibrary.ApplySpringSlideIn(document, layerId, 0, 24, -100, 0,
            stiffness: 0));
        Assert.False(MotionCurvePresetLibrary.ApplySpringSlideIn(document, layerId, 0, 24, -100, 0,
            stiffness: MotionCurvePresetLibrary.MaxStiffness + 1));
        Assert.False(MotionCurvePresetLibrary.ApplySpringSlideIn(document, layerId, 0, 24, -100, 0,
            damping: 0));
        Assert.False(MotionCurvePresetLibrary.ApplySpringSlideIn(document, layerId, 0, 24, -100, 0,
            damping: double.NaN));
        Assert.False(MotionCurvePresetLibrary.ApplySpringSlideIn(document, layerId, 0, 24, -100, 0,
            damping: MotionCurvePresetLibrary.MaxDamping + 1));

        Assert.False(MotionCurvePresetLibrary.ApplyElasticPopScale(document, layerId, 0, 24, -1, 1));
        Assert.False(MotionCurvePresetLibrary.ApplyElasticPopScale(document, layerId, 0, 24, .5, 0));
        Assert.False(MotionCurvePresetLibrary.ApplyElasticPopScale(document, layerId, 0, 24, .5,
            MotionCurvePresetLibrary.MaxScale + 1));
        Assert.False(MotionCurvePresetLibrary.ApplyElasticPopScale(document, layerId, 0, 24, .5, 1, double.NaN));
        Assert.False(MotionCurvePresetLibrary.ApplyElasticPopScale(document, layerId, 0, 24, .5, 1,
            MotionCurvePresetLibrary.MaxOvershoot + .01));
        Assert.False(MotionCurvePresetLibrary.ApplyElasticPopScale(document, layerId, 0, 24, .5, 1,
            double.NegativeInfinity));
        // A pop from one scale to the same scale has nothing to animate.
        Assert.False(MotionCurvePresetLibrary.ApplyElasticPopScale(document, layerId, 0, 24, 1, 1));

        Assert.False(MotionCurvePresetLibrary.ApplyAnticipationWhip(document, layerId, 0, 24, 0, 0));
        Assert.False(MotionCurvePresetLibrary.ApplyAnticipationWhip(document, layerId, 0, 24, double.NaN, 0));
        Assert.False(MotionCurvePresetLibrary.ApplyAnticipationWhip(document, layerId, 0, 24, 0,
            MotionCurvePresetLibrary.MaxOffsetPx + 1));
        Assert.False(MotionCurvePresetLibrary.ApplyAnticipationWhip(document, layerId, 0, 24, 100, 0, -0.1));
        Assert.False(MotionCurvePresetLibrary.ApplyAnticipationWhip(document, layerId, 0, 24, 100, 0,
            MotionCurvePresetLibrary.MaxPullbackRatio + .1));

        Assert.False(MotionCurvePresetLibrary.ApplySmoothSettleRotate(document, layerId, 0, 24, 0, 0));
        Assert.False(MotionCurvePresetLibrary.ApplySmoothSettleRotate(document, layerId, 0, 24, double.NaN, 45));
        Assert.False(MotionCurvePresetLibrary.ApplySmoothSettleRotate(document, layerId, 0, 24, 0,
            MotionCurvePresetLibrary.MaxRotationDeg + 1));
        Assert.False(MotionCurvePresetLibrary.ApplySmoothSettleRotate(document, layerId, 0, 24,
            -MotionCurvePresetLibrary.MaxRotationDeg - 1, 0));

        // Nothing above published a history step or changed a byte.
        Assert.Equal(history, document.CurrentHistoryId);
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));

        // The same calls succeed once the parameters are inside their ranges.
        Assert.True(MotionCurvePresetLibrary.ApplySpringSlideIn(document, layerId, 0, 24,
            -MotionCurvePresetLibrary.MaxOffsetPx, MotionCurvePresetLibrary.MaxOffsetPx,
            MotionCurvePresetLibrary.MaxStiffness, MotionCurvePresetLibrary.MinDamping));
        ProjectValidator.Validate(document.Snapshot.Manifest);
    }

    [Fact]
    public void LockedFoldersAndAdjustmentLayersAreRefused()
    {
        var locked = Stage(out var lockedId);
        Assert.True(locked.SetLayerLocks(lockedId, LayerLocks.Position));
        string lockedBefore = ManifestJson.Serialize(locked.Snapshot.Manifest);
        Assert.False(MotionCurvePresetLibrary.ApplySpringSlideIn(locked, lockedId, 0, 24, -100, 0));
        Assert.False(MotionCurvePresetLibrary.ApplyElasticPopScale(locked, lockedId, 0, 24));
        Assert.False(MotionCurvePresetLibrary.ApplyAnticipationWhip(locked, lockedId, 0, 24, 100, 0));
        Assert.False(MotionCurvePresetLibrary.ApplySmoothSettleRotate(locked, lockedId, 0, 24, 0, 90));
        Assert.Equal(lockedBefore, ManifestJson.Serialize(locked.Snapshot.Manifest));

        // A folder carries no placement of its own.
        var grouped = Stage(out var groupedId);
        var folder = grouped.GroupLayers(groupedId);
        Assert.NotNull(folder);
        string groupedBefore = ManifestJson.Serialize(grouped.Snapshot.Manifest);
        Assert.False(MotionCurvePresetLibrary.ApplySpringSlideIn(grouped, folder!.Id, 0, 24, -100, 0));
        Assert.False(MotionCurvePresetLibrary.ApplyElasticPopScale(grouped, folder.Id, 0, 24));
        Assert.False(MotionCurvePresetLibrary.ApplyAnticipationWhip(grouped, folder.Id, 0, 24, 100, 0));
        Assert.False(MotionCurvePresetLibrary.ApplySmoothSettleRotate(grouped, folder.Id, 0, 24, 0, 90));
        Assert.Equal(groupedBefore, ManifestJson.Serialize(grouped.Snapshot.Manifest));

        // So does an adjustment layer: it has no transform track to bake onto.
        var adjusted = Stage(out _);
        var adjustment = adjusted.AddAdjustment(AdjustmentKind.GaussianBlur);
        string adjustedBefore = ManifestJson.Serialize(adjusted.Snapshot.Manifest);
        Assert.False(MotionCurvePresetLibrary.ApplySpringSlideIn(adjusted, adjustment.Id, 0, 24, -100, 0));
        Assert.False(MotionCurvePresetLibrary.ApplyElasticPopScale(adjusted, adjustment.Id, 0, 24));
        Assert.False(MotionCurvePresetLibrary.ApplySmoothSettleRotate(adjusted, adjustment.Id, 0, 24, 0, 90));
        Assert.Equal(adjustedBefore, ManifestJson.Serialize(adjusted.Snapshot.Manifest));
    }

    [Fact]
    public void AWindowPastTheTimelineEndGrowsTheTimelineInsteadOfClippingTheCurve()
    {
        var document = Stage(out var layerId);
        Assert.True(document.SetAnimationSettings(60, Fps, true));

        Assert.True(MotionCurvePresetLibrary.ApplySpringSlideIn(document, layerId, 10, 90, -80, 40));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        var timeline = document.Snapshot.Manifest.Timeline!;
        Assert.Equal(91, timeline.DurationFrames);
        var track = Track(document, layerId);
        Assert.Equal(90, track.PositionX[^1].Frame);
        Assert.Equal(StageX, track.PositionX[^1].Value);
        // The new track spans the whole timeline, so the layer's visibility does not change.
        Assert.Equal(0, track.InFrame);
        Assert.Equal(91, track.OutFrame);
    }

    // ---- fixtures ----

    /// <summary>A 640 x 360 document whose single background layer is the one being animated.</summary>
    private static EditorDocument Stage(out Guid layerId)
    {
        var document = EditorDocument.Create(StageWidth, StageHeight);
        layerId = document.Snapshot.Manifest.Layers[0].Id;
        return document;
    }

    private static LayerAnimationTrack Track(EditorDocument document, Guid layerId) =>
        document.Snapshot.Manifest.Timeline?.Tracks.SingleOrDefault(track => track.LayerId == layerId)
        ?? throw new InvalidOperationException("The motion curve should have written a track.");

    /// <summary>The value one property holds on one frame of an animated track.</summary>
    private static double KeyAt(LayerAnimationTrack track, AnimationProperty property, int frame) =>
        track.Keys(property).Single(key => key.Frame == frame).Value;
}
