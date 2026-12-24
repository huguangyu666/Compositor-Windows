namespace Compositor.Core;

/// <summary>
/// Four deterministic comic-book / manga overlay layers for live-action comic adaptations such as a
/// "The Boys" style MV. Each one is a single undoable automation step that drops a procedurally
/// drawn, premultiplied RGBA layer over the shot:
/// <list type="number">
///   <item><see cref="ApplyRadialSpeedLines"/>: the Japanese concentration burst — a clear center and a
///   fan of needles racing outward, with a rotation and brightness flicker keyed across the clip.</item>
///   <item><see cref="ApplyDirectionalActionLines"/>: American action streaks running with a fast pan,
///   parallel to the movement and sliding along it across the clip.</item>
///   <item><see cref="ApplyHalftoneDotScreen"/>: a vintage print screen whose dots swell toward the
///   edges of the frame, laid over the shot at a chosen opacity.</item>
///   <item><see cref="ApplyComicPanelGrid"/>: black comic gutters that cut the frame into panels —
///   <c>2x2</c>, <c>3-strip</c> or <c>diagonal-split</c> — with a hand-drawn slant on the dividers.</item>
/// </list>
/// <para>
/// Every preset closes its clip strictly on <c>[startFrame, endFrame)</c>, so a frame before or after
/// the range renders byte-identically to the untouched document; the whole preset is one history
/// step, so a single undo removes the layer, its pixels and its track. Arguments are validated rather
/// than repaired: a NaN, an out-of-range count, an unknown panel layout, a span shorter than two
/// frames, or a canvas the pixel budget cannot afford is refused with <see langword="null"/> and the
/// document is left alone. Pixels are generated from a fixed seed, so the same arguments always paint
/// the same bytes. A document without a timeline gets one long enough to hold the clip; a range that
/// runs past an existing timeline's end grows it, and a clip that ended exactly on the old last frame
/// follows the new end, which is the same open-tail rule the editor applies to a manual duration change.
/// </para>
/// </summary>
public static class MangaOverlayLibrary
{
    /// <summary>Frames per second a preset assumes when the document has no timeline yet.</summary>
    private const int DefaultFps = 30;

    /// <summary>Timeline length a preset creates when the document has no timeline yet.</summary>
    private const int DefaultDuration = 180;

    /// <summary>
    /// Extra surface around the canvas for the rotating preset. The layer stays centered on the
    /// canvas center, so this margin is what keeps the corners covered while the field wobbles.
    /// </summary>
    private const double WobbleMargin = 1.16;

    /// <summary>Extra surface for the drifting preset, matched to <see cref="DriftFraction"/>.</summary>
    private const double DriftMargin = 1.10;

    /// <summary>How far the directional field slides along its own axis, as a fraction of the short side.</summary>
    private const double DriftFraction = 0.035;

    /// <summary>The widest wobble the radial preset asks for; a narrow margin may cap it further.</summary>
    private const double DesiredWobbleDegrees = 0.55;

    /// <summary>Below this a wobble is invisible, so the preset writes no rotation keys at all.</summary>
    private const double MinWobbleDegrees = 0.08;

    /// <summary>Most keys a flicker writes to one property, so a long clip never floods the timeline.</summary>
    private const int MaxFlickerKeys = 48;

    // --- Published limits and defaults (the MCP schema and the tests read these) ---

    /// <summary>Frames a clip must hold, so a preset always has a range to close.</summary>
    public const int MinimumClipFrames = 2;

    /// <summary>Smallest and largest accepted concentration line count.</summary>
    public const int MinLineCount = 8, MaxLineCount = 240;

    /// <summary>
    /// Accepted clear-center radius, as a fraction of the short side. The upper end stays inside the
    /// canvas corner at 0.6 so at least the outer third of a square frame can carry ink.
    /// </summary>
    public const double MinInnerClearRadiusFrac = 0.05, MaxInnerClearRadiusFrac = 0.6;

    /// <summary>Smallest and largest accepted streak count across the frame.</summary>
    public const int MinDensity = 4, MaxDensity = 200;

    /// <summary>Smallest and largest accepted halftone screen pitch, in document pixels.</summary>
    public const int MinDotSpacingPx = 2, MaxDotSpacingPx = 96;

    /// <summary>Smallest and largest accepted comic gutter width, in document pixels.</summary>
    public const int MinGutterPx = 1, MaxGutterPx = 400;

    /// <summary>Widest accepted hand-drawn slant on the panel dividers, in degrees.</summary>
    public const double MaxSlantDeg = 45.0;

    /// <summary>Vanishing point the radial preset uses when none is passed.</summary>
    public const double DefaultCenterFrac = 0.5;

    /// <summary>Ray count the radial preset uses when none is passed.</summary>
    public const int DefaultLineCount = 72;

    /// <summary>Clear center the radial preset uses when none is passed.</summary>
    public const double DefaultInnerClearRadiusFrac = 0.28;

    /// <summary>Travel direction the directional preset uses when none is passed.</summary>
    public const double DefaultAngleDeg = 0.0;

