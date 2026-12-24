using Compositor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Compositor.App;

public sealed partial class MainWindow
{
    private bool puppetEditorOpen;
    private sealed record PuppetEditorInput(Surface Source, MaskSurface? Mask, PuppetRig? Rig, Guid? ExistingLayer, Guid? Parent);
#if DEBUG
    private Func<PuppetAnimationDialog, Task>? puppetDialogProbe;
    private Action<Exception>? puppetDialogFailureProbe;
#endif

    private Guid? PuppetLayer(EditorDocument owner, Guid? selected)
    {
        if (owner.Snapshot.Manifest.Timeline is not { } timeline) return null;
        bool Included(Guid layer)
        {
            for (int depth = 0; depth < 64; depth++)
            {
                if (layer == selected) return true;
                if (owner.Snapshot.Manifest.Layers.FirstOrDefault(item => item.Id == layer)?.ParentId is not { } parent) return false;
                layer = parent;
            }
            return false;
        }
        var found = timeline.Tracks.Where(track => track.Mesh?.Puppet is not null && Included(track.LayerId)).Take(2).ToArray();
        return found.Length == 1 ? found[0].LayerId : null;
    }

    private async Task<PuppetEditorInput> CapturePuppetInputAsync(EditorDocument owner, Guid? selected, CancellationToken cancellation)
    {
        var capture = owner.CaptureSave().Snapshot;
        if (PuppetLayer(owner, selected) is { } existing)
        {
            var mesh = capture.Manifest.Timeline!.Tracks.First(track => track.LayerId == existing).Mesh!;
            return new(capture.Images[existing], null, mesh.Puppet!.Clone(), existing, null);
        }
        if (TimelinePreviewActive) throw new InvalidOperationException(Loc.T("PP_EnterSource"));
        var snapshot = SourceEditingSnapshot(capture);
        Selection? selection = owner.ActiveSelection;
        if (selection is null && selected is { } layerId && snapshot.Manifest.Layers.FirstOrDefault(layer => layer.Id == layerId) is { } layer
            && layer.MaskEnabled != false && snapshot.Masks.TryGetValue(layerId, out var mask))
        {
            var inverse = new MaskSurface(mask.Width, mask.Height, mask.Pixels.Select(value => (byte)(255 - value)).ToArray());
            selection = RasterSelection.FromMask(snapshot.Manifest.Width, snapshot.Manifest.Height, inverse, layer.MaskPlacement ?? layer.Transform);
            layer.MaskEnabled = false;
        }
        var parent = SourceEditingGroup;
        return await Task.Run(() =>
        {
            var source = new CanvasCompositor(snapshot).Render(); MaskSurface? coverage = null;
            if (selection is not null)
            {
                coverage = new(source.Width, source.Height);
                for (int y = 0; y < source.Height; y++)
                { cancellation.ThrowIfCancellationRequested(); for (int x = 0; x < source.Width; x++) coverage.Pixels[y * source.Width + x] = selection.CoverageAt(x, y); }
            }
            return new PuppetEditorInput(source, coverage, null, null, parent);
        }, cancellation);
    }

    private Guid PublishPuppet(EditorDocument owner, PuppetEditorInput input, PreparedPuppetAnimation prepared)
    {
        Guid layer;
        if (input.ExistingLayer is { } existing)
        { if (!owner.UpdatePuppetAnimation(existing, prepared.Mesh)) throw new InvalidOperationException(Loc.T("PP_Failed")); layer = existing; }
        else layer = owner.ImportPuppetAnimation(prepared.Background, prepared.Foreground, prepared.Mesh, Loc.T("PP_Title"), input.Parent);
        compositionContentRevision++; SelectEditorLayer(owner, layer); RefreshAll();
        ShowTimeline(true); timelinePreview.IsChecked = true; SeekTimeline(timelineFrame); RefreshTimelineMode(); RenderCanvas(); return layer;
    }

    private async void OnPuppetAnimation(object sender, RoutedEventArgs e)
    {
        if (document is not { } owner || ProjectEditsInFlight) return;
        Guid history = owner.CurrentHistoryId; var selection = owner.ActiveSelection; var retired = documentRetired.Task;
        bool Current() => !windowClosed && !retired.IsCompleted && ReferenceEquals(owner, document) && owner.CurrentHistoryId == history && ReferenceEquals(owner.ActiveSelection, selection);
        puppetEditorOpen = true; using var cancellation = new CancellationTokenSource();
        try
        {
            var input = await CapturePuppetInputAsync(owner, selectedLayerId, cancellation.Token); if (!Current()) return;
            var dialog = new PuppetAnimationDialog(RootGrid.XamlRoot, input.Source, input.Mask, input.Rig, Current);
#if DEBUG
            dialog.Opened += async (_, _) => { if (puppetDialogProbe is { } inspect) await inspect(dialog); };
#endif
            if (await dialog.ShowAsync() == ContentDialogResult.Primary && dialog.Prepared is { } prepared && Current())
                PublishPuppet(owner, input, prepared);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
#if DEBUG
            puppetDialogFailureProbe?.Invoke(ex);
#endif
            if (!windowClosed) Report(Loc.T("PP_Failed"), ex);
        }
        finally { puppetEditorOpen = false; if (!windowClosed) RefreshAll(); }
    }
}
