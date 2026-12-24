using System.Text;
using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_srt_subtitle</c> tool: the two directions of
/// <see cref="SrtSubtitleImportExportLibrary"/> behind one MCP surface, so an agent can bring a subtitle file
/// into the open project as editable timeline text, or take the project's text layers back out as a file any
/// player, NLE or streaming platform accepts.
/// <para>
/// <c>import_srt</c> and <c>import_vtt</c> read a SubRip or WebVTT document — from <c>path</c> on disk, or
/// from <c>content</c> handed in directly — parse it with the library's tolerant reader, and author one
/// editable text layer per cue on the project timeline: centered over the canvas, hung on the bottom margin,
/// type set at the requested size and shrunk to fit when a line is long, and clipped to exactly
/// <c>[startFrame, endFrame)</c> at the project's own frame rate. The whole batch is one undoable step, and the
/// manifest is still valid when it ends. <c>export_srt</c> and <c>export_vtt</c> read the visible text layers
/// back in start order, renumber them and format a canonical document, optionally writing it to
/// <c>outputPath</c>.
/// </para>
/// <para>
/// Like <c>editor_smart_caption</c> and <c>editor_credits_endcard</c>, this is a local library call rather than
/// a live-editor command: it acts on the document the package tools already have open and never needs the app
/// running. The import edits only the in-memory document; the host owns validating and saving it, which is what
/// keeps this file free of save state. It reads a source file only when the caller names one, and writes an
/// export file only when the caller gives an output path.
/// </para>
/// <para>
/// This file declares the <c>partial class EditorTools</c> the caption and finishing surfaces are grouped
/// under. Registering it takes the same two edits in <c>Program.cs</c> the other library tools need:
/// <code>
/// // in ToolsList:
/// foreach (var tool in EditorTools.SrtSubtitleTools()) ((JsonArray)result["tools"]!).Add(tool);
///
/// // in CallToolAsync, ahead of the editor_ fallback — that fallback expects a live editor pipe and would
/// // otherwise report an unknown live tool:
/// if (EditorTools.IsSrtSubtitleTool(name))
/// {
///     var document = new EditorDocument(await LoadOpenProjectAsync());
///     var answer = await EditorTools.CallSrtSubtitleAsync(document, arguments);
///     ProjectValidator.Validate(document.Snapshot.Manifest);
///     if (EditorTools.SrtSubtitleWritesTheProject(arguments)) await SaveAsync(document.Snapshot);
///     return answer;
/// }
/// </code>
/// </para>
/// </summary>
public static partial class EditorTools
{
    /// <summary>The name this tool is advertised, dispatched and reported under.</summary>
    public const string SrtSubtitleToolName = "editor_srt_subtitle";

    /// <summary>The four operations this tool answers for, in the order the schema lists them.</summary>
    private static readonly string[] SrtSubtitleOperations = ["import_srt", "import_vtt", "export_srt", "export_vtt"];

    /// <summary>Largest subtitle file read from disk, in bytes; a bigger file is a mistake, not a subtitle track.</summary>
    private const long MaxSubtitleFileBytes = 8 * 1024 * 1024;

