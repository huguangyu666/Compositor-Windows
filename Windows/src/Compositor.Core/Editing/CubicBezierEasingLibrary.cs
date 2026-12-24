namespace Compositor.Core;

/// <summary>
/// The classic After Effects velocity curves, each one a normalized cubic-bezier timing function
/// with fixed endpoints at (0, 0) and (1, 1). The two inner control points carry the whole shape:
/// the x coordinates say when the move happens and the y coordinates say how far it has traveled.
/// A y outside 0–1 is the deliberate overshoot (or anticipation) that makes a landing snap, which
/// is why the solver never clamps y — only x, where a value outside 0–1 would fold the clock.
/// </summary>
public enum BezierPreset
{
    /// <summary>
    /// The straight line: constant speed from the first pose to the last. Every other preset is
    /// measured against this one, and it is the only curve whose output is exactly the input.
    /// </summary>
    Linear,

    /// <summary>
    /// Slow out of the head and fastest at the tail: a move that gathers momentum, the default for
    /// an object that starts from rest and settles under a heavier force at the end of its travel.
    /// </summary>
    EaseIn,

    /// <summary>
    /// Fast out of the head and slow into the tail: the workhorse entrance ease that lets the eye
    /// catch the move before it lands.
    /// </summary>
    EaseOut,

    /// <summary>
    /// Slow at both ends and quick through the middle: a complete move that starts and stops
    /// softly, the standard camera push or title glide.
    /// </summary>
    EaseInOut,

    /// <summary>
    /// A hard exponential S: the head creeps for most of the window, the middle races and the tail
    /// settles almost still. Denser than <see cref="EaseInOut"/> at both ends.
    /// </summary>
    ExponentialInOut,

    /// <summary>
    /// A long, readable slow-motion settle: gentle acceleration, a leisurely middle and an
    /// extremely soft landing. The AE default for a slow push or a drifting logo.
    /// </summary>
    SlowMoEase,

    /// <summary>
    /// Snaps out of the head at nearly full speed and keeps most of that speed until it lands:
    /// the whip that makes a cut feel like a hit.
    /// </summary>
    SnappyWhip,

    /// <summary>
    /// Hangs almost still, then accelerates into the tail and hits the last pose at full speed.
    /// The velocity graph of a heavy object falling under gravity.
    /// </summary>
    HeavyLand,

    /// <summary>
    /// Travels past the end value, then comes back and settles exactly on it. The classic pop or
    /// squash-and-stretch landing; y reaches about 1.08 at the halfway frame.
    /// </summary>
    OvershootBack,

    /// <summary>
    /// Pulls backwards before it moves forwards: a negative y at the head is the wind-up of a
    /// throw, a jump or a punch. Lands exactly on the end value.
    /// </summary>
    Anticipation,

    /// <summary>
    /// Overshoots on both sides of the straight line, dipping under the start and springing past
    /// the end before settling. The elastic, rubber-band settle.
    /// </summary>
    RubberBand,

    /// <summary>
    /// Reaches most of its travel in the first few percent of the window, then spends the rest of
    /// the time decelerating into place: the snap of an impact that arrives before the eye does.
    /// </summary>
    PunchIn,
}

/// <summary>
/// The two inner control points of a normalized cubic-bezier easing curve. The outer points are
/// fixed at (0, 0) and (1, 1), exactly like the CSS <c>cubic-bezier()</c> timing function, so four
/// numbers describe the whole curve.
/// </summary>
/// <param name="X1">Horizontal handle of the first control point, inside 0–1.</param>
/// <param name="Y1">Vertical handle of the first control point; outside 0–1 is an overshoot.</param>
/// <param name="X2">Horizontal handle of the second control point, inside 0–1.</param>
/// <param name="Y2">Vertical handle of the second control point; outside 0–1 is an overshoot.</param>
public readonly record struct BezierControlPoints(double X1, double Y1, double X2, double Y2);

