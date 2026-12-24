namespace Compositor.Core;

/// <summary>The four high-click thumbnail and poster templates <see cref="ThumbnailPosterLibrary"/> typesets.</summary>
public enum ThumbnailPosterTemplate
{
    /// <summary>
    /// The impact cover: one enormous headline over an accent bar, with an optional kicker above it and
    /// an ink outline that keeps the word readable on any picture.
    /// </summary>
    ImpactBoldCover,

    /// <summary>
    /// The showdown cover: a red plate and a blue plate flanking a centered VS disc, with one label
    /// typeset on each side — the left-versus-right framing every reaction and comparison video uses.
    /// </summary>
    ShowdownVsCover,

    /// <summary>
    /// The editorial cover: a paper band carrying a wide-tracked masthead, a hairline rule and an issue
    /// tag above, and the feature title set on a paper panel at the foot of the frame.
    /// </summary>
    MagazineEditorialCover,

    /// <summary>
    /// The neon warning frame: four bars boxing the frame in a hot neon color, a badge pill under the top
    /// bar, and a title outlined in the same neon underneath.
    /// </summary>
    NeonShockFrameCover,
}

/// <summary>
/// One layer a poster authored: the role it plays in the design and the box it occupies, so a caller can
/// report or inspect the layout without walking the timeline. <see cref="Role"/> is the library's own
/// name for the part (<c>headline</c>, <c>accentBar</c>, <c>leftPlate</c>, <c>vs</c>, <c>masthead</c>,
/// <c>frameTop</c>, ...); <see cref="Name"/> is the layer name the editor shows.
/// </summary>
public sealed record ThumbnailPosterLayer(Guid Id, string Role, string Name, double X, double Y, double Width, double Height);

/// <summary>
/// What one <see cref="ThumbnailPosterLibrary"/> call wrote, for an MCP caller or a test that has to
/// describe the result without walking the timeline itself. <see cref="StartFrame"/> is the first authored
/// frame, inclusive, and <see cref="EndFrame"/> is exclusive.
/// </summary>
public sealed record ThumbnailPosterResult(
    ThumbnailPosterTemplate Template, int StartFrame, int EndFrame, int LayerCount, int KeyframeCount,
    IReadOnlyList<Guid> LayerIds)
{
    /// <summary>How many frames the authored window holds.</summary>
    public int FrameCount => EndFrame - StartFrame;

    /// <summary>The template's advertised name, spelled the way the MCP tool accepts it.</summary>
    public string TemplateName => ThumbnailPosterLibrary.TemplateName(Template);

    /// <summary>Every authored layer, bottom to top in draw order.</summary>
    public IReadOnlyList<ThumbnailPosterLayer> Layers { get; init; } = [];

    /// <summary>The canvas width the layout was solved against.</summary>
    public double CanvasWidth { get; init; }

    /// <summary>The canvas height the layout was solved against.</summary>
    public double CanvasHeight { get; init; }

    /// <summary>The canvas ratio the layout was solved against: width over height.</summary>
    public double CanvasAspect => CanvasHeight <= 0 ? 0 : CanvasWidth / CanvasHeight;
}

/// <summary>
/// Native, dependency-free thumbnail and poster typesetting: four covers that a Bilibili or YouTube
/// upload can use unchanged, each built from ordinary editable layers and published as exactly one undo
/// step.
/// <para>
/// <see cref="ApplyImpactBoldCover"/> sets an enormous Impact headline, optionally with a quieter kicker
/// above it, over an accent bar that anchors the type, and clips an <see cref="AdjustmentKind.InkOutline"/>
/// to the word so it stays readable on a bright or a busy frame.
/// <see cref="ApplyShowdownVsCover"/> washes the two halves of the frame in the versus colors, typesets one
/// label inside each half, and drops a VS badge on the seam — the left-versus-right framing reaction and
/// comparison videos use.
/// <see cref="ApplyMagazineEditorialCover"/> is the minimal editorial cover: a paper band across the top
/// with a widely tracked masthead and an issue tag under a hairline rule, and the feature title set left on
/// a paper panel at the foot of the frame.
/// <see cref="ApplyNeonShockFrameCover"/> boxes the frame in four neon bars, sets a badge pill under the top
/// bar and outlines the title in the same neon, so a warning reads before the picture does.
/// </para>
/// <para>
/// Every template is solved against the canvas, not against fixed pixels: margins, type sizes, rules and
/// bars are fractions of the shorter side, copy is measured with <see cref="TextRasterizer"/> and shrunk or
/// wrapped until it fits the column it has to live in, and every layer's box is clamped inside the frame.
/// The same call therefore reads the same on a 320×180 thumbnail, on a 1280×720 video frame and on a
/// 1080×1920 Story — the portrait layouts wrap onto more lines and the showdown plates grow vertically.
/// </para>
/// <para>
/// Each layer's clip is closed through <see cref="EditorDocument.SetAnimationClip"/> on exactly the frames
/// it is visible on, and every authored key lands inside that clip, so no frame before or after the window
/// changes and nothing can bleed into a neighboring shot. The whole cover publishes as one undoable step
/// through <see cref="EditorDocument.PrepareAutomation"/>: a refused request writes nothing and leaves no
/// history entry, and the same arguments always re-author the same layout.
/// </para>
/// </summary>
public static class ThumbnailPosterLibrary
{
    /// <summary>Shortest window a cover can occupy: a clip needs at least two frames.</summary>
    public const int MinimumClipFrames = 2;

    /// <summary>Frame rate assumed when the document has no timeline yet.</summary>
    public const int DefaultFramesPerSecond = 30;

    /// <summary>Timeline length assumed when the document has no timeline yet, in frames.</summary>
    public const int DefaultTimelineFrames = 120;

    /// <summary>Longest line of copy accepted, in UTF-16 units; longer copy is refused.</summary>
    public const int MaxTextLength = 200;

    /// <summary>The accent the impact cover uses when the caller names no color: thumbnail yellow.</summary>
    public static readonly ColorRgba DefaultAccentColor = new(1.0, .82, .10);

    /// <summary>The left-hand wash the showdown cover uses when the caller names no color: hot red.</summary>
    public static readonly ColorRgba DefaultLeftColor = new(.90, .17, .16);

    /// <summary>The right-hand wash the showdown cover uses when the caller names no color: cobalt blue.</summary>
    public static readonly ColorRgba DefaultRightColor = new(.13, .47, .93);

