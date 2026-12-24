using Xunit;

namespace Compositor.Core.Tests;

public sealed class ProjectReviewLibraryTests
{
    [Fact]
    public void BlackFrameIsReportedAsAWarning()
    {
        var manifest = Manifest();
        var snapshot = Snapshot(manifest, Solid(8, 8, 0, 0, 0, 255));

        var report = ProjectReviewLibrary.Analyze(manifest, [new ProjectReviewFrame(1, snapshot)]);

        var finding = Assert.Single(report.Findings, item => item.Kind == "black_frame");
        Assert.Equal("warning", finding.Severity);
        Assert.Equal(1, finding.FrameStart);
        Assert.Equal(1, finding.FrameEnd);
    }

    [Fact]
    public void TextLayerOutsideTheCanvasIsReported()
    {
        var manifest = Manifest();
        var id = manifest.Layers[0].Id;
        manifest.Layers[0] = new ProjectLayerRecord
        {
            Id = id,
            Name = "Subtitle",
            IsVisible = true,
            ImageFile = ProjectValidator.Uuid(id) + ".png",
            Transform = new LayerTransform { Origin = new PointD(6, 6), Size = new SizeD(4, 4) },
            Text = new LayerTextStyle
            {
                Content = "Out of bounds",
                FontName = "Arial",
                FontSize = 12,
                Red = 1,
                Green = 1,
                Blue = 1,
                Alignment = TextAlignment.Left,
            },
        };
        var snapshot = Snapshot(manifest, Solid(4, 4, 255, 255, 255, 255));

        var report = ProjectReviewLibrary.Analyze(manifest, [new ProjectReviewFrame(0, snapshot)]);

        var finding = Assert.Single(report.Findings, item => item.Kind == "text_out_of_bounds");
        Assert.Equal("warning", finding.Severity);
        Assert.Equal("Subtitle", finding.Layer);
        Assert.Equal(0, finding.FrameStart);
    }

    [Fact]
    public void WhiteSubtitleOnWhiteBackgroundIsReportedAsLowContrast()
    {
        var manifest = Manifest();
        var backgroundId = manifest.Layers[0].Id;
        var textId = Guid.Parse("22222222-2222-4222-8222-222222222222");
        manifest.Layers.Add(new ProjectLayerRecord
        {
            Id = textId,
            Name = "Subtitle",
            IsVisible = true,
            ImageFile = ProjectValidator.Uuid(textId) + ".png",
            Transform = new LayerTransform { Origin = new PointD(2, 2), Size = new SizeD(4, 4) },
            Text = new LayerTextStyle
            {
                Content = "White on white",
                FontName = "Arial",
                FontSize = 12,
                Red = 1,
                Green = 1,
                Blue = 1,
                Alignment = TextAlignment.Center,
            },
        });
        var snapshot = new ProjectSnapshot
        {
            Manifest = manifest,
            Images = new Dictionary<Guid, Surface>
            {
                [backgroundId] = Solid(8, 8, 255, 255, 255, 255),
                [textId] = Solid(4, 4, 255, 255, 255, 255),
            },
            Masks = new Dictionary<Guid, MaskSurface>(),
        };

        var report = ProjectReviewLibrary.Analyze(manifest, [new ProjectReviewFrame(0, snapshot)]);

        var finding = Assert.Single(report.Findings, item => item.Kind == "low_contrast");
        Assert.Equal("warning", finding.Severity);
        Assert.Equal("Subtitle", finding.Layer);
        Assert.NotNull(finding.Metrics);
        Assert.True(finding.Metrics!["contrastRatio"] < 1.1);
    }

