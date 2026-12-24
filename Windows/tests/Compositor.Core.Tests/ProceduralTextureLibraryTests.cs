using Compositor.Core;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// Audit and stress coverage for <see cref="ProceduralTextureLibrary"/>: every texture on standard and
/// degenerate canvases, the closed clip range, byte identical determinism for a seed, the single undo
/// step, the opacity riding on the layer instead of the pixels, the structural signature of each plate
/// (sheen, tooth, dot ramp, lattice) and the refusal of every illegal argument.
/// </summary>
public sealed class ProceduralTextureLibraryTests
{
    private const int Start = 20;
    private const int End = 50;
    private const int Mid = (Start + End) / 2;
    private const int LastFrameOfTimeline = 179;

    private static readonly string[] Textures = ["brushedMetal", "vintagePaper", "comicHalftone", "blueprintGrid"];

    /// <summary>The metal tint the plate is auditioned with.</summary>
    private static readonly ColorRgba Steel = new(.68, .70, .72);

    /// <summary>The stock the aged paper is auditioned with.</summary>
    private static readonly ColorRgba Cream = new(.94, .88, .71);

    /// <summary>The ink the halftone is auditioned with.</summary>
    private static readonly ColorRgba Ink = new(.06, .05, .08);

    /// <summary>The printed sheet the halftone dots sit on.</summary>
    private static readonly ColorRgba Paper = new(.97, .95, .90);

    /// <summary>The cyanotype sheet the blueprint is auditioned with.</summary>
    private static readonly ColorRgba Sheet = new(.04, .15, .32);

    /// <summary>The drawing line the blueprint is auditioned with.</summary>
    private static readonly ColorRgba Line = new(.72, .89, 1.0);

    public static TheoryData<string> TextureNames()
    {
        var data = new TheoryData<string>();
        foreach (string texture in Textures) data.Add(texture);
        return data;
    }

    public static TheoryData<int, int, string> CanvasPresets()
    {
        var data = new TheoryData<int, int, string>();
        foreach (var (width, height) in new[] { (320, 180), (64, 64), (1080, 1920), (1, 800), (1024, 1) })
        foreach (string texture in Textures)
            data.Add(width, height, texture);
        return data;
    }

    /// <summary>Applies one texture over <c>[start, end)</c> and reports whether it was accepted.</summary>
    private static ProjectLayerRecord? Apply(string texture, EditorDocument doc, int start, int end) => texture switch
    {
        "brushedMetal" => ProceduralTextureLibrary.AddBrushedMetalTexture(doc, start, end, Steel, .25, 42, 1),
        "vintagePaper" => ProceduralTextureLibrary.AddVintagePaperTexture(doc, start, end, Cream, .18, 42, .85),
        "comicHalftone" => ProceduralTextureLibrary.AddComicHalftoneTexture(doc, start, end, Ink, Paper, 12, .38, .45),
        "blueprintGrid" => ProceduralTextureLibrary.AddBlueprintGridTexture(doc, start, end, 64, 4, Sheet, Line, 1),
        _ => throw new ArgumentOutOfRangeException(nameof(texture), texture, "Unknown texture."),
    };

    private static bool Put(string texture, EditorDocument doc, int start = Start, int end = End) =>
        Apply(texture, doc, start, end) is not null;

    private static Surface Frame(EditorDocument doc, int frame) =>
        new CanvasCompositor(AnimationEvaluator.Evaluate(doc.Snapshot, frame)).Render();

    private static byte[] FrameBytes(EditorDocument doc, int frame) => [.. Frame(doc, frame).Pixels];

    /// <summary>The pixels the plate itself stored, before any compositing.</summary>
    private static Surface Asset(EditorDocument doc, ProjectLayerRecord layer) => doc.Snapshot.Images[layer.Id];

    /// <summary>Pixels of a generated surface that carry any ink at all.</summary>
    private static int Inked(Surface surface)
    {
        int count = 0;
        for (int index = 3; index < surface.Pixels.Length; index += 4)
            if (surface.Pixels[index] != 0) count++;
        return count;
    }

    /// <summary>Pixels of a rendered frame that are neither the untouched white canvas nor transparent.</summary>
    private static int Painted(Surface surface)
    {
        int count = 0;
        for (int index = 0; index < surface.Pixels.Length; index += 4)
        {
            if (surface.Pixels[index + 3] != 255) count++;
            else if (surface.Pixels[index] != 255 || surface.Pixels[index + 1] != 255 || surface.Pixels[index + 2] != 255) count++;
        }
        return count;
    }

