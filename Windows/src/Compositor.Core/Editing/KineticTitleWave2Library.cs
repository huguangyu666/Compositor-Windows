using System.Globalization;
using System.Text;

namespace Compositor.Core;

/// <summary>
/// What one <see cref="KineticTitleWave2Library"/> call wrote, for an MCP caller that has to report
/// the result without walking the timeline itself. <see cref="Effect"/> is the library's own name for
/// the look, <see cref="StartFrame"/> is the first authored frame and <see cref="EndFrame"/> is
/// exclusive.
/// </summary>
public sealed record KineticTitleWave2Result(
    string Effect, int StartFrame, int EndFrame, int LayerCount, int KeyframeCount, IReadOnlyList<Guid> LayerIds)
{
    /// <summary>How many frames the authored window holds.</summary>
    public int FrameCount => EndFrame - StartFrame;
}

/// <summary>
/// Native, dependency-free kinetic titles for fast-cut cinema, tech and AMV edits: a typewriter that
/// types out character by character under a blinking caret, a hacker scramble that decodes into the
/// real line, an RGB-split glitch headline that jitters on a stepped cadence, and a sentence whose
/// words pop in elastically one after another.
/// <para>
/// Every title is authored from ordinary editable text layers, so the user can retype, restyle or
/// move any of them afterwards with the normal tools. Each layer's clip is closed through
/// <see cref="EditorDocument.SetAnimationClip"/> on exactly the frames it is visible on: the first
/// frame of the window is inclusive and its end is exclusive, so no frame before or after the title
/// changes and nothing can bleed into a neighboring shot. Every authored key lands inside its own
/// layer's clip, so a title also evaluates to the untouched document outside the window.
/// </para>
/// <para>
/// The whole title publishes as exactly one undoable step through
/// <see cref="EditorDocument.PrepareAutomation"/>: a refused request writes nothing and leaves no
/// history entry. A seed-driven look (the glitch cadence and the scramble garbage) is deterministic,
/// so the same arguments always re-author the same animation.
/// </para>
/// </summary>
public static class KineticTitleWave2Library
{
    /// <summary>
    /// The effect name <see cref="ApplyTypewriterTitle"/> reports: typed characters behind a caret.
    /// </summary>
    public const string TypewriterEffect = "typewriter";

    /// <summary>The effect name <see cref="ApplyScrambleDecodeTitle"/> reports: garbage that decodes.</summary>
    public const string ScrambleEffect = "scramble";

    /// <summary>The effect name <see cref="ApplyGlitchJitterHeadline"/> reports: an RGB-split headline.</summary>
    public const string GlitchEffect = "glitch";

    /// <summary>The effect name <see cref="ApplyWordByWordPop"/> reports: an elastic word build.</summary>
    public const string WordPopEffect = "wordPop";

    /// <summary>Shortest window a title can occupy: a clip needs at least two frames.</summary>
    public const int MinimumClipFrames = 2;

    /// <summary>Frame rate assumed when the document has no timeline yet.</summary>
    public const int DefaultFramesPerSecond = 30;

    /// <summary>Timeline length assumed when the document has no timeline yet.</summary>
    public const int DefaultTimelineFrames = 120;

    /// <summary>Longest copy a title accepts, in UTF-16 units; longer requests are refused.</summary>
    public const int MaxTextLength = 200;

    /// <summary>
    /// Most distinct reveal layers a typewriter or a scramble spends on one title. Longer copy reveals
    /// several characters per step instead of growing the layer stack without bound.
    /// </summary>
    public const int MaxSteps = 32;

    /// <summary>Most words one <see cref="ApplyWordByWordPop"/> sentence may build.</summary>
    public const int MaxWords = 24;

    /// <summary>Largest horizontal glitch offset a headline accepts, in document pixels.</summary>
    public const double MaxJitterPixels = 64;

    /// <summary>Most blink keys a caret writes, so a very long window cannot flood the timeline.</summary>
    private const int MaxBlinkKeys = 120;

    /// <summary>Most jitter beats a glitch headline writes.</summary>
    private const int MaxBeats = 90;

    /// <summary>Smallest type a title shrinks to before the request is refused.</summary>
    private const double MinFontSize = 8;

    /// <summary>Width of the canvas a title is allowed to occupy, as a fraction, so it never bleeds off frame.</summary>
    private const double WidthFraction = .92;

    /// <summary>Fraction of the window a typewriter spends typing; the rest is the readable hold.</summary>
    private const double TypingFraction = .72;

    /// <summary>The interpolation that snaps: a caret jumps and a glitch pose holds until the next beat.</summary>
    private const string Hold = "hold";

    /// <summary>The interpolation that eases, which is what an elastic pop needs.</summary>
    private const string Smooth = "smooth";

    // ---- typewriter ----

