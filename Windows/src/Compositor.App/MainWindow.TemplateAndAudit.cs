using Compositor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.Globalization;

namespace Compositor.App;

/// <summary>
/// The Wave 17 studio starters in the motion-effects library: the four one-click project templates of
/// <see cref="ProjectTemplateFactory"/>, the four procedural materials of
/// <see cref="ProceduralTextureLibrary"/> and the frame histogram with the exposure diagnosis of
/// <see cref="ColorHistogramAnalyzer"/>, each behind one card in the same searchable list as every
/// other effect.
/// <para>
/// The starter the card names is the one thing the dialogs do not invent: a template's canvas, rate,
/// length, segments and safe area are the library's product promise, so the dialog only chooses which
/// template and what the title placeholder says, and <see cref="ProjectTemplateFactory"/> publishes the
/// whole stack — background, title, reference folder, guides and segment markers — as exactly one Undo
/// step. The textures work the same way: the dialog picks the material, the opacity and the seed, and
/// the library paints at the canvas size it reads from the document, so the plate an editor adds here
/// and the one a tool call adds are byte-identical for the same arguments.
/// </para>
/// <para>
/// The histogram is the audit half of the same card list. It renders the frame under the playhead
/// through the compositor at a bounded width, reports the numbers a scope reports — mean luma, crushed
/// blacks, blown highlights, dynamic range and saturation — and turns them into a verdict plus the
/// native Exposure and Levels layers the automatic fix would publish. The fix runs from inside the open
/// dialog and re-reads the report, so the reader watches the verdict move rather than closing on a
/// stale one.
/// </para>
/// <para>
/// All three handlers follow the app's dialog contract: they stop playback, refuse early with their own
/// status line when the project or the document cannot carry the operation, build plain controls with
/// automation ids, and report a typed failure through <see cref="MainWindow.Report"/> rather than
/// letting an exception reach the dispatcher.
/// </para>
/// </summary>
public sealed partial class MainWindow
{
    // --- Project templates ---

    /// <summary>The template the last starter dialog was confirmed with, so reopening starts there.</summary>
    private static string lastTemplateId = ProjectTemplateFactory.YouTubeId;

    /// <summary>The title the last starter dialog was confirmed with, so reopening starts on it.</summary>
    private static string lastTemplateTitle = "";

    // --- Procedural textures ---

    /// <summary>Seconds of timeline one texture card occupies from the playhead.</summary>
    private const double TextureSpanSeconds = 6;

    /// <summary>
    /// Widest seed the dialog offers. Any integer decides the grain the same way, so the field is
    /// bounded to a range a person can read and retype rather than to the sign bit.
    /// </summary>
    private const int TextureSeedMaximum = 999_999;

    /// <summary>Narrowest seed the dialog offers; the library paints the same field for any value.</summary>
    private const int TextureSeedMinimum = 0;

    /// <summary>
    /// The opacity each material starts from: the library's own published default, so a texture added
    /// from this dialog is the texture the library documents.
    /// </summary>
    private static readonly double[] TextureOpacityDefaults =
    [
        ProceduralTextureLibrary.DefaultMetalOpacity,
        ProceduralTextureLibrary.DefaultPaperOpacity,
        ProceduralTextureLibrary.DefaultHalftoneOpacity,
        ProceduralTextureLibrary.DefaultBlueprintOpacity,
    ];

    /// <summary>
    /// The opacity the last texture dialog was confirmed with, one slot per material: a remembered 45%
    /// screen never becomes a 45% metal plate when the reader switches material in one visit.
    /// </summary>
    private static readonly double[] lastTextureOpacity = (double[])TextureOpacityDefaults.Clone();

    /// <summary>The material the last texture dialog was confirmed with.</summary>
    private static TextureKind lastTextureKind = TextureKind.BrushedMetal;

    /// <summary>The seed the last grained plate was confirmed with.</summary>
    private static int lastTextureSeed = ProceduralTextureLibrary.DefaultSeed;

    /// <summary>
    /// The four materials the texture dialog lists, in the order it lists them: the same order the
    /// library's tool advertises its kinds in.
    /// </summary>
    private enum TextureKind
    {
        /// <summary>Extruded aluminum: anisotropic brush striations under two soft highlights.</summary>
        BrushedMetal,

