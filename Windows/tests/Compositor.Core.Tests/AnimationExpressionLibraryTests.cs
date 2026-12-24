using Compositor.Core;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// The AE expression baker: the four pure fields checked at their mathematical boundaries (a bounded
/// seeded wiggle, a drop that lands exactly on its last frame and never rebounds higher than before,
/// a pendulum at its angle on release and at rest on the last frame, a pulse peaking on every beat),
/// then the document edits themselves — one baked key per frame on top of the authored pose, the
/// ping-pong loop mirroring around its last authored key, exactly one Undo step per expression, and
/// every malformed request refused without touching the project.
/// </summary>
public sealed class AnimationExpressionLibraryTests
{
    private const int StageWidth = 640, StageHeight = 360;
    private const int Fps = 24;
    private static readonly double StageY = StageHeight * 0.5;

    // ---- pure fields ----

    [Fact]
    public void WiggleFieldIsBoundedSeededAndSmooth()
    {
        double maximum = 0;
        for (int sample = 0; sample <= 2_000; sample++)
        {
            double value = AnimationExpressionLibrary.Wiggle(sample / 24.0, 2, 42);
            Assert.InRange(value, -1, 1);
            maximum = Math.Max(maximum, Math.Abs(value));
        }
        // The field really wobbles rather than sitting near zero.
        Assert.True(maximum > .5, $"the wiggle field only reached {maximum:0.###}");

        // Deterministic in its seed, and decorrelated between channels.
        Assert.Equal(AnimationExpressionLibrary.Wiggle(1.25, 2, 42), AnimationExpressionLibrary.Wiggle(1.25, 2, 42));
        Assert.NotEqual(AnimationExpressionLibrary.Wiggle(1.25, 2, 42), AnimationExpressionLibrary.Wiggle(1.25, 2, 43));
        Assert.NotEqual(AnimationExpressionLibrary.Wiggle(1.25, 2, 42, 0), AnimationExpressionLibrary.Wiggle(1.25, 2, 42, 1));

        // One frame at two cycles per second stays inside a lattice cell, so the wobble reads as motion
        // rather than as per-frame static.
        double previous = AnimationExpressionLibrary.Wiggle(0, 2, 42), largestStep = 0;
        for (int frame = 1; frame <= 240; frame++)
        {
            double current = AnimationExpressionLibrary.Wiggle(frame / 24.0, 2, 42);
            largestStep = Math.Max(largestStep, Math.Abs(current - previous));
            previous = current;
        }
        Assert.True(largestStep < .5, $"the wiggle field jumped {largestStep:0.###} in one frame");
        Assert.True(largestStep > .001, "the wiggle field does not move at all");

        // A non-finite time is a well-defined sample, not an exception.
        Assert.Equal(0, AnimationExpressionLibrary.Wiggle(double.NaN, 2, 42));
        Assert.True(double.IsFinite(AnimationExpressionLibrary.Wiggle(0, 2, 42)));
    }

    [Fact]
    public void BounceFallsAcceleratesAndSettlesWithShrinkingRebounds()
    {
        const double seconds = 36 / 24.0;
        const double height = 220;
        Assert.Equal(0, AnimationExpressionLibrary.BounceOffset(0, seconds, height, .55));
        Assert.Equal(height, AnimationExpressionLibrary.BounceOffset(seconds, seconds, height, .55));
        Assert.Equal(height, AnimationExpressionLibrary.BounceOffset(seconds + 10, seconds, height, .55));
        Assert.Equal(0, AnimationExpressionLibrary.BounceOffset(-1, seconds, height, .55));
        Assert.Equal(0, AnimationExpressionLibrary.BounceOffset(0, 0, height, .55));

        // The free fall is quadratic: in the first hundredth of a second it covers a quarter of what
        // it covers in the first two hundredths, and it never leaves the requested span.
        double early = AnimationExpressionLibrary.BounceOffset(.01, seconds, height, .55);
        Assert.Equal(.25, AnimationExpressionLibrary.BounceOffset(.005, seconds, height, .55) / early, 9);
        double previous = 0;
        for (int sample = 0; sample <= 720; sample++)
        {
            double offset = AnimationExpressionLibrary.BounceOffset(sample / 480.0, seconds, height, .55);
            Assert.InRange(offset, 0, height);
            previous = offset;
        }
        Assert.Equal(height, previous);

        // Every rebound is lower than the one before it, which is what "damped" means.
        var apexes = new List<double>();
        double before = 0, at = AnimationExpressionLibrary.BounceOffset(1 / 4_800.0, seconds, height, .55);
        for (int sample = 2; sample <= 7_200; sample++)
        {
            double after = AnimationExpressionLibrary.BounceOffset(sample / 4_800.0, seconds, height, .55);
            if (at < before && at <= after) apexes.Add(height - at);
            before = at;
            at = after;
        }
        Assert.True(apexes.Count >= 3, $"the drop only rebounded {apexes.Count} times");
        for (int index = 1; index < apexes.Count; index++)
            Assert.True(apexes[index] < apexes[index - 1], $"rebound {index} rose instead of decaying");

        // Zero elasticity is a straight drop: monotone, and it still lands exactly.
        double last = 0;
        for (int sample = 0; sample <= 240; sample++)
        {
            double offset = AnimationExpressionLibrary.BounceOffset(sample / 240.0, 1, height, 0);
            Assert.True(offset >= last - 1e-12, "a straight drop rose again");
            last = offset;
        }
        Assert.Equal(height, last);
    }

