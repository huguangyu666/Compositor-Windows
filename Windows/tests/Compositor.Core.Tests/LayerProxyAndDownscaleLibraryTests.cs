using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// Coverage for <see cref="LayerProxyAndDownscaleLibrary"/>: the two samplers' geometry, color and alpha
/// arithmetic, the single-layer and batch proxy passes, their byte accounting, the single Undo each one
/// publishes, the measurement that changes nothing, and every argument the library has to refuse.
/// <para>
/// The samplers are checked on their own first, because the proxy passes are only worth their Undo step if
/// the pixels underneath them are right: a solid color survives both filters byte for byte, a half-scale
/// reduction averages the four taps it reads, the box filter averages the whole area it covers — including a
/// checkerboard that bilinear would keep as a pattern at larger reductions — and the two agree exactly at
/// 2:1, which is the claim the library's documentation makes. A premultiplied fade is asserted to come back
/// with its color held at or below its alpha, so a transparent edge can never pick up a dark fringe.
/// </para>
/// <para>
/// The passes are then covered the way the other in-place libraries are: one layer keeps its id, name,
/// placement, mask and effects while its raster halves; the bytes reclaimed are the decoded difference; one
/// Undo puts the previous asset back by reference and leaves a manifest
/// <see cref="ProjectValidator.Validate"/> accepts. The floor, the batch threshold and every refusal —
/// unknown layer, folder, missing raster, locked layer, open text draft, an unusable factor — are asserted
/// to write nothing and leave the history untouched.
/// </para>
/// </summary>
public sealed class LayerProxyAndDownscaleLibraryTests
{
    // ---- pixel fixtures ----

    /// <summary>One loosely premultiplied pixel: the color is scaled by its own coverage, as the format stores it.</summary>
    private static void WritePixel(byte[] rgba, int index, int red, int green, int blue, int alpha)
    {
        int at = index * 4;
        rgba[at] = (byte)(red * alpha / 255);
        rgba[at + 1] = (byte)(green * alpha / 255);
        rgba[at + 2] = (byte)(blue * alpha / 255);
        rgba[at + 3] = (byte)alpha;
    }

    /// <summary>A tightly packed picture of one color at one coverage.</summary>
    private static byte[] SolidRgba(int width, int height, byte red, byte green, byte blue, byte alpha = 255)
    {
        var rgba = new byte[width * height * 4];
        for (int index = 0; index < width * height; index++) WritePixel(rgba, index, red, green, blue, alpha);
        return rgba;
    }

    /// <summary>
    /// A deterministic mix of legal premultiplied pixels: every channel stays at or below its own alpha, so a
    /// sampler that keeps its output legal cannot change a single byte of it.
    /// </summary>
    private static byte[] PatternRgba(int width, int height)
    {
        var rgba = new byte[width * height * 4];
        for (int index = 0; index < width * height; index++)
        {
            int alpha = 40 + index * 37 % 216;
            int at = index * 4;
            rgba[at] = (byte)((index * 53 + 7) % (alpha + 1));
            rgba[at + 1] = (byte)((index * 29 + 3) % (alpha + 1));
            rgba[at + 2] = (byte)((index * 11 + 5) % (alpha + 1));
            rgba[at + 3] = (byte)alpha;
        }
        return rgba;
    }

    /// <summary>A stored layer surface of one opaque color.</summary>
    private static Surface SolidSurface(int width, int height, byte red = 200, byte green = 120, byte blue = 40)
    {
        var surface = new Surface(width, height);
        for (int index = 0; index < width * height; index++) WritePixel(surface.Pixels, index, red, green, blue, 255);
        return surface;
    }

    // ---- document fixtures ----

    private static ProjectLayerRecord RasterLayer(Guid id, int width, int height, string name = "Plate",
        double originX = 10, double originY = 20) => new()
        {
            Id = id,
            Name = name,
            IsVisible = true,
            Opacity = 1,
            BlendMode = LayerBlendMode.Normal,
            IsGroup = false,
            ImageFile = ProjectValidator.Uuid(id) + ".png",
            Transform = new LayerTransform { Origin = new PointD(originX, originY), Size = new SizeD(width, height) },
        };

