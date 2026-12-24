using Xunit;

namespace Compositor.Core.Tests;

public sealed class CompositionLibraryTests
{
    private static EditorDocument Source()
    {
        var source = EditorDocument.Create(96, 64);
        source.FillPixels(source.Snapshot.Manifest.Layers[0].Id, 20, 40, 60);
        source.AddTextLayer(new LayerTextStyle { Content = "EDITABLE", FontName = "Segoe UI", FontSize = 12 }, new(5, 8));
        return source;
    }

    [Fact]
    public void NativeLayersInsertAsOneUndoableClipWithoutChangingSource()
    {
        var source = Source(); string original = ManifestJson.Serialize(source.Snapshot.Manifest);
        var target = EditorDocument.Create(96, 64);
        var clip = target.InsertComposition(source, "Title card", 24, 48);
        Assert.NotNull(clip); Assert.True(clip.IsGroupOrFalse);
        Assert.Equal("Title card", clip.Name);
        Assert.Equal(2, target.Snapshot.Manifest.Layers.Count(layer => layer.ParentId == clip.Id));
        Assert.Contains(target.Snapshot.Manifest.Layers, layer => layer.Text?.Content == "EDITABLE");
        var track = Assert.Single(target.Snapshot.Manifest.Timeline!.Tracks);
        Assert.Equal(24, track.InFrame); Assert.Equal(72, track.OutFrame);
        Assert.Equal(original, ManifestJson.Serialize(source.Snapshot.Manifest));
        Assert.True(target.Undo()); Assert.Single(target.Snapshot.Manifest.Layers); Assert.Null(target.Snapshot.Manifest.Timeline);
        Assert.False(target.CanUndo); Assert.True(target.Redo());
        Assert.Equal(4, target.Snapshot.Manifest.Layers.Count);
    }

    [Fact]
    public void InstancesHaveSeparateLayerIdentityAndEditableContent()
    {
        var source = Source(); var target = EditorDocument.Create(96, 64);
        var first = target.InsertComposition(source, "Card", 0, 48);
        var second = target.InsertComposition(source, "Card", 48, 48);
        Assert.NotNull(first); Assert.NotNull(second); Assert.NotEqual(first.Id, second.Id);
        Assert.Equal(48, target.Snapshot.Manifest.Timeline!.Tracks.Single(track => track.LayerId == first.Id).OutFrame);
        var firstImage = target.Snapshot.Manifest.Layers.First(layer => layer.ParentId == first.Id && layer.Text is null);
        var secondImage = target.Snapshot.Manifest.Layers.First(layer => layer.ParentId == second.Id && layer.Text is null);
        target.FillPixels(firstImage.Id, 200, 10, 20);
        Assert.Equal((byte)20, target.Snapshot.Images[secondImage.Id].Pixels[0]);
        Assert.Equal((byte)20, source.Snapshot.Images[source.Snapshot.Manifest.Layers[0].Id].Pixels[0]);
    }

    [Fact]
    public void ClipRangeHidesTheWholeCompositionAndKeepsNativePixels()
    {
        var source = Source(); var target = EditorDocument.Create(96, 64);
        target.FillPixels(target.Snapshot.Manifest.Layers[0].Id, 255, 255, 255);
        Assert.NotNull(target.InsertComposition(source, "Card", 24, 48));
        var expected = new CanvasCompositor(source.CaptureSave().Snapshot).Render();
        var active = new CanvasCompositor(AnimationEvaluator.Evaluate(target.CaptureSave().Snapshot, 24)).Render();
        Assert.Equal(expected.Pixels, active.Pixels);
        var inactive = new CanvasCompositor(AnimationEvaluator.Evaluate(target.CaptureSave().Snapshot, 0)).Render();
        Assert.Equal((byte)255, inactive.Pixels[0]);
    }

    [Fact]
    public void ImageWorkspaceInsertionDoesNotCreateTimeline()
    {
        var target = EditorDocument.Create(96, 64);
        Assert.NotNull(target.InsertComposition(Source(), "Card", 0, 1, asClip: false));
        Assert.Null(target.Snapshot.Manifest.Timeline); Assert.Equal(11, target.Snapshot.Manifest.Version);
    }

