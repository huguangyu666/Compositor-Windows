namespace Compositor.Core;

/// <summary>
/// Which corner a picture-in-picture inset sits in. <see cref="SplitScreenLayoutLibrary.TryParseCorner"/>
/// reads the tool spellings, so <c>bottom-right</c>, <c>BottomRight</c> and <c>br</c> all name the same corner.
/// </summary>
public enum SplitScreenCorner
{
    /// <summary>Upper left of the frame.</summary>
    TopLeft,

    /// <summary>Upper right of the frame.</summary>
    TopRight,

    /// <summary>Lower left of the frame.</summary>
    BottomLeft,

    /// <summary>Lower right of the frame: the inset most edits want.</summary>
    BottomRight,
}

/// <summary>
/// The four high-frequency multi-picture layouts a short-form edit reaches for, written as ordinary
/// placements and transform tracks so every result stays editable by hand afterwards:
/// <list type="number">
///   <item><description><see cref="ApplyTwoWaySplit"/> cuts the frame into a left/right or a top/bottom
///   two-up and slides each panel in from its own outer edge.</description></item>
///   <item><description><see cref="ApplyFourQuadrantGrid"/> lays four pictures out as the 2 x 2
///   reaction wall.</description></item>
///   <item><description><see cref="ApplyPictureInPicture"/> insets one picture in a corner, rounded,
///   stroked and shadowed.</description></item>
///   <item><description><see cref="ApplySplitDividerBars"/> lays the bold accent bar down the gutter
///   between two panels, the versus mark a split reads as a showdown.</description></item>
/// </list>
/// <para>
/// Every layout is one detached automation draft, so it publishes exactly one history step — one
/// <c>Undo</c> puts the placements, the clips and the keys back — and the result is validated by
/// <see cref="ProjectValidator.Validate"/> before it lands. Arguments are refused, never repaired:
/// a bad frame window, an unusable gutter, a duplicate or missing id, a folder, an adjustment layer,
/// a layer without pixels, a locked position and a layer carrying a native media clip all leave the
/// document, the timeline and the history untouched.
/// </para>
/// <para>
/// A panel becomes its layer's frame: the placement's origin and size are the panel's, the rotation
/// is squared up to the canvas and the artwork's own flips and sampling are kept. The picture is
/// therefore fitted to its panel exactly — a free transform, the same one dragging the corner handles
/// would make — so layers authored at the panel's proportions need no adjustment and a layer whose
/// picture must not stretch is pre-cropped by the caller.
/// </para>
/// </summary>
public static class SplitScreenLayoutLibrary
{
    /// <summary>Shortest layout window; one frame would be a still, not a layout.</summary>
    public const int MinSpanFrames = 2;

    /// <summary>Narrowest gutter between two panels, in document pixels: zero packs them edge to edge.</summary>
    public const double MinGutterPx = 0;

    /// <summary>Widest gutter one call may cut, in document pixels.</summary>
    public const double MaxGutterPx = 512;

    /// <summary>Shortest slide-in. One frame is a cut, not a slide.</summary>
    public const int MinSlideFrames = 2;

    /// <summary>Longest slide-in one call may write; a slower entrance is a move, not a split.</summary>
    public const int MaxSlideFrames = 240;

    /// <summary>Narrowest picture-in-picture inset, as a fraction of the canvas width.</summary>
    public const double MinPipWidthFraction = .05;

    /// <summary>Widest picture-in-picture inset, as a fraction of the canvas width.</summary>
    public const double MaxPipWidthFraction = .95;

    /// <summary>Smallest inset margin from the canvas edge, in document pixels.</summary>
    public const double MinPipMarginPx = 0;

    /// <summary>Widest inset margin from the canvas edge, in document pixels.</summary>
    public const double MaxPipMarginPx = 512;

    /// <summary>Thinnest divider bar, in document pixels.</summary>
    public const double MinBarThicknessPx = 1;

    /// <summary>Thickest divider bar, in document pixels.</summary>
    public const double MaxBarThicknessPx = 400;

    /// <summary>Exact number of layers the quadrant wall arranges.</summary>
    public const int QuadrantLayerCount = 4;

    /// <summary>Corner radius of an inset, as a fraction of the shorter side of its picture.</summary>
    public const double RoundedCornerFraction = .10;

    /// <summary>Name the divider bar layer is created with (a taken name gains a number).</summary>
    public const string DividerLayerName = "Split Divider";

    /// <summary>Stroke width of an inset, as a fraction of its shorter side.</summary>
    private const double StrokeFraction = .02;

    /// <summary>Shadow reach of an inset, as a fraction of its shorter side.</summary>
    private const double ShadowDistanceFraction = .06;

    /// <summary>Shadow softness of an inset, as a fraction of its shorter side.</summary>
    private const double ShadowBlurFraction = .09;

    /// <summary>How dark the inset's shadow is laid down.</summary>
    private const double ShadowOpacity = .45;

