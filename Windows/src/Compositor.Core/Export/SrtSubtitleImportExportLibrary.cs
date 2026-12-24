using System.Globalization;
using System.Text;

namespace Compositor.Core;

/// <summary>
/// One timed subtitle line, as a SubRip <c>.srt</c> or WebVTT <c>.vtt</c> file states it: the number the
/// cue carries, the instant it appears, the instant it leaves and the words themselves.
/// <para>
/// <see cref="Start"/> is inclusive and <see cref="End"/> is exclusive, the same half-open convention the
/// timeline's clips use, so a cue that ends where the next one starts is exactly abutted instead of
/// overlapping by one frame. The text keeps the cue's own line breaks (a two-line subtitle is one cue with
/// one <c>\n</c> in it, not two cues) and never carries a trailing newline; markup is removed when the cue is
/// parsed, so what a text layer paints is what the viewer reads.
/// </para>
/// </summary>
/// <param name="Index">The cue's number: the integer a SubRip block prints above its clock, or the
/// position of the cue in the file when the block has none.</param>
/// <param name="Start">First instant the line is on screen.</param>
/// <param name="End">First instant it is off screen again.</param>
/// <param name="Text">The words, one line break per subtitle line.</param>
public sealed record SubtitleCue(int Index, TimeSpan Start, TimeSpan End, string Text)
{
    /// <summary>How long the line stays on screen: <see cref="End"/> minus <see cref="Start"/>.</summary>
    public TimeSpan Duration => End - Start;

    /// <summary>Whether the cue names a non-empty span of time, which is what makes it playable.</summary>
    public bool IsTimed => End > Start;

    /// <summary>Whether the cue carries at least one non-blank line.</summary>
    public bool HasText => !string.IsNullOrWhiteSpace(Text);
}

/// <summary>
/// What <see cref="SrtSubtitleImportExportLibrary.ImportSubtitlesToDocument"/> wrote, for an MCP caller that
/// has to report the result without walking the timeline itself: how many cues became layers, the half-open
/// frame window those layers cover, the rate the frames were counted at and the layers in timeline order.
/// </summary>
/// <param name="CueCount">How many cues were imported; one text layer was authored per cue.</param>
/// <param name="StartFrame">First frame any imported cue is visible on, inclusive.</param>
/// <param name="EndFrame">First frame after the last imported cue, exclusive.</param>
/// <param name="FramesPerSecond">The project rate the cue times were converted at.</param>
/// <param name="LayerIds">The authored text layers, in the order their cues start.</param>
public sealed record SubtitleImportResult(
    int CueCount,
    int StartFrame,
    int EndFrame,
    int FramesPerSecond,
    IReadOnlyList<Guid> LayerIds)
{
    /// <summary>How many frames the imported window holds.</summary>
    public int FrameCount => EndFrame - StartFrame;

    /// <summary>How many layers were authored: one editable text layer per cue.</summary>
    public int LayerCount => LayerIds.Count;
}

/// <summary>
/// Reads, writes and typesets subtitles in the two formats every player and NLE exchanges: SubRip
/// <c>.srt</c> and WebVTT <c>.vtt</c>. The library is dependency-free and two-directional — a file becomes a
/// list of <see cref="SubtitleCue"/> values, the cues become ready-to-edit text layers on the project
/// timeline, and the text layers can be written back out as a subtitle file — which is what makes a subtitle
/// track editable in the app and round-trippable with the tools around it.
/// <para>
/// <see cref="ParseSrt"/> and <see cref="ParseVtt"/> are tolerant on purpose, because subtitle files in the
/// wild are and a viewer still plays them: a byte-order mark anywhere, CRLF or LF endings, blank or missing
/// separators between blocks, a missing cue number, hours with one to four digits, a millisecond field
/// written with a comma <em>or</em> a dot, a partly malformed clock, and WebVTT's file metadata, <c>NOTE</c>
/// comments, cue identifiers, cue settings and <c>STYLE</c>/<c>REGION</c> blocks are all accepted or skipped.
/// A block whose clock cannot be read at all, whose end is not after its start, or that carries no words is
/// dropped instead of poisoning the cues around it, so one damaged line costs one line. Inline markup
/// (<c>&lt;i&gt;</c>, <c>&lt;font color="…"&gt;</c>, a stray <c>{\an8}</c> override) is removed and the five
/// XML entities are decoded, because the text layer paints the characters it is handed.
/// </para>
/// <para>
/// <see cref="FormatSrt"/> and <see cref="FormatVtt"/> are the inverse and produce canonical files: cues are
/// numbered from 1 in the order they are given, SubRip writes <c>HH:MM:SS,mmm</c> and WebVTT writes
/// <c>WEBVTT</c>, a sequential cue identifier and <c>HH:MM:SS.mmm</c>, both with CRLF endings, the two-digit
/// hour field SubRip players expect (and WebVTT's longer hour field once it is needed), and a blank line after
/// every block. An empty list writes an empty SubRip document and a header-only WebVTT one, which every player
/// reads as no subtitles at all.
/// </para>
/// <para>
/// <see cref="ImportSubtitlesToDocument"/> is the timeline side: it converts each cue's clock into frames at
/// the project's own rate by rounding exact <see cref="TimeSpan"/> ticks to the nearest frame, authors one
/// editable text layer per cue clipped to exactly <c>[startFrame, endFrame)</c>, centers it over the canvas and
/// hangs it on the requested bottom margin, then publishes the whole batch as a single undoable step that
/// leaves a manifest <see cref="ProjectValidator"/> accepts. The Windows port's open document is
/// <see cref="EditorDocument"/> — the object the live editor and this project's other library tools author
/// into — so that, not a separate ticket-only type, is what an import takes.
/// </para>
/// <para>
/// <see cref="ExportTextLayersToCues"/> walks back the other way: it reads the visible text layers of a saved
/// snapshot, places each on the timeline by its own clip (an untracked layer covers the document), sorts them
/// by their first frame and returns them renumbered so the result can be formatted straight away. Text layers
/// are ordinary editable layers, so a subtitle track survives retyping, restyling and re-timing in the app and
/// still exports.
/// </para>
/// </summary>
public static class SrtSubtitleImportExportLibrary
{
    /// <summary>The face a subtitle line is set in unless the caller says otherwise.</summary>
    public const string DefaultFontName = "Segoe UI";

