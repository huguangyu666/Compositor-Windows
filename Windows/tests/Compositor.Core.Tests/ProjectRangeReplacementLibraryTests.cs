using Xunit;

namespace Compositor.Core.Tests;

public sealed class ProjectRangeReplacementLibraryTests
{
    [Fact]
    public void ReplacingTheWholeClipReusesTheLayerNameAndTransform()
    {
        var source = Snapshot();
        var originalLayer = source.Manifest.Layers[0];
        var originalTransform = originalLayer.Transform;
        var newAsset = Asset(Guid.Parse("22222222-2222-4222-8222-222222222222"), "Replacement", 48);
        var newPoster = Solid(8, 8, 0, 0, 255, 255);
        string newPath = Path.Combine(Path.GetTempPath(), "replacement.mp4");
        string before = ManifestJson.Serialize(source.Manifest);

        var result = ProjectRangeReplacementLibrary.ReplaceVideoRange(
            source, newAsset, newPath, newPoster, 0, 24, 0);

        Assert.Equal(originalLayer.Id, result.ReplacementLayerId);
        Assert.Equal(newAsset.Id, result.NewAssetId);
        Assert.Equal(before, ManifestJson.Serialize(source.Manifest));
        var layer = Assert.Single(result.Snapshot.Manifest.Layers);
        Assert.Equal(originalLayer.Id, layer.Id);
        Assert.Equal(originalLayer.Name, layer.Name);
        Assert.Equal(originalTransform.Origin, layer.Transform.Origin);
        Assert.Equal(originalTransform.Size, layer.Transform.Size);
        Assert.Same(newPoster, result.Snapshot.Images[layer.Id]);
        var track = Assert.Single(result.Snapshot.Manifest.Timeline!.Tracks);
        Assert.Equal(newAsset.Id, track.Media!.AssetId);
        Assert.Equal(0, track.InFrame);
        Assert.Equal(24, track.OutFrame);
        Assert.Equal(newPath, result.Snapshot.MediaFiles[newAsset.Id]);
    }

    [Fact]
    public void ReplacingTheMiddleRangeSplitsTheClipAndKeepsOutsideFramesUnchanged()
    {
        var source = Snapshot();
        var original = source.Manifest.Layers[0];
        var newAsset = Asset(Guid.Parse("22222222-2222-4222-8222-222222222222"), "Replacement", 48);
        var newPoster = Solid(8, 8, 0, 0, 255, 255);

        var result = ProjectRangeReplacementLibrary.ReplaceVideoRange(
            source, newAsset, Path.Combine(Path.GetTempPath(), "replacement.mp4"), newPoster, 8, 16, 4);

        Assert.Equal(3, result.Snapshot.Manifest.Layers.Count);
        Assert.Equal(2, result.AddedLayerIds.Count);
        var replacement = result.Snapshot.Manifest.Layers.Single(layer => layer.Id == original.Id);
        Assert.Equal("Shot", replacement.Name);
        Assert.Equal(original.Transform.Origin, replacement.Transform.Origin);
        Assert.Equal(original.Transform.Size, replacement.Transform.Size);
        var before = result.Snapshot.Manifest.Layers.Single(layer => result.AddedLayerIds.Contains(layer.Id) && layer.Name.Contains("before"));
        var after = result.Snapshot.Manifest.Layers.Single(layer => result.AddedLayerIds.Contains(layer.Id) && layer.Name.Contains("after"));
        var tracks = result.Snapshot.Manifest.Timeline!.Tracks.ToDictionary(track => track.LayerId);
        Assert.Equal((0, 8), (tracks[before.Id].InFrame, tracks[before.Id].OutFrame));
        Assert.Equal((8, 16), (tracks[original.Id].InFrame, tracks[original.Id].OutFrame));
        Assert.Equal((16, 24), (tracks[after.Id].InFrame, tracks[after.Id].OutFrame));
        Assert.Equal(0, tracks[before.Id].Media!.SourceInTicks);
        long fourFrames = (long)((Int128)4 * TimeSpan.TicksPerSecond / 24);
        long sixteenFrames = (long)((Int128)16 * TimeSpan.TicksPerSecond / 24);
        Assert.Equal(fourFrames, tracks[original.Id].Media!.SourceInTicks);
        Assert.Equal(sixteenFrames, tracks[after.Id].Media!.SourceInTicks);
        Assert.Equal((byte)255, Center(result.Snapshot, 4).Red);
        Assert.Equal((byte)255, Center(result.Snapshot, 12).Blue);
        Assert.Equal((byte)255, Center(result.Snapshot, 20).Red);
    }

