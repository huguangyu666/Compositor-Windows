using Compositor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using System.Globalization;

namespace Compositor.App;

/// <summary>
/// The Wave 22 and 23 editing power suite behind three cards in the motion-effects library: the four
/// two-layer cuts of <see cref="TransitionPackLibrary"/> — dip to color, whip push, zoom punch and cross
/// dissolve — the Reinhard statistics transfer of <see cref="ColorMatchTransferLibrary"/> that grades one
/// plate onto another's palette, and the align / distribute / grid geometry of
/// <see cref="LayerAlignmentAndDistributeLibrary"/>.
/// <para>
/// Every dialog only chooses arguments; the library plans, authors and commits. A cut keys both shots and
/// their supporting layers, a color match rewrites the target's own asset and a layout gesture moves the
/// selected branches, each as exactly one Undo step, so a refusal leaves the document, the timeline, the
/// placements and the history untouched. That is what keeps the dialog and the MCP tool agreeing on what
/// the same request produces: the history step name, the layer names, the clip window, the bytes a match
/// writes and the boxes a grid solves are the library's, not the panel's.
/// </para>
/// <para>
/// All three handlers follow the app's dialog contract: they stop playback, refuse early with their own
/// status line when the project or the layer stack cannot carry the operation, build plain controls with
/// automation ids, and report a typed failure through <see cref="MainWindow.Report"/> rather than letting
/// an exception reach the dispatcher.
/// </para>
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>Frame rate assumed for a document that has no timeline yet, the rate the app authors one at.</summary>
    private const int PowerFallbackFramesPerSecond = 30;

    /// <summary>Height the align panel lets its layer list reach before it scrolls instead of growing.</summary>
    private const double PowerAlignListHeight = 168;

    // --- scene transitions ---

    /// <summary>The four cuts <see cref="TransitionPackLibrary"/> authors, in the order the dialog lists them.</summary>
    private enum PowerTransitionKind
    {
        /// <summary>An opaque card of one color, under which the two shots swap.</summary>
        DipToColor,

        /// <summary>Both plates travel as one block and the seam is smeared by motion blur.</summary>
        WhipPush,

        /// <summary>The cut hides inside one continuous magnification.</summary>
        ZoomPunch,

        /// <summary>A short blend that breathes outward while the shots mix.</summary>
        CrossDissolve,
    }

    /// <summary>The cut the last transition dialog was confirmed with, so reopening starts there.</summary>
    private static PowerTransitionKind lastTransitionKind = PowerTransitionKind.DipToColor;

    /// <summary>The whip direction the last transition dialog was confirmed with.</summary>
    private static string lastTransitionDirection = "left";

    /// <summary>The window length the last transition dialog was confirmed with, in frames.</summary>
    private static double lastTransitionFrames = TransitionPackLibrary.DefaultDipToColorFrames;

    // --- color match ---

    /// <summary>The blend the last color match was confirmed with, 0 through 1.</summary>
    private static double lastColorMatchStrength = ColorMatchTransferLibrary.DefaultStrength;

    // --- align, distribute and grid ---

    /// <summary>The three gestures the layout dialog offers, in the order it lists them.</summary>
    private enum PowerArrangeMode
    {
        /// <summary>Every selected branch meets one edge of the canvas or of the selection's own box.</summary>
        Align,

        /// <summary>Equal center-to-center spacing along one axis, with the extremes pinned.</summary>
        Distribute,

        /// <summary>A row-major matrix of N columns, each branch centered — and optionally fitted — in its cell.</summary>
        Grid,
    }

    /// <summary>The gesture the last layout dialog was confirmed with.</summary>
    private static PowerArrangeMode lastArrangeMode = PowerArrangeMode.Align;

    /// <summary>The alignment the last layout dialog was confirmed with, as an index into the library's names.</summary>
    private static int lastAlignChoice;

    /// <summary>Whether the last alignment measured against the canvas rather than the selection's own box.</summary>
    private static bool lastAlignToCanvas = true;

    /// <summary>Whether the last distribution ran along x rather than y.</summary>
    private static bool lastDistributeHorizontal = true;

    /// <summary>The column count the last grid was confirmed with.</summary>
    private static double lastGridColumns = 3;

    /// <summary>Whether the last grid fitted each branch to its cell instead of only centering it there.</summary>
    private static bool lastGridScaleToFit = true;

    // ------------------------------------------------------------------ scene transition

    /// <summary>
    /// Motion Effects ▸ Scene Transition…: the four two-layer cuts of <see cref="TransitionPackLibrary"/> at
    /// the playhead. The dialog picks the outgoing and incoming shots, the cut, the direction of a whip and
    /// the length of the window; the library widens both clips, keys both sides and publishes the whole cut
    /// as one Undo step, so nothing here writes a clip, a key or a supporting layer itself.
    /// </summary>
    private async void ShowSceneTransitionDialogAsync()
    {
        StopTimelinePlayback();
        if (document is not { } owner) { SetStatus(Loc.T("EPS_TransitionNeedProject")); return; }
        if (ProjectEditsInFlight || projectDialogDepth > 0 || windowClosed) return;

        var shots = PowerShotLayers(owner);
        if (shots.Count < 2) { SetStatus(Loc.T("EPS_TransitionNeedLayers")); return; }

        int framesPerSecond = PowerFrameRate(owner);
        var showing = lastTransitionKind;
        // The selected shot opens the dialog as its outgoing side, which is what an editor applying a cut
        // to the shot they are working on expects; a selection the library would refuse falls back to the top.
        Guid preferred = SelectedLayer is { } selected && shots.Any(shot => shot.Id == selected.Id)
            ? selected.Id : shots[0].Id;

        var outgoingBox = PowerLayerChooser("PowerTransitionOutgoing", "EPS_TransitionOutgoing", shots, preferred);
        var incomingBox = PowerLayerChooser("PowerTransitionIncoming", "EPS_TransitionIncoming", shots,
            (shots.FirstOrDefault(shot => shot.Id != preferred) ?? shots[^1]).Id);

        var kindChoices = new RadioButtons
        {
            Name = "PowerTransitionKind", Header = Loc.T("EPS_TransitionKindHeader"),
            ItemsSource = new[]
            {
                Loc.T("EPS_TransitionDip"), Loc.T("EPS_TransitionWhip"),
                Loc.T("EPS_TransitionZoom"), Loc.T("EPS_TransitionDissolve"),
            },
            SelectedIndex = (int)showing,
        };
        AutomationProperties.SetAutomationId(kindChoices, kindChoices.Name);
        var kindHint = PowerNote(PowerTransitionHintKey(showing));

        var directionChoices = new RadioButtons
        {
            Name = "PowerTransitionDirection", Header = Loc.T("EPS_TransitionDirectionHeader"),
            ItemsSource = new[]
            {
                Loc.T("EPS_TransitionDirectionLeft"), Loc.T("EPS_TransitionDirectionRight"),
                Loc.T("EPS_TransitionDirectionUp"), Loc.T("EPS_TransitionDirectionDown"),
            },
            SelectedIndex = PowerDirectionIndex(lastTransitionDirection),
        };
        AutomationProperties.SetAutomationId(directionChoices, directionChoices.Name);

        // Only the whip has a direction: the other three cut along the frame's own axes.
        var directionPanel = new StackPanel
        {
            Spacing = 4,
            Visibility = showing == PowerTransitionKind.WhipPush ? Visibility.Visible : Visibility.Collapsed,
        };
        directionPanel.Children.Add(directionChoices);
        directionPanel.Children.Add(PowerNote("EPS_TransitionDirectionHint"));

        var framesBox = new NumberBox
        {
            Name = "PowerTransitionFrames", Header = Loc.T("EPS_TransitionFrames"),
            Value = Math.Clamp(lastTransitionFrames,
                TransitionPackLibrary.MinDurationFrames, TransitionPackLibrary.MaxDurationFrames),
            Minimum = TransitionPackLibrary.MinDurationFrames, Maximum = TransitionPackLibrary.MaxDurationFrames,
            SmallChange = 1, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
            HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 180,
        };
        AutomationProperties.SetAutomationId(framesBox, framesBox.Name);

        var windowText = new TextBlock { FontSize = 12, Opacity = .72, TextWrapping = TextWrapping.Wrap };

        var body = new StackPanel { Spacing = 10, MinWidth = 460 };
        body.Children.Add(PowerNote("EPS_TransitionIntro"));
        body.Children.Add(outgoingBox);
        body.Children.Add(incomingBox);
        body.Children.Add(kindChoices);
        body.Children.Add(kindHint);
        body.Children.Add(directionPanel);
        body.Children.Add(framesBox);
        body.Children.Add(PowerNote("EPS_TransitionFramesHint"));
        body.Children.Add(windowText);
        body.Children.Add(PowerNote("EPS_TransitionHintUndo"));

        var dialog = new ContentDialog
        {
            Title = Loc.T("EPS_TransitionTitle"),
            Content = new ScrollViewer
            {
                Content = body, MaxHeight = 600,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            },
            PrimaryButtonText = Loc.T("EPS_TransitionApply"),
            CloseButtonText = Loc.T("T_Dlg_Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Content.XamlRoot,
        };

        PowerTransitionKind ChosenKind() =>
            (PowerTransitionKind)Math.Clamp(kindChoices.SelectedIndex, 0, (int)PowerTransitionKind.CrossDissolve);

        void UpdateWindow()
        {
            int span = PowerFrameCount(framesBox);
            int first = Math.Clamp(timelineFrame, 0, Math.Max(0, ProjectTimeline.MaxFrames - span));
            windowText.Text = Loc.F("EPS_TransitionWindow", first, first + span - 1, framesPerSecond);
        }

        void ShowKind(PowerTransitionKind next)
        {
            // A duration still sitting on the cut being left follows to the new cut's own default, so the
            // whip starts on its brisk 14 frames instead of the dip's 16 without anyone retyping it.
            if (next != showing && Math.Abs(framesBox.Value - PowerTransitionDefaultFrames(showing)) < .5)
                framesBox.Value = PowerTransitionDefaultFrames(next);
            showing = next;
            kindHint.Text = Loc.T(PowerTransitionHintKey(next));
            directionPanel.Visibility = next == PowerTransitionKind.WhipPush
                ? Visibility.Visible : Visibility.Collapsed;
            UpdateWindow();
        }

        // Handlers go on after the initial values: the pickers already hold the remembered choices, which a
        // change handler would otherwise read back over the defaults on the way in.
        kindChoices.SelectionChanged += (_, _) =>
        {
            if (kindChoices.SelectedIndex >= 0) ShowKind(ChosenKind());
        };
        outgoingBox.SelectionChanged += (_, _) =>
        {
            // A cut needs two different shots, so a picker that lands on the other side's shot moves itself
            // off it instead of leaving the panel holding a request the library would refuse.
            if (PowerChosenLayer(outgoingBox) != PowerChosenLayer(incomingBox)) return;
            for (int index = 0; index < incomingBox.Items.Count; index++)
                if (incomingBox.Items[index] is ComboBoxItem { Tag: Guid id } && id != PowerChosenLayer(outgoingBox))
                { incomingBox.SelectedIndex = index; return; }
        };
        framesBox.ValueChanged += (_, _) => UpdateWindow();
        ShowKind(showing);

        if (await ShowProjectDialogAsync(dialog) != ContentDialogResult.Primary) return;
        if (windowClosed || !ReferenceEquals(document, owner)) return;

        if (PowerChosenLayer(outgoingBox) is not { } outgoingId || PowerChosenLayer(incomingBox) is not { } incomingId)
        { SetStatus(Loc.T("EPS_TransitionNeedLayers")); return; }

        var kind = ChosenKind();
        int duration = PowerFrameCount(framesBox);
        int startFrame = Math.Clamp(timelineFrame, 0, Math.Max(0, ProjectTimeline.MaxFrames - duration));
        string direction = TransitionPackLibrary.Directions[
            Math.Clamp(directionChoices.SelectedIndex, 0, TransitionPackLibrary.Directions.Length - 1)];

        bool applied;
        try
        {
            applied = kind switch
            {
                PowerTransitionKind.DipToColor => TransitionPackLibrary.ApplyDipToColorTransition(owner,
                    outgoingId, incomingId, startFrame, duration),
                PowerTransitionKind.WhipPush => TransitionPackLibrary.ApplyWhipPushTransition(owner,
                    outgoingId, incomingId, startFrame, duration, direction),
                PowerTransitionKind.ZoomPunch => TransitionPackLibrary.ApplyZoomPunchTransition(owner,
                    outgoingId, incomingId, startFrame, duration),
                _ => TransitionPackLibrary.ApplyCrossDissolveTransition(owner, outgoingId, incomingId,
                    startFrame, duration),
            };
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or ProjectFormatException)
        {
            Report(Loc.T("EPS_TransitionFailed"), error);
            return;
        }

        // A false is the library's refusal — a shot that is locked, media or grouped, a window that leaves
        // the timeline, or a pixel budget the dip's card would not fit — and nothing was written.
        if (!applied) { SetStatus(Loc.T("EPS_TransitionRefused")); return; }

        lastTransitionKind = kind;
        lastTransitionDirection = direction;
        lastTransitionFrames = duration;

        // The library leaves the incoming shot active, so the panel selects what the cut lands on, and the
        // playhead parks on the hand-off frame where the two shots swap rather than on the window's first.
        if (owner.Snapshot.Manifest.ActiveLayerId is { } active) SelectEditorLayer(owner, active);
        int handoff = Math.Clamp(startFrame + duration / 2, 0, ProjectTimeline.MaxFrames - 1);
        ShowTimeline(true); timelinePreview.IsChecked = true; SeekTimeline(handoff); RefreshAll();
        SetStatus(Loc.F("EPS_TransitionApplied", Loc.T(PowerTransitionNameKey(kind)),
            PowerLayerName(owner, outgoingId), PowerLayerName(owner, incomingId), duration));
    }

    /// <summary>The resource key naming one cut in the picker, the status line and the history step it lands as.</summary>
    private static string PowerTransitionNameKey(PowerTransitionKind kind) => kind switch
    {
        PowerTransitionKind.DipToColor => "EPS_TransitionDip",
        PowerTransitionKind.WhipPush => "EPS_TransitionWhip",
        PowerTransitionKind.ZoomPunch => "EPS_TransitionZoom",
        _ => "EPS_TransitionDissolve",
    };

    /// <summary>The cut's one-line description; that is the picker's name key plus "Hint".</summary>
    private static string PowerTransitionHintKey(PowerTransitionKind kind) => PowerTransitionNameKey(kind) + "Hint";

    /// <summary>The library's own default span per cut, for a dialog that has not been tuned for one yet.</summary>
    private static double PowerTransitionDefaultFrames(PowerTransitionKind kind) => kind switch
    {
        PowerTransitionKind.DipToColor => TransitionPackLibrary.DefaultDipToColorFrames,
        PowerTransitionKind.WhipPush => TransitionPackLibrary.DefaultWhipPushFrames,
        PowerTransitionKind.ZoomPunch => TransitionPackLibrary.DefaultZoomPunchFrames,
        _ => TransitionPackLibrary.DefaultCrossDissolveFrames,
    };

    /// <summary>The picker index of a direction the library spells, 0 when the remembered one no longer is.</summary>
    private static int PowerDirectionIndex(string direction)
    {
        for (int index = 0; index < TransitionPackLibrary.Directions.Length; index++)
            if (string.Equals(TransitionPackLibrary.Directions[index], direction, StringComparison.OrdinalIgnoreCase))
                return index;
        return 0;
    }

    /// <summary>
    /// The layers that can carry one side of a cut: the same gate <see cref="TransitionPackLibrary"/> applies
    /// itself — a drawable raster shot with a valid placement and no position lock — so the pickers never
    /// offer a layer the library would refuse.
    /// </summary>
    private static List<ProjectLayerRecord> PowerShotLayers(EditorDocument owner)
    {
        var shots = owner.Snapshot.Manifest.Layers
            .Where(layer => !layer.IsGroupOrFalse && layer.Adjustment is null && layer.ImageFile is not null
                && layer.Transform.IsValid && owner.CanEditLayer(layer.Id, LayerLocks.Position))
            .ToList();
        // The pickers read top of the stack first, the same order the layer panel shows.
        shots.Reverse();
        return shots;
    }

    // ------------------------------------------------------------------ color match

    /// <summary>
    /// Motion Effects ▸ Color Match Transfer…: <see cref="ColorMatchTransferLibrary"/>'s Reinhard transfer
    /// from one raster layer onto another. The dialog picks the target that is graded, the reference whose
    /// look is copied and how far to move toward it; the library measures both plates, moves the target's
    /// own pixels and publishes them as one Undo step, at the target's own size and without touching its
    /// placement, masks or keys.
    /// </summary>
    private async void ShowColorMatchDialogAsync()
    {
        StopTimelinePlayback();
        if (document is not { } owner) { SetStatus(Loc.T("EPS_ColorMatchNeedProject")); return; }
        if (ProjectEditsInFlight || projectDialogDepth > 0 || windowClosed) return;

        var targets = PowerRasterLayers(owner, editable: true);
        var references = PowerRasterLayers(owner, editable: false);
        if (targets.Count == 0 || references.Count == 0) { SetStatus(Loc.T("EPS_ColorMatchNeedLayers")); return; }

        Guid preferred = SelectedLayer is { } selected && targets.Any(layer => layer.Id == selected.Id)
            ? selected.Id : targets[0].Id;
        var targetBox = PowerLayerChooser("PowerColorMatchTarget", "EPS_ColorMatchTarget", targets, preferred);
        // A reference that is the target itself has nothing to copy, so the panel opens on another plate
        // whenever the project holds one and leaves the self-match to a caller who picks it deliberately.
        var referenceBox = PowerLayerChooser("PowerColorMatchReference", "EPS_ColorMatchReference", references,
            (references.FirstOrDefault(layer => layer.Id != preferred) ?? references[0]).Id);

        var strengthSlider = new Slider
        {
            Name = "PowerColorMatchStrength", Minimum = 0, Maximum = 100, StepFrequency = 1, Width = 240,
            Value = Math.Round(Math.Clamp(lastColorMatchStrength,
                ColorMatchTransferLibrary.MinStrength, ColorMatchTransferLibrary.MaxStrength) * 100),
        };
        AutomationProperties.SetAutomationId(strengthSlider, strengthSlider.Name);
        var strengthReadout = new TextBlock
        {
            Text = PowerPercent(strengthSlider.Value / 100), FontSize = 11, MinWidth = 44,
            VerticalAlignment = VerticalAlignment.Center,
        };
        strengthSlider.ValueChanged += (_, args) => strengthReadout.Text = PowerPercent(args.NewValue / 100);

        var strengthRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        strengthRow.Children.Add(new TextBlock
        {
            Text = Loc.T("EPS_ColorMatchStrength"), MinWidth = 118, VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        });
        strengthRow.Children.Add(strengthSlider);
        strengthRow.Children.Add(strengthReadout);

        var body = new StackPanel { Spacing = 10, MinWidth = 460 };
        body.Children.Add(PowerNote("EPS_ColorMatchIntro"));
        body.Children.Add(targetBox);
        body.Children.Add(referenceBox);
        body.Children.Add(strengthRow);
        body.Children.Add(PowerNote("EPS_ColorMatchStrengthHint"));
        body.Children.Add(PowerNote("EPS_ColorMatchHintUndo"));

        var dialog = new ContentDialog
        {
            Title = Loc.T("EPS_ColorMatchTitle"),
            Content = new ScrollViewer
            {
                Content = body, MaxHeight = 560,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            },
            PrimaryButtonText = Loc.T("EPS_ColorMatchApply"),
            CloseButtonText = Loc.T("T_Dlg_Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Content.XamlRoot,
        };

        if (await ShowProjectDialogAsync(dialog) != ContentDialogResult.Primary) return;
        if (windowClosed || !ReferenceEquals(document, owner)) return;

        if (PowerChosenLayer(targetBox) is not { } targetId
            || PowerChosenLayer(referenceBox) is not { } referenceId)
        { SetStatus(Loc.T("EPS_ColorMatchNeedLayers")); return; }

        double strength = PowerFraction(strengthSlider);
        ColorMatchLayerResult? matched;
        try { matched = ColorMatchTransferLibrary.ApplyColorMatchToLayer(owner, targetId, referenceId, strength); }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or ProjectFormatException)
        {
            Report(Loc.T("EPS_ColorMatchFailed"), error);
            return;
        }

        // A null result is the library's refusal: a target that stopped being an editable raster while the
        // dialog was open, or a reference that no longer carries stored pixels. Nothing was written.
        if (matched is null) { SetStatus(Loc.T("EPS_ColorMatchRefused")); return; }
        // A match that left every visible byte where it was publishes no history step at all, and saying so
        // is worth more than reporting a step that is not on the undo stack.
        if (!matched.Changed) { SetStatus(Loc.T("EPS_ColorMatchNoChange")); return; }

        lastColorMatchStrength = strength;
        RefreshAll();
        SetStatus(Loc.F("EPS_ColorMatchApplied", PowerLayerName(owner, targetId),
            PowerLayerName(owner, referenceId), PowerPercent(strength)));
    }

    /// <summary>
    /// The raster layers a color match can work on: the same gate the library applies — not a folder, an
    /// adjustment, live text, a shape or a web scene, with pixels stored for it — plus, when the layer is
    /// being graded, the pixel and transparency locks that make it read-only.
    /// </summary>
    private static List<ProjectLayerRecord> PowerRasterLayers(EditorDocument owner, bool editable)
    {
        var layers = owner.Snapshot.Manifest.Layers
            .Where(layer => !layer.IsGroupOrFalse && layer.Adjustment is null && layer.Text is null
                && layer.Shape is null && layer.WebScene is null && layer.ImageFile is not null
                && owner.Snapshot.Images.ContainsKey(layer.Id)
                && (!editable || owner.CanEditLayer(layer.Id, LayerLocks.Pixels | LayerLocks.Transparency)))
            .ToList();
        layers.Reverse();
        return layers;
    }

    // ------------------------------------------------------------------ align, distribute and grid

    /// <summary>
    /// Motion Effects ▸ Align &amp; Grid…: <see cref="LayerAlignmentAndDistributeLibrary"/>'s geometric
    /// gestures over the layers the panel's check list holds. The dialog picks the gesture, the layers and
    /// that gesture's own arguments — the edge a selection meets, the axis it is spaced along, or the column
    /// count of a grid — and the library moves the branches as one Undo step without touching a pixel.
    /// </summary>
    private async void ShowLayerAlignDialogAsync()
    {
        StopTimelinePlayback();
        if (document is not { } owner) { SetStatus(Loc.T("EPS_AlignNeedProject")); return; }
        if (ProjectEditsInFlight || projectDialogDepth > 0 || windowClosed) return;

        var candidates = PowerArrangeableLayers(owner);
        if (candidates.Count == 0) { SetStatus(Loc.T("EPS_AlignNeedLayers")); return; }

        var showing = lastArrangeMode;

        var modeChoices = new RadioButtons
        {
            Name = "PowerAlignMode", Header = Loc.T("EPS_AlignModeHeader"),
            ItemsSource = new[]
            {
                Loc.T("EPS_AlignModeAlign"), Loc.T("EPS_AlignModeDistribute"), Loc.T("EPS_AlignModeGrid"),
            },
            SelectedIndex = (int)showing,
        };
        AutomationProperties.SetAutomationId(modeChoices, modeChoices.Name);
        var modeHint = PowerNote(PowerArrangeHintKey(showing));

        // The check list starts on the canvas selection, so a gesture aimed at what is already selected needs
        // no second pick; the two buttons let a grid over the whole stack be asked for without ticking rows.
        var layerChecks = new List<CheckBox>();
        var layerPanel = new StackPanel { Spacing = 2 };
        foreach (var layer in candidates)
        {
            var check = new CheckBox
            {
                Content = layer.Name, Tag = layer.Id, MinWidth = 0,
                IsChecked = selectedLayerIds.Contains(layer.Id),
            };
            AutomationProperties.SetAutomationId(check, "PowerAlignLayer_" + layer.Id.ToString("N"));
            layerChecks.Add(check);
            layerPanel.Children.Add(check);
        }

        var selectAll = new Button
        {
            Name = "PowerAlignSelectAll", Content = Loc.T("EPS_AlignSelectAll"),
            Padding = new Thickness(10, 4, 10, 4),
        };
        AutomationProperties.SetAutomationId(selectAll, selectAll.Name);
        var selectNone = new Button
        {
            Name = "PowerAlignSelectNone", Content = Loc.T("EPS_AlignSelectNone"),
            Padding = new Thickness(10, 4, 10, 4),
        };
        AutomationProperties.SetAutomationId(selectNone, selectNone.Name);
        selectAll.Click += (_, _) => { foreach (var check in layerChecks) check.IsChecked = true; };
        selectNone.Click += (_, _) => { foreach (var check in layerChecks) check.IsChecked = false; };

        var layerHeader = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        layerHeader.Children.Add(new TextBlock
        {
            Text = Loc.T("EPS_AlignLayersHeader"), FontSize = 13,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
        });
        layerHeader.Children.Add(selectAll);
        layerHeader.Children.Add(selectNone);

        var alignBox = new ComboBox
        {
            Name = "PowerAlignDirection", Header = Loc.T("EPS_AlignDirection"),
            HorizontalAlignment = HorizontalAlignment.Stretch, MinWidth = 320,
        };
        AutomationProperties.SetAutomationId(alignBox, alignBox.Name);
        foreach (var spelling in LayerAlignmentAndDistributeLibrary.AlignmentNames)
            alignBox.Items.Add(new ComboBoxItem { Content = Loc.T(PowerAlignDirectionKey(spelling)), Tag = spelling });
        alignBox.SelectedIndex = Math.Clamp(lastAlignChoice, 0,
            Math.Max(0, LayerAlignmentAndDistributeLibrary.AlignmentNames.Count - 1));

        var canvasCheck = new CheckBox
        {
            Name = "PowerAlignToCanvas", Content = Loc.T("EPS_AlignRelativeToCanvas"),
            IsChecked = lastAlignToCanvas, MinWidth = 0,
        };
        AutomationProperties.SetAutomationId(canvasCheck, canvasCheck.Name);

        var alignPanel = new StackPanel { Spacing = 6 };
        alignPanel.Children.Add(alignBox);
        alignPanel.Children.Add(canvasCheck);
        alignPanel.Children.Add(PowerNote("EPS_AlignRelativeHint"));

        var axisChoices = new RadioButtons
        {
            Name = "PowerDistributeAxis", Header = Loc.T("EPS_DistributeAxisHeader"),
            ItemsSource = new[] { Loc.T("EPS_DistributeHorizontal"), Loc.T("EPS_DistributeVertical") },
            SelectedIndex = lastDistributeHorizontal ? 0 : 1,
        };
        AutomationProperties.SetAutomationId(axisChoices, axisChoices.Name);

        var distributePanel = new StackPanel { Spacing = 6 };
        distributePanel.Children.Add(axisChoices);
        distributePanel.Children.Add(PowerNote("EPS_DistributeHint"));

        var columnsBox = new NumberBox
        {
            Name = "PowerGridColumns", Header = Loc.T("EPS_GridColumns"),
            Value = Math.Clamp(lastGridColumns, 1, LayerAlignmentAndDistributeLibrary.MaxColumns),
            Minimum = 1, Maximum = LayerAlignmentAndDistributeLibrary.MaxColumns, SmallChange = 1,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
            HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 180,
        };
        AutomationProperties.SetAutomationId(columnsBox, columnsBox.Name);

        var fitCheck = new CheckBox
        {
            Name = "PowerGridScaleToFit", Content = Loc.T("EPS_GridScaleToFit"),
            IsChecked = lastGridScaleToFit, MinWidth = 0,
        };
        AutomationProperties.SetAutomationId(fitCheck, fitCheck.Name);

        var gridPanel = new StackPanel { Spacing = 6 };
        gridPanel.Children.Add(columnsBox);
        gridPanel.Children.Add(fitCheck);
        gridPanel.Children.Add(PowerNote("EPS_GridColumnsHint"));

        var body = new StackPanel { Spacing = 10, MinWidth = 480 };
        body.Children.Add(PowerNote("EPS_AlignIntro"));
        body.Children.Add(layerHeader);
        body.Children.Add(new ScrollViewer
        {
            Content = layerPanel, MaxHeight = PowerAlignListHeight,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        });
        body.Children.Add(PowerNote("EPS_AlignLayersHint"));
        body.Children.Add(modeChoices);
        body.Children.Add(modeHint);
        body.Children.Add(alignPanel);
        body.Children.Add(distributePanel);
        body.Children.Add(gridPanel);
        body.Children.Add(PowerNote("EPS_AlignHintUndo"));

        var dialog = new ContentDialog
        {
            Title = Loc.T("EPS_AlignTitle"),
            Content = new ScrollViewer
            {
                Content = body, MaxHeight = 640,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            },
            PrimaryButtonText = Loc.T("EPS_AlignApply"),
            CloseButtonText = Loc.T("T_Dlg_Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Content.XamlRoot,
        };

        PowerArrangeMode ChosenMode() =>
            (PowerArrangeMode)Math.Clamp(modeChoices.SelectedIndex, 0, (int)PowerArrangeMode.Grid);

        // Only the gesture being asked for keeps its arguments on screen; the other two leave with it, so the
        // panel never offers a margin to a distribution or a column count to an alignment.
        void ShowMode(PowerArrangeMode gesture)
        {
            modeHint.Text = Loc.T(PowerArrangeHintKey(gesture));
            alignPanel.Visibility = gesture == PowerArrangeMode.Align ? Visibility.Visible : Visibility.Collapsed;
            distributePanel.Visibility = gesture == PowerArrangeMode.Distribute
                ? Visibility.Visible : Visibility.Collapsed;
            gridPanel.Visibility = gesture == PowerArrangeMode.Grid ? Visibility.Visible : Visibility.Collapsed;
        }

        modeChoices.SelectionChanged += (_, _) =>
        {
            if (modeChoices.SelectedIndex >= 0) ShowMode(ChosenMode());
        };
        ShowMode(showing);

        if (await ShowProjectDialogAsync(dialog) != ContentDialogResult.Primary) return;
        if (windowClosed || !ReferenceEquals(document, owner)) return;

        var chosen = layerChecks.Where(check => check.IsChecked == true)
            .Select(check => (Guid)check.Tag!).ToArray();
        var mode = ChosenMode();
        if (chosen.Length == 0) { SetStatus(Loc.T("EPS_AlignNeedSelection")); return; }
        // Distribution needs two extremes and something to write between them; saying so here is worth more
        // than the library's own refusal after the dialog has closed.
        if (mode == PowerArrangeMode.Distribute && chosen.Length < 3)
        { SetStatus(Loc.T("EPS_DistributeNeedThree")); return; }

        string alignment = alignBox.SelectedItem is ComboBoxItem { Tag: string name }
            ? name : LayerAlignmentAndDistributeLibrary.AlignmentNames[0];
        bool toCanvas = canvasCheck.IsChecked == true;
        bool horizontal = axisChoices.SelectedIndex <= 0;
        int columns = PowerColumnCount(columnsBox);
        bool scaleToFit = fitCheck.IsChecked == true;

        bool applied;
        try
        {
            applied = mode switch
            {
                PowerArrangeMode.Align => LayerAlignmentAndDistributeLibrary.AlignLayers(owner, chosen, alignment,
                    toCanvas),
                PowerArrangeMode.Distribute => LayerAlignmentAndDistributeLibrary.DistributeLayers(owner, chosen,
                    horizontal),
                _ => LayerAlignmentAndDistributeLibrary.ArrangeLayersInGrid(owner, chosen, columns,
                    LayerAlignmentAndDistributeLibrary.DefaultPaddingPx,
                    LayerAlignmentAndDistributeLibrary.DefaultGutterPx, scaleToFit),
            };
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or ProjectFormatException)
        {
            Report(Loc.T("EPS_AlignFailed"), error);
            return;
        }

        // A false is the library's refusal — a branch that became position-locked, a margin that leaves no
        // inside, or a grid whose cells would be narrower than a pixel — and no history entry was pushed.
        if (!applied) { SetStatus(Loc.T("EPS_AlignRefused")); return; }

        lastArrangeMode = mode;
        lastAlignChoice = Math.Max(0, alignBox.SelectedIndex);
        lastAlignToCanvas = toCanvas;
        lastDistributeHorizontal = horizontal;
        lastGridColumns = columns;
        lastGridScaleToFit = scaleToFit;

        // The gesture is already a committed history step, so a full refresh is what keeps the canvas and the
        // layer panel honest about where the branches landed.
        RefreshAll();
        SetStatus(Loc.F("EPS_AlignApplied", Loc.T(PowerArrangeNameKey(mode)), chosen.Length));
    }

    /// <summary>The layers the align panel offers, in the order the layer panel reads them: every branch the
    /// library may move, which excludes a position-locked layer and anything inside a position-locked folder.</summary>
    private static List<ProjectLayerRecord> PowerArrangeableLayers(EditorDocument owner)
    {
        var layers = owner.Snapshot.Manifest.Layers
            .Where(layer => owner.CanEditLayer(layer.Id, LayerLocks.Position, branch: true))
            .ToList();
        layers.Reverse();
        return layers;
    }

    /// <summary>The resource key naming one gesture in the picker and in the status line.</summary>
    private static string PowerArrangeNameKey(PowerArrangeMode mode) => mode switch
    {
        PowerArrangeMode.Align => "EPS_AlignModeAlign",
        PowerArrangeMode.Distribute => "EPS_AlignModeDistribute",
        _ => "EPS_AlignModeGrid",
    };

    /// <summary>The gesture's one-line description; that is its name key plus "Hint".</summary>
    private static string PowerArrangeHintKey(PowerArrangeMode mode) => PowerArrangeNameKey(mode) + "Hint";

    /// <summary>The caption of one alignment, keyed off the name the library spells rather than its enum.</summary>
    private static string PowerAlignDirectionKey(string alignment) => alignment switch
    {
        "left" => "EPS_AlignDirectionLeft",
        "center-x" => "EPS_AlignDirectionCenterX",
        "right" => "EPS_AlignDirectionRight",
        "top" => "EPS_AlignDirectionTop",
        "center-y" => "EPS_AlignDirectionCenterY",
        "bottom" => "EPS_AlignDirectionBottom",
        _ => "EPS_AlignDirectionCenter",
    };

    // ------------------------------------------------------------------ helpers

    /// <summary>
    /// One layer picker: the layers it accepts, the one it opens on, and the id each entry carries. The name
    /// reaches the entry as its content, so a project with two layers of the same name still tells them apart
    /// by position in the stack rather than by a suffix nobody typed.
    /// </summary>
    private static ComboBox PowerLayerChooser(string name, string headerKey,
        IReadOnlyList<ProjectLayerRecord> layers, Guid selected)
    {
        var box = new ComboBox
        {
            Name = name, Header = Loc.T(headerKey), MinWidth = 320,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetAutomationId(box, name);
        foreach (var layer in layers) box.Items.Add(new ComboBoxItem { Content = layer.Name, Tag = layer.Id });
        int index = 0;
        for (int at = 0; at < layers.Count; at++)
            if (layers[at].Id == selected) { index = at; break; }
        box.SelectedIndex = Math.Clamp(index, 0, Math.Max(0, layers.Count - 1));
        return box;
    }

    /// <summary>The layer a picker is on, or null while it holds none.</summary>
    private static Guid? PowerChosenLayer(ComboBox box) =>
        box.SelectedItem is ComboBoxItem { Tag: Guid id } ? id : null;

    /// <summary>A layer's name at the time the status line is written, blank when it has already left.</summary>
    private static string PowerLayerName(EditorDocument owner, Guid id) =>
        owner.Snapshot.Manifest.Layers.FirstOrDefault(layer => layer.Id == id)?.Name ?? "";

    /// <summary>
    /// The document's own frame rate, or the suite's fallback when the project has no timeline yet or carries
    /// a rate the format's own 1–120 range would refuse.
    /// </summary>
    private static int PowerFrameRate(EditorDocument owner) =>
        owner.Snapshot.Manifest.Timeline is { FramesPerSecond: >= 1 and <= 120 } timeline
            ? timeline.FramesPerSecond
            : PowerFallbackFramesPerSecond;

    /// <summary>A duration field as the whole frame count the library validates.</summary>
    private static int PowerFrameCount(NumberBox box) => double.IsNaN(box.Value)
        ? TransitionPackLibrary.MinDurationFrames
        : (int)Math.Round(Math.Clamp(box.Value,
            TransitionPackLibrary.MinDurationFrames, TransitionPackLibrary.MaxDurationFrames));

    /// <summary>A column field as the whole count the grid validates.</summary>
    private static int PowerColumnCount(NumberBox box) => double.IsNaN(box.Value)
        ? 1
        : (int)Math.Round(Math.Clamp(box.Value, 1, LayerAlignmentAndDistributeLibrary.MaxColumns));

    /// <summary>A slider's 0–100 position as the 0–1 fraction the transfer validates, 0 while it is unset.</summary>
    private static double PowerFraction(Slider slider) =>
        double.IsFinite(slider.Value) ? Math.Clamp(slider.Value / 100, 0, 1) : 0;

    /// <summary>
    /// One explanation line under a control, in the shared dialog look. The name is spelled out rather than
    /// reusing another suite's caption helper, so the partials never have to agree on a signature.
    /// </summary>
    private static TextBlock PowerNote(string key) => new()
    {
        Text = Loc.T(key), FontSize = 11, Opacity = .65, TextWrapping = TextWrapping.Wrap,
    };

    /// <summary>A 0–1 share as the dialogs print it, without a trailing ".0".</summary>
    private static string PowerPercent(double share) =>
        (double.IsFinite(share) ? Math.Clamp(share, 0, 1) : 0).ToString("0.#", CultureInfo.InvariantCulture) + "%";
}
