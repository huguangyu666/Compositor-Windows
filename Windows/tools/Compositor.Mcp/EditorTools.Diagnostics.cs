using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_audit_project_health</c> tool: a whole-project health check for a saved .comp
/// package, plus a one-call safe repair. Like <c>editor_export_video_hq</c> and
/// <c>editor_time_remap</c> it runs inside this server and needs no running editor — it reads the
/// project opened with <c>open_project</c>, scans it with <see cref="ProjectHealthAdvisor"/>, and,
/// when <c>autoFix</c> is set, writes the repaired manifest with the same digest guard as the other
/// package tools. <see cref="ProjectHealthAdvisor.AutoFixSafeIssues"/> is what performs the repair:
/// it publishes its changes as one undoable step on a live document, and here it runs on a detached
/// document whose snapshot the save then writes.
/// <para>
/// This file extends the same <c>Program</c> partial class the other tool files extend
/// (<c>EditorTools.cs</c>, <c>EditorTools.TimeRemap.cs</c>, <c>EditorTools.CameraShake.cs</c>);
/// registering it takes exactly two lines in <c>Program.cs</c>:
/// <c>foreach (var tool in DiagnosticsTools()) ((JsonArray)result["tools"]!).Add(tool);</c> in
/// <c>ToolsList</c>, and <c>if (name == DiagnosticsToolName) return await CallAuditProjectHealthAsync(arguments);</c>
/// before the <c>editor_</c> fallback in <c>CallToolAsync</c> — the fallback expects a live editor pipe
/// and would otherwise report an unknown live tool.
/// </para>
/// </summary>
public static partial class Program
{
    private const string DiagnosticsToolName = "editor_audit_project_health";

