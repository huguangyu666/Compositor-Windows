namespace Compositor.Core;

/// <summary>
/// After-Effects-grade choreography for a whole layer stack. Four one-call moves write the ordinary
/// transform tracks the renderer already plays, so nothing here is a private effect and every result
/// stays editable frame by frame in the timeline:
/// <list type="bullet">
/// <item><description><see cref="StaggerEntrances"/> slides N layers in from the same side, each one
/// <c>stepFrames</c> after the previous, so a poster, a column of type and a stack of cards arrive as
/// a staircase instead of a single jump.</description></item>
/// <item><description><see cref="ArrangeAnimatedGrid"/> measures every layer, lays the stack out in a
/// centered grid of equal cells, and animates each layer from where it stands into its own cell.</description></item>
/// <item><description><see cref="MirrorHorizontalMotion"/> reflects a layer's whole motion about the
/// canvas's vertical center line — positions, roll, 3D yaw and the artwork's own flip.</description></item>
/// <item><description><see cref="SequenceBackToBack"/> retiles a stack into a continuous shot
/// sequence whose clips tile a window exactly, with each layer's own animation riding along.</description></item>
/// </list>
/// <para>
/// Every move opens one detached automation draft, does all of its measuring and writing there, and
/// publishes a single history step: one <c>Undo()</c> puts the document back exactly as it was. A
/// refusal — a bad frame range, a duplicate id, a folder, an adjustment layer, a locked layer, a
/// layer carrying a native media clip — is decided before anything is written, so a refused call
/// leaves the document, the timeline and the history untouched.
/// </para>
/// </summary>
public static class LayerChoreographyLibrary
{
    /// <summary>Most layers one call may choreograph; a bigger stack is a group, not a batch.</summary>
    public const int MaxLayers = 64;

    /// <summary>Shortest staircase step. Zero would not be a staircase.</summary>
    public const int MinStepFrames = 1;

    /// <summary>Longest staircase step between two entrances.</summary>
    public const int MaxStepFrames = 120;

    /// <summary>Shortest slide. One frame is a cut, not an entrance.</summary>
    public const int MinSlideDurationFrames = 2;

    /// <summary>Longest slide one call may write.</summary>
    public const int MaxSlideDurationFrames = 600;

    /// <summary>Shortest horizontal travel an entrance may use, in either direction.</summary>
    public const double MinSlideOffsetPx = 1;

    /// <summary>Longest horizontal travel an entrance may use, in either direction.</summary>
    public const double MaxSlideOffsetPx = 4000;

    /// <summary>Shortest grid settle or grid move.</summary>
    public const int MinDurationFrames = 2;

    /// <summary>Longest grid settle one call may write.</summary>
    public const int MaxDurationFrames = 600;

    /// <summary>Grid gap in document pixels: zero packs the cells, larger values breathe.</summary>
    public const double MinPaddingPx = 0;

    /// <summary>Widest grid gap one call may use.</summary>
    public const double MaxPaddingPx = 2000;

    /// <summary>Longest single shot a sequence may give one layer.</summary>
    public const int MaxFramesPerLayer = 6000;

    /// <summary>Frame rate a timeline created by this library starts at, matching a new project.</summary>
    private const int DefaultFramesPerSecond = 24;

    /// <summary>Duration a timeline created by this library starts at, matching a new project.</summary>
    private const int DefaultDurationFrames = 120;

    /// <summary>
    /// What one layer contributes to a move, captured before the draft opens: its identity, the
    /// resting center its animation falls back to, and the box the grid has to measure.
    /// </summary>
    private readonly record struct Target(Guid Id, PointD Center, SizeD Size);

