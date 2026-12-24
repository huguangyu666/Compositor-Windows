using Compositor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Globalization;
using Windows.Storage.Pickers;

namespace Compositor.App;

/// <summary>
/// Everything one MP4 export needs: rate, shutter blur, encoder quality and the optional
/// soundtrack. MainWindow remembers the last answer for the session, the way it remembers
/// lastJpegQuality, while the soundtrack starts from the timeline's own audio on every run.
/// </summary>
internal sealed record VideoExportSettings
{
    public int Fps { get; init; } = 60;

    public double ShutterAngleDeg { get; init; } = 140;

    public int MotionBlurSamples { get; init; } = 3;

    public int Crf { get; init; } = 17;

    public string? AudioPath { get; init; }
}

/// <summary>
/// The MP4 export settings sheet. The Mac's movie command asks for a frame rate and a shutter
/// angle; this panel adds the encoder's quality preset and lets a WAV, MP3, or AAC file stand in
/// for the timeline's own soundtrack. The frame count comes from
/// <see cref="VideoExportService.CountOutputFrames"/>, so it is the number the encoder writes
/// rather than "one output frame per source frame".
/// </summary>
internal sealed class VideoExportDialog : ContentDialog
{
    private static readonly int[] FrameRates = [24, 30, 60];
    private static readonly int[] BlurSamples = [1, 3, 5];
    private static readonly int[] QualityCrf = [15, 17, 20];

    private readonly int canvasWidth, canvasHeight, timelineFps, durationFrames;
    private readonly Action<object> initializeWithWindow;
    private readonly ComboBox fpsBox;
    private readonly Slider shutterSlider;
    private readonly TextBlock shutterReadout;
    private readonly RadioButtons sampleChoices;
    private readonly RadioButtons qualityChoices;
    private readonly TextBlock audioName;
    private readonly Button clearAudio;
    private readonly TextBlock audioNote;
    private readonly TextBlock summary;
    private string? audioPath;
    private bool pickingAudio;

    public VideoExportDialog(int canvasWidth, int canvasHeight, ProjectTimeline timeline,
        VideoExportSettings initial, Action<object> initializeWithWindow)
    {
        this.canvasWidth = canvasWidth;
        this.canvasHeight = canvasHeight;
        timelineFps = timeline.FramesPerSecond;
        durationFrames = timeline.DurationFrames;
        this.initializeWithWindow = initializeWithWindow;
        // A soundtrack file can go away between runs; the mux pass copies from disk, so a path
        // that no longer resolves starts the sheet silent instead of failing the export later.
        audioPath = initial.AudioPath is { Length: > 0 } remembered && File.Exists(remembered) ? remembered : null;

        Title = Loc.T("Dlg_ExportMp4");
        PrimaryButtonText = Loc.T("Dlg_Export");
        CloseButtonText = Loc.T("T_Dlg_Cancel");
        DefaultButton = ContentDialogButton.Primary;

        summary = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = .8 };