    /// <summary>The rate cue times are converted at when the document has no timeline yet.</summary>
    public const int DefaultFramesPerSecond = 24;

    /// <summary>How long an untracked text layer is assumed to show when the document has no timeline.</summary>
    public const int DefaultTimelineFrames = 120;

    /// <summary>Distance from the canvas bottom edge to the subtitle's bottom edge, as a fraction of the height.</summary>
    public const double DefaultBottomMarginFraction = .09;

    /// <summary>Largest bottom margin an import accepts; a subtitle inset further than this has no safe area left.</summary>
    public const double MaxBottomMarginFraction = .4;

    /// <summary>The type size a subtitle is set at unless the caller says otherwise, in document pixels.</summary>
    public const double DefaultFontSizePx = 42;

    /// <summary>Smallest type an import will shrink a long line to, in document pixels.</summary>
    public const double MinFontSizePx = 6;

    /// <summary>Largest type an import accepts, in document pixels.</summary>
    public const double MaxFontSizePx = 300;

    /// <summary>
    /// Fraction of the canvas width a subtitle line may occupy. The rest is the horizontal safe area a
    /// broadcast subtitle keeps clear of the frame edge, and it is what a long line is shrunk into.
    /// </summary>
    public const double TextWidthFraction = .92;

    /// <summary>
    /// Most cues one import typesets. A feature-length subtitle file fits comfortably; a longer one is refused
    /// rather than spending minutes rasterizing thousands of layers in a single click.
    /// </summary>
    public const int MaxCues = 2_000;

    /// <summary>Longest one cue's text may be, in UTF-16 units; longer text is skipped instead of refused.</summary>
    public const int MaxTextLength = 2_000;

    /// <summary>The line a WebVTT document begins with.</summary>
    public const string WebVttHeader = "WEBVTT";

    /// <summary>Largest hour field a timestamp may name; beyond this a subtitle is not a subtitle.</summary>
    private const int MaxTimestampHours = 9_999;

    /// <summary>Longest markup tag or ASS override the parser strips; anything longer is kept as text.</summary>
    private const int MaxMarkupLength = 32;

    /// <summary>How many proportional passes a long line gets before it settles on its size.</summary>
    private const int MaxFitAttempts = 8;

    /// <summary>The line ending a formatted subtitle document is written with, the CRLF the formats expect.</summary>
    private const string LineEnding = "\r\n";

    /// <summary>The two millisecond separators seen in real files: SubRip's comma and WebVTT's dot.</summary>
    private static readonly char[] FractionMarks = ['.', ','];

    /// <summary>Subtitle ink: clean white, the way broadcast subtitles are printed over any picture.</summary>
    private static readonly (double Red, double Green, double Blue) SubtitleInk = (1.0, 1.0, 1.0);

    // ---- reading ----

    /// <summary>
    /// Parses SubRip content into cues in file order. This is the tolerant reader: a byte-order mark, CRLF or
    /// LF endings, blocks with no blank line between them, a missing cue number, a comma or a dot before the
    /// milliseconds and multi-line captions are all read, and a block whose clock is unreadable, whose end is
    /// not after its start or that holds no words is skipped rather than throwing away the rest of the file.
    /// Blank or unreadable input is an empty list, which is what an empty subtitle file means.
    /// </summary>
    /// <param name="srtContent">The <c>.srt</c> document text.</param>
    /// <returns>The readable cues, in file order.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="srtContent"/> is null.</exception>
    public static IReadOnlyList<SubtitleCue> ParseSrt(string srtContent)
    {
        ArgumentNullException.ThrowIfNull(srtContent);
        return ParseBlocks(srtContent, webVtt: false);
    }

