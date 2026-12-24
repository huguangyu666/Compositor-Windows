namespace Compositor.Core;

/// <summary>
/// AE Optical Flares style lens artifacts authored as ordinary editable layers: four deterministic
/// presets that paint their glow procedurally, clip it strictly inside the requested frame window and
/// animate it so the result reads as light passing through glass rather than as a sticker:
/// <list type="number">
///   <item><see cref="ApplyAnamorphicStreak"/>: a Cinema Scope horizontal streak — a razor white core,
///   a crimson inner band and a cyan-blue halo — with a blown-out kernel where it crosses the source.</item>
///   <item><see cref="ApplyHexBokehFlare"/>: a chain of hexagonal aperture ghosts strung along the
///   optical axis through the canvas center, the way an iris reflects a hard light source.</item>
///   <item><see cref="ApplyPrismLightLeak"/>: a film-edge light leak that runs from warm orange through
///   magenta and violet into cyan as it creeps in from the side of the frame.</item>
///   <item><see cref="ApplySpotlightSweep"/>: a volumetric cone that translates and rotates across the
///   canvas like a moving stage lamp.</item>
/// </list>
/// <para>
/// Every preset opens one detached automation draft, writes its layer, clip and keys there and
/// publishes a single history step: one <c>Undo()</c> puts the document back exactly as it was. The
/// generated layers composite with <see cref="LayerBlendMode.Screen"/> or
/// <see cref="LayerBlendMode.LinearDodge"/>, so a flare only ever adds light to what is already on the
/// canvas — it never darkens or hides existing pixels.
/// </para>
/// <para>
/// Argument handling is strict and exception-free on the pixel path. A frame range outside the
/// timeline, a span too short to animate, a canvas or pixel budget that cannot hold another surface,
/// a non-finite coordinate or a tint whose channels fall outside 0–1 are refused with
/// <see langword="null"/> and leave the document untouched. Numeric parameters that are NaN or
/// infinite fall back to their documented defaults, and out-of-range parameters clamp instead of
/// throwing, so the same arguments always reproduce exactly the same bytes.
/// </para>
/// </summary>
public static class OpticalFlareLibrary
{
    /// <summary>Timeline rate assumed when the document has no timeline yet, matching the app's default.</summary>
    private const int DefaultFramesPerSecond = 30;

    /// <summary>Timeline length assumed when the document has no timeline yet.</summary>
    private const int DefaultDurationFrames = 120;

    /// <summary>The weakest flare a preset will build; below this the glow is not worth a layer.</summary>
    private const double MinIntensity = 0.05;

    /// <summary>The strongest flare a preset will build; above one the glow clips in the buffer, not in the lens.</summary>
    public const double MaxIntensity = 1.0;

    /// <summary>Narrowest horizontal reach the anamorphic streak accepts, as a fraction of the canvas width.</summary>
    private const double MinStreakWidthFrac = 0.10;

    /// <summary>Widest horizontal reach the anamorphic streak accepts, as a fraction of the canvas width.</summary>
    private const double MaxStreakWidthFrac = 1.60;

    /// <summary>Narrowest cone the spotlight builds, as a fraction of the canvas width at the bottom edge.</summary>
    private const double MinConeWidthFrac = 0.04;

    /// <summary>Widest cone the spotlight builds, as a fraction of the canvas width at the bottom edge.</summary>
    private const double MaxConeWidthFrac = 0.90;

    /// <summary>Default glow strength of the anamorphic streak.</summary>
    public const double DefaultStreakIntensity = 0.85;

    /// <summary>Default horizontal reach of the anamorphic streak, as a fraction of the canvas width.</summary>
    public const double DefaultStreakWidthFrac = 0.85;

    /// <summary>Default number of ghosts in the hexagonal bokeh chain.</summary>
    public const int DefaultGhostCount = 6;

    /// <summary>Most ghosts one bokeh chain may hold before the frame turns into confetti.</summary>
    public const int MaxGhostCount = 24;

    /// <summary>Default glow strength of the prism light leak.</summary>
    public const double DefaultLeakIntensity = 0.75;

    /// <summary>Default cone width of the spotlight sweep, as a fraction of the canvas width.</summary>
    public const double DefaultConeWidthFrac = 0.25;

    /// <summary>Default horizontal position the spotlight starts its sweep from.</summary>
    public const double DefaultSweepStartXFrac = 0.15;

    /// <summary>Default horizontal position the spotlight ends its sweep on.</summary>
    public const double DefaultSweepEndXFrac = 0.85;

    /// <summary>How far the spotlight's cone swings either side of vertical, in degrees.</summary>
    private const double SweepTiltDeg = 10;

    /// <summary>The crimson band inside an anamorphic streak never changes: it is the lens, not a tint.</summary>
    private static readonly Rgb StreakCrimson = new(1.00, 0.16, 0.34);

    /// <summary>The white-hot core of the anamorphic streak and of every aperture ghost.</summary>
    private static readonly Rgb HotWhite = new(0.99, 0.97, 1.00);

    /// <summary>The cyan-blue halo of the default anamorphic streak.</summary>
    private static readonly Rgb StreakCyan = new(0.17, 0.55, 1.00);

    /// <summary>The warm aperture-glass tint of the default bokeh chain.</summary>
    private static readonly Rgb BokehAmber = new(1.00, 0.82, 0.55);

    /// <summary>The cool tint the bokeh chain alternates with its warm one.</summary>
    private static readonly Rgb BokehCyan = new(0.45, 0.78, 1.00);