    /// <summary>The frame color the neon cover uses when the caller names no color: electric cyan.</summary>
    public static readonly ColorRgba DefaultFrameColor = new(.16, .93, 1.0);

    /// <summary>The display face the covers set their loud words in.</summary>
    private const string DisplayFace = "Impact";

    /// <summary>The UI face the covers set their quieter lines in.</summary>
    private const string TextFace = "Segoe UI";

    /// <summary>The serif face the editorial cover sets its masthead and feature title in.</summary>
    private const string EditorialFace = "Georgia";

    /// <summary>Smallest type a cover shrinks to before the request is refused.</summary>
    private const double MinFontSize = 8;

    /// <summary>Largest type the text format accepts, which also bounds what a caller may ask for.</summary>
    private const double MaxFontSize = 2_000;

    /// <summary>
    /// Narrowest column, in document pixels, copy is laid into. A text box is inset by the rasterizer's own
    /// padding on both sides and carries a caret's width, so a narrower column could never hold a letter.
    /// </summary>
    private const double MinimumTextWidth = 32;

    /// <summary>Smallest plate a showdown cover draws; a narrower plate could not hold a letter.</summary>
    private const double MinimumPlateSize = 24;

    /// <summary>
    /// Most times a fitted line is re-measured smaller before the request is refused. A proportional step
    /// converges geometrically, and the padding and caret a text box adds do not shrink with the type, so a
    /// line that only just fits needs a few passes to settle inside the width it was given.
    /// </summary>
    private const int MaxFitAttempts = 12;

    /// <summary>Longest fade written at either end of a cover, in frames.</summary>
    private const int MaxFadeFrames = 12;

    /// <summary>Longest entrance pop written for a cover's primary line, in frames.</summary>
    private const int MaxPopFrames = 10;

    /// <summary>The interpolation that eases, which is what a fade or a pop needs.</summary>
    private const string Smooth = "smooth";

    /// <summary>The poster inks the covers share, so one look's white is every look's white.</summary>
    private static readonly PosterInk Paper = new(1, 1, 1);

    /// <summary>A near-black the outline uses to cut a bright word out of a bright picture.</summary>
    private static readonly PosterInk InkBlack = new(.03, .03, .05);

    /// <summary>The editorial cover's ink: warm black, as a magazine sets its masthead.</summary>
    private static readonly PosterInk EditorialInk = new(.06, .06, .07);

    /// <summary>The editorial cover's small caps gray, for the issue tag.</summary>
    private static readonly PosterInk EditorialMuted = new(.30, .29, .28);

    /// <summary>The editorial cover's paper, used at a slight transparency so the shot still shows through.</summary>
    private static readonly PosterInk EditorialPaper = new(.97, .96, .93);

    /// <summary>A slightly cool off-white, for the impact cover's kicker.</summary>
    private static readonly PosterInk KickerPaper = new(.93, .94, .96);

    // ---- impact bold cover ----

    /// <summary>
    /// Sets the high-contrast impact cover: the headline as large as the canvas allows, an accent bar under
    /// it, an optional kicker above it, and an ink outline clipped to the headline so the word reads on any
    /// picture. The headline is wrapped onto up to three lines (four on a portrait canvas) and shrunk until
    /// it fits the margin, so a long title still lands inside the frame instead of running off it.
    /// </summary>
    /// <param name="doc">The live document to author into.</param>
    /// <param name="headline">The cover's loud line; blank copy is refused.</param>
    /// <param name="subHeadline">The quieter kicker set above the headline; blank or null omits it.</param>
    /// <param name="startFrame">First frame the cover is visible on, inclusive.</param>
    /// <param name="endFrame">First frame it is not visible on, exclusive.</param>
    /// <param name="accentColor">The bar's color; null keeps <see cref="DefaultAccentColor"/>. Alpha is ignored, because a shape layer's transparency is its opacity.</param>
    /// <returns>What was written, or <see langword="null"/> when the request was refused and the document was left untouched.</returns>
    public static ThumbnailPosterResult? ApplyImpactBoldCover(EditorDocument doc, string headline, string? subHeadline,
        int startFrame, int endFrame, ColorRgba? accentColor = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        string title = CleanText(headline);
        string kicker = CleanText(subHeadline);
        if (title.Length is 0 or > MaxTextLength || kicker.Length > MaxTextLength) return null;
        if (!TryPlanWindow(doc, startFrame, endFrame, out var window)) return null;

        var canvas = new PosterCanvas(doc.Snapshot.Manifest.Width, doc.Snapshot.Manifest.Height);
        double inset = canvas.Scaled(.05, 6, 140);
        double width = canvas.Width - 2 * inset;
        if (width < MinimumTextWidth) return null;

        var accent = ReadInk(accentColor, DefaultAccentColor);
        int titleLines = canvas.IsLandscape ? 3 : 4;
        if (!TryFitCopy(title, DisplayFace, 2, TextAlignment.Center, canvas.Scaled(.22, 18, 480), width, titleLines,
                Paper, out var headlineCopy))
            return null;

        // The bar is a fraction of the word it underlines, and never wider than the word itself.
        double barHeight = Math.Clamp(canvas.MinSide * .014, 2, 20);
        double barWidth = Math.Clamp(headlineCopy.Box.Width * .62, 8, Math.Max(8, headlineCopy.Box.Width));

        PosterCopy? kickerCopy = null;
        if (kicker.Length > 0)
        {
            if (!TryFitCopy(kicker, TextFace, 4, TextAlignment.Center, canvas.Scaled(.045, 10, 110), width, 2,
                    KickerPaper, out var fitted))
                return null;
            kickerCopy = fitted;
        }

        double barGap = canvas.Scaled(.035, 4, 44);
        double kickerGap = canvas.Scaled(.028, 4, 36);
        double blockHeight = (kickerCopy is { } stacked ? stacked.Box.Height + kickerGap : 0)
            + headlineCopy.Box.Height + barGap + barHeight;
        double lowest = Math.Max(inset, canvas.Height - inset - blockHeight);
        double top = Math.Clamp(canvas.Height / 2 - blockHeight / 2, Math.Min(inset, lowest), lowest);
        double centerX = canvas.Width / 2;
        double headlineTop = top + (kickerCopy is { } above ? above.Box.Height + kickerGap : 0);
        double barTop = headlineTop + headlineCopy.Box.Height + barGap;

        int layerCount = kickerCopy is null ? 3 : 4;
        long pixels = SurfacePixels(headlineCopy.Box)
            + (kickerCopy is { } measured ? SurfacePixels(measured.Box) : 0)
            + (long)Math.Ceiling(barWidth) * (long)Math.Ceiling(barHeight);
        if (!HasRoom(doc, layerCount) || !FitsBudget(doc, pixels)) return null;

        List<ThumbnailPosterLayer>? layers = null;
        int keyframes = 0;
        bool ok = true;
        var edit = doc.PrepareAutomation(draft =>
        {
            if (!draft.SetAnimationSettings(window.Duration, window.Fps, window.Loop))
            {
                ok = false;
                return;
            }

            // The cover stacks over everything already in the document.
            draft.Snapshot.Manifest.ActiveLayerId = null;
            var poster = new PosterDraft(draft, window);

            poster.AddShape(ShapeKind.Rectangle, accent, barHeight / 2, centerX - barWidth / 2, barTop, barWidth,
                barHeight, "Cover Accent Bar", "accentBar");
            var headlineLayer = poster.AddText(headlineCopy, "Cover Headline", centerX - headlineCopy.Box.Width / 2,
                headlineTop, "headline");
            if (headlineLayer is null)
            {
                ok = false;
                return;
            }
            poster.Pop(headlineLayer.Id);
            poster.AddOutline(headlineLayer.Id, Math.Clamp(canvas.MinSide * .012, 2, 22), .08, InkBlack,
                "Headline Ink Outline", "headlineOutline");
            if (kickerCopy is { } kick)
                poster.AddText(kick, "Cover Kicker", centerX - kick.Box.Width / 2, top, "kicker", .9);
            if (!poster.Ok)
            {
                ok = false;
                return;
            }

            // Keep the line the viewer reads selected rather than the bar or the outline under it.
            draft.Snapshot.Manifest.ActiveLayerId = headlineLayer.Id;
            layers = poster.Layers;
            keyframes = poster.Keyframes;
        }, "ImpactBoldCover");

        return ok && edit.Commit()
            ? Result(ThumbnailPosterTemplate.ImpactBoldCover, window, layers, keyframes, canvas)
            : null;
    }

