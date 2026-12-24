namespace Compositor.Core;

/// <summary>The shake families <see cref="CameraShakeLibrary"/> can write onto a transform track.</summary>
public enum CameraShakePreset
{
    /// <summary>
    /// Organic handheld micro-shake: a fractal lattice-noise field at <c>frequencyHz</c>, the
    /// operator's hand rather than a machine. Motion that already existed keeps its shape and
    /// merely wobbles.
    /// </summary>
    Handheld,

    /// <summary>
    /// Trauma decay impact: the frame slams on the impact frame at the full peak and the envelope
    /// alone drains the shake to exactly zero on the last frame of the window.
    /// </summary>
    ImpactTrauma,

    /// <summary>
    /// Quiet breathing drift: one slow inhale and exhale of lateral sway, a gentle rise and fall,
    /// and a lens scale pulse that all return exactly to the authored pose at both ends.
    /// </summary>
    BreathingDrift,
}

/// <summary>
/// After Effects grade camera shake for one layer's transform track, in the spirit of an
/// <c>expression wiggle()</c>: the authored motion is sampled and the preset adds its offset on top
/// of it, so a shake composes with keyframes that already exist instead of overwriting them.
/// <para>
/// Three deterministic presets share one seeded noise field — four octaves of the same lattice
/// noise the creative camera-shake effect draws with — so the same seed always reproduces exactly
/// the same frames:
/// </para>
/// <list type="bullet">
/// <item><see cref="ApplyHandheldShake"/>: organic handheld micro-shake around the authored pose.</item>
/// <item><see cref="ApplyImpactTraumaShake"/>: a heavy impact that peaks on the impact frame and
/// decays to exactly zero on the last frame of the window, so the camera never parks a fraction of
/// a pixel off its resting pose.</item>
/// <item><see cref="ApplySubtleBreathingDrift"/>: a slow breathing sway plus a lens scale pulse,
/// both exactly zero at the ends of the window.</item>
/// </list>
/// <para>
/// Every preset opens one detached automation draft, writes all of its keys there and publishes a
/// single history step: one <c>Undo()</c> puts the document back exactly as it was. A request is
/// refused before anything is written when the layer is locked, the window does not fit the
/// timeline or keyframe ceiling, or a parameter is outside its documented range. Clip in and out
/// points are never moved — like an AE expression, a shake animates the transform and leaves the
/// edit points alone — and a window whose first frame already carries an offset is braced by one
/// key on the frame before it, so the frames that lead into a shake keep the pose they had.
/// </para>
/// </summary>
public static class CameraShakeLibrary
{
    /// <summary>The default seed, so a preset reproduces the same shake until told otherwise.</summary>
    public const int DefaultSeed = 42;

    /// <summary>Amplitude of the default handheld micro-shake, in document pixels.</summary>
    public const double DefaultHandheldAmplitudePx = 10;

    /// <summary>Roll of the default handheld micro-shake, in degrees.</summary>
    public const double DefaultHandheldRotationDeg = .8;

    /// <summary>Wobble rate of the default handheld micro-shake, in cycles per second.</summary>
    public const double DefaultHandheldFrequencyHz = 3.5;

    /// <summary>Frames an impact shake takes to drain to zero after the impact frame.</summary>
    public const int DefaultImpactDurationFrames = 14;

    /// <summary>Displacement magnitude of the default impact, in document pixels.</summary>
    public const double DefaultImpactAmplitudePx = 32;

    /// <summary>Roll magnitude of the default impact, in degrees.</summary>
    public const double DefaultImpactRotationDeg = 2.8;

    /// <summary>Exponential decay of the default impact over its window.</summary>
    public const double DefaultImpactDecayRate = 4.5;

    /// <summary>Displacement amplitude of the default breathing drift, in document pixels.</summary>
    public const double DefaultBreathingAmplitudePx = 6;

    /// <summary>Lens scale pulse of the default breathing drift, as a fraction of the layer scale.</summary>
    public const double DefaultBreathingScalePulse = .015;

    /// <summary>Longest window, in frames, one preset will rewrite (over a minute at 24 fps).</summary>
    public const int MaxShakeFrames = 2_000;

    /// <summary>Largest handheld or impact displacement, in document pixels.</summary>
    public const double MaxAmplitudePx = 2_000;