    /// <summary>Frame rate a timeline created by this library starts at, matching a new project.</summary>
    private const int DefaultFramesPerSecond = 24;

    /// <summary>Duration a timeline created by this library starts at, matching a new project.</summary>
    private const int DefaultDurationFrames = 120;

    /// <summary>The properties a layout owns inside its window: the pose, and nothing else.</summary>
    private static readonly AnimationProperty[] WindowProperties =
    [
        AnimationProperty.PositionX, AnimationProperty.PositionY,
        AnimationProperty.ScaleX, AnimationProperty.ScaleY, AnimationProperty.Rotation,
    ];

    /// <summary>The four corners, in the order the enum declares them.</summary>
    private static readonly SplitScreenCorner[] Corners = Enum.GetValues<SplitScreenCorner>();

    /// <summary>The bar color a divider uses when the caller supplies none: a clean, graphic white.</summary>
    public static readonly ColorRgba DefaultBarColor = new(1, 1, 1);

    /// <summary>
    /// Cuts the frame in two and slides the pictures in from opposite edges. With
    /// <paramref name="vertical"/> the divider is vertical and the panels sit left and right — the
    /// first id takes the left panel, the second the right; with it false the divider is horizontal,
    /// the first id takes the top panel and the second the bottom. Each panel is separated from the
    /// other by <paramref name="gutterPx"/>, both are visible from <paramref name="startFrame"/> and
    /// hold through <paramref name="endFrame"/> (exclusive), and with
    /// <paramref name="animateSlideIn"/> the two pictures start fully outside the frame — the left one
    /// past the left edge, the right one past the right — and settle onto their panels through a smooth
    /// ease on the halfway frame, so the split assembles itself instead of appearing already built.
    /// </summary>
    /// <param name="doc">Document to edit; the whole layout lands on one undo step.</param>
    /// <param name="leftOrTopLayerId">Plain pixel layer that takes the left (or top) panel.</param>
    /// <param name="rightOrBottomLayerId">Plain pixel layer that takes the right (or bottom) panel; a
    /// second, distinct id.</param>
    /// <param name="startFrame">First frame both panels are on screen; 0 or later.</param>
    /// <param name="endFrame">Exclusive end frame, at least <see cref="MinSpanFrames"/> after
    /// <paramref name="startFrame"/> and inside <see cref="ProjectTimeline.MaxFrames"/>.</param>
    /// <param name="vertical">True for a vertical divider (left/right panels), false for a horizontal
    /// one (top/bottom panels).</param>
    /// <param name="gutterPx">Gap between the panels, <see cref="MinGutterPx"/>–<see cref="MaxGutterPx"/>
    /// and narrow enough to leave each panel at least one pixel wide.</param>
    /// <param name="animateSlideIn">True to write the slide-in keys, false to place both panels and
    /// write nothing but their clips.</param>
    /// <returns><see langword="true"/> when the document is in the requested state and the single undo
    /// step was committed; <see langword="false"/> when an argument or a layer is refused, in which case
    /// nothing changed.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is null.</exception>
    public static bool ApplyTwoWaySplit(
        EditorDocument doc,
        Guid leftOrTopLayerId,
        Guid rightOrBottomLayerId,
        int startFrame,
        int endFrame,
        bool vertical = true,
        double gutterPx = 8,
        bool animateSlideIn = true)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (leftOrTopLayerId == Guid.Empty || rightOrBottomLayerId == Guid.Empty || leftOrTopLayerId == rightOrBottomLayerId)
            return false;
        if (!WindowFits(startFrame, endFrame) || !GutterIsUsable(gutterPx)) return false;

        var manifest = doc.Snapshot.Manifest;
        int width = manifest.Width, height = manifest.Height;
        // A gutter wider than the frame would leave a panel narrower than a pixel.
        if (vertical ? (width - gutterPx) / 2 < 1 : (height - gutterPx) / 2 < 1) return false;
        if (!TryResolve(doc, [leftOrTopLayerId, rightOrBottomLayerId], out _)) return false;

