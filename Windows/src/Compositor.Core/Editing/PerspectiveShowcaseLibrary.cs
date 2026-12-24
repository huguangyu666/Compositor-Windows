namespace Compositor.Core;

/// <summary>
/// Three After-Effects-grade 3D showcase moves authored on the timeline's native perspective tracks —
/// <see cref="AnimationProperty.RotateX"/>, <see cref="AnimationProperty.RotateY"/> and
/// <see cref="AnimationProperty.Perspective"/>. Every card stays a flat plane projected through the
/// renderer's pinhole camera (<c>Project3DCorners</c> divides by <c>focal + z</c>), so a tilt, a swivel
/// and a focal change foreshorten the real quad instead of faking a skew:
/// <list type="number">
///   <item><see cref="ApplyFloatingCardTilt"/>: one card hanging in space, breathing through a full
///   tilt cycle (pitch and yaw a quarter cycle apart, so the normal traces an ellipse) while a gentle
///   push grows it, shortens the lens and lifts its stance.</item>
///   <item><see cref="ApplyOrbitCarousel"/>: several cards locked to one elliptical 3D track, orbiting
///   in step with pinhole magnification, a synchronized yaw and depth fog, each card keeping its own
///   row.</item>
///   <item><see cref="ApplyComicPageFlip"/>: the classic comic page turn — the front face swings from
///   square-on to edge-on through 90 degrees and the next page unfolds from the crease out to 180.</item>
/// </list>
/// <para>
/// The track format validates a pitch or yaw of at most 85 degrees and the renderer clamps there too
/// (<see cref="ProjectTimeline.ValidValue"/>, <c>AnimationEvaluator.Project3DCorners</c>), so the
/// physical 90-degree edge-on pose is authored as the closest representable value: 85 degrees, where the
/// plane is already foreshortened to about nine percent of its width. That is exactly where a page turn
/// swaps faces, which is why the swap of <see cref="ApplyComicPageFlip"/> lands on that frame.
/// </para>
/// <para>
/// Each call opens one detached automation draft, writes every key of every layer there, and publishes a
/// single history step, so one <c>Undo()</c> restores the document exactly. Arguments are validated
/// rather than repaired: a non-finite tilt, a focal distance outside the renderer's range, a window
/// shorter than <see cref="MinimumSpanFrames"/> frames or a layer that cannot carry motion is refused
/// with <see langword="false"/> before anything is written.
/// </para>
/// </summary>
public static class PerspectiveShowcaseLibrary
{
    // --- Published limits and defaults (the MCP schema and the tests read these) ---

    /// <summary>Frames a window must hold, so every move has a head and a landing.</summary>
    public const int MinimumSpanFrames = 2;

    /// <summary>Fewest and most cards one carousel call lays on the ring.</summary>
    public const int MinCarouselLayers = 2, MaxCarouselLayers = 16;

    /// <summary>Accepted tilt amplitude on either 3D axis, in degrees.</summary>
    public const double MinTiltDeg = 0.5, MaxTiltDeg = 45.0;

    /// <summary>Smallest orbit radius, in document pixels.</summary>
    public const double MinRadiusPx = 8.0;

    /// <summary>The renderer's own focal-distance range, in pixels.</summary>
    public const double MinPerspective = 100.0, MaxPerspective = 100_000.0;

    /// <summary>Pitch amplitude <see cref="ApplyFloatingCardTilt"/> uses when none is passed.</summary>
    public const double DefaultTiltXDeg = 14.0;

    /// <summary>Yaw amplitude <see cref="ApplyFloatingCardTilt"/> uses when none is passed.</summary>
    public const double DefaultTiltYDeg = 18.0;

    /// <summary>The renderer's fallback focal length, so a move never has to invent one.</summary>
    public const double DefaultPerspective = 900.0;

    /// <summary>Ring radius <see cref="ApplyOrbitCarousel"/> uses when none is passed.</summary>
    public const double DefaultOrbitRadiusPx = 320.0;

    /// <summary>Focal length <see cref="ApplyOrbitCarousel"/> uses when none is passed.</summary>
    public const double DefaultOrbitPerspective = 950.0;

    /// <summary>Page-turn length <see cref="ApplyComicPageFlip"/> uses when none is passed.</summary>
    public const int DefaultFlipFrames = 18;