    /// <summary>Streak count the directional preset uses when none is passed.</summary>
    public const int DefaultDensity = 48;

    /// <summary>Screen pitch the halftone preset uses when none is passed.</summary>
    public const int DefaultDotSpacingPx = 10;

    /// <summary>Layer opacity the halftone preset uses when none is passed.</summary>
    public const double DefaultOpacity = 0.35;

    /// <summary>Page the panel preset uses when none is passed.</summary>
    public const string DefaultLayout = "2x2";

    /// <summary>Gutter width the panel preset uses when none is passed.</summary>
    public const int DefaultGutterPx = 14;

    /// <summary>Hand-drawn slant the panel preset uses when none is passed.</summary>
    public const double DefaultSlantDeg = -3.0;

    // --- Fixed tuning and seeds ---

    /// <summary>Surface factor that lets the drifting preset slide without uncovering an edge.</summary>
    private const double StreakPresent = 0.78;

    /// <summary>Fixed seed of the concentration-line jitter, so repeated calls paint identical pixels.</summary>
    private const uint RadialSeed = 0x9E37_79B9u;

    /// <summary>Fixed seed of the action-streak layout.</summary>
    private const uint DirectionalSeed = 0x243F_6A88u;

    // --- Presets ---

    /// <summary>
    /// Radial concentration lines (集中線): a clear circle around the vanishing point with hundreds of
    /// ink needles radiating outward. The field is drawn on an oversized surface and centered on the
    /// canvas, so the per-frame rotation wobble never rotates a transparent corner into view.
    /// </summary>
    /// <param name="doc">Document to edit; the whole overlay lands on one undo step.</param>
    /// <param name="startFrame">First frame the layer is visible on; must be 0 or later.</param>
    /// <param name="endFrame">Frame the clip ends before, giving <c>[startFrame, endFrame)</c>; the span
    /// must be at least two frames and inside <see cref="ProjectTimeline.MaxFrames"/>.</param>
    /// <param name="centerXFrac">Vanishing point as a fraction of the canvas width; must be finite and
    /// inside 0–1, otherwise the call is refused.</param>
    /// <param name="centerYFrac">Vanishing point as a fraction of the canvas height; must be finite and
    /// inside 0–1, otherwise the call is refused.</param>
    /// <param name="lineCount">Number of rays, 8–240. A NaN-free integer outside that range refuses the call.</param>
    /// <param name="innerClearRadiusFrac">Radius of the clear center as a fraction of the short canvas
    /// side, 0.05–0.6; the rays start at a slightly ragged multiple of it.</param>
    /// <param name="color">sRGB ink, each channel from 0 to 1. <see langword="null"/> uses paper white,
    /// which reads over the dark, crimson-lit frames this overlay is built for.</param>
    /// <returns>The created layer, or <see langword="null"/> when an argument, the range, the canvas or
    /// the document pixel budget refuses the preset, in which case nothing was written.</returns>
    public static ProjectLayerRecord? ApplyRadialSpeedLines(
        EditorDocument doc,
        int startFrame,
        int endFrame,
        double centerXFrac = DefaultCenterFrac,
        double centerYFrac = DefaultCenterFrac,
        int lineCount = DefaultLineCount,
        double innerClearRadiusFrac = DefaultInnerClearRadiusFrac,
        AdjustmentColor? color = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!ValidClip(startFrame, endFrame, MinimumClipFrames)
            || !IsFraction(centerXFrac) || !IsFraction(centerYFrac)
            || lineCount is < MinLineCount or > MaxLineCount
            || !double.IsFinite(innerClearRadiusFrac) || innerClearRadiusFrac is < MinInnerClearRadiusFrac or > MaxInnerClearRadiusFrac
            || color is { IsValid: false })
            return null;

        int width = doc.Snapshot.Manifest.Width, height = doc.Snapshot.Manifest.Height;
        var (surfaceWidth, surfaceHeight) = Oversized(width, height, WobbleMargin);
        if (!FitsBudget(doc, (long)surfaceWidth * surfaceHeight)) return null;

        var ink = color ?? new AdjustmentColor(0.97, 0.97, 1.0);
        var surface = RadialSpeedLineSurface(surfaceWidth, surfaceHeight, width, height,
            centerXFrac, centerYFrac, lineCount, innerClearRadiusFrac, ink);
        double wobble = RotationAmplitudeDegrees(width, height, surfaceWidth, surfaceHeight, DesiredWobbleDegrees);

        int fps = doc.Snapshot.Manifest.Timeline?.FramesPerSecond ?? DefaultFps;
        int duration = Math.Max(doc.Snapshot.Manifest.Timeline?.DurationFrames ?? DefaultDuration, endFrame);

