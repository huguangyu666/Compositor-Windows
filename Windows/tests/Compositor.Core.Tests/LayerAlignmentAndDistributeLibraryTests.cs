using Compositor.Core;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// The multi-layer geometry engine: all seven alignments against the canvas and against the selection's
/// own box, equal-center distribution on both axes with the extremes pinned, row-major grid arrangement
/// with and without uniform cell fitting, rotated layers measured by their visible bounds, a folder
/// moving as one branch, linked and independent masks, one undo step per gesture, and refusals that
/// leave the snapshot and the history untouched.
/// </summary>
public sealed class LayerAlignmentAndDistributeLibraryTests
{
    // A 1000 x 800 stage keeps every expected number exact at six decimals.
    private const int CanvasWidth = 1000, CanvasHeight = 800;

    // --- align: canvas ---

    [Theory]
    [InlineData("left")]
    [InlineData("center-x")]
    [InlineData("right")]
    [InlineData("top")]
    [InlineData("center-y")]
    [InlineData("bottom")]
    [InlineData("center")]
    public void EveryAlignmentPlacesTheLayerAgainstTheCanvas(string alignment)
    {
        var document = EditorDocument.Create(CanvasWidth, CanvasHeight);
        var layer = AddCard(document, 310, 220, 120, 80);
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);

        Assert.True(LayerAlignmentAndDistributeLibrary.AlignLayers(document, [layer.Id], alignment,
            relativeToCanvas: true, marginPx: 20));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        var box = Box(document, layer.Id);
        // The edge alignments inset by 20; the centered ones sit on the canvas center and ignore the margin.
        switch (alignment)
        {
            case "left":
                Close(20, box.Left);
                Close(220, box.Top);       // the other axis did not move
                break;
            case "center-x":
                Close(500, box.CenterX);
                Close(220, box.Top);
                break;
            case "right":
                Close(980, box.Right);
                Close(220, box.Top);
                break;
            case "top":
                Close(20, box.Top);
                Close(310, box.Left);
                break;
            case "center-y":
                Close(400, box.CenterY);
                Close(310, box.Left);
                break;
            case "bottom":
                Close(780, box.Bottom);
                Close(310, box.Left);
                break;
            default:
                Close(500, box.CenterX);
                Close(400, box.CenterY);
                break;
        }
        Close(120, box.Width);
        Close(80, box.Height);

