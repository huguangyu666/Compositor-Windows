using System.Text.Json.Nodes;
using Xunit;

namespace Compositor.Core.Tests;

public sealed class PuppetAttachmentTests
{
    [Fact]
    public void AnOffCenterAnchorFollowsTheRenderedPinWhileTheChildRotates()
    {
        var doc = EditorDocument.Create(80, 60);
        var body = doc.ImportImage(new Surface(8, 8), "Body");
        var head = doc.ImportImage(new Surface(16, 12), "Head");
        var mesh = PuppetPinTests.Mesh();
        Assert.True(doc.SetAnimationSettings(48, 48, false));
        Assert.True(doc.SetPuppetPinAnimation(body.Id, mesh));
        Assert.True(doc.SetAnimationClip(body.Id, 4, 44));
        Assert.True(doc.SetAnimationKeys(body.Id, 0, new Dictionary<AnimationProperty, double>
        {
            [AnimationProperty.PositionX] = 30, [AnimationProperty.PositionY] = 37,
            [AnimationProperty.Rotation] = 23, [AnimationProperty.ScaleX] = 3,
        }));
        doc.Snapshot.Manifest.Layers.Single(layer => layer.Id == body.Id).Transform.FlipX = true;
        Assert.True(doc.SetAnimationKeys(head.Id, 40, new Dictionary<AnimationProperty, double>
        {
            [AnimationProperty.PositionX] = 70, [AnimationProperty.Rotation] = 32,
            [AnimationProperty.ScaleY] = 1.4,
        }));
        var json = JsonNode.Parse(ManifestJson.Serialize(doc.Snapshot.Manifest))!;
        json["version"] = 22;
        var pin = mesh.PinAnimation!.Pins[2];
        var headTrack = json["timeline"]!["tracks"]!.AsArray().Single(track => track!["layerID"]!.GetValue<string>() == ProjectValidator.Uuid(head.Id))!;
        headTrack["pinAttachment"] = JsonNode.Parse($$"""
            {"targetLayerID":"{{body.Id}}","targetPinID":"{{pin.Id}}","anchor":[0.25,0.9]}
            """);
        var source = new ProjectSnapshot { Manifest = ManifestJson.Deserialize(json.ToJsonString()), Images = doc.Snapshot.Images, Masks = doc.Snapshot.Masks };
        var bodyBase = AnimationEvaluator.Evaluate(doc.Snapshot, 4).Manifest.Layers.Single(layer => layer.Id == body.Id).Transform;
        string before = ManifestJson.Serialize(source.Manifest);

        foreach (int frame in new[] { 4, 5, 17, 33, 44, 47 })
        {
            var shown = AnimationEvaluator.Evaluate(source, frame).Manifest.Layers.Single(layer => layer.Id == head.Id);
            double seconds = (Math.Clamp(frame, 4, 43) - 4) / 48d;
            var vertices = PuppetPinDeformer.Evaluate(mesh, seconds);
            var target = bodyBase.Point(new(1 - (vertices[pin.Vertex * 2] + .5) / mesh.Width, (vertices[pin.Vertex * 2 + 1] + .5) / mesh.Height));
            var anchor = shown.Transform.Point(new(.25, .9));
            Assert.Equal(target.X, anchor.X, 8);
            Assert.Equal(target.Y, anchor.Y, 8);
            Assert.Equal(32, shown.Transform.Rotation);
            Assert.Equal(12 * 1.4, shown.Transform.Size.Height, 8);
        }

        Assert.Equal(before, ManifestJson.Serialize(source.Manifest));
    }

