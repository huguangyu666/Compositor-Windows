using Compositor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Compositor.App;

public sealed partial class MainWindow
{
#if DEBUG
    private Func<PuppetPinDialog,Task>? puppetPinsDialogProbe;
    private Action<Exception>? puppetPinsFailureProbe;
#endif
    private ProjectLayerRecord? PuppetPinSource(EditorDocument owner, Guid? id)
    {
        var layers = owner.Snapshot.Manifest.Layers; var layer = layers.FirstOrDefault(layer=>layer.Id==id);
        if (layer?.IsGroupOrFalse != true) return layer;
        var candidates = owner.Snapshot.Manifest.Timeline?.Tracks.Where(track=>track.Mesh is not null && Inside(track.LayerId)).Take(2).ToArray();
        return candidates?.Length == 1 ? layers.First(candidate=>candidate.Id==candidates[0].LayerId) : null;
        bool Inside(Guid child)
        { for(int depth=0;depth<64;depth++){if(child==id)return true;if(layers.FirstOrDefault(item=>item.Id==child)?.ParentId is not {} parent)return false;child=parent;}return false; }
    }

    private async void OnPuppetPins(object sender, RoutedEventArgs e)
    {
        if (document is not { } owner || ProjectEditsInFlight) return;
        var layer = PuppetPinSource(owner,selectedLayerId);
        if(layer is null) {SetStatus(Loc.T("PK_SelectRaster"));return;}
        if(layer.Text is not null||layer.Shape is not null||layer.WebScene is not null||!owner.CanEditLayer(layer.Id,LayerLocks.Pixels)
            ||!owner.Snapshot.Images.TryGetValue(layer.Id,out var image)||owner.Snapshot.Manifest.Timeline?.Tracks.Any(track=>track.LayerId==layer.Id&&track.Media is not null)==true)
        {SetStatus(Loc.T("PK_SelectRaster"));return;}
        Guid history=owner.CurrentHistoryId; var retired=documentRetired.Task;
        bool Current()=>!windowClosed&&!retired.IsCompleted&&ReferenceEquals(document,owner)&&owner.CurrentHistoryId==history;
        puppetEditorOpen=true;
        try
        {
            var existing=owner.Snapshot.Manifest.Timeline?.Tracks.FirstOrDefault(track=>track.LayerId==layer.Id)?.Mesh;
            var dialog=new PuppetPinDialog(RootGrid.XamlRoot,image,existing?.PinAnimation is null?null:existing,Current);
#if DEBUG
            dialog.Opened+=async(_,_)=>{if(puppetPinsDialogProbe is {} inspect)await inspect(dialog);};
#endif
            if(await dialog.ShowAsync()==ContentDialogResult.Primary&&dialog.Prepared is {} prepared&&Current())
            {
                if(!owner.SetPuppetPinAnimation(layer.Id,prepared))throw new InvalidOperationException(Loc.T("PK_InvalidMotion"));
                SelectEditorLayer(owner,layer.Id); RefreshAll(); ShowTimeline(true);timelinePreview.IsChecked=true;SeekTimeline(timelineFrame);RenderCanvas();
            }
        }
        catch(OperationCanceledException){}
        catch(Exception ex)
        {
#if DEBUG
            puppetPinsFailureProbe?.Invoke(ex);
#endif
            if(!windowClosed)Report(Loc.T("PK_Title"),ex);
        }
        finally{puppetEditorOpen=false;if(!windowClosed)RefreshAll();}
    }
}
