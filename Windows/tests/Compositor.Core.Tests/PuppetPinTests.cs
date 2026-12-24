using System.Buffers.Binary;
using Xunit;

namespace Compositor.Core.Tests;

public sealed class PuppetPinTests
{
    internal static MeshAnimationClip Mesh()
    {
        float[] vertices = [0, 0, 7, 0, 7, 7, 0, 7];
        var weights = new byte[4 * 4 * 4];
        for (int i = 0; i < 4; i++) BinaryPrimitives.WriteSingleLittleEndian(weights.AsSpan((i * 4 + i) * 4), 1);
        var pins = Enumerable.Range(0, 4).Select(i => new PuppetPin { Id = Guid.NewGuid(), Name = $"Pin {i}",
            X = vertices[i * 2], Y = vertices[i * 2 + 1], Vertex = i, Keys = [new() { Frame = 0, X = vertices[i * 2], Y = vertices[i * 2 + 1] },
                new() { Frame = 24, X = vertices[i * 2] + 1, Y = vertices[i * 2 + 1] }] }).ToList();
        var poses = new byte[vertices.Length * 2 * 4];
        for (int p = 0; p < 2; p++) for (int i = 0; i < vertices.Length; i++) BinaryPrimitives.WriteSingleLittleEndian(poses.AsSpan((p * vertices.Length + i) * 4), vertices[i]);
        return new() { Width = 8, Height = 8, Vertices = vertices, Triangles = [0, 1, 2, 0, 2, 3], PoseCount = 2, Poses = poses,
            CycleSeconds = 25d / 24, PinAnimation = new() { DurationFrames = 25, FramesPerSecond = 24, Pins = pins, Weights = weights } };
    }

    [Fact]
    public void FreePinsSampleKeysAndHoldTheFinalPoseWithoutLooping()
    {
        var mesh = Mesh(); Assert.True(mesh.IsValid);
        Assert.Equal(.5, PuppetPinDeformer.Evaluate(mesh, .5)[0], 6);
        Assert.Equal(1, PuppetPinDeformer.Evaluate(mesh, 100)[0], 6);
        mesh.PinAnimation!.Loop = true;
        Assert.Equal(0, PuppetPinDeformer.Evaluate(mesh, mesh.CycleSeconds)[0], 6);
        mesh.PinAnimation.Pins[0].Keys[0] = mesh.PinAnimation.Pins[0].Keys[0] with { Interpolation = "hold" };
        Assert.Equal(0, PuppetPinDeformer.Evaluate(mesh, .5)[0], 6);
    }

    [Fact]
    public void RejectsInvalidBindingKeysAndFoldedMotion()
    {
        var mesh = Mesh(); mesh.PinAnimation!.Weights[3] = 127; Assert.False(mesh.IsValid);
        mesh = Mesh(); mesh.PinAnimation!.Pins[0].Keys.Add(new() { Frame = 24, X = 1, Y = 1 }); Assert.False(mesh.IsValid);
        mesh = Mesh(); mesh.PinAnimation!.Pins[0].Kind = "fixed"; Assert.False(mesh.IsValid);
        mesh = Mesh(); mesh.PinAnimation!.Pins[1].Keys[1] = new() { Frame = 24, X = -7, Y = 0 }; Assert.False(mesh.IsValid);
    }

    [Fact]
    public async Task PinEditsAreIndependentUndoStepsAndRoundTripAsVersion19()
    {
        var scene = EditorDocument.Create(8, 8); var layer = scene.Snapshot.Manifest.Layers[0];
        var mesh = Mesh(); Guid before = scene.CurrentHistoryId;
        Assert.True(scene.SetPuppetPinAnimation(layer.Id, mesh));
        Assert.Equal(19, scene.Snapshot.Manifest.Version);
        mesh.PinAnimation!.Pins[0].Name = "Changed outside";
        var stored = scene.Snapshot.Manifest.Timeline!.Tracks.Single().Mesh!;
        Assert.Equal("Pin 0", stored.PinAnimation!.Pins[0].Name);
        Assert.True(scene.Undo()); Assert.Equal(before, scene.CurrentHistoryId); Assert.True(scene.Redo());
        var manifest = ManifestJson.Deserialize(ManifestJson.Serialize(scene.Snapshot.Manifest)); ProjectValidator.Validate(manifest);
        manifest.Version = 18; Assert.Throws<ProjectFormatException>(() => ProjectValidator.Validate(manifest));
        string folder = Path.Combine(Path.GetTempPath(), "CompositorPinTest-" + Guid.NewGuid().ToString("N") + ".comp");
        try
        {
            await ProjectStore.SaveAsync(scene.CaptureSave().Snapshot, folder); var loaded = await ProjectStore.LoadAsync(folder);
            Assert.Equal(PuppetPinDeformer.Evaluate(stored, .5), PuppetPinDeformer.Evaluate(loaded.Manifest.Timeline!.Tracks.Single().Mesh!, .5));
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    [Fact]
    public void NativeRendererUsesPinKeysAndPreservesRestPixels()
    {
        var image = new Surface(8, 8); image.Pixels[(3 * 8 + 3) * 4] = image.Pixels[(3 * 8 + 3) * 4 + 3] = 255;
        var mesh = Mesh(); Assert.Same(image, MeshAnimationRenderer.Render(image, mesh, 0));
        var moved = MeshAnimationRenderer.Render(image, mesh, 1 / mesh.CycleSeconds);
        Assert.Equal(255, moved.Pixels[(3 * 8 + 4) * 4 + 3]);
    }

    [Fact]
    public void AdvancedPinRotatesAndScalesWithoutANeuralOrPythonRuntime()
    {
        var mesh = Mesh(); var animation = mesh.PinAnimation!;
        var pin = animation.Pins[0]; pin.Kind = "advanced";
        pin.Keys = [new() { Frame=0,X=0,Y=0 },new() { Frame=24,X=0,Y=0,Rotation=20,Scale=1.1 }];
        animation.Pins = [pin]; animation.Weights = new byte[4*4];
        for(int i=0;i<4;i++)BinaryPrimitives.WriteSingleLittleEndian(animation.Weights.AsSpan(i*4),1);
        Assert.True(mesh.IsValid);
        var vertices=PuppetPinDeformer.Evaluate(mesh,1);
        Assert.Equal(7*1.1*Math.Cos(20*Math.PI/180),vertices[2],6);
        Assert.Equal(7*1.1*Math.Sin(20*Math.PI/180),vertices[3],6);
        pin.Keys = [new() { Frame=0,X=0,Y=0 },new() { Frame=1,X=0,Y=0,Rotation=180 }];
        Assert.False(mesh.IsValid);
    }

    [Fact]
    public void FoldDiagnosticsLocateTheFirstUnsafeIntervalAndSourceTriangle()
    {
        var mesh = Mesh();
        Assert.True(mesh.Validate(out var safe));
        Assert.Null(safe);
        var pin = mesh.PinAnimation!.Pins[1];
        pin.Keys = [new() { Frame = 0, X = 7, Y = 0, Interpolation = "hold" }, new() { Frame = 24, X = -7, Y = 0 }];
        Assert.False(mesh.Validate(out var rejected));
        Assert.NotNull(rejected);
        Assert.Equal(23, rejected.Value.StartFrame);
        Assert.Equal(24, rejected.Value.EndFrame);
        Assert.Equal(0, rejected.Value.TriangleIndex);
        Assert.Equal(new PointD(14d / 3, 7d / 3), rejected.Value.SourceCenter);
        Assert.True(rejected.Value.AreaRatio < .2);
    }
}
