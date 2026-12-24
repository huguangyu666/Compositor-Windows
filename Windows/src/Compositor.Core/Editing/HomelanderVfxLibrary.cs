namespace Compositor.Core;

/// <summary>
/// 1:1 reusable graphic-novel &amp; pop-art VFX primitives distilled directly from the full 27-second
/// reference Homelander MV (<c>reference-opening.mp4</c>), enabling AI directors (DeepSeek) and
/// editors to replicate every signature visual beat in a single undoable call:
/// <list type="number">
///   <item><see cref="ApplyPerspectiveSunburstFloor"/> (00:05–00:06.5): 3D horizon red/white perspective sunburst floor.</item>
///   <item><see cref="ApplySlantedCrimsonBars"/> (00:08–00:10): Opposite-angled top &amp; bottom crimson framing bars with slam-in animation.</item>
///   <item><see cref="ApplyCrimsonStripeBackdrop"/> (00:13.5–00:14.5): Giant tilted crimson &amp; paper-white shutter pillars.</item>
///   <item><see cref="ApplyCrimsonSilhouetteFlood"/> (00:15–00:17): Crimson silhouette backdrop erupting into a full-screen blood flood.</item>
///   <item><see cref="Apply3DPerspectiveTitleCard"/> (00:19–00:20): 3D perspective-tilted crimson impact title card (e.g. "THE" / "BOYS") over pitch black.</item>
///   <item><see cref="ApplyJaggedLightningSplit"/> (00:22–00:22.5): Jagged crimson lightning fissure splitting shadow-black left vs stark-white right.</item>
///   <item><see cref="ApplyDualLaserEyes"/> (00:25.5–00:26): Synchronized dual crimson laser-eye flares on a dark silhouette.</item>
/// </list>
/// <para>
/// Every preset is one undoable automation step and applies strict, exception-free argument
/// handling. A frame range outside the timeline, a span too short for the animation, a missing
/// layer, or a canvas whose generated layers cannot fit the document pixel budget is rejected
/// with <see langword="null"/> (or <see langword="false"/>) and leaves the document untouched;
/// numeric parameters that are NaN or infinite fall back to their documented defaults instead of
/// poisoning the pixels. Layers clip strictly inside <c>[startFrame, endFrame)</c>, so a preset
/// never bleeds onto a neighboring frame, and the same arguments always produce the same pixels.
/// </para>
/// </summary>
public static class HomelanderVfxLibrary
{
    private const int DefaultFps = 30;
    private const int DefaultDuration = 180;

    /// <summary>Longest title-card layer name kept before the caption is trimmed.</summary>
    private const int MaxTitleNameLength = 48;

    private static double EaseOutExpo(double t) => t >= 1 ? 1 : 1 - Math.Pow(2, -9 * Math.Clamp(t, 0, 1));

    /// <summary>
    /// 00:05.0–00:06.5: 3D perspective red/white sunburst rays radiating from a vanishing point on the
    /// upper horizon over a stark dark sky — ready for a cobalt-outlined hero standing at the apex.
    /// </summary>
    /// <param name="doc">Document to edit; the whole preset lands on one undo step.</param>
    /// <param name="startFrame">First frame the layer is visible on; must be 0 or later.</param>
    /// <param name="endFrame">Frame the clip ends before. The clip is <c>[startFrame, endFrame)</c>,
    /// so it must be at least two frames long and no larger than <see cref="ProjectTimeline.MaxFrames"/>.</param>
    /// <param name="horizonY">Vanishing point as a fraction of the canvas height, clamped to 0.08–0.55;
    /// a NaN or infinite value falls back to 0.24.</param>
    /// <param name="rays">Number of alternating red and white rays, clamped to 6–32.</param>
    /// <returns>The created layer, or <see langword="null"/> when the range, the canvas or the
    /// document pixel budget rejects the preset.</returns>
    public static ProjectLayerRecord? ApplyPerspectiveSunburstFloor(
        EditorDocument doc,
        int startFrame,
        int endFrame,
        double horizonY = 0.24,
        int rays = 14)
    {
        if (!ValidClip(startFrame, endFrame, 2) || !FitsBudget(doc, 1)) return null;
        int w = doc.Snapshot.Manifest.Width, h = doc.Snapshot.Manifest.Height;
        int fps = doc.Snapshot.Manifest.Timeline?.FramesPerSecond ?? DefaultFps;
        int dur = Math.Max(doc.Snapshot.Manifest.Timeline?.DurationFrames ?? DefaultDuration, endFrame);

        var surf = PerspectiveSunburstSurface(w, h, ClampFinite(horizonY, 0.08, 0.55, 0.24), Math.Clamp(rays, 6, 32));
        ProjectLayerRecord? created = null;
        bool ok = true;
        var edit = doc.PrepareAutomation(draft =>
        {
            ok &= draft.SetAnimationSettings(dur, fps, draft.Snapshot.Manifest.Timeline?.Loop ?? true);
            draft.Snapshot.Manifest.ActiveLayerId = null;
            created = draft.ImportImage(surf, "MV_PerspectiveSunburstFloor");
            ok &= draft.SetAnimationClip(created.Id, startFrame, endFrame);

            // Subtle dramatic dolly push toward the vanishing point
            ok &= draft.SetAnimationKeys(created.Id, startFrame, new Dictionary<AnimationProperty, double>
            {
                [AnimationProperty.ScaleX] = 1.0,
                [AnimationProperty.ScaleY] = 1.0,
            }, "smooth");
            ok &= draft.SetAnimationKeys(created.Id, endFrame - 1, new Dictionary<AnimationProperty, double>
            {
                [AnimationProperty.ScaleX] = 1.16,
                [AnimationProperty.ScaleY] = 1.16,
            }, "linear");
        }, "MvPerspectiveSunburstFloor");
        return ok && edit.Commit() ? created : null;
    }

