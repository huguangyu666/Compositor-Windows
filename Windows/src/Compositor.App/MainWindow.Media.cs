using Compositor.Core;
using Compositor.Media;
using Compositor.Renderer;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Storage.Pickers;

namespace Compositor.App;

public sealed partial class MainWindow
{
    private bool editingWorkspace, mediaImporting, timelineStarting;
    private GridView mediaList = null!;
    private TextBlock mediaEmpty = null!;
    private Button mediaImport = null!, mediaAdd = null!, mediaAppend = null!, mediaSplit = null!, mediaDetach = null!, mediaRemove = null!, mediaExport = null!;
    private ToggleButton imageWorkspaceButton = null!, editWorkspaceButton = null!;
    private NumberBox mediaVolume = null!, mediaFadeIn = null!, mediaFadeOut = null!;
    private CheckBox mediaMute = null!;
    private Grid mediaAudioFields = null!;
    private Guid? mediaBinDocument;
    private string mediaBinStamp = "";
    private FfmpegTools? mediaTools;
    private MediaFrameProvider? mediaFrames;
    private MediaAudioPlayback? mediaAudio;
    private CancellationTokenSource? mediaPlaybackCancellation;
    private Task? mediaExportWork;
    private string? mediaExportJobId, mediaExportPath, mediaExportError;
    private string mediaExportStatus = "idle";
    private int mediaExportCompleted, mediaExportTotal;
    private readonly CancellationTokenSource mediaLifetime = new();
    private readonly string mediaStaging = CreateMediaStagingPath();

    private static string CreateMediaStagingPath()
    {
        if (Environment.GetCommandLineArgs().Any(arg => arg is "--media-probe" or "--agent-media-probe") &&
            Environment.GetEnvironmentVariable("COMPOSITOR_PREFERENCES_DIRECTORY") is { Length: > 0 } root)
            return Path.Combine(root, "MediaStaging", Guid.NewGuid().ToString("N"));
        if (Environment.GetCommandLineArgs().Contains("--health-check") &&
            Environment.GetEnvironmentVariable("COMPOSITOR_PREFERENCES_DIRECTORY") is { Length: > 0 } healthRoot)
            return Path.Combine(healthRoot, "MediaStaging", Guid.NewGuid().ToString("N"));
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Compositor", "MediaStaging", Guid.NewGuid().ToString("N"));
    }
    private sealed record MediaBinItem(ProjectMediaAsset Asset, Surface Poster)
    { public override string ToString() => MediaDisplayName(Asset); }

    private FfmpegTools MediaTools => mediaTools ??= FfmpegTools.Find();
    private MediaFrameProvider MediaFrames => mediaFrames ??= new(MediaTools);
    private bool TimelineEditingBlocked => TimelinePreviewActive && (timelinePlaying || timelineStarting ||
        Timeline?.Tracks.FirstOrDefault(track => track.LayerId == selectedLayerId) is { } track &&
        Enum.GetValues<AnimationProperty>().Any(property => track.Keys(property).Count > 0));
    private bool SelectedMediaLayer => Timeline?.Tracks.Any(track => track.LayerId == selectedLayerId && track.Media is not null) == true;
    private bool SelectedTimelineAudio => Timeline?.Tracks.FirstOrDefault(track => track.LayerId == selectedLayerId)?.Media is { } media
        && (media.AudioOnly || document?.Snapshot.Manifest.Media?.FirstOrDefault(asset => asset.Id == media.AssetId)?.HasVideo != true);
    private bool SelectedTimelineInactive => Timeline?.Tracks.FirstOrDefault(track => track.LayerId == selectedLayerId) is { } track
        && (timelineFrame < track.InFrame || timelineFrame >= track.OutFrame);

    /// <summary>Some pipelines name an import after its asset id. Show a readable label instead of
    /// a GUID so the bin, drag previews and tooltips stay scannable.</summary>
    private static string MediaDisplayName(ProjectMediaAsset asset)
    {
        bool identifier = Guid.TryParse(asset.Name, out _)
            || string.Equals(asset.Name, asset.Id.ToString(), StringComparison.OrdinalIgnoreCase)
            || string.Equals(asset.Name, asset.Id.ToString("N"), StringComparison.OrdinalIgnoreCase);
        if (!identifier && !string.IsNullOrWhiteSpace(asset.Name)) return asset.Name;
        string kind = Loc.T(asset.HasVideo ? "TL_Video" : "TL_Audio");
        return kind + "  " + TimeSpan.FromTicks(asset.DurationTicks).ToString(@"mm\:ss");
    }

