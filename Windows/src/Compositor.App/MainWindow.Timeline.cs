using Compositor.Core;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using System.Diagnostics;
using Windows.Foundation;
using Windows.Storage.Pickers;
using Windows.System;

namespace Compositor.App;

public sealed partial class MainWindow
{
    private CanvasControl timelineCanvas = null!;
    private Grid timelineEditor = null!;
    private Button timelineCreate = null!, timelinePlay = null!, timelineExport = null!;
    private StackPanel timelineEmptyState = null!;
    private TextBlock timelineTime = null!;
    private ScrollBar timelineHorizontal = null!, timelineVertical = null!;
    private NumberBox timelineDuration = null!, timelineFps = null!, timelineIn = null!, timelineOut = null!;
    private CheckBox timelineLoop = null!;
    private ToggleButton timelinePreview = null!;
    private ComboBox timelineInterpolation = null!;
    private readonly Dictionary<AnimationProperty, NumberBox> timelineFields = [];
    private readonly Dictionary<AnimationProperty, double> pendingTimelineValues = [];
    private readonly List<Button> timelineKeyButtons = [];
    private readonly Stopwatch timelineClock = new();
    private int timelineFrame, timelineStartFrame;
    private Guid? timelineLayer;
    private Guid? timelineScrolledLayer;
    private double timelinePixelsPerFrame = 6;
    private bool timelineVisible, syncingTimeline, timelinePlaying, applyingTimeline, timelineExporting;
    private bool timelineNeedsFit = true;
    private Guid? timelineDocumentId;
    private (bool Preview, bool Exporting)? timelineAppliedMode;
    private CancellationTokenSource? timelineExportCancellation;
    private const double TimelineNamesWidth = 208, TimelineRulerHeight = 32, TimelineDetailedTrackHeight = 96;
    private bool? timelineCompactTracks;
    private bool TimelineTracksAreCompact => timelineCompactTracks ?? TimelineRows.Count >= 8;
    private double TimelineTrackHeight => TimelineTracksAreCompact ? 44 : TimelineDetailedTrackHeight;
    private (Guid Layer, string Kind, int Start, int End, int Key, int Anchor, double X, uint Pointer)? timelineDrag;
    internal IReadOnlyList<AudioBeatDetector.BeatMarker> detectedBeatMarkers = [];
    private int timelineBeatHover = -1;
    private ProjectTimeline? Timeline => document?.Snapshot.Manifest.Timeline;
    private bool TimelinePreviewActive => Timeline is not null && timelinePreview?.IsChecked == true;
    private bool CanEditTimeline => document is not null && !ProjectEditsInFlight && !timelineExporting && !timelinePlaying && !timelineStarting
        && !renamingLayer && aiEditor is null && selectionWorkResult is null && !renderInputs.HasPending;

    private void InitializeTimeline() => BuildTimelineChrome();

    /// <summary>Publishes detected audio beats/drops onto the ruler; an empty list clears the markers.</summary>
    internal void SetTimelineBeatMarkers(IReadOnlyList<AudioBeatDetector.BeatMarker> markers)
    {
        if (!DispatcherQueue.HasThreadAccess) { DispatcherQueue.TryEnqueue(() => SetTimelineBeatMarkers(markers)); return; }
        detectedBeatMarkers = markers ?? [];
        timelineBeatHover = -1;
        timelineCanvas?.Invalidate();
    }