    /// <summary>
    /// 00:08.5–00:10.0: Iconic slanted crimson top &amp; bottom editorial framing bars that slam inward
    /// to compress B&amp;W manga close-ups or crowd silhouettes with magazine-cover tension.
    /// </summary>
    /// <param name="doc">Document to edit; the whole preset lands on one undo step.</param>
    /// <param name="startFrame">First frame the layer is visible on; must be 0 or later.</param>
    /// <param name="endFrame">Frame the clip ends before, giving the clip <c>[startFrame, endFrame)</c>;
    /// it must be at least two frames long and inside <see cref="ProjectTimeline.MaxFrames"/>.</param>
    /// <param name="barThicknessFrac">Bar height as a fraction of the canvas height, clamped to 0.05–0.28;
    /// a NaN or infinite value falls back to 0.13.</param>
    /// <param name="slantDeg">Slant of the bars in degrees, clamped to -18–18; a NaN or infinite value
    /// falls back to -4.5.</param>
    /// <param name="animateSlam">Whether bars slam in over the first six frames, as in the reference cut.</param>
    /// <returns>The created layer, or <see langword="null"/> when the range, the canvas or the
    /// document pixel budget rejects the preset.</returns>
    public static ProjectLayerRecord? ApplySlantedCrimsonBars(
        EditorDocument doc,
        int startFrame,
        int endFrame,
        double barThicknessFrac = 0.13,
        double slantDeg = -4.5,
        bool animateSlam = true)
    {
        if (!ValidClip(startFrame, endFrame, 2) || !FitsBudget(doc, 1)) return null;
        int w = doc.Snapshot.Manifest.Width, h = doc.Snapshot.Manifest.Height;
        int fps = doc.Snapshot.Manifest.Timeline?.FramesPerSecond ?? DefaultFps;
        int dur = Math.Max(doc.Snapshot.Manifest.Timeline?.DurationFrames ?? DefaultDuration, endFrame);

        var surf = SlantedCrimsonBarsSurface(w, h, ClampFinite(barThicknessFrac, 0.05, 0.28, 0.13), ClampFinite(slantDeg, -18, 18, -4.5));
        ProjectLayerRecord? created = null;
        bool ok = true;
        var edit = doc.PrepareAutomation(draft =>
        {
            ok &= draft.SetAnimationSettings(dur, fps, draft.Snapshot.Manifest.Timeline?.Loop ?? true);
            draft.Snapshot.Manifest.ActiveLayerId = null;
            created = draft.ImportImage(surf, "MV_SlantedCrimsonBars");
            ok &= draft.SetAnimationClip(created.Id, startFrame, endFrame);

            if (animateSlam && endFrame - startFrame >= 6)
            {
                int slamEnd = Math.Min(endFrame - 1, startFrame + 5);
                for (int f = startFrame; f <= slamEnd; f++)
                {
                    double e = EaseOutExpo((f - startFrame) / (double)Math.Max(1, slamEnd - startFrame));
                    double scY = 1.38 - 0.38 * e;
                    ok &= draft.SetAnimationKeys(created.Id, f, new Dictionary<AnimationProperty, double>
                    {
                        [AnimationProperty.ScaleX] = 1.04,
                        [AnimationProperty.ScaleY] = scY,
                    }, "linear");
                }
            }
        }, "MvSlantedCrimsonBars");
        return ok && edit.Commit() ? created : null;
    }