        ProjectLayerRecord? created = null;
        bool ok = true;
        var edit = doc.PrepareAutomation(draft =>
        {
            ok &= draft.SetAnimationSettings(duration, fps, draft.Snapshot.Manifest.Timeline?.Loop ?? true);
            draft.Snapshot.Manifest.ActiveLayerId = null;
            var layer = draft.ImportImage(surface, "Manga_RadialSpeedLines");
            layer.Transform = Centered(layer.Transform, width, height);
            created = layer;
            ok &= draft.SetAnimationClip(layer.Id, startFrame, endFrame);

            if (wobble >= MinWobbleDegrees)
            {
                uint state = RadialSeed;
                foreach (int frame in KeyFrames(startFrame, endFrame, MaxFlickerKeys))
                {
                    double noise = Noise(ref state);
                    ok &= draft.SetAnimationKeys(layer.Id, frame, new Dictionary<AnimationProperty, double>
                    {
                        [AnimationProperty.Rotation] = Math.Round((noise * 2 - 1) * wobble, 3),
                        [AnimationProperty.Opacity] = 0.90 + 0.10 * noise,
                    }, "linear");
                }
            }
        }, "MangaRadialSpeedLines");
        return ok && edit.Commit() ? created : null;
    }

    /// <summary>
    /// Directional action lines: fast parallel ink streaks running with a pan or a whip, all aligned to
    /// <paramref name="angleDeg"/> and sliding along that axis over the clip. The surface is oversized so
    /// the drift never uncovers a canvas edge.
    /// </summary>
    /// <param name="doc">Document to edit; the whole overlay lands on one undo step.</param>
    /// <param name="startFrame">First frame the layer is visible on; must be 0 or later.</param>
    /// <param name="endFrame">Frame the clip ends before, giving <c>[startFrame, endFrame)</c>; the span
    /// must be at least two frames and inside <see cref="ProjectTimeline.MaxFrames"/>.</param>
    /// <param name="angleDeg">Travel direction in degrees, clockwise and 0 pointing right: 0 is a lateral
    /// pan and 45 a down-right whip. Must be finite, otherwise the call is refused.</param>
    /// <param name="density">Streak count across the frame, 4–200; an integer outside that range refuses
    /// the call.</param>
    /// <param name="color">sRGB ink, each channel from 0 to 1. <see langword="null"/> uses paper white.</param>
    /// <returns>The created layer, or <see langword="null"/> when an argument, the range, the canvas or
    /// the document pixel budget refuses the preset, in which case nothing was written.</returns>
    public static ProjectLayerRecord? ApplyDirectionalActionLines(
        EditorDocument doc,
        int startFrame,
        int endFrame,
        double angleDeg = DefaultAngleDeg,
        int density = DefaultDensity,
        AdjustmentColor? color = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!ValidClip(startFrame, endFrame, MinimumClipFrames)
            || !double.IsFinite(angleDeg)
            || density is < MinDensity or > MaxDensity
            || color is { IsValid: false })
            return null;

        int width = doc.Snapshot.Manifest.Width, height = doc.Snapshot.Manifest.Height;
        var (surfaceWidth, surfaceHeight) = Oversized(width, height, DriftMargin);
        if (!FitsBudget(doc, (long)surfaceWidth * surfaceHeight)) return null;

        var ink = color ?? new AdjustmentColor(0.97, 0.97, 1.0);
        double radians = angleDeg * Math.PI / 180.0;
        var surface = DirectionalActionLineSurface(surfaceWidth, surfaceHeight, density, radians, ink);

        // The slide follows the streaks, but it is capped by the margin the surface actually gained, so
        // a canvas clamped at the maximum side keeps its edges covered instead of drifting off them.
        double reach = DriftFraction * Math.Min(width, height);
        double spareX = Math.Max(0, (surfaceWidth - width) * 0.5 - 0.5);
        double spareY = Math.Max(0, (surfaceHeight - height) * 0.5 - 0.5);
        double shiftX = Math.Clamp(Math.Cos(radians) * reach, -spareX, spareX);
        double shiftY = Math.Clamp(Math.Sin(radians) * reach, -spareY, spareY);
        double centerX = width * 0.5, centerY = height * 0.5;

        int fps = doc.Snapshot.Manifest.Timeline?.FramesPerSecond ?? DefaultFps;
        int duration = Math.Max(doc.Snapshot.Manifest.Timeline?.DurationFrames ?? DefaultDuration, endFrame);

        ProjectLayerRecord? created = null;
        bool ok = true;
        var edit = doc.PrepareAutomation(draft =>
        {
            ok &= draft.SetAnimationSettings(duration, fps, draft.Snapshot.Manifest.Timeline?.Loop ?? true);
            draft.Snapshot.Manifest.ActiveLayerId = null;
            var layer = draft.ImportImage(surface, "Manga_DirectionalActionLines");
            layer.Transform = Centered(layer.Transform, width, height);
            created = layer;
            ok &= draft.SetAnimationClip(layer.Id, startFrame, endFrame);

            if (Math.Max(Math.Abs(shiftX), Math.Abs(shiftY)) >= 0.5)
            {
                ok &= draft.SetAnimationKeys(layer.Id, startFrame, new Dictionary<AnimationProperty, double>
                {
                    [AnimationProperty.PositionX] = centerX - shiftX,
                    [AnimationProperty.PositionY] = centerY - shiftY,
                    [AnimationProperty.Opacity] = 0.93,
                }, "linear");
                ok &= draft.SetAnimationKeys(layer.Id, endFrame - 1, new Dictionary<AnimationProperty, double>
                {
                    [AnimationProperty.PositionX] = centerX + shiftX,
                    [AnimationProperty.PositionY] = centerY + shiftY,
                    [AnimationProperty.Opacity] = 1.0,
                }, "linear");
            }
        }, "MangaDirectionalActionLines");
        return ok && edit.Commit() ? created : null;
    }

    /// <summary>
    /// Vintage halftone screen: a rotated lattice of round ink dots whose radius grows toward the frame
    /// edges, laid over the shot at <paramref name="opacity"/>. The layer's own opacity carries the
    /// strength, so the screen stays adjustable in the editor afterwards.
    /// </summary>
    /// <param name="doc">Document to edit; the whole overlay lands on one undo step.</param>
    /// <param name="startFrame">First frame the layer is visible on; must be 0 or later.</param>
    /// <param name="endFrame">Frame the clip ends before, giving <c>[startFrame, endFrame)</c>; the span
    /// must be at least two frames and inside <see cref="ProjectTimeline.MaxFrames"/>.</param>
    /// <param name="dotSpacingPx">Screen pitch in document pixels, 2–96; a smaller pitch is a finer
    /// screen. An integer outside that range refuses the call.</param>
    /// <param name="opacity">Layer opacity, greater than 0 through 1, for example 0.35 for a screen that
    /// textures the shot without hiding it. A non-finite or out-of-range value refuses the call.</param>
    /// <returns>The created layer, or <see langword="null"/> when an argument, the range, the canvas or
    /// the document pixel budget refuses the preset, in which case nothing was written.</returns>
    public static ProjectLayerRecord? ApplyHalftoneDotScreen(
        EditorDocument doc,
        int startFrame,
        int endFrame,
        int dotSpacingPx = DefaultDotSpacingPx,
        double opacity = DefaultOpacity)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!ValidClip(startFrame, endFrame, MinimumClipFrames)
            || dotSpacingPx is < MinDotSpacingPx or > MaxDotSpacingPx
            || !double.IsFinite(opacity) || opacity is <= 0 or > 1)
            return null;

        int width = doc.Snapshot.Manifest.Width, height = doc.Snapshot.Manifest.Height;
        if (!FitsBudget(doc, (long)width * height)) return null;

        var surface = HalftoneDotSurface(width, height, dotSpacingPx);
        int fps = doc.Snapshot.Manifest.Timeline?.FramesPerSecond ?? DefaultFps;
        int duration = Math.Max(doc.Snapshot.Manifest.Timeline?.DurationFrames ?? DefaultDuration, endFrame);

        ProjectLayerRecord? created = null;
        bool ok = true;
        var edit = doc.PrepareAutomation(draft =>
        {
            ok &= draft.SetAnimationSettings(duration, fps, draft.Snapshot.Manifest.Timeline?.Loop ?? true);
            draft.Snapshot.Manifest.ActiveLayerId = null;
            var layer = draft.ImportImage(surface, "Manga_HalftoneDotScreen");
            layer.Opacity = opacity;
            created = layer;
            ok &= draft.SetAnimationClip(layer.Id, startFrame, endFrame);
        }, "MangaHalftoneDotScreen");
        return ok && edit.Commit() ? created : null;
    }

    /// <summary>
    /// Comic panel grid: an ink frame around the canvas plus gutters cutting it into panels. The outer
    /// frame stays square to the canvas and only the internal gutters take the hand-drawn slant, so the
    /// corners never fall outside the frame.
    /// </summary>
    /// <param name="doc">Document to edit; the whole overlay lands on one undo step.</param>
    /// <param name="startFrame">First frame the layer is visible on; must be 0 or later.</param>
    /// <param name="endFrame">Frame the clip ends before, giving <c>[startFrame, endFrame)</c>; the span
    /// must be at least two frames and inside <see cref="ProjectTimeline.MaxFrames"/>.</param>
    /// <param name="layout"><c>2x2</c> (a quartered page), <c>3-strip</c> (three stacked strips) or
    /// <c>diagonal-split</c> (two panels cut by the frame diagonal). Matching is case-insensitive;
    /// any other text refuses the call.</param>
    /// <param name="gutterPx">Gutter and outer-frame width in document pixels, 1–400, and at most a
    /// third of the short canvas side so the panels survive. A wider gutter refuses the call.</param>
    /// <param name="slantDeg">Hand-drawn slant of the internal gutters, -45 through 45 degrees; a NaN or
    /// infinite value refuses the call. The outer frame ignores it.</param>
    /// <returns>The created layer, or <see langword="null"/> when an argument, the range, the canvas or
    /// the document pixel budget refuses the preset, in which case nothing was written.</returns>
    public static ProjectLayerRecord? ApplyComicPanelGrid(
        EditorDocument doc,
        int startFrame,
        int endFrame,
        string layout = DefaultLayout,
        int gutterPx = DefaultGutterPx,
        double slantDeg = DefaultSlantDeg)
    {
        ArgumentNullException.ThrowIfNull(doc);
        string? normalized = NormalizeLayout(layout);
        if (normalized is null || !ValidClip(startFrame, endFrame, MinimumClipFrames)
            || gutterPx is < MinGutterPx or > MaxGutterPx
            || !double.IsFinite(slantDeg) || slantDeg is < -MaxSlantDeg or > MaxSlantDeg)
            return null;

        int width = doc.Snapshot.Manifest.Width, height = doc.Snapshot.Manifest.Height;
        if ((long)gutterPx * 3 > Math.Min(width, height)) return null;
        if (!FitsBudget(doc, (long)width * height)) return null;

        var surface = ComicPanelGridSurface(width, height, normalized, gutterPx, slantDeg);
        int fps = doc.Snapshot.Manifest.Timeline?.FramesPerSecond ?? DefaultFps;
        int duration = Math.Max(doc.Snapshot.Manifest.Timeline?.DurationFrames ?? DefaultDuration, endFrame);

        ProjectLayerRecord? created = null;
        bool ok = true;
        var edit = doc.PrepareAutomation(draft =>
        {
            ok &= draft.SetAnimationSettings(duration, fps, draft.Snapshot.Manifest.Timeline?.Loop ?? true);
            draft.Snapshot.Manifest.ActiveLayerId = null;
            var layer = draft.ImportImage(surface, $"Manga_ComicPanel_{normalized}");
            created = layer;
            ok &= draft.SetAnimationClip(layer.Id, startFrame, endFrame);
        }, "MangaComicPanelGrid");
        return ok && edit.Commit() ? created : null;
    }

    // --- Argument, timeline and budget guards ---

    /// <summary>
    /// True when <c>[startFrame, endFrame)</c> is a legal animation clip holding at least
    /// <paramref name="minimumSpan"/> frames inside the project's timeline limit.
    /// </summary>
    private static bool ValidClip(int startFrame, int endFrame, int minimumSpan) =>
        startFrame >= 0 && endFrame <= ProjectTimeline.MaxFrames && endFrame >= startFrame + (long)minimumSpan;

    /// <summary>True when the value is a finite fraction from 0 to 1.</summary>
    private static bool IsFraction(double value) => double.IsFinite(value) && value is >= 0 and <= 1;

    /// <summary>
    /// The canonical form of a panel layout, or <see langword="null"/> when the text is not one of the
    /// three supported pages.
    /// </summary>
    private static string? NormalizeLayout(string? layout) => layout?.Trim().ToLowerInvariant() switch
    {
        "2x2" or "2×2" or "quad" or "four-panel" => "2x2",
        "3-strip" or "3strip" or "3-strips" or "three-strip" or "strip" => "3-strip",
        "diagonal-split" or "diagonal" or "split" or "diagonal-cut" => "diagonal-split",
        _ => null,
    };

    /// <summary>Pixels the snapshot already holds, counted the way the automation draft counts them.</summary>
    private static long Pixels(ProjectSnapshot snapshot)
    {
        long used = 0;
        foreach (var image in snapshot.Images.Values) used += image.PixelCount;
        foreach (var mask in snapshot.Masks.Values) used += (long)mask.Width * mask.Height;
        return used;
    }

    /// <summary>
    /// True when a surface of <paramref name="surfacePixels"/> still fits the per-surface limit and the
    /// document pixel budget. Generating pixels the draft would reject afterwards is the one failure
    /// path this library must never take.
    /// </summary>
    private static bool FitsBudget(EditorDocument doc, long surfacePixels) =>
        surfacePixels <= Limits.MaxSurfacePixels && surfacePixels <= Limits.DocumentPixelBudget - Pixels(doc.Snapshot);

    /// <summary>
    /// The canvas plus a proportional margin, clamped to the supported side so an extreme canvas still
    /// produces a legal surface. The clamped case simply has less room to wobble or drift.
    /// </summary>
    private static (int Width, int Height) Oversized(int width, int height, double factor) =>
        ((int)Math.Min(Limits.MaxSide, Math.Ceiling(width * factor)),
         (int)Math.Min(Limits.MaxSide, Math.Ceiling(height * factor)));

    /// <summary>Re-centers an imported, oversized layer on the middle of the canvas.</summary>
    private static LayerTransform Centered(LayerTransform transform, int canvasWidth, int canvasHeight) => new()
    {
        Origin = new PointD((canvasWidth - transform.Size.Width) * 0.5, (canvasHeight - transform.Size.Height) * 0.5),
        Size = transform.Size,
        Rotation = transform.Rotation,
        FlipX = transform.FlipX,
        FlipY = transform.FlipY,
        Sampling = transform.Sampling,
    };

    /// <summary>
    /// Frames a wobble writes, spread over the clip and capped at <paramref name="maximum"/> keys: the
    /// first visible frame and the last visible frame are always included, so a very long span costs a
    /// flicker per many frames instead of one per frame.
    /// </summary>
    private static IEnumerable<int> KeyFrames(int startFrame, int endFrame, int maximum)
    {
        int span = endFrame - startFrame;
        int count = Math.Min(span, maximum);
        if (count <= 1)
        {
            yield return startFrame;
            yield break;
        }
        for (int index = 0; index < count; index++)
            yield return startFrame + (int)Math.Round(index * (span - 1) / (double)(count - 1), MidpointRounding.AwayFromZero);
    }

    /// <summary>
    /// How far the oversized overlay may rotate before its own edge would leave a canvas corner
    /// uncovered. The corner sits at polar radius <c>R</c> from the layer center, so after a rotation
    /// θ its coordinates in the layer's axes are at most <c>R cos(θ - φ)</c>; the surface half extent
    /// is the limit on that projection. The answer keeps 25% headroom.
    /// </summary>
    private static double RotationAmplitudeDegrees(int canvasWidth, int canvasHeight, int surfaceWidth, int surfaceHeight, double desired)
    {
        double halfWidth = canvasWidth * 0.5, halfHeight = canvasHeight * 0.5;
        double radius = Math.Sqrt(halfWidth * halfWidth + halfHeight * halfHeight);
        if (radius <= 0) return 0;
        double limit = Math.Min(
            ProjectionLimit(surfaceWidth * 0.5, radius, Math.Atan2(halfHeight, halfWidth)),
            ProjectionLimit(surfaceHeight * 0.5, radius, Math.Atan2(halfWidth, halfHeight)));
        return Math.Max(0, Math.Min(desired, limit * 180.0 / Math.PI * 0.75));
    }

    /// <summary>The largest θ with <c>radius * cos(θ - phi) &lt;= halfExtent</c>, capped at infinity.</summary>
    private static double ProjectionLimit(double halfExtent, double radius, double phi)
    {
        double ratio = halfExtent / radius;
        return ratio >= 1 ? double.PositiveInfinity : Math.Max(0, phi - Math.Acos(ratio));
    }

    /// <summary>Deterministic xorshift noise in [0, 1) — the only randomness the surfaces may use.</summary>
    private static double Noise(ref uint state)
    {
        state ^= state << 13;
        state ^= state >> 17;
        state ^= state << 5;
        return (state & 0xFFFFFF) / 16777216.0;
    }

    /// <summary>Deterministic per-cell noise in [0, 1) for a lattice coordinate.</summary>
    private static double CellNoise(int x, int y)
    {
        uint hash = unchecked((uint)(x * 374761393 + y * 668265263));
        hash = unchecked((hash ^ (hash >> 13)) * 1274126177u);
        return ((hash ^ (hash >> 16)) & 0xFFFFFF) / 16777216.0;
    }

    // --- Procedural surfaces (premultiplied RGBA8) ---

    /// <summary>
    /// Radial concentration lines: each ray owns one angular cell and is jittered inside it, so a
    /// per-pixel lookup is a single modulo instead of a search over every ray. The ray width grows
    /// with the radius, which is what gives the burst its perspective needles, and a per-ray start
    /// radius keeps the inner clear zone ragged rather than a perfect circle.
    /// </summary>
    private static Surface RadialSpeedLineSurface(
        int surfaceWidth,
        int surfaceHeight,
        int canvasWidth,
        int canvasHeight,
        double centerXFrac,
        double centerYFrac,
        int lineCount,
        double innerClearRadiusFrac,
        AdjustmentColor ink)
    {
        var surface = new Surface(surfaceWidth, surfaceHeight);
        double marginX = (surface.Width - canvasWidth) * 0.5, marginY = (surface.Height - canvasHeight) * 0.5;
        double centerX = marginX + canvasWidth * centerXFrac, centerY = marginY + canvasHeight * centerYFrac;
        double innerRadius = innerClearRadiusFrac * Math.Min(canvasWidth, canvasHeight);

        var rayCenter = new double[lineCount];
        var rayWidth = new double[lineCount];
        var rayStart = new double[lineCount];
        var rayAlpha = new double[lineCount];
        uint state = RadialSeed;
        for (int index = 0; index < lineCount; index++)
        {
            rayCenter[index] = 0.28 + 0.44 * Noise(ref state);
            rayWidth[index] = 0.10 + 0.22 * Noise(ref state);
            rayStart[index] = innerRadius * (1.0 + 0.7 * Noise(ref state));
            rayAlpha[index] = 0.55 + 0.45 * Noise(ref state);
        }

        double spacing = Math.Tau / lineCount;
        byte[] pixels = surface.Pixels;
        for (int y = 0; y < surface.Height; y++)
        {
            int row = y * surface.Stride;
            double dy = y - centerY;
            for (int x = 0; x < surface.Width; x++)
            {
                double dx = x - centerX;
                double radius = Math.Sqrt(dx * dx + dy * dy);
                if (radius < innerRadius - 1) continue;

                double angle = Math.Atan2(dy, dx);
                if (angle < 0) angle += Math.Tau;
                double sector = angle / spacing;
                int cell = (int)Math.Floor(sector);
                int index = cell % lineCount;
                if (index < 0) index += lineCount;

                double start = rayStart[index];
                if (radius < start - 1) continue;

                double distance = radius * Math.Abs(sector - cell - rayCenter[index]) * spacing;
                double halfWidth = Math.Max(0.65, rayWidth[index] * spacing * radius * 0.5);
                double coverage = Math.Clamp(halfWidth + 0.5 - distance, 0, 1);
                if (coverage <= 0) continue;
                coverage *= Math.Clamp(radius - start + 0.5, 0, 1) * rayAlpha[index];
                if (coverage <= 0.002) continue;

                int at = row + x * 4;
                pixels[at] = (byte)Math.Round(255 * ink.Red * coverage);
                pixels[at + 1] = (byte)Math.Round(255 * ink.Green * coverage);
                pixels[at + 2] = (byte)Math.Round(255 * ink.Blue * coverage);
                pixels[at + 3] = (byte)Math.Round(255 * coverage);
            }
        }
        return surface;
    }

    /// <summary>
    /// Action streaks: the surface is split into bands perpendicular to the travel direction, and each
    /// band either carries a streak — random thickness, start and length, anti-aliased on both axes —
    /// or stays empty. That ambiguity is what stops the field from reading as a barcode.
    /// </summary>
    private static Surface DirectionalActionLineSurface(
        int surfaceWidth,
        int surfaceHeight,
        int density,
        double radians,
        AdjustmentColor ink)
    {
        var surface = new Surface(surfaceWidth, surfaceHeight);
        double cos = Math.Cos(radians), sin = Math.Sin(radians);

        // The rectangle's span along and across the travel direction, from its four corners.
        double alongMin = Math.Min(0, surface.Width * cos) + Math.Min(0, surface.Height * sin);
        double alongMax = Math.Max(0, surface.Width * cos) + Math.Max(0, surface.Height * sin);
        double acrossMin = Math.Min(0, -surface.Width * sin) + Math.Min(0, surface.Height * cos);
        double acrossMax = Math.Max(0, -surface.Width * sin) + Math.Max(0, surface.Height * cos);
        double band = Math.Max(0.25, (acrossMax - acrossMin) / density);
        int bandCount = Math.Max(1, (int)Math.Ceiling((acrossMax - acrossMin) / band));

        var present = new bool[bandCount];
        var center = new double[bandCount];
        var half = new double[bandCount];
        var start = new double[bandCount];
        var end = new double[bandCount];
        var alpha = new double[bandCount];
        uint state = DirectionalSeed;
        for (int index = 0; index < bandCount; index++)
        {
            present[index] = Noise(ref state) < StreakPresent;
            double thickness = 0.12 + 0.42 * Noise(ref state);
            half[index] = Math.Clamp(thickness * band * 0.5, Math.Min(0.5, band * 0.25), band * 0.5);
            center[index] = half[index] + Noise(ref state) * Math.Max(0, band - 2 * half[index]);
            double length = (alongMax - alongMin) * (0.28 + 0.72 * Noise(ref state));
            start[index] = alongMin + Noise(ref state) * Math.Max(0, (alongMax - alongMin) - length);
            end[index] = start[index] + length;
            alpha[index] = 0.45 + 0.5 * Noise(ref state);
        }

        byte[] pixels = surface.Pixels;
        for (int y = 0; y < surface.Height; y++)
        {
            int row = y * surface.Stride;
            double alongRow = y * sin, acrossRow = y * cos;
            for (int x = 0; x < surface.Width; x++)
            {
                double across = acrossRow - x * sin;
                int bandIndex = (int)Math.Floor((across - acrossMin) / band);
                if (bandIndex < 0 || bandIndex >= bandCount || !present[bandIndex]) continue;

                double within = across - acrossMin - bandIndex * band;
                double coverage = Math.Clamp(half[bandIndex] + 0.5 - Math.Abs(within - center[bandIndex]), 0, 1);
                if (coverage <= 0) continue;

                double along = alongRow + x * cos;
                coverage *= Math.Clamp(Math.Min(along - start[bandIndex], end[bandIndex] - along) + 0.5, 0, 1);
                coverage *= alpha[bandIndex];
                if (coverage <= 0.002) continue;

                int at = row + x * 4;
                pixels[at] = (byte)Math.Round(255 * ink.Red * coverage);
                pixels[at + 1] = (byte)Math.Round(255 * ink.Green * coverage);
                pixels[at + 2] = (byte)Math.Round(255 * ink.Blue * coverage);
                pixels[at + 3] = (byte)Math.Round(255 * coverage);
            }
        }
        return surface;
    }

    /// <summary>
    /// Halftone screen: a lattice rotated to the classic 15-degree screen angle, each cell holding a
    /// round dot. The dot radius swells toward the frame corners, which is the vintage vignette that
    /// makes the texture read as a printed comic page rather than a uniform dot pattern.
    /// </summary>
    private static Surface HalftoneDotSurface(int width, int height, int spacing)
    {
        var surface = new Surface(width, height);
        const double screenAngle = 15.0 * Math.PI / 180.0;
        double cos = Math.Cos(screenAngle), sin = Math.Sin(screenAngle);
        double baseRadius = spacing * 0.30;
        double centerX = width * 0.5, centerY = height * 0.5;
        double cornerDistance = Math.Max(1.0, Math.Sqrt(centerX * centerX + centerY * centerY));
        var ink = new AdjustmentColor(0.06, 0.06, 0.09);

        byte[] pixels = surface.Pixels;
        for (int y = 0; y < height; y++)
        {
            int row = y * surface.Stride;
            double acrossRow = y * cos, alongRow = y * sin;
            double edgeRow = (y - centerY) / cornerDistance;
            for (int x = 0; x < width; x++)
            {
                double u = alongRow + x * cos;
                double v = acrossRow - x * sin;
                int cellX = (int)Math.Floor(u / spacing);
                int cellY = (int)Math.Floor(v / spacing);
                double dotX = (cellX + 0.5) * spacing, dotY = (cellY + 0.5) * spacing;
                double dx = u - dotX, dy = v - dotY;
                double distance = Math.Sqrt(dx * dx + dy * dy);

                double edgeX = (x - centerX) / cornerDistance;
                double edge = Math.Min(1.0, Math.Sqrt(edgeX * edgeX + edgeRow * edgeRow));
                double radius = baseRadius * (0.55 + 0.75 * Math.Pow(edge, 1.4)) * (0.86 + 0.28 * CellNoise(cellX, cellY));
                double coverage = Math.Clamp(radius - distance + 0.5, 0, 1);
                if (coverage <= 0.002) continue;

                int at = row + x * 4;
                pixels[at] = (byte)Math.Round(255 * ink.Red * coverage);
                pixels[at + 1] = (byte)Math.Round(255 * ink.Green * coverage);
                pixels[at + 2] = (byte)Math.Round(255 * ink.Blue * coverage);
                pixels[at + 3] = (byte)Math.Round(255 * coverage);
            }
        }
        return surface;
    }

    /// <summary>
    /// Panel grid: an axis-aligned ink frame plus the layout's internal gutters, each defined by a line
    /// through a point and a normal so one slanted distance test draws it. The frame stays square to the
    /// canvas on purpose: a rotated frame would slide off the corners and uncover them.
    /// </summary>
    private static Surface ComicPanelGridSurface(int width, int height, string layout, int gutterPx, double slantDeg)
    {
        var surface = new Surface(width, height);
        var ink = new AdjustmentColor(0.04, 0.04, 0.06);
        double slant = slantDeg * Math.PI / 180.0;
        double cos = Math.Cos(slant), sin = Math.Sin(slant);

        var normalX = new List<double>(3);
        var normalY = new List<double>(3);
        var offset = new List<double>(3);
        void AddDivider(double pointX, double pointY, double nx, double ny)
        {
            normalX.Add(nx);
            normalY.Add(ny);
            offset.Add(pointX * nx + pointY * ny);
        }

        switch (layout)
        {
            case "3-strip":
                AddDivider(width * 0.5, height / 3.0, -sin, cos);
                AddDivider(width * 0.5, height * 2 / 3.0, -sin, cos);
                break;
            case "diagonal-split":
            {
                double length = Math.Max(1.0, Math.Sqrt((double)width * width + (double)height * height));
                double nx = -height / length, ny = width / length;
                AddDivider(width * 0.5, height * 0.5, nx * cos - ny * sin, nx * sin + ny * cos);
                break;
            }
            default:
                AddDivider(width * 0.5, height * 0.5, cos, sin);
                AddDivider(width * 0.5, height * 0.5, -sin, cos);
                break;
        }

        int dividers = normalX.Count;
        double half = gutterPx * 0.5;
        byte[] pixels = surface.Pixels;
        for (int y = 0; y < height; y++)
        {
            int row = y * surface.Stride;
            double frameRow = Math.Min(y, height - 1 - y);
            for (int x = 0; x < width; x++)
            {
                double coverage = Math.Clamp(gutterPx - Math.Min(frameRow, Math.Min(x, width - 1 - x)), 0, 1);
                for (int divider = 0; divider < dividers && coverage < 1; divider++)
                {
                    double distance = Math.Abs(x * normalX[divider] + y * normalY[divider] - offset[divider]);
                    if (distance < half + 1)
                        coverage = Math.Max(coverage, Math.Clamp(half + 0.5 - distance, 0, 1));
                }
                if (coverage <= 0.002) continue;

                int at = row + x * 4;
                pixels[at] = (byte)Math.Round(255 * ink.Red * coverage);
                pixels[at + 1] = (byte)Math.Round(255 * ink.Green * coverage);
                pixels[at + 2] = (byte)Math.Round(255 * ink.Blue * coverage);
                pixels[at + 3] = (byte)Math.Round(255 * coverage);
            }
        }
        return surface;
    }
}
