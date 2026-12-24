using System.Text;
using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_timeline_notes</c> tool: director review annotations behind one MCP surface, so
/// an agent can hang a VFX request, a sound cue, a to-do or a review comment on a timeline frame,
/// read the list back filtered by category and frame range, mark a note addressed, and hand the
/// director a CSV cut sheet or a Markdown review sheet.
/// <para>
/// <c>add</c> stores one note on a frame, <c>resolve</c> flips a note's status, <c>list</c> answers
/// with the notes sorted by frame and then by title, and <c>export_csv</c> and
/// <c>export_markdown</c> format the same list as an RFC 4180 spreadsheet or a review sheet. Every
/// operation answers with the notes it can see, their open and resolved counts, the categories in
/// use, the timeline's frame rate and a timecode for each note, so one call answers both "what
/// does the review say" and "at what clock does it land".
/// </para>
/// <para>
/// The notes are <see cref="TimelineMarkerAndNoteLibrary"/>'s own: they live in the manifest, one
/// hidden, asset-free marker layer named <see cref="TimelineMarkerAndNoteLibrary.MarkerLayerName"/>
/// carries them under the opaque effects key <see cref="TimelineMarkerAndNoteLibrary.StorageKey"/>,
/// and no format version changes. <c>add</c> and <c>resolve</c> each run on the document's detached
/// automation fork, so one Undo puts the notes — and the marker layer itself when the first note
/// created it — back exactly as they were; a refused request publishes no history step. <c>list</c>
/// and the exports only read the snapshot.
/// </para>
/// <para>
/// Like <c>editor_srt_subtitle</c> and <c>editor_credits_endcard</c>, this is a local library call
/// rather than a live-editor command: it acts on the document the package tools already have open
/// and never needs the app running. It edits only the in-memory document; the host owns validating
/// and saving it, and the exports write a file only when the caller names one.
/// </para>
/// <para>
/// This file declares the <c>partial class EditorTools</c> the finishing surfaces are grouped
/// under. Registering it takes the same two edits in <c>Program.cs</c> the other library tools need:
/// <code>
/// // in ToolsList:
/// foreach (var tool in EditorTools.TimelineNoteTools()) ((JsonArray)result["tools"]!).Add(tool);
///
/// // in CallToolAsync, ahead of the editor_ fallback — that fallback expects a live editor pipe and
/// // would otherwise report an unknown live tool:
/// if (EditorTools.IsTimelineNoteTool(name))
/// {
///     var document = new EditorDocument(await LoadOpenProjectAsync());
///     var answer = await EditorTools.CallTimelineNotesAsync(document, arguments);
///     ProjectValidator.Validate(document.Snapshot.Manifest);
///     if (EditorTools.TimelineNotesWritesTheProject(arguments)) await SaveAsync(document.Snapshot);
///     return answer;
/// }
/// </code>
/// </para>
/// </summary>
public static partial class EditorTools
{
    /// <summary>The MCP tool name a client calls.</summary>
    public const string TimelineNotesToolName = "editor_timeline_notes";

    /// <summary>The five operations this tool answers for, in the order the schema lists them.</summary>
    private static readonly string[] TimelineNoteOperations = ["list", "add", "resolve", "export_csv", "export_markdown"];

    /// <summary>The extension a CSV review sheet may be written with.</summary>
    private static readonly string[] TimelineNoteCsvExtensions = [".csv"];

    /// <summary>The extensions a Markdown review sheet may be written with.</summary>
    private static readonly string[] TimelineNoteMarkdownExtensions = [".md", ".markdown"];

