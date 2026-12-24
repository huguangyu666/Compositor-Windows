namespace Compositor.Core;

/// <summary>
/// After Effects expression baking for Windows: the five expression families artists reach for
/// every day, evaluated on the CPU and written as ordinary <c>.comp</c> keyframes.
/// <para>
/// An expression is a <em>recipe</em>, not a renderer feature: <c>wiggle(2, 10)</c>,
/// <c>loopOut("pingpong")</c>, a bounce drop, a damped pendulum and a BPM-synced pulse are all
/// resolved frame by frame here and stored as native keys, so the saved project plays, scrubs,
/// exports and undoes without any expression engine and without a single pixel changing. Every
/// bake composes with the motion the layer already has — each frame samples the authored pose and
/// adds (or scales) the expression's value on top of it — and every bake publishes exactly one
/// history step through the automation fork, so one <c>Undo()</c> restores the document exactly.
/// </para>
/// <list type="bullet">
/// <item><see cref="ApplyWiggle"/>: seeded fractal wobble around the authored pose, one key per
/// frame, the classic <c>wiggle(freq, amp)</c>.</item>
/// <item><see cref="ApplyLoopOut"/>: repeats (or mirrors) the keys a property already has, all the
/// way to an end frame — <c>loopOut("cycle")</c> and <c>loopOut("pingpong")</c>.</item>
/// <item><see cref="ApplyBounceDrop"/>: gravity free fall plus damped rebounds that settle exactly
/// on the last frame.</item>
/// <item><see cref="ApplyPendulumSwing"/>: a damped cosine swing that starts at the requested angle
/// and comes to rest on the authored pose.</item>
/// <item><see cref="ApplyBpmPulse"/>: a scale punch locked to every beat of a tempo.</item>
/// </list>
/// <para>
/// Every request is validated before a draft is opened: a locked layer, a property the layer cannot
/// animate, a window longer than <see cref="MaxExpressionFrames"/>, a window outside the timeline
/// or keyframe ceilings, and any non-finite or out-of-range parameter are refused with the document
/// untouched. The pure fields (<see cref="Wiggle"/>, <see cref="BounceOffset"/>,
/// <see cref="PendulumAngle"/>, <see cref="BpmPulse"/>) are deterministic functions with no
/// document state, so a caller can evaluate, test or preview them directly.
/// </para>
/// </summary>
public static class AnimationExpressionLibrary
{
    /// <summary>The seed every seeded bake uses until a caller asks for another.</summary>
    public const int DefaultSeed = 42;

    /// <summary>Longest window, in frames, one bake rewrites (a little over a minute at 24 fps).</summary>
    public const int MaxExpressionFrames = 2_000;

    /// <summary>Slowest wobble or swing a bake will accept, in cycles per second.</summary>
    public const double MinFrequencyHz = .01;

    /// <summary>Fastest wobble or swing a bake will accept, in cycles per second.</summary>
    public const double MaxFrequencyHz = 60;

    /// <summary>Wobble rate of <see cref="ApplyWiggle"/> when a caller does not name one.</summary>
    public const double DefaultWiggleFrequencyHz = 2;

    /// <summary>Frames the default bounce drop spans after its start frame.</summary>
    public const int DefaultBounceDurationFrames = 24;

    /// <summary>Longest bounce drop, in frames.</summary>
    public const int MaxBounceDurationFrames = 480;

    /// <summary>Fall height of the default bounce drop, in document pixels.</summary>
    public const double DefaultDropHeightPx = 220;

    /// <summary>Largest fall height a bounce drop accepts, in document pixels.</summary>
    public const double MaxDropHeightPx = 100_000;

    /// <summary>Share of the impact speed the default drop returns on its first bounce.</summary>
    public const double DefaultElasticity = .55;

    /// <summary>Largest elasticity a drop accepts: below 1, so every drop settles.</summary>
    public const double MaxElasticity = .95;

    /// <summary>Starting swing of the default pendulum, in degrees.</summary>
    public const double DefaultInitialAngleDeg = 18;

    /// <summary>Largest starting swing a pendulum accepts, in degrees.</summary>
    public const double MaxInitialAngleDeg = 360;

    /// <summary>Oscillations per second of the default pendulum.</summary>
    public const double DefaultPendulumFrequencyHz = 1.2;

    /// <summary>Exponential damping per second of the default pendulum.</summary>
    public const double DefaultDamping = 1.5;

    /// <summary>Largest damping a pendulum accepts, per second.</summary>
    public const double MaxDamping = 20;

    /// <summary>Tempo of the default pulse, in beats per minute.</summary>
    public const double DefaultBpm = 120;

    /// <summary>Smallest tempo a pulse accepts, in beats per minute.</summary>
    public const double MinBpm = 1;

    /// <summary>Fastest tempo a pulse accepts, in beats per minute.</summary>
    public const double MaxBpm = 1_000;

    /// <summary>Scale punch of the default pulse, as a fraction of the authored scale.</summary>
    public const double DefaultPulseScale = .08;

    /// <summary>Largest scale punch a pulse accepts, as a fraction of the authored scale.</summary>
    public const double MaxPulseScale = 2;

    /// <summary>How far the damped swing has settled by the last frame of its window.</summary>
    private const double PendulumTailFraction = .25;

    /// <summary>Beat-relative decay speed of the pulse envelope; larger is a shorter punch.</summary>
    private const double PulseDecay = 6;

    /// <summary>A rebound lower than this many pixels is not baked as another bounce.</summary>
    private const double MinBounceHeightPx = 1;

    /// <summary>Most rebounds one drop is modeled with, however elastic it is.</summary>
    private const int MaxBounces = 8;

    private const double TwoPi = 2 * Math.PI;