    /// <summary>
    /// Slides every layer in as one staircase. Layer <c>i</c> becomes visible on
    /// <c>startFrame + i * stepFrames</c>, entering <paramref name="slideOffsetPx"/> away from its
    /// resting center (to the right for a positive offset, to the left for a negative one), and
    /// settles onto that center on the last frame of its slide
    /// (<c>entrance + slideDurationFrames - 1</c>) through a smooth ease. The clip keeps the layer
    /// visible afterwards, so an entrance ends in a held pose rather than a cut to nothing.
    /// </summary>
    /// <param name="document">The open document; the call publishes one undo step on it.</param>
    /// <param name="layerIds">Layers in staircase order, 1 through <see cref="MaxLayers"/> distinct ids.</param>
    /// <param name="startFrame">Frame the first layer enters on.</param>
    /// <param name="stepFrames">Delay between two entrances, <see cref="MinStepFrames"/>–<see cref="MaxStepFrames"/>.</param>
    /// <param name="slideDurationFrames">Frames one slide occupies, <see cref="MinSlideDurationFrames"/>–<see cref="MaxSlideDurationFrames"/>.</param>
    /// <param name="slideOffsetPx">Horizontal travel, one pixel through <see cref="MaxSlideOffsetPx"/> in either direction:
    /// positive enters from the right, negative from the left.</param>
    /// <returns>True when the document is in the requested state and the single undo step was committed.</returns>
    public static bool StaggerEntrances(
        EditorDocument document,
        IReadOnlyList<Guid> layerIds,
        int startFrame,
        int stepFrames = 4,
        int slideDurationFrames = 12,
        double slideOffsetPx = 120)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (layerIds is null || layerIds.Count is < 1 or > MaxLayers) return false;
        if (startFrame < 0 || stepFrames is < MinStepFrames or > MaxStepFrames
            || slideDurationFrames is < MinSlideDurationFrames or > MaxSlideDurationFrames
            || !double.IsFinite(slideOffsetPx) || Math.Abs(slideOffsetPx) is < MinSlideOffsetPx or > MaxSlideOffsetPx) return false;

        long lastEntrance = startFrame + (layerIds.Count - 1L) * stepFrames;
        long end = lastEntrance + slideDurationFrames;
        if (end > ProjectTimeline.MaxFrames) return false;
        if (!TryCollectTargets(document, layerIds, out var targets)) return false;

