using Compositor.Core;
using System.Text.Json;

namespace Compositor.App;

internal static class PuppetPinBackend
{
    internal static async Task<PuppetPinAnimation> DetectSkeletonAsync(Surface source,PuppetPinAnimation timing,CancellationToken cancellation)
    {
        var people=await PuppetAnimationBackend.DetectAsync(source,cancellation);
        var person=people.OrderByDescending(rig=>Enumerable.Range(5,12).Count(index=>Visible(rig,index))).FirstOrDefault();
        if(person is null)throw new InvalidOperationException(Loc.T("PB_None"));
        var candidate=new PuppetPinAnimation{DurationFrames=timing.DurationFrames,FramesPerSecond=timing.FramesPerSecond,Loop=timing.Loop};
        var joints=new Dictionary<int,PuppetPin>();
        foreach(int index in new[]{0,5,6,7,8,9,10,11,12,13,14,15,16})
        {
            if(!Visible(person,index))continue;
            var pin=new PuppetPin{Name=Loc.T("PP_Joint"+index),X=person.Joints[index*3],Y=person.Joints[index*3+1],
                Kind=index is 0 or 5 or 6 or 11 or 12?"fixed":"position"};candidate.Pins.Add(pin);joints[index]=pin;
        }
        foreach(var (r,j,t) in new[]{(5,7,9),(6,8,10),(11,13,15),(12,14,16)})
            if(joints.TryGetValue(r,out var root)&&joints.TryGetValue(j,out var middle)&&joints.TryGetValue(t,out var tip))
                candidate.BoneChains.Add(new(){Name=root.Name+" → "+tip.Name,RootId=root.Id,JointId=middle.Id,TipId=tip.Id,BendSide=PuppetSkeleton.BendSide(root,middle,tip)});
        if(candidate.BoneChains.Count==0||!PuppetSkeleton.IsValid(candidate))throw new InvalidOperationException(Loc.T("PB_None"));
        return candidate;

        bool Visible(PuppetRig rig,int i)
        {int x=(int)rig.Joints[i*3],y=(int)rig.Joints[i*3+1];return rig.Joints[i*3+2]>=.65&&x>=0&&y>=0&&x<source.Width&&y<source.Height&&source.Pixels[y*source.Stride+x*4+3]>1;}
    }

    public static Task<MeshAnimationClip> BindAsync(Surface source, PuppetPinAnimation recipe, CancellationToken cancellation,
        bool coarse = false)
    {
        var input = JsonSerializer.SerializeToNode(recipe, ManifestJson.Options)!.AsObject();
        if (coarse) input["targetVertices"] = 1200;
        return PuppetAnimationBackend.RunAsync(source, null, input, "bind", async folder =>
        {
            string path = Path.Combine(folder, "clip.json");
            if (new FileInfo(path).Length > Limits.ManifestMaxBytes) throw new InvalidDataException(Loc.T("CL_InvalidMesh"));
            var mesh = JsonSerializer.Deserialize<MeshAnimationClip>(await File.ReadAllTextAsync(path, cancellation), ManifestJson.Options);
            if (mesh?.PinAnimation is null || !await Task.Run(() => mesh.IsValid, cancellation)) throw new InvalidDataException(Loc.T("PK_InvalidMotion"));
            return mesh;
        }, cancellation);
    }

    internal static MeshAnimationClip WithAnimation(MeshAnimationClip mesh, PuppetPinAnimation animation) => new()
    { Width = mesh.Width, Height = mesh.Height, CycleSeconds = (double)animation.DurationFrames / animation.FramesPerSecond,
        Vertices = mesh.Vertices, Triangles = mesh.Triangles, PinnedVertices = mesh.PinnedVertices, Poses = mesh.Poses, PoseCount = mesh.PoseCount,
        PinAnimation = new() { Pins = animation.Pins.Select(pin => pin.Clone()).ToList(), Weights = animation.Weights,
            BoneChains=animation.BoneChains.Select(chain=>chain.Clone()).ToList(),
            DurationFrames = animation.DurationFrames, FramesPerSecond = animation.FramesPerSecond, Loop = animation.Loop } };
}
