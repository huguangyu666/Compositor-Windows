using Compositor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.Globalization;

namespace Compositor.App;

/// <summary>
/// The workflow suite behind three cards in the motion-effects library: the subject detection and
/// composition framing of <see cref="SmartCropAndRuleOfThirdsLibrary"/>, the five one-click subtitle skins of
/// <see cref="SubtitleStylePresetLibrary"/> and the milestone backups of
/// <see cref="ProjectBackupAndVersionLibrary"/>.
/// <para>
/// Each handler agrees with its library about who writes. The smart-crop dialog only chooses the layer, the
/// composition point and the target height; the library measures the subject on the layer's own pixels,
/// scales and translates the placement, and publishes exactly one Undo step. The subtitle dialog only chooses
/// a preset; the library rewrites every text layer's style and effects as exactly one Undo step, leaving the
/// copy, the alignment and the paragraph box alone. The backup dialog only chooses a label; the library copies
/// the saved package, verifies the copy by loading it and trims this project's older milestones, so the list
/// the panel shows is the library's own verdict rather than a second opinion.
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
    /// <summary>The colors the milestone list prints: green loads, red is damaged.</summary>
    private static readonly Windows.UI.Color WorkflowPassColor = Tokens.Success;
    private static readonly Windows.UI.Color WorkflowFailColor = Tokens.Danger;

    /// <summary>True while the milestone panel is listing the copies it opens on, so a second click cannot stack it.</summary>
    private bool workflowBackupOpening;

    // ------------------------------------------------------------------ smart composition

    /// <summary>The composition point the last crop panel was confirmed with, as the library spells it.</summary>
    private static string lastCompositionMode = SmartCropAndRuleOfThirdsLibrary.DefaultCompositionMode;

    /// <summary>The share of canvas height the last crop panel was confirmed with, 0 through 1.</summary>
    private static double lastTargetHeightFraction = SmartCropAndRuleOfThirdsLibrary.DefaultTargetHeightFraction;

    /// <summary>
    /// Motion Effects ▸ Smart Composition…: <see cref="SmartCropAndRuleOfThirdsLibrary"/>'s framing half. The
    /// dialog picks a raster layer, one of the five composition points and the share of the canvas height the
    /// subject should occupy; the library measures the subject on the layer's own pixels, then scales and moves
    /// the whole layer so that subject lands exactly on the chosen point in one Undo step. No pixel is
    /// rewritten and no dialog here measures a subject itself.
    /// </summary>
    private async void ShowSmartCropDialogAsync()
    {
        StopTimelinePlayback();
        if (document is not { } owner) { SetStatus(Loc.T("WF_CropNeedProject")); return; }
        if (ProjectEditsInFlight || projectDialogDepth > 0 || windowClosed) return;

        var layers = WorkflowCropLayers(owner);
        if (layers.Count == 0) { SetStatus(Loc.T("WF_CropNeedLayer")); return; }

        Guid preferred = SelectedLayer is { } selected && layers.Any(layer => layer.Id == selected.Id)
            ? selected.Id : layers[0].Id;
        var layerBox = new ComboBox
        {
            Name = "WorkflowCropLayer", Header = Loc.T("WF_CropLayer"), MinWidth = 320,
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

        int openingMode = WorkflowCropIndex(lastCompositionMode);
        var modeChoices = new RadioButtons
        {
            Name = "WorkflowCropMode", Header = Loc.T("WF_CropModeHeader"),
            ItemsSource = SmartCropAndRuleOfThirdsLibrary.CompositionModes
                .Select(mode => Loc.T(WorkflowCropKey(mode))).ToArray(),
            SelectedIndex = openingMode,
        };
        AutomationProperties.SetAutomationId(modeChoices, modeChoices.Name);
        var modeHint = WorkflowNote(WorkflowCropHintKey(
            SmartCropAndRuleOfThirdsLibrary.CompositionModes[openingMode]));
        var anchorText = new TextBlock { FontSize = 11, Opacity = .7, TextWrapping = TextWrapping.Wrap };

        var fractionSlider = new Slider
        {
            Name = "WorkflowCropTarget", Minimum = 10, Maximum = 100, StepFrequency = 1, Width = 240,
            Value = Math.Clamp(lastTargetHeightFraction * 100, 10, 100),
        };
        AutomationProperties.SetAutomationId(fractionSlider, fractionSlider.Name);
        AutomationProperties.SetName(fractionSlider, Loc.T("WF_CropTarget"));
        var fractionReadout = new TextBlock
        {
            Text = Loc.F("WF_CropTargetReadout", WorkflowNumber(fractionSlider.Value)), FontSize = 11,
            MinWidth = 48, VerticalAlignment = VerticalAlignment.Center,
        };
        fractionSlider.ValueChanged += (_, _) =>
            fractionReadout.Text = Loc.F("WF_CropTargetReadout", WorkflowNumber(fractionSlider.Value));
        var fractionRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        fractionRow.Children.Add(new TextBlock
        {
            Text = Loc.T("WF_CropTarget"), MinWidth = 118, VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        });
        fractionRow.Children.Add(fractionSlider);
        fractionRow.Children.Add(fractionReadout);

        var body = new StackPanel { Spacing = 10, MinWidth = 500 };
        body.Children.Add(WorkflowNote("WF_CropIntro"));
        body.Children.Add(layerBox);
        body.Children.Add(WorkflowNote("WF_CropLayerHint"));
        body.Children.Add(modeChoices);
        body.Children.Add(modeHint);
        body.Children.Add(anchorText);
        body.Children.Add(fractionRow);
        body.Children.Add(WorkflowNote("WF_CropTargetHint"));
        body.Children.Add(WorkflowNote("WF_CropHintUndo"));

        var dialog = new ContentDialog
        {
            Title = Loc.T("WF_CropTitle"),
            Content = new ScrollViewer
            {
                Content = body, MaxHeight = 680,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            },
            PrimaryButtonText = Loc.T("WF_CropApply"),
            CloseButtonText = Loc.T("T_Dlg_Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Content.XamlRoot,
        };

        string ChosenMode() => SmartCropAndRuleOfThirdsLibrary.CompositionModes[Math.Clamp(modeChoices.SelectedIndex,
            0, SmartCropAndRuleOfThirdsLibrary.CompositionModes.Count - 1)];

        // The hint and the anchor readout follow the point, so a reader sees the 33% / 38% / 50% lines the
        // library actually solves before the framing runs.
        void ShowMode(string mode)
        {
            modeHint.Text = Loc.T(WorkflowCropHintKey(mode));
            var anchor = SmartCropAndRuleOfThirdsLibrary.CompositionAnchor(mode);
            anchorText.Text = Loc.F("WF_CropAnchor", WorkflowPercent(anchor.X), WorkflowPercent(anchor.Y));
        }

        // The picker already holds the remembered point, and a change handler would not fire for it: showing
        // it once keeps the hint and the anchor readout off the panel's own opening defaults.
        ShowMode(ChosenMode());
        modeChoices.SelectionChanged += (_, _) =>
        {
            if (modeChoices.SelectedIndex >= 0) ShowMode(ChosenMode());
        };

        if (await ShowProjectDialogAsync(dialog) != ContentDialogResult.Primary) return;
        if (windowClosed || !ReferenceEquals(document, owner)) return;

        if (layerBox.SelectedItem is not ComboBoxItem { Tag: Guid target })
        { SetStatus(Loc.T("WF_CropNeedTarget")); return; }

        string mode = ChosenMode();
        double fraction = WorkflowFraction(fractionSlider);
        SmartCropFramingResult? framed;
        try { framed = SmartCropAndRuleOfThirdsLibrary.ApplyCompositionFraming(owner, target, mode, fraction); }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or ProjectFormatException)
        {
            Report(Loc.T("WF_CropFailed"), error);
            return;
        }

        // A null result is the library's refusal: the layer stopped being a stored raster, its placement is
        // rotated or flipped, or its subject cannot be measured. Nothing was written.
        if (framed is null) { SetStatus(Loc.T("WF_CropRefused")); return; }

        lastCompositionMode = framed.CompositionMode;
        lastTargetHeightFraction = fraction;
        // A placement that already sits on that point at that size publishes no history step at all.
        if (!framed.Changed) { SetStatus(Loc.T("WF_CropNoChange")); return; }

        // The framing is already a committed history step, so a full refresh is what keeps the canvas and the
        // layer panel honest about the placement it rewrote.
        RefreshAll();
        SetStatus(framed.Clamped
            ? Loc.F("WF_CropAppliedClamped", WorkflowLayerName(owner, target),
                Loc.T(WorkflowCropKey(framed.CompositionMode)), WorkflowPercent(framed.AppliedHeightFraction),
                WorkflowPercent(fraction))
            : Loc.F("WF_CropApplied", WorkflowLayerName(owner, target),
                Loc.T(WorkflowCropKey(framed.CompositionMode)), WorkflowPercent(framed.AppliedHeightFraction)));
    }

    /// <summary>
    /// The layers a framing call can move: the gate
    /// <see cref="SmartCropAndRuleOfThirdsLibrary.ApplyCompositionFraming"/> applies itself — an ordinary raster
    /// layer with stored pixels, not a folder, an adjustment, live text, a shape or a web scene, unlocked against
    /// position edits and held in an axis-aligned placement, so the picker never offers a layer the framing
    /// refuses for its type, its lock or its placement. Top of the stack first, the order the layer panel shows.
    /// </summary>
    private static List<ProjectLayerRecord> WorkflowCropLayers(EditorDocument owner)
    {
        var layers = owner.Snapshot.Manifest.Layers
            .Where(layer => !layer.IsGroupOrFalse && layer.Adjustment is null && layer.Text is null
                && layer.Shape is null && layer.WebScene is null && layer.ImageFile is not null
                && layer.Transform.IsValid && layer.Transform.Rotation % 360 == 0
                && !layer.Transform.FlipX && !layer.Transform.FlipY
                && owner.Snapshot.Images.ContainsKey(layer.Id)
                && owner.CanEditLayer(layer.Id, LayerLocks.Position))
            .ToList();
        layers.Reverse();
        return layers;
    }

    /// <summary>The picker index of a composition point the library spells, 0 when the remembered point is gone.</summary>
    private static int WorkflowCropIndex(string mode)
    {
        for (int index = 0; index < SmartCropAndRuleOfThirdsLibrary.CompositionModes.Count; index++)
            if (string.Equals(SmartCropAndRuleOfThirdsLibrary.CompositionModes[index], mode,
                StringComparison.OrdinalIgnoreCase)) return index;
        return 0;
    }

    /// <summary>The resource key naming one composition point in the picker, the hint and the status line.</summary>
    private static string WorkflowCropKey(string mode) => mode switch
    {
        "center-hero" => "WF_CropModeCenter",
        "rule-of-thirds-left" => "WF_CropModeThirdsLeft",
        "rule-of-thirds-right" => "WF_CropModeThirdsRight",
        "golden-left" => "WF_CropModeGoldenLeft",
        _ => "WF_CropModeGoldenRight", // Golden-right; the library only yields advertised points.
    };

    /// <summary>The composition point's one-line description; that is the picker's name key plus "Hint".</summary>
    private static string WorkflowCropHintKey(string mode) => WorkflowCropKey(mode) + "Hint";

    /// <summary>A target-height dial as the fraction the library validates, inside its 10%–100% panel range.</summary>
    private static double WorkflowFraction(Slider slider) => Math.Clamp(double.IsNaN(slider.Value)
        ? lastTargetHeightFraction * 100 : slider.Value, 10, 100) / 100;

    // ------------------------------------------------------------------ subtitle skins

    /// <summary>The preset the last subtitle panel was confirmed with, as <see cref="SubtitleStylePreset.Id"/> spells it.</summary>
    private static string lastSubtitlePresetId = SubtitleStylePresetLibrary.GetAvailablePresets()[0].Id;

    /// <summary>
    /// Motion Effects ▸ Subtitle Skins…: <see cref="SubtitleStylePresetLibrary"/>'s five skins. The dialog
    /// lists the presets with the face, size, tracking, fill color and effects each one writes, and restyles
    /// every text layer of the project as one Undo step. The copy, the alignment, the paragraph box and the
    /// per-letter runs stay exactly as the artist left them, and nothing is baked into pixels.
    /// </summary>
    private async void ShowSubtitleStyleDialogAsync()
    {
        StopTimelinePlayback();
        if (document is not { } owner) { SetStatus(Loc.T("WF_StyleNeedProject")); return; }
        if (ProjectEditsInFlight || projectDialogDepth > 0 || windowClosed) return;

        var textLayers = owner.Snapshot.Manifest.Layers.Where(layer => layer.Text is not null).ToList();
        if (textLayers.Count == 0) { SetStatus(Loc.T("WF_StyleNeedText")); return; }

        var presets = SubtitleStylePresetLibrary.GetAvailablePresets();
        int opening = WorkflowStyleIndex(lastSubtitlePresetId);
        var presetBox = new ComboBox
        {
            Name = "WorkflowStylePreset", Header = Loc.T("WF_StylePreset"), MinWidth = 320,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetAutomationId(presetBox, presetBox.Name);
        for (int at = 0; at < presets.Count; at++)
            presetBox.Items.Add(new ComboBoxItem
            {
                Content = Loc.T(WorkflowStyleNameKey(presets[at].Id)), Tag = presets[at].Id,
            });
        presetBox.SelectedIndex = opening;

        var summaryText = new TextBlock
        {
            Text = Loc.F("WF_StyleSummary", textLayers.Count), FontSize = 12, Opacity = .72,
            TextWrapping = TextWrapping.Wrap,
        };
        var previewPanel = new StackPanel { Spacing = 6 };

        var body = new StackPanel { Spacing = 10, MinWidth = 500 };
        body.Children.Add(WorkflowNote("WF_StyleIntro"));
        body.Children.Add(summaryText);
        body.Children.Add(presetBox);
        body.Children.Add(previewPanel);
        body.Children.Add(WorkflowNote("WF_StyleHintUndo"));

        var dialog = new ContentDialog
        {
            Title = Loc.T("WF_StyleTitle"),
            Content = new ScrollViewer
            {
                Content = body, MaxHeight = 680,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            },
            PrimaryButtonText = Loc.T("WF_StyleApply"),
            CloseButtonText = Loc.T("T_Dlg_Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Content.XamlRoot,
        };

        // The preset whose skin the preview is showing: a picker change re-renders the swatch and the details
        // from the library's own preset record instead of leaving the panel on the skin it opened with.
        string ChosenPreset() => presetBox.SelectedItem is ComboBoxItem { Tag: string presetId }
            ? presetId : presets[opening].Id;

        void Render()
        {
            previewPanel.Children.Clear();
            if (SubtitleStylePresetLibrary.Find(ChosenPreset()) is { } preset)
                previewPanel.Children.Add(WorkflowPresetDetails(preset));
        }

        Render();
        presetBox.SelectionChanged += (_, _) =>
        {
            if (presetBox.SelectedIndex >= 0) Render();
        };

        if (await ShowProjectDialogAsync(dialog) != ContentDialogResult.Primary) return;
        if (windowClosed || !ReferenceEquals(document, owner)) return;

        string chosen = ChosenPreset();
        int restyled;
        try { restyled = SubtitleStylePresetLibrary.ApplyStyleToTextLayers(owner, chosen); }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or ProjectFormatException)
        {
            Report(Loc.T("WF_StyleFailed"), error);
            return;
        }

        lastSubtitlePresetId = chosen;
        // Zero restyled layers means the whole project already wears the skin, or every text layer is locked:
        // either way no history step was published.
        if (restyled == 0) { SetStatus(Loc.T("WF_StyleNoChange")); return; }

        // Every restyle is already one committed history step, so a full refresh is what keeps the canvas, the
        // layer panel and the text inspector honest about the style it rewrote.
        RefreshAll();
        SetStatus(Loc.F("WF_StyleApplied", restyled, Loc.T(WorkflowStyleNameKey(chosen))));
    }

    /// <summary>
    /// One preset as the picker previews it: a swatch of the fill the skin writes, the localized name and
    /// category, its description, the face, type size and tracking in the library's own terms, and the effects
    /// it asks the layer for. Nothing here restates a number the library could change.
    /// </summary>
    private static FrameworkElement WorkflowPresetDetails(SubtitleStylePreset preset)
    {
        var skin = preset.Skin;
        var details = new StackPanel { Spacing = 4 };
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        head.Children.Add(new Border
        {
            Width = 28, Height = 28, CornerRadius = new CornerRadius(4),
            Background = new SolidColorBrush(WorkflowColor(skin.Fill)),
            BorderThickness = new Thickness(1),
            BorderBrush = Tokens.Brush(Tokens.BorderSubtle),
            VerticalAlignment = VerticalAlignment.Center,
        });
        var titles = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(new TextBlock
        {
            Text = Loc.T(WorkflowStyleNameKey(preset.Id)), FontSize = 13,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        });
        titles.Children.Add(new TextBlock
        {
            Text = Loc.T(WorkflowStyleCategoryKey(preset.Category)), FontSize = 11, Opacity = .6,
        });
        head.Children.Add(titles);
        details.Children.Add(head);
        details.Children.Add(new TextBlock
        {
            Text = Loc.T(WorkflowStyleDescriptionKey(preset.Id)), FontSize = 12, TextWrapping = TextWrapping.Wrap,
        });
        details.Children.Add(new TextBlock
        {
            Text = Loc.F("WF_StyleFace", skin.FontName) + " · "
                + Loc.F("WF_StyleSize", WorkflowNumber(skin.SizeFraction * 100)) + " · "
                + Loc.F("WF_StyleTracking", WorkflowNumber(skin.Tracking)),
            FontSize = 11, Opacity = .7, TextWrapping = TextWrapping.Wrap,
        });

        var effects = new List<string>();
        if (skin.Stroke is not null) effects.Add(Loc.T("WF_StyleEffectStroke"));
        if (skin.Shadow is not null) effects.Add(Loc.T("WF_StyleEffectShadow"));
        if (skin.Glow is not null) effects.Add(Loc.T("WF_StyleEffectGlow"));
        details.Children.Add(new TextBlock
        {
            Text = effects.Count == 0
                ? Loc.T("WF_StyleEffectsNone")
                : Loc.F("WF_StyleEffects", string.Join(" · ", effects)),
            FontSize = 11, Opacity = .7, TextWrapping = TextWrapping.Wrap,
        });
        return details;
    }

    /// <summary>The picker index of a preset the library publishes, 0 when the remembered id is no longer one.</summary>
    private static int WorkflowStyleIndex(string presetId)
    {
        var presets = SubtitleStylePresetLibrary.GetAvailablePresets();
        for (int index = 0; index < presets.Count; index++)
            if (string.Equals(presets[index].Id, presetId, StringComparison.OrdinalIgnoreCase)) return index;
        return 0;
    }

    /// <summary>The resource key naming one skin in the picker and the status line.</summary>
    private static string WorkflowStyleNameKey(string presetId) => presetId switch
    {
        "netflix-crisp" => "WF_StyleNetflix",
        "anime-gold" => "WF_StyleAnime",
        "tiktok-pop" => "WF_StyleTikTok",
        "documentary-serif" => "WF_StyleDocumentary",
        _ => "WF_StyleCyberpunk", // Cyberpunk-neon; the library's fifth skin.
    };

    /// <summary>A skin's one-line description; that is the picker's name key plus "Desc".</summary>
    private static string WorkflowStyleDescriptionKey(string presetId) => WorkflowStyleNameKey(presetId) + "Desc";

    /// <summary>The resource key naming one of the library's preset categories.</summary>
    private static string WorkflowStyleCategoryKey(string category) => category switch
    {
        "Streaming" => "WF_StyleCatStreaming",
        "Anime" => "WF_StyleCatAnime",
        "Social" => "WF_StyleCatSocial",
        "Documentary" => "WF_StyleCatDocumentary",
        _ => "WF_StyleCatCyberpunk",
    };

    // ------------------------------------------------------------------ project milestones

    /// <summary>
    /// Motion Effects ▸ Milestone Backup…: <see cref="ProjectBackupAndVersionLibrary"/> over the saved project.
    /// The dialog names the next milestone, saves the open document first when it has unsaved edits, copies and
    /// verifies the package, then lists every milestone under the shared backup folder with the size, the layer
    /// count and whether it still loads. A damaged copy is listed rather than hidden, and nothing is restored
    /// from here.
    /// </summary>
    private async void ShowProjectBackupDialogAsync()
    {
        StopTimelinePlayback();
        if (document is not { } owner) { SetStatus(Loc.T("WF_BackupNeedProject")); return; }
        if (workflowBackupOpening || ProjectEditsInFlight || projectDialogDepth > 0 || windowClosed) return;
        // A milestone is a copy of the package on disk, so an unsaved project has nothing to snapshot yet.
        if (projectPath is not { } folder) { SetStatus(Loc.T("WF_BackupNeedSaved")); return; }
        if (!ProjectStore.IsProjectDirectory(folder))
        { SetStatus(Loc.T("WF_BackupNeedSaved")); return; }

        string backupRoot = WorkflowBackupRoot();

        var labelBox = new TextBox
        {
            Name = "WorkflowBackupLabel", Header = Loc.T("WF_BackupLabel"),
            PlaceholderText = Loc.T("WF_BackupLabelPlaceholder"),
            MaxLength = ProjectBackupAndVersionLibrary.MaxLabelLength,
        };
        AutomationProperties.SetAutomationId(labelBox, labelBox.Name);

        var backupButton = new Button
        {
            Name = "WorkflowBackupCreate", Content = Loc.T("WF_BackupCreate"),
            Padding = new Thickness(12, 6, 12, 6), HorizontalAlignment = HorizontalAlignment.Left,
        };
        AutomationProperties.SetAutomationId(backupButton, backupButton.Name);
        AutomationProperties.SetName(backupButton, Loc.T("WF_BackupCreate"));

        var rootText = new TextBlock
        {
            Text = Loc.F("WF_BackupRoot", backupRoot), FontSize = 11, Opacity = .6,
            TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true,
        };
        var summaryText = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap };
        var listPanel = new StackPanel { Spacing = 8 };
        var readout = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap };

        var body = new StackPanel { Spacing = 10, MinWidth = 500 };
        body.Children.Add(WorkflowNote("WF_BackupIntro"));
        body.Children.Add(WorkflowCaption("WF_BackupCreateSection"));
        body.Children.Add(labelBox);
        body.Children.Add(WorkflowNote("WF_BackupLabelHint", ProjectBackupAndVersionLibrary.MaxLabelLength));
        body.Children.Add(WorkflowNote("WF_BackupSaveHint"));
        body.Children.Add(backupButton);
        body.Children.Add(readout);
        body.Children.Add(rootText);
        body.Children.Add(WorkflowCaption("WF_BackupListSection"));
        body.Children.Add(summaryText);
        body.Children.Add(new ScrollViewer
        {
            Content = listPanel, MaxHeight = 240,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        });
        body.Children.Add(WorkflowNote("WF_BackupRetention",
            ProjectBackupAndVersionLibrary.DefaultMaxRetainedBackups));

        var dialog = new ContentDialog
        {
            Title = Loc.T("WF_BackupTitle"),
            Content = new ScrollViewer
            {
                Content = body, MaxHeight = 720,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            },
            CloseButtonText = Loc.T("T_Dlg_Cancel"),
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = Content.XamlRoot,
        };

        // One milestone: its label and whether it still loads on the first line, then the moment it was taken,
        // the bytes it occupies and the layer count the verified copy reports.
        FrameworkElement BackupRow(ProjectBackupEntry entry)
        {
            var row = new StackPanel { Spacing = 3 };
            var head = new Grid { ColumnSpacing = 8 };
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var label = new TextBlock
            {
                Text = WorkflowMilestoneLabel(entry.Label), FontSize = 13,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis,
            };
            Grid.SetColumn(label, 0);
            var state = new TextBlock
            {
                Text = Loc.T(entry.IsValid ? "WF_BackupValid" : "WF_BackupDamaged"), FontSize = 11,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Top,
                Foreground = new SolidColorBrush(entry.IsValid ? WorkflowPassColor : WorkflowFailColor),
            };
            Grid.SetColumn(state, 1);
            head.Children.Add(label);
            head.Children.Add(state);
            row.Children.Add(head);
            row.Children.Add(new TextBlock
            {
                Text = Loc.F("WF_BackupRowDetails", WorkflowMoment(entry.CreatedUtc),
                    WorkflowBytes(entry.TotalBytes), entry.LayerCount),
                FontSize = 11, Opacity = .7, TextWrapping = TextWrapping.Wrap,
            });
            return new Border
            {
                BorderThickness = new Thickness(0, 0, 0, 1),
                BorderBrush = Tokens.Brush(Tokens.BorderSubtle),
                Padding = new Thickness(0, 0, 0, 8),
                Child = row,
            };
        }

        // Re-reads the milestones and re-renders the list, which is what makes a new backup appear at the top
        // instead of leaving the panel on the list it opened with.
        async Task RefreshAsync()
        {
            if (!ReferenceEquals(document, owner)) return;
            IReadOnlyList<ProjectBackupEntry> entries;
            try { entries = await ProjectBackupAndVersionLibrary.ListBackupsAsync(backupRoot); }
            catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException
                or ProjectFormatException)
            {
                Report(Loc.T("WF_BackupListFailed"), error);
                return;
            }

            if (windowClosed) return;
            summaryText.Text = Loc.F("WF_BackupSummary", entries.Count,
                entries.Count(candidate => candidate.IsValid));
            listPanel.Children.Clear();
            if (entries.Count == 0) listPanel.Children.Add(WorkflowNote("WF_BackupEmpty"));
            foreach (var entry in entries) listPanel.Children.Add(BackupRow(entry));
        }

        backupButton.Click += async (_, _) =>
        {
            if (windowClosed || !ReferenceEquals(document, owner)
                || !string.Equals(projectPath, folder, StringComparison.OrdinalIgnoreCase)) return;
            backupButton.IsEnabled = false;
            try
            {
                if (owner.IsDirty)
                {
                    // The milestone is the package on disk, so an open document saves first; a save that
                    // leaves the document dirty refuses the backup rather than snapshotting an older state.
                    bool saved = await SaveNow();
                    if (windowClosed || !ReferenceEquals(document, owner)) return;
                    if (!saved || owner.IsDirty)
                    {
                        readout.Text = Loc.T("WF_BackupSaveFailed");
                        return;
                    }
                }

                string? label = (labelBox.Text ?? "").Trim();
                if (label.Length == 0) label = null;
                ProjectBackupEntry created;
                try
                {
                    created = await ProjectBackupAndVersionLibrary.CreateBackupAsync(folder, backupRoot, label,
                        ProjectBackupAndVersionLibrary.DefaultMaxRetainedBackups);
                }
                catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException
                    or ProjectFormatException)
                {
                    readout.Text = Loc.T("WF_BackupCreateFailed");
                    Report(readout.Text, error);
                    return;
                }

                if (windowClosed) return;
                labelBox.Text = "";
                readout.Text = Loc.F("WF_BackupCreated", WorkflowMilestoneLabel(created.Label),
                    WorkflowBytes(created.TotalBytes), created.LayerCount);
                SetStatus(readout.Text);
                await RefreshAsync();
            }
            finally
            {
                if (!windowClosed) backupButton.IsEnabled = true;
            }
        };

        // The panel opens on the milestones already on disk, and verification loads every copy: the flag keeps
        // a second click from starting a second listing while the first one is still running.
        workflowBackupOpening = true;
        try { await RefreshAsync(); }
        finally { workflowBackupOpening = false; }
        if (windowClosed || projectDialogDepth > 0) return;
        await ShowProjectDialogAsync(dialog);
    }

    /// <summary>
    /// The folder a milestone lives in: the app's local backup root, the same folder the MCP backup tool defaults
    /// to, so a copy taken by either surface is visible to the other. It sits under the local data folder, never
    /// inside a project, and the library trims only the backups the current project owns.
    /// </summary>
    private static string WorkflowBackupRoot()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(string.IsNullOrEmpty(local) ? Path.GetTempPath() : local, "Compositor", "Backups");
    }

    /// <summary>A milestone's label as the list prints it, with the library's <c>manual</c> fallback localized.</summary>
    private static string WorkflowMilestoneLabel(string label) =>
        string.Equals(label, "manual", StringComparison.OrdinalIgnoreCase) ? Loc.T("WF_BackupManual") : label;

    /// <summary>The moment a milestone was taken, in the machine's own time zone.</summary>
    private static string WorkflowMoment(DateTimeOffset createdUtc) =>
        createdUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    /// <summary>A byte count as the dialogs print it, one decimal at most and invariant so the point never moves.</summary>
    private static string WorkflowBytes(long bytes)
    {
        if (bytes >= 1L << 30) return (bytes / (double)(1L << 30)).ToString("0.#", CultureInfo.InvariantCulture) + " GB";
        if (bytes >= 1L << 20) return (bytes / (double)(1L << 20)).ToString("0.#", CultureInfo.InvariantCulture) + " MB";
        if (bytes >= 1L << 10) return (bytes / (double)(1L << 10)).ToString("0.#", CultureInfo.InvariantCulture) + " KB";
        return bytes.ToString(CultureInfo.InvariantCulture) + " B";
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>
    /// One explanation line under a control, in the shared dialog look, with optional format holes. The name
    /// is spelled out rather than reusing another suite's caption helper, so the partials never have to agree
    /// on a signature.
    /// </summary>
    private static TextBlock WorkflowNote(string key, params object[] args) => new()
    {
        Text = args.Length == 0 ? Loc.T(key) : Loc.F(key, args),
        FontSize = 11, Opacity = .65, TextWrapping = TextWrapping.Wrap,
    };

    /// <summary>A section heading inside a workflow panel, one step above a note and below the dialog title.</summary>
    private static TextBlock WorkflowCaption(string key) => new()
    {
        Text = Loc.T(key), FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        Margin = new Thickness(0, 4, 0, 0),
    };

    /// <summary>A layer's name at the time the status line is written, blank when it has already left.</summary>
    private static string WorkflowLayerName(EditorDocument owner, Guid id) =>
        owner.Snapshot.Manifest.Layers.FirstOrDefault(layer => layer.Id == id)?.Name ?? "";

    /// <summary>A measurement as the dialogs print it, invariant so the decimal separator never moves.</summary>
    private static string WorkflowNumber(double value) =>
        (double.IsFinite(value) ? value : 0).ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>A 0–1 share as the dialogs print it, one decimal at most and an explicit percent sign.</summary>
    private static string WorkflowPercent(double share) =>
        (double.IsFinite(share) ? Math.Clamp(share, 0, 1) : 0).ToString("0.#", CultureInfo.InvariantCulture) + "%";

    /// <summary>The library's straight sRGB ink as the WinUI color a swatch border paints.</summary>
    private static Windows.UI.Color WorkflowColor(SubtitleStyleInk ink) =>
        Windows.UI.Color.FromArgb(255, WorkflowByte(ink.Red), WorkflowByte(ink.Green), WorkflowByte(ink.Blue));

    private static byte WorkflowByte(double channel) =>
        (byte)Math.Clamp((int)Math.Round(Math.Clamp(channel, 0, 1) * 255, MidpointRounding.AwayFromZero), 0, 255);
}
