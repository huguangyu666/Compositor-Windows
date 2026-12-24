using Compositor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Compositor.App;

public sealed partial class MainWindow
{
    private WebSceneRenderer? webScenes;
    private bool webSceneWorking;
    private WebSceneRenderer WebScenes => webScenes ??= new(DispatcherQueue);

    private static async Task<ProjectSnapshot> EvaluateWebScenesAsync(WebSceneRenderer? renderer, ProjectSnapshot evaluated, int frame, CancellationToken cancellation, int previewEdge = 0)
    {
        if (renderer is null) return evaluated;
        Dictionary<Guid, Surface>? images = null;
        var visible=DrawOrder.Resolve(evaluated.Manifest.Layers).Visible;
        foreach (var layer in evaluated.Manifest.Layers)
        {
            if (layer.WebScene is not { } source || !visible.Contains(layer.Id)) continue;
            var timeline = evaluated.Manifest.Timeline;
            int start = timeline?.Tracks.FirstOrDefault(track => track.LayerId == (layer.AnimationSourceId ?? layer.Id))?.InFrame ?? 0;
            var pixels = await renderer.RenderAsync(source, frame, timeline?.FramesPerSecond ?? 24, start, cancellation, previewEdge);
            images ??= new(evaluated.Images); images[layer.Id] = pixels;
        }
        return images is null ? evaluated : new() { Manifest = evaluated.Manifest, Images = images, Masks = evaluated.Masks, MediaFiles = evaluated.MediaFiles };
    }

    private async Task<JsonObject> EditorWebSceneAsync(JsonObject args, EditorDocument owner)
    {
        string operation = args["operation"]?.GetValue<string>() ?? "";
        Guid? id = args["layerId"] is { } layerId ? Guid.Parse(layerId.GetValue<string>()) : null;
        var layer = id is { } selected ? owner.Snapshot.Manifest.Layers.FirstOrDefault(l => l.Id == selected) : null;
        if (operation == "get") return EditorResult(new { layerId = id, source = JsonSerializer.SerializeToNode(layer?.WebScene
            ?? throw new ArgumentException("Choose a web scene layer."), ManifestJson.Options) });
        StopTimelinePlayback(); RequireEditorIdle(allowTimeline: true);
        WebSceneSource source;
        if (operation == "rasterize") source = layer?.WebScene ?? throw new ArgumentException("Choose a web scene layer.");
        else if (operation is "create" or "update") source = new()
        {
            Html = args["html"]?.GetValue<string>() ?? throw new ArgumentException("Provide self-contained HTML."),
            Width = args["width"]?.GetValue<int>() ?? layer?.WebScene?.Width ?? owner.Snapshot.Manifest.Width,
            Height = args["height"]?.GetValue<int>() ?? layer?.WebScene?.Height ?? owner.Snapshot.Manifest.Height,
        };
        else throw new ArgumentException("Use create, update, get or rasterize.");
        if (!source.IsValid) throw new ArgumentException("Web scenes require nonempty HTML up to 256 KiB, sides up to 4096 and at most 8847360 pixels.");
        if (operation == "update" && layer?.WebScene == source) return EditorResult(EditorState());
        if (operation == "update" && layer?.WebScene is null) throw new ArgumentException("Choose a web scene layer.");
        int frame = operation == "rasterize" && TimelinePreviewActive ? timelineFrame : 0;
        int start = operation == "rasterize" ? owner.Snapshot.Manifest.Timeline?.Tracks.FirstOrDefault(t => t.LayerId == id)?.InFrame ?? 0 : 0;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(mediaLifetime.Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(25));
        Surface pixels;
        webSceneWorking = true;
        try { pixels = await WebScenes.RenderAsync(source, frame, owner.Snapshot.Manifest.Timeline?.FramesPerSecond ?? 24, start, deadline.Token); }
        finally { webSceneWorking = false; }
        // Rendering can yield for a slow script. Recheck owner/revision before publishing one undo step.
        RequireEditorTarget(args);
        Guid? resultId = id;
        await QueueEditorActionAsync(owner, args, deadline.Token, () =>
        {
            bool changed;
            if (operation == "create") { var created = owner.AddWebScene(source, pixels, args["name"]?.GetValue<string>() ?? Loc.T("WS_Name")); resultId = created?.Id; changed = created is not null; }
            else changed = id is { } target && (operation == "update" ? owner.UpdateWebScene(target, source, pixels) : owner.RasterizeWebScene(target, pixels));
            if (!changed) throw new ArgumentException("Web scene edit was refused. Check layer kind, dimensions and locks.");
        }, allowTimeline: true);
        if (resultId is { } active) SelectEditorLayer(owner, active);
        RefreshTimeline(); RenderCanvas(); return EditorResult(EditorState());
    }

