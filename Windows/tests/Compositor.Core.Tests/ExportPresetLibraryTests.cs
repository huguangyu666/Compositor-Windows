using System.Linq;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// The export preset table and the smart reframe behind it: the targets the social and cinema
/// destinations expect, and the promise that an existing project lands in them scaled — never
/// stretched — with its keys, masks and guides still attached to the artwork.
/// </summary>
public sealed class ExportPresetLibraryTests
{
    private static readonly string[] PresetIds =
    [
        "youtube_1080p60", "bilibili_4k30", "tiktok_vertical",
        "reels_vertical60", "cinema_scope", "amv_720p30",
    ];

    [Fact]
    public void AllListsTheSixProPresetsInOrder()
    {
        var expected = new (string Id, string Name, int Width, int Height, int Fps, int Bitrate, string Aspect)[]
        {
            ("youtube_1080p60", "YouTube 1080p60", 1920, 1080, 60, 12000, "16:9"),
            ("bilibili_4k30", "Bilibili 4K30", 3840, 2160, 30, 24000, "16:9"),
            ("tiktok_vertical", "TikTok Vertical", 1080, 1920, 30, 10000, "9:16"),
            ("reels_vertical60", "Reels Vertical 60", 1080, 1920, 60, 14000, "9:16"),
            ("cinema_scope", "Cinema Scope", 2560, 1080, 24, 16000, "2.39:1"),
            ("amv_720p30", "AMV 720p30", 1280, 720, 30, 8000, "16:9"),
        };
        Assert.Equal(expected.Length, ExportPresetLibrary.All.Count);
        for (int i = 0; i < expected.Length; i++)
        {
            var preset = ExportPresetLibrary.All[i];
            Assert.Equal(expected[i].Id, preset.Id);
            Assert.Equal(expected[i].Name, preset.Name);
            Assert.Equal(expected[i].Width, preset.Width);
            Assert.Equal(expected[i].Height, preset.Height);
            Assert.Equal(expected[i].Fps, preset.Fps);
            Assert.Equal(expected[i].Bitrate, preset.VideoBitrateKbps);
            Assert.Equal(expected[i].Aspect, preset.AspectLabel);
        }
    }

