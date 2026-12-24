#if DEBUG
using Compositor.Core;
using System.Diagnostics;
using Microsoft.Graphics.Canvas;

namespace Compositor.App;

public sealed partial class MainWindow
{
    internal async Task RunCreativeEffectsProbeAsync()
    {
        var report = new Dictionary<string, object>();
        try
        {
            string root = Environment.GetEnvironmentVariable("COMPOSITOR_PREFERENCES_DIRECTORY") ?? throw new InvalidOperationException("Use isolated preferences.");
            Directory.CreateDirectory(root);
            using var device = new CanvasDevice();
            var results = new List<object>();
            foreach (var kind in new[]
            {
                AdjustmentKind.Bloom,
                AdjustmentKind.ChromaticAberration,
                AdjustmentKind.CameraShake,
                AdjustmentKind.GlitchSlash,
                AdjustmentKind.MangaShutter,
                AdjustmentKind.RadialErupt,
                AdjustmentKind.CrossFlash,
                AdjustmentKind.ClothWave,
                AdjustmentKind.ComicFrame,
                AdjustmentKind.SpeedLines,
                AdjustmentKind.Halftone,
                AdjustmentKind.VhsCrt,
                AdjustmentKind.RadialZoomBlur,
                AdjustmentKind.InkOutline,
                AdjustmentKind.FilmBurn,
                AdjustmentKind.PixelSort,
                AdjustmentKind.SplitScreen,
                AdjustmentKind.ParticleSystem,
            })
            {
                var doc = CreativeScene(192, 128, kind);
                using var renderer = new GpuCanvasRenderer(device, 192, 128);
                foreach (int frame in new[] { 0, 17, 43, 17 })
                {
                    var snapshot = AnimationEvaluator.Evaluate(doc.CaptureSave().Snapshot, frame);
                    var expected = new CanvasCompositor(snapshot).Render();
                    var actual = renderer.Render(GpuPreviewScene.TryCreate(snapshot)!).GetPixelBytes();
                    int maximum = 0; long total = 0;
                    for (int p = 0; p < actual.Length; p++)
                    {
                        int channel = p % 4; int index = p - channel + (channel == 0 ? 2 : channel == 2 ? 0 : channel);
                        int error = Math.Abs(actual[p] - expected.Pixels[index]); maximum = Math.Max(maximum, error); total += error;
                    }
                    results.Add(new { kind = kind.ToString(), frame, maximum, mean = total / (double)actual.Length });
                    Require(maximum <= 4, $"{kind} frame {frame}: CPU/GPU mismatch of {maximum} bytes.");
                }
            }
            report["cpuGpuPixels"] = results;
            var scene = CreativeScene(1280, 720, AdjustmentKind.Bloom);
            using (var renderer = new GpuCanvasRenderer(device, 1280, 720))
            {
                var latency = new List<double>(); var source = scene.CaptureSave().Snapshot;
                for (int i = 0; i < 20; i++)
                {
                    var snapshot = AnimationEvaluator.Evaluate(source, i);
                    var watch = Stopwatch.StartNew(); var result = renderer.Render(GpuPreviewScene.TryCreate(snapshot)!); _ = result.GetPixelBytes();
                    if (i > 1) latency.Add(watch.Elapsed.TotalMilliseconds);
                }
                latency.Sort(); report["bloom720pGpuMilliseconds"] = new { median = latency[latency.Count / 2], max = latency[^1], retainedBytes = renderer.RetainedTextureBytes, uploads = renderer.AssetUploads };
            }
            OpenDocument(scene); ShowTimeline(true); timelinePreview.IsChecked = true; SeekTimeline(17); await WaitForFramesAsync();
            Require(gpuFramePresented, "Creative effects did not use the native GPU canvas.");
            useGpuRendering = false; RenderCanvas(); await WaitForFramesAsync(); Require(!gpuFramePresented && presented is not null, "CPU fallback did not render.");
            useGpuRendering = true;
            var cpuWatch = Stopwatch.StartNew(); var cpuSnapshot = AnimationEvaluator.Evaluate(scene.CaptureSave().Snapshot, 17);
            _ = new CanvasCompositor(cpuSnapshot).Render(); report["bloom720pCpuMilliseconds"] = cpuWatch.Elapsed.TotalMilliseconds;
            string project = Path.Combine(root, "Creative.comp"); await ProjectStore.SaveAsync(scene.CaptureSave().Snapshot, project);
            var loaded = await ProjectStore.LoadAsync(project); ProjectValidator.Validate(loaded.Manifest);
            Require(loaded.Manifest.Version == 17 && loaded.Manifest.Layers.Any(l => l.Adjustment?.Kind == AdjustmentKind.Bloom), "Save/reopen lost effects.");
            report["nativeCanvasCpuFallbackSaveReopen"] = "passed"; report["status"] = "passed";
        }
        catch (Exception ex) { report["status"] = "failed"; report["error"] = ex.ToString(); }
        finally { WriteProbeReport("creative-effects-probe.json", report); forceClose = true; Close(); }
    }

    private static EditorDocument CreativeScene(int width, int height, AdjustmentKind kind)
    {
        var doc = EditorDocument.Create(width, height); var pixels = new Surface(width, height);
        for (int y = 0; y < height; y++) for (int x = 0; x < width; x++)
        {
            int p = y * pixels.Stride + x * 4; byte a = x < width / 5 ? (byte)0 : (byte)255;
            bool bright = Math.Abs(x - width / 2) < width / 25 && Math.Abs(y - height / 2) < height / 5;
            pixels.Pixels[p] = a == 0 ? (byte)0 : bright ? (byte)255 : (byte)(16 + x % 24);
            pixels.Pixels[p + 1] = a == 0 ? (byte)0 : bright ? (byte)230 : (byte)(20 + y % 20);
            pixels.Pixels[p + 2] = a == 0 ? (byte)0 : bright ? (byte)100 : (byte)32; pixels.Pixels[p + 3] = a;
        }
        doc.DeleteLayer(doc.Snapshot.Manifest.Layers[0].Id); doc.ImportImage(pixels, "Source"); var layer = doc.AddAdjustment(kind);
        doc.SetAnimationSettings(60, 30, false);
        doc.SetAnimationKeys(layer.Id, 0, new Dictionary<AnimationProperty, double> { [AnimationProperty.EffectAmount] = kind == AdjustmentKind.Bloom ? .5 : 2 });
        doc.SetAnimationKeys(layer.Id, 59, new Dictionary<AnimationProperty, double> { [AnimationProperty.EffectAmount] = kind == AdjustmentKind.Bloom ? 2 : 15 }, "smooth");
        return doc;
    }
}
#endif