    // ---- showdown VS cover ----

    /// <summary>
    /// Sets the left-versus-right showdown cover: two half-frame washes in the versus colors, one label
    /// typeset inside each half on the side away from the seam, and a VS badge on the seam itself. The
    /// plates are translucent, so each side's shot still reads through its color, and the labels are sized
    /// to the column left between the margin and the badge instead of to the plate, which is what keeps the
    /// two sides from colliding in the middle of the frame.
    /// </summary>
    /// <param name="doc">The live document to author into.</param>
    /// <param name="leftLabel">The name on the left of the seam; blank copy is refused.</param>
    /// <param name="rightLabel">The name on the right of the seam; blank copy is refused.</param>
    /// <param name="startFrame">First frame the cover is visible on, inclusive.</param>
    /// <param name="endFrame">First frame it is not visible on, exclusive.</param>
    /// <param name="leftColor">The left wash's color; null keeps <see cref="DefaultLeftColor"/>.</param>
    /// <param name="rightColor">The right wash's color; null keeps <see cref="DefaultRightColor"/>.</param>
    /// <returns>What was written, or <see langword="null"/> when the request was refused and the document was left untouched.</returns>
    public static ThumbnailPosterResult? ApplyShowdownVsCover(EditorDocument doc, string leftLabel, string rightLabel,
        int startFrame, int endFrame, ColorRgba? leftColor = null, ColorRgba? rightColor = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        string left = CleanText(leftLabel);
        string right = CleanText(rightLabel);
        if (left.Length is 0 or > MaxTextLength || right.Length is 0 or > MaxTextLength) return null;
        if (!TryPlanWindow(doc, startFrame, endFrame, out var window)) return null;

        var canvas = new PosterCanvas(doc.Snapshot.Manifest.Width, doc.Snapshot.Manifest.Height);
        double inset = canvas.Scaled(.05, 6, 140);
        double divider = canvas.Scaled(.03, 4, 56);
        double plateWidth = (canvas.Width - 2 * inset - divider) / 2;
        double plateHeight = canvas.Height - 2 * inset;
        if (plateWidth < MinimumPlateSize || plateHeight < MinimumPlateSize) return null;

        double radius = canvas.Scaled(.022, 0, 48);
        double platePad = Math.Clamp(plateWidth * .08, 6, 80);
        double innerGap = canvas.Scaled(.015, 2, 24);
        double disc = Math.Clamp(Math.Min(canvas.MinSide * .30, plateWidth * .62), 24, 420);
        double columnLeft = inset + platePad;
        double columnRight = canvas.Width / 2 - disc / 2 - innerGap;
        double columnWidth = columnRight - columnLeft;
        if (columnWidth < MinimumTextWidth) return null;

        int labelLines = plateHeight >= plateWidth ? 3 : 2;
        if (!TryFitCopy(left, DisplayFace, 2, TextAlignment.Center, canvas.Scaled(.13, 12, 280), columnWidth,
                labelLines, Paper, out var leftCopy))
            return null;
        if (!TryFitCopy(right, DisplayFace, 2, TextAlignment.Center, canvas.Scaled(.13, 12, 280), columnWidth,
                labelLines, Paper, out var rightCopy))
            return null;
        if (!TryFitCopy("VS", DisplayFace, 2, TextAlignment.Center, disc * .46, disc * .78, 1, Paper,
                out var versusCopy))
            return null;

        double plateTop = inset;
        double leftPlateX = inset;
        double rightPlateX = canvas.Width - inset - plateWidth;
        double leftCenterX = columnLeft + columnWidth / 2;
        double rightCenterX = canvas.Width - leftCenterX;
        double labelCenterY = canvas.Height / 2;
        double discLeft = canvas.Width / 2 - disc / 2;
        double discTop = canvas.Height / 2 - disc / 2;
        var leftInk = ReadInk(leftColor, DefaultLeftColor);
        var rightInk = ReadInk(rightColor, DefaultRightColor);

        long pixels = 2 * ((long)Math.Ceiling(plateWidth) * (long)Math.Ceiling(plateHeight))
            + SurfacePixels(leftCopy.Box) + SurfacePixels(rightCopy.Box) + SurfacePixels(versusCopy.Box)
            + (long)Math.Ceiling(disc) * (long)Math.Ceiling(disc);
        if (!HasRoom(doc, 9) || !FitsBudget(doc, pixels)) return null;

        List<ThumbnailPosterLayer>? layers = null;
        int keyframes = 0;
        bool ok = true;
        var edit = doc.PrepareAutomation(draft =>
        {
            if (!draft.SetAnimationSettings(window.Duration, window.Fps, window.Loop))
            {
                ok = false;
                return;
            }

            draft.Snapshot.Manifest.ActiveLayerId = null;
            var poster = new PosterDraft(draft, window);

            poster.AddShape(ShapeKind.Rectangle, leftInk, radius, leftPlateX, plateTop, plateWidth, plateHeight,
                "Left Versus Wash", "leftPlate", VersusWashOpacity);
            poster.AddShape(ShapeKind.Rectangle, rightInk, radius, rightPlateX, plateTop, plateWidth, plateHeight,
                "Right Versus Wash", "rightPlate", VersusWashOpacity);

            var leftLayer = poster.AddText(leftCopy, "Left Contender",
                leftCenterX - leftCopy.Box.Width / 2, labelCenterY - leftCopy.Box.Height / 2, "leftLabel");
            if (leftLayer is null)
            {
                ok = false;
                return;
            }
            poster.AddOutline(leftLayer.Id, canvas.Scaled(.009, 2, 18), .1, InkBlack, "Left Label Ink Outline",
                "leftOutline");

            var rightLayer = poster.AddText(rightCopy, "Right Contender",
                rightCenterX - rightCopy.Box.Width / 2, labelCenterY - rightCopy.Box.Height / 2, "rightLabel");
            if (rightLayer is null)
            {
                ok = false;
                return;
            }
            poster.AddOutline(rightLayer.Id, canvas.Scaled(.009, 2, 18), .1, InkBlack, "Right Label Ink Outline",
                "rightOutline");

            poster.AddShape(ShapeKind.Ellipse, InkBlack, 0, discLeft, discTop, disc, disc, "Versus Disc", "vsDisc",
                VersusDiscOpacity);
            var versusLayer = poster.AddText(versusCopy, "Versus Badge",
                canvas.Width / 2 - versusCopy.Box.Width / 2, canvas.Height / 2 - versusCopy.Box.Height / 2, "vs");
            if (versusLayer is null)
            {
                ok = false;
                return;
            }
            poster.Pop(versusLayer.Id, 1.14);
            poster.AddOutline(versusLayer.Id, canvas.Scaled(.010, 2, 20), .08, InkBlack, "Versus Ink Outline",
                "vsOutline");
            if (!poster.Ok)
            {
                ok = false;
                return;
            }

            draft.Snapshot.Manifest.ActiveLayerId = leftLayer.Id;
            layers = poster.Layers;
            keyframes = poster.Keyframes;
        }, "ShowdownVsCover");

        return ok && edit.Commit()
            ? Result(ThumbnailPosterTemplate.ShowdownVsCover, window, layers, keyframes, canvas)
            : null;
    }