    /// <summary>
    /// 00:13.5–00:14.5: Colossal tilted deep-crimson &amp; stark paper-white vertical shutter pillars
    /// sweeping behind or across the subject.
    /// </summary>
    /// <param name="doc">Document to edit; the whole preset lands on one undo step.</param>
    /// <param name="startFrame">First frame the layer is visible on; must be 0 or later.</param>
    /// <param name="endFrame">Frame the clip ends before, giving the clip <c>[startFrame, endFrame)</c>;
    /// it must be at least two frames long and inside <see cref="ProjectTimeline.MaxFrames"/>.</param>
    /// <param name="stripeCount">Number of alternating crimson and paper-white pillars, clamped to 3–12.</param>
    /// <param name="angleDeg">Tilt of the pillars in degrees, clamped to -35–35; a NaN or infinite value
    /// falls back to -13.</param>
    /// <returns>The created layer, or <see langword="null"/> when the range, the canvas or the
    /// document pixel budget rejects the preset.</returns>
    public static ProjectLayerRecord? ApplyCrimsonStripeBackdrop(
        EditorDocument doc,
        int startFrame,
        int endFrame,
        int stripeCount = 5,
        double angleDeg = -13.0)
    {
        if (!ValidClip(startFrame, endFrame, 2) || !FitsBudget(doc, 1)) return null;
        int w = doc.Snapshot.Manifest.Width, h = doc.Snapshot.Manifest.Height;
        int fps = doc.Snapshot.Manifest.Timeline?.FramesPerSecond ?? DefaultFps;
        int dur = Math.Max(doc.Snapshot.Manifest.Timeline?.DurationFrames ?? DefaultDuration, endFrame);

        var surf = CrimsonStripePillarsSurface(w, h, Math.Clamp(stripeCount, 3, 12), ClampFinite(angleDeg, -35, 35, -13.0));
        ProjectLayerRecord? created = null;
        bool ok = true;
        var edit = doc.PrepareAutomation(draft =>
        {
            ok &= draft.SetAnimationSettings(dur, fps, draft.Snapshot.Manifest.Timeline?.Loop ?? true);
            draft.Snapshot.Manifest.ActiveLayerId = null;
            created = draft.ImportImage(surf, "MV_CrimsonStripeBackdrop");
            ok &= draft.SetAnimationClip(created.Id, startFrame, endFrame);

            double cx = created.Transform.Center.X;
            ok &= draft.SetAnimationKeys(created.Id, startFrame, new Dictionary<AnimationProperty, double>
            {
                [AnimationProperty.PositionX] = cx - w * 0.06,
                [AnimationProperty.ScaleX] = 1.18,
                [AnimationProperty.ScaleY] = 1.18,
            }, "smooth");
            ok &= draft.SetAnimationKeys(created.Id, endFrame - 1, new Dictionary<AnimationProperty, double>
            {
                [AnimationProperty.PositionX] = cx + w * 0.06,
                [AnimationProperty.ScaleX] = 1.24,
                [AnimationProperty.ScaleY] = 1.24,
            }, "linear");
        }, "MvCrimsonStripeBackdrop");
        return ok && edit.Commit() ? created : null;
    }

    /// <summary>
    /// 00:15.0–00:17.0: Deep pitch-black void with an organic crimson aura erupting at
    /// <paramref name="floodFrame"/> into a complete full-screen blood-red flood.
    /// </summary>
    /// <param name="doc">Document to edit; the whole preset lands on one undo step.</param>
    /// <param name="startFrame">First frame the void is visible on; must be 0 or later.</param>
    /// <param name="floodFrame">Frame the blood flood starts on, at least three frames after
    /// <paramref name="startFrame"/> so the aura can pulse first.</param>
    /// <param name="endFrame">Frame every clip ends before, at least three frames after
    /// <paramref name="floodFrame"/> and inside <see cref="ProjectTimeline.MaxFrames"/>.</param>
    /// <returns>The blood-flood layer, or <see langword="null"/> when the three-frame handoffs, the
    /// canvas or the document pixel budget reject the preset.</returns>
    public static ProjectLayerRecord? ApplyCrimsonSilhouetteFlood(
        EditorDocument doc,
        int startFrame,
        int floodFrame,
        int endFrame)
    {
        if (startFrame < 0 || floodFrame < startFrame + 3L || endFrame < floodFrame + 3L
            || endFrame > ProjectTimeline.MaxFrames || !FitsBudget(doc, 3))
            return null;
        int w = doc.Snapshot.Manifest.Width, h = doc.Snapshot.Manifest.Height;
        int fps = doc.Snapshot.Manifest.Timeline?.FramesPerSecond ?? DefaultFps;
        int dur = Math.Max(doc.Snapshot.Manifest.Timeline?.DurationFrames ?? DefaultDuration, endFrame);

        var darkVoid = SolidSurface(w, h, 8, 5, 8, 255);
        var crimsonCore = GlowingCrimsonCoreSurface(w, h);
        var solidBlood = SolidSurface(w, h, 224, 12, 20, 255);

        ProjectLayerRecord? floodLayer = null;
        bool ok = true;
        var edit = doc.PrepareAutomation(draft =>
        {
            ok &= draft.SetAnimationSettings(dur, fps, draft.Snapshot.Manifest.Timeline?.Loop ?? true);
            draft.Snapshot.Manifest.ActiveLayerId = null;
            var voidLayer = draft.ImportImage(darkVoid, "MV_FloodDarkVoid");
            var coreLayer = draft.ImportImage(crimsonCore, "MV_FloodCrimsonAura");
            floodLayer = draft.ImportImage(solidBlood, "MV_FloodFullCrimson");

            ok &= draft.SetAnimationClip(voidLayer.Id, startFrame, endFrame);
            ok &= draft.SetAnimationClip(coreLayer.Id, startFrame, endFrame);
            ok &= draft.SetAnimationClip(floodLayer.Id, floodFrame, endFrame);

            // Aura pulses then expands explosively into the full-screen blood flood
            ok &= draft.SetAnimationKeys(coreLayer.Id, startFrame, new Dictionary<AnimationProperty, double>
            {
                [AnimationProperty.ScaleX] = 0.72,
                [AnimationProperty.ScaleY] = 0.72,
                [AnimationProperty.Opacity] = 0.85,
            }, "smooth");
            ok &= draft.SetAnimationKeys(coreLayer.Id, floodFrame, new Dictionary<AnimationProperty, double>
            {
                [AnimationProperty.ScaleX] = 1.65,
                [AnimationProperty.ScaleY] = 1.65,
                [AnimationProperty.Opacity] = 1.0,
            }, "linear");

            int rampEnd = Math.Min(endFrame - 1, floodFrame + 4);
            ok &= draft.SetAnimationKeys(floodLayer.Id, floodFrame, new Dictionary<AnimationProperty, double> { [AnimationProperty.Opacity] = 0.0 }, "linear");
            ok &= draft.SetAnimationKeys(floodLayer.Id, rampEnd, new Dictionary<AnimationProperty, double> { [AnimationProperty.Opacity] = 1.0 }, "linear");
        }, "MvCrimsonSilhouetteFlood");
        return ok && edit.Commit() ? floodLayer : null;
    }

