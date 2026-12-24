namespace Compositor.Core;

/// <summary>
/// Four AE Shape Layer grade procedural motion graphics — the flexible overlay primitives an
/// editor reaches for once a cut is locked, each authored as a real animated layer instead of
/// baked frames:
/// <list type="number">
///   <item><see cref="ApplyShockwaveRing"/> — a hot ring that bursts out of a point on an
///   EaseOutExpo curve, most of its travel spent in the first frames, and dissolves.</item>
///   <item><see cref="ApplyTargetReticle"/> — a tactical lock-on crosshair (outer ring, inner
///   ring, crosshair arms and heavy outer ticks) that winds in on an easing rotation while it
///   tightens to its final size.</item>
///   <item><see cref="ApplyAnimatedProgressBar"/> — a bottom cinema progress capsule whose left
///   edge stays pinned while the leading tip advances linearly with the timeline.</item>
///   <item><see cref="ApplyStarBurstPop"/> — a multi-point star that pops open with an overshoot,
///   settles, and fades on the last frames.</item>
/// </list>
/// <para>
/// Every preset is one undoable automation step build through
/// <see cref="EditorDocument.PrepareAutomation"/>: the layer, its pixels, the timeline and all of
/// its keyframes publish together, so a single Undo takes the graphic away again. Each layer is
/// clipped strictly to <c>[startFrame, endFrame)</c> — its clip is set with
/// <see cref="EditorDocument.SetAnimationClip"/> and every key lands inside that window — so no
/// frame before or after the window can change, and the same arguments always rasterize the same
/// pixels.
/// </para>
/// <para>
/// Arguments are handled without exceptions: a range that is inverted, shorter than
/// <see cref="MinClipFrames"/> frames, or past <see cref="ProjectTimeline.MaxFrames"/>, a
/// non-finite center, a canvas that cannot hold the generated surface inside
/// <see cref="Limits.MaxSurfacePixels"/>, or a document already at the layer ceiling is refused
/// with <see langword="null"/> and leaves the document untouched. Numeric sizing parameters that
/// are NaN or infinite fall back to their documented defaults, and every other one is clamped
/// into its advertised range.
/// </para>
/// </summary>
public static class MotionShapeLibrary
{
    /// <summary>Frames per second used while a document has no timeline yet.</summary>
    private const int DefaultFramesPerSecond = 30;

    /// <summary>Timeline length used while a document has no timeline yet.</summary>
    private const int DefaultTimelineFrames = 180;

    /// <summary>Layer name prefix shared by every generated graphic.</summary>
    private const string NamePrefix = "MotionShape_";

    /// <summary>Shortest clip any preset draws: a single frame has no motion to show.</summary>
    public const int MinClipFrames = 2;

    /// <summary>Longest single-graphic clip the MCP tool advertises, in frames.</summary>
    public const int MaxDurationFrames = 600;

    /// <summary>Default length of a shockwave, in frames.</summary>
    public const int DefaultShockwaveDurationFrames = 14;

    /// <summary>Default outer radius of a shockwave, as a fraction of the shorter canvas side.</summary>
    public const double DefaultShockwaveMaxRadiusFrac = 0.65;

    /// <summary>Default shockwave stroke width, in pixels at the ring's full size.</summary>
    public const int DefaultShockwaveStrokePixels = 12;

    /// <summary>Widest shockwave stroke the library will draw, in pixels.</summary>
    public const int MaxShockwaveStrokePixels = 200;

    /// <summary>Smallest shockwave outer radius, as a fraction of the shorter canvas side.</summary>
    public const double MinShockwaveRadiusFrac = 0.05;

    /// <summary>Largest shockwave outer radius, as a fraction of the shorter canvas side.</summary>
    public const double MaxShockwaveRadiusFrac = 1.20;

    /// <summary>Default reticle radius, as a fraction of the shorter canvas side.</summary>
    public const double DefaultReticleRadiusFrac = 0.16;

    /// <summary>Smallest reticle radius, as a fraction of the shorter canvas side.</summary>
    public const double MinReticleRadiusFrac = 0.02;

    /// <summary>Largest reticle radius, as a fraction of the shorter canvas side.</summary>
    public const double MaxReticleRadiusFrac = 0.48;

    /// <summary>Default vertical center of the progress bar, as a fraction of the canvas height.</summary>
    public const double DefaultProgressBarYFrac = 0.94;

    /// <summary>Default progress bar height, in pixels.</summary>
    public const int DefaultProgressBarHeightPixels = 8;

    /// <summary>Tallest progress bar the library will draw, in pixels.</summary>
    public const int MaxProgressBarHeightPixels = 120;

    /// <summary>Default length of a star burst, in frames.</summary>
    public const int DefaultStarBurstDurationFrames = 12;

    /// <summary>Default number of star points.</summary>
    public const int DefaultStarBurstPoints = 8;

    /// <summary>Fewest points a star burst may have: two points would be a line.</summary>
    public const int MinStarBurstPoints = 3;

