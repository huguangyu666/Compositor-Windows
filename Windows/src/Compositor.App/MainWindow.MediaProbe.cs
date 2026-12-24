#if DEBUG
using Compositor.Core;
using Compositor.Media;
using System.Diagnostics;
using System.Text.Json.Nodes;
using Windows.Graphics;

namespace Compositor.App;

public sealed partial class MainWindow
{
    // Host a disposable document. All edits go through the external stdio MCP client.
    internal async Task RunAgentMediaProbeAsync()
    {
        try
        {
            string root = Environment.GetEnvironmentVariable("COMPOSITOR_PREFERENCES_DIRECTORY")
                ?? throw new InvalidOperationException("Set an isolated preferences folder for the agent media probe.");
            Directory.CreateDirectory(root);
            await WaitForFramesAsync();
            var scene = EditorDocument.Create(640, 360);
            scene.FillPixels(scene.Snapshot.Manifest.Layers[0].Id, 21, 28, 40);
            scene.SetAnimationSettings(96, 24, false);
            OpenDocument(scene);
            ShowEditingWorkspace(true);
            await WaitForFramesAsync();
            var state = EditorState();
            string ready = Path.Combine(root, "ready.json");
            await File.WriteAllTextAsync(ready + ".tmp", state.ToJsonString());
            File.Move(ready + ".tmp", ready);
            var timer = Stopwatch.StartNew();
            while (!File.Exists(Path.Combine(root, "done")) && timer.Elapsed < TimeSpan.FromMinutes(3))
                await Task.Delay(100);
        }
        catch (Exception ex) { App.Log("Agent media probe: " + ex); }
        finally { forceClose = true; Close(); }
    }

