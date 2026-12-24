namespace Compositor.Core;

/// <summary>Which side of its subject a floating callout was placed on.</summary>
public enum CaptionCalloutSide
{
    /// <summary>The annotation occupies the free column to the left of the subject.</summary>
    Left,

    /// <summary>The annotation occupies the free column to the right of the subject.</summary>
    Right,
}

/// <summary>
/// An axis-aligned box in document pixels with a top-left origin, in the coordinate space the editor
/// transforms use (y grows downward). The caption library measures every look into one of these — the
/// safe area a subtitle may occupy, a subject's animated silhouette at a frame, the plate behind a
/// callout — so the layout arithmetic has one shape to work with instead of loose numbers.
/// </summary>
public readonly record struct CaptionBox(double X, double Y, double Width, double Height)
{
    /// <summary>An empty box at the document origin.</summary>
    public static readonly CaptionBox Empty = new(0, 0, 0, 0);

    /// <summary>The left edge.</summary>
    public double Left => X;

    /// <summary>The top edge.</summary>
    public double Top => Y;

    /// <summary>The right edge.</summary>
    public double Right => X + Width;

    /// <summary>The bottom edge.</summary>
    public double Bottom => Y + Height;

    /// <summary>The horizontal center.</summary>
    public double CenterX => X + Width / 2;

    /// <summary>The vertical center.</summary>
    public double CenterY => Y + Height / 2;

    /// <summary>Whether two boxes share any area at all. Edges that merely touch do not overlap.</summary>
    public bool Intersects(in CaptionBox other) =>
        Left < other.Right && Right > other.Left && Top < other.Bottom && Bottom > other.Top;
}

/// <summary>
/// What one <see cref="SmartCaptionLayoutLibrary"/> call wrote, for an MCP caller that has to report the
/// result without walking the timeline itself. <see cref="Effect"/> is the library's own name for the
/// look, <see cref="StartFrame"/> is the first authored frame and <see cref="EndFrame"/> is exclusive.
/// </summary>
public sealed record SmartCaptionLayoutResult(
    string Effect, int StartFrame, int EndFrame, int LayerCount, int KeyframeCount, IReadOnlyList<Guid> LayerIds)
{
    /// <summary>How many frames the authored window holds.</summary>
    public int FrameCount => EndFrame - StartFrame;

    /// <summary>Which side of its subject a callout landed on; null for the looks that have no subject.</summary>
    public CaptionCalloutSide? Side { get; init; }

    /// <summary>The box the whole look occupies on the canvas, in document pixels.</summary>
    public CaptionBox Bounds { get; init; }

    /// <summary>A callout's subject box at the window's first frame, or null for the other looks.</summary>
    public CaptionBox? SubjectBounds { get; init; }
}

/// <summary>
/// Native, dependency-free caption placement: four layouts that solve the two problems a subtitle
/// tool actually has — staying inside the frame's safe area, and staying off the thing the shot is
/// about.
/// <para>
/// <see cref="ApplyCinematicSafeSubtitle"/> is the film lower third: a primary line and an optional
/// translation, typeset white and quieter, sized to fit the horizontal safe area and stacked upward
/// from the bottom safe line, with an optional translucent plate behind both.
/// <see cref="ApplySubjectAvoidingCallout"/> measures the subject layer's animated silhouette at the
/// window's first frame, converts it to an axis-aligned box, and drops the annotation into whichever
/// side column is freer — a subject on the left pushes the callout right, a subject on the right
/// pushes it left — wrapping the copy into that column so the annotation never covers the subject.
/// <see cref="ApplyTopTickerBanner"/> is the breaking-news bug: a full-width bar pinned to the top of
/// the frame with the copy scrolling right to left across it on a constant-speed linear key.
/// <see cref="ApplyWordHighlightCaptions"/> spreads a phrase across the window one word per slot and
/// lights each word as it is spoken, so a lyric line reads like a karaoke track.
/// </para>
/// <para>
/// Every look is authored from ordinary editable layers — text, and a rectangle where a plate or bar
/// belongs — so the user can retype, restyle or move any of them afterwards with the normal tools.
/// Each layer's clip is closed through <see cref="EditorDocument.SetAnimationClip"/> on exactly the
/// frames it is visible on: the first frame of the window is inclusive and its end is exclusive, so
/// no frame before or after the caption changes and nothing can bleed into a neighboring shot. Every
/// authored key lands inside its own layer's clip, so a caption also evaluates to the untouched
/// document outside the window.
/// </para>
/// <para>
/// The whole caption publishes as exactly one undoable step through
/// <see cref="EditorDocument.PrepareAutomation"/>: a refused request writes nothing and leaves no
/// history entry, and the same arguments always re-author the same layout.
/// </para>
/// </summary>
public static class SmartCaptionLayoutLibrary
{
    /// <summary>The effect name <see cref="ApplyCinematicSafeSubtitle"/> reports: a safe-area lower third.</summary>
    public const string CinematicSafeSubtitleEffect = "cinematicSafeSubtitle";

    /// <summary>The effect name <see cref="ApplySubjectAvoidingCallout"/> reports: a floating annotation beside the subject.</summary>
    public const string SubjectAvoidingCalloutEffect = "subjectAvoidingCallout";

    /// <summary>The effect name <see cref="ApplyTopTickerBanner"/> reports: a scrolling top bar.</summary>
    public const string TopTickerBannerEffect = "topTickerBanner";

    /// <summary>The effect name <see cref="ApplyWordHighlightCaptions"/> reports: word-by-word karaoke captions.</summary>
    public const string WordHighlightEffect = "wordHighlight";

    /// <summary>Shortest window a caption can occupy: a clip needs at least two frames.</summary>
    public const int MinimumClipFrames = 2;

    /// <summary>Frame rate assumed when the document has no timeline yet.</summary>
    public const int DefaultFramesPerSecond = 30;

    /// <summary>Timeline length assumed when the document has no timeline yet.</summary>
    public const int DefaultTimelineFrames = 120;

    /// <summary>Longest subtitle or annotation line accepted, in UTF-16 units; longer copy is refused.</summary>
    public const int MaxTextLength = 400;

    /// <summary>Longest ticker copy accepted, in UTF-16 units; a breaking-news strip can run longer than a subtitle.</summary>
    public const int MaxTickerLength = 240;

    /// <summary>Most words one <see cref="ApplyWordHighlightCaptions"/> line may light up.</summary>
    public const int MaxWords = 16;

    /// <summary>Default margin of the subtitle safe area, as a fraction of each canvas side.</summary>
    public const double DefaultSafeMarginFraction = .08;