    private static ProjectLayerRecord GroupLayer(Guid id, string name = "Folder") => new()
    {
        Id = id,
        Name = name,
        IsVisible = true,
        IsGroup = true,
        Opacity = 1,
        BlendMode = LayerBlendMode.Normal,
        Transform = new LayerTransform { Origin = new PointD(0, 0), Size = new SizeD(400, 300) },
    };

    /// <summary>A document holding exactly the layers and rasters given, on a 1280 × 720 canvas.</summary>
    private static EditorDocument Document(IReadOnlyList<ProjectLayerRecord> layers,
        IReadOnlyDictionary<Guid, Surface> images, int width = 1280, int height = 720)
    {
        var manifest = new ProjectManifest
        {
            DocumentId = Guid.NewGuid(),
            Width = width,
            Height = height,
            Resolution = 72,
            ActiveLayerId = layers.Count > 0 ? layers[0].Id : null,
            Layers = [.. layers],
        };
        return new EditorDocument(new ProjectSnapshot
        {
            Manifest = manifest,
            Images = new Dictionary<Guid, Surface>(images),
            Masks = new Dictionary<Guid, MaskSurface>(),
        });
    }

    // ---- the bilinear sampler ----

    [Fact]
    public void TheBilinearDownscaleProducesTheTargetGrid()
    {
        var source = SolidRgba(8, 6, 40, 80, 120);

        var result = LayerProxyAndDownscaleLibrary.DownscaleRgbaBilinear(source, 8, 6, 4, 3);

        Assert.Equal(4 * 3 * 4, result.Length);
    }

    [Fact]
    public void TheBilinearDownscalePreservesASolidColor()
    {
        var source = SolidRgba(9, 7, 17, 34, 51);

        var result = LayerProxyAndDownscaleLibrary.DownscaleRgbaBilinear(source, 9, 7, 4, 3);

        for (int at = 0; at < result.Length; at += 4)
        {
            Assert.Equal(17, result[at]);
            Assert.Equal(34, result[at + 1]);
            Assert.Equal(51, result[at + 2]);
            Assert.Equal(255, result[at + 3]);
        }
    }

    [Fact]
    public void TheBilinearDownscaleAveragesTheFourTapsAtHalfScale()
    {
        // A 2 × 2 block of one channel: 0, 255 / 255, 0 averages to 127.5, which rounds half away from zero.
        var source = new byte[2 * 2 * 4];
        WritePixel(source, 0, 0, 0, 0, 255);
        WritePixel(source, 1, 255, 0, 0, 255);
        WritePixel(source, 2, 255, 0, 0, 255);
        WritePixel(source, 3, 0, 0, 0, 255);

        var result = LayerProxyAndDownscaleLibrary.DownscaleRgbaBilinear(source, 2, 2, 1, 1);

        Assert.Equal(128, result[0]);
        Assert.Equal(0, result[1]);
        Assert.Equal(0, result[2]);
        Assert.Equal(255, result[3]);
    }

    [Fact]
    public void TheBilinearDownscaleKeepsAPremultipliedAlphaEdgeLegal()
    {
        // A white fade, already premultiplied: every color byte equals its own alpha byte.
        var source = new byte[4 * 4];
        WritePixel(source, 0, 255, 255, 255, 255);
        WritePixel(source, 1, 255, 255, 255, 170);
        WritePixel(source, 2, 255, 255, 255, 85);
        WritePixel(source, 3, 255, 255, 255, 0);

        var result = LayerProxyAndDownscaleLibrary.DownscaleRgbaBilinear(source, 4, 1, 2, 1);

        Assert.Equal(213, result[3]);
        Assert.Equal(43, result[7]);
        for (int at = 0; at < result.Length; at += 4)
        {
            // Premultiplied, so no color channel may outrun the coverage it carries.
            Assert.True(result[at] <= result[at + 3], "A color channel came out brighter than its alpha.");
            Assert.Equal(result[at + 3], result[at]);
        }
    }