/// <summary>
/// An exact After Effects style cubic-bezier speed curve solver and the twelve classic velocity
/// presets, plus the timeline edit that stamps one segment of such a curve onto a layer's keyframe
/// track.
/// <para>
/// <see cref="EvaluateCubicBezier"/> is pure math: for a normalized time <c>t</c> it inverts the
/// curve's x component with Newton's method and falls back to bisection when the derivative is too
/// flat to trust, so the answer is always within <c>1e-6</c> of the true curve. Only x is clamped to
/// 0–1; y is left alone, because <see cref="BezierPreset.OvershootBack"/>,
/// <see cref="BezierPreset.Anticipation"/> and <see cref="BezierPreset.RubberBand"/> exist precisely
/// to leave the unit range.
/// </para>
/// <para>
/// <see cref="ApplyBezierBetweenKeys"/> writes one sampled key per frame of a segment. That makes
/// the curve exact under the linear interpolation the editor already evaluates, instead of relying
/// on the two-key "smooth" interpolation, which only knows one symmetric ease. The sampled values
/// are clamped to the property's own valid range (opacity never leaves 0–1, scale never reaches
/// zero), every write happens in one automation draft and the whole segment lands as a single Undo.
/// </para>
/// </summary>
public static class CubicBezierEasingLibrary
{
    /// <summary>
    /// Longest segment a single call will stamp, in frames. Two thousand frames is over a minute at
    /// 24 fps and keeps the written keys well inside <see cref="ProjectTimeline.MaxKeyframes"/>.
    /// </summary>
    public const int MaxCurveFrames = 2_000;

    /// <summary>Timeline length a curve creates when the document has no timeline yet.</summary>
    public const int FallbackDurationFrames = 120;

    /// <summary>Frame rate a curve assumes when the document has no timeline yet.</summary>
    public const int DefaultFramesPerSecond = 24;

    private static readonly BezierPreset[] AllPresets = Enum.GetValues<BezierPreset>();

    private static readonly AnimationProperty[] AllProperties = Enum.GetValues<AnimationProperty>();

    // ------------------------------------------------------------------ pure curve

    /// <summary>
    /// Evaluates a normalized cubic-bezier easing curve: the y of the curve whose x equals
    /// <paramref name="t"/>, with endpoints fixed at (0, 0) and (1, 1). Pure math — no document, no
    /// state and no exceptions — so a curve can be checked frame by frame and reused by any caller
    /// that samples a segment itself.
    /// </summary>
    /// <param name="t">Normalized time through the segment, 0 at the start and 1 at the end.</param>
    /// <param name="x1">First control point x, expected inside 0–1. It is clamped, because an x
    /// outside that range folds the clock back on itself and makes the inverse ambiguous.</param>
    /// <param name="y1">First control point y. Values outside 0–1 are kept: that is the overshoot.</param>
    /// <param name="x2">Second control point x, expected inside 0–1 and clamped like <paramref name="x1"/>.</param>
    /// <param name="y2">Second control point y, kept exactly as passed.</param>
    /// <returns>
    /// The eased value: exactly 0 at <paramref name="t"/> 0 and exactly 1 at 1, otherwise within
    /// <c>1e-6</c> of the true curve. It can leave 0–1 whenever a y control point does.
    /// </returns>
    public static double EvaluateCubicBezier(double t, double x1, double y1, double x2, double y2)
    {
        // A non-finite time has no meaningful interior and a non-finite handle has no curve at all;
        // both fall back to the identity so a caller never sees NaN from pure sampling.
        if (double.IsNaN(t)) return 0;
        if (double.IsPositiveInfinity(t)) return 1;
        if (double.IsNegativeInfinity(t)) return 0;
        if (t <= 0) return 0;
        if (t >= 1) return 1;
        if (!double.IsFinite(x1) || !double.IsFinite(y1) || !double.IsFinite(x2) || !double.IsFinite(y2)) return t;

        // The inner x handles must stay inside the unit interval: outside it the x component stops
        // being monotone, the inverse has more than one answer and a timing function stops meaning
        // anything. y is deliberately untouched so overshoot and anticipation survive.
        x1 = Clamp01(x1);
        x2 = Clamp01(x2);
        return BezierComponent(SolveCurveParameter(t, x1, x2), y1, y2);
    }