    internal async Task RunMediaProbeAsync()
    {
        var report = new Dictionary<string, object>();
        try
        {
            string root = Environment.GetEnvironmentVariable("COMPOSITOR_PREFERENCES_DIRECTORY")
                ?? throw new InvalidOperationException("Use isolated preferences for media verification.");
            Directory.CreateDirectory(root); AppWindow.Resize(new SizeInt32(1440, 980)); await WaitForFramesAsync();
            string source = Path.Combine(root, "source.mp4"); var tools = MediaTools;
            await Task.Run(() => tools.RunAsync(false, ["-v", "error", "-y", "-f", "lavfi", "-i", "testsrc2=s=640x360:r=24:d=4",
                "-f", "lavfi", "-i", "sine=frequency=440:duration=4", "-c:v", "libx264", "-threads", "2", "-pix_fmt", "yuv420p", "-c:a", "aac", source], mediaLifetime.Token));
            string rawProbe = await tools.RunAsync(true, ["-v", "error", "-show_format", "-show_streams", "-of", "json", source], mediaLifetime.Token);
            await File.WriteAllTextAsync(Path.Combine(root, "source-probe.json"), rawProbe);
            var scene = EditorDocument.Create(640, 360); scene.FillPixels(scene.Snapshot.Manifest.Layers[0].Id, 16, 20, 28);
            OpenDocument(scene); await WaitForFramesAsync();
            async Task<JsonObject> Call(string name, JsonObject args)
            {
                var state = EditorState(); args["documentToken"] = state["documentToken"]!.DeepClone(); args["revision"] = state["revision"]!.DeepClone();
                return await HandleEditorToolAsync(new() { ["tool"] = name, ["arguments"] = args });
            }
            await Call("editor_media", new() { ["operation"] = "import", ["path"] = source }); await WaitForFramesAsync();
            var clip = scene.Snapshot.Manifest.Timeline!.Tracks.Single(); var id = clip.LayerId;
            Require(editingWorkspace && mediaList.Items.Count == 1 && MediaBinHost.ActualWidth >= 180 && timelineCanvas.ActualHeight >= 54,
                "The shared media bin or timeline was not visible.");
            Require(CanvasHost.IsHitTestVisible && CanEditSelection, "Paused media should allow the existing Move tool.");
            Require(!CanEditTimelineSource && timelineEditSource.Visibility == Microsoft.UI.Xaml.Visibility.Collapsed,
                "Video clips advertised editable source pixels instead of clip properties.");
            report["nativeWorkspaceAndManagedImport"] = "passed";
            int originalFrame = timelineFrame;
            await Call("editor_media", new() { ["operation"] = "import", ["path"] = source, ["frame"] = 17 });
            await WaitForFramesAsync();
            var tracks = scene.Snapshot.Manifest.Timeline!.Tracks;
            Require(tracks.Count == 2 && tracks.Single(t => t.LayerId != id).InFrame == 17
                && tracks.Single(t => t.LayerId == id).InFrame == clip.InFrame && timelineFrame == originalFrame,
                "MCP import must place a new clip at the requested frame without seeking or moving existing clips.");
            Require(scene.Undo() && scene.Snapshot.Manifest.Timeline!.Tracks.Single().LayerId == id,
                "One Undo should remove only the second import.");
            await WaitForFramesAsync();
            report["mcpExplicitImportFrame"] = "passed";
            var dropHistory = scene.CurrentHistoryId;
            Require(await ImportDroppedMediaAsync([Path.Combine(root, "ignored.txt")]) == 0 && scene.CurrentHistoryId == dropHistory,
                "Dropping an unsupported file changed the document.");
            Require(await ImportDroppedMediaAsync([source]) == 1 && scene.Snapshot.Manifest.Timeline!.Tracks.Count == 2,
                "The library drop route did not import a video through the existing media pipeline.");
            Require(scene.Undo() && scene.Snapshot.Manifest.Timeline!.Tracks.Count == 1, "Dropped media was not one Undo step.");
            SelectEditorLayer(scene, id); await WaitForFramesAsync();
            report["libraryFileDropReusesManagedImportAndUndo"] = "passed";
            await VerifyEditingLayoutAsync(scene, report);
            await VerifyTimelineFilmstripAsync(scene, clip, report);
            await Call("editor_timeline", new() { ["operation"] = "seek", ["frame"] = 36 }); await WaitForFramesAsync();
            var snapshot = scene.CaptureSave().Snapshot;
            var decoded = await EvaluateMediaPreviewAsync(snapshot, 36, 1280);
            var expected = new CanvasCompositor(decoded).Render();
            Require(presented is not null, "No video frame reached presentation."); var displayed = presented!.GetPixelBytes();
            foreach (int p in new[] { (20 * 640 + 20) * 4, (180 * 640 + 320) * 4, (300 * 640 + 600) * 4 })
                Require(Math.Abs(displayed[p] - expected.Pixels[p + 2]) <= 1 && Math.Abs(displayed[p + 1] - expected.Pixels[p + 1]) <= 1 && Math.Abs(displayed[p + 2] - expected.Pixels[p]) <= 1,
                    "The displayed video frame differs from the same-frame compositor.");
            report["realDecodedFrameOnExistingGpuCanvas"] = "passed";
            bool gpuEnabled = useGpuRendering; useGpuRendering = false; RenderCanvas(); await WaitForFramesAsync();
            var cpuDisplay = presented!.GetPixelBytes();
            Require(Math.Abs(cpuDisplay[(180 * 640 + 320) * 4] - expected.Pixels[(180 * 640 + 320) * 4 + 2]) <= 1,
                "CPU fallback did not display the same decoded video frame.");
            useGpuRendering = gpuEnabled; RenderCanvas(); await WaitForFramesAsync(); report["cpuVideoFallback"] = "passed";
            scene.AddTextLayer(new LayerTextStyle { Content = "FrameStage / COMPOSITOR", FontName = "Segoe UI", FontSize = 26, Red = 1, Green = 1, Blue = 1 }, new(28, 24));
            await WaitForFramesAsync();
            await Call("editor_media", new() { ["operation"] = "split", ["layerId"] = id.ToString(), ["frame"] = 48 });
            var right = scene.Snapshot.Manifest.Timeline.Tracks.Single(track => track.LayerId != id);
            Require(right.Media!.SourceInTicks == TimeSpan.TicksPerSecond * 2, "Split lost the source in point.");
            await Call("editor_timeline", new() { ["operation"] = "clip", ["layerId"] = right.LayerId.ToString(), ["inFrame"] = 60, ["outFrame"] = 96 });
            Require(scene.Snapshot.Manifest.Timeline.Tracks.Single(track => track.LayerId == right.LayerId).Media!.SourceInTicks == TimeSpan.TicksPerSecond * 5 / 2,
                "Left trim did not advance the media source.");
            var trimmed = scene.Snapshot.Manifest.Timeline.Tracks.Single(track => track.LayerId == right.LayerId);
            var asset = scene.Snapshot.Manifest.Media!.Single();
            Require(TimelineThumbnailTicks(trimmed, asset, trimmed.InFrame, 0, 100) == TimeSpan.TicksPerSecond * 5 / 2,
                "The filmstrip did not follow the trimmed source in point.");
            timelineDrag = (trimmed.LayerId, "clip", trimmed.InFrame, trimmed.OutFrame, -1, trimmed.InFrame + 12, TimelineX(trimmed.InFrame), 1u);
            Require(TimelineThumbnailTicks(trimmed, asset, trimmed.InFrame + 12, 0, 100) == TimeSpan.TicksPerSecond * 5 / 2,
                "Moving a clip changed its filmstrip source time.");
            CancelTimelineDrag();
            scene.Undo(); await WaitForFramesAsync();
            report["splitTrimAndSharedUndo"] = "passed";
            SeekTimeline(0); await WaitForFramesAsync(); await BeginTimelinePlaybackAsync();
            await WaitUntilAsync(() => timelineFrame >= 12, 6000);
            Require(timelinePlaying && mediaAudio is not null, "Native audio clock did not start.");
            report["nativeAudioClockAndPlayback"] = "passed";
            StopTimelinePlayback(); await WaitForFramesAsync();
            var latency = new List<double>();
            for (int i = 0; i < 20; i++) { var clock = Stopwatch.StartNew(); SeekTimeline(i * 3); latency.Add(clock.Elapsed.TotalMilliseconds); await WaitForFramesAsync(); }
            latency.Sort(); report["seekUiMilliseconds"] = new { median = latency[latency.Count / 2], p95 = latency[^1] };
            report["cache"] = new { MediaFrames.CachedBytes, MediaFrames.ByteBudget, MediaFrames.ProcessStarts };
            Require(MediaFrames.CachedBytes <= MediaFrames.ByteBudget, "Decoded frames exceeded the cache budget.");
            string output = Path.Combine(root, "FrameStage.mp4"); await ExportMediaAsync(output, propagateErrors: true);
            Require(File.Exists(output) && new FileInfo(output).Length > 1000, "MP4 export is missing.");
            await Call("editor_media", new() { ["operation"] = "export", ["path"] = Path.Combine(root, "McpExport.mp4") });
            Require(mediaExportJobId is not null && mediaExportWork is not null, "MCP export did not return an observable job.");
            await mediaExportWork!; Require(mediaExportStatus == "completed", "The MCP export job failed: " + mediaExportError);
            report["mcpObservableExportJob"] = "passed";
            SeekTimeline(7); await WaitForFramesAsync();
            int beforePreview = presentedFrameCount;
            await BeginTimelinePlaybackAsync();
            Require(await WaitUntilAsync(() => timelineFrame >= 24, 6000), "Rendered preview did not advance the timeline.");
            Require(timelinePlaying && presentedFrameCount == beforePreview,
                $"Playback after export still recomposited {presentedFrameCount - beforePreview} canvas frames.");
            StopTimelinePlayback(); await WaitForFramesAsync();
            Require(presentedFrameCount > beforePreview, "Stopping rendered preview did not restore the editable canvas.");
            report["renderedPreviewBypassesLiveCompositing"] = "passed";
            string saved = Path.Combine(root, "FrameStage.comp"); await ProjectStore.SaveAsync(scene.CaptureSave().Snapshot, saved);
            var reopened = new EditorDocument(await ProjectStore.LoadAsync(saved)); OpenDocument(reopened); ShowEditingWorkspace(true);
            SeekTimeline(60); await WaitForFramesAsync();
            Require(reopened.Snapshot.Manifest.Timeline!.Tracks.Count == 2 && reopened.Snapshot.Manifest.Layers.Any(layer => layer.Text is not null)
                && presented is not null, "The combined image/video project did not reopen.");
            report["textVideoAudioExportAndReopen"] = "passed";
            await MeasureMediaHdFramesAsync(root, report);
            await VerifyAudioTimelineEditingAsync(source, report);
            report["sampleProject"] = saved; report["sampleVideo"] = output; report["status"] = "passed";
        }
        catch (Exception ex) { report["status"] = "failed"; report["error"] = ex.ToString(); }
        finally { StopTimelinePlayback(); WriteProbeReport("media-probe.json", report); forceClose = true; Close(); }
    }

