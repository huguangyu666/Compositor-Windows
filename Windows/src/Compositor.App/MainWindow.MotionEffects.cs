using Compositor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace Compositor.App;

public sealed partial class MainWindow
{
    private ToggleButton motionLibraryTab = null!;
    private ScrollViewer motionLibraryHost = null!;
    private FrameworkElement motionLibraryListHost = null!, motionLibraryFooter = null!;
    private bool showMotionLibrary, updatingMotionPanel;
    private EditorDocument? motionPanelOwner;
    private Guid? motionPanelLayer;
    private LayerMotionEffects? motionPanelSettings;
    private readonly List<Button> motionApplyButtons = [];
    private readonly List<Button> sceneVfxButtons = [];
    private Panel? motionImageInspectorHost;
    private StackPanel? timelineMotionEffectsHost;

    private void InitializeTimelineMotionEffects(StackPanel details)
    {
        timelineMotionEffectsHost = new StackPanel(); details.Children.Add(timelineMotionEffectsHost);
        MoveMotionEffectsInspector();
    }

    private void MoveMotionEffectsInspector()
    {
        if (MotionEffectsGuard is null) return;
        // Collapsed inspector content can have no visual Parent. Its owning collection
        // remains available before the scroll viewer realizes its content.
        motionImageInspectorHost ??= (Panel)LayerPropertiesScroll.Content;
        Panel current = timelineMotionEffectsHost?.Children.Contains(MotionEffectsGuard) == true
            ? timelineMotionEffectsHost : motionImageInspectorHost;
        Panel target = editingWorkspace && timelineMotionEffectsHost is not null ? timelineMotionEffectsHost : motionImageInspectorHost;
        if (ReferenceEquals(current, target)) return;
        current.Children.Remove(MotionEffectsGuard); target.Children.Add(MotionEffectsGuard);
    }

    private LayerMotionEffects? MotionSettings(EditorDocument owner, Guid id) =>
        owner.Snapshot.Manifest.Timeline?.Tracks.FirstOrDefault(track => track.LayerId == id)?.MotionEffects;

    private bool CanApplyMotionEffect => document is { } owner && SelectedLayer is { IsGroupOrFalse: false, Adjustment: null, ImageFile: not null } selected
        && !ProjectEditsInFlight && owner.CanEditLayer(selected.Id, LayerLocks.Position | LayerLocks.Pixels)
        && (owner.Snapshot.Manifest.Timeline?.Tracks.FirstOrDefault(track => track.LayerId == selected.Id)?.Media is not { } media
            || owner.Snapshot.Manifest.Media?.FirstOrDefault(asset => asset.Id == media.AssetId)?.HasVideo == true);

