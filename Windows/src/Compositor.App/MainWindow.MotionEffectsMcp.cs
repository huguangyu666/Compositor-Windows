using Compositor.Core;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Compositor.App;

public sealed partial class MainWindow
{
    private async Task<JsonObject> EditorMotionEffectsAsync(JsonObject args, EditorDocument owner)
    {
        string operation = args["operation"]?.GetValue<string>() ?? "";
        if (operation == "list") return EditorResult(new
        {
            effects = new[]
            {
                new { kind = "shake", name = Loc.T("ME_Shake") },
                new { kind = "trail", name = Loc.T("ME_Trail") },
                new { kind = "morph", name = Loc.T("ME_ShadowMorph") },
            },
            presets = new[] { "starTrail", "kineticTitleSlam", "heroFloatBillow", "impactFlashCut", "laserEyeBurst", "eyeFlare" },
            stackable = true,
            layerScoped = true,
        });
        StopTimelinePlayback(); RequireEditorIdle(allowTimeline: true);

        if (operation == "preset")
        {
            string preset = args["preset"]?.GetValue<string>() ?? "";
            int frame = args["frame"]?.GetValue<int>() ?? timelineFrame;
            using var presetDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await QueueEditorActionAsync(owner, args, presetDeadline.Token, () =>
            {
                switch (preset)
                {
                    case "kineticTitleSlam":
                        if (!Guid.TryParse(args["layerId"]?.GetValue<string>(), out var slamId)
                            || !VfxPresetLibrary.ApplyKineticTitleSlam(owner, slamId, Math.Max(0, frame)))
                            throw new ArgumentException("kineticTitleSlam requires a valid non-group layerId.");
                        SelectEditorLayer(owner, slamId);
                        break;
                    case "heroFloatBillow":
                        if (!Guid.TryParse(args["layerId"]?.GetValue<string>(), out var heroId)
                            || VfxPresetLibrary.ApplyHeroFloatBillow(owner, heroId) is not { } wave)
                            throw new ArgumentException("heroFloatBillow requires a valid raster layerId.");
                        SelectEditorLayer(owner, wave.Id);
                        break;
                    case "impactFlashCut":
                        if (VfxPresetLibrary.ApplyImpactFlashCut(owner, Math.Max(0, frame)) is not { } flash)
                            throw new InvalidOperationException("Failed to create impactFlashCut.");
                        SelectEditorLayer(owner, flash.Id);
                        break;
                    case "laserEyeBurst":
                    {
                        double cx = args["centerX"]?.GetValue<double>() ?? 0.5;
                        double cy = args["centerY"]?.GetValue<double>() ?? 0.42;
                        double angle = args["angleDeg"]?.GetValue<double>() ?? 10;
                        int dur = args["durationFrames"]?.GetValue<int>() ?? 24;
                        if (VfxPresetLibrary.ApplyLaserEyeBurst(owner, cx, cy, Math.Max(0, frame), dur, angle) is not { } flare)
                            throw new InvalidOperationException("Failed to create laserEyeBurst.");
                        SelectEditorLayer(owner, flare.Id);
                        break;
                    }
                    case "starTrail":
                    {
                        int dur = args["durationFrames"]?.GetValue<int>() ?? 45;
                        if (VfxPresetLibrary.ApplyStarMeteorTrail(owner, Loc.T("ME_StarTrail"), Math.Max(0, frame), dur) is not { } star)
                            throw new InvalidOperationException("Failed to create starTrail.");
                        SelectEditorLayer(owner, star.Id);
                        break;
                    }
                    case "eyeFlare":
                    {
                        double cx = (args["centerX"]?.GetValue<double>() ?? 0.5) * owner.Snapshot.Manifest.Width;
                        double cy = (args["centerY"]?.GetValue<double>() ?? 0.5) * owner.Snapshot.Manifest.Height;
                        double w = args["width"]?.GetValue<double>() ?? owner.Snapshot.Manifest.Width * 0.4;
                        var added = EyeFlarePreset.Add(owner, Loc.T("ME_EyeFlare"), new PointD(cx, cy), Math.Clamp(w, 16, owner.Snapshot.Manifest.Width * 2));
                        SelectEditorLayer(owner, added.Id);
                        break;
                    }
                    default:
                        throw new ArgumentException("Unknown preset. Choose kineticTitleSlam, heroFloatBillow, impactFlashCut, laserEyeBurst, or eyeFlare.");
                }
            }, allowTimeline: true);
            ShowTimeline(true); timelinePreview.IsChecked = true; RefreshAll();
            return EditorResult(EditorState());
        }

        if (!Guid.TryParse(args["layerId"]?.GetValue<string>(), out var id)) throw new ArgumentException("Choose a layerId from editor_state.");
        string kind = args["effect"]?.GetValue<string>() ?? "";
        if (kind is not ("shake" or "trail" or "morph") || operation is not ("set" or "remove"))
            throw new ArgumentException("Use set/remove and effect=shake/trail/morph.");
        var current = MotionSettings(owner, id) ?? new(); var settings = args["settings"] as JsonObject;
        T Patch<T>(T value) where T : notnull
        {
            var json = JsonSerializer.SerializeToNode(value, ManifestJson.Options)!.AsObject();
            if (settings is not null) foreach (var pair in settings)
            {
                if (!json.ContainsKey(pair.Key)) throw new ArgumentException("Unknown effect parameter: " + pair.Key);
                json[pair.Key] = pair.Value?.DeepClone();
            }
            return json.Deserialize<T>(ManifestJson.Options)!;
        }
        var next = kind switch
        {
            "shake" => current with { Shake = operation == "remove" ? null : Patch(current.Shake ?? new()) },
            "trail" => current with { Trail = operation == "remove" ? null : Patch(current.Trail ?? new()) },
            _ => current with { Morph = operation == "remove" ? null : Patch(current.Morph ?? new()) },
        };
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await QueueEditorActionAsync(owner, args, deadline.Token, () =>
        {
            if (!owner.SetLayerMotionEffects(id, next)) throw new ArgumentException("The layer effect was refused. Check settings, targetLayerId, pixel/position locks and image/video layer kind.");
            SelectEditorLayer(owner, id);
        }, allowTimeline: true);
        ShowTimeline(true); timelinePreview.IsChecked = true; RefreshAll();
        return EditorResult(EditorState());
    }
}