    /// <summary>
    /// Parses WebVTT content into cues in file order, with the same tolerance as <see cref="ParseSrt"/> plus the
    /// parts only WebVTT has: the <c>WEBVTT</c> header and its metadata lines, <c>NOTE</c> comments, cue
    /// identifiers (a numeric one becomes the cue's <see cref="SubtitleCue.Index"/>), cue settings after the
    /// end timestamp (<c>align:start line:90%</c>) and <c>STYLE</c>/<c>REGION</c> blocks are skipped or read
    /// through, and the millisecond dot is standard while a comma is accepted as well.
    /// </summary>
    /// <param name="vttContent">The <c>.vtt</c> document text.</param>
    /// <returns>The readable cues, in file order.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="vttContent"/> is null.</exception>
    public static IReadOnlyList<SubtitleCue> ParseVtt(string vttContent)
    {
        ArgumentNullException.ThrowIfNull(vttContent);
        return ParseBlocks(vttContent, webVtt: true);
    }

    // ---- writing ----

    /// <summary>
    /// Writes cues as a canonical SubRip document: one block per cue with a number counted from 1, a
    /// <c>HH:MM:SS,mmm --&gt; HH:MM:SS,mmm</c> clock, the cue's own lines and a blank line that closes the
    /// block, all with CRLF endings. Blank cues are skipped, because an empty subtitle is not a subtitle a
    /// player should count; everything else is written exactly in the order it is given. An empty list writes
    /// an empty document, which players read as no subtitles.
    /// </summary>
    /// <param name="cues">The cues to write, in the order the file should list them.</param>
    /// <returns>The <c>.srt</c> document text.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="cues"/> is null.</exception>
    public static string FormatSrt(IReadOnlyList<SubtitleCue> cues)
    {
        ArgumentNullException.ThrowIfNull(cues);

        var builder = new StringBuilder(cues.Count * 96 + 16);
        int number = 0;
        foreach (var cue in cues)
        {
            string text = FormatBlockText(cue);
            if (text.Length == 0) continue;
            number++;
            builder
                .Append(number.ToString(CultureInfo.InvariantCulture)).Append(LineEnding)
                .Append(FormatStamp(cue.Start, ',')).Append(" --> ").Append(FormatStamp(cue.End, ',')).Append(LineEnding)
                .Append(text).Append(LineEnding).Append(LineEnding);
        }
        return builder.ToString();
    }

    /// <summary>
    /// Writes cues as a canonical WebVTT document: the <c>WEBVTT</c> header, then one block per cue with a
    /// sequential cue identifier, a <c>HH:MM:SS.mmm --&gt; HH:MM:SS.mmm</c> clock, the cue's own lines and a
    /// blank line that closes the block. A file this library writes reads back through
    /// <see cref="ParseVtt"/> with the same numbers, times and text. An empty list writes the header alone,
    /// which is a valid WebVTT document with no cues.
    /// </summary>
    /// <param name="cues">The cues to write, in the order the file should list them.</param>
    /// <returns>The <c>.vtt</c> document text.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="cues"/> is null.</exception>
    public static string FormatVtt(IReadOnlyList<SubtitleCue> cues)
    {
        ArgumentNullException.ThrowIfNull(cues);

        var builder = new StringBuilder(cues.Count * 96 + 24);
        builder.Append(WebVttHeader).Append(LineEnding).Append(LineEnding);
        int number = 0;
        foreach (var cue in cues)
        {
            string text = FormatBlockText(cue);
            if (text.Length == 0) continue;
            number++;
            builder
                .Append(number.ToString(CultureInfo.InvariantCulture)).Append(LineEnding)
                .Append(FormatStamp(cue.Start, '.')).Append(" --> ").Append(FormatStamp(cue.End, '.')).Append(LineEnding)
                .Append(text).Append(LineEnding).Append(LineEnding);
        }
        return builder.ToString();
    }

    // ---- importing onto the timeline ----

