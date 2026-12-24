#if DEBUG
using Compositor.Core;
using Microsoft.Graphics.Canvas;
using Microsoft.UI.Xaml.Controls;
using System.Text.Json.Nodes;

namespace Compositor.App;

public sealed partial class MainWindow
{
    internal async Task RunMotionEffectsProbeAsync()
    {
        var report = new Dictionary<string, object>();
        try
        {
            string root = Environment.GetEnvironmentVariable("COMPOSITOR_PREFERENCES_DIRECTORY") ?? throw new InvalidOperationException("Use isolated preferences.");
            Directory.CreateDirectory(root);
            var doc = EditorDocument.Create(192, 128); doc.FillPixels(doc.Snapshot.Manifest.Layers[0].Id, 12, 15, 22);
            var image = new Surface(12, 12); Array.Fill(image.Pixels, (byte)255); var star = doc.ImportImage(image, "Star");
            doc.SetAnimationSettings(60, 30, false);
            doc.SetAnimationKeys(star.Id, 0, new Dictionary<AnimationProperty, double> { [AnimationProperty.PositionX] = 30, [AnimationProperty.PositionY] = 40 });
            doc.SetAnimationKeys(star.Id, 59, new Dictionary<AnimationProperty, double> { [AnimationProperty.PositionX] = 150, [AnimationProperty.PositionY] = 90 });
            doc.SetLayerMotionEffects(star.Id, new() { Shake = new() { Seed = 47, Rotation = 2 }, Trail = new() { Samples = 10, Taper = .6, Blend = "add" } });
            using var device = new CanvasDevice(); using var renderer = new GpuCanvasRenderer(device, 192, 128);
            var pixels = new List<object>(); var source = doc.CaptureSave().Snapshot;
            foreach (int frame in new[] { 0, 17, 43, 17 })
            {
                var evaluated = AnimationEvaluator.Evaluate(source, frame); var expected = new CanvasCompositor(evaluated).Render();
                var actual = renderer.Render(GpuPreviewScene.TryCreate(evaluated)!).GetPixelBytes(); int maximum = 0;
                for (int p = 0; p < actual.Length; p++)
                {
                    int channel = p % 4, index = p - channel + (channel == 0 ? 2 : channel == 2 ? 0 : channel);
                    maximum = Math.Max(maximum, Math.Abs(actual[p] - expected.Pixels[index]));
                }
                pixels.Add(new { frame, maximum, derivedLayers = evaluated.Manifest.Layers.Count - source.Manifest.Layers.Count });
                Require(maximum <= 4, $"Element effects CPU/GPU mismatch: {maximum} bytes at {frame}.");
            }
            Require(renderer.AssetUploads <= 2, "Trail echoes uploaded copies of the same source texture.");
            report["cpuGpu"] = pixels; report["sourceTextureUploads"] = renderer.AssetUploads;
            OpenDocument(doc); ShowTimeline(true); timelinePreview.IsChecked = true; SeekTimeline(17); await WaitForFramesAsync();
            ShowMotionEffectsLibrary(); RefreshMotionEffectsPanel(SelectedLayer);
            Require(motionLibraryTab.IsChecked == true && motionLibraryHost.Visibility == Microsoft.UI.Xaml.Visibility.Visible, "Effects library did not open.");
            Require(MotionEffectsPanel.Children.OfType<NumberBox>().Any(field => field.Name == "ME_Duration"), "Trail parameters missing.");
            ShowEditingWorkspace(true); RefreshMotionEffectsPanel(SelectedLayer); await WaitForFramesAsync();
            report["editingInspectorPlacement"] = new { editingWorkspace, parent = MotionEffectsGuard.Parent?.GetType().Name,
                attached = timelineMotionEffectsHost?.Children.Contains(MotionEffectsGuard) == true };
            Require(timelineMotionEffectsHost?.Children.Contains(MotionEffectsGuard) == true
                && motionImageInspectorHost?.Children.Contains(MotionEffectsGuard) == false,
                "Editing workspace hid the element-effect inspector.");
            ShowEditingWorkspace(false); RefreshMotionEffectsPanel(SelectedLayer); await WaitForFramesAsync();
            Require(motionImageInspectorHost?.Children.Contains(MotionEffectsGuard) == true
                && timelineMotionEffectsHost?.Children.Contains(MotionEffectsGuard) == false,
                "Image workspace lost its element-effect inspector.");
            var amplitude = MotionEffectsPanel.Children.OfType<NumberBox>().Single(field => field.Name == "ME_AmplitudeX"); amplitude.Value = 9;
            Require(MotionSettings(doc, star.Id)?.Shake?.AmplitudeX == 9, "Parameter control did not edit its layer.");
            var args = EditorState(); args["operation"] = "set"; args["layerId"] = star.Id.ToString(); args["effect"] = "shake"; args["settings"] = new JsonObject { ["amplitudeY"] = 7 };
            await EditorMotionEffectsAsync(args, doc);
            Require(MotionSettings(doc, star.Id)?.Shake is { AmplitudeX: 9, AmplitudeY: 7 } && MotionSettings(doc, star.Id)?.Trail is not null, "MCP patch replaced omitted settings or another effect.");
            args = EditorState(); args["operation"] = "remove"; args["layerId"] = star.Id.ToString(); args["effect"] = "trail";
            await EditorMotionEffectsAsync(args, doc); Require(MotionSettings(doc, star.Id)?.Trail is null, "MCP remove failed.");
            doc.Undo(); Require(MotionSettings(doc, star.Id)?.Trail is not null, "Effect removal did not Undo.");
            string project = Path.Combine(root, "MotionEffects.comp"); await ProjectStore.SaveAsync(doc.CaptureSave().Snapshot, project);
            var loaded = await ProjectStore.LoadAsync(project); Require(loaded.Manifest.Version == 21, "Motion effect format version missing.");
            useGpuRendering = false; RenderCanvas(); await WaitForFramesAsync(); Require(!gpuFramePresented && presented is not null, "CPU fallback failed.");
            useGpuRendering = true;
            var webDoc = EditorDocument.Create(80, 60); OpenDocument(webDoc); await WaitForFramesAsync();
            webDoc.SetAnimationSettings(60, 30, false);
            args = EditorState(); args["operation"] = "create"; args["name"] = "Dynamic star"; args["width"] = 80; args["height"] = 60;
            args["html"] = "<canvas width='80' height='60'></canvas><script>window.renderFrame=({localFrame})=>{const g=document.querySelector('canvas').getContext('2d');g.fillStyle=localFrame>=10?'red':'blue';g.fillRect(0,0,80,60)}</script>";
            await EditorWebSceneAsync(args, webDoc); Guid webId = webDoc.Snapshot.Manifest.ActiveLayerId!.Value;
            webDoc.SetAnimationClip(webId, 10, 60);
            webDoc.SetAnimationKeys(webId, 10, new Dictionary<AnimationProperty, double> { [AnimationProperty.PositionX] = 15 });
            webDoc.SetAnimationKeys(webId, 59, new Dictionary<AnimationProperty, double> { [AnimationProperty.PositionX] = 70 });
            webDoc.SetLayerMotionEffects(webId, new() { Trail = new() { Samples = 3, DurationFrames = 3 } });
            var dynamicFrame = await EvaluateMediaPreviewAsync(webDoc.CaptureSave().Snapshot, 25, 80);
            var echoes = dynamicFrame.Manifest.Layers.Where(layer => layer.AnimationSourceId == webId).ToArray();
            Require(echoes.Length == 3 && dynamicFrame.Images[webId].Pixels[0] == 255 && dynamicFrame.Images[webId].Pixels[2] == 0, "Web trail used the poster or wrong clip-local time.");
            Require(echoes.All(layer => ReferenceEquals(dynamicFrame.Images[layer.Id], dynamicFrame.Images[webId])), "Web trail duplicated or lagged its current texture.");
            report["currentWebTextureAndClipLocalTime"] = "passed";
            report["libraryParametersMcpUndoSaveCpuFallback"] = "passed"; report["status"] = "passed";
        }
        catch (Exception ex) { report["status"] = "failed"; report["error"] = ex.ToString(); }
        finally { WriteProbeReport("motion-effects-probe.json", report); forceClose = true; Close(); }
    }
}
#endif
