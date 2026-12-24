namespace Compositor.Core;

/// <summary>
/// What one branding call wrote, for an MCP caller that has to report the result without walking the
/// timeline itself. <see cref="EndFrame"/> is exclusive, so the authored frames are exactly
/// <c>[StartFrame, EndFrame)</c>. <see cref="Rows"/> and <see cref="Columns"/> are the tile grid a
/// diagonal watermark laid out, and 1 x 1 for the calls that write a single mark.
/// </summary>
public sealed record WatermarkBrandingResult(
    string Operation, int LayerCount, int KeyframeCount, int StartFrame, int EndFrame, IReadOnlyList<Guid> LayerIds)
{
    /// <summary>Rows of tiles a diagonal watermark wrote; 1 for the single-mark calls.</summary>
    public int Rows { get; init; } = 1;

    /// <summary>Columns of tiles a diagonal watermark wrote; 1 for the single-mark calls.</summary>
    public int Columns { get; init; } = 1;
}

/// <summary>
/// The four marks a finished or unreleased picture carries: a broadcaster's corner bug, the tiled
/// screener watermark that makes a leak traceable, the social handle bar a creator signs off with, and
/// the review slate that stamps a version and a timecode onto a cut before it goes to notes. Native,
/// procedural authoring with no external asset, the same way
/// <see cref="CreditsAndEndCardLibrary"/> authors a roll and an end card.
/// <para>
/// <see cref="ApplyCornerChannelBug"/> pins a rounded plate with the channel name to one of the four
/// corners and fades it in and out over a caller-chosen number of frames, which is what separates a
/// channel bug from a flat burned-in stamp. <see cref="ApplyDiagonalDraftWatermark"/> tiles the same
/// faint mark across the whole frame on a row-by-column grid, every tile rotated to one angle, so the
/// mark crosses the picture at every seam instead of sitting in one place a crop could lift out.
/// <see cref="ApplySocialHandleBar"/> builds the pill a creator signs off with: a dark bar hugging a
/// bottom corner, an optional platform chip in the accent, and the handle beside it.
/// <see cref="ApplyReviewSlateOverlay"/> typesets the reviewer's information bar — the version, the
/// resolution, the frame rate and the burned-in timecode of the window — as a stacked slate.
/// </para>
/// <para>
/// Every call opens one detached automation draft, writes its layers there and publishes a single
/// history step: one <c>Undo()</c> puts the document back exactly as it was, timeline included. Every
/// layer is clipped on <c>[startFrame, endFrame)</c> with
/// <see cref="EditorDocument.SetAnimationClip"/> and every key lands on a frame inside that window, so
/// a frame before or after the window renders byte identical to the untouched document. Nothing is
/// written when a request is refused — a window that cannot hold a clip, blank or oversized copy, an
/// unknown corner, a tile grid outside its range, a document without room for the layers, a canvas too
/// small for the slate — returns <see langword="null"/> and leaves the document alone. Every layer
/// stays ordinary editable content: the text can be retyped, restyled and moved afterwards with the
/// normal tools.
/// </para>
/// </summary>
public static class WatermarkAndBrandingLibrary
{
    // --- Public limits and defaults ---

    /// <summary>Shortest window a branding call accepts: a clip has to stay open for one frame.</summary>
    public const int MinimumClipFrames = 2;

    /// <summary>Frame rate used when the document has no timeline yet, the project default.</summary>
    public const int DefaultFramesPerSecond = 24;

    /// <summary>Timeline length created when the document has no timeline yet, in frames.</summary>
    public const int DefaultTimelineFrames = 240;

    /// <summary>Longest line of copy accepted, in UTF-16 units; longer copy is refused.</summary>
    public const int MaxTextLength = 200;

    /// <summary>Opacity of a channel bug when the caller does not choose one: legible over any shot.</summary>
    public const double DefaultBugOpacity = .72;

    /// <summary>Opacity of a screener watermark when the caller does not choose one: nearly a ghost.</summary>
    public const double DefaultDraftOpacity = .22;

    /// <summary>Faintest mark a call will author; below this the plate stops showing at all.</summary>
    public const double MinOpacity = .02;

    /// <summary>Angle of a screener watermark when the caller does not choose one, in degrees.</summary>
    public const double DefaultAngleDegrees = -30;

    /// <summary>Fade written at either end of a channel bug when the caller does not choose one.</summary>
    public const int DefaultFadeFrames = 12;

    /// <summary>Longest fade a request can ask for, in frames; a shorter window shortens it further.</summary>
    public const int MaxFadeFrames = 60;

