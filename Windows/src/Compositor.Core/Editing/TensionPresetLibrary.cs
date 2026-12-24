namespace Compositor.Core;

/// <summary>
/// High-tension graphic-novel &amp; pop-art AMV motion presets engineered for cinema-grade craft
/// (designed to pair with <see cref="ShutterMotionBlurRenderer"/> for authentic 180°–270° AE motion blur):
/// <list type="number">
///   <item><see cref="ApplyStarVoidDetonation"/> — pitch-black void, lone cobalt→crimson star contraction, detonating into 7 staggered 45° red/white striped perspective star-meteors.</item>
///   <item><see cref="ApplyForegroundSweepWipe"/> — multi-plane feathered dark-feather wing silhouettes + dramatic radial speed vignette wiping organically across the lens.</item>
///   <item><see cref="ApplyDramaticVignette"/> — dark-feather radial vignette framing layer that presses in on the sky around a cut.</item>
///   <item><see cref="ApplyPopCutoutImpact"/> — stark paper-white void + crisp high-contrast B&amp;W hero cutout with vivid unclipped electric-cobalt outer sticker rim + colossal crimson star slamming from the right.</item>
///   <item><see cref="ApplySilhouetteColorFlip"/> — extreme scale-contrast shock (tiny distant figure → monumental 75%-frame pitch-black silhouette with magenta/violet chromatic rim glow) followed by a 4-frame world flip into a soft-glowing blood-crimson abyss portal.</item>
/// </list>
/// <para>
/// Every preset is one undoable automation step and applies strict, exception-free argument
/// handling. A missing hero layer, an unusable frame range, a malformed canvas or a stack of
/// layers too large for the document pixel budget is rejected with <see langword="null"/> (or
/// <see langword="false"/>), leaving the document untouched; numeric parameters that are NaN or
/// infinite fall back to their documented defaults. Layers clip strictly inside the range the
/// caller passed, so a preset never bleeds onto a neighboring frame, and the same arguments
/// always produce the same pixels.
/// </para>
/// </summary>
public static class TensionPresetLibrary
{
    private const int DefaultFps = 30;
    private const int DefaultDuration = 181;

    /// <summary>Largest side a generated star can have, bounded by the single-surface pixel budget.</summary>
    private static readonly int MaxStarSide = (int)Math.Sqrt(Limits.MaxSurfacePixels);

    private static double EaseOutExpo(double t) => t >= 1 ? 1 : 1 - Math.Pow(2, -9 * Math.Clamp(t, 0, 1));

    /// <summary>
    /// Act 1: Pitch-black void + lone star shifting cobalt→blood-crimson under tension, then
    /// detonating into 7 staggered 45° red/white striped perspective star-meteors!
    /// </summary>
    /// <param name="doc">Document to edit; the whole beat lands on one undo step.</param>
    /// <param name="startFrame">First frame the void and lone star are visible on; must be 0 or later.</param>
    /// <param name="detonateFrame">Frame the star detonates on, at least five frames after
    /// <paramref name="startFrame"/> so the color tension can build.</param>
    /// <param name="endFrame">Frame every clip ends before, at least five frames after
    /// <paramref name="detonateFrame"/> and inside <see cref="ProjectTimeline.MaxFrames"/>.</param>
    /// <returns><see langword="true"/> when the whole beat was committed; <see langword="false"/> when the
    /// range, the canvas or the document pixel budget rejects it.</returns>
    public static bool ApplyStarVoidDetonation(
        EditorDocument doc,
        int startFrame = 0,
        int detonateFrame = 24,
        int endFrame = 44)
    {
        if (startFrame < 0 || detonateFrame < startFrame + 5L || endFrame < detonateFrame + 5L
            || endFrame > ProjectTimeline.MaxFrames)
            return false;

        int w = doc.Snapshot.Manifest.Width, h = doc.Snapshot.Manifest.Height;
        int fps = doc.Snapshot.Manifest.Timeline?.FramesPerSecond ?? DefaultFps;
        int totalDur = Math.Max(doc.Snapshot.Manifest.Timeline?.DurationFrames ?? DefaultDuration, endFrame);

        // One void, seven full canvas meteor streaks and two star sprites share the budget.
        int starBox = Math.Clamp((int)Math.Round(Math.Min(w, h) * 0.38), 96, MaxStarSide);
        long starPixels = 2L * starBox * starBox;
        if (!FitsBudget(doc, 8, starPixels)) return false;

        var voidBg = SolidSurface(w, h, 4, 4, 7, 255);
        var blueStar = StarSurface(starBox, 66, 132, 224);
        var redStar = StarSurface(starBox, 228, 12, 24);

        // 7 staggered individual star-meteor beams (red & white alternating, varied widths & delays!)
        (double xEndFrac, double yEndFrac, double widthFrac, bool whiteCore, int delayFrames)[] specs =
        [
            (0.46, 0.24, 0.068, false, 0),
            (0.60, 0.16, 0.082, true,  1),
            (0.32, 0.34, 0.060, false, 2),
            (0.74, 0.26, 0.072, true,  2),
            (0.18, 0.44, 0.052, false, 3),
            (0.86, 0.36, 0.062, false, 4),
            (0.52, 0.42, 0.054, true,  5),
        ];

        bool ok = true;
        var edit = doc.PrepareAutomation(draft =>
        {
            ok &= draft.SetAnimationSettings(totalDur, fps, draft.Snapshot.Manifest.Timeline?.Loop ?? true);

            draft.Snapshot.Manifest.ActiveLayerId = null;
            var bgLayer = draft.ImportImage(voidBg, "Tension_PitchVoid");
            ok &= draft.SetAnimationClip(bgLayer.Id, startFrame, endFrame);

            draft.Snapshot.Manifest.ActiveLayerId = null;
            var redLayer = draft.ImportImage(redStar, "Tension_LoneStar_Crimson");
            redLayer.Transform = CenteredTransform(w, h, starBox, starBox);
            ok &= draft.SetAnimationClip(redLayer.Id, startFrame, detonateFrame + 1);

            draft.Snapshot.Manifest.ActiveLayerId = null;
            var blueLayer = draft.ImportImage(blueStar, "Tension_LoneStar_Cobalt");
            blueLayer.Transform = CenteredTransform(w, h, starBox, starBox);
            ok &= draft.SetAnimationClip(blueLayer.Id, startFrame, detonateFrame);

            int midColor = startFrame + Math.Max(2, (detonateFrame - startFrame) / 2);
            ok &= draft.SetAnimationKeys(blueLayer.Id, startFrame, new Dictionary<AnimationProperty, double>
            {
                [AnimationProperty.Opacity] = 1.0,
                [AnimationProperty.ScaleX] = 1.18,
                [AnimationProperty.ScaleY] = 1.18,
            }, "smooth");
            ok &= draft.SetAnimationKeys(blueLayer.Id, midColor, new Dictionary<AnimationProperty, double>
            {
                [AnimationProperty.Opacity] = 0.0,
                [AnimationProperty.ScaleX] = 0.88,
                [AnimationProperty.ScaleY] = 0.88,
            }, "linear");

            ok &= draft.SetAnimationKeys(redLayer.Id, startFrame, new Dictionary<AnimationProperty, double>
            {
                [AnimationProperty.ScaleX] = 1.18,
                [AnimationProperty.ScaleY] = 1.18,
            }, "smooth");
            ok &= draft.SetAnimationKeys(redLayer.Id, detonateFrame - 2, new Dictionary<AnimationProperty, double>
            {
                [AnimationProperty.ScaleX] = 0.80,
                [AnimationProperty.ScaleY] = 0.80,
            }, "linear");
            ok &= draft.SetAnimationKeys(redLayer.Id, detonateFrame, new Dictionary<AnimationProperty, double>
            {
                [AnimationProperty.ScaleX] = 1.38,
                [AnimationProperty.ScaleY] = 1.38,
            }, "linear");

            for (int i = 0; i < specs.Length; i++)
            {
                var (xEnd, yEnd, wf, whiteCore, delay) = specs[i];
                int launch = Math.Min(endFrame - 2, detonateFrame + delay);
                var beamSurf = SingleStarMeteorSurface(w, h, xEnd, yEnd, wf, whiteCore);
                draft.Snapshot.Manifest.ActiveLayerId = null;
                var beamLayer = draft.ImportImage(beamSurf, $"Tension_Meteor_{i + 1}");
                ok &= draft.SetAnimationClip(beamLayer.Id, launch, endFrame);

                int span = Math.Max(1, endFrame - launch - 1);
                double cx = beamLayer.Transform.Center.X, cy = beamLayer.Transform.Center.Y;
                for (int f = launch; f < endFrame; f++)
                {
                    double u = (f - launch) / (double)span;
                    double e = EaseOutExpo(Math.Clamp(u / 0.38, 0, 1));
                    double dx = -w * 0.62 * (1 - e) + w * 0.10 * u;
                    double dy = h * 0.62 * (1 - e) - h * 0.10 * u;
                    double sc = 0.78 + 0.28 * e + 0.12 * u;
                    ok &= draft.SetAnimationKeys(beamLayer.Id, f, new Dictionary<AnimationProperty, double>
                    {
                        [AnimationProperty.PositionX] = cx + dx,
                        [AnimationProperty.PositionY] = cy + dy,
                        [AnimationProperty.ScaleX] = sc,
                        [AnimationProperty.ScaleY] = sc,
                    }, "linear");
                }
            }
        }, "TensionStarVoidDetonation");
        return ok && edit.Commit();
    }

