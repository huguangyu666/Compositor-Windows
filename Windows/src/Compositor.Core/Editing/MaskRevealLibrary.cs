namespace Compositor.Core;

/// <summary>The five matte families <see cref="MaskRevealLibrary"/> can open or close.</summary>
public enum MaskRevealKind
{
    /// <summary>
    /// A round iris opening out of frame center: the classic circle matte wipe, used on a reveal to
    /// a new shot and on a match cut into a close-up.
    /// </summary>
    IrisCircle,

    /// <summary>
    /// A straight slanted seam tearing outward across the frame, perpendicular to a 33 degree slash:
    /// the comic and AMV "cut in half" reveal.
    /// </summary>
    DiagonalSlash,

    /// <summary>
    /// Seven horizontal slats that open from their own centers at the same rate — the venetian
    /// blinds reveal a music video uses to hop between shots on a beat.
    /// </summary>
    VenetianBlinds,

    /// <summary>
    /// Two curtains parting from the middle of the frame: the stage reveal, and the fastest way to
    /// open onto a wide shot.
    /// </summary>
    SplitCurtain,

    /// <summary>
    /// A four-point star zooming out of frame center, the "sparkle" or cross-star reveal.
    /// </summary>
    CrossStarZoom,
}

/// <summary>
/// Five After Effects grade matte reveals — the mask and matte wipes an editor reaches for on a cut
/// — authored as real, per-frame matte plates instead of baked video:
/// <list type="number">
///   <item><see cref="MaskRevealKind.IrisCircle"/>: a circular iris opening out of frame center.</item>
///   <item><see cref="MaskRevealKind.DiagonalSlash"/>: a straight slanted seam tearing outward.</item>
///   <item><see cref="MaskRevealKind.VenetianBlinds"/>: seven slats opening from their own centers.</item>
///   <item><see cref="MaskRevealKind.SplitCurtain"/>: two curtains parting from the middle.</item>
///   <item><see cref="MaskRevealKind.CrossStarZoom"/>: a four-point star zooming out of the middle.</item>
/// </list>
/// <para>
/// A reveal is a matte, not a filter on somebody else's pixels: <see cref="ApplyReveal"/> paints an
/// opaque plate in the caller's matte color that covers everything the aperture has not opened yet.
/// Because the aperture changes shape every frame — a circle, a slanted band, seven slats, two
/// curtains, a star — one plate is rasterized per frame at canvas size and clipped to exactly that
/// one frame with <see cref="EditorDocument.SetAnimationClip"/>: <c>[frame, frame + 1)</c>. That
/// clip is the whole closed-loop contract. A frame before the window, a frame after it, and every
/// frame in between that the reveal does not own evaluate exactly as they did, so a reveal can
/// never leak a pixel across a frame boundary, and the aperture reaches exactly fully open on the
/// window's last frame, where the plate is no longer authored at all.
/// </para>
/// <para>
/// Every plate is rebuilt from the arguments alone — the feather, the slants and the lobes are all
/// analytic — so the same call always rasterizes the same bytes. All of it lands on one undoable
/// automation step: the pixels, the layers, their clips and the timeline publish together, and a
/// single <c>Undo()</c> takes the whole reveal away again.
/// </para>
/// <para>
/// Arguments are refused with <see langword="false"/> rather than clamped: an undefined kind, a
/// negative start frame, a window shorter than two frames or past
/// <see cref="ProjectTimeline.MaxFrames"/>, a matte color with a non-finite or out-of-range channel,
/// a canvas that cannot hold one surface inside <see cref="Limits.MaxSurfacePixels"/>, a document
/// that is already at its layer ceiling, and a window whose plates cannot fit the document's pixel
/// budget. A refused call leaves the document untouched, and a canvas that is degenerate on one axis
/// still gets a real shape instead of a division by zero.
/// </para>
/// </summary>
public static class MaskRevealLibrary
{
    /// <summary>Default number of frames a reveal takes to open.</summary>
    public const int DefaultDurationFrames = 14;