        fpsBox = new ComboBox
        {
            Name = "Mp4Fps",
            Header = Loc.T("VN_Fps"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = FrameRates.Select(rate => $"{rate} fps").ToArray(),
            SelectedIndex = IndexOf(FrameRates, initial.Fps, FrameRates.Length - 1),
        };
        fpsBox.SelectionChanged += (_, _) => RefreshSummary();

        shutterReadout = new TextBlock { FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
        shutterSlider = new Slider
        {
            Name = "Mp4Shutter",
            Minimum = 0,
            Maximum = 360,
            StepFrequency = 5,
            TickFrequency = 30,
            TickPlacement = Microsoft.UI.Xaml.Controls.Primitives.TickPlacement.Outside,
            Value = double.IsFinite(initial.ShutterAngleDeg) ? Math.Clamp(initial.ShutterAngleDeg, 0, 360) : 140,
        };
        shutterSlider.ValueChanged += (_, args) => UpdateShutterReadout(args.NewValue);
        UpdateShutterReadout(shutterSlider.Value);

        sampleChoices = new RadioButtons
        {
            Name = "Mp4Samples",
            Header = Loc.T("VN_Samples"),
            ItemsSource = BlurSamples.Select(count => count.ToString(CultureInfo.InvariantCulture)).ToArray(),
            MaxColumns = BlurSamples.Length,
            SelectedIndex = IndexOf(BlurSamples, initial.MotionBlurSamples, 1),
        };
        qualityChoices = new RadioButtons
        {
            Name = "Mp4Quality",
            Header = Loc.T("VN_Quality"),
            ItemsSource = new[] { Loc.T("VN_QualityUltra"), Loc.T("VN_QualityHigh"), Loc.T("VN_QualityBalanced") },
            SelectedIndex = IndexOf(QualityCrf, initial.Crf, 1),
        };

        audioName = new TextBlock
        {
            Name = "Mp4AudioName",
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var chooseAudio = new Button { Name = "Mp4ChooseAudio", Content = Loc.T("VN_ChooseAudio") };
        clearAudio = new Button { Name = "Mp4ClearAudio", Content = Loc.T("VN_ClearAudio") };
        var audioButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        audioButtons.Children.Add(chooseAudio);
        audioButtons.Children.Add(clearAudio);
        var audioRow = new Grid { ColumnSpacing = 12 };
        audioRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        audioRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(audioButtons, 1);
        audioRow.Children.Add(audioName);
        audioRow.Children.Add(audioButtons);
        audioNote = new TextBlock { FontSize = 12, Opacity = .72, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        chooseAudio.Click += async (_, _) => await PickAudioAsync();
        clearAudio.Click += (_, _) => { audioPath = null; audioNote.Visibility = Visibility.Collapsed; RefreshAudio(); };
        RefreshAudio();

        var body = new StackPanel { Width = 440, Spacing = 12 };
        body.Children.Add(summary);
        body.Children.Add(fpsBox);
        body.Children.Add(LabelRow(Loc.T("VN_Shutter"), shutterReadout));
        body.Children.Add(shutterSlider);
        body.Children.Add(Caption(Loc.T("VN_ShutterHint")));
        body.Children.Add(sampleChoices);
        body.Children.Add(qualityChoices);
        body.Children.Add(Caption(Loc.T("VN_QualityHint")));
        body.Children.Add(new TextBlock { Text = Loc.T("VN_Soundtrack") });
        body.Children.Add(audioRow);
        body.Children.Add(audioNote);
        body.Children.Add(Caption(Loc.T("VN_AudioHint")));
        // The reference render needed ffmpeg on PATH; say so before a long render starts instead
        // of letting the encoder fail once the progress sheet is already up. Probing the PATH
        // must never keep the sheet from opening, so a failed probe just skips the notice.
        try
        {
            if (VideoExportService.FindFfmpeg() is null)
            {
                body.Children.Add(new InfoBar
                {
                    Name = "Mp4FfmpegNotice",
                    IsOpen = true,
                    IsClosable = false,
                    Severity = InfoBarSeverity.Warning,
                    Title = Loc.T("VN_FfmpegTitle"),
                    Message = Loc.T("VN_FfmpegMissing"),
                });
            }
        }
        catch (Exception ex) { App.Log($"ffmpeg probe failed: {ex.Message}"); }
        body.Children.Add(Caption(Loc.T("VN_Hint")));
        Content = new ScrollViewer { MaxHeight = 560, Content = body };
        RefreshSummary();
    }

    /// <summary>The answers the primary button stands for, read back after the sheet closes.</summary>
    public VideoExportSettings Settings => new()
    {
        Fps = Pick(FrameRates, fpsBox.SelectedIndex, 60),
        ShutterAngleDeg = double.IsFinite(shutterSlider.Value) ? Math.Clamp(shutterSlider.Value, 0, 360) : 140,
        MotionBlurSamples = Pick(BlurSamples, sampleChoices.SelectedIndex, 3),
        Crf = Pick(QualityCrf, qualityChoices.SelectedIndex, 17),
        AudioPath = audioPath,
    };

    private static TextBlock Caption(string text) => new() { Text = text, FontSize = 12, Opacity = .72, TextWrapping = TextWrapping.Wrap };

    /// <summary>A field label with its live value on the right, matching the control headers above.</summary>
    private static Grid LabelRow(string label, TextBlock value)
    {
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        value.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(value, 1);
        row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(value);
        return row;
    }

    private static int IndexOf(int[] values, int value, int fallback)
    {
        int index = Array.IndexOf(values, value);
        return index >= 0 ? index : fallback;
    }

    private static int Pick(int[] values, int index, int fallback) => index >= 0 && index < values.Length ? values[index] : fallback;

    private void UpdateShutterReadout(double degrees) =>
        shutterReadout.Text = Loc.F("VN_ShutterReadout", double.IsFinite(degrees) ? degrees : 0);

    private void RefreshSummary()
    {
        int fps = Pick(FrameRates, fpsBox.SelectedIndex, 60);
        int frames;
        try { frames = VideoExportService.CountOutputFrames(durationFrames, timelineFps, fps); }
        catch (ArgumentOutOfRangeException) { summary.Text = ""; return; }
        summary.Text = Loc.F("VN_Summary", canvasWidth, canvasHeight, durationFrames / (double)timelineFps, timelineFps, frames, fps);
    }

    private void RefreshAudio()
    {
        if (audioPath is { Length: > 0 } path)
        {
            // The name is trimmed to the control's width; the tooltip carries the full path.
            audioName.Text = Path.GetFileName(path);
            audioName.Opacity = 1;
            ToolTipService.SetToolTip(audioName, path);
        }
        else
        {
            audioName.Text = Loc.T("VN_AudioNone");
            audioName.Opacity = .6;
            audioName.ClearValue(ToolTipService.ToolTipProperty);
        }
        clearAudio.IsEnabled = audioPath is not null;
    }

    private async Task PickAudioAsync()
    {
        if (pickingAudio) return;
        pickingAudio = true;
        try
        {
            var picker = new FileOpenPicker
            {
                SettingsIdentifier = "videoExportAudio",
                SuggestedStartLocation = PickerLocationId.MusicLibrary,
            };
            foreach (string extension in new[] { ".wav", ".mp3", ".aac" }) picker.FileTypeFilter.Add(extension);
            initializeWithWindow(picker);
            var file = await picker.PickSingleFileAsync();
            if (file is null) return;
            // A cloud placeholder reports a path without local bytes; the mux pass copies from disk.
            if (string.IsNullOrEmpty(file.Path) || !File.Exists(file.Path))
            {
                audioNote.Text = Loc.T("VN_AudioMissing");
                audioNote.Visibility = Visibility.Visible;
                return;
            }
            audioPath = file.Path;
            audioNote.Visibility = Visibility.Collapsed;
            RefreshAudio();
        }
        catch (Exception)
        {
            audioNote.Text = Loc.T("VN_AudioFailed");
            audioNote.Visibility = Visibility.Visible;
        }
        finally { pickingAudio = false; }
    }
}

/// <summary>
/// The progress sheet an export runs behind: bar, frame counter, throughput, and a cancel button
/// that asks the encoder to stop instead of closing the sheet. MainWindow hides it once the export
/// task returns, so a finished, failed, or canceled run all leave the window the same way.
/// </summary>
internal sealed class VideoExportProgressDialog : ContentDialog
{
    private readonly ProgressBar bar;
    private readonly TextBlock stageText;
    private readonly TextBlock frameText;
    private readonly TextBlock throughputText;
    private readonly TextBlock elapsedText;
    private readonly Action cancelExport;
    private bool cancelling;

    public VideoExportProgressDialog(string fileName, int fps, Action cancelExport)
    {
        this.cancelExport = cancelExport;
        Title = Loc.T("VN_ProgressTitle");
        CloseButtonText = Loc.T("T_Dlg_Cancel");

        bar = new ProgressBar { Minimum = 0, Maximum = 1, Value = 0 };
        frameText = new TextBlock
        {
            Text = Loc.T("VN_ProgressStarting"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        throughputText = new TextBlock
        {
            Text = Loc.F("VN_ProgressThroughput", 0d),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var counts = new Grid { ColumnSpacing = 8 };
        counts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        counts.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(throughputText, 1);
        counts.Children.Add(frameText);
        counts.Children.Add(throughputText);

        stageText = new TextBlock { Text = Loc.T("VN_StageEncoding") };
        elapsedText = new TextBlock { Text = Loc.F("VN_ProgressElapsed", FormatElapsed(TimeSpan.Zero)), FontSize = 12, Opacity = .72 };

        var body = new StackPanel { Width = 440, Spacing = 12 };
        body.Children.Add(new TextBlock
        {
            Text = Loc.F("VN_ProgressTarget", fileName, fps),
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            Opacity = .72,
        });
        body.Children.Add(bar);
        body.Children.Add(counts);
        body.Children.Add(stageText);
        body.Children.Add(elapsedText);
        Content = body;
        CloseButtonClick += OnCloseButtonClick;
    }

    /// <summary>Mirrors one report from the encoder onto the sheet while it is on screen.</summary>
    public void Report(VideoExportProgress report)
    {
        if (cancelling) return;
        bar.Value = report.Fraction;
        frameText.Text = Loc.F("VN_ProgressFrames", report.FramesRendered, report.TotalFrames);
        throughputText.Text = Loc.F("VN_ProgressThroughput", report.FramesPerSecond);
        elapsedText.Text = Loc.F("VN_ProgressElapsed", FormatElapsed(report.Elapsed));
        stageText.Text = report.Stage switch
        {
            VideoExportService.StageMuxing => Loc.T("VN_StageMuxing"),
            VideoExportService.StageCompleted => Loc.T("VN_StageCompleted"),
            _ => Loc.T("VN_StageEncoding"),
        };
    }

    /// <summary>
    /// A close-button click (or Escape) asks the export to stop; only the export task's completion
    /// closes this sheet, so the count never disappears while frames are still being written.
    /// </summary>
    private void OnCloseButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        args.Cancel = true;
        if (cancelling) return;
        cancelling = true;
        CloseButtonText = Loc.T("VN_Cancelling");
        stageText.Text = Loc.T("VN_CancellingStage");
        cancelExport();
    }

    private static string FormatElapsed(TimeSpan elapsed) => elapsed.TotalHours >= 1
        ? elapsed.ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture)
        : elapsed.ToString(@"mm\:ss", CultureInfo.InvariantCulture);
}