    /// <summary>Largest handheld or impact roll, in degrees.</summary>
    public const double MaxRotationDeg = 90;

    /// <summary>Fastest wobble the lattice field can resolve frame by frame, in cycles per second.</summary>
    public const double MaxFrequencyHz = 60;

    /// <summary>Longest impact decay window, in frames.</summary>
    public const int MaxImpactFrames = 480;

    /// <summary>Fastest exponential decay an impact may ask for.</summary>
    public const double MaxDecayRate = 20;

    /// <summary>Largest breathing scale pulse, as a fraction of the layer scale.</summary>
    public const double MaxScalePulse = .5;

    /// <summary>Octaves in the fractal field: enough texture without turning the shake into grain.</summary>
    private const int Octaves = 4;

    /// <summary>
    /// Share of the impact window spent easing the residual to zero. Without it the exponential
    /// would land on zero with a visible step; with it the last frame carries no offset at all.
    /// </summary>
    private const double TailFraction = .3;

    /// <summary>Wobble rate of an impact's displacement, in cycles per second: fast, broadband jitter.</summary>
    private const double ImpactFrequencyHz = 16;

    /// <summary>Wobble rate of an impact's roll, kept a little slower so the whip reads.</summary>
    private const double TwistFrequencyHz = 11;

    /// <summary>Seconds of one relaxed breath; longer windows breathe more than once.</summary>
    private const double BreathSeconds = 4;

    /// <summary>Ceiling on breathing cycles, so a very long window still reads as breathing.</summary>
    private const double MaxBreathCycles = 64;

    private const int DefaultTimelineFrames = 120;
    private const int DefaultFramesPerSecond = 24;

    private const double TwoPi = 2 * Math.PI;

    // Per-channel salts, so the three axes of one seed are uncorrelated fields.
    private const uint LateralXSalt = 0x1f3d5b79u;
    private const uint LateralYSalt = 0x7b1d3f57u;
    private const uint RollSalt = 0x9e3779b9u;
    private const uint SwingSalt = 0x51ed270bu;
    private const uint TwistSalt = 0x0f39a6c5u;

    // --- presets ---

    /// <summary>Which channels a preset writes.</summary>
    [Flags]
    private enum ShakeChannel
    {
        Position = 1,
        Rotation = 2,
        Scale = 4,
    }

    /// <summary>
    /// The offset one frame of a preset adds to the authored pose: a displacement in document
    /// pixels, a roll in degrees, and a multiplier for the layer scale (1 leaves it alone).
    /// </summary>
    private readonly record struct ShakeOffset(double DeltaX, double DeltaY, double DeltaRotation, double ScaleFactor);

    /// <summary>Where one planned frame sits inside the window a preset is writing.</summary>
    private readonly record struct ShakeTiming(int FramesPerSecond, double ElapsedSeconds, int WindowFrames)
    {
        /// <summary>Length of the whole window in seconds; zero for a degenerate window.</summary>
        public double WindowSeconds => FramesPerSecond > 0 ? WindowFrames / (double)FramesPerSecond : 0;
    }

    /// <summary>One frame of one property that the preset decided to write.</summary>
    private readonly record struct PlannedKey(AnimationProperty Property, int Frame, double Value);

    // --- pure fields (no document, no history) ---

    /// <summary>
    /// The handheld field at <paramref name="seconds"/>: four octaves of lattice noise per axis,
    /// each returned in -1..1 so a caller scales it by its own amplitude. The field never repeats
    /// within a shot and its three axes are independent.
    /// </summary>
    /// <param name="seconds">Elapsed time from the start of the shake, in seconds.</param>
    /// <param name="frequencyHz">Wobble rate in cycles per second; the base octave's frequency.</param>
    /// <param name="seed">Deterministic seed: the same seed reproduces the same field.</param>
    /// <returns>Normalized X and Y wobble and roll wobble, each in -1..1.</returns>
    public static (double X, double Y, double Rotation) HandheldOffset(double seconds, double frequencyHz, int seed)
    {
        double time = (double.IsFinite(seconds) ? Math.Max(0, seconds) : 0)
            * (double.IsFinite(frequencyHz) ? Math.Max(0, frequencyHz) : DefaultHandheldFrequencyHz);
        return (Fbm(time, seed, LateralXSalt), Fbm(time + 13.7, seed, LateralYSalt), Fbm(time + 27.3, seed, RollSalt));
    }