    // --- Fixed tuning ---

    /// <summary>Frames per second a move assumes when the document has no timeline yet.</summary>
    private const int FallbackFramesPerSecond = 30;

    /// <summary>Timeline length a move creates when the document has no timeline yet.</summary>
    private const int FallbackDurationFrames = 120;

    /// <summary>
    /// Samples per tilt cycle. Four puts a key on every extremum of the sine and cosine
    /// (0, 1/4, 1/2, 3/4, 1), which is enough for a smooth float without a wall of keyframes.
    /// </summary>
    private const int TiltSamples = 4;

    /// <summary>Half the frame rate's worth of orbit keys: one key every two frames at 30 fps drawing.</summary>
    private const int MaxOrbitSamples = 24;

    /// <summary>Samples written on each side of a page, so the crease stays crisp.</summary>
    private const int FlipSamples = 6;

    /// <summary>The track format's pitch and yaw limit; the renderer clamps here too.</summary>
    private const double TrackYawLimit = 85.0;

    /// <summary>How far the tilt's push grows the card at the midpoint of its float.</summary>
    private const double TiltPushScale = 0.06;

    /// <summary>How far the tilt's push shortens the lens at that same midpoint.</summary>
    private const double TiltPushFocus = 0.10;

    /// <summary>Sideways sway of the floating card, as a fraction of its own width.</summary>
    private const double TiltSwayFraction = 0.012;

    /// <summary>The lift the push adds, as a fraction of the card's own height.</summary>
    private const double TiltLiftFraction = 0.018;

    /// <summary>
    /// Yaw amplitude the carousel gives a card at the far sides of its ring. The renderer allows 85
    /// degrees; 60 keeps a side card readable as a card instead of a sliver.
    /// </summary>
    private const double OrbitYawDeg = 60.0;

    /// <summary>Depth semi-axis of the orbit ellipse relative to its horizontal radius.</summary>
    private const double OrbitDepthRatio = 0.45;

    /// <summary>Opacity of the card at the far end of the ring; the near card stays fully opaque.</summary>
    private const double OrbitFarOpacity = 0.35;

    /// <summary>Widest ring the preset will build, as a fraction of the canvas width.</summary>
    private const double OrbitMaxRadiusFraction = 0.42;

    /// <summary>How far the turning page drifts toward its crease, as a fraction of its own width.</summary>
    private const double PageSlideFraction = 0.08;

    /// <summary>How far the turning page lifts off the stack, as a fraction of its own height.</summary>
    private const double PageLiftFraction = 0.03;

    /// <summary>How much the lens shortens at the crease, as a fraction of the page's focal length.</summary>
    private const double PageFocusDip = 0.29;

    /// <summary>Pitch carried at the crease, so the fold slants instead of cutting square.</summary>
    private const double PageSlantDeg = 4.0;

    /// <summary>The properties a page turn animates on both faces.</summary>
    private static readonly AnimationProperty[] PageProperties =
    [
        AnimationProperty.PositionX, AnimationProperty.PositionY,
        AnimationProperty.RotateX, AnimationProperty.RotateY,
        AnimationProperty.Perspective, AnimationProperty.Opacity,
    ];

    // --- Moves ---

