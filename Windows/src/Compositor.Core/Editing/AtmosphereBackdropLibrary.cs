namespace Compositor.Core;

/// <summary>
/// After Effects grade atmosphere backdrops, generated from nothing but arithmetic: a cyberpunk
/// three-dimensional neon grid horizon, a hyperspace starfield jump, a volumetric smoke stack and a
/// cinematic two color gradient sky. Creators and agents get a film grade plate in one call instead
/// of hunting for stock footage, and every plate is already in the document's own pixel space, so it
/// travels with the project and needs no external asset.
/// <para>
/// Each preset is deterministic: the same arguments always rasterize the same bytes, because the
/// fields are drawn from seeded lattices rather than from a random source. The animation is real
/// motion, not a fade: the grid rushes at the floor plane, the stars stream outward from the jump
/// point, the smoke layers drift past each other in parallax, and the sky's palette shifts through
/// a second gradient. Only a bounded number of keys are written (at most
/// <see cref="MaxCurveSamples"/> per curve), so a preset never eats the keyframe budget of a shot.
/// </para>
/// <para>
/// Every preset opens one detached automation draft, writes its layers, clips, settings and keys
/// there, and publishes a single history step: one <c>Undo()</c> puts the document back exactly as
/// it was, timeline included. Clips are closed on <c>[startFrame, endFrame)</c> with
/// <see cref="EditorDocument.SetAnimationClip"/>, so a backdrop renders on exactly the requested
/// frames and frames on either side stay byte identical to the untouched shot. Nothing is written
/// when a request is refused: a window outside the timeline, a color whose channels are not finite
/// sRGB values, or a canvas whose generated surfaces cannot fit the document pixel budget returns
/// <see langword="null"/> and leaves the document alone. A numeric argument that is NaN or infinite
/// falls back to its documented default, and a finite one outside its documented range is clamped,
/// so no caller can poison the pixels with an arithmetic accident.
/// </para>
/// </summary>
public static class AtmosphereBackdropLibrary
{
    // --- Public limits and defaults ---

    /// <summary>Shortest window a preset accepts, in frames: the clip must stay open for at least one frame.</summary>
    public const int MinimumClipFrames = 2;

    /// <summary>Timeline length a preset creates when the document has no timeline yet, in frames.</summary>
    public const int DefaultTimelineFrames = 180;

    /// <summary>Frame rate used when the document has no timeline yet, matching the project default.</summary>
    public const int DefaultFramesPerSecond = 24;

    /// <summary>Horizon height <see cref="ApplyCyberpunkGridHorizon"/> uses, as a fraction of the canvas height.</summary>
    public const double DefaultHorizonFrac = .55;

    /// <summary>Lowest horizon the cyberpunk grid accepts, as a fraction of the canvas height.</summary>
    public const double MinHorizonFrac = .18;

    /// <summary>Highest horizon the cyberpunk grid accepts, as a fraction of the canvas height.</summary>
    public const double MaxHorizonFrac = .92;

    /// <summary>Star count <see cref="ApplyHyperspaceStarfield"/> uses when none is passed.</summary>
    public const int DefaultStarCount = 160;

    /// <summary>Fewest stars a hyperspace jump accepts: below this the field reads as dust, not stars.</summary>
    public const int MinStarCount = 8;

    /// <summary>Most stars a hyperspace jump accepts, so a request cannot stall the editor.</summary>
    public const int MaxStarCount = 4_000;

    /// <summary>Seed every seeded preset uses when none is passed, so a plate reproduces until told otherwise.</summary>
    public const int DefaultSeed = 42;

    /// <summary>Layer opacity <see cref="ApplyVolumetricSmokeLayer"/> uses when none is passed.</summary>
    public const double DefaultSmokeOpacity = .55;

    /// <summary>Lowest smoke opacity a request can ask for; zero renders the stack invisible but valid.</summary>
    public const double MinSmokeOpacity = 0;

    /// <summary>Highest smoke opacity a request can ask for.</summary>
    public const double MaxSmokeOpacity = 1;

    // --- Fixed tuning ---

    /// <summary>Keys one animated curve receives at most: enough for a smooth arc, far under the ceiling.</summary>
    public const int MaxCurveSamples = 24;

    /// <summary>Share of the canvas width the sun's surface spans.</summary>
    private const double SunSurfaceFraction = .52;

    /// <summary>Vertical push the cyberpunk floor makes across its window, as a scale multiplier.</summary>
    private const double GridRushDepth = .32;

    /// <summary>Horizontal spread of the same push: a dolly grows the fan less than it grows the depth.</summary>
    private const double GridRushSpread = .12;

    /// <summary>Distance between neighbouring floor rows, in powers of the distance from the horizon.</summary>
    private const double GridRowPitch = .74;

    /// <summary>Floor rows closer to the horizon than this are not rasterized: they would alias into a smear.</summary>
    private const double MinGridRowFraction = .004;

    /// <summary>Rays fanning out of the vanishing point, spread evenly around the horizon in both directions.</summary>
    private const int GridRayCount = 28;

    /// <summary>Stars are drawn as radial streaks this many times their starting radius, on the far sheet.</summary>
    private const double VoidStreakElongation = .55;

    /// <summary>The near sheet streaks far longer than the void, which is what reads as the jump.</summary>
    private const double NearStreakElongation = 1.6;

    /// <summary>Smoke drift across its window, as a fraction of the short canvas side.</summary>
    private const double SmokeDriftFraction = .09;

    /// <summary>Smoke surface margin over the canvas, so a drifting layer never uncovers an edge.</summary>
    public const double SmokeSurfaceMargin = 1.35;

    /// <summary>Scale a smoke layer swells to at the midpoint of its window.</summary>
    private const double SmokeBreathScale = .07;

    /// <summary>Peak opacity of the cinematic sky's shifted palette, before it crossfades back out.</summary>
    private const double GradientShiftPeak = .85;

    /// <summary>Octaves of the nebula veil behind the starfield: a soft haze, not a visible lattice.</summary>
    private const int NebulaOctaves = 3;

    /// <summary>Octaves of the smoke density field: soft volumes, so the fine detail stays subordinate.</summary>
    private const int SmokeOctaves = 4;

    /// <summary>Sampling budget of one smoke volume, so a huge canvas costs a bounded number of samples.</summary>
    private const int SmokeSampleBudget = 2_000_000;

    /// <summary>Horizontal slices the synthwave sun is cut into.</summary>
    private const double SunSlices = 11;

    /// <summary>Largest fraction of a channel a gradient dither may add, in 0–255 units.</summary>
    private const double DitherUnits = .45;

    /// <summary>Default neon accent: cyan, which reads as a cyberpunk night on any grade.</summary>
    private static readonly AdjustmentColor DefaultAccent = new(.15, .95, 1.0);

    /// <summary>Default smoke tint: a dark crimson volume that sits over a lit shot without washing it.</summary>
    private static readonly AdjustmentColor DefaultSmokeTint = new(.62, .07, .12);

    /// <summary>Fixed seed of the cyberpunk plate, which has no seed argument.</summary>
    private const int CyberpunkSeed = 0x5F3A_2C11;

    private const double TwoPi = 2 * Math.PI;

    // --- Preset 1: cyberpunk grid horizon ---