    /// <summary>
    /// Act 2 Transition: Multi-plane feathered dark wing silhouettes sweeping organically across the
    /// lens at staggered depths, paired with a dramatic radial darkness vignette for Act 2!
    /// </summary>
    /// <param name="doc">Document to edit; the three plumes land on one undo step.</param>
    /// <param name="cutFrame">Frame the wipe is centered on, clamped away from the start and end of the
    /// timeline so every plume keeps a whole clip.</param>
    /// <param name="durationFrames">Length of the wipe in frames, clamped to 6–24.</param>
    /// <param name="leftToRight">Sweep direction; <see langword="false"/> wipes right to left.</param>
    /// <returns>The bottom plume layer, or <see langword="null"/> when the cut frame, the canvas or the
    /// document pixel budget rejects the wipe.</returns>
    public static ProjectLayerRecord? ApplyForegroundSweepWipe(
        EditorDocument doc,
        int cutFrame,
        int durationFrames = 12,
        bool leftToRight = true)
    {
        if (cutFrame < 2 || cutFrame >= ProjectTimeline.MaxFrames - 2 || !FitsBudget(doc, 3)) return null;
        int w = doc.Snapshot.Manifest.Width, h = doc.Snapshot.Manifest.Height;
        int span = Math.Clamp(durationFrames, 6, 24);
        int half = span / 2;
        int f0 = Math.Max(0, cutFrame - half);
        int f1 = Math.Min(ProjectTimeline.MaxFrames, f0 + span);
        int fps = doc.Snapshot.Manifest.Timeline?.FramesPerSecond ?? DefaultFps;
        int totalDur = Math.Max(doc.Snapshot.Manifest.Timeline?.DurationFrames ?? DefaultDuration, f1);

        ProjectLayerRecord? primaryLayer = null;
        bool ok = true;
        var edit = doc.PrepareAutomation(draft =>
        {
            ok &= draft.SetAnimationSettings(totalDur, fps, draft.Snapshot.Manifest.Timeline?.Loop ?? true);

            // 3 staggered feathered dark plumes sweeping across at different angles/speeds
            for (int p = 0; p < 3; p++)
            {
                var plume = FeatheredPlumeSweepSurface(w, h, seed: p * 31 + 7);
                draft.Snapshot.Manifest.ActiveLayerId = null;
                var layer = draft.ImportImage(plume, $"Tension_PlumeWipe_{cutFrame}_{p}");
                primaryLayer ??= layer;
                int pf0 = Math.Max(0, f0 + p - 1);
                int pf1 = Math.Min(totalDur, f1 + p);
                ok &= draft.SetAnimationClip(layer.Id, pf0, pf1);

                double dir = leftToRight ? 1.0 : -1.0;
                double startX = w * 0.5 - dir * w * (1.10 + p * 0.15);
                double endX = w * 0.5 + dir * w * (1.10 + p * 0.15);
                int len = Math.Max(1, pf1 - pf0 - 1);
                for (int f = pf0; f < pf1; f++)
                {
                    double u = (f - pf0) / (double)len;
                    double s = u < 0.5 ? 0.5 * Math.Pow(2 * u, 2.2) : 1.0 - 0.5 * Math.Pow(2 * (1 - u), 2.2);
                    ok &= draft.SetAnimationKeys(layer.Id, f, new Dictionary<AnimationProperty, double>
                    {
                        [AnimationProperty.PositionX] = startX + (endX - startX) * s,
                        [AnimationProperty.PositionY] = h * (0.44 + p * 0.06),
                        [AnimationProperty.ScaleX] = 1.35 + p * 0.12,
                        [AnimationProperty.ScaleY] = 1.30 + p * 0.10,
                        [AnimationProperty.Rotation] = dir * (-16 + 32 * s + (p - 1) * 8),
                    }, "linear");
                }
            }
        }, "TensionForegroundSweepWipe");
        return ok && edit.Commit() ? primaryLayer : null;
    }