    private async Task VerifyEditingLayoutAsync(EditorDocument scene, Dictionary<string, object> report)
    {
        var history = scene.CurrentHistoryId;
        void CheckDock()
        {
            RootGrid.UpdateLayout();
            Require(clipInspectorVisible && clipInspectorDock.Children.Contains(clipInspectorScroll)
                && ReferenceEquals(clipInspectorScroll.Content, timelinePropertiesHost)
                && timelinePropertiesHost.ActualHeight > 80 && LayerList.Visibility == Microsoft.UI.Xaml.Visibility.Collapsed,
                "Clip properties were not exclusively docked in the inspector.");
            Require(ToolsColumn.Width.Value == 0 && CanvasScroll.ActualWidth > 200 && CanvasScroll.ActualHeight > 100,
                "Editing tools crowded out the preview.");
        }
        CheckDock();
        ShowHistoryPanel(false); RootGrid.UpdateLayout();
        Require(clipInspectorVisible && LayerList.Visibility == Microsoft.UI.Xaml.Visibility.Collapsed, "The editing workspace exposed layers.");
        ShowHistoryPanel(true); RootGrid.UpdateLayout();
        Require(!historyVisible && clipInspectorVisible && historyHost.Visibility == Microsoft.UI.Xaml.Visibility.Collapsed, "The editing workspace replaced its clip inspector.");
        ShowClipInspector(); CheckDock();
        ShowEditingWorkspace(false); await WaitForFramesAsync(); RootGrid.UpdateLayout();
        Require(!clipInspectorVisible && ReferenceEquals(timelinePropertiesFlyout.Content, timelinePropertiesHost)
            && ToolRailHost.Visibility == Microsoft.UI.Xaml.Visibility.Visible && LayerList.Visibility == Microsoft.UI.Xaml.Visibility.Visible,
            "Image mode did not restore its tools and properties flyout.");
        ShowEditingWorkspace(true); await WaitForFramesAsync(); CheckDock();
        AppWindow.Resize(new SizeInt32(1200, 900)); await Task.Delay(100); await WaitForFramesAsync(); CheckDock();
        Require(timelineCanvas.ActualWidth > 600 && MediaBinHost.ActualWidth >= 180 && LayersPane.ActualWidth >= 260,
            $"The compact editing workspace lost a usable panel: timeline={timelineCanvas.ActualWidth}, media={MediaBinHost.ActualWidth}, inspector={LayersPane.ActualWidth}.");
        report["editingLayout"] = new { rootWidth = RootGrid.ActualWidth, mediaWidth = MediaBinHost.ActualWidth,
            previewWidth = CanvasScroll.ActualWidth, inspectorWidth = LayersPane.ActualWidth };
        AppWindow.Resize(new SizeInt32(1440, 980)); await Task.Delay(100); await WaitForFramesAsync(); CheckDock();
        Require(scene.CurrentHistoryId == history, "Workspace or inspector switching changed document history.");
        report["editingDockTabsModeSwitchAndCompactWindow"] = "passed";
    }

