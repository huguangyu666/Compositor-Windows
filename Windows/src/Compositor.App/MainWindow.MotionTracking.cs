using Compositor.Core;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Compositor.App;

public sealed partial class MainWindow
{
    private sealed record RegionTrack(int Width, int Height, double Rate, double[]?[] Points)
    {
        public (double X, double Y)[] Map(ProjectManifest manifest, double dx, double dy) =>
            Points.Select(p => p is null ? throw new ArgumentException("Lost target. Correct missing frames or shorten the interval.")
                : (p[0] * manifest.Width / Width + dx, p[1] * manifest.Height / Height + dy)).ToArray();
    }

    private static async Task<RegionTrack> AnalyzeRegionAsync(string path, int start, int count, int fps,
        int[] roi, string? preview, CancellationToken token)
    {
        if (!System.IO.Path.IsPathFullyQualified(path) || path.StartsWith(@"\\") || !System.IO.File.Exists(path))
            throw new ArgumentException("Choose a local video file.");
        string folder = System.IO.Path.Combine(AppContext.BaseDirectory, "Tracking");
        var info = new ProcessStartInfo("python.exe")
        {
            WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new System.Text.UTF8Encoding(false), StandardErrorEncoding = System.Text.Encoding.UTF8
        };
        foreach (var arg in new[] { "-I", "-B", "-X", "utf8", System.IO.Path.Combine(folder, "track-region.py") })
            info.ArgumentList.Add(arg);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Python with OpenCV and NumPy is required.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(3));
        using var cancel = timeout.Token.Register(() => { try { process.Kill(true); } catch (InvalidOperationException) { } });
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.StandardInput.WriteAsync(JsonSerializer.Serialize(new { path, start, count, fps, roi, preview }));
        process.StandardInput.Close();
        await process.WaitForExitAsync();
        token.ThrowIfCancellationRequested();
        if (timeout.IsCancellationRequested) throw new TimeoutException("Tracking timed out.");
        if (process.ExitCode != 0) throw new InvalidOperationException(await error);
        return JsonSerializer.Deserialize<RegionTrack>(await output, new JsonSerializerOptions(JsonSerializerDefaults.Web))
            ?? throw new InvalidOperationException("Missing tracking result.");
    }

    private async Task<JsonObject> CommitRegionAsync(EditorDocument owner, JsonObject args, Guid id, int frame,
        (double X, double Y)[] path, double tolerance, bool replace)
    {
        RequireEditorTarget(args);
        await QueueEditorActionAsync(owner, args, mediaLifetime.Token, () =>
        {
            if (!owner.ApplyMotionPath(id, frame, path, tolerance, replace))
                throw new ArgumentException(Loc.T("MT_Conflict"));
        }, allowTimeline: true);
        RefreshTimeline();
        RenderCanvas();
        return EditorResult(EditorState());
    }

    private async Task<JsonObject> EditorMotionTrackAsync(JsonObject args, EditorDocument owner)
    {
        int Read(string key) => args[key]?.GetValue<int>() ?? throw new ArgumentException(key);
        string? op = args["operation"]?.GetValue<string>();
        int count = Read("count");
        if (op is not ("analyze" or "apply" or "applyPath") || count is < 2 or > 300 || owner.Snapshot.Manifest.Timeline is not { } timeline)
            throw new ArgumentException("Use analyze, apply or applyPath with a timeline and 2–300 frames.");
        int frame = args["frame"]?.GetValue<int>() ?? timelineFrame;
        if (op is "apply" or "applyPath") { StopTimelinePlayback(); RequireEditorIdle(allowTimeline: true); }
        Guid layerId = Guid.Parse(args["layerId"]?.GetValue<string>() ?? throw new ArgumentException("layerId"));
        double tolerance = args["tolerance"]?.GetValue<double>() ?? 1;
        bool replace = args["replace"]?.GetValue<bool>() ?? false;
        if (op == "applyPath")
        {
            if (args["points"] is not JsonArray raw || raw.Count != count)
                throw new ArgumentException("points must contain exactly count canvas-space [x,y] items.");
            var correctedPath = raw.Select((node, index) =>
            {
                if (node is not JsonArray point || point.Count != 2) throw new ArgumentException($"points[{index}] must be [x,y].");
                return (point[0]?.GetValue<double>() ?? throw new ArgumentException($"points[{index}][0]"),
                    point[1]?.GetValue<double>() ?? throw new ArgumentException($"points[{index}][1]"));
            }).ToArray();
            RequireEditorTarget(args);
            return await CommitRegionAsync(owner, args, layerId, frame, correctedPath, tolerance, replace);
        }
        var result = await AnalyzeRegionAsync(args["path"]!.GetValue<string>(), args["start"]?.GetValue<int>() ?? 0,
            count, timeline.FramesPerSecond, [Read("x"), Read("y"), Read("width"), Read("height")], null, mediaLifetime.Token);
        RequireEditorTarget(args);
        if (op == "analyze") return EditorResult(new { width = result.Width, height = result.Height, rate = result.Rate, points = result.Points,
            lost = Enumerable.Range(0, count).Where(i => result.Points[i] is null).ToArray() });
        var path = result.Map(owner.Snapshot.Manifest, args["offsetX"]?.GetValue<double>() ?? 0, args["offsetY"]?.GetValue<double>() ?? 0);
        return await CommitRegionAsync(owner, args, layerId, frame, path, tolerance, replace);
    }
}