    private static IEnumerable<JsonObject> DiagnosticsTools()
    {
        yield return new JsonObject
        {
            ["name"] = DiagnosticsToolName,
            ["description"] = "Audit the saved .comp project opened with open_project and report a 0-100 health score with every finding. "
                + "Finds the animation and compositing hazards that are expensive to trace by hand: an adjustment or blur layer with no clip "
                + "range on a multi-shot timeline, so its effect bleeds across the cuts (UNCLIPPED_ADJUSTMENT_BLEED); a layer that is hidden or "
                + "has an opacity of 0 and therefore renders nothing (INVISIBLE_OR_ZERO_OPACITY_LAYER); keyframes outside the timeline, including "
                + "negative frames, and clip windows that cannot exist (OUT_OF_RANGE_KEYFRAMES, OUT_OF_RANGE_CLIP); a layer surface more than six "
                + "times the canvas area, which can exhaust memory during a render or export (OVERSIZED_SURFACE_MEMORY); and track records that "
                + "hold nothing at all (EMPTY_ANIMATION_TRACK). Every finding names its severity, code, layer id, message and whether autoFix can "
                + "repair it. With autoFix true the safe findings are repaired in one atomic save — unreachable keyframes dropped, impossible clips "
                + "clamped, unclipped adjustments clipped to the shot that owns them, idle tracks removed, and dead layers deleted when nothing "
                + "depends on them — while pixels, effects and visible timing are left untouched; a finding that needs an editing decision is "
                + "reported and kept. The reply carries the score before and after, the repair count and the remaining findings. Read-only without "
                + "autoFix, and needs no running editor.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["autoFix"] = new JsonObject
                    {
                        ["type"] = "boolean", ["default"] = false,
                        ["description"] = "Repair the safe findings and save the package. False (the default) only reads and reports; "
                            + "true rewrites the manifest in one atomic save, re-encodes no PNG, and removes only the asset files of the "
                            + "layers the repair deleted, so a pixel that is still referenced is never lost.",
                    },
                },
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = false, ["destructiveHint"] = false, ["idempotentHint"] = false, ["openWorldHint"] = false,
            },
        };
    }

    private static async Task<JsonObject> CallAuditProjectHealthAsync(JsonObject arguments)
    {
        bool autoFix = ReadDiagnosticsFlag(arguments, "autoFix", false);
        string project = projectPath ?? throw new ArgumentException("No project is open. Call open_project first.");
        var snapshot = await LoadOpenProjectAsync();
        var before = ProjectHealthAdvisor.Analyze(snapshot);

        int fixedCount = 0;
        bool saved = false;
        ProjectHealthReport? after = null;
        if (autoFix && before.AutoFixableCount > 0)
        {
            var document = new EditorDocument(snapshot);
            fixedCount = ProjectHealthAdvisor.AutoFixSafeIssues(document);
            if (fixedCount > 0)
            {
                var repaired = document.Snapshot;
                // The same gate the save uses: a package on disk never describes an invalid manifest.
                ProjectValidator.Validate(repaired.Manifest);
                await SaveAsync(repaired);
                saved = true;
                after = ProjectHealthAdvisor.Analyze(repaired);
            }
        }

        return TextResult(new JsonObject
        {
            ["tool"] = DiagnosticsToolName,
            ["projectPath"] = project,
            ["autoFix"] = autoFix,
            ["fixedCount"] = fixedCount,
            ["saved"] = saved,
            ["before"] = DescribeReport(before, snapshot),
            ["after"] = after is null ? null : DescribeReport(after, snapshot),
            ["note"] = DiagnosticNote(autoFix, fixedCount, before, after),
        }.ToJsonString());
    }

    /// <summary>The score, the measurements behind it and every finding, as tool JSON.</summary>
    private static JsonObject DescribeReport(ProjectHealthReport report, ProjectSnapshot snapshot)
    {
        var layers = snapshot.Manifest.Layers.ToDictionary(layer => layer.Id);
        var issues = new JsonArray();
        foreach (var issue in report.Issues)
        {
            issues.Add(new JsonObject
            {
                ["severity"] = SeverityName(issue.Severity),
                ["code"] = issue.Code,
                ["layerId"] = issue.LayerId is { } id ? ProjectValidator.Uuid(id) : null,
                ["layerName"] = issue.LayerId is { } known && layers.TryGetValue(known, out var layer) ? layer.Name : null,
                ["message"] = issue.Message,
                ["autoFixable"] = issue.AutoFixable,
            });
        }
        return new JsonObject
        {
            ["score"] = report.Score,
            ["grade"] = report.Grade,
            ["layerCount"] = report.LayerCount,
            ["keyframeCount"] = report.KeyframeCount,
            ["estimatedMemoryBytes"] = report.EstimatedMemoryBytes,
            ["issueCount"] = report.Issues.Count,
            ["errorCount"] = report.ErrorCount,
            ["warningCount"] = report.WarningCount,
            ["autoFixableCount"] = report.AutoFixableCount,
            ["issues"] = issues,
        };
    }

    private static string SeverityName(ProjectHealthSeverity severity) => severity switch
    {
        ProjectHealthSeverity.Error => "error",
        ProjectHealthSeverity.Warning => "warning",
        _ => "info",
    };

    private static string DiagnosticNote(bool autoFix, int fixedCount, ProjectHealthReport before, ProjectHealthReport? after)
    {
        if (!autoFix)
            return before.IsHealthy
                ? "No findings: nothing bleeds, nothing is dead, and every key and clip fits the timeline. Pass autoFix to have safe findings repaired."
                : $"{before.AutoFixableCount} of {before.Issues.Count} findings can be repaired safely; call again with autoFix to drop them in one atomic save.";
        if (fixedCount == 0)
            return "Nothing could be repaired safely: the remaining findings need an editing decision, a protected layer is in the way, or the manifest "
                + "would still be invalid afterwards. Nothing was written.";
        int score = after is { } repaired ? repaired.Score : before.Score;
        return $"Repaired {fixedCount} artifact(s) and saved the package atomically with the digest guard; pixels, effects and visible timing are unchanged. "
            + $"Score {before.Score} -> {score}. Re-read the project with get_project_state.";
    }

    private static bool ReadDiagnosticsFlag(JsonObject arguments, string name, bool fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out bool flag)) return flag;
        throw new ArgumentException($"'{name}' must be a boolean.");
    }
}
