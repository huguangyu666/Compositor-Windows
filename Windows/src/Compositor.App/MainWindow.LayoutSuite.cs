using Compositor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Compositor.App;

/// <summary>
/// The Wave 2 layout and title entries of the motion-effects library: the three multi-picture layouts
/// of <see cref="SplitScreenLayoutLibrary"/>, the After Effects grade flights of
/// <see cref="MotionPathArcLibrary"/> and the four kinetic titles of
/// <see cref="KineticTitleWave2Library"/>, each behind one card in the same searchable list as every
/// other effect.
/// <para>
/// Each library plans and commits its own <see cref="EditorDocument.PrepareAutomation"/> draft, so a
/// dialog only chooses the arguments and reports what landed: the whole layout, the whole flight or
/// the whole title is exactly one Undo step, and a refusal leaves the document, the timeline and the
/// history untouched. Nothing here rewrites a placement, a key or a clip itself, which is what keeps
/// the dialog and the MCP tool agreeing on what the same request produces.
/// </para>
/// <para>
/// The three handlers follow the app's dialog contract: they stop playback, refuse early with their
/// own status line when the project, the selection or the layer stack cannot carry the operation,
/// build plain controls with automation ids, and report a typed failure through
/// <see cref="MainWindow.Report"/> rather than letting an exception reach the dispatcher.
/// </para>
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>
    /// Frame rate assumed for a document that has no timeline yet, which is the same fallback the other
    /// presets use — the libraries grow a timeline at this rate when they have to create one.
    /// </summary>
    private const int LayoutFallbackFramesPerSecond = 30;

    // --- Split screen and picture-in-picture ---

    /// <summary>Seconds of timeline a split-screen layout occupies from the playhead.</summary>
    private const double LayoutSplitSeconds = 4;

    /// <summary>
    /// Distance a picture-in-picture inset keeps from the two canvas edges. It is the library's own
    /// default, so a layout applied here and one applied from a tool call land in the same spot.
    /// </summary>
    private const double LayoutPipMarginPx = 28;

    /// <summary>The palette of the layouts the split dialog lists, in the order it lists them.</summary>
    private enum LayoutSplitMode
    {
        /// <summary>Two panels with a vertical or a horizontal divider between them.</summary>
        TwoWay,

        /// <summary>The 2 x 2 reaction wall: four pictures, one per quadrant.</summary>
        Quadrant,

        /// <summary>One picture inset in a corner, rounded, stroked and shadowed.</summary>
        Inset,
    }

    /// <summary>The layout the last split dialog was confirmed with, so reopening starts there.</summary>
    private static LayoutSplitMode lastSplitMode = LayoutSplitMode.TwoWay;

    /// <summary>The divider the last split dialog was confirmed with: true cuts down the middle.</summary>
    private static bool lastSplitVertical = true;

    /// <summary>Whether the last split dialog asked for the slide-in entrance.</summary>
    private static bool lastSplitSlideIn = true;

    /// <summary>The gutter the last split dialog was confirmed with, in document pixels.</summary>
    private static double lastSplitGutterPx = 8;

    /// <summary>The corner the last inset dialog was confirmed with.</summary>
    private static SplitScreenCorner lastSplitCorner = SplitScreenCorner.BottomRight;

    /// <summary>The inset width the last inset dialog was confirmed with, as a canvas fraction.</summary>
    private static double lastSplitInsetFraction = .28;

    // --- Motion path ---

    /// <summary>How far the arc's control point is lifted above the chord, as a fraction of the canvas height.</summary>
    private const double LayoutArcLiftFraction = .28;

    /// <summary>The orbit's radii, as fractions of the canvas width and height.</summary>
    private const double LayoutOrbitRadiusFraction = .32;

    /// <summary>The figure-eight's full extents, as fractions of the canvas width and height.</summary>
    private const double LayoutEightWidthFraction = .60;

    /// <summary>The figure-eight's full vertical extent, as a fraction of the canvas height.</summary>
    private const double LayoutEightHeightFraction = .50;

    /// <summary>The three curves the path dialog lists, in the order it lists them.</summary>
    private enum LayoutPathMode
    {
        /// <summary>One quadratic Bézier arc from an anchor through a control point to an anchor.</summary>
        QuadraticArc,

        /// <summary>A clockwise elliptical orbit around the canvas center.</summary>
        EllipticalOrbit,

        /// <summary>The closing infinity path whose center is the crossing point.</summary>
        FigureEight,
    }

    /// <summary>The curve the last path dialog was confirmed with.</summary>
    private static LayoutPathMode lastPathMode = LayoutPathMode.QuadraticArc;

    /// <summary>The flight length the last path dialog was confirmed with, in frames.</summary>
    private static int lastPathFrames = MotionPathArcLibrary.DefaultFlightFrames;

    /// <summary>The loop count the last path dialog was confirmed with.</summary>
    private static double lastPathLoops = 1;

    /// <summary>Whether the last path dialog asked for the layer to be oriented along its own path.</summary>
    private static bool lastPathOrient = true;

    // --- Kinetic title Wave 2 ---

    /// <summary>
    /// Frame the typewriter and the glitch headline start from when the dialog opens, in frames: enough
    /// for a line to type out or a headline to jitter through a beat and still hold.
    /// </summary>
    private const int LayoutTitleFrames = 45;

    /// <summary>Frame count the scramble decoder starts from, which it then holds for again.</summary>
    private const int LayoutDecodeFrames = 18;

    /// <summary>Frames between two words of the elastic word pop.</summary>
    private const int LayoutWordFrames = 8;

    /// <summary>Longest window the typewriter and the glitch headline fields offer, in frames.</summary>
    private const int LayoutTitleMaxFrames = 600;

    /// <summary>The four titles the kinetic dialog lists, in the order it lists them.</summary>
    private enum LayoutTitleMode
    {
        /// <summary>Typed characters under a blinking caret.</summary>
        Typewriter,

        /// <summary>Seeded garbage that decodes into the real line.</summary>
        Scramble,

        /// <summary>An RGB split headline that jitters on a stepped cadence.</summary>
        Glitch,

        /// <summary>A sentence whose words pop in elastically, one after another.</summary>
        WordPop,
    }

    /// <summary>The title the last kinetic dialog was confirmed with.</summary>
    private static LayoutTitleMode lastTitleMode = LayoutTitleMode.Typewriter;

    /// <summary>The copy the last kinetic dialog was confirmed with, so reopening starts on it.</summary>
    private static string lastTitleText = "";

    /// <summary>The frame count the last kinetic dialog was confirmed with, read as the effect's own clock.</summary>
    private static int lastTitleFrames = LayoutTitleFrames;

    /// <summary>Whether the last typewriter title was built with a blinking caret.</summary>
    private static bool lastTitleCaret = true;

    /// <summary>The RGB split the last glitch headline was built with, in document pixels.</summary>
    private static double lastTitleJitterPx = 8;

    // ------------------------------------------------------------------ split screen

    /// <summary>
    /// Motion Effects ▸ Split Screen &amp; Picture-in-Picture…: the two-way split, the 2 x 2 reaction wall
    /// and the corner inset of <see cref="SplitScreenLayoutLibrary"/>. The first panel is the layer the
    /// picker names; the other panels follow it up the stack, so laying out four pictures never asks the
    /// reader to fill four pickers. The gutter, the divider, the corner and the inset width are the only
    /// numbers the layouts take.
    /// </summary>
    private async void ShowSplitScreenDialogAsync()
    {
        StopTimelinePlayback();
        if (document is not { } owner) { SetStatus(Loc.T("LS_NeedProject")); return; }
        if (ProjectEditsInFlight || projectDialogDepth > 0 || windowClosed) return;

        var panels = LayoutPanels(owner);
        if (panels.Count == 0) { SetStatus(Loc.T("LS_SplitNeedPanels")); return; }

        var manifest = owner.Snapshot.Manifest;
        int canvasWidth = manifest.Width, canvasHeight = manifest.Height;
        var (startFrame, endFrame) = LayoutSplitWindow(owner);
        int span = endFrame - startFrame;
        int framesPerSecond = manifest.Timeline?.FramesPerSecond ?? LayoutFallbackFramesPerSecond;

        var modeChoices = new RadioButtons
        {
            Name = "LayoutSplitMode", Header = Loc.T("LS_SplitMode"),
            ItemsSource = new[]
            {
                Loc.T("LS_SplitModeTwoWay"), Loc.T("LS_SplitModeQuadrant"), Loc.T("LS_SplitModeInset"),
            },
            SelectedIndex = (int)lastSplitMode,
        };
        AutomationProperties.SetAutomationId(modeChoices, modeChoices.Name);

        var panelBox = new ComboBox
        {
            Name = "LayoutSplitPanel", ItemsSource = panels,
            DisplayMemberPath = nameof(ProjectLayerRecord.Name),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetAutomationId(panelBox, panelBox.Name);
        // The dialog opens on the layer the reader was already working on; when the selection is a
        // folder or an adjustment layer the top picture is the next best first panel.
        Guid openedOn = SelectedLayer?.Id ?? panels[^1].Id;
        panelBox.SelectedItem = panels.Find(layer => layer.Id == openedOn) ?? panels[^1];

        var dividerChoices = new RadioButtons
        {
            Name = "LayoutSplitDivider", Header = Loc.T("LS_SplitDivider"),
            ItemsSource = new[] { Loc.T("LS_SplitDividerVertical"), Loc.T("LS_SplitDividerHorizontal") },
            SelectedIndex = lastSplitVertical ? 0 : 1,
        };
        AutomationProperties.SetAutomationId(dividerChoices, dividerChoices.Name);

        var slideInBox = new CheckBox
        {
            Name = "LayoutSplitSlideIn", Content = Loc.T("LS_SplitSlideIn"), IsChecked = lastSplitSlideIn,
        };
        AutomationProperties.SetAutomationId(slideInBox, slideInBox.Name);

        var gutterBox = new NumberBox
        {
            Name = "LayoutSplitGutter", Header = Loc.T("LS_SplitGutter"), Value = lastSplitGutterPx,
            Minimum = SplitScreenLayoutLibrary.MinGutterPx, SmallChange = 1,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetAutomationId(gutterBox, gutterBox.Name);

        var cornerBox = new ComboBox
        {
            Name = "LayoutSplitCorner", Header = Loc.T("LS_SplitCorner"),
            ItemsSource = SplitScreenLayoutLibrary.CornerNames.Select(LayoutCornerLabel).ToArray(),
            SelectedIndex = Math.Clamp((int)lastSplitCorner, 0, SplitScreenLayoutLibrary.CornerNames.Count - 1),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetAutomationId(cornerBox, cornerBox.Name);

        var insetBox = new NumberBox
        {
            Name = "LayoutSplitInsetWidth", Header = Loc.T("LS_SplitInsetWidth"),
            Value = Math.Round(lastSplitInsetFraction * 100),
            Minimum = Math.Round(SplitScreenLayoutLibrary.MinPipWidthFraction * 100),
            Maximum = Math.Round(SplitScreenLayoutLibrary.MaxPipWidthFraction * 100),
            SmallChange = 1, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetAutomationId(insetBox, insetBox.Name);

        var modeHint = LayoutNote("LS_SplitModeTwoWayHint");
        var shareHint = LayoutNote("LS_SplitShareHint");

        var body = new StackPanel { Spacing = 10, MinWidth = 440 };
        body.Children.Add(LayoutNote("LS_SplitIntro"));
        body.Children.Add(new TextBlock
        {
            // The half-open window is named in words, because a bare "120–240" would read as 121 frames
            // to somebody who did not write the library.
            Text = Loc.F("LS_SplitWindow", startFrame, span, framesPerSecond),
            FontSize = 12, Opacity = .72, TextWrapping = TextWrapping.Wrap,
        });
        body.Children.Add(modeChoices);
        body.Children.Add(modeHint);
        body.Children.Add(panelBox);
        body.Children.Add(dividerChoices);
        body.Children.Add(slideInBox);
        body.Children.Add(gutterBox);
        body.Children.Add(cornerBox);
        body.Children.Add(insetBox);
        body.Children.Add(shareHint);
        body.Children.Add(LayoutNote("LS_SplitHintUndo"));

        var dialog = new ContentDialog
        {
            Title = Loc.T("LS_SplitTitle"),
            Content = new ScrollViewer
            {
                Content = body, MaxHeight = 560,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            },
            PrimaryButtonText = Loc.T("LS_SplitApply"),
            CloseButtonText = Loc.T("T_Dlg_Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Content.XamlRoot,
        };

        // What each mode needs is a caption, a field set and a ceiling for the gutter, so one pass
        // moves the whole dialog between the three layouts instead of three dialogs duplicating it.
        void LoadMode(LayoutSplitMode mode)
        {
            bool twoWay = mode == LayoutSplitMode.TwoWay, inset = mode == LayoutSplitMode.Inset;
            panelBox.Header = Loc.T(inset ? "LS_SplitInsetLayer"
                : twoWay ? "LS_SplitFirstPanel" : "LS_SplitFirstQuadrant");
            modeHint.Text = Loc.T(mode switch
            {
                LayoutSplitMode.TwoWay => "LS_SplitModeTwoWayHint",
                LayoutSplitMode.Quadrant => "LS_SplitModeQuadrantHint",
                _ => "LS_SplitModeInsetHint",
            });
            dividerChoices.Visibility = slideInBox.Visibility = twoWay ? Visibility.Visible : Visibility.Collapsed;
            gutterBox.Visibility = inset ? Visibility.Collapsed : Visibility.Visible;
            cornerBox.Visibility = insetBox.Visibility = inset ? Visibility.Visible : Visibility.Collapsed;
            // An inset arranges one picture, so the rule about the panels that follow it only speaks for
            // the two layouts that arrange several.
            shareHint.Visibility = inset ? Visibility.Collapsed : Visibility.Visible;

            // A gutter wider than the frame the layout cuts leaves a panel narrower than a pixel, so the
            // field's ceiling follows the axis the divider crosses (or the shorter side, for the wall).
            double across = mode == LayoutSplitMode.Quadrant ? Math.Min(canvasWidth, canvasHeight)
                : dividerChoices.SelectedIndex == 1 ? canvasHeight : canvasWidth;
            gutterBox.Maximum = Math.Clamp(across - 2, SplitScreenLayoutLibrary.MinGutterPx,
                SplitScreenLayoutLibrary.MaxGutterPx);
            if (!double.IsNaN(gutterBox.Value))
                gutterBox.Value = Math.Clamp(gutterBox.Value, SplitScreenLayoutLibrary.MinGutterPx, gutterBox.Maximum);
        }

        LayoutSplitMode ChosenMode() =>
            (LayoutSplitMode)Math.Clamp(modeChoices.SelectedIndex, 0, (int)LayoutSplitMode.Inset);

        // Handlers go on after the initial values: RadioButtons reports the index it was given as a
        // change, which would otherwise move the dialog before it is built.
        modeChoices.SelectionChanged += (_, _) => LoadMode(ChosenMode());
        dividerChoices.SelectionChanged += (_, _) => LoadMode(ChosenMode());
        LoadMode(ChosenMode());

        if (await ShowProjectDialogAsync(dialog) != ContentDialogResult.Primary) return;
        if (windowClosed || !ReferenceEquals(document, owner)) return;

        var mode = ChosenMode();
        if (panelBox.SelectedItem is not ProjectLayerRecord first) { SetStatus(Loc.T("LS_SplitRefused")); return; }
        int needed = mode == LayoutSplitMode.Quadrant ? SplitScreenLayoutLibrary.QuadrantLayerCount
            : mode == LayoutSplitMode.TwoWay ? 2 : 1;
        var picked = LayoutStack(panels, first.Id, needed);
        if (picked.Count < needed) { SetStatus(Loc.T("LS_SplitNeedPanels")); return; }

        bool vertical = dividerChoices.SelectedIndex != 1;
        bool slideIn = slideInBox.IsChecked == true;
        double gutter = double.IsNaN(gutterBox.Value) ? SplitScreenLayoutLibrary.MinGutterPx : gutterBox.Value;
        double insetFraction = double.IsNaN(insetBox.Value)
            ? lastSplitInsetFraction
            : Math.Clamp(insetBox.Value / 100, SplitScreenLayoutLibrary.MinPipWidthFraction,
                SplitScreenLayoutLibrary.MaxPipWidthFraction);
        string cornerName = SplitScreenLayoutLibrary.CornerNames[
            Math.Clamp(cornerBox.SelectedIndex, 0, SplitScreenLayoutLibrary.CornerNames.Count - 1)];

        bool applied;
        try
        {
            applied = mode switch
            {
                LayoutSplitMode.TwoWay => SplitScreenLayoutLibrary.ApplyTwoWaySplit(owner, picked[0].Id,
                    picked[1].Id, startFrame, endFrame, vertical, gutter, slideIn),
                LayoutSplitMode.Quadrant => SplitScreenLayoutLibrary.ApplyFourQuadrantGrid(owner,
                    [picked[0].Id, picked[1].Id, picked[2].Id, picked[3].Id], startFrame, endFrame, gutter),
                _ => SplitScreenLayoutLibrary.ApplyPictureInPicture(owner, picked[0].Id, startFrame, endFrame,
                    cornerName, insetFraction, LayoutPipMarginPx),
            };
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or ProjectFormatException)
        {
            Report(Loc.T("LS_SplitFailed"), error);
            return;
        }

        // A false return is the library's refusal: a locked position, a folder, a layer without pixels, a
        // gutter that leaves no panel, a keyframe ceiling or a manifest that would not validate. The
        // status line says so and nothing was written.
        if (!applied) { SetStatus(Loc.T("LS_SplitRefused")); return; }

        lastSplitMode = mode;
        lastSplitVertical = vertical;
        lastSplitSlideIn = slideIn;
        lastSplitGutterPx = gutter;
        lastSplitCorner = LayoutCornerOf(cornerName);
        lastSplitInsetFraction = insetFraction;

        SelectEditorLayer(owner, picked[0].Id);
        ShowTimeline(true); timelinePreview.IsChecked = true; SeekTimeline(startFrame); RefreshAll();
        SetStatus(mode switch
        {
            LayoutSplitMode.TwoWay => Loc.F("LS_SplitAppliedTwoWay", picked[0].Name, picked[1].Name,
                Loc.T(vertical ? "LS_DirectionVertical" : "LS_DirectionHorizontal"), startFrame, span),
            LayoutSplitMode.Quadrant => Loc.F("LS_SplitAppliedQuadrant", picked.Count, startFrame, span),
            _ => Loc.F("LS_SplitAppliedInset", picked[0].Name, LayoutCornerLabel(cornerName), startFrame, span),
        });
    }

    /// <summary>
    /// The frame window a split-screen card clips itself into: a beat of <see cref="LayoutSplitSeconds"/>
    /// from the playhead, clamped so the half-open span stays a legal clip the library accepts even when
    /// the playhead sits on the last representable frame.
    /// </summary>
    private (int Start, int End) LayoutSplitWindow(EditorDocument owner)
    {
        int framesPerSecond = owner.Snapshot.Manifest.Timeline?.FramesPerSecond ?? LayoutFallbackFramesPerSecond;
        int span = Math.Clamp((int)Math.Round(framesPerSecond * LayoutSplitSeconds),
            SplitScreenLayoutLibrary.MinSpanFrames, ProjectTimeline.MaxFrames - 1);
        int start = Math.Clamp(timelineFrame, 0, ProjectTimeline.MaxFrames - span);
        return (start, start + span);
    }

    /// <summary>
    /// The layers a split-screen layout can place, in stack order (bottom first): ordinary pixel layers
    /// with a valid placement, no layer lock at all and no native media clip. The library re-checks every
    /// one of those; this only keeps a dialog from offering a panel it would refuse anyway.
    /// </summary>
    private static List<ProjectLayerRecord> LayoutPanels(EditorDocument owner)
    {
        var timeline = owner.Snapshot.Manifest.Timeline;
        var panels = new List<ProjectLayerRecord>();
        foreach (var layer in owner.Snapshot.Manifest.Layers)
        {
            if (layer.IsGroupOrFalse || layer.Adjustment is not null || layer.ImageFile is null
                || !layer.Transform.IsValid) continue;
            if (!owner.CanEditLayer(layer.Id, LayerLocks.None)) continue;
            if (timeline?.Tracks.FirstOrDefault(track => track.LayerId == layer.Id)?.Media is not null) continue;
            panels.Add(layer);
        }
        return panels;
    }

    /// <summary>
    /// The panels a layout arranges: the layer the picker names first, then the next drawable layers up
    /// the stack, wrapping back to the bottom. The count is the layout's own — two for the split, four for
    /// the wall, one for the inset — so a short stack is reported rather than silently arranged short.
    /// </summary>
    private static List<ProjectLayerRecord> LayoutStack(List<ProjectLayerRecord> panels, Guid first, int needed)
    {
        var picked = new List<ProjectLayerRecord>(needed);
        int start = panels.FindIndex(layer => layer.Id == first);
        if (start < 0) return picked;
        for (int step = 0; step < needed && step < panels.Count; step++)
            picked.Add(panels[(start + step) % panels.Count]);
        return picked;
    }

    /// <summary>One corner as the picker prints it, keyed by the library's tool spelling.</summary>
    private static string LayoutCornerLabel(string corner) => Loc.T(LayoutCornerKey(corner));

    /// <summary>The resource key naming a corner, read from the library's tool spelling.</summary>
    private static string LayoutCornerKey(string corner) => corner switch
    {
        "top-left" => "LS_CornerTopLeft",
        "top-right" => "LS_CornerTopRight",
        "bottom-left" => "LS_CornerBottomLeft",
        _ => "LS_CornerBottomRight",
    };

    /// <summary>The corner a tool spelling names, which is the argument the inset layout takes.</summary>
    private static SplitScreenCorner LayoutCornerOf(string corner) => corner switch
    {
        "top-left" => SplitScreenCorner.TopLeft,
        "top-right" => SplitScreenCorner.TopRight,
        "bottom-left" => SplitScreenCorner.BottomLeft,
        _ => SplitScreenCorner.BottomRight,
    };

    // ------------------------------------------------------------------ motion path

    /// <summary>
    /// Motion Effects ▸ Motion Path (Arc / Orbit / Figure Eight)…: bakes one flight of
    /// <see cref="MotionPathArcLibrary"/> onto the selected layer. The arc flies from the layer's own
    /// center to the point mirrored across the canvas and bows upward, the orbit sweeps an ellipse around
    /// the canvas center and the figure-eight crosses it, so all three are authored from the layer's
    /// position rather than from numbers the reader would have to look up.
    /// </summary>
    private async void ShowMotionPathDialogAsync()
    {
        StopTimelinePlayback();
        if (document is not { } owner) { SetStatus(Loc.T("LS_NeedProject")); return; }
        if (ProjectEditsInFlight || projectDialogDepth > 0 || windowClosed) return;
        if (SelectedLayer is not { } target || !CanFlyLayoutLayer(owner, target))
        {
            SetStatus(Loc.T("LS_NeedLayer"));
            return;
        }

        Guid targetId = target.Id;
        string targetName = target.Name;
        var center = target.Transform.Center;
        double canvasWidth = owner.Snapshot.Manifest.Width, canvasHeight = owner.Snapshot.Manifest.Height;

        var curveChoices = new RadioButtons
        {
            Name = "LayoutPathCurve", Header = Loc.T("LS_PathCurve"),
            ItemsSource = new[] { Loc.T("LS_PathArc"), Loc.T("LS_PathOrbit"), Loc.T("LS_PathEight") },
            SelectedIndex = (int)lastPathMode,
        };
        AutomationProperties.SetAutomationId(curveChoices, curveChoices.Name);

        var framesBox = new NumberBox
        {
            Name = "LayoutPathFrames", Header = Loc.T("LS_PathFrames"), Value = lastPathFrames,
            Minimum = MotionPathArcLibrary.MinFlightFrames, Maximum = MotionPathArcLibrary.MaxFlightFrames,
            SmallChange = 1, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetAutomationId(framesBox, framesBox.Name);

        var loopsBox = new NumberBox
        {
            Name = "LayoutPathLoops", Header = Loc.T("LS_PathLoops"), Value = lastPathLoops,
            Minimum = MotionPathArcLibrary.MinLoops, Maximum = MotionPathArcLibrary.MaxLoops,
            SmallChange = .25, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetAutomationId(loopsBox, loopsBox.Name);

        var orientBox = new CheckBox
        {
            Name = "LayoutPathOrient", Content = Loc.T("LS_PathOrient"), IsChecked = lastPathOrient,
        };
        AutomationProperties.SetAutomationId(orientBox, orientBox.Name);

        var curveHint = LayoutNote("LS_PathArcHint");
        var windowText = new TextBlock { FontSize = 11, Opacity = .72, TextWrapping = TextWrapping.Wrap };

        var body = new StackPanel { Spacing = 10, MinWidth = 440 };
        body.Children.Add(new TextBlock
        {
            Text = Loc.F("LS_PathIntro", targetName), FontSize = 12, Opacity = .72,
            TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis,
        });
        body.Children.Add(curveChoices);
        body.Children.Add(curveHint);
        body.Children.Add(framesBox);
        body.Children.Add(loopsBox);
        body.Children.Add(orientBox);
        body.Children.Add(windowText);
        body.Children.Add(LayoutNote("LS_PathHintUndo"));

        var dialog = new ContentDialog
        {
            Title = Loc.T("LS_PathTitle"),
            Content = new ScrollViewer
            {
                Content = body, MaxHeight = 520,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            },
            PrimaryButtonText = Loc.T("LS_PathApply"),
            CloseButtonText = Loc.T("T_Dlg_Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Content.XamlRoot,
        };

        LayoutPathMode ChosenCurve() =>
            (LayoutPathMode)Math.Clamp(curveChoices.SelectedIndex, 0, (int)LayoutPathMode.FigureEight);

        int FlightFrames() => double.IsNaN(framesBox.Value)
            ? MotionPathArcLibrary.DefaultFlightFrames
            : Math.Clamp((int)Math.Round(framesBox.Value),
                MotionPathArcLibrary.MinFlightFrames, MotionPathArcLibrary.MaxFlightFrames);

        double Loops() => double.IsNaN(loopsBox.Value)
            ? 1
            : Math.Clamp(loopsBox.Value, MotionPathArcLibrary.MinLoops, MotionPathArcLibrary.MaxLoops);

        // The flight starts at the playhead and is clamped so the inclusive last frame stays inside the
        // frame budget, which is the window the library validates before it opens its draft.
        int FlightStart() => Math.Clamp(timelineFrame, 0, ProjectTimeline.MaxFrames - FlightFrames() - 1);

        void RefreshWindow()
        {
            int start = FlightStart(), frames = FlightFrames();
            windowText.Text = Loc.F("LS_PathWindow", start, start + frames - 1);
        }

        void LoadCurve(LayoutPathMode curve)
        {
            bool arc = curve == LayoutPathMode.QuadraticArc, orbit = curve == LayoutPathMode.EllipticalOrbit;
            curveHint.Text = Loc.T(curve switch
            {
                LayoutPathMode.QuadraticArc => "LS_PathArcHint",
                LayoutPathMode.EllipticalOrbit => "LS_PathOrbitHint",
                _ => "LS_PathEightHint",
            });
            // The arc runs from one anchor to the other, so it has one pass; an orbit and a figure-eight
            // repeat, and both are the same loop count.
            loopsBox.Visibility = arc ? Visibility.Collapsed : Visibility.Visible;
            // The figure-eight crosses itself, where one tangent would flip the layer over, so the
            // library bakes its position alone and the switch leaves with the option it cannot honor.
            orientBox.Visibility = arc || orbit ? Visibility.Visible : Visibility.Collapsed;
            RefreshWindow();
        }

        curveChoices.SelectionChanged += (_, _) => LoadCurve(ChosenCurve());
        framesBox.ValueChanged += (_, _) => RefreshWindow();
        LoadCurve(ChosenCurve());

        if (await ShowProjectDialogAsync(dialog) != ContentDialogResult.Primary) return;
        if (windowClosed || !ReferenceEquals(document, owner)) return;

        var curveMode = ChosenCurve();
        int frames = FlightFrames(), start = FlightStart(), last = start + frames - 1;
        bool orient = orientBox.IsChecked == true && curveMode != LayoutPathMode.FigureEight;
        double loops = Loops();
        // The arc runs from the layer's own center to the point mirrored through the canvas center, and
        // lifts its control point above that chord, so the bow is visible whatever the canvas proportion.
        double arcEndX = canvasWidth - center.X, arcEndY = canvasHeight - center.Y;
        double arcControlX = (center.X + arcEndX) / 2;
        double arcControlY = (center.Y + arcEndY) / 2 - canvasHeight * LayoutArcLiftFraction;

        bool applied;
        try
        {
            applied = curveMode switch
            {
                LayoutPathMode.QuadraticArc => MotionPathArcLibrary.ApplyQuadraticArc(owner, targetId,
                    center.X, center.Y, arcControlX, arcControlY, arcEndX, arcEndY, start, last, orient),
                LayoutPathMode.EllipticalOrbit => MotionPathArcLibrary.ApplyEllipticalOrbit(owner, targetId,
                    canvasWidth / 2, canvasHeight / 2, canvasWidth * LayoutOrbitRadiusFraction,
                    canvasHeight * LayoutOrbitRadiusFraction, start, last, loops, orient),
                _ => MotionPathArcLibrary.ApplyFigureEightPath(owner, targetId, canvasWidth / 2, canvasHeight / 2,
                    canvasWidth * LayoutEightWidthFraction, canvasHeight * LayoutEightHeightFraction, start, last, loops),
            };
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or ProjectFormatException)
        {
            Report(Loc.T("LS_PathFailed"), error);
            return;
        }

        // A false return is the library's refusal: a position-locked layer, a media, mesh or pinned clip
        // that owns the placement itself, a window or a coordinate it will not bake, or a keyframe
        // ceiling. Nothing was written, so the document is exactly as the reader left it.
        if (!applied) { SetStatus(Loc.T("LS_PathRefused")); return; }

        lastPathMode = curveMode;
        lastPathFrames = frames;
        lastPathLoops = loops;
        lastPathOrient = orientBox.IsChecked == true;

        ShowTimeline(true); timelinePreview.IsChecked = true; SeekTimeline(start); RefreshAll();
        SetStatus(Loc.F("LS_PathApplied", Loc.T(curveMode switch
        {
            LayoutPathMode.QuadraticArc => "LS_PathArc",
            LayoutPathMode.EllipticalOrbit => "LS_PathOrbit",
            _ => "LS_PathEight",
        }), targetName, start, last));
    }

    /// <summary>
    /// True when <see cref="MotionPathArcLibrary"/> can fly this layer at all: a drawable layer with a
    /// valid placement and an unlocked position, whose placement is not owned by a media clip, a mesh or
    /// a pin attachment. The library re-checks all of it; this only refuses before the dialog opens.
    /// </summary>
    private static bool CanFlyLayoutLayer(EditorDocument owner, ProjectLayerRecord layer)
    {
        if (layer.IsGroupOrFalse || layer.Adjustment is not null || !layer.Transform.IsValid) return false;
        if (!owner.CanEditLayer(layer.Id, LayerLocks.None)) return false;
        var track = owner.Snapshot.Manifest.Timeline?.Tracks.FirstOrDefault(item => item.LayerId == layer.Id);
        return track is null || track.Media is null && track.Mesh is null && track.PinAttachment is null;
    }

    // ------------------------------------------------------------------ kinetic title Wave 2

    /// <summary>
    /// Motion Effects ▸ Kinetic Title Wave 2…: authors one of the four titles of
    /// <see cref="KineticTitleWave2Library"/> from the copy the reader types. Every reveal is an ordinary
    /// editable text layer closed to exactly the frames it shows on, so the title can be retyped,
    /// restyled or moved afterwards and still leaves the frames around it untouched.
    /// </summary>
    private async void ShowKineticTitleV2DialogAsync()
    {
        StopTimelinePlayback();
        if (document is not { } owner) { SetStatus(Loc.T("LS_NeedProject")); return; }
        if (ProjectEditsInFlight || projectDialogDepth > 0 || windowClosed) return;

        var textBox = new TextBox
        {
            Name = "LayoutTitleText", Header = Loc.T("LS_KineticText"),
            Text = lastTitleText.Length > 0 ? lastTitleText : Loc.T("LS_KineticDefault"),
            MaxLength = KineticTitleWave2Library.MaxTextLength,
            TextWrapping = TextWrapping.Wrap, AcceptsReturn = false,
        };
        AutomationProperties.SetAutomationId(textBox, textBox.Name);
        AutomationProperties.SetName(textBox, Loc.T("LS_KineticText"));

        var effectChoices = new RadioButtons
        {
            Name = "LayoutTitleEffect", Header = Loc.T("LS_KineticEffect"),
            ItemsSource = new[]
            {
                Loc.T("LS_KineticTypewriter"), Loc.T("LS_KineticScramble"),
                Loc.T("LS_KineticGlitch"), Loc.T("LS_KineticWordPop"),
            },
            SelectedIndex = (int)lastTitleMode,
        };
        AutomationProperties.SetAutomationId(effectChoices, effectChoices.Name);

        var framesBox = new NumberBox
        {
            Name = "LayoutTitleFrames", Value = lastTitleFrames, SmallChange = 1,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetAutomationId(framesBox, framesBox.Name);

        var caretBox = new CheckBox
        {
            Name = "LayoutTitleCaret", Content = Loc.T("LS_KineticCaret"), IsChecked = lastTitleCaret,
        };
        AutomationProperties.SetAutomationId(caretBox, caretBox.Name);

        var jitterBox = new NumberBox
        {
            Name = "LayoutTitleJitter", Header = Loc.T("LS_KineticJitter"), Value = lastTitleJitterPx,
            Minimum = .5, Maximum = KineticTitleWave2Library.MaxJitterPixels, SmallChange = .5,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetAutomationId(jitterBox, jitterBox.Name);

        var effectHint = LayoutNote("LS_KineticTypewriterHint");
        var windowText = new TextBlock { FontSize = 11, Opacity = .72, TextWrapping = TextWrapping.Wrap };

        var body = new StackPanel { Spacing = 10, MinWidth = 440 };
        body.Children.Add(LayoutNote("LS_KineticIntro"));
        body.Children.Add(textBox);
        body.Children.Add(effectChoices);
        body.Children.Add(effectHint);
        body.Children.Add(framesBox);
        body.Children.Add(caretBox);
        body.Children.Add(jitterBox);
        body.Children.Add(windowText);
        body.Children.Add(LayoutNote("LS_KineticHintUndo"));

        var dialog = new ContentDialog
        {
            Title = Loc.T("LS_KineticTitle"),
            Content = new ScrollViewer
            {
                Content = body, MaxHeight = 560,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            },
            PrimaryButtonText = Loc.T("LS_KineticApply"),
            CloseButtonText = Loc.T("T_Dlg_Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Content.XamlRoot,
        };

        LayoutTitleMode ChosenTitle() =>
            (LayoutTitleMode)Math.Clamp(effectChoices.SelectedIndex, 0, (int)LayoutTitleMode.WordPop);

        // One field is the effect's own clock: a window length for the typewriter and the headline, the
        // decode stretch for the scramble, and the gap between two words for the elastic build.
        int Ticks()
        {
            int floor = ChosenTitle() == LayoutTitleMode.WordPop ? 1 : KineticTitleWave2Library.MinimumClipFrames;
            double ceiling = double.IsNaN(framesBox.Maximum)
                ? LayoutTitleMaxFrames
                : Math.Clamp(framesBox.Maximum, floor, LayoutTitleMaxFrames);
            if (double.IsNaN(framesBox.Value)) return Math.Max(floor, LayoutTitleFrames);
            return Math.Clamp((int)Math.Round(framesBox.Value), floor, (int)Math.Round(ceiling));
        }

        // The window starts at the playhead and is clamped so a scramble's decode plus its hold still
        // fits the frame budget; the library refuses cleanly if a very long word build runs past it.
        int WindowStart() => Math.Clamp(timelineFrame, 0, Math.Max(0, ProjectTimeline.MaxFrames - 2 * Ticks() - 2));

        double JitterPx() => double.IsNaN(jitterBox.Value)
            ? lastTitleJitterPx
            : Math.Clamp(jitterBox.Value, .5, KineticTitleWave2Library.MaxJitterPixels);

        void RefreshWindow()
        {
            int start = WindowStart(), ticks = Ticks();
            windowText.Text = ChosenTitle() switch
            {
                LayoutTitleMode.Scramble => Loc.F("LS_KineticDecodeWindow", start, ticks),
                LayoutTitleMode.WordPop => Loc.F("LS_KineticWordWindow", start, ticks),
                _ => Loc.F("LS_KineticWindow", start, ticks),
            };
        }

        void LoadTitle(LayoutTitleMode mode)
        {
            bool typewriter = mode == LayoutTitleMode.Typewriter, glitch = mode == LayoutTitleMode.Glitch;
            effectHint.Text = Loc.T(mode switch
            {
                LayoutTitleMode.Typewriter => "LS_KineticTypewriterHint",
                LayoutTitleMode.Scramble => "LS_KineticScrambleHint",
                LayoutTitleMode.Glitch => "LS_KineticGlitchHint",
                _ => "LS_KineticWordPopHint",
            });
            framesBox.Header = Loc.T(mode switch
            {
                LayoutTitleMode.Scramble => "LS_KineticDecodeHeader",
                LayoutTitleMode.WordPop => "LS_KineticWordHeader",
                _ => "LS_KineticLengthHeader",
            });
            // The typewriter owns the caret and the headline owns the RGB split; the other two have
            // neither, so each control leaves with the effect that reads it.
            caretBox.Visibility = typewriter ? Visibility.Visible : Visibility.Collapsed;
            jitterBox.Visibility = glitch ? Visibility.Visible : Visibility.Collapsed;
            framesBox.Minimum = mode == LayoutTitleMode.WordPop ? 1 : KineticTitleWave2Library.MinimumClipFrames;
            framesBox.Maximum = mode == LayoutTitleMode.WordPop ? 240 : LayoutTitleMaxFrames;
            if (!double.IsNaN(framesBox.Value))
                framesBox.Value = Math.Clamp(framesBox.Value, framesBox.Minimum, framesBox.Maximum);
            RefreshWindow();
        }

        effectChoices.SelectionChanged += (_, _) => LoadTitle(ChosenTitle());
        framesBox.ValueChanged += (_, _) => RefreshWindow();
        LoadTitle(ChosenTitle());

        if (await ShowProjectDialogAsync(dialog) != ContentDialogResult.Primary) return;
        if (windowClosed || !ReferenceEquals(document, owner)) return;

        // The library folds runs of whitespace and refuses blank copy, so the dialog says what is wrong
        // before a title is built from nothing.
        string copy = (textBox.Text ?? "").Trim();
        if (copy.Length == 0 || copy.Length > KineticTitleWave2Library.MaxTextLength)
        {
            SetStatus(Loc.T("LS_KineticNeedText"));
            return;
        }

        var mode = ChosenTitle();
        int ticks = Ticks(), start = WindowStart();
        KineticTitleWave2Result? built;
        try
        {
            built = mode switch
            {
                LayoutTitleMode.Typewriter => KineticTitleWave2Library.ApplyTypewriterTitle(owner, copy, start,
                    start + ticks, showCursor: caretBox.IsChecked == true),
                LayoutTitleMode.Scramble => KineticTitleWave2Library.ApplyScrambleDecodeTitle(owner, copy, start,
                    decodeFrames: ticks, holdFrames: ticks),
                LayoutTitleMode.Glitch => KineticTitleWave2Library.ApplyGlitchJitterHeadline(owner, copy, start,
                    start + ticks, jitterPx: JitterPx()),
                _ => KineticTitleWave2Library.ApplyWordByWordPop(owner, copy, start, framesPerWord: ticks),
            };
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or ProjectFormatException)
        {
            Report(Loc.T("LS_KineticFailed"), error);
            return;
        }

        // A null result is the library's refusal: blank or oversized copy, a window past the budget, a
        // layer stack already at its ceiling, or a pixel budget the reveals would not fit. Nothing was
        // written, and there is no history entry to undo.
        if (built is null) { SetStatus(Loc.T("LS_KineticRefused")); return; }

        lastTitleMode = mode;
        lastTitleText = copy;
        lastTitleFrames = ticks;
        lastTitleCaret = caretBox.IsChecked == true;
        lastTitleJitterPx = JitterPx();

        // The library leaves the finished line selected rather than the caret drawn above it.
        if (owner.Snapshot.Manifest.ActiveLayerId is { } active && built.LayerIds.Contains(active))
            SelectEditorLayer(owner, active);
        ShowTimeline(true); timelinePreview.IsChecked = true; SeekTimeline(built.StartFrame); RefreshAll();
        SetStatus(Loc.F("LS_KineticApplied", Loc.T(mode switch
        {
            LayoutTitleMode.Typewriter => "LS_KineticTypewriter",
            LayoutTitleMode.Scramble => "LS_KineticScramble",
            LayoutTitleMode.Glitch => "LS_KineticGlitch",
            _ => "LS_KineticWordPop",
        }), built.LayerCount, built.StartFrame, built.EndFrame - 1));
    }

    // ------------------------------------------------------------------ dialogs

    /// <summary>
    /// One explanation line under a control, in the shared dialog look. The name is spelled out rather
    /// than reusing the app's other caption helpers, so the partials never have to agree on a signature.
    /// </summary>
    private static TextBlock LayoutNote(string key) => new()
    {
        Text = Loc.T(key), FontSize = 11, Opacity = .65, TextWrapping = TextWrapping.Wrap,
    };
}
