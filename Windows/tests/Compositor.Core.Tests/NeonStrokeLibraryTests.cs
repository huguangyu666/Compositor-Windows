using Compositor.Core;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// Audit coverage for <see cref="NeonStrokeLibrary"/> on transparent foreground cutouts: the ink of
/// every finish lands in the region the source left transparent and nowhere else, the band reaches the
/// requested distance and fades out inside the grown surface instead of being clipped by it, the source
/// layer and its pixels come through byte for byte, the grown sibling takes the row directly below the
/// source, and the whole finish is exactly one Undo. A second group proves every malformed request is
/// refused before the document is touched.
/// </summary>
public sealed class NeonStrokeLibraryTests
{
    private const int CanvasWidth = 160;
    private const int CanvasHeight = 120;

    /// <summary>The cutout the fixtures stage: a hard-edged disc, so "originally transparent" is exact.</summary>
    private const int SourceSize = 64;
    private const double DiscRadius = 15;
    private const int SourceOriginX = 48;
    private const int SourceOriginY = 28;

    private static readonly ColorRgba ComicInk = new(.06, .32, .88);
    private static readonly ColorRgba Amber = new(1, .58, .18);

    // ---- fixtures ----

    /// <summary>
    /// A transparent-cornered disc: opaque saturated pixels inside <see cref="DiscRadius"/> of the
    /// surface's center and nothing at all outside it. The alpha step is deliberate — a hard silhouette
    /// makes "was this pixel transparent before?" a yes-or-no question for the assertions below.
    /// </summary>
    private static Surface Disc()
    {
        var surface = new Surface(SourceSize, SourceSize);
        double center = SourceSize / 2.0;
        for (int y = 0; y < SourceSize; y++)
        {
            for (int x = 0; x < SourceSize; x++)
            {
                double dx = x + .5 - center, dy = y + .5 - center;
                if (dx * dx + dy * dy > DiscRadius * DiscRadius) continue;
                int index = y * surface.Stride + x * 4;
                surface.Pixels[index] = 200;
                surface.Pixels[index + 1] = 60;
                surface.Pixels[index + 2] = 40;
                surface.Pixels[index + 3] = 255;
            }
        }
        return surface;
    }

    /// <summary>A canvas with the disc cutout staged as a normal layer above the background.</summary>
    private static (EditorDocument Document, ProjectLayerRecord Cutout) Stage()
    {
        var document = EditorDocument.Create(CanvasWidth, CanvasHeight);
        var cutout = document.ImportImage(Disc(), "Cutout");
        cutout.Transform = new LayerTransform
        {
            Origin = new PointD(SourceOriginX, SourceOriginY),
            Size = new SizeD(SourceSize, SourceSize),
        };
        return (document, cutout);
    }

    private static Surface Frame(EditorDocument document) =>
        new CanvasCompositor(AnimationEvaluator.Evaluate(document.Snapshot, 0)).Render();

    private static byte[] FrameBytes(EditorDocument document) => [.. Frame(document).Pixels];

    private static HashSet<Guid> LayerIds(EditorDocument document) =>
        [.. document.Snapshot.Manifest.Layers.Select(layer => layer.Id)];

    private static (byte R, byte G, byte B, byte A) PixelAt(Surface surface, int x, int y)
    {
        int index = y * surface.Stride + x * 4;
        return (surface.Pixels[index], surface.Pixels[index + 1], surface.Pixels[index + 2], surface.Pixels[index + 3]);
    }

    private static int AlphaAt(Surface surface, int x, int y) =>
        x < 0 || y < 0 || x >= surface.Width || y >= surface.Height ? 0 : surface.Pixels[y * surface.Stride + x * 4 + 3];

    /// <summary>Pixels carrying any ink in a rectangle of a generated surface.</summary>
    private static int InkIn(Surface surface, int left, int top, int width, int height)
    {
        int inked = 0;
        for (int y = Math.Max(0, top); y < Math.Min(surface.Height, top + height); y++)
            for (int x = Math.Max(0, left); x < Math.Min(surface.Width, left + width); x++)
                if (AlphaAt(surface, x, y) != 0) inked++;
        return inked;
    }

    /// <summary>Asserts the four edges of a grown surface carry no ink, so nothing was cut off by it.</summary>
    private static void AssertFadedInsideItsOwnSurface(Surface surface)
    {
        Assert.Equal(0, InkIn(surface, 0, 0, surface.Width, 1));
        Assert.Equal(0, InkIn(surface, 0, surface.Height - 1, surface.Width, 1));
        Assert.Equal(0, InkIn(surface, 0, 0, 1, surface.Height));
        Assert.Equal(0, InkIn(surface, surface.Width - 1, 0, 1, surface.Height));
        Assert.True(InkIn(surface, 0, 0, surface.Width, surface.Height) > 0, "The finish painted nothing at all.");
    }