    /// <summary>
    /// Authors cues onto the document's timeline in one undoable step: one editable text layer per cue, centered
    /// over the canvas and hung on the bottom margin, with a clip closed on exactly the cue's frames at the
    /// project's own rate. Times are converted from exact <see cref="TimeSpan"/> ticks to the nearest frame, so a
    /// cue that starts at 1.000 s is frame 30 at 30 fps and frame 24 at 24 fps, not a second of drift away from
    /// either. A cue whose end rounds onto its own start still gets one frame, so the words appear instead of
    /// being silently dropped.
    /// <para>
    /// The type is set at <paramref name="fontSizePx"/> whenever it fits the horizontal safe area
    /// (<see cref="TextWidthFraction"/> of the canvas); a longer line is shrunk until it does, never below
    /// <see cref="MinFontSizePx"/>, so a subtitle stays inside the frame without the caller measuring it. The
    /// document's rate and existing clip length are kept and the timeline only grows when a cue needs more
    /// frames. Cues are authored in start order and the first one is left selected.
    /// </para>
    /// </summary>
    /// <param name="doc">The live document to author into.</param>
    /// <param name="cues">The cues to typeset, from <see cref="ParseSrt"/>, <see cref="ParseVtt"/> or any other source.</param>
    /// <param name="bottomMarginFrac">Distance from the canvas bottom edge to the subtitle's bottom edge, as a
    /// fraction of the canvas height, 0 through <see cref="MaxBottomMarginFraction"/>. A value outside the range is
    /// clamped into it, and <see langword="NaN"/> or an infinity falls back to
    /// <see cref="DefaultBottomMarginFraction"/>.</param>
    /// <param name="fontSizePx">Type size in document pixels, <see cref="MinFontSizePx"/> through
    /// <see cref="MaxFontSizePx"/>. A value outside the range is clamped into it, and <see langword="NaN"/> or an
    /// infinity falls back to <see cref="DefaultFontSizePx"/>.</param>
    /// <returns>What was written, or <see langword="null"/> when the request was refused and the document was
    /// left untouched — no cues, only blank or over-long text, an empty cue list past
    /// <see cref="MaxCues"/>, or no room for the layers inside the document's layer and pixel budgets.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> or <paramref name="cues"/> is null.</exception>
    public static SubtitleImportResult? ImportSubtitlesToDocument(EditorDocument doc, IReadOnlyList<SubtitleCue> cues,
        double bottomMarginFrac = DefaultBottomMarginFraction, double fontSizePx = DefaultFontSizePx)
    {
        ArgumentNullException.ThrowIfNull(doc);
        ArgumentNullException.ThrowIfNull(cues);

        var timeline = doc.Snapshot.Manifest.Timeline;
        int framesPerSecond = timeline is { FramesPerSecond: >= 1 and <= 120 } ? timeline.FramesPerSecond
            : DefaultFramesPerSecond;
        bool loop = timeline?.Loop ?? true;
        double margin = double.IsFinite(bottomMarginFrac)
            ? Math.Clamp(bottomMarginFrac, 0, MaxBottomMarginFraction)
            : DefaultBottomMarginFraction;
        double preferredFontSize = double.IsFinite(fontSizePx)
            ? Math.Clamp(fontSizePx, MinFontSizePx, MaxFontSizePx)
            : DefaultFontSizePx;

        double canvasWidth = doc.Snapshot.Manifest.Width, canvasHeight = doc.Snapshot.Manifest.Height;
        var plans = PlanCues(cues, framesPerSecond, preferredFontSize, canvasWidth);
        if (plans.Count == 0 || plans.Count > MaxCues) return null;
        if (doc.Snapshot.Manifest.Layers.Count + (long)plans.Count > Limits.MaxLayers) return null;
        if (!FitsBudget(doc, plans)) return null;

        int lastFrame = plans.Max(plan => plan.EndFrame);
        int duration = Math.Min(ProjectTimeline.MaxFrames, Math.Max(timeline?.DurationFrames ?? 0, lastFrame));
        if (duration < 1) return null;

        var layerIds = new List<Guid>(plans.Count);
        bool ok = true;
        var edit = doc.PrepareAutomation(draft =>
        {
            if (!draft.SetAnimationSettings(duration, framesPerSecond, loop))
            {
                ok = false;
                return;
            }

            foreach (var plan in plans)
            {
                var layer = draft.AddTextLayer(Style(plan.Text, plan.FontSize), new PointD(0, 0));
                if (layer is null || !draft.SetAnimationClip(layer.Id, plan.StartFrame, plan.EndFrame))
                {
                    ok = false;
                    return;
                }
                Place(layer, canvasWidth, canvasHeight, margin);
                layerIds.Add(layer.Id);
            }

            // Keep the first line selected, not the last one that was added above it.
            if (layerIds.Count > 0) draft.Snapshot.Manifest.ActiveLayerId = layerIds[0];
        }, "ImportSubtitles");

        if (!ok || !edit.Commit()) return null;
        return new SubtitleImportResult(plans.Count, plans[0].StartFrame, lastFrame, framesPerSecond, layerIds);
    }

    // ---- exporting from the timeline ----

    /// <summary>
    /// Reads a snapshot's visible text layers back as cues, in the order they start. Each layer is placed by its
    /// own clip — <see cref="LayerAnimationTrack.InFrame"/> inclusive and
    /// <see cref="LayerAnimationTrack.OutFrame"/> exclusive — so a subtitle imported by this library exports to
    /// the times it came in at, and a line the user typed on the canvas is placed where the timeline shows it. A
    /// text layer with no clip covers the whole document, and a document with no timeline at all is read at
    /// <see cref="DefaultFramesPerSecond"/> for <see cref="DefaultTimelineFrames"/> frames, which is the same
    /// span an import on an untimed document would author. Hidden layers are left out because they are not on
    /// screen; layers with no words are left out because there is nothing to say.
    /// </summary>
    /// <param name="snapshot">The project to read; its manifest is the only thing consulted.</param>
    /// <returns>The visible text layers as cues, numbered from 1 in start order.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="snapshot"/> is null.</exception>
    public static IReadOnlyList<SubtitleCue> ExportTextLayersToCues(ProjectSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var manifest = snapshot.Manifest;
        var timeline = manifest.Timeline;
        int framesPerSecond = timeline is { FramesPerSecond: >= 1 and <= 120 } ? timeline.FramesPerSecond
            : DefaultFramesPerSecond;
        int documentFrames = timeline is { DurationFrames: >= 1 }
            ? Math.Min(timeline.DurationFrames, ProjectTimeline.MaxFrames)
            : DefaultTimelineFrames;
        if (documentFrames < 1) documentFrames = 1;

        var entries = new List<TextLayerCue>();
        // Effective visibility, so a line inside a folder the user hid is left out as well.
        var visible = DrawOrder.Resolve(manifest.Layers).Visible;
        for (int rank = 0; rank < manifest.Layers.Count; rank++)
        {
            var layer = manifest.Layers[rank];
            if (!visible.Contains(layer.Id) || layer.Text is not { } style) continue;
            string text = string.Join('\n', NormalizeLines(style.Content));
            if (text.Length == 0) continue;

            var track = timeline?.Tracks.FirstOrDefault(candidate => candidate.LayerId == layer.Id);
            int startFrame = Math.Clamp(track?.InFrame ?? 0, 0, ProjectTimeline.MaxFrames);
            int endFrame = Math.Clamp(track?.OutFrame ?? documentFrames, 0, ProjectTimeline.MaxFrames);
            if (endFrame <= startFrame) endFrame = Math.Min(ProjectTimeline.MaxFrames, startFrame + 1);
            if (endFrame <= startFrame) continue;
            entries.Add(new TextLayerCue(startFrame, endFrame, rank, text));
        }
        entries.Sort(CompareTextLayerCues);

        var cues = new List<SubtitleCue>(entries.Count);
        for (int index = 0; index < entries.Count; index++)
        {
            var entry = entries[index];
            cues.Add(new SubtitleCue(index + 1, TimeAt(entry.StartFrame, framesPerSecond),
                TimeAt(entry.EndFrame, framesPerSecond), entry.Text));
        }
        return cues;
    }

