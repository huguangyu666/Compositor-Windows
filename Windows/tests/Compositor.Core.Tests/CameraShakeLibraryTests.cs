using Compositor.Core;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// The AE-grade camera shake engine: the three presets checked as pure fields (bounded handheld
/// noise, an impact envelope that is exactly 1 on the hit and exactly 0 on the last frame, a
/// breathing drift at rest on both ends), then the document edits themselves — the impact peaks on
/// the impact frame and leaves no residual offset, a shake rides on top of authored keyframes
/// instead of replacing them, every preset publishes exactly one Undo step, and every malformed
/// request is refused without touching the project.
/// </summary>
public sealed class CameraShakeLibraryTests
{
    private const int StageWidth = 640, StageHeight = 360;
    private const int Fps = 24;
    private static readonly double StageX = StageWidth * 0.5, StageY = StageHeight * 0.5;

    // ---- pure fields ----

    [Fact]
    public void HandheldFieldIsBoundedAndDependsOnItsSeed()
    {
        double maximum = 0;
        for (int i = 0; i <= 2_000; i++)
        {
            var (x, y, rotation) = CameraShakeLibrary.HandheldOffset(i / 24.0, 3.5, 42);
            Assert.InRange(x, -1, 1);
            Assert.InRange(y, -1, 1);
            Assert.InRange(rotation, -1, 1);
            maximum = Math.Max(maximum, Math.Max(Math.Abs(x), Math.Abs(y)));
        }
        // The field really wobbles rather than sitting near zero.
        Assert.True(maximum > .5, $"the handheld field only reached {maximum:0.###}");

        var (otherX, _, _) = CameraShakeLibrary.HandheldOffset(1.25, 3.5, 43);
        var (seededX, _, _) = CameraShakeLibrary.HandheldOffset(1.25, 3.5, 42);
        Assert.NotEqual(seededX, otherX);

        // Time zero is a well-defined sample, not a special case.
        var (zeroX, zeroY, zeroRotation) = CameraShakeLibrary.HandheldOffset(0, 3.5, 42);
        Assert.True(double.IsFinite(zeroX) && double.IsFinite(zeroY) && double.IsFinite(zeroRotation));
    }

    [Fact]
    public void HandheldFieldIsAContinuousHandNotPerFrameNoise()
    {
        // At the default 3.5 Hz one frame is under a lattice cell, so neighbours stay close: that
        // is what makes the wobble read as a hand rather than as static.
        double previous = CameraShakeLibrary.HandheldOffset(0, 3.5, 42).X;
        double largestStep = 0;
        for (int frame = 1; frame <= 240; frame++)
        {
            double current = CameraShakeLibrary.HandheldOffset(frame / 24.0, 3.5, 42).X;
            largestStep = Math.Max(largestStep, Math.Abs(current - previous));
            previous = current;
        }
        Assert.True(largestStep < 1.0, $"the handheld field jumped {largestStep:0.###} in one frame");
        Assert.True(largestStep > .001, "the handheld field does not move at all");
    }

    [Fact]
    public void ImpactEnvelopePeaksOnTheHitAndReachesExactlyZeroOnTheLastFrame()
    {
        const double duration = 14 / 24.0;
        Assert.Equal(1, CameraShakeLibrary.ImpactEnvelope(0, duration, 4.5), 12);

        double previous = 1;
        for (int frame = 1; frame < 14; frame++)
        {
            double current = CameraShakeLibrary.ImpactEnvelope(frame / 24.0, duration, 4.5);
            Assert.True(current <= previous + 1e-12, $"the envelope rose at frame {frame}");
            Assert.True(current > 0, $"the envelope died early, on frame {frame}");
            previous = current;
        }

        // The last frame of the window carries no offset, and neither does anything after it.
        Assert.Equal(0, CameraShakeLibrary.ImpactEnvelope(duration, duration, 4.5));
        Assert.Equal(0, CameraShakeLibrary.ImpactEnvelope(duration + 1, duration, 4.5));
        Assert.Equal(0, CameraShakeLibrary.ImpactEnvelope(-1, duration, 4.5));

        // A larger decay rate is a shorter jolt, never a longer one.
        Assert.True(CameraShakeLibrary.ImpactEnvelope(4 / 24.0, duration, 8)
            < CameraShakeLibrary.ImpactEnvelope(4 / 24.0, duration, 2));
        // A degenerate window and a non-finite rate stay finite rather than throwing.
        Assert.Equal(0, CameraShakeLibrary.ImpactEnvelope(0, 0, 4.5));
        Assert.True(double.IsFinite(CameraShakeLibrary.ImpactEnvelope(1 / 24.0, duration, double.NaN)));
    }

