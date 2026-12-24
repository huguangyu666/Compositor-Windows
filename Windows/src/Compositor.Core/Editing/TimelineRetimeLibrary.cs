namespace Compositor.Core;

/// <summary>
/// Lossless time-base changes for a whole document: converting the project frame rate
/// (30 ↔ 60 ↔ 24 ↔ 120 fps) and scaling the global playback speed (0.5× slow motion, 2× fast
/// motion), each as one undoable step.
/// <para>
/// Both operations are the same edit with a different scale — a retime maps every authored time in
/// the timeline onto a new frame grid, and nothing else. The project's total duration in seconds is
/// what is preserved: at <c>target fps / source fps</c> the timeline's frame count, every track's
/// <see cref="LayerAnimationTrack.InFrame"/> and <see cref="LayerAnimationTrack.OutFrame"/>, every
/// keyframe frame number, a media clip's content offset and fades, and a shadow morph's window all
/// move by that one ratio. A position ramp therefore keeps its poses on the same instants, an audio
/// clip keeps its source position, and a 10-second shot is still 10 seconds at the new rate — the
/// picture plays exactly as it did, sampled on a finer or coarser grid.
/// </para>
/// <para>
/// Because a frame grid is discrete, a finer source grid can put two authored keys on one
/// destination frame (24 → 12 fps turns frames 5 and 6 into 3 and 3). Those collisions are merged
/// rather than refused: the later pose wins, which is the pose that instant shows once the grid can
/// no longer hold both, and the merged track keeps strictly increasing frame numbers so
/// <see cref="ProjectValidator"/> still passes. Nothing is ever clamped silently except into ranges
/// the format itself imposes (a key can not sit on the final frame, a fade can not outlast its clip,
/// an effect cadence can not leave its documented window), and a request whose duration or media
/// speed the format cannot express is refused with the document untouched.
/// </para>
/// <para>
/// One <see cref="EditorDocument.PrepareAutomation"/> fork carries the whole rewrite, so a refusal
/// publishes nothing and a success is exactly one Undo. Values only a picture cares about — layer
/// transforms, opacities, blend modes, masks, effect parameters driven in seconds such as a camera
/// shake's frequency — are never touched, and neither are the baked pixels.
/// </para>
/// </summary>
public static class TimelineRetimeLibrary
{
    /// <summary>The slowest frame rate the project format can store.</summary>
    public const int MinFramesPerSecond = 1;

    /// <summary>The fastest frame rate the project format can store.</summary>
    public const int MaxFramesPerSecond = 120;

    /// <summary>The slowest accepted global speed: an eighth of real time.</summary>
    public const double MinSpeedMultiplier = 0.125;

    /// <summary>The fastest accepted global speed: eight times real time.</summary>
    public const double MaxSpeedMultiplier = 8.0;

    /// <summary>The slowest clip speed a <see cref="MediaClip"/> may hold, mirrored from the model.</summary>
    private const double MinMediaSpeed = 0.125;

    /// <summary>The fastest clip speed a <see cref="MediaClip"/> may hold, mirrored from the model.</summary>
    private const double MaxMediaSpeed = 8.0;

    /// <summary>Shortest cadence a stepped motion effect may hold, mirrored from the model.</summary>
    private const int MinCadenceStep = 1;

    /// <summary>Longest cadence a stepped motion effect may hold, mirrored from the model.</summary>
    private const int MaxCadenceStep = 12;

    /// <summary>Shortest trail history span, in timeline frames, the model accepts.</summary>
    private const double MinTrailFrames = 0.125;

    /// <summary>Longest trail history span, in timeline frames, the model accepts.</summary>
    private const double MaxTrailFrames = 240;

    private static readonly AnimationProperty[] AnimatedProperties = Enum.GetValues<AnimationProperty>();

    /// <summary>
    /// What a retime did, for a caller that has to report it without diffing the timeline itself.
    /// <see cref="Changed"/> is <see langword="false"/> for the no-op that asks for the rate or speed
    /// the document already has; that call succeeds and publishes no history step.
    /// </summary>
    public sealed record RetimeResult(
        int SourceFramesPerSecond,
        int TargetFramesPerSecond,
        int SourceDurationFrames,
        int TargetDurationFrames,
        int TrackCount,
        int KeyframeCount,
        bool Changed)
    {
        /// <summary>The wall-clock length the document had before the retime.</summary>
        public double SourceSeconds => SourceDurationFrames / (double)SourceFramesPerSecond;

        /// <summary>The wall-clock length the document has after it.</summary>
        public double TargetSeconds => TargetDurationFrames / (double)TargetFramesPerSecond;
    }