    /// <summary>
    /// Largest margin <see cref="ApplyCinematicSafeSubtitle"/> accepts as a fraction. A subtitle inset
    /// further than this no longer has a safe area worth placing into, so the request is clamped here.
    /// </summary>
    public const double MaxSafeMarginFraction = .4;

    /// <summary>How dark the optional plate behind a cinematic subtitle is drawn.</summary>
    public const double DefaultBackdropOpacity = .55;

    /// <summary>How dark the plate behind a subject callout is drawn.</summary>
    public const double DefaultCalloutPlateOpacity = .68;

    /// <summary>Default height of the breaking-news bar, in document pixels.</summary>
    public const double DefaultTickerBarHeight = 56;

    /// <summary>Smallest and largest bar height a ticker accepts, in document pixels.</summary>
    public const double MinTickerBarHeight = 16;

    /// <summary>Largest bar height a ticker accepts, in document pixels.</summary>
    public const double MaxTickerBarHeight = 400;

    /// <summary>Default gap between a subject's box and the callout beside it, in document pixels.</summary>
    public const double DefaultCalloutPadding = 24;

    /// <summary>Largest gap <see cref="ApplySubjectAvoidingCallout"/> accepts, in document pixels.</summary>
    public const double MaxCalloutPadding = 400;

    /// <summary>Most extra lines the callout column may wrap onto before the type is shrunk instead.</summary>
    private const int MaxCalloutWrapPasses = 6;

    /// <summary>
    /// Most times a fitted style is re-measured smaller before the request is refused. A proportional step
    /// converges geometrically, and the padding and caret a text box adds do not shrink with the type, so a
    /// line that only just fits needs a few passes to settle inside the width it was given.
    /// </summary>
    private const int MaxFitAttempts = 8;

    /// <summary>Smallest type a caption shrinks to before the request is refused.</summary>
    private const double MinFontSize = 8;

    /// <summary>Narrowest column a callout paragraph may occupy, in document pixels (the box floor is 16).</summary>
    private const double MinColumnWidth = 16;

    /// <summary>Width of the canvas a caption line is allowed to occupy, as a fraction.</summary>
    private const double WidthFraction = .92;

    /// <summary>Longest fade written at either end of a caption, in frames.</summary>
    private const int MaxFadeFrames = 12;

    /// <summary>Longest entrance slide written for a callout, in frames.</summary>
    private const int MaxSlideFrames = 18;

    /// <summary>The interpolation that eases, which is what a fade or a pop needs.</summary>
    private const string Smooth = "smooth";

    /// <summary>The interpolation that does not ease, which is what a constant-speed ticker needs.</summary>
    private const string Linear = "linear";

    // ---- cinematic safe subtitle ----

