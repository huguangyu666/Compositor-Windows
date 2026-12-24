#if DEBUG
using Compositor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Compositor.App;

public sealed partial class MainWindow
{
    internal async Task RunPuppetPinsProbeAsync()
    {
        var report = new Dictionary<string,object>();
        bool skeleton=Environment.GetEnvironmentVariable("COMPOSITOR_PROBE_PUPPET_SKELETON")=="1";int expectedPins=8;
        try
        {
            Require(await WaitUntilAsync(()=>RootGrid.XamlRoot is not null,5000),"The source editor did not attach.");
            string output=Environment.GetEnvironmentVariable("COMPOSITOR_PREFERENCES_DIRECTORY")??throw new InvalidOperationException("Use isolated preferences.");
            Directory.CreateDirectory(output); var root=ClothAnimationBackend.FindPuppetRoot()??throw new InvalidOperationException("Puppet Lab is unavailable.");
            var pixels=await WicImaging.DecodeSurfaceAsync(await File.ReadAllBytesAsync(Path.Combine(root,"studio/assets/characters/sweatshirt.png")));
            var scene=EditorDocument.Create(pixels.Width,pixels.Height);scene.SetVisible(scene.Snapshot.Manifest.Layers[0].Id,false);
            var source=scene.ImportImage(pixels,"Free pin character");OpenDocument(scene);ShowEditingWorkspace(false);await WaitForFramesAsync();
            Guid before=scene.CurrentHistoryId;var modal=new TaskCompletionSource<bool>();puppetPinsFailureProbe=ex=>modal.TrySetException(ex);
            puppetPinsDialogProbe=async dialog=>
            {
                try
                {
                    if(skeleton)
                    {
                        await dialog.DetectSkeletonAsync();Require(dialog.Recipe.BoneChains.Count>=2,"The detected skeleton has no complete limbs.");
                        expectedPins=dialog.Recipe.Pins.Count;var middle=dialog.Recipe.Pins.Single(pin=>pin.Id==dialog.Recipe.BoneChains[0].JointId);
                        dialog.MovePin(middle.Id,new(middle.X+.25,middle.Y+.25));
                    }
                    else
                    {
                        foreach(var point in new[]{new PointD(622,336),new(386,339),new(586,689),new(424,691),new(667,1334),new(410,1344)})dialog.AddPin(point,"fixed");
                        dialog.AddPin(new(727,690),"advanced");dialog.AddPin(new(291,692));
                    }
                    var bindWatch=Stopwatch.StartNew();await dialog.BindAsync();report["bindingMilliseconds"]=bindWatch.Elapsed.TotalMilliseconds;
                    Require(dialog.Recipe.Weights.Length>0,"The native source pins did not bind.");
                    var hand=dialog.Recipe.Pins.Single(pin=>skeleton?pin.Id==dialog.Recipe.BoneChains[0].TipId:pin.Kind=="advanced");dialog.Seek(36);dialog.MovePin(hand.Id,new(hand.X+10,hand.Y-8));
                    Require(await WaitUntilAsync(()=>dialog.PreviewReady,5000),"The edited pin pose was not displayed.");
                    await SaveWorkspaceCaptureAsync("puppet-pins-dialog.png",dialog);
                    string recipe=JsonSerializer.Serialize(dialog.Recipe,ManifestJson.CompactOptions);
                    var anchor=dialog.PreviewPoint(new(hand.X,hand.Y));double fitZoom=dialog.PreviewZoom;
                    dialog.ZoomPreview(fitZoom*3,anchor);var anchored=dialog.PreviewPoint(new(hand.X,hand.Y));
                    Require(Math.Abs(anchor.X-anchored.X)<1e-7&&Math.Abs(anchor.Y-anchored.Y)<1e-7,"Preview zoom lost its pointer anchor.");
                    dialog.PanPreview(new(41,-23));var roundtrip=dialog.PreviewSourcePoint(dialog.PreviewPoint(new(hand.X,hand.Y)));
                    Require(Math.Abs(roundtrip.X-hand.X)<1e-7&&Math.Abs(roundtrip.Y-hand.Y)<1e-7,"Preview pan changed source coordinates.");
                    dialog.SelectPin(hand.Id);dialog.FocusSelectedPin();
                    Require(await WaitUntilAsync(()=>dialog.PreviewReady,5000),"The focused preview was not displayed.");
                    Require(dialog.PreviewZoom>fitZoom&&dialog.PreviewPixels.Width<=1024&&dialog.PreviewPixels.Height<=1024,"Preview zoom did not use a bounded visible surface.");
                    await SaveWorkspaceCaptureAsync("puppet-pins-detail.png",dialog);
                    var timings=new List<double>{dialog.LastPreviewMilliseconds};
                    for(int tick=0;tick<10;tick++)
                    {dialog.Seek(25+tick);Require(await WaitUntilAsync(()=>dialog.PreviewReady,5000),"A zoomed pose preview stalled.");timings.Add(dialog.LastPreviewMilliseconds);}
                    report["focusedPreviewMilliseconds"]=timings;report["previewPixels"]=new[]{dialog.PreviewPixels.Width,dialog.PreviewPixels.Height};
                    dialog.FitPreview();dialog.Seek(36);Require(await WaitUntilAsync(()=>dialog.PreviewReady,5000),"Fit did not restore a displayed preview.");
                    Require(Math.Abs(dialog.PreviewZoom-fitZoom)<1e-8&&JsonSerializer.Serialize(dialog.Recipe,ManifestJson.CompactOptions)==recipe,
                        "Preview navigation changed fit, source pins or animation keys.");
                    report["previewAnchoredZoomPanFocusFitAndUnchangedRecipe"]="passed";
                    var primary=FilterFinishDescendants(dialog).OfType<Button>().Single(button=>button.Name=="PrimaryButton");
                    ((IInvokeProvider)new ButtonAutomationPeer(primary).GetPattern(PatternInterface.Invoke)).Invoke();modal.TrySetResult(true);
                }
                catch(Exception ex){dialog.Hide();modal.TrySetException(ex);}
            };
            Require(RaiseMenuItem.KeyboardAcceleratorTextOverride==LiveChords(nameof(RaiseMenuItem))[0].Label
                &&LowerMenuItem.KeyboardAcceleratorTextOverride==LiveChords(nameof(LowerMenuItem))[0].Label,
                "Symbol-key menu accelerators must use the editor's labels instead of WinUI's unsupported virtual-key formatter.");
            var layerMenu=new MenuBarItemAutomationPeer(LayerMenu);layerMenu.Expand();await Task.Delay(150);
            var pinCommand=LayerMenu.Items.OfType<MenuFlyoutItem>().Single(item=>item.Text==Loc.T("PK_Title")+"…");
            ((IInvokeProvider)new MenuFlyoutItemAutomationPeer(pinCommand).GetPattern(PatternInterface.Invoke)).Invoke();
            await modal.Task.WaitAsync(TimeSpan.FromMinutes(3));
            Require(await WaitUntilAsync(()=>!puppetEditorOpen,10000),"Free pin publication did not finish.");puppetPinsDialogProbe=null;
            var mesh=scene.Snapshot.Manifest.Timeline!.Tracks.Single().Mesh!;
            var editedPin=mesh.PinAnimation!.Pins.Single(pin=>skeleton?pin.Id==mesh.PinAnimation.BoneChains[0].TipId:pin.Kind=="advanced");
            Require(scene.Snapshot.Manifest.Version==(skeleton?20:19)&&mesh.PinAnimation.Pins.Count==expectedPins&&editedPin.Keys.Count==2,
                "Free pins or their independently placed keys were lost.");
            Require(scene.Undo()&&scene.CurrentHistoryId==before&&scene.Redo(),"Applying pin animation did not use one Undo.");
            report["nativeLayerMenuAndPinCommand"]="passed";report["freePinsNativePosePreviewAndOneUndo"]="passed";
            if(skeleton)
            {
                var animation=mesh.PinAnimation;var poses=PuppetPinDeformer.SamplePose(animation,36);
                foreach(var chain in animation.BoneChains)
                {
                    int r=animation.Pins.FindIndex(pin=>pin.Id==chain.RootId),j=animation.Pins.FindIndex(pin=>pin.Id==chain.JointId),t=animation.Pins.FindIndex(pin=>pin.Id==chain.TipId);
                    double Length(double ax,double ay,double bx,double by)=>Math.Sqrt((ax-bx)*(ax-bx)+(ay-by)*(ay-by));
                    foreach(var (a,b) in new[]{(r,j),(j,t)})Require(Math.Abs(Length(poses[a].X,poses[a].Y,poses[b].X,poses[b].Y)
                        -Length(animation.Pins[a].X,animation.Pins[a].Y,animation.Pins[b].X,animation.Pins[b].Y))<.0001,"A skeleton bone stretched.");
                }
                report["detectedCorrectedSkeletonAndNativeBoneLengths"]="passed";
            }
            var evaluation=new List<double>();
            foreach(int at in new[]{0,12,24,36,60}){var watch=Stopwatch.StartNew();PuppetPinDeformer.Evaluate(mesh,at/24d);evaluation.Add(watch.Elapsed.TotalMilliseconds);}
            report["nativePinEvaluationMilliseconds"]=evaluation;
            var moved=AnimationEvaluator.Evaluate(scene.Snapshot,36).Images[source.Id].Pixels.ToArray();
            Require(!moved.AsSpan().SequenceEqual(pixels.Pixels),"Pin keyframes did not deform the actual character.");
            string path=Path.Combine(output,"FreePuppet.comp");await ProjectStore.SaveAsync(scene.CaptureSave().Snapshot,path);
            var loaded=await ProjectStore.LoadAsync(path);Require(AnimationEvaluator.Evaluate(loaded,36).Images[source.Id].Pixels.AsSpan().SequenceEqual(moved),"Native saved pin playback changed pixels.");
            report["saveReopenNativePinsAndPixels"]="passed";
            var state=EditorState();var pin=editedPin;Guid history=scene.CurrentHistoryId;
            var response=await HandleEditorToolAsync(new(){["tool"]="editor_puppet",["arguments"]=new JsonObject{["documentToken"]=state["documentToken"]!.DeepClone(),["revision"]=state["revision"]!.DeepClone(),
                ["operation"]="keyframe",["layerId"]=source.Id.ToString(),["pinId"]=pin.Id.ToString(),["frame"]=60,["x"]=pin.X+6,["y"]=pin.Y-4,["rotation"]=skeleton?0:2}});
            Require(response["isError"]?.GetValue<bool>()!=true&&scene.Undo()&&scene.CurrentHistoryId==history,"MCP pin keys did not share the document's Undo.");
            report["mcpIndependentPinKeyAndUndo"]="passed";
            ShowEditingWorkspace(true);await WaitForFramesAsync();Require(TimelineRows.Count==1&&LayerMenu.Visibility==Visibility.Collapsed,"Pin editing leaked internal layers into the clip workspace.");
            EditTimelineSource();await WaitForFramesAsync();Require(!editingWorkspace&&CanEditSelectionBaseState,"Clip source editing did not reopen the pin artwork.");
            report["clipSourceSeparation"]="passed";report["sampleProject"]=path;report["status"]="passed";
        }
        catch(Exception ex){report["status"]="failed";report["error"]=ex.ToString();}
        finally{puppetPinsDialogProbe=null;puppetPinsFailureProbe=null;WriteProbeReport("puppet-pins-probe.json",report);forceClose=true;Close();}
    }
}
#endif