        /// <summary>Warm, foxed stock with fiber tooth and dust specks, read as an aged page.</summary>
        VintagePaper,

        /// <summary>A 45 degree ink lattice, 45% by default so what sits under it reads through.</summary>
        ComicHalftone,

        /// <summary>The Prussian blue engineering sheet with a major and a minor lattice.</summary>
        BlueprintGrid,
    }

    // --- Frame histogram ---

    /// <summary>How many buckets the chart folds the 256 luma levels into.</summary>
    private const int HistogramBarCount = 48;

    /// <summary>Width of one bucket's bar, in device-independent pixels.</summary>
    private const double HistogramBarWidth = 7;

    /// <summary>Height of the chart's plotting area, in device-independent pixels.</summary>
    private const double HistogramBarHeight = 86;

    // ------------------------------------------------------------------ project template

    /// <summary>
    /// Motion Effects ▸ One-Click Project Template…: the four standardized starting documents of
    /// <see cref="ProjectTemplateFactory"/> and the words their title placeholder shows. Applying one
    /// reconfigures the open project's canvas, frame rate and length and lays the template's own stack
    /// into it — dark background, centered title, safe-area reference folder with one guide per margin,
    /// and one clipped marker per segment — as a single Undo step; the artwork already in the document
    /// stays, and a template applied earlier is replaced rather than stacked on.
    /// </summary>
    private async void ShowProjectTemplateDialogAsync()
    {
        StopTimelinePlayback();
        if (document is not { } owner) { SetStatus(Loc.T("TA_NeedProject")); return; }
        // One project dialog at a time: ShowAsync throws when another ContentDialog is up.
        if (ProjectEditsInFlight || projectDialogDepth > 0 || windowClosed) return;

        var templates = ProjectTemplateFactory.GetAvailableTemplates();
        // The dialog opens on the template it was last confirmed with, which is the platform the
        // reader is working in rather than always the first row.
        int opened = 0;
        for (int index = 0; index < templates.Count; index++)
        {
            if (templates[index].Id == lastTemplateId) { opened = index; break; }
        }

        var templateChoices = new RadioButtons
        {
            Name = "TemplateProjectChoice", Header = Loc.T("TA_TemplateChoice"),
            ItemsSource = templates.Select(TemplateChoiceEntry).ToArray(), SelectedIndex = opened,
        };
        AutomationProperties.SetAutomationId(templateChoices, templateChoices.Name);

        var titleBox = new TextBox
        {
            Name = "TemplateProjectTitle", Header = Loc.T("TA_TemplateTitleField"),
            PlaceholderText = Loc.T("TA_TemplateTitlePlaceholder"), Text = lastTemplateTitle,
            MaxLength = ProjectTemplateFactory.MaxProjectTitleLength, TextWrapping = TextWrapping.Wrap,
            AcceptsReturn = false,
        };
        AutomationProperties.SetAutomationId(titleBox, titleBox.Name);
        AutomationProperties.SetName(titleBox, Loc.T("TA_TemplateTitleField"));

        // The description, the segment storyboard and the safe-area margins are three separate lines:
        // one template's copy is four segments long and another's safe area is asymmetric, so a single
        // sentence template would wrap into an unreadable block.
        var descriptionText = new TextBlock { FontSize = 12, Opacity = .72, TextWrapping = TextWrapping.Wrap };
        var segmentsText = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap };
        var safeAreaText = new TextBlock { FontSize = 12, Opacity = .72, TextWrapping = TextWrapping.Wrap };

        var body = new StackPanel { Spacing = 10, MinWidth = 440 };
        body.Children.Add(StarterCaption("TA_TemplateIntro"));
        body.Children.Add(templateChoices);
        body.Children.Add(descriptionText);
        body.Children.Add(segmentsText);
        body.Children.Add(safeAreaText);
        body.Children.Add(titleBox);
        body.Children.Add(new TextBlock
        {
            Text = Loc.T("TA_TemplateBlankTitle"), FontSize = 11, Opacity = .65, TextWrapping = TextWrapping.Wrap,
        });
        body.Children.Add(StarterCaption("TA_TemplateHintUndo"));