    /// <summary>Timeline length a bake creates when the document has no timeline yet.</summary>
    private const int DefaultTimelineFrames = 120;

    /// <summary>Frame rate assumed when the document has no timeline yet.</summary>
    private const int DefaultFramesPerSecond = 24;

    /// <summary>The perspective focal distance an unkeyed layer renders with.</summary>
    private const double DefaultPerspective = 900;

    // ------------------------------------------------------------------ wiggle

    /// <summary>
    /// The normalized wiggle field: smooth, seeded noise in −1..1 sampled at
    /// <paramref name="frequencyHz"/>, the shape <c>wiggle()</c> has in After Effects. The lattice is
    /// the same deterministic value noise the creative camera shake draws with, so the same seed
    /// always reproduces the same wobble and different channels of one property stay decorrelated.
    /// </summary>
    /// <param name="elapsedSeconds">Time since the start of the baked window, in seconds.</param>
    /// <param name="frequencyHz">Wobble rate in cycles per second; non-finite or out-of-range input
    /// falls back to the documented bounds instead of throwing.</param>
    /// <param name="seed">Deterministic seed; the same seed reproduces the same wobble.</param>
    /// <param name="channel">
    /// Decorrelation channel. <see cref="ApplyWiggle"/> uses the property as its channel, so X and Y
    /// never wobble in lockstep; a custom caller picks whatever it likes.
    /// </param>
    /// <returns>A finite value in −1..1; zero for a non-finite time.</returns>
    public static double Wiggle(double elapsedSeconds, double frequencyHz, int seed, int channel = 0)
    {
        if (!double.IsFinite(elapsedSeconds)) return 0;
        double frequency = double.IsFinite(frequencyHz) ? Math.Clamp(frequencyHz, MinFrequencyHz, MaxFrequencyHz) : DefaultWiggleFrequencyHz;
        return CreativeEffectRenderer.Noise(elapsedSeconds * frequency,
            unchecked((uint)seed * 0x9e3779b1u + (uint)channel * 0x85ebca6bu));
    }

    // ------------------------------------------------------------------ bounce

    /// <summary>
    /// The vertical offset of a gravity drop at <paramref name="elapsedSeconds"/>: a quadratic free
    /// fall from 0, then a series of damped parabolic rebounds whose heights shrink by
    /// <c>elasticity²</c> per bounce, landing exactly on <paramref name="dropHeightPx"/> on the last
    /// frame of the window. In screen coordinates the offset grows downward, so the returned value is
    /// the distance landed from the starting pose.
    /// </summary>
    /// <param name="elapsedSeconds">Time since the drop started, in seconds.</param>
    /// <param name="durationSeconds">Length of the whole drop, including every rebound; at least 1 frame.</param>
    /// <param name="dropHeightPx">Distance from the starting pose to the final resting pose, in pixels.</param>
    /// <param name="elasticity">Share of the impact speed a bounce returns, 0–<see cref="MaxElasticity"/>.</param>
    /// <returns>The offset in 0–<paramref name="dropHeightPx"/>.</returns>
    public static double BounceOffset(double elapsedSeconds, double durationSeconds, double dropHeightPx, double elasticity)
    {
        if (!double.IsFinite(elapsedSeconds) || !double.IsFinite(dropHeightPx) || !(durationSeconds > 0) || !(dropHeightPx > 0)) return 0;
        if (elapsedSeconds <= 0) return 0;
        if (elapsedSeconds >= durationSeconds) return dropHeightPx;

        double bounce = double.IsFinite(elasticity) ? Math.Clamp(elasticity, 0, MaxElasticity) : DefaultElasticity;
        int bounces = BounceCount(dropHeightPx, bounce);
        // The whole window is divided in proportion to the natural times of flight: the initial fall
        // plus twice each rebound's decayed speed. That keeps every arc on the same gravity and lands
        // the last rebound on the last frame instead of stopping the animation mid-air.
        double share = 1;
        for (int index = 1; index <= bounces; index++) share += 2 * Math.Pow(bounce, index);
        double fall = durationSeconds / share;
        if (elapsedSeconds <= fall)
        {
            double progress = elapsedSeconds / fall;
            return dropHeightPx * progress * progress;
        }

        double begin = fall;
        double rise = dropHeightPx * bounce * bounce;
        double flight = 2 * fall * bounce;
        for (int index = 1; index <= bounces; index++)
        {
            if (elapsedSeconds < begin + flight)
            {
                double progress = (elapsedSeconds - begin) / flight;
                return dropHeightPx - 4 * rise * progress * (1 - progress);
            }
            begin += flight;
            rise *= bounce * bounce;
            flight *= bounce;
        }
        return dropHeightPx;
    }

    /// <summary>
    /// How many rebounds a drop is modeled with: the first that bouncing would have shrunk below
    /// <see cref="MinBounceHeightPx"/>, capped at <see cref="MaxBounces"/>.
    /// </summary>
    private static int BounceCount(double dropHeightPx, double elasticity)
    {
        if (!(elasticity > 0)) return 0;
        int count = 0;
        double rise = dropHeightPx * elasticity * elasticity;
        while (count < MaxBounces && rise >= MinBounceHeightPx)
        {
            count++;
            rise *= elasticity * elasticity;
        }
        return count;
    }

    // ------------------------------------------------------------------ pendulum

