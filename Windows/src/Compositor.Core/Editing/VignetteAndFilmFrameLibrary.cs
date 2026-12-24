namespace Compositor.Core;

/// <summary>The four frame-and-viewfinder looks <see cref="VignetteAndFilmFrameLibrary"/> authors.</summary>
public enum FilmFrameStyle
{
    /// <summary>
    /// 2.39:1 scope: an opaque black band above and below the picture. The bands start closed over the
    /// whole frame and open onto the scope window, which is the matte of a projector gate.
    /// </summary>
    CinemaLetterbox,

    /// <summary>
    /// 35 mm film: a perforated border around the picture, with the sprocket holes punched through so
    /// the shot shows behind them the way a strip reads held up to the light.
    /// </summary>
    FilmStrip35mm,

    /// <summary>
    /// Instant-photo paper: a white matte around the picture with the deeper bottom lip that carries
    /// the written caption.
    /// </summary>
    PolaroidPhoto,

    /// <summary>
    /// Camera finder: four corner brackets, a center cross, a red REC dot and a label, drawn as the
    /// viewfinder of a camera that is recording.
    /// </summary>
    CameraViewfinderHud,
}

/// <summary>
/// One layer a frame authored: the part it plays in the design and the box it occupies, so a caller can
/// report or inspect the layout without walking the timeline. <see cref="Role"/> is the library's own
/// name for the part (<c>barTop</c>, <c>barBottom</c>, <c>filmFrame</c>, <c>paperFrame</c>,
/// <c>caption</c>, <c>hud</c>, <c>label</c>); <see cref="Name"/> is the layer name the editor shows.
/// </summary>
public sealed record FilmFrameLayer(Guid Id, string Role, string Name, double X, double Y, double Width, double Height);

/// <summary>
/// What one <see cref="VignetteAndFilmFrameLibrary"/> call wrote, for an MCP caller or a test that has
/// to describe the result without walking the timeline itself. <see cref="StartFrame"/> is the first
/// authored frame, inclusive, and <see cref="EndFrame"/> is exclusive.
/// </summary>
public sealed record FilmFrameResult(
    FilmFrameStyle Style,
    int StartFrame,
    int EndFrame,
    int CanvasWidth,
    int CanvasHeight,
    IReadOnlyList<FilmFrameLayer> Layers,
    int KeyframeCount,
    bool Changed)
{
    /// <summary>How many frames the authored window holds.</summary>
    public int FrameCount => EndFrame - StartFrame;

    /// <summary>The last frame the frame is visible on.</summary>
    public int LastFrame => EndFrame - 1;

    /// <summary>How many layers the call published.</summary>
    public int LayerCount => Layers.Count;

    /// <summary>The style's advertised name, spelled the way the MCP tool accepts it.</summary>
    public string StyleName => VignetteAndFilmFrameLibrary.Name(Style);

    /// <summary>The canvas ratio the design was solved against: width over height.</summary>
    public double CanvasAspect => CanvasHeight <= 0 ? 0 : CanvasWidth / (double)CanvasHeight;

    /// <summary>The letterbox band height in pixels; 0 for the other three styles and for a canvas that
    /// needed no band.</summary>
    public int BarHeight { get; init; }

    /// <summary>The film or paper border width in pixels; 0 for the letterbox and the finder.</summary>
    public int BorderWidth { get; init; }

    /// <summary>The instant-photo bottom lip in pixels; 0 for the other three styles.</summary>
    public int BottomBorder { get; init; }

    /// <summary>The scope ratio the letterbox was solved for, and 0 for the other three styles.</summary>
    public double TargetAspect { get; init; }
}

/// <summary>
/// The 35 mm frame's measured layout: the border, the picture window it leaves, and the perforation
/// column it carries on each side. Every number is in document pixels, and the two columns share one
/// pitch so the holes read as the same strip on both edges.
/// </summary>
public readonly record struct FilmStripFrameGeometry(
    int CanvasWidth,
    int CanvasHeight,
    int BorderWidth,
    int WindowX,
    int WindowY,
    int WindowWidth,
    int WindowHeight,
    int SprocketCount,
    double SprocketPitch,
    double SprocketWidth,
    double SprocketHeight)
{
    /// <summary>True when the border leaves both a picture window and a perforation column worth drawing.</summary>
    public bool IsUsable => BorderWidth >= VignetteAndFilmFrameLibrary.MinimumBorderWidth
        && WindowWidth >= VignetteAndFilmFrameLibrary.MinimumWindowSide
        && WindowHeight >= VignetteAndFilmFrameLibrary.MinimumWindowSide;

    /// <summary>The horizontal center of the left perforation column, in pixels.</summary>
    public double LeftSprocketCenterX => BorderWidth / 2.0;

    /// <summary>The horizontal center of the right perforation column, in pixels.</summary>
    public double RightSprocketCenterX => CanvasWidth - BorderWidth / 2.0;

    /// <summary>The vertical center of perforation <paramref name="index"/>, in pixels.</summary>
    public double SprocketCenterY(int index) => (index + .5) * SprocketPitch;
}

/// <summary>
/// The instant-photo frame's measured layout: the paper border, the deeper bottom lip, and the picture
/// window the paper leaves, all in document pixels.
/// </summary>
public readonly record struct PolaroidFrameGeometry(
    int CanvasWidth,
    int CanvasHeight,
    int BorderWidth,
    int BottomBorder,
    int WindowX,
    int WindowY,
    int WindowWidth,
    int WindowHeight)
{
    /// <summary>True when the paper leaves a picture window and a lip the caption can live in.</summary>
    public bool IsUsable => BorderWidth >= VignetteAndFilmFrameLibrary.MinimumBorderWidth
        && WindowWidth >= VignetteAndFilmFrameLibrary.MinimumWindowSide
        && WindowHeight >= VignetteAndFilmFrameLibrary.MinimumWindowSide;

    /// <summary>The top of the caption lip: the first row of paper below the picture.</summary>
    public int LipTop => WindowY + WindowHeight;

    /// <summary>The height of the caption lip, in pixels.</summary>
    public int LipHeight => CanvasHeight - LipTop;
}

/// <summary>
/// The finder's measured layout: the inset every mark is drawn from, the thickness and length of the
/// corner brackets, the REC dot, and the line the label sits on. Every number is in document pixels,
/// except the label position, which is the vertical center of the label's own box.
/// </summary>
public readonly record struct ViewfinderHudGeometry(
    int CanvasWidth,
    int CanvasHeight,
    int Margin,
    int Stroke,
    int ArmLength,
    double RecDotX,
    double RecDotY,
    double RecDotRadius,
    double LabelLeft,
    double LabelCenterY)
{
    /// <summary>True when the canvas is large enough for the brackets to leave a finder open.</summary>
    public bool IsUsable => CanvasWidth >= VignetteAndFilmFrameLibrary.MinimumCanvasSide
        && CanvasHeight >= VignetteAndFilmFrameLibrary.MinimumCanvasSide
        && ArmLength >= VignetteAndFilmFrameLibrary.MinimumBorderWidth;
}

/// <summary>
/// High-frequency cinema framing and viewfinder overlays, authored as ordinary editable layers and
/// published as exactly one undo step each:
/// <list type="number">
///   <item><see cref="ApplyCinemaLetterbox"/>: the 2.39:1 scope matte. Two dead-black bands close over the
///   whole frame and open onto the wide screen over a few frames, so a shot can start from black and
///   reveal its scope window instead of cutting straight into it.</item>
///   <item><see cref="ApplyFilmStrip35mmFrame"/>: the 35 mm strip. A border in the film base color rings
///   the picture with an even column of sprocket holes punched through on both sides, so the shot reads
///   as a frame of film rather than a picture with a black edge.</item>
///   <item><see cref="ApplyPolaroidPhotoFrame"/>: the instant print. White paper borders the picture with
///   the deep bottom lip an instant print carries, and an optional caption is typeset inside that lip.</item>
///   <item><see cref="ApplyCameraViewfinderHud"/>: the finder HUD. Four corner brackets, a center cross, a
///   red REC dot and a label, which is the overlay a camera shows while it records.</item>
/// </list>
/// <para>
/// Every design is solved against the canvas rather than fixed pixels: the band height comes from the
/// requested scope ratio, the film border and the paper border are fractions of the shorter side, the
/// perforation pitch is the canvas height divided by the hole count, and the finder's marks are fractions
/// of the shorter side. The same call therefore reads the same on a 320×180 proxy, on a 1280×720 video
/// frame and on a 1920×1080 delivery master.
/// </para>
/// <para>
/// Each layer is clipped strictly to <c>[startFrame, endFrame)</c> through
/// <see cref="EditorDocument.SetAnimationClip"/>, and every animation key lands inside that clip, so a
/// frame before or after the window renders byte-identically to the untouched document. The whole look is
/// one <see cref="EditorDocument.PrepareAutomation"/> draft: a refused request writes nothing and leaves
/// no history entry, and the result is validated by <see cref="ProjectValidator"/> before the step lands.
/// The generated surfaces are deterministic — no randomness anywhere — so the same arguments always paint
/// the same bytes on every machine and every run.
/// </para>
/// <para>
/// Arguments are validated rather than repaired: a non-finite ratio, a ratio outside the supported range, a
/// hole count, an open length or a border fraction outside its advertised range, a window too short to
/// clip, a canvas too small for the design, and a document without room for the layers or the pixels are
/// all refused with <see langword="null"/> and the document untouched.
/// </para>
/// </summary>
public static class VignetteAndFilmFrameLibrary
{
    // --- Published limits, defaults and role names: the MCP schema and the tests read these ---

