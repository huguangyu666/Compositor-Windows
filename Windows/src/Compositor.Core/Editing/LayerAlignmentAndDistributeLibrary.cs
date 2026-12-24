namespace Compositor.Core;

/// <summary>
/// One of the seven geometric placements <see cref="LayerAlignmentAndDistributeLibrary.AlignLayers"/> offers.
/// The two-axis <see cref="Center"/> member is the separate "center on both axes" command; the axis-specific
/// members move only their own axis.
/// </summary>
public enum LayerAlignment
{
    /// <summary>Every selected box meets the target's left edge.</summary>
    Left,

    /// <summary>Every selected box is centered on the target's horizontal center.</summary>
    CenterX,

    /// <summary>Every selected box meets the target's right edge.</summary>
    Right,

    /// <summary>Every selected box meets the target's top edge.</summary>
    Top,

    /// <summary>Every selected box is centered on the target's vertical center.</summary>
    CenterY,

    /// <summary>Every selected box meets the target's bottom edge.</summary>
    Bottom,

    /// <summary>Every selected box is centered on the target on both axes.</summary>
    Center,
}

/// <summary>
/// An axis-aligned box in document pixels with a top-left origin and y growing downward, in the same
/// coordinate space <see cref="LayerTransform"/> uses. The layout library measures every selected branch
/// — including the rotation of each layer — into one of these so alignment and distribution arithmetic has
/// a single shape to work with, and so a rotated layer is aligned by the box a viewer actually sees rather
/// than by its unrotated origin.
/// </summary>
public readonly record struct LayerBounds(double Left, double Top, double Right, double Bottom)
{
    /// <summary>An empty box at the document origin.</summary>
    public static readonly LayerBounds Empty = new(0, 0, 0, 0);

    /// <summary>Width of the box, never negative for a measured box.</summary>
    public double Width => Right - Left;

    /// <summary>Height of the box, never negative for a measured box.</summary>
    public double Height => Bottom - Top;

    /// <summary>The horizontal center.</summary>
    public double CenterX => (Left + Right) / 2;

    /// <summary>The vertical center.</summary>
    public double CenterY => (Top + Bottom) / 2;

    /// <summary>The union of two boxes, or the other box when either is empty.</summary>
    public static LayerBounds Union(LayerBounds first, LayerBounds second)
    {
        if (first.Width <= 0 && first.Height <= 0) return second;
        if (second.Width <= 0 && second.Height <= 0) return first;
        return new LayerBounds(
            Math.Min(first.Left, second.Left),
            Math.Min(first.Top, second.Top),
            Math.Max(first.Right, second.Right),
            Math.Max(first.Bottom, second.Bottom));
    }

    /// <summary>Whether the box holds a finite, non-degenerate area.</summary>
    public bool IsFinite =>
        double.IsFinite(Left) && double.IsFinite(Top) && double.IsFinite(Right) && double.IsFinite(Bottom)
        && Width > 0 && Height > 0;

    /// <summary>The bounding box of a layer transform's four corners, with rotation applied.</summary>
    internal static LayerBounds OfTransform(LayerTransform transform)
    {
        var topLeft = transform.Point(new PointD(0, 0));
        var topRight = transform.Point(new PointD(1, 0));
        var bottomRight = transform.Point(new PointD(1, 1));
        var bottomLeft = transform.Point(new PointD(0, 1));
        return new LayerBounds(
            Math.Min(Math.Min(topLeft.X, topRight.X), Math.Min(bottomRight.X, bottomLeft.X)),
            Math.Min(Math.Min(topLeft.Y, topRight.Y), Math.Min(bottomRight.Y, bottomLeft.Y)),
            Math.Max(Math.Max(topLeft.X, topRight.X), Math.Max(bottomRight.X, bottomLeft.X)),
            Math.Max(Math.Max(topLeft.Y, topRight.Y), Math.Max(bottomRight.Y, bottomLeft.Y)));
    }
}