    private static Windows.UI.Color Color(byte r, byte g, byte b) => Windows.UI.Color.FromArgb(255, r, g, b);
    private static Windows.UI.Color Color(byte a, byte r, byte g, byte b) => Windows.UI.Color.FromArgb(a, r, g, b);
    private Button TimelineButton(string key, string name, Action action)
    {
        var button = new Button { Name = name, Content = Loc.T(key), Padding = new(8, 3, 8, 3), MinWidth = 28 };
        AutomationProperties.SetName(button, Loc.T(key)); ToolTipService.SetToolTip(button, Loc.T(key)); button.Click += (_, _) => action(); return button;
    }
    private static NumberBox TimelineNumber(string key, string name, double value, double minimum, double maximum, double width)
    {
        var box = new NumberBox { Name = name, Value = value, Minimum = minimum, Maximum = maximum, Width = width, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Hidden, SmallChange = 1 };
        AutomationProperties.SetName(box, Loc.T(key)); ToolTipService.SetToolTip(box, Loc.T(key)); return box;
    }
    private static void AddTimelineField(StackPanel row, string key, FrameworkElement control)
    { row.Children.Add(new TextBlock { Text = Loc.T(key), VerticalAlignment = VerticalAlignment.Center, FontSize = 11 }); row.Children.Add(control); }
    private void OnToggleTimeline(object sender, RoutedEventArgs e) => ShowTimeline(TimelineToggle.IsChecked);
    private void ShowTimeline(bool visible)
    {
        if (ProjectEditsInFlight) { TimelineToggle.IsChecked = timelineVisible; SetStatus(Loc.T("TL_FinishEdit")); return; }
        StopTimelinePlayback(); CancelTimelineDrag(); CommitTimelineFields(); timelineVisible = visible; TimelineToggle.IsChecked = visible;
        TimelineHost.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (visible) { timelineLayer ??= selectedLayerId; ResizeTimeline(); RefreshTimeline(); if (timelineNeedsFit) FitTimeline(); }
        ScheduleTimelineThumbnails();
        RefreshTimelineMode(); RenderCanvas();
    }
    private void ResetTimelineForDocument()
    {
        sourceEditingReturn = null;
        compositionScopeSource = compositionScopeView = null; timelineRowsManifest = null;
        StopTimelinePlayback(); CancelTimelineDrag(); pendingTimelineValues.Clear();
        ClearTimelineThumbnails();
        // Beat markers belong to the audio of one project; never carry them onto the next.
        detectedBeatMarkers = []; timelineBeatHover = -1;
        timelineDocumentId = document?.Snapshot.Manifest.DocumentId; timelineFrame = 0; timelineLayer = selectedLayerId;
        timelinePreview.IsChecked = true; timelineAppliedMode = null;
        timelineNeedsFit = true; ResizeTimeline();
        timelineVisible = Timeline is not null; TimelineToggle.IsChecked = timelineVisible;
        TimelineHost.Visibility = timelineVisible ? Visibility.Visible : Visibility.Collapsed;
        RefreshTimeline(); RefreshTimelineMode();
    }
    private void RefreshTimelineMode()
    {
        bool preview = TimelineEditingBlocked || TimelinePreviewActive && (SelectedTimelineAudio || SelectedTimelineInactive);
        if (timelineAppliedMode == (preview, timelineExporting)) return;
        timelineAppliedMode = (preview, timelineExporting);
        CanvasHost.IsHitTestVisible = !preview; ToolOverlay.Visibility = preview ? Visibility.Collapsed : Visibility.Visible;
        RefreshTransformInspector(true);
    }
    private void RefreshTimeline()
    {
        if (timelineCanvas is null) return;
        if (timelineDocumentId != document?.Snapshot.Manifest.DocumentId) { ResetTimelineForDocument(); return; }
        timelineLayer = SelectedLayer?.Id;
#if DEBUG
        long refreshStart = Stopwatch.GetTimestamp(), refreshBytes = GC.GetAllocatedBytesForCurrentThread();
#endif
        var timeline = Timeline; syncingTimeline = true;
        try
        {
            bool enabled = timeline is not null;
            timelineEmptyState.Visibility = enabled ? Visibility.Collapsed : Visibility.Visible; timelineEditor.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
            bool editable = enabled && !timelinePlaying && !timelineExporting && !ProjectEditsInFlight;
            timelinePlay.IsEnabled = enabled && !timelineExporting;
            RefreshTimelineChrome();
            AutomationProperties.SetName(timelinePlay, Loc.T(timelinePlaying ? "TL_Pause" : "TL_Play"));
            timelineExport.IsEnabled = enabled;
            timelineExport.Content = Loc.T(timelineExporting ? "TL_CancelExport" : "TL_Export");
            timelineDuration.IsEnabled = timelineFps.IsEnabled = timelineLoop.IsEnabled = editable;
            timelinePreview.IsEnabled = !timelineExporting;
            timelineFrame = Math.Clamp(timelineFrame, 0, (timeline?.DurationFrames ?? 1) - 1);
            timelineDuration.Value = (double)(timeline?.DurationFrames ?? 120) / (timeline?.FramesPerSecond ?? 24); timelineFps.Value = timeline?.FramesPerSecond ?? 24;
            timelineLoop.IsChecked = timeline?.Loop ?? true;
            if (document?.Snapshot.Manifest.Layers.All(layer => layer.Id != timelineLayer) == true) timelineLayer = selectedLayerId;
            var layer = document?.Snapshot.Manifest.Layers.FirstOrDefault(layer => layer.Id == timelineLayer);
            var track = timeline?.Tracks.FirstOrDefault(track => track.LayerId == timelineLayer);
            timelineCreativeFields.Visibility = layer?.Adjustment?.IsCreativeEffect == true ? Visibility.Visible : Visibility.Collapsed;
            timelineIn.Value = (double)(track?.InFrame ?? 0) / (timeline?.FramesPerSecond ?? 24);
            timelineOut.Value = (double)(track?.OutFrame ?? timeline?.DurationFrames ?? 120) / (timeline?.FramesPerSecond ?? 24);
            timelineIn.IsEnabled = timelineOut.IsEnabled = editable && layer is not null && document!.CanEditLayer(layer.Id, LayerLocks.None);
            foreach (var (property, field) in timelineFields)
            {
                field.IsEnabled = editable && layer is not null && document!.CanEditLayer(layer.Id, property == AnimationProperty.Opacity ? LayerLocks.None
                    : property == AnimationProperty.EffectAmount ? LayerLocks.Pixels : LayerLocks.Position) && ProjectTimeline.Supports(layer, property);
                if (property is AnimationProperty.PositionX or AnimationProperty.PositionY)
                {
                    if (track?.PinAttachment is not null || track?.Constraint != null) field.IsEnabled = false;
                    ToolTipService.SetToolTip(field, Loc.T(track?.Constraint != null ? "LC_Driven" : track?.PinAttachment is not null ? "PA_Driven" : "TL_" + property));
                }
                if (track?.Constraint?.SecondAnchor != null && property is AnimationProperty.ScaleX or AnimationProperty.ScaleY or AnimationProperty.Rotation)
                    field.IsEnabled = false;
                if (property == AnimationProperty.EffectAmount) field.Maximum = layer?.Adjustment?.Kind == AdjustmentKind.Bloom ? 5 : 100;
            }
            foreach (var button in timelineKeyButtons) button.IsEnabled = editable && layer is not null && document!.CanEditLayer(layer.Id, LayerLocks.None);
            timelineInterpolation.IsEnabled = editable && layer is not null;
            RefreshTimelineValues(layer, track); RefreshTimelineScroll();
        }
        finally { syncingTimeline = false; }
        RefreshTimelineMode();
        RefreshMediaWorkspace();
#if DEBUG
        timelineRefreshProbe?.Invoke(Stopwatch.GetElapsedTime(refreshStart).TotalMilliseconds, GC.GetAllocatedBytesForCurrentThread() - refreshBytes);
#endif
    }
    private void RefreshTimelinePosition()
    {
        var layer = document?.Snapshot.Manifest.Layers.FirstOrDefault(layer => layer.Id == timelineLayer);
        var track = Timeline?.Tracks.FirstOrDefault(track => track.LayerId == timelineLayer);
        syncingTimeline = true;
        try { RefreshTimelineValues(layer, track); }
        finally { syncingTimeline = false; }
        if (mediaSplit is not null) mediaSplit.IsEnabled = CanEditTimeline && track?.Media is not null && timelineFrame > track.InFrame && timelineFrame < track.OutFrame;
        RefreshTimelineMode();
    }
    private void RefreshTimelineValues(ProjectLayerRecord? layer, LayerAnimationTrack? track)
    {
        if (layer is not null)
            foreach (var (property, field) in timelineFields)
            {
                if (pendingTimelineValues.ContainsKey(property)) continue;
                double value = TimelineDisplayValue(property, TimelineValue(layer, track, property));
                if (field.Value != value) field.Value = value;
            }
        string interpolation = "linear";
        int highlighted = -1;
        if (track is not null)
            foreach (var property in timelineFields.Keys)
                if (track.Keys(property).FirstOrDefault(key => TimelineKeyToFrame(track, key.Frame) == timelineFrame) is { } key)
                { interpolation = key.Interpolation; highlighted = timelineFrame; break; }
        int index = interpolation switch { "smooth" => 1, "hold" => 2, _ => 0 };
        if (timelineInterpolation.SelectedIndex != index) timelineInterpolation.SelectedIndex = index;
        UpdateTimelineTime();
        if (timelineDrag is { Kind: "key" } || timelineHighlightedFrame != highlighted) timelineCanvas.Invalidate();
        timelineHighlightedFrame = highlighted;
    }
    private double TimelineValue(ProjectLayerRecord layer, LayerAnimationTrack? track, AnimationProperty property)
    {
        double fallback = property switch { AnimationProperty.PositionX => layer.Transform.Center.X, AnimationProperty.PositionY => layer.Transform.Center.Y,
            AnimationProperty.Rotation => layer.Transform.Rotation,
            AnimationProperty.RotateX or AnimationProperty.RotateY => 0,
            AnimationProperty.Perspective => 900,
            AnimationProperty.Opacity => layer.OpacityOrOne,
            AnimationProperty.EffectAmount => layer.Adjustment?.EffectAmount ?? 0, _ => 1 };
        return track is null ? fallback : AnimationEvaluator.Sample(track.Keys(property), track.ContentOffsetFrames is { } offset ? timelineFrame - track.InFrame + offset : timelineFrame, fallback);
    }
    private static double TimelineDisplayValue(AnimationProperty property, double value) => property is AnimationProperty.ScaleX or AnimationProperty.ScaleY or AnimationProperty.Opacity ? value * 100 : value;
    private static double TimelineStoredValue(AnimationProperty property, double value) => property is AnimationProperty.ScaleX or AnimationProperty.ScaleY or AnimationProperty.Opacity ? value / 100 : value;
    private string TimelineEasing => timelineInterpolation.SelectedIndex switch { 1 => "smooth", 2 => "hold", _ => "linear" };
    private void TimelineChange(Func<bool> edit)
    {
        if (!CanEditTimeline) { SetStatus(Loc.T("TL_FinishEdit")); return; }
        applyingTimeline = true;
        try { if (!edit()) SetStatus(Loc.T("TL_Invalid")); }
        finally { applyingTimeline = false; RefreshTimeline(); RefreshTimelineMode(); }
    }
    private void ApplyTimelineSettings()
    {
        if (syncingTimeline || Timeline is null || !double.IsFinite(timelineDuration.Value) || !double.IsFinite(timelineFps.Value) || document is not { } owner) return;
        int fps = (int)Math.Round(timelineFps.Value); int frames = (int)Math.Round(timelineDuration.Value * fps);
        int frame = (int)Math.Round((double)timelineFrame * fps / Timeline.FramesPerSecond);
        StopTimelinePlayback(); TimelineChange(() => owner.SetAnimationSettings(frames, fps, timelineLoop.IsChecked == true));
        if (Timeline?.FramesPerSecond == fps) SeekTimeline(frame);
    }
    private void ApplyTimelineClip()
    {
        if (syncingTimeline || Timeline is not { } timeline || timelineLayer is not { } id || document is not { } owner
            || !double.IsFinite(timelineIn.Value) || !double.IsFinite(timelineOut.Value)) return;
        int start = (int)Math.Round(timelineIn.Value * timeline.FramesPerSecond), end = (int)Math.Round(timelineOut.Value * timeline.FramesPerSecond);
        TimelineChange(() => owner.SetAnimationClip(id, start, end));
    }
    private void CommitTimelineFields()
    {
        if (syncingTimeline || pendingTimelineValues.Count == 0) return;
        var values = pendingTimelineValues.ToDictionary(pair => pair.Key, pair => TimelineStoredValue(pair.Key, pair.Value)); pendingTimelineValues.Clear();
        if (document is { } owner && timelineLayer is { } id) TimelineChange(() => owner.SetAnimationKeys(id, timelineFrame, values, TimelineEasing));
    }
    private void AddTimelineKey()
    {
        if (document is not { } owner || timelineLayer is not { } id) return;
        pendingTimelineValues.Clear();
        var track = Timeline?.Tracks.FirstOrDefault(candidate => candidate.LayerId == id);
        var values = timelineFields.Where(pair => pair.Value.IsEnabled && (pair.Key is not (AnimationProperty.RotateX or AnimationProperty.RotateY or AnimationProperty.Perspective)
            || track?.Keys(pair.Key).Count > 0 || Math.Abs(pair.Value.Value - (pair.Key == AnimationProperty.Perspective ? 900 : 0)) > 1e-4))
            .ToDictionary(pair => pair.Key, pair => TimelineStoredValue(pair.Key, pair.Value.Value));
        TimelineChange(() => owner.SetAnimationKeys(id, timelineFrame, values, TimelineEasing));
    }
    private void ApplyTimelineInterpolation()
    {
        if (syncingTimeline || document is not { } owner || timelineLayer is not { } id || Timeline?.Tracks.FirstOrDefault(track => track.LayerId == id) is not { } track) return;
        var values = Enum.GetValues<AnimationProperty>().Where(property => track.Keys(property).Any(key => TimelineKeyToFrame(track, key.Frame) == timelineFrame))
            .ToDictionary(property => property, property => track.Keys(property).Single(key => TimelineKeyToFrame(track, key.Frame) == timelineFrame).Value);
        if (values.Count > 0) TimelineChange(() => owner.SetAnimationKeys(id, timelineFrame, values, TimelineEasing));
    }
    private void SeekTimeline(int frame, bool stop = true)
    {
        if (Timeline is not { } timeline || timelineExporting) return;
        bool stopped = stop && timelinePlaying;
        if (stop) { StopTimelinePlayback(); CommitTimelineFields(); }
        timeline = Timeline!;
        frame = Math.Clamp(frame, 0, timeline.DurationFrames - 1);
        if (timelineFrame == frame) { if (stopped) RefreshTimeline(); return; }
        timelineFrame = frame;
        if (TimelinePreviewActive && renderedTimelinePlayer is null)
        {
            // A seek changes time, not the document revision. Let the current frame
            // publish while the serial worker coalesces later seeks into the next frame.
            pendingFullRender = true; PumpRender();
        }
        if (timelinePlaying && (TimelineX(frame) < TimelineNamesWidth || TimelineX(frame) > timelineCanvas.ActualWidth - 12))
            timelineHorizontal.Value = Math.Clamp(frame - 1, 0, timelineHorizontal.Maximum);
        if (stopped) RefreshTimeline();
        else if (timelineDrag is { Kind: "seek" }) UpdateTimelineTime();
        else RefreshTimelinePosition();
    }
    private void ToggleTimelinePlayback()
    {
        if (timelinePlaying) { StopTimelinePlayback(); RefreshTimeline(); return; }
        if (timelineStarting) { StopTimelinePlayback(); RefreshTimeline(); return; }
        _ = BeginTimelinePlaybackAsync();
    }
    private void StopTimelinePlayback()
    {
        mediaPlaybackCancellation?.Cancel();
        mediaAudio?.Dispose(); mediaAudio = null;
        bool rendered = renderedTimelinePlayer is not null;
        StopRenderedTimelinePreview();
        if (!timelinePlaying) return;
        timelinePlaying = false; CompositionTarget.Rendering -= OnTimelinePlaybackFrame;
        timelineClock.Stop(); RefreshTimelineChrome();
        StopTimelinePlayheadAnimation(); RefreshTimelinePlayhead();
        timelineAppliedMode = null;
        SettleTimelinePreview(rendered);
        // Playback skips thumbnail refreshes; catch the stopped frame up once.
        if (SelectedLayer is { } thumbLayer && layerRows.TryGetValue(thumbLayer.Id, out var thumbGrid))
            RefreshLayerThumbnail((LayerRow)thumbGrid.Tag);
    }
    private void SettleTimelinePreview(bool rendered = false)
    {
        if (TimelinePreviewActive && (rendered || Timeline?.Tracks.Any(track => track.Media is not null) == true
            || document?.Snapshot.Manifest.Layers.Any(layer => layer.WebScene is not null) == true))
        { pendingFullRender = true; PumpRender(); }
    }
    private void OnTimelinePlaybackFrame(object? sender, object args) => TickTimelinePlayback();
    private void TickTimelinePlayback()
    {
        if (!timelinePlaying || Timeline is not { } timeline || windowClosed) { StopTimelinePlayback(); return; }
        int frame = (int)TimelinePlaybackPosition(timeline.FramesPerSecond);
        if (frame >= timeline.DurationFrames && !timeline.Loop)
        { StopTimelinePlayback(); SeekTimeline(timeline.DurationFrames - 1, stop: false); RefreshTimeline(); return; }
        SeekTimeline(frame % timeline.DurationFrames, stop: false);
    }
    private double TimelinePlaybackPosition(int fps) => renderedTimelinePlayer is { } rendered
        ? rendered.PlaybackSession.Position.TotalSeconds * fps
        : timelineStartFrame + (mediaAudio?.ElapsedSeconds ?? timelineClock.Elapsed.TotalSeconds) * fps;