    /// <summary>Frames a clip must hold, so a look always has a range to close.</summary>
    public const int MinimumClipFrames = 2;

    /// <summary>Frame rate a look assumes when the document has no timeline yet.</summary>
    public const int DefaultFramesPerSecond = 24;

    /// <summary>Timeline length a look creates when the document has no timeline yet, in frames.</summary>
    public const int DefaultTimelineFrames = 120;

    /// <summary>The scope ratio a letterbox uses when the caller names none: 2.39:1, SMPTE scope.</summary>
    public const double DefaultTargetAspect = 2.39;

    /// <summary>Widest and narrowest scope ratio a letterbox accepts; past either end the band is not a ratio.</summary>
    public const double MinTargetAspect = 1.0, MaxTargetAspect = 4.0;

    /// <summary>Frames a letterbox takes to open when the caller names none.</summary>
    public const int DefaultOpenFrames = 18;

    /// <summary>Shortest and longest accepted open length, in frames.</summary>
    public const int MinOpenFrames = 1, MaxOpenFrames = 240;

    /// <summary>Perforations a 35 mm frame draws per side when the caller names none.</summary>
    public const int DefaultSprocketCount = 8;

    /// <summary>Fewest and most perforations a 35 mm frame draws per side.</summary>
    public const int MinSprocketCount = 2, MaxSprocketCount = 24;

    /// <summary>Paper border an instant print uses when the caller names none: 6% of the shorter side.</summary>
    public const double DefaultBorderFraction = .06;

    /// <summary>Thinnest and deepest accepted instant-photo border fraction.</summary>
    public const double MinBorderFraction = .01, MaxBorderFraction = .25;

    /// <summary>Longest caption an instant print accepts, in UTF-16 units; longer copy is refused.</summary>
    public const int MaxCaptionLength = 200;

    /// <summary>Longest finder label accepted, in UTF-16 units; longer copy is refused.</summary>
    public const int MaxLabelLength = 24;

    /// <summary>Smallest canvas any of the four looks is solved against, in pixels on either side.</summary>
    public const int MinimumCanvasSide = 16;

    /// <summary>Narrowest picture window a border may leave, in pixels.</summary>
    public const int MinimumWindowSide = 2;

    /// <summary>Thinnest border a perforation or a paper lip is drawn in, in pixels.</summary>
    public const int MinimumBorderWidth = 3;

    /// <summary>The role the top scope band is reported under.</summary>
    public const string TopBarRole = "barTop";

    /// <summary>The role the bottom scope band is reported under.</summary>
    public const string BottomBarRole = "barBottom";

    /// <summary>The role the 35 mm border is reported under.</summary>
    public const string FilmFrameRole = "filmFrame";

    /// <summary>The role the instant-photo paper is reported under.</summary>
    public const string PaperFrameRole = "paperFrame";

    /// <summary>The role the instant-photo caption is reported under.</summary>
    public const string CaptionRole = "caption";

    /// <summary>The role the finder overlay is reported under.</summary>
    public const string HudRole = "hud";

    /// <summary>The role the finder label is reported under.</summary>
    public const string LabelRole = "label";

    // --- Fixed tuning ---

    /// <summary>The four styles, in the order the enum declares them, for name lookups.</summary>
    private static readonly FilmFrameStyle[] Styles = Enum.GetValues<FilmFrameStyle>();

    /// <summary>The film border as a fraction of the shorter side: a strip's edge is about a twelfth.</summary>
    private const double FilmStripBorderFraction = .085;

    /// <summary>How wide a perforation is as a share of the border it sits in.</summary>
    private const double SprocketWidthShare = .44;

    /// <summary>How tall a perforation is as a share of the pitch between two of them.</summary>
    private const double SprocketHeightShare = .56;

    /// <summary>Corner rounding of a perforation, as a share of the border it sits in.</summary>
    private const double SprocketCornerShare = .22;

    /// <summary>Width of the lighter rule drawn on the film's inner edge, as a share of the border.</summary>
    private const double InnerRuleShare = .14;

    /// <summary>How far the film's inner rule is lightened toward the paper white.</summary>
    private const double InnerRuleLightening = .22;

    /// <summary>How much deeper an instant print's bottom lip is than its side border.</summary>
    private const double PolaroidBottomMultiplier = 3.6;

    /// <summary>How far the print's edge line is darkened from the paper tone.</summary>
    private const double PrintEdgeDarkening = .14;

    /// <summary>Width of the print's edge line, in pixels.</summary>
    private const int PrintEdgeWidth = 2;

    /// <summary>The instant print's paper tone: warm white, the stock an instant print is made of.</summary>
    private static readonly Ink Paper = new(.965, .957, .941);

    /// <summary>The graphite a caption is written on the paper in: a warm dark gray, not black.</summary>
    private static readonly Ink CaptionInk = new(.17, .16, .155);

    /// <summary>The finder's marks: white, so they read on any picture underneath.</summary>
    private static readonly Ink HudInk = new(1, 1, 1);

    /// <summary>The finder's REC dot, the one red mark in the design.</summary>
    private static readonly Ink RecordInk = new(.93, .13, .11);

    /// <summary>The film base a 35 mm border defaults to: a warm near-black with the slightest brown.</summary>
    private static readonly Ink DefaultFilmBase = new(.048, .045, .040);

    /// <summary>How much of the finder's ink the marks carry, so the picture still reads through them.</summary>
    private const double HudInkOpacity = .92;

    /// <summary>The finder's stroke width as a fraction of the shorter side.</summary>
    private const double HudStrokeFraction = .0055;

    /// <summary>The finder's inset from the canvas edge, as a fraction of the shorter side.</summary>
    private const double HudMarginFraction = .045;

    /// <summary>How long each corner bracket's arms are, as a fraction of the shorter side.</summary>
    private const double HudArmFraction = .10;

    /// <summary>The REC dot's radius as a fraction of the shorter side.</summary>
    private const double HudDotFraction = .014;

    /// <summary>The gap between the REC dot and the label, as a fraction of the shorter side.</summary>
    private const double HudGapFraction = .018;

    /// <summary>How long the center cross's arms are, as a fraction of the shorter side.</summary>
    private const double HudCrossFraction = .022;

    /// <summary>The finder label's type size as a fraction of the shorter side.</summary>
    private const double HudLabelSizeFraction = .055;

    /// <summary>The instant print's caption size as a share of the lip it lives in.</summary>
    private const double CaptionSizeShare = .30;

    /// <summary>The largest type a look sets, which also bounds what a caller may ask for.</summary>
    private const double MaxFontSize = 2_000;

    /// <summary>Smallest type a caption or a label shrinks to before the request is refused.</summary>
    private const double MinFontSize = 8;

    /// <summary>Narrowest column a caption or a label is laid into, in document pixels.</summary>
    private const double MinimumTextWidth = 32;

    /// <summary>Most times a line is re-measured smaller before the request is refused.</summary>
    private const int MaxFitAttempts = 12;

    /// <summary>The face an instant print's caption is written in: the marker a print is labeled with.</summary>
    private const string CaptionFace = "Segoe Print";

    /// <summary>The face a finder's label is stamped in: a condensed UI face.</summary>
    private const string LabelFace = "Segoe UI";

    /// <summary>The interpolation a band's opening eases with.</summary>
    private const string Smooth = "smooth";

    /// <summary>The largest scale factor the project format accepts, and therefore the closed band's cap.</summary>
    private const double MaximumScale = 1_000;

    // --- Names ---

    /// <summary>The tool-safe name of a style: <c>cinema_letterbox</c> rather than <c>CinemaLetterbox</c>.</summary>
    public static string Name(FilmFrameStyle style) => style switch
    {
        FilmFrameStyle.FilmStrip35mm => "film_strip_35mm",
        FilmFrameStyle.PolaroidPhoto => "polaroid_photo",
        FilmFrameStyle.CameraViewfinderHud => "camera_viewfinder",
        _ => "cinema_letterbox",
    };

