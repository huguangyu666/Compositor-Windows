using Compositor.Core;
using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;

namespace Compositor.Mcp;

public static partial class Program
{
    private static IEnumerable<JsonObject> EditorTools()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };
        static JsonObject Choice(params string[] values) => new() { ["type"] = "string", ["enum"] = new JsonArray(values.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray()) };
        static JsonObject Tool(string name, string description, JsonObject fields, string[] required, bool mutates = false, bool network = false)
        {
            fields["appPid"] = Field("integer", "Editor PID from editor_list. May be omitted when exactly one editor is running.");
            if (mutates)
            {
                fields["documentToken"] = Field("string", "Exact token from the latest editor_state; protects the currently shown document.");
                fields["revision"] = Field("integer", "Exact revision from editor_state; stale edits are refused. Read state again after every mutation.");
                required = [.. required, "documentToken", "revision"];
            }
            return new()
            {
                ["name"] = name, ["description"] = description,
                ["inputSchema"] = new JsonObject { ["type"] = "object", ["properties"] = fields,
                    ["required"] = new JsonArray(required.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray()), ["additionalProperties"] = false },
                ["annotations"] = new JsonObject { ["readOnlyHint"] = !mutates && !network, ["destructiveHint"] = mutates,
                    ["idempotentHint"] = !mutates && !network, ["openWorldHint"] = network },
            };
        }
        yield return Tool("editor_list", "List running Compositor editor processes. Live editor tools operate on unsaved in-memory documents and preserve normal undo.", new(), []);
        yield return Tool("editor_reference_feedback", "Compare matching local clips up to 120 frames. Returns ranked visual errors, frame corrections, estimated motion and optional layer feedback. Offline only, omit appPid.",
            new() {
                ["reference"] = Field("string", "Absolute local reference clip path."),
                ["candidate"] = Field("string", "Absolute local render path, same dimensions, fps and frame count."),
                ["projectPath"] = Field("string", "Optional matching saved .comp directory."),
                ["subjectLayer"] = Field("string", "Exact unique subject layer name in projectPath."),
                ["threshold"] = Field("integer", "Intensity threshold 0..255, default 90."),
                ["light"] = Field("boolean", "Track light foreground instead of dark."),
                ["focus"] = new JsonObject { ["type"]="array", ["minItems"]=2, ["maxItems"]=2,
                    ["items"]=new JsonObject { ["type"]="number", ["minimum"]=0, ["maximum"]=1 } },
                ["windows"] = new JsonObject { ["type"]="array", ["maxItems"]=4,
                    ["description"]="Local motion windows. Use pixel boxes [x,y,width,height].",
                    ["items"]=new JsonObject { ["type"]="object", ["required"]=new JsonArray("start","end","anchor","regions"),
                        ["properties"]=new JsonObject { ["start"]=Field("integer","First frame."), ["end"]=Field("integer","Inclusive last frame."),
                            ["anchor"]=Field("array","Rigid anchor box."), ["regions"]=Field("object","Up to 8 named boxes. Use layer names for project mapping.") } } },
            }, ["reference", "candidate"]);
        yield return Tool("editor_motion_scene", "Read unified layer tracks and inspect sampled occlusion, anchor drift and motion jumps. Supply an absolute projectPath for offline analysis or appPid for the live document. Returns up to 512 findings. No frame files.",
            new() {
                ["projectPath"] = Field("string", "Optional saved .comp directory instead of a running editor."),
                ["start"] = Field("integer", "First frame, default zero."),
                ["end"] = Field("integer", "Exclusive end, default start+1. Up to 120 frames."),
                ["jumpPixels"] = Field("number", "Positive per-frame movement and velocity change threshold in canvas pixels."),
                ["probes"] = new JsonObject { ["type"]="array", ["maxItems"]=16,
                    ["description"]="Sample normalized artwork anchors in canvas pixels for external tools. Hidden points have no position.",
                    ["items"]=new JsonObject { ["type"]="object", ["required"]=new JsonArray("layerID","anchor"),
                        ["properties"]=new JsonObject { ["layerID"]=Field("string","Layer UUID."), ["anchor"]=Field("array","Normalized [x,y].") } } },
                ["links"] = new JsonObject { ["type"]="array", ["maxItems"]=64,
                    ["items"]=new JsonObject { ["type"]="object", ["required"]=new JsonArray("child","target","anchor","targetAnchor"),
                        ["properties"]=new JsonObject {
                            ["child"]=Field("string","Child layer UUID."), ["target"]=Field("string","Target layer UUID."),
                            ["anchor"]=Field("array","Normalized child bounds [x,y]."),
                            ["targetAnchor"]=Field("array","Normalized target bounds [x,y]."),
                            ["tolerance"]=Field("number","Allowed gap in pixels, default 2.") } } },
            }, []);
        yield return Tool("editor_state", "Read the current live document, selection, layers, undo availability and AI job status. No upload. Poll this after editor_ai_start.", new(), []);
        yield return Tool("editor_puppet", "Author free puppet pins and optional two-bone IK. bind takes named source-pixel pins (position, advanced, fixed), optional chains, and prepares bounded-biharmonic weights once. bind and skeleton accept meshDensity: use coarse in large projects. skeleton detects and binds a local person rig; inspect and correct source joints. bones replaces chains on an existing pin mesh. Drag/key root or tip: the middle joint follows with fixed source bone lengths and a bend direction; unreachable targets clamp. keyframe/deleteKeyframe edit local-frame keys; advanced pins also rotate/scale. pinSettings controls duration/FPS/loop. State returns pins, keys and bone links without weight bytes. Each publication is one Undo. Saved v19 free pins and v20 chains play natively without Python; optional local Puppet Lab is needed for detection/binding only. Legacy detect/create/update retain COCO-17 and gesture/greeting/jump presets. No upload or model download.",
            new() { ["operation"] = Choice("detect", "create", "update", "bind", "skeleton", "bones", "keyframe", "deleteKeyframe", "pinSettings"), ["layerId"] = Field("string", "Optional source or existing puppet layer/group UUID. skeleton detects a local person and binds a v20 IK rig in one Undo. bones replaces constraints on an existing pin mesh."),
                ["chains"]=new JsonObject{["type"]="array",["maxItems"]=10,["description"]="bind/bones: two-bone chains. References are exact pin UUIDs or unique names. [] removes constraints. Middle joints cannot be fixed or independently keyed. Roots cannot be driven by another chain. Native v20 IK keeps bone lengths and clamps unreachable targets.",
                    ["items"]=new JsonObject{["type"]="object",["properties"]=new JsonObject{["name"]=Field("string","Chain label"),["root"]=Field("string","Shoulder/hip pin"),["joint"]=Field("string","Elbow/knee pin"),["tip"]=Field("string","Hand/foot pin"),["bendSide"]=new JsonObject{["type"]="integer",["enum"]=new JsonArray(-1,1)}},["required"]=new JsonArray("root","joint","tip"),["additionalProperties"]=false}},
                ["pins"] = new JsonObject { ["type"]="array", ["minItems"]=1, ["maxItems"]=32, ["description"]="bind: free source-pixel pins. Names and positions are independent of COCO joints.",
                    ["items"]=new JsonObject { ["type"]="object", ["properties"]=new JsonObject { ["name"]=Field("string","Display name"),["x"]=Field("number","Source X"),["y"]=Field("number","Source Y"),["kind"]=Choice("position","advanced","fixed") },["required"]=new JsonArray("name","x","y"),["additionalProperties"]=false } },
                ["pinId"] = Field("string","Pin UUID from editor_state; required for keyframe/deleteKeyframe."),
                ["frame"] = Field("integer","Pin-local frame, 0 through durationFrames-1; independent of clip in point."),
                ["x"] = Field("number","Pin key position X in source pixels."), ["y"] = Field("number","Pin key position Y in source pixels."),
                ["rotation"] = Field("number","Advanced-pin clockwise degrees, -3600 to 3600."), ["scale"] = Field("number","Advanced-pin scale, .25 to 4; default 1."),
                ["meshDensity"] = Choice("standard", "coarse"),
                ["interpolation"] = Choice("linear","smooth","hold"), ["durationFrames"] = Field("integer","bind/pinSettings: 2–600 local frames."),
                ["framesPerSecond"] = Field("integer","bind/pinSettings: 1–120 local fps."), ["loop"] = Field("boolean","bind/pinSettings: loop or hold the final pose."),
                ["joints"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "number" }, ["minItems"] = 51, ["maxItems"] = 51,
                    ["description"] = "17 flat [x,y,confidence] triples in COCO order: nose, eyes, ears, shoulders, elbows, wrists, hips, knees, ankles. Coordinates are source pixels; confidence is 0–1." },
                ["motion"] = Choice("gesture", "greeting", "jump"), ["arms"] = Choice("left", "right", "both"), ["speed"] = Field("number", "Playback speed, 0.5–2; default 1.") }, ["operation"], true);
        yield return Tool("editor_shot", "Insert a saved editable .comp timeline at a destination frame or replace a same-length top-level shot group in one Undo. Preserves editable layers, keys, native media, masks, effects and pin links. Canvas size and FPS must match. Web scenes should animate from localFrame/localTime. Writes only to the live destination until you save. No upload.",
            new() { ["path"] = Field("string", "Absolute path to the independently saved shot .comp."), ["frame"] = Field("integer", "Destination frame, inclusive."),
                ["name"] = Field("string", "Optional shot name."), ["replaceLayerId"] = Field("string", "Top-level group UUID to replace, with the same range.") }, ["path", "frame"], mutates: true);
        yield return Tool("editor_library", "Use the local native design library shared by image and editing workspaces. list returns assetId and native .comp paths. publish saves static layered artwork without changing the current document; optional layerId publishes one native composition group. Animated/media/web sources are refused rather than flattened. newSequence opens a separate editing tab and preserves the source tab. insert creates an independent editable instance, in one Undo, on a canvas or as one timeline clip; default duration is five seconds. openOriginal opens the library source in its own project tab. No upload; library-original changes do not retroactively replace inserted instances.",
            new() { ["operation"] = Choice("list", "publish", "newSequence", "insert", "openOriginal"), ["assetId"] = Field("string", "From list; required for insert/openOriginal."),
                ["name"] = Field("string", "publish: asset display name."), ["layerId"] = Field("string", "publish: optional native composition group ID; otherwise current static canvas."),
                ["target"] = Choice("canvas", "timeline"), ["frame"] = Field("integer", "insert: timeline in frame, defaults to current playhead."),
                ["durationFrames"] = Field("integer", "insert: positive clip duration, default five seconds."),
                ["width"] = Field("integer", "newSequence: canvas width; defaults to current document."), ["height"] = Field("integer", "newSequence: canvas height.") }, ["operation"], mutates: true);
        yield return Tool("editor_motion_track", "Track a textured rectangle in local video. analyze returns source-pixel centers [x,y,score] or null at project FPS. apply repeats tracking and writes editable XY keys in one Undo. applyPath accepts a reviewed, corrected list of canvas-space [x,y] centers and writes it without re-running the tracker. Refuses gaps. Coordinates map the full video to the full canvas.",
            new() { ["operation"] = Choice("analyze", "apply", "applyPath"), ["path"] = Field("string", "Absolute video path for analyze/apply."),
                ["layerId"] = Field("string", "Destination layer for apply."), ["start"] = Field("integer", "First source frame, default 0."),
                ["frame"] = Field("integer", "Destination frame, default playhead."), ["count"] = Field("integer", "2–300 timeline frames."),
                ["x"] = Field("integer", "Left source pixel."), ["y"] = Field("integer", "Top source pixel."),
                ["width"] = Field("integer", "Region width."), ["height"] = Field("integer", "Region height."),
                ["offsetX"] = Field("number", "Canvas offset X."), ["offsetY"] = Field("number", "Canvas offset Y."),
                ["points"] = Field("array", "applyPath: reviewed canvas-space centers, exactly count items, each [x,y]. Nulls are refused."),
                ["tolerance"] = Field("number", "Key reduction error in canvas pixels, default 1, range 0–20."),
                ["replace"] = Field("boolean", "Allow replacing XY keys within this interval.") },
            ["operation", "path", "x", "y", "width", "height", "count"], mutates: true);
        yield return Tool("editor_python_layer", "Import a transparent Python animation rendered externally with tools/python-layer/vetra_render.py. Never executes source. create adds a timeline track. get returns source and timing. update replaces a matching size, frame count and fps in one Undo.",
            new() { ["operation"] = Choice("create", "update", "get"), ["layerId"] = Field("string", "Required for update/get."),
                ["path"] = Field("string", "Absolute bundle directory for create/update."), ["name"] = Field("string", "New layer name."),
                ["frame"] = Field("integer", "Start frame for create. Defaults to the playhead.") }, ["operation"], mutates: true);
        yield return Tool("editor_web_scene", "Create/update/get/rasterize an editable, transparent HTML/CSS/SVG/Canvas layer. Self-contained inline source only; network, files and host access are blocked. Define window.renderFrame({frame,time,fps,width,height,localFrame,localTime}) and set every animated value from that input; CSS animations are paused and sought to localTime. Source is saved in .comp v16 with a PNG poster. Use editor_timeline to seek/keyframe, editor_preview to inspect, editor_media to export MP4. Each content edit is one Undo. rasterize freezes the current frame for painting.",
            new() { ["operation"] = Choice("create", "update", "get", "rasterize"), ["layerId"] = Field("string", "Required for update/get/rasterize."),
                ["html"] = Field("string", "create/update: complete self-contained HTML, at most 256 KiB UTF-8. Inline scripts/styles and data images/fonts supported."),
                ["width"] = Field("integer", "Intrinsic pixels, 1–4096; at most 8847360 total pixels."), ["height"] = Field("integer", "Intrinsic pixels, 1–4096."),
                ["name"] = Field("string", "create: layer name.") }, ["operation"], mutates: true);
        yield return Tool("editor_media", "Edit local video/audio in the same Compositor document and Undo history. import copies a local source into managed staging and creates a new clip layer at frame or the playhead; add reuses an asset. Each clip is also a layer, so existing transforms, text, masks and adjustments compose with video. split preserves source continuity. Use editor_timeline for seeking, moving and trimming, and editor_preview to inspect actual decoded frames. export writes a new H.264/AAC MP4 from the same evaluated canvas, optionally over a frame range for shot review; it is cancellable. No upload.",
            new() { ["operation"] = Choice("import", "add", "append", "split", "detachAudio", "delete", "removeAsset", "audio", "play", "pause", "export", "cancelExport"),
                ["path"] = Field("string", "import: existing local media file. export: new absolute .mp4 output path."),
                ["inFrame"] = Field("integer", "export: inclusive timeline frame; default 0."),
                ["outFrame"] = Field("integer", "export: exclusive timeline frame; default timeline duration. Output begins at timestamp zero."),
                ["assetId"] = Field("string", "add/removeAsset: source UUID from editor_state.media. removeAsset unlinks an unused library source in one Undo; it refuses a referenced source and does not delete the local file."), ["layerId"] = Field("string", "split/delete/audio: media clip layer UUID."),
                ["frame"] = Field("integer", "import/add/split: zero-based timeline frame; defaults to the playhead."), ["volume"] = Field("number", "audio: gain 0–4, default 1."),
                ["muted"] = Field("boolean", "audio: mute this clip, default false."), ["fadeInFrames"] = Field("integer", "audio: fade-in duration in timeline frames."),
                ["fadeOutFrames"] = Field("integer", "audio: fade-out duration in timeline frames.") }, ["operation"], mutates: true);
        yield return Tool("editor_timeline", "Create and edit layer animation, or seek a preview frame without changing source pixels or history. Content edits are one Undo. Positions are absolute layer centers in document pixels. constrain binds one or two points live on raster or mesh layers. unconstrain restores authored transforms. attachPin locks a child artwork anchor to another layer's animated free puppet pin, with independent rotation, scale and opacity. Position keys are dormant until detachPin. Scale is relative to the base size (1=100%), rotation is clockwise degrees, opacity is 0–1. Clips use an inclusive inFrame and exclusive outFrame. Folder/adjustment tracks support opacity and clips. Read state after every edit; preview/export use the current frame. Disable preview to resume ordinary image editing.",
            new() { ["operation"] = Choice("settings", "seek", "preview", "keyframe", "clip", "deleteKeyframe", "moveKeyframe", "shiftTrack", "attachPin", "detachPin", "constrain", "unconstrain", "clothMesh", "clear"),
                ["mesh"] = Field("object", "clothMesh: native v13 baked sheet from Windows/tools/cloth_mesh.py cloth_mesh(sourceWidth, sourceHeight, **settings). Requires layerId of an editable raster. Replaces cloth only, preserves keys."),
                ["durationFrames"] = Field("integer", "settings: total frames 1–216000; default 120"),
                ["framesPerSecond"] = Field("integer", "settings: 1–120, default 24; changes preserve key times in seconds"),
                ["loop"] = Field("boolean", "settings: loop playback, default true"), ["enabled"] = Field("boolean", "preview: enable or disable animation preview"),
                ["layerId"] = Field("string", "Layer UUID for keyframe/clip/deleteKeyframe/moveKeyframe/shiftTrack/attachPin/detachPin"),
                ["targetLayerId"] = Field("string", "Target layer UUID for attachPin or constrain."),
                ["canvas"] = Field("boolean", "constrain: use stationary canvas coordinates instead of targetLayerId."),
                ["anchor"] = Field("array", "constrain: normalized child artwork [x,y]."),
                ["targetAnchor"] = Field("array", "constrain: normalized target artwork or canvas [x,y]."),
                ["secondAnchor"] = Field("array", "Optional second child point. A pair drives rotation and uniform scale too."),
                ["secondTargetAnchor"] = Field("array", "Matching second target point."),
                ["pinId"] = Field("string", "attachPin: pin UUID from the target track's mesh.pinAnimation.pins."),
                ["anchorX"] = Field("number", "attachPin: X in the child artwork (0–1 from left; default .5)."),
                ["anchorY"] = Field("number", "attachPin: Y in the child artwork (0–1 from top; default 1)."),
                ["frame"] = Field("integer", "seek/keyframe/deleteKeyframe/moveKeyframe destination: zero-based frame inside duration"),
                ["inFrame"] = Field("integer", "clip: first visible frame"), ["outFrame"] = Field("integer", "clip: first invisible frame, up to durationFrames"),
                ["fromFrame"] = Field("integer", "moveKeyframe: source frame"), ["deltaFrames"] = Field("integer", "shiftTrack: signed offset for clip and all keys"),
                ["values"] = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject {
                    ["positionX"] = Field("number", "Center X, ±1000000"), ["positionY"] = Field("number", "Center Y, ±1000000"),
                    ["scaleX"] = Field("number", "Width multiplier .001–1000"), ["scaleY"] = Field("number", "Height multiplier .001–1000"),
                    ["rotation"] = Field("number", "Clockwise 2D roll degrees, ±1000000; multiple turns allowed"),
                    ["rotateX"] = Field("number", "3D pitch tilt in degrees (-85 to 85; >0 tilts top edge back into floor perspective, foreshortening single 2D assets in 3D)"),
                    ["rotateY"] = Field("number", "3D yaw swivel in degrees (-85 to 85; >0 swivels right edge away in 3D perspective)"),
                    ["perspective"] = Field("number", "3D camera focal distance in pixels (100–100000, default 900; lower = stronger perspective foreshortening)"),
                    ["opacity"] = Field("number", "Opacity 0–1"),
                    ["effectAmount"] = Field("number", "Creative effects only: Bloom strength 0–5, ChromaticAberration/CameraShake distance 0–100 document pixels.") },
                    ["additionalProperties"] = false, ["minProperties"] = 1 },
                ["properties"] = new JsonObject { ["type"] = "array", ["items"] = Choice("positionX", "positionY", "scaleX", "scaleY", "rotation", "rotateX", "rotateY", "perspective", "opacity", "effectAmount"),
                    ["minItems"] = 1, ["maxItems"] = 10, ["uniqueItems"] = true, ["description"] = "Optional properties to delete or move; defaults to all properties" },
                ["interpolation"] = Choice("linear", "smooth", "hold") }, ["operation"], true);
        yield return Tool("editor_motion_effects", "List or edit reusable, stackable ELEMENT effects or apply 1-step VFX presets. Shake moves only layerId. Trail samples that layer's actual past transform keyframes. Morph performs 2D SDF silhouette-to-silhouette morphing from layerId to settings.targetLayerId over startFrame..endFrame (whip_in/whip_out/smooth/linear, holdSteps, silhouetteOnly, tint red/green/blue). Preset operation applies kineticTitleSlam, heroFloatBillow, impactFlashCut, laserEyeBurst, or eyeFlare in one Undo. Saved in Windows .comp v21 (shake/trail) or v23 (morph).",
            new() { ["operation"] = Choice("list", "set", "remove", "preset"), ["layerId"] = Field("string", "Image/text/shape/web-scene/video layer ID for set/remove/layer presets; audio, groups and adjustments are refused."),
                ["effect"] = Choice("shake", "trail", "morph"),
                ["preset"] = Choice("starTrail", "kineticTitleSlam", "heroFloatBillow", "impactFlashCut", "laserEyeBurst", "eyeFlare"),
                ["frame"] = Field("integer", "Preset timeline start/beat frame; defaults to current playhead."),
                ["centerX"] = Field("number", "Unit X center 0-1 for laserEyeBurst/eyeFlare."), ["centerY"] = Field("number", "Unit Y center 0-1 for laserEyeBurst/eyeFlare."),
                ["angleDeg"] = Field("number", "Flare angle degrees for laserEyeBurst."), ["durationFrames"] = Field("integer", "Duration frames for laserEyeBurst."), ["width"] = Field("number", "Pixel width for eyeFlare."),
                ["settings"] = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject {
                    ["enabled"] = Field("boolean", "Effect enabled, default true."), ["amplitudeX"] = Field("number", "Shake horizontal amplitude 0-500 pixels."),
                    ["amplitudeY"] = Field("number", "Shake vertical amplitude 0-500 pixels."), ["frequency"] = Field("number", "Shake frequency 0.1-60 Hz."),
                    ["rotation"] = Field("number", "Shake rotation amplitude 0-45 degrees."), ["scale"] = Field("number", "Shake scale amplitude fraction 0-0.5."),
                    ["frameStep"] = Field("integer", "Shake holds each sampled pose for 1-12 timeline frames."), ["seed"] = Field("integer", "Shake pattern uint32 0-4294967295."),
                    ["durationFrames"] = Field("number", "Trail history span 0.125-240 timeline frames."), ["samples"] = Field("integer", "Trail echo count 1-32."),
                    ["decay"] = Field("number", "Trail opacity multiplier per echo, greater than 0 through 1."), ["opacity"] = Field("number", "Trail opacity 0-1."),
                    ["taper"] = Field("number", "Trail shrink toward the oldest sample, 0-1."), ["blend"] = Choice("normal", "add"),
                    ["targetLayerId"] = Field("string", "Morph target raster layer UUID."), ["mode"] = Choice("sdf", "hard_cut"),
                    ["startFrame"] = Field("integer", "Morph start/cut frame >= 0."),
                    ["endFrame"] = Field("integer", "Morph end frame > startFrame."), ["feather"] = Field("number", "Morph edge feather 0.5-32 px."),
                    ["silhouetteOnly"] = Field("boolean", "Morph fills solid silhouette color when true."),
                    ["red"] = Field("number", "Morph tint red 0-1."), ["green"] = Field("number", "Morph tint green 0-1."), ["blue"] = Field("number", "Morph tint blue 0-1."),
                    ["interpolation"] = Choice("whip_in", "whip_out", "smooth", "linear"), ["holdSteps"] = Field("integer", "Morph stepped cadence 1-12 frames.") }, ["additionalProperties"] = false } },
            ["operation"], mutates: true);
        yield return Tool("editor_preview", "Return a bounded PNG as an MCP image of the live canvas, AI result, or original input. No cloud request or disk write.",
            new() { ["view"] = Choice("canvas", "result", "original", "layer", "mask"), ["layerId"] = Field("string", "Layer UUID for view=layer or mask"), ["maxSide"] = Field("integer", "Maximum preview side, 64–2048; default 1024."),
                ["region"] = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject { ["x"] = Field("integer", "Left pixel"), ["y"] = Field("integer", "Top pixel"), ["width"] = Field("integer", "Region width"), ["height"] = Field("integer", "Region height") },
                    ["required"] = new JsonArray("x", "y", "width", "height"), ["additionalProperties"] = false, ["description"] = "Optional detail crop in document pixels; view=mask uses mask-grid pixels instead." } }, []);
        yield return Tool("editor_mask", "Refine a layer's editable raster mask in one Undo without changing source image pixels. Worker preparation rechecks the target before publication. Paint uses the native mask brush in document coordinates; filters preserve grayscale and mask placement. Honors the active selection unless respectSelection=false. A disabled mask must be enabled before painting. Use preview view=mask/layer and optional region to inspect details.",
            new() { ["layerId"] = Field("string", "Layer UUID"), ["operation"] = Choice("paint", "feather", "expand", "contract", "invert", "import", "enable", "disable", "remove"),
                ["points"] = new JsonObject { ["type"] = "array", ["minItems"] = 1, ["maxItems"] = 4096, ["items"] = new JsonObject { ["type"] = "array", ["minItems"] = 2, ["maxItems"] = 2, ["items"] = new JsonObject { ["type"] = "number" } } },
                ["radius"] = Field("number", "Brush radius in document pixels, .5–250, default 10"), ["hardness"] = Field("number", "Brush hardness 0–1, default .8"),
                ["opacity"] = Field("number", "Brush opacity, greater than 0 through 1, default 1"), ["value"] = Field("integer", "Gray tone: 0 hides, 255 reveals; default 255"),
                ["amount"] = Field("integer", "Feather or square grow/shrink radius, 1–250 mask pixels"), ["path"] = Field("string", "Absolute opaque grayscale PNG matching the current mask grid, or layer image grid for a new mask"),
                ["combine"] = Choice("replace", "add", "subtract"), ["respectSelection"] = Field("boolean", "Constrain pixel changes to the active selection, default true") }, ["layerId", "operation"], true);
        yield return Tool("editor_mask_color", "Reveal only matching colors on a raster layer using the editor's Color Range algorithm and a new editable mask. Preserves source pixels, refuses an existing mask, and adds one undo step.",
            new() { ["layerId"] = Field("string", "Raster layer UUID"), ["colors"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "integer", ["minimum"] = 0, ["maximum"] = 255 }, ["minItems"] = 3, ["maxItems"] = 48, ["description"] = "Flat RGB triplets to reveal, such as [230,180,50]" },
                ["fuzziness"] = Field("integer", "Per-channel color tolerance, 0–200; default 40") }, ["layerId", "colors"], true);
        yield return Tool("editor_trim_layer", "Crop transparent margins from a raster layer and its attached mask, preserving its position and scale in one undo step. Refuses editable text/shapes, effects and independent masks. Does not save or generate.",
            new() { ["layerId"] = Field("string", "Raster layer UUID") }, ["layerId"], true);
        yield return Tool("editor_layer_select", "Select one live layer, reveal its row and target its content. Clears mask/effect targeting; creates no content undo step.",
            new() { ["layerId"] = Field("string", "Layer UUID") }, ["layerId"], true);
        yield return Tool("editor_layer_import", "Import a local PNG (including an image generated with the agent's own tools) as a selected layer in one Undo. Optional x/y/width/height place the full input rectangle before trimming; default is centered at source size. Fully transparent margins are trimmed by default while preserving visible artwork placement and nonzero alpha. No cloud request or editor API key. Uses the current folder, document pixel budget, target checks and creation animation. Does not save.",
            new() { ["path"] = Field("string", "Absolute existing PNG path"), ["name"] = Field("string", "Optional layer name; defaults to the filename"),
                ["x"] = Field("number", "Input rectangle left in document pixels, ±1000000; default centers rectangle"),
                ["y"] = Field("number", "Input rectangle top in document pixels, ±1000000; default centers rectangle"),
                ["width"] = Field("number", "Displayed input width, 1–300000; supply height too. Default source size"),
                ["height"] = Field("number", "Displayed input height, 1–300000; supply width too"),
                ["trim"] = Field("boolean", "Trim fully transparent margins without moving artwork; default true. False retains the full input grid") }, ["path"], true);
        var svgImport = Tool("editor_layer_import_svg", "Draw SVG authored by the model and import it as a selected transparent raster layer in one Undo, without a cloud image request. Supply exactly one of svg code or a local .svg path, plus output width/height. Requires viewBox. Supports paths, basic shapes, gradients, clips, local #id reuse and repeating local patterns (at most 4096 per side, 8847360 pixels); no text, filters, scripts, CSS stylesheets or embedded/external images. Use editor_text for editable text. Transparent margins are trimmed by default while preserving artwork position. Original SVG/vector nodes are not stored in the project. Current folder, pixel budget, stale-target checks and creation animation apply. Does not save.",
            new() { ["svg"] = new JsonObject { ["type"] = "string", ["minLength"] = 1, ["maxLength"] = 131072, ["description"] = "Self-contained SVG XML with viewBox, at most 128 KiB UTF-8; for example <svg viewBox='0 0 100 100'><circle cx='50' cy='50' r='40' fill='#ff8800'/></svg>" },
                ["path"] = Field("string", "Alternative absolute local UTF-8 .svg path, at most 128 KiB; omit svg when using path"),
                ["width"] = new JsonObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 8192, ["description"] = "Rasterized viewport width; width × height must not exceed 16777216 pixels" },
                ["height"] = new JsonObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 8192, ["description"] = "Rasterized viewport height in document pixels" },
                ["x"] = Field("number", "Viewport left in document pixels, ±1000000; default centers viewport"),
                ["y"] = Field("number", "Viewport top in document pixels, ±1000000; default centers viewport"),
                ["trim"] = Field("boolean", "Remove transparent margins without moving visible content, default true; false keeps the authored viewport"),
                ["name"] = Field("string", "Optional layer name, 1–512 characters; default SVG or filename") }, ["width", "height"], true);
        svgImport["inputSchema"]!["oneOf"] = new JsonArray(new JsonObject { ["required"] = new JsonArray("svg"), ["not"] = new JsonObject { ["required"] = new JsonArray("path") } },
            new JsonObject { ["required"] = new JsonArray("path"), ["not"] = new JsonObject { ["required"] = new JsonArray("svg") } });
        yield return svgImport;
        yield return Tool("editor_layer_transform", "Move, resize or rotate a visible layer or folder in one undo step using the editor's normal transform operation. Omitted fields retain their current values. Coordinates are unrotated bounds in document pixels; clockwise rotation is around their center. Linked masks follow.",
            new() { ["layerId"] = Field("string", "Layer UUID"), ["x"] = Field("number", "Left pixel, -1000000 to 1000000"),
                ["y"] = Field("number", "Top pixel, -1000000 to 1000000"), ["width"] = Field("number", "Width, 1 to 300000"),
                ["height"] = Field("number", "Height, 1 to 300000"), ["rotation"] = Field("number", "Clockwise angle in degrees") }, ["layerId"], true);
        yield return Tool("editor_layer_reorder", "Place a layer or folder at the top/bottom of a folder, or immediately above a sibling, in one undo step. Omitted parentId keeps the current parent; null means the root. Refuses cycles.",
            new() { ["layerId"] = Field("string", "Layer UUID"), ["position"] = Choice("top", "bottom", "above"),
                ["parentId"] = new JsonObject { ["type"] = new JsonArray("string", "null"), ["description"] = "Destination folder UUID, or null for root; omit to keep current parent" },
                ["aboveLayerId"] = Field("string", "Required sibling UUID for position=above only") }, ["layerId", "position"], true);
        yield return Tool("editor_layer_duplicate", "Duplicate one layer, including a folder's descendants, and select the copy in one undo step. Preserves editable content and masks. Does not save.",
            new() { ["layerId"] = Field("string", "Layer UUID") }, ["layerId"], true);
        yield return Tool("editor_layer_delete", "Delete a layer and its descendants in one undo step. Refuses surviving clipping/live-mask dependents rather than silently changing their appearance. Does not save.",
            new() { ["layerId"] = Field("string", "Layer UUID") }, ["layerId"], true);
        yield return Tool("editor_layer_rename", "Rename one live layer in one undo step.",
            new() { ["layerId"] = Field("string", "Layer UUID"), ["name"] = Field("string", "Nonempty layer name, at most 512 characters") }, ["layerId", "name"], true);
        yield return Tool("editor_layer_visibility", "Show or hide one live layer in one undo step.",
            new() { ["layerId"] = Field("string", "Layer UUID"), ["visible"] = Field("boolean", "Whether to show the layer") }, ["layerId", "visible"], true);
        yield return Tool("editor_layer_opacity", "Set live layer opacity from 0 to 1 in one undo step.",
            new() { ["layerId"] = Field("string", "Layer UUID"), ["opacity"] = Field("number", "Opacity, 0 to 1") }, ["layerId", "opacity"], true);
        yield return Tool("editor_layer_blend", "Set the blend mode of a live non-folder layer in one undo step.",
            new() { ["layerId"] = Field("string", "Layer UUID"), ["blendMode"] = Choice(Enum.GetValues<LayerBlendMode>().Select(mode => RawEnumText.Resolve<LayerBlendMode>(mode.ToString())).ToArray()) }, ["layerId", "blendMode"], true);
        yield return Tool("editor_select", "Set or combine an undoable geometric/PNG selection, or mode=object for local AI point/box selection. Object uses foregroundPoints/backgroundPoints [x,y] in document pixels, at most 64 total, and/or box={x,y,width,height}; each retry supplies all prompts and reuses image features. Install the optional model in the editor first; MCP never downloads it or uploads images. Black protects; white selects. all/clear replace; feather adds 0–250 pixels. One Undo; native outline renderer.",
            new() { ["mode"] = Choice("rectangle", "ellipse", "polygon", "mask", "object", "feather", "all", "clear"), ["x"] = Field("integer", "Left pixel"), ["y"] = Field("integer", "Top pixel"),
                ["width"] = Field("integer", "Positive width"), ["height"] = Field("integer", "Positive height"), ["combine"] = Choice("replace", "add", "subtract"),
                ["feather"] = Field("integer", "Feather radius, 0–250"), ["path"] = Field("string", "Absolute canvas-sized opaque grayscale PNG for mode=mask"),
                ["foregroundPoints"] = ObjectSelectionPoints("Points to include for mode=object"), ["backgroundPoints"] = ObjectSelectionPoints("Points to exclude for mode=object"),
                ["softEdges"] = Field("boolean", "Object mask soft edges, default true; this is not hair matting"),
                ["box"] = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject { ["x"] = Field("number", "Left"), ["y"] = Field("number", "Top"),
                    ["width"] = Field("number", "Positive width"), ["height"] = Field("number", "Positive height") }, ["required"] = new JsonArray("x", "y", "width", "height"), ["additionalProperties"] = false },
                ["points"] = new JsonObject { ["type"] = "array", ["minItems"] = 3, ["maxItems"] = 4096, ["items"] = new JsonObject { ["type"] = "array", ["minItems"] = 2, ["maxItems"] = 2, ["items"] = new JsonObject { ["type"] = "number" } } } }, ["mode"], true);
        yield return Tool("editor_text", "Create editable text, or update an existing text layer, as one undo step. Creation requires content; layerId targets existing text. Colors are sRGB 0–1. Existing text placement is preserved; use layer_transform to move it.",
            new() { ["layerId"] = Field("string", "Existing text layer UUID; omit to create"), ["content"] = Field("string", "Text, up to 100000 UTF-16 characters"),
                ["fontName"] = Field("string", "Installed font family, up to 200 characters"), ["fontSize"] = Field("number", "Size, 1–2000 pixels"),
                ["x"] = Field("number", "New text origin X"), ["y"] = Field("number", "New text origin Y"), ["alignment"] = Choice("Left", "Center", "Right"),
                ["tracking"] = Field("number", "Tracking, -100–1000"), ["leading"] = Field("number", "Line height, 0 auto or up to 5000"),
                ["boxWidth"] = Field("number", "Fixed text box width, 16–30000"), ["boxHeight"] = Field("number", "Fixed text box height, 16–30000"),
                ["color"] = new JsonObject { ["type"] = "array", ["minItems"] = 3, ["maxItems"] = 3, ["items"] = new JsonObject { ["type"] = "number", ["minimum"] = 0, ["maximum"] = 1 } } }, [], true);
        yield return Tool("editor_adjustment", "Create or edit an adjustment/effect layer in one undo step. Omit layerId and supply kind to create. Creative kinds: Bloom (bloomSettings:{strength:0..5,radius:1..128,threshold:0..1}); ChromaticAberration (chromaticAberrationSettings:{amount:0..100,angle:-180..180}); CameraShake (cameraShakeSettings:{amount:0..100,frequency:0.1..30,rotation:0..10,zoom:1..1.5,seed:uint}); GlitchSlash (glitchSlashSettings:{amount:0..100,sliceCount:2..64,chromaticSplit:0..100,scanlineStrength:0..1,frequency:0.1..60,frameStep:1..12,seed}); MangaShutter (mangaShutterSettings:{progress:0..100,angleDeg:-89..89,barCount:1..12,borderWidth:0..32,barColor,borderColor,scratchStrength:0..1,seed}); RadialErupt (radialEruptSettings:{progress:0..100,centerX:0..1,centerY:0..1,jaggedness:0..0.5,spokes:4..48,feather:0..64,stepCount:0..16,invert:bool,tintColor,seed}); CrossFlash (crossFlashSettings:{strength:0..100,centerX:0..1,centerY:0..1,radius:8..2000,angleDeg:-180..180,rays:0|2|4|6,wash:0..1,color}); ClothWave (clothWaveSettings:{amplitude:0..100,frequencyX:0.2..12,frequencyY:0.2..12,speed:0.1..20,maskStartY:0..1,maskEndY:0..1,verticalRatio:0..1}); ComicFrame (comicFrameSettings:{thickness:0..100,accentThickness:0..24,borderColor,accentColor,diagonalSplit:-45..45}); SpeedLines (speedLinesSettings:{strength:0..100,mode:0|1,density:8..180,innerRadius:0..0.95,sharpness:0.1..1,angleDeg:-180..180,centerX:0..1,centerY:0..1,frameStep:1..12,color,seed}); Halftone (halftoneSettings:{strength:0..100,mode:0|1,dotSize:2..32,angleDeg:-180..180,contrast:0.2..3,inkColor,paperColor}); VhsCrt (vhsCrtSettings:{strength:0..100,scanlineStrength:0..1,colorBleed:0..40,trackingNoise:0..1,curvature:0..0.4,noiseStrength:0..1,seed}); RadialZoomBlur (radialZoomBlurSettings:{strength:0..100,centerX:0..1,centerY:0..1,innerRadius:0..0.8,chromaticShift:0..1,samples:4..24}); InkOutline (inkOutlineSettings:{thickness:0..40,softness:0..1,color,outerOnly:bool}); FilmBurn (filmBurnSettings:{strength:0..100,progress:0..100,colorA,colorB,seed}); PixelSort (pixelSortSettings:{strength:0..100,threshold:0..1,maxLength:4..240,vertical:bool,reverse:bool}); SplitScreen (splitScreenSettings:{thickness:0..40,panels:2|3,angleDeg:-45..45,offset:-0.4..0.4,dividerColor,accentColor}); ParticleSystem (particleSystemSettings:{strength:0..100,preset:0..5(sparks/snow/orbs/stars/rain/embers),count:10..600,emitterX:0..1,emitterY:0..1,spreadX:0..1,spreadY:0..1,speed:0..1200,directionDeg:-180..180,coneDeg:0..360,gravity:-800..800,turbulence:0..200,size:2..64,lifeSeconds:0.2..8,glow:0..1,additive:bool,colorStart,colorEnd,seed}). Use editor_timeline effectAmount to animate. All parameters validated before publication.",
            new() { ["layerId"] = Field("string", "Existing adjustment layer UUID; omit to create"),
                ["kind"] = Choice(Enum.GetValues<AdjustmentKind>().Select(kind => RawEnumText.Resolve<AdjustmentKind>(kind.ToString())).ToArray()),
                ["settings"] = new JsonObject { ["type"] = "object", ["description"] = "Partial LayerAdjustment fields, for example {exposureSettings:{exposure:1,gamma:1}}. kind is supplied separately." } }, [], true);
        yield return Tool("editor_layout", "Group, ungroup, align, distribute or crop as one Undo. layerIds are 1–256 distinct UUIDs; selected folder descendants are not counted twice. Align/distribute use rotated placement bounds without effects, including hidden folder content. Linked masks move; independent masks stay fixed. Ungroup discards the folder's own opacity/blend/mask, like the native command. Crop retains source pixels and shifts guides, masks and selection.",
            new() { ["operation"] = Choice("group", "ungroup", "align", "distribute", "crop"),
                ["layerIds"] = new JsonObject { ["type"] = "array", ["minItems"] = 1, ["maxItems"] = 256, ["uniqueItems"] = true, ["items"] = Field("string", "Layer UUID or earlier batch $alias") },
                ["name"] = Field("string", "Optional new group name, 1–512 characters"),
                ["alignment"] = Choice("left", "center", "right", "top", "middle", "bottom"), ["relativeTo"] = Choice("layers", "canvas"),
                ["axis"] = Choice("horizontal", "vertical"), ["spacing"] = Choice("gaps", "centers"),
                ["x"] = Field("integer", "Crop left, inside the canvas"), ["y"] = Field("integer", "Crop top, inside the canvas"),
                ["width"] = Field("integer", "Positive crop width, inside the canvas"), ["height"] = Field("integer", "Positive crop height, inside the canvas") }, ["operation"], true);
        yield return Tool("editor_batch", "Apply 1–32 local layer/text/adjustment/selection/layout/timeline commands atomically as ONE undo step. Failure publishes nothing and preserves redo. Supports the editor_layer tools except import, plus editor_text, editor_adjustment, editor_layout, geometric editor_select and content-editing editor_timeline operations (settings, clear, clip, keyframe, deleteKeyframe, moveKeyframe, shiftTrack, attachPin, detachPin, constrain, unconstrain). Seek and preview toggles remain standalone. No cloud, save or nested batches. Use as to name an earlier result, then layerId/parentId/aboveLayerId/targetLayerId or layerIds entries='$name'. Returns batchAliases.",
            new() { ["commands"] = new JsonObject { ["type"] = "array", ["minItems"] = 1, ["maxItems"] = 32, ["items"] = new JsonObject { ["type"] = "object",
                ["properties"] = new JsonObject { ["tool"] = Field("string", "Local editing tool name"), ["arguments"] = new JsonObject { ["type"] = "object" }, ["as"] = Field("string", "Optional unique result alias") },
                ["required"] = new JsonArray("tool", "arguments"), ["additionalProperties"] = false } } }, ["commands"], true);
        yield return Tool("editor_ai_prepare", "Prepare a local image edit for an external agent's OWN image-generation tool. No editor API key, login or cloud request. Captures the full composite and frozen selection/expansion mask as temporary PNG files; returns ai.requestId and ai.input with absolute imagePath/maskPath, width/height and mask convention (transparent=edit, opaque=protect). Non-expand needs a nonempty selection. Keep the full canvas layout when generating; return the local result with editor_ai_import, preview, then accept. Inputs are removed on accept/discard/document changes. For a new standalone asset, use editor_layer_import instead.",
            new() { ["operation"] = Choice("remove", "replace", "expand"),
                ["left"] = Field("integer", "Expansion pixels, 0–8192"), ["right"] = Field("integer", "Expansion pixels, 0–8192"),
                ["top"] = Field("integer", "Expansion pixels, 0–8192"), ["bottom"] = Field("integer", "Expansion pixels, 0–8192") }, [], true);
        yield return Tool("editor_ai_import", "Import a local PNG generated by an external agent into its prepared edit, without a cloud request or history mutation. Requires the exact waiting/ready agent requestId. The image represents the FULL ai.input canvas and is resized if necessary; frozen selection/expansion coverage is reapplied locally to protect other pixels. Keeps up to three review candidates. Inspect editor_preview result/original, then editor_ai_accept or editor_ai_cancel. Does not delete the supplied result file or save the project.",
            new() { ["requestId"] = Field("string", "Exact external-agent request ID from editor_ai_prepare/editor_state"),
                ["path"] = Field("string", "Absolute local PNG path; full prepared canvas layout, at most 16 megapixels") }, ["requestId", "path"], true);
        yield return Tool("editor_ai_start", "Start one image-edit request using the editor's saved custom API connection or explicitly selected account. Uploads the canvas, selection and prompt; may incur provider charges. Returns a requestId immediately. Poll editor_state; preview before accepting. Never retries or applies automatically. Agents using their own generation tools should use editor_ai_prepare/editor_ai_import instead.",
            new() { ["operation"] = Choice("remove", "replace", "expand"), ["prompt"] = Field("string", "Requested image edit; required for replace"),
                ["model"] = Choice("gpt-image-2.5-sunburst", "gpt-image-2.5-flare"), ["connection"] = Choice("api", "account"),
                ["resolution"] = Choice("auto"),
                ["preserve"] = Field("string", "Features the model should retain, up to 1000 characters. A semantic request, not a guaranteed identity lock."),
                ["references"] = new JsonObject { ["type"] = "array", ["maxItems"] = 4, ["items"] = new JsonObject { ["type"] = "object",
                    ["properties"] = new JsonObject { ["path"] = Field("string", "Absolute local image path, up to 14 MiB and 16 megapixels; resized to at most 1600 pixels before upload"),
                        ["role"] = Choice("general", "identity", "clothing", "style", "composition") }, ["required"] = new JsonArray("path"), ["additionalProperties"] = false } },
                ["left"] = Field("integer", "Expansion pixels, 0–8192"), ["right"] = Field("integer", "Expansion pixels, 0–8192"),
                ["top"] = Field("integer", "Expansion pixels, 0–8192"), ["bottom"] = Field("integer", "Expansion pixels, 0–8192") }, ["operation", "model"], true, true);
        yield return Tool("editor_ai_accept", "Accept the selected AI candidate as one ordinary layer and one undo step. Requires the exact ready requestId; does not generate or save.",
            new() { ["requestId"] = Field("string", "Ready AI request ID"), ["candidateIndex"] = Field("integer", "Zero-based candidate; default latest") }, ["requestId"], true);
        yield return Tool("editor_ai_cancel", "Cancel local waiting for the matching AI job, or discard its preview. Does not claim to cancel server billing.",
            new() { ["requestId"] = Field("string", "AI request ID"), ["discard"] = Field("boolean", "Also close the preview; default false") }, ["requestId"], true);
        yield return Tool("editor_cinema_flow", "Apply AE Speed-Graph & Match-Cut cinema motion primitives in one undo step without TV-ad white flashes. Actions: speed_graph_flow (layerId, startFrame, endFrame, flowMode: zoom_in|zoom_out|whip_left|whip_right|dolly_rise, intensity, addTransitionBlur); match_cut_zoom (layerId, targetLayerId, cutFrame, halfFrames, zoomIn); match_cut_whip_pan (layerId, targetLayerId, cutFrame, halfFrames, moveLeft); parallax_window (layerId, targetLayerId, startFrame, endFrame, sweepPx, depthRatio); cinema_scope_finish (startFrame, endFrame, letterboxPx, grainAmount, bloomStrength); crimson_eye_glint (eyeX, eyeY, peakFrame, halfFrames, radiusPx); beat_pulse_chain (layerId, beatFrames, pumpScale, tiltDeg).",
            new()
            {
                ["action"] = Choice("speed_graph_flow", "match_cut_zoom", "match_cut_whip_pan", "parallax_window", "cinema_scope_finish", "crimson_eye_glint", "beat_pulse_chain", "star_void_detonation", "foreground_sweep_wipe", "pop_cutout_impact", "silhouette_color_flip", "perspective_sunburst_floor", "slanted_crimson_bars", "crimson_stripe_backdrop", "crimson_silhouette_flood", "title_3d_perspective", "jagged_lightning_split", "dual_laser_eyes"),
                ["text"] = Field("string", "Headline text for title_3d_perspective (e.g. 'THE' or 'BOYS')"),
                ["layerId"] = Field("string", "Primary drawable layer UUID"),
                ["targetLayerId"] = Field("string", "Second layer UUID (incoming layer or foreground window frame)"),
                ["startFrame"] = Field("integer", "Inclusive start frame"),
                ["endFrame"] = Field("integer", "Exclusive end frame"),
                ["cutFrame"] = Field("integer", "Center cut frame for match-cuts"),
                ["peakFrame"] = Field("integer", "Peak frame for eye glint"),
                ["halfFrames"] = Field("integer", "Half-span frames around cut/peak"),
                ["flowMode"] = Choice("zoom_in", "zoom_out", "whip_left", "whip_right", "dolly_rise"),
                ["intensity"] = Field("number", "Flow intensity 0.2..2.0"),
                ["addTransitionBlur"] = Field("boolean", "Add clean 5-frame optical zoom blur at endFrame"),
                ["zoomIn"] = Field("boolean", "True for zoom-in match-cut, false for pull-back"),
                ["moveLeft"] = Field("boolean", "True for leftward whip-pan, false for rightward"),
                ["sweepPx"] = Field("number", "Parallax sweep in pixels"),
                ["depthRatio"] = Field("number", "Foreground-to-background parallax multiplier 1.2..4.0"),
                ["letterboxPx"] = Field("integer", "Top/bottom Cinema Scope bar height in pixels"),
                ["grainAmount"] = Field("number", "35mm film grain amount 0..50"),
                ["bloomStrength"] = Field("number", "Restrained highlight bloom strength 0..2"),
                ["eyeX"] = Field("number", "Normalized eye X 0..1"),
                ["eyeY"] = Field("number", "Normalized eye Y 0..1"),
                ["radiusPx"] = Field("number", "Eye glint radius in pixels 32..420"),
                ["pumpScale"] = Field("number", "Beat micro-pump scale 1.02..1.35"),
                ["tiltDeg"] = Field("number", "Alternating beat Dutch tilt degrees 0..10"),
                ["beatFrames"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "integer" } },
            }, ["action"], true);
        yield return Tool("editor_history", "Undo or redo exactly one operation in the live document. Refuses active drafts and requests.", new() { ["action"] = Choice("undo", "redo") }, ["action"], true);
        yield return Tool("editor_save", "Save the live document using the editor's captured, conflict-checked save flow. Existing projects need no path. A first save requires an absolute new .comp directory path. Does not open a folder picker.",
            new() { ["path"] = Field("string", "Optional new .comp directory; must not overwrite a different existing project") }, [], true);
        yield return Tool("editor_open", "Open a saved .comp in the editor using normal project ownership. Refuses an unsaved current document or active draft; save it first.", new() { ["path"] = Field("string", "Absolute .comp directory") }, ["path"], true);
        yield return Tool("editor_export", "Export the live committed canvas or an isolated raster layer to a new PNG in an existing folder. With sourcePixels and layerId, export the complete stored source raster at its native dimensions. Does not save the project.",
            new() { ["path"] = Field("string", "Absolute new .png file"), ["layerId"] = Field("string", "Raster layer UUID. Required with sourcePixels."),
                ["sourcePixels"] = Field("boolean", "Write native source pixels without canvas clipping, transforms, masks, or timeline effects.") }, ["path"], true);
    }

    private static JsonObject ObjectSelectionPoints(string description) => new()
    {
        ["type"] = "array", ["description"] = description, ["maxItems"] = 64,
        ["items"] = new JsonObject { ["type"] = "array", ["minItems"] = 2, ["maxItems"] = 2, ["items"] = new JsonObject { ["type"] = "number" } },
    };

    private static async Task<JsonObject> CallEditorAsync(string name, JsonObject arguments)
    {
        if (!EditorTools().Any(tool => tool["name"]!.GetValue<string>() == name)) throw new ArgumentException($"Unknown editor tool '{name}'.");
        if (name == "editor_list")
        {
            var editors = new JsonArray();
            foreach (var process in Process.GetProcessesByName("Compositor.App"))
            {
                using (process) editors.Add(new JsonObject { ["appPid"] = process.Id, ["title"] = process.MainWindowTitle });
            }
            return TextResult(new JsonObject { ["editors"] = editors }.ToJsonString());
        }
        int pid;
        if (arguments["appPid"] is { } target) pid = target.GetValue<int>();
        else
        {
            var editors = Process.GetProcessesByName("Compositor.App");
            try
            {
                if (editors.Length != 1) return TextResult("Call editor_list and supply appPid: exactly one running editor is required for automatic selection.", true);
                pid = editors[0].Id;
            }
            finally { foreach (var editor in editors) editor.Dispose(); }
        }
        if (pid <= 0) throw new ArgumentException("appPid must be positive.");
        try
        {
            bool mediaImport = name == "editor_motion_track" || name == "editor_python_layer" || name == "editor_media" && arguments["operation"]?.GetValue<string>() == "import" || name is "editor_library" or "editor_puppet" or "editor_shot";
            using var timeout = new CancellationTokenSource(mediaImport ? TimeSpan.FromMinutes(5) : TimeSpan.FromSeconds(30));
            using var pipe = new NamedPipeClientStream(".", $"Compositor.Editor.{pid}", PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(2000, timeout.Token);
            using var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
            using var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
            await writer.WriteLineAsync(new JsonObject { ["tool"] = name, ["arguments"] = arguments.DeepClone() }.ToJsonString().AsMemory(), timeout.Token);
            string response = await reader.ReadLineAsync(timeout.Token) ?? throw new IOException("Editor closed the connection.");
            return JsonNode.Parse(response) as JsonObject ?? throw new IOException("Editor returned an invalid result.");
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException or UnauthorizedAccessException)
        {
            return TextResult("The editor connection failed or timed out. Start the current Compositor build and call editor_state to check the outcome before retrying a mutation. " + ex.GetType().Name, true);
        }
    }
}