    /// <summary>
    /// The trauma envelope: exactly 1 on the impact instant, an exponential drain of
    /// <paramref name="decayRate"/> over the normalized window, and exactly 0 on every frame before
    /// the hit and from the last frame of the window onward. The tail is a smoothstep, so the
    /// residual reaches zero with no step.
    /// </summary>
    /// <param name="elapsedSeconds">Time since the impact, in seconds.</param>
    /// <param name="durationSeconds">How long the whole decay lasts, in seconds.</param>
    /// <param name="decayRate">Exponential decay over the normalized window; larger is a shorter jolt.</param>
    /// <returns>The envelope in 0..1.</returns>
    public static double ImpactEnvelope(double elapsedSeconds, double durationSeconds, double decayRate)
    {
        if (!double.IsFinite(elapsedSeconds) || !(durationSeconds > 0)) return 0;
        if (elapsedSeconds < 0 || elapsedSeconds >= durationSeconds) return 0;
        if (elapsedSeconds <= 0) return 1;

        double rate = double.IsFinite(decayRate) && decayRate > 0 ? decayRate : DefaultImpactDecayRate;
        double decay = Math.Exp(-rate * elapsedSeconds / durationSeconds);
        double tail = durationSeconds * TailFraction;
        double remaining = tail > 0 ? (durationSeconds - elapsedSeconds) / tail : 0;
        if (remaining >= 1) return decay;
        double fade = Math.Max(0, remaining);
        return decay * fade * fade * (3 - 2 * fade);
    }

    /// <summary>
    /// The impact field: a unit jolt whose magnitude is exactly <see cref="ImpactEnvelope"/> and
    /// whose direction is a fast lattice-noise swing, plus a roll that starts at exactly +1 (or -1
    /// for an odd seed) and whips from there. Because the swing is written in polar form the
    /// displacement magnitude is the envelope itself — the impact frame is the peak by
    /// construction, and the last frame of the window is exactly zero on every channel.
    /// </summary>
    /// <param name="elapsedSeconds">Time since the impact, in seconds.</param>
    /// <param name="durationSeconds">How long the whole decay lasts, in seconds.</param>
    /// <param name="decayRate">Exponential decay over the normalized window.</param>
    /// <param name="seed">Deterministic seed: the same seed reproduces the same jolt.</param>
    /// <returns>Normalized X and Y displacement and roll, each in -1..1 and zero after the window.</returns>
    public static (double X, double Y, double Rotation) ImpactOffset(
        double elapsedSeconds, double durationSeconds, double decayRate, int seed)
    {
        double envelope = ImpactEnvelope(elapsedSeconds, durationSeconds, decayRate);
        if (envelope <= 0) return (0, 0, 0);

        double time = Math.Max(0, elapsedSeconds);
        // Polar form, not two independent channels: the radius is the envelope, so no frame of the
        // window can exceed the impact frame's peak.
        double swing = TwoPi * Fbm(time * ImpactFrequencyHz, seed, SwingSalt);
        // The twist is measured from the impact instant, so the frame lands on a full roll and then
        // whips away from it instead of starting on an arbitrary phase.
        double twist = TwoPi * (Fbm(time * TwistFrequencyHz, seed, TwistSalt) - Fbm(0, seed, TwistSalt));
        if ((seed & 1) != 0) twist = Math.PI - twist;
        return (envelope * Math.Cos(swing), envelope * Math.Sin(swing), envelope * Math.Cos(twist));
    }

    /// <summary>
    /// The breathing field at <paramref name="progress"/>: a single inhale and exhale that is
    /// exactly at rest on both ends of the window. The lateral sway is a share of the amplitude, the
    /// rise and fall the other, and the third channel is the lens pulse in 0..1.
    /// </summary>
    /// <param name="progress">Position inside the window, 0 on the first frame and 1 on the last.</param>
    /// <param name="cycles">Slow sway cycles across the window; at least one.</param>
    /// <returns>Normalized X and Y drift in -1..1 and a scale pulse in 0..1.</returns>
    public static (double X, double Y, double Pulse) BreathingOffset(double progress, double cycles = 1)
    {
        if (!double.IsFinite(progress) || progress <= 0 || progress >= 1) return (0, 0, 0);

        double count = double.IsFinite(cycles) && cycles >= 1 ? cycles : 1;
        double breath = Math.Sin(Math.PI * progress);
        double swing = Math.Sin(TwoPi * progress * count);
        double rise = -Math.Cos(Math.PI * progress);
        return (breath * swing * .5, breath * rise * .5, breath);
    }

