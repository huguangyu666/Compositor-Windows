using System.Text.Json.Nodes;
using Xunit;

namespace Compositor.Core.Tests;

public sealed class WebSceneTests
{
    private static WebSceneSource Source => new() { Html = "<svg></svg>", Width = 80, Height = 60 };

    [Fact]
    public void CreateUpdateRasterizeAndUndoPreserveEditableSource()
    {
        var doc = EditorDocument.Create(80, 60); var poster = new Surface(80, 60);
        var layer = doc.AddWebScene(Source, poster, "Scene"); Assert.NotNull(layer);
        Assert.Equal(16, doc.Snapshot.Manifest.Version);
        Assert.True(doc.Undo()); Assert.Single(doc.Snapshot.Manifest.Layers); Assert.Equal(11, doc.Snapshot.Manifest.Version);
        Assert.True(doc.Redo());
        var changed = Source with { Html = "<div>Updated</div>" };
        Assert.True(doc.UpdateWebScene(layer.Id, changed, poster));
        Assert.True(doc.Undo()); Assert.Equal(Source, doc.Snapshot.Manifest.Layers.Single(l => l.Id == layer.Id).WebScene);
        Assert.True(doc.Redo()); Assert.Equal(changed, doc.Snapshot.Manifest.Layers.Single(l => l.Id == layer.Id).WebScene);
        Assert.False(doc.FillPixels(layer.Id, 1, 2, 3));
        Assert.True(doc.RasterizeWebScene(layer.Id)); Assert.Null(doc.Snapshot.Manifest.Layers.Single(l => l.Id == layer.Id).WebScene);
        Assert.True(doc.Undo()); Assert.Equal(changed, doc.Snapshot.Manifest.Layers.Single(l => l.Id == layer.Id).WebScene);
    }

