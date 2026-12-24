using Xunit;

namespace Compositor.Core.Tests;

public sealed class PythonLayerTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("vetra-python-").FullName;
    public void Dispose() => Directory.Delete(folder, recursive: true);

    private PythonLayer Bundle(string source, byte green)
    {
        File.WriteAllText(Path.Combine(folder, "source.py"), source);
        File.WriteAllText(Path.Combine(folder, "layer.json"),
            """{"version":1,"width":1,"height":1,"frames":2,"fps":12}""");
        File.WriteAllBytes(Path.Combine(folder, "000000.rgba"), [255, 0, 0, 128]);
        File.WriteAllBytes(Path.Combine(folder, "000001.rgba"), [0, green, 0, 255]);
        return PythonLayer.ReadBundle(folder);
    }

    [Fact]
    public async Task RetimeDuplicateAndReplaceWithoutRunningSource()
    {
        var doc = EditorDocument.Create(8, 8);
        Assert.True(doc.SetAnimationSettings(48, 24, true));
        var original = Bundle("raise Exception('must not run')", 88);
        var id = doc.PutPythonLayer(original, null, "Study", 3)!.Id;
        Assert.False(doc.FillPixels(id, 1, 2, 3));
        var copy = Assert.Single(doc.DuplicateLayers([id]));
        Assert.Same(original, doc.PythonFor(copy.Id));
        var replacement = Bundle("# edited", 177);
        Assert.NotNull(doc.PutPythonLayer(replacement, id, "", 0));
        Assert.True(doc.Undo());
        Assert.Same(original, doc.PythonFor(id));
        Assert.True(doc.Redo());
        string path = Path.Combine(folder, "sample.comp");
        await ProjectStore.SaveAsync(doc.CaptureSave().Snapshot, path);
        var saved = await ProjectStore.LoadAsync(path);
        Assert.Equal(replacement.Source, saved.Images[id].Python!.Source);
        Assert.Equal(original.Source, saved.Images[copy.Id].Python!.Source);
        Assert.Equal(new byte[] { 128, 0, 0, 128 }, AnimationEvaluator.Evaluate(saved, 4).Images[id].Pixels);
        Assert.Equal(177, AnimationEvaluator.Evaluate(saved, 5).Images[id].Pixels[1]);
        Assert.Equal(88, AnimationEvaluator.Evaluate(saved, 6).Images[copy.Id].Pixels[1]);
        Assert.False(AnimationEvaluator.Evaluate(saved, 7).Manifest.Layers.Single(l => l.Id == id).IsVisible);
    }

    [Fact]
    public void RejectsTruncatedAndOversizedBundles()
    {
        Bundle("# sample", 10);
        File.WriteAllBytes(Path.Combine(folder, "000001.rgba"), [1]);
        Assert.Throws<InvalidDataException>(() => PythonLayer.ReadBundle(folder));
        File.WriteAllText(Path.Combine(folder, "layer.json"),
            """{"version":1,"width":4096,"height":4096,"frames":600,"fps":12}""");
        Assert.Throws<InvalidDataException>(() => PythonLayer.ReadBundle(folder));
    }
}
