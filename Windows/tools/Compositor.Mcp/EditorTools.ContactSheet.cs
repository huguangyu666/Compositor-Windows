using System.Diagnostics;
using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_export_contact_sheet</c> tool: one call turns a saved project's timeline into a
/// review-quality contact sheet PNG (and, when asked, a PNG frame sequence) so an agent can check an
/// animation instead of describing it. Like <c>editor_export_video_hq</c> it runs inside this
/// server and needs no running editor: it reads the package opened with <c>open_project</c>,
/// renders the frames itself through <see cref="ContactSheetExporter"/> and writes only the outputs
/// it was asked for. No external encoder is probed, because PNG comes from the platform imaging
/// stack.
/// <para>
/// This file extends the <c>EditorTools</c> partial class <c>EditorTools.FilmLut.cs</c> also extends,
/// not the <c>Program</c> partial class the live-editor tools extend: registering it takes exactly
/// two lines in <c>Program.cs</c> —
/// <c>foreach (var tool in EditorTools.ContactSheetTools()) ((JsonArray)result["tools"]!).Add(tool);</c>
/// in <c>ToolsList</c>, and
/// <c>if (name == EditorTools.ContactSheetToolName) return await EditorTools.CallExportContactSheetAsync(arguments);</c>
/// before the <c>editor_</c> fallback in <c>CallToolAsync</c>, because that fallback expects a live
/// editor pipe and would otherwise report an unknown live tool.
/// </para>
/// </summary>
public static partial class EditorTools
{
    /// <summary>The MCP tool name a client calls.</summary>
    public const string ContactSheetToolName = "editor_export_contact_sheet";

    /// <summary>The sampling modes the tool advertises, in the order the schema lists them.</summary>
    private static readonly string[] ContactSheetSampleModes = ["even", "cuts"];

