#if DEBUG
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml;
using Compositor.Core;
using System.Text.Json.Nodes;

namespace Compositor.App;

public sealed partial class MainWindow
{
    internal async Task RunCompositionLibraryProbeAsync()
    {
        var report = new Dictionary<string, object>();
        try
        {
            await WaitForFramesAsync();
            Require(FilterFinishDescendants(RootGrid).OfType<ToggleButton>().Any(button => button.Name == "CompositionLibraryToggle"),
                "The shared composition library has no entry in the image workspace.");
            string root = Environment.GetEnvironmentVariable("COMPOSITOR_PREFERENCES_DIRECTORY") ?? throw new InvalidOperationException("Use isolated preferences.");
            Require(!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("COMPOSITOR_LIBRARY_DIRECTORY")), "Use an isolated composition library.");
            Directory.CreateDirectory(root); ResetTabsForProbe();
            var source = EditorDocument.Create(640, 360); var background = source.Snapshot.Manifest.Layers[0].Id;
            source.FillPixels(background, 14, 22, 38);
            var title = source.AddTextLayer(new() { Content = "MAKE IT EDITABLE", FontName = "Segoe UI Semibold", FontSize = 34,
                Red = .85, Green = .97, Blue = 1 }, new(42, 110)) ?? throw new InvalidOperationException("Title creation failed.");
            source.AddTextLayer(new() { Content = "One design. Multiple scenes.", FontName = "Segoe UI", FontSize = 18,
                Red = .4, Green = .8, Blue = .85 }, new(45, 174));
            var mask = new MaskSurface(640, 360); Array.Fill(mask.Pixels, (byte)255); source.AddRasterMask(background, mask);
            OpenDocument(source); workspace.Current.DefaultName = "Editable title card"; ShowEditingWorkspace(false);
            imageLibraryVisible = true; compositionLibraryToggle.IsChecked = true; UpdateEditingLayout(); await WaitForFramesAsync();
            var sourceTab = workspace.Current; var sourceHistory = source.CurrentHistoryId;
            static void Invoke(Button button) => ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke();
            Invoke(publishComposition);
            Require(await WaitUntilAsync(() => compositionLibraryItems.Count > 0 && !libraryPublishing, 20000), "Publishing did not create a reusable design.");
            Require(source.CurrentHistoryId == sourceHistory && source.Snapshot.Manifest.Timeline is null, "Publishing changed the image document or created a timeline.");
            var design = compositionLibraryItems[0];
            var original = await compositionLibrary.LoadAsync(design.Asset);
            Require(original.Manifest.Layers.Any(layer => layer.Text?.Content == "MAKE IT EDITABLE") && original.Masks.Count == 1,
                "The library source flattened text or lost its mask.");
            report["nativePublicationPreservesLayersMasksAndImageHistory"] = "passed";
            mediaList.SelectedItem = design; Invoke(newLibrarySequence); await WaitForFramesAsync();
            var target = document!; var sequenceTab = workspace.Current;
            Require(editingWorkspace && !ReferenceEquals(source, target) && workspace.Tabs.Any(tab => ReferenceEquals(tab.Document, source)),
                "Creating a sequence replaced the original image document.");
            mediaList.SelectedItem = design; Invoke(mediaAdd);
            Require(await WaitUntilAsync(() => !compositionInserting && target.Snapshot.Manifest.Timeline is not null, 20000), "Inserting the design did not finish.");
            await WaitForFramesAsync(); var group = target.Snapshot.Manifest.Layers.Single(layer => layer.IsGroupOrFalse);
            int originalEnd = target.Snapshot.Manifest.Timeline!.Tracks.Single().OutFrame;
            var expected = new CanvasCompositor(AnimationEvaluator.Evaluate(target.CaptureSave().Snapshot, timelineFrame)).Render();
            void CheckPresentation()
            {
                var pixels = presented!.GetPixelBytes();
                foreach (int at in new[] { (20 * 640 + 20) * 4, (128 * 640 + 180) * 4 })
                    Require(Math.Abs(pixels[at] - expected.Pixels[at + 2]) <= 1 && Math.Abs(pixels[at + 1] - expected.Pixels[at + 1]) <= 1
                        && Math.Abs(pixels[at + 2] - expected.Pixels[at]) <= 1, "The composition clip preview differed from native composition.");
            }
            CheckPresentation(); bool gpu = useGpuRendering; useGpuRendering = false; RenderCanvas(); await WaitForFramesAsync(); CheckPresentation();
            useGpuRendering = gpu; RenderCanvas(); await WaitForFramesAsync(); report["nativePresentationAndCpuFallback"] = "passed";
            Require(TimelineRows.Count == 1 && TimelineRows[0].Id == group.Id && target.LayerCount == source.LayerCount + 2, "Source artwork or background leaked into the clip timeline.");
            Require(await WaitUntilAsync(() => timelineThumbnails.Keys.Any(key => key.Source == group.Id && key.Ticks == -2), 5000),
                "The composition clip did not get a thumbnail.");
            report["oneClipWithNativeGroupedLayersAndThumbnail"] = "passed";
            Require(target.Undo() && target.LayerCount == 1 && target.Snapshot.Manifest.Timeline is null, "Insert was not one Undo step.");
            Require(target.Redo(), "Insert could not be redone."); await WaitForFramesAsync(); SelectEditorLayer(target, group.Id);
            SeekTimeline(24); Invoke(timelineEditSource); await WaitForFramesAsync();
            Require(!editingWorkspace && SourceEditingGroup == group.Id && LayerDisplaySnapshot!.Manifest.Layers.Count == source.LayerCount + 1,
                "Source editing did not isolate the selected clip's internal layers.");
            var internalTitle = target.Snapshot.Manifest.Layers.Single(layer => layer.ParentId == group.Id && layer.Text?.Content == title.Text!.Content);
            SelectEditorLayer(target, internalTitle.Id); ToolCombo.SelectedIndex = (int)CanvasTool.Text; await WaitForFramesAsync();
            OpenInlineText(internalTitle); target.UpdateTextDraftContent("EDIT THIS INSTANCE"); Invoke(returnToTimeline); await WaitForFramesAsync();
            Require(editingWorkspace && timelineFrame == 24 && selectedLayerId == group.Id && TimelinePreviewActive,
                "Returning from composition source editing lost the parent clip/frame.");
            await InsertLibraryDesignAsync(design, target.Snapshot.Manifest.Timeline!.DurationFrames); await WaitForFramesAsync();
            Require(target.Snapshot.Manifest.Timeline.Tracks.Single(track => track.LayerId == group.Id).OutFrame == originalEnd,
                "Appending a design extended the previous clip.");
            Require(target.Snapshot.Manifest.Layers.Any(layer => layer.Text?.Content == "EDIT THIS INSTANCE")
                && target.Snapshot.Manifest.Layers.Any(layer => layer.Text?.Content == "MAKE IT EDITABLE"), "Instances did not retain independent text.");
            var unchangedOriginal = await compositionLibrary.LoadAsync(design.Asset);
            Require(unchangedOriginal.Manifest.Layers.Any(layer => layer.Text?.Content == "MAKE IT EDITABLE"), "Instance editing changed the library original.");
            string sequencePath = Path.Combine(root, "Library-sequence.comp"); await ProjectStore.SaveAsync(target.CaptureSave().Snapshot, sequencePath);
            var reopened = await ProjectStore.LoadAsync(sequencePath);
            Require(reopened.Manifest.Timeline!.Tracks.Count == 2 && reopened.Manifest.Layers.Count(layer => layer.IsGroupOrFalse) == 2
                && reopened.Masks.Count == 2, "Sequence save/reopen lost editable composition instances.");
            report["sourceEditingIndependentInstancesUndoAndPortableSave"] = "passed";
            Require(SwitchProjectTab(sourceTab.Id), "Could not return to the original image."); await WaitForFramesAsync();
            ShowCompositionLibrary(true); mediaList.SelectedItem = design; int before = source.LayerCount; Invoke(mediaAdd);
            Require(await WaitUntilAsync(() => !compositionInserting && source.LayerCount > before, 20000), "Image-workspace insertion did not finish.");
            Require(source.Snapshot.Manifest.Timeline is null, "Using a design on an image canvas created a hidden timeline.");
            source.Undo(); await WaitForFramesAsync(); Require(source.LayerCount == before, "Image library insertion did not undo atomically.");
            Require(SwitchProjectTab(sequenceTab.Id), "Could not restore the sequence."); await WaitForFramesAsync();
            report["imageReuseWithoutTimelineAndOriginalTabPreserved"] = "passed";
            async Task<JsonNode> Call(string operation, JsonObject? supplied = null)
            {
                await WaitForFramesAsync(); var state = EditorState(); var args = supplied ?? new JsonObject();
                args["operation"] = operation; args["documentToken"] = state["documentToken"]!.DeepClone(); args["revision"] = state["revision"]!.DeepClone();
                var response = await HandleEditorToolAsync(new() { ["tool"] = "editor_library", ["arguments"] = args });
                Require(response["isError"]?.GetValue<bool>() != true, "MCP library call failed: " + response);
                return JsonNode.Parse(response["content"]![0]!["text"]!.GetValue<string>())!;
            }
            var listed = await Call("list"); Require(listed["assets"]!.AsArray().Any(item => item!["assetId"]!.GetValue<Guid>() == design.Asset.Id), "MCP did not list the saved design.");
            await Call("newSequence", new() { ["width"] = 640, ["height"] = 360 });
            var mcpSequence = document!;
            var mcpInserted = await Call("insert", new() { ["assetId"] = design.Asset.Id.ToString(), ["target"] = "timeline", ["frame"] = 12, ["durationFrames"] = 48 });
            Require(mcpInserted["layerId"] is not null && mcpSequence.Snapshot.Manifest.Timeline!.Tracks.Single().InFrame == 12
                && mcpSequence.Snapshot.Manifest.Timeline.Tracks.Single().OutFrame == 60 && timelineFrame == 12, "MCP insertion lost its clip range or frame.");
            await Call("openOriginal", new() { ["assetId"] = design.Asset.Id.ToString() });
            Require(!ReferenceEquals(document, mcpSequence) && workspace.Tabs.Any(tab => ReferenceEquals(tab.Document, mcpSequence)), "MCP original editing replaced the sequence.");
            var originalHistory = document!.CurrentHistoryId;
            var published = await Call("publish", new() { ["name"] = "MCP library copy" });
            Require(published["assetId"] is not null && document.CurrentHistoryId == originalHistory, "MCP publishing changed source history.");
            var guardScene = EditorDocument.Create(32, 32); var guardLayer = guardScene.Snapshot.Manifest.Layers[0].Id;
            var guardGroup = guardScene.GroupLayers([guardLayer])!; guardScene.SetAnimationSettings(48, 24, false);
            guardScene.SetAnimationKeys(guardLayer, 0, new Dictionary<AnimationProperty, double> { [AnimationProperty.Opacity] = .5 });
            Require(!CanPublishNativeComposition(CompositionPreview.Scope(guardScene.CaptureSave().Snapshot, guardGroup.Id), guardScene),
                "Scoped publishing silently discarded child animation.");
            report["mcpListPublishInsertNewSequenceOriginalAndAnimationGuard"] = "passed";
            report["sampleProject"] = sequencePath; report["libraryOriginal"] = compositionLibrary.ProjectPath(design.Asset);
            report["status"] = "passed";
        }
        catch (Exception ex) { report["status"] = "failed"; report["error"] = ex.ToString(); }
        finally { WriteProbeReport("composition-library-probe.json", report); forceClose = true; Close(); }
    }
}
#endif