    [Fact]
    public async Task LibraryPersistsEditableSourceAndIgnoresIncompleteEntries()
    {
        string root = Path.Combine(Path.GetTempPath(), "compositor-library-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N")));
        try
        {
            var library = new CompositionLibrary(root); Assert.Empty(await library.ListAsync());
            var source = Source(); var mask = new MaskSurface(96, 64); Array.Fill(mask.Pixels, (byte)224);
            source.AddRasterMask(source.Snapshot.Manifest.Layers[0].Id, mask);
            var snapshot = source.CaptureSave().Snapshot;
            var item = await library.PublishAsync(snapshot, CompositionPreview.Render(snapshot, 96), "Reusable card");
            Assert.Single(await library.ListAsync());
            var loaded = await library.LoadAsync(item);
            Assert.NotEqual(source.Snapshot.Manifest.DocumentId, loaded.Manifest.DocumentId);
            Assert.DoesNotContain(loaded.Manifest.Layers, layer => source.Snapshot.Manifest.Layers.Any(original => original.Id == layer.Id));
            var cached = await library.LoadAsync(item);
            Assert.Equal(1, library.SourceLoads);
            Assert.Same(loaded.Images[loaded.Manifest.Layers[0].Id], cached.Images[loaded.Manifest.Layers[0].Id]);
            Assert.NotSame(loaded.Manifest, cached.Manifest);
            Assert.Equal(2, loaded.Manifest.Layers.Count); Assert.Single(loaded.Masks);
            Assert.Contains(loaded.Manifest.Layers, layer => layer.Text?.Content == "EDITABLE");
            var editedOriginal = new EditorDocument(loaded);
            editedOriginal.AddTextLayer(new() { Content = "NEW LAYER", FontName = "Segoe UI", FontSize = 10 }, new(4, 40));
            await ProjectStore.SaveAsync(editedOriginal.CaptureSave().Snapshot, library.ProjectPath(item));
            item = await library.RefreshPreviewAsync(item, editedOriginal.CaptureSave().Snapshot, CompositionPreview.Render(editedOriginal.CaptureSave().Snapshot, 96));
            Assert.Equal(3, Assert.Single(await library.ListAsync()).LayerCount);
            loaded = await library.LoadAsync(item);
            var target = EditorDocument.Create(96, 64);
            Assert.NotNull(target.InsertComposition(new(loaded), item.Name, 0, 48));
            string saved = Path.Combine(root, "sequence.comp");
            await ProjectStore.SaveAsync(target.CaptureSave().Snapshot, saved);
            var reopened = await ProjectStore.LoadAsync(saved);
            Assert.Contains(reopened.Manifest.Layers, layer => layer.Text?.Content == "EDITABLE"); Assert.Single(reopened.Masks);
            await Assert.ThrowsAsync<ArgumentException>(async () => await library.LoadAsync(item with { ProjectFile = "../outside.comp" }));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void CompositionPreviewIsBoundedAndScopeDoesNotChangeTheProject()
    {
        var target = EditorDocument.Create(96, 64);
        var group = target.InsertComposition(Source(), "Card", 0, 48)!;
        var snapshot = target.CaptureSave().Snapshot; string before = ManifestJson.Serialize(snapshot.Manifest);
        var scope = CompositionPreview.Scope(snapshot, group.Id);
        Assert.Equal(3, scope.Manifest.Layers.Count); Assert.Null(scope.Manifest.Timeline);
        var poster = CompositionPreview.Render(scope, 48);
        Assert.Equal(48, poster.Width); Assert.Equal(32, poster.Height);
        Assert.Equal(before, ManifestJson.Serialize(snapshot.Manifest));
    }

    [Fact]
    public void UnsupportedAnimatedSourcesAndInvalidRangesRefuseAtomically()
    {
        var source = Source(); var target = EditorDocument.Create(96, 64);
        source.SetAnimationSettings(120, 24, true);
        string before = ManifestJson.Serialize(target.Snapshot.Manifest);
        Assert.Null(target.InsertComposition(source, "Card", 0, 48));
        source.ClearAnimation();
        Assert.Null(target.InsertComposition(source, "Card", -1, 48));
        Assert.Null(target.InsertComposition(source, "Card", 0, 0));
        Assert.Equal(before, ManifestJson.Serialize(target.Snapshot.Manifest)); Assert.False(target.CanUndo);
    }
}