    [Fact]
    public void ImpactFieldCarriesTheEnvelopeAsItsRadius()
    {
        const double duration = 14 / 24.0;
        for (int frame = 0; frame <= 14; frame++)
        {
            double elapsed = frame / 24.0;
            var (x, y, rotation) = CameraShakeLibrary.ImpactOffset(elapsed, duration, 4.5, 42);
            Assert.Equal(CameraShakeLibrary.ImpactEnvelope(elapsed, duration, 4.5), Math.Sqrt(x * x + y * y), 12);
            Assert.InRange(rotation, -1, 1);
        }
        // The frame lands on a full roll, so the impact frame's roll is the peak by construction.
        Assert.Equal(1, Math.Abs(CameraShakeLibrary.ImpactOffset(0, duration, 4.5, 42).Rotation), 12);
        Assert.Equal(1, Math.Abs(CameraShakeLibrary.ImpactOffset(0, duration, 4.5, 7).Rotation), 12);
    }

    [Fact]
    public void BreathingFieldIsAtRestOnBothEnds()
    {
        Assert.Equal((0, 0, 0), CameraShakeLibrary.BreathingOffset(0));
        Assert.Equal((0, 0, 0), CameraShakeLibrary.BreathingOffset(1));
        Assert.Equal((0, 0, 0), CameraShakeLibrary.BreathingOffset(-.5));

        var (x, y, pulse) = CameraShakeLibrary.BreathingOffset(.5);
        Assert.Equal(1, pulse, 12);
        Assert.Equal(0, x, 12);
        Assert.Equal(0, y, 12);

        for (int i = 1; i < 100; i++)
        {
            var (sampleX, sampleY, samplePulse) = CameraShakeLibrary.BreathingOffset(i / 100.0, 3);
            Assert.InRange(sampleX, -.5, .5);
            Assert.InRange(sampleY, -.5, .5);
            Assert.InRange(samplePulse, 0, 1);
        }
    }

    [Fact]
    public void PresetNamesRoundTrip()
    {
        foreach (var preset in Enum.GetValues<CameraShakePreset>())
        {
            Assert.True(CameraShakeLibrary.TryParseName(CameraShakeLibrary.Name(preset), out var parsed));
            Assert.Equal(preset, parsed);
            Assert.True(CameraShakeLibrary.TryParseName(preset.ToString(), out var byMember));
            Assert.Equal(preset, byMember);
        }
        Assert.True(CameraShakeLibrary.TryParseName("Handheld", out var upper));
        Assert.Equal(CameraShakePreset.Handheld, upper);
        Assert.True(CameraShakeLibrary.TryParseName("impact", out var impact));
        Assert.Equal(CameraShakePreset.ImpactTrauma, impact);
        Assert.True(CameraShakeLibrary.TryParseName("drift", out var drift));
        Assert.Equal(CameraShakePreset.BreathingDrift, drift);
        Assert.False(CameraShakeLibrary.TryParseName("earthquake", out _));
        Assert.False(CameraShakeLibrary.TryParseName(null, out _));
    }

    // ---- handheld ----