    private async Task VerifyTimelineFilmstripAsync(EditorDocument scene, LayerAnimationTrack track, Dictionary<string, object> report)
    {
        var asset = scene.Snapshot.Manifest.Media!.Single();
        var still = scene.Snapshot.Manifest.Layers.First(layer => layer.Id != track.LayerId);
        Guid history = scene.CurrentHistoryId;
        Require(scene.SetAnimationClip(still.Id, 0, scene.Snapshot.Manifest.Timeline!.DurationFrames), "Could not create the still-image clip fixture.");
        await WaitForFramesAsync();
        Require(await WaitUntilAsync(() => timelineThumbnails.Keys.Any(key => key.Source == asset.Id && key.Ticks > 0)
            && timelineThumbnails.Keys.Any(key => key.Source == still.Id && key.Ticks == -1), 10000),
            "The visible video filmstrip and still-image thumbnail did not arrive.");
        Require(timelineThumbnailBytes <= TimelineThumbnailBudget && timelineThumbnailPlan.Length <= TimelineThumbnailRequestLimit,
            "Timeline thumbnails exceeded the bounded visible cache.");
        var samples = new List<double>(); var previous = timelineDrawProbe;
        try
        {
            timelineDrawProbe = (milliseconds, _) => samples.Add(milliseconds);
            for (int i = 0; i < 12; i++)
            {
                int before = samples.Count; timelineCanvas.Invalidate();
                Require(await WaitUntilAsync(() => samples.Count > before, 2000), "A requested filmstrip draw did not arrive.");
            }
        }
        finally { timelineDrawProbe = previous; }
        samples.Sort();
        Require(samples.Count >= 10, "Too few real filmstrip draws were observed.");
        report["timelineFilmstrip"] = new { cachedImages = timelineThumbnails.Count, bytes = timelineThumbnailBytes,
            budget = TimelineThumbnailBudget, trackHeight = TimelineTrackHeight, draws = samples.Count,
            drawMedianMs = samples[samples.Count / 2], drawP95Ms = samples[(int)((samples.Count - 1) * .95)] };
        await SaveWorkspaceCaptureAsync("timeline-filmstrip.png");
        Require(scene.Undo() && scene.CurrentHistoryId == history, "The still-image clip fixture did not restore the media sequence.");
        await WaitForFramesAsync();
    }