    /// <summary>
    /// Types <paramref name="text"/> out character by character: one editable text layer per revealed
    /// prefix, each clipped to exactly the frames it is the longest prefix on, so the line grows one
    /// glyph at a time inside <c>[startFrame, endFrame)</c> and holds the full line to the end. The
    /// prefix layers share one left edge measured from the finished line, so the glyphs never shift as
    /// the line grows, and the finished line is centered on the canvas.
    /// </summary>
    /// <param name="doc">The live document to author into.</param>
    /// <param name="text">The line to type; blank copy is refused.</param>
    /// <param name="startFrame">First frame the title is visible on, inclusive.</param>
    /// <param name="endFrame">First frame it is not visible on, exclusive.</param>
    /// <param name="yFrac">Vertical center of the line as a fraction of the canvas height, 0.02 through 0.98.</param>
    /// <param name="showCursor">Whether a block caret follows the typing and keeps blinking until the window ends.</param>
    /// <param name="color">Ink of the line and the caret; null keeps the default warm white.</param>
    /// <returns>What was written, or <see langword="null"/> when the request was refused and the document was left untouched.</returns>
    public static KineticTitleWave2Result? ApplyTypewriterTitle(EditorDocument doc, string text, int startFrame,
        int endFrame, double yFrac = .5, bool showCursor = true, ColorRgba? color = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        string copy = CleanText(text);
        if (copy.Length == 0 || copy.Length > MaxTextLength) return null;
        if (!TryPlanWindow(doc, startFrame, endFrame, out var window)) return null;
        if (!double.IsFinite(yFrac)) yFrac = .5;

        const string fontName = "Segoe UI";
        const double tracking = 2;
        var ink = Ink(color, .97, .97, .99);
        double canvasWidth = doc.Snapshot.Manifest.Width, canvasHeight = doc.Snapshot.Manifest.Height;
        double preferredSize = Math.Clamp(canvasHeight * .075, 18, 140);
        if (!TryFit(fontName, tracking, copy, preferredSize, canvasWidth * WidthFraction,
                out double fontSize, out var lineBox)) return null;

        int[] starts = ElementStarts(copy);
        int span = window.Span;
        int stepCount = Math.Max(1, Math.Min(Math.Min(starts.Length, MaxSteps), span));
        int typingFrames = stepCount >= span
            ? span
            : Math.Clamp((int)Math.Round(span * TypingFraction, MidpointRounding.AwayFromZero), stepCount, span - 1);
        var steps = new RevealStep[stepCount];
        for (int index = 0; index < stepCount; index++)
        {
            int revealed = Math.Max(1, (int)Math.Ceiling((index + 1) * (double)starts.Length / stepCount));
            string prefix = Prefix(copy, starts, revealed);
            int inFrame = window.Start + (int)Math.Round(index * (double)typingFrames / stepCount, MidpointRounding.AwayFromZero);
            int outFrame = index + 1 < stepCount
                ? window.Start + (int)Math.Round((index + 1) * (double)typingFrames / stepCount, MidpointRounding.AwayFromZero)
                : window.End;
            if (outFrame <= inFrame) return null;
            steps[index] = new RevealStep(prefix, inFrame, outFrame);
        }

        int caretWidth = Math.Max(2, (int)Math.Round(fontSize * .085, MidpointRounding.AwayFromZero));
        int caretHeight = Math.Max(6, (int)Math.Round(fontSize * .86, MidpointRounding.AwayFromZero));
        double leftEdge = (canvasWidth - lineBox.Width) / 2;
        double centerY = canvasHeight * Math.Clamp(yFrac, .02, .98);
        double top = centerY - lineBox.Height / 2;
        var caretCenters = showCursor
            ? CaretCenters(steps, fontName, fontSize, tracking, ink, leftEdge, lineBox.Width, caretWidth)
            : Array.Empty<double>();

        long surfaces = (long)stepCount * (long)Math.Ceiling(lineBox.Width) * (long)Math.Ceiling(lineBox.Height);
        int layers = stepCount + (showCursor ? 1 : 0);
        if (!HasRoom(doc, layers) || !FitsBudget(doc, surfaces)) return null;

        var ids = new List<Guid>(layers);
        int keyframes = 0;
        bool ok = true;
        var edit = doc.PrepareAutomation(draft =>
        {
            if (!draft.SetAnimationSettings(window.Duration, window.Fps, window.Loop))
            {
                ok = false;
                return;
            }

            for (int index = 0; index < steps.Length; index++)
            {
                var step = steps[index];
                var layer = draft.AddTextLayer(
                    Style(step.Prefix, fontName, fontSize, tracking, TextAlignment.Left, ink),
                    new PointD(leftEdge, top));
                if (layer is null || !draft.SetAnimationClip(layer.Id, step.InFrame, step.OutFrame))
                {
                    ok = false;
                    return;
                }
                // The last reveal is the finished line, which keeps the name the text itself earns.
                if (index + 1 < steps.Length) layer.Name = "Typewriter " + (index + 1).ToString(CultureInfo.InvariantCulture);
                ids.Add(layer.Id);
            }

            if (showCursor)
            {
                var caret = draft.AddShapeLayer(new ShapeStyle
                {
                    Kind = ShapeKind.Rectangle,
                    Red = ink.Red,
                    Green = ink.Green,
                    Blue = ink.Blue,
                }, caretWidth, caretHeight, new PointD(0, 0));
                caret.Name = "Typewriter Caret";
                caret.Transform.Origin = new PointD(caretCenters[0] - caretWidth / 2.0, centerY - caretHeight / 2.0);
                if (!draft.SetAnimationClip(caret.Id, window.Start, window.End))
                {
                    ok = false;
                    return;
                }
                if (!WriteCaretKeys(draft, caret.Id, steps, caretCenters, window, out keyframes))
                {
                    ok = false;
                    return;
                }
                ids.Add(caret.Id);
            }

            // Keep the finished line selected rather than the caret drawn above it.
            draft.Snapshot.Manifest.ActiveLayerId = ids[steps.Length - 1];
        }, "KineticTypewriterTitle");

        if (!ok || !edit.Commit()) return null;
        return new KineticTitleWave2Result(TypewriterEffect, window.Start, window.End, ids.Count, keyframes, ids);
    }

