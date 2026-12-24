using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Compositor.Core;
using Compositor.Media;

namespace Compositor.Mcp;

/// <summary>Atomically replaces one video range in a saved project and embeds the new media.</summary>
public static partial class EditorTools
{
    public const string ReplaceRangeToolName = "editor_replace_range";

    public static IEnumerable<JsonObject> ReplaceRangeTools()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };
        yield return new JsonObject
        {
            ["name"] = ReplaceRangeToolName,
            ["description"] = "Replace a timeline video range in a saved .comp project without a running editor. "
                + "Imports and embeds the replacement video, preserves the original clip layer name and base transform, splits the original clip when the range is internal, "
                + "keeps all content outside the range intact, validates before an atomic manifest save, and returns before/after media SHA-256 hashes plus the new package revision. "
                + "No upload; local FFmpeg/FFprobe are required.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["projectPath"] = Field("string", "Absolute saved .comp folder containing manifest.json."),
                    ["startFrame"] = Field("integer", "Inclusive first timeline frame to replace."),
                    ["endFrame"] = Field("integer", "Exclusive last timeline frame to replace."),
                    ["videoPath"] = Field("string", "Absolute local video file to embed as the replacement."),
                    ["sourceStartFrame"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 0, ["default"] = 0,
                        ["description"] = "Zero-based source frame in the replacement video used at startFrame.",
                    },
                    ["targetLayerId"] = Field("string", "Optional video layer UUID when more than one clip covers the range."),
                },
                ["required"] = new JsonArray("projectPath", "startFrame", "endFrame", "videoPath"),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = false, ["destructiveHint"] = true, ["idempotentHint"] = false, ["openWorldHint"] = false,
            },
        };
    }

    public static bool IsReplaceRangeTool(string name) =>
        string.Equals(name, ReplaceRangeToolName, StringComparison.Ordinal);

    public static async Task<JsonObject> CallReplaceRangeAsync(JsonObject arguments)
    {
        string projectPath = ReadReplaceRangeString(arguments, "projectPath")
            ?? throw new ArgumentException("projectPath is required.");
        string videoPath = ReadReplaceRangeString(arguments, "videoPath")
            ?? throw new ArgumentException("videoPath is required.");
        if (!Path.IsPathFullyQualified(projectPath)) throw new ArgumentException("projectPath must be absolute.");
        if (!Path.IsPathFullyQualified(videoPath)) throw new ArgumentException("videoPath must be absolute.");
        projectPath = Path.GetFullPath(projectPath);
        videoPath = Path.GetFullPath(videoPath);
        if (!ProjectStore.IsProjectDirectory(projectPath))
            throw new ArgumentException($"No Compositor project exists at {projectPath}.");
        if (!File.Exists(videoPath))
            throw new ArgumentException($"No replacement video exists at {videoPath}.");
        int startFrame = ReadReplaceRangeInteger(arguments, "startFrame")
            ?? throw new ArgumentException("startFrame is required.");
        int endFrame = ReadReplaceRangeInteger(arguments, "endFrame")
            ?? throw new ArgumentException("endFrame is required.");
        int sourceStartFrame = ReadReplaceRangeInteger(arguments, "sourceStartFrame") ?? 0;
        Guid? targetLayerId = null;
        if (ReadReplaceRangeString(arguments, "targetLayerId") is { } targetText)
        {
            if (!Guid.TryParse(targetText, out var parsed)) throw new ArgumentException("targetLayerId must be a UUID.");
            targetLayerId = parsed;
        }

        var snapshot = await ProjectStore.LoadAsync(projectPath);
        byte[] beforeDigest = ProjectStore.ComputeDigest(projectPath);
        string projectParent = Path.GetDirectoryName(projectPath)
            ?? throw new ArgumentException("The project path has no parent folder.");
        string staging = Path.Combine(
            projectParent,
            "." + Path.GetFileName(projectPath) + ".replace-" + Guid.NewGuid().ToString("N"));
        try
        {
            var tools = FfmpegTools.Find();
            var imported = await FfmpegMedia.ImportAsync(tools, videoPath, staging, CancellationToken.None);
            if (!imported.Asset.HasVideo)
                throw new ArgumentException("The replacement video has no video stream.");
            var replacement = ProjectRangeReplacementLibrary.ReplaceVideoRange(
                snapshot, imported.Asset, imported.Path, imported.Poster,
                startFrame, endFrame, sourceStartFrame, targetLayerId);
            string? beforeMediaHash = snapshot.MediaFiles.TryGetValue(replacement.ReplacedAssetId, out string? oldMedia)
                ? await HashFileAsync(oldMedia, CancellationToken.None)
                : null;
            string stagedMediaHash = await HashFileAsync(imported.Path, CancellationToken.None)
                ?? throw new IOException("The imported replacement media is unavailable.");
            string beforeRevision = Convert.ToHexString(beforeDigest).ToLowerInvariant();
            ProjectVersionEntry rollbackVersion;
            try
            {
                rollbackVersion = await ProjectVersionLibrary.CreateVersionAsync(
                    projectPath,
                    new JsonObject
                    {
                        ["kind"] = "pre-replace",
                        ["label"] = "Before replace range",
                        ["operation"] = ReplaceRangeToolName,
                        ["sourceRevision"] = beforeRevision,
                        ["reviewSkipped"] = "Recovery snapshot created by editor_replace_range.",
                        ["previewSkipped"] = "Recovery snapshot created by editor_replace_range.",
                    });
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw new IOException("Could not create a rollback version before replacing the range.", ex);
            }

            var unchanged = new HashSet<string>();
            string? rewrittenPoster = snapshot.Manifest.Layers
                .FirstOrDefault(layer => layer.Id == replacement.ReplacementLayerId)?.ImageFile;
            foreach (var layer in snapshot.Manifest.Layers)
            {
                if (layer.ImageFile is { } imageFile && imageFile != rewrittenPoster) unchanged.Add(imageFile);
                if (layer.MaskFile is { } maskFile) unchanged.Add(maskFile);
            }

            try
            {
                await ProjectStore.SaveAsync(
                    replacement.Snapshot, projectPath, unchanged, CancellationToken.None, beforeDigest);
            }
            catch
            {
                TryDelete(Path.Combine(projectPath, "media", imported.Asset.FileName));
                throw;
            }

            foreach (var removed in replacement.RemovedAssetIds)
            {
                if (snapshot.MediaFiles.TryGetValue(removed, out string? oldPath)
                    && IsInside(projectPath, oldPath))
                    TryDelete(oldPath);
            }
            string finalMedia = Path.Combine(projectPath, "media", imported.Asset.FileName);
            string finalMediaHash = await HashFileAsync(finalMedia, CancellationToken.None) ?? stagedMediaHash;
            byte[] afterDigest = ProjectStore.ComputeDigest(projectPath);
            var payload = new JsonObject
            {
                ["tool"] = ReplaceRangeToolName,
                ["operation"] = "replace_range",
                ["projectPath"] = projectPath,
                ["startFrame"] = startFrame,
                ["endFrame"] = endFrame,
                ["sourceStartFrame"] = sourceStartFrame,
                ["replacementLayerId"] = replacement.ReplacementLayerId.ToString(),
                ["newAssetId"] = replacement.NewAssetId.ToString(),
                ["replacedAssetId"] = replacement.ReplacedAssetId.ToString(),
                ["addedLayerIds"] = new JsonArray(replacement.AddedLayerIds.Select(id => (JsonNode?)JsonValue.Create(id.ToString())).ToArray()),
                ["removedAssetIds"] = new JsonArray(replacement.RemovedAssetIds.Select(id => (JsonNode?)JsonValue.Create(id.ToString())).ToArray()),
                ["beforeRevision"] = beforeRevision,
                ["revision"] = Convert.ToHexString(afterDigest).ToLowerInvariant(),
                ["beforeMediaSha256"] = beforeMediaHash,
                ["afterMediaSha256"] = finalMediaHash,
                ["saved"] = true,
                ["mediaPath"] = finalMedia,
                ["rollbackVersionId"] = rollbackVersion.VersionId,
                ["rollbackVersionPath"] = rollbackVersion.VersionPath,
                ["note"] = "The replacement is embedded in the project and the manifest was published atomically. "
                    + "Frames outside the range retain their original clips and timing. The pre-change version can be restored with editor_project_version.",
            };
            return new JsonObject
            {
                ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = payload.ToJsonString() }),
                ["structuredContent"] = payload.DeepClone(),
            };
        }
        finally
        {
            if (IsInside(projectParent, staging)) TryDeleteDirectory(staging);
        }
    }

    private static string? ReadReplaceRangeString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text))
            return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        throw new ArgumentException($"'{name}' must be a nonempty string.");
    }

    private static int? ReadReplaceRangeInteger(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out int number)) return number;
        throw new ArgumentException($"'{name}' must be an integer.");
    }

    private static async Task<string?> HashFileAsync(string path, CancellationToken cancellation)
    {
        if (!File.Exists(path)) return null;
        await using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read, 131072,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        byte[] hash = await SHA256.HashDataAsync(stream, cancellation);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static bool IsInside(string root, string candidate)
    {
        string fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        string fullCandidate = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate));
        return string.Equals(fullCandidate, fullRoot, StringComparison.OrdinalIgnoreCase)
            || fullCandidate.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
