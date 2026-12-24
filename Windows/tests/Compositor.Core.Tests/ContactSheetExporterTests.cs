using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// The contact sheet exporter, measured on its own output: the sheet is exactly the grid it
/// advertises and is fully opaque, every sampled frame lands on its own cell with a picture that
/// differs from its neighbors, the badge stamps the frame in the cell's top-left corner and nowhere
/// else, the PNG it writes decodes back to the same pixels, and the frame sequence is one decodable
/// file per timeline frame. Every refusal is checked before anything reaches the disk.
/// </summary>
public sealed class ContactSheetExporterTests : IDisposable
{
    // Next to the test assembly: a sandboxed or read-only %TEMP% must not decide whether PNG export
    // can be tested, and the folder is still unique per test instance.
    private readonly string root = Path.Combine(AppContext.BaseDirectory, "contact-sheet-tests", "中文 输出 目录", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
            string? parent = Path.GetDirectoryName(root);
            if (parent is not null && Directory.Exists(parent) && !Directory.EnumerateFileSystemEntries(parent).Any())
                Directory.Delete(parent, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>
    /// A dark canvas with one bright marker that travels across it, so every frame of the timeline
    /// is visibly different from every other frame: the marker starts a fifth of the way in and
    /// ends four fifths of the way across its own clip.
    /// </summary>
    private static EditorDocument Scene(int width = 64, int height = 36, int durationFrames = 24, int framesPerSecond = 24)
    {
        var scene = EditorDocument.Create(width, height);
        Assert.True(scene.ReplaceLayerImage(scene.Snapshot.Manifest.Layers[0].Id, Solid(width, height, 20, 24, 32)));
        Assert.True(scene.SetAnimationSettings(durationFrames, framesPerSecond, loop: false));
        var marker = scene.ImportImage(Solid(Math.Max(2, width / 4), Math.Max(2, height / 2), 240, 200, 40), "Marker");
        Assert.True(scene.SetAnimationClip(marker.Id, 0, durationFrames));
        Assert.True(scene.SetAnimationKeys(marker.Id, 0, new Dictionary<AnimationProperty, double>
        {
            [AnimationProperty.PositionX] = Math.Round(width * .2, MidpointRounding.AwayFromZero),
        }));
        Assert.True(scene.SetAnimationKeys(marker.Id, durationFrames - 1, new Dictionary<AnimationProperty, double>
        {
            [AnimationProperty.PositionX] = Math.Round(width * .8, MidpointRounding.AwayFromZero),
        }));
        return scene;
    }

    /// <summary>A horizontal strip of shots, each its own clip, over a still background.</summary>
    private static EditorDocument Shots(int shotCount, int shotFrames)
    {
        var scene = EditorDocument.Create(64, 36);
        Assert.True(scene.SetAnimationSettings(shotCount * shotFrames, 24, loop: false));
        for (int shot = 0; shot < shotCount; shot++)
        {
            var layer = scene.ImportImage(Solid(8, 8, (byte)(40 + shot * 40), (byte)(200 - shot * 30), 90), $"Shot {shot}");
            Assert.True(scene.SetAnimationClip(layer.Id, shot * shotFrames, (shot + 1) * shotFrames));
            Assert.True(scene.SetAnimationKeys(layer.Id, shot * shotFrames, new Dictionary<AnimationProperty, double>
            {
                [AnimationProperty.Opacity] = 1,
            }));
        }
        return scene;
    }

    private static Surface Solid(int width, int height, byte red, byte green, byte blue)
    {
        var surface = new Surface(width, height);
        for (int y = 0; y < height; y++)
        {
            int row = y * surface.Stride;
            for (int x = 0; x < width; x++)
            {
                int at = row + x * 4;
                surface.Pixels[at] = red;
                surface.Pixels[at + 1] = green;
                surface.Pixels[at + 2] = blue;
                surface.Pixels[at + 3] = 255;
            }
        }
        return surface;
    }

    private static int CellX(int index, ContactSheetOptions options) => index % options.Columns * options.CellWidth;

    private static int CellY(int index, ContactSheetOptions options) => index / options.Columns * options.CellHeight;

    /// <summary>One cell's pixels, packed at the cell's own width.</summary>
    private static byte[] Cell(Surface sheet, int index, ContactSheetOptions options) =>
        sheet.Crop(CellX(index, options), CellY(index, options), options.CellWidth, options.CellHeight).Pixels;

    private static void AssertBlackPixels(byte[] pixels)
    {
        for (int at = 0; at < pixels.Length; at += 4)
        {
            if (pixels[at] == 0 && pixels[at + 1] == 0 && pixels[at + 2] == 0 && pixels[at + 3] == 255) continue;
            Assert.Fail($"Pixel {at / 4} of the cell is ({pixels[at]}, {pixels[at + 1]}, {pixels[at + 2]}, {pixels[at + 3]}) "
                + "instead of opaque black: an unsampled cell or a matte band must stay black.");
        }
    }

    private sealed class Recorder : IProgress<ContactSheetProgress>
    {
        private readonly List<ContactSheetProgress> reports = [];
        public IReadOnlyList<ContactSheetProgress> Reports { get { lock (reports) return [.. reports]; } }
        public void Report(ContactSheetProgress value) { lock (reports) reports.Add(value); }
    }

    [Fact]
    public void DefaultsDescribeTheReviewSheetTheToolIsBuiltAround()
    {
        var options = new ContactSheetOptions();
        Assert.Equal(4, options.Columns);
        Assert.Equal(3, options.Rows);
        Assert.Equal(320, options.CellWidth);
        Assert.Equal(180, options.CellHeight);
        Assert.Null(options.SampleCount);
        Assert.Equal(12, options.EffectiveSampleCount);
        Assert.True(options.StampFrameBadge);
        Assert.Equal(ContactSheetSampleMode.Even, options.SampleMode);
        Assert.Equal(1280, options.SheetWidth);
        Assert.Equal(540, options.SheetHeight);

        // The sample count follows the grid unless it is pinned, which is why it defaults to null
        // rather than to a number frozen at 4 × 3.
        var wide = new ContactSheetOptions { Columns = 2, Rows = 2 };
        Assert.Equal(4, wide.EffectiveSampleCount);
        Assert.Equal(3, (wide with { SampleCount = 3 }).EffectiveSampleCount);
    }

    [Theory]
    [InlineData(4, 3, 320, 180)]
    [InlineData(2, 2, 64, 36)]
    [InlineData(1, 1, 200, 120)]
    [InlineData(3, 5, 48, 64)]
    [InlineData(5, 1, 8, 8)]
    public void SheetIsExactlyTheGridItAdvertisesAndIsFullyOpaque(int columns, int rows, int cellWidth, int cellHeight)
    {
        var options = new ContactSheetOptions { Columns = columns, Rows = rows, CellWidth = cellWidth, CellHeight = cellHeight };
        var sheet = ContactSheetExporter.RenderContactSheet(Scene().Snapshot, options);

        Assert.Equal(columns * cellWidth, sheet.Width);
        Assert.Equal(rows * cellHeight, sheet.Height);
        Assert.Equal(sheet.Width * 4, sheet.Stride);
        Assert.Equal((long)sheet.Width * sheet.Height * 4, sheet.Pixels.Length);

        bool opaque = true;
        for (int at = 3; at < sheet.Pixels.Length && opaque; at += 4) opaque = sheet.Pixels[at] == 255;
        Assert.True(opaque, "A review sheet is a picture: every pixel it holds must be opaque.");
    }

    [Fact]
    public void EvenSamplesStartAtTheHeadAndEndOnTheLastFrame()
    {
        var scene = Scene();
        Assert.Equal([0, 5, 9, 14, 18, 23], ContactSheetExporter.SampleFrames(scene.Snapshot, new ContactSheetOptions { Columns = 3, Rows = 2 }));
        Assert.Equal([0], ContactSheetExporter.SampleFrames(scene.Snapshot, new ContactSheetOptions { Columns = 1, Rows = 1 }));
        Assert.Equal([0, 23], ContactSheetExporter.SampleFrames(scene.Snapshot, new ContactSheetOptions { Columns = 2, Rows = 1 }));
        Assert.All(ContactSheetExporter.SampleFrames(scene.Snapshot), frame => Assert.InRange(frame, 0, 23));

        // A timeline of one frame cannot go anywhere else, and it must not sample past the end.
        var still = EditorDocument.Create(16, 16);
        Assert.True(still.SetAnimationSettings(1, 24, loop: false));
        Assert.Equal([0, 0, 0, 0], ContactSheetExporter.SampleFrames(still.Snapshot, new ContactSheetOptions { Columns = 2, Rows = 2 }));
    }

    [Fact]
    public void EveryCellShowsItsOwnFrameOfTheAnimation()
    {
        var options = new ContactSheetOptions { Columns = 3, Rows = 2, CellWidth = 96, CellHeight = 54, StampFrameBadge = false };
        var sheet = ContactSheetExporter.RenderContactSheet(Scene().Snapshot, options);
        var cells = Enumerable.Range(0, 6).Select(index => Cell(sheet, index, options)).ToArray();

        for (int left = 0; left < cells.Length; left++)
        {
            for (int right = left + 1; right < cells.Length; right++)
            {
                if (!cells[left].SequenceEqual(cells[right])) continue;
                Assert.Fail($"Cells {left} and {right} are pixel for pixel the same, so the sheet cannot be used "
                    + "to check that the animation moved between those two frames.");
            }
        }

        // A sheet of one picture repeated would also pass the pairwise check: prove it has content.
        Assert.Contains(cells[0], value => value != 0);
    }

    [Fact]
    public void BadgeStampsTheFrameNumberInTheCornerAndLeavesTheRestAlone()
    {
        var options = new ContactSheetOptions { Columns = 1, Rows = 1, CellWidth = 320, CellHeight = 180 };
        var scene = Scene();
        var stamped = ContactSheetExporter.RenderContactSheet(scene.Snapshot, options);
        var plain = ContactSheetExporter.RenderContactSheet(scene.Snapshot, options with { StampFrameBadge = false });
        Assert.NotEqual(plain.Pixels, stamped.Pixels);

        // The badge is a plate in the top-left corner: the whole right half and the bottom third
        // have to be untouched, so a reviewer's picture is never covered by its own label.
        int changes = 0, outside = 0;
        for (int y = 0; y < 180; y++)
        {
            for (int x = 0; x < 320; x++)
            {
                int at = y * stamped.Stride + x * 4;
                bool differs = !stamped.Pixels.AsSpan(at, 4).SequenceEqual(plain.Pixels.AsSpan(at, 4));
                if (!differs) continue;
                changes++;
                if (x > 160 || y > 60) outside++;
            }
        }
        Assert.True(changes > 0, "The badge stamped nothing at all.");
        Assert.Equal(0, outside);
    }

    [Fact]
    public void FrameKeepsItsAspectRatioAndIsCenteredInItsCell()
    {
        // A 64 × 36 canvas in a square cell: the picture keeps its shape and gets equal black bands.
        var options = new ContactSheetOptions { Columns = 1, Rows = 1, CellWidth = 64, CellHeight = 64, StampFrameBadge = false };
        var sheet = ContactSheetExporter.RenderContactSheet(Scene(durationFrames: 4).Snapshot, options);

        for (int y = 0; y < 14; y++) AssertBlackPixels(sheet.Crop(0, y, 64, 1).Pixels);
        for (int y = 50; y < 64; y++) AssertBlackPixels(sheet.Crop(0, y, 64, 1).Pixels);

        // The content band is the document itself, one source pixel per cell pixel.
        int middle = 32 * sheet.Stride + 0 * 4;
        Assert.Equal((20, 24, 32), (sheet.Pixels[middle], sheet.Pixels[middle + 1], sheet.Pixels[middle + 2]));
    }

    [Fact]
    public void SmallerSampleCountLeavesTheRemainingCellsBlack()
    {
        var options = new ContactSheetOptions { Columns = 4, Rows = 3, SampleCount = 5, CellWidth = 64, CellHeight = 36, StampFrameBadge = false };
        var scene = Scene();
        var sheet = ContactSheetExporter.RenderContactSheet(scene.Snapshot, options);

        Assert.Equal(5, ContactSheetExporter.SampleFrames(scene.Snapshot, options).Count);
        for (int index = 5; index < 12; index++) AssertBlackPixels(Cell(sheet, index, options));
    }

    [Fact]
    public void CutSamplesFollowTheShotHeadsAndNeverCropTheLastShot()
    {
        var shots = Shots(3, 20);
        var options = new ContactSheetOptions { Columns = 4, Rows = 1, CellWidth = 64, CellHeight = 36, SampleMode = ContactSheetSampleMode.CutFrames };
        Assert.Equal([0, 20, 40], ContactSheetExporter.SampleFrames(shots.Snapshot, options));

        // Three shots in a four-cell strip: the empty cell stays black instead of repeating a shot.
        var sheet = ContactSheetExporter.RenderContactSheet(shots.Snapshot, options);
        AssertBlackPixels(Cell(sheet, 3, options));

        // More shots than cells thins the shot list; the last shot is always on the sheet.
        var many = new ContactSheetOptions { Columns = 2, Rows = 1, CellWidth = 64, CellHeight = 36, SampleMode = ContactSheetSampleMode.CutFrames };
        Assert.Equal([0, 48], ContactSheetExporter.SampleFrames(Shots(5, 12).Snapshot, many));

        // One cell showing five shots is the tightest fit there is: no division by an empty span.
        var single = new ContactSheetOptions { Columns = 1, Rows = 1, CellWidth = 64, CellHeight = 36, SampleMode = ContactSheetSampleMode.CutFrames };
        Assert.Equal([0], ContactSheetExporter.SampleFrames(Shots(5, 12).Snapshot, single));

        // With no clips there is nothing to cut to, so the grid falls back to even samples.
        var unclipped = EditorDocument.Create(16, 16);
        Assert.True(unclipped.SetAnimationSettings(10, 24, loop: false));
        Assert.Equal([0, 9], ContactSheetExporter.SampleFrames(unclipped.Snapshot, new ContactSheetOptions { Columns = 2, Rows = 1, SampleMode = ContactSheetSampleMode.CutFrames }));
    }

    [Fact]
    public async Task SheetPngLandsOnDiskAndDecodesBackToTheSamePixels()
    {
        var scene = Scene();
        var options = new ContactSheetOptions { Columns = 2, Rows = 1, CellWidth = 96, CellHeight = 54 };
        string path = Path.Combine(root, "nested", "review sheet.png");
        string written = await ContactSheetExporter.ExportContactSheetPngAsync(scene.Snapshot, path, options);

        Assert.Equal(Path.GetFullPath(path), written);
        Assert.True(File.Exists(written), $"no sheet at {written}");
        byte[] png = await File.ReadAllBytesAsync(written);
        Assert.True(PngHeader.TryRead(png, out var header), "the exported file is not a PNG");
        Assert.Equal((192, 54), (header.Width, header.Height));
        Assert.Equal(8, header.BitDepth);
        Assert.Contains(header.ColorType, new[] { PngHeader.ColorTypeRgb, PngHeader.ColorTypeRgba });

        var decoded = TinyPng.Decode(png);
        Assert.Equal((192, 54), (decoded.Width, decoded.Height));
        Assert.All(Enumerable.Range(0, decoded.Width * decoded.Height), pixel => Assert.Equal(255, decoded.Rgba[pixel * 4 + 3]));
        Assert.Equal(ContactSheetExporter.RenderContactSheet(scene.Snapshot, options).Pixels, (await WicImaging.DecodeSurfaceAsync(png)).Pixels);

        // One file, no temporary sibling: the sheet is renamed into place rather than written in the open.
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(written)!));

        // Exporting the same sheet again replaces the file instead of failing on it.
        Assert.Equal(written, await ContactSheetExporter.ExportContactSheetPngAsync(scene.Snapshot, path, options));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(written)!));
    }

    [Fact]
    public async Task SequenceWritesOneDecodableFramePerTimelineFrame()
    {
        var scene = Scene(durationFrames: 6);
        string folder = Path.GetFullPath(Path.Combine(root, "frames"));
        var recorder = new Recorder();
        var paths = await ContactSheetExporter.ExportPngSequenceAsync(scene.Snapshot, folder, 1, 4, progress: recorder);

        Assert.Equal(
            [Path.Combine(folder, "frame_000001.png"), Path.Combine(folder, "frame_000002.png"), Path.Combine(folder, "frame_000003.png")],
            paths);
        Assert.Equal("frame_000001.png", ContactSheetExporter.SequenceFileName(1));
        Assert.Equal(Path.Combine(folder, "frame_000003.png"), ContactSheetExporter.SequencePath(folder, 3));
        Assert.Equal(3, paths.Count);

        var frames = new List<byte[]>();
        foreach (string path in paths)
        {
            byte[] png = await File.ReadAllBytesAsync(path);
            Assert.True(PngHeader.TryRead(png, out var header), $"{path} is not a PNG");
            Assert.Equal((64, 36), (header.Width, header.Height));
            frames.Add(TinyPng.Decode(png).Rgba);
        }
        Assert.NotEqual(frames[0], frames[2]);
        Assert.Equal(paths.Count, Directory.GetFiles(folder, "frame_*.png").Length);

        Assert.Equal(ContactSheetExporter.StageCompleted, recorder.Reports[^1].Stage);
        Assert.Equal(3, recorder.Reports[^1].FramesCompleted);
        Assert.Equal(3, recorder.Reports[^1].TotalFrames);
        Assert.Equal(1d, recorder.Reports[^1].Fraction);

        // maxSide writes a review proxy with the document's aspect ratio, not a stretched one.
        var proxy = await ContactSheetExporter.ExportPngSequenceAsync(scene.Snapshot, Path.Combine(root, "proxy"), 0, 1, maxSide: 32);
        Assert.Single(proxy);
        Assert.True(PngHeader.TryRead(await File.ReadAllBytesAsync(proxy[0]), out var proxyHeader));
        Assert.Equal((32, 18), (proxyHeader.Width, proxyHeader.Height));
    }

    [Fact]
    public async Task RefusalsHappenBeforeAnythingIsWritten()
    {
        var scene = Scene();
        Assert.Throws<ArgumentNullException>(() => ContactSheetExporter.Validate(null));
        Assert.Throws<ArgumentException>(() => ContactSheetExporter.Validate(new() { Columns = 0 }));
        Assert.Throws<ArgumentException>(() => ContactSheetExporter.Validate(new() { Rows = ContactSheetExporter.MaxCellsPerAxis + 1 }));
        Assert.Throws<ArgumentException>(() => ContactSheetExporter.Validate(new() { CellWidth = ContactSheetExporter.MinCellSide - 1 }));
        Assert.Throws<ArgumentException>(() => ContactSheetExporter.Validate(new() { CellHeight = 0 }));
        Assert.Throws<ArgumentException>(() => ContactSheetExporter.Validate(new() { Columns = 4, CellWidth = 20_000 }));
        Assert.Throws<ArgumentException>(() => ContactSheetExporter.Validate(new() { SampleCount = 0 }));
        Assert.Throws<ArgumentException>(() => ContactSheetExporter.Validate(new() { SampleCount = 13 }));
        Assert.Throws<ArgumentException>(() => ContactSheetExporter.Validate(new() { SampleMode = (ContactSheetSampleMode)9 }));
        Assert.Throws<ArgumentNullException>(() => ContactSheetExporter.RenderContactSheet(null!));

        // A still image has no timeline to sample, and saying so beats an empty grid.
        var still = EditorDocument.Create(32, 24);
        Assert.Throws<InvalidOperationException>(() => ContactSheetExporter.RenderContactSheet(still.Snapshot));
        Assert.Throws<InvalidOperationException>(() => ContactSheetExporter.SampleFrames(still.Snapshot));

        await Assert.ThrowsAsync<ArgumentException>(() => ContactSheetExporter.ExportContactSheetPngAsync(scene.Snapshot, "relative.png"));
        await Assert.ThrowsAsync<ArgumentException>(() => ContactSheetExporter.ExportContactSheetPngAsync(scene.Snapshot, Path.Combine(root, "sheet.jpg")));
        await Assert.ThrowsAsync<ArgumentException>(() => ContactSheetExporter.ExportContactSheetPngAsync(scene.Snapshot, "  "));
        await Assert.ThrowsAsync<ArgumentException>(() => ContactSheetExporter.ExportPngSequenceAsync(scene.Snapshot, "relative-frames", 0, 4));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => ContactSheetExporter.ExportPngSequenceAsync(scene.Snapshot, Path.Combine(root, "frames"), -1, 2));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => ContactSheetExporter.ExportPngSequenceAsync(scene.Snapshot, Path.Combine(root, "frames"), 4, 4));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => ContactSheetExporter.ExportPngSequenceAsync(scene.Snapshot, Path.Combine(root, "frames"), 0, 25));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => ContactSheetExporter.ExportPngSequenceAsync(scene.Snapshot, Path.Combine(root, "frames"), 0, 4, maxSide: 4));
        await Assert.ThrowsAsync<InvalidOperationException>(() => ContactSheetExporter.ExportPngSequenceAsync(still.Snapshot, Path.Combine(root, "frames"), 0, 4));

        Assert.False(Directory.Exists(root), $"a refused export created {root}");
    }
}