    [Fact]
    public void EndBrandThatOnlyFlashesAtTheEndIsReported()
    {
        var manifest = Manifest();
        var textId = Guid.Parse("22222222-2222-4222-8222-222222222222");
        manifest.Layers.Add(new ProjectLayerRecord
        {
            Id = textId,
            Name = "Brand",
            IsVisible = true,
            ImageFile = ProjectValidator.Uuid(textId) + ".png",
            Transform = new LayerTransform { Origin = new PointD(2, 2), Size = new SizeD(4, 4) },
            Text = new LayerTextStyle
            {
                Content = "Brand",
                FontName = "Arial",
                FontSize = 12,
                Red = 0,
                Green = 0,
                Blue = 0,
                Alignment = TextAlignment.Center,
            },
        });
        manifest.Timeline!.Tracks.Add(new LayerAnimationTrack
        {
            LayerId = textId,
            InFrame = 2,
            OutFrame = 3,
        });
        var snapshot = new ProjectSnapshot
        {
            Manifest = manifest,
            Images = new Dictionary<Guid, Surface>
            {
                [manifest.Layers[0].Id] = Solid(8, 8, 255, 255, 255, 255),
                [textId] = Solid(4, 4, 0, 0, 0, 255),
            },
            Masks = new Dictionary<Guid, MaskSurface>(),
        };

        var report = ProjectReviewLibrary.Analyze(manifest, [new ProjectReviewFrame(2, snapshot)]);

        var finding = Assert.Single(report.Findings, item => item.Kind == "end_brand_short");
        Assert.Equal("warning", finding.Severity);
        Assert.Equal("Brand", finding.Layer);
    }

    [Fact]
    public void RapidCutsAreReportedAsTooDense()
    {
        var manifest = Manifest();
        manifest.Timeline!.DurationFrames = 24;
        var frames = new List<ProjectReviewFrame>();
        for (int frame = 0; frame < 24; frame++)
        {
            var snapshot = Snapshot(manifest, frame / 4 % 2 == 0
                ? Solid(8, 8, 240, 30, 30, 255)
                : Solid(8, 8, 30, 30, 240, 255));
            frames.Add(new ProjectReviewFrame(frame, snapshot));
        }

        var report = ProjectReviewLibrary.Analyze(manifest, frames);

        var finding = Assert.Single(report.Findings, item => item.Kind == "cuts_too_dense");
        Assert.Equal("warning", finding.Severity);
        Assert.True(finding.Metrics!["averageShotFrames"] < 24 * 0.75);
    }

    [Fact]
    public void LongIdenticalVideoRunIsReportedAsAnAbnormalStill()
    {
        var manifest = Manifest();
        var assetId = Guid.Parse("33333333-3333-4333-8333-333333333333");
        manifest.Timeline!.DurationFrames = 72;
        manifest.Media =
        [
            new ProjectMediaAsset
            {
                Id = assetId,
                Name = "Clip",
                Extension = ".mp4",
                DurationTicks = TimeSpan.FromSeconds(3).Ticks,
                Width = 8,
                Height = 8,
                HasVideo = true,
                HasAudio = false,
            },
        ];
        manifest.Timeline.Tracks.Add(new LayerAnimationTrack
        {
            LayerId = manifest.Layers[0].Id,
            InFrame = 0,
            OutFrame = 72,
            ContentOffsetFrames = 0,
            Media = new MediaClip { AssetId = assetId },
        });
        var frames = Enumerable.Range(0, 72)
            .Select(frame => new ProjectReviewFrame(frame, Snapshot(manifest, Solid(8, 8, 120, 80, 40, 255))))
            .ToList();

        var report = ProjectReviewLibrary.Analyze(manifest, frames);

        var finding = Assert.Single(report.Findings, item => item.Kind == "abnormal_still");
        Assert.Equal("warning", finding.Severity);
        Assert.Equal(0, finding.FrameStart);
        Assert.Equal(71, finding.FrameEnd);
    }

    [Fact]
    public void LoudAudioPeakNearACutIsReported()
    {
        var manifest = Manifest();
        manifest.Timeline!.DurationFrames = 24;
        var frames = new List<ProjectReviewFrame>();
        for (int frame = 0; frame < 24; frame++)
        {
            var snapshot = Snapshot(manifest, frame / 4 % 2 == 0
                ? Solid(8, 8, 240, 30, 30, 255)
                : Solid(8, 8, 30, 30, 240, 255));
            frames.Add(new ProjectReviewFrame(frame, snapshot));
        }
        var peaks = new float[24];
        peaks[9] = 0.98f;

        var report = ProjectReviewLibrary.Analyze(manifest, frames, new ProjectReviewAudio(peaks));

        var finding = Assert.Single(report.Findings, item => item.Kind == "audio_peak_near_cut");
        Assert.Equal("info", finding.Severity);
        Assert.Equal(9, finding.FrameStart);
        Assert.Equal(1, finding.Metrics!["framesFromCut"]);
    }

