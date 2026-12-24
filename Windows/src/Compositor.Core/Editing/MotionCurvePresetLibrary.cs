namespace Compositor.Core;

/// <summary>The physical and inertial curve families <see cref="MotionCurvePresetLibrary"/> can bake.</summary>
public enum MotionCurvePreset
{
    /// <summary>
    /// Damped harmonic spring entrance: the layer starts displaced by the requested offset, races
    /// through its target, rebounds around it and settles exactly on the authored pose.
    /// </summary>
    SpringSlideIn,

    /// <summary>
    /// Elastic overshoot pop: the scale springs from the starting value through the target by the
    /// requested overshoot, then bounces back and lands on the target scale.
    /// </summary>
    ElasticPopScale,

    /// <summary>
    /// Anticipation whip: the layer winds up away from the travel direction first, then fires
    /// through the target at speed, rebounds once and stops on it.
    /// </summary>
    AnticipationWhip,

    /// <summary>
    /// Cinematic S-curve settle: a quintic speed ramp that leaves and arrives at rest, with the
    /// travel weighted toward the head so the last third of the window is a long, soft brake.
    /// </summary>
    SmoothSettleRotate,
}

/// <summary>
/// After Effects grade physical motion curves: four deterministic presets that bake a spring, an
/// elastic pop, an anticipation whip and an S-curve settle onto one layer's transform track as one
/// ordinary key per frame.
/// <para>
/// The curve sampling functions are pure math — no document, no state and no exceptions — so a
/// segment can be checked frame by frame and reused by any caller that samples a segment itself:
/// </para>
/// <list type="bullet">
/// <item><see cref="EvaluateDampedSpring"/>: the unit-step response of a mass-spring-damper, from
/// exactly 0 to exactly 1 with the natural overshoot of the requested stiffness and damping.</item>
/// <item><see cref="EvaluateElasticPop"/>: the same oscillator with its damping ratio solved from
/// the requested rebound, so <c>overshoot</c> is the peak the curve actually reaches.</item>
/// <item><see cref="EvaluateAnticipationWhip"/>: a wind-up that ends at <c>-pullbackRatio</c>, then
/// a damped release that crosses the target and lands on it.</item>
/// <item><see cref="EvaluateSettleCurve"/>: a monotone quintic S-curve, 0 at the first frame and 1
/// at the last, with zero velocity and zero acceleration at both ends.</item>
/// </list>
/// <para>
/// Every bake opens one detached automation draft, writes all of its keys there and publishes a
/// single history step, so one <c>Undo()</c> puts the document back exactly as it was, and the
/// resulting manifest passes <see cref="ProjectValidator.Validate"/> with no errors. Sampled keys
/// use linear interpolation, which makes the curve exact under the editor's existing evaluator
/// instead of relying on the two-key "smooth" ease, and every value is clamped to what the property
/// can hold. A request is refused before anything is written when the layer is a folder or an
/// adjustment layer, is locked, the window is empty or too long, or a parameter is outside its
/// documented range.
/// </para>
/// </summary>
public static class MotionCurvePresetLibrary
{
    /// <summary>Stiffness of the default spring, as the square of its natural angular frequency.</summary>
    public const double DefaultStiffness = 180;

    /// <summary>Damping of the default spring, as the damping coefficient of a unit mass.</summary>
    public const double DefaultDamping = 14;

    /// <summary>Rebound of the default elastic pop, as a fraction of the travel.</summary>
    public const double DefaultOvershoot = .22;

    /// <summary>Wind-up of the default anticipation whip, as a fraction of the travel.</summary>
    public const double DefaultPullbackRatio = .18;

    /// <summary>Weakest spring a bake accepts: one radian per second of natural frequency.</summary>
    public const double MinStiffness = 1;

    /// <summary>Stiffest spring a bake accepts, fast enough to read as a snap rather than as shimmer.</summary>
    public const double MaxStiffness = 10_000;

    /// <summary>Lightest damping a bake accepts; lower than this never settles inside one second.</summary>
    public const double MinDamping = .5;

    /// <summary>Heaviest damping a bake accepts; above this every spring is an overdamped crawl.</summary>
    public const double MaxDamping = 500;

    /// <summary>Largest entrance offset or whip travel, in document pixels.</summary>
    public const double MaxOffsetPx = 100_000;

    /// <summary>Largest starting or ending rotation, in degrees.</summary>
    public const double MaxRotationDeg = 10_000;

    /// <summary>Largest elastic rebound, as a fraction of the travel.</summary>
    public const double MaxOvershoot = .6;

    /// <summary>Largest anticipation wind-up, as a fraction of the travel.</summary>
    public const double MaxPullbackRatio = 1;

    /// <summary>Smallest scale the timeline validates, and the smallest a pop can start from.</summary>
    public const double MinScale = .001;

    /// <summary>Largest scale the timeline validates.</summary>
    public const double MaxScale = 1_000;

    /// <summary>
    /// Longest window one bake will stamp, in frames. Two thousand frames is over a minute at
    /// 24 fps and keeps the written keys well inside <see cref="ProjectTimeline.MaxKeyframes"/>.
    /// </summary>
    public const int MaxCurveFrames = 2_000;