    [Fact]
    public void SameSeedReproducesTheSameShakeAndAnotherSeedDoesNot()
    {
        var first = Stage(out var firstLayer);
        var second = Stage(out var secondLayer);
        var third = Stage(out var thirdLayer);

        Assert.True(CameraShakeLibrary.ApplyHandheldShake(first, firstLayer, 6, 54, 12, 1.2, 4.5, seed: 2024));
        Assert.True(CameraShakeLibrary.ApplyHandheldShake(second, secondLayer, 6, 54, 12, 1.2, 4.5, seed: 2024));
        Assert.True(CameraShakeLibrary.ApplyHandheldShake(third, thirdLayer, 6, 54, 12, 1.2, 4.5, seed: 2025));

        string fingerprint = Fingerprint(Track(first, firstLayer));
        Assert.Equal(fingerprint, Fingerprint(Track(second, secondLayer)));
        Assert.NotEqual(fingerprint, Fingerprint(Track(third, thirdLayer)));
        ProjectValidator.Validate(first.Snapshot.Manifest);
    }

    [Fact]
    public void HandheldShakeWritesOneBoundedKeyPerFrameAndKeepsTheAuthoredPose()
    {
        var document = Stage(out var layerId);
        Assert.True(CameraShakeLibrary.ApplyHandheldShake(document, layerId, 10, 34, amplitudePx: 8, rotationDeg: 1.5));

        ProjectValidator.Validate(document.Snapshot.Manifest);
        var track = Track(document, layerId);
        foreach (var property in new[] { AnimationProperty.PositionX, AnimationProperty.PositionY, AnimationProperty.Rotation })
        {
            var keys = track.Keys(property);
            // One brace on the frame before the window, then one key per shaken frame.
            Assert.Equal(26, keys.Count);
            Assert.Equal(Enumerable.Range(9, 26), keys.Select(key => key.Frame));
            Assert.All(keys, key => Assert.Equal("linear", key.Interpolation));
        }
        // The brace is the authored pose, so the frames before the shake are untouched.
        Assert.Equal(StageX, KeyAt(track, AnimationProperty.PositionX, 9));
        Assert.Equal(StageY, KeyAt(track, AnimationProperty.PositionY, 9));
        Assert.Equal(0, KeyAt(track, AnimationProperty.Rotation, 9));

        // Every key stays inside the amplitude the caller asked for, and the shake is not idle.
        double largest = 0;
        foreach (var key in track.PositionX.Where(key => key.Frame is >= 10 and <= 34))
        {
            double offset = key.Value - StageX;
            Assert.InRange(offset, -8, 8);
            largest = Math.Max(largest, Math.Abs(offset));
        }
        Assert.True(largest > 1, $"the handheld shake barely moved: {largest:0.###} px");
        Assert.All(track.Rotation, key => Assert.InRange(key.Value, -1.5, 1.5));
        // The window is exactly what was asked for, and the plan stops there.
        Assert.Equal(10, track.PositionX[1].Frame);
        Assert.Equal(34, track.PositionX[^1].Frame);
    }

    // ---- impact ----