    private void InitializeMotionEffectsLibrary(Grid bin, FrameworkElement listHost, FrameworkElement footer)
    {
        motionLibraryListHost = listHost; motionLibraryFooter = footer;
        motionLibraryTab = new ToggleButton { Name = "MotionEffectsLibraryTab", Content = Loc.T("ME_Library"),
            Padding = new(6), FontSize = 12, HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetAutomationId(motionLibraryTab, motionLibraryTab.Name); StyleEditingTab(motionLibraryTab);
        motionLibraryTab.Click += (_, _) => ShowMotionEffectsLibrary(); libraryCategories.Children.Add(motionLibraryTab);
        var cards = new StackPanel { Spacing = 8, Margin = new(10) };
        cards.Children.Add(new TextBlock { Text = Loc.T("ME_LibraryTitle"), FontSize = Tokens.TypeTitle, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        cards.Children.Add(new TextBlock { Text = Loc.T("ME_TargetHint"), FontSize = 11, Opacity = .65, TextWrapping = TextWrapping.Wrap });

        // Sleek search + category filter bar for instant discovery across 20+ effects and presets
        var searchBox = new TextBox { PlaceholderText = Loc.T("ME_SearchPlaceholder"), FontSize = 12, Margin = new(0, 2, 0, 2) };
        cards.Children.Add(searchBox);

        string activeCategory = "all";
        var filterRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        var filterButtons = new List<(string Cat, ToggleButton Btn)>();
        var cardEntries = new List<(FrameworkElement Element, string Category, string SearchText)>();

        void ApplyFilter()
        {
            string q = searchBox.Text?.Trim() ?? "";
            foreach (var (el, cat, text) in cardEntries)
            {
                bool catMatch = activeCategory == "all" || cat == activeCategory;
                bool textMatch = q.Length == 0 || text.Contains(q, StringComparison.OrdinalIgnoreCase);
                el.Visibility = catMatch && textMatch ? Visibility.Visible : Visibility.Collapsed;
            }
        }
        searchBox.TextChanged += (_, _) => ApplyFilter();

        void AddFilterPill(string cat, string labelKey)
        {
            var pill = new ToggleButton
            {
                Content = Loc.T(labelKey),
                IsChecked = cat == "all",
                FontSize = 11,
                Padding = new(8, 3, 8, 3),
                CornerRadius = new CornerRadius(12),
            };
            pill.Click += (_, _) =>
            {
                activeCategory = cat;
                foreach (var (c, b) in filterButtons) b.IsChecked = c == cat;
                ApplyFilter();
            };
            filterButtons.Add((cat, pill));
            filterRow.Children.Add(pill);
        }
        AddFilterPill("all", "ME_CatAll");
        AddFilterPill("presets", "ME_CatPresets");
        AddFilterPill("3d", "ME_Cat3D");
        AddFilterPill("grades", "ME_CatGrades");
        AddFilterPill("gn", "ME_CatGraphicNovel");
        AddFilterPill("vfx", "ME_CatVfx");
        AddFilterPill("motion", "ME_CatMotion");
        AddFilterPill("styles", "ME_CatStyles");
        // Eight pills overflow a narrow media column, so the row scrolls sideways instead of
        // clipping its last categories out of reach.
        cards.Children.Add(new ScrollViewer
        {
            Content = filterRow,
            Margin = new(0, 0, 0, 4),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollMode = ScrollMode.Enabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollMode = ScrollMode.Disabled,
        });

        static Microsoft.UI.Xaml.Media.SolidColorBrush Brush(byte r, byte g, byte b, byte a = 255) =>
            new(Windows.UI.Color.FromArgb(a, r, g, b));

        void Card(string key, string description, string glyph, Action action, string category,
            Windows.UI.Color accent, bool elementRequired = true)
        {
            string title = Loc.T(key);
            string desc = Loc.T(description);
            var row = new Grid { ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var stripe = new Border { Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(accent), CornerRadius = new CornerRadius(2), VerticalAlignment = VerticalAlignment.Stretch };
            Grid.SetColumn(stripe, 0);
            var badge = new Border
            {
                Width = 34, Height = 34, CornerRadius = new CornerRadius(17),
                Background = Brush(accent.R, accent.G, accent.B, 38),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new FontIcon { Glyph = glyph, FontSize = Tokens.IconLarge, Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(accent), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
            Grid.SetColumn(badge, 1);
            var textCol = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            textCol.Children.Add(new TextBlock { Text = title, FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            textCol.Children.Add(new TextBlock { Text = desc, FontSize = 11, Opacity = .68, TextWrapping = TextWrapping.Wrap, MaxLines = 2 });
            Grid.SetColumn(textCol, 2);
            row.Children.Add(stripe); row.Children.Add(badge); row.Children.Add(textCol);

            var button = new Button
            {
                Name = key, Content = row, Padding = new(10, 8, 10, 8), CornerRadius = new CornerRadius(8),
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            };
            AutomationProperties.SetAutomationId(button, key); AutomationProperties.SetName(button, title);
            button.Click += (_, _) => action();
            cards.Children.Add(button);
            cardEntries.Add((button, category, $"{title} {desc} {key}"));
            (elementRequired ? motionApplyButtons : sceneVfxButtons).Add(button);
        }

        // A section caption is a card entry without a button: the filter and the search box hide
        // it with its cards instead of leaving an orphan heading behind.
        void Section(string key, string category)
        {
            string caption = Loc.T(key);
            var header = new TextBlock
            {
                Text = caption, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Opacity = .8, Margin = new(0, 10, 0, 2), TextTrimming = TextTrimming.CharacterEllipsis,
            };
            cards.Children.Add(header);
            cardEntries.Add((header, category, $"{caption} {key}"));
        }

        var cCrimson = Tokens.Accent;
        var cCyan = Tokens.Accent;
        var cAmber = Tokens.Accent;
        var cViolet = Tokens.Accent;

        // Motion & Element Effects
        Card("ME_Shake", "ME_ShakeHint", "\uE9D9", () => ApplyMotionPreset("shake"), "motion", cCyan);
        Card("ME_Trail", "ME_TrailHint", "\uE7C1", () => ApplyMotionPreset("trail"), "motion", cCyan);
        Card("ME_ShadowMorph", "ME_ShadowMorphHint", "\uE8B4", ApplyShadowMorphPreset, "motion", cViolet);

        // Character acting: one-click puppet pin performances bound through PuppetPresetLibrary.
        Card("ME_PuppetBreathing", "ME_PuppetBreathingHint", "\uE8B4", ApplyPuppetBreathingPreset, "motion", cViolet);
        Card("ME_PuppetArmRaise", "ME_PuppetArmRaiseHint", "\uE753", ApplyPuppetArmRaisePreset, "motion", cViolet);
        Card("ME_PuppetEyeSnap", "ME_PuppetEyeSnapHint", "\uE945", ApplyPuppetEyeSnapPreset, "motion", cViolet);
        Card("ME_PuppetCapeWhip", "ME_PuppetCapeWhipHint", "\uE707", ApplyPuppetCapeWhipPreset, "motion", cViolet);

        Card("ME_BeatZoomPump", "ME_BeatZoomPumpHint", "\uE768", ApplyBeatZoomPumpPreset, "presets", cCrimson);
        Card("ME_DetectBeats", "ME_DetectBeatsHint", "\uE8D6", ApplyAudioBeatSyncPreset, "presets", cAmber);
        Card("ME_BeatSyncWav", "ME_BeatSyncWavHint", "\uE8D6", ApplyAudioBeatSyncWav, "presets", cAmber);
        Card("ME_TitleSlam", "ME_TitleSlamHint", "\uE8D2", ApplyTitleSlamPreset, "presets", cCrimson);
        Card("ME_HeroFloat", "ME_HeroFloatHint", "\uE753", ApplyHeroFloatPreset, "presets", cCyan);
        Card("ME_EyeFlare", "ME_EyeFlareHint", "\uE945", AddEyeFlare, "presets", cCrimson);

        // Scene MV Presets & Graphic Cards
        Card("ME_StarTrail", "ME_StarTrailHint", "\uE734", ApplyStarTrailPreset, "presets", cCrimson, elementRequired: false);
        Card("ME_ComicTitleCard", "ME_ComicTitleCardHint", "\uE8D2", ApplyComicTitleCardPreset, "presets", cCrimson, elementRequired: false);
        Card("ME_CrimsonNoir", "ME_CrimsonNoirHint", "\uE790", ApplyCrimsonNoirPreset, "presets", cCrimson, elementRequired: false);
        Card("ME_LaserBurst", "ME_LaserBurstHint", "\uE754", ApplyLaserBurstPreset, "presets", cCrimson, elementRequired: false);
        Card("ME_ImpactFlash", "ME_ImpactFlashHint", "\uE945", ApplyImpactFlashPreset, "presets", cAmber, elementRequired: false);
        Card("ME_LowerThird", "ME_LowerThirdHint", "\uE8D2", () => ApplyTypographyPreset("lowerthird"), "presets", cCyan, elementRequired: false);
        Card("ME_ComicCallout", "ME_ComicCalloutHint", "\uE945", () => ApplyTypographyPreset("callout"), "presets", cCrimson, elementRequired: false);
        Card("ME_Typewriter", "ME_TypewriterHint", "\uE8D2", () => ApplyTypographyPreset("typewriter"), "presets", cAmber, elementRequired: false);

        // Studio Cinema Color Grades (8 native adjustment-folder looks from ColorGradePresetLibrary)
        foreach (var grade in ColorGradePresetLibrary.All)
        {
            string gradeId = grade.Id;
            var gradeRow = new Grid { ColumnSpacing = 10 };
            gradeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4) });
            gradeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            gradeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var gStripe = new Border { Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(cAmber), CornerRadius = new CornerRadius(2), VerticalAlignment = VerticalAlignment.Stretch };
            Grid.SetColumn(gStripe, 0);
            var gBadge = new Border
            {
                Width = 34, Height = 34, CornerRadius = new CornerRadius(17),
                Background = Brush(cAmber.R, cAmber.G, cAmber.B, 38),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new FontIcon { Glyph = "\uE790", FontSize = Tokens.IconLarge, Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(cAmber), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
            Grid.SetColumn(gBadge, 1);
            var gCol = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            gCol.Children.Add(new TextBlock { Text = grade.DisplayName, FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            gCol.Children.Add(new TextBlock { Text = grade.Description, FontSize = 11, Opacity = .68, TextWrapping = TextWrapping.Wrap, MaxLines = 2 });
            Grid.SetColumn(gCol, 2);
            gradeRow.Children.Add(gStripe); gradeRow.Children.Add(gBadge); gradeRow.Children.Add(gCol);
            var gButton = new Button
            {
                Name = "Grade_" + gradeId, Content = gradeRow, Padding = new(10, 8, 10, 8), CornerRadius = new CornerRadius(8),
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            };
            AutomationProperties.SetAutomationId(gButton, "Grade_" + gradeId);
            AutomationProperties.SetName(gButton, grade.DisplayName);
            gButton.Click += (_, _) => ApplyColorGradePreset(gradeId);
            cards.Children.Add(gButton);
            cardEntries.Add((gButton, "grades", $"{grade.DisplayName} {grade.Category} {grade.Description} {gradeId}"));
            sceneVfxButtons.Add(gButton);
        }

        // AE 3D Camera & Z-Depth System + Cinema Flow Speed-Graph + One-Click Transitions
        Card("ME_CinemaSpeedFlow", "ME_CinemaSpeedFlowHint", "\uE945", ApplyCinemaSpeedFlowPreset, "3d", cCrimson);
        Card("ME_CinemaScopeFinish", "ME_CinemaScopeFinishHint", "\uE714", ApplyCinemaScopeFinishPreset, "3d", cAmber, elementRequired: false);
        Card("ME_CrimsonEyeGlint", "ME_CrimsonEyeGlintHint", "\uE734", ApplyCrimsonEyeGlintPreset, "3d", cCrimson, elementRequired: false);
        Card("ME_3DDollyPush", "ME_3DDollyPushHint", "\uE714", () => Apply3DCameraPreset("dolly"), "3d", cCyan, elementRequired: false);
        Card("ME_3DCameraOrbit", "ME_3DCameraOrbitHint", "\uE7AD", () => Apply3DCameraPreset("orbit"), "3d", cCyan, elementRequired: false);
        Card("ME_3DWhipTilt", "ME_3DWhipTiltHint", "\uE72C", () => Apply3DCameraPreset("whip"), "3d", cCrimson, elementRequired: false);
        Card("ME_3DCardFlip", "ME_3DCardFlipHint", "\uE8AB", Apply3DCardFlipPreset, "3d", cViolet);
        Card("ME_TransGlitch", "ME_TransGlitchHint", "\uE7B3", () => ApplyTransitionPreset("glitch"), "3d", cViolet, elementRequired: false);
        Card("ME_TransFilmBurn", "ME_TransFilmBurnHint", "\uE706", () => ApplyTransitionPreset("filmburn"), "3d", cAmber, elementRequired: false);
        Card("ME_TransShutter", "ME_TransShutterHint", "\uE8A9", () => ApplyTransitionPreset("shutter"), "3d", cCrimson, elementRequired: false);
        Card("ME_TransZoom", "ME_TransZoomHint", "\uE71E", () => ApplyTransitionPreset("zoom"), "3d", cCyan, elementRequired: false);

        // Graphic Novel / MV VFX: the reference music video's signature beats, distilled into
        // HomelanderVfxLibrary and TensionPresetLibrary and committed as one undo step each.
        Section("ME_SectionGraphicNovel", "gn");
        Card("ME_GN_StarVoid", "ME_GN_StarVoidHint", "\uE734", ApplyGnStarVoidDetonation, "gn", cCrimson, elementRequired: false);
        Card("ME_GN_SunburstFloor", "ME_GN_SunburstFloorHint", "\uE706", ApplyGnPerspectiveSunburstFloor, "gn", cAmber, elementRequired: false);
        Card("ME_GN_SlantedBars", "ME_GN_SlantedBarsHint", "\uE8A1", ApplyGnSlantedCrimsonBars, "gn", cCrimson, elementRequired: false);
        Card("ME_GN_StripeBackdrop", "ME_GN_StripeBackdropHint", "\uE790", ApplyGnCrimsonStripeBackdrop, "gn", cCrimson, elementRequired: false);
        Card("ME_GN_CrimsonFlood", "ME_GN_CrimsonFloodHint", "\uE7F4", ApplyGnCrimsonSilhouetteFlood, "gn", cCrimson, elementRequired: false);
        Card("ME_GN_TitleCard3D", "ME_GN_TitleCard3DHint", "\uE8D2", ApplyGn3DPerspectiveTitleCard, "gn", cCrimson, elementRequired: false);
        Card("ME_GN_LightningSplit", "ME_GN_LightningSplitHint", "\uE7B3", ApplyGnJaggedLightningSplit, "gn", cCyan, elementRequired: false);
        Card("ME_GN_DualLaserEyes", "ME_GN_DualLaserEyesHint", "\uE945", ApplyGnDualLaserEyes, "gn", cCrimson, elementRequired: false);
        Card("ME_GN_SweepWipe", "ME_GN_SweepWipeHint", "\uE72C", ApplyGnForegroundSweepWipe, "gn", cViolet, elementRequired: false);
        Card("ME_GN_PopCutout", "ME_GN_PopCutoutHint", "\uE8B4", ApplyGnPopCutoutImpact, "gn", cAmber);
        Card("ME_GN_SilhouetteFlip", "ME_GN_SilhouetteFlipHint", "\uE707", ApplyGnSilhouetteColorFlip, "gn", cViolet);
        Card("ME_GN_Vignette", "ME_GN_VignetteHint", "\uE7C1", ApplyGnDramaticVignette, "gn", cCyan, elementRequired: false);

        // Pro Toolkit: the project-health audit and the transition, shake and manga-overlay libraries
        // behind MainWindow.ProToolkit.cs. The audit only reads until its own Auto-Fix runs, so its
        // card ignores the layer requirement; the shake still needs a selected drawable layer.
        Section("PT_SectionToolkit", "presets");
        Card("PT_HealthAudit", "PT_HealthAuditHint", "\uE9D9", ShowProjectHealthAudit, "presets", cCyan, elementRequired: false);
        Card("PT_ImpactShake", "PT_ImpactShakeHint", "\uE945", ApplyProImpactTraumaShake, "motion", cCrimson);
        Card("PT_RgbSplit", "PT_RgbSplitHint", "\uE7B3", ApplyProRgbChromaticSplit, "3d", cViolet, elementRequired: false);
        Card("PT_InkSplatter", "PT_InkSplatterHint", "\uE706", ApplyProInkSplatterWipe, "3d", cCrimson, elementRequired: false);
        Card("PT_RadialSpeedLines", "PT_RadialSpeedLinesHint", "\uE734", ApplyProRadialSpeedLines, "gn", cAmber, elementRequired: false);
        Card("PT_ComicPanelGrid", "PT_ComicPanelGridHint", "\uE8A1", ApplyProComicPanelGrid, "gn", cAmber, elementRequired: false);

        // Native GPU + CPU Creative Effects (v23–v26)
        Card("Raw_Adjustment_ParticleSystem", "ME_ParticleSystemHint", "\uE734", () => AddCreativeVfxLayer(AdjustmentKind.ParticleSystem), "vfx", cAmber, elementRequired: false);
        Card("Raw_Adjustment_SpeedLines", "ME_SpeedLinesHint", "\uE945", () => AddCreativeVfxLayer(AdjustmentKind.SpeedLines), "vfx", cCrimson, elementRequired: false);
        Card("Raw_Adjustment_Halftone", "ME_HalftoneHint", "\uE80A", () => AddCreativeVfxLayer(AdjustmentKind.Halftone), "vfx", cAmber, elementRequired: false);
        Card("Raw_Adjustment_VhsCrt", "ME_VhsCrtHint", "\uE7F4", () => AddCreativeVfxLayer(AdjustmentKind.VhsCrt), "vfx", cViolet, elementRequired: false);
        Card("Raw_Adjustment_RadialZoomBlur", "ME_RadialZoomBlurHint", "\uE71E", () => AddCreativeVfxLayer(AdjustmentKind.RadialZoomBlur), "vfx", cCyan, elementRequired: false);
        Card("Raw_Adjustment_InkOutline", "ME_InkOutlineHint", "\uE70F", () => AddCreativeVfxLayer(AdjustmentKind.InkOutline), "vfx", cCyan, elementRequired: false);
        Card("Raw_Adjustment_FilmBurn", "ME_FilmBurnHint", "\uE706", () => AddCreativeVfxLayer(AdjustmentKind.FilmBurn), "vfx", cAmber, elementRequired: false);
        Card("Raw_Adjustment_PixelSort", "ME_PixelSortHint", "\uE7B3", () => AddCreativeVfxLayer(AdjustmentKind.PixelSort), "vfx", cViolet, elementRequired: false);
        Card("Raw_Adjustment_SplitScreen", "ME_SplitScreenHint", "\uE8A1", () => AddCreativeVfxLayer(AdjustmentKind.SplitScreen), "vfx", cCrimson, elementRequired: false);
        Card("Raw_Adjustment_GlitchSlash", "ME_GlitchHint", "\uE7B3", () => AddCreativeVfxLayer(AdjustmentKind.GlitchSlash), "vfx", cViolet, elementRequired: false);
        Card("Raw_Adjustment_MangaShutter", "ME_ShutterHint", "\uE8A9", () => AddCreativeVfxLayer(AdjustmentKind.MangaShutter), "vfx", cCrimson, elementRequired: false);
        Card("Raw_Adjustment_RadialErupt", "ME_RadialHint", "\uE706", () => AddCreativeVfxLayer(AdjustmentKind.RadialErupt), "vfx", cCrimson, elementRequired: false);
        Card("Raw_Adjustment_CrossFlash", "ME_CrossFlashHint", "\uE734", () => AddCreativeVfxLayer(AdjustmentKind.CrossFlash), "vfx", cAmber, elementRequired: false);
        Card("Raw_Adjustment_ClothWave", "ME_ClothWaveHint", "\uE707", () => AddCreativeVfxLayer(AdjustmentKind.ClothWave), "vfx", cCyan, elementRequired: false);
        Card("Raw_Adjustment_ComicFrame", "ME_ComicFrameHint", "\uE8A1", () => AddCreativeVfxLayer(AdjustmentKind.ComicFrame), "vfx", cAmber, elementRequired: false);

        // Layer Styles
        foreach (var (kind, _) in EffectKinds)
        {
            string label = EffectKindLabel(kind);
            var button = new Button
            {
                Content = label, HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new(12, 7, 12, 7),
                CornerRadius = new CornerRadius(6),
            };
            button.Click += (_, _) => OpenLayerEffects(kind);
            cards.Children.Add(button);
            cardEntries.Add((button, "styles", label));
            motionApplyButtons.Add(button);
        }
        // Cinema Suite: the six-look film LUT picker, the widescreen anamorphic streak, the prism
        // light leak and the storyboard contact sheet export behind MainWindow.CinemaSuite.cs. The
        // cards are registered through the same builders, so the search box and the category pills
        // treat them like every other effect in this library.
        AddCinemaSuiteCards(Card, Section);

        // Cinema Style Bundle and the AE Expression quick panel behind MainWindow.StyleAndExpr.cs:
        // one card dresses the whole timeline with a blockbuster suite, the other bakes an After
        // Effects expression onto the selected layer.
        AddStyleAndExpressionCards(Card, Section);

        // Frame and time-base commands behind MainWindow.ReframeAndRetime.cs: the one-click aspect
        // reframe and the retime dialog that converts the frame rate or scales global speed. Neither
        // needs a selected layer — both carry the whole document — so both ignore that requirement.
        Card("RR_ReframeAspect", "RR_ReframeAspectHint", "\uE8A1", ShowReframeAspectDialog, "presets", cCyan, elementRequired: false);
        Card("RR_Retime", "RR_RetimeHint", "\uE916", ShowRetimeFpsDialog, "presets", cViolet, elementRequired: false);

        // Finish Suite: the five weather and ember presets, the non-clipping sticker contour / neon
        // halo around the selected cutout, and the CMX 3600 / CSV cut sheet export behind
        // MainWindow.FinishSuite.cs. The weather and the export carry the document, so they ignore the
        // layer requirement; the outline decorates the selection and follows it.
        AddFinishSuiteCards(Card, Section);

        // Layout Suite: the three Wave 2 libraries behind MainWindow.LayoutSuite.cs — the multi-picture
        // splits, the baked motion paths and the kinetic titles. The split arranges the panels its own
        // dialog picks and the title builds its own layers, so both carry the document alone; the path
        // flies the selected layer, so its card follows that requirement.
        Card("LS_SplitScreen", "LS_SplitScreenHint", "\uE8A1", ShowSplitScreenDialogAsync, "presets", cCrimson, elementRequired: false);
        Card("LS_MotionPath", "LS_MotionPathHint", "\uE7C1", ShowMotionPathDialogAsync, "motion", cCyan);
        Card("LS_KineticTitleV2", "LS_KineticTitleV2Hint", "\uE8D2", ShowKineticTitleV2DialogAsync, "presets", cAmber, elementRequired: false);

        // Wave 17 studio starters behind MainWindow.TemplateAndAudit.cs: the four one-click project
        // templates, the four procedural materials and the frame histogram with its exposure audit.
        // A template reconfigures the open project and a texture paints over it, so neither needs a
        // selected layer; the histogram only reads the frame under the playhead until its own fix runs.
        Card("TA_ProjectTemplate", "TA_ProjectTemplateHint", "\uE8A1", ShowProjectTemplateDialogAsync, "presets", cCyan, elementRequired: false);
        Card("TA_ProceduralTexture", "TA_ProceduralTextureHint", "\uE7C1", ShowProceduralTextureDialogAsync, "vfx", cAmber, elementRequired: false);
        Card("TA_ColorHistogram", "TA_ColorHistogramHint", "\uE9D9", ShowColorHistogramDialogAsync, "presets", cViolet, elementRequired: false);

        // Publishing suite behind MainWindow.PublishingSuite.cs: the four branding marks of
        // WatermarkAndBrandingLibrary, the SubRip and WebVTT exchange of SrtSubtitleImportExportLibrary
        // and the asset audit with its two cleanups from AssetDeduplicationAndCleanupLibrary. A mark and
        // a subtitle track carry the document themselves, and the audit only reads the asset table until
        // its own cleanup runs, so none of the three needs a selected layer.
        Card("PS_Watermark", "PS_WatermarkHint", "\uE8D2", ShowWatermarkDialogAsync, "presets", cAmber, elementRequired: false);
        Card("PS_SrtSubtitle", "PS_SrtSubtitleHint", "\uE8D6", ShowSrtSubtitleDialogAsync, "presets", cCyan, elementRequired: false);
        Card("PS_AssetCleanup", "PS_AssetCleanupHint", "\uE9D9", ShowAssetCleanupDialogAsync, "presets", cViolet, elementRequired: false);

        // Studio suite behind MainWindow.StudioSuite.cs: the four high-click covers of ThumbnailPosterLibrary,
        // the green- and blue-screen key with its spill suppression from ChromaKeyAndDespillLibrary, and the
        // YouTube/Bilibili timestamp list with its FFmpeg chapter document from ChapterMarkerAndTocLibrary. A
        // cover and a table of contents carry the document themselves — the latter only reads the timeline —
        // so both ignore the layer requirement; the key rewrites the selected raster layer's own pixels, so
        // its card follows that requirement.
        Card("SS_Poster", "SS_PosterHint", "\uE8D2", ShowThumbnailPosterDialogAsync, "presets", cCrimson, elementRequired: false);
        Card("SS_ChromaKey", "SS_ChromaKeyHint", "\uE790", ShowChromaKeyDialogAsync, "vfx", cCyan);
        Card("SS_Chapters", "SS_ChaptersHint", "\uE8D6", ShowChapterMarkersDialogAsync, "presets", cAmber, elementRequired: false);

        // Editing power suite behind MainWindow.EditingPowerSuite.cs: the four two-layer cuts of
        // TransitionPackLibrary, the Reinhard distribution transfer of ColorMatchTransferLibrary and the align,
        // distribute and grid geometry of LayerAlignmentAndDistributeLibrary. Every one of them picks its own
        // layers inside its own dialog and commits exactly one Undo step, so no card here needs a layer chosen
        // on the canvas first — the canvas selection is only the starting point its pickers open on.
        Card("EPS_SceneTransition", "EPS_SceneTransitionHint", "\uE8AB", ShowSceneTransitionDialogAsync, "motion", cViolet, elementRequired: false);
        Card("EPS_ColorMatch", "EPS_ColorMatchHint", "\uE790", ShowColorMatchDialogAsync, "grades", cAmber, elementRequired: false);
        Card("EPS_LayerAlign", "EPS_LayerAlignHint", "\uE8A1", ShowLayerAlignDialogAsync, "presets", cCyan, elementRequired: false);

        // Delivery suite behind MainWindow.DeliverySuite.cs: the offline proxies of LayerProxyAndDownscaleLibrary,
        // the erode / dilate / feather / choke / invert edge refinement of MaskFeatherAndMorphologyLibrary and the
        // platform delivery audit of SocialMediaExportPresetLibrary. Every one of them picks its own layer inside
        // its own dialog, and the compliance panel only reads the document, so no card here needs a layer chosen
        // on the canvas first — the canvas selection is only the starting point its pickers open on.
        Card("DS_LayerProxy", "DS_LayerProxyHint", "\uE7C1", ShowLayerProxyDialogAsync, "presets", cCyan, elementRequired: false);
        Card("DS_MaskRefine", "DS_MaskRefineHint", "\uE790", ShowMaskRefineDialogAsync, "vfx", cAmber, elementRequired: false);
        Card("DS_SocialExport", "DS_SocialExportHint", "\uE9D9", ShowSocialComplianceDialogAsync, "presets", cViolet, elementRequired: false);

        // The Wave 26 review suite behind MainWindow.ReviewSuite.cs: the color-vision preview and WCAG contrast
        // audit of ColorBlindnessSimulationLibrary, the sharpen / denoise / clarity passes of
        // ImageSharpenAndDenoiseLibrary and the director review notes of TimelineMarkerAndNoteLibrary. Every one
        // of them picks its own layer inside its own dialog, and the audit and the notes list only read the
        // document until a button is pressed, so no card here needs a layer chosen on the canvas first.
        Card("RV_ColorAccess", "RV_ColorAccessHint", "\uE790", ShowColorAccessibilityDialogAsync, "presets", cCyan, elementRequired: false);
        Card("RV_ImageEnhance", "RV_ImageEnhanceHint", "\uE721", ShowImageEnhanceDialogAsync, "vfx", cAmber, elementRequired: false);
        Card("RV_TimelineNotes", "RV_TimelineNotesHint", "\uE8BD", ShowTimelineNotesDialogAsync, "presets", cViolet, elementRequired: false);

        // The workflow suite behind MainWindow.WorkflowSuite.cs: the smart-crop composition framing of
        // SmartCropAndRuleOfThirdsLibrary, the five subtitle skins of SubtitleStylePresetLibrary and the
        // milestone backups of ProjectBackupAndVersionLibrary. Every one of them picks its own layer or reads
        // the saved package inside its own dialog, so no card here needs a layer chosen on the canvas first.
        Card("WF_SmartCrop", "WF_SmartCropHint", "\uE8A1", ShowSmartCropDialogAsync, "presets", cCyan, elementRequired: false);
        Card("WF_SubtitleStyle", "WF_SubtitleStyleHint", "\uE8D2", ShowSubtitleStyleDialogAsync, "presets", cAmber, elementRequired: false);
        Card("WF_ProjectBackup", "WF_ProjectBackupHint", "\uE9D9", ShowProjectBackupDialogAsync, "presets", cViolet, elementRequired: false);

        // The cinema tools suite behind MainWindow.CinemaToolsSuite.cs: the four frame-and-finder looks of
        // VignetteAndFilmFrameLibrary, the four time moves of AudioPitchAndSpeedLibrary and the three echo stacks
        // of MotionEchoTrailLibrary. The frame builds its own layers over the window its dialog names, the audio
        // pass reads and writes a WAV on disk without touching the project, and the echo dialog picks the layer it
        // duplicates, so no card here needs a layer chosen on the canvas first.
        Card("CT_FilmFrame", "CT_FilmFrameHint", "\uE8A1", ShowFilmFrameDialogAsync, "vfx", cAmber, elementRequired: false);
        Card("CT_AudioSpeed", "CT_AudioSpeedHint", "\uE8D6", ShowAudioSpeedDialogAsync, "motion", cCyan, elementRequired: false);
        Card("CT_MotionEcho", "CT_MotionEchoHint", "\uE7C1", ShowMotionEchoDialogAsync, "motion", cViolet, elementRequired: false);

        motionLibraryHost = new ScrollViewer { Content = cards, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Visibility = Visibility.Collapsed };
        Grid.SetRow(motionLibraryHost, 3); Grid.SetColumn(motionLibraryHost, 1); bin.Children.Add(motionLibraryHost);
    }

    private void ShowMotionEffectsLibrary()
    {
        showMotionLibrary = true; showCompositionLibrary = false; imageLibraryVisible = true;
        projectMaterialsTab.IsChecked = myDesignsTab.IsChecked = false; motionLibraryTab.IsChecked = true;
        UpdateEditingLayout(); RefreshMediaWorkspace();
    }

    private void RefreshMotionLibraryVisibility()
    {
        if (motionLibraryHost is null) return;
        motionLibraryHost.Visibility = showMotionLibrary ? Visibility.Visible : Visibility.Collapsed;
        motionLibraryListHost.Visibility = motionLibraryFooter.Visibility = showMotionLibrary ? Visibility.Collapsed : Visibility.Visible;
        libraryControls.Visibility = showMotionLibrary ? Visibility.Collapsed : Visibility.Visible;
        foreach (var button in motionApplyButtons) button.IsEnabled = CanApplyMotionEffect;
        foreach (var button in sceneVfxButtons) button.IsEnabled = document is not null && !ProjectEditsInFlight;
    }

    private void OnMotionEffectsLibrary(object sender, RoutedEventArgs e) => ShowMotionEffectsLibrary();

    private void AddCreativeVfxLayer(AdjustmentKind kind)
    {
        StopTimelinePlayback();
        if (document is not { } owner || ProjectEditsInFlight) return;
        var layer = owner.AddAdjustment(kind);
        SelectEditorLayer(owner, layer.Id);
        ShowTimeline(true); timelinePreview.IsChecked = true; SeekTimeline(timelineFrame); RefreshAll();
    }

    private void Apply3DCameraPreset(string mode)
    {
        StopTimelinePlayback();
        if (document is not { } owner || ProjectEditsInFlight) return;
        var drawables = owner.Snapshot.Manifest.Layers
            .Where(l => l.IsVisible && !l.IsGroupOrFalse && l.Adjustment is null)
            .ToList();
        if (drawables.Count == 0) return;

        // Assign stratified Z-depths from far background (2.1) to near foreground (0.55)
        var planes = new List<(Guid LayerId, double DepthZ)>(drawables.Count);
        for (int i = 0; i < drawables.Count; i++)
        {
            double t = drawables.Count == 1 ? 0.5 : (double)i / (drawables.Count - 1);
            double z = 2.1 - t * 1.55;
            planes.Add((drawables[i].Id, z));
        }

        bool ok = mode switch
        {
            "dolly" => Camera3DPresetLibrary.Apply3DDollyPush(owner, planes, timelineFrame),
            "orbit" => Camera3DPresetLibrary.Apply3DCameraOrbit(owner, planes, timelineFrame),
            _ => Camera3DPresetLibrary.Apply3DWhipTilt(owner, planes, Math.Max(6, timelineFrame)),
        };
        if (!ok) return;
        ShowTimeline(true); timelinePreview.IsChecked = true; SeekTimeline(timelineFrame); RefreshAll();
    }

    private void Apply3DCardFlipPreset()
    {
        StopTimelinePlayback();
        if (!CanApplyMotionEffect || document is not { } owner || SelectedLayer is not { } layer) return;
        if (!Camera3DPresetLibrary.Apply3DCardFlip(owner, layer.Id, backLayerId: null, startFrame: timelineFrame)) return;
        ShowTimeline(true); timelinePreview.IsChecked = true; SeekTimeline(timelineFrame); RefreshAll();
    }

    private void ApplyTransitionPreset(string mode)
    {
        StopTimelinePlayback();
        if (document is not { } owner || ProjectEditsInFlight) return;
        ProjectLayerRecord? created = mode switch
        {
            "glitch" => TransitionPresetLibrary.ApplyGlitchCutTransition(owner, timelineFrame),
            "filmburn" => TransitionPresetLibrary.ApplyFilmBurnTransition(owner, timelineFrame),
            "shutter" => TransitionPresetLibrary.ApplyMangaShutterTransition(owner, timelineFrame),
            _ => TransitionPresetLibrary.ApplyImpactZoomTransition(owner, timelineFrame),
        };
        if (created is null) return;
        SelectEditorLayer(owner, created.Id);
        ShowTimeline(true); timelinePreview.IsChecked = true; SeekTimeline(timelineFrame); RefreshAll();
    }

    private void ApplyColorGradePreset(string presetId)
    {
        StopTimelinePlayback();
        if (document is not { } owner || ProjectEditsInFlight) return;
        var folder = ColorGradePresetLibrary.Apply(owner, presetId);
        if (folder is null) return;
        SelectEditorLayer(owner, folder.Id);
        RefreshAll();
    }

    private void ApplyTypographyPreset(string mode)
    {
        StopTimelinePlayback();
        if (document is not { } owner || ProjectEditsInFlight) return;
        ProjectLayerRecord? created = mode switch
        {
            "lowerthird" => TypographyPresetLibrary.ApplyLowerThird(owner, "COMPOSITOR STUDIO", "AE-GRADE MOTION ENGINE", timelineFrame),
            "callout" => TypographyPresetLibrary.ApplyComicActionCallout(owner, "IMPACT!", timelineFrame),
            _ => TypographyPresetLibrary.ApplyTypewriterTitle(owner, "DIRECTOR'S CUT", timelineFrame),
        };
        if (created is null) return;
        SelectEditorLayer(owner, created.Id);
        ShowTimeline(true); timelinePreview.IsChecked = true; SeekTimeline(timelineFrame); RefreshAll();
    }

    private void ApplyCinemaSpeedFlowPreset()
    {
        StopTimelinePlayback();
        if (!CanApplyMotionEffect || document is not { } owner || SelectedLayer is not { } layer) return;
        int start = Math.Max(0, timelineFrame);
        if (!CinemaFlowPresetLibrary.ApplySpeedGraphFlow(owner, layer.Id, start, start + 45, "zoom_in")) return;
        ShowTimeline(true); timelinePreview.IsChecked = true; SeekTimeline(timelineFrame); RefreshAll();
    }

    private void ApplyCinemaScopeFinishPreset()
    {
        StopTimelinePlayback();
        if (document is not { } owner || ProjectEditsInFlight) return;
        var lb = CinemaFlowPresetLibrary.ApplyCinemaScopeFinish(owner);
        if (lb is null) return;
        SelectEditorLayer(owner, lb.Id);
        RefreshAll();
    }

    private void ApplyCrimsonEyeGlintPreset()
    {
        StopTimelinePlayback();
        if (document is not { } owner || ProjectEditsInFlight) return;
        var glint = CinemaFlowPresetLibrary.ApplyCrimsonEyeGlint(owner, 0.5, 0.42, timelineFrame);
        if (glint is null) return;
        SelectEditorLayer(owner, glint.Id);
        ShowTimeline(true); timelinePreview.IsChecked = true; SeekTimeline(timelineFrame); RefreshAll();
    }

    private void ApplyShadowMorphPreset()
    {
        StopTimelinePlayback();
        if (!CanApplyMotionEffect || document is not { } owner || SelectedLayer is not { } layer) return;
        var target = owner.Snapshot.Manifest.Layers.FirstOrDefault(l =>
            l.Id != layer.Id && !l.IsGroupOrFalse && l.Adjustment is null && l.ImageFile is not null);
        if (target is null) { SetStatus(Loc.T("ME_MorphNeedTarget")); return; }
        int fps = owner.Snapshot.Manifest.Timeline?.FramesPerSecond ?? 30;
        int startF = Math.Max(0, timelineFrame);
        int endF = startF + Math.Max(4, fps / 4);
        var current = MotionSettings(owner, layer.Id) ?? new();
        var next = current with
        {
            Morph = new LayerShadowMorphSettings
            {
                TargetLayerId = target.Id,
                StartFrame = startF,
                EndFrame = endF,
                Feather = 2.5,
                SilhouetteOnly = true,
                Interpolation = "whip_in",
            },
        };
        if (!owner.SetLayerMotionEffects(layer.Id, next)) { SetStatus(Loc.T("ME_Refused")); return; }
        ShowTimeline(true); timelinePreview.IsChecked = true; SeekTimeline(timelineFrame); RefreshAll();
    }

    // Puppet character acting presets. Each one binds a validated pin mesh, which the document records as a
    // single Undo step, and the presets refuse rather than write a mesh that would fold on this layer size.
    private void ApplyPuppetBreathingPreset()
    {
        StopTimelinePlayback();
        if (!CanApplyMotionEffect || document is not { } owner || SelectedLayer is not { } layer) return;
        int fps = owner.Snapshot.Manifest.Timeline?.FramesPerSecond ?? 30;
        int start = Math.Max(0, timelineFrame);
        if (!PuppetPresetLibrary.ApplyHeroBreathing(owner, layer.Id, start, Math.Clamp(fps * 4, 2, 600)))
        {
            SetStatus(Loc.T("ME_Refused")); return;
        }
        ShowTimeline(true); timelinePreview.IsChecked = true; SeekTimeline(timelineFrame); RefreshAll();
    }

    private void ApplyPuppetArmRaisePreset()
    {
        StopTimelinePlayback();
        if (!CanApplyMotionEffect || document is not { } owner || SelectedLayer is not { } layer) return;
        int fps = owner.Snapshot.Manifest.Timeline?.FramesPerSecond ?? 30;
        int start = Math.Max(0, timelineFrame), peak = start + Math.Max(2, fps / 2);
        if (!PuppetPresetLibrary.ApplyArmRaise(owner, layer.Id, start, peak, Math.Clamp(fps * 4, 2, 600)))
        {
            SetStatus(Loc.T("ME_Refused")); return;
        }
        ShowTimeline(true); timelinePreview.IsChecked = true; SeekTimeline(timelineFrame); RefreshAll();
    }

    private void ApplyPuppetEyeSnapPreset()
    {
        StopTimelinePlayback();
        if (!CanApplyMotionEffect || document is not { } owner || SelectedLayer is not { } layer) return;
        int fps = owner.Snapshot.Manifest.Timeline?.FramesPerSecond ?? 30;
        int start = Math.Max(0, timelineFrame), snap = start + Math.Max(2, fps / 4);
        if (!PuppetPresetLibrary.ApplyEyeWidenSnap(owner, layer.Id, start, snap, Math.Clamp(fps * 2, 2, 600)))
        {
            SetStatus(Loc.T("ME_Refused")); return;
        }
        ShowTimeline(true); timelinePreview.IsChecked = true; SeekTimeline(timelineFrame); RefreshAll();
    }

    private void ApplyPuppetCapeWhipPreset()
    {
        StopTimelinePlayback();
        if (!CanApplyMotionEffect || document is not { } owner || SelectedLayer is not { } layer) return;
        int fps = owner.Snapshot.Manifest.Timeline?.FramesPerSecond ?? 30;
        int start = Math.Max(0, timelineFrame);
        if (!PuppetPresetLibrary.ApplyCapeWhip(owner, layer.Id, start, Math.Clamp(fps * 4, 2, 600)))
        {
            SetStatus(Loc.T("ME_Refused")); return;
        }
        ShowTimeline(true); timelinePreview.IsChecked = true; SeekTimeline(timelineFrame); RefreshAll();
    }

    private void ApplyTitleSlamPreset()
    {
        StopTimelinePlayback();
        if (!CanApplyMotionEffect || document is not { } owner || SelectedLayer is not { } layer) return;
        if (!VfxPresetLibrary.ApplyKineticTitleSlam(owner, layer.Id, Math.Max(0, timelineFrame))) { SetStatus(Loc.T("ME_Refused")); return; }
        ShowTimeline(true); timelinePreview.IsChecked = true; SeekTimeline(timelineFrame); RefreshAll();
    }

    private void ApplyHeroFloatPreset()
    {
        StopTimelinePlayback();
        if (!CanApplyMotionEffect || document is not { } owner || SelectedLayer is not { } layer) return;
        if (VfxPresetLibrary.ApplyHeroFloatBillow(owner, layer.Id) is not { } waveLayer) { SetStatus(Loc.T("ME_Refused")); return; }
        SelectEditorLayer(owner, waveLayer.Id);
        ShowTimeline(true); timelinePreview.IsChecked = true; SeekTimeline(timelineFrame); RefreshAll();
    }

    private void ApplyLaserBurstPreset()
    {
        StopTimelinePlayback();
        if (document is not { } owner || ProjectEditsInFlight) return;
        double cx = 0.5, cy = 0.42;
        if (SelectedLayer is { } target)
        {
            cx = Math.Clamp(target.Transform.Center.X / Math.Max(1, owner.Snapshot.Manifest.Width), 0, 1);
            cy = Math.Clamp(target.Transform.Center.Y / Math.Max(1, owner.Snapshot.Manifest.Height), 0, 1);
        }
        if (VfxPresetLibrary.ApplyLaserEyeBurst(owner, cx, cy, Math.Max(0, timelineFrame)) is { } flare)
            SelectEditorLayer(owner, flare.Id);
        ShowTimeline(true); timelinePreview.IsChecked = true; SeekTimeline(timelineFrame); RefreshAll();
    }

    private void ApplyImpactFlashPreset()
    {
        StopTimelinePlayback();
        if (document is not { } owner || ProjectEditsInFlight) return;
        if (VfxPresetLibrary.ApplyImpactFlashCut(owner, Math.Max(0, timelineFrame)) is { } flash)
            SelectEditorLayer(owner, flash.Id);
        ShowTimeline(true); timelinePreview.IsChecked = true; SeekTimeline(timelineFrame); RefreshAll();
    }

    private void ApplyStarTrailPreset()
    {
        StopTimelinePlayback();
        if (document is not { } owner || ProjectEditsInFlight) return;
        if (VfxPresetLibrary.ApplyStarMeteorTrail(owner, Loc.T("ME_StarTrail"), Math.Max(0, timelineFrame)) is { } star)
            SelectEditorLayer(owner, star.Id);
        ShowTimeline(true); timelinePreview.IsChecked = true; SeekTimeline(timelineFrame); RefreshAll();
    }

    private void ApplyBeatZoomPumpPreset()
    {
        StopTimelinePlayback();
        if (!CanApplyMotionEffect || document is not { } owner || SelectedLayer is not { } target) return;
        int fps = owner.Snapshot.Manifest.Timeline?.FramesPerSecond ?? 30;
        int dur = owner.Snapshot.Manifest.Timeline?.DurationFrames ?? 120;
        int step = Math.Max(8, fps / 2); // crisp 120 BPM half-second beat cadence
        var beats = new List<int>();
        for (int f = Math.Max(0, timelineFrame); f < dur; f += step) beats.Add(f);
        if (!VfxPresetLibrary.ApplyBeatZoomPump(owner, target.Id, beats, peakScale: 1.14, settleFrames: Math.Max(4, fps / 5)))
        {
            SetStatus(Loc.T("ME_Refused")); return;
        }
        ShowTimeline(true); timelinePreview.IsChecked = true; SeekTimeline(timelineFrame); RefreshAll();
    }

    private async void ApplyAudioBeatSyncPreset()
    {
        StopTimelinePlayback();
        if (!CanApplyMotionEffect || document is not { } owner || SelectedLayer is not { } target) return;
        var picker = new Windows.Storage.Pickers.FileOpenPicker();
        picker.FileTypeFilter.Add(".wav");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        var file = await picker.PickSingleFileAsync();
        if (file is null) return;
        int fps = owner.Snapshot.Manifest.Timeline?.FramesPerSecond ?? 30;
        int dur = owner.Snapshot.Manifest.Timeline?.DurationFrames ?? 300;
        var detected = AudioBeatDetector.DetectFromWav(file.Path, fps, dur);
        if (detected.Count == 0) { SetStatus(Loc.T("ME_NoBeatsFound")); return; }
        SetTimelineBeatMarkers(detected);
        var beatFrames = detected.Select(b => b.Frame).ToList();
        if (VfxPresetLibrary.ApplyBeatZoomPump(owner, target.Id, beatFrames, peakScale: 1.15, settleFrames: Math.Max(4, fps / 5)))
        {
            int drops = detected.Count(b => b.IsDrop);
            SetStatus(string.Format(Loc.T("ME_BeatsApplied"), detected.Count, drops));
            ShowTimeline(true); timelinePreview.IsChecked = true; SeekTimeline(timelineFrame); RefreshAll();
        }
    }

    private void ApplyComicTitleCardPreset()
    {
        StopTimelinePlayback();
        if (document is not { } owner || ProjectEditsInFlight) return;
        int f0 = Math.Max(0, timelineFrame);
        int fps = owner.Snapshot.Manifest.Timeline?.FramesPerSecond ?? 30;
        if (VfxPresetLibrary.ApplyComicTitleCard(owner, "IMPACT", "COMPOSITOR STUDIO", f0, f0 + Math.Max(18, fps), "noir") is { } cardId)
            SelectEditorLayer(owner, cardId);
        ShowTimeline(true); timelinePreview.IsChecked = true; SeekTimeline(f0 + 4); RefreshAll();
    }

    private void ApplyCrimsonNoirPreset()
    {
        StopTimelinePlayback();
        if (document is not { } owner || ProjectEditsInFlight) return;
        int f0 = Math.Max(0, timelineFrame);
        if (VfxPresetLibrary.ApplyCrimsonNoirGrade(owner, f0, null, crimsonHighlights: true) is { } grade)
            SelectEditorLayer(owner, grade.Id);
        ShowTimeline(true); timelinePreview.IsChecked = true; SeekTimeline(timelineFrame); RefreshAll();
    }

    private void ApplyMotionPreset(string kind)
    {
        StopTimelinePlayback();
        if (!CanApplyMotionEffect || document is not { } owner || SelectedLayer is not { } layer) return;
        var effects = MotionSettings(owner, layer.Id) ?? new();
        effects = kind == "shake" ? effects with { Shake = effects.Shake ?? new() { Seed = (uint)Random.Shared.NextInt64(uint.MaxValue) } }
            : effects with { Trail = effects.Trail ?? new() };
        if (!owner.SetLayerMotionEffects(layer.Id, effects)) { SetStatus(Loc.T("ME_Refused")); return; }
        ShowTimeline(true); timelinePreview.IsChecked = true; SeekTimeline(timelineFrame); RefreshAll();
    }

    private void AddEyeFlare()
    {
        StopTimelinePlayback();
        if (!CanApplyMotionEffect || document is not { } owner || SelectedLayer is not { } target) return;
        var manifest = owner.Snapshot.Manifest;
        var center = target.Transform.Center;
        (int Start, int End)? clip = null;
        if ((editingWorkspace || timelinePreview.IsChecked == true) && manifest.Timeline is { } timeline)
        {
            var track = timeline.Tracks.FirstOrDefault(item => item.LayerId == target.Id);
            int frame = Math.Clamp(timelineFrame, 0, timeline.DurationFrames - 1);
            if (track is not null && frame >= track.InFrame && frame < track.OutFrame)
            {
                int keyFrame = track.ContentOffsetFrames is { } offset ? offset + frame - track.InFrame : frame;
                center = new(AnimationEvaluator.Sample(track.PositionX, keyFrame, center.X),
                    AnimationEvaluator.Sample(track.PositionY, keyFrame, center.Y));
            }
            clip = (frame, Math.Min(timeline.DurationFrames, frame + timeline.FramesPerSecond * 2));
        }
        double width = Math.Clamp(target.Transform.Size.Width * .7, 1, manifest.Width);
        try
        {
            var flare = EyeFlarePreset.Add(owner, Loc.T("ME_EyeFlare"), center, width, clip);
            SelectEditorLayer(owner, flare.Id);
            if (timelinePreview.IsChecked == true) SeekTimeline(timelineFrame);
            RefreshAll();
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or ProjectFormatException)
        {
            SetStatus(Loc.T("ME_Refused"));
        }
    }

    private void RefreshMotionEffectsPanel(ProjectLayerRecord? selected)
    {
        RefreshMotionLibraryVisibility();
        if (MotionEffectsPanel is null || updatingMotionPanel) return;
        MoveMotionEffectsInspector(); MotionEffectsGuard.IsEnabled = CanApplyMotionEffect;
        var owner = document; var settings = owner is not null && selected is not null ? MotionSettings(owner, selected.Id) : null;
        if (ReferenceEquals(owner, motionPanelOwner) && motionPanelLayer == selected?.Id && motionPanelSettings == settings) return;
        motionPanelOwner = owner; motionPanelLayer = selected?.Id; motionPanelSettings = settings;
        MotionEffectsPanel.Children.Clear(); MotionEffectsPanel.Visibility = settings is null ? Visibility.Collapsed : Visibility.Visible;
        if (owner is null || selected is null || settings is null) return;
        Guid id = selected.Id;
        MotionEffectsPanel.Children.Add(new TextBlock { Text = Loc.T("ME_Applied"), FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        void Update(Func<LayerMotionEffects, LayerMotionEffects> change)
        {
            if (!ReferenceEquals(document, owner) || selectedLayerId != id || !CanApplyMotionEffect) return;
            var next = change(MotionSettings(owner, id) ?? new()); updatingMotionPanel = true;
            try
            {
                if (!owner.SetLayerMotionEffects(id, next)) { SetStatus(Loc.T("ME_Refused")); return; }
                motionPanelSettings = MotionSettings(owner, id); SeekTimeline(timelineFrame); RenderCanvas();
            }
            finally { updatingMotionPanel = false; }
        }
        void Number(string key, double value, double min, double max, double step, Action<double> change)
        {
            var field = new NumberBox { Header = Loc.T(key), Value = value, Minimum = min, Maximum = max, SmallChange = step,
                SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact, Name = key };
            AutomationProperties.SetAutomationId(field, key);
            field.ValueChanged += (_, args) => { if (!double.IsNaN(args.NewValue) && args.NewValue != args.OldValue) change(args.NewValue); };
            MotionEffectsPanel.Children.Add(field);
        }
        void Header(string key, bool enabled, Action<bool> toggle, Action remove)
        {
            var row = new Grid { Margin = new(0, 8, 0, 0) }; row.ColumnDefinitions.Add(new()); row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            var check = new CheckBox { Content = Loc.T(key), IsChecked = enabled, MinWidth = 0, Name = key + "Enabled" };
            AutomationProperties.SetAutomationId(check, check.Name);
            check.Checked += (_, _) => toggle(true); check.Unchecked += (_, _) => toggle(false); row.Children.Add(check);
            var button = new Button { Content = "×", Padding = new(8, 2, 8, 2) }; AutomationProperties.SetName(button, Loc.T("ME_Remove"));
            button.Click += (_, _) => { remove(); motionPanelLayer = null; RefreshMotionEffectsPanel(SelectedLayer); };
            Grid.SetColumn(button, 1); row.Children.Add(button); MotionEffectsPanel.Children.Add(row);
        }
        if (settings.Shake is { } shake)
        {
            void Shake(Func<LayerShakeSettings, LayerShakeSettings> change) => Update(current => current with { Shake = change(current.Shake ?? new()) });
            Header("ME_Shake", shake.Enabled, value => Shake(s => s with { Enabled = value }), () => Update(current => current with { Shake = null }));
            Number("ME_AmplitudeX", shake.AmplitudeX, 0, 500, 1, value => Shake(s => s with { AmplitudeX = value }));
            Number("ME_AmplitudeY", shake.AmplitudeY, 0, 500, 1, value => Shake(s => s with { AmplitudeY = value }));
            Number("ME_Frequency", shake.Frequency, .1, 60, .5, value => Shake(s => s with { Frequency = value }));
            Number("ME_Rotation", shake.Rotation, 0, 45, .1, value => Shake(s => s with { Rotation = value }));
            Number("ME_Scale", shake.Scale * 100, 0, 50, .1, value => Shake(s => s with { Scale = value / 100 }));
            Number("ME_FrameStep", shake.FrameStep, 1, 12, 1, value => Shake(s => s with { FrameStep = (int)Math.Round(value) }));
            Number("ME_Seed", shake.Seed, 0, uint.MaxValue, 1, value => Shake(s => s with { Seed = (uint)Math.Round(value) }));
        }
        if (settings.Trail is { } trail)
        {
            void Trail(Func<LayerTrailSettings, LayerTrailSettings> change) => Update(current => current with { Trail = change(current.Trail ?? new()) });
            Header("ME_Trail", trail.Enabled, value => Trail(s => s with { Enabled = value }), () => Update(current => current with { Trail = null }));
            Number("ME_Duration", trail.DurationFrames, .125, 240, 1, value => Trail(s => s with { DurationFrames = value }));
            Number("ME_Samples", trail.Samples, 1, 32, 1, value => Trail(s => s with { Samples = (int)Math.Round(value) }));
            Number("ME_Decay", trail.Decay * 100, 1, 100, 1, value => Trail(s => s with { Decay = value / 100 }));
            Number("ME_Opacity", trail.Opacity * 100, 0, 100, 1, value => Trail(s => s with { Opacity = value / 100 }));
            Number("ME_Taper", trail.Taper * 100, 0, 100, 1, value => Trail(s => s with { Taper = value / 100 }));
            var additive = new CheckBox { Content = Loc.T("ME_Additive"), IsChecked = trail.Blend == "add" };
            additive.Checked += (_, _) => Trail(s => s with { Blend = "add" }); additive.Unchecked += (_, _) => Trail(s => s with { Blend = "normal" });
            MotionEffectsPanel.Children.Add(additive);
        }
        if (settings.Morph is { } morph)
        {
            void Morph(Func<LayerShadowMorphSettings, LayerShadowMorphSettings> change) => Update(current => current with { Morph = change(current.Morph ?? morph) });
            Header("ME_ShadowMorph", morph.Enabled, value => Morph(s => s with { Enabled = value }), () => Update(current => current with { Morph = null }));
            var modeBox = new ComboBox
            {
                Header = Loc.T("ME_MorphMode"),
                ItemsSource = new[] { "sdf", "hard_cut" },
                SelectedItem = morph.Mode,
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            modeBox.SelectionChanged += (_, _) => { if (modeBox.SelectedItem is string m) Morph(s => s with { Mode = m }); };
            MotionEffectsPanel.Children.Add(modeBox);
            var candidates = owner.Snapshot.Manifest.Layers.Where(l => l.Id != id && !l.IsGroupOrFalse && l.Adjustment is null && l.ImageFile is not null).ToList();
            if (candidates.Count > 0)
            {
                var targetBox = new ComboBox
                {
                    Header = Loc.T("ME_MorphTarget"),
                    DisplayMemberPath = nameof(ProjectLayerRecord.Name),
                    ItemsSource = candidates,
                    SelectedItem = candidates.FirstOrDefault(c => c.Id == morph.TargetLayerId),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                };
                targetBox.SelectionChanged += (_, _) => { if (targetBox.SelectedItem is ProjectLayerRecord pick) Morph(s => s with { TargetLayerId = pick.Id }); };
                MotionEffectsPanel.Children.Add(targetBox);
            }
            Number("ME_MorphStart", morph.StartFrame, 0, ProjectTimeline.MaxFrames, 1, value => Morph(s => s with { StartFrame = (int)Math.Round(value), EndFrame = Math.Max((int)Math.Round(value) + 1, s.EndFrame) }));
            Number("ME_MorphEnd", morph.EndFrame, 1, ProjectTimeline.MaxFrames, 1, value => Morph(s => s with { EndFrame = Math.Max(s.StartFrame + 1, (int)Math.Round(value)) }));
            Number("ME_MorphFeather", morph.Feather, .5, 32, .5, value => Morph(s => s with { Feather = value }));
            Number("ME_MorphHoldSteps", morph.HoldSteps, 1, 12, 1, value => Morph(s => s with { HoldSteps = Math.Clamp((int)Math.Round(value), 1, 12) }));
            var easeBox = new ComboBox { Header = Loc.T("ME_MorphEase"), ItemsSource = new[] { "whip_in", "whip_out", "smooth", "linear" }, SelectedItem = morph.Interpolation, HorizontalAlignment = HorizontalAlignment.Stretch };
            easeBox.SelectionChanged += (_, _) => { if (easeBox.SelectedItem is string mode) Morph(s => s with { Interpolation = mode }); };
            MotionEffectsPanel.Children.Add(easeBox);
            var silOnly = new CheckBox { Content = Loc.T("ME_MorphSilhouetteOnly"), IsChecked = morph.SilhouetteOnly };
            silOnly.Checked += (_, _) => Morph(s => s with { SilhouetteOnly = true });
            silOnly.Unchecked += (_, _) => Morph(s => s with { SilhouetteOnly = false });
            MotionEffectsPanel.Children.Add(silOnly);
        }
        MotionEffectsPanel.Children.Add(new TextBlock { Text = Loc.T("ME_PreviewHint"), FontSize = 11, Opacity = .65, TextWrapping = TextWrapping.Wrap });
    }

    // --- Graphic Novel / MV VFX cards ---
    //
    // Each card is the scene-level Core call the MCP surface also exposes, applied at the playhead
    // over one authored beat. The Core helpers wrap their work in a single automation edit, so a
    // card is exactly one undo step, and a refusal lands in the status bar instead of throwing.

    /// <summary>
    /// The frame window a graphic-novel card occupies: from the playhead through
    /// <paramref name="seconds"/> of the document frame rate, kept inside the frame budget the
    /// Core validators accept so a card applied near the end of a long timeline still commits.
    /// </summary>
    private (int Start, int End) GnBeat(EditorDocument owner, double seconds)
    {
        int fps = owner.Snapshot.Manifest.Timeline?.FramesPerSecond ?? 30;
        int span = Math.Clamp((int)Math.Round(fps * seconds), 18, 600);
        int start = Math.Clamp(timelineFrame, 0, ProjectTimeline.MaxFrames - span - 2);
        return (start, start + span);
    }

    /// <summary>Shows what a card built, then reports the undo step it already committed.</summary>
    private void FinishGnCard(EditorDocument owner, ProjectLayerRecord? created, string titleKey)
    {
        if (created is not null) SelectEditorLayer(owner, created.Id);
        ShowTimeline(true); timelinePreview.IsChecked = true; SeekTimeline(timelineFrame); RefreshAll();
        SetStatus(Loc.F("S_GN_Applied", Loc.T(titleKey)));
    }

    private void RefuseGnCard() => SetStatus(Loc.T("ME_GN_Refused"));

    private void ApplyGnStarVoidDetonation()
    {
        StopTimelinePlayback();
        if (document is not { } owner || ProjectEditsInFlight) return;
        var (start, end) = GnBeat(owner, 1.6);
        int detonate = start + Math.Max(6, (end - start) / 3);
        if (!TensionPresetLibrary.ApplyStarVoidDetonation(owner, start, detonate, end)) { RefuseGnCard(); return; }
        FinishGnCard(owner, null, "ME_GN_StarVoid");
    }

    private void ApplyGnPerspectiveSunburstFloor()
    {
        StopTimelinePlayback();
        if (document is not { } owner || ProjectEditsInFlight) return;
        var (start, end) = GnBeat(owner, 1.8);
        var floor = HomelanderVfxLibrary.ApplyPerspectiveSunburstFloor(owner, start, end);
        if (floor is null) { RefuseGnCard(); return; }
        FinishGnCard(owner, floor, "ME_GN_SunburstFloor");
    }

    private void ApplyGnSlantedCrimsonBars()
    {
        StopTimelinePlayback();
        if (document is not { } owner || ProjectEditsInFlight) return;
        var (start, end) = GnBeat(owner, 1.8);
        var bars = HomelanderVfxLibrary.ApplySlantedCrimsonBars(owner, start, end);
        if (bars is null) { RefuseGnCard(); return; }
        FinishGnCard(owner, bars, "ME_GN_SlantedBars");
    }

    private void ApplyGnCrimsonStripeBackdrop()
    {
        StopTimelinePlayback();
        if (document is not { } owner || ProjectEditsInFlight) return;
        var (start, end) = GnBeat(owner, 2.0);
        var pillars = HomelanderVfxLibrary.ApplyCrimsonStripeBackdrop(owner, start, end);
        if (pillars is null) { RefuseGnCard(); return; }
        FinishGnCard(owner, pillars, "ME_GN_StripeBackdrop");
    }

    private void ApplyGnCrimsonSilhouetteFlood()
    {
        StopTimelinePlayback();
        if (document is not { } owner || ProjectEditsInFlight) return;
        var (start, end) = GnBeat(owner, 2.2);
        int flood = start + Math.Max(8, (end - start) / 3);
        var blood = HomelanderVfxLibrary.ApplyCrimsonSilhouetteFlood(owner, start, flood, end);
        if (blood is null) { RefuseGnCard(); return; }
        FinishGnCard(owner, blood, "ME_GN_CrimsonFlood");
    }

    private void ApplyGn3DPerspectiveTitleCard()
    {
        StopTimelinePlayback();
        if (document is not { } owner || ProjectEditsInFlight) return;
        var (start, end) = GnBeat(owner, 1.7);
        var card = HomelanderVfxLibrary.Apply3DPerspectiveTitleCard(owner, Loc.T("ME_GN_TitleText"), start, end);
        if (card is null) { RefuseGnCard(); return; }
        FinishGnCard(owner, card, "ME_GN_TitleCard3D");
    }

    private void ApplyGnJaggedLightningSplit()
    {
        StopTimelinePlayback();
        if (document is not { } owner || ProjectEditsInFlight) return;
        var (start, end) = GnBeat(owner, 1.5);
        var fissure = HomelanderVfxLibrary.ApplyJaggedLightningSplit(owner, start, end);
        if (fissure is null) { RefuseGnCard(); return; }
        FinishGnCard(owner, fissure, "ME_GN_LightningSplit");
    }

    private void ApplyGnDualLaserEyes()
    {
        StopTimelinePlayback();
        if (document is not { } owner || ProjectEditsInFlight) return;
        var (start, end) = GnBeat(owner, 1.3);
        var manifest = owner.Snapshot.Manifest;
        double cx = manifest.Width * 0.5, cy = manifest.Height * 0.45;
        if (SelectedLayer is { Adjustment: null } target) { cx = target.Transform.Center.X; cy = target.Transform.Center.Y; }
        double spacing = Math.Clamp(manifest.Width * 0.07, 24, Math.Max(48, manifest.Width * 0.25));
        double radius = Math.Clamp(Math.Min(manifest.Width, manifest.Height) * 0.09, 28, 320);
        if (!HomelanderVfxLibrary.ApplyDualLaserEyes(owner, cx - spacing, cy, cx + spacing, cy, start, end, radius)) { RefuseGnCard(); return; }
        FinishGnCard(owner, null, "ME_GN_DualLaserEyes");
    }

    private void ApplyGnForegroundSweepWipe()
    {
        StopTimelinePlayback();
        if (document is not { } owner || ProjectEditsInFlight) return;
        int cut = Math.Clamp(timelineFrame, 2, ProjectTimeline.MaxFrames - 3);
        var plume = TensionPresetLibrary.ApplyForegroundSweepWipe(owner, cut);
        if (plume is null) { RefuseGnCard(); return; }
        FinishGnCard(owner, plume, "ME_GN_SweepWipe");
    }

    private void ApplyGnPopCutoutImpact()
    {
        StopTimelinePlayback();
        if (!CanApplyMotionEffect || document is not { } owner || SelectedLayer is not { } hero) return;
        // TensionPresetLibrary builds its sticker from the layer's own pixels, so a layer that never
        // carried an image has nothing to cut and the card says so rather than building a blank.
        if (!owner.Snapshot.Images.ContainsKey(hero.Id)) { SetStatus(Loc.T("ME_GN_NeedCutout")); return; }
        var (start, end) = GnBeat(owner, 1.6);
        if (!TensionPresetLibrary.ApplyPopCutoutImpact(owner, hero.Id, start, end)) { SetStatus(Loc.T("ME_GN_NeedCutout")); return; }
        FinishGnCard(owner, null, "ME_GN_PopCutout");
    }

    private void ApplyGnSilhouetteColorFlip()
    {
        StopTimelinePlayback();
        if (!CanApplyMotionEffect || document is not { } owner || SelectedLayer is not { } hero) return;
        if (!owner.Snapshot.Images.ContainsKey(hero.Id)) { SetStatus(Loc.T("ME_GN_NeedCutout")); return; }
        var (start, end) = GnBeat(owner, 2.2);
        int flip = start + (end - start) / 2;
        if (!TensionPresetLibrary.ApplySilhouetteColorFlip(owner, hero.Id, start, flip, end)) { SetStatus(Loc.T("ME_GN_NeedCutout")); return; }
        FinishGnCard(owner, null, "ME_GN_SilhouetteFlip");
    }

    private void ApplyGnDramaticVignette()
    {
        StopTimelinePlayback();
        if (document is not { } owner || ProjectEditsInFlight) return;
        var (start, end) = GnBeat(owner, 2.4);
        var vignette = TensionPresetLibrary.ApplyDramaticVignette(owner, start, end);
        if (vignette is null) { RefuseGnCard(); return; }
        FinishGnCard(owner, vignette, "ME_GN_Vignette");
    }
}