    /// <summary>
    /// 00:19.0–00:20.0: 3D perspective-tilted crimson impact title card (e.g. <c>THE</c> / <c>BOYS</c>)
    /// slamming over a pitch-black void with true 3D <c>RotateX</c>/<c>RotateY</c> projection!
    /// </summary>
    /// <param name="doc">Document to edit; the whole preset lands on one undo step.</param>
    /// <param name="text">Caption to set, trimmed and upper-cased. Empty or whitespace-only text,
    /// and captions the text rasterizer cannot fit inside its surface limits, are rejected.</param>
    /// <param name="startFrame">First frame the card is visible on; must be 0 or later.</param>
    /// <param name="endFrame">Frame the clip ends before, giving the clip <c>[startFrame, endFrame)</c>;
    /// it must be at least three frames long and inside <see cref="ProjectTimeline.MaxFrames"/>.</param>
    /// <param name="rotateX">Peak X-axis tilt in degrees, clamped to -60–60; a NaN or infinite value
    /// falls back to 34.</param>
    /// <param name="rotateY">Peak Y-axis tilt in degrees, clamped to -60–60; a NaN or infinite value
    /// falls back to -22.</param>
    /// <param name="rotateZ">Peak in-plane rotation in degrees, clamped to -360–360; a NaN or infinite
    /// value falls back to -16.</param>
    /// <returns>The created title layer, or <see langword="null"/> when the text, the range, the canvas
    /// or the document pixel budget rejects the preset.</returns>
    public static ProjectLayerRecord? Apply3DPerspectiveTitleCard(
        EditorDocument doc,
        string text,
        int startFrame,
        int endFrame,
        double rotateX = 34.0,
        double rotateY = -22.0,
        double rotateZ = -16.0)
    {
        if (string.IsNullOrWhiteSpace(text) || !ValidClip(startFrame, endFrame, 3) || !FitsBudget(doc, 1))
            return null;
        int w = doc.Snapshot.Manifest.Width, h = doc.Snapshot.Manifest.Height;
        int fps = doc.Snapshot.Manifest.Timeline?.FramesPerSecond ?? DefaultFps;
        int dur = Math.Max(doc.Snapshot.Manifest.Timeline?.DurationFrames ?? DefaultDuration, endFrame);

        string caption = text.Trim().ToUpperInvariant();
        double tiltX = ClampFinite(rotateX, -60, 60, 34.0);
        double tiltY = ClampFinite(rotateY, -60, 60, -22.0);
        double tiltZ = ClampFinite(rotateZ, -360, 360, -16.0);

        var voidBg = SolidSurface(w, h, 5, 5, 7, 255);
        ProjectLayerRecord? titleLayer = null;
        bool ok = true;
        var edit = doc.PrepareAutomation(draft =>
        {
            ok &= draft.SetAnimationSettings(dur, fps, draft.Snapshot.Manifest.Timeline?.Loop ?? true);
            draft.Snapshot.Manifest.ActiveLayerId = null;
            var bg = draft.ImportImage(voidBg, "MV_3DTitleVoid");
            ok &= draft.SetAnimationClip(bg.Id, startFrame, endFrame);

            draft.Snapshot.Manifest.ActiveLayerId = null;
            titleLayer = draft.AddTextLayer(new LayerTextStyle
            {
                Content = caption,
                FontName = "Impact",
                FontSize = Math.Clamp(h * 0.34, 72, 280),
                Tracking = 4.0,
                Alignment = TextAlignment.Center,
                Red = 0.88,
                Green = 0.06,
                Blue = 0.11,
            }, new PointD(0, 0));
            if (titleLayer is null) { ok = false; return; }
            titleLayer.Name = FreeName(draft.Snapshot, $"MV_3DTitle_{TitleName(caption)}");
            titleLayer.Transform = new LayerTransform
            {
                Origin = new((w - titleLayer.Transform.Size.Width) * 0.5, (h - titleLayer.Transform.Size.Height) * 0.5),
                Size = titleLayer.Transform.Size,
            };
            ok &= draft.SetAnimationClip(titleLayer.Id, startFrame, endFrame);
            // A caption is rasterized at its natural size, so a long line can outgrow the budget
            // the canvas alone suggested. Bail out before the draft publishes an unaffordable stack.
            if (!WithinBudget(draft.Snapshot)) { ok = false; return; }

            int len = Math.Max(1, endFrame - startFrame - 1);
            for (int f = startFrame; f < endFrame; f++)
            {
                double u = (f - startFrame) / (double)len;
                double e = EaseOutExpo(Math.Clamp(u / 0.30, 0, 1));
                ok &= draft.SetAnimationKeys(titleLayer.Id, f, new Dictionary<AnimationProperty, double>
                {
                    [AnimationProperty.ScaleX] = 2.10 - 0.85 * e + 0.16 * u,
                    [AnimationProperty.ScaleY] = 2.10 - 0.85 * e + 0.16 * u,
                    [AnimationProperty.Rotation] = tiltZ - 10 * (1 - e) + 4 * u,
                    [AnimationProperty.RotateX] = Math.Clamp(tiltX + 12 * (1 - e) - 6 * u, -60, 60),
                    [AnimationProperty.RotateY] = Math.Clamp(tiltY - 10 * (1 - e) + 8 * u, -60, 60),
                }, "linear");
            }
        }, "Mv3DPerspectiveTitleCard");
        return ok && edit.Commit() ? titleLayer : null;
    }

