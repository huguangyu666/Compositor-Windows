using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>Read-only structured state for external agents and review loops.</summary>
public static partial class EditorTools
{
    public const string ProjectStateToolName = "editor_project_state";

    public static IEnumerable<JsonObject> ProjectStateTools()
    {
        yield return new JsonObject
        {
            ["name"] = ProjectStateToolName,
            ["description"] = "Return structured state for a saved .comp project without a running editor. "
                + "Includes canvas bounds, format version, timeline FPS/duration, every layer and track, global clip ranges, video/audio source ranges, transforms, text content and typography, adjustment kinds, keyframes, media asset hashes, package revision and the most recent candidate review.json. Read-only and local.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["projectPath"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["description"] = "Absolute saved .comp folder containing manifest.json.",
                    },
                },
                ["required"] = new JsonArray("projectPath"),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = true, ["destructiveHint"] = false, ["idempotentHint"] = true, ["openWorldHint"] = false,
            },
        };
    }

    public static bool IsProjectStateTool(string name) =>
        string.Equals(name, ProjectStateToolName, StringComparison.Ordinal);

    public static async Task<JsonObject> CallProjectStateAsync(JsonObject arguments)
    {
        string projectPath = ReadProjectStateString(arguments, "projectPath")
            ?? throw new ArgumentException("projectPath is required.");
        if (!Path.IsPathFullyQualified(projectPath)) throw new ArgumentException("projectPath must be absolute.");
        projectPath = Path.GetFullPath(projectPath);
        if (!ProjectStore.IsProjectDirectory(projectPath))
            throw new ArgumentException($"No Compositor project exists at {projectPath}.");
        var snapshot = await ProjectStore.LoadAsync(projectPath);
        var manifest = snapshot.Manifest;
        var tracksByLayer = manifest.Timeline?.Tracks.ToDictionary(track => track.LayerId) ?? [];
        var mediaById = manifest.Media?.ToDictionary(asset => asset.Id) ?? [];
        var mediaHashes = new Dictionary<Guid, string?>();
        foreach (var asset in manifest.Media ?? [])
        {
            snapshot.MediaFiles.TryGetValue(asset.Id, out string? path);
            mediaHashes[asset.Id] = path is null ? null : await HashProjectFileAsync(path, CancellationToken.None);
        }

        var layers = new JsonArray();
        for (int order = 0; order < manifest.Layers.Count; order++)
        {
            var layer = manifest.Layers[order];
            tracksByLayer.TryGetValue(layer.Id, out var track);
            layers.Add(LayerState(layer, order, track, mediaById));
        }

        var timelineTracks = new JsonArray();
        foreach (var track in manifest.Timeline?.Tracks ?? [])
        {
            var layer = manifest.Layers.FirstOrDefault(candidate => candidate.Id == track.LayerId);
            timelineTracks.Add(TrackState(
                track,
                layer,
                layer is null ? -1 : manifest.Layers.IndexOf(layer),
                mediaById,
                mediaHashes,
                manifest.Timeline!.FramesPerSecond));
        }

        var media = new JsonArray();
        foreach (var asset in manifest.Media ?? [])
        {
            snapshot.MediaFiles.TryGetValue(asset.Id, out string? path);
            media.Add(new JsonObject
            {
                ["id"] = asset.Id.ToString(),
                ["name"] = asset.Name,
                ["extension"] = asset.Extension,
                ["hasVideo"] = asset.HasVideo,
                ["hasAudio"] = asset.HasAudio,
                ["width"] = asset.Width,
                ["height"] = asset.Height,
                ["frameRateNumerator"] = asset.FrameRateNumerator,
                ["frameRateDenominator"] = asset.FrameRateDenominator,
                ["frameRate"] = asset.FrameRateDenominator == 0 ? 0 : asset.FrameRateNumerator / (double)asset.FrameRateDenominator,
                ["durationTicks"] = asset.DurationTicks,
                ["durationSeconds"] = asset.DurationTicks / (double)TimeSpan.TicksPerSecond,
                ["relativePath"] = path is null ? null : Path.GetRelativePath(projectPath, path).Replace('\\', '/'),
                ["sha256"] = mediaHashes.GetValueOrDefault(asset.Id),
            });
        }

        var timeline = manifest.Timeline;
        var payload = new JsonObject
        {
            ["tool"] = ProjectStateToolName,
            ["schemaVersion"] = 1,
            ["projectPath"] = projectPath,
            ["readOnly"] = true,
            ["revision"] = Convert.ToHexString(ProjectStore.ComputeDigest(projectPath)).ToLowerInvariant(),
            ["manifestSha256"] = await HashProjectFileAsync(
                Path.Combine(projectPath, ProjectStore.ManifestFileName), CancellationToken.None),
            ["format"] = manifest.Format,
            ["formatVersion"] = manifest.Version,
            ["documentId"] = manifest.DocumentId.ToString(),
            ["colorSpace"] = manifest.ColorSpace,
            ["resolutionPpi"] = manifest.Resolution ?? 72,
            ["canvas"] = new JsonObject
            {
                ["x"] = 0, ["y"] = 0, ["width"] = manifest.Width, ["height"] = manifest.Height,
                ["right"] = manifest.Width, ["bottom"] = manifest.Height,
            },
            ["summary"] = new JsonObject
            {
                ["layerCount"] = manifest.Layers.Count,
                ["textLayerCount"] = manifest.Layers.Count(layer => layer.Text is not null),
                ["videoClipCount"] = timeline?.Tracks.Count(track => track.Media is { AudioOnly: false }) ?? 0,
                ["audioClipCount"] = timeline?.Tracks.Count(track => track.Media is not null) ?? 0,
                ["mediaAssetCount"] = manifest.Media?.Count ?? 0,
                ["hasTimeline"] = timeline is not null,
            },
            ["layers"] = layers,
            ["timeline"] = timeline is null ? null : new JsonObject
            {
                ["durationFrames"] = timeline.DurationFrames,
                ["framesPerSecond"] = timeline.FramesPerSecond,
                ["loop"] = timeline.Loop,
                ["tracks"] = timelineTracks,
            },
            ["media"] = media,
            ["latestReview"] = await LatestReviewAsync(projectPath),
        };
        return new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = payload.ToJsonString() }),
            ["structuredContent"] = payload.DeepClone(),
        };
    }

    private static JsonObject LayerState(
        ProjectLayerRecord layer,
        int order,
        LayerAnimationTrack? track,
        IReadOnlyDictionary<Guid, ProjectMediaAsset> media)
    {
        string kind = layer.IsGroupOrFalse ? "group"
            : layer.Adjustment is not null ? "adjustment"
            : layer.Text is not null ? "text"
            : layer.WebScene is not null ? "webScene"
            : track?.Media?.AudioOnly == true ? "audio"
            : track?.Media is not null ? "video"
            : layer.ImageFile is not null ? "image" : "blank";
        var result = new JsonObject
        {
            ["id"] = layer.Id.ToString(),
            ["name"] = layer.Name,
            ["kind"] = kind,
            ["order"] = order,
            ["visible"] = layer.IsVisible,
            ["opacity"] = layer.OpacityOrOne,
            ["blendMode"] = RawEnumText.Resolve<LayerBlendMode>((layer.BlendMode ?? LayerBlendMode.Normal).ToString()),
            ["parentId"] = layer.ParentId?.ToString(),
            ["imageFile"] = layer.ImageFile,
            ["maskFile"] = layer.MaskFile,
            ["maskEnabled"] = layer.MaskEnabled ?? layer.MaskFile is not null,
            ["transform"] = new JsonObject
            {
                ["x"] = layer.Transform.Origin.X,
                ["y"] = layer.Transform.Origin.Y,
                ["width"] = layer.Transform.Size.Width,
                ["height"] = layer.Transform.Size.Height,
                ["rotation"] = layer.Transform.Rotation,
                ["flipX"] = layer.Transform.FlipX,
                ["flipY"] = layer.Transform.FlipY,
                ["sampling"] = RawEnumText.Resolve<LayerSampling>(layer.Transform.Sampling.ToString()),
                ["centerX"] = layer.Transform.Center.X,
                ["centerY"] = layer.Transform.Center.Y,
            },
        };
        if (layer.Text is { } text)
        {
            result["text"] = new JsonObject
            {
                ["content"] = text.Content,
                ["fontName"] = text.FontName,
                ["fontSize"] = text.FontSize,
                ["color"] = new JsonArray(
                    JsonValue.Create(text.Red), JsonValue.Create(text.Green), JsonValue.Create(text.Blue)),
                ["alignment"] = RawEnumText.Resolve<TextAlignment>(text.Alignment.ToString()),
                ["tracking"] = text.Tracking,
                ["leading"] = text.Leading,
                ["lineHeight"] = text.LineHeight,
                ["boxSize"] = text.BoxSize is null ? null : new JsonObject
                {
                    ["width"] = text.BoxSize.Width,
                    ["height"] = text.BoxSize.Height,
                },
            };
        }
        if (layer.Adjustment is { } adjustment)
            result["adjustment"] = new JsonObject
            {
                ["kind"] = RawEnumText.Resolve<AdjustmentKind>(adjustment.Kind.ToString()),
                ["settings"] = JsonSerializer.SerializeToNode(adjustment, ReviewJsonOptions),
            };
        if (layer.WebScene is { } web)
            result["webScene"] = new JsonObject { ["width"] = web.Width, ["height"] = web.Height };
        if (track is not null)
        {
            result["clip"] = new JsonObject { ["inFrame"] = track.InFrame, ["outFrame"] = track.OutFrame };
            result["keyframes"] = Keyframes(track);
            if (track.Media is { } clip && media.TryGetValue(clip.AssetId, out var asset))
                result["media"] = new JsonObject
                {
                    ["assetId"] = asset.Id.ToString(),
                    ["name"] = asset.Name,
                    ["audioOnly"] = clip.AudioOnly,
                    ["hasVideo"] = asset.HasVideo,
                    ["hasAudio"] = asset.HasAudio,
                };
        }
        return result;
    }

    private static JsonObject TrackState(
        LayerAnimationTrack track,
        ProjectLayerRecord? layer,
        int order,
        IReadOnlyDictionary<Guid, ProjectMediaAsset> media,
        IReadOnlyDictionary<Guid, string?> mediaHashes,
        int framesPerSecond)
    {
        var result = new JsonObject
        {
            ["layerId"] = track.LayerId.ToString(),
            ["layerName"] = layer?.Name,
            ["order"] = order,
            ["inFrame"] = track.InFrame,
            ["outFrame"] = track.OutFrame,
            ["globalStartSeconds"] = track.InFrame / (double)framesPerSecond,
            ["globalEndSeconds"] = track.OutFrame / (double)framesPerSecond,
            ["keyframes"] = Keyframes(track),
            ["hasMesh"] = track.Mesh is not null,
            ["hasMotionEffects"] = track.MotionEffects is not null,
            ["hasConstraint"] = track.Constraint is not null,
            ["hasPinAttachment"] = track.PinAttachment is not null,
        };
        if (track.Media is { } clip && media.TryGetValue(clip.AssetId, out var asset))
        {
            long sourceEnd = clip.SourceTicksAt(track, track.OutFrame, framesPerSecond);
            result["media"] = new JsonObject
            {
                ["assetId"] = asset.Id.ToString(),
                ["name"] = asset.Name,
                ["audioOnly"] = clip.AudioOnly,
                ["hasVideo"] = asset.HasVideo,
                ["hasAudio"] = asset.HasAudio,
                ["sourceInTicks"] = clip.SourceInTicks,
                ["sourceOutTicks"] = sourceEnd,
                ["sourceStartSeconds"] = clip.SourceInTicks / (double)TimeSpan.TicksPerSecond,
                ["sourceEndSeconds"] = sourceEnd / (double)TimeSpan.TicksPerSecond,
                ["sourceDurationSeconds"] = asset.DurationTicks / (double)TimeSpan.TicksPerSecond,
                ["speed"] = clip.Speed,
                ["volume"] = clip.Volume,
                ["muted"] = clip.Muted,
                ["fadeInFrames"] = clip.FadeInFrames,
                ["fadeOutFrames"] = clip.FadeOutFrames,
                ["sha256"] = mediaHashes.GetValueOrDefault(asset.Id),
            };
        }
        return result;
    }

    private static JsonObject Keyframes(LayerAnimationTrack track)
    {
        var result = new JsonObject();
        foreach (var property in Enum.GetValues<AnimationProperty>())
        {
            var keys = track.Keys(property);
            if (keys.Count == 0) continue;
            result[JsonNamingPolicy.CamelCase.ConvertName(property.ToString())] = new JsonArray(
                keys.Select(key => (JsonNode?)new JsonObject
                {
                    ["frame"] = key.Frame,
                    ["value"] = key.Value,
                    ["interpolation"] = key.Interpolation,
                }).ToArray());
        }
        return result;
    }

    private static async Task<JsonNode?> LatestReviewAsync(string projectPath)
    {
        string root = ProjectVersionLibrary.VersionsRoot(projectPath);
        if (!Directory.Exists(root)) return null;
        foreach (string directory in Directory.EnumerateDirectories(root)
                     .Where(path => int.TryParse(Path.GetFileName(path), out _))
                     .OrderByDescending(path => int.Parse(Path.GetFileName(path))))
        {
            string reviewPath = Path.Combine(directory, ProjectVersionLibrary.ReviewFileName);
            if (!File.Exists(reviewPath)) continue;
            try
            {
                return new JsonObject
                {
                    ["versionId"] = Path.GetFileName(directory),
                    ["versionPath"] = directory,
                    ["reviewPath"] = reviewPath,
                    ["review"] = JsonNode.Parse(await File.ReadAllTextAsync(reviewPath)),
                };
            }
            catch (JsonException) { }
        }
        return null;
    }

    private static string? ReadProjectStateString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text))
            return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        throw new ArgumentException($"'{name}' must be a nonempty string.");
    }

    private static async Task<string?> HashProjectFileAsync(string path, CancellationToken cancellation)
    {
        if (!File.Exists(path)) return null;
        await using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read, 131072,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        byte[] hash = await SHA256.HashDataAsync(stream, cancellation);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