    /// <summary>
    /// True when one source pixel and its four neighbours are all fully opaque: a pixel a resampled
    /// draw covers solidly, whatever the placement does to the pixel between them.
    /// </summary>
    private static bool SolidlyOpaque(Surface source, int x, int y) =>
        AlphaAt(source, x, y) == 255 && AlphaAt(source, x - 1, y) == 255 && AlphaAt(source, x + 1, y) == 255
        && AlphaAt(source, x, y - 1) == 255 && AlphaAt(source, x, y + 1) == 255;

    /// <summary>Distance from one source pixel to the nearest pixel of the silhouette, in pixels.</summary>
    private static double DistanceToSilhouette(Surface source, int x, int y)
    {
        double nearest = double.PositiveInfinity;
        for (int sy = 0; sy < source.Height; sy++)
        {
            for (int sx = 0; sx < source.Width; sx++)
            {
                if (source.Pixels[sy * source.Stride + sx * 4 + 3] < NeonStrokeLibrary.SilhouetteAlpha) continue;
                double dx = sx - x, dy = sy - y;
                nearest = Math.Min(nearest, dx * dx + dy * dy);
            }
        }
        return Math.Sqrt(nearest);
    }

    /// <summary>The furthest an ink pixel sits from the silhouette the finish was grown from.</summary>
    private static double FurthestInk(Surface ink, Surface source, int pad)
    {
        double furthest = 0;
        for (int y = 0; y < ink.Height; y++)
        {
            for (int x = 0; x < ink.Width; x++)
            {
                if (AlphaAt(ink, x, y) == 0) continue;
                furthest = Math.Max(furthest, DistanceToSilhouette(source, x - pad, y - pad));
            }
        }
        return furthest;
    }

    /// <summary>Applies one of the three advertised finishes with its default arguments.</summary>
    private static ProjectLayerRecord? Apply(string effect, EditorDocument document, Guid layerId) => effect switch
    {
        "stickerOutline" => NeonStrokeLibrary.ApplyStickerOutline(document, layerId),
        "neonOuterGlow" => NeonStrokeLibrary.ApplyNeonOuterGlow(document, layerId),
        "comicDropShadow" => NeonStrokeLibrary.ApplyComicDropShadow(document, layerId),
        _ => throw new ArgumentOutOfRangeException(nameof(effect), effect, "Unknown neon stroke effect."),
    };

    // ---- sticker outline ----

    [Fact]
    public void StickerOutline_GrowsItsBandIntoTheTransparentRegionAndStopsAtTheWidth()
    {
        var (document, cutout) = Stage();
        var source = document.Snapshot.Images[cutout.Id];
        const int width = 6;
        int pad = width + 1;
        var before = LayerIds(document);

        var outline = Assert.IsType<ProjectLayerRecord>(
            NeonStrokeLibrary.ApplyStickerOutline(document, cutout.Id, width, ComicInk));
        Assert.Equal(before.Count + 1, document.Snapshot.Manifest.Layers.Count);

        var surface = document.Snapshot.Images[outline.Id];
        // Not clipped: the surface is the cutout plus the band's reach on every side.
        Assert.Equal(SourceSize + pad * 2, surface.Width);
        Assert.Equal(SourceSize + pad * 2, surface.Height);
        Assert.Equal(new PointD(SourceOriginX - pad, SourceOriginY - pad), outline.Transform.Origin);
        Assert.Equal(new SizeD(SourceSize + pad * 2, SourceSize + pad * 2), outline.Transform.Size);

        // Every inked pixel lies on the band: outside the silhouette, within the requested reach.
        for (int y = 0; y < surface.Height; y++)
        {
            for (int x = 0; x < surface.Width; x++)
            {
                if (AlphaAt(surface, x, y) == 0) continue;
                int sourceX = x - pad, sourceY = y - pad;
                Assert.True(AlphaAt(source, sourceX, sourceY) < 255,
                    $"Ink at {sourceX},{sourceY} sits on top of the cutout's own opaque pixel.");
                Assert.True(DistanceToSilhouette(source, sourceX, sourceY) < width + .5,
                    $"Ink at {sourceX},{sourceY} reaches past the {width} pixel band.");
            }
        }

        // The band is actually as wide as it was asked for, and it fades out before the surface ends.
        Assert.InRange(FurthestInk(surface, source, pad), width - 1, width + .5);
        AssertFadedInsideItsOwnSurface(surface);
    }