    /// <summary>Every style, in the order the enum declares them.</summary>
    public static IReadOnlyList<FilmFrameStyle> AllStyles { get; } = Array.AsReadOnly(Styles);

    /// <summary>
    /// Reads a style from a tool call. The tool name, the enum member and a handful of hand-typed
    /// synonyms are accepted, ignoring case and punctuation, so <c>film_strip_35mm</c>,
    /// <c>FilmStrip35mm</c>, <c>35mm</c> and <c>film strip</c> name the same look.
    /// </summary>
    /// <param name="text">The requested name.</param>
    /// <param name="style">The style the name resolves to, or the default when it does not resolve.</param>
    /// <returns>True when the name resolved to a style.</returns>
    public static bool TryParseStyle(string? text, out FilmFrameStyle style)
    {
        style = FilmFrameStyle.CinemaLetterbox;
        string wanted = Compact(text);
        if (wanted.Length == 0) return false;
        // An exact spelling first, so nothing can out-rank the name a client copied out of a reply.
        foreach (var candidate in Styles)
        {
            if (string.Equals(Compact(Name(candidate)), wanted, StringComparison.Ordinal)
                || string.Equals(Compact(candidate.ToString()), wanted, StringComparison.Ordinal))
            {
                style = candidate;
                return true;
            }
        }
        // Then a hand-typed request that names the look among other words, like "2.39 letterbox" or "35mm
        // film strip": the alias is what carries the meaning, and the rest is the caller's own spelling.
        foreach (var candidate in Styles)
        {
            foreach (string alias in Aliases(candidate))
            {
                if (!wanted.Contains(alias, StringComparison.Ordinal)) continue;
                style = candidate;
                return true;
            }
        }
        return false;
    }

    // --- Geometry ---

    /// <summary>
    /// The band height, in pixels, that makes this canvas exactly <paramref name="targetAspect"/>: the
    /// black bar hidden above and below a taller frame. Zero when the canvas is already that wide or
    /// wider, when it is too small for a band, or when the ratio is unusable — a matte must never crop a
    /// frame that needs no crop.
    /// </summary>
    /// <param name="canvasWidth">Canvas width in pixels.</param>
    /// <param name="canvasHeight">Canvas height in pixels.</param>
    /// <param name="targetAspect">The scope ratio to solve for; <see cref="DefaultTargetAspect"/> by default.</param>
    /// <returns>The band height in pixels, or 0 when this canvas needs no band.</returns>
    public static int LetterboxBarHeight(int canvasWidth, int canvasHeight, double targetAspect = DefaultTargetAspect)
    {
        if (canvasWidth < 1 || canvasHeight < 1) return 0;
        if (!double.IsFinite(targetAspect) || targetAspect is < MinTargetAspect or > MaxTargetAspect) return 0;
        double visible = canvasWidth / targetAspect;
        if (visible >= canvasHeight) return 0;
        int bar = (int)Math.Round((canvasHeight - visible) / 2.0, MidpointRounding.AwayFromZero);
        // A band that leaves less than the smallest window is not a ratio, it is a black frame.
        return bar < 1 || canvasHeight - bar * 2 < MinimumWindowSide ? 0 : bar;
    }

    /// <summary>
    /// The 35 mm layout for a canvas: a border of <see cref="FilmStripBorderFraction"/> of the shorter
    /// side clamped so the picture window stays open, the window it leaves, and one evenly pitched
    /// perforation column on each side. The returned geometry is unusable — see
    /// <see cref="FilmStripFrameGeometry.IsUsable"/> — when the canvas is too small for a strip at all.
    /// </summary>
    /// <param name="canvasWidth">Canvas width in pixels.</param>
    /// <param name="canvasHeight">Canvas height in pixels.</param>
    /// <param name="sprocketCount">Perforations per side, <see cref="MinSprocketCount"/> through
    /// <see cref="MaxSprocketCount"/>; an out-of-range count yields unusable geometry.</param>
    public static FilmStripFrameGeometry FilmStripGeometry(int canvasWidth, int canvasHeight,
        int sprocketCount = DefaultSprocketCount)
    {
        var none = new FilmStripFrameGeometry(canvasWidth, canvasHeight, 0, 0, 0, 0, 0, sprocketCount, 0, 0, 0);
        if (canvasWidth < MinimumCanvasSide || canvasHeight < MinimumCanvasSide) return none;
        if (sprocketCount is < MinSprocketCount or > MaxSprocketCount) return none;

        int minSide = Math.Min(canvasWidth, canvasHeight);
        // The border can never eat the window: half the shorter side is the last pixel the picture keeps.
        int limit = minSide / 2 - 1;
        if (limit < MinimumBorderWidth) return none;
        int border = (int)Math.Round(minSide * FilmStripBorderFraction, MidpointRounding.AwayFromZero);
        border = Math.Clamp(border, MinimumBorderWidth, limit);

        double pitch = canvasHeight / (double)sprocketCount;
        double holeWidth = Math.Max(1, border * SprocketWidthShare);
        double holeHeight = Math.Max(1, pitch * SprocketHeightShare);
        return new FilmStripFrameGeometry(canvasWidth, canvasHeight, border, border, border,
            canvasWidth - border * 2, canvasHeight - border * 2, sprocketCount, pitch, holeWidth, holeHeight);
    }

    /// <summary>
    /// The instant-print layout for a canvas: a paper border of <paramref name="borderFraction"/> of the
    /// shorter side, the deeper bottom lip (<see cref="PolaroidBottomMultiplier"/> times the border), and
    /// the picture window the paper leaves. Both the border and the lip are capped so the window stays
    /// open, and the returned geometry is unusable — see <see cref="PolaroidFrameGeometry.IsUsable"/> —
    /// when this canvas cannot hold a print.
    /// </summary>
    /// <param name="canvasWidth">Canvas width in pixels.</param>
    /// <param name="canvasHeight">Canvas height in pixels.</param>
    /// <param name="borderFraction">The side border as a fraction of the shorter side,
    /// <see cref="MinBorderFraction"/> through <see cref="MaxBorderFraction"/>; a non-finite or
    /// out-of-range value yields unusable geometry.</param>
    public static PolaroidFrameGeometry PolaroidGeometry(int canvasWidth, int canvasHeight,
        double borderFraction = DefaultBorderFraction)
    {
        var none = new PolaroidFrameGeometry(canvasWidth, canvasHeight, 0, 0, 0, 0, 0, 0);
        if (canvasWidth < MinimumCanvasSide || canvasHeight < MinimumCanvasSide) return none;
        if (!double.IsFinite(borderFraction) || borderFraction is < MinBorderFraction or > MaxBorderFraction) return none;

        int minSide = Math.Min(canvasWidth, canvasHeight);
        // The paper has to leave the window open on the narrower axis and still carry the deep lip on the
        // taller one, so the deepest border both constraints allow is the smaller of the two.
        int widthLimit = (canvasWidth - MinimumWindowSide) / 2;
        int heightLimit = (int)((canvasHeight - MinimumWindowSide) / (1 + PolaroidBottomMultiplier));
        int limit = Math.Min(widthLimit, heightLimit);
        if (limit < MinimumBorderWidth) return none;

        int border = (int)Math.Round(minSide * borderFraction, MidpointRounding.AwayFromZero);
        border = Math.Clamp(border, MinimumBorderWidth, limit);
        int bottom = (int)Math.Round(border * PolaroidBottomMultiplier, MidpointRounding.AwayFromZero);
        bottom = Math.Clamp(bottom, border + 1, canvasHeight - border - MinimumWindowSide);
        return new PolaroidFrameGeometry(canvasWidth, canvasHeight, border, bottom, border, border,
            canvasWidth - border * 2, canvasHeight - border - bottom);
    }