    /// <summary>Evaluates one of the twelve named presets at a normalized time.</summary>
    /// <param name="t">Normalized time through the segment, 0 at the start and 1 at the end.</param>
    /// <param name="preset">The velocity curve; an undefined value is treated as <see cref="BezierPreset.EaseInOut"/>.</param>
    public static double EvaluatePreset(double t, BezierPreset preset)
    {
        var curve = GetPresetControlPoints(preset);
        return EvaluateCubicBezier(t, curve.X1, curve.Y1, curve.X2, curve.Y2);
    }

    /// <summary>
    /// The four control numbers of a named preset. The x values are always inside 0–1; a y outside
    /// that range is intentional on the overshoot, anticipation and rubber-band presets.
    /// </summary>
    /// <param name="preset">The preset; an undefined value returns the <see cref="BezierPreset.EaseInOut"/> curve.</param>
    public static BezierControlPoints GetPresetControlPoints(BezierPreset preset) => preset switch
    {
        BezierPreset.Linear => new(0, 0, 1, 1),
        BezierPreset.EaseIn => new(0.42, 0, 1, 1),
        BezierPreset.EaseOut => new(0, 0, 0.58, 1),
        BezierPreset.EaseInOut => new(0.42, 0, 0.58, 1),
        BezierPreset.ExponentialInOut => new(0.87, 0, 0.13, 1),
        BezierPreset.SlowMoEase => new(0.35, 0, 0.65, 1),
        BezierPreset.SnappyWhip => new(0.1, 0.9, 0.2, 1),
        BezierPreset.HeavyLand => new(0.7, 0, 1, 0.55),
        BezierPreset.OvershootBack => new(0.34, 1.56, 0.64, 1),
        BezierPreset.Anticipation => new(0.6, -0.28, 0.735, 0.045),
        BezierPreset.RubberBand => new(0.68, -0.55, 0.27, 1.55),
        BezierPreset.PunchIn => new(0.05, 1, 0.3, 1),
        _ => new(0.42, 0, 0.58, 1),
    };

    /// <summary>
    /// Whether four numbers form a usable normalized cubic-bezier timing function: every value is
    /// finite and both x handles are inside 0–1. y is not range-checked, because overshoot is the
    /// point of the feature.
    /// </summary>
    public static bool IsValidCurve(double x1, double y1, double x2, double y2) =>
        double.IsFinite(x1) && double.IsFinite(y1) && double.IsFinite(x2) && double.IsFinite(y2)
        && x1 is >= 0 and <= 1 && x2 is >= 0 and <= 1;

    // ------------------------------------------------------------------ document edit