    /// <summary>
    /// Where the caret's center sits on each reveal step: just past the last typed glyph, measured from
    /// the same rasterizer that draws the layer, so the caret lands on the line and not near it. A
    /// prefix that cannot be measured falls back to the share of the finished line it has revealed.
    /// </summary>
    private static double[] CaretCenters(IReadOnlyList<RevealStep> steps, string fontName, double fontSize,
        double tracking, AdjustmentColor ink, double leftEdge, double lineWidth, int caretWidth)
    {
        var centers = new double[steps.Count];
        double inset = LayerTextStyle.Padding + fontSize * .1;
        double completed = Math.Max(0, lineWidth - inset - LayerTextStyle.Padding);
        for (int index = 0; index < steps.Count; index++)
        {
            double advance = completed * (index + 1) / steps.Count;
            if (TryMeasure(Style(steps[index].Prefix, fontName, fontSize, tracking, TextAlignment.Left, ink),
                    out var prefixBox)) advance = Math.Max(0, prefixBox.Width - inset - LayerTextStyle.Padding);
            centers[index] = leftEdge + LayerTextStyle.Padding + advance + caretWidth / 2.0;
        }
        return centers;
    }

    /// <summary>
    /// Writes the caret's whole performance: one held position key per reveal step, which is what makes
    /// it jump rather than glide, then alternating opacities at a steady blink rate. Every key lands
    /// inside <c>[window.Start, window.End)</c>.
    /// </summary>
    private static bool WriteCaretKeys(EditorDocument draft, Guid caretId, IReadOnlyList<RevealStep> steps,
        IReadOnlyList<double> centers, in Window window, out int keyframes)
    {
        var sheet = new KeySheet(Hold);
        for (int index = 0; index < steps.Count; index++)
            sheet.Set(steps[index].InFrame, AnimationProperty.PositionX, centers[index]);

        int half = Math.Clamp((int)Math.Round(window.Fps / 6.0, MidpointRounding.AwayFromZero), 2, 15);
        int blinks = Math.Min(MaxBlinkKeys, (window.Span + half - 1) / half);
        for (int index = 0; index <= blinks; index++)
        {
            int frame = window.Start + index * half;
            if (frame >= window.End) break;
            sheet.Set(frame, AnimationProperty.Opacity, index % 2 == 0 ? 1.0 : 0.0);
        }
        return sheet.Write(draft, caretId, out keyframes);
    }

    // ---- scramble decode ----

