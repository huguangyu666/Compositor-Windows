namespace Compositor.Core;

/// <summary>
/// The four cuts an editor reaches for between two shots, composed from Compositor's own clips and
/// opacity/transform keys, so they play natively in the app and stay editable afterwards:
/// <list type="number">
///   <item><see cref="ApplyDipToColorTransition"/>: the outgoing shot dips through a flat color and the
///   incoming shot arrives as that color drains away — the black or white flash that never reads as a
///   mistake because the swap happens under an opaque frame.</item>
///   <item><see cref="ApplyWhipPushTransition"/>: a rigid whip in one of four directions. The outgoing
///   plate is pushed out by the incoming one and the pair travels as a single block at one shared
///   progress, so no gap can open between them however long the window is.</item>
///   <item><see cref="ApplyZoomPunchTransition"/>: both plates punch through the same magnification and
///   swap exactly on that frame, so the cut hides inside one continuous zoom instead of between two
///   separate moves.</item>
///   <item><see cref="ApplyCrossDissolveTransition"/>: a fast dissolve that breathes outward while the
///   two shots mix, which is what makes a short blend read like an iris opening rather than a ghost.</item>
/// </list>
/// <para>
/// The house rules are the same for all four. Every call is exactly one history step, so one Undo puts
/// both shots, their clips and their keys back. The transition owns <c>[transitionStartFrame,
/// transitionStartFrame + durationFrames)</c> and nothing outside it: clips are only ever widened to
/// cover that window, each shot's first key is written on the window's first frame and its last on the
/// window's last frame, so the frames on either side of the window sample exactly the values they had
/// inside the clip. Arguments that cannot be honored — an unknown, grouped, adjustment-backed, media
/// or locked layer, the same layer twice, a window that leaves the timeline, a duration outside
/// 3–240 frames, a non-finite or out-of-range scale, an invalid color or direction — are refused with
/// <see langword="false"/> before anything is touched, so a rejected call leaves the document byte for
/// byte as it was.
/// </para>
/// </summary>
public static class TransitionPackLibrary
{
    /// <summary>Shortest window a transition is keyed over and still reads as a transition.</summary>
    public const int MinDurationFrames = 3;

    /// <summary>Longest window, so a careless duration cannot flood the timeline with keys.</summary>
    public const int MaxDurationFrames = 240;

    /// <summary>The library's own default span per transition, for a client that omits the duration.</summary>
    public const int DefaultDipToColorFrames = 16;
    public const int DefaultWhipPushFrames = 14;
    public const int DefaultZoomPunchFrames = 14;
    public const int DefaultCrossDissolveFrames = 18;

    /// <summary>A punch below this barely reads; above the ceiling the plates dissolve into mush.</summary>
    public const double MinPeakScale = 1.05;
    public const double MaxPeakScale = 4.0;

    /// <summary>The whip directions the library accepts, in the order the schema lists them.</summary>
    public static readonly string[] Directions = ["left", "right", "up", "down"];

    /// <summary>The color a dip falls through when the caller names none: an opaque black card.</summary>
    public static readonly ColorRgba DefaultDipColor = new(0, 0, 0);

    /// <summary>How far the two plates breathe outward across a cross dissolve.</summary>
    private const double DissolveDrift = 0.06;

    private const int FallbackFramesPerSecond = 30;
    private const int FallbackDurationFrames = 120;

    /// <summary>Motion blur and zoom blur join the timeline at the motion blur format version.</summary>
    private const int MotionBlurVersion = 9;

    // ------------------------------------------------------------------ dip to color

