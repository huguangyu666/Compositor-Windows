#if DEBUG
using Compositor.Core;
using Microsoft.UI.Xaml;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;

namespace Compositor.App;

public sealed partial class MainWindow
{
    internal async Task RunWorkspaceModesProbeAsync()
    {
        var report = new Dictionary<string, object>();
        try
        {
            ResetTabsForProbe(); var scene = EditorDocument.Create(320, 180);
            var pixels = new Surface(40, 40); Array.Fill(pixels.Pixels, (byte)255);
            var layer = scene.ImportImage(pixels, "Animated graphic"); scene.SetAnimationSettings(120, 30, true);
            scene.SetAnimationKeys(layer.Id, 0, new Dictionary<AnimationProperty, double> { [AnimationProperty.PositionX] = 20 });
            scene.SetAnimationKeys(layer.Id, 90, new Dictionary<AnimationProperty, double> { [AnimationProperty.PositionX] = 240 });
            OpenDocument(scene); ShowEditingWorkspace(true); SeekTimeline(45); await WaitForFramesAsync();
            Require(layersTab.Visibility == Visibility.Collapsed && historyTab.Visibility == Visibility.Collapsed && LayerMenu.Visibility == Visibility.Collapsed,
                "The editing workspace still exposes image-layer controls.");
            Require(TimelineRows.Count == 1 && TimelineRows[0].Id == layer.Id, "Untracked canvas background leaked into the clip timeline.");
            RootGrid.UpdateLayout(); ZoomTimeline(1.35); await WaitForFramesAsync();
            var before = presented!.GetPixelBytes(); var history = scene.CurrentHistoryId; Guid? selected = selectedLayerId;
            double zoom = timelinePixelsPerFrame;
            ShowEditingWorkspace(false); await WaitForFramesAsync();
            Require(!editingWorkspace && TimelinePreviewActive && timelineFrame == 45 && before.SequenceEqual(presented!.GetPixelBytes()),
                "Switching to Image & Design changed the viewed frame or reverted to source pixels.");
            Require(ReferenceEquals(document, scene) && scene.CurrentHistoryId == history && selectedLayerId == selected && ToolRailHost.Visibility == Visibility.Visible,
                "Workspace switching changed document ownership, history, selection or tools.");
            ShowEditingWorkspace(true); await WaitForFramesAsync();
            Require(timelineFrame == 45 && timelinePixelsPerFrame == zoom, $"Returning to editing reset frame {timelineFrame}/45 or timeline zoom {timelinePixelsPerFrame}/{zoom}.");
            var first = workspace.Current; var second = new ProjectWorkspaceTab { Document = EditorDocument.Create(64, 48) }; workspace.Tabs.Add(second);
            Require(SwitchProjectTab(second.Id), "Could not switch to the second document."); await WaitForFramesAsync();
            ShowEditingWorkspace(false); await WaitForFramesAsync();
            Require(SwitchProjectTab(first.Id), "Could not restore the animation document."); await WaitForFramesAsync();
            Require(editingWorkspace && timelineFrame == 45 && TimelinePreviewActive && selectedLayerId == selected,
                "Document tabs lost their workspace/frame/selection state.");
            var background = scene.Snapshot.Manifest.Layers[0];
            var state = EditorState();
            await HandleEditorToolAsync(new() { ["tool"] = "editor_timeline", ["arguments"] = new JsonObject
            {
                ["documentToken"] = state["documentToken"]!.DeepClone(), ["revision"] = state["revision"]!.DeepClone(),
                ["operation"] = "keyframe", ["layerId"] = background.Id.ToString(), ["frame"] = 45,
                ["values"] = new JsonObject { ["opacity"] = .75 },
            } });
            await WaitForFramesAsync();
            Require(selectedLayerId == background.Id && timelineLayer == background.Id && scene.Snapshot.Manifest.ActiveLayerId == background.Id,
                "MCP keyframes left the canvas, timeline and inspector selecting different layers.");
            report["mcpSelectionSynchronization"] = "passed";
            timelinePreview.IsChecked = false; RefreshTimelineMode(); RenderCanvas(); await WaitForFramesAsync();
            transformAutoSelect = true;
            Require(PickTransformLayer(new(30, 20), Windows.System.VirtualKeyModifiers.None) && selectedLayerId == layer.Id
                && timelineLayer == layer.Id && timelineSelectionLabel.Text == layer.Name,
                "Canvas selection did not update the timeline and clip inspector.");
            SelectEditorLayer(scene, background.Id); await WaitForFramesAsync();
            Require(timelineLayer == background.Id && timelineSelectionLabel.Text == background.Name,
                "Layer selection did not update the timeline inspector.");
            report["canvasAndLayerSelectionSynchronization"] = "passed";
            double scale = RootGrid.XamlRoot.RasterizationScale;
            AppWindow.Resize(new Windows.Graphics.SizeInt32((int)(1268 * scale), (int)(740 * scale)));
            await Task.Delay(100); await WaitForFramesAsync(); RootGrid.UpdateLayout();
            report["compactLayout"] = new { rootHeight = RootGrid.ActualHeight, previewHeight = CanvasScroll.ActualHeight,
                timelineHeight = timelineCanvas.ActualHeight, trackHeight = TimelineTrackHeight };
            Require(MediaBinHost.ActualWidth >= RootGrid.ActualWidth * .26 && CanvasScroll.ActualWidth >= RootGrid.ActualWidth * .32,
                $"Editing needs a source browser and player: media={MediaBinHost.ActualWidth}, player={CanvasScroll.ActualWidth}, root={RootGrid.ActualWidth}.");
            Require((object)mediaList is GridView && FilterFinishDescendants(MediaBinHost).OfType<Button>().Any(button => button.Name == "MediaEmptyImport"),
                "The source browser needs a thumbnail gallery and a direct import action in its empty state.");
            var categoryOffset = myDesignsTab.TransformToVisual(projectMaterialsTab).TransformPoint(new(0, 0));
            Require(categoryOffset.X >= projectMaterialsTab.ActualWidth && Math.Abs(categoryOffset.Y) < 2
                    && libraryCategories.Orientation == Orientation.Horizontal && libraryNavigationColumn.Width.Value == 0,
                "Source categories should form one horizontal row above the search box, not a vertical column.");
            Require(CanvasScroll.ActualHeight >= 240 && timelineCanvas.ActualHeight >= TimelineRulerHeight + TimelineTrackHeight,
                $"Default editing layout crowded the preview: preview={CanvasScroll.ActualHeight}, timeline={timelineCanvas.ActualHeight}.");
            Require(ReferenceEquals(PreviewTransportHost.Child, timelineTransport) && TimelineHost.ActualWidth >= RootGrid.ActualWidth - 16,
                "The player should own playback controls above a full-width timeline.");
            report["sourceGalleryNavigationPlayerAndFullWidthTimeline"] = "passed";
            Button SourceControl(string name) => FilterFinishDescendants(RootGrid).OfType<Button>().FirstOrDefault(button => button.Name == name)
                ?? throw new InvalidOperationException("Missing source editing control: " + name);
            static void Invoke(Button button) => ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke();
            SelectEditorLayer(scene, layer.Id); timelinePreview.IsChecked = true; SeekTimeline(45); ShowEditingWorkspace(true);
            await WaitForFramesAsync(); double returnZoom = timelinePixelsPerFrame; var sourceHistory = scene.CurrentHistoryId;
            Invoke(SourceControl("TimelineEditSource")); await WaitForFramesAsync();
            Require(!editingWorkspace && !TimelinePreviewActive && timelineFrame == 45 && selectedLayerId == layer.Id
                && ToolRailHost.Visibility == Visibility.Visible && !TimelineEditingBlocked && scene.CurrentHistoryId == sourceHistory,
                "Editing source artwork changed the animation position, selection or history.");
            var sourcePixels = scene.Snapshot.Images[layer.Id].Pixels.ToArray();
            scene.FillPixels(layer.Id, 230, 80, 40); await WaitForFramesAsync(); var editedHistory = scene.CurrentHistoryId;
            Invoke(SourceControl("ReturnToTimeline")); await WaitForFramesAsync();
            Require(editingWorkspace && TimelinePreviewActive && timelineFrame == 45 && selectedLayerId == layer.Id
                && timelinePixelsPerFrame == returnZoom && scene.CurrentHistoryId == editedHistory
                && scene.Snapshot.Manifest.Timeline!.Tracks.First(track => track.LayerId == layer.Id).PositionX.Count == 2,
                "Returning to motion lost the original frame, keys, zoom or shared history.");
            scene.Undo(); await WaitForFramesAsync();
            Require(scene.Snapshot.Images[layer.Id].Pixels.SequenceEqual(sourcePixels), "Source edits did not use the existing Undo history.");
            Invoke(SourceControl("TimelineEditSource")); await WaitForFramesAsync();
            Require(SwitchProjectTab(second.Id), "Could not park source editing."); await WaitForFramesAsync();
            Require(SourceControl("ReturnToTimeline").Visibility == Visibility.Collapsed, "The return action leaked into another document.");
            Require(SwitchProjectTab(first.Id), "Could not restore source editing."); await WaitForFramesAsync();
            Require(!editingWorkspace && !TimelinePreviewActive && SourceControl("ReturnToTimeline").Visibility == Visibility.Visible,
                "Project tabs lost their source editing return context.");
            ShowEditingWorkspace(true); await WaitForFramesAsync();
            Require(TimelinePreviewActive && timelineFrame == 45, "The workspace button did not return from source editing.");
            report["sourceEditingRoundTripUndoAndPerTabReturn"] = "passed";
            var title = scene.AddTextLayer(new LayerTextStyle { Content = "Original title", FontName = "Segoe UI", FontSize = 24 }, new(10, 70))
                ?? throw new InvalidOperationException("Could not create source text.");
            SelectEditorLayer(scene, title.Id); await WaitForFramesAsync();
            Invoke(SourceControl("TimelineEditSource")); await WaitForFramesAsync();
            Require(tool == CanvasTool.Text, "Text source editing did not select the Text tool.");
            Invoke(SourceControl("ReturnToTimeline")); await WaitForFramesAsync();
            Require(timelineIn.IsEnabled && timelineFields[AnimationProperty.PositionX].IsEnabled,
                "Returning from Text left the clip inspector disabled after the tool change settled.");
            Invoke(SourceControl("TimelineEditSource")); await WaitForFramesAsync();
            OpenInlineText(title); scene.UpdateTextDraftContent("Edited title"); await WaitForFramesAsync();
            Invoke(SourceControl("ReturnToTimeline")); await WaitForFramesAsync();
            Require(editingWorkspace && TimelinePreviewActive && timelineFrame == 45 && scene.ActiveTextDraft is null
                && scene.Snapshot.Manifest.Layers.First(item => item.Id == title.Id).Text?.Content == "Edited title",
                "Returning from text source editing did not commit the typed title and restore the motion frame.");
            scene.Undo(); await WaitForFramesAsync();
            Require(scene.Snapshot.Manifest.Layers.First(item => item.Id == title.Id).Text?.Content == "Original title",
                "Returning from text source editing broke Undo.");
            report["sourceTextCommitAndSharedUndo"] = "passed";
            Invoke(SourceControl("TimelineEditSource")); await WaitForFramesAsync();
            timelineExporting = true;
            try
            {
                editWorkspaceButton.IsChecked = true; ShowEditingWorkspace(true);
                Require(!editingWorkspace && imageWorkspaceButton.IsChecked == true && editWorkspaceButton.IsChecked == false,
                    "A blocked return left both workspace buttons checked.");
            }
            finally { timelineExporting = false; }
            scene.ClearAnimation(); await WaitForFramesAsync();
            Require(PreviewToolbarHost.Visibility == Visibility.Visible && SourceControl("ReturnToTimeline").Visibility == Visibility.Visible,
                "Removing animation hid the source editing return action.");
            Invoke(SourceControl("ReturnToTimeline")); await WaitForFramesAsync();
            Require(editingWorkspace && Timeline is null && timelineFrame == 0, "Returning after animation removal used an invalid frame.");
            report["sourceReturnOperationGuardAndRemovedTimeline"] = "passed";
            report["sameCanvasFrameHistorySelectionAndPerTabWorkspace"] = "passed"; report["status"] = "passed";
        }
        catch (Exception ex) { report["status"] = "failed"; report["error"] = ex.ToString(); }
        finally { WriteProbeReport("workspace-modes-probe.json", report); forceClose = true; Close(); }
    }
}
#endif