    /// <summary>
    /// 00:22.0–00:22.5: Razor-sharp jagged crimson lightning fissure splitting the frame vertically
    /// (pitch-black shadow mask on the left + blazing jagged crimson lightning crack + crisp open right side).
    /// </summary>
    /// <param name="doc">Document to edit; the whole preset lands on one undo step.</param>
    /// <param name="startFrame">First frame the layer is visible on; must be 0 or later.</param>
    /// <param name="endFrame">Frame the clip ends before, giving the clip <c>[startFrame, endFrame)</c>;
    /// it must be at least two frames long and inside <see cref="ProjectTimeline.MaxFrames"/>.</param>
    /// <param name="splitX">Horizontal seam as a fraction of the canvas width, clamped to 0.12–0.85;
    /// a NaN or infinite value falls back to 0.34.</param>
    /// <param name="jaggedPx">Largest horizontal bolt jitter in pixels, clamped to 8–80; a NaN or
    /// infinite value falls back to 30.</param>
    /// <returns>The created layer, or <see langword="null"/> when the range, the canvas or the
    /// document pixel budget rejects the preset.</returns>
    public static ProjectLayerRecord? ApplyJaggedLightningSplit(
        EditorDocument doc,
        int startFrame,
        int endFrame,
        double splitX = 0.34,
        double jaggedPx = 30.0)
    {
        if (!ValidClip(startFrame, endFrame, 2) || !FitsBudget(doc, 1)) return null;
        int w = doc.Snapshot.Manifest.Width, h = doc.Snapshot.Manifest.Height;
        int fps = doc.Snapshot.Manifest.Timeline?.FramesPerSecond ?? DefaultFps;
        int dur = Math.Max(doc.Snapshot.Manifest.Timeline?.DurationFrames ?? DefaultDuration, endFrame);

        var surf = JaggedLightningSplitSurface(w, h, ClampFinite(splitX, 0.12, 0.85, 0.34), ClampFinite(jaggedPx, 8, 80, 30.0));
        ProjectLayerRecord? created = null;
        bool ok = true;
        var edit = doc.PrepareAutomation(draft =>
        {
            ok &= draft.SetAnimationSettings(dur, fps, draft.Snapshot.Manifest.Timeline?.Loop ?? true);
            draft.Snapshot.Manifest.ActiveLayerId = null;
            created = draft.ImportImage(surf, "MV_JaggedLightningSplit");
            ok &= draft.SetAnimationClip(created.Id, startFrame, endFrame);

            // High-voltage micro-drift across the cut
            double cx = created.Transform.Center.X;
            ok &= draft.SetAnimationKeys(created.Id, startFrame, new Dictionary<AnimationProperty, double> { [AnimationProperty.PositionX] = cx - 18 }, "smooth");
            ok &= draft.SetAnimationKeys(created.Id, endFrame - 1, new Dictionary<AnimationProperty, double> { [AnimationProperty.PositionX] = cx + 10 }, "linear");
        }, "MvJaggedLightningSplit");
        return ok && edit.Commit() ? created : null;
    }