    [Fact]
    public async Task SaveReopenDuplicateAndTransformKeepSource()
    {
        string path = Path.Combine(Path.GetTempPath(), "web-scene-" + Guid.NewGuid().ToString("N") + ".comp");
        try
        {
            var doc = EditorDocument.Create(80, 60);
            var layer = doc.AddWebScene(Source, new Surface(80, 60), "Scene")!;
            var copy = Assert.Single(doc.DuplicateLayers([layer.Id])); Assert.Equal(Source, copy.WebScene);
            Assert.True(doc.SetAnimationSettings(60, 30, true));
            Assert.True(doc.SetAnimationKeys(layer.Id, 20, new Dictionary<AnimationProperty, double> { [AnimationProperty.PositionX] = 70 }));
            Assert.Equal(Source, AnimationEvaluator.Evaluate(doc.CaptureSave().Snapshot, 20).Manifest.Layers.Single(l => l.Id == layer.Id).WebScene);
            await ProjectStore.SaveAsync(doc.CaptureSave().Snapshot, path);
            var loaded = await ProjectStore.LoadAsync(path);
            Assert.Equal(Source, loaded.Manifest.Layers.Single(l => l.Id == layer.Id).WebScene);
            Assert.True(loaded.Images.ContainsKey(layer.Id));
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }

    [Fact]
    public void InvalidSourceOrPosterDoesNotCreateHistory()
    {
        var doc = EditorDocument.Create(80, 60);
        Assert.Null(doc.AddWebScene(Source with { Width = 0 }, new Surface(80, 60), "Scene"));
        Assert.Null(doc.AddWebScene(Source, new Surface(1, 1), "Scene"));
        Assert.False(doc.CanUndo); Assert.Equal(11, doc.Snapshot.Manifest.Version);
    }

    [Fact]
    public void TransformKeepsSourceButDestructiveDistortAndTrimRequireRasterization()
    {
        var doc = EditorDocument.Create(80, 60); var layer = doc.AddWebScene(Source, new Surface(80, 60), "Scene")!;
        var draft = doc.BeginTransformDraft([layer.Id])!; var placement = draft.Value; placement.Origin = new(12, 9);
        var preview = draft.Preview(placement)!;
        Assert.Equal(Source, preview.Snapshot.Manifest.Layers.Single(l => l.Id == layer.Id).WebScene);
        Assert.True(doc.CommitTransform(preview));
        Assert.Equal(Source, doc.Snapshot.Manifest.Layers.Single(l => l.Id == layer.Id).WebScene);
        draft = doc.BeginTransformDraft([layer.Id])!;
        Assert.Null(draft.PrepareDistortCommit(draft.Value, [new(12, 9), new(92, 15), new(88, 69), new(12, 69)]));
        Assert.False(doc.TrimLayerTransparency(layer.Id));
    }

    [Fact]
    public void CuttingPixelsRequiresRasterization()
    {
        var doc = EditorDocument.Create(80, 60); var poster = new Surface(80, 60); Array.Fill(poster.Pixels, (byte)255);
        var layer = doc.AddWebScene(Source, poster, "Scene")!;
        doc.SetSelection(Selection.Rectangle(80, 60, 0, 0, 10, 10));
        var before = doc.CurrentHistoryId;
        Assert.Null(doc.CutSelection(layer.Id)); Assert.Equal(before, doc.CurrentHistoryId);
        Assert.Same(poster, doc.Snapshot.Images[layer.Id]);
    }

    [Fact]
    public void CopyingWebSceneIntoAnotherProjectUpgradesOnlyThatEdit()
    {
        var source = EditorDocument.Create(80, 60); var layer = source.AddWebScene(Source, new Surface(80, 60), "Scene")!;
        var target = EditorDocument.Create(80, 60); var mapping = target.ImportLayersFrom(source, [layer.Id]);
        Assert.NotNull(mapping); Assert.Equal(16, target.Snapshot.Manifest.Version);
        Assert.Equal(Source, target.Snapshot.Manifest.Layers.Single(l => l.Id == mapping[layer.Id]).WebScene);
        Assert.True(target.Undo()); Assert.Equal(11, target.Snapshot.Manifest.Version); Assert.Single(target.Snapshot.Manifest.Layers);
    }

    [Theory]
    [InlineData(15, 80, 60, false)]
    [InlineData(16, 80, 60, true)]
    [InlineData(16, 0, 60, false)]
    [InlineData(16, 4096, 4096, false)]
    public void ValidatorGatesSourceVersionAndDimensions(int version, int width, int height, bool valid)
    {
        var manifest = EditorDocument.Create(80, 60).Snapshot.Manifest;
        manifest.Version = version; manifest.Layers[0].WebScene = Source with { Width = width, Height = height };
        if (valid) ProjectValidator.Validate(manifest);
        else Assert.Throws<ProjectFormatException>(() => ProjectValidator.Validate(manifest));
    }

    [Fact]
    public void ValidatorRejectsOversizedAndMixedSources()
    {
        var manifest = EditorDocument.Create(80, 60).Snapshot.Manifest; manifest.Version = 16;
        var layer = manifest.Layers[0]; layer.WebScene = Source with { Html = new string('x', WebSceneSource.MaxSourceBytes + 1) };
        Assert.Throws<ProjectFormatException>(() => ProjectValidator.Validate(manifest));
        layer.WebScene = Source; layer.Text = new() { Content = "Text" };
        Assert.Throws<ProjectFormatException>(() => ProjectValidator.Validate(manifest));
        layer.Text = null;
        manifest.Timeline = new() { Tracks = [new() { LayerId = layer.Id, InFrame = 0, OutFrame = 120, Mesh = new() }] };
        Assert.Throws<ProjectFormatException>(() => ProjectValidator.Validate(manifest));
    }

    [Fact]
    public void ManifestRoundTripPreservesEditableWebSource()
    {
        var manifest = JsonNode.Parse(ManifestJson.Serialize(EditorDocument.Create(80, 60).Snapshot.Manifest))!;
        manifest["layers"]![0]!["webScene"] = new JsonObject { ["html"] = "<svg></svg>", ["width"] = 80, ["height"] = 60 };
        var loaded = ManifestJson.Deserialize(manifest.ToJsonString());
        var saved = JsonNode.Parse(ManifestJson.Serialize(loaded));
        Assert.Equal("<svg></svg>", saved!["layers"]![0]?["webScene"]?["html"]?.GetValue<string>());
    }
}