/// <summary>
/// Professional multi-layer geometry: align, distribute and grid-arrange selected layers on the canvas in
/// one undoable step each, without touching a single pixel.
/// <para>
/// <see cref="AlignLayers"/> places every selected branch against either the canvas (inset by an optional
/// margin) or the selection's own combined bounding box — <c>left</c>, <c>center-x</c>, <c>right</c>,
/// <c>top</c>, <c>center-y</c>, <c>bottom</c>, or <c>center</c> for both axes at once.
/// <see cref="DistributeLayers"/> sorts the branches along one axis by their centers, pins the first and
/// last in place, and writes the middle centers on an exact linear interval between them, which is the
/// equal-center distribution command a design tool uses. <see cref="ArrangeLayersInGrid"/> lays the branches into an
/// N-column matrix inside the canvas's padded area, optionally scaling each branch uniformly to fit its
/// cell instead of only centering it there.
/// </para>
/// <para>
/// Every measurement uses the rotated axis-aligned bounds of what the branch actually draws, so a rotated
/// layer aligns by its visible edge. A selected folder moves as one branch: its drawable descendants are
/// measured and shifted with it, while an independently placed mask stays in document space and a linked
/// mask follows its layer. The first and last branches in a distribution are never touched, and the
/// grid's row-major order is the caller's order, not the manifest's bottom-to-top order.
/// </para>
/// <para>
/// The whole gesture is published through <see cref="EditorDocument.PrepareAutomation"/> as exactly one
/// undo step. An argument or layer that cannot participate returns <see langword="false"/> before the
/// document is touched, an invalid resulting placement aborts the draft through
/// <see cref="ProjectValidator.Validate"/>, and a refused request leaves both the snapshot and the undo
/// stack exactly as they were.
/// </para>
/// </summary>
public static class LayerAlignmentAndDistributeLibrary
{
    /// <summary>Most layer ids one call accepts; the same ceiling the native layout command uses.</summary>
    public const int MaxLayers = 256;

    /// <summary>Most columns a grid may declare.</summary>
    public const int MaxColumns = 256;

    /// <summary>Default inset of a grid from every canvas edge, in document pixels.</summary>
    public const double DefaultPaddingPx = 32;

    /// <summary>Default gap between neighboring grid cells, in document pixels.</summary>
    public const double DefaultGutterPx = 16;

    /// <summary>Smallest usable width or height of a grid cell, in document pixels.</summary>
    public const double MinCellPx = 1;

    /// <summary>Deltas below this many document pixels are treated as "already in place".</summary>
    private const double Epsilon = 1e-9;

    /// <summary>Depth limit for walking the folder hierarchy; valid projects are far shallower.</summary>
    private const int MaxHierarchyDepth = 64;

    /// <summary>Every alignment the tool spells, in the order the schema lists them.</summary>
    private static readonly LayerAlignment[] Alignments =
    [
        LayerAlignment.Left,
        LayerAlignment.CenterX,
        LayerAlignment.Right,
        LayerAlignment.Top,
        LayerAlignment.CenterY,
        LayerAlignment.Bottom,
        LayerAlignment.Center,
    ];

    /// <summary>The tool-safe names of every alignment, in schema order.</summary>
    public static IReadOnlyList<string> AlignmentNames { get; } =
        Array.AsReadOnly(Alignments.Select(Name).ToArray());

    /// <summary>The tool-safe name of an alignment: <c>center-x</c> rather than <c>CenterX</c>.</summary>
    public static string Name(LayerAlignment alignment) => alignment switch
    {
        LayerAlignment.Left => "left",
        LayerAlignment.CenterX => "center-x",
        LayerAlignment.Right => "right",
        LayerAlignment.Top => "top",
        LayerAlignment.CenterY => "center-y",
        LayerAlignment.Bottom => "bottom",
        _ => "center",
    };

    /// <summary>
    /// Reads an alignment from a tool call. The advertised spellings, the enum member names and
    /// punctuation-free variants (<c>centerx</c>, <c>center_y</c>) all resolve to the same member; an
    /// unknown or blank name is refused.
    /// </summary>
    public static bool TryParseAlignment(string? text, out LayerAlignment alignment)
    {
        alignment = LayerAlignment.Left;
        if (string.IsNullOrWhiteSpace(text)) return false;
        string compact = text.Trim().ToLowerInvariant().Replace("-", "").Replace("_", "").Replace(" ", "");
        switch (compact)
        {
            case "left": alignment = LayerAlignment.Left; return true;
            case "centerx" or "horizontalcenter" or "xcenter": alignment = LayerAlignment.CenterX; return true;
            case "right": alignment = LayerAlignment.Right; return true;
            case "top": alignment = LayerAlignment.Top; return true;
            case "centery" or "verticalcenter" or "ycenter" or "middle": alignment = LayerAlignment.CenterY; return true;
            case "bottom": alignment = LayerAlignment.Bottom; return true;
            case "center" or "both": alignment = LayerAlignment.Center; return true;
            default: return false;
        }
    }