    /// <summary>
    /// The finder's layout for a canvas: the inset, the stroke and the bracket arms as fractions of the
    /// shorter side, the REC dot's center and radius, and the line the label sits on. With
    /// <paramref name="showRecDot"/> false the label starts where the bracket's inset does, because there
    /// is no dot to sit beside.
    /// </summary>
    /// <param name="canvasWidth">Canvas width in pixels.</param>
    /// <param name="canvasHeight">Canvas height in pixels.</param>
    /// <param name="showRecDot">Whether the design draws the recording dot, which the label follows.</param>
    public static ViewfinderHudGeometry ViewfinderGeometry(int canvasWidth, int canvasHeight, bool showRecDot = true)
    {
        var none = new ViewfinderHudGeometry(canvasWidth, canvasHeight, 0, 0, 0, 0, 0, 0, 0, 0);
        if (canvasWidth < MinimumCanvasSide || canvasHeight < MinimumCanvasSide) return none;

        int minSide = Math.Min(canvasWidth, canvasHeight);
        int stroke = Math.Clamp((int)Math.Round(minSide * HudStrokeFraction, MidpointRounding.AwayFromZero), 1, 8);
        int margin = Math.Clamp((int)Math.Round(minSide * HudMarginFraction, MidpointRounding.AwayFromZero),
            2, Math.Max(2, minSide / 4));
        int arm = Math.Clamp((int)Math.Round(minSide * HudArmFraction, MidpointRounding.AwayFromZero),
            MinimumBorderWidth, Math.Max(MinimumBorderWidth, minSide / 3));
        double radius = Math.Max(1.5, Math.Round(minSide * HudDotFraction, MidpointRounding.AwayFromZero));
        double gap = Math.Max(2, minSide * HudGapFraction);
        double dotX = margin + arm * 1.25 + radius;
        double dotY = margin + stroke * 2.0 + radius;
        double labelLeft = showRecDot ? dotX + radius + gap : margin + stroke * 2.0;
        return new ViewfinderHudGeometry(canvasWidth, canvasHeight, margin, stroke, arm,
            dotX, dotY, radius, labelLeft, dotY);
    }

    // --- The four looks ---

