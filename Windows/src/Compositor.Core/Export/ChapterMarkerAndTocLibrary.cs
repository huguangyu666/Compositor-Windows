using System.Globalization;
using System.Text;

namespace Compositor.Core;

/// <summary>
/// One chapter of a finished video — a camera or section change the viewer can jump to — as a table of
/// contents states it: where the section starts, where it stops and the words that name it.
/// <para>
/// <see cref="StartFrame"/> is inclusive and <see cref="EndFrame"/> is exclusive, the half-open convention
/// <see cref="LayerAnimationTrack.InFrame"/> and <see cref="LayerAnimationTrack.OutFrame"/> already use, so
/// consecutive chapters abut exactly instead of overlapping by one frame. A chapter list is a table of
/// contents, not a parameter: chapters are ordered by <see cref="StartFrame"/>, they never overlap, and the
/// list a detection hands back covers the timeline from frame zero to its last frame.
/// </para>
/// </summary>
/// <param name="StartFrame">First frame of the chapter, zero-based and inclusive.</param>
/// <param name="EndFrame">First frame after the chapter, exclusive.</param>
/// <param name="Title">The words the chapter is listed under, on one line.</param>
public sealed record ChapterMarker(int StartFrame, int EndFrame, string Title)
{
    /// <summary>Frames the chapter lasts: <see cref="EndFrame"/> minus <see cref="StartFrame"/>.</summary>
    public int DurationFrames => EndFrame - StartFrame;

    /// <summary>Whether the chapter names a non-empty span of frames, which is what makes it seekable.</summary>
    public bool IsTimed => EndFrame > StartFrame;
}

/// <summary>
/// Derives a video's table of contents from a <c>.comp</c> timeline and writes it the two ways the
/// platforms and the encoder read it: the <c>00:00 Title</c> list a YouTube or Bilibili description
/// carries, and the <c>;FFMETADATA1</c> chapter file an FFmpeg <c>map_metadata</c> pass embeds in the
/// container. Two-directional, like the subtitle library beside it: a timeline becomes chapters, chapters
/// become a description, and a pasted description becomes chapters again.
/// <para>
/// <see cref="DetectChaptersFromSnapshot"/> reads the timeline rather than a stored list. Every boundary a
/// top-level visible picture layer cuts in on is a candidate chapter start, frame zero always opens the
/// first chapter — both platforms only honor a list whose first timestamp is <c>00:00</c> — and candidates
/// closer together than <c>minChapterFrames</c> fold into the chapter that already started, which is how a
/// stack of title, logo and lower-third layers starting within a few frames of each other reads as one
/// section instead of three. A trailing chapter shorter than that minimum is folded back into the one
/// before it for the same reason. A chapter is named after the layer that starts it — its own name, or the
/// media asset behind it — and falls back to <c>Chapter N</c> when nothing names it. Hidden layers, layers
/// inside a group and adjustment layers never start a chapter, because they do not change what the viewer
/// is looking at.
/// </para>
/// <para>
/// <see cref="FormatYouTubeChapters"/> writes one <c>MM:SS Title</c> line per chapter, switching to
/// <c>HH:MM:SS Title</c> once a chapter starts an hour or more into the video, which is what both
/// platforms accept. A chapter's timestamp is its start rounded to the nearest second: the printed clock
/// names the second the cut lands in, and the round trip through
/// <see cref="ParseYouTubeChapters"/> returns the chapter within half a second of where it was. Line
/// endings are CRLF, the convention every other text document this project exports uses, and titles are
/// kept on one line because a timestamp list is broken by a wrapped title.
/// </para>
/// <para>
/// <see cref="FormatFfmpegMetadata"/> writes the <c>;FFMETADATA1</c> header, an optional global
/// <c>title</c>, then one <c>[CHAPTER]</c> block per chapter with <c>TIMEBASE=1/1000</c> and integer
/// millisecond <c>START</c>/<c>END</c> values, the shape <c>ffmpeg -i in.mp4 -i chapters.txt -map_metadata 1</c>
/// reads back. Metadata values are escaped the way FFmpeg's own reader expects, so a title holding
/// <c>=</c>, <c>;</c>, <c>#</c> or a backslash survives the round trip through the muxer.
/// </para>
/// <para>
/// <see cref="ParseYouTubeChapters"/> is the tolerant reader for a description a person pastes back in:
/// bullets, a <c>0:00</c> or <c>00:00:00</c> clock, an optional fractional second and a title separated by
/// a dash, a colon or a pipe are all accepted, and lines that carry no readable clock — a heading, a
/// sentence, a link — are skipped instead of refusing the paste. The last chapter ends at
/// <c>totalFrames</c>, because the format itself carries no end times.
/// </para>
/// </summary>
public static class ChapterMarkerAndTocLibrary
{
    /// <summary>
    /// Frames two chapter starts have to be apart before the second one opens a chapter of its own; below
    /// this the second layer is read as part of the section already running.
    /// </summary>
    public const int DefaultMinChapterFrames = 30;