    [Fact]
    public void TheBilinearDownscaleCopiesExactlyAtTheSameSize()
    {
        var source = PatternRgba(5, 3);

        var result = LayerProxyAndDownscaleLibrary.DownscaleRgbaBilinear(source, 5, 3, 5, 3);

        Assert.Equal(source, result);
    }

    // ---- the box sampler ----

    [Fact]
    public void TheBoxDownscaleAveragesTheWholeSourceArea()
    {
        // Four columns reduced onto three: [0, 4/3) is all black, [8/3, 4) is all white, and the middle
        // interval straddles the edge, so half its area is black and half white.
        var source = new byte[4 * 4];
        WritePixel(source, 0, 0, 0, 0, 255);
        WritePixel(source, 1, 0, 0, 0, 255);
        WritePixel(source, 2, 255, 255, 255, 255);
        WritePixel(source, 3, 255, 255, 255, 255);

        var result = LayerProxyAndDownscaleLibrary.DownscaleRgbaBox(source, 4, 1, 3, 1);

        Assert.Equal(0, result[0]);
        Assert.Equal(128, result[4]);
        Assert.Equal(255, result[8]);
        Assert.Equal(255, result[11]);
    }

    [Fact]
    public void TheBoxDownscaleTurnsAFineCheckerboardIntoFlatGray()
    {
        // A one-pixel checkerboard: every 2 × 2 block holds two black and two white pixels, so the area
        // average is mid gray everywhere and the pattern cannot survive the reduction.
        var source = new byte[8 * 8 * 4];
        for (int y = 0; y < 8; y++)
        {
            for (int x = 0; x < 8; x++) WritePixel(source, y * 8 + x, (x + y) % 2 == 0 ? 0 : 255,
                (x + y) % 2 == 0 ? 0 : 255, (x + y) % 2 == 0 ? 0 : 255, 255);
        }

        var result = LayerProxyAndDownscaleLibrary.DownscaleRgbaBox(source, 8, 8, 4, 4);

        Assert.Equal(4 * 4 * 4, result.Length);
        for (int at = 0; at < result.Length; at += 4)
        {
            Assert.Equal(128, result[at]);
            Assert.Equal(128, result[at + 1]);
            Assert.Equal(128, result[at + 2]);
            Assert.Equal(255, result[at + 3]);
        }
    }

    [Fact]
    public void TheTwoFiltersAgreeAtExactlyHalfScale()
    {
        // At 2:1 a center-aligned bilinear tap is the 2 × 2 average, so the filters agree byte for byte.
        var source = PatternRgba(8, 6);

        var bilinear = LayerProxyAndDownscaleLibrary.DownscaleRgbaBilinear(source, 8, 6, 4, 3);
        var box = LayerProxyAndDownscaleLibrary.DownscaleRgbaBox(source, 8, 6, 4, 3);

        Assert.Equal(bilinear, box);
    }

