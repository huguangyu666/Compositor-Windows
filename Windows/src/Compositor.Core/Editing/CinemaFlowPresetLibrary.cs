namespace Compositor.Core;

/// <summary>
/// The v26 director façade: AE speed-graph camera moves and match-cuts composed from Compositor's
/// native tracks and adjustments.
/// <para>
/// Every method writes motion, never pixels. The five <see cref="ApplySpeedGraphFlow"/> modes sample
/// an exponential velocity curve at one key per frame, so the picture accelerates and lands with the
/// weight of a lens instead of drifting on a flat linear tween. <see cref="ApplyMatchCutZoom"/> and
/// <see cref="ApplyMatchCutWhipPan"/> carry the same velocity across a seam: the outgoing plate
/// accelerates into the cut, the incoming plate starts at the same magnification or frame edge and
/// decelerates out of it, and one short optical blur covers the hand-off. The remaining four methods
/// are the supporting grammar — a 2.5D parallax pass, a 2.39 scope finish, a tight crimson glint, and
/// a restrained beat-pulse chain — each one undo step and each refused rather than half-applied when
/// its inputs are outside the supported range.
/// </para>
/// <para>
/// The house rules are deliberate: an in-shot move always carries overscan so a corner never opens; a
/// zoom match keeps the outgoing and incoming magnification equal on the cut; a glint is a compact
/// Screen flare, never a frame wash; and a beat pump stays under a few percent so it is felt rather
/// than seen.
/// </para>
/// </summary>
public static class CinemaFlowPresetLibrary
{
    private const int FallbackFramesPerSecond = 30;
    private const int FallbackDurationFrames = 120;

    /// <summary>The exponential curve's aggression: k = 3.2 is the book's camera default.</summary>
    private const double EaseExponent = 3.2;

    /// <summary>The floor every moving plate gets, so a pan or yaw cannot expose a canvas corner.</summary>
    private const double MotionOverscan = 1.24;

    /// <summary>A whip plate is pushed a little further because its travel is the largest in the grammar.</summary>
    private const double WhipOverscan = 1.30;

    private const double MinIntensity = 0.2;
    private const double MaxIntensity = 2.0;

    /// <summary>Fixed grain seed: every render of the scope finish is byte-identical.</summary>
    private const uint ScopeGrainSeed = 0x0C69_2B01u;

    // ------------------------------------------------------------------ speed graph