    /// <summary>Chapters YouTube requires before it shows a chapter list at all.</summary>
    public const int YouTubeMinimumChapters = 3;

    /// <summary>Seconds each YouTube chapter has to last before the platform shows a chapter list.</summary>
    public const int YouTubeMinimumChapterSeconds = 10;

    /// <summary>The slowest frame rate a chapter clock can be counted at.</summary>
    public const int MinFramesPerSecond = 1;

    /// <summary>The fastest frame rate a chapter clock can be counted at, the project format's own ceiling.</summary>
    public const int MaxFramesPerSecond = 120;

    /// <summary>Longest title written for a chapter; a longer one is cut, not refused.</summary>
    public const int MaxTitleLength = 200;

    /// <summary>The first line of the metadata document FFmpeg's chapter reader requires.</summary>
    public const string FfmpegMetadataHeader = ";FFMETADATA1";

    /// <summary>The time base the metadata blocks count in: milliseconds.</summary>
    public const string FfmpegTimebase = "1/1000";

    /// <summary>The line ending a table of contents and a metadata document are written with.</summary>
    private const string LineEnding = "\r\n";

    /// <summary>Largest hour field a pasted <c>HH:MM:SS</c> clock may carry before it is read as a link or a date.</summary>
    private const int MaxHours = 999;

    /// <summary>
    /// Lists the chapters of a timeline in record order, from a saved snapshot, without needing the editor:
    /// chapter boundaries are derived from the top-level visible picture layers, and the result is
    /// non-overlapping, sorted by start frame and covering frame zero through the timeline's last frame.
    /// </summary>
    /// <param name="snapshot">The project to read; only its manifest is consulted.</param>
    /// <param name="minChapterFrames">Starts closer together than this fold into the chapter already
    /// running, and a trailing chapter shorter than this folds back into the one before it. Zero keeps
    /// every boundary. Defaults to <see cref="DefaultMinChapterFrames"/>.</param>
    /// <returns>The chapters in order, or an empty list when the project has no timeline, no frames or no
    /// top-level visible picture layer to cut on.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="snapshot"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="minChapterFrames"/> is negative.</exception>
    /// <exception cref="InvalidOperationException">The timeline exists but its frame rate is outside the
    /// format's 1–120 range, so no chapter clock could be written for it.</exception>
    public static IReadOnlyList<ChapterMarker> DetectChaptersFromSnapshot(
        ProjectSnapshot snapshot, int minChapterFrames = DefaultMinChapterFrames)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (minChapterFrames < 0)
            throw new ArgumentOutOfRangeException(nameof(minChapterFrames), minChapterFrames,
                "A minimum chapter length cannot be negative; pass 0 to keep every boundary.");

        var timeline = snapshot.Manifest.Timeline;
        if (timeline is null || timeline.DurationFrames < 1 || timeline.Tracks is not { Count: > 0 }) return [];

        int framesPerSecond = timeline.FramesPerSecond;
        if (framesPerSecond is < MinFramesPerSecond or > MaxFramesPerSecond)
            throw new InvalidOperationException(
                $"The timeline is {timeline.DurationFrames} frames at {framesPerSecond} fps; a chapter clock needs "
                + $"{MinFramesPerSecond}–{MaxFramesPerSecond} frames per second.");

