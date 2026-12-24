using System.Text;
using Compositor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

namespace Compositor.App;

/// <summary>
/// The Finish Suite entries of the motion-effects library: the five drop-in weather looks of
/// <see cref="WeatherAndEmbersLibrary"/>, the three non-clipping outer finishes of
/// <see cref="NeonStrokeLibrary"/> and the edit-list export of <see cref="TimelineEdlLibrary"/>,
/// each behind one card in the same searchable, filterable list as every other effect.
/// <para>
/// Weather is a mood rather than twenty numbers, so its dialog offers exactly the five presets, one
/// intensity slider and the frame window it derives from the playhead. The library writes a single
/// <see cref="AdjustmentKind.ParticleSystem"/> adjustment layer clipped to that window, so the
/// particles are an ordinary, editable layer afterwards — lower its opacity, retime it, delete it,
/// and one Undo takes the whole preset away.
/// </para>
/// <para>
/// The outline dialog is the one command in the app that paints <em>outside</em> a cutout: the usual
/// technique draws the band inside the layer and clips it to the layer's own bounds, which silently
/// cuts the outer half off. <see cref="NeonStrokeLibrary"/> instead reads the selected layer's alpha
/// channel, builds an exact distance field from that silhouette and paints a sibling surface grown
/// past it, so the band that falls outside the original pixels has real pixels to live in. The
/// dialog only picks which finish and how far it reaches; the cutout keeps every pixel, the new layer
/// is inserted directly under it and it inherits the cutout's clip and keys.
/// </para>
/// <para>
/// The export writes the same document the MCP tool <c>editor_export_edl</c> writes, only from the
/// open project rather than a package on disk: the timeline's cuts become a CMX 3600 edit list an NLE
/// imports or a CSV cut sheet a spreadsheet reads, and the status bar names the file that landed.
/// </para>
/// <para>
/// Every handler is a thin shell, like the other presets: it refuses early with its own status line
/// when the project, the selection or the timeline cannot carry the operation, and otherwise reports
/// what the Core call built. A refused card therefore never half-applies anything.
/// </para>
/// </summary>
public sealed partial class MainWindow
{
    // --- Weather Particles ---

    /// <summary>Seconds of timeline one weather card occupies from the playhead.</summary>
    private const double WeatherSpanSeconds = 5;

    /// <summary>
    /// The presets the picker lists, in the order the Core enum declares them: rain, snow, embers,
    /// petals and sparks.
    /// </summary>
    private static readonly WeatherParticlePreset[] WeatherPresets = [.. Enum.GetValues<WeatherParticlePreset>()];

    /// <summary>The preset the last weather dialog was confirmed with, so reopening starts there.</summary>
    private static WeatherParticlePreset lastWeatherPreset = WeatherParticlePreset.RainStorm;

    /// <summary>The intensity the last weather dialog was confirmed with, 0–1.</summary>
    private static double lastWeatherIntensity = WeatherAndEmbersLibrary.DefaultIntensity;

    // --- Sticker Outline / Neon Glow ---

    /// <summary>
    /// Alpha at which a pixel counts as part of the cutout, read from the library that draws the
    /// silhouette so the dialog's own preflight agrees with the one that decides.
    /// </summary>
    private const byte FinishSilhouetteAlpha = NeonStrokeLibrary.SilhouetteAlpha;

    /// <summary>
    /// The reach each finish starts from, in layer pixels: the contour width, the halo radius and the
    /// comic stamp offset the library publishes as its own defaults.
    /// </summary>
    private static readonly double[] FinishReachDefaults =
    [
        NeonStrokeLibrary.DefaultStrokeWidthPx,
        NeonStrokeLibrary.DefaultGlowRadiusPx,
        NeonStrokeLibrary.DefaultShadowOffsetX,
    ];