    [Fact]
    public void StickerOutline_PaintsTheRequestedColorPremultiplied()
    {
        var (document, cutout) = Stage();
        var outline = Assert.IsType<ProjectLayerRecord>(
            NeonStrokeLibrary.ApplyStickerOutline(document, cutout.Id, 4, ComicInk));

        var surface = document.Snapshot.Images[outline.Id];
        int full = 0;
        for (int y = 0; y < surface.Height; y++)
        {
            for (int x = 0; x < surface.Width; x++)
            {
                var (red, green, blue, alpha) = PixelAt(surface, x, y);
                Assert.True(red <= alpha && green <= alpha && blue <= alpha, "Generated pixels must stay premultiplied.");
                if (alpha != 255) continue;
                full++;
                Assert.Equal((byte)Math.Round(ComicInk.Red * 255), red);
                Assert.Equal((byte)Math.Round(ComicInk.Green * 255), green);
                Assert.Equal((byte)Math.Round(ComicInk.Blue * 255), blue);
            }
        }
        Assert.True(full > 0, "The band should carry fully opaque ink somewhere.");
    }

    [Fact]
    public void EveryFinish_LeavesTheSourceLayerAndItsRegionUntouched()
    {
        foreach (string effect in NeonStrokeLibrary.EffectNames)
        {
            var (document, cutout) = Stage();
            var source = document.Snapshot.Images[cutout.Id];
            byte[] sourcePixels = [.. source.Pixels];
            var origin = cutout.Transform.Origin;
            var size = cutout.Transform.Size;
            string name = cutout.Name;
            string? imageFile = cutout.ImageFile;
            int index = document.Snapshot.Manifest.Layers.IndexOf(cutout);
            byte[] before = FrameBytes(document);

            Assert.NotNull(Apply(effect, document, cutout.Id));

            // The source's own surface is the very same object with the very same bytes: growing the
            // band never painted over the cutout.
            Assert.Same(source, document.Snapshot.Images[cutout.Id]);
            Assert.Equal(sourcePixels, source.Pixels);
            Assert.Equal(origin, cutout.Transform.Origin);
            Assert.Equal(size, cutout.Transform.Size);
            Assert.Equal(name, cutout.Name);
            Assert.Equal(imageFile, cutout.ImageFile);
            Assert.Equal(index + 1, document.Snapshot.Manifest.Layers.IndexOf(cutout));

            // The composite only moves in the transparent region the cutout left around itself.
            var after = Frame(document);
            int changed = 0;
            for (int y = 0; y < CanvasHeight; y++)
            {
                for (int x = 0; x < CanvasWidth; x++)
                {
                    int at = y * after.Stride + x * 4;
                    if (before[at] == after.Pixels[at] && before[at + 1] == after.Pixels[at + 1]
                        && before[at + 2] == after.Pixels[at + 2] && before[at + 3] == after.Pixels[at + 3]) continue;
                    changed++;
                    var pixel = cutout.Transform.PixelOf(new PointD(x + .5, y + .5), new SizeD(source.Width, source.Height));
                    Assert.True(AlphaAt(source, (int)Math.Floor(pixel.X), (int)Math.Floor(pixel.Y)) < 255,
                        $"{effect} repainted the canvas at {x},{y}, which the cutout already covered.");
                }
            }
            Assert.True(changed > 0, $"{effect} left the frame byte-identical, so it painted nothing.");
        }
    }

    [Fact]
    public void EveryFinish_InsertsItselfDirectlyBelowTheTargetLayer()
    {
        foreach (string effect in NeonStrokeLibrary.EffectNames)
        {
            var (document, cutout) = Stage();
            // A second layer above the cutout, so "below the target" is not the same row as "on top".
            var above = document.ImportImage(Disc(), "Above");
            var before = LayerIds(document);

            var created = Assert.IsType<ProjectLayerRecord>(Apply(effect, document, cutout.Id));
            Assert.Equal(before.Count + 1, document.Snapshot.Manifest.Layers.Count);
            Assert.Equal(document.Snapshot.Manifest.Layers.IndexOf(cutout) - 1,
                document.Snapshot.Manifest.Layers.IndexOf(created));
            Assert.True(document.Snapshot.Manifest.Layers.IndexOf(above)
                > document.Snapshot.Manifest.Layers.IndexOf(cutout));
        }
    }

    [Fact]
    public void EveryFinish_GoesBelowTheTargetEvenWhenTheTargetIsTheBottomLayer()
    {
        var document = EditorDocument.Create(CanvasWidth, CanvasHeight);
        var cutout = document.ImportImage(Disc(), "Cutout");
        cutout.Transform = new LayerTransform
        {
            Origin = new PointD(SourceOriginX, SourceOriginY),
            Size = new SizeD(SourceSize, SourceSize),
        };
        Assert.True(document.PlaceLayer(cutout.Id, parent: null, above: null, atBottom: true));
        Assert.Equal(cutout, document.Snapshot.Manifest.Layers[0]);

        var created = Assert.IsType<ProjectLayerRecord>(NeonStrokeLibrary.ApplyStickerOutline(document, cutout.Id, 3));
        Assert.Equal(0, document.Snapshot.Manifest.Layers.IndexOf(created));
        Assert.Equal(1, document.Snapshot.Manifest.Layers.IndexOf(cutout));
        ProjectValidator.Validate(document.Snapshot.Manifest);
    }