    /// <summary>
    /// 00:25.5–00:26.0: Synchronized dual crimson laser-eye flares igniting on a dark silhouette
    /// in a single undo step (tight glowing crimson cores + horizontal anamorphic streak, zero screen wash!).
    /// </summary>
    /// <param name="doc">Document to edit; both flares land on one undo step.</param>
    /// <param name="leftEyeX">Left flare center as a fraction of the canvas width; must be finite.</param>
    /// <param name="leftEyeY">Left flare center as a fraction of the canvas height; must be finite.</param>
    /// <param name="rightEyeX">Right flare center as a fraction of the canvas width; must be finite.</param>
    /// <param name="rightEyeY">Right flare center as a fraction of the canvas height; must be finite.</param>
    /// <param name="startFrame">First frame both flares are visible on; must be 0 or later.</param>
    /// <param name="endFrame">Frame both clips end before, giving <c>[startFrame, endFrame)</c>; the
    /// span must be at least three frames and inside <see cref="ProjectTimeline.MaxFrames"/>.</param>
    /// <param name="radiusPx">Flare radius in pixels, clamped to 28–320; a NaN or infinite value falls
    /// back to 115.</param>
    /// <returns><see langword="true"/> when both flares were committed; <see langword="false"/> when a
    /// coordinate is not finite, the range is rejected, or the edit cannot be committed.</returns>
    public static bool ApplyDualLaserEyes(
        EditorDocument doc,
        double leftEyeX,
        double leftEyeY,
        double rightEyeX,
        double rightEyeY,
        int startFrame,
        int endFrame,
        double radiusPx = 115.0)
    {
        if (!ValidClip(startFrame, endFrame, 3)
            || !double.IsFinite(leftEyeX) || !double.IsFinite(leftEyeY)
            || !double.IsFinite(rightEyeX) || !double.IsFinite(rightEyeY))
            return false;

        int fps = doc.Snapshot.Manifest.Timeline?.FramesPerSecond ?? DefaultFps;
        int dur = Math.Max(doc.Snapshot.Manifest.Timeline?.DurationFrames ?? DefaultDuration, endFrame);
        int ignite = Math.Min(endFrame - 1, startFrame + 3);
        double rad = ClampFinite(radiusPx, 28, 320, 115.0);

        bool ok = true;
        var edit = doc.PrepareAutomation(draft =>
        {
            ok &= draft.SetAnimationSettings(dur, fps, draft.Snapshot.Manifest.Timeline?.Loop ?? true);

            void AddEye(string name, double ex, double ey)
            {
                draft.Snapshot.Manifest.ActiveLayerId = null;
                var layer = draft.AddAdjustment(AdjustmentKind.CrossFlash);
                if (layer.Adjustment is not { } adjustment) { ok = false; return; }
                // AddAdjustment names the layer after its kind, so disambiguate like ImportImage does.
                layer.Name = FreeName(draft.Snapshot, name);
                adjustment.CrossFlashSettings = new CrossFlashSettings
                {
                    Strength = 92,
                    CenterX = Math.Clamp(ex, 0, 1),
                    CenterY = Math.Clamp(ey, 0, 1),
                    Radius = rad,
                    AngleDeg = -6,
                    Rays = 2, // Sleek horizontal anamorphic laser glint
                    Wash = 0.08,
                    Color = new AdjustmentColor(1.0, 0.06, 0.12),
                };
                adjustment.MarkModified();
                ok &= draft.SetAnimationClip(layer.Id, startFrame, endFrame);
                ok &= draft.SetAnimationKeys(layer.Id, startFrame, new Dictionary<AnimationProperty, double> { [AnimationProperty.EffectAmount] = 0 }, "linear");
                ok &= draft.SetAnimationKeys(layer.Id, ignite, new Dictionary<AnimationProperty, double> { [AnimationProperty.EffectAmount] = 94 }, "smooth");
                ok &= draft.SetAnimationKeys(layer.Id, endFrame - 1, new Dictionary<AnimationProperty, double> { [AnimationProperty.EffectAmount] = 72 }, "linear");
            }

            AddEye("MV_LaserEye_Left", leftEyeX, leftEyeY);
            AddEye("MV_LaserEye_Right", rightEyeX, rightEyeY);
        }, "MvDualLaserEyes");
        return ok && edit.Commit();
    }

    // --- Argument and budget guards ---

    /// <summary>
    /// True when <c>[startFrame, endFrame)</c> is a legal animation clip holding at least
    /// <paramref name="minimumSpan"/> frames inside the project's timeline limit.
    /// </summary>
    private static bool ValidClip(int startFrame, int endFrame, int minimumSpan) =>
        startFrame >= 0 && endFrame <= ProjectTimeline.MaxFrames && endFrame >= startFrame + (long)minimumSpan;

    /// <summary>Clamps a caller-supplied number, falling back when it is NaN or infinite.</summary>
    private static double ClampFinite(double value, double min, double max, double fallback) =>
        double.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;

