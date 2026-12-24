#if DEBUG
using Compositor.Core;
using System.Diagnostics;

namespace Compositor.App;

public sealed partial class MainWindow
{
    internal async Task RunWebSceneProbeAsync()
    {
        var report = new Dictionary<string, object>();
        try
        {
            string root = Environment.GetEnvironmentVariable("COMPOSITOR_PREFERENCES_DIRECTORY")!;
            Directory.CreateDirectory(root);
            using var renderer = new WebSceneRenderer(DispatcherQueue);
            var source = new WebSceneSource { Width = 320, Height = 180, Html = """
                <canvas id="c" width="320" height="180"></canvas><script>
                window.renderFrame=({frame})=>{let x=c.getContext('2d');x.clearRect(0,0,320,180);
                x.fillStyle='rgba(255,0,0,0.5)';x.fillRect(frame+10,20,40,40);};
                </script>
                """ };
            var first = await renderer.RenderAsync(source, 0, 30, 0, CancellationToken.None);
            Require(first.Width == 320 && first.Height == 180 && first.Pixels[3] == 0, "Web capture lost its dimensions or transparency.");
            int p = (30 * first.Width + 20) * 4;
            Require(first.Pixels[p] is >= 126 and <= 129 && first.Pixels[p + 3] is >= 126 and <= 129, "Web capture is not premultiplied RGBA.");
            var next = await renderer.RenderAsync(source, 80, 30, 0, CancellationToken.None);
            Require(next.Pixels[p + 3] == 0 && next.Pixels[(30 * next.Width + 100) * 4 + 3] > 120, "Seeking did not move the scene.");
            renderer.ClearFrames();
            var repeat = await renderer.RenderAsync(source, 0, 30, 0, CancellationToken.None);
            Require(first.Pixels.SequenceEqual(repeat.Pixels), "Random seeking changed the same frame's pixels.");
            var times = new List<double>();
            for (int i = 1; i <= 12; i++) { var clock = Stopwatch.StartNew(); await renderer.RenderAsync(source, i, 30, 0, CancellationToken.None); times.Add(clock.Elapsed.TotalMilliseconds); }
            times.Sort(); report["captureMilliseconds"] = new { median = times[times.Count / 2], max = times[^1] };
            report["pagesCreated"] = renderer.PagesCreated; report["cachedBytes"] = renderer.CachedBytes;
            var montage=EditorDocument.Create(320,180);montage.SetAnimationSettings(90,30,false);
            var visible=montage.AddWebScene(source,first,"Current shot")!;
            montage.SetAnimationClip(visible.Id,0,30);
            var hiddenSource=source with {Html="<script>window.renderFrame=()=>{throw Error('An inactive shot was evaluated')}</script>"};
            var hidden=montage.AddWebScene(hiddenSource,new Surface(320,180),"Future shot")!;
            montage.SetAnimationClip(hidden.Id,30,90);
            var atZero=AnimationEvaluator.Evaluate(montage.Snapshot,0);
            var currentShot=await EvaluateWebScenesAsync(renderer,atZero,0,CancellationToken.None);
            Require(currentShot.Images[visible.Id].Pixels.SequenceEqual(first.Pixels),"The active shot lost its frame.");
            report["inactiveTimelineScenesAreNotEvaluated"]="passed";
            await File.WriteAllBytesAsync(Path.Combine(root, "transparent.png"), await WicImaging.EncodePngAsync(first));
            var hd = source with { Width = 1280, Height = 720, Html = source.Html.Replace("320", "1280").Replace("180", "720") };
            var hdTimes = new List<double>();
            for (int i = 0; i < 16; i++) { var clock = Stopwatch.StartNew(); await renderer.RenderAsync(hd, i, 30, 0, CancellationToken.None); if (i > 0) hdTimes.Add(clock.Elapsed.TotalMilliseconds); }
            hdTimes.Sort(); report["capture720pMilliseconds"] = new { median = hdTimes[hdTimes.Count / 2], max = hdTimes[^1] };
            var previewTimes = new List<double>();
            for (int i = 0; i < 16; i++)
            {
                var clock = Stopwatch.StartNew();
                var preview = await renderer.RenderAsync(hd, i, 30, 0, CancellationToken.None, previewEdge: 768);
                if (i > 0) previewTimes.Add(clock.Elapsed.TotalMilliseconds);
                Require(preview.Width == 768 && preview.Height == 432 && preview.Pixels[3] == 0,
                    $"Playback capture did not preserve the scaled viewport and alpha: {preview.Width} × {preview.Height} / {preview.Pixels[3]}.");
                int sample = (18 * preview.Width + (i + 20) * 3 / 5) * 4;
                Require(preview.Pixels[sample + 3] is >= 126 and <= 129, "Playback preview captured a stale or opaque frame.");
            }
            previewTimes.Sort(); report["playbackCaptureMilliseconds"] = new { median = previewTimes[previewTimes.Count / 2], max = previewTimes[^1] };
            Require((await renderer.RenderAsync(hd, 15, 30, 0, CancellationToken.None)).Width == 1280,
                "The playback cache leaked a low-resolution frame into the full-resolution path.");
            using (var fittedRenderer = new WebSceneRenderer(DispatcherQueue))
            {
                var fitted = hd with { Html = "<style>canvas{display:block;width:100vw;height:100vh;object-fit:contain}</style>" + hd.Html };
                var image = await fittedRenderer.RenderAsync(fitted, 4, 30, 0, CancellationToken.None, previewEdge: 768);
                Require(fittedRenderer.DirectPreviewCaptures == 1 && image.Width == 768 && image.Height == 432
                    && image.Pixels[3] == 0, "An aspect-matched canvas fell back to a browser screenshot.");
                report["aspectMatchedCanvasUsesDirectPreview"] = "passed";
            }
            var cachedClock = Stopwatch.StartNew(); for (int i = 0; i < 16; i++) await renderer.RenderAsync(hd, i, 30, 0, CancellationToken.None, previewEdge: 768);
            report["cachedFrameMeanMilliseconds"] = cachedClock.Elapsed.TotalMilliseconds / 16;
            Require(renderer.CachedBytes <= renderer.ByteBudget && renderer.PagesCreated == 2, "The scene or frame cache did not remain bounded/reused.");
            using (var collectedRenderer = new WebSceneRenderer(DispatcherQueue))
            {
                await using var collector = new System.Threading.Timer(_ => GC.Collect(), null, 0, 5);
                for (int i = 0; i < 8; i++)
                {
                    var collected = source with { Html = source.Html + $"\n<!-- collection case {i} -->" };
                    var pixels = await collectedRenderer.RenderAsync(collected, 0, 30, 0, CancellationToken.None);
                    Require(pixels.Pixels[p + 3] is >= 126 and <= 129, "Garbage collection during page load lost the scene.");
                }
            }
            report["collectionDuringPageLoad"] = "passed";
            await VerifyWebSceneCompositionAsync(root, source, report);
            if (Environment.GetEnvironmentVariable("COMPOSITOR_WEB_SCENE_PROBE_PROJECT") is { Length: > 0 } path)
                await MeasureWebSceneProjectAsync(path, report);
            report["transparentSeekRepeat"] = "passed"; report["status"] = "passed";
        }
        catch (Exception ex) { report["status"] = "failed"; report["error"] = ex.ToString(); }
        finally { WriteProbeReport("web-scene-probe.json", report); forceClose = true; Close(); }
    }

