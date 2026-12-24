using Compositor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace Compositor.App;

public sealed partial class MainWindow
{
    private ToggleButton clipInspectorTab = null!;
    private Grid clipInspectorDock = null!;
    private ScrollViewer clipInspectorScroll = null!;
    private TextBlock clipInspectorEmpty = null!;
    private TextBlock editingPreviewLabel = null!, editingPreviewInfo = null!, clipInspectorSummary = null!;
    private readonly Dictionary<CanvasTool, ToggleButton> editingCanvasTools = [];
    private bool clipInspectorVisible, historyBeforeEditing;
    private double layersWidthBeforeEditing = 252;
    private const double ProjectBarZoomBreakpoint = 980;
    private CanvasTool imageWorkspaceTool = CanvasTool.Move;
    private ToggleButton sourceContentToggle = null!;
    private StackPanel editingPreviewTools = null!;

    private sealed record WorkspaceView(bool Editing, bool TimelineVisible, bool Preview, int Frame, Guid? Layer, double PixelsPerFrame, double Scroll,
        CanvasTool ImageTool, CanvasTool Tool, bool Inspector, bool History, TimelineSourceReturn? SourceReturn, bool LibraryVisible);
    private WorkspaceView CaptureWorkspaceView() => new(editingWorkspace, timelineVisible, timelinePreview?.IsChecked == true, timelineFrame, timelineLayer,
        timelinePixelsPerFrame, timelineHorizontal?.Value ?? 0, imageWorkspaceTool, tool, clipInspectorVisible, historyVisible, sourceEditingReturn, imageLibraryVisible);
    private void RestoreWorkspaceView(WorkspaceView view)
    {
        bool changed = editingWorkspace != view.Editing; editingWorkspace = view.Editing; imageWorkspaceTool = view.ImageTool;
        imageWorkspaceButton.IsChecked = !editingWorkspace; editWorkspaceButton.IsChecked = EditingWorkspaceToggle.IsChecked = editingWorkspace;
        timelineVisible = view.TimelineVisible; TimelineToggle.IsChecked = timelineVisible; TimelineHost.Visibility = timelineVisible ? Visibility.Visible : Visibility.Collapsed;
        timelinePreview.IsChecked = view.Preview; timelineFrame = Math.Clamp(view.Frame, 0, (Timeline?.DurationFrames ?? 1) - 1);
        timelineLayer = view.Layer; timelinePixelsPerFrame = view.PixelsPerFrame; timelineNeedsFit = false;
        sourceEditingReturn = view.SourceReturn;
        imageLibraryVisible = view.LibraryVisible;
        SetEditingLayout(editingWorkspace, changed); RefreshTimeline(); RefreshTimelineMode();
        if (view.Editing && view.Inspector) ShowClipInspector(); else ShowHistoryPanel(view.History);
        ToolCombo.SelectedIndex = (int)view.Tool;
        timelineHorizontal.Value = Math.Clamp(view.Scroll, timelineHorizontal.Minimum, timelineHorizontal.Maximum);
    }