    /// <summary>
    /// Typesets the film lower third in one undoable step: a white primary line and, when a translation
    /// came with it, a quieter secondary line beneath it, both shrunk to fit the horizontal safe area and
    /// stacked upward from the bottom safe line. With <paramref name="includeBackdropBar"/> a translucent
    /// plate sits behind the pair, wide enough for the longer line, so the caption reads over any picture.
    /// Both lines fade in and out with the window and hold the middle.
    /// </summary>
    /// <param name="doc">The live document to author into.</param>
    /// <param name="primaryText">The line the viewer reads first; blank copy is refused.</param>
    /// <param name="secondaryText">The translation (or second line), typeset smaller beneath the primary line.</param>
    /// <param name="startFrame">First frame the subtitle is visible on, inclusive.</param>
    /// <param name="endFrame">First frame it is not visible on, exclusive.</param>
    /// <param name="safeMarginFrac">Margin of the safe area as a fraction of each canvas side, 0 through 0.4.</param>
    /// <param name="includeBackdropBar">Whether the translucent plate is drawn behind the text.</param>
    /// <returns>What was written, or <see langword="null"/> when the request was refused and the document was left untouched.</returns>
    public static SmartCaptionLayoutResult? ApplyCinematicSafeSubtitle(EditorDocument doc, string primaryText,
        string? secondaryText, int startFrame, int endFrame,
        double safeMarginFrac = DefaultSafeMarginFraction, bool includeBackdropBar = true)
    {
        ArgumentNullException.ThrowIfNull(doc);
        string primary = CleanText(primaryText);
        string secondary = CleanText(secondaryText);
        // A caller who passes only a translation still gets a subtitle; a caller who passes neither gets nothing.
        if (primary.Length == 0)
        {
            primary = secondary;
            secondary = "";
        }
        if (primary.Length == 0 || primary.Length > MaxTextLength || secondary.Length > MaxTextLength) return null;
        if (!TryPlanWindow(doc, startFrame, endFrame, out var window)) return null;

        double canvasWidth = doc.Snapshot.Manifest.Width, canvasHeight = doc.Snapshot.Manifest.Height;
        double margin = double.IsFinite(safeMarginFrac)
            ? Math.Clamp(safeMarginFrac, 0, MaxSafeMarginFraction)
            : DefaultSafeMarginFraction;
        double marginX = canvasWidth * margin, marginY = canvasHeight * margin;
        double textWidth = canvasWidth - 2 * marginX;
        if (textWidth < MinColumnWidth) return null;

        const string fontName = "Segoe UI";
        const double tracking = 2;
        double preferredPrimary = Math.Clamp(canvasHeight * .042, 12, 96);
        if (!TryFit(fontName, tracking, primary, preferredPrimary, textWidth, out double primarySize)) return null;
        var primaryStyle = Style(primary, fontName, primarySize, tracking, TextAlignment.Center, WhiteInk);
        if (!TryMeasure(primaryStyle, out var primaryBox)) return null;

        LayerTextStyle? secondaryStyle = null;
        var secondaryBox = default(SizeD);
        if (secondary.Length > 0)
        {
            double preferredSecondary = Math.Clamp(canvasHeight * .026, 9, 54);
            if (!TryFit(fontName, tracking, secondary, preferredSecondary, textWidth, out double secondarySize)) return null;
            secondaryStyle = Style(secondary, fontName, secondarySize, tracking, TextAlignment.Center, SecondaryInk);
            if (!TryMeasure(secondaryStyle, out secondaryBox)) return null;
        }

        double gap = Math.Clamp(canvasHeight * .006, 2, 14);
        double blockHeight = primaryBox.Height + (secondaryStyle is null ? 0 : gap + secondaryBox.Height);
        // The stack hangs off the bottom safe line and slides up only as far as the safe area allows.
        double blockTop = Math.Max(marginY, canvasHeight - marginY - blockHeight);
        if (blockTop + blockHeight > canvasHeight) blockTop = Math.Max(0, canvasHeight - blockHeight);
        double centerX = canvasWidth / 2;

        // Only what the plate and bar need is measured here; both are drawn below the type.
        double platePadX = Math.Clamp(canvasHeight * .012, 6, 24);
        double platePadY = Math.Clamp(canvasHeight * .01, 4, 18);
        double blockWidth = Math.Max(primaryBox.Width, secondaryStyle is null ? 0 : secondaryBox.Width);
        int barWidth = 0, barHeight = 0;
        double barLeft = 0, barTop = 0;
        if (includeBackdropBar)
        {
            barWidth = (int)Math.Clamp(Math.Ceiling(blockWidth + 2 * platePadX), 1, Math.Min(Limits.MaxSide, (int)canvasWidth));
            barHeight = (int)Math.Clamp(Math.Ceiling(blockHeight + 2 * platePadY), 1, Math.Min(Limits.MaxSide, (int)canvasHeight));
            barLeft = Math.Clamp(centerX - barWidth / 2.0, 0, Math.Max(0, canvasWidth - barWidth));
            barTop = Math.Clamp(blockTop - platePadY, 0, Math.Max(0, canvasHeight - barHeight));
        }

        int layerCount = (includeBackdropBar ? 1 : 0) + (secondaryStyle is null ? 1 : 2);
        long surfaces = (long)Math.Ceiling(primaryBox.Width) * (long)Math.Ceiling(primaryBox.Height)
            + (secondaryStyle is null ? 0 : (long)Math.Ceiling(secondaryBox.Width) * (long)Math.Ceiling(secondaryBox.Height))
            + (includeBackdropBar ? (long)barWidth * barHeight : 0);
        if (!HasRoom(doc, layerCount) || !FitsBudget(doc, surfaces)) return null;

        var ids = new List<Guid>(layerCount);
        int keyframes = 0;
        bool ok = true;
        double primaryCenterY = blockTop + primaryBox.Height / 2;
        double secondaryCenterY = blockTop + primaryBox.Height + gap + secondaryBox.Height / 2;

        var edit = doc.PrepareAutomation(draft =>
        {
            if (!draft.SetAnimationSettings(window.Duration, window.Fps, window.Loop))
            {
                ok = false;
                return;
            }

            if (includeBackdropBar)
            {
                var plate = draft.AddShapeLayer(new ShapeStyle
                {
                    Kind = ShapeKind.Rectangle,
                    Red = BackdropInk.Red,
                    Green = BackdropInk.Green,
                    Blue = BackdropInk.Blue,
                    CornerRadius = Math.Clamp(barHeight * .16, 2, 14),
                }, barWidth, barHeight, new PointD(barLeft, barTop));
                plate.Name = BackdropLayerName;
                plate.Opacity = DefaultBackdropOpacity;
                if (!draft.SetAnimationClip(plate.Id, window.Start, window.End))
                {
                    ok = false;
                    return;
                }
                ids.Add(plate.Id);
                keyframes += KeyFade(draft, plate.Id, window, DefaultBackdropOpacity);
            }

            var primaryLayer = draft.AddTextLayer(primaryStyle, new PointD(0, 0));
            if (primaryLayer is null)
            {
                ok = false;
                return;
            }
            CenterOn(primaryLayer, centerX, primaryCenterY);
            if (!draft.SetAnimationClip(primaryLayer.Id, window.Start, window.End))
            {
                ok = false;
                return;
            }
            ids.Add(primaryLayer.Id);
            keyframes += KeyFade(draft, primaryLayer.Id, window);

            if (secondaryStyle is not null)
            {
                var secondaryLayer = draft.AddTextLayer(secondaryStyle, new PointD(0, 0));
                if (secondaryLayer is null)
                {
                    ok = false;
                    return;
                }
                CenterOn(secondaryLayer, centerX, secondaryCenterY);
                if (!draft.SetAnimationClip(secondaryLayer.Id, window.Start, window.End))
                {
                    ok = false;
                    return;
                }
                ids.Add(secondaryLayer.Id);
                keyframes += KeyFade(draft, secondaryLayer.Id, window);
            }

            // Land the selection on the line the viewer reads, not on the plate at the bottom of the stack.
            draft.Snapshot.Manifest.ActiveLayerId = primaryLayer.Id;
        }, "ApplyCinematicSafeSubtitle");

        if (!ok || !edit.Commit()) return null;
        return new SmartCaptionLayoutResult(CinematicSafeSubtitleEffect, window.Start, window.End, ids.Count,
            keyframes, ids)
        {
            Bounds = new CaptionBox(centerX - blockWidth / 2, blockTop, blockWidth, blockHeight),
        };
    }

    // ---- subject avoiding callout ----

