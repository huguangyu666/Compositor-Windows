namespace Compositor.Core;

/// <summary>
/// After Effects grade motion paths for a single layer. Every call bakes its curve into the ordinary
/// <c>PositionX</c>/<c>PositionY</c> tracks the renderer already plays — and, when
/// <c>orientAlongPath</c> asks for it, into <c>Rotation</c> — so a flight is keyed frame by frame,
/// stays editable in the timeline, and is never a private effect:
/// <list type="bullet">
/// <item><description><see cref="ApplyQuadraticArc"/> flies a layer through one smooth quadratic Bézier
/// arc from an explicit start anchor through a control point to an explicit end anchor.</description></item>
/// <item><description><see cref="ApplyEllipticalOrbit"/> flies it around an ellipse: the layer starts on
/// the right of the center, sweeps clockwise in document space (y down), and returns to that point
/// after a whole number of loops.</description></item>
/// <item><description><see cref="ApplyFigureEightPath"/> flies it along the closing infinity path
/// <c>x = centerX + widthPx/2 * sin(θ)</c>, <c>y = centerY + heightPx * sin(θ)cos(θ)</c>: the center is
/// the crossing point, and the two lobes reach the full width and the full height.</description></item>
/// </list>
/// <para>
/// An arc and an orbit can orient the layer along its own path. The tangent of the baked curve gives the
/// heading, and the result is written to <c>Rotation</c> in the document's rotation convention: degrees,
/// clockwise in document space, where the layer's local +x axis points along the direction of travel. A
/// sprite drawn nose-right therefore flies nose-first. Headings are unwrapped across frames, so a loop
/// reads as one continuous turn (a clockwise orbit ends on <c>450</c>, not on a full turn back to
/// <c>90</c> that the linear key interpolation would fly in reverse).
/// </para>
/// <para>
/// Every call opens one detached automation draft, writes all of its keys there, and publishes a single
/// history step: one <c>Undo()</c> puts the document, the timeline and every older key back exactly as
/// they were. A refusal — an unusable id, an empty or oversized window, a non-finite coordinate, a
/// non-positive radius, a layer that cannot carry position keys, or a media/mesh/pinned clip whose
/// placement is owned by something else — is decided before the draft opens, so a refused call leaves
/// the document, the timeline and the history untouched. A layer that had no track gets one that spans
/// the whole timeline, and the existing clip is extended around the flight so the whole path is on
/// screen; clips with native media are refused precisely because extending them would desynchronize
/// their content.
/// </para>
/// </summary>
public static class MotionPathArcLibrary
{
    /// <summary>Shortest flight a path may bake. One frame is a cut, not a flight.</summary>
    public const int MinFlightFrames = 2;

    /// <summary>Longest flight one call may bake. Every frame becomes one key per written property.</summary>
    public const int MaxFlightFrames = 2_000;

    /// <summary>Flight a tool call uses when it names a start frame but no end frame.</summary>
    public const int DefaultFlightFrames = 60;

    /// <summary>Largest coordinate, in document pixels, a path anchor, control point or center may use.
    /// It is the same ceiling the timeline accepts for a position key.</summary>
    public const double MaxCoordinatePx = 1_000_000;

    /// <summary>Smallest ellipse radius, in document pixels. Zero would flatten the orbit into a line.</summary>
    public const double MinRadiusPx = 0.5;

    /// <summary>Largest ellipse radius one call may use, before the center is taken into account.</summary>
    public const double MaxRadiusPx = 1_000_000;

    /// <summary>Smallest figure-eight extent, in document pixels, on either axis.</summary>
    public const double MinExtentPx = 0.5;

    /// <summary>Largest figure-eight extent one call may use, before the center is taken into account.</summary>
    public const double MaxExtentPx = 1_000_000;

    /// <summary>Smallest number of loops an orbit or figure-eight may repeat.</summary>
    public const double MinLoops = 0.01;

    /// <summary>Most loops one call may repeat, so a spiral of a bake stays a motion and not a blur.</summary>
    public const double MaxLoops = 16;

    /// <summary>Frame rate a timeline created by this library starts at, matching a new project.</summary>
    private const int DefaultFramesPerSecond = 24;