    // --- presets ---

    /// <summary>
    /// Adds an organic handheld micro-shake over frames <paramref name="startFrame"/> through
    /// <paramref name="endFrame"/>. Every frame of the window gets one sampled key per channel on
    /// top of the pose the layer already holds there, so authored keyframes keep their shape and
    /// simply wobble. The frame before the window keeps the authored pose — without that brace a
    /// shake starting mid-shot would drag the frames before it toward the first wobble — and clip
    /// in and out points are left alone, exactly like an AE <c>wiggle()</c>.
    /// </summary>
    /// <param name="document">The open document; the preset publishes one undo step on it.</param>
    /// <param name="layerId">Drawable layer or text layer to shake; folders and adjustments are out.</param>
    /// <param name="startFrame">First shaken frame, inclusive.</param>
    /// <param name="endFrame">Last shaken frame, inclusive.</param>
    /// <param name="amplitudePx">Peak displacement in document pixels.</param>
    /// <param name="rotationDeg">Peak roll in degrees.</param>
    /// <param name="frequencyHz">Wobble rate in cycles per second.</param>
    /// <param name="seed">Deterministic seed; the same seed reproduces the same shake.</param>
    /// <returns>
    /// <see langword="true"/> when the keys were committed as one history step;
    /// <see langword="false"/> when the layer, the window or a parameter is refused, in which case
    /// the document is unchanged.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is null.</exception>
    public static bool ApplyHandheldShake(
        EditorDocument document,
        Guid layerId,
        int startFrame,
        int endFrame,
        double amplitudePx = DefaultHandheldAmplitudePx,
        double rotationDeg = DefaultHandheldRotationDeg,
        double frequencyHz = DefaultHandheldFrequencyHz,
        int seed = DefaultSeed)
    {
        if (!Within(amplitudePx, 0, MaxAmplitudePx) || !Within(rotationDeg, 0, MaxRotationDeg)
            || !Within(frequencyHz, .01, MaxFrequencyHz)) return false;
        if (amplitudePx <= 0 && rotationDeg <= 0) return false;

        return ApplyShake(document, layerId, startFrame, endFrame,
            ShakeChannel.Position | ShakeChannel.Rotation,
            timing =>
            {
                var (x, y, roll) = HandheldOffset(timing.ElapsedSeconds, frequencyHz, seed);
                return new(x * amplitudePx, y * amplitudePx, roll * rotationDeg, 1);
            }, "CameraShakeHandheld");
    }