    /// <summary>
    /// Places a floating annotation beside <paramref name="subjectLayerId"/> in one undoable step. The
    /// subject's animated silhouette is measured at <paramref name="startFrame"/>, the free columns to its
    /// left and right are compared, and the annotation goes into the freer one — a subject on the left of the
    /// frame pushes the callout right, a subject on the right pushes it left — wrapped to the column's width
    /// so it stays inside the frame and never covers the subject. A translucent plate sits behind the text,
    /// and the pair fades in a few pixels toward the subject, easing away onto its mark.
    /// </summary>
    /// <param name="doc">The live document to author into.</param>
    /// <param name="subjectLayerId">The layer the shot is about; the callout avoids its box at the first frame.</param>
    /// <param name="captionText">The annotation to typeset; blank copy is refused.</param>
    /// <param name="startFrame">First frame the annotation is visible on, inclusive.</param>
    /// <param name="endFrame">First frame it is not visible on, exclusive.</param>
    /// <param name="paddingPx">Gap between the subject's box and the plate, in document pixels, 0 through 400.</param>
    /// <returns>What was written, or <see langword="null"/> when the request was refused and the document was left untouched.</returns>
    public static SmartCaptionLayoutResult? ApplySubjectAvoidingCallout(EditorDocument doc, Guid subjectLayerId,
        string captionText, int startFrame, int endFrame, double paddingPx = DefaultCalloutPadding)
    {
        ArgumentNullException.ThrowIfNull(doc);
        string copy = CleanText(captionText);
        if (copy.Length == 0 || copy.Length > MaxTextLength) return null;
        if (!TryPlanWindow(doc, startFrame, endFrame, out var window)) return null;
        if (!TryPosedBounds(doc, subjectLayerId, startFrame, out var subject)) return null;

        double canvasWidth = doc.Snapshot.Manifest.Width, canvasHeight = doc.Snapshot.Manifest.Height;
        double padding = double.IsFinite(paddingPx)
            ? Math.Clamp(paddingPx, 0, MaxCalloutPadding)
            : DefaultCalloutPadding;
        double edge = Math.Clamp(Math.Min(canvasWidth, canvasHeight) * .03, 8, 64);
        double platePad = Math.Clamp(padding * .6, 6, 20);

        // The free columns either side of the subject, measured where the plate itself may go.
        double leftRoom = subject.Left - padding - edge;
        double rightRoom = canvasWidth - edge - subject.Right - padding;
        var side = ChooseSide(subject, canvasWidth, leftRoom, rightRoom);
        double room = side == CaptionCalloutSide.Right ? rightRoom : leftRoom;
        double otherRoom = side == CaptionCalloutSide.Right ? leftRoom : rightRoom;
        double columnWidth = Math.Floor(room - 2 * platePad);
        if (columnWidth < MinColumnWidth && Math.Floor(otherRoom - 2 * platePad) >= MinColumnWidth)
        {
            // The freer column cannot hold type at all, so take the one that can.
            side = side == CaptionCalloutSide.Right ? CaptionCalloutSide.Left : CaptionCalloutSide.Right;
            room = otherRoom;
            columnWidth = Math.Floor(room - 2 * platePad);
        }
        if (columnWidth < MinColumnWidth) return null;

        const string fontName = "Segoe UI";
        const double tracking = 2;
        double preferredSize = Math.Clamp(canvasHeight * .034, 12, 64);
        double availableHeight = Math.Max(MinColumnWidth, canvasHeight - 2 * edge);
        if (!TryWrapCallout(copy, fontName, tracking, preferredSize, columnWidth, availableHeight,
                out var style, out var box)) return null;

        int plateWidth = (int)Math.Clamp(Math.Ceiling(box.Width + 2 * platePad), 1,
            Math.Min(Limits.MaxSide, (int)canvasWidth));
        int plateHeight = (int)Math.Clamp(Math.Ceiling(box.Height + 2 * platePad), 1,
            Math.Min(Limits.MaxSide, (int)canvasHeight));
        double plateLeft = side == CaptionCalloutSide.Right
            ? subject.Right + padding
            : subject.Left - padding - plateWidth;
        // Center the plate on the subject's mid line and keep it on the canvas when the subject is near an edge.
        double plateTop = Math.Clamp(subject.CenterY - plateHeight / 2.0, 0, Math.Max(0, canvasHeight - plateHeight));
        plateLeft = Math.Clamp(plateLeft, 0, Math.Max(0, canvasWidth - plateWidth));

        long surfaces = (long)plateWidth * plateHeight + (long)Math.Ceiling(box.Width) * (long)Math.Ceiling(box.Height);
        if (!HasRoom(doc, 2) || !FitsBudget(doc, surfaces)) return null;

        // The entrance starts a few pixels toward the subject and eases away onto its mark, so the annotation
        // reads as arriving from the shot rather than appearing beside it.
        double plateCenterX = plateLeft + plateWidth / 2.0;
        double slide = Math.Clamp(padding * .75, 4, 28) * (side == CaptionCalloutSide.Right ? 1 : -1);

        var ids = new List<Guid>(2);
        int keyframes = 0;
        bool ok = true;

        var edit = doc.PrepareAutomation(draft =>
        {
            if (!draft.SetAnimationSettings(window.Duration, window.Fps, window.Loop))
            {
                ok = false;
                return;
            }

            var plate = draft.AddShapeLayer(new ShapeStyle
            {
                Kind = ShapeKind.Rectangle,
                Red = PlateInk.Red,
                Green = PlateInk.Green,
                Blue = PlateInk.Blue,
                CornerRadius = Math.Clamp(plateHeight * .12, 2, 16),
            }, plateWidth, plateHeight, new PointD(plateLeft, plateTop));
            plate.Name = CalloutPlateLayerName;
            plate.Opacity = DefaultCalloutPlateOpacity;
            if (!draft.SetAnimationClip(plate.Id, window.Start, window.End))
            {
                ok = false;
                return;
            }
            ids.Add(plate.Id);
            keyframes += KeyFade(draft, plate.Id, window, DefaultCalloutPlateOpacity);
            keyframes += KeySlide(draft, plate.Id, window, plateCenterX, slide);

            var text = draft.AddTextLayer(style, new PointD(0, 0));
            if (text is null)
            {
                ok = false;
                return;
            }
            double textLeft = plateLeft + platePad, textTop = plateTop + platePad;
            text.Transform.Origin = new PointD(textLeft, textTop);
            if (!draft.SetAnimationClip(text.Id, window.Start, window.End))
            {
                ok = false;
                return;
            }
            ids.Add(text.Id);
            keyframes += KeyFade(draft, text.Id, window);
            keyframes += KeySlide(draft, text.Id, window, textLeft + text.Transform.Size.Width / 2, slide);

            draft.Snapshot.Manifest.ActiveLayerId = text.Id;
        }, "ApplySubjectAvoidingCallout");

        if (!ok || !edit.Commit()) return null;
        return new SmartCaptionLayoutResult(SubjectAvoidingCalloutEffect, window.Start, window.End, ids.Count,
            keyframes, ids)
        {
            Side = side,
            Bounds = new CaptionBox(plateLeft, plateTop, plateWidth, plateHeight),
            SubjectBounds = subject,
        };
    }

    /// <summary>
    /// Which free column an annotation belongs in: the wider one, and for a subject centered to the pixel
    /// the side away from the subject's own center.
    /// </summary>
    private static CaptionCalloutSide ChooseSide(in CaptionBox subject, double canvasWidth,
        double leftRoom, double rightRoom)
    {
        if (rightRoom > leftRoom) return CaptionCalloutSide.Right;
        if (leftRoom > rightRoom) return CaptionCalloutSide.Left;
        return subject.CenterX <= canvasWidth / 2 ? CaptionCalloutSide.Right : CaptionCalloutSide.Left;
    }

