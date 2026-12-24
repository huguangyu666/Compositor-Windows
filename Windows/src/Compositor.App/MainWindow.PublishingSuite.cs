using Compositor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.Globalization;

namespace Compositor.App;

/// <summary>
/// The Wave 19 and 20 publishing suite behind three cards in the motion-effects library: the four marks
/// of <see cref="WatermarkAndBrandingLibrary"/> — a broadcaster's corner bug, the tiled screener
/// watermark, the social handle bar and the review slate — the SubRip and WebVTT exchange of
/// <see cref="SrtSubtitleImportExportLibrary"/>, and the asset audit with its two cleanups from
/// <see cref="AssetDeduplicationAndCleanupLibrary"/>.
/// <para>
/// Every dialog only chooses arguments; the library plans, authors and commits. A branding mark, a
/// subtitle track, an orphan prune and a duplicate fold are each exactly one Undo step, and a refusal
/// leaves the document, the timeline and the history untouched. That is what keeps the dialog and the
/// MCP tool agreeing on what the same request produces — the history step name, the layer names and
/// the clip windows are the library's, not the panel's.
/// </para>
/// <para>
/// The three handlers follow the app's dialog contract: they stop playback, refuse early with their
/// own status line when the project cannot carry the operation, build plain controls with automation
/// ids, and report a typed failure through <see cref="MainWindow.Report"/> rather than letting an
/// exception reach the dispatcher. The asset panel re-reads its audit after every cleanup, so the
/// numbers a person watches move instead of closing on stale ones, and the subtitle panel writes its
/// result into its own readout because the status bar sits behind the open dialog.
/// </para>
/// </summary>
public sealed partial class MainWindow
{
    // --- branding and watermark ---

    /// <summary>Seconds of timeline one branding mark occupies from the playhead.</summary>
    private const double PublishingMarkSeconds = 5;

    /// <summary>The four marks <see cref="WatermarkAndBrandingLibrary"/> authors, in the order the dialog lists them.</summary>
    private enum PublishingMarkKind
    {
        /// <summary>A rounded plate with a channel name pinned to one corner, fading in and out.</summary>
        ChannelBug,

        /// <summary>The same faint mark tiled across the whole frame on a rotated grid.</summary>
        DraftWatermark,

        /// <summary>A dark bar hugging a bottom corner with the handle and an optional platform chip.</summary>
        SocialBar,

        /// <summary>The reviewer's slate: version, readout and timecode in the top-left safe area.</summary>
        ReviewSlate,
    }

    /// <summary>The mark the last branding dialog was confirmed with, so reopening starts there.</summary>
    private static PublishingMarkKind lastPublishingMark = PublishingMarkKind.ChannelBug;

    /// <summary>
    /// The copy the last branding dialog was confirmed with, one slot per mark: switching between the
    /// four in a single visit never loses what was typed for another one.
    /// </summary>
    private static readonly string[] lastPublishingCopy = ["", "", "", ""];

    /// <summary>
    /// The optional second line the last branding dialog was confirmed with, one slot per mark: the
    /// social platform chip and the reviewer's note are not the same field and are not remembered as one.
    /// </summary>
    private static readonly string[] lastPublishingExtra = ["", "", "", ""];

    /// <summary>The opacity the last corner bug was confirmed with.</summary>
    private static double lastBugOpacity = WatermarkAndBrandingLibrary.DefaultBugOpacity;

    /// <summary>The opacity the last screener watermark was confirmed with.</summary>
    private static double lastDraftOpacity = WatermarkAndBrandingLibrary.DefaultDraftOpacity;

    /// <summary>The corner the last branding dialog was confirmed with; a handle bar only reads the bottom two.</summary>
    private static string lastPublishingCorner = "top-right";

    // ------------------------------------------------------------------ branding and watermark

