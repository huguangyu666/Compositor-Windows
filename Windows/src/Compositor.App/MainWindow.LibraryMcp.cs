using Compositor.Core;
using System.Text.Json.Nodes;

namespace Compositor.App;

public sealed partial class MainWindow
{
    private async Task<JsonObject> EditorLibraryAsync(JsonObject args, EditorDocument owner)
    {
        string operation = args["operation"]?.GetValue<string>() ?? "";
        if (operation == "list")
        {
            var items = await Task.Run(async () => await compositionLibrary.ListAsync(mediaLifetime.Token));
            return EditorResult(new { assets = items.Select(item => new { assetId = item.Id, item.Name, item.Width, item.Height,
                item.LayerCount, kind = "composition", path = compositionLibrary.ProjectPath(item) }) });
        }
        StopTimelinePlayback(); RequireEditorIdle(allowTimeline: true);
        if (operation == "publish")
        {
            if (libraryPublishing) throw new InvalidOperationException("A library publication is already running.");
            var snapshot = owner.CaptureSave().Snapshot;
            if (args["layerId"] is { } groupNode)
            {
                Guid group = Guid.Parse(groupNode.GetValue<string>());
                if (snapshot.Manifest.Layers.FirstOrDefault(layer => layer.Id == group)?.IsGroupOrFalse != true)
                    throw new ArgumentException("Publishing a layer requires a native composition group.");
                snapshot = CompositionPreview.Scope(snapshot, group);
            }
            else snapshot = SourceEditingSnapshot(snapshot);
            if (!CanPublishNativeComposition(snapshot, owner)) throw new ArgumentException("Library publishing currently supports static native artwork; animation, media and web scenes are not flattened.");
            string name = args["name"]?.GetValue<string>() ?? Path.GetFileNameWithoutExtension(workspace.Current.Title);
            libraryPublishing = true;
            try
            {
                var item = await Task.Run(async () => await compositionLibrary.PublishAsync(snapshot, CompositionPreview.Render(snapshot), name, mediaLifetime.Token));
                await RefreshCompositionLibraryAsync();
                return EditorResult(new { assetId = item.Id, item.Name, path = compositionLibrary.ProjectPath(item), state = EditorState() });
            }
            finally { libraryPublishing = false; if (!windowClosed) RefreshMediaControls(); }
        }
        if (operation == "newSequence")
        {
            CreateLibrarySequence(args["width"]?.GetValue<int>() ?? owner.Snapshot.Manifest.Width,
                args["height"]?.GetValue<int>() ?? owner.Snapshot.Manifest.Height);
            return EditorResult(new { state = EditorState() });
        }
        if (!Guid.TryParse(args["assetId"]?.GetValue<string>(), out var id)) throw new ArgumentException("Choose assetId from editor_library list.");
        var asset = (await compositionLibrary.ListAsync(mediaLifetime.Token)).FirstOrDefault(item => item.Id == id)
            ?? throw new ArgumentException("Library asset not found.");
        RequireEditorTarget(args); RequireEditorIdle(allowTimeline: true);
        if (operation == "openOriginal")
        {
            await OpenProjectAsync(compositionLibrary.ProjectPath(asset)); return EditorResult(new { state = EditorState() });
        }
        if (operation != "insert") throw new ArgumentException("Use list, publish, newSequence, insert or openOriginal.");
        string target = args["target"]?.GetValue<string>() ?? (editingWorkspace ? "timeline" : "canvas");
        if (target is not "canvas" and not "timeline") throw new ArgumentException("target must be canvas or timeline.");
        ShowEditingWorkspace(target == "timeline");
        var blank = new Surface(1, 1);
        var itemView = compositionLibraryItems.FirstOrDefault(item => item.Asset.Id == id) ?? new(asset, blank, MediaBitmap(blank));
        var inserted = await InsertLibraryDesignAsync(itemView, args["frame"]?.GetValue<int>() ?? timelineFrame, target == "timeline", args["durationFrames"]?.GetValue<int>())
            ?? throw new InvalidOperationException("The composition could not be inserted; check source support and document limits.");
        return EditorResult(new { assetId = id, layerId = inserted, state = EditorState() });
    }
}
