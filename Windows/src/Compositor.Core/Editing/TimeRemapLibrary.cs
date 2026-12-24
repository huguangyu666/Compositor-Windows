namespace Compositor.Core;

/// <summary>
/// The speed shapes <see cref="TimeRemapLibrary"/> can apply to an authored keyframe track.
/// A destination time runs from 0 at the first frame of the animated window to 1 at the last;
/// each member says which source time that destination frame shows.
/// </summary>
public enum TimeRemapCurve
{
    /// <summary>
    /// Exponential ease in and out: the picture creeps out of the head, races through the middle and
    /// settles at the tail. Speed is zero at both ends, so a cut never lands mid-move.
    /// </summary>
    EaseInOutExpo,

    /// <summary>
    /// Fast, then slow, then fast: a speed dip that holds the middle of a shot just long enough to
    /// read, then whips out of it. This is the ramp an AMV uses to stretch a lyric over a beat.
    /// </summary>
    SpeedRampDip,

    /// <summary>
    /// Slow, then a whip, then slow: the classic speed ramp that hurls the picture through the middle
    /// of a shot. The fastest frame moves about
    /// <c>(1 + intensity) / (1 - intensity)</c> times real time — nine times at the default 0.8.
    /// </summary>
    SpeedRampPeak,

    /// <summary>
    /// Plays the authored keys backwards: the last pose arrives on the first frame and the first pose
    /// lands on the last. Reversal is absolute; <c>intensity</c> only eases the reversed clock.
    /// </summary>
    Reverse,

    /// <summary>
    /// Stepped cadence: one drawing is held for <c>holdStep</c> destination frames, then the next
    /// drawing snaps in. Two frames is the anime "on twos" look, three the sparser "on threes".
    /// </summary>
    StutterHold,

    /// <summary>
    /// Elastic landing: the clock springs past the tail, comes back and settles exactly on the last
    /// pose. The one curve that intentionally leaves 0–1, because that overshoot is the effect.
    /// </summary>
    OvershootElastic,
}

/// <summary>
/// After Effects style time remapping for a layer's authored keyframe track.
/// <para>
/// A speed graph is a re-timing of the picture, not a change to it: <see cref="ApplyTimeRemap"/> reads
/// the track's existing keys, samples them along a warped clock and writes one key per destination
/// frame of the same window. Positions, scales, rotations and opacities keep their authored shape —
/// only when each pose is shown changes — so a remap composes with any later keyframe edit, applies
/// again, and undoes as one step without touching a single pixel.
/// </para>
/// <para>
/// The window is the union of the animated properties' first and last key, so a remap never invents
/// motion outside what was authored and both endpoints keep their exact value on the first and last
/// frame (<see cref="TimeRemapCurve.Reverse"/> swaps them, which is the point of reverse playback).
/// A property with a single key is a constant and is left untouched: there is no motion to re-time.
/// The whole edit publishes one history step through the automation fork, so a refusal leaves the
/// document exactly as it was and a success is exactly one Undo.
/// </para>
/// </summary>
public static class TimeRemapLibrary
{
    /// <summary>Bend of the default remap: strong enough to read, short of the degenerate extremes.</summary>
    public const double DefaultIntensity = 0.8;

    /// <summary>Two frames per drawing: the anime "on twos" cadence at 24 fps.</summary>
    public const int DefaultHoldStep = 2;

    /// <summary>How long each <see cref="TimeRemapCurve.StutterHold"/> drawing is held, at most.</summary>
    public const int MaxHoldStep = 12;

    /// <summary>
    /// Longest window a single remap will rewrite. Two thousand frames is over a minute at 24 fps and
    /// keeps the per-frame resample inside <see cref="ProjectTimeline.MaxKeyframes"/>.
    /// </summary>
    public const int MaxRemapFrames = 2_000;

    /// <summary>
    /// The window length <see cref="EvaluateRemapTime(double, TimeRemapCurve, double, int, int)"/>
    /// assumes when the caller has no frame count: one second at the 24 fps default.
    /// </summary>
    public const int FallbackSpanFrames = 24;

    private const double TwoPi = 2 * Math.PI;