    [Fact]
    public void ImpactPeaksOnTheImpactFrameAndDrainsToExactlyZero()
    {
        var document = Stage(out var layerId);
        Assert.True(CameraShakeLibrary.ApplyImpactTraumaShake(document, layerId,
            impactFrame: 20, durationFrames: 14, peakAmplitudePx: 32, peakRotationDeg: 2.8, decayRate: 4.5, seed: 7));

        ProjectValidator.Validate(document.Snapshot.Manifest);
        var track = Track(document, layerId);
        Assert.Equal(16, track.PositionX.Count);
        // The frame before the hit holds the authored pose, so the hit lands as a cut.
        Assert.Equal(19, track.PositionX[0].Frame);
        Assert.Equal(StageX, track.PositionX[0].Value);
        Assert.Equal(StageY, track.PositionY[0].Value);
        Assert.Equal(0, track.Rotation[0].Value);
        Assert.Equal(20, track.PositionX[1].Frame);
        Assert.Equal(34, track.PositionX[^1].Frame);

        // The impact frame carries the whole peak: the displacement magnitude is the peak itself.
        double peakX = KeyAt(track, AnimationProperty.PositionX, 20) - StageX;
        double peakY = KeyAt(track, AnimationProperty.PositionY, 20) - StageY;
        Assert.Equal(32, Math.Sqrt(peakX * peakX + peakY * peakY), 9);
        Assert.Equal(2.8, Math.Abs(KeyAt(track, AnimationProperty.Rotation, 20)), 9);

        // The envelope alone sets the decay, so the magnitude never rises again.
        double previous = 32;
        for (int frame = 20; frame <= 34; frame++)
        {
            double x = KeyAt(track, AnimationProperty.PositionX, frame) - StageX;
            double y = KeyAt(track, AnimationProperty.PositionY, frame) - StageY;
            double magnitude = Math.Sqrt(x * x + y * y);
            Assert.True(magnitude <= previous + 1e-9, $"the impact grew again on frame {frame}");
            previous = magnitude;
        }

        // The end frame is the authored pose again, exactly — no residual fraction of a pixel.
        Assert.Equal(StageX, track.PositionX[^1].Value);
        Assert.Equal(StageY, track.PositionY[^1].Value);
        Assert.Equal(0, track.Rotation[^1].Value);
        // ... and it stays there after the window.
        Assert.Equal(StageX, AnimationEvaluator.Sample(track.PositionX, 60, -1));
        Assert.Equal(StageY, AnimationEvaluator.Sample(track.PositionY, 60, -1));
    }

    [Fact]
    public void ImpactRidesOnTopOfTheAuthoredMotionInsteadOfReplacingIt()
    {
        var document = Stage(out var layerId);
        Assert.True(document.SetAnimationSettings(120, Fps, true));
        Assert.True(document.SetAnimationKeys(layerId, 0,
            new Dictionary<AnimationProperty, double> { [AnimationProperty.PositionX] = 100 }, "linear"));
        Assert.True(document.SetAnimationKeys(layerId, 60,
            new Dictionary<AnimationProperty, double> { [AnimationProperty.PositionX] = 400 }, "linear"));
        var authored = Track(document, layerId);
        double Authored(int frame) => AnimationEvaluator.Sample(authored.PositionX, frame, 100);

        Assert.True(CameraShakeLibrary.ApplyImpactTraumaShake(document, layerId, impactFrame: 20, durationFrames: 8, decayRate: 6));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        var track = Track(document, layerId);
        // The keys outside the window are the authored ones, untouched.
        Assert.Equal(0, track.PositionX[0].Frame);
        Assert.Equal(100, track.PositionX[0].Value, 12);
        Assert.Equal(60, track.PositionX[^1].Frame);
        Assert.Equal(400, track.PositionX[^1].Value, 12);

        // Inside the window every frame is the authored ramp plus the envelope of the impact.
        for (int frame = 20; frame <= 28; frame++)
        {
            double envelope = CameraShakeLibrary.ImpactEnvelope((frame - 20) / (double)Fps, 8 / (double)Fps, 6);
            double offset = track.PositionX.Single(key => key.Frame == frame).Value - Authored(frame);
            Assert.InRange(offset, -32 * envelope - 1e-9, 32 * envelope + 1e-9);
        }
        Assert.NotEqual(0, track.PositionX.Single(key => key.Frame == 20).Value - Authored(20));
    }

    // ---- breathing ----

