namespace Compositor.Core;

/// <summary>
/// One-step-undo native transitions for a single cut. Five of them add a clipped creative
/// adjustment layer whose Effect Amount is keyed from zero up to a sharp peak exactly at
/// <c>cutFrame</c> and back to zero, so the transition rides the cut instead of the whole shot.
/// The whip pan instead keys the outgoing layer off-screen into the cut, keys the incoming layer
/// onto center out of the cut, and drops one clipped Motion Blur spike over the seam. Every
/// transition is built only from Compositor's existing clip windows, keyframes and adjustment
/// layers, so it stays editable on the timeline and undoes in a single step.
/// </summary>
public static class TransitionPresetLibrary
{
    private const int FallbackFramesPerSecond = 30;
    private const int FallbackDurationFrames = 120;
    private const int MinSpan = 3;
    private const int MaxSpan = 240;

    /// <summary>Deterministic seeds keep a preset's glitch, shutter and burn pattern stable across renders and saves.</summary>
    private const uint GlitchSeed = 0x5117_3A21u;
    private const uint ShutterSeed = 0x4D05_1E07u;
    private const uint EruptSeed = 0x5241_9E11u;
    private const uint BurnSeed = 0x2026_1203u;

    /// <summary>
    /// RGB glitch cut: a clipped <see cref="AdjustmentKind.GlitchSlash"/> over the cut whose
    /// Effect Amount ramps 0 → 78 → 0, peaking at <paramref name="cutFrame"/>, so the picture
    /// tears open for a few frames and snaps back on the new shot.
    /// </summary>
    public static ProjectLayerRecord? ApplyGlitchCutTransition(EditorDocument doc, int cutFrame, int durationFrames = 10)
    {
        ArgumentNullException.ThrowIfNull(doc);
        return ApplySpike(doc, AdjustmentKind.GlitchSlash, cutFrame, durationFrames, 78, "Glitch Cut",
            adjustment => adjustment.GlitchSlashSettings = new GlitchSlashSettings
            {
                SliceCount = 14,
                ChromaticSplit = 10,
                ScanlineStrength = .25,
                Frequency = 18,
                FrameStep = 2,
                Seed = GlitchSeed,
            }, "GlitchCutTransition");
    }

    /// <summary>
    /// Cinema film burn: a clipped <see cref="AdjustmentKind.FilmBurn"/> over the cut whose
    /// Effect Amount ramps 0 → 95 → 0, peaking at <paramref name="cutFrame"/>. The passed colors
    /// drive the broad wash (<paramref name="colorA"/>) and the hot front (<paramref name="colorB"/>);
    /// out-of-range channels are clamped instead of invalidating the layer.
    /// </summary>
    public static ProjectLayerRecord? ApplyFilmBurnTransition(EditorDocument doc, int cutFrame, int durationFrames = 16,
        AdjustmentColor? colorA = null, AdjustmentColor? colorB = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        var wash = ClampedColor(colorA, .95, .10, .16);
        var front = ClampedColor(colorB, 1.0, .68, .18);
        return ApplySpike(doc, AdjustmentKind.FilmBurn, cutFrame, durationFrames, 95, "Film Burn",
            adjustment => adjustment.FilmBurnSettings = new FilmBurnSettings
            {
                Progress = 55,
                ColorA = wash,
                ColorB = front,
                Seed = BurnSeed,
            }, "FilmBurnTransition");
    }