    // ---- magazine editorial cover ----

    /// <summary>
    /// Sets the minimal editorial cover: a paper band across the top carrying a widely tracked serif
    /// masthead, a hairline rule and the issue tag under it, and the feature title set left on a paper panel
    /// that grows out of the foot of the frame. Both panels sit at a slight transparency, so the cover still
    /// reads as a photograph with type over it rather than as a template with a picture under it.
    /// </summary>
    /// <param name="doc">The live document to author into.</param>
    /// <param name="masthead">The magazine's name across the top; blank copy is refused.</param>
    /// <param name="issueTag">The date, issue or price line under the rule; blank copy is refused.</param>
    /// <param name="featureTitle">The cover line at the foot of the frame; blank copy is refused.</param>
    /// <param name="startFrame">First frame the cover is visible on, inclusive.</param>
    /// <param name="endFrame">First frame it is not visible on, exclusive.</param>
    /// <returns>What was written, or <see langword="null"/> when the request was refused and the document was left untouched.</returns>
    public static ThumbnailPosterResult? ApplyMagazineEditorialCover(EditorDocument doc, string masthead,
        string issueTag, string featureTitle, int startFrame, int endFrame)
    {
        ArgumentNullException.ThrowIfNull(doc);
        string head = CleanText(masthead);
        string issue = CleanText(issueTag);
        string feature = CleanText(featureTitle);
        if (head.Length is 0 or > MaxTextLength || issue.Length is 0 or > MaxTextLength
            || feature.Length is 0 or > MaxTextLength)
            return null;
        if (!TryPlanWindow(doc, startFrame, endFrame, out var window)) return null;

        var canvas = new PosterCanvas(doc.Snapshot.Manifest.Width, doc.Snapshot.Manifest.Height);
        double inset = canvas.Scaled(.06, 6, 160);
        double width = canvas.Width - 2 * inset;
        if (width < MinimumTextWidth) return null;

        if (!TryFitCopy(head, EditorialFace, 8, TextAlignment.Center, canvas.Scaled(.10, 14, 220), width, 1,
                EditorialInk, out var mastheadCopy))
            return null;

        double bandPad = canvas.Scaled(.035, 5, 64);
        double mastheadLeft = canvas.Width / 2 - mastheadCopy.Box.Width / 2;
        double mastheadTop = bandPad;

        double ruleHeight = Math.Clamp(canvas.MinSide * .0045, 1, 6);
        double ruleGap = canvas.Scaled(.012, 2, 20);
        double ruleTop = bandPad + mastheadCopy.Box.Height + ruleGap;

        if (!TryFitCopy(issue, TextFace, 6, TextAlignment.Left, canvas.Scaled(.032, 8, 56), width, 1,
                EditorialMuted, out var issueCopy))
            return null;
        double issueTop = ruleTop + ruleHeight + ruleGap;
        // The band carries the masthead, the rule and the issue tag, so all three read on paper rather than
        // on whatever the photograph happens to do behind them.
        double bandHeight = issueTop + issueCopy.Box.Height + bandPad;
        // A band taller than this is a poster with a title, not a magazine cover.
        if (bandHeight > canvas.Height * .6) return null;

        int featureLines = canvas.IsLandscape ? 2 : 3;
        if (!TryFitCopy(feature, EditorialFace, 1, TextAlignment.Left, canvas.Scaled(.095, 12, 200),
                Math.Min(width, canvas.Width * .72), featureLines, EditorialInk, out var featureCopy))
            return null;

        double platePad = canvas.Scaled(.022, 4, 44);
        double featureTop = canvas.Height - inset - featureCopy.Box.Height;
        double plateTop = featureTop - platePad;
        double plateWidth = Math.Min(canvas.Width, inset + featureCopy.Box.Width + platePad);
        double plateHeight = canvas.Height - plateTop;
        // The cover line has to sit clear of the issue tag, and the panel has to have a height at all.
        if (plateHeight < MinimumPlateSize || plateTop <= issueTop + issueCopy.Box.Height) return null;

        long pixels = (long)Math.Ceiling(canvas.Width) * (long)Math.Ceiling(bandHeight)
            + (long)Math.Ceiling(plateWidth) * (long)Math.Ceiling(plateHeight)
            + (long)Math.Ceiling(width) * (long)Math.Ceiling(ruleHeight)
            + SurfacePixels(mastheadCopy.Box) + SurfacePixels(issueCopy.Box) + SurfacePixels(featureCopy.Box);
        if (!HasRoom(doc, 6) || !FitsBudget(doc, pixels)) return null;

        List<ThumbnailPosterLayer>? layers = null;
        int keyframes = 0;
        bool ok = true;
        var edit = doc.PrepareAutomation(draft =>
        {
            if (!draft.SetAnimationSettings(window.Duration, window.Fps, window.Loop))
            {
                ok = false;
                return;
            }

            draft.Snapshot.Manifest.ActiveLayerId = null;
            var poster = new PosterDraft(draft, window);

            poster.AddShape(ShapeKind.Rectangle, EditorialPaper, 0, 0, 0, canvas.Width, bandHeight,
                "Masthead Paper Band", "mastheadBand", EditorialBandOpacity);
            if (poster.AddText(mastheadCopy, "Masthead", mastheadLeft, mastheadTop, "masthead") is null)
            {
                ok = false;
                return;
            }
            poster.AddShape(ShapeKind.Rectangle, EditorialInk, 0, inset, ruleTop, width, ruleHeight,
                "Masthead Hairline", "rule");
            if (poster.AddText(issueCopy, "Issue Tag", inset, issueTop, "issueTag") is null)
            {
                ok = false;
                return;
            }
            poster.AddShape(ShapeKind.Rectangle, EditorialPaper, 0, 0, plateTop, plateWidth, plateHeight,
                "Feature Paper Panel", "featurePlate", EditorialPlateOpacity);
            var featureLayer = poster.AddText(featureCopy, "Cover Line", inset, featureTop, "featureTitle");
            if (featureLayer is null || !poster.Ok)
            {
                ok = false;
                return;
            }

            draft.Snapshot.Manifest.ActiveLayerId = featureLayer.Id;
            layers = poster.Layers;
            keyframes = poster.Keyframes;
        }, "MagazineEditorialCover");

        return ok && edit.Commit()
            ? Result(ThumbnailPosterTemplate.MagazineEditorialCover, window, layers, keyframes, canvas)
            : null;
    }