    /// <summary>
    /// Lays the 2.39:1 scope matte over the frame as two fully opaque black bands. With
    /// <paramref name="animateOpen"/> the bands start closed over the whole frame on
    /// <paramref name="startFrame"/> and open onto the scope window over
    /// <paramref name="openFrames"/> frames, so a shot reveals its wide screen instead of cutting into
    /// it; the bands then hold until <paramref name="endFrame"/>. Without it the bands are static.
    /// </summary>
    /// <param name="doc">Document to edit; the whole matte lands on one undo step and inserts above every
    /// existing layer.</param>
    /// <param name="startFrame">First frame the bands are visible on; must be 0 or later.</param>
    /// <param name="endFrame">Frame the clip ends before, giving <c>[startFrame, endFrame)</c>; the span must
    /// be at least <see cref="MinimumClipFrames"/> frames and inside <see cref="ProjectTimeline.MaxFrames"/>.</param>
    /// <param name="targetAspect">The scope ratio to mask to, <see cref="MinTargetAspect"/> through
    /// <see cref="MaxTargetAspect"/>; <see cref="DefaultTargetAspect"/> by default.</param>
    /// <param name="animateOpen">Whether the bands open at the head of the clip.</param>
    /// <param name="openFrames">Frames the opening takes, <see cref="MinOpenFrames"/> through
    /// <see cref="MaxOpenFrames"/>; clamped to the clip, so a very short clip simply opens at once.</param>
    /// <returns>What was written, or <see langword="null"/> when the request was refused and the document
    /// was left untouched. A canvas that is already at the target ratio or wider needs no band: the call
    /// writes nothing, reports <c>BarHeight</c> 0 with no layers, and pushes no history step.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is null.</exception>
    public static FilmFrameResult? ApplyCinemaLetterbox(
        EditorDocument doc,
        int startFrame,
        int endFrame,
        double targetAspect = DefaultTargetAspect,
        bool animateOpen = true,
        int openFrames = DefaultOpenFrames)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!double.IsFinite(targetAspect) || targetAspect is < MinTargetAspect or > MaxTargetAspect) return null;
        if (openFrames is < MinOpenFrames or > MaxOpenFrames) return null;
        if (!TryPlanWindow(doc, startFrame, endFrame, out var window)) return null;

        int width = doc.Snapshot.Manifest.Width, height = doc.Snapshot.Manifest.Height;
        int bar = LetterboxBarHeight(width, height, targetAspect);
        if (bar == 0)
        {
            // Nothing to mask: the honest answer is an empty result with no history step, not a band that
            // would crop a frame which already reads at the requested ratio.
            return new FilmFrameResult(FilmFrameStyle.CinemaLetterbox, window.Start, window.End, width, height, [],
                0, false) { TargetAspect = targetAspect };
        }
        if (!HasRoom(doc, 2) || !FitsBudget(doc, (long)width * bar * 2)) return null;

        // The closed band covers half the frame, which is exactly where the two bands meet. Scale is a
        // fraction of the band's own height, so a short band opens from a large factor on the same keys.
        double closed = Math.Min(MaximumScale, height / (2.0 * bar));
        int settle = Math.Min(window.LastFrame, window.Start + openFrames);
        bool animate = animateOpen && settle > window.Start;

        FilmFrameResult? result = null;
        try
        {
            var edit = doc.PrepareAutomation(draft =>
            {
                if (!draft.SetAnimationSettings(window.Duration, window.Fps, window.Loop)) throw Refused();
                var frame = new FrameDraft(draft, window);

                // Bands are anchored to the frame edges, so their own box never moves; the opening is the
                // band growing from the center of the frame back to its edge. Two separate surfaces: the
                // two bands must never share one mutable buffer.
                var top = frame.AddImage(LetterboxBarSurface(width, bar), "Cinema Letterbox Top", TopBarRole,
                    new PointD(0, 0));
                var bottom = frame.AddImage(LetterboxBarSurface(width, bar), "Cinema Letterbox Bottom", BottomBarRole,
                    new PointD(0, height - bar));
                if (top is null || bottom is null) throw Refused();

                if (animate)
                {
                    // A band's PositionY key is its center, so a closed band's center is pushed in by half
                    // its scaled height: the band's outer edge stays on the frame edge the whole way.
                    double topClosedCenter = bar * closed / 2;
                    frame.Key(top.Id, window.Start,
                        (AnimationProperty.ScaleY, closed), (AnimationProperty.PositionY, topClosedCenter));
                    frame.Key(top.Id, settle,
                        (AnimationProperty.ScaleY, 1), (AnimationProperty.PositionY, bar / 2.0));
                    frame.Key(bottom.Id, window.Start,
                        (AnimationProperty.ScaleY, closed), (AnimationProperty.PositionY, height - topClosedCenter));
                    frame.Key(bottom.Id, settle,
                        (AnimationProperty.ScaleY, 1), (AnimationProperty.PositionY, height - bar / 2.0));
                }

                if (!frame.Ok) throw Refused();
                draft.Snapshot.Manifest.ActiveLayerId = bottom.Id;
                result = new FilmFrameResult(FilmFrameStyle.CinemaLetterbox, window.Start, window.End, width, height,
                    frame.Layers, frame.Keyframes, true)
                {
                    BarHeight = bar,
                    TargetAspect = targetAspect,
                };
            }, "CinemaLetterbox");
            return edit.Commit() ? result : null;
        }
        catch (Exception exception) when (IsRefusal(exception))
        {
            return null;
        }
    }

    /// <summary>
    /// Rings the picture with a 35 mm film strip: a border in the film base color around all four edges,
    /// a lighter rule on its inner edge, and one evenly pitched column of sprocket holes punched through
    /// on each side, so the shot shows behind the perforations the way a strip reads held up to a light.
    /// </summary>
    /// <param name="doc">Document to edit; the whole frame lands on one undo step and inserts above every
    /// existing layer.</param>
    /// <param name="startFrame">First frame the frame is visible on; must be 0 or later.</param>
    /// <param name="endFrame">Frame the clip ends before, giving <c>[startFrame, endFrame)</c>; the span must
    /// be at least <see cref="MinimumClipFrames"/> frames and inside <see cref="ProjectTimeline.MaxFrames"/>.</param>
    /// <param name="sprocketCount">Perforations per side, <see cref="MinSprocketCount"/> through
    /// <see cref="MaxSprocketCount"/>.</param>
    /// <param name="frameColor">The film base color; null keeps a warm near-black. Alpha is ignored,
    /// because a layer's transparency is its opacity.</param>
    /// <returns>What was written, or <see langword="null"/> when the request was refused and the document
    /// was left untouched.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is null.</exception>
    public static FilmFrameResult? ApplyFilmStrip35mmFrame(
        EditorDocument doc,
        int startFrame,
        int endFrame,
        int sprocketCount = DefaultSprocketCount,
        ColorRgba? frameColor = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!TryPlanWindow(doc, startFrame, endFrame, out var window)) return null;

        int width = doc.Snapshot.Manifest.Width, height = doc.Snapshot.Manifest.Height;
        var geometry = FilmStripGeometry(width, height, sprocketCount);
        if (!geometry.IsUsable) return null;
        if (!HasRoom(doc, 1) || !FitsBudget(doc, (long)width * height)) return null;

        var ink = ReadInk(frameColor, DefaultFilmBase);
        var surface = FilmStripSurface(geometry, ink);

        FilmFrameResult? result = null;
        try
        {
            var edit = doc.PrepareAutomation(draft =>
            {
                if (!draft.SetAnimationSettings(window.Duration, window.Fps, window.Loop)) throw Refused();
                var frame = new FrameDraft(draft, window);
                var layer = frame.AddImage(surface, "35mm Film Strip Frame", FilmFrameRole, new PointD(0, 0));
                if (layer is null || !frame.Ok) throw Refused();
                draft.Snapshot.Manifest.ActiveLayerId = layer.Id;
                result = new FilmFrameResult(FilmFrameStyle.FilmStrip35mm, window.Start, window.End, width, height,
                    frame.Layers, frame.Keyframes, true) { BorderWidth = geometry.BorderWidth };
            }, "FilmStrip35mmFrame");
            return edit.Commit() ? result : null;
        }
        catch (Exception exception) when (IsRefusal(exception))
        {
            return null;
        }
    }

    /// <summary>
    /// Sets the picture on instant-photo paper: a warm-white matte around all four edges with the deeper
    /// bottom lip a print carries, and — when <paramref name="captionText"/> says something — the caption
    /// typeset as an editable text layer inside that lip.
    /// </summary>
    /// <param name="doc">Document to edit; the whole print lands on one undo step and inserts above every
    /// existing layer.</param>
    /// <param name="captionText">The line written on the lip; null or blank prints the paper alone. Longer
    /// than <see cref="MaxCaptionLength"/> characters, or copy that cannot fit the lip even at the smallest
    /// type, refuses the call.</param>
    /// <param name="startFrame">First frame the print is visible on; must be 0 or later.</param>
    /// <param name="endFrame">Frame the clip ends before, giving <c>[startFrame, endFrame)</c>; the span must
    /// be at least <see cref="MinimumClipFrames"/> frames and inside <see cref="ProjectTimeline.MaxFrames"/>.</param>
    /// <param name="borderFraction">The side border as a fraction of the shorter side,
    /// <see cref="MinBorderFraction"/> through <see cref="MaxBorderFraction"/>; the bottom lip follows it.</param>
    /// <returns>What was written, or <see langword="null"/> when the request was refused and the document
    /// was left untouched.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is null.</exception>
    public static FilmFrameResult? ApplyPolaroidPhotoFrame(
        EditorDocument doc,
        string? captionText,
        int startFrame,
        int endFrame,
        double borderFrac = DefaultBorderFraction)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!double.IsFinite(borderFrac) || borderFrac is < MinBorderFraction or > MaxBorderFraction) return null;
        if (!TryPlanWindow(doc, startFrame, endFrame, out var window)) return null;

        int width = doc.Snapshot.Manifest.Width, height = doc.Snapshot.Manifest.Height;
        var geometry = PolaroidGeometry(width, height, borderFrac);
        if (!geometry.IsUsable) return null;

        string caption = CleanText(captionText);
        if (caption.Length > MaxCaptionLength) return null;

        LayerTextStyle? captionStyle = null;
        SizeD captionBox = default;
        double captionLeft = 0, captionTop = 0;
        if (caption.Length > 0)
        {
            // The caption's box, padding included, has to live inside the lip; the type shrinks until it does.
            double lipHeight = geometry.LipHeight;
            double maxWidth = geometry.WindowWidth - 2;
            double maxHeight = lipHeight - 2;
            double preferred = Math.Clamp(lipHeight * CaptionSizeShare, MinFontSize, MaxFontSize);
            captionStyle = FitLine(caption, CaptionFace, TextAlignment.Center, preferred, maxWidth, maxHeight,
                CaptionInk, out captionBox);
            if (captionStyle is null) return null;
            captionLeft = (width - captionBox.Width) / 2;
            captionTop = geometry.LipTop + (lipHeight - captionBox.Height) / 2;
        }

        long paperPixels = (long)width * height;
        if (!HasRoom(doc, captionStyle is null ? 1 : 2) || !FitsBudget(doc, paperPixels)) return null;

        var surface = PolaroidSurface(geometry);
        FilmFrameResult? result = null;
        try
        {
            var edit = doc.PrepareAutomation(draft =>
            {
                if (!draft.SetAnimationSettings(window.Duration, window.Fps, window.Loop)) throw Refused();
                var frame = new FrameDraft(draft, window);
                var paper = frame.AddImage(surface, "Polaroid Paper Frame", PaperFrameRole, new PointD(0, 0));
                if (paper is null || !frame.Ok) throw Refused();

                if (captionStyle is { } captionLine)
                {
                    var text = frame.AddText(captionLine, "Polaroid Caption", CaptionRole,
                        new PointD(captionLeft, captionTop));
                    if (text is null) throw Refused();
                }

                if (!frame.Ok) throw Refused();
                draft.Snapshot.Manifest.ActiveLayerId = frame.Layers[^1].Id;
                result = new FilmFrameResult(FilmFrameStyle.PolaroidPhoto, window.Start, window.End, width, height,
                    frame.Layers, frame.Keyframes, true)
                {
                    BorderWidth = geometry.BorderWidth,
                    BottomBorder = geometry.BottomBorder,
                };
            }, "PolaroidPhotoFrame");
            return edit.Commit() ? result : null;
        }
        catch (Exception exception) when (IsRefusal(exception))
        {
            return null;
        }
    }

    /// <summary>
    /// Draws the recording finder over the frame: four corner brackets inset from the canvas edge, a
    /// center cross, an optional red REC dot and the label the dot announces, set as an editable text
    /// layer beside it.
    /// </summary>
    /// <param name="doc">Document to edit; the whole HUD lands on one undo step and inserts above every
    /// existing layer.</param>
    /// <param name="labelText">The label the finder announces, one through
    /// <see cref="MaxLabelLength"/> characters; blank or longer copy refuses the call.</param>
    /// <param name="startFrame">First frame the HUD is visible on; must be 0 or later.</param>
    /// <param name="endFrame">Frame the clip ends before, giving <c>[startFrame, endFrame)</c>; the span must
    /// be at least <see cref="MinimumClipFrames"/> frames and inside <see cref="ProjectTimeline.MaxFrames"/>.</param>
    /// <param name="showRecDot">Whether the red recording dot is drawn; the label follows it when it is.</param>
    /// <returns>What was written, or <see langword="null"/> when the request was refused and the document
    /// was left untouched.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is null.</exception>
    public static FilmFrameResult? ApplyCameraViewfinderHud(
        EditorDocument doc,
        string labelText,
        int startFrame,
        int endFrame,
        bool showRecDot = true)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!TryPlanWindow(doc, startFrame, endFrame, out var window)) return null;

        string label = CleanText(labelText);
        if (label.Length is 0 or > MaxLabelLength) return null;

        int width = doc.Snapshot.Manifest.Width, height = doc.Snapshot.Manifest.Height;
        var geometry = ViewfinderGeometry(width, height, showRecDot);
        if (!geometry.IsUsable) return null;

        double maxWidth = width - geometry.LabelLeft - geometry.Margin;
        double preferred = Math.Clamp(Math.Min(width, height) * HudLabelSizeFraction, MinFontSize, MaxFontSize);
        // The label is bound to a non-nullable local so the draft lambda below sees a type it can trust.
        if (FitLine(label, LabelFace, TextAlignment.Left, preferred, maxWidth,
            height - geometry.Margin * 2.0, HudInk, out var labelBox) is not { } labelStyle)
            return null;
        // The label's box carries the rasterizer's padding, so it is centered on the dot rather than
        // dropped at it, and kept inside the canvas when a small frame pushes the padding off the top.
        double labelTop = Math.Clamp(geometry.LabelCenterY - labelBox.Height / 2,
            geometry.Margin / 2.0, Math.Max(geometry.Margin / 2.0, height - labelBox.Height - geometry.Margin / 2.0));

        long hudPixels = (long)width * height;
        if (!HasRoom(doc, 2) || !FitsBudget(doc, hudPixels)) return null;

        var surface = ViewfinderSurface(geometry, showRecDot);
        FilmFrameResult? result = null;
        try
        {
            var edit = doc.PrepareAutomation(draft =>
            {
                if (!draft.SetAnimationSettings(window.Duration, window.Fps, window.Loop)) throw Refused();
                var frame = new FrameDraft(draft, window);
                var hud = frame.AddImage(surface, "Camera Viewfinder HUD", HudRole, new PointD(0, 0));
                if (hud is null || !frame.Ok) throw Refused();

                var text = frame.AddText(labelStyle, "Camera Label", LabelRole,
                    new PointD(geometry.LabelLeft, labelTop));
                if (text is null) throw Refused();

                if (!frame.Ok) throw Refused();
                draft.Snapshot.Manifest.ActiveLayerId = frame.Layers[^1].Id;
                result = new FilmFrameResult(FilmFrameStyle.CameraViewfinderHud, window.Start, window.End, width,
                    height, frame.Layers, frame.Keyframes, true);
            }, "CameraViewfinderHud");
            return edit.Commit() ? result : null;
        }
        catch (Exception exception) when (IsRefusal(exception))
        {
            return null;
        }
    }

    // --- Argument, timeline and budget guards ---

    /// <summary>
    /// The window a look occupies: its first visible frame, the frame it stops before, and the timeline it
    /// needs. <see cref="LastFrame"/> is the frame a clip's last visible pixel is on, which is never the
    /// exclusive end.
    /// </summary>
    private readonly record struct Window(int Start, int End, int Fps, int Duration, bool Loop)
    {
        /// <summary>How many frames the window holds.</summary>
        public int Span => End - Start;

        /// <summary>The last frame the window is visible on.</summary>
        public int LastFrame => End - 1;
    }

    /// <summary>
    /// Whether a window can hold a look at all: inside the timeline's frame ceiling and at least two frames
    /// long. The returned timeline is long enough to hold the window without shrinking the current one, and
    /// keeps the document's own rate and loop setting.
    /// </summary>
    private static bool TryPlanWindow(EditorDocument doc, int startFrame, int endFrame, out Window window)
    {
        window = default;
        if (startFrame < 0 || endFrame > ProjectTimeline.MaxFrames
            || endFrame < startFrame + (long)MinimumClipFrames)
            return false;
        var timeline = doc.Snapshot.Manifest.Timeline;
        int fps = timeline is { FramesPerSecond: >= 1 and <= 120 } ? timeline.FramesPerSecond : DefaultFramesPerSecond;
        int duration = Math.Max(timeline?.DurationFrames ?? DefaultTimelineFrames, endFrame);
        if (duration is < 1 or > ProjectTimeline.MaxFrames) return false;
        window = new Window(startFrame, endFrame, fps, duration, timeline?.Loop ?? true);
        return true;
    }

    /// <summary>The uniform exception that aborts a draft for a request the library refuses.</summary>
    private static InvalidOperationException Refused() =>
        new("The frame cannot be authored on this document.");

    private static bool IsRefusal(Exception exception) =>
        exception is InvalidOperationException or ArgumentException or ProjectFormatException;

    /// <summary>Whether the document has room for <paramref name="layers"/> more layers.</summary>
    private static bool HasRoom(EditorDocument doc, int layers) =>
        doc.Snapshot.Manifest.Layers.Count + (long)layers <= Limits.MaxLayers;

    /// <summary>Pixels the snapshot already holds, counted the way the automation draft counts them.</summary>
    private static long Pixels(ProjectSnapshot snapshot)
    {
        long used = 0;
        foreach (var image in snapshot.Images.Values) used += image.PixelCount;
        foreach (var mask in snapshot.Masks.Values) used += (long)mask.Width * mask.Height;
        return used;
    }

    /// <summary>
    /// True when <paramref name="pixels"/> still fit the per-surface limit and the document pixel budget.
    /// Generating pixels the draft would reject afterwards is the one failure path this library must never
    /// take, so every surface is measured before it is allocated.
    /// </summary>
    private static bool FitsBudget(EditorDocument doc, long pixels) =>
        pixels >= 0 && pixels <= Limits.MaxSurfacePixels && pixels <= Limits.DocumentPixelBudget - Pixels(doc.Snapshot);

    // --- Automation draft ---

    /// <summary>
    /// Authors one look inside the automation fork and collects what it wrote. Every layer it publishes is
    /// clipped on the window in one place, so a look cannot forget the clip and the undo step the caller
    /// commits stays the only history entry.
    /// </summary>
    private sealed class FrameDraft
    {
        private readonly EditorDocument draft;
        private readonly Window window;

        public FrameDraft(EditorDocument draft, in Window window)
        {
            this.draft = draft;
            this.window = window;
        }

        /// <summary>Every published layer, bottom to top in draw order.</summary>
        public List<FilmFrameLayer> Layers { get; } = [];

        /// <summary>How many keys the look wrote.</summary>
        public int Keyframes { get; private set; }

        /// <summary>False once any layer the design needs could not be authored.</summary>
        public bool Ok { get; private set; } = true;

        /// <summary>
        /// Adds one generated raster at the box origin a look solved for. The layer is clipped and recorded
        /// here, so a caller only has to add any keys it wants on top of the clip.
        /// </summary>
        public ProjectLayerRecord? AddImage(Surface surface, string name, string role, PointD origin)
        {
            if (!double.IsFinite(origin.X) || !double.IsFinite(origin.Y))
            {
                Ok = false;
                return null;
            }
            // With no active layer every new layer appends at the end of the drawing order, so the look
            // lands above the whole composite instead of inside whatever is selected.
            draft.Snapshot.Manifest.ActiveLayerId = null;
            var layer = draft.ImportImage(surface, name);
            layer.Name = name;
            layer.Transform = new LayerTransform
            {
                Origin = origin,
                Size = new SizeD(surface.Width, surface.Height),
            };
            SetClip(layer);
            return Record(layer, role) ? layer : null;
        }

        /// <summary>Adds one measured line of copy at the box origin a look solved for.</summary>
        public ProjectLayerRecord? AddText(LayerTextStyle style, string name, string role, PointD origin)
        {
            if (!double.IsFinite(origin.X) || !double.IsFinite(origin.Y))
            {
                Ok = false;
                return null;
            }
            draft.Snapshot.Manifest.ActiveLayerId = null;
            var layer = draft.AddTextLayer(style, origin);
            if (layer is null)
            {
                Ok = false;
                return null;
            }
            layer.Name = name;
            SetClip(layer);
            return Record(layer, role) ? layer : null;
        }

        /// <summary>Clips a layer on the window, so no frame outside it can show the look.</summary>
        public void SetClip(ProjectLayerRecord layer)
        {
            if (!draft.SetAnimationClip(layer.Id, window.Start, window.End)) Ok = false;
        }

        /// <summary>Records the box a published layer occupies, so a caller can report the layout.</summary>
        public bool Record(ProjectLayerRecord layer, string role)
        {
            var transform = layer.Transform;
            Layers.Add(new FilmFrameLayer(layer.Id, role, layer.Name, transform.Origin.X, transform.Origin.Y,
                transform.Size.Width, transform.Size.Height));
            return true;
        }

        /// <summary>Writes keys for one layer on one frame, counting the ones the document accepted.</summary>
        public void Key(Guid layerId, int frame, params (AnimationProperty Property, double Value)[] values)
        {
            var dictionary = new Dictionary<AnimationProperty, double>(values.Length);
            foreach (var (property, value) in values) dictionary[property] = value;
            if (dictionary.Count == 0) return;
            if (draft.SetAnimationKeys(layerId, frame, dictionary, Smooth)) Keyframes += dictionary.Count;
            else Ok = false;
        }
    }

    // --- Generated surfaces ---

    /// <summary>A straight sRGB ink with no alpha of its own: a layer's transparency is its opacity.</summary>
    private readonly record struct Ink(double Red, double Green, double Blue);

    /// <summary>
    /// One scope band: an opaque black rectangle <paramref name="width"/> by <paramref name="bar"/>. It is
    /// flat black at full alpha, so scaling it vertically while it opens can only move an edge, never
    /// change a pixel's color.
    /// </summary>
    private static Surface LetterboxBarSurface(int width, int bar)
    {
        var surface = new Surface(width, bar);
        for (int index = 3; index < surface.Pixels.Length; index += 4) surface.Pixels[index] = 255;
        return surface;
    }

    /// <summary>
    /// The 35 mm frame: the border drawn in the film base color with a lighter rule on its inner edge, the
    /// picture window cleared to transparency, and one column of perforations punched through on each side
    /// so the shot behind them shows.
    /// </summary>
    private static Surface FilmStripSurface(in FilmStripFrameGeometry geometry, in Ink frame)
    {
        var surface = new Surface(geometry.CanvasWidth, geometry.CanvasHeight);
        int width = surface.Width;
        int rule = Math.Max(1, (int)Math.Round(geometry.BorderWidth * InnerRuleShare, MidpointRounding.AwayFromZero));
        var edge = Lightened(frame, InnerRuleLightening);
        int windowRight = geometry.WindowX + geometry.WindowWidth;
        int windowBottom = geometry.WindowY + geometry.WindowHeight;

        for (int y = 0; y < surface.Height; y++)
        {
            int row = y * surface.Stride;
            for (int x = 0; x < width; x++)
            {
                // The window is the picture: the border never paints over it.
                bool outside = x < geometry.WindowX || x >= windowRight || y < geometry.WindowY || y >= windowBottom;
                if (!outside) continue;
                int index = row + x * 4;
                double distance = DistanceToRect(x + .5, y + .5, geometry.WindowX, geometry.WindowY, windowRight, windowBottom);
                WritePixel(surface, index, distance <= rule ? edge : frame, 1);
            }
        }

        // The perforations win over the border and over its rule: a hole is punched through everything.
        double corner = Math.Max(1, geometry.BorderWidth * SprocketCornerShare);
        for (int hole = 0; hole < geometry.SprocketCount; hole++)
        {
            double centerY = geometry.SprocketCenterY(hole);
            Punch(surface, geometry.LeftSprocketCenterX, centerY, geometry.SprocketWidth, geometry.SprocketHeight, corner);
            Punch(surface, geometry.RightSprocketCenterX, centerY, geometry.SprocketWidth, geometry.SprocketHeight, corner);
        }
        return surface;
    }

    /// <summary>
    /// The instant print: warm-white paper over the whole canvas with the picture window cleared to
    /// transparency, and a softened print edge drawn just outside that window where the emulsion sat on
    /// the stock.
    /// </summary>
    private static Surface PolaroidSurface(in PolaroidFrameGeometry geometry)
    {
        var surface = new Surface(geometry.CanvasWidth, geometry.CanvasHeight);
        int windowRight = geometry.WindowX + geometry.WindowWidth;
        int windowBottom = geometry.WindowY + geometry.WindowHeight;
        var edge = Darkened(Paper, PrintEdgeDarkening);

        for (int y = 0; y < surface.Height; y++)
        {
            int row = y * surface.Stride;
            for (int x = 0; x < surface.Width; x++)
            {
                bool outside = x < geometry.WindowX || x >= windowRight || y < geometry.WindowY || y >= windowBottom;
                if (!outside) continue;
                int index = row + x * 4;
                double distance = DistanceToRect(x + .5, y + .5, geometry.WindowX, geometry.WindowY, windowRight, windowBottom);
                WritePixel(surface, index, distance <= PrintEdgeWidth ? edge : Paper, 1);
            }
        }
        return surface;
    }

    /// <summary>
    /// The recording finder: four corner brackets, a center cross and — when asked for — the red REC dot,
    /// all drawn in white at <see cref="HudInkOpacity"/> so the picture still reads underneath. Everything
    /// else stays transparent, so the overlay never darkens a frame it covers.
    /// </summary>
    private static Surface ViewfinderSurface(in ViewfinderHudGeometry geometry, bool showRecDot)
    {
        var surface = new Surface(geometry.CanvasWidth, geometry.CanvasHeight);
        int width = surface.Width, height = surface.Height;
        double margin = geometry.Margin, stroke = geometry.Stroke, arm = geometry.ArmLength;

        // The four brackets, each an L of two arms anchored on its corner.
        PaintRect(surface, margin, margin, margin + arm, margin + stroke, HudInk, HudInkOpacity);
        PaintRect(surface, margin, margin, margin + stroke, margin + arm, HudInk, HudInkOpacity);
        PaintRect(surface, width - margin - arm, margin, width - margin, margin + stroke, HudInk, HudInkOpacity);
        PaintRect(surface, width - margin - stroke, margin, width - margin, margin + arm, HudInk, HudInkOpacity);
        PaintRect(surface, margin, height - margin - stroke, margin + arm, height - margin, HudInk, HudInkOpacity);
        PaintRect(surface, margin, height - margin - arm, margin + stroke, height - margin, HudInk, HudInkOpacity);
        PaintRect(surface, width - margin - arm, height - margin - stroke, width - margin, height - margin, HudInk,
            HudInkOpacity);
        PaintRect(surface, width - margin - stroke, height - margin - arm, width - margin, height - margin, HudInk,
            HudInkOpacity);

        // The center cross: the finder's aim, at the smallest size that still reads.
        double cross = Math.Max(3, Math.Min(width, height) * HudCrossFraction);
        double thickness = Math.Max(1, stroke * .75);
        double centerX = width / 2.0, centerY = height / 2.0;
        PaintRect(surface, centerX - cross, centerY - thickness / 2, centerX + cross, centerY + thickness / 2,
            HudInk, HudInkOpacity);
        PaintRect(surface, centerX - thickness / 2, centerY - cross, centerX + thickness / 2, centerY + cross,
            HudInk, HudInkOpacity);

        if (showRecDot) PaintDisc(surface, geometry.RecDotX, geometry.RecDotY, geometry.RecDotRadius, RecordInk);
        return surface;
    }

    // --- Pixel helpers ---

    /// <summary>Writes one premultiplied pixel from a straight color and a coverage, keeping color ≤ alpha.</summary>
    private static void WritePixel(Surface surface, int index, in Ink ink, double coverage)
    {
        int alpha = ToByte(coverage);
        if (alpha == 0)
        {
            surface.Pixels[index] = 0;
            surface.Pixels[index + 1] = 0;
            surface.Pixels[index + 2] = 0;
            surface.Pixels[index + 3] = 0;
            return;
        }
        surface.Pixels[index] = (byte)Math.Clamp(Math.Round(Math.Clamp(ink.Red, 0, 1) * alpha), 0, alpha);
        surface.Pixels[index + 1] = (byte)Math.Clamp(Math.Round(Math.Clamp(ink.Green, 0, 1) * alpha), 0, alpha);
        surface.Pixels[index + 2] = (byte)Math.Clamp(Math.Round(Math.Clamp(ink.Blue, 0, 1) * alpha), 0, alpha);
        surface.Pixels[index + 3] = (byte)alpha;
    }

    /// <summary>Source-over one premultiplied pixel, used where two marks of the same overlay overlap.</summary>
    private static void BlendPixel(Surface surface, int index, in Ink ink, double coverage)
    {
        int sourceAlpha = ToByte(coverage);
        if (sourceAlpha == 0) return;
        int keep = 255 - sourceAlpha;
        surface.Pixels[index] = (byte)Math.Clamp(
            Math.Round(Math.Clamp(ink.Red, 0, 1) * sourceAlpha) + surface.Pixels[index] * keep / 255, 0, 255);
        surface.Pixels[index + 1] = (byte)Math.Clamp(
            Math.Round(Math.Clamp(ink.Green, 0, 1) * sourceAlpha) + surface.Pixels[index + 1] * keep / 255, 0, 255);
        surface.Pixels[index + 2] = (byte)Math.Clamp(
            Math.Round(Math.Clamp(ink.Blue, 0, 1) * sourceAlpha) + surface.Pixels[index + 2] * keep / 255, 0, 255);
        surface.Pixels[index + 3] = (byte)Math.Clamp(sourceAlpha + surface.Pixels[index + 3] * keep / 255, 0, 255);
    }

    /// <summary>Punches a rounded opening through an already painted surface, feathering its edge by a pixel.</summary>
    private static void Punch(Surface surface, double centerX, double centerY, double holeWidth, double holeHeight,
        double corner)
    {
        double halfWidth = Math.Max(.5, holeWidth / 2), halfHeight = Math.Max(.5, holeHeight / 2);
        int left = Math.Max(0, (int)Math.Floor(centerX - halfWidth) - 1);
        int right = Math.Min(surface.Width - 1, (int)Math.Ceiling(centerX + halfWidth) + 1);
        int top = Math.Max(0, (int)Math.Floor(centerY - halfHeight) - 1);
        int bottom = Math.Min(surface.Height - 1, (int)Math.Ceiling(centerY + halfHeight) + 1);
        double radius = Math.Clamp(corner, 0, Math.Min(halfWidth, halfHeight));
        for (int y = top; y <= bottom; y++)
        {
            for (int x = left; x <= right; x++)
            {
                double coverage = RoundedRectCoverage(x + .5, y + .5, centerX - halfWidth, centerY - halfHeight,
                    centerX + halfWidth, centerY + halfHeight, radius);
                if (coverage <= 0) continue;
                int index = y * surface.Stride + x * 4;
                double keep = 1 - coverage;
                surface.Pixels[index] = (byte)Math.Round(surface.Pixels[index] * keep);
                surface.Pixels[index + 1] = (byte)Math.Round(surface.Pixels[index + 1] * keep);
                surface.Pixels[index + 2] = (byte)Math.Round(surface.Pixels[index + 2] * keep);
                surface.Pixels[index + 3] = (byte)Math.Round(surface.Pixels[index + 3] * keep);
            }
        }
    }

    /// <summary>Blends one axis-aligned rectangle into a surface, with a one-pixel antialiased edge.</summary>
    private static void PaintRect(Surface surface, double left, double top, double right, double bottom,
        in Ink ink, double opacity)
    {
        if (!double.IsFinite(left) || !double.IsFinite(top) || !double.IsFinite(right) || !double.IsFinite(bottom))
            return;
        int x0 = Math.Max(0, (int)Math.Floor(left) - 1), x1 = Math.Min(surface.Width - 1, (int)Math.Ceiling(right) + 1);
        int y0 = Math.Max(0, (int)Math.Floor(top) - 1), y1 = Math.Min(surface.Height - 1, (int)Math.Ceiling(bottom) + 1);
        for (int y = y0; y <= y1; y++)
        {
            for (int x = x0; x <= x1; x++)
            {
                double coverage = Math.Clamp(Math.Min(
                    Math.Min(x + .5 - left, right - (x + .5)),
                    Math.Min(y + .5 - top, bottom - (y + .5))) + .5, 0, 1);
                if (coverage <= 0) continue;
                BlendPixel(surface, y * surface.Stride + x * 4, ink, coverage * opacity);
            }
        }
    }

    /// <summary>Blends one disc into a surface at full strength, with a one-pixel antialiased edge.</summary>
    private static void PaintDisc(Surface surface, double centerX, double centerY, double radius, in Ink ink)
    {
        if (!double.IsFinite(centerX) || !double.IsFinite(centerY) || !(radius > 0)) return;
        int x0 = Math.Max(0, (int)Math.Floor(centerX - radius) - 1);
        int x1 = Math.Min(surface.Width - 1, (int)Math.Ceiling(centerX + radius) + 1);
        int y0 = Math.Max(0, (int)Math.Floor(centerY - radius) - 1);
        int y1 = Math.Min(surface.Height - 1, (int)Math.Ceiling(centerY + radius) + 1);
        for (int y = y0; y <= y1; y++)
        {
            for (int x = x0; x <= x1; x++)
            {
                double dx = x + .5 - centerX, dy = y + .5 - centerY;
                double coverage = Math.Clamp(radius + .5 - Math.Sqrt(dx * dx + dy * dy), 0, 1);
                if (coverage <= 0) continue;
                BlendPixel(surface, y * surface.Stride + x * 4, ink, coverage);
            }
        }
    }

    /// <summary>
    /// The distance from a pixel center to a rectangle: zero inside it and the straight-line distance
    /// outside, which is how both the film's inner rule and the print's edge find the band beside a window.
    /// </summary>
    private static double DistanceToRect(double x, double y, double left, double top, double right, double bottom)
    {
        double dx = Math.Max(Math.Max(left - x, x - right), 0);
        double dy = Math.Max(Math.Max(top - y, y - bottom), 0);
        return Math.Sqrt(dx * dx + dy * dy);
    }

    /// <summary>Coverage of a rounded rectangle at a pixel center, feathered by half a pixel.</summary>
    private static double RoundedRectCoverage(double x, double y, double left, double top, double right,
        double bottom, double radius)
    {
        double halfWidth = Math.Max(.5, (right - left) / 2), halfHeight = Math.Max(.5, (bottom - top) / 2);
        double centerX = (left + right) / 2, centerY = (top + bottom) / 2;
        double inner = Math.Clamp(radius, 0, Math.Min(halfWidth, halfHeight));
        double qx = Math.Abs(x - centerX) - (halfWidth - inner);
        double qy = Math.Abs(y - centerY) - (halfHeight - inner);
        double outside = Math.Sqrt(Math.Max(qx, 0) * Math.Max(qx, 0) + Math.Max(qy, 0) * Math.Max(qy, 0));
        double inside = Math.Min(Math.Max(qx, qy), 0);
        return Math.Clamp(.5 - (outside + inside - inner), 0, 1);
    }

    /// <summary>One byte from a 0-1 value, rounded the way the rest of the compositor rounds.</summary>
    private static byte ToByte(double value) =>
        (byte)Math.Clamp(Math.Round(Math.Clamp(value, 0, 1) * 255, MidpointRounding.AwayFromZero), 0, 255);

    /// <summary>The ink lightened toward white by <paramref name="amount"/>.</summary>
    private static Ink Lightened(in Ink ink, double amount) => new(
        ink.Red + (1 - ink.Red) * Math.Clamp(amount, 0, 1),
        ink.Green + (1 - ink.Green) * Math.Clamp(amount, 0, 1),
        ink.Blue + (1 - ink.Blue) * Math.Clamp(amount, 0, 1));

    /// <summary>The ink darkened toward black by <paramref name="amount"/>.</summary>
    private static Ink Darkened(in Ink ink, double amount) => new(
        ink.Red * (1 - Math.Clamp(amount, 0, 1)),
        ink.Green * (1 - Math.Clamp(amount, 0, 1)),
        ink.Blue * (1 - Math.Clamp(amount, 0, 1)));

    // --- Type ---

    /// <summary>
    /// Fits one line of copy into the column it has to live in: the type is measured with the same
    /// <see cref="TextRasterizer"/> the layer will be rasterized by and shrunk until both the width and the
    /// height fit, so the box a look places is the box the editor shows. Null when the copy cannot fit even
    /// at the smallest type the look allows.
    /// </summary>
    private static LayerTextStyle? FitLine(string text, string fontName, TextAlignment alignment,
        double preferredSize, double maxWidth, double maxHeight, in Ink ink, out SizeD box)
    {
        box = default;
        if (!double.IsFinite(maxWidth) || !double.IsFinite(maxHeight)
            || maxWidth < MinimumTextWidth || maxHeight < MinFontSize)
            return null;
        double size = Math.Clamp(preferredSize, MinFontSize, MaxFontSize);
        for (int attempt = 0; attempt <= MaxFitAttempts; attempt++)
        {
            var candidate = Style(text, fontName, size, alignment, ink);
            if (!TryMeasure(candidate, out var measured)) return null;
            if (measured.Width <= maxWidth + .5 && measured.Height <= maxHeight + .5)
            {
                box = measured;
                return candidate;
            }
            if (size <= MinFontSize + .01) return null;
            // The box is its ink plus the rasterizer's fixed padding, so the step is solved against that
            // model: only the ink shrinks, and the padding stays whatever it is.
            double ratio = Math.Min(maxWidth / Math.Max(1, measured.Width), maxHeight / Math.Max(1, measured.Height));
            size = Math.Max(MinFontSize, Math.Min(size * .94, size * ratio * .98));
        }
        return null;
    }

    /// <summary>The style a look's line rasterizes from.</summary>
    private static LayerTextStyle Style(string content, string fontName, double size, TextAlignment alignment,
        in Ink ink) => new()
    {
        Content = content,
        FontName = fontName,
        FontSize = size,
        Tracking = 0,
        Leading = 0,
        Alignment = alignment,
        Red = ink.Red,
        Green = ink.Green,
        Blue = ink.Blue,
    };

    /// <summary>
    /// Measures a style exactly the way the rasterizer will, so a look learns its box before a layer exists.
    /// False for a style the format would refuse or a box that cannot be rasterized.
    /// </summary>
    private static bool TryMeasure(LayerTextStyle style, out SizeD box)
    {
        box = default;
        SizeD measured;
        try
        {
            measured = TextRasterizer.TextBoxSize(style);
        }
        catch (ProjectFormatException)
        {
            return false;
        }
        if (!(measured.Width >= 1) || !(measured.Height >= 1)) return false;
        if (measured.Width > Limits.MaxSide || measured.Height > Limits.MaxSide) return false;
        if (measured.Width * measured.Height > Limits.MaxSurfacePixels) return false;
        box = measured;
        return true;
    }

    /// <summary>Folds copy onto single-spaced text: runs of whitespace become one space.</summary>
    private static string CleanText(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        string[] words = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return words.Length == 0 ? "" : string.Join(" ", words);
    }

    // --- Colors and names ---

    /// <summary>Reads an optional [red, green, blue] ink; unusable channels fall back per channel.</summary>
    private static Ink ReadInk(ColorRgba? color, in Ink fallback) => color is { } value
        ? new Ink(Channel(value.Red, fallback.Red), Channel(value.Green, fallback.Green),
            Channel(value.Blue, fallback.Blue))
        : new Ink(fallback.Red, fallback.Green, fallback.Blue);

    private static double Channel(double value, double fallback) =>
        double.IsFinite(value) ? Math.Clamp(value, 0, 1) : fallback;

    /// <summary>The hand-typed names a style also answers to, already compacted.</summary>
    private static string[] Aliases(FilmFrameStyle style) => style switch
    {
        FilmFrameStyle.FilmStrip35mm => ["filmstrip", "filmstrip35mm", "35mm", "film", "sprockets", "perforations"],
        FilmFrameStyle.PolaroidPhoto => ["polaroid", "instant", "instantphoto", "photo", "print"],
        FilmFrameStyle.CameraViewfinderHud => ["viewfinder", "hud", "camera", "finder", "rec", "recording"],
        _ => ["letterbox", "scope", "239", "cinemascope", "widescreen", "bars"],
    };

    /// <summary>Letters and digits only, folded to lower case, so style spellings compare loosely.</summary>
    private static string Compact(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var builder = new System.Text.StringBuilder(text.Length);
        foreach (char character in text)
        {
            if (!char.IsLetterOrDigit(character)) continue;
            builder.Append(char.ToLowerInvariant(character));
        }
        return builder.ToString();
    }
}