    /// <summary>Pixels the snapshot already holds, counted the way the automation draft counts them.</summary>
    private static long Pixels(ProjectSnapshot snapshot)
    {
        long used = 0;
        foreach (var image in snapshot.Images.Values) used += image.PixelCount;
        foreach (var mask in snapshot.Masks.Values) used += (long)mask.Width * mask.Height;
        return used;
    }

    /// <summary>
    /// True when <paramref name="canvasSurfaces"/> canvas-sized layers plus <paramref name="extraPixels"/>
    /// still fit the per-surface limit and the document pixel budget. Generating pixels the draft
    /// would reject afterwards is the one failure path this library must never take.
    /// </summary>
    private static bool FitsBudget(EditorDocument doc, int canvasSurfaces, long extraPixels = 0)
    {
        long canvas = (long)Math.Max(1, doc.Snapshot.Manifest.Width) * Math.Max(1, doc.Snapshot.Manifest.Height);
        if (canvas > Limits.MaxSurfacePixels) return false;
        return canvas * canvasSurfaces + extraPixels <= Limits.DocumentPixelBudget - Pixels(doc.Snapshot);
    }

    /// <summary>True while everything the draft holds still fits the document pixel budget.</summary>
    private static bool WithinBudget(ProjectSnapshot snapshot) => Pixels(snapshot) <= Limits.DocumentPixelBudget;