    [Fact]
    public async Task BindingIsUndoableAndPortableWithoutBakingChildKeys()
    {
        var (doc, head, attachment) = Fixture();
        Assert.True(doc.SetAnimationKeys(head, 0, new Dictionary<AnimationProperty, double> { [AnimationProperty.PositionX] = 66 }));
        Guid before = doc.CurrentHistoryId;

        Assert.False(doc.SetPuppetPinAttachment(head, attachment with { TargetPinId = Guid.NewGuid() }));
        Assert.False(doc.SetPuppetPinAttachment(head, attachment with { Anchor = new(double.NaN, .5) }));
        Assert.False(doc.SetPuppetPinAttachment(attachment.TargetLayerId, attachment));
        Assert.Equal(before, doc.CurrentHistoryId);
        Assert.True(doc.SetPuppetPinAttachment(head, attachment));
        Assert.Equal(22, doc.Snapshot.Manifest.Version);
        Assert.Equal(attachment, Track(doc, head).PinAttachment);
        Assert.Equal(66d, Assert.Single(Track(doc, head).PositionX).Value);

        Assert.True(doc.Undo());
        Assert.Equal(before, doc.CurrentHistoryId);
        Assert.Null(Track(doc, head).PinAttachment);
        Assert.Equal(19, doc.Snapshot.Manifest.Version);
        Assert.True(doc.Redo());
        var invalid = ManifestJson.Deserialize(ManifestJson.Serialize(doc.Snapshot.Manifest));
        invalid.Version = 21;
        Assert.Throws<ProjectFormatException>(() => ProjectValidator.Validate(invalid));

        string folder = Path.Combine(Path.GetTempPath(), $"CompositorAttachment-{Guid.NewGuid():N}.comp");
        try
        {
            const int frame = 12;
            var expected = new CanvasCompositor(AnimationEvaluator.Evaluate(doc.Snapshot, frame)).Render().Pixels;
            await ProjectStore.SaveAsync(doc.CaptureSave().Snapshot, folder);
            var reopened = await ProjectStore.LoadAsync(folder);
            Assert.Equal(attachment, reopened.Manifest.Timeline!.Tracks.Single(track => track.LayerId == head).PinAttachment);
            Assert.Equal(expected, new CanvasCompositor(AnimationEvaluator.Evaluate(reopened, frame)).Render().Pixels);
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }

        Assert.True(doc.SetPuppetPinAttachment(head, null));
        Assert.Null(Track(doc, head).PinAttachment);
        var detached = AnimationEvaluator.Evaluate(doc.Snapshot, 12);
        Assert.Equal(66, detached.Manifest.Layers.Single(layer => layer.Id == head).Transform.Center.X);
    }

    [Fact]
    public void DuplicatingTheRigRemapsAttachmentsAndRemovingItsTargetDetaches()
    {
        var (doc, head, attachment) = Fixture();
        Assert.True(doc.SetPuppetPinAttachment(head, attachment));
        var copies = doc.DuplicateLayers([head, attachment.TargetLayerId], out var mapping);
        Assert.Equal(2, copies.Count);
        var otherHead = mapping[head];
        var otherBody = mapping[attachment.TargetLayerId];
        Assert.Equal(attachment with { TargetLayerId = otherBody }, Track(doc, otherHead).PinAttachment);
        Assert.True(doc.DeleteLayers([attachment.TargetLayerId]));
        Assert.Null(Track(doc, head).PinAttachment);
        Assert.NotNull(Track(doc, otherHead).PinAttachment);
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        Assert.True(doc.Undo());
        Assert.Equal(attachment, Track(doc, head).PinAttachment);

        Assert.True(doc.SetPuppetPinAnimation(otherBody, PuppetPinTests.Mesh()));
        Assert.Null(Track(doc, otherHead).PinAttachment);
        Assert.Equal(attachment, Track(doc, head).PinAttachment);
        Assert.True(doc.Undo());
        Assert.Equal(attachment with { TargetLayerId = otherBody }, Track(doc, otherHead).PinAttachment);
    }

    private static (EditorDocument Document, Guid Head, PuppetPinAttachment Attachment) Fixture()
    {
        var doc = EditorDocument.Create(80, 60);
        var body = new Surface(8, 8);
        Array.Fill(body.Pixels, (byte)130);
        var head = new Surface(12, 8);
        Array.Fill(head.Pixels, (byte)240);
        var bodyLayer = doc.ImportImage(body, "Body");
        var headLayer = doc.ImportImage(head, "Head");
        var mesh = PuppetPinTests.Mesh();
        Assert.True(doc.SetPuppetPinAnimation(bodyLayer.Id, mesh));
        return (doc, headLayer.Id, new() { TargetLayerId = bodyLayer.Id, TargetPinId = mesh.PinAnimation!.Pins[1].Id, Anchor = new(.2, .8) });
    }

    private static LayerAnimationTrack Track(EditorDocument doc, Guid id) =>
        doc.Snapshot.Manifest.Timeline!.Tracks.Single(track => track.LayerId == id);
}
