using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// The AE speed-graph engine: the six curves checked as pure math (exact endpoints, monotonicity of
/// the continuous shapes, the deliberate elastic overshoot and the hold grid in frames), then the
/// document edit itself — one key per destination frame of the authored window, authored poses kept,
/// single-key constants left alone, a locked layer and every malformed request refused without
/// touching the project, and one Undo restoring the exact starting manifest.
/// </summary>
public sealed class TimeRemapLibraryTests
{
    private const int Fps = 24;

    // ---- pure speed graph ----

    [Theory]
    [InlineData(TimeRemapCurve.EaseInOutExpo)]
    [InlineData(TimeRemapCurve.SpeedRampDip)]
    [InlineData(TimeRemapCurve.SpeedRampPeak)]
    [InlineData(TimeRemapCurve.Reverse)]
    [InlineData(TimeRemapCurve.StutterHold)]
    [InlineData(TimeRemapCurve.OvershootElastic)]
    public void EveryCurveKeepsExactEndpoints(TimeRemapCurve curve)
    {
        double start = curve == TimeRemapCurve.Reverse ? 1 : 0;
        double end = curve == TimeRemapCurve.Reverse ? 0 : 1;

        foreach (double intensity in new[] { 0.0, 0.05, 0.35, 0.8, 1.0 })
        {
            Assert.Equal(start, TimeRemapLibrary.EvaluateRemapTime(0, curve, intensity), 12);
            Assert.Equal(end, TimeRemapLibrary.EvaluateRemapTime(1, curve, intensity), 12);
        }

        // A window is passed in frames, so the hold grid must not move the endpoints either.
        foreach (int step in new[] { 1, 2, 3, 12 })
        {
            Assert.Equal(start, TimeRemapLibrary.EvaluateRemapTime(0, curve, 0.8, step, 120), 12);
            Assert.Equal(end, TimeRemapLibrary.EvaluateRemapTime(1, curve, 0.8, step, 120), 12);
        }
    }

    [Theory]
    [InlineData(TimeRemapCurve.EaseInOutExpo)]
    [InlineData(TimeRemapCurve.SpeedRampDip)]
    [InlineData(TimeRemapCurve.SpeedRampPeak)]
    [InlineData(TimeRemapCurve.StutterHold)]
    public void ContinuousCurvesNeverGoBackwards(TimeRemapCurve curve)
    {
        foreach (double intensity in new[] { 0.2, 0.8, 1.0 })
        {
            double previous = TimeRemapLibrary.EvaluateRemapTime(0, curve, intensity, 2, 240);
            for (int i = 1; i <= 2_000; i++)
            {
                double current = TimeRemapLibrary.EvaluateRemapTime(i / 2_000.0, curve, intensity, 2, 240);
                Assert.True(current >= previous - 1e-12,
                    $"{curve} at {i / 2_000.0:0.####} went backwards from {previous:0.############} to {current:0.############}");
                previous = current;
            }
        }
    }

    [Fact]
    public void ReverseIsStrictlyDescendingAndStillEndsOnTheFirstPose()
    {
        double previous = TimeRemapLibrary.EvaluateRemapTime(0, TimeRemapCurve.Reverse, 0.8);
        Assert.Equal(1, previous, 12);
        for (int i = 1; i <= 2_000; i++)
        {
            double current = TimeRemapLibrary.EvaluateRemapTime(i / 2_000.0, TimeRemapCurve.Reverse, 0.8);
            Assert.True(current <= previous + 1e-12, $"Reverse at {i / 2_000.0:0.####} went forwards");
            previous = current;
        }
        Assert.Equal(0, previous, 12);
    }

    [Fact]
    public void ZeroIntensityIsTheStraightLineForEveryContinuousCurve()
    {
        foreach (var curve in new[]
        {
            TimeRemapCurve.EaseInOutExpo, TimeRemapCurve.SpeedRampDip,
            TimeRemapCurve.SpeedRampPeak, TimeRemapCurve.OvershootElastic,
        })
        {
            for (int i = 0; i <= 400; i++)
            {
                double u = i / 400.0;
                Assert.Equal(u, TimeRemapLibrary.EvaluateRemapTime(u, curve, 0), 12);
            }
        }
    }

