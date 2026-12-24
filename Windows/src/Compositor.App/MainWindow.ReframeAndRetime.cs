using Compositor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Compositor.App;

/// <summary>
/// The two scene-level time-and-frame commands behind <see cref="AspectRatioReframeLibrary"/> and
/// <see cref="TimelineRetimeLibrary"/>: a one-click aspect-ratio reframe (9:16 vertical, 1:1 square,
/// 16:9 widescreen or 2.39:1 cinema scope) and a retime that either converts the project frame rate
/// (24 / 30 / 60 / 120 fps) or scales the global playback speed.
/// <para>
/// Both libraries plan, validate and commit their own <see cref="EditorDocument.PrepareAutomation"/>
/// fork, so the whole command is exactly one Undo step and a refusal leaves the document untouched.
/// The dialog only chooses the arguments and reports what landed; it never rewrites a placement or a
/// frame number itself, which is what keeps the two surfaces agreeing on the result.
/// </para>
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>
    /// The frame rates the retime dialog offers. 24 is the film rate, 30 the broadcast and social
    /// default, and 60/120 the two high-frame-rate finishes; the library itself accepts 1–120, so a
    /// project already on an unlisted rate can still be converted to any of these.
    /// </summary>
    private static readonly int[] RetimeFrameRates = [24, 30, 60, 120];

    /// <summary>The narrowest global speed the retime dialog offers: half real time.</summary>
    private const double RetimeSlowestSpeed = 0.5;

    /// <summary>The fastest global speed the retime dialog offers: twice real time.</summary>
    private const double RetimeFastestSpeed = 2.0;

    // ------------------------------------------------------------------ reframe

    /// <summary>
    /// Motion Effects ▸ Reframe Aspect Ratio…: the frame the edit should land on and how the artwork
    /// meets it. Cover crops the overflow, fit keeps the whole picture and lays a blurred copy of the
    /// composite under the leftover bands; either way every layer, placed mask, guide and position key
    /// travels through one uniform canvas transform.
    /// </summary>
    private async void ShowReframeAspectDialog()
    {
        StopTimelinePlayback();
        if (document is not { } owner || ProjectEditsInFlight || windowClosed) return;

        int sourceWidth = owner.Snapshot.Manifest.Width, sourceHeight = owner.Snapshot.Manifest.Height;
        var presets = AspectRatioReframeLibrary.AllPresets;

        // The frame the project is already on is preselected when it is one of the advertised presets,
        // so the dialog opens on "keep this" rather than proposing a change nobody asked for.
        int openedOn = -1, widescreen = 0;
        for (int index = 0; index < presets.Count; index++)
        {
            var (width, height) = AspectRatioReframeLibrary.Dimensions(presets[index]);
            if (width == sourceWidth && height == sourceHeight) openedOn = index;
            if (presets[index] == ReframeAspectPreset.Widescreen16x9) widescreen = index;
        }

        var presetChoices = new RadioButtons
        {
            Name = "ReframePreset",
            Header = Loc.T("RR_FramePreset"),
            ItemsSource = presets.Select(ReframePresetLabel).ToArray(),
            SelectedIndex = openedOn >= 0 ? openedOn : widescreen,
        };
        AutomationProperties.SetAutomationId(presetChoices, presetChoices.Name);

        var fitChoices = new RadioButtons
        {
            Name = "ReframeFit",
            Header = Loc.T("RR_FitMode"),
            ItemsSource = new[] { Loc.T("RR_FitCover"), Loc.T("RR_FitBlur") },
            SelectedIndex = 0,
        };
        AutomationProperties.SetAutomationId(fitChoices, fitChoices.Name);

        // The summary restates the frame the pick adds up to, because the presets carry a size each and
        // the reader should never have to read the canvas out of the button title.
        var summary = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
        void RefreshSummary()
        {
            var (width, height) = AspectRatioReframeLibrary.Dimensions(ChosenPreset());
            summary.Text = Loc.F("RR_ReframeTarget", width, height);
        }
        ReframeAspectPreset ChosenPreset() =>
            presets[Math.Clamp(presetChoices.SelectedIndex, 0, presets.Count - 1)];

        var body = new StackPanel { Spacing = 10, MinWidth = 440 };
        body.Children.Add(Caption("RR_ReframeIntro"));
        body.Children.Add(new TextBlock
        {
            Text = Loc.F("RR_ReframeCurrent", sourceWidth, sourceHeight), FontSize = 12, Opacity = .72,
        });
        body.Children.Add(presetChoices);
        body.Children.Add(Caption("RR_PresetHint"));
        body.Children.Add(fitChoices);
        body.Children.Add(Caption("RR_FitHint"));
        body.Children.Add(summary);

        var dialog = new ContentDialog
        {
            Title = Loc.T("RR_ReframeTitle"),
            Content = new ScrollViewer
            {
                Content = body, MaxHeight = 520,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            },
            PrimaryButtonText = Loc.T("RR_ReframeApply"),
            CloseButtonText = Loc.T("T_Dlg_Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Content.XamlRoot,
        };

        // Handlers go on after the initial values: a RadioButtons reports the index it was given as a
        // change, and the summary would otherwise be rebuilt while the dialog is still opening.
        presetChoices.SelectionChanged += (_, _) => RefreshSummary();
        RefreshSummary();

        if (await ShowProjectDialogAsync(dialog) != ContentDialogResult.Primary) return;
        if (windowClosed || !ReferenceEquals(document, owner)) return;

        var preset = ChosenPreset();
        var mode = fitChoices.SelectedIndex == 1 ? ReframeFitMode.FitWithBlurBackdrop : ReframeFitMode.CoverCrop;
        try
        {
            var result = AspectRatioReframeLibrary.Reframe(owner, preset, mode);
            // The canvas changed shape, so the viewport is refitted before anything else is drawn;
            // the backdrop layer the fit mode may have added is already part of the refreshed stack.
            FitToWindow();
            RefreshAll();
            if (!result.Changed)
            {
                SetStatus(Loc.F("RR_ReframeUnchanged", result.TargetWidth, result.TargetHeight));
                return;
            }
            SetStatus(result.BackdropLayerId is null
                ? Loc.F("RR_ReframeApplied", result.SourceWidth, result.SourceHeight, result.TargetWidth,
                    result.TargetHeight, result.LayersReframed, result.MaskPlacementsReframed,
                    result.GuidesReframed, result.KeyframesReframed)
                : Loc.F("RR_ReframeAppliedBackdrop", result.SourceWidth, result.SourceHeight, result.TargetWidth,
                    result.TargetHeight, result.LayersReframed, result.MaskPlacementsReframed,
                    result.GuidesReframed, result.KeyframesReframed));
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or ProjectFormatException)
        {
            // A position-locked layer, an open text draft, a pixel budget that cannot hold the backdrop
            // and a manifest that failed validation all land here with the document untouched.
            Report(Loc.T("RR_ReframeFailed"), error);
        }
    }

    /// <summary>One advertised preset as the radio button prints it: "9:16 Vertical — 1080 × 1920".</summary>
    private static string ReframePresetLabel(ReframeAspectPreset preset)
    {
        var (width, height) = AspectRatioReframeLibrary.Dimensions(preset);
        string name = Loc.T(preset switch
        {
            ReframeAspectPreset.Vertical9x16 => "RR_PresetVertical",
            ReframeAspectPreset.Square1x1 => "RR_PresetSquare",
            ReframeAspectPreset.Cinema239 => "RR_PresetCinema",
            _ => "RR_PresetWidescreen",
        });
        return Loc.F("RR_PresetFormat", AspectRatioReframeLibrary.AspectLabel(preset), name, width, height);
    }

    // ------------------------------------------------------------------ retime

    /// <summary>
    /// Motion Effects ▸ Retime / Convert FPS…: either the project frame rate (24 / 30 / 60 / 120 fps)
    /// or the global playback speed as a 0.5×–2× multiplier. Both are the same edit at a different
    /// scale, so the dialog only decides which number the library is handed.
    /// </summary>
    private async void ShowRetimeFpsDialog()
    {
        StopTimelinePlayback();
        if (document is not { } owner || ProjectEditsInFlight || windowClosed) return;
        if (owner.Snapshot.Manifest.Timeline is not { } timeline)
        {
            SetStatus(Loc.T("RR_TimelineNone"));
            return;
        }
        int sourceFps = timeline.FramesPerSecond;
        int playheadBefore = timelineFrame;

        var operationChoices = new RadioButtons
        {
            Name = "RetimeOperation",
            Header = Loc.T("RR_Operation"),
            ItemsSource = new[] { Loc.T("RR_OperationRate"), Loc.T("RR_OperationSpeed") },
            SelectedIndex = 0,
        };
        AutomationProperties.SetAutomationId(operationChoices, operationChoices.Name);

        // An unlisted source rate (25, 50, …) still opens on the nearest advertised one, so the dialog
        // never presents a target equal to the current rate without saying so.
        var rateChoices = new RadioButtons
        {
            Name = "RetimeFrameRate",
            Header = Loc.T("RR_TargetFps"),
            ItemsSource = RetimeFrameRates.Select(rate => Loc.F("RR_FpsOption", rate)).ToArray(),
            MaxColumns = RetimeFrameRates.Length,
            SelectedIndex = NearestFrameRate(sourceFps),
        };
        AutomationProperties.SetAutomationId(rateChoices, rateChoices.Name);

        var speedSlider = new Slider
        {
            Name = "RetimeSpeed",
            Minimum = RetimeSlowestSpeed, Maximum = RetimeFastestSpeed,
            StepFrequency = .05, Value = 1, Width = 260,
        };
        AutomationProperties.SetAutomationId(speedSlider, speedSlider.Name);
        var speedReadout = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        var speedHint = Caption("RR_SpeedHint");
        var speedRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        speedRow.Children.Add(speedSlider);
        speedRow.Children.Add(speedReadout);
        var speedSection = new StackPanel { Spacing = 6 };
        speedSection.Children.Add(speedRow);
        speedSection.Children.Add(speedHint);
        // The two explanations belong to their own control, so they are hidden with it rather than
        // leaving the dialog explaining a rate the reader is no longer converting.
        var rateSection = new StackPanel { Spacing = 6 };
        rateSection.Children.Add(rateChoices);
        rateSection.Children.Add(Caption("RR_RateHint"));

        void RefreshSpeedReadout() => speedReadout.Text = Loc.F("RR_SpeedValue", Math.Round(speedSlider.Value, 2));
        void RefreshSections()
        {
            bool speed = operationChoices.SelectedIndex == 1;
            rateSection.Visibility = speed ? Visibility.Collapsed : Visibility.Visible;
            speedSection.Visibility = speed ? Visibility.Visible : Visibility.Collapsed;
        }
        speedSlider.ValueChanged += (_, _) => RefreshSpeedReadout();
        operationChoices.SelectionChanged += (_, _) => RefreshSections();

        var body = new StackPanel { Spacing = 10, MinWidth = 440 };
        body.Children.Add(Caption("RR_RetimeIntro"));
        body.Children.Add(new TextBlock
        {
            Text = Loc.F("RR_TimelineCurrent", sourceFps, timeline.DurationFrames,
                timeline.DurationFrames / (double)Math.Max(1, sourceFps), timeline.Tracks.Count),
            FontSize = 12, Opacity = .72, TextWrapping = TextWrapping.Wrap,
        });
        body.Children.Add(operationChoices);
        body.Children.Add(rateSection);
        body.Children.Add(speedSection);
        body.Children.Add(Caption("RR_RetimeHintUndo"));

        var dialog = new ContentDialog
        {
            Title = Loc.T("RR_RetimeTitle"),
            Content = new ScrollViewer
            {
                Content = body, MaxHeight = 520,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            },
            PrimaryButtonText = Loc.T("RR_RetimeApply"),
            CloseButtonText = Loc.T("T_Dlg_Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Content.XamlRoot,
        };
        RefreshSpeedReadout();
        RefreshSections();

        if (await ShowProjectDialogAsync(dialog) != ContentDialogResult.Primary) return;
        if (windowClosed || !ReferenceEquals(document, owner)) return;

        bool asSpeed = operationChoices.SelectedIndex == 1;
        int targetFps = RetimeFrameRates[Math.Clamp(rateChoices.SelectedIndex, 0, RetimeFrameRates.Length - 1)];
        double speedMultiplier = Math.Round(speedSlider.Value, 3);

        // Both calls return null — rather than throwing — when the new grid, the rescaled duration or a
        // clip speed the media model cannot hold makes the request unrepresentable, and publish nothing.
        var result = asSpeed
            ? TimelineRetimeLibrary.ScaleTimelineSpeedDetailed(owner, speedMultiplier)
            : TimelineRetimeLibrary.ConvertFrameRateDetailed(owner, targetFps);
        if (result is null)
        {
            SetStatus(Loc.T("RR_RetimeFailed"));
            return;
        }

        if (!result.Changed)
        {
            SetStatus(Loc.T("RR_RetimeUnchanged"));
            return;
        }

        // The playhead is window state the document knows nothing about, so it is carried onto the new
        // grid by hand: the same instant stays on screen instead of jumping to a different one.
        double frameScale = result.TargetDurationFrames / (double)Math.Max(1, result.SourceDurationFrames);
        ShowTimeline(true);
        SeekTimeline((int)Math.Round(playheadBefore * frameScale));
        RefreshAll();

        SetStatus(asSpeed
            ? Loc.F("RR_RetimeSpeedApplied", speedMultiplier, result.TargetFramesPerSecond,
                result.SourceDurationFrames, result.TargetDurationFrames, result.TargetSeconds)
            : Loc.F("RR_RetimeApplied", result.SourceFramesPerSecond, result.TargetFramesPerSecond,
                result.SourceDurationFrames, result.TargetDurationFrames, result.TargetSeconds,
                result.TrackCount, result.KeyframeCount));
    }

    /// <summary>The advertised frame rate closest to <paramref name="sourceFps"/>, as an index into
    /// <see cref="RetimeFrameRates"/>; the first rate wins an exact tie.</summary>
    private static int NearestFrameRate(int sourceFps)
    {
        int nearest = 0;
        for (int index = 1; index < RetimeFrameRates.Length; index++)
        {
            if (Math.Abs(RetimeFrameRates[index] - sourceFps) < Math.Abs(RetimeFrameRates[nearest] - sourceFps))
                nearest = index;
        }
        return nearest;
    }

    /// <summary>A wrapped, dimmed explanatory paragraph: the same treatment every dialog in the
    /// library gives its hint lines.</summary>
    private static TextBlock Caption(string key) => new()
    {
        Text = Loc.T(key), FontSize = 11, Opacity = .65, TextWrapping = TextWrapping.Wrap,
    };
}