    // ---- neon warning frame cover ----

    /// <summary>
    /// Sets the neon warning cover: four bars boxing the frame in the warning color, a badge pill pinned
    /// under the top bar, and a title outlined in the same color in the lower half. The frame thickness,
    /// the pill and the title are all fractions of the shorter side, so the warning reads on a phone screen
    /// and on a 4K frame alike.
    /// </summary>
    /// <param name="doc">The live document to author into.</param>
    /// <param name="badgeText">The badge inside the pill; blank copy is refused.</param>
    /// <param name="titleText">The title under the badge; blank copy is refused.</param>
    /// <param name="startFrame">First frame the cover is visible on, inclusive.</param>
    /// <param name="endFrame">First frame it is not visible on, exclusive.</param>
    /// <param name="frameColor">The bars', pill text's and outline's color; null keeps <see cref="DefaultFrameColor"/>.</param>
    /// <returns>What was written, or <see langword="null"/> when the request was refused and the document was left untouched.</returns>
    public static ThumbnailPosterResult? ApplyNeonShockFrameCover(EditorDocument doc, string badgeText,
        string titleText, int startFrame, int endFrame, ColorRgba? frameColor = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        string badge = CleanText(badgeText);
        string title = CleanText(titleText);
        if (badge.Length is 0 or > MaxTextLength || title.Length is 0 or > MaxTextLength) return null;
        if (!TryPlanWindow(doc, startFrame, endFrame, out var window)) return null;

        var canvas = new PosterCanvas(doc.Snapshot.Manifest.Width, doc.Snapshot.Manifest.Height);
        double border = Math.Clamp(Math.Round(canvas.MinSide * .020), 2, 48);
        double inset = border + canvas.Scaled(.055, 8, 140);
        double width = canvas.Width - 2 * inset;
        double innerWidth = canvas.Width - 2 * border;
        double innerHeight = canvas.Height - 2 * border;
        if (width < MinimumTextWidth || innerWidth < 2 || innerHeight < 2) return null;

        var neon = ReadInk(frameColor, DefaultFrameColor);
        double badgePadX = canvas.Scaled(.028, 8, 64);
        double badgePadY = canvas.Scaled(.014, 4, 36);
        double pillWidthLimit = canvas.Width - 2 * inset - 2 * badgePadX;
        if (pillWidthLimit < MinimumTextWidth) return null;
        if (!TryFitCopy(badge, TextFace, 6, TextAlignment.Center, canvas.Scaled(.036, 10, 80), pillWidthLimit, 1,
                neon, out var badgeCopy))
            return null;

        double pillWidth = badgeCopy.Box.Width + 2 * badgePadX;
        double pillHeight = badgeCopy.Box.Height + 2 * badgePadY;
        double pillLeft = canvas.Width / 2 - pillWidth / 2;
        double pillTop = border + canvas.Scaled(.045, 4, 56);
        // The badge has to leave the title a lower half of its own.
        if (pillTop + pillHeight >= canvas.Height * .55) return null;
        double badgeLeft = canvas.Width / 2 - badgeCopy.Box.Width / 2;
        double badgeTop = pillTop + pillHeight / 2 - badgeCopy.Box.Height / 2;

        int titleLines = canvas.IsLandscape ? 3 : 4;
        if (!TryFitCopy(title, DisplayFace, 2, TextAlignment.Center, canvas.Scaled(.185, 18, 420), width, titleLines,
                Paper, out var titleCopy))
            return null;
        double titleMin = pillTop + pillHeight + canvas.Scaled(.02, 4, 32);
        double titleMax = canvas.Height - inset - titleCopy.Box.Height;
        if (titleMax < titleMin) return null;
        double titleTop = Math.Clamp(canvas.Height * .62 - titleCopy.Box.Height / 2, titleMin, titleMax);

        long barPixels = 2 * ((long)Math.Ceiling(canvas.Width) * (long)Math.Ceiling(border))
            + 2 * ((long)Math.Ceiling(border) * (long)Math.Ceiling(innerHeight));
        long pixels = barPixels + (long)Math.Ceiling(pillWidth) * (long)Math.Ceiling(pillHeight)
            + SurfacePixels(badgeCopy.Box) + SurfacePixels(titleCopy.Box);
        if (!HasRoom(doc, 8) || !FitsBudget(doc, pixels)) return null;

        List<ThumbnailPosterLayer>? layers = null;
        int keyframes = 0;
        bool ok = true;
        var edit = doc.PrepareAutomation(draft =>
        {
            if (!draft.SetAnimationSettings(window.Duration, window.Fps, window.Loop))
            {
                ok = false;
                return;
            }

            draft.Snapshot.Manifest.ActiveLayerId = null;
            var poster = new PosterDraft(draft, window);

            // The frame is one warning color read as four bars; the corners simply overlap.
            poster.AddShape(ShapeKind.Rectangle, neon, 0, 0, 0, canvas.Width, border, "Frame Top Bar",
                "frameTop");
            poster.AddShape(ShapeKind.Rectangle, neon, 0, 0, canvas.Height - border, canvas.Width, border,
                "Frame Bottom Bar", "frameBottom");
            poster.AddShape(ShapeKind.Rectangle, neon, 0, 0, border, border, innerHeight, "Frame Left Bar",
                "frameLeft");
            poster.AddShape(ShapeKind.Rectangle, neon, 0, canvas.Width - border, border, border, innerHeight,
                "Frame Right Bar", "frameRight");

            poster.AddShape(ShapeKind.Rectangle, InkBlack, pillHeight / 2, pillLeft, pillTop, pillWidth, pillHeight,
                "Badge Pill", "badgePlate", NeonPillOpacity);
            if (poster.AddText(badgeCopy, "Badge", badgeLeft, badgeTop, "badgeText") is null)
            {
                ok = false;
                return;
            }
            var titleLayer = poster.AddText(titleCopy, "Warning Title",
                canvas.Width / 2 - titleCopy.Box.Width / 2, titleTop, "title");
            if (titleLayer is null)
            {
                ok = false;
                return;
            }
            poster.Pop(titleLayer.Id, 1.07);
            poster.AddOutline(titleLayer.Id, canvas.Scaled(.010, 2, 22), .1, neon, "Title Neon Outline",
                "titleOutline");
            if (!poster.Ok)
            {
                ok = false;
                return;
            }

            draft.Snapshot.Manifest.ActiveLayerId = titleLayer.Id;
            layers = poster.Layers;
            keyframes = poster.Keyframes;
        }, "NeonShockFrameCover");

        return ok && edit.Commit()
            ? Result(ThumbnailPosterTemplate.NeonShockFrameCover, window, layers, keyframes, canvas)
            : null;
    }