    /// <summary>
    /// Adds a dramatic dark-feather radial vignette framing layer (reference Act 2 sky pressure).
    /// </summary>
    /// <param name="doc">Document to edit; the vignette lands on one undo step.</param>
    /// <param name="startFrame">First frame the vignette is visible on; must be 0 or later.</param>
    /// <param name="endFrame">Frame the clip ends before, giving <c>[startFrame, endFrame)</c>; it must
    /// be at least one frame long and inside <see cref="ProjectTimeline.MaxFrames"/>.</param>
    /// <param name="strength">Vignette darkness, clamped to 0.1–1; a NaN or infinite value falls back to 0.85.</param>
    /// <returns>The created layer, or <see langword="null"/> when the range, the canvas or the document
    /// pixel budget rejects the vignette.</returns>
    public static ProjectLayerRecord? ApplyDramaticVignette(EditorDocument doc, int startFrame, int endFrame, double strength = 0.85)
    {
        if (!ValidClip(startFrame, endFrame, 1) || !FitsBudget(doc, 1)) return null;
        int w = doc.Snapshot.Manifest.Width, h = doc.Snapshot.Manifest.Height;
        int fps = doc.Snapshot.Manifest.Timeline?.FramesPerSecond ?? DefaultFps;
        int totalDur = Math.Max(doc.Snapshot.Manifest.Timeline?.DurationFrames ?? DefaultDuration, endFrame);
        var vig = DramaticVignetteSurface(w, h, ClampFinite(strength, 0.1, 1.0, 0.85));
        ProjectLayerRecord? created = null;
        bool ok = true;
        var edit = doc.PrepareAutomation(draft =>
        {
            ok &= draft.SetAnimationSettings(totalDur, fps, draft.Snapshot.Manifest.Timeline?.Loop ?? true);
            draft.Snapshot.Manifest.ActiveLayerId = null;
            created = draft.ImportImage(vig, "Tension_DramaticVignette");
            ok &= draft.SetAnimationClip(created.Id, startFrame, endFrame);
        }, "TensionDramaticVignette");
        return ok && edit.Commit() ? created : null;
    }

