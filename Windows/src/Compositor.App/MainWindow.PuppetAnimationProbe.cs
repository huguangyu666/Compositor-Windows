#if DEBUG
using Compositor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using System.Diagnostics;
using System.Text.Json.Nodes;

namespace Compositor.App;

public sealed partial class MainWindow
{
    internal async Task RunPuppetAnimationProbeAsync()
    {
        var report = new Dictionary<string, object>();
        try
        {
            Require(await WaitUntilAsync(() => RootGrid.XamlRoot is not null, 5000), "The native window did not attach before opening the puppet dialog.");
            string output = Environment.GetEnvironmentVariable("COMPOSITOR_PREFERENCES_DIRECTORY") ?? throw new InvalidOperationException("Use isolated preferences.");
            Directory.CreateDirectory(output);
            string root = ClothAnimationBackend.FindPuppetRoot() ?? throw new InvalidOperationException("Puppet Lab is unavailable.");
            var pixels = await WicImaging.DecodeSurfaceAsync(await File.ReadAllBytesAsync(Path.Combine(root, "studio", "assets", "characters", "sweatshirt.png")));
            var scene = EditorDocument.Create(pixels.Width, pixels.Height);
            scene.SetVisible(scene.Snapshot.Manifest.Layers[0].Id, false);
            var source = scene.ImportImage(pixels, "Original character"); OpenDocument(scene); ShowEditingWorkspace(false); await WaitForFramesAsync();
            Guid before = scene.CurrentHistoryId;
            var modal = new TaskCompletionSource<bool>();
            puppetDialogFailureProbe = ex => modal.TrySetException(ex);
            puppetDialogProbe = async dialog =>
            {
                try
                {
                    Require(!dialog.IsPrimaryButtonEnabled, "Puppet publication was enabled before preview.");
                    await dialog.DetectAsync();
                    dialog.SetJoint(0, new(dialog.Recipe.Joints[0] + .5, dialog.Recipe.Joints[1])); float corrected = dialog.Recipe.Joints[0];
                    await dialog.DetectAsync();
                    Require(dialog.Recipe.Joints[0] == corrected, "Late detection replaced a manual joint.");
                    var motion = FilterFinishDescendants(dialog).OfType<ComboBox>().Single(box => AutomationProperties.GetName(box) == Loc.T("PP_Motion"));
                    motion.SelectedIndex = 2;
                    await dialog.GenerateAsync();
                    Require(await WaitUntilAsync(() => dialog.PreviewDisplayed && dialog.IsPrimaryButtonEnabled, 5000)
                        && dialog.Prepared is not null && dialog.Recipe.Motion == "jump", "The native puppet preview was not displayed.");
                    await Task.Delay(150); await SaveWorkspaceCaptureAsync("puppet-native-dialog.png", dialog);
                    var primary = FilterFinishDescendants(dialog).OfType<Button>().FirstOrDefault(button => button.Name == "PrimaryButton")
                        ?? throw new InvalidOperationException("The native dialog primary button was not found.");
                    ((IInvokeProvider)new ButtonAutomationPeer(primary).GetPattern(PatternInterface.Invoke)).Invoke(); modal.TrySetResult(true);
                }
                catch (Exception ex) { dialog.Hide(); modal.TrySetException(ex); }
            };
            OnPuppetAnimation(this, new RoutedEventArgs()); await modal.Task.WaitAsync(TimeSpan.FromMinutes(2));
            Require(await WaitUntilAsync(() => !puppetEditorOpen, 5000), "Puppet publication did not finish."); puppetDialogProbe = null;
            var track = scene.Snapshot.Manifest.Timeline!.Tracks.Single(t => t.Mesh?.Puppet is not null); var puppet = track.LayerId;
            Require(scene.Snapshot.Manifest.Version == 18 && track.Mesh!.PinnedVertices.Length == 0, "Whole-body motion used a fake cloth anchor.");
            Require(scene.Undo() && scene.CurrentHistoryId == before && scene.LayerCount == 2, "Puppet creation was not one Undo step.");
            Require(scene.Redo(), "Puppet creation could not be redone."); await WaitForFramesAsync();
            report["nativeDetectionManualCorrectionPreviewAndOneStepPublication"] = "passed";
            var motionRanges = new Dictionary<string, double>();
            foreach (string motion in new[] { "gesture", "greeting" })
            {
                var recipe = track.Mesh!.Puppet!.Clone(); recipe.Motion = motion;
                var prepared = await PuppetAnimationBackend.PrepareAsync(pixels, null, recipe, CancellationToken.None);
                Require(prepared.Mesh.IsValid && prepared.Mesh.Puppet!.Motion == motion, "A supported motion failed native validation: " + motion);
                motionRanges[motion] = prepared.MotionRange;
            }
            report["nativeGestureAndGreetingPreparationRanges"] = motionRanges;
            var times = new List<double>(); byte[]? moved = null;
            foreach (int frame in new[] { 0, 12, 24, 36, 48 })
            {
                var clock = Stopwatch.StartNew(); var evaluated = AnimationEvaluator.Evaluate(scene.Snapshot, frame); times.Add(clock.Elapsed.TotalMilliseconds);
                if (frame == 24) moved = evaluated.Images[puppet].Pixels.ToArray();
                var composite = new CanvasCompositor(evaluated).Render();
                await File.WriteAllBytesAsync(Path.Combine(output, $"phase-{frame:000}.png"), await WicImaging.EncodePngAsync(composite));
            }
            Require(moved is not null && !scene.Snapshot.Images[puppet].Pixels.AsSpan().SequenceEqual(moved), "The native puppet is static.");
            report["nativeMeshEvaluationMilliseconds"] = times;
            string path = Path.Combine(output, "NativePuppet.comp"); await ProjectStore.SaveAsync(scene.CaptureSave().Snapshot, path);
            var loaded = await ProjectStore.LoadAsync(path);
            Require(AnimationEvaluator.Evaluate(loaded, 24).Images[puppet].Pixels.AsSpan().SequenceEqual(moved), "Saved puppet pixels changed without the solver.");
            Require(loaded.Manifest.Timeline!.Tracks.Single(t => t.LayerId == puppet).Mesh!.Puppet!.Motion == "jump", "Saved landmarks or motion were lost.");
            report["saveReopenEditableRecipeAndNativeFramesWithoutPython"] = "passed";
            SelectEditorLayer(scene, puppet); var originalRig = track.Mesh!.Puppet!.Clone(); Guid history = scene.CurrentHistoryId;
            var cancel = new TaskCompletionSource<bool>();
            puppetDialogProbe = dialog =>
            {
                try
                {
                    Require(dialog.Recipe.Motion == "jump", "Reopening lost the saved motion.");
                    dialog.SetJoint(9, new(dialog.Recipe.Joints[27] + 2, dialog.Recipe.Joints[28])); dialog.Hide(); cancel.TrySetResult(true);
                }
                catch (Exception ex) { dialog.Hide(); cancel.TrySetException(ex); }
                return Task.CompletedTask;
            };
            OnPuppetAnimation(this, new RoutedEventArgs()); await cancel.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await WaitUntilAsync(() => !puppetEditorOpen, 2000); puppetDialogProbe = null;
            Require(scene.CurrentHistoryId == history && originalRig.Joints.SequenceEqual(scene.Snapshot.Manifest.Timeline!.Tracks.Single(t => t.LayerId == puppet).Mesh!.Puppet!.Joints),
                "Canceling joint edits changed the saved puppet."); report["nativeReeditAndCancelPreserveRecipeAndHistory"] = "passed";
            var state = EditorState();
            var response = await HandleEditorToolAsync(new() { ["tool"] = "editor_puppet", ["arguments"] = new JsonObject
            { ["documentToken"] = state["documentToken"]!.DeepClone(), ["revision"] = state["revision"]!.DeepClone(), ["operation"] = "update", ["layerId"] = puppet.ToString(), ["speed"] = 1.2 } });
            Require(response["isError"]?.GetValue<bool>() != true && scene.Snapshot.Manifest.Timeline!.Tracks.Single(t => t.LayerId == puppet).Mesh!.Puppet!.Speed == 1.2,
                "MCP did not update the existing native puppet.");
            Require(scene.Undo() && scene.CurrentHistoryId == history, "MCP puppet update was not one Undo.");
            report["mcpUpdateAndUndo"] = "passed";
            ShowEditingWorkspace(true); await WaitForFramesAsync();
            Require(TimelineRows.Count == 1 && TimelineRows[0].IsGroupOrFalse && selectedLayerId == TimelineRows[0].Id,
                "A puppet's source layers leaked into the clip workspace.");
            ((IInvokeProvider)new ButtonAutomationPeer(timelineEditSource).GetPattern(PatternInterface.Invoke)).Invoke(); await WaitForFramesAsync();
            Require(!editingWorkspace && PuppetLayer(scene, selectedLayerId) == puppet && LayerMenu.Visibility == Visibility.Visible,
                "Editing a puppet clip did not expose its source joint editor.");
            ReturnFromTimelineSource(); await WaitForFramesAsync();
            Require(editingWorkspace && scene.CurrentHistoryId == history && LayerMenu.Visibility == Visibility.Collapsed,
                "Returning from puppet source editing changed history or exposed image-layer commands.");
            report["singlePuppetClipAndSourceEditingRoundTrip"] = "passed";
            report["sampleProject"] = path; report["status"] = "passed";
        }
        catch (Exception ex) { report["status"] = "failed"; report["error"] = ex.ToString(); }
        finally { puppetDialogProbe = null; puppetDialogFailureProbe = null; WriteProbeReport("puppet-animation-probe.json", report); forceClose = true; Close(); }
    }
}
#endif
