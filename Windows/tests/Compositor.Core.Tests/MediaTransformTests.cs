using System.Text.Json.Nodes;
using Xunit;

namespace Compositor.Core.Tests;

public sealed class MediaTransformTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TransformKeepsMediaSourcesThroughPreviewCommitAndHistory(bool automation)
    {
        var document = EditorDocument.Create(320, 180);
        var asset = new ProjectMediaAsset { Id = Guid.NewGuid(), Name = "Source", Extension = ".mp4",
            DurationTicks = TimeSpan.TicksPerSecond * 6, Width = 320, Height = 180, HasVideo = true };
        string source = Path.Combine(Path.GetTempPath(), "media-transform-source.mp4");
        var layer = document.ImportMedia(asset, source, new Surface(320, 180), 0)!;
        if (automation)
            EditorAutomation.Apply(document, "editor_layer_transform", new JsonObject
                { ["layerId"] = layer.Id.ToString(), ["x"] = 20, ["width"] = 160, ["height"] = 90 });
        else
        {
            var draft = document.BeginTransformDraft([layer.Id])!;
            var placement = draft.Value; placement.Origin = new(20, 0); placement.Size = new(160, 90);
            var preview = draft.Preview(placement)!;
            Assert.Equal(asset, Assert.Single(preview.Snapshot.Manifest.Media!));
            Assert.Equal(source, preview.Snapshot.MediaFiles[asset.Id]);
            ProjectValidator.Validate(preview.Snapshot.Manifest);
            Assert.True(document.CommitTransform(preview));
        }

        Assert.Equal(asset, Assert.Single(document.Snapshot.Manifest.Media!));
        Assert.Equal(source, document.CaptureSave().Snapshot.MediaFiles[asset.Id]);
        Assert.Equal(160, document.Snapshot.Manifest.Layers.Single(item => item.Id == layer.Id).Transform.Size.Width);
        Assert.True(document.Undo());
        Assert.Equal(asset, Assert.Single(document.Snapshot.Manifest.Media!));
        Assert.Equal(320, document.Snapshot.Manifest.Layers.Single(item => item.Id == layer.Id).Transform.Size.Width);
        Assert.True(document.Redo());
        Assert.Equal(asset, Assert.Single(document.Snapshot.Manifest.Media!));
        Assert.Equal(source, document.Snapshot.MediaFiles[asset.Id]);
        Assert.NotNull(document.AddMediaClip(asset.Id, new Surface(320, 180), 0));
        ProjectValidator.Validate(document.CaptureSave().Snapshot.Manifest);
    }
}