    /// <summary>Most points a star burst may have before the silhouette turns into a saw blade.</summary>
    public const int MaxStarBurstPoints = 32;

    /// <summary>How far the shockwave has opened on its first frame, as a fraction of its full size.</summary>
    private const double ShockwaveStartScale = 0.04;

    /// <summary>Angle a reticle unwinds from, in degrees.</summary>
    private const double ReticleStartRotationDeg = 46;

    /// <summary>How much larger than its locked size a reticle starts.</summary>
    private const double ReticleStartScale = 1.28;

    /// <summary>How far past the ring the heavy outer ticks reach, as a multiple of the requested radius.</summary>
    private const double ReticleOuterExtent = 1.28;

    /// <summary>How far a star has grown on its first frame, as a fraction of its full size.</summary>
    private const double StarStartScale = 0.20;

    /// <summary>Peak scale of the star's overshoot.</summary>
    private const double StarOvershootScale = 1.16;

    /// <summary>How much of the star's clip the pop takes, as a fraction of the span.</summary>
    private const double StarPopShare = 0.36;

    /// <summary>How much of the star's clip is spent settling out of the overshoot.</summary>
    private const double StarSettleShare = 0.30;

    /// <summary>In-plane wind the star unwinds from, in degrees.</summary>
    private const double StarWindDeg = 16;

    /// <summary>How much of a clip the fade-in takes, as a fraction of its span.</summary>
    private const double FadeInShare = 0.18;

    /// <summary>Frames a burst spends fading out at the end of its clip.</summary>
    private const double StarFadeFrames = 1.6;

    /// <summary>
    /// A shockwave ring that bursts out of <paramref name="centerXFrac"/>/<paramref name="centerYFrac"/>:
    /// the ring opens on an EaseOutExpo curve — 90% of its travel inside the first three of fourteen
    /// frames — while it fades from a white-hot spark at its origin to nothing on the last frame.
    /// </summary>
    /// <param name="doc">Document to edit; the ring, its pixels and its keys land on one undo step.</param>
    /// <param name="centerXFrac">Origin X as a fraction of the canvas width, clamped into 0–1.</param>
    /// <param name="centerYFrac">Origin Y as a fraction of the canvas height, clamped into 0–1.</param>
    /// <param name="startFrame">First visible frame; must be 0 or later.</param>
    /// <param name="durationFrames">Clip length in frames. The clip is
    /// <c>[startFrame, startFrame + durationFrames)</c>, so this must be at least
    /// <see cref="MinClipFrames"/> and the window must stay inside
    /// <see cref="ProjectTimeline.MaxFrames"/>, or the call is refused.</param>
    /// <param name="maxRadiusFrac">Outer radius at full size as a fraction of the shorter canvas
    /// side, clamped to <see cref="MinShockwaveRadiusFrac"/>–<see cref="MaxShockwaveRadiusFrac"/>;
    /// a NaN or infinite value falls back to <see cref="DefaultShockwaveMaxRadiusFrac"/>.</param>
    /// <param name="strokePx">Ring stroke in pixels at full size, clamped to
    /// 1–<see cref="MaxShockwaveStrokePixels"/>.</param>
    /// <param name="color">Accent color; when omitted a cold electric blue is used. Each channel is
    /// clamped into 0–1, and a non-finite channel falls back to the matching default.</param>
    /// <returns>The created ring layer, or <see langword="null"/> when the window, a non-finite
    /// center, the canvas or the document pixel budget rejects the preset.</returns>
    public static ProjectLayerRecord? ApplyShockwaveRing(
        EditorDocument doc,
        double centerXFrac,
        double centerYFrac,
        int startFrame,
        int durationFrames = DefaultShockwaveDurationFrames,
        double maxRadiusFrac = DefaultShockwaveMaxRadiusFrac,
        int strokePx = DefaultShockwaveStrokePixels,
        AdjustmentColor? color = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!double.IsFinite(centerXFrac) || !double.IsFinite(centerYFrac)) return null;
        long stop = (long)startFrame + durationFrames;
        if (durationFrames < MinClipFrames || !ValidClip(startFrame, stop)) return null;
        int endFrame = (int)stop;

        int width = CanvasWidth(doc), height = CanvasHeight(doc);
        int stroke = Math.Clamp(strokePx, 1, MaxShockwaveStrokePixels);
        double fraction = ClampFinite(maxRadiusFrac, MinShockwaveRadiusFrac, MaxShockwaveRadiusFrac,
            DefaultShockwaveMaxRadiusFrac);
        // A stroke wider than the requested radius would fold through the center, so the radius
        // keeps room for at least a three-pixel hole whatever the caller asked for.
        double outer = Math.Max(fraction * Math.Min(width, height), stroke / 2.0 + 3);
        double centerline = outer - stroke / 2.0;
        double halo = Math.Max(stroke * 1.8, 8);
        int box = (int)Math.Ceiling(2 * (outer + halo));
        if (!CanAllocate(doc, box, box)) return null;