    [Fact]
    public void EachShapeBendsTheClockTheWayItsNamePromises()
    {
        // Halfway through the window every shape is on the identity, so the bend is measured off-center.
        Assert.True(TimeRemapLibrary.EvaluateRemapTime(0.25, TimeRemapCurve.EaseInOutExpo, 0.8) < 0.2,
            "an exponential ease in must creep out of the head");
        Assert.True(TimeRemapLibrary.EvaluateRemapTime(0.25, TimeRemapCurve.SpeedRampDip, 0.8) > 0.3,
            "a speed dip must run fast out of the head");
        Assert.True(TimeRemapLibrary.EvaluateRemapTime(0.25, TimeRemapCurve.SpeedRampPeak, 0.8) < 0.2,
            "a speed peak must be slow at the head");
        // The peak and the dip are mirrors of each other about the straight line.
        for (int i = 1; i < 100; i++)
        {
            double u = i / 100.0;
            double dip = TimeRemapLibrary.EvaluateRemapTime(u, TimeRemapCurve.SpeedRampDip, 0.8);
            double peak = TimeRemapLibrary.EvaluateRemapTime(u, TimeRemapCurve.SpeedRampPeak, 0.8);
            Assert.Equal(2 * u, dip + peak, 12);
        }
        // Stronger intensity is a harder bend, never a weaker one.
        Assert.True(TimeRemapLibrary.EvaluateRemapTime(0.25, TimeRemapCurve.SpeedRampDip, 1.0)
            > TimeRemapLibrary.EvaluateRemapTime(0.25, TimeRemapCurve.SpeedRampDip, 0.4));
    }

    [Fact]
    public void ElasticCurveSpringsPastTheTailThenSettlesExactlyOnIt()
    {
        double peak = 0;
        bool cameBack = false;
        double previous = TimeRemapLibrary.EvaluateRemapTime(0, TimeRemapCurve.OvershootElastic, 1.0);
        for (int i = 1; i <= 2_000; i++)
        {
            double current = TimeRemapLibrary.EvaluateRemapTime(i / 2_000.0, TimeRemapCurve.OvershootElastic, 1.0);
            peak = Math.Max(peak, current);
            if (current < previous - 1e-9) cameBack = true;
            previous = current;
        }
        Assert.True(peak > 1.05, $"the elastic clock should spring past the tail; it peaked at {peak:0.####}");
        Assert.True(cameBack, "the spring has to come back down onto the last pose");
        Assert.Equal(0, TimeRemapLibrary.EvaluateRemapTime(0, TimeRemapCurve.OvershootElastic, 1.0), 12);
        Assert.Equal(1, TimeRemapLibrary.EvaluateRemapTime(1, TimeRemapCurve.OvershootElastic, 1.0), 12);
    }

    [Fact]
    public void StutterHoldFreezesOneDrawingForEachHeldStep()
    {
        const int span = 24;
        foreach (int step in new[] { 1, 2, 3, 4, 12 })
        {
            for (int frame = 0; frame < span; frame++)
            {
                double held = TimeRemapLibrary.EvaluateRemapTime(frame / (double)span, TimeRemapCurve.StutterHold, 0.8, step, span);
                // The drawing that contains this frame: its first frame, floored, with the closing
                // drawing stretched onto the last authored frame so a stepped move still lands.
                int expected = frame - frame % step;
                if (expected + step >= span) expected = span;
                Assert.Equal(expected / (double)span, held, 9);

                // Every frame inside one drawing shows the same source time.
                if (frame % step != 0) continue;
                for (int inside = 1; inside < step && frame + inside < span; inside++)
                    Assert.Equal(held, TimeRemapLibrary.EvaluateRemapTime((frame + inside) / (double)span,
                        TimeRemapCurve.StutterHold, 0.8, step, span), 12);
            }
            // On twos the window carries twelve drawings; the tail drawing still ends on frame 24.
            Assert.Equal(1, TimeRemapLibrary.EvaluateRemapTime((span - 1) / (double)span, TimeRemapCurve.StutterHold, 0.8, step, span), 12);
        }

        // The cadence is a cadence, not a bend: intensity does not move a hold.
        Assert.Equal(TimeRemapLibrary.EvaluateRemapTime(7 / (double)span, TimeRemapCurve.StutterHold, 0.1, 3, span),
            TimeRemapLibrary.EvaluateRemapTime(7 / (double)span, TimeRemapCurve.StutterHold, 1.0, 3, span), 12);
    }