    [Fact]
    public void BreathingDriftStartsAndEndsExactlyAtRest()
    {
        var document = Stage(out var layerId);
        Assert.True(CameraShakeLibrary.ApplySubtleBreathingDrift(document, layerId, 10, 70, amplitudePx: 6, scalePulse: .015));

        ProjectValidator.Validate(document.Snapshot.Manifest);
        var track = Track(document, layerId);
        Assert.Equal(61, track.PositionX.Count);
        Assert.Equal(10, track.PositionX[0].Frame);
        Assert.Equal(70, track.PositionX[^1].Frame);

        // Both ends are the authored pose again: nothing to clean up after the breath.
        Assert.Equal(StageX, track.PositionX[0].Value);
        Assert.Equal(StageY, track.PositionY[0].Value);
        Assert.Equal(1, track.ScaleX[0].Value);
        Assert.Equal(StageX, track.PositionX[^1].Value);
        Assert.Equal(StageY, track.PositionY[^1].Value);
        Assert.Equal(1, track.ScaleX[^1].Value);

        // The middle of the window is the top of the breath: the lens pulses to the full amount.
        Assert.Equal(1 + .015, KeyAt(track, AnimationProperty.ScaleX, 40), 9);
        Assert.Equal(KeyAt(track, AnimationProperty.ScaleX, 40), KeyAt(track, AnimationProperty.ScaleY, 40), 12);
        Assert.All(track.PositionX, key => Assert.InRange(key.Value, StageX - 6, StageX + 6));
        Assert.All(track.ScaleX, key => Assert.InRange(key.Value, 1, 1 + .015));
    }

    // ---- history ----

    [Fact]
    public void EveryPresetIsExactlyOneUndoStep()
    {
        AssertPreset("handheld", (document, layer) => CameraShakeLibrary.ApplyHandheldShake(document, layer, 4, 40));
        AssertPreset("impact", (document, layer) =>
            CameraShakeLibrary.ApplyImpactTraumaShake(document, layer, 12, 14));
        AssertPreset("breathing", (document, layer) =>
            CameraShakeLibrary.ApplySubtleBreathingDrift(document, layer, 0, 48));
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
    }

    [Fact]
    public void AWindowPastTheTimelineEndGrowsTheTimelineInsteadOfClippingTheShake()
    {
        var document = Stage(out var layerId);
        Assert.True(document.SetAnimationSettings(60, Fps, true));

        Assert.True(CameraShakeLibrary.ApplyHandheldShake(document, layerId, 10, 90));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        var timeline = document.Snapshot.Manifest.Timeline!;
        Assert.Equal(91, timeline.DurationFrames);
        var track = Track(document, layerId);
        Assert.Equal(90, track.PositionX[^1].Frame);
        // The new track spans the whole timeline, so the layer's visibility does not change.
        Assert.Equal(0, track.InFrame);
        Assert.Equal(91, track.OutFrame);
    }

    // ---- refusals ----

    [Fact]
    public void MalformedRequestsAreRefusedWithoutTouchingTheDocument()
    {
        var document = Stage(out var layerId);
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);
        Guid history = document.CurrentHistoryId;

        Assert.Throws<ArgumentNullException>(() =>
            CameraShakeLibrary.ApplyHandheldShake(null!, layerId, 0, 24));
        Assert.Throws<ArgumentNullException>(() =>
            CameraShakeLibrary.ApplyImpactTraumaShake(null!, layerId, 0));
        Assert.Throws<ArgumentNullException>(() =>
            CameraShakeLibrary.ApplySubtleBreathingDrift(null!, layerId, 0, 24));

        // The layer has to exist.
        Assert.False(CameraShakeLibrary.ApplyHandheldShake(document, Guid.Empty, 0, 24));
        Assert.False(CameraShakeLibrary.ApplyHandheldShake(document, Guid.NewGuid(), 0, 24));
        Assert.False(CameraShakeLibrary.ApplyImpactTraumaShake(document, Guid.NewGuid(), 0));
        Assert.False(CameraShakeLibrary.ApplySubtleBreathingDrift(document, Guid.NewGuid(), 0, 24));

        // The window has to exist and to fit the engine's ceiling.
        Assert.False(CameraShakeLibrary.ApplyHandheldShake(document, layerId, 24, 24));
        Assert.False(CameraShakeLibrary.ApplyHandheldShake(document, layerId, 24, 20));
        Assert.False(CameraShakeLibrary.ApplyHandheldShake(document, layerId, -1, 20));
        Assert.False(CameraShakeLibrary.ApplyHandheldShake(document, layerId, 0, CameraShakeLibrary.MaxShakeFrames + 1));
        Assert.False(CameraShakeLibrary.ApplySubtleBreathingDrift(document, layerId, 10, 11));
        Assert.False(CameraShakeLibrary.ApplyImpactTraumaShake(document, layerId, -1));
        Assert.False(CameraShakeLibrary.ApplyImpactTraumaShake(document, layerId, 0, durationFrames: 1));
        Assert.False(CameraShakeLibrary.ApplyImpactTraumaShake(document, layerId, 0,
            durationFrames: CameraShakeLibrary.MaxImpactFrames + 1));