        int endExclusive = (int)end;
        return TryCommit(document, "ChoreographStagger",
            draft => Stagger(draft, targets, startFrame, stepFrames, slideDurationFrames, slideOffsetPx, endExclusive));
    }

    /// <summary>
    /// Lays the stack out as an evenly spaced grid and animates every layer into its own cell. The
    /// cell is the largest arranged layer's box, so no layer is cropped; the grid is centered on the
    /// canvas, and each layer travels from wherever it stands on <paramref name="startFrame"/> to the
    /// center of its cell, settling smoothly on <c>startFrame + durationFrames - 1</c>. The resting
    /// placement becomes the cell too, so the arrangement is the layer's new position and not only a
    /// keyframe: removing the animation later leaves the neat grid behind.
    /// </summary>
    /// <param name="document">The open document; the call publishes one undo step on it.</param>
    /// <param name="layerIds">Layers in row-major grid order, 1 through <see cref="MaxLayers"/> distinct ids.</param>
    /// <param name="columns">Columns, one through the layer count.</param>
    /// <param name="startFrame">First frame of the move.</param>
    /// <param name="durationFrames">Length of the move, <see cref="MinDurationFrames"/>–<see cref="MaxDurationFrames"/>.</param>
    /// <param name="paddingPx">Gap between cells, <see cref="MinPaddingPx"/>–<see cref="MaxPaddingPx"/>.</param>
    /// <returns>True when the document is in the requested state and the single undo step was committed.</returns>
    public static bool ArrangeAnimatedGrid(
        EditorDocument document,
        IReadOnlyList<Guid> layerIds,
        int columns,
        int startFrame,
        int durationFrames = 16,
        double paddingPx = 24)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (layerIds is null || layerIds.Count is < 1 or > MaxLayers) return false;
        if (columns < 1 || columns > layerIds.Count || columns > MaxLayers) return false;
        if (startFrame < 0 || durationFrames is < MinDurationFrames or > MaxDurationFrames) return false;
        if (!double.IsFinite(paddingPx) || paddingPx is < MinPaddingPx or > MaxPaddingPx) return false;

        long end = (long)startFrame + durationFrames;
        if (end > ProjectTimeline.MaxFrames) return false;
        if (!TryCollectTargets(document, layerIds, out var targets)) return false;

        int endExclusive = (int)end;
        return TryCommit(document, "ChoreographGrid",
            draft => ArrangeGrid(draft, targets, columns, startFrame, durationFrames, paddingPx, endExclusive));
    }

    /// <summary>
    /// Mirrors one layer's motion across the canvas's vertical center line. Every <c>PositionX</c>
    /// key is reflected (<c>2 * canvasCenterX - x</c>), every <c>Rotation</c> and <c>RotateY</c> key is
    /// negated, and the resting placement is mirrored with the artwork's own flip toggled — the same
    /// reflection the canvas flip uses, applied to one layer and to its keys. Frame times never move,
    /// so a layer that carried a native media clip keeps its content in sync.
    /// </summary>
    /// <param name="document">The open document; the call publishes one undo step on it.</param>
    /// <param name="layerId">The layer whose animation is mirrored; it needs at least one position or rotation key.</param>
    /// <returns>True when the document is in the requested state and the single undo step was committed.</returns>
    public static bool MirrorHorizontalMotion(EditorDocument document, Guid layerId)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (layerId == Guid.Empty) return false;
        if (!CanMirror(document, layerId)) return false;
        return TryCommit(document, "ChoreographMirror", draft => Mirror(draft, layerId));
    }

    /// <summary>
    /// Retiles the stack into one continuous shot sequence. Layer <c>i</c> owns exactly
    /// <c>[startFrame + i * framesPerLayer, startFrame + (i + 1) * framesPerLayer)</c>: the clips tile
    /// the window with no overlap and no gap, so at every frame exactly one of them is on screen. Each
    /// layer's own keys travel with its shot — every key keeps the offset from the clip's in point it
    /// had before — so a zoom or a pop authored on a card still plays on that card. Keys a shift would
    /// push outside the timeline are dropped; they sat outside the clip and never rendered.
    /// </summary>
    /// <param name="document">The open document; the call publishes one undo step on it.</param>
    /// <param name="layerIds">Layers in playback order, 1 through <see cref="MaxLayers"/> distinct ids.</param>
    /// <param name="startFrame">First frame of the sequence.</param>
    /// <param name="framesPerLayer">Frames each shot holds, 1 through <see cref="MaxFramesPerLayer"/>.</param>
    /// <returns>True when the document is in the requested state and the single undo step was committed.</returns>
    public static bool SequenceBackToBack(
        EditorDocument document,
        IReadOnlyList<Guid> layerIds,
        int startFrame,
        int framesPerLayer)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (layerIds is null || layerIds.Count is < 1 or > MaxLayers) return false;
        if (startFrame < 0 || framesPerLayer is < 1 or > MaxFramesPerLayer) return false;

        long end = startFrame + (long)layerIds.Count * framesPerLayer;
        if (end > ProjectTimeline.MaxFrames) return false;
        if (!TryCollectTargets(document, layerIds, out var targets)) return false;

        int endExclusive = (int)end;
        return TryCommit(document, "ChoreographSequence",
            draft => Sequence(draft, targets, startFrame, framesPerLayer, endExclusive));
    }

    // --- The four moves, run against the detached draft ---

    private static void Stagger(
        EditorDocument draft,
        IReadOnlyList<Target> targets,
        int startFrame,
        int stepFrames,
        int slideDurationFrames,
        double slideOffsetPx,
        int endExclusive)
    {
        PrepareTimeline(draft, endExclusive);
        var timeline = draft.Snapshot.Manifest.Timeline!;
        for (int index = 0; index < targets.Count; index++)
        {
            var target = targets[index];
            int entrance = startFrame + index * stepFrames;
            int settle = entrance + slideDurationFrames - 1;
            var track = Track(timeline, target.Id);

            // The layer opens on its own entrance frame and holds after the slide. A layer whose own
            // clip ended earlier is only extended over its slide, never stretched to the whole timeline.
            track.InFrame = entrance;
            track.OutFrame = Math.Min(timeline.DurationFrames, Math.Max(track.OutFrame, entrance + slideDurationFrames));
            if (track.OutFrame <= track.InFrame) track.OutFrame = track.InFrame + 1;

            // The entrance owns its slide: an older curve inside the window would fight the new one.
            Own(track, AnimationProperty.PositionX, entrance, settle);
            Add(track, AnimationProperty.PositionX, entrance, target.Center.X + slideOffsetPx);
            Add(track, AnimationProperty.PositionX, settle, target.Center.X);
        }
    }

    private static void ArrangeGrid(
        EditorDocument draft,
        IReadOnlyList<Target> targets,
        int columns,
        int startFrame,
        int durationFrames,
        double paddingPx,
        int endExclusive)
    {
        PrepareTimeline(draft, endExclusive);
        var manifest = draft.Snapshot.Manifest;
        int rows = (targets.Count + columns - 1) / columns;
        double cellWidth = targets.Max(target => target.Size.Width);
        double cellHeight = targets.Max(target => target.Size.Height);
        double left = (manifest.Width - (columns * cellWidth + (columns - 1) * paddingPx)) / 2;
        double top = (manifest.Height - (rows * cellHeight + (rows - 1) * paddingPx)) / 2;
        int settle = startFrame + durationFrames - 1;

        for (int index = 0; index < targets.Count; index++)
        {
            var target = targets[index];
            int column = index % columns, row = index / columns;
            var cell = new PointD(
                left + column * (cellWidth + paddingPx) + cellWidth / 2,
                top + row * (cellHeight + paddingPx) + cellHeight / 2);

            // Where the layer actually stands on the first frame of the move: its keyed pose when it
            // has one, its resting placement otherwise. The move starts there, so nothing jumps.
            var start = Track(manifest.Timeline!, target.Id);
            double fromX = AnimationEvaluator.Sample(start.PositionX, startFrame, target.Center.X);
            double fromY = AnimationEvaluator.Sample(start.PositionY, startFrame, target.Center.Y);

            // The resting placement becomes the cell, so the grid survives without the animation.
            MoveTo(draft, target.Id, cell);
            var track = Track(manifest.Timeline!, target.Id);
            track.InFrame = Math.Min(track.InFrame, startFrame);
            track.OutFrame = Math.Min(manifest.Timeline!.DurationFrames, Math.Max(track.OutFrame, endExclusive));
            if (track.OutFrame <= track.InFrame) track.OutFrame = track.InFrame + 1;

            // The settle owns the position from here on: a later key would drag the layer out of its cell.
            OwnFrom(track, AnimationProperty.PositionX, startFrame);
            OwnFrom(track, AnimationProperty.PositionY, startFrame);
            Add(track, AnimationProperty.PositionX, startFrame, fromX);
            Add(track, AnimationProperty.PositionY, startFrame, fromY);
            Add(track, AnimationProperty.PositionX, settle, cell.X);
            Add(track, AnimationProperty.PositionY, settle, cell.Y);
        }
    }

    private static void Mirror(EditorDocument draft, Guid layerId)
    {
        var manifest = draft.Snapshot.Manifest;
        var timeline = manifest.Timeline!;
        var layer = manifest.Layers.First(candidate => candidate.Id == layerId);
        var track = timeline.Tracks.First(candidate => candidate.LayerId == layerId);
        double axis = manifest.Width / 2.0;

        // Values only: no key moves, so a media layer's content stays exactly where it was.
        track.PositionX = track.PositionX.Select(key => key with { Value = PositiveZero(2 * axis - key.Value) }).ToList();
        track.Rotation = track.Rotation.Select(key => key with { Value = PositiveZero(-key.Value) }).ToList();
        track.RotateY = track.RotateY.Select(key => key with { Value = PositiveZero(-key.Value) }).ToList();

        // The resting placement mirrors with the motion, and the artwork turns over the way a mirror
        // turns it: the reflection has to read the same after the keys are deleted.
        var previous = layer.Transform;
        var mirrored = previous.Mirrored(horizontally: true, axis);
        mirrored.Rotation = PositiveZero(mirrored.Rotation);
        if (layer.MaskLinked != false && layer.MaskPlacement is { } placement)
            layer.MaskPlacement = placement.Following(previous, mirrored);
        layer.Transform = mirrored;
    }

    private static void Sequence(
        EditorDocument draft,
        IReadOnlyList<Target> targets,
        int startFrame,
        int framesPerLayer,
        int endExclusive)
    {
        PrepareTimeline(draft, endExclusive);
        var timeline = draft.Snapshot.Manifest.Timeline!;
        for (int index = 0; index < targets.Count; index++)
        {
            var target = targets[index];
            int shotIn = startFrame + index * framesPerLayer;
            var track = Track(timeline, target.Id);

            // Retiming a shot retimes its animation: every key keeps the offset from the in point it
            // had, so the motion the layer was authored with still plays inside its own window.
            int delta = shotIn - track.InFrame;
            if (delta != 0) ShiftKeys(track, delta, timeline.DurationFrames);

            track.InFrame = shotIn;
            track.OutFrame = shotIn + framesPerLayer;
        }
    }

    // --- Shared plumbing ---

    /// <summary>
    /// Resolves the requested ids into measurable layers, refusing everything the four moves cannot
    /// animate honestly: empty or oversized lists, duplicate or missing ids, folders, adjustment
    /// layers, blank layers without pixels, invalid placements, locked positions, and layers carrying
    /// a native media clip — their keys live in content time, so retiming them would desynchronize the
    /// picture instead of moving the motion.
    /// </summary>
    private static bool TryCollectTargets(EditorDocument document, IReadOnlyList<Guid> layerIds, out List<Target> targets)
    {
        targets = [];
        var seen = new HashSet<Guid>();
        var manifest = document.Snapshot.Manifest;
        foreach (var layerId in layerIds)
        {
            if (layerId == Guid.Empty || !seen.Add(layerId)) return false;
            var layer = manifest.Layers.FirstOrDefault(candidate => candidate.Id == layerId);
            if (layer is null || layer.IsGroupOrFalse || layer.Adjustment is not null || layer.ImageFile is null
                || !layer.Transform.IsValid || !document.CanEditLayer(layerId, LayerLocks.Position)) return false;
            var track = manifest.Timeline?.Tracks.FirstOrDefault(candidate => candidate.LayerId == layerId);
            if (track?.Media is not null) return false;
            targets.Add(new Target(layer.Id, layer.Transform.Center, layer.Transform.Size));
        }
        return true;
    }

    /// <summary>
    /// Whether a mirror has something to reflect: a drawable placement that can carry position and
    /// rotation keys at all, unlocked for position edits, with at least one key to mirror.
    /// </summary>
    private static bool CanMirror(EditorDocument document, Guid layerId)
    {
        var manifest = document.Snapshot.Manifest;
        var layer = manifest.Layers.FirstOrDefault(candidate => candidate.Id == layerId);
        if (layer is null || layer.IsGroupOrFalse || layer.Adjustment is not null
            || !layer.Transform.IsValid || !document.CanEditLayer(layerId, LayerLocks.Position)) return false;
        var track = manifest.Timeline?.Tracks.FirstOrDefault(candidate => candidate.LayerId == layerId);
        return track is not null
            && (track.PositionX.Count > 0 || track.Rotation.Count > 0 || track.RotateY.Count > 0);
    }

    /// <summary>Publishes one automation step, refusing invalid input rather than half-applying it.</summary>
    private static bool TryCommit(EditorDocument document, string operation, Action<EditorDocument> build)
    {
        try
        {
            var edit = document.PrepareAutomation(build, operation);
            return edit.Commit();
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or ProjectFormatException)
        {
            return false;
        }
    }

    /// <summary>Aborts the draft when the document refuses a write, so nothing is half-written.</summary>
    private static void Require(bool applied, string operation)
    {
        if (!applied) throw new InvalidOperationException($"The {operation} step could not write its timeline.");
    }

    /// <summary>Creates the timeline if needed and grows it so <paramref name="endExclusive"/> fits.</summary>
    private static void PrepareTimeline(EditorDocument draft, int endExclusive)
    {
        var timeline = draft.Snapshot.Manifest.Timeline;
        int frameRate = timeline?.FramesPerSecond ?? DefaultFramesPerSecond;
        int duration = Math.Max(timeline?.DurationFrames ?? DefaultDurationFrames, endExclusive);
        Require(draft.SetAnimationSettings(duration, frameRate, timeline?.Loop ?? true), "choreography");
    }

    /// <summary>
    /// The layer's animation track, created the way the timeline editor creates one — spanning the
    /// current duration — so a layer that was never animated still lands on the same defaults.
    /// </summary>
    private static LayerAnimationTrack Track(ProjectTimeline timeline, Guid layerId)
    {
        var track = timeline.Tracks.FirstOrDefault(candidate => candidate.LayerId == layerId);
        if (track is not null) return track;
        track = new LayerAnimationTrack { LayerId = layerId, InFrame = 0, OutFrame = timeline.DurationFrames };
        timeline.Tracks.Add(track);
        return track;
    }

    /// <summary>Drops the keys a move owns inside <c>[from, to]</c>, so the new curve replaces the old one.</summary>
    private static void Own(LayerAnimationTrack track, AnimationProperty property, int from, int to)
        => track.Keys(property).RemoveAll(key => key.Frame >= from && key.Frame <= to);

    /// <summary>Drops every key from <paramref name="from"/> on, so the move holds its final pose.</summary>
    private static void OwnFrom(LayerAnimationTrack track, AnimationProperty property, int from)
        => track.Keys(property).RemoveAll(key => key.Frame >= from);

    /// <summary>
    /// Writes one smooth key, replacing any key already on that frame. Smooth is the only interpolation
    /// the timeline offers that eases in and out, which is what makes a slide read as a slide.
    /// </summary>
    private static void Add(LayerAnimationTrack track, AnimationProperty property, int frame, double value)
    {
        var keys = track.Keys(property);
        keys.RemoveAll(key => key.Frame == frame);
        keys.Add(new AnimationKeyframe { Frame = frame, Value = value, Interpolation = "smooth" });
        keys.Sort((left, right) => left.Frame.CompareTo(right.Frame));
    }

    /// <summary>Moves a layer until its center sits on <paramref name="center"/>, mask riding along.</summary>
    private static void MoveTo(EditorDocument draft, Guid layerId, PointD center)
    {
        var layer = draft.Snapshot.Manifest.Layers.FirstOrDefault(candidate => candidate.Id == layerId);
        if (layer is null) return;
        var current = layer.Transform.Center;
        double deltaX = center.X - current.X, deltaY = center.Y - current.Y;
        if (deltaX == 0 && deltaY == 0) return;
        draft.MoveLayerBy(layerId, deltaX, deltaY);
    }

    /// <summary>Slides every key by the same number of frames, dropping the ones that leave the timeline.</summary>
    private static void ShiftKeys(LayerAnimationTrack track, int delta, int durationFrames)
    {
        foreach (var property in Enum.GetValues<AnimationProperty>())
        {
            var keys = track.Keys(property);
            if (keys.Count == 0) continue;
            var shifted = keys
                .Select(key => key with { Frame = key.Frame + delta })
                .Where(key => key.Frame >= 0 && key.Frame < durationFrames)
                .ToList();
            keys.Clear();
            keys.AddRange(shifted);
        }
    }

    /// <summary>
    /// A mirrored zero is zero, not minus zero. Without this a saved manifest would differ from the
    /// one the move was given only by the sign of a zero, which is a diff nobody asked for.
    /// </summary>
    private static double PositiveZero(double value) => value == 0 ? 0 : value;
}