    private void UpdateTimelineTime()
    {
        int fps = Timeline?.FramesPerSecond ?? 24;
        string text = TimelineTimecode(timelineFrame, fps);
        if (timelineTime.Text != text) timelineTime.Text = text;
        RefreshTimelinePlayhead();
    }
    private static string TimelineTimecode(int frame, int fps) =>
        $"{frame / fps / 3600:00}:{frame / fps / 60 % 60:00}:{frame / fps % 60:00}:{frame % fps:00}";
    private void RefreshTimelineScroll()
    {
        if (timelineCanvas is null || timelineHorizontal is null || timelineVertical is null) return;
        double frames = Math.Max(1, (timelineCanvas.ActualWidth - TimelineNamesWidth) / timelinePixelsPerFrame);
        timelineHorizontal.ViewportSize = frames; timelineHorizontal.LargeChange = frames * .8;
        timelineHorizontal.Maximum = Math.Max(0, (Timeline?.DurationFrames ?? 120) - frames);
        timelineHorizontal.Value = Math.Min(timelineHorizontal.Value, timelineHorizontal.Maximum);
        double rows = Math.Max(1, (timelineCanvas.ActualHeight - TimelineRulerHeight) / TimelineTrackHeight);
        timelineVertical.ViewportSize = rows; timelineVertical.LargeChange = rows;
        timelineVertical.Maximum = Math.Max(0, TimelineRows.Count - rows);
        timelineVertical.Value = Math.Min(timelineVertical.Value, timelineVertical.Maximum);
        if (timelineScrolledLayer != timelineLayer && timelineLayer is { } selected && timelineCanvas.ActualHeight >= TimelineRulerHeight + TimelineTrackHeight
            && document is { } owner)
        {
            var visibleLayers = TimelineRows;
            int index = visibleLayers.FindIndex(layer => layer.Id == TimelineClipRoot(selected));
            if (index >= 0)
            {
                int row = visibleLayers.Count - index - 1;
                double first = timelineVertical.Value;
                if (row < first) timelineVertical.Value = Math.Clamp(row, 0, timelineVertical.Maximum);
                else if (row + 1 > first + rows) timelineVertical.Value = Math.Clamp(row + 1 - rows, 0, timelineVertical.Maximum);
                timelineScrolledLayer = selected;
            }
        }
        RefreshTimelinePlayhead(restartAnimation: true); timelineCanvas.Invalidate(); ScheduleTimelineThumbnails();
    }
    private void ZoomTimeline(double factor)
    { timelineNeedsFit = false; timelinePixelsPerFrame = Math.Clamp(timelinePixelsPerFrame * factor, .02, 30); RefreshTimelineScroll(); }
    private void ResizeTimeline()
    {
        if (timelineCanvas is null || RootGrid.ActualHeight <= 0) return;
        double room = Math.Max(54, RootGrid.ActualHeight - 400);
        // The editing workspace needs room for real clips; the image workspace keeps the timeline
        // out of the way, but never so short that only two compact rows remain visible.
        double preferred = RootGrid.ActualHeight * (editingWorkspace ? .27 : .20);
        double rowFloor = TimelineRulerHeight + 3 * 44 + 2;
        preferred = editingWorkspace ? Math.Max(TimelineRulerHeight + TimelineTrackHeight, preferred) : Math.Max(rowFloor, preferred);
        timelineCanvas.Height = Math.Clamp(timelineHeightOverride ?? preferred, 54, Math.Min(420, room));
    }
    private void FitTimeline()
    {
        if (timelineCanvas.ActualWidth <= TimelineNamesWidth + 20) { timelineNeedsFit = true; return; }
        timelineNeedsFit = false;
        timelinePixelsPerFrame = Math.Clamp((timelineCanvas.ActualWidth - TimelineNamesWidth - 12) / (Timeline?.DurationFrames ?? 120), .02, 30);
        timelineHorizontal.Value = 0; RefreshTimelineScroll();
    }
    private double TimelineX(int frame) => TimelineNamesWidth + (frame - timelineHorizontal.Value) * timelinePixelsPerFrame;
    private int TimelineAt(double x) => Math.Clamp((int)Math.Round((x - TimelineNamesWidth) / timelinePixelsPerFrame + timelineHorizontal.Value), 0, (Timeline?.DurationFrames ?? 120) - 1);