        // Every parameter is checked, and NaN or an infinity is never a shake.
        Assert.False(CameraShakeLibrary.ApplyHandheldShake(document, layerId, 0, 24, amplitudePx: double.NaN));
        Assert.False(CameraShakeLibrary.ApplyHandheldShake(document, layerId, 0, 24, amplitudePx: -1));
        Assert.False(CameraShakeLibrary.ApplyHandheldShake(document, layerId, 0, 24, rotationDeg: double.PositiveInfinity));
        Assert.False(CameraShakeLibrary.ApplyHandheldShake(document, layerId, 0, 24, rotationDeg: -2));
        Assert.False(CameraShakeLibrary.ApplyHandheldShake(document, layerId, 0, 24, frequencyHz: 0));
        Assert.False(CameraShakeLibrary.ApplyHandheldShake(document, layerId, 0, 24, frequencyHz: double.NaN));
        Assert.False(CameraShakeLibrary.ApplyHandheldShake(document, layerId, 0, 24, frequencyHz: CameraShakeLibrary.MaxFrequencyHz + 1));
        Assert.False(CameraShakeLibrary.ApplyHandheldShake(document, layerId, 0, 24, amplitudePx: 0, rotationDeg: 0));
        Assert.False(CameraShakeLibrary.ApplyImpactTraumaShake(document, layerId, 0, decayRate: 0));
        Assert.False(CameraShakeLibrary.ApplyImpactTraumaShake(document, layerId, 0, peakAmplitudePx: double.NaN));
        Assert.False(CameraShakeLibrary.ApplyImpactTraumaShake(document, layerId, 0, peakRotationDeg: -1));
        Assert.False(CameraShakeLibrary.ApplyImpactTraumaShake(document, layerId, 0, decayRate: CameraShakeLibrary.MaxDecayRate + 1));
        Assert.False(CameraShakeLibrary.ApplyImpactTraumaShake(document, layerId, 0, peakAmplitudePx: 0, peakRotationDeg: 0));
        Assert.False(CameraShakeLibrary.ApplySubtleBreathingDrift(document, layerId, 0, 48, scalePulse: CameraShakeLibrary.MaxScalePulse + .01));
        Assert.False(CameraShakeLibrary.ApplySubtleBreathingDrift(document, layerId, 0, 48, amplitudePx: 0, scalePulse: 0));