    /// <summary>
    /// Reveals <paramref name="text"/> the way a hacker film decodes a signal: <paramref name="decodeFrames"/>
    /// frames of garbage that locks one more real character each frame, left to right, until the line is
    /// the real copy for the rest of the window. Garbage is drawn from the line's own characters and the
    /// steps share one left edge, so the width never jumps. One editable text layer per decode step, each
    /// clipped to exactly the frames it shows, then the readable hold.
    /// </summary>
    /// <param name="doc">The live document to author into.</param>
    /// <param name="text">The line to decode; blank copy is refused.</param>
    /// <param name="startFrame">First frame the title is visible on, inclusive.</param>
    /// <param name="decodeFrames">How many frames the decoding takes, at least 2.</param>
    /// <param name="holdFrames">How long the decoded line then holds, at least 1.</param>
    /// <param name="seed">Seed of the garbage, so the same seed re-authors the same frames.</param>
    /// <param name="color">Ink of the line; null keeps the default phosphor green.</param>
    /// <returns>What was written, or <see langword="null"/> when the request was refused and the document was left untouched.</returns>
    public static KineticTitleWave2Result? ApplyScrambleDecodeTitle(EditorDocument doc, string text, int startFrame,
        int decodeFrames = 18, int holdFrames = 30, int seed = 42, ColorRgba? color = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        string copy = CleanText(text);
        if (copy.Length == 0 || copy.Length > MaxTextLength) return null;
        if (decodeFrames < 2 || holdFrames < 1) return null;
        long end = (long)startFrame + decodeFrames + holdFrames;
        if (end > ProjectTimeline.MaxFrames || !TryPlanWindow(doc, startFrame, (int)end, out var window)) return null;

        const string fontName = "Consolas";
        const double tracking = 2;
        var ink = Ink(color, .42, 1.0, .62);
        double canvasWidth = doc.Snapshot.Manifest.Width, canvasHeight = doc.Snapshot.Manifest.Height;
        double preferredSize = Math.Clamp(canvasHeight * .062, 16, 120);
        // Leave room for the garbage to be a little wider than the finished line.
        if (!TryFit(fontName, tracking, copy, preferredSize, canvasWidth * WidthFraction * .92,
                out double fontSize, out var lineBox)) return null;

        int[] starts = ElementStarts(copy);
        int stepCount = Math.Min(decodeFrames, MaxSteps);
        var pool = ScramblePool(copy, starts);
        var random = new Lcg(seed);
        var steps = new RevealStep[stepCount];
        for (int index = 0; index < stepCount; index++)
        {
            int locked = Math.Max(1, (int)Math.Ceiling((index + 1) * (double)starts.Length / stepCount));
            int inFrame = window.Start + (int)Math.Round(index * (double)decodeFrames / stepCount, MidpointRounding.AwayFromZero);
            int outFrame = index + 1 < stepCount
                ? window.Start + (int)Math.Round((index + 1) * (double)decodeFrames / stepCount, MidpointRounding.AwayFromZero)
                : window.End;
            if (outFrame <= inFrame) return null;
            steps[index] = new RevealStep(Scramble(copy, starts, locked, pool, random), inFrame, outFrame);
        }

        double leftEdge = (canvasWidth - lineBox.Width) / 2;
        double top = canvasHeight * .5 - lineBox.Height / 2;
        long surfaces = (long)stepCount * (long)Math.Ceiling(lineBox.Width) * (long)Math.Ceiling(lineBox.Height);
        if (!HasRoom(doc, stepCount) || !FitsBudget(doc, surfaces)) return null;

        var ids = new List<Guid>(stepCount);
        var edit = doc.PrepareAutomation(draft =>
        {
            if (!draft.SetAnimationSettings(window.Duration, window.Fps, window.Loop)) return;
            for (int index = 0; index < steps.Length; index++)
            {
                var step = steps[index];
                var layer = draft.AddTextLayer(
                    Style(step.Prefix, fontName, fontSize, tracking, TextAlignment.Left, ink),
                    new PointD(leftEdge, top));
                if (layer is null || !draft.SetAnimationClip(layer.Id, step.InFrame, step.OutFrame)) return;
                layer.Name = index + 1 < steps.Length
                    ? "Scramble " + (index + 1).ToString(CultureInfo.InvariantCulture)
                    : EditorDocument.TextLayerName(copy);
                ids.Add(layer.Id);
            }
            draft.Snapshot.Manifest.ActiveLayerId = ids[^1];
        }, "KineticScrambleDecodeTitle");

        // The lambda simply stops early on a refusal, so a short stack is what reports it.
        if (ids.Count != stepCount || !edit.Commit()) return null;
        return new KineticTitleWave2Result(ScrambleEffect, window.Start, window.End, ids.Count, 0, ids);
    }

    // ---- glitch jitter headline ----