        int duration = timeline.DurationFrames;
        var layers = new Dictionary<Guid, RankedLayer>();
        for (int index = 0; index < snapshot.Manifest.Layers.Count; index++)
        {
            var layer = snapshot.Manifest.Layers[index];
            layers.TryAdd(layer.Id, new RankedLayer(layer, index));
        }

        var assets = new Dictionary<Guid, ProjectMediaAsset>();
        if (snapshot.Manifest.Media is { } media)
            foreach (var asset in media) assets.TryAdd(asset.Id, asset);

        var sections = new List<ChapterSection>();
        for (int index = 0; index < timeline.Tracks.Count; index++)
        {
            if (timeline.Tracks[index] is not { } track) continue;
            if (!layers.TryGetValue(track.LayerId, out var ranked)) continue;

            var layer = ranked.Layer;
            // A chapter names a section of the finished picture, so a layer that is hidden, lives inside a
            // group that draws it, or only grades what is below it never opens one.
            if (!layer.IsVisible || layer.ParentId is not null || layer.Adjustment is not null) continue;
            if (!HasPicture(track, assets)) continue;

            int inFrame = Math.Clamp(track.InFrame, 0, duration);
            int outFrame = Math.Clamp(track.OutFrame, 0, duration);
            if (outFrame <= inFrame) continue;

            string? assetName = track.Media is { } clip && assets.TryGetValue(clip.AssetId, out var found)
                ? found.Name
                : null;
            string name = string.IsNullOrWhiteSpace(layer.Name) ? assetName ?? string.Empty : layer.Name;
            sections.Add(new ChapterSection(inFrame, outFrame, ranked.Rank, index, name));
        }
        if (sections.Count == 0) return [];

        var boundaries = new SortedSet<int> { 0 };
        foreach (var section in sections)
            if (section.InFrame > 0) boundaries.Add(section.InFrame);

        var starts = new List<int>(boundaries.Count);
        foreach (int boundary in boundaries)
        {
            if (starts.Count == 0 || boundary - starts[^1] >= minChapterFrames) starts.Add(boundary);
        }

        // A section that opens a handful of frames before the timeline ends is the tail of the chapter
        // already running, not a table-of-contents entry of its own.
        while (starts.Count > 1 && (long)duration - starts[^1] < minChapterFrames) starts.RemoveAt(starts.Count - 1);