    /// <summary>Timeline length a bake creates when the document has no timeline yet.</summary>
    public const int FallbackDurationFrames = 120;

    /// <summary>Frame rate a bake assumes when the document has no timeline yet.</summary>
    public const int DefaultFramesPerSecond = 24;

    /// <summary>
    /// Share of the anticipation window spent winding up before the whip fires. A quarter of the
    /// window reads as a deliberate wind-up; shorter is a twitch and longer is a stall.
    /// </summary>
    private const double AnticipationShare = .24;

    /// <summary>Exponential decay of the whip's release, per unit of the whip phase.</summary>
    private const double WhipDecay = 4.6;

    /// <summary>
    /// Phase of the whip's release, in half turns. 1.5 half turns is three quarters of a cycle,
    /// which lands the release exactly on its target while leaving room for one visible rebound.
    /// </summary>
    private const double WhipTurns = 1.5;

    /// <summary>Point in the pop window where the first rebound peaks, as a share of the window.</summary>
    private const double ElasticPeakShare = .32;

    /// <summary>
    /// Damping ratio floor for a pop. Without it a nearly undamped oscillator would still be
    /// swinging when the window closes and the landing would have to hide a large residual.
    /// </summary>
    private const double MinElasticRatio = .05;

    /// <summary>
    /// Head weight of the settle clock. The clock runs slightly ahead through the middle of the
    /// move, so more of the travel happens early and the last stretch is a longer, softer brake.
    /// </summary>
    private const double SettleClockBias = .18;

    /// <summary>
    /// Exponent of the landing window that takes the spring's residual to exactly zero. The window
    /// is still 0.999 at the first overshoot and only bites over the last few percent of the curve.
    /// </summary>
    private const double LandingPower = 6;

    /// <summary>Distance from 1 inside which a damping ratio is treated as critically damped.</summary>
    private const double CriticalTolerance = 1e-9;

    private static readonly AnimationProperty[] PositionProperties =
        [AnimationProperty.PositionX, AnimationProperty.PositionY];

    private static readonly AnimationProperty[] ScaleProperties =
        [AnimationProperty.ScaleX, AnimationProperty.ScaleY];

    private static readonly AnimationProperty[] RotationProperties = [AnimationProperty.Rotation];

    private static readonly AnimationProperty[] AllProperties = Enum.GetValues<AnimationProperty>();

    private static readonly MotionCurvePreset[] AllPresets = Enum.GetValues<MotionCurvePreset>();

    // ------------------------------------------------------------------ pure curves

    /// <summary>
    /// Evaluates the unit-step response of a damped harmonic spring: 0 at the start of the window,
    /// 1 on its last frame, and in between the natural overshoot and rebound of the requested
    /// stiffness and damping. Pure math — no document, no state and no exceptions.
    /// <para>
    /// The spring is a unit mass on a spring of <paramref name="stiffness"/> with a
    /// <paramref name="damping"/> damper, so its natural frequency is <c>sqrt(stiffness)</c> and its
    /// damping ratio is <c>damping / (2 * sqrt(stiffness))</c>. The defaults (180 and 14) are a
    /// little under 0.55 of critical: the curve passes its target by about 15 percent around a
    /// quarter of the way in, dips just below it near the middle and is at rest by the end, which is
    /// the shape an object thrown onto a mark by a spring looks like.
    /// </para>
    /// <para>
    /// The analytic response still leaves a fraction of a percent of residual when the window
    /// closes, and more when the spring is barely damped. A landing window multiplies that residual
    /// by <c>1 - t^6</c>: it is 0.999 at the first overshoot, so the shape is untouched where the
    /// eye reads it, and it is exactly zero on the last sample, so a baked window always lands on
    /// the authored pose instead of parking a fraction of a pixel off it. Overdamped springs use the
    /// stable sum-of-exponentials form, so a very heavy damper cannot overflow into NaN.
    /// </para>
    /// </summary>
    /// <param name="t">Normalized progress through the window, 0 at the first frame and 1 at the last.</param>
    /// <param name="stiffness">Spring stiffness, as the square of its natural angular frequency.</param>
    /// <param name="damping">Damping coefficient of a unit mass; larger is a shorter, flatter settle.</param>
    /// <returns>
    /// Exactly 0 at <paramref name="t"/> 0, exactly 1 at 1, and otherwise the spring's displacement.
    /// It leaves 0–1 wherever the requested damping lets it overshoot.
    /// </returns>
    public static double EvaluateDampedSpring(double t, double stiffness = DefaultStiffness, double damping = DefaultDamping)
    {
        // A non-finite time has no meaningful interior; a non-finite or non-positive stiffness or a
        // non-finite or negative damper has no usable curve, and both fall back rather than throw.
        if (double.IsNaN(t)) return 0;
        if (t <= 0) return 0;
        if (t >= 1) return 1;
        if (!double.IsFinite(stiffness) || stiffness <= 0) stiffness = DefaultStiffness;
        if (!double.IsFinite(damping) || damping < 0) damping = DefaultDamping;

        double omega = Math.Sqrt(stiffness);
        double ratio = damping / (2 * omega);
        double landing = 1 - Math.Pow(t, LandingPower);
        return 1 - SpringResidual(omega, ratio, t) * landing;
    }