    /// <summary>
    /// Splits <paramref name="text"/> into the RGB ghosting of a damaged signal: a solid headline with a
    /// red copy pushed one way and a cyan copy pushed the other, all three snapping to a new offset on a
    /// stepped cadence, with the ghosts flickering in opacity and the headline taking an occasional
    /// micro-roll. The cadence and every offset come from <paramref name="seed"/>, so the same request
    /// re-authors the same glitch.
    /// </summary>
    /// <param name="doc">The live document to author into.</param>
    /// <param name="text">The headline; blank copy is refused.</param>
    /// <param name="startFrame">First frame the title is visible on, inclusive.</param>
    /// <param name="endFrame">First frame it is not visible on, exclusive.</param>
    /// <param name="jitterPx">Largest horizontal offset of the headline, in document pixels, 0.5 through <see cref="MaxJitterPixels"/>.</param>
    /// <param name="seed">Seed of the jitter, so the same seed re-authors the same glitch.</param>
    /// <returns>What was written, or <see langword="null"/> when the request was refused and the document was left untouched.</returns>
    public static KineticTitleWave2Result? ApplyGlitchJitterHeadline(EditorDocument doc, string text, int startFrame,
        int endFrame, double jitterPx = 8, int seed = 42)
    {
        ArgumentNullException.ThrowIfNull(doc);
        string copy = CleanText(text);
        if (copy.Length == 0 || copy.Length > MaxTextLength) return null;
        if (!double.IsFinite(jitterPx)) jitterPx = 8;
        jitterPx = Math.Clamp(jitterPx, .5, MaxJitterPixels);
        if (!TryPlanWindow(doc, startFrame, endFrame, out var window)) return null;

        const string fontName = "Impact";
        const double tracking = 1;
        var headlineInk = new AdjustmentColor(.98, .98, 1.0);
        var redInk = new AdjustmentColor(1.0, .16, .24);
        var cyanInk = new AdjustmentColor(.14, .92, 1.0);
        double canvasWidth = doc.Snapshot.Manifest.Width, canvasHeight = doc.Snapshot.Manifest.Height;
        double preferredSize = Math.Clamp(canvasHeight * .13, 26, 190);
        if (!TryFit(fontName, tracking, copy, preferredSize, canvasWidth * WidthFraction,
                out double fontSize, out var lineBox)) return null;

        double centerX = canvasWidth / 2, centerY = canvasHeight * .48;
        double split = Math.Max(1.5, jitterPx * .75);
        int beat = Math.Clamp((int)Math.Round(window.Fps / 12.0, MidpointRounding.AwayFromZero), 1, 6);
        int beats = Math.Min(MaxBeats, Math.Max(1, (window.Span + beat - 1) / beat));

        long surfaces = 3L * (long)Math.Ceiling(lineBox.Width) * (long)Math.Ceiling(lineBox.Height);
        if (!HasRoom(doc, 3) || !FitsBudget(doc, surfaces)) return null;

        var ids = new List<Guid>(3);
        int keyframes = 0;
        bool ok = true;
        var edit = doc.PrepareAutomation(draft =>
        {
            if (!draft.SetAnimationSettings(window.Duration, window.Fps, window.Loop))
            {
                ok = false;
                return;
            }

            var ghosts = new List<ProjectLayerRecord>(2);
            var ghostInks = new[] { redInk, cyanInk };
            var ghostNames = new[] { "Glitch Red Ghost", "Glitch Cyan Ghost" };
            for (int index = 0; index < ghostInks.Length; index++)
            {
                var ghost = draft.AddTextLayer(
                    Style(copy, fontName, fontSize, tracking, TextAlignment.Center, ghostInks[index]), new PointD(0, 0));
                if (ghost is null || !draft.SetAnimationClip(ghost.Id, window.Start, window.End))
                {
                    ok = false;
                    return;
                }
                ghost.Name = ghostNames[index];
                ghosts.Add(ghost);
                ids.Add(ghost.Id);
            }

            var headline = draft.AddTextLayer(
                Style(copy, fontName, fontSize, tracking, TextAlignment.Center, headlineInk), new PointD(0, 0));
            if (headline is null || !draft.SetAnimationClip(headline.Id, window.Start, window.End))
            {
                ok = false;
                return;
            }
            Place(headline, centerX, centerY);
            foreach (var ghost in ghosts) Place(ghost, centerX, centerY);
            headline.Name = EditorDocument.TextLayerName(copy);
            ids.Add(headline.Id);

            var random = new Lcg(seed);
            var headlineKeys = new KeySheet(Hold);
            var redKeys = new KeySheet(Hold);
            var cyanKeys = new KeySheet(Hold);
            for (int index = 0; index < beats; index++)
            {
                int frame = window.Start + index * beat;
                if (frame >= window.End) break;
                // The first beat is the resting pose, so the headline starts on its mark.
                double dx = index == 0 ? 0 : random.Signed() * jitterPx;
                double dy = index == 0 ? 0 : random.Signed() * jitterPx * .45;
                // A rare micro-roll keeps the letterforms from reading as a still image.
                double roll = index > 0 && random.Unit() < .22 ? random.Signed() * 1.6 : 0;
                headlineKeys.Set(frame, AnimationProperty.PositionX, centerX + dx);
                headlineKeys.Set(frame, AnimationProperty.PositionY, centerY + dy);
                headlineKeys.Set(frame, AnimationProperty.Rotation, roll);
                redKeys.Set(frame, AnimationProperty.PositionX, centerX + dx + split);
                redKeys.Set(frame, AnimationProperty.PositionY, centerY + dy * .5);
                redKeys.Set(frame, AnimationProperty.Opacity, .32 + random.Unit() * .5);
                cyanKeys.Set(frame, AnimationProperty.PositionX, centerX + dx - split);
                cyanKeys.Set(frame, AnimationProperty.PositionY, centerY + dy * .5);
                cyanKeys.Set(frame, AnimationProperty.Opacity, .32 + random.Unit() * .5);
            }

            if (!headlineKeys.Write(draft, headline.Id, out int written)
                || !redKeys.Write(draft, ghosts[0].Id, out int redWritten)
                || !cyanKeys.Write(draft, ghosts[1].Id, out int cyanWritten))
            {
                ok = false;
                return;
            }
            keyframes = written + redWritten + cyanWritten;
            draft.Snapshot.Manifest.ActiveLayerId = headline.Id;
        }, "KineticGlitchHeadline");

        if (!ok || !edit.Commit()) return null;
        return new KineticTitleWave2Result(GlitchEffect, window.Start, window.End, ids.Count, keyframes, ids);
    }

    // ---- word by word pop ----