    private void InitializeEditingLayout()
    {
        var preview = new Grid { Height = 40, Padding = new(12, 0, 10, 0), ColumnSpacing = 12 };
        preview.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        preview.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        preview.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        editingPreviewTools = tools;
        editingPreviewLabel = new TextBlock { Text = Loc.T("MD_Player"), FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Margin = new(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        tools.Children.Add(editingPreviewLabel);
        foreach (var tool in new[] { CanvasTool.Move, CanvasTool.Text, CanvasTool.Hand })
        {
            var button = new ToggleButton { Width = 28, Height = 28, MinWidth = 0, Padding = new(0), Content = WorkspaceToolIcon(tool), Tag = tool };
            StyleEditingTab(button); AutomationProperties.SetName(button, ToolLabel(tool));
            ToolTipService.SetToolTip(button, $"{ToolLabel(tool)} ({ToolShortcut(tool)})");
            button.Click += OnToolRailClick; editingCanvasTools.Add(tool, button); tools.Children.Add(button);
        }
        preview.Children.Add(tools);
        editingPreviewInfo = new TextBlock { FontSize = 11, Opacity = .5, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(editingPreviewInfo, 1); preview.Children.Add(editingPreviewInfo);
        var zoom = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        returnToTimeline = TimelineButton("WS_ReturnMotion", "ReturnToTimeline", ReturnFromTimelineSource);
        returnToTimeline.FontSize = 11; returnToTimeline.Height = 28; returnToTimeline.Visibility = Visibility.Collapsed;
        AutomationProperties.SetAutomationId(returnToTimeline, "ReturnToTimeline");
        ToolTipService.SetToolTip(returnToTimeline, Loc.T("WS_ReturnMotionHint"));
        zoom.Children.Add(returnToTimeline);
        sourceContentToggle = new ToggleButton { Content = Loc.T("WS_SourceContent"), Padding = new(8, 3, 8, 3), FontSize = 11, Height = 28 };
        AutomationProperties.SetAutomationId(sourceContentToggle, "SourceContentToggle"); AutomationProperties.SetName(sourceContentToggle, Loc.T("WS_SourceContent"));
        ToolTipService.SetToolTip(sourceContentToggle, Loc.T("WS_SourceContentHint")); StyleEditingTab(sourceContentToggle);
        sourceContentToggle.Click += (_, _) =>
        {
            if (editingWorkspace) { EditTimelineSource(); UpdateEditingLayout(); return; }
            if (ProjectEditsInFlight) { sourceContentToggle.IsChecked = !TimelinePreviewActive; SetStatus(Loc.T("TL_FinishEdit")); return; }
            StopTimelinePlayback(); CommitTimelineFields(); timelinePreview.IsChecked = sourceContentToggle.IsChecked != true;
            timelineAppliedMode = null; RefreshTimeline(); RefreshTimelineMode(); UpdateEditingLayout(); RenderCanvas();
        };
        zoom.Children.Add(sourceContentToggle);
        var fit = TimelineIconButton("MD_FitPreview", "EditingPreviewFit", "\uE9A6", () => OnFitToWindow(this, new RoutedEventArgs()));
        var actual = TimelineButton("MD_ActualSize", "EditingPreviewActualSize", () => OnZoom100(this, new RoutedEventArgs()));
        actual.Content = "100%"; actual.FontSize = 11; actual.Height = 28; actual.Padding = new(8, 0, 8, 0); actual.BorderThickness = new(0);
        actual.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        zoom.Children.Add(fit); zoom.Children.Add(actual); Grid.SetColumn(zoom, 2); preview.Children.Add(zoom);
        PreviewToolbarHost.Child = preview;
        PreviewToolbarHost.SizeChanged += (_, _) =>
        {
            editingPreviewLabel.Visibility = PreviewToolbarHost.ActualWidth < 420 ? Visibility.Collapsed : Visibility.Visible;
            editingPreviewInfo.Visibility = PreviewToolbarHost.ActualWidth < 560 ? Visibility.Collapsed : Visibility.Visible;
        };

        clipInspectorTab = new ToggleButton { Content = Loc.T("MD_Inspector"), MinWidth = 0, Padding = new(8, 4, 8, 4), Visibility = Visibility.Collapsed };
        AutomationProperties.SetName(clipInspectorTab, Loc.T("TL_Properties")); AutomationProperties.SetAutomationId(clipInspectorTab, "ClipInspectorTab");
        clipInspectorTab.Click += (_, _) => ShowClipInspector();
        var tabs = LayersHeader.Children.OfType<StackPanel>().First(); tabs.Children.Insert(0, clipInspectorTab);
        foreach (var tab in new[] { clipInspectorTab, layersTab, historyTab, imageWorkspaceButton, editWorkspaceButton }) StyleEditingTab(tab);
        clipInspectorDock = new Grid { Visibility = Visibility.Collapsed };
        clipInspectorScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 0, 2, 0),
        };
        clipInspectorDock.Children.Add(clipInspectorScroll);
        clipInspectorEmpty = new TextBlock { Text = Loc.T("MD_NoClipHint"), FontSize = Tokens.TypeBody, Opacity = .45, TextWrapping = TextWrapping.Wrap,
            TextAlignment = Microsoft.UI.Xaml.TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Margin = new(24), Visibility = Visibility.Collapsed };
        clipInspectorDock.Children.Add(clipInspectorEmpty);
        Grid.SetRow(clipInspectorDock, 1); Grid.SetRowSpan(clipInspectorDock, 4); LayersPane.Children.Add(clipInspectorDock);
        mediaExport.Height = 30; mediaExport.Padding = new(16, 0, 16, 0);
        mediaExport.Background = Tokens.Brush(Tokens.Accent); mediaExport.Foreground = Tokens.Brush(Tokens.TextOnAccent); mediaExport.BorderThickness = new(0);
        ProjectExportHost.Child = mediaExport;
        RootGrid.SizeChanged += (_, _) =>
        {
            if (editingWorkspace) UpdateEditingLayout(); else UpdateProjectBarLayout();
            RefreshTimelineChrome();
        };
    }

    private static void StyleEditingTab(ToggleButton button)
    {
        button.BorderThickness = new(0); button.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        button.MinHeight = 26; button.CornerRadius = new(Tokens.RadiusSmall);
        foreach (string state in new[] { "Checked", "CheckedPointerOver", "CheckedPressed" })
        {
            button.Resources[$"ToggleButtonBackground{state}"] = Tokens.Brush(Tokens.SurfaceActive);
            button.Resources[$"ToggleButtonForeground{state}"] = Tokens.Brush(Tokens.Accent);
            button.Resources[$"ToggleButtonBorderBrush{state}"] = Tokens.Brush(Tokens.BorderStrong);
        }
    }

    private void UpdateProjectBarLayout()
    {
        if (ProjectZoomActions is null) return;
        bool narrow = RootGrid.ActualWidth is > 0 and < ProjectBarZoomBreakpoint;
        ProjectZoomActions.Visibility = editingWorkspace || narrow ? Visibility.Collapsed : Visibility.Visible;
    }

    private void SetEditingLayout(bool editing, bool changed)
    {
        if (clipInspectorTab is null) return;
        CommitTimelineFields(); timelinePropertiesFlyout.Hide();
        if (editing)
        {
            if (changed) { historyBeforeEditing = historyVisible; layersWidthBeforeEditing = LayersColumn.Width.Value; SetLayersPanelWidth(Math.Clamp(RootGrid.ActualWidth * .20, 248, 300)); }
            timelinePropertiesFlyout.Content = null;
            clipInspectorScroll.Content = timelinePropertiesHost;
            timelinePropertiesHost.Width = double.NaN; timelinePropertiesHost.MaxHeight = double.PositiveInfinity;
            clipInspectorTab.Visibility = Visibility.Visible;
            if (changed) ShowClipInspector();
        }
        else
        {
            clipInspectorScroll.Content = null; timelinePropertiesFlyout.Content = timelinePropertiesHost;
            clipInspectorTab.Visibility = clipInspectorDock.Visibility = Visibility.Collapsed; clipInspectorVisible = false;
            if (changed) { SetLayersPanelWidth(layersWidthBeforeEditing); ShowHistoryPanel(historyBeforeEditing); }
        }
        UpdateEditingLayout(); RefreshTimelineChrome();
    }

    private void UpdateEditingLayout()
    {
        bool editing = editingWorkspace;
        MoveMotionEffectsInspector();
        ToolRailHost.Visibility = editing ? Visibility.Collapsed : Visibility.Visible;
        ToolsColumn.Width = new(editing ? 0 : singleColumnTools ? 56 : 88);
        ToolHeader.Visibility = editing ? Visibility.Collapsed : Visibility.Visible;
        LayerMenu.Visibility = layersTab.Visibility = historyTab.Visibility = historyMenuItem.Visibility = editing ? Visibility.Collapsed : Visibility.Visible;
        UpdateProjectBarLayout();
        ProjectExportHost.Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
        PreviewToolbarHost.Visibility = editing || Timeline is not null || sourceEditingReturn is not null ? Visibility.Visible : Visibility.Collapsed;
        if (editingPreviewTools is not null) editingPreviewTools.Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
        bool returning = !editing && sourceEditingReturn?.DocumentId == document?.Snapshot.Manifest.DocumentId && sourceEditingReturn is not null;
        if (returnToTimeline is not null) returnToTimeline.Visibility = returning ? Visibility.Visible : Visibility.Collapsed;
        if (sourceContentToggle is not null)
        {
            sourceContentToggle.Visibility = Timeline is null || returning || editing && SelectedMediaLayer ? Visibility.Collapsed : Visibility.Visible;
            sourceContentToggle.IsChecked = !editing && !TimelinePreviewActive;
            sourceContentToggle.IsEnabled = !editing || CanEditTimelineSource;
        }
        if (timelineEditSource is not null) { timelineEditSource.Visibility = editing && !SelectedMediaLayer ? Visibility.Visible : Visibility.Collapsed; timelineEditSource.IsEnabled = CanEditTimelineSource; }
        LayersHeader.Height = editing ? 40 : double.NaN;
        LayersHeader.Padding = editing ? new(12, 3, 12, 3) : new(12, 10, 12, 10);
        bool libraryVisible = editing || imageLibraryVisible;
        double libraryRoom = Math.Max(editing ? 190 : 180, RootGrid.ActualWidth - ToolsColumn.Width.Value - LayersColumn.Width.Value - 365);
        double libraryWidth = editing ? editingLibraryPanelWidth ?? Math.Clamp(RootGrid.ActualWidth * .29, 290, 440)
            : imageLibraryPanelWidth ?? Math.Clamp(RootGrid.ActualWidth * .19, 220, 288);
        MediaColumn.Width = new(libraryVisible ? Math.Min(libraryWidth, libraryRoom) : 0);
        MediaBinHost.Visibility = libraryVisible ? Visibility.Visible : Visibility.Collapsed;
        UpdateLibraryBrowserLayout(editing);
        MediaBinHost.Margin = editing ? new(6, 6, 4, 4) : new(0); MediaBinHost.CornerRadius = new(editing ? Tokens.RadiusCard : 0);
        LayersPane.Margin = editing ? new(0, 6, 6, 4) : new(0);
        PreviewToolbarHost.Margin = editing ? new(4, 6, 4, 0) : new(0); PreviewToolbarHost.CornerRadius = editing ? new(Tokens.RadiusCard, Tokens.RadiusCard, 0, 0) : new(0);
        PreviewViewportHost.Margin = editing ? new(4, 0, 4, 0) : new(0);
        PreviewTransportHost.Margin = editing ? new(4, 0, 4, 4) : new(0);
        TimelineHost.Margin = editing ? new(6, 4, 6, 6) : new(0); TimelineHost.CornerRadius = new(editing ? Tokens.RadiusCard : 0);
        if (editing && PreviewTransportHost.Child is null)
        { timelineToolbar.Children.Remove(timelineTransport); PreviewTransportHost.Child = timelineTransport; }
        else if (!editing && PreviewTransportHost.Child is not null)
        { PreviewTransportHost.Child = null; timelineToolbar.Children.Add(timelineTransport); }
        PreviewTransportHost.Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
        timelinePropertiesHost.Visibility = editing && Timeline is null ? Visibility.Collapsed : Visibility.Visible;
        clipInspectorEmpty.Visibility = editing && Timeline is null ? Visibility.Visible : Visibility.Collapsed;
        if (compositionLibraryToggle is not null) { compositionLibraryToggle.Visibility = editing ? Visibility.Collapsed : Visibility.Visible; compositionLibraryToggle.IsChecked = imageLibraryVisible; }
        foreach (var (kind, button) in editingCanvasTools)
        { button.IsChecked = kind == tool; button.Visibility = editing && kind == CanvasTool.Text ? Visibility.Collapsed : Visibility.Visible; }
        if (editingPreviewInfo is not null && document is { } owner)
        {
            string text = $"{owner.Snapshot.Manifest.Width} × {owner.Snapshot.Manifest.Height}" + (Timeline is null ? "" :
                TimelinePreviewActive ? Loc.F("WS_CurrentFrame", timelineFrame, Timeline.FramesPerSecond) : "  ·  " + Loc.T("WS_SourceContent"));
            if (returning) text = Loc.F("WS_SourceLayer", owner.Snapshot.Manifest.Layers.FirstOrDefault(layer => layer.Id == sourceEditingReturn!.Layer)?.Name ?? Loc.T("TL_NoClip"));
            if (editingPreviewInfo.Text != text) editingPreviewInfo.Text = text;
        }
    }

    private void ShowClipInspector()
    {
        if (!editingWorkspace) return;
        CommitTimelineFields();
        if (historyVisible) { historyVisible = false; ResetHistoryPanel(); }
        clipInspectorVisible = true; syncingHistoryTabs = true;
        try { clipInspectorTab.IsChecked = true; layersTab.IsChecked = historyTab.IsChecked = false; }
        finally { syncingHistoryTabs = false; }
        foreach (var element in new FrameworkElement[] { LayerAppearance, LayerList, LayerDropFeedback, LayerCommands, LayerPropertiesScroll, LayerCountLabel, historyHost })
            element.Visibility = Visibility.Collapsed;
        clipInspectorDock.Visibility = Visibility.Visible; timelinePropertiesToggle.IsChecked = true;
        ApplyLayersOptions();
        RefreshTimeline();
    }

    private void HideClipInspector()
    {
        if (!clipInspectorVisible) return;
        CommitTimelineFields(); clipInspectorVisible = false; clipInspectorDock.Visibility = Visibility.Collapsed;
        clipInspectorTab.IsChecked = false; timelinePropertiesToggle.IsChecked = false;
    }

    private static StackPanel TimelineInspectorSection(string title, params UIElement[] content)
    {
        var panel = new StackPanel { Spacing = 10, Margin = new(0, 2, 0, 8) };
        panel.Children.Add(new TextBlock { Text = Loc.T(title), FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Opacity = .8 });
        foreach (var child in content) panel.Children.Add(child);
        return panel;
    }

    private static Grid TimelineInspectorPair(string leftLabel, FrameworkElement left, string rightLabel, FrameworkElement right)
    {
        var row = new Grid { ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) }); row.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        void Add(string label, FrameworkElement field, int column)
        {
            var cell = new StackPanel { Spacing = 4 };
            cell.Children.Add(new TextBlock { Text = label, FontSize = 11, Opacity = .55 });
            field.Width = double.NaN; field.MinWidth = 0; field.HorizontalAlignment = HorizontalAlignment.Stretch;
            cell.Children.Add(field); Grid.SetColumn(cell, column); row.Children.Add(cell);
        }
        Add(leftLabel, left, 0); Add(rightLabel, right, 1); return row;
    }
}