    private const string StarterWebScene = """
        <svg width="100%" height="100%" viewBox="0 0 640 360">
          <circle id="orb" cx="320" cy="180" r="60" fill="#63d6ca"/>
        </svg>
        <script>
        window.renderFrame = ({time}) => {
          document.getElementById('orb').setAttribute('cx', 320 + Math.sin(time * 2) * 150);
        };
        </script>
        """;

    private async void OnWebScene(object sender, RoutedEventArgs e)
    {
        if (document is not { } owner) return;
        StopTimelinePlayback();
        try
        {
            RequireEditorIdle(allowTimeline: true);
            var current = owner.Snapshot.Manifest.Layers.FirstOrDefault(l => l.Id == owner.Snapshot.Manifest.ActiveLayerId);
            bool edit = (sender as MenuFlyoutItem)?.Tag as string == "edit";
            if (edit && current?.WebScene is null) throw new ArgumentException(Loc.T("WS_Select"));
            var source = edit ? current!.WebScene! : new() { Html = StarterWebScene, Width = 640, Height = 360 };
            var body = new StackPanel { Spacing = 10, Width = 680 };
            var dimensions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
            var width = new NumberBox { Header = Loc.T("WS_Width"), Value = source.Width, Minimum = 1, Maximum = WebSceneSource.MaxSide, Width = 140 };
            var height = new NumberBox { Header = Loc.T("WS_Height"), Value = source.Height, Minimum = 1, Maximum = WebSceneSource.MaxSide, Width = 140 };
            dimensions.Children.Add(width); dimensions.Children.Add(height); body.Children.Add(dimensions);
            body.Children.Add(new TextBlock { Text = Loc.T("WS_Help"), TextWrapping = TextWrapping.Wrap });
            var code = new TextBox { Text = source.Html, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, Height = 360, FontFamily = new FontFamily("Consolas"), MaxLength = WebSceneSource.MaxSourceBytes };
            ScrollViewer.SetHorizontalScrollBarVisibility(code, ScrollBarVisibility.Auto); ScrollViewer.SetVerticalScrollBarVisibility(code, ScrollBarVisibility.Auto); body.Children.Add(code);
            var error = new TextBlock { TextWrapping = TextWrapping.Wrap }; body.Children.Add(error);
            var dialog = new ContentDialog { XamlRoot = RootGrid.XamlRoot, Title = Loc.T(edit ? "WS_Edit" : "WS_Add"), Content = body,
                PrimaryButtonText = Loc.T("WS_Apply"), CloseButtonText = Loc.T("WS_Cancel") };
            dialog.Resources["ContentDialogMaxWidth"] = 760d;
            var state = EditorState(); bool applied = false;
            bool applying = false;
            dialog.CloseButtonClick += (_, click) => click.Cancel = applying;
            dialog.PrimaryButtonClick += async (_, click) =>
            {
                var deferral = click.GetDeferral(); click.Cancel = true; dialog.IsPrimaryButtonEnabled = false; applying = true;
                try
                {
                    var args = new JsonObject { ["operation"] = edit ? "update" : "create", ["html"] = code.Text,
                        ["width"] = (int)width.Value, ["height"] = (int)height.Value, ["documentToken"] = state["documentToken"]!.DeepClone(), ["revision"] = state["revision"]!.DeepClone() };
                    if (edit) args["layerId"] = current!.Id.ToString();
                    await EditorWebSceneAsync(args, owner); applied = true; click.Cancel = false;
                }
                catch (Exception ex) { error.Text = ex.Message; }
                finally { applying = false; dialog.IsPrimaryButtonEnabled = true; deferral.Complete(); }
            };
            await dialog.ShowAsync(); if (applied) SetStatus(Loc.T("WS_Applied"));
        }
        catch (Exception ex) { Report(Loc.T("WS_Error"), ex); }
    }

    private async void OnRasterizeWebScene(object sender, RoutedEventArgs e)
    {
        if (document is not { } owner || owner.Snapshot.Manifest.ActiveLayerId is not { } id) return;
        try
        {
            var args = EditorState(); args["operation"] = "rasterize"; args["layerId"] = id.ToString();
            await EditorWebSceneAsync(args, owner);
        }
        catch (Exception ex) { Report(Loc.T("WS_Error"), ex); }
    }
}
