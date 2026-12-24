using System.Globalization;
using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_batch_render</c> tool: an ordered render queue over saved <c>.comp</c> packages that lives
/// for as long as this server session does, so an agent can enqueue several exports — different frame
/// ranges, different resolution proxies, PNG sequences, contact sheets — look at them together, dry-run the
/// whole batch, and then render it in one go. Like <c>editor_export_contact_sheet</c> it needs no running
/// editor: it reads the packages itself through <see cref="ProjectStore"/> and renders through
/// <see cref="BatchRenderQueueService"/>, which composites frames with the document's real renderer. The
/// queue is server state, not project state: nothing here writes a manifest or changes the editor's document.
/// <para>
/// This file extends the <c>EditorTools</c> partial class <c>EditorTools.ContactSheet.cs</c> also extends,
/// not the <c>Program</c> partial class the live-editor tools extend: registering it takes exactly two lines
/// in <c>Program.cs</c> —
/// <c>foreach (var tool in EditorTools.BatchRenderTools()) ((JsonArray)result["tools"]!).Add(tool);</c> in
/// <c>ToolsList</c>, and
/// <c>if (name == EditorTools.BatchRenderToolName) return await EditorTools.CallBatchRenderAsync(arguments);</c>
/// before the <c>editor_</c> fallback in <c>CallToolAsync</c>, because that fallback hands an <c>editor_</c>
/// name to a live editor pipe and would otherwise report an unknown live tool.
/// </para>
/// </summary>
public static partial class EditorTools
{
    /// <summary>The MCP tool name a client calls.</summary>
    public const string BatchRenderToolName = "editor_batch_render";

    /// <summary>The actions the tool advertises, in the order the schema lists them.</summary>
    private static readonly string[] BatchRenderActions = ["enqueue", "list", "validate", "clear", "run_dry", "run"];

    /// <summary>The formats the tool advertises, spelled the way the schema's enum is.</summary>
    private static readonly string[] BatchRenderFormats = ["png_sequence", "contact_sheet", "mp4"];

    /// <summary>The sampling modes a contact sheet job can ask for.</summary>
    private static readonly string[] BatchRenderSampleModes = ["even", "cuts"];

    /// <summary>Jobs one call may enqueue, so a single request cannot flood the queue.</summary>
    private const int MaxJobsPerCall = 64;

    /// <summary>
    /// The queue this session renders from. It is server state: it survives between calls and is dropped when
    /// the server exits, which is what lets an agent enqueue, inspect and then run in separate requests.
    /// </summary>
    private static readonly BatchRenderQueueService BatchQueue = new();