    /// <summary>Duration a timeline created by this library starts at, matching a new project.</summary>
    private const int DefaultDurationFrames = 120;

    /// <summary>Below this squared tangent length a sample has no heading of its own.</summary>
    private const double TangentEpsilon = 1e-12;

    private const double TwoPi = 2 * Math.PI;

    /// <summary>One sampled point of a path, in document pixels, plus the derivative at that point.</summary>
    private readonly record struct PathSample(int Frame, double X, double Y, double TangentX, double TangentY);

    /// <summary>One frame of the bake: where the layer's center sits and, when oriented, its heading.</summary>
    private readonly record struct PlannedKey(int Frame, double PositionX, double PositionY, double Rotation);

    /// <summary>
    /// Bakes a quadratic Bézier arc from <paramref name="startX"/>,<paramref name="startY"/> through the
    /// control point <paramref name="controlX"/>,<paramref name="controlY"/> to
    /// <paramref name="endX"/>,<paramref name="endY"/>. The first key on <paramref name="startFrame"/>
    /// is exactly the start anchor and the last key on <paramref name="endFrame"/> is exactly the end
    /// anchor; the layer passes near the control point but reaches neither it nor the straight chord
    /// unless the control point happens to lie on it. With <paramref name="orientAlongPath"/> the
    /// tangent of the curve is written to <c>Rotation</c>, so an aircraft or a meteor points where it
    /// is going.
    /// </summary>
    /// <param name="document">The open document; the call publishes one undo step on it.</param>
    /// <param name="layerId">The layer to fly; it must be a drawable, position-unlocked layer without a media, mesh or pinned placement.</param>
    /// <param name="startX">Center x of the first anchor, in document pixels.</param>
    /// <param name="startY">Center y of the first anchor, in document pixels.</param>
    /// <param name="controlX">Control-point x, in document pixels.</param>
    /// <param name="controlY">Control-point y, in document pixels.</param>
    /// <param name="endX">Center x of the last anchor, in document pixels.</param>
    /// <param name="endY">Center y of the last anchor, in document pixels.</param>
    /// <param name="startFrame">First frame of the flight.</param>
    /// <param name="endFrame">Last frame of the flight, inclusive; it must be later than
    /// <paramref name="startFrame"/> and the window must fit <see cref="MinFlightFrames"/>–<see cref="MaxFlightFrames"/>.</param>
    /// <param name="orientAlongPath">True writes a rotation key on every frame from the curve's tangent.</param>
    /// <returns>True when the document is in the requested state and the single undo step was committed.</returns>
    public static bool ApplyQuadraticArc(
        EditorDocument document,
        Guid layerId,
        double startX,
        double startY,
        double controlX,
        double controlY,
        double endX,
        double endY,
        int startFrame,
        int endFrame,
        bool orientAlongPath = true)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!CanFlyLayer(document, layerId)) return false;
        if (!IsCoordinate(startX) || !IsCoordinate(startY) || !IsCoordinate(controlX) || !IsCoordinate(controlY)
            || !IsCoordinate(endX) || !IsCoordinate(endY)) return false;
        if (!TryWindow(startFrame, endFrame, out int endExclusive)) return false;

        var samples = QuadraticSamples(startX, startY, controlX, controlY, endX, endY, startFrame, endFrame);
        return Bake(document, layerId, samples, orientAlongPath, startFrame, endExclusive, "MotionPathQuadraticArc");
    }

    /// <summary>
    /// Bakes an elliptical orbit around <paramref name="centerX"/>,<paramref name="centerY"/>. The layer
    /// starts on the right of the center (<c>center + (radiusX, 0)</c>) and sweeps clockwise in document
    /// space, so a whole loop closes exactly on its starting point; a fractional
    /// <paramref name="loops"/> stops partway around. The radii are independent, so the same call makes a
    /// circle, a wide orbit or a tall oval. With <paramref name="orientAlongPath"/> the tangent is written
    /// to <c>Rotation</c>; headings are unwrapped, so one clockwise loop turns the layer through a
    /// continuous 360 degrees.
    /// </summary>
    /// <param name="document">The open document; the call publishes one undo step on it.</param>
    /// <param name="layerId">The layer to fly; it must be a drawable, position-unlocked layer without a media, mesh or pinned placement.</param>
    /// <param name="centerX">Orbit center x, in document pixels.</param>
    /// <param name="centerY">Orbit center y, in document pixels.</param>
    /// <param name="radiusX">Horizontal radius, <see cref="MinRadiusPx"/>–<see cref="MaxRadiusPx"/>; the whole ellipse must stay inside <see cref="MaxCoordinatePx"/>.</param>
    /// <param name="radiusY">Vertical radius, <see cref="MinRadiusPx"/>–<see cref="MaxRadiusPx"/>; the whole ellipse must stay inside <see cref="MaxCoordinatePx"/>.</param>
    /// <param name="startFrame">First frame of the orbit.</param>
    /// <param name="endFrame">Last frame of the orbit, inclusive.</param>
    /// <param name="loops">Turns around the ellipse, <see cref="MinLoops"/>–<see cref="MaxLoops"/>; one is a closed orbit.</param>
    /// <param name="orientAlongPath">True writes a rotation key on every frame from the orbit's tangent.</param>
    /// <returns>True when the document is in the requested state and the single undo step was committed.</returns>
    public static bool ApplyEllipticalOrbit(
        EditorDocument document,
        Guid layerId,
        double centerX,
        double centerY,
        double radiusX,
        double radiusY,
        int startFrame,
        int endFrame,
        double loops = 1.0,
        bool orientAlongPath = false)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!CanFlyLayer(document, layerId)) return false;
        if (!IsCoordinate(centerX) || !IsCoordinate(centerY)) return false;
        if (!IsRadius(radiusX) || !IsRadius(radiusY)) return false;
        if (Math.Abs(centerX) + radiusX > MaxCoordinatePx || Math.Abs(centerY) + radiusY > MaxCoordinatePx) return false;
        if (!IsLoops(loops)) return false;
        if (!TryWindow(startFrame, endFrame, out int endExclusive)) return false;

        var samples = OrbitSamples(centerX, centerY, radiusX, radiusY, startFrame, endFrame, loops);
        return Bake(document, layerId, samples, orientAlongPath, startFrame, endExclusive, "MotionPathEllipticalOrbit");
    }

    /// <summary>
    /// Bakes a closing figure-eight (infinity) path through <paramref name="centerX"/>,<paramref name="centerY"/>.
    /// The center is the crossing point, the right lobe reaches <c>centerX + widthPx/2</c> and the left
    /// <c>centerX - widthPx/2</c>, while the top and bottom of the path reach <c>centerY - heightPx/2</c>
    /// and <c>centerY + heightPx/2</c>. One loop starts at the crossing, sweeps the right lobe, crosses
    /// again, sweeps the left lobe and returns to the crossing; a fractional
    /// <paramref name="loops"/> stops partway. Position is baked; rotation is left to the timeline because
    /// the path crosses itself, where a single tangent would flip the layer over at the crossing.
    /// </summary>
    /// <param name="document">The open document; the call publishes one undo step on it.</param>
    /// <param name="layerId">The layer to fly; it must be a drawable, position-unlocked layer without a media, mesh or pinned placement.</param>
    /// <param name="centerX">Path center x, in document pixels.</param>
    /// <param name="centerY">Path center y, in document pixels.</param>
    /// <param name="widthPx">Full horizontal extent, <see cref="MinExtentPx"/>–<see cref="MaxExtentPx"/>, split evenly around the center.</param>
    /// <param name="heightPx">Full vertical extent, <see cref="MinExtentPx"/>–<see cref="MaxExtentPx"/>, split evenly around the center.</param>
    /// <param name="startFrame">First frame of the flight.</param>
    /// <param name="endFrame">Last frame of the flight, inclusive.</param>
    /// <param name="loops">Times the figure-eight repeats, <see cref="MinLoops"/>–<see cref="MaxLoops"/>; one closes exactly on the center.</param>
    /// <returns>True when the document is in the requested state and the single undo step was committed.</returns>
    public static bool ApplyFigureEightPath(
        EditorDocument document,
        Guid layerId,
        double centerX,
        double centerY,
        double widthPx,
        double heightPx,
        int startFrame,
        int endFrame,
        double loops = 1.0)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!CanFlyLayer(document, layerId)) return false;
        if (!IsCoordinate(centerX) || !IsCoordinate(centerY)) return false;
        if (!IsExtent(widthPx) || !IsExtent(heightPx)) return false;
        if (Math.Abs(centerX) + widthPx / 2 > MaxCoordinatePx || Math.Abs(centerY) + heightPx / 2 > MaxCoordinatePx) return false;
        if (!IsLoops(loops)) return false;
        if (!TryWindow(startFrame, endFrame, out int endExclusive)) return false;

        var samples = FigureEightSamples(centerX, centerY, widthPx, heightPx, startFrame, endFrame, loops);
        return Bake(document, layerId, samples, orientAlongPath: false, startFrame, endExclusive, "MotionPathFigureEight");
    }

    // --- The three curves ---

    /// <summary>
    /// One quadratic Bézier sample per frame. The endpoints are the exact anchors, not the control
    /// polygon around them: at <c>t = 0</c> the weights are <c>(1, 0, 0)</c> and at <c>t = 1</c> they are
    /// <c>(0, 0, 1)</c>, so no floating-point residue moves the layer off its start or end pose.
    /// </summary>
    private static List<PathSample> QuadraticSamples(
        double startX,
        double startY,
        double controlX,
        double controlY,
        double endX,
        double endY,
        int startFrame,
        int endFrame)
    {
        int frames = endFrame - startFrame + 1;
        var samples = new List<PathSample>(frames);
        for (int index = 0; index < frames; index++)
        {
            double t = index / (double)(frames - 1), u = 1 - t;
            double x = u * u * startX + 2 * u * t * controlX + t * t * endX;
            double y = u * u * startY + 2 * u * t * controlY + t * t * endY;
            // The derivative of the quadratic: B'(t) = 2(1 - t)(P1 - P0) + 2t(P2 - P1).
            double tangentX = 2 * (u * (controlX - startX) + t * (endX - controlX));
            double tangentY = 2 * (u * (controlY - startY) + t * (endY - controlY));
            samples.Add(new PathSample(startFrame + index, x, y, tangentX, tangentY));
        }
        return samples;
    }

    /// <summary>
    /// One elliptical sample per frame. The angle runs from <c>0</c> to <c>2π * loops</c>; with y down a
    /// growing angle sweeps clockwise on screen. A quarter-turn angle is snapped to the exact cardinal
    /// direction, so the start, the four axis crossings and a closed end land on exact coordinates.
    /// </summary>
    private static List<PathSample> OrbitSamples(
        double centerX,
        double centerY,
        double radiusX,
        double radiusY,
        int startFrame,
        int endFrame,
        double loops)
    {
        int frames = endFrame - startFrame + 1;
        var samples = new List<PathSample>(frames);
        for (int index = 0; index < frames; index++)
        {
            double turns = loops * (index / (double)(frames - 1));
            SineCosine(turns, out double cosine, out double sine);
            samples.Add(new PathSample(
                startFrame + index,
                centerX + radiusX * cosine,
                centerY + radiusY * sine,
                -radiusX * sine,
                radiusY * cosine));
        }
        return samples;
    }

    /// <summary>
    /// One Gerono lemniscate sample per frame: <c>x = width/2 * sin(θ)</c> and
    /// <c>y = height * sin(θ)cos(θ)</c>. The vertical term is zero at the crossing and at both lobes,
    /// and peaks at half the height, so <c>heightPx</c> is the full top-to-bottom extent rather than the
    /// distance from the center to one extreme.
    /// </summary>
    private static List<PathSample> FigureEightSamples(
        double centerX,
        double centerY,
        double widthPx,
        double heightPx,
        int startFrame,
        int endFrame,
        double loops)
    {
        int frames = endFrame - startFrame + 1;
        var samples = new List<PathSample>(frames);
        for (int index = 0; index < frames; index++)
        {
            double turns = loops * (index / (double)(frames - 1));
            SineCosine(turns, out double cosine, out double sine);
            samples.Add(new PathSample(
                startFrame + index,
                centerX + widthPx / 2 * sine,
                centerY + heightPx * sine * cosine,
                0,
                0));
        }
        return samples;
    }

    /// <summary>
    /// The sine and cosine of <paramref name="turns"/> whole turns. An angle that is a whole number of
    /// quarter turns resolves to the exact cardinal direction instead of the <c>2π</c> floating-point
    /// residue, which is what lets a closed orbit finish on its starting point and a figure-eight cross
    /// its own center without drifting a fraction of a pixel.
    /// </summary>
    private static void SineCosine(double turns, out double cosine, out double sine)
    {
        double quarters = turns * 4, rounded = Math.Round(quarters);
        if (Math.Abs(quarters - rounded) <= 1e-9)
        {
            switch (((int)rounded % 4 + 4) % 4)
            {
                case 0: cosine = 1; sine = 0; return;
                case 1: cosine = 0; sine = 1; return;
                case 2: cosine = -1; sine = 0; return;
                default: cosine = 0; sine = -1; return;
            }
        }
        double angle = TwoPi * turns;
        cosine = Math.Cos(angle);
        sine = Math.Sin(angle);
    }

    // --- Baking ---

    /// <summary>
    /// Plans every key, checks the timeline's keyframe ceiling, then writes the plan inside one
    /// automation draft and publishes it as a single history step. Planning first is what lets a
    /// refused request leave the document untouched: the draft is not opened until every key is known
    /// to be valid.
    /// </summary>
    private static bool Bake(
        EditorDocument document,
        Guid layerId,
        IReadOnlyList<PathSample> samples,
        bool orientAlongPath,
        int startFrame,
        int endExclusive,
        string operation)
    {
        AnimationProperty[] properties = orientAlongPath
            ? [AnimationProperty.PositionX, AnimationProperty.PositionY, AnimationProperty.Rotation]
            : [AnimationProperty.PositionX, AnimationProperty.PositionY];
        var plan = Plan(samples, orientAlongPath);

        // Values the timeline would reject are refused here, before the draft could half-write them.
        if (plan.Any(key => !ProjectTimeline.ValidValue(AnimationProperty.PositionX, key.PositionX)
            || !ProjectTimeline.ValidValue(AnimationProperty.PositionY, key.PositionY)
            || orientAlongPath && !ProjectTimeline.ValidValue(AnimationProperty.Rotation, key.Rotation))) return false;

        if (!FitsKeyframeBudget(document.Snapshot.Manifest, layerId, properties, startFrame, plan.Count)) return false;

        try
        {
            var edit = document.PrepareAutomation(draft =>
            {
                if (!PrepareTimeline(draft, endExclusive))
                    throw new InvalidOperationException($"The {operation} path could not fit the timeline.");
                WriteKeys(draft, layerId, properties, plan, startFrame, endExclusive, orientAlongPath);
            }, operation);
            return edit.Commit();
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or ProjectFormatException)
        {
            return false;
        }
    }

    /// <summary>
    /// Turns the sampled points into the keys the timeline will hold. Without orientation the heading is
    /// not used; with it the raw atan2 heading of every frame is unwrapped so consecutive keys differ by
    /// less than a half turn, and a stationary sample inherits the nearest real heading instead of
    /// snapping to an arbitrary angle.
    /// </summary>
    private static List<PlannedKey> Plan(IReadOnlyList<PathSample> samples, bool orientAlongPath)
    {
        var plan = new List<PlannedKey>(samples.Count);
        if (!orientAlongPath)
        {
            foreach (var sample in samples)
                plan.Add(new PlannedKey(sample.Frame, Normalize(sample.X), Normalize(sample.Y), 0));
            return plan;
        }

        var headings = new double?[samples.Count];
        for (int index = 0; index < samples.Count; index++)
        {
            var sample = samples[index];
            if (sample.TangentX * sample.TangentX + sample.TangentY * sample.TangentY > TangentEpsilon)
                headings[index] = Degrees(sample.TangentX, sample.TangentY);
        }

        // A curve that starts at rest still needs a heading on its first frame: the nearest sampled
        // tangent supplies it, forward, and the first real tangent fills any leading gap.
        double heading = headings.FirstOrDefault(value => value is not null) ?? 0;
        for (int index = 0; index < headings.Length; index++)
        {
            if (headings[index] is { } known) heading = known;
            else headings[index] = heading;
        }

        double previous = 0;
        for (int index = 0; index < samples.Count; index++)
        {
            double angle = headings[index]!.Value;
            if (index == 0) previous = angle;
            else
            {
                while (angle - previous > 180) angle -= 360;
                while (angle - previous < -180) angle += 360;
                previous = angle;
            }
            plan.Add(new PlannedKey(samples[index].Frame, Normalize(samples[index].X), Normalize(samples[index].Y), Normalize(angle)));
        }
        return plan;
    }

    /// <summary>
    /// Whether the bake fits the timeline's keyframe ceiling once the keys it replaces are removed.
    /// The plan owns its properties from the first flight frame on, so those are the keys it replaces.
    /// </summary>
    private static bool FitsKeyframeBudget(
        ProjectManifest manifest,
        Guid layerId,
        IReadOnlyList<AnimationProperty> properties,
        int firstFrame,
        int plannedFrames)
    {
        long total = 0, replaced = 0;
        foreach (var track in manifest.Timeline?.Tracks ?? [])
        {
            foreach (var property in Enum.GetValues<AnimationProperty>())
            {
                var keys = track.Keys(property);
                total += keys.Count;
                if (track.LayerId == layerId && properties.Contains(property))
                    replaced += keys.Count(key => key.Frame >= firstFrame);
            }
        }
        return total - replaced + (long)plannedFrames * properties.Count <= ProjectTimeline.MaxKeyframes;
    }

    /// <summary>
    /// Writes the plan into the draft's timeline. The path owns its properties from its first frame on:
    /// an older curve that continued after the landing would pull the layer off the end pose, so those
    /// keys are replaced. The clip is extended around the flight — media clips were refused up front, so
    /// there is no content timing to preserve — and a layer that had no track gets one spanning the
    /// whole timeline, exactly as the timeline editor would create it.
    /// </summary>
    private static void WriteKeys(
        EditorDocument draft,
        Guid layerId,
        IReadOnlyList<AnimationProperty> properties,
        IReadOnlyList<PlannedKey> plan,
        int startFrame,
        int endExclusive,
        bool orientAlongPath)
    {
        var timeline = draft.Snapshot.Manifest.Timeline
            ?? throw new InvalidOperationException("The motion path needs a timeline.");
        var track = timeline.Tracks.FirstOrDefault(candidate => candidate.LayerId == layerId);
        if (track is null)
        {
            track = new LayerAnimationTrack { LayerId = layerId, InFrame = 0, OutFrame = timeline.DurationFrames };
            timeline.Tracks.Add(track);
        }

        foreach (var property in properties) track.Keys(property).RemoveAll(key => key.Frame >= startFrame);

        foreach (var planned in plan)
        {
            Add(track, AnimationProperty.PositionX, planned.Frame, planned.PositionX);
            Add(track, AnimationProperty.PositionY, planned.Frame, planned.PositionY);
            if (orientAlongPath) Add(track, AnimationProperty.Rotation, planned.Frame, planned.Rotation);
        }

        track.InFrame = Math.Min(track.InFrame, startFrame);
        track.OutFrame = Math.Max(track.OutFrame, endExclusive);
        if (track.OutFrame <= track.InFrame) throw new InvalidOperationException("The motion path's clip is empty.");
    }

    /// <summary>
    /// Writes one baked key. Linear interpolation is the honest choice between per-frame samples: a
    /// smooth curve would ease inside every one-frame segment and make the flight stutter, while linear
    /// segments of a per-frame bake follow the authored curve.
    /// </summary>
    private static void Add(LayerAnimationTrack track, AnimationProperty property, int frame, double value)
    {
        var keys = track.Keys(property);
        keys.RemoveAll(key => key.Frame == frame);
        keys.Add(new AnimationKeyframe { Frame = frame, Value = value, Interpolation = "linear" });
        keys.Sort(static (left, right) => left.Frame.CompareTo(right.Frame));
    }

    /// <summary>Creates the timeline if needed and grows it so <paramref name="endExclusive"/> fits.</summary>
    private static bool PrepareTimeline(EditorDocument draft, int endExclusive)
    {
        var timeline = draft.Snapshot.Manifest.Timeline;
        if (timeline is not null && timeline.DurationFrames >= endExclusive) return true;
        int duration = Math.Max(timeline?.DurationFrames ?? DefaultDurationFrames, endExclusive);
        if (duration > ProjectTimeline.MaxFrames) return false;
        return draft.SetAnimationSettings(duration, timeline?.FramesPerSecond ?? DefaultFramesPerSecond, timeline?.Loop ?? true);
    }

    // --- Guardrails ---

    /// <summary>
    /// Whether a call may fly the layer. Folders and adjustment layers carry no placement of their own,
    /// a locked position refuses every write, and a media clip, a mesh or a pin attachment owns the
    /// layer's placement itself — baking keys underneath them would be silently overridden.
    /// </summary>
    private static bool CanFlyLayer(EditorDocument document, Guid layerId)
    {
        if (layerId == Guid.Empty) return false;
        var manifest = document.Snapshot.Manifest;
        if (manifest.Layers.FirstOrDefault(candidate => candidate.Id == layerId) is not { } layer) return false;
        if (layer.IsGroupOrFalse || layer.Adjustment is not null || !layer.Transform.IsValid) return false;
        if (!document.CanEditLayer(layerId, LayerLocks.Position) || !document.CanEditLayer(layerId, LayerLocks.None)) return false;
        var track = manifest.Timeline?.Tracks.FirstOrDefault(candidate => candidate.LayerId == layerId);
        return track is null || track.Media is null && track.Mesh is null && track.PinAttachment is null;
    }

    /// <summary>
    /// Whether a frame window can be baked: at least <see cref="MinFlightFrames"/> frames, no longer than
    /// <see cref="MaxFlightFrames"/>, and ending strictly inside the timeline's frame ceiling.
    /// </summary>
    private static bool TryWindow(int startFrame, int endFrame, out int endExclusive)
    {
        endExclusive = 0;
        if (startFrame < 0 || endFrame <= startFrame) return false;
        long frames = (long)endFrame - startFrame + 1;
        if (frames < MinFlightFrames || frames > MaxFlightFrames) return false;
        if ((long)endFrame + 1 > ProjectTimeline.MaxFrames) return false;
        endExclusive = endFrame + 1;
        return true;
    }

    /// <summary>Whether a document coordinate is finite and inside the timeline's position ceiling.</summary>
    private static bool IsCoordinate(double value) => double.IsFinite(value) && Math.Abs(value) <= MaxCoordinatePx;

    /// <summary>Whether a radius is usable: finite, not flat, and inside the advertised range.</summary>
    private static bool IsRadius(double value) => double.IsFinite(value) && value is >= MinRadiusPx and <= MaxRadiusPx;

    /// <summary>Whether a figure-eight extent is usable: finite, not flat, and inside the advertised range.</summary>
    private static bool IsExtent(double value) => double.IsFinite(value) && value is >= MinExtentPx and <= MaxExtentPx;

    /// <summary>Whether a loop count is a finite number of turns inside the advertised range.</summary>
    private static bool IsLoops(double value) => double.IsFinite(value) && value is >= MinLoops and <= MaxLoops;

    /// <summary>The heading of a tangent in degrees, in the document's clockwise rotation convention.</summary>
    private static double Degrees(double tangentX, double tangentY) => Math.Atan2(tangentY, tangentX) * (180 / Math.PI);

    /// <summary>
    /// A computed zero is positive zero. Without this a saved manifest could differ from the one the
    /// same call produced on another machine only by the sign of a zero, which is a diff nobody asked
    /// for.
    /// </summary>
    private static double Normalize(double value) => value == 0 ? 0 : value;
}