    /// <summary>
    /// A smooth 3D hover-tilt for one card. Over <c>[startFrame, endFrame)</c> the card traces a full
    /// tilt cycle: pitch follows <c>sin</c> of the cycle and yaw follows <c>cos</c>, a quarter cycle
    /// apart, so the plane's normal sweeps a closed ellipse and the card leans left, back, right and
    /// forward before returning to exactly the pose it started on. A gentle push rides the same cycle:
    /// the card grows by <see cref="TiltPushScale"/>, the lens shortens by
    /// <see cref="TiltPushFocus"/>, the card lifts by <see cref="TiltLiftFraction"/> of its height, and
    /// a small <see cref="TiltSwayFraction"/> sway keeps the stance from feeling pinned.
    /// </summary>
    /// <param name="doc">Document to edit; the whole float lands on one undo step.</param>
    /// <param name="layerId">A plain pixel layer — no group, no adjustment layer, real pixels, valid bounds.</param>
    /// <param name="startFrame">First frame of the window; negative values clamp to 0.</param>
    /// <param name="endFrame">Exclusive end frame; the window must hold at least
    /// <see cref="MinimumSpanFrames"/> frames and stay inside <see cref="ProjectTimeline.MaxFrames"/>.</param>
    /// <param name="maxTiltXDeg">Pitch amplitude, 0.5–45 degrees; the sign picks the phase of the cycle.</param>
    /// <param name="maxTiltYDeg">Yaw amplitude, 0.5–45 degrees.</param>
    /// <param name="perspective">Base focal distance, 100–100000 pixels; the push shortens it.</param>
    /// <returns><see langword="true"/> when the float was committed as one history step.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is null.</exception>
    public static bool ApplyFloatingCardTilt(
        EditorDocument doc,
        Guid layerId,
        int startFrame,
        int endFrame,
        double maxTiltXDeg = DefaultTiltXDeg,
        double maxTiltYDeg = DefaultTiltYDeg,
        double perspective = DefaultPerspective)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!IsUsableTilt(maxTiltXDeg) || !IsUsableTilt(maxTiltYDeg) || !IsUsablePerspective(perspective)) return false;

        int start = Math.Max(0, startFrame), span = endFrame - start;
        if (!FitsWindow(start, endFrame)) return false;
        if (FindCard(doc, layerId) is not { } card || !CanMove(doc, layerId)) return false;

        // Four samples per cycle: every extremum of sin and cos gets a key. A window too short to
        // place them keeps one key per frame instead of stacking keys on one frame.
        int samples = Math.Min(TiltSamples, span - 1);
        if (samples < 1) return false;

        double baseX = card.Transform.Center.X, baseY = card.Transform.Center.Y;
        double width = card.Transform.Size.Width, height = card.Transform.Size.Height;

        return TryCommit(doc, "FloatingCardTilt", draft =>
        {
            PrepareTimeline(draft, endFrame);
            PrepareTrack(draft, layerId, start, endFrame,
                AnimationProperty.PositionX, AnimationProperty.PositionY,
                AnimationProperty.ScaleX, AnimationProperty.ScaleY,
                AnimationProperty.RotateX, AnimationProperty.RotateY, AnimationProperty.Perspective);

            for (int sample = 0; sample <= samples; sample++)
            {
                double progress = sample / (double)samples;
                double phase = progress * 2.0 * Math.PI;
                // Zero at both ends and one under the lens at the midpoint: the push is the float's
                // breathing, not a drift, so the clip still loops cleanly.
                double push = (1.0 - Math.Cos(phase)) * 0.5;
                Require(draft.SetAnimationKeys(layerId, FrameInside(start, span, progress),
                    new Dictionary<AnimationProperty, double>
                    {
                        [AnimationProperty.RotateX] = maxTiltXDeg * Math.Sin(phase),
                        [AnimationProperty.RotateY] = maxTiltYDeg * Math.Cos(phase),
                        [AnimationProperty.Perspective] = Math.Max(MinPerspective, perspective * (1.0 - TiltPushFocus * push)),
                        [AnimationProperty.ScaleX] = 1.0 + TiltPushScale * push,
                        [AnimationProperty.ScaleY] = 1.0 + TiltPushScale * push,
                        [AnimationProperty.PositionX] = baseX + width * TiltSwayFraction * Math.Sin(phase),
                        [AnimationProperty.PositionY] = baseY - height * TiltLiftFraction * push,
                    }, "smooth"), "floating card tilt");
            }
        });
    }

    /// <summary>
    /// Lays every card on one elliptical 3D ring and orbits the whole ring once over
    /// <c>[startFrame, endFrame)</c>, so the move loops end to end. The first layer starts at the near
    /// point of the ellipse and the others follow evenly spaced around it; the ring is an ellipse in
    /// the horizontal plane (horizontal radius <paramref name="radiusPx"/>, depth radius
    /// <see cref="OrbitDepthRatio"/> of it), so each card sweeps sideways while its depth rides the
    /// sine of the same angle:
    /// <list type="bullet">
    ///   <item><see cref="AnimationProperty.PositionX"/>: <c>center + radius * cos</c>.</item>
    ///   <item><see cref="AnimationProperty.ScaleX"/>/<see cref="AnimationProperty.ScaleY"/>: the
    ///   pinhole magnification <c>perspective / (perspective - depth)</c> — near cards grow, far cards
    ///   shrink.</item>
    ///   <item><see cref="AnimationProperty.RotateY"/>: a synchronized <c>cos</c> yaw of ±
    ///   <see cref="OrbitYawDeg"/>, square-on at the near and far points and most turned at the sides.</item>
    ///   <item><see cref="AnimationProperty.Opacity"/>: depth fog from <see cref="OrbitFarOpacity"/> at
    ///   the back to fully opaque at the front.</item>
    /// </list>
    /// <see cref="AnimationProperty.PositionY"/> is deliberately untouched: every card keeps the row it
    /// was placed on, which is what makes the ring read as a wall of cards rather than a scatter.
    /// </summary>
    /// <param name="doc">Document to edit; the whole orbit lands on one undo step.</param>
    /// <param name="layerIds">2–16 distinct plain pixel layers; the first id starts at the near point.</param>
    /// <param name="startFrame">First frame of the window; negative values clamp to 0.</param>
    /// <param name="endFrame">Exclusive end frame; the window must hold at least
    /// <see cref="MinimumSpanFrames"/> frames.</param>
    /// <param name="radiusPx">Horizontal ring radius, at least 8 pixels and at most 42 percent of the
    /// canvas width; a larger request is clamped, never subdivided.</param>
    /// <param name="perspective">Focal distance, 100–100000 pixels; lower makes the depth cue stronger.</param>
    /// <returns><see langword="true"/> when the orbit was committed as one history step.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is null.</exception>
    public static bool ApplyOrbitCarousel(
        EditorDocument doc,
        IReadOnlyList<Guid> layerIds,
        int startFrame,
        int endFrame,
        double radiusPx = DefaultOrbitRadiusPx,
        double perspective = DefaultOrbitPerspective)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!double.IsFinite(radiusPx) || radiusPx < MinRadiusPx || !IsUsablePerspective(perspective)) return false;

        int start = Math.Max(0, startFrame), span = endFrame - start;
        if (!FitsWindow(start, endFrame)) return false;
        if (!TryCollectOrbit(doc, layerIds, out var cards)) return false;

        var manifest = doc.Snapshot.Manifest;
        double centerX = manifest.Width * 0.5;
        double radius = Math.Min(radiusPx, manifest.Width * OrbitMaxRadiusFraction);
        if (!(radius >= MinRadiusPx)) return false;
        double depthRadius = radius * OrbitDepthRatio;
        // The pinhole never reaches the card: the lens floor keeps the magnification finite.
        double lensFloor = perspective * 0.25;

        int samples = Math.Min(span - 1, Math.Clamp(span / 2, 1, MaxOrbitSamples));
        if (samples < 1) return false;

        return TryCommit(doc, "OrbitCarousel", draft =>
        {
            PrepareTimeline(draft, endFrame);
            for (int index = 0; index < cards.Count; index++)
            {
                Guid layerId = cards[index];
                PrepareTrack(draft, layerId, start, endFrame,
                    AnimationProperty.PositionX, AnimationProperty.ScaleX, AnimationProperty.ScaleY,
                    AnimationProperty.RotateY, AnimationProperty.Opacity);

                // The first card starts at the near point (angle 90 degrees); the rest follow evenly.
                double slot = Math.PI * 0.5 + 2.0 * Math.PI * (index / (double)cards.Count);
                for (int sample = 0; sample <= samples; sample++)
                {
                    double progress = sample / (double)samples;
                    double angle = slot + progress * 2.0 * Math.PI;
                    double depth = depthRadius * Math.Sin(angle);
                    double magnification = Math.Clamp(perspective / Math.Max(lensFloor, perspective - depth), 0.2, 4.0);
                    double nearness = (Math.Sin(angle) + 1.0) * 0.5;
                    Require(draft.SetAnimationKeys(layerId, FrameInside(start, span, progress),
                        new Dictionary<AnimationProperty, double>
                        {
                            [AnimationProperty.PositionX] = centerX + radius * Math.Cos(angle),
                            [AnimationProperty.ScaleX] = magnification,
                            [AnimationProperty.ScaleY] = magnification,
                            [AnimationProperty.RotateY] = OrbitYawDeg * Math.Cos(angle),
                            [AnimationProperty.Opacity] = OrbitFarOpacity + (1.0 - OrbitFarOpacity) * nearness,
                        }, "smooth"), "orbit carousel");
                }
            }
        });
    }

    /// <summary>
    /// The classic comic page turn, as a real 3D rotation rather than a mask wipe. The page's geometric
    /// angle sweeps 0 → 90 → 180 degrees; the two faces carry the representable slice of that sweep:
    /// <list type="bullet">
    ///   <item>The front face starts square-on (<c>RotateY</c> 0) and swings to edge-on at the crease —
    ///   <c>RotateY</c> 85, the track's limit, where the plane is about nine percent as wide — while the
    ///   page drifts toward its crease, lifts off the stack, picks up a
    ///   <see cref="PageSlantDeg"/> pitch and the lens shortens.</item>
    ///   <item>On the exact middle frame the faces swap: the front cuts to zero opacity and the back
    ///   face, now made visible, takes over at the identical edge-on pose and unfolds 85 → 0 to land
    ///   square-on at the resting placement — the second half of the 180-degree turn.</item>
    /// </list>
    /// Because the swap happens on a single frame that both faces agree on, a frame before the midpoint
    /// renders the front page and a frame after renders the back page, with no double exposure. The lens
    /// starts at the renderer's fallback focal length and is <see cref="PageFocusDip"/> shorter at the
    /// crease, which is what makes the lifting page read as coming toward the viewer.
    /// </summary>
    /// <param name="doc">Document to edit; the whole turn lands on one undo step.</param>
    /// <param name="frontLayerId">The page visible before the midpoint.</param>
    /// <param name="backLayerId">The page revealed after it; made visible if it was hidden.</param>
    /// <param name="flipStartFrame">First frame of the turn; negative values clamp to 0.</param>
    /// <param name="durationFrames">Length of the turn in frames, 2 or more; the midpoint is the exact
    /// seam. The length is capped at <see cref="ProjectTimeline.MaxFrames"/> frames, and a turn that
    /// then runs past the timeline's end is refused.</param>
    /// <returns><see langword="true"/> when the turn was committed as one history step.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is null.</exception>
    public static bool ApplyComicPageFlip(
        EditorDocument doc,
        Guid frontLayerId,
        Guid backLayerId,
        int flipStartFrame,
        int durationFrames = DefaultFlipFrames)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (frontLayerId == Guid.Empty || backLayerId == Guid.Empty || frontLayerId == backLayerId) return false;
        if (durationFrames < MinimumSpanFrames) return false;

        int span = Math.Min(durationFrames, ProjectTimeline.MaxFrames);
        int start = Math.Max(0, flipStartFrame), middle = start + span / 2, end = start + span;
        if (middle <= start || !FitsWindow(start, end)) return false;

        if (FindCard(doc, frontLayerId) is not { } front || !CanMove(doc, frontLayerId)) return false;
        if (FindCard(doc, backLayerId) is null || !CanMove(doc, backLayerId)) return false;

        // Both faces turn about the same crease, so the back page lands on the front page's rectangle.
        double baseX = front.Transform.Center.X, baseY = front.Transform.Center.Y;
        double width = front.Transform.Size.Width, height = front.Transform.Size.Height;
        int firstHalf = middle - start, secondHalf = end - middle;
        int frontSamples = Math.Min(FlipSamples, Math.Max(1, firstHalf - 1));
        int backSamples = Math.Min(FlipSamples, Math.Max(1, secondHalf - 1));

        return TryCommit(doc, "ComicPageFlip", draft =>
        {
            PrepareTimeline(draft, end);
            // A hidden back face would turn the page into nothing.
            draft.Snapshot.Manifest.Layers.First(candidate => candidate.Id == backLayerId).IsVisible = true;
            PrepareTrack(draft, frontLayerId, start, end, PageProperties);
            PrepareTrack(draft, backLayerId, start, end, PageProperties);

            // First half: the front face turns away from the lens, all the way to edge-on.
            for (int sample = 0; sample <= frontSamples; sample++)
            {
                double progress = sample / (double)frontSamples;
                double eased = SmoothStep(progress);
                double focus = 1.0 - PageFocusDip * eased;
                double slide = width * PageSlideFraction * eased;
                double lift = height * PageLiftFraction * eased;
                Require(draft.SetAnimationKeys(frontLayerId, FrameAt(start, firstHalf, progress),
                    new Dictionary<AnimationProperty, double>
                    {
                        [AnimationProperty.RotateY] = TrackYawLimit * eased,
                        [AnimationProperty.RotateX] = PageSlantDeg * eased,
                        [AnimationProperty.Perspective] = DefaultPerspective * focus,
                        [AnimationProperty.PositionX] = baseX - slide,
                        [AnimationProperty.PositionY] = baseY - lift,
                    }, "smooth"), "comic page flip");
            }

            // Second half: the back face takes over edge-on and unfolds to square-on on the last
            // frame inside the clip, so the page lands exactly on its resting placement.
            for (int sample = 0; sample <= backSamples; sample++)
            {
                double progress = sample / (double)backSamples;
                double eased = SmoothStep(progress);
                double fold = 1.0 - eased;
                double focus = 1.0 - PageFocusDip * fold;
                double slide = width * PageSlideFraction * fold;
                double lift = height * PageLiftFraction * fold;
                Require(draft.SetAnimationKeys(backLayerId, FrameInside(middle, secondHalf, progress),
                    new Dictionary<AnimationProperty, double>
                    {
                        [AnimationProperty.RotateY] = TrackYawLimit * fold,
                        [AnimationProperty.RotateX] = PageSlantDeg * fold,
                        [AnimationProperty.Perspective] = DefaultPerspective * focus,
                        [AnimationProperty.PositionX] = baseX - slide,
                        [AnimationProperty.PositionY] = baseY - lift,
                    }, "smooth"), "comic page flip");
            }

            // The exact seam: a held opacity cut on one frame, so no frame shows both pages at once.
            WriteOpacity(draft, frontLayerId, start, middle, back: false);
            WriteOpacity(draft, backLayerId, start, middle, back: true);
        });
    }

    /// <summary>
    /// The opacity side of the seam: the face that owns the first half holds a full (or empty) plate up
    /// to <c>middle - 1</c> and cuts on <c>middle</c>; the other face does the mirror image.
    /// </summary>
    private static void WriteOpacity(EditorDocument draft, Guid layerId, int start, int middle, bool back)
    {
        double before = back ? 0.0 : 1.0, after = back ? 1.0 : 0.0;
        Require(draft.SetAnimationKeys(layerId, start,
            new Dictionary<AnimationProperty, double> { [AnimationProperty.Opacity] = before }, "hold"), "comic page flip");
        if (middle - 1 > start)
        {
            Require(draft.SetAnimationKeys(layerId, middle - 1,
                new Dictionary<AnimationProperty, double> { [AnimationProperty.Opacity] = before }, "hold"), "comic page flip");
        }
        Require(draft.SetAnimationKeys(layerId, middle,
            new Dictionary<AnimationProperty, double> { [AnimationProperty.Opacity] = after }, "hold"), "comic page flip");
    }

    // --- Shared validation and plumbing ---

    private static bool IsUsableTilt(double degrees) =>
        double.IsFinite(degrees) && Math.Abs(degrees) >= MinTiltDeg && Math.Abs(degrees) <= MaxTiltDeg;

    private static bool IsUsablePerspective(double perspective) =>
        double.IsFinite(perspective) && perspective is >= MinPerspective and <= MaxPerspective;

    /// <summary>A half-open window of at least two frames that the timeline can hold.</summary>
    private static bool FitsWindow(int startFrame, int endFrame) =>
        startFrame >= 0 && endFrame > startFrame && endFrame - startFrame >= MinimumSpanFrames
        && endFrame <= ProjectTimeline.MaxFrames;

    /// <summary>The last frame of a <c>[start, start + span)</c> window for a 0–1 progress.</summary>
    private static int FrameInside(int start, int span, double progress) =>
        start + (int)Math.Round((span - 1) * progress, MidpointRounding.AwayFromZero);

    /// <summary>
    /// A frame of the first half, where <paramref name="length"/> counts the frames up to and including
    /// the seam, so a progress of 1 lands exactly on it.
    /// </summary>
    private static int FrameAt(int start, int length, double progress) =>
        start + (int)Math.Round(length * progress, MidpointRounding.AwayFromZero);

    private static double SmoothStep(double progress) => progress * progress * (3.0 - 2.0 * progress);

    /// <summary>A plain pixel layer: no group, no adjustment layer, real pixels, valid bounds.</summary>
    private static ProjectLayerRecord? FindCard(EditorDocument document, Guid layerId)
    {
        if (layerId == Guid.Empty) return null;
        return document.Snapshot.Manifest.Layers.FirstOrDefault(layer => layer.Id == layerId
            && !layer.IsGroupOrFalse && layer.Adjustment is null && layer.ImageFile is not null
            && layer.Transform.IsValid);
    }

    private static bool CanMove(EditorDocument document, Guid layerId) =>
        document.CanEditLayer(layerId, LayerLocks.Position) && document.CanEditLayer(layerId, LayerLocks.None);

    /// <summary>
    /// Resolves the carousel's cards, rejecting anything the move cannot orbit: a short or oversized
    /// list, a duplicate or empty id, a missing layer, a group or adjustment layer, an empty placement
    /// and a layer whose position is locked.
    /// </summary>
    private static bool TryCollectOrbit(EditorDocument document, IReadOnlyList<Guid> layerIds, out List<Guid> cards)
    {
        cards = [];
        if (layerIds is null || layerIds.Count is < MinCarouselLayers or > MaxCarouselLayers) return false;

        var seen = new HashSet<Guid>();
        foreach (var layerId in layerIds)
        {
            if (layerId == Guid.Empty || !seen.Add(layerId)) return false;
            if (FindCard(document, layerId) is null || !CanMove(document, layerId)) return false;
            cards.Add(layerId);
        }
        return true;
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

    /// <summary>Aborts the draft when the document refuses a keyframe, so nothing is half-written.</summary>
    private static void Require(bool applied, string operation)
    {
        if (!applied) throw new InvalidOperationException($"The {operation} preset could not write its animation.");
    }

    /// <summary>Creates the timeline if needed and grows it so <paramref name="endExclusive"/> fits.</summary>
    private static void PrepareTimeline(EditorDocument draft, int endExclusive)
    {
        var timeline = draft.Snapshot.Manifest.Timeline;
        int framesPerSecond = timeline?.FramesPerSecond ?? FallbackFramesPerSecond;
        int duration = Math.Min(Math.Max(timeline?.DurationFrames ?? FallbackDurationFrames, endExclusive), ProjectTimeline.MaxFrames);
        Require(draft.SetAnimationSettings(duration, framesPerSecond, timeline?.Loop ?? true), "3D showcase");
    }

    /// <summary>
    /// Owns a layer's window before writing keys: extends an existing clip so the move stays visible,
    /// then drops that layer's old keys on the touched properties inside the window so the preset's
    /// curve replaces them rather than fighting them.
    /// </summary>
    private static void PrepareTrack(
        EditorDocument draft, Guid layerId, int startFrame, int endExclusive, params AnimationProperty[] properties)
    {
        var timeline = draft.Snapshot.Manifest.Timeline;
        var track = timeline?.Tracks.FirstOrDefault(candidate => candidate.LayerId == layerId);
        if (track is null || timeline is null) return;

        int clipIn = Math.Min(track.InFrame, startFrame);
        int clipOut = Math.Min(timeline.DurationFrames, Math.Max(track.OutFrame, endExclusive));
        if (clipIn != track.InFrame || clipOut != track.OutFrame)
        {
            Require(draft.SetAnimationClip(layerId, clipIn, clipOut), "3D showcase");
            // SetAnimationClip publishes a cloned timeline, so the old track is stale now.
            track = draft.Snapshot.Manifest.Timeline?.Tracks.FirstOrDefault(candidate => candidate.LayerId == layerId);
            if (track is null) return;
        }

        int offset = track.ContentOffsetFrames is { } contentOffset ? contentOffset - track.InFrame : 0;
        int first = startFrame + offset, last = endExclusive - 1 + offset;
        foreach (var property in properties)
            track.Keys(property).RemoveAll(key => key.Frame >= first && key.Frame <= last);
    }
}