    /// <summary>Rows of tiles a screener watermark writes when the caller does not choose one.</summary>
    public const int DefaultRows = 3;

    /// <summary>Columns of tiles a screener watermark writes when the caller does not choose one.</summary>
    public const int DefaultColumns = 3;

    /// <summary>Most rows one screener grid may hold; a taller grid is refused rather than truncated.</summary>
    public const int MaxRows = 8;

    /// <summary>Most columns one screener grid may hold; a wider grid is refused rather than truncated.</summary>
    public const int MaxColumns = 8;

    // --- Fixed tuning ---

    /// <summary>Smallest type the fit-to-width pass will shrink to, so copy never vanishes.</summary>
    private const double MinFontSize = 6;

    /// <summary>
    /// Baseline to baseline of a single line, as a multiple of its size. The type's own Auto is 1.2, and
    /// every mark here is one line, so it is written out: a leading under the size squeezes the line into
    /// its own glyphs, and the box the plate is measured from comes out too short.
    /// </summary>
    private const double DefaultLeadingRatio = 1.2;

    /// <summary>Fade at either end of a social bar and of a review slate, in frames.</summary>
    private const int SoftFadeFrames = 10;

    /// <summary>Keys of a fade, which hold a straight ramp in and out of the window.</summary>
    private const string Linear = "linear";

    /// <summary>Face of the copy: the interface face the rest of the editor typesets with.</summary>
    private const string UiFontName = "Segoe UI";

    /// <summary>Face of the technical readout, monospaced so a version and a timecode align.</summary>
    private const string ReadoutFontName = "Consolas";

    /// <summary>Ink of a channel bug's copy: the brightest thing on the plate.</summary>
    private static readonly AdjustmentColor BrightInk = new(.97, .98, 1.0);

    /// <summary>Ink of a screener watermark: a cool white that never competes with the picture.</summary>
    private static readonly AdjustmentColor DraftInk = new(.93, .95, 1.0);

    /// <summary>Interior of a corner bug's plate: nearly black, dark enough to hold any picture.</summary>
    private static readonly AdjustmentColor BugPlateInk = new(.03, .03, .04);

    /// <summary>Interior of a social bar: the same charcoal, a shade warmer.</summary>
    private static readonly AdjustmentColor BarInk = new(.04, .04, .05);

    /// <summary>Interior of the platform chip, which has to read as a tag inside the bar.</summary>
    private static readonly AdjustmentColor ChipInk = new(.09, .12, .18);

    /// <summary>Ink of a platform tag, and the accent of a review slate's version line.</summary>
    private static readonly AdjustmentColor AccentInk = new(.42, .76, 1.0);

    /// <summary>Ink of the review slate's technical readout: cooler and quieter than the version.</summary>
    private static readonly AdjustmentColor SpecInk = new(.74, .80, .88);

    /// <summary>Ink of the reviewer's own note, quieter again than the readout.</summary>
    private static readonly AdjustmentColor NoteInk = new(.84, .86, .92);

    /// <summary>Interior of a review slate: nearly black, dark enough to sit over a moving picture.</summary>
    private static readonly AdjustmentColor SlateInk = new(.03, .04, .05);

    /// <summary>How much of the mark's opacity the plate behind it carries.</summary>
    private const double PlateOpacityShare = .78;

    /// <summary>How much of the mark's opacity the platform chip carries.</summary>
    private const double ChipOpacityShare = .92;

    /// <summary>Opacity of a review slate's plate, which has to let the shot through.</summary>
    private const double SlatePlateOpacity = .80;

    /// <summary>Share of the shorter canvas side a mark keeps clear of the frame edge.</summary>
    private const double SafeAreaFraction = .05;

    // ---- corner bug ----