    /// <summary>Every tool this file contributes, in the shape <c>ToolsList</c> appends.</summary>
    public static IEnumerable<JsonObject> SrtSubtitleTools()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };
        yield return new JsonObject
        {
            ["name"] = SrtSubtitleToolName,
            ["description"] = "Import a SubRip .srt or WebVTT .vtt subtitle document as editable timeline text, or export the open "
                + "project's text layers as one. import_srt and import_vtt read the document from path on disk or from content "
                + "handed in directly, then author one ordinary editable text layer per cue: centered over the canvas, hung on "
                + "bottomMarginFrac of the canvas height above the bottom edge, typeset at fontSizePx and shrunk (never below "
                + SrtSubtitleImportExportLibrary.MinFontSizePx + " px) when a line is wider than "
                + SrtSubtitleImportExportLibrary.TextWidthFraction * 100 + "% of the canvas, with each layer clipped to exactly "
                + "its own [startFrame, endFrame) at the project's own frame rate — a cue at 1.000 s is frame 30 at 30 fps and "
                + "frame 24 at 24 fps. The whole file publishes as one Undo and the saved manifest still validates. The parsers "
                + "tolerate a byte-order mark, CRLF or LF, missing cue numbers and blank separators, comma or dot milliseconds, "
                + "multi-line captions, inline tags and WebVTT comments, identifiers, cue settings and STYLE/REGION blocks; a "
                + "block whose clock cannot be read is skipped instead of refusing the file. export_srt and export_vtt read the "
                + "visible text layers in start order, place each by its own clip (an untracked line covers the document), "
                + "renumber them from 1 and format a canonical document — CRLF blocks for SubRip, the WEBVTT header and dot "
                + "milliseconds for WebVTT — which is returned in the reply and optionally written to outputPath. Call "
                + "get_project_state afterwards: layers, tracks and the timeline change on import.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["operation"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray(SrtSubtitleOperations.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray()),
                        ["description"] = "import_srt: read SubRip and author its cues as text layers. import_vtt: the same for "
                            + "WebVTT. export_srt: format the project's visible text layers as SubRip. export_vtt: the same for "
                            + "WebVTT.",
                    },
                    ["content"] = Field("string", "import only: the subtitle document text itself. Give this or path, not both; "
                        + "content wins when both are present."),
                    ["path"] = Field("string", "import only: absolute path to the .srt or .vtt file to read. Used when content "
                        + "is omitted. The file is only read."),
                    ["bottomMarginFrac"] = Field("number", "import only: distance from the canvas bottom edge to the subtitle's "
                        + "bottom edge, as a fraction of the canvas height, 0 through "
                        + SrtSubtitleImportExportLibrary.MaxBottomMarginFraction + ", clamped into that range; defaults to "
                        + SrtSubtitleImportExportLibrary.DefaultBottomMarginFraction + "."),
                    ["fontSizePx"] = Field("number", "import only: type size in document pixels, "
                        + SrtSubtitleImportExportLibrary.MinFontSizePx + " through "
                        + SrtSubtitleImportExportLibrary.MaxFontSizePx + ", clamped into that range; defaults to "
                        + SrtSubtitleImportExportLibrary.DefaultFontSizePx + ". A line wider than the horizontal safe area is "
                        + "shrunk to fit."),
                    ["outputPath"] = Field("string", "export only: absolute path to write. It must end in .srt for export_srt "
                        + "or .vtt for export_vtt; its folder is created and an existing file is replaced. Omit it to receive the "
                        + "document in the reply only."),
                },
                ["required"] = new JsonArray("operation"),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = false, ["destructiveHint"] = false, ["idempotentHint"] = false, ["openWorldHint"] = false,
            },
        };
    }

    /// <summary>True when <paramref name="name"/> is the tool this file answers for.</summary>
    public static bool IsSrtSubtitleTool(string name) => name == SrtSubtitleToolName;

    /// <summary>
    /// True when the call changes the document, so a host that loaded the package has to save it afterwards; the
    /// export operations only read the document and leave the package alone.
    /// </summary>
    public static bool SrtSubtitleWritesTheProject(JsonObject arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        return arguments["operation"] is JsonValue value && value.TryGetValue(out string? operation)
            && operation is not null && operation.StartsWith("import_", StringComparison.Ordinal);
    }

    /// <summary>
    /// Runs one subtitle operation against <paramref name="document"/> and answers with the MCP result envelope.
    /// The import edits the in-memory document only: the caller validates and saves the snapshot. Throws
    /// <see cref="ArgumentException"/> — which the server reports as <c>-32602 Invalid params</c> — for a malformed
    /// argument, an unreadable source file or a request the library refuses, so a client learns what to fix.
    /// </summary>
    public static Task<JsonObject> CallSrtSubtitleAsync(EditorDocument document, JsonObject arguments) =>
        Task.FromResult(SrtSubtitleTextResult(ApplySrtSubtitle(document, arguments).ToJsonString()));

    /// <summary>
    /// The tool body: validates the arguments, dispatches to <see cref="SrtSubtitleImportExportLibrary"/> and
    /// describes what was written or read. It edits only the in-memory document; the caller owns validating and
    /// saving the snapshot the same way the other local tools do.
    /// </summary>
    /// <exception cref="ArgumentException">The operation is unknown, a source document is missing or empty, the
    /// library refused the import, or an output path is relative or has the wrong extension.</exception>
    public static JsonObject ApplySrtSubtitle(EditorDocument document, JsonObject arguments)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(arguments);

        string operation = ReadSrtSubtitleString(arguments, "operation")
            ?? throw new ArgumentException("Pass an operation: " + string.Join(", ", SrtSubtitleOperations) + ".");
        if (!SrtSubtitleOperations.Contains(operation, StringComparer.Ordinal))
            throw new ArgumentException($"'{operation}' is not a subtitle operation; use "
                + string.Join(", ", SrtSubtitleOperations) + ".");

        bool importing = operation.StartsWith("import_", StringComparison.Ordinal);
        bool webVtt = operation.EndsWith("_vtt", StringComparison.Ordinal);
        return importing
            ? ImportSrtSubtitle(document, arguments, operation, webVtt)
            : ExportSrtSubtitle(document, arguments, operation, webVtt);
    }

    /// <summary>
    /// Reads the cues — from <c>content</c>, or from the file <c>path</c> names — and typesets them in one
    /// undoable step, then reports what landed on the timeline.
    /// </summary>
    private static JsonObject ImportSrtSubtitle(EditorDocument document, JsonObject arguments, string operation, bool webVtt)
    {
        string? path = ReadSrtSubtitleString(arguments, "path");
        string? inline = ReadSrtSubtitleString(arguments, "content");
        string content = inline ?? ReadSrtSubtitleSourceFile(path, webVtt);
        if (string.IsNullOrWhiteSpace(content))
            throw new ArgumentException($"The {SrtSubtitleFormat(webVtt)} document is empty: give content, or a path to a file "
                + "that holds one.");

        var cues = webVtt
            ? SrtSubtitleImportExportLibrary.ParseVtt(content)
            : SrtSubtitleImportExportLibrary.ParseSrt(content);
        if (cues.Count == 0)
            throw new ArgumentException($"No readable cues in the {SrtSubtitleFormat(webVtt)} document: every block needs a "
                + "readable HH:MM:SS clock whose end is after its start, and at least one line of words.");

        var result = SrtSubtitleImportExportLibrary.ImportSubtitlesToDocument(document, cues,
            ReadSrtSubtitleNumber(arguments, "bottomMarginFrac", SrtSubtitleImportExportLibrary.DefaultBottomMarginFraction),
            ReadSrtSubtitleNumber(arguments, "fontSizePx", SrtSubtitleImportExportLibrary.DefaultFontSizePx));
        if (result is null)
            throw new ArgumentException($"The {SrtSubtitleFormat(webVtt)} import was refused and nothing was written: the file "
                + $"must hold 1 through {SrtSubtitleImportExportLibrary.MaxCues} cues whose text is at most "
                + $"{SrtSubtitleImportExportLibrary.MaxTextLength} characters, the times must land inside "
                + $"{ProjectTimeline.MaxFrames} frames, and the document has to hold the new layers inside its layer and pixel "
                + "budgets.");

        var timeline = document.Snapshot.Manifest.Timeline;
        var summary = new JsonObject
        {
            ["tool"] = SrtSubtitleToolName,
            ["operation"] = operation,
            ["format"] = SrtSubtitleFormat(webVtt),
            ["cueCount"] = result.CueCount,
            ["layerCount"] = result.LayerCount,
            ["window"] = new JsonObject
            {
                ["startFrame"] = result.StartFrame,
                ["endFrame"] = result.EndFrame,
                ["frames"] = result.FrameCount,
            },
            ["timeline"] = SrtSubtitleTimeline(timeline),
            ["layerIds"] = new JsonArray(result.LayerIds
                .Select(id => (JsonNode?)JsonValue.Create(ProjectValidator.Uuid(id))).ToArray()),
            ["source"] = inline is not null
                ? new JsonObject { ["kind"] = "content" }
                : new JsonObject { ["kind"] = "file", ["path"] = path },
            ["note"] = "One editable text layer per cue, centered over the canvas and clipped to its own frames, published as a "
                + "single Undo. Save the project to keep it.",
        };
        return summary;
    }

    /// <summary>
    /// Formats the document's visible text layers and, when <c>outputPath</c> is given, writes the result there. The
    /// document itself is returned in the reply either way, because a subtitle file is small and the caller may want
    /// to hand it to a player without another read.
    /// </summary>
    private static JsonObject ExportSrtSubtitle(EditorDocument document, JsonObject arguments, string operation, bool webVtt)
    {
        string? outputPath = ReadSrtSubtitleString(arguments, "outputPath");
        string extension = webVtt ? ".vtt" : ".srt";
        if (!SrtSubtitlePathIsAbsolute(outputPath))
            throw new ArgumentException("'outputPath' must be an absolute path.");
        if (outputPath is not null
            && !string.Equals(Path.GetExtension(outputPath), extension, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"'outputPath' must end in {extension} for {operation}; '{outputPath}' was given.");

        var cues = SrtSubtitleImportExportLibrary.ExportTextLayersToCues(document.Snapshot);
        string documentText = webVtt
            ? SrtSubtitleImportExportLibrary.FormatVtt(cues)
            : SrtSubtitleImportExportLibrary.FormatSrt(cues);

        string? savedTo = null;
        if (outputPath is not null)
        {
            savedTo = Path.GetFullPath(outputPath);
            if (Directory.Exists(savedTo))
                throw new ArgumentException($"The export path is a folder, not a file: {outputPath}");
            string? folder = Path.GetDirectoryName(savedTo);
            if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
            File.WriteAllText(savedTo, documentText, new UTF8Encoding(false));
        }

        var timeline = document.Snapshot.Manifest.Timeline;
        var summary = new JsonObject
        {
            ["tool"] = SrtSubtitleToolName,
            ["operation"] = operation,
            ["format"] = SrtSubtitleFormat(webVtt),
            ["cueCount"] = cues.Count,
            ["characters"] = documentText.Length,
            ["content"] = documentText,
            ["timeline"] = SrtSubtitleTimeline(timeline),
            ["note"] = cues.Count == 0
                ? "No visible text layers hold any words, so the document carries no cues: a SubRip file is empty and a WebVTT "
                    + "file holds its header alone."
                : "Read from the visible text layers in start order and renumbered from 1. Hidden layers and layers with no "
                    + "words are left out.",
        };
        if (savedTo is not null) summary["savedTo"] = savedTo;
        return summary;
    }

    /// <summary>Reads the subtitle file a call names, refusing a relative path, a folder, a missing or oversized file.</summary>
    private static string ReadSrtSubtitleSourceFile(string? path, bool webVtt)
    {
        if (path is null)
            throw new ArgumentException("import_srt and import_vtt need content: the subtitle text, or path: an absolute "
                + $"{SrtSubtitleFormat(webVtt)} file.");
        if (!SrtSubtitlePathIsAbsolute(path))
            throw new ArgumentException("'path' must be an absolute path.");
        if (Directory.Exists(path))
            throw new ArgumentException($"'{path}' is a folder, not a subtitle file.");
        if (!File.Exists(path))
            throw new ArgumentException($"No subtitle file at {path}.");
        long length;
        try
        {
            length = new FileInfo(path).Length;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new ArgumentException($"Could not read '{path}': {exception.Message}");
        }
        if (length > MaxSubtitleFileBytes)
            throw new ArgumentException($"'{path}' is {length} bytes; a subtitle file is read up to {MaxSubtitleFileBytes}.");
        try
        {
            return File.ReadAllText(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new ArgumentException($"Could not read '{path}': {exception.Message}");
        }
    }

    /// <summary>The timeline block every reply carries, so the caller can see the rate the frames were counted at.</summary>
    private static JsonObject SrtSubtitleTimeline(ProjectTimeline? timeline) => new()
    {
        ["durationFrames"] = timeline?.DurationFrames ?? 0,
        ["framesPerSecond"] = timeline?.FramesPerSecond ?? 0,
        ["loop"] = timeline?.Loop ?? false,
    };

    private static string SrtSubtitleFormat(bool webVtt) => webVtt ? "vtt" : "srt";

    private static JsonObject SrtSubtitleTextResult(string text) => new()
    {
        ["content"] = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = text } },
    };

    private static bool SrtSubtitlePathIsAbsolute(string? path) => path is null || Path.IsPathFullyQualified(path);

    private static string? ReadSrtSubtitleString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text))
            return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        throw new ArgumentException($"'{name}' must be a nonempty string.");
    }

    /// <summary>
    /// Reads an optional number. A client's JSON arrives as parsed elements, where a whole JSON number reads as
    /// a double, while a host that builds <c>arguments</c> in process hands over a real <see cref="int"/> — both
    /// shapes name the same size, so both are read.
    /// </summary>
    private static double ReadSrtSubtitleNumber(JsonObject arguments, string name, double fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value)
        {
            if (value.TryGetValue(out double number) && double.IsFinite(number)) return number;
            if (value.TryGetValue(out int whole)) return whole;
            if (value.TryGetValue(out long wide)) return wide;
        }
        throw new ArgumentException($"'{name}' must be a finite number.");
    }
}
