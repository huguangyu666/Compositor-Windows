using Compositor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.Globalization;

namespace Compositor.App;

/// <summary>
/// The Wave 20 and 21 studio suite behind three cards in the motion-effects library: the four high-click
/// covers of <see cref="ThumbnailPosterLibrary"/>, the green- and blue-screen key with its spill
/// suppression from <see cref="ChromaKeyAndDespillLibrary"/>, and the video table of contents of
/// <see cref="ChapterMarkerAndTocLibrary"/> — the <c>00:00 Title</c> list a YouTube or Bilibili description
/// carries and the <c>;FFMETADATA1</c> chapter document an FFmpeg <c>map_metadata</c> pass embeds.
/// <para>
/// Every dialog only chooses arguments; the library plans, authors and commits. A cover publishes its whole
/// stack — washes, plates, rules, type, outlines and their keyframes — as exactly one Undo step, and a key
/// rewrites one raster layer's pixels as exactly one Undo step, so a refusal leaves the document, the
/// timeline and the history untouched. That is what keeps the dialog and the MCP tool agreeing on what the
/// same request produces: the history step name, the layer names, the clip window and the bytes a key
/// writes are the library's, not the panel's.
/// </para>
/// <para>
/// The chapter panel is the one member that writes nothing at all. It detects the cuts of the open
/// timeline, formats them both ways and copies the document a person pastes into a description or hands to
/// the muxer; its two read-only previews are the only state it owns.
/// </para>
/// <para>
/// All three handlers follow the app's dialog contract: they stop playback, refuse early with their own
/// status line when the project or the selection cannot carry the operation, build plain controls with
/// automation ids, and report a typed failure through <see cref="MainWindow.Report"/> rather than letting
/// an exception reach the dispatcher. The chapter panel repeats its copy result in its own readout because
/// the status bar sits behind the open dialog.
/// </para>
/// </summary>
public sealed partial class MainWindow
{
    // --- thumbnail poster ---

    /// <summary>Seconds of timeline one cover occupies from the playhead.</summary>
    private const double StudioPosterSeconds = 3;

    /// <summary>Copy fields one cover offers: its primary line, its second line and the editorial's third.</summary>
    private const int PosterFieldSlots = 3;

    /// <summary>The four layouts <see cref="ThumbnailPosterLibrary"/> typesets, in the order the dialog lists them.</summary>
    private enum PosterKind
    {
        /// <summary>An enormous headline over an accent bar, an optional kicker above it and an ink outline.</summary>
        ImpactBold,

        /// <summary>Red and blue washes flanking a centered VS disc, with one label inside each half.</summary>
        ShowdownVs,

        /// <summary>A masthead band above and the feature title on a paper panel at the foot of the frame.</summary>
        MagazineEditorial,

        /// <summary>Four neon bars boxing the frame, a badge pill under the top bar and an outlined title.</summary>
        NeonShockFrame,
    }

    /// <summary>The layout the last poster dialog was confirmed with, so reopening starts there.</summary>
    private static PosterKind lastPosterKind = PosterKind.ImpactBold;

    /// <summary>
    /// The copy the last poster dialog was confirmed with, one slot per field per layout — that is
    /// <see cref="PosterFieldSlots"/> times the four <see cref="PosterKind"/> members. Switching between the
    /// four in a single visit never loses what was typed for another one, and a headline never comes back as
    /// a masthead.
    /// </summary>
    private static readonly string[] lastPosterCopy = new string[PosterFieldSlots * 4];

    // --- chroma key ---

    /// <summary>The two screen presets the key offers, in the order the dialog lists them.</summary>
    private enum KeyScreen
    {
        /// <summary>Pure green, the color a green cyclorama is lit to.</summary>
        Green,

        /// <summary>Pure blue, the color a blue screen is lit to.</summary>
        Blue,
    }

    /// <summary>The screen the last key dialog was confirmed with.</summary>
    private static KeyScreen lastKeyScreen = KeyScreen.Green;

    /// <summary>The tolerance the last key was confirmed with.</summary>
    private static double lastKeySimilarity = ChromaKeyAndDespillLibrary.DefaultSimilarity;

    /// <summary>The feather width the last key was confirmed with.</summary>
    private static double lastKeySmoothness = ChromaKeyAndDespillLibrary.DefaultSmoothness;

    /// <summary>The spill suppression the last key was confirmed with.</summary>
    private static double lastKeyDespill = ChromaKeyAndDespillLibrary.DefaultDespillStrength;

    // --- chapter markers ---

    /// <summary>
    /// The shortest chapter the chapter panel was last scanned with, in seconds, so reopening it starts on the
    /// length the reader settled on instead of on the library's default
    /// <see cref="ChapterMarkerAndTocLibrary.DefaultMinChapterFrames"/> frames.
    /// </summary>
    private static double lastChapterMinimumSeconds = 1;