    /// <summary>Mean luminance of the pixels in a rectangle, 0 (black) through 255 (white).</summary>
    private static double MeanLuminance(Surface surface, int left, int top, int width, int height)
    {
        long total = 0;
        long samples = 0;
        for (int y = Math.Max(0, top); y < Math.Min(surface.Height, top + height); y++)
            for (int x = Math.Max(0, left); x < Math.Min(surface.Width, left + width); x++)
            {
                int index = y * surface.Stride + x * 4;
                total += surface.Pixels[index] + surface.Pixels[index + 1] + surface.Pixels[index + 2];
                samples++;
            }
        return samples == 0 ? 0 : total / (3.0 * samples);
    }

    /// <summary>Share of a band's pixels that carry ink rather than the printed sheet, in 0–1.</summary>
    private static double InkFraction(Surface surface, int top)
    {
        int inked = 0, total = 0;
        for (int y = Math.Max(0, top); y < Math.Min(surface.Height, top + surface.Height / 4); y++)
            for (int x = 0; x < surface.Width; x++)
            {
                int index = y * surface.Stride + x * 4;
                if (surface.Pixels[index] + surface.Pixels[index + 1] + surface.Pixels[index + 2] < 384) inked++;
                total++;
            }
        return total == 0 ? 0 : inked / (double)total;
    }

    /// <summary>Asserts every track the plate added closes exactly on the requested range.</summary>
    private static void AssertClipsInside(EditorDocument doc, int startFrame = Start, int endFrame = End)
    {
        var timeline = Assert.IsType<ProjectTimeline>(doc.Snapshot.Manifest.Timeline);
        Assert.NotEmpty(timeline.Tracks);
        foreach (var track in timeline.Tracks)
        {
            Assert.Equal(startFrame, track.InFrame);
            Assert.Equal(endFrame, track.OutFrame);
            foreach (var property in Enum.GetValues<AnimationProperty>())
                foreach (var key in track.Keys(property))
                    Assert.InRange(key.Frame, startFrame, endFrame - 1);
        }
    }

    /// <summary>A document whose canvas is legal on paper but far beyond any surface the editor can hold.</summary>
    private static EditorDocument OversizedCanvas(int width, int height) => new(new ProjectSnapshot
    {
        Manifest = new ProjectManifest { DocumentId = Guid.NewGuid(), Width = width, Height = height, Layers = [] },
        Images = new Dictionary<Guid, Surface>(),
        Masks = new Dictionary<Guid, MaskSurface>(),
    });

    [Theory]
    [MemberData(nameof(CanvasPresets))]
    public void EveryTexture_BuildsAValidProjectOnEveryCanvas(int width, int height, string texture)
    {
        var doc = EditorDocument.Create(width, height);
        int before = doc.Snapshot.Manifest.Layers.Count;

        Assert.True(Put(texture, doc), $"{texture} refused a {width}x{height} canvas.");
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        Assert.True(doc.Snapshot.Manifest.Layers.Count > before, $"{texture} added no layers.");
        AssertClipsInside(doc);
        Assert.True(doc.CanUndo, $"{texture} did not publish a history step.");

        // Every generated surface must be premultiplied and opaque, and it must carry pixels: a plate
        // that rasterizes to nothing is worse than a refusal, because the document already changed.
        long ink = 0;
        foreach (var image in doc.Snapshot.Images.Values)
        {
            for (int index = 0; index < image.Pixels.Length; index += 4)
            {
                Assert.True(image.Pixels[index] <= image.Pixels[index + 3] && image.Pixels[index + 1] <= image.Pixels[index + 3]
                    && image.Pixels[index + 2] <= image.Pixels[index + 3], "Generated pixels must stay premultiplied.");
                Assert.Equal(255, image.Pixels[index + 3]);
            }
            ink += Inked(image);
        }
        Assert.True(ink > 0, $"{texture} generated an empty plate on a {width}x{height} canvas.");
        // The requested frames must actually render pixels, not an untouched white canvas.
        Assert.True(Painted(Frame(doc, Mid)) > 0, $"{texture} rendered nothing on a {width}x{height} canvas.");
    }

