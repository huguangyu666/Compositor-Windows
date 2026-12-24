using Compositor.Core;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Compositor.App;

public sealed partial class MainWindow
{
    private async Task<JsonObject> EditorPuppetPinsAsync(JsonObject args, EditorDocument owner)
    {
        Guid? selected = args["layerId"] is { } id ? Guid.Parse(id.GetValue<string>()) : selectedLayerId;
        var layer = PuppetPinSource(owner, selected);
        if (layer is null) throw new ArgumentException(Loc.T("PK_SelectRaster"));
        if (!owner.Snapshot.Images.TryGetValue(layer.Id, out var source) || layer.Text is not null || layer.Shape is not null
            || layer.WebScene is not null || !owner.CanEditLayer(layer.Id,LayerLocks.Pixels)
            || owner.Snapshot.Manifest.Timeline?.Tracks.Any(track=>track.LayerId==layer.Id&&track.Media is not null)==true)
            throw new ArgumentException(Loc.T("PK_SelectRaster"));
        Guid history = owner.CurrentHistoryId; var retired = documentRetired.Task;
        void CheckCurrent() { RequireEditorTarget(args); if (retired.IsCompleted || owner.CurrentHistoryId != history) throw new InvalidOperationException("The pin source changed."); }
        puppetEditorOpen = true;
        try
        {
            string operation = args["operation"]!.GetValue<string>(); MeshAnimationClip mesh;
            if (operation is "bind" or "skeleton")
            {
                string density = args["meshDensity"]?.GetValue<string>() ?? "standard";
                if (density is not ("standard" or "coarse")) throw new ArgumentException("Use meshDensity standard or coarse.");
                var pins = operation=="skeleton"?[]:args["pins"]?.Deserialize<List<PuppetPin>>(ManifestJson.Options) ?? throw new ArgumentException("Supply source pins to bind.");
                var recipe = new PuppetPinAnimation { Pins = pins, DurationFrames = args["durationFrames"]?.GetValue<int>() ?? 120,
                    FramesPerSecond = args["framesPerSecond"]?.GetValue<int>() ?? 24, Loop = args["loop"]?.GetValue<bool>() ?? false };
                if(operation=="skeleton"){recipe=await PuppetPinBackend.DetectSkeletonAsync(source,recipe,CancellationToken.None);CheckCurrent();}
                if(args["chains"] is JsonArray chains)recipe.BoneChains=ReadBoneChains(chains,recipe);
                if (recipe.Pins.Count is < 1 or > 32 || recipe.DurationFrames is < 2 or > 600 || recipe.FramesPerSecond is < 1 or > 120)
                    throw new ArgumentException("Use 1–32 pins, 2–600 local frames and 1–120 fps.");
                if(!PuppetSkeleton.IsValid(recipe))throw new ArgumentException(Loc.T("PB_Invalid"));
                mesh = await PuppetPinBackend.BindAsync(source, recipe, CancellationToken.None, coarse: density == "coarse"); CheckCurrent();
            }
            else
            {
                mesh = owner.Snapshot.Manifest.Timeline?.Tracks.FirstOrDefault(track=>track.LayerId==layer.Id)?.Mesh?.Clone()
                    ?? throw new ArgumentException("Bind source pins first.");
                var animation = mesh.PinAnimation ?? throw new ArgumentException("This is a preset puppet; bind free pins first.");
                if(operation=="bones")animation.BoneChains=ReadBoneChains(args["chains"] as JsonArray??throw new ArgumentException("Supply chains; [] removes bone constraints."),animation);
                else if (operation == "pinSettings")
                {
                    animation.Loop = args["loop"]?.GetValue<bool>() ?? animation.Loop;
                    animation.DurationFrames = args["durationFrames"]?.GetValue<int>() ?? animation.DurationFrames;
                    animation.FramesPerSecond = args["framesPerSecond"]?.GetValue<int>() ?? animation.FramesPerSecond;
                    mesh.CycleSeconds = (double)animation.DurationFrames / animation.FramesPerSecond;
                }
                else
                {
                    var pinId = Guid.Parse(args["pinId"]?.GetValue<string>() ?? "");
                    var pin = animation.Pins.FirstOrDefault(pin=>pin.Id==pinId) ?? throw new ArgumentException("Unknown pin ID; read editor_state.");
                    int at = args["frame"]?.GetValue<int>() ?? 0;
                    if (pin.Kind == "fixed") throw new ArgumentException("Fixed pins cannot have motion keys.");
                    if(animation.BoneChains.Any(chain=>chain.JointId==pin.Id))throw new ArgumentException("This intermediate joint follows its bone chain. Edit the root or tip instead.");
                    if (operation == "deleteKeyframe") pin.Keys.RemoveAll(key=>key.Frame==at);
                    else
                    {
                        var value = PuppetPinDeformer.SamplePose(animation, at)[animation.Pins.IndexOf(pin)];
                        if (pin.Keys.Count == 0 && at > 0) pin.Keys.Add(new() { Frame=0,X=pin.X,Y=pin.Y });
                        pin.Keys.RemoveAll(key=>key.Frame==at);
                        pin.Keys.Add(new() { Frame=at, X=args["x"]?.Deserialize<double>()??value.X,Y=args["y"]?.Deserialize<double>()??value.Y,
                            Rotation=args["rotation"]?.Deserialize<double>()??value.Rotation,Scale=args["scale"]?.Deserialize<double>()??value.Scale,
                            Interpolation=args["interpolation"]?.GetValue<string>()??"smooth" });
                        pin.Keys.Sort((a,b)=>a.Frame.CompareTo(b.Frame));
                    }
                }
                var validation = await Task.Run(() => (Valid: mesh.Validate(out var issue), Issue: issue));
                if (!validation.Valid)
                {
                    string detail = validation.Issue is { } fold
                        ? Loc.F("PK_FoldDetail", fold.StartFrame, fold.EndFrame, fold.TriangleIndex,
                            fold.SourceCenter.X, fold.SourceCenter.Y, fold.AreaRatio)
                        : Loc.T("PK_InvalidMotion");
                    throw new ArgumentException(detail);
                }
                CheckCurrent();
            }
            try
            {
                if (!owner.SetPuppetPinAnimation(layer.Id, mesh)) throw new ArgumentException(Loc.T("PK_InvalidMotion"));
            }
            catch (ProjectFormatException error) when (error.Kind == ProjectErrorKind.TooLarge)
            {
                throw new ArgumentException(error.Message, error);
            }
            SelectEditorLayer(owner, layer.Id); RefreshAll(); ShowTimeline(true); timelinePreview.IsChecked=true; SeekTimeline(timelineFrame); RenderCanvas();
            return EditorResult(new { layerId=layer.Id, operation, pins=mesh.PinAnimation!.Pins, state=EditorState() });
        }
        finally { puppetEditorOpen=false; if(!windowClosed)RefreshAll(); }
    }

    private static List<PuppetBoneChain> ReadBoneChains(JsonArray entries,PuppetPinAnimation animation)
    {
        if(entries.Count>10)throw new ArgumentException("Use at most 10 independent two-bone chains.");
        var result=new List<PuppetBoneChain>();
        foreach(var entry in entries)
        {
            PuppetPin Resolve(string key)
            {
                string value=entry?[key]?.GetValue<string>()??"";
                var matches=animation.Pins.Where(pin=>Guid.TryParse(value,out var id)?pin.Id==id:pin.Name==value).Take(2).ToArray();
                return matches.Length==1?matches[0]:throw new ArgumentException("Bone references need one exact pin UUID or unique name.");
            }
            var root=Resolve("root");var joint=Resolve("joint");var tip=Resolve("tip");
            result.Add(new(){Name=entry?["name"]?.GetValue<string>()??Loc.T("PB_Title"),RootId=root.Id,JointId=joint.Id,TipId=tip.Id,
                BendSide=entry?["bendSide"]?.GetValue<int>()??PuppetSkeleton.BendSide(root,joint,tip)});
        }
        return result;
    }
}
