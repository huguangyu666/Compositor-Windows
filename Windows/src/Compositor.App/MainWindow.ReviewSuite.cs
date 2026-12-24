using Compositor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.Globalization;

namespace Compositor.App;

/// <summary>
/// The Wave 26 review suite behind three cards in the motion-effects library: the color-vision simulation
/// and WCAG 2.1 contrast audit of <see cref="ColorBlindnessSimulationLibrary"/>, the sharpen / denoise /
/// clarity passes of <see cref="ImageSharpenAndDenoiseLibrary"/> and the director review notes of
/// <see cref="TimelineMarkerAndNoteLibrary"/>.
/// <para>
/// Each handler agrees with its library about who writes. The contrast report, the note list and the
/// simulation preview's own measurements only read the snapshot, so the panel formats the library's verdict
/// instead of recomputing a ratio. A simulation publishes the new layer through one Undo step, an
/// enhancement replaces one layer's asset through one Undo step, and adding or resolving a note commits one
/// step as well, so the status line names the library's own result and a refusal leaves the document, the
/// history and the canvas exactly as they were.
/// </para>
/// <para>
/// All three dialogs follow the app's contract: they stop playback, refuse early with their own status line
/// when the project or the layer stack cannot carry the operation, build plain controls with automation
/// ids, and report a typed failure through <see cref="MainWindow.Report"/> rather than letting an exception
/// reach the dispatcher.
/// </para>
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>The verdict colors the review panels print: green passes, red fails, gray is unmeasured.</summary>
    private static readonly Windows.UI.Color ReviewPassColor = Tokens.Success;
    private static readonly Windows.UI.Color ReviewFailColor = Tokens.Danger;
    private static readonly Windows.UI.Color ReviewMutedColor = Tokens.TextSecondary;

    // ------------------------------------------------------------------ color accessibility

    /// <summary>The deficiency the last color panel was confirmed with, as <see cref="ColorVisionMode"/> spells it.</summary>
    private static string lastColorVisionMode = ColorVisionMode.Protanopia;

    /// <summary>The severity the last color panel was confirmed with, 0 through 1.</summary>
    private static double lastColorVisionSeverity = ColorBlindnessSimulationLibrary.DefaultSeverity;

    /// <summary>
    /// Motion Effects ▸ Color Accessibility…: <see cref="ColorBlindnessSimulationLibrary"/>'s two faces. The
    /// report scores every text layer against the backdrop the canvas really shows — the layers below its
    /// glyphs, per-letter color runs included — and the preview bakes one of the four physiological
    /// simulations over a chosen raster layer as a new ordinary layer. The audit writes nothing; the preview
    /// is one Undo step.
    /// </summary>
    private async void ShowColorAccessibilityDialogAsync()
    {
        StopTimelinePlayback();
        if (document is not { } owner) { SetStatus(Loc.T("RV_ColorNeedProject")); return; }
        if (ProjectEditsInFlight || projectDialogDepth > 0 || windowClosed) return;

        var layers = ReviewSimulationLayers(owner);
        if (layers.Count == 0) { SetStatus(Loc.T("RV_ColorNeedLayer")); return; }

        // The audit is read once, on the snapshot the dialog opens with: the only write this panel makes
        // happens on its primary button, and that closes the panel.
        TextContrastAuditReport audit;
        try { audit = ColorBlindnessSimulationLibrary.AuditTextLayersContrast(owner.Snapshot); }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or ProjectFormatException)
        {
            Report(Loc.T("RV_ColorFailed"), error);
            return;
        }

        Guid preferred = SelectedLayer is { } selected && layers.Any(layer => layer.Id == selected.Id)
            ? selected.Id : layers[0].Id;
        var layerBox = new ComboBox
        {
            Name = "ReviewColorLayer", Header = Loc.T("RV_ColorLayer"), MinWidth = 320,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetAutomationId(layerBox, layerBox.Name);
        int opening = 0;
        for (int at = 0; at < layers.Count; at++)
        {
            layerBox.Items.Add(new ComboBoxItem { Content = layers[at].Name, Tag = layers[at].Id });
            if (layers[at].Id == preferred) opening = at;
        }
        layerBox.SelectedIndex = opening;

        var modeChoices = new RadioButtons
        {
            Name = "ReviewColorMode", Header = Loc.T("RV_ColorModeHeader"),
            ItemsSource = ColorVisionMode.All.Select(mode => Loc.T(ReviewModeKey(mode))).ToArray(),
            SelectedIndex = ReviewColorModeIndex(lastColorVisionMode),
        };
        AutomationProperties.SetAutomationId(modeChoices, modeChoices.Name);
        var modeHint = ReviewNote(ReviewModeHintKey(ColorVisionMode.All[Math.Clamp(modeChoices.SelectedIndex, 0,
            ColorVisionMode.All.Count - 1)]));

        var severitySlider = new Slider
        {
            Name = "ReviewColorSeverity", Minimum = 0, Maximum = 100, StepFrequency = 1, Width = 240,
            Value = Math.Clamp(lastColorVisionSeverity * 100, 0, 100),
        };
        AutomationProperties.SetAutomationId(severitySlider, severitySlider.Name);
        AutomationProperties.SetName(severitySlider, Loc.T("RV_ColorSeverity"));
        var severityReadout = new TextBlock
        {
            Text = Loc.F("RV_ColorSeverityReadout", ReviewNumber(severitySlider.Value)), FontSize = 11,
            MinWidth = 48, VerticalAlignment = VerticalAlignment.Center,
        };
        severitySlider.ValueChanged += (_, _) =>
            severityReadout.Text = Loc.F("RV_ColorSeverityReadout", ReviewNumber(severitySlider.Value));
        var severityRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        severityRow.Children.Add(new TextBlock
        {
            Text = Loc.T("RV_ColorSeverity"), MinWidth = 118, VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        });
        severityRow.Children.Add(severitySlider);
        severityRow.Children.Add(severityReadout);

        var auditSummary = new TextBlock { FontSize = 13, TextWrapping = TextWrapping.Wrap };
        var auditPanel = new StackPanel { Spacing = 10 };
        if (audit.TextLayerCount == 0)
        {
            auditSummary.Text = Loc.T("RV_AuditNoText");
        }
        else
        {
            auditSummary.Text = Loc.F("RV_AuditSummary", audit.TextLayerCount, audit.PassCount, audit.FailCount,
                ReviewRatio(audit.MinimumRatio));
            foreach (var finding in audit.Findings) auditPanel.Children.Add(ReviewContrastRow(finding));
        }

        var body = new StackPanel { Spacing = 10, MinWidth = 500 };
        body.Children.Add(ReviewNote("RV_ColorIntro"));
        body.Children.Add(ReviewCaption("RV_ColorSimSection"));
        body.Children.Add(layerBox);
        body.Children.Add(ReviewNote("RV_ColorLayerHint"));
        body.Children.Add(modeChoices);
        body.Children.Add(modeHint);
        body.Children.Add(severityRow);
        body.Children.Add(ReviewNote("RV_ColorSeverityHint"));
        body.Children.Add(ReviewNote("RV_ColorSimHintUndo"));
        body.Children.Add(ReviewCaption("RV_AuditSection"));
        body.Children.Add(auditSummary);
        body.Children.Add(new ScrollViewer
        {
            Content = auditPanel, MaxHeight = 280,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        });
        body.Children.Add(ReviewNote("RV_AuditFallbackHint"));
        body.Children.Add(ReviewNote("RV_AuditHintReadOnly"));

        var dialog = new ContentDialog
        {
            Title = Loc.T("RV_ColorTitle"),
            Content = new ScrollViewer
            {
                Content = body, MaxHeight = 680,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            },
            PrimaryButtonText = Loc.T("RV_ColorApply"),
            CloseButtonText = Loc.T("T_Dlg_Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Content.XamlRoot,
        };

        string ChosenMode() => ColorVisionMode.All[Math.Clamp(modeChoices.SelectedIndex, 0,
            ColorVisionMode.All.Count - 1)];

        // The picker already holds the remembered deficiency, and a change handler would not fire for it:
        // showing it once keeps the hint off the panel's own opening default.
        modeHint.Text = Loc.T(ReviewModeHintKey(ChosenMode()));
        modeChoices.SelectionChanged += (_, _) =>
        {
            if (modeChoices.SelectedIndex >= 0) modeHint.Text = Loc.T(ReviewModeHintKey(ChosenMode()));
        };

        if (await ShowProjectDialogAsync(dialog) != ContentDialogResult.Primary) return;
        if (windowClosed || !ReferenceEquals(document, owner)) return;

        if (layerBox.SelectedItem is not ComboBoxItem { Tag: Guid source })
        { SetStatus(Loc.T("RV_ColorNeedTarget")); return; }

        string mode = ChosenMode();
        double severity = Math.Clamp(double.IsNaN(severitySlider.Value)
            ? lastColorVisionSeverity : severitySlider.Value / 100, ColorBlindnessSimulationLibrary.MinimumSeverity,
            ColorBlindnessSimulationLibrary.MaximumSeverity);
        ColorVisionPreviewResult? preview;
        try { preview = ColorBlindnessSimulationLibrary.CreateSimulationPreviewLayer(owner, source, mode, severity); }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or ProjectFormatException)
        {
            Report(Loc.T("RV_ColorFailed"), error);
            return;
        }

        // A null result is the library's refusal: the layer stopped being a stored raster, or the layer or
        // pixel budget is full, and nothing was written.
        if (preview is null) { SetStatus(Loc.T("RV_ColorRefused")); return; }

        lastColorVisionMode = preview.Mode;
        lastColorVisionSeverity = preview.Severity;
        // The preview is already a committed history step, so a full refresh is what keeps the canvas and the
        // layer panel honest about the layer it added.
        SelectEditorLayer(owner, preview.LayerId);
        RefreshAll();
        SetStatus(Loc.F("RV_ColorApplied", ReviewLayerName(owner, preview.SourceLayerId),
            Loc.T(ReviewModeKey(preview.Mode)), ReviewNumber(preview.Severity * 100), preview.LayerName));
    }

    /// <summary>
    /// The layers a color-vision preview can be baked over: the gate
    /// <see cref="ColorBlindnessSimulationLibrary.CreateSimulationPreviewLayer"/> applies itself — an ordinary
    /// layer, not a folder or an adjustment, whose pixels the snapshot holds. Top of the stack first, the
    /// order the layer panel shows.
    /// </summary>
    private static List<ProjectLayerRecord> ReviewSimulationLayers(EditorDocument owner)
    {
        var layers = owner.Snapshot.Manifest.Layers
            .Where(layer => !layer.IsGroupOrFalse && layer.Adjustment is null
                && owner.Snapshot.Images.ContainsKey(layer.Id))
            .ToList();
        layers.Reverse();
        return layers;
    }

    /// <summary>The picker index of a deficiency the library spells, 0 when the remembered name is no longer one.</summary>
    private static int ReviewColorModeIndex(string mode)
    {
        for (int index = 0; index < ColorVisionMode.All.Count; index++)
            if (string.Equals(ColorVisionMode.All[index], mode, StringComparison.OrdinalIgnoreCase)) return index;
        return 0;
    }

    /// <summary>The resource key naming one deficiency in the picker, the hint and the status line.</summary>
    private static string ReviewModeKey(string mode) => mode switch
    {
        ColorVisionMode.Deuteranopia => "RV_ModeDeuteranopia",
        ColorVisionMode.Tritanopia => "RV_ModeTritanopia",
        ColorVisionMode.Achromatopsia => "RV_ModeAchromatopsia",
        _ => "RV_ModeProtanopia",
    };

    /// <summary>The deficiency's one-line description; that is the picker's name key plus "Hint".</summary>
    private static string ReviewModeHintKey(string mode) => ReviewModeKey(mode) + "Hint";

    /// <summary>
    /// One text layer of the contrast report: a swatch of the backdrop that was really scored, the layer and
    /// its copy, the measurement the library took, and the level it reached against its own requirement.
    /// </summary>
    private static FrameworkElement ReviewContrastRow(TextLayerContrastFinding finding)
    {
        var row = new Grid { ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var swatch = new Border
        {
            Width = 24, Height = 24, CornerRadius = new CornerRadius(4),
            VerticalAlignment = VerticalAlignment.Top,
            Background = new SolidColorBrush(ReviewColor(finding.Background)),
            BorderThickness = new Thickness(1),
            BorderBrush = Tokens.Brush(Tokens.BorderSubtle),
        };
        Grid.SetColumn(swatch, 0);

        var text = new StackPanel { Spacing = 2 };
        text.Children.Add(new TextBlock
        {
            Text = finding.LayerName, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        if (finding.Content.Length > 0)
        {
            text.Children.Add(new TextBlock
            {
                Text = Loc.F("RV_AuditContent", ReviewSnippet(finding.Content)), FontSize = 11, Opacity = .7,
                TextWrapping = TextWrapping.Wrap, MaxLines = 2,
            });
        }
        text.Children.Add(new TextBlock
        {
            Text = ReviewFindingDetails(finding), FontSize = 11, Opacity = .85,
            TextWrapping = TextWrapping.Wrap,
        });
        text.Children.Add(new TextBlock
        {
            Text = Loc.F("RV_AuditColors", ReviewHex(finding.Foreground), ReviewHex(finding.Background)),
            FontSize = 11, Opacity = .6,
        });
        Grid.SetColumn(text, 1);

        var level = new TextBlock
        {
            Text = Loc.T(ReviewLevelKey(finding.RequirementLevel)), FontSize = 11,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Top,
            Foreground = new SolidColorBrush(finding.PassesRequirement ? ReviewPassColor : ReviewFailColor),
        };
        Grid.SetColumn(level, 2);

        row.Children.Add(swatch);
        row.Children.Add(text);
        row.Children.Add(level);
        return row;
    }

    /// <summary>
    /// One finding's numbers, in the order a review sheet reads them: the size in points, whether the face is
    /// bold, whether that size counts as WCAG large text, whether the layer is hidden, the exact ratio, and
    /// whether the backdrop was measured or is the fallback plate.
    /// </summary>
    private static string ReviewFindingDetails(TextLayerContrastFinding finding)
    {
        var parts = new List<string> { Loc.F("RV_AuditSize", ReviewNumber(finding.FontSizePoints)) };
        if (finding.IsBold) parts.Add(Loc.T("RV_AuditBold"));
        if (finding.IsLargeText) parts.Add(Loc.T("RV_AuditLarge"));
        if (!finding.IsVisible) parts.Add(Loc.T("RV_AuditHidden"));
        parts.Add(Loc.F("RV_AuditRatio", ReviewRatio(finding.Contrast.Ratio)));
        parts.Add(Loc.T(finding.HasMeasuredBackdrop ? "RV_AuditBackdrop" : "RV_AuditFallback"));
        return string.Join(" · ", parts);
    }

    /// <summary>The resource key spelling one WCAG level the library reports: <c>AAA</c>, <c>AA</c> or <c>Fail</c>.</summary>
    private static string ReviewLevelKey(string level) => level switch
    {
        "AAA" => "RV_LevelAAA",
        "AA" => "RV_LevelAA",
        _ => "RV_LevelFail",
    };

    // ------------------------------------------------------------------ image enhancement

    /// <summary>
    /// The dials one enhancement mode was last confirmed with, so reopening a mode starts where that mode was
    /// left rather than at the mode the panel happened to open on.
    /// </summary>
    private sealed record ReviewEnhanceDials(double Amount, int Radius, int Threshold);

    /// <summary>
    /// The remembered dials of each of the three modes, keyed by the library's own mode token. Denoising reads
    /// none of them, but it keeps its own row so switching back and forth never rewrites another mode's values.
    /// </summary>
    private static readonly Dictionary<string, ReviewEnhanceDials> lastEnhanceDials = new(StringComparer.Ordinal)
    {
        [ImageSharpenAndDenoiseLibrary.UnsharpMode] = new ReviewEnhanceDials(
            ImageSharpenAndDenoiseLibrary.DefaultAmount, ImageSharpenAndDenoiseLibrary.DefaultUnsharpRadiusPx,
            ImageSharpenAndDenoiseLibrary.DefaultThreshold),
        [ImageSharpenAndDenoiseLibrary.DenoiseMode] = new ReviewEnhanceDials(
            ImageSharpenAndDenoiseLibrary.DefaultAmount, ImageSharpenAndDenoiseLibrary.DefaultUnsharpRadiusPx,
            ImageSharpenAndDenoiseLibrary.DefaultThreshold),
        [ImageSharpenAndDenoiseLibrary.ClarityMode] = new ReviewEnhanceDials(
            ImageSharpenAndDenoiseLibrary.DefaultStrength, ImageSharpenAndDenoiseLibrary.DefaultClarityRadiusPx,
            ImageSharpenAndDenoiseLibrary.DefaultThreshold),
    };

    /// <summary>The mode the last enhancement panel was confirmed with, as the library spells it.</summary>
    private static string lastEnhanceMode = ImageSharpenAndDenoiseLibrary.UnsharpMode;

    /// <summary>
    /// Motion Effects ▸ Sharpen &amp; Denoise…: <see cref="ImageSharpenAndDenoiseLibrary"/>'s three passes over
    /// the pixels of one raster layer. The dialog picks the layer, the mode and — for the two modes that read
    /// one — the amount, the radius and the threshold; the library reads the stored pixels, runs the filter and
    /// publishes the result as that layer's new asset on exactly one Undo step, so no placement, mask, effect or
    /// keyframe moves and nothing here filters a pixel itself.
    /// </summary>
    private async void ShowImageEnhanceDialogAsync()
    {
        StopTimelinePlayback();
        if (document is not { } owner) { SetStatus(Loc.T("RV_EnhanceNeedProject")); return; }
        if (ProjectEditsInFlight || projectDialogDepth > 0 || windowClosed) return;

        var layers = ReviewEnhanceLayers(owner);
        if (layers.Count == 0) { SetStatus(Loc.T("RV_EnhanceNeedLayer")); return; }

        Guid preferred = SelectedLayer is { } selected && layers.Any(layer => layer.Id == selected.Id)
            ? selected.Id : layers[0].Id;
        var layerBox = new ComboBox
        {
            Name = "ReviewEnhanceLayer", Header = Loc.T("RV_EnhanceLayer"), MinWidth = 320,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetAutomationId(layerBox, layerBox.Name);
        int opening = 0;
        for (int at = 0; at < layers.Count; at++)
        {
            layerBox.Items.Add(new ComboBoxItem { Content = layers[at].Name, Tag = layers[at].Id });
            if (layers[at].Id == preferred) opening = at;
        }
        layerBox.SelectedIndex = opening;

        int openingIndex = ReviewEnhanceIndex(lastEnhanceMode);
        var modeChoices = new RadioButtons
        {
            Name = "ReviewEnhanceMode", Header = Loc.T("RV_EnhanceModeHeader"),
            ItemsSource = ImageSharpenAndDenoiseLibrary.Modes
                .Select(mode => Loc.T(ReviewEnhanceKey(mode))).ToArray(),
            SelectedIndex = openingIndex,
        };
        AutomationProperties.SetAutomationId(modeChoices, modeChoices.Name);
        var modeHint = ReviewNote(ReviewEnhanceHintKey(ImageSharpenAndDenoiseLibrary.Modes[openingIndex]));

        string openingMode = ImageSharpenAndDenoiseLibrary.Modes[openingIndex];
        var openingDials = ReviewDials(openingMode);

        var amountLabel = new TextBlock
        {
            Text = Loc.T(ReviewAmountLabelKey(openingMode)), MinWidth = 118,
            VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap,
        };
        var amountSlider = new Slider
        {
            Name = "ReviewEnhanceAmount", Minimum = ImageSharpenAndDenoiseLibrary.MinAmount,
            Maximum = ReviewAmountMaximum(openingMode), StepFrequency = .05, Width = 240,
            Value = Math.Clamp(openingDials.Amount, ImageSharpenAndDenoiseLibrary.MinAmount,
                ReviewAmountMaximum(openingMode)),
        };
        AutomationProperties.SetAutomationId(amountSlider, amountSlider.Name);
        AutomationProperties.SetName(amountSlider, Loc.T(ReviewAmountLabelKey(openingMode)));
        var amountReadout = new TextBlock
        {
            Text = Loc.F("RV_EnhanceAmountReadout", ReviewNumber(amountSlider.Value)), FontSize = 11,
            MinWidth = 48, VerticalAlignment = VerticalAlignment.Center,
        };
        amountSlider.ValueChanged += (_, _) =>
            amountReadout.Text = Loc.F("RV_EnhanceAmountReadout", ReviewNumber(amountSlider.Value));
        var amountRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        amountRow.Children.Add(amountLabel);
        amountRow.Children.Add(amountSlider);
        amountRow.Children.Add(amountReadout);

        var radiusSlider = new Slider
        {
            Name = "ReviewEnhanceRadius", Minimum = ImageSharpenAndDenoiseLibrary.MinRadiusPx,
            Maximum = ImageSharpenAndDenoiseLibrary.MaxRadiusPx, StepFrequency = 1, Width = 240,
            Value = Math.Clamp(openingDials.Radius, ImageSharpenAndDenoiseLibrary.MinRadiusPx,
                ImageSharpenAndDenoiseLibrary.MaxRadiusPx),
        };
        AutomationProperties.SetAutomationId(radiusSlider, radiusSlider.Name);
        AutomationProperties.SetName(radiusSlider, Loc.T("RV_EnhanceRadius"));
        var radiusReadout = new TextBlock
        {
            Text = Loc.F("RV_EnhanceRadiusReadout", ReviewRadius(radiusSlider)), FontSize = 11, MinWidth = 48,
            VerticalAlignment = VerticalAlignment.Center,
        };
        radiusSlider.ValueChanged += (_, _) =>
            radiusReadout.Text = Loc.F("RV_EnhanceRadiusReadout", ReviewRadius(radiusSlider));
        var radiusRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        radiusRow.Children.Add(new TextBlock
        {
            Text = Loc.T("RV_EnhanceRadius"), MinWidth = 118, VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        });
        radiusRow.Children.Add(radiusSlider);
        radiusRow.Children.Add(radiusReadout);

        var thresholdSlider = new Slider
        {
            Name = "ReviewEnhanceThreshold", Minimum = ImageSharpenAndDenoiseLibrary.MinThreshold,
            Maximum = ImageSharpenAndDenoiseLibrary.MaxThreshold, StepFrequency = 1, Width = 240,
            Value = Math.Clamp(openingDials.Threshold, ImageSharpenAndDenoiseLibrary.MinThreshold,
                ImageSharpenAndDenoiseLibrary.MaxThreshold),
        };
        AutomationProperties.SetAutomationId(thresholdSlider, thresholdSlider.Name);
        AutomationProperties.SetName(thresholdSlider, Loc.T("RV_EnhanceThreshold"));
        var thresholdReadout = new TextBlock
        {
            Text = Loc.F("RV_EnhanceThresholdReadout", ReviewLevel(thresholdSlider)), FontSize = 11,
            MinWidth = 64, VerticalAlignment = VerticalAlignment.Center,
        };
        thresholdSlider.ValueChanged += (_, _) =>
            thresholdReadout.Text = Loc.F("RV_EnhanceThresholdReadout", ReviewLevel(thresholdSlider));
        var thresholdRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        thresholdRow.Children.Add(new TextBlock
        {
            Text = Loc.T("RV_EnhanceThreshold"), MinWidth = 118, VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        });
        thresholdRow.Children.Add(thresholdSlider);
        thresholdRow.Children.Add(thresholdReadout);

        var noDialsNote = ReviewNote("RV_EnhanceNoDials");

        var body = new StackPanel { Spacing = 10, MinWidth = 500 };
        body.Children.Add(ReviewNote("RV_EnhanceIntro"));
        body.Children.Add(layerBox);
        body.Children.Add(ReviewNote("RV_EnhanceLayerHint"));
        body.Children.Add(modeChoices);
        body.Children.Add(modeHint);
        body.Children.Add(amountRow);
        body.Children.Add(ReviewNote("RV_EnhanceAmountHint"));
        body.Children.Add(radiusRow);
        body.Children.Add(ReviewNote("RV_EnhanceRadiusHint"));
        body.Children.Add(thresholdRow);
        body.Children.Add(ReviewNote("RV_EnhanceThresholdHint"));
        body.Children.Add(noDialsNote);
        body.Children.Add(ReviewNote("RV_EnhanceHintUndo"));

        var dialog = new ContentDialog
        {
            Title = Loc.T("RV_EnhanceTitle"),
            Content = new ScrollViewer
            {
                Content = body, MaxHeight = 680,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            },
            PrimaryButtonText = Loc.T("RV_EnhanceApply"),
            CloseButtonText = Loc.T("T_Dlg_Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Content.XamlRoot,
        };

        string ChosenMode() => ImageSharpenAndDenoiseLibrary.Modes[Math.Clamp(modeChoices.SelectedIndex, 0,
            ImageSharpenAndDenoiseLibrary.Modes.Count - 1)];

        // The mode whose dials the three sliders are currently showing: switching away keeps the values the user
        // has just tuned instead of falling back to whatever that mode was last confirmed with.
        string shownMode = openingMode;

        // Only the dials the chosen mode really reads stay on screen: denoising is a fixed three-by-three
        // median, and clarity has no detail threshold. The amount label follows the library's own vocabulary —
        // strength for clarity, amount for an unsharp mask.
        void ShowMode(string mode)
        {
            if (!string.Equals(shownMode, mode, StringComparison.Ordinal))
            {
                lastEnhanceDials[shownMode] = new ReviewEnhanceDials(
                    ReviewSliderValue(amountSlider, ReviewDials(shownMode).Amount), ReviewRadius(radiusSlider),
                    ReviewLevel(thresholdSlider));
                shownMode = mode;
            }
            bool sharpens = mode != ImageSharpenAndDenoiseLibrary.DenoiseMode;
            bool usesThreshold = mode == ImageSharpenAndDenoiseLibrary.UnsharpMode;
            var dials = ReviewDials(mode);
            amountSlider.Maximum = ReviewAmountMaximum(mode);
            amountSlider.Value = Math.Clamp(dials.Amount, ImageSharpenAndDenoiseLibrary.MinAmount,
                ReviewAmountMaximum(mode));
            radiusSlider.Value = Math.Clamp(dials.Radius, ImageSharpenAndDenoiseLibrary.MinRadiusPx,
                ImageSharpenAndDenoiseLibrary.MaxRadiusPx);
            thresholdSlider.Value = Math.Clamp(dials.Threshold, ImageSharpenAndDenoiseLibrary.MinThreshold,
                ImageSharpenAndDenoiseLibrary.MaxThreshold);
            amountLabel.Text = Loc.T(ReviewAmountLabelKey(mode));
            AutomationProperties.SetName(amountSlider, amountLabel.Text);
            amountRow.Visibility = sharpens ? Visibility.Visible : Visibility.Collapsed;
            radiusRow.Visibility = sharpens ? Visibility.Visible : Visibility.Collapsed;
            thresholdRow.Visibility = usesThreshold ? Visibility.Visible : Visibility.Collapsed;
            noDialsNote.Visibility = sharpens ? Visibility.Collapsed : Visibility.Visible;
            modeHint.Text = Loc.T(ReviewEnhanceHintKey(mode));
        }

        // The picker already holds the remembered mode, and a change handler would not fire for it: showing it
        // once keeps the dials and the hint off the panel's own opening defaults.
        ShowMode(ChosenMode());
        modeChoices.SelectionChanged += (_, _) =>
        {
            if (modeChoices.SelectedIndex >= 0) ShowMode(ChosenMode());
        };

        if (await ShowProjectDialogAsync(dialog) != ContentDialogResult.Primary) return;
        if (windowClosed || !ReferenceEquals(document, owner)) return;

        if (layerBox.SelectedItem is not ComboBoxItem { Tag: Guid target })
        { SetStatus(Loc.T("RV_EnhanceNeedTarget")); return; }

        string chosen = ChosenMode();
        double amount = ReviewSliderValue(amountSlider, ReviewDials(chosen).Amount);
        int radius = ReviewRadius(radiusSlider);
        int threshold = ReviewLevel(thresholdSlider);
        ImageEnhancementLayerResult? enhanced;
        try
        {
            // Denoising reads no dials, so the call that names none is the honest one for it: a slider left on
            // a value another mode wrote can never leak into a median that has no dial for it.
            enhanced = chosen == ImageSharpenAndDenoiseLibrary.DenoiseMode
                ? ImageSharpenAndDenoiseLibrary.ApplyEnhancementToLayer(owner, target, chosen)
                : ImageSharpenAndDenoiseLibrary.ApplyEnhancementToLayer(owner, target, chosen, amount, radius,
                    threshold);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or ProjectFormatException)
        {
            Report(Loc.T("RV_EnhanceFailed"), error);
            return;
        }

        // A null result is the library's refusal: the layer stopped being an editable raster — it was locked,
        // retyped or removed while the dialog was open — and nothing was written.
        if (enhanced is null) { SetStatus(Loc.T("RV_EnhanceRefused")); return; }
        // A pass that would leave every byte where it was publishes no history step at all.
        if (!enhanced.Changed) { SetStatus(Loc.T("RV_EnhanceNoChange")); return; }

        lastEnhanceMode = enhanced.Mode;
        lastEnhanceDials[enhanced.Mode] = new ReviewEnhanceDials(amount, radius, threshold);
        // The asset is already replaced through a committed history step, so a full refresh is what keeps the
        // canvas and the layer thumbnail honest about the pixels it rewrote.
        RefreshAll();
        SetStatus(Loc.F("RV_EnhanceApplied", ReviewLayerName(owner, target),
            Loc.T(ReviewEnhanceKey(enhanced.Mode)), enhanced.ChangedPixels, enhanced.TotalPixels,
            ReviewPercent(enhanced.ChangedShare)));
    }

    /// <summary>
    /// The layers an enhancement can rewrite: the gate
    /// <see cref="ImageSharpenAndDenoiseLibrary.ApplyEnhancementToLayer"/> applies itself — an ordinary raster
    /// layer with stored pixels, not a folder, an adjustment, live text, a shape or a web scene, and unlocked
    /// against pixel and transparency edits, so the picker never offers a layer the library would refuse. Top
    /// of the stack first, the order the layer panel shows.
    /// </summary>
    private static List<ProjectLayerRecord> ReviewEnhanceLayers(EditorDocument owner)
    {
        var layers = owner.Snapshot.Manifest.Layers
            .Where(layer => !layer.IsGroupOrFalse && layer.Adjustment is null && layer.Text is null
                && layer.Shape is null && layer.WebScene is null && layer.ImageFile is not null
                && owner.Snapshot.Images.ContainsKey(layer.Id)
                && owner.CanEditLayer(layer.Id, LayerLocks.Pixels | LayerLocks.Transparency))
            .ToList();
        layers.Reverse();
        return layers;
    }

    /// <summary>The remembered dials of one mode, or the unsharp mask's when the token is not one the library names.</summary>
    private static ReviewEnhanceDials ReviewDials(string mode) =>
        lastEnhanceDials.TryGetValue(mode, out var dials) && dials is not null
            ? dials : lastEnhanceDials[ImageSharpenAndDenoiseLibrary.UnsharpMode];

    /// <summary>The widest amount one mode accepts: the library publishes 5 for unsharp and 3 for clarity.</summary>
    private static double ReviewAmountMaximum(string mode) => mode == ImageSharpenAndDenoiseLibrary.ClarityMode
        ? ImageSharpenAndDenoiseLibrary.MaxStrength : ImageSharpenAndDenoiseLibrary.MaxAmount;

    /// <summary>The picker index of a mode the library spells, 0 when the remembered token is no longer one.</summary>
    private static int ReviewEnhanceIndex(string mode)
    {
        for (int index = 0; index < ImageSharpenAndDenoiseLibrary.Modes.Count; index++)
            if (string.Equals(ImageSharpenAndDenoiseLibrary.Modes[index], mode, StringComparison.OrdinalIgnoreCase))
                return index;
        return 0;
    }

    /// <summary>The resource key naming one enhancement in the picker, the hint and the status line.</summary>
    private static string ReviewEnhanceKey(string mode) => mode switch
    {
        ImageSharpenAndDenoiseLibrary.DenoiseMode => "RV_EnhanceDenoise",
        ImageSharpenAndDenoiseLibrary.ClarityMode => "RV_EnhanceClarity",
        _ => "RV_EnhanceUnsharp",
    };

    /// <summary>The enhancement's one-line description; that is the picker's name key plus "Hint".</summary>
    private static string ReviewEnhanceHintKey(string mode) => ReviewEnhanceKey(mode) + "Hint";

    /// <summary>The amount row's label: the library calls an unsharp mask's dial an amount and clarity's a strength.</summary>
    private static string ReviewAmountLabelKey(string mode) => mode == ImageSharpenAndDenoiseLibrary.ClarityMode
        ? "RV_EnhanceStrength" : "RV_EnhanceAmount";

    // ------------------------------------------------------------------ director notes

    /// <summary>The category the last notes panel was confirmed with, as the library spells it.</summary>
    private static string lastNoteCategory = TimelineMarkerAndNoteLibrary.ReviewCategory;

    /// <summary>
    /// Motion Effects ▸ Director Notes…: <see cref="TimelineMarkerAndNoteLibrary"/>'s structured review
    /// annotations. The panel lists the notes a project holds, jumps the playhead to one, flips one between
    /// open and resolved, adds the next note on the playhead's frame, and copies the whole list out as the CSV
    /// cut sheet or the Markdown review sheet. A jump only moves the playhead; a note and its status change are
    /// each one Undo step, and the hidden marker layer is the library's, never the panel's.
    /// </summary>
    private async void ShowTimelineNotesDialogAsync()
    {
        StopTimelinePlayback();
        if (document is not { } owner) { SetStatus(Loc.T("RV_NotesNeedProject")); return; }
        if (ProjectEditsInFlight || projectDialogDepth > 0 || windowClosed) return;

        // A review sheet reads a frame as a timecode, so the panel needs the project's rate even when the note
        // it is writing is the first one the project has ever held.
        int frameRate = ReviewFrameRate(owner);
        int openingFrame = Math.Clamp(timelineFrame, 0, ProjectTimeline.MaxFrames);

        var summaryText = new TextBlock { FontSize = 12, Opacity = .72, TextWrapping = TextWrapping.Wrap };
        var notesPanel = new StackPanel { Spacing = 8 };
        var readout = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap };

        var frameBox = new NumberBox
        {
            Name = "ReviewNotesFrame", Header = Loc.T("RV_NotesFrame"), Value = openingFrame, Minimum = 0,
            Maximum = ProjectTimeline.MaxFrames, SmallChange = 1,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
            HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 180,
        };
        AutomationProperties.SetAutomationId(frameBox, frameBox.Name);

        var categoryBox = new ComboBox
        {
            Name = "ReviewNotesCategory", Header = Loc.T("RV_NotesCategory"), MinWidth = 220,
        };
        AutomationProperties.SetAutomationId(categoryBox, categoryBox.Name);
        int openingCategory = 0;
        for (int at = 0; at < TimelineMarkerAndNoteLibrary.Categories.Count; at++)
        {
            string category = TimelineMarkerAndNoteLibrary.Categories[at];
            categoryBox.Items.Add(new ComboBoxItem { Content = Loc.T(ReviewNoteCategoryKey(category)), Tag = category });
            if (string.Equals(category, lastNoteCategory, StringComparison.OrdinalIgnoreCase)) openingCategory = at;
        }
        categoryBox.SelectedIndex = openingCategory;

        var titleBox = new TextBox
        {
            Name = "ReviewNotesTitle", Header = Loc.T("RV_NotesTitleField"),
            PlaceholderText = Loc.T("RV_NotesTitlePlaceholder"),
            MaxLength = TimelineMarkerAndNoteLibrary.MaxTitleLength,
        };
        AutomationProperties.SetAutomationId(titleBox, titleBox.Name);

        var bodyBox = new TextBox
        {
            Name = "ReviewNotesBody", Header = Loc.T("RV_NotesBody"),
            PlaceholderText = Loc.T("RV_NotesBodyPlaceholder"), AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap, Height = 84,
            MaxLength = TimelineMarkerAndNoteLibrary.MaxBodyLength,
        };
        AutomationProperties.SetAutomationId(bodyBox, bodyBox.Name);

        var ownerBox = new TextBox
        {
            Name = "ReviewNotesOwner", Header = Loc.T("RV_NotesOwnerField"),
            PlaceholderText = Loc.T("RV_NotesOwnerPlaceholder"),
            MaxLength = TimelineMarkerAndNoteLibrary.MaxOwnerLength,
        };
        AutomationProperties.SetAutomationId(ownerBox, ownerBox.Name);

        var addButton = new Button
        {
            Name = "ReviewNotesAdd", Content = Loc.T("RV_NotesAdd"), Padding = new Thickness(12, 6, 12, 6),
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        AutomationProperties.SetAutomationId(addButton, addButton.Name);
        AutomationProperties.SetName(addButton, Loc.T("RV_NotesAdd"));

        var copyCsv = new Button
        {
            Name = "ReviewNotesCsv", Content = Loc.T("RV_NotesCopyCsv"), Padding = new Thickness(12, 6, 12, 6),
        };
        AutomationProperties.SetAutomationId(copyCsv, copyCsv.Name);
        AutomationProperties.SetName(copyCsv, Loc.T("RV_NotesCopyCsv"));
        var copyMarkdown = new Button
        {
            Name = "ReviewNotesMarkdown", Content = Loc.T("RV_NotesCopyMarkdown"),
            Padding = new Thickness(12, 6, 12, 6),
        };
        AutomationProperties.SetAutomationId(copyMarkdown, copyMarkdown.Name);
        AutomationProperties.SetName(copyMarkdown, Loc.T("RV_NotesCopyMarkdown"));
        var exportRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        exportRow.Children.Add(copyCsv);
        exportRow.Children.Add(copyMarkdown);

        var body = new StackPanel { Spacing = 10, MinWidth = 500 };
        body.Children.Add(ReviewNote("RV_NotesIntro"));
        body.Children.Add(summaryText);
        body.Children.Add(new ScrollViewer
        {
            Content = notesPanel, MaxHeight = 280,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        });
        body.Children.Add(ReviewCaption("RV_NotesExport"));
        body.Children.Add(exportRow);
        body.Children.Add(ReviewNote("RV_NotesExportHint"));
        body.Children.Add(ReviewCaption("RV_NotesNewSection"));
        body.Children.Add(frameBox);
        body.Children.Add(ReviewNote("RV_NotesFrameHint"));
        body.Children.Add(categoryBox);
        body.Children.Add(titleBox);
        body.Children.Add(bodyBox);
        body.Children.Add(ownerBox);
        body.Children.Add(addButton);
        body.Children.Add(ReviewNote("RV_NotesHintUndo"));
        body.Children.Add(readout);

        var dialog = new ContentDialog
        {
            Title = Loc.T("RV_NotesTitle"),
            Content = new ScrollViewer
            {
                Content = body, MaxHeight = 720,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            },
            CloseButtonText = Loc.T("RV_NotesClose"),
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = Content.XamlRoot,
        };

        // The frame the note form is about, clamped to the range the library validates.
        int ChosenFrame() => Math.Clamp(double.IsNaN(frameBox.Value) ? openingFrame
            : (int)Math.Round(frameBox.Value, MidpointRounding.AwayFromZero), 0, ProjectTimeline.MaxFrames);

        // Moves the playhead to a note's frame. Only the playhead moves: no key, clip or asset is touched, so a
        // review pass can read every note without writing a history step.
        void JumpTo(int frame)
        {
            if (Timeline is null) { readout.Text = Loc.T("RV_NotesNoTimeline"); SetStatus(readout.Text); return; }
            ShowTimeline(true); timelinePreview.IsChecked = true; SeekTimeline(frame);
            frameBox.Value = Math.Clamp(frame, 0, ProjectTimeline.MaxFrames);
            readout.Text = Loc.F("RV_NotesJumped", frame);
            SetStatus(readout.Text);
        }

        // Flips one note's status. The library adds a step only when the status really changes, and a note that
        // has left the store is reported as a refusal rather than as a write.
        void Resolve(TimelineNoteItem note, bool resolved)
        {
            if (!ReferenceEquals(document, owner)) return;
            bool changed;
            try { changed = TimelineMarkerAndNoteLibrary.ResolveNote(owner, note.Id, resolved); }
            catch (InvalidOperationException)
            {
                readout.Text = Loc.T("RV_NotesRefused"); SetStatus(readout.Text); return;
            }
            catch (Exception error) when (error is ArgumentException or ProjectFormatException)
            {
                Report(Loc.T("RV_NotesFailed"), error); return;
            }

            if (!changed) { readout.Text = Loc.T("RV_NotesFailed"); SetStatus(readout.Text); return; }
            RefreshAll();
            Refresh();
            readout.Text = Loc.F(resolved ? "RV_NotesResolved" : "RV_NotesReopened", note.Title);
            SetStatus(readout.Text);
        }

        // One note: its status, the frame and timecode it hangs on, its category, its longer direction and its
        // assignee, then the two actions that do not rewrite it.
        FrameworkElement NoteRow(TimelineNoteItem note)
        {
            var row = new StackPanel { Spacing = 4 };
            var head = new Grid { ColumnSpacing = 8 };
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var title = new TextBlock
            {
                Text = note.Title, FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap,
            };
            Grid.SetColumn(title, 0);
            var status = new TextBlock
            {
                Text = Loc.T(note.Resolved ? "RV_NotesStatusResolved" : "RV_NotesStatusOpen"), FontSize = 11,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Top,
                Foreground = new SolidColorBrush(note.Resolved ? ReviewPassColor : ReviewMutedColor),
            };
            Grid.SetColumn(status, 1);
            head.Children.Add(title);
            head.Children.Add(status);
            row.Children.Add(head);

            row.Children.Add(new TextBlock
            {
                Text = Loc.F("RV_NotesTimecode", note.Frame,
                    TimelineMarkerAndNoteLibrary.FormatTimecode(note.Frame, frameRate))
                    + " · " + Loc.T(ReviewNoteCategoryKey(note.Category)),
                FontSize = 11, Opacity = .7, TextWrapping = TextWrapping.Wrap,
            });
            if (note.Body.Length > 0)
                row.Children.Add(new TextBlock { Text = note.Body, FontSize = 12, TextWrapping = TextWrapping.Wrap });
            if (note.Owner.Length > 0)
            {
                row.Children.Add(new TextBlock
                {
                    Text = Loc.F("RV_NotesOwnerLabel", note.Owner), FontSize = 11, Opacity = .65,
                    TextWrapping = TextWrapping.Wrap,
                });
            }

            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            var jump = new Button
            {
                Name = "ReviewNotesJump_" + note.Id.ToString("N"), Content = Loc.T("RV_NotesJump"),
                Padding = new Thickness(10, 4, 10, 4),
            };
            AutomationProperties.SetAutomationId(jump, jump.Name);
            AutomationProperties.SetName(jump, Loc.T("RV_NotesJump"));
            jump.Click += (_, _) =>
            {
                if (windowClosed || !ReferenceEquals(document, owner)) return;
                JumpTo(note.Frame);
            };
            var toggle = new Button
            {
                Name = "ReviewNotesToggle_" + note.Id.ToString("N"),
                Content = Loc.T(note.Resolved ? "RV_NotesReopen" : "RV_NotesResolve"),
                Padding = new Thickness(10, 4, 10, 4),
            };
            AutomationProperties.SetAutomationId(toggle, toggle.Name);
            AutomationProperties.SetName(toggle, toggle.Content as string ?? "");
            toggle.Click += (_, _) =>
            {
                if (windowClosed) return;
                Resolve(note, !note.Resolved);
            };
            actions.Children.Add(jump);
            actions.Children.Add(toggle);
            row.Children.Add(actions);

            return new Border
            {
                BorderThickness = new Thickness(0, 0, 0, 1),
                BorderBrush = Tokens.Brush(Tokens.BorderSubtle),
                Padding = new Thickness(0, 0, 0, 8),
                Child = row,
            };
        }

        // Re-lists and re-renders the notes as they stand now, which is what makes a jump, a status change and
        // an added note show their own result instead of leaving the panel on the list it opened with.
        bool Refresh()
        {
            if (!ReferenceEquals(document, owner)) return false;
            IReadOnlyList<TimelineNoteItem> notes;
            try { notes = TimelineMarkerAndNoteLibrary.ListNotes(owner.Snapshot); }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or ProjectFormatException)
            {
                Report(Loc.T("RV_NotesFailed"), error);
                return false;
            }

            int resolved = notes.Count(note => note.Resolved);
            summaryText.Text = Loc.F("RV_NotesSummary", notes.Count, notes.Count - resolved, resolved, frameRate);
            notesPanel.Children.Clear();
            if (notes.Count == 0) notesPanel.Children.Add(ReviewNote("RV_NotesEmpty"));
            foreach (var note in notes) notesPanel.Children.Add(NoteRow(note));
            // An empty review sheet is not something to hand to the clipboard: both documents would be a header
            // and nothing else, so the two export buttons say so by being unavailable.
            copyCsv.IsEnabled = notes.Count > 0;
            copyMarkdown.IsEnabled = notes.Count > 0;
            return true;
        }

        // Writes the whole list out through one of the library's two documents and puts it on the system
        // clipboard. Nothing here formats a row itself: the CSV quoting and the Markdown escaping are the
        // library's, so the panel and a saved sheet always carry the same text.
        void Copy(string formatKey, Func<IReadOnlyList<TimelineNoteItem>, double, string> write)
        {
            if (!ReferenceEquals(document, owner)) return;
            IReadOnlyList<TimelineNoteItem> notes;
            try { notes = TimelineMarkerAndNoteLibrary.ListNotes(owner.Snapshot); }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or ProjectFormatException)
            {
                Report(Loc.T("RV_NotesFailed"), error);
                return;
            }

            string text;
            try { text = write(notes, frameRate); }
            catch (ArgumentException error) { Report(Loc.T("RV_NotesFailed"), error); return; }
            readout.Text = ReviewCopyText(text)
                ? Loc.F("RV_NotesCopied", notes.Count, Loc.T(formatKey))
                : Loc.T("RV_NotesCopyFailed");
            SetStatus(readout.Text);
        }

        copyCsv.Click += (_, _) => Copy("RV_NotesCsvName", TimelineMarkerAndNoteLibrary.ExportNotesCsv);
        copyMarkdown.Click += (_, _) =>
            Copy("RV_NotesMarkdownName", TimelineMarkerAndNoteLibrary.ExportNotesMarkdown);

        // Adds the note the form describes, on the frame it names. A blank title is refused before the library is
        // asked, and a full review list or a locked marker layer is the library's refusal, not a failure: neither
        // is worth a red status line with a stack trace behind it.
        addButton.Click += (_, _) =>
        {
            if (!ReferenceEquals(document, owner)) return;
            string title = (titleBox.Text ?? "").Trim();
            if (title.Length == 0) { readout.Text = Loc.T("RV_NotesNeedTitle"); SetStatus(readout.Text); return; }

            string category = categoryBox.SelectedItem is ComboBoxItem { Tag: string known }
                ? known : TimelineMarkerAndNoteLibrary.ReviewCategory;
            TimelineNoteItem added;
            try
            {
                added = TimelineMarkerAndNoteLibrary.AddNote(owner, ChosenFrame(), category, title, bodyBox.Text,
                    ownerBox.Text);
            }
            catch (InvalidOperationException)
            {
                readout.Text = Loc.T("RV_NotesRefused"); SetStatus(readout.Text); return;
            }
            catch (Exception error) when (error is ArgumentException or ProjectFormatException)
            {
                Report(Loc.T("RV_NotesFailed"), error); return;
            }

            lastNoteCategory = added.Category;
            titleBox.Text = ""; bodyBox.Text = ""; ownerBox.Text = "";
            // The first note creates the hidden marker layer, so a full refresh is what keeps the layer panel and
            // the dirty state honest about the manifest the library just changed.
            RefreshAll();
            Refresh();
            readout.Text = Loc.F("RV_NotesAdded", added.Title, added.Frame);
            SetStatus(readout.Text);
        };

        if (!Refresh()) return;
        await ShowProjectDialogAsync(dialog);
        if (categoryBox.SelectedItem is ComboBoxItem { Tag: string chosen }) lastNoteCategory = chosen;
    }

    /// <summary>The resource key spelling one review category the library stores.</summary>
    private static string ReviewNoteCategoryKey(string category) => category switch
    {
        TimelineMarkerAndNoteLibrary.VfxCategory => "RV_CategoryVfx",
        TimelineMarkerAndNoteLibrary.AudioCategory => "RV_CategoryAudio",
        TimelineMarkerAndNoteLibrary.TodoCategory => "RV_CategoryTodo",
        _ => "RV_CategoryReview",
    };

    /// <summary>
    /// The document's own frame rate, or the review suite's fallback when the project has no timeline yet or
    /// carries a rate the format's own 1–120 range would refuse. It is the rate every review sheet counts its
    /// timecodes at, so the fallback is the 30 fps the app authors a new timeline at.
    /// </summary>
    private static int ReviewFrameRate(EditorDocument owner) =>
        owner.Snapshot.Manifest.Timeline is { FramesPerSecond: >= 1 and <= 120 } timeline
            ? timeline.FramesPerSecond
            : ThumbnailPosterLibrary.DefaultFramesPerSecond;

    // ------------------------------------------------------------------ helpers

    /// <summary>
    /// One explanation line under a control, in the shared dialog look. The name is spelled out rather than
    /// reusing another suite's caption helper, so the partials never have to agree on a signature.
    /// </summary>
    private static TextBlock ReviewNote(string key) => new()
    {
        Text = Loc.T(key), FontSize = 11, Opacity = .65, TextWrapping = TextWrapping.Wrap,
    };

    /// <summary>A section heading inside a review panel, one step above a note and below the dialog title.</summary>
    private static TextBlock ReviewCaption(string key) => new()
    {
        Text = Loc.T(key), FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        Margin = new Thickness(0, 4, 0, 0),
    };

    /// <summary>A layer's name at the time the status line is written, blank when it has already left.</summary>
    private static string ReviewLayerName(EditorDocument owner, Guid id) =>
        owner.Snapshot.Manifest.Layers.FirstOrDefault(layer => layer.Id == id)?.Name ?? "";

    /// <summary>A slider's value as the fraction the library validates, with the fallback for a field it never set.</summary>
    private static double ReviewSliderValue(Slider slider, double fallback) =>
        double.IsNaN(slider.Value) ? fallback : slider.Value;

    /// <summary>A radius dial as the whole pixel count the library validates, inside its published range.</summary>
    private static int ReviewRadius(Slider slider) => double.IsNaN(slider.Value)
        ? ImageSharpenAndDenoiseLibrary.DefaultUnsharpRadiusPx
        : Math.Clamp((int)Math.Round(slider.Value, MidpointRounding.AwayFromZero),
            ImageSharpenAndDenoiseLibrary.MinRadiusPx, ImageSharpenAndDenoiseLibrary.MaxRadiusPx);

    /// <summary>A detail-threshold dial as the 0–255 level count the library validates.</summary>
    private static int ReviewLevel(Slider slider) => double.IsNaN(slider.Value)
        ? ImageSharpenAndDenoiseLibrary.DefaultThreshold
        : Math.Clamp((int)Math.Round(slider.Value, MidpointRounding.AwayFromZero),
            ImageSharpenAndDenoiseLibrary.MinThreshold, ImageSharpenAndDenoiseLibrary.MaxThreshold);

    /// <summary>A measurement as the dialogs print it, invariant so the decimal separator never moves.</summary>
    private static string ReviewNumber(double value) =>
        (double.IsFinite(value) ? value : 0).ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>A WCAG ratio as a review sheet prints it, two decimals and an em dash when nothing was scored.</summary>
    private static string ReviewRatio(double? ratio) => ratio is { } value
        ? value.ToString("0.00", CultureInfo.InvariantCulture)
        : "—";

    /// <summary>A 0–1 share as the dialogs print it, without a trailing ".0".</summary>
    private static string ReviewPercent(double share) =>
        (double.IsFinite(share) ? Math.Clamp(share, 0, 1) : 0).ToString("0.#", CultureInfo.InvariantCulture) + "%";

    /// <summary>One line of a text layer's copy, flattened to a single line and truncated for a report row.</summary>
    private static string ReviewSnippet(string content)
    {
        string single = content.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return single.Length <= 120 ? single : single[..120] + "…";
    }

    /// <summary>An opaque color as uppercase <c>#RRGGBB</c>, the form a review sheet quotes.</summary>
    private static string ReviewHex(ColorRgba color) => "#"
        + ReviewByte(color.Red).ToString("X2", CultureInfo.InvariantCulture)
        + ReviewByte(color.Green).ToString("X2", CultureInfo.InvariantCulture)
        + ReviewByte(color.Blue).ToString("X2", CultureInfo.InvariantCulture);

    /// <summary>The library's straight-alpha color as the WinUI color a swatch border paints.</summary>
    private static Windows.UI.Color ReviewColor(ColorRgba color) =>
        Windows.UI.Color.FromArgb(255, ReviewByte(color.Red), ReviewByte(color.Green), ReviewByte(color.Blue));

    private static byte ReviewByte(double channel) =>
        (byte)Math.Clamp((int)Math.Round(Math.Clamp(channel, 0, 1) * 255, MidpointRounding.AwayFromZero), 0, 255);

    /// <summary>
    /// Puts text on the system clipboard through the OLE (WinForms) clipboard the rest of the app writes
    /// through. False when the clipboard is held by another process or the text is empty, which the panel
    /// reports rather than letting an exception reach the dispatcher.
    /// </summary>
    private static bool ReviewCopyText(string text)
    {
        if (text.Length == 0) return false;
        try
        {
            System.Windows.Forms.Clipboard.SetText(text);
            return true;
        }
        catch (Exception error)
        {
            App.Log($"system clipboard text write failed: {error.Message}");
            return false;
        }
    }
}