    /// <summary>
    /// Aligns every selected branch against the canvas or against the selection's combined box.
    /// <list type="bullet">
    /// <item><description><c>left</c>, <c>center-x</c> and <c>right</c> move only horizontally.</description></item>
    /// <item><description><c>top</c>, <c>center-y</c> and <c>bottom</c> move only vertically.</description></item>
    /// <item><description><c>center</c> moves both axes to the target's center.</description></item>
    /// </list>
    /// The target's edges come from the <paramref name="doc"/> canvas (0 to width/height) or from the
    /// union of the selected branches' rotated bounds, measured before anything moves.
    /// </summary>
    /// <param name="doc">Document to edit; the whole alignment lands on one undo step.</param>
    /// <param name="layerIds">1 to <see cref="MaxLayers"/> distinct existing layer ids. A folder carries
    /// its subtree and a descendant named alongside its ancestor is counted once, with the ancestor.</param>
    /// <param name="alignment">The placement to apply: <c>left</c>, <c>center-x</c>, <c>right</c>,
    /// <c>top</c>, <c>center-y</c>, <c>bottom</c> or <c>center</c>.</param>
    /// <param name="relativeToCanvas">True to align against the canvas edges, false to align against the
    /// selection's own combined box. With a selection box the extremes stay put and the outliers move.</param>
    /// <param name="marginPx">Inset from the canvas edges used by <c>left</c>, <c>right</c>, <c>top</c> and
    /// <c>bottom</c>; must be finite and non-negative, and smaller than the canvas side it insets. The
    /// centered alignments ignore it, and selection-relative alignment ignores it entirely.</param>
    /// <returns><see langword="true"/> when the document is in the requested state and the single undo
    /// step was committed or the document already matched. <see langword="false"/> for a null or
    /// malformed list, an unknown layer, a duplicate id, an unknown alignment, a margin outside the
    /// canvas, a position-locked branch, or a resulting placement past the supported coordinate bounds;
    /// in every refused case nothing was written and no history entry was pushed.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is null.</exception>
    public static bool AlignLayers(
        EditorDocument doc,
        IReadOnlyList<Guid> layerIds,
        string alignment,
        bool relativeToCanvas = true,
        double marginPx = 0)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!TryParseAlignment(alignment, out var parsed)
            || !double.IsFinite(marginPx) || marginPx < 0
            || !TryResolveRoots(doc.Snapshot.Manifest, layerIds, out var roots)
            || !RootsAreEditable(doc, roots)) return false;

        var manifest = doc.Snapshot.Manifest;
        if (relativeToCanvas)
        {
            // Only the edge alignments consume the margin; the centered ones ignore it. A margin that
            // reaches or passes the opposite edge has no inside left to align into.
            if (parsed is LayerAlignment.Left or LayerAlignment.Right && marginPx >= manifest.Width) return false;
            if (parsed is LayerAlignment.Top or LayerAlignment.Bottom && marginPx >= manifest.Height) return false;
        }

        return TryCommit(doc, nameof(AlignLayers), draft =>
        {
            var units = MeasureUnits(draft, roots);
            var byId = draft.Snapshot.Manifest.Layers.ToDictionary(layer => layer.Id);
            var target = relativeToCanvas
                ? new LayerBounds(marginPx, marginPx, manifest.Width - marginPx, manifest.Height - marginPx)
                : Union(units);
            if (!target.IsFinite) throw Refused();
            foreach (var unit in units)
            {
                var (deltaX, deltaY) = parsed switch
                {
                    LayerAlignment.Left => (target.Left - unit.Bounds.Left, 0),
                    LayerAlignment.CenterX => (target.CenterX - unit.Bounds.CenterX, 0),
                    LayerAlignment.Right => (target.Right - unit.Bounds.Right, 0),
                    LayerAlignment.Top => (0, target.Top - unit.Bounds.Top),
                    LayerAlignment.CenterY => (0, target.CenterY - unit.Bounds.CenterY),
                    LayerAlignment.Bottom => (0, target.Bottom - unit.Bounds.Bottom),
                    _ => (target.CenterX - unit.Bounds.CenterX, target.CenterY - unit.Bounds.CenterY),
                };
                Translate(draft.Snapshot, byId, unit, deltaX, deltaY);
            }
        });
    }

    /// <summary>
    /// Distributes the selected branches evenly along one axis by their centers. The branches are sorted
    /// by where their centers sit, the first and last are pinned exactly where they are, and every middle
    /// center is written on the equal interval between those two anchors. Sizes and rotations are left
    /// alone, so "equal distance" is measured center to center rather than as a variable gap.
    /// </summary>
    /// <param name="doc">Document to edit; the whole distribution lands on one undo step.</param>
    /// <param name="layerIds">At least three distinct existing layer ids. A folder counts as one branch
    /// and carries its subtree; a descendant of another selected branch is counted once.</param>
    /// <param name="horizontal">True to distribute along x, false along y.</param>
    /// <returns><see langword="true"/> when the document is in the requested state and the single undo
    /// step was committed or the document already matched. <see langword="false"/> for fewer than three
    /// branches, a null or malformed list, an unknown or duplicate id, a position-locked branch, or a
    /// resulting placement past the supported coordinate bounds; in every refused case nothing was
    /// written and no history entry was pushed.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is null.</exception>
    public static bool DistributeLayers(EditorDocument doc, IReadOnlyList<Guid> layerIds, bool horizontal = true)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!TryResolveRoots(doc.Snapshot.Manifest, layerIds, out var roots)
            || roots.Count < 3
            || !RootsAreEditable(doc, roots)) return false;

        return TryCommit(doc, nameof(DistributeLayers), draft =>
        {
            var units = MeasureUnits(draft, roots);
            var byId = draft.Snapshot.Manifest.Layers.ToDictionary(layer => layer.Id);
            // The caller's order is only a plan order; distribution follows space. A stable tie-break
            // keeps identical centers deterministic.
            var ordered = units
                .Select((unit, index) => (Unit: unit, Index: index,
                    Center: horizontal ? unit.Bounds.CenterX : unit.Bounds.CenterY))
                .OrderBy(entry => entry.Center)
                .ThenBy(entry => entry.Index)
                .ToArray();
            double first = ordered[0].Center, last = ordered[^1].Center;
            double step = (last - first) / (ordered.Length - 1);
            for (int index = 1; index < ordered.Length - 1; index++)
            {
                double delta = first + step * index - ordered[index].Center;
                if (horizontal) Translate(draft.Snapshot, byId, ordered[index].Unit, delta, 0);
                else Translate(draft.Snapshot, byId, ordered[index].Unit, 0, delta);
            }
        });
    }

    /// <summary>
    /// Arranges the selected branches in a row-major matrix of <paramref name="columns"/> columns inside
    /// the canvas, inset from every edge by <paramref name="paddingPx"/> and separated by
    /// <paramref name="gutterPx"/>. Rows follow from the load: <c>ceil(count / columns)</c>, and the last
    /// row is filled from the left. With <paramref name="scaleToFitCells"/> each branch is uniformly
    /// enlarged or reduced so its rotated bounds exactly fit one dimension of its cell and the other one
    /// is contained; without it every branch keeps its current size and is only centered in its cell.
    /// </summary>
    /// <param name="doc">Document to edit; the whole arrangement lands on one undo step.</param>
    /// <param name="layerIds">1 to <see cref="MaxLayers"/> distinct existing layer ids, in the order the
    /// grid reads: left to right, then top to bottom. A folder carries its subtree and is scaled as one
    /// branch around its own combined center.</param>
    /// <param name="columns">Number of columns, 1 through <see cref="MaxColumns"/>. A fixed column
    /// count may exceed the branch count, in which case the one row is filled from the left.</param>
    /// <param name="paddingPx">Inset of the grid from every canvas edge, in document pixels. Must be
    /// finite and non-negative and leave a positive inner area.</param>
    /// <param name="gutterPx">Gap between neighboring cells on both axes, in document pixels. Must be
    /// finite and non-negative and leave every cell at least <see cref="MinCellPx"/> wide and high.</param>
    /// <param name="scaleToFitCells">True to scale each branch uniformly to fit its cell, preserving its
    /// proportions and rotation; false to keep every branch's size and center it in the cell.</param>
    /// <returns><see langword="true"/> when the document is in the requested state and the single undo
    /// step was committed or the document already matched. <see langword="false"/> for a null or
    /// malformed list, an unknown or duplicate id, an impossible column count, padding or gutter that
    /// leaves no usable cell, a position-locked branch, or a resulting size or placement past the
    /// supported bounds; in every refused case nothing was written and no history entry was pushed.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is null.</exception>
    public static bool ArrangeLayersInGrid(
        EditorDocument doc,
        IReadOnlyList<Guid> layerIds,
        int columns,
        double paddingPx = DefaultPaddingPx,
        double gutterPx = DefaultGutterPx,
        bool scaleToFitCells = true)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!double.IsFinite(paddingPx) || paddingPx < 0
            || !double.IsFinite(gutterPx) || gutterPx < 0
            || !TryResolveRoots(doc.Snapshot.Manifest, layerIds, out var roots)
            || columns < 1 || columns > MaxColumns
            || !RootsAreEditable(doc, roots)) return false;

        var manifest = doc.Snapshot.Manifest;
        double innerWidth = manifest.Width - 2 * paddingPx, innerHeight = manifest.Height - 2 * paddingPx;
        int rows = (roots.Count + columns - 1) / columns;
        if (innerWidth <= 0 || innerHeight <= 0
            || (columns - 1) * gutterPx >= innerWidth || (rows - 1) * gutterPx >= innerHeight) return false;
        double cellWidth = (innerWidth - (columns - 1) * gutterPx) / columns;
        double cellHeight = (innerHeight - (rows - 1) * gutterPx) / rows;
        if (!double.IsFinite(cellWidth) || !double.IsFinite(cellHeight)
            || cellWidth < MinCellPx || cellHeight < MinCellPx) return false;

        return TryCommit(doc, nameof(ArrangeLayersInGrid), draft =>
        {
            var units = MeasureUnits(draft, roots);
            var byId = draft.Snapshot.Manifest.Layers.ToDictionary(layer => layer.Id);
            for (int index = 0; index < units.Count; index++)
            {
                int row = index / columns, column = index % columns;
                var cell = new LayerBounds(
                    paddingPx + column * (cellWidth + gutterPx),
                    paddingPx + row * (cellHeight + gutterPx),
                    paddingPx + column * (cellWidth + gutterPx) + cellWidth,
                    paddingPx + row * (cellHeight + gutterPx) + cellHeight);
                PlaceInCell(draft.Snapshot, byId, units[index], cell, scaleToFitCells);
            }
        });
    }

    // ---- measurement ----

    /// <summary>One selected branch: every layer that rides with it and the bounds it shows.</summary>
    private sealed record MeasuredUnit(Guid[] MemberIds, LayerBounds Bounds);

    /// <summary>
    /// Resolves the requested ids into top-level branches. Order is preserved, a folder's descendants are
    /// not counted as separate roots, and a malformed, duplicate, empty or unknown id refuses the call.
    /// </summary>
    private static bool TryResolveRoots(ProjectManifest manifest, IReadOnlyList<Guid>? layerIds, out List<Guid> roots)
    {
        roots = [];
        if (layerIds is null || layerIds.Count is < 1 or > MaxLayers) return false;
        var byId = manifest.Layers.ToDictionary(layer => layer.Id);
        var selected = new HashSet<Guid>();
        foreach (var id in layerIds)
        {
            if (id == Guid.Empty || !byId.ContainsKey(id) || !selected.Add(id)) return false;
        }
        foreach (var id in layerIds)
        {
            if (!HasSelectedAncestor(id, selected, byId)) roots.Add(id);
        }
        return roots.Count > 0;

        static bool HasSelectedAncestor(Guid id, HashSet<Guid> wanted, Dictionary<Guid, ProjectLayerRecord> layers)
        {
            Guid? parent = layers[id].ParentId;
            for (int depth = 0; parent is { } current && depth < MaxHierarchyDepth; depth++)
            {
                if (wanted.Contains(current)) return true;
                parent = layers.TryGetValue(current, out var node) ? node.ParentId : null;
            }
            return false;
        }
    }

    /// <summary>True when every requested branch may have its position changed.</summary>
    private static bool RootsAreEditable(EditorDocument doc, IReadOnlyList<Guid> roots) =>
        roots.All(id => doc.CanEditLayer(id, LayerLocks.Position, branch: true));

    /// <summary>
    /// Measures every root branch on the draft. A branch's box is the union of its drawable descendants'
    /// rotated bounds; a layer with no pixels (an adjustment layer, or an empty folder) falls back to its
    /// own placement so it can still be aligned and arranged.
    /// </summary>
    private static List<MeasuredUnit> MeasureUnits(EditorDocument draft, IReadOnlyList<Guid> roots)
    {
        var manifest = draft.Snapshot.Manifest;
        var byId = manifest.Layers.ToDictionary(layer => layer.Id);
        var rootIndex = new Dictionary<Guid, int>();
        for (int index = 0; index < roots.Count; index++) rootIndex[roots[index]] = index;
        var members = new List<Guid>[roots.Count];
        for (int index = 0; index < members.Length; index++) members[index] = [];
        foreach (var layer in manifest.Layers)
        {
            Guid? current = layer.Id;
            for (int depth = 0; current is { } id && depth < MaxHierarchyDepth; depth++)
            {
                if (rootIndex.TryGetValue(id, out int branch))
                {
                    members[branch].Add(layer.Id);
                    break;
                }
                current = byId.TryGetValue(id, out var node) ? node.ParentId : null;
            }
        }

        var units = new List<MeasuredUnit>(roots.Count);
        for (int branch = 0; branch < roots.Count; branch++)
        {
            var memberIds = members[branch];
            if (memberIds.Count == 0) throw Refused();
            bool measured = false;
            var bounds = LayerBounds.Empty;
            foreach (var id in memberIds)
            {
                var layer = byId[id];
                // Folders draw only through their contents, so the folder's own wrapper rectangle is
                // not part of the visible box when it has drawable descendants.
                if (layer.IsGroupOrFalse || !draft.Snapshot.Images.ContainsKey(id)) continue;
                if (!layer.Transform.IsValid) throw Refused();
                var box = LayerBounds.OfTransform(layer.Transform);
                if (!box.IsFinite) throw Refused();
                bounds = measured ? LayerBounds.Union(bounds, box) : box;
                measured = true;
            }
            if (!measured)
            {
                var root = byId[roots[branch]];
                if (!root.Transform.IsValid) throw Refused();
                bounds = LayerBounds.OfTransform(root.Transform);
                if (!bounds.IsFinite) throw Refused();
            }
            units.Add(new MeasuredUnit([.. memberIds], bounds));
        }
        return units;
    }

    /// <summary>The union of every branch box, measured before any movement.</summary>
    private static LayerBounds Union(IReadOnlyList<MeasuredUnit> units)
    {
        var bounds = LayerBounds.Empty;
        foreach (var unit in units) bounds = LayerBounds.Union(bounds, unit.Bounds);
        return bounds;
    }

    // ---- movement ----

    /// <summary>
    /// Shifts every layer of a branch by the same document-space delta, carrying a linked mask and an
    /// existing mask placement with it; an independent mask is pinned by capturing its placement first.
    /// A zero delta writes nothing, so an already-aligned layer does not create a redundant undo step.
    /// </summary>
    private static void Translate(ProjectSnapshot snapshot, Dictionary<Guid, ProjectLayerRecord> byId,
        MeasuredUnit unit, double deltaX, double deltaY)
    {
        if (Math.Abs(deltaX) < Epsilon && Math.Abs(deltaY) < Epsilon) return;
        foreach (var id in unit.MemberIds)
        {
            var layer = byId[id];
            var old = layer.Transform;
            var next = Copy(old);
            next.Origin = new PointD(old.Origin.X + deltaX, old.Origin.Y + deltaY);
            if (!next.IsValid || !TryAccompanyMask(snapshot, layer, old, next, new PointD(deltaX, deltaY)))
                throw Refused();
            layer.Transform = next;
        }
    }

    /// <summary>
    /// Places one branch in a cell: optionally scales every layer around the branch's combined center so
    /// the scaled box fits the cell, then centers that box in the cell. Rotation, flips and sampling are
    /// preserved, and a linked mask is carried through the same old-to-next placement.
    /// </summary>
    private static void PlaceInCell(ProjectSnapshot snapshot, Dictionary<Guid, ProjectLayerRecord> byId,
        MeasuredUnit unit, LayerBounds cell, bool scaleToFit)
    {
        double scale = 1;
        if (scaleToFit)
        {
            if (!double.IsFinite(unit.Bounds.Width) || !double.IsFinite(unit.Bounds.Height)
                || unit.Bounds.Width <= 0 || unit.Bounds.Height <= 0) throw Refused();
            scale = Math.Min(cell.Width / unit.Bounds.Width, cell.Height / unit.Bounds.Height);
            if (!double.IsFinite(scale) || scale <= 0) throw Refused();
        }
        foreach (var id in unit.MemberIds)
        {
            var layer = byId[id];
            var old = layer.Transform;
            var next = Copy(old);
            next.Size = new SizeD(old.Size.Width * scale, old.Size.Height * scale);
            next.Origin = new PointD(
                cell.CenterX + (old.Center.X - unit.Bounds.CenterX) * scale - next.Size.Width / 2,
                cell.CenterY + (old.Center.Y - unit.Bounds.CenterY) * scale - next.Size.Height / 2);
            if (next.Equals(old)) continue;
            if (!next.IsValid || !TryAccompanyMask(snapshot, layer, old, next, null))
                throw Refused();
            layer.Transform = next;
        }
    }

    /// <summary>
    /// Keeps a layer's mask coherent with a placement change. An independent mask is pinned at its current
    /// document placement, a linked mask placement follows through <see cref="LayerTransform.Following"/>,
    /// and a linked mask without a separate placement needs no write because it inherits the transform.
    /// </summary>
    private static bool TryAccompanyMask(ProjectSnapshot snapshot, ProjectLayerRecord layer,
        LayerTransform old, LayerTransform next, PointD? translation)
    {
        if (!snapshot.Masks.TryGetValue(layer.Id, out var mask) || (mask.Width <= 1 && mask.Height <= 1)) return true;
        if (layer.MaskLinked == false)
        {
            if (layer.MaskPlacement is null) layer.MaskPlacement = Copy(old);
            return layer.MaskPlacement.IsValid;
        }
        if (layer.MaskPlacement is not { } placement) return true;
        if (translation is { } delta)
        {
            var shifted = Copy(placement);
            shifted.Origin = new PointD(placement.Origin.X + delta.X, placement.Origin.Y + delta.Y);
            if (!shifted.IsValid) return false;
            layer.MaskPlacement = shifted;
            return true;
        }
        var followed = placement.Following(old, next);
        if (!followed.IsValid) return false;
        layer.MaskPlacement = followed;
        return true;
    }

    // ---- publication ----

    /// <summary>
    /// Runs one layout gesture on a detached draft and publishes it only when the whole gesture validates.
    /// A refused request throws inside the draft, which leaves the owner's snapshot and history untouched.
    /// </summary>
    private static bool TryCommit(EditorDocument doc, string operation, Action<EditorDocument> build)
    {
        try
        {
            return doc.PrepareAutomation(build, operation).Commit();
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or ProjectFormatException)
        {
            return false;
        }
    }

    /// <summary>The uniform exception that aborts a draft for a request the library refuses.</summary>
    private static InvalidOperationException Refused() =>
        new("The selected layers cannot be arranged with these settings.");

    /// <summary>An independent copy of a placement; transforms are small records, never shared for writing.</summary>
    private static LayerTransform Copy(LayerTransform source) => new()
    {
        Origin = source.Origin,
        Size = source.Size,
        Rotation = source.Rotation,
        FlipX = source.FlipX,
        FlipY = source.FlipY,
        Sampling = source.Sampling,
    };
}
