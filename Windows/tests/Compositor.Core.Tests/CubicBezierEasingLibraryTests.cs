using Compositor.Core;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// The AE velocity-curve engine: the solver checked as pure math against an independent bisection
/// reference (exact endpoints, the linear curve within one part in a million, deliberate overshoot
/// and anticipation), then the document edit itself — one sampled key per frame with exact endpoint
/// values, one Undo restoring the exact starting manifest, a segment past the timeline end growing
/// the timeline instead of being clipped, and every malformed control point or window refused
/// without touching the project.
/// </summary>
public sealed class CubicBezierEasingLibraryTests
{
    private const int Fps = 24;

    // ---- pure curve ----

    [Fact]
    public void EveryPresetKeepsExactEndpoints()
    {
        foreach (var preset in Enum.GetValues<BezierPreset>())
        {
            var curve = CubicBezierEasingLibrary.GetPresetControlPoints(preset);
            Assert.Equal(0, CubicBezierEasingLibrary.EvaluateCubicBezier(0, curve.X1, curve.Y1, curve.X2, curve.Y2), 12);
            Assert.Equal(1, CubicBezierEasingLibrary.EvaluateCubicBezier(1, curve.X1, curve.Y1, curve.X2, curve.Y2), 12);
            Assert.Equal(0, CubicBezierEasingLibrary.EvaluatePreset(0, preset), 12);
            Assert.Equal(1, CubicBezierEasingLibrary.EvaluatePreset(1, preset), 12);
        }

        // Times outside the segment clamp to its endpoints rather than extrapolating the handles.
        Assert.Equal(0, CubicBezierEasingLibrary.EvaluateCubicBezier(-0.25, 0.42, 0, 0.58, 1), 12);
        Assert.Equal(1, CubicBezierEasingLibrary.EvaluateCubicBezier(1.25, 0.42, 0, 0.58, 1), 12);
    }

    [Fact]
    public void TheLinearCurveIsTheIdentityWithinOnePartInAMillion()
    {
        for (int i = 0; i <= 1_000; i++)
        {
            double t = i / 1_000.0;
            double eased = CubicBezierEasingLibrary.EvaluateCubicBezier(t, 0, 0, 1, 1);
            Assert.True(Math.Abs(eased - t) < 1e-6,
                $"the linear curve drifted at {t:0.####}: {eased:0.############}");
        }
    }

    [Fact]
    public void TheSolverMatchesAnIndependentBisectionReference()
    {
        foreach (var preset in Enum.GetValues<BezierPreset>())
        {
            var curve = CubicBezierEasingLibrary.GetPresetControlPoints(preset);
            for (int i = 1; i < 200; i++)
            {
                double t = i / 200.0;
                double actual = CubicBezierEasingLibrary.EvaluateCubicBezier(t, curve.X1, curve.Y1, curve.X2, curve.Y2);
                double reference = ReferenceBisection(t, curve.X1, curve.Y1, curve.X2, curve.Y2);
                Assert.True(Math.Abs(actual - reference) < 1e-6,
                    $"{preset} at {t:0.###}: solver {actual:0.############} vs reference {reference:0.############}");
            }
        }
    }

    [Fact]
    public void OvershootAndAnticipationLeaveTheUnitRangeOnPurpose()
    {
        // A raw y outside 0–1 is the whole feature, so it must pass straight through the solver.
        Assert.True(CubicBezierEasingLibrary.EvaluateCubicBezier(0.5, 0.34, 1.56, 0.64, 1) > 1.0);

        var back = CubicBezierEasingLibrary.GetPresetControlPoints(BezierPreset.OvershootBack);
        Assert.True(back.Y1 > 1);
        Assert.True(CubicBezierEasingLibrary.EvaluatePreset(0.5, BezierPreset.OvershootBack) > 1.0);
        Assert.True(SampleMaximum(BezierPreset.OvershootBack) > 1.05);

        // Anticipation winds up below the start value before it travels.
        var anticipation = CubicBezierEasingLibrary.GetPresetControlPoints(BezierPreset.Anticipation);
        Assert.True(anticipation.Y1 < 0);
        Assert.True(SampleMinimum(BezierPreset.Anticipation) < 0);
        Assert.Equal(1, CubicBezierEasingLibrary.EvaluatePreset(1, BezierPreset.Anticipation), 12);

        // RubberBand leaves the unit range on both sides.
        Assert.True(SampleMinimum(BezierPreset.RubberBand) < 0);
        Assert.True(SampleMaximum(BezierPreset.RubberBand) > 1);
    }