    /// <summary>How quickly the elastic wobble decays; larger is a shorter spring.</summary>
    private const double ElasticDecay = 4.0;

    /// <summary>Quarter-turn count of the elastic wobble: one overshoot, one settle.</summary>
    private const double ElasticCycles = 2.5;

    private const double FrameEpsilon = 1e-6;

    private static readonly AnimationProperty[] AnimatedProperties = Enum.GetValues<AnimationProperty>();

    private static readonly TimeRemapCurve[] AllCurves = Enum.GetValues<TimeRemapCurve>();

    // ------------------------------------------------------------------ pure speed graph

    /// <summary>
    /// The normalized speed graph: destination time <paramref name="u"/>, 0 at the first frame and 1 at
    /// the last, mapped to the source time that frame should show. Pure math — no document, no state
    /// and no exceptions — so a speed graph can be checked frame by frame and reused by any caller that
    /// resamples a track itself.
    /// </summary>
    /// <param name="u">Destination time in the window, clamped to 0–1.</param>
    /// <param name="curve">The speed shape; an undefined value is treated as a straight line.</param>
    /// <param name="intensity">
    /// How hard the shape bends the straight line, 0–1. Zero is the identity for every continuous
    /// curve, and a non-finite value falls back to <see cref="DefaultIntensity"/>.
    /// <see cref="TimeRemapCurve.StutterHold"/> is a cadence rather than a bend, so it ignores this
    /// weight; <see cref="TimeRemapCurve.Reverse"/> always reverses and only eases the reversed clock.
    /// </param>
    /// <param name="holdStep">Frames each <see cref="TimeRemapCurve.StutterHold"/> drawing is held.</param>
    /// <param name="spanFrames">
    /// Length of the window in frames. Only <see cref="TimeRemapCurve.StutterHold"/> reads it: it places
    /// the hold grid in frames, so a caller that knows the real window passes it and gets exactly
    /// <c>holdStep</c> frames per drawing.
    /// </param>
    /// <returns>
    /// The source time in 0–1. Only <see cref="TimeRemapCurve.OvershootElastic"/> leaves that range, on
    /// purpose, to spring past the tail before settling; a resampling caller clamps it, which holds the
    /// last authored pose for those frames.
    /// </returns>
    public static double EvaluateRemapTime(double u, TimeRemapCurve curve, double intensity,
        int holdStep = DefaultHoldStep, int spanFrames = FallbackSpanFrames)
    {
        double t = Clamp01(double.IsFinite(u) ? u : 0);
        // Endpoints are exact for every curve and every weight, which is what keeps a remap from
        // drifting the first or last pose: only Reverse flips them.
        if (t is <= 0 or >= 1) return curve == TimeRemapCurve.Reverse ? 1 - t : t;

        double weight = double.IsFinite(intensity) ? Math.Clamp(intensity, 0, 1) : DefaultIntensity;
        return curve switch
        {
            TimeRemapCurve.EaseInOutExpo => Blend(t, EaseInOutExpo(t), weight),
            // A sine added to the straight line bends speed without ever turning it around: the
            // derivative is 1 ± intensity·cos(2πt), which stays non-negative while intensity ≤ 1.
            TimeRemapCurve.SpeedRampDip => t + weight * Math.Sin(TwoPi * t) / TwoPi,
            TimeRemapCurve.SpeedRampPeak => t - weight * Math.Sin(TwoPi * t) / TwoPi,
            TimeRemapCurve.Reverse => 1 - Blend(t, EaseInOutExpo(t), weight),
            TimeRemapCurve.StutterHold => Hold(t, holdStep, spanFrames),
            TimeRemapCurve.OvershootElastic => Blend(t, Elastic(t), weight),
            _ => t,
        };
    }