    /// <summary>
    /// Act 3: Iconic Pop-Art Magazine Cutout Impact!
    /// Builds a stark paper-white void, bakes a crisp high-contrast B&amp;W cutout with a blazing
    /// UNCLIPPED 12px electric-cobalt (<c>#1A5CFF</c>) outer sticker outline directly from the hero's
    /// real alpha silhouette, and slams a colossal crimson 5-point star into the right side!
    /// </summary>
    /// <param name="doc">Document to edit; the whole act lands on one undo step.</param>
    /// <param name="heroCutoutLayerId">Layer whose alpha is turned into the sticker. It must exist, be a
    /// plain image layer, and still own its pixels.</param>
    /// <param name="startFrame">First frame the pop stack is visible on; must be 0 or later.</param>
    /// <param name="endFrame">Frame the clips end before, giving <c>[startFrame, endFrame)</c>; the span
    /// must be at least five frames and inside <see cref="ProjectTimeline.MaxFrames"/>.</param>
    /// <returns><see langword="true"/> when the act was committed; <see langword="false"/> when the hero
    /// layer is missing or unusable, the range is rejected, or the layers cannot be afforded.</returns>
    public static bool ApplyPopCutoutImpact(
        EditorDocument doc,
        Guid heroCutoutLayerId,
        int startFrame,
        int endFrame)
    {
        if (!ValidClip(startFrame, endFrame, 5)) return false;
        var hero = doc.Snapshot.Manifest.Layers.FirstOrDefault(l => l.Id == heroCutoutLayerId);
        if (hero is null || hero.IsGroupOrFalse || hero.Adjustment is not null) return false;
        if (!doc.Snapshot.Images.TryGetValue(heroCutoutLayerId, out var heroSource)) return false;

        int w = doc.Snapshot.Manifest.Width, h = doc.Snapshot.Manifest.Height;
        int fps = doc.Snapshot.Manifest.Timeline?.FramesPerSecond ?? DefaultFps;
        int totalDur = Math.Max(doc.Snapshot.Manifest.Timeline?.DurationFrames ?? DefaultDuration, endFrame);

        int bigStarSize = Math.Clamp((int)Math.Round(h * 0.86), 1, MaxStarSide);
        // Paper white and the giant star are canvas/star sized; the sticker reuses the hero's pixels.
        if (!FitsBudget(doc, 1, (long)bigStarSize * bigStarSize + heroSource.PixelCount)) return false;

        var paperWhite = SolidSurface(w, h, 248, 248, 250, 255);
        var giantCrimsonStar = StarSurface(bigStarSize, 224, 10, 22);
        // Bake crisp high-contrast B&W ink + vivid unclipped electric-cobalt outer sticker outline!
        var cobaltCutout = BuildPopCobaltStickerSurface(heroSource, outlinePx: 11);

        bool ok = true;
        var edit = doc.PrepareAutomation(draft =>
        {
            ok &= draft.SetAnimationSettings(totalDur, fps, draft.Snapshot.Manifest.Timeline?.Loop ?? true);

            // Hide original un-outlined hero during this act; show the crisp pop-art stack in its place
            var layers = draft.Snapshot.Manifest.Layers;
            int heroIdx = layers.FindIndex(l => l.Id == heroCutoutLayerId);

            draft.Snapshot.Manifest.ActiveLayerId = null;
            var whiteLayer = draft.ImportImage(paperWhite, "Tension_PopPaperWhite");
            var starLayer = draft.ImportImage(giantCrimsonStar, "Tension_PopGiantStar");
            var stickerLayer = draft.ImportImage(cobaltCutout, "Tension_PopCobaltHero");
            stickerLayer.Transform = TransformEdit.Copy(hero.Transform);
            starLayer.Transform = new LayerTransform
            {
                Origin = new(w * 0.56, (h - bigStarSize) * 0.5),
                Size = new(bigStarSize, bigStarSize),
            };

            layers.Remove(whiteLayer);
            layers.Remove(starLayer);
            layers.Remove(stickerLayer);
            int insertAt = Math.Clamp(heroIdx, 0, layers.Count);
            layers.Insert(insertAt, whiteLayer);
            layers.Insert(insertAt + 1, starLayer);
            layers.Insert(insertAt + 2, stickerLayer);

            draft.Snapshot.Manifest.Layers.First(l => l.Id == heroCutoutLayerId).IsVisible = false;
            ok &= draft.SetAnimationClip(whiteLayer.Id, startFrame, endFrame);
            ok &= draft.SetAnimationClip(starLayer.Id, startFrame, endFrame);
            ok &= draft.SetAnimationClip(stickerLayer.Id, startFrame, endFrame);

            int len = Math.Max(1, endFrame - startFrame - 1);
            double hcx = hero.Transform.Center.X, hcy = hero.Transform.Center.Y;
            double scx = starLayer.Transform.Center.X;
            for (int f = startFrame; f < endFrame; f++)
            {
                double u = (f - startFrame) / (double)len;
                double e = EaseOutExpo(Math.Clamp(u / 0.25, 0, 1));

                // Looming left-half magazine-cover framing!
                ok &= draft.SetAnimationKeys(stickerLayer.Id, f, new Dictionary<AnimationProperty, double>
                {
                    [AnimationProperty.PositionX] = hcx - w * 0.16 * (1 - e) + w * 0.04 * u,
                    [AnimationProperty.PositionY] = hcy + h * 0.06 * (1 - e) + h * 0.05,
                    [AnimationProperty.ScaleX] = 1.62 - 0.28 * e + 0.14 * u,
                    [AnimationProperty.ScaleY] = 1.62 - 0.28 * e + 0.14 * u,
                    [AnimationProperty.Rotation] = -6.0 * (1 - e) + 3.0 * u,
                }, "linear");

                ok &= draft.SetAnimationKeys(starLayer.Id, f, new Dictionary<AnimationProperty, double>
                {
                    [AnimationProperty.PositionX] = scx + w * 0.42 * (1 - e) - w * 0.05 * u,
                    [AnimationProperty.ScaleX] = 0.72 + 0.42 * e + 0.16 * u,
                    [AnimationProperty.ScaleY] = 0.72 + 0.42 * e + 0.16 * u,
                    [AnimationProperty.Rotation] = -26 + 38 * e + 18 * u,
                }, "linear");
            }
        }, "TensionPopCutoutImpact");
        return ok && edit.Commit();
    }