    [Fact]
    public void RepeatedReplacementKeepsTheOriginalLayerIdentityAndRefusesShortMedia()
    {
        var source = Snapshot();
        var original = source.Manifest.Layers[0];
        var firstAsset = Asset(Guid.Parse("22222222-2222-4222-8222-222222222222"), "First", 48);
        var first = ProjectRangeReplacementLibrary.ReplaceVideoRange(
            source, firstAsset, Path.Combine(Path.GetTempPath(), "first.mp4"),
            Solid(8, 8, 0, 0, 255, 255), 8, 16, 4);
        var secondAsset = Asset(Guid.Parse("33333333-3333-4333-8333-333333333333"), "Second", 48);

        var second = ProjectRangeReplacementLibrary.ReplaceVideoRange(
            first.Snapshot, secondAsset, Path.Combine(Path.GetTempPath(), "second.mp4"),
            Solid(8, 8, 0, 255, 0, 255), 10, 14, 2);

        Assert.Equal(original.Id, second.ReplacementLayerId);
        Assert.Equal("Shot", second.Snapshot.Manifest.Layers.Single(layer => layer.Id == original.Id).Name);
        Assert.Equal(5, second.Snapshot.Manifest.Layers.Count);
        var tooShort = Asset(Guid.Parse("44444444-4444-4444-8444-444444444444"), "Short", 2);
        string before = ManifestJson.Serialize(second.Snapshot.Manifest);
        Assert.Throws<ArgumentException>(() => ProjectRangeReplacementLibrary.ReplaceVideoRange(
            second.Snapshot, tooShort, Path.Combine(Path.GetTempPath(), "short.mp4"),
            Solid(8, 8, 255, 255, 0, 255), 0, 24, 0));
        Assert.Equal(before, ManifestJson.Serialize(second.Snapshot.Manifest));
    }

    private static ProjectSnapshot Snapshot()
    {
        var layerId = Guid.Parse("11111111-1111-4111-8111-111111111111");
        var assetId = Guid.Parse("aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa");
        var asset = Asset(assetId, "Original", 72);
        var manifest = new ProjectManifest
        {
            Version = 14,
            DocumentId = Guid.NewGuid(),
            Width = 8,
            Height = 8,
            ActiveLayerId = layerId,
            Media = [asset],
            Timeline = new ProjectTimeline
            {
                DurationFrames = 24,
                FramesPerSecond = 24,
                Tracks =
                [
                    new LayerAnimationTrack
                    {
                        LayerId = layerId,
                        InFrame = 0,
                        OutFrame = 24,
                        ContentOffsetFrames = 0,
                        Media = new MediaClip { AssetId = assetId },
                    },
                ],
            },
            Layers =
            [
                new ProjectLayerRecord
                {
                    Id = layerId,
                    Name = "Shot",
                    IsVisible = true,
                    ImageFile = ProjectValidator.Uuid(layerId) + ".png",
                    Transform = new LayerTransform
                    {
                        Origin = new PointD(1, 2),
                        Size = new SizeD(6, 4),
                        Rotation = 12,
                    },
                },
            ],
        };
        return new ProjectSnapshot
        {
            Manifest = manifest,
            Images = new Dictionary<Guid, Surface> { [layerId] = Solid(8, 8, 255, 0, 0, 255) },
            Masks = new Dictionary<Guid, MaskSurface>(),
            MediaFiles = new Dictionary<Guid, string>
            {
                [assetId] = Path.Combine(Path.GetTempPath(), "original.mp4"),
            },
        };
    }

    private static ProjectMediaAsset Asset(Guid id, string name, int frames) => new()
    {
        Id = id,
        Name = name,
        Extension = ".mp4",
        DurationTicks = (long)Math.Ceiling(frames * (double)TimeSpan.TicksPerSecond / 24),
        Width = 8,
        Height = 8,
        HasVideo = true,
        HasAudio = false,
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

    private static (byte Red, byte Green, byte Blue, byte Alpha) Center(ProjectSnapshot snapshot, int frame)
    {
        var rendered = new CanvasCompositor(AnimationEvaluator.Evaluate(snapshot, frame)).Render();
        int offset = 4 * rendered.Stride + 4 * 4;
        return (rendered.Pixels[offset], rendered.Pixels[offset + 1], rendered.Pixels[offset + 2], rendered.Pixels[offset + 3]);
    }
}
