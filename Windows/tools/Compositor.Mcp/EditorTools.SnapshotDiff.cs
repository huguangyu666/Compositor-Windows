using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_snapshot_diff</c> tool: a precise structural diff between two states of a
/// <c>.comp</c> project, with no running editor needed. <c>compare</c> reads two package folders and
/// diffs their manifests directly; <c>capture_baseline</c> remembers one package's manifest in this
/// server under a stable id, and <c>diff_against_baseline</c> diffs a package against that memory.
/// <see cref="TimelineSnapshotDiffLibrary"/> does the comparison — canvas size, resolution, color
/// space, frame rate, duration, every layer added, removed or modified, the exact fields that moved,
/// and how many keyframes and effect kinds were touched — and this tool returns both the structured
/// report (so a client can keep working without parsing prose) and its human-readable summary.
/// <para>
/// Only <c>manifest.json</c> is read: no PNG is decoded and no package is written, so a diff of a
/// large project is cheap, and the baseline it keeps is the manifest text rather than a second copy
/// of the decoded pixels.
/// </para>
/// <para>
/// This file extends the <c>EditorTools</c> partial class the other self-contained tool files extend
/// (<c>EditorTools.Edl.cs</c>, <c>EditorTools.TimelineRetime.cs</c>), not the live-editor
/// <c>Program</c> tools: registering it takes exactly two lines in <c>Program.cs</c> —
/// <c>foreach (var tool in EditorTools.SnapshotDiffTools()) ((JsonArray)result["tools"]!).Add(tool);</c>
/// in <c>ToolsList</c>, and
/// <c>if (name == EditorTools.SnapshotDiffToolName) return await EditorTools.CallSnapshotDiffAsync(arguments);</c>
/// before the <c>editor_</c> fallback in <c>CallToolAsync</c>, because that fallback expects a live
/// editor pipe and would otherwise report an unknown live tool.
/// </para>
/// </summary>
public static partial class EditorTools
{
    /// <summary>The MCP tool name a client calls.</summary>
    public const string SnapshotDiffToolName = "editor_snapshot_diff";

    /// <summary>The operations the tool advertises, in the order the schema lists them.</summary>
    private static readonly string[] SnapshotDiffOperations =
        ["compare", "capture_baseline", "diff_against_baseline", "clear_baseline"];

    /// <summary>The baseline stores a manifest, not a snapshot: one project's manifest is at most a few
    /// megabytes, while its decoded surfaces can be gigabytes.</summary>
    private static readonly Dictionary<string, string> SnapshotDiffBaselines = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>How many baselines one server keeps before it asks a client to clear some.</summary>
    private const int SnapshotDiffBaselineLimit = 32;

    private static readonly object SnapshotDiffBaselinesLock = new();