    /// <summary>
    /// Act 4: Extreme Scale-Contrast + Chromatic Rim Glow Silhouette + Glowing Blood-Crimson Abyss World Flip!
    /// </summary>
    /// <param name="doc">Document to edit; the whole act lands on one undo step.</param>
    /// <param name="heroCutoutLayerId">Layer that supplies the silhouette alpha. It must exist, be a plain
    /// image layer, and still own its pixels.</param>
    /// <param name="startFrame">First frame the white void and silhouette are visible on; must be 0 or later.</param>
    /// <param name="flipFrame">Frame the world flips on, at least seven frames after
    /// <paramref name="startFrame"/> so the scale shock can land first.</param>
    /// <param name="endFrame">Frame every clip ends before, at least seven frames after
    /// <paramref name="flipFrame"/> and inside <see cref="ProjectTimeline.MaxFrames"/>.</param>
    /// <returns><see langword="true"/> when the act was committed; <see langword="false"/> when the hero
    /// layer is missing or unusable, the range is rejected, or the layers cannot be afforded.</returns>
    public static bool ApplySilhouetteColorFlip(
        EditorDocument doc,
        Guid heroCutoutLayerId,
        int startFrame,
        int flipFrame,
        int endFrame)
    {
        if (startFrame < 0 || flipFrame < startFrame + 7L || endFrame < flipFrame + 7L
            || endFrame > ProjectTimeline.MaxFrames)
            return false;
        var hero = doc.Snapshot.Manifest.Layers.FirstOrDefault(l => l.Id == heroCutoutLayerId);
        if (hero is null || hero.IsGroupOrFalse || hero.Adjustment is not null) return false;
        if (!doc.Snapshot.Images.TryGetValue(heroCutoutLayerId, out var heroSource)) return false;

        int w = doc.Snapshot.Manifest.Width, h = doc.Snapshot.Manifest.Height;
        int fps = doc.Snapshot.Manifest.Timeline?.FramesPerSecond ?? DefaultFps;
        int totalDur = Math.Max(doc.Snapshot.Manifest.Timeline?.DurationFrames ?? DefaultDuration, endFrame);

        // Three canvas-sized backdrops plus the silhouette, which reuses the hero's dimensions.
        if (!FitsBudget(doc, 3, heroSource.PixelCount)) return false;

        var starkWhite = StarkWhiteVignetteSurface(w, h);
        var bloodAbyss = GlowingCrimsonAbyssSurface(w, h);
        var glowingPortal = SoftGlowingCrimsonPortalSurface(w, h);
        // True optical Chromatic Rim Glow silhouette (pitch-black core + magenta/violet optical dispersion rim!)
        var chromaSilhouette = BuildChromaticRimSilhouetteSurface(heroSource, glowRadius: 14);

        bool ok = true;
        var edit = doc.PrepareAutomation(draft =>
        {
            ok &= draft.SetAnimationSettings(totalDur, fps, draft.Snapshot.Manifest.Timeline?.Loop ?? true);

            var layers = draft.Snapshot.Manifest.Layers;
            int heroIdx = layers.FindIndex(l => l.Id == heroCutoutLayerId);

            draft.Snapshot.Manifest.ActiveLayerId = null;
            var whiteBg = draft.ImportImage(starkWhite, "Tension_FlipWhiteVoid");
            var crimsonBg = draft.ImportImage(bloodAbyss, "Tension_FlipBloodAbyss");
            var portalLayer = draft.ImportImage(glowingPortal, "Tension_FlipGlowingPortal");
            var silLayer = draft.ImportImage(chromaSilhouette, "Tension_ChromaticSilhouette");
            silLayer.Transform = TransformEdit.Copy(hero.Transform);

            layers.Remove(whiteBg);
            layers.Remove(crimsonBg);
            layers.Remove(portalLayer);
            layers.Remove(silLayer);
            int insertAt = Math.Clamp(heroIdx, 0, layers.Count);
            layers.Insert(insertAt, whiteBg);
            layers.Insert(insertAt + 1, crimsonBg);
            layers.Insert(insertAt + 2, portalLayer);
            layers.Insert(insertAt + 3, silLayer);

            draft.Snapshot.Manifest.Layers.First(l => l.Id == heroCutoutLayerId).IsVisible = false;
            ok &= draft.SetAnimationClip(whiteBg.Id, startFrame, endFrame);
            ok &= draft.SetAnimationClip(crimsonBg.Id, flipFrame - 2, endFrame);
            ok &= draft.SetAnimationClip(portalLayer.Id, flipFrame - 1, endFrame);
            ok &= draft.SetAnimationClip(silLayer.Id, startFrame, endFrame);

            // 4-frame violent world flip: Stark White -> Deep Glowing Blood Crimson Abyss!
            ok &= draft.SetAnimationKeys(crimsonBg.Id, flipFrame - 2, new Dictionary<AnimationProperty, double> { [AnimationProperty.Opacity] = 0.0 }, "linear");
            ok &= draft.SetAnimationKeys(crimsonBg.Id, flipFrame + 2, new Dictionary<AnimationProperty, double> { [AnimationProperty.Opacity] = 1.0 }, "linear");

            int pSpan = Math.Max(1, endFrame - flipFrame);
            for (int f = flipFrame - 1; f < endFrame; f++)
            {
                double u = Math.Clamp((f - flipFrame) / (double)pSpan, 0, 1);
                double e = EaseOutExpo(Math.Clamp(u / 0.28, 0, 1));
                ok &= draft.SetAnimationKeys(portalLayer.Id, f, new Dictionary<AnimationProperty, double>
                {
                    [AnimationProperty.Opacity] = f < flipFrame ? 0.35 : 0.96,
                    [AnimationProperty.ScaleX] = 0.58 + 0.56 * e + 0.16 * u,
                    [AnimationProperty.ScaleY] = 0.58 + 0.56 * e + 0.16 * u,
                    [AnimationProperty.Rotation] = -18 + 13 * e + 6 * u,
                }, "linear");
            }

            // Extreme scale contrast: 3 frames tiny distant figure -> 1-frame shock cut to 75%-frame looming silhouette!
            int shockFrame = Math.Min(flipFrame - 3, startFrame + 3);
            double hcx = hero.Transform.Center.X, hcy = hero.Transform.Center.Y;

            for (int f = startFrame; f < shockFrame; f++)
            {
                ok &= draft.SetAnimationKeys(silLayer.Id, f, new Dictionary<AnimationProperty, double>
                {
                    [AnimationProperty.PositionX] = hcx,
                    [AnimationProperty.PositionY] = hcy + h * 0.04,
                    [AnimationProperty.ScaleX] = 0.36,
                    [AnimationProperty.ScaleY] = 0.36,
                    [AnimationProperty.Rotation] = 0,
                }, "hold");
            }

            int loomSpan = Math.Max(1, endFrame - shockFrame - 1);
            for (int f = shockFrame; f < endFrame; f++)
            {
                double u = (f - shockFrame) / (double)loomSpan;
                double hit = EaseOutExpo(Math.Clamp((f - shockFrame) / 5.0, 0, 1));
                double flipKick = f >= flipFrame ? EaseOutExpo(Math.Clamp((f - flipFrame) / 6.0, 0, 1)) : 0;
                double sc = 1.66 - 0.18 * hit + 0.16 * u + 0.16 * flipKick;
                double rot = -8.0 + 16.0 * u + 4.5 * flipKick;
                ok &= draft.SetAnimationKeys(silLayer.Id, f, new Dictionary<AnimationProperty, double>
                {
                    [AnimationProperty.PositionX] = hcx - w * 0.04 + w * 0.08 * u,
                    [AnimationProperty.PositionY] = hcy + h * 0.08 - h * 0.06 * u,
                    [AnimationProperty.ScaleX] = sc,
                    [AnimationProperty.ScaleY] = sc,
                    [AnimationProperty.Rotation] = rot,
                }, "linear");
            }
        }, "TensionSilhouetteColorFlip");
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

    // --- High-Craft Optical & Graphic Surface Builders ---

    private static LayerTransform CenteredTransform(int canvasW, int canvasH, int w, int h) =>
        new() { Origin = new((canvasW - w) * 0.5, (canvasH - h) * 0.5), Size = new(w, h) };

    /// <summary>Rounds a channel to a byte and pins it to the premultiplied ceiling set by <paramref name="alpha"/>.</summary>
    private static byte PremultipliedChannel(float color, float alpha) =>
        (byte)Math.Clamp((int)(color + 0.5f), 0, (int)Math.Clamp(alpha * 255f + 0.5f, 0, 255));

    private static Surface SolidSurface(int w, int h, byte r, byte g, byte b, byte a)
    {
        var s = new Surface(Math.Max(1, w), Math.Max(1, h));
        for (int i = 0; i < s.Pixels.Length; i += 4)
        {
            s.Pixels[i] = r; s.Pixels[i + 1] = g; s.Pixels[i + 2] = b; s.Pixels[i + 3] = a;
        }
        return s;
    }

    /// <summary>
    /// Builds a crisp high-contrast B&amp;W ink cutout with an unclipped vivid electric-cobalt
    /// outer sticker border grown directly from the alpha silhouette.
    /// </summary>
    private static Surface BuildPopCobaltStickerSurface(Surface src, int outlinePx)
    {
        int w = src.Width, h = src.Height;
        var dst = new Surface(w, h);
        byte[] alpha = new byte[w * h];
        for (int y = 0; y < h; y++)
        {
            int row = y * src.Stride;
            for (int x = 0; x < w; x++) alpha[y * w + x] = src.Pixels[row + x * 4 + 3];
        }

        // Fast separable max dilation for outer sticker rim
        byte[] tmp = new byte[w * h];
        byte[] dilated = new byte[w * h];
        int r = Math.Clamp(outlinePx, 2, 24);
        for (int y = 0; y < h; y++)
        {
            int rOff = y * w;
            for (int x = 0; x < w; x++)
            {
                byte m = 0;
                int x0 = Math.Max(0, x - r), x1 = Math.Min(w - 1, x + r);
                for (int kx = x0; kx <= x1; kx++) if (alpha[rOff + kx] > m) m = alpha[rOff + kx];
                tmp[rOff + x] = m;
            }
        }
        for (int y = 0; y < h; y++)
        {
            int y0 = Math.Max(0, y - r), y1 = Math.Min(h - 1, y + r);
            for (int x = 0; x < w; x++)
            {
                byte m = 0;
                for (int ky = y0; ky <= y1; ky++) if (tmp[ky * w + x] > m) m = tmp[ky * w + x];
                dilated[y * w + x] = m;
            }
        }

        // Composite: electric cobalt rim underneath crisp high-contrast B&W ink subject
        for (int y = 0; y < h; y++)
        {
            int sRow = y * src.Stride, dRow = y * dst.Stride;
            for (int x = 0; x < w; x++)
            {
                int aIdx = y * w + x;
                byte aSrc = alpha[aIdx];
                byte aRim = dilated[aIdx];
                if (aSrc == 0 && aRim == 0) continue;

                int si = sRow + x * 4, di = dRow + x * 4;
                // High-contrast ink B&W luminance, un-premultiplied into 0..1 before the curve.
                float af = aSrc / 255f;
                float lum = aSrc > 0 ? (0.299f * src.Pixels[si] + 0.587f * src.Pixels[si + 1] + 0.114f * src.Pixels[si + 2]) / (255f * aSrc) : 0f;
                float ink = Math.Clamp((lum - 0.36f) * 2.35f + 0.44f, 0f, 1f);
                float fgR = ink * 245f * af, fgG = ink * 245f * af, fgB = ink * 248f * af;

                float rimF = aRim / 255f;
                // Electric cobalt #1A5CFF
                float bgR = 26f * rimF, bgG = 92f * rimF, bgB = 255f * rimF;
                float keep = 1f - af;

                dst.Pixels[di] = (byte)Math.Clamp((int)(fgR + bgR * keep + 0.5f), 0, 255);
                dst.Pixels[di + 1] = (byte)Math.Clamp((int)(fgG + bgG * keep + 0.5f), 0, 255);
                dst.Pixels[di + 2] = (byte)Math.Clamp((int)(fgB + bgB * keep + 0.5f), 0, 255);
                dst.Pixels[di + 3] = (byte)Math.Clamp((int)((af + rimF * keep) * 255f + 0.5f), 0, 255);
            }
        }
        return dst;
    }

    /// <summary>
    /// Builds a monumental pitch-black silhouette surrounded by an authentic optical Chromatic Rim Glow
    /// (magenta shifted left + violet/cyan shifted right, softly feathered) matching reference 105–180!
    /// </summary>
    private static Surface BuildChromaticRimSilhouetteSurface(Surface src, int glowRadius)
    {
        int w = src.Width, h = src.Height;
        var dst = new Surface(w, h);
        float[] alpha = new float[w * h];
        for (int y = 0; y < h; y++)
        {
            int row = y * src.Stride;
            for (int x = 0; x < w; x++) alpha[y * w + x] = src.Pixels[row + x * 4 + 3] / 255f;
        }

        // Two-pass separable box blur of alpha for smooth optical halo
        float[] tmp = new float[w * h];
        float[] blur = new float[w * h];
        int r = Math.Clamp(glowRadius, 4, 28);
        float inv = 1f / (2 * r + 1);
        for (int pass = 0; pass < 2; pass++)
        {
            float[] input = pass == 0 ? alpha : blur;
            for (int y = 0; y < h; y++)
            {
                int rOff = y * w;
                float sum = 0;
                for (int k = -r; k <= r; k++) sum += input[rOff + Math.Clamp(k, 0, w - 1)];
                for (int x = 0; x < w; x++)
                {
                    tmp[rOff + x] = sum * inv;
                    sum += input[rOff + Math.Min(w - 1, x + r + 1)] - input[rOff + Math.Max(0, x - r)];
                }
            }
            for (int x = 0; x < w; x++)
            {
                float sum = 0;
                for (int k = -r; k <= r; k++) sum += tmp[Math.Clamp(k, 0, h - 1) * w + x];
                for (int y = 0; y < h; y++)
                {
                    blur[y * w + x] = sum * inv;
                    sum += tmp[Math.Min(h - 1, y + r + 1) * w + x] - tmp[Math.Max(0, y - r) * w + x];
                }
            }
        }

        int shift = Math.Max(4, r / 2);
        for (int y = 0; y < h; y++)
        {
            int dRow = y * dst.Stride;
            int rOff = y * w;
            for (int x = 0; x < w; x++)
            {
                float core = alpha[rOff + x];
                float leftHalo = blur[rOff + Math.Clamp(x + shift, 0, w - 1)];
                float rightHalo = blur[rOff + Math.Clamp(x - shift, 0, w - 1)];
                float haloA = Math.Clamp((leftHalo + rightHalo) * 0.65f, 0f, 1f);
                if (core <= 0.002f && haloA <= 0.002f) continue;

                // Magenta left dispersion (#FF1466) + violet-blue right dispersion (#6E2BFF)
                float hR = Math.Clamp(leftHalo * 0.95f + rightHalo * 0.40f, 0f, 1f) * 255f;
                float hG = Math.Clamp(leftHalo * 0.12f + rightHalo * 0.22f, 0f, 1f) * 255f;
                float hB = Math.Clamp(leftHalo * 0.45f + rightHalo * 0.98f, 0f, 1f) * 255f;

                // Pitch-black silhouette (#050508) over chromatic rim halo. A premultiplied pixel can
                // never carry more color than its own alpha, so the halo channels clamp against it.
                float keep = 1f - core;
                float opacity = Math.Clamp(core + haloA * keep, 0f, 1f);
                int di = dRow + x * 4;
                dst.Pixels[di] = PremultipliedChannel(5f * core + hR * keep, opacity);
                dst.Pixels[di + 1] = PremultipliedChannel(5f * core + hG * keep, opacity);
                dst.Pixels[di + 2] = PremultipliedChannel(8f * core + hB * keep, opacity);
                dst.Pixels[di + 3] = (byte)Math.Clamp((int)(opacity * 255f + 0.5f), 0, 255);
            }
        }
        return dst;
    }

    private static Surface StarSurface(int size, byte r, byte g, byte b)
    {
        size = Math.Clamp(size, 1, MaxStarSide);
        var s = new Surface(size, size);
        double cx = size * 0.5, cy = size * 0.5;
        double rOuter = size * 0.44, rInner = rOuter * 0.382;
        var pts = BuildStarPolygon(cx, cy, rOuter, rInner, -Math.PI * 0.5);
        for (int y = 0; y < size; y++)
        {
            int row = y * s.Stride;
            for (int x = 0; x < size; x++)
            {
                if (!PointInPolygon(x + 0.5, y + 0.5, pts)) continue;
                int idx = row + x * 4;
                s.Pixels[idx] = r; s.Pixels[idx + 1] = g; s.Pixels[idx + 2] = b; s.Pixels[idx + 3] = 255;
            }
        }
        return s;
    }

    private static Surface SingleStarMeteorSurface(int w, int h, double xEndFrac, double yEndFrac, double widthFrac, bool whiteCore)
    {
        var s = new Surface(Math.Max(1, w), Math.Max(1, h));
        w = s.Width; h = s.Height;
        double x1 = w * xEndFrac, y1 = h * yEndFrac;
        double x0 = x1 - h * 0.92, y0 = y1 + h * 0.92; // True 45° diagonal streak
        double bw = h * widthFrac;
        double vx = x1 - x0, vy = y1 - y0;
        double lenSq = vx * vx + vy * vy;

        // A zero-length streak axis has no direction to project onto, so it draws the star head only.
        if (lenSq > 0)
        {
            for (int y = 0; y < h; y++)
            {
                int row = y * s.Stride;
                for (int x = 0; x < w; x++)
                {
                    double px = x + 0.5, py = y + 0.5;
                    double t = ((px - x0) * vx + (py - y0) * vy) / lenSq;
                    if (t < -0.05 || t > 1.0) continue;
                    double projX = x0 + vx * t, projY = y0 + vy * t;
                    double dist = Math.Sqrt((px - projX) * (px - projX) + (py - projY) * (py - projY));
                    double halfW = bw * (0.28 + 0.72 * t);
                    if (dist > halfW + 1.2) continue;
                    double aa = Math.Clamp(halfW + 0.8 - dist, 0, 1);
                    bool inner = whiteCore && dist <= halfW * 0.52;
                    int idx = row + x * 4;
                    byte r = inner ? (byte)252 : (byte)230;
                    byte g = inner ? (byte)252 : (byte)12;
                    byte b = inner ? (byte)255 : (byte)24;
                    s.Pixels[idx] = (byte)(r * aa);
                    s.Pixels[idx + 1] = (byte)(g * aa);
                    s.Pixels[idx + 2] = (byte)(b * aa);
                    s.Pixels[idx + 3] = (byte)(255 * aa);
                }
            }
        }

        var pts = BuildStarPolygon(x1, y1, bw * 1.48, bw * 0.56, -Math.PI * 0.5);
        int minX = Math.Max(0, (int)(x1 - bw * 1.6)), maxX = Math.Min(w - 1, (int)(x1 + bw * 1.6));
        int minY = Math.Max(0, (int)(y1 - bw * 1.6)), maxY = Math.Min(h - 1, (int)(y1 + bw * 1.6));
        byte sr = whiteCore ? (byte)252 : (byte)234;
        byte sg = whiteCore ? (byte)252 : (byte)14;
        byte sb = whiteCore ? (byte)255 : (byte)26;
        for (int y = minY; y <= maxY; y++)
        {
            int row = y * s.Stride;
            for (int x = minX; x <= maxX; x++)
            {
                if (!PointInPolygon(x + 0.5, y + 0.5, pts)) continue;
                int idx = row + x * 4;
                s.Pixels[idx] = sr; s.Pixels[idx + 1] = sg; s.Pixels[idx + 2] = sb; s.Pixels[idx + 3] = 255;
            }
        }
        return s;
    }

    private static Surface FeatheredPlumeSweepSurface(int w, int h, int seed)
    {
        var s = new Surface(Math.Max(1, w), Math.Max(1, h));
        w = s.Width; h = s.Height;
        // Smooth elliptical dark shadow mass with soft optical feathering (no jagged sine teeth!)
        double cx = w * 0.5, cy = h * 0.5;
        double rx = w * 0.44, ry = h * 0.62;
        double tilt = (seed % 3 - 1) * 0.14;
        for (int y = 0; y < h; y++)
        {
            int row = y * s.Stride;
            double dy = (y + 0.5 - cy) / ry;
            for (int x = 0; x < w; x++)
            {
                double dx = (x + 0.5 - cx) / rx + dy * tilt;
                double d = Math.Sqrt(dx * dx + dy * dy);
                if (d >= 1.0) continue;
                double a = Math.Clamp((1.0 - d) / 0.36, 0, 1);
                a = a * a * (3 - 2 * a);
                int idx = row + x * 4;
                s.Pixels[idx] = (byte)(6 * a);
                s.Pixels[idx + 1] = (byte)(6 * a);
                s.Pixels[idx + 2] = (byte)(10 * a);
                s.Pixels[idx + 3] = (byte)(255 * a);
            }
        }
        return s;
    }

    private static Surface DramaticVignetteSurface(int w, int h, double strength)
    {
        var s = new Surface(Math.Max(1, w), Math.Max(1, h));
        w = s.Width; h = s.Height;
        double cx = w * 0.5, cy = h * 0.5;
        for (int y = 0; y < h; y++)
        {
            int row = y * s.Stride;
            double ny = (y + 0.5 - cy) / (h * 0.5);
            for (int x = 0; x < w; x++)
            {
                double nx = (x + 0.5 - cx) / (w * 0.5);
                double r = Math.Sqrt(nx * nx * 0.85 + ny * ny * 1.15);
                double v = Math.Clamp((r - 0.52) / 0.62, 0, 1);
                double a = v * v * strength;
                if (a <= 0.004) continue;
                int idx = row + x * 4;
                s.Pixels[idx] = (byte)(4 * a);
                s.Pixels[idx + 1] = (byte)(4 * a);
                s.Pixels[idx + 2] = (byte)(8 * a);
                s.Pixels[idx + 3] = (byte)(255 * a);
            }
        }
        return s;
    }

    private static Surface StarkWhiteVignetteSurface(int w, int h)
    {
        var s = new Surface(Math.Max(1, w), Math.Max(1, h));
        w = s.Width; h = s.Height;
        double cx = w * 0.5, cy = h * 0.5;
        for (int y = 0; y < h; y++)
        {
            int row = y * s.Stride;
            double ny = (y + 0.5 - cy) / (h * 0.5);
            for (int x = 0; x < w; x++)
            {
                double nx = (x + 0.5 - cx) / (w * 0.5);
                double r = Math.Sqrt(nx * nx + ny * ny);
                double shade = 1.0 - Math.Clamp((r - 0.65) * 0.22, 0, 0.22);
                int idx = row + x * 4;
                s.Pixels[idx] = (byte)(238 * shade);
                s.Pixels[idx + 1] = (byte)(242 * shade);
                s.Pixels[idx + 2] = (byte)(248 * shade);
                s.Pixels[idx + 3] = 255;
            }
        }
        return s;
    }

    private static Surface GlowingCrimsonAbyssSurface(int w, int h)
    {
        var s = new Surface(Math.Max(1, w), Math.Max(1, h));
        w = s.Width; h = s.Height;
        double cx = w * 0.5, cy = h * 0.5;
        for (int y = 0; y < h; y++)
        {
            int row = y * s.Stride;
            double ny = (y + 0.5 - cy) / (h * 0.5);
            for (int x = 0; x < w; x++)
            {
                double nx = (x + 0.5 - cx) / (w * 0.5);
                double r = Math.Sqrt(nx * nx + ny * ny);
                double falloff = 1.0 - Math.Clamp(r * 0.52, 0, 0.68);
                int idx = row + x * 4;
                s.Pixels[idx] = (byte)Math.Clamp((int)(218 * falloff + 24), 0, 255);
                s.Pixels[idx + 1] = (byte)Math.Clamp((int)(10 * falloff), 0, 255);
                s.Pixels[idx + 2] = (byte)Math.Clamp((int)(20 * falloff + 4), 0, 255);
                s.Pixels[idx + 3] = 255;
            }
        }
        return s;
    }

    private static Surface SoftGlowingCrimsonPortalSurface(int w, int h)
    {
        var s = new Surface(Math.Max(1, w), Math.Max(1, h));
        w = s.Width; h = s.Height;
        double cx = w * 0.5, cy = h * 0.5;
        double hw = w * 0.30, hh = h * 0.40;
        for (int y = 0; y < h; y++)
        {
            int row = y * s.Stride;
            double dy = Math.Abs(y + 0.5 - cy) - hh;
            for (int x = 0; x < w; x++)
            {
                double dx = Math.Abs(x + 0.5 - cx) - hw;
                double outsideDist = Math.Sqrt(Math.Max(0, dx) * Math.Max(0, dx) + Math.Max(0, dy) * Math.Max(0, dy));
                double glow = Math.Exp(-outsideDist / 38.0);
                if (glow < 0.02) continue;
                bool inside = dx <= 0 && dy <= 0;
                double innerGrad = inside ? (1.0 - Math.Clamp(Math.Sqrt(Math.Pow((x - cx) / hw, 2) + Math.Pow((y - cy) / hh, 2)) * 0.35, 0, 0.45)) : 0;
                double a = inside ? 0.92 : glow * 0.72;
                int idx = row + x * 4;
                double r = inside ? (252 * (0.78 + 0.22 * innerGrad)) : 235;
                double g = inside ? (22 + 28 * innerGrad) : 14;
                double b = inside ? (32 + 18 * innerGrad) : 26;
                s.Pixels[idx] = (byte)Math.Clamp((int)(r * a), 0, 255);
                s.Pixels[idx + 1] = (byte)Math.Clamp((int)(g * a), 0, 255);
                s.Pixels[idx + 2] = (byte)Math.Clamp((int)(b * a), 0, 255);
                s.Pixels[idx + 3] = (byte)Math.Clamp((int)(255 * a), 0, 255);
            }
        }
        return s;
    }

    private static (double X, double Y)[] BuildStarPolygon(double cx, double cy, double rOuter, double rInner, double startAngle)
    {
        var pts = new (double X, double Y)[10];
        for (int i = 0; i < 10; i++)
        {
            double ang = startAngle + i * Math.PI / 5.0;
            double rad = (i % 2 == 0) ? rOuter : rInner;
            pts[i] = (cx + Math.Cos(ang) * rad, cy + Math.Sin(ang) * rad);
        }
        return pts;
    }

    private static bool PointInPolygon(double x, double y, (double X, double Y)[] poly)
    {
        bool inside = false;
        for (int i = 0, j = poly.Length - 1; i < poly.Length; j = i++)
        {
            bool intersect = ((poly[i].Y > y) != (poly[j].Y > y))
                && (x < (poly[j].X - poly[i].X) * (y - poly[i].Y) / (poly[j].Y - poly[i].Y) + poly[i].X);
            if (intersect) inside = !inside;
        }
        return inside;
    }
}