        Assert.True(document.Undo());
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
    }

    // --- align: selection ---

    [Theory]
    [InlineData("left")]
    [InlineData("center-x")]
    [InlineData("right")]
    [InlineData("top")]
    [InlineData("center-y")]
    [InlineData("bottom")]
    [InlineData("center")]
    public void EveryAlignmentUsesTheSelectionBoxAndKeepsTheOtherAxis(string alignment)
    {
        var document = EditorDocument.Create(CanvasWidth, CanvasHeight);
        var first = AddCard(document, 100, 80, 120, 80);
        var second = AddCard(document, 400, 300, 60, 40);
        var third = AddCard(document, 700, 500, 200, 100);
        var ids = new[] { first.Id, second.Id, third.Id };
        var beforeBoxes = ids.Select(id => Box(document, id)).ToArray();
        // 100..900 horizontally and 80..600 vertically: the selection box the three branches share.
        Close(100, beforeBoxes.Min(box => box.Left));
        Close(900, beforeBoxes.Max(box => box.Right));
        Close(80, beforeBoxes.Min(box => box.Top));
        Close(600, beforeBoxes.Max(box => box.Bottom));
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);

        Assert.True(LayerAlignmentAndDistributeLibrary.AlignLayers(document, ids, alignment, relativeToCanvas: false));
        ProjectValidator.Validate(document.Snapshot.Manifest);
        var afterBoxes = ids.Select(id => Box(document, id)).ToArray();

        for (int index = 0; index < afterBoxes.Length; index++)
        {
            var box = afterBoxes[index];
            switch (alignment)
            {
                case "left":
                    Close(100, box.Left);
                    Close(beforeBoxes[index].Top, box.Top);
                    Close(beforeBoxes[index].Width, box.Width);
                    break;
                case "center-x":
                    Close(500, box.CenterX);
                    Close(beforeBoxes[index].Top, box.Top);
                    break;
                case "right":
                    Close(900, box.Right);
                    Close(beforeBoxes[index].Top, box.Top);
                    break;
                case "top":
                    Close(80, box.Top);
                    Close(beforeBoxes[index].Left, box.Left);
                    break;
                case "center-y":
                    Close(340, box.CenterY);
                    Close(beforeBoxes[index].Left, box.Left);
                    break;
                case "bottom":
                    Close(600, box.Bottom);
                    Close(beforeBoxes[index].Left, box.Left);
                    break;
                default:
                    Close(500, box.CenterX);
                    Close(340, box.CenterY);
                    break;
            }
        }

        Assert.True(document.Undo());
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
    }

    // --- distribute ---

    [Fact]
    public void HorizontalDistributionPinsTheSpatialExtremesAndEqualizesTheMiddleCenters()
    {
        var document = EditorDocument.Create(CanvasWidth, CanvasHeight);
        var left = AddCard(document, 60, 100, 40, 40);     // center 80
        var second = AddCard(document, 260, 200, 100, 40); // center 310
        var third = AddCard(document, 500, 300, 60, 40);   // center 530
        var right = AddCard(document, 840, 400, 80, 40);   // center 880
        // The caller's order is deliberately out of spatial order: distribution follows the centers.
        var ids = new[] { third.Id, left.Id, right.Id, second.Id };
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);
        double leftOrigin = Layer(document, left.Id).Transform.Origin.X;
        double rightOrigin = Layer(document, right.Id).Transform.Origin.X;

        Assert.True(LayerAlignmentAndDistributeLibrary.DistributeLayers(document, ids, horizontal: true));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        // 80 and 880 are pinned; the two middles land on 80 + 800/3 and 80 + 2 * 800/3.
        double step = (880 - 80) / 3.0;
        Close(leftOrigin, Layer(document, left.Id).Transform.Origin.X);
        Close(80 + step, Box(document, second.Id).CenterX);
        Close(80 + 2 * step, Box(document, third.Id).CenterX);
        Close(rightOrigin, Layer(document, right.Id).Transform.Origin.X);
        Close(leftOrigin + 20, Box(document, left.Id).CenterX);
        Close(rightOrigin + 40, Box(document, right.Id).CenterX);
        // Sizes and the other axis are untouched.
        Close(100, Layer(document, second.Id).Transform.Size.Width);
        Close(200, Layer(document, second.Id).Transform.Origin.Y);

        Assert.True(document.Undo());
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
    }

    [Fact]
    public void VerticalDistributionPinsTheSpatialExtremesAndEqualizesTheMiddleCenters()
    {
        var document = EditorDocument.Create(CanvasWidth, CanvasHeight);
        var first = AddCard(document, 100, 80, 100, 40);    // center 100
        var second = AddCard(document, 200, 200, 100, 60);  // center 230
        var third = AddCard(document, 300, 400, 100, 80);   // center 440
        var last = AddCard(document, 400, 600, 100, 100);   // center 650
        var ids = new[] { first.Id, second.Id, third.Id, last.Id };
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);

        Assert.True(LayerAlignmentAndDistributeLibrary.DistributeLayers(document, ids, horizontal: false));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        double step = (650 - 100) / 3.0;
        Close(80, Layer(document, first.Id).Transform.Origin.Y);
        Close(100 + step, Box(document, second.Id).CenterY);
        Close(100 + 2 * step, Box(document, third.Id).CenterY);
        Close(600, Layer(document, last.Id).Transform.Origin.Y);
        // The other axis stays exactly where each card was.
        Close(200, Layer(document, second.Id).Transform.Origin.X);
        Close(300, Layer(document, third.Id).Transform.Origin.X);

        Assert.True(document.Undo());
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
    }

    // --- grid ---

    [Fact]
    public void GridArrangementFillsCellsRowMajorAndScalesEachBranchToFit()
    {
        var document = EditorDocument.Create(CanvasWidth, CanvasHeight);
        var cards = new[]
        {
            AddCard(document, 0, 0, 120, 80),
            AddCard(document, 200, 100, 100, 100),
            AddCard(document, 500, 200, 200, 50, rotation: 30),
            AddCard(document, 700, 300, 80, 120),
            AddCard(document, 900, 500, 40, 40),
        };
        var ids = cards.Select(card => card.Id).ToArray();
        var beforeBoxes = ids.Select(id => Box(document, id)).ToArray();
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);

        const int columns = 3, rows = 2;
        const double padding = 40, gutter = 20;
        Assert.True(LayerAlignmentAndDistributeLibrary.ArrangeLayersInGrid(document, ids, columns, padding, gutter,
            scaleToFitCells: true));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        double cellWidth = (CanvasWidth - 2 * padding - (columns - 1) * gutter) / columns;
        double cellHeight = (CanvasHeight - 2 * padding - (rows - 1) * gutter) / rows;
        for (int index = 0; index < ids.Length; index++)
        {
            int row = index / columns, column = index % columns;
            double cellCenterX = padding + column * (cellWidth + gutter) + cellWidth / 2;
            double cellCenterY = padding + row * (cellHeight + gutter) + cellHeight / 2;
            var box = Box(document, ids[index]);

            Close(cellCenterX, box.CenterX);
            Close(cellCenterY, box.CenterY);
            // Uniform fit: one dimension exactly fills the cell and the other is contained by it.
            Assert.True(box.Width <= cellWidth + 1e-6, $"card {index} is wider than its cell");
            Assert.True(box.Height <= cellHeight + 1e-6, $"card {index} is taller than its cell");
            Assert.True(Math.Abs(box.Width - cellWidth) < 1e-6 || Math.Abs(box.Height - cellHeight) < 1e-6,
                $"card {index} does not touch a cell edge");
            // Scaling is uniform, so the visible aspect ratio survives rotation and fitting.
            Close(beforeBoxes[index].Width / beforeBoxes[index].Height, box.Width / box.Height);
        }

        Assert.True(document.Undo());
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
    }

    [Fact]
    public void GridArrangementWithoutFittingKeepsSizesAndOnlyCentersEachBranch()
    {
        var document = EditorDocument.Create(CanvasWidth, CanvasHeight);
        var cards = new[]
        {
            AddCard(document, 0, 0, 120, 80),
            AddCard(document, 200, 100, 100, 100),
            AddCard(document, 500, 200, 200, 50),
            AddCard(document, 700, 300, 80, 120),
        };
        // Reversed order proves the grid reads the caller's order, not the manifest's bottom-to-top stack.
        var ids = Enumerable.Reverse(cards).Select(card => card.Id).ToArray();
        var sizes = ids.Select(id => Layer(document, id).Transform.Size).ToArray();
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);

        const int columns = 2, rows = 2;
        const double padding = 32, gutter = 16;
        Assert.True(LayerAlignmentAndDistributeLibrary.ArrangeLayersInGrid(document, ids, columns, padding, gutter,
            scaleToFitCells: false));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        double cellWidth = (CanvasWidth - 2 * padding - (columns - 1) * gutter) / columns;
        double cellHeight = (CanvasHeight - 2 * padding - (rows - 1) * gutter) / rows;
        for (int index = 0; index < ids.Length; index++)
        {
            int row = index / columns, column = index % columns;
            double cellCenterX = padding + column * (cellWidth + gutter) + cellWidth / 2;
            double cellCenterY = padding + row * (cellHeight + gutter) + cellHeight / 2;
            var layer = Layer(document, ids[index]);
            Assert.Equal(sizes[index], layer.Transform.Size);
            Close(cellCenterX, layer.Transform.Center.X);
            Close(cellCenterY, layer.Transform.Center.Y);
            Close(cellCenterX - sizes[index].Width / 2, layer.Transform.Origin.X);
        }

        Assert.True(document.Undo());
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
    }

    [Fact]
    public void GridMayDeclareMoreColumnsThanBranchesAndFillsTheRowFromTheLeft()
    {
        var document = EditorDocument.Create(CanvasWidth, CanvasHeight);
        var first = AddCard(document, 300, 300, 100, 50);
        var second = AddCard(document, 300, 300, 100, 50);
        var ids = new[] { first.Id, second.Id };
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);

        const int columns = 4;
        const double padding = 20, gutter = 10;
        Assert.True(LayerAlignmentAndDistributeLibrary.ArrangeLayersInGrid(document, ids, columns, padding, gutter,
            scaleToFitCells: false));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        double cellWidth = (CanvasWidth - 2 * padding - (columns - 1) * gutter) / columns;
        double centerY = CanvasHeight / 2;
        Close(padding + cellWidth / 2, Box(document, first.Id).CenterX);
        Close(padding + cellWidth + gutter + cellWidth / 2, Box(document, second.Id).CenterX);
        Close(centerY, Box(document, first.Id).CenterY);
        Close(centerY, Box(document, second.Id).CenterY);

        Assert.True(document.Undo());
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
    }

    // --- rotation, hierarchy, masks ---

    [Fact]
    public void ARotatedLayerIsAlignedByItsVisibleBounds()
    {
        var document = EditorDocument.Create(CanvasWidth, CanvasHeight);
        var layer = AddCard(document, 500, 300, 200, 40);
        layer.Transform.Rotation = 90;
        var beforeBox = Box(document, layer.Id);
        Close(40, beforeBox.Width);
        Close(200, beforeBox.Height);
        Close(580, beforeBox.Left);

        Assert.True(LayerAlignmentAndDistributeLibrary.AlignLayers(document, [layer.Id], "left",
            relativeToCanvas: true, marginPx: 10));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        var afterBox = Box(document, layer.Id);
        Close(10, afterBox.Left);
        Close(30, afterBox.CenterX); // a 40-pixel-wide visible box against the left edge
        Close(200, afterBox.Height);
        // The placement keeps its size and angle; only the position changed.
        Assert.Equal(new SizeD(200, 40), Layer(document, layer.Id).Transform.Size);
        Close(90, Layer(document, layer.Id).Transform.Rotation);

        Assert.True(document.Undo());
        Close(beforeBox.Left, Box(document, layer.Id).Left);
    }

    [Fact]
    public void SelectingAFolderAlignsAndMovesItsWholeSubtree()
    {
        var document = EditorDocument.Create(CanvasWidth, CanvasHeight);
        var first = AddCard(document, 100, 100, 100, 50);
        var second = AddCard(document, 300, 200, 100, 50);
        var folder = document.GroupLayers([first.Id, second.Id]);
        Assert.NotNull(folder);
        ProjectValidator.Validate(document.Snapshot.Manifest);
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);
        double folderOrigin = Layer(document, folder!.Id).Transform.Origin.X;

        Assert.True(LayerAlignmentAndDistributeLibrary.AlignLayers(document, [folder.Id], "left",
            relativeToCanvas: true, marginPx: 50));
        ProjectValidator.Validate(document.Snapshot.Manifest);

        // The subtree's visible bounds start at 100, so everything moves by -50 as one branch.
        Close(50, Layer(document, first.Id).Transform.Origin.X);
        Close(250, Layer(document, second.Id).Transform.Origin.X);
        Close(folderOrigin - 50, Layer(document, folder.Id).Transform.Origin.X);
        Close(100, Layer(document, first.Id).Transform.Origin.Y); // no vertical drift

        Assert.True(document.Undo());
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
    }

    [Fact]
    public void LinkedMaskPlacementsFollowAndIndependentMasksStayInDocumentSpace()
    {
        var document = EditorDocument.Create(CanvasWidth, CanvasHeight);
        var layer = AddCard(document, 100, 200, 100, 50);
        Assert.True(document.ReplaceLayerMask(layer.Id, new MaskSurface(100, 50)));
        var record = Layer(document, layer.Id);
        record.MaskLinked = true;
        record.MaskPlacement = new LayerTransform { Origin = new PointD(100, 200), Size = new SizeD(100, 50) };

        Assert.True(LayerAlignmentAndDistributeLibrary.AlignLayers(document, [layer.Id], "left"));
        ProjectValidator.Validate(document.Snapshot.Manifest);
        record = Layer(document, layer.Id);
        Close(0, record.Transform.Origin.X);
        // The linked mask moved by the same -100 delta.
        Assert.NotNull(record.MaskPlacement);
        Close(0, record.MaskPlacement!.Origin.X);

        Assert.True(document.Undo());
        record = Layer(document, layer.Id);
        record.MaskLinked = false;
        record.MaskPlacement = null;
        Assert.True(LayerAlignmentAndDistributeLibrary.AlignLayers(document, [layer.Id], "left"));
        ProjectValidator.Validate(document.Snapshot.Manifest);
        record = Layer(document, layer.Id);
        Close(0, record.Transform.Origin.X);
        // The independent mask was pinned where it was before the layer moved.
        Assert.NotNull(record.MaskPlacement);
        Close(100, record.MaskPlacement!.Origin.X);
        Close(200, record.MaskPlacement.Origin.Y);
    }

    // --- refused requests ---

    [Fact]
    public void MalformedRequestsAreRefusedWithoutWritingOrPushingHistory()
    {
        var document = EditorDocument.Create(CanvasWidth, CanvasHeight);
        var first = AddCard(document, 100, 100, 100, 80);
        var second = AddCard(document, 300, 200, 120, 60);
        var third = AddCard(document, 500, 400, 40, 40);
        var ids = new[] { first.Id, second.Id };
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);
        int layerCount = document.LayerCount;

        Assert.Throws<ArgumentNullException>(() =>
            LayerAlignmentAndDistributeLibrary.AlignLayers(null!, ids, "left"));
        Assert.False(LayerAlignmentAndDistributeLibrary.AlignLayers(document, null!, "left"));
        Assert.False(LayerAlignmentAndDistributeLibrary.AlignLayers(document, [], "left"));
        Assert.False(LayerAlignmentAndDistributeLibrary.AlignLayers(document, [Guid.Empty], "left"));
        Assert.False(LayerAlignmentAndDistributeLibrary.AlignLayers(document, [Guid.NewGuid()], "left"));
        Assert.False(LayerAlignmentAndDistributeLibrary.AlignLayers(document, [first.Id, first.Id], "left"));
        Assert.False(LayerAlignmentAndDistributeLibrary.AlignLayers(document, [first.Id, second.Id], "diagonal"));
        Assert.False(LayerAlignmentAndDistributeLibrary.AlignLayers(document, [first.Id], "left", marginPx: -1));
        Assert.False(LayerAlignmentAndDistributeLibrary.AlignLayers(document, [first.Id], "left", marginPx: double.NaN));
        Assert.False(LayerAlignmentAndDistributeLibrary.AlignLayers(document, [first.Id], "left", marginPx: double.PositiveInfinity));
        Assert.False(LayerAlignmentAndDistributeLibrary.AlignLayers(document, [first.Id], "left", marginPx: CanvasWidth));
        Assert.False(LayerAlignmentAndDistributeLibrary.AlignLayers(document, [first.Id], "top", marginPx: CanvasHeight));
        Assert.False(LayerAlignmentAndDistributeLibrary.DistributeLayers(document, [first.Id]));
        Assert.False(LayerAlignmentAndDistributeLibrary.DistributeLayers(document, ids));
        Assert.False(LayerAlignmentAndDistributeLibrary.ArrangeLayersInGrid(document, ids, 0));
        Assert.False(LayerAlignmentAndDistributeLibrary.ArrangeLayersInGrid(document, ids,
            LayerAlignmentAndDistributeLibrary.MaxColumns + 1));
        Assert.False(LayerAlignmentAndDistributeLibrary.ArrangeLayersInGrid(document, ids, 2, paddingPx: -1));
        Assert.False(LayerAlignmentAndDistributeLibrary.ArrangeLayersInGrid(document, ids, 2, paddingPx: double.NaN));
        Assert.False(LayerAlignmentAndDistributeLibrary.ArrangeLayersInGrid(document, ids, 2, paddingPx: 500));
        Assert.False(LayerAlignmentAndDistributeLibrary.ArrangeLayersInGrid(document, ids, 2, gutterPx: -1));
        Assert.False(LayerAlignmentAndDistributeLibrary.ArrangeLayersInGrid(document, ids, 2, gutterPx: 10_000));

        // A position-locked branch refuses every gesture.
        Assert.True(document.SetLayerLocks(first.Id, LayerLocks.Position));
        Assert.False(LayerAlignmentAndDistributeLibrary.AlignLayers(document, ids, "left"));
        Assert.False(LayerAlignmentAndDistributeLibrary.DistributeLayers(document, [first.Id, second.Id, third.Id]));
        Assert.False(LayerAlignmentAndDistributeLibrary.ArrangeLayersInGrid(document, ids, 2));
        Assert.True(document.SetLayerLocks(first.Id, LayerLocks.None));

        // None of the refusals wrote a transform, moved a layer or pushed an undo step.
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
        Assert.True(document.Undo());
        Assert.Equal(layerCount - 1, document.LayerCount);
    }

    [Fact]
    public void AnAlreadyAlignedLayerSucceedsWithoutPushingASecondHistoryStep()
    {
        var document = EditorDocument.Create(CanvasWidth, CanvasHeight);
        var layer = AddCard(document, 0, 200, 100, 50);
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);

        Assert.True(LayerAlignmentAndDistributeLibrary.AlignLayers(document, [layer.Id], "left"));
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));

        // The single Undo still reverses the import, so the no-op layout did not claim a step of its own.
        Assert.True(document.Undo());
        Assert.DoesNotContain(document.Snapshot.Manifest.Layers, candidate => candidate.Id == layer.Id);
    }

    // --- naming ---

    [Fact]
    public void AlignmentNamesAndParsingCoverEveryAdvertisedSpelling()
    {
        Assert.Equal(7, LayerAlignmentAndDistributeLibrary.AlignmentNames.Count);
        Assert.Equal(
            ["left", "center-x", "right", "top", "center-y", "bottom", "center"],
            LayerAlignmentAndDistributeLibrary.AlignmentNames);

        foreach (var name in LayerAlignmentAndDistributeLibrary.AlignmentNames)
        {
            Assert.True(LayerAlignmentAndDistributeLibrary.TryParseAlignment(name, out var parsed));
            Assert.Equal(name, LayerAlignmentAndDistributeLibrary.Name(parsed));
        }

        Assert.True(LayerAlignmentAndDistributeLibrary.TryParseAlignment("CenterX", out var centerX));
        Assert.Equal(LayerAlignment.CenterX, centerX);
        Assert.True(LayerAlignmentAndDistributeLibrary.TryParseAlignment(" center_y ", out var centerY));
        Assert.Equal(LayerAlignment.CenterY, centerY);
        Assert.True(LayerAlignmentAndDistributeLibrary.TryParseAlignment("BOTH", out var both));
        Assert.Equal(LayerAlignment.Center, both);
        Assert.False(LayerAlignmentAndDistributeLibrary.TryParseAlignment(null, out _));
        Assert.False(LayerAlignmentAndDistributeLibrary.TryParseAlignment("", out _));
        Assert.False(LayerAlignmentAndDistributeLibrary.TryParseAlignment("diagonal", out _));
    }

    // --- fixtures ---

    private static Surface Opaque(int width, int height)
    {
        var image = new Surface(width, height);
        Array.Fill(image.Pixels, (byte)255);
        return image;
    }

    private static ProjectLayerRecord AddCard(EditorDocument document, double x, double y, int width, int height,
        double rotation = 0)
    {
        var layer = document.ImportImage(Opaque(width, height), "Card");
        layer.Transform.Origin = new PointD(x, y);
        layer.Transform.Rotation = rotation;
        return layer;
    }

    private static ProjectLayerRecord Layer(EditorDocument document, Guid layerId) =>
        document.Snapshot.Manifest.Layers.Single(layer => layer.Id == layerId);

    /// <summary>Six-decimal document geometry: exact at layout scale, immune to transform round-off.</summary>
    private static void Close(double expected, double actual) => Assert.Equal(expected, actual, 6);

    /// <summary>The rotated bounds of a layer, computed independently of the library under test.</summary>
    private static LayerBounds Box(EditorDocument document, Guid layerId)
    {
        var transform = Layer(document, layerId).Transform;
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
