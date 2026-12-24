using System.Text;
using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_export_edl</c> tool: one call turns a saved <c>.comp</c> timeline into an edit list an
/// NLE can ingest — a CMX 3600 <c>.edl</c> for Premiere Pro, DaVinci Resolve and After Effects, or a
/// CSV cut sheet for a spreadsheet or a shot-tracking database — and hands the document back in the
/// same reply, optionally writing it to disk. Like <c>editor_export_contact_sheet</c> it runs inside
/// this server and needs no running editor: it reads the package opened with <c>open_project</c>,
/// derives every cut through <see cref="TimelineEdlLibrary"/> and writes only the output it was asked
/// for.
/// <para>
/// This file extends the <c>EditorTools</c> partial class <c>EditorTools.FilmLut.cs</c> also extends,
/// not the <c>Program</c> partial class the live-editor tools extend: registering it takes exactly
/// two lines in <c>Program.cs</c> —
/// <c>foreach (var tool in EditorTools.EdlTools()) ((JsonArray)result["tools"]!).Add(tool);</c>
/// in <c>ToolsList</c>, and
/// <c>if (name == EditorTools.EdlToolName) return await EditorTools.CallExportEdlAsync(arguments);</c>
/// before the <c>editor_</c> fallback in <c>CallToolAsync</c>, because that fallback expects a live
/// editor pipe and would otherwise report an unknown live tool.
/// </para>
/// </summary>
public static partial class EditorTools
{
    /// <summary>The MCP tool name a client calls.</summary>
    public const string EdlToolName = "editor_export_edl";

    /// <summary>The formats the tool advertises, in the order the schema lists them.</summary>
    private static readonly string[] EdlFormats = ["edl", "csv"];

