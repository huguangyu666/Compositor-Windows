using Compositor.Core;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Compositor.App;

public sealed partial class MainWindow
{
    private async Task<JsonObject> EditorPuppetAsync(JsonObject args, EditorDocument owner)
    {
        if (ProjectEditsInFlight) throw new InvalidOperationException(Loc.T("TL_FinishEdit"));
        string operation = args["operation"]?.GetValue<string>() ?? "";
        if (operation is "bind" or "skeleton" or "bones" or "keyframe" or "deleteKeyframe" or "pinSettings") return await EditorPuppetPinsAsync(args, owner);
        if (operation is not ("detect" or "create" or "update")) throw new ArgumentException("Choose detect, create or update.");
        Guid? selected = args["layerId"] is { } id ? Guid.Parse(id.GetValue<string>()) : selectedLayerId;
        var retired = documentRetired.Task; var selection = owner.ActiveSelection; Guid history = owner.CurrentHistoryId;
        puppetEditorOpen = true; using var cancellation = new CancellationTokenSource();
        try
        {
            var input = await CapturePuppetInputAsync(owner, selected, cancellation.Token);
            void CheckCurrent()
            {
                RequireEditorTarget(args);
                if (retired.IsCompleted || owner.CurrentHistoryId != history || !ReferenceEquals(owner.ActiveSelection, selection))
                    throw new InvalidOperationException("The puppet source changed while preparing.");
            }
            CheckCurrent();
            if (operation == "detect")
            {
                var people = await PuppetAnimationBackend.DetectAsync(input.Source, cancellation.Token); CheckCurrent();
                return EditorResult(new { people = people.Select((rig, index) => new { index, joints = rig.Joints }), width = input.Source.Width, height = input.Source.Height });
            }
            if (operation == "create" && input.ExistingLayer is not null || operation == "update" && input.ExistingLayer is null)
                throw new ArgumentException("Use update for an existing puppet, or create on source artwork.");
            PuppetRig recipe = input.Rig?.Clone() ?? new();
            if (args["joints"] is JsonArray points) recipe.Joints = points.Select(value => value!.GetValue<float>()).ToArray();
            if (args["motion"] is { } motion) recipe.Motion = motion.GetValue<string>();
            if (args["arms"] is { } arms) recipe.Arms = arms.GetValue<string>();
            if (recipe.Motion == "jump") recipe.Arms = "both";
            if (args["speed"] is { } speed) recipe.Speed = speed.GetValue<double>();
            if (!recipe.IsValidFor(input.Source.Width, input.Source.Height)) throw new ArgumentException(Loc.T("PP_NeedJoints"));
            var prepared = await PuppetAnimationBackend.PrepareAsync(input.Source, input.Mask, recipe, cancellation.Token); CheckCurrent();
            Guid layer = PublishPuppet(owner, input, prepared);
            return EditorResult(new { layerId = layer, operation, vertices = prepared.Mesh.Vertices.Length / 2, poses = prepared.Mesh.PoseCount,
                cycleSeconds = prepared.Mesh.CycleSeconds, puppet = prepared.Mesh.Puppet });
        }
        finally { puppetEditorOpen = false; if (!windowClosed) RefreshAll(); }
    }
}