    /// <summary>
    /// Fits an annotation into a column: the widest box the column allows, wrapped to as many lines as the
    /// paragraph needs and as many as the canvas can show, with the type shrunk a step at a time when the
    /// column cannot hold the copy at its preferred size.
    /// </summary>
    private static bool TryWrapCallout(string copy, string fontName, double tracking, double preferredSize,
        double columnWidth, double availableHeight, out LayerTextStyle style, out SizeD box)
    {
        style = null!;
        box = default;
        double size = preferredSize;
        for (int attempt = 0; attempt < MaxFitAttempts; attempt++)
        {
            var measured = Style(copy, fontName, size, tracking, TextAlignment.Left, CalloutInk);
            if (!TryMeasure(measured, out var natural)) return false;
            double boxWidth = Math.Min(columnWidth, natural.Width);
            if (boxWidth < MinColumnWidth) return false;
            double inner = Math.Max(1, boxWidth - 2 * LayerTextStyle.Padding);
            int lines = Math.Max(1, (int)Math.Ceiling(natural.Width / inner));
            for (int pass = 0; pass < MaxCalloutWrapPasses; pass++)
            {
                double boxHeight = Math.Ceiling((lines + pass) * measured.LineHeight + 2 * LayerTextStyle.Padding);
                if (boxHeight > availableHeight) break;
                var candidate = Style(copy, fontName, size, tracking, TextAlignment.Left, CalloutInk);
                candidate.BoxSize = new TextBoxSize(boxWidth, boxHeight);
                if (!candidate.IsValid) continue;
                if (Overflows(candidate) is not false) continue;
                style = candidate;
                box = new SizeD(boxWidth, boxHeight);
                return true;
            }
            double next = Math.Max(MinFontSize, size * .8);
            if (!(next < size)) return false;
            size = next;
        }
        return false;
    }

    /// <summary>
    /// Whether a paragraph box cannot draw everything it holds, or null when the rasterizer refuses the box
    /// outright. A refusal is a refusal either way for the caller, so it is folded into the same "does not fit".
    /// </summary>
    private static bool? Overflows(LayerTextStyle style)
    {
        try
        {
            return TextRasterizer.TextOverflows(style);
        }
        catch (ProjectFormatException)
        {
            return null;
        }
    }

    // ---- top ticker banner ----

    /// <summary>
    /// Authors the breaking-news bug in one undoable step: a full-width bar pinned to the top of the frame,
    /// with the copy on a constant-speed linear scroll that enters past the right edge and leaves past the
    /// left one, so the strip crosses the whole story however long the window is.
    /// </summary>
    /// <param name="doc">The live document to author into.</param>
    /// <param name="tickerText">The copy to scroll; blank copy is refused.</param>
    /// <param name="startFrame">First frame the bar is visible on, inclusive.</param>
    /// <param name="endFrame">First frame it is not visible on, exclusive.</param>
    /// <param name="barHeightPx">Height of the bar in document pixels, 16 through 400.</param>
    /// <param name="barColor">Bar ink and opacity; null keeps the default near-black translucent bar.</param>
    /// <returns>What was written, or <see langword="null"/> when the request was refused and the document was left untouched.</returns>
    public static SmartCaptionLayoutResult? ApplyTopTickerBanner(EditorDocument doc, string tickerText,
        int startFrame, int endFrame, double barHeightPx = DefaultTickerBarHeight, ColorRgba? barColor = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        string copy = CleanText(tickerText);
        if (copy.Length == 0 || copy.Length > MaxTickerLength) return null;
        if (!TryPlanWindow(doc, startFrame, endFrame, out var window)) return null;

        double canvasWidth = doc.Snapshot.Manifest.Width, canvasHeight = doc.Snapshot.Manifest.Height;
        double upper = Math.Min(Math.Max(MinTickerBarHeight, canvasHeight * .4), MaxTickerBarHeight);
        double wanted = double.IsFinite(barHeightPx) ? barHeightPx : DefaultTickerBarHeight;
        int barHeight = (int)Math.Clamp(Math.Round(Math.Clamp(wanted, MinTickerBarHeight, upper)), 1,
            Math.Min(Limits.MaxSide, Math.Max(1, (int)canvasHeight)));
        int barWidth = (int)Math.Clamp(Math.Round(canvasWidth), 1, Limits.MaxSide);

        const string fontName = "Segoe UI";
        const double tracking = 2;
        double size = Math.Clamp(barHeight * .52, MinFontSize, 160);
        // The type is set from the bar, so a bar too short for the line has to shrink it back inside the bar.
        var style = Style(copy, fontName, size, tracking, TextAlignment.Left, TickerInk);
        if (!TryMeasure(style, out var box)) return null;
        for (int attempt = 0; attempt < 3 && box.Height > barHeight - 4; attempt++)
        {
            double next = Math.Max(MinFontSize, size * Math.Max(.1, (barHeight - 4.0) / box.Height));
            if (!(next < size)) break;
            size = next;
            style = Style(copy, fontName, size, tracking, TextAlignment.Left, TickerInk);
            if (!TryMeasure(style, out box)) return null;
        }
        if (box.Height > barHeight - 2) return null;

        var tint = barColor ?? DefaultBarInk;
        double alpha = Channel(tint.Alpha, DefaultBarInk.Alpha);

        long surfaces = (long)barWidth * barHeight + (long)Math.Ceiling(box.Width) * (long)Math.Ceiling(box.Height);
        if (!HasRoom(doc, 2) || !FitsBudget(doc, surfaces)) return null;

        double inset = Math.Clamp(canvasWidth * .01, 2, 24);
        double textTop = Math.Max(0, (barHeight - box.Height) / 2);
        // Off the right edge at the first frame, off the left edge at the last one: a full crossing.
        double textStart = canvasWidth + inset;
        double textEnd = -box.Width - inset;

        var ids = new List<Guid>(2);
        int keyframes = 0;
        bool ok = true;

        var edit = doc.PrepareAutomation(draft =>
        {
            if (!draft.SetAnimationSettings(window.Duration, window.Fps, window.Loop))
            {
                ok = false;
                return;
            }

            var bar = draft.AddShapeLayer(new ShapeStyle
            {
                Kind = ShapeKind.Rectangle,
                Red = Channel(tint.Red, DefaultBarInk.Red),
                Green = Channel(tint.Green, DefaultBarInk.Green),
                Blue = Channel(tint.Blue, DefaultBarInk.Blue),
                CornerRadius = 0,
            }, barWidth, barHeight, new PointD(0, 0));
            bar.Name = TickerBarLayerName;
            bar.Opacity = alpha;
            if (!draft.SetAnimationClip(bar.Id, window.Start, window.End))
            {
                ok = false;
                return;
            }
            ids.Add(bar.Id);

            var text = draft.AddTextLayer(style, new PointD(0, 0));
            if (text is null)
            {
                ok = false;
                return;
            }
            text.Transform.Origin = new PointD(textStart, textTop);
            if (!draft.SetAnimationClip(text.Id, window.Start, window.End))
            {
                ok = false;
                return;
            }
            ids.Add(text.Id);
            double half = text.Transform.Size.Width / 2;
            keyframes += KeyValue(draft, text.Id, window.Start, AnimationProperty.PositionX, textStart + half, Linear);
            keyframes += KeyValue(draft, text.Id, window.Last, AnimationProperty.PositionX, textEnd + half, Linear);

            draft.Snapshot.Manifest.ActiveLayerId = text.Id;
        }, "ApplyTopTickerBanner");

        if (!ok || !edit.Commit()) return null;
        return new SmartCaptionLayoutResult(TopTickerBannerEffect, window.Start, window.End, ids.Count, keyframes, ids)
        {
            Bounds = new CaptionBox(0, 0, barWidth, barHeight),
        };
    }