    /// <summary>
    /// The strength each finish starts from: the sticker contour has no strength (it is solid ink),
    /// so its slot is unused and the halo and the stamp carry their published defaults.
    /// </summary>
    private static readonly double[] FinishStrengthDefaults =
    [
        1,
        NeonStrokeLibrary.DefaultGlowIntensity,
        NeonStrokeLibrary.DefaultShadowOpacity,
    ];

    /// <summary>The finish the last outline dialog was confirmed with: 0 sticker, 1 glow, 2 shadow.</summary>
    private static int lastFinishMode = (int)FinishKind.StickerOutline;

    /// <summary>The reach the last outline dialog was confirmed with, in layer pixels.</summary>
    private static int lastFinishReachPx = NeonStrokeLibrary.DefaultStrokeWidthPx;

    /// <summary>The strength the last outline dialog was confirmed with, 0–1.</summary>
    private static double lastFinishStrength = NeonStrokeLibrary.DefaultGlowIntensity;

    /// <summary>The three finishes, in the order the dialog lists them.</summary>
    private enum FinishKind
    {
        /// <summary>The crisp sticker contour grown outward from the cutout.</summary>
        StickerOutline,

        /// <summary>The smooth neon halo whose brightness falls off across the reach.</summary>
        NeonOuterGlow,

        /// <summary>The hard offset comic stamp with no blur and no falloff.</summary>
        ComicDropShadow,
    }

    // --- Export EDL / Cut Sheet ---

    /// <summary>True while the export owns this window: a second click is ignored, not started twice.</summary>
    private bool finishSuiteExporting;

    // --- Library cards ---

    /// <summary>
    /// Registers the Finish Suite cards inside the motion-effects library. The library's own card and
    /// section builders arrive as delegates, so these entries join the same searchable, filterable
    /// list as every other effect instead of being a second, separately styled panel.
    /// </summary>
    /// <param name="card">The library's card builder: key, hint key, glyph, action, filter category,
    /// accent color and whether the card needs a selected drawable layer.</param>
    /// <param name="section">The library's section caption builder: caption key and filter category.</param>
    private void AddFinishSuiteCards(
        Action<string, string, string, Action, string, Windows.UI.Color, bool> card,
        Action<string, string> section)
    {
        var cyan = Tokens.Accent;
        var violet = Tokens.Accent;
        var amber = Tokens.Accent;

        section("FS_SectionFinish", "vfx");
        // Weather is scene-level: it appends its own adjustment layer over the whole composite, so the
        // card never needs a selected layer. The outline decorates the selected cutout, so it follows
        // that requirement and stays disabled without one. The export reads the timeline only.
        card("FS_Weather", "FS_WeatherHint", "\uE706", OpenWeatherParticlesDialog, "vfx", cyan, false);
        card("FS_NeonStroke", "FS_NeonStrokeHint", "\uE70F", OpenFinishStrokeDialog, "vfx", violet, true);
        card("FS_ExportEdl", "FS_ExportEdlHint", "\uE8A1", ExportEditDecisionList, "presets", amber, false);
    }

    // --- Weather Particles ---