    private async Task MeasureMediaHdFramesAsync(string root, Dictionary<string, object> report)
    {
        var tools = MediaTools; string source = Path.Combine(root, "hd-source.mp4");
        await Task.Run(() => tools.RunAsync(false, ["-v", "error", "-y", "-f", "lavfi", "-i", "testsrc2=s=1920x1080:r=30:d=2",
            "-c:v", "libx264", "-preset", "ultrafast", "-threads", "2", "-pix_fmt", "yuv420p", source], mediaLifetime.Token));
        var scene = EditorDocument.Create(1920, 1080); scene.SetAnimationSettings(60, 30, false); OpenDocument(scene); ShowEditingWorkspace(true); await WaitForFramesAsync();
        await ImportMediaFileAsync(scene, source); await WaitForFramesAsync();
        var elapsed = new System.Collections.Concurrent.ConcurrentQueue<double>(); long started = 0;
        var previous = frameTimelineProbe; int starts = MediaFrames.ProcessStarts;
        frameTimelineProbe = stage =>
        {
            if (stage == "worker-start") Interlocked.Exchange(ref started, Stopwatch.GetTimestamp());
            if (stage == "publication-finished" && Interlocked.Read(ref started) is var tick && tick > 0) elapsed.Enqueue(Stopwatch.GetElapsedTime(tick).TotalMilliseconds);
        };
        try
        {
            timelineDrag = (Guid.Empty, "seek", 0, 60, 0, 0, 0, 1);
            for (int i = 1; i <= 30; i++) { SeekTimeline(i, stop: false); await WaitForFramesAsync(); }
        }
        finally { frameTimelineProbe = previous; CancelTimelineDrag(); }
        var times = elapsed.Order().ToArray(); Require(times.Length >= 20, "Too few actual HD frames were published.");
        report["hdRenderAndUploadMilliseconds"] = new { source = "1920x1080 H.264 30fps", previewMaximumEdge = 1280,
            samples = times.Length, median = times[times.Length / 2], p95 = times[(int)((times.Length - 1) * .95)], decoderStarts = MediaFrames.ProcessStarts - starts };
        report["hdFramePublication"] = "passed";
    }