    // ---- word highlight captions ----

    /// <summary>
    /// Lights a phrase up word by word in one undoable step. The words are laid out left to right along one
    /// line as a dimmed resting sentence held for the whole window, and each word also gets a lit copy clipped
    /// to its own even share of the window: it pops in oversized on its first frame, settles on its second,
    /// and hands the light on to the next word when its share ends. That is the karaoke sweep, authored from
    /// ordinary text layers.
    /// </summary>
    /// <param name="doc">The live document to author into.</param>
    /// <param name="words">The words, in reading order; 1 through 16 non-blank words are accepted.</param>
    /// <param name="startFrame">First frame the line is visible on, inclusive.</param>
    /// <param name="endFrame">First frame it is not visible on, exclusive; at least one frame per word.</param>
    /// <param name="highlightColor">Ink of the lit word; null keeps the default warm amber.</param>
    /// <returns>What was written, or <see langword="null"/> when the request was refused and the document was left untouched.</returns>
    public static SmartCaptionLayoutResult? ApplyWordHighlightCaptions(EditorDocument doc,
        IReadOnlyList<string> words, int startFrame, int endFrame, ColorRgba? highlightColor = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (words is null || words.Count is < 1 or > MaxWords) return null;
        if (!TryPlanWindow(doc, startFrame, endFrame, out var window)) return null;

        var copies = new string[words.Count];
        int total = 0;
        for (int index = 0; index < words.Count; index++)
        {
            copies[index] = CleanText(words[index]);
            total += copies[index].Length;
            if (copies[index].Length == 0) return null;
        }
        if (total > MaxTextLength) return null;
        // Every word owns a slice of the window, and a slice needs at least one frame to be lit on.
        if (window.Span < copies.Length) return null;

        double canvasWidth = doc.Snapshot.Manifest.Width, canvasHeight = doc.Snapshot.Manifest.Height;
        const string fontName = "Segoe UI";
        const double tracking = 2;
        double size = Math.Clamp(canvasHeight * .046, 12, 96);
        double maxWidth = canvasWidth * WidthFraction;
        var advances = new double[copies.Length];
        double gap = size * .28, span = 0;
        for (int attempt = 0; attempt < MaxFitAttempts; attempt++)
        {
            gap = size * .28;
            span = gap * (copies.Length - 1);
            for (int index = 0; index < copies.Length; index++)
            {
                if (!TryMeasure(Style(copies[index], fontName, size, tracking, TextAlignment.Left, RestingInk),
                        out var wordBox)) return null;
                // The ink starts one padding inside the box and the box carries a caret's width past the last glyph.
                advances[index] = Math.Max(1, wordBox.Width - 2 * LayerTextStyle.Padding - size * .1);
                span += advances[index];
            }
            if (span <= maxWidth) break;
            double next = Math.Max(MinFontSize, size * maxWidth / span);
            if (!(next < size)) break;
            size = next;
        }
        if (span > maxWidth) return null;

        double lineHeight = Math.Ceiling(size * 1.2 + 2 * LayerTextStyle.Padding);
        double centerY = Math.Clamp(canvasHeight * .8, lineHeight / 2, Math.Max(lineHeight / 2, canvasHeight - lineHeight / 2));
        var lefts = new double[copies.Length];
        double cursor = (canvasWidth - span) / 2;
        for (int index = 0; index < copies.Length; index++)
        {
            lefts[index] = cursor;
            cursor += advances[index] + gap;
        }

        var litInk = Ink(highlightColor, LitInk.Red, LitInk.Green, LitInk.Blue);
        long surfaces = 0;
        foreach (double advance in advances)
            surfaces += 2 * (long)Math.Ceiling(advance + 2 * LayerTextStyle.Padding + size * .1) * (long)lineHeight;
        if (!HasRoom(doc, copies.Length * 2) || !FitsBudget(doc, surfaces)) return null;

        var ids = new List<Guid>(copies.Length * 2);
        int keyframes = 0;
        bool ok = true;

        var edit = doc.PrepareAutomation(draft =>
        {
            if (!draft.SetAnimationSettings(window.Duration, window.Fps, window.Loop))
            {
                ok = false;
                return;
            }

            // The resting line goes in first, so every lit word draws above every resting one.
            for (int index = 0; index < copies.Length; index++)
            {
                var resting = draft.AddTextLayer(
                    Style(copies[index], fontName, size, tracking, TextAlignment.Left, RestingInk), new PointD(0, 0));
                if (resting is null)
                {
                    ok = false;
                    return;
                }
                PlaceInk(resting, lefts[index], centerY);
                resting.Opacity = RestingLevel;
                if (!draft.SetAnimationClip(resting.Id, window.Start, window.End))
                {
                    ok = false;
                    return;
                }
                ids.Add(resting.Id);
                keyframes += KeyFade(draft, resting.Id, window, RestingLevel);
            }

            for (int index = 0; index < copies.Length; index++)
            {
                int slotStart = window.Start + (int)((long)index * window.Span / copies.Length);
                int slotEnd = window.Start + (int)((long)(index + 1) * window.Span / copies.Length);
                if (slotEnd <= slotStart) slotEnd = slotStart + 1;
                var lit = draft.AddTextLayer(
                    Style(copies[index], fontName, size, tracking, TextAlignment.Left, litInk), new PointD(0, 0));
                if (lit is null)
                {
                    ok = false;
                    return;
                }
                PlaceInk(lit, lefts[index], centerY);
                if (!draft.SetAnimationClip(lit.Id, slotStart, slotEnd))
                {
                    ok = false;
                    return;
                }
                ids.Add(lit.Id);

                // A one-frame share has no room for a pop, so it simply holds its lit pose for that frame.
                if (slotEnd - slotStart < 2) continue;
                int settle = Math.Min(slotEnd - 1, slotStart + 1);
                keyframes += KeyValue(draft, lit.Id, slotStart, AnimationProperty.Opacity, PopOpacity, Smooth);
                keyframes += KeyValue(draft, lit.Id, slotStart, AnimationProperty.ScaleX, WordHighlightPopScale, Smooth);
                keyframes += KeyValue(draft, lit.Id, slotStart, AnimationProperty.ScaleY, WordHighlightPopScale, Smooth);
                keyframes += KeyValue(draft, lit.Id, slotStart, AnimationProperty.PositionY, centerY + size * .10, Smooth);
                keyframes += KeyValue(draft, lit.Id, settle, AnimationProperty.Opacity, 1, Smooth);
                keyframes += KeyValue(draft, lit.Id, settle, AnimationProperty.ScaleX, 1, Smooth);
                keyframes += KeyValue(draft, lit.Id, settle, AnimationProperty.ScaleY, 1, Smooth);
                keyframes += KeyValue(draft, lit.Id, settle, AnimationProperty.PositionY, centerY, Smooth);
            }

            draft.Snapshot.Manifest.ActiveLayerId = ids[0];
        }, "ApplyWordHighlightCaptions");

        if (!ok || !edit.Commit()) return null;
        return new SmartCaptionLayoutResult(WordHighlightEffect, window.Start, window.End, ids.Count, keyframes, ids)
        {
            Bounds = new CaptionBox(lefts[0] - LayerTextStyle.Padding, centerY - lineHeight / 2,
                span + 2 * LayerTextStyle.Padding, lineHeight),
        };
    }

