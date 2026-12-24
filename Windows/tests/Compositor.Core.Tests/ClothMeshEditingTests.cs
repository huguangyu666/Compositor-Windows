using Xunit;

namespace Compositor.Core.Tests;

public sealed class ClothMeshEditingTests
{
    [Fact]
    public void ClothRoundTripsAndPreservesClip()
    {
        var doc = EditorDocument.Create(8, 8);
        var id = doc.Snapshot.Manifest.Layers[0].Id;
        var mesh = PuppetPinTests.Mesh();
        mesh.PinAnimation = null;
        mesh.PinnedVertices = [0, 1];
        Assert.True(doc.SetClothMesh(id, mesh));
        Assert.Equal(13, doc.Snapshot.Manifest.Version);
        Assert.True(doc.SetAnimationClip(id, 2, 22));
        mesh.CycleSeconds = 2;
        Assert.True(doc.SetClothMesh(id, mesh));
        var copy = ManifestJson.Deserialize(ManifestJson.Serialize(doc.Snapshot.Manifest));
        ProjectValidator.Validate(copy);
        var track = copy.Timeline!.Tracks.Single();
        Assert.Equal(2, track.InFrame);
        Assert.Equal(22, track.OutFrame);
        Assert.Equal(2d, track.Mesh!.CycleSeconds);
        Assert.True(doc.Undo());
        Assert.NotEqual(2d, doc.Snapshot.Manifest.Timeline!.Tracks.Single().Mesh!.CycleSeconds);
    }

    [Fact]
    public void CannotOverwriteRigOrApplyWrongDimensions()
    {
        var doc = EditorDocument.Create(8, 8);
        var id = doc.Snapshot.Manifest.Layers[0].Id;
        var mesh = PuppetPinTests.Mesh();
        Assert.False(doc.SetClothMesh(id, mesh));
        mesh.PinAnimation = null;
        mesh.PinnedVertices = [0];
        mesh.Width = 9;
        Assert.False(doc.SetClothMesh(id, mesh));
        mesh.Width = 8;
        Assert.True(doc.SetPuppetPinAnimation(id, PuppetPinTests.Mesh()));
        Assert.False(doc.SetClothMesh(id, mesh));
    }
}