    [Theory]
    [MemberData(nameof(TextureNames))]
    public void NothingRendersOutsideTheRequestedRange(string texture)
    {
        var doc = EditorDocument.Create(320, 180);
        byte[] beforeStart = FrameBytes(doc, Start - 1);
        byte[] atEnd = FrameBytes(doc, End);
        byte[] atZero = FrameBytes(doc, 0);
        byte[] atLast = FrameBytes(doc, LastFrameOfTimeline);

        Assert.True(Put(texture, doc));
        AssertClipsInside(doc);

        // Frames on either side of the clip must be pixel identical to the untouched frame.
        Assert.Equal(beforeStart, FrameBytes(doc, Start - 1));
        Assert.Equal(atEnd, FrameBytes(doc, End));
        Assert.Equal(atZero, FrameBytes(doc, 0));
        Assert.Equal(atLast, FrameBytes(doc, LastFrameOfTimeline));
        // ...while the middle of the clip is unmistakably changed.
        Assert.NotEqual(beforeStart, FrameBytes(doc, Mid));
    }

    [Theory]
    [MemberData(nameof(TextureNames))]
    public void SameArgumentsAlwaysBuildTheSameBytes(string texture)
    {
        var first = EditorDocument.Create(320, 180);
        var second = EditorDocument.Create(320, 180);

        var firstLayer = Apply(texture, first, Start, End);
        var secondLayer = Apply(texture, second, Start, End);
        Assert.NotNull(firstLayer);
        Assert.NotNull(secondLayer);

        // The stored asset and the composited frame both have to reproduce byte for byte.
        Assert.Equal(Asset(first, firstLayer!).Pixels, Asset(second, secondLayer!).Pixels);
        foreach (int frame in new[] { Start, Mid, End - 1 })
            Assert.Equal(FrameBytes(first, frame), FrameBytes(second, frame));
    }

    [Fact]
    public void ResetSeedsRepaintTheSeededTextures()
    {
        var seeded = EditorDocument.Create(320, 180);
        var reseeded = EditorDocument.Create(320, 180);
        var metal = ProceduralTextureLibrary.AddBrushedMetalTexture(seeded, Start, End, Steel, .25, 42);
        var otherMetal = ProceduralTextureLibrary.AddBrushedMetalTexture(reseeded, Start, End, Steel, .25, 43);
        Assert.NotNull(metal);
        Assert.NotNull(otherMetal);
        Assert.NotEqual(Asset(seeded, metal!).Pixels, Asset(reseeded, otherMetal!).Pixels);

        var aged = EditorDocument.Create(320, 180);
        var differentAging = EditorDocument.Create(320, 180);
        var paper = ProceduralTextureLibrary.AddVintagePaperTexture(aged, Start, End, Cream, .18, 42);
        var otherPaper = ProceduralTextureLibrary.AddVintagePaperTexture(differentAging, Start, End, Cream, .18, -7);
        Assert.NotNull(paper);
        Assert.NotNull(otherPaper);
        Assert.NotEqual(Asset(aged, paper!).Pixels, Asset(differentAging, otherPaper!).Pixels);

        // Every integer is a legal seed, including the extrema, and each one still paints a plate.
        Assert.NotNull(ProceduralTextureLibrary.AddBrushedMetalTexture(seeded, Start, End, Steel, .25, int.MinValue));
        Assert.NotNull(ProceduralTextureLibrary.AddVintagePaperTexture(seeded, Start, End, Cream, .18, int.MaxValue));
    }

