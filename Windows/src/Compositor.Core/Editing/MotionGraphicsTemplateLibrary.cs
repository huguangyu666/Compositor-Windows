namespace Compositor.Core;

/// <summary>
/// The broadcast and title-design shelf: four programmatic motion-graphics templates that an AI
/// director or the editor can stamp onto a timeline in one call, each built out of ordinary raster
/// layers, ordinary editable text layers and ordinary animation keys so nothing has to be invented
/// outside the project format:
/// <list type="number">
///   <item><see cref="ApplyLowerThird"/>: a two-line lower third — a dark scrim plate with an accent
///   bar riding its leading edge — that eases in from the side and leaves the same way.</item>
///   <item><see cref="ApplyCameraRecHud"/>: a camera viewfinder — four corner brackets, a pulsing
///   record dot and a HUD chip carrying the label — that reads as the frame being recorded.</item>
///   <item><see cref="ApplyCalloutPointer"/>: a documentary callout — a target ring, a two-elbow
///   leader line and a label box — pointing at one point of the picture.</item>
///   <item><see cref="ApplySplitRevealTitle"/>: a main title card whose accent seam tears open along
///   the frame's center line while the two headline rows slide apart from it.</item>
/// </list>
/// <para>
/// Every template lands on exactly one undo step, clips every layer it adds strictly inside
/// <c>[startFrame, endFrame)</c>, keys the whole window frame by frame — with opacity exactly zero on
/// the first and on the last visible frame — so nothing bleeds onto a neighboring frame, and derives
/// every generated pixel from the arguments alone: the same call always produces the same bytes.
/// Arguments are rejected with <see langword="false"/> instead of clamping when the window is outside
/// the timeline or shorter than <see cref="MinSpanFrames"/> or longer than <see cref="MaxSpanFrames"/>,
/// when the text is blank or too long, when an accent channel or a target fraction is not a finite
/// number in range, and when the canvas or the document pixel budget cannot hold the generated
/// layers; a rejected call leaves the document untouched.
/// </para>
/// <para>
/// Text stays editable: every caption is an <c>AddTextLayer</c> layer carrying its style in the
/// manifest, so the person can retype a headline in the editor without rasterizing anything by hand.
/// The templates never move, retime or key a layer they did not create.
/// </para>
/// </summary>
public static class MotionGraphicsTemplateLibrary
{
    /// <summary>Shortest window a template may cover; with both ends keyed to nothing, a shorter one would never be seen.</summary>
    public const int MinSpanFrames = 3;

    /// <summary>
    /// Longest window a template may cover. Every template keys its layers frame by frame so the
    /// easing stays exact, and this ceiling keeps that inside the timeline's keyframe budget.
    /// </summary>
    public const int MaxSpanFrames = 600;

    private const int FallbackFramesPerSecond = 30;
    private const int FallbackDurationFrames = 120;

    /// <summary>Longest caption a template accepts, in characters: past it the rasterized box stops being a caption.</summary>
    private const int MaxTextCharacters = 160;

    /// <summary>Face of the headline rows; GDI+ falls back to the generic sans-serif when it is missing.</summary>
    private const string HeadlineFont = "Segoe UI Semibold";

    /// <summary>Face of the supporting rows and the camera HUD, which read better a step lighter.</summary>
    private const string BodyFont = "Segoe UI";

    /// <summary>The accent used when a caller does not name one: the crimson the rest of the shelf is keyed to.</summary>
    private static readonly AdjustmentColor DefaultAccent = new(.92, .16, .22);

    // --- Public templates ---

    /// <summary>
    /// Lower third: a dark scrim plate carrying a headline and a supporting line, with an accent bar
    /// riding its leading edge, parked in the lower third of the frame. The whole block eases in from
    /// the side with an ease-out and leaves the same way while fading, so the entrance lands before
    /// the viewers' eyes and the exit never pops out of a held frame.
    /// </summary>
    /// <param name="doc">Document to edit; the whole lower third lands on one undo step.</param>
    /// <param name="title">Headline text, 1–<see cref="MaxTextCharacters"/> characters after runs of
    /// whitespace are collapsed; blank text refuses the call.</param>
    /// <param name="subtitle">Supporting line under the headline, measured the same way; blank text
    /// refuses the call.</param>
    /// <param name="startFrame">First frame the lower third is visible on; must be 0 or later.</param>
    /// <param name="endFrame">Frame the clip ends before, giving <c>[startFrame, endFrame)</c>; the span
    /// must be <see cref="MinSpanFrames"/>–<see cref="MaxSpanFrames"/> frames and inside the timeline.</param>
    /// <param name="accentColor">sRGB accent of the bar and the plate's edge lighting, each channel from
    /// 0 to 1. <see langword="null"/> uses the shelf's crimson; a non-finite or out-of-range channel
    /// refuses the call.</param>
    /// <param name="alignRight">True docks the block to the right edge, with the accent bar on its
    /// outside and both rows flush right; the entrance then comes in from the right.</param>
    /// <returns><see langword="true"/> when one history step was published; <see langword="false"/> when
    /// the window, the text, the accent color or the pixel budget rejects it, in which case the document
    /// is unchanged.</returns>
    public static bool ApplyLowerThird(EditorDocument doc, string title, string subtitle, int startFrame, int endFrame,
        AdjustmentColor? accentColor = null, bool alignRight = false)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (accentColor is { IsValid: false }) return false;
        if (!Plan(doc, startFrame, endFrame, out var window)) return false;

        int width = doc.Snapshot.Manifest.Width, height = doc.Snapshot.Manifest.Height;
        double shortSide = Math.Max(1, Math.Min(width, height));
        var accent = accentColor ?? DefaultAccent;
        var alignment = alignRight ? TextAlignment.Right : TextAlignment.Left;

        double titleSize = Math.Clamp(height * .058, 8, 96);
        double subtitleSize = Math.Clamp(titleSize * .54, 8, 52);
        if (!TryCaption(title, titleSize, HeadlineFont, alignment, (.99, .99, 1), out var titleStyle, out var titleBox)
            || !TryCaption(subtitle, subtitleSize, BodyFont, alignment, (.80, .84, .90), out var subtitleStyle, out var subtitleBox))
            return false;

        double margin = Math.Clamp(shortSide * .07, 6, 150);
        double barWidth = Math.Clamp(shortSide * .012, 2, 14);
        double barGap = Math.Clamp(shortSide * .016, 3, 20);
        double padX = Math.Clamp(shortSide * .024, 6, 34);
        double padY = Math.Clamp(shortSide * .014, 4, 22);
        double lineGap = Math.Clamp(subtitleSize * .35, 2, 18);

        double blockHeight = padY * 2 + titleBox.Height + lineGap + subtitleBox.Height;
        // The plate follows the wider row, never the frame: a long caption widens the block up to the
        // margin and then simply overhangs it, instead of shrinking the type to fit.
        double plateWidth = Math.Max(padX * 2, Math.Max(titleBox.Width, subtitleBox.Width) + padX * 2);
        double room = Math.Max(16, width - margin * 2 - barWidth - barGap);
        plateWidth = Math.Min(plateWidth, room);
        double plateHeight = Math.Min(blockHeight, Math.Max(8, height - margin * 2));
        double blockCenterY = OnCanvas(height - margin * 1.35 - plateHeight / 2, plateHeight, height);

