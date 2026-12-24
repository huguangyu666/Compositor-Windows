using System.Text;
using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_chapter_markers</c> tool: the four directions of <see cref="ChapterMarkerAndTocLibrary"/>
/// behind one MCP surface, so an agent can read a timeline's chapter cuts, paste the timestamp list into a
/// YouTube or Bilibili description, embed a real chapter track in the exported file, and read a description
/// back in.
/// <para>
/// <c>detect</c> derives the chapters from a saved package — a <c>.comp</c> folder named by
/// <c>projectPath</c> — without needing the editor: every boundary a top-level visible picture layer cuts in
/// on opens a candidate chapter, frame zero opens the first one, and starts closer together than
/// <c>minChapterFrames</c> fold into the chapter already running, so a title, a logo and a lower third
/// starting within a few frames of each other read as one section. The reply carries the chapters, the
/// timestamp list and the FFmpeg metadata document, so one call can answer both questions.
/// <c>format_youtube</c> and <c>format_ffmpeg</c> format a <c>chapters</c> array the caller already has, or
/// detect it when the array is omitted and <c>projectPath</c> is given, and optionally write the document to
/// <c>outputPath</c>. <c>parse_youtube</c> is the inverse: a pasted description becomes chapters again, with
/// each one ending where the next begins and the last one ending at <c>totalFrames</c>.
/// </para>
/// <para>
/// Like <c>editor_export_edl</c> and <c>editor_export_contact_sheet</c> this runs inside this server and
/// never needs a running editor: it reads the package itself and writes only the file it was asked for. It
/// is the same local-library shape <c>EditorTools.SrtSubtitle.cs</c> uses, not a live-editor command.
/// </para>
/// <para>
/// This file declares the <c>partial class EditorTools</c> the export surfaces are grouped under.
/// Registering it takes the same two edits in <c>Program.cs</c> the other library tools need:
/// <code>
/// // in ToolsList:
/// foreach (var tool in EditorTools.ChapterMarkerTools()) ((JsonArray)result["tools"]!).Add(tool);
///
/// // in CallToolAsync, ahead of the editor_ fallback — that fallback expects a live editor pipe and would
/// // otherwise report an unknown live tool:
/// if (EditorTools.IsChapterMarkerTool(name)) return await EditorTools.CallChapterMarkersAsync(arguments);
/// </code>
/// </para>
/// </summary>
public static partial class EditorTools
{
    /// <summary>The MCP tool name a client calls.</summary>
    public const string ChapterMarkersToolName = "editor_chapter_markers";

    /// <summary>The four operations this tool answers for, in the order the schema lists them.</summary>
    private static readonly string[] ChapterMarkerOperations = ["detect", "format_youtube", "format_ffmpeg", "parse_youtube"];

    /// <summary>The extensions a timestamp list may be written with.</summary>
    private static readonly string[] ChapterTextExtensions = [".txt", ".md"];

    /// <summary>The extensions a chapter metadata document may be written with.</summary>
    private static readonly string[] ChapterMetadataExtensions = [".txt", ".ffmetadata", ".metadata"];