    [Fact]
    public void GarbageInputIsMappedInsteadOfThrown()
    {
        // A pure helper is asked to answer, never to throw: non-finite time, weight and an undefined
        // curve all fall back to a documented value.
        Assert.Equal(0, TimeRemapLibrary.EvaluateRemapTime(double.NaN, TimeRemapCurve.SpeedRampPeak, 0.8), 12);
        Assert.Equal(0, TimeRemapLibrary.EvaluateRemapTime(double.NegativeInfinity, TimeRemapCurve.SpeedRampDip, 0.8), 12);
        // A non-finite time is treated as the head of the window, whatever the sign, and the weight
        // still has to produce a usable number.
        Assert.Equal(0, TimeRemapLibrary.EvaluateRemapTime(double.PositiveInfinity, TimeRemapCurve.SpeedRampDip, double.NaN), 12);
        Assert.Equal(0.5, TimeRemapLibrary.EvaluateRemapTime(0.5, (TimeRemapCurve)99, 0.8), 12);
        // A non-finite weight falls back to the documented default instead of poisoning the clock.
        Assert.Equal(TimeRemapLibrary.EvaluateRemapTime(0.25, TimeRemapCurve.SpeedRampPeak, TimeRemapLibrary.DefaultIntensity),
            TimeRemapLibrary.EvaluateRemapTime(0.25, TimeRemapCurve.SpeedRampPeak, double.NaN), 12);
    }

    [Fact]
    public void CurveNamesRoundTripForToolCalls()
    {
        foreach (var curve in Enum.GetValues<TimeRemapCurve>())
        {
            string name = TimeRemapLibrary.Name(curve);
            Assert.True(TimeRemapLibrary.TryParseName(name, out var parsed) && parsed == curve, $"'{name}' must parse back");
            Assert.True(TimeRemapLibrary.TryParseName(name.ToUpperInvariant(), out var loud) && loud == curve);
            Assert.True(TimeRemapLibrary.TryParseName(curve.ToString(), out var member) && member == curve);
        }
        Assert.False(TimeRemapLibrary.TryParseName("", out _));
        Assert.False(TimeRemapLibrary.TryParseName(null, out _));
        Assert.False(TimeRemapLibrary.TryParseName("whipPan", out _));
    }

    // ---- document edits ----

    [Fact]
    public void ApplyResamplesTheAuthoredTrackAndKeepsBothEndpoints()
    {
        var scene = Scene(out var layerId);
        Assert.True(TimeRemapLibrary.ApplyTimeRemap(scene, layerId, TimeRemapCurve.SpeedRampPeak));

        var track = scene.Snapshot.Manifest.Timeline!.Tracks.Single(candidate => candidate.LayerId == layerId);
        // One sampled key per frame of the authored window, in order, so linear interpolation is exact.
        Assert.Equal(Enumerable.Range(0, 25), track.PositionX.Select(key => key.Frame));
        Assert.Equal(Enumerable.Range(0, 25), track.Opacity.Select(key => key.Frame));
        Assert.All(track.PositionX, key => Assert.Equal("linear", key.Interpolation));

        // Both endpoints keep their authored value exactly.
        Assert.Equal(100, AnimationEvaluator.Sample(track.PositionX, 0, -1), 9);
        Assert.Equal(340, AnimationEvaluator.Sample(track.PositionX, 24, -1), 9);
        Assert.Equal(0.2, AnimationEvaluator.Sample(track.Opacity, 0, -1), 9);
        Assert.Equal(1.0, AnimationEvaluator.Sample(track.Opacity, 24, -1), 9);

        // A speed peak creeps at the head and catches up before the tail: frame 6 is behind the pose
        // an untouched linear track would show (160 px) and frame 18 is ahead of it (280 px).
        double head = AnimationEvaluator.Sample(track.PositionX, 6, -1);
        double tail = AnimationEvaluator.Sample(track.PositionX, 18, -1);
        Assert.True(head < 150, $"the head should crawl; frame 6 showed {head:0.##} px");
        Assert.True(tail > 300, $"the middle should whip; frame 18 showed {tail:0.##} px");
        Assert.True(IsNonDecreasing(track.PositionX), "a monotone curve must never rewind an authored ramp");

        // A property with one authored key is a constant, so it is not rewritten at all.
        var rotation = Assert.Single(track.Rotation);
        Assert.Equal(7, rotation.Frame);
        Assert.Equal(5, rotation.Value, 9);

        ProjectValidator.Validate(scene.Snapshot.Manifest);
        Assert.Equal(layerId, scene.Snapshot.Manifest.ActiveLayerId!.Value);
    }