        var surface = ShockwaveRingSurface(box, centerline, stroke, ClampedColor(color, 0.14, 0.66, 1.0));
        var placement = Centered(width, height, box, box, centerXFrac, centerYFrac);
        ProjectLayerRecord? created = null;
        bool ok = true;
        var edit = doc.PrepareAutomation(draft =>
        {
            ok &= StartTimeline(draft, endFrame);
            draft.Snapshot.Manifest.ActiveLayerId = null;
            created = draft.ImportImage(surface, NamePrefix + "ShockwaveRing");
            created.Transform = placement;
            ok &= draft.SetAnimationClip(created.Id, startFrame, endFrame);

            int span = endFrame - startFrame;
            for (int frame = startFrame; frame < endFrame; frame++)
            {
                double u = Progress(frame, startFrame, span);
                double scale = ShockwaveStartScale + (1 - ShockwaveStartScale) * EaseOutExpo(u);
                ok &= draft.SetAnimationKeys(created.Id, frame, new Dictionary<AnimationProperty, double>
                {
                    [AnimationProperty.ScaleX] = scale,
                    [AnimationProperty.ScaleY] = scale,
                    [AnimationProperty.Opacity] = Math.Pow(1 - u, 1.15),
                }, "linear");
            }
        }, "MotionShapeShockwaveRing");
        return ok && edit.Commit() ? created : null;
    }

    /// <summary>
    /// A tactical lock-on reticle: an outer ring, a concentric inner ring, four crosshair arms and
    /// four heavy outer ticks. It winds in from <see cref="ReticleStartRotationDeg"/> degrees while it
    /// tightens from <see cref="ReticleStartScale"/> down to its locked size, and is fully opaque
    /// after the first couple of frames.
    /// </summary>
    /// <param name="doc">Document to edit; the reticle lands on one undo step.</param>
    /// <param name="centerXFrac">Lock point X as a fraction of the canvas width, clamped into 0–1.</param>
    /// <param name="centerYFrac">Lock point Y as a fraction of the canvas height, clamped into 0–1.</param>
    /// <param name="startFrame">First visible frame; must be 0 or later.</param>
    /// <param name="endFrame">Frame the clip ends before, giving <c>[startFrame, endFrame)</c>; the
    /// span must be at least <see cref="MinClipFrames"/> frames and inside
    /// <see cref="ProjectTimeline.MaxFrames"/>.</param>
    /// <param name="radiusFrac">Locked outer radius as a fraction of the shorter canvas side, clamped
    /// to <see cref="MinReticleRadiusFrac"/>–<see cref="MaxReticleRadiusFrac"/>; a NaN or infinite
    /// value falls back to <see cref="DefaultReticleRadiusFrac"/>.</param>
    /// <param name="color">Accent color; when omitted a signal green is used, with each channel
    /// clamped into 0–1 and non-finite channels falling back to the defaults.</param>
    /// <returns>The created reticle layer, or <see langword="null"/> when the window, a non-finite
    /// center, the canvas or the document pixel budget rejects the preset.</returns>
    public static ProjectLayerRecord? ApplyTargetReticle(
        EditorDocument doc,
        double centerXFrac,
        double centerYFrac,
        int startFrame,
        int endFrame,
        double radiusFrac = DefaultReticleRadiusFrac,
        AdjustmentColor? color = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!double.IsFinite(centerXFrac) || !double.IsFinite(centerYFrac)) return null;
        if (!ValidClip(startFrame, endFrame)) return null;

        int width = CanvasWidth(doc), height = CanvasHeight(doc);
        double fraction = ClampFinite(radiusFrac, MinReticleRadiusFrac, MaxReticleRadiusFrac, DefaultReticleRadiusFrac);
        // A reticle smaller than this would rasterize into a handful of stray pixels on a thumbnail canvas.
        double radius = Math.Max(fraction * Math.Min(width, height), 8);
        int box = (int)Math.Ceiling(2 * (radius * ReticleOuterExtent + 2));
        if (!CanAllocate(doc, box, box)) return null;

        var surface = TargetReticleSurface(box, radius, ClampedColor(color, 0.18, 0.94, 0.44));
        var placement = Centered(width, height, box, box, centerXFrac, centerYFrac);
        ProjectLayerRecord? created = null;
        bool ok = true;
        var edit = doc.PrepareAutomation(draft =>
        {
            ok &= StartTimeline(draft, endFrame);
            draft.Snapshot.Manifest.ActiveLayerId = null;
            created = draft.ImportImage(surface, NamePrefix + "TargetReticle");
            created.Transform = placement;
            ok &= draft.SetAnimationClip(created.Id, startFrame, endFrame);

            int span = endFrame - startFrame;
            for (int frame = startFrame; frame < endFrame; frame++)
            {
                double u = Progress(frame, startFrame, span);
                double tighten = EaseOutCubic(u);
                ok &= draft.SetAnimationKeys(created.Id, frame, new Dictionary<AnimationProperty, double>
                {
                    [AnimationProperty.Rotation] = ReticleStartRotationDeg * (1 - tighten),
                    [AnimationProperty.ScaleX] = ReticleStartScale - (ReticleStartScale - 1) * tighten,
                    [AnimationProperty.ScaleY] = ReticleStartScale - (ReticleStartScale - 1) * tighten,
                    [AnimationProperty.Opacity] = FadeIn(frame, startFrame, span),
                }, "linear");
            }
        }, "MotionShapeTargetReticle");
        return ok && edit.Commit() ? created : null;
    }

    /// <summary>
    /// A bottom-of-frame progress capsule that advances linearly with the timeline: the leading tip
    /// sweeps from the left edge to the right edge over <c>[startFrame, endFrame)</c> while the left
    /// edge stays pinned, so the bar reads as a playhead rather than as a growing object.
    /// </summary>
    /// <param name="doc">Document to edit; the bar lands on one undo step.</param>
    /// <param name="startFrame">First visible frame, where the bar is the thinnest tip that still
    /// renders (about a pixel and a half of capsule) at the left edge; must be 0 or later.</param>
    /// <param name="endFrame">Frame the clip ends before, giving <c>[startFrame, endFrame)</c>; the
    /// span must be at least <see cref="MinClipFrames"/> frames and inside
    /// <see cref="ProjectTimeline.MaxFrames"/>.</param>
    /// <param name="yFrac">Vertical center as a fraction of the canvas height, clamped into
    /// 0.02–0.98; a NaN or infinite value falls back to
    /// <see cref="DefaultProgressBarYFrac"/>.</param>
    /// <param name="heightPx">Bar height in pixels, clamped to
    /// 2–<see cref="MaxProgressBarHeightPixels"/>.</param>
    /// <param name="color">Accent color; when omitted a warm crimson is used, with each channel
    /// clamped into 0–1 and non-finite channels falling back to the defaults.</param>
    /// <returns>The created bar layer, or <see langword="null"/> when the window, the canvas or the
    /// document pixel budget rejects the preset.</returns>
    public static ProjectLayerRecord? ApplyAnimatedProgressBar(
        EditorDocument doc,
        int startFrame,
        int endFrame,
        double yFrac = DefaultProgressBarYFrac,
        int heightPx = DefaultProgressBarHeightPixels,
        AdjustmentColor? color = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!ValidClip(startFrame, endFrame)) return null;

        int width = CanvasWidth(doc), height = CanvasHeight(doc);
        int barHeight = Math.Clamp(heightPx, 2, MaxProgressBarHeightPixels);
        if (!CanAllocate(doc, width, barHeight)) return null;

        double centerY = ClampFinite(yFrac, 0.02, 0.98, DefaultProgressBarYFrac) * height;
        var surface = ProgressBarSurface(width, barHeight, ClampedColor(color, 0.94, 0.16, 0.24));
        ProjectLayerRecord? created = null;
        bool ok = true;
        var edit = doc.PrepareAutomation(draft =>
        {
            ok &= StartTimeline(draft, endFrame);
            draft.Snapshot.Manifest.ActiveLayerId = null;
            created = draft.ImportImage(surface, NamePrefix + "ProgressBar");
            // The capsule spans the full canvas width, so pinning the left edge is a matter of
            // moving its center by half of the scaled width on every frame.
            created.Transform = new LayerTransform
            {
                Origin = new PointD(0, centerY - barHeight / 2.0),
                Size = new SizeD(width, barHeight),
            };
            ok &= draft.SetAnimationClip(created.Id, startFrame, endFrame);

            int span = endFrame - startFrame;
            // A capsule thinner than a pixel and a half has no sample center of its own and would be
            // dropped by the resampler, so the tallest tip that still shows is where the bar begins.
            double thinnest = Math.Clamp(1.5 / width, 0.001, 1);
            for (int frame = startFrame; frame < endFrame; frame++)
            {
                double growth = Math.Clamp(Progress(frame, startFrame, span), thinnest, 1);
                ok &= draft.SetAnimationKeys(created.Id, frame, new Dictionary<AnimationProperty, double>
                {
                    [AnimationProperty.PositionX] = width * growth / 2,
                    [AnimationProperty.ScaleX] = growth,
                }, "linear");
            }
        }, "MotionShapeAnimatedProgressBar");
        return ok && edit.Commit() ? created : null;
    }

    /// <summary>
    /// A multi-point star that bursts open: it pops from <see cref="StarStartScale"/> past
    /// <see cref="StarOvershootScale"/> inside the first third of its clip, settles back to its
    /// authored size, unwinds <see cref="StarWindDeg"/> degrees of wind, and fades over its last
    /// frames — the classic starburst reveal mask.
    /// </summary>
    /// <param name="doc">Document to edit; the star lands on one undo step.</param>
    /// <param name="centerXFrac">Burst center X as a fraction of the canvas width, clamped into 0–1.</param>
    /// <param name="centerYFrac">Burst center Y as a fraction of the canvas height, clamped into 0–1.</param>
    /// <param name="startFrame">First visible frame; must be 0 or later.</param>
    /// <param name="durationFrames">Clip length in frames. The clip is
    /// <c>[startFrame, startFrame + durationFrames)</c>, so this must be at least
    /// <see cref="MinClipFrames"/> and the window must stay inside
    /// <see cref="ProjectTimeline.MaxFrames"/>, or the call is refused.</param>
    /// <param name="points">Number of star points, clamped to
    /// <see cref="MinStarBurstPoints"/>–<see cref="MaxStarBurstPoints"/>.</param>
    /// <param name="color">Accent color; when omitted a hot amber is used, with each channel clamped
    /// into 0–1 and non-finite channels falling back to the defaults.</param>
    /// <returns>The created star layer, or <see langword="null"/> when the window, a non-finite
    /// center, the canvas or the document pixel budget rejects the preset.</returns>
    public static ProjectLayerRecord? ApplyStarBurstPop(
        EditorDocument doc,
        double centerXFrac,
        double centerYFrac,
        int startFrame,
        int durationFrames = DefaultStarBurstDurationFrames,
        int points = DefaultStarBurstPoints,
        AdjustmentColor? color = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!double.IsFinite(centerXFrac) || !double.IsFinite(centerYFrac)) return null;
        long stop = (long)startFrame + durationFrames;
        if (durationFrames < MinClipFrames || !ValidClip(startFrame, stop)) return null;
        int endFrame = (int)stop;

        int width = CanvasWidth(doc), height = CanvasHeight(doc);
        int starPoints = Math.Clamp(points, MinStarBurstPoints, MaxStarBurstPoints);
        int box = Math.Clamp((int)Math.Round(Math.Min(width, height) * 0.55), 24, Limits.MaxSide);
        if (!CanAllocate(doc, box, box)) return null;

        var surface = StarBurstSurface(box, starPoints, ClampedColor(color, 1.0, 0.78, 0.16));
        var placement = Centered(width, height, box, box, centerXFrac, centerYFrac);
        bool fades = endFrame - startFrame > 3;
        ProjectLayerRecord? created = null;
        bool ok = true;
        var edit = doc.PrepareAutomation(draft =>
        {
            ok &= StartTimeline(draft, endFrame);
            draft.Snapshot.Manifest.ActiveLayerId = null;
            created = draft.ImportImage(surface, NamePrefix + "StarBurst");
            created.Transform = placement;
            ok &= draft.SetAnimationClip(created.Id, startFrame, endFrame);

            int span = endFrame - startFrame;
            for (int frame = startFrame; frame < endFrame; frame++)
            {
                double u = Progress(frame, startFrame, span);
                double scale = u <= StarPopShare
                    ? StarStartScale + (StarOvershootScale - StarStartScale) * EaseOutExpo(u / StarPopShare)
                    : StarOvershootScale - (StarOvershootScale - 1) * EaseOutCubic((u - StarPopShare) / StarSettleShare);
                double opacity = FadeIn(frame, startFrame, span) * (fades ? FadeOut(frame, endFrame, StarFadeFrames) : 1);
                ok &= draft.SetAnimationKeys(created.Id, frame, new Dictionary<AnimationProperty, double>
                {
                    [AnimationProperty.ScaleX] = scale,
                    [AnimationProperty.ScaleY] = scale,
                    [AnimationProperty.Rotation] = -StarWindDeg * (1 - EaseOutCubic(u)),
                    [AnimationProperty.Opacity] = Math.Clamp(opacity, 0, 1),
                }, "linear");
            }
        }, "MotionShapeStarBurstPop");
        return ok && edit.Commit() ? created : null;
    }

    // --- Argument, timeline and budget guards ---

    /// <summary>Canvas width, never below the one pixel a transform needs.</summary>
    private static int CanvasWidth(EditorDocument doc) => Math.Max(1, doc.Snapshot.Manifest.Width);

    /// <summary>Canvas height, never below the one pixel a transform needs.</summary>
    private static int CanvasHeight(EditorDocument doc) => Math.Max(1, doc.Snapshot.Manifest.Height);

    /// <summary>
    /// True when <c>[startFrame, endFrame)</c> is a legal clip: a non-negative start, at least
    /// <see cref="MinClipFrames"/> frames, and an end inside the project's frame ceiling.
    /// </summary>
    private static bool ValidClip(int startFrame, long endFrame) =>
        startFrame >= 0 && endFrame <= ProjectTimeline.MaxFrames && endFrame >= startFrame + (long)MinClipFrames;

    /// <summary>Clamps a caller-supplied number, falling back when it is NaN or infinite.</summary>
    private static double ClampFinite(double value, double min, double max, double fallback) =>
        double.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;

    /// <summary>A color with every channel clamped into 0–1, defaulting per channel when non-finite.</summary>
    private static AdjustmentColor ClampedColor(AdjustmentColor? color, double red, double green, double blue) => color is null
        ? new AdjustmentColor(red, green, blue)
        : new AdjustmentColor(Channel(color.Red, red), Channel(color.Green, green), Channel(color.Blue, blue));

    private static double Channel(double value, double fallback) => double.IsFinite(value) ? Math.Clamp(value, 0, 1) : fallback;

    /// <summary>Pixels the snapshot already holds, counted the way the automation draft counts them.</summary>
    private static long Pixels(ProjectSnapshot snapshot)
    {
        long used = 0;
        foreach (var image in snapshot.Images.Values) used += image.PixelCount;
        foreach (var mask in snapshot.Masks.Values) used += (long)mask.Width * mask.Height;
        return used;
    }

    /// <summary>
    /// True when one generated surface of this size can be allocated and still leaves the document
    /// under its pixel budget and layer ceiling. Checking first is the only way to keep the
    /// "refused means untouched" promise: <see cref="Surface"/> and the automation draft would
    /// otherwise throw after the work was already done.
    /// </summary>
    private static bool CanAllocate(EditorDocument doc, int width, int height)
    {
        if (width < 1 || height < 1 || width > Limits.MaxSide || height > Limits.MaxSide) return false;
        if (doc.Snapshot.Manifest.Layers.Count >= Limits.MaxLayers) return false;
        long pixels = (long)width * height;
        return pixels <= Limits.MaxSurfacePixels && pixels <= Limits.DocumentPixelBudget - Pixels(doc.Snapshot);
    }

    /// <summary>Grows the timeline far enough to hold <paramref name="endFrame"/> and returns whether the
    /// settings were written.</summary>
    private static bool StartTimeline(EditorDocument draft, int endFrame) => draft.SetAnimationSettings(
        Math.Max(draft.Snapshot.Manifest.Timeline?.DurationFrames ?? DefaultTimelineFrames, endFrame),
        draft.Snapshot.Manifest.Timeline?.FramesPerSecond ?? DefaultFramesPerSecond,
        draft.Snapshot.Manifest.Timeline?.Loop ?? true);

    /// <summary>Where a layer of <paramref name="boxWidth"/> by <paramref name="boxHeight"/> pixels
    /// sits when it is centered on a fraction of the canvas.</summary>
    private static LayerTransform Centered(int canvasWidth, int canvasHeight, int boxWidth, int boxHeight,
        double centerXFrac, double centerYFrac)
    {
        double centerX = Math.Clamp(centerXFrac, 0, 1) * canvasWidth;
        double centerY = Math.Clamp(centerYFrac, 0, 1) * canvasHeight;
        return new LayerTransform
        {
            Origin = new PointD(centerX - boxWidth / 2.0, centerY - boxHeight / 2.0),
            Size = new SizeD(boxWidth, boxHeight),
        };
    }

    // --- Motion curves ---

    /// <summary>Normalized position inside a clip, 0 on the first frame and 1 on the last.</summary>
    private static double Progress(int frame, int startFrame, int span) =>
        span <= 1 ? 1 : (frame - startFrame) / (double)(span - 1);

    /// <summary>Fast at the start, settled at the end: the AE Ease Out Expo curve.</summary>
    private static double EaseOutExpo(double t) => t >= 1 ? 1 : 1 - Math.Pow(2, -9 * Math.Clamp(t, 0, 1));

    /// <summary>Fast at the start, gentler than Expo, with a smooth landing: the AE Ease Out Cubic curve.</summary>
    private static double EaseOutCubic(double t)
    {
        double inverse = 1 - Math.Clamp(t, 0, 1);
        return 1 - inverse * inverse * inverse;
    }

    /// <summary>
    /// An opacity ramp that is already part-way open on its first frame, so a two-frame pop still
    /// shows its silhouette instead of spending its only visible frame at zero.
    /// </summary>
    private static double FadeIn(int frame, int startFrame, int span)
    {
        double frames = Math.Max(1.0, (span - 1) * FadeInShare);
        return Math.Clamp((frame - startFrame + 1) / frames, 0, 1);
    }

    /// <summary>A fade that has reached exactly zero on the clip's last frame.</summary>
    private static double FadeOut(int frame, int endFrame, double frames)
    {
        double remaining = endFrame - 1 - frame;
        return remaining >= frames ? 1 : Math.Clamp(remaining / frames, 0, 1);
    }

    // --- Procedural surface builders (crisp, anti-aliased, premultiplied RGBA8) ---

    /// <summary>
    /// The shockwave ring: a hot stroke with an exponential halo. The core leans toward white so
    /// the wave reads as energy on any background instead of as a flat colored outline.
    /// </summary>
    private static Surface ShockwaveRingSurface(int box, double centerline, int stroke, AdjustmentColor color)
    {
        var surface = new Surface(box, box);
        double center = box / 2.0;
        double half = Math.Max(stroke, 1) / 2.0;
        double halo = Math.Max(half * 1.6, 2.5);
        for (int y = 0; y < box; y++)
        {
            int row = y * surface.Stride;
            double dy = y + 0.5 - center;
            for (int x = 0; x < box; x++)
            {
                double dx = x + 0.5 - center;
                double edge = Math.Abs(Math.Sqrt(dx * dx + dy * dy) - centerline);
                double core = Math.Clamp(half + 0.5 - edge, 0, 1);
                // A tight halo keeps the wave reading as energy in flight instead of a soft airbrush.
                double glow = Math.Exp(-Math.Max(0, edge - half) / halo) * 0.34;
                double alpha = Math.Clamp(Math.Max(core, glow), 0, 1);
                if (alpha < 0.004) continue;
                // A little white in the stroke reads as heat; more than that washes the accent out.
                double heat = core * 0.34;
                WritePixel(surface, row + x * 4, alpha,
                    color.Red + (1 - color.Red) * heat,
                    color.Green + (1 - color.Green) * heat,
                    color.Blue + (1 - color.Blue) * heat);
            }
        }
        return surface;
    }

    /// <summary>
    /// The lock-on reticle: outer ring, concentric inner ring, four crosshair arms, four heavier
    /// ticks outside the ring and a center dot, with a faint halo so it holds up over bright plates.
    /// </summary>
    private static Surface TargetReticleSurface(int box, double radius, AdjustmentColor color)
    {
        var surface = new Surface(box, box);
        double center = box / 2.0;
        double ringStroke = Math.Max(radius * 0.085, 2.0);
        double ringRadius = Math.Max(radius - ringStroke / 2, ringStroke / 2 + 1);
        double innerStroke = Math.Max(radius * 0.035, 1.2);
        double innerRadius = radius * 0.62;
        double dotRadius = Math.Max(radius * 0.05, 1.2);
        double arm = Math.Max(radius * 0.022, 1.0);
        double tick = Math.Max(radius * 0.07, 1.6);
        double feather = Math.Max(radius * 0.12, 2.0);
        for (int y = 0; y < box; y++)
        {
            int row = y * surface.Stride;
            double dy = y + 0.5 - center;
            for (int x = 0; x < box; x++)
            {
                double dx = x + 0.5 - center;
                double distance = Math.Sqrt(dx * dx + dy * dy);
                double across = Math.Abs(dx), down = Math.Abs(dy);
                double coverage = Math.Clamp(ringStroke / 2 + 0.5 - Math.Abs(distance - ringRadius), 0, 1);
                coverage = Math.Max(coverage, Math.Clamp(innerStroke / 2 + 0.5 - Math.Abs(distance - innerRadius), 0, 1));
                coverage = Math.Max(coverage, Math.Clamp(dotRadius + 0.5 - distance, 0, 1));
                coverage = Math.Max(coverage, RadialMark(across, down, radius * 0.16, radius * 0.92, arm));
                coverage = Math.Max(coverage, RadialMark(down, across, radius * 0.16, radius * 0.92, arm));
                coverage = Math.Max(coverage, RadialMark(across, down, radius * 1.02, radius * 1.24, tick));
                coverage = Math.Max(coverage, RadialMark(down, across, radius * 1.02, radius * 1.24, tick));
                double glow = Math.Exp(-Math.Max(0, Math.Abs(distance - ringRadius) - ringStroke / 2) / feather) * 0.18;
                double alpha = Math.Clamp(Math.Max(coverage, glow), 0, 1);
                if (alpha < 0.004) continue;
                double heat = coverage * 0.35;
                WritePixel(surface, row + x * 4, alpha,
                    color.Red + (1 - color.Red) * heat,
                    color.Green + (1 - color.Green) * heat,
                    color.Blue + (1 - color.Blue) * heat);
            }
        }
        return surface;
    }

    /// <summary>
    /// The progress capsule: a rounded bar shading from a lit top edge to a darker bottom, with a
    /// hotter cap at its leading tip so the advancing edge reads as a playhead.
    /// </summary>
    private static Surface ProgressBarSurface(int width, int height, AdjustmentColor color)
    {
        var surface = new Surface(width, height);
        double centerX = width / 2.0, centerY = height / 2.0;
        double radius = Math.Min(centerY, centerX);
        double innerX = Math.Max(centerX - radius, 0), innerY = Math.Max(centerY - radius, 0);
        double headSpan = Math.Max(height * 1.8, 1);
        for (int y = 0; y < height; y++)
        {
            int row = y * surface.Stride;
            double py = y + 0.5;
            double qy = Math.Abs(py - centerY) - innerY;
            double shade = 1 - 0.26 * Math.Abs(py - centerY) / Math.Max(centerY, 1);
            for (int x = 0; x < width; x++)
            {
                double px = x + 0.5;
                double qx = Math.Abs(px - centerX) - innerX;
                double outside = Math.Sqrt(Math.Max(qx, 0) * Math.Max(qx, 0) + Math.Max(qy, 0) * Math.Max(qy, 0));
                double alpha = Math.Clamp(0.5 - (outside + Math.Min(Math.Max(qx, qy), 0) - radius), 0, 1);
                if (alpha < 0.004) continue;
                double head = Math.Clamp(1 - (width - px) / headSpan, 0, 1);
                double heat = head * head * 0.55;
                WritePixel(surface, row + x * 4, alpha,
                    color.Red * shade + (1 - color.Red) * heat,
                    color.Green * shade + (1 - color.Green) * heat,
                    color.Blue * shade + (1 - color.Blue) * heat);
            }
        }
        return surface;
    }

    /// <summary>
    /// The star burst. A regular star polygon is star-shaped about its center, so its silhouette can
    /// be evaluated exactly once per ray: the pixel's angle picks the one edge it crosses, and the
    /// distance from the center to that edge is the coverage boundary. That keeps the anti-aliasing
    /// crisp without walking every edge of the polygon per pixel.
    /// </summary>
    private static Surface StarBurstSurface(int box, int points, AdjustmentColor color)
    {
        var surface = new Surface(box, box);
        double center = box / 2.0;
        double outer = box * 0.46;
        double inner = outer * StarInnerRatio(points);
        int count = points * 2;
        double step = Math.PI / points;
        var cornerX = new double[count];
        var cornerY = new double[count];
        for (int index = 0; index < count; index++)
        {
            double angle = -Math.PI / 2 + index * step;
            double radius = (index & 1) == 0 ? outer : inner;
            cornerX[index] = Math.Cos(angle) * radius;
            cornerY[index] = Math.Sin(angle) * radius;
        }
        for (int y = 0; y < box; y++)
        {
            int row = y * surface.Stride;
            double dy = y + 0.5 - center;
            for (int x = 0; x < box; x++)
            {
                double dx = x + 0.5 - center;
                double distance = Math.Sqrt(dx * dx + dy * dy);
                // No part of the silhouette can sit farther out than the outer radius, so clamping
                // there keeps a stray ray intersection from painting the surface's corners.
                double boundary = distance < 0.0001
                    ? outer
                    : Math.Clamp(StarBoundary(dx, dy, distance, cornerX, cornerY, count, step), 0, outer);
                double alpha = Math.Clamp(boundary - distance + 0.5, 0, 1);
                if (alpha < 0.004) continue;
                double heat = Math.Clamp(1 - distance / outer, 0, 1);
                heat *= heat * 0.45;
                WritePixel(surface, row + x * 4, alpha,
                    color.Red + (1 - color.Red) * heat,
                    color.Green + (1 - color.Green) * heat,
                    color.Blue + (1 - color.Blue) * heat);
            }
        }
        return surface;
    }

    /// <summary>Distance from the star's center to its silhouette along the ray through a pixel.</summary>
    private static double StarBoundary(double dx, double dy, double distance, double[] cornerX, double[] cornerY, int count, double step)
    {
        double sector = (Math.Atan2(dy, dx) + Math.PI / 2) / step;
        int index = (int)Math.Floor(sector);
        index = (index % count + count) % count;
        int next = (index + 1) % count;
        double edgeX = cornerX[next] - cornerX[index], edgeY = cornerY[next] - cornerY[index];
        double denominator = dx * edgeY - dy * edgeX;
        if (Math.Abs(denominator) < 1e-9) return 0;
        // The ray meets the edge at cross(corner, edge) / cross(direction, edge), scaled back to a
        // real distance because the direction has not been normalized.
        double boundary = (cornerX[index] * edgeY - cornerY[index] * edgeX) * distance / denominator;
        return double.IsFinite(boundary) ? Math.Max(boundary, 0) : 0;
    }

    /// <summary>How deep the notch between two points cuts, as a fraction of the outer radius.</summary>
    private static double StarInnerRatio(int points) => Math.Clamp(0.30 + 0.02 * points, 0.32, 0.56);

    /// <summary>
    /// Coverage of a mark that runs from <paramref name="from"/> to <paramref name="to"/> pixels out
    /// from the center with the given half width, anti-aliased by half a pixel on every edge.
    /// </summary>
    private static double RadialMark(double along, double across, double from, double to, double halfWidth) =>
        Math.Clamp(Math.Min(along - from, to - along) + 0.5, 0, 1) * Math.Clamp(halfWidth + 0.5 - across, 0, 1);

    /// <summary>Writes one premultiplied pixel: a channel can never carry more color than its own alpha.</summary>
    private static void WritePixel(Surface surface, int index, double alpha, double red, double green, double blue)
    {
        double clamped = Math.Clamp(alpha, 0, 1);
        int alphaByte = (int)Math.Round(clamped * 255.0, MidpointRounding.AwayFromZero);
        surface.Pixels[index] = PremultipliedByte(red, clamped, alphaByte);
        surface.Pixels[index + 1] = PremultipliedByte(green, clamped, alphaByte);
        surface.Pixels[index + 2] = PremultipliedByte(blue, clamped, alphaByte);
        surface.Pixels[index + 3] = (byte)alphaByte;
    }

    private static byte PremultipliedByte(double color, double alpha, int alphaByte) =>
        (byte)Math.Clamp((int)Math.Round(Math.Clamp(color, 0, 1) * alpha * 255.0, MidpointRounding.AwayFromZero),
            0, alphaByte);
}