    /// <summary>
    /// Builds <paramref name="sentence"/> one word at a time: every word is its own centered text layer,
    /// laid out left to right along the finished line, clipped from the frame it arrives on, and popped
    /// in from a shrunken, transparent pose through an overshoot and a rebound, which is the elastic
    /// settle. The last word carries the accent, and the whole line holds for a second once the final
    /// word has landed.
    /// </summary>
    /// <param name="doc">The live document to author into.</param>
    /// <param name="sentence">The line to build; blank copy is refused.</param>
    /// <param name="startFrame">First frame the first word is visible on, inclusive.</param>
    /// <param name="framesPerWord">Frames between one word's arrival and the next, at least 1.</param>
    /// <param name="accentColor">Ink of the final word; null keeps the default warm amber.</param>
    /// <returns>What was written, or <see langword="null"/> when the request was refused and the document was left untouched.</returns>
    public static KineticTitleWave2Result? ApplyWordByWordPop(EditorDocument doc, string sentence, int startFrame,
        int framesPerWord = 8, ColorRgba? accentColor = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        string copy = CleanText(sentence);
        if (copy.Length == 0 || copy.Length > MaxTextLength) return null;
        if (framesPerWord < 1 || framesPerWord > 240) return null;
        string[] words = copy.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length is < 1 or > MaxWords) return null;

        var timeline = doc.Snapshot.Manifest.Timeline;
        int fps = timeline is { FramesPerSecond: >= 1 and <= 120 } ? timeline.FramesPerSecond : DefaultFramesPerSecond;
        long end = (long)startFrame + (long)words.Length * framesPerWord + Math.Max(24, fps);
        if (startFrame < 0 || end > ProjectTimeline.MaxFrames) return null;
        if (!TryPlanWindow(doc, startFrame, (int)end, out var window)) return null;

        const string fontName = "Impact";
        const double tracking = 1;
        var baseInk = new AdjustmentColor(.99, .99, 1.0);
        var accentInk = Ink(accentColor, 1.0, .83, .25);
        double canvasWidth = doc.Snapshot.Manifest.Width, canvasHeight = doc.Snapshot.Manifest.Height;
        double maxWidth = canvasWidth * WidthFraction * .96;
        double size = Math.Clamp(canvasHeight * .11, 20, 150);
        var advances = new double[words.Length];
        double total = 0;
        double gap = size * .26;
        for (int attempt = 0; attempt < 4; attempt++)
        {
            gap = size * .26;
            total = gap * (words.Length - 1);
            for (int index = 0; index < words.Length; index++)
            {
                if (!TryMeasure(Style(words[index], fontName, size, tracking, TextAlignment.Left, baseInk), out var box))
                    return null;
                advances[index] = Math.Max(1, box.Width - 2 * LayerTextStyle.Padding - size * .1);
                total += advances[index];
            }
            if (total <= maxWidth) break;
            double next = Math.Max(MinFontSize, size * maxWidth / total);
            if (!(next < size)) break;
            size = next;
        }
        if (total > maxWidth) return null;

        double centerY = canvasHeight * .48;
        var lefts = new double[words.Length];
        double cursor = (canvasWidth - total) / 2;
        for (int index = 0; index < words.Length; index++)
        {
            lefts[index] = cursor;
            cursor += advances[index] + gap;
        }

        double wordHeight = Math.Ceiling(size * 1.2 + 2 * LayerTextStyle.Padding);
        long surfaces = 0;
        foreach (double advance in advances)
            surfaces += (long)Math.Ceiling(advance + 2 * LayerTextStyle.Padding + size * .1) * (long)wordHeight;
        if (!HasRoom(doc, words.Length) || !FitsBudget(doc, surfaces)) return null;

        var ids = new List<Guid>(words.Length);
        int keyframes = 0;
        bool ok = true;
        var edit = doc.PrepareAutomation(draft =>
        {
            if (!draft.SetAnimationSettings(window.Duration, window.Fps, window.Loop))
            {
                ok = false;
                return;
            }

            int last = window.End - 1;
            for (int index = 0; index < words.Length; index++)
            {
                var ink = index + 1 == words.Length ? accentInk : baseInk;
                var layer = draft.AddTextLayer(Style(words[index], fontName, size, tracking, TextAlignment.Left, ink),
                    new PointD(0, 0));
                if (layer is null) { ok = false; return; }
                layer.Transform.Origin = new PointD(lefts[index] - LayerTextStyle.Padding,
                    centerY - layer.Transform.Size.Height / 2);
                int appear = window.Start + index * framesPerWord;
                if (!draft.SetAnimationClip(layer.Id, appear, window.End))
                {
                    ok = false;
                    return;
                }
                ids.Add(layer.Id);

                var sheet = new KeySheet(Smooth);
                sheet.Set(appear, AnimationProperty.ScaleX, .62);
                sheet.Set(appear, AnimationProperty.ScaleY, .62);
                sheet.Set(appear, AnimationProperty.Opacity, 0);
                sheet.Set(appear, AnimationProperty.PositionY, centerY + size * .22);
                int overshoot = Math.Min(last, appear + 1);
                sheet.Set(overshoot, AnimationProperty.ScaleX, 1.14);
                sheet.Set(overshoot, AnimationProperty.ScaleY, 1.14);
                sheet.Set(overshoot, AnimationProperty.Opacity, 1);
                sheet.Set(overshoot, AnimationProperty.PositionY, centerY - size * .02);
                int settle = Math.Min(last, appear + 2);
                sheet.Set(settle, AnimationProperty.ScaleX, .96);
                sheet.Set(settle, AnimationProperty.ScaleY, .96);
                sheet.Set(settle, AnimationProperty.PositionY, centerY);
                int rest = Math.Min(last, appear + 3);
                sheet.Set(rest, AnimationProperty.ScaleX, 1);
                sheet.Set(rest, AnimationProperty.ScaleY, 1);
                if (!sheet.Write(draft, layer.Id, out int written))
                {
                    ok = false;
                    return;
                }
                keyframes += written;
            }
            draft.Snapshot.Manifest.ActiveLayerId = ids[^1];
        }, "KineticWordByWordPop");