    [Fact]
    public void ReportIncludesSpecsAndMissingStructureHints()
    {
        var manifest = Manifest();
        var snapshot = Snapshot(manifest, Solid(8, 8, 120, 80, 40, 255));

        var report = ProjectReviewLibrary.Analyze(manifest, [new ProjectReviewFrame(0, snapshot)]);

        Assert.Equal(8, report.Specs.Width);
        Assert.Equal(8, report.Specs.Height);
        Assert.Equal(24, report.Specs.FramesPerSecond);
        Assert.Equal(3, report.Specs.DurationFrames);
        Assert.False(report.Specs.HasIndependentTextLayer);
        Assert.False(report.Specs.HasVideoClip);
        Assert.Contains(report.Findings, item => item.Kind == "structure_missing_text");
        Assert.Contains(report.Findings, item => item.Kind == "structure_missing_video");
    }

    [Fact]
    public void LowVariationShotIsReportedAsCompositionallySimilar()
    {
        var manifest = Manifest();
        var assetId = Guid.Parse("33333333-3333-4333-8333-333333333333");
        manifest.Timeline!.DurationFrames = 72;
        manifest.Media =
        [
            new ProjectMediaAsset
            {
                Id = assetId,
                Name = "Clip",
                Extension = ".mp4",
                DurationTicks = TimeSpan.FromSeconds(3).Ticks,
                Width = 8,
                Height = 8,
                HasVideo = true,
                HasAudio = false,
            },
        ];
        manifest.Timeline.Tracks.Add(new LayerAnimationTrack
        {
            LayerId = manifest.Layers[0].Id,
            InFrame = 0,
            OutFrame = 72,
            ContentOffsetFrames = 0,
            Media = new MediaClip { AssetId = assetId },
        });
        var frames = Enumerable.Range(0, 72)
            .Select(frame => new ProjectReviewFrame(frame, Snapshot(manifest,
                Solid(8, 8, (byte)(120 + frame % 2 * 4), 80, 40, 255))))
            .ToList();

        var report = ProjectReviewLibrary.Analyze(manifest, frames);

        var finding = Assert.Single(report.Findings, item => item.Kind == "composition_similar");
        Assert.Equal("info", finding.Severity);
        Assert.Equal(0, finding.FrameStart);
        Assert.Equal(71, finding.FrameEnd);
    }

    private static ProjectManifest Manifest()
    {
        var id = Guid.Parse("11111111-1111-4111-8111-111111111111");
        return new ProjectManifest
        {
            Version = 14,
            DocumentId = Guid.NewGuid(),
            Width = 8,
            Height = 8,
            ActiveLayerId = id,
            Timeline = new ProjectTimeline { DurationFrames = 3, FramesPerSecond = 24 },
            Layers =
            [
                new ProjectLayerRecord
                {
                    Id = id,
                    Name = "Black",
                    IsVisible = true,
                    ImageFile = ProjectValidator.Uuid(id) + ".png",
                    Transform = new LayerTransform { Origin = new PointD(0, 0), Size = new SizeD(8, 8) },
                },
            ],
        };
    }

    private static ProjectSnapshot Snapshot(ProjectManifest manifest, Surface surface) => new()
    {
        Manifest = manifest,
        Images = new Dictionary<Guid, Surface> { [manifest.Layers[0].Id] = surface },
        Masks = new Dictionary<Guid, MaskSurface>(),
    };

    private static Surface Solid(int width, int height, byte red, byte green, byte blue, byte alpha)
    {
        var surface = new Surface(width, height);
        for (int i = 0; i < surface.Pixels.Length; i += 4)
        {
            surface.Pixels[i] = red;
            surface.Pixels[i + 1] = green;
            surface.Pixels[i + 2] = blue;
            surface.Pixels[i + 3] = alpha;
        }
        return surface;
    }
}
