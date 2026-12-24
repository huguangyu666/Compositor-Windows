using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Compositor.Core;

public sealed record ProjectVersionEntry(
    string VersionId,
    string VersionPath,
    DateTime CreatedUtc,
    JsonObject Metadata,
    bool IsValid,
    int LayerCount,
    int DurationFrames,
    int FramesPerSecond,
    int MediaCount,
    IReadOnlyList<int> CutPoints,
    bool HasReview,
    bool HasPreview);

/// <summary>Append-only candidate versions stored beside a saved .comp package.</summary>
public static class ProjectVersionLibrary
{
    public const string VersionsSuffix = ".versions";
    public const string MetadataFileName = "version.json";
    public const string ReviewFileName = "review.json";
    public const string PreviewFileName = "preview.mp4";

    public static string VersionsRoot(string projectPath) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectPath)) + VersionsSuffix;

    public static async Task<ProjectVersionEntry> CreateVersionAsync(
        string projectPath,
        JsonObject? metadata = null,
        string? reviewJson = null,
        string? previewPath = null,
        CancellationToken cancellation = default)
    {
        projectPath = RequireAbsolutePath(projectPath, nameof(projectPath));
        if (!ProjectStore.IsProjectDirectory(projectPath))
            throw new ArgumentException($"No Compositor project exists at {projectPath}.", nameof(projectPath));
        if (previewPath is not null)
        {
            previewPath = RequireAbsolutePath(previewPath, nameof(previewPath));
            if (!File.Exists(previewPath)) throw new FileNotFoundException("Preview video was not found.", previewPath);
        }

        var snapshot = await ProjectStore.LoadAsync(projectPath, cancellation);
        string root = VersionsRoot(projectPath);
        if (IsInside(projectPath, root))
            throw new ArgumentException("The versions folder cannot be inside the project package.");
        Directory.CreateDirectory(root);
        int next = NextNumber(root);
        string staging = "";
        try
        {
            while (true)
            {
                string versionId = next.ToString("D4");
                string finalPath = Path.Combine(root, versionId);
                if (Directory.Exists(finalPath)) { next++; continue; }
                staging = Path.Combine(root, $".{versionId}.{Guid.NewGuid():N}.tmp");
                CopyPackage(projectPath, staging);
                if (reviewJson is not null)
                {
                    await File.WriteAllTextAsync(
                        Path.Combine(staging, ReviewFileName), reviewJson, new UTF8Encoding(false), cancellation);
                }
                if (previewPath is not null)
                    File.Copy(previewPath, Path.Combine(staging, PreviewFileName), overwrite: true);

                var merged = metadata?.DeepClone() as JsonObject ?? new JsonObject();
                string created = merged["createdUtc"]?.GetValue<string>()
                    ?? DateTime.UtcNow.ToString("O");
                merged["versionId"] = versionId;
                merged["createdUtc"] = created;
                merged["sourceProjectPath"] = projectPath;
                merged["durationFrames"] = snapshot.Manifest.Timeline?.DurationFrames ?? 0;
                merged["framesPerSecond"] = snapshot.Manifest.Timeline?.FramesPerSecond ?? 0;
                merged["layerCount"] = snapshot.Manifest.Layers.Count;
                merged["mediaCount"] = snapshot.Manifest.Media?.Count ?? 0;
                merged["cutPoints"] = new JsonArray(CutPoints(snapshot.Manifest)
                    .Select(frame => (JsonNode?)JsonValue.Create(frame)).ToArray());
                await File.WriteAllTextAsync(
                    Path.Combine(staging, MetadataFileName),
                    merged.ToJsonString(new JsonSerializerOptions { WriteIndented = true }),
                    new UTF8Encoding(false), cancellation);

                await ProjectStore.LoadAsync(staging, cancellation);
                Directory.Move(staging, finalPath);
                return Entry(versionId, finalPath, merged, snapshot, true);
            }
        }
        catch
        {
            if (staging.Length > 0 && IsInside(root, staging) && Directory.Exists(staging))
            {
                try { Directory.Delete(staging, recursive: true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            throw;
        }
    }

    public static async Task<IReadOnlyList<ProjectVersionEntry>> ListVersionsAsync(
        string projectPath,
        CancellationToken cancellation = default)
    {
        projectPath = RequireAbsolutePath(projectPath, nameof(projectPath));
        string root = VersionsRoot(projectPath);
        if (!Directory.Exists(root)) return [];
        var entries = new List<ProjectVersionEntry>();
        foreach (var directory in Directory.EnumerateDirectories(root)
                     .Where(path => int.TryParse(Path.GetFileName(path), out _))
                     .OrderBy(path => int.Parse(Path.GetFileName(path))))
        {
            string versionId = Path.GetFileName(directory);
            JsonObject metadata = new();
            string metadataPath = Path.Combine(directory, MetadataFileName);
            if (File.Exists(metadataPath))
            {
                try { metadata = JsonNode.Parse(await File.ReadAllTextAsync(metadataPath, cancellation)) as JsonObject ?? new(); }
                catch (JsonException) { metadata = new(); }
            }
            bool valid = false;
            ProjectSnapshot? snapshot = null;
            try
            {
                snapshot = await ProjectStore.LoadAsync(directory, cancellation);
                valid = true;
            }
            catch (Exception ex) when (ex is ProjectFormatException or IOException or UnauthorizedAccessException) { }
            DateTime created = DateTime.TryParse(
                metadata["createdUtc"]?.GetValue<string>(), out var parsed) ? parsed.ToUniversalTime() : Directory.GetCreationTimeUtc(directory);
            entries.Add(Entry(versionId, directory, metadata, snapshot, valid, created));
        }
        return entries;
    }

    public static async Task<ProjectSnapshot> RestoreVersionAsync(
        string versionPath,
        string targetProjectPath,
        CancellationToken cancellation = default)
    {
        versionPath = RequireAbsolutePath(versionPath, nameof(versionPath));
        targetProjectPath = RequireAbsolutePath(targetProjectPath, nameof(targetProjectPath));
        if (string.Equals(
                Path.TrimEndingDirectorySeparator(versionPath),
                Path.TrimEndingDirectorySeparator(targetProjectPath),
                StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The restore target must differ from the version folder.");
        var snapshot = await ProjectStore.LoadAsync(versionPath, cancellation);
        await ProjectStore.SaveAsync(snapshot, targetProjectPath, cancellation: cancellation);
        return snapshot;
    }

    public static async Task<ProjectSnapshotDiffReport> CompareVersionsAsync(
        string fromVersionPath,
        string toVersionPath,
        CancellationToken cancellation = default)
    {
        fromVersionPath = RequireAbsolutePath(fromVersionPath, nameof(fromVersionPath));
        toVersionPath = RequireAbsolutePath(toVersionPath, nameof(toVersionPath));
        var before = await ProjectStore.LoadAsync(fromVersionPath, cancellation);
        var after = await ProjectStore.LoadAsync(toVersionPath, cancellation);
        return TimelineSnapshotDiffLibrary.CompareSnapshots(before, after);
    }

    public static IReadOnlyList<int> CutPoints(ProjectManifest manifest)
    {
        var timeline = manifest.Timeline;
        if (timeline is null) return [];
        var frames = timeline.Tracks
            .Where(track => track.Media is { AudioOnly: false })
            .SelectMany(track => new[] { track.InFrame, track.OutFrame })
            .Where(frame => frame >= 0)
            .Distinct()
            .OrderBy(frame => frame)
            .ToList();
        if (frames.Count == 0) return [];
        if (!frames.Contains(timeline.DurationFrames)) frames.Add(timeline.DurationFrames);
        return frames;
    }

    private static ProjectVersionEntry Entry(
        string versionId, string versionPath, JsonObject metadata,
        ProjectSnapshot? snapshot, bool valid, DateTime? created = null)
    {
        var manifest = snapshot?.Manifest;
        var cuts = manifest is null ? [] : CutPoints(manifest);
        DateTime createdUtc = created
            ?? (DateTime.TryParse(metadata["createdUtc"]?.GetValue<string>(), out var parsed)
                ? parsed.ToUniversalTime()
                : Directory.GetCreationTimeUtc(versionPath));
        return new ProjectVersionEntry(
            versionId, versionPath, createdUtc, metadata,
            valid,
            manifest?.Layers.Count ?? 0,
            manifest?.Timeline?.DurationFrames ?? 0,
            manifest?.Timeline?.FramesPerSecond ?? 0,
            manifest?.Media?.Count ?? 0,
            cuts,
            File.Exists(Path.Combine(versionPath, ReviewFileName)),
            File.Exists(Path.Combine(versionPath, PreviewFileName)));
    }

    private static int NextNumber(string root)
    {
        int max = 0;
        foreach (string directory in Directory.EnumerateDirectories(root))
        {
            if (int.TryParse(Path.GetFileName(directory), out int number) && number > max)
                max = number;
        }
        return max + 1;
    }

    private static void CopyPackage(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = false,
        };
        foreach (string file in Directory.EnumerateFiles(source, "*", options))
        {
            string relative = Path.GetRelativePath(source, file);
            string first = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0];
            if (first.Equals("QuickLook", StringComparison.OrdinalIgnoreCase)) continue;
            if (Path.GetFileName(file).StartsWith(".", StringComparison.Ordinal)) continue;
            string target = Path.Combine(destination, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }

    private static string RequireAbsolutePath(string path, string name)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            throw new ArgumentException($"{name} must be an absolute path.", name);
        return Path.GetFullPath(path);
    }

    private static bool IsInside(string root, string candidate)
    {
        string fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        string fullCandidate = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate));
        return string.Equals(fullCandidate, fullRoot, StringComparison.OrdinalIgnoreCase)
            || fullCandidate.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }
}