    /// <summary>
    /// Re-times one layer's authored keyframes along <paramref name="curve"/>. Every animated
    /// property of the layer's track is resampled inside the union window — one key per destination
    /// frame, or one key per drawing for a hold — the sampled values replace the authored keys in that
    /// window, and the whole rewrite is committed as one Undo. Other properties, other tracks, the
    /// clip, transforms, masks and pixels are never touched. Using one shared window keeps
    /// properties such as PositionX and PositionY in lockstep even when their keys do not start and
    /// end on the same frame, so the motion path keeps its shape.
    /// </summary>
    /// <param name="document">The open document; nothing is published when the request is refused.</param>
    /// <param name="layerId">A layer with a keyframed track that is not position-locked.</param>
    /// <param name="curve">The speed shape to apply.</param>
    /// <param name="intensity">How hard the shape bends the clock, 0–1; out-of-range refuses.</param>
    /// <param name="holdStep">
    /// Frames per drawing for <see cref="TimeRemapCurve.StutterHold"/>, 1–<see cref="MaxHoldStep"/>.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the remapped track was committed as one history step;
    /// <see langword="false"/> when the layer, its track, the window or the parameters cannot be
    /// re-timed, in which case the document is unchanged.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is null.</exception>
    public static bool ApplyTimeRemap(EditorDocument document, Guid layerId, TimeRemapCurve curve,
        double intensity = DefaultIntensity, int holdStep = DefaultHoldStep)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (layerId == Guid.Empty || !Enum.IsDefined(curve)) return false;
        if (!double.IsFinite(intensity) || intensity is < 0 or > 1) return false;
        if (holdStep is < 1 or > MaxHoldStep) return false;
        if (!document.CanEditLayer(layerId, LayerLocks.Position) || !document.CanEditLayer(layerId, LayerLocks.None))
            return false;

        var manifest = document.Snapshot.Manifest;
        if (manifest.Timeline is not { } timeline
            || manifest.Layers.FirstOrDefault(layer => layer.Id == layerId) is null
            || timeline.Tracks.FirstOrDefault(candidate => candidate.LayerId == layerId) is not { } track)
            return false;

        int first = int.MaxValue, last = int.MinValue, animated = 0;
        foreach (var property in AnimatedProperties)
        {
            var keys = track.Keys(property);
            if (keys.Count < 2) continue;
            animated++;
            first = Math.Min(first, keys[0].Frame);
            last = Math.Max(last, keys[^1].Frame);
        }
        int span = last - first;
        if (animated == 0 || span < 1 || span > MaxRemapFrames) return false;
        if (!FitsKeyframeBudget(timeline, layerId, span)) return false;