    private async Task VerifyAudioTimelineEditingAsync(string source, Dictionary<string, object> report)
    {
        var scene = EditorDocument.Create(640, 360); OpenDocument(scene); await WaitForFramesAsync();
        var video = await ImportMediaFileAsync(scene, source); await WaitForFramesAsync();
        scene.SetAnimationSettings(144, 24, false); await WaitForFramesAsync();
        timelineLayer = video.Id; DetachSelectedAudio(); await WaitForFramesAsync();
        var audio = Timeline!.Tracks.Single(track => track.Media?.AudioOnly == true);
        int audioRow = scene.LayerCount - scene.Snapshot.Manifest.Layers.FindIndex(layer => layer.Id == audio.LayerId) - 1;
        Require(audioRow >= timelineVertical.Value - 1 && audioRow < timelineVertical.Value + timelineVertical.ViewportSize,
            "The new audio clip was left outside the visible timeline.");
        Require(Timeline.Tracks.Single(track => track.LayerId == video.Id).Media!.Muted && MediaExporter.AudioTracks(scene.Snapshot).Count() == 1,
            "Detach did not mute the original or duplicated the mixed audio.");
        Require(await WaitUntilAsync(() => timelineWaveforms.ContainsKey(audio.Media!.AssetId), 4000), "The source waveform was not generated.");
        Require(timelineWaveforms[audio.Media!.AssetId].Max() > .05, "The waveform does not represent the source sound.");
        timelineSnap.IsChecked = false;
        var extended = TimelineDragClip((audio.LayerId, "out", 0, 96, -1, 140, TimelineX(96), 1u));
        Require(extended.Out == 96, "Trim preview extended audio past the source end.");
        timelineLayer = audio.LayerId; SeekTimeline(48); SplitSelectedMedia(); await WaitForFramesAsync();
        Require(Timeline.Tracks.Count(track => track.Media?.AudioOnly == true) == 2, "The visible audio split action did not cut the audio.");
        OnUndo(this, new Microsoft.UI.Xaml.RoutedEventArgs()); await WaitForFramesAsync();
        timelineSnap.IsChecked = true; PrepareTimelineSnapping(audio.LayerId);
        Require(SnapTimelineFrame(47) == 48, "Clip edges did not snap to the playhead.");
        CancelTimelineDrag();
        SetTimelinePropertiesVisible(true); await Task.Delay(100); RootGrid.UpdateLayout(); await WaitForFramesAsync();
        Require(mediaVolume.IsEnabled && timelinePropertiesHost.ActualHeight > 60, "Audio controls were not available in clip properties.");
        Require(timelineTransformFields.Visibility == Microsoft.UI.Xaml.Visibility.Collapsed, "Audio clips showed unrelated visual transforms.");
        mediaVolume.Value = 65; await WaitForFramesAsync();
        Require(Math.Abs(Timeline!.Tracks.Single(track => track.LayerId == audio.LayerId).Media!.Volume - .65) < .0001,
            "The docked audio inspector did not edit the selected clip.");
        OnUndo(this, new Microsoft.UI.Xaml.RoutedEventArgs()); await WaitForFramesAsync();
        Require(Timeline!.Tracks.Single(track => track.LayerId == audio.LayerId).Media!.Volume == 1,
            "Docked audio editing did not undo in one step.");
        SetTimelinePropertiesVisible(false);
        report["audioDetachSplitWaveformAndTrimBounds"] = "passed";
    }
}
#endif