    [Fact]
    public void ReversePlaysTheAuthoredPosesBackwards()
    {
        var scene = Scene(out var layerId);
        Assert.True(TimeRemapLibrary.ApplyTimeRemap(scene, layerId, TimeRemapCurve.Reverse));

        var track = scene.Snapshot.Manifest.Timeline!.Tracks.Single(candidate => candidate.LayerId == layerId);
        Assert.Equal(340, AnimationEvaluator.Sample(track.PositionX, 0, -1), 9);
        Assert.Equal(100, AnimationEvaluator.Sample(track.PositionX, 24, -1), 9);
        for (int i = 1; i < track.PositionX.Count; i++)
            Assert.True(track.PositionX[i].Value <= track.PositionX[i - 1].Value + 1e-9,
                $"reverse playback must not step forwards at frame {track.PositionX[i].Frame}");
    }

    [Fact]
    public void StutterHoldWritesAHoldKeyAtEachDrawingAndLandsOnTheTail()
    {
        var scene = Scene(out var layerId);
        Assert.True(TimeRemapLibrary.ApplyTimeRemap(scene, layerId, TimeRemapCurve.StutterHold, holdStep: 3));

        var track = scene.Snapshot.Manifest.Timeline!.Tracks.Single(candidate => candidate.LayerId == layerId);
        Assert.Equal(new[] { 0, 3, 6, 9, 12, 15, 18, 21, 24 }, track.PositionX.Select(key => key.Frame));
        Assert.All(track.PositionX, key => Assert.Equal("hold", key.Interpolation));
        // Three frames per drawing: the authored ramp is read at 0, 3, 6 … and the closing drawing is
        // stretched onto the last authored pose instead of stopping one drawing short.
        double[] expected = [100, 130, 160, 190, 220, 250, 280, 340, 340];
        for (int i = 0; i < expected.Length; i++)
            Assert.Equal(expected[i], track.PositionX[i].Value, 9);

        // A held key freezes the frames it covers, which is the anime cadence the curve exists for.
        for (int key = 0; key < track.PositionX.Count - 1; key++)
        {
            int frame = track.PositionX[key].Frame;
            int next = track.PositionX[key + 1].Frame;
            for (int inside = frame; inside < next; inside++)
                Assert.Equal(track.PositionX[key].Value, AnimationEvaluator.Sample(track.PositionX, inside, -1), 9);
        }
        ProjectValidator.Validate(scene.Snapshot.Manifest);
    }

    [Fact]
    public void ApplyIsExactlyOneUndoStep()
    {
        var scene = Scene(out var layerId);
        string before = ManifestJson.Serialize(scene.Snapshot.Manifest);
        Guid history = scene.CurrentHistoryId;

        Assert.True(TimeRemapLibrary.ApplyTimeRemap(scene, layerId, TimeRemapCurve.EaseInOutExpo));
        Assert.NotEqual(history, scene.CurrentHistoryId);
        Assert.NotEqual(before, ManifestJson.Serialize(scene.Snapshot.Manifest));

        Assert.True(scene.Undo());
        Assert.Equal(history, scene.CurrentHistoryId);
        Assert.Equal(before, ManifestJson.Serialize(scene.Snapshot.Manifest));
    }

    [Fact]
    public void RepeatedRemapsComposeWithoutLeavingTheScript()
    {
        var scene = Scene(out var layerId);
        Assert.True(TimeRemapLibrary.ApplyTimeRemap(scene, layerId, TimeRemapCurve.SpeedRampDip, intensity: 0.4));
        Assert.True(TimeRemapLibrary.ApplyTimeRemap(scene, layerId, TimeRemapCurve.StutterHold, holdStep: 2));

        var track = scene.Snapshot.Manifest.Timeline!.Tracks.Single(candidate => candidate.LayerId == layerId);
        Assert.Equal(0, track.PositionX[0].Frame);
        Assert.Equal(24, track.PositionX[^1].Frame);
        Assert.Equal(100, AnimationEvaluator.Sample(track.PositionX, 0, -1), 9);
        Assert.Equal(340, AnimationEvaluator.Sample(track.PositionX, 24, -1), 9);
        ProjectValidator.Validate(scene.Snapshot.Manifest);
    }