        double anchorX = alignRight ? width - margin : margin;
        double barCenterX = OnCanvas(alignRight ? anchorX - barWidth / 2 : anchorX + barWidth / 2, barWidth, width);
        double plateEdgeX = alignRight ? anchorX - barWidth - barGap : anchorX + barWidth + barGap;
        double plateCenterX = OnCanvas(alignRight ? plateEdgeX - plateWidth / 2 : plateEdgeX + plateWidth / 2, plateWidth, width);
        double textEdgeX = alignRight ? plateEdgeX - padX : plateEdgeX + padX;
        double titleOriginX = Centered(alignRight ? textEdgeX - titleBox.Width : textEdgeX, titleBox.Width, width);
        double subtitleOriginX = Centered(alignRight ? textEdgeX - subtitleBox.Width : textEdgeX, subtitleBox.Width, width);
        double blockTop = blockCenterY - plateHeight / 2;
        double titleOriginY = blockTop + padY;
        double subtitleOriginY = titleOriginY + titleBox.Height + lineGap;

        int platePx = Pixel(plateWidth), platePy = Pixel(plateHeight);
        int barPx = Pixel(barWidth), barPy = Pixel(plateHeight);
        long extra = (long)platePx * platePy + (long)barPx * barPy + BoxPixels(titleBox) + BoxPixels(subtitleBox);
        if (!FitsBudget(doc, 0, extra)) return false;

        int enterFrames = Math.Clamp(window.Span / 5, 2, 24);
        int exitFrames = enterFrames;
        // One travel for the whole block: the plate's own round trip off the frame edge, which leaves
        // the bar and the rows clear of it too because they rest further inside than the plate does.
        double hiddenDx = (alignRight ? width + plateWidth : -plateWidth) - plateCenterX;