    /// <summary>Shortest reveal: one frame has no aperture to animate.</summary>
    public const int MinDurationFrames = 2;

    /// <summary>
    /// Longest reveal, in frames. Every frame costs one canvas-sized plate, so the ceiling keeps a
    /// careless duration from spending the document's whole pixel budget on one wipe.
    /// </summary>
    public const int MaxDurationFrames = 240;

    /// <summary>Prefix shared by every plate a reveal adds, so a caller can find them again.</summary>
    public const string LayerNamePrefix = "MatteReveal_";

    /// <summary>Slats in a <see cref="MaskRevealKind.VenetianBlinds"/> reveal: the classic seven.</summary>
    public const int BlindsSlats = 7;

    /// <summary>Angle of the seam a <see cref="MaskRevealKind.DiagonalSlash"/> tears along, in degrees.</summary>
    public const double SlashAngleDeg = 33;

    /// <summary>An opaque black matte, the default when a caller supplies no color.</summary>
    public static readonly ColorRgba DefaultMatteColor = new(0, 0, 0, 1);

    /// <summary>
    /// Full extent of the star lobe in normalized frame units: the four arms reach four half-frames
    /// at <c>progress == 1</c> while the pinched diagonals reach <c>sqrt(2)</c>, which is exactly the
    /// frame corner. That is what lets the arms leave the frame while the last four corner wedges
    /// finish the reveal.
    /// </summary>
    private const double StarFullExtent = 4;

    /// <summary>Feather of the matte edge, as a share of the shorter canvas side.</summary>
    private const double EdgeFeatherShare = .0025;

    /// <summary>Smallest matte edge feather, in pixels, so a thumbnail canvas still antialiases.</summary>
    private const double MinEdgeFeatherPx = .75;

    private const int FallbackFramesPerSecond = 30;
    private const int FallbackTimelineFrames = 120;

    /// <summary>One authored plate: the frame it owns and how far the aperture has opened on it.</summary>
    private readonly record struct Step(int Frame, double Progress);

    // --- the document edit ---

    /// <summary>
    /// Opens (or, with <paramref name="reverseClose"/>, closes) one matte reveal over
    /// <c>[startFrame, startFrame + durationFrames)</c>.
    /// <para>
    /// The matte is opaque everywhere the aperture has not reached, so the shot underneath shows
    /// only through the opening. One plate is rasterized per frame and clipped to that single frame
    /// with <see cref="EditorDocument.SetAnimationClip"/>, and the aperture is exactly fully open on
    /// the window's last frame — forward — so the frame after the window, which is untouched, matches
    /// it and nothing pops. The closed variant mirrors that: the window's first frame is the fully
    /// open end, the matte then covers the frame by the window's last frame, and the frames outside
    /// the window are still untouched, so a closing reveal is meant to be cut away on its last frame.
    /// </para>
    /// </summary>
    /// <param name="doc">The open document; the whole reveal publishes one undo step on it.</param>
    /// <param name="kind">Which matte to author.</param>
    /// <param name="startFrame">First frame the reveal owns, inclusive; 0 or later.</param>
    /// <param name="durationFrames">Frames the reveal is visible on; 2–<see cref="MaxDurationFrames"/>,
    /// with <c>startFrame + durationFrames</c> inside <see cref="ProjectTimeline.MaxFrames"/>.</param>
    /// <param name="reverseClose">True plays the reveal backwards: the aperture starts wide open and
    /// the matte closes over the frame by the window's last frame.</param>
    /// <param name="matteColor">Straight sRGB matte color and alpha, each channel 0–1;
    /// <see langword="null"/> is an opaque black. A non-finite or out-of-range channel refuses the call.</param>
    /// <returns><see langword="true"/> when the plates were committed as one history step;
    /// <see langword="false"/> when the window, the color, the canvas, the layer ceiling or the
    /// pixel budget refuses it, in which case the document is unchanged.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is null.</exception>
    public static bool ApplyReveal(
        EditorDocument doc,
        MaskRevealKind kind,
        int startFrame,
        int durationFrames = DefaultDurationFrames,
        bool reverseClose = false,
        ColorRgba? matteColor = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!Enum.IsDefined(kind)) return false;
        if (startFrame < 0 || durationFrames is < MinDurationFrames or > MaxDurationFrames) return false;
        long end = (long)startFrame + durationFrames;
        if (end > ProjectTimeline.MaxFrames) return false;