        if (!ok || !edit.Commit()) return null;
        return new KineticTitleWave2Result(WordPopEffect, window.Start, window.End, ids.Count, keyframes, ids);
    }

    // ---- text helpers ----

    /// <summary>Folds copy onto one line: runs of whitespace become single spaces.</summary>
    private static string CleanText(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        string[] words = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return words.Length == 0 ? "" : string.Join(" ", words);
    }

    /// <summary>The start index of every grapheme cluster, so a title never splits a surrogate pair.</summary>
    private static int[] ElementStarts(string value) => StringInfo.ParseCombiningCharacters(value);

    /// <summary>The first <paramref name="count"/> grapheme clusters of a line.</summary>
    private static string Prefix(string value, int[] starts, int count)
    {
        if (count <= 0) return "";
        if (count >= starts.Length) return value;
        return value[..starts[count]];
    }

    /// <summary>The distinct non-blank characters a line can scramble itself into.</summary>
    private static IReadOnlyList<string> ScramblePool(string value, int[] starts)
    {
        var pool = new List<string>(Math.Min(starts.Length, 32));
        for (int index = 0; index < starts.Length; index++)
        {
            string element = ElementAt(value, starts, index);
            if (element.Length == 0 || char.IsWhiteSpace(element, 0) || pool.Contains(element, StringComparer.Ordinal))
                continue;
            pool.Add(element);
        }
        // A repeated single character has nothing to scramble into, so borrow two block glyphs.
        if (pool.Count < 2) pool.AddRange(["#", "█"]);
        return pool;
    }

    /// <summary>
    /// One decode step: the locked prefix stays literal, every later character becomes seeded garbage,
    /// and whitespace is kept so the word breaks of the finished line never move.
    /// </summary>
    private static string Scramble(string value, int[] starts, int locked, IReadOnlyList<string> pool, Lcg random)
    {
        var builder = new StringBuilder(value.Length + 8);
        for (int index = 0; index < starts.Length; index++)
        {
            string element = ElementAt(value, starts, index);
            if (element.Length > 0 && char.IsWhiteSpace(element, 0)) builder.Append(element);
            else builder.Append(index < locked ? element : pool[random.Index(pool.Count)]);
        }
        return builder.ToString();
    }

    private static string ElementAt(string value, int[] starts, int index) =>
        value[starts[index]..(index + 1 < starts.Length ? starts[index + 1] : value.Length)];

    // ---- type helpers ----

    /// <summary>The style a title rasterizes from.</summary>
    private static LayerTextStyle Style(string content, string fontName, double size, double tracking,
        TextAlignment alignment, AdjustmentColor ink) => new()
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
    /// Measures a style exactly the way the rasterizer will, so a title learns its box before a layer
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
    /// Shrinks a line until it fits the width it has to live in. Each pass is one proportional step on
    /// the measured width, which is exact enough that a second pass is only there for the padding and
    /// the ceiling the rasterizer adds.
    /// </summary>
    private static bool TryFit(string fontName, double tracking, string content, double preferredSize,
        double maxWidth, out double size, out SizeD box)
    {
        size = preferredSize;
        box = default;
        if (!TryMeasure(Style(content, fontName, size, tracking, TextAlignment.Left, new AdjustmentColor()), out box))
            return false;
        for (int attempt = 0; attempt < 4 && box.Width > maxWidth; attempt++)
        {
            double next = Math.Max(MinFontSize, size * maxWidth / box.Width);
            if (!(next < size)) break;
            size = next;
            if (!TryMeasure(Style(content, fontName, size, tracking, TextAlignment.Left, new AdjustmentColor()), out box))
                return false;
        }
        return box.Width <= maxWidth + .5;
    }

    /// <summary>Reads an optional [red, green, blue(, alpha)] ink; unusable channels fall back per channel.</summary>
    private static AdjustmentColor Ink(ColorRgba? color, double red, double green, double blue)
    {
        if (color is not { } value) return new AdjustmentColor(red, green, blue);
        return new AdjustmentColor(Channel(value.Red, red), Channel(value.Green, green), Channel(value.Blue, blue));
    }

    private static double Channel(double value, double fallback) => double.IsFinite(value) ? Math.Clamp(value, 0, 1) : fallback;

    /// <summary>Centers a layer's unrotated bounds on the requested document point.</summary>
    private static void Place(ProjectLayerRecord layer, double centerX, double centerY) =>
        layer.Transform.Origin = new PointD(centerX - layer.Transform.Size.Width / 2,
            centerY - layer.Transform.Size.Height / 2);

    // ---- automation plumbing ----

    /// <summary>Where a title sits on the timeline: its inclusive first frame, exclusive last one and the timeline it needs.</summary>
    private readonly record struct Window(int Start, int End, int Fps, int Duration, bool Loop)
    {
        /// <summary>How many frames the window holds.</summary>
        public int Span => End - Start;
    }

    /// <summary>One reveal step: the copy shown and the exact frames it is shown on.</summary>
    private readonly record struct RevealStep(string Prefix, int InFrame, int OutFrame);

    /// <summary>
    /// Whether a window can hold a title at all: inside the timeline and at least two frames long. The
    /// returned timeline is long enough to hold the window without shrinking the current one, and keeps
    /// the document's own rate and loop setting.
    /// </summary>
    private static bool TryPlanWindow(EditorDocument doc, int startFrame, int endFrame, out Window window)
    {
        window = default;
        if (startFrame < 0 || endFrame > ProjectTimeline.MaxFrames
            || endFrame < startFrame + (long)MinimumClipFrames) return false;
        var timeline = doc.Snapshot.Manifest.Timeline;
        int fps = timeline is { FramesPerSecond: >= 1 and <= 120 } ? timeline.FramesPerSecond : DefaultFramesPerSecond;
        int duration = Math.Max(timeline?.DurationFrames ?? DefaultTimelineFrames, endFrame);
        if (duration < 1) return false;
        window = new Window(startFrame, endFrame, fps, duration, timeline?.Loop ?? true);
        return true;
    }

    /// <summary>Whether the document has room for <paramref name="layers"/> more layers.</summary>
    private static bool HasRoom(EditorDocument doc, int layers) =>
        doc.Snapshot.Manifest.Layers.Count + (long)layers <= Limits.MaxLayers;

    /// <summary>
    /// True when the surfaces a call is about to rasterize still fit the document pixel budget, counted
    /// the way the automation draft counts them, so a refusal happens before a fork is thrown away.
    /// </summary>
    private static bool FitsBudget(EditorDocument doc, long pixels)
    {
        long used = 0;
        foreach (var image in doc.Snapshot.Images.Values) used += image.PixelCount;
        foreach (var mask in doc.Snapshot.Masks.Values) used += (long)mask.Width * mask.Height;
        return pixels >= 0 && used + pixels <= Limits.DocumentPixelBudget;
    }

    /// <summary>
    /// Keys collected per frame, so one frame is written once however many properties it carries, and a
    /// layer's whole performance is a handful of ordinary editor keyframe operations.
    /// </summary>
    private sealed class KeySheet(string interpolation)
    {
        private readonly SortedDictionary<int, Dictionary<AnimationProperty, double>> frames = new();

        /// <summary>Records one value at one frame, replacing an earlier value of the same property there.</summary>
        public void Set(int frame, AnimationProperty property, double value)
        {
            if (frame < 0) return;
            if (!frames.TryGetValue(frame, out var values)) frames[frame] = values = new Dictionary<AnimationProperty, double>(3);
            values[property] = value;
        }

        /// <summary>Writes every collected frame to one layer; false as soon as the editor refuses one.</summary>
        public bool Write(EditorDocument draft, Guid layerId, out int keyframes)
        {
            keyframes = 0;
            foreach (var (frame, values) in frames)
            {
                if (!draft.SetAnimationKeys(layerId, frame, values, interpolation)) return false;
                keyframes += values.Count;
            }
            return true;
        }
    }

    /// <summary>
    /// A tiny fixed xorshift generator, so a seeded look re-renders identically on every machine and in
    /// every run. The state wraps as a uint, which is what makes a negative seed usable as well.
    /// </summary>
    private sealed class Lcg(int seed)
    {
        private uint state = seed == 0 ? 0x9E37_79B9u : (uint)seed;

        /// <summary>The next 32-bit word of the stream.</summary>
        public uint Next()
        {
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            return state;
        }

        /// <summary>A value in [0, 1).</summary>
        public double Unit() => Next() / 4_294_967_296.0;

        /// <summary>A value in [-1, 1).</summary>
        public double Signed() => Unit() * 2 - 1;

        /// <summary>An index in [0, count); the only caller passes a non-empty pool.</summary>
        public int Index(int count) => (int)(Next() % (uint)count);
    }
}