    /// <summary>
    /// The rotation of a damped pendulum at <paramref name="elapsedSeconds"/>:
    /// <c>angle · e^(−damping·t) · cos(2π·frequency·t)</c>, eased to exactly zero over the last
    /// quarter of the window so the swing comes to rest on the authored pose instead of stopping
    /// mid-arc. Time zero is the maximum displacement, which is what both pendulums and metronomes
    /// do when released.
    /// </summary>
    /// <param name="elapsedSeconds">Time since the release, in seconds.</param>
    /// <param name="durationSeconds">Length of the swing window, in seconds.</param>
    /// <param name="initialAngleDeg">Displacement at time zero, in degrees.</param>
    /// <param name="frequencyHz">Oscillations per second.</param>
    /// <param name="damping">Exponential damping per second; 0 is an undamped swing.</param>
    /// <returns>The angle in degrees, bounded by the initial displacement and exactly zero after
    /// the window.</returns>
    public static double PendulumAngle(double elapsedSeconds, double durationSeconds, double initialAngleDeg,
        double frequencyHz, double damping)
    {
        if (!double.IsFinite(elapsedSeconds) || !double.IsFinite(initialAngleDeg) || !(durationSeconds > 0)) return 0;
        if (elapsedSeconds <= 0) return initialAngleDeg;
        if (elapsedSeconds >= durationSeconds) return 0;

        double frequency = double.IsFinite(frequencyHz) && frequencyHz >= MinFrequencyHz ? Math.Min(frequencyHz, MaxFrequencyHz) : DefaultPendulumFrequencyHz;
        double decay = double.IsFinite(damping) && damping >= 0 ? Math.Min(damping, MaxDamping) : DefaultDamping;
        double tail = durationSeconds * PendulumTailFraction;
        double remaining = tail > 0 ? (durationSeconds - elapsedSeconds) / tail : 1;
        double settle = 1;
        if (remaining < 1)
        {
            double eased = Math.Max(0, remaining);
            settle = eased * eased * (3 - 2 * eased);
        }
        return initialAngleDeg * Math.Exp(-decay * elapsedSeconds) * Math.Cos(TwoPi * frequency * elapsedSeconds) * settle;
    }

    // ------------------------------------------------------------------ pulse

    /// <summary>
    /// The scale punch of a tempo at <paramref name="elapsedSeconds"/>: full
    /// <paramref name="pulseScale"/> on every beat, decaying exponentially until the next one. Time
    /// zero is the first beat, so a bake that starts on a beat hits its first frame.
    /// </summary>
    /// <param name="elapsedSeconds">Time since the first beat, in seconds.</param>
    /// <param name="bpm">Tempo in beats per minute.</param>
    /// <param name="pulseScale">Peak punch as a fraction of the authored scale.</param>
    /// <returns>The fraction added to 1, in 0–<paramref name="pulseScale"/>.</returns>
    public static double BpmPulse(double elapsedSeconds, double bpm, double pulseScale)
    {
        if (!double.IsFinite(elapsedSeconds) || elapsedSeconds < 0) return 0;
        double rate = double.IsFinite(bpm) ? Math.Clamp(bpm, MinBpm, MaxBpm) : DefaultBpm;
        double strength = double.IsFinite(pulseScale) ? Math.Clamp(pulseScale, 0, MaxPulseScale) : DefaultPulseScale;
        double interval = 60 / rate;
        double phase = elapsedSeconds % interval / interval;
        return strength * Math.Exp(-PulseDecay * phase);
    }

    // ------------------------------------------------------------------ wiggle bake