    // ---- refusals ----

    [Fact]
    public void MalformedRequestsAreRefusedWithoutTouchingTheDocument()
    {
        var scene = Scene(out var layerId);
        string before = ManifestJson.Serialize(scene.Snapshot.Manifest);
        Guid history = scene.CurrentHistoryId;

        Assert.Throws<ArgumentNullException>(() => TimeRemapLibrary.ApplyTimeRemap(null!, layerId, TimeRemapCurve.EaseInOutExpo));
        Assert.False(TimeRemapLibrary.ApplyTimeRemap(scene, Guid.Empty, TimeRemapCurve.EaseInOutExpo));
        Assert.False(TimeRemapLibrary.ApplyTimeRemap(scene, Guid.NewGuid(), TimeRemapCurve.EaseInOutExpo));
        // An undefined curve is an undefined speed graph, not a straight line.
        Assert.False(TimeRemapLibrary.ApplyTimeRemap(scene, layerId, (TimeRemapCurve)99));
        Assert.False(TimeRemapLibrary.ApplyTimeRemap(scene, layerId, TimeRemapCurve.SpeedRampDip, double.NaN));
        Assert.False(TimeRemapLibrary.ApplyTimeRemap(scene, layerId, TimeRemapCurve.SpeedRampDip, double.PositiveInfinity));
        Assert.False(TimeRemapLibrary.ApplyTimeRemap(scene, layerId, TimeRemapCurve.SpeedRampDip, intensity: -0.01));
        Assert.False(TimeRemapLibrary.ApplyTimeRemap(scene, layerId, TimeRemapCurve.SpeedRampDip, intensity: 1.01));
        Assert.False(TimeRemapLibrary.ApplyTimeRemap(scene, layerId, TimeRemapCurve.StutterHold, holdStep: 0));
        Assert.False(TimeRemapLibrary.ApplyTimeRemap(scene, layerId, TimeRemapCurve.StutterHold,
            holdStep: TimeRemapLibrary.MaxHoldStep + 1));

        // Nothing above published a history step or changed a byte, and the current values in range work.
        Assert.Equal(history, scene.CurrentHistoryId);
        Assert.Equal(before, ManifestJson.Serialize(scene.Snapshot.Manifest));
        Assert.True(TimeRemapLibrary.ApplyTimeRemap(scene, layerId, TimeRemapCurve.SpeedRampDip,
            intensity: 1, holdStep: TimeRemapLibrary.MaxHoldStep));
    }

    [Fact]
    public void LockedLayersAndTracksWithNothingToRetimeAreRefused()
    {
        var locked = Scene(out var lockedId);
        Assert.True(locked.SetLayerLocks(lockedId, LayerLocks.Position));
        Assert.False(TimeRemapLibrary.ApplyTimeRemap(locked, lockedId, TimeRemapCurve.EaseInOutExpo));

        // No timeline at all.
        var still = EditorDocument.Create(32, 24);
        Assert.False(TimeRemapLibrary.ApplyTimeRemap(still, still.Snapshot.Manifest.Layers[0].Id, TimeRemapCurve.EaseInOutExpo));

        // A clip with no keys: there is no motion to re-time.
        var clipOnly = EditorDocument.Create(32, 24);
        Assert.True(clipOnly.SetAnimationSettings(60, Fps, true));
        Guid clipId = clipOnly.Snapshot.Manifest.Layers[0].Id;
        Assert.True(clipOnly.SetAnimationClip(clipId, 5, 40));
        Assert.False(TimeRemapLibrary.ApplyTimeRemap(clipOnly, clipId, TimeRemapCurve.EaseInOutExpo));

        // A single key is a constant, so the window has no length.
        var constant = EditorDocument.Create(32, 24);
        Assert.True(constant.SetAnimationSettings(60, Fps, true));
        Guid constantId = constant.Snapshot.Manifest.Layers[0].Id;
        Assert.True(constant.SetAnimationKeys(constantId, 10,
            new Dictionary<AnimationProperty, double> { [AnimationProperty.Opacity] = 0.5 }));
        Assert.False(TimeRemapLibrary.ApplyTimeRemap(constant, constantId, TimeRemapCurve.EaseInOutExpo));

        // A window longer than the engine will rewrite is refused rather than clamped silently.
        var longScene = EditorDocument.Create(32, 24);
        Assert.True(longScene.SetAnimationSettings(TimeRemapLibrary.MaxRemapFrames + 200, Fps, true));
        Guid longId = longScene.Snapshot.Manifest.Layers[0].Id;
        Assert.True(longScene.SetAnimationKeys(longId, 0,
            new Dictionary<AnimationProperty, double> { [AnimationProperty.Opacity] = 0 }));
        Assert.True(longScene.SetAnimationKeys(longId, TimeRemapLibrary.MaxRemapFrames + 100,
            new Dictionary<AnimationProperty, double> { [AnimationProperty.Opacity] = 1 }));
        Assert.False(TimeRemapLibrary.ApplyTimeRemap(longScene, longId, TimeRemapCurve.EaseInOutExpo));
    }