    /// <summary>Layer name for display: machine-named media layers show their asset label.</summary>
    private string LayerDisplayName(ProjectLayerRecord? layer)
    {
        if (layer is null) return Loc.T("TL_NoClip");
        if (!string.IsNullOrWhiteSpace(layer.Name) && !Guid.TryParse(layer.Name, out _)) return layer.Name;
        if (document?.Snapshot.Manifest is { } manifest
            && manifest.Timeline?.Tracks.FirstOrDefault(track => track.LayerId == layer.Id)?.Media is { } media
            && (manifest.Media?.FirstOrDefault(asset => asset.Id == media.AssetId) ?? null) is { } source)
            return MediaDisplayName(source);
        return layer.Name;
    }

    private void InitializeMediaWorkspace()
    {
        var modes = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3 };
        imageWorkspaceButton = new ToggleButton { Content = Loc.T("MD_Image"), IsChecked = true, Padding = new(12, 4, 12, 4), MinWidth = 64 };
        editWorkspaceButton = new ToggleButton { Content = Loc.T("MD_Edit"), Padding = new(12, 4, 12, 4), MinWidth = 64 };
        imageWorkspaceButton.Click += (_, _) => ShowEditingWorkspace(false); editWorkspaceButton.Click += (_, _) => ShowEditingWorkspace(true);
        AutomationProperties.SetName(imageWorkspaceButton, Loc.T("MD_Image")); AutomationProperties.SetAutomationId(imageWorkspaceButton, "ImageWorkspace");
        AutomationProperties.SetName(editWorkspaceButton, Loc.T("MD_Edit")); AutomationProperties.SetAutomationId(editWorkspaceButton, "MotionWorkspace");
        ToolTipService.SetToolTip(imageWorkspaceButton, Loc.T("WS_ImageWorkspaceHint")); ToolTipService.SetToolTip(editWorkspaceButton, Loc.T("WS_MotionWorkspaceHint"));
        modes.Children.Add(imageWorkspaceButton); modes.Children.Add(editWorkspaceButton); WorkspaceModeHost.Child = modes;
        var bin = new Grid();
        // Canonical bin structure, shared with MainWindow.CompositionLibrary:
        //   0 header, 1 category tabs + search controls, 2 list (star), 3 footer.
        bin.RowDefinitions.Add(new() { Height = GridLength.Auto });
        bin.RowDefinitions.Add(new() { Height = GridLength.Auto });
        bin.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        bin.RowDefinitions.Add(new() { Height = GridLength.Auto });
        var binHeader = new Grid { Height = 40, Padding = new(12, 0, 8, 0), BorderBrush = Tokens.Brush(Tokens.BorderSubtle), BorderThickness = new(0, 0, 0, 1) };
        binHeader.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) }); binHeader.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        binHeader.Children.Add(new TextBlock { Text = Loc.T("LB_Library"), FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        mediaImport = TimelineButton("MD_Import", "MediaImport", () => _ = PickMediaAsync()); mediaImport.Content = Loc.T("MD_ImportShort");
        mediaImport.Height = 28; mediaImport.FontSize = 12; mediaImport.BorderThickness = new(0); mediaImport.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        Grid.SetColumn(mediaImport, 1); binHeader.Children.Add(mediaImport); bin.Children.Add(binHeader);
        var listHost = new Grid { Padding = new(6, 8, 6, 8) }; Grid.SetRow(listHost, 2); bin.Children.Add(listHost);
        InitializeMediaEmptyState(listHost);
        mediaList = new GridView { SelectionMode = ListViewSelectionMode.Single, CanDragItems = true, AllowDrop = false, IsItemClickEnabled = false,
            Visibility = Visibility.Collapsed, Padding = new(0),
            ItemsPanel = (ItemsPanelTemplate)Microsoft.UI.Xaml.Markup.XamlReader.Load("<ItemsPanelTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><ItemsWrapGrid Orientation='Horizontal'/></ItemsPanelTemplate>") };
        mediaList.ItemContainerStyle = new Style { TargetType = typeof(GridViewItem), Setters =
        {
            new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch),
            new Setter(Control.PaddingProperty, new Thickness(6)),
        } };
        ScrollViewer.SetHorizontalScrollMode(mediaList, ScrollMode.Disabled);
        ScrollViewer.SetHorizontalScrollBarVisibility(mediaList, ScrollBarVisibility.Disabled);
        mediaList.SizeChanged += (_, _) => RefreshMediaTileLayout(); mediaList.Loaded += (_, _) => RefreshMediaTileLayout();
        AutomationProperties.SetName(mediaList, Loc.T("MD_Media"));
        mediaList.ContainerContentChanging += (_, args) =>
        {
            if (!args.InRecycleQueue && args.Item is DesignBinItem design)
            {
                args.ItemContainer.ContentTemplate = null; args.ItemContainer.Content = DesignLibraryCard(design);
                args.Handled = true; return;
            }
            if (args.InRecycleQueue || args.Item is not MediaBinItem item) return;
            UIElement preview = item.Asset.HasVideo ? new Image { Source = MediaBitmap(item.Poster), Stretch = Stretch.Uniform }
                : new TextBlock { Text = "♫", FontSize = Tokens.IconHero, Opacity = .7, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            string details = $"{TimeSpan.FromTicks(item.Asset.DurationTicks):mm\\:ss}" + (item.Asset.HasVideo ? $"  ·  {item.Asset.Width} × {item.Asset.Height}" : "  ·  " + Loc.T("TL_Audio"));
            args.ItemContainer.ContentTemplate = null;
            args.ItemContainer.Content = LibraryPreviewCard(preview, MediaDisplayName(item.Asset), details);
            args.Handled = true;
        };
        mediaList.DoubleTapped += (_, _) => AddSelectedMedia(); mediaList.SelectionChanged += (_, _) => RefreshMediaControls();
        mediaList.DragItemsStarting += (_, args) =>
        {
            if (args.Items.FirstOrDefault() is MediaBinItem item) args.Data.Properties["FrameStageAssetId"] = item.Asset.Id.ToString();
            else if (args.Items.FirstOrDefault() is DesignBinItem design) args.Data.Properties["FrameStageDesignId"] = design.Asset.Id.ToString();
        };
        listHost.Children.Add(mediaList);
        var footer = new Grid { ColumnSpacing = 6, Padding = new(10, 8, 10, 10), BorderBrush = Tokens.Brush(Tokens.BorderSubtle), BorderThickness = new(0, 1, 0, 0) };
        footer.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) }); footer.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        Grid.SetRow(footer, 3); bin.Children.Add(footer);
        mediaAdd = TimelineButton("MD_Add", "MediaAdd", AddSelectedMedia); mediaAdd.Content = Loc.T("MD_InsertShort"); mediaAdd.HorizontalAlignment = HorizontalAlignment.Stretch; footer.Children.Add(mediaAdd);
        mediaAppend = TimelineButton("MD_Append", "MediaAppend", () => InsertSelectedLibraryAt(Timeline?.DurationFrames ?? 0));
        mediaAppend.Content = Loc.T("MD_AppendShort"); mediaAppend.HorizontalAlignment = HorizontalAlignment.Stretch; Grid.SetColumn(mediaAppend, 1); footer.Children.Add(mediaAppend);
        ToolTipService.SetToolTip(mediaList, Loc.T("MD_Hint"));
        MediaBinHost.Child = bin;
        InitializeCompositionLibrary(bin, listHost, footer);
        InitializeMediaBinDrop();
        InitializeEditingLayout();
        timelineCanvas.AllowDrop = true;
        timelineCanvas.DragOver += (_, e) => { if (e.DataView.Properties.ContainsKey("FrameStageAssetId") || e.DataView.Properties.ContainsKey("FrameStageDesignId")) { e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy; e.Handled = true; } };
        timelineCanvas.Drop += (_, e) =>
        {
            if (e.DataView.Properties.TryGetValue("FrameStageDesignId", out var designValue) && Guid.TryParse(designValue as string, out var designId)
                && compositionLibraryItems.FirstOrDefault(item => item.Asset.Id == designId) is { } design)
            { _ = InsertLibraryDesignAsync(design, TimelineAt(e.GetPosition(timelineCanvas).X)); e.Handled = true; return; }
            if (e.DataView.Properties.TryGetValue("FrameStageAssetId", out var value) && Guid.TryParse(value as string, out var id)
                && mediaList.Items.OfType<MediaBinItem>().FirstOrDefault(item => item.Asset.Id == id) is { } item)
            { AddMediaAt(item, TimelineAt(e.GetPosition(timelineCanvas).X)); e.Handled = true; }
        };
    }

    private static WriteableBitmap MediaBitmap(Surface source)
    {
        var small = CanvasThumbnail.Draw(source.Width, source.Height, 200, new LayerTransform { Size = new(source.Width, source.Height) }, source, null);
        var bitmap = new WriteableBitmap(small.Width, small.Height); var bytes = new byte[small.Pixels.Length];
        SurfacePresentation.FillBgra(small, bytes, small.Width, 0, 0, small.Width, small.Height);
        using var stream = bitmap.PixelBuffer.AsStream(); stream.Write(bytes); bitmap.Invalidate(); return bitmap;
    }

    private void OnToggleEditingWorkspace(object sender, RoutedEventArgs e) => ShowEditingWorkspace(EditingWorkspaceToggle.IsChecked);
    private void ShowEditingWorkspace(bool visible)
    {
        if (visible && sourceEditingReturn is not null) { ReturnFromTimelineSource(); return; }
        if (ProjectEditsInFlight) { imageWorkspaceButton.IsChecked = !editingWorkspace; editWorkspaceButton.IsChecked = editingWorkspace; SetStatus(Loc.T("TL_FinishEdit")); return; }
        StopTimelinePlayback(); CommitTimelineFields(); bool changed = editingWorkspace != visible; editingWorkspace = visible;
        if (visible && TimelineClipRoot(selectedLayerId) is { } root && root != selectedLayerId && document is { } owner) SelectEditorLayer(owner, root);
        if (changed)
        {
            if (visible) imageWorkspaceTool = tool;
        }
        imageWorkspaceButton.IsChecked = !visible; editWorkspaceButton.IsChecked = visible; EditingWorkspaceToggle.IsChecked = visible;
        SetEditingLayout(visible, changed);
        if (visible) ShowTimeline(true); else ShowTimeline(false);
        timelineAppliedMode = null; RefreshTimelineMode(); RefreshMediaWorkspace(); ResizeTimeline(); RenderCanvas();
        if (changed) ToolCombo.SelectedIndex = (int)(visible ? CanvasTool.Move : imageWorkspaceTool);
    }

    private void RefreshMediaWorkspace()
    {
        if (mediaList is null || document is not { } owner) return;
        var assets = owner.Snapshot.Manifest.Media ?? [];
        string search = librarySearch?.Text ?? "";
        string stamp = $"{showCompositionLibrary}:{libraryRevision}:{search}:" + string.Join(',', assets.Select(asset => asset.Id));
        if (mediaBinDocument != owner.Snapshot.Manifest.DocumentId || stamp != mediaBinStamp)
        {
            mediaBinDocument = owner.Snapshot.Manifest.DocumentId; mediaBinStamp = stamp; mediaList.Items.Clear();
            AutomationProperties.SetName(mediaList, Loc.T(showCompositionLibrary ? "LB_Designs" : "LB_Project"));
            foreach (var asset in assets.Where(asset => !showCompositionLibrary && asset.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase)))
            {
                var track = owner.Snapshot.Manifest.Timeline?.Tracks.FirstOrDefault(track => track.Media?.AssetId == asset.Id);
                var poster = track is not null && owner.Snapshot.Images.TryGetValue(track.LayerId, out var image) ? image : new Surface(1, 1);
                mediaList.Items.Add(new MediaBinItem(asset, poster));
            }
            if (showCompositionLibrary) foreach (var item in compositionLibraryItems.Where(item => item.Asset.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase))) mediaList.Items.Add(item);
            ScheduleTimelineWaveforms(owner);
        }
        RefreshMediaEmptyState();
        RefreshMediaControls();
        RefreshMotionLibraryVisibility();
    }

    private void RefreshMediaControls()
    {
        if (mediaImport is null || mediaSplit is null) return;
        bool editable = CanEditTimeline && !mediaImporting && !timelineStarting;
        var track = Timeline?.Tracks.FirstOrDefault(item => item.LayerId == timelineLayer);
        mediaImport.IsEnabled = !mediaImporting && !timelineExporting; mediaAdd.IsEnabled = mediaAppend.IsEnabled = editable && !compositionInserting && mediaList.SelectedItem is MediaBinItem or DesignBinItem;
        mediaEmptyImport.IsEnabled = mediaImport.IsEnabled && !ProjectEditsInFlight;
        mediaAdd.Content = Loc.T(editingWorkspace ? "MD_InsertShort" : "LB_AddCanvas"); mediaAppend.Visibility = editingWorkspace ? Visibility.Visible : Visibility.Collapsed;
        if (publishComposition is not null) { publishComposition.Visibility = editingWorkspace ? Visibility.Collapsed : Visibility.Visible; publishComposition.IsEnabled = CanPublishComposition; newLibrarySequence.IsEnabled = !ProjectEditsInFlight; }
        mediaSplit.IsEnabled = editable && track?.Media is not null && timelineFrame > track.InFrame && timelineFrame < track.OutFrame;
        mediaDetach.IsEnabled = editable && track?.Media is { AudioOnly: false, Muted: false } source
            && document?.Snapshot.Manifest.Media?.FirstOrDefault(asset => asset.Id == source.AssetId) is { HasAudio: true, HasVideo: true };
        mediaRemove.IsEnabled = editable && track?.Media is not null; mediaExport.IsEnabled = Timeline is not null && !mediaImporting;
        mediaExport.Content = Loc.T(timelineExporting ? "TL_CancelExport" : "MD_Export");
        AutomationProperties.SetName(mediaExport, Loc.T(timelineExporting ? "TL_CancelExport" : "MD_Export"));
        mediaAudioFields.Visibility = editingWorkspace && track?.Media is not null ? Visibility.Visible : Visibility.Collapsed;
        if (track?.Media is { } clip)
        {
            bool previous = syncingTimeline; syncingTimeline = true;
            try { mediaVolume.Value = clip.Volume * 100; mediaMute.IsChecked = clip.Muted;
                mediaFadeIn.Value = clip.FadeInFrames / (double)Timeline!.FramesPerSecond; mediaFadeOut.Value = clip.FadeOutFrames / (double)Timeline.FramesPerSecond; }
            finally { syncingTimeline = previous; }
        }
        mediaAudioFields.IsHitTestVisible = editable;
    }

    private async Task PickMediaAsync()
    {
        StopTimelinePlayback();
        if (document is not { } owner || mediaImporting || timelineExporting) return;
        try
        {
            var picker = new FileOpenPicker(); foreach (var extension in ProjectMediaAsset.Extensions) picker.FileTypeFilter.Add(extension); InitializeWithWindow(picker);
            var files = await picker.PickMultipleFilesAsync();
            foreach (var file in files)
            { if (!ReferenceEquals(document, owner)) break; await ImportMediaFileAsync(owner, file.Path); }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!windowClosed) Report(Loc.T("MD_Error"), ex); }
    }

    private async Task<ProjectLayerRecord> ImportMediaFileAsync(EditorDocument owner, string path, System.Text.Json.Nodes.JsonObject? editorArgs = null)
    {
        if (mediaImporting || timelineExporting || !CanEditTimeline) throw new InvalidOperationException(Loc.T("TL_FinishEdit"));
        int? requestedFrame = editorArgs?["frame"]?.GetValue<int>();
        if (requestedFrame is < 0 or >= ProjectTimeline.MaxFrames)
            throw new ArgumentException($"Import frame must be between 0 and {ProjectTimeline.MaxFrames - 1}.");
        mediaImporting = true; RefreshMediaControls(); SetStatus(Loc.T("MD_Importing"));
        ImportedMedia? imported = null; bool accepted = false;
        try
        {
            var tools = MediaTools;
            var result = await Task.Run(() => FfmpegMedia.ImportAsync(tools, path, mediaStaging, mediaLifetime.Token));
            imported = result;
            if (windowClosed || !ReferenceEquals(document, owner)) throw new OperationCanceledException();
            ProjectLayerRecord? layer = null;
            var retired = documentRetired.Task;
            var applied = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            QueueCanvasInput(owner, () =>
            {
                try
                {
                    if (editorArgs is not null) RequireEditorTarget(editorArgs);
                    if (ReferenceEquals(document, owner) && !windowClosed)
                        layer = owner.ImportMedia(result.Asset, result.Path, result.Poster, requestedFrame ?? timelineFrame);
                    applied.TrySetResult();
                }
                catch (Exception ex) { applied.TrySetException(ex); }
            });
            if (await Task.WhenAny(applied.Task, retired) != applied.Task) throw new OperationCanceledException();
            await applied.Task.WaitAsync(mediaLifetime.Token);
            if (layer is null) throw new InvalidOperationException(Loc.T("TL_Invalid"));
            accepted = true;
            timelineLayer = layer.Id; SelectEditorLayer(owner, layer.Id); ShowEditingWorkspace(true); FitTimeline();
            SetStatus(Loc.F("MD_Imported", result.Asset.Name)); return layer;
        }
        finally
        {
            if (!accepted && imported is not null) { try { File.Delete(imported.Path); } catch (IOException) { } }
            mediaImporting = false; RefreshMediaWorkspace();
        }
    }

    private void AddSelectedMedia()
    { InsertSelectedLibraryAt(timelineFrame); }
    private void AddMediaAt(MediaBinItem item, int frame)
    {
        StopTimelinePlayback(); if (document is not { } owner) return;
        ProjectLayerRecord? layer = null; TimelineChange(() => (layer = owner.AddMediaClip(item.Asset.Id, item.Poster, frame)) is not null);
        if (layer is not null) { timelineLayer = layer.Id; SelectEditorLayer(owner, layer.Id); FitTimeline(); RefreshTimeline(); }
    }
    private void SplitSelectedMedia()
    {
        StopTimelinePlayback(); if (document is not { } owner || timelineLayer is not { } id) return;
        ProjectLayerRecord? right = null; TimelineChange(() => (right = owner.SplitMediaClip(id, timelineFrame)) is not null);
        if (right is not null) { timelineLayer = right.Id; SelectEditorLayer(owner, right.Id); RefreshTimeline(); }
    }
    private void DeleteSelectedMedia()
    { if (document is { } owner && timelineLayer is { } id) TimelineChange(() => owner.DeleteLayer(id)); }
    private void DetachSelectedAudio()
    {
        StopTimelinePlayback(); if (document is not { } owner || timelineLayer is not { } id) return;
        var source = owner.Snapshot.Manifest.Layers.FirstOrDefault(layer => layer.Id == id); ProjectLayerRecord? audio = null;
        TimelineChange(() => (audio = owner.DetachMediaAudio(id, source?.Name + " · " + Loc.T("TL_Audio"))) is not null);
        if (audio is not null) { timelineLayer = audio.Id; SelectEditorLayer(owner, audio.Id); RefreshTimeline(); }
    }
    private void ApplyMediaAudio()
    {
        if (syncingTimeline || document is not { } owner || timelineLayer is not { } id || Timeline is not { } timeline) return;
        if (!double.IsFinite(mediaVolume.Value) || !double.IsFinite(mediaFadeIn.Value) || !double.IsFinite(mediaFadeOut.Value)) return;
        TimelineChange(() => owner.SetMediaAudio(id, mediaVolume.Value / 100, mediaMute.IsChecked == true,
            (int)Math.Round(mediaFadeIn.Value * timeline.FramesPerSecond), (int)Math.Round(mediaFadeOut.Value * timeline.FramesPerSecond)));
    }

    private void InitializeMediaTimeline(StackPanel header)
    {
        mediaSplit = TimelineIconButton("MD_SplitAtPlayhead", "MediaSplit", "\uE8C6", SplitSelectedMedia);
        mediaRemove = TimelineIconButton("MD_Delete", "MediaDelete", "\uE74D", DeleteSelectedMedia);
        mediaDetach = TimelineIconButton("MD_Detach", "MediaDetachAudio", "\uE8D6", DetachSelectedAudio);
        mediaExport = TimelineButton("MD_Export", "MediaExport", () => _ = ExportMediaAsync());
        header.Children.Add(mediaSplit); header.Children.Add(mediaDetach); header.Children.Add(mediaRemove);
        foreach (var button in new[] { mediaSplit, mediaDetach, mediaRemove })
        { button.Height = 28; button.BorderThickness = new(0); button.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent); button.FontSize = 12; }
        mediaVolume = TimelineNumber("MD_Volume", "MediaVolume", 100, 0, 400, 64);
        mediaFadeIn = TimelineNumber("MD_FadeIn", "MediaFadeIn", 0, 0, 9000, 64);
        mediaFadeOut = TimelineNumber("MD_FadeOut", "MediaFadeOut", 0, 0, 9000, 64);
        FormatSecondsField(mediaFadeIn); FormatSecondsField(mediaFadeOut);
        mediaMute = new CheckBox { Content = Loc.T("MD_Mute"), MinWidth = 0 };
        var fields = TimelineInspectorSection("TL_Audio",
            TimelineInspectorPair(Loc.T("MD_Volume"), mediaVolume, "", mediaMute),
            TimelineInspectorPair(Loc.T("MD_FadeIn"), mediaFadeIn, Loc.T("MD_FadeOut"), mediaFadeOut));
        mediaVolume.ValueChanged += (_, _) => ApplyMediaAudio(); mediaFadeIn.ValueChanged += (_, _) => ApplyMediaAudio();
        mediaFadeOut.ValueChanged += (_, _) => ApplyMediaAudio(); mediaMute.Click += (_, _) => ApplyMediaAudio();
        mediaAudioFields = new Grid { Visibility = Visibility.Collapsed }; mediaAudioFields.Children.Add(fields);
    }

    private async Task BeginTimelinePlaybackAsync()
    {
        if (!CanEditTimeline || timelineStarting || Timeline is not { } timeline || document is not { } owner) return;
        CommitTimelineFields(); timelinePreview.IsChecked = true;
        if (timelineFrame >= timeline.DurationFrames - 1) timelineFrame = 0;
        timelineStarting = true; RefreshTimelineMode(); RefreshTimeline();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(mediaLifetime.Token); mediaPlaybackCancellation = cancellation;
        MediaAudioPlayback? audio = null;
        try
        {
            int start = timelineFrame;
            bool rendered = await TryPlayRenderedTimelinePreviewAsync(owner, timeline, start, cancellation.Token);
            var snapshot = rendered ? null : owner.CaptureSave().Snapshot;
            if (snapshot?.Manifest.Media is { Count: > 0 })
            {
                var frames = MediaFrames;
                await Task.Run(() => frames.EvaluateAsync(snapshot, start, 1280, cancellation.Token));
                try { audio = await Task.Run(() => MediaAudioPlayback.CreateAsync(snapshot, start, cancellation.Token)); }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { App.Log("Audio preview: " + ex); SetStatus(Loc.T("MD_AudioUnavailable")); }
            }
            cancellation.Token.ThrowIfCancellationRequested();
            if (windowClosed || !ReferenceEquals(document, owner)) return;
            mediaAudio = audio; audio = null; timelineStartFrame = timelineFrame; timelinePlaying = true;
            mediaAudio?.Start(); timelineClock.Restart(); CompositionTarget.Rendering += OnTimelinePlaybackFrame;
            RefreshTimelineChrome(); timelineAppliedMode = null; RefreshTimeline(); RefreshTimelineMode();
            if (!rendered) RenderCanvas();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!windowClosed) Report(Loc.T("MD_Error"), ex); }
        finally
        {
            audio?.Dispose(); if (ReferenceEquals(mediaPlaybackCancellation, cancellation)) mediaPlaybackCancellation = null;
            timelineStarting = false; if (!windowClosed) { timelineAppliedMode = null; RefreshTimeline(); RefreshTimelineMode(); }
        }
    }

    private async Task ExportMediaAsync(string? path = null, bool propagateErrors = false, bool forPreview = false, int inFrame = 0, int? outFrame = null)
    {
        if (timelineExporting) { timelineExportCancellation?.Cancel(); return; }
        StopTimelinePlayback(); if (!CanEditTimeline || document is not { } owner || Timeline is null) return;
        try
        {
            if (path is null)
            {
                var picker = new FileSavePicker { SuggestedFileName = "FrameStage-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") };
                picker.FileTypeChoices.Add("MP4", [".mp4"]); InitializeWithWindow(picker); var file = await picker.PickSaveFileAsync();
                if (file is null || !ReferenceEquals(document, owner) || !CanEditTimeline) return; path = file.Path;
            }
            CommitTimelineFields(); var snapshot = owner.CaptureSave().Snapshot; var tools = MediaTools;
            int end = outFrame ?? snapshot.Manifest.Timeline!.DurationFrames;
            if (inFrame < 0 || end > snapshot.Manifest.Timeline!.DurationFrames || inFrame >= end)
                throw new ArgumentOutOfRangeException(nameof(inFrame), "Choose a nonempty frame range inside the timeline.");
            bool partial = inFrame != 0 || end != snapshot.Manifest.Timeline.DurationFrames;
            Guid sourceHistory = owner.CurrentHistoryId;
            var web = snapshot.Manifest.Layers.Any(layer => layer.WebScene is not null) ? WebScenes : null;
            using var cancellation = new CancellationTokenSource(); timelineExportCancellation = cancellation; timelineExporting = true;
            mediaExportJobId = Guid.NewGuid().ToString("N"); mediaExportPath = path; mediaExportError = null;
            mediaExportStatus = "running"; mediaExportCompleted = 0; mediaExportTotal = end - inFrame;
            RefreshTimeline(); RefreshTimelineMode(); SetStatus(Loc.T(forPreview ? "TL_RenderingPreview" : "TL_Exporting"));
            var progress = new Progress<int>(frame => { mediaExportCompleted = frame; if (!windowClosed && timelineExporting)
                SetStatus(Loc.F(forPreview ? "TL_RenderPreviewProgress" : "TL_ExportProgress", frame, end - inFrame)); });
            await Task.Run(() => MediaExporter.ExportAsync(tools, snapshot, path, progress, cancellation.Token,
                web is null ? null : (evaluated, frame, token) => EvaluateWebScenesAsync(web, evaluated, frame, token, forPreview ? 768 : 0), inFrame, end));
            mediaExportCompleted = mediaExportTotal; mediaExportStatus = "completed";
            if (!windowClosed && ReferenceEquals(document, owner) && sourceHistory == owner.CurrentHistoryId)
            {
                if (!partial) RememberRenderedTimelinePreview(owner, sourceHistory, path, forPreview);
                SetStatus(forPreview ? Loc.T("TL_RenderPreviewReady") : Loc.F("TL_Exported", path));
            }
            else if (forPreview) File.Delete(path);
        }
        catch (OperationCanceledException)
        { mediaExportStatus = "cancelled"; if (propagateErrors) throw; if (!windowClosed) SetStatus(Loc.T("MD_Cancelled")); }
        catch (Exception ex)
        { mediaExportStatus = "failed"; mediaExportError = ex.Message; if (propagateErrors) throw; if (!windowClosed) Report(Loc.T("TL_ExportFailed"), ex); }
        finally { timelineExporting = false; timelineExportCancellation = null; if (!windowClosed) { RefreshTimeline(); RefreshTimelineMode(); } }
    }

    private async Task ObserveMediaExportAsync(string path, int inFrame, int outFrame)
    {
        try { await ExportMediaAsync(path, propagateErrors: true, inFrame: inFrame, outFrame: outFrame); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { App.Log("Media export: " + ex); }
    }
}