    /// <summary>
    /// Bakes <c>wiggle(frequencyHz, amplitude)</c> onto one property: one key on every frame of the
    /// window, each carrying the pose the layer already holds there plus a seeded wobble within
    /// ±<paramref name="amplitude"/>. Units follow the property: pixels for
    /// <see cref="AnimationProperty.PositionX"/>, <see cref="AnimationProperty.PositionY"/> and
    /// <see cref="AnimationProperty.Perspective"/>, degrees for the rotation properties, a fraction
    /// of 100% for <see cref="AnimationProperty.ScaleX"/> and <see cref="AnimationProperty.ScaleY"/>,
    /// a fraction of full opacity for <see cref="AnimationProperty.Opacity"/> and effect strength
    /// for <see cref="AnimationProperty.EffectAmount"/>. Scale, opacity, 3D tilt and effect keys are
    /// clamped into the ranges the timeline can hold, so an ambitious amplitude saturates instead of
    /// producing an invalid project. A rate above half the frame rate is sampled at frame times and
    /// reads as per-frame noise, exactly as it does in After Effects. The frame before the window keeps the authored pose, so the
    /// frames that lead into the wobble do not drift toward it. Clip in and out points are left
    /// alone, exactly like an AE expression.
    /// </summary>
    /// <param name="document">The open document; the bake publishes one undo step on it.</param>
    /// <param name="layerId">Layer whose property is baked; a property it cannot animate is refused.</param>
    /// <param name="property">Property to wobble.</param>
    /// <param name="startFrame">First wobbled frame, inclusive.</param>
    /// <param name="endFrame">Last wobbled frame, inclusive; at least one frame after the first.</param>
    /// <param name="frequencyHz">Wobble rate in cycles per second.</param>
    /// <param name="amplitude">Peak wobble in the property's own unit, as documented above.</param>
    /// <param name="seed">Deterministic seed; the same seed reproduces the same wobble.</param>
    /// <returns>
    /// <see langword="true"/> when the keys were committed as one history step;
    /// <see langword="false"/> when the layer, the property, the window or a parameter is refused, in
    /// which case the document is unchanged.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is null.</exception>
    public static bool ApplyWiggle(EditorDocument document, Guid layerId, AnimationProperty property,
        int startFrame, int endFrame, double frequencyHz, double amplitude, int seed = DefaultSeed)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!Enum.IsDefined(property) || !ValidWindow(startFrame, endFrame)) return false;
        if (!double.IsFinite(frequencyHz) || frequencyHz is < MinFrequencyHz or > MaxFrequencyHz) return false;
        if (!double.IsFinite(amplitude) || amplitude <= 0 || amplitude > MaxAmplitude(property)) return false;
        if (Target(document, layerId, property) is not { } layer) return false;

        var manifest = document.Snapshot.Manifest;
        var timeline = manifest.Timeline;
        var track = timeline?.Tracks.FirstOrDefault(candidate => candidate.LayerId == layerId);
        int offset = KeyOffset(track);
        int firstKey = startFrame + offset, lastKey = endFrame + offset;
        if (firstKey < 0 || lastKey >= ProjectTimeline.MaxFrames) return false;
        int framesPerSecond = FrameRate(timeline);

        var properties = new[] { property };
        var plan = new List<PlannedKey>(endFrame - startFrame + 2);
        if (startFrame > 0 && firstKey > 0 && !TryPlanBrace(track, layer, properties, firstKey - 1, plan))
            return false;
        for (int frame = startFrame; frame <= endFrame; frame++)
        {
            double value = WiggleValue(track, layer, property, frame + offset,
                (frame - startFrame) / (double)framesPerSecond, frequencyHz, amplitude, seed);
            if (!ProjectTimeline.ValidValue(property, value)) return false;
            plan.Add(new(property, frame + offset, value));
        }
        int removeFrom = plan[0].Frame;
        if (!FitsKeyframeBudget(manifest, properties, removeFrom, lastKey, plan.Count)) return false;
        return ApplyPlan(document, layerId, new(plan, removeFrom, lastKey, endFrame + 1), "AnimationExpressionWiggle");
    }

    /// <summary>The authored pose at one key frame, plus the wiggle offset, in the property's unit.</summary>
    private static double WiggleValue(LayerAnimationTrack? track, ProjectLayerRecord layer, AnimationProperty property,
        int keyFrame, double elapsedSeconds, double frequencyHz, double amplitude, int seed)
    {
        double authored = Sample(track, property, keyFrame, RestingPose(layer, property));
        double delta = Wiggle(elapsedSeconds, frequencyHz, seed, (int)property) * amplitude;
        return property switch
        {
            // Scale is animated as a multiplier of the layer's base size, so the fraction is applied
            // to the authored scale rather than to 100%.
            AnimationProperty.ScaleX or AnimationProperty.ScaleY => Math.Clamp(authored * (1 + delta), .001, 1_000),
            AnimationProperty.Opacity => Math.Clamp(authored + delta, 0, 1),
            AnimationProperty.EffectAmount => Math.Clamp(authored + delta, 0, EffectAmountMaximum(layer)),
            AnimationProperty.RotateX or AnimationProperty.RotateY => Math.Clamp(authored + delta, -85, 85),
            AnimationProperty.Perspective => Math.Clamp(authored + delta, 100, 100_000),
            _ => authored + delta,
        };
    }

    // ------------------------------------------------------------------ loopOut bake

    /// <summary>
    /// Bakes <c>loopOut("cycle")</c> or <c>loopOut("pingpong")</c> for one property: the keys the
    /// track already holds are repeated or mirrored forward from the last authored key to
    /// <paramref name="endFrame"/>, one exact key per frame, so the result is a native segment that
    /// needs no expression to play. <c>cycle</c> restarts at the first authored key after the last
    /// one; <c>pingpong</c> mirrors, so every frame after the last key is the mirror image of a frame
    /// before it and the segment never jumps. Authored keys are never rewritten — the loop only
    /// appends after them — and the clip in and out points are left alone.
    /// </summary>
    /// <param name="document">The open document; the bake publishes one undo step on it.</param>
    /// <param name="layerId">Layer whose track already has at least two keys on <paramref name="property"/>.</param>
    /// <param name="property">Property to extend.</param>
    /// <param name="endFrame">Last frame to fill, inclusive; must be after the property's last key.</param>
    /// <param name="pingPong">False for <c>cycle</c>, true for <c>pingpong</c>.</param>
    /// <returns>
    /// <see langword="true"/> when the keys were committed as one history step;
    /// <see langword="false"/> when the layer, the property, its authored keys or the window is
    /// refused, in which case the document is unchanged.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is null.</exception>
    public static bool ApplyLoopOut(EditorDocument document, Guid layerId, AnimationProperty property, int endFrame,
        bool pingPong = false)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!Enum.IsDefined(property) || endFrame < 1 || endFrame >= ProjectTimeline.MaxFrames) return false;
        if (Target(document, layerId, property) is null) return false;

        var manifest = document.Snapshot.Manifest;
        var track = manifest.Timeline?.Tracks.FirstOrDefault(candidate => candidate.LayerId == layerId);
        if (track is null) return false;
        var keys = track.Keys(property);
        if (keys.Count < 2) return false;

        var source = keys.ToArray();
        int offset = KeyOffset(track);
        int firstKey = source[0].Frame, lastKey = source[^1].Frame;
        if (lastKey - firstKey < 1 || lastKey < offset) return false;
        int lastTimelineFrame = lastKey - offset;
        if (endFrame <= lastTimelineFrame || (long)endFrame - lastTimelineFrame > MaxExpressionFrames) return false;
        int extensionEnd = endFrame + offset;
        if (extensionEnd >= ProjectTimeline.MaxFrames) return false;

        var plan = new List<PlannedKey>(endFrame - lastTimelineFrame);
        for (int frame = lastTimelineFrame + 1; frame <= endFrame; frame++)
        {
            double value = LoopValue(source, frame + offset, pingPong);
            if (!ProjectTimeline.ValidValue(property, value)) return false;
            plan.Add(new(property, frame + offset, value));
        }
        var properties = new[] { property };
        int removeFrom = lastKey + 1;
        if (!FitsKeyframeBudget(manifest, properties, removeFrom, extensionEnd, plan.Count)) return false;
        return ApplyPlan(document, layerId, new(plan, removeFrom, extensionEnd, endFrame + 1), "AnimationExpressionLoop");
    }

    /// <summary>
    /// The value of an authored key list at any frame: authored inside the segment, and outside it
    /// either the repeating cycle or the mirrored ping-pong, both sampled with the track's own
    /// interpolation so hold and smooth keys keep their shape.
    /// </summary>
    private static double LoopValue(IReadOnlyList<AnimationKeyframe> keys, int frame, bool pingPong)
    {
        int first = keys[0].Frame, last = keys[^1].Frame;
        if (frame <= last) return AnimationEvaluator.Sample(keys, frame, keys[0].Value);
        int period = last - first;
        if (period < 1) return keys[^1].Value;
        int distance = frame - first;
        // A mirrored cycle is twice as long as the authored segment: the first half plays forward
        // and the second half plays it back, so the frame after the last key repeats the frame
        // before it instead of jumping to the first pose.
        int sourceFrame = pingPong
            ? first + Mirror(distance % (2 * period), period)
            : first + distance % period;
        return AnimationEvaluator.Sample(keys, sourceFrame, keys[0].Value);
    }

    /// <summary>The ping-pong phase: forwards through the segment, then backwards.</summary>
    private static int Mirror(int phase, int period) => phase <= period ? phase : 2 * period - phase;

    // ------------------------------------------------------------------ bounce bake

    /// <summary>
    /// Bakes a gravity drop on <see cref="AnimationProperty.PositionY"/>: the layer falls from its
    /// authored pose with a quadratic acceleration, lands, and rebounds with decreasing height and
    /// shortening arcs until the last frame of the window, where it comes to rest exactly
    /// <paramref name="dropHeightPx"/> below where it started. <paramref name="elasticity"/> is the
    /// share of the impact speed each rebound returns, so 0 is a straight drop and
    /// <see cref="MaxElasticity"/> a long, bouncy one. The window is divided in proportion to the
    /// natural times of flight, so the motion is real gravity rather than an eyeballed curve, and
    /// the authored transform around the drop is preserved.
    /// </summary>
    /// <param name="document">The open document; the bake publishes one undo step on it.</param>
    /// <param name="layerId">Drawable or text layer to drop; folders and adjustments are out.</param>
    /// <param name="startFrame">Frame the drop is released on, inclusive.</param>
    /// <param name="durationFrames">Frames of fall and rebounds; the window ends on
    /// <c>startFrame + durationFrames</c>. Two at minimum, <see cref="MaxBounceDurationFrames"/> at most.</param>
    /// <param name="dropHeightPx">Distance to the final resting pose, in document pixels.</param>
    /// <param name="elasticity">Rebound speed share, 0–<see cref="MaxElasticity"/>.</param>
    /// <returns>
    /// <see langword="true"/> when the keys were committed as one history step;
    /// <see langword="false"/> when the layer, the window or a parameter is refused, in which case
    /// the document is unchanged.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is null.</exception>
    public static bool ApplyBounceDrop(EditorDocument document, Guid layerId, int startFrame,
        int durationFrames = DefaultBounceDurationFrames, double dropHeightPx = DefaultDropHeightPx,
        double elasticity = DefaultElasticity)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (startFrame < 0 || durationFrames is < 2 or > MaxBounceDurationFrames) return false;
        if (!double.IsFinite(dropHeightPx) || dropHeightPx <= 0 || dropHeightPx > MaxDropHeightPx) return false;
        if (!double.IsFinite(elasticity) || elasticity is < 0 or > MaxElasticity) return false;
        if ((long)startFrame + durationFrames >= ProjectTimeline.MaxFrames) return false;
        if (Target(document, layerId, AnimationProperty.PositionY) is not { } layer) return false;

        int endFrame = startFrame + durationFrames;
        var manifest = document.Snapshot.Manifest;
        var timeline = manifest.Timeline;
        var track = timeline?.Tracks.FirstOrDefault(candidate => candidate.LayerId == layerId);
        int offset = KeyOffset(track);
        int firstKey = startFrame + offset, lastKey = endFrame + offset;
        if (firstKey < 0 || lastKey >= ProjectTimeline.MaxFrames) return false;
        int framesPerSecond = FrameRate(timeline);
        double seconds = durationFrames / (double)framesPerSecond;

        var plan = new List<PlannedKey>(durationFrames + 1);
        for (int frame = startFrame; frame <= endFrame; frame++)
        {
            double value = Sample(track, AnimationProperty.PositionY, frame + offset, layer.Transform.Center.Y)
                + BounceOffset((frame - startFrame) / (double)framesPerSecond, seconds, dropHeightPx, elasticity);
            if (!ProjectTimeline.ValidValue(AnimationProperty.PositionY, value)) return false;
            plan.Add(new(AnimationProperty.PositionY, frame + offset, value));
        }
        var properties = new[] { AnimationProperty.PositionY };
        if (!FitsKeyframeBudget(manifest, properties, firstKey, lastKey, plan.Count)) return false;
        return ApplyPlan(document, layerId, new(plan, firstKey, lastKey, endFrame + 1), "AnimationExpressionBounce");
    }

    // ------------------------------------------------------------------ pendulum bake

    /// <summary>
    /// Bakes a damped pendulum swing on <see cref="AnimationProperty.Rotation"/>: the layer rotates
    /// to <paramref name="initialAngleDeg"/> on the first frame, swings back and forth at
    /// <paramref name="frequencyHz"/> while the amplitude decays by <paramref name="damping"/> per
    /// second, and settles exactly on its authored rotation on the last frame. The frame before the
    /// window keeps the authored pose, so a swing that starts mid-shot does not tilt the frames that
    /// lead into it.
    /// </summary>
    /// <param name="document">The open document; the bake publishes one undo step on it.</param>
    /// <param name="layerId">Drawable or text layer to swing; folders and adjustments are out.</param>
    /// <param name="startFrame">First swung frame, inclusive.</param>
    /// <param name="endFrame">Last swung frame, inclusive; the swing is at rest there.</param>
    /// <param name="initialAngleDeg">Rotation on the first frame, in clockwise degrees.</param>
    /// <param name="frequencyHz">Oscillations per second.</param>
    /// <param name="damping">Exponential damping per second; 0 is an undamped swing.</param>
    /// <returns>
    /// <see langword="true"/> when the keys were committed as one history step;
    /// <see langword="false"/> when the layer, the window or a parameter is refused, in which case
    /// the document is unchanged.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is null.</exception>
    public static bool ApplyPendulumSwing(EditorDocument document, Guid layerId, int startFrame, int endFrame,
        double initialAngleDeg = DefaultInitialAngleDeg, double frequencyHz = DefaultPendulumFrequencyHz,
        double damping = DefaultDamping)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!ValidWindow(startFrame, endFrame)) return false;
        if (!double.IsFinite(initialAngleDeg) || Math.Abs(initialAngleDeg) is <= 0 or > MaxInitialAngleDeg) return false;
        if (!double.IsFinite(frequencyHz) || frequencyHz is < MinFrequencyHz or > MaxFrequencyHz) return false;
        if (!double.IsFinite(damping) || damping is < 0 or > MaxDamping) return false;
        if (Target(document, layerId, AnimationProperty.Rotation) is not { } layer) return false;

        var manifest = document.Snapshot.Manifest;
        var timeline = manifest.Timeline;
        var track = timeline?.Tracks.FirstOrDefault(candidate => candidate.LayerId == layerId);
        int offset = KeyOffset(track);
        int firstKey = startFrame + offset, lastKey = endFrame + offset;
        if (firstKey < 0 || lastKey >= ProjectTimeline.MaxFrames) return false;
        int framesPerSecond = FrameRate(timeline);
        double seconds = (endFrame - startFrame) / (double)framesPerSecond;

        var properties = new[] { AnimationProperty.Rotation };
        var plan = new List<PlannedKey>(endFrame - startFrame + 2);
        if (startFrame > 0 && firstKey > 0 && !TryPlanBrace(track, layer, properties, firstKey - 1, plan))
            return false;
        for (int frame = startFrame; frame <= endFrame; frame++)
        {
            double value = Sample(track, AnimationProperty.Rotation, frame + offset, layer.Transform.Rotation)
                + PendulumAngle((frame - startFrame) / (double)framesPerSecond, seconds, initialAngleDeg, frequencyHz, damping);
            if (!ProjectTimeline.ValidValue(AnimationProperty.Rotation, value)) return false;
            plan.Add(new(AnimationProperty.Rotation, frame + offset, value));
        }
        int removeFrom = plan[0].Frame;
        if (!FitsKeyframeBudget(manifest, properties, removeFrom, lastKey, plan.Count)) return false;
        return ApplyPlan(document, layerId, new(plan, removeFrom, lastKey, endFrame + 1), "AnimationExpressionPendulum");
    }

    // ------------------------------------------------------------------ BPM pulse bake

    /// <summary>
    /// Bakes a tempo-locked scale pulse on <see cref="AnimationProperty.ScaleX"/> and
    /// <see cref="AnimationProperty.ScaleY"/>: every beat of <paramref name="bpm"/> lands at the full
    /// <paramref name="pulseScale"/> and the punch decays until the next one, so the layer breathes
    /// in time with the music without any expression. The authored scale is the base the punch
    /// multiplies, and the frame before the window keeps the authored scale. A beat that falls
    /// between frames is sampled on the closest frames, so the punch peaks as near the beat as the
    /// frame rate allows instead of being rounded to a grid.
    /// </summary>
    /// <param name="document">The open document; the bake publishes one undo step on it.</param>
    /// <param name="layerId">Drawable or text layer to pulse; folders and adjustments are out.</param>
    /// <param name="startFrame">First pulsed frame, inclusive; counted as the first beat.</param>
    /// <param name="endFrame">Last pulsed frame, inclusive.</param>
    /// <param name="bpm">Tempo in beats per minute.</param>
    /// <param name="pulseScale">Peak punch as a fraction of the authored scale.</param>
    /// <returns>
    /// <see langword="true"/> when the keys were committed as one history step;
    /// <see langword="false"/> when the layer, the window or a parameter is refused, in which case
    /// the document is unchanged.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is null.</exception>
    public static bool ApplyBpmPulse(EditorDocument document, Guid layerId, int startFrame, int endFrame,
        double bpm = DefaultBpm, double pulseScale = DefaultPulseScale)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!ValidWindow(startFrame, endFrame)) return false;
        if (!double.IsFinite(bpm) || bpm is < MinBpm or > MaxBpm) return false;
        if (!double.IsFinite(pulseScale) || pulseScale <= 0 || pulseScale > MaxPulseScale) return false;
        if (Target(document, layerId, AnimationProperty.ScaleX) is not { } layer
            || Target(document, layerId, AnimationProperty.ScaleY) is null) return false;

        var manifest = document.Snapshot.Manifest;
        var timeline = manifest.Timeline;
        var track = timeline?.Tracks.FirstOrDefault(candidate => candidate.LayerId == layerId);
        int offset = KeyOffset(track);
        int firstKey = startFrame + offset, lastKey = endFrame + offset;
        if (firstKey < 0 || lastKey >= ProjectTimeline.MaxFrames) return false;
        int framesPerSecond = FrameRate(timeline);

        var properties = new[] { AnimationProperty.ScaleX, AnimationProperty.ScaleY };
        var plan = new List<PlannedKey>((endFrame - startFrame + 2) * 2);
        if (startFrame > 0 && firstKey > 0 && !TryPlanBrace(track, layer, properties, firstKey - 1, plan))
            return false;
        for (int frame = startFrame; frame <= endFrame; frame++)
        {
            double punch = 1 + BpmPulse((frame - startFrame) / (double)framesPerSecond, bpm, pulseScale);
            foreach (var property in properties)
            {
                double value = Sample(track, property, frame + offset, 1) * punch;
                if (!ProjectTimeline.ValidValue(property, value)) return false;
                plan.Add(new(property, frame + offset, value));
            }
        }
        int removeFrom = plan[0].Frame;
        if (!FitsKeyframeBudget(manifest, properties, removeFrom, lastKey, plan.Count)) return false;
        return ApplyPlan(document, layerId, new(plan, removeFrom, lastKey, endFrame + 1), "AnimationExpressionPulse");
    }

    // ------------------------------------------------------------------ property names

    /// <summary>The tool-safe name of an animated property, matching <c>editor_timeline</c>.</summary>
    public static string Name(AnimationProperty property) => property switch
    {
        AnimationProperty.PositionX => "positionX",
        AnimationProperty.PositionY => "positionY",
        AnimationProperty.ScaleX => "scaleX",
        AnimationProperty.ScaleY => "scaleY",
        AnimationProperty.Rotation => "rotation",
        AnimationProperty.RotateX => "rotateX",
        AnimationProperty.RotateY => "rotateY",
        AnimationProperty.Perspective => "perspective",
        AnimationProperty.Opacity => "opacity",
        AnimationProperty.EffectAmount => "effectAmount",
        _ => property.ToString(),
    };

    /// <summary>
    /// Reads a property name from a tool call: the camelCase tool name, the member name and the
    /// snake or spaced spellings a caller is likely to type are all accepted.
    /// </summary>
    public static bool TryParseProperty(string? name, out AnimationProperty property)
    {
        property = default;
        if (string.IsNullOrWhiteSpace(name)) return false;
        string normalized = Normalize(name);
        foreach (var candidate in Enum.GetValues<AnimationProperty>())
        {
            if (string.Equals(Normalize(Name(candidate)), normalized, StringComparison.OrdinalIgnoreCase)
                || string.Equals(Normalize(candidate.ToString()), normalized, StringComparison.OrdinalIgnoreCase))
            {
                property = candidate;
                return true;
            }
        }
        return false;
    }

    private static string Normalize(string text) => text
        .Replace("_", "", StringComparison.Ordinal)
        .Replace("-", "", StringComparison.Ordinal)
        .Replace(" ", "", StringComparison.Ordinal)
        .Trim();

    // ------------------------------------------------------------------ plumbing

    /// <summary>One key the plan wants on a property at a key-space frame.</summary>
    private readonly record struct PlannedKey(AnimationProperty Property, int Frame, double Value);

    /// <summary>
    /// A fully planned bake: the keys to write, the key-space range they own, and the exclusive
    /// timeline frame the document must be able to show. Planning before the draft is what lets a
    /// refused request leave the document untouched.
    /// </summary>
    private sealed record ExpressionPlan(List<PlannedKey> Keys, int RemoveFrom, int LastKey, int EndExclusive);

    /// <summary>
    /// Publishes a plan as one history step: grow the timeline if the window needs it, own the key
    /// range on the planned properties and write the baked keys. Refusals inside the draft are
    /// caught and turn into a plain <see langword="false"/> with the document unchanged.
    /// </summary>
    private static bool ApplyPlan(EditorDocument document, Guid layerId, ExpressionPlan plan, string operation)
    {
        try
        {
            var edit = document.PrepareAutomation(draft =>
            {
                if (!PrepareTimeline(draft, plan.EndExclusive))
                    throw new InvalidOperationException("The expression does not fit the timeline.");
                WritePlan(draft, layerId, plan);
            }, operation);
            return edit.Commit();
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or ProjectFormatException)
        {
            return false;
        }
    }

    /// <summary>
    /// Creates the timeline if needed and grows it so <paramref name="endExclusive"/> fits. The bake
    /// plans in timeline frames, so a window that reaches past the current end makes the timeline
    /// longer instead of silently clipping the animation.
    /// </summary>
    private static bool PrepareTimeline(EditorDocument draft, int endExclusive)
    {
        var timeline = draft.Snapshot.Manifest.Timeline;
        if (timeline is not null && timeline.DurationFrames >= endExclusive) return true;
        int duration = Math.Max(timeline?.DurationFrames ?? DefaultTimelineFrames, endExclusive);
        if (duration > ProjectTimeline.MaxFrames) return false;
        return draft.SetAnimationSettings(duration, timeline?.FramesPerSecond ?? DefaultFramesPerSecond, timeline?.Loop ?? true);
    }

    /// <summary>
    /// Owns the planned key range on a fresh track: drops the layer's own keys on the planned
    /// properties inside the range, then writes the baked keys on top. A layer that had no track
    /// gets one spanning the whole timeline, so nothing about its visibility changes.
    /// </summary>
    private static void WritePlan(EditorDocument draft, Guid layerId, ExpressionPlan plan)
    {
        var timeline = draft.Snapshot.Manifest.Timeline
            ?? throw new InvalidOperationException("The expression needs a timeline.");
        var track = timeline.Tracks.FirstOrDefault(candidate => candidate.LayerId == layerId);
        if (track is null)
        {
            track = new LayerAnimationTrack { LayerId = layerId, InFrame = 0, OutFrame = timeline.DurationFrames };
            timeline.Tracks.Add(track);
        }
        foreach (var group in plan.Keys.GroupBy(planned => planned.Property))
        {
            var keys = track.Keys(group.Key);
            keys.RemoveAll(key => key.Frame >= plan.RemoveFrom && key.Frame <= plan.LastKey);
            foreach (var planned in group)
                keys.Add(new AnimationKeyframe { Frame = planned.Frame, Value = planned.Value, Interpolation = "linear" });
            keys.Sort(static (left, right) => left.Frame.CompareTo(right.Frame));
        }
        draft.Snapshot.Manifest.ActiveLayerId = layerId;
    }

    /// <summary>Plans the key that holds the authored pose on the frame before a baked window.</summary>
    private static bool TryPlanBrace(LayerAnimationTrack? track, ProjectLayerRecord layer,
        IReadOnlyList<AnimationProperty> properties, int keyFrame, List<PlannedKey> plan)
    {
        foreach (var property in properties)
        {
            double value = Sample(track, property, keyFrame, RestingPose(layer, property));
            if (!ProjectTimeline.ValidValue(property, value)) return false;
            plan.Add(new(property, keyFrame, value));
        }
        return true;
    }

    /// <summary>The layer, when it exists, can animate <paramref name="property"/> and is unlocked for it.</summary>
    private static ProjectLayerRecord? Target(EditorDocument document, Guid layerId, AnimationProperty property)
    {
        if (layerId == Guid.Empty) return null;
        var layer = Layer(document, layerId);
        if (layer is null || !ProjectTimeline.Supports(layer, property)) return null;
        var blocked = property switch
        {
            AnimationProperty.Opacity => LayerLocks.None,
            AnimationProperty.EffectAmount => LayerLocks.Pixels,
            _ => LayerLocks.Position,
        };
        return document.CanEditLayer(layerId, LayerLocks.None) && document.CanEditLayer(layerId, blocked) ? layer : null;
    }

    private static ProjectLayerRecord? Layer(EditorDocument document, Guid layerId) =>
        document.Snapshot.Manifest.Layers.FirstOrDefault(candidate => candidate.Id == layerId);

    /// <summary>Where a media clip keeps its keys: the source frame behind the clip's in point.</summary>
    private static int KeyOffset(LayerAnimationTrack? track) =>
        track?.ContentOffsetFrames is { } contentOffset ? contentOffset - track.InFrame : 0;

    /// <summary>The authored value of one property at a key frame, or the layer's resting pose.</summary>
    private static double Sample(LayerAnimationTrack? track, AnimationProperty property, int frame, double fallback) =>
        track is null ? fallback : AnimationEvaluator.Sample(track.Keys(property), frame, fallback);

    /// <summary>The value a property has on a layer that has never been animated.</summary>
    private static double RestingPose(ProjectLayerRecord layer, AnimationProperty property) => property switch
    {
        AnimationProperty.PositionX => layer.Transform.Center.X,
        AnimationProperty.PositionY => layer.Transform.Center.Y,
        AnimationProperty.ScaleX or AnimationProperty.ScaleY => 1,
        AnimationProperty.Rotation => layer.Transform.Rotation,
        AnimationProperty.RotateX or AnimationProperty.RotateY => 0,
        AnimationProperty.Perspective => DefaultPerspective,
        AnimationProperty.Opacity => layer.OpacityOrOne,
        AnimationProperty.EffectAmount => layer.Adjustment?.EffectAmount ?? 0,
        _ => 0,
    };

    /// <summary>The largest effect amount the layer's adjustment can hold (Bloom tops out at 5).</summary>
    private static double EffectAmountMaximum(ProjectLayerRecord layer) =>
        layer.Adjustment?.Kind == AdjustmentKind.Bloom ? 5 : 100;

    /// <summary>Largest wiggle amplitude each property accepts, in that property's own unit.</summary>
    private static double MaxAmplitude(AnimationProperty property) => property switch
    {
        AnimationProperty.PositionX or AnimationProperty.PositionY => 100_000,
        AnimationProperty.Rotation => 36_000,
        AnimationProperty.RotateX or AnimationProperty.RotateY => 85,
        AnimationProperty.Perspective => 50_000,
        AnimationProperty.ScaleX or AnimationProperty.ScaleY => 10,
        AnimationProperty.Opacity => 1,
        AnimationProperty.EffectAmount => 100,
        _ => 0,
    };

    /// <summary>A window that starts at frame zero or later, ends after it and fits every ceiling.</summary>
    private static bool ValidWindow(int startFrame, int endFrame)
    {
        if (startFrame < 0 || endFrame <= startFrame) return false;
        return (long)endFrame - startFrame + 1 <= MaxExpressionFrames && (long)endFrame + 1 <= ProjectTimeline.MaxFrames;
    }

    private static int FrameRate(ProjectTimeline? timeline) =>
        timeline is { FramesPerSecond: >= 1 and <= 120 } ? timeline.FramesPerSecond : DefaultFramesPerSecond;

    /// <summary>
    /// Whether replacing the planned range still fits the timeline's keyframe ceiling, counted from
    /// the document rather than after the fact: a refused bake must not depend on a later throw.
    /// </summary>
    private static bool FitsKeyframeBudget(ProjectManifest manifest, IReadOnlyList<AnimationProperty> properties,
        int firstKey, int lastKey, int planned)
    {
        long total = 0, replaced = 0;
        foreach (var track in manifest.Timeline?.Tracks ?? [])
        {
            foreach (var property in Enum.GetValues<AnimationProperty>())
            {
                var keys = track.Keys(property);
                total += keys.Count;
                if (properties.Contains(property)) replaced += keys.Count(key => key.Frame >= firstKey && key.Frame <= lastKey);
            }
        }
        return total - replaced + planned <= ProjectTimeline.MaxKeyframes;
    }
}
