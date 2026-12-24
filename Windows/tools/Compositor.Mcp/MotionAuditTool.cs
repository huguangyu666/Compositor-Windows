using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Compositor.Mcp;

public static partial class Program
{
    private static JsonObject MotionAuditTool() => new()
    {
        ["name"] = "motion_audit",
        ["description"] = "Run the existing local shot-fidelity audit on a reference video and candidate videos. Compare equal-duration constant-rate clips on the reference clock. Writes review.md, summary.json, metrics.csv and sheets in a new folder without changing any project.",
        ["inputSchema"] = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["reference"] = new JsonObject { ["type"] = "string", ["description"] = "Absolute reference video path." },
                ["candidates"] = new JsonObject { ["type"] = "array", ["minItems"] = 1, ["maxItems"] = 8, ["items"] = new JsonObject { ["type"] = "string" }, ["description"] = "Absolute candidate video paths." },
                ["plan"] = new JsonObject { ["type"] = "string", ["description"] = "Optional absolute deconstruction.json with exact shot spans." },
                ["output"] = new JsonObject { ["type"] = "string", ["description"] = "New absolute directory that does not exist." },
                ["regions"] = new JsonObject
                {
                    ["type"] = "array", ["minItems"] = 1, ["maxItems"] = 8,
                    ["description"] = "Optional color centroids. Returns a regions.json path with reference-pixel [x,y] or null per frame and clip.",
                    ["items"] = new JsonObject
                    {
                        ["type"] = "object", ["additionalProperties"] = false,
                        ["required"] = new JsonArray("name", "box", "color"),
                        ["properties"] = new JsonObject
                        {
                            ["name"] = new JsonObject { ["type"] = "string", ["minLength"] = 1, ["maxLength"] = 64 },
                            ["box"] = new JsonObject { ["type"] = "array", ["description"] = "Normalized left, top, right, bottom.",
                                ["minItems"] = 4, ["maxItems"] = 4, ["items"] = new JsonObject { ["type"] = "number", ["minimum"] = 0, ["maximum"] = 1 } },
                            ["color"] = new JsonObject { ["type"] = "string", ["pattern"] = "^#[0-9A-Fa-f]{6}$" },
                            ["tolerance"] = new JsonObject { ["type"] = "integer", ["minimum"] = 0, ["maximum"] = 100, ["default"] = 35 }
                        }
                    }
                },
                ["anchors"] = new JsonObject { ["type"] = "string", ["description"] = "Optional comma-separated reference frame numbers." }
            },
            ["required"] = new JsonArray("reference", "candidates", "output"), ["additionalProperties"] = false
        },
        ["annotations"] = new JsonObject { ["readOnlyHint"] = false, ["destructiveHint"] = false, ["idempotentHint"] = false, ["openWorldHint"] = false }
    };

    private static async Task<JsonObject> CallMotionAuditAsync(JsonObject arguments)
    {
        static string PathValue(JsonNode? node, bool input = true)
        {
            if (node is not JsonValue value || !value.TryGetValue<string>(out var path)
                || !Path.IsPathFullyQualified(path) || path.StartsWith(@"\\") || path.StartsWith("//"))
                throw new ArgumentException("Provide an absolute local path.");
            path = Path.GetFullPath(path);
            if (input && !File.Exists(path)) throw new ArgumentException($"Input not found: {path}");
            if (!input && Path.Exists(path)) throw new ArgumentException("Choose a new audit folder. Existing paths are never replaced.");
            return path;
        }

        string reference = PathValue(arguments["reference"]);
        string output = PathValue(arguments["output"], false);
        if (arguments["candidates"] is not JsonArray nodes || nodes.Count is < 1 or > 8)
            throw new ArgumentException("Provide one to eight candidate videos.");
        string script = Path.Combine(AppContext.BaseDirectory, "shot-fidelity.py");
        if (!File.Exists(script)) return TextResult("Rebuild the MCP server to install shot-fidelity.py.", true);
        var start = new ProcessStartInfo("python.exe")
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = AppContext.BaseDirectory,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardErrorEncoding = System.Text.Encoding.UTF8,
            ArgumentList = { "-I", "-B", "-X", "utf8", script, "--reference-clock", "--no-frame-dump",
                "--reference", reference, "--output", output }
        };
        for (int i = 0; i < nodes.Count; i++)
        {
            start.ArgumentList.Add("--candidate");
            start.ArgumentList.Add($"candidate{i + 1}={PathValue(nodes[i])}");
        }
        if (arguments.ContainsKey("plan"))
        {
            start.ArgumentList.Add("--plan");
            start.ArgumentList.Add(PathValue(arguments["plan"]));
        }
        if (arguments.ContainsKey("anchors"))
        {
            if (arguments["anchors"] is not JsonValue value || !value.TryGetValue<string>(out var anchors)
                || anchors.Length > 1024 || anchors.Split(',').Any(s => !int.TryParse(s, out int n) || n < 0))
                throw new ArgumentException("Provide comma-separated non-negative frame numbers.");
            start.ArgumentList.Add("--anchors");
            start.ArgumentList.Add(anchors);
        }
        if (arguments.ContainsKey("regions"))
        {
            if (arguments["regions"] is not JsonArray regions || regions.Count is < 1 or > 8 || regions.ToJsonString().Length > 8192)
                throw new ArgumentException("Provide 1 to 8 compact regions.");
            start.ArgumentList.Add("--regions");
            start.ArgumentList.Add(regions.ToJsonString());
        }
        using var process = new Process { StartInfo = start };
        try { process.Start(); }
        catch (System.ComponentModel.Win32Exception) { return TextResult("Install Python with OpenCV, NumPy and Pillow on PATH.", true); }
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        try { await process.WaitForExitAsync(deadline.Token); }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            return TextResult("Audit timed out. Use a shorter cut and a new output directory.", true);
        }
        await stdout;
        string diagnostic = (await stderr).Trim();
        if (process.ExitCode != 0)
            return TextResult("Motion audit failed. " + diagnostic[Math.Max(0, diagnostic.Length - 1500)..], true);

        string report = Path.Combine(output, "summary.json");
        string review = Path.Combine(output, "review.md");
        string metrics = Path.Combine(output, "metrics.csv");
        if (!File.Exists(report) || !File.Exists(review) || !File.Exists(metrics))
            return TextResult("The audit did not publish a complete report.", true);
        var root = JsonNode.Parse(await File.ReadAllTextAsync(report))!.AsObject();
        var candidates = new JsonArray();
        foreach (var entry in root["candidates"]!.AsArray())
        {
            var item = entry!.AsObject();
            var summary = new JsonObject();
            foreach (string key in new[] { "label", "path", "fps", "decoded_frames", "technical_pass", "checks",
                "visual_gate_pass", "mean_ssim", "motion_beats_checked", "beat_failure_rate", "suppressed_motion_frames",
                "motion_beats_blocker", "hold_violations_count", "mean_beat_correlation" })
                summary[key] = item[key]?.DeepClone();
            foreach (string key in new[] { "worst_frames", "worst_motion_misses", "motion_beat_flags" })
                summary[key] = new JsonArray(item[key]!.AsArray().Take(6).Select(n => n?.DeepClone()).ToArray());
            var shots = item["per_shot_fidelity"]!.AsArray();
            var failed = shots.Where(s => s!["flags"]!.AsArray().Count > 0).ToArray();
            summary["shotsChecked"] = shots.Count;
            summary["visualFlaggedShotCount"] = failed.Length;
            summary["visualFlaggedShots"] = new JsonArray(failed.Take(25).Select(s => (JsonNode)new JsonObject
            {
                ["id"] = s!["shotId"]!.DeepClone(), ["startFrame"] = s["startFrame"]!.DeepClone(),
                ["endFrameExclusive"] = s["endFrameExclusive"]!.DeepClone(), ["flags"] = s["flags"]!.DeepClone()
            }).ToArray());
            var beats = item["motion_beat_flags"]!.AsArray();
            var affected = new JsonArray();
            foreach (var shot in shots)
            {
                int first = shot!["startFrame"]!.GetValue<int>();
                int end = shot["endFrameExclusive"]!.GetValue<int>();
                var overlaps = beats.Where(b => b!["start"]!.GetValue<int>() < end && b["end"]!.GetValue<int>() >= first);
                string[] reasons = overlaps.SelectMany(b => b!["codes"]!.AsArray())
                    .Select(c => c!.GetValue<string>()).Distinct().ToArray();
                if (reasons.Length > 0) affected.Add(new JsonObject
                {
                    ["id"] = shot["shotId"]!.DeepClone(), ["startFrame"] = first,
                    ["endFrameExclusive"] = end, ["codes"] = JsonSerializer.SerializeToNode(reasons)
                });
            }
            summary["shotsOverlappingFlaggedBeats"] = affected.Count;
            summary["motionReview"] = new JsonArray(affected.Take(25).Select(s => s?.DeepClone()).ToArray());
            candidates.Add(summary);
        }
        var payload = new JsonObject { ["output"] = output, ["review"] = review, ["summary"] = report,
            ["metrics"] = metrics, ["clock"] = root["clock"]!.DeepClone(), ["reference"] = root["reference"]!.DeepClone(),
            ["candidates"] = candidates };
        if (arguments.ContainsKey("regions")) payload["regions"] = Path.Combine(output, "regions.json");
        var result = TextResult(payload.ToJsonString());
        result["structuredContent"] = payload;
        return result;
    }
}