    [Fact]
    public void EveryFinish_IsExactlyOneUndoStep()
    {
        foreach (string effect in NeonStrokeLibrary.EffectNames)
        {
            var (document, cutout) = Stage();
            string manifest = ManifestJson.Serialize(document.Snapshot.Manifest);
            Guid history = document.CurrentHistoryId;
            int images = document.Snapshot.Images.Count;
            byte[] frame = FrameBytes(document);
            var before = LayerIds(document);

            Assert.NotNull(Apply(effect, document, cutout.Id));
            Assert.NotEqual(history, document.CurrentHistoryId);
            Assert.True(document.CanUndo);

            Assert.True(document.Undo(), $"{effect} should undo in one step.");
            Assert.Equal(history, document.CurrentHistoryId);
            Assert.Equal(manifest, ManifestJson.Serialize(document.Snapshot.Manifest));
            Assert.Equal(images, document.Snapshot.Images.Count);
            Assert.Equal(before, LayerIds(document));
            Assert.Equal(frame, FrameBytes(document));

            // The step is a real redo, not a one-way trip.
            Assert.True(document.Redo());
            Assert.Equal(before.Count + 1, LayerIds(document).Count);
        }
    }

    // ---- neon glow ----

    [Fact]
    public void NeonOuterGlow_FallsOffMonotonicallyAcrossTheRadius()
    {
        var (document, cutout) = Stage();
        var source = document.Snapshot.Images[cutout.Id];
        const int radius = 18;
        const double intensity = .9;
        var glow = Assert.IsType<ProjectLayerRecord>(
            NeonStrokeLibrary.ApplyNeonOuterGlow(document, cutout.Id, radius, Amber, intensity));

        var surface = document.Snapshot.Images[glow.Id];
        int pad = radius + 1;
        Assert.Equal(SourceSize + pad * 2, surface.Width);

        // Sample outward along the disc's horizontal axis, starting at the first free pixel past it.
        int edge = (int)Math.Ceiling(SourceSize / 2.0 + DiscRadius);
        int middle = SourceSize / 2;
        int first = AlphaAt(surface, edge + pad, middle + pad);
        Assert.True(first > 0, "The halo should be visible against the cutout edge.");
        Assert.InRange(first, (int)(255 * intensity * .9), (int)Math.Round(255 * intensity));
        int previous = first;
        for (int distance = 2; distance <= radius; distance++)
        {
            int alpha = AlphaAt(surface, edge + distance + pad, middle + pad);
            Assert.True(alpha <= previous, $"The halo brightened again at {distance} pixels out.");
            previous = alpha;
        }
        Assert.True(previous < first, "The halo never decayed.");
        Assert.Equal(0, AlphaAt(surface, edge + radius + pad, middle + pad));

        // Nothing is clipped: the whole outer ring of the grown surface is empty.
        AssertFadedInsideItsOwnSurface(surface);

        // And the halo only ever lights the transparent region.
        for (int y = 0; y < surface.Height; y++)
        {
            for (int x = 0; x < surface.Width; x++)
            {
                if (AlphaAt(surface, x, y) == 0) continue;
                Assert.True(AlphaAt(source, x - pad, y - pad) < 255,
                    $"The halo painted over the cutout's own opaque pixel at {x - pad},{y - pad}.");
            }
        }
    }

    [Fact]
    public void AWiderGlowRadiusReachesFurther()
    {
        var (narrow, narrowCutout) = Stage();
        var (wide, wideCutout) = Stage();
        var narrowGlow = Assert.IsType<ProjectLayerRecord>(
            NeonStrokeLibrary.ApplyNeonOuterGlow(narrow, narrowCutout.Id, 6));
        var wideGlow = Assert.IsType<ProjectLayerRecord>(
            NeonStrokeLibrary.ApplyNeonOuterGlow(wide, wideCutout.Id, 40));

        double narrowReach = FurthestInk(narrow.Snapshot.Images[narrowGlow.Id], narrow.Snapshot.Images[narrowCutout.Id], 7);
        double wideReach = FurthestInk(wide.Snapshot.Images[wideGlow.Id], wide.Snapshot.Images[wideCutout.Id], 41);
        Assert.InRange(narrowReach, 4, 6);
        Assert.InRange(wideReach, 38, 40);
        Assert.True(wideReach > narrowReach * 4);
    }

    // ---- comic drop shadow ----