    private async Task ExportTimelineFramesAsync()
    {
        StopTimelinePlayback();
        if (!CanEditTimeline || document is not { } owner || Timeline is null) return;
        StopTimelinePlayback(); CommitTimelineFields();
        try
        {
            var picker = new FolderPicker(); picker.FileTypeFilter.Add("*"); InitializeWithWindow(picker);
            var folder = await picker.PickSingleFolderAsync();
            if (folder is null || !ReferenceEquals(document, owner) || !CanEditTimeline) return;
            string output = Path.Combine(folder.Path, "Compositor-frames-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..6]);
            await ExportTimelineToDirectoryAsync(owner, output);
        }
        catch (Exception ex) { if (!windowClosed) Report(Loc.T("TL_ExportFailed"), ex); }
    }

    private async Task ExportTimelineToDirectoryAsync(EditorDocument owner, string output)
    {
        if (Directory.Exists(output) || File.Exists(output)) throw new ArgumentException("Choose a new directory for the PNG sequence.");
        var snapshot = owner.CaptureSave().Snapshot;
        var timeline = snapshot.Manifest.Timeline ?? throw new InvalidOperationException("Create a timeline first.");
        var web = snapshot.Manifest.Layers.Any(layer => layer.WebScene is not null) ? WebScenes : null;
        using var cancellation = new CancellationTokenSource(); timelineExportCancellation = cancellation;
        var token = cancellation.Token;
        timelineExporting = true; RefreshTimeline(); RefreshTimelineMode();
        try
        {
            Directory.CreateDirectory(output); SetStatus(Loc.T("TL_Exporting"));
            await Task.Run(async () =>
            {
                var compositor = new CanvasCompositor(snapshot);
                using var media = snapshot.Manifest.Media is { Count: > 0 } ? new Compositor.Media.MediaFrameProvider(MediaTools, byteBudget: 0) : null;
                for (int frame = 0; frame < timeline.DurationFrames; frame++)
                {
                    token.ThrowIfCancellationRequested();
                    var evaluated = media is null ? AnimationEvaluator.Evaluate(snapshot, frame)
                        : await media.EvaluateAsync(snapshot, frame, Math.Max(snapshot.Manifest.Width, snapshot.Manifest.Height), token);
                    compositor.SetSnapshot(await EvaluateWebScenesAsync(web, evaluated, frame, token));
                    byte[] png = await WicImaging.EncodePngAsync(compositor.Render(), token);
                    await File.WriteAllBytesAsync(Path.Combine(output, $"frame-{frame:D6}.png"), png, token);
                    if (frame % 12 == 0 || frame == timeline.DurationFrames - 1)
                    {
                        int completed = frame + 1;
                        DispatcherQueue.TryEnqueue(() => { if (!windowClosed && timelineExporting) SetStatus(Loc.F("TL_ExportProgress", completed, timeline.DurationFrames)); });
                    }
                }
                await File.WriteAllTextAsync(Path.Combine(output, "sequence.json"), System.Text.Json.JsonSerializer.Serialize(new
                { framesPerSecond = timeline.FramesPerSecond, durationFrames = timeline.DurationFrames, pattern = "frame-%06d.png" }), token);
            }, token);
            if (!windowClosed) SetStatus(Loc.F("TL_Exported", output));
        }
        catch (OperationCanceledException) { if (!windowClosed) SetStatus(Loc.F("TL_ExportCancelled", output)); }
        finally
        {
            timelineExportCancellation = null; timelineExporting = false;
            if (!windowClosed) { RefreshTimeline(); RefreshTimelineMode(); }
        }
    }
}
