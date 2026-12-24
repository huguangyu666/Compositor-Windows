namespace Compositor.Core;

/// <summary>Which corner <see cref="CreditsAndEndCardLibrary.ApplyCornerWatermark"/> pins its badge to.</summary>
public enum WatermarkCorner
{
    /// <summary>Upper left, inside the safe-area margin.</summary>
    TopLeft,

    /// <summary>Upper right, the default: the corner a broadcaster saves for its bug.</summary>
    TopRight,

    /// <summary>Lower left, above a lower third.</summary>
    BottomLeft,

    /// <summary>Lower right, where a timecode stamp usually sits.</summary>
    BottomRight,
}

/// <summary>
/// What one of the three finishing calls wrote, for an MCP caller that has to report the result
/// without walking the timeline itself. <see cref="EndFrame"/> is exclusive, so the authored frames
/// are exactly <c>[StartFrame, EndFrame)</c>.
/// </summary>
public sealed record CreditsEndCardResult(
    string Operation, int LayerCount, int KeyframeCount, int StartFrame, int EndFrame, IReadOnlyList<Guid> LayerIds);

/// <summary>
/// The three finishing touches every cut needs before it goes out: a movie end-credit roll, a
/// semi-transparent corner watermark, and a platform end card. Native, procedural authoring with no
/// external asset.
/// <para>
/// <see cref="ApplyScrollingCredits"/> typesets a cast list as two welded columns — roles
/// right-aligned, names left-aligned, one shared line height — over a black plate whose edges
/// dissolve into the shot, and scrolls the whole block from below the frame to above it on a single
/// linear ramp, so the speed of the roll is constant by construction rather than by sampling.
/// <see cref="ApplyCornerWatermark"/> pins a faint chip to one of the four corners for a window of
/// frames, the way a dubbing or review copy carries its marker. <see cref="ApplyEndCardLayout"/>
/// builds the two-frame recommendation card a video platform ends on, with the headline and the call
/// to action popping in one after the other.
/// </para>
/// <para>
/// Every call opens one detached automation draft, writes its layers, clips and keys there, and
/// publishes a single history step: one <c>Undo()</c> puts the document back exactly as it was,
/// timeline included. Every layer is clipped on <c>[startFrame, endFrame)</c> with
/// <see cref="EditorDocument.SetAnimationClip"/>, and every key lands on a frame inside that window,
/// so a frame before or after the window renders byte identical to the untouched document. Nothing
/// is written when a request is refused — a window that cannot hold a clip, blank or oversized copy,
/// an unknown corner, a document without room for the layers — returns <see langword="null"/> and
/// leaves the document alone. Every layer stays ordinary editable content: the text can be retyped,
/// restyled and moved afterwards with the normal tools.
/// </para>
/// </summary>
public static class CreditsAndEndCardLibrary
{
    // --- Public limits and defaults ---

    /// <summary>Shortest window a finishing call accepts: a clip has to stay open for one frame.</summary>
    public const int MinimumClipFrames = 2;

    /// <summary>Frame rate used when the document has no timeline yet, the project default.</summary>
    public const int DefaultFramesPerSecond = 24;

    /// <summary>Timeline length created when the document has no timeline yet, in frames.</summary>
    public const int DefaultTimelineFrames = 240;

    /// <summary>Most cast entries one roll typesets; a longer list is refused rather than truncated.</summary>
    public const int MaxCreditsEntries = 40;

    /// <summary>Longest line of copy accepted, in UTF-16 units; longer copy is refused.</summary>
    public const int MaxTextLength = 200;

    /// <summary>Watermark opacity when the caller does not choose one: readable, never loud.</summary>
    public const double DefaultWatermarkOpacity = .45;

    /// <summary>Faintest watermark a request can ask for; below this the mark stops existing.</summary>
    public const double MinWatermarkOpacity = .05;

    /// <summary>The four corners <see cref="TryParseCorner"/> accepts, in their canonical spelling.</summary>
    public static IReadOnlyList<string> CornerNames { get; } = ["top-left", "top-right", "bottom-left", "bottom-right"];

    // --- Fixed tuning ---

    /// <summary>Longest fade written at either end of a layer, in frames.</summary>
    private const int MaxFadeFrames = 10;

    /// <summary>Smallest type the fit-to-width pass will shrink to, so copy never vanishes.</summary>
    private const double MinFontSize = 6;

    /// <summary>Baseline spacing of a roll line, as a multiple of its size; both columns share it.</summary>
    private const double RollLeading = 1.42;

    /// <summary>Share of the frame whose edges the black plate spends dissolving into the shot.</summary>
    private const double BackdropEdgeFraction = .07;

    /// <summary>Side margin the credit columns may not run past, as a fraction of the canvas width.</summary>
    private const double ColumnMarginFraction = .05;

    /// <summary>Gap between the two credit columns, as a fraction of the canvas width.</summary>
    private const double ColumnGutterFraction = .02;

    /// <summary>Face of the roll, the subtitle face the rest of the editor typesets with.</summary>
    private const string RollFontName = "Segoe UI";

    /// <summary>Face of a title or a headline: a serif reads as credits, and falls back cleanly if absent.</summary>
    private const string TitleFontName = "Georgia";

    /// <summary>Keys of the roll and of every fade, which hold a constant speed or a straight ramp.</summary>
    private const string Linear = "linear";

    /// <summary>Keys of a pop-in, which eases out of the entrance and onto the settle.</summary>
    private const string Smooth = "smooth";