        var dialog = new ContentDialog
        {
            Title = Loc.T("TA_TemplateTitle"),
            Content = new ScrollViewer
            {
                Content = body, MaxHeight = 560,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            },
            PrimaryButtonText = Loc.T("TA_TemplateApply"),
            CloseButtonText = Loc.T("T_Dlg_Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Content.XamlRoot,
        };

        ProjectTemplateSpec Chosen() =>
            templates[Math.Clamp(templateChoices.SelectedIndex, 0, templates.Count - 1)];

        void LoadTemplate(ProjectTemplateSpec spec)
        {
            descriptionText.Text = Loc.T(TemplateKey(spec.Id) + "Hint");
            segmentsText.Text = Loc.F("TA_TemplateSegments", TemplateSegments(spec));
            safeAreaText.Text = Loc.F("TA_TemplateSafeArea", Percent(spec.SafeArea.Left),
                Percent(spec.SafeArea.Top), Percent(spec.SafeArea.Right), Percent(spec.SafeArea.Bottom));
        }

        // Handlers go on after the initial values: RadioButtons reports the index it was given as a
        // change, which would otherwise run the dialog before it is built.
        templateChoices.SelectionChanged += (_, _) => LoadTemplate(Chosen());
        LoadTemplate(Chosen());

        if (await ShowProjectDialogAsync(dialog) != ContentDialogResult.Primary) return;
        if (windowClosed || !ReferenceEquals(document, owner)) return;

        var chosen = Chosen();
        string title = (titleBox.Text ?? "").Trim();

        ProjectTemplateResult? applied;
        try
        {
            // A blank field is not an empty placeholder: the factory falls back to the template's own
            // display name, which tells the person looking at a fresh canvas which platform it was
            // built for.
            applied = ProjectTemplateFactory.ApplyTemplateToDocument(owner, chosen.Id, title.Length > 0 ? title : null);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or ProjectFormatException)
        {
            Report(Loc.T("TA_TemplateFailed"), error);
            return;
        }

        // A null result is the factory's refusal: a locked layer, an animation that no longer fits the
        // template's shorter timeline, or a canvas the format cannot carry. Nothing was written, and
        // there is no history entry to undo.
        if (applied is null) { SetStatus(Loc.T("TA_TemplateRefused")); return; }

        lastTemplateId = chosen.Id;
        lastTemplateTitle = title;

        // The title placeholder is what the reader came for, and it is clipped to the intro segment, so
        // the playhead moves to the first frame where it is actually on screen.
        SelectEditorLayer(owner, applied.TitleLayerId);
        ShowTimeline(true); timelinePreview.IsChecked = true; SeekTimeline(0); RefreshAll();
        SetStatus(Loc.F("TA_TemplateApplied", Loc.T(TemplateKey(chosen.Id)), chosen.Width, chosen.Height,
            applied.Segments.Count, applied.GuideCount));
    }

    /// <summary>One template's name and its canvas, as the starter picker prints them.</summary>
    private static StackPanel TemplateChoiceEntry(ProjectTemplateSpec spec)
    {
        var entry = new StackPanel { Spacing = 1, Padding = new Thickness(0, 4, 0, 4) };
        entry.Children.Add(new TextBlock
        {
            Text = Loc.T(TemplateKey(spec.Id)), FontSize = 13,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        });
        entry.Children.Add(new TextBlock
        {
            Text = Loc.F("TA_TemplateFormat", spec.Width, spec.Height, spec.FramesPerSecond,
                Seconds(spec.DurationSeconds)),
            FontSize = 11, Opacity = .68, TextWrapping = TextWrapping.Wrap,
        });
        return entry;
    }

    /// <summary>The resource key naming a template; its description key is that key plus "Hint".</summary>
    private static string TemplateKey(string templateId) => templateId switch
    {
        ProjectTemplateFactory.TikTokId => "TA_TemplateTikTok",
        ProjectTemplateFactory.BilibiliAmvId => "TA_TemplateBilibili",
        ProjectTemplateFactory.SquarePromoId => "TA_TemplateSquare",
        _ => "TA_TemplateYouTube",
    };

    /// <summary>
    /// The template's segments as one line, resolved onto the timeline grid the template actually uses:
    /// <c>Hook 0–89 · Body 90–509 · End card 510–599</c>. The half-open span the library clips with is
    /// printed as the last frame on screen, because a bare "90–510" would read as 421 frames to somebody
    /// who did not write the library.
    /// </summary>
    private static string TemplateSegments(ProjectTemplateSpec spec) => string.Join(" · ",
        spec.Segments.Select(segment => Loc.F("TA_TemplateSegment", SegmentLabel(segment.Name),
            segment.InFrame(spec.DurationFrames), segment.OutFrame(spec.DurationFrames) - 1)));

