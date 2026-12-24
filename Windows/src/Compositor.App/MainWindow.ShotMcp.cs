using Compositor.Core;
using System.Text.Json.Nodes;

namespace Compositor.App;

public sealed partial class MainWindow
{
    private async Task<JsonObject> EditorShotAsync(JsonObject args, EditorDocument owner)
    {
        StopTimelinePlayback();
        RequireEditorIdle(allowTimeline: true);
        string path = args["path"]?.GetValue<string>() ?? "";
        if (!Path.IsPathFullyQualified(path) || !Path.GetExtension(path).Equals(".comp", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose an absolute path to a saved .comp shot.");
        int frame = EditorInt(args, "frame");
        Guid? replace = args["replaceLayerId"] is { } replacement ? Guid.Parse(replacement.GetValue<string>()) : null;
        string name = args["name"]?.GetValue<string>() ?? Path.GetFileNameWithoutExtension(path);

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(mediaLifetime.Token);
        deadline.CancelAfter(TimeSpan.FromMinutes(2));
        var source = new EditorDocument(await ProjectStore.LoadAsync(path, deadline.Token));
        Guid id = Guid.Empty;
        await QueueEditorActionAsync(owner, args, deadline.Token, () =>
        {
            var edit = owner.PrepareShotInsert(source, name, frame, replace, out id);
            if (!edit.Commit()) throw new InvalidOperationException("The destination project changed during shot insertion.");
        }, allowTimeline: true);
        ShowEditingWorkspace(true);
        SelectEditorLayer(owner, id);
        RefreshTimeline();
        RenderCanvas();
        return EditorResult(new { layerId = id, inFrame = frame, outFrame = frame + source.Snapshot.Manifest.Timeline!.DurationFrames });
    }
}
