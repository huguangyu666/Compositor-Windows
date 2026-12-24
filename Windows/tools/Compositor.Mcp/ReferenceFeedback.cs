using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

public static partial class Program
{
    private static async Task<JsonObject> CallReferenceFeedbackAsync(JsonObject args)
    {
        if (args.ContainsKey("appPid") || args.ToJsonString().Length > 16384)
            throw new ArgumentException("Use a compact offline request without appPid.");
        foreach (string key in new[] { "reference", "candidate", "projectPath" })
        {
            if (key == "projectPath" && !args.ContainsKey(key)) continue;
            if (args[key] is not JsonValue node || !node.TryGetValue<string>(out var path)
                || !Path.IsPathFullyQualified(path) || path.StartsWith(@"\\") || path.StartsWith("//")
                || !(key == "projectPath" ? File.Exists(Path.Combine(path, "manifest.json")) : File.Exists(path)))
                throw new ArgumentException($"Expected an existing absolute local {key}.");
        }
        var start = new ProcessStartInfo("python.exe")
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = AppContext.BaseDirectory,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            ArgumentList = { "-I", "-B", "-X", "utf8", Path.Combine(AppContext.BaseDirectory, "reference_feedback.py") }
        };
        using var process = new Process { StartInfo = start };
        try { process.Start(); }
        catch (System.ComponentModel.Win32Exception) { return TextResult("Install Python with OpenCV and NumPy on PATH.", true); }
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.StandardInput.WriteAsync(args.ToJsonString());
        process.StandardInput.Close();
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        try { await process.WaitForExitAsync(deadline.Token); }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            return TextResult("Reference feedback timed out. Use a shorter clip or fewer windows.", true);
        }
        string diagnostic = (await stderr).Trim();
        if (process.ExitCode != 0)
            return TextResult("Reference feedback failed. " + diagnostic[Math.Max(0, diagnostic.Length - 1000)..], true);
        var payload = JsonNode.Parse(await stdout)!.AsObject();
        var grids = payload["differenceGrids"]!.AsObject();
        payload.Remove("differenceGrids");
        if (grids.Count > 0)
        {
            var snapshot = await ProjectStore.LoadAsync(args["projectPath"]!.GetValue<string>());
            using var decoder = CreateSceneDecoder(snapshot, null);
            var nodes = MotionScene.Describe(snapshot).ToDictionary(n => n.LayerId);
            var review = new JsonArray();
            foreach (var grid in grids)
            {
                int frame = int.Parse(grid.Key);
                var weights = grid.Value!.AsArray().Select(n => n!.GetValue<double>()).ToArray();
                double total = weights.Sum();
                if (total <= 0) continue;
                var state = decoder == null ? AnimationEvaluator.Evaluate(snapshot, frame)
                    : await decoder.EvaluateAsync(snapshot, frame, Limits.MaxSide, default);
                var hits = MotionScene.DifferenceCoverage(state, weights, 48);
                var layers = new JsonArray();
                foreach (var hit in hits.OrderByDescending(p => p.Value).Take(4))
                {
                    if (!nodes.TryGetValue(hit.Key, out var node)) continue;
                    layers.Add(new JsonObject { ["layerID"] = hit.Key.ToString(), ["name"] = node.Name,
                        ["backend"] = node.Backend, ["share"] = Math.Round(hit.Value / total, 4) });
                }
                review.Add(new JsonObject { ["frame"] = frame, ["layers"] = layers });
            }
            payload["differenceCoverage"] = review;
            payload["limitations"]!.AsArray().Add("Coverage estimates visible layers at color differences. Effects, blending and missing artwork can mislead attribution.");
        }
        var result = TextResult(payload.ToJsonString());
        result["structuredContent"] = payload;
        return result;
    }
}
