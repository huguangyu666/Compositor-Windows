using Compositor.Core;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// Coverage for <see cref="MaskFeatherAndMorphologyLibrary"/>: an erosion pulls a matte in by exactly the radius and
/// takes the half-covered fringe with it, a dilation pushes it out, a feather spreads a hard cut into a ramp that
/// crosses it symmetrically, a choke decides the ambiguous middle of an edge one way or the other, and an inversion
/// swaps what is kept for what is cut. Every one of them leaves RGB alone, runs in place, is the identity at radius
/// zero and holds its border instead of dissolving against it.
/// <para>
/// The layer path is covered the way the other in-place libraries are: one refinement publishes exactly one Undo,
/// which restores the previous asset and leaves a manifest <see cref="ProjectValidator.Validate"/> accepts; the
/// premultiplied storage is unpremultiplied and premultiplied back, so a semi-covered pixel keeps its color and no
/// channel ends up brighter than its coverage; a refinement that would move no byte publishes nothing; and an
/// unknown operation, a radius off its range, a collapsed choke band, a folder, an adjustment row, a locked layer and
/// an unknown id are all refused without touching the document.
/// </para>
/// </summary>
public sealed class MaskFeatherAndMorphologyLibraryTests
{
    private const int Width = 24;
    private const int Height = 20;

    /// <summary>The plate's subject color, opaque where the matte covers and carried under the clear pixels too so a
    /// refinement that moved RGB would be visible.</summary>
    private static readonly (byte Red, byte Green, byte Blue) Subject = (200, 120, 40);

    // --- Pixel helpers ---

    /// <summary>A tightly packed RGBA8 picture of one straight color at one coverage.</summary>
    private static byte[] Solid(int width, int height, (byte Red, byte Green, byte Blue) color, byte alpha = 255)
    {
        var rgba = new byte[width * height * 4];
        for (int index = 0; index < width * height; index++)
        {
            rgba[index * 4] = color.Red;
            rgba[index * 4 + 1] = color.Green;
            rgba[index * 4 + 2] = color.Blue;
            rgba[index * 4 + 3] = alpha;
        }
        return rgba;
    }

