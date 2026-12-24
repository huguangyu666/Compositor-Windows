using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Compositor.Core;
using Compositor.Media;

namespace Compositor.Mcp;

/// <summary>Candidate-version creation, listing and restore for saved projects.</summary>
public static partial class EditorTools
{
    public const string ProjectVersionToolName = "editor_project_version";
    private static readonly string[] ProjectVersionOperations = ["create", "list", "restore", "compare"];

    public static IEnumerable<JsonObject> ProjectVersionTools()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };
        yield return new JsonObject
        {
            ["name"] = ProjectVersionToolName,
            ["description"] = "Create, list and restore append-only candidate versions beside a saved .comp project. "
                + "create copies the complete package into <project>.versions/0001, 0002, ..., writes review.json, attempts preview.mp4, and records input hashes, cut points, model name, generation script, creation time, review summary and selection reason in version.json. "
                + "list validates every version. restore publishes a selected version back to the project through the atomic project store. compare returns the structural manifest diff and both stored review reports. No upload.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["operation"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray(ProjectVersionOperations.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray()),
                    },
                    ["projectPath"] = Field("string", "Absolute saved .comp package folder."),
                    ["label"] = Field("string", "create: optional short candidate label."),
                    ["modelName"] = Field("string", "create: model or agent name that generated this candidate."),
                    ["generationScript"] = Field("string", "create: script, recipe or command that produced this candidate."),
                    ["selectionReason"] = Field("string", "create: why this candidate was selected or kept."),
                    ["includePreview"] = new JsonObject
                    {
                        ["type"] = "boolean", ["default"] = true,
                        ["description"] = "create: export preview.mp4 when the project has a timeline. Static projects skip preview.",
                    },
                    ["maxSamples"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 1024, ["default"] = 48,
                        ["description"] = "create: review frame sample budget.",
                    },
                    ["maximumEdge"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 16, ["maximum"] = 4096, ["default"] = 720,
                        ["description"] = "create: longest decoded review frame edge.",
                    },
                    ["versionId"] = Field("string", "restore: version folder such as 0001."),
                    ["fromVersionId"] = Field("string", "compare: baseline version folder such as 0001."),
                    ["toVersionId"] = Field("string", "compare: newer candidate version folder such as 0002."),
                },
                ["required"] = new JsonArray("operation", "projectPath"),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = false, ["destructiveHint"] = false, ["idempotentHint"] = false, ["openWorldHint"] = false,
            },
        };
    }

    public static bool IsProjectVersionTool(string name) =>
        string.Equals(name, ProjectVersionToolName, StringComparison.Ordinal);

    public static async Task<JsonObject> CallProjectVersionAsync(JsonObject arguments)
    {
        string operation = (ReadVersionString(arguments, "operation")
            ?? throw new ArgumentException("operation is required.")).ToLowerInvariant();
        if (!ProjectVersionOperations.Contains(operation, StringComparer.Ordinal))
            throw new ArgumentException($"Unknown version operation '{operation}'.");
        string projectPath = ReadVersionString(arguments, "projectPath")
            ?? throw new ArgumentException("projectPath is required.");
        if (!Path.IsPathFullyQualified(projectPath)) throw new ArgumentException("projectPath must be absolute.");
        projectPath = Path.GetFullPath(projectPath);
        if (!ProjectStore.IsProjectDirectory(projectPath))
            throw new ArgumentException($"No Compositor project exists at {projectPath}.");

        JsonObject payload = operation switch
        {
            "create" => await CreateProjectVersionAsync(projectPath, arguments),
            "list" => await ListProjectVersionsAsync(projectPath),
            "restore" => await RestoreProjectVersionAsync(projectPath, arguments),
            _ => await CompareProjectVersionsAsync(projectPath, arguments),
        };
        return new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = payload.ToJsonString() }),
            ["structuredContent"] = payload.DeepClone(),
        };
    }

    private static async Task<JsonObject> CreateProjectVersionAsync(string projectPath, JsonObject arguments)
    {
        var snapshot = await ProjectStore.LoadAsync(projectPath);
        var metadata = new JsonObject();
        foreach (string name in new[] { "label", "modelName", "generationScript", "selectionReason" })
            if (ReadVersionString(arguments, name) is { } value) metadata[name] = value;
        metadata["inputHashes"] = await ProjectInputHashesAsync(projectPath, snapshot, CancellationToken.None);
        metadata["packageDigest"] = Convert.ToHexString(ProjectStore.ComputeDigest(projectPath)).ToLowerInvariant();

        string? reviewJson = null;
        try
        {
            int maxSamples = ReadVersionInteger(arguments, "maxSamples", 48);
            int maximumEdge = ReadVersionInteger(arguments, "maximumEdge", 720);
            var review = await CallReviewAsync(new JsonObject
            {
                ["projectPath"] = projectPath,
                ["maxSamples"] = maxSamples,
                ["maximumEdge"] = maximumEdge,
            });
            if (review["structuredContent"] is JsonObject structured)
            {
                reviewJson = structured.ToJsonString();
                metadata["reviewSummary"] = structured["summary"]?.DeepClone();
                metadata["reviewSpecs"] = structured["specs"]?.DeepClone();
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            metadata["reviewError"] = ex.Message;
        }

        string? preview = null;
        bool includePreview = ReadVersionBoolean(arguments, "includePreview", true);
        if (!includePreview)
            metadata["previewSkipped"] = "includePreview=false";
        else if (snapshot.Manifest.Timeline is null)
            metadata["previewSkipped"] = "Project has no timeline.";
        else
        {
            string parent = Path.GetDirectoryName(projectPath)!;
            preview = Path.Combine(
                parent,
                "." + Path.GetFileName(projectPath) + ".version-preview-" + Guid.NewGuid().ToString("N") + ".mp4");
            try
            {
                var tools = FfmpegTools.Find();
                await MediaExporter.ExportAsync(tools, snapshot, preview, null, CancellationToken.None);
                metadata["previewGenerated"] = true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                metadata["previewError"] = ex.Message;
                TryDelete(preview);
                preview = null;
            }
        }

        try
        {
            var entry = await ProjectVersionLibrary.CreateVersionAsync(
                projectPath, metadata, reviewJson, preview);
            var payload = new JsonObject
            {
                ["tool"] = ProjectVersionToolName,
                ["operation"] = "create",
                ["projectPath"] = projectPath,
                ["version"] = ProjectVersionEntryJson(entry),
            };
            return payload;
        }
        finally
        {
            if (preview is not null) TryDelete(preview);
        }
    }

    private static async Task<JsonObject> ListProjectVersionsAsync(string projectPath)
    {
        var entries = await ProjectVersionLibrary.ListVersionsAsync(projectPath);
        return new JsonObject
        {
            ["tool"] = ProjectVersionToolName,
            ["operation"] = "list",
            ["projectPath"] = projectPath,
            ["versionsRoot"] = ProjectVersionLibrary.VersionsRoot(projectPath),
            ["count"] = entries.Count,
            ["versions"] = new JsonArray(entries.Select(entry => (JsonNode?)ProjectVersionEntryJson(entry)).ToArray()),
        };
    }

    private static async Task<JsonObject> RestoreProjectVersionAsync(string projectPath, JsonObject arguments)
    {
        string versionId = ReadVersionString(arguments, "versionId")
            ?? throw new ArgumentException("restore needs versionId, such as 0001.");
        if (versionId.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || versionId is "." or "..")
            throw new ArgumentException("versionId is not a valid folder name.");
        string root = ProjectVersionLibrary.VersionsRoot(projectPath);
        string versionPath = Path.GetFullPath(Path.Combine(root, versionId));
        string fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (!versionPath.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("versionId escapes the versions folder.");
        if (!ProjectStore.IsProjectDirectory(versionPath))
            throw new ArgumentException($"Version {versionId} was not found.");
        var restored = await ProjectVersionLibrary.RestoreVersionAsync(versionPath, projectPath);
        byte[] digest = ProjectStore.ComputeDigest(projectPath);
        return new JsonObject
        {
            ["tool"] = ProjectVersionToolName,
            ["operation"] = "restore",
            ["projectPath"] = projectPath,
            ["versionId"] = versionId,
            ["versionPath"] = versionPath,
            ["restored"] = true,
            ["revision"] = Convert.ToHexString(digest).ToLowerInvariant(),
            ["layerCount"] = restored.Manifest.Layers.Count,
            ["durationFrames"] = restored.Manifest.Timeline?.DurationFrames ?? 0,
            ["framesPerSecond"] = restored.Manifest.Timeline?.FramesPerSecond ?? 0,
        };
    }

    private static async Task<JsonObject> CompareProjectVersionsAsync(string projectPath, JsonObject arguments)
    {
        string fromId = ReadVersionString(arguments, "fromVersionId")
            ?? throw new ArgumentException("compare needs fromVersionId.");
        string toId = ReadVersionString(arguments, "toVersionId")
            ?? throw new ArgumentException("compare needs toVersionId.");
        string fromPath = VersionPath(projectPath, fromId);
        string toPath = VersionPath(projectPath, toId);
        var diff = await ProjectVersionLibrary.CompareVersionsAsync(fromPath, toPath);
        var payload = new JsonObject
        {
            ["tool"] = ProjectVersionToolName,
            ["operation"] = "compare",
            ["projectPath"] = projectPath,
            ["fromVersionId"] = fromId,
            ["toVersionId"] = toId,
            ["fromVersionPath"] = fromPath,
            ["toVersionPath"] = toPath,
            ["hasChanges"] = diff.HasChanges,
            ["totalChanges"] = diff.TotalChanges,
            ["keyframeChanges"] = diff.KeyframeChanges,
            ["effectChanges"] = diff.EffectChanges,
            ["diff"] = JsonSerializer.SerializeToNode(diff, ReviewJsonOptions),
            ["fromReview"] = await ReadVersionJsonAsync(fromPath, ProjectVersionLibrary.ReviewFileName),
            ["toReview"] = await ReadVersionJsonAsync(toPath, ProjectVersionLibrary.ReviewFileName),
        };
        return payload;
    }

    private static JsonObject ProjectVersionEntryJson(ProjectVersionEntry entry) => new()
    {
        ["versionId"] = entry.VersionId,
        ["versionPath"] = entry.VersionPath,
        ["createdUtc"] = entry.CreatedUtc.ToUniversalTime().ToString("O"),
        ["metadata"] = entry.Metadata.DeepClone(),
        ["isValid"] = entry.IsValid,
        ["layerCount"] = entry.LayerCount,
        ["durationFrames"] = entry.DurationFrames,
        ["framesPerSecond"] = entry.FramesPerSecond,
        ["mediaCount"] = entry.MediaCount,
        ["cutPoints"] = new JsonArray(entry.CutPoints.Select(frame => (JsonNode?)JsonValue.Create(frame)).ToArray()),
        ["hasReview"] = entry.HasReview,
        ["hasPreview"] = entry.HasPreview,
    };

    private static async Task<JsonObject> ProjectInputHashesAsync(
        string projectPath, ProjectSnapshot snapshot, CancellationToken cancellation)
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            Path.Combine(projectPath, ProjectStore.ManifestFileName),
        };
        foreach (string media in snapshot.MediaFiles.Values) paths.Add(media);
        foreach (string media in Directory.Exists(Path.Combine(projectPath, "media"))
                     ? Directory.EnumerateFiles(Path.Combine(projectPath, "media"))
                     : []) paths.Add(media);
        var hashes = new JsonObject();
        foreach (string path in paths.OrderBy(path => path, StringComparer.Ordinal))
        {
            if (!File.Exists(path)) continue;
            await using var stream = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.Read, 131072,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            byte[] hash = await SHA256.HashDataAsync(stream, cancellation);
            string relative = Path.GetRelativePath(projectPath, path).Replace('\\', '/');
            hashes[relative] = Convert.ToHexString(hash).ToLowerInvariant();
        }
        return hashes;
    }

    private static string VersionPath(string projectPath, string versionId)
    {
        if (versionId.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || versionId is "." or "..")
            throw new ArgumentException("versionId is not a valid folder name.");
        string root = ProjectVersionLibrary.VersionsRoot(projectPath);
        string versionPath = Path.GetFullPath(Path.Combine(root, versionId));
        string fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (!versionPath.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("versionId escapes the versions folder.");
        if (!ProjectStore.IsProjectDirectory(versionPath))
            throw new ArgumentException($"Version {versionId} was not found.");
        return versionPath;
    }

    private static async Task<JsonNode?> ReadVersionJsonAsync(string versionPath, string fileName)
    {
        string path = Path.Combine(versionPath, fileName);
        if (!File.Exists(path)) return null;
        try { return JsonNode.Parse(await File.ReadAllTextAsync(path)); }
        catch (JsonException) { return null; }
    }

    private static string? ReadVersionString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text))
            return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        throw new ArgumentException($"'{name}' must be a nonempty string.");
    }

    private static int ReadVersionInteger(JsonObject arguments, string name, int fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out int number)) return number;
        throw new ArgumentException($"'{name}' must be an integer.");
    }

    private static bool ReadVersionBoolean(JsonObject arguments, string name, bool fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out bool flag)) return flag;
        throw new ArgumentException($"'{name}' must be a boolean.");
    }
}