    [Fact]
    public void ComicDropShadow_StampsTheSilhouetteAtTheOffset()
    {
        var (document, cutout) = Stage();
        var source = document.Snapshot.Images[cutout.Id];
        const int offsetX = 12, offsetY = 12;
        const double opacity = .85;
        var shadow = Assert.IsType<ProjectLayerRecord>(
            NeonStrokeLibrary.ApplyComicDropShadow(document, cutout.Id, offsetX, offsetY, Amber, opacity));

        var surface = document.Snapshot.Images[shadow.Id];
        Assert.Equal(SourceSize + offsetX + 2, surface.Width);
        Assert.Equal(SourceSize + offsetY + 2, surface.Height);
        Assert.Equal(new PointD(SourceOriginX - 1, SourceOriginY - 1), shadow.Transform.Origin);

        // The stamp is the silhouette moved by (12, 12), in one flat color, with no blur at all.
        int expected = (int)Math.Round(255 * opacity);
        for (int y = 0; y < SourceSize; y++)
        {
            for (int x = 0; x < SourceSize; x++)
            {
                int sourceAlpha = AlphaAt(source, x, y);
                Assert.Equal(sourceAlpha == 0 ? 0 : expected, AlphaAt(surface, x + offsetX + 1, y + offsetY + 1));
            }
        }
        // A hard stamp only ever carries two alphas: the pixel is either stamped or it is not.
        for (int y = 0; y < surface.Height; y++)
            for (int x = 0; x < surface.Width; x++)
                Assert.True(AlphaAt(surface, x, y) is 0 || AlphaAt(surface, x, y) == expected,
                    "A drop shadow is a flat stamp: no pixel may sit between stamped and empty.");
        AssertFadedInsideItsOwnSurface(surface);
    }

    [Fact]
    public void TwoStampsInTwoColorsMakeTheGlitchOffsetLook()
    {
        var (document, cutout) = Stage();
        var cobalt = Assert.IsType<ProjectLayerRecord>(
            NeonStrokeLibrary.ApplyComicDropShadow(document, cutout.Id, 8, 8, ComicInk, .9));
        var crimson = Assert.IsType<ProjectLayerRecord>(
            NeonStrokeLibrary.ApplyComicDropShadow(document, cutout.Id, -8, -8, new ColorRgba(.9, .1, .2), .9));

        // Both stamps sit under the cutout, one on each diagonal, so the pair reads as a chromatic
        // split once the frame is composited.
        int cutoutIndex = document.Snapshot.Manifest.Layers.IndexOf(cutout);
        Assert.True(document.Snapshot.Manifest.Layers.IndexOf(cobalt) < cutoutIndex);
        Assert.True(document.Snapshot.Manifest.Layers.IndexOf(crimson) < cutoutIndex);
        var cobaltSurface = document.Snapshot.Images[cobalt.Id];
        var crimsonSurface = document.Snapshot.Images[crimson.Id];
        Assert.NotEqual(cobaltSurface.Pixels, crimsonSurface.Pixels);
        ProjectValidator.Validate(document.Snapshot.Manifest);
    }

    [Fact]
    public void ComicDropShadow_LandsExactlyAtTheOffsetOnTheCanvas()
    {
        var (document, cutout) = Stage();
        var source = document.Snapshot.Images[cutout.Id];
        Assert.NotNull(NeonStrokeLibrary.ApplyComicDropShadow(document, cutout.Id, 12, 12, Amber, .85));

        // The disc's right rim stamped 12 pixels right and down lands on a canvas pixel the cutout
        // itself left transparent, so the composite has to show the amber stamp there.
        var frame = Frame(document);
        var stamped = cutout.Transform.Point(new PointD(46.5 / SourceSize, 32.5 / SourceSize));
        int x = (int)Math.Floor(stamped.X + 12), y = (int)Math.Floor(stamped.Y + 12);
        int at = y * frame.Stride + x * 4;
        Assert.True(AlphaAt(source, 58, 44) == 0, "The fixture's test point must be transparent in the cutout.");
        Assert.True(frame.Pixels[at] > 240 && frame.Pixels[at + 1] < 200 && frame.Pixels[at + 2] < 120,
            $"Expected the amber stamp at {x},{y}, got {frame.Pixels[at]},{frame.Pixels[at + 1]},{frame.Pixels[at + 2]}.");
    }

