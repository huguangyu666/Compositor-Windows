using System.Buffers.Binary;
using Xunit;

namespace Compositor.Core.Tests;

public sealed class MeshAnimationTests
{
    private static MeshAnimationClip Clip(float[]? second = null)
    {
        float[] rest = [0, 0, 7, 0, 7, 7, 0, 7];
        second ??= [0, 0, 8, 0, 8, 7, 0, 7];
        var packed = new byte[rest.Length * 2 * sizeof(float)];
        for (int i = 0; i < rest.Length; i++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(packed.AsSpan(i * 4), rest[i]);
            BinaryPrimitives.WriteSingleLittleEndian(packed.AsSpan((rest.Length + i) * 4), second[i]);
        }
        return new() { Width = 8, Height = 8, CycleSeconds = 2, Vertices = rest,
            Triangles = [0, 1, 2, 0, 2, 3], PinnedVertices = [0, 3], PoseCount = 2, Poses = packed };
    }

    private static Surface Pixels()
    {
        var image = new Surface(8, 8);
        for (int y = 0; y < 8; y++) for (int x = 0; x < 8; x++)
        {
            int p = (y * 8 + x) * 4;
            image.Pixels[p] = (byte)(x * 30); image.Pixels[p + 1] = (byte)(y * 30); image.Pixels[p + 3] = 255;
        }
        return image;
    }

    [Fact]
    public void RestIsExactAndWarpKeepsPinnedEdgeWithoutEditingSource()
    {
        var source = Pixels(); var original = source.Pixels.ToArray(); var clip = Clip();
        Assert.True(clip.IsValid);
        Assert.Same(source, MeshAnimationRenderer.Render(source, clip, 0));
        var moved = MeshAnimationRenderer.Render(source, clip, .5);
        Assert.Equal(original, source.Pixels);
        Assert.Equal(source.Pixels[4 * 8 * 4], moved.Pixels[4 * 8 * 4]);
        Assert.NotEqual(source.Pixels[(4 * 8 + 5) * 4], moved.Pixels[(4 * 8 + 5) * 4]);
        Assert.All(Enumerable.Range(1, 6), x => Assert.Equal(255, moved.Pixels[(4 * 8 + x) * 4 + 3]));
    }

    [Fact]
    public void ValidationRejectsCorruptIndicesPinnedMotionAndIntermediateCollapse()
    {
        var valid = Clip(); valid.Triangles[0] = 99; Assert.False(valid.IsValid);
        Assert.False(Clip([1, 0, 8, 0, 8, 7, 0, 7]).IsValid);
        var turns = Clip([0, 0, -7, 0, -7, -7, 0, -7]);
        turns.PinnedVertices = [0];
        Assert.False(turns.IsValid);
        var nan = Clip(); BinaryPrimitives.WriteSingleLittleEndian(nan.Poses, float.NaN); Assert.False(nan.IsValid);
    }

    [Fact]
    public void ImportIsOneUndoAndPreservesOriginalLayersAndSelection()
    {
        var document = EditorDocument.Create(8, 8); var original = document.Snapshot.Images.Values.Single();
        var selection = Selection.Rectangle(8, 8, 1, 1, 6, 6);
        document.SetSelection(selection); var before = document.CurrentHistoryId;
        Guid layer = document.ImportClothAnimation(Pixels(), Pixels(), Clip(), "Cloth");
        Assert.Equal(13, document.Snapshot.Manifest.Version);
        Assert.Equal(5, document.LayerCount);
        Assert.Same(original, document.Snapshot.Images.Values.First());
        Assert.Null(document.ActiveSelection);
        Assert.NotNull(document.Snapshot.Manifest.Timeline!.Tracks.Single(t => t.LayerId == layer).Mesh);
        Assert.True(document.Undo()); Assert.Equal(before, document.CurrentHistoryId);
        Assert.Equal(11, document.Snapshot.Manifest.Version); Assert.Single(document.Snapshot.Manifest.Layers);
        Assert.Same(selection, document.ActiveSelection);
        Assert.True(document.Redo()); Assert.Equal(13, document.Snapshot.Manifest.Version);
    }

    [Fact]
    public void TransparentBackgroundDoesNotRevealTheStationaryOriginalAgain()
    {
        var document = EditorDocument.Create(8, 8);
        var cloth = new Surface(8, 8); cloth.Pixels[(4 * 8 + 4) * 4 + 3] = 255;
        document.ImportClothAnimation(new Surface(8, 8), cloth, Clip(), "Cloth");
        var rest = new CanvasCompositor(AnimationEvaluator.Evaluate(document.Snapshot, 0)).Render();
        Assert.Equal(0, rest.Pixels[3]);
        Assert.Equal(255, rest.Pixels[(4 * 8 + 4) * 4 + 3]);
    }

    [Fact]
    public async Task MeshProjectReopensAndEvaluatesIdenticalFramesWithoutTheSolver()
    {
        var document = EditorDocument.Create(8, 8);
        var id = document.ImportClothAnimation(Pixels(), Pixels(), Clip(), "Cloth");
        string folder = Path.Combine(Path.GetTempPath(), "compositor-mesh-" + Guid.NewGuid().ToString("N") + ".comp");
        try
        {
            await ProjectStore.SaveAsync(document.CaptureSave().Snapshot, folder);
            var reopened = await ProjectStore.LoadAsync(folder);
            Assert.Equal(13, reopened.Manifest.Version);
            foreach (int frame in new[] { 0, 12, 24, 47 })
            {
                var first = AnimationEvaluator.Evaluate(document.Snapshot, frame);
                var second = AnimationEvaluator.Evaluate(reopened, frame);
                Assert.Equal(first.Images[id].Pixels, second.Images[id].Pixels);
            }
            var wrongVersion = ManifestJson.Deserialize(ManifestJson.Serialize(reopened.Manifest));
            wrongVersion.Version = 12;
            Assert.Throws<ProjectFormatException>(() => ProjectValidator.Validate(wrongVersion));
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }
}