        // Nothing above published a history step or changed a byte.
        Assert.Equal(history, document.CurrentHistoryId);
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));

        // The same calls succeed once the parameters are in range.
        Assert.True(CameraShakeLibrary.ApplyHandheldShake(document, layerId, 0, 24,
            amplitudePx: CameraShakeLibrary.MaxAmplitudePx, rotationDeg: CameraShakeLibrary.MaxRotationDeg,
            frequencyHz: CameraShakeLibrary.MaxFrequencyHz, seed: 3));
        ProjectValidator.Validate(document.Snapshot.Manifest);
    }

    [Fact]
    public void LockedFoldersAndAdjustmentLayersAreRefused()
    {
        var locked = Stage(out var lockedId);
        Assert.True(locked.SetLayerLocks(lockedId, LayerLocks.Position));
        string lockedBefore = ManifestJson.Serialize(locked.Snapshot.Manifest);
        Assert.False(CameraShakeLibrary.ApplyHandheldShake(locked, lockedId, 0, 24));
        Assert.False(CameraShakeLibrary.ApplyImpactTraumaShake(locked, lockedId, 8));
        Assert.False(CameraShakeLibrary.ApplySubtleBreathingDrift(locked, lockedId, 0, 24));
        Assert.Equal(lockedBefore, ManifestJson.Serialize(locked.Snapshot.Manifest));

        // A folder carries no placement of its own.
        var grouped = Stage(out var groupedId);
        var folder = grouped.GroupLayers(groupedId);
        Assert.NotNull(folder);
        string groupedBefore = ManifestJson.Serialize(grouped.Snapshot.Manifest);
        Assert.False(CameraShakeLibrary.ApplyHandheldShake(grouped, folder!.Id, 0, 24));
        Assert.False(CameraShakeLibrary.ApplyImpactTraumaShake(grouped, folder.Id, 8));
        Assert.False(CameraShakeLibrary.ApplySubtleBreathingDrift(grouped, folder.Id, 0, 24));
        Assert.Equal(groupedBefore, ManifestJson.Serialize(grouped.Snapshot.Manifest));

        // So does an adjustment layer: it has no transform track to shake.
        var adjusted = Stage(out _);
        var adjustment = adjusted.AddAdjustment(AdjustmentKind.GaussianBlur);
        string adjustedBefore = ManifestJson.Serialize(adjusted.Snapshot.Manifest);
        Assert.False(CameraShakeLibrary.ApplyHandheldShake(adjusted, adjustment.Id, 0, 24));
        Assert.False(CameraShakeLibrary.ApplySubtleBreathingDrift(adjusted, adjustment.Id, 0, 24));
        Assert.Equal(adjustedBefore, ManifestJson.Serialize(adjusted.Snapshot.Manifest));
    }

    [Fact]
    public void RepeatedShakesComposeOnTheSameTrack()
    {
        var document = Stage(out var layerId);
        Assert.True(CameraShakeLibrary.ApplyImpactTraumaShake(document, layerId, impactFrame: 0, durationFrames: 10, seed: 1));
        // A second impact later in the same track starts from the pose the first one left behind.
        Assert.True(CameraShakeLibrary.ApplyImpactTraumaShake(document, layerId, impactFrame: 40, durationFrames: 10, seed: 2));

        ProjectValidator.Validate(document.Snapshot.Manifest);
        var track = Track(document, layerId);
        Assert.Equal(0, track.PositionX[0].Frame);
        Assert.Equal(50, track.PositionX[^1].Frame);
        Assert.Equal(StageX, track.PositionX[10].Value);
        Assert.Equal(StageX, track.PositionX[^1].Value);
        Assert.Equal(2, track.PositionX.Count(key => key.Frame is 0 or 40));
        // The second hit braces the frame before it with the pose the first one left behind.
        Assert.Equal(StageX, KeyAt(track, AnimationProperty.PositionX, 39));
        Assert.True(document.Undo());
        Assert.True(document.Undo());
        Assert.Null(document.Snapshot.Manifest.Timeline);
    }

    // ---- fixtures ----

    /// <summary>A 640 x 360 document whose single background layer is the one being shaken.</summary>
    private static EditorDocument Stage(out Guid layerId)
    {
        var document = EditorDocument.Create(StageWidth, StageHeight);
        layerId = document.Snapshot.Manifest.Layers[0].Id;
        return document;
    }

    private static LayerAnimationTrack Track(EditorDocument document, Guid layerId) =>
        document.Snapshot.Manifest.Timeline?.Tracks.SingleOrDefault(track => track.LayerId == layerId)
        ?? throw new InvalidOperationException("The shake preset should have written a track.");

    /// <summary>The value one property holds on one frame of a shaken track.</summary>
    private static double KeyAt(LayerAnimationTrack track, AnimationProperty property, int frame) =>
        track.Keys(property).Single(key => key.Frame == frame).Value;

    /// <summary>Every key of the shaken properties, formatted so two runs can be compared exactly.</summary>
    private static string Fingerprint(LayerAnimationTrack track) => string.Join("|",
        new[] { track.PositionX, track.PositionY, track.Rotation, track.ScaleX }
            .Select(keys => string.Join(";", keys.Select(key => $"{key.Frame}:{key.Value:R}:{key.Interpolation}"))));
}