    // ---- template names ----

    /// <summary>The name a template is advertised, dispatched and reported under.</summary>
    public static string TemplateName(ThumbnailPosterTemplate template) => template switch
    {
        ThumbnailPosterTemplate.ImpactBoldCover => "impactBoldCover",
        ThumbnailPosterTemplate.ShowdownVsCover => "showdownVsCover",
        ThumbnailPosterTemplate.MagazineEditorialCover => "magazineEditorialCover",
        _ => "neonShockFrameCover",
    };

    /// <summary>Resolves an advertised template name, ignoring case and surrounding blanks.</summary>
    public static bool TryParseTemplate(string? name, out ThumbnailPosterTemplate template)
    {
        foreach (var candidate in Enum.GetValues<ThumbnailPosterTemplate>())
        {
            if (string.Equals(TemplateName(candidate), name?.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                template = candidate;
                return true;
            }
        }
        template = ThumbnailPosterTemplate.ImpactBoldCover;
        return false;
    }

    // ---- opacity of the translucent parts ----

    /// <summary>How much of each side's picture the showdown wash leaves showing.</summary>
    private const double VersusWashOpacity = .58;

    /// <summary>How opaque the VS disc is, so the seam reads while the picture still shows at its edge.</summary>
    private const double VersusDiscOpacity = .86;

    /// <summary>How much of the shot the editorial masthead band lets through.</summary>
    private const double EditorialBandOpacity = .90;

    /// <summary>How much of the shot the editorial feature panel lets through.</summary>
    private const double EditorialPlateOpacity = .86;

    /// <summary>How dark the badge pill behind the neon cover's badge is.</summary>
    private const double NeonPillOpacity = .84;

    // ---- timing ----

    /// <summary>
    /// The window a cover occupies: its inclusive first frame, exclusive last one, and the timeline it
    /// needs. <see cref="Last"/> is the frame a fade completes on, which is never the exclusive end.
    /// </summary>
    private readonly record struct Window(int Start, int End, int Fps, int Duration, bool Loop)
    {
        /// <summary>How many frames the window holds.</summary>
        public int Span => End - Start;

        /// <summary>The last frame the window is visible on.</summary>
        public int Last => End - 1;
    }

    /// <summary>
    /// Whether a window can hold a cover at all: inside the timeline and at least two frames long. The
    /// returned timeline is long enough to hold the window without shrinking the current one, and keeps the
    /// document's own rate and loop setting.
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

    /// <summary>
    /// Writes the fade every authored layer carries: transparent on the window's first frame, up to
    /// <paramref name="level"/> once it has eased in, held through the middle, and back to transparent on the
    /// last frame. A window too short to breathe is left with just its ends, which is what the keys already say.
    /// </summary>
    private static int KeyFade(EditorDocument draft, Guid layerId, in Window window, double level = 1)
    {
        int start = window.Start, last = window.Last;
        if (last <= start) return 0;
        int span = last - start + 1;
        int fade = Math.Clamp(span / 8, 1, MaxFadeFrames);
        int enter = Math.Min(last, start + fade);
        int exit = Math.Max(enter, last - fade);
        int written = KeyValues(draft, layerId, start, [(AnimationProperty.Opacity, 0)], Smooth);
        if (enter > start) written += KeyValues(draft, layerId, enter, [(AnimationProperty.Opacity, level)], Smooth);
        if (exit > enter) written += KeyValues(draft, layerId, exit, [(AnimationProperty.Opacity, level)], Smooth);
        if (last > exit) written += KeyValues(draft, layerId, last, [(AnimationProperty.Opacity, 0)], Smooth);
        return written;
    }

    /// <summary>Writes how many keys one layer accepted at one frame, so a result can report the count.</summary>
    private static int KeyValues(EditorDocument draft, Guid layerId, int frame,
        IReadOnlyList<(AnimationProperty Property, double Value)> values, string interpolation)
    {
        var dictionary = new Dictionary<AnimationProperty, double>(values.Count);
        foreach (var (property, value) in values) dictionary[property] = value;
        return dictionary.Count > 0 && draft.SetAnimationKeys(layerId, frame, dictionary, interpolation)
            ? dictionary.Count
            : 0;
    }

    // ---- automation draft ----

    /// <summary>
    /// Authors the cover inside the automation fork and collects what it wrote. Every layer it publishes is
    /// clipped on the window and faded in one place, so a template cannot forget either and the undo step the
    /// caller commits stays the only history entry.
    /// </summary>
    private sealed class PosterDraft
    {
        private readonly EditorDocument draft;
        private readonly Window window;

        public PosterDraft(EditorDocument draft, in Window window)
        {
            this.draft = draft;
            this.window = window;
        }

        /// <summary>Every published layer, bottom to top in draw order.</summary>
        public List<ThumbnailPosterLayer> Layers { get; } = [];

        /// <summary>How many keys the templates wrote, fades and pops included.</summary>
        public int Keyframes { get; private set; }

        /// <summary>False once any layer the design needs could not be authored.</summary>
        public bool Ok { get; private set; } = true;

        /// <summary>Adds one measured line of copy at the box origin a template solved for.</summary>
        public ProjectLayerRecord? AddText(PosterCopy copy, string name, double x, double y, string role,
            double level = 1)
        {
            if (!double.IsFinite(x) || !double.IsFinite(y))
            {
                Ok = false;
                return null;
            }
            var layer = draft.AddTextLayer(copy.Style, new PointD(x, y));
            if (layer is null)
            {
                Ok = false;
                return null;
            }
            layer.Name = name;
            return Finish(layer, role, level);
        }

        /// <summary>Adds one filled rectangle, ellipse or rule at the box a template solved for.</summary>
        public ProjectLayerRecord? AddShape(ShapeKind kind, PosterInk ink, double cornerRadius, double x, double y,
            double width, double height, string name, string role, double opacity = 1)
        {
            if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(width) || !double.IsFinite(height))
            {
                Ok = false;
                return null;
            }
            int pixelWidth = (int)Math.Clamp(Math.Round(width), 1, Limits.MaxSide);
            int pixelHeight = (int)Math.Clamp(Math.Round(height), 1, Limits.MaxSide);
            var layer = draft.AddShapeLayer(new ShapeStyle
            {
                Kind = kind,
                Red = ink.Red,
                Green = ink.Green,
                Blue = ink.Blue,
                CornerRadius = Math.Clamp(cornerRadius, 0, Math.Min(pixelWidth, pixelHeight) / 2.0),
            }, pixelWidth, pixelHeight, new PointD(x, y));
            layer.Name = name;
            layer.Opacity = Math.Clamp(opacity, 0, 1);
            return Finish(layer, role);
        }

        /// <summary>
        /// Adds the ink outline a bright word needs over a picture: an <see cref="AdjustmentKind.InkOutline"/>
        /// clipped to the layer it outlines, so the halo hugs the glyphs and nothing else on the frame.
        /// </summary>
        public ProjectLayerRecord? AddOutline(Guid sourceId, double thickness, double softness, PosterInk ink,
            string name, string role)
        {
            var layer = draft.AddAdjustment(AdjustmentKind.InkOutline);
            layer.Name = name;
            layer.MaskSourceId = sourceId;
            var adjustment = layer.Adjustment!;
            adjustment.InkOutlineSettings = new InkOutlineSettings
            {
                Thickness = Math.Clamp(thickness, 0, 40),
                Softness = Math.Clamp(softness, 0, 1),
                Color = new AdjustmentColor(ink.Red, ink.Green, ink.Blue),
                OuterOnly = true,
            };
            adjustment.MarkModified();
            return Finish(layer, role);
        }

        /// <summary>Keys the entrance a cover's primary line carries: it opens slightly large and settles.</summary>
        public void Pop(Guid layerId, double from = 1.06)
        {
            int start = window.Start, settle = Math.Min(window.Last, start + Math.Clamp(window.Span / 7, 1, MaxPopFrames));
            if (settle <= start) return;
            Keyframes += KeyValues(draft, layerId, start,
                [(AnimationProperty.ScaleX, from), (AnimationProperty.ScaleY, from)], Smooth);
            Keyframes += KeyValues(draft, layerId, settle,
                [(AnimationProperty.ScaleX, 1), (AnimationProperty.ScaleY, 1)], Smooth);
        }

        /// <summary>Clips a published layer on the window, fades it, and records the box it occupies.</summary>
        private ProjectLayerRecord? Finish(ProjectLayerRecord layer, string role, double level = 1)
        {
            if (!draft.SetAnimationClip(layer.Id, window.Start, window.End))
            {
                Ok = false;
                return layer;
            }
            Keyframes += KeyFade(draft, layer.Id, window, level);
            var transform = layer.Transform;
            Layers.Add(new ThumbnailPosterLayer(layer.Id, role, layer.Name, transform.Origin.X, transform.Origin.Y,
                transform.Size.Width, transform.Size.Height));
            return layer;
        }
    }