    /// <summary>
    /// Adds a heavy impact shake that slams on <paramref name="impactFrame"/> and drains to exactly
    /// zero <paramref name="durationFrames"/> frames later. The impact frame carries the full
    /// <paramref name="peakAmplitudePx"/> displacement and <paramref name="peakRotationDeg"/> roll;
    /// the envelope alone sets the decay, and the last frame of the window is written back to the
    /// authored pose, so the camera never keeps an offset after the hit. The frame before the impact
    /// keeps the authored pose, so the hit lands as a cut rather than as a ramp, and frames earlier
    /// than the window are left exactly as they were.
    /// </summary>
    /// <param name="document">The open document; the preset publishes one undo step on it.</param>
    /// <param name="layerId">Drawable layer or text layer to shake; folders and adjustments are out.</param>
    /// <param name="impactFrame">The frame the hit lands on, and the frame of peak amplitude.</param>
    /// <param name="durationFrames">Frames of decay after the impact, at least 2 and at most
    /// <see cref="MaxImpactFrames"/>; the window ends on <c>impactFrame + durationFrames</c>.</param>
    /// <param name="peakAmplitudePx">Peak displacement in document pixels, reached on the impact frame.</param>
    /// <param name="peakRotationDeg">Peak roll in degrees, reached on the impact frame.</param>
    /// <param name="decayRate">Exponential decay over the window; larger is a shorter jolt.</param>
    /// <param name="seed">Deterministic seed; the same seed reproduces the same impact.</param>
    /// <returns>
    /// <see langword="true"/> when the keys were committed as one history step;
    /// <see langword="false"/> when the layer, the window or a parameter is refused, in which case
    /// the document is unchanged.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is null.</exception>
    public static bool ApplyImpactTraumaShake(
        EditorDocument document,
        Guid layerId,
        int impactFrame,
        int durationFrames = DefaultImpactDurationFrames,
        double peakAmplitudePx = DefaultImpactAmplitudePx,
        double peakRotationDeg = DefaultImpactRotationDeg,
        double decayRate = DefaultImpactDecayRate,
        int seed = DefaultSeed)
    {
        if (!Within(peakAmplitudePx, 0, MaxAmplitudePx) || !Within(peakRotationDeg, 0, MaxRotationDeg)
            || !Within(decayRate, .01, MaxDecayRate)) return false;
        if (durationFrames is < 2 or > MaxImpactFrames || impactFrame < 0) return false;
        if (peakAmplitudePx <= 0 && peakRotationDeg <= 0) return false;

        int lastFrame = impactFrame + durationFrames;
        if ((long)lastFrame + 1 > ProjectTimeline.MaxFrames) return false;

        return ApplyShake(document, layerId, impactFrame, lastFrame,
            ShakeChannel.Position | ShakeChannel.Rotation,
            timing =>
            {
                // The decay spans the frames after the impact, not the brace before it.
                double durationSeconds = durationFrames / (double)timing.FramesPerSecond;
                var (x, y, roll) = ImpactOffset(timing.ElapsedSeconds, durationSeconds, decayRate, seed);
                return new(x * peakAmplitudePx, y * peakAmplitudePx, roll * peakRotationDeg, 1);
            }, "CameraShakeImpact");
    }

    /// <summary>
    /// Adds a quiet breathing drift: one slow inhale and exhale across the window, so the frame
    /// sways and rises by at most <paramref name="amplitudePx"/> while the lens pulses
    /// <paramref name="scalePulse"/> at the top of the breath. The first and last frames are written
    /// back to the authored pose exactly, so the shot starts and ends at rest.
    /// </summary>
    /// <param name="document">The open document; the preset publishes one undo step on it.</param>
    /// <param name="layerId">Drawable layer or text layer to drift; folders and adjustments are out.</param>
    /// <param name="startFrame">First drifting frame, inclusive.</param>
    /// <param name="endFrame">Last drifting frame, inclusive; at least two frames after the first.</param>
    /// <param name="amplitudePx">Peak drift in document pixels, reached inside the window.</param>
    /// <param name="scalePulse">Lens scale pulse at the top of the breath, as a fraction of the scale.</param>
    /// <returns>
    /// <see langword="true"/> when the keys were committed as one history step;
    /// <see langword="false"/> when the layer, the window or a parameter is refused, in which case
    /// the document is unchanged.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is null.</exception>
    public static bool ApplySubtleBreathingDrift(
        EditorDocument document,
        Guid layerId,
        int startFrame,
        int endFrame,
        double amplitudePx = DefaultBreathingAmplitudePx,
        double scalePulse = DefaultBreathingScalePulse)
    {
        if (!Within(amplitudePx, 0, MaxAmplitudePx) || !Within(scalePulse, 0, MaxScalePulse)) return false;
        if (amplitudePx <= 0 && scalePulse <= 0) return false;
        if (endFrame - startFrame < 2) return false;

        return ApplyShake(document, layerId, startFrame, endFrame,
            ShakeChannel.Position | ShakeChannel.Scale,
            timing =>
            {
                double window = timing.WindowSeconds;
                if (!(window > 0)) return new(0, 0, 0, 1);
                double progress = timing.ElapsedSeconds / window;
                double cycles = Math.Clamp(Math.Round(window / BreathSeconds, MidpointRounding.AwayFromZero), 1, MaxBreathCycles);
                var (x, y, pulse) = BreathingOffset(progress, cycles);
                return new(x * amplitudePx, y * amplitudePx, 0, 1 + scalePulse * pulse);
            }, "CameraShakeBreathing");
    }

    // --- names ---

