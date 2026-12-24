using Compositor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

namespace Compositor.App;

/// <summary>
/// The Cinema Suite entries: the film-LUT picker, the two widescreen flares and the storyboard
/// contact sheet export, wired to the three Core libraries that shipped for them.
/// <para>
/// <see cref="FilmLutLibrary"/> bakes one of six cinema looks — or a standard <c>.cube</c> file — onto
/// a graded copy of the selected layer, so the dialog only has to choose which table and how strong
/// the blend is; the source pixels are never touched and the whole look is one undo step.
/// <see cref="OpticalFlareLibrary"/> paints its streaks and leaks as ordinary Screen and LinearDodge
/// layers, so a flare card adds light at the playhead without hiding what is already on the canvas.
/// <see cref="ContactSheetExporter"/> renders the timeline through <see cref="CanvasCompositor"/>,
/// which is why the sheet shows the document's real output instead of a layer thumbnail.
/// </para>
/// <para>
/// Every handler is a thin shell: it refuses early with its own status message when the selection,
/// the timeline or the pixel budget cannot carry the operation, and then reports either what the
/// Core call built or the exception it threw. A refused card therefore never half-applies a look.
/// </para>
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>Cells across the exported storyboard contact sheet.</summary>
    private const int ContactSheetColumns = 4;

    /// <summary>Cells down the exported storyboard contact sheet.</summary>
    private const int ContactSheetRows = 3;

    /// <summary>Cell width of the exported sheet, in pixels: four of them make a 2560-pixel sheet.</summary>
    private const int ContactSheetCellWidth = 640;

    /// <summary>Cell height of the exported sheet, in pixels: three of them make a 1080-pixel sheet.</summary>
    private const int ContactSheetCellHeight = 360;

    /// <summary>The strength the last LUT dialog was confirmed with, kept for the session.</summary>
    private static double lastFilmLutStrength = FilmLutLibrary.DefaultStrength;

    /// <summary>The look the last LUT dialog was confirmed with, so reopening it starts there.</summary>
    private static FilmLutPreset lastFilmLutPreset = FilmLutLibrary.All[0];

    /// <summary>True while a contact sheet is being written; a second click is ignored, not started.</summary>
    private bool contactSheetExporting;

    // --- Library cards ---

    /// <summary>
    /// Registers the Cinema Suite cards inside the motion-effects library. The library's own card and
    /// section builders arrive as delegates, so these entries join the same searchable, filterable
    /// list as every other effect instead of being a second, separately styled panel.
    /// </summary>
    /// <param name="card">The library's card builder: key, hint key, glyph, action, filter category,
    /// accent color and whether the card needs a selected drawable layer.</param>
    /// <param name="section">The library's section caption builder: caption key and filter category.</param>
    private void AddCinemaSuiteCards(
        Action<string, string, string, Action, string, Windows.UI.Color, bool> card,
        Action<string, string> section)
    {
        var gold = Tokens.Accent;
        var cyan = Tokens.Accent;
        var crimson = Tokens.Accent;
        var violet = Tokens.Accent;

        section("CS_SectionCinema", "grades");
        // Only the LUT grades an existing layer, so only it follows the layer requirement; the two
        // flares and the sheet are document-level and need nothing but an open project.
        card("CS_Lut", "CS_LutHint", "\uE790", OpenFilmLutDialog, "grades", gold, true);
        card("CS_Streak", "CS_StreakHint", "\uE945", ApplyWidescreenAnamorphicStreak, "vfx", cyan, false);
        card("CS_Leak", "CS_LeakHint", "\uE706", ApplyPrismLightLeak, "vfx", violet, false);
        card("CS_ContactSheet", "CS_ContactSheetHint", "\uE8A1", ExportStoryboardContactSheet, "presets", crimson, false);
    }

    // --- Film LUT picker ---

    /// <summary>
    /// Opens the "Film LUT Look" dialog: the six baked looks, an optional external <c>.cube</c> file
    /// and the strength slider, applied to the selected layer. The primary button stays disabled
    /// while the external source is chosen without a loaded table, so Apply can never reach
    /// <see cref="FilmLutLibrary"/> with nothing to bake.
    /// </summary>
    private async void OpenFilmLutDialog()
    {
        StopTimelinePlayback();
        if (document is not { } owner) { SetStatus(Loc.T("CS_NeedProject")); return; }
        // One project dialog at a time: ShowAsync throws when another ContentDialog is up.
        if (ProjectEditsInFlight || projectDialogDepth > 0) return;
        if (SelectedLayer is not { } target || !CanGradeWithFilmLut(owner, target))
        {
            SetStatus(Loc.T("CS_NeedLayer"));
            return;
        }

        Guid targetId = target.Id;
        string targetName = target.Name;

        var presetBox = new ComboBox
        {
            Header = Loc.T("CS_LutPreset"), Name = "CinemaLutPreset",
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetAutomationId(presetBox, presetBox.Name);
        int chosen = 0, ordinal = 0;
        foreach (var preset in FilmLutLibrary.All)
        {
            var entry = new StackPanel { Spacing = 1, Padding = new Thickness(0, 4, 0, 4) };
            entry.Children.Add(new TextBlock
            {
                Text = FilmLutLibrary.DisplayName(preset), FontSize = 13,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            });
            entry.Children.Add(new TextBlock
            {
                Text = FilmLutLibrary.Description(preset), FontSize = 11, Opacity = .68,
                TextWrapping = TextWrapping.Wrap,
            });
            presetBox.Items.Add(new ComboBoxItem { Content = entry, Tag = preset });
            if (preset == lastFilmLutPreset) chosen = ordinal;
            ordinal++;
        }
        presetBox.SelectedIndex = chosen;

        var browseButton = new Button
        {
            Content = Loc.T("CS_LutBrowse"), Name = "CinemaLutBrowse",
            Padding = new Thickness(12, 5, 12, 5), IsEnabled = false,
        };
        AutomationProperties.SetAutomationId(browseButton, browseButton.Name);
        AutomationProperties.SetName(browseButton, Loc.T("CS_LutBrowse"));

        var fileText = new TextBlock
        {
            Text = Loc.T("CS_LutNoExternal"), FontSize = 11, Opacity = .7, IsTextSelectionEnabled = true,
            TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
        };
        var fileRow = new Grid { ColumnSpacing = 8 };
        fileRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        fileRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(browseButton, 0); Grid.SetColumn(fileText, 1);
        fileRow.Children.Add(browseButton); fileRow.Children.Add(fileText);

        var builtInRadio = new RadioButton
        {
            Content = Loc.T("CS_LutBuiltIn"), GroupName = "CinemaLutSource", IsChecked = true,
            Name = "CinemaLutBuiltIn", MinWidth = 0,
        };
        var externalRadio = new RadioButton
        {
            Content = Loc.T("CS_LutExternal"), GroupName = "CinemaLutSource",
            Name = "CinemaLutExternal", MinWidth = 0,
        };
        AutomationProperties.SetAutomationId(builtInRadio, builtInRadio.Name);
        AutomationProperties.SetAutomationId(externalRadio, externalRadio.Name);
        var sourceRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        sourceRow.Children.Add(builtInRadio); sourceRow.Children.Add(externalRadio);

        var infoText = new TextBlock
        {
            FontSize = 11, Opacity = .7, TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };

        var strengthSlider = new Slider
        {
            Minimum = 0, Maximum = 100, StepFrequency = 5,
            Value = Math.Round(Math.Clamp(lastFilmLutStrength, 0, 1) * 100),
            Width = 240, Name = "CinemaLutStrength",
        };
        AutomationProperties.SetAutomationId(strengthSlider, strengthSlider.Name);
        var strengthText = new TextBlock
        {
            Text = $"{Math.Round(strengthSlider.Value):0}%", FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
        };
        strengthSlider.ValueChanged += (_, args) => strengthText.Text = $"{Math.Round(args.NewValue):0}%";
        var strengthRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        strengthRow.Children.Add(new TextBlock
        {
            Text = Loc.T("CS_LutStrength"), VerticalAlignment = VerticalAlignment.Center,
        });
        strengthRow.Children.Add(strengthSlider);
        strengthRow.Children.Add(strengthText);

        // The parsed table and the path it came from travel together: the dialog names the look from
        // the table's own TITLE line and falls back to the file name when the file carried none.
        CubeLut3D? loadedCube = null;
        string? loadedCubePath = null;
        ContentDialog? dialog = null;

        void UpdatePrimary()
        {
            if (dialog is null) return;
            dialog.IsPrimaryButtonEnabled = builtInRadio.IsChecked == true || loadedCube is not null;
        }

        // Both source rows stay on screen and only their controls change state, so the dialog never
        // jumps in height while the reader compares the built-in looks with a file they just picked.
        builtInRadio.Checked += (_, _) => { presetBox.IsEnabled = true; browseButton.IsEnabled = false; UpdatePrimary(); };
        externalRadio.Checked += (_, _) => { presetBox.IsEnabled = false; browseButton.IsEnabled = true; UpdatePrimary(); };

        browseButton.Click += async (_, _) =>
        {
            try
            {
                var picker = new FileOpenPicker
                {
                    ViewMode = PickerViewMode.List,
                    SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                };
                picker.FileTypeFilter.Add(".cube");
                InitializeWithWindow(picker);
                var file = await picker.PickSingleFileAsync();
                if (file is null || windowClosed) return;
                var cube = CubeLut3D.Load(file.Path);
                loadedCube = cube;
                loadedCubePath = file.Path;
                fileText.Text = file.Path;
                infoText.Text = Loc.F("CS_LutCubeLoaded",
                    cube.Title ?? System.IO.Path.GetFileNameWithoutExtension(file.Path), cube.Size);
                infoText.Visibility = Visibility.Visible;
            }
            catch (Exception error)
            {
                // A malformed table, an unreadable file and a picker that fails are one answer to
                // the reader: nothing was loaded. The message names the problem and the dialog stays
                // up, so a half-read .cube can never reach the document.
                loadedCube = null;
                loadedCubePath = null;
                fileText.Text = Loc.T("CS_LutNoExternal");
                infoText.Text = Loc.F("CS_LutCubeInvalid", error.Message);
                infoText.Visibility = Visibility.Visible;
            }
            UpdatePrimary();
        };

        var body = new StackPanel { Spacing = 10, MinWidth = 420 };
        body.Children.Add(new TextBlock
        {
            Text = Loc.T("CS_LutIntro"), FontSize = 12, Opacity = .72, TextWrapping = TextWrapping.Wrap,
        });
        body.Children.Add(new TextBlock
        {
            Text = Loc.F("CS_LutTarget", targetName), FontSize = 12,
            TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis,
        });
        body.Children.Add(sourceRow);
        body.Children.Add(presetBox);
        body.Children.Add(fileRow);
        body.Children.Add(infoText);
        body.Children.Add(strengthRow);
        body.Children.Add(new TextBlock
        {
            Text = Loc.T("CS_LutHintUndo"), FontSize = 11, Opacity = .65, TextWrapping = TextWrapping.Wrap,
        });

        dialog = new ContentDialog
        {
            Title = Loc.T("CS_LutTitle"),
            Content = new ScrollViewer
            {
                Content = body, MaxHeight = 520,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            },
            PrimaryButtonText = Loc.T("CS_LutApply"),
            CloseButtonText = Loc.T("T_Dlg_Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Content.XamlRoot,
        };
        UpdatePrimary();
        if (await ShowProjectDialogAsync(dialog) != ContentDialogResult.Primary) return;
        if (windowClosed || !ReferenceEquals(document, owner)) return;

        bool external = externalRadio.IsChecked == true;
        double strength = Math.Clamp(strengthSlider.Value / 100.0, 0, 1);
        ProjectLayerRecord? created;
        string lookName;
        try
        {
            if (external)
            {
                if (loadedCube is not { } cube || string.IsNullOrWhiteSpace(loadedCubePath))
                {
                    SetStatus(Loc.T("CS_LutNeedFile"));
                    return;
                }
                lookName = cube.Title ?? System.IO.Path.GetFileNameWithoutExtension(loadedCubePath);
                created = FilmLutLibrary.ApplyCubeLut(owner, targetId, cube, null, strength);
            }
            else
            {
                if (presetBox.SelectedItem is not ComboBoxItem { Tag: FilmLutPreset preset })
                {
                    SetStatus(Loc.T("CS_LutFailed"));
                    return;
                }
                lastFilmLutPreset = preset;
                lookName = FilmLutLibrary.DisplayName(preset);
                created = FilmLutLibrary.ApplyPresetLut(owner, targetId, preset, strength);
            }
        }
        catch (Exception error) when (error is FormatException or ArgumentException
            or InvalidOperationException or ProjectFormatException)
        {
            Report(Loc.T("CS_LutFailed"), error);
            return;
        }

        // A null result is the library's refusal: a group, an adjustment, locked pixels or a pixel
        // budget that cannot hold the graded copy. The status line says so and nothing was written.
        if (created is null) { SetStatus(Loc.T("CS_Refused")); return; }

        lastFilmLutStrength = strength;
        SelectEditorLayer(owner, created.Id);
        RefreshAll();
        SetStatus(Loc.F("CS_LutApplied", lookName, Math.Round(strength * 100)));
    }

    /// <summary>
    /// True when <see cref="FilmLutLibrary"/> can bake a look onto this layer at all: an ordinary
    /// raster layer with pixels in the snapshot, no group, adjustment, editable text or web scene,
    /// and no locked pixels. The library re-checks all of it; this only keeps a dialog from opening
    /// for a target that can never be graded.
    /// </summary>
    private static bool CanGradeWithFilmLut(EditorDocument owner, ProjectLayerRecord layer) =>
        !layer.IsGroupOrFalse && layer.Adjustment is null && layer.Text is null && layer.WebScene is null
        && owner.Snapshot.Images.ContainsKey(layer.Id)
        && (owner.GetLayerLocks(layer.Id) & (LayerLocks.Pixels | LayerLocks.All)) == 0;

    // --- Widescreen flares ---

    /// <summary>
    /// Cinema Scope anamorphic streak over one authored beat at the playhead, centered on the
    /// selected layer when there is one and on the frame otherwise, so the flare crosses the light
    /// source the shot was built around.
    /// </summary>
    private void ApplyWidescreenAnamorphicStreak()
    {
        StopTimelinePlayback();
        if (document is not { } owner) { SetStatus(Loc.T("CS_NeedProject")); return; }
        if (ProjectEditsInFlight) return;

        var (start, end) = CinemaFlareWindow(owner);
        double xFrac = .5, yFrac = .46;
        if (SelectedLayer is { Adjustment: null } layer)
        {
            xFrac = Math.Clamp(layer.Transform.Center.X / Math.Max(1, owner.Snapshot.Manifest.Width), 0, 1);
            yFrac = Math.Clamp(layer.Transform.Center.Y / Math.Max(1, owner.Snapshot.Manifest.Height), 0, 1);
        }

        // The default cyan halo and the default reach: the card is the one-click version of the
        // preset, and the flare's own crimson band and white core are the optical signature.
        var flare = OpticalFlareLibrary.ApplyAnamorphicStreak(owner, xFrac, yFrac, start, end,
            color: null, intensity: OpticalFlareLibrary.DefaultStreakIntensity,
            streakWidthFrac: OpticalFlareLibrary.DefaultStreakWidthFrac);
        if (flare is null) { SetStatus(Loc.T("CS_Refused")); return; }
        FinishCinemaFlare(owner, flare, Loc.F("CS_StreakApplied", start, end));
    }

    /// <summary>
    /// Prism light leak: the warm orange-to-cyan edge glow that burns in from one side of the frame,
    /// over the same beat the streak uses.
    /// </summary>
    private void ApplyPrismLightLeak()
    {
        StopTimelinePlayback();
        if (document is not { } owner) { SetStatus(Loc.T("CS_NeedProject")); return; }
        if (ProjectEditsInFlight) return;

        var (start, end) = CinemaFlareWindow(owner);
        var leak = OpticalFlareLibrary.ApplyPrismLightLeak(owner, start, end,
            fromLeft: true, intensity: OpticalFlareLibrary.DefaultLeakIntensity);
        if (leak is null) { SetStatus(Loc.T("CS_Refused")); return; }
        FinishCinemaFlare(owner, leak, Loc.F("CS_LeakApplied", start, end));
    }

    /// <summary>
    /// The frame window a flare card occupies: from the playhead through roughly a second and a half
    /// of the document frame rate, clamped so the clip stays a legal, animatable span inside the
    /// timeline budget even when the playhead sits on the last frame.
    /// </summary>
    private (int Start, int End) CinemaFlareWindow(EditorDocument owner)
    {
        int fps = owner.Snapshot.Manifest.Timeline?.FramesPerSecond ?? 30;
        int span = Math.Clamp((int)Math.Round(fps * 1.6), 6, 600);
        int start = Math.Clamp(timelineFrame, 0, Math.Max(0, ProjectTimeline.MaxFrames - span - 2));
        return (start, start + span);
    }

    /// <summary>Selects the flare the library just committed and brings the canvas up to date.</summary>
    private void FinishCinemaFlare(EditorDocument owner, ProjectLayerRecord flare, string status)
    {
        SelectEditorLayer(owner, flare.Id);
        ShowTimeline(true); timelinePreview.IsChecked = true; SeekTimeline(timelineFrame); RefreshAll();
        SetStatus(status);
    }

    // --- Storyboard contact sheet ---

    /// <summary>
    /// The "Export Contact Sheet (PNG)…" command: twelve evenly spaced frames of the current timeline
    /// laid out 4 × 3 at 640 × 360 a cell — a 2560 × 1080 review sheet — written through
    /// <see cref="ContactSheetExporter"/>, which composites every cell from the real document and
    /// stamps it with the frame number and its time. The status bar reports the path that was written.
    /// </summary>
    private async void ExportStoryboardContactSheet()
    {
        if (contactSheetExporting) return;
        StopTimelinePlayback(); CommitTimelineFields();
        if (document is not { } owner) { SetStatus(Loc.T("CS_NeedProject")); return; }
        if (ProjectEditsInFlight || IsFileImporting || timelineExporting) return;
        // The exporter needs a timeline to know what to sample; say so before a picker opens so the
        // answer is about this project rather than about a file dialog.
        if (owner.Snapshot.Manifest.Timeline is not { DurationFrames: >= 1, FramesPerSecond: >= 1 })
        {
            SetStatus(Loc.T("CS_NeedTimeline"));
            return;
        }

        var picker = new FileSavePicker
        {
            SettingsIdentifier = "cinemaContactSheet",
            SuggestedStartLocation = PickerLocationId.PicturesLibrary,
            SuggestedFileName = "contact-sheet-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"),
        };
        picker.FileTypeChoices.Add(Loc.T("M_FileTypePng"), new List<string> { ".png" });
        InitializeWithWindow(picker);
        var file = await picker.PickSaveFileAsync();
        if (file is null || windowClosed || !ReferenceEquals(document, owner)) return;

        var options = new ContactSheetOptions
        {
            Columns = ContactSheetColumns,
            Rows = ContactSheetRows,
            CellWidth = ContactSheetCellWidth,
            CellHeight = ContactSheetCellHeight,
            SampleMode = ContactSheetSampleMode.Even,
            StampFrameBadge = true,
        };
        var snapshot = owner.Snapshot;
        contactSheetExporting = true;
        SetBusy(true);
        SetStatus(Loc.F("CS_ContactSheetExporting", ContactSheetColumns, ContactSheetRows));
        try
        {
            // Compositing twelve frames is pure CPU work over an immutable snapshot, so it runs off
            // the UI thread and the window keeps painting while the sheet is built and encoded.
            string path = await Task.Run(
                () => ContactSheetExporter.ExportContactSheetPngAsync(snapshot, file.Path, options));
            if (!windowClosed) SetStatus(Loc.F("CS_ContactSheetExported", path));
        }
        catch (Exception error)
        {
            if (!windowClosed) Report(Loc.T("CS_ContactSheetFailed"), error);
        }
        finally
        {
            contactSheetExporting = false;
            if (!windowClosed) SetBusy(false);
        }
    }
}