        var panels = TwoPanels(width, height, vertical, gutterPx);
        // Each picture waits outside the frame it is about to fill: the travel is the panel plus the gutter.
        double travel = (vertical ? panels[0].Width : panels[0].Height) + gutterPx;
        var slots = new[]
        {
            new Slot(leftOrTopLayerId, panels[0], -travel),
            new Slot(rightOrBottomLayerId, panels[1], travel),
        };
        return TryArrange(doc, "SplitScreenTwoWay", slots, startFrame, endFrame, animateSlideIn, slideAlongX: vertical);
    }

    /// <summary>
    /// The 2 x 2 reaction wall: four pictures, one per quadrant, separated from their neighbors by
    /// <paramref name="gutterPx"/> on both axes. The ids are read row-major — top left, top right,
    /// bottom left, bottom right — and every picture is visible from <paramref name="startFrame"/>
    /// through <paramref name="endFrame"/> (exclusive). The wall is a placement, not an entrance: no
    /// keys are written for a layer that carries none, so the four cells hold rock steady and the
    /// grid can be authored over afterwards.
    /// </summary>
    /// <param name="doc">Document to edit; the whole wall lands on one undo step.</param>
    /// <param name="fourLayerIds">Exactly <see cref="QuadrantLayerCount"/> distinct plain pixel layers,
    /// in row-major order.</param>
    /// <param name="startFrame">First frame the wall is on screen; 0 or later.</param>
    /// <param name="endFrame">Exclusive end frame, at least <see cref="MinSpanFrames"/> after
    /// <paramref name="startFrame"/> and inside <see cref="ProjectTimeline.MaxFrames"/>.</param>
    /// <param name="gutterPx">Gap between the quadrants on both axes,
    /// <see cref="MinGutterPx"/>–<see cref="MaxGutterPx"/> and narrow enough to leave every cell at
    /// least one pixel wide.</param>
    /// <returns><see langword="true"/> when the document is in the requested state and the single undo
    /// step was committed; <see langword="false"/> when an argument or a layer is refused, in which case
    /// nothing changed.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is null.</exception>
    public static bool ApplyFourQuadrantGrid(
        EditorDocument doc,
        IReadOnlyList<Guid> fourLayerIds,
        int startFrame,
        int endFrame,
        double gutterPx = 8)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (fourLayerIds is null || fourLayerIds.Count != QuadrantLayerCount) return false;
        if (!WindowFits(startFrame, endFrame) || !GutterIsUsable(gutterPx)) return false;

        var manifest = doc.Snapshot.Manifest;
        int width = manifest.Width, height = manifest.Height;
        if ((width - gutterPx) / 2 < 1 || (height - gutterPx) / 2 < 1) return false;
        if (!TryResolve(doc, fourLayerIds, out _)) return false;

        var panels = QuadrantPanels(width, height, gutterPx);
        var slots = new Slot[QuadrantLayerCount];
        for (int index = 0; index < QuadrantLayerCount; index++)
            slots[index] = new Slot(fourLayerIds[index], panels[index], 0);
        return TryArrange(doc, "SplitScreenQuadrantGrid", slots, startFrame, endFrame, slideIn: false, slideAlongX: true);
    }

    /// <summary>
    /// Insets one picture in a corner of the frame — the talking-head inset of a reaction cut. The
    /// picture keeps its own proportions: its width is <paramref name="widthFrac"/> of the canvas width
    /// and its height follows from the artwork's own aspect ratio (its source pixels, or its placement
    /// when it has none), shrunk further when that would push it past the margin. The inset is then
    /// given the picture-in-picture look: rounded corners (a rounded-rect mask on the layer's own pixel
    /// grid, so the artwork is not rewritten), a light stroke and a soft drop shadow, each sized
    /// relative to the inset and scaled into the layer's pixels — effect sizes are source pixels, so a
    /// fixed number would vanish on a 4000-pixel photo. A stroke or shadow the layer already carries is
    /// left alone, and so is an existing mask.
    /// </summary>
    /// <param name="doc">Document to edit; the placement, the mask and the effects land on one undo step.</param>
    /// <param name="pipLayerId">Plain pixel layer that becomes the inset.</param>
    /// <param name="startFrame">First frame the inset is on screen; 0 or later.</param>
    /// <param name="endFrame">Exclusive end frame, at least <see cref="MinSpanFrames"/> after
    /// <paramref name="startFrame"/> and inside <see cref="ProjectTimeline.MaxFrames"/>.</param>
    /// <param name="corner">Which corner to sit in: <c>bottom-right</c> (the default), <c>bottom-left</c>,
    /// <c>top-right</c> or <c>top-left</c>, read case- and punctuation-insensitively.</param>
    /// <param name="widthFrac">Width of the inset as a fraction of the canvas width,
    /// <see cref="MinPipWidthFraction"/>–<see cref="MaxPipWidthFraction"/>.</param>
    /// <param name="marginPx">Distance from the two canvas edges the corner touches,
    /// <see cref="MinPipMarginPx"/>–<see cref="MaxPipMarginPx"/> and less than half the canvas.</param>
    /// <returns><see langword="true"/> when the document is in the requested state and the single undo
    /// step was committed; <see langword="false"/> when an argument or a layer is refused, in which case
    /// nothing changed.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is null.</exception>
    public static bool ApplyPictureInPicture(
        EditorDocument doc,
        Guid pipLayerId,
        int startFrame,
        int endFrame,
        string corner = "bottom-right",
        double widthFrac = .28,
        double marginPx = 28)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (pipLayerId == Guid.Empty || !WindowFits(startFrame, endFrame)) return false;
        if (!double.IsFinite(widthFrac) || widthFrac is < MinPipWidthFraction or > MaxPipWidthFraction) return false;
        if (!double.IsFinite(marginPx) || marginPx is < MinPipMarginPx or > MaxPipMarginPx) return false;
        if (!TryParseCorner(corner, out var placement)) return false;
        if (!TryResolve(doc, [pipLayerId], out var layers)) return false;

        var manifest = doc.Snapshot.Manifest;
        int width = manifest.Width, height = manifest.Height;
        double availableWidth = width - 2 * marginPx, availableHeight = height - 2 * marginPx;
        if (availableWidth < 1 || availableHeight < 1) return false;

        // The inset keeps the picture's own proportions, read from its pixels so a layout that ran
        // before this one cannot hand it a squashed shape; a layer without source pixels falls back to
        // the placement it currently shows. The margin wins where the two disagree.
        var source = layers[0].Transform.Size;
        double aspect = doc.Snapshot.Images.TryGetValue(pipLayerId, out var pixels) && pixels.Height > 0
            ? (double)pixels.Width / pixels.Height
            : source.Width / source.Height;
        double boxWidth = Math.Min(width * widthFrac, availableWidth);
        double boxHeight = boxWidth / aspect;
        if (boxHeight > availableHeight)
        {
            boxHeight = availableHeight;
            boxWidth = boxHeight * aspect;
        }
        if (boxWidth < 1 || boxHeight < 1) return false;

        var panel = CornerPanel(placement, width, height, boxWidth, boxHeight, marginPx);
        return TryCommit(doc, "SplitScreenPictureInPicture", draft =>
        {
            var draftLayer = draft.Snapshot.Manifest.Layers.First(candidate => candidate.Id == pipLayerId);
            PrepareTimeline(draft, endFrame);
            Arrange(draft, new Slot(pipLayerId, panel, 0), startFrame, endFrame, slideIn: false, slideAlongX: true);
            RoundCorners(draft, draftLayer);
            StyleInset(draft, draftLayer, panel);
        });
    }

    /// <summary>
    /// Lays the accent bar between two panels — the versus mark a split reads as a showdown. With
    /// <paramref name="vertical"/> the bar is a full-height ribbon down the middle of the frame; with it
    /// false a full-width ribbon across the middle. The bar is an ordinary raster layer at the top of the
    /// stack, so it covers the gutter (which is otherwise transparent) and can be restyled, moved or
    /// deleted like any other layer, and it is visible from <paramref name="startFrame"/> through
    /// <paramref name="endFrame"/> (exclusive).
    /// </summary>
    /// <param name="doc">Document to edit; the bar and its clip land on one undo step.</param>
    /// <param name="startFrame">First frame the bar is on screen; 0 or later.</param>
    /// <param name="endFrame">Exclusive end frame, at least <see cref="MinSpanFrames"/> after
    /// <paramref name="startFrame"/> and inside <see cref="ProjectTimeline.MaxFrames"/>.</param>
    /// <param name="vertical">True for a full-height bar down the middle, false for a full-width bar
    /// across the middle.</param>
    /// <param name="thicknessPx">Bar thickness, <see cref="MinBarThicknessPx"/>–<see cref="MaxBarThicknessPx"/>
    /// and no thicker than the dimension it crosses.</param>
    /// <param name="color">Bar color as straight sRGB with straight alpha; <see langword="null"/> uses
    /// <see cref="DefaultBarColor"/>. A translucent color is baked into the bar's pixels, so the bar
    /// reads the same at any layer opacity.</param>
    /// <returns><see langword="true"/> when the document is in the requested state and the single undo
    /// step was committed; <see langword="false"/> when an argument is refused, in which case nothing
    /// changed.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is null.</exception>
    public static bool ApplySplitDividerBars(
        EditorDocument doc,
        int startFrame,
        int endFrame,
        bool vertical = true,
        double thicknessPx = 8,
        ColorRgba? color = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!WindowFits(startFrame, endFrame)) return false;
        if (!double.IsFinite(thicknessPx) || thicknessPx is < MinBarThicknessPx or > MaxBarThicknessPx) return false;
        var tint = color ?? DefaultBarColor;
        if (!tint.IsValid) return false;

        var manifest = doc.Snapshot.Manifest;
        int width = manifest.Width, height = manifest.Height;
        int thickness = (int)Math.Round(thicknessPx, MidpointRounding.AwayFromZero);
        // A bar wider than the frame it crosses is not a divider; it is a refusal.
        if (thickness < 1 || thickness > (vertical ? width : height)) return false;

        var bar = SolidSurface(vertical ? thickness : width, vertical ? height : thickness, tint);
        return TryCommit(doc, "SplitScreenDividerBars", draft =>
        {
            PrepareTimeline(draft, endFrame);
            var draftManifest = draft.Snapshot.Manifest;
            // The manifest array runs bottom to top, so importing under a cleared selection joins the
            // very top row: a divider that sat under one of the panels would not be a divider.
            var active = draftManifest.ActiveLayerId;
            draftManifest.ActiveLayerId = null;
            var layer = draft.ImportImage(bar, DividerLayerName);
            draftManifest.ActiveLayerId = active;
            layer.Transform = new LayerTransform
            {
                Origin = new PointD((width - bar.Width) / 2.0, (height - bar.Height) / 2.0),
                Size = new SizeD(bar.Width, bar.Height),
            };
            var track = Track(draftManifest.Timeline!, layer.Id);
            track.InFrame = startFrame;
            track.OutFrame = endFrame;
        });
    }

    /// <summary>
    /// The tool-safe name of a corner: <c>bottom-right</c> rather than <c>BottomRight</c>.
    /// </summary>
    public static string Name(SplitScreenCorner corner) => corner switch
    {
        SplitScreenCorner.TopLeft => "top-left",
        SplitScreenCorner.TopRight => "top-right",
        SplitScreenCorner.BottomLeft => "bottom-left",
        _ => "bottom-right",
    };

    /// <summary>Every corner, as the tool spells it, in the order the enum declares them.</summary>
    public static IReadOnlyList<string> CornerNames { get; } =
        Array.AsReadOnly(Corners.Select(Name).ToArray());

    /// <summary>
    /// Reads a corner from a tool call. The hyphenated name, the enum member and the two-letter
    /// abbreviation are all accepted, ignoring case and punctuation, so <c>bottom-right</c>,
    /// <c>BottomRight</c> and <c>br</c> name the same corner — and <c>left-top</c> names the top left.
    /// </summary>
    /// <param name="text">The caller's spelling; null or blank is refused.</param>
    /// <param name="corner">The corner it names, or <see cref="SplitScreenCorner.BottomRight"/> when the
    /// text does not name one.</param>
    /// <returns>True when <paramref name="text"/> names a corner.</returns>
    public static bool TryParseCorner(string? text, out SplitScreenCorner corner)
    {
        corner = SplitScreenCorner.BottomRight;
        if (string.IsNullOrWhiteSpace(text)) return false;
        string wanted = Normalized(text);
        foreach (var candidate in Corners)
        {
            if (string.Equals(Normalized(Name(candidate)), wanted, StringComparison.Ordinal)
                || string.Equals(Normalized(candidate.ToString()), wanted, StringComparison.Ordinal)
                || string.Equals(Abbreviation(candidate), wanted, StringComparison.Ordinal)
                || string.Equals(Sideways(candidate), wanted, StringComparison.Ordinal))
            {
                corner = candidate;
                return true;
            }
        }
        return false;
    }

    /// <summary>The two-letter spelling of a corner, which a compact tool call uses: <c>br</c>.</summary>
    private static string Abbreviation(SplitScreenCorner corner) => corner switch
    {
        SplitScreenCorner.TopLeft => "tl",
        SplitScreenCorner.TopRight => "tr",
        SplitScreenCorner.BottomLeft => "bl",
        _ => "br",
    };

    /// <summary>The same corner spelled horizontal-first: <c>left-top</c> for the top left.</summary>
    private static string Sideways(SplitScreenCorner corner) => corner switch
    {
        SplitScreenCorner.TopLeft => "lefttop",
        SplitScreenCorner.TopRight => "righttop",
        SplitScreenCorner.BottomLeft => "leftbottom",
        _ => "rightbottom",
    };

    /// <summary>A corner name with case and punctuation dropped, for comparisons.</summary>
    private static string Normalized(string text) => new(text.Where(char.IsAsciiLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    /// <summary>
    /// One panel: where it sits on the canvas and how big it is. The placement a layer takes is this
    /// rectangle, so every layout below is expressed as a list of these.
    /// </summary>
    private readonly record struct Panel(double X, double Y, double Width, double Height)
    {
        /// <summary>Where the panel's own middle lands, which is the resting position of the layer.</summary>
        public PointD Center => new(X + Width / 2, Y + Height / 2);

        public SizeD Size => new(Width, Height);

        /// <summary>The panel as a placement, keeping the artwork's own flips and resampling.</summary>
        public LayerTransform Placement(LayerTransform previous) => new()
        {
            Origin = new PointD(X, Y),
            Size = Size,
            Rotation = 0,
            FlipX = previous.FlipX,
            FlipY = previous.FlipY,
            Sampling = previous.Sampling,
        };
    }

    /// <summary>
    /// One layer's part in a layout: the panel it takes and, for a slide-in, how far outside the frame
    /// its middle waits on the first frame (negative enters from above or the left).
    /// </summary>
    private readonly record struct Slot(Guid LayerId, Panel Panel, double EnterOffset);

    // --- The layouts themselves, run against the detached draft ---

    /// <summary>Places every slot and writes its clip, then the slide-in keys when asked.</summary>
    private static bool TryArrange(
        EditorDocument doc,
        string operation,
        IReadOnlyList<Slot> slots,
        int startFrame,
        int endFrame,
        bool slideIn,
        bool slideAlongX)
        => TryCommit(doc, operation, draft =>
        {
            PrepareTimeline(draft, endFrame);
            foreach (var slot in slots) Arrange(draft, slot, startFrame, endFrame, slideIn, slideAlongX);
        });

    /// <summary>
    /// Makes the panel the layer's placement, clips it to the window and gives the window its pose.
    /// Keys the layer already carries inside the window are dropped — they would drag the picture off
    /// the panel the layout just gave it — while keys outside it survive, and are pinned at both ends
    /// of the window so a curve authored elsewhere cannot swing the panel through the range either.
    /// </summary>
    private static void Arrange(EditorDocument draft, Slot slot, int startFrame, int endFrame, bool slideIn, bool slideAlongX)
    {
        var manifest = draft.Snapshot.Manifest;
        var layer = manifest.Layers.First(candidate => candidate.Id == slot.LayerId);
        var placement = slot.Panel.Placement(layer.Transform);
        // A linked mask rides the placement; an unlinked one keeps the spot its owner put it in.
        if (layer.MaskLinked != false && layer.MaskPlacement is { } maskPlacement)
            layer.MaskPlacement = maskPlacement.Following(layer.Transform, placement);
        layer.Transform = placement;
        // A panel nobody can see is not a panel: the layout makes what it arranged visible.
        layer.IsVisible = true;

        var track = Track(manifest.Timeline!, slot.LayerId);
        track.InFrame = startFrame;
        track.OutFrame = endFrame;

        int last = endFrame - 1;
        var center = slot.Panel.Center;
        var slideProperty = slideAlongX ? AnimationProperty.PositionX : AnimationProperty.PositionY;

        foreach (var property in WindowProperties)
        {
            var keys = track.Keys(property);
            bool pinned = keys.Exists(key => key.Frame < startFrame || key.Frame > last);
            keys.RemoveAll(key => key.Frame >= startFrame && key.Frame <= last);
            // The slide owns its own axis; everything else that was animated elsewhere gets pinned.
            if (!pinned || slideIn && property == slideProperty) continue;
            double value = Pose(property, center);
            Add(track, property, startFrame, value);
            Add(track, property, last, value);
        }

        if (!slideIn) return;
        // The entrance takes the first half of the window, then the panel holds to the end of the clip.
        int settle = startFrame + Math.Clamp((endFrame - startFrame) / 2, MinSlideFrames, MaxSlideFrames) - 1;
        double target = slideAlongX ? center.X : center.Y;
        Add(track, slideProperty, startFrame, target + slot.EnterOffset);
        Add(track, slideProperty, settle, target);
        if (settle < last) Add(track, slideProperty, last, target);
    }

    /// <summary>The value a layout pins a property to while its window is up: the panel's own pose.</summary>
    private static double Pose(AnimationProperty property, PointD center) => property switch
    {
        AnimationProperty.PositionX => center.X,
        AnimationProperty.PositionY => center.Y,
        AnimationProperty.ScaleX or AnimationProperty.ScaleY => 1,
        AnimationProperty.Rotation => 0,
        _ => throw new ArgumentOutOfRangeException(nameof(property), property, "A layout pins positions, scales and rotation only."),
    };

    /// <summary>The two panels of a two-way split, in the order the caller named them.</summary>
    private static Panel[] TwoPanels(int width, int height, bool vertical, double gutter)
    {
        // The panels are (frame - gutter) / 2 wide, so the gap between them is exactly the gutter.
        if (vertical)
        {
            double panelWidth = (width - gutter) / 2;
            return [new Panel(0, 0, panelWidth, height), new Panel(width - panelWidth, 0, panelWidth, height)];
        }
        double panelHeight = (height - gutter) / 2;
        return [new Panel(0, 0, width, panelHeight), new Panel(0, height - panelHeight, width, panelHeight)];
    }

    /// <summary>The four quadrants of the reaction wall, row-major: top left, top right, bottom left, bottom right.</summary>
    private static Panel[] QuadrantPanels(int width, int height, double gutter)
    {
        double cellWidth = (width - gutter) / 2, cellHeight = (height - gutter) / 2;
        double right = width - cellWidth, bottom = height - cellHeight;
        return
        [
            new Panel(0, 0, cellWidth, cellHeight),
            new Panel(right, 0, cellWidth, cellHeight),
            new Panel(0, bottom, cellWidth, cellHeight),
            new Panel(right, bottom, cellWidth, cellHeight),
        ];
    }

    /// <summary>Where an inset of that size sits in the requested corner, <paramref name="margin"/> from both edges.</summary>
    private static Panel CornerPanel(SplitScreenCorner corner, int width, int height, double boxWidth, double boxHeight, double margin)
        => corner switch
        {
            SplitScreenCorner.TopLeft => new Panel(margin, margin, boxWidth, boxHeight),
            SplitScreenCorner.TopRight => new Panel(width - margin - boxWidth, margin, boxWidth, boxHeight),
            SplitScreenCorner.BottomLeft => new Panel(margin, height - margin - boxHeight, boxWidth, boxHeight),
            _ => new Panel(width - margin - boxWidth, height - margin - boxHeight, boxWidth, boxHeight),
        };

    // --- The picture-in-picture look ---

    /// <summary>
    /// Gives the inset rounded corners by masking the layer on its own pixel grid: the artwork is never
    /// resampled, the mask's radius is the same fraction of the picture at any placement, and removing
    /// the mask later is one undo step. A layer that already carries a mask keeps it — that mask is
    /// somebody's paint — and so keeps square corners.
    /// </summary>
    private static void RoundCorners(EditorDocument draft, ProjectLayerRecord layer)
    {
        if (layer.MaskFile is not null) return;
        var image = draft.Snapshot.Images.GetValueOrDefault(layer.Id);
        int width = image?.Width ?? (int)Math.Round(layer.Transform.Size.Width, MidpointRounding.AwayFromZero);
        int height = image?.Height ?? (int)Math.Round(layer.Transform.Size.Height, MidpointRounding.AwayFromZero);
        if (width < 1 || height < 1 || (long)width * height > Limits.MaxSurfacePixels) return;
        draft.AddRasterMask(layer.Id, RoundedMask(width, height));
    }

    /// <summary>
    /// A coverage map that is 255 inside a rounded rectangle and 0 outside it, anti-aliased across one
    /// pixel of the edge: the exact complement of the box the inset shows.
    /// </summary>
    private static MaskSurface RoundedMask(int width, int height)
    {
        var mask = new MaskSurface(width, height);
        double shortest = Math.Min(width, height);
        double radius = Math.Min(Math.Round(shortest * RoundedCornerFraction, MidpointRounding.AwayFromZero), shortest / 2);
        double halfWidth = width / 2.0, halfHeight = height / 2.0;
        double innerX = Math.Max(0, halfWidth - radius), innerY = Math.Max(0, halfHeight - radius);
        for (int y = 0; y < height; y++)
        {
            double py = Math.Abs(y + .5 - halfHeight) - innerY;
            double clampY = Math.Max(py, 0);
            for (int x = 0; x < width; x++)
            {
                double px = Math.Abs(x + .5 - halfWidth) - innerX;
                // The signed distance to a rounded rectangle: outside the corner arcs it is the
                // distance to their center, inside it is the worst of the two axes, and the radius
                // folds both into one curve.
                double distance = Math.Sqrt(Math.Max(px, 0) * Math.Max(px, 0) + clampY * clampY)
                    + Math.Min(Math.Max(px, py), 0) - radius;
                mask.Pixels[y * width + x] = (byte)Math.Round(Math.Clamp(.5 - distance, 0, 1) * 255, MidpointRounding.AwayFromZero);
            }
        }
        return mask;
    }

    /// <summary>
    /// The stroke and shadow that finish an inset. Effect sizes are source pixels, so each one is
    /// scaled from the document pixels the inset is <em>seen</em> at into the pixels the layer owns:
    /// a fixed six-pixel stroke would be invisible on a 4000-pixel photo and enormous on a thumbnail.
    /// A stroke or shadow the layer already carries is kept — the caller's look wins.
    /// </summary>
    private static void StyleInset(EditorDocument draft, ProjectLayerRecord layer, Panel panel)
    {
        var effects = LayerEffects.Parse(layer.Effects) ?? new LayerEffects();
        if (effects.Stroke is not null && effects.Shadow is not null) return;
        var image = draft.Snapshot.Images.GetValueOrDefault(layer.Id);
        double sourceWidth = image?.Width ?? Math.Max(1, panel.Width);
        double sourcePerDocument = sourceWidth / Math.Max(1, panel.Width);
        double shortest = Math.Min(panel.Width, panel.Height);
        if (effects.Stroke is null)
        {
            effects.Stroke = new StrokeEffect
            {
                Enabled = true,
                Size = ScaledSize(shortest * StrokeFraction, sourcePerDocument, 1, 500),
                Red = 1, Green = 1, Blue = 1, Opacity = 1,
                Inside = false,
            };
        }
        if (effects.Shadow is null)
        {
            effects.Shadow = new ShadowEffect
            {
                Enabled = true,
                Angle = 90,
                Distance = ScaledSize(shortest * ShadowDistanceFraction, sourcePerDocument, 0, 5000),
                Blur = ScaledSize(shortest * ShadowBlurFraction, sourcePerDocument, 0, 500),
                Red = 0, Green = 0, Blue = 0,
                Opacity = ShadowOpacity,
            };
        }
        draft.SetLayerEffects(layer.Id, effects);
    }

    /// <summary>A document-pixel length carried into the layer's own pixel grid, rounded and clamped.</summary>
    private static double ScaledSize(double documentPixels, double sourcePerDocument, double min, double max)
        => Math.Clamp(Math.Round(documentPixels * sourcePerDocument, MidpointRounding.AwayFromZero), min, max);

    // --- Shared plumbing ---

    /// <summary>A one-color layer's pixels: premultiplied, so a translucent bar stores color times alpha.</summary>
    private static Surface SolidSurface(int width, int height, ColorRgba color)
    {
        var surface = new Surface(width, height);
        double alpha = Math.Clamp(color.Alpha, 0, 1);
        byte a = (byte)Math.Round(alpha * 255, MidpointRounding.AwayFromZero);
        if (a == 0) return surface;
        byte Channel(double value) => (byte)Math.Round(Math.Clamp(value, 0, 1) * a, MidpointRounding.AwayFromZero);
        byte red = Channel(color.Red), green = Channel(color.Green), blue = Channel(color.Blue);
        var pixels = surface.Pixels;
        for (int at = 0; at < pixels.Length; at += 4)
        {
            pixels[at] = red;
            pixels[at + 1] = green;
            pixels[at + 2] = blue;
            pixels[at + 3] = a;
        }
        return surface;
    }

    /// <summary>Whether the frame window is one a layout can hold: at least two frames, inside the timeline.</summary>
    private static bool WindowFits(int startFrame, int endFrame)
        => startFrame >= 0 && endFrame - startFrame >= MinSpanFrames && endFrame <= ProjectTimeline.MaxFrames;

    /// <summary>Whether the gutter is a finite length a layout can cut.</summary>
    private static bool GutterIsUsable(double gutterPx)
        => double.IsFinite(gutterPx) && gutterPx is >= MinGutterPx and <= MaxGutterPx;

    /// <summary>
    /// Resolves the requested ids into plain pixel layers a layout can place, refusing everything it
    /// cannot place honestly: an empty, duplicated or unknown id, a folder, an adjustment layer, a layer
    /// without pixels, an invalid placement, a locked position and a layer carrying a native media clip
    /// (its keys live in content time, so retiming the clip would desynchronize the picture).
    /// </summary>
    private static bool TryResolve(EditorDocument document, IReadOnlyList<Guid> layerIds, out List<ProjectLayerRecord> layers)
    {
        layers = [];
        var manifest = document.Snapshot.Manifest;
        var seen = new HashSet<Guid>();
        foreach (var layerId in layerIds)
        {
            if (layerId == Guid.Empty || !seen.Add(layerId)) return false;
            var layer = manifest.Layers.FirstOrDefault(candidate => candidate.Id == layerId);
            if (layer is null || layer.IsGroupOrFalse || layer.Adjustment is not null || layer.ImageFile is null
                || !layer.Transform.IsValid
                || !document.CanEditLayer(layerId, LayerLocks.Position) || !document.CanEditLayer(layerId, LayerLocks.None))
                return false;
            if (manifest.Timeline?.Tracks.FirstOrDefault(track => track.LayerId == layerId)?.Media is not null) return false;
            layers.Add(layer);
        }
        return layerIds.Count > 0;
    }

    /// <summary>Publishes one automation step, refusing invalid input rather than half-applying it.</summary>
    private static bool TryCommit(EditorDocument document, string operation, Action<EditorDocument> build)
    {
        try
        {
            var edit = document.PrepareAutomation(build, operation);
            return edit.Commit();
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or ProjectFormatException)
        {
            return false;
        }
    }

    /// <summary>Aborts the draft when the document refuses a write, so nothing is half-written.</summary>
    private static void Require(bool applied, string operation)
    {
        if (!applied) throw new InvalidOperationException($"The {operation} layout could not write its timeline.");
    }

    /// <summary>Creates the timeline if needed and grows it so <paramref name="endExclusive"/> fits.</summary>
    private static void PrepareTimeline(EditorDocument draft, int endExclusive)
    {
        var timeline = draft.Snapshot.Manifest.Timeline;
        int framesPerSecond = timeline?.FramesPerSecond ?? DefaultFramesPerSecond;
        int duration = Math.Max(timeline?.DurationFrames ?? DefaultDurationFrames, endExclusive);
        Require(draft.SetAnimationSettings(duration, framesPerSecond, timeline?.Loop ?? true), "split screen");
    }

    /// <summary>
    /// The layer's animation track, created the way the timeline editor creates one — spanning the
    /// current duration — so a layer that was never animated still lands on the same defaults.
    /// </summary>
    private static LayerAnimationTrack Track(ProjectTimeline timeline, Guid layerId)
    {
        var track = timeline.Tracks.FirstOrDefault(candidate => candidate.LayerId == layerId);
        if (track is not null) return track;
        track = new LayerAnimationTrack { LayerId = layerId, InFrame = 0, OutFrame = timeline.DurationFrames };
        timeline.Tracks.Add(track);
        return track;
    }

    /// <summary>
    /// Writes one smooth key, replacing any key already on that frame. Smooth is the only interpolation
    /// the timeline offers that eases in and out, which is what makes an entrance read as a slide.
    /// </summary>
    private static void Add(LayerAnimationTrack track, AnimationProperty property, int frame, double value)
    {
        var keys = track.Keys(property);
        keys.RemoveAll(key => key.Frame == frame);
        keys.Add(new AnimationKeyframe { Frame = frame, Value = value, Interpolation = "smooth" });
        keys.Sort((left, right) => left.Frame.CompareTo(right.Frame));
    }
}