    /// <summary>Ink of a role in the roll: quieter than the name it introduces.</summary>
    private static readonly AdjustmentColor RoleInk = new(.66, .68, .74);

    /// <summary>Ink of a name in the roll, and of the watermark: the brightest thing on the card.</summary>
    private static readonly AdjustmentColor BrightInk = new(.97, .98, 1.0);

    /// <summary>Ink of the title above the roll, a warm white rather than a flat one.</summary>
    private static readonly AdjustmentColor TitleInk = new(.95, .92, .84);

    /// <summary>Color of the plate behind the watermark, dark enough to hold any picture.</summary>
    private static readonly AdjustmentColor ChipInk = new(.04, .04, .05);

    /// <summary>Interior of an end-card frame: nearly black, so the copy on it reads.</summary>
    private static readonly AdjustmentColor CardInk = new(.05, .05, .07);

    /// <summary>Accent of the end card when the caller does not choose one, a warm gold.</summary>
    private static readonly AdjustmentColor DefaultAccent = new(.96, .82, .38);

    /// <summary>Share of the canvas the end-card frame spans on each side.</summary>
    private const double CardMarginFraction = .055;

    /// <summary>Gap between the two end-card frames, as a fraction of the canvas width.</summary>
    private const double CardGapFraction = .035;

    /// <summary>Tallest an end-card frame may be, as a fraction of the canvas height.</summary>
    private const double CardHeightFraction = .46;

    /// <summary>Shortest an end-card frame may be, as a fraction of the canvas height.</summary>
    private const double CardMinHeightFraction = .18;

    /// <summary>Alpha of an end-card frame's interior, so the shot still shows through it.</summary>
    private const double CardFillAlpha = .66;

    /// <summary>How much of the frame the end-card scrim buries, leaving the last shot visible.</summary>
    private const double EndCardScrimAlpha = .84;

    /// <summary>Where a pop-in starts: the headline swells into place from this much of its own size.</summary>
    private const double HeadlinePopFrom = .82;

    /// <summary>How far past its own size a headline overshoots before it settles.</summary>
    private const double HeadlineOvershoot = 1.055;

    /// <summary>Where a frame's own pop starts: a card grows into place instead of appearing.</summary>
    private const double CardPopFrom = .97;

    /// <summary>Where the call to action's pop starts, quieter than the headline's.</summary>
    private const double CallToActionPopFrom = .88;

    /// <summary>How far the call to action overshoots before it settles.</summary>
    private const double CallToActionOvershoot = 1.035;

    /// <summary>Opacity of the chip behind the watermark relative to the mark itself.</summary>
    private const double ChipOpacityShare = .62;

    // ---- corner parsing ----

    /// <summary>
    /// Reads a corner: <c>top-right</c>, <c>top_right</c>, <c>TopRight</c> and every other separator
    /// land on the same corner, so a client cannot miss by punctuation alone. A blank or unrecognized
    /// spelling returns <see langword="false"/> and leaves <paramref name="corner"/> on the default.
    /// </summary>
    public static bool TryParseCorner(string? text, out WatermarkCorner corner)
    {
        corner = WatermarkCorner.TopRight;
        if (string.IsNullOrWhiteSpace(text)) return false;
        string wanted = Squash(text);
        foreach (var candidate in Enum.GetValues<WatermarkCorner>())
        {
            if (!string.Equals(Squash(candidate.ToString()), wanted, StringComparison.Ordinal)) continue;
            corner = candidate;
            return true;
        }
        return false;
    }

    /// <summary>The letters and digits of a spelling, lowercased, so separators stop mattering.</summary>
    private static string Squash(string text)
    {
        var builder = new System.Text.StringBuilder(text.Length);
        foreach (char character in text)
            if (char.IsLetterOrDigit(character)) builder.Append(char.ToLowerInvariant(character));
        return builder.ToString();
    }

    // ---- scrolling credits ----