    // ---- reading plumbing ----

    /// <summary>The block-scanning parser both formats share; <paramref name="webVtt"/> adds WebVTT's block headers.</summary>
    private static IReadOnlyList<SubtitleCue> ParseBlocks(string content, bool webVtt)
    {
        string document = NormalizeDocument(content);
        if (document.Length == 0) return [];

        string[] lines = document.Split('\n');
        var cues = new List<SubtitleCue>();
        int sequence = 0;
        for (int index = 0; index < lines.Length; index++)
        {
            if (webVtt && IsWebVttBlockHeader(lines[index]))
            {
                index = SkipUntilBlankLine(lines, index);
                continue;
            }
            if (!TrySplitTimingLine(lines[index], out string startText, out string endText)) continue;
            if (!TryParseTimestamp(startText, out var start) || !TryParseTimestamp(endText, out var end)) continue;

            int timingLine = index;
            var textLines = new List<string>(3);
            int cursor = index + 1;
            while (cursor < lines.Length)
            {
                string candidate = lines[cursor];
                // A blank line closes the block, and so does a real clock. A line that merely holds an arrow —
                // "he stopped --> then went" — is caption text and stays where it is.
                if (IsBlank(candidate) || IsTimingLine(candidate)) break;
                // A number glued in front of the next clock belongs to it, which is how a file without blank
                // separators still reads.
                if (TryParseCueNumber(candidate.Trim(), out _) && cursor + 1 < lines.Length
                    && IsTimingLine(lines[cursor + 1])) break;
                string cleaned = CleanLine(candidate);
                if (cleaned.Length > 0) textLines.Add(cleaned);
                cursor++;
            }
            // Step back so the scan lands on whatever closed the block, never past it.
            index = cursor - 1;

            if (textLines.Count == 0 || end <= start) continue;
            string text = string.Join('\n', textLines);
            if (text.Length > MaxTextLength) continue;
            sequence++;
            // The line above a clock is the cue's number in SubRip and its identifier in WebVTT; only the
            // numeric form is a number, while an arbitrary identifier keeps the cue's place in the file.
            string label = timingLine > 0 ? lines[timingLine - 1].Trim() : "";
            int number = TryParseCueNumber(label, out int parsed) ? parsed : sequence;
            cues.Add(new SubtitleCue(number, start, end, text));
        }
        return cues;
    }

    /// <summary>Whether a line is a clock: an arrow with two readable timestamps around it.</summary>
    private static bool IsTimingLine(string line) =>
        TrySplitTimingLine(line, out string startText, out string endText)
        && TryParseTimestamp(startText, out _) && TryParseTimestamp(endText, out _);

    /// <summary>
    /// Splits a timing line into its two timestamp texts. Everything after the second stamp is a WebVTT cue
    /// setting (<c>align:start</c>, <c>line:90%</c>) or stray text, and timestamps themselves never hold a space.
    /// </summary>
    private static bool TrySplitTimingLine(string line, out string startText, out string endText)
    {
        startText = endText = "";
        int arrow = line.IndexOf("-->", StringComparison.Ordinal);
        if (arrow < 0) return false;

        startText = line[..arrow].Trim();
        string rest = line[(arrow + 3)..].Trim();
        int setting = rest.IndexOfAny([' ', '\t']);
        endText = (setting >= 0 ? rest[..setting] : rest).Trim();
        return startText.Length > 0 && endText.Length > 0;
    }