    [Fact]
    public void ThereAreTwelveDistinctPresetsWithRoundTrippingNames()
    {
        var presets = Enum.GetValues<BezierPreset>();
        Assert.Equal(12, presets.Length);
        Assert.Equal(12, presets.Select(CubicBezierEasingLibrary.GetPresetControlPoints).Distinct().Count());
        Assert.Equal(12, presets.Select(CubicBezierEasingLibrary.Name).Distinct().Count());

        foreach (var preset in presets)
        {
            var curve = CubicBezierEasingLibrary.GetPresetControlPoints(preset);
            Assert.InRange(curve.X1, 0, 1);
            Assert.InRange(curve.X2, 0, 1);
            Assert.True(CubicBezierEasingLibrary.IsValidCurve(curve.X1, curve.Y1, curve.X2, curve.Y2));
            Assert.True(CubicBezierEasingLibrary.TryParseName(CubicBezierEasingLibrary.Name(preset), out var byName));
            Assert.Equal(preset, byName);
            Assert.True(CubicBezierEasingLibrary.TryParseName(preset.ToString(), out var byMember));
            Assert.Equal(preset, byMember);
        }

        Assert.True(CubicBezierEasingLibrary.TryParseName("SnappyWhip", out var camel));
        Assert.Equal(BezierPreset.SnappyWhip, camel);
        Assert.True(CubicBezierEasingLibrary.TryParseName("snappy-whip", out var hyphen));
        Assert.Equal(BezierPreset.SnappyWhip, hyphen);
        Assert.True(CubicBezierEasingLibrary.TryParseName("snappy_whip", out var underscore));
        Assert.Equal(BezierPreset.SnappyWhip, underscore);
        Assert.True(CubicBezierEasingLibrary.TryParseName("overshoot back", out var spaced));
        Assert.Equal(BezierPreset.OvershootBack, spaced);
        Assert.False(CubicBezierEasingLibrary.TryParseName("boing", out _));
        Assert.False(CubicBezierEasingLibrary.TryParseName(null, out _));
        Assert.False(CubicBezierEasingLibrary.TryParseName("  ", out _));
    }

    [Fact]
    public void InvalidControlPointsAreRejectedByTheValidator()
    {
        Assert.True(CubicBezierEasingLibrary.IsValidCurve(0, 0, 1, 1));
        // y is allowed outside 0–1: overshoot is not invalid.
        Assert.True(CubicBezierEasingLibrary.IsValidCurve(0.34, 1.56, 0.64, 1));
        Assert.True(CubicBezierEasingLibrary.IsValidCurve(0.68, -0.55, 0.27, 1.55));

        Assert.False(CubicBezierEasingLibrary.IsValidCurve(-0.01, 0, 0.5, 1));
        Assert.False(CubicBezierEasingLibrary.IsValidCurve(0.5, 0, 1.01, 1));
        Assert.False(CubicBezierEasingLibrary.IsValidCurve(double.NaN, 0, 0.5, 1));
        Assert.False(CubicBezierEasingLibrary.IsValidCurve(0.5, double.NaN, 0.5, 1));
        Assert.False(CubicBezierEasingLibrary.IsValidCurve(0.5, 0, 0.5, double.PositiveInfinity));

        // The pure evaluator still answers with a finite value for a curve the edit layer refuses.
        foreach (double handle in new[] { -0.5, 1.5, double.NaN, double.PositiveInfinity })
        {
            double eased = CubicBezierEasingLibrary.EvaluateCubicBezier(0.5, handle, 0, 0.5, 1);
            Assert.True(double.IsFinite(eased));
            Assert.InRange(eased, 0, 1);
        }
    }