    private async Task MeasureWebSceneProjectAsync(string path, Dictionary<string, object> report)
    {
        var snapshot = await ProjectStore.LoadAsync(path);
        var timeline = snapshot.Manifest.Timeline!;
        var measurements = new List<object>();
        using var renderer = new WebSceneRenderer(DispatcherQueue);
        foreach (var layer in snapshot.Manifest.Layers.Where(layer => layer.WebScene is not null))
        {
            var track = timeline.Tracks.FirstOrDefault(track => track.LayerId == layer.Id);
            if (track is null || track.OutFrame - track.InFrame < 8) continue;
            int start = track.InFrame, fps = timeline.FramesPerSecond;
            var scene = layer.WebScene!;
            await renderer.RenderAsync(scene, start, fps, start, CancellationToken.None);
            var full = new List<double>(); var preview = new List<double>(); var scrub = new List<double>();
            int directBefore = renderer.DirectPreviewCaptures;
            for (int i = start + 1; i <= start + 5; i++)
            {
                long clock = Stopwatch.GetTimestamp();
                await renderer.RenderAsync(scene, i, fps, start, CancellationToken.None);
                full.Add(Stopwatch.GetElapsedTime(clock).TotalMilliseconds);
                clock = Stopwatch.GetTimestamp();
                await renderer.RenderAsync(scene, i, fps, start, CancellationToken.None, previewEdge: 768);
                preview.Add(Stopwatch.GetElapsedTime(clock).TotalMilliseconds);
                clock = Stopwatch.GetTimestamp();
                var dragFrame = await renderer.RenderAsync(scene, i, fps, start, CancellationToken.None, previewEdge: 576);
                scrub.Add(Stopwatch.GetElapsedTime(clock).TotalMilliseconds);
                Require(Math.Max(dragFrame.Width, dragFrame.Height) <= 576, "Scrubbing rendered at full size.");
            }
            full.Sort(); preview.Sort(); scrub.Sort();
            measurements.Add(new { layer.Name, fullMs = full[full.Count / 2], previewMs = preview[preview.Count / 2],
                scrubMs = scrub[scrub.Count / 2], direct = renderer.DirectPreviewCaptures - directBefore });
        }
        report["projectCaptureMilliseconds"] = measurements;
    }

