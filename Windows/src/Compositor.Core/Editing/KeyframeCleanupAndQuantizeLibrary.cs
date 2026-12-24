namespace Compositor.Core;

/// <summary>
/// After Effects-grade keyframe batch tools for Windows: cleaning up an over-keyed curve, snapping
/// keys to a beat or a fixed step, flipping a segment of keys over its own center, and squeezing or
/// stretching the timing of a whole layer.
/// <para>
/// Every operation rewrites the frame numbers of the keys a layer already has and nothing else: no
/// value is changed, no key is invented, no pixel is re-encoded, and the clip window, the media
/// settings, the masks and every other layer stay exactly as they were. Because a frame grid is
/// discrete, three of the four operations can put two authored keys on one frame; those collisions
/// are merged rather than refused, the later pose winning — the pose that instant shows once the grid
/// can no longer hold both — and the merged list stays strictly increasing so
/// <see cref="ProjectValidator.Validate"/> still passes. One
/// <see cref="EditorDocument.PrepareAutomation"/> fork carries each rewrite, so a refused request
/// publishes nothing and a success is exactly one <c>Undo()</c>.
/// </para>
/// <list type="bullet">
/// <item><see cref="SimplifyRedundantKeyframes"/>: Ramer–Douglas–Peucker cleanup of a hand-keyed or
/// tracked curve, keeping the ends and dropping only the keys a straight line already covers.</item>
/// <item><see cref="QuantizeKeyframesToGrid"/>: snapping every key to a musical or editorial grid
/// (<c>gridStepFrames</c> wide, phase shifted by <c>offsetFrames</c>), merging the keys that land
/// together.</item>
/// <item><see cref="ReverseKeyframeSegment"/>: mirroring the keys of one window around its center, the
/// timing equivalent of playing that stretch of the animation backwards.</item>
/// <item><see cref="StretchKeyframeTiming"/>: multiplying every key's distance from an anchor frame,
/// so the whole animation plays faster or slower around a pose that does not move.</item>
/// </list>
/// <para>
/// Keys are addressed the way the editor stores them. A track without a media clip keeps its keys in
/// timeline frames, which is what every caller here passes; a track with a clip keeps them in the
/// source's own time, starting at the frame behind the clip's in point, so a request in timeline
/// frames is translated before it is read or written. A window that would fall outside the frames a
/// track can hold — before zero, on or after the timeline's last frame, or past
/// <see cref="ProjectTimeline.MaxFrames"/> on a media track — is refused instead of clipped, and so is
/// a stretch that would push an authored key off the timeline, because silently dropping animation is
/// worse than saying no.
/// </para>
/// </summary>
public static class KeyframeCleanupAndQuantizeLibrary
{
    /// <summary>
    /// The value error a dropped key may introduce before simplify keeps it: half a document pixel,
    /// half a degree, half a percent — a difference no viewer can see. Read it in the property's own
    /// unit, never in frames.
    /// </summary>
    public const double DefaultSimplifyTolerance = .5;

    /// <summary>The finest grid a quantize accepts: every frame.</summary>
    public const int MinGridStepFrames = 1;

    /// <summary>The slowest timing factor a stretch accepts: an eighth of real time.</summary>
    public const double MinTimeScale = .125;

    /// <summary>The fastest timing factor a stretch accepts: eight times real time.</summary>
    public const double MaxTimeScale = 8.0;

    /// <summary>The interpolation a stepped key stores; such a key is an anchor, never a sample.</summary>
    private const string SteppedInterpolation = "hold";

    private static readonly AnimationProperty[] AnimatedProperties = Enum.GetValues<AnimationProperty>();

    /// <summary>
    /// What one batch rewrite did, counted over every property of the one track it touched, so a
    /// caller can report the edit without diffing the timeline itself. A request that found nothing
    /// to change still succeeds and returns a result whose <see cref="Changed"/> is
    /// <see langword="false"/>.
    /// </summary>
    /// <param name="KeyframesBefore">Keys the track held before the call, over every property.</param>
    /// <param name="KeyframesAfter">Keys the track holds after it.</param>
    /// <param name="MovedKeyframes">Keys that survived the call but changed frame.</param>
    public sealed record KeyframeEditResult(int KeyframesBefore, int KeyframesAfter, int MovedKeyframes)
    {
        /// <summary>Keys the call removed or merged into a neighbor.</summary>
        public int RemovedKeyframes => KeyframesBefore - KeyframesAfter;