    /// <summary>
    /// A straight picture of <paramref name="color"/> whose matte is a rectangle inset by
    /// <paramref name="inset"/> pixels: fully covered inside, clear outside, with no partial coverage anywhere.
    /// </summary>
    private static byte[] Plate(int width, int height, int inset, (byte Red, byte Green, byte Blue) color)
    {
        var rgba = Solid(width, height, color);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                bool covered = x >= inset && x < width - inset && y >= inset && y < height - inset;
                rgba[(y * width + x) * 4 + 3] = covered ? (byte)255 : (byte)0;
            }
        }
        return rgba;
    }

    /// <summary>A straight picture whose matte is a linear ramp from clear to covered across the columns.</summary>
    private static byte[] Ramp(int width, int height, (byte Red, byte Green, byte Blue) color)
    {
        var rgba = Solid(width, height, color);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
                rgba[(y * width + x) * 4 + 3] = (byte)(width == 1 ? 255 : x * 255 / (width - 1));
        }
        return rgba;
    }

    /// <summary>One pixel's coverage, in a tightly packed picture.</summary>
    private static int Alpha(byte[] rgba, int width, int x, int y) => rgba[(y * width + x) * 4 + 3];

    /// <summary>One pixel's coverage, in a layer's stored grid.</summary>
    private static int Alpha(Surface surface, int x, int y) => surface.Pixels[y * surface.Stride + x * 4 + 3];

    /// <summary>How many pixels of a tightly packed picture the matte leaves fully covered.</summary>
    private static int Opaque(byte[] rgba) => rgba.Where((_, index) => index % 4 == 3).Count(alpha => alpha == 255);

    /// <summary>How many pixels of a layer's stored grid the matte leaves fully covered.</summary>
    private static int Opaque(Surface surface) =>
        surface.Pixels.Where((_, index) => index % 4 == 3).Count(alpha => alpha == 255);

    /// <summary>
    /// The opaque count an erosion of a plate leaves: the inset rectangle loses a band of the radius on every side,
    /// and nothing else was covered to begin with.
    /// </summary>
    private static int OpaqueAfterErode(int width, int height, int inset, int radius) =>
        Erased(width, height, inset + radius);

    /// <summary>The opaque count a dilation of a plate leaves: the inset rectangle gains the radius on every side.</summary>
    private static int OpaqueAfterDilate(int width, int height, int inset, int radius) =>
        Erased(width, height, Math.Max(0, inset - radius));

    /// <summary>The pixel count of the rectangle inset by <paramref name="inset"/>, or zero when it collapses.</summary>
    private static int Erased(int width, int height, int inset)
    {
        int across = width - 2 * inset, down = height - 2 * inset;
        return across <= 0 || down <= 0 ? 0 : across * down;
    }

    /// <summary>Runs one refinement between two buffers and hands back the result.</summary>
    private static (byte[] Dest, AlphaRefineStats Stats) Refine(
        byte[] source,
        int width,
        int height,
        AlphaMorphologyOperation operation,
        int radius,
        double lowCut = MaskFeatherAndMorphologyLibrary.DefaultLowCut,
        double highCut = MaskFeatherAndMorphologyLibrary.DefaultHighCut)
    {
        var dest = new byte[source.Length];
        var stats = MaskFeatherAndMorphologyLibrary.ApplyAlphaRefineRgba(
            source, dest, width, height, operation, radius, lowCut, highCut);
        return (dest, stats);
    }

    /// <summary>The RGB bytes of a tightly packed picture, four channels flattened, so a test can compare colors.</summary>
    private static byte[] ColorBytes(byte[] rgba) =>
        [.. rgba.Where((_, index) => index % 4 != 3)];

    // --- Morphology ---

    [Fact]
    public void AnErosionPullsTheOpaqueRegionInByTheRadius()
    {
        const int inset = 4, radius = 3;
        var source = Plate(Width, Height, inset, Subject);

        var (dest, stats) = Refine(source, Width, Height, AlphaMorphologyOperation.Erode, radius);

        // The matte loses exactly a band of the radius: the interior is covered, the band that was covered is not, and
        // a binary matte has no partial coverage to leave behind.
        Assert.Equal(OpaqueAfterErode(Width, Height, inset, radius), stats.OpaquePixels);
        Assert.Equal(Width * Height - stats.OpaquePixels, stats.TransparentPixels);
        Assert.Equal(0, stats.PartialPixels);
        Assert.Equal(stats.OpaquePixels, Opaque(dest));

        int middle = Height / 2;
        Assert.Equal(255, Alpha(dest, Width, Width / 2, middle));
        // The outermost row and column of the rectangle used to be covered; after erosion they are the fringe that is
        // gone, and nothing past them comes back.
        Assert.Equal(0, Alpha(dest, Width, inset, middle));
        Assert.Equal(0, Alpha(dest, Width, inset + radius - 1, middle));
        Assert.Equal(255, Alpha(dest, Width, inset + radius, middle));
        Assert.Equal(0, Alpha(dest, Width, Width / 2, inset));
        Assert.Equal(255, Alpha(dest, Width, Width / 2, inset + radius));
    }

    [Fact]
    public void ADilationPushesTheOpaqueRegionOutByTheRadius()
    {
        const int inset = 4, radius = 2;
        var source = Plate(Width, Height, inset, Subject);

        var (dest, stats) = Refine(source, Width, Height, AlphaMorphologyOperation.Dilate, radius);

        Assert.Equal(OpaqueAfterDilate(Width, Height, inset, radius), stats.OpaquePixels);
        Assert.Equal(Width * Height - stats.OpaquePixels, stats.TransparentPixels);
        Assert.Equal(0, stats.PartialPixels);
        Assert.True(stats.OpaquePixels > Opaque(source), "a dilation covers more than it was handed");

        int middle = Height / 2;
        Assert.Equal(255, Alpha(dest, Width, inset - 1, middle));
        Assert.Equal(255, Alpha(dest, Width, inset - radius, middle));
        Assert.Equal(0, Alpha(dest, Width, inset - radius - 1, middle));
    }

    [Fact]
    public void AMatteHoldsItsBorderInsteadOfDissolvingAgainstIt()
    {
        // A frame that is fully covered to every edge: the border pixel is carried outward, so the erosion finds
        // nothing to cut and the dilation has nothing to add. Without the clamp both would fade along the frame.
        var opaque = Solid(9, 7, Subject);
        var (eroded, erodeStats) = Refine(opaque, 9, 7, AlphaMorphologyOperation.Erode, 2);
        var (dilated, dilateStats) = Refine(opaque, 9, 7, AlphaMorphologyOperation.Dilate, 2);

        Assert.Equal(opaque, eroded);
        Assert.Equal(opaque, dilated);
        Assert.Equal(9 * 7, erodeStats.OpaquePixels);
        Assert.Equal(0, erodeStats.ChangedPixels);
        Assert.Equal(0, dilateStats.ChangedPixels);

        // And an empty matte stays empty under both, however wide the window is.
        var clear = Solid(9, 7, Subject, alpha: 0);
        Assert.Equal(clear, Refine(clear, 9, 7, AlphaMorphologyOperation.Erode, 2).Dest);
        Assert.Equal(clear, Refine(clear, 9, 7, AlphaMorphologyOperation.Dilate, 2).Dest);
    }

    // --- Feather ---

    [Fact]
    public void AFeatherSpreadsAHardCutIntoASmoothRamp()
    {
        const int radius = 3, edge = 10;
        var source = Solid(Width, Height, Subject);
        for (int y = 0; y < Height; y++)
            for (int x = edge; x < Width; x++)
                source[(y * Width + x) * 4 + 3] = 0;

        var (dest, stats) = Refine(source, Width, Height, AlphaMorphologyOperation.Feather, radius);

        // The step becomes a ramp of 2 * radius columns straddling it: covered up to the first one, clear after the
        // last, and monotone in between, so the edge really is a gradient rather than a staircase with soft corners.
        int middle = Height / 2;
        int[] alphas = [.. Enumerable.Range(0, Width).Select(x => Alpha(dest, Width, x, middle))];
        for (int x = 1; x < Width; x++)
            Assert.True(alphas[x] <= alphas[x - 1], $"coverage rose from {alphas[x - 1]} to {alphas[x]} at column {x}");
        Assert.Equal(255, alphas[edge - radius - 1]);
        Assert.Equal(0, alphas[edge + radius]);
        Assert.Equal(2 * radius * Height, stats.PartialPixels);
        Assert.True(stats.ChangedPixels > 0);
        // The ramp crosses the original cut, which is what keeps the matte covering the same area it used to.
        Assert.InRange(alphas[edge], 1, 254);

        // Only coverage moved: every RGB byte is the color the plate arrived with.
        Assert.Equal(ColorBytes(source), ColorBytes(dest));
    }

    [Fact]
    public void AFeatherLeavesAFullyCoveredFrameFullyCovered()
    {
        var opaque = Solid(11, 9, Subject);

        var (dest, stats) = Refine(opaque, 11, 9, AlphaMorphologyOperation.Feather, 4);

        // Averaging against the repeated edge pixel is what keeps a full-frame matte at 255 instead of darkening it
        // against an imaginary transparent margin.
        Assert.Equal(opaque, dest);
        Assert.Equal(11 * 9, stats.OpaquePixels);
        Assert.Equal(0, stats.PartialPixels);
        Assert.Equal(0, stats.ChangedPixels);
    }

    // --- Choke ---

    [Fact]
    public void AChokeHardensTheAmbiguousMiddleOfAnEdge()
    {
        var source = Ramp(Width, Height, Subject);
        int before = Ramp(Width, Height, Subject).Where((_, index) => index % 4 == 3).Count(alpha => alpha is > 0 and < 255);

        var (dest, stats) = Refine(source, Width, Height, AlphaMorphologyOperation.Choke, radius: 0);

        // Everything under the low cut is decided clear and everything over the high cut is decided solid, so the
        // gradient shrinks to the band between them and the matte pulls inward at the same time.
        Assert.Equal(0, Alpha(dest, Width, 0, 0));
        Assert.Equal(0, Alpha(dest, Width, Width / 5, 0));
        Assert.Equal(255, Alpha(dest, Width, Width - 1, 0));
        Assert.True(stats.PartialPixels < before, $"the choke left {stats.PartialPixels} of {before} partial pixels");
        Assert.True(stats.OpaquePixels > source.Where((_, index) => index % 4 == 3).Count(alpha => alpha == 255));
        Assert.Equal(ColorBytes(source), ColorBytes(dest));

        // A single pixel at each side of the published band pins the curve: 0.2 lands exactly on clear, 0.8 exactly
        // on solid, and both ends of the ramp are untouched.
        var pairs = new[] { (Coverage: 51, Expected: 0), (Coverage: 204, Expected: 255) };
        foreach (var (coverage, expected) in pairs)
        {
            var pixel = Solid(1, 1, Subject, (byte)coverage);
            var (one, _) = Refine(pixel, 1, 1, AlphaMorphologyOperation.Choke, radius: 0);
            Assert.Equal(expected, one[3]);
        }
    }

    // --- Invert ---

    [Fact]
    public void AnInversionSwapsKeptCoverageForCutCoverage()
    {
        var source = Plate(Width, Height, inset: 4, Subject);

        var (dest, stats) = Refine(source, Width, Height, AlphaMorphologyOperation.Invert, radius: 0);

        for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
                Assert.Equal(255 - Alpha(source, Width, x, y), Alpha(dest, Width, x, y));
        Assert.Equal(Opaque(source), Width * Height - Opaque(dest));
        Assert.Equal(Width * Height, stats.ChangedPixels);
        Assert.Equal(ColorBytes(source), ColorBytes(dest));

        // Inverting back is the identity, which is what makes the operation its own undo.
        Assert.Equal(source, Refine(dest, Width, Height, AlphaMorphologyOperation.Invert, radius: 0).Dest);
    }

    // --- Shared promises ---

    [Fact]
    public void EveryRefinementLeavesTheColorOfEveryPixelAlone()
    {
        var source = Plate(Width, Height, inset: 4, Subject);
        var colors = ColorBytes(source);

        foreach (var operation in Enum.GetValues<AlphaMorphologyOperation>())
        {
            var (dest, _) = Refine(source, Width, Height, operation, radius: 2);
            Assert.Equal(colors, ColorBytes(dest));
        }
    }

    [Fact]
    public void EveryRefinementCanRunInPlaceOnOneBuffer()
    {
        var source = Plate(Width, Height, inset: 4, Subject);

        foreach (var operation in Enum.GetValues<AlphaMorphologyOperation>())
        {
            var inPlace = (byte[])source.Clone();
            var (separate, expected) = Refine(source, Width, Height, operation, radius: 2);
            var stats = MaskFeatherAndMorphologyLibrary.ApplyAlphaRefineRgba(
                inPlace, inPlace.AsSpan(), Width, Height, operation, 2);
            Assert.Equal(separate, inPlace);
            Assert.Equal(expected, stats);
        }
    }

    [Fact]
    public void AZeroRadiusIsTheIdentityForEveryOperationThatTakesOne()
    {
        var source = Plate(Width, Height, inset: 4, Subject);

        foreach (var operation in new[]
        {
            AlphaMorphologyOperation.Erode, AlphaMorphologyOperation.Dilate, AlphaMorphologyOperation.Feather,
        })
        {
            var (dest, stats) = Refine(source, Width, Height, operation, radius: 0);
            Assert.Equal(source, dest);
            Assert.Equal(0, stats.ChangedPixels);
        }
    }

    [Fact]
    public void TheParsedNamesCoverEveryAdvertisedSpelling()
    {
        foreach (var operation in Enum.GetValues<AlphaMorphologyOperation>())
        {
            string name = MaskFeatherAndMorphologyLibrary.Name(operation);
            Assert.True(MaskFeatherAndMorphologyLibrary.TryParseName(name, out var parsed));
            Assert.Equal(operation, parsed);
            // Case and surrounding whitespace are not part of the name.
            Assert.True(MaskFeatherAndMorphologyLibrary.TryParseName("  " + name.ToUpperInvariant() + " ",
                out var shouted));
            Assert.Equal(operation, shouted);
        }

        Assert.True(MaskFeatherAndMorphologyLibrary.TryParseName("shrink", out var shrink));
        Assert.Equal(AlphaMorphologyOperation.Erode, shrink);
        Assert.True(MaskFeatherAndMorphologyLibrary.TryParseName("expand", out var expand));
        Assert.Equal(AlphaMorphologyOperation.Dilate, expand);
        Assert.True(MaskFeatherAndMorphologyLibrary.TryParseName("soften", out var soften));
        Assert.Equal(AlphaMorphologyOperation.Feather, soften);
        Assert.True(MaskFeatherAndMorphologyLibrary.TryParseName("harden", out var harden));
        Assert.Equal(AlphaMorphologyOperation.Choke, harden);
        Assert.False(MaskFeatherAndMorphologyLibrary.TryParseName("sharpen-the-other-way", out _));
        Assert.False(MaskFeatherAndMorphologyLibrary.TryParseName(null, out _));
        Assert.False(MaskFeatherAndMorphologyLibrary.TryParseName("   ", out _));
    }

    [Fact]
    public void IllegalArgumentsAreRefusedWithTheFieldThatIsWrong()
    {
        var source = Solid(2, 2, Subject);
        var dest = new byte[source.Length];

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            MaskFeatherAndMorphologyLibrary.ErodeAlphaRgba(source, dest, 0, 2, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            MaskFeatherAndMorphologyLibrary.DilateAlphaRgba(source, dest, 2, 0, 1));
        Assert.Throws<ArgumentException>(() =>
            MaskFeatherAndMorphologyLibrary.FeatherAlphaRgba(source.AsSpan(1), dest, 2, 2, 1));
        Assert.Throws<ArgumentException>(() =>
            MaskFeatherAndMorphologyLibrary.FeatherAlphaRgba(source, dest.AsSpan(1), 2, 2, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            MaskFeatherAndMorphologyLibrary.ErodeAlphaRgba(source, dest, 2, 2, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            MaskFeatherAndMorphologyLibrary.DilateAlphaRgba(source, dest, 2, 2, MaskFeatherAndMorphologyLibrary.MaxRadius + 1));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            MaskFeatherAndMorphologyLibrary.ChokeAlphaRgba(source, dest, 2, 2, lowCut: double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            MaskFeatherAndMorphologyLibrary.ChokeAlphaRgba(source, dest, 2, 2, lowCut: 1.5));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            MaskFeatherAndMorphologyLibrary.ChokeAlphaRgba(source, dest, 2, 2, highCut: -0.1));
        Assert.Throws<ArgumentException>(() =>
            MaskFeatherAndMorphologyLibrary.ChokeAlphaRgba(source, dest, 2, 2, lowCut: 0.6, highCut: 0.4));
        Assert.Throws<ArgumentException>(() =>
            MaskFeatherAndMorphologyLibrary.ChokeAlphaRgba(source, dest, 2, 2, lowCut: 0.5, highCut: 0.5));
        // A dial an operation does not read is not validated, so a radius alongside an inversion is accepted.
        var (inverted, _) = Refine(source, 2, 2, AlphaMorphologyOperation.Invert,
            radius: MaskFeatherAndMorphologyLibrary.MaxRadius + 1);
        Assert.All(inverted.Where((_, index) => index % 4 == 3), alpha => Assert.Equal(0, alpha));
    }

    // --- Layer integration ---

    /// <summary>A plate as a layer stores it: the inset rectangle is opaque, every other pixel is all zeroes.</summary>
    private static Surface PlateSurface(int width, int height, int inset, (byte Red, byte Green, byte Blue) color)
    {
        var surface = new Surface(width, height);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                if (x < inset || x >= width - inset || y < inset || y >= height - inset) continue;
                int at = y * surface.Stride + x * 4;
                surface.Pixels[at] = color.Red;
                surface.Pixels[at + 1] = color.Green;
                surface.Pixels[at + 2] = color.Blue;
                surface.Pixels[at + 3] = 255;
            }
        }
        return surface;
    }

    [Fact]
    public void OneErosionOnALayerCutsTheFringeAndOneUndoPutsItBack()
    {
        var doc = EditorDocument.Create(Width, Height);
        var layer = doc.ImportImage(PlateSurface(Width, Height, inset: 4, Subject), "CutOut");
        var before = doc.Snapshot.Images[layer.Id];
        var beforeBytes = (byte[])before.Pixels.Clone();
        int layers = doc.Snapshot.Manifest.Layers.Count;

        var result = MaskFeatherAndMorphologyLibrary.ApplyAlphaRefineToLayer(doc, layer.Id, "erode", radiusPx: 3);

        Assert.NotNull(result);
        Assert.True(result!.Changed);
        Assert.Equal(layer.Id, result.LayerId);
        Assert.Equal(AlphaMorphologyOperation.Erode, result.Operation);
        Assert.Equal(3, result.RadiusPx);
        Assert.Equal(Width, result.Width);
        Assert.Equal(Height, result.Height);
        Assert.Equal(OpaqueAfterErode(Width, Height, 4, 3), result.Stats.OpaquePixels);

        var eroded = doc.Snapshot.Images[layer.Id];
        Assert.NotSame(before, eroded);
        int middle = Height / 2;
        Assert.Equal(0, Alpha(eroded, 4, middle));       // the outermost row of the matte: the fringe, now cut
        Assert.Equal(255, Alpha(eroded, 7, middle));     // what the erosion left: the pre-band, fully covered
        // A cut pixel is stored as all zeroes, so no sampler can drag its old color back in as a light rim.
        int fringe = middle * eroded.Stride + 4 * 4;
        Assert.Equal(0, eroded.Pixels[fringe]);
        Assert.Equal(0, eroded.Pixels[fringe + 1]);
        Assert.Equal(0, eroded.Pixels[fringe + 2]);
        // A pixel the erosion kept is byte-identical: at full coverage the unpremultiply round trip is exact.
        int kept = middle * eroded.Stride + 10 * 4;
        Assert.Equal(Subject.Red, eroded.Pixels[kept]);
        Assert.Equal(Subject.Green, eroded.Pixels[kept + 1]);
        Assert.Equal(Subject.Blue, eroded.Pixels[kept + 2]);
        Assert.Equal(255, eroded.Pixels[kept + 3]);

        // One published step, labelled for what it did.
        Assert.Equal("MaskMorphology", doc.HistoryStates.Single(state => state.IsCurrent).Operation);
        ProjectValidator.Validate(doc.Snapshot.Manifest);

        Assert.True(doc.CanUndo);
        Assert.True(doc.Undo());
        Assert.Equal(layers, doc.Snapshot.Manifest.Layers.Count);
        Assert.Same(before, doc.Snapshot.Images[layer.Id]);
        Assert.Equal(beforeBytes, doc.Snapshot.Images[layer.Id].Pixels);
        Assert.Equal("ImportImage", doc.HistoryStates.Single(state => state.IsCurrent).Operation);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    [Fact]
    public void ASemiCoveredLayerPixelKeepsItsColorThroughARefinement()
    {
        // Premultiplied 100/50/25 at alpha 200: a pixel whose straight color is 128/64/32.
        var doc = EditorDocument.Create(4, 4);
        var surface = new Surface(4, 4);
        for (int index = 0; index < 16; index++)
        {
            surface.Pixels[index * 4] = 100;
            surface.Pixels[index * 4 + 1] = 50;
            surface.Pixels[index * 4 + 2] = 25;
            surface.Pixels[index * 4 + 3] = 200;
        }
        var layer = doc.ImportImage(surface, "HalfCovered");

        var result = MaskFeatherAndMorphologyLibrary.ApplyAlphaRefineToLayer(doc, layer.Id, "invert");

        Assert.NotNull(result);
        Assert.True(result!.Changed);
        var refined = doc.Snapshot.Images[layer.Id];
        // Inverted coverage is 55, and the color is premultiplied back into it rather than left brighter than it.
        Assert.Equal(55, refined.Pixels[3]);
        Assert.InRange(refined.Pixels[0], 27, 28);
        Assert.InRange(refined.Pixels[1], 13, 14);
        Assert.InRange(refined.Pixels[2], 6, 7);
        for (int index = 0; index < 16; index++)
        {
            int at = index * 4, alpha = refined.Pixels[at + 3];
            Assert.True(refined.Pixels[at] <= alpha && refined.Pixels[at + 1] <= alpha && refined.Pixels[at + 2] <= alpha,
                "no channel may be brighter than the coverage under it");
        }
        // The straight color comes back within a couple of bytes of the 127.5/63.75/31.875 it arrived with, which is
        // the whole promise: refining coverage never repaints the subject.
        Assert.InRange(refined.Pixels[0] * 255.0 / refined.Pixels[3], 127.5 - 3, 127.5 + 3);
        Assert.InRange(refined.Pixels[1] * 255.0 / refined.Pixels[3], 63.75 - 3, 63.75 + 3);
        Assert.InRange(refined.Pixels[2] * 255.0 / refined.Pixels[3], 31.875 - 3, 31.875 + 3);
    }

    [Fact]
    public void ARefinementThatChangesNothingPublishesNothing()
    {
        var doc = EditorDocument.Create(16, 12);
        var layer = doc.ImportImage(PlateSurface(16, 12, inset: 2, Subject), "CutOut");
        var before = doc.Snapshot.Images[layer.Id];
        int states = doc.HistoryStates.Count;

        // Identity: radius zero moves no coverage, so there is nothing for the history to remember.
        var identity = MaskFeatherAndMorphologyLibrary.ApplyAlphaRefineToLayer(doc, layer.Id, "feather", radiusPx: 0);

        Assert.NotNull(identity);
        Assert.False(identity!.Changed);
        Assert.Equal(0, identity.Stats.ChangedPixels);
        Assert.Same(before, doc.Snapshot.Images[layer.Id]);
        Assert.Equal(states, doc.HistoryStates.Count);

        // A full-frame opaque matte is another no-op: the feather holds the border, so not one alpha byte moves.
        var full = EditorDocument.Create(8, 8);
        var framed = full.ImportImage(new Surface(8, 8), "Full");
        full.ReplaceLayerImage(framed.Id, SolidSurface(8, 8, Subject));
        var filled = full.Snapshot.Images[framed.Id];
        int filledStates = full.HistoryStates.Count;

        var unchanged = MaskFeatherAndMorphologyLibrary.ApplyAlphaRefineToLayer(full, framed.Id, "feather", radiusPx: 3);

        Assert.NotNull(unchanged);
        Assert.False(unchanged!.Changed);
        Assert.Same(filled, full.Snapshot.Images[framed.Id]);
        Assert.Equal(filledStates, full.HistoryStates.Count);
    }

    [Fact]
    public void ChokeAndInvertReportTheRadiusTheyDidNotUse()
    {
        var doc = EditorDocument.Create(16, 12);
        var layer = doc.ImportImage(PlateSurface(16, 12, inset: 2, Subject), "CutOut");

        // Neither operation looks at a neighborhood, so neither reads the radius — an agent can pass its default
        // through without being refused for it — and the reply says which radius was really used.
        var choked = MaskFeatherAndMorphologyLibrary.ApplyAlphaRefineToLayer(doc, layer.Id, "choke", radiusPx: 7);
        Assert.NotNull(choked);
        Assert.Equal(AlphaMorphologyOperation.Choke, choked!.Operation);
        Assert.Equal(0, choked.RadiusPx);

        var inverted = MaskFeatherAndMorphologyLibrary.ApplyAlphaRefineToLayer(doc, layer.Id, "invert", radiusPx: 7);
        Assert.NotNull(inverted);
        Assert.Equal(AlphaMorphologyOperation.Invert, inverted!.Operation);
        Assert.Equal(0, inverted.RadiusPx);
    }

    [Fact]
    public void RefusalsLeaveTheDocumentAlone()
    {
        var doc = EditorDocument.Create(16, 12);
        var layer = doc.ImportImage(PlateSurface(16, 12, inset: 2, Subject), "CutOut");
        var before = doc.Snapshot.Images[layer.Id];
        var beforeBytes = (byte[])before.Pixels.Clone();
        var adjustment = doc.AddAdjustment(AdjustmentKind.Bloom);

        Assert.Null(MaskFeatherAndMorphologyLibrary.ApplyAlphaRefineToLayer(doc, Guid.NewGuid(), "erode"));
        Assert.Null(MaskFeatherAndMorphologyLibrary.ApplyAlphaRefineToLayer(doc, adjustment.Id, "erode"));

        doc.SetLayerLocks(layer.Id, LayerLocks.Pixels);
        Assert.Null(MaskFeatherAndMorphologyLibrary.ApplyAlphaRefineToLayer(doc, layer.Id, "erode"));
        doc.SetLayerLocks(layer.Id, LayerLocks.Transparency);
        Assert.Null(MaskFeatherAndMorphologyLibrary.ApplyAlphaRefineToLayer(doc, layer.Id, "invert"));
        doc.SetLayerLocks(layer.Id, LayerLocks.None);

        // A request that cannot be read is refused before any pixel is touched, with the field that is wrong.
        Assert.Throws<ArgumentException>(() =>
            MaskFeatherAndMorphologyLibrary.ApplyAlphaRefineToLayer(doc, layer.Id, "polish"));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            MaskFeatherAndMorphologyLibrary.ApplyAlphaRefineToLayer(doc, layer.Id, "erode", radiusPx: -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => MaskFeatherAndMorphologyLibrary.ApplyAlphaRefineToLayer(
            doc, layer.Id, "feather", radiusPx: MaskFeatherAndMorphologyLibrary.MaxRadius + 1));
        Assert.Throws<ArgumentException>(() => MaskFeatherAndMorphologyLibrary.ApplyAlphaRefineToLayer(
            doc, layer.Id, "choke", lowCut: 0.9, highCut: 0.5));
        Assert.Throws<ArgumentOutOfRangeException>(() => MaskFeatherAndMorphologyLibrary.ApplyAlphaRefineToLayer(
            doc, layer.Id, "choke", lowCut: 0.2, highCut: 1.5));

        Assert.Same(before, doc.Snapshot.Images[layer.Id]);
        Assert.Equal(beforeBytes, doc.Snapshot.Images[layer.Id].Pixels);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
    }

    /// <summary>A surface of one opaque color, the way a layer's pixels are stored.</summary>
    private static Surface SolidSurface(int width, int height, (byte Red, byte Green, byte Blue) color)
    {
        var surface = new Surface(width, height);
        for (int index = 0; index < width * height; index++)
        {
            surface.Pixels[index * 4] = color.Red;
            surface.Pixels[index * 4 + 1] = color.Green;
            surface.Pixels[index * 4 + 2] = color.Blue;
            surface.Pixels[index * 4 + 3] = 255;
        }
        return surface;
    }
}