    /// <summary>The tool-safe name of a preset: <c>impactTrauma</c> rather than <c>ImpactTrauma</c>.</summary>
    public static string Name(CameraShakePreset preset) => preset switch
    {
        CameraShakePreset.Handheld => "handheld",
        CameraShakePreset.ImpactTrauma => "impactTrauma",
        CameraShakePreset.BreathingDrift => "breathingDrift",
        _ => "handheld",
    };

    /// <summary>
    /// Reads a preset name from a tool call or a saved preset: the tool name, the member name, and
    /// the short spellings a caller is likely to type (<c>impact</c>, <c>trauma</c>,
    /// <c>breathing</c>, <c>drift</c>).
    /// </summary>
    public static bool TryParseName(string? name, out CameraShakePreset preset)
    {
        string? text = name?.Trim().ToLowerInvariant();
        preset = CameraShakePreset.Handheld;
        if (text is "handheld" or "handheldshake") return true;
        if (text is "impact" or "trauma" or "impacttrauma" or "impacttraumashake" or "traumadecayshake")
        {
            preset = CameraShakePreset.ImpactTrauma;
            return true;
        }
        if (text is "breathing" or "drift" or "breathingdrift" or "subtlebreathingdrift" or "breathingdriftshake")
        {
            preset = CameraShakePreset.BreathingDrift;
            return true;
        }
        return false;
    }

    // --- plumbing ---

    /// <summary>
    /// Plans the whole window from the document as it stands, then writes the keys inside one
    /// automation draft and publishes them as a single history step. Planning first is what lets a
    /// refused request leave the document untouched: nothing is opened until every frame is known to
    /// be valid.
    /// </summary>
    private static bool ApplyShake(
        EditorDocument document,
        Guid layerId,
        int firstFrame,
        int lastFrame,
        ShakeChannel channels,
        Func<ShakeTiming, ShakeOffset> sample,
        string operation)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (layerId == Guid.Empty || firstFrame < 0 || lastFrame <= firstFrame) return false;
        if (lastFrame - firstFrame >= MaxShakeFrames || (long)lastFrame + 1 > ProjectTimeline.MaxFrames) return false;

        var manifest = document.Snapshot.Manifest;
        if (manifest.Layers.FirstOrDefault(candidate => candidate.Id == layerId) is not { } layer) return false;
        // Groups and adjustment layers carry no placement of their own, so there is nothing to shake.
        if (layer.IsGroupOrFalse || layer.Adjustment is not null) return false;
        if (!document.CanEditLayer(layerId, LayerLocks.Position) || !document.CanEditLayer(layerId, LayerLocks.None)) return false;

        var properties = ChannelProperties(channels);
        if (!TryPlan(manifest, layer, firstFrame, lastFrame, properties, sample, out var plan, out int firstKey, out int lastKey))
            return false;
        // The plan starts on its lead-in key when the window's first frame already carries an offset.
        int removeFrom = plan.Count > 0 ? plan[0].Frame : firstKey;
        if (!FitsKeyframeBudget(manifest, properties, removeFrom, lastKey, plan.Count)) return false;