    /// <summary>The warm gold of the default spotlight cone.</summary>
    private static readonly Rgb SpotlightGold = new(1.00, 0.87, 0.62);

    /// <summary>The hot near-white tip of a lamp that the spotlight's cone falls off from.</summary>
    private static readonly Rgb LampWhite = new(1.00, 0.97, 0.92);

    /// <summary>The orange a film leak is brightest in before it disperses.</summary>
    private static readonly Rgb LeakOrange = new(1.00, 0.74, 0.36);

    /// <summary>Salt for the leak's deterministic dust grain, so two renders are byte identical.</summary>
    private const uint LeakGrainSalt = 0x9E37_79B9u;

    // ---------------------------------------------------------------- anamorphic streak

    /// <summary>
    /// Cinema Scope anamorphic streak: a razor-thin horizontal flare through
    /// (<paramref name="xFrac"/>, <paramref name="yFrac"/>) with a white-hot core, a crimson inner band
    /// and a cyan-blue halo, plus a blown-out kernel where the streak crosses its source. The layer is
    /// clipped to <c>[startFrame, endFrame)</c>, ignites over the first few frames and grows a few
    /// percent by the last one, the way an anamorphic flare blooms as the lens follows the light.
    /// </summary>
    /// <param name="doc">Document to edit; the entire flare lands on one undo step.</param>
    /// <param name="xFrac">Streak center as a fraction of the canvas width, clamped to 0–1.</param>
    /// <param name="yFrac">Streak center as a fraction of the canvas height, clamped to 0–1.</param>
    /// <param name="startFrame">First frame the flare is visible on; must be 0 or later.</param>
    /// <param name="endFrame">Frame the clip ends before. The clip is <c>[startFrame, endFrame)</c>, so
    /// it must be at least two frames long and no larger than <see cref="ProjectTimeline.MaxFrames"/>.</param>
    /// <param name="color">sRGB tint of the outer cyan-blue halo, each channel 0–1. <see langword="null"/>
    /// keeps the default cyan; the crimson band and the white core are the optical signature and stay.
    /// A channel outside 0–1 refuses the call.</param>
    /// <param name="intensity">Glow strength, clamped to 0.05–1; a NaN or infinite value falls back
    /// to <see cref="DefaultStreakIntensity"/>.</param>
    /// <param name="streakWidthFrac">Horizontal reach of the streak as a fraction of the canvas width,
    /// clamped to 0.10–1.60; a NaN or infinite value falls back to
    /// <see cref="DefaultStreakWidthFrac"/>.</param>
    /// <returns>The created layer, or <see langword="null"/> when the range, the coordinates, the tint,
    /// the canvas or the document pixel budget rejects the flare.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is null.</exception>
    public static ProjectLayerRecord? ApplyAnamorphicStreak(
        EditorDocument doc,
        double xFrac,
        double yFrac,
        int startFrame,
        int endFrame,
        AdjustmentColor? color = null,
        double intensity = DefaultStreakIntensity,
        double streakWidthFrac = DefaultStreakWidthFrac)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!double.IsFinite(xFrac) || !double.IsFinite(yFrac) || color is { IsValid: false }) return null;
        if (!ValidClip(startFrame, endFrame, 2) || !FitsBudget(doc, 1)) return null;

        int width = Math.Max(1, doc.Snapshot.Manifest.Width), height = Math.Max(1, doc.Snapshot.Manifest.Height);
        double strength = ClampFinite(intensity, MinIntensity, MaxIntensity, DefaultStreakIntensity);
        double reach = ClampFinite(streakWidthFrac, MinStreakWidthFrac, MaxStreakWidthFrac, DefaultStreakWidthFrac);
        var halo = color is null ? StreakCyan : new Rgb(color.Red, color.Green, color.Blue);

        var surface = AnamorphicStreakSurface(width, height,
            Math.Clamp(xFrac, 0, 1), Math.Clamp(yFrac, 0, 1), halo, strength, reach);
        return Publish(doc, surface, "OF_AnamorphicStreak", LayerBlendMode.Screen, startFrame, endFrame,
            "OpticalAnamorphicStreak", (draft, id) =>
            {
                int peak = PeakFrame(startFrame, endFrame, 4);
                return draft.SetAnimationKeys(id, startFrame, Keys(
                        (AnimationProperty.Opacity, 0.35),
                        (AnimationProperty.ScaleX, 0.985),
                        (AnimationProperty.ScaleY, 0.985)), "linear")
                    && draft.SetAnimationKeys(id, peak, Keys(
                        (AnimationProperty.Opacity, 1.0),
                        (AnimationProperty.ScaleX, 1.0),
                        (AnimationProperty.ScaleY, 1.0)), "smooth")
                    && draft.SetAnimationKeys(id, endFrame - 1, Keys(
                        (AnimationProperty.Opacity, 0.92),
                        (AnimationProperty.ScaleX, 1.035),
                        (AnimationProperty.ScaleY, 1.02)), "smooth");
            });
    }

    // ---------------------------------------------------------------- hexagonal bokeh ghosts

    /// <summary>
    /// Hexagonal aperture ghosts: a chain of soft-edged hexagons strung along the optical axis that
    /// runs from the light source through the canvas center, alternating warm glass and cool coating
    /// tints, with a hard white bloom left behind on the source itself. The chain grows and drifts a
    /// few pixels over the window, and the whole thing is clipped to <c>[startFrame, endFrame)</c>.
    /// </summary>
    /// <param name="doc">Document to edit; the entire chain lands on one undo step.</param>
    /// <param name="sourceXFrac">Light source as a fraction of the canvas width, clamped to 0–1.</param>
    /// <param name="sourceYFrac">Light source as a fraction of the canvas height, clamped to 0–1.</param>
    /// <param name="startFrame">First frame the ghosts are visible on; must be 0 or later.</param>
    /// <param name="endFrame">Frame the clip ends before, giving the clip <c>[startFrame, endFrame)</c>;
    /// it must be at least two frames long and inside <see cref="ProjectTimeline.MaxFrames"/>.</param>
    /// <param name="ghostCount">Number of ghosts in the chain, clamped to 1–<see cref="MaxGhostCount"/>.</param>
    /// <param name="color">sRGB tint of the warm ghosts, each channel 0–1. <see langword="null"/> keeps
    /// the default amber; the cool ghosts stay cyan. A channel outside 0–1 refuses the call.</param>
    /// <returns>The created layer, or <see langword="null"/> when the range, the coordinates, the tint,
    /// the canvas or the document pixel budget rejects the flare.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is null.</exception>
    public static ProjectLayerRecord? ApplyHexBokehFlare(
        EditorDocument doc,
        double sourceXFrac,
        double sourceYFrac,
        int startFrame,
        int endFrame,
        int ghostCount = DefaultGhostCount,
        AdjustmentColor? color = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!double.IsFinite(sourceXFrac) || !double.IsFinite(sourceYFrac) || color is { IsValid: false }) return null;
        if (!ValidClip(startFrame, endFrame, 2) || !FitsBudget(doc, 1)) return null;

        int width = Math.Max(1, doc.Snapshot.Manifest.Width), height = Math.Max(1, doc.Snapshot.Manifest.Height);
        var warm = color is null ? BokehAmber : new Rgb(color.Red, color.Green, color.Blue);
        int ghosts = Math.Clamp(ghostCount, 1, MaxGhostCount);

        var surface = HexBokehFlareSurface(width, height,
            Math.Clamp(sourceXFrac, 0, 1), Math.Clamp(sourceYFrac, 0, 1), ghosts, warm);
        return Publish(doc, surface, "OF_HexBokehFlare", LayerBlendMode.Screen, startFrame, endFrame,
            "OpticalHexBokehFlare", (draft, id) =>
            {
                int peak = PeakFrame(startFrame, endFrame, 3);
                double centerX = width * 0.5, drift = width * 0.006;
                return draft.SetAnimationKeys(id, startFrame, Keys(
                        (AnimationProperty.Opacity, 0.55),
                        (AnimationProperty.PositionX, centerX - drift),
                        (AnimationProperty.ScaleX, 0.98),
                        (AnimationProperty.ScaleY, 0.98)), "linear")
                    && draft.SetAnimationKeys(id, peak, Keys(
                        (AnimationProperty.Opacity, 1.0),
                        (AnimationProperty.PositionX, centerX),
                        (AnimationProperty.ScaleX, 1.04),
                        (AnimationProperty.ScaleY, 1.04)), "smooth")
                    && draft.SetAnimationKeys(id, endFrame - 1, Keys(
                        (AnimationProperty.Opacity, 0.88),
                        (AnimationProperty.PositionX, centerX + drift),
                        (AnimationProperty.ScaleX, 1.08),
                        (AnimationProperty.ScaleY, 1.08)), "smooth");
            });
    }

    // ---------------------------------------------------------------- prism light leak

    /// <summary>
    /// Film-edge light leak: a warm orange glow hugging one side of the frame that runs through red,
    /// magenta and violet into cyan as it fades across the canvas, ribbed by deterministic emulsion
    /// texture so it never looks like a flat gradient. The layer is clipped to
    /// <c>[startFrame, endFrame)</c> and creeps a couple of percent inward while it burns.
    /// </summary>
    /// <param name="doc">Document to edit; the entire leak lands on one undo step.</param>
    /// <param name="startFrame">First frame the leak is visible on; must be 0 or later.</param>
    /// <param name="endFrame">Frame the clip ends before, giving the clip <c>[startFrame, endFrame)</c>;
    /// it must be at least two frames long and inside <see cref="ProjectTimeline.MaxFrames"/>.</param>
    /// <param name="fromLeft">True leaks in from the left edge, false from the right.</param>
    /// <param name="intensity">Leak strength, clamped to 0.05–1; a NaN or infinite value falls back
    /// to <see cref="DefaultLeakIntensity"/>.</param>
    /// <returns>The created layer, or <see langword="null"/> when the range, the canvas or the document
    /// pixel budget rejects the leak.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is null.</exception>
    public static ProjectLayerRecord? ApplyPrismLightLeak(
        EditorDocument doc,
        int startFrame,
        int endFrame,
        bool fromLeft = true,
        double intensity = DefaultLeakIntensity)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!ValidClip(startFrame, endFrame, 2) || !FitsBudget(doc, 1)) return null;

        int width = Math.Max(1, doc.Snapshot.Manifest.Width), height = Math.Max(1, doc.Snapshot.Manifest.Height);
        double strength = ClampFinite(intensity, MinIntensity, MaxIntensity, DefaultLeakIntensity);

        var surface = PrismLightLeakSurface(width, height, fromLeft, strength);
        return Publish(doc, surface, "OF_PrismLightLeak", LayerBlendMode.LinearDodge, startFrame, endFrame,
            "OpticalPrismLightLeak", (draft, id) =>
            {
                int peak = PeakFrame(startFrame, endFrame, 4);
                double centerX = width * 0.5, direction = fromLeft ? 1 : -1;
                return draft.SetAnimationKeys(id, startFrame, Keys(
                        (AnimationProperty.Opacity, 0.40),
                        (AnimationProperty.PositionX, centerX - direction * width * 0.015),
                        (AnimationProperty.ScaleX, 1.04),
                        (AnimationProperty.ScaleY, 1.04)), "linear")
                    && draft.SetAnimationKeys(id, peak, Keys(
                        (AnimationProperty.Opacity, 1.0),
                        (AnimationProperty.PositionX, centerX),
                        (AnimationProperty.ScaleX, 1.0),
                        (AnimationProperty.ScaleY, 1.0)), "smooth")
                    && draft.SetAnimationKeys(id, endFrame - 1, Keys(
                        (AnimationProperty.Opacity, 0.80),
                        (AnimationProperty.PositionX, centerX + direction * width * 0.022),
                        (AnimationProperty.ScaleX, 1.03),
                        (AnimationProperty.ScaleY, 1.03)), "smooth");
            });
    }

    // ---------------------------------------------------------------- spotlight sweep

    /// <summary>
    /// Volumetric spotlight sweep: a soft cone that spills from a lamp near the top of the frame, with a
    /// near-white bloom at its source, faint light shafts across its body and a tint that cools as the
    /// beam travels. The layer translates from <paramref name="startXFrac"/> to
    /// <paramref name="endXFrac"/> while it swings <see cref="SweepTiltDeg"/> degrees either side of
    /// vertical, so the beam crosses the frame like a moving stage lamp. Clipped strictly to
    /// <c>[startFrame, endFrame)</c>.
    /// </summary>
    /// <param name="doc">Document to edit; the entire sweep lands on one undo step.</param>
    /// <param name="startFrame">First frame the cone is visible on; must be 0 or later.</param>
    /// <param name="endFrame">Frame the clip ends before, giving the clip <c>[startFrame, endFrame)</c>;
    /// it must be at least two frames long and inside <see cref="ProjectTimeline.MaxFrames"/>.</param>
    /// <param name="startXFrac">Horizontal position the sweep starts from, clamped to 0–1.</param>
    /// <param name="endXFrac">Horizontal position the sweep ends on, clamped to 0–1.</param>
    /// <param name="coneWidthFrac">Cone width at the bottom edge as a fraction of the canvas width,
    /// clamped to 0.04–0.90; a NaN or infinite value falls back to
    /// <see cref="DefaultConeWidthFrac"/>.</param>
    /// <param name="color">sRGB tint of the beam, each channel 0–1. <see langword="null"/> keeps the
    /// default warm gold; the lamp's white tip stays. A channel outside 0–1 refuses the call.</param>
    /// <returns>The created layer, or <see langword="null"/> when the range, the coordinates, the tint,
    /// the canvas or the document pixel budget rejects the sweep.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is null.</exception>
    public static ProjectLayerRecord? ApplySpotlightSweep(
        EditorDocument doc,
        int startFrame,
        int endFrame,
        double startXFrac = DefaultSweepStartXFrac,
        double endXFrac = DefaultSweepEndXFrac,
        double coneWidthFrac = DefaultConeWidthFrac,
        AdjustmentColor? color = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!double.IsFinite(startXFrac) || !double.IsFinite(endXFrac) || color is { IsValid: false }) return null;
        if (!ValidClip(startFrame, endFrame, 2) || !FitsBudget(doc, 1)) return null;

        int width = Math.Max(1, doc.Snapshot.Manifest.Width), height = Math.Max(1, doc.Snapshot.Manifest.Height);
        double from = Math.Clamp(startXFrac, 0, 1), to = Math.Clamp(endXFrac, 0, 1);
        double cone = ClampFinite(coneWidthFrac, MinConeWidthFrac, MaxConeWidthFrac, DefaultConeWidthFrac);
        var tint = color is null ? SpotlightGold : new Rgb(color.Red, color.Green, color.Blue);

        var surface = SpotlightSweepSurface(width, height, cone, tint);
        return Publish(doc, surface, "OF_SpotlightSweep", LayerBlendMode.LinearDodge, startFrame, endFrame,
            "OpticalSpotlightSweep", (draft, id) =>
            {
                int peak = PeakFrame(startFrame, endFrame, 2);
                return draft.SetAnimationKeys(id, startFrame, Keys(
                        (AnimationProperty.Opacity, 0.55),
                        (AnimationProperty.PositionX, width * from),
                        (AnimationProperty.Rotation, -SweepTiltDeg),
                        (AnimationProperty.ScaleX, 1.0),
                        (AnimationProperty.ScaleY, 1.0)), "linear")
                    && draft.SetAnimationKeys(id, peak, Keys(
                        (AnimationProperty.Opacity, 1.0),
                        (AnimationProperty.PositionX, width * 0.5 * (from + to)),
                        (AnimationProperty.Rotation, 0.0),
                        (AnimationProperty.ScaleX, 1.05),
                        (AnimationProperty.ScaleY, 1.05)), "smooth")
                    && draft.SetAnimationKeys(id, endFrame - 1, Keys(
                        (AnimationProperty.Opacity, 0.85),
                        (AnimationProperty.PositionX, width * to),
                        (AnimationProperty.Rotation, SweepTiltDeg),
                        (AnimationProperty.ScaleX, 1.03),
                        (AnimationProperty.ScaleY, 1.03)), "smooth");
            });
    }

    // ---------------------------------------------------------------- publication

    /// <summary>
    /// Writes one generated layer with its blend mode, its strictly closed clip and its keys inside a
    /// single automation draft, so the whole flare is exactly one history step and a refused write
    /// leaves no trace. The draft, not this method, validates the manifest it publishes.
    /// </summary>
    private static ProjectLayerRecord? Publish(
        EditorDocument doc,
        Surface surface,
        string layerName,
        LayerBlendMode blendMode,
        int startFrame,
        int endFrame,
        string operation,
        Func<EditorDocument, Guid, bool> animate)
    {
        ProjectLayerRecord? created = null;
        bool ok = true;
        var edit = doc.PrepareAutomation(draft =>
        {
            var timeline = draft.Snapshot.Manifest.Timeline;
            int fps = timeline?.FramesPerSecond ?? DefaultFramesPerSecond;
            int duration = Math.Max(timeline?.DurationFrames ?? DefaultDurationFrames, endFrame);
            ok &= draft.SetAnimationSettings(duration, fps, timeline?.Loop ?? true);

            draft.Snapshot.Manifest.ActiveLayerId = null;
            var layer = draft.ImportImage(surface, layerName);
            layer.BlendMode = blendMode;
            created = layer;
            ok &= draft.SetAnimationClip(layer.Id, startFrame, endFrame);
            if (ok) ok = animate(draft, layer.Id);
        }, operation);
        return ok && edit.Commit() ? created : null;
    }

    /// <summary>
    /// The frame the flare reaches full strength on: a quarter to a third of the window in, never the
    /// first frame and never past the last one, so even a two-frame clip is a legal curve.
    /// </summary>
    private static int PeakFrame(int startFrame, int endFrame, int divisor) =>
        Math.Min(endFrame - 1, startFrame + Math.Max(1, (endFrame - startFrame) / Math.Max(1, divisor)));

    /// <summary>A key set built from tuples, so a three-property keyframe stays one readable line.</summary>
    private static Dictionary<AnimationProperty, double> Keys(params (AnimationProperty Property, double Value)[] values)
    {
        var keys = new Dictionary<AnimationProperty, double>(values.Length);
        foreach (var (property, value) in values) keys[property] = value;
        return keys;
    }

    // ---------------------------------------------------------------- argument and budget guards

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
    /// True when one more canvas-sized layer still fits the per-surface limit and the document pixel
    /// budget. Generating pixels the draft would reject afterwards is the one failure path this
    /// library must never take.
    /// </summary>
    private static bool FitsBudget(EditorDocument doc, int canvasSurfaces)
    {
        long canvas = (long)Math.Max(1, doc.Snapshot.Manifest.Width) * Math.Max(1, doc.Snapshot.Manifest.Height);
        if (canvas > Limits.MaxSurfacePixels) return false;
        return canvas * canvasSurfaces <= Limits.DocumentPixelBudget - Pixels(doc.Snapshot);
    }

    // ---------------------------------------------------------------- procedural surfaces

    /// <summary>
    /// The anamorphic streak itself: three vertically stacked bands of different thickness and reach
    /// (white razor, crimson inner, cyan halo) plus a round blown-out kernel, mixed into one
    /// premultiplied surface so a single Screen layer carries the whole flare.
    /// </summary>
    private static Surface AnamorphicStreakSurface(
        int width, int height, double xFrac, double yFrac, Rgb halo, double intensity, double reach)
    {
        var surface = new Surface(Math.Max(1, width), Math.Max(1, height));
        int w = surface.Width, h = surface.Height;
        double centerX = w * xFrac, centerY = h * yFrac;

        // Every thickness scales with the frame, so a 64 px preview and a 1080 px master read alike.
        double razor = Math.Max(0.6, h * 0.0035);
        double inner = Math.Max(1.0, h * 0.0130);
        double outer = Math.Max(1.6, h * 0.0340);
        double kernel = Math.Max(1.2, h * 0.0110);
        double halfSpan = Math.Max(1.0, w * reach * 0.5);
        double fringe = Math.Max(0.5, h * 0.0012);

        for (int y = 0; y < h; y++)
        {
            int row = y * surface.Stride;
            double dy = y + 0.5 - centerY;
            // The vertical profile does not change across the row, only the band thicknesses do.
            double razorY = Math.Exp(-(dy * dy) / (2 * razor * razor));
            double innerY = Math.Exp(-((dy + fringe) * (dy + fringe)) / (2 * inner * inner));
            double outerY = Math.Exp(-((dy - fringe) * (dy - fringe)) / (2 * outer * outer));
            for (int x = 0; x < w; x++)
            {
                double dx = x + 0.5 - centerX;
                double taper = Math.Clamp(1 - Math.Abs(dx) / halfSpan, 0, 1);
                double smooth = taper * taper * (3 - 2 * taper);
                double white = razorY * Math.Pow(smooth, 1.0) * 0.96;
                double crimson = innerY * Math.Pow(smooth, 1.7) * 0.58;
                double cyan = outerY * Math.Pow(smooth, 2.6) * 0.42;
                double core = Math.Exp(-(dx * dx + dy * dy) / (2 * kernel * kernel));
                double alpha = Math.Clamp((1 - (1 - white) * (1 - crimson) * (1 - cyan) * (1 - core)) * intensity, 0, 1);
                if (alpha < 0.0015) continue;

                double total = white + crimson + cyan + core;
                var tint = new Rgb(
                    (white * HotWhite.R + crimson * StreakCrimson.R + cyan * halo.R + core * HotWhite.R) / total,
                    (white * HotWhite.G + crimson * StreakCrimson.G + cyan * halo.G + core * HotWhite.G) / total,
                    (white * HotWhite.B + crimson * StreakCrimson.B + cyan * halo.B + core * HotWhite.B) / total);
                Write(surface, row + x * 4, alpha, tint);
            }
        }
        return surface;
    }

    /// <summary>
    /// The hexagonal ghost chain: ghosts spaced along the axis that runs from the light source through
    /// the canvas center, each a rotated hexagon with a bright rim, plus the source's own white bloom.
    /// The ghosts are laid out as fractions of the room the frame actually has along that axis, so a
    /// chain fills the picture instead of crowding the corner when the source sits near one. The axis
    /// falls back to "straight down" when the source sits on the center and there is no direction.
    /// </summary>
    private static Surface HexBokehFlareSurface(
        int width, int height, double sourceXFrac, double sourceYFrac, int ghosts, Rgb warm)
    {
        var surface = new Surface(Math.Max(1, width), Math.Max(1, height));
        int w = surface.Width, h = surface.Height;
        double minSide = Math.Min(w, h);
        double sourceX = w * sourceXFrac, sourceY = h * sourceYFrac;
        double centerX = w * 0.5, centerY = h * 0.5;
        double axisX = centerX - sourceX, axisY = centerY - sourceY;
        double axisLength = Math.Sqrt(axisX * axisX + axisY * axisY);
        if (axisLength < minSide * 0.02)
        {
            axisX = 0;
            axisY = -1;
        }
        else
        {
            axisX /= axisLength;
            axisY /= axisLength;
        }

        // How far the axis can run from the canvas center before it leaves the frame.
        double roomX = axisX > 1e-9 ? (w - centerX) / axisX : axisX < -1e-9 ? centerX / -axisX : double.PositiveInfinity;
        double roomY = axisY > 1e-9 ? (h - centerY) / axisY : axisY < -1e-9 ? centerY / -axisY : double.PositiveInfinity;
        double room = Math.Min(roomX, roomY);
        if (!double.IsFinite(room) || room < 1) room = minSide * 0.5;

        for (int ghost = 0; ghost < ghosts; ghost++)
        {
            // Ghosts run outward from the center, growing larger and fainter the further they reflect.
            double step = (ghost + 1) / (double)(ghosts + 1);
            double travel = room * (0.26 + 0.72 * step);
            double wave = 0.5 + 0.5 * Math.Sin(ghost * 1.93 + 0.7);
            double radius = Math.Max(1.5, minSide * (0.042 + 0.046 * wave) * (0.85 + 0.35 * step));
            double angle = (ghost % 2 == 0 ? 1 : -1) * 0.16 * ghost;
            // Alternating glass and coating tints, never blended into each other: a mix of both is grey.
            var tint = ghost % 2 == 0 ? Mix(warm, HotWhite, 0.18) : Mix(BokehCyan, HotWhite, 0.12);
            RenderHexagon(surface, centerX + axisX * travel, centerY + axisY * travel,
                radius, angle, tint, 1.0 - 0.30 * step);
        }

        RenderBloom(surface, sourceX, sourceY, Math.Max(2, minSide * 0.070), HotWhite, 1.0);
        return surface;
    }

    /// <summary>One anti-aliased hexagonal aperture ghost, added into the surface's premultiplied pixels.</summary>
    private static void RenderHexagon(
        Surface surface, double centerX, double centerY, double radius, double angle, Rgb tint, double brightness)
    {
        double cos = Math.Cos(angle), sin = Math.Sin(angle);
        // The box reaches past the aperture so the lens bloom around its edge is drawn too.
        double reach = radius * 1.50 + 2;
        int left = Math.Max(0, (int)Math.Floor(centerX - reach));
        int right = Math.Min(surface.Width - 1, (int)Math.Ceiling(centerX + reach));
        int top = Math.Max(0, (int)Math.Floor(centerY - reach));
        int bottom = Math.Min(surface.Height - 1, (int)Math.Ceiling(centerY + reach));
        for (int y = top; y <= bottom; y++)
        {
            int row = y * surface.Stride;
            for (int x = left; x <= right; x++)
            {
                double dx = x + 0.5 - centerX, dy = y + 0.5 - centerY;
                double distance = HexagonDistance(dx * cos + dy * sin, -dx * sin + dy * cos, radius);
                double coverage = Math.Clamp(0.5 - distance, 0, 1);
                // The glass is nearly clear inside and brightest on its rim, and always translucent: a
                // ghost is light passing through an aperture, never an opaque tile.
                double normalized = Math.Clamp(-distance / radius, 0, 1);
                double rim = Math.Exp(-Math.Pow((normalized - 0.93) / 0.075, 2)) * 0.90;
                double body = 0.10 + 0.30 * Math.Pow(1 - normalized * normalized, 1.5) + rim;
                double bloom = Math.Exp(-Math.Max(distance, 0) / Math.Max(1, radius * 0.28)) * 0.14;
                double energy = coverage * body * 0.65 + bloom;
                AddPremultiplied(surface, row + x * 4, energy * brightness, tint);
            }
        }
    }

    /// <summary>A soft round bloom with no rim: the light source itself, or the spotlight's lamp.</summary>
    private static void RenderBloom(Surface surface, double centerX, double centerY, double radius, Rgb tint, double strength)
    {
        int left = Math.Max(0, (int)Math.Floor(centerX - radius * 2.5));
        int right = Math.Min(surface.Width - 1, (int)Math.Ceiling(centerX + radius * 2.5));
        int top = Math.Max(0, (int)Math.Floor(centerY - radius * 2.5));
        int bottom = Math.Min(surface.Height - 1, (int)Math.Ceiling(centerY + radius * 2.5));
        for (int y = top; y <= bottom; y++)
        {
            int row = y * surface.Stride;
            double dy = y + 0.5 - centerY;
            for (int x = left; x <= right; x++)
            {
                double dx = x + 0.5 - centerX;
                double falloff = Math.Exp(-(dx * dx + dy * dy) / (2 * radius * radius));
                AddPremultiplied(surface, row + x * 4, falloff * strength, tint);
            }
        }
    }

    /// <summary>
    /// Signed distance to a regular hexagon of circumradius <paramref name="radius"/>: negative inside,
    /// positive outside, which is what makes the aperture edge one pixel of clean anti-aliasing.
    /// </summary>
    private static double HexagonDistance(double x, double y, double radius)
    {
        const double Kx = -0.8660254037844386, Ky = 0.5, Kz = 0.5773502691896257;
        double px = Math.Abs(x), py = Math.Abs(y);
        double projection = Math.Min(Kx * px + Ky * py, 0);
        px -= 2 * projection * Kx;
        py -= 2 * projection * Ky;
        px -= Math.Clamp(px, -Kz * radius, Kz * radius);
        py -= radius;
        return Math.Sqrt(px * px + py * py) * Math.Sign(py);
    }

    /// <summary>
    /// The film leak: a warm orange edge glow that disperses through magenta and violet into cyan as it
    /// fades inward, broken into ribs parallel to the edge by a deterministic emulsion pattern and
    /// dusted with seeded grain.
    /// </summary>
    private static Surface PrismLightLeakSurface(int width, int height, bool fromLeft, double intensity)
    {
        var surface = new Surface(Math.Max(1, width), Math.Max(1, height));
        int w = surface.Width, h = surface.Height;
        for (int y = 0; y < h; y++)
        {
            int row = y * surface.Stride;
            double v = (y + 0.5) / h;
            // A soft vertical body: a leak is strongest through the middle of the frame, not at its corners.
            double vertical = 0.55 + 0.45 * Math.Exp(-((v - 0.42) / 0.36) * ((v - 0.42) / 0.36));
            double blotch = 0.78 + 0.22 * (0.5 + 0.5 * Math.Sin(v * 7.3 + 1.1));
            for (int x = 0; x < w; x++)
            {
                double u = (x + 0.5) / w;
                double fromEdge = Math.Clamp(fromLeft ? 1 - u : u, 0, 1);
                double body = Math.Pow(fromEdge, 1.9);
                if (body < 0.004) continue;

                // Ribs run parallel to the edge the leak pours in from, the way a real leak fans out.
                double inward = 1 - fromEdge;
                double rib = 0.62 + 0.38 * (0.5 + 0.5 * Math.Sin(inward * 46 + v * 2.7));
                double grain = 0.90 + 0.10 * Noise(x, y, LeakGrainSalt);
                double alpha = Math.Clamp(body * rib * vertical * blotch * grain * intensity * 1.35, 0, 1);
                if (alpha < 0.004) continue;

                var tint = LeakTint(Math.Clamp(inward * 1.35, 0, 1));
                // The hottest part of a leak is nearly white-orange right at the frame edge.
                double warmth = Math.Clamp((fromEdge - 0.70) / 0.30, 0, 1) * 0.55;
                Write(surface, row + x * 4, alpha, Mix(tint, LeakOrange, warmth));
            }
        }
        return surface;
    }

    /// <summary>
    /// The leak's prism ramp: warm orange at the frame edge, red, magenta, violet, then cyan as it fades
    /// into the picture. It deliberately skips the yellow-green region, which reads as a color cast.
    /// </summary>
    private static Rgb LeakTint(double t)
    {
        var edge = new Rgb(1.00, 0.72, 0.34);
        if (t <= 0.22) return Mix(edge, new Rgb(1.00, 0.42, 0.30), t / 0.22);
        if (t <= 0.46) return Mix(new Rgb(1.00, 0.42, 0.30), new Rgb(0.95, 0.28, 0.62), (t - 0.22) / 0.24);
        if (t <= 0.72) return Mix(new Rgb(0.95, 0.28, 0.62), new Rgb(0.62, 0.34, 1.00), (t - 0.46) / 0.26);
        return Mix(new Rgb(0.62, 0.34, 1.00), new Rgb(0.30, 0.78, 1.00), Math.Clamp((t - 0.72) / 0.28, 0, 1));
    }

    /// <summary>
    /// The spotlight cone: a soft fan from a lamp near the top of the frame, brightest just below the
    /// lamp and cooling with distance, with deterministic shafts across its body. The light fades to
    /// nothing over the last few percent of each border, so the layer can translate and rotate across
    /// the frame without the artwork's own edge ever appearing as a straight cut.
    /// </summary>
    private static Surface SpotlightSweepSurface(int width, int height, double coneWidthFrac, Rgb tint)
    {
        var surface = new Surface(Math.Max(1, width), Math.Max(1, height));
        int w = surface.Width, h = surface.Height;
        double apexX = w * 0.5, apexY = h * 0.16;
        double spread = Math.Max(1.0, w * coneWidthFrac * 0.5);
        double sourceRadius = Math.Max(1.5, Math.Min(w, h) * 0.045);
        double body = Math.Max(1.0, h - apexY);
        double featherX = Math.Max(1.0, w * 0.07), featherY = Math.Max(1.0, h * 0.07);

        for (int y = 0; y < h; y++)
        {
            int row = y * surface.Stride;
            double dy = y + 0.5 - apexY;
            double depth = dy / body;
            double sourceY = Math.Exp(-(dy * dy) / (2 * sourceRadius * sourceRadius));
            // The cone dissipates before it reaches the edge of its own surface, so the layer can be
            // displaced and swung without ever showing the straight cut of the artwork's border.
            double edgeY = Smoothstep(Math.Min(y + 0.5, h - y - 0.5) / featherY);
            for (int x = 0; x < w; x++)
            {
                double dx = x + 0.5 - apexX;
                double alpha = 0;
                if (depth > 0)
                {
                    double half = spread * depth;
                    double lateral = Math.Abs(dx) / Math.Max(0.5, half);
                    double falloff = Math.Pow(1 - Math.Min(1, depth) * 0.38, 1.10);
                    // Dust in the air splits the cone into shafts, and the cone's edge bleeds into a halo.
                    double shaft = 0.60 + 0.40 * (0.5 + 0.5 * Math.Sin(lateral * 4.4 + depth * 1.8));
                    double core = Math.Pow(Math.Clamp(1 - lateral, 0, 1), 1.30) * shaft;
                    double halo = Math.Pow(Math.Clamp(1 - lateral / 2.10, 0, 1), 2.40) * 0.30;
                    alpha = (core + halo) * falloff * 0.78;
                }

                // The lamp itself, a small near-white bloom the beam falls off from.
                double source = sourceY * Math.Exp(-(dx * dx) / (2 * sourceRadius * sourceRadius));
                alpha = Math.Clamp(alpha + source * 0.90, 0, 1);
                if (alpha < 0.005) continue;

                double feather = edgeY * Smoothstep(Math.Min(x + 0.5, w - x - 0.5) / featherX);
                if (feather <= 0.002) continue;
                Write(surface, row + x * 4, alpha * feather, Mix(tint, LampWhite, Math.Clamp(source * 1.6, 0, 1)));
            }
        }
        return surface;
    }

    // ---------------------------------------------------------------- pixel helpers

    /// <summary>A straight sRGB trihedron, used only inside this library to mix tints before premultiplying.</summary>
    private readonly record struct Rgb(double R, double G, double B);

    /// <summary>Writes one premultiplied pixel: the channels carry the tint already scaled by coverage.</summary>
    private static void Write(Surface surface, int index, double coverage, Rgb tint)
    {
        surface.Pixels[index] = Byte(tint.R * coverage);
        surface.Pixels[index + 1] = Byte(tint.G * coverage);
        surface.Pixels[index + 2] = Byte(tint.B * coverage);
        surface.Pixels[index + 3] = Byte(coverage);
    }

    /// <summary>
    /// Adds one premultiplied contribution onto an existing pixel, saturating at white. Adding the
    /// coverage and the tint-scaled channels together keeps every pixel premultiplied (rgb never
    /// exceeds alpha), which is what the compositor's Screen and LinearDodge paths expect.
    /// </summary>
    private static void AddPremultiplied(Surface surface, int index, double coverage, Rgb tint)
    {
        if (coverage < 0.0015) return;
        surface.Pixels[index] = Saturate(surface.Pixels[index] + Byte(tint.R * coverage));
        surface.Pixels[index + 1] = Saturate(surface.Pixels[index + 1] + Byte(tint.G * coverage));
        surface.Pixels[index + 2] = Saturate(surface.Pixels[index + 2] + Byte(tint.B * coverage));
        surface.Pixels[index + 3] = Saturate(surface.Pixels[index + 3] + Byte(coverage));
    }

    /// <summary>Adds two bytes without wrapping around.</summary>
    private static byte Saturate(int value) => value >= 255 ? (byte)255 : (byte)value;

    /// <summary>An sRGB channel from a 0–1 value.</summary>
    private static byte Byte(double value) => (byte)Math.Clamp((int)Math.Round(Math.Clamp(value, 0, 1) * 255), 0, 255);

    /// <summary>Hermite smoothing of a 0–1 ramp, used for every soft edge in this library.</summary>
    private static double Smoothstep(double value)
    {
        double t = Math.Clamp(value, 0, 1);
        return t * t * (3 - 2 * t);
    }

    /// <summary>Linear blend from <paramref name="from"/> to <paramref name="to"/>.</summary>
    private static Rgb Mix(Rgb from, Rgb to, double amount)
    {
        double t = Math.Clamp(amount, 0, 1);
        return new Rgb(from.R + (to.R - from.R) * t, from.G + (to.G - from.G) * t, from.B + (to.B - from.B) * t);
    }

    /// <summary>Deterministic white noise in 0–1 from a pixel coordinate, so two renders match byte for byte.</summary>
    private static double Noise(int x, int y, uint salt)
    {
        uint mixed = (uint)x * 374761393u + (uint)y * 668265263u + salt;
        mixed = (mixed ^ (mixed >> 13)) * 1274126177u;
        mixed ^= mixed >> 16;
        return (mixed & 0xFFFFFF) / 16777215.0;
    }
}
