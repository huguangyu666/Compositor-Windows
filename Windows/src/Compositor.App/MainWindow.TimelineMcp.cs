using Compositor.Core;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Compositor.App;

public sealed partial class MainWindow
{
    private static AnimationProperty TimelineProperty(string? name) => name switch
    {
        "positionX" => AnimationProperty.PositionX, "positionY" => AnimationProperty.PositionY,
        "scaleX" => AnimationProperty.ScaleX, "scaleY" => AnimationProperty.ScaleY,
        "rotation" => AnimationProperty.Rotation,
        "rotateX" or "pitch" or "tiltX" => AnimationProperty.RotateX,
        "rotateY" or "yaw" or "tiltY" => AnimationProperty.RotateY,
        "perspective" or "focalLength" => AnimationProperty.Perspective,
        "opacity" => AnimationProperty.Opacity,
        "effectAmount" => AnimationProperty.EffectAmount,
        _ => throw new ArgumentException("Use positionX, positionY, scaleX, scaleY, rotation, rotateX, rotateY, perspective, opacity or effectAmount."),
    };

    private static PuppetPinAttachment ReadPinAttachment(JsonObject args)
    {
        if (!Guid.TryParse(args["targetLayerId"]?.GetValue<string>(), out var targetLayer)
            || !Guid.TryParse(args["pinId"]?.GetValue<string>(), out var targetPin))
            throw new ArgumentException("Choose targetLayerId and pinId from editor_state.timeline.tracks[].mesh.pinAnimation.");
        var anchor = new PointD(args["anchorX"]?.Deserialize<double>() ?? .5, args["anchorY"]?.Deserialize<double>() ?? 1);
        if (!(anchor.X is >= 0 and <= 1 && anchor.Y is >= 0 and <= 1))
            throw new ArgumentException("Anchor coordinates are normalized from 0 to 1.");
        return new() { TargetLayerId = targetLayer, TargetPinId = targetPin, Anchor = anchor };
    }

    private async Task<JsonObject> EditorTimelineAsync(JsonObject args, EditorDocument owner)
    {
        StopTimelinePlayback(); RequireEditorIdle(allowTimeline: true);
        if (pendingTimelineValues.Count > 0) throw new InvalidOperationException("Finish the active keyframe field before using MCP.");
        string operation = args["operation"]?.GetValue<string>() ?? "";
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await QueueEditorActionAsync(owner, args, deadline.Token, () =>
        {
            applyingTimeline = true;
            try
            {
                bool changed;
                if (operation == "settings")
                {
                    var current = Timeline;
                    int fps = args["framesPerSecond"]?.GetValue<int>() ?? current?.FramesPerSecond ?? 24;
                    int frames = args["durationFrames"]?.GetValue<int>() ?? (current is null ? 120 : (int)Math.Round((double)current.DurationFrames * fps / current.FramesPerSecond));
                    changed = owner.SetAnimationSettings(frames, fps,
                        args["loop"]?.GetValue<bool>() ?? current?.Loop ?? true);
                    if (changed && current is not null) timelineFrame = (int)Math.Round((double)timelineFrame * fps / current.FramesPerSecond);
                }
                else if (operation == "clear") changed = owner.ClearAnimation();
                else if (operation is "seek" or "preview")
                {
                    if (Timeline is not { } timeline) throw new InvalidOperationException("Create a timeline with operation=settings first.");
                    if (operation == "seek")
                    {
                        int frame = EditorInt(args, "frame");
                        if (frame < 0 || frame >= timeline.DurationFrames) throw new ArgumentException("frame must be inside the timeline.");
                        timelineFrame = frame; timelinePreview.IsChecked = true;
                    }
                    else timelinePreview.IsChecked = args["enabled"]?.GetValue<bool>() ?? throw new ArgumentException("Missing enabled.");
                    changed = true;
                }
                else
                {
                    if (!Guid.TryParse(args["layerId"]?.GetValue<string>(), out var id)) throw new ArgumentException("Choose a layerId from editor_state.");
                    var properties = args["properties"] is JsonArray list ? list.Select(item => TimelineProperty(item?.GetValue<string>())).ToArray()
                        : Enum.GetValues<AnimationProperty>();
                    changed = operation switch
                    {
                        "keyframe" => owner.SetAnimationKeys(id, EditorInt(args, "frame"),
                            args["values"] is JsonObject values ? values.ToDictionary(pair => TimelineProperty(pair.Key),
                                pair => pair.Value?.Deserialize<double>() ?? throw new ArgumentException("A keyframe value must be numeric."))
                                : throw new ArgumentException("Missing values object."), args["interpolation"]?.GetValue<string>() ?? "linear"),
                        "clip" => owner.SetAnimationClip(id, EditorInt(args, "inFrame"), EditorInt(args, "outFrame")),
                        "clothMesh" => owner.SetClothMesh(id, args["mesh"]?.Deserialize<MeshAnimationClip>(ManifestJson.Options)
                            ?? throw new ArgumentException("Missing cloth mesh.")),
                        "attachPin" => owner.SetPuppetPinAttachment(id, ReadPinAttachment(args)),
                        "detachPin" => owner.SetPuppetPinAttachment(id, null),
                        "constrain" => owner.SetLayerConstraint(id, EditorAutomation.ReadConstraint(args)),
                        "unconstrain" => owner.SetLayerConstraint(id, null),
                        "deleteKeyframe" => owner.RemoveAnimationKeys(id, EditorInt(args, "frame"), properties),
                        "moveKeyframe" => owner.MoveAnimationKeys(id, EditorInt(args, "fromFrame"), EditorInt(args, "frame"), properties),
                        "shiftTrack" => owner.ShiftAnimationTrack(id, EditorInt(args, "deltaFrames")),
                        _ => throw new ArgumentException("Unknown timeline operation."),
                    };
                    if (changed)
                    {
                        SelectEditorLayer(owner, id);
                        if (operation is "attachPin" or "clothMesh" or "constrain") timelinePreview.IsChecked = true;
                    }
                }
                if (!changed) throw new ArgumentException("Invalid timeline edit or protected layer. Check frame bounds, key values and layer locks.");
            }
            finally { applyingTimeline = false; }
        }, allowTimeline: true);
        timelineVisible = true; TimelineToggle.IsChecked = true; TimelineHost.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
        RefreshTimeline(); RefreshTimelineMode(); RenderCanvas();
        SetStatus("MCP · editor_timeline");
        return EditorResult(EditorState());
    }
}
