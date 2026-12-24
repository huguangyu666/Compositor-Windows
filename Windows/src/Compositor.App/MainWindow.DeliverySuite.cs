using Compositor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.Globalization;

namespace Compositor.App;

/// <summary>
/// The Wave 23 and 24 delivery suite behind three cards in the motion-effects library: the offline editing
/// proxies of <see cref="LayerProxyAndDownscaleLibrary"/>, the alpha-channel edge refinement of
/// <see cref="MaskFeatherAndMorphologyLibrary"/> and the platform delivery audit of
/// <see cref="SocialMediaExportPresetLibrary"/>.
/// <para>
/// The first two dialogs only choose arguments; the library plans, writes and commits. A proxy pass replaces
/// the rasters it is allowed to touch and publishes the whole pass as exactly one Undo step, and an edge
/// refinement rewrites one layer's coverage as exactly one Undo step, so a refusal leaves the document, the
/// placements and the history untouched. That is what keeps the dialog and the MCP tool agreeing on what the
/// same request produces: the history step name, the bytes a proxy reclaims, the size it lands on and the
/// radius a refinement really used are the library's, not the panel's.
/// </para>
/// <para>
/// The compliance dialog is the member that writes nothing at all. It audits the open document against the
/// platform specifications, prints every finding with the measured fact and its concrete fix, and builds the
/// deterministic FFmpeg argument list that renders the chosen preset. Its verdict, findings and arguments are
/// re-rendered on every preset change, so the panel follows the picker instead of closing on the audit it
/// opened with.
/// </para>
/// <para>
/// All three handlers follow the app's dialog contract: they stop playback, refuse early with their own
/// status line when the project or the layer stack cannot carry the operation, build plain controls with
/// automation ids, and report a typed failure through <see cref="MainWindow.Report"/> rather than letting an
/// exception reach the dispatcher.
/// </para>
/// </summary>
public sealed partial class MainWindow
{
    // --- offline proxies ---

    /// <summary>
    /// The two factors the proxy panel offers, in the order it lists them: the library's own half-scale
    /// default, and the quarter that turns a 4K plate into a proxy the size of an HD frame.
    /// </summary>
    private static readonly double[] DeliveryProxyFactors =
        [LayerProxyAndDownscaleLibrary.DefaultScaleFactor, .25];

    /// <summary>The factor the last proxy panel was confirmed with, so reopening starts there.</summary>
    private static double lastProxyFactor = LayerProxyAndDownscaleLibrary.DefaultScaleFactor;

    /// <summary>Whether the last proxy panel cut every large layer rather than one chosen layer.</summary>
    private static bool lastProxyBatch = true;

    // --- mask edge refinement ---

    /// <summary>
    /// The five refinements in the order the panel lists them, read straight off the library's own enum so the
    /// dialog can never offer a sixth refinement or spell one of them differently.
    /// </summary>
    private static readonly AlphaMorphologyOperation[] DeliveryMaskOperations =
        Enum.GetValues<AlphaMorphologyOperation>();

    /// <summary>The refinement the last edge panel was confirmed with, as the library spells it.</summary>
    private static string lastMaskOperation = "erode";

    /// <summary>The radius the last edge panel was confirmed with, in pixels.</summary>
    private static int lastMaskRadius = MaskFeatherAndMorphologyLibrary.DefaultRadius;

    // --- platform delivery ---

    /// <summary>The preset the last compliance panel was confirmed with, so reopening starts there.</summary>
    private static string lastSocialPresetId = SocialMediaExportPresetLibrary.DefaultPresetId;

    /// <summary>Whether the last compliance panel built its command for the hardware encoder.</summary>
    private static bool lastSocialHardwareEncoder;

    /// <summary>
    /// The picture source the panel's generated command reads: a rendered image sequence, exactly the shape
    /// <see cref="SocialMediaExportPresetLibrary.BuildFfmpegArgsForPreset"/> documents. It is a template, and
    /// the panel's own hint says so, because the app writes no frames itself.
    /// </summary>
    private const string DeliveryRenderPattern = "frame%06d.png";

    /// <summary>The verdict colors the compliance panel prints: green passes, amber advises, red blocks.</summary>
    private static readonly Windows.UI.Color DeliveryPassColor = Tokens.Success;
    private static readonly Windows.UI.Color DeliveryAdviceColor = Tokens.Accent;
    private static readonly Windows.UI.Color DeliveryFailColor = Tokens.Danger;