    /// <summary>
    /// Pins a broadcaster's corner bug to one of the four corners for a window of frames, in one
    /// undoable step: a rounded plate in a deep charcoal, the channel name in a bright ink on top of it,
    /// both faded in over the first <paramref name="fadeFrames"/> frames and out over the last, and held
    /// at the requested opacity in between. The plate stays dimmer than the copy by share, so the name is
    /// the thing that reads. Unlike a flat burned-in stamp, the bug arrives and leaves, which is the cue a
    /// channel ident gives.
    /// </summary>
    /// <param name="doc">The live document to author into.</param>
    /// <param name="labelText">What the bug says, such as a channel name or a call sign.</param>
    /// <param name="startFrame">First frame the bug is visible on, inclusive.</param>
    /// <param name="endFrame">First frame it is not visible on, exclusive.</param>
    /// <param name="corner">One of <c>top-left</c>, <c>top-right</c>, <c>bottom-left</c>, <c>bottom-right</c>.</param>
    /// <param name="opacity">Opacity of the copy, 0.02-1; a non-finite value falls back to 0.72.</param>
    /// <param name="fadeFrames">Frames the ramp at either end takes; clamped to 1-60 and to the window.</param>
    /// <returns>What was written, or <see langword="null"/> when the request was refused and the document was left untouched.</returns>
    public static WatermarkBrandingResult? ApplyCornerChannelBug(EditorDocument doc, string labelText, int startFrame,
        int endFrame, string corner = "top-right", double opacity = DefaultBugOpacity,
        int fadeFrames = DefaultFadeFrames)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!ValidWindow(startFrame, endFrame)) return null;
        string content = Clean(labelText);
        if (content.Length is 0 || content.Length > MaxTextLength) return null;
        if (!CreditsAndEndCardLibrary.TryParseCorner(corner, out var anchor)) return null;
        double level = Level(opacity, DefaultBugOpacity);

        int width = doc.Snapshot.Manifest.Width, height = doc.Snapshot.Manifest.Height;
        double size = Math.Clamp(height * .024, 8, 44);
        double edge = SafeArea(width, height);
        double spare = Math.Max(1, width - 2 * edge);
        var spec = new CopySpec(content, UiFontName, size, 1.8, TextAlignment.Center, BrightInk, DefaultLeadingRatio);
        if (!Fits(spec, spare, out var fitted, out var box)) return null;
        // The plate needs a margin of its own inside the safe area, so the copy is fitted a second time
        // once the first measurement has told the plate how much of the frame it needs.
        double pad = Math.Max(4, box.Height * .34);
        if (!Fits(fitted, Math.Max(1, spare - 2 * pad), out fitted, out box)) return null;
        pad = Math.Max(4, box.Height * .34);

        int plateWidth = (int)Math.Ceiling(box.Width + pad * 2);
        int plateHeight = (int)Math.Ceiling(box.Height + Math.Max(2, box.Height * .30));
        bool left = anchor is WatermarkCorner.TopLeft or WatermarkCorner.BottomLeft;
        bool top = anchor is WatermarkCorner.TopLeft or WatermarkCorner.TopRight;
        double centerX = left ? edge + plateWidth / 2.0 : width - edge - plateWidth / 2.0;
        double centerY = top ? edge + plateHeight / 2.0 : height - edge - plateHeight / 2.0;

        if (!HasRoom(doc, 2) || !FitsBudget(doc, (plateWidth, plateHeight), Size(box))) return null;

        int fps = FramesPerSecond(doc);
        int duration = Duration(doc, endFrame);
        bool loop = doc.Snapshot.Manifest.Timeline?.Loop ?? true;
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

            // The bug rides above the shot: the plate goes over every existing layer and the copy over
            // the plate, because an import lands directly above the active layer.
            draft.Snapshot.Manifest.ActiveLayerId = null;
            var plate = draft.AddShapeLayer(new ShapeStyle
            {
                Kind = ShapeKind.Rectangle,
                Red = BugPlateInk.Red,
                Green = BugPlateInk.Green,
                Blue = BugPlateInk.Blue,
                CornerRadius = plateHeight * .34,
            }, plateWidth, plateHeight, new PointD(centerX - plateWidth / 2.0, centerY - plateHeight / 2.0));
            plate.Name = "Channel Bug Plate";
            ids.Add(plate.Id);
            ok &= draft.SetAnimationClip(plate.Id, startFrame, endFrame);
            keyframes += Fade(draft, plate.Id, startFrame, endFrame, level * PlateOpacityShare, fadeFrames, ref ok);

            var mark = draft.AddTextLayer(fitted.Style(), new PointD(0, 0));
            if (mark is null)
            {
                ok = false;
                return;
            }
            Place(mark, centerX, centerY);
            mark.Name = "Channel Bug Label";
            ids.Add(mark.Id);
            ok &= draft.SetAnimationClip(mark.Id, startFrame, endFrame);
            keyframes += Fade(draft, mark.Id, startFrame, endFrame, level, fadeFrames, ref ok);
            draft.Snapshot.Manifest.ActiveLayerId = mark.Id;
        }, "ApplyCornerChannelBug");

        if (!ok || !edit.Commit()) return null;
        return new WatermarkBrandingResult("channel-bug", ids.Count, keyframes, startFrame, endFrame, ids);
    }

    // ---- diagonal screener watermark ----

    /// <summary>
    /// Tiles a screener watermark across the whole frame in one undoable step: a <paramref name="rows"/>
    /// by <paramref name="cols"/> grid of the same faint mark, every tile rotated to
    /// <paramref name="angleDeg"/> around its own center and sized to its cell's diagonal, so the marks
    /// line up on one diagonal lattice and a crop of any single corner still carries one. Each tile is
    /// clipped on the window and carries the requested opacity for the whole of it: a screener mark is
    /// present on every frame it owns rather than fading in, which is what makes it evidence.
    /// </summary>
    /// <param name="doc">The live document to author into.</param>
    /// <param name="watermarkText">The mark itself, such as <c>DRAFT</c>, a person's name or an account.</param>
    /// <param name="startFrame">First frame the watermark is visible on, inclusive.</param>
    /// <param name="endFrame">First frame it is not visible on, exclusive.</param>
    /// <param name="opacity">Opacity of every tile, 0.02-1; a non-finite value falls back to 0.22.</param>
    /// <param name="angleDeg">Rotation of every tile in degrees, clockwise; a non-finite value falls back to -30.</param>
    /// <param name="rows">Rows of tiles, 1-8; anything outside that range is refused.</param>
    /// <param name="cols">Columns of tiles, 1-8; anything outside that range is refused.</param>
    /// <returns>What was written, or <see langword="null"/> when the request was refused and the document was left untouched.</returns>
    public static WatermarkBrandingResult? ApplyDiagonalDraftWatermark(EditorDocument doc, string watermarkText,
        int startFrame, int endFrame, double opacity = DefaultDraftOpacity, double angleDeg = DefaultAngleDegrees,
        int rows = DefaultRows, int cols = DefaultColumns)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!ValidWindow(startFrame, endFrame)) return null;
        string content = Clean(watermarkText);
        if (content.Length is 0 || content.Length > MaxTextLength) return null;
        if (rows is < 1 or > MaxRows || cols is < 1 or > MaxColumns) return null;
        double level = Level(opacity, DefaultDraftOpacity);
        double angle = double.IsFinite(angleDeg) ? NormalizeDegrees(angleDeg) : DefaultAngleDegrees;

        int tiles = rows * cols;
        int width = doc.Snapshot.Manifest.Width, height = doc.Snapshot.Manifest.Height;
        double cellWidth = width / (double)cols, cellHeight = height / (double)rows;
        // A tile is as long as its cell's diagonal, so the rotated mark crosses the cell corner to corner
        // and the lattice closes instead of leaving gaps between neighbors.
        double diagonal = Math.Sqrt(cellWidth * cellWidth + cellHeight * cellHeight);
        double size = Math.Clamp(Math.Min(cellWidth, cellHeight) * .26, MinFontSize, 120);
        var spec = new CopySpec(content, UiFontName, size, 2.4, TextAlignment.Center, DraftInk, DefaultLeadingRatio);
        if (!Fits(spec, Math.Max(MinFontSize, diagonal * .92), out var fitted, out var box)) return null;

        if (!HasRoom(doc, tiles)) return null;
        var surfaces = new (int Width, int Height)[tiles];
        for (int index = 0; index < tiles; index++) surfaces[index] = Size(box);
        if (!FitsBudget(doc, surfaces)) return null;

        int fps = FramesPerSecond(doc);
        int duration = Duration(doc, endFrame);
        bool loop = doc.Snapshot.Manifest.Timeline?.Loop ?? true;
        var ids = new List<Guid>(tiles);
        bool ok = true;

        var edit = doc.PrepareAutomation(draft =>
        {
            if (!draft.SetAnimationSettings(duration, fps, loop))
            {
                ok = false;
                return;
            }

            draft.Snapshot.Manifest.ActiveLayerId = null;
            for (int row = 0; row < rows && ok; row++)
            {
                for (int column = 0; column < cols && ok; column++)
                {
                    var tile = draft.AddTextLayer(fitted.Style(), new PointD(0, 0));
                    if (tile is null)
                    {
                        ok = false;
                        break;
                    }
                    tile.Name = $"Draft Watermark {row + 1}-{column + 1}";
                    // Half a cell in from each edge puts one mark on the center of every cell, and the
                    // shared angle turns the whole grid into one diagonal lattice.
                    Place(tile, (column + .5) * cellWidth, (row + .5) * cellHeight);
                    tile.Transform.Rotation = angle;
                    tile.Opacity = level;
                    ids.Add(tile.Id);
                    ok &= draft.SetAnimationClip(tile.Id, startFrame, endFrame);
                }
            }
            if (ok) draft.Snapshot.Manifest.ActiveLayerId = ids.Count > 0 ? ids[^1] : null;
        }, "ApplyDiagonalDraftWatermark");

        if (!ok || !edit.Commit()) return null;
        return new WatermarkBrandingResult("draft-watermark", ids.Count, 0, startFrame, endFrame, ids)
        {
            Rows = rows,
            Columns = cols,
        };
    }

    // ---- social handle bar ----

    /// <summary>
    /// Builds the sign-off bar a creator ends a clip on, in one undoable step: a dark rounded bar hugging
    /// one of the two bottom corners, an optional platform chip in the accent inside it, and the handle
    /// beside the chip in a bright ink. The bar, the chip and the copy fade in and out together inside the
    /// window, so the whole unit arrives as one object. Only the bottom corners are accepted: a handle bar
    /// belongs under the picture, and a call that asks for a top corner is refused rather than silently
    /// moved.
    /// </summary>
    /// <param name="doc">The live document to author into.</param>
    /// <param name="handleText">The account itself, such as <c>@avalin</c>.</param>
    /// <param name="platformTag">Optional platform chip beside the handle, such as <c>@youtube</c>; blank omits the chip.</param>
    /// <param name="startFrame">First frame the bar is visible on, inclusive.</param>
    /// <param name="endFrame">First frame it is not visible on, exclusive.</param>
    /// <param name="corner">One of <c>bottom-left</c> or <c>bottom-right</c>.</param>
    /// <returns>What was written, or <see langword="null"/> when the request was refused and the document was left untouched.</returns>
    public static WatermarkBrandingResult? ApplySocialHandleBar(EditorDocument doc, string handleText,
        string? platformTag, int startFrame, int endFrame, string corner = "bottom-left")
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!ValidWindow(startFrame, endFrame)) return null;
        string handle = Clean(handleText);
        string tag = Clean(platformTag ?? "");
        if (handle.Length is 0 || handle.Length > MaxTextLength || tag.Length > MaxTextLength) return null;
        // The bar belongs under the picture: the signature's two bottom corners are the only anchors.
        if (!CreditsAndEndCardLibrary.TryParseCorner(corner, out var anchor)
            || anchor is not (WatermarkCorner.BottomLeft or WatermarkCorner.BottomRight))
            return null;

        int width = doc.Snapshot.Manifest.Width, height = doc.Snapshot.Manifest.Height;
        double edge = SafeArea(width, height);
        double size = Math.Clamp(height * .026, 9, 46);
        double limit = Math.Max(1, width - 2 * edge) * .72;
        var handleSpec = new CopySpec(handle, UiFontName, size, .6, TextAlignment.Left, BrightInk, DefaultLeadingRatio);
        if (!Fits(handleSpec, limit, out var fittedHandle, out var handleBox)) return null;

        bool hasTag = tag.Length > 0;
        var fittedTag = default(CopySpec);
        SizeD tagBox = default;
        if (hasTag)
        {
            var spec = new CopySpec(tag, UiFontName, size * .86, 1.4, TextAlignment.Left, AccentInk, DefaultLeadingRatio);
            if (!Fits(spec, limit * .5, out fittedTag, out tagBox)) return null;
        }

        // The measured boxes already carry the type's own padding, so the bar's margin is what separates
        // the plate from the copy, and one gutter keeps the chip off the handle.
        double inner = Math.Max(4, handleBox.Height * .16);
        double gutter = hasTag ? Math.Max(5, size * .55) : 0;
        double chipPad = hasTag ? Math.Max(4, tagBox.Height * .30) : 0;
        double chipWidth = hasTag ? tagBox.Width + chipPad * 2 : 0;
        // The plate rasterizes at whole pixels, so its size is decided here once: the chip and the copy are
        // centered on the box that actually gets drawn rather than on the fractional size it was planned at.
        int barPixelsWide = (int)Math.Ceiling(inner * 2 + chipWidth + gutter + handleBox.Width);
        int barPixelsHigh = (int)Math.Ceiling(handleBox.Height + inner * 2);
        int chipPixelsWide = (int)Math.Ceiling(chipWidth);
        int chipPixelsHigh = (int)Math.Ceiling(barPixelsHigh * .76);
        if (barPixelsWide < 8 || barPixelsHigh < 8 || barPixelsWide > width - 2 * edge) return null;

        double barLeft = anchor == WatermarkCorner.BottomLeft ? edge : width - edge - barPixelsWide;
        double barTop = height - edge - barPixelsHigh;
        if (barLeft < 0 || !(barTop >= 0)) return null;
        // One middle line for the bar, the chip and the handle: nothing can drift apart by a rounding step.
        double barCenterY = barTop + barPixelsHigh / 2.0;
        double chipLeft = barLeft + inner;
        double chipTop = barCenterY - chipPixelsHigh / 2.0;
        double handleLeft = barLeft + inner + (hasTag ? chipPixelsWide + gutter : 0);

        if (!HasRoom(doc, hasTag ? 4 : 3)
            || !FitsBudget(doc, (barPixelsWide, barPixelsHigh),
                hasTag ? (chipPixelsWide, chipPixelsHigh) : (0, 0), Size(handleBox), Size(tagBox)))
            return null;

        int fps = FramesPerSecond(doc);
        int duration = Duration(doc, endFrame);
        bool loop = doc.Snapshot.Manifest.Timeline?.Loop ?? true;
        var ids = new List<Guid>(4);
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
            var bar = draft.AddShapeLayer(new ShapeStyle
            {
                Kind = ShapeKind.Rectangle,
                Red = BarInk.Red,
                Green = BarInk.Green,
                Blue = BarInk.Blue,
                CornerRadius = barPixelsHigh * .5,
            }, barPixelsWide, barPixelsHigh, new PointD(barLeft, barTop));
            bar.Name = "Social Bar";
            ids.Add(bar.Id);
            ok &= draft.SetAnimationClip(bar.Id, startFrame, endFrame);
            keyframes += Fade(draft, bar.Id, startFrame, endFrame, PlateOpacityShare, SoftFadeFrames, ref ok);

            if (hasTag)
            {
                var chip = draft.AddShapeLayer(new ShapeStyle
                {
                    Kind = ShapeKind.Rectangle,
                    Red = ChipInk.Red,
                    Green = ChipInk.Green,
                    Blue = ChipInk.Blue,
                    CornerRadius = chipPixelsHigh * .5,
                }, chipPixelsWide, chipPixelsHigh, new PointD(chipLeft, chipTop));
                chip.Name = "Social Platform Chip";
                ids.Add(chip.Id);
                ok &= draft.SetAnimationClip(chip.Id, startFrame, endFrame);
                keyframes += Fade(draft, chip.Id, startFrame, endFrame, ChipOpacityShare, SoftFadeFrames, ref ok);

                var tagLayer = draft.AddTextLayer(fittedTag.Style(), new PointD(0, 0));
                if (tagLayer is null)
                {
                    ok = false;
                    return;
                }
                Place(tagLayer, chipLeft + chipPixelsWide / 2.0, barCenterY);
                tagLayer.Name = "Social Platform Tag";
                ids.Add(tagLayer.Id);
                ok &= draft.SetAnimationClip(tagLayer.Id, startFrame, endFrame);
                keyframes += Fade(draft, tagLayer.Id, startFrame, endFrame, 1, SoftFadeFrames, ref ok);
            }

            var handle = draft.AddTextLayer(fittedHandle.Style(), new PointD(0, 0));
            if (handle is null)
            {
                ok = false;
                return;
            }
            // The box carries a padding of its own, so the copy is nudged by it and the glyphs end up
            // exactly on the bar's inner margin rather than one padding inside it.
            AlignLeft(handle, handleLeft - LayerTextStyle.Padding, barCenterY);
            handle.Name = "Social Handle";
            ids.Add(handle.Id);
            ok &= draft.SetAnimationClip(handle.Id, startFrame, endFrame);
            keyframes += Fade(draft, handle.Id, startFrame, endFrame, 1, SoftFadeFrames, ref ok);
            draft.Snapshot.Manifest.ActiveLayerId = handle.Id;
        }, "ApplySocialHandleBar");

        if (!ok || !edit.Commit()) return null;
        return new WatermarkBrandingResult("social-bar", ids.Count, keyframes, startFrame, endFrame, ids);
    }

    // ---- review slate ----

    /// <summary>
    /// Typesets the information bar a cut carries when it goes out for notes, in one undoable step: a
    /// translucent slate pinned inside the top-left safe area, the version on a headline line, a
    /// monospaced readout of the resolution, the frame rate and the burned-in timecode of both ends of the
    /// window under it, and the reviewer's own note last when there is one. The whole slate fades in and
    /// out over its own clip, so the information arrives and then lets the picture through.
    /// </summary>
    /// <param name="doc">The live document to author into.</param>
    /// <param name="projectVersion">The version stamp, such as <c>v2.1</c> or <c>Cut 4</c>.</param>
    /// <param name="reviewerNote">Optional line of review copy; blank omits the line.</param>
    /// <param name="startFrame">First frame the slate is visible on, inclusive.</param>
    /// <param name="endFrame">First frame it is not visible on, exclusive.</param>
    /// <returns>What was written, or <see langword="null"/> when the request was refused and the document was left untouched.</returns>
    public static WatermarkBrandingResult? ApplyReviewSlateOverlay(EditorDocument doc, string projectVersion,
        string? reviewerNote, int startFrame, int endFrame)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!ValidWindow(startFrame, endFrame)) return null;
        string version = Clean(projectVersion);
        string note = Clean(reviewerNote ?? "");
        if (version.Length is 0 || version.Length > MaxTextLength || note.Length > MaxTextLength) return null;

        int width = doc.Snapshot.Manifest.Width, height = doc.Snapshot.Manifest.Height;
        int fps = FramesPerSecond(doc);
        double edge = SafeArea(width, height);
        double size = Math.Clamp(height * .021, 8, 38);

        var headlineSpec = new CopySpec("REVIEW COPY  " + version, UiFontName, size * 1.18, 2.2,
            TextAlignment.Left, BrightInk, DefaultLeadingRatio);
        var readoutSpec = new CopySpec(width + " x " + height + "  |  " + fps + " fps  |  TC "
            + Timecode(startFrame, fps) + " - " + Timecode(endFrame - 1, fps), ReadoutFontName, size, 1.2,
            TextAlignment.Left, SpecInk, DefaultLeadingRatio);
        bool hasNote = note.Length > 0;
        var noteSpec = hasNote
            ? new CopySpec(note, UiFontName, size * .96, .8, TextAlignment.Left, NoteInk, DefaultLeadingRatio)
            : default;

        double limit = Math.Max(1, (width - 2 * edge) * .92);
        if (!Fits(headlineSpec, limit, out var headline, out var headlineBox)) return null;
        if (!Fits(readoutSpec, limit, out var readout, out var readoutBox)) return null;
        var noteLine = default(CopySpec);
        SizeD noteBox = default;
        if (hasNote && !Fits(noteSpec, limit, out noteLine, out noteBox)) return null;

        // The lines stack as one block. Every measured box carries the type's own padding, so the step
        // between two boxes is a box height less that padding twice plus a small gap, and the block stops
        // at the bottom of the last box.
        var specs = new List<CopySpec>(3) { headline, readout };
        var heights = new List<double>(3) { headlineBox.Height, readoutBox.Height };
        if (hasNote)
        {
            specs.Add(noteLine);
            heights.Add(noteBox.Height);
        }
        var tops = new double[specs.Count];
        double stacked = 0;
        for (int index = 0; index < specs.Count; index++)
        {
            if (index > 0) stacked += heights[index - 1] - LayerTextStyle.Padding * 2 + Math.Max(1, heights[index - 1] * .06);
            tops[index] = stacked;
        }
        double blockHeight = stacked + heights[^1];

        double widest = headlineBox.Width;
        foreach (var line in new[] { readoutBox, noteBox }) widest = Math.Max(widest, line.Width);
        double pad = Math.Max(6, size * .9);
        int plateWidth = (int)Math.Ceiling(widest + pad * 2);
        int plateHeight = (int)Math.Ceiling(blockHeight + pad * 2);
        if (plateWidth > width - 2 * edge || plateHeight > height - 2 * edge) return null;

        double plateLeft = edge, plateTop = edge, textLeft = edge + pad;

        if (!HasRoom(doc, specs.Count + 1)
            || !FitsBudget(doc, (plateWidth, plateHeight), Size(headlineBox), Size(readoutBox), Size(noteBox)))
            return null;

        int duration = Duration(doc, endFrame);
        bool loop = doc.Snapshot.Manifest.Timeline?.Loop ?? true;
        var ids = new List<Guid>(specs.Count + 1);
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
            var plate = draft.AddShapeLayer(new ShapeStyle
            {
                Kind = ShapeKind.Rectangle,
                Red = SlateInk.Red,
                Green = SlateInk.Green,
                Blue = SlateInk.Blue,
                CornerRadius = Math.Min(plateHeight, plateWidth) * .16,
            }, plateWidth, plateHeight, new PointD(plateLeft, plateTop));
            plate.Name = "Review Slate Plate";
            ids.Add(plate.Id);
            ok &= draft.SetAnimationClip(plate.Id, startFrame, endFrame);
            keyframes += Fade(draft, plate.Id, startFrame, endFrame, SlatePlateOpacity, SoftFadeFrames, ref ok);

            string[] names = ["Review Version Line", "Review Readout Line", "Review Note Line"];
            for (int index = 0; index < specs.Count && ok; index++)
            {
                var line = draft.AddTextLayer(specs[index].Style(), new PointD(0, 0));
                if (line is null)
                {
                    ok = false;
                    break;
                }
                // The box's own padding is subtracted so the glyphs, not the boxes, share the margin.
                AlignLeft(line, textLeft - LayerTextStyle.Padding, plateTop + pad + tops[index] + heights[index] / 2);
                line.Name = names[index];
                ids.Add(line.Id);
                ok &= draft.SetAnimationClip(line.Id, startFrame, endFrame);
                keyframes += Fade(draft, line.Id, startFrame, endFrame, 1, SoftFadeFrames, ref ok);
            }
            if (ok) draft.Snapshot.Manifest.ActiveLayerId = ids[^1];
        }, "ApplyReviewSlateOverlay");

        if (!ok || !edit.Commit()) return null;
        return new WatermarkBrandingResult("review-slate", ids.Count, keyframes, startFrame, endFrame, ids);
    }

    // ---- fades ----

    /// <summary>
    /// Fades a layer in over its first frames, holds it at <paramref name="target"/>, and fades it out
    /// again before its last one. The requested length is clamped to the largest ramp the two ends can
    /// share, so two fades can never overlap; a window of two frames keeps one key at the target on its
    /// last frame rather than never showing at all.
    /// </summary>
    private static int Fade(EditorDocument draft, Guid layerId, int startFrame, int endFrame, double target,
        int fadeFrames, ref bool ok)
    {
        int last = endFrame - 1;
        int requested = Math.Clamp(fadeFrames, 1, MaxFadeFrames);
        int fade = Math.Clamp(requested, 1, Math.Max(1, (last - startFrame) / 2));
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

    /// <summary>The opacity a mark settles on: the request, or the default when it is not a number.</summary>
    private static double Level(double opacity, double fallback) =>
        double.IsFinite(opacity) ? Math.Clamp(opacity, MinOpacity, 1) : fallback;

    /// <summary>An angle folded into <c>(-180, 180]</c>, so two spellings of a tilt are one tilt.</summary>
    private static double NormalizeDegrees(double angle)
    {
        double folded = angle % 360;
        if (folded > 180) folded -= 360;
        if (folded <= -180) folded += 360;
        return folded;
    }

    /// <summary>Keep-clear margin of a mark, as a share of the shorter canvas side.</summary>
    private static double SafeArea(int width, int height) =>
        Math.Clamp(Math.Min(width, height) * SafeAreaFraction, 4, 180);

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

    /// <summary>The non-drop-frame timecode of a frame: <c>hh:mm:ss:ff</c>, with the hours carrying past 24.</summary>
    private static string Timecode(int frame, int framesPerSecond)
    {
        int rate = Math.Max(1, framesPerSecond);
        int clamped = Math.Max(0, frame);
        int totalSeconds = clamped / rate;
        return $"{totalSeconds / 3600:00}:{totalSeconds / 60 % 60:00}:{totalSeconds % 60:00}:{clamped % rate:00}";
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

    /// <summary>Centers a layer's unrotated bounds on the requested document point.</summary>
    private static void Place(ProjectLayerRecord layer, double centerX, double centerY) =>
        layer.Transform.Origin = new PointD(centerX - layer.Transform.Size.Width / 2,
            centerY - layer.Transform.Size.Height / 2);

    /// <summary>Pins a layer's left edge to a document X, which is how a slate's lines share one margin.</summary>
    private static void AlignLeft(ProjectLayerRecord layer, double left, double centerY) =>
        layer.Transform.Origin = new PointD(left, centerY - layer.Transform.Size.Height / 2);

    // ---- type ----

    /// <summary>
    /// One line of copy, measured and then rasterized from the same numbers: a size, a tracking, the ink
    /// and a leading held as a multiple of the size rather than as a length, so a caller can shrink the
    /// type to fit a margin and still author exactly what it measured.
    /// </summary>
    private readonly record struct CopySpec(string Text, string FontName, double Size, double Tracking,
        TextAlignment Alignment, AdjustmentColor Color, double LeadingRatio)
    {
        /// <summary>The same copy at another size, with the leading following it proportionally.</summary>
        public CopySpec WithSize(double size) =>
            this with { Size = size };

        /// <summary>The style this copy rasterizes from.</summary>
        public LayerTextStyle Style() => new()
        {
            Content = Text,
            FontName = FontName,
            FontSize = Size,
            Tracking = Tracking,
            Leading = Size * LeadingRatio,
            Alignment = Alignment,
            Red = Color.Red,
            Green = Color.Green,
            Blue = Color.Blue,
        };
    }

    /// <summary>
    /// Measures a style exactly the way the rasterizer will, so a caller learns its box before the layer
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
    /// Shrinks a line of copy until it fits the width it has to live in. One proportional step is exact
    /// for width, and the size floor keeps the type legible instead of letting it vanish.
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
}