    /// <summary>
    /// The tool's schema. It is separate from <see cref="CallExportContactSheetAsync"/> so a server
    /// that keeps its catalog in another file can list the tool without duplicating the description.
    /// </summary>
    public static IEnumerable<JsonObject> ContactSheetTools()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };
        yield return new JsonObject
        {
            ["name"] = ContactSheetToolName,
            ["description"] = "Turn a saved .comp timeline into a storyboard acceptance contact sheet, in one call and without a running editor. "
                + "Frames are composited through the document's real renderer, evaluated on the animation timeline, fitted into their cells "
                + "without distorting the aspect ratio and matted onto black, so a reviewer sees what the export will show. "
                + "outputPath writes the sheet (default 4 columns by 3 rows of 320 x 180 cells, 1280 x 540 pixels); each cell's top-left "
                + "corner is stamped with the frame number (f000) over its timestamp (mm:ss.mmm) drawn with a built-in 3 x 5 pixel font, so "
                + "no font file is ever loaded. sampleMode=even spreads samples across the whole duration, first and last frame included; "
                + "sampleMode=cuts shows the first frame of every shot, thinned to the cell count when a project has more shots than cells, "
                + "and leaves unused cells black. sequenceDir additionally writes one PNG per timeline frame, half-open [startFrame, endFrame), "
                + "named frame_000123.png after the timeline frame so a file name and a badge name the same frame; maxSide writes a smaller "
                + "review proxy instead of the document's own size. The package is only read; only the output paths are written, and an "
                + "existing output file is replaced. No ffmpeg, no font and no network are needed.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["projectPath"] = Field("string", "Absolute .comp package folder — the path given to open_project. The package is only read."),
                    ["outputPath"] = Field("string", "Absolute .png path for the contact sheet. Its folder is created; an existing file there is replaced."),
                    ["sequenceDir"] = Field("string", "Absolute folder for one PNG per timeline frame, named frame_000123.png. Created when missing."),
                    ["startFrame"] = new JsonObject { ["type"] = "integer", ["minimum"] = 0, ["default"] = 0,
                        ["description"] = "First sequence frame, inclusive. Defaults to the head of the timeline." },
                    ["endFrame"] = new JsonObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = ProjectTimeline.MaxFrames,
                        ["description"] = "Sequence end frame, exclusive. Defaults to the timeline's duration, so a whole timeline exports by default." },
                    ["columns"] = new JsonObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = ContactSheetExporter.MaxCellsPerAxis, ["default"] = 4,
                        ["description"] = "Cells across the sheet." },
                    ["rows"] = new JsonObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = ContactSheetExporter.MaxCellsPerAxis, ["default"] = 3,
                        ["description"] = "Cells down the sheet." },
                    ["cellWidth"] = new JsonObject { ["type"] = "integer", ["minimum"] = ContactSheetExporter.MinCellSide, ["maximum"] = Limits.MaxSide, ["default"] = 320,
                        ["description"] = "Cell width in pixels; the sheet is columns x cellWidth wide." },
                    ["cellHeight"] = new JsonObject { ["type"] = "integer", ["minimum"] = ContactSheetExporter.MinCellSide, ["maximum"] = Limits.MaxSide, ["default"] = 180,
                        ["description"] = "Cell height in pixels; the sheet is rows x cellHeight tall." },
                    ["sampleCount"] = new JsonObject { ["type"] = "integer", ["minimum"] = 1,
                        ["maximum"] = ContactSheetExporter.MaxCellsPerAxis * ContactSheetExporter.MaxCellsPerAxis,
                        ["description"] = "Frames sampled onto the sheet, 1 through columns x rows. Defaults to every cell." },
                    ["stampFrameBadge"] = new JsonObject { ["type"] = "boolean", ["default"] = true,
                        ["description"] = "Stamp each cell's top-left corner with the frame number and its timestamp, using the built-in pixel font." },
                    ["sampleMode"] = new JsonObject { ["type"] = "string",
                        ["enum"] = new JsonArray(ContactSheetSampleModes.Select(mode => (JsonNode?)JsonValue.Create(mode)).ToArray()),
                        ["default"] = "even",
                        ["description"] = "even spaces the samples across the whole timeline; cuts shows the first frame of every shot, which is the "
                            + "checklist for a multi-shot storyboard. A project with no clips falls back to even." },
                    ["maxSide"] = new JsonObject { ["type"] = "integer", ["minimum"] = 0, ["maximum"] = Limits.MaxSide, ["default"] = 0,
                        ["description"] = "Sequence frames only: fit each frame's long edge to this many pixels without changing the aspect ratio; "
                            + "0 writes the document's own size." },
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
    /// Exports the sheet and/or the frame sequence. Every argument is checked before the package is
    /// read, and the exporter checks the sheet geometry again before rendering, so a refused call
    /// writes nothing at all. The reply describes exactly what landed on disk, including the frames
    /// each cell shows.
    /// </summary>
    /// <exception cref="ArgumentException">An argument is missing, malformed, or names a project without a timeline.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The frame range is empty or leaves the timeline.</exception>
    /// <exception cref="ProjectFormatException">The package cannot be read.</exception>
    /// <exception cref="IOException">An output file cannot be written.</exception>
    public static async Task<JsonObject> CallExportContactSheetAsync(JsonObject arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        string projectPath = ReadContactSheetString(arguments, "projectPath")
            ?? throw new ArgumentException("Pass projectPath: the absolute .comp folder to read.");
        string? outputPath = ReadContactSheetString(arguments, "outputPath");
        string? sequenceDir = ReadContactSheetString(arguments, "sequenceDir");
        if (outputPath is null && sequenceDir is null)
            throw new ArgumentException("Pass outputPath (the contact sheet .png), sequenceDir (one .png per timeline frame), or both.");
        if (!ProjectStore.IsProjectDirectory(projectPath))
            throw new ArgumentException($"{projectPath} is not a Compositor project folder (no manifest.json).");

        var options = new ContactSheetOptions
        {
            Columns = ReadContactSheetInteger(arguments, "columns", 4),
            Rows = ReadContactSheetInteger(arguments, "rows", 3),
            CellWidth = ReadContactSheetInteger(arguments, "cellWidth", 320),
            CellHeight = ReadContactSheetInteger(arguments, "cellHeight", 180),
            SampleCount = ReadContactSheetCount(arguments, "sampleCount"),
            StampFrameBadge = ReadContactSheetFlag(arguments, "stampFrameBadge", true),
            SampleMode = ReadContactSheetSampleMode(arguments, "sampleMode"),
        };
        ContactSheetExporter.Validate(options); // refuses a bad grid before the package is read
        int maxSide = ReadContactSheetInteger(arguments, "maxSide", 0);

        string folder = Path.GetFullPath(projectPath);
        var snapshot = await ProjectStore.LoadAsync(folder).ConfigureAwait(false);
        var timeline = snapshot.Manifest.Timeline
            ?? throw new ArgumentException($"{folder} has no timeline. Set animation duration and frame rate before exporting a contact sheet "
                + "or a frame sequence; a still image has no frames to sample.");
        var stopwatch = Stopwatch.StartNew();
        var frames = ContactSheetExporter.SampleFrames(snapshot, options);

        JsonObject? sheet = null;
        if (outputPath is not null)
        {
            string written = await ContactSheetExporter.ExportContactSheetPngAsync(snapshot, outputPath, options).ConfigureAwait(false);
            sheet = new JsonObject
            {
                ["outputPath"] = written,
                ["width"] = options.SheetWidth,
                ["height"] = options.SheetHeight,
                ["columns"] = options.Columns,
                ["rows"] = options.Rows,
                ["cellWidth"] = options.CellWidth,
                ["cellHeight"] = options.CellHeight,
                ["sampleCount"] = options.EffectiveSampleCount,
                ["sampledFrames"] = frames.Count,
                ["frames"] = new JsonArray(frames.Select(frame => (JsonNode?)JsonValue.Create(frame)).ToArray()),
                ["sampleMode"] = options.SampleMode == ContactSheetSampleMode.CutFrames ? "cuts" : "even",
                ["stampFrameBadge"] = options.StampFrameBadge,
                ["fileSizeBytes"] = new FileInfo(written).Length,
            };
        }

        JsonObject? sequence = null;
        if (sequenceDir is not null)
        {
            int startFrame = ReadContactSheetInteger(arguments, "startFrame", 0);
            int endFrame = ReadContactSheetInteger(arguments, "endFrame", timeline.DurationFrames);
            var paths = await ContactSheetExporter.ExportPngSequenceAsync(snapshot, sequenceDir, startFrame, endFrame, maxSide,
                new SequenceConsoleProgress(), CancellationToken.None).ConfigureAwait(false);
            sequence = new JsonObject
            {
                ["outputDir"] = Path.GetFullPath(sequenceDir),
                ["startFrame"] = startFrame,
                ["endFrame"] = endFrame,
                ["frames"] = paths.Count,
                ["firstFile"] = paths.Count > 0 ? Path.GetFileName(paths[0]) : null,
                ["lastFile"] = paths.Count > 0 ? Path.GetFileName(paths[^1]) : null,
                ["maxSide"] = maxSide,
                ["fileSizeBytes"] = paths.Sum(path => new FileInfo(path).Length),
            };
        }

        stopwatch.Stop();
        var result = new JsonObject
        {
            ["tool"] = ContactSheetToolName,
            ["projectPath"] = folder,
            ["canvas"] = new JsonObject
            {
                ["width"] = snapshot.Manifest.Width,
                ["height"] = snapshot.Manifest.Height,
                ["durationFrames"] = timeline.DurationFrames,
                ["framesPerSecond"] = timeline.FramesPerSecond,
            },
            ["sheet"] = sheet,
            ["sequence"] = sequence,
            ["elapsedSeconds"] = Math.Round(stopwatch.Elapsed.TotalSeconds, 3),
            ["note"] = "Read the package and wrote only the requested outputs. The sheet's badges name the timeline frame each cell sampled.",
        };
        return new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = result.ToJsonString() }),
        };
    }

    /// <summary>
    /// Throttled progress on stderr, the way the whole-timeline video export reports: a long shot
    /// list stays visible in the server log without one line per frame, and the final frame's report
    /// is the only line that says the sequence is complete.
    /// </summary>
    private sealed class SequenceConsoleProgress : IProgress<ContactSheetProgress>
    {
        private int reported;

        public void Report(ContactSheetProgress value)
        {
            if (value.Stage != ContactSheetExporter.StageSequence) return;
            if (value.FramesCompleted != value.TotalFrames && value.FramesCompleted % 25 != 0) return;
            if (value.FramesCompleted == reported) return;
            reported = value.FramesCompleted;
            Console.Error.WriteLine($"contact sheet sequence: {value.FramesCompleted}/{value.TotalFrames} frames ({value.Fraction:P0})");
        }
    }

    private static string? ReadContactSheetString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text)) return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        throw new ArgumentException($"'{name}' must be a nonempty string.");
    }

    private static int ReadContactSheetInteger(JsonObject arguments, string name, int fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value)
        {
            if (value.TryGetValue(out int integer)) return integer;
            // Clients sometimes serialize a whole number as 320.0; accept it when it is integral.
            if (value.TryGetValue(out double number) && double.IsFinite(number) && Math.Abs(number - Math.Round(number)) < 1e-9)
                return (int)Math.Round(number);
        }
        throw new ArgumentException($"'{name}' must be an integer.");
    }

    /// <summary>The sample count, kept null when it is absent so the grid's own cell count decides.</summary>
    private static int? ReadContactSheetCount(JsonObject arguments, string name) =>
        arguments[name] is null ? null : ReadContactSheetInteger(arguments, name, 0);

    private static bool ReadContactSheetFlag(JsonObject arguments, string name, bool fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out bool flag)) return flag;
        throw new ArgumentException($"'{name}' must be a boolean.");
    }

    private static ContactSheetSampleMode ReadContactSheetSampleMode(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return ContactSheetSampleMode.Even;
        if (node is not JsonValue value || !value.TryGetValue(out string? text))
            throw new ArgumentException($"'{name}' must be a string.");
        return text.Trim().ToLowerInvariant() switch
        {
            "" or "even" => ContactSheetSampleMode.Even,
            "cuts" or "cut" or "cutframes" => ContactSheetSampleMode.CutFrames,
            _ => throw new ArgumentException($"'{name}' must be even or cuts; '{text}' was requested."),
        };
    }
}
