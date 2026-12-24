using Compositor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using System.Globalization;
using Windows.Storage.Pickers;

namespace Compositor.App;

/// <summary>
/// The cinema tools suite behind three cards in the motion-effects library: the four frame-and-finder looks
/// of <see cref="VignetteAndFilmFrameLibrary"/>, the four time moves of <see cref="AudioPitchAndSpeedLibrary"/>
/// and the three echo stacks of <see cref="MotionEchoTrailLibrary"/>.
/// <para>
/// Each handler agrees with its library about who writes. The frame dialog only picks a look, a window and the
/// look's own dials; the library solves the design against the canvas and publishes its layers, their clips and
/// their keys as one Undo step. The audio dialog only picks a WAV and a time move; the library reads the cue,
/// resamples, reverses, tiles or trims it and writes a new file beside the source, so the open project is never
/// touched at all. The echo dialog only picks a layer and a stack; the library duplicates that layer, delays,
/// dims, grows or separates the copies, and leaves the source exactly as it found it.
/// </para>
/// <para>
/// All three dialogs follow the app's contract: they stop playback, refuse early with their own status line
/// when the project or the layer stack cannot carry the operation, build plain controls with automation ids,
/// and report a typed failure through <see cref="MainWindow.Report"/> rather than letting an exception reach
/// the dispatcher.
/// </para>
/// </summary>
public sealed partial class MainWindow
{
    // ------------------------------------------------------------------ frame and finder looks

    /// <summary>The look the last frame panel was confirmed with.</summary>
    private static FilmFrameStyle lastFilmFrameStyle = FilmFrameStyle.CinemaLetterbox;

    /// <summary>The scope ratio the last frame panel was confirmed with, 1 through 4.</summary>
    private static double lastTargetAspect = VignetteAndFilmFrameLibrary.DefaultTargetAspect;

    /// <summary>Whether the last frame panel opened its bands at the head of the window.</summary>
    private static bool lastAnimateOpen = true;

    /// <summary>Frames the last band opening was set to take.</summary>
    private static int lastOpenFrames = VignetteAndFilmFrameLibrary.DefaultOpenFrames;

    /// <summary>Perforations per side the last film strip was confirmed with.</summary>
    private static int lastSprocketCount = VignetteAndFilmFrameLibrary.DefaultSprocketCount;

    /// <summary>The paper border the last instant print was confirmed with, as a share of the shorter side.</summary>
    private static double lastBorderFraction = VignetteAndFilmFrameLibrary.DefaultBorderFraction;

    /// <summary>Whether the last finder was confirmed with its red REC dot drawn.</summary>
    private static bool lastShowRecDot = true;