    [Fact]
    public void ComicDropShadow_MirrorsWithAMirroredLayer()
    {
        // The displacement is measured along the layer's own axes, the rule the editor's layer effects
        // follow: mirroring the layer mirrors its shadow with its picture rather than sliding the stamp
        // to the other side of the frame.
        foreach (bool flip in new[] { false, true })
        {
            var (document, cutout) = Stage();
            if (flip)
            {
                cutout.Transform = new LayerTransform
                {
                    Origin = cutout.Transform.Origin,
                    Size = cutout.Transform.Size,
                    FlipX = true,
                };
            }
            byte[] before = FrameBytes(document);
            Assert.NotNull(NeonStrokeLibrary.ApplyComicDropShadow(document, cutout.Id, 10, 0));

            var after = Frame(document);
            double sum = 0;
            int count = 0;
            for (int y = 0; y < CanvasHeight; y++)
            {
                for (int x = 0; x < CanvasWidth; x++)
                {
                    int at = y * after.Stride + x * 4;
                    if (before[at] == after.Pixels[at] && before[at + 1] == after.Pixels[at + 1]
                        && before[at + 2] == after.Pixels[at + 2]) continue;
                    sum += x;
                    count++;
                }
            }
            Assert.True(count > 0, "The shadow changed nothing.");
            double mean = sum / count;
            if (flip) Assert.True(mean < cutout.Transform.Center.X, "A mirrored layer should mirror its shadow.");
            else Assert.True(mean > cutout.Transform.Center.X, "The shadow should land to the right.");
        }
    }

    // ---- animation ----

    [Fact]
    public void TheFinishInheritsTheClipAndKeysOfTheLayerItDecorates()
    {
        var (document, cutout) = Stage();
        Assert.True(document.SetAnimationSettings(120, 24, true));
        Assert.True(document.SetAnimationClip(cutout.Id, 10, 60));
        Assert.True(document.SetAnimationKeys(cutout.Id, 20, new Dictionary<AnimationProperty, double>
        {
            [AnimationProperty.PositionX] = 80,
            [AnimationProperty.PositionY] = 60,
            [AnimationProperty.Opacity] = .5,
        }));

        var outline = Assert.IsType<ProjectLayerRecord>(NeonStrokeLibrary.ApplyStickerOutline(document, cutout.Id, 5));

        var timeline = Assert.IsType<ProjectTimeline>(document.Snapshot.Manifest.Timeline);
        var track = timeline.Tracks.Single(candidate => candidate.LayerId == outline.Id);
        Assert.Equal(10, track.InFrame);
        Assert.Equal(60, track.OutFrame);
        Assert.Equal(20, Assert.Single(track.PositionX).Frame);
        Assert.Equal(80, Assert.Single(track.PositionX).Value);
        Assert.Equal(.5, Assert.Single(track.Opacity).Value);
        ProjectValidator.Validate(document.Snapshot.Manifest);
    }

    // ---- determinism and canvases ----

    [Theory]
    [InlineData("stickerOutline")]
    [InlineData("neonOuterGlow")]
    [InlineData("comicDropShadow")]
    public void TheSameArgumentsAlwaysPaintTheSameBytes(string effect)
    {
        var (first, firstCutout) = Stage();
        var (second, secondCutout) = Stage();
        var createdFirst = Assert.IsType<ProjectLayerRecord>(Apply(effect, first, firstCutout.Id));
        var createdSecond = Assert.IsType<ProjectLayerRecord>(Apply(effect, second, secondCutout.Id));
        Assert.Equal(first.Snapshot.Images[createdFirst.Id].Pixels, second.Snapshot.Images[createdSecond.Id].Pixels);
        Assert.Equal(FrameBytes(first), FrameBytes(second));
    }

    [Theory]
    [InlineData(320, 180)]
    [InlineData(64, 64)]
    [InlineData(1080, 1920)]
    public void EveryFinish_BuildsAValidProjectOnEveryCanvas(int width, int height)
    {
        foreach (string effect in NeonStrokeLibrary.EffectNames)
        {
            var document = EditorDocument.Create(width, height);
            var cutout = document.ImportImage(Disc(), "Cutout");
            cutout.Transform = new LayerTransform
            {
                Origin = new PointD((width - SourceSize) / 2.0, (height - SourceSize) / 2.0),
                Size = new SizeD(SourceSize, SourceSize),
            };

            var created = Assert.IsType<ProjectLayerRecord>(Apply(effect, document, cutout.Id));
            ProjectValidator.Validate(document.Snapshot.Manifest);
            Assert.Equal(created, document.Snapshot.Manifest.Layers.Single(layer => layer.Id == created.Id));
            AssertFadedInsideItsOwnSurface(document.Snapshot.Images[created.Id]);
        }
    }

    [Fact]
    public void AZoomedLayerGetsABandScaledWithItsOwnPlacement()
    {
        var (document, cutout) = Stage();
        cutout.Transform = new LayerTransform
        {
            Origin = new PointD(SourceOriginX, SourceOriginY),
            Size = new SizeD(SourceSize * 2, SourceSize * 2),
        };

        var outline = Assert.IsType<ProjectLayerRecord>(NeonStrokeLibrary.ApplyStickerOutline(document, cutout.Id, 4));
        // Same center and a size grown by the same ratio, so a layer displayed at 200% grows a contour
        // that covers exactly twice the document area it would at 1:1.
        var center = cutout.Transform.Center;
        Assert.Equal(center.X, outline.Transform.Center.X, 6);
        Assert.Equal(center.Y, outline.Transform.Center.Y, 6);
        Assert.Equal(new SizeD((SourceSize + 10) * 2.0, (SourceSize + 10) * 2.0), outline.Transform.Size);
    }

