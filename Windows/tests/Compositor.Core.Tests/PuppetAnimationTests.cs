using System.Buffers.Binary;
using Xunit;

namespace Compositor.Core.Tests;

public sealed class PuppetAnimationTests
{
    [Fact]
    public async Task PuppetTextureKeepsPremultipliedEdgePixelsAcrossPngStorage()
    {
        var source = new Surface(256, 256);
        for (int alpha = 0; alpha < 256; alpha++) for (int color = 0; color < 256; color++)
        {
            int p = (alpha * 256 + color) * 4;
            source.Pixels[p] = (byte)Math.Min(alpha, color); source.Pixels[p + 1] = (byte)(alpha / 2); source.Pixels[p + 2] = (byte)alpha; source.Pixels[p + 3] = (byte)alpha;
        }
        var decoded = await WicImaging.DecodeSurfaceAsync(await WicImaging.EncodePngAsync(source));
        int first = Enumerable.Range(0, source.Pixels.Length).FirstOrDefault(i => source.Pixels[i] != decoded.Pixels[i], -1);
        Assert.True(first < 0, $"PNG changed premultiplied byte {first}: {source.Pixels[Math.Max(0, first)]} -> {decoded.Pixels[Math.Max(0, first)]}.");
    }

    private static PuppetRig Rig(string motion = "jump")
    {
        float[] points = [16, 5, 17, 4, 15, 4, 18, 5, 14, 5, 21, 10, 11, 10, 23, 15, 9, 15,
            25, 20, 7, 20, 19, 20, 13, 20, 20, 25, 12, 25, 21, 30, 11, 30];
        return new() { Motion = motion, Arms = "both", Joints = Enumerable.Range(0, 17).SelectMany(i => new[] { points[i * 2], points[i * 2 + 1], 1f }).ToArray() };
    }

    private static MeshAnimationClip Clip(float shift = 1)
    {
        float[] rest = [0, 0, 31, 0, 31, 31, 0, 31];
        var poses = new byte[rest.Length * 2 * sizeof(float)];
        for (int i = 0; i < rest.Length; i++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(poses.AsSpan(i * 4), rest[i]);
            BinaryPrimitives.WriteSingleLittleEndian(poses.AsSpan((rest.Length + i) * 4), rest[i] + (i % 2 == 0 ? shift : 0));
        }
        return new() { Width = 32, Height = 32, CycleSeconds = 2, Vertices = rest, Triangles = [0, 1, 2, 0, 2, 3],
            PinnedVertices = [], PoseCount = 2, Poses = poses, Puppet = Rig() };
    }

    private static Surface Texture()
    {
        var pixels = new Surface(32, 32);
        for (int y = 4; y < 28; y++) for (int x = 4; x < 28; x++)
        { int p = (y * 32 + x) * 4; pixels.Pixels[p] = (byte)(x * 7); pixels.Pixels[p + 1] = (byte)(y * 7); pixels.Pixels[p + 3] = 255; }
        return pixels;
    }

    [Fact]
    public void WholeBodyMotionNeedsNoArtificialFixedPointAndKeepsClothValidation()
    {
        var clip = Clip(); Assert.True(clip.IsValid);
        clip.Puppet = null; Assert.False(clip.IsValid);
        clip = Clip(); clip.Puppet!.Joints[0] = float.NaN; Assert.False(clip.IsValid);
        clip = Clip(); clip.Puppet!.Joints[2] = 2; Assert.False(clip.IsValid);
        clip = Clip(); clip.Puppet!.Motion = "unknown"; Assert.False(clip.IsValid);
    }

    [Fact]
    public void PuppetImportAndReplacementAreIndependentUndoSteps()
    {
        var editor = EditorDocument.Create(32, 32); var pixels = Texture(); var mesh = Clip();
        var old = editor.CurrentHistoryId; var original = editor.Snapshot.Images.Values.Single();
        var id = editor.ImportPuppetAnimation(new Surface(32, 32), pixels, mesh, "Puppet");
        Assert.Equal(18, editor.Snapshot.Manifest.Version); Assert.Equal(5, editor.LayerCount);
        var stored = editor.Snapshot.Manifest.Timeline!.Tracks.Single(t => t.LayerId == id).Mesh!;
        mesh.Puppet!.Joints[0] = 99; Assert.Equal(16, stored.Puppet!.Joints[0]);
        Assert.True(editor.UpdatePuppetAnimation(id, Clip(2)));
        Assert.NotSame(stored, editor.Snapshot.Manifest.Timeline!.Tracks.Single(t => t.LayerId == id).Mesh);
        Assert.True(editor.Undo()); Assert.Equal(16, editor.Snapshot.Manifest.Timeline!.Tracks.Single(t => t.LayerId == id).Mesh!.Puppet!.Joints[0]);
        Assert.True(editor.Undo()); Assert.Equal(old, editor.CurrentHistoryId); Assert.Single(editor.Snapshot.Manifest.Layers);
        Assert.Same(original, editor.Snapshot.Images.Values.Single()); Assert.True(editor.Redo());
    }

    [Fact]
    public async Task SavedPuppetRetainsItsRigAndNativeFramesWithoutPython()
    {
        var editor = EditorDocument.Create(32, 32);
        var id = editor.ImportPuppetAnimation(new Surface(32, 32), Texture(), Clip(), "Puppet");
        string path = Path.Combine(Path.GetTempPath(), "compositor-puppet-" + Guid.NewGuid().ToString("N") + ".comp");
        try
        {
            await ProjectStore.SaveAsync(editor.CaptureSave().Snapshot, path); var reopened = await ProjectStore.LoadAsync(path);
            Assert.Equal("jump", reopened.Manifest.Timeline!.Tracks.Single().Mesh!.Puppet!.Motion);
            foreach (int frame in new[] { 0, 8, 24, 47 })
                Assert.Equal(AnimationEvaluator.Evaluate(editor.Snapshot, frame).Images[id].Pixels, AnimationEvaluator.Evaluate(reopened, frame).Images[id].Pixels);
            reopened.Manifest.Version = 17;
            Assert.Throws<ProjectFormatException>(() => ProjectValidator.Validate(reopened.Manifest));
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }

    [Fact]
    public void ScopedPuppetDoesNotHideOtherClipsOrDowngradeNewerContent()
    {
        var editor = EditorDocument.Create(32, 32);
        var other = editor.Snapshot.Manifest.Layers[0];
        Assert.True(editor.AddFolder()); var group = editor.Snapshot.Manifest.Layers.Single(layer => layer.IsGroupOrFalse);
        var id = editor.ImportPuppetAnimation(new Surface(32, 32), Texture(), Clip(), "Puppet", group!.Id);
        Assert.True(editor.Snapshot.Manifest.Layers.Single(l => l.Id == other.Id).IsVisible);
        var layer = editor.Snapshot.Manifest.Layers.Single(l => l.Id == id);
        Assert.Equal(group.Id, editor.Snapshot.Manifest.Layers.Single(l => l.Id == layer.ParentId).ParentId);
        editor.ImportClothAnimation(new Surface(32, 32), Texture(), new MeshAnimationClip
        {
            Width = 32, Height = 32, CycleSeconds = 2, Vertices = [0, 0, 31, 0, 31, 31, 0, 31],
            Triangles = [0, 1, 2, 0, 2, 3], PinnedVertices = [0, 1, 2, 3], PoseCount = 2,
            Poses = Clip(0).Poses,
        }, "Cloth");
        Assert.Equal(18, editor.Snapshot.Manifest.Version);
    }
}