    /// <summary>
    /// Lays a three-dimensional neon grid floor under a glowing horizon sun, the classic cyberpunk
    /// plate: a violet night sky above <paramref name="horizonFrac"/> of the canvas, a sliced neon sun
    /// sitting on the horizon, and a perspective grid of rows and rays rushing toward the camera
    /// below it. The floor is pushed at the vanishing point, so the rows accelerate toward the viewer
    /// while the fan barely widens, and the sun pulses once across the window.
    /// </summary>
    /// <param name="doc">Document to edit; the whole plate lands on one undo step.</param>
    /// <param name="startFrame">First frame the plate is visible on; must be 0 or later.</param>
    /// <param name="endFrame">Frame the clips end before, giving <c>[startFrame, endFrame)</c>; the span
    /// must be at least <see cref="MinimumClipFrames"/> frames and inside
    /// <see cref="ProjectTimeline.MaxFrames"/>.</param>
    /// <param name="horizonFrac">Horizon height as a fraction of the canvas height, clamped to
    /// <see cref="MinHorizonFrac"/>–<see cref="MaxHorizonFrac"/>; a NaN or infinite value falls back to
    /// <see cref="DefaultHorizonFrac"/>.</param>
    /// <param name="accentColor">Neon accent for the grid, the horizon glow and the sun's rim; each
    /// channel must be a finite value from 0 to 1. <see langword="null"/> uses cyan.</param>
    /// <returns>The grid layer, or <see langword="null"/> when the range, the accent color, the canvas
    /// or the document pixel budget refuses the preset, in which case nothing was written.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is null.</exception>
    public static ProjectLayerRecord? ApplyCyberpunkGridHorizon(
        EditorDocument doc,
        int startFrame,
        int endFrame,
        double horizonFrac = DefaultHorizonFrac,
        AdjustmentColor? accentColor = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!ValidClip(startFrame, endFrame) || accentColor is { IsValid: false }) return null;

        int width = doc.Snapshot.Manifest.Width, height = doc.Snapshot.Manifest.Height;
        double horizon = Finite(horizonFrac, DefaultHorizonFrac, MinHorizonFrac, MaxHorizonFrac);
        var accent = accentColor ?? DefaultAccent;
        int sunWidth = Math.Max(2, (int)Math.Round(width * SunSurfaceFraction, MidpointRounding.AwayFromZero));
        int sunHeight = Math.Max(2, (int)Math.Round(height * SunSurfaceFraction, MidpointRounding.AwayFromZero));
        if (!FitsBudget(doc, (width, height), (sunWidth, sunHeight), (width, height))) return null;

        double horizonY = height * horizon;
        double baseCenterY = height * .5;
        var sky = CyberpunkSkySurface(width, height, horizon, accent);
        var sun = CyberpunkSunSurface(sunWidth, sunHeight, accent);
        var grid = CyberpunkGridSurface(width, height, horizon, accent);