    /// <summary>
    /// Manga shutter cut: a clipped <see cref="AdjustmentKind.MangaShutter"/> whose Effect Amount
    /// (the shutter Progress) sweeps 0 → 96 → 0 across <paramref name="cutFrame"/>, so slanted ink
    /// bars wipe the old shot out and the new one in. <paramref name="angleDeg"/> is clamped to the
    /// supported ±89 degrees.
    /// </summary>
    public static ProjectLayerRecord? ApplyMangaShutterTransition(EditorDocument doc, int cutFrame, int durationFrames = 14,
        double angleDeg = -14)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!double.IsFinite(angleDeg)) return null;
        double angle = Math.Clamp(angleDeg, -89, 89);
        return ApplySpike(doc, AdjustmentKind.MangaShutter, cutFrame, durationFrames, 96, "Manga Shutter",
            adjustment => adjustment.MangaShutterSettings = new MangaShutterSettings
            {
                Progress = 50,
                AngleDeg = angle,
                BarCount = 5,
                BorderWidth = 5,
                BarColor = new AdjustmentColor(.55, .02, .06),
                BorderColor = new AdjustmentColor(.04, .02, .03),
                ScratchStrength = .75,
                Seed = ShutterSeed,
            }, "MangaShutterTransition");
    }

    /// <summary>
    /// Radial ink eruption cut: a clipped <see cref="AdjustmentKind.RadialErupt"/> jagged ink burst
    /// whose Effect Amount (the eruption Progress) sweeps 0 → 95 → 0 across <paramref name="cutFrame"/>.
    /// </summary>
    public static ProjectLayerRecord? ApplyRadialEruptTransition(EditorDocument doc, int cutFrame, int durationFrames = 14)
    {
        ArgumentNullException.ThrowIfNull(doc);
        return ApplySpike(doc, AdjustmentKind.RadialErupt, cutFrame, durationFrames, 95, "Radial Erupt",
            adjustment => adjustment.RadialEruptSettings = new RadialEruptSettings
            {
                Progress = 40,
                CenterX = .5,
                CenterY = .5,
                Jaggedness = .14,
                Spokes = 16,
                Feather = 8,
                StepCount = 4,
                TintColor = new AdjustmentColor(.05, .01, .02),
                Seed = EruptSeed,
            }, "RadialEruptTransition");
    }

    /// <summary>
    /// Impact zoom cut: a clipped <see cref="AdjustmentKind.RadialZoomBlur"/> whose Effect Amount
    /// (the blur Strength) ramps 0 → 90 → 0, peaking exactly at <paramref name="cutFrame"/> so the
    /// frame punches outward for a beat instead of staying soft.
    /// </summary>
    public static ProjectLayerRecord? ApplyImpactZoomTransition(EditorDocument doc, int cutFrame, int durationFrames = 12)
    {
        ArgumentNullException.ThrowIfNull(doc);
        return ApplySpike(doc, AdjustmentKind.RadialZoomBlur, cutFrame, durationFrames, 90, "Impact Zoom",
            adjustment => adjustment.RadialZoomBlurSettings = new RadialZoomBlurSettings
            {
                Strength = 45,
                CenterX = .5,
                CenterY = .5,
                InnerRadius = .16,
                ChromaticShift = .3,
                Samples = 14,
            }, "ImpactZoomTransition");
    }

    /// <summary>
    /// Whip pan: the outgoing layer whips off-screen into <paramref name="cutFrame"/>, the incoming
    /// layer whips from off-screen onto its center out of <paramref name="cutFrame"/>, and one clipped
    /// <see cref="AdjustmentKind.MotionBlur"/> spike covers the seam. <paramref name="moveRight"/> picks
    /// the side the picture travels to: right, the outgoing exits right and the incoming enters from the
    /// left; left, they swap. The whole cross-cut is one undo step.
    /// </summary>
    /// <returns>True when the transition published one history step; false when either layer cannot take it.</returns>
    public static bool ApplyWhipPanTransition(EditorDocument doc, Guid outLayerId, Guid inLayerId, int cutFrame,
        int durationFrames = 10, bool moveRight = true)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (outLayerId == inLayerId || cutFrame < 1 || cutFrame >= ProjectTimeline.MaxFrames) return false;
        var manifest = doc.Snapshot.Manifest;
        var outgoing = manifest.Layers.FirstOrDefault(layer => layer.Id == outLayerId);
        var incoming = manifest.Layers.FirstOrDefault(layer => layer.Id == inLayerId);
        if (outgoing is null || incoming is null || outgoing.IsGroupOrFalse || incoming.IsGroupOrFalse
            || outgoing.Adjustment is not null || incoming.Adjustment is not null) return false;

        var timeline = manifest.Timeline;
        int fps = timeline?.FramesPerSecond ?? FallbackFramesPerSecond;
        int existing = timeline?.DurationFrames ?? FallbackDurationFrames;
        int span = Math.Clamp(durationFrames, MinSpan, MaxSpan);
        int half = Math.Max(1, span / 2);
        int peak = Math.Clamp(cutFrame, 1, ProjectTimeline.MaxFrames - span - 2);
        int leaveFrom = Math.Max(0, peak - half);
        int landAt = peak + span - half;
        int blurFrom = Math.Max(0, peak - 1);
        int blurTo = Math.Min(ProjectTimeline.MaxFrames, peak + 2);
        int duration = Math.Max(existing, Math.Max(landAt + 1, blurTo));

        var outTrack = timeline?.Tracks.FirstOrDefault(track => track.LayerId == outLayerId);
        var inTrack = timeline?.Tracks.FirstOrDefault(track => track.LayerId == inLayerId);
        int outIn = Math.Min(outTrack?.InFrame ?? leaveFrom, leaveFrom);
        int inOut = Math.Min(duration, Math.Max(inTrack?.OutFrame ?? duration, peak + 1));

        double canvasWidth = manifest.Width;
        double outHalf = outgoing.Transform.Size.Width / 2;
        double inHalf = incoming.Transform.Size.Width / 2;
        double outStart = SampleX(outTrack, leaveFrom, outgoing.Transform.Center.X);
        double outExit = moveRight ? canvasWidth + outHalf + 24 : -outHalf - 24;
        double inStart = moveRight ? -inHalf - 24 : canvasWidth + inHalf + 24;
        double inLand = SampleX(inTrack, landAt, incoming.Transform.Center.X);
        double blurDistance = Math.Clamp(canvasWidth * .12, 24, 160);

        bool ok = true;
        var edit = doc.PrepareAutomation(draft =>
        {
            ok &= draft.SetAnimationSettings(duration, fps, draft.Snapshot.Manifest.Timeline?.Loop ?? true);
            ok &= draft.SetAnimationClip(outLayerId, outIn, peak);
            ok &= draft.SetAnimationKeys(outLayerId, leaveFrom, Key(AnimationProperty.PositionX, outStart), "smooth");
            ok &= draft.SetAnimationKeys(outLayerId, peak, Key(AnimationProperty.PositionX, outExit), "linear");
            ok &= draft.SetAnimationClip(inLayerId, peak, inOut);
            ok &= draft.SetAnimationKeys(inLayerId, peak, Key(AnimationProperty.PositionX, inStart), "smooth");
            ok &= draft.SetAnimationKeys(inLayerId, landAt, Key(AnimationProperty.PositionX, inLand), "linear");

            var blur = AddCompositeAdjustment(draft, AdjustmentKind.MotionBlur, "Whip Pan Blur");
            blur.Adjustment!.MotionAngle = 0;
            blur.Adjustment.MotionDistance = blurDistance;
            blur.Adjustment.MarkModified();
            ok &= draft.SetAnimationClip(blur.Id, blurFrom, blurTo);
        }, "WhipPanTransition");
        return ok && edit.Commit();
    }

    /// <summary>
    /// Shared body of the five spike transitions: one clipped creative adjustment layer at the top of
    /// the stack, keyed 0 → peak → 0 with the peak exactly on the cut, published as one history step.
    /// </summary>
    private static ProjectLayerRecord? ApplySpike(EditorDocument doc, AdjustmentKind kind, int cutFrame, int durationFrames,
        double peakAmount, string name, Action<LayerAdjustment> configure, string operation)
    {
        if (cutFrame < 0 || cutFrame >= ProjectTimeline.MaxFrames) return null;
        var (fps, duration, first, peak, end) = Plan(doc, cutFrame, durationFrames);
        if (peak < 0 || first >= end) return null;

        ProjectLayerRecord? created = null;
        bool ok = true;
        var edit = doc.PrepareAutomation(draft =>
        {
            ok &= draft.SetAnimationSettings(duration, fps, draft.Snapshot.Manifest.Timeline?.Loop ?? true);
            var layer = AddCompositeAdjustment(draft, kind, name);
            configure(layer.Adjustment!);
            layer.Adjustment!.MarkModified();
            created = layer;
            ok &= draft.SetAnimationClip(layer.Id, first, end);
            if (first < peak) ok &= draft.SetAnimationKeys(layer.Id, first, Key(AnimationProperty.EffectAmount, 0), "smooth");
            ok &= draft.SetAnimationKeys(layer.Id, peak, Key(AnimationProperty.EffectAmount, Math.Clamp(peakAmount, 0, 100)), "linear");
            if (end - 1 > peak) ok &= draft.SetAnimationKeys(layer.Id, end - 1, Key(AnimationProperty.EffectAmount, 0), "linear");
        }, operation);
        return ok && edit.Commit() && created is not null ? created : null;
    }

    /// <summary>
    /// Works out the clipped window around a cut: the frame the effect enters, the peak frame (the cut
    /// itself), the exclusive frame it leaves on, and a timeline long enough to hold both the clip and
    /// the keyframes inside it.
    /// </summary>
    private static (int Fps, int Duration, int First, int Peak, int End) Plan(EditorDocument doc, int cutFrame, int durationFrames)
    {
        var timeline = doc.Snapshot.Manifest.Timeline;
        int fps = timeline?.FramesPerSecond ?? FallbackFramesPerSecond;
        int existing = timeline?.DurationFrames ?? FallbackDurationFrames;
        int span = Math.Clamp(durationFrames, MinSpan, MaxSpan);
        int peak = Math.Clamp(cutFrame, 0, ProjectTimeline.MaxFrames - span - 2);
        int half = Math.Max(1, span / 2);
        int first = Math.Max(0, peak - half);
        int end = Math.Min(ProjectTimeline.MaxFrames, first + span);
        if (end <= peak) end = Math.Min(ProjectTimeline.MaxFrames, peak + 2);
        int duration = timeline is null ? Math.Max(FallbackDurationFrames, end) : Math.Max(existing, end);
        return (fps, duration, first, peak, end);
    }

    /// <summary>Adds an adjustment above every layer, because a transition reads the whole composite.</summary>
    private static ProjectLayerRecord AddCompositeAdjustment(EditorDocument draft, AdjustmentKind kind, string name)
    {
        draft.Snapshot.Manifest.ActiveLayerId = null;
        var layer = draft.AddAdjustment(kind);
        layer.Name = name;
        return layer;
    }

    private static Dictionary<AnimationProperty, double> Key(AnimationProperty property, double value) => new() { [property] = value };

    /// <summary>Samples an authored position at a document frame, honoring any media content offset, then falls back to the placement.</summary>
    private static double SampleX(LayerAnimationTrack? track, int frame, double fallback) => track is null
        ? fallback
        : AnimationEvaluator.Sample(track.PositionX, frame - track.InFrame + (track.ContentOffsetFrames ?? 0), fallback);

    private static AdjustmentColor ClampedColor(AdjustmentColor? color, double red, double green, double blue) => color is null
        ? new AdjustmentColor(red, green, blue)
        : new AdjustmentColor(Channel(color.Red, red), Channel(color.Green, green), Channel(color.Blue, blue));

    private static double Channel(double value, double fallback) => double.IsFinite(value) ? Math.Clamp(value, 0, 1) : fallback;
}