    [Fact]
    public void PendulumStartsAtItsAngleAndComesToRestOnTheLastFrame()
    {
        const double seconds = 72 / 24.0;
        Assert.Equal(18, AnimationExpressionLibrary.PendulumAngle(0, seconds, 18, 1.2, 1.5));
        Assert.Equal(0, AnimationExpressionLibrary.PendulumAngle(seconds, seconds, 18, 1.2, 1.5));
        Assert.Equal(0, AnimationExpressionLibrary.PendulumAngle(seconds + 1, seconds, 18, 1.2, 1.5));
        Assert.Equal(18, AnimationExpressionLibrary.PendulumAngle(-1, seconds, 18, 1.2, 1.5));
        Assert.Equal(0, AnimationExpressionLibrary.PendulumAngle(0, 0, 18, 1.2, 1.5));

        double largest = 0;
        for (int sample = 0; sample <= 1_440; sample++)
        {
            double angle = AnimationExpressionLibrary.PendulumAngle(sample / 480.0, seconds, 18, 1.2, 1.5);
            Assert.InRange(angle, -18, 18);
            largest = Math.Max(largest, Math.Abs(angle));
        }
        Assert.True(largest > 10, $"the pendulum only reached {largest:0.###}°");

        // Damping makes each pass to the same side smaller than the last.
        double first = Math.Abs(AnimationExpressionLibrary.PendulumAngle(20 / 24.0, seconds, 18, 1.2, 1.5));
        double second = Math.Abs(AnimationExpressionLibrary.PendulumAngle(40 / 24.0, seconds, 18, 1.2, 1.5));
        double third = Math.Abs(AnimationExpressionLibrary.PendulumAngle(60 / 24.0, seconds, 18, 1.2, 1.5));
        Assert.True(first > second && second > third, $"the swing did not decay: {first:0.###}, {second:0.###}, {third:0.###}");
        Assert.True(third > 1e-6, "the swing died too early");
    }

    [Fact]
    public void BpmPulsePeaksOnEveryBeatAndDecaysBetweenThem()
    {
        // At 120 BPM and 24 fps a beat is exactly every 12 frames.
        for (int beat = 0; beat <= 9; beat++)
            Assert.Equal(.08, AnimationExpressionLibrary.BpmPulse(beat * 12 / 24.0, 120, .08), 12);
        Assert.Equal(0, AnimationExpressionLibrary.BpmPulse(-1, 120, .08));
        Assert.Equal(0, AnimationExpressionLibrary.BpmPulse(double.NaN, 120, .08));

        double previous = .08, largestPunch = 0;
        for (int frame = 0; frame <= 480; frame++)
        {
            double pulse = AnimationExpressionLibrary.BpmPulse(frame / 24.0, 120, .08);
            Assert.InRange(pulse, 0, .08);
            largestPunch = Math.Max(largestPunch, pulse);
            if (frame % 12 == 0) Assert.Equal(.08, pulse, 12);
            else Assert.True(pulse < previous + 1e-12, $"the pulse rose inside a beat on frame {frame}");
            previous = pulse;
        }
        Assert.Equal(.08, largestPunch, 12);

        // Half a second past the first beat a 120 BPM clip is already on its second beat while a
        // 60 BPM one is still crawling down from its first.
        Assert.Equal(.08, AnimationExpressionLibrary.BpmPulse(.5, 120, .08), 12);
        Assert.True(AnimationExpressionLibrary.BpmPulse(.25, 60, .08) > AnimationExpressionLibrary.BpmPulse(.25, 120, .08));
    }

    // ---- wiggle bake ----

    [Fact]
    public void WiggleBakesOneKeyPerFrameOnTopOfTheAuthoredMotion()
    {
        var document = Stage(out var layerId);
        Assert.True(document.SetAnimationSettings(120, Fps, true));
        Assert.True(document.SetAnimationKeys(layerId, 0, new Dictionary<AnimationProperty, double> { [AnimationProperty.PositionX] = 100 }, "linear"));
        Assert.True(document.SetAnimationKeys(layerId, 60, new Dictionary<AnimationProperty, double> { [AnimationProperty.PositionX] = 400 }, "linear"));

        Assert.True(AnimationExpressionLibrary.ApplyWiggle(document, layerId, AnimationProperty.PositionX,
            startFrame: 10, endFrame: 34, frequencyHz: 2.5, amplitude: 8, seed: 7));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        var track = Track(document, layerId);
        var keys = track.PositionX;
        // The two authored keys stay, then one brace on the frame before the window and one key per
        // wiggled frame.
        Assert.Equal(28, keys.Count);
        Assert.Equal(0, keys[0].Frame);
        Assert.Equal(9, keys[1].Frame);
        Assert.Equal(145, keys[1].Value, 12);
        Assert.Equal(10, keys[2].Frame);
        Assert.Equal(34, keys[^2].Frame);
        Assert.Equal(60, keys[^1].Frame);
        Assert.All(keys, key => Assert.Equal("linear", key.Interpolation));

        // Each baked key is the authored linear ramp plus a wobble inside the requested amplitude.
        double largestOffset = 0;
        for (int frame = 10; frame <= 34; frame++)
        {
            double authored = 100 + 5.0 * frame;
            double offset = KeyAt(track, AnimationProperty.PositionX, frame) - authored;
            Assert.InRange(offset, -8, 8);
            largestOffset = Math.Max(largestOffset, Math.Abs(offset));
        }
        Assert.True(largestOffset > 1, $"the wiggle barely moved: {largestOffset:0.###} px");
        // Authored keys outside the window keep their exact values.
        Assert.Equal(100, KeyAt(track, AnimationProperty.PositionX, 0));
        Assert.Equal(400, KeyAt(track, AnimationProperty.PositionX, 60));
    }