        int fps = FramesPerSecond(doc);
        int duration = Duration(doc, endFrame);
        ProjectLayerRecord? gridLayer = null;
        bool ok = true;
        try
        {
            var edit = doc.PrepareAutomation(draft =>
            {
                ok &= draft.SetAnimationSettings(duration, fps, draft.Snapshot.Manifest.Timeline?.Loop ?? true);

                draft.Snapshot.Manifest.ActiveLayerId = null;
                var skyLayer = draft.ImportImage(sky, "Atmosphere_CyberpunkSky");
                ok &= draft.SetAnimationClip(skyLayer.Id, startFrame, endFrame);

                draft.Snapshot.Manifest.ActiveLayerId = null;
                var sunLayer = draft.ImportImage(sun, "Atmosphere_CyberpunkSun");
                sunLayer.BlendMode = LayerBlendMode.Screen;
                Place(sunLayer, width * .5, horizonY - sunHeight * .04, sunWidth, sunHeight);
                ok &= draft.SetAnimationClip(sunLayer.Id, startFrame, endFrame);
                // One slow pulse: the sun swells and brightens through the middle of the window and is
                // back at rest on both edges, so the plate breathes instead of strobing.
                ok &= Keys(draft, sunLayer.Id, startFrame, endFrame, progress =>
                {
                    double pulse = .5 - .5 * Math.Cos(TwoPi * progress);
                    return new Dictionary<AnimationProperty, double>
                    {
                        [AnimationProperty.ScaleX] = 1 + .06 * pulse,
                        [AnimationProperty.ScaleY] = 1 + .06 * pulse,
                        [AnimationProperty.Opacity] = .88 + .12 * pulse,
                    };
                });

                draft.Snapshot.Manifest.ActiveLayerId = null;
                gridLayer = draft.ImportImage(grid, "Atmosphere_CyberpunkGrid");
                ok &= draft.SetAnimationClip(gridLayer.Id, startFrame, endFrame);
                // The floor is scaled around the horizon, not around its own center: the vanishing point
                // stays welded to the sun while the rows rush toward the bottom of the frame.
                ok &= Keys(draft, gridLayer.Id, startFrame, endFrame, progress =>
                {
                    double rush = progress * progress;
                    double scaleY = 1 + GridRushDepth * rush;
                    double scaleX = 1 + GridRushSpread * rush;
                    return new Dictionary<AnimationProperty, double>
                    {
                        [AnimationProperty.ScaleX] = scaleX,
                        [AnimationProperty.ScaleY] = scaleY,
                        [AnimationProperty.PositionX] = width * .5,
                        [AnimationProperty.PositionY] = horizonY + scaleY * (baseCenterY - horizonY),
                    };
                });

                if (gridLayer is not null) draft.Snapshot.Manifest.ActiveLayerId = gridLayer.Id;
            }, "AtmosphereCyberpunkGridHorizon");
            return ok && edit.Commit() ? gridLayer : null;
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or ProjectFormatException)
        {
            return null;
        }
    }

    // --- Preset 2: hyperspace starfield ---

    /// <summary>
    /// Opens a hyperspace jump: a deep nebula void threaded with radial star streaks, plus a second
    /// sheet of long bright streaks that races outward faster. Both sheets are scaled around the exact
    /// center of the canvas, so every baked streak travels along its own radius and the field reads as
    /// stars streaming past the camera instead of a picture being blown up.
    /// </summary>
    /// <param name="doc">Document to edit; the whole jump lands on one undo step.</param>
    /// <param name="startFrame">First frame the jump is visible on; must be 0 or later.</param>
    /// <param name="endFrame">Frame the clips end before, giving <c>[startFrame, endFrame)</c>; the span
    /// must be at least <see cref="MinimumClipFrames"/> frames and inside
    /// <see cref="ProjectTimeline.MaxFrames"/>.</param>
    /// <param name="starCount">Stars on the far sheet, <see cref="MinStarCount"/>–<see cref="MaxStarCount"/>;
    /// the near sheet carries a sixth as many, and values outside the range refuse the call.</param>
    /// <param name="seed">Deterministic seed: the same seed reproduces the same star field.</param>
    /// <returns>The far starfield layer, or <see langword="null"/> when the range, the star count, the
    /// canvas or the document pixel budget refuses the preset, in which case nothing was written.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is null.</exception>
    public static ProjectLayerRecord? ApplyHyperspaceStarfield(
        EditorDocument doc,
        int startFrame,
        int endFrame,
        int starCount = DefaultStarCount,
        int seed = DefaultSeed)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!ValidClip(startFrame, endFrame) || starCount is < MinStarCount or > MaxStarCount) return null;

        int width = doc.Snapshot.Manifest.Width, height = doc.Snapshot.Manifest.Height;
        if (!FitsBudget(doc, (width, height), (width, height))) return null;

        var voidSurface = HyperspaceVoidSurface(width, height, starCount, seed);
        var nearSurface = HyperspaceStreakSurface(width, height, starCount, seed);

        int fps = FramesPerSecond(doc);
        int duration = Duration(doc, endFrame);
        ProjectLayerRecord? voidLayer = null;
        bool ok = true;
        try
        {
            var edit = doc.PrepareAutomation(draft =>
            {
                ok &= draft.SetAnimationSettings(duration, fps, draft.Snapshot.Manifest.Timeline?.Loop ?? true);

                draft.Snapshot.Manifest.ActiveLayerId = null;
                voidLayer = draft.ImportImage(voidSurface, "Atmosphere_HyperspaceVoid");
                ok &= draft.SetAnimationClip(voidLayer.Id, startFrame, endFrame);
                ok &= Keys(draft, voidLayer.Id, startFrame, endFrame, progress =>
                {
                    // A jump accelerates: the growth is a power of the window's progress, not a ramp.
                    double zoom = 1 + 1.7 * Math.Pow(progress, 1.7);
                    return new Dictionary<AnimationProperty, double>
                    {
                        [AnimationProperty.ScaleX] = zoom,
                        [AnimationProperty.ScaleY] = zoom,
                        [AnimationProperty.PositionX] = width * .5,
                        [AnimationProperty.PositionY] = height * .5,
                    };
                });

                draft.Snapshot.Manifest.ActiveLayerId = null;
                var nearLayer = draft.ImportImage(nearSurface, "Atmosphere_HyperspaceStreaks");
                nearLayer.BlendMode = LayerBlendMode.Screen;
                ok &= draft.SetAnimationClip(nearLayer.Id, startFrame, endFrame);
                ok &= Keys(draft, nearLayer.Id, startFrame, endFrame, progress =>
                {
                    double zoom = 1 + 2.6 * Math.Pow(progress, 2.1);
                    return new Dictionary<AnimationProperty, double>
                    {
                        [AnimationProperty.ScaleX] = zoom,
                        [AnimationProperty.ScaleY] = zoom,
                        [AnimationProperty.PositionX] = width * .5,
                        [AnimationProperty.PositionY] = height * .5,
                        [AnimationProperty.Opacity] = .2 + .8 * progress,
                    };
                });

                if (voidLayer is not null) draft.Snapshot.Manifest.ActiveLayerId = voidLayer.Id;
            }, "AtmosphereHyperspaceStarfield");
            return ok && edit.Commit() ? voidLayer : null;
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or ProjectFormatException)
        {
            return null;
        }
    }

    // --- Preset 3: volumetric smoke layer ---

    /// <summary>
    /// Stacks three soft fractal smoke volumes, each on its own tint and its own drift, over the shot
    /// as one undoable ambience layer. The surfaces are oversized and every layer is scaled up a
    /// little as it slides, so the volumes overlap into depth and no edge can ever be uncovered; the
    /// requested opacity becomes each layer's own opacity, which the editor can retune afterwards.
    /// </summary>
    /// <param name="doc">Document to edit; the whole stack lands on one undo step.</param>
    /// <param name="startFrame">First frame the smoke is visible on; must be 0 or later.</param>
    /// <param name="endFrame">Frame the clips end before, giving <c>[startFrame, endFrame)</c>; the span
    /// must be at least <see cref="MinimumClipFrames"/> frames and inside
    /// <see cref="ProjectTimeline.MaxFrames"/>.</param>
    /// <param name="color">sRGB tint of the smoke, each channel from 0 to 1; the three volumes are
    /// different brightnesses of it. <see langword="null"/> uses a dark crimson.</param>
    /// <param name="opacity">Layer opacity of the densest volume, clamped to
    /// <see cref="MinSmokeOpacity"/>–<see cref="MaxSmokeOpacity"/>; a NaN or infinite value falls back
    /// to <see cref="DefaultSmokeOpacity"/>.</param>
    /// <param name="seed">Deterministic seed: the same seed reproduces the same volumes and drift.</param>
    /// <returns>The front smoke layer, or <see langword="null"/> when the range, the tint, the canvas or
    /// the document pixel budget refuses the preset, in which case nothing was written.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is null.</exception>
    public static ProjectLayerRecord? ApplyVolumetricSmokeLayer(
        EditorDocument doc,
        int startFrame,
        int endFrame,
        AdjustmentColor? color = null,
        double opacity = DefaultSmokeOpacity,
        int seed = DefaultSeed)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!ValidClip(startFrame, endFrame) || color is { IsValid: false }) return null;

        int width = doc.Snapshot.Manifest.Width, height = doc.Snapshot.Manifest.Height;
        double strength = Finite(opacity, DefaultSmokeOpacity, MinSmokeOpacity, MaxSmokeOpacity);
        var tint = color ?? DefaultSmokeTint;
        var (surfaceWidth, surfaceHeight) = Oversized(width, height, SmokeSurfaceMargin);
        if (!FitsBudget(doc, (surfaceWidth, surfaceHeight), (surfaceWidth, surfaceHeight), (surfaceWidth, surfaceHeight)))
            return null;

        // Three volumes, back to front: a dim body, a mid veil and a brighter front wisp.
        double[] weights = [.55, .42, .32];
        double[] angles = [.32, -.55, 1.15];
        double[] brightness = [.62, .78, .94];
        var surfaces = new Surface[weights.Length];
        for (int index = 0; index < surfaces.Length; index++)
            surfaces[index] = VolumetricSmokeSurface(surfaceWidth, surfaceHeight, tint, seed + index * 977, brightness[index]);

        // Drift is clamped to the margin the oversized surface actually gained, so a canvas clamped at
        // the maximum side keeps its edges covered instead of sliding off them.
        double reach = SmokeDriftFraction * Math.Min(width, height);
        double spareX = Math.Max(0, (surfaceWidth - width) * .5 - .5);
        double spareY = Math.Max(0, (surfaceHeight - height) * .5 - .5);
        double centerX = width * .5, centerY = height * .5;

        int fps = FramesPerSecond(doc);
        int duration = Duration(doc, endFrame);
        ProjectLayerRecord? frontLayer = null;
        bool ok = true;
        try
        {
            var edit = doc.PrepareAutomation(draft =>
            {
                ok &= draft.SetAnimationSettings(duration, fps, draft.Snapshot.Manifest.Timeline?.Loop ?? true);
                for (int index = 0; index < surfaces.Length; index++)
                {
                    var surface = surfaces[index];
                    double shiftX = Math.Clamp(Math.Cos(angles[index]) * reach, -spareX, spareX);
                    double shiftY = Math.Clamp(Math.Sin(angles[index]) * reach, -spareY, spareY);

                    draft.Snapshot.Manifest.ActiveLayerId = null;
                    var layer = draft.ImportImage(surface, $"Atmosphere_Smoke_{index + 1}");
                    Centered(layer, width, height);
                    layer.Opacity = Math.Clamp(strength * weights[index], 0, 1);
                    frontLayer = layer;
                    ok &= draft.SetAnimationClip(layer.Id, startFrame, endFrame);
                    ok &= Keys(draft, layer.Id, startFrame, endFrame, progress =>
                    {
                        double eased = progress * progress * (3 - 2 * progress);
                        double breath = 1 + SmokeBreathScale * Math.Sin(Math.PI * progress);
                        return new Dictionary<AnimationProperty, double>
                        {
                            [AnimationProperty.PositionX] = centerX + shiftX * (2 * eased - 1),
                            [AnimationProperty.PositionY] = centerY + shiftY * (2 * eased - 1),
                            [AnimationProperty.ScaleX] = breath,
                            [AnimationProperty.ScaleY] = breath,
                        };
                    });
                }
                if (frontLayer is not null) draft.Snapshot.Manifest.ActiveLayerId = frontLayer.Id;
            }, "AtmosphereVolumetricSmoke");
            return ok && edit.Commit() ? frontLayer : null;
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or ProjectFormatException)
        {
            return null;
        }
    }

    // --- Preset 4: cinematic gradient sky ---

    /// <summary>
    /// Paints a smooth two color sky with a film density curve and a one step dither, so a wide flat
    /// gradient never bands. With <paramref name="animateShift"/> a second gradient — the same sky
    /// warmed toward a golden dusk — crossfades in through the middle of the window and back out, which
    /// reads as a sky slowly changing its mind while the shot plays.
    /// </summary>
    /// <param name="doc">Document to edit; the whole sky lands on one undo step.</param>
    /// <param name="startFrame">First frame the sky is visible on; must be 0 or later.</param>
    /// <param name="endFrame">Frame the clips end before, giving <c>[startFrame, endFrame)</c>; the span
    /// must be at least <see cref="MinimumClipFrames"/> frames and inside
    /// <see cref="ProjectTimeline.MaxFrames"/>.</param>
    /// <param name="topColor">Sky color at the top of the frame; each channel must be a finite value
    /// from 0 to 1.</param>
    /// <param name="bottomColor">Sky color at the bottom of the frame; each channel must be a finite
    /// value from 0 to 1.</param>
    /// <param name="animateShift">Whether the warmed palette crossfades across the window. False paints
    /// one static gradient.</param>
    /// <returns>The base sky layer, or <see langword="null"/> when the range, either color, the canvas
    /// or the document pixel budget refuses the preset, in which case nothing was written.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is null.</exception>
    public static ProjectLayerRecord? ApplyCinemaGradientSky(
        EditorDocument doc,
        int startFrame,
        int endFrame,
        AdjustmentColor topColor,
        AdjustmentColor bottomColor,
        bool animateShift = true)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!ValidClip(startFrame, endFrame) || topColor is null || bottomColor is null
            || !topColor.IsValid || !bottomColor.IsValid)
            return null;

        int width = doc.Snapshot.Manifest.Width, height = doc.Snapshot.Manifest.Height;
        if (!FitsBudget(doc, (width, height), animateShift ? (width, height) : (0, 0))) return null;

        var sky = GradientSurface(width, height, topColor, bottomColor, DefaultSeed);
        var shift = animateShift ? GradientSurface(width, height, Warm(topColor), Warm(bottomColor), DefaultSeed + 7) : null;

        int fps = FramesPerSecond(doc);
        int duration = Duration(doc, endFrame);
        ProjectLayerRecord? skyLayer = null;
        bool ok = true;
        try
        {
            var edit = doc.PrepareAutomation(draft =>
            {
                ok &= draft.SetAnimationSettings(duration, fps, draft.Snapshot.Manifest.Timeline?.Loop ?? true);

                draft.Snapshot.Manifest.ActiveLayerId = null;
                skyLayer = draft.ImportImage(sky, "Atmosphere_CinemaSky");
                ok &= draft.SetAnimationClip(skyLayer.Id, startFrame, endFrame);

                if (shift is not null)
                {
                    draft.Snapshot.Manifest.ActiveLayerId = null;
                    var shiftLayer = draft.ImportImage(shift, "Atmosphere_CinemaSkyShift");
                    ok &= draft.SetAnimationClip(shiftLayer.Id, startFrame, endFrame);
                    // Zero on both edges, full in the middle: the palette leaves the shot exactly as it
                    // found it, and the last frame carries no trace of the shift.
                    ok &= Keys(draft, shiftLayer.Id, startFrame, endFrame, progress =>
                        new Dictionary<AnimationProperty, double>
                        {
                            [AnimationProperty.Opacity] = GradientShiftPeak * Math.Sin(Math.PI * progress),
                        });
                    draft.Snapshot.Manifest.ActiveLayerId = skyLayer.Id;
                }
            }, "AtmosphereCinemaGradientSky");
            return ok && edit.Commit() ? skyLayer : null;
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or ProjectFormatException)
        {
            return null;
        }
    }

    // --- Argument and budget guards ---

    /// <summary>True when <c>[startFrame, endFrame)</c> is a legal clip of at least two frames.</summary>
    private static bool ValidClip(int startFrame, int endFrame) =>
        startFrame >= 0 && endFrame <= ProjectTimeline.MaxFrames && endFrame >= startFrame + (long)MinimumClipFrames;

    /// <summary>Reads a number, falling back when it is not finite and clamping it into its range.</summary>
    private static double Finite(double value, double fallback, double minimum, double maximum) =>
        double.IsFinite(value) ? Math.Clamp(value, minimum, maximum) : fallback;

    /// <summary>Frame rate of the document's timeline, or the project default when it has none.</summary>
    private static int FramesPerSecond(EditorDocument doc) =>
        doc.Snapshot.Manifest.Timeline?.FramesPerSecond ?? DefaultFramesPerSecond;

    /// <summary>Timeline length that holds <paramref name="endFrame"/> without shrinking the current one.</summary>
    private static int Duration(EditorDocument doc, int endFrame) =>
        Math.Max(doc.Snapshot.Manifest.Timeline?.DurationFrames ?? DefaultTimelineFrames, endFrame);

    /// <summary>Pixels the snapshot already holds, counted the way the automation draft counts them.</summary>
    private static long Pixels(ProjectSnapshot snapshot)
    {
        long used = 0;
        foreach (var image in snapshot.Images.Values) used += image.PixelCount;
        foreach (var mask in snapshot.Masks.Values) used += (long)mask.Width * mask.Height;
        return used;
    }

    /// <summary>
    /// True when the surfaces a preset is about to rasterize still fit the per-surface limit and the
    /// document pixel budget. Generating pixels the draft would reject afterwards is the one failure
    /// path this library must never take, so the check runs before a single byte is allocated.
    /// </summary>
    private static bool FitsBudget(EditorDocument doc, params (int Width, int Height)[] surfaces)
    {
        long used = Pixels(doc.Snapshot);
        foreach (var (width, height) in surfaces)
        {
            if (width <= 0 || height <= 0) continue;
            if (width > Limits.MaxSide || height > Limits.MaxSide) return false;
            long pixels = (long)width * height;
            if (pixels > Limits.MaxSurfacePixels) return false;
            used += pixels;
        }
        return used <= Limits.DocumentPixelBudget;
    }

    /// <summary>
    /// A surface that covers the canvas plus a margin, used by the drifting smoke layers. A canvas
    /// clamped at the maximum side simply gains less room instead of failing.
    /// </summary>
    private static (int Width, int Height) Oversized(int width, int height, double margin) =>
        (Math.Max(width, Math.Min(Limits.MaxSide, (int)Math.Ceiling(width * margin))),
         Math.Max(height, Math.Min(Limits.MaxSide, (int)Math.Ceiling(height * margin))));

    // --- Keyframe plumbing ---

    /// <summary>
    /// Samples one animated layer across <c>[startFrame, endFrame)</c> and writes the samples as
    /// smooth keys. At most <see cref="MaxCurveSamples"/> keys land on a curve, they always stay
    /// strictly inside the clip, and a two frame window still gets both of its frames keyed. A refused
    /// key is reported, so the caller publishes nothing.
    /// </summary>
    private static bool Keys(
        EditorDocument draft,
        Guid layerId,
        int startFrame,
        int endFrame,
        Func<double, Dictionary<AnimationProperty, double>> sample)
    {
        int first = startFrame, last = endFrame - 1, span = last - first;
        int samples = Math.Min(MaxCurveSamples, span + 1);
        int previous = int.MinValue;
        bool ok = true;
        for (int index = 0; index < samples; index++)
        {
            int frame = samples == 1
                ? first
                : first + (int)Math.Round(index * (double)span / (samples - 1), MidpointRounding.AwayFromZero);
            if (frame <= previous) continue;
            previous = frame;
            double progress = span > 0 ? (frame - first) / (double)span : 0;
            ok &= draft.SetAnimationKeys(layerId, frame, sample(progress), "smooth");
        }
        return ok;
    }

    /// <summary>Places a freshly imported layer by its center and its surface size.</summary>
    private static void Place(ProjectLayerRecord layer, double centerX, double centerY, double width, double height) =>
        layer.Transform = new LayerTransform
        {
            Origin = new PointD(centerX - width / 2, centerY - height / 2),
            Size = new SizeD(width, height),
        };

    /// <summary>Centers an imported oversized surface on the canvas.</summary>
    private static void Centered(ProjectLayerRecord layer, int width, int height)
    {
        var size = layer.Transform.Size;
        Place(layer, width * .5, height * .5, size.Width, size.Height);
    }

    // --- Pixel helpers ---

    /// <summary>Clamps to 0–1.</summary>
    private static double Clamp01(double value) => double.IsNaN(value) ? 0 : Math.Clamp(value, 0, 1);

    /// <summary>The classic smoothstep of a value already in 0–1.</summary>
    private static double Smoothstep(double value)
    {
        double t = Clamp01(value);
        return t * t * (3 - 2 * t);
    }

    /// <summary>Linear interpolation between two channel values.</summary>
    private static double Lerp(double from, double to, double amount) => from + (to - from) * amount;

    /// <summary>A 0–1 channel as a premultiplied-friendly byte.</summary>
    private static byte Channel(double value) =>
        (byte)Math.Clamp((int)Math.Round(Clamp01(value) * 255, MidpointRounding.AwayFromZero), 0, 255);

    /// <summary>
    /// Adds light to one pixel with saturation. The color contribution never exceeds the alpha
    /// contribution, so a surface built only from this call stays premultiplied by construction.
    /// </summary>
    private static void AddLight(Surface surface, int index, double coverage, double red, double green, double blue)
    {
        if (!(coverage > 0)) return;
        int add = (int)Math.Round(Clamp01(coverage) * 255, MidpointRounding.AwayFromZero);
        if (add <= 0) return;
        var pixels = surface.Pixels;
        pixels[index] = (byte)Math.Min(255, pixels[index] + (int)Math.Round(add * Clamp01(red), MidpointRounding.AwayFromZero));
        pixels[index + 1] = (byte)Math.Min(255, pixels[index + 1] + (int)Math.Round(add * Clamp01(green), MidpointRounding.AwayFromZero));
        pixels[index + 2] = (byte)Math.Min(255, pixels[index + 2] + (int)Math.Round(add * Clamp01(blue), MidpointRounding.AwayFromZero));
        pixels[index + 3] = (byte)Math.Min(255, pixels[index + 3] + add);
    }

    /// <summary>Writes one opaque pixel of a background surface.</summary>
    private static void WriteOpaque(Surface surface, int index, double red, double green, double blue)
    {
        var pixels = surface.Pixels;
        pixels[index] = Channel(red);
        pixels[index + 1] = Channel(green);
        pixels[index + 2] = Channel(blue);
        pixels[index + 3] = 255;
    }

    /// <summary>A soft round brush stroke of light, used for stars and flares.</summary>
    private static void Stamp(Surface surface, double x, double y, double radius, double intensity, double red, double green, double blue)
    {
        if (!(intensity > .002) || !(radius > .2)) return;
        int left = Math.Max(0, (int)Math.Floor(x - radius)), right = Math.Min(surface.Width - 1, (int)Math.Ceiling(x + radius));
        int top = Math.Max(0, (int)Math.Floor(y - radius)), bottom = Math.Min(surface.Height - 1, (int)Math.Ceiling(y + radius));
        for (int py = top; py <= bottom; py++)
        {
            double deltaY = py + .5 - y;
            for (int px = left; px <= right; px++)
            {
                double deltaX = px + .5 - x;
                double distance = Math.Sqrt(deltaX * deltaX + deltaY * deltaY);
                double coverage = 1 - distance / radius;
                if (coverage <= 0) continue;
                AddLight(surface, py * surface.Stride + px * 4, coverage * coverage * intensity, red, green, blue);
            }
        }
    }

    // --- Deterministic fields ---

    /// <summary>A 64 bit lattice hash: the same coordinates and seed always give the same value.</summary>
    private static double Hash(long x, long y, uint seed)
    {
        unchecked
        {
            ulong mixed = (ulong)x * 0x9E37_79B9_7F4A_7C15UL
                ^ (ulong)y * 0xC2B2_AE3D_27D4_EB4FUL
                ^ (ulong)seed * 0x1656_67B1_9E37_79F9UL;
            mixed ^= mixed >> 33;
            mixed *= 0xFF51_AFD7_ED55_8CCDUL;
            mixed ^= mixed >> 33;
            mixed *= 0xC4CE_B9FE_1A85_EC53UL;
            mixed ^= mixed >> 33;
            return mixed / 18_446_744_073_709_551_616.0;
        }
    }

    /// <summary>Bilinear value noise over the lattice hash, in 0–1.</summary>
    private static double ValueNoise(double x, double y, uint seed)
    {
        double floorX = Math.Floor(x), floorY = Math.Floor(y);
        long left = (long)floorX, top = (long)floorY;
        double fractionX = x - floorX, fractionY = y - floorY;
        double easeX = fractionX * fractionX * (3 - 2 * fractionX);
        double easeY = fractionY * fractionY * (3 - 2 * fractionY);
        double topLeft = Hash(left, top, seed), topRight = Hash(left + 1, top, seed);
        double bottomLeft = Hash(left, top + 1, seed), bottomRight = Hash(left + 1, top + 1, seed);
        double upper = Lerp(topLeft, topRight, easeX), lower = Lerp(bottomLeft, bottomRight, easeX);
        return Lerp(upper, lower, easeY);
    }

    /// <summary>Fractional sum of value noise octaves, in 0–1.</summary>
    private static double Fbm(double x, double y, uint seed, int octaves)
    {
        double sum = 0, total = 0, amplitude = 1, frequency = 1;
        for (int octave = 0; octave < octaves; octave++)
        {
            sum += ValueNoise(x * frequency, y * frequency, seed + (uint)octave * 1_013u) * amplitude;
            total += amplitude;
            amplitude *= .55;
            frequency *= 2.07;
        }
        return total > 0 ? sum / total : 0;
    }

    /// <summary>One step of a xorshift generator, in 0–1.</summary>
    private static double NextUnit(ref uint state)
    {
        unchecked
        {
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            return state / 4_294_967_296.0;
        }
    }

    /// <summary>A never-zero generator state for a seed, so every seed produces a different field.</summary>
    private static uint SeedState(int seed) => unchecked((uint)seed * 2_654_435_761u | 1u);

    // --- Cyberpunk surfaces ---

    /// <summary>
    /// The night sky of the cyberpunk plate: a violet gradient down to a glowing horizon, ground haze
    /// below it, and seeded stars above it.
    /// </summary>
    private static Surface CyberpunkSkySurface(int width, int height, double horizonFrac, AdjustmentColor accent)
    {
        var surface = new Surface(width, height);
        double horizon = height * horizonFrac;
        double ground = Math.Max(.5, height - horizon);
        const double topRed = .015, topGreen = .006, topBlue = .038;
        const double hazeRed = .22, hazeGreen = .03, hazeBlue = .34;
        const double floorRed = .012, floorGreen = .008, floorBlue = .022;
        for (int y = 0; y < height; y++)
        {
            int row = y * surface.Stride;
            double glow = Math.Exp(-Math.Pow((y - horizon) / Math.Max(.5, height * .045), 2)) * .8
                + Math.Exp(-Math.Pow((y - horizon) / Math.Max(.5, height * .18), 2)) * .22;
            for (int x = 0; x < width; x++)
            {
                double red, green, blue;
                if (y < horizon)
                {
                    // Dark at the top of the frame, violet as the sky nears the horizon.
                    double lift = Smoothstep(horizon > 0 ? 1 - y / horizon : 1);
                    red = Lerp(topRed, hazeRed, lift);
                    green = Lerp(topGreen, hazeGreen, lift);
                    blue = Lerp(topBlue, hazeBlue, lift);
                }
                else
                {
                    // The floor sits in shadow, hinting at the accent it is about to reflect.
                    double lift = Smoothstep((y - horizon) / ground);
                    red = Lerp(floorRed, floorRed + accent.Red * .07, lift);
                    green = Lerp(floorGreen, floorGreen + accent.Green * .07, lift);
                    blue = Lerp(floorBlue, floorBlue + accent.Blue * .07, lift);
                }
                red += accent.Red * glow;
                green += accent.Green * glow;
                blue += accent.Blue * glow;
                WriteOpaque(surface, row + x * 4, red, green, blue);
            }
        }

        double ceiling = Math.Max(1, horizon - 2);
        uint state = SeedState(CyberpunkSeed);
        int stars = Math.Clamp(width * height / 5_000, 24, 480);
        for (int index = 0; index < stars; index++)
        {
            double x = NextUnit(ref state) * width;
            double y = NextUnit(ref state) * ceiling;
            double brightness = .12 + .5 * Math.Pow(NextUnit(ref state), 2.2);
            // Fainter toward the horizon glow, where the sky stops reading as night.
            brightness *= .35 + .65 * (1 - y / ceiling);
            double radius = .5 + .9 * NextUnit(ref state);
            Stamp(surface, x, y, radius, brightness, .86, .92, 1.0);
        }
        return surface;
    }

    /// <summary>
    /// The synthwave sun: a sliced disc of warm yellow fading through orange into accent magenta,
    /// wrapped in a haze and a thin anamorphic flare. The slices widen toward the bottom, which is the
    /// look's signature. The haze is tapered into the surface border, so no edge of the layer can show
    /// as a seam over the sky.
    /// </summary>
    private static Surface CyberpunkSunSurface(int width, int height, AdjustmentColor accent)
    {
        var surface = new Surface(width, height);
        double centerX = width * .5, centerY = height * .5;
        double radius = Math.Max(.6, Math.Min(width, height) * .36);
        const double hotRed = 1.0, hotGreen = .97, hotBlue = .70;
        const double midRed = 1.0, midGreen = .55, midBlue = .16;
        double coolRed = Math.Min(1, .55 + accent.Red * .45);
        double coolGreen = Math.Min(1, .10 + accent.Green * .12);
        double coolBlue = Math.Min(1, .40 + accent.Blue * .34);
        double taperSpan = Math.Max(1, Math.Min(width, height) * .16);
        for (int y = 0; y < height; y++)
        {
            int row = y * surface.Stride;
            for (int x = 0; x < width; x++)
            {
                int index = row + x * 4;
                double deltaX = x + .5 - centerX, deltaY = y + .5 - centerY;
                double distance = Math.Sqrt(deltaX * deltaX + deltaY * deltaY);
                if (distance <= radius)
                {
                    double vertical = Clamp01((deltaY + radius) / (2 * radius));
                    double band = vertical * SunSlices - Math.Floor(vertical * SunSlices);
                    // Thin cuts at the top, widening toward the bottom: the disc dissolves into the floor.
                    bool cut = band < .08 + .5 * vertical * vertical;
                    if (!cut)
                    {
                        double red, green, blue;
                        if (vertical < .5)
                        {
                            double amount = vertical * 2;
                            red = Lerp(hotRed, midRed, amount);
                            green = Lerp(hotGreen, midGreen, amount);
                            blue = Lerp(hotBlue, midBlue, amount);
                        }
                        else
                        {
                            double amount = (vertical - .5) * 2;
                            red = Lerp(midRed, coolRed, amount);
                            green = Lerp(midGreen, coolGreen, amount);
                            blue = Lerp(midBlue, coolBlue, amount);
                        }
                        // Premultiplied, so the feathered rim lets the sky through instead of darkening it.
                        double alpha = Clamp01((radius - distance) / 1.4) * (.99 - .10 * vertical);
                        var pixels = surface.Pixels;
                        pixels[index] = Channel(red * alpha);
                        pixels[index + 1] = Channel(green * alpha);
                        pixels[index + 2] = Channel(blue * alpha);
                        pixels[index + 3] = Channel(alpha);
                    }
                }
                double border = Math.Min(Math.Min(x + .5, width - x - .5), Math.Min(y + .5, height - y - .5));
                double taper = Smoothstep(border / taperSpan);
                if (distance > radius)
                {
                    double bloom = Math.Exp(-(distance - radius) / Math.Max(.5, radius * .30)) * .5 * taper;
                    if (bloom > .004) AddLight(surface, index, bloom, accent.Red * .6 + .4, accent.Green * .5 + .2, accent.Blue * .5 + .4);
                }
                // A thin anamorphic flare running through the disc's center line.
                double flare = Math.Exp(-Math.Abs(deltaX) / Math.Max(.5, radius * 1.6))
                    * Math.Exp(-Math.Pow(deltaY / Math.Max(.5, radius * .045), 2)) * .22 * taper;
                if (flare > .004) AddLight(surface, index, flare, 1.0, .84, .72);
            }
        }
        return surface;
    }

    /// <summary>
    /// The perspective floor: rows spaced by powers of the distance from the horizon, and an
    /// equiangular fan of rays leaving the vanishing point. Both are drawn as additive neon, so the
    /// sky and the sun stay visible through the gaps. A ray is measured along its own arc, so a ray
    /// that runs almost horizontally keeps its true width instead of breaking into a dashed trail
    /// where it crosses a row, and both families fade out as they become finer than a pixel instead
    /// of aliasing into a dotted shimmer at the horizon.
    /// </summary>
    private static Surface CyberpunkGridSurface(int width, int height, double horizonFrac, AdjustmentColor accent)
    {
        var surface = new Surface(width, height);
        double horizon = height * horizonFrac;
        double depth = height - horizon;
        if (depth < .5) return surface;

        double vanishingX = width * .5;
        double rayStep = Math.PI / GridRayCount;
        double rowLog = Math.Log(GridRowPitch);
        int rowLimit = (int)Math.Ceiling(Math.Log(MinGridRowFraction) / rowLog);
        double rayRed = Math.Min(1, accent.Red * .55 + .45), rayGreen = Math.Min(1, accent.Green * .5 + .25), rayBlue = Math.Min(1, accent.Blue * .5 + .5);
        double rowRed = Math.Min(1, accent.Red * .9 + .1), rowGreen = Math.Min(1, accent.Green * .9 + .1), rowBlue = Math.Min(1, accent.Blue * .9 + .1);

        for (int y = (int)Math.Floor(horizon); y < height; y++)
        {
            double vertical = Math.Clamp((y + .5 - horizon) / depth, MinGridRowFraction, 1);
            int rowIndex = Math.Clamp((int)Math.Round(Math.Log(vertical) / rowLog), 0, rowLimit);
            double rowDepth = Math.Clamp(Math.Pow(GridRowPitch, rowIndex), MinGridRowFraction, 1);
            double rowSpacing = Math.Max(.35, (rowDepth - rowDepth * GridRowPitch) * depth);
            double rowWidth = Math.Clamp(rowSpacing * .34, 1.1, Math.Max(1.1, 1 + 3.4 * Math.Pow(rowDepth, 1.5)));
            double rowDistance = Math.Abs(vertical - rowDepth) * depth;
            double rowCoverage = Clamp01(1 - rowDistance / rowWidth) * Clamp01((rowSpacing - 2.4) / 3.5);

            double deltaY = y + .5 - horizon;
            double intensity = (.55 + .45 * Math.Pow(vertical, .6)) * Smoothstep(vertical / .05);
            double fringe = Math.Exp(-vertical * 40) * .7;
            double rayWidth = Math.Clamp(1.1 + deltaY * .008, 1.1, 4.5);
            int row = y * surface.Stride;
            for (int x = 0; x < width; x++)
            {
                double deltaX = x + .5 - vanishingX;
                double distance = Math.Sqrt(deltaX * deltaX + deltaY * deltaY);
                double index = Math.Atan2(deltaX, deltaY) / rayStep;
                double nearest = Math.Round(index);
                double rayDistance = Math.Abs(index - nearest) * rayStep * distance;
                double rayFade = Clamp01((rayStep * distance - 2.6) / 4.0);
                double rayCoverage = Clamp01(1 - rayDistance / rayWidth) * rayFade;

                int pixel = row + x * 4;
                if (rowCoverage > .002)
                    AddLight(surface, pixel, rowCoverage * intensity, rowRed, rowGreen, rowBlue);
                if (rayCoverage > .002)
                    AddLight(surface, pixel, rayCoverage * intensity * .9, rayRed, rayGreen, rayBlue);
                // The horizon itself burns where the floor meets the sky.
                if (fringe > .004) AddLight(surface, pixel, fringe, accent.Red, accent.Green, accent.Blue);
            }
        }
        return surface;
    }

    // --- Hyperspace surfaces ---

    /// <summary>
    /// The far sheet: a nebula void with a bright jump core and seeded star streaks radiating out of
    /// it. Opaque, so the sheet still covers the frame when it is scaled up.
    /// </summary>
    private static Surface HyperspaceVoidSurface(int width, int height, int starCount, int seed)
    {
        var surface = new Surface(width, height);
        double centerX = width * .5, centerY = height * .5;
        double half = Math.Max(1, Math.Min(width, height) * .5);
        for (int y = 0; y < height; y++)
        {
            int row = y * surface.Stride;
            for (int x = 0; x < width; x++)
            {
                double deltaX = (x + .5 - centerX) / half, deltaY = (y + .5 - centerY) / half;
                double distance = Math.Sqrt(deltaX * deltaX + deltaY * deltaY);
                double core = Math.Exp(-distance * distance * 1.8);
                double veil = Fbm(x / (half * 1.9), y / (half * 1.9), SeedState(seed), NebulaOctaves);
                double body = .30 + .70 * Smoothstep(veil * .65 + core * .55);
                double red = .01 + .26 * body * body + .20 * core;
                double green = .012 + .07 * body + .12 * core;
                double blue = .03 + .42 * body + .34 * core;
                WriteOpaque(surface, row + x * 4, red, green, blue);
            }
        }
        AddStarStreaks(surface, starCount, seed, VoidStreakElongation, .95, cool: true);
        AddCoreFlare(surface, centerX, centerY, Math.Min(width, height) * .16, .9);
        return surface;
    }

    /// <summary>
    /// The near sheet: long bright streaks and a warp flare on a transparent surface, screen blended
    /// over the void so the jump gains light instead of covering it.
    /// </summary>
    private static Surface HyperspaceStreakSurface(int width, int height, int starCount, int seed)
    {
        var surface = new Surface(width, height);
        AddStarStreaks(surface, Math.Max(MinStarCount / 2, starCount / 6), seed * 31 + 7, NearStreakElongation, .9, cool: false);
        AddCoreFlare(surface, width * .5, height * .5, Math.Min(width, height) * .11, .7);
        return surface;
    }

    /// <summary>
    /// Lays radial star streaks on a surface: each star starts at a seeded radius and points exactly
    /// away from the center, so a uniform scale around that center streams it outward along its own
    /// radius. Brightness grows with the starting radius, which makes the field read with depth.
    /// </summary>
    private static void AddStarStreaks(Surface surface, int starCount, int seed, double elongation, double intensity, bool cool)
    {
        double centerX = surface.Width * .5, centerY = surface.Height * .5;
        double reach = Math.Sqrt(centerX * centerX + centerY * centerY);
        uint state = SeedState(seed ^ 0x7E11_C0DE);
        for (int index = 0; index < starCount; index++)
        {
            double angle = NextUnit(ref state) * TwoPi;
            double start = 1.5 + Math.Pow(NextUnit(ref state), .7) * reach * .96;
            double length = 1.5 + start * elongation * (.35 + .85 * NextUnit(ref state));
            double brightness = intensity * (.26 + .74 * NextUnit(ref state)) * (.3 + .7 * Clamp01(start / reach));
            double thickness = .55 + 1.4 * NextUnit(ref state);
            double warmth = NextUnit(ref state);
            double red = cool ? .82 + .18 * warmth : 1.0;
            double green = cool ? .88 + .12 * warmth : .86 + .14 * warmth;
            double blue = cool ? 1.0 : .74 + .26 * warmth;
            double cosine = Math.Cos(angle), sine = Math.Sin(angle);
            // Stamps must overlap: spacing them by their own radius is what turns a streak into a line
            // instead of a dashed trail.
            double stride = Math.Max(.4, thickness * .6);
            int steps = Math.Max(1, (int)Math.Ceiling(length / stride));
            for (int step = 0; step <= steps; step++)
            {
                double travel = start + length * step / (double)steps;
                double taper = 1 - step / (double)(steps + 1);
                Stamp(surface,
                    centerX + cosine * travel,
                    centerY + sine * travel,
                    thickness * (.65 + .35 * taper),
                    brightness * (.35 + .65 * taper),
                    red, green, blue);
            }
        }
    }

    /// <summary>A bright jump core with a soft halo and a thin anamorphic cross, added as light.</summary>
    private static void AddCoreFlare(Surface surface, double centerX, double centerY, double radius, double intensity)
    {
        double span = radius * 5;
        int left = Math.Max(0, (int)Math.Floor(centerX - span)), right = Math.Min(surface.Width - 1, (int)Math.Ceiling(centerX + span));
        int top = Math.Max(0, (int)Math.Floor(centerY - span)), bottom = Math.Min(surface.Height - 1, (int)Math.Ceiling(centerY + span));
        double safe = Math.Max(.5, radius);
        for (int y = top; y <= bottom; y++)
        {
            double deltaY = y + .5 - centerY;
            for (int x = left; x <= right; x++)
            {
                double deltaX = x + .5 - centerX;
                double distance = Math.Sqrt(deltaX * deltaX + deltaY * deltaY);
                double halo = Math.Exp(-distance / (safe * .42)) * .55 + Math.Exp(-Math.Pow(distance / (safe * .11), 2)) * .8;
                double cross = Math.Exp(-Math.Abs(deltaX) / (safe * 1.5)) * Math.Exp(-Math.Pow(deltaY / (safe * .05), 2)) * .4
                    + Math.Exp(-Math.Abs(deltaY) / (safe * 1.1)) * Math.Exp(-Math.Pow(deltaX / (safe * .05), 2)) * .25;
                double light = (halo + cross) * intensity;
                if (light > .004)
                    AddLight(surface, y * surface.Stride + x * 4, light, .88, .90, 1.0);
            }
        }
    }

    // --- Volumetric smoke surface ---

    /// <summary>
    /// One soft smoke volume: a domain-warped field of value noise shaped into sparse wisps, feathered
    /// at the surface border so no hard edge can enter the frame, and tinted with a little internal
    /// brightness variation so the volume reads as smoke rather than as a flat haze. A large canvas is
    /// sampled on a coarser grid and interpolated back up — smoke has no detail at the pixel scale, so
    /// the upscale is invisible and the cost of a 4K plate stays bounded.
    /// </summary>
    private static Surface VolumetricSmokeSurface(int width, int height, AdjustmentColor tint, int seed, double brightness)
    {
        int step = Math.Max(1, (int)Math.Ceiling(Math.Sqrt((double)width * height / SmokeSampleBudget)));
        int sampleWidth = Math.Max(1, (width + step - 1) / step), sampleHeight = Math.Max(1, (height + step - 1) / step);
        var sampled = new Surface(sampleWidth, sampleHeight);
        double scale = Math.Max(6, Math.Min(width, height) / 3.4);
        double marginX = Math.Max(2, width * .16), marginY = Math.Max(2, height * .16);
        uint field = SeedState(seed);
        for (int sampleY = 0; sampleY < sampleHeight; sampleY++)
        {
            int y = Math.Min(height - 1, sampleY * step);
            double featherY = Smoothstep(y / marginY) * Smoothstep((height - y) / marginY);
            int row = sampleY * sampled.Stride;
            for (int sampleX = 0; sampleX < sampleWidth; sampleX++)
            {
                int x = Math.Min(width - 1, sampleX * step);
                double px = x / scale, py = y / scale;
                // Warping the lookup coordinates before sampling turns static clouds into curling,
                // billowing smoke: the field folds over itself instead of tiling like fog.
                double warpX = ValueNoise(px * .72 + 3.1, py * .72 - 8.4, field ^ 0x2D17_4C33u) - .5;
                double warpY = ValueNoise(px * .72 - 5.2, py * .72 + 2.6, field ^ 0x9E3A_7B15u) - .5;
                double density = Fbm(px + warpX * .9, py + warpY * .9, field, SmokeOctaves);
                double detail = ValueNoise(px * 3.1 + 11.3, py * 3.1 - 7.7, field ^ 0x5F5F_5F5Fu);
                // A high threshold and a squared body keep the frame mostly clear: the volumes are
                // wisps with gaps, not a uniform wash of tint.
                double body = Smoothstep((density - .54) / .22);
                if (body <= .004) continue;
                body *= body;
                double featherX = Smoothstep(x / marginX) * Smoothstep((width - x) / marginX);
                double alpha = Clamp01(body * featherX * featherY * (.70 + .30 * detail) * .9);
                if (alpha <= .004) continue;
                double glow = brightness * (.35 + .65 * detail);
                int index = row + sampleX * 4;
                sampled.Pixels[index] = Channel(tint.Red * glow * alpha);
                sampled.Pixels[index + 1] = Channel(tint.Green * glow * alpha);
                sampled.Pixels[index + 2] = Channel(tint.Blue * glow * alpha);
                sampled.Pixels[index + 3] = Channel(alpha);
            }
        }
        return step == 1 ? sampled : Upsample(sampled, width, height);
    }

    /// <summary>
    /// Bilinearly scales an authored surface up to the canvas size. Both the colors and the alphas are
    /// premultiplied, so interpolating them channel by channel is exact; every color is clamped to the
    /// interpolated alpha, which keeps the result premultiplied to the byte.
    /// </summary>
    private static Surface Upsample(Surface source, int width, int height)
    {
        var surface = new Surface(width, height);
        double scaleX = source.Width / (double)width, scaleY = source.Height / (double)height;
        for (int y = 0; y < height; y++)
        {
            double sourceY = (y + .5) * scaleY - .5;
            int upperRow = (int)Math.Floor(sourceY);
            double amountY = Clamp01(sourceY - upperRow);
            int firstRow = Math.Clamp(upperRow, 0, source.Height - 1), secondRow = Math.Clamp(upperRow + 1, 0, source.Height - 1);
            int row = y * surface.Stride;
            for (int x = 0; x < width; x++)
            {
                double sourceX = (x + .5) * scaleX - .5;
                int leftColumn = (int)Math.Floor(sourceX);
                double amountX = Clamp01(sourceX - leftColumn);
                int firstColumn = Math.Clamp(leftColumn, 0, source.Width - 1), secondColumn = Math.Clamp(leftColumn + 1, 0, source.Width - 1);
                int topLeft = firstRow * source.Stride + firstColumn * 4, topRight = firstRow * source.Stride + secondColumn * 4;
                int bottomLeft = secondRow * source.Stride + firstColumn * 4, bottomRight = secondRow * source.Stride + secondColumn * 4;
                int index = row + x * 4;
                byte alpha = SampleChannel(source, topLeft, topRight, bottomLeft, bottomRight, 3, amountX, amountY);
                for (int channel = 0; channel < 3; channel++)
                {
                    byte value = SampleChannel(source, topLeft, topRight, bottomLeft, bottomRight, channel, amountX, amountY);
                    surface.Pixels[index + channel] = Math.Min(value, alpha);
                }
                surface.Pixels[index + 3] = alpha;
            }
        }
        return surface;
    }

    /// <summary>One bilinearly interpolated channel of the four source pixels around a destination pixel.</summary>
    private static byte SampleChannel(
        Surface source, int topLeft, int topRight, int bottomLeft, int bottomRight, int channel, double amountX, double amountY)
    {
        double upper = Lerp(source.Pixels[topLeft + channel], source.Pixels[topRight + channel], amountX);
        double lower = Lerp(source.Pixels[bottomLeft + channel], source.Pixels[bottomRight + channel], amountX);
        return (byte)Math.Clamp((int)Math.Round(Lerp(upper, lower, amountY), MidpointRounding.AwayFromZero), 0, 255);
    }

    // --- Gradient surface ---

    /// <summary>
    /// A vertical two color gradient with a film density curve and a sub-lattice dither, so a wide
    /// flat sky never shows bands. The dither never moves a solid color off its own byte.
    /// </summary>
    private static Surface GradientSurface(int width, int height, AdjustmentColor top, AdjustmentColor bottom, int seed)
    {
        var surface = new Surface(width, height);
        uint ditherSeed = SeedState(seed ^ 0x6A09_E667);
        for (int y = 0; y < height; y++)
        {
            int row = y * surface.Stride;
            double position = height > 1 ? y / (height - 1.0) : 0;
            double curve = .55 * position + .45 * Smoothstep(position);
            double red = Lerp(top.Red, bottom.Red, curve);
            double green = Lerp(top.Green, bottom.Green, curve);
            double blue = Lerp(top.Blue, bottom.Blue, curve);
            for (int x = 0; x < width; x++)
            {
                double dither = (Hash(x, y, ditherSeed) - .5) * 2 * DitherUnits / 255.0;
                WriteOpaque(surface, row + x * 4, red + dither, green + dither, blue + dither);
            }
        }
        return surface;
    }

    /// <summary>The warmed palette the cinematic sky crossfades toward: the same colors toward golden dusk.</summary>
    private static AdjustmentColor Warm(AdjustmentColor color) => new(
        Lerp(color.Red, .92, .30),
        Lerp(color.Green, .52, .26),
        Lerp(color.Blue, .34, .26));
}