    // ---- palette ----

    /// <summary>Primary subtitle ink: clean white, the way broadcast subtitles are printed.</summary>
    private static readonly (double Red, double Green, double Blue) WhiteInk = (1.0, 1.0, 1.0);

    /// <summary>Translation ink: a quieter, slightly cool white so it never competes with the primary line.</summary>
    private static readonly (double Red, double Green, double Blue) SecondaryInk = (.86, .89, .95);

    /// <summary>The plate behind a cinematic subtitle: near black, so it darkens the picture without hiding it.</summary>
    private static readonly (double Red, double Green, double Blue) BackdropInk = (.02, .02, .04);

    /// <summary>The plate behind a subject callout: the same near black at a slightly higher strength.</summary>
    private static readonly (double Red, double Green, double Blue) PlateInk = (.03, .03, .06);

    /// <summary>Callout ink: warm white, which reads over both dark and mid-tone pictures.</summary>
    private static readonly (double Red, double Green, double Blue) CalloutInk = (.98, .98, .96);

    /// <summary>Ticker ink: white, the breaking-news standard.</summary>
    private static readonly (double Red, double Green, double Blue) TickerInk = (.99, .99, 1.0);

    /// <summary>The default near-black bar a breaking-news strip is printed on.</summary>
    private static readonly ColorRgba DefaultBarInk = new(.03, .04, .07, .88);

    /// <summary>Resting word ink: a muted gray so the lit word is what the eye lands on.</summary>
    private static readonly (double Red, double Green, double Blue) RestingInk = (.74, .77, .84);

    /// <summary>The default lit-word accent: warm amber.</summary>
    private static readonly (double Red, double Green, double Blue) LitInk = (1.0, .82, .28);

    /// <summary>How opaque the resting words are drawn, so the light has somewhere to come from.</summary>
    private const double RestingLevel = .55;

    /// <summary>How oversized a word is on the frame it is lit on, before it settles.</summary>
    public const double WordHighlightPopScale = 1.18;

    /// <summary>How transparent a word is on the frame it is lit on, before it settles.</summary>
    private const double PopOpacity = .25;

    /// <summary>The name the subtitle plate is authored under, so the user can find it in the layer list.</summary>
    private const string BackdropLayerName = "Subtitle Backdrop";

    /// <summary>The name a callout's plate is authored under.</summary>
    private const string CalloutPlateLayerName = "Callout Plate";

    /// <summary>The name the breaking-news bar is authored under.</summary>
    private const string TickerBarLayerName = "Ticker Bar";

    // ---- posed bounds ----

    /// <summary>
    /// Where a layer sits on a frame, as an axis-aligned box. The transform's own animation is sampled the
    /// way <see cref="AnimationEvaluator"/> samples it — position keys are the layer's center, scale keys
    /// multiply its base size, rotation keys replace its angle — and the rotated corners are folded into the
    /// box the caller needs to avoid. Motion effects are deliberately left out: they are applied on top of
    /// these keys by the compositor, and a callout is placed against the layer's own authored pose.
    /// </summary>
    private static bool TryPosedBounds(EditorDocument doc, Guid layerId, int frame, out CaptionBox box)
    {
        box = CaptionBox.Empty;
        var layer = doc.Snapshot.Manifest.Layers.FirstOrDefault(candidate => candidate.Id == layerId);
        if (layer is null) return false;
        var basis = layer.Transform;
        if (!basis.IsValid) return false;
        var track = doc.Snapshot.Manifest.Timeline?.Tracks.FirstOrDefault(candidate => candidate.LayerId == layerId);
        int keyFrame = track?.ContentOffsetFrames is { } offset ? frame - track.InFrame + offset : frame;
        double scaleX = track is null ? 1 : AnimationEvaluator.Sample(track.ScaleX, keyFrame, 1);
        double scaleY = track is null ? 1 : AnimationEvaluator.Sample(track.ScaleY, keyFrame, 1);
        double width = basis.Size.Width * scaleX, height = basis.Size.Height * scaleY;
        if (!double.IsFinite(width) || !double.IsFinite(height) || width < 1 || height < 1) return false;
        double centerX = track is null ? basis.Center.X : AnimationEvaluator.Sample(track.PositionX, keyFrame, basis.Center.X);
        double centerY = track is null ? basis.Center.Y : AnimationEvaluator.Sample(track.PositionY, keyFrame, basis.Center.Y);
        double rotation = track is null ? basis.Rotation : AnimationEvaluator.Sample(track.Rotation, keyFrame, basis.Rotation);
        if (!double.IsFinite(centerX) || !double.IsFinite(centerY) || !double.IsFinite(rotation)) return false;
        double radians = rotation % 360 * Math.PI / 180;
        double cos = Math.Abs(Math.Cos(radians)), sin = Math.Abs(Math.Sin(radians));
        double halfWidth = (width * cos + height * sin) / 2, halfHeight = (width * sin + height * cos) / 2;
        box = new CaptionBox(centerX - halfWidth, centerY - halfHeight, 2 * halfWidth, 2 * halfHeight);
        return true;
    }

    // ---- keyframes ----