        try
        {
            var edit = document.PrepareAutomation(draft =>
            {
                if (!PrepareTimeline(draft, lastFrame + 1))
                    throw new InvalidOperationException($"The {operation} preset could not fit the timeline.");
                WriteKeys(draft, layerId, properties, plan, removeFrom, lastKey);
            }, operation);
            return edit.Commit();
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or ProjectFormatException)
        {
            return false;
        }
    }

    /// <summary>
    /// The properties a preset writes, in the order the plan interleaves them.
    /// </summary>
    private static AnimationProperty[] ChannelProperties(ShakeChannel channels)
    {
        var properties = new List<AnimationProperty>(4);
        if ((channels & ShakeChannel.Position) != 0)
        {
            properties.Add(AnimationProperty.PositionX);
            properties.Add(AnimationProperty.PositionY);
        }
        if ((channels & ShakeChannel.Rotation) != 0) properties.Add(AnimationProperty.Rotation);
        if ((channels & ShakeChannel.Scale) != 0)
        {
            properties.Add(AnimationProperty.ScaleX);
            properties.Add(AnimationProperty.ScaleY);
        }
        return [.. properties];
    }

    /// <summary>
    /// Samples the authored pose of every frame in the window and adds the preset's offset, in the
    /// track's own key space (a media clip stores keys at its source offset). The plan also starts
    /// with one lead-in key that repeats the authored pose immediately before a window whose first
    /// frame already carries an offset: without it the segment leading into the window would lose
    /// its hold and the frames before a mid-timeline hit would drift toward a peak that has not
    /// happened yet. Returns false when a resulting value is outside what the timeline can hold, so
    /// the caller refuses instead of writing a key the validator would reject.
    /// </summary>
    private static bool TryPlan(
        ProjectManifest manifest,
        ProjectLayerRecord layer,
        int firstFrame,
        int lastFrame,
        IReadOnlyList<AnimationProperty> properties,
        Func<ShakeTiming, ShakeOffset> sample,
        out List<PlannedKey> plan,
        out int firstKey,
        out int lastKey)
    {
        plan = new((lastFrame - firstFrame + 2) * properties.Count);
        var timeline = manifest.Timeline;
        var track = timeline?.Tracks.FirstOrDefault(candidate => candidate.LayerId == layer.Id);
        int framesPerSecond = timeline?.FramesPerSecond ?? DefaultFramesPerSecond;
        // A media clip keeps its keys at the source time behind the clip's in point.
        int offset = track?.ContentOffsetFrames is { } contentOffset ? contentOffset - track.InFrame : 0;
        firstKey = firstFrame + offset;
        lastKey = lastFrame + offset;
        if (firstKey < 0) return false;

        var timing = new ShakeTiming(framesPerSecond, 0, lastFrame - firstFrame);
        var firstOffset = sample(timing);
        if (firstFrame > 0 && firstKey > 0 && !IsResting(firstOffset)
            && !TryPlanLeadIn(track, layer, properties, firstKey - 1, plan))
            return false;

        for (int frame = firstFrame; frame <= lastFrame; frame++)
        {
            double elapsed = (frame - firstFrame) / (double)framesPerSecond;
            var offsetAtFrame = frame == firstFrame
                ? firstOffset
                : sample(new ShakeTiming(timing.FramesPerSecond, elapsed, timing.WindowFrames));
            int keyFrame = frame + offset;
            foreach (var property in properties)
            {
                double value = property switch
                {
                    AnimationProperty.PositionX => Sample(track, property, keyFrame, layer.Transform.Center.X) + offsetAtFrame.DeltaX,
                    AnimationProperty.PositionY => Sample(track, property, keyFrame, layer.Transform.Center.Y) + offsetAtFrame.DeltaY,
                    AnimationProperty.Rotation => Sample(track, property, keyFrame, layer.Transform.Rotation) + offsetAtFrame.DeltaRotation,
                    AnimationProperty.ScaleX => Sample(track, property, keyFrame, 1) * offsetAtFrame.ScaleFactor,
                    AnimationProperty.ScaleY => Sample(track, property, keyFrame, 1) * offsetAtFrame.ScaleFactor,
                    _ => double.NaN,
                };
                if (!ProjectTimeline.ValidValue(property, value)) return false;
                plan.Add(new(property, keyFrame, value));
            }
        }
        return true;
    }

    /// <summary>Plans the key that holds the authored pose on the frame before a shaking window.</summary>
    private static bool TryPlanLeadIn(
        LayerAnimationTrack? track,
        ProjectLayerRecord layer,
        IReadOnlyList<AnimationProperty> properties,
        int keyFrame,
        List<PlannedKey> plan)
    {
        foreach (var property in properties)
        {
            double value = property switch
            {
                AnimationProperty.PositionX => Sample(track, property, keyFrame, layer.Transform.Center.X),
                AnimationProperty.PositionY => Sample(track, property, keyFrame, layer.Transform.Center.Y),
                AnimationProperty.Rotation => Sample(track, property, keyFrame, layer.Transform.Rotation),
                AnimationProperty.ScaleX or AnimationProperty.ScaleY => Sample(track, property, keyFrame, 1),
                _ => double.NaN,
            };
            if (!ProjectTimeline.ValidValue(property, value)) return false;
            plan.Add(new(property, keyFrame, value));
        }
        return true;
    }

    /// <summary>Whether an offset leaves the authored pose exactly where it was.</summary>
    private static bool IsResting(ShakeOffset offset) =>
        offset.DeltaX == 0 && offset.DeltaY == 0 && offset.DeltaRotation == 0 && offset.ScaleFactor == 1;

    /// <summary>The authored value of one property at a key frame, or the layer's resting pose.</summary>
    private static double Sample(LayerAnimationTrack? track, AnimationProperty property, int frame, double fallback) =>
        track is null ? fallback : AnimationEvaluator.Sample(track.Keys(property), frame, fallback);

    /// <summary>
    /// Whether replacing the window's keys still fits the timeline's ceiling, counted from the
    /// document rather than after the fact: a refused shake must not depend on a later throw.
    /// </summary>
    private static bool FitsKeyframeBudget(
        ProjectManifest manifest, IReadOnlyList<AnimationProperty> properties, int firstKey, int lastKey, int planned)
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

    /// <summary>Creates the timeline if needed and grows it so <paramref name="endExclusive"/> fits.</summary>
    private static bool PrepareTimeline(EditorDocument draft, int endExclusive)
    {
        var timeline = draft.Snapshot.Manifest.Timeline;
        if (timeline is not null && timeline.DurationFrames >= endExclusive) return true;
        int duration = Math.Max(timeline?.DurationFrames ?? DefaultTimelineFrames, endExclusive);
        if (duration > ProjectTimeline.MaxFrames) return false;
        return draft.SetAnimationSettings(duration, timeline?.FramesPerSecond ?? DefaultFramesPerSecond, timeline?.Loop ?? true);
    }

    /// <summary>
    /// Owns the window in the draft: drops the layer's own keys on the touched properties inside the
    /// planned range, then writes the planned keys on top of a fresh track. A layer that had no track
    /// gets one that spans the whole timeline, so nothing about its visibility changes.
    /// </summary>
    private static void WriteKeys(
        EditorDocument draft,
        Guid layerId,
        IReadOnlyList<AnimationProperty> properties,
        IReadOnlyList<PlannedKey> plan,
        int removeFrom,
        int lastKey)
    {
        var timeline = draft.Snapshot.Manifest.Timeline
            ?? throw new InvalidOperationException("The shake preset needs a timeline.");
        var track = timeline.Tracks.FirstOrDefault(candidate => candidate.LayerId == layerId);
        if (track is null)
        {
            track = new LayerAnimationTrack { LayerId = layerId, InFrame = 0, OutFrame = timeline.DurationFrames };
            timeline.Tracks.Add(track);
        }
        foreach (var property in properties)
            track.Keys(property).RemoveAll(key => key.Frame >= removeFrom && key.Frame <= lastKey);

        foreach (var planned in plan)
        {
            var keys = track.Keys(planned.Property);
            keys.Add(new AnimationKeyframe { Frame = planned.Frame, Value = planned.Value, Interpolation = "linear" });
        }
        foreach (var property in properties)
            track.Keys(property).Sort(static (left, right) => left.Frame.CompareTo(right.Frame));

        draft.Snapshot.Manifest.ActiveLayerId = layerId;
    }

    /// <summary>
    /// Four octaves of the renderer's lattice noise, the same deterministic field the creative
    /// camera-shake effect draws with: <c>1/2</c> weight per octave, so the field stays in -1..1 and
    /// the fine detail never dominates the hand.
    /// </summary>
    private static double Fbm(double time, int seed, uint salt)
    {
        double sum = 0, total = 0, amplitude = 1, frequency = 1;
        for (int octave = 0; octave < Octaves; octave++)
        {
            sum += CreativeEffectRenderer.Noise(time * frequency, Channel(seed, salt, octave)) * amplitude;
            total += amplitude;
            amplitude *= .5;
            frequency *= 2.03;
        }
        return total > 0 ? sum / total : 0;
    }

    /// <summary>The seed of one octave of one channel: decorrelated lattice tables for every axis.</summary>
    private static uint Channel(int seed, uint salt, int octave) =>
        unchecked((uint)seed * 0x9e3779b1u + salt + (uint)octave * 0x85ebca6bu);

    /// <summary>A finite number inside an inclusive range.</summary>
    private static bool Within(double value, double minimum, double maximum) =>
        double.IsFinite(value) && value >= minimum && value <= maximum;
}