    // ---- document edit ----

    [Fact]
    public void ApplyWritesOneKeyPerFrameAndKeepsExactEndpoints()
    {
        var document = Scene(out var layerId);
        Assert.True(CubicBezierEasingLibrary.ApplyBezierBetweenKeys(document, layerId, AnimationProperty.PositionX,
            startFrame: 10, endFrame: 34, startValue: 100, endValue: 400, x1: 0.42, y1: 0, x2: 0.58, y2: 1));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        var keys = Track(document, layerId).Keys(AnimationProperty.PositionX);
        // The two authored keys outside the window survive, and the window holds one key per frame.
        Assert.Equal(27, keys.Count);
        Assert.Equal(0, keys[0].Frame);
        Assert.Equal(100, keys[0].Value, 12);
        Assert.Equal(60, keys[^1].Frame);
        Assert.Equal(400, keys[^1].Value, 12);
        Assert.Equal(Enumerable.Range(10, 25), keys.Skip(1).Take(25).Select(key => key.Frame));
        Assert.All(keys.Skip(1).Take(25), key => Assert.Equal("linear", key.Interpolation));

        // Both ends carry the caller's exact value, and the symmetric ease is halfway at the midpoint.
        Assert.Equal(100, keys[1].Value, 12);
        Assert.Equal(400, keys[^2].Value, 12);
        Assert.Equal(250, keys.Single(key => key.Frame == 22).Value, 9);

        // An ease-in-out never goes backwards.
        double previous = keys[1].Value;
        foreach (var key in keys.Skip(2).Take(24))
        {
            Assert.True(key.Value >= previous - 1e-12, $"the curve went backwards on frame {key.Frame}");
            previous = key.Value;
        }
    }

    [Fact]
    public void AuthoredKeysInsideTheSegmentAreReplacedRatherThanDuplicated()
    {
        var document = Scene(out var layerId);
        Assert.True(CubicBezierEasingLibrary.ApplyBezierBetweenKeys(document, layerId, AnimationProperty.PositionX,
            0, 60, 100, 400, 0, 0, 1, 1));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        var keys = Track(document, layerId).Keys(AnimationProperty.PositionX);
        // The authored 0 and 60 keys are the segment's own endpoints now, not additional keys.
        Assert.Equal(61, keys.Count);
        Assert.Single(keys, key => key.Frame == 60);
        Assert.Equal(100, keys[0].Value, 12);
        Assert.Equal(400, keys[^1].Value, 12);
        Assert.Equal(250, keys.Single(key => key.Frame == 30).Value, 9);
    }

    [Fact]
    public void ApplyIsExactlyOneUndoStep()
    {
        var document = Scene(out var layerId);
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);
        Guid history = document.CurrentHistoryId;