        // A hold is a cadence, so the keys it writes are frozen between drawings rather than tweened;
        // every other curve writes one sampled key per frame, which is exact under linear interpolation.
        string interpolation = curve == TimeRemapCurve.StutterHold ? "hold" : "linear";
        int hold = curve == TimeRemapCurve.StutterHold ? holdStep : 0;
        bool ok = true;
        try
        {
            var edit = document.PrepareAutomation(draft =>
            {
                var draftTrack = draft.Snapshot.Manifest.Timeline?.Tracks
                    .FirstOrDefault(candidate => candidate.LayerId == layerId);
                if (draftTrack is null) { ok = false; return; }
                foreach (var property in AnimatedProperties)
                {
                    var keys = draftTrack.Keys(property);
                    if (keys.Count < 2) continue;
                    var source = keys.ToArray();
                    var retimed = new List<AnimationKeyframe>(span + 1);
                    for (int frame = first; frame <= last; frame++)
                    {
                        // Inside a held drawing the sample cannot change, so only the boundaries of
                        // the hold grid need a key; the last frame always lands on the tail.
                        if (hold > 0 && frame != last && (frame - first) % hold != 0) continue;
                        double u = (frame - first) / (double)span;
                        double sourceTime = EvaluateRemapTime(u, curve, intensity, holdStep, span);
                        double sourceFrame = first + sourceTime * span;
                        retimed.Add(new AnimationKeyframe
                        {
                            Frame = frame,
                            // Sampling interpolates between two authored poses, so every value stays
                            // inside the property's own authored range and re-validates unchanged.
                            Value = AnimationEvaluator.Sample(source, sourceFrame, source[0].Value),
                            Interpolation = interpolation,
                        });
                    }
                    keys.Clear();
                    keys.AddRange(retimed);
                }
                draft.Snapshot.Manifest.ActiveLayerId = layerId;
            }, "TimeRemap");

            return ok && edit.Commit();
        }
        catch (Exception exception) when (IsRefusal(exception))
        {
            return false;
        }
    }

    // ------------------------------------------------------------------ names

    /// <summary>The tool-safe name of a curve: <c>speedRampPeak</c> rather than <c>SpeedRampPeak</c>.</summary>
    public static string Name(TimeRemapCurve curve) => curve switch
    {
        TimeRemapCurve.EaseInOutExpo => "easeInOutExpo",
        TimeRemapCurve.SpeedRampDip => "speedRampDip",
        TimeRemapCurve.SpeedRampPeak => "speedRampPeak",
        TimeRemapCurve.Reverse => "reverse",
        TimeRemapCurve.StutterHold => "stutterHold",
        TimeRemapCurve.OvershootElastic => "overshootElastic",
        _ => "easeInOutExpo",
    };

    /// <summary>Reads a curve name from a tool call or a saved preset; the member name is accepted too.</summary>
    public static bool TryParseName(string? name, out TimeRemapCurve curve)
    {
        string? text = name?.Trim();
        if (string.IsNullOrEmpty(text)) { curve = default; return false; }
        foreach (var candidate in AllCurves)
        {
            if (string.Equals(Name(candidate), text, StringComparison.OrdinalIgnoreCase)
                || string.Equals(candidate.ToString(), text, StringComparison.OrdinalIgnoreCase))
            {
                curve = candidate;
                return true;
            }
        }
        curve = default;
        return false;
    }

    // ------------------------------------------------------------------ shapes

    /// <summary>The unit exponential ease in and out: 0 and 1 at the ends, exactly 0.5 at the middle.</summary>
    private static double EaseInOutExpo(double t) => t < 0.5
        ? Math.Pow(2, 20 * t - 10) / 2
        : (2 - Math.Pow(2, 10 - 20 * t)) / 2;

    /// <summary>
    /// A damped spring that leaves the head fast, overshoots the tail once and settles on it:
    /// <c>1 - e^(-4t)·cos(2.5π t)</c>. The cosine is zero at t = 1, so the spring lands exactly.
    /// </summary>
    private static double Elastic(double t) =>
        1 - Math.Exp(-ElasticDecay * t) * Math.Cos(ElasticCycles * Math.PI * t);

    /// <summary>
    /// The hold grid in frames: <paramref name="t"/> is floored onto the drawing that contains it, and
    /// the drawing that reaches the tail is stretched onto the last frame so a stepped move still lands
    /// on its authored end pose instead of stopping one drawing short.
    /// </summary>
    private static double Hold(double t, int holdStep, int spanFrames)
    {
        int frames = spanFrames > 0 ? spanFrames : FallbackSpanFrames;
        int step = Math.Clamp(holdStep, 1, frames);
        int at = (int)Math.Floor(t * frames + FrameEpsilon);
        if (at >= frames) at = frames - 1;
        return at + step >= frames ? 1 : (at - at % step) / (double)frames;
    }

    /// <summary>Bends the straight line toward the shape: 0 is identity, 1 is the full curve.</summary>
    private static double Blend(double t, double shaped, double weight) =>
        weight <= 0 ? t : weight >= 1 ? shaped : t + (shaped - t) * weight;

    private static double Clamp01(double value) => value <= 0 ? 0 : value >= 1 ? 1 : value;

    // ------------------------------------------------------------------ plumbing

    /// <summary>
    /// Whether one resample of this window still fits the timeline's keyframe ceiling, counted from the
    /// document rather than after the fact: a refused remap must not depend on a later validation throw.
    /// </summary>
    private static bool FitsKeyframeBudget(ProjectTimeline timeline, Guid layerId, int span)
    {
        long total = 0;
        foreach (var track in timeline.Tracks)
        {
            foreach (var property in AnimatedProperties)
            {
                int count = track.Keys(property).Count;
                total += track.LayerId == layerId && count >= 2 ? span + 1 : count;
                if (total > ProjectTimeline.MaxKeyframes) return false;
            }
        }
        return true;
    }

    private static bool IsRefusal(Exception exception) =>
        exception is ArgumentException or InvalidOperationException or ProjectFormatException;
}