    /// <summary>
    /// The tool's schema. It is separate from <see cref="CallBatchRenderAsync"/> so a server that keeps its
    /// catalog in another file can list the tool without duplicating the description.
    /// </summary>
    public static IEnumerable<JsonObject> BatchRenderTools()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };
        static JsonObject Choice(string[] values) => new() { ["type"] = "string", ["enum"] = new JsonArray(values.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray()) };

        var job = new JsonObject
        {
            ["type"] = "object",
            ["description"] = "One queued render: which project, which frames, at what size, in what format, to which path.",
            ["properties"] = new JsonObject
            {
                ["name"] = Field("string", "Optional display name, at most 200 characters. Defaults to the output path's last segment."),
                ["projectPath"] = Field("string", "Absolute .comp package folder to render. The package is only read. Defaults to the call's projectPath."),
                ["outputPath"] = Field("string", "Absolute destination. png_sequence writes one PNG per frame into this folder; contact_sheet and mp4 write this file. Its folder is created when missing."),
                ["format"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray(BatchRenderFormats.Select(format => (JsonNode?)JsonValue.Create(format)).ToArray()),
                    ["default"] = "png_sequence",
                    ["description"] = "What the job writes. contact_sheet lays the sampled frames out in a grid; mp4 needs a custom executor, because the built-in queue renders PNG frames and sheets." },
                ["startFrame"] = new JsonObject { ["type"] = "integer", ["minimum"] = 0, ["default"] = 0,
                    ["description"] = "First timeline frame rendered, inclusive." },
                ["endFrame"] = new JsonObject { ["type"] = "integer", ["minimum"] = 0, ["default"] = 0,
                    ["description"] = "First timeline frame after the job, exclusive. 0 renders the whole timeline." },
                ["resolutionScale"] = new JsonObject { ["type"] = "number", ["exclusiveMinimum"] = 0, ["maximum"] = 1, ["default"] = 1,
                    ["description"] = "Size multiplier over the document's own pixels: 1 renders full size, 0.5 writes a half-size review proxy." },
                ["columns"] = new JsonObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = ContactSheetExporter.MaxCellsPerAxis, ["default"] = 4,
                    ["description"] = "contact_sheet: cells across the sheet." },
                ["rows"] = new JsonObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = ContactSheetExporter.MaxCellsPerAxis, ["default"] = 3,
                    ["description"] = "contact_sheet: cells down the sheet." },
                ["cellWidth"] = new JsonObject { ["type"] = "integer", ["minimum"] = ContactSheetExporter.MinCellSide, ["maximum"] = Limits.MaxSide, ["default"] = 320,
                    ["description"] = "contact_sheet: cell width in pixels, scaled by resolutionScale." },
                ["cellHeight"] = new JsonObject { ["type"] = "integer", ["minimum"] = ContactSheetExporter.MinCellSide, ["maximum"] = Limits.MaxSide, ["default"] = 180,
                    ["description"] = "contact_sheet: cell height in pixels, scaled by resolutionScale." },
                ["sampleCount"] = new JsonObject { ["type"] = "integer", ["minimum"] = 1,
                    ["maximum"] = ContactSheetExporter.MaxCellsPerAxis * ContactSheetExporter.MaxCellsPerAxis,
                    ["description"] = "contact_sheet: frames sampled onto the sheet, 1 through columns x rows. Defaults to every cell." },
                ["stampFrameBadge"] = new JsonObject { ["type"] = "boolean", ["default"] = true,
                    ["description"] = "contact_sheet: stamp each cell with its frame number and timestamp, drawn with the built-in pixel font." },
                ["sampleMode"] = new JsonObject { ["type"] = "string",
                    ["enum"] = new JsonArray(BatchRenderSampleModes.Select(mode => (JsonNode?)JsonValue.Create(mode)).ToArray()),
                    ["default"] = "even",
                    ["description"] = "contact_sheet: even spreads samples across the timeline; cuts shows the first frame of every shot." },
            },
            ["required"] = new JsonArray("outputPath"),
            ["additionalProperties"] = false,
        };

        yield return new JsonObject
        {
            ["name"] = BatchRenderToolName,
            ["description"] = "Queue and render several exports of saved .comp packages in one ordered batch, without a running editor. "
                + "enqueue adds png_sequence, contact_sheet or mp4 jobs with their own project, frame range (half-open, endFrame 0 renders the whole "
                + "timeline) and resolutionScale; list reports the queue and every job's status; validate is the dry run of the whole queue and returns "
                + "each job's problems with its output path, frame range and project readability; clear empties the queue; run_dry plans every job "
                + "without rendering a frame, naming what each would write; run renders the queue one job at a time, in enqueue order. "
                + "A job that fails is recorded as failed and the queue carries on with the next one, so one bad render never costs the batch. "
                + "PNG sequences and contact sheets are built in and need no ffmpeg, font or network, because frames are composited by the document's "
                + "own renderer and encoded by the platform imaging stack; mp4 jobs are refused by the built-in executor and name editor_export_video_hq "
                + "instead. The queue is this server session's, not the project's: every package is only read, and the only writes are the output paths "
                + "the jobs name, where an existing file is replaced. Long render: expect seconds per job.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["action"] = Choice(BatchRenderActions),
                    ["projectPath"] = Field("string", "Absolute .comp folder every job defaults to. A job's own projectPath overrides it."),
                    ["jobs"] = new JsonObject { ["type"] = "array", ["minItems"] = 1, ["maxItems"] = MaxJobsPerCall,
                        ["description"] = "enqueue: the jobs to append, in the order they should render.", ["items"] = job },
                    ["job"] = job.DeepClone(),
                },
                ["required"] = new JsonArray("action"),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = false, ["destructiveHint"] = false, ["idempotentHint"] = false, ["openWorldHint"] = false,
            },
        };
    }

    /// <summary>
    /// Runs one action against this session's queue. Every argument is checked before a job is created, so a
    /// refused call leaves the queue exactly as it was; a job that cannot render is a job that failed, not a
    /// call that failed, and only the run reports it.
    /// </summary>
    /// <exception cref="ArgumentException">The action is unknown, or a job is missing or malformed.</exception>
    public static async Task<JsonObject> CallBatchRenderAsync(JsonObject arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        string action = ReadBatchRenderAction(arguments);
        switch (action)
        {
            case "enqueue":
                return Reply(action, EnqueueJobs(arguments));
            case "list":
                return Reply(action, new JsonObject
                {
                    ["queue"] = QueueJson(),
                    ["jobs"] = JobsJson(),
                    ["note"] = BatchQueue.Count == 0
                        ? "The queue is empty. Pass action=enqueue with jobs to add renders."
                        : "Statuses are this server session's; the packages are only read.",
                });
            case "validate":
                return Reply(action, ValidationJson());
            case "clear":
            {
                int removed = BatchQueue.Clear();
                return Reply(action, new JsonObject
                {
                    ["removed"] = removed,
                    ["queue"] = QueueJson(),
                    ["note"] = removed == 0 ? "The queue was already empty." : "Cleared every job that was not running.",
                });
            }
            case "run_dry":
            {
                var summary = await BatchQueue.DryRunAsync(new QueueConsoleProgress()).ConfigureAwait(false);
                return Reply(action, SummaryJson(summary));
            }
            case "run":
            {
                var summary = await BatchQueue.ExecuteAllAsync(progress: new QueueConsoleProgress()).ConfigureAwait(false);
                return Reply(action, SummaryJson(summary));
            }
            default:
                throw new ArgumentException($"'{action}' is not one of {string.Join(", ", BatchRenderActions)}.", nameof(arguments));
        }
    }

    /// <summary>Wraps an action's report in the tool result envelope, naming the tool and the action that ran.</summary>
    private static JsonObject Reply(string action, JsonObject report)
    {
        report["tool"] = BatchRenderToolName;
        report["action"] = action;
        return new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = report.ToJsonString() }),
        };
    }

    /// <summary>Appends every job of the call and reports the identities the queue assigned, in queue order.</summary>
    private static JsonObject EnqueueJobs(JsonObject arguments)
    {
        string? sharedProject = ReadBatchRenderString(arguments, "projectPath");
        var queued = new JsonArray();
        foreach (var node in JobNodes(arguments))
        {
            var spec = ReadBatchRenderSpec(node, sharedProject);
            BatchQueue.Enqueue(spec);
            queued.Add(new JsonObject
            {
                ["jobId"] = JobId(spec.JobId),
                ["name"] = spec.DisplayName,
                ["format"] = FormatName(spec.Format),
                ["projectPath"] = spec.ProjectPath,
                ["outputPath"] = spec.OutputPath,
                ["startFrame"] = spec.StartFrame,
                ["endFrame"] = spec.EndFrame,
                ["wholeTimeline"] = spec.EndFrame == 0,
                ["resolutionScale"] = spec.ResolutionScale,
                ["status"] = StatusName(BatchRenderJobStatus.Queued),
            });
        }
        return new JsonObject
        {
            ["enqueued"] = queued.Count,
            ["jobs"] = queued,
            ["queue"] = QueueJson(),
            ["note"] = "Call action=validate for the dry run of the whole queue, action=run_dry to plan it, or action=run to render it.",
        };
    }

    /// <summary>The job objects of the call: the <c>jobs</c> array, or the single <c>job</c> it may carry instead.</summary>
    private static IReadOnlyList<JsonObject> JobNodes(JsonObject arguments)
    {
        if (arguments["jobs"] is { } jobsNode)
        {
            if (jobsNode is not JsonArray jobs)
                throw new ArgumentException("'jobs' must be an array of render jobs.");
            if (jobs.Count is < 1 or > MaxJobsPerCall)
                throw new ArgumentException($"'jobs' must hold between 1 and {MaxJobsPerCall} render jobs; {jobs.Count} were passed.");
            var nodes = new List<JsonObject>(jobs.Count);
            foreach (var node in jobs)
                nodes.Add(node as JsonObject ?? throw new ArgumentException("Every entry of 'jobs' must be an object."));
            return nodes;
        }
        if (arguments["job"] is { } jobNode)
            return [jobNode as JsonObject ?? throw new ArgumentException("'job' must be an object.")];
        throw new ArgumentException("Pass 'jobs' (an array of render jobs) or 'job' (one render job) with action=enqueue.");
    }

    /// <summary>
    /// One job's spec. A job that cannot even name a project or an output is refused here, before it joins the
    /// queue: everything a dry run can find — a path that is not absolute, a frame range past the end of the
    /// timeline, an unreadable project — is left to the queue so it is reported per job rather than failing
    /// the whole request.
    /// </summary>
    private static BatchRenderJobSpec ReadBatchRenderSpec(JsonObject node, string? sharedProject)
    {
        string outputPath = ReadBatchRenderString(node, "outputPath")
            ?? throw new ArgumentException("Every job needs an outputPath: the absolute folder a PNG sequence writes into, or the file a contact sheet or MP4 writes.");
        string projectPath = ReadBatchRenderString(node, "projectPath") ?? sharedProject
            ?? throw new ArgumentException($"Job '{outputPath}' needs a projectPath: pass one on each job or once for the whole call.");
        return new BatchRenderJobSpec
        {
            JobId = Guid.NewGuid(),
            Name = ReadBatchRenderString(node, "name") ?? "",
            ProjectPath = projectPath,
            OutputPath = outputPath,
            Format = ReadBatchRenderFormat(node, "format"),
            StartFrame = ReadBatchRenderInteger(node, "startFrame", 0),
            EndFrame = ReadBatchRenderInteger(node, "endFrame", 0),
            ResolutionScale = ReadBatchRenderNumber(node, "resolutionScale", 1),
            ContactSheet = new ContactSheetOptions
            {
                Columns = ReadBatchRenderInteger(node, "columns", 4),
                Rows = ReadBatchRenderInteger(node, "rows", 3),
                CellWidth = ReadBatchRenderInteger(node, "cellWidth", 320),
                CellHeight = ReadBatchRenderInteger(node, "cellHeight", 180),
                SampleCount = node["sampleCount"] is null ? null : ReadBatchRenderInteger(node, "sampleCount", 0),
                StampFrameBadge = ReadBatchRenderFlag(node, "stampFrameBadge", true),
                SampleMode = ReadBatchRenderSampleMode(node, "sampleMode"),
            },
        };
    }

    /// <summary>The queue's own counts, the shape every action's report carries.</summary>
    private static JsonObject QueueJson()
    {
        var jobs = BatchQueue.GetJobs();
        return new JsonObject
        {
            ["total"] = jobs.Count,
            ["queued"] = jobs.Count(job => job.Status == BatchRenderJobStatus.Queued),
            ["running"] = jobs.Count(job => job.Status == BatchRenderJobStatus.Running),
            ["completed"] = jobs.Count(job => job.Status == BatchRenderJobStatus.Completed),
            ["failed"] = jobs.Count(job => job.Status == BatchRenderJobStatus.Failed),
            ["canceled"] = jobs.Count(job => job.Status == BatchRenderJobStatus.Canceled),
        };
    }

    /// <summary>Every queued job, in enqueue order, with the result of its last run when it has one.</summary>
    private static JsonArray JobsJson()
    {
        var jobs = new JsonArray();
        foreach (var job in BatchQueue.GetJobs())
        {
            var report = new JsonObject
            {
                ["jobId"] = JobId(job.JobId),
                ["name"] = job.Name,
                ["format"] = FormatName(job.Spec.Format),
                ["projectPath"] = job.Spec.ProjectPath,
                ["outputPath"] = job.Spec.OutputPath,
                ["startFrame"] = job.Spec.StartFrame,
                ["endFrame"] = job.Spec.EndFrame,
                ["wholeTimeline"] = job.Spec.EndFrame == 0,
                ["resolutionScale"] = job.Spec.ResolutionScale,
                ["status"] = StatusName(job.Status),
            };
            if (job.Result is { } result)
            {
                report["frames"] = result.Frames;
                report["fileSizeBytes"] = result.FileSizeBytes;
                report["dryRun"] = result.DryRun;
                if (result.Error is { } error) report["error"] = error;
            }
            jobs.Add(report);
        }
        return jobs;
    }

    /// <summary>The dry run of the whole queue: whether every job can run, and each job's own problems.</summary>
    private static JsonObject ValidationJson()
    {
        var validation = BatchQueue.ValidateQueue();
        var jobs = new JsonArray();
        foreach (var job in validation.Jobs)
        {
            jobs.Add(new JsonObject
            {
                ["jobId"] = JobId(job.JobId),
                ["name"] = job.Name,
                ["format"] = FormatName(job.Spec.Format),
                ["outputPath"] = job.Spec.OutputPath,
                ["startFrame"] = job.Spec.StartFrame,
                ["endFrame"] = job.Spec.EndFrame,
                ["valid"] = job.IsValid,
                ["issues"] = new JsonArray(job.Issues.Select(issue => (JsonNode?)JsonValue.Create(issue)).ToArray()),
            });
        }
        return new JsonObject
        {
            ["valid"] = validation.IsValid,
            ["jobCount"] = validation.TotalJobs,
            ["invalidJobs"] = validation.InvalidJobs,
            ["issueCount"] = validation.IssueCount,
            ["jobs"] = jobs,
            ["note"] = validation.TotalJobs == 0
                ? "The queue is empty; nothing to validate."
                : "Checked output paths, frame ranges and project readability. Nothing was rendered or written; use action=run_dry to plan the work.",
        };
    }

    /// <summary>What a run did, job by job, with the totals and the queue it left behind.</summary>
    private static JsonObject SummaryJson(BatchRenderQueueSummary summary)
    {
        var results = new JsonArray();
        foreach (var result in summary.Results)
        {
            var report = new JsonObject
            {
                ["jobId"] = JobId(result.JobId),
                ["name"] = result.Name,
                ["format"] = FormatName(result.Format),
                ["status"] = StatusName(result.Status),
                ["outputPath"] = result.OutputPath,
                ["frames"] = result.Frames,
                ["fileSizeBytes"] = result.FileSizeBytes,
                ["dryRun"] = result.DryRun,
                ["elapsedSeconds"] = Math.Round(result.Elapsed.TotalSeconds, 3),
            };
            if (result.Error is { } error) report["error"] = error;
            results.Add(report);
        }
        return new JsonObject
        {
            ["succeeded"] = summary.Succeeded,
            ["dryRun"] = summary.DryRun,
            ["canceled"] = summary.WasCanceled,
            ["jobCount"] = summary.TotalJobs,
            ["completed"] = summary.CompletedCount,
            ["failed"] = summary.FailedCount,
            ["canceledJobs"] = summary.CanceledCount,
            ["frames"] = summary.FramesRendered,
            ["fileSizeBytes"] = summary.FileSizeBytes,
            ["elapsedSeconds"] = Math.Round(summary.Elapsed.TotalSeconds, 3),
            ["results"] = results,
            ["queue"] = QueueJson(),
            ["note"] = summary.TotalJobs == 0
                ? "The queue is empty; nothing ran."
                : "Jobs ran in queue order. A failed job did not stop the ones behind it.",
        };
    }

    /// <summary>
    /// Throttled progress on stderr, the way the contact sheet and video exports report: a batch stays visible
    /// in the server log without a line per frame, and each job's start and finish are always printed.
    /// </summary>
    private sealed class QueueConsoleProgress : IProgress<BatchRenderProgress>
    {
        private int reportedFrames;

        public void Report(BatchRenderProgress value)
        {
            if (value.Stage == BatchRenderQueueService.StageRendering)
            {
                if (value.JobFramesCompleted != value.JobTotalFrames && value.JobFramesCompleted % 25 != 0) return;
                if (value.JobFramesCompleted == reportedFrames) return;
                reportedFrames = value.JobFramesCompleted;
                Console.Error.WriteLine($"batch render {value.Name}: {value.JobFramesCompleted}/{value.JobTotalFrames} frames ({value.JobFraction:P0})");
                return;
            }
            reportedFrames = 0;
            // A job that starts is reported by its one-based position in the queue, a job that ends by how many
            // have ended, so neither line ever claims more jobs than the run has.
            int position = value.Stage == BatchRenderQueueService.StageStarted ? value.JobsCompleted + 1 : value.JobsCompleted;
            Console.Error.WriteLine($"batch render {position}/{value.TotalJobs} {value.Stage}: {value.Name}");
        }
    }

    /// <summary>The stable text a job is referred to by: a hyphenated lowercase GUID, the way the editor names layers.</summary>
    private static string JobId(Guid jobId) => jobId.ToString("D", CultureInfo.InvariantCulture);

    private static string StatusName(BatchRenderJobStatus status) => status switch
    {
        BatchRenderJobStatus.Queued => "queued",
        BatchRenderJobStatus.Running => "running",
        BatchRenderJobStatus.Completed => "completed",
        BatchRenderJobStatus.Failed => "failed",
        BatchRenderJobStatus.Canceled => "canceled",
        _ => status.ToString().ToLowerInvariant(),
    };

    private static string FormatName(BatchRenderOutputFormat format) => format switch
    {
        BatchRenderOutputFormat.PngSequence => "png_sequence",
        BatchRenderOutputFormat.ContactSheet => "contact_sheet",
        BatchRenderOutputFormat.Mp4 => "mp4",
        _ => format.ToString().ToLowerInvariant(),
    };

    /// <summary>The action to run; <c>list</c> when the caller names none, which reads without writing anything.</summary>
    private static string ReadBatchRenderAction(JsonObject arguments)
    {
        string? text = ReadBatchRenderString(arguments, "action");
        if (text is null) return "list";
        string action = text.ToLowerInvariant();
        return BatchRenderActions.Contains(action)
            ? action
            : throw new ArgumentException($"'action' must be one of {string.Join(", ", BatchRenderActions)}; '{text}' was requested.");
    }

    private static BatchRenderOutputFormat ReadBatchRenderFormat(JsonObject arguments, string name)
    {
        string? text = ReadBatchRenderString(arguments, name);
        if (text is null) return BatchRenderOutputFormat.PngSequence;
        return text.ToLowerInvariant() switch
        {
            "png_sequence" or "pngsequence" or "png" or "sequence" => BatchRenderOutputFormat.PngSequence,
            "contact_sheet" or "contactsheet" or "sheet" => BatchRenderOutputFormat.ContactSheet,
            "mp4" or "video" => BatchRenderOutputFormat.Mp4,
            _ => throw new ArgumentException($"'{name}' must be one of {string.Join(", ", BatchRenderFormats)}; '{text}' was requested."),
        };
    }

    private static ContactSheetSampleMode ReadBatchRenderSampleMode(JsonObject arguments, string name)
    {
        string? text = ReadBatchRenderString(arguments, name);
        if (text is null) return ContactSheetSampleMode.Even;
        return text.ToLowerInvariant() switch
        {
            "" or "even" => ContactSheetSampleMode.Even,
            "cuts" or "cut" or "cutframes" => ContactSheetSampleMode.CutFrames,
            _ => throw new ArgumentException($"'{name}' must be even or cuts; '{text}' was requested."),
        };
    }

    private static string? ReadBatchRenderString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text)) return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        throw new ArgumentException($"'{name}' must be a nonempty string.");
    }

    private static int ReadBatchRenderInteger(JsonObject arguments, string name, int fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value)
        {
            if (value.TryGetValue(out int integer)) return integer;
            // Clients sometimes serialize a whole number as 120.0; accept it when it is integral.
            if (value.TryGetValue(out double number) && double.IsFinite(number) && Math.Abs(number - Math.Round(number)) < 1e-9)
                return (int)Math.Round(number);
        }
        throw new ArgumentException($"'{name}' must be an integer.");
    }

    private static double ReadBatchRenderNumber(JsonObject arguments, string name, double fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value)
        {
            if (value.TryGetValue(out double number)) return number;
            if (value.TryGetValue(out int integer)) return integer;
        }
        throw new ArgumentException($"'{name}' must be a number.");
    }

    private static bool ReadBatchRenderFlag(JsonObject arguments, string name, bool fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out bool flag)) return flag;
        throw new ArgumentException($"'{name}' must be a boolean.");
    }
}