        var matte = matteColor ?? DefaultMatteColor;
        if (!matte.IsValid) return false;

        var snapshot = doc.Snapshot;
        var manifest = snapshot.Manifest;
        int width = manifest.Width, height = manifest.Height;
        if (width is < 1 or > Limits.MaxSide || height is < 1 or > Limits.MaxSide) return false;
        long canvasPixels = (long)width * height;
        if (canvasPixels > Limits.MaxSurfacePixels) return false;

        var steps = Plan(startFrame, durationFrames, reverseClose);
        if (steps.Count == 0) return false;
        if (manifest.Layers.Count + (long)steps.Count > Limits.MaxLayers) return false;
        // Generating pixels the automation draft would reject afterwards is the one failure path a
        // reveal must never take: refuse before a single surface is allocated.
        if (!FitsBudget(snapshot, canvasPixels * steps.Count)) return false;

        var previousActive = manifest.ActiveLayerId;
        bool ok = true;
        try
        {
            var edit = doc.PrepareAutomation(draft =>
            {
                if (!StartTimeline(draft, (int)end)) { ok = false; return; }
                // Every plate goes above the whole stack: a reveal that sat under something could
                // not cover it, and the matte would stop being a matte.
                draft.Snapshot.Manifest.ActiveLayerId = null;
                foreach (var step in steps)
                {
                    var plate = draft.ImportImage(
                        RenderPlate(width, height, kind, step.Progress, matte), PlateName(kind, step.Frame));
                    // One plate owns exactly one frame. This single clip is what keeps the reveal from
                    // touching a frame it was not asked to change.
                    if (!draft.SetAnimationClip(plate.Id, step.Frame, step.Frame + 1)) { ok = false; return; }
                }
                draft.Snapshot.Manifest.ActiveLayerId = previousActive;
            }, RevealOperation(kind));
            return ok && edit.Commit();
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or ProjectFormatException)
        {
            return false;
        }
    }

    // --- pure geometry (no document, no history) ---

    /// <summary>
    /// The aperture on one frame of a window: 0 on the first frame of an opening reveal, exactly 1 on
    /// its last frame, and mirrored for a closing one. The aperture advances one equal share per
    /// frame, which is what makes the reveal read as a linear wipe rather than as an ease.
    /// </summary>
    /// <param name="frame">Frame to sample.</param>
    /// <param name="startFrame">First frame of the window.</param>
    /// <param name="durationFrames">Frames in the window; fewer than two is a degenerate window answered with 0.</param>
    /// <param name="reverseClose">True runs the aperture backwards, from fully open to closed.</param>
    /// <returns>The aperture in 0–1.</returns>
    public static double FrameProgress(int frame, int startFrame, int durationFrames, bool reverseClose)
    {
        if (durationFrames < MinDurationFrames) return 0;
        double share = Math.Clamp((frame - startFrame) / (double)(durationFrames - 1), 0, 1);
        return reverseClose ? 1 - share : share;
    }

    /// <summary>
    /// How much of one point the aperture has opened at <paramref name="progress"/>: 0 where the matte
    /// still covers the point, 1 where the shot shows through, and a fraction on the feathered edge.
    /// Coordinates are document pixels with the pixel's own center at <c>x + .5, y + .5</c>.
    /// </summary>
    /// <param name="kind">Which matte to sample.</param>
    /// <param name="x">Point X in document pixels.</param>
    /// <param name="y">Point Y in document pixels.</param>
    /// <param name="width">Canvas width in pixels.</param>
    /// <param name="height">Canvas height in pixels.</param>
    /// <param name="progress">Aperture position in 0–1; anything outside is clamped, and a
    /// non-finite value samples a fully closed matte.</param>
    /// <returns>The revealed fraction in 0–1, or 0 for a degenerate canvas or an undefined kind.</returns>
    public static double ApertureCoverage(
        MaskRevealKind kind, double x, double y, int width, int height, double progress)
    {
        if (width < 1 || height < 1 || !Enum.IsDefined(kind) || !double.IsFinite(x) || !double.IsFinite(y)) return 0;
        double position = double.IsFinite(progress) ? Math.Clamp(progress, 0, 1) : 0;
        if (position <= 0) return 0;
        if (position >= 1) return 1;
        return Aperture(kind, x, y, width, height, position, EdgeFeather(width, height));
    }

    // --- names ---

    /// <summary>The tool-safe name of a kind: <c>irisCircle</c> rather than <c>IrisCircle</c>.</summary>
    public static string Name(MaskRevealKind kind) => kind switch
    {
        MaskRevealKind.DiagonalSlash => "diagonalSlash",
        MaskRevealKind.VenetianBlinds => "venetianBlinds",
        MaskRevealKind.SplitCurtain => "splitCurtain",
        MaskRevealKind.CrossStarZoom => "crossStarZoom",
        _ => "irisCircle",
    };

    /// <summary>
    /// Reads a kind from a tool call or a saved preset: the tool name, the member name, and the short
    /// spellings a caller is likely to type (<c>iris</c>, <c>slash</c>, <c>blinds</c>, <c>split</c>,
    /// <c>star</c>), in any case and with underscores, hyphens or spaces.
    /// </summary>
    /// <param name="name">The text to read.</param>
    /// <param name="kind">The kind the text names, or <see cref="MaskRevealKind.IrisCircle"/> when it names nothing.</param>
    /// <returns><see langword="true"/> when the text named a kind.</returns>
    public static bool TryParseName(string? name, out MaskRevealKind kind)
    {
        kind = MaskRevealKind.IrisCircle;
        if (string.IsNullOrWhiteSpace(name)) return false;
        var text = new string([.. name.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant)]);
        switch (text)
        {
            case "iriscircle" or "iris" or "circle":
                kind = MaskRevealKind.IrisCircle;
                return true;
            case "diagonalslash" or "diagonal" or "slash":
                kind = MaskRevealKind.DiagonalSlash;
                return true;
            case "venetianblinds" or "venetian" or "blinds":
                kind = MaskRevealKind.VenetianBlinds;
                return true;
            case "splitcurtain" or "split" or "curtain":
                kind = MaskRevealKind.SplitCurtain;
                return true;
            case "crossstarzoom" or "crossstar" or "cross" or "star":
                kind = MaskRevealKind.CrossStarZoom;
                return true;
            default:
                return false;
        }
    }

    // --- planning ---

    /// <summary>
    /// The plates a window authors: one per frame whose aperture is not already the whole frame. The
    /// fully open end of the window paints nothing at all, so it is not given a plate — the frame
    /// after the window already shows the same thing, which is what makes the hand-over seamless
    /// instead of a one-frame pop.
    /// </summary>
    private static List<Step> Plan(int startFrame, int durationFrames, bool reverseClose)
    {
        var steps = new List<Step>(durationFrames);
        for (int index = 0; index < durationFrames; index++)
        {
            int frame = startFrame + index;
            double progress = FrameProgress(frame, startFrame, durationFrames, reverseClose);
            if (progress >= 1) continue;
            steps.Add(new Step(frame, progress));
        }
        return steps;
    }

    /// <summary>Grows the timeline far enough to hold <c>endFrame</c> and reports whether it was written.</summary>
    private static bool StartTimeline(EditorDocument draft, int endFrame)
    {
        var timeline = draft.Snapshot.Manifest.Timeline;
        int duration = Math.Max(timeline?.DurationFrames ?? FallbackTimelineFrames, endFrame);
        if (duration is < 1 or > ProjectTimeline.MaxFrames) return false;
        return draft.SetAnimationSettings(
            duration, timeline?.FramesPerSecond ?? FallbackFramesPerSecond, timeline?.Loop ?? true);
    }

    /// <summary>A readable layer name: the matte plus the one frame it owns.</summary>
    private static string PlateName(MaskRevealKind kind, int frame) => $"{LayerNamePrefix}{Name(kind)} {frame:0000}";

    /// <summary>The operation name the reveal's single history step is published under.</summary>
    private static string RevealOperation(MaskRevealKind kind) => $"MaskReveal{kind}";

    /// <summary>Pixels the snapshot already holds, counted the way the automation draft counts them.</summary>
    private static long UsedPixels(ProjectSnapshot snapshot)
    {
        long used = 0;
        foreach (var image in snapshot.Images.Values) used += image.PixelCount;
        foreach (var mask in snapshot.Masks.Values) used += (long)mask.Width * mask.Height;
        return used;
    }

    /// <summary>True while <paramref name="extraPixels"/> still fits the document's pixel budget.</summary>
    private static bool FitsBudget(ProjectSnapshot snapshot, long extraPixels) =>
        extraPixels >= 0 && extraPixels <= Limits.DocumentPixelBudget - UsedPixels(snapshot);

    // --- rasterization ---

    /// <summary>
    /// Rasterizes one matte plate at canvas size: the matte color wherever the aperture has not
    /// reached, premultiplied, with a feathered edge so the opening reads as a shape rather than as a
    /// staircase.
    /// </summary>
    private static Surface RenderPlate(int width, int height, MaskRevealKind kind, double progress, ColorRgba matte)
    {
        var surface = new Surface(width, height);
        double feather = EdgeFeather(width, height);
        for (int y = 0; y < height; y++)
        {
            int row = y * surface.Stride;
            double py = y + .5;
            for (int x = 0; x < width; x++)
            {
                double revealed = Aperture(kind, x + .5, py, width, height, progress, feather);
                // A fully revealed pixel is premultiplied transparency: the plate paints nothing there.
                if (revealed >= 1) continue;
                WriteMattePixel(surface, row + x * 4, matte, 1 - revealed);
            }
        }
        return surface;
    }

    /// <summary>
    /// The revealed fraction of one point at an already clamped progress. Both ends are answered
    /// directly: a closed matte covers every pixel including the one the aperture would otherwise
    /// half-reach, and an open one reveals every pixel including a corner the shape would otherwise
    /// only graze.
    /// </summary>
    private static double Aperture(
        MaskRevealKind kind, double x, double y, int width, int height, double progress, double feather)
    {
        if (progress <= 0) return 0;
        if (progress >= 1) return 1;
        return kind switch
        {
            MaskRevealKind.IrisCircle => IrisCoverage(x, y, width, height, progress, feather),
            MaskRevealKind.DiagonalSlash => SlashCoverage(x, y, width, height, progress, feather),
            MaskRevealKind.VenetianBlinds => BlindsCoverage(y, height, progress, feather),
            MaskRevealKind.SplitCurtain => Reach(Math.Abs(x - width / 2.0), progress * (width / 2.0), feather),
            _ => StarCoverage(x, y, width, height, progress, feather),
        };
    }

    /// <summary>
    /// The circular iris: a disc centered on the canvas whose radius grows to the farthest corner,
    /// so the corners are the last thing the matte gives up.
    /// </summary>
    private static double IrisCoverage(double x, double y, int width, int height, double progress, double feather)
    {
        double centerX = width / 2.0, centerY = height / 2.0;
        double distance = Math.Sqrt(Squared(x - centerX) + Squared(y - centerY));
        double reach = Math.Sqrt(Squared(centerX) + Squared(centerY));
        return Reach(distance, progress * reach, feather);
    }

    /// <summary>
    /// The slanted seam: a band centered on a line through frame center at
    /// <see cref="SlashAngleDeg"/>, widening until it has crossed every corner. The band's normal
    /// distance is measured against the widest corner projection, so no pixel is left covered at the
    /// end of the reveal.
    /// </summary>
    private static double SlashCoverage(double x, double y, int width, int height, double progress, double feather)
    {
        double angle = SlashAngleDeg * Math.PI / 180;
        double normalX = Math.Cos(angle), normalY = Math.Sin(angle);
        double offset = Math.Abs((x - width / 2.0) * normalX + (y - height / 2.0) * normalY);
        double reach = Math.Abs(normalX) * (width / 2.0) + Math.Abs(normalY) * (height / 2.0);
        return Reach(offset, progress * reach, feather);
    }

    /// <summary>
    /// The blinds: every slat opens from its own centerline, all at the same rate, so the last frames
    /// fuse the seven strips into one open frame.
    /// </summary>
    private static double BlindsCoverage(double y, int height, double progress, double feather)
    {
        double slat = height / (double)BlindsSlats;
        int index = Math.Clamp((int)Math.Floor(y / slat), 0, BlindsSlats - 1);
        double center = (index + .5) * slat;
        return Reach(Math.Abs(y - center), progress * slat / 2, feather);
    }

    /// <summary>
    /// The four-point star. Written in closed form instead of polarly: a point <c>(u, v)</c> normalized
    /// to half the canvas is inside the star when <c>(sqrt|u| + sqrt|v|)^2</c> is no larger than
    /// <c>4 * progress</c>. The four arms therefore reach four half-frames while the pinched
    /// diagonals reach exactly the frame corner, which is the star's silhouette — and it costs one
    /// square root per axis instead of an arc tangent.
    /// </summary>
    private static double StarCoverage(double x, double y, int width, int height, double progress, double feather)
    {
        double halfWidth = Math.Max(width / 2.0, .5), halfHeight = Math.Max(height / 2.0, .5);
        double u = Math.Abs((x - width / 2.0) / halfWidth), v = Math.Abs((y - height / 2.0) / halfHeight);
        double lobe = Squared(Math.Sqrt(u) + Math.Sqrt(v));
        // The lobe is a normalized length, so the pixel feather converts to the same space.
        double scaled = feather / Math.Max(1.0, Math.Min(halfWidth, halfHeight));
        return Reach(lobe, progress * StarFullExtent, scaled);
    }

    /// <summary>
    /// A feathered coverage test: 1 well inside <paramref name="boundary"/>, 0 well outside it, and the
    /// antialiased ramp of one feather across the edge.
    /// </summary>
    private static double Reach(double distance, double boundary, double feather) =>
        Math.Clamp((boundary - distance) / feather + .5, 0, 1);

    /// <summary>Feather of a matte edge on a canvas of this size, in pixels.</summary>
    private static double EdgeFeather(int width, int height) =>
        Math.Max(MinEdgeFeatherPx, Math.Min(width, height) * EdgeFeatherShare);

    /// <summary>
    /// Writes one premultiplied matte pixel from a straight color and a coverage, keeping every color
    /// channel at or below its own alpha as a premultiplied surface requires.
    /// </summary>
    private static void WriteMattePixel(Surface surface, int index, ColorRgba matte, double coverage)
    {
        double alpha = Math.Clamp(coverage, 0, 1) * matte.Alpha;
        int alphaByte = (int)Math.Round(alpha * 255);
        if (alphaByte <= 0) return;
        surface.Pixels[index] = (byte)Math.Round(matte.Red * alphaByte);
        surface.Pixels[index + 1] = (byte)Math.Round(matte.Green * alphaByte);
        surface.Pixels[index + 2] = (byte)Math.Round(matte.Blue * alphaByte);
        surface.Pixels[index + 3] = (byte)alphaByte;
    }

    private static double Squared(double value) => value * value;
}