    [Fact]
    public void EveryPresetIsAWellFormedTarget()
    {
        Assert.Equal(PresetIds.Length, ExportPresetLibrary.All.Count);
        Assert.Equal(PresetIds, ExportPresetLibrary.All.Select(preset => preset.Id).ToArray());
        Assert.Equal(ExportPresetLibrary.All.Count, ExportPresetLibrary.All.Select(preset => preset.Id).Distinct().Count());
        foreach (var preset in ExportPresetLibrary.All)
        {
            // Ids are the stable, menu-facing keys: lowercase snake_case, no spaces.
            Assert.Matches("^[a-z0-9]+(_[a-z0-9]+)+$", preset.Id);
            Assert.False(string.IsNullOrWhiteSpace(preset.Name));
            Assert.InRange(preset.Width, 1, Limits.MaxSide);
            Assert.InRange(preset.Height, 1, Limits.MaxSide);
            Assert.InRange(preset.Fps, 1, 120);
            Assert.InRange(preset.VideoBitrateKbps, 1, 1_000_000);
            // The label a platform shows must describe the canvas actually rendered.
            var parts = preset.AspectLabel.Split(':');
            Assert.Equal(2, parts.Length);
            double labelled = double.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture)
                / double.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture);
            double rendered = preset.Width / (double)preset.Height;
            Assert.InRange(rendered, labelled * 0.98, labelled * 1.02);
        }
    }

    [Fact]
    public void AllIsReadOnly()
    {
        Assert.IsAssignableFrom<IReadOnlyList<ExportPresetLibrary.ExportPreset>>(ExportPresetLibrary.All);
        var asList = Assert.IsAssignableFrom<IList<ExportPresetLibrary.ExportPreset>>(ExportPresetLibrary.All);
        Assert.Throws<NotSupportedException>(() => asList.Add(new ExportPresetLibrary.ExportPreset("x", "X", 1, 1, 1, 1, "1:1")));
    }

    [Theory]
    [InlineData("youtube_1080p60")]
    [InlineData("bilibili_4k30")]
    [InlineData("tiktok_vertical")]
    [InlineData("reels_vertical60")]
    [InlineData("cinema_scope")]
    [InlineData("amv_720p30")]
    [InlineData("TIKTOK_VERTICAL")]
    [InlineData("Cinema_Scope")]
    [InlineData("  amv_720p30  ")]
    public void FindResolvesEveryPresetIgnoringCaseAndWhitespace(string id)
    {
        var preset = ExportPresetLibrary.Find(id);
        Assert.NotNull(preset);
        Assert.Equal(id.Trim().ToLowerInvariant(), preset!.Id);
        // Find returns the very instance the menu enumerates, not a copy.
        Assert.Same(ExportPresetLibrary.All.Single(candidate => candidate.Id == preset.Id), preset);
    }

    [Theory]
    [InlineData("youtube")]
    [InlineData("tiktok_vertical_1080")]
    [InlineData("16:9")]
    [InlineData("")]
    [InlineData("   ")]
    public void FindReturnsNullForIdsItDoesNotKnow(string id) => Assert.Null(ExportPresetLibrary.Find(id));

    [Fact]
    public void FindReturnsNullForANullId() => Assert.Null(ExportPresetLibrary.Find(null!));

    [Fact]
    public void HorizontalProjectReframesIntoAVerticalCoverFill()
    {
        // A 960×540 key art centered on a 1920×1080 edit, i.e. exactly half the canvas.
        var source = Snapshot(1920, 1080, Layer("Key Art", 480, 270, 960, 540));

        var reframed = ExportPresetLibrary.ReframeCopy(source, 1080, 1920);

        Assert.Equal(1080, reframed.Manifest.Width);
        Assert.Equal(1920, reframed.Manifest.Height);
        var moved = reframed.Manifest.Layers.Single().Transform;
        // Cover fill: the wider project is blown up until the vertical frame is filled.
        double scale = 1920.0 / 1080.0;
        Assert.Equal(960 * scale, moved.Size.Width, 6);
        Assert.Equal(540 * scale, moved.Size.Height, 6);
        // One factor for both axes, so the artwork keeps its own proportions.
        Assert.Equal(960.0 / 540.0, moved.Size.Width / moved.Size.Height, 6);
        // And it is re-centered on the new frame rather than left at the old coordinates.
        Assert.Equal(540, moved.Center.X, 6);
        Assert.Equal(960, moved.Center.Y, 6);
        Assert.True(moved.Size.Width >= 1080);
        Assert.Equal(960, moved.Size.Height, 6);
    }

    [Fact]
    public void CoverFillIsTheDefaultFit()
    {
        var source = Snapshot(1920, 1080, Layer("Key Art", 480, 270, 960, 540));
        var defaulted = ExportPresetLibrary.ReframeCopy(source, 1080, 1920);
        var explicitCover = ExportPresetLibrary.ReframeCopy(source, 1080, 1920, coverFill: true);
        Assert.Equal(ManifestJson.Serialize(explicitCover.Manifest), ManifestJson.Serialize(defaulted.Manifest));
    }

    [Fact]
    public void CinemaScopeReframeCropsTheTopAndBottomInsteadOfStretching()
    {
        var source = Snapshot(1920, 1080, Layer("Plate", 0, 0, 1920, 1080));

        var reframed = ExportPresetLibrary.ReframeCopy(source, 2560, 1080);

        var moved = reframed.Manifest.Layers.Single().Transform;
        // 16:9 → 2.39:1 grows by 4/3 horizontally and the extra height is cropped evenly.
        Assert.Equal(2560, moved.Size.Width, 6);
        Assert.Equal(1440, moved.Size.Height, 6);
        Assert.Equal(16.0 / 9.0, moved.Size.Width / moved.Size.Height, 6);
        Assert.Equal(0, moved.Origin.X, 6);
        Assert.Equal(-180, moved.Origin.Y, 6);
        Assert.Equal(1280, moved.Center.X, 6);
        Assert.Equal(540, moved.Center.Y, 6);
        Assert.True(moved.Size.Height > reframed.Manifest.Height);
    }

    [Fact]
    public void ContainFitKeepsTheWholePictureInsideTheFrame()
    {
        var source = Snapshot(1920, 1080, Layer("Plate", 0, 0, 1920, 1080));

        var reframed = ExportPresetLibrary.ReframeCopy(source, 1080, 1920, coverFill: false);

        var moved = reframed.Manifest.Layers.Single().Transform;
        // Contain takes the smaller ratio: the full width fits and the rest is letterboxing.
        Assert.Equal(1080, moved.Size.Width, 6);
        Assert.Equal(607.5, moved.Size.Height, 6);
        Assert.Equal(16.0 / 9.0, moved.Size.Width / moved.Size.Height, 6);
        Assert.Equal(540, moved.Center.X, 6);
        Assert.Equal(960, moved.Center.Y, 6);
        Assert.True(moved.Origin.X >= 0 && moved.Origin.Y >= 0);
        Assert.True(moved.Origin.X + moved.Size.Width <= 1080 + 1e-9);
        Assert.True(moved.Origin.Y + moved.Size.Height <= 1920 + 1e-9);
    }

    [Fact]
    public void ReframeScalesGuidesWithTheCanvas()
    {
        var source = Snapshot(1920, 1080, Layer("Plate", 0, 0, 1920, 1080));
        source.Manifest.Guides =
        [
            new CanvasGuide { Id = Guid.NewGuid(), Axis = GuideAxis.Horizontal, Position = 540 },
            new CanvasGuide { Id = Guid.NewGuid(), Axis = GuideAxis.Vertical, Position = 960 },
        ];

        var reframed = ExportPresetLibrary.ReframeCopy(source, 1080, 1920);

        // The horizontal guide stays on the canvas midline; the vertical one rides the same map.
        Assert.Equal(960, reframed.Manifest.Guides![0].Position, 6);
        Assert.Equal(540, reframed.Manifest.Guides![1].Position, 4);
        Assert.NotSame(source.Manifest.Guides, reframed.Manifest.Guides);
    }

    [Fact]
    public void ReframeScalesLinkedAndUnlinkedMaskPlacements()
    {
        var linked = Layer("Linked", 240, 135, 480, 270);
        linked.MaskFile = ProjectValidator.Uuid(linked.Id) + ".mask.png";
        linked.MaskEnabled = true;
        linked.MaskPlacement = new LayerTransform { Origin = new PointD(300, 200), Size = new SizeD(200, 100) };

        var detached = Layer("Detached", 240, 135, 480, 270);
        detached.MaskFile = ProjectValidator.Uuid(detached.Id) + ".mask.png";
        detached.MaskEnabled = true;
        detached.MaskLinked = false;
        detached.MaskPlacement = new LayerTransform { Origin = new PointD(300, 200), Size = new SizeD(200, 100) };

        var source = Snapshot(1920, 1080, linked, detached);
        var masks = new Dictionary<Guid, MaskSurface>
        {
            [linked.Id] = new MaskSurface(4, 4, Enumerable.Repeat((byte)255, 16).ToArray()),
            [detached.Id] = new MaskSurface(4, 4, Enumerable.Repeat((byte)255, 16).ToArray()),
        };
        source = new ProjectSnapshot { Manifest = source.Manifest, Images = source.Images, Masks = masks };

        var reframed = ExportPresetLibrary.ReframeCopy(source, 1080, 1920);

        double scale = 1920.0 / 1080.0;
        foreach (var layer in reframed.Manifest.Layers)
        {
            var mask = layer.MaskPlacement!;
            Assert.Equal(200 * scale, mask.Size.Width, 6);
            Assert.Equal(100 * scale, mask.Size.Height, 6);
            // The mask keeps the same offset from its artwork: the document map is one transform.
            Assert.Equal((400 - 480) * scale, mask.Center.X - layer.Transform.Center.X, 6);
            Assert.Equal((250 - 270) * scale, mask.Center.Y - layer.Transform.Center.Y, 6);
        }
        Assert.Null(reframed.Manifest.Layers[0].MaskLinked);
        Assert.False(reframed.Manifest.Layers[1].MaskLinked);
    }

    [Fact]
    public void ReframeScalesPositionKeysAndLeavesTheOtherTracksAlone()
    {
        var layer = Layer("Hero", 480, 270, 960, 540);
        var source = Snapshot(1920, 1080, layer);
        source.Manifest.Version = 12;
        source.Manifest.Timeline = new ProjectTimeline
        {
            DurationFrames = 120,
            FramesPerSecond = 30,
            Loop = false,
            Tracks =
            [
                new LayerAnimationTrack
                {
                    LayerId = layer.Id, InFrame = 0, OutFrame = 120,
                    PositionX = [Key(0, 960), Key(60, 1200, "hold")],
                    PositionY = [Key(0, 540)],
                    ScaleX = [Key(0, 1.1)],
                    Rotation = [Key(0, 12, "smooth")],
                },
            ],
        };

        var reframed = ExportPresetLibrary.ReframeCopy(source, 2560, 1080);

        var track = reframed.Manifest.Timeline!.Tracks.Single();
        // Position keys are absolute document centers: 960·4/3 = 1280, 1200·4/3 = 1600,
        // and the vertical key takes the −180 scope offset back to the midline: 540.
        Assert.Equal(1280, track.PositionX[0].Value, 6);
        Assert.Equal(1600, track.PositionX[1].Value, 6);
        Assert.Equal(540, track.PositionY[0].Value, 6);
        // Timing and interpolation are history, not geometry, and must survive untouched.
        Assert.Equal(0, track.PositionX[0].Frame);
        Assert.Equal(60, track.PositionX[1].Frame);
        Assert.Equal("hold", track.PositionX[1].Interpolation);
        Assert.Equal(1.1, track.ScaleX[0].Value, 6);
        Assert.Equal(12, track.Rotation[0].Value, 6);
        Assert.Equal("smooth", track.Rotation[0].Interpolation);
        Assert.Equal(120, track.OutFrame);
        Assert.Equal(30, reframed.Manifest.Timeline.FramesPerSecond);
        Assert.False(reframed.Manifest.Timeline.Loop);
        // The source's keys never moved.
        Assert.Equal(960, source.Manifest.Timeline.Tracks.Single().PositionX[0].Value, 6);
    }

    [Fact]
    public void ReframeCarriesRotationFlipsAndSamplingThrough()
    {
        var layer = Layer("Tilted", 480, 270, 960, 540);
        layer.Transform.Rotation = 12.5;
        layer.Transform.FlipX = true;
        layer.Transform.Sampling = LayerSampling.Smooth;
        var source = Snapshot(1920, 1080, layer);

        var reframed = ExportPresetLibrary.ReframeCopy(source, 1080, 1920);

        var moved = reframed.Manifest.Layers.Single().Transform;
        Assert.Equal(12.5, moved.Rotation);
        Assert.True(moved.FlipX);
        Assert.False(moved.FlipY);
        Assert.Equal(LayerSampling.Smooth, moved.Sampling);
        // A rotated layer is still re-centered, because its center is what the canvas map moves.
        Assert.Equal(540, moved.Center.X, 6);
        Assert.Equal(960, moved.Center.Y, 6);
    }

    [Fact]
    public void ReframeSkipsGroupsAndAdjustmentLayers()
    {
        var group = Layer("Folder", 40, 30, 300, 200, group: true);
        var adjustment = Layer("Invert", 100, 100, 400, 300, adjustment: true);
        var art = Layer("Art", 480, 270, 960, 540);
        var source = Snapshot(1920, 1080, group, adjustment, art);

        var reframed = ExportPresetLibrary.ReframeCopy(source, 2560, 1080);

        // Folders and adjustment layers carry no artwork of their own: their boxes stay put.
        Assert.Equal(new PointD(40, 30), reframed.Manifest.Layers[0].Transform.Origin);
        Assert.Equal(new SizeD(300, 200), reframed.Manifest.Layers[0].Transform.Size);
        Assert.Equal(new PointD(100, 100), reframed.Manifest.Layers[1].Transform.Origin);
        Assert.Equal(new SizeD(400, 300), reframed.Manifest.Layers[1].Transform.Size);
        Assert.Equal(1280, reframed.Manifest.Layers[2].Transform.Center.X, 6);
        Assert.Equal(540, reframed.Manifest.Layers[2].Transform.Center.Y, 6);
        // The result is still a project the format accepts, adjustment and folder included.
        ProjectValidator.Validate(reframed.Manifest);
    }

    [Fact]
    public void ReframeLeavesTheSourceUntouchedAndSharesItsPixels()
    {
        var layer = Layer("Plate", 0, 0, 1920, 1080);
        var source = Snapshot(1920, 1080, layer);
        string before = ManifestJson.Serialize(source.Manifest);

        var reframed = ExportPresetLibrary.ReframeCopy(source, 1080, 1920);

        // Deep clone through ManifestJson: the source manifest is byte-for-byte what it was.
        Assert.Equal(before, ManifestJson.Serialize(source.Manifest));
        Assert.NotSame(source.Manifest, reframed.Manifest);
        Assert.NotSame(source.Manifest.Layers[0], reframed.Manifest.Layers[0]);
        Assert.Equal(new PointD(0, 0), source.Manifest.Layers[0].Transform.Origin);
        // Surfaces are immutable, so the copy points at the same pixels instead of duplicating them.
        Assert.Same(source.Images[layer.Id], reframed.Images[layer.Id]);
        Assert.Same(source.Masks, reframed.Masks);
    }

    [Fact]
    public void ReframeToTheSameSizeIsAnIndependentCopy()
    {
        var source = Snapshot(1920, 1080, Layer("Plate", 100, 50, 800, 600));

        var reframed = ExportPresetLibrary.ReframeCopy(source, 1920, 1080);

        Assert.NotSame(source.Manifest, reframed.Manifest);
        Assert.Equal(ManifestJson.Serialize(source.Manifest), ManifestJson.Serialize(reframed.Manifest));
        // Mutating the copy must not reach back into the project the user has open.
        reframed.Manifest.Layers[0].Transform.Origin = new PointD(7, 9);
        Assert.Equal(new PointD(100, 50), source.Manifest.Layers[0].Transform.Origin);
    }

    [Fact]
    public void ReframedProjectValidatesAndRendersACoverFill()
    {
        var source = Snapshot(1920, 1080,
            Layer("Background", 0, 0, 1920, 1080, red: 220, green: 30, blue: 30),
            Layer("Subject", 480, 270, 960, 540, red: 30, green: 60, blue: 220));

        var reframed = ExportPresetLibrary.ReframeCopy(source, 1080, 1920);

        ProjectValidator.Validate(reframed.Manifest);
        var rendered = new CanvasCompositor(reframed).Render();
        Assert.Equal(1080, rendered.Width);
        Assert.Equal(1920, rendered.Height);
        // The subject still sits in the middle; the cover-filled background reaches the corners.
        var center = Pixel(rendered, 540, 960);
        Assert.Equal((byte)255, center.Alpha);
        var corner = Pixel(rendered, 4, 4);
        Assert.True(corner.Red > 180, $"expected the red background in the corner, got {corner}");
        Assert.Equal((byte)255, corner.Alpha);
    }

    [Fact]
    public void ReframedProjectRendersAContainFitWithLetterboxing()
    {
        var source = Snapshot(1920, 1080, Layer("Background", 0, 0, 1920, 1080, red: 220, green: 30, blue: 30));

        var reframed = ExportPresetLibrary.ReframeCopy(source, 1080, 1920, coverFill: false);

        ProjectValidator.Validate(reframed.Manifest);
        var rendered = new CanvasCompositor(reframed).Render();
        Assert.Equal(1080, rendered.Width);
        Assert.Equal(1920, rendered.Height);
        // Contain leaves the frame's top and bottom empty instead of cropping the picture.
        Assert.Equal((byte)0, Pixel(rendered, 4, 4).Alpha);
        Assert.Equal((byte)0, Pixel(rendered, 540, 4).Alpha);
        Assert.Equal((byte)255, Pixel(rendered, 540, 960).Alpha);
    }

    [Fact]
    public void EveryPresetReframesValidatesAndRenders()
    {
        var source = Snapshot(1920, 1080, Layer("Background", 0, 0, 1920, 1080, red: 200, green: 40, blue: 40));
        foreach (var preset in ExportPresetLibrary.All)
        {
            var reframed = ExportPresetLibrary.ReframeCopy(source, preset.Width, preset.Height);
            Assert.Equal(preset.Width, reframed.Manifest.Width);
            Assert.Equal(preset.Height, reframed.Manifest.Height);
            ProjectValidator.Validate(reframed.Manifest);
            var rendered = new CanvasCompositor(reframed).Render();
            Assert.Equal(preset.Width, rendered.Width);
            Assert.Equal(preset.Height, rendered.Height);
            // A cover-filled background reaches the middle of every target.
            Assert.Equal((byte)255, Pixel(rendered, preset.Width / 2, preset.Height / 2).Alpha);
        }
    }

    [Theory]
    [InlineData(0, 1920)]
    [InlineData(1080, 0)]
    [InlineData(-4, 1920)]
    [InlineData(1080, -4)]
    [InlineData(Limits.MaxSide + 1, 1920)]
    [InlineData(1080, Limits.MaxSide + 1)]
    public void ReframeRejectsTargetsOutsideTheCanvasRange(int width, int height)
    {
        var source = Snapshot(1920, 1080, Layer("Plate", 0, 0, 1920, 1080));
        Assert.Throws<ArgumentOutOfRangeException>(() => ExportPresetLibrary.ReframeCopy(source, width, height));
    }

    [Fact]
    public void ReframeRefusesANullSnapshot() =>
        Assert.Throws<ArgumentNullException>(() => ExportPresetLibrary.ReframeCopy(null!, 1080, 1920));

    [Fact]
    public void ReframeRefusesASourceTheFormatWouldRefuse()
    {
        var source = Snapshot(1920, 1080, Layer("Plate", 0, 0, 1920, 1080));
        source.Manifest.Width = 0;

        var error = Assert.Throws<ProjectFormatException>(() => ExportPresetLibrary.ReframeCopy(source, 1080, 1920));
        Assert.Equal(ProjectErrorKind.TooLarge, error.Kind);
    }

    [Fact]
    public void ReframedManifestRoundTripsThroughManifestJson()
    {
        var layer = Layer("Plate", 0, 0, 1920, 1080);
        var source = Snapshot(1920, 1080, layer);
        source.Manifest.Version = 12;
        source.Manifest.Timeline = new ProjectTimeline
        {
            DurationFrames = 60,
            Tracks = [new LayerAnimationTrack { LayerId = layer.Id, InFrame = 0, OutFrame = 60, PositionX = [Key(0, 960)] }],
        };

        var reframed = ExportPresetLibrary.ReframeCopy(source, 1080, 1920);
        string json = ManifestJson.Serialize(reframed.Manifest);
        var reloaded = ManifestJson.Deserialize(json);

        Assert.Equal(json, ManifestJson.Serialize(reloaded));
        ProjectValidator.Validate(reloaded);
        Assert.Equal(1080, reloaded.Width);
        Assert.Equal(1920, reloaded.Height);
        Assert.Equal(reframed.Manifest.Layers[0].Transform.Origin.X, reloaded.Layers[0].Transform.Origin.X, 6);
        Assert.Equal(reframed.Manifest.Timeline!.Tracks[0].PositionX[0].Value, reloaded.Timeline!.Tracks[0].PositionX[0].Value, 6);
    }

    private static AnimationKeyframe Key(int frame, double value, string interpolation = "linear") =>
        new() { Frame = frame, Value = value, Interpolation = interpolation };

    private static ProjectLayerRecord Layer(string name, double x, double y, double width, double height,
        bool group = false, bool adjustment = false, byte red = 128, byte green = 128, byte blue = 128)
    {
        var layer = new ProjectLayerRecord
        {
            Id = Guid.NewGuid(),
            Name = name,
            IsVisible = true,
            Opacity = 1,
            BlendMode = LayerBlendMode.Normal,
            Transform = new LayerTransform { Origin = new PointD(x, y), Size = new SizeD(width, height) },
        };
        if (group) layer.IsGroup = true;
        else if (adjustment) layer.Adjustment = new LayerAdjustment { Kind = AdjustmentKind.Invert };
        else layer.ImageFile = ProjectValidator.Uuid(layer.Id) + ".png";
        return layer;
    }

    private static ProjectSnapshot Snapshot(int width, int height, params ProjectLayerRecord[] layers)
    {
        var images = new Dictionary<Guid, Surface>();
        foreach (var layer in layers.Where(candidate => candidate.ImageFile is not null))
        {
            images[layer.Id] = Solid(8, 8, 200, 40, 40);
        }
        return new ProjectSnapshot
        {
            Manifest = new ProjectManifest
            {
                DocumentId = Guid.NewGuid(),
                Width = width,
                Height = height,
                ActiveLayerId = layers.Length > 0 ? layers[0].Id : null,
                Layers = layers.ToList(),
            },
            Images = images,
            Masks = new Dictionary<Guid, MaskSurface>(),
        };
    }

    /// <summary>An opaque solid surface in premultiplied RGBA, the currency the compositor renders.</summary>
    private static Surface Solid(int width, int height, byte red, byte green, byte blue)
    {
        var surface = new Surface(width, height);
        for (int i = 0; i < surface.Pixels.Length; i += 4)
        {
            surface.Pixels[i] = red;
            surface.Pixels[i + 1] = green;
            surface.Pixels[i + 2] = blue;
            surface.Pixels[i + 3] = 255;
        }
        return surface;
    }

    private static (byte Red, byte Green, byte Blue, byte Alpha) Pixel(Surface surface, int x, int y)
    {
        int index = y * surface.Stride + x * 4;
        return (surface.Pixels[index], surface.Pixels[index + 1], surface.Pixels[index + 2], surface.Pixels[index + 3]);
    }
}