    /// <summary>
    /// Motion Effects ▸ Cinema Frame &amp; Finder…: <see cref="VignetteAndFilmFrameLibrary"/>'s four looks. The
    /// dialog picks the look, the half-open frame window it is clipped to and that look's own dials — the scope
    /// ratio and its opening, the perforation count, the caption and paper border, or the finder's label and REC
    /// dot. The library solves every design against the canvas, so the same call reads the same on a proxy, a
    /// video frame and a delivery master, and nothing here measures or paints a pixel itself.
    /// </summary>
    private async void ShowFilmFrameDialogAsync()
    {
        StopTimelinePlayback();
        if (document is not { } owner) { SetStatus(Loc.T("CT_FrameNeedProject")); return; }
        if (ProjectEditsInFlight || projectDialogDepth > 0 || windowClosed) return;

        int canvasWidth = owner.Snapshot.Manifest.Width, canvasHeight = owner.Snapshot.Manifest.Height;
        int framesPerSecond = CinemaToolsFrameRate(owner);
        var (openingStart, openingEnd) = CinemaToolsFrameWindow(framesPerSecond);

        int openingStyle = CinemaToolsFrameStyleIndex(lastFilmFrameStyle);
        var styleChoices = new RadioButtons
        {
            Name = "CinemaToolsFrameStyle", Header = Loc.T("CT_FrameStyleHeader"),
            ItemsSource = VignetteAndFilmFrameLibrary.AllStyles
                .Select(style => Loc.T(CinemaToolsFrameStyleKey(style))).ToArray(),
            SelectedIndex = openingStyle,
        };
        AutomationProperties.SetAutomationId(styleChoices, styleChoices.Name);
        var styleHint = CinemaToolsNote(
            CinemaToolsFrameHintKey(VignetteAndFilmFrameLibrary.AllStyles[openingStyle]));
        var measureText = new TextBlock { FontSize = 11, Opacity = .72, TextWrapping = TextWrapping.Wrap };

        var startBox = new NumberBox
        {
            Name = "CinemaToolsFrameStart", Header = Loc.T("CT_FrameStart"), Value = openingStart, Minimum = 0,
            Maximum = ProjectTimeline.MaxFrames, SmallChange = 1,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
            HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 180,
        };
        AutomationProperties.SetAutomationId(startBox, startBox.Name);
        var endBox = new NumberBox
        {
            Name = "CinemaToolsFrameEnd", Header = Loc.T("CT_FrameEnd"), Value = openingEnd, Minimum = 0,
            Maximum = ProjectTimeline.MaxFrames, SmallChange = 1,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
            HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 180,
        };
        AutomationProperties.SetAutomationId(endBox, endBox.Name);
        var windowText = new TextBlock { FontSize = 11, Opacity = .7, TextWrapping = TextWrapping.Wrap };

        var aspectSlider = new Slider
        {
            Name = "CinemaToolsFrameAspect", Minimum = VignetteAndFilmFrameLibrary.MinTargetAspect * 100,
            Maximum = VignetteAndFilmFrameLibrary.MaxTargetAspect * 100, StepFrequency = 1, Width = 240,
            Value = Math.Clamp(lastTargetAspect * 100, VignetteAndFilmFrameLibrary.MinTargetAspect * 100,
                VignetteAndFilmFrameLibrary.MaxTargetAspect * 100),
        };
        AutomationProperties.SetAutomationId(aspectSlider, aspectSlider.Name);
        AutomationProperties.SetName(aspectSlider, Loc.T("CT_FrameAspect"));
        var aspectReadout = new TextBlock
        {
            Text = Loc.F("CT_FrameAspectReadout", CinemaToolsNumber(CinemaToolsAspect(aspectSlider))),
            FontSize = 11, MinWidth = 56, VerticalAlignment = VerticalAlignment.Center,
        };
        aspectSlider.ValueChanged += (_, _) =>
        {
            aspectReadout.Text = Loc.F("CT_FrameAspectReadout", CinemaToolsNumber(CinemaToolsAspect(aspectSlider)));
        };
        var aspectRow = CinemaToolsFieldRow("CT_FrameAspect", aspectSlider, aspectReadout);

        var animateBox = new CheckBox
        {
            Name = "CinemaToolsFrameAnimate", Content = Loc.T("CT_FrameAnimate"), IsChecked = lastAnimateOpen,
        };
        AutomationProperties.SetAutomationId(animateBox, animateBox.Name);
        AutomationProperties.SetName(animateBox, Loc.T("CT_FrameAnimate"));
        var animateRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        animateRow.Children.Add(animateBox);

        var openBox = new NumberBox
        {
            Name = "CinemaToolsFrameOpen", Header = Loc.T("CT_FrameOpenFrames"), Value = lastOpenFrames,
            Minimum = VignetteAndFilmFrameLibrary.MinOpenFrames,
            Maximum = VignetteAndFilmFrameLibrary.MaxOpenFrames, SmallChange = 1,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
            HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 180,
        };
        AutomationProperties.SetAutomationId(openBox, openBox.Name);

        var sprocketBox = new NumberBox
        {
            Name = "CinemaToolsFrameSprockets", Header = Loc.T("CT_FrameSprockets"), Value = lastSprocketCount,
            Minimum = VignetteAndFilmFrameLibrary.MinSprocketCount,
            Maximum = VignetteAndFilmFrameLibrary.MaxSprocketCount, SmallChange = 1,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
            HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 180,
        };
        AutomationProperties.SetAutomationId(sprocketBox, sprocketBox.Name);

        var captionBox = new TextBox
        {
            Name = "CinemaToolsFrameCaption", Header = Loc.T("CT_FrameCaption"),
            PlaceholderText = Loc.T("CT_FrameCaptionPlaceholder"), TextWrapping = TextWrapping.Wrap,
            MaxLength = VignetteAndFilmFrameLibrary.MaxCaptionLength,
        };
        AutomationProperties.SetAutomationId(captionBox, captionBox.Name);

        var borderSlider = new Slider
        {
            Name = "CinemaToolsFrameBorder", Minimum = VignetteAndFilmFrameLibrary.MinBorderFraction * 100,
            Maximum = VignetteAndFilmFrameLibrary.MaxBorderFraction * 100, StepFrequency = 1, Width = 240,
            Value = Math.Clamp(lastBorderFraction * 100, VignetteAndFilmFrameLibrary.MinBorderFraction * 100,
                VignetteAndFilmFrameLibrary.MaxBorderFraction * 100),
        };
        AutomationProperties.SetAutomationId(borderSlider, borderSlider.Name);
        AutomationProperties.SetName(borderSlider, Loc.T("CT_FrameBorder"));
        var borderReadout = new TextBlock
        {
            Text = Loc.F("CT_FrameBorderReadout", CinemaToolsNumber(borderSlider.Value)), FontSize = 11,
            MinWidth = 48, VerticalAlignment = VerticalAlignment.Center,
        };
        borderSlider.ValueChanged += (_, _) =>
            borderReadout.Text = Loc.F("CT_FrameBorderReadout", CinemaToolsNumber(borderSlider.Value));
        var borderRow = CinemaToolsFieldRow("CT_FrameBorder", borderSlider, borderReadout);

        var labelBox = new TextBox
        {
            Name = "CinemaToolsFrameLabel", Header = Loc.T("CT_FrameLabel"),
            PlaceholderText = Loc.T("CT_FrameLabelPlaceholder"), Text = Loc.T("CT_FrameLabelDefault"),
            MaxLength = VignetteAndFilmFrameLibrary.MaxLabelLength,
        };
        AutomationProperties.SetAutomationId(labelBox, labelBox.Name);

        var recDotBox = new CheckBox
        {
            Name = "CinemaToolsFrameRecDot", Content = Loc.T("CT_FrameRecDot"), IsChecked = lastShowRecDot,
        };
        AutomationProperties.SetAutomationId(recDotBox, recDotBox.Name);
        AutomationProperties.SetName(recDotBox, Loc.T("CT_FrameRecDot"));
        var recDotRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        recDotRow.Children.Add(recDotBox);

        // Each look keeps its own settings block, so the panel only shows the dials the chosen look really
        // reads instead of leaving the other three looks' numbers mixed into one column.
        var aspectBlock = CinemaToolsBlock(aspectRow, CinemaToolsNote("CT_FrameAspectHint"));
        var animateBlock = CinemaToolsBlock(animateRow, CinemaToolsNote("CT_FrameAnimateHint"));
        var openBlock = CinemaToolsBlock(openBox, CinemaToolsNote("CT_FrameOpenFramesHint"));
        var sprocketBlock = CinemaToolsBlock(sprocketBox, CinemaToolsNote("CT_FrameSprocketsHint"));
        var captionBlock = CinemaToolsBlock(captionBox, CinemaToolsNote("CT_FrameCaptionHint"));
        var borderBlock = CinemaToolsBlock(borderRow, CinemaToolsNote("CT_FrameBorderHint"));
        var labelBlock = CinemaToolsBlock(labelBox, CinemaToolsNote("CT_FrameLabelHint"));
        var recDotBlock = CinemaToolsBlock(recDotRow, CinemaToolsNote("CT_FrameRecDotHint"));

        var body = new StackPanel { Spacing = 10, MinWidth = 500 };
        body.Children.Add(CinemaToolsNote("CT_FrameIntro"));
        body.Children.Add(new TextBlock
        {
            Text = Loc.F("CT_FrameCanvas", canvasWidth, canvasHeight, CinemaToolsNumber(CinemaToolsCanvasAspect(owner))),
            FontSize = 12, Opacity = .8, TextWrapping = TextWrapping.Wrap,
        });
        body.Children.Add(CinemaToolsCaption("CT_FrameStyleSection"));
        body.Children.Add(styleChoices);
        body.Children.Add(styleHint);
        body.Children.Add(measureText);
        body.Children.Add(CinemaToolsCaption("CT_FrameWindowSection"));
        body.Children.Add(startBox);
        body.Children.Add(endBox);
        body.Children.Add(windowText);
        body.Children.Add(CinemaToolsNote("CT_FrameWindowHint"));
        body.Children.Add(CinemaToolsCaption("CT_FrameParamsSection"));
        body.Children.Add(aspectBlock);
        body.Children.Add(animateBlock);
        body.Children.Add(openBlock);
        body.Children.Add(sprocketBlock);
        body.Children.Add(captionBlock);
        body.Children.Add(borderBlock);
        body.Children.Add(labelBlock);
        body.Children.Add(recDotBlock);
        body.Children.Add(CinemaToolsNote("CT_FrameHintUndo"));

        var dialog = new ContentDialog
        {
            Title = Loc.T("CT_FrameTitle"),
            Content = new ScrollViewer
            {
                Content = body, MaxHeight = 720,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            },
            PrimaryButtonText = Loc.T("CT_FrameApply"),
            CloseButtonText = Loc.T("T_Dlg_Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Content.XamlRoot,
        };

        FilmFrameStyle ChosenStyle() => VignetteAndFilmFrameLibrary.AllStyles[Math.Clamp(
            styleChoices.SelectedIndex, 0, VignetteAndFilmFrameLibrary.AllStyles.Count - 1)];

        // The window the look is clipped to and the length it spans, so a reader sees the clip the library
        // will validate before the panel is confirmed.
        void RenderWindow()
        {
            int start = CinemaToolsFrameStart(startBox, openingStart);
            int end = CinemaToolsFrameEnd(endBox, openingEnd);
            windowText.Text = end >= start + VignetteAndFilmFrameLibrary.MinimumClipFrames
                ? Loc.F("CT_FrameWindowReadout", end - start,
                    CinemaToolsSeconds((end - start) / (double)framesPerSecond), framesPerSecond)
                : Loc.T("CT_FrameNeedWindow");
        }

        // The design's own measurements, read from the library's public geometry rather than restated here: a
        // wide canvas needs no band, and a canvas too small for the look says so before it is applied.
        void RenderMeasure()
        {
            switch (ChosenStyle())
            {
                case FilmFrameStyle.CinemaLetterbox:
                {
                    int band = VignetteAndFilmFrameLibrary.LetterboxBarHeight(canvasWidth, canvasHeight,
                        CinemaToolsAspect(aspectSlider));
                    measureText.Text = band > 0
                        ? Loc.F("CT_FrameBarReadout", band, canvasHeight - band * 2)
                        : Loc.T("CT_FrameBarNone");
                    break;
                }
                case FilmFrameStyle.FilmStrip35mm:
                {
                    var geometry = VignetteAndFilmFrameLibrary.FilmStripGeometry(canvasWidth, canvasHeight,
                        CinemaToolsSprockets(sprocketBox));
                    measureText.Text = geometry.IsUsable
                        ? Loc.F("CT_FrameFilmReadout", geometry.BorderWidth, geometry.WindowWidth,
                            geometry.WindowHeight)
                        : Loc.T("CT_FrameTooSmall");
                    break;
                }
                case FilmFrameStyle.PolaroidPhoto:
                {
                    var geometry = VignetteAndFilmFrameLibrary.PolaroidGeometry(canvasWidth, canvasHeight,
                        CinemaToolsBorderFraction(borderSlider));
                    measureText.Text = geometry.IsUsable
                        ? Loc.F("CT_FramePolaroidReadout", geometry.BorderWidth, geometry.BottomBorder)
                        : Loc.T("CT_FrameTooSmall");
                    break;
                }
                default:
                {
                    var geometry = VignetteAndFilmFrameLibrary.ViewfinderGeometry(canvasWidth, canvasHeight,
                        recDotBox.IsChecked == true);
                    measureText.Text = geometry.IsUsable
                        ? Loc.F("CT_FrameFinderReadout", geometry.Margin, geometry.ArmLength)
                        : Loc.T("CT_FrameTooSmall");
                    break;
                }
            }
        }

        void ShowStyle(FilmFrameStyle style)
        {
            bool cinema = style == FilmFrameStyle.CinemaLetterbox;
            bool film = style == FilmFrameStyle.FilmStrip35mm;
            bool print = style == FilmFrameStyle.PolaroidPhoto;
            bool finder = style == FilmFrameStyle.CameraViewfinderHud;
            aspectBlock.Visibility = cinema ? Visibility.Visible : Visibility.Collapsed;
            animateBlock.Visibility = cinema ? Visibility.Visible : Visibility.Collapsed;
            openBlock.Visibility = cinema ? Visibility.Visible : Visibility.Collapsed;
            sprocketBlock.Visibility = film ? Visibility.Visible : Visibility.Collapsed;
            captionBlock.Visibility = print ? Visibility.Visible : Visibility.Collapsed;
            borderBlock.Visibility = print ? Visibility.Visible : Visibility.Collapsed;
            labelBlock.Visibility = finder ? Visibility.Visible : Visibility.Collapsed;
            recDotBlock.Visibility = finder ? Visibility.Visible : Visibility.Collapsed;
            styleHint.Text = Loc.T(CinemaToolsFrameHintKey(style));
            RenderMeasure();
        }

        startBox.ValueChanged += (_, _) => RenderWindow();
        endBox.ValueChanged += (_, _) => RenderWindow();
        aspectSlider.ValueChanged += (_, _) => RenderMeasure();
        borderSlider.ValueChanged += (_, _) => RenderMeasure();
        sprocketBox.ValueChanged += (_, _) => RenderMeasure();
        recDotBox.Checked += (_, _) => RenderMeasure();
        recDotBox.Unchecked += (_, _) => RenderMeasure();

        // The picker already holds the remembered look, and a change handler would not fire for it: showing it
        // once keeps the panel, its dials and its measurement off the panel's own opening defaults.
        RenderWindow();
        ShowStyle(ChosenStyle());
        styleChoices.SelectionChanged += (_, _) =>
        {
            if (styleChoices.SelectedIndex >= 0) ShowStyle(ChosenStyle());
        };

        if (await ShowProjectDialogAsync(dialog) != ContentDialogResult.Primary) return;
        if (windowClosed || !ReferenceEquals(document, owner)) return;

        var style = ChosenStyle();
        int startFrame = CinemaToolsFrameStart(startBox, openingStart);
        int endFrame = CinemaToolsFrameEnd(endBox, openingEnd);
        if (endFrame < startFrame + VignetteAndFilmFrameLibrary.MinimumClipFrames)
        { SetStatus(Loc.T("CT_FrameNeedWindow")); return; }

        double aspect = CinemaToolsAspect(aspectSlider);
        int openFrames = CinemaToolsOpenFrames(openBox);
        int sprockets = CinemaToolsSprockets(sprocketBox);
        double borderFraction = CinemaToolsBorderFraction(borderSlider);
        bool animateOpen = animateBox.IsChecked == true;
        bool showRecDot = recDotBox.IsChecked == true;
        string label = (labelBox.Text ?? "").Trim();
        if (style == FilmFrameStyle.CameraViewfinderHud && label.Length == 0)
        { SetStatus(Loc.T("CT_FrameNeedLabel")); return; }

        FilmFrameResult? frame;
        try
        {
            frame = style switch
            {
                FilmFrameStyle.CinemaLetterbox => VignetteAndFilmFrameLibrary.ApplyCinemaLetterbox(owner,
                    startFrame, endFrame, aspect, animateOpen, openFrames),
                FilmFrameStyle.FilmStrip35mm => VignetteAndFilmFrameLibrary.ApplyFilmStrip35mmFrame(owner,
                    startFrame, endFrame, sprockets),
                FilmFrameStyle.PolaroidPhoto => VignetteAndFilmFrameLibrary.ApplyPolaroidPhotoFrame(owner,
                    (captionBox.Text ?? "").Trim(), startFrame, endFrame, borderFraction),
                _ => VignetteAndFilmFrameLibrary.ApplyCameraViewfinderHud(owner, label, startFrame, endFrame,
                    showRecDot),
            };
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or ProjectFormatException)
        {
            Report(Loc.T("CT_FrameFailed"), error);
            return;
        }

        // A null result is the library's refusal: the window is not a legal clip, the canvas is too small for
        // the design, the copy cannot fit its lip, or the document is at its layer or pixel budget.
        if (frame is null) { SetStatus(Loc.T("CT_FrameRefused")); return; }
        // A canvas already at the requested scope needs no band, and the library writes nothing at all.
        if (!frame.Changed || frame.LayerCount == 0)
        { SetStatus(Loc.F("CT_FrameNoBand", CinemaToolsNumber(aspect))); return; }

        lastFilmFrameStyle = frame.Style;
        lastAnimateOpen = animateOpen;
        lastOpenFrames = openFrames;
        lastSprocketCount = sprockets;
        lastBorderFraction = borderFraction;
        lastShowRecDot = showRecDot;
        if (style == FilmFrameStyle.CinemaLetterbox) lastTargetAspect = aspect;
        // The look is already a committed history step, so a full refresh is what keeps the canvas, the layer
        // panel and the timeline honest about the layers it added and the clip it gave them.
        SelectEditorLayer(owner, frame.Layers[^1].Id);
        ShowTimeline(true); timelinePreview.IsChecked = true; SeekTimeline(frame.StartFrame);
        RefreshAll();
        SetStatus(Loc.F("CT_FrameApplied", Loc.T(CinemaToolsFrameStyleKey(frame.Style)), frame.StartFrame,
            frame.LastFrame, frame.LayerCount));
    }

    /// <summary>The picker index of a look the library publishes, 0 when the remembered look is no longer one.</summary>
    private static int CinemaToolsFrameStyleIndex(FilmFrameStyle style)
    {
        for (int index = 0; index < VignetteAndFilmFrameLibrary.AllStyles.Count; index++)
            if (VignetteAndFilmFrameLibrary.AllStyles[index] == style) return index;
        return 0;
    }

    /// <summary>The resource key naming one look in the picker, the hint and the status line.</summary>
    private static string CinemaToolsFrameStyleKey(FilmFrameStyle style) => style switch
    {
        FilmFrameStyle.FilmStrip35mm => "CT_FrameStyleFilm",
        FilmFrameStyle.PolaroidPhoto => "CT_FrameStylePolaroid",
        FilmFrameStyle.CameraViewfinderHud => "CT_FrameStyleFinder",
        _ => "CT_FrameStyleCinema",
    };

    /// <summary>The look's one-line description; that is the picker's name key plus "Hint".</summary>
    private static string CinemaToolsFrameHintKey(FilmFrameStyle style) => CinemaToolsFrameStyleKey(style) + "Hint";

    /// <summary>
    /// The frame window a look clips itself into: two seconds from the playhead, clamped so the half-open span
    /// stays a legal clip the library accepts even when the playhead sits on the last representable frame.
    /// </summary>
    private (int Start, int End) CinemaToolsFrameWindow(int framesPerSecond)
    {
        int span = Math.Clamp((int)Math.Round(framesPerSecond * 2.0),
            VignetteAndFilmFrameLibrary.MinimumClipFrames, ProjectTimeline.MaxFrames - 1);
        int start = Math.Clamp(timelineFrame, 0, ProjectTimeline.MaxFrames - span);
        return (start, start + span);
    }

    /// <summary>
    /// The document's own frame rate, or the frame library's fallback when the project has no timeline yet or
    /// carries a rate the format's own 1–120 range would refuse.
    /// </summary>
    private static int CinemaToolsFrameRate(EditorDocument owner) =>
        owner.Snapshot.Manifest.Timeline is { FramesPerSecond: >= 1 and <= 120 } timeline
            ? timeline.FramesPerSecond
            : VignetteAndFilmFrameLibrary.DefaultFramesPerSecond;

    /// <summary>The canvas ratio the looks are solved against: width over height, 0 for an empty canvas.</summary>
    private static double CinemaToolsCanvasAspect(EditorDocument owner)
    {
        int width = owner.Snapshot.Manifest.Width, height = owner.Snapshot.Manifest.Height;
        return height <= 0 ? 0 : width / (double)height;
    }

    // ------------------------------------------------------------------ audio time moves

    /// <summary>Which of the library's four time moves the panel is set to.</summary>
    private enum CinemaToolsAudioMove { Speed, Reverse, Loop, TrimSilence }

    /// <summary>The time move the last audio panel was confirmed with.</summary>
    private static CinemaToolsAudioMove lastAudioMove = CinemaToolsAudioMove.Speed;

    /// <summary>The playback rate the last speed pass was confirmed with.</summary>
    private static double lastAudioSpeedRatio = AudioPitchAndSpeedLibrary.DefaultSpeedRatio;

    /// <summary>Copies the last loop pass was confirmed with.</summary>
    private static int lastAudioRepeatCount = AudioPitchAndSpeedLibrary.DefaultRepeatCount;

    /// <summary>Seam crossfade, in seconds, the last loop pass was confirmed with.</summary>
    private static double lastAudioCrossfadeSeconds = AudioPitchAndSpeedLibrary.DefaultCrossfadeSeconds;

    /// <summary>Linear peak the last trim was confirmed with.</summary>
    private static double lastAudioSilenceThreshold = AudioPitchAndSpeedLibrary.DefaultSilenceThresholdLinear;

    /// <summary>
    /// Motion Effects ▸ Audio Speed, Reverse &amp; Loop…: <see cref="AudioPitchAndSpeedLibrary"/>'s four time
    /// moves over one WAV cue. The dialog picks the file and the move — a playback rate, a reverse, a seamless
    /// loop with its repeat count and crossfade, or a trim with its silence threshold — and the library writes
    /// the result beside the source at the cue's own channel count and rate. The source file is never modified
    /// and the open project is never touched, so this panel publishes no history step.
    /// </summary>
    private async void ShowAudioSpeedDialogAsync()
    {
        StopTimelinePlayback();
        if (ProjectEditsInFlight || projectDialogDepth > 0 || windowClosed) return;

        string? sourcePath = null;
        int openingMove = (int)lastAudioMove;
        var moveChoices = new RadioButtons
        {
            Name = "CinemaToolsAudioMove", Header = Loc.T("CT_AudioMoveHeader"),
            ItemsSource = new[]
            {
                Loc.T("CT_AudioMoveSpeed"), Loc.T("CT_AudioMoveReverse"), Loc.T("CT_AudioMoveLoop"),
                Loc.T("CT_AudioMoveTrim"),
            },
            SelectedIndex = Math.Clamp(openingMove, 0, 3),
        };
        AutomationProperties.SetAutomationId(moveChoices, moveChoices.Name);
        var moveHint = CinemaToolsNote(CinemaToolsAudioHintKey((CinemaToolsAudioMove)moveChoices.SelectedIndex));

        var fileText = new TextBlock
        {
            Text = Loc.T("CT_AudioNoFile"), FontSize = 12, Opacity = .8, TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true, VerticalAlignment = VerticalAlignment.Center,
        };
        var browseButton = new Button
        {
            Name = "CinemaToolsAudioBrowse", Content = Loc.T("CT_AudioBrowse"),
            Padding = new Thickness(12, 6, 12, 6), VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetAutomationId(browseButton, browseButton.Name);
        AutomationProperties.SetName(browseButton, Loc.T("CT_AudioBrowse"));
        var fileRow = new Grid { ColumnSpacing = 8 };
        fileRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        fileRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(fileText, 0);
        Grid.SetColumn(browseButton, 1);
        fileRow.Children.Add(fileText);
        fileRow.Children.Add(browseButton);

        var outputText = new TextBlock
        {
            Text = Loc.T("CT_AudioNoOutput"), FontSize = 11, Opacity = .7, TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
        };
        var readout = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap };

        var ratioBox = new NumberBox
        {
            Name = "CinemaToolsAudioRatio", Header = Loc.T("CT_AudioRatio"),
            Minimum = AudioPitchAndSpeedLibrary.MinSpeedRatio, Maximum = AudioPitchAndSpeedLibrary.MaxSpeedRatio,
            SmallChange = .05, Value = Math.Clamp(lastAudioSpeedRatio,
                AudioPitchAndSpeedLibrary.MinSpeedRatio, AudioPitchAndSpeedLibrary.MaxSpeedRatio),
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
            HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 180,
        };
        AutomationProperties.SetAutomationId(ratioBox, ratioBox.Name);

        var repeatBox = new NumberBox
        {
            Name = "CinemaToolsAudioRepeat", Header = Loc.T("CT_AudioRepeat"),
            Minimum = AudioPitchAndSpeedLibrary.MinRepeatCount,
            Maximum = AudioPitchAndSpeedLibrary.MaxRepeatCount, SmallChange = 1,
            Value = Math.Clamp(lastAudioRepeatCount, AudioPitchAndSpeedLibrary.MinRepeatCount,
                AudioPitchAndSpeedLibrary.MaxRepeatCount),
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
            HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 180,
        };
        AutomationProperties.SetAutomationId(repeatBox, repeatBox.Name);

        var crossfadeBox = new NumberBox
        {
            Name = "CinemaToolsAudioCrossfade", Header = Loc.T("CT_AudioCrossfade"),
            Minimum = AudioPitchAndSpeedLibrary.MinCrossfadeSeconds,
            Maximum = AudioPitchAndSpeedLibrary.MaxCrossfadeSeconds, SmallChange = .01,
            Value = Math.Clamp(lastAudioCrossfadeSeconds, AudioPitchAndSpeedLibrary.MinCrossfadeSeconds,
                AudioPitchAndSpeedLibrary.MaxCrossfadeSeconds),
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
            HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 180,
        };
        AutomationProperties.SetAutomationId(crossfadeBox, crossfadeBox.Name);

        var thresholdSlider = new Slider
        {
            Name = "CinemaToolsAudioThreshold", Minimum = 0, Maximum = 10, StepFrequency = .1, Width = 240,
            Value = Math.Clamp(lastAudioSilenceThreshold * 100, 0, 10),
        };
        AutomationProperties.SetAutomationId(thresholdSlider, thresholdSlider.Name);
        AutomationProperties.SetName(thresholdSlider, Loc.T("CT_AudioThreshold"));
        var thresholdReadout = new TextBlock
        {
            Text = Loc.F("CT_AudioThresholdReadout", CinemaToolsNumber(thresholdSlider.Value)), FontSize = 11,
            MinWidth = 48, VerticalAlignment = VerticalAlignment.Center,
        };
        thresholdSlider.ValueChanged += (_, _) =>
            thresholdReadout.Text = Loc.F("CT_AudioThresholdReadout", CinemaToolsNumber(thresholdSlider.Value));
        var thresholdRow = CinemaToolsFieldRow("CT_AudioThreshold", thresholdSlider, thresholdReadout);

        var ratioBlock = CinemaToolsBlock(ratioBox, CinemaToolsNote("CT_AudioRatioHint"));
        var loopBlock = CinemaToolsBlock(repeatBox,
            CinemaToolsNote("CT_AudioRepeatHint"), crossfadeBox, CinemaToolsNote("CT_AudioCrossfadeHint"));
        var thresholdBlock = CinemaToolsBlock(thresholdRow, CinemaToolsNote("CT_AudioThresholdHint"));

        var body = new StackPanel { Spacing = 10, MinWidth = 500 };
        body.Children.Add(CinemaToolsNote("CT_AudioIntro"));
        body.Children.Add(CinemaToolsCaption("CT_AudioFileSection"));
        body.Children.Add(fileRow);
        body.Children.Add(CinemaToolsNote("CT_AudioFileHint"));
        body.Children.Add(readout);
        body.Children.Add(CinemaToolsCaption("CT_AudioMoveSection"));
        body.Children.Add(moveChoices);
        body.Children.Add(moveHint);
        body.Children.Add(ratioBlock);
        body.Children.Add(loopBlock);
        body.Children.Add(thresholdBlock);
        body.Children.Add(CinemaToolsCaption("CT_AudioOutputSection"));
        body.Children.Add(outputText);
        body.Children.Add(CinemaToolsNote("CT_AudioOutputHint"));
        body.Children.Add(CinemaToolsNote("CT_AudioHintReadOnly"));

        var dialog = new ContentDialog
        {
            Title = Loc.T("CT_AudioTitle"),
            Content = new ScrollViewer
            {
                Content = body, MaxHeight = 720,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            },
            PrimaryButtonText = Loc.T("CT_AudioApply"),
            CloseButtonText = Loc.T("T_Dlg_Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Content.XamlRoot,
            IsPrimaryButtonEnabled = false,
        };

        CinemaToolsAudioMove ChosenMove() =>
            (CinemaToolsAudioMove)Math.Clamp(moveChoices.SelectedIndex, 0, 3);

        // The name the result will carry, recomputed from the move and its dials, so the reader knows where
        // the file lands before the render runs instead of after it.
        void RenderOutput()
        {
            outputText.Text = sourcePath is { Length: > 0 } path
                ? CinemaToolsAudioOutputPath(path, ChosenMove(), CinemaToolsAudioRatio(ratioBox),
                    CinemaToolsAudioRepeat(repeatBox))
                : Loc.T("CT_AudioNoOutput");
            dialog.IsPrimaryButtonEnabled = sourcePath is not null;
        }

        void ShowMove(CinemaToolsAudioMove move)
        {
            moveHint.Text = Loc.T(CinemaToolsAudioHintKey(move));
            ratioBlock.Visibility = move == CinemaToolsAudioMove.Speed ? Visibility.Visible : Visibility.Collapsed;
            loopBlock.Visibility = move == CinemaToolsAudioMove.Loop ? Visibility.Visible : Visibility.Collapsed;
            thresholdBlock.Visibility = move == CinemaToolsAudioMove.TrimSilence
                ? Visibility.Visible : Visibility.Collapsed;
            RenderOutput();
        }

        browseButton.Click += async (_, _) =>
        {
            try
            {
                var picker = new FileOpenPicker
                {
                    ViewMode = PickerViewMode.List, SettingsIdentifier = "cinemaToolsAudio",
                    SuggestedStartLocation = PickerLocationId.MusicLibrary,
                };
                picker.FileTypeFilter.Add(".wav");
                InitializeWithWindow(picker);
                var file = await picker.PickSingleFileAsync();
                if (file is null || windowClosed) return;
                sourcePath = file.Path;
                fileText.Text = file.Path;
                readout.Text = "";
                RenderOutput();
            }
            catch (Exception error)
            {
                // A picker that cannot open is one answer to the reader: nothing was chosen. The panel keeps
                // the source it had and stays up, so a half-picked cue can never reach the library.
                readout.Text = Loc.F("CT_AudioPickerFailed", error.Message);
            }
        };

        moveChoices.SelectionChanged += (_, _) =>
        {
            if (moveChoices.SelectedIndex >= 0) ShowMove(ChosenMove());
        };
        ratioBox.ValueChanged += (_, _) => RenderOutput();
        repeatBox.ValueChanged += (_, _) => RenderOutput();

        // The picker already holds the remembered move, and a change handler would not fire for it.
        ShowMove(ChosenMove());

        if (await ShowProjectDialogAsync(dialog) != ContentDialogResult.Primary) return;
        if (windowClosed) return;
        if (sourcePath is null || sourcePath.Length == 0) { SetStatus(Loc.T("CT_AudioNeedFile")); return; }
        string source = sourcePath;

        var move = ChosenMove();
        double speedRatio = CinemaToolsAudioRatio(ratioBox);
        int repeatCount = CinemaToolsAudioRepeat(repeatBox);
        double crossfade = CinemaToolsAudioCrossfade(crossfadeBox);
        double threshold = CinemaToolsAudioThreshold(thresholdSlider);
        string outputPath = CinemaToolsAudioOutputPath(source, move, speedRatio, repeatCount);

        AudioSpeedResult rendered;
        try
        {
            rendered = move switch
            {
                CinemaToolsAudioMove.Reverse => AudioPitchAndSpeedLibrary.ReverseWav(outputPath, source),
                CinemaToolsAudioMove.Loop => AudioPitchAndSpeedLibrary.LoopSeamlessWav(outputPath, source,
                    repeatCount, crossfade),
                CinemaToolsAudioMove.TrimSilence => AudioPitchAndSpeedLibrary.TrimSilenceEdgesWav(outputPath,
                    source, threshold),
                _ => AudioPitchAndSpeedLibrary.ResampleSpeedWav(outputPath, source, speedRatio),
            };
        }
        catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException)
        {
            Report(Loc.T("CT_AudioFailed"), error);
            return;
        }

        lastAudioMove = move;
        lastAudioSpeedRatio = speedRatio;
        lastAudioRepeatCount = repeatCount;
        lastAudioCrossfadeSeconds = crossfade;
        lastAudioSilenceThreshold = threshold;
        // The pass rewrote a file on disk and changed nothing in the document, so the status line names the
        // file and a refresh would only re-render pixels that did not move.
        SetStatus(Loc.F("CT_AudioApplied", rendered.OutputPath, CinemaToolsSeconds(rendered.DurationSeconds),
            CinemaToolsSeconds(rendered.SourceDurationSeconds), CinemaToolsNumber(rendered.PeakDbfs)));
    }

    /// <summary>The resource key naming one time move in the picker, the hint and the file suffix.</summary>
    private static string CinemaToolsAudioHintKey(CinemaToolsAudioMove move) => move switch
    {
        CinemaToolsAudioMove.Reverse => "CT_AudioMoveReverseHint",
        CinemaToolsAudioMove.Loop => "CT_AudioMoveLoopHint",
        CinemaToolsAudioMove.TrimSilence => "CT_AudioMoveTrimHint",
        _ => "CT_AudioMoveSpeedHint",
    };

    /// <summary>
    /// Where a time move writes: beside the source, under a name that says which move produced it, so the
    /// source file is never replaced and a second run of the same move replaces only its own earlier result.
    /// </summary>
    private static string CinemaToolsAudioOutputPath(string sourcePath, CinemaToolsAudioMove move,
        double speedRatio, int repeatCount)
    {
        string full = Path.GetFullPath(sourcePath);
        string folder = Path.GetDirectoryName(full) ?? "";
        string stem = Path.GetFileNameWithoutExtension(full);
        string suffix = move switch
        {
            CinemaToolsAudioMove.Reverse => "_reverse",
            CinemaToolsAudioMove.Loop => "_loop" + repeatCount.ToString(CultureInfo.InvariantCulture),
            CinemaToolsAudioMove.TrimSilence => "_trim",
            _ => "_speed" + CinemaToolsNumber(speedRatio) + "x",
        };
        return Path.Combine(folder, stem + suffix + ".wav");
    }

    /// <summary>A playback-rate dial as the ratio the library validates, with the fallback for a field it never set.</summary>
    private static double CinemaToolsAudioRatio(NumberBox box) => double.IsNaN(box.Value)
        ? AudioPitchAndSpeedLibrary.DefaultSpeedRatio
        : Math.Clamp(box.Value, AudioPitchAndSpeedLibrary.MinSpeedRatio, AudioPitchAndSpeedLibrary.MaxSpeedRatio);

    /// <summary>A repeat-count dial as the whole number of copies the library validates.</summary>
    private static int CinemaToolsAudioRepeat(NumberBox box) => double.IsNaN(box.Value)
        ? AudioPitchAndSpeedLibrary.DefaultRepeatCount
        : Math.Clamp((int)Math.Round(box.Value, MidpointRounding.AwayFromZero),
            AudioPitchAndSpeedLibrary.MinRepeatCount, AudioPitchAndSpeedLibrary.MaxRepeatCount);

    /// <summary>A seam-crossfade dial as the seconds the library validates.</summary>
    private static double CinemaToolsAudioCrossfade(NumberBox box) => double.IsNaN(box.Value)
        ? AudioPitchAndSpeedLibrary.DefaultCrossfadeSeconds
        : Math.Clamp(box.Value, AudioPitchAndSpeedLibrary.MinCrossfadeSeconds,
            AudioPitchAndSpeedLibrary.MaxCrossfadeSeconds);

    /// <summary>A silence dial read as a percentage of full scale, returned as the linear peak the library validates.</summary>
    private static double CinemaToolsAudioThreshold(Slider slider) => Math.Clamp(double.IsNaN(slider.Value)
        ? AudioPitchAndSpeedLibrary.DefaultSilenceThresholdLinear * 100 : slider.Value, 0, 10) / 100;

    // ------------------------------------------------------------------ echo trails

    /// <summary>Which of the library's three stacks the echo panel is set to.</summary>
    private enum CinemaToolsEchoKind { TimeEcho, ChromaticGhost, ZoomBurst }

    /// <summary>The stack the last echo panel was confirmed with.</summary>
    private static CinemaToolsEchoKind lastEchoKind = CinemaToolsEchoKind.TimeEcho;

    /// <summary>How many copies the last echo or burst panel was confirmed with.</summary>
    private static int lastEchoCount = MotionEchoTrailLibrary.DefaultEchoCount;

    /// <summary>Frames between two ghosts the last echo panel was confirmed with.</summary>
    private static int lastEchoDelay = MotionEchoTrailLibrary.DefaultFrameDelay;

    /// <summary>The opacity decay the last time echo was confirmed with.</summary>
    private static double lastEchoDecay = MotionEchoTrailLibrary.DefaultDecayFactor;

    /// <summary>The ghost opacity the last chromatic pair was confirmed with.</summary>
    private static double lastChromaticOpacity = MotionEchoTrailLibrary.DefaultChromaticOpacity;

    /// <summary>The growth per ring the last zoom burst was confirmed with.</summary>
    private static double lastBurstScaleStep = MotionEchoTrailLibrary.DefaultScaleStep;

    /// <summary>The innermost ring's opacity the last zoom burst was confirmed with.</summary>
    private static double lastBurstStartOpacity = MotionEchoTrailLibrary.DefaultStartOpacity;

    /// <summary>
    /// Motion Effects ▸ Motion Echo Trails…: <see cref="MotionEchoTrailLibrary"/>'s three stacks. The dialog
    /// picks the layer to duplicate and the stack — delayed time echoes with their step and decay, a red and
    /// cyan chromatic ghost pair with its step and opacity, or a zoom burst with its ring count, growth and
    /// starting opacity. The library duplicates the layer and presses the copies into one Undo step; the
    /// source keeps its id, name, clip, keys and pixels.
    /// </summary>
    private async void ShowMotionEchoDialogAsync()
    {
        StopTimelinePlayback();
        if (document is not { } owner) { SetStatus(Loc.T("CT_EchoNeedProject")); return; }
        if (ProjectEditsInFlight || projectDialogDepth > 0 || windowClosed) return;

        var layers = CinemaToolsEchoLayers(owner);
        if (layers.Count == 0) { SetStatus(Loc.T("CT_EchoNeedLayer")); return; }

        Guid preferred = SelectedLayer is { } selected && layers.Any(layer => layer.Id == selected.Id)
            ? selected.Id : layers[0].Id;
        var layerBox = new ComboBox
        {
            Name = "CinemaToolsEchoLayer", Header = Loc.T("CT_EchoLayer"), MinWidth = 320,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetAutomationId(layerBox, layerBox.Name);
        int openingLayer = 0;
        for (int at = 0; at < layers.Count; at++)
        {
            layerBox.Items.Add(new ComboBoxItem { Content = layers[at].Name, Tag = layers[at].Id });
            if (layers[at].Id == preferred) openingLayer = at;
        }
        layerBox.SelectedIndex = openingLayer;

        int openingKind = Math.Clamp((int)lastEchoKind, 0, 2);
        var kindChoices = new RadioButtons
        {
            Name = "CinemaToolsEchoKind", Header = Loc.T("CT_EchoTypeHeader"),
            ItemsSource = new[]
            {
                Loc.T("CT_EchoTime"), Loc.T("CT_EchoChromatic"), Loc.T("CT_EchoBurst"),
            },
            SelectedIndex = openingKind,
        };
        AutomationProperties.SetAutomationId(kindChoices, kindChoices.Name);
        var kindHint = CinemaToolsNote(CinemaToolsEchoHintKey((CinemaToolsEchoKind)kindChoices.SelectedIndex));

        var countBox = new NumberBox
        {
            Name = "CinemaToolsEchoCount", Header = Loc.T("CT_EchoCountEchoes"),
            Minimum = MotionEchoTrailLibrary.MinEchoCount, Maximum = MotionEchoTrailLibrary.MaxEchoCount,
            SmallChange = 1, Value = Math.Clamp(lastEchoCount, MotionEchoTrailLibrary.MinEchoCount,
                MotionEchoTrailLibrary.MaxEchoCount),
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
            HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 180,
        };
        AutomationProperties.SetAutomationId(countBox, countBox.Name);

        var delayBox = new NumberBox
        {
            Name = "CinemaToolsEchoDelay", Header = Loc.T("CT_EchoDelay"),
            Minimum = MotionEchoTrailLibrary.MinFrameDelay, Maximum = MotionEchoTrailLibrary.MaxFrameDelay,
            SmallChange = 1, Value = Math.Clamp(lastEchoDelay, MotionEchoTrailLibrary.MinFrameDelay,
                MotionEchoTrailLibrary.MaxFrameDelay),
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
            HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 180,
        };
        AutomationProperties.SetAutomationId(delayBox, delayBox.Name);

        var decaySlider = new Slider
        {
            Name = "CinemaToolsEchoDecay", Minimum = MotionEchoTrailLibrary.MinDecayFactor * 100,
            Maximum = MotionEchoTrailLibrary.MaxDecayFactor * 100, StepFrequency = 5, Width = 240,
            Value = Math.Clamp(lastEchoDecay * 100, MotionEchoTrailLibrary.MinDecayFactor * 100,
                MotionEchoTrailLibrary.MaxDecayFactor * 100),
        };
        AutomationProperties.SetAutomationId(decaySlider, decaySlider.Name);
        AutomationProperties.SetName(decaySlider, Loc.T("CT_EchoDecay"));
        var decayReadout = new TextBlock
        {
            Text = Loc.F("CT_EchoDecayReadout", CinemaToolsNumber(decaySlider.Value / 100)), FontSize = 11,
            MinWidth = 48, VerticalAlignment = VerticalAlignment.Center,
        };
        decaySlider.ValueChanged += (_, _) =>
            decayReadout.Text = Loc.F("CT_EchoDecayReadout", CinemaToolsNumber(decaySlider.Value / 100));
        var decayRow = CinemaToolsFieldRow("CT_EchoDecay", decaySlider, decayReadout);

        var opacitySlider = new Slider
        {
            Name = "CinemaToolsEchoOpacity", Minimum = MotionEchoTrailLibrary.MinOpacity * 100,
            Maximum = MotionEchoTrailLibrary.MaxOpacity * 100, StepFrequency = 1, Width = 240,
            Value = Math.Clamp(lastChromaticOpacity * 100, MotionEchoTrailLibrary.MinOpacity * 100,
                MotionEchoTrailLibrary.MaxOpacity * 100),
        };
        AutomationProperties.SetAutomationId(opacitySlider, opacitySlider.Name);
        AutomationProperties.SetName(opacitySlider, Loc.T("CT_EchoOpacity"));
        var opacityReadout = new TextBlock
        {
            Text = Loc.F("CT_EchoOpacityReadout", CinemaToolsNumber(opacitySlider.Value / 100)), FontSize = 11,
            MinWidth = 48, VerticalAlignment = VerticalAlignment.Center,
        };
        opacitySlider.ValueChanged += (_, _) =>
            opacityReadout.Text = Loc.F("CT_EchoOpacityReadout", CinemaToolsNumber(opacitySlider.Value / 100));
        var opacityRow = CinemaToolsFieldRow("CT_EchoOpacity", opacitySlider, opacityReadout);

        var scaleSlider = new Slider
        {
            Name = "CinemaToolsEchoScale", Minimum = MotionEchoTrailLibrary.MinScaleStep * 100,
            Maximum = MotionEchoTrailLibrary.MaxScaleStep * 100, StepFrequency = 1, Width = 240,
            Value = Math.Clamp(lastBurstScaleStep * 100, MotionEchoTrailLibrary.MinScaleStep * 100,
                MotionEchoTrailLibrary.MaxScaleStep * 100),
        };
        AutomationProperties.SetAutomationId(scaleSlider, scaleSlider.Name);
        AutomationProperties.SetName(scaleSlider, Loc.T("CT_EchoScale"));
        var scaleReadout = new TextBlock
        {
            Text = Loc.F("CT_EchoScaleReadout", CinemaToolsNumber(scaleSlider.Value)), FontSize = 11,
            MinWidth = 48, VerticalAlignment = VerticalAlignment.Center,
        };
        scaleSlider.ValueChanged += (_, _) =>
            scaleReadout.Text = Loc.F("CT_EchoScaleReadout", CinemaToolsNumber(scaleSlider.Value));
        var scaleRow = CinemaToolsFieldRow("CT_EchoScale", scaleSlider, scaleReadout);

        var startOpacitySlider = new Slider
        {
            Name = "CinemaToolsEchoStartOpacity", Minimum = MotionEchoTrailLibrary.MinOpacity * 100,
            Maximum = MotionEchoTrailLibrary.MaxOpacity * 100, StepFrequency = 1, Width = 240,
            Value = Math.Clamp(lastBurstStartOpacity * 100, MotionEchoTrailLibrary.MinOpacity * 100,
                MotionEchoTrailLibrary.MaxOpacity * 100),
        };
        AutomationProperties.SetAutomationId(startOpacitySlider, startOpacitySlider.Name);
        AutomationProperties.SetName(startOpacitySlider, Loc.T("CT_EchoStartOpacity"));
        var startOpacityReadout = new TextBlock
        {
            Text = Loc.F("CT_EchoStartOpacityReadout", CinemaToolsNumber(startOpacitySlider.Value / 100)),
            FontSize = 11, MinWidth = 48, VerticalAlignment = VerticalAlignment.Center,
        };
        startOpacitySlider.ValueChanged += (_, _) =>
            startOpacityReadout.Text = Loc.F("CT_EchoStartOpacityReadout",
                CinemaToolsNumber(startOpacitySlider.Value / 100));
        var startOpacityRow = CinemaToolsFieldRow("CT_EchoStartOpacity", startOpacitySlider, startOpacityReadout);

        var countBlock = CinemaToolsBlock(countBox, CinemaToolsNote("CT_EchoCountHint"));
        var delayBlock = CinemaToolsBlock(delayBox, CinemaToolsNote("CT_EchoDelayHint"));
        var decayBlock = CinemaToolsBlock(decayRow, CinemaToolsNote("CT_EchoDecayHint"));
        var opacityBlock = CinemaToolsBlock(opacityRow, CinemaToolsNote("CT_EchoOpacityHint"));
        var scaleBlock = CinemaToolsBlock(scaleRow, CinemaToolsNote("CT_EchoScaleHint"));
        var startOpacityBlock = CinemaToolsBlock(startOpacityRow, CinemaToolsNote("CT_EchoStartOpacityHint"));

        var body = new StackPanel { Spacing = 10, MinWidth = 500 };
        body.Children.Add(CinemaToolsNote("CT_EchoIntro"));
        body.Children.Add(layerBox);
        body.Children.Add(CinemaToolsNote("CT_EchoLayerHint"));
        body.Children.Add(CinemaToolsCaption("CT_EchoTypeSection"));
        body.Children.Add(kindChoices);
        body.Children.Add(kindHint);
        body.Children.Add(countBlock);
        body.Children.Add(delayBlock);
        body.Children.Add(decayBlock);
        body.Children.Add(opacityBlock);
        body.Children.Add(scaleBlock);
        body.Children.Add(startOpacityBlock);
        body.Children.Add(CinemaToolsNote("CT_EchoHintUndo"));

        var dialog = new ContentDialog
        {
            Title = Loc.T("CT_EchoTitle"),
            Content = new ScrollViewer
            {
                Content = body, MaxHeight = 720,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            },
            PrimaryButtonText = Loc.T("CT_EchoApply"),
            CloseButtonText = Loc.T("T_Dlg_Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Content.XamlRoot,
        };

        CinemaToolsEchoKind ChosenKind() =>
            (CinemaToolsEchoKind)Math.Clamp(kindChoices.SelectedIndex, 0, 2);

        // Only the dials the chosen stack really reads stay on screen: the chromatic pair is a fixed two ghosts
        // and a zoom burst carries no time offset at all, while both echoes and rings count their copies.
        void ShowKind(CinemaToolsEchoKind kind)
        {
            bool time = kind == CinemaToolsEchoKind.TimeEcho;
            bool chromatic = kind == CinemaToolsEchoKind.ChromaticGhost;
            bool burst = kind == CinemaToolsEchoKind.ZoomBurst;
            string countHeader = Loc.T(burst ? "CT_EchoCountRings" : "CT_EchoCountEchoes");
            countBox.Header = countHeader;
            AutomationProperties.SetName(countBox, countHeader);
            countBlock.Visibility = chromatic ? Visibility.Collapsed : Visibility.Visible;
            delayBlock.Visibility = burst ? Visibility.Collapsed : Visibility.Visible;
            decayBlock.Visibility = time ? Visibility.Visible : Visibility.Collapsed;
            opacityBlock.Visibility = chromatic ? Visibility.Visible : Visibility.Collapsed;
            scaleBlock.Visibility = burst ? Visibility.Visible : Visibility.Collapsed;
            startOpacityBlock.Visibility = burst ? Visibility.Visible : Visibility.Collapsed;
            kindHint.Text = Loc.T(CinemaToolsEchoHintKey(kind));
        }

        // The picker already holds the remembered stack, and a change handler would not fire for it.
        ShowKind(ChosenKind());
        kindChoices.SelectionChanged += (_, _) =>
        {
            if (kindChoices.SelectedIndex >= 0) ShowKind(ChosenKind());
        };

        if (await ShowProjectDialogAsync(dialog) != ContentDialogResult.Primary) return;
        if (windowClosed || !ReferenceEquals(document, owner)) return;

        if (layerBox.SelectedItem is not ComboBoxItem { Tag: Guid target })
        { SetStatus(Loc.T("CT_EchoNeedTarget")); return; }

        var chosen = ChosenKind();
        int count = CinemaToolsEchoCount(countBox);
        int delay = CinemaToolsEchoDelay(delayBox);
        double decay = CinemaToolsEchoDecay(decaySlider);
        double opacity = CinemaToolsEchoOpacity(opacitySlider);
        double scaleStep = CinemaToolsEchoScale(scaleSlider);
        double startOpacity = CinemaToolsEchoStartOpacity(startOpacitySlider);

        bool applied;
        try
        {
            applied = chosen switch
            {
                CinemaToolsEchoKind.ChromaticGhost => MotionEchoTrailLibrary.ApplyChromaticGhostTrails(owner,
                    target, delay, opacity),
                CinemaToolsEchoKind.ZoomBurst => MotionEchoTrailLibrary.ApplyZoomBurstAfterimages(owner, target,
                    count, scaleStep, startOpacity),
                _ => MotionEchoTrailLibrary.ApplyTimeEchoTrails(owner, target, count, delay, decay),
            };
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or ProjectFormatException)
        {
            Report(Loc.T("CT_EchoFailed"), error);
            return;
        }

        // False is the library's refusal: the layer stopped being a drawable raster, a delayed ghost would
        // fall past the end of the timeline, or the document is at its layer, keyframe or pixel budget.
        if (!applied) { SetStatus(Loc.T("CT_EchoRefused")); return; }

        lastEchoKind = chosen;
        lastEchoCount = count;
        lastEchoDelay = delay;
        lastEchoDecay = decay;
        lastChromaticOpacity = opacity;
        lastBurstScaleStep = scaleStep;
        lastBurstStartOpacity = startOpacity;
        // The stack is already a committed history step, so a full refresh is what keeps the canvas and the
        // layer panel honest about the copies it added.
        RefreshAll();
        string sourceName = CinemaToolsLayerName(owner, target);
        SetStatus(chosen switch
        {
            CinemaToolsEchoKind.ChromaticGhost => Loc.F("CT_EchoChromaticApplied", sourceName, delay),
            CinemaToolsEchoKind.ZoomBurst => Loc.F("CT_EchoBurstApplied", count, sourceName,
                CinemaToolsPercent(scaleStep)),
            _ => Loc.F("CT_EchoTimeApplied", count, sourceName, delay),
        });
    }

    /// <summary>
    /// The layers an echo can duplicate: the gate <see cref="MotionEchoTrailLibrary"/> applies itself — an
    /// ordinary layer with stored pixels, not a folder, an adjustment, a live text layer, a shape or a web
    /// scene, held in a valid placement and unlocked against structural and position edits — plus the decoded
    /// image the ghost clones and the chromatic pair separates. Top of the stack first, the order the layer
    /// panel shows.
    /// </summary>
    private static List<ProjectLayerRecord> CinemaToolsEchoLayers(EditorDocument owner)
    {
        var layers = owner.Snapshot.Manifest.Layers
            .Where(layer => !layer.IsGroupOrFalse && layer.Adjustment is null && layer.Text is null
                && layer.Shape is null && layer.WebScene is null && layer.ImageFile is not null
                && layer.Transform.IsValid && owner.Snapshot.Images.ContainsKey(layer.Id)
                && owner.CanEditLayer(layer.Id, LayerLocks.None)
                && owner.CanEditLayer(layer.Id, LayerLocks.Position))
            .ToList();
        layers.Reverse();
        return layers;
    }

    /// <summary>The resource key naming one stack in the picker and the hint.</summary>
    private static string CinemaToolsEchoHintKey(CinemaToolsEchoKind kind) => kind switch
    {
        CinemaToolsEchoKind.ChromaticGhost => "CT_EchoChromaticHint",
        CinemaToolsEchoKind.ZoomBurst => "CT_EchoBurstHint",
        _ => "CT_EchoTimeHint",
    };

    /// <summary>A copy-count dial as the whole number of ghosts the library validates.</summary>
    private static int CinemaToolsEchoCount(NumberBox box) => double.IsNaN(box.Value)
        ? MotionEchoTrailLibrary.DefaultEchoCount
        : Math.Clamp((int)Math.Round(box.Value, MidpointRounding.AwayFromZero),
            MotionEchoTrailLibrary.MinEchoCount, MotionEchoTrailLibrary.MaxEchoCount);

    /// <summary>A step dial as the whole number of frames between two ghosts the library validates.</summary>
    private static int CinemaToolsEchoDelay(NumberBox box) => double.IsNaN(box.Value)
        ? MotionEchoTrailLibrary.DefaultFrameDelay
        : Math.Clamp((int)Math.Round(box.Value, MidpointRounding.AwayFromZero),
            MotionEchoTrailLibrary.MinFrameDelay, MotionEchoTrailLibrary.MaxFrameDelay);

    /// <summary>A decay dial read as a percentage, returned as the 0–1 share the library validates.</summary>
    private static double CinemaToolsEchoDecay(Slider slider) => Math.Clamp(double.IsNaN(slider.Value)
        ? MotionEchoTrailLibrary.DefaultDecayFactor * 100 : slider.Value,
        MotionEchoTrailLibrary.MinDecayFactor * 100, MotionEchoTrailLibrary.MaxDecayFactor * 100) / 100;

    /// <summary>A ghost-opacity dial read as a percentage, returned as the 0–1 share the library validates.</summary>
    private static double CinemaToolsEchoOpacity(Slider slider) => Math.Clamp(double.IsNaN(slider.Value)
        ? MotionEchoTrailLibrary.DefaultChromaticOpacity * 100 : slider.Value,
        MotionEchoTrailLibrary.MinOpacity * 100, MotionEchoTrailLibrary.MaxOpacity * 100) / 100;

    /// <summary>A ring-growth dial read as a percentage, returned as the fraction of the layer size it means.</summary>
    private static double CinemaToolsEchoScale(Slider slider) => Math.Clamp(double.IsNaN(slider.Value)
        ? MotionEchoTrailLibrary.DefaultScaleStep * 100 : slider.Value,
        MotionEchoTrailLibrary.MinScaleStep * 100, MotionEchoTrailLibrary.MaxScaleStep * 100) / 100;

    /// <summary>An innermost-ring opacity dial read as a percentage, returned as the share the library validates.</summary>
    private static double CinemaToolsEchoStartOpacity(Slider slider) => Math.Clamp(double.IsNaN(slider.Value)
        ? MotionEchoTrailLibrary.DefaultStartOpacity * 100 : slider.Value,
        MotionEchoTrailLibrary.MinOpacity * 100, MotionEchoTrailLibrary.MaxOpacity * 100) / 100;

    // ------------------------------------------------------------------ helpers

    /// <summary>
    /// One explanation line under a control, in the shared dialog look. The name is spelled out rather than
    /// reusing another suite's caption helper, so the partials never have to agree on a signature.
    /// </summary>
    private static TextBlock CinemaToolsNote(string key) => new()
    {
        Text = Loc.T(key), FontSize = 11, Opacity = .65, TextWrapping = TextWrapping.Wrap,
    };

    /// <summary>A section heading inside a cinema panel, one step above a note and below the dialog title.</summary>
    private static TextBlock CinemaToolsCaption(string key) => new()
    {
        Text = Loc.T(key), FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        Margin = new Thickness(0, 4, 0, 0),
    };

    /// <summary>A parameter row's label, the fixed column every dial of the suite lines up against.</summary>
    private static TextBlock CinemaToolsLabel(string key) => new()
    {
        Text = Loc.T(key), MinWidth = 118, VerticalAlignment = VerticalAlignment.Center,
        TextWrapping = TextWrapping.Wrap,
    };

    /// <summary>A row of one label and one control, the shape a slider row is built from.</summary>
    private static StackPanel CinemaToolsControlRow(string labelKey, FrameworkElement control)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.Add(CinemaToolsLabel(labelKey));
        row.Children.Add(control);
        return row;
    }

    /// <summary>A row of one label, one dial and the readout that prints that dial's value.</summary>
    private static StackPanel CinemaToolsFieldRow(string labelKey, FrameworkElement control, TextBlock readout)
    {
        var row = CinemaToolsControlRow(labelKey, control);
        row.Children.Add(readout);
        return row;
    }

    /// <summary>A group of controls that hides and shows as one, so a look never leaves an orphan hint behind.</summary>
    private static StackPanel CinemaToolsBlock(params FrameworkElement[] children)
    {
        var block = new StackPanel { Spacing = 6 };
        foreach (var child in children) block.Children.Add(child);
        return block;
    }

    /// <summary>A layer's name at the time the status line is written, blank when it has already left.</summary>
    private static string CinemaToolsLayerName(EditorDocument owner, Guid id) =>
        owner.Snapshot.Manifest.Layers.FirstOrDefault(layer => layer.Id == id)?.Name ?? "";

    /// <summary>A first frame dial as the whole frame the library validates.</summary>
    private static int CinemaToolsFrameStart(NumberBox box, int fallback) => double.IsNaN(box.Value)
        ? fallback
        : Math.Clamp((int)Math.Round(box.Value, MidpointRounding.AwayFromZero), 0, ProjectTimeline.MaxFrames);

    /// <summary>An end frame dial as the whole exclusive frame the library validates.</summary>
    private static int CinemaToolsFrameEnd(NumberBox box, int fallback) => double.IsNaN(box.Value)
        ? fallback
        : Math.Clamp((int)Math.Round(box.Value, MidpointRounding.AwayFromZero), 0, ProjectTimeline.MaxFrames);

    /// <summary>A scope dial as the ratio the library validates, inside its published 1–4 range.</summary>
    private static double CinemaToolsAspect(Slider slider) => Math.Clamp(double.IsNaN(slider.Value)
        ? VignetteAndFilmFrameLibrary.DefaultTargetAspect * 100 : slider.Value,
        VignetteAndFilmFrameLibrary.MinTargetAspect * 100, VignetteAndFilmFrameLibrary.MaxTargetAspect * 100) / 100;

    /// <summary>A paper-border dial as the fraction of the shorter side the library validates.</summary>
    private static double CinemaToolsBorderFraction(Slider slider) => Math.Clamp(double.IsNaN(slider.Value)
        ? VignetteAndFilmFrameLibrary.DefaultBorderFraction * 100 : slider.Value,
        VignetteAndFilmFrameLibrary.MinBorderFraction * 100,
        VignetteAndFilmFrameLibrary.MaxBorderFraction * 100) / 100;

    /// <summary>A perforation dial as the whole count per side the library validates.</summary>
    private static int CinemaToolsSprockets(NumberBox box) => double.IsNaN(box.Value)
        ? VignetteAndFilmFrameLibrary.DefaultSprocketCount
        : Math.Clamp((int)Math.Round(box.Value, MidpointRounding.AwayFromZero),
            VignetteAndFilmFrameLibrary.MinSprocketCount, VignetteAndFilmFrameLibrary.MaxSprocketCount);

    /// <summary>An opening-length dial as the whole frame count the library validates.</summary>
    private static int CinemaToolsOpenFrames(NumberBox box) => double.IsNaN(box.Value)
        ? VignetteAndFilmFrameLibrary.DefaultOpenFrames
        : Math.Clamp((int)Math.Round(box.Value, MidpointRounding.AwayFromZero),
            VignetteAndFilmFrameLibrary.MinOpenFrames, VignetteAndFilmFrameLibrary.MaxOpenFrames);

    /// <summary>A measurement as the dialogs print it, invariant so the decimal separator never moves.</summary>
    private static string CinemaToolsNumber(double value) =>
        (double.IsFinite(value) ? value : 0).ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>A 0–1 share as the dialogs print it, without a trailing ".0".</summary>
    private static string CinemaToolsPercent(double share) =>
        (double.IsFinite(share) ? Math.Clamp(share, 0, 1) : 0).ToString("0.#", CultureInfo.InvariantCulture) + "%";

    /// <summary>A duration as the dialogs print it, two decimals at most and invariant.</summary>
    private static string CinemaToolsSeconds(double seconds) =>
        (double.IsFinite(seconds) ? Math.Max(0, seconds) : 0).ToString("0.##", CultureInfo.InvariantCulture) + " s";
}