    [Theory]
    [MemberData(nameof(TextureNames))]
    public void OneUndoRestoresLayersImagesTimelineAndPixels(string texture)
    {
        var doc = EditorDocument.Create(320, 180);
        int layers = doc.Snapshot.Manifest.Layers.Count;
        int images = doc.Snapshot.Images.Count;
        byte[] before = FrameBytes(doc, Mid);

        Assert.True(Put(texture, doc));
        Assert.NotEqual(before, FrameBytes(doc, Mid));

        Assert.True(doc.Undo());
        Assert.Equal(layers, doc.Snapshot.Manifest.Layers.Count);
        Assert.Equal(images, doc.Snapshot.Images.Count);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
        Assert.False(doc.CanUndo);
        Assert.Equal(before, FrameBytes(doc, Mid));
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    [Theory]
    [MemberData(nameof(TextureNames))]
    public void RepeatedCallsStackWithoutConflictingNamesOrIds(string texture)
    {
        var doc = EditorDocument.Create(320, 180);
        int before = doc.Snapshot.Manifest.Layers.Count;

        Assert.True(Put(texture, doc));
        int once = doc.Snapshot.Manifest.Layers.Count;
        Assert.True(once > before);
        Assert.True(Put(texture, doc));
        Assert.Equal(before + 2 * (once - before), doc.Snapshot.Manifest.Layers.Count);

        ProjectValidator.Validate(doc.Snapshot.Manifest);
        Assert.Equal(doc.Snapshot.Manifest.Layers.Count, doc.Snapshot.Manifest.Layers.Select(layer => layer.Id).Distinct().Count());
        Assert.Equal(doc.Snapshot.Manifest.Layers.Count, doc.Snapshot.Manifest.Layers.Select(layer => layer.Name).Distinct().Count());
        AssertClipsInside(doc);

        Assert.True(doc.Undo());
        Assert.Equal(once, doc.Snapshot.Manifest.Layers.Count);
        Assert.True(doc.Undo());
        Assert.Equal(before, doc.Snapshot.Manifest.Layers.Count);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
    }

    [Theory]
    [MemberData(nameof(TextureNames))]
    public void IllegalRangesAreRefusedWithoutTouchingTheDocument(string texture)
    {
        var doc = EditorDocument.Create(320, 180);
        int layers = doc.Snapshot.Manifest.Layers.Count, images = doc.Snapshot.Images.Count;

        Assert.Null(Apply(texture, doc, End, Start));                       // reversed
        Assert.Null(Apply(texture, doc, Start, Start));                     // empty
        Assert.Null(Apply(texture, doc, Start, Start + 1));                 // one frame
        Assert.Null(Apply(texture, doc, -1, End));                          // negative start
        Assert.Null(Apply(texture, doc, 0, ProjectTimeline.MaxFrames + 1)); // past the timeline ceiling

        Assert.Equal(layers, doc.Snapshot.Manifest.Layers.Count);
        Assert.Equal(images, doc.Snapshot.Images.Count);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
        Assert.False(doc.CanUndo);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    [Fact]
    public void InvalidColorsAreRefusedByEveryTexture()
    {
        var doc = EditorDocument.Create(320, 180);
        int layers = doc.Snapshot.Manifest.Layers.Count;

        foreach (var bad in new[]
        {
            new ColorRgba(double.NaN, .5, .5), new ColorRgba(.5, double.PositiveInfinity, .5),
            new ColorRgba(.5, .5, -.2), new ColorRgba(1.4, .5, .5), new ColorRgba(.5, .5, .5, 2),
        })
        {
            Assert.Null(ProceduralTextureLibrary.AddBrushedMetalTexture(doc, Start, End, bad));
            Assert.Null(ProceduralTextureLibrary.AddVintagePaperTexture(doc, Start, End, bad));
            Assert.Null(ProceduralTextureLibrary.AddComicHalftoneTexture(doc, Start, End, bad, Paper));
            Assert.Null(ProceduralTextureLibrary.AddComicHalftoneTexture(doc, Start, End, Ink, bad));
            Assert.Null(ProceduralTextureLibrary.AddBlueprintGridTexture(doc, Start, End, 64, 4, bad, Line));
            Assert.Null(ProceduralTextureLibrary.AddBlueprintGridTexture(doc, Start, End, 64, 4, Sheet, bad));
        }

        Assert.Equal(layers, doc.Snapshot.Manifest.Layers.Count);
        Assert.Null(doc.Snapshot.Manifest.Timeline);
        Assert.False(doc.CanUndo);
    }

    [Fact]
    public void HalftoneRefusesCellsOutsideItsRange()
    {
        var doc = EditorDocument.Create(320, 180);
        int layers = doc.Snapshot.Manifest.Layers.Count;

        Assert.Null(ProceduralTextureLibrary.AddComicHalftoneTexture(doc, Start, End, Ink, Paper, 0));
        Assert.Null(ProceduralTextureLibrary.AddComicHalftoneTexture(doc, Start, End, Ink, Paper, -12));
        Assert.Null(ProceduralTextureLibrary.AddComicHalftoneTexture(doc, Start, End, Ink, Paper, ProceduralTextureLibrary.MinCellSizePx - 1));
        Assert.Null(ProceduralTextureLibrary.AddComicHalftoneTexture(doc, Start, End, Ink, Paper, ProceduralTextureLibrary.MaxCellSizePx + 1));
        Assert.Null(ProceduralTextureLibrary.AddComicHalftoneTexture(doc, Start, End, Ink, Paper, int.MaxValue));

        // The advertised boundaries are accepted.
        Assert.NotNull(ProceduralTextureLibrary.AddComicHalftoneTexture(doc, Start, End, Ink, Paper, ProceduralTextureLibrary.MinCellSizePx));
        Assert.NotNull(ProceduralTextureLibrary.AddComicHalftoneTexture(doc, Start, End, Ink, Paper, ProceduralTextureLibrary.MaxCellSizePx));

        Assert.Equal(layers + 2, doc.Snapshot.Manifest.Layers.Count);
    }

    [Fact]
    public void BlueprintRefusesPitchesAndSubdivisionsOutsideTheirRanges()
    {
        var doc = EditorDocument.Create(320, 180);
        int layers = doc.Snapshot.Manifest.Layers.Count;

        Assert.Null(ProceduralTextureLibrary.AddBlueprintGridTexture(doc, Start, End, 0, 4));
        Assert.Null(ProceduralTextureLibrary.AddBlueprintGridTexture(doc, Start, End, -64, 4));
        Assert.Null(ProceduralTextureLibrary.AddBlueprintGridTexture(doc, Start, End, ProceduralTextureLibrary.MinMajorGridPx - 1, 4));
        Assert.Null(ProceduralTextureLibrary.AddBlueprintGridTexture(doc, Start, End, ProceduralTextureLibrary.MaxMajorGridPx + 1, 4));
        Assert.Null(ProceduralTextureLibrary.AddBlueprintGridTexture(doc, Start, End, 64, 0));
        Assert.Null(ProceduralTextureLibrary.AddBlueprintGridTexture(doc, Start, End, 64, -3));
        Assert.Null(ProceduralTextureLibrary.AddBlueprintGridTexture(doc, Start, End, 64, ProceduralTextureLibrary.MinMinorSubdivisions - 1));
        Assert.Null(ProceduralTextureLibrary.AddBlueprintGridTexture(doc, Start, End, 64, ProceduralTextureLibrary.MaxMinorSubdivisions + 1));

        // The advertised boundaries are accepted.
        Assert.NotNull(ProceduralTextureLibrary.AddBlueprintGridTexture(doc, Start, End,
            ProceduralTextureLibrary.MinMajorGridPx, ProceduralTextureLibrary.MinMinorSubdivisions));
        Assert.NotNull(ProceduralTextureLibrary.AddBlueprintGridTexture(doc, Start, End,
            ProceduralTextureLibrary.MaxMajorGridPx, ProceduralTextureLibrary.MaxMinorSubdivisions));

        Assert.Equal(layers + 2, doc.Snapshot.Manifest.Layers.Count);
    }

    [Fact]
    public void EveryTextureThrowsOnAMissingDocument()
    {
        Assert.Throws<ArgumentNullException>(() => ProceduralTextureLibrary.AddBrushedMetalTexture(null!, Start, End));
        Assert.Throws<ArgumentNullException>(() => ProceduralTextureLibrary.AddVintagePaperTexture(null!, Start, End));
        Assert.Throws<ArgumentNullException>(() => ProceduralTextureLibrary.AddComicHalftoneTexture(null!, Start, End));
        Assert.Throws<ArgumentNullException>(() => ProceduralTextureLibrary.AddBlueprintGridTexture(null!, Start, End));
    }

    [Fact]
    public void NonFiniteScalarsFallBackToTheirDocumentedDefaults()
    {
        Assert.Equal(Render(static doc => ProceduralTextureLibrary.AddBrushedMetalTexture(doc, Start, End, Steel)),
            Render(static doc => ProceduralTextureLibrary.AddBrushedMetalTexture(doc, Start, End, Steel, double.NaN)));
        Assert.Equal(Render(static doc => ProceduralTextureLibrary.AddBrushedMetalTexture(doc, Start, End, Steel, .25, 42, 1)),
            Render(static doc => ProceduralTextureLibrary.AddBrushedMetalTexture(doc, Start, End, Steel, .25, 42, double.PositiveInfinity)));

        Assert.Equal(Render(static doc => ProceduralTextureLibrary.AddVintagePaperTexture(doc, Start, End, Cream)),
            Render(static doc => ProceduralTextureLibrary.AddVintagePaperTexture(doc, Start, End, Cream, double.NaN)));
        Assert.Equal(Render(static doc => ProceduralTextureLibrary.AddVintagePaperTexture(doc, Start, End, Cream, .18, 42, .85)),
            Render(static doc => ProceduralTextureLibrary.AddVintagePaperTexture(doc, Start, End, Cream, .18, 42, double.NaN)));

        Assert.Equal(Render(static doc => ProceduralTextureLibrary.AddComicHalftoneTexture(doc, Start, End, Ink, Paper)),
            Render(static doc => ProceduralTextureLibrary.AddComicHalftoneTexture(doc, Start, End, Ink, Paper, 12, double.NaN)));
        Assert.Equal(Render(static doc => ProceduralTextureLibrary.AddComicHalftoneTexture(doc, Start, End, Ink, Paper, 12, .38, .45)),
            Render(static doc => ProceduralTextureLibrary.AddComicHalftoneTexture(doc, Start, End, Ink, Paper, 12, .38, double.NaN)));

        Assert.Equal(Render(static doc => ProceduralTextureLibrary.AddBlueprintGridTexture(doc, Start, End)),
            Render(static doc => ProceduralTextureLibrary.AddBlueprintGridTexture(doc, Start, End, 64, 4, null, null, double.NaN)));
    }

    [Fact]
    public void FiniteScalarsOutsideTheirRangeAreClamped()
    {
        Assert.Equal(Render(static doc => ProceduralTextureLibrary.AddBrushedMetalTexture(doc, Start, End, Steel, 1)),
            Render(static doc => ProceduralTextureLibrary.AddBrushedMetalTexture(doc, Start, End, Steel, 9)));
        Assert.Equal(Render(static doc => ProceduralTextureLibrary.AddBrushedMetalTexture(doc, Start, End, Steel, 0)),
            Render(static doc => ProceduralTextureLibrary.AddBrushedMetalTexture(doc, Start, End, Steel, -4)));
        Assert.NotEqual(Render(static doc => ProceduralTextureLibrary.AddBrushedMetalTexture(doc, Start, End, Steel, 1)),
            Render(static doc => ProceduralTextureLibrary.AddBrushedMetalTexture(doc, Start, End, Steel, 0)));

        Assert.Equal(Render(static doc => ProceduralTextureLibrary.AddVintagePaperTexture(doc, Start, End, Cream, 1)),
            Render(static doc => ProceduralTextureLibrary.AddVintagePaperTexture(doc, Start, End, Cream, 5)));

        Assert.Equal(Render(static doc => ProceduralTextureLibrary.AddComicHalftoneTexture(doc, Start, End, Ink, Paper, 12, 1)),
            Render(static doc => ProceduralTextureLibrary.AddComicHalftoneTexture(doc, Start, End, Ink, Paper, 12, 8)));
        Assert.Equal(Render(static doc => ProceduralTextureLibrary.AddComicHalftoneTexture(doc, Start, End, Ink, Paper, 12, .05)),
            Render(static doc => ProceduralTextureLibrary.AddComicHalftoneTexture(doc, Start, End, Ink, Paper, 12, 0)));
    }

    [Fact]
    public void OpacityRidesOnTheLayerNotThePixels()
    {
        var metal = EditorDocument.Create(320, 180);
        var metalLayer = ProceduralTextureLibrary.AddBrushedMetalTexture(metal, Start, End, Steel, .25, 42, .6);
        Assert.NotNull(metalLayer);
        Assert.Equal(.6, metalLayer!.Opacity);
        Assert.True(Inked(Asset(metal, metalLayer)) == metal.Snapshot.Manifest.Width * metal.Snapshot.Manifest.Height);

        // A clamped request lands on the boundary instead of refusing the call.
        var opaque = EditorDocument.Create(320, 180);
        var opaqueLayer = ProceduralTextureLibrary.AddComicHalftoneTexture(opaque, Start, End, Ink, Paper, 12, .38, 9);
        Assert.NotNull(opaqueLayer);
        Assert.Equal(1.0, opaqueLayer!.Opacity);

        var invisible = EditorDocument.Create(320, 180);
        var invisibleLayer = ProceduralTextureLibrary.AddVintagePaperTexture(invisible, Start, End, Cream, .18, 42, -2);
        Assert.NotNull(invisibleLayer);
        Assert.Equal(0.0, invisibleLayer!.Opacity);
        // ...and the stored plate is still a full, valid asset at that opacity.
        ProjectValidator.Validate(invisible.Snapshot.Manifest);
        Assert.True(Inked(Asset(invisible, invisibleLayer)) > 0);
    }

    [Fact]
    public void MetalSheenBrightensTheUpperBand()
    {
        var doc = EditorDocument.Create(320, 180);
        var layer = ProceduralTextureLibrary.AddBrushedMetalTexture(doc, Start, End, Steel);
        Assert.NotNull(layer);
        var plate = Asset(doc, layer!);

        // The upper highlight sits around 30% of the height; the foot of the plate falls into shade.
        double upper = MeanLuminance(plate, 0, 45, plate.Width, 20);
        double lower = MeanLuminance(plate, 0, 155, plate.Width, 20);
        Assert.True(upper > lower + 8, $"The metal sheen did not brighten the upper band ({upper} vs {lower}).");
    }

    [Fact]
    public void PaperGrainAddsPixelTooth()
    {
        var smooth = EditorDocument.Create(320, 180);
        var grained = EditorDocument.Create(320, 180);
        var smoothLayer = ProceduralTextureLibrary.AddVintagePaperTexture(smooth, Start, End, Cream, 0);
        var grainedLayer = ProceduralTextureLibrary.AddVintagePaperTexture(grained, Start, End, Cream, .6);
        Assert.NotNull(smoothLayer);
        Assert.NotNull(grainedLayer);

        Assert.True(NeighborNoise(Asset(grained, grainedLayer!)) > NeighborNoise(Asset(smooth, smoothLayer!)) * 1.5,
            "Grain did not add pixel to tooth to the paper.");
    }

    [Fact]
    public void HalftoneDotsGrowTowardTheDarkSide()
    {
        var doc = EditorDocument.Create(256, 256);
        var layer = ProceduralTextureLibrary.AddComicHalftoneTexture(doc, Start, End, Ink, Paper, 12, .38, 1);
        Assert.NotNull(layer);
        var plate = Asset(doc, layer!);

        // The screen is a shading plate: light in the top left, packed with ink in the bottom right.
        double light = InkFraction(plate, 0);
        double dark = InkFraction(plate, 3 * plate.Height / 4);
        Assert.True(dark > light, $"The halftone tone ramp did not darken toward the bottom ({light} vs {dark}).");
    }

    [Fact]
    public void HalftoneCellSizeChangesTheScreen()
    {
        var fine = EditorDocument.Create(320, 180);
        var coarse = EditorDocument.Create(320, 180);
        var fineLayer = ProceduralTextureLibrary.AddComicHalftoneTexture(fine, Start, End, Ink, Paper, 6, .38);
        var coarseLayer = ProceduralTextureLibrary.AddComicHalftoneTexture(coarse, Start, End, Ink, Paper, 24, .38);
        Assert.NotNull(fineLayer);
        Assert.NotNull(coarseLayer);
        Assert.NotEqual(Asset(fine, fineLayer!).Pixels, Asset(coarse, coarseLayer!).Pixels);
    }

    [Fact]
    public void BlueprintDrawsTheLatticeOnItsOwnPitch()
    {
        var doc = EditorDocument.Create(320, 180);
        var layer = ProceduralTextureLibrary.AddBlueprintGridTexture(doc, Start, End, 64, 4);
        Assert.NotNull(layer);
        var plate = Asset(doc, layer!);

        // Column 64 is a heavy line, column 32 is only a faint subdivision, and both are brighter than
        // the open sheet between them.
        double heavy = ColumnLuminance(plate, 64);
        double faint = ColumnLuminance(plate, 32);
        double open = ColumnLuminance(plate, 40);
        Assert.True(heavy > faint, $"The major lattice is not heavier than the minor one ({heavy} vs {faint}).");
        Assert.True(faint > open, $"The minor lattice is not visible ({faint} vs {open}).");

        var other = EditorDocument.Create(320, 180);
        var otherLayer = ProceduralTextureLibrary.AddBlueprintGridTexture(other, Start, End, 32, 2);
        Assert.NotNull(otherLayer);
        Assert.NotEqual(plate.Pixels, Asset(other, otherLayer!).Pixels);
    }

    [Fact]
    public void BlueprintDropsTheMinorFamilyWhenItsPitchAliases()
    {
        // A 4 pixel major pitch subdivided 16 ways is a quarter-pixel raster; the minor family has to give
        // way instead of flooding the sheet, while the major lattice still draws.
        var doc = EditorDocument.Create(320, 180);
        var layer = ProceduralTextureLibrary.AddBlueprintGridTexture(doc, Start, End, 4, 16);
        Assert.NotNull(layer);
        var plate = Asset(doc, layer!);

        double onLine = ColumnLuminance(plate, 4);
        double between = ColumnLuminance(plate, 2);
        Assert.True(onLine > between, $"The heavy lattice vanished at a fine pitch ({onLine} vs {between}).");
    }

    [Theory]
    [MemberData(nameof(TextureNames))]
    public void CanvasesThatCannotHoldTheSurfaceAreRefused(string texture)
    {
        // A legal manifest can describe a canvas nothing can be rasterized into: the textures must refuse
        // before allocating a byte, instead of throwing out of the pixel budget.
        var wide = OversizedCanvas(30_000, 30_000);
        Assert.Null(Apply(texture, wide, Start, End));
        Assert.Empty(wide.Snapshot.Manifest.Layers);
        Assert.Null(wide.Snapshot.Manifest.Timeline);
        Assert.False(wide.CanUndo);

        var tall = OversizedCanvas(30_000, 9_000);
        Assert.Null(Apply(texture, tall, Start, End));
        Assert.False(tall.CanUndo);
    }

    [Fact]
    public void FullWidthCanvasesStillRenderEveryTexture()
    {
        var doc = EditorDocument.Create(30_000, 1);
        int before = doc.Snapshot.Manifest.Layers.Count;

        foreach (string texture in Textures) Assert.True(Put(texture, doc));
        Assert.Equal(before + Textures.Length, doc.Snapshot.Manifest.Layers.Count);
        AssertClipsInside(doc);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    [Fact]
    public void ExistingTimelineIsExtendedWithoutMovingTheClip()
    {
        var doc = EditorDocument.Create(320, 180);
        Assert.True(doc.SetAnimationSettings(24, 24, true));
        int duration = doc.Snapshot.Manifest.Timeline!.DurationFrames;

        Assert.True(Put("blueprintGrid", doc));
        var timeline = Assert.IsType<ProjectTimeline>(doc.Snapshot.Manifest.Timeline);
        Assert.True(timeline.DurationFrames >= End);
        AssertClipsInside(doc);
        Assert.True(Painted(Frame(doc, End - 1)) > 0);

        Assert.True(doc.Undo());
        Assert.Equal(duration, doc.Snapshot.Manifest.Timeline!.DurationFrames);
    }

    [Theory]
    [InlineData(320, 180)]
    [InlineData(64, 64)]
    public void TexturesStackOnOneDocumentWithoutSharingNames(int width, int height)
    {
        var doc = EditorDocument.Create(width, height);
        int before = doc.Snapshot.Manifest.Layers.Count;
        foreach (string texture in Textures)
            Assert.True(Put(texture, doc));

        ProjectValidator.Validate(doc.Snapshot.Manifest);
        Assert.Equal(before + Textures.Length, doc.Snapshot.Manifest.Layers.Count);
        Assert.Equal(doc.Snapshot.Manifest.Layers.Count, doc.Snapshot.Manifest.Layers.Select(layer => layer.Name).Distinct().Count());
        AssertClipsInside(doc);
    }

    [Theory]
    [MemberData(nameof(TextureNames))]
    public void TheReturnedHandleIsSelectedStoredAndClipped(string texture)
    {
        var doc = EditorDocument.Create(320, 180);
        var created = Apply(texture, doc, Start, End);
        Assert.NotNull(created);
        var layer = created!;

        // The layer a texture hands back is the one the caller works with: it is selected, its pixels are
        // in the document, it is an ordinary raster layer, and its own clip is exactly the window.
        Assert.Equal(layer.Id, doc.Snapshot.Manifest.ActiveLayerId);
        Assert.True(doc.Snapshot.Images.ContainsKey(layer.Id));
        Assert.False(layer.IsGroupOrFalse);
        Assert.Equal(LayerBlendMode.Normal, layer.BlendMode);
        Assert.Equal(doc.Snapshot.Manifest.Width, layer.Transform.Size.Width);
        Assert.Equal(doc.Snapshot.Manifest.Height, layer.Transform.Size.Height);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        var timeline = Assert.IsType<ProjectTimeline>(doc.Snapshot.Manifest.Timeline);
        var track = Assert.Single(timeline.Tracks, candidate => candidate.LayerId == layer.Id);
        Assert.Equal(Start, track.InFrame);
        Assert.Equal(End, track.OutFrame);
    }

    // --- Local helpers ---

    /// <summary>Renders one texture call on a fresh canvas and returns the middle frame's bytes.</summary>
    private static byte[] Render(Func<EditorDocument, ProjectLayerRecord?> apply)
    {
        var doc = EditorDocument.Create(320, 180);
        Assert.NotNull(apply(doc));
        return FrameBytes(doc, Mid);
    }

    /// <summary>Mean absolute luminance step between horizontally adjacent pixels: the plate's tooth.</summary>
    private static double NeighborNoise(Surface surface)
    {
        long total = 0;
        long steps = 0;
        for (int y = 0; y < surface.Height; y++)
            for (int x = 1; x < surface.Width; x++)
            {
                int index = y * surface.Stride + x * 4;
                total += Math.Abs(surface.Pixels[index] - surface.Pixels[index - 4]);
                steps++;
            }
        return steps == 0 ? 0 : total / (double)steps;
    }

    /// <summary>Mean luminance of one raster column, over every row.</summary>
    private static double ColumnLuminance(Surface surface, int x)
    {
        long total = 0;
        for (int y = 0; y < surface.Height; y++)
        {
            int index = y * surface.Stride + x * 4;
            total += surface.Pixels[index] + surface.Pixels[index + 1] + surface.Pixels[index + 2];
        }
        return total / (3.0 * surface.Height);
    }
}