    /// <summary>Narrowest and widest shortest chapter the chapter panel offers, in seconds.</summary>
    private const double MinChapterSeconds = .1, MaxChapterSeconds = 60;

    // ------------------------------------------------------------------ thumbnail poster

    /// <summary>
    /// Motion Effects ▸ Thumbnail Poster…: the four high-click covers of
    /// <see cref="ThumbnailPosterLibrary"/> over a beat of timeline from the playhead. The dialog picks the
    /// layout and types its copy; the library solves the whole design against this canvas — type fitted to the
    /// column it has to live in, plates and bars measured off the shorter side — and publishes it as one Undo
    /// step, so nothing here places a layer, writes a key or clips a window itself.
    /// </summary>
    private async void ShowThumbnailPosterDialogAsync()
    {
        StopTimelinePlayback();
        if (document is not { } owner) { SetStatus(Loc.T("SS_NeedProject")); return; }
        if (ProjectEditsInFlight || projectDialogDepth > 0 || windowClosed) return;

        var (startFrame, endFrame) = StudioPosterWindow(owner);
        int framesPerSecond = StudioFrameRate(owner);
        var showing = lastPosterKind;

        var kindChoices = new RadioButtons
        {
            Name = "StudioPosterKind", Header = Loc.T("SS_PosterKindHeader"),
            ItemsSource = new[]
            {
                Loc.T("SS_PosterImpact"), Loc.T("SS_PosterShowdown"),
                Loc.T("SS_PosterEditorial"), Loc.T("SS_PosterNeon"),
            },
            SelectedIndex = (int)showing,
        };
        AutomationProperties.SetAutomationId(kindChoices, kindChoices.Name);

        var kindHint = StudioNote(PosterHintKey(PosterKind.ImpactBold));

        var primaryBox = new TextBox
        {
            Name = "StudioPosterPrimary", TextWrapping = TextWrapping.Wrap, AcceptsReturn = false,
            MaxLength = ThumbnailPosterLibrary.MaxTextLength,
        };
        AutomationProperties.SetAutomationId(primaryBox, primaryBox.Name);
        var secondaryBox = new TextBox
        {
            Name = "StudioPosterSecondary", TextWrapping = TextWrapping.Wrap, AcceptsReturn = false,
            MaxLength = ThumbnailPosterLibrary.MaxTextLength,
        };
        AutomationProperties.SetAutomationId(secondaryBox, secondaryBox.Name);
        var tertiaryBox = new TextBox
        {
            Name = "StudioPosterTertiary", TextWrapping = TextWrapping.Wrap, AcceptsReturn = false,
            MaxLength = ThumbnailPosterLibrary.MaxTextLength,
        };
        AutomationProperties.SetAutomationId(tertiaryBox, tertiaryBox.Name);

        var body = new StackPanel { Spacing = 10, MinWidth = 440 };
        body.Children.Add(StudioNote("SS_PosterIntro"));
        body.Children.Add(new TextBlock
        {
            // The half-open window is named in words, because a bare "120–210" would read as 91 frames to
            // somebody who did not write the library.
            Text = Loc.F("SS_PosterWindow", startFrame, endFrame - 1, framesPerSecond),
            FontSize = 12, Opacity = .72, TextWrapping = TextWrapping.Wrap,
        });
        body.Children.Add(kindChoices);
        body.Children.Add(kindHint);
        body.Children.Add(primaryBox);
        body.Children.Add(secondaryBox);
        body.Children.Add(tertiaryBox);
        body.Children.Add(StudioNote("SS_PosterHintUndo"));

        var dialog = new ContentDialog
        {
            Title = Loc.T("SS_PosterTitle"),
            Content = new ScrollViewer
            {
                Content = body, MaxHeight = 560,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            },
            PrimaryButtonText = Loc.T("SS_PosterApply"),
            CloseButtonText = Loc.T("T_Dlg_Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Content.XamlRoot,
        };

        PosterKind ChosenKind() =>
            (PosterKind)Math.Clamp(kindChoices.SelectedIndex, 0, (int)PosterKind.NeonShockFrame);

        void LoadKind(PosterKind kind)
        {
            kindHint.Text = Loc.T(PosterHintKey(kind));
            primaryBox.Header = PosterFieldLabel(kind, 0);
            primaryBox.PlaceholderText = Loc.T(PosterFieldKey(kind, 0) + "Placeholder");
            secondaryBox.Header = PosterFieldLabel(kind, 1);
            secondaryBox.PlaceholderText = Loc.T(PosterFieldKey(kind, 1) + "Placeholder");
            tertiaryBox.Header = PosterFieldLabel(kind, 2);
            tertiaryBox.PlaceholderText = Loc.T(PosterFieldKey(kind, 2) + "Placeholder");

            // Only the editorial sets three lines — masthead, issue tag and feature title; every other
            // cover is a headline plus one supporting line, so the third field leaves with the layout.
            tertiaryBox.Visibility = kind == PosterKind.MagazineEditorial ? Visibility.Visible : Visibility.Collapsed;

            primaryBox.Text = lastPosterCopy[(int)kind * PosterFieldSlots];
            secondaryBox.Text = lastPosterCopy[(int)kind * PosterFieldSlots + 1];
            tertiaryBox.Text = lastPosterCopy[(int)kind * PosterFieldSlots + 2];
        }

        // Handlers go on after the initial values: RadioButtons reports the index it was given as a change,
        // which would otherwise store the remembered copy over itself on the way in.
        kindChoices.SelectionChanged += (_, _) =>
        {
            if (kindChoices.SelectedIndex < 0) return;
            // The layout being left keeps whatever the fields currently show for it.
            int leaving = (int)showing * PosterFieldSlots;
            lastPosterCopy[leaving] = primaryBox.Text ?? "";
            lastPosterCopy[leaving + 1] = secondaryBox.Text ?? "";
            lastPosterCopy[leaving + 2] = tertiaryBox.Text ?? "";
            var next = ChosenKind();
            showing = next;
            LoadKind(next);
        };
        LoadKind(ChosenKind());

        if (await ShowProjectDialogAsync(dialog) != ContentDialogResult.Primary) return;
        if (windowClosed || !ReferenceEquals(document, owner)) return;

        var kind = ChosenKind();
        string primary = (primaryBox.Text ?? "").Trim();
        string secondary = (secondaryBox.Text ?? "").Trim();
        string tertiary = (tertiaryBox.Text ?? "").Trim();
        // The library refuses blank copy outright, so the dialog says which line is missing before a cover
        // is built from nothing. Only the kicker is allowed to stay empty.
        bool missingCopy = (PosterFieldRequired(kind, 0) && primary.Length == 0)
            || (PosterFieldRequired(kind, 1) && secondary.Length == 0)
            || (PosterFieldRequired(kind, 2) && tertiary.Length == 0);
        if (missingCopy) { SetStatus(Loc.T("SS_PosterNeedText")); return; }

        ThumbnailPosterResult? applied;
        try
        {
            applied = kind switch
            {
                PosterKind.ImpactBold => ThumbnailPosterLibrary.ApplyImpactBoldCover(owner, primary,
                    secondary.Length > 0 ? secondary : null, startFrame, endFrame),
                PosterKind.ShowdownVs => ThumbnailPosterLibrary.ApplyShowdownVsCover(owner, primary, secondary,
                    startFrame, endFrame),
                PosterKind.MagazineEditorial => ThumbnailPosterLibrary.ApplyMagazineEditorialCover(owner, primary,
                    secondary, tertiary, startFrame, endFrame),
                _ => ThumbnailPosterLibrary.ApplyNeonShockFrameCover(owner, primary, secondary, startFrame,
                    endFrame),
            };
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or ProjectFormatException)
        {
            Report(Loc.T("SS_PosterFailed"), error);
            return;
        }

        // A null result is the library's refusal: copy that cannot be typeset in the column it has, a plate
        // the canvas is too small to hold, a layer or pixel budget the design would not fit, or a manifest it
        // would not validate afterwards. Nothing was written, and there is no history entry to undo.
        if (applied is null) { SetStatus(Loc.T("SS_PosterRefused")); return; }

        lastPosterKind = kind;
        lastPosterCopy[(int)kind * PosterFieldSlots] = primary;
        lastPosterCopy[(int)kind * PosterFieldSlots + 1] = secondary;
        lastPosterCopy[(int)kind * PosterFieldSlots + 2] = tertiary;

        // The library leaves its own primary line active, so the panel selects what the cover ends on rather
        // than guessing the top of the stack.
        if (owner.Snapshot.Manifest.ActiveLayerId is { } active) SelectEditorLayer(owner, active);
        ShowTimeline(true); timelinePreview.IsChecked = true; SeekTimeline(startFrame); RefreshAll();
        SetStatus(Loc.F("SS_PosterApplied", Loc.T(PosterNameKey(kind)), applied.StartFrame,
            applied.EndFrame - 1, applied.LayerCount, applied.KeyframeCount));
    }

    /// <summary>
    /// The frame window a cover clips itself into: a beat of <see cref="StudioPosterSeconds"/> from the
    /// playhead, clamped so the half-open span stays a legal clip the library accepts even when the playhead
    /// sits on the last representable frame.
    /// </summary>
    private (int Start, int End) StudioPosterWindow(EditorDocument owner)
    {
        int framesPerSecond = StudioFrameRate(owner);
        int span = Math.Clamp((int)Math.Round(framesPerSecond * StudioPosterSeconds),
            ThumbnailPosterLibrary.MinimumClipFrames, ProjectTimeline.MaxFrames - 1);
        int start = Math.Clamp(timelineFrame, 0, ProjectTimeline.MaxFrames - span);
        return (start, start + span);
    }

    /// <summary>The resource key naming one cover layout in the picker and in the status line.</summary>
    private static string PosterNameKey(PosterKind kind) => kind switch
    {
        PosterKind.ImpactBold => "SS_PosterImpact",
        PosterKind.ShowdownVs => "SS_PosterShowdown",
        PosterKind.MagazineEditorial => "SS_PosterEditorial",
        _ => "SS_PosterNeon",
    };

    /// <summary>The layout's one-line description; that is the picker's name key plus "Hint".</summary>
    private static string PosterHintKey(PosterKind kind) => PosterNameKey(kind) + "Hint";

    /// <summary>The caption of one copy field of one layout.</summary>
    private static string PosterFieldKey(PosterKind kind, int slot) => (kind, slot) switch
    {
        (PosterKind.ImpactBold, 0) => "SS_PosterFieldHeadline",
        (PosterKind.ImpactBold, 1) => "SS_PosterFieldKicker",
        (PosterKind.ShowdownVs, 0) => "SS_PosterFieldLeft",
        (PosterKind.ShowdownVs, 1) => "SS_PosterFieldRight",
        (PosterKind.MagazineEditorial, 0) => "SS_PosterFieldMasthead",
        (PosterKind.MagazineEditorial, 1) => "SS_PosterFieldIssue",
        (PosterKind.MagazineEditorial, 2) => "SS_PosterFieldFeature",
        (PosterKind.NeonShockFrame, 0) => "SS_PosterFieldBadge",
        _ => "SS_PosterFieldTitle",
    };

    /// <summary>
    /// Whether a field is required. The impact cover's kicker is the one line it may go without, and the
    /// third field belongs to the editorial alone: the showdown and the neon cover set two lines each, so a
    /// hidden field can never make their request look incomplete.
    /// </summary>
    private static bool PosterFieldRequired(PosterKind kind, int slot) => kind switch
    {
        PosterKind.ImpactBold => slot == 0,
        PosterKind.MagazineEditorial => slot < PosterFieldSlots,
        _ => slot < 2,
    };

    /// <summary>
    /// A copy field's caption, with the optional marker the impact cover's kicker needs: a headline reads on
    /// its own, and the cover says so instead of refusing a blank line after the fact.
    /// </summary>
    private static string PosterFieldLabel(PosterKind kind, int slot) =>
        Loc.T(PosterFieldKey(kind, slot))
        + (PosterFieldRequired(kind, slot) ? "" : " " + Loc.T("SS_PosterOptional"));

    // ------------------------------------------------------------------ chroma key

    /// <summary>
    /// Motion Effects ▸ Chroma Key…: the green- and blue-screen presets of
    /// <see cref="ChromaKeyAndDespillLibrary"/> over the selected raster layer. The dialog picks the screen
    /// and the three dials — the tolerance radius that is cut to nothing, the feather band above it and how
    /// hard the screen's spill is pulled back — and the library rewrites that layer's own pixels as one Undo
    /// step, at its own size and without moving it.
    /// </summary>
    private async void ShowChromaKeyDialogAsync()
    {
        StopTimelinePlayback();
        if (document is not { } owner) { SetStatus(Loc.T("SS_NeedProject")); return; }
        if (ProjectEditsInFlight || projectDialogDepth > 0 || windowClosed) return;
        // Every key rewrites one layer's pixels, so the panel needs a raster target before it can offer a
        // dial; the status names the layers that can carry one.
        if (SelectedLayer is not { } target || !StudioCanKey(owner, target))
        {
            SetStatus(Loc.T("SS_ChromaKeyNeedLayer"));
            return;
        }

        Guid targetId = target.Id;
        string targetName = target.Name;
        var stored = owner.Snapshot.Images.TryGetValue(targetId, out var pixels) ? pixels : null;
        int width = stored?.Width ?? 0, height = stored?.Height ?? 0;

        var showing = lastKeyScreen;

        var screenChoices = new RadioButtons
        {
            Name = "StudioKeyScreen", Header = Loc.T("SS_ChromaKeyPresetHeader"),
            ItemsSource = new[] { Loc.T("SS_ChromaKeyPresetGreen"), Loc.T("SS_ChromaKeyPresetBlue") },
            SelectedIndex = (int)showing,
        };
        AutomationProperties.SetAutomationId(screenChoices, screenChoices.Name);

        var screenHint = StudioNote(KeyScreenHintKey(showing));

        // One dial, its readout and its explanation line: the three of them share a shape, so they are built
        // once and added to the panel the dialog scrolls.
        (Slider Slider, StackPanel Panel) Dial(string name, string labelKey, string hintKey, double level)
        {
            var slider = new Slider
            {
                Name = name, Minimum = 0, Maximum = 100, StepFrequency = 1, Width = 240,
                Value = Math.Round(Math.Clamp(level, 0, 1) * 100),
            };
            AutomationProperties.SetAutomationId(slider, name);
            var readout = new TextBlock
            {
                Text = StudioPercent(slider.Value / 100), FontSize = 11, MinWidth = 44,
                VerticalAlignment = VerticalAlignment.Center,
            };
            slider.ValueChanged += (_, args) => readout.Text = StudioPercent(args.NewValue / 100);

            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            row.Children.Add(new TextBlock
            {
                Text = Loc.T(labelKey), MinWidth = 118, VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
            });
            row.Children.Add(slider);
            row.Children.Add(readout);

            var panel = new StackPanel { Spacing = 2 };
            panel.Children.Add(row);
            panel.Children.Add(StudioNote(hintKey));
            return (slider, panel);
        }

        double similarityLevel = Math.Clamp(lastKeySimilarity,
            ChromaKeyAndDespillLibrary.MinSimilarity, ChromaKeyAndDespillLibrary.MaxSimilarity);
        double smoothnessLevel = Math.Clamp(lastKeySmoothness,
            ChromaKeyAndDespillLibrary.MinSmoothness, ChromaKeyAndDespillLibrary.MaxSmoothness);
        double despillLevel = Math.Clamp(lastKeyDespill,
            ChromaKeyAndDespillLibrary.MinDespillStrength, ChromaKeyAndDespillLibrary.MaxDespillStrength);

        var (similaritySlider, similarityPanel) = Dial("StudioKeySimilarity", "SS_ChromaKeySimilarity",
            "SS_ChromaKeySimilarityHint", similarityLevel);
        var (smoothnessSlider, smoothnessPanel) = Dial("StudioKeySmoothness", "SS_ChromaKeySmoothness",
            "SS_ChromaKeySmoothnessHint", smoothnessLevel);
        var (despillSlider, despillPanel) = Dial("StudioKeyDespill", "SS_ChromaKeyDespill",
            "SS_ChromaKeyDespillHint", despillLevel);

        var body = new StackPanel { Spacing = 10, MinWidth = 460 };
        body.Children.Add(StudioNote("SS_ChromaKeyIntro"));
        body.Children.Add(new TextBlock
        {
            Text = width > 0 && height > 0
                ? Loc.F("SS_ChromaKeyTarget", targetName, width, height)
                : Loc.F("SS_ChromaKeyTargetShort", targetName),
            FontSize = 12, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis,
        });
        body.Children.Add(screenChoices);
        body.Children.Add(screenHint);
        body.Children.Add(similarityPanel);
        body.Children.Add(smoothnessPanel);
        body.Children.Add(despillPanel);
        body.Children.Add(StudioNote("SS_ChromaKeyHintUndo"));

        var dialog = new ContentDialog
        {
            Title = Loc.T("SS_ChromaKeyTitle"),
            Content = new ScrollViewer
            {
                Content = body, MaxHeight = 600,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            },
            PrimaryButtonText = Loc.T("SS_ChromaKeyApply"),
            CloseButtonText = Loc.T("T_Dlg_Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Content.XamlRoot,
        };

        KeyScreen ChosenScreen() =>
            (KeyScreen)Math.Clamp(screenChoices.SelectedIndex, 0, (int)KeyScreen.Blue);

        // The two presets key the same four dials at two colors, so switching the screen only rewrites the
        // explanation line: the numbers a person tuned for one cyc stay where they are for the other.
        screenChoices.SelectionChanged += (_, _) =>
        {
            if (screenChoices.SelectedIndex < 0) return;
            screenHint.Text = Loc.T(KeyScreenHintKey(ChosenScreen()));
        };

        if (await ShowProjectDialogAsync(dialog) != ContentDialogResult.Primary) return;
        if (windowClosed || !ReferenceEquals(document, owner)) return;

        var screen = ChosenScreen();
        double similarity = Fraction(similaritySlider), smoothness = Fraction(smoothnessSlider);
        double despill = Fraction(despillSlider);

        var options = (screen == KeyScreen.Green ? ChromaKeyOptions.GreenScreen() : ChromaKeyOptions.BlueScreen())
            with { Similarity = similarity, Smoothness = smoothness, DespillStrength = despill };

        ChromaKeyLayerResult? keyed;
        try { keyed = ChromaKeyAndDespillLibrary.ApplyChromaKeyToLayer(owner, targetId, options); }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or ProjectFormatException)
        {
            Report(Loc.T("SS_ChromaKeyFailed"), error);
            return;
        }

        // A null result is the library's refusal: the layer stopped being an editable raster — it was locked,
        // retyped or removed while the dialog was open — and nothing was written. A key that changed no byte
        // reports that too, and adds no history step.
        if (keyed is null) { SetStatus(Loc.T("SS_ChromaKeyRefused")); return; }
        if (!keyed.Changed) { SetStatus(Loc.T("SS_ChromaKeyNoChange")); return; }

        lastKeyScreen = screen;
        lastKeySimilarity = similarity;
        lastKeySmoothness = smoothness;
        lastKeyDespill = despill;

        // The key is already a committed history step, so a full refresh is what keeps the canvas, the layer
        // panel and the timeline honest about the pixels it rewrote.
        RefreshAll();
        var stats = keyed.Stats;
        SetStatus(Loc.F("SS_ChromaKeyApplied", targetName,
            StudioPercent(StudioShare(stats.KeyedTransparentPixels, stats.TotalPixels)),
            StudioPercent(StudioShare(stats.EdgeFeatherPixels, stats.TotalPixels)),
            StudioPercent(StudioShare(stats.OpaquePixels, stats.TotalPixels))));
    }

    /// <summary>
    /// Whether the document may rewrite this layer's pixels as a chroma key: the same gate
    /// <see cref="ChromaKeyAndDespillLibrary"/> applies itself — an ordinary raster layer with stored pixels,
    /// not a folder, an adjustment, live text, a shape or a web scene, and unlocked against pixel and
    /// transparency edits. Checking it here refuses before a modal panel opens on a target that cannot take
    /// one.
    /// </summary>
    private static bool StudioCanKey(EditorDocument owner, ProjectLayerRecord layer) =>
        !layer.IsGroupOrFalse && layer.Adjustment is null && layer.Text is null && layer.Shape is null
        && layer.WebScene is null && layer.ImageFile is not null
        && owner.Snapshot.Images.ContainsKey(layer.Id)
        && owner.CanEditLayer(layer.Id, LayerLocks.Pixels | LayerLocks.Transparency);

    /// <summary>The resource key describing one screen preset; the preset's name key plus "Hint".</summary>
    private static string KeyScreenHintKey(KeyScreen screen) => screen == KeyScreen.Blue
        ? "SS_ChromaKeyPresetBlueHint" : "SS_ChromaKeyPresetGreenHint";

    /// <summary>A slider's 0–100 position as the 0–1 fraction the library validates.</summary>
    private static double Fraction(Slider slider) => double.IsNaN(slider.Value) ? 0 : slider.Value / 100;

    // ------------------------------------------------------------------ chapter markers

    /// <summary>
    /// Motion Effects ▸ Chapter Markers…: the cuts <see cref="ChapterMarkerAndTocLibrary"/> detects on the
    /// open timeline, formatted as the timestamp list a YouTube or Bilibili description carries and as the
    /// <c>;FFMETADATA1</c> chapter document an FFmpeg <c>map_metadata</c> pass embeds. The panel writes
    /// nothing: it estimates no key, moves no clip and adds no history step. The shortest-chapter field
    /// re-scans on every change, so the two previews — and the verdict on whether a platform would even show
    /// the list — follow the number rather than closing on the scan the panel opened with.
    /// </summary>
    private async void ShowChapterMarkersDialogAsync()
    {
        StopTimelinePlayback();
        if (document is not { } owner) { SetStatus(Loc.T("SS_NeedProject")); return; }
        if (ProjectEditsInFlight || projectDialogDepth > 0 || windowClosed) return;

        int framesPerSecond = StudioFrameRate(owner);
        IReadOnlyList<ChapterMarker> detected = [];
        double detectedFps = framesPerSecond;

        var minimumBox = new NumberBox
        {
            Name = "StudioChapterMinimum", Header = Loc.T("SS_ChaptersMinimum"),
            Value = Math.Clamp(lastChapterMinimumSeconds, MinChapterSeconds, MaxChapterSeconds),
            Minimum = MinChapterSeconds, Maximum = MaxChapterSeconds, SmallChange = .5,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
            HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 180,
        };
        AutomationProperties.SetAutomationId(minimumBox, minimumBox.Name);

        var titleBox = new TextBox
        {
            Name = "StudioChapterTitle", Header = Loc.T("SS_ChaptersTitleField"),
            PlaceholderText = Loc.T("SS_ChaptersTitlePlaceholder"),
            Text = StudioProjectTitle(), MaxLength = ChapterMarkerAndTocLibrary.MaxTitleLength,
        };
        AutomationProperties.SetAutomationId(titleBox, titleBox.Name);

        var summaryText = new TextBlock { FontSize = 12, Opacity = .72, TextWrapping = TextWrapping.Wrap };
        var verdictText = new TextBlock
        {
            FontSize = Tokens.TypeBody, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap,
        };

        // Both documents are monospace read-outs: a timestamp list and a chapter file are text a person
        // pastes elsewhere, so the column they are written in must not reflow them.
        var timestampsPreview = new TextBox
        {
            Name = "StudioChapterTimestamps", Header = Loc.T("SS_ChaptersTimestampHeader"),
            IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, Height = 140,
            FontFamily = new FontFamily("Consolas"),
        };
        AutomationProperties.SetAutomationId(timestampsPreview, timestampsPreview.Name);
        AutomationProperties.SetName(timestampsPreview, Loc.T("SS_ChaptersTimestampHeader"));

        var metadataPreview = new TextBox
        {
            Name = "StudioChapterMetadata", Header = Loc.T("SS_ChaptersFfmpegHeader"),
            IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, Height = 140,
            FontFamily = new FontFamily("Consolas"),
        };
        AutomationProperties.SetAutomationId(metadataPreview, metadataPreview.Name);
        AutomationProperties.SetName(metadataPreview, Loc.T("SS_ChaptersFfmpegHeader"));

        var copyTimestamps = new Button
        {
            Name = "StudioChapterCopyTimestamps", Content = Loc.T("SS_ChaptersCopy"),
            Padding = new Thickness(12, 6, 12, 6),
        };
        AutomationProperties.SetAutomationId(copyTimestamps, copyTimestamps.Name);
        AutomationProperties.SetName(copyTimestamps, Loc.T("SS_ChaptersCopyTimestamps"));
        var copyMetadata = new Button
        {
            Name = "StudioChapterCopyMetadata", Content = Loc.T("SS_ChaptersCopy"),
            Padding = new Thickness(12, 6, 12, 6),
        };
        AutomationProperties.SetAutomationId(copyMetadata, copyMetadata.Name);
        AutomationProperties.SetName(copyMetadata, Loc.T("SS_ChaptersCopyMetadata"));

        var timestampActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        timestampActions.Children.Add(copyTimestamps);
        var metadataActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        metadataActions.Children.Add(copyMetadata);

        var readout = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap };

        var body = new StackPanel { Spacing = 10, MinWidth = 480 };
        body.Children.Add(StudioNote("SS_ChaptersIntro"));
        body.Children.Add(summaryText);
        body.Children.Add(minimumBox);
        body.Children.Add(StudioNote("SS_ChaptersMinimumHint"));
        body.Children.Add(verdictText);
        body.Children.Add(timestampsPreview);
        body.Children.Add(timestampActions);
        // The title sits directly above the document it feeds: it is the global metadata line of the chapter
        // file, not a property of the timestamp list a description carries.
        body.Children.Add(titleBox);
        body.Children.Add(metadataPreview);
        body.Children.Add(metadataActions);
        body.Children.Add(readout);
        body.Children.Add(StudioNote("SS_ChaptersHintReadOnly"));

        var dialog = new ContentDialog
        {
            Title = Loc.T("SS_ChaptersTitle"),
            Content = new ScrollViewer
            {
                Content = body, MaxHeight = 600,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            },
            CloseButtonText = Loc.T("SS_ChaptersClose"),
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = Content.XamlRoot,
        };

        // The shortest chapter the field asks for, in frames: the library folds starts closer together than
        // this into the chapter already running, and a trailing chapter shorter than it back into the one
        // before.
        int MinimumFrames(int fps) => double.IsNaN(minimumBox.Value)
            ? ChapterMarkerAndTocLibrary.DefaultMinChapterFrames
            : Math.Clamp((int)Math.Round(Math.Clamp(minimumBox.Value, MinChapterSeconds, MaxChapterSeconds) * fps),
                0, ProjectTimeline.MaxFrames);

        // Writes both documents from the chapters already detected. The title field only feeds the FFmpeg
        // header, so retyping it re-renders that one document instead of re-scanning the timeline.
        bool Render()
        {
            if (!ReferenceEquals(document, owner)) return false;
            string timestamps, metadata;
            try
            {
                timestamps = ChapterMarkerAndTocLibrary.FormatYouTubeChapters(detected, detectedFps);
                metadata = ChapterMarkerAndTocLibrary.FormatFfmpegMetadata(detected, detectedFps,
                    (titleBox.Text ?? "").Trim());
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or ProjectFormatException)
            {
                Report(Loc.T("SS_ChaptersFailed"), error);
                return false;
            }

            timestampsPreview.Text = timestamps;
            metadataPreview.Text = metadata;
            // A timeline with no chapter start leaves the timestamp list empty, and an empty document is not
            // something to hand to the clipboard; the chapter file always carries its header, so it stays
            // copyable even then.
            copyTimestamps.IsEnabled = timestamps.Length > 0;
            copyMetadata.IsEnabled = metadata.Length > 0;
            return true;
        }

        // Reads the timeline as it stands now, which is what makes the shortest-chapter field show its own
        // result instead of leaving the panel on the scan it opened with.
        bool Scan()
        {
            if (!ReferenceEquals(document, owner)) return false;
            int fps = StudioFrameRate(owner);
            IReadOnlyList<ChapterMarker> found;
            try
            {
                found = ChapterMarkerAndTocLibrary.DetectChaptersFromSnapshot(owner.Snapshot, MinimumFrames(fps));
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or ProjectFormatException)
            {
                Report(Loc.T("SS_ChaptersFailed"), error);
                return false;
            }

            detected = found;
            detectedFps = fps;
            int duration = owner.Snapshot.Manifest.Timeline?.DurationFrames ?? 0;
            summaryText.Text = Loc.F("SS_ChaptersTimeline", duration, fps, MinimumFrames(fps));
            readout.Text = "";

            int shortest = found.Count == 0 ? 0 : found.Min(chapter => chapter.DurationFrames);
            // Both platforms only show a chapter list once it holds enough chapters, each of them long
            // enough to jump to; saying so here is worth more than leaving the reader to find out after
            // publishing.
            bool publishable = found.Count >= ChapterMarkerAndTocLibrary.YouTubeMinimumChapters
                && shortest >= fps * ChapterMarkerAndTocLibrary.YouTubeMinimumChapterSeconds;
            double shortestSeconds = fps <= 0 ? 0 : shortest / (double)fps;
            verdictText.Text = found.Count == 0
                ? Loc.T("SS_ChaptersNone")
                : publishable
                    ? Loc.F("SS_ChaptersReady", found.Count, StudioSeconds(shortestSeconds))
                    : Loc.F("SS_ChaptersShort", found.Count, StudioSeconds(shortestSeconds),
                        ChapterMarkerAndTocLibrary.YouTubeMinimumChapters,
                        ChapterMarkerAndTocLibrary.YouTubeMinimumChapterSeconds);
            verdictText.Foreground = new SolidColorBrush(found.Count == 0
                ? Tokens.TextSecondary
                : publishable
                    ? Tokens.Success
                    : Tokens.Accent);
            return Render();
        }

        copyTimestamps.Click += (_, _) =>
        {
            if (windowClosed || !ReferenceEquals(document, owner)) return;
            readout.Text = StudioCopyText(timestampsPreview.Text ?? "")
                ? Loc.F("SS_ChaptersCopiedTimestamps", detected.Count)
                : Loc.T("SS_ChaptersCopyFailed");
            SetStatus(readout.Text);
        };

        copyMetadata.Click += (_, _) =>
        {
            if (windowClosed || !ReferenceEquals(document, owner)) return;
            readout.Text = StudioCopyText(metadataPreview.Text ?? "")
                ? Loc.F("SS_ChaptersCopiedMetadata", detected.Count)
                : Loc.T("SS_ChaptersCopyFailed");
            SetStatus(readout.Text);
        };

        // Handlers go on after the initial values, so building the panel does not scan the timeline twice.
        minimumBox.ValueChanged += (_, _) => Scan();
        titleBox.TextChanged += (_, _) => Render();

        if (!Scan()) return;
        await ShowProjectDialogAsync(dialog);
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>
    /// The video title the chapter metadata starts on: the project folder's name, which is the name the
    /// window's own title bar shows, and blank while the project has never been saved. A blank field is not
    /// an empty <c>title=</c> line — the library omits the global entry and writes the chapters alone.
    /// </summary>
    private string StudioProjectTitle() => projectPath is null
        ? ""
        : System.IO.Path.GetFileName(projectPath.TrimEnd(System.IO.Path.DirectorySeparatorChar));

    /// <summary>
    /// The document's own frame rate, or the studio suite's fallback when the project has no timeline yet or
    /// carries a rate the format's own 1–120 range would refuse: the rate <see cref="ThumbnailPosterLibrary"/>
    /// publishes, which is 30, the same rate the app authors a new timeline at.
    /// </summary>
    private static int StudioFrameRate(EditorDocument owner) =>
        owner.Snapshot.Manifest.Timeline is { FramesPerSecond: >= 1 and <= ChapterMarkerAndTocLibrary.MaxFramesPerSecond } timeline
            ? timeline.FramesPerSecond
            : ThumbnailPosterLibrary.DefaultFramesPerSecond;

    /// <summary>
    /// One explanation line under a control, in the shared dialog look. The name is spelled out rather than
    /// reusing the app's other caption helpers, so the partials never have to agree on a signature.
    /// </summary>
    private static TextBlock StudioNote(string key) => new()
    {
        Text = Loc.T(key), FontSize = 11, Opacity = .65, TextWrapping = TextWrapping.Wrap,
    };

    /// <summary>A 0–1 share as the dialogs print it, without a trailing ".0".</summary>
    private static string StudioPercent(double share) =>
        (double.IsFinite(share) ? Math.Clamp(share, 0, 1) : 0).ToString("0.#", CultureInfo.InvariantCulture) + "%";

    /// <summary>A measurement in seconds as the dialogs print it, invariant so the decimal point never moves.</summary>
    private static string StudioSeconds(double value) =>
        (double.IsFinite(value) ? Math.Max(0, value) : 0).ToString("0.#", CultureInfo.InvariantCulture);

    /// <summary>One of three pixel counts as a share of the whole, 0 when the picture is empty.</summary>
    private static double StudioShare(int count, int total) => total <= 0 ? 0 : (double)count / total;

    /// <summary>
    /// Puts text on the system clipboard through the OLE (WinForms) clipboard the rest of the app writes
    /// through. False when the clipboard is held by another process or the text is empty, which the panel
    /// reports rather than letting an exception reach the dispatcher.
    /// </summary>
    private static bool StudioCopyText(string text)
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
