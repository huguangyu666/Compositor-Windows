using System.Text.Json.Nodes;

namespace Compositor.Core;

public static partial class EditorAutomation
{
    private static Guid? ApplyCinemaFlow(EditorDocument owner, JsonObject args)
    {
        string action = args["action"]?.GetValue<string>()?.Trim().ToLowerInvariant()
            ?? throw new ArgumentException("editor_cinema_flow requires action.");

        static Guid RequireGuid(JsonObject obj, string key) =>
            Guid.TryParse(obj[key]?.GetValue<string>(), out var id)
                ? id
                : throw new ArgumentException($"editor_cinema_flow requires a valid UUID for '{key}'.");

        static int IntArg(JsonObject obj, string key, int fallback) =>
            obj[key] is JsonValue v && v.TryGetValue<int>(out var n) ? n : fallback;

        static int? NullableIntArg(JsonObject obj, string key) =>
            obj[key] is JsonValue v && v.TryGetValue<int>(out var n) ? n : null;

        static double DoubleArg(JsonObject obj, string key, double fallback) =>
            obj[key] is JsonValue v && v.TryGetValue<double>(out var d) ? d : fallback;

        static bool BoolArg(JsonObject obj, string key, bool fallback) =>
            obj[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : fallback;

        switch (action)
        {
            case "speed_graph_flow":
            {
                var id = RequireGuid(args, "layerId");
                int start = IntArg(args, "startFrame", 0);
                int end = IntArg(args, "endFrame", start + 45);
                string mode = args["flowMode"]?.GetValue<string>() ?? "zoom_in";
                double intensity = DoubleArg(args, "intensity", 1.0);
                bool blur = BoolArg(args, "addTransitionBlur", true);
                if (!CinemaFlowPresetLibrary.ApplySpeedGraphFlow(owner, id, start, end, mode, intensity, blur))
                    throw new ArgumentException("Could not apply speed_graph_flow to the specified layer/range.");
                return id;
            }
            case "match_cut_zoom":
            {
                var outId = RequireGuid(args, "layerId");
                var inId = RequireGuid(args, "targetLayerId");
                int cut = IntArg(args, "cutFrame", 30);
                int half = IntArg(args, "halfFrames", 8);
                bool zoomIn = BoolArg(args, "zoomIn", true);
                if (!CinemaFlowPresetLibrary.ApplyMatchCutZoom(owner, outId, inId, cut, half, zoomIn))
                    throw new ArgumentException("Could not apply match_cut_zoom.");
                return inId;
            }
            case "match_cut_whip_pan":
            {
                var outId = RequireGuid(args, "layerId");
                var inId = RequireGuid(args, "targetLayerId");
                int cut = IntArg(args, "cutFrame", 30);
                int half = IntArg(args, "halfFrames", 7);
                bool moveLeft = BoolArg(args, "moveLeft", true);
                if (!CinemaFlowPresetLibrary.ApplyMatchCutWhipPan(owner, outId, inId, cut, half, moveLeft))
                    throw new ArgumentException("Could not apply match_cut_whip_pan.");
                return inId;
            }
            case "parallax_window":
            {
                var bgId = RequireGuid(args, "layerId");
                var fgId = RequireGuid(args, "targetLayerId");
                int start = IntArg(args, "startFrame", 0);
                int end = IntArg(args, "endFrame", start + 45);
                double sweep = DoubleArg(args, "sweepPx", 260);
                double ratio = DoubleArg(args, "depthRatio", 2.2);
                if (!CinemaFlowPresetLibrary.ApplyParallaxWindowPass(owner, bgId, fgId, start, end, sweep, ratio))
                    throw new ArgumentException("Could not apply parallax_window.");
                return fgId;
            }
            case "cinema_scope_finish":
            {
                int start = IntArg(args, "startFrame", 0);
                int? end = NullableIntArg(args, "endFrame");
                int bar = IntArg(args, "letterboxPx", 68);
                double grain = DoubleArg(args, "grainAmount", 14);
                double bloom = DoubleArg(args, "bloomStrength", 0.60);
                var created = CinemaFlowPresetLibrary.ApplyCinemaScopeFinish(owner, start, end, bar, grain, bloom)
                    ?? throw new ArgumentException("Could not apply cinema_scope_finish.");
                return created.Id;
            }
            case "crimson_eye_glint":
            {
                double x = DoubleArg(args, "eyeX", 0.5);
                double y = DoubleArg(args, "eyeY", 0.45);
                int peak = IntArg(args, "peakFrame", 15);
                int half = IntArg(args, "halfFrames", 6);
                double radius = DoubleArg(args, "radiusPx", 180);
                var created = CinemaFlowPresetLibrary.ApplyCrimsonEyeGlint(owner, x, y, peak, half, radius)
                    ?? throw new ArgumentException("Could not apply crimson_eye_glint.");
                return created.Id;
            }
            case "beat_pulse_chain":
            {
                var id = RequireGuid(args, "layerId");
                if (args["beatFrames"] is not JsonArray arr || arr.Count == 0)
                    throw new ArgumentException("beat_pulse_chain requires non-empty beatFrames.");
                var frames = new List<int>(arr.Count);
                foreach (var node in arr)
                    if (node is JsonValue v && v.TryGetValue<int>(out var f)) frames.Add(f);
                double scale = DoubleArg(args, "pumpScale", 1.12);
                double tilt = DoubleArg(args, "tiltDeg", 2.5);
                if (!CinemaFlowPresetLibrary.ApplyBeatPulseChain(owner, id, frames, scale, tilt))
                    throw new ArgumentException("Could not apply beat_pulse_chain.");
                return id;
            }
            case "star_void_detonation":
            {
                int start = IntArg(args, "startFrame", 0);
                int detonate = IntArg(args, "cutFrame", start + 24);
                int end = IntArg(args, "endFrame", start + 44);
                if (!TensionPresetLibrary.ApplyStarVoidDetonation(owner, start, detonate, end))
                    throw new ArgumentException("Could not apply star_void_detonation.");
                return null;
            }
            case "foreground_sweep_wipe":
            {
                int cut = IntArg(args, "cutFrame", 44);
                int dur = IntArg(args, "halfFrames", 10);
                bool leftToRight = BoolArg(args, "moveLeft", true);
                var created = TensionPresetLibrary.ApplyForegroundSweepWipe(owner, cut, dur, leftToRight)
                    ?? throw new ArgumentException("Could not apply foreground_sweep_wipe.");
                return created.Id;
            }
            case "pop_cutout_impact":
            {
                var id = RequireGuid(args, "layerId");
                int start = IntArg(args, "startFrame", 82);
                int end = IntArg(args, "endFrame", 104);
                if (!TensionPresetLibrary.ApplyPopCutoutImpact(owner, id, start, end))
                    throw new ArgumentException("Could not apply pop_cutout_impact.");
                return id;
            }
            case "silhouette_color_flip":
            {
                var id = RequireGuid(args, "layerId");
                int start = IntArg(args, "startFrame", 104);
                int flip = IntArg(args, "cutFrame", 152);
                int end = IntArg(args, "endFrame", 181);
                if (!TensionPresetLibrary.ApplySilhouetteColorFlip(owner, id, start, flip, end))
                    throw new ArgumentException("Could not apply silhouette_color_flip.");
                return id;
            }
            case "perspective_sunburst_floor":
            {
                int start = IntArg(args, "startFrame", 0);
                int end = IntArg(args, "endFrame", start + 45);
                double horizon = DoubleArg(args, "eyeY", 0.24);
                int rays = IntArg(args, "halfFrames", 14);
                var created = HomelanderVfxLibrary.ApplyPerspectiveSunburstFloor(owner, start, end, horizon, rays)
                    ?? throw new ArgumentException("Could not apply perspective_sunburst_floor.");
                return created.Id;
            }
            case "slanted_crimson_bars":
            {
                int start = IntArg(args, "startFrame", 0);
                int end = IntArg(args, "endFrame", start + 45);
                double frac = DoubleArg(args, "intensity", 0.13);
                double slant = DoubleArg(args, "tiltDeg", -4.5);
                var created = HomelanderVfxLibrary.ApplySlantedCrimsonBars(owner, start, end, frac, slant, animateSlam: true)
                    ?? throw new ArgumentException("Could not apply slanted_crimson_bars.");
                return created.Id;
            }
            case "crimson_stripe_backdrop":
            {
                int start = IntArg(args, "startFrame", 0);
                int end = IntArg(args, "endFrame", start + 30);
                int stripes = IntArg(args, "halfFrames", 5);
                double angle = DoubleArg(args, "tiltDeg", -13.0);
                var created = HomelanderVfxLibrary.ApplyCrimsonStripeBackdrop(owner, start, end, stripes, angle)
                    ?? throw new ArgumentException("Could not apply crimson_stripe_backdrop.");
                return created.Id;
            }
            case "crimson_silhouette_flood":
            {
                int start = IntArg(args, "startFrame", 0);
                int flood = IntArg(args, "cutFrame", start + 30);
                int end = IntArg(args, "endFrame", flood + 30);
                var created = HomelanderVfxLibrary.ApplyCrimsonSilhouetteFlood(owner, start, flood, end)
                    ?? throw new ArgumentException("Could not apply crimson_silhouette_flood.");
                return created.Id;
            }
            case "title_3d_perspective":
            {
                string text = args["text"]?.GetValue<string>() ?? "THE BOYS";
                int start = IntArg(args, "startFrame", 0);
                int end = IntArg(args, "endFrame", start + 30);
                var created = HomelanderVfxLibrary.Apply3DPerspectiveTitleCard(owner, text, start, end)
                    ?? throw new ArgumentException("Could not apply title_3d_perspective.");
                return created.Id;
            }
            case "jagged_lightning_split":
            {
                int start = IntArg(args, "startFrame", 0);
                int end = IntArg(args, "endFrame", start + 30);
                double splitX = DoubleArg(args, "eyeX", 0.34);
                var created = HomelanderVfxLibrary.ApplyJaggedLightningSplit(owner, start, end, splitX)
                    ?? throw new ArgumentException("Could not apply jagged_lightning_split.");
                return created.Id;
            }
            case "dual_laser_eyes":
            {
                double lx = DoubleArg(args, "eyeX", 0.46);
                double ly = DoubleArg(args, "eyeY", 0.36);
                double rx = DoubleArg(args, "sweepPx", 0.54);
                double ry = DoubleArg(args, "depthRatio", ly);
                int start = IntArg(args, "startFrame", 0);
                int end = IntArg(args, "endFrame", start + 24);
                double rad = DoubleArg(args, "radiusPx", 115);
                if (!HomelanderVfxLibrary.ApplyDualLaserEyes(owner, lx, ly, rx, ry, start, end, rad))
                    throw new ArgumentException("Could not apply dual_laser_eyes.");
                return null;
            }
            default:
                throw new ArgumentException($"Unknown editor_cinema_flow action '{action}'.");
        }
    }
}