    /// <summary>
    /// Converts the document to <paramref name="targetFps"/> without changing what the animation
    /// does: the frame count and every authored frame number scale by
    /// <c>targetFps / currentFps</c>, so the duration in seconds and the pose on any instant stay
    /// exactly where they were. The whole rewrite is one Undo.
    /// </summary>
    /// <param name="document">The open document; nothing is published when the request is refused.</param>
    /// <param name="targetFps">The new rate, <see cref="MinFramesPerSecond"/>–<see cref="MaxFramesPerSecond"/>.</param>
    /// <returns>
    /// <see langword="true"/> when the document is now at <paramref name="targetFps"/> — including
    /// the no-op where it already was — and <see langword="false"/> when the rate is undefined, the
    /// document has no timeline, or the converted duration would not fit the timeline.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is null.</exception>
    public static bool ConvertFrameRate(EditorDocument document, int targetFps) =>
        ConvertFrameRateDetailed(document, targetFps) is not null;

    /// <summary>
    /// The reporting form of <see cref="ConvertFrameRate"/>: what the timeline was, what it is now
    /// and whether a history step was published, or null when the request was refused and the
    /// document was left untouched.
    /// </summary>
    public static RetimeResult? ConvertFrameRateDetailed(EditorDocument document, int targetFps)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (targetFps is < MinFramesPerSecond or > MaxFramesPerSecond) return null;
        if (document.Snapshot.Manifest.Timeline is not { } timeline) return null;
        int sourceFps = timeline.FramesPerSecond;
        if (sourceFps is < MinFramesPerSecond or > MaxFramesPerSecond) return null;
        // The rate grows or shrinks the grid, so the scale is the rate ratio: 30 → 60 doubles every
        // frame number and every clip, which is what keeps the shot the same length in seconds.
        return Retime(document, targetFps / (double)sourceFps, targetFps, mediaSpeedScale: 1.0,
            operation: "TimelineFrameRate");
    }

    /// <summary>
    /// Scales the document's playback speed while keeping its frame rate: 0.5 makes the timeline
    /// twice as long at the same rate (slow motion), 2 halves it (fast motion). Every authored frame
    /// number scales by <c>1 / speedMultiplier</c> and media clips play proportionally faster or
    /// slower, so the picture keeps its shape and only takes a different amount of time.
    /// </summary>
    /// <param name="document">The open document; nothing is published when the request is refused.</param>
    /// <param name="speedMultiplier">
    /// Playback speed relative to real time, <see cref="MinSpeedMultiplier"/>–<see cref="MaxSpeedMultiplier"/>.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the document now plays at that speed — including the no-op at
    /// exactly 1 — and <see langword="false"/> when the multiplier is not finite or out of range, the
    /// document has no timeline, or the rescaled duration or a clip speed would not fit the format.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is null.</exception>
    public static bool ScaleTimelineSpeed(EditorDocument document, double speedMultiplier) =>
        ScaleTimelineSpeedDetailed(document, speedMultiplier) is not null;

    /// <summary>
    /// The reporting form of <see cref="ScaleTimelineSpeed"/>, or null when the request was refused
    /// and the document was left untouched.
    /// </summary>
    public static RetimeResult? ScaleTimelineSpeedDetailed(EditorDocument document, double speedMultiplier)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!double.IsFinite(speedMultiplier) || speedMultiplier is < MinSpeedMultiplier or > MaxSpeedMultiplier) return null;
        if (document.Snapshot.Manifest.Timeline is not { } timeline) return null;
        int fps = timeline.FramesPerSecond;
        if (fps is < MinFramesPerSecond or > MaxFramesPerSecond) return null;
        // Twice as fast is half as many frames at the same rate, so the frame scale is the inverse of
        // the speed; the clips themselves are retimed through MediaClip.Speed, not through the rate.
        return Retime(document, 1.0 / speedMultiplier, fps, mediaSpeedScale: speedMultiplier, operation: "TimelineSpeed");
    }

    // ------------------------------------------------------------------ the one rewrite

    /// <summary>
    /// The shared body of both operations: plan the new grid from the document as it stands, refuse
    /// when the plan does not fit the format, and otherwise rewrite the forked timeline in place and
    /// commit it as one step.
    /// </summary>
    /// <param name="frameScale">
    /// Multiplier for every frame number in the timeline. Greater than one is a finer grid, less
    /// than one a coarser one.
    /// </param>
    /// <param name="targetFps">The rate the retimed timeline stores.</param>
    /// <param name="mediaSpeedScale">Multiplier for each <see cref="MediaClip.Speed"/>; 1 leaves clips alone.</param>
    /// <param name="operation">The history label Undo shows.</param>
    private static RetimeResult? Retime(EditorDocument document, double frameScale, int targetFps,
        double mediaSpeedScale, string operation)
    {
        if (!double.IsFinite(frameScale) || frameScale <= 0) return null;
        if (!double.IsFinite(mediaSpeedScale) || mediaSpeedScale <= 0) return null;
        if (targetFps is < MinFramesPerSecond or > MaxFramesPerSecond) return null;
        if (document.Snapshot.Manifest.Timeline is not { } before) return null;

        int sourceFps = before.FramesPerSecond;
        int sourceDuration = before.DurationFrames;
        long scaledDuration = ScaleFrame(sourceDuration, frameScale);
        if (scaledDuration is < 1 or > ProjectTimeline.MaxFrames) return null;
        // A clip speed the media model cannot hold is refused here rather than discovered by the
        // validator after the fork was built, so the refusal names the real reason.
        if (!MediaSpeedsFit(before, mediaSpeedScale)) return null;

        if (frameScale == 1.0 && targetFps == sourceFps)
        {
            int keys = before.Tracks.Sum(track => AnimatedProperties.Sum(property => track.Keys(property).Count));
            return new RetimeResult(sourceFps, targetFps, sourceDuration, sourceDuration,
                before.Tracks.Count, keys, Changed: false);
        }

        int targetDuration = (int)scaledDuration;
        Guid history = document.CurrentHistoryId;
        int trackCount = before.Tracks.Count, keyCount = 0;
        bool ok = true;
        try
        {
            var edit = document.PrepareAutomation(draft =>
            {
                if (draft.Snapshot.Manifest.Timeline is not { } timeline) { ok = false; return; }
                trackCount = timeline.Tracks.Count;
                keyCount = 0;
                foreach (var track in timeline.Tracks)
                    keyCount += RetimeTrack(track, frameScale, targetDuration, mediaSpeedScale);
                // The rate is written last: RetimeTrack already sized every clip against the grid the
                // timeline is about to have, so no intermediate state has to be valid on its own.
                timeline.DurationFrames = targetDuration;
                timeline.FramesPerSecond = targetFps;
            }, operation);
            if (!ok || !edit.Commit()) return null;
        }
        catch (Exception exception) when (IsRefusal(exception))
        {
            return null;
        }

        var after = document.Snapshot.Manifest.Timeline;
        return new RetimeResult(sourceFps, targetFps, sourceDuration, after?.DurationFrames ?? targetDuration,
            trackCount, keyCount, document.CurrentHistoryId != history);
    }

    /// <summary>
    /// Moves one track onto the new grid: its clip, its content offset, every key of every animated
    /// property, its media fades and clip speed, and the frame-valued parts of its motion effects.
    /// Returns the number of keys the track holds afterwards.
    /// </summary>
    private static int RetimeTrack(LayerAnimationTrack track, double frameScale, int duration, double mediaSpeedScale)
    {
        // Start-of-window clamps keep a degenerate clip representable: the format wants
        // 0 ≤ InFrame < OutFrame ≤ duration, so a one-frame window can never round itself shut.
        int inFrame = Clamp(ScaleFrame(track.InFrame, frameScale), 0, duration - 1L);
        int outFrame = Clamp(ScaleFrame(track.OutFrame, frameScale), inFrame + 1L, duration);
        // A clip with an offset stores its keys in the clip's own time, which runs as long as the
        // media does rather than as long as the timeline, so its keys stop at the format ceiling.
        int? contentOffset = track.ContentOffsetFrames is { } offset
            ? Clamp(ScaleFrame(offset, frameScale), 0, ProjectTimeline.MaxFrames)
            : null;
        int keyCeiling = contentOffset is null ? duration : ProjectTimeline.MaxFrames;

        int written = 0;
        foreach (var property in AnimatedProperties)
        {
            var keys = track.Keys(property);
            if (keys.Count == 0) continue;
            var remapped = new List<AnimationKeyframe>(keys.Count);
            foreach (var key in keys)
            {
                int frame = Clamp(ScaleFrame(key.Frame, frameScale), 0, keyCeiling - 1L);
                // Two source keys can land on one destination frame; the later pose wins, because it
                // is what that instant shows once the grid is too coarse to hold both. Keys arrive
                // sorted, so a collision is always with the previous entry.
                if (remapped.Count > 0 && remapped[^1].Frame == frame) remapped[^1] = key with { Frame = frame };
                else remapped.Add(key with { Frame = frame });
            }
            keys.Clear();
            keys.AddRange(remapped);
            written += remapped.Count;
        }

        track.InFrame = inFrame;
        track.OutFrame = outFrame;
        track.ContentOffsetFrames = contentOffset;

        if (track.Media is { } media)
        {
            int length = outFrame - inFrame;
            // The speed carries the retime of the picture inside the clip: the fades are measured in
            // timeline frames, so they scale with the grid, while the source time a clip consumes is
            // kept by dividing the speed by the same ratio.
            track.Media = media with
            {
                Speed = media.Speed * mediaSpeedScale,
                FadeInFrames = Clamp(ScaleFrame(media.FadeInFrames, frameScale), 0, length),
                FadeOutFrames = Clamp(ScaleFrame(media.FadeOutFrames, frameScale), 0, length),
            };
        }

        if (track.MotionEffects is { } effects) track.MotionEffects = RetimeMotionEffects(effects, frameScale);
        return written;
    }

    /// <summary>
    /// Rescales the motion effects' frame-valued settings so their look survives the grid change:
    /// a shake that held a pose for one frame at 30 fps holds it for two at 60, a trail keeps its
    /// span in seconds, and a shadow morph keeps its window on the same instants. Values are clamped
    /// into the model's own ranges, because a retime must never produce an invalid manifest.
    /// </summary>
    private static LayerMotionEffects RetimeMotionEffects(LayerMotionEffects effects, double frameScale) => new()
    {
        Shake = effects.Shake is { } shake
            ? shake with { FrameStep = Clamp(ScaleFrame(shake.FrameStep, frameScale), MinCadenceStep, MaxCadenceStep) }
            : null,
        Trail = effects.Trail is { } trail
            ? trail with { DurationFrames = Math.Clamp(trail.DurationFrames * frameScale, MinTrailFrames, MaxTrailFrames) }
            : null,
        Morph = effects.Morph is { } morph ? RetimeMorph(morph, frameScale) : null,
    };

    /// <summary>The morph window and its stepped cadence on the new grid, kept inside the model's ranges.</summary>
    private static LayerShadowMorphSettings RetimeMorph(LayerShadowMorphSettings morph, double frameScale)
    {
        int start = Clamp(ScaleFrame(morph.StartFrame, frameScale), 0, ProjectTimeline.MaxFrames - 1L);
        // EndFrame must stay after StartFrame: a two-frame window on a halved grid would otherwise
        // collapse onto one frame and fail validation.
        int end = Clamp(ScaleFrame(morph.EndFrame, frameScale), start + 1L, ProjectTimeline.MaxFrames);
        return morph with
        {
            StartFrame = start,
            EndFrame = end,
            HoldSteps = Clamp(ScaleFrame(morph.HoldSteps, frameScale), MinCadenceStep, MaxCadenceStep),
        };
    }

    /// <summary>
    /// Whether every media clip can still express the source it plays once its speed is scaled. The
    /// format caps <see cref="MediaClip.Speed"/> at an eighth through eight times, so a global speed
    /// change that would push a clip outside that range is refused rather than silently clipped.
    /// </summary>
    private static bool MediaSpeedsFit(ProjectTimeline timeline, double mediaSpeedScale)
    {
        foreach (var track in timeline.Tracks)
        {
            if (track.Media is not { } media) continue;
            double speed = media.Speed * mediaSpeedScale;
            if (!double.IsFinite(speed) || speed is < MinMediaSpeed or > MaxMediaSpeed) return false;
        }
        return true;
    }

    // ------------------------------------------------------------------ frame math

    /// <summary>
    /// One frame number on the new grid. Rounding is half away from zero, the same convention
    /// <see cref="EditorDocument.SetAnimationSettings"/> uses, so a rate change and a duration change
    /// land on the same frame when they describe the same time.
    /// </summary>
    private static long ScaleFrame(int frame, double scale) => (long)Math.Round(frame * scale, MidpointRounding.AwayFromZero);

    /// <summary>A scaled frame number confined to an inclusive range, saturating instead of throwing.</summary>
    private static int Clamp(long value, long minimum, long maximum) =>
        (int)Math.Clamp(value, minimum, Math.Max(minimum, maximum));

    /// <summary>The exceptions a refused retime is allowed to raise: a bad edit, not a broken document.</summary>
    private static bool IsRefusal(Exception exception) =>
        exception is ArgumentException or InvalidOperationException or ProjectFormatException;
}
