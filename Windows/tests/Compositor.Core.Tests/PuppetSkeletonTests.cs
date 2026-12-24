using Xunit;

namespace Compositor.Core.Tests;

public sealed class PuppetSkeletonTests
{
    [Theory]
    [InlineData(5, 3)] [InlineData(-5, 3)] [InlineData(-5, -3)] [InlineData(5, -3)]
    [InlineData(100, 0)] [InlineData(0, 0)]
    public void TwoBoneIkKeepsLengthsAndClampsUnreachableTargets(double x, double y)
    {
        foreach (int bend in new[] { -1, 1 })
        {
            var pose = PuppetSkeleton.Solve(new(2, 3), new(2 + x, 3 + y), 4, 3, bend);
            Assert.Equal(4, Distance(new(2, 3), pose.Joint), 8);
            Assert.Equal(3, Distance(pose.Joint, pose.Tip), 8);
            double reach = Distance(new(2, 3), pose.Tip);
            Assert.InRange(reach, 1 - 1e-9, 7 + 1e-9);
            if (x*x+y*y is >= 1 and <= 49) Assert.Equal(0, Distance(new(2+x,3+y),pose.Tip),8);
        }
    }

    internal static MeshAnimationClip BoneMesh()
    {
        var mesh=PuppetPinTests.Mesh();var pins=mesh.PinAnimation!.Pins;
        foreach(var pin in pins)pin.Keys.Clear();
        pins[0].Kind="fixed";
        mesh.PinAnimation.BoneChains.Add(new(){Name="Arm",RootId=pins[0].Id,JointId=pins[1].Id,TipId=pins[2].Id,BendSide=1});
        return mesh;
    }

    [Fact]
    public void SkeletonSolvesTheElbowAtEverySampleAndRetainsTheRestPose()
    {
        var mesh=BoneMesh();Assert.True(mesh.IsValid);
        var animation=mesh.PinAnimation!;var pins=animation.Pins;
        Assert.Equal(mesh.Vertices.Select(value=>(double)value),PuppetPinDeformer.Evaluate(mesh,0));
        pins[2].Keys=[new(){Frame=0,X=7,Y=7},new(){Frame=24,X=6,Y=7}];
        foreach(double frame in new[]{0d,6.5,12,18.5,24})
        {
            var poses=PuppetPinDeformer.SamplePose(animation,frame);
            Assert.Equal(7,Distance(new(poses[0].X,poses[0].Y),new(poses[1].X,poses[1].Y)),8);
            Assert.Equal(7,Distance(new(poses[1].X,poses[1].Y),new(poses[2].X,poses[2].Y)),8);
        }
        Assert.True(mesh.IsValid);
    }

    [Fact]
    public void RejectsMissingSharedDrivenAndKeyedIntermediateJoints()
    {
        var mesh=BoneMesh();mesh.PinAnimation!.BoneChains[0].TipId=Guid.NewGuid();Assert.False(mesh.IsValid);
        mesh=BoneMesh();mesh.PinAnimation!.BoneChains[0].BendSide=0;Assert.False(mesh.IsValid);
        mesh=BoneMesh();mesh.PinAnimation!.BoneChains.Add(mesh.PinAnimation.BoneChains[0].Clone());Assert.False(mesh.IsValid);
        mesh=BoneMesh();mesh.PinAnimation!.Pins[1].Keys.Add(new(){Frame=0,X=7,Y=0});Assert.False(mesh.IsValid);
        mesh=BoneMesh();mesh.PinAnimation!.BoneChains.Add(new(){Name="Cycle",RootId=mesh.PinAnimation.Pins[2].Id,
            JointId=mesh.PinAnimation.Pins[3].Id,TipId=mesh.PinAnimation.Pins[0].Id});Assert.False(mesh.IsValid);
    }

    [Fact]
    public async Task SkeletonIsVersion20AndRoundTripsWithOneUndo()
    {
        var scene=EditorDocument.Create(8,8);var layer=scene.Snapshot.Manifest.Layers[0];var before=scene.CurrentHistoryId;
        Assert.True(scene.SetPuppetPinAnimation(layer.Id,BoneMesh()));Assert.Equal(20,scene.Snapshot.Manifest.Version);
        var manifest=ManifestJson.Deserialize(ManifestJson.Serialize(scene.Snapshot.Manifest));manifest.Version=19;
        Assert.Throws<ProjectFormatException>(()=>ProjectValidator.Validate(manifest));
        Assert.True(scene.Undo());Assert.Equal(before,scene.CurrentHistoryId);Assert.True(scene.Redo());
        string folder=Path.Combine(Path.GetTempPath(),"CompositorSkeleton-"+Guid.NewGuid().ToString("N")+".comp");
        try
        {
            await ProjectStore.SaveAsync(scene.CaptureSave().Snapshot,folder);var loaded=await ProjectStore.LoadAsync(folder);
            Assert.Single(loaded.Manifest.Timeline!.Tracks.Single().Mesh!.PinAnimation!.BoneChains);
            Assert.Equal(PuppetPinDeformer.Evaluate(scene.Snapshot.Manifest.Timeline!.Tracks.Single().Mesh!,.5),
                PuppetPinDeformer.Evaluate(loaded.Manifest.Timeline.Tracks.Single().Mesh!,.5));
        }
        finally{if(Directory.Exists(folder))Directory.Delete(folder,true);}
        var free=EditorDocument.Create(8,8);Assert.True(free.SetPuppetPinAnimation(free.Snapshot.Manifest.Layers[0].Id,PuppetPinTests.Mesh()));
        Assert.Equal(19,free.Snapshot.Manifest.Version);
    }

    private static double Distance(PointD a,PointD b)=>Math.Sqrt((a.X-b.X)*(a.X-b.X)+(a.Y-b.Y)*(a.Y-b.Y));
}
