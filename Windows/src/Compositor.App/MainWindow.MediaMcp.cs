using Compositor.Core;
using Compositor.Media;
using System.Text.Json.Nodes;

namespace Compositor.App;

public sealed partial class MainWindow
{
    private async Task<JsonObject> EditorMediaAsync(JsonObject args, EditorDocument owner)
    {
        string operation = args["operation"]?.GetValue<string>() ?? "";
        if (operation == "cancelExport") { timelineExportCancellation?.Cancel(); return EditorResult(EditorState()); }
        StopTimelinePlayback(); RequireEditorIdle(allowTimeline: true);
        if (operation == "import")
        {
            string path = Path.GetFullPath(args["path"]?.GetValue<string>() ?? throw new ArgumentException("Missing local media path."));
            if (!File.Exists(path)) throw new FileNotFoundException("Choose a local video or audio file.", path);
            await ImportMediaFileAsync(owner, path, args);
        }
        else if (operation == "export")
        {
            string path = EditorPath(args["path"]?.GetValue<string>(), ".mp4");
            if (File.Exists(path)) throw new ArgumentException("Choose a new MP4 output path.");
            if (!CanEditTimeline || Timeline is null || mediaExportWork is { IsCompleted: false }) throw new InvalidOperationException("Create a timeline and finish the current operation before exporting.");
            int inFrame = args["inFrame"]?.GetValue<int>() ?? 0;
            int outFrame = args["outFrame"]?.GetValue<int>() ?? Timeline.DurationFrames;
            if (inFrame < 0 || outFrame > Timeline.DurationFrames || inFrame >= outFrame)
                throw new ArgumentException("Export requires 0 <= inFrame < outFrame <= timeline duration.");
            mediaExportWork = ObserveMediaExportAsync(path, inFrame, outFrame);
            return EditorResult(new { requestId = mediaExportJobId, path, inFrame, outFrame, state = EditorState() });
        }
        else if (operation == "play") { ShowEditingWorkspace(true); await BeginTimelinePlaybackAsync(); }
        else if (operation != "pause")
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await QueueEditorActionAsync(owner, args, deadline.Token, () =>
            {
                bool changed;
                if(operation=="removeAsset") changed=owner.RemoveMediaAsset(Guid.Parse(args["assetId"]?.GetValue<string>()??""));
                else if (operation is "add" or "append")
                {
                    var assetId = Guid.Parse(args["assetId"]?.GetValue<string>() ?? "");
                    var source = owner.Snapshot.Manifest.Timeline?.Tracks.FirstOrDefault(track => track.Media?.AssetId == assetId);
                    var poster = source is not null && owner.Snapshot.Images.TryGetValue(source.LayerId, out var image) ? image : new Surface(1, 1);
                    var layer = owner.AddMediaClip(assetId, poster, operation == "append" ? owner.Snapshot.Manifest.Timeline?.DurationFrames ?? 0 : args["frame"]?.GetValue<int>() ?? timelineFrame);
                    changed = layer is not null; if (layer is not null) timelineLayer = layer.Id;
                }
                else
                {
                    Guid id = Guid.Parse(args["layerId"]?.GetValue<string>() ?? "");
                    changed = operation switch
                    {
                        "split" => owner.SplitMediaClip(id, args["frame"]?.GetValue<int>() ?? timelineFrame) is { } right && (timelineLayer = right.Id) is not null,
                        "delete" => owner.Snapshot.Manifest.Timeline?.Tracks.Any(track => track.LayerId == id && track.Media is not null) == true && owner.DeleteLayer(id),
                        "detachAudio" => owner.DetachMediaAudio(id) is { } detached && (timelineLayer = detached.Id) is not null,
                        "audio" => owner.SetMediaAudio(id, args["volume"]?.GetValue<double>() ?? 1, args["muted"]?.GetValue<bool>() ?? false,
                            args["fadeInFrames"]?.GetValue<int>() ?? 0, args["fadeOutFrames"]?.GetValue<int>() ?? 0),
                        _ => throw new ArgumentException("Use import, add, append, split, delete, audio, play, pause, export or cancelExport."),
                    };
                }
                if (!changed) throw new ArgumentException("Media edit was refused. Check the source, clip range and layer locks.");
            }, allowTimeline: true);
            if (timelineLayer is { } selected) SelectEditorLayer(owner, selected);
            ShowEditingWorkspace(true); RefreshTimeline(); RenderCanvas();
        }
        return EditorResult(EditorState());
    }

    private Task<ProjectSnapshot> EvaluateMediaPreviewAsync(ProjectSnapshot snapshot, int frame, int maximumEdge)
    {
        var provider = snapshot.Manifest.Media is { Count: > 0 } ? MediaFrames : null;
        var web = snapshot.Manifest.Layers.Any(layer => layer.WebScene is not null) ? WebScenes : null;
        return Task.Run(async () => await EvaluateWebScenesAsync(web, provider is null ? AnimationEvaluator.Evaluate(snapshot, frame)
            : await provider.EvaluateAsync(snapshot, frame, maximumEdge, mediaLifetime.Token), frame, mediaLifetime.Token));
    }
}