    /// <summary>
    /// Typesets a movie end-credit roll in one undoable step: a black plate whose top and bottom
    /// edges dissolve into the shot, an optional serif title above it, and the cast list as two
    /// columns — roles right-aligned, names left-aligned, both sharing one line height so every row
    /// stays welded together. The whole block scrolls from just below the frame to just above it on
    /// two linear position keys, which is a constant-speed roll, and fades in and out inside its own
    /// window. The document's frame rate and existing clip length are kept; the timeline only grows
    /// when the roll needs more frames.
    /// </summary>
    /// <param name="doc">The live document to author into.</param>
    /// <param name="entries">Cast pairs in roll order. A pair with neither a role nor a name is skipped.</param>
    /// <param name="startFrame">First frame the roll is visible on, inclusive.</param>
    /// <param name="endFrame">First frame it is not visible on, exclusive.</param>
    /// <param name="title">Optional headline set above the cast list and scrolling with it.</param>
    /// <returns>What was written, or <see langword="null"/> when the request was refused and the document was left untouched.</returns>
    public static CreditsEndCardResult? ApplyScrollingCredits(EditorDocument doc,
        IReadOnlyList<(string Role, string Name)> entries, int startFrame, int endFrame, string? title = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        ArgumentNullException.ThrowIfNull(entries);
        if (!ValidWindow(startFrame, endFrame) || entries.Count > MaxCreditsEntries) return null;

        var roles = new List<string>(entries.Count);
        var names = new List<string>(entries.Count);
        foreach (var entry in entries)
        {
            string role = Clean(entry.Role);
            string name = Clean(entry.Name);
            if (role.Length == 0 && name.Length == 0) continue;
            if (role.Length > MaxTextLength || name.Length > MaxTextLength) return null;
            roles.Add(role);
            names.Add(name);
        }
        if (roles.Count == 0) return null;

        string heading = Clean(title ?? "");
        if (heading.Length > MaxTextLength) return null;

        int width = doc.Snapshot.Manifest.Width, height = doc.Snapshot.Manifest.Height;
        double margin = Math.Clamp(width * ColumnMarginFraction, 6, 260);
        double gutter = Math.Max(4, width * ColumnGutterFraction);
        double limit = Math.Max(1, width / 2.0 - margin - gutter / 2);
        double size = Math.Clamp(height * .026, 9, 54);
        double leading = size * RollLeading;

        var roleSpec = new CopySpec(string.Join("\n", roles), RollFontName, size, 1, TextAlignment.Right, RoleInk, leading);
        var nameSpec = new CopySpec(string.Join("\n", names), RollFontName, size, 0, TextAlignment.Left, BrightInk, leading);
        if (!TryMeasure(roleSpec.Style(), out var roleBox) || !TryMeasure(nameSpec.Style(), out var nameBox)) return null;
        // Both columns share one size: one proportional step on the wider of the two keeps them level.
        double widest = Math.Max(roleBox.Width, nameBox.Width);
        if (widest > limit)
        {
            double shrunk = Math.Max(MinFontSize, size * limit / widest);
            if (shrunk < size)
            {
                size = shrunk;
                roleSpec = roleSpec.WithSize(size);
                nameSpec = nameSpec.WithSize(size);
                if (!TryMeasure(roleSpec.Style(), out roleBox) || !TryMeasure(nameSpec.Style(), out nameBox)) return null;
            }
        }

        CopySpec? titleSpec = null;
        SizeD titleBox = default;
        if (heading.Length > 0)
        {
            var spec = new CopySpec(heading, TitleFontName, Math.Clamp(height * .055, 10, 140), 2, TextAlignment.Center,
                TitleInk, 0);
            if (!Fits(spec, Math.Max(1, width - 2 * margin), out var fitted, out titleBox)) return null;
            titleSpec = fitted;
        }

        int layers = titleSpec is null ? 3 : 4;
        if (!HasRoom(doc, layers)) return null;
        var backdrop = BackdropSurface(width, height, 1);
        if (!FitsBudget(doc, (width, height), Size(roleBox), Size(nameBox), titleSpec is null ? (0, 0) : Size(titleBox)))
            return null;

        int fps = FramesPerSecond(doc);
        int duration = Duration(doc, endFrame);
        bool loop = doc.Snapshot.Manifest.Timeline?.Loop ?? true;
        double halfGutter = gutter / 2;
        var ids = new List<Guid>(layers);
        int keyframes = 0;
        bool ok = true;

        var edit = doc.PrepareAutomation(draft =>
        {
            if (!draft.SetAnimationSettings(duration, fps, loop))
            {
                ok = false;
                return;
            }

            // The card sits on top of the shot: the plate goes above every existing layer, and the
            // roll above the plate, because an import lands directly above the active layer.
            draft.Snapshot.Manifest.ActiveLayerId = null;
            var plate = draft.ImportImage(backdrop, "Credits Backdrop");
            Place(plate, width / 2.0, height / 2.0);
            ok &= draft.SetAnimationClip(plate.Id, startFrame, endFrame);
            ids.Add(plate.Id);
            keyframes += Fade(draft, plate.Id, startFrame, endFrame, 1, ref ok);

            var roleLayer = draft.AddTextLayer(roleSpec.Style(), new PointD(0, 0));
            var nameLayer = draft.AddTextLayer(nameSpec.Style(), new PointD(0, 0));
            var titleLayer = titleSpec is { } spec ? draft.AddTextLayer(spec.Style(), new PointD(0, 0)) : null;
            if (roleLayer is null || nameLayer is null || titleSpec is not null && titleLayer is null)
            {
                ok = false;
                return;
            }
            if (titleLayer is not null) ids.Add(titleLayer.Id);
            ids.Add(roleLayer.Id);
            ids.Add(nameLayer.Id);

            // The block is one rigid body: the title, a gap, then the two columns of one line height.
            double columnsHeight = Math.Max(roleLayer.Transform.Size.Height, nameLayer.Transform.Size.Height);
            double titleHeight = titleLayer?.Transform.Size.Height ?? 0;
            double titleGap = titleLayer is null ? 0 : Math.Max(4, height * .02);
            double blockHeight = titleHeight + titleGap + columnsHeight;
            double columnCenter = titleHeight + titleGap + columnsHeight / 2;
            // Unanimated, the block rests centered on the canvas, which is where an editing scrub shows it.
            double restTop = (height - blockHeight) / 2;

            // The text boxes carry a padding of their own, so each column is nudged by it and the
            // visible glyphs end up exactly `gutter` apart.
            AlignRight(roleLayer, width / 2.0 - halfGutter + LayerTextStyle.Padding, restTop + columnCenter);
            AlignLeft(nameLayer, width / 2.0 + halfGutter - LayerTextStyle.Padding, restTop + columnCenter);
            if (titleLayer is not null) Place(titleLayer, width / 2.0, restTop + titleHeight / 2);

            // Below the frame at the first authored frame, above it at the last: every row crosses the
            // whole picture once, at one speed, because those two keys are the only position keys.
            double from = height + columnCenter, to = -blockHeight + columnCenter;
            foreach (var layer in new[] { roleLayer, nameLayer })
            {
                ok &= draft.SetAnimationClip(layer.Id, startFrame, endFrame);
                keyframes += Scroll(draft, layer.Id, startFrame, endFrame, from, to, ref ok);
            }
            if (titleLayer is not null)
            {
                double titleFrom = height + titleHeight / 2, titleTo = -blockHeight + titleHeight / 2;
                ok &= draft.SetAnimationClip(titleLayer.Id, startFrame, endFrame);
                keyframes += Scroll(draft, titleLayer.Id, startFrame, endFrame, titleFrom, titleTo, ref ok);
            }

            draft.Snapshot.Manifest.ActiveLayerId = titleLayer?.Id ?? roleLayer.Id;
        }, "ApplyScrollingCredits");

        if (!ok || !edit.Commit()) return null;
        return new CreditsEndCardResult("credits", ids.Count, keyframes, startFrame, endFrame, ids);
    }