    /// <summary>
    /// Evaluates an elastic pop: the same damped spring, with its damping ratio solved backwards
    /// from <paramref name="overshoot"/> so the first rebound really peaks at <c>1 + overshoot</c>
    /// instead of at whatever a fixed damper happens to produce.
    /// <para>
    /// A second-order system overshoots its target by <c>exp(-pi*zeta/sqrt(1-zeta^2))</c>; inverting
    /// that relation turns the requested bounce into a damping ratio, and the natural frequency is
    /// then chosen so the rebound peaks a third of the way into the window. The curve is 0 at the
    /// start, 1 at the end and passes the target on the way, which is what makes a scale pop read as
    /// rubber rather than as a fade.
    /// </para>
    /// </summary>
    /// <param name="t">Normalized progress through the window, 0 at the first frame and 1 at the last.</param>
    /// <param name="overshoot">Peak rebound past the target, as a fraction of the travel; 0 is a plain settle.</param>
    /// <returns>Exactly 0 at <paramref name="t"/> 0, exactly 1 at 1, and up to <c>1 + overshoot</c> in between.</returns>
    public static double EvaluateElasticPop(double t, double overshoot = DefaultOvershoot)
    {
        if (double.IsNaN(t)) return 0;
        if (t <= 0) return 0;
        if (t >= 1) return 1;
        if (!double.IsFinite(overshoot)) overshoot = DefaultOvershoot;
        overshoot = Math.Clamp(overshoot, 0, MaxOvershoot);
        var (stiffness, damping) = ElasticSpring(overshoot);
        return EvaluateDampedSpring(t, stiffness, damping);
    }

    /// <summary>
    /// Evaluates the anticipation whip: the layer first winds up away from its target and reaches
    /// <c>-pullbackRatio</c> of the travel at a quarter of the window, then fires through the
    /// target, rebounds once and stops exactly on it.
    /// <para>
    /// The wind-up is a quarter sine, so it leaves rest at zero speed and hangs for an instant at
    /// the fully wound pose — the beat that makes an anticipation read. The release is a damped
    /// oscillation that starts exactly at that wound pose, crosses the target part way through and
    /// arrives on it with a decaying speed, so the layer whips and then settles instead of snapping
    /// to a stop.
    /// </para>
    /// </summary>
    /// <param name="t">Normalized progress through the window, 0 at the first frame and 1 at the last.</param>
    /// <param name="pullbackRatio">Depth of the wind-up, as a fraction of the travel.</param>
    /// <returns>
    /// Exactly 0 at <paramref name="t"/> 0, exactly 1 at 1, as low as <c>-pullbackRatio</c> during
    /// the wind-up and a little above 1 during the rebound.
    /// </returns>
    public static double EvaluateAnticipationWhip(double t, double pullbackRatio = DefaultPullbackRatio)
    {
        if (double.IsNaN(t)) return 0;
        if (t <= 0) return 0;
        if (t >= 1) return 1;
        if (!double.IsFinite(pullbackRatio)) pullbackRatio = DefaultPullbackRatio;
        pullbackRatio = Math.Clamp(pullbackRatio, 0, MaxPullbackRatio);

        if (t < AnticipationShare) return -pullbackRatio * Math.Sin(Math.PI * t / (2 * AnticipationShare));
        double release = (t - AnticipationShare) / (1 - AnticipationShare);
        // cos(1.5 * pi) is numerically -1.8e-16 rather than zero; the t >= 1 branch above lands the
        // curve exactly on 1, so the release only has to be continuous with it, not exact.
        return 1 - (1 + pullbackRatio) * Math.Exp(-WhipDecay * release) * Math.Cos(WhipTurns * Math.PI * release);
    }

    /// <summary>
    /// Evaluates the cinematic settle as a monotone S-curve: 0 on the first frame, 1 on the last,
    /// zero velocity and zero acceleration at both ends.
    /// <para>
    /// The shape is the quintic smootherstep — the curve with the softest possible departure and
    /// arrival — evaluated over a clock that runs slightly ahead through the middle of the move.
    /// That head weight makes the move cover more ground early and spend the last third of the
    /// window braking, which is what a camera move on a fluid head looks like next to a plain ease.
    /// Because both the clock and the smootherstep are monotone, the settle never reverses.
    /// </para>
    /// </summary>
    /// <param name="t">Normalized progress through the window, 0 at the first frame and 1 at the last.</param>
    /// <returns>Exactly 0 at <paramref name="t"/> 0, exactly 1 at 1, monotone in between.</returns>
    public static double EvaluateSettleCurve(double t)
    {
        if (double.IsNaN(t)) return 0;
        if (t <= 0) return 0;
        if (t >= 1) return 1;
        double clock = t + SettleClockBias * t * (1 - t);
        return clock * clock * clock * (clock * (clock * 6 - 15) + 10);
    }

    // ------------------------------------------------------------------ presets