    /// <summary>
    /// Dip to color. A full-canvas card of <paramref name="dipColor"/> — black when none is named —
    /// rises over the first half of the window, sits opaque on the halfway frame, and drains away over
    /// the second half, while the outgoing shot fades down into it and the incoming shot is waiting
    /// behind it. Because the card is opaque exactly where the two shots swap, the cut itself is never
    /// on screen, which is why this reads as a deliberate flash rather than a dropout. The incoming shot
    /// is held at zero opacity until the card covers the frame, so the two shots never double-expose
    /// ahead of the dip even when their clips overlap there.
    /// </summary>
    /// <param name="doc">The open document; the whole dip publishes one history step.</param>
    /// <param name="outgoingLayerId">The shot that leaves on the dip. A drawable, unlocked raster layer.</param>
    /// <param name="incomingLayerId">The shot that arrives out of the dip; must differ from the outgoing one.</param>
    /// <param name="transitionStartFrame">First frame the dip is visible on; must be 0 or later and leave
    /// room for the whole window inside <see cref="ProjectTimeline.MaxFrames"/>.</param>
    /// <param name="durationFrames">Length of the window in frames, 3–240. The dip covers frame
    /// <c>transitionStartFrame + durationFrames / 2</c>.</param>
    /// <param name="dipColor">Straight sRGB color to dip through, every channel from 0 to 1.
    /// <see langword="null"/> dips through black; an invalid color refuses the call.</param>
    /// <returns><see langword="true"/> when one history step was published; <see langword="false"/> when
    /// an argument, a layer or the document pixel budget refuses it, in which case nothing changed.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is null.</exception>
    public static bool ApplyDipToColorTransition(EditorDocument doc, Guid outgoingLayerId, Guid incomingLayerId,
        int transitionStartFrame, int durationFrames = DefaultDipToColorFrames, ColorRgba? dipColor = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        var color = dipColor ?? DefaultDipColor;
        if (!color.IsValid) return false;
        if (!TryPlanWindow(doc, transitionStartFrame, durationFrames, out var span)) return false;
        if (!TryResolveShots(doc, outgoingLayerId, incomingLayerId, out var outgoing, out var incoming)) return false;
        // The card is the only surface this transition adds; refuse before allocating it.
        if (!FitsBudget(doc, 1)) return false;

        int width = doc.Snapshot.Manifest.Width, height = doc.Snapshot.Manifest.Height;
        double outgoingOpacity = outgoing.OpacityOrOne, incomingOpacity = incoming.OpacityOrOne;
        bool ok = true;
        try
        {
            var edit = doc.PrepareAutomation(draft =>
            {
                if (!Stage(draft, outgoing.Id, incoming.Id, span)) { ok = false; return; }

                // The outgoing shot dips down into the color and stays down: the dip is its last frame.
                if (!KeyEveryFrame(draft, outgoing.Id, span, frame => Key(AnimationProperty.Opacity,
                        outgoingOpacity * (1 - Ramp(span.First, span.Peak, frame))))) { ok = false; return; }

                // The incoming shot holds zero until the card covers the frame, then holds the picture.
                if (!KeyEveryFrame(draft, incoming.Id, span, frame => Key(AnimationProperty.Opacity,
                        frame < span.Peak ? 0 : incomingOpacity))) { ok = false; return; }

                // The card sits directly above the upper of the two shots, so a title or HUD above both
                // keeps playing over the dip instead of being buried by it.
                var card = AddDipCard(draft, outgoing.Id, incoming.Id, color, width, height);
                if (!draft.SetAnimationClip(card.Id, span.First, span.End)) { ok = false; return; }
                if (!KeyEveryFrame(draft, card.Id, span, frame => Key(AnimationProperty.Opacity, frame <= span.Peak
                        ? Ramp(span.First, span.Peak, frame)
                        : 1 - Ramp(span.Peak, span.Last, frame)))) { ok = false; return; }

                draft.Snapshot.Manifest.ActiveLayerId = incoming.Id;
            }, "SceneDipToColor");
            return ok && edit.Commit();
        }
        catch (Exception exception) when (IsRefusal(exception))
        {
            return false;
        }
    }

    // ------------------------------------------------------------------ whip push