    /// <summary>
    /// Stamps one segment of a cubic-bezier curve onto one animated property of one layer: a key on
    /// every frame from <paramref name="startFrame"/> through <paramref name="endFrame"/> whose value
    /// walks from <paramref name="startValue"/> to <paramref name="endValue"/> along the curve.
    /// <para>
    /// The sampled keys use linear interpolation, so the editor's existing evaluator reproduces the
    /// curve exactly between frames instead of approximating it. Keys the layer already had inside
    /// the segment are replaced; keys outside it, every other property, the clip and the pixels are
    /// untouched. The whole segment is written in one detached automation draft and published as a
    /// single history step, so a refusal changes nothing and one <c>Undo()</c> restores the document
    /// exactly.
    /// </para>
    /// <para>
    /// A segment past the current timeline end grows the timeline instead of being clipped, and a
    /// project with no timeline at all gets the default 120-frame, 24 fps one. Sampled values are
    /// clamped to what the property can hold (opacity stays inside 0–1, scale above zero), so even an
    /// overshoot curve always passes <see cref="ProjectValidator.Validate"/>.
    /// </para>
    /// </summary>
    /// <param name="document">The open document; nothing is published when the request is refused.</param>
    /// <param name="layerId">The layer whose track receives the segment.</param>
    /// <param name="property">The animated property to stamp.</param>
    /// <param name="startFrame">First timeline frame of the segment, inclusive.</param>
    /// <param name="endFrame">Last timeline frame of the segment, inclusive and strictly after the start.</param>
    /// <param name="startValue">Value on <paramref name="startFrame"/>; must be valid for the property.</param>
    /// <param name="endValue">Value on <paramref name="endFrame"/>; must be valid for the property.</param>
    /// <param name="x1">First handle x, inside 0–1.</param>
    /// <param name="y1">First handle y; outside 0–1 is an overshoot.</param>
    /// <param name="x2">Second handle x, inside 0–1.</param>
    /// <param name="y2">Second handle y; outside 0–1 is an overshoot.</param>
    /// <returns>
    /// <see langword="true"/> when the segment was committed as one history step;
    /// <see langword="false"/> when the layer, property, window, values or handles cannot be used, in
    /// which case the document is unchanged.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is null.</exception>
    public static bool ApplyBezierBetweenKeys(EditorDocument doc, Guid layerId, AnimationProperty property,
        int startFrame, int endFrame, double startValue, double endValue,
        double x1, double y1, double x2, double y2)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!Enum.IsDefined(property) || !IsValidCurve(x1, y1, x2, y2)) return false;
        if (startFrame < 0 || endFrame <= startFrame || endFrame - startFrame > MaxCurveFrames) return false;
        if (endFrame >= ProjectTimeline.MaxFrames) return false;
        if (!ProjectTimeline.ValidValue(property, startValue) || !ProjectTimeline.ValidValue(property, endValue)) return false;
        if (!doc.CanEditLayer(layerId, LocksFor(property)) || !doc.CanEditLayer(layerId, LayerLocks.None)) return false;

        var manifest = doc.Snapshot.Manifest;
        if (manifest.Layers.FirstOrDefault(layer => layer.Id == layerId) is not { } layer
            || !ProjectTimeline.Supports(layer, property)) return false;

        var timeline = manifest.Timeline;
        var track = timeline?.Tracks.FirstOrDefault(candidate => candidate.LayerId == layerId);
        int offset = track?.ContentOffsetFrames is { } content ? content - track.InFrame : 0;
        int firstKey = startFrame + offset, lastKey = endFrame + offset;
        if (firstKey < 0 || lastKey >= ProjectTimeline.MaxFrames) return false;
        if (timeline is not null && !FitsKeyframeBudget(timeline, layerId, property, firstKey, lastKey)) return false;

        // Sampling happens before the draft opens so a value the property cannot hold never reaches
        // the validator: the caller gets false and an untouched document instead of a half-write.
        int frames = endFrame - startFrame + 1;
        var values = new double[frames];
        for (int i = 0; i < frames; i++)
        {
            double progress = i / (double)(frames - 1);
            double value = startValue + (endValue - startValue) * EvaluateCubicBezier(progress, x1, y1, x2, y2);
            values[i] = ClampToPropertyRange(property, value);
        }
        values[0] = startValue;
        values[^1] = endValue;

        bool ok = true;
        try
        {
            var edit = doc.PrepareAutomation(draft =>
            {
                var draftManifest = draft.Snapshot.Manifest;
                var draftTimeline = draftManifest.Timeline;
                if (draftTimeline is null)
                {
                    draftTimeline = new ProjectTimeline
                    {
                        DurationFrames = Math.Max(FallbackDurationFrames, endFrame + 1),
                        FramesPerSecond = DefaultFramesPerSecond,
                        Loop = true,
                    };
                    draftManifest.Timeline = draftTimeline;
                }
                else if (draftTimeline.DurationFrames <= endFrame)
                {
                    int previousDuration = draftTimeline.DurationFrames;
                    draftTimeline.DurationFrames = endFrame + 1;
                    // A clip that filled the old canvas keeps filling the grown one; a deliberate
                    // short clip keeps the length its author gave it.
                    foreach (var existing in draftTimeline.Tracks)
                        if (existing.Media is null && existing.OutFrame == previousDuration)
                            existing.OutFrame = draftTimeline.DurationFrames;
                }

                var draftTrack = draftTimeline.Tracks.FirstOrDefault(candidate => candidate.LayerId == layerId);
                if (draftTrack is null)
                {
                    draftTrack = new LayerAnimationTrack
                    {
                        LayerId = layerId,
                        InFrame = 0,
                        OutFrame = draftTimeline.DurationFrames,
                    };
                    draftTimeline.Tracks.Add(draftTrack);
                }
                int draftOffset = draftTrack.ContentOffsetFrames is { } draftContent ? draftContent - draftTrack.InFrame : 0;
                int draftFirst = startFrame + draftOffset, draftLast = endFrame + draftOffset;
                if (draftFirst < 0 || draftLast >= (draftTrack.ContentOffsetFrames is null
                    ? draftTimeline.DurationFrames : ProjectTimeline.MaxFrames))
                {
                    ok = false;
                    return;
                }

                var keys = draftTrack.Keys(property);
                keys.RemoveAll(key => key.Frame >= draftFirst && key.Frame <= draftLast);
                for (int i = 0; i < values.Length; i++)
                    keys.Add(new AnimationKeyframe { Frame = draftFirst + i, Value = values[i], Interpolation = "linear" });
                keys.Sort(static (left, right) => left.Frame.CompareTo(right.Frame));

                draftManifest.ActiveLayerId = layerId;
                draftManifest.Version = Math.Max(draftManifest.Version, 12);
                if (property == AnimationProperty.EffectAmount)
                    draftManifest.Version = Math.Max(draftManifest.Version, 17);
            }, "BezierCurve");

            return ok && edit.Commit();
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or ProjectFormatException)
        {
            return false;
        }
    }

    /// <summary>
    /// <see cref="ApplyBezierBetweenKeys"/> using one of the twelve named presets. The preset's four
    /// control numbers are passed through unchanged, so this is exactly the same edit.
    /// </summary>
    public static bool ApplyPresetBetweenKeys(EditorDocument doc, Guid layerId, AnimationProperty property,
        int startFrame, int endFrame, double startValue, double endValue, BezierPreset preset)
    {
        if (!Enum.IsDefined(preset)) return false;
        var curve = GetPresetControlPoints(preset);
        return ApplyBezierBetweenKeys(doc, layerId, property, startFrame, endFrame, startValue, endValue,
            curve.X1, curve.Y1, curve.X2, curve.Y2);
    }

    // ------------------------------------------------------------------ names

    /// <summary>The tool-safe name of a preset: <c>snappyWhip</c> rather than <c>SnappyWhip</c>.</summary>
    public static string Name(BezierPreset preset) => preset switch
    {
        BezierPreset.Linear => "linear",
        BezierPreset.EaseIn => "easeIn",
        BezierPreset.EaseOut => "easeOut",
        BezierPreset.EaseInOut => "easeInOut",
        BezierPreset.ExponentialInOut => "exponentialInOut",
        BezierPreset.SlowMoEase => "slowMoEase",
        BezierPreset.SnappyWhip => "snappyWhip",
        BezierPreset.HeavyLand => "heavyLand",
        BezierPreset.OvershootBack => "overshootBack",
        BezierPreset.Anticipation => "anticipation",
        BezierPreset.RubberBand => "rubberBand",
        BezierPreset.PunchIn => "punchIn",
        _ => "easeInOut",
    };

    /// <summary>
    /// Reads a preset from a tool call or a saved preset: the tool name, the member name and the
    /// spellings with spaces, hyphens or underscores between words are accepted.
    /// </summary>
    public static bool TryParseName(string? name, out BezierPreset preset)
    {
        preset = default;
        string? text = name?.Trim();
        if (string.IsNullOrEmpty(text)) return false;
        foreach (var candidate in AllPresets)
        {
            if (string.Equals(Name(candidate), text, StringComparison.OrdinalIgnoreCase)
                || string.Equals(candidate.ToString(), text, StringComparison.OrdinalIgnoreCase))
            {
                preset = candidate;
                return true;
            }
        }
        string compact = text.Replace("-", "", StringComparison.Ordinal)
            .Replace("_", "", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal);
        if (compact.Length == text.Length) return false;
        foreach (var candidate in AllPresets)
        {
            if (string.Equals(Name(candidate), compact, StringComparison.OrdinalIgnoreCase)
                || string.Equals(candidate.ToString(), compact, StringComparison.OrdinalIgnoreCase))
            {
                preset = candidate;
                return true;
            }
        }
        return false;
    }

    // ------------------------------------------------------------------ solver

    /// <summary>
    /// Finds the curve parameter whose x component equals <paramref name="x"/>. Eight Newton steps
    /// converge in the well-conditioned middle of the curve; the bisection fallback handles the flat
    /// heads of an ease-in, where the derivative approaches zero and Newton would step outside the
    /// interval. x1/x2 are inside 0–1, so the x component is monotone and the root is bracketed.
    /// </summary>
    private static double SolveCurveParameter(double x, double x1, double x2)
    {
        const double tolerance = 1e-7;
        double low = 0, high = 1, parameter = x;
        for (int i = 0; i < 8; i++)
        {
            double value = BezierComponent(parameter, x1, x2) - x;
            if (Math.Abs(value) <= tolerance) return parameter;
            double slope = BezierSlope(parameter, x1, x2);
            if (slope < 1e-6) break;
            double next = parameter - value / slope;
            if (!(next > low && next < high)) break;
            parameter = next;
        }

        for (int i = 0; i < 60; i++)
        {
            double middle = (low + high) / 2;
            double value = BezierComponent(middle, x1, x2) - x;
            if (Math.Abs(value) <= 1e-12) return middle;
            if (value > 0) high = middle; else low = middle;
        }
        return (low + high) / 2;
    }

    /// <summary>One component of the cubic bezier between 0 and 1 with two inner controls.</summary>
    private static double BezierComponent(double parameter, double first, double second)
    {
        double inverse = 1 - parameter;
        return 3 * inverse * inverse * parameter * first
            + 3 * inverse * parameter * parameter * second
            + parameter * parameter * parameter;
    }

    /// <summary>Derivative of <see cref="BezierComponent"/> with respect to the curve parameter.</summary>
    private static double BezierSlope(double parameter, double first, double second)
    {
        double inverse = 1 - parameter;
        return 3 * inverse * inverse * first
            + 6 * inverse * parameter * (second - first)
            + 3 * parameter * parameter * (1 - second);
    }

    private static double Clamp01(double value) => value <= 0 ? 0 : value >= 1 ? 1 : value;

    // ------------------------------------------------------------------ properties and budget

    /// <summary>The lock a property edit has to clear: opacity is free, pixels gate creative effects.</summary>
    private static LayerLocks LocksFor(AnimationProperty property) => property switch
    {
        AnimationProperty.Opacity => LayerLocks.None,
        AnimationProperty.EffectAmount => LayerLocks.Pixels,
        _ => LayerLocks.Position,
    };

    /// <summary>
    /// Clamps a sampled value to the range the timeline validates for the property, so an overshoot
    /// curve on opacity reads as a fast settle at 1 instead of an invalid key.
    /// </summary>
    private static double ClampToPropertyRange(AnimationProperty property, double value) => property switch
    {
        AnimationProperty.PositionX or AnimationProperty.PositionY or AnimationProperty.Rotation =>
            Math.Clamp(value, -1_000_000, 1_000_000),
        AnimationProperty.RotateX or AnimationProperty.RotateY => Math.Clamp(value, -85, 85),
        AnimationProperty.Perspective => Math.Clamp(value, 100, 100_000),
        AnimationProperty.ScaleX or AnimationProperty.ScaleY => Math.Clamp(value, .001, 1_000),
        AnimationProperty.Opacity => Math.Clamp(value, 0, 1),
        AnimationProperty.EffectAmount => Math.Clamp(value, 0, 100),
        _ => value,
    };

    /// <summary>
    /// Whether the rewritten track still fits the timeline's keyframe ceiling, counted from the
    /// document rather than discovered by the validator after the draft is built.
    /// </summary>
    private static bool FitsKeyframeBudget(ProjectTimeline timeline, Guid layerId, AnimationProperty property,
        int firstKey, int lastKey)
    {
        int written = lastKey - firstKey + 1;
        long total = 0;
        bool found = false;
        foreach (var track in timeline.Tracks)
        {
            foreach (var candidate in AllProperties)
            {
                int count = track.Keys(candidate).Count;
                if (track.LayerId == layerId && candidate == property)
                {
                    found = true;
                    count += written - track.Keys(candidate).Count(key => key.Frame >= firstKey && key.Frame <= lastKey);
                }
                total += count;
                if (total > ProjectTimeline.MaxKeyframes) return false;
            }
        }
        return found || total + written <= ProjectTimeline.MaxKeyframes;
    }
}