    /// <summary>The resource key naming one template segment; the library spells them in English.</summary>
    private static string SegmentLabel(string segmentName) => Loc.T(segmentName switch
    {
        "Hook" => "TA_SegHook",
        "Body" => "TA_SegBody",
        "End card" => "TA_SegEndCard",
        "Story" => "TA_SegStory",
        "Call to action" => "TA_SegCallToAction",
        "Intro" => "TA_SegIntro",
        "Verse" => "TA_SegVerse",
        "Chorus" => "TA_SegChorus",
        _ => "TA_SegOutro",
    });

    // ------------------------------------------------------------------ procedural texture

    /// <summary>
    /// Motion Effects ▸ Procedural Texture…: the four materials of <see cref="ProceduralTextureLibrary"/>
    /// — brushed metal, aged paper, a comic halftone screen and a blueprint lattice — painted at the
    /// document's canvas size over a beat at the playhead. The dialog picks the material, the layer
    /// opacity and the seed; every other argument is the library's own published default, so the plate
    /// matches what a tool call with the same three values produces.
    /// </summary>
    private async void ShowProceduralTextureDialogAsync()
    {
        StopTimelinePlayback();
        if (document is not { } owner) { SetStatus(Loc.T("TA_NeedProject")); return; }
        if (ProjectEditsInFlight || projectDialogDepth > 0 || windowClosed) return;

        int framesPerSecond = owner.Snapshot.Manifest.Timeline?.FramesPerSecond
            ?? ProceduralTextureLibrary.DefaultFramesPerSecond;
        var (startFrame, endFrame) = TextureWindow(owner);

        // One slot per material, so switching between the four in one visit never loses what was typed
        // for another one; the static array only learns what the dialog was confirmed with.
        int opened = Math.Clamp((int)lastTextureKind, 0, (int)TextureKind.BlueprintGrid);
        var opacities = (double[])lastTextureOpacity.Clone();
        int showing = opened;

        var kindChoices = new RadioButtons
        {
            Name = "TextureMaterial", Header = Loc.T("TA_TextureKind"),
            ItemsSource = new[]
            {
                Loc.T("TA_TextureMetal"), Loc.T("TA_TexturePaper"),
                Loc.T("TA_TextureHalftone"), Loc.T("TA_TextureBlueprint"),
            },
            SelectedIndex = opened,
        };
        AutomationProperties.SetAutomationId(kindChoices, kindChoices.Name);

        var opacitySlider = new Slider
        {
            Name = "TextureOpacity", Minimum = 0, Maximum = 100, StepFrequency = 5, Width = 240,
            Value = Math.Round(Math.Clamp(opacities[opened], ProceduralTextureLibrary.MinOpacity,
                ProceduralTextureLibrary.MaxOpacity) * 100),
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
            Text = Loc.T("TA_TextureOpacity"), VerticalAlignment = VerticalAlignment.Center,
        });
        opacityRow.Children.Add(opacitySlider);
        opacityRow.Children.Add(opacityReadout);