    /// <summary>
    /// Whip push. The outgoing plate is pushed off frame in <paramref name="direction"/> while the
    /// incoming plate — parked just beyond the opposite edge — rides in on the same progress and lands
    /// exactly as the outgoing one clears. Both travel the same distance and share one smooth curve, so
    /// the pair behaves like a single sliding block: the boundary between the two shots crosses the
    /// frame's center on the halfway frame, and no background ever shows between them. A three-frame
    /// motion blur is clipped over that seam to sell the speed.
    /// </summary>
    /// <param name="doc">The open document; the whole whip publishes one history step.</param>
    /// <param name="outgoingLayerId">The shot that exits the frame.</param>
    /// <param name="incomingLayerId">The shot that rides in; must differ from the outgoing one.</param>
    /// <param name="transitionStartFrame">First frame of the whip; must be 0 or later.</param>
    /// <param name="durationFrames">Length of the window in frames, 3–240.</param>
    /// <param name="direction"><c>left</c>, <c>right</c>, <c>up</c> or <c>down</c>: the way the picture
    /// travels. Matching is case-insensitive; any other word refuses the call.</param>
    /// <returns><see langword="true"/> when one history step was published; <see langword="false"/> when
    /// an argument or a layer refuses it, in which case nothing changed.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is null.</exception>
    public static bool ApplyWhipPushTransition(EditorDocument doc, Guid outgoingLayerId, Guid incomingLayerId,
        int transitionStartFrame, int durationFrames = DefaultWhipPushFrames, string direction = "left")
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!TryDirection(direction, out bool horizontal, out double sign)) return false;
        if (!TryPlanWindow(doc, transitionStartFrame, durationFrames, out var span)) return false;
        if (!TryResolveShots(doc, outgoingLayerId, incomingLayerId, out var outgoing, out var incoming)) return false;

        double extent = horizontal ? doc.Snapshot.Manifest.Width : doc.Snapshot.Manifest.Height;
        bool ok = true;
        try
        {
            var edit = doc.PrepareAutomation(draft =>
            {
                if (!Stage(draft, outgoing.Id, incoming.Id, span)) { ok = false; return; }
                var outTrack = Track(draft, outgoing.Id);
                var inTrack = Track(draft, incoming.Id);
                if (outTrack is null || inTrack is null) { ok = false; return; }

                var axis = horizontal ? AnimationProperty.PositionX : AnimationProperty.PositionY;
                double outRest = Sampled(outgoing, outTrack, axis, span.First);
                double inRest = Sampled(incoming, inTrack, axis, span.Last);
                // The plates' own displayed sizes decide how far they have to travel; a scaled-up shot
                // needs a longer push before its trailing edge finally clears the frame.
                double outScale = Sampled(outgoing, outTrack, horizontal ? AnimationProperty.ScaleX : AnimationProperty.ScaleY, span.First, 1);
                double inScale = Sampled(incoming, inTrack, horizontal ? AnimationProperty.ScaleX : AnimationProperty.ScaleY, span.Last, 1);
                double outSize = (horizontal ? outgoing.Transform.Size.Width : outgoing.Transform.Size.Height) * Math.Max(.001, outScale);
                double inSize = (horizontal ? incoming.Transform.Size.Width : incoming.Transform.Size.Height) * Math.Max(.001, inScale);

                // One distance for both plates: far enough that the outgoing shot's trailing edge clears
                // the frame and the incoming shot starts just past the opposite edge. Solving both edges
                // exactly is what keeps the two plates in contact through the whole push.
                double travel = Math.Max(1, sign < 0
                    ? Math.Max(outRest + outSize / 2, extent - inRest + inSize / 2)
                    : Math.Max(extent - outRest + outSize / 2, inRest + inSize / 2));

                RemoveWindowKeys(outTrack, span, axis);
                RemoveWindowKeys(inTrack, span, axis);
                for (int frame = span.First; frame < span.End; frame++)
                {
                    double eased = Smoothstep(Progress(span.First, span.Last, frame));
                    if (!draft.SetAnimationKeys(outgoing.Id, frame, Key(axis, outRest + sign * travel * eased))) { ok = false; return; }
                    if (!draft.SetAnimationKeys(incoming.Id, frame, Key(axis, inRest - sign * travel * (1 - eased)))) { ok = false; return; }
                }

                if (!AddSeamMotionBlur(draft, span, horizontal, travel)) { ok = false; return; }
                draft.Snapshot.Manifest.ActiveLayerId = incoming.Id;
            }, "SceneWhipPush");
            return ok && edit.Commit();
        }
        catch (Exception exception) when (IsRefusal(exception))
        {
            return false;
        }
    }

    // ------------------------------------------------------------------ zoom punch

    /// <summary>
    /// Zoom punch. The outgoing plate accelerates into <paramref name="peakScale"/> and the incoming
    /// plate starts at that same magnification on the halfway frame and settles back to its own framing,
    /// so the shot appears to keep traveling through the cut instead of restarting after it. The two
    /// shots swap on that single frame, under the punch itself, and a short radial zoom blur rides the
    /// seam. The incoming plate is held at zero opacity until the swap, so the punch never becomes two
    /// zooming pictures stacked on top of each other.
    /// </summary>
    /// <param name="doc">The open document; the whole punch publishes one history step.</param>
    /// <param name="outgoingLayerId">The shot that is punched into.</param>
    /// <param name="incomingLayerId">The shot that is punched out of; must differ from the outgoing one.</param>
    /// <param name="transitionStartFrame">First frame of the punch; must be 0 or later.</param>
    /// <param name="durationFrames">Length of the window in frames, 3–240.</param>
    /// <param name="peakScale">Magnification on the punch frame, 1.05–4. A non-finite or out-of-range
    /// value refuses the call instead of being clamped.</param>
    /// <returns><see langword="true"/> when one history step was published; <see langword="false"/> when
    /// an argument or a layer refuses it, in which case nothing changed.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is null.</exception>
    public static bool ApplyZoomPunchTransition(EditorDocument doc, Guid outgoingLayerId, Guid incomingLayerId,
        int transitionStartFrame, int durationFrames = DefaultZoomPunchFrames, double peakScale = 1.45)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!double.IsFinite(peakScale) || peakScale is < MinPeakScale or > MaxPeakScale) return false;
        if (!TryPlanWindow(doc, transitionStartFrame, durationFrames, out var span)) return false;
        if (!TryResolveShots(doc, outgoingLayerId, incomingLayerId, out var outgoing, out var incoming)) return false;

        double outgoingOpacity = outgoing.OpacityOrOne, incomingOpacity = incoming.OpacityOrOne;
        bool ok = true;
        try
        {
            var edit = doc.PrepareAutomation(draft =>
            {
                if (!Stage(draft, outgoing.Id, incoming.Id, span)) { ok = false; return; }
                var outTrack = Track(draft, outgoing.Id);
                var inTrack = Track(draft, incoming.Id);
                if (outTrack is null || inTrack is null) { ok = false; return; }

                // Each plate keeps its own framing and is only scaled by the same magnification factor.
                double outScaleX = Sampled(outgoing, outTrack, AnimationProperty.ScaleX, span.First, 1);
                double outScaleY = Sampled(outgoing, outTrack, AnimationProperty.ScaleY, span.First, 1);
                double inScaleX = Sampled(incoming, inTrack, AnimationProperty.ScaleX, span.Last, 1);
                double inScaleY = Sampled(incoming, inTrack, AnimationProperty.ScaleY, span.Last, 1);

                for (int frame = span.First; frame < span.End; frame++)
                {
                    double outFactor = 1 + (peakScale - 1) * Square(Progress(span.First, span.Peak, frame));
                    double inFactor = peakScale + (1 - peakScale) * EaseOut(Progress(span.Peak, span.Last, frame));
                    if (!draft.SetAnimationKeys(outgoing.Id, frame, Key(AnimationProperty.Opacity,
                            frame < span.Peak ? outgoingOpacity : 0))) { ok = false; return; }
                    if (!draft.SetAnimationKeys(outgoing.Id, frame, new Dictionary<AnimationProperty, double>
                        {
                            [AnimationProperty.ScaleX] = outScaleX * outFactor,
                            [AnimationProperty.ScaleY] = outScaleY * outFactor,
                        })) { ok = false; return; }
                    if (!draft.SetAnimationKeys(incoming.Id, frame, Key(AnimationProperty.Opacity,
                            frame < span.Peak ? 0 : incomingOpacity))) { ok = false; return; }
                    if (!draft.SetAnimationKeys(incoming.Id, frame, new Dictionary<AnimationProperty, double>
                        {
                            [AnimationProperty.ScaleX] = inScaleX * inFactor,
                            [AnimationProperty.ScaleY] = inScaleY * inFactor,
                        })) { ok = false; return; }
                }

                if (!AddSeamZoomBlur(draft, span)) { ok = false; return; }
                draft.Snapshot.Manifest.ActiveLayerId = incoming.Id;
            }, "SceneZoomPunch");
            return ok && edit.Commit();
        }
        catch (Exception exception) when (IsRefusal(exception))
        {
            return false;
        }
    }

    // ------------------------------------------------------------------ cross dissolve

    /// <summary>
    /// Cross dissolve. The two shots are crossfaded on one smooth curve — the outgoing loses exactly the
    /// weight the incoming gains, so the blend never darkens — while each plate breathes a few percent
    /// outward and settles, which is what gives a blend this short the energy of an iris or fan opening
    /// rather than a flat ghost. Both clips cover the whole window, so the mix is real and not a cut
    /// hidden between clips; the outgoing shot is held at zero from the last frame on, and an incoming
    /// shot that already covered earlier frames is held at zero until the blend starts.
    /// </summary>
    /// <param name="doc">The open document; the whole dissolve publishes one history step.</param>
    /// <param name="outgoingLayerId">The shot being dissolved out.</param>
    /// <param name="incomingLayerId">The shot being dissolved in; must differ from the outgoing one.</param>
    /// <param name="transitionStartFrame">First frame of the dissolve; must be 0 or later.</param>
    /// <param name="durationFrames">Length of the window in frames, 3–240.</param>
    /// <returns><see langword="true"/> when one history step was published; <see langword="false"/> when
    /// an argument or a layer refuses it, in which case nothing changed.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is null.</exception>
    public static bool ApplyCrossDissolveTransition(EditorDocument doc, Guid outgoingLayerId, Guid incomingLayerId,
        int transitionStartFrame, int durationFrames = DefaultCrossDissolveFrames)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!TryPlanWindow(doc, transitionStartFrame, durationFrames, out var span)) return false;
        if (!TryResolveShots(doc, outgoingLayerId, incomingLayerId, out var outgoing, out var incoming)) return false;

        double outgoingOpacity = outgoing.OpacityOrOne, incomingOpacity = incoming.OpacityOrOne;
        bool ok = true;
        try
        {
            var edit = doc.PrepareAutomation(draft =>
            {
                if (!Stage(draft, outgoing.Id, incoming.Id, span)) { ok = false; return; }
                var outTrack = Track(draft, outgoing.Id);
                var inTrack = Track(draft, incoming.Id);
                if (outTrack is null || inTrack is null) { ok = false; return; }

                double outScaleX = Sampled(outgoing, outTrack, AnimationProperty.ScaleX, span.First, 1);
                double outScaleY = Sampled(outgoing, outTrack, AnimationProperty.ScaleY, span.First, 1);
                double inScaleX = Sampled(incoming, inTrack, AnimationProperty.ScaleX, span.Last, 1);
                double inScaleY = Sampled(incoming, inTrack, AnimationProperty.ScaleY, span.Last, 1);

                for (int frame = span.First; frame < span.End; frame++)
                {
                    double mix = Smoothstep(Progress(span.First, span.Last, frame));
                    // The outgoing leaves by exactly the weight the incoming arrives with, so the pair
                    // always sums to the original exposure and the middle of the blend does not dip.
                    if (!draft.SetAnimationKeys(outgoing.Id, frame, Key(AnimationProperty.Opacity, outgoingOpacity * (1 - mix)))) { ok = false; return; }
                    if (!draft.SetAnimationKeys(incoming.Id, frame, Key(AnimationProperty.Opacity, incomingOpacity * mix))) { ok = false; return; }

                    double outDrift = 1 + DissolveDrift * mix, inDrift = 1 + DissolveDrift * (1 - mix);
                    if (!draft.SetAnimationKeys(outgoing.Id, frame, new Dictionary<AnimationProperty, double>
                        {
                            [AnimationProperty.ScaleX] = outScaleX * outDrift,
                            [AnimationProperty.ScaleY] = outScaleY * outDrift,
                        })) { ok = false; return; }
                    if (!draft.SetAnimationKeys(incoming.Id, frame, new Dictionary<AnimationProperty, double>
                        {
                            [AnimationProperty.ScaleX] = inScaleX * inDrift,
                            [AnimationProperty.ScaleY] = inScaleY * inDrift,
                        })) { ok = false; return; }
                }

                draft.Snapshot.Manifest.ActiveLayerId = incoming.Id;
            }, "SceneCrossDissolve");
            return ok && edit.Commit();
        }
        catch (Exception exception) when (IsRefusal(exception))
        {
            return false;
        }
    }

    // ------------------------------------------------------------------ window, layers and budget guards

    /// <summary>
    /// The frames one transition owns. <see cref="First"/>–<see cref="Peak"/> leads into the hand-off,
    /// <see cref="Peak"/>–<see cref="End"/> settles out of it, and <see cref="Last"/> is the final frame
    /// the transition is still visible on.
    /// </summary>
    private readonly record struct Span(int First, int Peak, int End, int Fps, int TimelineFrames)
    {
        /// <summary>Index of the last visible frame; always at least <see cref="First"/>.</summary>
        public int Last => End - 1;
    }

    /// <summary>
    /// Works out a legal window, or refuses the call. The window always stays inside the timeline and
    /// keeps at least <see cref="MinDurationFrames"/> frames; the timeline is only ever lengthened.
    /// </summary>
    private static bool TryPlanWindow(EditorDocument doc, int transitionStartFrame, int durationFrames, out Span span)
    {
        span = default;
        if (transitionStartFrame < 0 || transitionStartFrame >= ProjectTimeline.MaxFrames) return false;
        if (durationFrames is < MinDurationFrames or > MaxDurationFrames) return false;
        int first = transitionStartFrame, end = first + durationFrames;
        if (end > ProjectTimeline.MaxFrames || end - first < MinDurationFrames) return false;
        var timeline = doc.Snapshot.Manifest.Timeline;
        int fps = timeline?.FramesPerSecond ?? FallbackFramesPerSecond;
        int duration = Math.Max(timeline?.DurationFrames ?? FallbackDurationFrames, end);
        if (duration > ProjectTimeline.MaxFrames) return false;
        span = new Span(first, first + durationFrames / 2, end, fps, duration);
        return true;
    }

    /// <summary>
    /// The two shots a transition connects, or a refusal: two distinct ids, both drawable raster layers
    /// with a valid transform and neither position-locked nor protected.
    /// </summary>
    private static bool TryResolveShots(EditorDocument doc, Guid outgoingLayerId, Guid incomingLayerId,
        out ProjectLayerRecord outgoing, out ProjectLayerRecord incoming)
    {
        outgoing = null!;
        incoming = null!;
        if (outgoingLayerId == Guid.Empty || incomingLayerId == Guid.Empty || outgoingLayerId == incomingLayerId) return false;
        if (FindShot(doc, outgoingLayerId) is not { } first || FindShot(doc, incomingLayerId) is not { } second) return false;
        if (!CanMove(doc, outgoingLayerId) || !CanMove(doc, incomingLayerId)) return false;
        outgoing = first;
        incoming = second;
        return true;
    }

    /// <summary>A drawable raster shot: no folder, no adjustment, real pixels and valid bounds.</summary>
    private static ProjectLayerRecord? FindShot(EditorDocument doc, Guid layerId) =>
        doc.Snapshot.Manifest.Layers.FirstOrDefault(layer => layer.Id == layerId
            && !layer.IsGroupOrFalse && layer.Adjustment is null && layer.ImageFile is not null
            && layer.Transform.IsValid);

    private static bool CanMove(EditorDocument doc, Guid layerId) =>
        doc.CanEditLayer(layerId, LayerLocks.Position) && doc.CanEditLayer(layerId, LayerLocks.None);

    /// <summary>
    /// Lengthens the timeline to hold the window and widens both clips until they cover it. A clip is
    /// only ever widened: a shot that already ran longer than the window keeps its own range.
    /// </summary>
    private static bool Stage(EditorDocument draft, Guid outgoingLayerId, Guid incomingLayerId, Span span)
    {
        if (!draft.SetAnimationSettings(span.TimelineFrames, span.Fps, draft.Snapshot.Manifest.Timeline?.Loop ?? true)) return false;
        return WidenClip(draft, outgoingLayerId, span.First, span.End, span.TimelineFrames)
            && WidenClip(draft, incomingLayerId, span.First, span.End, span.TimelineFrames);
    }

    /// <summary>
    /// Widens one clip until it covers the window. A layer without a track has been visible for the
    /// whole timeline, so its implicit range is kept; a layer that already ran longer keeps its own
    /// range too. Nothing is ever shortened — the transition changes when a shot is seen, not where the
    /// caller put it.
    /// </summary>
    private static bool WidenClip(EditorDocument draft, Guid layerId, int firstFrame, int endFrame, int timelineDuration)
    {
        var track = Track(draft, layerId);
        int inFrame = Math.Min(track?.InFrame ?? 0, firstFrame);
        int outFrame = Math.Max(track?.OutFrame ?? timelineDuration, endFrame);
        if (track is not null && track.InFrame == inFrame && track.OutFrame == outFrame) return true;
        return draft.SetAnimationClip(layerId, inFrame, outFrame);
    }

    /// <summary>
    /// Keys one property on every frame of the window. Keying the whole window — and not just its
    /// corners — is what makes the curve land on exactly the values the transition promises, and it
    /// keeps every frame inside the window reproducible from the document alone.
    /// </summary>
    private static bool KeyEveryFrame(EditorDocument draft, Guid layerId, Span span,
        Func<int, Dictionary<AnimationProperty, double>> valuesAt)
    {
        for (int frame = span.First; frame < span.End; frame++)
            if (!draft.SetAnimationKeys(layerId, frame, valuesAt(frame))) return false;
        return true;
    }

    private static Dictionary<AnimationProperty, double> Key(AnimationProperty property, double value) =>
        new() { [property] = value };

    /// <summary>Drops the keys the transition is about to overwrite, so no older curve fights the new one.</summary>
    private static void RemoveWindowKeys(LayerAnimationTrack track, Span span, AnimationProperty property)
    {
        int first = LocalFrame(track, span.First), last = LocalFrame(track, span.Last);
        track.Keys(property).RemoveAll(key => key.Frame >= first && key.Frame <= last);
    }

    // ------------------------------------------------------------------ sampling helpers

    private static LayerAnimationTrack? Track(EditorDocument draft, Guid layerId) =>
        draft.Snapshot.Manifest.Timeline?.Tracks.FirstOrDefault(track => track.LayerId == layerId);

    /// <summary>
    /// A document frame in the layer's own key space. A clip that carries media keys its content in
    /// source frames, offset by the clip's in point and its content offset.
    /// </summary>
    private static int LocalFrame(LayerAnimationTrack track, int frame) =>
        track.ContentOffsetFrames is { } offset ? frame - track.InFrame + offset : frame;

    private static double Sampled(ProjectLayerRecord layer, LayerAnimationTrack track,
        AnimationProperty property, int frame, double? fallback = null) =>
        AnimationEvaluator.Sample(track.Keys(property), LocalFrame(track, frame), fallback ?? Fallback(layer, property));

    private static double Fallback(ProjectLayerRecord layer, AnimationProperty property) => property switch
    {
        AnimationProperty.PositionX => layer.Transform.Center.X,
        AnimationProperty.PositionY => layer.Transform.Center.Y,
        AnimationProperty.Opacity => layer.OpacityOrOne,
        _ => 1,
    };

    // ------------------------------------------------------------------ curves

    /// <summary>Linear position inside a frame range: 0 on <paramref name="from"/>, 1 on <paramref name="to"/>.</summary>
    private static double Progress(int from, int to, int frame) =>
        to <= from ? 1 : Math.Clamp((frame - from) / (double)(to - from), 0, 1);

    /// <summary>The shared motion curve: quiet at both ends, fastest in the middle.</summary>
    private static double Smoothstep(double value)
    {
        double clamped = Math.Clamp(value, 0, 1);
        return clamped * clamped * (3 - 2 * clamped);
    }

    /// <summary>The eased position inside a frame range, so a fade or a dip rolls instead of ticking.</summary>
    private static double Ramp(int from, int to, int frame) => Smoothstep(Progress(from, to, frame));

    /// <summary>Accelerating square curve: quiet at the head, steep exactly on the punch.</summary>
    private static double Square(double value)
    {
        double clamped = Math.Clamp(value, 0, 1);
        return clamped * clamped;
    }

    /// <summary>Decelerating mirror of <see cref="Square"/>, for the shot that leaves the punch.</summary>
    private static double EaseOut(double value)
    {
        double inverse = 1 - Math.Clamp(value, 0, 1);
        return 1 - inverse * inverse;
    }

    private static bool TryDirection(string? direction, out bool horizontal, out double sign)
    {
        horizontal = true;
        sign = -1;
        string text = (direction ?? "").Trim();
        if (text.Equals("left", StringComparison.OrdinalIgnoreCase)) { horizontal = true; sign = -1; return true; }
        if (text.Equals("right", StringComparison.OrdinalIgnoreCase)) { horizontal = true; sign = 1; return true; }
        if (text.Equals("up", StringComparison.OrdinalIgnoreCase)) { horizontal = false; sign = -1; return true; }
        if (text.Equals("down", StringComparison.OrdinalIgnoreCase)) { horizontal = false; sign = 1; return true; }
        return false;
    }

    // ------------------------------------------------------------------ supporting layers

    /// <summary>The dip's color card, inserted directly above the upper of the two shots.</summary>
    private static ProjectLayerRecord AddDipCard(EditorDocument draft, Guid outgoingLayerId, Guid incomingLayerId,
        ColorRgba color, int width, int height)
    {
        var layers = draft.Snapshot.Manifest.Layers;
        int top = Math.Max(IndexOf(layers, outgoingLayerId), IndexOf(layers, incomingLayerId));
        // ImportImage inserts above the active layer, which is how the card lands above both shots
        // without being placed above a title the caller keeps on top of the scene.
        draft.Snapshot.Manifest.ActiveLayerId = layers[Math.Clamp(top, 0, layers.Count - 1)].Id;
        return draft.ImportImage(ColorSurface(width, height, color), "Scene Dip Color");
    }

    private static int IndexOf(IReadOnlyList<ProjectLayerRecord> layers, Guid layerId)
    {
        for (int index = 0; index < layers.Count; index++)
            if (layers[index].Id == layerId) return index;
        return -1;
    }

    /// <summary>
    /// A three-frame motion blur clipped over the whip's seam, aimed along the direction of travel. A
    /// motion blur carries no keyable effect amount, so its clip is what places it.
    /// </summary>
    private static bool AddSeamMotionBlur(EditorDocument draft, Span span, bool horizontal, double travel)
    {
        int clipIn = Math.Max(0, span.Peak - 1);
        int clipOut = Math.Min(span.TimelineFrames, span.Peak + 2);
        if (clipOut <= clipIn) return true;

        var manifest = draft.Snapshot.Manifest;
        manifest.Version = Math.Max(manifest.Version, MotionBlurVersion);
        manifest.ActiveLayerId = null;
        var blur = draft.AddAdjustment(AdjustmentKind.MotionBlur);
        blur.Name = FreeName(draft.Snapshot, "Scene Whip Motion Blur");
        blur.Adjustment!.MotionAngle = horizontal ? 0 : 90;
        blur.Adjustment.MotionDistance = Math.Clamp(travel * .09, 1, 2000);
        blur.Adjustment.MarkModified();
        return draft.SetAnimationClip(blur.Id, clipIn, clipOut);
    }

    /// <summary>A radial zoom blur that peaks on the punch frame, so the seam is smeared the way a lens
    /// would smear it instead of being a clean swap.</summary>
    private static bool AddSeamZoomBlur(EditorDocument draft, Span span)
    {
        int clipIn = Math.Max(0, span.Peak - 1);
        int clipOut = Math.Min(span.TimelineFrames, span.Peak + 2);
        if (clipOut <= clipIn) return true;

        var manifest = draft.Snapshot.Manifest;
        manifest.ActiveLayerId = null;
        var blur = draft.AddAdjustment(AdjustmentKind.RadialZoomBlur);
        blur.Name = FreeName(draft.Snapshot, "Scene Zoom Punch Blur");
        blur.Adjustment!.RadialZoomBlurSettings = new RadialZoomBlurSettings
        {
            Strength = 0, CenterX = .5, CenterY = .5, InnerRadius = .16, ChromaticShift = .12, Samples = 12,
        };
        blur.Adjustment.MarkModified();
        if (!draft.SetAnimationClip(blur.Id, clipIn, clipOut)) return false;
        if (!draft.SetAnimationKeys(blur.Id, clipIn, Key(AnimationProperty.EffectAmount, 0))) return false;
        if (!draft.SetAnimationKeys(blur.Id, span.Peak, Key(AnimationProperty.EffectAmount, 32))) return false;
        return draft.SetAnimationKeys(blur.Id, clipOut - 1, Key(AnimationProperty.EffectAmount, 0));
    }

    /// <summary>
    /// The name, or the first free " 2", " 3", … variant, so two transitions on one range cannot leave
    /// two layers sharing a name.
    /// </summary>
    private static string FreeName(ProjectSnapshot snapshot, string baseName)
    {
        var taken = snapshot.Manifest.Layers.Select(layer => layer.Name).ToHashSet(StringComparer.Ordinal);
        if (!taken.Contains(baseName)) return baseName;
        for (int number = 2; number <= Limits.MaxLayers; number++)
        {
            string candidate = $"{baseName} {number}";
            if (!taken.Contains(candidate)) return candidate;
        }
        return baseName;
    }

    /// <summary>An opaque card of one color, in the premultiplied form the manifest stores.</summary>
    private static Surface ColorSurface(int width, int height, ColorRgba color)
    {
        var surface = new Surface(width, height);
        byte alpha = (byte)Math.Clamp(Math.Round(color.Alpha * 255), 0, 255);
        byte red = (byte)Math.Clamp(Math.Round(color.Red * alpha), 0, alpha);
        byte green = (byte)Math.Clamp(Math.Round(color.Green * alpha), 0, alpha);
        byte blue = (byte)Math.Clamp(Math.Round(color.Blue * alpha), 0, alpha);
        for (int index = 0; index < surface.Pixels.Length; index += 4)
        {
            surface.Pixels[index] = red;
            surface.Pixels[index + 1] = green;
            surface.Pixels[index + 2] = blue;
            surface.Pixels[index + 3] = alpha;
        }
        return surface;
    }

    /// <summary>Pixels the snapshot already holds, counted the way the automation draft counts them.</summary>
    private static long Pixels(ProjectSnapshot snapshot)
    {
        long used = 0;
        foreach (var image in snapshot.Images.Values) used += image.PixelCount;
        foreach (var mask in snapshot.Masks.Values) used += (long)mask.Width * mask.Height;
        return used;
    }

    /// <summary>
    /// True when <paramref name="canvasSurfaces"/> canvas-sized layers still fit the per-surface limit
    /// and the document pixel budget. Allocating pixels the draft would refuse afterwards is the one
    /// failure path a transition must never take.
    /// </summary>
    private static bool FitsBudget(EditorDocument doc, int canvasSurfaces)
    {
        long canvas = (long)Math.Max(1, doc.Snapshot.Manifest.Width) * Math.Max(1, doc.Snapshot.Manifest.Height);
        if (canvas > Limits.MaxSurfacePixels) return false;
        return canvas * canvasSurfaces <= Limits.DocumentPixelBudget - Pixels(doc.Snapshot);
    }

    private static bool IsRefusal(Exception exception) =>
        exception is InvalidOperationException or ArgumentException or ProjectFormatException;
}