    [Fact]
    public void AWindowAtTheLimitStillFitsTheTimelineKeyframeCeiling()
    {
        var scene = EditorDocument.Create(32, 24);
        Assert.True(scene.SetAnimationSettings(TimeRemapLibrary.MaxRemapFrames + 10, Fps, true));
        Guid layerId = scene.Snapshot.Manifest.Layers[0].Id;
        Assert.True(scene.SetAnimationKeys(layerId, 0,
            new Dictionary<AnimationProperty, double> { [AnimationProperty.Opacity] = 0 }));
        Assert.True(scene.SetAnimationKeys(layerId, TimeRemapLibrary.MaxRemapFrames,
            new Dictionary<AnimationProperty, double> { [AnimationProperty.Opacity] = 1 }));

        Assert.True(TimeRemapLibrary.ApplyTimeRemap(scene, layerId, TimeRemapCurve.SpeedRampPeak));
        var track = scene.Snapshot.Manifest.Timeline!.Tracks.Single(candidate => candidate.LayerId == layerId);
        Assert.Equal(TimeRemapLibrary.MaxRemapFrames + 1, track.Opacity.Count);
        Assert.Equal(0, track.Opacity[0].Value, 9);
        Assert.Equal(1, track.Opacity[^1].Value, 9);
        ProjectValidator.Validate(scene.Snapshot.Manifest);
    }

    // ---- fixtures ----

    /// <summary>
    /// A 120-frame 24 fps document whose background layer carries a piecewise position ramp over
    /// frames 0–24, an opacity fade over the same window and one lone rotation key at frame 7.
    /// </summary>
    private static EditorDocument Scene(out Guid layerId)
    {
        var scene = EditorDocument.Create(64, 48);
        Assert.True(scene.SetAnimationSettings(120, Fps, true));
        layerId = scene.Snapshot.Manifest.Layers[0].Id;
        Assert.True(scene.SetAnimationKeys(layerId, 0, new Dictionary<AnimationProperty, double>
        {
            [AnimationProperty.PositionX] = 100,
            [AnimationProperty.Opacity] = 0.2,
        }, "linear"));
        Assert.True(scene.SetAnimationKeys(layerId, 12, new Dictionary<AnimationProperty, double>
        {
            [AnimationProperty.PositionX] = 220,
        }, "linear"));
        Assert.True(scene.SetAnimationKeys(layerId, 24, new Dictionary<AnimationProperty, double>
        {
            [AnimationProperty.PositionX] = 340,
            [AnimationProperty.Opacity] = 1.0,
        }, "linear"));
        Assert.True(scene.SetAnimationKeys(layerId, 7, new Dictionary<AnimationProperty, double>
        {
            [AnimationProperty.Rotation] = 5,
        }, "linear"));
        return scene;
    }

    private static bool IsNonDecreasing(IReadOnlyList<AnimationKeyframe> keys)
    {
        for (int i = 1; i < keys.Count; i++)
            if (keys[i].Value < keys[i - 1].Value - 1e-9) return false;
        return true;
    }
}