    /// <summary>
    /// Writes one layer of the roll: the whole scroll as two linear position keys, and a fade at
    /// either end of the window. The opacities never leave the clip, and neither do the positions,
    /// so the roll cannot bleed into a frame it does not own.
    /// </summary>
    private static int Scroll(EditorDocument draft, Guid layerId, int startFrame, int endFrame, double from, double to,
        ref bool ok)
    {
        int last = endFrame - 1;
        int fade = Math.Clamp((last - startFrame) / 8, 1, MaxFadeFrames);
        int reveal = Math.Min(last, startFrame + fade);
        int conceal = Math.Max(reveal, last - fade);
        int written = 0;
        written += Write(draft, layerId, startFrame, Two(AnimationProperty.PositionY, from, AnimationProperty.Opacity, 0),
            Linear, ref ok);
        if (reveal > startFrame) written += Write(draft, layerId, reveal, One(AnimationProperty.Opacity, 1), Linear, ref ok);
        if (conceal > reveal) written += Write(draft, layerId, conceal, One(AnimationProperty.Opacity, 1), Linear, ref ok);
        // A window of two frames has no room for a fade out: the roll simply stops on its last frame.
        var end = One(AnimationProperty.PositionY, to);
        if (last > conceal) end[AnimationProperty.Opacity] = 0;
        written += Write(draft, layerId, last, end, Linear, ref ok);
        return written;
    }

    // ---- corner watermark ----