    [Fact]
    public void SameSeedReproducesTheSameWobbleAndAnotherSeedDoesNot()
    {
        var first = Stage(out var firstLayer);
        var second = Stage(out var secondLayer);
        var third = Stage(out var thirdLayer);
        Assert.True(first.SetAnimationSettings(60, Fps, true));
        Assert.True(second.SetAnimationSettings(60, Fps, true));
        Assert.True(third.SetAnimationSettings(60, Fps, true));

        Assert.True(AnimationExpressionLibrary.ApplyWiggle(first, firstLayer, AnimationProperty.PositionY, 6, 54, 2, 12, seed: 2024));
        Assert.True(AnimationExpressionLibrary.ApplyWiggle(second, secondLayer, AnimationProperty.PositionY, 6, 54, 2, 12, seed: 2024));
        Assert.True(AnimationExpressionLibrary.ApplyWiggle(third, thirdLayer, AnimationProperty.PositionY, 6, 54, 2, 12, seed: 2025));

        string fingerprint = Fingerprint(Track(first, firstLayer).PositionY);
        Assert.Equal(fingerprint, Fingerprint(Track(second, secondLayer).PositionY));
        Assert.NotEqual(fingerprint, Fingerprint(Track(third, thirdLayer).PositionY));
        ProjectValidator.Validate(first.Snapshot.Manifest);
    }

    [Fact]
    public void WiggleKeepsScaleAndOpacityInsideTheirLegalRanges()
    {
        var document = Stage(out var layerId);
        Assert.True(document.SetAnimationSettings(120, Fps, true));
        // Sit the authored scale on its ceiling: a positive wobble has to saturate instead of writing
        // a key the timeline cannot hold.
        Assert.True(document.SetAnimationKeys(layerId, 0, new Dictionary<AnimationProperty, double> { [AnimationProperty.ScaleX] = 1_000 }, "linear"));
        Assert.True(document.SetAnimationKeys(layerId, 60, new Dictionary<AnimationProperty, double> { [AnimationProperty.ScaleX] = 1_000 }, "linear"));

        Assert.True(AnimationExpressionLibrary.ApplyWiggle(document, layerId, AnimationProperty.ScaleX, 4, 52, 3, 10));
        Assert.True(AnimationExpressionLibrary.ApplyWiggle(document, layerId, AnimationProperty.ScaleY, 4, 52, 3, 10));
        Assert.True(AnimationExpressionLibrary.ApplyWiggle(document, layerId, AnimationProperty.Opacity, 4, 52, 3, 1));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        var track = Track(document, layerId);
        Assert.All(track.ScaleX, key => Assert.InRange(key.Value, .001, 1_000));
        Assert.All(track.ScaleY, key => Assert.InRange(key.Value, .001, 1_000));
        Assert.All(track.Opacity, key => Assert.InRange(key.Value, 0, 1));
        // The clamp is real, not vacuous: the authored scale is at the ceiling and the opacity at
        // full, so both saturate somewhere in the window.
        Assert.Contains(track.ScaleX.Where(key => key.Frame is >= 4 and <= 52), key => key.Value >= 999.999);
        Assert.Contains(track.Opacity, key => key.Value < 1);
    }

    // ---- loopOut bake ----

    [Fact]
    public void LoopOutCyclesTheAuthoredKeysToTheEndFrame()
    {
        var document = Stage(out var layerId);
        Assert.True(document.SetAnimationSettings(120, Fps, true));
        Assert.True(document.SetAnimationKeys(layerId, 0, new Dictionary<AnimationProperty, double> { [AnimationProperty.PositionY] = 0 }, "linear"));
        Assert.True(document.SetAnimationKeys(layerId, 6, new Dictionary<AnimationProperty, double> { [AnimationProperty.PositionY] = 100 }, "linear"));
        Assert.True(document.SetAnimationKeys(layerId, 12, new Dictionary<AnimationProperty, double> { [AnimationProperty.PositionY] = 0 }, "linear"));

        Assert.True(AnimationExpressionLibrary.ApplyLoopOut(document, layerId, AnimationProperty.PositionY, endFrame: 60));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        var track = Track(document, layerId);
        var keys = track.PositionY;
        Assert.Equal(51, keys.Count);
        Assert.Equal(60, keys[^1].Frame);
        // The authored segment is untouched.
        Assert.Equal(0, KeyAt(track, AnimationProperty.PositionY, 0));
        Assert.Equal(100, KeyAt(track, AnimationProperty.PositionY, 6));
        Assert.Equal(0, KeyAt(track, AnimationProperty.PositionY, 12));

        // Every frame after the segment repeats the segment: frame 12 + k shows what frame k showed.
        for (int frame = 13; frame <= 60; frame++)
            Assert.Equal(AnimationEvaluator.Sample(keys, (frame - 0) % 12, double.NaN),
                AnimationEvaluator.Sample(keys, frame, double.NaN), 12);
    }