    /// <summary>
    /// Reads one <c>[hh:]mm:ss[.mmm]</c> stamp. Hours may be omitted (WebVTT allows it), may run to four digits
    /// (WebVTT's long form) and may be written as one digit; minutes and seconds are accepted past 60 rather than
    /// refused, because a viewer plays such a file and this reader follows the viewer. The fraction is one to
    /// three digits and is read as milliseconds, so <c>.5</c> is half a second and <c>.05</c> is fifty
    /// milliseconds.
    /// </summary>
    private static bool TryParseTimestamp(string text, out TimeSpan time)
    {
        time = default;
        string stamp = text.Trim();
        if (stamp.Length == 0) return false;

        string[] fields = stamp.Split(':');
        if (fields.Length is < 2 or > 3) return false;

        string tail = fields[^1];
        int fractionMark = tail.IndexOfAny(FractionMarks);
        string secondsText = fractionMark >= 0 ? tail[..fractionMark] : tail;
        string fractionText = fractionMark >= 0 ? tail[(fractionMark + 1)..] : "";
        if (!TryParseDigits(secondsText, 2, out int seconds)) return false;
        if (!TryParseDigits(fields[^2], 2, out int minutes)) return false;

        int hours = 0;
        if (fields.Length == 3 && !TryParseDigits(fields[0], 4, out hours)) return false;
        if (hours > MaxTimestampHours) return false;

        int milliseconds = 0;
        if (fractionText.Length > 0)
        {
            if (fractionText.Length > 3 || !TryParseDigits(fractionText, 3, out int fraction)) return false;
            milliseconds = fractionText.Length switch
            {
                1 => fraction * 100,
                2 => fraction * 10,
                _ => fraction,
            };
        }

        long totalSeconds = hours * 3600L + minutes * 60L + seconds;
        time = TimeSpan.FromTicks(totalSeconds * TimeSpan.TicksPerSecond + milliseconds * TimeSpan.TicksPerMillisecond);
        return true;
    }

    /// <summary>Whether a line is a cue number: digits only, at most nine of them, and positive.</summary>
    private static bool TryParseCueNumber(string line, out int number)
    {
        number = 0;
        if (!TryParseDigits(line, 9, out int value) || value < 1) return false;
        number = value;
        return true;
    }