        /// <summary>Whether the call published a history step: it did when any key moved or went.</summary>
        public bool Changed => MovedKeyframes > 0 || KeyframesBefore != KeyframesAfter;
    }

    // ------------------------------------------------------------------ simplify

    /// <summary>
    /// Ramer–Douglas–Peucker cleanup of one layer's curve: keys that a straight line between their
    /// neighbors already covers, to within <paramref name="tolerance"/> in the property's own unit,
    /// are removed. The first and last key of every property are always kept — they anchor the
    /// segment — and so is every stepped (<c>hold</c>) key, because a hold is a discontinuity rather
    /// than a sample and no value tolerance can stand in for it. Each run of interpolated keys between
    /// two anchors is simplified independently, which is what keeps a curve's shape where it turns
    /// sharply while collapsing the evenly spaced keys a tracker or an expression left behind.
    /// </summary>
    /// <param name="document">The open document; nothing is published when the request is refused.</param>
    /// <param name="layerId">Layer whose keys are simplified; it must have an animation track.</param>
    /// <param name="tolerance">
    /// Largest value error a removed key may introduce, in the property's own unit (pixels for
    /// position and perspective, degrees for rotation, a fraction for scale and opacity). Zero removes
    /// only keys that sit exactly on the chord. Must be finite and not negative.
    /// </param>
    /// <returns>
    /// What the cleanup did, including how many keys it removed, or <see langword="null"/> when the
    /// layer, its track, the lock or the tolerance was refused and the document is unchanged.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is null.</exception>
    public static KeyframeEditResult? SimplifyRedundantKeyframes(EditorDocument document, Guid layerId,
        double tolerance = DefaultSimplifyTolerance)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!double.IsFinite(tolerance) || tolerance < 0) return null;
        if (FindTarget(document, layerId) is not { } target) return null;

        int before = CountKeys(target.Track);
        var planned = new Dictionary<AnimationProperty, List<AnimationKeyframe>>();
        foreach (var property in AnimatedProperties)
        {
            var keys = target.Track.Keys(property);
            if (keys.Count < 3) continue;
            var simplified = SimplifyKeys(keys, tolerance);
            if (simplified.Count != keys.Count) planned[property] = simplified;
        }
        if (planned.Count == 0) return new KeyframeEditResult(before, before, 0);
        return Publish(document, layerId, planned, before, moved: 0, "AnimationSimplifyKeyframes");
    }

    /// <summary>
    /// One property's keys after cleanup: mandatory keys are the two ends and every stepped key, and
    /// the interpolated run between two mandatory keys goes through <see cref="SimplifyRun"/>.
    /// </summary>
    private static List<AnimationKeyframe> SimplifyKeys(IReadOnlyList<AnimationKeyframe> keys, double tolerance)
    {
        int count = keys.Count;
        var keep = new bool[count];
        keep[0] = true;
        keep[count - 1] = true;
        for (int index = 1; index < count - 1; index++)
            if (IsStepped(keys[index].Interpolation)) keep[index] = true;

        int anchor = 0;
        for (int index = 1; index < count; index++)
        {
            if (!keep[index]) continue;
            // A run of at least one key between two anchors is worth simplifying; adjacent anchors
            // leave nothing in between.
            if (index > anchor + 1) SimplifyRun(keys, keep, anchor, index, tolerance);
            anchor = index;
        }

        var simplified = new List<AnimationKeyframe>(count);
        for (int index = 0; index < count; index++)
            if (keep[index]) simplified.Add(keys[index]);
        return simplified;
    }

    /// <summary>
    /// Ramer–Douglas–Peucker over one run of keys: the sample that deviates most from the chord its
    /// endpoints draw is kept when that deviation exceeds the tolerance, and the two halves are then
    /// treated the same way. An explicit stack rather than recursion, because a track may hold tens of
    /// thousands of keys and a hand-keyed curve can be deeply unbalanced. The deviation is the
    /// difference in the property's own unit at the key's own frame — the error a viewer would see if
    /// the key were dropped — so a frame axis is never mixed into a value axis.
    /// </summary>
    private static void SimplifyRun(IReadOnlyList<AnimationKeyframe> keys, bool[] keep, int first, int last,
        double tolerance)
    {
        var pending = new Stack<(int First, int Last)>();
        pending.Push((first, last));
        while (pending.Count > 0)
        {
            var (start, end) = pending.Pop();
            if (end <= start + 1) continue;
            int worst = -1;
            double worstError = 0;
            for (int index = start + 1; index < end; index++)
            {
                double error = Math.Abs(keys[index].Value - Chord(keys[start], keys[end], keys[index].Frame));
                if (error > worstError) { worstError = error; worst = index; }
            }
            // Nothing deviates, or the worst deviation is inside the tolerance: the whole run is the
            // chord and every key in it goes.
            if (worst < 0 || worstError <= tolerance) continue;
            keep[worst] = true;
            pending.Push((start, worst));
            pending.Push((worst, end));
        }
    }

    /// <summary>The value the straight chord between two keys holds on an in-between frame.</summary>
    private static double Chord(AnimationKeyframe start, AnimationKeyframe end, int frame)
    {
        int span = end.Frame - start.Frame;
        if (span <= 0) return end.Value;
        return start.Value + (end.Value - start.Value) * ((frame - start.Frame) / (double)span);
    }

    // ------------------------------------------------------------------ quantize

    /// <summary>
    /// Snaps every key of one layer onto a fixed grid, the timing equivalent of quantizing a curve to
    /// beats: a key moves to the nearest line of a grid <paramref name="gridStepFrames"/> wide, phase
    /// shifted by <paramref name="offsetFrames"/>, so a 12-frame step at 24 fps quantizes to half
    /// seconds and the offset can put the grid on the downbeat instead of on frame zero. Two keys that
    /// round onto one line are merged, keeping the later pose, and a key that would round past the end
    /// of the frames the track can hold is pulled onto the last frame rather than refused, because a
    /// quantization is a nudge of at most half a step and dropping the key instead would be worse.
    /// </summary>
    /// <param name="document">The open document; nothing is published when the request is refused.</param>
    /// <param name="layerId">Layer whose keys are snapped; it must have an animation track.</param>
    /// <param name="gridStepFrames">
    /// Grid width in frames, <see cref="MinGridStepFrames"/>–<see cref="ProjectTimeline.MaxFrames"/>.
    /// </param>
    /// <param name="offsetFrames">
    /// Grid phase in frames; the grid lines are <c>offsetFrames + n · gridStepFrames</c>. Any integer is
    /// accepted, and an offset outside one step is the same grid a whole number of steps nearer zero
    /// describes.
    /// </param>
    /// <returns>
    /// What the snap did — keys moved, keys merged — or <see langword="null"/> when the layer, its
    /// track, the lock or the step was refused and the document is unchanged.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is null.</exception>
    public static KeyframeEditResult? QuantizeKeyframesToGrid(EditorDocument document, Guid layerId,
        int gridStepFrames, int offsetFrames = 0)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (gridStepFrames is < MinGridStepFrames or > ProjectTimeline.MaxFrames) return null;
        if (FindTarget(document, layerId) is not { } target) return null;

        // The grid is stated in timeline frames, so its phase moves with the track's own key space.
        long phase = (long)offsetFrames + target.Space.Offset;
        int before = CountKeys(target.Track);
        var planned = new Dictionary<AnimationProperty, List<AnimationKeyframe>>();
        int moved = 0;
        foreach (var property in AnimatedProperties)
        {
            var keys = target.Track.Keys(property);
            if (keys.Count == 0) continue;
            var rewrite = RewriteFrames(keys, target.Space.Ceiling,
                frame => Snap(frame, phase, gridStepFrames));
            if (rewrite.Keys.Count == keys.Count && rewrite.Moved == 0) continue;
            planned[property] = rewrite.Keys;
            moved += rewrite.Moved;
        }
        if (planned.Count == 0) return new KeyframeEditResult(before, before, 0);
        return Publish(document, layerId, planned, before, moved, "AnimationQuantizeKeyframes");
    }

    /// <summary>
    /// One frame number on a grid of <paramref name="step"/> frames starting at
    /// <paramref name="phase"/>, rounded half away from zero — the convention
    /// <see cref="EditorDocument.SetAnimationSettings"/> uses — and clamped only by the caller. Long
    /// arithmetic throughout, so a one-frame step on the last frame of a 216,000-frame timeline cannot
    /// overflow.
    /// </summary>
    private static long Snap(int frame, long phase, int step)
    {
        double lines = (frame - phase) / (double)step;
        return phase + step * (long)Math.Round(lines, MidpointRounding.AwayFromZero);
    }

    // ------------------------------------------------------------------ reverse

    /// <summary>
    /// Mirrors the keys of one window in time: a key sitting <c>k</c> frames after
    /// <paramref name="startFrame"/> moves to <c>k</c> frames before <paramref name="endFrame"/> and
    /// vice versa, so the segment plays backwards while the frames outside it, and the clip's own in
    /// and out points, stay where they are. Values travel with their keys: a rise over the window
    /// becomes a fall, which is exactly what reversing a piece of animation means. A key on the exact
    /// center of the window cannot move and stays put, and the mapping is its own inverse, so
    /// reversing the same window twice restores the keys exactly.
    /// </summary>
    /// <param name="document">The open document; nothing is published when the request is refused.</param>
    /// <param name="layerId">Layer whose segment is flipped; it must have an animation track.</param>
    /// <param name="startFrame">First frame of the window, inclusive, in timeline frames.</param>
    /// <param name="endFrame">
    /// Last frame of the window, inclusive; must be after <paramref name="startFrame"/>. Both ends have
    /// to be frames the track can hold — zero or later and before the timeline's last frame, or before
    /// the format's keyframe ceiling on a media track — because a window the keys cannot occupy is a
    /// mistake in the request, not something to shorten.
    /// </param>
    /// <returns>
    /// What the flip did — how many keys changed frame — or <see langword="null"/> when the layer, its
    /// track, the lock or the window was refused and the document is unchanged.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is null.</exception>
    public static KeyframeEditResult? ReverseKeyframeSegment(EditorDocument document, Guid layerId,
        int startFrame, int endFrame)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (startFrame < 0 || endFrame <= startFrame) return null;
        if (FindTarget(document, layerId) is not { } target) return null;
        if (!target.Space.TryToKeys(startFrame, endFrame, out int startKey, out int endKey)) return null;

        int before = CountKeys(target.Track);
        var planned = new Dictionary<AnimationProperty, List<AnimationKeyframe>>();
        int moved = 0;
        foreach (var property in AnimatedProperties)
        {
            var keys = target.Track.Keys(property);
            if (keys.Count == 0) continue;
            int keyMoved = 0;
            var mirrored = new List<AnimationKeyframe>(keys.Count);
            foreach (var key in keys)
            {
                if (key.Frame < startKey || key.Frame > endKey) { mirrored.Add(key); continue; }
                int frame = startKey + endKey - key.Frame;
                if (frame != key.Frame) keyMoved++;
                mirrored.Add(key with { Frame = frame });
            }
            if (keyMoved == 0) continue;
            // The window maps order-reversing, so the mirrored run has to be put back in frame order;
            // keys outside the window keep their relative places, so a plain sort is exact here.
            mirrored.Sort(static (left, right) => left.Frame.CompareTo(right.Frame));
            planned[property] = mirrored;
            moved += keyMoved;
        }
        if (planned.Count == 0) return new KeyframeEditResult(before, before, 0);
        return Publish(document, layerId, planned, before, moved, "AnimationReverseKeyframes");
    }

    // ------------------------------------------------------------------ stretch

    /// <summary>
    /// Scales the timing of one layer around an anchor frame: every key moves to
    /// <c>anchorFrame + round((frame − anchorFrame) · timeScale)</c>, so the pose on the anchor stays
    /// exactly where it is, a <paramref name="timeScale"/> of 2 doubles every interval (slow motion)
    /// and 0.5 halves them (fast motion). Frames stay integral and rounding is half away from zero,
    /// the same convention a frame-rate change uses, so two stretches that describe the same time land
    /// on the same frame. Keys that round onto one frame are merged keeping the later pose, and a
    /// factor that would sweep an authored key off the timeline is refused instead of clipped.
    /// </summary>
    /// <param name="document">The open document; nothing is published when the request is refused.</param>
    /// <param name="layerId">Layer whose timing is scaled; it must have an animation track.</param>
    /// <param name="timeScale">
    /// Multiplier for every key's distance from the anchor, <see cref="MinTimeScale"/>–
    /// <see cref="MaxTimeScale"/>. Greater than one stretches, less than one squeezes.
    /// </param>
    /// <param name="anchorFrame">Frame that does not move, in timeline frames; zero or later.</param>
    /// <returns>
    /// What the stretch did — keys moved, keys merged — or <see langword="null"/> when the layer, its
    /// track, the lock, the multiplier or the anchor was refused, or when an authored key would land
    /// outside the frames the track can hold, and the document is unchanged.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is null.</exception>
    public static KeyframeEditResult? StretchKeyframeTiming(EditorDocument document, Guid layerId,
        double timeScale, int anchorFrame = 0)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!double.IsFinite(timeScale) || timeScale is < MinTimeScale or > MaxTimeScale) return null;
        if (anchorFrame < 0) return null;
        if (FindTarget(document, layerId) is not { } target) return null;
        int anchorKey = target.Space.ToKeyFrame(anchorFrame);
        if (anchorKey < 0) return null;

        // Every key has to fit: a stretch is not a nudge, so a factor that sweeps the animation off
        // the end of the timeline is refused here rather than discovered by the validator or, worse,
        // silently collapsed onto the last frame.
        if (!StretchFits(target.Track, target.Space.Ceiling, anchorKey, timeScale)) return null;

        int before = CountKeys(target.Track);
        var planned = new Dictionary<AnimationProperty, List<AnimationKeyframe>>();
        int moved = 0;
        foreach (var property in AnimatedProperties)
        {
            var keys = target.Track.Keys(property);
            if (keys.Count == 0) continue;
            var rewrite = RewriteFrames(keys, target.Space.Ceiling,
                frame => Stretched(frame, anchorKey, timeScale));
            if (rewrite.Keys.Count == keys.Count && rewrite.Moved == 0) continue;
            planned[property] = rewrite.Keys;
            moved += rewrite.Moved;
        }
        if (planned.Count == 0) return new KeyframeEditResult(before, before, 0);
        return Publish(document, layerId, planned, before, moved, "AnimationStretchKeyframes");
    }

    /// <summary>One authored key frame after the stretch, rounded half away from zero.</summary>
    private static long Stretched(int frame, int anchorKey, double timeScale) =>
        anchorKey + (long)Math.Round((frame - anchorKey) * timeScale, MidpointRounding.AwayFromZero);

    /// <summary>Whether every authored key of the track lands inside the frames it can hold.</summary>
    private static bool StretchFits(LayerAnimationTrack track, int ceiling, int anchorKey, double timeScale)
    {
        foreach (var property in AnimatedProperties)
        {
            foreach (var key in track.Keys(property))
            {
                long frame = Stretched(key.Frame, anchorKey, timeScale);
                if (frame < 0 || frame >= ceiling) return false;
            }
        }
        return true;
    }

    // ------------------------------------------------------------------ planning

    /// <summary>One property's keys with their new frames, and how many of them actually moved.</summary>
    private readonly record struct FrameRewrite(List<AnimationKeyframe> Keys, int Moved);

    /// <summary>
    /// Rebuilds one property's keys with a new frame for each, keeping the list strictly increasing:
    /// a rounded frame that lands on the frame the previous key already took replaces it, so the later
    /// pose wins — the rule a frame-rate change uses when two authored keys land on one frame — and
    /// the surviving list still satisfies the timeline's "frames strictly increase" rule. Frame
    /// numbers are clamped into the range the track can hold, and <see cref="FrameRewrite.Moved"/> is
    /// raised for every surviving key whose frame actually changed.
    /// </summary>
    private static FrameRewrite RewriteFrames(IReadOnlyList<AnimationKeyframe> keys, int ceiling,
        Func<int, long> map)
    {
        var rewritten = new List<AnimationKeyframe>(keys.Count);
        int moved = 0;
        foreach (var key in keys)
        {
            var rewrittenKey = key with { Frame = (int)Math.Clamp(map(key.Frame), 0L, ceiling - 1L) };
            if (rewritten.Count > 0 && rewritten[^1].Frame == rewrittenKey.Frame)
            {
                // Merged: the later pose replaces the earlier one, and neither counts as a move.
                rewritten[^1] = rewrittenKey;
                continue;
            }
            rewritten.Add(rewrittenKey);
            if (rewrittenKey.Frame != key.Frame) moved++;
        }
        return new FrameRewrite(rewritten, moved);
    }

    /// <summary>
    /// Publishes planned key lists as one history step. The plan was computed from the document as it
    /// stands, so the fork only has to own the planned properties; the timeline itself, the clip
    /// window, the media settings and every value are left untouched. A refusal inside the fork turns
    /// into a plain <see langword="null"/> with the document unchanged.
    /// </summary>
    private static KeyframeEditResult? Publish(EditorDocument document, Guid layerId,
        IReadOnlyDictionary<AnimationProperty, List<AnimationKeyframe>> planned, int before, int moved,
        string operation)
    {
        try
        {
            var edit = document.PrepareAutomation(draft =>
            {
                if (draft.Snapshot.Manifest.Timeline is not { } timeline)
                    throw new InvalidOperationException("The timeline went away.");
                var track = timeline.Tracks.FirstOrDefault(candidate => candidate.LayerId == layerId)
                    ?? throw new InvalidOperationException("The layer's animation track went away.");
                foreach (var (property, keys) in planned)
                {
                    var target = track.Keys(property);
                    target.Clear();
                    target.AddRange(keys);
                }
            }, operation);
            if (!edit.Commit()) return null;
            int after = edit.Snapshot.Manifest.Timeline?.Tracks.FirstOrDefault(candidate => candidate.LayerId == layerId)
                is { } written ? CountKeys(written) : before;
            return new KeyframeEditResult(before, after, moved);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or ProjectFormatException)
        {
            return null;
        }
    }

    // ------------------------------------------------------------------ plumbing

    /// <summary>
    /// The frames one track's keys live in and the frame count it can hold. A track with a media clip
    /// stores its keys in the source's own time — the frame behind the clip's in point is key frame
    /// zero — and its keys stop at the format ceiling instead of at the timeline's end; every other
    /// track stores timeline frames and stops at the timeline's duration.
    /// </summary>
    private readonly record struct TrackSpace(int Offset, int Ceiling)
    {
        /// <summary>One authored (timeline) frame as the frame number the keys are stored on.</summary>
        public int ToKeyFrame(int timelineFrame) => timelineFrame + Offset;

        /// <summary>Whether a stored key frame is inside the frames this track can hold.</summary>
        public bool Holds(int keyFrame) => keyFrame >= 0 && keyFrame < Ceiling;

        /// <summary>
        /// A window of timeline frames as the inclusive key frames it covers, or
        /// <see langword="false"/> when either end falls outside what this track can store — a window
        /// that starts before the frames a clip keeps (its in point sits past the stored source frame)
        /// or one that reaches the frame after the last the track can hold.
        /// </summary>
        public bool TryToKeys(int startFrame, int endFrame, out int startKey, out int endKey)
        {
            startKey = ToKeyFrame(startFrame);
            endKey = ToKeyFrame(endFrame);
            return Holds(startKey) && Holds(endKey);
        }
    }

    /// <summary>One layer's animation track plus the frame space its keys are addressed in.</summary>
    private readonly record struct Target(LayerAnimationTrack Track, TrackSpace Space);

    /// <summary>
    /// The layer, its track and the frames that track stores keys in, or null when the layer is not
    /// editable or has never been animated.
    /// </summary>
    private static Target? FindTarget(EditorDocument document, Guid layerId)
    {
        if (layerId == Guid.Empty) return null;
        var manifest = document.Snapshot.Manifest;
        if (manifest.Layers.All(candidate => candidate.Id != layerId)) return null;
        // Every one of these operations rewrites when keys fire, which is the layer's animation
        // timing: a layer locked for position edits refuses all four, the rule MoveAnimationKeys uses.
        if (!document.CanEditLayer(layerId, LayerLocks.None) || !document.CanEditLayer(layerId, LayerLocks.Position)) return null;
        if (manifest.Timeline is not { } timeline) return null;
        var track = timeline.Tracks.FirstOrDefault(candidate => candidate.LayerId == layerId);
        if (track is null) return null;
        int ceiling = track.ContentOffsetFrames is null ? timeline.DurationFrames : ProjectTimeline.MaxFrames;
        if (ceiling < 1) return null;
        int offset = track.ContentOffsetFrames is { } contentOffset ? contentOffset - track.InFrame : 0;
        return new Target(track, new TrackSpace(offset, ceiling));
    }

    /// <summary>Every key the track holds, over every animatable property.</summary>
    private static int CountKeys(LayerAnimationTrack track)
    {
        int total = 0;
        foreach (var property in AnimatedProperties) total += track.Keys(property).Count;
        return total;
    }

    /// <summary>Whether an interpolation steps instead of interpolating, and so anchors a run.</summary>
    private static bool IsStepped(string? interpolation) =>
        string.Equals(interpolation, SteppedInterpolation, StringComparison.Ordinal);
}