    // ---- measurement ----

    /// <summary>A line or paragraph fitted to a column, with the box it rasterizes to.</summary>
    private readonly record struct PosterCopy(LayerTextStyle Style, SizeD Box);

    /// <summary>The canvas a cover is solved against, so every fraction is one shorter side away.</summary>
    private readonly record struct PosterCanvas(double Width, double Height)
    {
        /// <summary>The shorter side: the dimension every proportional size is measured from.</summary>
        public double MinSide => Math.Min(Width, Height);

        /// <summary>Whether the canvas is at least as wide as it is tall.</summary>
        public bool IsLandscape => Width >= Height;

        /// <summary>A fraction of the shorter side, kept inside a floor and a ceiling.</summary>
        public double Scaled(double fraction, double minimum, double maximum) =>
            Math.Clamp(MinSide * fraction, minimum, Math.Max(minimum, maximum));
    }

    /// <summary>A straight sRGB ink with no alpha: shapes take their transparency from layer opacity.</summary>
    private readonly record struct PosterInk(double Red, double Green, double Blue);

    /// <summary>
    /// Wraps copy into the column it has to live in and shrinks it until the widest line fits: the text is
    /// measured with the same <see cref="TextRasterizer"/> the layer will be rasterized by, so the box a
    /// template places is the box the editor shows. False when the copy cannot fit even at the smallest
    /// type the template allows.
    /// </summary>
    private static bool TryFitCopy(string text, string fontName, double tracking, TextAlignment alignment,
        double preferredSize, double maxWidth, int maxLines, PosterInk ink, out PosterCopy copy)
    {
        copy = default;
        if (!double.IsFinite(maxWidth) || maxWidth < MinimumTextWidth || maxLines < 1) return false;
        double size = Math.Clamp(preferredSize, MinFontSize, MaxFontSize);
        for (int attempt = 0; attempt <= MaxFitAttempts; attempt++)
        {
            var lines = WrapLines(text, fontName, tracking, size, maxWidth, maxLines, ink);
            if (lines is null)
            {
                // Too many lines at this size: the same words fit once the type is smaller.
                if (size <= MinFontSize + .01) return false;
                size = Math.Max(MinFontSize, size * .88);
                continue;
            }
            var style = Style(string.Join("\n", lines), fontName, size, tracking, alignment, ink);
            if (!TryMeasure(style, out var box)) return false;
            if (box.Width <= maxWidth + .5)
            {
                copy = new PosterCopy(style, box);
                return true;
            }
            if (size <= MinFontSize + .01) return false;
            // A text box is its ink plus the rasterizer's fixed padding plus a caret that grows with the type,
            // so the fit is solved against that model rather than by proportional steps: only the ink shrinks.
            double inkWidth = Math.Max(1, box.Width - 2 * LayerTextStyle.Padding - size * .1);
            double fitted = (maxWidth - 2 * LayerTextStyle.Padding - .5) / (inkWidth / size + .1);
            size = Math.Max(MinFontSize, Math.Min(fitted, size * .94));
        }
        return false;
    }