    /// <summary>Reads a run of ASCII digits of at most <paramref name="maxDigits"/> characters.</summary>
    private static bool TryParseDigits(string text, int maxDigits, out int value)
    {
        value = 0;
        if (text.Length is < 1 || text.Length > maxDigits) return false;
        foreach (char character in text)
            if (!char.IsAsciiDigit(character)) return false;
        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    /// <summary>
    /// WebVTT's non-cue blocks: a <c>NOTE</c> comment (which may itself hold an arrow, so it must be skipped
    /// as a block and not scanned line by line), and the <c>STYLE</c> and <c>REGION</c> definitions. Each runs
    /// to the next blank line.
    /// </summary>
    private static bool IsWebVttBlockHeader(string line)
    {
        string trimmed = line.Trim();
        return IsWebVttBlockKeyword(trimmed, "NOTE") || IsWebVttBlockKeyword(trimmed, "STYLE")
            || IsWebVttBlockKeyword(trimmed, "REGION");
    }

    private static bool IsWebVttBlockKeyword(string line, string keyword) =>
        line.StartsWith(keyword, StringComparison.Ordinal)
        && (line.Length == keyword.Length || char.IsWhiteSpace(line[keyword.Length]));

    /// <summary>The index of the blank line that closes a WebVTT block, or past the end of the file.</summary>
    private static int SkipUntilBlankLine(string[] lines, int start)
    {
        for (int index = start + 1; index < lines.Length; index++)
            if (IsBlank(lines[index])) return index;
        return lines.Length;
    }

    private static bool IsBlank(string line) => line.AsSpan().IsWhiteSpace();

    /// <summary>
    /// Folds a document into lines this parser can scan: a byte-order mark anywhere is dropped (a concatenated
    /// file can carry one mid-document) and CRLF, CR and LF all become the one <c>\n</c> the scan splits on.
    /// </summary>
    private static string NormalizeDocument(string text)
    {
        if (text.Length == 0) return text;
        string normalized = text.Contains('\uFEFF') ? text.Replace("\uFEFF", "", StringComparison.Ordinal) : text;
        return normalized.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
    }

    /// <summary>
    /// One caption line as a viewer shows it: ASS overrides and HTML-style tags removed, the ends trimmed, runs
    /// of whitespace folded to a single space, and the XML entities decoded. An empty result means the line was
    /// markup only.
    /// </summary>
    private static string CleanLine(string value)
    {
        string text = DecodeEntities(RemoveMarkup(RemoveOverrides(value)));
        var builder = new StringBuilder(text.Length);
        bool pendingSpace = false;
        foreach (char character in text)
        {
            if (char.IsWhiteSpace(character))
            {
                if (builder.Length > 0) pendingSpace = true;
                continue;
            }
            if (pendingSpace)
            {
                builder.Append(' ');
                pendingSpace = false;
            }
            builder.Append(character);
        }
        return builder.ToString();
    }

    /// <summary>Removes <c>&lt;i&gt;</c>, <c>&lt;/b&gt;</c>, <c>&lt;font color="…"&gt;</c> and friends, keeping a stray angle bracket.</summary>
    private static string RemoveMarkup(string value)
    {
        if (!value.Contains('<', StringComparison.Ordinal)) return value;
        var builder = new StringBuilder(value.Length);
        int index = 0;
        while (index < value.Length)
        {
            char character = value[index];
            if (character != '<')
            {
                builder.Append(character);
                index++;
                continue;
            }
            int close = value.IndexOf('>', index + 1);
            // A tag is short and never nests; anything else is text that happens to hold an angle bracket.
            if (close < 0 || close - index > MaxMarkupLength)
            {
                builder.Append(character);
                index++;
                continue;
            }
            index = close + 1;
        }
        return builder.ToString();
    }

    /// <summary>Removes an ASS override such as <c>{\an8}</c>, which subtitle tools leave inside SubRip files.</summary>
    private static string RemoveOverrides(string value)
    {
        if (!value.Contains('{', StringComparison.Ordinal)) return value;
        var builder = new StringBuilder(value.Length);
        int index = 0;
        while (index < value.Length)
        {
            char character = value[index];
            if (character != '{')
            {
                builder.Append(character);
                index++;
                continue;
            }
            int close = value.IndexOf('}', index + 1);
            if (close < 0 || close - index > MaxMarkupLength)
            {
                builder.Append(character);
                index++;
                continue;
            }
            index = close + 1;
        }
        return builder.ToString();
    }

    private static string DecodeEntities(string value) => value
        .Replace("&amp;", "&", StringComparison.Ordinal)
        .Replace("&lt;", "<", StringComparison.Ordinal)
        .Replace("&gt;", ">", StringComparison.Ordinal)
        .Replace("&quot;", "\"", StringComparison.Ordinal)
        .Replace("&apos;", "'", StringComparison.Ordinal)
        .Replace("&#39;", "'", StringComparison.Ordinal)
        .Replace("&nbsp;", " ", StringComparison.Ordinal);

    // ---- writing plumbing ----

    /// <summary>
    /// A cue's text with the file's own line breaks: the cue's lines, each with its trailing spaces removed, and
    /// no blank line inside the block (a blank line is what closes a block, so it cannot be part of one).
    /// </summary>
    private static string FormatBlockText(SubtitleCue cue) => string.Join(LineEnding, NormalizeLines(cue.Text));

    /// <summary>
    /// A cue's text as lines: the input folded to <c>\n</c>, a byte-order mark dropped, each line's trailing
    /// spaces removed and empty lines left out. An empty array means there is nothing to write or paint.
    /// </summary>
    private static string[] NormalizeLines(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        string[] lines = NormalizeDocument(text).Split('\n');
        var kept = new List<string>(lines.Length);
        foreach (string line in lines)
        {
            string trimmed = line.TrimEnd();
            if (trimmed.Length > 0) kept.Add(trimmed);
        }
        return [.. kept];
    }

    /// <summary>
    /// A <see cref="TimeSpan"/> as <c>HH:MM:SS&lt;separator&gt;mmm</c>, rounded to the nearest millisecond with
    /// the carry the formats need (a time that rounds to 1000 ms becomes the next second) and with at least two
    /// hour digits, so a long document keeps growing the field instead of wrapping it.
    /// </summary>
    private static string FormatStamp(TimeSpan time, char separator)
    {
        long totalMilliseconds = time.Ticks <= 0
            ? 0
            : (long)Math.Round(time.Ticks / (double)TimeSpan.TicksPerMillisecond, MidpointRounding.AwayFromZero);
        long hours = totalMilliseconds / 3_600_000;
        long minutes = totalMilliseconds / 60_000 % 60;
        long seconds = totalMilliseconds / 1_000 % 60;
        long milliseconds = totalMilliseconds % 1_000;
        return string.Create(CultureInfo.InvariantCulture,
            $"{hours:00}:{minutes:00}:{seconds:00}{separator}{milliseconds:000}");
    }

    // ---- frame arithmetic ----

    /// <summary>
    /// The frame that holds an instant, rounded to the nearest frame from the exact tick count rather than from
    /// a floating-point second value, so the conversion is deterministic at every rate the format allows.
    /// </summary>
    private static int FrameAt(TimeSpan time, int framesPerSecond)
    {
        if (time.Ticks <= 0) return 0;
        double frame = Math.Round(time.Ticks * (double)framesPerSecond / TimeSpan.TicksPerSecond,
            MidpointRounding.AwayFromZero);
        return frame >= ProjectTimeline.MaxFrames ? ProjectTimeline.MaxFrames : (int)frame;
    }

    /// <summary>The instant a frame starts at, rounded to the nearest tick.</summary>
    private static TimeSpan TimeAt(int frame, int framesPerSecond) => TimeSpan.FromTicks(
        (long)Math.Round(frame * (double)TimeSpan.TicksPerSecond / framesPerSecond, MidpointRounding.AwayFromZero));

    // ---- import planning ----

    /// <summary>One cue measured in frames and type size, with its text and the pixels its layer will need.</summary>
    private readonly record struct PlannedCue(int StartFrame, int EndFrame, double FontSize, string Text, long Pixels);

    /// <summary>
    /// Turns cue times into frame windows and cue text into a type size. Unusable cues — no words, over-long
    /// text, an end that is not after its start, an instant past the timeline's ceiling — are dropped here,
    /// before any draft is opened, so a refused or partly authored import cannot happen halfway through.
    /// </summary>
    private static List<PlannedCue> PlanCues(IReadOnlyList<SubtitleCue> cues, int framesPerSecond,
        double preferredFontSize, double canvasWidth)
    {
        double maxTextWidth = Math.Max(16, canvasWidth * TextWidthFraction);
        var plans = new List<PlannedCue>(cues.Count);
        foreach (var cue in cues)
        {
            if (cue is null || !cue.IsTimed) continue;
            string text = string.Join('\n', NormalizeLines(cue.Text));
            if (text.Length == 0 || text.Length > MaxTextLength) continue;

            int startFrame = FrameAt(cue.Start, framesPerSecond);
            if (startFrame >= ProjectTimeline.MaxFrames) continue;
            int endFrame = Math.Min(FrameAt(cue.End, framesPerSecond), ProjectTimeline.MaxFrames);
            if (endFrame <= startFrame) endFrame = startFrame + 1;
            if (endFrame > ProjectTimeline.MaxFrames) continue;

            if (!TryLayout(text, preferredFontSize, maxTextWidth, out double fontSize, out var box)) continue;
            long pixels = (long)Math.Ceiling(box.Width) * (long)Math.Ceiling(box.Height);
            plans.Add(new PlannedCue(startFrame, endFrame, fontSize, text, pixels));
        }
        plans.Sort(static (left, right) => left.StartFrame != right.StartFrame
            ? left.StartFrame.CompareTo(right.StartFrame)
            : left.EndFrame.CompareTo(right.EndFrame));
        return plans;
    }

    /// <summary>
    /// The type size a line is set at: the requested size, shrunk proportionally until the rasterized line fits
    /// the horizontal safe area, but never below <see cref="MinFontSizePx"/>. The measurement is the
    /// rasterizer's own, so the box the plan predicts is the box the layer gets.
    /// </summary>
    private static bool TryLayout(string text, double preferredSize, double maxTextWidth, out double fontSize,
        out SizeD box)
    {
        fontSize = preferredSize;
        if (!TryMeasure(text, fontSize, out box)) return false;
        for (int attempt = 0; attempt < MaxFitAttempts && box.Width > maxTextWidth; attempt++)
        {
            double next = Math.Max(MinFontSizePx, fontSize * maxTextWidth / box.Width);
            if (!(next < fontSize)) break;
            fontSize = next;
            if (!TryMeasure(text, fontSize, out box)) return false;
        }
        return true;
    }

    /// <summary>Measures a cue exactly as the rasterizer will, refusing a box no surface could hold.</summary>
    private static bool TryMeasure(string text, double fontSize, out SizeD box)
    {
        box = default;
        SizeD measured;
        try
        {
            measured = TextRasterizer.TextBoxSize(Style(text, fontSize));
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

    /// <summary>The style a subtitle line rasterizes from: white, centered, on one face and one size.</summary>
    private static LayerTextStyle Style(string content, double fontSize) => new()
    {
        Content = content,
        FontName = DefaultFontName,
        FontSize = fontSize,
        Tracking = 0,
        Alignment = TextAlignment.Center,
        Red = SubtitleInk.Red,
        Green = SubtitleInk.Green,
        Blue = SubtitleInk.Blue,
    };

    /// <summary>
    /// Places a line where a subtitle sits: centered horizontally and hung off the bottom margin, and never
    /// pushed past the top or left edge by a line taller or wider than the canvas has room for.
    /// </summary>
    private static void Place(ProjectLayerRecord layer, double canvasWidth, double canvasHeight, double marginFrac)
    {
        double width = layer.Transform.Size.Width, height = layer.Transform.Size.Height;
        double x = Math.Max(0, (canvasWidth - width) / 2);
        double y = canvasHeight - canvasHeight * marginFrac - height;
        layer.Transform.Origin = new PointD(x, Math.Max(0, y));
    }

    /// <summary>
    /// True when the layers a call is about to rasterize still fit the document pixel budget, counted the way
    /// the automation draft counts it, so a refusal happens before a fork is thrown away.
    /// </summary>
    private static bool FitsBudget(EditorDocument doc, List<PlannedCue> plans)
    {
        long used = 0;
        foreach (var image in doc.Snapshot.Images.Values) used += image.PixelCount;
        foreach (var mask in doc.Snapshot.Masks.Values) used += (long)mask.Width * mask.Height;
        long requested = 0;
        foreach (var plan in plans) requested += plan.Pixels;
        return used + requested <= Limits.DocumentPixelBudget;
    }

    // ---- export plumbing ----

    /// <summary>One text layer reduced to what a cue needs: its frame window, its place in the layer list and its words.</summary>
    private readonly record struct TextLayerCue(int StartFrame, int EndFrame, int Rank, string Text);

    /// <summary>Start order first, then the shorter cue, then the layer's own place in the manifest, so ties are stable.</summary>
    private static int CompareTextLayerCues(TextLayerCue left, TextLayerCue right)
    {
        int order = left.StartFrame.CompareTo(right.StartFrame);
        if (order != 0) return order;
        order = left.EndFrame.CompareTo(right.EndFrame);
        return order != 0 ? order : left.Rank.CompareTo(right.Rank);
    }
}