    [Fact]
    public void LoopOutPingPongMirrorsItsAuthoredKeys()
    {
        var document = Stage(out var layerId);
        Assert.True(document.SetAnimationSettings(120, Fps, true));
        Assert.True(document.SetAnimationKeys(layerId, 0, new Dictionary<AnimationProperty, double> { [AnimationProperty.Rotation] = 0 }, "linear"));
        Assert.True(document.SetAnimationKeys(layerId, 12, new Dictionary<AnimationProperty, double> { [AnimationProperty.Rotation] = 120 }, "linear"));

        Assert.True(AnimationExpressionLibrary.ApplyLoopOut(document, layerId, AnimationProperty.Rotation,
            endFrame: 60, pingPong: true));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        var track = Track(document, layerId);
        Assert.Equal(50, track.Rotation.Count);
        Assert.Equal(120, KeyAt(track, AnimationProperty.Rotation, 12));

        // Symmetry: the frame k after the last authored key is exactly the frame k before it, for
        // every k the segment can mirror.
        for (int step = 1; step <= 11; step++)
            Assert.Equal(AnimationEvaluator.Sample(track.Rotation, 12 - step, double.NaN),
                KeyAt(track, AnimationProperty.Rotation, 12 + step), 12);

        // The mirrored pass turns around exactly on the authored segment's bounds.
        Assert.Equal(0, KeyAt(track, AnimationProperty.Rotation, 24));
        Assert.Equal(120, KeyAt(track, AnimationProperty.Rotation, 36));
        Assert.Equal(0, KeyAt(track, AnimationProperty.Rotation, 48));
        // The loop never overshoots the authored range.
        Assert.All(track.Rotation, key => Assert.InRange(key.Value, 0, 120));
    }

    // ---- bounce bake ----

    [Fact]
    public void BounceDropFallsFromTheAuthoredPoseAndLandsOnTheLastFrame()
    {
        var document = Stage(out var layerId);
        Assert.True(document.SetAnimationSettings(120, Fps, true));
        Assert.True(AnimationExpressionLibrary.ApplyBounceDrop(document, layerId,
            startFrame: 4, durationFrames: 36, dropHeightPx: 220, elasticity: .55));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        var track = Track(document, layerId);
        var keys = track.PositionY;
        Assert.Equal(37, keys.Count);
        Assert.Equal(4, keys[0].Frame);
        Assert.Equal(StageY, keys[0].Value, 12);
        Assert.Equal(40, keys[^1].Frame);
        Assert.Equal(StageY + 220, keys[^1].Value, 12);
        Assert.All(keys, key => Assert.InRange(key.Value, StageY, StageY + 220));

        // Every key is the authored pose plus the pure drop field, so the curve is exactly real gravity.
        for (int frame = 4; frame <= 40; frame++)
            Assert.Equal(StageY + AnimationExpressionLibrary.BounceOffset((frame - 4) / (double)Fps, 36 / (double)Fps, 220, .55),
                KeyAt(track, AnimationProperty.PositionY, frame), 12);

        // The frames before the drop keep the authored pose, and the layer stays landed afterwards.
        Assert.Equal(StageY, AnimationEvaluator.Sample(keys, 0, -1));
        Assert.Equal(StageY + 220, AnimationEvaluator.Sample(keys, 80, -1));
    }

    [Fact]
    public void BounceDropIsAStraightFallWithoutElasticity()
    {
        var document = Stage(out var layerId);
        Assert.True(document.SetAnimationSettings(60, Fps, true));
        Assert.True(AnimationExpressionLibrary.ApplyBounceDrop(document, layerId, startFrame: 0,
            durationFrames: 24, dropHeightPx: 120, elasticity: 0));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        var keys = Track(document, layerId).PositionY;
        double previous = StageY;
        foreach (var key in keys)
        {
            Assert.True(key.Value >= previous - 1e-9, $"the straight drop rose again on frame {key.Frame}");
            previous = key.Value;
        }
        Assert.Equal(StageY + 120, keys[^1].Value, 12);
    }

    // ---- pendulum bake ----

    [Fact]
    public void PendulumSwingStartsAtItsAngleAndRestsOnTheAuthoredPose()
    {
        var document = Stage(out var layerId);
        Assert.True(document.SetAnimationSettings(120, Fps, true));
        Assert.True(AnimationExpressionLibrary.ApplyPendulumSwing(document, layerId,
            startFrame: 10, endFrame: 82, initialAngleDeg: 18, frequencyHz: 1.2, damping: 1.5));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        var track = Track(document, layerId);
        var keys = track.Rotation;
        Assert.Equal(74, keys.Count);
        // The brace on the frame before the window holds the authored pose, so the shot does not tilt
        // before the swing starts.
        Assert.Equal(9, keys[0].Frame);
        Assert.Equal(0, keys[0].Value);
        Assert.Equal(18, keys[1].Value);

        for (int frame = 10; frame <= 82; frame++)
            Assert.Equal(AnimationExpressionLibrary.PendulumAngle((frame - 10) / (double)Fps, 72 / (double)Fps, 18, 1.2, 1.5),
                KeyAt(track, AnimationProperty.Rotation, frame), 12);

        // Both ends are exact: released at the angle, at rest on the last frame.
        Assert.Equal(18, KeyAt(track, AnimationProperty.Rotation, 10));
        Assert.Equal(0, KeyAt(track, AnimationProperty.Rotation, 82));
        Assert.All(keys, key => Assert.InRange(key.Value, -18, 18));
        // The swing crosses the authored pose and decays on both sides.
        Assert.Contains(keys, key => key.Value < -8);
        Assert.True(KeyAt(track, AnimationProperty.Rotation, 40) > KeyAt(track, AnimationProperty.Rotation, 20));
    }