    /// <summary>A single-line layer name for the title card, shortened so a long caption cannot bloat the manifest.</summary>
    private static string TitleName(string caption)
    {
        string flat = string.Join(' ', caption.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return flat.Length <= MaxTitleNameLength ? flat : flat[..MaxTitleNameLength];
    }

    /// <summary>
    /// The name, or the first free " 2", " 3", … variant, so applying the card twice on one range
    /// cannot leave two layers sharing a name.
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

    // --- Procedural Surface Generators (Crisp Anti-Aliased Premultiplied RGBA8) ---

    private static Surface SolidSurface(int w, int h, byte r, byte g, byte b, byte a)
    {
        var s = new Surface(Math.Max(1, w), Math.Max(1, h));
        for (int i = 0; i < s.Pixels.Length; i += 4)
        {
            s.Pixels[i] = r; s.Pixels[i + 1] = g; s.Pixels[i + 2] = b; s.Pixels[i + 3] = a;
        }
        return s;
    }

    private static Surface PerspectiveSunburstSurface(int w, int h, double horizonFrac, int rays)
    {
        var s = new Surface(Math.Max(1, w), Math.Max(1, h));
        w = s.Width; h = s.Height;
        double vx = w * 0.5, vy = h * horizonFrac;
        for (int y = 0; y < h; y++)
        {
            int row = y * s.Stride;
            for (int x = 0; x < w; x++)
            {
                int idx = row + x * 4;
                if (y < vy)
                {
                    // Pitch-black upper void above the perspective horizon
                    s.Pixels[idx] = 6; s.Pixels[idx + 1] = 6; s.Pixels[idx + 2] = 9; s.Pixels[idx + 3] = 255;
                    continue;
                }
                double angle = Math.Atan2(y - vy, x - vx); // 0..PI below horizon
                double sector = (angle / Math.PI) * rays;
                bool isRed = ((int)Math.Floor(sector)) % 2 == 0;
                // Subtle depth darkening right at the horizon seam
                double depth = Math.Clamp((y - vy) / (h * 0.14), 0.35, 1.0);
                if (isRed)
                {
                    s.Pixels[idx] = (byte)(226 * depth);
                    s.Pixels[idx + 1] = (byte)(12 * depth);
                    s.Pixels[idx + 2] = (byte)(22 * depth);
                }
                else
                {
                    s.Pixels[idx] = (byte)(248 * depth);
                    s.Pixels[idx + 1] = (byte)(248 * depth);
                    s.Pixels[idx + 2] = (byte)(250 * depth);
                }
                s.Pixels[idx + 3] = 255;
            }
        }
        return s;
    }

    private static Surface SlantedCrimsonBarsSurface(int w, int h, double barFrac, double slantDeg)
    {
        var s = new Surface(Math.Max(1, w), Math.Max(1, h));
        w = s.Width; h = s.Height;
        double tanA = Math.Tan(slantDeg * Math.PI / 180.0);
        double barH = h * barFrac;
        for (int y = 0; y < h; y++)
        {
            int row = y * s.Stride;
            for (int x = 0; x < w; x++)
            {
                double nx = (x - w * 0.5);
                double topEdge = barH + nx * tanA;
                double botEdge = (h - barH) - nx * tanA;
                double covTop = Math.Clamp(topEdge - y + 0.5, 0, 1);
                double covBot = Math.Clamp(y - botEdge + 0.5, 0, 1);
                double cov = Math.Max(covTop, covBot);
                if (cov <= 0.002) continue;
                int idx = row + x * 4;
                s.Pixels[idx] = (byte)(224 * cov);
                s.Pixels[idx + 1] = (byte)(10 * cov);
                s.Pixels[idx + 2] = (byte)(20 * cov);
                s.Pixels[idx + 3] = (byte)(255 * cov);
            }
        }
        return s;
    }

    private static Surface CrimsonStripePillarsSurface(int w, int h, int stripeCount, double angleDeg)
    {
        var s = new Surface(Math.Max(1, w), Math.Max(1, h));
        w = s.Width; h = s.Height;
        double rad = angleDeg * Math.PI / 180.0;
        double cos = Math.Cos(rad), sin = Math.Sin(rad);
        double cx = w * 0.5, cy = h * 0.5;
        double stripeW = w / (double)Math.Max(1, stripeCount);
        for (int y = 0; y < h; y++)
        {
            int row = y * s.Stride;
            double dy = y - cy;
            for (int x = 0; x < w; x++)
            {
                double u = (x - cx) * cos + dy * sin + w * 0.5;
                int band = (int)Math.Floor(u / stripeW);
                bool crimson = (band & 1) == 0;
                int idx = row + x * 4;
                if (crimson)
                {
                    s.Pixels[idx] = 152; s.Pixels[idx + 1] = 8; s.Pixels[idx + 2] = 16;
                }
                else
                {
                    s.Pixels[idx] = 248; s.Pixels[idx + 1] = 248; s.Pixels[idx + 2] = 250;
                }
                s.Pixels[idx + 3] = 255;
            }
        }
        return s;
    }

    private static Surface GlowingCrimsonCoreSurface(int w, int h)
    {
        var s = new Surface(Math.Max(1, w), Math.Max(1, h));
        w = s.Width; h = s.Height;
        double cx = w * 0.5, cy = h * 0.55;
        for (int y = 0; y < h; y++)
        {
            int row = y * s.Stride;
            double ny = (y - cy) / (h * 0.5);
            for (int x = 0; x < w; x++)
            {
                double nx = (x - cx) / (w * 0.48);
                double d = Math.Sqrt(nx * nx + ny * ny);
                double a = Math.Clamp(1.0 - d * 0.85, 0, 1);
                a = a * a;
                if (a <= 0.004) continue;
                int idx = row + x * 4;
                s.Pixels[idx] = (byte)(232 * a);
                s.Pixels[idx + 1] = (byte)(12 * a);
                s.Pixels[idx + 2] = (byte)(22 * a);
                s.Pixels[idx + 3] = (byte)(255 * a);
            }
        }
        return s;
    }

    private static Surface JaggedLightningSplitSurface(int w, int h, double splitXFrac, double jaggedPx)
    {
        var s = new Surface(Math.Max(1, w), Math.Max(1, h));
        w = s.Width; h = s.Height;
        // Deterministic sharp lightning bolt polyline from top to bottom
        const int segments = 14;
        double[] boltX = new double[segments + 1];
        double baseX = w * splitXFrac;
        uint state = 0x5EED_BEEFu;
        for (int i = 0; i <= segments; i++)
        {
            state ^= state << 13; state ^= state >> 17; state ^= state << 5;
            double jitter = ((state & 0xFFFF) / 32767.5 - 1.0) * jaggedPx;
            double slant = (i / (double)segments - 0.5) * w * 0.10;
            boltX[i] = baseX + slant + jitter;
        }

        for (int y = 0; y < h; y++)
        {
            double fy = y / (double)h * segments;
            int seg = Math.Clamp((int)Math.Floor(fy), 0, segments - 1);
            double t = fy - seg;
            double seamX = boltX[seg] + (boltX[seg + 1] - boltX[seg]) * t;
            int row = y * s.Stride;

            for (int x = 0; x < w; x++)
            {
                double dx = x - seamX;
                int idx = row + x * 4;
                if (dx < -4.0)
                {
                    // Pitch-black shadow half on the left
                    s.Pixels[idx] = 6; s.Pixels[idx + 1] = 6; s.Pixels[idx + 2] = 9; s.Pixels[idx + 3] = 255;
                }
                else
                {
                    // Blazing crimson lightning fissure + soft glow spilling onto the right
                    double dist = Math.Abs(dx);
                    double core = Math.Clamp(1.0 - dist / 6.5, 0, 1);
                    double glow = Math.Exp(-dist / 18.0) * 0.65;
                    double a = Math.Clamp(Math.Max(core, glow), 0, 1);
                    if (a <= 0.004) continue;
                    double r = 242 * a;
                    double g = (14 + 90 * core * core) * a;
                    double b = (24 + 50 * core * core) * a;
                    s.Pixels[idx] = (byte)Math.Clamp((int)r, 0, 255);
                    s.Pixels[idx + 1] = (byte)Math.Clamp((int)g, 0, 255);
                    s.Pixels[idx + 2] = (byte)Math.Clamp((int)b, 0, 255);
                    s.Pixels[idx + 3] = (byte)Math.Clamp((int)(255 * a), 0, 255);
                }
            }
        }
        return s;
    }
}
