using Compositor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Compositor.App;

public sealed partial class MainWindow
{
    private readonly CompositionLibrary compositionLibrary = new(Environment.GetEnvironmentVariable("COMPOSITOR_LIBRARY_DIRECTORY")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Compositor", "Library"));
    private sealed record DesignBinItem(CompositionLibraryItem Asset, Surface Poster, WriteableBitmap Thumbnail)
    { public override string ToString() => Asset.Name; }
    private readonly List<DesignBinItem> compositionLibraryItems = [];
    private ToggleButton compositionLibraryToggle = null!, projectMaterialsTab = null!, myDesignsTab = null!;
    private Button publishComposition = null!, newLibrarySequence = null!;
    private TextBox librarySearch = null!;
    private bool imageLibraryVisible, showCompositionLibrary, libraryLoading, libraryRefreshPending, libraryPublishing, compositionInserting;
    private int libraryRevision, compositionContentRevision;
    private double? imageLibraryPanelWidth, editingLibraryPanelWidth;
    private ColumnDefinition libraryNavigationColumn = null!;
    private Border libraryNavigation = null!;
    private StackPanel libraryCategories = null!, libraryControls = null!;
    private bool CanPublishComposition => document is { } owner && !ProjectEditsInFlight && !libraryPublishing
        && CanPublishNativeComposition(SourceEditingSnapshot(owner.Snapshot), owner);

    private static bool CanPublishNativeComposition(ProjectSnapshot snapshot, EditorDocument owner)
    {
        if (!CompositionLibrary.Supports(snapshot)) return false;
        if (owner.Snapshot.Manifest.Timeline is not { } timeline) return true;
        var ids = snapshot.Manifest.Layers.Select(layer => layer.Id).ToHashSet();
        return !timeline.Tracks.Any(track => ids.Contains(track.LayerId) && (track.Media is not null || track.Mesh is not null
            || Enum.GetValues<AnimationProperty>().Any(property => track.Keys(property).Count > 0)));
    }

    private void InitializeCompositionLibrary(Grid bin, FrameworkElement listHost, FrameworkElement footer)
    {
        compositionLibraryToggle = new ToggleButton { Name = "CompositionLibraryToggle", Content = Loc.T("LB_Library"), Padding = new(10, 4, 10, 4), Margin = new(8, 0, 0, 0) };
        AutomationProperties.SetAutomationId(compositionLibraryToggle, compositionLibraryToggle.Name);
        AutomationProperties.SetName(compositionLibraryToggle, Loc.T("LB_Library")); StyleEditingTab(compositionLibraryToggle);
        compositionLibraryToggle.Click += (_, _) => { imageLibraryVisible = compositionLibraryToggle.IsChecked == true; UpdateEditingLayout(); };
        ((StackPanel)WorkspaceModeHost.Child).Children.Add(compositionLibraryToggle);
        // The bin's rows are owned by MainWindow.Media; this only places the controls it adds
        // into row 1 so the list and footer keep their slots.
        libraryNavigationColumn = new() { Width = new(0) }; bin.ColumnDefinitions.Add(libraryNavigationColumn); bin.ColumnDefinitions.Add(new());
        Grid.SetColumnSpan((FrameworkElement)bin.Children[0], 2);
        Grid.SetColumn(listHost, 1); Grid.SetColumn(footer, 1);
        var controls = new StackPanel { Spacing = 5, Margin = new(8, 5, 8, 3) };
        libraryControls = controls;
        libraryCategories = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new(0, 0, 0, 2) };
        projectMaterialsTab = new ToggleButton { Content = Loc.T("LB_Project"), IsChecked = true, Padding = new(10, 4, 10, 4), MinHeight = 26, FontSize = Tokens.TypeLabel, HorizontalAlignment = HorizontalAlignment.Left };
        myDesignsTab = new ToggleButton { Content = Loc.T("LB_Designs"), Name = "LibraryDesignsTab", Padding = new(10, 4, 10, 4), MinHeight = 26, FontSize = Tokens.TypeLabel, HorizontalAlignment = HorizontalAlignment.Left };
        AutomationProperties.SetAutomationId(myDesignsTab, myDesignsTab.Name);
        foreach (var button in new[] { projectMaterialsTab, myDesignsTab }) StyleEditingTab(button);
        projectMaterialsTab.Click += (_, _) => ShowCompositionLibrary(false); myDesignsTab.Click += (_, _) => ShowCompositionLibrary(true);
        libraryCategories.Children.Add(projectMaterialsTab); libraryCategories.Children.Add(myDesignsTab);
        libraryNavigation = new Border { Child = libraryCategories, BorderThickness = new(0) }; controls.Children.Add(libraryNavigation);
        var search = new Grid { ColumnSpacing = 4 };
        search.ColumnDefinitions.Add(new()); search.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        librarySearch = new TextBox { PlaceholderText = Loc.T("LB_Search"), FontSize = 12, MinWidth = 0, MinHeight = 30, Padding = new(8, 4, 8, 4) };
        AutomationProperties.SetName(librarySearch, Loc.T("LB_Search"));
        librarySearch.TextChanged += (_, _) => { mediaBinStamp = ""; RefreshMediaWorkspace(); }; search.Children.Add(librarySearch);
        var refresh = TimelineIconButton("LB_Refresh", "RefreshCompositionLibrary", "\uE72C", () => _ = RefreshCompositionLibraryAsync());
        Grid.SetColumn(refresh, 1); search.Children.Add(refresh); controls.Children.Add(search);
        publishComposition = TimelineButton("LB_Publish", "PublishComposition", () => _ = PublishCompositionAsync());
        AutomationProperties.SetAutomationId(publishComposition, publishComposition.Name);
        publishComposition.FontSize = 11; publishComposition.HorizontalAlignment = HorizontalAlignment.Stretch; controls.Children.Add(publishComposition);
        ToolTipService.SetToolTip(publishComposition, Loc.T("LB_PublishHint"));
        newLibrarySequence = TimelineIconButton("LB_NewSequence", "NewLibrarySequence", "\uE710", NewLibrarySequence);
        AutomationProperties.SetAutomationId(newLibrarySequence, newLibrarySequence.Name);
        var header = (Grid)bin.Children[0]; header.ColumnDefinitions.Insert(1, new() { Width = GridLength.Auto });
        Grid.SetColumn(mediaImport, 2); Grid.SetColumn(newLibrarySequence, 1); header.Children.Add(newLibrarySequence);
        Grid.SetRow(controls, 1); Grid.SetColumn(controls, 1); bin.Children.Add(controls);
        var resize = new Thumb { Width = 5, HorizontalAlignment = HorizontalAlignment.Right, Background = Tokens.Brush(Tokens.BorderStrong) };
        AutomationProperties.SetName(resize, Loc.T("LB_Resize")); ToolTipService.SetToolTip(resize, Loc.T("LB_Resize"));
        resize.DragDelta += (_, e) =>
        {
            double width = Math.Clamp(MediaColumn.ActualWidth + e.HorizontalChange, editingWorkspace ? 190 : 180, editingWorkspace ? 560 : 360);
            if (editingWorkspace) editingLibraryPanelWidth = width; else imageLibraryPanelWidth = width;
            UpdateEditingLayout();
        };
        Grid.SetColumn(resize, 1); Grid.SetRowSpan(resize, 4); bin.Children.Add(resize);
        mediaList.RightTapped += (_, args) =>
        {
            if (mediaList.SelectedItem is not DesignBinItem item) return;
            var menu = new MenuFlyout(); var edit = new MenuFlyoutItem { Text = Loc.T("LB_EditOriginal") };
            edit.Click += async (_, _) => await OpenProjectAsync(compositionLibrary.ProjectPath(item.Asset)); menu.Items.Add(edit);
            menu.ShowAt(mediaList, args.GetPosition(mediaList)); args.Handled = true;
        };
        InitializeMotionEffectsLibrary(bin, listHost, footer);
        _ = RefreshCompositionLibraryAsync();
    }