    // ---- BPM pulse bake ----

    [Fact]
    public void BpmPulseLandsOnEveryBeatAndScalesTheAuthoredSize()
    {
        var document = Stage(out var layerId);
        Assert.True(document.SetAnimationSettings(120, Fps, true));
        Assert.True(document.SetAnimationKeys(layerId, 0, new Dictionary<AnimationProperty, double>
        {
            [AnimationProperty.ScaleX] = 1.5, [AnimationProperty.ScaleY] = 2,
        }, "linear"));

        Assert.True(AnimationExpressionLibrary.ApplyBpmPulse(document, layerId, startFrame: 0, endFrame: 47,
            bpm: 120, pulseScale: .08));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        var track = Track(document, layerId);
        Assert.Equal(48, track.ScaleX.Count);
        Assert.Equal(48, track.ScaleY.Count);
        // The punch multiplies the authored scale: 120 BPM at 24 fps is a beat every 12 frames.
        for (int beat = 0; beat <= 36; beat += 12)
        {
            Assert.Equal(1.5 * 1.08, KeyAt(track, AnimationProperty.ScaleX, beat), 12);
            Assert.Equal(2 * 1.08, KeyAt(track, AnimationProperty.ScaleY, beat), 12);
        }
        // Both axes stay in lockstep, and the punch decays before the next beat.
        for (int frame = 0; frame <= 47; frame++)
            Assert.Equal(KeyAt(track, AnimationProperty.ScaleX, frame) / 1.5,
                KeyAt(track, AnimationProperty.ScaleY, frame) / 2, 12);
        for (int beat = 0; beat <= 24; beat += 12)
        {
            Assert.True(KeyAt(track, AnimationProperty.ScaleX, beat + 1) < KeyAt(track, AnimationProperty.ScaleX, beat));
            Assert.True(KeyAt(track, AnimationProperty.ScaleX, beat + 11) < 1.5 * 1.001);
        }
        Assert.Equal(1.5 * (1 + .08 * Math.Exp(-6 * 11 / 12.0)), KeyAt(track, AnimationProperty.ScaleX, 47), 12);
        Assert.All(track.ScaleX, key => Assert.InRange(key.Value, 1.5, 1.5 * 1.08));
    }

    // ---- history ----

    [Fact]
    public void EveryExpressionIsExactlyOneUndoStep()
    {
        AssertExpression("wiggle", static (_, _) => { },
            static (document, layer) => AnimationExpressionLibrary.ApplyWiggle(document, layer, AnimationProperty.PositionX, 4, 40, 3, 6));
        AssertExpression("loopOut", static (document, layer) =>
        {
            document.SetAnimationSettings(120, Fps, true);
            document.SetAnimationKeys(layer, 0, new Dictionary<AnimationProperty, double> { [AnimationProperty.PositionY] = 0 }, "linear");
            document.SetAnimationKeys(layer, 12, new Dictionary<AnimationProperty, double> { [AnimationProperty.PositionY] = 120 }, "linear");
        }, static (document, layer) => AnimationExpressionLibrary.ApplyLoopOut(document, layer, AnimationProperty.PositionY, 48));
        AssertExpression("bounce", static (_, _) => { },
            static (document, layer) => AnimationExpressionLibrary.ApplyBounceDrop(document, layer, 6, 24));
        AssertExpression("pendulum", static (_, _) => { },
            static (document, layer) => AnimationExpressionLibrary.ApplyPendulumSwing(document, layer, 4, 52));
        AssertExpression("pulse", static (_, _) => { },
            static (document, layer) => AnimationExpressionLibrary.ApplyBpmPulse(document, layer, 0, 47));
    }

    private static void AssertExpression(string name, Action<EditorDocument, Guid> prepare, Func<EditorDocument, Guid, bool> apply)
    {
        var document = Stage(out var layerId);
        prepare(document, layerId);
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);
        Guid history = document.CurrentHistoryId;

