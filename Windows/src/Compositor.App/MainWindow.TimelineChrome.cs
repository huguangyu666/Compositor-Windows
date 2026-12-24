using Compositor.Core;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace Compositor.App;

public sealed partial class MainWindow
{
    private StackPanel timelineCreativeFields = null!;
    private Grid timelinePropertiesHost = null!;
    private Flyout timelinePropertiesFlyout = null!;
    private ToggleButton timelinePropertiesToggle = null!, timelineSnap = null!, timelineDensity = null!;
    private TextBlock timelineSequenceInfo = null!, timelineSelectionLabel = null!;
    private StackPanel timelineTransformFields = null!, timelineKeyframeFields = null!;
    private FontIcon timelinePlayIcon = null!;
    private StackPanel timelineHeading = null!;
    private Grid timelineToolbar = null!;
    private StackPanel timelineTransport = null!;
    private Button timelinePrevious = null!, timelineNext = null!, timelineClose = null!, timelineRenderPreview = null!;
    private double? timelineHeightOverride;

    private void BuildTimelineChrome()
    {
        var root = new Grid { Background = Tokens.Brush(Tokens.SurfaceWindow) };
        for (int i = 0; i < 6; i++) root.RowDefinitions.Add(new() { Height = GridLength.Auto });
        var resize = new Thumb { Height = 5, Background = Tokens.Brush(Tokens.BorderStrong), HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(resize, Loc.T("TL_Resize"));
        resize.DragDelta += (_, e) =>
        {
            timelineHeightOverride = Math.Clamp(timelineCanvas.Height - e.VerticalChange, 54, Math.Max(54, RootGrid.ActualHeight - (editingWorkspace ? 360 : 400)));
            ResizeTimeline(); RefreshTimelineScroll();
        };
        root.Children.Add(resize);

        var toolbar = new Grid { Padding = new(12, 7, 12, 7), ColumnSpacing = 12, BorderBrush = Tokens.Brush(Tokens.BorderSubtle), BorderThickness = new(0, 0, 0, 1) };
        timelineToolbar = toolbar;
        toolbar.ColumnDefinitions.Add(new() { Width = GridLength.Auto }); toolbar.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) }); toolbar.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var heading = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        timelineHeading = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        timelineHeading.Children.Add(new TextBlock { Text = Loc.T("TL_Title"), FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        heading.Children.Add(timelineHeading);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        timelineSnap = new ToggleButton { Content = new FontIcon { Glyph = "\uE718", FontSize = Tokens.IconDefault }, IsChecked = true, Width = 30, Height = 28, MinWidth = 0, Padding = new(0), BorderThickness = new(0) };
        StyleEditingTab(timelineSnap);
        AutomationProperties.SetName(timelineSnap, Loc.T("TL_Snap")); ToolTipService.SetToolTip(timelineSnap, Loc.T("TL_SnapHint"));
        actions.Children.Add(timelineSnap); actions.Children.Add(TimelineSeparator());
        InitializeMediaTimeline(actions); heading.Children.Add(actions);
        toolbar.Children.Add(heading);
        var transport = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, HorizontalAlignment = HorizontalAlignment.Center };
        timelineTransport = transport; transport.VerticalAlignment = VerticalAlignment.Center;
        timelinePrevious = TimelineIconButton("TL_Previous", "TimelinePrevious", "\uE892", () => SeekTimeline(timelineFrame - 1)); transport.Children.Add(timelinePrevious);
        timelinePlay = TimelineIconButton("TL_Play", "TimelinePlay", "\uE768", ToggleTimelinePlayback); timelinePlayIcon = (FontIcon)timelinePlay.Content;
        timelinePlay.Width = 38; timelinePlay.Background = Tokens.Brush(Tokens.SurfaceChrome); timelinePlay.Foreground = Tokens.Brush(Tokens.TextPrimary); transport.Children.Add(timelinePlay);
        timelineNext = TimelineIconButton("TL_Next", "TimelineNext", "\uE893", () => SeekTimeline(timelineFrame + 1)); transport.Children.Add(timelineNext);
        timelineTime = new TextBlock { FontFamily = new FontFamily("Cascadia Mono,Consolas"), FontSize = Tokens.TypeBody, CharacterSpacing = 40,
            Foreground = Tokens.Brush(Tokens.TextPrimary), MinWidth = 110, Margin = new(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        transport.Children.Add(timelineTime); Grid.SetColumn(transport, 1); toolbar.Children.Add(transport);

        var settings = new StackPanel { Spacing = 12, Width = 248 };
        settings.Children.Add(new TextBlock { Text = Loc.T("TL_SequenceSettings"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        timelineSequenceInfo = new TextBlock { FontSize = 12, Opacity = .55 }; settings.Children.Add(timelineSequenceInfo);
        timelineDuration = TimelineNumber("TL_Duration", "TimelineDuration", 5, 1d / 120, 9000, 90); FormatSecondsField(timelineDuration);
        timelineFps = TimelineNumber("TL_Fps", "TimelineFps", 24, 1, 120, 72);
        var format = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 }; AddTimelineField(format, "TL_Duration", timelineDuration); settings.Children.Add(format);
        var rate = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 }; AddTimelineField(rate, "TL_Fps", timelineFps); settings.Children.Add(rate);
        timelineDuration.ValueChanged += (_, _) => ApplyTimelineSettings(); timelineFps.ValueChanged += (_, _) => ApplyTimelineSettings();
        timelineLoop = new CheckBox { Content = Loc.T("TL_Loop"), IsChecked = true, MinWidth = 0 }; settings.Children.Add(timelineLoop); timelineLoop.Click += (_, _) => ApplyTimelineSettings();
        timelinePreview = new ToggleButton { Content = Loc.T("TL_Preview"), IsChecked = true, HorizontalAlignment = HorizontalAlignment.Stretch };
        timelinePreview.Click += (_, _) => { StopTimelinePlayback(); RefreshTimeline(); RefreshTimelineMode(); RenderCanvas(); }; settings.Children.Add(timelinePreview);
        timelineExport = TimelineButton("TL_Export", "TimelineExport", () => { if (timelineExporting) timelineExportCancellation?.Cancel(); else _ = ExportTimelineFramesAsync(); }); settings.Children.Add(timelineExport);

        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        right.Children.Add(TimelineIconButton("TL_ZoomOut", "TimelineZoomOut", "\uE71F", () => ZoomTimeline(.8)));
        right.Children.Add(TimelineIconButton("TL_ZoomIn", "TimelineZoomIn", "\uE710", () => ZoomTimeline(1.25)));
        right.Children.Add(TimelineIconButton("TL_Fit", "TimelineFit", "\uE9A6", FitTimeline));
        timelineDensity = new ToggleButton { Name = "TimelineDensity", Width = 30, Height = 30, MinWidth = 0,
            Padding = new(0), BorderThickness = new(0), Content = new FontIcon { Glyph = "\uE8FD", FontSize = Tokens.IconDefault } };
        StyleEditingTab(timelineDensity);
        AutomationProperties.SetName(timelineDensity, Loc.T("TL_CompactTracks"));
        ToolTipService.SetToolTip(timelineDensity, Loc.T("TL_CompactTracksHint"));
        timelineDensity.Click += (_, _) =>
        {
            CancelTimelineDrag(); timelineCompactTracks = timelineDensity.IsChecked == true;
            timelineScrolledLayer = null; ResizeTimeline(); RefreshTimelineScroll();
        };
        right.Children.Add(timelineDensity);
        timelineRenderPreview = TimelineIconButton("TL_RenderPreview", "TimelineRenderPreview", "\uE8B3", () => _ = PrepareRenderedTimelinePreviewAsync());
        right.Children.Add(timelineRenderPreview);
        right.Children.Add(TimelineSeparator());
        var options = TimelineIconButton("TL_SequenceSettings", "TimelineSettings", "\uE713", () => { }); options.Flyout = new Flyout { Content = settings }; right.Children.Add(options);
        timelinePropertiesToggle = new ToggleButton { Content = new FontIcon { Glyph = "\uE8A4", FontSize = Tokens.IconDefault }, Width = 30, Height = 30, MinWidth = 0,
            Padding = new(0), BorderThickness = new(0), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        AutomationProperties.SetName(timelinePropertiesToggle, Loc.T("TL_Properties")); ToolTipService.SetToolTip(timelinePropertiesToggle, Loc.T("TL_Properties"));
        StyleEditingTab(timelinePropertiesToggle);
        timelinePropertiesToggle.Click += (_, _) => SetTimelinePropertiesVisible(timelinePropertiesToggle.IsChecked == true);
        right.Children.Add(timelinePropertiesToggle);
        timelineClose = TimelineIconButton("TL_Close", "TimelineClose", "\uE70D", () => ShowTimeline(false)); right.Children.Add(timelineClose);
        Grid.SetColumn(right, 2); toolbar.Children.Add(right); Grid.SetRow(toolbar, 1); root.Children.Add(toolbar);

        timelineCreate = TimelineButton("TL_Create", "TimelineCreate", () => { if (CanEditTimeline && document is { } owner) TimelineChange(() => owner.SetAnimationSettings(120, 24, true)); });
        timelineCreate.Padding = new(18, 7, 18, 7); timelineCreate.FontSize = Tokens.TypeLabel;
        timelineCreate.Background = Tokens.Brush(Tokens.Accent); timelineCreate.Foreground = Tokens.Brush(Tokens.TextOnAccent);
        timelineEmptyState = new StackPanel { Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        timelineEmptyState.Children.Add(new FontIcon { Glyph = "", FontSize = Tokens.IconHero, Opacity = .4 });
        timelineEmptyState.Children.Add(new TextBlock { Text = Loc.T("TL_CreateHint"), FontSize = Tokens.TypeLabel, MaxWidth = 320,
            TextAlignment = Microsoft.UI.Xaml.TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Opacity = .7 });
        timelineEmptyState.Children.Add(timelineCreate);
        Grid.SetRow(timelineEmptyState, 3); root.Children.Add(timelineEmptyState);
        timelineEditor = new Grid(); timelineEditor.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) }); timelineEditor.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        timelineEditor.RowDefinitions.Add(new() { Height = GridLength.Auto }); timelineEditor.RowDefinitions.Add(new() { Height = GridLength.Auto });
        timelineCanvas = new CanvasControl { Height = 216, ClearColor = Tokens.SurfaceWindow, IsTabStop = true };
        AutomationProperties.SetName(timelineCanvas, Loc.T("TL_Tracks")); timelineCanvas.Draw += DrawTimeline;
        timelineCanvas.CreateResources += (_, args) =>
        {
            timelineResourcesReady = true;
            if (args.Reason == Microsoft.Graphics.Canvas.UI.CanvasCreateResourcesReason.NewDevice) ClearTimelineThumbnails();
            ScheduleTimelineThumbnails();
        };
        timelineCanvas.SizeChanged += (_, _) => { if (timelineNeedsFit) FitTimeline(); else RefreshTimelineScroll(); };
        RootGrid.SizeChanged += (_, _) => ResizeTimeline();
        timelineCanvas.PointerPressed += OnTimelinePressed; timelineCanvas.PointerMoved += OnTimelineMoved; timelineCanvas.PointerReleased += OnTimelineReleased;
        timelineCanvas.PointerCanceled += OnTimelineCancelled; timelineCanvas.PointerCaptureLost += OnTimelineCancelled;
        timelineCanvas.PointerExited += (_, _) => { ClearTimelineBeatHover(); ClearTimelineNameHover(); };
        timelineCanvas.KeyDown += OnTimelineKeyDown; timelineCanvas.RightTapped += OnTimelineContextRequested;
        timelineCanvas.DoubleTapped += OnTimelineDoubleTapped;
        timelineCanvas.PointerWheelChanged += (_, e) =>
        {
            int delta = e.GetCurrentPoint(timelineCanvas).Properties.MouseWheelDelta;
            if (KeyHeld(VirtualKey.Control)) ZoomTimeline(delta > 0 ? 1.25 : .8);
            else if (KeyHeld(VirtualKey.Shift)) timelineHorizontal.Value = Math.Clamp(timelineHorizontal.Value - delta / 120d * timelineHorizontal.ViewportSize * .12, 0, timelineHorizontal.Maximum);
            else timelineVertical.Value = Math.Clamp(timelineVertical.Value - delta / 120d * 2, 0, timelineVertical.Maximum);
            e.Handled = true;
        };
        timelineEditor.Children.Add(CreateTimelineSurface());
        timelineVertical = new ScrollBar { Orientation = Orientation.Vertical, Width = 10, Minimum = 0, SmallChange = 1 };
        timelineVertical.ValueChanged += (_, _) => { timelineCanvas.Invalidate(); ScheduleTimelineThumbnails(); }; Grid.SetColumn(timelineVertical, 1); timelineEditor.Children.Add(timelineVertical);
        timelineHorizontal = new ScrollBar { Orientation = Orientation.Horizontal, Height = 10, Minimum = 0, SmallChange = 1, Margin = new(TimelineNamesWidth, 0, 0, 0) };
        timelineHorizontal.ValueChanged += (_, _) => { RefreshTimelinePlayhead(restartAnimation: true); timelineCanvas.Invalidate(); ScheduleTimelineThumbnails(); };
        Grid.SetRow(timelineHorizontal, 1); timelineEditor.Children.Add(timelineHorizontal); Grid.SetRow(timelineEditor, 4); root.Children.Add(timelineEditor);

        var details = new StackPanel { Spacing = 8, Padding = new(12, 8, 12, 10) };
        timelineSelectionLabel = new TextBlock { FontSize = Tokens.TypeLabel, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        clipInspectorSummary = new TextBlock { FontSize = 11, Opacity = .5, TextTrimming = TextTrimming.CharacterEllipsis };
        var identity = new StackPanel { Spacing = 5 }; identity.Children.Add(timelineSelectionLabel); identity.Children.Add(clipInspectorSummary); details.Children.Add(identity);
        timelineEditSource = TimelineButton("WS_EditLayerSource", "TimelineEditSource", EditTimelineSource);
        timelineEditSource.HorizontalAlignment = HorizontalAlignment.Stretch;
        AutomationProperties.SetAutomationId(timelineEditSource, "TimelineEditSource");
        ToolTipService.SetToolTip(timelineEditSource, Loc.T("WS_EditLayerSourceHint")); details.Children.Add(timelineEditSource);
        timelineIn = TimelineNumber("TL_In", "TimelineIn", 0, 0, 9000, 74); timelineOut = TimelineNumber("TL_Out", "TimelineOut", 5, 0, 9000, 74);
        FormatSecondsField(timelineIn); FormatSecondsField(timelineOut);
        details.Children.Add(TimelineInspectorSection("TL_ClipRange", TimelineInspectorPair(Loc.T("TL_In"), timelineIn, Loc.T("TL_Out"), timelineOut)));
        timelineIn.ValueChanged += (_, _) => ApplyTimelineClip(); timelineOut.ValueChanged += (_, _) => ApplyTimelineClip();
        foreach (var property in Enum.GetValues<AnimationProperty>())
        {
            string key = "TL_" + property;
            double minVal = property is AnimationProperty.ScaleX or AnimationProperty.ScaleY ? .1 : property == AnimationProperty.Opacity ? 0 : property == AnimationProperty.Perspective ? 100 : property is AnimationProperty.RotateX or AnimationProperty.RotateY ? -85 : -1_000_000;
            double maxVal = property == AnimationProperty.Opacity ? 100 : property is AnimationProperty.ScaleX or AnimationProperty.ScaleY || property == AnimationProperty.Perspective ? 100_000 : property is AnimationProperty.RotateX or AnimationProperty.RotateY ? 85 : 1_000_000;
            double initVal = property == AnimationProperty.Perspective ? 900 : 0;
            var box = TimelineNumber(key, "Timeline" + property, initVal, minVal, maxVal, 64);
            timelineFields.Add(property, box);
            box.ValueChanged += (_, _) => { if (!syncingTimeline && double.IsFinite(box.Value)) pendingTimelineValues[property] = box.Value; };
            box.LostFocus += (_, _) => CommitTimelineFields(); box.KeyDown += (_, e) => { if (e.Key == VirtualKey.Enter) { CommitTimelineFields(); e.Handled = true; } };
        }
        timelineTransformFields = TimelineInspectorSection("MD_FrameTransform",
            TimelineInspectorPair("X", timelineFields[AnimationProperty.PositionX], "Y", timelineFields[AnimationProperty.PositionY]),
            TimelineInspectorPair(Loc.T("TL_ScaleX"), timelineFields[AnimationProperty.ScaleX], Loc.T("TL_ScaleY"), timelineFields[AnimationProperty.ScaleY]),
            TimelineInspectorPair(Loc.T("TL_Rotation"), timelineFields[AnimationProperty.Rotation], Loc.T("TL_Opacity"), timelineFields[AnimationProperty.Opacity]),
            TimelineInspectorPair(Loc.T("TL_RotateX"), timelineFields[AnimationProperty.RotateX], Loc.T("TL_RotateY"), timelineFields[AnimationProperty.RotateY]));
        timelineCreativeFields = new StackPanel { Spacing = 4, Visibility = Visibility.Collapsed };
        timelineCreativeFields.Children.Add(new TextBlock { Text = Loc.T("TL_EffectAmount"), FontSize = 11, Opacity = .55 });
        timelineCreativeFields.Children.Add(timelineFields[AnimationProperty.EffectAmount]); timelineTransformFields.Children.Add(timelineCreativeFields);
        timelineFields[AnimationProperty.EffectAmount].Minimum = 0; timelineFields[AnimationProperty.EffectAmount].Maximum = 100;
        timelineFields[AnimationProperty.EffectAmount].Width = double.NaN;
        details.Children.Add(timelineTransformFields);
        var keys = new StackPanel { Spacing = 8 };
        timelineInterpolation = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = new[] { Loc.T("TL_Linear"), Loc.T("TL_Smooth"), Loc.T("TL_Hold") }, SelectedIndex = 0 };
        AutomationProperties.SetName(timelineInterpolation, Loc.T("TL_Interpolation")); timelineInterpolation.SelectionChanged += (_, _) => ApplyTimelineInterpolation(); keys.Children.Add(timelineInterpolation);
        var add = TimelineButton("TL_AddKey", "TimelineAddKey", AddTimelineKey); timelineKeyButtons.Add(add);
        var remove = TimelineButton("TL_DeleteKey", "TimelineDeleteKey", () => { if (CanEditTimeline && document is { } owner && timelineLayer is { } id) TimelineChange(() => owner.RemoveAnimationKeys(id, timelineFrame, timelineFields.Where(pair => pair.Value.IsEnabled).Select(pair => pair.Key).ToArray())); });
        timelineKeyButtons.Add(remove); keys.Children.Add(TimelineInspectorPair("", add, "", remove));
        timelineKeyframeFields = new StackPanel(); timelineKeyframeFields.Children.Add(new Expander { Header = Loc.T("TL_Keyframes"), Content = keys, HorizontalAlignment = HorizontalAlignment.Stretch });
        details.Children.Add(mediaAudioFields); details.Children.Add(timelineKeyframeFields);
        InitializeTimelineMotionEffects(details);
        timelinePropertiesHost = new Grid { MaxHeight = 320 };
        timelinePropertiesHost.Children.Add(new ScrollViewer { Content = details, HorizontalScrollMode = ScrollMode.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        timelinePropertiesFlyout = new Flyout { Content = timelinePropertiesHost, Placement = FlyoutPlacementMode.TopEdgeAlignedRight };
        var presenter = new Style { TargetType = typeof(FlyoutPresenter) };
        presenter.Setters.Add(new Setter(FrameworkElement.MaxWidthProperty, 800d));
        presenter.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(4)));
        presenter.Setters.Add(new Setter(Control.BackgroundProperty, Tokens.Brush(Tokens.SurfacePanelAlt)));
        timelinePropertiesFlyout.FlyoutPresenterStyle = presenter;
        timelinePropertiesFlyout.Closed += (_, _) => { if (!editingWorkspace) timelinePropertiesToggle.IsChecked = false; CommitTimelineFields(); };
        TimelineHost.Child = root;
    }

    /// <summary>Range fields are seconds; two decimals read as time without hiding a frame
    /// boundary, and keep the stored value exact until the user edits the text.</summary>
    private static void FormatSecondsField(NumberBox box, int fractionDigits = 2)
    {
        box.NumberFormatter = new Windows.Globalization.NumberFormatting.DecimalFormatter
        {
            FractionDigits = fractionDigits,
            NumberRounder = new Windows.Globalization.NumberFormatting.IncrementNumberRounder
            {
                Increment = Math.Pow(10, -fractionDigits),
                RoundingAlgorithm = Windows.Globalization.NumberFormatting.RoundingAlgorithm.RoundHalfUp,
            },
        };
    }

    private static Border TimelineSeparator() => new() { Width = 1, Height = 16, Margin = new(5, 0, 5, 0), Background = Tokens.Brush(Tokens.BorderStrong), VerticalAlignment = VerticalAlignment.Center };
    private Button TimelineIconButton(string key, string name, string glyph, Action action)
    {
        var button = TimelineButton(key, name, action); button.Content = new FontIcon { Glyph = glyph, FontSize = Tokens.IconDefault };
        button.Width = button.Height = 30; button.Padding = new(0); button.BorderThickness = new(0); button.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        return button;
    }
    private void SetTimelinePropertiesVisible(bool visible)
    {
        if (editingWorkspace) { if (visible) ShowClipInspector(); else ShowHistoryPanel(false); return; }
        if (!visible) CommitTimelineFields();
        timelinePropertiesToggle.IsChecked = visible;
        if (visible)
        {
            timelinePropertiesHost.Width = 312; timelinePropertiesHost.MaxHeight = Math.Max(200, RootGrid.ActualHeight - 160);
            timelinePropertiesFlyout.ShowAt(timelinePropertiesToggle);
        }
        else timelinePropertiesFlyout.Hide();
    }
    private void RefreshTimelineChrome()
    {
        if (timelinePlayIcon is null) return;
        timelinePlayIcon.Glyph = timelinePlaying ? "\uE769" : "\uE768";
        timelineDensity.IsEnabled = Timeline is not null;
        timelineRenderPreview.Visibility = editingWorkspace ? Visibility.Visible : Visibility.Collapsed;
        timelineRenderPreview.IsEnabled = Timeline is not null && !timelineStarting;
        timelineDensity.IsChecked = TimelineTracksAreCompact;
        int fps = Timeline?.FramesPerSecond ?? 24, frames = Timeline?.DurationFrames ?? 0;
        string sequence = $"{frames / (double)fps:0.##} s  ·  {fps} fps";
        if (timelineSequenceInfo.Text != sequence) timelineSequenceInfo.Text = sequence;
        string name = LayerDisplayName(document?.Snapshot.Manifest.Layers.FirstOrDefault(layer => layer.Id == timelineLayer));
        if (timelineSelectionLabel.Text != name) timelineSelectionLabel.Text = name;
        var track = Timeline?.Tracks.FirstOrDefault(track => track.LayerId == timelineLayer);
        bool audio = SelectedTimelineAudio;
        string kind = audio ? Loc.T("TL_Audio") : track?.Media is not null ? Loc.T("TL_Video") : Loc.T("TL_ImageTrack");
        string summary = $"{kind}  ·  {((track?.OutFrame ?? frames) - (track?.InFrame ?? 0)) / (double)fps:0.##} s";
        if (clipInspectorSummary.Text != summary) clipInspectorSummary.Text = summary;
        timelineTransformFields.Visibility = timelineKeyframeFields.Visibility = audio ? Visibility.Collapsed : Visibility.Visible;
        timelineHeading.Visibility = RootGrid.ActualWidth < 850 ? Visibility.Collapsed : Visibility.Visible;
        timelinePrevious.Visibility = timelineNext.Visibility = RootGrid.ActualWidth < 850 ? Visibility.Collapsed : Visibility.Visible;
        timelineClose.Visibility = editingWorkspace ? Visibility.Collapsed : Visibility.Visible;
        foreach (var button in new[] { mediaSplit, mediaDetach, mediaRemove }) button.Visibility = editingWorkspace ? Visibility.Visible : Visibility.Collapsed;
        UpdateEditingLayout();
    }
}
