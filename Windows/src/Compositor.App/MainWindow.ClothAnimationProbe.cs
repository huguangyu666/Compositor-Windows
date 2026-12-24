#if DEBUG
using Compositor.Core;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Compositor.App;

public sealed partial class MainWindow
{
    internal async Task RunClothAnimationProbeAsync()
    {
        var report = new Dictionary<string, object>();
        try
        {
            string output = Environment.GetEnvironmentVariable("COMPOSITOR_PREFERENCES_DIRECTORY")
                ?? throw new InvalidOperationException("Use isolated preferences for this probe.");
            Directory.CreateDirectory(output);
            string puppet = ClothAnimationBackend.FindPuppetRoot() ?? throw new InvalidOperationException("The local Puppet Lab is unavailable.");
            var fixture = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(puppet, "collab", "examples", "cloth.json")))!["state"]!;
            string asset = fixture["source"]!["asset"]!.GetValue<string>();
            var source = await WicImaging.DecodeSurfaceAsync(await File.ReadAllBytesAsync(Path.Combine(puppet, "studio", "output", "sessions", asset, "source.png")));
            var coverage = await WicImaging.DecodeMaskAsync(Convert.FromBase64String(fixture["maskData"]!.GetValue<string>().Split(',')[1]));
            var pin = fixture["pin"]!.AsArray(); var point = new PointD(pin[0]!.GetValue<double>(), pin[1]!.GetValue<double>());
            byte[] sourcePixels = source.Pixels.ToArray();
            var start = System.Diagnostics.Stopwatch.StartNew();
            using var cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            var prepared = await ClothAnimationBackend.PrepareAsync(source, coverage, point, 12, 1, 5, cancellation.Token);
            Require(prepared.Mesh.IsValid && prepared.Mesh.PoseCount == 32 && sourcePixels.AsSpan().SequenceEqual(source.Pixels),
                "The backend did not return valid motion or changed source pixels.");
            report["realLibiglPreparation"] = new { seconds = start.Elapsed.TotalSeconds, vertices = prepared.Mesh.Vertices.Length / 2,
                faces = prepared.Mesh.Triangles.Length / 3, samples = prepared.Mesh.PoseCount };
            var scene = EditorDocument.Create(source.Width, source.Height); scene.ImportImage(source, "Original poster");
            scene.SetSelection(Selection.FromCoverage(coverage));
            OpenDocument(scene); await WaitForFramesAsync();
            var before = scene.CurrentHistoryId; int previousLayers = scene.LayerCount;
            Guid cloth = scene.ImportClothAnimation(prepared.Background, prepared.Foreground, prepared.Mesh, "Cloth");
            Require(scene.Snapshot.Manifest.Version == 13 && scene.LayerCount == previousLayers + 4, "The result was not imported as editable layers.");
            Require(scene.Undo() && scene.CurrentHistoryId == before && scene.LayerCount == previousLayers, "Import is not one Undo.");
            Require(scene.Redo() && scene.Snapshot.Manifest.Timeline!.Tracks.Single().Mesh is not null, "Redo lost the mesh.");
            report["oneUndoAndRetainedOriginal"] = "passed";
            RefreshAll(); ShowTimeline(true); timelinePreview.IsChecked = true; RefreshTimelineMode(); SeekTimeline(0); await WaitForFramesAsync();
            var rest = AnimationEvaluator.Evaluate(scene.Snapshot, 0); var moved = AnimationEvaluator.Evaluate(scene.Snapshot, 30);
            Require(!rest.Images[cloth].Pixels.AsSpan().SequenceEqual(moved.Images[cloth].Pixels), "Native mesh playback does not move.");
            foreach (int frame in new[] { 0, 30, 60, 90 })
            {
                SeekTimeline(frame); await WaitForFramesAsync();
                var pixels = new CanvasCompositor(AnimationEvaluator.Evaluate(scene.Snapshot, frame)).Render();
                await File.WriteAllBytesAsync(Path.Combine(output, $"phase-{frame:000}.png"), await WicImaging.EncodePngAsync(pixels));
            }
            report["nativeTimelineFrames"] = "passed";
            string saved = Path.Combine(output, "NativeCloth.comp");
            await ProjectStore.SaveAsync(scene.CaptureSave().Snapshot, saved);
            var reopened = new EditorDocument(await ProjectStore.LoadAsync(saved));
            Require(reopened.Snapshot.Manifest.Version == 13 && AnimationEvaluator.Evaluate(reopened.Snapshot, 30).Images[cloth].Pixels.AsSpan()
                .SequenceEqual(moved.Images[cloth].Pixels), "Saving lost mesh playback.");
            report["saveAndNativeReopenWithoutSolver"] = "passed";
            ShowTimeline(false); OpenDocument(reopened); await WaitForFramesAsync();
            ShowTimeline(true); SeekTimeline(30); await WaitForFramesAsync();
            await SaveWorkspaceCaptureAsync("cloth-native-timeline.png");
            ShowTimeline(false);
            timelinePreview.IsChecked = false; RefreshTimelineMode();
            reopened.SetSelection(Selection.FromCoverage(coverage));
            var modalCheck = new TaskCompletionSource<bool>();
            clothDialogProbe = async (dialog, setPin, generate) =>
            {
                try
                {
                    await Task.Delay(100); RootGrid.UpdateLayout();
                    Require(!dialog.IsPrimaryButtonEnabled && !generate.IsEnabled, "Preview and commit must require an attachment.");
                    setPin(point); Require(generate.IsEnabled, "Placing the pin did not enable generation.");
                    Require(dialog.ActualWidth >= 650, "The cloth dialog clips its controls.");
                    await SaveWorkspaceCaptureAsync("cloth-native-dialog.png", dialog);
                    dialog.Hide(); modalCheck.TrySetResult(true);
                }
                catch (Exception error) { dialog.Hide(); modalCheck.TrySetException(error); }
            };
            OnClothAnimation(this, new RoutedEventArgs());
            await modalCheck.Task.WaitAsync(TimeSpan.FromSeconds(15));
            await WaitUntilAsync(() => !clothEditorOpen, 2000);
            clothDialogProbe = null;
            report["nativeDialogRangePinLayoutAndCancel"] = "passed";
            var maskedScene = EditorDocument.Create(source.Width, source.Height);
            var poster = maskedScene.ImportImage(source, "Masked poster");
            Require(maskedScene.AddRasterMask(poster.Id, coverage), "The editable mask was not installed.");
            OpenDocument(maskedScene); await WaitForFramesAsync();
            var maskedHistory = maskedScene.CurrentHistoryId;
            var maskCheck = new TaskCompletionSource<bool>();
            clothDialogProbe = async (dialog, setPin, generate) =>
            {
                try
                {
                    setPin(new(0, 0)); Require(!generate.IsEnabled, "Black mask pixels were incorrectly selected.");
                    setPin(point); Require(generate.IsEnabled, "White mask pixels did not provide motion coverage.");
                    await Task.Delay(100); dialog.Hide(); maskCheck.TrySetResult(true);
                }
                catch (Exception error) { dialog.Hide(); maskCheck.TrySetException(error); }
            };
            OnClothAnimation(this, new RoutedEventArgs());
            await maskCheck.Task.WaitAsync(TimeSpan.FromSeconds(15));
            await WaitUntilAsync(() => !clothEditorOpen, 2000);
            clothDialogProbe = null;
            Require(maskedScene.CurrentHistoryId == maskedHistory && maskedScene.Snapshot.Manifest.Layers.Single(layer => layer.Id == poster.Id).MaskEnabled != false
                && maskedScene.Snapshot.Masks[poster.Id].Pixels.AsSpan().SequenceEqual(coverage.Pixels), "Mask preview changed the editable source.");
            report["maskRangePolarityAndCancelPreservesSource"] = "passed";
            report["sampleProject"] = saved; report["status"] = "passed";
        }
        catch (Exception ex) { report["status"] = "failed"; report["error"] = ex.ToString(); }
        finally { WriteProbeReport("cloth-animation-probe.json", report); forceClose = true; Close(); }
    }
}
#endif
