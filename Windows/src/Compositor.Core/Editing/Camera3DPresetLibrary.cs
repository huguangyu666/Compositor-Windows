namespace Compositor.Core;

/// <summary>
/// After-Effects-grade 3D camera moves built from the timeline's native transform and
/// three-dimensional perspective tracks. Every plane is a flat card at a pinhole depth
/// (0.3 foreground, 1.0 the focal plane, 2.5 distant background). A camera that travels
/// <c>dz</c> along +Z magnifies that card by <c>depth / (depth - dz)</c>, so near cards grow
/// and sweep away from the canvas center much faster than distant ones — the real
/// <c>1 / (DepthZ - dz)</c> parallax — while a camera pan divides by depth in the same way.
/// <para>
/// Each preset opens one detached automation draft, writes all of its keyframes and optional
/// depth-of-field layers there, and publishes a single history step: one <c>Undo()</c> puts the
/// document back exactly as it was.
/// </para>
/// </summary>
public static class Camera3DPresetLibrary
{
    /// <summary>Curve samples per move: enough for a smooth ease without a wall of keyframes.</summary>
    private const int Samples = 4;

    /// <summary>The depth of the plane the camera focuses on (and orbits around).</summary>
    private const double FocalDepth = 1.0;

    private const double MinDepth = 0.05;
    private const double MaxDepth = 20.0;

    /// <summary>The renderer's fallback focal length, so a preset never has to write one.</summary>
    private const double DefaultPerspective = 900.0;

    /// <summary>One resolved camera plane: the layer, its depth, and the parallax weights for that depth.</summary>
    private readonly record struct Plane(Guid LayerId, double Depth, ProjectLayerRecord Layer)
    {
        public PointD Center => Layer.Transform.Center;

        public double Rotation => Layer.Transform.Rotation;

        /// <summary>Screen movement of a camera translation: 1 / depth (3.33 near, 0.4 far).</summary>
        public double DepthWeight => 1.0 / Depth;

        /// <summary>Signed sweep away from the focal plane: positive nearer than 1.0, negative farther.</summary>
        public double Parallax => DepthWeight - 1.0;
    }

