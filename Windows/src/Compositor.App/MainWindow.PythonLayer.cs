using Compositor.Core;
using System.Text.Json.Nodes;

namespace Compositor.App;

public sealed partial class MainWindow
{
    private async void OnImportPythonLayer(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        if (document is not { } owner) return;
        try
        {
            StopTimelinePlayback();
            var args = EditorState();
            var picker = new Windows.Storage.Pickers.FileOpenPicker();
            picker.FileTypeFilter.Add(".json");
            InitializeWithWindow(picker);
            var file = await picker.PickSingleFileAsync();
            if (file is null || !ReferenceEquals(document, owner)) return;
            if (!file.Name.Equals("layer.json", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Choose layer.json.");
            args["operation"] = "create";
            args["path"] = System.IO.Path.GetDirectoryName(file.Path);
            await EditorPythonLayerAsync(args, owner);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!windowClosed) Report(Loc.T("MD_Error"), ex); }
    }

    private async Task<JsonObject> EditorPythonLayerAsync(JsonObject args, EditorDocument owner)
    {
        string? operation = args["operation"]?.GetValue<string>();
        Guid? id = operation == "create" ? null : Guid.Parse(args["layerId"]?.GetValue<string>()
            ?? throw new ArgumentException("Provide layerId."));
        if (operation == "get")
        {
            var python = owner.PythonFor(id!.Value) ?? throw new ArgumentException("Choose a Python layer.");
            return EditorResult(new { layerId = id, source = python.Source, width = python.Poster.Width,
                height = python.Poster.Height, frames = python.Count, fps = python.Fps });
        }
        if (operation is not ("create" or "update")) throw new ArgumentException("Use create, update or get.");
        string path = args["path"]?.GetValue<string>() ?? throw new ArgumentException("Provide a rendered bundle directory.");
        StopTimelinePlayback();
        RequireEditorIdle(allowTimeline: true);
        int start = args["frame"]?.GetValue<int>() ?? timelineFrame;
        var token = mediaLifetime.Token;
        var bundle = await Task.Run(() => PythonLayer.ReadBundle(path, token), token);
        RequireEditorTarget(args);
        await QueueEditorActionAsync(owner, args, token, () =>
        {
            var layer = owner.PutPythonLayer(bundle, id, args["name"]?.GetValue<string>() ?? "Python", start)
                ?? throw new ArgumentException("Check layer locks, frame budget, size, frame count and fps.");
            id = layer.Id;
        }, allowTimeline: true);
        SelectEditorLayer(owner, id!.Value);
        RefreshTimeline();
        RenderCanvas();
        return EditorResult(EditorState());
    }
}