    /// <summary>
    /// Writes the fade a caption layer carries: transparent on the window's first frame, up to
    /// <paramref name="level"/> once it has eased in, held through the middle, and back to transparent on the
    /// last frame. A window too short to breathe is left without keys, which the clip alone already describes.
    /// </summary>
    private static int KeyFade(EditorDocument draft, Guid layerId, in Window window, double level = 1)
    {
        int start = window.Start, last = window.Last;
        if (last <= start) return 0;
        int span = last - start + 1;
        int fade = Math.Clamp(span / 8, 1, MaxFadeFrames);
        int enter = Math.Min(last, start + fade);
        int exit = Math.Max(enter, last - fade);
        int written = KeyOpacity(draft, layerId, start, 0);
        if (enter > start) written += KeyOpacity(draft, layerId, enter, level);
        if (exit > enter) written += KeyOpacity(draft, layerId, exit, level);
        if (last > exit) written += KeyOpacity(draft, layerId, last, 0);
        return written;
    }

    /// <summary>
    /// Writes the entrance a callout carries: the layer starts <paramref name="offset"/> document pixels
    /// toward the subject and eases onto its mark, which is what makes the annotation read as arriving from
    /// the shot rather than appearing on top of it.
    /// </summary>
    private static int KeySlide(EditorDocument draft, Guid layerId, in Window window, double restingX, double offset)
    {
        int start = window.Start, last = window.Last;
        if (last <= start) return 0;
        int slide = Math.Clamp((last - start + 1) / 6, 1, MaxSlideFrames);
        int enter = Math.Min(last, start + slide);
        int written = KeyValue(draft, layerId, start, AnimationProperty.PositionX, restingX - offset, Smooth);
        if (enter > start) written += KeyValue(draft, layerId, enter, AnimationProperty.PositionX, restingX, Smooth);
        return written;
    }

    private static int KeyOpacity(EditorDocument draft, Guid layerId, int frame, double value) =>
        KeyValue(draft, layerId, frame, AnimationProperty.Opacity, value, Smooth);

    private static int KeyValue(EditorDocument draft, Guid layerId, int frame, AnimationProperty property,
        double value, string interpolation) =>
        draft.SetAnimationKeys(layerId, frame, new Dictionary<AnimationProperty, double>(1) { [property] = value },
            interpolation) ? 1 : 0;

    // ---- text helpers ----

    /// <summary>Folds copy onto one line: runs of whitespace become single spaces.</summary>
    private static string CleanText(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        string[] words = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return words.Length == 0 ? "" : string.Join(" ", words);
    }

    /// <summary>The style a caption rasterizes from.</summary>
    private static LayerTextStyle Style(string content, string fontName, double size, double tracking,
        TextAlignment alignment, (double Red, double Green, double Blue) ink) => new()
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
    /// Measures a style exactly the way the rasterizer will, so a caption learns its box before a layer
    /// exists. False for a style the format would refuse or a box that cannot be rasterized.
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

    /// <summary>
    /// Shrinks a line until it fits the width it has to live in. Each pass is one proportional step on the
    /// measured width; the padding and the caret's width a text box adds do not shrink with the type, so a
    /// line that only just fits needs a few passes to settle, and the floor is <see cref="MinFontSize"/>.
    /// </summary>
    private static bool TryFit(string fontName, double tracking, string content, double preferredSize,
        double maxWidth, out double size)
    {
        size = preferredSize;
        if (!TryMeasure(Style(content, fontName, size, tracking, TextAlignment.Left, WhiteInk), out var box))
            return false;
        for (int attempt = 0; attempt < MaxFitAttempts && box.Width > maxWidth; attempt++)
        {
            double next = Math.Max(MinFontSize, size * maxWidth / box.Width);
            if (!(next < size)) break;
            size = next;
            if (!TryMeasure(Style(content, fontName, size, tracking, TextAlignment.Left, WhiteInk), out box))
                return false;
        }
        return box.Width <= maxWidth + .5;
    }

    /// <summary>Reads an optional [red, green, blue] ink; unusable channels fall back per channel.</summary>
    private static (double Red, double Green, double Blue) Ink(ColorRgba? color, double red, double green, double blue)
    {
        if (color is not { } value) return (red, green, blue);
        return (Channel(value.Red, red), Channel(value.Green, green), Channel(value.Blue, blue));
    }

    private static double Channel(double value, double fallback) => double.IsFinite(value) ? Math.Clamp(value, 0, 1) : fallback;

    /// <summary>Centers a layer's unrotated bounds on the requested document point.</summary>
    private static void CenterOn(ProjectLayerRecord layer, double centerX, double centerY) =>
        layer.Transform.Origin = new PointD(centerX - layer.Transform.Size.Width / 2,
            centerY - layer.Transform.Size.Height / 2);

    /// <summary>
    /// Lines one word up on a shared line: the rasterizer insets the glyphs by one padding inside the layer
    /// box, so the box starts one padding to the left of the ink's own left edge.
    /// </summary>
    private static void PlaceInk(ProjectLayerRecord layer, double inkLeft, double centerY) =>
        layer.Transform.Origin = new PointD(inkLeft - LayerTextStyle.Padding,
            centerY - layer.Transform.Size.Height / 2);

    // ---- automation plumbing ----

    /// <summary>Where a caption sits on the timeline: its inclusive first frame, exclusive last one and the timeline it needs.</summary>
    private readonly record struct Window(int Start, int End, int Fps, int Duration, bool Loop)
    {
        /// <summary>How many frames the window holds.</summary>
        public int Span => End - Start;

        /// <summary>The last frame the window is visible on.</summary>
        public int Last => End - 1;
    }

    /// <summary>
    /// Whether a window can hold a caption at all: inside the timeline and at least two frames long. The
    /// returned timeline is long enough to hold the window without shrinking the current one, and keeps the
    /// document's own rate and loop setting.
    /// </summary>
    private static bool TryPlanWindow(EditorDocument doc, int startFrame, int endFrame, out Window window)
    {
        window = default;
        if (startFrame < 0 || endFrame > ProjectTimeline.MaxFrames
            || endFrame < startFrame + (long)MinimumClipFrames) return false;
        var timeline = doc.Snapshot.Manifest.Timeline;
        int fps = timeline is { FramesPerSecond: >= 1 and <= 120 } ? timeline.FramesPerSecond : DefaultFramesPerSecond;
        int duration = Math.Max(timeline?.DurationFrames ?? DefaultTimelineFrames, endFrame);
        if (duration < 1 || duration > ProjectTimeline.MaxFrames) return false;
        window = new Window(startFrame, endFrame, fps, duration, timeline?.Loop ?? true);
        return true;
    }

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
}