        var seedBox = new NumberBox
        {
            Name = "TextureSeed", Header = Loc.T("TA_TextureSeed"),
            Value = Math.Clamp(lastTextureSeed, TextureSeedMinimum, TextureSeedMaximum),
            Minimum = TextureSeedMinimum, Maximum = TextureSeedMaximum, SmallChange = 1,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetAutomationId(seedBox, seedBox.Name);

        var kindHint = StarterCaption(TextureHintKey(TextureKind.BrushedMetal));

        var body = new StackPanel { Spacing = 10, MinWidth = 440 };
        body.Children.Add(StarterCaption("TA_TextureIntro"));
        body.Children.Add(new TextBlock
        {
            // The half-open window is named in words, because a bare "120–480" would read as 361 frames
            // to somebody who did not write the library.
            Text = Loc.F("TA_TextureWindow", startFrame, endFrame, framesPerSecond),
            FontSize = 12, Opacity = .72, TextWrapping = TextWrapping.Wrap,
        });
        body.Children.Add(kindChoices);
        body.Children.Add(kindHint);
        body.Children.Add(opacityRow);
        body.Children.Add(seedBox);
        body.Children.Add(StarterCaption("TA_TextureHintUndo"));

        var dialog = new ContentDialog
        {
            Title = Loc.T("TA_TextureTitle"),
            Content = new ScrollViewer
            {
                Content = body, MaxHeight = 560,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            },
            PrimaryButtonText = Loc.T("TA_TextureApply"),
            CloseButtonText = Loc.T("T_Dlg_Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Content.XamlRoot,
        };

        TextureKind ChosenKind() =>
            (TextureKind)Math.Clamp(kindChoices.SelectedIndex, 0, (int)TextureKind.BlueprintGrid);

        // The noise seed for a grained material, clamped to the field's own range; a blank or cleared
        // field falls back to the seed the last grained plate was confirmed with.
        int Seed() => double.IsNaN(seedBox.Value)
            ? Math.Clamp(lastTextureSeed, TextureSeedMinimum, TextureSeedMaximum)
            : Math.Clamp((int)Math.Round(seedBox.Value), TextureSeedMinimum, TextureSeedMaximum);

        void LoadKind(TextureKind kind)
        {
            kindHint.Text = Loc.T(TextureHintKey(kind));
            // Only the plate and the stock are painted from a noise field with a seed in it: the screen
            // and the drafting sheet are exact lattices driven by their own pitch, so leaving a field
            // that visibly changes nothing would be a lie about what the material reads.
            seedBox.Visibility = kind is TextureKind.BrushedMetal or TextureKind.VintagePaper
                ? Visibility.Visible : Visibility.Collapsed;
            // Each material carries its own opacity, so a remembered 45% screen never becomes a 45%
            // metal plate: the slider shows what this material was last left at.
            opacitySlider.Value = Math.Round(Math.Clamp(opacities[(int)kind],
                ProceduralTextureLibrary.MinOpacity, ProceduralTextureLibrary.MaxOpacity) * 100);
        }

        // Handlers go on after the initial values: RadioButtons reports the index it was given as a
        // change, which would otherwise store the defaults over the remembered number.
        kindChoices.SelectionChanged += (_, _) =>
        {
            if (kindChoices.SelectedIndex < 0) return;
            // The material being left keeps whatever the slider currently shows for it.
            if (!double.IsNaN(opacitySlider.Value))
            {
                opacities[showing] = Math.Clamp(opacitySlider.Value / 100.0,
                    ProceduralTextureLibrary.MinOpacity, ProceduralTextureLibrary.MaxOpacity);
            }
            var next = ChosenKind();
            showing = (int)next;
            LoadKind(next);
        };
        LoadKind(ChosenKind());

        if (await ShowProjectDialogAsync(dialog) != ContentDialogResult.Primary) return;
        if (windowClosed || !ReferenceEquals(document, owner)) return;

        var kind = ChosenKind();
        if (!double.IsNaN(opacitySlider.Value))
        {
            opacities[(int)kind] = Math.Clamp(opacitySlider.Value / 100.0,
                ProceduralTextureLibrary.MinOpacity, ProceduralTextureLibrary.MaxOpacity);
        }
        double opacity = Math.Clamp(opacities[(int)kind], ProceduralTextureLibrary.MinOpacity,
            ProceduralTextureLibrary.MaxOpacity);
        int seed = Seed();

        ProjectLayerRecord? created;
        try
        {
            created = kind switch
            {
                TextureKind.BrushedMetal => ProceduralTextureLibrary.AddBrushedMetalTexture(owner, startFrame,
                    endFrame, baseColor: null, streakIntensity: ProceduralTextureLibrary.DefaultStreakIntensity,
                    seed: seed, opacity: opacity),
                TextureKind.VintagePaper => ProceduralTextureLibrary.AddVintagePaperTexture(owner, startFrame,
                    endFrame, paperTint: null, grainAmount: ProceduralTextureLibrary.DefaultGrainAmount,
                    seed: seed, opacity: opacity),
                TextureKind.ComicHalftone => ProceduralTextureLibrary.AddComicHalftoneTexture(owner, startFrame,
                    endFrame, dotColor: null, bgColor: null, cellSizePx: ProceduralTextureLibrary.DefaultCellSizePx,
                    dotRadiusRatio: ProceduralTextureLibrary.DefaultDotRadiusRatio, opacity: opacity),
                _ => ProceduralTextureLibrary.AddBlueprintGridTexture(owner, startFrame, endFrame,
                    majorGridPx: ProceduralTextureLibrary.DefaultMajorGridPx,
                    minorSubdivisions: ProceduralTextureLibrary.DefaultMinorSubdivisions,
                    bgColor: null, lineColor: null, opacity: opacity),
            };
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or ProjectFormatException)
        {
            Report(Loc.T("TA_TextureFailed"), error);
            return;
        }

        // A null result is the library's refusal: a frame window it cannot clip inside the budget, a
        // canvas whose plate would exceed the document pixel budget, or a manifest it would not
        // validate afterwards. Nothing was written, and there is no history entry to undo.
        if (created is null) { SetStatus(Loc.T("TA_TextureRefused")); return; }

        lastTextureKind = kind;
        lastTextureOpacity[(int)kind] = opacity;
        // A seed the chosen material never read is not a seed this dialog can honestly remember.
        if (kind is TextureKind.BrushedMetal or TextureKind.VintagePaper) lastTextureSeed = seed;

        SelectEditorLayer(owner, created.Id);
        ShowTimeline(true); timelinePreview.IsChecked = true; SeekTimeline(startFrame); RefreshAll();
        SetStatus(Loc.F("TA_TextureApplied", Loc.T(TextureNameKey(kind)), startFrame, endFrame - 1,
            Math.Round(opacity * 100)));
    }

    /// <summary>
    /// The frame window a texture card clips itself into: a beat of <see cref="TextureSpanSeconds"/>
    /// from the playhead, clamped so the half-open span stays a legal clip the library accepts even when
    /// the playhead sits on the last representable frame.
    /// </summary>
    private (int Start, int End) TextureWindow(EditorDocument owner)
    {
        int framesPerSecond = owner.Snapshot.Manifest.Timeline?.FramesPerSecond
            ?? ProceduralTextureLibrary.DefaultFramesPerSecond;
        int span = Math.Clamp((int)Math.Round(framesPerSecond * TextureSpanSeconds),
            ProceduralTextureLibrary.MinimumClipFrames, ProjectTimeline.MaxFrames);
        int start = Math.Clamp(timelineFrame, 0, ProjectTimeline.MaxFrames - span);
        return (start, start + span);
    }

    /// <summary>The resource key naming one material in the picker and in the status line.</summary>
    private static string TextureNameKey(TextureKind kind) => kind switch
    {
        TextureKind.BrushedMetal => "TA_TextureMetal",
        TextureKind.VintagePaper => "TA_TexturePaper",
        TextureKind.ComicHalftone => "TA_TextureHalftone",
        _ => "TA_TextureBlueprint",
    };

    /// <summary>The material's one-line description; that is the picker's name key plus "Hint".</summary>
    private static string TextureHintKey(TextureKind kind) => TextureNameKey(kind) + "Hint";

    // ------------------------------------------------------------------ frame histogram

    /// <summary>
    /// Motion Effects ▸ Frame Histogram &amp; Exposure…: the luma histogram of the frame under the
    /// playhead, the quality numbers <see cref="ColorHistogramAnalyzer"/> measures beside it, the
    /// exposure verdict they add up to, and the automatic fix that applies the analyzer's own
    /// recommendation as native Exposure and Levels layers. The report is re-read after a fix, so the
    /// verdict in the dialog moves instead of closing on a stale one.
    /// </summary>
    private async void ShowColorHistogramDialogAsync()
    {
        StopTimelinePlayback();
        if (document is not { } owner) { SetStatus(Loc.T("TA_NeedProject")); return; }
        if (ProjectEditsInFlight || projectDialogDepth > 0 || windowClosed) return;

        // The analyzer refuses a frame past the timeline; the playhead can be a frame or two past a
        // timeline that was just shortened, so the dialog reads the nearest frame that exists.
        int frame = owner.Snapshot.Manifest.Timeline is { DurationFrames: >= 1 } timeline
            ? Math.Clamp(timelineFrame, 0, timeline.DurationFrames - 1)
            : Math.Max(0, timelineFrame);

        var barRow = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 1, Height = HistogramBarHeight,
            VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Left,
        };
        var chart = new Border
        {
            Height = HistogramBarHeight + 4, Padding = new Thickness(2), CornerRadius = new CornerRadius(4),
            Background = Tokens.Brush(Tokens.WithAlpha(Tokens.TextPrimary, 24)),
            HorizontalAlignment = HorizontalAlignment.Left, Child = barRow,
        };

        var frameText = new TextBlock { FontSize = 12, Opacity = .72, TextWrapping = TextWrapping.Wrap };
        var verdictText = new TextBlock
        {
            FontSize = Tokens.TypeTitle, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap,
        };
        var adviceText = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap };

        var metrics = new StackPanel { Spacing = 2 };
        var (meanValue, meanRow) = HistogramMetric("TA_HistogramMean");
        var (crushedValue, crushedRow) = HistogramMetric("TA_HistogramCrushed");
        var (blownValue, blownRow) = HistogramMetric("TA_HistogramBlown");
        var (rangeValue, rangeRow) = HistogramMetric("TA_HistogramRange");
        var (saturationValue, saturationRow) = HistogramMetric("TA_HistogramSaturation");
        metrics.Children.Add(meanRow); metrics.Children.Add(crushedRow); metrics.Children.Add(blownRow);
        metrics.Children.Add(rangeRow); metrics.Children.Add(saturationRow);

        var fixButton = new Button
        {
            Content = Loc.T("TA_HistogramFix"), Padding = new Thickness(12, 6, 12, 6),
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        AutomationProperties.SetAutomationId(fixButton, "TemplateAuditAutoFix");
        AutomationProperties.SetName(fixButton, Loc.T("TA_HistogramFix"));
        var fixHint = new TextBlock { FontSize = 11, Opacity = .7, TextWrapping = TextWrapping.Wrap };

        var body = new StackPanel { Spacing = 10, MinWidth = 440 };
        body.Children.Add(StarterCaption("TA_HistogramIntro"));
        body.Children.Add(frameText);
        body.Children.Add(chart);
        body.Children.Add(verdictText);
        body.Children.Add(metrics);
        body.Children.Add(adviceText);
        body.Children.Add(fixButton);
        body.Children.Add(fixHint);

        var dialog = new ContentDialog
        {
            Title = Loc.T("TA_HistogramTitle"),
            Content = new ScrollViewer
            {
                Content = body, MaxHeight = 560,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            },
            CloseButtonText = Loc.T("TA_HistogramClose"),
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = Content.XamlRoot,
        };

        // Draws one report: the chart, the numbers, the verdict and the advice the fix would apply.
        void Render(ColorHistogramReport report)
        {
            var overview = ColorHistogramReport.Collapse(report.LumaBins, HistogramBarCount);
            int peak = overview.Length == 0 ? 0 : overview.Max();
            barRow.Children.Clear();
            for (int index = 0; index < overview.Length; index++)
            {
                double share = peak > 0 ? overview[index] / (double)peak : 0;
                barRow.Children.Add(new Border
                {
                    Width = HistogramBarWidth, Height = Math.Max(1, Math.Round(share * HistogramBarHeight)),
                    VerticalAlignment = VerticalAlignment.Bottom, CornerRadius = new CornerRadius(1),
                    Background = new SolidColorBrush(HistogramBarTone(index, overview.Length)),
                });
            }

            frameText.Text = Loc.F("TA_HistogramFrame", frame, owner.Snapshot.Manifest.Width,
                owner.Snapshot.Manifest.Height, report.Width, report.Height);
            meanValue.Text = Percent(report.MeanLuma);
            crushedValue.Text = Percent(report.CrushedBlackPercent / 100.0);
            blownValue.Text = Percent(report.BlownHighlightPercent / 100.0);
            rangeValue.Text = Loc.F("TA_HistogramStops", Seconds(report.DynamicRange));
            saturationValue.Text = Percent(report.MeanSaturation);
            verdictText.Text = Loc.T(HistogramVerdictKey(report.ExposureVerdict));
            verdictText.Foreground = new SolidColorBrush(HistogramVerdictTone(report.ExposureVerdict));
            adviceText.Text = report.NeedsCorrection
                ? Loc.F("TA_HistogramAdvice", Signed(report.RecommendedExposureDelta),
                    Signed(report.RecommendedContrastDelta))
                : Loc.T("TA_HistogramAdvised");
            fixButton.IsEnabled = report.NeedsCorrection;
            fixHint.Text = report.NeedsCorrection
                ? Loc.T("TA_HistogramFixHint") : Loc.T("TA_HistogramFixNone");
        }

        // Reads the frame as it stands now, which is what makes the fix's own click show its own
        // result instead of closing on the report the dialog opened with. A frame the analyzer refuses
        // is a report about this project, so the caller refuses to open a panel of dashes on it.
        bool Refresh()
        {
            if (!ReferenceEquals(document, owner)) return false;
            try
            {
                Render(ColorHistogramAnalyzer.AnalyzeFrame(owner, frame));
                return true;
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or ProjectFormatException)
            {
                Report(Loc.T("TA_HistogramFailed"), error);
                return false;
            }
        }

        fixButton.Click += (_, _) =>
        {
            if (!ReferenceEquals(document, owner)) return;
            bool repaired;
            try { repaired = ColorHistogramAnalyzer.ApplyAutoExposureFix(owner, frame); }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or ProjectFormatException)
            {
                Report(Loc.T("TA_HistogramFailed"), error);
                return;
            }
            // The repair is already a committed history step, so a full refresh is what keeps the
            // canvas, the layer panel and the timeline honest about the new adjustment layers.
            if (repaired) RefreshAll();
            Refresh();
            SetStatus(repaired ? Loc.F("TA_HistogramFixed", frame) : Loc.T("TA_HistogramNothingFixed"));
        };