    /// <summary>
    /// Pins a semi-transparent badge to one corner of the frame for a window of frames, in one
    /// undoable step: a rounded plate in a deep charcoal, the copy in a bright ink on top of it, both
    /// faded in and out inside their own clip. It is the mark a review copy, a screener or a dub
    /// carries, so it stays faint enough to read the picture through and strong enough to survive a
    /// re-encode. Opacity applies to the copy; the plate behind it stays dimmer by share.
    /// </summary>
    /// <param name="doc">The live document to author into.</param>
    /// <param name="text">The mark itself, such as a handle, a timestamp or a project name.</param>
    /// <param name="startFrame">First frame the badge is visible on, inclusive.</param>
    /// <param name="endFrame">First frame it is not visible on, exclusive.</param>
    /// <param name="corner">One of <c>top-left</c>, <c>top-right</c>, <c>bottom-left</c>, <c>bottom-right</c>.</param>
    /// <param name="opacity">Opacity of the copy, 0.05-1; a non-finite value falls back to 0.45.</param>
    /// <returns>What was written, or <see langword="null"/> when the request was refused and the document was left untouched.</returns>
    public static CreditsEndCardResult? ApplyCornerWatermark(EditorDocument doc, string text, int startFrame,
        int endFrame, string corner = "top-right", double opacity = DefaultWatermarkOpacity)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!ValidWindow(startFrame, endFrame)) return null;
        string content = Clean(text);
        if (content.Length is 0 || content.Length > MaxTextLength) return null;
        if (!TryParseCorner(corner, out var anchor)) return null;
        double level = double.IsFinite(opacity) ? Math.Clamp(opacity, MinWatermarkOpacity, 1) : DefaultWatermarkOpacity;

        int width = doc.Snapshot.Manifest.Width, height = doc.Snapshot.Manifest.Height;
        double size = Math.Clamp(height * .022, 8, 40);
        double edge = Math.Clamp(Math.Min(width, height) * .045, 4, 160);
        double spare = Math.Max(1, width - 2 * edge);
        var spec = new CopySpec(content, RollFontName, size, 1.5, TextAlignment.Center, BrightInk, size * 1.3);
        if (!Fits(spec, spare, out var fitted, out var box)) return null;
        // The plate needs room of its own inside the margin, so the copy is fitted again once the
        // first measurement has told the plate how much that room is.
        double pad = Math.Max(3, box.Height * .3);
        if (!Fits(fitted, Math.Max(1, spare - 2 * pad), out fitted, out box)) return null;
        pad = Math.Max(3, box.Height * .3);

        // The plate is the measured text box plus a margin of its own, so the copy never touches it.
        int plateWidth = (int)Math.Ceiling(box.Width + pad * 2);
        int plateHeight = (int)Math.Ceiling(box.Height + Math.Max(2, box.Height * .28));
        bool left = anchor is WatermarkCorner.TopLeft or WatermarkCorner.BottomLeft;
        bool top = anchor is WatermarkCorner.TopLeft or WatermarkCorner.TopRight;
        double centerX = left ? edge + plateWidth / 2.0 : width - edge - plateWidth / 2.0;
        double centerY = top ? edge + plateHeight / 2.0 : height - edge - plateHeight / 2.0;

        if (!HasRoom(doc, 2) || !FitsBudget(doc, (plateWidth, plateHeight), Size(box))) return null;

        int fps = FramesPerSecond(doc);
        int duration = Duration(doc, endFrame);
        bool loop = doc.Snapshot.Manifest.Timeline?.Loop ?? true;
        double chip = level * ChipOpacityShare;
        var ids = new List<Guid>(2);
        int keyframes = 0;
        bool ok = true;

        var edit = doc.PrepareAutomation(draft =>
        {
            if (!draft.SetAnimationSettings(duration, fps, loop))
            {
                ok = false;
                return;
            }

            var plate = draft.AddShapeLayer(new ShapeStyle
            {
                Kind = ShapeKind.Rectangle,
                Red = ChipInk.Red,
                Green = ChipInk.Green,
                Blue = ChipInk.Blue,
                CornerRadius = plateHeight * .38,
            }, plateWidth, plateHeight, new PointD(centerX - plateWidth / 2.0, centerY - plateHeight / 2.0));
            plate.Name = "Watermark Plate";
            ids.Add(plate.Id);
            ok &= draft.SetAnimationClip(plate.Id, startFrame, endFrame);
            keyframes += Fade(draft, plate.Id, startFrame, endFrame, chip, ref ok);

            var mark = draft.AddTextLayer(fitted.Style(), new PointD(0, 0));
            if (mark is null)
            {
                ok = false;
                return;
            }
            Place(mark, centerX, centerY);
            ids.Add(mark.Id);
            ok &= draft.SetAnimationClip(mark.Id, startFrame, endFrame);
            keyframes += Fade(draft, mark.Id, startFrame, endFrame, level, ref ok);
            draft.Snapshot.Manifest.ActiveLayerId = mark.Id;
        }, "ApplyCornerWatermark");

        if (!ok || !edit.Commit()) return null;
        return new CreditsEndCardResult("watermark", ids.Count, keyframes, startFrame, endFrame, ids);
    }

    // ---- end card ----

    /// <summary>
    /// Builds the end card a video platform ends on, in one undoable step: a scrim that darkens the
    /// last shot without hiding it, two equally sized recommendation frames side by side, each a
    /// rounded accent border around a nearly black interior, the headline inside the left frame and
    /// the call to action inside the right one. The frames grow into place, then the headline pops in
    /// oversized and settles, and the call to action follows a few frames behind.
    /// </summary>
    /// <param name="doc">The live document to author into.</param>
    /// <param name="headline">Main title, typeset large in the left frame.</param>
    /// <param name="callToAction">Subtitle, typeset smaller in the right frame.</param>
    /// <param name="startFrame">First frame the card is visible on, inclusive.</param>
    /// <param name="endFrame">First frame it is not visible on, exclusive.</param>
    /// <param name="accentColor">Border accent; an invalid color falls back to a warm gold.</param>
    /// <returns>What was written, or <see langword="null"/> when the request was refused and the document was left untouched.</returns>
    public static CreditsEndCardResult? ApplyEndCardLayout(EditorDocument doc, string headline, string callToAction,
        int startFrame, int endFrame, ColorRgba? accentColor = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!ValidWindow(startFrame, endFrame)) return null;
        string main = Clean(headline);
        string call = Clean(callToAction);
        if (main.Length is 0 or > MaxTextLength || call.Length is 0 or > MaxTextLength) return null;
        var accent = accentColor is { IsValid: true } chosen
            ? new AdjustmentColor(chosen.Red, chosen.Green, chosen.Blue)
            : DefaultAccent;

        int width = doc.Snapshot.Manifest.Width, height = doc.Snapshot.Manifest.Height;
        double margin = Math.Clamp(width * CardMarginFraction, 8, 240);
        double gap = Math.Clamp(width * CardGapFraction, 6, 160);
        double cardWidth = (width - 2 * margin - gap) / 2;
        if (!(cardWidth >= 16)) return null;
        double cardHeight = Math.Min(height * CardHeightFraction,
            Math.Max(height * CardMinHeightFraction, cardWidth * 9 / 16));
        if (!(cardHeight >= 8)) return null;
        double cardTop = (height - cardHeight) / 2;
        double inner = Math.Max(1, cardWidth * .82);

        var headlineSpec = new CopySpec(main, TitleFontName, Math.Clamp(cardHeight * .20, 9, 120), 1,
            TextAlignment.Center, BrightInk, 0);
        if (!Fits(headlineSpec, inner, out var fittedHeadline, out var headlineBox)) return null;
        headlineSpec = fittedHeadline;
        var callSpec = new CopySpec(call, RollFontName,
            Math.Clamp(Math.Min(cardHeight * .13, headlineSpec.Size * .62), 7, 64), 1.5, TextAlignment.Center,
            TitleInk, 0);
        if (!Fits(callSpec, inner, out var fittedCall, out var callBox)) return null;
        callSpec = fittedCall;

        int cardPixelsWide = (int)Math.Ceiling(cardWidth), cardPixelsHigh = (int)Math.Ceiling(cardHeight);
        if (!HasRoom(doc, 5)
            || !FitsBudget(doc, (width, height), (cardPixelsWide, cardPixelsHigh), (cardPixelsWide, cardPixelsHigh),
                Size(headlineBox), Size(callBox)))
            return null;

        var scrim = BackdropSurface(width, height, EndCardScrimAlpha);
        var leftSurface = CardSurface(cardPixelsWide, cardPixelsHigh, accent);
        var rightSurface = CardSurface(cardPixelsWide, cardPixelsHigh, accent);
        double leftCenter = margin + cardWidth / 2, rightCenter = margin + cardWidth + gap + cardWidth / 2;
        double centerY = cardTop + cardHeight / 2;

        int fps = FramesPerSecond(doc);
        int duration = Duration(doc, endFrame);
        bool loop = doc.Snapshot.Manifest.Timeline?.Loop ?? true;
        var ids = new List<Guid>(5);
        int keyframes = 0;
        bool ok = true;

        var edit = doc.PrepareAutomation(draft =>
        {
            if (!draft.SetAnimationSettings(duration, fps, loop))
            {
                ok = false;
                return;
            }

            draft.Snapshot.Manifest.ActiveLayerId = null;
            var shade = draft.ImportImage(scrim, "End Card Scrim");
            Place(shade, width / 2.0, height / 2.0);
            ok &= draft.SetAnimationClip(shade.Id, startFrame, endFrame);
            ids.Add(shade.Id);
            keyframes += Fade(draft, shade.Id, startFrame, endFrame, 1, ref ok);

            int last = endFrame - 1;
            int span = last - startFrame;
            // The call to action follows the headline, but a two-frame window leaves no room to wait.
            int late = Math.Min(startFrame + Math.Clamp(span / 12, 1, 4), Math.Max(startFrame, last - 1));

            var leftFrame = draft.ImportImage(leftSurface, "End Card Frame A");
            Place(leftFrame, leftCenter, centerY);
            ok &= draft.SetAnimationClip(leftFrame.Id, startFrame, endFrame);
            ids.Add(leftFrame.Id);
            keyframes += Pop(draft, leftFrame.Id, startFrame, endFrame, CardPopFrom, 1, 1, ref ok);

            var rightFrame = draft.ImportImage(rightSurface, "End Card Frame B");
            Place(rightFrame, rightCenter, centerY);
            ok &= draft.SetAnimationClip(rightFrame.Id, startFrame, endFrame);
            ids.Add(rightFrame.Id);
            keyframes += Pop(draft, rightFrame.Id, startFrame, endFrame, CardPopFrom, 1, 1, ref ok);

            var title = draft.AddTextLayer(headlineSpec.Style(), new PointD(0, 0));
            var action = draft.AddTextLayer(callSpec.Style(), new PointD(0, 0));
            if (title is null || action is null)
            {
                ok = false;
                return;
            }
            Place(title, leftCenter, centerY);
            Place(action, rightCenter, centerY);
            ids.Add(title.Id);
            ids.Add(action.Id);
            ok &= draft.SetAnimationClip(title.Id, startFrame, endFrame);
            keyframes += Pop(draft, title.Id, startFrame, endFrame, HeadlinePopFrom, HeadlineOvershoot, 1, ref ok);
            ok &= draft.SetAnimationClip(action.Id, startFrame, endFrame);
            keyframes += Pop(draft, action.Id, late, endFrame, CallToActionPopFrom, CallToActionOvershoot, 1, ref ok);
            draft.Snapshot.Manifest.ActiveLayerId = title.Id;
        }, "ApplyEndCardLayout");

        if (!ok || !edit.Commit()) return null;
        return new CreditsEndCardResult("endcard", ids.Count, keyframes, startFrame, endFrame, ids);
    }

    /// <summary>
    /// The three beats of a pop-in: a shrunken, transparent pose on the first frame, an overshoot one
    /// beat later, then the authored size held to the end, where a short fade takes it back to
    /// nothing. Every frame is folded inside <c>[from, endFrame)</c>, so a short window simply pops
    /// faster.
    /// </summary>
    private static int Pop(EditorDocument draft, Guid layerId, int from, int endFrame, double scaleFrom,
        double overshoot, double target, ref bool ok)
    {
        int last = endFrame - 1;
        int span = Math.Max(1, last - from);
        int peak = Math.Min(last, from + Math.Max(1, span / 6));
        int settle = Math.Min(last, peak + Math.Max(1, span / 8));
        int fade = Math.Clamp(span / 8, 1, MaxFadeFrames);
        int conceal = Math.Max(settle, last - fade);
        int written = Write(draft, layerId, from, Pose(scaleFrom, 0), Smooth, ref ok);
        if (peak > from) written += Write(draft, layerId, peak, Pose(overshoot, target), Smooth, ref ok);
        if (settle > peak) written += Write(draft, layerId, settle, Pose(1, target), Smooth, ref ok);
        // Hold the settled pose until the tail, so the copy is readable instead of drifting out.
        if (conceal > settle) written += Write(draft, layerId, conceal, One(AnimationProperty.Opacity, target),
            Smooth, ref ok);
        if (last > conceal) written += Write(draft, layerId, last, One(AnimationProperty.Opacity, 0), Smooth, ref ok);
        return written;
    }

    /// <summary>
    /// Fades a layer in over its first frames, holds it at <paramref name="target"/>, and fades it out
    /// again before its last one. A window too short for both fades keeps a single frame at the target
    /// rather than never showing at all.
    /// </summary>
    private static int Fade(EditorDocument draft, Guid layerId, int startFrame, int endFrame, double target,
        ref bool ok)
    {
        int last = endFrame - 1;
        int fade = Math.Clamp((last - startFrame) / 8, 1, MaxFadeFrames);
        int reveal = Math.Min(last, startFrame + fade);
        int conceal = Math.Max(reveal, last - fade);
        int written = Write(draft, layerId, startFrame, One(AnimationProperty.Opacity, 0), Linear, ref ok);
        if (reveal > startFrame) written += Write(draft, layerId, reveal, One(AnimationProperty.Opacity, target), Linear, ref ok);
        if (conceal > reveal) written += Write(draft, layerId, conceal, One(AnimationProperty.Opacity, target), Linear, ref ok);
        if (last > conceal) written += Write(draft, layerId, last, One(AnimationProperty.Opacity, 0), Linear, ref ok);
        return written;
    }

    // ---- automation plumbing ----

    /// <summary>Whether a window can hold a clip at all: inside the timeline and at least two frames long.</summary>
    private static bool ValidWindow(int startFrame, int endFrame) =>
        startFrame >= 0 && endFrame <= ProjectTimeline.MaxFrames && endFrame >= startFrame + (long)MinimumClipFrames;

    /// <summary>Frame rate of the document's timeline, or the project default when it has none.</summary>
    private static int FramesPerSecond(EditorDocument doc) =>
        doc.Snapshot.Manifest.Timeline?.FramesPerSecond ?? DefaultFramesPerSecond;

    /// <summary>Timeline length that holds <paramref name="endFrame"/> without shrinking the current one.</summary>
    private static int Duration(EditorDocument doc, int endFrame) =>
        Math.Max(doc.Snapshot.Manifest.Timeline?.DurationFrames ?? DefaultTimelineFrames, endFrame);

    /// <summary>Whether the document has room for <paramref name="layers"/> more layers.</summary>
    private static bool HasRoom(EditorDocument doc, int layers) =>
        doc.Snapshot.Manifest.Layers.Count + (long)layers <= Limits.MaxLayers;

    /// <summary>The integer size a measured box rasterizes to.</summary>
    private static (int Width, int Height) Size(SizeD box) =>
        ((int)Math.Ceiling(box.Width), (int)Math.Ceiling(box.Height));

    /// <summary>
    /// True when the surfaces a call is about to rasterize still fit the per-surface limit and the
    /// document pixel budget, counted the way the automation draft counts them. Generating pixels the
    /// draft would reject afterwards is the one failure path this library must not take.
    /// </summary>
    private static bool FitsBudget(EditorDocument doc, params (int Width, int Height)[] surfaces)
    {
        long used = 0;
        foreach (var image in doc.Snapshot.Images.Values) used += image.PixelCount;
        foreach (var mask in doc.Snapshot.Masks.Values) used += (long)mask.Width * mask.Height;
        foreach (var (surfaceWidth, surfaceHeight) in surfaces)
        {
            if (surfaceWidth <= 0 || surfaceHeight <= 0) continue;
            if (surfaceWidth > Limits.MaxSide || surfaceHeight > Limits.MaxSide) return false;
            long pixels = (long)surfaceWidth * surfaceHeight;
            if (pixels > Limits.MaxSurfacePixels) return false;
            used += pixels;
        }
        return used <= Limits.DocumentPixelBudget;
    }

    /// <summary>Writes one frame of keys and counts what landed; a refused write fails the whole call.</summary>
    private static int Write(EditorDocument draft, Guid layerId, int frame,
        Dictionary<AnimationProperty, double> values, string interpolation, ref bool ok)
    {
        if (frame < 0) return 0;
        if (!draft.SetAnimationKeys(layerId, frame, values, interpolation))
        {
            ok = false;
            return 0;
        }
        return values.Count;
    }

    private static Dictionary<AnimationProperty, double> One(AnimationProperty property, double value) =>
        new(1) { [property] = value };

    private static Dictionary<AnimationProperty, double> Two(AnimationProperty first, double firstValue,
        AnimationProperty second, double secondValue) => new(2)
    {
        [first] = firstValue,
        [second] = secondValue,
    };

    /// <summary>A uniform scale plus an opacity, the pose a pop-in writes.</summary>
    private static Dictionary<AnimationProperty, double> Pose(double scale, double opacity) => new(3)
    {
        [AnimationProperty.ScaleX] = scale,
        [AnimationProperty.ScaleY] = scale,
        [AnimationProperty.Opacity] = opacity,
    };

    /// <summary>Centers a layer's unrotated bounds on the requested document point.</summary>
    private static void Place(ProjectLayerRecord layer, double centerX, double centerY) =>
        layer.Transform.Origin = new PointD(centerX - layer.Transform.Size.Width / 2,
            centerY - layer.Transform.Size.Height / 2);

    /// <summary>Pins a layer's right edge to a document X, which is how the role column is aligned.</summary>
    private static void AlignRight(ProjectLayerRecord layer, double right, double centerY) =>
        layer.Transform.Origin = new PointD(right - layer.Transform.Size.Width,
            centerY - layer.Transform.Size.Height / 2);

    /// <summary>Pins a layer's left edge to a document X, which is how the name column is aligned.</summary>
    private static void AlignLeft(ProjectLayerRecord layer, double left, double centerY) =>
        layer.Transform.Origin = new PointD(left, centerY - layer.Transform.Size.Height / 2);

    // ---- type ----

    /// <summary>
    /// One line of copy, measured and then rasterized from the same numbers: a size, a leading and
    /// the ink. Keeping it a value lets a caller shrink the type to fit a column and then author
    /// exactly what it measured.
    /// </summary>
    private readonly record struct CopySpec(string Text, string FontName, double Size, double Tracking,
        TextAlignment Alignment, AdjustmentColor Color, double Leading)
    {
        /// <summary>The same copy at another size, keeping an authored leading proportional.</summary>
        public CopySpec WithSize(double size)
        {
            double leading = Leading > 0 ? size * RollLeading : 0;
            return this with { Size = size, Leading = leading };
        }

        /// <summary>The style this copy rasterizes from.</summary>
        public LayerTextStyle Style() => new()
        {
            Content = Text,
            FontName = FontName,
            FontSize = Size,
            Tracking = Tracking,
            Leading = Leading,
            Alignment = Alignment,
            Red = Color.Red,
            Green = Color.Green,
            Blue = Color.Blue,
        };
    }

    /// <summary>
    /// Measures a style exactly the way the rasterizer will, so a caller learns its box before the
    /// layer exists. False for a style the format would refuse or a box that cannot be rasterized.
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
    /// Shrinks a line of copy until it fits the width it has to live in. One proportional step is
    /// exact for width, and the size floor keeps the type legible instead of letting it vanish.
    /// </summary>
    private static bool Fits(CopySpec spec, double limit, out CopySpec fitted, out SizeD box)
    {
        fitted = spec;
        if (!TryMeasure(spec.Style(), out box)) return false;
        if (box.Width <= limit) return true;
        double size = Math.Max(MinFontSize, spec.Size * limit / box.Width);
        if (!(size < spec.Size)) return true;
        fitted = spec.WithSize(size);
        return TryMeasure(fitted.Style(), out box);
    }

    /// <summary>Folds copy onto one line: runs of whitespace become single spaces.</summary>
    private static string Clean(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        string[] words = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return words.Length == 0 ? "" : string.Join(" ", words);
    }

    // ---- surfaces ----

    /// <summary>
    /// The plate every finishing call sits on: a black card that is fully opaque through the middle
    /// of the frame and eases to transparent at the very top and bottom, with a slow vertical bias in
    /// the black itself so it reads as a gradient rather than a fill. <paramref name="alpha"/> scales
    /// the whole plate, which is how the end card leaves the last shot visible under its scrim.
    /// </summary>
    private static Surface BackdropSurface(int width, int height, double alpha)
    {
        var surface = new Surface(width, height);
        double edge = Math.Max(1, height * BackdropEdgeFraction);
        for (int y = 0; y < height; y++)
        {
            double cover = Smoothstep(Math.Min(y, height - 1 - y) / edge);
            double ramp = height > 1 ? y / (height - 1.0) : 0;
            double red = .008 + .022 * ramp, green = .008 + .020 * ramp, blue = .012 + .030 * ramp;
            double level = alpha * cover;
            int row = y * surface.Stride;
            for (int x = 0; x < width; x++) WritePremultiplied(surface, row + x * 4, red, green, blue, level);
        }
        return surface;
    }

    /// <summary>
    /// One end-card frame: a softly rounded box with a translucent near-black interior and an accent
    /// border just inside its edge, both antialiased analytically from a signed distance so the card
    /// stays crisp at any canvas size.
    /// </summary>
    private static Surface CardSurface(int width, int height, AdjustmentColor accent)
    {
        var surface = new Surface(width, height);
        double radius = Math.Max(2, Math.Min(width, height) * .08);
        double thickness = Math.Clamp(Math.Min(width, height) * .016, 1.5, 12);
        double border = thickness / 2;
        for (int y = 0; y < height; y++)
        {
            int row = y * surface.Stride;
            for (int x = 0; x < width; x++)
            {
                double distance = RoundedBox(x + .5, y + .5, width, height, radius);
                double fill = Math.Clamp(.5 - distance, 0, 1) * CardFillAlpha;
                double line = Math.Clamp(.5 - (Math.Abs(distance + border) - border), 0, 1);
                double level = line + fill * (1 - line);
                if (!(level > .002)) continue;
                // The border sits over the interior: composite straight, then premultiply once.
                double red = (accent.Red * line + CardInk.Red * fill * (1 - line)) / level;
                double green = (accent.Green * line + CardInk.Green * fill * (1 - line)) / level;
                double blue = (accent.Blue * line + CardInk.Blue * fill * (1 - line)) / level;
                WritePremultiplied(surface, row + x * 4, red, green, blue, level);
            }
        }
        return surface;
    }

    /// <summary>Signed distance to the rounded box (0, 0, width, height); negative inside.</summary>
    private static double RoundedBox(double px, double py, int width, int height, double radius)
    {
        double qx = Math.Abs(px - width / 2.0) - (width / 2.0 - radius);
        double qy = Math.Abs(py - height / 2.0) - (height / 2.0 - radius);
        double outsideX = Math.Max(qx, 0), outsideY = Math.Max(qy, 0);
        return Math.Sqrt(outsideX * outsideX + outsideY * outsideY) + Math.Min(Math.Max(qx, qy), 0) - radius;
    }

    /// <summary>Writes one premultiplied RGBA pixel, the layout every Surface is stored in.</summary>
    private static void WritePremultiplied(Surface surface, int index, double red, double green, double blue,
        double alpha)
    {
        var pixels = surface.Pixels;
        pixels[index] = Channel(red * alpha);
        pixels[index + 1] = Channel(green * alpha);
        pixels[index + 2] = Channel(blue * alpha);
        pixels[index + 3] = Channel(alpha);
    }

    private static byte Channel(double value) =>
        (byte)Math.Round(Math.Clamp(value, 0, 1) * 255, MidpointRounding.AwayFromZero);

    /// <summary>The classic smoothstep of a value already in 0-1.</summary>
    private static double Smoothstep(double value)
    {
        double t = Math.Clamp(value, 0, 1);
        return t * t * (3 - 2 * t);
    }
}
