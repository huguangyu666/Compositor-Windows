using Compositor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Compositor.App;

/// <summary>
/// The style and expression entries of the motion-effects library: the five one-click blockbuster
/// suites of <see cref="CinemaStyleBundleLibrary"/> and the four After Effects expression families of
/// <see cref="AnimationExpressionLibrary"/>, each behind one picker.
/// <para>
/// A style suite is a delivery look, so its dialog dresses the whole timeline — grade rows, optical
/// glare, 35 mm grain, an authored vignette and, when asked for and when the canvas is taller than
/// 2.39:1, the cinema bars — and the two controls the reader needs are the intensity slider and the
/// letterbox switch. A canvas that is already scope-shaped says so instead of offering a switch that
/// could only do nothing.
/// </para>
/// <para>
/// An expression is a recipe rather than a renderer feature, so its dialog bakes the chosen family
/// onto the selected layer as ordinary keyframes: <c>wiggle</c> on position X and Y, a bounce drop on
/// position Y, a damped pendulum on rotation and a tempo-locked pulse on scale X and Y. The frame
/// window is read off the playhead and the length field, and the panel always shows the frames the
/// bake will own before it is confirmed.
/// </para>
/// <para>
/// Both handlers are thin shells, like the other presets: they refuse early with their own status
/// message when there is no project, no target or no room, and otherwise report what the Core call
/// built. A refused request therefore leaves the document exactly as it was.
/// </para>
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>Frames a style suite dresses when the still has no timeline yet: four seconds at 30 fps.</summary>
    private const int StyleBundleFallbackFrames = 120;

    /// <summary>Longest window one expression bake may own, matching the library's own frame ceiling.</summary>
    private const int MaxExpressionSpanFrames = AnimationExpressionLibrary.MaxExpressionFrames - 1;

    /// <summary>The wobble the expression panel starts a new wiggle with, in document pixels.</summary>
    private const double DefaultWiggleAmplitudePx = 12;

    /// <summary>The suite the last style dialog was confirmed with, so reopening it starts there.</summary>
    private static CinemaStyleBundle lastStyleBundle = CinemaStyleBundleLibrary.All[0].Bundle;

    /// <summary>The intensity the last style dialog was confirmed with, kept for the session.</summary>
    private static double lastStyleIntensity = .85;

    /// <summary>Whether the last style dialog left the cinema letterbox switched on.</summary>
    private static bool lastStyleLetterbox = true;

    /// <summary>The expression family the last quick panel was confirmed with.</summary>
    private static ExpressionBake lastExpressionKind = ExpressionBake.Wiggle;

    /// <summary>The window length the last bake used; null until one has been confirmed.</summary>
    private static int? lastExpressionSpanFrames;

    /// <summary>The wiggle parameters the last bake used.</summary>
    private static double lastWiggleFrequencyHz = AnimationExpressionLibrary.DefaultWiggleFrequencyHz;

    /// <summary>The wiggle amplitude the last bake used, in document pixels.</summary>
    private static double lastWiggleAmplitudePx = DefaultWiggleAmplitudePx;

    /// <summary>The bounce drop parameters the last bake used.</summary>
    private static double lastBounceHeightPx = AnimationExpressionLibrary.DefaultDropHeightPx;

    /// <summary>The elasticity the last bounce drop used, 0-1.</summary>
    private static double lastBounceElasticity = AnimationExpressionLibrary.DefaultElasticity;

    /// <summary>The pendulum parameters the last bake used.</summary>
    private static double lastPendulumAngleDeg = AnimationExpressionLibrary.DefaultInitialAngleDeg;

    /// <summary>The swing rate the last pendulum used, in cycles per second.</summary>
    private static double lastPendulumFrequencyHz = AnimationExpressionLibrary.DefaultPendulumFrequencyHz;

    /// <summary>The exponential damping the last pendulum used, per second.</summary>
    private static double lastPendulumDamping = AnimationExpressionLibrary.DefaultDamping;

    /// <summary>The tempo and punch the last pulse used.</summary>
    private static double lastPulseBpm = AnimationExpressionLibrary.DefaultBpm;

    /// <summary>The scale punch the last pulse used, as a fraction of the authored scale.</summary>
    private static double lastPulseScale = AnimationExpressionLibrary.DefaultPulseScale;

    /// <summary>The four expression families the quick panel bakes.</summary>
    private enum ExpressionBake
    {
        /// <summary><c>wiggle(frequency, amplitude)</c> on position X and Y.</summary>
        Wiggle,

        /// <summary>A gravity drop with damped rebounds on position Y.</summary>
        BounceDrop,

        /// <summary>A damped swing on rotation.</summary>
        Pendulum,

        /// <summary>A tempo-locked scale punch on scale X and Y.</summary>
        BpmPulse,
    }

    // --- Library cards ---

    /// <summary>
    /// Registers the style and expression cards inside the motion-effects library. The library's own
    /// card and section builders arrive as delegates, so these entries join the same searchable,
    /// filterable list as every other effect instead of being a second, separately styled panel.
    /// </summary>
    /// <param name="card">The library's card builder: key, hint key, glyph, action, filter category,
    /// accent color and whether the card needs a selected drawable layer.</param>
    /// <param name="section">The library's section caption builder: caption key and filter category.</param>
    private void AddStyleAndExpressionCards(
        Action<string, string, string, Action, string, Windows.UI.Color, bool> card,
        Action<string, string> section)
    {
        var gold = Tokens.Accent;
        var crimson = Tokens.Accent;

        section("SE_SectionStyleExpr", "grades");
        // Both cards are document-level rather than layer-level: a suite dresses the whole frame, and
        // the expression panel accepts text layers too, which the motion-effect gate (which asks for
        // a drawable layer with pixels) would have grayed out. The dialogs refuse a bad target
        // themselves, so the cards stay clickable and say why instead of going quietly dead.
        card("SE_StyleBundle", "SE_StyleBundleHint", "\uE790", OpenCinemaStyleBundleDialog, "grades", gold, false);
        card("SE_Expression", "SE_ExpressionHint", "\uE768", OpenAnimationExpressionDialog, "motion", crimson, false);
    }

    // --- Cinema style bundles ---

    /// <summary>
    /// Opens the "Cinema Style Bundle" dialog: the five authored suites, the letterbox switch and the
    /// intensity slider, applied to the whole timeline as one undo step. The primary button stays
    /// enabled because every value on screen is already legal; a suite the document cannot carry is
    /// refused by the library and reported, never half-applied.
    /// </summary>
    private async void OpenCinemaStyleBundleDialog()
    {
        StopTimelinePlayback();
        if (document is not { } owner) { SetStatus(Loc.T("SE_NeedProject")); return; }
        // One project dialog at a time: ShowAsync throws when another ContentDialog is up.
        if (ProjectEditsInFlight || projectDialogDepth > 0) return;

        var manifest = owner.Snapshot.Manifest;
        int width = manifest.Width, height = manifest.Height;
        if (width < 1 || height < 1) { SetStatus(Loc.T("SE_Refused")); return; }
        var (start, end) = CinemaStyleWindow(owner);
        int bar = CinemaStyleBundleLibrary.LetterboxBarHeight(width, height);

        var presetBox = new ComboBox
        {
            Header = Loc.T("SE_StylePreset"), Name = "CinemaStyleBundlePreset",
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetAutomationId(presetBox, presetBox.Name);
        int chosen = 0, ordinal = 0;
        foreach (var suite in CinemaStyleBundleLibrary.All)
        {
            var entry = new StackPanel { Spacing = 1, Padding = new Thickness(0, 4, 0, 4) };
            entry.Children.Add(new TextBlock
            {
                Text = suite.DisplayName, FontSize = 13,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            });
            entry.Children.Add(new TextBlock
            {
                Text = suite.Description, FontSize = 11, Opacity = .68, TextWrapping = TextWrapping.Wrap,
            });
            presetBox.Items.Add(new ComboBoxItem { Content = entry, Tag = suite.Bundle });
            if (suite.Bundle == lastStyleBundle) chosen = ordinal;
            ordinal++;
        }
        presetBox.SelectedIndex = chosen;

        // A canvas that is already 2.39:1 has no bar to give, so the switch is off and disabled while
        // the note under it explains the ratio instead of offering a control that could do nothing.
        var letterbox = new CheckBox
        {
            Content = Loc.T("SE_StyleLetterbox"), IsChecked = bar > 0 && lastStyleLetterbox,
            IsEnabled = bar > 0, MinWidth = 0, Name = "CinemaStyleLetterbox",
        };
        AutomationProperties.SetAutomationId(letterbox, letterbox.Name);

        var barsText = new TextBlock
        {
            FontSize = 11, Opacity = .7, TextWrapping = TextWrapping.Wrap,
            Text = bar > 0 ? Loc.F("SE_StyleBars", bar) : Loc.T("SE_StyleNoBars"),
        };

        var intensitySlider = new Slider
        {
            Minimum = 0, Maximum = 100, StepFrequency = 5,
            Value = Math.Round(Math.Clamp(lastStyleIntensity, 0, 1) * 100),
            Width = 240, Name = "CinemaStyleIntensity",
        };
        AutomationProperties.SetAutomationId(intensitySlider, intensitySlider.Name);
        var intensityText = new TextBlock
        {
            Text = $"{Math.Round(intensitySlider.Value):0}%", FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
        };
        intensitySlider.ValueChanged += (_, args) => intensityText.Text = $"{Math.Round(args.NewValue):0}%";
        var intensityRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        intensityRow.Children.Add(new TextBlock
        {
            Text = Loc.T("SE_StyleIntensity"), VerticalAlignment = VerticalAlignment.Center,
        });
        intensityRow.Children.Add(intensitySlider);
        intensityRow.Children.Add(intensityText);

        var body = new StackPanel { Spacing = 10, MinWidth = 420 };
        body.Children.Add(new TextBlock
        {
            Text = Loc.T("SE_StyleIntro"), FontSize = 12, Opacity = .72, TextWrapping = TextWrapping.Wrap,
        });
        body.Children.Add(new TextBlock
        {
            Text = Loc.F("SE_StyleWindow", start, end - 1), FontSize = 12, TextWrapping = TextWrapping.Wrap,
        });
        body.Children.Add(presetBox);
        body.Children.Add(letterbox);
        body.Children.Add(barsText);
        body.Children.Add(intensityRow);
        body.Children.Add(new TextBlock
        {
            Text = Loc.T("SE_StyleHintUndo"), FontSize = 11, Opacity = .65, TextWrapping = TextWrapping.Wrap,
        });

        var dialog = new ContentDialog
        {
            Title = Loc.T("SE_StyleTitle"),
            Content = new ScrollViewer
            {
                Content = body, MaxHeight = 520,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            },
            PrimaryButtonText = Loc.T("SE_StyleApply"),
            CloseButtonText = Loc.T("T_Dlg_Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Content.XamlRoot,
        };
        if (await ShowProjectDialogAsync(dialog) != ContentDialogResult.Primary) return;
        if (windowClosed || !ReferenceEquals(document, owner)) return;

        if (presetBox.SelectedItem is not ComboBoxItem { Tag: CinemaStyleBundle bundle })
        {
            SetStatus(Loc.T("SE_Refused"));
            return;
        }

        double intensity = Math.Clamp(intensitySlider.Value / 100.0, 0, 1);
        bool withBars = bar > 0 && letterbox.IsChecked == true;
        ProjectLayerRecord? folder;
        try
        {
            folder = CinemaStyleBundleLibrary.ApplyBundle(owner, bundle, start, end, withBars, intensity);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or ProjectFormatException)
        {
            Report(Loc.T("SE_StyleFailed"), error);
            return;
        }

        // A null folder is the library's refusal: too many layers, a canvas past the pixel budget or
        // a window the timeline cannot hold. The status says so and nothing was written.
        if (folder is null) { SetStatus(Loc.T("SE_Refused")); return; }

        lastStyleBundle = bundle;
        lastStyleIntensity = intensity;
        if (bar > 0) lastStyleLetterbox = withBars;
        SelectEditorLayer(owner, folder.Id);
        ShowTimeline(true); timelinePreview.IsChecked = true; SeekTimeline(timelineFrame); RefreshAll();
        SetStatus(Loc.F("SE_StyleApplied", CinemaStyleBundleLibrary.DisplayName(bundle),
            Math.Round(intensity * 100), start, end - 1));
    }

    /// <summary>
    /// The frame window a style suite dresses: the whole timeline when the project has one, and a
    /// four-second still when it has none yet, so the first suite also leaves the document with a
    /// workable timeline instead of refusing over a window that is one frame long.
    /// </summary>
    private static (int Start, int End) CinemaStyleWindow(EditorDocument owner)
    {
        var timeline = owner.Snapshot.Manifest.Timeline;
        int end = timeline is { DurationFrames: >= 2 }
            ? Math.Min(timeline.DurationFrames, ProjectTimeline.MaxFrames)
            : Math.Clamp(StyleBundleFallbackFrames, 2, ProjectTimeline.MaxFrames);
        return (0, end);
    }

    // --- AE expression quick panel ---

    /// <summary>
    /// Opens the "AE Expression" dialog: the four expression families, the parameters each one takes
    /// and the frame window the bake will own, applied to the selected layer.
    /// </summary>
    private async void OpenAnimationExpressionDialog()
    {
        StopTimelinePlayback();
        if (document is not { } owner) { SetStatus(Loc.T("SE_NeedProject")); return; }
        if (ProjectEditsInFlight || projectDialogDepth > 0) return;
        // Every bake rewrites one property of one layer, so the panel needs a target before it can
        // offer anything; the status names the layers that can carry an expression.
        if (SelectedLayer is not { } target) { SetStatus(Loc.T("SE_ExprNeedLayer")); return; }
        Guid targetId = target.Id;
        string targetName = target.Name;

        int fps = owner.Snapshot.Manifest.Timeline?.FramesPerSecond ?? 30;
        if (fps is < 1 or > 120) fps = 30;
        int defaultSpan = Math.Clamp(fps * 2, 2, MaxExpressionSpanFrames);
        const double minFrequencyHz = AnimationExpressionLibrary.MinFrequencyHz;
        const double maxFrequencyHz = AnimationExpressionLibrary.MaxFrequencyHz;

        var kindBox = new ComboBox
        {
            Header = Loc.T("SE_ExprKind"), Name = "AeExpressionKind",
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetAutomationId(kindBox, kindBox.Name);
        int chosen = 0, ordinal = 0;
        foreach (var kind in Enum.GetValues<ExpressionBake>())
        {
            var entry = new StackPanel { Spacing = 1, Padding = new Thickness(0, 4, 0, 4) };
            entry.Children.Add(new TextBlock
            {
                Text = Loc.T(ExpressionNameKey(kind)), FontSize = 13,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            });
            entry.Children.Add(new TextBlock
            {
                Text = Loc.T(ExpressionHintKey(kind)), FontSize = 11, Opacity = .68,
                TextWrapping = TextWrapping.Wrap,
            });
            kindBox.Items.Add(new ComboBoxItem { Content = entry, Tag = kind });
            if (kind == lastExpressionKind) chosen = ordinal;
            ordinal++;
        }
        kindBox.SelectedIndex = chosen;

        NumberBox Field(StackPanel host, string labelKey, string name, double value,
            double minimum, double maximum, double step)
        {
            var box = new NumberBox
            {
                Header = Loc.T(labelKey), Name = name, Value = value,
                Minimum = minimum, Maximum = maximum, SmallChange = step,
                SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
            };
            AutomationProperties.SetAutomationId(box, name);
            host.Children.Add(box);
            return box;
        }

        // The wobble and swing rates share one legal range, so both fields ask the same question.
        NumberBox Frequency(StackPanel host, string name, double value, double step) =>
            Field(host, "SE_ExprFrequency", name, Math.Clamp(value, minFrequencyHz, maxFrequencyHz),
                minFrequencyHz, maxFrequencyHz, step);

        var wigglePanel = new StackPanel { Spacing = 8 };
        var wiggleFrequency = Frequency(wigglePanel, "AeWiggleFrequency", lastWiggleFrequencyHz, .5);
        var wiggleAmplitude = Field(wigglePanel, "SE_ExprAmplitude", "AeWiggleAmplitude",
            Math.Clamp(lastWiggleAmplitudePx, 1, 2_000), 1, 2_000, 1);

        var bouncePanel = new StackPanel { Spacing = 8, Visibility = Visibility.Collapsed };
        var bounceHeight = Field(bouncePanel, "SE_ExprDropHeight", "AeBounceHeight",
            Math.Clamp(lastBounceHeightPx, 1, AnimationExpressionLibrary.MaxDropHeightPx),
            1, AnimationExpressionLibrary.MaxDropHeightPx, 10);
        var bounceElasticity = Field(bouncePanel, "SE_ExprElasticity", "AeBounceElasticity",
            Math.Round(Math.Clamp(lastBounceElasticity, 0, AnimationExpressionLibrary.MaxElasticity) * 100),
            0, AnimationExpressionLibrary.MaxElasticity * 100, 5);

        var pendulumPanel = new StackPanel { Spacing = 8, Visibility = Visibility.Collapsed };
        var pendulumAngle = Field(pendulumPanel, "SE_ExprAngle", "AePendulumAngle",
            Math.Clamp(lastPendulumAngleDeg, 1, AnimationExpressionLibrary.MaxInitialAngleDeg),
            1, AnimationExpressionLibrary.MaxInitialAngleDeg, 1);
        var pendulumFrequency = Frequency(pendulumPanel, "AePendulumFrequency", lastPendulumFrequencyHz, .1);
        var pendulumDamping = Field(pendulumPanel, "SE_ExprDamping", "AePendulumDamping",
            Math.Clamp(lastPendulumDamping, 0, AnimationExpressionLibrary.MaxDamping),
            0, AnimationExpressionLibrary.MaxDamping, .1);

        var pulsePanel = new StackPanel { Spacing = 8, Visibility = Visibility.Collapsed };
        var pulseBpm = Field(pulsePanel, "SE_ExprBpm", "AePulseBpm",
            Math.Clamp(lastPulseBpm, AnimationExpressionLibrary.MinBpm, AnimationExpressionLibrary.MaxBpm),
            AnimationExpressionLibrary.MinBpm, AnimationExpressionLibrary.MaxBpm, 5);
        var pulseScale = Field(pulsePanel, "SE_ExprPunch", "AePulseScale",
            Math.Round(Math.Clamp(lastPulseScale, 0, AnimationExpressionLibrary.MaxPulseScale) * 100),
            1, AnimationExpressionLibrary.MaxPulseScale * 100, 1);

        var spanPanel = new StackPanel { Spacing = 8 };
        var spanBox = Field(spanPanel, "SE_ExprSpan", "AeExpressionSpan",
            lastExpressionSpanFrames ?? defaultSpan, 2, MaxExpressionSpanFrames, 1);

        var rangeText = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap };
        var hintText = new TextBlock { FontSize = 11, Opacity = .65, TextWrapping = TextWrapping.Wrap };

        ExpressionBake SelectedKind() =>
            kindBox.SelectedItem is ComboBoxItem { Tag: ExpressionBake kind } ? kind : ExpressionBake.Wiggle;

        int SpanFrames() => double.IsNaN(spanBox.Value)
            ? defaultSpan : Math.Clamp((int)Math.Round(spanBox.Value), 2, MaxExpressionSpanFrames);

        (int Start, int End) Window(ExpressionBake kind)
        {
            int span = kind == ExpressionBake.BounceDrop
                ? Math.Clamp(SpanFrames(), 2, AnimationExpressionLibrary.MaxBounceDurationFrames)
                : SpanFrames();
            return ExpressionWindow(timelineFrame, span);
        }

        void UpdateRange()
        {
            var (start, end) = Window(SelectedKind());
            rangeText.Text = Loc.F("SE_ExprRange", start, end);
        }

        void ApplyKind()
        {
            var kind = SelectedKind();
            wigglePanel.Visibility = kind == ExpressionBake.Wiggle ? Visibility.Visible : Visibility.Collapsed;
            bouncePanel.Visibility = kind == ExpressionBake.BounceDrop ? Visibility.Visible : Visibility.Collapsed;
            pendulumPanel.Visibility = kind == ExpressionBake.Pendulum ? Visibility.Visible : Visibility.Collapsed;
            pulsePanel.Visibility = kind == ExpressionBake.BpmPulse ? Visibility.Visible : Visibility.Collapsed;
            // A bounce drop is one fall plus its rebounds, so the library caps its window far below
            // the other three; the length field follows the selected family instead of letting the
            // reader pick a number the bake would have to refuse.
            double maximum = kind == ExpressionBake.BounceDrop
                ? AnimationExpressionLibrary.MaxBounceDurationFrames : MaxExpressionSpanFrames;
            spanBox.Maximum = maximum;
            if (spanBox.Value > maximum) spanBox.Value = maximum;
            hintText.Text = kind == ExpressionBake.Wiggle ? Loc.T("SE_ExprHintWiggle") : Loc.T("SE_ExprHintUndo");
            UpdateRange();
        }

        kindBox.SelectionChanged += (_, _) => ApplyKind();
        spanBox.ValueChanged += (_, _) => UpdateRange();

        var body = new StackPanel { Spacing = 10, MinWidth = 420 };
        body.Children.Add(new TextBlock
        {
            Text = Loc.T("SE_ExprIntro"), FontSize = 12, Opacity = .72, TextWrapping = TextWrapping.Wrap,
        });
        body.Children.Add(new TextBlock
        {
            Text = Loc.F("SE_ExprTarget", targetName), FontSize = 12,
            TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis,
        });
        body.Children.Add(kindBox);
        body.Children.Add(wigglePanel);
        body.Children.Add(bouncePanel);
        body.Children.Add(pendulumPanel);
        body.Children.Add(pulsePanel);
        body.Children.Add(spanPanel);
        body.Children.Add(rangeText);
        body.Children.Add(hintText);
        ApplyKind();

        var dialog = new ContentDialog
        {
            Title = Loc.T("SE_ExprTitle"),
            Content = new ScrollViewer
            {
                Content = body, MaxHeight = 560,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            },
            PrimaryButtonText = Loc.T("SE_ExprApply"),
            CloseButtonText = Loc.T("T_Dlg_Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Content.XamlRoot,
        };
        if (await ShowProjectDialogAsync(dialog) != ContentDialogResult.Primary) return;
        if (windowClosed || !ReferenceEquals(document, owner)) return;

        var family = SelectedKind();
        var (startFrame, endFrame) = Window(family);
        lastExpressionKind = family;
        lastExpressionSpanFrames = SpanFrames();

        double frequency = Number(wiggleFrequency), amplitude = Number(wiggleAmplitude);
        double dropHeight = Number(bounceHeight), elasticity = Number(bounceElasticity) / 100.0;
        double angle = Number(pendulumAngle), swingFrequency = Number(pendulumFrequency);
        double damping = Number(pendulumDamping);
        double bpm = Number(pulseBpm), punch = Number(pulseScale) / 100.0;

        bool baked;
        bool partial = false;
        try
        {
            if (family == ExpressionBake.Wiggle)
            {
                baked = AnimationExpressionLibrary.ApplyWiggle(owner, targetId,
                    AnimationProperty.PositionX, startFrame, endFrame, frequency, amplitude);
                if (baked)
                {
                    // The two axes share the rate and the reach but not the noise, so the layer
                    // wanders instead of sliding along a diagonal; a refusal on the second axis
                    // leaves the first one baked and says exactly that.
                    baked = AnimationExpressionLibrary.ApplyWiggle(owner, targetId,
                        AnimationProperty.PositionY, startFrame, endFrame, frequency, amplitude);
                    partial = !baked;
                }
            }
            else
            {
                baked = family switch
                {
                    ExpressionBake.BounceDrop => AnimationExpressionLibrary.ApplyBounceDrop(owner, targetId,
                        startFrame, endFrame - startFrame, dropHeight, elasticity),
                    ExpressionBake.Pendulum => AnimationExpressionLibrary.ApplyPendulumSwing(owner, targetId,
                        startFrame, endFrame, angle, swingFrequency, damping),
                    _ => AnimationExpressionLibrary.ApplyBpmPulse(owner, targetId,
                        startFrame, endFrame, bpm, punch),
                };
            }
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or ProjectFormatException)
        {
            Report(Loc.T("SE_ExprFailed"), error);
            return;
        }

        // A refused bake is the library declining the layer, the window or the keyframe budget: the
        // document is unchanged and the status line names which of the two answers applies.
        if (!baked) { SetStatus(partial ? Loc.T("SE_ExprPartial") : Loc.T("SE_ExprRefused")); return; }

        lastWiggleFrequencyHz = frequency; lastWiggleAmplitudePx = amplitude;
        lastBounceHeightPx = dropHeight; lastBounceElasticity = elasticity;
        lastPendulumAngleDeg = angle; lastPendulumFrequencyHz = swingFrequency; lastPendulumDamping = damping;
        lastPulseBpm = bpm; lastPulseScale = punch;

        ShowTimeline(true); timelinePreview.IsChecked = true; SeekTimeline(startFrame); RefreshAll();
        SetStatus(Loc.F("SE_ExprApplied", Loc.T(ExpressionNameKey(family)), startFrame, endFrame));
    }

    /// <summary>
    /// The window one expression bakes: <paramref name="span"/> frames from the playhead, moved left
    /// rather than shortened when it would run past the timeline's frame ceiling, so a bake at the
    /// end of a long timeline still owns the number of frames the reader asked for.
    /// </summary>
    private static (int Start, int End) ExpressionWindow(int playhead, int span)
    {
        int length = Math.Clamp(span, 2, MaxExpressionSpanFrames);
        int end = Math.Min(Math.Max(0, playhead) + length, ProjectTimeline.MaxFrames - 1);
        return (Math.Max(0, end - length), end);
    }

    /// <summary>The value of a number box, with a cleared field answered by its own minimum instead of by NaN.</summary>
    private static double Number(NumberBox box) => double.IsNaN(box.Value) ? box.Minimum : box.Value;

    /// <summary>The resource key of an expression family's title.</summary>
    private static string ExpressionNameKey(ExpressionBake kind) => kind switch
    {
        ExpressionBake.Wiggle => "SE_ExprWiggle",
        ExpressionBake.BounceDrop => "SE_ExprBounce",
        ExpressionBake.Pendulum => "SE_ExprPendulum",
        _ => "SE_ExprPulse",
    };

    /// <summary>The resource key of the one-line explanation under an expression family's title.</summary>
    private static string ExpressionHintKey(ExpressionBake kind) => kind switch
    {
        ExpressionBake.Wiggle => "SE_ExprWiggleHint",
        ExpressionBake.BounceDrop => "SE_ExprBounceHint",
        ExpressionBake.Pendulum => "SE_ExprPendulumHint",
        _ => "SE_ExprPulseHint",
    };
}