    /// <summary>
    /// A real pinhole dolly push along +Z. Every plane magnifies by <c>DepthZ / (DepthZ - dz)</c>
    /// and its center is projected radially away from the canvas center by the same factor, so the
    /// foreground rushes past the lens while the background barely breathes. A gentle camera rise
    /// adds a depth-divided vertical drift, and (optionally) each plane more than 0.12 off the
    /// focal plane gets a masked <see cref="AdjustmentKind.GaussianBlur"/> whose radius grows with
    /// <c>|DepthZ - 1.0|</c> — depth of field.
    /// </summary>
    /// <param name="document">The open document; the preset publishes one undo step on it.</param>
    /// <param name="planes">Layer/depth pairs. 0.3 is close to the camera, 1.0 is focus, 2.5 is far.</param>
    /// <param name="startFrame">First frame of the push.</param>
    /// <param name="durationFrames">Length of the push in frames (at least 2).</param>
    /// <param name="dollyStrength">Forward travel; 0.35 is a confident push, larger is more aggressive.</param>
    /// <param name="enableDepthOfField">When true, out-of-focus planes get a masked Gaussian blur.</param>
    /// <returns>True when the document changed and the single undo step was committed.</returns>
    public static bool Apply3DDollyPush(
        EditorDocument document,
        IReadOnlyList<(Guid LayerId, double DepthZ)> planes,
        int startFrame,
        int durationFrames = 48,
        double dollyStrength = 0.35,
        bool enableDepthOfField = true)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!IsUsableDuration(durationFrames) || !double.IsFinite(dollyStrength) || dollyStrength is <= 0 or > 1.5) return false;
        if (!TryCollectPlanes(document, planes, out var cards)) return false;

        int span = Span(durationFrames);
        int start = Math.Max(0, startFrame);
        int end = start + span;
        if (!Fits(start, end)) return false;

        // The lens can never reach the nearest card: cap the travel so the largest magnification
        // stays at 1 / (1 - 0.55) = 2.22x, and the pinhole math never divides by zero.
        double nearDepth = cards[0].Depth;
        double travel = Math.Min(Math.Clamp(dollyStrength, 0.02, 0.9) * 0.6, 0.55 * nearDepth);
        if (!(travel > 0)) return false;

        var manifest = document.Snapshot.Manifest;
        double centerX = manifest.Width * 0.5, centerY = manifest.Height * 0.5;
        double rise = Math.Clamp(Math.Min(manifest.Width, manifest.Height) * 0.06 * dollyStrength, 1.0, 400.0);

        return TryCommit(document, "DollyPush3D", draft =>
        {
            PrepareTimeline(draft, end + 1);
            foreach (var card in cards)
            {
                PrepareTrack(draft, card.LayerId, start, end + 1,
                    AnimationProperty.PositionX, AnimationProperty.PositionY,
                    AnimationProperty.ScaleX, AnimationProperty.ScaleY);

                for (int sample = 0; sample <= Samples; sample++)
                {
                    int frame = FrameAt(start, span, sample);
                    double eased = SmoothStep(sample / (double)Samples);
                    double magnification = card.Depth / (card.Depth - travel * eased);
                    double x = centerX + (card.Center.X - centerX) * magnification;
                    double y = centerY + (card.Center.Y - centerY) * magnification
                        + rise * card.DepthWeight * eased;
                    Require(draft.SetAnimationKeys(card.LayerId, frame, new Dictionary<AnimationProperty, double>
                    {
                        [AnimationProperty.PositionX] = x,
                        [AnimationProperty.PositionY] = y,
                        [AnimationProperty.ScaleX] = magnification,
                        [AnimationProperty.ScaleY] = magnification,
                    }, "smooth"), "DollyPush3D");
                }
            }

            if (enableDepthOfField) AddDepthOfField(draft, cards, start, end + 1);
        });
    }

    /// <summary>
    /// A smooth 3D camera arc around the focal plane. The camera translates sideways along the
    /// arc, so the screen sweep of each plane is <c>parallaxPx * (1 / DepthZ - 1)</c> relative to
    /// the focal plane: foreground cards (<c>DepthZ &lt; 1.0</c>) sweep one way while background
    /// cards (<c>DepthZ &gt; 1.0</c>) sweep the other, and the focal plane stays pinned. A slight
    /// per-plane yaw, roll and scale breathe with the arc so the move reads as a lens orbit rather
    /// than a slide.
    /// </summary>
    /// <param name="document">The open document; the preset publishes one undo step on it.</param>
    /// <param name="planes">Layer/depth pairs; the focal plane is depth 1.0.</param>
    /// <param name="startFrame">First frame of the orbit.</param>
    /// <param name="durationFrames">Length of the orbit in frames (at least 2).</param>
    /// <param name="orbitDegrees">Total yaw the camera travels through the arc, in degrees.</param>
    /// <param name="parallaxPx">Sideways sweep of the focal-plane parallax unit, in pixels.</param>
    /// <returns>True when the document changed and the single undo step was committed.</returns>
    public static bool Apply3DCameraOrbit(
        EditorDocument document,
        IReadOnlyList<(Guid LayerId, double DepthZ)> planes,
        int startFrame,
        int durationFrames = 60,
        double orbitDegrees = 18.0,
        double parallaxPx = 110.0)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!IsUsableDuration(durationFrames) || !double.IsFinite(orbitDegrees)
            || Math.Abs(orbitDegrees) is < 0.1 or > 85
            || !double.IsFinite(parallaxPx) || parallaxPx <= 0) return false;
        if (!TryCollectPlanes(document, planes, out var cards)) return false;

        var manifest = document.Snapshot.Manifest;
        double sweep = Math.Min(parallaxPx, manifest.Width * 0.75);
        if (!(sweep > 0)) return false;

        int span = Span(durationFrames);
        int start = Math.Max(0, startFrame);
        int end = start + span;
        if (!Fits(start, end)) return false;

        double roll = orbitDegrees * 0.06;
        double yaw = orbitDegrees * 0.25;

        return TryCommit(document, "CameraOrbit3D", draft =>
        {
            PrepareTimeline(draft, end + 1);
            foreach (var card in cards)
            {
                PrepareTrack(draft, card.LayerId, start, end + 1,
                    AnimationProperty.PositionX, AnimationProperty.ScaleX, AnimationProperty.ScaleY,
                    AnimationProperty.Rotation, AnimationProperty.RotateY);

                for (int sample = 0; sample <= Samples; sample++)
                {
                    int frame = FrameAt(start, span, sample);
                    double arc = 2.0 * SmoothStep(sample / (double)Samples) - 1.0; // -1 .. +1
                    double breath = Math.Abs(arc);
                    double magnification = 1.0 + 0.02 * breath * card.Parallax;
                    double x = card.Center.X + sweep * card.Parallax * arc;
                    Require(draft.SetAnimationKeys(card.LayerId, frame, new Dictionary<AnimationProperty, double>
                    {
                        [AnimationProperty.PositionX] = x,
                        [AnimationProperty.ScaleX] = magnification,
                        [AnimationProperty.ScaleY] = magnification,
                        [AnimationProperty.Rotation] = card.Rotation + roll * arc,
                        [AnimationProperty.RotateY] = Math.Clamp(yaw * card.Parallax * arc, -85, 85),
                    }, "smooth"), "CameraOrbit3D");
                }
            }
        });
    }

    /// <summary>
    /// An AE-style 3D Dutch-angle whip-tilt that slams into <paramref name="impactFrame"/> and
    /// settles. The camera accelerates through the whip (quadratic ease-in), punches forward by
    /// <paramref name="punchDepth"/> into the impact, holds for two frames, then eases out to a
    /// residual Dutch angle and a slightly closer resting position. Position, magnification and
    /// perspective pitch are all depth-stratified, so the foreground whips past the background.
    /// </summary>
    /// <param name="document">The open document; the preset publishes one undo step on it.</param>
    /// <param name="planes">Layer/depth pairs; the focal plane is depth 1.0.</param>
    /// <param name="impactFrame">The frame the whip lands on.</param>
    /// <param name="durationFrames">Length of the whip in frames; the settle lasts half of it.</param>
    /// <param name="tiltDegrees">Peak camera roll (Dutch angle) at the impact.</param>
    /// <param name="punchDepth">Forward camera travel at the impact, in depth units.</param>
    /// <returns>True when the document changed and the single undo step was committed.</returns>
    public static bool Apply3DWhipTilt(
        EditorDocument document,
        IReadOnlyList<(Guid LayerId, double DepthZ)> planes,
        int impactFrame,
        int durationFrames = 24,
        double tiltDegrees = 12.0,
        double punchDepth = 0.25)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!IsUsableDuration(durationFrames) || !double.IsFinite(tiltDegrees) || tiltDegrees is < 0.5 or > 45
            || !double.IsFinite(punchDepth) || punchDepth is < 0.02 or > 0.9) return false;
        if (!TryCollectPlanes(document, planes, out var cards)) return false;

        int span = Span(durationFrames);
        int impact = Math.Max(0, impactFrame);
        int start = Math.Max(0, impact - span);
        int holdEnd = impact + Math.Max(1, span / 12);
        int settleEnd = impact + Math.Max(4, span / 2);
        if (!Fits(start, settleEnd)) return false;

        double nearDepth = cards[0].Depth;
        double travel = Math.Min(punchDepth, 0.45 * nearDepth);
        if (!(travel > 0)) return false;

        var manifest = document.Snapshot.Manifest;
        double centerX = manifest.Width * 0.5, centerY = manifest.Height * 0.5;
        double pan = Math.Clamp(Math.Min(manifest.Width, manifest.Height) * 0.03 * (tiltDegrees / 12.0), 1.0, 600.0);

        var frames = new SortedSet<int> { start, impact, holdEnd, settleEnd };
        if (impact > start) frames.Add(start + (impact - start) / 2);
        if (settleEnd > holdEnd) frames.Add(holdEnd + (settleEnd - holdEnd) / 2);

        return TryCommit(document, "WhipTilt3D", draft =>
        {
            PrepareTimeline(draft, settleEnd + 1);
            foreach (var card in cards)
            {
                PrepareTrack(draft, card.LayerId, start, settleEnd + 1,
                    AnimationProperty.PositionX, AnimationProperty.PositionY,
                    AnimationProperty.ScaleX, AnimationProperty.ScaleY,
                    AnimationProperty.Rotation, AnimationProperty.RotateX);

                foreach (int frame in frames)
                {
                    var state = WhipState(frame, start, impact, holdEnd, settleEnd, tiltDegrees, travel);
                    double magnification = card.Depth / (card.Depth - state.Distance);
                    double x = centerX + (card.Center.X - centerX) * magnification
                        + pan * card.Parallax * state.Pan;
                    double y = centerY + (card.Center.Y - centerY) * magnification;
                    Require(draft.SetAnimationKeys(card.LayerId, frame, new Dictionary<AnimationProperty, double>
                    {
                        [AnimationProperty.PositionX] = x,
                        [AnimationProperty.PositionY] = y,
                        [AnimationProperty.ScaleX] = magnification,
                        [AnimationProperty.ScaleY] = magnification,
                        [AnimationProperty.Rotation] = card.Rotation + state.Tilt,
                        [AnimationProperty.RotateX] = Math.Clamp(state.Tilt * 0.35, -85, 85),
                    }, "smooth"), "WhipTilt3D");
                }
            }
        });
    }

    /// <summary>
    /// A true 3D card flip. The front face squashes along X (or Y) from 1.0 to 0.02 while it yaws
    /// through 76 degrees and the lens breathes shorter, dims to 0.85 as it turns away from the
    /// light (the shadow fade), then snaps to zero opacity at the midpoint. The back face — which
    /// is made visible so the reveal has something to show — appears edge-on at the midpoint and
    /// unfolds to full size with an ease-out-back overshoot settle.
    /// </summary>
    /// <param name="document">The open document; the preset publishes one undo step on it.</param>
    /// <param name="frontLayerId">The face visible before the midpoint.</param>
    /// <param name="backLayerId">The face revealed after the midpoint; omit for a card that simply turns edge-on.</param>
    /// <param name="startFrame">First frame of the flip.</param>
    /// <param name="durationFrames">Length of the flip in frames (at least 2).</param>
    /// <param name="horizontal">True flips around the Y axis (X squash), false around the X axis.</param>
    /// <returns>True when the document changed and the single undo step was committed.</returns>
    public static bool Apply3DCardFlip(
        EditorDocument document,
        Guid frontLayerId,
        Guid? backLayerId,
        int startFrame,
        int durationFrames = 24,
        bool horizontal = true)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!IsUsableDuration(durationFrames) || backLayerId == frontLayerId) return false;

        if (FindCardLayer(document, frontLayerId) is not { } front
            || !document.CanEditLayer(frontLayerId, LayerLocks.Position)
            || !document.CanEditLayer(frontLayerId, LayerLocks.None)) return false;

        ProjectLayerRecord? back = null;
        if (backLayerId is { } backId)
        {
            if (FindCardLayer(document, backId) is not { } found
                || !document.CanEditLayer(backId, LayerLocks.Position)
                || !document.CanEditLayer(backId, LayerLocks.None)) return false;
            back = found;
        }

        int span = Span(durationFrames);
        int start = Math.Max(0, startFrame);
        int middle = start + span / 2;
        int end = start + span;
        if (middle <= start || !Fits(start, end)) return false;

        AnimationProperty[] properties = horizontal
            ? [AnimationProperty.ScaleX, AnimationProperty.RotateY, AnimationProperty.Perspective, AnimationProperty.Opacity]
            : [AnimationProperty.ScaleY, AnimationProperty.RotateX, AnimationProperty.Perspective, AnimationProperty.Opacity];
        AnimationProperty squash = horizontal ? AnimationProperty.ScaleX : AnimationProperty.ScaleY;
        AnimationProperty tilt = horizontal ? AnimationProperty.RotateY : AnimationProperty.RotateX;
        ProjectLayerRecord? backFace = back;

        return TryCommit(document, "CardFlip3D",
            draft => FlipCard(draft, front, backFace, start, middle, end, squash, tilt, properties));
    }

    /// <summary>Writes both faces of the flip: front squash and snap, then the back face unfolding.</summary>
    private static void FlipCard(
        EditorDocument draft,
        ProjectLayerRecord front,
        ProjectLayerRecord? back,
        int start,
        int middle,
        int end,
        AnimationProperty squash,
        AnimationProperty tilt,
        AnimationProperty[] properties)
    {
        PrepareTimeline(draft, end + 1);
        PrepareTrack(draft, front.Id, start, end + 1, properties);

        // A revealed back face that is hidden would flip the card into nothing.
        if (back is not null)
        {
            Guid backLayer = back.Id;
            draft.Snapshot.Manifest.Layers.First(candidate => candidate.Id == backLayer).IsVisible = true;
            PrepareTrack(draft, backLayer, start, end + 1, properties);
        }

        // Front half: the card turns edge-on, darkens as it leaves the light, and vanishes.
        for (int sample = 0; sample <= Samples; sample++)
        {
            int frame = FrameAt(start, middle - start, sample);
            double progress = sample / (double)Samples;
            double squashFactor = Math.Max(0.02, Math.Cos(progress * Math.PI * 0.5));
            Require(draft.SetAnimationKeys(front.Id, frame, new Dictionary<AnimationProperty, double>
            {
                [squash] = squashFactor,
                [tilt] = 76.0 * progress,
                [AnimationProperty.Perspective] = DefaultPerspective - 140.0 * progress,
                [AnimationProperty.Opacity] = 1.0 - 0.15 * progress,
            }, "smooth"), "CardFlip3D");
        }

        // Snap exactly on the seam: hold the dimmed face for one frame, then cut it away.
        if (middle - 1 > start)
        {
            Require(draft.SetAnimationKeys(front.Id, middle - 1,
                new Dictionary<AnimationProperty, double> { [AnimationProperty.Opacity] = 0.85 }, "hold"), "CardFlip3D");
        }
        Require(draft.SetAnimationKeys(front.Id, middle,
            new Dictionary<AnimationProperty, double> { [AnimationProperty.Opacity] = 0.0 }, "hold"), "CardFlip3D");

        if (back is null) return;

        // The back face is hidden through the first half, then appears edge-on and opens up.
        Require(draft.SetAnimationKeys(back.Id, start,
            new Dictionary<AnimationProperty, double> { [AnimationProperty.Opacity] = 0.0 }, "hold"), "CardFlip3D");
        Require(draft.SetAnimationKeys(back.Id, middle,
            new Dictionary<AnimationProperty, double> { [AnimationProperty.Opacity] = 1.0 }, "hold"), "CardFlip3D");

        for (int sample = 0; sample <= Samples; sample++)
        {
            int frame = FrameAt(middle, end - middle, sample);
            double progress = sample / (double)Samples;
            double unfold = 0.02 + 0.98 * EaseOutBack(progress);
            Require(draft.SetAnimationKeys(back.Id, frame, new Dictionary<AnimationProperty, double>
            {
                [squash] = unfold,
                [tilt] = 76.0 * (1.0 - progress),
                [AnimationProperty.Perspective] = DefaultPerspective - 140.0 * (1.0 - progress),
            }, "smooth"), "CardFlip3D");
        }
    }

    // --- Shared validation and plumbing ---

    private static bool IsUsableDuration(int durationFrames) => durationFrames >= 2;

    private static int Span(int durationFrames) => Math.Clamp(durationFrames, 2, 1200);

    private static bool Fits(int startFrame, int endFrame) =>
        startFrame >= 0 && endFrame >= startFrame && (long)endFrame + 1 <= ProjectTimeline.MaxFrames;

    private static int FrameAt(int start, int span, int index) =>
        start + (int)Math.Round(span * (index / (double)Samples), MidpointRounding.AwayFromZero);

    private static double SmoothStep(double progress) => progress * progress * (3 - 2 * progress);

    /// <summary>ease-out-back: 0 at the start, overshoots past 1 near the end, settles exactly on 1.</summary>
    private static double EaseOutBack(double progress)
    {
        const double c1 = 1.70158, c3 = c1 + 1;
        double shifted = progress - 1;
        return 1 + c3 * shifted * shifted * shifted + c1 * shifted * shifted;
    }

    /// <summary>
    /// The whip's pan (in parallax units), camera roll and forward travel at a frame: an
    /// accelerating swing into the impact, a short hold, then an ease-out settle.
    /// </summary>
    private static (double Pan, double Tilt, double Distance) WhipState(
        int frame, int start, int impact, int holdEnd, int settleEnd, double tiltDegrees, double punchDistance)
    {
        if (frame <= impact)
        {
            double progress = impact > start ? (frame - start) / (double)(impact - start) : 1.0;
            double eased = progress * progress;
            return (-1.0 + 2.0 * eased, tiltDegrees * eased, punchDistance * eased);
        }
        if (frame <= holdEnd) return (1.0, tiltDegrees, punchDistance);
        double settle = settleEnd > holdEnd ? (frame - holdEnd) / (double)(settleEnd - holdEnd) : 1.0;
        double easedOut = 1.0 - (1.0 - settle) * (1.0 - settle);
        return (1.0 - 0.45 * easedOut, tiltDegrees * (1.0 - 0.65 * easedOut), punchDistance * (1.0 - 0.65 * easedOut));
    }

    /// <summary>
    /// Resolves layer/depth pairs, rejecting anything the preset cannot animate: empty or
    /// oversized lists, non-finite or out-of-range depths, duplicate or missing layers, groups,
    /// adjustment layers, layers without pixels, invalid placements and locked positions.
    /// </summary>
    private static bool TryCollectPlanes(
        EditorDocument document,
        IReadOnlyList<(Guid LayerId, double DepthZ)> planes,
        out List<Plane> cards)
    {
        cards = [];
        if (planes is null || planes.Count is < 1 or > 64) return false;

        var seen = new HashSet<Guid>();
        foreach (var (layerId, depthZ) in planes)
        {
            if (!double.IsFinite(depthZ) || depthZ < MinDepth || depthZ > MaxDepth) return false;
            if (layerId == Guid.Empty || !seen.Add(layerId)) return false;

            var layer = document.Snapshot.Manifest.Layers.FirstOrDefault(candidate => candidate.Id == layerId);
            if (layer is null || layer.IsGroupOrFalse || layer.Adjustment is not null || layer.ImageFile is null
                || !layer.Transform.IsValid || !document.CanEditLayer(layerId, LayerLocks.Position)) return false;

            cards.Add(new Plane(layerId, depthZ, layer));
        }
        cards.Sort(static (left, right) => left.Depth.CompareTo(right.Depth));
        return true;
    }

    /// <summary>A pixel layer a flip can turn over; groups, adjustments and empty placements are out.</summary>
    private static ProjectLayerRecord? FindCardLayer(EditorDocument document, Guid layerId) =>
        document.Snapshot.Manifest.Layers.FirstOrDefault(layer => layer.Id == layerId
            && !layer.IsGroupOrFalse && layer.Adjustment is null && layer.ImageFile is not null
            && layer.Transform.IsValid);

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
        int frameRate = timeline?.FramesPerSecond ?? 30;
        int duration = Math.Max(timeline?.DurationFrames ?? 120, endExclusive);
        Require(draft.SetAnimationSettings(duration, frameRate, timeline?.Loop ?? true), "3D camera");
    }

    /// <summary>
    /// Owns a layer's window before writing keys: extends an existing clip so the move stays
    /// visible, then drops that layer's old keys on the touched properties inside the window so the
    /// preset's curve replaces them rather than fighting them.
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
            Require(draft.SetAnimationClip(layerId, clipIn, clipOut), "3D camera");
            // SetAnimationClip publishes a cloned timeline, so the old track is stale now.
            track = draft.Snapshot.Manifest.Timeline?.Tracks.FirstOrDefault(candidate => candidate.LayerId == layerId);
            if (track is null) return;
        }

        int offset = track.ContentOffsetFrames is { } contentOffset ? contentOffset - track.InFrame : 0;
        int first = startFrame + offset, last = endExclusive - 1 + offset;
        foreach (var property in properties)
            track.Keys(property).RemoveAll(key => key.Frame >= first && key.Frame <= last);
    }

    /// <summary>
    /// Adds a masked Gaussian blur over every plane that sits away from the focal plane, with the
    /// radius growing with the defocus distance (<c>|DepthZ - 1.0|</c>).
    /// </summary>
    private static void AddDepthOfField(EditorDocument draft, IReadOnlyList<Plane> cards, int inFrame, int outFrame)
    {
        var manifest = draft.Snapshot.Manifest;
        Guid? previousActive = manifest.ActiveLayerId;
        double shortestSide = Math.Min(manifest.Width, manifest.Height);

        foreach (var card in cards)
        {
            double defocus = Math.Abs(card.Depth - FocalDepth);
            if (defocus <= 0.12) continue;

            manifest.ActiveLayerId = card.LayerId;
            var layer = draft.AddAdjustment(AdjustmentKind.GaussianBlur);
            layer.Name = "Depth of Field - " + card.Layer.Name;
            layer.MaskSourceId = card.LayerId;

            double radius = Math.Clamp(shortestSide * 0.006 + defocus * 9.0, 1.0, 30.0);
            Require(draft.MutateAdjustment(layer.Id, adjustment => adjustment.BlurRadius = radius), "DepthOfField3D");
            Require(draft.SetAnimationClip(layer.Id, inFrame, outFrame), "DepthOfField3D");
        }

        manifest.ActiveLayerId = previousActive;
    }
}