    [Fact]
    public void EveryFinish_StaysWeldedToARotatedAndMirroredLayer()
    {
        foreach (string effect in NeonStrokeLibrary.EffectNames)
        {
            var (document, cutout) = Stage();
            // A rotated, vertically mirrored placement: the grown sibling has to follow the source
            // through the whole affine map, not just the unrotated case the other tests cover.
            cutout.Transform = new LayerTransform
            {
                Origin = new PointD(SourceOriginX, SourceOriginY),
                Size = new SizeD(SourceSize, SourceSize),
                Rotation = 25,
                FlipY = true,
            };
            var source = document.Snapshot.Images[cutout.Id];
            byte[] before = FrameBytes(document);

            Assert.NotNull(Apply(effect, document, cutout.Id));

            var after = Frame(document);
            int changed = 0;
            for (int y = 0; y < CanvasHeight; y++)
            {
                for (int x = 0; x < CanvasWidth; x++)
                {
                    int at = y * after.Stride + x * 4;
                    if (before[at] == after.Pixels[at] && before[at + 1] == after.Pixels[at + 1]
                        && before[at + 2] == after.Pixels[at + 2] && before[at + 3] == after.Pixels[at + 3]) continue;
                    changed++;
                    var pixel = cutout.Transform.PixelOf(new PointD(x + .5, y + .5), new SizeD(source.Width, source.Height));
                    int sourceX = (int)Math.Floor(pixel.X), sourceY = (int)Math.Floor(pixel.Y);
                    // A rotated draw resamples, so the source's own edge pixels are only partly covered
                    // and the band is entitled to show through that feather. Anything the source covers
                    // solidly — itself and its four neighbours — must not move at all.
                    if (!SolidlyOpaque(source, sourceX, sourceY)) continue;
                    Assert.Fail($"{effect} slid off its rotated source and repainted the canvas at {x},{y}.");
                }
            }
            Assert.True(changed > 0, $"{effect} painted nothing under a rotated placement.");
        }
    }

    // ---- refusals ----

    /// <summary>Applies a call that must be refused and proves the document was not touched.</summary>
    private static void AssertRefused(EditorDocument document, Func<object?> apply)
    {
        string manifest = ManifestJson.Serialize(document.Snapshot.Manifest);
        int images = document.Snapshot.Images.Count;
        int layers = document.Snapshot.Manifest.Layers.Count;
        Guid history = document.CurrentHistoryId;
        Assert.Null(apply());
        Assert.Equal(manifest, ManifestJson.Serialize(document.Snapshot.Manifest));
        Assert.Equal(images, document.Snapshot.Images.Count);
        Assert.Equal(layers, document.Snapshot.Manifest.Layers.Count);
        Assert.Equal(history, document.CurrentHistoryId);
    }

    [Fact]
    public void AMissingLayerIsRefused()
    {
        var (document, _) = Stage();
        AssertRefused(document, () => NeonStrokeLibrary.ApplyStickerOutline(document, Guid.NewGuid()));
        AssertRefused(document, () => NeonStrokeLibrary.ApplyNeonOuterGlow(document, Guid.NewGuid()));
        AssertRefused(document, () => NeonStrokeLibrary.ApplyComicDropShadow(document, Guid.NewGuid()));
    }

    [Fact]
    public void AFolderOrAnAdjustmentLayerIsRefused()
    {
        var (document, _) = Stage();
        var folder = new ProjectLayerRecord
        {
            Id = Guid.NewGuid(),
            Name = "Group",
            IsVisible = true,
            IsGroup = true,
            Transform = new LayerTransform { Origin = PointD.Zero, Size = new SizeD(CanvasWidth, CanvasHeight) },
        };
        document.Snapshot.Manifest.Layers.Add(folder);
        var adjustment = document.AddAdjustment(AdjustmentKind.Invert);

        AssertRefused(document, () => NeonStrokeLibrary.ApplyStickerOutline(document, folder.Id));
        AssertRefused(document, () => NeonStrokeLibrary.ApplyNeonOuterGlow(document, folder.Id));
        AssertRefused(document, () => NeonStrokeLibrary.ApplyComicDropShadow(document, folder.Id));
        AssertRefused(document, () => NeonStrokeLibrary.ApplyStickerOutline(document, adjustment.Id));
        AssertRefused(document, () => NeonStrokeLibrary.ApplyNeonOuterGlow(document, adjustment.Id));
        AssertRefused(document, () => NeonStrokeLibrary.ApplyComicDropShadow(document, adjustment.Id));
    }