    /// <summary>
    /// The tool's schema, kept apart from <see cref="CallSnapshotDiffAsync"/> so a catalog in another
    /// file can list the tool without repeating the description.
    /// </summary>
    public static IEnumerable<JsonObject> SnapshotDiffTools()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };

        yield return new JsonObject
        {
            ["name"] = SnapshotDiffToolName,
            ["description"] = "Diff two states of a saved .comp project in one call, with no running editor: operation=compare reads "
                + "beforePath and afterPath and reports every structural difference between them, while capture_baseline remembers one "
                + "project's manifest in this server and diff_against_baseline compares a package against it — the workflow for asking "
                + "'what did my last operation actually change?' without keeping a copy of the project on disk. The comparison keys "
                + "layers by UUID, so a renamed layer is still the same layer and a reordered stack is not a change, and it reports the "
                + "canvas size, resolution, color space, frame rate, duration and loop flag; every layer added, removed or modified; and "
                + "on a modified layer the exact fields that moved — name, visibility, opacity, blend mode, parent, grouping, image and "
                + "mask asset names, mask settings, transform, clip window, adjustment, text, shape, web scene, motion effects and pin "
                + "rig — plus each keyframe added, removed or edited and each effect kind added, removed or edited. Complex values are "
                + "compared through their own manifest JSON, so the reply names the property (<adjustment.brightness>, <text.fontSize>, "
                + "<effects.stroke>) instead of handing back two opaque blobs. Every call returns both the structured report and a "
                + "Markdown or plain-text summary of it. Only manifest.json is read, no PNG is decoded and nothing is written; baselines "
                + "live in this server's memory and are dropped when it exits.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["operation"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray(SnapshotDiffOperations.Select(operation => (JsonNode?)JsonValue.Create(operation)).ToArray()),
                        ["description"] = "compare diffs beforePath against afterPath. capture_baseline stores projectPath's manifest, "
                            + "diff_against_baseline diffs projectPath against a stored one, and clear_baseline forgets one.",
                    },
                    ["projectPath"] = Field("string",
                        "capture_baseline, diff_against_baseline and clear_baseline: absolute .comp package folder (the folder holding "
                            + "manifest.json). Also the default baseline id."),
                    ["beforePath"] = Field("string",
                        "compare: absolute .comp folder holding the earlier state, for example the package before an edit or the "
                            + "document you exported a copy of."),
                    ["afterPath"] = Field("string",
                        "compare: absolute .comp folder holding the later state, for example the package after an edit."),
                    ["baselineId"] = Field("string",
                        "capture_baseline, diff_against_baseline and clear_baseline: a stable name for the remembered state, so one "
                            + "server can keep several baselines. Defaults to the absolute projectPath."),
                    ["format"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray((JsonNode?)JsonValue.Create("markdown"), (JsonNode?)JsonValue.Create("text")),
                        ["default"] = "markdown",
                        ["description"] = "The summaryFormat of the human-readable summary. markdown is a document with a table per "
                            + "modified layer; text is the same content for a terminal. The structured fields are the same either way.",
                    },
                },
                ["required"] = new JsonArray((JsonNode?)JsonValue.Create("operation")),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = true, ["destructiveHint"] = false, ["idempotentHint"] = true, ["openWorldHint"] = false,
            },
        };
    }

    /// <summary>
    /// Dispatches one <c>editor_snapshot_diff</c> call: reads the manifests the operation names,
    /// compares them through <see cref="TimelineSnapshotDiffLibrary"/> and returns the structured
    /// report together with its summary. Nothing is written to any package, and a missing baseline or
    /// a folder without a manifest is refused with the argument that fixes it.
    /// </summary>
    public static async Task<JsonObject> CallSnapshotDiffAsync(JsonObject arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        string operation = ReadSnapshotDiffText(arguments, "operation")
            ?? throw new ArgumentException("Pass an operation: compare, capture_baseline, diff_against_baseline or clear_baseline.");
        string format = ReadSnapshotDiffText(arguments, "format") ?? "markdown";
        if (format is not ("markdown" or "text"))
            throw new ArgumentException($"'{format}' is not a summary format; use markdown or text.");

        return operation switch
        {
            "compare" => await CompareSnapshotDiffAsync(arguments, format).ConfigureAwait(false),
            "capture_baseline" => await CaptureSnapshotBaselineAsync(arguments).ConfigureAwait(false),
            "diff_against_baseline" => await DiffAgainstSnapshotBaselineAsync(arguments, format).ConfigureAwait(false),
            "clear_baseline" => ClearSnapshotBaseline(arguments),
            _ => throw new ArgumentException($"'{operation}' is not a snapshot diff operation; use {string.Join(", ", SnapshotDiffOperations)}."),
        };
    }

    /// <summary>Diffs two package folders that both already exist on disk.</summary>
    private static async Task<JsonObject> CompareSnapshotDiffAsync(JsonObject arguments, string format)
    {
        string beforePath = SnapshotDiffFolder(arguments, "beforePath",
            "compare: pass beforePath, the absolute .comp folder of the earlier state.");
        string afterPath = SnapshotDiffFolder(arguments, "afterPath",
            "compare: pass afterPath, the absolute .comp folder of the later state.");

        var before = await ReadSnapshotDiffManifestAsync(beforePath).ConfigureAwait(false);
        var after = await ReadSnapshotDiffManifestAsync(afterPath).ConfigureAwait(false);
        var report = TimelineSnapshotDiffLibrary.CompareSnapshots(
            TimelineSnapshotDiffLibrary.StructureOnlySnapshot(before),
            TimelineSnapshotDiffLibrary.StructureOnlySnapshot(after));

        var reply = SnapshotDiffReportJson(operation: "compare", report, format);
        reply["beforePath"] = beforePath;
        reply["afterPath"] = afterPath;
        return SnapshotDiffContent(reply);
    }

    /// <summary>Remembers one package's manifest so a later call can diff against it.</summary>
    private static async Task<JsonObject> CaptureSnapshotBaselineAsync(JsonObject arguments)
    {
        string projectPath = SnapshotDiffFolder(arguments, "projectPath",
            "capture_baseline: pass projectPath, the absolute .comp folder to remember.");
        string baselineId = SnapshotDiffBaselineId(arguments, projectPath);
        var manifest = await ReadSnapshotDiffManifestAsync(projectPath).ConfigureAwait(false);

        int baselineCount;
        lock (SnapshotDiffBaselinesLock)
        {
            if (!SnapshotDiffBaselines.ContainsKey(baselineId) && SnapshotDiffBaselines.Count >= SnapshotDiffBaselineLimit)
                throw new ArgumentException($"This server already holds {SnapshotDiffBaselineLimit} baselines; call clear_baseline on "
                    + "the ones no longer in use, or capture with a baselineId that replaces an existing one.");
            SnapshotDiffBaselines[baselineId] = ManifestJson.Serialize(manifest);
            baselineCount = SnapshotDiffBaselines.Count;
        }

        var timeline = manifest.Timeline;
        var reply = new JsonObject
        {
            ["tool"] = SnapshotDiffToolName,
            ["operation"] = "capture_baseline",
            ["baselineId"] = baselineId,
            ["projectPath"] = projectPath,
            ["captured"] = true,
            ["layerCount"] = manifest.Layers.Count,
            ["width"] = manifest.Width,
            ["height"] = manifest.Height,
            ["framesPerSecond"] = timeline?.FramesPerSecond ?? 0,
            ["durationFrames"] = timeline?.DurationFrames ?? 0,
            ["baselineCount"] = baselineCount,
            ["note"] = "The manifest is held in this server's memory, not in the project folder; it is dropped when the server exits.",
        };
        return SnapshotDiffContent(reply);
    }

    /// <summary>Diffs a package against the manifest a previous call captured.</summary>
    private static async Task<JsonObject> DiffAgainstSnapshotBaselineAsync(JsonObject arguments, string format)
    {
        string projectPath = SnapshotDiffFolder(arguments, "projectPath",
            "diff_against_baseline: pass projectPath, the absolute .comp folder to compare.");
        string baselineId = SnapshotDiffBaselineId(arguments, projectPath);
        string baselineJson;
        lock (SnapshotDiffBaselinesLock)
        {
            if (!SnapshotDiffBaselines.TryGetValue(baselineId, out var stored) || stored is null)
                throw new ArgumentException($"No baseline is captured under '{baselineId}'. Call capture_baseline first, or pass the "
                    + "baselineId (or projectPath) that was captured.");
            baselineJson = stored;
        }

        var before = ManifestJson.Deserialize(baselineJson);
        var after = await ReadSnapshotDiffManifestAsync(projectPath).ConfigureAwait(false);
        var report = TimelineSnapshotDiffLibrary.CompareSnapshots(
            TimelineSnapshotDiffLibrary.StructureOnlySnapshot(before),
            TimelineSnapshotDiffLibrary.StructureOnlySnapshot(after));

        var reply = SnapshotDiffReportJson(operation: "diff_against_baseline", report, format);
        reply["baselineId"] = baselineId;
        reply["projectPath"] = projectPath;
        return SnapshotDiffContent(reply);
    }

    /// <summary>Forgets one baseline; says whether it was there.</summary>
    private static JsonObject ClearSnapshotBaseline(JsonObject arguments)
    {
        string? explicitId = ReadSnapshotDiffText(arguments, "baselineId");
        string? projectPath = ReadSnapshotDiffText(arguments, "projectPath");
        if (explicitId is null && projectPath is null)
            throw new ArgumentException("clear_baseline: pass baselineId or projectPath to say which baseline to forget.");
        string baselineId = explicitId ?? Path.GetFullPath(projectPath!);

        bool removed;
        int baselineCount;
        lock (SnapshotDiffBaselinesLock)
        {
            removed = SnapshotDiffBaselines.Remove(baselineId);
            baselineCount = SnapshotDiffBaselines.Count;
        }
        return SnapshotDiffContent(new JsonObject
        {
            ["tool"] = SnapshotDiffToolName,
            ["operation"] = "clear_baseline",
            ["baselineId"] = baselineId,
            ["cleared"] = removed,
            ["baselineCount"] = baselineCount,
        });
    }

    // ---- report shaping ----

    /// <summary>The structured half of every reply: counts, per-layer detail and the formatted summary.</summary>
    private static JsonObject SnapshotDiffReportJson(string operation, ProjectSnapshotDiffReport report, string format)
    {
        var reply = new JsonObject
        {
            ["tool"] = SnapshotDiffToolName,
            ["operation"] = operation,
            ["hasChanges"] = report.HasChanges,
            ["totalChanges"] = report.TotalChanges,
            ["keyframeChanges"] = report.KeyframeChanges,
            ["effectChanges"] = report.EffectChanges,
            ["beforeLayerCount"] = report.LayerCountBefore,
            ["afterLayerCount"] = report.LayerCountAfter,
            ["canvas"] = new JsonObject
            {
                ["before"] = new JsonObject { ["width"] = report.WidthBefore, ["height"] = report.HeightBefore },
                ["after"] = new JsonObject { ["width"] = report.WidthAfter, ["height"] = report.HeightAfter },
                ["changed"] = report.CanvasChanged,
            },
            ["timeline"] = new JsonObject
            {
                ["before"] = SnapshotDiffTimelineJson(report.FramesPerSecondBefore, report.DurationFramesBefore),
                ["after"] = SnapshotDiffTimelineJson(report.FramesPerSecondAfter, report.DurationFramesAfter),
                ["frameRateChanged"] = report.FrameRateChanged,
                ["durationChanged"] = report.DurationChanged,
            },
            ["documentChanges"] = SnapshotDiffChangesJson(report.DocumentChanges),
            ["addedLayers"] = SnapshotDiffLayersJson(report.AddedLayers),
            ["removedLayers"] = SnapshotDiffLayersJson(report.RemovedLayers),
            ["modifiedLayers"] = SnapshotDiffLayersJson(report.ModifiedLayers),
            ["summary"] = format == "text"
                ? TimelineSnapshotDiffLibrary.FormatSummaryText(report)
                : TimelineSnapshotDiffLibrary.FormatSummaryMarkdown(report),
            ["summaryFormat"] = format,
            ["note"] = report.HasChanges
                ? "Structural diff of the manifest only: pixels, encoded asset bytes and the live editor's unsaved state are not part of it."
                : "Both sides hold the same structure, layer by layer and field by field.",
        };
        return reply;
    }

    private static JsonObject SnapshotDiffTimelineJson(int framesPerSecond, int durationFrames) => new()
    {
        ["present"] = framesPerSecond > 0,
        ["framesPerSecond"] = framesPerSecond,
        ["durationFrames"] = durationFrames,
    };

    private static JsonArray SnapshotDiffChangesJson(IReadOnlyList<SnapshotFieldChange> changes)
    {
        var array = new JsonArray();
        foreach (var change in changes)
            array.Add(new JsonObject { ["field"] = change.Field, ["before"] = change.Before, ["after"] = change.After });
        return array;
    }

    private static JsonArray SnapshotDiffLayersJson(IReadOnlyList<LayerDiffEntry> layers)
    {
        var array = new JsonArray();
        foreach (var layer in layers)
        {
            array.Add(new JsonObject
            {
                ["id"] = layer.LayerId.ToString("D"),
                ["name"] = layer.Name,
                ["kind"] = layer.Kind switch
                {
                    LayerDiffKind.Added => "added",
                    LayerDiffKind.Removed => "removed",
                    _ => "modified",
                },
                ["changeCount"] = layer.ChangeCount,
                ["keyframeChanges"] = layer.KeyframeChanges,
                ["effectChanges"] = layer.EffectChanges,
                ["changes"] = SnapshotDiffChangesJson(layer.Changes),
            });
        }
        return array;
    }

    /// <summary>A reply in the MCP content shape every tool in this server returns.</summary>
    private static JsonObject SnapshotDiffContent(JsonObject reply) => new()
    {
        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = reply.ToJsonString() }),
    };

    // ---- reading ----

    /// <summary>
    /// Reads only the package's manifest — no PNG is decoded and no surface is allocated — and
    /// validates it against the format before anything compares it.
    /// </summary>
    private static async Task<ProjectManifest> ReadSnapshotDiffManifestAsync(string projectPath)
    {
        if (!ProjectStore.IsProjectDirectory(projectPath))
            throw new ArgumentException($"{projectPath} is not a Compositor project folder (no manifest.json).");
        string manifestPath = Path.Combine(projectPath, ProjectStore.ManifestFileName);
        string json = await File.ReadAllTextAsync(manifestPath).ConfigureAwait(false);
        var manifest = ManifestJson.Deserialize(json);
        ProjectValidator.Validate(manifest);
        return manifest;
    }

    /// <summary>A required package folder, resolved to a full path so a reply never echoes a relative one.</summary>
    private static string SnapshotDiffFolder(JsonObject arguments, string name, string missing)
    {
        string value = ReadSnapshotDiffText(arguments, name) ?? throw new ArgumentException(missing);
        return Path.GetFullPath(value);
    }

    /// <summary>The id a baseline is stored under: the caller's name, or the package's full path.</summary>
    private static string SnapshotDiffBaselineId(JsonObject arguments, string projectPath) =>
        ReadSnapshotDiffText(arguments, "baselineId") ?? projectPath;

    private static string? ReadSnapshotDiffText(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text))
            return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        throw new ArgumentException($"'{name}' must be a nonempty string.");
    }
}