    /// <summary>
    /// The "Weather Particles" dialog: the five presets with one intensity slider, applied as a
    /// <see cref="AdjustmentKind.ParticleSystem"/> adjustment layer clipped to a beat at the playhead.
    /// The window is shown before it is confirmed, because the clip is the one argument the reader
    /// cannot deduce from the slider.
    /// </summary>
    private async void OpenWeatherParticlesDialog()
    {
        StopTimelinePlayback();
        if (document is not { } owner) { SetStatus(Loc.T("FS_NeedProject")); return; }
        // One project dialog at a time: ShowAsync throws when another ContentDialog is up.
        if (ProjectEditsInFlight || projectDialogDepth > 0 || windowClosed) return;

        int framesPerSecond = owner.Snapshot.Manifest.Timeline?.FramesPerSecond
            ?? WeatherAndEmbersLibrary.DefaultFramesPerSecond;
        var (startFrame, endFrame) = WeatherWindow(framesPerSecond);

        var presetBox = new ComboBox
        {
            Header = Loc.T("FS_WeatherPreset"), Name = "WeatherPreset",
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetAutomationId(presetBox, presetBox.Name);
        int chosen = 0;
        for (int index = 0; index < WeatherPresets.Length; index++)
        {
            var candidate = WeatherPresets[index];
            presetBox.Items.Add(new ComboBoxItem { Content = WeatherPresetEntry(candidate), Tag = candidate });
            if (candidate == lastWeatherPreset) chosen = index;
        }
        presetBox.SelectedIndex = chosen;

        var intensitySlider = new Slider
        {
            Name = "WeatherIntensity", Minimum = 0, Maximum = 100, StepFrequency = 5,
            Value = Math.Round(Math.Clamp(lastWeatherIntensity, 0, 1) * 100), Width = 240,
        };
        AutomationProperties.SetAutomationId(intensitySlider, intensitySlider.Name);
        var intensityReadout = new TextBlock
        {
            Text = $"{Math.Round(intensitySlider.Value):0}%", FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
        };
        intensitySlider.ValueChanged += (_, args) => intensityReadout.Text = $"{Math.Round(args.NewValue):0}%";
        var intensityRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        intensityRow.Children.Add(new TextBlock
        {
            Text = Loc.T("FS_WeatherIntensity"), VerticalAlignment = VerticalAlignment.Center,
        });
        intensityRow.Children.Add(intensitySlider);
        intensityRow.Children.Add(intensityReadout);

        var body = new StackPanel { Spacing = 10, MinWidth = 440 };
        body.Children.Add(FinishCaption("FS_WeatherIntro"));
        body.Children.Add(new TextBlock
        {
            // The half-open window is named in words, because a bare "120–240" would read as 121
            // frames to somebody who did not write the library.
            Text = Loc.F("FS_WeatherWindow", startFrame, endFrame, framesPerSecond),
            FontSize = 12, Opacity = .72, TextWrapping = TextWrapping.Wrap,
        });
        body.Children.Add(presetBox);
        body.Children.Add(intensityRow);
        body.Children.Add(FinishCaption("FS_WeatherHintUndo"));

        var dialog = new ContentDialog
        {
            Title = Loc.T("FS_WeatherTitle"),
            Content = new ScrollViewer
            {
                Content = body, MaxHeight = 520,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            },
            PrimaryButtonText = Loc.T("FS_WeatherApply"),
            CloseButtonText = Loc.T("T_Dlg_Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Content.XamlRoot,
        };

        if (await ShowProjectDialogAsync(dialog) != ContentDialogResult.Primary) return;
        if (windowClosed || !ReferenceEquals(document, owner)) return;
        if (presetBox.SelectedItem is not ComboBoxItem { Tag: WeatherParticlePreset preset })
        {
            SetStatus(Loc.T("FS_WeatherRefused"));
            return;
        }

        double intensity = Math.Clamp(intensitySlider.Value / 100.0, 0, 1);
        ProjectLayerRecord? created;
        try
        {
            created = WeatherAndEmbersLibrary.ApplyWeather(owner, preset, startFrame, endFrame, intensity);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or ProjectFormatException)
        {
            Report(Loc.T("FS_WeatherFailed"), error);
            return;
        }

        // A null result is the library's refusal: a frame window it cannot clip inside the budget, a
        // layer stack already at its ceiling, or a manifest it would not validate afterwards. The
        // status line says so and nothing was written.
        if (created is null) { SetStatus(Loc.T("FS_WeatherRefused")); return; }

        lastWeatherPreset = preset;
        lastWeatherIntensity = intensity;
        SelectEditorLayer(owner, created.Id);
        ShowTimeline(true); timelinePreview.IsChecked = true; SeekTimeline(timelineFrame); RefreshAll();
        SetStatus(Loc.F("FS_WeatherApplied", WeatherPresetName(preset), startFrame, endFrame,
            Math.Round(intensity * 100)));
    }

    /// <summary>
    /// The frame window a weather card clips itself into: a beat of <see cref="WeatherSpanSeconds"/>
    /// from the playhead, clamped so the half-open span stays a legal clip the library accepts even
    /// when the playhead sits on the last representable frame.
    /// </summary>
    private (int Start, int End) WeatherWindow(int framesPerSecond)
    {
        int span = Math.Clamp((int)Math.Round(framesPerSecond * WeatherSpanSeconds),
            WeatherAndEmbersLibrary.MinimumClipFrames, ProjectTimeline.MaxFrames);
        int start = Math.Clamp(timelineFrame, 0, ProjectTimeline.MaxFrames - span);
        return (start, start + span);
    }

    /// <summary>One preset's name and its one-line description, as the picker prints them.</summary>
    private static StackPanel WeatherPresetEntry(WeatherParticlePreset preset)
    {
        var entry = new StackPanel { Spacing = 1, Padding = new Thickness(0, 4, 0, 4) };
        entry.Children.Add(new TextBlock
        {
            Text = WeatherPresetName(preset), FontSize = 13,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        });
        entry.Children.Add(new TextBlock
        {
            Text = Loc.T(WeatherPresetKey(preset) + "Hint"), FontSize = 11, Opacity = .68,
            TextWrapping = TextWrapping.Wrap,
        });
        return entry;
    }

    /// <summary>The resource key naming a preset; the hint key is that key plus "Hint".</summary>
    private static string WeatherPresetKey(WeatherParticlePreset preset) => preset switch
    {
        WeatherParticlePreset.RainStorm => "FS_WeatherRain",
        WeatherParticlePreset.SnowfallDrift => "FS_WeatherSnow",
        WeatherParticlePreset.FireEmbers => "FS_WeatherEmbers",
        WeatherParticlePreset.SakuraPetals => "FS_WeatherSakura",
        _ => "FS_WeatherSparks",
    };

    /// <summary>A preset's translated name, for the picker and for the status line.</summary>
    private static string WeatherPresetName(WeatherParticlePreset preset) => Loc.T(WeatherPresetKey(preset));

    // --- Sticker Outline / Neon Glow ---

    /// <summary>
    /// The "Sticker Outline / Neon Glow" dialog: the three finishes of
    /// <see cref="NeonStrokeLibrary"/> and the reach each one is grown by, applied to the selected
    /// transparent cutout. The dialog refuses to open for a target the library would refuse anyway —
    /// a group, an adjustment, a locked layer, or a surface with no transparent pixel for the band to
    /// grow into — so the reader learns which layer is wrong instead of getting a bare refusal.
    /// </summary>
    private async void OpenFinishStrokeDialog()
    {
        StopTimelinePlayback();
        if (document is not { } owner) { SetStatus(Loc.T("FS_NeedProject")); return; }
        if (ProjectEditsInFlight || projectDialogDepth > 0 || windowClosed) return;
        if (SelectedLayer is not { } target)
        {
            SetStatus(Loc.T("FS_NeedLayer"));
            return;
        }
        if (!CanGrowFinish(owner, target)) { SetStatus(Loc.T("FS_NeedLayer")); return; }
        if (!HasCutoutEdge(owner.Snapshot.Images[target.Id])) { SetStatus(Loc.T("FS_NeedCutout")); return; }

        Guid targetId = target.Id;
        string targetName = target.Name;

        int mode = Math.Clamp(lastFinishMode, 0, (int)FinishKind.ComicDropShadow);
        var reachValues = (double[])FinishReachDefaults.Clone();
        var strengthValues = (double[])FinishStrengthDefaults.Clone();
        // A reopened dialog starts on the finish it was last confirmed with and on that finish's own
        // numbers; the other two keep their published defaults, so a remembered 380 px halo never
        // becomes a 380 px contour.
        var (openedMin, openedMax) = FinishReachRange((FinishKind)mode);
        reachValues[mode] = Math.Clamp(lastFinishReachPx, openedMin, openedMax);
        strengthValues[mode] = Math.Clamp(lastFinishStrength, NeonStrokeLibrary.MinGlowIntensity,
            NeonStrokeLibrary.MaxGlowIntensity);

        var effectChoices = new RadioButtons
        {
            Name = "FinishStrokeEffect", Header = Loc.T("FS_StrokeEffect"),
            ItemsSource = new[]
            {
                Loc.T("FS_StrokeSticker"), Loc.T("FS_StrokeGlow"), Loc.T("FS_StrokeShadow"),
            },
            SelectedIndex = mode,
        };
        AutomationProperties.SetAutomationId(effectChoices, effectChoices.Name);

        var reachBox = new NumberBox
        {
            Name = "FinishStrokeReach", Header = Loc.T(FinishReachHeaderKey((FinishKind)mode)),
            SmallChange = 1, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetAutomationId(reachBox, reachBox.Name);

        var strengthBox = new NumberBox
        {
            Name = "FinishStrokeStrength", Header = Loc.T(FinishStrengthHeaderKey((FinishKind)mode)),
            Minimum = Math.Round(NeonStrokeLibrary.MinGlowIntensity * 100), Maximum = 100, SmallChange = 5,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetAutomationId(strengthBox, strengthBox.Name);

        var modeHint = FinishCaption(FinishModeHintKey((FinishKind)mode));

        // The reach control keeps one number per finish, so switching between the three finishes in
        // one visit never loses what was typed for another one.
        void LoadMode(int index)
        {
            var kind = (FinishKind)index;
            var (minimum, maximum) = FinishReachRange(kind);
            reachBox.Header = Loc.T(FinishReachHeaderKey(kind));
            reachBox.Minimum = minimum; reachBox.Maximum = maximum; reachBox.Value = reachValues[index];
            strengthBox.Header = Loc.T(FinishStrengthHeaderKey(kind));
            strengthBox.Value = Math.Round(strengthValues[index] * 100);
            // A solid contour has no strength at all; hiding the field says that better than leaving a
            // slider that visibly does nothing.
            strengthBox.Visibility = kind == FinishKind.StickerOutline
                ? Visibility.Collapsed : Visibility.Visible;
            modeHint.Text = Loc.T(FinishModeHintKey(kind));
        }
        void StoreMode(int index)
        {
            if (!double.IsNaN(reachBox.Value)) reachValues[index] = reachBox.Value;
            if (!double.IsNaN(strengthBox.Value)) strengthValues[index] = Math.Clamp(strengthBox.Value, 0, 100) / 100;
        }

        // Handlers go on after the initial values: RadioButtons reports the index it was given as a
        // change, which would otherwise store the defaults over the remembered numbers.
        effectChoices.SelectionChanged += (_, _) =>
        {
            if (effectChoices.SelectedIndex < 0) return;
            StoreMode(mode);
            mode = Math.Clamp(effectChoices.SelectedIndex, 0, (int)FinishKind.ComicDropShadow);
            LoadMode(mode);
        };
        LoadMode(mode);

        var body = new StackPanel { Spacing = 10, MinWidth = 440 };
        body.Children.Add(FinishCaption("FS_StrokeIntro"));
        body.Children.Add(new TextBlock
        {
            Text = Loc.F("FS_StrokeTarget", targetName), FontSize = 12,
            TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis,
        });
        body.Children.Add(effectChoices);
        body.Children.Add(modeHint);
        body.Children.Add(reachBox);
        body.Children.Add(strengthBox);
        body.Children.Add(FinishCaption("FS_StrokeHintUndo"));

        var dialog = new ContentDialog
        {
            Title = Loc.T("FS_StrokeTitle"),
            Content = new ScrollViewer
            {
                Content = body, MaxHeight = 560,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            },
            PrimaryButtonText = Loc.T("FS_StrokeApply"),
            CloseButtonText = Loc.T("T_Dlg_Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Content.XamlRoot,
        };

        if (await ShowProjectDialogAsync(dialog) != ContentDialogResult.Primary) return;
        if (windowClosed || !ReferenceEquals(document, owner)) return;

        StoreMode(mode);
        var finish = (FinishKind)mode;
        var (floor, ceiling) = FinishReachRange(finish);
        int reach = Math.Clamp((int)Math.Round(reachValues[mode]), floor, ceiling);
        double strength = Math.Clamp(strengthValues[mode], NeonStrokeLibrary.MinGlowIntensity,
            NeonStrokeLibrary.MaxGlowIntensity);

        ProjectLayerRecord? created;
        try
        {
            created = finish switch
            {
                // The published colors are the signature of each look — cobalt ink, neon cyan, near-black
                // comic ink — so the dialog spends its two numbers on the geometry instead.
                FinishKind.StickerOutline => NeonStrokeLibrary.ApplyStickerOutline(owner, targetId, reach),
                FinishKind.NeonOuterGlow => NeonStrokeLibrary.ApplyNeonOuterGlow(owner, targetId, reach,
                    color: null, intensity: strength),
                _ => NeonStrokeLibrary.ApplyComicDropShadow(owner, targetId, reach, reach,
                    shadowColor: null, opacity: strength),
            };
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or ProjectFormatException)
        {
            Report(Loc.T("FS_StrokeFailed"), error);
            return;
        }

        // A null result is the library's refusal: no transparent pixel to grow into, a surface past the
        // limits, a pixel budget already spent or a manifest that would not validate afterwards.
        if (created is null) { SetStatus(Loc.T("FS_StrokeRefused")); return; }

        lastFinishMode = mode;
        lastFinishReachPx = reach;
        lastFinishStrength = strength;
        // The cutout stays selected rather than the decoration below it: the reader is still working on
        // the sticker, and the new layer is already welded to it.
        RefreshAll();
        SetStatus(Loc.F("FS_StrokeApplied", created.Name, targetName));
    }

    /// <summary>
    /// True when <see cref="NeonStrokeLibrary"/> can grow a finish around this layer at all: an
    /// ordinary raster layer with pixels in the snapshot, no group or adjustment, and no locked
    /// pixels. The library re-checks all of it; this only keeps a dialog from opening for a target
    /// that could never be decorated.
    /// </summary>
    private static bool CanGrowFinish(EditorDocument owner, ProjectLayerRecord layer) =>
        !layer.IsGroupOrFalse && layer.Adjustment is null && layer.ImageFile is not null
        && owner.Snapshot.Images.ContainsKey(layer.Id)
        && (owner.GetLayerLocks(layer.Id) & (LayerLocks.Pixels | LayerLocks.All)) == 0;

    /// <summary>
    /// True when the surface holds both halves of a cutout: at least one pixel inside the silhouette
    /// and at least one outside it. An entirely opaque layer has no outer region for a band to grow
    /// into and an entirely transparent one has no silhouette to grow it from, so both are refused
    /// before the dialog opens rather than after it is confirmed.
    /// </summary>
    private static bool HasCutoutEdge(Surface pixels)
    {
        bool inside = false, outside = false;
        byte[] data = pixels.Pixels;
        for (int index = 3; index < data.Length; index += 4)
        {
            if (data[index] >= FinishSilhouetteAlpha)
            {
                inside = true;
                if (outside) return true;
            }
            else
            {
                outside = true;
                if (inside) return true;
            }
        }
        return false;
    }

    /// <summary>The reach range each finish accepts, mirroring the limits the library publishes.</summary>
    private static (int Minimum, int Maximum) FinishReachRange(FinishKind kind) => kind switch
    {
        FinishKind.StickerOutline => (NeonStrokeLibrary.MinStrokeWidthPx, NeonStrokeLibrary.MaxStrokeWidthPx),
        FinishKind.NeonOuterGlow => (NeonStrokeLibrary.MinGlowRadiusPx, NeonStrokeLibrary.MaxGlowRadiusPx),
        // The stamp is displaced on both axes by the same reach; a zero offset would only hide the
        // shadow behind the cutout, so the dialog starts at one pixel.
        _ => (1, NeonStrokeLibrary.MaxShadowOffsetPx),
    };

    /// <summary>The resource key naming one finish; its hint key is that key plus "Hint".</summary>
    private static string FinishModeHintKey(FinishKind kind) => kind switch
    {
        FinishKind.StickerOutline => "FS_StrokeStickerHint",
        FinishKind.NeonOuterGlow => "FS_StrokeGlowHint",
        _ => "FS_StrokeShadowHint",
    };

    /// <summary>The header the reach field carries, in that finish's own words.</summary>
    private static string FinishReachHeaderKey(FinishKind kind) => kind switch
    {
        FinishKind.StickerOutline => "FS_StrokeWidth",
        FinishKind.NeonOuterGlow => "FS_StrokeRadius",
        _ => "FS_StrokeOffset",
    };

    /// <summary>The header the strength field carries: a halo's intensity or a stamp's opacity.</summary>
    private static string FinishStrengthHeaderKey(FinishKind kind) =>
        kind == FinishKind.NeonOuterGlow ? "FS_StrokeIntensity" : "FS_StrokeOpacity";

    // --- Export EDL / Cut Sheet ---

    /// <summary>
    /// The "Export EDL / Cut Sheet" command: the timeline's cuts as a CMX 3600 edit list that
    /// Premiere Pro, DaVinci Resolve and After Effects import as a cut sequence, or as a CSV cut sheet
    /// that a spreadsheet or a shot-tracking database reads. The document comes from
    /// <see cref="TimelineEdlLibrary"/>, so the app and the MCP tool write byte-identical files for the
    /// same project; the status bar reports the path that was written.
    /// </summary>
    private async void ExportEditDecisionList()
    {
        if (finishSuiteExporting) return;
        StopTimelinePlayback(); CommitTimelineFields();
        if (document is not { } owner) { SetStatus(Loc.T("FS_NeedProject")); return; }
        if (ProjectEditsInFlight || projectDialogDepth > 0 || windowClosed) return;
        // An edit list is a cut list, so there has to be a timeline to cut. Saying that before a picker
        // opens keeps the answer about this project rather than about a file dialog.
        if (owner.Snapshot.Manifest.Timeline is not { DurationFrames: >= 1, FramesPerSecond: >= 1 } timeline)
        {
            SetStatus(Loc.T("FS_NeedTimeline"));
            return;
        }

        var formatChoices = new RadioButtons
        {
            Name = "FinishExportFormat", Header = Loc.T("FS_ExportFormat"),
            ItemsSource = new[] { Loc.T("FS_ExportFormatEdl"), Loc.T("FS_ExportFormatCsv") },
            SelectedIndex = 0,
        };
        AutomationProperties.SetAutomationId(formatChoices, formatChoices.Name);

        // The edit name starts on the library's own default, which is what a project with no name of
        // its own would export anyway; a blank field falls back to it again inside the library.
        var titleBox = new TextBox
        {
            Name = "FinishEdlTitle", Header = Loc.T("FS_ExportTitleField"),
            Text = TimelineEdlLibrary.DefaultTitle, MaxLength = 200,
        };
        AutomationProperties.SetAutomationId(titleBox, titleBox.Name);

        var body = new StackPanel { Spacing = 10, MinWidth = 440 };
        body.Children.Add(FinishCaption("FS_ExportIntro"));
        body.Children.Add(new TextBlock
        {
            Text = Loc.F("FS_ExportTimeline", timeline.DurationFrames, timeline.FramesPerSecond),
            FontSize = 12, Opacity = .72, TextWrapping = TextWrapping.Wrap,
        });
        body.Children.Add(formatChoices);
        body.Children.Add(titleBox);
        body.Children.Add(FinishCaption("FS_ExportHint"));

        var dialog = new ContentDialog
        {
            Title = Loc.T("FS_ExportTitle"),
            Content = new ScrollViewer
            {
                Content = body, MaxHeight = 520,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            },
            PrimaryButtonText = Loc.T("FS_ExportApply"),
            CloseButtonText = Loc.T("T_Dlg_Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Content.XamlRoot,
        };
        // Only the edit list carries a title, so the field leaves with the format that uses it.
        formatChoices.SelectionChanged += (_, _) =>
        {
            titleBox.Visibility = formatChoices.SelectedIndex == 1 ? Visibility.Collapsed : Visibility.Visible;
        };

        if (await ShowProjectDialogAsync(dialog) != ContentDialogResult.Primary) return;
        if (windowClosed || !ReferenceEquals(document, owner)) return;

        bool cutSheet = formatChoices.SelectedIndex == 1;
        string extension = cutSheet ? ".csv" : ".edl";
        string title = (titleBox.Text ?? "").Trim();

        var picker = new FileSavePicker
        {
            SettingsIdentifier = cutSheet ? "finishCutSheet" : "finishEdl",
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            SuggestedFileName = (cutSheet ? "cut-sheet-" : "edit-list-")
                + DateTime.Now.ToString("yyyyMMdd-HHmmss"),
        };
        picker.FileTypeChoices.Add(Loc.T(cutSheet ? "FS_FileTypeCsv" : "FS_FileTypeEdl"), new List<string> { extension });
        InitializeWithWindow(picker);

        finishSuiteExporting = true;
        try
        {
            var file = await picker.PickSaveFileAsync();
            if (file is null || windowClosed || !ReferenceEquals(document, owner)) return;

            var snapshot = owner.Snapshot;
            int events = 0;
            string text;
            try
            {
                events = TimelineEdlLibrary.ExtractShots(snapshot).Count;
                text = cutSheet
                    ? TimelineEdlLibrary.ExportCutSheetCsv(snapshot)
                    : TimelineEdlLibrary.ExportCmx3600Edl(snapshot, title);
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException)
            {
                // A frame rate outside the format's 1–120 range is the one way a timeline can be
                // un-writable; nothing was touched, so the document is exactly as the reader left it.
                Report(Loc.T("FS_ExportFailed"), error);
                return;
            }

            // An edit list is a small text document, so it is written with the same encoding the MCP
            // tool uses — UTF-8 without a byte-order mark — and an existing file there is replaced.
            await File.WriteAllTextAsync(file.Path, text, new UTF8Encoding(false));
            if (windowClosed) return;
            SetStatus(events > 0
                ? Loc.F(cutSheet ? "FS_CutSheetExported" : "FS_EdlExported", events, file.Path)
                : Loc.F("FS_ExportedEmpty", file.Path));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException)
        {
            if (!windowClosed) Report(Loc.T("FS_ExportFailed"), error);
        }
        finally
        {
            finishSuiteExporting = false;
        }
    }

    // --- Dialogs ---

    /// <summary>
    /// One explanation line under a control, in the shared dialog look. The name is spelled out rather
    /// than reusing the app's other <c>Caption</c> helper so the two partials never have to agree on a
    /// signature.
    /// </summary>
    private static TextBlock FinishCaption(string key) => new()
    {
        Text = Loc.T(key), FontSize = 12, Opacity = .72, TextWrapping = TextWrapping.Wrap,
    };
}
