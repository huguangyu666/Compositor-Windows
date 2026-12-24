using System.Text.Json;
using Xunit;

namespace Compositor.Core.Tests;

public sealed class ManifestSizeTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "compositor-manifest-size", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
    }

    [Fact]
    public async Task IndentationCanExceedTheBudgetWhenCompactMetadataStillFits()
    {
        var document = WithGroups(9000, 192);
        var manifest = document.Snapshot.Manifest;
        Assert.True(ManifestJson.SerializeToUtf8(manifest).Length > Limits.ManifestMaxBytes);
        Assert.True(JsonSerializer.SerializeToUtf8Bytes(manifest, ManifestJson.CompactOptions).Length <= Limits.ManifestMaxBytes);

        await ProjectStore.SaveAsync(document.CaptureSave().Snapshot, root);
        Assert.True(new FileInfo(Path.Combine(root, "manifest.json")).Length <= Limits.ManifestMaxBytes);
        var loaded = await ProjectStore.LoadAsync(root);
        Assert.Equal(ManifestJson.Serialize(manifest), ManifestJson.Serialize(loaded.Manifest));
        Assert.Equal(document.Snapshot.Images.Keys, loaded.Images.Keys);
    }

    [Fact]
    public async Task CompactMetadataBeyondTheBudgetLeavesThePreviousSaveIntact()
    {
        var small = EditorDocument.Create(1, 1);
        await ProjectStore.SaveAsync(small.CaptureSave().Snapshot, root);
        byte[] previous = await File.ReadAllBytesAsync(Path.Combine(root, "manifest.json"));
        var large = WithGroups(9000, 500);
        Assert.True(JsonSerializer.SerializeToUtf8Bytes(large.Snapshot.Manifest, ManifestJson.CompactOptions).Length > Limits.ManifestMaxBytes);

        await Assert.ThrowsAsync<ProjectFormatException>(() => ProjectStore.SaveAsync(large.CaptureSave().Snapshot, root));
        Assert.Equal(previous, await File.ReadAllBytesAsync(Path.Combine(root, "manifest.json")));
        var restored = await ProjectStore.LoadAsync(root);
        Assert.Equal(small.Snapshot.Manifest.DocumentId, restored.Manifest.DocumentId);
    }

    [Fact]
    public void DuplicationCannotPublishMetadataThatWillExceedTheSaveBudget()
    {
        var document = WithGroups(4500, 500);
        var parent = document.Snapshot.Manifest.Layers[1];
        foreach (var child in document.Snapshot.Manifest.Layers.Skip(2)) child.ParentId = parent.Id;
        Assert.True(JsonSerializer.SerializeToUtf8Bytes(document.Snapshot.Manifest, ManifestJson.CompactOptions).Length <= Limits.ManifestMaxBytes);
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);
        var history = document.CurrentHistoryId;

        Assert.Empty(document.DuplicateLayers([parent.Id]));
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
        Assert.Equal(history, document.CurrentHistoryId);
        Assert.False(document.CanUndo);
    }

    [Fact]
    public async Task PuppetPinsAcceptMetadataThatFitsTheSaveBudgetAndRoundTrip()
    {
        var document = WithGroups(9000, 192, 8);
        var layer = document.Snapshot.Manifest.Layers[0];
        var mesh = PuppetPinTests.Mesh();
        var history = document.CurrentHistoryId;
        Assert.True(ManifestJson.SerializeToUtf8(document.Snapshot.Manifest).Length > Limits.ManifestMaxBytes);

        Assert.True(document.SetPuppetPinAnimation(layer.Id, mesh));
        Assert.True(JsonSerializer.SerializeToUtf8Bytes(document.Snapshot.Manifest, ManifestJson.CompactOptions).Length <= Limits.ManifestMaxBytes);
        await ProjectStore.SaveAsync(document.CaptureSave().Snapshot, root);
        var loaded = await ProjectStore.LoadAsync(root);
        Assert.Equal(PuppetPinDeformer.Evaluate(mesh, .5), PuppetPinDeformer.Evaluate(loaded.Manifest.Timeline!.Tracks.Single().Mesh!, .5));
        Assert.True(document.Undo());
        Assert.Equal(history, document.CurrentHistoryId);
        Assert.True(document.Redo());
        Assert.Equal(PuppetPinDeformer.Evaluate(mesh, .5), PuppetPinDeformer.Evaluate(document.Snapshot.Manifest.Timeline!.Tracks.Single().Mesh!, .5));
    }

    [Fact]
    public void PuppetPinsRejectOversizedCompactMetadataWithoutChangingHistory()
    {
        var document = WithGroups(9000, 500, 8);
        var history = document.CurrentHistoryId;
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);
        Assert.True(JsonSerializer.SerializeToUtf8Bytes(document.Snapshot.Manifest, ManifestJson.CompactOptions).Length > Limits.ManifestMaxBytes);

        var error = Assert.Throws<ProjectFormatException>(() => document.SetPuppetPinAnimation(document.Snapshot.Manifest.Layers[0].Id, PuppetPinTests.Mesh()));
        Assert.Equal(ProjectErrorKind.TooLarge, error.Kind);
        Assert.Contains("0 bytes available", error.Message);
        Assert.Contains("mesh uses", error.Message);
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
        Assert.Equal(history, document.CurrentHistoryId);
        Assert.False(document.CanUndo);
    }

    private static EditorDocument WithGroups(int count, int nameLength, int side = 1)
    {
        var document = EditorDocument.Create(side, side);
        for (int index = 0; index < count; index++)
        {
            document.Snapshot.Manifest.Layers.Add(new ProjectLayerRecord
            {
                Id = Guid.NewGuid(),
                Name = new string('a', nameLength),
                IsGroup = true,
                IsVisible = true,
                Transform = new LayerTransform { Origin = new(0, 0), Size = new(1, 1) },
            });
        }
        return document;
    }
}