    /// <summary>
    /// Bakes a damped spring slide-in onto one layer: on the first frame the layer is displaced by
    /// <paramref name="fromOffsetX"/>/<paramref name="fromOffsetY"/> from where it belongs, it
    /// crashes through that pose with the spring's natural overshoot and it lands exactly on the
    /// authored pose on the last frame. Any keyframes the layer already has inside the window are
    /// sampled and the spring offset is added on top of them, so a slide-in composes with motion
    /// that already exists instead of flattening it.
    /// </summary>
    /// <param name="doc">The open document; nothing is published when the request is refused.</param>
    /// <param name="layerId">Drawable or text layer to slide; folders and adjustments are out.</param>
    /// <param name="startFrame">First frame of the entrance, inclusive.</param>
    /// <param name="endFrame">Last frame of the entrance, inclusive; it holds the authored pose.</param>
    /// <param name="fromOffsetX">Horizontal displacement on the first frame, in document pixels.</param>
    /// <param name="fromOffsetY">Vertical displacement on the first frame, in document pixels.</param>
    /// <param name="stiffness">Spring stiffness; larger is a faster, tighter entrance.</param>
    /// <param name="damping">Spring damping; larger is a flatter settle with less rebound.</param>
    /// <returns>
    /// <see langword="true"/> when the keys were committed as one history step;
    /// <see langword="false"/> when the layer, the window or a parameter is refused, in which case
    /// the document is unchanged.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is null.</exception>
    public static bool ApplySpringSlideIn(
        EditorDocument doc,
        Guid layerId,
        int startFrame,
        int endFrame,
        double fromOffsetX,
        double fromOffsetY,
        double stiffness = DefaultStiffness,
        double damping = DefaultDamping)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!Within(fromOffsetX, -MaxOffsetPx, MaxOffsetPx) || !Within(fromOffsetY, -MaxOffsetPx, MaxOffsetPx)) return false;
        if (fromOffsetX == 0 && fromOffsetY == 0) return false;
        if (!Within(stiffness, MinStiffness, MaxStiffness) || !Within(damping, MinDamping, MaxDamping)) return false;
        if (!TryResolve(doc, layerId, startFrame, endFrame, PositionProperties,
            out var layer, out var track, out int offset, out int firstKey, out int lastKey)) return false;

        int frames = endFrame - startFrame + 1;
        var plan = new List<PlannedKey>(frames * PositionProperties.Length + PositionProperties.Length);
        for (int index = 0; index < frames; index++)
        {
            int keyFrame = startFrame + index + offset;
            // The spring is the distance already traveled, so the remaining offset starts at the
            // full displacement and reaches exactly zero on the last frame.
            double remaining = 1 - EvaluateDampedSpring(index / (double)(frames - 1), stiffness, damping);
            double x = Authored(track, AnimationProperty.PositionX, keyFrame, layer.Transform.Center.X) + fromOffsetX * remaining;
            double y = Authored(track, AnimationProperty.PositionY, keyFrame, layer.Transform.Center.Y) + fromOffsetY * remaining;
            if (!TryAdd(plan, AnimationProperty.PositionX, keyFrame, x)
                || !TryAdd(plan, AnimationProperty.PositionY, keyFrame, y)) return false;
        }

        return Commit(doc, layer, PositionProperties, plan, firstKey, lastKey, endFrame, "MotionCurveSpring");
    }

    /// <summary>
    /// Bakes an elastic pop onto one layer's scale: the scale springs from
    /// <paramref name="fromScale"/> through <paramref name="toScale"/> by the requested
    /// <paramref name="overshoot"/>, then bounces back onto the target and holds it.
    /// <para>
    /// A starting scale of zero is held at the smallest scale the timeline accepts, .001, so a layer
    /// can pop in from nothing without the request being refused; the first frame is then invisible
    /// rather than invalid. Both endpoints are written exactly as the caller asked for them.
    /// </para>
    /// </summary>
    /// <param name="doc">The open document; nothing is published when the request is refused.</param>
    /// <param name="layerId">Drawable or text layer to pop; folders and adjustments are out.</param>
    /// <param name="startFrame">First frame of the pop, inclusive.</param>
    /// <param name="endFrame">Last frame of the pop, inclusive; it holds the target scale.</param>
    /// <param name="fromScale">Scale on the first frame; 0 is clamped to the .001 the timeline accepts.</param>
    /// <param name="toScale">Scale on the last frame; at least .001 and at most 1000.</param>
    /// <param name="overshoot">Peak rebound past the target, as a fraction of the travel.</param>
    /// <returns>
    /// <see langword="true"/> when the keys were committed as one history step;
    /// <see langword="false"/> when the layer, the window or a parameter is refused, in which case
    /// the document is unchanged.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is null.</exception>
    public static bool ApplyElasticPopScale(
        EditorDocument doc,
        Guid layerId,
        int startFrame,
        int endFrame,
        double fromScale = 0.0,
        double toScale = 1.0,
        double overshoot = DefaultOvershoot)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!Within(fromScale, 0, MaxScale) || !Within(toScale, MinScale, MaxScale)) return false;
        if (fromScale == toScale) return false;
        if (!Within(overshoot, 0, MaxOvershoot)) return false;
        if (!TryResolve(doc, layerId, startFrame, endFrame, ScaleProperties,
            out var layer, out _, out int offset, out int firstKey, out int lastKey)) return false;

        double start = Math.Max(fromScale, MinScale);
        var (stiffness, damping) = ElasticSpring(overshoot);
        int frames = endFrame - startFrame + 1;
        var plan = new List<PlannedKey>(frames * ScaleProperties.Length);
        for (int index = 0; index < frames; index++)
        {
            int keyFrame = startFrame + index + offset;
            // The last frame is the caller's value itself rather than arithmetic that should be
            // close to it, so a baked pop always lands on the exact scale that was asked for.
            double value = index == frames - 1
                ? toScale
                : start + (toScale - start) * EvaluateDampedSpring(index / (double)(frames - 1), stiffness, damping);
            if (!TryAdd(plan, AnimationProperty.ScaleX, keyFrame, value)
                || !TryAdd(plan, AnimationProperty.ScaleY, keyFrame, value)) return false;
        }

        return Commit(doc, layer, ScaleProperties, plan, firstKey, lastKey, endFrame, "MotionCurvePop");
    }

    /// <summary>
    /// Bakes an anticipation whip onto one layer's position: the layer winds up
    /// <paramref name="pullbackRatio"/> of the travel away from where it is heading, fires through
    /// the target at speed, rebounds once and stops on it.
    /// <para>
    /// The travel is a displacement, not a position: the authored pose of every frame is sampled and
    /// the whip's offset is added on top of it, so a whip over a layer that is already moving drapes
    /// over that move. The first frame holds the authored pose exactly and the last frame holds it
    /// displaced by the full travel.
    /// </para>
    /// </summary>
    /// <param name="doc">The open document; nothing is published when the request is refused.</param>
    /// <param name="layerId">Drawable or text layer to whip; folders and adjustments are out.</param>
    /// <param name="startFrame">First frame of the whip, inclusive; it holds the authored pose.</param>
    /// <param name="endFrame">Last frame of the whip, inclusive; it holds the authored pose plus the travel.</param>
    /// <param name="deltaX">Horizontal travel of the whip, in document pixels.</param>
    /// <param name="deltaY">Vertical travel of the whip, in document pixels.</param>
    /// <param name="pullbackRatio">Depth of the wind-up, as a fraction of the travel.</param>
    /// <returns>
    /// <see langword="true"/> when the keys were committed as one history step;
    /// <see langword="false"/> when the layer, the window or a parameter is refused, in which case
    /// the document is unchanged.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is null.</exception>
    public static bool ApplyAnticipationWhip(
        EditorDocument doc,
        Guid layerId,
        int startFrame,
        int endFrame,
        double deltaX,
        double deltaY,
        double pullbackRatio = DefaultPullbackRatio)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!Within(deltaX, -MaxOffsetPx, MaxOffsetPx) || !Within(deltaY, -MaxOffsetPx, MaxOffsetPx)) return false;
        if (deltaX == 0 && deltaY == 0) return false;
        if (!Within(pullbackRatio, 0, MaxPullbackRatio)) return false;
        if (!TryResolve(doc, layerId, startFrame, endFrame, PositionProperties,
            out var layer, out var track, out int offset, out int firstKey, out int lastKey)) return false;

        int frames = endFrame - startFrame + 1;
        var plan = new List<PlannedKey>(frames * PositionProperties.Length + PositionProperties.Length);
        for (int index = 0; index < frames; index++)
        {
            int keyFrame = startFrame + index + offset;
            double travel = index == frames - 1 ? 1 : EvaluateAnticipationWhip(index / (double)(frames - 1), pullbackRatio);
            double x = Authored(track, AnimationProperty.PositionX, keyFrame, layer.Transform.Center.X) + deltaX * travel;
            double y = Authored(track, AnimationProperty.PositionY, keyFrame, layer.Transform.Center.Y) + deltaY * travel;
            if (!TryAdd(plan, AnimationProperty.PositionX, keyFrame, x)
                || !TryAdd(plan, AnimationProperty.PositionY, keyFrame, y)) return false;
        }

        return Commit(doc, layer, PositionProperties, plan, firstKey, lastKey, endFrame, "MotionCurveWhip");
    }

    /// <summary>
    /// Bakes a cinematic settle onto one layer's rotation: the roll travels from
    /// <paramref name="fromDeg"/> to <paramref name="toDeg"/> along the S-curve, arriving with no
    /// visible brake.
    /// <para>
    /// The two angles are absolute rotations rather than deltas, so the segment replaces whatever
    /// roll the layer had inside the window. Both endpoints are written exactly as the caller asked
    /// for them, and the sampled curve is monotone: a settle never reverses on its way to the mark.
    /// </para>
    /// </summary>
    /// <param name="doc">The open document; nothing is published when the request is refused.</param>
    /// <param name="layerId">Drawable or text layer to rotate; folders and adjustments are out.</param>
    /// <param name="startFrame">First frame of the settle, inclusive; it holds <paramref name="fromDeg"/>.</param>
    /// <param name="endFrame">Last frame of the settle, inclusive; it holds <paramref name="toDeg"/>.</param>
    /// <param name="fromDeg">Rotation on the first frame, in degrees.</param>
    /// <param name="toDeg">Rotation on the last frame, in degrees.</param>
    /// <returns>
    /// <see langword="true"/> when the keys were committed as one history step;
    /// <see langword="false"/> when the layer, the window or a parameter is refused, in which case
    /// the document is unchanged.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is null.</exception>
    public static bool ApplySmoothSettleRotate(
        EditorDocument doc,
        Guid layerId,
        int startFrame,
        int endFrame,
        double fromDeg,
        double toDeg)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!Within(fromDeg, -MaxRotationDeg, MaxRotationDeg) || !Within(toDeg, -MaxRotationDeg, MaxRotationDeg)) return false;
        if (fromDeg == toDeg) return false;
        if (!TryResolve(doc, layerId, startFrame, endFrame, RotationProperties,
            out var layer, out _, out int offset, out int firstKey, out int lastKey)) return false;

        int frames = endFrame - startFrame + 1;
        var plan = new List<PlannedKey>(frames + RotationProperties.Length);
        for (int index = 0; index < frames; index++)
        {
            int keyFrame = startFrame + index + offset;
            double value = index == frames - 1
                ? toDeg
                : fromDeg + (toDeg - fromDeg) * EvaluateSettleCurve(index / (double)(frames - 1));
            if (!TryAdd(plan, AnimationProperty.Rotation, keyFrame, value)) return false;
        }

        return Commit(doc, layer, RotationProperties, plan, firstKey, lastKey, endFrame, "MotionCurveSettle");
    }

    // ------------------------------------------------------------------ names

    /// <summary>The tool-safe name of a preset: <c>springSlideIn</c> rather than <c>SpringSlideIn</c>.</summary>
    public static string Name(MotionCurvePreset preset) => preset switch
    {
        MotionCurvePreset.SpringSlideIn => "springSlideIn",
        MotionCurvePreset.ElasticPopScale => "elasticPopScale",
        MotionCurvePreset.AnticipationWhip => "anticipationWhip",
        MotionCurvePreset.SmoothSettleRotate => "smoothSettleRotate",
        _ => "springSlideIn",
    };

    /// <summary>
    /// Reads a preset from a tool call or a saved preset: the tool name, the member name, and the
    /// short spellings a caller is likely to type (<c>spring</c>, <c>pop</c>, <c>whip</c>,
    /// <c>settle</c>).
    /// </summary>
    public static bool TryParseName(string? name, out MotionCurvePreset preset)
    {
        preset = MotionCurvePreset.SpringSlideIn;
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

        string lower = text.ToLowerInvariant();
        if (lower is "spring" or "springslide" or "dampedspring" or "slidein") return true;
        if (lower is "pop" or "popscale" or "elastic" or "elasticpop" or "bounce")
        {
            preset = MotionCurvePreset.ElasticPopScale;
            return true;
        }
        if (lower is "whip" or "whippan" or "anticipation" or "snap")
        {
            preset = MotionCurvePreset.AnticipationWhip;
            return true;
        }
        if (lower is "settle" or "smoothsettle" or "scurve" or "rotate" or "smooth")
        {
            preset = MotionCurvePreset.SmoothSettleRotate;
            return true;
        }
        return false;
    }

    // ------------------------------------------------------------------ plumbing

    /// <summary>One planned key: which property, which key-space frame and which value.</summary>
    private readonly record struct PlannedKey(AnimationProperty Property, int Frame, double Value);

    /// <summary>
    /// Checks everything a bake can decide before it touches anything — the layer exists and is not
    /// a folder or an adjustment layer, it is not position-locked, every property is one the layer
    /// carries, and the window is ordered, inside the engine's ceiling and inside the timeline.
    /// </summary>
    private static bool TryResolve(
        EditorDocument doc,
        Guid layerId,
        int startFrame,
        int endFrame,
        IReadOnlyList<AnimationProperty> properties,
        out ProjectLayerRecord layer,
        out LayerAnimationTrack? track,
        out int offset,
        out int firstKey,
        out int lastKey)
    {
        layer = null!;
        track = null;
        offset = 0;
        firstKey = 0;
        lastKey = 0;
        if (layerId == Guid.Empty || startFrame < 0 || endFrame <= startFrame) return false;
        // A single bake writes one key per frame of the window, so the window itself is the budget.
        if (endFrame - startFrame + 1 > MaxCurveFrames) return false;
        if ((long)endFrame + 1 > ProjectTimeline.MaxFrames) return false;

        var manifest = doc.Snapshot.Manifest;
        if (manifest.Layers.FirstOrDefault(candidate => candidate.Id == layerId) is not { } candidate) return false;
        // A folder and an adjustment layer carry no placement of their own, so there is nothing for
        // a physical curve to move.
        if (candidate.IsGroupOrFalse || candidate.Adjustment is not null) return false;
        if (!doc.CanEditLayer(layerId, LayerLocks.Position) || !doc.CanEditLayer(layerId, LayerLocks.None)) return false;
        foreach (var property in properties)
            if (!ProjectTimeline.Supports(candidate, property)) return false;

        track = manifest.Timeline?.Tracks.FirstOrDefault(candidateTrack => candidateTrack.LayerId == layerId);
        // A media clip keeps its keys at the source time behind the clip's in point.
        offset = track?.ContentOffsetFrames is { } contentOffset ? contentOffset - track.InFrame : 0;
        firstKey = startFrame + offset;
        lastKey = endFrame + offset;
        if (firstKey < 0) return false;
        // A clip key lives at its source time, so the ceiling is the absolute keyframe limit rather
        // than the timeline's visible duration.
        if ((long)lastKey >= ProjectTimeline.MaxFrames) return false;

        layer = candidate;
        return true;
    }

    /// <summary>
    /// Publishes a plan: adds the hold that brackets a window that opens on a different pose, checks
    /// the keyframe budget, then writes every key inside one automation draft and commits it as a
    /// single history step. The draft is opened only after the whole plan is known to be valid, so a
    /// refused request never changes a byte.
    /// </summary>
    private static bool Commit(
        EditorDocument doc,
        ProjectLayerRecord layer,
        IReadOnlyList<AnimationProperty> properties,
        List<PlannedKey> plan,
        int firstKey,
        int lastKey,
        int endFrame,
        string operation)
    {
        var track = doc.Snapshot.Manifest.Timeline?.Tracks.FirstOrDefault(candidate => candidate.LayerId == layer.Id);
        int removeFrom = firstKey;
        // A window that opens displaced from the pose immediately before it is braced by one hold on
        // the frame before it: without that key the frames leading into the segment would
        // interpolate toward a pose that has not happened yet.
        if (firstKey > 0 && NeedsLeadIn(track, layer, plan, firstKey))
        {
            removeFrom = firstKey - 1;
            foreach (var property in properties)
                if (!TryAdd(plan, property, firstKey - 1, Authored(track, property, firstKey - 1, Fallback(layer, property))))
                    return false;
        }

        if (!FitsKeyframeBudget(doc.Snapshot.Manifest, layer.Id, properties, removeFrom, lastKey, plan.Count)) return false;

        try
        {
            var edit = doc.PrepareAutomation(draft =>
            {
                if (!PrepareTimeline(draft, endFrame + 1))
                    throw new InvalidOperationException($"The {operation} preset could not fit the timeline.");
                WriteKeys(draft, layer.Id, properties, plan, removeFrom, lastKey);
            }, operation);
            return edit.Commit();
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or ProjectFormatException)
        {
            return false;
        }
    }

    /// <summary>Whether the window's first planned value differs from the pose the frame before it holds.</summary>
    private static bool NeedsLeadIn(
        LayerAnimationTrack? track,
        ProjectLayerRecord layer,
        IReadOnlyList<PlannedKey> plan,
        int firstKey)
    {
        foreach (var key in plan)
        {
            if (key.Frame != firstKey) continue;
            if (Math.Abs(key.Value - Authored(track, key.Property, firstKey - 1, Fallback(layer, key.Property))) > 1e-9) return true;
        }
        return false;
    }

    /// <summary>The authored value of one property at a key frame, or the layer's resting pose.</summary>
    private static double Authored(LayerAnimationTrack? track, AnimationProperty property, int keyFrame, double fallback) =>
        track is null ? fallback : AnimationEvaluator.Sample(track.Keys(property), keyFrame, fallback);

    /// <summary>The pose a property rests at when the layer carries no keys for it.</summary>
    private static double Fallback(ProjectLayerRecord layer, AnimationProperty property) => property switch
    {
        AnimationProperty.PositionX => layer.Transform.Center.X,
        AnimationProperty.PositionY => layer.Transform.Center.Y,
        AnimationProperty.Rotation => layer.Transform.Rotation,
        AnimationProperty.ScaleX or AnimationProperty.ScaleY => 1,
        _ => 0,
    };

    /// <summary>Adds one planned key, refusing instead of planning a value the validator would reject.</summary>
    private static bool TryAdd(List<PlannedKey> plan, AnimationProperty property, int frame, double value)
    {
        if (!ProjectTimeline.ValidValue(property, value)) return false;
        plan.Add(new(property, frame, value));
        return true;
    }

    /// <summary>
    /// Whether replacing the window's keys still fits the timeline's ceiling, counted from the
    /// document rather than discovered by the validator after the draft is built: a refused bake
    /// must not depend on a later throw.
    /// </summary>
    private static bool FitsKeyframeBudget(
        ProjectManifest manifest,
        Guid layerId,
        IReadOnlyList<AnimationProperty> properties,
        int firstKey,
        int lastKey,
        int planned)
    {
        long total = 0, replaced = 0;
        foreach (var track in manifest.Timeline?.Tracks ?? [])
        {
            foreach (var property in AllProperties)
            {
                var keys = track.Keys(property);
                total += keys.Count;
                if (track.LayerId == layerId && properties.Contains(property))
                    replaced += keys.Count(key => key.Frame >= firstKey && key.Frame <= lastKey);
            }
        }
        return total - replaced + planned <= ProjectTimeline.MaxKeyframes;
    }

    /// <summary>Creates the timeline if needed and grows it so <paramref name="endExclusive"/> fits.</summary>
    private static bool PrepareTimeline(EditorDocument draft, int endExclusive)
    {
        var timeline = draft.Snapshot.Manifest.Timeline;
        if (timeline is not null && timeline.DurationFrames >= endExclusive) return true;
        int duration = Math.Max(timeline?.DurationFrames ?? FallbackDurationFrames, endExclusive);
        if (duration > ProjectTimeline.MaxFrames) return false;
        return draft.SetAnimationSettings(duration, timeline?.FramesPerSecond ?? DefaultFramesPerSecond, timeline?.Loop ?? true);
    }

    /// <summary>
    /// Owns the window in the draft: drops the layer's own keys on the touched properties inside the
    /// planned range, then writes the planned keys back on top of a fresh track. A layer that had no
    /// track gets one that spans the whole timeline, so nothing about its visibility changes.
    /// </summary>
    private static void WriteKeys(
        EditorDocument draft,
        Guid layerId,
        IReadOnlyList<AnimationProperty> properties,
        IReadOnlyList<PlannedKey> plan,
        int removeFrom,
        int lastKey)
    {
        var manifest = draft.Snapshot.Manifest;
        var timeline = manifest.Timeline ?? throw new InvalidOperationException("The motion curve needs a timeline.");
        var track = timeline.Tracks.FirstOrDefault(candidate => candidate.LayerId == layerId);
        if (track is null)
        {
            track = new LayerAnimationTrack { LayerId = layerId, InFrame = 0, OutFrame = timeline.DurationFrames };
            timeline.Tracks.Add(track);
        }
        foreach (var property in properties)
            track.Keys(property).RemoveAll(key => key.Frame >= removeFrom && key.Frame <= lastKey);

        foreach (var planned in plan)
            track.Keys(planned.Property).Add(new AnimationKeyframe { Frame = planned.Frame, Value = planned.Value, Interpolation = "linear" });
        foreach (var property in properties)
            track.Keys(property).Sort(static (left, right) => left.Frame.CompareTo(right.Frame));

        manifest.ActiveLayerId = layerId;
        // Transform animation is version 12; a curve only writes that surface and never a newer one.
        manifest.Version = Math.Max(manifest.Version, 12);
    }

    /// <summary>
    /// The damping ratio that makes a second-order system overshoot by <paramref name="overshoot"/>,
    /// and the natural frequency that lands that overshoot a third of the way into the window.
    /// </summary>
    private static (double Stiffness, double Damping) ElasticSpring(double overshoot)
    {
        double logarithm = overshoot <= 0 ? 0 : Math.Log(overshoot);
        // exp(-pi*zeta/sqrt(1-zeta^2)) = overshoot, solved for zeta; overshoot 0 is critical damping.
        double ratio = overshoot <= 0 ? 1 : -logarithm / Math.Sqrt(Math.PI * Math.PI + logarithm * logarithm);
        ratio = Math.Clamp(ratio, MinElasticRatio, 1);
        // The first rebound of an underdamped step peaks at pi/w_d, so choosing omega from the peak
        // share keeps the pop's timing independent of how bouncy it is.
        double omega = ratio < 1 ? Math.PI / (ElasticPeakShare * Math.Sqrt(1 - ratio * ratio)) : Math.PI / ElasticPeakShare;
        return (omega * omega, 2 * ratio * omega);
    }

    /// <summary>
    /// The still-to-travel remainder of a damped spring at <paramref name="t"/>, in the stable form
    /// for each damping regime: a decaying cosine below critical damping, a decaying linear ramp at
    /// critical damping and a sum of two decaying exponentials above it. It is exactly 1 at the
    /// start of the window, so <see cref="EvaluateDampedSpring"/> is exactly 0 there.
    /// </summary>
    private static double SpringResidual(double omega, double ratio, double t)
    {
        double decay = Math.Exp(-ratio * omega * t);
        if (ratio < 1 - CriticalTolerance)
        {
            double root = Math.Sqrt(1 - ratio * ratio);
            return decay * (Math.Cos(omega * root * t) + ratio / root * Math.Sin(omega * root * t));
        }
        if (ratio > 1 + CriticalTolerance)
        {
            // e^-at cosh(bt) and e^-at sinh(bt) rewritten as sums of decaying exponentials: the
            // direct form would multiply an overflowed cosh by an underflowed decay and return NaN.
            double fast = Math.Sqrt(ratio * ratio - 1);
            double first = Math.Exp(-(ratio - fast) * omega * t);
            double second = Math.Exp(-(ratio + fast) * omega * t);
            return (first + second) / 2 + ratio / fast * (first - second) / 2;
        }
        return decay * (1 + omega * t);
    }

    /// <summary>A finite number inside an inclusive range.</summary>
    private static bool Within(double value, double minimum, double maximum) =>
        double.IsFinite(value) && value >= minimum && value <= maximum;
}