    /// <summary>
    /// Every tool this file contributes, in the shape <c>ToolsList</c> appends. It is separate from
    /// <see cref="CallTimelineNotesAsync"/> so a server that keeps its catalog elsewhere can list the
    /// tool without duplicating the description.
    /// </summary>
    public static IEnumerable<JsonObject> TimelineNoteTools()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };
        yield return new JsonObject
        {
            ["name"] = TimelineNotesToolName,
            ["description"] = "Keep director review annotations on a timeline and export them. A note is a plain value with a "
                + "stable id, a frame, one of the categories " + string.Join(", ", TimelineMarkerAndNoteLibrary.Categories)
                + " (case does not matter; the canonical spelling is stored), a one-line title, an optional longer body and "
                + "owner, and a resolved status. operation=add stores one note at frame and titles it; title is required, a blank "
                + "body or owner is stored as empty, and the project holds at most " + TimelineMarkerAndNoteLibrary.MaxNotes
                + " notes. operation=resolve marks one note resolved or open again; asking for the status the note already has "
                + "succeeds without publishing a step, and an identity no note has answers resolved=false without writing. "
                + "operation=list answers with every note sorted by frame and then title, optionally narrowed by category and by "
                + "an inclusive frame range. operation=export_csv writes the RFC 4180 sheet (Id, Frame, Timecode, Category, "
                + "Status, Owner, Title, Body; quoting only the fields that need it, CRLF endings) and operation=export_markdown "
                + "writes the review sheet (heading, frame rate, note and status counts, categories in use, frame span and a "
                + "table a director can paste into a ticket); both count timecodes at the project's own rate or fps, and both "
                + "optionally write the document to outputPath. The whole list lives in the manifest: one hidden, asset-free "
                + "'" + TimelineMarkerAndNoteLibrary.MarkerLayerName + "' layer carries it in an opaque effects record, so the "
                + "project format is unchanged and a save round-trips the notes. add and resolve are each one Undo and are "
                + "applied to the in-memory document; the host validates and saves it. No file is read, and no file is written "
                + "unless outputPath is given.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["operation"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray(TimelineNoteOperations.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray()),
                        ["description"] = "list: read the notes. add: store one note. resolve: mark a note resolved or open. "
                            + "export_csv: format the notes as a CSV cut sheet. export_markdown: format them as a Markdown review "
                            + "sheet. One operation per call.",
                    },
                    ["frame"] = Field("integer", "add: the timeline frame the note hangs on, 0 through "
                        + ProjectTimeline.MaxFrames + "."),
                    ["category"] = Field("string", "add: one of " + string.Join(", ", TimelineMarkerAndNoteLibrary.Categories)
                        + ", in any casing; the canonical spelling is stored. list and the exports: restricts the result to that "
                        + "category when given."),
                    ["title"] = Field("string", "add: the one-line summary a review sheet prints, required and at most "
                        + TimelineMarkerAndNoteLibrary.MaxTitleLength + " characters."),
                    ["body"] = Field("string", "add: the longer direction, at most "
                        + TimelineMarkerAndNoteLibrary.MaxBodyLength + " characters. Omit it when the title says it all."),
                    ["owner"] = Field("string", "add: the person the note is assigned to, at most "
                        + TimelineMarkerAndNoteLibrary.MaxOwnerLength + " characters. Omit it when the note has no owner."),
                    ["noteId"] = Field("string", "resolve: the id list returned for the note, exactly as printed."),
                    ["resolved"] = Field("boolean", "resolve: true marks the note addressed, false opens it again; default true."),
                    ["startFrame"] = Field("integer", "list and the exports: first frame to keep, inclusive; omit to start at frame zero."),
                    ["endFrame"] = Field("integer", "list and the exports: last frame to keep, inclusive; omit to run to the end."),
                    ["fps"] = Field("number", "The rate the reply's timecodes and the exported sheet count at, greater than zero "
                        + "and at most 1000; a fractional rate such as 23.976 is accepted. Defaults to the project's own rate; "
                        + "the exports need one of the two."),
                    ["outputPath"] = Field("string", "export_csv and export_markdown: absolute path to write. It must end in .csv "
                        + "for export_csv, or .md or .markdown for export_markdown; the folder is created and an existing file is "
                        + "replaced. Omit it to receive the sheet in the reply only."),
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
    public static bool IsTimelineNoteTool(string name) => name == TimelineNotesToolName;

    /// <summary>
    /// True when the call changes the document, so a host that loaded the package has to save it afterwards;
    /// listing and the exports only read the document and leave the package alone.
    /// </summary>
    public static bool TimelineNotesWritesTheProject(JsonObject arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        return arguments["operation"] is JsonValue value && value.TryGetValue(out string? operation)
            && operation is "add" or "resolve";
    }

    /// <summary>
    /// Runs one note operation against <paramref name="document"/> and answers with the MCP result envelope:
    /// the notes the call can see, their counts, the categories in use, the timeline facts and the sheet the
    /// export operation produced. <c>add</c> and <c>resolve</c> edit the in-memory document only — the caller
    /// validates and saves the snapshot — and a sheet is written only when <c>outputPath</c> is given.
    /// </summary>
    /// <exception cref="ArgumentException">The operation is unknown, a required argument is missing or
    /// malformed, the library refused the note, the filter or a locked marker layer, or <c>outputPath</c> is
    /// relative or has the wrong extension.</exception>
    /// <exception cref="InvalidOperationException">The review list is full or a text draft is open.</exception>
    public static async Task<JsonObject> CallTimelineNotesAsync(EditorDocument document, JsonObject arguments)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(arguments);

        string operation = ReadTimelineNoteString(arguments, "operation")
            ?? throw new ArgumentException("Pass an operation: " + string.Join(", ", TimelineNoteOperations) + ".");
        if (!TimelineNoteOperations.Contains(operation, StringComparer.Ordinal))
            throw new ArgumentException($"'{operation}' is not a timeline note operation; use "
                + string.Join(", ", TimelineNoteOperations) + ".");

        var timeline = document.Snapshot.Manifest.Timeline;
        double? fps = ReadTimelineNoteNumber(arguments, "fps");
        if (fps is { } requestedRate)
        {
            if (!double.IsFinite(requestedRate) || requestedRate <= 0 || requestedRate > 1_000)
                throw new ArgumentException("'fps' must be a finite rate greater than zero and at most 1000.");
        }
        else if (timeline is { FramesPerSecond: > 0 and <= 1_000 } withRate)
        {
            fps = withRate.FramesPerSecond;
        }

        bool readsTheList = operation is "list" or "export_csv" or "export_markdown";
        string? categoryFilter = readsTheList ? ReadTimelineNoteString(arguments, "category") : null;
        int? startFrame = readsTheList ? ReadTimelineNoteInteger(arguments, "startFrame") : null;
        int? endFrame = readsTheList ? ReadTimelineNoteInteger(arguments, "endFrame") : null;

        TimelineNoteItem? added = null;
        bool? resolved = null;
        if (operation == "add")
        {
            added = TimelineMarkerAndNoteLibrary.AddNote(
                document,
                ReadTimelineNoteInteger(arguments, "frame")
                    ?? throw new ArgumentException("add needs frame: the timeline frame the note hangs on."),
                ReadTimelineNoteString(arguments, "category")
                    ?? throw new ArgumentException("add needs category: one of "
                        + string.Join(", ", TimelineMarkerAndNoteLibrary.Categories) + "."),
                ReadTimelineNoteString(arguments, "title")
                    ?? throw new ArgumentException("add needs title: the one-line summary a review sheet prints."),
                ReadTimelineNoteString(arguments, "body"),
                ReadTimelineNoteString(arguments, "owner"));
        }
        else if (operation == "resolve")
        {
            string noteIdText = ReadTimelineNoteString(arguments, "noteId")
                ?? throw new ArgumentException("resolve needs noteId: the id the list returned for the note.");
            if (!Guid.TryParse(noteIdText, out var noteId))
                throw new ArgumentException($"'{noteIdText}' is not a note id.");
            resolved = TimelineMarkerAndNoteLibrary.ResolveNote(document, noteId,
                ReadTimelineNoteBoolean(arguments, "resolved") ?? true);
        }

        var notes = TimelineMarkerAndNoteLibrary.ListNotes(document.Snapshot, categoryFilter, startFrame, endFrame);
        int openCount = notes.Count(note => !note.Resolved);

        string? sheet = null;
        string? written = null;
        if (operation is "export_csv" or "export_markdown")
        {
            double rate = fps ?? throw new ArgumentException("Pass fps: the rate the sheet's timecodes are counted at. A "
                + "project whose timeline names its rate supplies it.");
            string documentText = operation == "export_csv"
                ? TimelineMarkerAndNoteLibrary.ExportNotesCsv(notes, rate)
                : TimelineMarkerAndNoteLibrary.ExportNotesMarkdown(notes, rate);
            sheet = documentText;
            if (ReadTimelineNoteString(arguments, "outputPath") is { } outputPath)
            {
                string[] allowed = operation == "export_csv" ? TimelineNoteCsvExtensions : TimelineNoteMarkdownExtensions;
                if (!Path.IsPathFullyQualified(outputPath))
                    throw new ArgumentException("'outputPath' must be an absolute path.");
                if (!allowed.Contains(Path.GetExtension(outputPath), StringComparer.OrdinalIgnoreCase))
                    throw new ArgumentException($"'outputPath' must end in {string.Join(", ", allowed)} for {operation}; "
                        + $"'{outputPath}' was given.");

                written = Path.GetFullPath(outputPath);
                if (Path.GetDirectoryName(written) is { Length: > 0 } directory) Directory.CreateDirectory(directory);
                await File.WriteAllTextAsync(written, documentText, new UTF8Encoding(false)).ConfigureAwait(false);
            }
        }

        var categoryCounts = new JsonObject();
        foreach (string category in TimelineMarkerAndNoteLibrary.Categories)
            categoryCounts[category] = notes.Count(note => string.Equals(note.Category, category, StringComparison.Ordinal));

        var reply = new JsonObject
        {
            ["tool"] = TimelineNotesToolName,
            ["operation"] = operation,
            ["timeline"] = new JsonObject
            {
                ["durationFrames"] = timeline?.DurationFrames,
                ["framesPerSecond"] = timeline?.FramesPerSecond,
            },
            ["fps"] = fps,
            ["filter"] = readsTheList
                ? new JsonObject
                {
                    ["category"] = categoryFilter is null ? null : TimelineMarkerAndNoteLibrary.NormalizeCategory(categoryFilter),
                    ["startFrame"] = startFrame,
                    ["endFrame"] = endFrame,
                }
                : null,
            ["noteCount"] = notes.Count,
            ["openCount"] = openCount,
            ["resolvedCount"] = notes.Count - openCount,
            ["notes"] = new JsonArray([.. notes.Select(note => (JsonNode?)TimelineNoteJson(note, fps))]),
            ["added"] = added is null ? null : TimelineNoteJson(added, fps),
            ["resolved"] = resolved,
            ["categories"] = categoryCounts,
            ["storage"] = new JsonObject
            {
                ["layer"] = TimelineMarkerAndNoteLibrary.MarkerLayerName,
                ["key"] = TimelineMarkerAndNoteLibrary.StorageKey,
                ["version"] = TimelineMarkerAndNoteLibrary.StorageVersion,
            },
            ["csv"] = operation == "export_csv" ? sheet : null,
            ["markdown"] = operation == "export_markdown" ? sheet : null,
            ["outputPath"] = written,
            ["fileSizeBytes"] = written is null ? null : new FileInfo(written).Length,
            ["note"] = TimelineNoteSummary(operation, notes, added, resolved, written),
        };
        return new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = reply.ToJsonString() }),
        };
    }

    /// <summary>One note in the shape a client reads: identity, frame, timecode, category, status and text.</summary>
    private static JsonObject TimelineNoteJson(TimelineNoteItem note, double? fps) => new()
    {
        ["id"] = note.Id.ToString("D").ToUpperInvariant(),
        ["frame"] = note.Frame,
        ["timecode"] = fps is { } rate ? TimelineMarkerAndNoteLibrary.FormatTimecode(note.Frame, rate) : null,
        ["category"] = note.Category,
        ["status"] = note.Resolved ? "Resolved" : "Open",
        ["resolved"] = note.Resolved,
        ["owner"] = note.Owner,
        ["title"] = note.Title,
        ["body"] = note.Body,
    };

    /// <summary>What the call did, in one sentence, including whether it wrote a sheet.</summary>
    private static string TimelineNoteSummary(string operation, IReadOnlyList<TimelineNoteItem> notes,
        TimelineNoteItem? added, bool? resolved, string? written)
    {
        int open = notes.Count(note => !note.Resolved);
        string addSummary = added is { } addedNote
            ? $"Added the note \"{addedNote.Title}\" on frame {addedNote.Frame}; the project now holds {notes.Count} "
                + $"notes ({open} open)."
            : $"The project holds {notes.Count} notes ({open} open).";
        string summary = operation switch
        {
            "add" => addSummary,
            "resolve" => resolved == true
                ? $"The note now has the status that was asked for; the project holds {notes.Count} notes ({open} open)."
                : "No note has that identity, so nothing was written.",
            "export_csv" => $"Exported {notes.Count} notes as an RFC 4180 CSV review sheet ({open} open).",
            "export_markdown" => $"Exported {notes.Count} notes as a Markdown review sheet ({open} open).",
            _ => $"The project holds {notes.Count} notes ({open} open, {notes.Count - open} resolved).",
        };
        if (written is not null)
            summary += " The sheet was written as UTF-8 without a byte-order mark; an existing file at that path was replaced.";
        else if (operation is "export_csv" or "export_markdown")
            summary += " The sheet is in the reply; no file was written.";
        return summary;
    }

    /// <summary>A string argument, trimmed; blank reads as absent so a client can leave a field empty.</summary>
    private static string? ReadTimelineNoteString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text))
            return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        throw new ArgumentException($"'{name}' must be a nonempty string.");
    }

    /// <summary>An integer argument, accepted as an int, a whole long or a whole number with no fraction.</summary>
    private static int? ReadTimelineNoteInteger(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value)
        {
            if (value.TryGetValue(out int number)) return number;
            if (value.TryGetValue(out long wide) && wide is >= int.MinValue and <= int.MaxValue) return (int)wide;
            if (value.TryGetValue(out double real) && double.IsFinite(real) && real == Math.Floor(real)
                && real >= int.MinValue && real <= int.MaxValue) return (int)real;
        }
        throw new ArgumentException($"'{name}' must be an integer.");
    }

    /// <summary>A rate arrives as a JSON number, which a client may send with or without a fraction part.</summary>
    private static double? ReadTimelineNoteNumber(JsonObject arguments, string name)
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

    /// <summary>A boolean argument; absent reads as absent so the caller's default applies.</summary>
    private static bool? ReadTimelineNoteBoolean(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out bool flag)) return flag;
        throw new ArgumentException($"'{name}' must be true or false.");
    }
}