    private void ShowCompositionLibrary(bool visible)
    {
        showMotionLibrary = false; if (motionLibraryTab is not null) motionLibraryTab.IsChecked = false;
        showCompositionLibrary = visible; myDesignsTab.IsChecked = visible; projectMaterialsTab.IsChecked = !visible;
        mediaBinStamp = ""; RefreshMediaWorkspace();
    }

    private async Task RefreshCompositionLibraryAsync()
    {
        if (windowClosed) return;
        if (libraryLoading) { libraryRefreshPending = true; return; } libraryLoading = true;
        try
        {
            var loaded = await Task.Run(async () =>
            {
                var rows = new List<(CompositionLibraryItem Item, Surface Poster)>();
                foreach (var entry in (await compositionLibrary.ListAsync(mediaLifetime.Token)).Take(64))
                {
                    var item = entry;
                    Surface poster = new(1, 1);
                    try
                    {
                        string path = compositionLibrary.PosterPath(item);
                        string manifest = Path.Combine(compositionLibrary.ProjectPath(item), ProjectStore.ManifestFileName);
                        if (File.GetLastWriteTimeUtc(manifest) > File.GetLastWriteTimeUtc(path))
                        {
                            var snapshot = await compositionLibrary.LoadAsync(item, mediaLifetime.Token);
                            if (CompositionLibrary.Supports(snapshot))
                            { poster = CompositionPreview.Render(snapshot); item = await compositionLibrary.RefreshPreviewAsync(item, snapshot, poster, mediaLifetime.Token); }
                        }
                        else if (new FileInfo(path).Length <= 2_097_152)
                            poster = await WicImaging.DecodeSurfaceAsync(await File.ReadAllBytesAsync(path, mediaLifetime.Token), 512, 512 * 512, mediaLifetime.Token);
                    }
                    catch (Exception ex) when (ex is IOException or ArgumentException) { App.Log("Library preview: " + ex.Message); }
                    rows.Add((item, poster));
                }
                return rows;
            });
            if (windowClosed) return;
            compositionLibraryItems.Clear();
            foreach (var row in loaded) compositionLibraryItems.Add(new(row.Item, row.Poster, MediaBitmap(row.Poster)));
            libraryRevision++; mediaBinStamp = ""; RefreshMediaWorkspace();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!windowClosed) Report(Loc.T("LB_Library"), ex); }
        finally { libraryLoading = false; if (libraryRefreshPending && !windowClosed) { libraryRefreshPending = false; _ = RefreshCompositionLibraryAsync(); } }
    }

    private async Task PublishCompositionAsync()
    {
        if (!CanPublishComposition || document is not { } owner) { SetStatus(Loc.T("LB_StaticOnly")); return; }
        var capture = owner.CaptureSave(); var snapshot = SourceEditingSnapshot(capture.Snapshot);
        string name = Path.GetFileNameWithoutExtension(workspace.Current.Title); libraryPublishing = true; RefreshMediaControls();
        try
        {
            var item = await Task.Run(async () => await compositionLibrary.PublishAsync(snapshot, CompositionPreview.Render(snapshot), name, mediaLifetime.Token));
            await RefreshCompositionLibraryAsync();
            if (!windowClosed) { ShowCompositionLibrary(true); SetStatus(Loc.F("LB_Published", item.Name)); }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!windowClosed) Report(Loc.T("LB_Publish"), ex); }
        finally { libraryPublishing = false; if (!windowClosed) RefreshMediaControls(); }
    }

    private async Task<Guid?> InsertLibraryDesignAsync(DesignBinItem item, int frame, bool? asClip = null, int? durationFrames = null)
    {
        if (compositionInserting || ProjectEditsInFlight || document is not { } owner) return null;
        bool clip = asClip ?? editingWorkspace; int duration = durationFrames ?? 5 * (Timeline?.FramesPerSecond ?? 24);
        Guid? parent = clip ? null : SourceEditingGroup;
        compositionInserting = true; RefreshTimeline();
        try
        {
            var prepared = await Task.Run(async () =>
            {
                var source = new EditorDocument(await compositionLibrary.LoadAsync(item.Asset, mediaLifetime.Token));
                var edit = owner.PrepareCompositionInsert(source, item.Asset.Name, clip ? frame : 0, duration, out var group, clip, parent);
                return (Edit: edit, Group: group);
            });
            if (windowClosed || !ReferenceEquals(document, owner)) return null;
            if (prepared.Edit?.Commit() != true || prepared.Group is not { } id) { SetStatus(Loc.T("LB_InsertRefused")); return null; }
            compositionInserting = false;
            collapsedGroups.Add(id); SelectEditorLayer(owner, id);
            if (clip) { timelineNeedsFit = true; ShowTimeline(true); SeekTimeline(Math.Clamp(frame, 0, Timeline!.DurationFrames - 1)); }
            SetStatus(Loc.F("LB_Inserted", item.Asset.Name));
            return id;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!windowClosed) Report(Loc.T("LB_Library"), ex); }
        finally { compositionInserting = false; if (!windowClosed) { RefreshLayerPanel(); RefreshTimeline(); RenderCanvas(); } }
        return null;
    }

    private void NewLibrarySequence()
    {
        if (!CanSwitchProjectTabs || document is null) return;
        var selected = mediaList.SelectedItem as DesignBinItem;
        int width = selected?.Asset.Width ?? document.Snapshot.Manifest.Width, height = selected?.Asset.Height ?? document.Snapshot.Manifest.Height;
        CreateLibrarySequence(width, height);
    }

    private void CreateLibrarySequence(int width, int height)
    {
        if (!CanSwitchProjectTabs || document is null) return;
        var sequence = EditorDocument.Create(width, height);
        var leaving = workspace.Current; var tab = workspace.AddTab(reuseEmpty: false); tab.DefaultName = Loc.F("LB_SequenceName", workspace.Tabs.Count);
        parkOutgoing(leaving); OpenDocument(sequence); ShowEditingWorkspace(true); ShowCompositionLibrary(true);
    }

    private Grid DesignLibraryCard(DesignBinItem item)
    {
        var card = LibraryPreviewCard(new Image { Source = item.Thumbnail, Stretch = Stretch.Uniform }, item.Asset.Name,
            $"{item.Asset.Width} × {item.Asset.Height}  ·  {Loc.F("LB_Layers", item.Asset.LayerCount)}");
        ToolTipService.SetToolTip(card, Loc.T("LB_ItemHint")); return card;
    }

    private void InsertSelectedLibraryAt(int frame)
    {
        if (mediaList.SelectedItem is DesignBinItem design) _ = InsertLibraryDesignAsync(design, frame);
        else if (mediaList.SelectedItem is MediaBinItem media) AddMediaAt(media, frame);
    }
}