    /// <summary>
    /// One in-shot camera move shaped by an exponential speed graph. Five modes share the same
    /// acceleration curve — slow at the head, steep at the landing — and differ only in what they
    /// move: scale for the zooms, lateral travel and yaw for the whips, a low-angle rise for the
    /// establishing drift.
    /// <para>
    /// The first key carries <see cref="MotionOverscan"/> (never less than the plate already had), so
    /// a rotated or panned frame keeps all four corners covered. When
    /// <paramref name="addTransitionBlur"/> is true, a five-frame <see cref="AdjustmentKind.RadialZoomBlur"/>
    /// is clipped over the landing for an optical, not digital, seam.
    /// </para>
    /// </summary>
    /// <param name="document">The open document; the whole move publishes one history step.</param>
    /// <param name="layerId">A plain pixel layer (not a group or an adjustment layer).</param>
    /// <param name="startFrame">First frame of the move; negative values clamp to 0.</param>
    /// <param name="endFrame">Exclusive end frame.</param>
    /// <param name="flowMode">zoom_in, zoom_out, whip_left, whip_right or dolly_rise.</param>
    /// <param name="intensity">Travel and magnification scale, 0.2–2.0; never the duration.</param>
    /// <param name="addTransitionBlur">Adds the five-frame optical zoom blur at the landing.</param>
    /// <returns>True when the move and its optional blur were committed as one history step.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is null.</exception>
    public static bool ApplySpeedGraphFlow(
        EditorDocument document,
        Guid layerId,
        int startFrame,
        int endFrame,
        string flowMode = "zoom_in",
        double intensity = 1.0,
        bool addTransitionBlur = true)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!TryMode(flowMode, out var mode)) return false;
        if (!double.IsFinite(intensity) || intensity is < MinIntensity or > MaxIntensity) return false;

        int start = Math.Max(0, startFrame);
        int end = Math.Max(start, endFrame);
        int span = end - start;
        if (span is < 4 or > 240 || end > ProjectTimeline.MaxFrames) return false;

        var layer = FindFlowLayer(document, layerId);
        if (layer is null || !CanMove(document, layerId)) return false;

        var timeline = document.Snapshot.Manifest.Timeline;
        int fps = timeline?.FramesPerSecond ?? FallbackFramesPerSecond;
        int duration = Math.Max(timeline?.DurationFrames ?? FallbackDurationFrames, end);
        double width = document.Snapshot.Manifest.Width;
        double height = document.Snapshot.Manifest.Height;

        bool ok = true;
        try
        {
            var edit = document.PrepareAutomation(draft =>
            {
                if (!draft.SetAnimationSettings(duration, fps, timeline?.Loop ?? true)
                    || !TryExtendClip(draft, layerId, start, end, duration))
                {
                    ok = false;
                    return;
                }

                var track = Track(draft, layerId);
                if (track is null) { ok = false; return; }

                int offset = Offset(track);
                int firstKey = start + offset, lastKey = end - 1 + offset;

                double baseScale = Math.Max(1, Math.Max(
                    AnimationEvaluator.Sample(track.ScaleX, firstKey, 1),
                    AnimationEvaluator.Sample(track.ScaleY, firstKey, 1)));
                baseScale = Math.Max(baseScale, MotionOverscan);
                double startX = AnimationEvaluator.Sample(track.PositionX, firstKey, layer.Transform.Center.X);
                double startY = AnimationEvaluator.Sample(track.PositionY, firstKey, layer.Transform.Center.Y);
                double startRotation = AnimationEvaluator.Sample(track.Rotation, firstKey, layer.Transform.Rotation);
                double startYaw = AnimationEvaluator.Sample(track.RotateY, firstKey, 0);
                double startPitch = AnimationEvaluator.Sample(track.RotateX, firstKey, 0);

                var properties = new List<AnimationProperty>(7)
                {
                    AnimationProperty.ScaleX, AnimationProperty.ScaleY, AnimationProperty.RotateY,
                };
                double endX = startX, endY = startY, endRotation = startRotation,
                    endYaw = startYaw, endPitch = startPitch, endScale = baseScale;

                switch (mode)
                {
                    case FlowMode.ZoomIn:
                        endScale = baseScale * (1 + 0.14 * intensity);
                        endYaw = startYaw + 2.5 * intensity;
                        break;
                    case FlowMode.ZoomOut:
                        endScale = baseScale;
                        baseScale *= 1 + 0.14 * intensity;
                        endYaw = startYaw;
                        break;
                    case FlowMode.WhipLeft:
                        endX = startX - width * 0.42 * intensity;
                        endRotation = startRotation - 3.0 * intensity;
                        endYaw = startYaw - 12.0 * intensity;
                        properties.Add(AnimationProperty.PositionX);
                        properties.Add(AnimationProperty.Rotation);
                        break;
                    case FlowMode.WhipRight:
                        endX = startX + width * 0.42 * intensity;
                        endRotation = startRotation + 3.0 * intensity;
                        endYaw = startYaw + 12.0 * intensity;
                        properties.Add(AnimationProperty.PositionX);
                        properties.Add(AnimationProperty.Rotation);
                        break;
                    case FlowMode.DollyRise:
                        endY = startY - height * 0.055 * intensity;
                        endScale = baseScale * 1.08;
                        endPitch = 0;
                        startPitch += 7.0;
                        endYaw = startYaw + 2.0 * intensity;
                        properties.Add(AnimationProperty.PositionY);
                        properties.Add(AnimationProperty.RotateX);
                        break;
                }

                if (Math.Abs(endScale) is < 0.001 or > 1000
                    || Math.Abs(endX) > 1_000_000 || Math.Abs(endY) > 1_000_000
                    || Math.Abs(endYaw) > 85 || Math.Abs(endPitch) > 85)
                {
                    ok = false;
                    return;
                }

                RemoveWindowKeys(track, firstKey, lastKey, properties);

                for (int frame = start; frame < end; frame++)
                {
                    double t = span <= 1 ? 1 : (frame - start) / (double)(span - 1);
                    double eased = EaseIn(t);

                    var values = new Dictionary<AnimationProperty, double>(properties.Count)
                    {
                        [AnimationProperty.ScaleX] = baseScale + (endScale - baseScale) * eased,
                        [AnimationProperty.ScaleY] = baseScale + (endScale - baseScale) * eased,
                        [AnimationProperty.RotateY] = startYaw + (endYaw - startYaw) * eased,
                    };
                    if (mode is FlowMode.WhipLeft or FlowMode.WhipRight)
                    {
                        values[AnimationProperty.PositionX] = startX + (endX - startX) * eased;
                        values[AnimationProperty.Rotation] = startRotation + (endRotation - startRotation) * eased;
                    }
                    else if (mode == FlowMode.DollyRise)
                    {
                        values[AnimationProperty.PositionY] = startY + (endY - startY) * eased;
                        values[AnimationProperty.RotateX] = startPitch + (endPitch - startPitch) * eased;
                    }

                    if (!draft.SetAnimationKeys(layerId, frame, values, "linear"))
                    {
                        ok = false;
                        return;
                    }
                }

                if (addTransitionBlur) AddOpticalLandingBlur(draft, start, end, intensity, width, height);

                draft.Snapshot.Manifest.ActiveLayerId = layerId;
            }, "SpeedGraphFlow");

            return ok && edit.Commit();
        }
        catch (Exception exception) when (IsRefusal(exception))
        {
            return false;
        }
    }

    // ------------------------------------------------------------------ match-cut zoom

    /// <summary>
    /// A zoom that survives the cut. The outgoing plate accelerates from its current magnification
    /// to the seam with an exponential ease-in; the incoming plate starts at that same seam
    /// magnification and decelerates to its own resting scale with the mirrored ease-out. The
    /// incoming shot's anchor is placed on the outgoing shot's centre, so the magnified point is the
    /// same canvas pixel on both sides of the cut, and a two-frame radial zoom blur covers the hand-off.
    /// </summary>
    /// <param name="document">The open document; the whole cut publishes one history step.</param>
    /// <param name="outgoingLayerId">The shot that ends on the cut.</param>
    /// <param name="incomingLayerId">The shot that begins on the cut.</param>
    /// <param name="cutFrame">First frame of the incoming shot; must be at least 1.</param>
    /// <param name="transitionHalfFrames">Frames on each side of the cut, 2–30.</param>
    /// <param name="zoomIn">True accelerates the magnification into the cut; false pulls it back.</param>
    /// <returns>True when the cut was written and committed as one history step.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is null.</exception>
    public static bool ApplyMatchCutZoom(
        EditorDocument document,
        Guid outgoingLayerId,
        Guid incomingLayerId,
        int cutFrame,
        int transitionHalfFrames = 8,
        bool zoomIn = true)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (outgoingLayerId == incomingLayerId) return false;
        if (cutFrame < 1 || cutFrame >= ProjectTimeline.MaxFrames - 2) return false;
        if (transitionHalfFrames is < 2 or > 30) return false;

        var outgoing = FindFlowLayer(document, outgoingLayerId);
        var incoming = FindFlowLayer(document, incomingLayerId);
        if (outgoing is null || incoming is null
            || !CanMove(document, outgoingLayerId) || !CanMove(document, incomingLayerId)) return false;

        int half = transitionHalfFrames;
        int outStart = Math.Max(0, cutFrame - half);
        int inEnd = Math.Min(ProjectTimeline.MaxFrames, cutFrame + half);
        if (outStart >= cutFrame || inEnd <= cutFrame) return false;

        var timeline = document.Snapshot.Manifest.Timeline;
        var outTrack = timeline?.Tracks.FirstOrDefault(track => track.LayerId == outgoingLayerId);
        var inTrack = timeline?.Tracks.FirstOrDefault(track => track.LayerId == incomingLayerId);
        int outIn = Math.Min(outTrack?.InFrame ?? 0, outStart);
        int inOut = Math.Max(inTrack?.OutFrame ?? 0, inEnd);
        if (outIn >= cutFrame) return false;
        int duration = Math.Max(timeline?.DurationFrames ?? FallbackDurationFrames,
            Math.Max(inOut, cutFrame + half + 1));
        if (duration > ProjectTimeline.MaxFrames || inOut > ProjectTimeline.MaxFrames) return false;

        int fps = timeline?.FramesPerSecond ?? FallbackFramesPerSecond;
        double width = document.Snapshot.Manifest.Width;
        double height = document.Snapshot.Manifest.Height;

        bool ok = true;
        try
        {
            var edit = document.PrepareAutomation(draft =>
            {
                if (!draft.SetAnimationSettings(duration, fps, timeline?.Loop ?? true)
                    || !draft.SetAnimationClip(outgoingLayerId, outIn, cutFrame)
                    || !draft.SetAnimationClip(incomingLayerId, cutFrame, inOut))
                {
                    ok = false;
                    return;
                }

                var aTrack = Track(draft, outgoingLayerId);
                var bTrack = Track(draft, incomingLayerId);
                if (aTrack is null || bTrack is null) { ok = false; return; }

                int outFirstFrame = Math.Max(outStart, outIn);
                int inLastFrame = Math.Min(inEnd, inOut) - 1;

                double outStartScale = Math.Max(1, AnimationEvaluator.Sample(aTrack.ScaleX, outFirstFrame, 1));
                double outEndScale = Math.Max(1, AnimationEvaluator.Sample(aTrack.ScaleX, cutFrame - 1, 1));
                double inStartScale = Math.Max(1, AnimationEvaluator.Sample(bTrack.ScaleX, cutFrame, 1));
                var outPose = PlacedAt(outgoing, aTrack, cutFrame - 1);
                var inPose = PlacedAt(incoming, bTrack, cutFrame);

                double high = Math.Max(outStartScale, inStartScale) * 1.18;
                double seam = zoomIn ? high : Math.Min(outEndScale, inStartScale);
                double outScaleFrom = zoomIn ? outStartScale : high;
                double inScaleTo = zoomIn ? inStartScale : high;

                RemoveWindowKeys(aTrack, outFirstFrame, cutFrame - 1,
                    AnimationProperty.ScaleX, AnimationProperty.ScaleY);
                RemoveWindowKeys(bTrack, cutFrame, inLastFrame,
                    AnimationProperty.PositionX, AnimationProperty.PositionY,
                    AnimationProperty.ScaleX, AnimationProperty.ScaleY);

                // Outgoing: accelerate into the seam.
                for (int frame = outFirstFrame; frame <= cutFrame - 1; frame++)
                {
                    double t = cutFrame - 1 <= outFirstFrame ? 1 : (frame - outFirstFrame) / (double)(cutFrame - 1 - outFirstFrame);
                    double scale = outScaleFrom + (seam - outScaleFrom) * EaseIn(t);
                    if (!draft.SetAnimationKeys(outgoingLayerId, frame, new Dictionary<AnimationProperty, double>
                    {
                        [AnimationProperty.ScaleX] = scale,
                        [AnimationProperty.ScaleY] = scale,
                    }, "linear"))
                    {
                        ok = false;
                        return;
                    }
                }

                // Incoming: leave the seam at the same speed and decelerate to its own framing.
                for (int frame = cutFrame; frame <= inLastFrame; frame++)
                {
                    double t = inLastFrame <= cutFrame ? 1 : (frame - cutFrame) / (double)(inLastFrame - cutFrame);
                    double eased = 1 - EaseIn(1 - t);
                    double scale = seam + (inScaleTo - seam) * eased;
                    double centerX = outPose.Center.X + (inPose.Center.X - outPose.Center.X) * eased;
                    double centerY = outPose.Center.Y + (inPose.Center.Y - outPose.Center.Y) * eased;

                    if (!draft.SetAnimationKeys(incomingLayerId, frame, new Dictionary<AnimationProperty, double>
                    {
                        [AnimationProperty.PositionX] = centerX,
                        [AnimationProperty.PositionY] = centerY,
                        [AnimationProperty.ScaleX] = scale,
                        [AnimationProperty.ScaleY] = scale,
                    }, "linear"))
                    {
                        ok = false;
                        return;
                    }
                }

                AddZoomSeamBlur(draft, cutFrame, duration, width, height);
                draft.Snapshot.Manifest.ActiveLayerId = incomingLayerId;
            }, "MatchCutZoom");

            return ok && edit.Commit();
        }
        catch (Exception exception) when (IsRefusal(exception))
        {
            return false;
        }
    }

    // ------------------------------------------------------------------ match-cut whip pan

    /// <summary>
    /// A horizontal whip-pan match cut. The outgoing plate accelerates off the side it is already
    /// travelling toward; the incoming plate enters from the opposite edge and decelerates onto its
    /// own centre. Both carry <see cref="WhipOverscan"/>, the last frames run <c>linear</c> because
    /// the picture is already off-screen, and one clipped motion blur covers the seam.
    /// </summary>
    /// <param name="document">The open document; the whole cut publishes one history step.</param>
    /// <param name="outgoingLayerId">The shot that exits on the cut.</param>
    /// <param name="incomingLayerId">The shot that enters on the cut.</param>
    /// <param name="cutFrame">First frame of the incoming shot; must be at least 1.</param>
    /// <param name="transitionHalfFrames">Frames on each side of the cut, 2–30.</param>
    /// <param name="moveLeft">True when the picture travels left, false for right.</param>
    /// <param name="blurPx">Seam streak length in pixels, clamped to 24–160.</param>
    /// <returns>True when the cut was written and committed as one history step.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is null.</exception>
    public static bool ApplyMatchCutWhipPan(
        EditorDocument document,
        Guid outgoingLayerId,
        Guid incomingLayerId,
        int cutFrame,
        int transitionHalfFrames = 7,
        bool moveLeft = true,
        double blurPx = 96)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (outgoingLayerId == incomingLayerId) return false;
        if (cutFrame < 1 || cutFrame >= ProjectTimeline.MaxFrames - 2) return false;
        if (transitionHalfFrames is < 2 or > 30) return false;
        if (!double.IsFinite(blurPx)) return false;

        var outgoing = FindFlowLayer(document, outgoingLayerId);
        var incoming = FindFlowLayer(document, incomingLayerId);
        if (outgoing is null || incoming is null
            || !CanMove(document, outgoingLayerId) || !CanMove(document, incomingLayerId)) return false;

        int half = transitionHalfFrames;
        var timeline = document.Snapshot.Manifest.Timeline;
        var outTrack = timeline?.Tracks.FirstOrDefault(track => track.LayerId == outgoingLayerId);
        var inTrack = timeline?.Tracks.FirstOrDefault(track => track.LayerId == incomingLayerId);
        int outIn = Math.Min(outTrack?.InFrame ?? 0, Math.Max(0, cutFrame - half));
        int inOut = Math.Max(inTrack?.OutFrame ?? 0, Math.Min(ProjectTimeline.MaxFrames, cutFrame + half));
        if (outIn >= cutFrame || inOut <= cutFrame) return false;
        int duration = Math.Max(timeline?.DurationFrames ?? FallbackDurationFrames,
            Math.Max(inOut, cutFrame + half + 1));
        if (duration > ProjectTimeline.MaxFrames || inOut > ProjectTimeline.MaxFrames) return false;

        int fps = timeline?.FramesPerSecond ?? FallbackFramesPerSecond;
        double width = document.Snapshot.Manifest.Width;
        int outFirst = Math.Max(outIn, cutFrame - half);

        bool ok = true;
        try
        {
            var edit = document.PrepareAutomation(draft =>
            {
                if (!draft.SetAnimationSettings(duration, fps, timeline?.Loop ?? true)
                    || !draft.SetAnimationClip(outgoingLayerId, outIn, cutFrame)
                    || !draft.SetAnimationClip(incomingLayerId, cutFrame, inOut))
                {
                    ok = false;
                    return;
                }

                var aTrack = Track(draft, outgoingLayerId);
                var bTrack = Track(draft, incomingLayerId);
                if (aTrack is null || bTrack is null) { ok = false; return; }

                int inLast = Math.Min(inOut, cutFrame + half) - 1;
                var outPose = PlacedAt(outgoing, aTrack, cutFrame - 1);
                var inPose = PlacedAt(incoming, bTrack, cutFrame);
                double outScale = Math.Max(WhipOverscan, AnimationEvaluator.Sample(aTrack.ScaleX, cutFrame - 1, 1));
                double inScale = Math.Max(WhipOverscan, AnimationEvaluator.Sample(bTrack.ScaleX, cutFrame, 1));

                double outHalf = outgoing.Transform.Size.Width / 2;
                double inHalf = incoming.Transform.Size.Width / 2;
                double exitX = moveLeft ? -outHalf - 24 : width + outHalf + 24;
                double entryX = moveLeft ? width + inHalf + 24 : -inHalf - 24;
                double outBeginX = AnimationEvaluator.Sample(aTrack.PositionX, outFirst, outPose.Center.X);
                double outBeginY = AnimationEvaluator.Sample(aTrack.PositionY, outFirst, outPose.Center.Y);
                double inLandX = inPose.Center.X;
                double inLandY = inPose.Center.Y;
                double inBeginX = AnimationEvaluator.Sample(bTrack.PositionX, cutFrame, inPose.Center.X);

                RemoveWindowKeys(aTrack, outFirst, cutFrame - 1,
                    AnimationProperty.PositionX, AnimationProperty.ScaleX, AnimationProperty.ScaleY);
                RemoveWindowKeys(bTrack, cutFrame, inLast,
                    AnimationProperty.PositionX, AnimationProperty.ScaleX, AnimationProperty.ScaleY);

                for (int frame = outFirst; frame <= cutFrame - 1; frame++)
                {
                    double t = cutFrame - 1 <= outFirst ? 1 : (frame - outFirst) / (double)(cutFrame - 1 - outFirst);
                    double eased = EaseIn(t);
                    if (!draft.SetAnimationKeys(outgoingLayerId, frame, new Dictionary<AnimationProperty, double>
                    {
                        [AnimationProperty.PositionX] = outBeginX + (exitX - outBeginX) * eased,
                        [AnimationProperty.PositionY] = outBeginY,
                        [AnimationProperty.ScaleX] = outScale,
                        [AnimationProperty.ScaleY] = outScale,
                    }, "linear"))
                    {
                        ok = false;
                        return;
                    }
                }

                for (int frame = cutFrame; frame <= inLast; frame++)
                {
                    double t = inLast <= cutFrame ? 1 : (frame - cutFrame) / (double)(inLast - cutFrame);
                    double eased = 1 - EaseIn(1 - t);
                    double startX = inBeginX + (entryX - inBeginX) * (1 - eased);
                    if (!draft.SetAnimationKeys(incomingLayerId, frame, new Dictionary<AnimationProperty, double>
                    {
                        [AnimationProperty.PositionX] = startX,
                        [AnimationProperty.PositionY] = inLandY,
                        [AnimationProperty.ScaleX] = inScale,
                        [AnimationProperty.ScaleY] = inScale,
                    }, "linear"))
                    {
                        ok = false;
                        return;
                    }
                }

                AddWhipSeamBlur(draft, cutFrame, duration, width, blurPx);
                draft.Snapshot.Manifest.ActiveLayerId = incomingLayerId;
            }, "MatchCutWhipPan");

            return ok && edit.Commit();
        }
        catch (Exception exception) when (IsRefusal(exception))
        {
            return false;
        }
    }

    // ------------------------------------------------------------------ parallax window pass

    /// <summary>
    /// A 2.5D parallax pass between a background plate and a foreground window plate. Both ease along
    /// the same exponential curve, but the foreground travels <paramref name="depthRatio"/> times as
    /// far and grows slightly more, so the nearer plane sweeps past the farther one instead of the
    /// pair sliding together.
    /// </summary>
    /// <param name="document">The open document; the pass publishes one history step.</param>
    /// <param name="backgroundLayerId">The far plate.</param>
    /// <param name="foregroundLayerId">The near plate or window frame.</param>
    /// <param name="startFrame">First frame of the pass.</param>
    /// <param name="endFrame">Exclusive end frame.</param>
    /// <param name="sweepPx">Foreground travel in document pixels, 24–2000.</param>
    /// <param name="depthRatio">Foreground-to-background travel ratio, 1.2–4.0.</param>
    /// <returns>True when the pass was written and committed as one history step.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is null.</exception>
    public static bool ApplyParallaxWindowPass(
        EditorDocument document,
        Guid backgroundLayerId,
        Guid foregroundLayerId,
        int startFrame,
        int endFrame,
        double sweepPx = 260,
        double depthRatio = 2.2)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (backgroundLayerId == foregroundLayerId) return false;
        if (!double.IsFinite(sweepPx) || sweepPx is < 24 or > 2000) return false;
        if (!double.IsFinite(depthRatio) || depthRatio is < 1.2 or > 4.0) return false;

        int start = Math.Max(0, startFrame);
        int end = Math.Max(start, endFrame);
        int span = end - start;
        if (span is < 4 or > 600 || end > ProjectTimeline.MaxFrames) return false;

        var background = FindFlowLayer(document, backgroundLayerId);
        var foreground = FindFlowLayer(document, foregroundLayerId);
        if (background is null || foreground is null
            || !CanMove(document, backgroundLayerId) || !CanMove(document, foregroundLayerId)) return false;

        var timeline = document.Snapshot.Manifest.Timeline;
        int fps = timeline?.FramesPerSecond ?? FallbackFramesPerSecond;
        int duration = Math.Max(timeline?.DurationFrames ?? FallbackDurationFrames, end);

        bool ok = true;
        try
        {
            var edit = document.PrepareAutomation(draft =>
            {
                if (!draft.SetAnimationSettings(duration, fps, timeline?.Loop ?? true)
                    || !TryExtendClip(draft, backgroundLayerId, start, end, duration)
                    || !TryExtendClip(draft, foregroundLayerId, start, end, duration))
                {
                    ok = false;
                    return;
                }

                var bgTrack = Track(draft, backgroundLayerId);
                var fgTrack = Track(draft, foregroundLayerId);
                if (bgTrack is null || fgTrack is null) { ok = false; return; }

                int bgOffset = Offset(bgTrack), fgOffset = Offset(fgTrack);
                int bgFirst = start + bgOffset, bgLast = end - 1 + bgOffset;
                int fgFirst = start + fgOffset, fgLast = end - 1 + fgOffset;

                double bgX = AnimationEvaluator.Sample(bgTrack.PositionX, bgFirst, background.Transform.Center.X);
                double fgX = AnimationEvaluator.Sample(fgTrack.PositionX, fgFirst, foreground.Transform.Center.X);
                double bgScale = Math.Max(1, AnimationEvaluator.Sample(bgTrack.ScaleX, bgFirst, 1));
                double fgScale = Math.Max(1, AnimationEvaluator.Sample(fgTrack.ScaleX, fgFirst, 1));

                RemoveWindowKeys(bgTrack, bgFirst, bgLast,
                    AnimationProperty.PositionX, AnimationProperty.ScaleX, AnimationProperty.ScaleY);
                RemoveWindowKeys(fgTrack, fgFirst, fgLast,
                    AnimationProperty.PositionX, AnimationProperty.ScaleX, AnimationProperty.ScaleY);

                double bgTravel = sweepPx / depthRatio;
                for (int frame = start; frame < end; frame++)
                {
                    double eased = EaseIn(span <= 1 ? 1 : (frame - start) / (double)(span - 1));
                    if (!draft.SetAnimationKeys(backgroundLayerId, frame, new Dictionary<AnimationProperty, double>
                    {
                        [AnimationProperty.PositionX] = bgX + bgTravel * eased,
                        [AnimationProperty.ScaleX] = bgScale * (1 + 0.03 * eased),
                        [AnimationProperty.ScaleY] = bgScale * (1 + 0.03 * eased),
                    }, "linear")
                        || !draft.SetAnimationKeys(foregroundLayerId, frame, new Dictionary<AnimationProperty, double>
                        {
                            [AnimationProperty.PositionX] = fgX + sweepPx * eased,
                            [AnimationProperty.ScaleX] = fgScale * (1 + 0.08 * eased),
                            [AnimationProperty.ScaleY] = fgScale * (1 + 0.08 * eased),
                        }, "linear"))
                    {
                        ok = false;
                        return;
                    }
                }

                draft.Snapshot.Manifest.ActiveLayerId = foregroundLayerId;
            }, "ParallaxWindowPass");

            return ok && edit.Commit();
        }
        catch (Exception exception) when (IsRefusal(exception))
        {
            return false;
        }
    }

    // ------------------------------------------------------------------ cinema scope finish

    /// <summary>
    /// The 2.39 delivery finish, published bottom to top as bloom, grain, then bars. That order keeps
    /// the highlights crisp after the grain (the bloom cannot smear it), lets the picture breathe
    /// under the grain, and leaves the bars dead black — a grained bar is the clearest sign of a fake
    /// letterbox. The bar plate is an ordinary editable layer so the finish can be undone or moved as
    /// one piece.
    /// </summary>
    /// <param name="document">The open document; the finish publishes one history step.</param>
    /// <param name="startFrame">First frame of the finish.</param>
    /// <param name="endFrame">Exclusive end frame; null uses the timeline's duration (or 120 frames).</param>
    /// <param name="letterboxPx">Top and bottom bar height in pixels.</param>
    /// <param name="grainAmount">Film grain amount, 0–50.</param>
    /// <param name="bloomStrength">Restrained highlight bloom strength, 0–2.</param>
    /// <returns>The created 2.39 bar layer, or null when the finish was refused.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is null.</exception>
    public static ProjectLayerRecord? ApplyCinemaScopeFinish(
        EditorDocument document,
        int startFrame = 0,
        int? endFrame = null,
        double letterboxPx = 68,
        double grainAmount = 14,
        double bloomStrength = 0.60)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!double.IsFinite(letterboxPx) || !double.IsFinite(grainAmount) || !double.IsFinite(bloomStrength)) return null;

        var manifest = document.Snapshot.Manifest;
        int start = Math.Max(0, startFrame);
        int end = endFrame ?? manifest.Timeline?.DurationFrames ?? FallbackDurationFrames;
        if (start >= end || end > ProjectTimeline.MaxFrames) return null;

        double width = manifest.Width, height = manifest.Height;
        int bar = (int)Math.Round(Math.Clamp(letterboxPx, 1, Math.Max(1, height / 2 - 1)));
        if (bar * 2 >= height) return null;

        var timeline = manifest.Timeline;
        int fps = timeline?.FramesPerSecond ?? FallbackFramesPerSecond;
        int duration = Math.Max(timeline?.DurationFrames ?? FallbackDurationFrames, end);

        Guid barsId = Guid.Empty;
        bool ok = true;
        try
        {
            var edit = document.PrepareAutomation(draft =>
            {
                if (!draft.SetAnimationSettings(duration, fps, timeline?.Loop ?? true))
                {
                    ok = false;
                    return;
                }

                draft.Snapshot.Manifest.ActiveLayerId = null;
                var bloom = draft.AddAdjustment(AdjustmentKind.Bloom);
                bloom.Name = "Scope Bloom";
                bloom.Adjustment!.BloomSettings = new BloomSettings
                {
                    Strength = Math.Clamp(bloomStrength, 0.05, 2.0),
                    Radius = 64,
                    Threshold = 0.82,
                };
                bloom.Adjustment.MarkModified();
                if (!draft.SetAnimationClip(bloom.Id, start, end)) { ok = false; return; }

                draft.Snapshot.Manifest.ActiveLayerId = null;
                var grain = draft.AddAdjustment(AdjustmentKind.Grain);
                grain.Name = "Scope Grain";
                grain.Adjustment!.GrainSettings = new GrainSettings
                {
                    Amount = Math.Clamp(grainAmount, 0, 50),
                    Size = 1.2,
                    Roughness = 45,
                    Seed = ScopeGrainSeed,
                };
                grain.Adjustment.MarkModified();
                if (!draft.SetAnimationClip(grain.Id, start, end)) { ok = false; return; }

                draft.Snapshot.Manifest.ActiveLayerId = null;
                using var import = draft.BeginFileImport();
                var bars = import.AddImage(ScopeBars((int)width, (int)height, bar), "Cinema Scope 2.39");
                barsId = bars.Id;
                if (!draft.SetAnimationClip(bars.Id, start, end)) { ok = false; return; }

                draft.Snapshot.Manifest.ActiveLayerId = bars.Id;
            }, "CinemaScopeFinish");

            if (!ok || !edit.Commit()) return null;
        }
        catch (Exception exception) when (IsRefusal(exception))
        {
            return null;
        }

        return document.Snapshot.Manifest.Layers.FirstOrDefault(layer => layer.Id == barsId);
    }

    // ------------------------------------------------------------------ crimson eye glint

    /// <summary>
    /// A compact crimson eye glint: a hot core with a narrow anamorphic streak, placed as an ordinary
    /// Screen-blended layer and clipped to a short attack/decay window. The flare is sized from
    /// <paramref name="radiusPx"/> and capped against the canvas, so it can never become the
    /// face-sized white wash the aesthetic charter forbids.
    /// </summary>
    /// <param name="document">The open document; the glint publishes one history step.</param>
    /// <param name="eyeX">Normalized eye X, 0–1.</param>
    /// <param name="eyeY">Normalized eye Y, 0–1.</param>
    /// <param name="peakFrame">Frame of maximum brightness.</param>
    /// <param name="halfSpanFrames">Frames on each side of the peak, 2–30.</param>
    /// <param name="radiusPx">Core radius in document pixels, 8–600.</param>
    /// <returns>The created glint layer, or null when the glint was refused.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is null.</exception>
    public static ProjectLayerRecord? ApplyCrimsonEyeGlint(
        EditorDocument document,
        double eyeX,
        double eyeY,
        int peakFrame = 15,
        int halfSpanFrames = 6,
        double radiusPx = 180)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!double.IsFinite(eyeX) || !double.IsFinite(eyeY)
            || eyeX is < 0 or > 1 || eyeY is < 0 or > 1) return null;
        if (peakFrame < 0 || peakFrame >= ProjectTimeline.MaxFrames) return null;
        if (halfSpanFrames is < 2 or > 30) return null;
        if (!double.IsFinite(radiusPx) || radiusPx is < 8 or > 600) return null;

        var manifest = document.Snapshot.Manifest;
        int start = Math.Max(0, peakFrame - halfSpanFrames);
        int end = Math.Min(ProjectTimeline.MaxFrames, peakFrame + halfSpanFrames);
        if (end - start < 3) return null;

        var timeline = manifest.Timeline;
        int fps = timeline?.FramesPerSecond ?? FallbackFramesPerSecond;
        int duration = Math.Max(timeline?.DurationFrames ?? FallbackDurationFrames, end + 1);

        double width = Math.Clamp(radiusPx * 5, 64, Math.Min(manifest.Width * 0.7, 1200));
        double height = Math.Max(24, width / 3.2);
        var center = new PointD(eyeX * manifest.Width, eyeY * manifest.Height);

        Guid glintId = Guid.Empty;
        bool ok = true;
        try
        {
            var edit = document.PrepareAutomation(draft =>
            {
                if (!draft.SetAnimationSettings(duration, fps, timeline?.Loop ?? true))
                {
                    ok = false;
                    return;
                }

                draft.Snapshot.Manifest.ActiveLayerId = null;
                using (var import = draft.BeginFileImport())
                {
                    var glint = import.AddImage(CrimsonGlint((int)Math.Ceiling(width), (int)Math.Ceiling(height)),
                        "Crimson Eye Glint", new LayerTransform
                        {
                            Origin = new PointD(center.X - width / 2, center.Y - height / 2),
                            Size = new SizeD(width, height),
                        });
                    glintId = glint.Id;
                }

                if (!draft.SetBlendMode(glintId, LayerBlendMode.Screen)
                    || !draft.SetAnimationClip(glintId, start, end))
                {
                    ok = false;
                    return;
                }

                var keys = new (int Frame, double Value, string Interpolation)[]
                {
                    (start, 0.0, "linear"),
                    (peakFrame, 1.0, "linear"),
                    (Math.Min(end - 1, peakFrame + Math.Max(1, halfSpanFrames / 2)), 0.85, "smooth"),
                    (end - 1, 0.0, "smooth"),
                };
                foreach (var (frame, value, interpolation) in keys)
                {
                    if (!draft.SetAnimationKeys(glintId, frame,
                        new Dictionary<AnimationProperty, double> { [AnimationProperty.Opacity] = value }, interpolation))
                    {
                        ok = false;
                        return;
                    }
                }

                draft.Snapshot.Manifest.ActiveLayerId = glintId;
            }, "CrimsonEyeGlint");

            if (!ok || !edit.Commit()) return null;
        }
        catch (Exception exception) when (IsRefusal(exception))
        {
            return null;
        }

        return document.Snapshot.Manifest.Layers.FirstOrDefault(layer => layer.Id == glintId);
    }

    // ------------------------------------------------------------------ beat pulse chain

    /// <summary>
    /// A chain of restrained beat pumps. Each beat snaps up on the beat with a <c>linear</c> attack,
    /// then settles four frames later on a <c>smooth</c> key — never a bounce. Consecutive beats closer
    /// than six frames are skipped so two pumps cannot merge into one wobble, and the Dutch tilt
    /// alternates sign from beat to beat so the frame does not strobe.
    /// </summary>
    /// <param name="document">The open document; the whole chain publishes one history step.</param>
    /// <param name="layerId">The hero plate whose scale and rotation the chain owns.</param>
    /// <param name="beatFrames">Beat frames from the audio detector, in any order.</param>
    /// <param name="pumpScale">Peak scale of an ordinary beat, 1.0–1.5 (1.02–1.05 is the AMV range).</param>
    /// <param name="tiltDeg">Peak Dutch tilt in degrees, 0–10, alternating sign.</param>
    /// <returns>True when at least one pump was written and committed in one history step.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> or <paramref name="beatFrames"/> is null.</exception>
    public static bool ApplyBeatPulseChain(
        EditorDocument document,
        Guid layerId,
        IReadOnlyList<int> beatFrames,
        double pumpScale = 1.12,
        double tiltDeg = 2.5)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(beatFrames);
        if (!double.IsFinite(pumpScale) || pumpScale is < 1.0 or > 1.5) return false;
        if (!double.IsFinite(tiltDeg) || tiltDeg is < 0 or > 10) return false;

        var layer = FindFlowLayer(document, layerId);
        if (layer is null || !CanMove(document, layerId)) return false;

        const int settle = 4;
        const int minGap = 6;
        var beats = new List<int>();
        foreach (int frame in beatFrames)
        {
            if (frame < 0 || frame >= ProjectTimeline.MaxFrames) continue;
            if (beats.Count > 0 && frame - beats[^1] < minGap) continue;
            beats.Add(frame);
        }
        if (beats.Count == 0) return false;

        var timeline = document.Snapshot.Manifest.Timeline;
        int fps = timeline?.FramesPerSecond ?? FallbackFramesPerSecond;
        int lastKey = beats[^1] + settle;
        int duration = Math.Max(timeline?.DurationFrames ?? FallbackDurationFrames, lastKey + 2);
        if ((long)beats[^1] + settle + 1 > ProjectTimeline.MaxFrames) return false;

        bool ok = true;
        try
        {
            var edit = document.PrepareAutomation(draft =>
            {
                if (!draft.SetAnimationSettings(duration, fps, timeline?.Loop ?? true)
                    || !TryExtendClip(draft, layerId, Math.Max(0, beats[0] - 1), lastKey + 1, duration))
                {
                    ok = false;
                    return;
                }

                var track = Track(draft, layerId);
                if (track is null) { ok = false; return; }

                int offset = Offset(track);
                double sign = 1;
                foreach (int beat in beats)
                {
                    int attack = beat - 1;
                    int release = beat + settle;
                    if (attack < 0) attack = beat;
                    int keyAttack = attack + offset, keyBeat = beat + offset, keyRelease = release + offset;

                    double baseScale = AnimationEvaluator.Sample(track.ScaleX, keyAttack, 1);
                    double baseRotation = AnimationEvaluator.Sample(track.Rotation, keyAttack, layer.Transform.Rotation);
                    var properties = tiltDeg > 0
                        ? new[] { AnimationProperty.ScaleX, AnimationProperty.ScaleY, AnimationProperty.Rotation }
                        : new[] { AnimationProperty.ScaleX, AnimationProperty.ScaleY };
                    RemoveWindowKeys(track, keyAttack, keyRelease, properties);

                    if (!draft.SetAnimationKeys(layerId, attack, new Dictionary<AnimationProperty, double>
                    {
                        [AnimationProperty.ScaleX] = baseScale,
                        [AnimationProperty.ScaleY] = baseScale,
                    }, "linear")
                        || !draft.SetAnimationKeys(layerId, beat, new Dictionary<AnimationProperty, double>
                        {
                            [AnimationProperty.ScaleX] = baseScale * pumpScale,
                            [AnimationProperty.ScaleY] = baseScale * pumpScale,
                        }, "smooth")
                        || !draft.SetAnimationKeys(layerId, release, new Dictionary<AnimationProperty, double>
                        {
                            [AnimationProperty.ScaleX] = baseScale,
                            [AnimationProperty.ScaleY] = baseScale,
                        }, "smooth"))
                    {
                        ok = false;
                        return;
                    }

                    if (tiltDeg <= 0) continue;
                    if (!draft.SetAnimationKeys(layerId, beat, new Dictionary<AnimationProperty, double>
                    {
                        [AnimationProperty.Rotation] = baseRotation + tiltDeg * sign,
                    }, "linear")
                        || !draft.SetAnimationKeys(layerId, Math.Min(release, beat + 2),
                            new Dictionary<AnimationProperty, double>
                            {
                                [AnimationProperty.Rotation] = baseRotation + tiltDeg * sign,
                            }, "smooth")
                        || !draft.SetAnimationKeys(layerId, release, new Dictionary<AnimationProperty, double>
                        {
                            [AnimationProperty.Rotation] = baseRotation,
                        }, "smooth"))
                    {
                        ok = false;
                        return;
                    }
                    sign = -sign;
                }

                draft.Snapshot.Manifest.ActiveLayerId = layerId;
            }, "BeatPulseChain");

            return ok && edit.Commit();
        }
        catch (Exception exception) when (IsRefusal(exception))
        {
            return false;
        }
    }

    // ------------------------------------------------------------------ shared plumbing

    private enum FlowMode { ZoomIn, ZoomOut, WhipLeft, WhipRight, DollyRise }

    private static bool TryMode(string? text, out FlowMode mode)
    {
        mode = FlowMode.ZoomIn;
        if (string.IsNullOrWhiteSpace(text)) return false;
        switch (text.Trim().ToLowerInvariant())
        {
            case "zoom_in": mode = FlowMode.ZoomIn; return true;
            case "zoom_out": mode = FlowMode.ZoomOut; return true;
            case "whip_left": mode = FlowMode.WhipLeft; return true;
            case "whip_right": mode = FlowMode.WhipRight; return true;
            case "dolly_rise": mode = FlowMode.DollyRise; return true;
            default: return false;
        }
    }

    /// <summary>The unit exponential ease-in: quiet at the head, steep at the landing.</summary>
    private static double EaseIn(double t)
    {
        double clamped = Math.Clamp(t, 0, 1);
        return (Math.Exp(EaseExponent * clamped) - 1) / (Math.Exp(EaseExponent) - 1);
    }

    private static bool CanMove(EditorDocument document, Guid layerId) =>
        document.CanEditLayer(layerId, LayerLocks.Position) && document.CanEditLayer(layerId, LayerLocks.None);

    /// <summary>A plain pixel layer: no group, no adjustment, real pixels, valid bounds.</summary>
    private static ProjectLayerRecord? FindFlowLayer(EditorDocument document, Guid layerId)
    {
        if (layerId == Guid.Empty) return null;
        return document.Snapshot.Manifest.Layers.FirstOrDefault(layer => layer.Id == layerId
            && !layer.IsGroupOrFalse && layer.Adjustment is null && layer.ImageFile is not null
            && layer.Transform.IsValid);
    }

    private static LayerAnimationTrack? Track(EditorDocument draft, Guid layerId) =>
        draft.Snapshot.Manifest.Timeline?.Tracks.FirstOrDefault(track => track.LayerId == layerId);

    private static int Offset(LayerAnimationTrack track) =>
        track.ContentOffsetFrames is { } content ? content - track.InFrame : 0;

    /// <summary>Grows a clip so a window is visible; a layer with no track was visible from frame 0.</summary>
    private static bool TryExtendClip(EditorDocument draft, Guid layerId, int startFrame, int endExclusive, int duration)
    {
        var timeline = draft.Snapshot.Manifest.Timeline;
        if (timeline is null) return false;
        var track = timeline.Tracks.FirstOrDefault(candidate => candidate.LayerId == layerId);
        int clipIn = Math.Min(track?.InFrame ?? 0, startFrame);
        int clipOut = Math.Max(track?.OutFrame ?? endExclusive, endExclusive);
        if (clipIn < 0 || clipOut > duration || clipOut <= clipIn) return false;
        if (track is not null && track.InFrame == clipIn && track.OutFrame == clipOut) return true;
        return draft.SetAnimationClip(layerId, clipIn, clipOut);
    }

    private static void RemoveWindowKeys(LayerAnimationTrack track, int firstFrame, int lastFrame,
        params IEnumerable<AnimationProperty> properties)
    {
        foreach (var property in properties)
            track.Keys(property).RemoveAll(key => key.Frame >= firstFrame && key.Frame <= lastFrame);
    }

    /// <summary>A layer's placement at a document frame, including authored keys and content offset.</summary>
    private static LayerTransform PlacedAt(ProjectLayerRecord layer, LayerAnimationTrack? track, int frame)
    {
        var basis = layer.Transform;
        if (track is null) return basis;
        int keyFrame = track.ContentOffsetFrames is { } offset ? frame - track.InFrame + offset : frame;
        double scaleX = AnimationEvaluator.Sample(track.ScaleX, keyFrame, 1);
        double scaleY = AnimationEvaluator.Sample(track.ScaleY, keyFrame, 1);
        double width = Math.Clamp(basis.Size.Width * scaleX, 1, 300_000);
        double height = Math.Clamp(basis.Size.Height * scaleY, 1, 300_000);
        double centerX = AnimationEvaluator.Sample(track.PositionX, keyFrame, basis.Center.X);
        double centerY = AnimationEvaluator.Sample(track.PositionY, keyFrame, basis.Center.Y);
        double rotation = AnimationEvaluator.Sample(track.Rotation, keyFrame, basis.Rotation);
        return new LayerTransform
        {
            Origin = new PointD(centerX - width / 2, centerY - height / 2),
            Size = new SizeD(width, height),
            Rotation = rotation,
            FlipX = basis.FlipX,
            FlipY = basis.FlipY,
            Sampling = basis.Sampling,
        };
    }

    private static void AddOpticalLandingBlur(EditorDocument draft, int start, int end, double intensity,
        double width, double height)
    {
        if (end - start < 6) return;

        var manifest = draft.Snapshot.Manifest;
        manifest.ActiveLayerId = null;
        var blur = draft.AddAdjustment(AdjustmentKind.RadialZoomBlur);
        blur.Name = "Optical Landing Blur";
        blur.Adjustment!.RadialZoomBlurSettings = new RadialZoomBlurSettings
        {
            Strength = Math.Clamp(22 * intensity, 6, 35),
            CenterX = 0.5,
            CenterY = 0.5,
            InnerRadius = 0.18,
            ChromaticShift = 0.12,
            Samples = 12,
        };
        blur.Adjustment.MarkModified();

        int clipIn = end - 5;
        Require(draft.SetAnimationClip(blur.Id, clipIn, end));
        Require(draft.SetAnimationKeys(blur.Id, clipIn,
            new Dictionary<AnimationProperty, double> { [AnimationProperty.EffectAmount] = 0 }, "linear"));
        Require(draft.SetAnimationKeys(blur.Id, clipIn + 2,
            new Dictionary<AnimationProperty, double> { [AnimationProperty.EffectAmount] = blur.Adjustment.EffectAmount }, "linear"));
        Require(draft.SetAnimationKeys(blur.Id, end - 1,
            new Dictionary<AnimationProperty, double> { [AnimationProperty.EffectAmount] = 0 }, "linear"));

        // A zoom blur is a complete-frame effect; keep the moved plate selected afterwards.
    }

    private static void AddZoomSeamBlur(EditorDocument draft, int cutFrame, int duration, double width, double height)
    {
        int clipIn = Math.Max(0, cutFrame - 2);
        int clipOut = Math.Min(duration, cutFrame + 2);
        if (clipOut <= clipIn) return;

        var manifest = draft.Snapshot.Manifest;
        manifest.ActiveLayerId = null;
        var blur = draft.AddAdjustment(AdjustmentKind.RadialZoomBlur);
        blur.Name = "Match Cut Zoom Blur";
        blur.Adjustment!.RadialZoomBlurSettings = new RadialZoomBlurSettings
        {
            Strength = 24,
            CenterX = 0.5,
            CenterY = 0.5,
            InnerRadius = 0.16,
            ChromaticShift = 0.15,
            Samples = 14,
        };
        blur.Adjustment.MarkModified();
        Require(draft.SetAnimationClip(blur.Id, clipIn, clipOut));
        Require(draft.SetAnimationKeys(blur.Id, clipIn,
            new Dictionary<AnimationProperty, double> { [AnimationProperty.EffectAmount] = 0 }, "smooth"));
        Require(draft.SetAnimationKeys(blur.Id, Math.Min(cutFrame, clipOut - 1),
            new Dictionary<AnimationProperty, double> { [AnimationProperty.EffectAmount] = 24 }, "smooth"));
        Require(draft.SetAnimationKeys(blur.Id, clipOut - 1,
            new Dictionary<AnimationProperty, double> { [AnimationProperty.EffectAmount] = 0 }, "smooth"));
    }

    private static void AddWhipSeamBlur(EditorDocument draft, int cutFrame, int duration, double width, double blurPx)
    {
        int clipIn = Math.Max(0, cutFrame - 1);
        int clipOut = Math.Min(duration, cutFrame + 2);
        if (clipOut <= clipIn) return;

        var manifest = draft.Snapshot.Manifest;
        manifest.ActiveLayerId = null;
        var blur = draft.AddAdjustment(AdjustmentKind.MotionBlur);
        blur.Name = "Whip Pan Blur";
        blur.Adjustment!.MotionAngle = 0;
        blur.Adjustment.MotionDistance = Math.Clamp(blurPx, 24, Math.Min(160, width));
        blur.Adjustment.MarkModified();
        Require(draft.SetAnimationClip(blur.Id, clipIn, clipOut));
    }

    /// <summary>Two opaque black bands around a fully transparent active area.</summary>
    private static Surface ScopeBars(int width, int height, int bar)
    {
        var image = new Surface(width, height);
        for (int y = 0; y < height; y++)
        {
            if (y >= bar && y < height - bar) continue;
            int row = y * image.Stride;
            for (int x = 0; x < width; x++)
            {
                int p = row + x * 4;
                image.Pixels[p] = 0;
                image.Pixels[p + 1] = 0;
                image.Pixels[p + 2] = 0;
                image.Pixels[p + 3] = 255;
            }
        }
        return image;
    }

    /// <summary>
    /// A compact anamorphic flare: hot white-crimson core, short halo, and a thin horizontal streak.
    /// The alpha falls to zero well before the texture edge, so the layer's rectangle never shows.
    /// </summary>
    private static Surface CrimsonGlint(int width, int height)
    {
        var image = new Surface(width, height);
        double cx = width / 2.0, cy = height / 2.0;
        double coreX = width * 0.045, coreY = height * 0.10;
        double haloX = width * 0.17, haloY = height * 0.26;
        double streakX = width * 0.44, streakY = Math.Max(1.2, height * 0.018);

        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                double dx = x + 0.5 - cx, dy = y + 0.5 - cy;
                double core = Math.Exp(-(dx * dx) / (2 * coreX * coreX) - (dy * dy) / (2 * coreY * coreY));
                double halo = 0.55 * Math.Exp(-(dx * dx) / (2 * haloX * haloX) - (dy * dy) / (2 * haloY * haloY));
                double streak = 0.80 * Math.Exp(-(dx * dx) / (2 * streakX * streakX) - (dy * dy) / (2 * streakY * streakY));
                double alpha = 1 - (1 - core) * (1 - halo) * (1 - streak);
                double warm = Math.Max(0, alpha - core);
                int p = y * image.Stride + x * 4;
                image.Pixels[p] = ToByte(core * 1.0 + warm * 0.98);
                image.Pixels[p + 1] = ToByte(core * 1.0 + warm * 0.05);
                image.Pixels[p + 2] = ToByte(core * 1.0 + warm * 0.12);
                image.Pixels[p + 3] = ToByte(alpha);
            }
        }
        return image;
    }

    private static byte ToByte(double value) => (byte)Math.Round(Math.Clamp(value, 0, 1) * 255);

    private static bool IsRefusal(Exception exception) =>
        exception is InvalidOperationException or ArgumentException or ProjectFormatException;

    private static void Require(bool applied)
    {
        if (!applied) throw new InvalidOperationException("The cinema flow preset could not write its animation.");
    }
}