    /// <summary>
    /// Motion Effects ▸ Branding &amp; Watermark…: the four marks of
    /// <see cref="WatermarkAndBrandingLibrary"/> over a beat of the timeline from the playhead. The
    /// dialog picks the mark, its copy, the optional platform chip or reviewer note, the corner and —
    /// for the two that carry one — the opacity and the screener tile grid. The library authors the
    /// whole mark as one Undo step, so nothing here rewrites a placement, a key or a clip itself.
    /// </summary>
    private async void ShowWatermarkDialogAsync()
    {
        StopTimelinePlayback();
        if (document is not { } owner) { SetStatus(Loc.T("PS_WatermarkNeedProject")); return; }
        if (ProjectEditsInFlight || projectDialogDepth > 0 || windowClosed) return;

        var (startFrame, endFrame) = PublishingWindow(owner, PublishingMarkSeconds);
        int framesPerSecond = owner.Snapshot.Manifest.Timeline?.FramesPerSecond
            ?? WatermarkAndBrandingLibrary.DefaultFramesPerSecond;

        // A channel bug takes any of the four corners; the handle bar belongs under the picture, and the
        // library refuses a top corner rather than silently moving the mark.
        string[] allCornerNames = [.. CreditsAndEndCardLibrary.CornerNames];
        string[] bottomCornerNames = [.. allCornerNames.Where(corner => corner.StartsWith("bottom-",
            StringComparison.Ordinal))];
        string[] CornersFor(PublishingMarkKind mark) =>
            mark == PublishingMarkKind.SocialBar ? bottomCornerNames : allCornerNames;

        var showing = lastPublishingMark;

        var kindChoices = new RadioButtons
        {
            Name = "PublishingMarkKind", Header = Loc.T("PS_WatermarkMarkHeader"),
            ItemsSource = new[]
            {
                Loc.T("PS_WatermarkKindBug"), Loc.T("PS_WatermarkKindDraft"),
                Loc.T("PS_WatermarkKindSocial"), Loc.T("PS_WatermarkKindSlate"),
            },
            SelectedIndex = (int)showing,
        };
        AutomationProperties.SetAutomationId(kindChoices, kindChoices.Name);

        var copyBox = new TextBox
        {
            Name = "PublishingMarkCopy", TextWrapping = TextWrapping.Wrap, AcceptsReturn = false,
            MaxLength = WatermarkAndBrandingLibrary.MaxTextLength,
        };
        AutomationProperties.SetAutomationId(copyBox, copyBox.Name);

        var extraBox = new TextBox
        {
            Name = "PublishingMarkExtra", TextWrapping = TextWrapping.Wrap, AcceptsReturn = false,
            MaxLength = WatermarkAndBrandingLibrary.MaxTextLength,
        };
        AutomationProperties.SetAutomationId(extraBox, extraBox.Name);

        var cornerBox = new ComboBox
        {
            Name = "PublishingMarkCorner", Header = Loc.T("PS_WatermarkCorner"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetAutomationId(cornerBox, cornerBox.Name);

        var opacitySlider = new Slider
        {
            Name = "PublishingMarkOpacity", Minimum = Math.Round(WatermarkAndBrandingLibrary.MinOpacity * 100),
            Maximum = 100, StepFrequency = 1, Width = 240,
        };
        AutomationProperties.SetAutomationId(opacitySlider, opacitySlider.Name);
        var opacityReadout = new TextBlock
        {
            Text = $"{Math.Round(opacitySlider.Value):0}%", FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
        };
        opacitySlider.ValueChanged += (_, args) => opacityReadout.Text = $"{Math.Round(args.NewValue):0}%";

        var opacityRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        opacityRow.Children.Add(new TextBlock
        {
            Text = Loc.T("PS_WatermarkOpacity"), VerticalAlignment = VerticalAlignment.Center,
        });
        opacityRow.Children.Add(opacitySlider);
        opacityRow.Children.Add(opacityReadout);

        var fixedOpacityNote = new TextBlock
        {
            Text = Loc.T("PS_WatermarkFixedOpacity"), FontSize = 11, Opacity = .65,
            TextWrapping = TextWrapping.Wrap,
        };

        var rowsBox = new NumberBox
        {
            Name = "PublishingMarkRows", Header = Loc.T("PS_WatermarkRows"),
            Value = WatermarkAndBrandingLibrary.DefaultRows, Minimum = 1,
            Maximum = WatermarkAndBrandingLibrary.MaxRows, SmallChange = 1,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact, Width = 150,
        };
        AutomationProperties.SetAutomationId(rowsBox, rowsBox.Name);
        var columnsBox = new NumberBox
        {
            Name = "PublishingMarkColumns", Header = Loc.T("PS_WatermarkColumns"),
            Value = WatermarkAndBrandingLibrary.DefaultColumns, Minimum = 1,
            Maximum = WatermarkAndBrandingLibrary.MaxColumns, SmallChange = 1,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact, Width = 150,
        };
        AutomationProperties.SetAutomationId(columnsBox, columnsBox.Name);
        var gridRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        gridRow.Children.Add(rowsBox);
        gridRow.Children.Add(columnsBox);

        var markHint = PublishingNote("PS_WatermarkKindBugHint");

        var body = new StackPanel { Spacing = 10, MinWidth = 440 };
        body.Children.Add(PublishingNote("PS_WatermarkIntro"));
        body.Children.Add(new TextBlock
        {
            // The half-open window is named in words, because a bare "120–240" would read as 121 frames
            // to somebody who did not write the library.
            Text = Loc.F("PS_WatermarkWindow", startFrame, endFrame, framesPerSecond),
            FontSize = 12, Opacity = .72, TextWrapping = TextWrapping.Wrap,
        });
        body.Children.Add(kindChoices);
        body.Children.Add(markHint);
        body.Children.Add(copyBox);
        body.Children.Add(extraBox);
        body.Children.Add(cornerBox);
        body.Children.Add(gridRow);
        body.Children.Add(opacityRow);
        body.Children.Add(fixedOpacityNote);
        body.Children.Add(PublishingNote("PS_WatermarkHintUndo"));

        var dialog = new ContentDialog
        {
            Title = Loc.T("PS_WatermarkTitle"),
            Content = new ScrollViewer
            {
                Content = body, MaxHeight = 560,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            },
            PrimaryButtonText = Loc.T("PS_WatermarkApply"),
            CloseButtonText = Loc.T("T_Dlg_Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Content.XamlRoot,
        };

        PublishingMarkKind ChosenKind() =>
            (PublishingMarkKind)Math.Clamp(kindChoices.SelectedIndex, 0, (int)PublishingMarkKind.ReviewSlate);

        double RememberedOpacity(PublishingMarkKind mark) =>
            mark == PublishingMarkKind.ChannelBug ? lastBugOpacity : lastDraftOpacity;

        void LoadKind(PublishingMarkKind mark)
        {
            bool bug = mark == PublishingMarkKind.ChannelBug;
            bool draft = mark == PublishingMarkKind.DraftWatermark;
            bool social = mark == PublishingMarkKind.SocialBar;

            markHint.Text = Loc.T(PublishingHintKey(mark));
            copyBox.Header = Loc.T(PublishingCopyHeaderKey(mark));
            copyBox.PlaceholderText = Loc.T(PublishingCopyPlaceholderKey(mark));
            copyBox.Text = lastPublishingCopy[(int)mark];

            // The platform chip and the reviewer's note share the second field but not its caption: a
            // handle bar signs off with a tag and a slate goes out with notes.
            extraBox.Visibility = social || mark == PublishingMarkKind.ReviewSlate
                ? Visibility.Visible : Visibility.Collapsed;
            extraBox.Header = Loc.T(social ? "PS_WatermarkPlatformCopy" : "PS_WatermarkNoteCopy");
            extraBox.PlaceholderText = Loc.T(social
                ? "PS_WatermarkPlatformCopyPlaceholder" : "PS_WatermarkNoteCopyPlaceholder");
            extraBox.Text = lastPublishingExtra[(int)mark];

            // An option row keeps one live corner, so the combo only offers what the chosen mark accepts.
            cornerBox.Visibility = bug || social ? Visibility.Visible : Visibility.Collapsed;
            if (bug || social)
            {
                string[] corners = CornersFor(mark);
                cornerBox.ItemsSource = corners.Select(PublishingCornerLabel).ToArray();
                int opened = Array.FindIndex(corners, corner =>
                    string.Equals(corner, lastPublishingCorner, StringComparison.Ordinal));
                if (opened < 0)
                {
                    opened = Array.FindIndex(corners, corner =>
                        corner.StartsWith(bug ? "top-" : "bottom-", StringComparison.Ordinal));
                }
                cornerBox.SelectedIndex = Math.Max(0, opened);
            }

            // Only the bug and the screener mark carry a caller-chosen opacity; the bar and the slate
            // are tuned by the library to sit over a shot, and a slider would only pretend otherwise.
            bool levelEditor = bug || draft;
            opacityRow.Visibility = levelEditor ? Visibility.Visible : Visibility.Collapsed;
            fixedOpacityNote.Visibility = levelEditor ? Visibility.Collapsed : Visibility.Visible;
            if (levelEditor) opacitySlider.Value = Math.Round(RememberedOpacity(mark) * 100);
            gridRow.Visibility = draft ? Visibility.Visible : Visibility.Collapsed;
        }

        // Handlers go on after the initial values: RadioButtons reports the index it was given as a
        // change, which would otherwise store the defaults over what was remembered.
        kindChoices.SelectionChanged += (_, _) =>
        {
            if (kindChoices.SelectedIndex < 0) return;
            // The mark being left keeps whatever the fields currently show for it.
            if (showing is PublishingMarkKind.ChannelBug or PublishingMarkKind.DraftWatermark
                && !double.IsNaN(opacitySlider.Value))
            {
                double level = Math.Clamp(opacitySlider.Value / 100.0, WatermarkAndBrandingLibrary.MinOpacity, 1);
                if (showing == PublishingMarkKind.ChannelBug) lastBugOpacity = level;
                else lastDraftOpacity = level;
            }
            lastPublishingCopy[(int)showing] = copyBox.Text ?? "";
            lastPublishingExtra[(int)showing] = extraBox.Text ?? "";
            var next = ChosenKind();
            showing = next;
            LoadKind(next);
        };
        LoadKind(ChosenKind());

        if (await ShowProjectDialogAsync(dialog) != ContentDialogResult.Primary) return;
        if (windowClosed || !ReferenceEquals(document, owner)) return;

        var mark = ChosenKind();
        string copy = (copyBox.Text ?? "").Trim();
        string extra = (extraBox.Text ?? "").Trim();
        // The library folds whitespace and refuses blank copy, so the dialog says what is missing before
        // a mark is built from nothing.
        if (copy.Length == 0 || copy.Length > WatermarkAndBrandingLibrary.MaxTextLength)
        {
            SetStatus(Loc.T("PS_WatermarkNeedText"));
            return;
        }

        if (mark is PublishingMarkKind.ChannelBug or PublishingMarkKind.DraftWatermark
            && !double.IsNaN(opacitySlider.Value))
        {
            double level = Math.Clamp(opacitySlider.Value / 100.0, WatermarkAndBrandingLibrary.MinOpacity, 1);
            if (mark == PublishingMarkKind.ChannelBug) lastBugOpacity = level;
            else lastDraftOpacity = level;
        }
        double opacity = mark == PublishingMarkKind.ChannelBug ? lastBugOpacity : lastDraftOpacity;

        string[] chosenCorners = CornersFor(mark);
        string corner = chosenCorners[Math.Clamp(cornerBox.SelectedIndex, 0, chosenCorners.Length - 1)];
        int rows = double.IsNaN(rowsBox.Value)
            ? WatermarkAndBrandingLibrary.DefaultRows
            : Math.Clamp((int)Math.Round(rowsBox.Value), 1, WatermarkAndBrandingLibrary.MaxRows);
        int columns = double.IsNaN(columnsBox.Value)
            ? WatermarkAndBrandingLibrary.DefaultColumns
            : Math.Clamp((int)Math.Round(columnsBox.Value), 1, WatermarkAndBrandingLibrary.MaxColumns);

        WatermarkBrandingResult? applied;
        try
        {
            applied = mark switch
            {
                PublishingMarkKind.ChannelBug => WatermarkAndBrandingLibrary.ApplyCornerChannelBug(owner, copy,
                    startFrame, endFrame, corner, opacity),
                PublishingMarkKind.DraftWatermark => WatermarkAndBrandingLibrary.ApplyDiagonalDraftWatermark(
                    owner, copy, startFrame, endFrame, opacity: opacity,
                    angleDeg: WatermarkAndBrandingLibrary.DefaultAngleDegrees, rows: rows, cols: columns),
                PublishingMarkKind.SocialBar => WatermarkAndBrandingLibrary.ApplySocialHandleBar(owner, copy,
                    extra.Length > 0 ? extra : null, startFrame, endFrame, corner),
                _ => WatermarkAndBrandingLibrary.ApplyReviewSlateOverlay(owner, copy,
                    extra.Length > 0 ? extra : null, startFrame, endFrame),
            };
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or ProjectFormatException)
        {
            Report(Loc.T("PS_WatermarkFailed"), error);
            return;
        }

        // A null result is the library's refusal: a window that cannot hold a clip, blank or oversized
        // copy, an unknown corner, a tile grid outside its range, or a document without room for the
        // mark. Nothing was written, and there is no history entry to undo.
        if (applied is null) { SetStatus(Loc.T("PS_WatermarkRefused")); return; }

        lastPublishingMark = mark;
        lastPublishingCopy[(int)mark] = copy;
        lastPublishingExtra[(int)mark] = extra;
        if (mark is PublishingMarkKind.ChannelBug or PublishingMarkKind.SocialBar) lastPublishingCorner = corner;

        // The library leaves its own layer active, so the panel selects what the mark ends on rather than
        // guessing the last tile.
        if (owner.Snapshot.Manifest.ActiveLayerId is { } active) SelectEditorLayer(owner, active);
        ShowTimeline(true); timelinePreview.IsChecked = true; SeekTimeline(startFrame); RefreshAll();
        SetStatus(Loc.F("PS_WatermarkApplied", Loc.T(PublishingMarkKey(mark)), startFrame, endFrame - 1,
            applied.LayerCount));
    }

    // ------------------------------------------------------------------ SRT and WebVTT subtitles

    /// <summary>
    /// Motion Effects ▸ Subtitles SRT/VTT…: paste a SubRip or WebVTT document and lay one editable text
    /// layer per cue onto the timeline, or read the project's visible text layers back out as a canonical
    /// SRT document. The parsed format is decided by the document's own <c>WEBVTT</c> header, so one
    /// field takes both formats instead of asking which file a person copied it from.
    /// </summary>
    private async void ShowSrtSubtitleDialogAsync()
    {
        StopTimelinePlayback();
        if (document is not { } owner) { SetStatus(Loc.T("PS_SrtNeedProject")); return; }
        if (ProjectEditsInFlight || projectDialogDepth > 0 || windowClosed) return;

        var manifest = owner.Snapshot.Manifest;
        int framesPerSecond = manifest.Timeline?.FramesPerSecond
            ?? SrtSubtitleImportExportLibrary.DefaultFramesPerSecond;
        int textLayers = manifest.Layers.Count(layer => layer.IsVisible && layer.Text is not null);

        var timelineText = new TextBlock
        {
            Text = Loc.F("PS_SrtTimeline", textLayers, framesPerSecond),
            FontSize = 12, Opacity = .72, TextWrapping = TextWrapping.Wrap,
        };

        var sourceBox = new TextBox
        {
            Name = "PublishingSrtSource", Header = Loc.T("PS_SrtSourceHeader"),
            PlaceholderText = Loc.T("PS_SrtSourcePlaceholder"), AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap, Height = 170,
            FontFamily = new FontFamily("Consolas"),
        };
        AutomationProperties.SetAutomationId(sourceBox, sourceBox.Name);

        var importButton = new Button
        {
            Name = "PublishingSrtImport", Content = Loc.T("PS_SrtImport"),
            Padding = new Thickness(12, 6, 12, 6),
        };
        AutomationProperties.SetAutomationId(importButton, importButton.Name);
        AutomationProperties.SetName(importButton, Loc.T("PS_SrtImport"));

        var exportButton = new Button
        {
            Name = "PublishingSrtExport", Content = Loc.T("PS_SrtExport"),
            Padding = new Thickness(12, 6, 12, 6),
        };
        AutomationProperties.SetAutomationId(exportButton, exportButton.Name);
        AutomationProperties.SetName(exportButton, Loc.T("PS_SrtExport"));

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        actions.Children.Add(importButton);
        actions.Children.Add(exportButton);

        var readout = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap };

        var previewBox = new TextBox
        {
            Name = "PublishingSrtPreview", Header = Loc.T("PS_SrtPreviewHeader"),
            IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap,
            Height = 170, FontFamily = new FontFamily("Consolas"),
        };
        AutomationProperties.SetAutomationId(previewBox, previewBox.Name);
        AutomationProperties.SetName(previewBox, Loc.T("PS_SrtPreviewHeader"));

        var body = new StackPanel { Spacing = 10, MinWidth = 460 };
        body.Children.Add(PublishingNote("PS_SrtIntro"));
        body.Children.Add(timelineText);
        body.Children.Add(sourceBox);
        body.Children.Add(actions);
        body.Children.Add(PublishingNote("PS_SrtImportHint"));
        body.Children.Add(PublishingNote("PS_SrtExportHint"));
        body.Children.Add(readout);
        body.Children.Add(previewBox);
        body.Children.Add(PublishingNote("PS_SrtHintUndo"));

        var dialog = new ContentDialog
        {
            Title = Loc.T("PS_SrtTitle"),
            Content = new ScrollViewer
            {
                Content = body, MaxHeight = 600,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            },
            CloseButtonText = Loc.T("PS_SrtClose"),
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = Content.XamlRoot,
        };

        // The readout repeats a typed failure because the status bar sits behind the modal dialog; the
        // status line still carries it out to whoever closes the panel afterwards.
        void Fail(string key, Exception error)
        {
            string message = Loc.T(key);
            readout.Text = message;
            Report(message, error);
        }

        void ImportPasted()
        {
            if (windowClosed || !ReferenceEquals(document, owner)) return;
            string source = (sourceBox.Text ?? "").Trim();
            if (source.Length == 0) { readout.Text = Loc.T("PS_SrtNeedText"); return; }

            bool webVtt = PublishingLooksLikeWebVtt(source);
            IReadOnlyList<SubtitleCue> cues;
            try
            {
                cues = webVtt
                    ? SrtSubtitleImportExportLibrary.ParseVtt(source)
                    : SrtSubtitleImportExportLibrary.ParseSrt(source);
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or ProjectFormatException)
            {
                Fail("PS_SrtImportFailed", error);
                return;
            }

            // A malformed block costs one line, not the whole file, so an empty result is a statement
            // about the text that was pasted rather than a crash to explain.
            if (cues.Count == 0) { readout.Text = Loc.T("PS_SrtNothingParsed"); return; }
            readout.Text = Loc.F("PS_SrtParsed", cues.Count,
                Loc.T(webVtt ? "PS_SrtFormatVtt" : "PS_SrtFormatSrt"));

            SubtitleImportResult? imported;
            try { imported = SrtSubtitleImportExportLibrary.ImportSubtitlesToDocument(owner, cues); }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or ProjectFormatException)
            {
                Fail("PS_SrtImportFailed", error);
                return;
            }

            // A null result is the library's refusal: every cue unusable, more cues than one import
            // typesets, or a document budget the text layers would not fit. Nothing was written.
            if (imported is null) { readout.Text = Loc.T("PS_SrtImportRefused"); return; }

            if (imported.LayerIds.Count > 0) SelectEditorLayer(owner, imported.LayerIds[0]);
            ShowTimeline(true); timelinePreview.IsChecked = true; SeekTimeline(imported.StartFrame); RefreshAll();
            // The layer count in the caption is the one the reader is about to see in the timeline, not
            // the one the dialog opened with.
            timelineText.Text = Loc.F("PS_SrtTimeline",
                owner.Snapshot.Manifest.Layers.Count(layer => layer.IsVisible && layer.Text is not null),
                imported.FramesPerSecond);
            readout.Text = Loc.F("PS_SrtImported", imported.CueCount, imported.StartFrame,
                imported.EndFrame - 1, imported.FramesPerSecond);
            SetStatus(readout.Text);
        }

        void ExportProject()
        {
            if (windowClosed || !ReferenceEquals(document, owner)) return;
            IReadOnlyList<SubtitleCue> cues;
            try { cues = SrtSubtitleImportExportLibrary.ExportTextLayersToCues(owner.Snapshot); }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or ProjectFormatException)
            {
                Fail("PS_SrtExportFailed", error);
                return;
            }

            if (cues.Count == 0)
            {
                previewBox.Text = "";
                readout.Text = Loc.T("PS_SrtNothingExported");
                return;
            }

            previewBox.Text = SrtSubtitleImportExportLibrary.FormatSrt(cues);
            readout.Text = Loc.F("PS_SrtExported", cues.Count);
            SetStatus(readout.Text);
        }

        importButton.Click += (_, _) => ImportPasted();
        exportButton.Click += (_, _) => ExportProject();

        await ShowProjectDialogAsync(dialog);
    }