    /// <summary>
    /// The tool's schema. It is separate from <see cref="CallExportEdlAsync"/> so a server that keeps
    /// its catalog in another file can list the tool without duplicating the description.
    /// </summary>
    public static IEnumerable<JsonObject> EdlTools()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };
        yield return new JsonObject
        {
            ["name"] = EdlToolName,
            ["description"] = "Export a saved .comp timeline's shot cuts in one call, with no running editor: format=edl writes a "
                + "CMX 3600 edit decision list that Premiere Pro, DaVinci Resolve and After Effects import as a cut sequence, and "
                + "format=csv writes a comma-separated cut sheet with the shot number, reel, clip name, media source, half-open "
                + "frame range, duration, frame rate and both record timecodes. The timeline is cut at every picture clip boundary "
                + "(audio-only and adjustment layers never create a cut) and any span with no picture under it becomes an explicit "
                + "BL black event, so events are numbered from 001, contiguous on the record timeline and cover the whole duration. "
                + "A compositing timeline has no tape behind it, so source and record timecode both name the timeline and the EDL "
                + "declares FCM: NON-DROP FRAME. outputPath optionally writes the document (absolute path whose extension matches "
                + "the format; its folder is created and an existing file is replaced); either way the document itself is returned "
                + "in the reply. A project with no timeline or no picture clips yields the format's header alone instead of failing. "
                + "The package is only read; no network, font or encoder is needed.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["projectPath"] = Field("string",
                        "Absolute .comp package folder (the folder holding manifest.json). The package is only read."),
                    ["format"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray(EdlFormats.Select(format => (JsonNode?)JsonValue.Create(format)).ToArray()),
                        ["default"] = "edl",
                        ["description"] = "edl writes the CMX 3600 edit decision list; csv writes the cut sheet. One format per call.",
                    },
                    ["title"] = Field("string",
                        "EDL only: the edit name written after TITLE:, default COMPOSITOR_TIMELINE. Control characters become spaces."),
                    ["outputPath"] = Field("string",
                        "Optional absolute output path. It must end in .edl for format=edl or .csv for format=csv; the folder is created "
                        + "and an existing file there is replaced. Omit it to receive the document in the reply only."),
                },
                ["required"] = new JsonArray("projectPath"),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = false, ["destructiveHint"] = false, ["idempotentHint"] = false, ["openWorldHint"] = false,
            },
        };
    }

    /// <summary>
    /// Reads the package and exports the cuts it holds. Every argument except <c>outputPath</c> is
    /// checked before the package is read, and the format is decided once, so a refused call writes
    /// nothing at all. The reply carries the full document because an edit list is small; the reply
    /// describes exactly what landed on disk when a path was given.
    /// </summary>
    /// <exception cref="ArgumentException">An argument is missing, malformed, names a non-project
    /// folder, or gives an output extension that belongs to the other format.</exception>
    /// <exception cref="ProjectFormatException">The package cannot be read.</exception>
    /// <exception cref="IOException">The output file cannot be written.</exception>
    public static async Task<JsonObject> CallExportEdlAsync(JsonObject arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        string projectPath = ReadEdlString(arguments, "projectPath")
            ?? throw new ArgumentException("Pass projectPath: the absolute .comp folder to read.");
        string format = (ReadEdlString(arguments, "format") ?? "edl").ToLowerInvariant();
        if (format is not ("edl" or "csv"))
            throw new ArgumentException($"'{format}' is not an edit list format; use edl for CMX 3600 or csv for a cut sheet.");
        string title = ReadEdlString(arguments, "title") ?? TimelineEdlLibrary.DefaultTitle;
        string? outputPath = ReadEdlString(arguments, "outputPath");

        if (!IsAbsolutePath(outputPath))
            throw new ArgumentException("'outputPath' must be an absolute path.");
        string extension = format == "edl" ? ".edl" : ".csv";
        if (outputPath is not null && !string.Equals(Path.GetExtension(outputPath), extension, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"'outputPath' must end in {extension} when format is {format}; '{outputPath}' was given.");
        if (!ProjectStore.IsProjectDirectory(projectPath))
            throw new ArgumentException($"{projectPath} is not a Compositor project folder (no manifest.json).");

        string folder = Path.GetFullPath(projectPath);
        var snapshot = await ProjectStore.LoadAsync(folder).ConfigureAwait(false);
        var timeline = snapshot.Manifest.Timeline;
        var shots = TimelineEdlLibrary.ExtractShots(snapshot);
        string document = format == "edl"
            ? TimelineEdlLibrary.ExportCmx3600Edl(snapshot, title)
            : TimelineEdlLibrary.ExportCutSheetCsv(snapshot);

        string? written = null;
        if (outputPath is not null)
        {
            written = Path.GetFullPath(outputPath);
            if (Path.GetDirectoryName(written) is { Length: > 0 } directory) Directory.CreateDirectory(directory);
            await File.WriteAllTextAsync(written, document, new UTF8Encoding(false)).ConfigureAwait(false);
        }

        string note = shots.Count == 0
            ? "This project has no picture clips, so the document carries the format's header and no events. The package was only read."
            : $"Exported {shots.Count} events from the timeline in record order; the package was only read.";
        if (written is not null)
            note += " The document was written as UTF-8 without a byte-order mark; an existing file at that path was replaced.";

        var reply = new JsonObject
        {
            ["tool"] = EdlToolName,
            ["projectPath"] = folder,
            ["format"] = format,
            ["title"] = format == "edl" ? title : null,
            ["canvas"] = new JsonObject
            {
                ["width"] = snapshot.Manifest.Width,
                ["height"] = snapshot.Manifest.Height,
            },
            ["timeline"] = new JsonObject
            {
                ["durationFrames"] = timeline?.DurationFrames,
                ["framesPerSecond"] = timeline?.FramesPerSecond,
            },
            ["eventCount"] = shots.Count,
            ["firstRecordIn"] = shots.Count > 0 ? shots[0].RecordIn : null,
            ["lastRecordOut"] = shots.Count > 0 ? shots[^1].RecordOut : null,
            ["document"] = document,
            ["outputPath"] = written,
            ["fileSizeBytes"] = written is null ? null : new FileInfo(written).Length,
            ["note"] = note,
        };
        return new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = reply.ToJsonString() }),
        };
    }

    /// <summary>True when the argument is absent or names a rooted path; a relative path is refused.</summary>
    private static bool IsAbsolutePath(string? path) => path is null || Path.IsPathFullyQualified(path);

    private static string? ReadEdlString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text)) return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        throw new ArgumentException($"'{name}' must be a nonempty string.");
    }
}