        var chapters = new List<ChapterMarker>(starts.Count);
        for (int index = 0; index < starts.Count; index++)
        {
            int start = starts[index];
            int end = index + 1 < starts.Count ? starts[index + 1] : duration;
            chapters.Add(new ChapterMarker(start, end, ChapterTitle(SectionAt(sections, start)?.Title, index + 1)));
        }
        return chapters;
    }

    /// <summary>
    /// Writes one chapter's start as the clock a table of contents prints: <c>MM:SS</c>, or <c>HH:MM:SS</c>
    /// once the start is an hour or more into the video, rounded to the nearest second.
    /// </summary>
    /// <param name="frame">Frame number counted from the head of the timeline.</param>
    /// <param name="fps">Frames per second the number is counted at, 1 through 120; fractional rates such
    /// as 23.976 are accepted.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="fps"/> is not a finite rate in 1–120,
    /// or <paramref name="frame"/> is negative.</exception>
    public static string FormatTimestamp(int frame, double fps)
    {
        ValidateFramesPerSecond(fps, nameof(fps));
        if (frame < 0)
            throw new ArgumentOutOfRangeException(nameof(frame), frame, "A chapter cannot start before frame zero.");

        long totalSeconds = SecondsFromFrame(frame, fps);
        long hours = totalSeconds / 3600;
        long minutes = totalSeconds / 60 % 60;
        long seconds = totalSeconds % 60;
        return hours > 0
            ? TwoDigits(hours) + ":" + TwoDigits(minutes) + ":" + TwoDigits(seconds)
            : TwoDigits(minutes) + ":" + TwoDigits(seconds);
    }

    /// <summary>
    /// Formats chapters as the timestamp list a YouTube or Bilibili description carries: one
    /// <c>MM:SS Title</c> line per chapter, <c>HH:MM:SS Title</c> once a chapter starts an hour or more in,
    /// CRLF endings and a final line ending of its own.
    /// <para>
    /// The first line is not forced to <c>00:00</c>: both platforms only show a list that opens at
    /// <c>00:00</c>, so a list that does not is still written — a caller that wants the list published has
    /// to move its first chapter to frame zero. Neither platform accepts a chapter with no words, so a blank
    /// title is written as <c>Chapter N</c>.
    /// </para>
    /// </summary>
    /// <param name="chapters">The chapters to write, already in order. They must not overlap.</param>
    /// <param name="fps">Frames per second the chapter numbers are counted at.</param>
    /// <returns>The timestamp list, empty when <paramref name="chapters"/> is empty.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="chapters"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="fps"/> is outside 1–120.</exception>
    /// <exception cref="ArgumentException">A chapter is missing, starts before frame zero, ends at or
    /// before it starts, or overlaps the chapter before it.</exception>
    public static string FormatYouTubeChapters(IReadOnlyList<ChapterMarker> chapters, double fps)
    {
        ArgumentNullException.ThrowIfNull(chapters);
        ValidateFramesPerSecond(fps, nameof(fps));
        ValidateChapters(chapters);

        var builder = new StringBuilder(chapters.Count * 48);
        for (int index = 0; index < chapters.Count; index++)
        {
            var chapter = chapters[index];
            builder.Append(FormatTimestamp(chapter.StartFrame, fps)).Append(' ')
                .Append(ChapterTitle(chapter.Title, index + 1)).Append(LineEnding);
        }
        return builder.ToString();
    }

    /// <summary>
    /// Formats chapters as an FFmpeg chapter metadata document: the <c>;FFMETADATA1</c> header, the
    /// project title as global metadata when one is given, then one <c>[CHAPTER]</c> block per chapter with
    /// <c>TIMEBASE=1/1000</c> and integer millisecond <c>START</c>/<c>END</c> values. The document is what
    /// <c>ffmpeg -i in.mp4 -i chapters.txt -map_metadata 1 -codec copy out.mp4</c> embeds.
    /// </summary>
    /// <param name="chapters">The chapters to write, already in order. They must not overlap.</param>
    /// <param name="fps">Frames per second the chapter numbers are counted at.</param>
    /// <param name="projectTitle">The video's own title, written as global metadata before the first
    /// chapter; blank or null omits the line.</param>
    /// <returns>The metadata document, holding the header alone when <paramref name="chapters"/> is empty.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="chapters"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="fps"/> is outside 1–120.</exception>
    /// <exception cref="ArgumentException">A chapter is missing, starts before frame zero, ends at or
    /// before it starts, or overlaps the chapter before it.</exception>
    public static string FormatFfmpegMetadata(
        IReadOnlyList<ChapterMarker> chapters, double fps, string? projectTitle = null)
    {
        ArgumentNullException.ThrowIfNull(chapters);
        ValidateFramesPerSecond(fps, nameof(fps));
        ValidateChapters(chapters);

        var builder = new StringBuilder(chapters.Count * 96 + 64);
        builder.Append(FfmpegMetadataHeader).Append(LineEnding);
        if (SanitizeTitle(projectTitle) is { Length: > 0 } globalTitle)
            builder.Append("title=").Append(EscapeFfmpegValue(globalTitle)).Append(LineEnding);

        for (int index = 0; index < chapters.Count; index++)
        {
            var chapter = chapters[index];
            builder.Append(LineEnding)
                .Append("[CHAPTER]").Append(LineEnding)
                .Append("TIMEBASE=").Append(FfmpegTimebase).Append(LineEnding)
                .Append("START=").Append(MillisecondsFromFrame(chapter.StartFrame, fps)).Append(LineEnding)
                .Append("END=").Append(MillisecondsFromFrame(chapter.EndFrame, fps)).Append(LineEnding)
                .Append("title=").Append(EscapeFfmpegValue(ChapterTitle(chapter.Title, index + 1))).Append(LineEnding);
        }
        return builder.ToString();
    }

    /// <summary>
    /// Reads a pasted table of contents back into chapters, the inverse of
    /// <see cref="FormatYouTubeChapters"/> and the way a description written by hand becomes a chapter
    /// file: <c>00:00 Opening</c>, <c>1:05 Second part</c> and <c>01:02:03 Long one</c> all read, with an
    /// optional fractional second, a leading bullet and a dash, colon or pipe between the clock and its
    /// title.
    /// <para>
    /// Parsing is tolerant, because a pasted description is: a line that carries no readable clock — a
    /// heading, a sentence, a link, a clock whose minute or second field runs past 59 — is skipped instead of
    /// refusing the paste, and a clock at or past <paramref name="totalFrames"/> cannot name a chapter and is
    /// dropped for the same reason. The parsed chapters are sorted by start frame, a repeated clock keeps its
    /// first title, each chapter ends where the next begins, and the last one ends at
    /// <paramref name="totalFrames"/> because the format itself states no end times.
    /// </para>
    /// </summary>
    /// <param name="text">The pasted description.</param>
    /// <param name="fps">Frames per second the clocks are converted at.</param>
    /// <param name="totalFrames">Length of the video the chapters belong to; the last chapter ends here.</param>
    /// <returns>The chapters in order, empty when the text carries no readable clock.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="fps"/> is outside 1–120, or
    /// <paramref name="totalFrames"/> is below 1.</exception>
    public static IReadOnlyList<ChapterMarker> ParseYouTubeChapters(string text, double fps, int totalFrames)
    {
        ArgumentNullException.ThrowIfNull(text);
        ValidateFramesPerSecond(fps, nameof(fps));
        if (totalFrames < 1)
            throw new ArgumentOutOfRangeException(nameof(totalFrames), totalFrames,
                "Chapters need a video of at least one frame to sit in.");

        if (text.Length > 0 && text[0] == '\uFEFF') text = text[1..];

        var found = new List<(int Frame, string? Title)>();
        var seen = new HashSet<int>();
        foreach (string raw in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0) continue;
            if (!TryReadChapterLine(line, fps, totalFrames, out int frame, out string? title)) continue;
            if (!seen.Add(frame)) continue;
            found.Add((frame, title));
        }
        if (found.Count == 0) return [];

        found.Sort(static (left, right) => left.Frame.CompareTo(right.Frame));

        var chapters = new List<ChapterMarker>(found.Count);
        for (int index = 0; index < found.Count; index++)
        {
            int start = found[index].Frame;
            int end = index + 1 < found.Count ? found[index + 1].Frame : totalFrames;
            chapters.Add(new ChapterMarker(start, end, ChapterTitle(found[index].Title, index + 1)));
        }
        return chapters;
    }

    /// <summary>A top-level picture layer with the manifest position that breaks a tie between two of them.</summary>
    private sealed record ChapterSection(int InFrame, int OutFrame, int LayerIndex, int TrackIndex, string Title);

    /// <summary>A layer record and its position in the manifest, which is the front-to-back order.</summary>
    private sealed record RankedLayer(ProjectLayerRecord Layer, int Rank);

    private static void ValidateFramesPerSecond(double fps, string parameterName)
    {
        if (!double.IsFinite(fps) || fps is < MinFramesPerSecond or > MaxFramesPerSecond)
            throw new ArgumentOutOfRangeException(parameterName, fps,
                $"A chapter clock needs {MinFramesPerSecond}–{MaxFramesPerSecond} frames per second; {fps} was requested.");
    }

    /// <summary>
    /// Refuses a list that is not a table of contents: a missing chapter, a start before frame zero, an end
    /// at or before the start, a start that does not advance, or a chapter that runs into the next one.
    /// </summary>
    private static void ValidateChapters(IReadOnlyList<ChapterMarker> chapters)
    {
        int previousStart = -1, previousEnd = -1;
        for (int index = 0; index < chapters.Count; index++)
        {
            if (chapters[index] is not { } chapter)
                throw new ArgumentException($"Chapter {index + 1} is missing; a table of contents cannot hold a null entry.",
                    nameof(chapters));
            if (chapter.StartFrame < 0)
                throw new ArgumentException(
                    $"Chapter {index + 1} starts at frame {chapter.StartFrame}; a chapter cannot start before frame zero.",
                    nameof(chapters));
            if (chapter.EndFrame <= chapter.StartFrame)
                throw new ArgumentException(
                    $"Chapter {index + 1} runs from frame {chapter.StartFrame} to {chapter.EndFrame}; a chapter has to end "
                    + "after it starts.", nameof(chapters));
            if (index > 0 && chapter.StartFrame <= previousStart)
                throw new ArgumentException(
                    $"Chapter {index + 1} starts at frame {chapter.StartFrame}, not after chapter {index} at frame "
                    + $"{previousStart}; a table of contents lists its chapters in order.", nameof(chapters));
            if (index > 0 && chapter.StartFrame < previousEnd)
                throw new ArgumentException(
                    $"Chapter {index + 1} starts at frame {chapter.StartFrame} inside chapter {index}, which runs to frame "
                    + $"{previousEnd}; chapters cannot overlap.", nameof(chapters));
            previousStart = chapter.StartFrame;
            previousEnd = chapter.EndFrame;
        }
    }

    /// <summary>
    /// The section a chapter is named after: the one that started last, then the topmost layer, then the
    /// later track. A tie at every key keeps the later track.
    /// </summary>
    private static ChapterSection? SectionAt(List<ChapterSection> sections, int frame)
    {
        ChapterSection? best = null;
        foreach (var section in sections)
        {
            if (section.InFrame > frame || section.OutFrame <= frame) continue;
            if (best is null || CompareSections(section, best) > 0) best = section;
        }
        return best;
    }

    /// <summary>Positive when <paramref name="candidate"/> names the section better than <paramref name="best"/>.</summary>
    private static int CompareSections(ChapterSection candidate, ChapterSection best)
    {
        int started = candidate.InFrame.CompareTo(best.InFrame);
        if (started != 0) return started;
        // Layers draw bottom to top in manifest order, so the later one is the one on top.
        int topmost = candidate.LayerIndex.CompareTo(best.LayerIndex);
        if (topmost != 0) return topmost;
        return candidate.TrackIndex.CompareTo(best.TrackIndex);
    }

    /// <summary>
    /// One track's contribution to the picture: a clip of a media asset with picture in it, or a still,
    /// shape, text or group layer. An audio-only clip never contributes.
    /// </summary>
    private static bool HasPicture(LayerAnimationTrack track, IReadOnlyDictionary<Guid, ProjectMediaAsset> assets)
    {
        if (track.Media is not { } media) return true;
        if (media.AudioOnly) return false;
        return !assets.TryGetValue(media.AssetId, out var asset) || asset.HasVideo;
    }

    /// <summary>Reads one pasted line, returning false for a line that carries no clock a chapter can start at.</summary>
    private static bool TryReadChapterLine(string line, double fps, int totalFrames, out int frame, out string? title)
    {
        frame = 0;
        title = null;

        int cursor = 0;
        while (cursor < line.Length && (char.IsWhiteSpace(line[cursor]) || line[cursor] is '\u200B' or '\uFEFF'
            || line[cursor] is '*' or '•' or '·' or '▪' or '●' or '○' or '◦' or '>' or '-' or '–' or '—'))
        {
            cursor++;
        }

        if (!TryReadNumber(line, ref cursor, 3, out int first)) return false;
        if (cursor >= line.Length || line[cursor] != ':') return false;
        cursor++;
        if (!TryReadNumber(line, ref cursor, 2, out int second)) return false;

        int hours = 0, minutes = first, seconds = second;
        if (cursor < line.Length && line[cursor] == ':')
        {
            int separator = cursor;
            cursor++;
            if (TryReadNumber(line, ref cursor, 2, out int third))
            {
                hours = first;
                minutes = second;
                seconds = third;
            }
            else
            {
                // No third field: the colon separates the clock from its title, as in "00:10: Intro".
                cursor = separator;
            }
        }
        // A third digit where the seconds or the fraction should have stopped means this is not a clock.
        if (cursor < line.Length && char.IsDigit(line[cursor])) return false;
        if (hours > MaxHours || minutes > 59 || seconds > 59) return false;

        double fraction = 0;
        if (cursor < line.Length && line[cursor] is '.' or ',')
        {
            cursor++;
            int digitsStart = cursor;
            if (!TryReadNumber(line, ref cursor, 3, out int fractionValue)) return false;
            int digits = cursor - digitsStart;
            fraction = fractionValue / (digits == 1 ? 10d : digits == 2 ? 100d : 1000d);
            if (cursor < line.Length && char.IsDigit(line[cursor])) return false;
        }

        double totalSeconds = (hours * 3600d) + (minutes * 60d) + seconds + fraction;
        double frames = Math.Round(totalSeconds * fps, MidpointRounding.AwayFromZero);
        if (frames < 0 || frames >= totalFrames) return false;
        frame = (int)frames;

        int titleStart = cursor;
        while (titleStart < line.Length && (char.IsWhiteSpace(line[titleStart])
            || line[titleStart] is '-' or '–' or '—' or ':' or '|' or '•' or '·' or '▪' or '●' or '○' or '◦'))
        {
            titleStart++;
        }
        if (titleStart < line.Length) title = line[titleStart..];
        return true;
    }

    /// <summary>Reads one to <paramref name="maxDigits"/> ASCII digits, advancing the cursor past them.</summary>
    private static bool TryReadNumber(string line, ref int cursor, int maxDigits, out int value)
    {
        value = 0;
        int start = cursor;
        while (cursor < line.Length && cursor - start < maxDigits && line[cursor] is >= '0' and <= '9')
        {
            value = (value * 10) + (line[cursor] - '0');
            cursor++;
        }
        return cursor > start;
    }

    /// <summary>
    /// The title a chapter is written under: whatever words the caller gave, folded onto one line;
    /// <c>Chapter N</c> when there are none, because neither platform lists a chapter without words.
    /// </summary>
    private static string ChapterTitle(string? title, int number) =>
        SanitizeTitle(title) is { Length: > 0 } text
            ? text
            : "Chapter " + number.ToString(CultureInfo.InvariantCulture);

    /// <summary>Folds a title onto one line, strips control and zero-width characters and cuts it to <see cref="MaxTitleLength"/>.</summary>
    private static string SanitizeTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return string.Empty;

        var builder = new StringBuilder(title.Length);
        bool pendingSpace = false;
        foreach (char character in title)
        {
            if (char.IsWhiteSpace(character) || char.IsControl(character) || character is '\u200B' or '\uFEFF')
            {
                pendingSpace = builder.Length > 0;
                continue;
            }
            if (pendingSpace)
            {
                builder.Append(' ');
                pendingSpace = false;
            }
            builder.Append(character);
        }

        if (builder.Length <= MaxTitleLength) return builder.ToString();
        int length = MaxTitleLength;
        // Never cut a surrogate pair in half: the title would stop being text a player can print.
        if (char.IsHighSurrogate(builder[length - 1]) && length < builder.Length) length--;
        return builder.ToString(0, length).TrimEnd();
    }

    /// <summary>
    /// Escapes a metadata value the way FFmpeg's own reader unescapes it: a backslash, the key/value
    /// separator, a comment marker and a section marker all carry a backslash of their own.
    /// </summary>
    private static string EscapeFfmpegValue(string value)
    {
        var builder = new StringBuilder(value.Length + 8);
        foreach (char character in value)
        {
            switch (character)
            {
                case '\\': builder.Append("\\\\"); break;
                case '=': builder.Append("\\="); break;
                case ';': builder.Append("\\;"); break;
                case '#': builder.Append("\\#"); break;
                default: builder.Append(character); break;
            }
        }
        return builder.ToString();
    }

    /// <summary>Whole seconds from frame zero to <paramref name="frame"/>, rounded to the nearest second.</summary>
    private static long SecondsFromFrame(int frame, double fps) =>
        (long)Math.Round(frame / fps, MidpointRounding.AwayFromZero);

    /// <summary>Milliseconds from zero to <paramref name="frame"/>, rounded to the nearest millisecond.</summary>
    private static long MillisecondsFromFrame(int frame, double fps) =>
        (long)Math.Round(frame * 1000d / fps, MidpointRounding.AwayFromZero);

    private static string TwoDigits(long value) => value.ToString("00", CultureInfo.InvariantCulture);
}