    // ------------------------------------------------------------------ asset audit and cleanup

    /// <summary>
    /// Motion Effects ▸ Project Asset Audit…: what the project's decoded raster table holds, what
    /// nothing references and which entries hold the same pixels, measured by
    /// <see cref="AssetDeduplicationAndCleanupLibrary.AuditAssets"/>. The two cleanups run from inside
    /// the open dialog and re-read the audit afterwards, so the counts a person watches fall rather than
    /// closing on the numbers the panel opened with.
    /// </summary>
    private async void ShowAssetCleanupDialogAsync()
    {
        StopTimelinePlayback();
        if (document is not { } owner) { SetStatus(Loc.T("PS_AssetNeedProject")); return; }
        if (ProjectEditsInFlight || projectDialogDepth > 0 || windowClosed) return;

        var canvasText = new TextBlock
        {
            FontSize = 12, Opacity = .72, TextWrapping = TextWrapping.Wrap,
        };

        var metrics = new StackPanel { Spacing = 2 };
        var (totalValue, totalRow) = PublishingMetric("PS_AssetTotal");
        var (memoryValue, memoryRow) = PublishingMetric("PS_AssetMemory");
        var (orphanValue, orphanRow) = PublishingMetric("PS_AssetOrphans");
        var (duplicateValue, duplicateRow) = PublishingMetric("PS_AssetDuplicates");
        var (missingValue, missingRow) = PublishingMetric("PS_AssetMissing");
        var (savingsValue, savingsRow) = PublishingMetric("PS_AssetSavings");
        metrics.Children.Add(totalRow); metrics.Children.Add(memoryRow);
        metrics.Children.Add(orphanRow); metrics.Children.Add(duplicateRow);
        metrics.Children.Add(missingRow); metrics.Children.Add(savingsRow);

        var cleanText = new TextBlock
        {
            Text = Loc.T("PS_AssetClean"), FontSize = 12, TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };

        var pruneButton = new Button
        {
            Name = "PublishingAssetPrune", Content = Loc.T("PS_AssetPrune"),
            Padding = new Thickness(12, 6, 12, 6),
        };
        AutomationProperties.SetAutomationId(pruneButton, pruneButton.Name);
        AutomationProperties.SetName(pruneButton, Loc.T("PS_AssetPrune"));

        var dedupeButton = new Button
        {
            Name = "PublishingAssetDedupe", Content = Loc.T("PS_AssetDedupe"),
            Padding = new Thickness(12, 6, 12, 6),
        };
        AutomationProperties.SetAutomationId(dedupeButton, dedupeButton.Name);
        AutomationProperties.SetName(dedupeButton, Loc.T("PS_AssetDedupe"));

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        actions.Children.Add(pruneButton);
        actions.Children.Add(dedupeButton);

        var actionText = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap };

        var body = new StackPanel { Spacing = 10, MinWidth = 460 };
        body.Children.Add(PublishingNote("PS_AssetIntro"));
        body.Children.Add(canvasText);
        body.Children.Add(metrics);
        body.Children.Add(cleanText);
        body.Children.Add(actions);
        body.Children.Add(PublishingNote("PS_AssetPruneHint"));
        body.Children.Add(PublishingNote("PS_AssetDedupeHint"));
        body.Children.Add(actionText);

        var dialog = new ContentDialog
        {
            Title = Loc.T("PS_AssetTitle"),
            Content = new ScrollViewer
            {
                Content = body, MaxHeight = 560,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            },
            CloseButtonText = Loc.T("PS_AssetClose"),
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = Content.XamlRoot,
        };

        // Draws one audit: the six numbers, the clean line and what each cleanup may take right now.
        bool Render()
        {
            if (!ReferenceEquals(document, owner)) return false;
            AssetAuditReport report;
            try { report = AssetDeduplicationAndCleanupLibrary.AuditAssets(owner.Snapshot); }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or ProjectFormatException)
            {
                Report(Loc.T("PS_AssetAuditFailed"), error);
                return false;
            }

            totalValue.Text = report.TotalAssetCount.ToString(CultureInfo.InvariantCulture);
            var manifest = owner.Snapshot.Manifest;
            canvasText.Text = Loc.F("PS_AssetCanvas", manifest.Width, manifest.Height, manifest.Layers.Count);
            memoryValue.Text = PublishingBytes(report.EstimatedMemoryBytes);
            orphanValue.Text = Loc.F("PS_AssetOrphanValue", report.OrphanAssetCount,
                PublishingBytes(report.OrphanBytes));
            duplicateValue.Text = Loc.F("PS_AssetDuplicateValue", report.DuplicateGroups.Count,
                report.DuplicateAssetCount);
            missingValue.Text = report.MissingAssetCount.ToString(CultureInfo.InvariantCulture);
            savingsValue.Text = PublishingBytes(report.PotentialSavingsBytes);
            cleanText.Visibility = report.IsClean ? Visibility.Visible : Visibility.Collapsed;
            // A cleanup with nothing to take stays enabled only when it can act, so a refused click is
            // not the way a person discovers the table is already clean.
            pruneButton.IsEnabled = report.OrphanAssetCount > 0;
            dedupeButton.IsEnabled = report.FoldableGroupCount > 0;
            return true;
        }

        void Fail(string key, Exception error)
        {
            string message = Loc.T(key);
            actionText.Text = message;
            Report(message, error);
        }

        pruneButton.Click += (_, _) =>
        {
            if (windowClosed || !ReferenceEquals(document, owner)) return;
            AssetCleanupResult result;
            try { result = AssetDeduplicationAndCleanupLibrary.PruneOrphanAssets(owner); }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or ProjectFormatException)
            {
                Fail("PS_AssetPruneFailed", error);
                return;
            }

            if (!result.Applied) { actionText.Text = Loc.T("PS_AssetNoChange"); return; }
            // The prune is one committed history step, so a full refresh is what keeps the canvas, the
            // layer panel and the timeline honest about the table it just shrank.
            RefreshAll();
            Render();
            actionText.Text = Loc.F("PS_AssetPruned", result.RemovedAssetCount,
                PublishingBytes(result.FreedBytes));
            SetStatus(actionText.Text);
        };

        dedupeButton.Click += (_, _) =>
        {
            if (windowClosed || !ReferenceEquals(document, owner)) return;
            AssetCleanupResult result;
            try { result = AssetDeduplicationAndCleanupLibrary.DeduplicateIdenticalAssets(owner); }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or ProjectFormatException)
            {
                Fail("PS_AssetDedupeFailed", error);
                return;
            }

            if (!result.Applied) { actionText.Text = Loc.T("PS_AssetNoChange"); return; }
            RefreshAll();
            Render();
            actionText.Text = Loc.F("PS_AssetDeduped", result.RemovedLayerCount,
                PublishingBytes(result.FreedBytes));
            SetStatus(actionText.Text);
        };

        if (!Render()) return;
        await ShowProjectDialogAsync(dialog);
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>
    /// The frame window a branding mark clips itself into: a beat of the requested length from the
    /// playhead, clamped so the half-open span stays a legal clip the library accepts even when the
    /// playhead sits on the last representable frame.
    /// </summary>
    private (int Start, int End) PublishingWindow(EditorDocument owner, double seconds)
    {
        int framesPerSecond = owner.Snapshot.Manifest.Timeline?.FramesPerSecond
            ?? WatermarkAndBrandingLibrary.DefaultFramesPerSecond;
        int span = Math.Clamp((int)Math.Round(framesPerSecond * seconds),
            WatermarkAndBrandingLibrary.MinimumClipFrames, ProjectTimeline.MaxFrames - 1);
        int start = Math.Clamp(timelineFrame, 0, ProjectTimeline.MaxFrames - span);
        return (start, start + span);
    }

    /// <summary>
    /// One explanation line under a control, in the shared dialog look. The name is spelled out rather
    /// than reusing the app's other caption helpers, so the partials never have to agree on a signature.
    /// </summary>
    private static TextBlock PublishingNote(string key) => new()
    {
        Text = Loc.T(key), FontSize = 11, Opacity = .65, TextWrapping = TextWrapping.Wrap,
    };

    /// <summary>
    /// One labelled number in the asset panel: a muted caption on the left and the measured value on the
    /// right. The row is returned with its value block so the caller can rewrite the number without
    /// rebuilding the panel.
    /// </summary>
    private static (TextBlock Value, Grid Row) PublishingMetric(string key)
    {
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var label = new TextBlock
        {
            Text = Loc.T(key), FontSize = 12, Opacity = .7, TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var value = new TextBlock
        {
            FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        Grid.SetColumn(label, 0); Grid.SetColumn(value, 1);
        row.Children.Add(label); row.Children.Add(value);
        return (value, row);
    }

    /// <summary>Byte counts as a person reads them: exact bytes below a kilobyte, then one decimal.</summary>
    private static string PublishingBytes(long bytes)
    {
        if (bytes < 1024) return bytes.ToString(CultureInfo.InvariantCulture) + " B";
        string[] units = ["KB", "MB", "GB", "TB"];
        double value = bytes;
        int unit = -1;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return value.ToString("0.#", CultureInfo.InvariantCulture) + " " + units[unit];
    }

    /// <summary>
    /// Whether pasted text is WebVTT rather than SubRip: the <c>WEBVTT</c> header is the one thing the
    /// two formats never share, and a byte-order mark or leading blank lines do not hide it.
    /// </summary>
    private static bool PublishingLooksLikeWebVtt(string text) =>
        text.TrimStart('\uFEFF', ' ', '\t', '\r', '\n')
            .StartsWith(SrtSubtitleImportExportLibrary.WebVttHeader, StringComparison.Ordinal);

    /// <summary>The resource key naming one branding mark in the picker and in the status line.</summary>
    private static string PublishingMarkKey(PublishingMarkKind kind) => kind switch
    {
        PublishingMarkKind.ChannelBug => "PS_WatermarkKindBug",
        PublishingMarkKind.DraftWatermark => "PS_WatermarkKindDraft",
        PublishingMarkKind.SocialBar => "PS_WatermarkKindSocial",
        _ => "PS_WatermarkKindSlate",
    };

    /// <summary>The mark's one-line description; that is the picker's name key plus "Hint".</summary>
    private static string PublishingHintKey(PublishingMarkKind kind) => PublishingMarkKey(kind) + "Hint";

    /// <summary>The caption of the copy field for one mark: the name, the handle or the version.</summary>
    private static string PublishingCopyHeaderKey(PublishingMarkKind kind) => kind switch
    {
        PublishingMarkKind.ChannelBug => "PS_WatermarkBugCopy",
        PublishingMarkKind.DraftWatermark => "PS_WatermarkDraftCopy",
        PublishingMarkKind.SocialBar => "PS_WatermarkHandleCopy",
        _ => "PS_WatermarkVersionCopy",
    };

    /// <summary>The example the copy field shows before anything is typed for one mark.</summary>
    private static string PublishingCopyPlaceholderKey(PublishingMarkKind kind) => kind switch
    {
        PublishingMarkKind.ChannelBug => "PS_WatermarkBugCopyPlaceholder",
        PublishingMarkKind.DraftWatermark => "PS_WatermarkDraftCopyPlaceholder",
        PublishingMarkKind.SocialBar => "PS_WatermarkHandleCopyPlaceholder",
        _ => "PS_WatermarkVersionCopyPlaceholder",
    };

    /// <summary>The display name of a corner, read from the library's hyphenated tool spelling.</summary>
    private static string PublishingCornerLabel(string corner) => Loc.T(PublishingCornerKey(corner));

    /// <summary>The resource key naming a corner, read from the library's tool spelling.</summary>
    private static string PublishingCornerKey(string corner) => corner switch
    {
        "top-left" => "PS_CornerTopLeft",
        "top-right" => "PS_CornerTopRight",
        "bottom-left" => "PS_CornerBottomLeft",
        _ => "PS_CornerBottomRight",
    };
}