    [Fact]
    public void TheDownscaleSamplersRefuseBrokenArguments()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => LayerProxyAndDownscaleLibrary.DownscaleRgbaBilinear(new byte[4], 0, 1, 1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => LayerProxyAndDownscaleLibrary.DownscaleRgbaBilinear(new byte[4], 1, -2, 1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => LayerProxyAndDownscaleLibrary.DownscaleRgbaBilinear(new byte[4], 1, 1, 0, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => LayerProxyAndDownscaleLibrary.DownscaleRgbaBilinear(new byte[4], 1, 1, 1, Limits.MaxSide + 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => LayerProxyAndDownscaleLibrary.DownscaleRgbaBilinear(new byte[4], Limits.MaxSide, Limits.MaxSide, 1, 1));
        Assert.Throws<ArgumentException>(() => LayerProxyAndDownscaleLibrary.DownscaleRgbaBilinear(new byte[3], 1, 1, 1, 1));
        Assert.Throws<ArgumentException>(() => LayerProxyAndDownscaleLibrary.DownscaleRgbaBox(new byte[7], 2, 1, 1, 1));
        Assert.Throws<ArgumentNullException>(() => LayerProxyAndDownscaleLibrary.GenerateProxyForLayer(null!, Guid.NewGuid()));
    }

    // ---- one layer ----

    [Fact]
    public void GenerateProxyForLayerHalvesTheRasterAndKeepsThePlacement()
    {
        var id = Guid.NewGuid();
        var document = Document([RasterLayer(id, 512, 256)], new Dictionary<Guid, Surface>
        {
            [id] = SolidSurface(512, 256, 20, 40, 60),
        });

        var result = LayerProxyAndDownscaleLibrary.GenerateProxyForLayer(document, id);

        Assert.True(result.Applied);
        Assert.Equal(LayerProxyAndDownscaleLibrary.GenerateProxyOperation, result.Operation);
        Assert.Equal((512L * 256 - 256L * 128) * 4, result.SavedBytes);
        Assert.Equal(2.0, result.CanvasScaleFactor);

        var proxy = document.Snapshot.Images[id];
        Assert.Equal(256, proxy.Width);
        Assert.Equal(128, proxy.Height);
        Assert.Equal(new byte[] { 20, 40, 60, 255 }, proxy.Pixels.AsSpan(0, 4).ToArray());

        // The box the layer covers is the canvas footprint, so the pass must not touch it.
        var after = Assert.Single(document.Snapshot.Manifest.Layers);
        Assert.Equal(id, after.Id);
        Assert.Equal("Plate", after.Name);
        Assert.Equal(ProjectValidator.Uuid(id) + ".png", after.ImageFile);
        Assert.Equal(new PointD(10, 20), after.Transform.Origin);
        Assert.Equal(new SizeD(512, 256), after.Transform.Size);
        Assert.Equal(512.0, result.PlacementWidth);

        ProjectValidator.Validate(document.Snapshot.Manifest);
    }

    [Fact]
    public void GenerateProxyForLayerPublishesExactlyOneUndo()
    {
        var id = Guid.NewGuid();
        var original = SolidSurface(512, 256);
        var document = Document([RasterLayer(id, 512, 256)], new Dictionary<Guid, Surface> { [id] = original });
        Assert.False(document.CanUndo);

        var result = LayerProxyAndDownscaleLibrary.GenerateProxyForLayer(document, id);

        Assert.True(result.Applied);
        Assert.True(document.CanUndo);
        Assert.True(document.Undo());
        Assert.Same(original, document.Snapshot.Images[id]);
        Assert.False(document.CanUndo);
        Assert.Equal(512, document.Snapshot.Images[id].Width);
        Assert.Equal(new SizeD(512, 256), Assert.Single(document.Snapshot.Manifest.Layers).Transform.Size);
        ProjectValidator.Validate(document.Snapshot.Manifest);
    }

    [Fact]
    public void GenerateProxyForLayerStopsAtThePixelFloor()
    {
        var id = Guid.NewGuid();
        var document = Document([RasterLayer(id, 100, 80)], new Dictionary<Guid, Surface> { [id] = SolidSurface(100, 80) });

        var result = LayerProxyAndDownscaleLibrary.GenerateProxyForLayer(document, id, 0.5, 64);

        Assert.True(result.Applied);
        Assert.Equal(64, result.Layer.ProxyWidth);
        Assert.Equal(64, result.Layer.ProxyHeight);
        Assert.Equal(64, document.Snapshot.Images[id].Width);
        Assert.Equal(64, document.Snapshot.Images[id].Height);

        // A picture already inside the floor has nothing to give, so the call is refused outright.
        var small = Guid.NewGuid();
        var alreadySmall = Document([RasterLayer(small, 60, 40)], new Dictionary<Guid, Surface> { [small] = SolidSurface(60, 40) });
        var refused = LayerProxyAndDownscaleLibrary.GenerateProxyForLayer(alreadySmall, small);

        Assert.False(refused.Applied);
        Assert.Equal(LayerProxyReadiness.AtTheFloor, refused.Layer.Readiness);
        Assert.Equal(0, refused.SavedBytes);
        Assert.False(alreadySmall.CanUndo);
    }

    [Fact]
    public void GenerateProxyForLayerRefusesAnUnknownLayer()
    {
        var document = Document([RasterLayer(Guid.NewGuid(), 512, 256)], new Dictionary<Guid, Surface>());

        var result = LayerProxyAndDownscaleLibrary.GenerateProxyForLayer(document, Guid.NewGuid());

        Assert.False(result.Applied);
        Assert.Equal(LayerProxyReadiness.NotRaster, result.Layer.Readiness);
        Assert.Contains("No layer in the document has the id", result.Note);
        Assert.False(document.CanUndo);
    }

    [Fact]
    public void GenerateProxyForLayerRefusesAFolder()
    {
        var id = Guid.NewGuid();
        var document = Document([GroupLayer(id)], new Dictionary<Guid, Surface>());

        var result = LayerProxyAndDownscaleLibrary.GenerateProxyForLayer(document, id);

        Assert.False(result.Applied);
        Assert.Equal(LayerProxyReadiness.NotRaster, result.Layer.Readiness);
        Assert.Contains("folder", result.Layer.Reason);
        Assert.False(document.CanUndo);
    }

    [Fact]
    public void GenerateProxyForLayerRefusesALayerWithNoDecodedRaster()
    {
        var id = Guid.NewGuid();
        var document = Document([RasterLayer(id, 512, 256)], new Dictionary<Guid, Surface>());

        var result = LayerProxyAndDownscaleLibrary.GenerateProxyForLayer(document, id);

        Assert.False(result.Applied);
        Assert.Contains("no decoded raster", result.Layer.Reason);
        Assert.Empty(document.Snapshot.Images);
        Assert.False(document.CanUndo);
    }

    [Fact]
    public void GenerateProxyForLayerRefusesALockedLayer()
    {
        var id = Guid.NewGuid();
        var document = Document([RasterLayer(id, 512, 256)], new Dictionary<Guid, Surface> { [id] = SolidSurface(512, 256) });
        Assert.True(document.SetLayerLocks(id, LayerLocks.Pixels));

        var result = LayerProxyAndDownscaleLibrary.GenerateProxyForLayer(document, id);

        Assert.False(result.Applied);
        Assert.Contains("locked", result.Note);
        Assert.Equal(512, document.Snapshot.Images[id].Width);
        Assert.False(document.CanUndo);
    }

    [Fact]
    public void GenerateProxyForLayerRefusesWhileATextDraftIsOpen()
    {
        var id = Guid.NewGuid();
        var document = Document([RasterLayer(id, 512, 256)], new Dictionary<Guid, Surface> { [id] = SolidSurface(512, 256) });
        Assert.True(document.BeginTextDraft(null, new PointD(4, 4), null, new LayerTextStyle
        {
            Content = "Typed words",
            FontName = "Not-A-Real-Font",
            FontSize = 24,
            Red = 1,
        }));

        var result = LayerProxyAndDownscaleLibrary.GenerateProxyForLayer(document, id);

        Assert.False(result.Applied);
        Assert.Contains("text draft", result.Note);
        Assert.Equal(512, document.Snapshot.Images[id].Width);
        Assert.False(document.CanUndo);
    }

    [Fact]
    public void GenerateProxyForLayerRejectsAnUnusableFactor()
    {
        var id = Guid.NewGuid();
        var document = Document([RasterLayer(id, 512, 256)], new Dictionary<Guid, Surface> { [id] = SolidSurface(512, 256) });

        Assert.Throws<ArgumentOutOfRangeException>(() => LayerProxyAndDownscaleLibrary.GenerateProxyForLayer(document, id, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => LayerProxyAndDownscaleLibrary.GenerateProxyForLayer(document, id, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => LayerProxyAndDownscaleLibrary.GenerateProxyForLayer(document, id, 1.5));
        Assert.Throws<ArgumentOutOfRangeException>(() => LayerProxyAndDownscaleLibrary.GenerateProxyForLayer(document, id, double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => LayerProxyAndDownscaleLibrary.GenerateProxyForLayer(document, id, 0.5, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => LayerProxyAndDownscaleLibrary.GenerateProxyForLayer(document, id, 0.5, Limits.MaxSide + 1));
        Assert.False(document.CanUndo);
    }

    // ---- the batch pass ----

    [Fact]
    public void GenerateProxiesForLargeLayersProxiesOnlyTheLargeRasters()
    {
        var wide = Guid.NewGuid();
        var tall = Guid.NewGuid();
        var small = Guid.NewGuid();
        var smallSource = SolidSurface(800, 600, 90, 100, 110);
        var document = Document(
        [
            RasterLayer(wide, 2048, 1024, "Wide"),
            RasterLayer(tall, 1200, 1600, "Tall"),
            RasterLayer(small, 800, 600, "Small"),
        ], new Dictionary<Guid, Surface>
        {
            [wide] = SolidSurface(2048, 1024, 10, 20, 30),
            [tall] = SolidSurface(1200, 1600, 40, 50, 60),
            [small] = smallSource,
        });

        var result = LayerProxyAndDownscaleLibrary.GenerateProxiesForLargeLayers(document, 1000);

        Assert.True(result.Applied);
        Assert.Equal(LayerProxyAndDownscaleLibrary.GenerateProxiesOperation, result.Operation);
        Assert.Equal(2, result.LayerCount);
        Assert.Equal((2048L * 1024 + 1200L * 1600) * 4, result.SourceBytes);
        Assert.Equal((1024L * 512 + 600L * 800) * 4, result.ProxyBytes);
        Assert.Equal(result.SourceBytes - result.ProxyBytes, result.SavedBytes);
        Assert.Equal(1024, document.Snapshot.Images[wide].Width);
        Assert.Equal(512, document.Snapshot.Images[wide].Height);
        Assert.Equal(600, document.Snapshot.Images[tall].Width);
        Assert.Equal(800, document.Snapshot.Images[tall].Height);
        Assert.Same(smallSource, document.Snapshot.Images[small]);
        ProjectValidator.Validate(document.Snapshot.Manifest);
    }

    [Fact]
    public void GenerateProxiesForLargeLayersPublishesOneUndoForTheWholePass()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var firstSource = SolidSurface(2048, 1024);
        var secondSource = SolidSurface(1200, 1600);
        var document = Document([RasterLayer(first, 2048, 1024), RasterLayer(second, 1200, 1600)],
            new Dictionary<Guid, Surface> { [first] = firstSource, [second] = secondSource });

        var result = LayerProxyAndDownscaleLibrary.GenerateProxiesForLargeLayers(document, 1000);

        Assert.True(result.Applied);
        Assert.True(document.Undo());
        Assert.Same(firstSource, document.Snapshot.Images[first]);
        Assert.Same(secondSource, document.Snapshot.Images[second]);
        Assert.False(document.CanUndo);
        ProjectValidator.Validate(document.Snapshot.Manifest);
    }

    [Fact]
    public void GenerateProxiesForLargeLayersReportsNothingWhenNoLayerIsLarge()
    {
        var id = Guid.NewGuid();
        var document = Document([RasterLayer(id, 512, 256)], new Dictionary<Guid, Surface> { [id] = SolidSurface(512, 256) });

        var result = LayerProxyAndDownscaleLibrary.GenerateProxiesForLargeLayers(document, 4000);

        Assert.False(result.Applied);
        Assert.Equal(0, result.LayerCount);
        Assert.Equal(0, result.SavedBytes);
        Assert.Contains("nothing was proxied", result.Note, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(512, document.Snapshot.Images[id].Width);
        Assert.False(document.CanUndo);
    }

    [Fact]
    public void GenerateProxiesForLargeLayersSkipsALockedLayer()
    {
        var id = Guid.NewGuid();
        var document = Document([RasterLayer(id, 2048, 1024)], new Dictionary<Guid, Surface> { [id] = SolidSurface(2048, 1024) });
        Assert.True(document.SetLayerLocks(id, LayerLocks.Transparency));

        var result = LayerProxyAndDownscaleLibrary.GenerateProxiesForLargeLayers(document, 1000);

        Assert.False(result.Applied);
        Assert.Equal(0, result.LayerCount);
        Assert.Contains("locked", result.Note);
        Assert.Equal(2048, document.Snapshot.Images[id].Width);
        Assert.False(document.CanUndo);
    }

    [Fact]
    public void GenerateProxiesForLargeLayersRejectsAnUnusableThreshold()
    {
        var id = Guid.NewGuid();
        var document = Document([RasterLayer(id, 512, 256)], new Dictionary<Guid, Surface> { [id] = SolidSurface(512, 256) });

        Assert.Throws<ArgumentOutOfRangeException>(() => LayerProxyAndDownscaleLibrary.GenerateProxiesForLargeLayers(document, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => LayerProxyAndDownscaleLibrary.GenerateProxiesForLargeLayers(document, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => LayerProxyAndDownscaleLibrary.GenerateProxiesForLargeLayers(document, Limits.MaxSide + 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => LayerProxyAndDownscaleLibrary.GenerateProxiesForLargeLayers(document, 1000, 1));
        Assert.Throws<ArgumentNullException>(() => LayerProxyAndDownscaleLibrary.GenerateProxiesForLargeLayers(null!, 1000));
        Assert.False(document.CanUndo);
    }

    // ---- measurement ----

    [Fact]
    public void TheAuditMeasuresSavingsWithoutTouchingTheDocument()
    {
        var large = Guid.NewGuid();
        var small = Guid.NewGuid();
        var largeSource = SolidSurface(2048, 1024, 10, 20, 30);
        var document = Document([RasterLayer(large, 2048, 1024), RasterLayer(small, 512, 512)],
            new Dictionary<Guid, Surface> { [large] = largeSource, [small] = SolidSurface(512, 512) });

        var audit = LayerProxyAndDownscaleLibrary.AuditLayers(document.Snapshot, 1000);

        Assert.Equal(1000, audit.WidthThresholdPx);
        Assert.Equal(0.5, audit.ScaleFactor);
        var candidate = Assert.Single(audit.Candidates);
        Assert.Equal(large, candidate.LayerId);
        Assert.Equal("Plate", candidate.LayerName);
        Assert.True(candidate.IsEligible);
        Assert.Equal(1024, candidate.ProxyWidth);
        Assert.Equal(512, candidate.ProxyHeight);
        Assert.Equal(2048L * 1024 * 4, audit.SourceBytes);
        Assert.Equal(1024L * 512 * 4, audit.ProxyBytes);
        Assert.Equal(audit.SourceBytes - audit.ProxyBytes, audit.PotentialSavingsBytes);
        Assert.Equal(1, audit.EligibleCount);
        Assert.False(audit.IsClean);
        Assert.Same(largeSource, document.Snapshot.Images[large]);
        Assert.False(document.CanUndo);
    }

    [Fact]
    public void TheAuditReportsAnAlreadyProxySizedRasterAsClean()
    {
        var id = Guid.NewGuid();
        var document = Document([RasterLayer(id, 60, 60)], new Dictionary<Guid, Surface> { [id] = SolidSurface(60, 60) });

        var audit = LayerProxyAndDownscaleLibrary.AuditLayers(document.Snapshot, 1);

        var candidate = Assert.Single(audit.Candidates);
        Assert.Equal(LayerProxyReadiness.AtTheFloor, candidate.Readiness);
        Assert.False(candidate.IsEligible);
        Assert.Equal(0, candidate.SavedBytes);
        Assert.Equal(0, audit.EligibleCount);
        Assert.Equal(0, audit.PotentialSavingsBytes);
        Assert.True(audit.IsClean);
    }

    [Fact]
    public void TheAuditRejectsAnUnusableMeasurement()
    {
        var id = Guid.NewGuid();
        var document = Document([RasterLayer(id, 512, 256)], new Dictionary<Guid, Surface> { [id] = SolidSurface(512, 256) });

        Assert.Throws<ArgumentNullException>(() => LayerProxyAndDownscaleLibrary.AuditLayers(null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => LayerProxyAndDownscaleLibrary.AuditLayers(document.Snapshot, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => LayerProxyAndDownscaleLibrary.AuditLayers(document.Snapshot, 1000, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => LayerProxyAndDownscaleLibrary.AuditLayers(document.Snapshot, 1000, 1.0));
    }
}