    [Fact]
    public void AnOpaqueOrAnEmptyLayerIsRefused()
    {
        var (document, _) = Stage();
        // The canvas background is fully opaque: there is no transparent region to grow into.
        var background = document.Snapshot.Manifest.Layers[0];
        AssertRefused(document, () => NeonStrokeLibrary.ApplyStickerOutline(document, background.Id));
        AssertRefused(document, () => NeonStrokeLibrary.ApplyNeonOuterGlow(document, background.Id));
        // A shadow only needs a silhouette, so the same layer is a legal stamp.
        Assert.NotNull(NeonStrokeLibrary.ApplyComicDropShadow(document, background.Id));

        // A blank imported surface has no silhouette at all.
        var empty = document.ImportImage(new Surface(16, 16), "Empty");
        AssertRefused(document, () => NeonStrokeLibrary.ApplyStickerOutline(document, empty.Id));
        AssertRefused(document, () => NeonStrokeLibrary.ApplyNeonOuterGlow(document, empty.Id));
        AssertRefused(document, () => NeonStrokeLibrary.ApplyComicDropShadow(document, empty.Id));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-4)]
    [InlineData(NeonStrokeLibrary.MaxStrokeWidthPx + 1)]
    public void AnOutOfRangeStrokeWidthIsRefused(int width)
    {
        var (document, cutout) = Stage();
        AssertRefused(document, () => NeonStrokeLibrary.ApplyStickerOutline(document, cutout.Id, width));
    }

    [Theory]
    [InlineData(NeonStrokeLibrary.MinGlowRadiusPx - 1)]
    [InlineData(NeonStrokeLibrary.MaxGlowRadiusPx + 1)]
    public void AnOutOfRangeGlowRadiusIsRefused(int radius)
    {
        var (document, cutout) = Stage();
        AssertRefused(document, () => NeonStrokeLibrary.ApplyNeonOuterGlow(document, cutout.Id, radius));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(1.5)]
    [InlineData(double.PositiveInfinity)]
    public void AnOutOfRangeGlowIntensityIsRefused(double intensity)
    {
        var (document, cutout) = Stage();
        AssertRefused(document, () => NeonStrokeLibrary.ApplyNeonOuterGlow(document, cutout.Id, 12, null, intensity));
    }

    [Theory]
    [InlineData(NeonStrokeLibrary.MaxShadowOffsetPx + 1, 0)]
    [InlineData(-NeonStrokeLibrary.MaxShadowOffsetPx - 1, 0)]
    [InlineData(0, NeonStrokeLibrary.MaxShadowOffsetPx + 1)]
    [InlineData(0, -NeonStrokeLibrary.MaxShadowOffsetPx - 1)]
    public void AnOutOfRangeShadowOffsetIsRefused(int offsetX, int offsetY)
    {
        var (document, cutout) = Stage();
        AssertRefused(document, () => NeonStrokeLibrary.ApplyComicDropShadow(document, cutout.Id, offsetX, offsetY));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(0)]
    [InlineData(-.5)]
    [InlineData(1.5)]
    public void AnOutOfRangeShadowOpacityIsRefused(double opacity)
    {
        var (document, cutout) = Stage();
        AssertRefused(document, () => NeonStrokeLibrary.ApplyComicDropShadow(document, cutout.Id, 8, 8, null, opacity));
    }

    [Fact]
    public void AnInvalidColorIsRefused()
    {
        var (document, cutout) = Stage();
        var broken = new ColorRgba(1.4, .2, .2);
        AssertRefused(document, () => NeonStrokeLibrary.ApplyStickerOutline(document, cutout.Id, 6, broken));
        AssertRefused(document, () => NeonStrokeLibrary.ApplyNeonOuterGlow(document, cutout.Id, 12, broken, .8));
        AssertRefused(document, () => NeonStrokeLibrary.ApplyComicDropShadow(document, cutout.Id, 8, 8, broken, .8));
        AssertRefused(document, () => NeonStrokeLibrary.ApplyStickerOutline(
            document, cutout.Id, 6, new ColorRgba(.1, .1, .1, double.NaN)));
    }

    [Fact]
    public void ANullDocumentThrows()
    {
        Assert.Throws<ArgumentNullException>(() => NeonStrokeLibrary.ApplyStickerOutline(null!, Guid.NewGuid()));
        Assert.Throws<ArgumentNullException>(() => NeonStrokeLibrary.ApplyNeonOuterGlow(null!, Guid.NewGuid()));
        Assert.Throws<ArgumentNullException>(() => NeonStrokeLibrary.ApplyComicDropShadow(null!, Guid.NewGuid()));
    }
}