    private async Task VerifyWebSceneCompositionAsync(string root, WebSceneSource source, Dictionary<string, object> report)
    {
        var scene = EditorDocument.Create(320, 180); scene.FillPixels(scene.Snapshot.Manifest.Layers[0].Id, 16, 20, 28);
        var poster = await WebScenes.RenderAsync(source, 0, 30, 0, CancellationToken.None);
        var layer = scene.AddWebScene(source, poster, "Web scene")!; scene.SetAnimationSettings(4, 30, false);
        OpenDocument(scene); ShowTimeline(true); timelinePreview.IsChecked = true; SeekTimeline(2); await WaitForFramesAsync();
        var evaluated = await EvaluateMediaPreviewAsync(scene.CaptureSave().Snapshot, 2, 1280);
        var expected = new CanvasCompositor(evaluated).Render();
        void CheckDisplay()
        {
            Require(presented is not null, "The browser scene did not reach the native canvas."); var actual = presented!.GetPixelBytes();
            foreach (int p in new[] { 0, (30 * 320 + 22) * 4, (100 * 320 + 100) * 4 })
                Require(Math.Abs(actual[p] - expected.Pixels[p + 2]) <= 1 && Math.Abs(actual[p + 1] - expected.Pixels[p + 1]) <= 1
                    && Math.Abs(actual[p + 2] - expected.Pixels[p]) <= 1, "Browser/native compositing pixels differ.");
        }
        CheckDisplay(); bool gpu = useGpuRendering; useGpuRendering = false; RenderCanvas(); await WaitForFramesAsync(); CheckDisplay();
        useGpuRendering = gpu; report["gpuCanvasAndCpuFallback"] = "passed";
        string path = Path.Combine(root, "Editable.comp"); await ProjectStore.SaveAsync(scene.CaptureSave().Snapshot, path);
        var reopened = new EditorDocument(await ProjectStore.LoadAsync(path));
        Require(reopened.Snapshot.Manifest.Layers.Single(l => l.Id == layer.Id).WebScene == source, "Save/reopen lost the source.");
        OpenDocument(reopened); ShowTimeline(true); timelinePreview.IsChecked = true; SeekTimeline(2); await WaitForFramesAsync(); CheckDisplay();
        await ExportTimelineToDirectoryAsync(reopened, Path.Combine(root, "sequence"));
        var png = await WicImaging.DecodeSurfaceAsync(await File.ReadAllBytesAsync(Path.Combine(root, "sequence", "frame-000002.png")));
        Require(expected.Pixels.SequenceEqual(png.Pixels), "PNG sequence exported a poster instead of the evaluated frame.");
        await ExportMediaAsync(Path.Combine(root, "WebScene.mp4"), propagateErrors: true);
        Require(File.Exists(Path.Combine(root, "WebScene.mp4")), "Browser scene MP4 export is missing.");
        report["saveReopenPngSequenceMp4"] = "passed";
        var broken = source with { Html = "<script>window.renderFrame=({frame})=>{if(frame>0)throw Error('later frame test')}</script>" };
        var brokenPoster = await WebScenes.RenderAsync(broken, 0, 30, 0, CancellationToken.None);
        reopened.UpdateWebScene(layer.Id, broken, brokenPoster); SeekTimeline(1); await WaitForFramesAsync();
        Require(!TimelinePreviewActive, "A later-frame script error should stop preview instead of retrying forever.");
        report["laterFrameErrorStopsPreview"] = "passed";
    }
}
#endif