    /// <summary>
    /// Every tool this file contributes, in the shape <c>ToolsList</c> appends. It is separate from
    /// <see cref="CallChapterMarkersAsync"/> so a server that keeps its catalog elsewhere can list the tool
    /// without duplicating the description.
    /// </summary>
    public static IEnumerable<JsonObject> ChapterMarkerTools()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };
        yield return new JsonObject
        {
            ["name"] = ChapterMarkersToolName,
            ["description"] = "Read, format and parse a video's chapter markers in one call, with no running editor. operation=detect "
                + "derives the chapters from a saved .comp package: every boundary a top-level visible picture layer cuts in on opens a "
                + "candidate chapter, frame zero opens the first one because YouTube and Bilibili only show a list that starts at 00:00, "
                + "and starts closer together than minChapterFrames (" + ChapterMarkerAndTocLibrary.DefaultMinChapterFrames + " by default) "
                + "fold into the chapter already running, so a title, a logo and a lower third starting within a few frames of each other "
                + "read as one section; a trailing chapter shorter than that folds back into the one before it. Hidden layers, layers "
                + "inside a group and adjustment layers never open a chapter, and a chapter is named after the layer that starts it, "
                + "falling back to Chapter N. operation=format_youtube writes the MM:SS Title list a YouTube or Bilibili description "
                + "carries, switching to HH:MM:SS Title once a chapter starts an hour or more in, with a chapter's clock being its start "
                + "rounded to the nearest second. operation=format_ffmpeg writes the ;FFMETADATA1 chapter document an FFmpeg "
                + "-map_metadata pass embeds: TIMEBASE=1/1000 with integer millisecond START and END values, the project title as global "
                + "metadata when projectTitle is given or a package is named, and titles escaped the way FFmpeg's reader unescapes them. "
                + "operation=parse_youtube reads a pasted description back: 00:00, 0:00 and 01:02:03 clocks, an optional fractional second, "
                + "bullets and a dash, colon or pipe before the title are all accepted, lines without a readable clock are skipped, each "
                + "chapter ends where the next begins and the last ends at totalFrames. format_youtube and format_ffmpeg format the "
                + "chapters array, or detect it from projectPath when the array is omitted, and optionally write the document to "
                + "outputPath. The package is only read; no network, font or encoder is needed.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["operation"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray(ChapterMarkerOperations.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray()),
                        ["description"] = "detect: derive chapters from the package's timeline. format_youtube: write the description "
                            + "timestamp list. format_ffmpeg: write the ;FFMETADATA1 chapter document. parse_youtube: read a pasted "
                            + "timestamp list back into chapters. One operation per call.",
                    },
                    ["projectPath"] = Field("string",
                        "Absolute .comp package folder (the folder holding manifest.json). It supplies the chapters for detect, and the "
                        + "frame rate, length and default title for the other operations. The package is only read."),
                    ["chapters"] = new JsonObject
                    {
                        ["type"] = "array",
                        ["description"] = "format_youtube and format_ffmpeg: the chapters to write, in order. Omit it to detect them from "
                            + "projectPath instead. Chapters must not overlap: startFrames have to increase and each endFrame may not run "
                            + "past the next startFrame.",
                        ["items"] = new JsonObject
                        {
                            ["type"] = "object",
                            ["properties"] = new JsonObject
                            {
                                ["startFrame"] = Field("integer", "First frame of the chapter, zero-based and inclusive."),
                                ["endFrame"] = Field("integer", "First frame after the chapter, exclusive; it must be greater than startFrame."),
                                ["title"] = Field("string", "The words the chapter is listed under; a blank title is written as Chapter N."),
                            },
                            ["required"] = new JsonArray("startFrame", "endFrame"),
                            ["additionalProperties"] = false,
                        },
                    },
                    ["fps"] = Field("number", "Frames per second the chapter frames are counted at, 1 through "
                        + ChapterMarkerAndTocLibrary.MaxFramesPerSecond + "; fractional rates such as 23.976 are accepted. Defaults to the "
                        + "project's own rate when projectPath is given."),
                    ["totalFrames"] = Field("integer", "parse_youtube: length of the video the parsed chapters belong to; the last chapter "
                        + "ends here. Defaults to the project's timeline length when projectPath is given."),
                    ["content"] = Field("string", "parse_youtube: the pasted timestamp list, one 00:00 Title line per chapter."),
                    ["minChapterFrames"] = Field("integer", "detect: how far apart two starts have to be before the second opens a chapter "
                        + "of its own; 0 keeps every boundary. Defaults to " + ChapterMarkerAndTocLibrary.DefaultMinChapterFrames + "."),
                    ["projectTitle"] = Field("string", "format_ffmpeg: the video's own title, written as global metadata before the first "
                        + "chapter. Defaults to the package folder's name when projectPath is given; omit both to write no global title."),
                    ["outputPath"] = Field("string",
                        "format_youtube and format_ffmpeg only: absolute path to write. It must end in .txt or .md for format_youtube, "
                        + "or .txt, .ffmetadata or .metadata for format_ffmpeg; the folder is created and an existing file is replaced. "
                        + "Omit it to receive the document in the reply only."),
                },
                ["required"] = new JsonArray("operation"),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = false, ["destructiveHint"] = false, ["idempotentHint"] = true, ["openWorldHint"] = false,
            },
        };
    }

    /// <summary>True when <paramref name="name"/> is the tool this file answers for.</summary>
    public static bool IsChapterMarkerTool(string name) => name == ChapterMarkersToolName;

    /// <summary>
    /// Runs one chapter operation and answers with the MCP result envelope: the chapters every operation
    /// produces, the timestamp list and the metadata document the operation writes, and the platform rules
    /// a list would have to meet to be shown. The package named by <c>projectPath</c> is read and never
    /// written; only <c>outputPath</c> creates a file, and it is checked before anything is written.
    /// </summary>
    /// <exception cref="ArgumentException">The operation is unknown, a required argument is missing or
    /// malformed, <c>projectPath</c> is not a project folder, the library refused the chapters, or
    /// <c>outputPath</c> is relative or has the wrong extension.</exception>
    /// <exception cref="ProjectFormatException">The package cannot be read.</exception>
    /// <exception cref="IOException">The output file cannot be written.</exception>
    public static async Task<JsonObject> CallChapterMarkersAsync(JsonObject arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        string operation = ReadChapterString(arguments, "operation")
            ?? throw new ArgumentException("Pass an operation: " + string.Join(", ", ChapterMarkerOperations) + ".");
        if (!ChapterMarkerOperations.Contains(operation, StringComparer.Ordinal))
            throw new ArgumentException($"'{operation}' is not a chapter operation; use "
                + string.Join(", ", ChapterMarkerOperations) + ".");

        ProjectSnapshot? snapshot = null;
        string? folder = null;
        if (ReadChapterString(arguments, "projectPath") is { } projectPath)
        {
            if (!ProjectStore.IsProjectDirectory(projectPath))
                throw new ArgumentException($"{projectPath} is not a Compositor project folder (no manifest.json).");
            folder = Path.GetFullPath(projectPath);
            snapshot = await ProjectStore.LoadAsync(folder).ConfigureAwait(false);
        }
        else if (operation == "detect")
        {
            throw new ArgumentException("detect needs projectPath: the absolute .comp folder whose timeline is read.");
        }

        var timeline = snapshot?.Manifest.Timeline;
        double fps = ReadChapterNumber(arguments, "fps")
            ?? (timeline is { FramesPerSecond: > 0 }
                ? timeline.FramesPerSecond
                : throw new ArgumentException("Pass fps: the rate the chapter frames are counted at. A projectPath supplies "
                    + "the project's own rate."));
        int minChapterFrames = ReadChapterInteger(arguments, "minChapterFrames")
            ?? ChapterMarkerAndTocLibrary.DefaultMinChapterFrames;
        int totalFrames = ReadChapterInteger(arguments, "totalFrames") ?? timeline?.DurationFrames ?? 0;

        List<ChapterMarker>? given = ReadChapterChapters(arguments);
        IReadOnlyList<ChapterMarker> chapters = operation switch
        {
            "detect" => ChapterMarkerAndTocLibrary.DetectChaptersFromSnapshot(snapshot!, minChapterFrames),
            "parse_youtube" => ChapterMarkerAndTocLibrary.ParseYouTubeChapters(
                ReadChapterString(arguments, "content")
                    ?? throw new ArgumentException("parse_youtube needs content: the pasted timestamp list."),
                fps, totalFrames),
            _ when given is not null => given,
            _ when snapshot is not null => ChapterMarkerAndTocLibrary.DetectChaptersFromSnapshot(snapshot, minChapterFrames),
            _ => throw new ArgumentException($"Pass chapters to {operation}, or a projectPath to detect them from."),
        };

        string youtubeText = ChapterMarkerAndTocLibrary.FormatYouTubeChapters(chapters, fps);
        string? ffmpegText = operation == "format_youtube"
            ? null
            : ChapterMarkerAndTocLibrary.FormatFfmpegMetadata(chapters, fps, ReadChapterProjectTitle(arguments, folder));
        string? document = operation switch
        {
            "format_youtube" => youtubeText,
            "format_ffmpeg" => ffmpegText,
            _ => null,
        };

        string? written = null;
        if (ReadChapterString(arguments, "outputPath") is { } outputPath)
        {
            if (document is null)
                throw new ArgumentException($"'outputPath' belongs to format_youtube and format_ffmpeg; {operation} returns its text "
                    + "in the reply.");
            string[] allowed = operation == "format_ffmpeg" ? ChapterMetadataExtensions : ChapterTextExtensions;
            if (!Path.IsPathFullyQualified(outputPath))
                throw new ArgumentException("'outputPath' must be an absolute path.");
            if (!allowed.Contains(Path.GetExtension(outputPath), StringComparer.OrdinalIgnoreCase))
                throw new ArgumentException($"'outputPath' must end in {string.Join(", ", allowed)} for {operation}; '{outputPath}' "
                    + "was given.");

            written = Path.GetFullPath(outputPath);
            if (Path.GetDirectoryName(written) is { Length: > 0 } directory) Directory.CreateDirectory(directory);
            await File.WriteAllTextAsync(written, document, new UTF8Encoding(false)).ConfigureAwait(false);
        }

        var reply = new JsonObject
        {
            ["tool"] = ChapterMarkersToolName,
            ["operation"] = operation,
            ["projectPath"] = folder,
            ["timeline"] = new JsonObject
            {
                ["durationFrames"] = timeline?.DurationFrames,
                ["framesPerSecond"] = timeline?.FramesPerSecond,
            },
            ["fps"] = fps,
            ["minChapterFrames"] = operation == "detect" ? minChapterFrames : null,
            ["totalFrames"] = operation == "parse_youtube" ? totalFrames : null,
            ["chapterCount"] = chapters.Count,
            ["chapters"] = new JsonArray([.. chapters.Select(chapter => (JsonNode?)new JsonObject
            {
                ["startFrame"] = chapter.StartFrame,
                ["endFrame"] = chapter.EndFrame,
                ["durationFrames"] = chapter.DurationFrames,
                ["timestamp"] = ChapterMarkerAndTocLibrary.FormatTimestamp(chapter.StartFrame, fps),
                ["title"] = chapter.Title,
            })]),
            ["youtubeText"] = operation == "format_ffmpeg" ? null : youtubeText,
            ["ffmpegMetadata"] = ffmpegText,
            ["outputPath"] = written,
            ["fileSizeBytes"] = written is null ? null : new FileInfo(written).Length,
            ["requirements"] = ChapterRequirements(chapters, fps),
            ["note"] = ChapterNote(operation, chapters, written),
        };
        return new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = reply.ToJsonString() }),
        };
    }

    /// <summary>
    /// The platform rules a list would have to meet to be shown at all, so a caller learns why a detected
    /// list is not ready for a description instead of publishing it and wondering.
    /// </summary>
    private static JsonArray ChapterRequirements(IReadOnlyList<ChapterMarker> chapters, double fps)
    {
        var notes = new List<string>(4);
        if (chapters.Count == 0)
        {
            notes.Add("The list is empty: no line names a chapter, so nothing would be published.");
        }
        else
        {
            if (chapters[0].StartFrame != 0)
                notes.Add("YouTube and Bilibili only show a list whose first timestamp is 00:00; this list opens at "
                    + ChapterMarkerAndTocLibrary.FormatTimestamp(chapters[0].StartFrame, fps) + ".");
            if (chapters.Count < ChapterMarkerAndTocLibrary.YouTubeMinimumChapters)
                notes.Add($"YouTube shows a chapter list from {ChapterMarkerAndTocLibrary.YouTubeMinimumChapters} chapters; this list "
                    + $"holds {chapters.Count}.");
            int shortest = chapters.Min(chapter => chapter.DurationFrames);
            if (shortest < ChapterMarkerAndTocLibrary.YouTubeMinimumChapterSeconds * fps)
                notes.Add($"YouTube needs every chapter to last at least {ChapterMarkerAndTocLibrary.YouTubeMinimumChapterSeconds} "
                    + $"seconds; the shortest here lasts {shortest} frames, which is "
                    + (shortest / fps).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + " seconds.");
        }
        return new JsonArray([.. notes.Select(text => (JsonNode?)JsonValue.Create(text))]);
    }

    /// <summary>What the call did, in one sentence, including whether it wrote a file.</summary>
    private static string ChapterNote(string operation, IReadOnlyList<ChapterMarker> chapters, string? written)
    {
        string note = operation switch
        {
            "detect" => $"Detected {chapters.Count} chapters from the timeline's top-level visible layers; the package was only read.",
            "format_youtube" => $"Formatted {chapters.Count} chapters as a description timestamp list.",
            "format_ffmpeg" => $"Formatted {chapters.Count} chapters as an FFmpeg chapter metadata document.",
            _ => $"Read {chapters.Count} chapters from the pasted list; the last one ends at the video's length because the format "
                + "states no end times.",
        };
        if (written is not null)
            note += " The document was written as UTF-8 without a byte-order mark; an existing file at that path was replaced.";
        return note;
    }

    /// <summary>
    /// The global title an FFmpeg document carries: the caller's own, or the package folder's name when a
    /// package was named, because a video cut from a project is usually named after it.
    /// </summary>
    private static string? ReadChapterProjectTitle(JsonObject arguments, string? folder)
    {
        if (ReadChapterString(arguments, "projectTitle") is { } given) return given;
        if (folder is not { Length: > 0 }) return null;
        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
        return name.Length > 0 ? name : null;
    }

    /// <summary>Reads the <c>chapters</c> array, or null when the call did not pass one.</summary>
    private static List<ChapterMarker>? ReadChapterChapters(JsonObject arguments)
    {
        if (arguments["chapters"] is not { } node) return null;
        if (node is not JsonArray array)
            throw new ArgumentException("'chapters' must be an array of {startFrame, endFrame, title} objects.");

        var chapters = new List<ChapterMarker>(array.Count);
        for (int index = 0; index < array.Count; index++)
        {
            if (array[index] is not JsonObject item)
                throw new ArgumentException($"'chapters[{index}]' must be an object with startFrame, endFrame and title.");
            int start = ReadChapterInteger(item, "startFrame")
                ?? throw new ArgumentException($"'chapters[{index}].startFrame' is required.");
            int end = ReadChapterInteger(item, "endFrame")
                ?? throw new ArgumentException($"'chapters[{index}].endFrame' is required.");
            chapters.Add(new ChapterMarker(start, end, ReadChapterString(item, "title") ?? string.Empty));
        }
        return chapters;
    }

    private static string? ReadChapterString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text))
            return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        throw new ArgumentException($"'{name}' must be a nonempty string.");
    }

    private static int? ReadChapterInteger(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value)
        {
            if (value.TryGetValue(out int number)) return number;
            if (value.TryGetValue(out long wide) && wide is >= int.MinValue and <= int.MaxValue) return (int)wide;
            if (value.TryGetValue(out double real) && real >= int.MinValue && real <= int.MaxValue
                && real == Math.Floor(real)) return (int)real;
        }
        throw new ArgumentException($"'{name}' must be an integer.");
    }

    /// <summary>A rate arrives as a JSON number, which a client may send with or without a fraction part.</summary>
    private static double? ReadChapterNumber(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value)
        {
            if (value.TryGetValue(out double number) && double.IsFinite(number)) return number;
            if (value.TryGetValue(out int integer)) return integer;
            if (value.TryGetValue(out long wide)) return wide;
        }
        throw new ArgumentException($"'{name}' must be a finite number.");
    }
}