    // ------------------------------------------------------------------ offline proxies

    /// <summary>
    /// Motion Effects ▸ Proxy &amp; Downscale…: <see cref="LayerProxyAndDownscaleLibrary"/>'s offline proxy
    /// pass. The dialog picks the factor — the library's half scale or the quarter — and whether the pass takes
    /// the chosen layer or every raster above the batch threshold; the library measures the stack, cuts the
    /// chosen rasters and publishes the whole pass as one Undo step, so nothing here downsamples a pixel or
    /// rescales a placement.
    /// </summary>
    private async void ShowLayerProxyDialogAsync()
    {
        StopTimelinePlayback();
        if (document is not { } owner) { SetStatus(Loc.T("DS_ProxyNeedProject")); return; }
        if (ProjectEditsInFlight || projectDialogDepth > 0 || windowClosed) return;

        var measured = DeliveryProxyMeasurements(owner, DeliveryProxyFactors[DeliveryProxyFactorIndex(lastProxyFactor)]);
        if (measured.Count == 0) { SetStatus(Loc.T("DS_ProxyNeedRaster")); return; }

        // The picker reads top of the stack first, the order the layer panel shows.
        var stack = new List<LayerProxyCandidate>(measured);
        stack.Reverse();
        Guid preferred = SelectedLayer is { } selected && measured.Any(candidate => candidate.LayerId == selected.Id)
            ? selected.Id : stack[0].LayerId;

        var scaleChoices = new RadioButtons
        {
            Name = "DeliveryProxyScale", Header = Loc.T("DS_ProxyScaleHeader"),
            ItemsSource = new[] { Loc.T("DS_ProxyScaleHalf"), Loc.T("DS_ProxyScaleQuarter") },
            SelectedIndex = DeliveryProxyFactorIndex(lastProxyFactor),
        };
        AutomationProperties.SetAutomationId(scaleChoices, scaleChoices.Name);

        var scopeChoices = new RadioButtons
        {
            Name = "DeliveryProxyScope", Header = Loc.T("DS_ProxyScopeHeader"),
            ItemsSource = new[] { Loc.T("DS_ProxyScopeSingle"), Loc.T("DS_ProxyScopeBatch") },
            SelectedIndex = lastProxyBatch ? 1 : 0,
        };
        AutomationProperties.SetAutomationId(scopeChoices, scopeChoices.Name);

        var layerBox = new ComboBox
        {
            Name = "DeliveryProxyLayer", Header = Loc.T("DS_ProxyLayer"), MinWidth = 320,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetAutomationId(layerBox, layerBox.Name);
        int opening = 0;
        for (int at = 0; at < stack.Count; at++)
        {
            var candidate = stack[at];
            layerBox.Items.Add(new ComboBoxItem { Content = candidate.LayerName, Tag = candidate.LayerId });
            if (candidate.LayerId == preferred) opening = at;
        }
        layerBox.SelectedIndex = opening;

        var layerText = new TextBlock { FontSize = 12, Opacity = .72, TextWrapping = TextWrapping.Wrap };
        var statsText = new TextBlock { FontSize = 13, TextWrapping = TextWrapping.Wrap };

        var body = new StackPanel { Spacing = 10, MinWidth = 480 };
        body.Children.Add(DeliveryNote("DS_ProxyIntro"));
        body.Children.Add(scaleChoices);
        body.Children.Add(DeliveryNote("DS_ProxyScaleHint"));
        body.Children.Add(scopeChoices);
        body.Children.Add(DeliveryNote("DS_ProxyScopeHint"));
        body.Children.Add(layerBox);
        body.Children.Add(layerText);
        body.Children.Add(statsText);
        body.Children.Add(DeliveryNote("DS_ProxyHintUndo"));

        var dialog = new ContentDialog
        {
            Title = Loc.T("DS_ProxyTitle"),
            Content = new ScrollViewer
            {
                Content = body, MaxHeight = 560,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            },
            PrimaryButtonText = Loc.T("DS_ProxyApply"),
            CloseButtonText = Loc.T("T_Dlg_Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Content.XamlRoot,
        };

        int ChosenScale() => Math.Clamp(scaleChoices.SelectedIndex, 0, DeliveryProxyFactors.Length - 1);

        // Measures the stack again at the factor now on screen, so the readout follows the pickers rather than
        // closing on the audit the panel opened with. A measurement only reads the manifest and the rasters'
        // sizes; it decodes nothing and writes nothing.
        void Update()
        {
            if (!ReferenceEquals(document, owner)) return;
            var candidates = DeliveryProxyMeasurements(owner, DeliveryProxyFactors[ChosenScale()]);
            var large = candidates
                .Where(candidate => Math.Max(candidate.SourceWidth, candidate.SourceHeight)
                    > LayerProxyAndDownscaleLibrary.DefaultWidthThresholdPx)
                .ToList();

            bool batch = scopeChoices.SelectedIndex > 0;
            layerBox.Visibility = batch ? Visibility.Collapsed : Visibility.Visible;
            layerText.Visibility = layerBox.Visibility;
            if (batch)
            {
                int shrinkable = large.Count(candidate => candidate.IsEligible);
                long reclaimable = large.Where(candidate => candidate.IsEligible)
                    .Sum(candidate => candidate.SavedBytes);
                statsText.Text = Loc.F("DS_ProxyBatchStats", LayerProxyAndDownscaleLibrary.DefaultWidthThresholdPx,
                    large.Count, shrinkable, FormatBytes(reclaimable));
                layerText.Text = "";
                return;
            }

            statsText.Text = Loc.F("DS_ProxyStackStats", candidates.Count, large.Count,
                LayerProxyAndDownscaleLibrary.DefaultWidthThresholdPx);
            var chosen = layerBox.SelectedItem is ComboBoxItem { Tag: Guid id }
                ? candidates.FirstOrDefault(candidate => candidate.LayerId == id)
                : null;
            layerText.Text = chosen is null ? ""
                : chosen.IsEligible
                    ? Loc.F("DS_ProxyLayerDetail", chosen.SourceWidth, chosen.SourceHeight, chosen.ProxyWidth,
                        chosen.ProxyHeight, FormatBytes(chosen.SavedBytes))
                    : Loc.F("DS_ProxyLayerNoChange", chosen.SourceWidth, chosen.SourceHeight);
        }

        // Handlers go on after the pickers hold their remembered values, which a change handler would otherwise
        // read back over the defaults on the way in.
        scaleChoices.SelectionChanged += (_, _) => { if (scaleChoices.SelectedIndex >= 0) Update(); };
        scopeChoices.SelectionChanged += (_, _) => { if (scopeChoices.SelectedIndex >= 0) Update(); };
        layerBox.SelectionChanged += (_, _) => Update();
        Update();

        if (await ShowProjectDialogAsync(dialog) != ContentDialogResult.Primary) return;
        if (windowClosed || !ReferenceEquals(document, owner)) return;

        double factor = DeliveryProxyFactors[ChosenScale()];
        bool every = scopeChoices.SelectedIndex > 0;
        Guid? single = layerBox.SelectedItem is ComboBoxItem { Tag: Guid id } ? id : null;
        if (!every && single is null) { SetStatus(Loc.T("DS_ProxyNeedLayer")); return; }

        if (every)
        {
            LayerProxyBatchResult proxied;
            try
            {
                proxied = LayerProxyAndDownscaleLibrary.GenerateProxiesForLargeLayers(owner,
                    LayerProxyAndDownscaleLibrary.DefaultWidthThresholdPx, factor);
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or ProjectFormatException)
            {
                Report(Loc.T("DS_ProxyFailed"), error);
                return;
            }

            // A false is the library's refusal — no raster above the threshold, every one of them locked
            // against pixel edits, or every one already inside the pixel floor — and nothing was written.
            if (!proxied.Applied) { SetStatus(Loc.T("DS_ProxyRefusedBatch")); return; }

            lastProxyFactor = factor;
            lastProxyBatch = true;
            // The pass is already a committed history step, so a full refresh is what keeps the canvas and the
            // layer panel honest about the rasters it replaced.
            RefreshAll();
            SetStatus(Loc.F("DS_ProxyAppliedBatch", proxied.LayerCount, FormatBytes(proxied.SavedBytes)));
            return;
        }

        LayerProxyResult proxy;
        try { proxy = LayerProxyAndDownscaleLibrary.GenerateProxyForLayer(owner, single!.Value, factor); }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or ProjectFormatException)
        {
            Report(Loc.T("DS_ProxyFailed"), error);
            return;
        }

        // A refusal carries the layer as it was measured, so the status line can still name it even though the
        // pass wrote nothing.
        if (!proxy.Applied) { SetStatus(Loc.F("DS_ProxyRefused", proxy.Layer.LayerName)); return; }

        lastProxyFactor = factor;
        lastProxyBatch = false;
        RefreshAll();
        SetStatus(Loc.F("DS_ProxyApplied", proxy.Layer.LayerName, proxy.Layer.SourceWidth, proxy.Layer.SourceHeight,
            proxy.Layer.ProxyWidth, proxy.Layer.ProxyHeight, FormatBytes(proxy.SavedBytes)));
    }

    /// <summary>
    /// Every raster layer in the document measured against one proxy factor. The audit is asked for a
    /// one-pixel threshold, which measures the whole stack instead of only the oversized layers, so the panel
    /// can price one layer and a batch pass off the same public rule rather than reimplementing what
    /// "eligible" means. Layers the format gives no raster of their own measure as zero and are dropped.
    /// </summary>
    private static List<LayerProxyCandidate> DeliveryProxyMeasurements(EditorDocument owner, double scaleFactor) =>
        [.. LayerProxyAndDownscaleLibrary.AuditLayers(owner.Snapshot, widthThresholdPx: 1, scaleFactor: scaleFactor)
            .Candidates.Where(candidate => candidate.SourceWidth > 0)];

    /// <summary>The radio index of a factor the panel offers, 0 when the remembered one is no longer offered.</summary>
    private static int DeliveryProxyFactorIndex(double factor)
    {
        for (int index = 0; index < DeliveryProxyFactors.Length; index++)
            if (Math.Abs(DeliveryProxyFactors[index] - factor) < .0001) return index;
        return 0;
    }

    // ------------------------------------------------------------------ mask edge refinement

    /// <summary>
    /// Motion Effects ▸ Edge Refine…: <see cref="MaskFeatherAndMorphologyLibrary"/>'s five refinements over the
    /// coverage of one raster layer. The dialog picks the layer, the refinement and — for the three that take
    /// one — the radius; the library unpremultiplies the layer once, rewrites only its alpha and publishes the
    /// result as the layer's new asset on one Undo step, so the color of every pixel is the color it arrived
    /// with and nothing here moves, resamples or repaints the picture.
    /// </summary>
    private async void ShowMaskRefineDialogAsync()
    {
        StopTimelinePlayback();
        if (document is not { } owner) { SetStatus(Loc.T("DS_MaskNeedProject")); return; }
        if (ProjectEditsInFlight || projectDialogDepth > 0 || windowClosed) return;

        var layers = DeliveryRasterLayers(owner);
        if (layers.Count == 0) { SetStatus(Loc.T("DS_MaskNeedLayer")); return; }

        int showing = DeliveryMaskIndex(lastMaskOperation);
        Guid preferred = SelectedLayer is { } selected && layers.Any(layer => layer.Id == selected.Id)
            ? selected.Id : layers[0].Id;

        var layerBox = new ComboBox
        {
            Name = "DeliveryMaskLayer", Header = Loc.T("DS_MaskLayer"), MinWidth = 320,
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

        var operationChoices = new RadioButtons
        {
            Name = "DeliveryMaskOperation", Header = Loc.T("DS_MaskOperationHeader"),
            ItemsSource = DeliveryMaskOperations.Select(operation => Loc.T(DeliveryMaskNameKey(operation))).ToArray(),
            SelectedIndex = showing,
        };
        AutomationProperties.SetAutomationId(operationChoices, operationChoices.Name);

        var operationHint = DeliveryNote(DeliveryMaskHintKey(DeliveryMaskOperations[showing]));

        var radiusSlider = new Slider
        {
            Name = "DeliveryMaskRadius", Minimum = MaskFeatherAndMorphologyLibrary.MinRadius,
            Maximum = MaskFeatherAndMorphologyLibrary.MaxRadius, StepFrequency = 1, Width = 240,
            Value = Math.Clamp(lastMaskRadius, MaskFeatherAndMorphologyLibrary.MinRadius,
                MaskFeatherAndMorphologyLibrary.MaxRadius),
        };
        AutomationProperties.SetAutomationId(radiusSlider, radiusSlider.Name);
        var radiusReadout = new TextBlock
        {
            Text = Loc.F("DS_MaskRadiusReadout", DeliveryRadius(radiusSlider)), FontSize = 11, MinWidth = 48,
            VerticalAlignment = VerticalAlignment.Center,
        };
        radiusSlider.ValueChanged += (_, _) =>
            radiusReadout.Text = Loc.F("DS_MaskRadiusReadout", DeliveryRadius(radiusSlider));

        var radiusRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        radiusRow.Children.Add(new TextBlock
        {
            Text = Loc.T("DS_MaskRadius"), MinWidth = 118, VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        });
        radiusRow.Children.Add(radiusSlider);
        radiusRow.Children.Add(radiusReadout);

        var noRadiusNote = DeliveryNote("DS_MaskNoRadius");

        var body = new StackPanel { Spacing = 10, MinWidth = 480 };
        body.Children.Add(DeliveryNote("DS_MaskIntro"));
        body.Children.Add(layerBox);
        body.Children.Add(operationChoices);
        body.Children.Add(operationHint);
        body.Children.Add(radiusRow);
        body.Children.Add(DeliveryNote("DS_MaskRadiusHint"));
        body.Children.Add(noRadiusNote);
        body.Children.Add(DeliveryNote("DS_MaskHintUndo"));

        var dialog = new ContentDialog
        {
            Title = Loc.T("DS_MaskTitle"),
            Content = new ScrollViewer
            {
                Content = body, MaxHeight = 600,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            },
            PrimaryButtonText = Loc.T("DS_MaskApply"),
            CloseButtonText = Loc.T("T_Dlg_Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Content.XamlRoot,
        };

        AlphaMorphologyOperation ChosenOperation() =>
            DeliveryMaskOperations[Math.Clamp(operationChoices.SelectedIndex, 0, DeliveryMaskOperations.Length - 1)];

        // Only the three refinements that read a neighborhood keep the radius on screen: choke and invert
        // reshape the coverage where it already is, and the library reports a radius of zero for both rather
        // than echoing a dial they ignored.
        void ShowOperation(AlphaMorphologyOperation operation)
        {
            bool usesRadius = operation is AlphaMorphologyOperation.Erode or AlphaMorphologyOperation.Dilate
                or AlphaMorphologyOperation.Feather;
            radiusRow.Visibility = usesRadius ? Visibility.Visible : Visibility.Collapsed;
            noRadiusNote.Visibility = usesRadius ? Visibility.Collapsed : Visibility.Visible;
            operationHint.Text = Loc.T(DeliveryMaskHintKey(operation));
        }

        operationChoices.SelectionChanged += (_, _) =>
        {
            if (operationChoices.SelectedIndex >= 0) ShowOperation(ChosenOperation());
        };
        // The picker already holds the remembered refinement, and a change handler would not fire for it:
        // showing it once keeps the radius row and the hint off the panel's own opening defaults.
        ShowOperation(ChosenOperation());

        if (await ShowProjectDialogAsync(dialog) != ContentDialogResult.Primary) return;
        if (windowClosed || !ReferenceEquals(document, owner)) return;

        if (layerBox.SelectedItem is not ComboBoxItem { Tag: Guid target })
        { SetStatus(Loc.T("DS_MaskNeedTarget")); return; }

        var chosenOperation = ChosenOperation();
        int radius = DeliveryRadius(radiusSlider);
        AlphaRefineLayerResult? refined;
        try
        {
            refined = MaskFeatherAndMorphologyLibrary.ApplyAlphaRefineToLayer(owner, target,
                MaskFeatherAndMorphologyLibrary.Name(chosenOperation), radius);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or ProjectFormatException)
        {
            Report(Loc.T("DS_MaskFailed"), error);
            return;
        }

        // A null result is the library's refusal: the layer stopped being an editable raster — it was locked,
        // retyped or removed while the dialog was open — and nothing was written.
        if (refined is null) { SetStatus(Loc.T("DS_MaskRefused")); return; }
        // A refinement that would leave every alpha byte where it was publishes no history step at all.
        if (!refined.Changed) { SetStatus(Loc.T("DS_MaskNoChange")); return; }

        lastMaskOperation = MaskFeatherAndMorphologyLibrary.Name(chosenOperation);
        lastMaskRadius = radius;
        RefreshAll();
        var stats = refined.Stats;
        SetStatus(Loc.F("DS_MaskApplied", DeliveryLayerName(owner, target),
            Loc.T(DeliveryMaskNameKey(chosenOperation)), stats.ChangedPixels,
            DeliveryPercent(DeliveryShare(stats.PartialPixels, stats.TotalPixels))));
    }

    /// <summary>
    /// The raster layers an edge refinement can rewrite: the same gate
    /// <see cref="MaskFeatherAndMorphologyLibrary"/> applies itself — an ordinary raster layer with stored
    /// pixels, not a folder, an adjustment, live text, a shape or a web scene — and unlocked against pixel and
    /// transparency edits, so the picker never offers a layer the library would refuse. Top of the stack first,
    /// the order the layer panel shows.
    /// </summary>
    private static List<ProjectLayerRecord> DeliveryRasterLayers(EditorDocument owner)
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

    /// <summary>The picker index of a refinement the library spells, 0 when the remembered name is no longer one.</summary>
    private static int DeliveryMaskIndex(string operation)
    {
        for (int index = 0; index < DeliveryMaskOperations.Length; index++)
            if (string.Equals(MaskFeatherAndMorphologyLibrary.Name(DeliveryMaskOperations[index]), operation,
                StringComparison.OrdinalIgnoreCase))
                return index;
        return 0;
    }

    /// <summary>The resource key naming one refinement in the picker, the hint and the status line.</summary>
    private static string DeliveryMaskNameKey(AlphaMorphologyOperation operation) => operation switch
    {
        AlphaMorphologyOperation.Dilate => "DS_MaskDilate",
        AlphaMorphologyOperation.Feather => "DS_MaskFeather",
        AlphaMorphologyOperation.Choke => "DS_MaskChoke",
        AlphaMorphologyOperation.Invert => "DS_MaskInvert",
        _ => "DS_MaskErode",
    };

    /// <summary>The refinement's one-line description; that is the picker's name key plus "Hint".</summary>
    private static string DeliveryMaskHintKey(AlphaMorphologyOperation operation) =>
        DeliveryMaskNameKey(operation) + "Hint";

    // ------------------------------------------------------------------ platform delivery

    /// <summary>
    /// Motion Effects ▸ Platform Check…: <see cref="SocialMediaExportPresetLibrary"/>'s audit of the open
    /// project against one platform specification, with the deterministic FFmpeg arguments that render it. The
    /// panel writes nothing: it compares the canvas size, the canvas shape, the timeline rate and its length
    /// with the preset, prints every finding with the measured fact and the concrete fix, and rebuilds both the
    /// verdict and the command on each preset change.
    /// </summary>
    private async void ShowSocialComplianceDialogAsync()
    {
        StopTimelinePlayback();
        if (document is not { } owner) { SetStatus(Loc.T("DS_SocialNeedProject")); return; }
        if (ProjectEditsInFlight || projectDialogDepth > 0 || windowClosed) return;

        var presets = SocialMediaExportPresetLibrary.GetAllPresets();
        var presetBox = new ComboBox
        {
            Name = "DeliverySocialPreset", Header = Loc.T("DS_SocialPreset"), MinWidth = 340,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetAutomationId(presetBox, presetBox.Name);
        int opening = 0;
        for (int at = 0; at < presets.Count; at++)
        {
            var preset = presets[at];
            presetBox.Items.Add(new ComboBoxItem { Content = preset.Name, Tag = preset.Id });
            if (string.Equals(preset.Id, lastSocialPresetId, StringComparison.OrdinalIgnoreCase)) opening = at;
        }
        presetBox.SelectedIndex = Math.Clamp(opening, 0, presets.Count - 1);

        var specText = new TextBlock { FontSize = 12, Opacity = .72, TextWrapping = TextWrapping.Wrap };
        var verdictText = new TextBlock
        {
            FontSize = Tokens.TypeBody, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap,
        };
        var measuredText = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap };
        var issuesHeader = new TextBlock { FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
        var issuesPanel = new StackPanel { Spacing = 8 };

        var hardwareCheck = new CheckBox
        {
            Content = Loc.T("DS_SocialHardware"), IsChecked = lastSocialHardwareEncoder, MinWidth = 0,
        };
        AutomationProperties.SetAutomationId(hardwareCheck, "DeliverySocialHardware");
        AutomationProperties.SetName(hardwareCheck, Loc.T("DS_SocialHardware"));

        // The argument list is one line a person copies into a shell, wrapped so the whole command is visible
        // without scrolling sideways through a modal panel.
        var ffmpegBox = new TextBox
        {
            Name = "DeliverySocialFfmpeg", Header = Loc.T("DS_SocialFfmpegHeader"), IsReadOnly = true,
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 132,
            FontFamily = new FontFamily("Consolas"),
        };
        AutomationProperties.SetAutomationId(ffmpegBox, ffmpegBox.Name);
        AutomationProperties.SetName(ffmpegBox, Loc.T("DS_SocialFfmpegHeader"));

        var body = new StackPanel { Spacing = 10, MinWidth = 480 };
        body.Children.Add(DeliveryNote("DS_SocialIntro"));
        body.Children.Add(presetBox);
        body.Children.Add(specText);
        body.Children.Add(verdictText);
        body.Children.Add(measuredText);
        body.Children.Add(issuesHeader);
        body.Children.Add(new ScrollViewer
        {
            Content = issuesPanel, MaxHeight = 240,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        });
        body.Children.Add(hardwareCheck);
        body.Children.Add(ffmpegBox);
        body.Children.Add(DeliveryNote("DS_SocialFfmpegHint"));
        body.Children.Add(DeliveryNote("DS_SocialHintReadOnly"));

        var dialog = new ContentDialog
        {
            Title = Loc.T("DS_SocialTitle"),
            Content = new ScrollViewer
            {
                Content = body, MaxHeight = 640,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            },
            CloseButtonText = Loc.T("DS_SocialClose"),
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = Content.XamlRoot,
        };

        // One finding: the severity and the area it belongs to on a line, the measured fact under it, and the
        // concrete fix under that. The message and the recommendation are the library's own prose because they
        // carry the measurement — the canvas that was found, the rate that was found, the ceiling that applies.
        FrameworkElement IssueRow(SocialComplianceIssue issue)
        {
            bool blocking = issue.IsBlocking;
            var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            line.Children.Add(new TextBlock
            {
                Text = Loc.T(blocking ? "DS_SocialError" : "DS_SocialWarning"), FontSize = 11,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = new SolidColorBrush(blocking ? DeliveryFailColor : DeliveryAdviceColor),
            });
            line.Children.Add(new TextBlock
            {
                Text = Loc.T(DeliveryAreaKey(issue.Area)), FontSize = 11, Opacity = .6,
            });
            var row = new StackPanel { Spacing = 2 };
            row.Children.Add(line);
            row.Children.Add(new TextBlock { Text = issue.Message, FontSize = 12, TextWrapping = TextWrapping.Wrap });
            if (issue.Recommendation.Length > 0)
            {
                row.Children.Add(new TextBlock
                {
                    Text = issue.Recommendation, FontSize = 11, Opacity = .65, TextWrapping = TextWrapping.Wrap,
                });
            }
            return row;
        }

        // Audits the document as it stands now and rebuilds every readout, which is what makes the preset picker
        // and the encoder switch show their own result instead of leaving the panel on the audit it opened with.
        bool Render()
        {
            if (!ReferenceEquals(document, owner)) return false;
            if (presetBox.SelectedItem is not ComboBoxItem { Tag: string presetId }) return false;
            if (SocialMediaExportPresetLibrary.TryGetPreset(presetId) is not { } preset) return false;

            SocialComplianceReport report;
            IReadOnlyList<string> arguments;
            try
            {
                report = SocialMediaExportPresetLibrary.AuditProjectForPreset(owner.Snapshot, preset.Id);
                arguments = SocialMediaExportPresetLibrary.BuildFfmpegArgsForPreset(preset.Id, DeliveryRenderPattern,
                    audioPath: null,
                    outputPath: preset.Id + SocialMediaExportPresetLibrary.OutputExtension,
                    preferHardwareEncoder: hardwareCheck.IsChecked == true);
            }
            catch (Exception error) when (error is ArgumentException or KeyNotFoundException or ProjectFormatException)
            {
                Report(Loc.T("DS_SocialFailed"), error);
                return false;
            }

            specText.Text = Loc.F("DS_SocialSpec", preset.Width, preset.Height, preset.AspectRatio,
                preset.FramesPerSecond, preset.MaxDurationMinutes, preset.VideoBitrateKbps,
                preset.AudioBitrateKbps);
            // The timeline facts are printed only when the format really holds them: a project without a
            // timeline has no rate and no length, and inventing one would turn an unknown into a measurement.
            string timeline = report.FramesPerSecond is int rate && report.DurationSeconds is double seconds
                ? Loc.F("DS_SocialTimeline", rate, SocialMediaExportPresetLibrary.FormatDuration(seconds))
                : Loc.T("DS_SocialNoTimeline");
            measuredText.Text = Loc.F("DS_SocialMeasured", report.Width, report.Height, report.AspectRatio)
                + " · " + timeline;

            verdictText.Text = report.IsCompliant
                ? report.WarningCount == 0
                    ? Loc.F("DS_SocialPass", preset.Name)
                    : Loc.F("DS_SocialPassWarnings", preset.Name, report.WarningCount)
                : Loc.F("DS_SocialBlocked", preset.Name, report.ErrorCount);
            verdictText.Foreground = new SolidColorBrush(!report.IsCompliant ? DeliveryFailColor
                : report.WarningCount > 0 ? DeliveryAdviceColor : DeliveryPassColor);

            issuesHeader.Text = report.Issues.Count == 0
                ? Loc.T("DS_SocialIssuesNone")
                : Loc.F("DS_SocialIssuesHeader", report.Issues.Count);
            issuesPanel.Children.Clear();
            foreach (var issue in report.Issues) issuesPanel.Children.Add(IssueRow(issue));

            ffmpegBox.Text = string.Join(" ", arguments);
            return true;
        }

        // The encoder switch only changes the command, so it re-renders the panel rather than re-auditing it.
        hardwareCheck.Click += (_, _) => Render();
        presetBox.SelectionChanged += (_, _) =>
        {
            if (presetBox.SelectedIndex >= 0) Render();
        };

        if (!Render()) return;
        await ShowProjectDialogAsync(dialog);
        if (presetBox.SelectedItem is ComboBoxItem { Tag: string chosen }) lastSocialPresetId = chosen;
        lastSocialHardwareEncoder = hardwareCheck.IsChecked == true;
    }

    /// <summary>The resource key naming the part of a delivery a finding is about.</summary>
    private static string DeliveryAreaKey(SocialComplianceArea area) => area switch
    {
        SocialComplianceArea.AspectRatio => "DS_SocialAreaAspectRatio",
        SocialComplianceArea.FrameRate => "DS_SocialAreaFrameRate",
        SocialComplianceArea.Duration => "DS_SocialAreaDuration",
        SocialComplianceArea.Timeline => "DS_SocialAreaTimeline",
        _ => "DS_SocialAreaResolution",
    };

    // ------------------------------------------------------------------ helpers

    /// <summary>
    /// One explanation line under a control, in the shared dialog look. The name is spelled out rather than
    /// reusing another suite's caption helper, so the partials never have to agree on a signature.
    /// </summary>
    private static TextBlock DeliveryNote(string key) => new()
    {
        Text = Loc.T(key), FontSize = 11, Opacity = .65, TextWrapping = TextWrapping.Wrap,
    };

    /// <summary>A layer's name at the time the status line is written, blank when it has already left.</summary>
    private static string DeliveryLayerName(EditorDocument owner, Guid id) =>
        owner.Snapshot.Manifest.Layers.FirstOrDefault(layer => layer.Id == id)?.Name ?? "";

    /// <summary>A radius dial as the whole pixel count the library validates, inside its published range.</summary>
    private static int DeliveryRadius(Slider slider) => double.IsNaN(slider.Value)
        ? MaskFeatherAndMorphologyLibrary.DefaultRadius
        : (int)Math.Round(Math.Clamp(slider.Value, MaskFeatherAndMorphologyLibrary.MinRadius,
            MaskFeatherAndMorphologyLibrary.MaxRadius));

    /// <summary>One of a picture's pixel counts as a share of the whole, 0 when the picture is empty.</summary>
    private static double DeliveryShare(int count, int total) => total <= 0 ? 0 : (double)count / total;

    /// <summary>A 0–1 share as the dialogs print it, without a trailing ".0".</summary>
    private static string DeliveryPercent(double share) =>
        (double.IsFinite(share) ? Math.Clamp(share, 0, 1) : 0).ToString("0.#", CultureInfo.InvariantCulture) + "%";
}