        bool ok = true;
        var edit = doc.PrepareAutomation(draft =>
        {
            ok &= draft.SetAnimationSettings(window.Duration, window.Fps, draft.Snapshot.Manifest.Timeline?.Loop ?? true);

            draft.Snapshot.Manifest.ActiveLayerId = null;
            var plate = draft.ImportImage(LowerThirdPlateSurface(platePx, platePy, accent, alignRight), "MG_LowerThirdPlate");
            ok &= KeySlide(draft, plate.Id, window, plateCenterX, blockCenterY, hiddenDx, 0, enterFrames, exitFrames, .90);

            draft.Snapshot.Manifest.ActiveLayerId = null;
            var bar = draft.ImportImage(AccentBarSurface(barPx, barPy, accent), "MG_LowerThirdAccentBar");
            ok &= KeySlide(draft, bar.Id, window, barCenterX, blockCenterY, hiddenDx * .94, 0, enterFrames, exitFrames, .98);

            draft.Snapshot.Manifest.ActiveLayerId = null;
            if (!AddCaption(draft, titleStyle, new PointD(titleOriginX, titleOriginY), window, hiddenDx * .88, enterFrames, exitFrames, 1))
                ok = false;
            if (!ok) return;

            draft.Snapshot.Manifest.ActiveLayerId = null;
            if (!AddCaption(draft, subtitleStyle, new PointD(subtitleOriginX, subtitleOriginY), window, hiddenDx * .82, enterFrames, exitFrames, .96))
                ok = false;
        }, "MgLowerThird");
        return ok && edit.Commit();
    }

    /// <summary>
    /// Camera REC HUD: the viewfinder of a camera that is recording — four corner brackets framing the
    /// picture, a crimson record dot that pulses once a second next to a dark HUD chip carrying the
    /// label, and a barely-there push-in as the bracket layer settles. The picture underneath stays
    /// readable: every element is a thin overlay, never a wash.
    /// </summary>
    /// <param name="doc">Document to edit; the whole HUD lands on one undo step.</param>
    /// <param name="startFrame">First frame the HUD is visible on; must be 0 or later.</param>
    /// <param name="endFrame">Frame the clip ends before, giving <c>[startFrame, endFrame)</c>; the span
    /// must be <see cref="MinSpanFrames"/>–<see cref="MaxSpanFrames"/> frames and inside the timeline.</param>
    /// <param name="label">Chip text, such as the default <c>REC 60FPS</c>; 1–<see cref="MaxTextCharacters"/>
    /// characters after runs of whitespace are collapsed. Blank text refuses the call.</param>
    /// <returns><see langword="true"/> when one history step was published; <see langword="false"/> when
    /// the window, the label or the pixel budget rejects it, in which case the document is unchanged.</returns>
    public static bool ApplyCameraRecHud(EditorDocument doc, int startFrame, int endFrame, string label = "REC 60FPS")
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!Plan(doc, startFrame, endFrame, out var window)) return false;

        int width = doc.Snapshot.Manifest.Width, height = doc.Snapshot.Manifest.Height;
        double shortSide = Math.Max(1, Math.Min(width, height));
        var recordColor = new AdjustmentColor(.96, .13, .17);

        if (!TryCaption(label, Math.Clamp(shortSide * .030, 8, 42), BodyFont, TextAlignment.Left, (.97, .97, .99),
            out var labelStyle, out var labelBox))
            return false;

        double margin = Math.Clamp(shortSide * .055, 4, 110);
        double arm = Math.Clamp(shortSide * .15, 8, 300);
        double thickness = Math.Max(1.5, Math.Clamp(shortSide * .0055, 1.5, 9));
        double padX = Math.Clamp(shortSide * .014, 4, 22);
        double padY = Math.Clamp(shortSide * .008, 3, 14);
        double gap = Math.Clamp(shortSide * .012, 3, 18);
        double dotRadius = Math.Clamp(shortSide * .014, 2.5, 20);
        int dotPx = Pixel(dotRadius * 2 + 4);

        double chipWidth = Math.Min(Math.Max(24, width - margin * 2), padX * 2 + dotPx + gap + labelBox.Width);
        double chipHeight = Math.Min(Math.Max(12, height - margin * 2), padY * 2 + Math.Max(labelBox.Height, dotPx));
        double chipLeft = Centered(margin + arm * .16 + thickness * 2, chipWidth, width);
        double chipTop = Centered(margin + arm * .16 + thickness * 2, chipHeight, height);
        double chipCenterX = chipLeft + chipWidth / 2, chipCenterY = chipTop + chipHeight / 2;
        double dotCenterX = chipLeft + padX + dotPx / 2;
        double labelOriginX = chipLeft + padX + dotPx + gap;
        double labelOriginY = chipCenterY - labelBox.Height / 2;

        int chipPx = Pixel(chipWidth), chipPy = Pixel(chipHeight);
        long extra = (long)chipPx * chipPy + (long)dotPx * dotPx + BoxPixels(labelBox);
        if (!FitsBudget(doc, 1, extra)) return false;

        int enterFrames = Math.Clamp(window.Span / 8, 2, 14);
        int exitFrames = Math.Clamp(window.Span / 8, 2, 14);
        int pulseFrames = Math.Max(2, window.Fps);
        double slide = -chipWidth * .45;

        bool ok = true;
        var edit = doc.PrepareAutomation(draft =>
        {
            ok &= draft.SetAnimationSettings(window.Duration, window.Fps, draft.Snapshot.Manifest.Timeline?.Loop ?? true);

            draft.Snapshot.Manifest.ActiveLayerId = null;
            var frame = draft.ImportImage(RecFrameSurface(width, height), "MG_RecFrameBrackets");
            ok &= draft.SetAnimationClip(frame.Id, window.First, window.End);
            for (int at = window.First; at < window.End && ok; at++)
            {
                var fade = FadeAt(window, at, enterFrames, exitFrames);
                // A hair of push-in on the brackets: the frame is being seen through a lens, not pasted on.
                double settle = 1 + .035 * (1 - fade.In);
                ok &= draft.SetAnimationKeys(frame.Id, at, new Dictionary<AnimationProperty, double>
                {
                    [AnimationProperty.ScaleX] = settle,
                    [AnimationProperty.ScaleY] = settle,
                    [AnimationProperty.Opacity] = Math.Clamp(fade.Opacity * .92, 0, 1),
                });
            }

            draft.Snapshot.Manifest.ActiveLayerId = null;
            var chip = draft.ImportImage(ChipSurface(chipPx, chipPy, recordColor), "MG_RecLabelChip");
            ok &= KeySlide(draft, chip.Id, window, chipCenterX, chipCenterY, slide, 0, enterFrames, exitFrames, .92);

            draft.Snapshot.Manifest.ActiveLayerId = null;
            var dot = draft.ImportImage(RecDotSurface(dotPx, recordColor), "MG_RecDot");
            // The lamp is only keyed on its scale and its brightness, so the layer has to be placed on
            // the chip's row up front; the pulse then scales around that pose.
            dot.Transform.Origin = new PointD(dotCenterX - dotPx * .5, chipCenterY - dotPx * .5);
            ok &= draft.SetAnimationClip(dot.Id, window.First, window.End);
            for (int at = window.First; at < window.End && ok; at++)
            {
                var fade = FadeAt(window, at, enterFrames, exitFrames);
                double phase = (at - window.First) % pulseFrames / (double)pulseFrames;
                // One blink a second: the dot swells as it dims, which reads as a lamp rather than a label.
                double wave = .5 - .5 * Math.Cos(phase * 2 * Math.PI);
                double scale = 1 + .26 * wave;
                ok &= draft.SetAnimationKeys(dot.Id, at, new Dictionary<AnimationProperty, double>
                {
                    [AnimationProperty.ScaleX] = scale,
                    [AnimationProperty.ScaleY] = scale,
                    [AnimationProperty.Opacity] = Math.Clamp(fade.Opacity * (.45 + .55 * (1 - .6 * wave)), 0, 1),
                });
            }

            draft.Snapshot.Manifest.ActiveLayerId = null;
            if (!AddCaption(draft, labelStyle, new PointD(labelOriginX, labelOriginY), window, slide, enterFrames, exitFrames, 1))
                ok = false;
        }, "MgCameraRecHud");
        return ok && edit.Commit();
    }

    /// <summary>
    /// Callout pointer: a thin target ring around one point of the picture, a two-elbow leader line
    /// out to a dark label box, and the label text itself. The ring pops onto the target, breathes
    /// while it is held and retracts on the exit; the label and the leader ease in together so the
    /// eye follows the line from the words to the thing being named.
    /// </summary>
    /// <param name="doc">Document to edit; the whole callout lands on one undo step.</param>
    /// <param name="text">Label text, 1–<see cref="MaxTextCharacters"/> characters after runs of
    /// whitespace are collapsed; blank text refuses the call.</param>
    /// <param name="targetXFrac">Where the ring sits across the canvas, 0 on the left edge and 1 on the
    /// right; a finite value outside that range is clamped, a non-finite one refuses the call.</param>
    /// <param name="targetYFrac">Where the ring sits down the canvas, 0 at the top and 1 at the bottom,
    /// with the same clamping rule as <paramref name="targetXFrac"/>.</param>
    /// <param name="startFrame">First frame the callout is visible on; must be 0 or later.</param>
    /// <param name="endFrame">Frame the clip ends before, giving <c>[startFrame, endFrame)</c>; the span
    /// must be <see cref="MinSpanFrames"/>–<see cref="MaxSpanFrames"/> frames and inside the timeline.</param>
    /// <param name="accentColor">sRGB accent of the ring and the leader, each channel from 0 to 1.
    /// <see langword="null"/> uses the shelf's crimson; a non-finite or out-of-range channel refuses
    /// the call.</param>
    /// <returns><see langword="true"/> when one history step was published; <see langword="false"/> when
    /// the window, the text, the target, the accent color or the pixel budget rejects it, in which case
    /// the document is unchanged.</returns>
    public static bool ApplyCalloutPointer(EditorDocument doc, string text, double targetXFrac, double targetYFrac,
        int startFrame, int endFrame, AdjustmentColor? accentColor = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (accentColor is { IsValid: false }) return false;
        if (!double.IsFinite(targetXFrac) || !double.IsFinite(targetYFrac)) return false;
        if (!Plan(doc, startFrame, endFrame, out var window)) return false;

        int width = doc.Snapshot.Manifest.Width, height = doc.Snapshot.Manifest.Height;
        double shortSide = Math.Max(1, Math.Min(width, height));
        var accent = accentColor ?? DefaultAccent;

        if (!TryCaption(text, Math.Clamp(shortSide * .032, 8, 44), HeadlineFont, TextAlignment.Left, (.99, .99, 1),
            out var labelStyle, out var labelBox))
            return false;

        double ringRadius = Math.Clamp(shortSide * .085, 10, 130);
        double ringThickness = Math.Max(1.5, Math.Clamp(shortSide * .006, 1.5, 7));
        int ringPx = Pixel(ringRadius * 2 + 4);
        // The ring is centered on the named point, and pulled back inside the frame when the canvas is
        // too small to hold it at that point.
        double centerX = OnCanvas(width * Math.Clamp(targetXFrac, .02, .98), ringPx, width);
        double centerY = OnCanvas(height * Math.Clamp(targetYFrac, .02, .98), ringPx, height);
        double margin = Math.Clamp(shortSide * .05, 4, 90);
        double padX = Math.Clamp(shortSide * .016, 5, 22);
        double padY = Math.Clamp(shortSide * .010, 3, 14);
        double leaderThickness = Math.Max(1.25, ringThickness * .8);

        double chipWidth = Math.Min(Math.Max(24, width - margin * 2), labelBox.Width + padX * 2);
        double chipHeight = Math.Min(Math.Max(12, height - margin * 2), labelBox.Height + padY * 1.4);
        // The label sits on the far side of the ring from nothing in particular: it takes the roomier
        // half of the frame, and the row the target is not on, which is what leaves the leader room to
        // elbow instead of collapsing into one straight run out of the box.
        double side = centerX < width * .5 ? 1 : -1;
        double lever = ringRadius * 2.9;
        double lift = centerY < height * .5 ? ringRadius * 1.15 : -ringRadius * 1.15;
        double chipLeft = Centered(side > 0 ? centerX + lever : centerX - lever - chipWidth, chipWidth, width);
        double chipTop = Centered(centerY + lift - chipHeight / 2, chipHeight, height);
        double chipCenterX = chipLeft + chipWidth / 2, chipCenterY = chipTop + chipHeight / 2;
        double labelOriginX = chipLeft + padX;
        double labelOriginY = chipTop + (chipHeight - labelBox.Height) / 2;

        int chipPx = Pixel(chipWidth), chipPy = Pixel(chipHeight);
        long extra = (long)ringPx * ringPx + (long)chipPx * chipPy + BoxPixels(labelBox);
        if (!FitsBudget(doc, 1, extra)) return false;

        var anchor = new PointD(side > 0 ? chipLeft : chipLeft + chipWidth, chipCenterY);
        var ringPoint = RingEntry(anchor, centerX, centerY, ringRadius + ringThickness);
        var elbows = LeaderElbows(anchor, ringPoint);

        int enterFrames = Math.Clamp(window.Span / 4, 2, 18);
        int exitFrames = Math.Clamp(window.Span / 6, 2, 14);
        int breathFrames = Math.Max(2, (int)(window.Fps * 1.5));
        double slideIn = side > 0 ? -lever * .3 : lever * .3;

        bool ok = true;
        var edit = doc.PrepareAutomation(draft =>
        {
            ok &= draft.SetAnimationSettings(window.Duration, window.Fps, draft.Snapshot.Manifest.Timeline?.Loop ?? true);

            draft.Snapshot.Manifest.ActiveLayerId = null;
            var leader = draft.ImportImage(
                CalloutLeaderSurface(width, height, accent, leaderThickness, elbows, ringPoint), "MG_CalloutLeader");
            ok &= KeySlide(draft, leader.Id, window, width * .5, height * .5, 0, 0, enterFrames, exitFrames, .95);

            draft.Snapshot.Manifest.ActiveLayerId = null;
            var ring = draft.ImportImage(CalloutRingSurface(ringPx, accent, ringThickness), "MG_CalloutRing");
            // Centered on the target now, so the pop and the breathing pulse scale around the point
            // the callout is naming.
            ring.Transform.Origin = new PointD(centerX - ringPx * .5, centerY - ringPx * .5);
            ok &= draft.SetAnimationClip(ring.Id, window.First, window.End);
            for (int at = window.First; at < window.End && ok; at++)
            {
                var fade = FadeAt(window, at, enterFrames, exitFrames);
                double breath = 1 + .05 * Math.Sin(2 * Math.PI * (at - window.First) / breathFrames);
                double scale = Math.Max(.05, (1 + .30 * (1 - fade.In)) * breath * (1 - .30 * fade.Out));
                ok &= draft.SetAnimationKeys(ring.Id, at, new Dictionary<AnimationProperty, double>
                {
                    [AnimationProperty.ScaleX] = scale,
                    [AnimationProperty.ScaleY] = scale,
                    [AnimationProperty.Opacity] = fade.Opacity,
                });
            }

            draft.Snapshot.Manifest.ActiveLayerId = null;
            var chip = draft.ImportImage(ChipSurface(chipPx, chipPy, accent), "MG_CalloutLabelBox");
            ok &= KeySlide(draft, chip.Id, window, chipCenterX, chipCenterY, slideIn, 0, enterFrames, exitFrames, .94);

            draft.Snapshot.Manifest.ActiveLayerId = null;
            if (!AddCaption(draft, labelStyle, new PointD(labelOriginX, labelOriginY), window, slideIn, enterFrames, exitFrames, 1))
                ok = false;
        }, "MgCalloutPointer");
        return ok && edit.Commit();
    }

    /// <summary>
    /// Split-reveal main title: two headline rows over an accent seam on the frame's center line. The
    /// seam tears open from a hairline across the frame while both rows slide apart from it and settle
    /// into their resting rows; on the exit they fall back toward the seam and fade, so the card closes
    /// the way it opened.
    /// </summary>
    /// <param name="doc">Document to edit; the whole title card lands on one undo step.</param>
    /// <param name="topLine">Upper headline row, 1–<see cref="MaxTextCharacters"/> characters after runs
    /// of whitespace are collapsed; blank text refuses the call.</param>
    /// <param name="bottomLine">Lower headline row, measured the same way; blank text refuses the call.</param>
    /// <param name="startFrame">First frame the title is visible on; must be 0 or later.</param>
    /// <param name="endFrame">Frame the clip ends before, giving <c>[startFrame, endFrame)</c>; the span
    /// must be <see cref="MinSpanFrames"/>–<see cref="MaxSpanFrames"/> frames and inside the timeline.</param>
    /// <param name="accentColor">sRGB accent of the seam, each channel from 0 to 1. <see langword="null"/>
    /// uses the shelf's crimson; a non-finite or out-of-range channel refuses the call.</param>
    /// <returns><see langword="true"/> when one history step was published; <see langword="false"/> when
    /// the window, the text, the accent color or the pixel budget rejects it, in which case the document
    /// is unchanged.</returns>
    public static bool ApplySplitRevealTitle(EditorDocument doc, string topLine, string bottomLine, int startFrame,
        int endFrame, AdjustmentColor? accentColor = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (accentColor is { IsValid: false }) return false;
        if (!Plan(doc, startFrame, endFrame, out var window)) return false;

        int width = doc.Snapshot.Manifest.Width, height = doc.Snapshot.Manifest.Height;
        double shortSide = Math.Max(1, Math.Min(width, height));
        var accent = accentColor ?? DefaultAccent;

        double fontSize = Math.Clamp(shortSide * .115, 8, 180);
        if (!TryCaption(topLine, fontSize, HeadlineFont, TextAlignment.Center, (.98, .98, 1), out var topStyle, out var topBox)
            || !TryCaption(bottomLine, fontSize, HeadlineFont, TextAlignment.Center, (.98, .98, 1), out var bottomStyle, out var bottomBox))
            return false;

        double seamHeight = Math.Max(2, Math.Clamp(shortSide * .015, 2, 22));
        double seamGap = Math.Clamp(shortSide * .020, 3, 26);
        double centerY = height * .5;
        // The rows rest one seam gap away from the middle line, centered on it across the frame.
        double topRestY = OnCanvas(centerY - seamGap - topBox.Height / 2, topBox.Height, height);
        double bottomRestY = OnCanvas(centerY + seamGap + bottomBox.Height / 2, bottomBox.Height, height);
        double topOriginX = Centered((width - topBox.Width) / 2, topBox.Width, width);
        double bottomOriginX = Centered((width - bottomBox.Width) / 2, bottomBox.Width, width);

        int seamPx = Math.Max(1, width), seamPy = Pixel(seamHeight);
        long extra = (long)seamPx * seamPy + BoxPixels(topBox) + BoxPixels(bottomBox);
        if (!FitsBudget(doc, 0, extra)) return false;

        int enterFrames = Math.Clamp(window.Span / 4, 2, 20);
        int exitFrames = Math.Clamp(window.Span / 7, 2, 14);
        // Where the rows rest, measured from the seam: the tear pushes them apart by exactly this much.
        double topTravel = topRestY - centerY, bottomTravel = bottomRestY - centerY;

        bool ok = true;
        var edit = doc.PrepareAutomation(draft =>
        {
            ok &= draft.SetAnimationSettings(window.Duration, window.Fps, draft.Snapshot.Manifest.Timeline?.Loop ?? true);

            draft.Snapshot.Manifest.ActiveLayerId = null;
            var seam = draft.ImportImage(SplitSeamSurface(seamPx, seamPy, accent), "MG_SplitRevealSeam");
            // Centered on the frame's middle line, which is also the point the seam tears open from.
            seam.Transform.Origin = new PointD((width - seamPx) * .5, (height - seamPy) * .5);
            ok &= draft.SetAnimationClip(seam.Id, window.First, window.End);
            for (int at = window.First; at < window.End && ok; at++)
            {
                var fade = FadeAt(window, at, enterFrames, exitFrames);
                double open = Math.Clamp(fade.In * (1 - Math.Clamp(fade.Out * 1.4, 0, 1)), 0, 1);
                ok &= draft.SetAnimationKeys(seam.Id, at, new Dictionary<AnimationProperty, double>
                {
                    [AnimationProperty.ScaleX] = Math.Max(.02, open),
                    [AnimationProperty.ScaleY] = Math.Max(.2, .55 + .45 * open),
                    [AnimationProperty.Opacity] = open,
                });
            }

            draft.Snapshot.Manifest.ActiveLayerId = null;
            if (!AddSplitRow(draft, topStyle, new PointD(topOriginX, topRestY - topBox.Height / 2), window,
                centerY, topTravel, enterFrames, exitFrames))
                ok = false;
            if (!ok) return;

            draft.Snapshot.Manifest.ActiveLayerId = null;
            if (!AddSplitRow(draft, bottomStyle, new PointD(bottomOriginX, bottomRestY - bottomBox.Height / 2), window,
                centerY, bottomTravel, enterFrames, exitFrames))
                ok = false;
        }, "MgSplitRevealTitle");
        return ok && edit.Commit();
    }

    // --- Layer helpers ---

    /// <summary>
    /// Adds one editable caption line and keys it for the whole window. The row's own center is read
    /// back from the layer the draft created, so the slide keys are anchored on where the rasterizer
    /// actually put it rather than on what the box was measured to be.
    /// </summary>
    private static bool AddCaption(EditorDocument draft, LayerTextStyle style, PointD origin, Window window,
        double hiddenDx, int enterFrames, int exitFrames, double opacity)
    {
        if (draft.AddTextLayer(style, origin) is not { } layer) return false;
        var center = layer.Transform.Center;
        return KeySlide(draft, layer.Id, window, center.X, center.Y, hiddenDx, 0, enterFrames, exitFrames, opacity);
    }

    /// <summary>
    /// Adds one headline row of the split title and keys it so it starts on the seam, travels out to
    /// its resting row as the seam opens, and falls back toward the seam on the exit.
    /// </summary>
    private static bool AddSplitRow(EditorDocument draft, LayerTextStyle style, PointD origin, Window window,
        double centerY, double travel, int enterFrames, int exitFrames)
    {
        if (draft.AddTextLayer(style, origin) is not { } layer) return false;
        var center = layer.Transform.Center;
        bool ok = draft.SetAnimationClip(layer.Id, window.First, window.End);
        for (int at = window.First; at < window.End && ok; at++)
        {
            var fade = FadeAt(window, at, enterFrames, exitFrames);
            double spread = Math.Clamp(fade.In * (1 - fade.Out), 0, 1);
            ok &= draft.SetAnimationKeys(layer.Id, at, new Dictionary<AnimationProperty, double>
            {
                [AnimationProperty.PositionY] = centerY + travel * spread,
                [AnimationProperty.Opacity] = fade.Opacity,
            });
        }
        return ok;
    }

    /// <summary>
    /// Clips one layer to the template window and keys its slide for every frame of it. The opacity is
    /// exactly zero on the first and on the last visible frame and the layer is exactly at rest in the
    /// middle, which is what keeps a template from leaving anything on a neighboring frame.
    /// </summary>
    private static bool KeySlide(EditorDocument draft, Guid layerId, Window window, double restX, double restY,
        double hiddenDx, double hiddenDy, int enterFrames, int exitFrames, double opacity)
    {
        bool ok = draft.SetAnimationClip(layerId, window.First, window.End);
        for (int at = window.First; at < window.End && ok; at++)
        {
            var fade = FadeAt(window, at, enterFrames, exitFrames);
            double away = fade.Away;
            // Both axes are keyed even when only one of them slides, so a layer that the draft placed
            // at the canvas origin lands on the pose the template designed rather than at (0, 0).
            ok &= draft.SetAnimationKeys(layerId, at, new Dictionary<AnimationProperty, double>
            {
                [AnimationProperty.PositionX] = restX + hiddenDx * away,
                [AnimationProperty.PositionY] = restY + hiddenDy * away,
                [AnimationProperty.Opacity] = Math.Clamp(fade.Opacity * opacity, 0, 1),
            });
        }
        return ok;
    }

    // --- Window, easing and budget guards ---

    /// <summary>The frame range a template covers, and the timeline those frames have to fit in.</summary>
    private readonly record struct Window(int Fps, int Duration, int First, int End)
    {
        /// <summary>Frames the template is visible on, counted as <c>[First, End)</c>.</summary>
        public int Span => End - First;

        /// <summary>Index of the last visible frame.</summary>
        public int Last => End - 1;
    }

    /// <summary>
    /// How far a template's layer is in and out of the frame on one frame, each raw 0–1 before easing.
    /// Both are exactly 0 while the template holds.
    /// </summary>
    private readonly record struct Fade(double In, double Out)
    {
        /// <summary>1 through the hold and exactly 0 on the first and on the last visible frame.</summary>
        public double Opacity => Math.Clamp(In * (1 - Out), 0, 1);

        /// <summary>How far the layer is from its resting pose: 1 fully away, 0 at rest.</summary>
        public double Away => (1 - In) + Out;
    }

    /// <summary>
    /// Works out a legal window, or refuses the call. The returned duration only ever grows the
    /// timeline, so a template never shortens or retimes what the project already had.
    /// </summary>
    private static bool Plan(EditorDocument doc, int startFrame, int endFrame, out Window window)
    {
        window = default;
        if (startFrame < 0 || endFrame > ProjectTimeline.MaxFrames) return false;
        if (endFrame - startFrame is < MinSpanFrames or > MaxSpanFrames) return false;
        var timeline = doc.Snapshot.Manifest.Timeline;
        int fps = timeline?.FramesPerSecond ?? FallbackFramesPerSecond;
        int duration = Math.Max(timeline?.DurationFrames ?? FallbackDurationFrames, endFrame);
        window = new Window(fps, duration, startFrame, endFrame);
        return true;
    }

    /// <summary>
    /// The enter and exit progress of one frame: <c>In</c> eases out of the first frame and settles on
    /// 1, <c>Out</c> stays 0 until the tail and eases in to 1 on the last visible frame.
    /// </summary>
    private static Fade FadeAt(Window window, int frame, int enterFrames, int exitFrames)
    {
        double enter = EaseOutCubic((frame - window.First) / (double)Math.Max(1, enterFrames));
        int exitStart = Math.Max(window.First + 1, window.Last - Math.Max(1, exitFrames));
        double exit = frame <= exitStart
            ? 0
            : EaseInCubic((frame - exitStart) / (double)Math.Max(1, window.Last - exitStart));
        return new Fade(enter, exit);
    }

    private static double EaseOutCubic(double value)
    {
        double clamped = Math.Clamp(value, 0, 1), inverse = 1 - clamped;
        return 1 - inverse * inverse * inverse;
    }

    private static double EaseInCubic(double value)
    {
        double clamped = Math.Clamp(value, 0, 1);
        return clamped * clamped * clamped;
    }

    /// <summary>1 at and past <paramref name="edge1"/>, 0 at and before <paramref name="edge0"/>, smooth between.</summary>
    private static double SmoothStep(double edge0, double edge1, double value)
    {
        if (edge1 <= edge0) return value >= edge1 ? 1 : 0;
        double amount = Math.Clamp((value - edge0) / (edge1 - edge0), 0, 1);
        return amount * amount * (3 - 2 * amount);
    }

    /// <summary><see cref="Math.Clamp(double, double, double)"/> that returns the low bound instead of throwing when a
    /// degenerate layout puts the two bounds the wrong way around.</summary>
    private static double Between(double value, double low, double high) => high < low ? low : Math.Clamp(value, low, high);

    /// <summary>
    /// Keeps a layer's center on the frame. An element too big for the canvas is centered on it instead
    /// of being carried off the edge by an else sensible margin, which is what keeps every template
    /// visible on a one-pixel-wide or one-pixel-tall canvas.
    /// </summary>
    private static double OnCanvas(double center, double size, int extent) =>
        size > extent ? extent * .5 : Between(center, 0, extent);

    /// <summary><see cref="OnCanvas"/> in the units a layer is placed with: its top-left corner.</summary>
    private static double Centered(double origin, double size, int extent) =>
        OnCanvas(origin + size * .5, size, extent) - size * .5;

    /// <summary>A surface side rounded up, floored at one pixel.</summary>
    private static int Pixel(double size) => Math.Max(1, (int)Math.Round(size));

    /// <summary>Pixels a caption's rasterized box will occupy — the exact count the draft will add.</summary>
    private static long BoxPixels(SizeD box) => (long)Pixel(box.Width) * Pixel(box.Height);

    /// <summary>Pixels the snapshot already holds, counted the way the automation draft counts them.</summary>
    private static long Pixels(ProjectSnapshot snapshot)
    {
        long used = 0;
        foreach (var image in snapshot.Images.Values) used += image.PixelCount;
        foreach (var mask in snapshot.Masks.Values) used += (long)mask.Width * mask.Height;
        return used;
    }

    /// <summary>
    /// True when <paramref name="canvasSurfaces"/> canvas-sized layers plus <paramref name="extraPixels"/>
    /// still fit the per-surface limit and the document pixel budget. Generating pixels the draft would
    /// reject afterwards is the one failure path a template library must never take.
    /// </summary>
    private static bool FitsBudget(EditorDocument doc, int canvasSurfaces, long extraPixels)
    {
        long canvas = (long)Math.Max(1, doc.Snapshot.Manifest.Width) * Math.Max(1, doc.Snapshot.Manifest.Height);
        if (canvas > Limits.MaxSurfacePixels) return false;
        return canvas * canvasSurfaces + extraPixels <= Limits.DocumentPixelBudget - Pixels(doc.Snapshot);
    }

    /// <summary>
    /// Builds one caption line: the text flattened to a single line, the style validated, and the box
    /// the rasterizer will produce measured up front so the caller can lay out around it and account
    /// for its pixels before anything is added. Blank or oversized text returns false.
    /// </summary>
    private static bool TryCaption(string text, double fontSize, string fontName, TextAlignment alignment,
        (double Red, double Green, double Blue) color, out LayerTextStyle style, out SizeD box)
    {
        style = null!;
        box = SizeD.Zero;
        string content = string.Join(' ', (text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (content.Length is < 1 or > MaxTextCharacters) return false;
        style = new LayerTextStyle
        {
            Content = content,
            FontName = fontName,
            FontSize = fontSize,
            Tracking = Math.Clamp(fontSize * .04, -100, 1000),
            Alignment = alignment,
            Red = color.Red,
            Green = color.Green,
            Blue = color.Blue,
        };
        if (!style.IsValid) return false;
        box = TextRasterizer.TextBoxSize(style);
        return box.Width is >= 1 and <= Limits.MaxSide && box.Height is >= 1 and <= Limits.MaxSide
            && (long)Math.Ceiling(box.Width) * (long)Math.Ceiling(box.Height) <= Limits.MaxSurfacePixels;
    }

    // --- Raster primitives (premultiplied RGBA8, deterministic) ---

    /// <summary>Writes one premultiplied pixel from a straight color and a coverage, keeping color ≤ alpha.</summary>
    private static void WritePixel(Surface surface, double x, double y, double red, double green, double blue, double alpha)
    {
        int pixelX = (int)Math.Round(x), pixelY = (int)Math.Round(y);
        if (pixelX < 0 || pixelY < 0 || pixelX >= surface.Width || pixelY >= surface.Height) return;
        int alphaByte = (byte)Math.Clamp(Math.Round(Math.Clamp(alpha, 0, 1) * 255), 0, 255);
        if (alphaByte == 0) return;
        int index = pixelY * surface.Stride + pixelX * 4;
        surface.Pixels[index] = (byte)Math.Clamp(Math.Round(Math.Clamp(red, 0, 1) * alphaByte), 0, alphaByte);
        surface.Pixels[index + 1] = (byte)Math.Clamp(Math.Round(Math.Clamp(green, 0, 1) * alphaByte), 0, alphaByte);
        surface.Pixels[index + 2] = (byte)Math.Clamp(Math.Round(Math.Clamp(blue, 0, 1) * alphaByte), 0, alphaByte);
        surface.Pixels[index + 3] = (byte)alphaByte;
    }

    /// <summary>Antialiased coverage of a rounded rectangle at one pixel center.</summary>
    private static double RoundedCoverage(double x, double y, double width, double height, double radius)
    {
        double limit = Math.Min(width, height) * .5;
        double corner = Math.Clamp(radius, 0, limit);
        double nearX = Between(x, corner, Math.Max(corner, width - corner));
        double nearY = Between(y, corner, Math.Max(corner, height - corner));
        double deltaX = x - nearX, deltaY = y - nearY;
        double distance = Math.Sqrt(deltaX * deltaX + deltaY * deltaY) - corner;
        return 1 - SmoothStep(-.75, .75, distance);
    }

    /// <summary>Distance from a point to a segment, the primitive every line in this file is drawn with.</summary>
    private static double DistanceToSegment(double x, double y, PointD from, PointD to)
    {
        double deltaX = to.X - from.X, deltaY = to.Y - from.Y;
        double lengthSquared = deltaX * deltaX + deltaY * deltaY;
        double amount = lengthSquared <= 1e-9
            ? 0
            : Math.Clamp(((x - from.X) * deltaX + (y - from.Y) * deltaY) / lengthSquared, 0, 1);
        double toX = from.X + deltaX * amount - x, toY = from.Y + deltaY * amount - y;
        return Math.Sqrt(toX * toX + toY * toY);
    }

    /// <summary>Fills a rounded rectangle.</summary>
    private static void FillRoundedRect(Surface surface, double left, double top, double width, double height,
        double radius, double red, double green, double blue, double alpha)
    {
        int x0 = Math.Max(0, (int)Math.Floor(left)), x1 = Math.Min(surface.Width - 1, (int)Math.Ceiling(left + width));
        int y0 = Math.Max(0, (int)Math.Floor(top)), y1 = Math.Min(surface.Height - 1, (int)Math.Ceiling(top + height));
        for (int y = y0; y <= y1; y++)
        {
            for (int x = x0; x <= x1; x++)
            {
                double coverage = RoundedCoverage(x + .5 - left, y + .5 - top, width, height, radius);
                if (coverage <= .004) continue;
                WritePixel(surface, x, y, red, green, blue, alpha * coverage);
            }
        }
    }

    /// <summary>Draws a soft-edged segment of the given thickness.</summary>
    private static void DrawSegment(Surface surface, PointD from, PointD to, double thickness,
        double red, double green, double blue, double alpha)
    {
        double half = Math.Max(.5, thickness * .5);
        int x0 = Math.Max(0, (int)Math.Floor(Math.Min(from.X, to.X) - half - 1));
        int x1 = Math.Min(surface.Width - 1, (int)Math.Ceiling(Math.Max(from.X, to.X) + half + 1));
        int y0 = Math.Max(0, (int)Math.Floor(Math.Min(from.Y, to.Y) - half - 1));
        int y1 = Math.Min(surface.Height - 1, (int)Math.Ceiling(Math.Max(from.Y, to.Y) + half + 1));
        for (int y = y0; y <= y1; y++)
        {
            for (int x = x0; x <= x1; x++)
            {
                double distance = DistanceToSegment(x + .5, y + .5, from, to);
                double coverage = 1 - SmoothStep(half - .75, half + .75, distance);
                if (coverage <= .004) continue;
                WritePixel(surface, x, y, red, green, blue, alpha * coverage);
            }
        }
    }

    /// <summary>Draws an antialiased ring of the given stroke thickness.</summary>
    private static void DrawRing(Surface surface, double centerX, double centerY, double radius, double thickness,
        double red, double green, double blue, double alpha)
    {
        double half = Math.Max(.4, thickness * .5);
        double outer = radius + half + 1;
        int x0 = Math.Max(0, (int)Math.Floor(centerX - outer)), x1 = Math.Min(surface.Width - 1, (int)Math.Ceiling(centerX + outer));
        int y0 = Math.Max(0, (int)Math.Floor(centerY - outer)), y1 = Math.Min(surface.Height - 1, (int)Math.Ceiling(centerY + outer));
        for (int y = y0; y <= y1; y++)
        {
            for (int x = x0; x <= x1; x++)
            {
                double deltaX = x + .5 - centerX, deltaY = y + .5 - centerY;
                double distance = Math.Sqrt(deltaX * deltaX + deltaY * deltaY);
                double coverage = 1 - SmoothStep(half - .6, half + .6, Math.Abs(distance - radius));
                if (coverage <= .004) continue;
                WritePixel(surface, x, y, red, green, blue, alpha * coverage);
            }
        }
    }

    // --- Surface generators ---

    /// <summary>
    /// The lower third's scrim: near-black glass that is nearly opaque on the side the accent bar holds
    /// and fades toward the far edge, with a hairline of light along its top and a soft glow of the
    /// accent along its foot, so the block reads as a lit surface rather than a floating box.
    /// </summary>
    private static Surface LowerThirdPlateSurface(int width, int height, AdjustmentColor accent, bool alignRight)
    {
        var surface = new Surface(width, height);
        double radius = Math.Min(width, height) * .20;
        for (int y = 0; y < height; y++)
        {
            double down = (y + .5) / height;
            for (int x = 0; x < width; x++)
            {
                double along = (x + .5) / width;
                // 1 at the leading edge, 0 at the far one, whichever side the block is docked on.
                double reach = alignRight ? 1 - along : along;
                double coverage = RoundedCoverage(x + .5, y + .5, width, height, radius);
                if (coverage <= .004) continue;
                double alpha = (.90 - .44 * reach) * coverage;
                double accentMix = .10 * (1 - reach);
                double foot = SmoothStep(.90, 1, down) * (1 - reach) * .35;
                double top = SmoothStep(.10, 0, down) * .16;
                WritePixel(surface, x, y,
                    .035 + (accent.Red - .035) * accentMix + foot * accent.Red + top,
                    .038 + (accent.Green - .038) * accentMix + foot * accent.Green + top,
                    .048 + (accent.Blue - .048) * accentMix + foot * accent.Blue + top,
                    Math.Min(1, alpha + foot * .10));
            }
        }
        return surface;
    }

    /// <summary>The accent bar: a rounded slab of the accent color with a soft light falloff down its length.</summary>
    private static Surface AccentBarSurface(int width, int height, AdjustmentColor accent)
    {
        var surface = new Surface(width, height);
        for (int y = 0; y < height; y++)
        {
            double down = (y + .5) / height;
            double shade = .78 + .22 * Math.Sin(Math.PI * down);
            for (int x = 0; x < width; x++)
            {
                double coverage = RoundedCoverage(x + .5, y + .5, width, height, width * .5);
                if (coverage <= .004) continue;
                WritePixel(surface, x, y, accent.Red * shade, accent.Green * shade, accent.Blue * shade, coverage);
            }
        }
        return surface;
    }

    /// <summary>
    /// The viewfinder: four corner brackets inset from the edges by the same margin, plus a short tick
    /// hanging off the middle of the top and bottom edges, all in the same thin bright line.
    /// </summary>
    private static Surface RecFrameSurface(int width, int height)
    {
        var surface = new Surface(width, height);
        double shortSide = Math.Max(1, Math.Min(width, height));
        double margin = Math.Clamp(shortSide * .055, 4, 110);
        double arm = Math.Clamp(shortSide * .15, 8, 300);
        double thickness = Math.Max(1.5, Math.Clamp(shortSide * .0055, 1.5, 9));
        double left = margin, right = Math.Max(margin, width - margin);
        double top = margin, bottom = Math.Max(margin, height - margin);
        double reachX = Math.Min(arm, Math.Max(2, right - left)), reachY = Math.Min(arm, Math.Max(2, bottom - top));
        const double Red = .96, Green = .97, Blue = .99;
        const double Alpha = .88;

        DrawSegment(surface, new(left, top + reachY), new(left, top), thickness, Red, Green, Blue, Alpha);
        DrawSegment(surface, new(left, top), new(left + reachX, top), thickness, Red, Green, Blue, Alpha);
        DrawSegment(surface, new(right, top + reachY), new(right, top), thickness, Red, Green, Blue, Alpha);
        DrawSegment(surface, new(right, top), new(right - reachX, top), thickness, Red, Green, Blue, Alpha);
        DrawSegment(surface, new(left, bottom - reachY), new(left, bottom), thickness, Red, Green, Blue, Alpha);
        DrawSegment(surface, new(left, bottom), new(left + reachX, bottom), thickness, Red, Green, Blue, Alpha);
        DrawSegment(surface, new(right, bottom - reachY), new(right, bottom), thickness, Red, Green, Blue, Alpha);
        DrawSegment(surface, new(right, bottom), new(right - reachX, bottom), thickness, Red, Green, Blue, Alpha);

        // The middle ticks are what tell a viewfinder apart from a plain picture frame.
        double tick = Math.Min(reachX * .55, Math.Min(width, height) * .08);
        double centerX = width * .5;
        DrawSegment(surface, new(centerX, top), new(centerX, top + tick), thickness * .8, Red, Green, Blue, .62);
        DrawSegment(surface, new(centerX, bottom), new(centerX, bottom - tick), thickness * .8, Red, Green, Blue, .62);
        return surface;
    }

    /// <summary>The record lamp: a solid accent disc with an antialiased edge and a soft halo around it.</summary>
    private static Surface RecDotSurface(int size, AdjustmentColor accent)
    {
        var surface = new Surface(size, size);
        double center = size * .5, radius = Math.Max(.8, size * .5 - 1.5);
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                double deltaX = x + .5 - center, deltaY = y + .5 - center;
                double distance = Math.Sqrt(deltaX * deltaX + deltaY * deltaY);
                double disc = 1 - SmoothStep(radius - .9, radius + .9, distance);
                double halo = Math.Exp(-Math.Pow(distance / Math.Max(.5, radius), 2) * 2.4) * .40;
                double alpha = Math.Clamp(disc + halo * (1 - disc), 0, 1);
                if (alpha <= .004) continue;
                double core = 1 - SmoothStep(0, radius, distance);
                WritePixel(surface, x, y,
                    accent.Red + (.35 * core), accent.Green + (.20 * core), accent.Blue + (.20 * core), alpha);
            }
        }
        return surface;
    }

    /// <summary>
    /// A HUD chip: dark glass with a bright accent cap down its leading edge and a hairline of light
    /// along the top, so a label stays legible over a bright sky or a blown-out highlight.
    /// </summary>
    private static Surface ChipSurface(int width, int height, AdjustmentColor accent)
    {
        var surface = new Surface(width, height);
        double radius = Math.Min(width, height) * .28;
        FillRoundedRect(surface, 0, 0, width, height, radius, .035, .040, .052, .78);
        double capWidth = Math.Max(1.5, Math.Min(width * .035, 7));
        FillRoundedRect(surface, 0, 0, capWidth, height, capWidth * .5, accent.Red, accent.Green, accent.Blue, .96);
        FillRoundedRect(surface, 0, 0, width, Math.Max(1, height * .06), radius, .92, .94, .98, .16);
        return surface;
    }

    /// <summary>The callout target: a thin accent ring with four short ticks reaching out of it.</summary>
    private static Surface CalloutRingSurface(int size, AdjustmentColor accent, double thickness)
    {
        var surface = new Surface(size, size);
        double center = size * .5, radius = Math.Max(1, center - 2.5);
        DrawRing(surface, center, center, radius, thickness, accent.Red, accent.Green, accent.Blue, .96);
        double tick = Math.Max(2, radius * .26), tickWidth = Math.Max(1.2, thickness * .7);
        for (int side = 0; side < 4; side++)
        {
            double angle = side * Math.PI * .5 + Math.PI * .25;
            double cosine = Math.Cos(angle), sine = Math.Sin(angle);
            DrawSegment(surface, new(center + cosine * radius, center + sine * radius),
                new(center + cosine * (radius + tick), center + sine * (radius + tick)),
                tickWidth, accent.Red, accent.Green, accent.Blue, .82);
        }
        return surface;
    }

    /// <summary>
    /// The callout leader: the two-elbow polyline from the label box out to the ring, with a dot where
    /// it meets the target so the line terminates on the thing it names.
    /// </summary>
    private static Surface CalloutLeaderSurface(int width, int height, AdjustmentColor accent, double thickness,
        IReadOnlyList<PointD> elbows, PointD ringPoint)
    {
        var surface = new Surface(width, height);
        for (int index = 1; index < elbows.Count; index++)
            DrawSegment(surface, elbows[index - 1], elbows[index], thickness, accent.Red, accent.Green, accent.Blue, .96);
        double dotRadius = Math.Max(1.5, thickness * 1.5);
        FillRoundedRect(surface, ringPoint.X - dotRadius, ringPoint.Y - dotRadius, dotRadius * 2, dotRadius * 2,
            dotRadius, accent.Red, accent.Green, accent.Blue, .96);
        // A ring of the accent at the label end, so the line clearly starts on the box it belongs to.
        double tailRadius = Math.Max(1.2, thickness * 1.15);
        DrawRing(surface, elbows[0].X, elbows[0].Y, tailRadius, Math.Max(1, thickness * .55),
            accent.Red, accent.Green, accent.Blue, .80);
        return surface;
    }

    /// <summary>
    /// The split title's seam: an accent blade with a white-hot line down its middle, and a dark rim
    /// under it so the tear reads over a bright sky as well as over a black one. Both ends taper away,
    /// which is what makes it read as a tear rather than as a rule. A seam only a few rows thick has no
    /// room for the hot line, so it stays the accent color outright.
    /// </summary>
    private static Surface SplitSeamSurface(int width, int height, AdjustmentColor accent)
    {
        var surface = new Surface(width, height);
        double middle = height * .5;
        double taper = Math.Max(2, width * .07);
        bool hasHotCore = height >= 5;
        for (int y = 0; y < height; y++)
        {
            double relative = Math.Abs(y + .5 - middle) / Math.Max(.5, middle);
            double core = 1 - SmoothStep(0, .58, relative);
            double rim = (1 - SmoothStep(.58, 1, relative)) * (1 - core);
            if (core <= .004 && rim <= .004) continue;
            double heat = hasHotCore ? Math.Pow(core, 3.2) * .62 : 0;
            for (int x = 0; x < width; x++)
            {
                double ends = Math.Min(x + .5, width - (x + .5));
                double reach = SmoothStep(0, taper, ends);
                if (reach <= .004) continue;
                if (core > .004)
                    WritePixel(surface, x, y,
                        accent.Red + (1 - accent.Red) * heat,
                        accent.Green + (1 - accent.Green) * heat,
                        accent.Blue + (1 - accent.Blue) * heat,
                        core * reach);
                if (rim > .004) WritePixel(surface, x, y, .02, .02, .03, rim * .55 * reach);
            }
        }
        return surface;
    }

    // --- Layout helpers for the callout ---

    /// <summary>Where the leader first touches the ring: the ring point nearest the label box's anchor.</summary>
    private static PointD RingEntry(PointD anchor, double centerX, double centerY, double radius)
    {
        double deltaX = anchor.X - centerX, deltaY = anchor.Y - centerY;
        double length = Math.Sqrt(deltaX * deltaX + deltaY * deltaY);
        if (length <= 1e-6) return new PointD(centerX + radius, centerY);
        return new PointD(centerX + deltaX / length * radius, centerY + deltaY / length * radius);
    }

    /// <summary>
    /// The anchor, one horizontal run out of the label box, one vertical knee and then the ring entry:
    /// the two elbows that make a documentary callout read as hand-drawn rather than as an arrow.
    /// </summary>
    private static List<PointD> LeaderElbows(PointD anchor, PointD ringPoint)
    {
        double kneeX = anchor.X + (ringPoint.X - anchor.X) * .55;
        double kneeY = anchor.Y + (ringPoint.Y - anchor.Y) * .72;
        return [anchor, new PointD(kneeX, anchor.Y), new PointD(kneeX, kneeY), ringPoint];
    }
}
