using Compositor.Core;
using Compositor.Media;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Compositor.Mcp;

public static partial class Program
{
    private static JsonObject ComposeSceneTool()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };
        return new()
        {
            ["name"] = "compose_scene",
            ["description"] = "Create a new editable .comp offline from bottom-to-top local MP4 clips, Python bundles, PNGs and native text. Never executes Python. Use editor_export_video_hq on the returned projectPath.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object", ["additionalProperties"] = false,
                ["required"] = new JsonArray("projectPath", "width", "height", "fps", "frames", "layers"),
                ["properties"] = new JsonObject
                {
                    ["projectPath"] = Field("string", "New absolute local .comp directory. Existing paths refused."),
                    ["width"] = Field("integer", "Canvas width 1..4096."),
                    ["height"] = Field("integer", "Canvas height 1..4096."),
                    ["frames"] = Field("integer", "Timeline duration in frames."),
                    ["fps"] = Field("integer", "Frames per second, 1..120."),
                    ["background"] = Field("string", "Six RGB hex digits, default FFFFFF."),
                    ["layers"] = new JsonObject { ["type"]="array", ["minItems"]=1, ["maxItems"]=64,
                        ["items"]=new JsonObject { ["type"]="object", ["additionalProperties"]=false, ["required"]=new JsonArray("name"),
                            ["properties"]=new JsonObject {
                                ["name"]=Field("string","Layer name."),
                                ["bundle"]=Field("string","Absolute local vetra_render bundle directory. Supply exactly one of bundle, video, png, text."),
                                ["video"]=Field("string","Absolute local MP4 path. Embedded from frame zero. Supply a clip that fits the timeline. Requires FFmpeg and FFprobe."),
                                ["cuts"]=new JsonObject { ["type"]="array", ["items"]=Field("integer","Global frame of a video shot boundary, strictly increasing inside the clip."), ["maxItems"]=63 },
                                ["png"]=Field("string","Absolute local PNG file."),
                                ["text"]=Field("object","New editor_text fields including content, fontName, fontSize, color [r,g,b] in 0..1."),
                                ["start"]=Field("integer","Inclusive first frame, default 0."),
                                ["end"]=Field("integer","Exclusive end. Defaults to bundle length or timeline end."),
                                ["center"]=Field("array","[x,y] canvas pixels. Defaults to canvas center."),
                                ["size"]=Field("array","[width,height] display pixels. Defaults to source size."),
                                ["keys"]=new JsonObject { ["type"]="array", ["items"]=Field("object","Global frame, values (editor_timeline properties), optional interpolation linear, smooth or hold.") }
                            } } }
                }
            },
            ["annotations"] = new JsonObject { ["readOnlyHint"]=false, ["destructiveHint"]=false, ["openWorldHint"]=false, ["idempotentHint"]=false }
        };
    }

    private static async Task<JsonObject> ComposeSceneAsync(JsonObject args)
    {
        static string Local(JsonNode? node)
        {
            var path = node?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || path.StartsWith(@"\\") || path.StartsWith("//"))
                throw new ArgumentException("Supply an absolute local path.");
            return Path.GetFullPath(path);
        }
        int Required(string key) => args[key]?.GetValue<int>() ?? throw new ArgumentException($"Missing {key}.");
        string path = Local(args["projectPath"]);
        if (!path.EndsWith(".comp", StringComparison.OrdinalIgnoreCase) || Path.Exists(path))
            throw new ArgumentException("Choose a new .comp directory.");
        int w = Required("width"), h = Required("height"), fps = Required("fps"), frames = Required("frames");
        if (w is < 1 or > 4096 || h is < 1 or > 4096 || fps is < 1 or > 120 || frames is < 1 or > ProjectTimeline.MaxFrames
            || args["layers"] is not JsonArray { Count: > 0 and <= 64 } layers)
            throw new ArgumentException("Invalid canvas, clock or layer count.");
        string color = args["background"]?.GetValue<string>() ?? "FFFFFF";
        if (color.Length != 6 || !color.All(Uri.IsHexDigit)) throw new ArgumentException("Expected six RGB hex digits.");
        var rgb = Convert.FromHexString(color);
        var doc = EditorDocument.Create(w, h);
        doc.FillPixels(doc.Snapshot.Manifest.Layers[0].Id, rgb[0], rgb[1], rgb[2]);
        doc.SetAnimationSettings(frames, fps, false);
        var receipt = new JsonArray();
        int extraShots = 0;
        // Publish the entire package at once. Move refuses a destination created concurrently.
        string stage = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            foreach (var entry in layers)
            {
                var item = entry?.AsObject() ?? throw new ArgumentException("Missing layer.");
                var name = item["name"]?.GetValue<string>();
                if (string.IsNullOrWhiteSpace(name) || new[] { "png", "text", "video", "bundle" }.Count(k => item[k] != null) != 1)
                    throw new ArgumentException("Each named layer needs exactly one png, text, video or bundle.");
                int start = item["start"]?.GetValue<int>() ?? 0;
                int end = item["end"]?.GetValue<int>() ?? frames;
                if (start < 0 || start >= end || end > frames) throw new ArgumentException($"{name}: invalid frame range.");
                ProjectLayerRecord layer;
                if (item["bundle"] != null)
                {
                    var bundle = PythonLayer.ReadBundle(Local(item["bundle"]));
                    int last = start + (bundle.Count*fps+bundle.Fps-1)/bundle.Fps;
                    if (item["end"] == null) end = last;
                    if (last > frames || end > last) throw new ArgumentException($"{name}: bundle timing exceeds clip or timeline.");
                    layer = doc.PutPythonLayer(bundle, null, name, start) ?? throw new ArgumentException($"{name}: check the 256 MiB project cache budget.");
                }
                else if (item["video"] != null)
                {
                    string source = Local(item["video"]);
                    if (!string.Equals(Path.GetExtension(source), ".mp4", StringComparison.OrdinalIgnoreCase) || !File.Exists(source))
                        throw new ArgumentException($"{name}: expected a local MP4 file.");
                    var clip = await FfmpegMedia.ImportAsync(FfmpegTools.Find(), source,
                        Path.Combine(stage, "media"), CancellationToken.None);
                    if (!clip.Asset.HasVideo) throw new ArgumentException($"{name}: no video stream.");
                    decimal duration = clip.Asset.DurationTicks * (decimal)fps / TimeSpan.TicksPerSecond;
                    int available = Math.Max(1, (int)decimal.Floor(duration + 12m * fps / TimeSpan.TicksPerSecond));
                    if (item["end"] == null) end = start + available;
                    if (end > frames || end - start > available)
                        throw new ArgumentException($"{name}: requested interval exceeds source or timeline.");
                    // FFprobe reports seconds to microsecond precision. Recover an integral
                    // frame boundary lost to decimal truncation (e.g. 10 frames at 30 fps).
                    long boundary = (long)decimal.Ceiling(available * (decimal)TimeSpan.TicksPerSecond / fps);
                    var asset = boundary > clip.Asset.DurationTicks && boundary - clip.Asset.DurationTicks <= 12
                        ? clip.Asset with { DurationTicks = boundary } : clip.Asset;
                    layer = doc.ImportMedia(asset, clip.Path, clip.Poster, start)
                        ?? throw new ArgumentException($"{name}: media import failed.");
                    doc.RenameLayer(layer.Id, name);
                }
                else if (item["png"] != null)
                    layer = doc.ImportImage(await DecodePngFileAsync(Local(item["png"])), name);
                else
                {
                    var text = item["text"]!.AsObject();
                    if (text["layerId"] != null || text["x"] != null || text["y"] != null)
                        throw new ArgumentException($"{name}: use center to place new text.");
                    var id = EditorAutomation.Apply(doc, "editor_text", text);
                    layer = doc.Snapshot.Manifest.Layers.Single(l => l.Id == id);
                    doc.RenameLayer(layer.Id, name);
                }
                var center = item["center"]?.Deserialize<PointD>(ManifestJson.Options) ?? new PointD(w/2d,h/2d);
                var size = item["size"]?.Deserialize<SizeD>(ManifestJson.Options) ?? layer.Transform.Size;
                layer.Transform.Size = size;
                layer.Transform.Origin = new(center.X-size.Width/2,center.Y-size.Height/2);
                if (!layer.Transform.IsValid || !doc.SetAnimationClip(layer.Id, start, end))
                    throw new ArgumentException($"{name}: invalid placement or clip.");
                if (item["keys"] is not (null or JsonArray)) throw new ArgumentException($"{name}: expected an array of keys.");
                if (item["keys"] is JsonArray keys)
                {
                    foreach (var key in keys)
                    {
                        int frame = key?["frame"]?.GetValue<int>() ?? -1;
                        if (frame < start || frame >= end || key!["values"] is not JsonObject values)
                            throw new ArgumentException($"{name}: key outside clip or missing values at frame {frame}.");
                        var props = new Dictionary<AnimationProperty, double>();
                        foreach (var pair in values)
                        {
                            if (!Enum.TryParse<AnimationProperty>(pair.Key, true, out var prop) || !Enum.IsDefined(prop) || pair.Value == null)
                                throw new ArgumentException($"{name}: invalid channel {pair.Key}.");
                            props.Add(prop, pair.Value.GetValue<double>());
                        }
                        if (!doc.SetAnimationKeys(layer.Id, frame, props, key["interpolation"]?.GetValue<string>() ?? "linear"))
                            throw new ArgumentException($"{name}: invalid key at frame {frame}.");
                    }
                }
                if (item["cuts"] != null)
                {
                    if (item["video"] == null || item["cuts"] is not JsonArray cuts || cuts.Count + layers.Count + extraShots > 64)
                        throw new ArgumentException($"{name}: cuts require video and at most 64 total layers including splits.");
                    int part = 1;
                    foreach (var cut in cuts)
                    {
                        int frame = cut?.GetValue<int>() ?? -1;
                        if (frame <= start || frame >= end)
                            throw new ArgumentException($"{name}: cuts must increase strictly inside the clip.");
                        var next = doc.SplitMediaClip(layer.Id, frame)
                            ?? throw new ArgumentException($"{name}: cannot split video at frame {frame}.");
                        receipt.Add(new JsonObject { ["name"]=layer.Name, ["layerId"]=layer.Id.ToString(), ["start"]=start, ["end"]=frame });
                        doc.RenameLayer(next.Id, $"{name} {++part:00}");
                        layer = next;
                        start = frame;
                        extraShots++;
                    }
                }
                receipt.Add(new JsonObject { ["name"]=layer.Name, ["layerId"]=layer.Id.ToString(), ["start"]=start, ["end"]=end });
            }
            if (doc.Snapshot.Manifest.Timeline?.DurationFrames != frames && !doc.SetAnimationSettings(frames, fps, false))
                throw new ArgumentException("Could not fit imported media to the timeline.");
            ProjectValidator.Validate(doc.Snapshot.Manifest);
            await ProjectStore.SaveAsync(doc.Snapshot, stage);
            Directory.Move(stage, path);
        }
        finally
        {
            if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true);
        }
        var payload = new JsonObject { ["projectPath"]=path, ["layers"]=receipt };
        var result = TextResult(payload.ToJsonString());
        result["structuredContent"] = payload;
        return result;
    }
}