    /// <summary>
    /// Breaks copy into at most <paramref name="maxLines"/> lines no wider than the column, measuring every
    /// candidate line the way the rasterizer will. Null when the words need more lines than the template
    /// allows at this size, which is what tells the caller to shrink it.
    /// </summary>
    private static List<string>? WrapLines(string text, string fontName, double tracking, double size,
        double maxWidth, int maxLines, PosterInk ink)
    {
        string[] words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return null;
        var lines = new List<string>(Math.Min(maxLines, words.Length));
        int index = 0;
        while (index < words.Length)
        {
            if (lines.Count == maxLines) return null;
            string line = words[index++];
            while (index < words.Length)
            {
                string candidate = line + " " + words[index];
                if (MeasureWidth(candidate, fontName, tracking, size, ink) > maxWidth) break;
                line = candidate;
                index++;
            }
            lines.Add(line);
        }
        return lines;
    }

    /// <summary>The width a line of copy would measure at a given size.</summary>
    private static double MeasureWidth(string content, string fontName, double tracking, double size, PosterInk ink)
    {
        var style = Style(content, fontName, size, tracking, TextAlignment.Left, ink);
        return TryMeasure(style, out var box) ? box.Width : double.PositiveInfinity;
    }

    /// <summary>The style a cover line rasterizes from.</summary>
    private static LayerTextStyle Style(string content, string fontName, double size, double tracking,
        TextAlignment alignment, PosterInk ink) => new()
    {
        Content = content,
        FontName = fontName,
        FontSize = size,
        Tracking = tracking,
        Alignment = alignment,
        Red = ink.Red,
        Green = ink.Green,
        Blue = ink.Blue,
    };

    /// <summary>
    /// Measures a style exactly the way the rasterizer will, so a cover learns its box before a layer exists.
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

    // ---- colors and copy ----

    /// <summary>Reads an optional [red, green, blue] ink; unusable channels fall back per channel.</summary>
    private static PosterInk ReadInk(ColorRgba? color, ColorRgba fallback) => color is { } value
        ? new PosterInk(Channel(value.Red, fallback.Red), Channel(value.Green, fallback.Green),
            Channel(value.Blue, fallback.Blue))
        : new PosterInk(fallback.Red, fallback.Green, fallback.Blue);

    private static double Channel(double value, double fallback) =>
        double.IsFinite(value) ? Math.Clamp(value, 0, 1) : fallback;

    /// <summary>Folds copy onto single-spaced text: runs of whitespace become one space.</summary>
    private static string CleanText(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        string[] words = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return words.Length == 0 ? "" : string.Join(" ", words);
    }

    // ---- budgets and the result ----

    /// <summary>The pixels a text box costs, counted the way the automation draft counts them.</summary>
    private static long SurfacePixels(SizeD box) =>
        (long)Math.Ceiling(box.Width) * (long)Math.Ceiling(box.Height);

    /// <summary>Whether the document has room for <paramref name="layers"/> more layers.</summary>
    private static bool HasRoom(EditorDocument doc, int layers) =>
        doc.Snapshot.Manifest.Layers.Count + (long)layers <= Limits.MaxLayers;

    /// <summary>
    /// True when the surfaces a call is about to rasterize still fit the document pixel budget, counted the
    /// way the automation draft counts them, so a refusal happens before a fork is thrown away.
    /// </summary>
    private static bool FitsBudget(EditorDocument doc, long pixels)
    {
        long used = 0;
        foreach (var image in doc.Snapshot.Images.Values) used += image.PixelCount;
        foreach (var mask in doc.Snapshot.Masks.Values) used += (long)mask.Width * mask.Height;
        return pixels >= 0 && used + pixels <= Limits.DocumentPixelBudget;
    }

    /// <summary>What a committed cover reports, or null when the authoring pass did not publish every layer.</summary>
    private static ThumbnailPosterResult? Result(ThumbnailPosterTemplate template, in Window window,
        List<ThumbnailPosterLayer>? layers, int keyframes, in PosterCanvas canvas) => layers is null
        ? null
        : new ThumbnailPosterResult(template, window.Start, window.End, layers.Count, keyframes,
            layers.Select(layer => layer.Id).ToArray())
        {
            Layers = layers,
            CanvasWidth = canvas.Width,
            CanvasHeight = canvas.Height,
        };
}
