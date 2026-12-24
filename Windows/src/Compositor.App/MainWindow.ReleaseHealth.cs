using Compositor.Core;
using System.Diagnostics;

namespace Compositor.App;

public sealed partial class MainWindow
{
    // Minimal release-safe handshake used by distributors and MCP clients. It deliberately
    // exposes no test-only behavior beyond a disposable empty timeline and a state snapshot.
    internal async Task RunReleaseHealthCheckAsync()
    {
        string root = Environment.GetEnvironmentVariable("COMPOSITOR_PREFERENCES_DIRECTORY")
            ?? throw new InvalidOperationException("Set an isolated preferences folder for the release health check.");
        Directory.CreateDirectory(root);
        await Task.Delay(100);
        var scene = EditorDocument.Create(640, 360);
        scene.FillPixels(scene.Snapshot.Manifest.Layers[0].Id, 21, 28, 40);
        scene.SetAnimationSettings(96, 24, false);
        OpenDocument(scene);
        ShowEditingWorkspace(true);
        await Task.Delay(100);
        string ready = Path.Combine(root, "ready.json");
        await File.WriteAllTextAsync(ready + ".tmp", EditorState().ToJsonString());
        File.Move(ready + ".tmp", ready, true);
        var timer = Stopwatch.StartNew();
        while (!File.Exists(Path.Combine(root, "done")) && timer.Elapsed < TimeSpan.FromMinutes(3))
            await Task.Delay(100);
        forceClose = true;
        Close();
    }
}