        if (!Refresh()) return;
        await ShowProjectDialogAsync(dialog);
    }

    /// <summary>
    /// One labelled number in the histogram panel: a muted caption on the left and the measured value
    /// on the right. The row is returned with its value block so the caller can rewrite the number
    /// without rebuilding the panel.
    /// </summary>
    private static (TextBlock Value, Grid Row) HistogramMetric(string key)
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

    /// <summary>
    /// The chart's own tone ramp: steel cyan at the shadow end of the histogram and near white at the
    /// highlight end, so the bars read as an exposure ramp rather than as a row of identical swatches.
    /// </summary>
    private static Windows.UI.Color HistogramBarTone(int index, int count)
    {
        double position = count <= 1 ? 0 : index / (double)(count - 1);
        return Windows.UI.Color.FromArgb(255,
            (byte)Math.Round(64 + 175 * position),
            (byte)Math.Round(168 + 82 * position),
            (byte)Math.Round(232 + 23 * position));
    }

    /// <summary>The resource key naming one exposure verdict.</summary>
    private static string HistogramVerdictKey(string verdict) => verdict switch
    {
        ExposureVerdicts.Underexposed => "TA_VerdictUnderexposed",
        ExposureVerdicts.Overexposed => "TA_VerdictOverexposed",
        ExposureVerdicts.Clipped => "TA_VerdictClipped",
        ExposureVerdicts.Balanced => "TA_VerdictBalanced",
        _ => "TA_VerdictEmpty",
    };

    /// <summary>The verdict's own accent: green inside the band, amber at one end, crimson at both.</summary>
    private static Windows.UI.Color HistogramVerdictTone(string verdict) => verdict switch
    {
        ExposureVerdicts.Balanced => Tokens.Success,
        ExposureVerdicts.Clipped => Tokens.Danger,
        ExposureVerdicts.Empty => Tokens.TextSecondary,
        _ => Tokens.Accent,
    };

    // ------------------------------------------------------------------ helpers

    /// <summary>
    /// One explanation line under a control, in the shared dialog look. The name is spelled out rather
    /// than reusing the app's other caption helpers, so the partials never have to agree on a signature.
    /// </summary>
    private static TextBlock StarterCaption(string key) => new()
    {
        Text = Loc.T(key), FontSize = 11, Opacity = .65, TextWrapping = TextWrapping.Wrap,
    };

    /// <summary>A 0–1 share as the dialogs print it, without a trailing ".0".</summary>
    private static string Percent(double share) => Seconds(share * 100) + "%";

    /// <summary>A measurement as the dialogs print it: invariant digits so the sign and the decimal point never move.</summary>
    private static string Seconds(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>A signed difference as the advice line prints it, so a correction always shows its direction.</summary>
    private static string Signed(double value) =>
        value.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture);
}