        Assert.True(apply(document, layerId), $"the {name} expression should apply");
        Assert.NotEqual(history, document.CurrentHistoryId);
        Assert.NotEqual(before, ManifestJson.Serialize(document.Snapshot.Manifest));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        Assert.True(document.Undo(), $"the {name} expression should undo");
        Assert.Equal(history, document.CurrentHistoryId);
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
    }

    [Fact]
    public void AWindowPastTheTimelineEndGrowsTheTimelineInsteadOfClippingTheBake()
    {
        var document = Stage(out var layerId);
        Assert.True(document.SetAnimationSettings(60, Fps, true));

        Assert.True(AnimationExpressionLibrary.ApplyPendulumSwing(document, layerId, 10, 90));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        var timeline = document.Snapshot.Manifest.Timeline!;
        Assert.Equal(91, timeline.DurationFrames);
        var track = Track(document, layerId);
        Assert.Equal(90, track.Rotation[^1].Frame);
        // The new track spans the whole timeline, so the layer's visibility does not change.
        Assert.Equal(0, track.InFrame);
        Assert.Equal(91, track.OutFrame);
    }

    // ---- refusals ----

    [Fact]
    public void MalformedRequestsAreRefusedWithoutTouchingTheDocument()
    {
        var document = Stage(out var layerId);
        Assert.True(document.SetAnimationSettings(120, Fps, true));
        Assert.True(document.SetAnimationKeys(layerId, 0, new Dictionary<AnimationProperty, double> { [AnimationProperty.PositionY] = 0 }, "linear"));
        Assert.True(document.SetAnimationKeys(layerId, 12, new Dictionary<AnimationProperty, double> { [AnimationProperty.PositionY] = 120 }, "linear"));
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);
        Guid history = document.CurrentHistoryId;

        Assert.Throws<ArgumentNullException>(() => AnimationExpressionLibrary.ApplyWiggle(null!, layerId, AnimationProperty.PositionX, 0, 24, 2, 8));
        Assert.Throws<ArgumentNullException>(() => AnimationExpressionLibrary.ApplyLoopOut(null!, layerId, AnimationProperty.PositionY, 48));
        Assert.Throws<ArgumentNullException>(() => AnimationExpressionLibrary.ApplyBounceDrop(null!, layerId, 0));
        Assert.Throws<ArgumentNullException>(() => AnimationExpressionLibrary.ApplyPendulumSwing(null!, layerId, 0, 24));
        Assert.Throws<ArgumentNullException>(() => AnimationExpressionLibrary.ApplyBpmPulse(null!, layerId, 0, 24));

        // The layer has to exist, and an undefined property is never a bake.
        Assert.False(AnimationExpressionLibrary.ApplyWiggle(document, Guid.Empty, AnimationProperty.PositionX, 0, 24, 2, 8));
        Assert.False(AnimationExpressionLibrary.ApplyWiggle(document, Guid.NewGuid(), AnimationProperty.PositionX, 0, 24, 2, 8));
        Assert.False(AnimationExpressionLibrary.ApplyWiggle(document, layerId, (AnimationProperty)99, 0, 24, 2, 8));
        Assert.False(AnimationExpressionLibrary.ApplyLoopOut(document, Guid.NewGuid(), AnimationProperty.PositionY, 48));
        Assert.False(AnimationExpressionLibrary.ApplyBounceDrop(document, Guid.NewGuid(), 0));
        Assert.False(AnimationExpressionLibrary.ApplyPendulumSwing(document, Guid.NewGuid(), 0, 24));
        Assert.False(AnimationExpressionLibrary.ApplyBpmPulse(document, Guid.NewGuid(), 0, 24));

        // The window has to exist, and to fit the engine's ceilings.
        Assert.False(AnimationExpressionLibrary.ApplyWiggle(document, layerId, AnimationProperty.PositionX, 24, 24, 2, 8));
        Assert.False(AnimationExpressionLibrary.ApplyWiggle(document, layerId, AnimationProperty.PositionX, 24, 20, 2, 8));
        Assert.False(AnimationExpressionLibrary.ApplyWiggle(document, layerId, AnimationProperty.PositionX, -1, 20, 2, 8));
        Assert.False(AnimationExpressionLibrary.ApplyWiggle(document, layerId, AnimationProperty.PositionX, 0,
            AnimationExpressionLibrary.MaxExpressionFrames, 2, 8));
        Assert.False(AnimationExpressionLibrary.ApplyPendulumSwing(document, layerId, 10, 10));
        Assert.False(AnimationExpressionLibrary.ApplyBpmPulse(document, layerId, 10, 10));

        // Every parameter is checked, and NaN or an infinity is never a bake.
        Assert.False(AnimationExpressionLibrary.ApplyWiggle(document, layerId, AnimationProperty.PositionX, 0, 24, frequencyHz: 0, amplitude: 8));
        Assert.False(AnimationExpressionLibrary.ApplyWiggle(document, layerId, AnimationProperty.PositionX, 0, 24, frequencyHz: double.NaN, amplitude: 8));
        Assert.False(AnimationExpressionLibrary.ApplyWiggle(document, layerId, AnimationProperty.PositionX, 0, 24, frequencyHz: 61, amplitude: 8));
        Assert.False(AnimationExpressionLibrary.ApplyWiggle(document, layerId, AnimationProperty.PositionX, 0, 24, 2, amplitude: 0));
        Assert.False(AnimationExpressionLibrary.ApplyWiggle(document, layerId, AnimationProperty.PositionX, 0, 24, 2, amplitude: -1));
        Assert.False(AnimationExpressionLibrary.ApplyWiggle(document, layerId, AnimationProperty.PositionX, 0, 24, 2, amplitude: double.NaN));
        Assert.False(AnimationExpressionLibrary.ApplyWiggle(document, layerId, AnimationProperty.Opacity, 0, 24, 2, amplitude: 2));

        // loopOut needs authored motion to repeat, and somewhere to repeat it to.
        Assert.False(AnimationExpressionLibrary.ApplyLoopOut(document, layerId, AnimationProperty.PositionX, 48));
        Assert.False(AnimationExpressionLibrary.ApplyLoopOut(document, layerId, AnimationProperty.PositionY, 12));
        Assert.False(AnimationExpressionLibrary.ApplyLoopOut(document, layerId, AnimationProperty.PositionY, 10));
        Assert.False(AnimationExpressionLibrary.ApplyLoopOut(document, layerId, AnimationProperty.PositionY,
            12 + AnimationExpressionLibrary.MaxExpressionFrames + 1));
        Assert.False(AnimationExpressionLibrary.ApplyLoopOut(document, layerId, AnimationProperty.PositionY,
            ProjectTimeline.MaxFrames));

        Assert.False(AnimationExpressionLibrary.ApplyBounceDrop(document, layerId, -1));
        Assert.False(AnimationExpressionLibrary.ApplyBounceDrop(document, layerId, 0, durationFrames: 1));
        Assert.False(AnimationExpressionLibrary.ApplyBounceDrop(document, layerId, 0,
            durationFrames: AnimationExpressionLibrary.MaxBounceDurationFrames + 1));
        Assert.False(AnimationExpressionLibrary.ApplyBounceDrop(document, layerId, 0, dropHeightPx: 0));
        Assert.False(AnimationExpressionLibrary.ApplyBounceDrop(document, layerId, 0, dropHeightPx: double.NaN));
        Assert.False(AnimationExpressionLibrary.ApplyBounceDrop(document, layerId, 0,
            dropHeightPx: AnimationExpressionLibrary.MaxDropHeightPx + 1));
        Assert.False(AnimationExpressionLibrary.ApplyBounceDrop(document, layerId, 0, elasticity: -.1));
        Assert.False(AnimationExpressionLibrary.ApplyBounceDrop(document, layerId, 0, elasticity: double.NaN));
        Assert.False(AnimationExpressionLibrary.ApplyBounceDrop(document, layerId, 0,
            elasticity: AnimationExpressionLibrary.MaxElasticity + .01));

        Assert.False(AnimationExpressionLibrary.ApplyPendulumSwing(document, layerId, 0, 24, initialAngleDeg: 0));
        Assert.False(AnimationExpressionLibrary.ApplyPendulumSwing(document, layerId, 0, 24, initialAngleDeg: double.NaN));
        Assert.False(AnimationExpressionLibrary.ApplyPendulumSwing(document, layerId, 0, 24,
            initialAngleDeg: AnimationExpressionLibrary.MaxInitialAngleDeg + 1));
        Assert.False(AnimationExpressionLibrary.ApplyPendulumSwing(document, layerId, 0, 24, frequencyHz: 0));
        Assert.False(AnimationExpressionLibrary.ApplyPendulumSwing(document, layerId, 0, 24, frequencyHz: double.NaN));
        Assert.False(AnimationExpressionLibrary.ApplyPendulumSwing(document, layerId, 0, 24, frequencyHz: 61));
        Assert.False(AnimationExpressionLibrary.ApplyPendulumSwing(document, layerId, 0, 24, damping: -1));
        Assert.False(AnimationExpressionLibrary.ApplyPendulumSwing(document, layerId, 0, 24, damping: double.NaN));
        Assert.False(AnimationExpressionLibrary.ApplyPendulumSwing(document, layerId, 0, 24,
            damping: AnimationExpressionLibrary.MaxDamping + 1));

        Assert.False(AnimationExpressionLibrary.ApplyBpmPulse(document, layerId, 0, 24, bpm: 0));
        Assert.False(AnimationExpressionLibrary.ApplyBpmPulse(document, layerId, 0, 24, bpm: double.NaN));
        Assert.False(AnimationExpressionLibrary.ApplyBpmPulse(document, layerId, 0, 24,
            bpm: AnimationExpressionLibrary.MaxBpm + 1));
        Assert.False(AnimationExpressionLibrary.ApplyBpmPulse(document, layerId, 0, 24, pulseScale: 0));
        Assert.False(AnimationExpressionLibrary.ApplyBpmPulse(document, layerId, 0, 24, pulseScale: double.NaN));
        Assert.False(AnimationExpressionLibrary.ApplyBpmPulse(document, layerId, 0, 24,
            pulseScale: AnimationExpressionLibrary.MaxPulseScale + .01));

        // Nothing above published a history step or changed a byte.
        Assert.Equal(history, document.CurrentHistoryId);
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));

        // The same calls succeed once the parameters are in range.
        Assert.True(AnimationExpressionLibrary.ApplyBpmPulse(document, layerId, 0, 24,
            bpm: AnimationExpressionLibrary.MaxBpm, pulseScale: AnimationExpressionLibrary.MaxPulseScale));
        ProjectValidator.Validate(document.Snapshot.Manifest);
    }

    [Fact]
    public void LockedFoldersAndAdjustmentLayersAreRefused()
    {
        var locked = Stage(out var lockedId);
        Assert.True(locked.SetLayerLocks(lockedId, LayerLocks.Position));
        string lockedBefore = ManifestJson.Serialize(locked.Snapshot.Manifest);
        Assert.False(AnimationExpressionLibrary.ApplyWiggle(locked, lockedId, AnimationProperty.PositionX, 0, 24, 2, 8));
        Assert.False(AnimationExpressionLibrary.ApplyBounceDrop(locked, lockedId, 0));
        Assert.False(AnimationExpressionLibrary.ApplyPendulumSwing(locked, lockedId, 0, 24));
        Assert.False(AnimationExpressionLibrary.ApplyBpmPulse(locked, lockedId, 0, 24));
        Assert.Equal(lockedBefore, ManifestJson.Serialize(locked.Snapshot.Manifest));

        // A folder has no placement of its own, so it cannot scale, bounce, swing or wobble a transform.
        var grouped = Stage(out var groupedId);
        var folder = grouped.GroupLayers(groupedId);
        Assert.NotNull(folder);
        string groupedBefore = ManifestJson.Serialize(grouped.Snapshot.Manifest);
        Assert.False(AnimationExpressionLibrary.ApplyWiggle(grouped, folder!.Id, AnimationProperty.ScaleX, 0, 24, 2, .1));
        Assert.False(AnimationExpressionLibrary.ApplyBounceDrop(grouped, folder.Id, 0));
        Assert.False(AnimationExpressionLibrary.ApplyPendulumSwing(grouped, folder.Id, 0, 24));
        Assert.False(AnimationExpressionLibrary.ApplyBpmPulse(grouped, folder.Id, 0, 24));
        Assert.Equal(groupedBefore, ManifestJson.Serialize(grouped.Snapshot.Manifest));

        // A non-creative adjustment has no effect amount to wobble.
        var adjusted = Stage(out _);
        var blur = adjusted.AddAdjustment(AdjustmentKind.GaussianBlur);
        string adjustedBefore = ManifestJson.Serialize(adjusted.Snapshot.Manifest);
        Assert.False(AnimationExpressionLibrary.ApplyWiggle(adjusted, blur.Id, AnimationProperty.EffectAmount, 0, 24, 2, 1));
        Assert.Equal(adjustedBefore, ManifestJson.Serialize(adjusted.Snapshot.Manifest));

        // A creative adjustment does: a Bloom wobble stays inside Bloom's own 0-5 range.
        var creative = Stage(out _);
        var bloom = creative.AddAdjustment(AdjustmentKind.Bloom);
        Assert.True(AnimationExpressionLibrary.ApplyWiggle(creative, bloom.Id, AnimationProperty.EffectAmount, 0, 48, 3, 1));
        ProjectValidator.Validate(creative.Snapshot.Manifest);
        Assert.All(Track(creative, bloom.Id).EffectAmount, key => Assert.InRange(key.Value, 0, 5));
    }

    [Fact]
    public void LoopOutNeedsAuthoredMotionToRepeat()
    {
        var document = Stage(out var layerId);
        Assert.True(document.SetAnimationSettings(60, Fps, true));
        Assert.False(AnimationExpressionLibrary.ApplyLoopOut(document, layerId, AnimationProperty.PositionY, 40));

        Assert.True(document.SetAnimationKeys(layerId, 0, new Dictionary<AnimationProperty, double> { [AnimationProperty.PositionY] = 100 }, "linear"));
        Assert.False(AnimationExpressionLibrary.ApplyLoopOut(document, layerId, AnimationProperty.PositionY, 40));

        // A second authored key on the property gives loopOut the segment it repeats.
        Assert.True(document.SetAnimationKeys(layerId, 12, new Dictionary<AnimationProperty, double> { [AnimationProperty.PositionY] = 200 }, "linear"));
        Assert.True(AnimationExpressionLibrary.ApplyLoopOut(document, layerId, AnimationProperty.PositionY, 40));
        ProjectValidator.Validate(document.Snapshot.Manifest);
        // Two authored keys plus one baked key on every frame from 13 through 40.
        Assert.Equal(30, Track(document, layerId).PositionY.Count);
    }

    // ---- names ----

    [Fact]
    public void PropertyNamesRoundTrip()
    {
        foreach (var property in Enum.GetValues<AnimationProperty>())
        {
            Assert.True(AnimationExpressionLibrary.TryParseProperty(AnimationExpressionLibrary.Name(property), out var byName));
            Assert.Equal(property, byName);
            Assert.True(AnimationExpressionLibrary.TryParseProperty(property.ToString(), out var byMember));
            Assert.Equal(property, byMember);
        }
        Assert.True(AnimationExpressionLibrary.TryParseProperty("position_x", out var snake));
        Assert.Equal(AnimationProperty.PositionX, snake);
        Assert.True(AnimationExpressionLibrary.TryParseProperty("effect amount", out var spaced));
        Assert.Equal(AnimationProperty.EffectAmount, spaced);
        Assert.False(AnimationExpressionLibrary.TryParseProperty("wiggle", out _));
        Assert.False(AnimationExpressionLibrary.TryParseProperty(null, out _));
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
        ?? throw new InvalidOperationException("The expression should have written a track.");

    /// <summary>The value one property holds on one frame of a baked track.</summary>
    private static double KeyAt(LayerAnimationTrack track, AnimationProperty property, int frame) =>
        track.Keys(property).Single(key => key.Frame == frame).Value;

    /// <summary>Every key of one property, formatted so two runs can be compared exactly.</summary>
    private static string Fingerprint(IEnumerable<AnimationKeyframe> keys) =>
        string.Join(";", keys.Select(key => $"{key.Frame}:{key.Value:R}:{key.Interpolation}"));
}