        Assert.True(CubicBezierEasingLibrary.ApplyBezierBetweenKeys(document, layerId, AnimationProperty.PositionX,
            10, 34, 100, 400, 0.42, 0, 0.58, 1));
        Assert.NotEqual(history, document.CurrentHistoryId);
        Assert.NotEqual(before, ManifestJson.Serialize(document.Snapshot.Manifest));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        Assert.True(document.Undo());
        Assert.Equal(history, document.CurrentHistoryId);
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
    }

    [Fact]
    public void AnOvershootPresetPassesTheEndValueInsideTheSegment()
    {
        var document = Scene(out var layerId);
        Assert.True(CubicBezierEasingLibrary.ApplyPresetBetweenKeys(document, layerId, AnimationProperty.PositionX,
            10, 50, 100, 400, BezierPreset.OvershootBack));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        var keys = Track(document, layerId).Keys(AnimationProperty.PositionX)
            .Where(key => key.Frame is >= 10 and <= 50).ToArray();
        Assert.Equal(41, keys.Length);
        Assert.Equal(100, keys[0].Value, 12);
        Assert.Equal(400, keys[^1].Value, 12);
        Assert.True(keys.Max(key => key.Value) > 400, "the overshoot never passed the end value");
        Assert.True(keys.Max(key => key.Value) > 420, "the overshoot was too small to read");
    }

    [Fact]
    public void OpacityOvershootIsClampedToThePropertyRange()
    {
        var document = Scene(out var layerId);
        var curve = CubicBezierEasingLibrary.GetPresetControlPoints(BezierPreset.OvershootBack);
        Assert.True(CubicBezierEasingLibrary.ApplyBezierBetweenKeys(document, layerId, AnimationProperty.Opacity,
            0, 24, 0, 1, curve.X1, curve.Y1, curve.X2, curve.Y2));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        var keys = Track(document, layerId).Keys(AnimationProperty.Opacity);
        Assert.Equal(25, keys.Count);
        Assert.All(keys, key => Assert.InRange(key.Value, 0, 1));
        Assert.Equal(0, keys[0].Value, 12);
        Assert.Equal(1, keys[^1].Value, 12);
    }

    [Fact]
    public void PresetOverloadMatchesItsRawControlPoints()
    {
        var byPreset = Scene(out var firstId);
        var byValues = Scene(out var secondId);

        Assert.True(CubicBezierEasingLibrary.ApplyPresetBetweenKeys(byPreset, firstId, AnimationProperty.PositionY,
            8, 44, 20, 220, BezierPreset.SnappyWhip));
        var curve = CubicBezierEasingLibrary.GetPresetControlPoints(BezierPreset.SnappyWhip);
        Assert.True(CubicBezierEasingLibrary.ApplyBezierBetweenKeys(byValues, secondId, AnimationProperty.PositionY,
            8, 44, 20, 220, curve.X1, curve.Y1, curve.X2, curve.Y2));

        Assert.Equal(Fingerprint(Track(byPreset, firstId)), Fingerprint(Track(byValues, secondId)));
        ProjectValidator.Validate(byPreset.Snapshot.Manifest);
        ProjectValidator.Validate(byValues.Snapshot.Manifest);
    }

    [Fact]
    public void AWindowPastTheTimelineEndGrowsTheTimeline()
    {
        var document = Scene(out var layerId);
        Assert.True(CubicBezierEasingLibrary.ApplyBezierBetweenKeys(document, layerId, AnimationProperty.PositionX,
            10, 130, 100, 400, 0, 0, 1, 1));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        var timeline = document.Snapshot.Manifest.Timeline!;
        Assert.Equal(131, timeline.DurationFrames);
        var track = Track(document, layerId);
        Assert.Equal(131, track.OutFrame);
        Assert.Equal(130, track.PositionX[^1].Frame);
        Assert.Equal(400, track.PositionX[^1].Value, 12);
    }

    [Fact]
    public void AProjectWithoutATimelineGetsTheDefaultOne()
    {
        var document = EditorDocument.Create(64, 48);
        Guid layerId = document.Snapshot.Manifest.Layers[0].Id;
        Assert.True(CubicBezierEasingLibrary.ApplyBezierBetweenKeys(document, layerId, AnimationProperty.Opacity,
            0, 24, 0, 1, 0.42, 0, 0.58, 1));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        var timeline = document.Snapshot.Manifest.Timeline;
        Assert.NotNull(timeline);
        Assert.Equal(CubicBezierEasingLibrary.FallbackDurationFrames, timeline!.DurationFrames);
        Assert.Equal(CubicBezierEasingLibrary.DefaultFramesPerSecond, timeline.FramesPerSecond);
        Assert.Equal(25, Track(document, layerId).Opacity.Count);
    }

    [Fact]
    public void MalformedRequestsAreRefusedWithoutTouchingTheDocument()
    {
        var document = Scene(out var layerId);
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);
        Guid history = document.CurrentHistoryId;

        Assert.Throws<ArgumentNullException>(() => CubicBezierEasingLibrary.ApplyBezierBetweenKeys(null!,
            layerId, AnimationProperty.PositionX, 0, 24, 0, 1, 0.42, 0, 0.58, 1));

        // x handles outside 0–1, and handles that are not numbers at all.
        Assert.False(Apply(document, layerId, AnimationProperty.PositionX, x1: -0.01));
        Assert.False(Apply(document, layerId, AnimationProperty.PositionX, x1: 1.01));
        Assert.False(Apply(document, layerId, AnimationProperty.PositionX, x2: -0.5));
        Assert.False(Apply(document, layerId, AnimationProperty.PositionX, x2: 1.5));
        Assert.False(Apply(document, layerId, AnimationProperty.PositionX, y1: double.NaN));
        Assert.False(Apply(document, layerId, AnimationProperty.PositionX, y2: double.PositiveInfinity));

        // The window has to exist, be ordered and fit the engine's ceiling.
        Assert.False(Apply(document, layerId, AnimationProperty.PositionX, startFrame: -1));
        Assert.False(Apply(document, layerId, AnimationProperty.PositionX, startFrame: 20, endFrame: 20));
        Assert.False(Apply(document, layerId, AnimationProperty.PositionX, startFrame: 20, endFrame: 10));
        Assert.False(Apply(document, layerId, AnimationProperty.PositionX, endFrame: ProjectTimeline.MaxFrames));

        // Values have to be valid for the property.
        Assert.False(Apply(document, layerId, AnimationProperty.Opacity, startValue: 2));
        Assert.False(Apply(document, layerId, AnimationProperty.Opacity, endValue: -1));
        Assert.False(Apply(document, layerId, AnimationProperty.ScaleX, startValue: 0));
        Assert.False(Apply(document, layerId, AnimationProperty.Perspective, startValue: 50, endValue: 400));
        Assert.False(Apply(document, layerId, AnimationProperty.RotateX, startValue: -90, endValue: 0));

        // The layer has to exist and carry the property.
        Assert.False(Apply(document, Guid.Empty, AnimationProperty.PositionX));
        Assert.False(Apply(document, Guid.NewGuid(), AnimationProperty.PositionX));

        // A folder carries no placement, and a plain layer has no creative effect to animate.
        var grouped = Scene(out var groupedId);
        var folder = grouped.GroupLayers(groupedId);
        Assert.NotNull(folder);
        Assert.False(Apply(grouped, folder!.Id, AnimationProperty.PositionX));

        var adjusted = Scene(out var adjustedId);
        var adjustment = adjusted.AddAdjustment(AdjustmentKind.GaussianBlur);
        Assert.False(Apply(adjusted, adjustment.Id, AnimationProperty.EffectAmount));

        // A locked position refuses a transform curve.
        Assert.True(document.SetLayerLocks(layerId, LayerLocks.Position));
        Assert.False(Apply(document, layerId, AnimationProperty.PositionX));

        // A window longer than the engine rewrites is refused rather than silently clamped.
        var longScene = EditorDocument.Create(32, 24);
        Assert.True(longScene.SetAnimationSettings(CubicBezierEasingLibrary.MaxCurveFrames + 100, Fps, true));
        Guid longId = longScene.Snapshot.Manifest.Layers[0].Id;
        Assert.False(Apply(longScene, longId, AnimationProperty.PositionX,
            startFrame: 0, endFrame: CubicBezierEasingLibrary.MaxCurveFrames + 1));

        // Nothing above published a history step or changed a byte.
        Assert.Equal(history, document.CurrentHistoryId);
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));

        // The same call succeeds once the handles, values and window are in range.
        Assert.True(document.SetLayerLocks(layerId, LayerLocks.None));
        Assert.True(Apply(document, layerId, AnimationProperty.PositionX));
        ProjectValidator.Validate(document.Snapshot.Manifest);
    }

    [Fact]
    public void AWindowAtTheLimitStillFitsTheKeyframeCeiling()
    {
        var document = EditorDocument.Create(32, 24);
        Assert.True(document.SetAnimationSettings(CubicBezierEasingLibrary.MaxCurveFrames + 10, Fps, true));
        Guid layerId = document.Snapshot.Manifest.Layers[0].Id;

        Assert.True(Apply(document, layerId, AnimationProperty.Opacity,
            startFrame: 0, endFrame: CubicBezierEasingLibrary.MaxCurveFrames, startValue: 0, endValue: 1));
        var keys = Track(document, layerId).Keys(AnimationProperty.Opacity);
        Assert.Equal(CubicBezierEasingLibrary.MaxCurveFrames + 1, keys.Count);
        Assert.Equal(0, keys[0].Value, 12);
        Assert.Equal(1, keys[^1].Value, 12);
        ProjectValidator.Validate(document.Snapshot.Manifest);
    }

    // ---- fixtures ----

    /// <summary>A 120-frame document with a 0→60 position ramp and room to stamp a segment over it.</summary>
    private static EditorDocument Scene(out Guid layerId)
    {
        var document = EditorDocument.Create(64, 48);
        Assert.True(document.SetAnimationSettings(120, Fps, true));
        layerId = document.Snapshot.Manifest.Layers[0].Id;
        Assert.True(document.SetAnimationKeys(layerId, 0,
            new Dictionary<AnimationProperty, double> { [AnimationProperty.PositionX] = 100, [AnimationProperty.PositionY] = 20 },
            "linear"));
        Assert.True(document.SetAnimationKeys(layerId, 60,
            new Dictionary<AnimationProperty, double> { [AnimationProperty.PositionX] = 400, [AnimationProperty.PositionY] = 220 },
            "linear"));
        return document;
    }

    private static bool Apply(EditorDocument document, Guid layerId, AnimationProperty property,
        int startFrame = 10, int endFrame = 34, double startValue = 100, double endValue = 400,
        double x1 = 0.42, double y1 = 0, double x2 = 0.58, double y2 = 1) =>
        CubicBezierEasingLibrary.ApplyBezierBetweenKeys(document, layerId, property, startFrame, endFrame,
            startValue, endValue, x1, y1, x2, y2);

    /// <summary>The highest y the preset reaches over a dense sampling of the unit interval.</summary>
    private static double SampleMaximum(BezierPreset preset) =>
        Enumerable.Range(0, 1_001).Max(i => CubicBezierEasingLibrary.EvaluatePreset(i / 1_000.0, preset));

    /// <summary>The lowest y the preset reaches over a dense sampling of the unit interval.</summary>
    private static double SampleMinimum(BezierPreset preset) =>
        Enumerable.Range(0, 1_001).Min(i => CubicBezierEasingLibrary.EvaluatePreset(i / 1_000.0, preset));

    private static LayerAnimationTrack Track(EditorDocument document, Guid layerId) =>
        document.Snapshot.Manifest.Timeline?.Tracks.SingleOrDefault(track => track.LayerId == layerId)
        ?? throw new InvalidOperationException("The curve segment should have written a track.");

    private static string Fingerprint(LayerAnimationTrack track) => string.Join("|",
        new[] { track.PositionX, track.PositionY, track.Opacity }
            .Select(keys => string.Join(";", keys.Select(key => $"{key.Frame}:{key.Value:R}:{key.Interpolation}"))));

    /// <summary>
    /// An independent, deliberately naive solve of the same curve: pure bisection with far more
    /// iterations than the library uses, so it can referee the Newton-and-bisection solver.
    /// </summary>
    private static double ReferenceBisection(double x, double x1, double y1, double x2, double y2)
    {
        if (x <= 0) return 0;
        if (x >= 1) return 1;
        double low = 0, high = 1;
        for (int i = 0; i < 120; i++)
        {
            double middle = (low + high) / 2;
            if (ReferenceComponent(middle, x1, x2) < x) low = middle;
            else high = middle;
        }
        return ReferenceComponent((low + high) / 2, y1, y2);
    }

    private static double ReferenceComponent(double parameter, double first, double second)
    {
        double inverse = 1 - parameter;
        return 3 * inverse * inverse * parameter * first
            + 3 * inverse * parameter * parameter * second
            + parameter * parameter * parameter;
    }
}
