using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Compositor.Core;

/// <summary>
/// One milestone saved beside a project by <see cref="ProjectBackupAndVersionLibrary"/>: where the copy
/// lives, the label it was saved under, when it was taken, how much it holds and whether it still loads
/// as a Compositor project.
/// </summary>
/// <param name="BackupPath">The absolute path of the backup package — the folder that holds
/// <c>manifest.json</c>.</param>
/// <param name="Label">The milestone's label, such as <c>Before the grade</c>, or <c>manual</c> when none
/// was given.</param>
/// <param name="CreatedUtc">When the copy was taken, in UTC.</param>
/// <param name="TotalBytes">How many bytes the copy occupies on disk, its metadata sidecar included.</param>
/// <param name="LayerCount">How many layers the backed-up manifest holds; zero when the copy does not
/// load.</param>
/// <param name="IsValid">Whether the copy still passes <see cref="ProjectStore.LoadAsync"/> and
/// <see cref="ProjectValidator.Validate"/>; a false entry is listed but never restored.</param>
public sealed record ProjectBackupEntry(
    string BackupPath,
    string Label,
    DateTimeOffset CreatedUtc,
    long TotalBytes,
    int LayerCount,
    bool IsValid);

/// <summary>
/// The milestone side of a <c>.comp</c> project: complete, timestamped copies of the package on disk that
/// can be listed, verified and restored in one call, with an old-backups cap so a backup folder does not
/// grow without bound.
/// <para>
/// A backup is a complete copy of the project package — <c>manifest.json</c>, <c>images/</c> with every
/// layer PNG and mask, <c>media/</c> and the folder's other files — placed in its own folder under the
/// backup root and named <c>yyyyMMdd-HHmmss-fff_label</c>. The label is kept verbatim in a small
/// <c>.backup.json</c> sidecar inside the backup, which is bookkeeping rather than project content: the copy
/// folder is a project folder exactly like the original, and a restore never writes the sidecar into the
/// destination by accident.
/// </para>
/// <para>
/// The methods take the package as it is on disk, because that is the state the app saves and the MCP server
/// edits; a caller with an open document saves it first, the same way every other package tool works. A copy
/// is decoded and validated before it is kept, so a package caught mid-save is refused and cleaned up rather
/// than stored as a milestone that cannot be restored. A restore validates the backup, builds the
/// replacement in a sibling staging folder, validates that too, and only then swaps it over the destination;
/// if anything fails, the destination is left exactly as it was.
/// </para>
/// <para>
/// Retention counts the backups taken from the same project. Backups of other projects under the same root
/// are never trimmed, so one root can serve several projects without its cap deleting somebody else's work.
/// Only folders the library named itself — a UTC timestamp, an underscore and the label slug — are treated as
/// milestones; any other package in the root is ignored by listing and retention.
/// </para>
/// </summary>
public static class ProjectBackupAndVersionLibrary
{
    /// <summary>How many backups <see cref="CreateBackupAsync"/> keeps when the caller does not say.</summary>
    public const int DefaultMaxRetainedBackups = 10;

    /// <summary>The smallest retention a caller may ask for: the newest backup is always kept.</summary>
    public const int MinimumRetainedBackups = 1;

    /// <summary>The largest retention a caller may ask for.</summary>
    public const int MaximumRetainedBackups = 1_000;

    /// <summary>The longest label a backup accepts; a longer one is shortened at a character boundary.</summary>
    public const int MaxLabelLength = 120;

    /// <summary>The sidecar that records the label, the creation time and the source folder of a backup.</summary>
    public const string MetadataFileName = ".backup.json";

    /// <summary>The timestamp a backup folder starts with, in UTC — the order <c>dir</c> lists them in.</summary>
    private const string TimestampFormat = "yyyyMMdd-HHmmss-fff";

    /// <summary>How many characters of a label become part of the folder name.</summary>
    private const int MaxFolderSlugLength = 40;

    /// <summary>The folder a copy is built in before it is moved to its final, timestamped name.</summary>
    private const string StagingPrefix = ".staging-";

    /// <summary>The sibling a destination is moved to while a restore swaps in the replacement.</summary>
    private const string RestoringMarker = ".restoring-";

    /// <summary>The sibling the previous destination is kept in until the replacement is in place.</summary>
    private const string ReplacedMarker = ".replaced-";

    /// <summary>
    /// Saves a complete copy of the project package at <paramref name="projectFolderPath"/> under
    /// <paramref name="backupRootDir"/>, names it with the current UTC timestamp and
    /// <paramref name="label"/>, then trims this project's older backups beyond
    /// <paramref name="maxRetainedBackups"/>.
    /// <para>
    /// The copy is built in a staging folder, decoded and validated through
    /// <see cref="ProjectStore.LoadAsync"/>, and only then moved to its final name; a package that was being
    /// written when the copy was taken fails validation, is deleted, and the project error is raised with
    /// nothing kept. The caller saves an open document before calling, so the milestone is the state that was
    /// just written.
    /// </para>
    /// </summary>
    /// <param name="projectFolderPath">The absolute <c>.comp</c> folder to copy.</param>
    /// <param name="backupRootDir">The absolute folder the milestones live in. It is created when absent and
    /// must not be the project folder or live inside it; it may be a parent folder, where only the
    /// library's own timestamped milestone folders are listed or trimmed and the project is never
    /// touched.</param>
    /// <param name="label">An optional label for the milestone. Empty or whitespace means <c>manual</c>; a
    /// value longer than <see cref="MaxLabelLength"/> is shortened.</param>
    /// <param name="maxRetainedBackups">How many of this project's backups to keep, including the new one;
    /// <see cref="MinimumRetainedBackups"/> through <see cref="MaximumRetainedBackups"/>.</param>
    /// <param name="ct">Cancels the copy and its validation; a canceled copy is deleted.</param>
    /// <returns>The saved milestone, already verified.</returns>
    /// <exception cref="ArgumentException">A path is not absolute, the project folder does not hold a
    /// package, or the backup root is the project folder or lives inside it.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxRetainedBackups"/> is outside the
    /// supported range.</exception>
    /// <exception cref="ProjectFormatException">The package does not load, so no milestone was kept.</exception>
    /// <exception cref="IOException">A file could not be copied or the staging folder could not be moved.</exception>
    public static async Task<ProjectBackupEntry> CreateBackupAsync(string projectFolderPath, string backupRootDir,
        string? label = null, int maxRetainedBackups = DefaultMaxRetainedBackups, CancellationToken ct = default)
    {
        string source = RequireProjectFolder(projectFolderPath, nameof(projectFolderPath));
        string backupRoot = RequireAbsoluteDirectory(backupRootDir, nameof(backupRootDir));
        if (maxRetainedBackups is < MinimumRetainedBackups or > MaximumRetainedBackups)
            throw new ArgumentOutOfRangeException(nameof(maxRetainedBackups), maxRetainedBackups,
                $"Keep between {MinimumRetainedBackups} and {MaximumRetainedBackups} backups.");
        if (string.Equals(source, backupRoot, StringComparison.OrdinalIgnoreCase) || IsUnder(backupRoot, source))
            throw new ArgumentException(
                "The backup folder must not be the project folder or live inside it: a copy stored inside the "
                + "project it copies would nest the milestone inside the work it protects.", nameof(backupRootDir));
        ct.ThrowIfCancellationRequested();

        string milestoneLabel = NormalizeLabel(label);
        DateTimeOffset createdUtc = DateTimeOffset.UtcNow;
        Directory.CreateDirectory(backupRoot);
        string staging = Path.Combine(backupRoot, StagingPrefix + Guid.NewGuid().ToString("N"));
        try
        {
            await CopyPackageAsync(source, staging, ct).ConfigureAwait(false);
            // A package caught mid-save decodes incompletely; refusing the staging copy is what keeps a
            // milestone from being stored that cannot be restored later.
            var snapshot = await ProjectStore.LoadAsync(staging, ct).ConfigureAwait(false);
            ProjectValidator.Validate(snapshot.Manifest);
            await WriteMetadataAsync(staging, milestoneLabel, createdUtc, source, snapshot.Manifest.Layers.Count, ct)
                .ConfigureAwait(false);
            long totalBytes = MeasurePackageBytes(staging);
            string destination = MoveStagingIntoPlace(backupRoot, staging, createdUtc, milestoneLabel);
            await PruneAsync(backupRoot, source, maxRetainedBackups, destination, ct).ConfigureAwait(false);
            return new ProjectBackupEntry(destination, milestoneLabel, createdUtc, totalBytes,
                snapshot.Manifest.Layers.Count, IsValid: true);
        }
        catch
        {
            TryDeleteDirectory(staging);
            throw;
        }
    }

    /// <summary>
    /// Lists every milestone under <paramref name="backupRootDir"/>, newest first, and verifies each one by
    /// loading it through <see cref="ProjectStore.LoadAsync"/> and validating its manifest. Only folders the
    /// library named itself are milestones, so a parent folder holding ordinary projects lists nothing but
    /// the backups. An entry that no longer loads is still listed — so a damaged milestone is visible instead
    /// of silently missing — with <see cref="ProjectBackupEntry.IsValid"/> false and no layer count.
    /// </summary>
    /// <param name="backupRootDir">The absolute folder the milestones live in. A folder that does not exist
    /// yet lists as empty.</param>
    /// <param name="ct">Cancels the enumeration and the verification of the copies.</param>
    /// <returns>The backups in descending creation order; ties are broken by path so the order is stable.</returns>
    /// <exception cref="ArgumentException"><paramref name="backupRootDir"/> is empty, relative or unusable.</exception>
    public static async Task<IReadOnlyList<ProjectBackupEntry>> ListBackupsAsync(string backupRootDir,
        CancellationToken ct = default)
    {
        string backupRoot = RequireAbsoluteDirectory(backupRootDir, nameof(backupRootDir));
        if (!Directory.Exists(backupRoot)) return Array.Empty<ProjectBackupEntry>();

        var entries = new List<ProjectBackupEntry>();
        foreach (var folder in EnumerateBackupFolders(backupRoot))
        {
            ct.ThrowIfCancellationRequested();
            entries.Add(await DescribeBackupAsync(folder, ct).ConfigureAwait(false));
        }
        entries.Sort(CompareNewestFirst);
        return entries;
    }

    /// <summary>
    /// Whether one backup still loads and validates. This is the check
    /// <see cref="ListBackupsAsync"/> performs per entry and <see cref="RestoreBackupAsync"/> performs before
    /// touching its destination.
    /// </summary>
    /// <param name="backupPath">The absolute backup package folder.</param>
    /// <param name="ct">Cancels the verification.</param>
    /// <returns>True when the folder is a package that <see cref="ProjectStore.LoadAsync"/> and
    /// <see cref="ProjectValidator.Validate"/> accept.</returns>
    public static async Task<bool> VerifyBackupAsync(string backupPath, CancellationToken ct = default)
    {
        string folder = RequireAbsoluteDirectory(backupPath, nameof(backupPath));
        if (!ProjectStore.IsProjectDirectory(folder)) return false;
        try
        {
            var snapshot = await ProjectStore.LoadAsync(folder, ct).ConfigureAwait(false);
            ProjectValidator.Validate(snapshot.Manifest);
            return true;
        }
        catch (Exception ex) when (ex is ProjectFormatException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Restores one backup over <paramref name="targetProjectFolderPath"/>. The backup is validated first,
    /// the replacement is copied into a staging folder beside the destination and validated there, and only
    /// then swapped into place; the previous destination is kept until the swap succeeds and deleted after
    /// it. A damaged backup, a damaged copy or a failed move leaves the destination exactly as it was.
    /// </summary>
    /// <param name="backupPath">The absolute backup package folder to restore, as
    /// <see cref="ListBackupsAsync"/> reported it.</param>
    /// <param name="targetProjectFolderPath">The absolute <c>.comp</c> folder to restore into. It is created
    /// when absent and replaced when present, but only after the replacement validates. It may not be the
    /// backup folder or contain it.</param>
    /// <param name="ct">Cancels the copy, the validation and the swap.</param>
    /// <returns>The same milestone, now reported at its restored location. Its label and creation time are
    /// the backup's, so the provenance survives the restore.</returns>
    /// <exception cref="ArgumentException">Either path is unusable, the backup folder is not a package, the
    /// destination holds files but is not a project, or the backup and its destination overlap.</exception>
    /// <exception cref="ProjectFormatException">The backup or the staged replacement does not load.</exception>
    /// <exception cref="IOException">A file could not be copied or the folders could not be moved.</exception>
    public static async Task<ProjectBackupEntry> RestoreBackupAsync(string backupPath,
        string targetProjectFolderPath, CancellationToken ct = default)
    {
        string backup = RequireProjectFolder(backupPath, nameof(backupPath));
        string target = RequireAbsoluteDirectory(targetProjectFolderPath, nameof(targetProjectFolderPath));
        if (PathsOverlap(backup, target))
            throw new ArgumentException(
                "The backup and the folder it is restored into must be separate; neither may contain the "
                + "other, or the restore would overwrite the backup it is reading.", nameof(targetProjectFolderPath));
        if (File.Exists(target))
            throw new ArgumentException($"{target} is a file, not a project folder.", nameof(targetProjectFolderPath));
        if (Directory.Exists(target) && !ProjectStore.IsProjectDirectory(target)
            && Directory.EnumerateFileSystemEntries(target).Any())
            throw new ArgumentException(
                $"{target} already holds files and is not a Compositor project; pass an empty folder or an "
                + "existing project to restore into.", nameof(targetProjectFolderPath));
        ct.ThrowIfCancellationRequested();

        var metadata = await ReadMetadataAsync(backup, ct).ConfigureAwait(false);
        // The backup has to load before anything at the destination is touched.
        var backupSnapshot = await ProjectStore.LoadAsync(backup, ct).ConfigureAwait(false);
        ProjectValidator.Validate(backupSnapshot.Manifest);

        string parent = Path.GetDirectoryName(target)
            ?? throw new ArgumentException($"{target} has no parent folder.", nameof(targetProjectFolderPath));
        Directory.CreateDirectory(parent);
        string staging = Path.Combine(parent,
            "." + Path.GetFileName(target) + RestoringMarker + Guid.NewGuid().ToString("N"));
        int layerCount = 0;
        try
        {
            await CopyPackageAsync(backup, staging, ct).ConfigureAwait(false);
            var restoredSnapshot = await ProjectStore.LoadAsync(staging, ct).ConfigureAwait(false);
            ProjectValidator.Validate(restoredSnapshot.Manifest);
            layerCount = restoredSnapshot.Manifest.Layers.Count;
            ReplaceFolder(staging, target);
        }
        catch
        {
            TryDeleteDirectory(staging);
            throw;
        }

        long totalBytes = MeasurePackageBytes(target);
        return new ProjectBackupEntry(target, metadata.Label ?? LabelFromFolderName(backup),
            metadata.CreatedUtc ?? FolderCreatedUtc(backup), totalBytes, layerCount, IsValid: true);
    }

    // ---- package copying ----

    /// <summary>
    /// Copies everything a package holds — the manifest, the images folder with every layer PNG and mask,
    /// the media folder and any other file — into <paramref name="destination"/>, skipping the library's
    /// own sidecar, dot-prefixed bookkeeping and temporary names, and never following a link out of the
    /// package.
    /// </summary>
    private static async Task CopyPackageAsync(string source, string destination, CancellationToken ct)
    {
        Directory.CreateDirectory(destination);
        foreach (var entry in new DirectoryInfo(source).EnumerateFileSystemInfos())
        {
            ct.ThrowIfCancellationRequested();
            if (!IsPackageEntry(entry)) continue;
            string target = Path.Combine(destination, entry.Name);
            if (entry is DirectoryInfo directory)
                await CopyDirectoryAsync(directory, target, ct).ConfigureAwait(false);
            else
                await CopyFileAsync(entry.FullName, target, ct).ConfigureAwait(false);
        }
    }

    /// <summary>Copies one package subfolder recursively under the same inclusion rules as the package.</summary>
    private static async Task CopyDirectoryAsync(DirectoryInfo source, string destination, CancellationToken ct)
    {
        Directory.CreateDirectory(destination);
        foreach (var entry in source.EnumerateFileSystemInfos())
        {
            ct.ThrowIfCancellationRequested();
            if (!IsPackageEntry(entry)) continue;
            string target = Path.Combine(destination, entry.Name);
            if (entry is DirectoryInfo directory)
                await CopyDirectoryAsync(directory, target, ct).ConfigureAwait(false);
            else
                await CopyFileAsync(entry.FullName, target, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Whether a package entry is part of the copy: the manifest and the artwork are, the library's sidecar,
    /// dot-prefixed staging and <c>.tmp</c> files are not, and a link is skipped rather than followed out of
    /// the package.
    /// </summary>
    private static bool IsPackageEntry(FileSystemInfo entry) =>
        entry.Name != MetadataFileName
        && !entry.Name.StartsWith('.')
        && !entry.Name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)
        && (entry.Attributes & FileAttributes.ReparsePoint) == 0;

    /// <summary>Copies one file asynchronously, so a milestone never holds a whole PNG or media file in memory.</summary>
    private static async Task CopyFileAsync(string source, string destination, CancellationToken ct)
    {
        await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 131072,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            131072, FileOptions.Asynchronous);
        await input.CopyToAsync(output, ct).ConfigureAwait(false);
    }

    // ---- describing ----

    /// <summary>Builds one entry: what the sidecar remembers, what the folder name says, and whether it loads.</summary>
    private static async Task<ProjectBackupEntry> DescribeBackupAsync(string folder, CancellationToken ct)
    {
        var metadata = await ReadMetadataAsync(folder, ct).ConfigureAwait(false);
        string label = metadata.Label ?? LabelFromFolderName(folder);
        DateTimeOffset createdUtc = metadata.CreatedUtc ?? FolderCreatedUtc(folder);
        bool isValid = false;
        int layerCount = 0;
        try
        {
            var snapshot = await ProjectStore.LoadAsync(folder, ct).ConfigureAwait(false);
            ProjectValidator.Validate(snapshot.Manifest);
            layerCount = snapshot.Manifest.Layers.Count;
            isValid = true;
        }
        catch (Exception ex) when (ex is ProjectFormatException or IOException or UnauthorizedAccessException)
        {
            isValid = false;
        }

        long totalBytes;
        try
        {
            totalBytes = MeasurePackageBytes(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            totalBytes = 0;
            isValid = false;
        }
        return new ProjectBackupEntry(folder, label, createdUtc, totalBytes, layerCount, isValid);
    }

    /// <summary>The bytes a package occupies: every regular file it holds, links excluded.</summary>
    private static long MeasurePackageBytes(string folder)
    {
        long total = 0;
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
        {
            try
            {
                var info = new FileInfo(file);
                if (!info.Exists || (info.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                total += info.Length;
            }
            catch (IOException)
            {
                // A file that vanished while the copy was measured adds nothing rather than failing the entry.
            }
        }
        return total;
    }

    /// <summary>The absolute package folders directly under a backup root that carry the library's
    /// timestamped name; anything else in that folder is not a milestone and is never listed or trimmed.</summary>
    private static IEnumerable<string> EnumerateBackupFolders(string backupRoot)
    {
        foreach (var folder in Directory.EnumerateDirectories(backupRoot))
        {
            string name = Path.GetFileName(folder);
            if (name.Length == 0 || name[0] == '.') continue;
            if (!HasBackupName(name)) continue;
            if (!ProjectStore.IsProjectDirectory(folder)) continue;
            yield return folder;
        }
    }

    /// <summary>Whether a folder name starts with the UTC timestamp every milestone is filed under.</summary>
    private static bool HasBackupName(string name)
    {
        int separator = name.IndexOf('_');
        string stamp = separator > 0 ? name[..separator] : name;
        return DateTimeOffset.TryParseExact(stamp, TimestampFormat, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out _);
    }

    // ---- retention ----

    /// <summary>
    /// Deletes this project's oldest backups beyond <paramref name="maxRetainedBackups"/>.
    /// <paramref name="keepFolder"/> is the copy that was just made and is never a candidate, even when a
    /// concurrent backup has a later creation time. Backups whose sidecar names another project are left
    /// alone; a folder without a sidecar is treated as this project's so retention still works for a copy
    /// made before the sidecar existed.
    /// </summary>
    private static async Task PruneAsync(string backupRoot, string source, int maxRetainedBackups,
        string keepFolder, CancellationToken ct)
    {
        var candidates = new List<(string Folder, DateTimeOffset CreatedUtc)>();
        foreach (var folder in EnumerateBackupFolders(backupRoot))
        {
            ct.ThrowIfCancellationRequested();
            if (string.Equals(folder, keepFolder, StringComparison.OrdinalIgnoreCase)) continue;
            if (string.Equals(folder, source, StringComparison.OrdinalIgnoreCase)) continue;
            var metadata = await ReadMetadataAsync(folder, ct).ConfigureAwait(false);
            if (metadata.SourcePath is { } sourcePath
                && !string.Equals(sourcePath, source, StringComparison.OrdinalIgnoreCase)) continue;
            candidates.Add((folder, metadata.CreatedUtc ?? FolderCreatedUtc(folder)));
        }
        int retainedOldBackups = maxRetainedBackups - 1;
        if (candidates.Count <= retainedOldBackups) return;

        candidates.Sort((left, right) =>
        {
            int byTime = right.CreatedUtc.CompareTo(left.CreatedUtc);
            return byTime != 0 ? byTime : string.CompareOrdinal(right.Folder, left.Folder);
        });
        // The newest retainedOldBackups stay, plus the copy that was just made; everything older goes,
        // oldest first.
        for (int index = retainedOldBackups; index < candidates.Count; index++)
            TryDeleteDirectory(candidates[index].Folder);
    }

    /// <summary>Orders entries newest first, breaking a tie by path so two listings agree.</summary>
    private static int CompareNewestFirst(ProjectBackupEntry left, ProjectBackupEntry right)
    {
        int byTime = right.CreatedUtc.CompareTo(left.CreatedUtc);
        return byTime != 0 ? byTime : string.CompareOrdinal(right.BackupPath, left.BackupPath);
    }

    /// <summary>Moves a verified staging copy to its final timestamped name, choosing the next free name on a
    /// collision.</summary>
    private static string MoveStagingIntoPlace(string backupRoot, string staging, DateTimeOffset createdUtc,
        string label)
    {
        string destination = UniqueBackupFolder(backupRoot, createdUtc, label);
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                Directory.Move(staging, destination);
                return destination;
            }
            catch (IOException) when (attempt < 4)
            {
                // Another backup may have taken the name between the check and the move; try the next one.
                destination = UniqueBackupFolder(backupRoot, createdUtc, label);
            }
        }
    }

    /// <summary>
    /// The backup folder name for one milestone: the UTC timestamp, the label reduced to letters, digits and
    /// single dashes, and a numeric suffix when that name is already taken.
    /// </summary>
    private static string UniqueBackupFolder(string backupRoot, DateTimeOffset createdUtc, string label)
    {
        string stem = createdUtc.ToUniversalTime().ToString(TimestampFormat, CultureInfo.InvariantCulture)
            + "_" + LabelSlug(label);
        string candidate = Path.Combine(backupRoot, stem);
        int suffix = 1;
        while (Directory.Exists(candidate) || File.Exists(candidate))
        {
            suffix++;
            if (suffix > 10_000)
                throw new IOException($"Could not find a free backup folder name under {backupRoot}.");
            candidate = Path.Combine(backupRoot, stem + "-" + suffix.ToString(CultureInfo.InvariantCulture));
        }
        return candidate;
    }

    /// <summary>
    /// Swaps a verified staging folder over the destination. The previous destination is moved aside first;
    /// if the swap fails it is moved back, and once the replacement is in place the previous folder is
    /// deleted. The destination therefore holds the old project or the restored one, never a mixture.
    /// </summary>
    private static void ReplaceFolder(string staging, string target)
    {
        string parent = Path.GetDirectoryName(target)!;
        string? replaced = null;
        if (Directory.Exists(target))
        {
            replaced = Path.Combine(parent,
                "." + Path.GetFileName(target) + ReplacedMarker + Guid.NewGuid().ToString("N"));
            Directory.Move(target, replaced);
        }
        try
        {
            Directory.Move(staging, target);
        }
        catch
        {
            if (replaced is not null && !Directory.Exists(target) && Directory.Exists(replaced))
                TryMoveDirectory(replaced, target);
            throw;
        }
        if (replaced is not null) TryDeleteDirectory(replaced);
    }

    // ---- sidecar ----

    /// <summary>
    /// Writes the sidecar: the label verbatim, the exact creation instant, the source package the milestone
    /// came from (which is what scopes retention to one project) and the layer count for a reader that does
    /// not want to decode the copy.
    /// </summary>
    private static async Task WriteMetadataAsync(string folder, string label, DateTimeOffset createdUtc,
        string sourcePath, int layerCount, CancellationToken ct)
    {
        var metadata = new JsonObject
        {
            ["label"] = label,
            ["createdUtc"] = createdUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            ["sourcePath"] = sourcePath,
            ["layerCount"] = layerCount,
        };
        string path = Path.Combine(folder, MetadataFileName);
        await File.WriteAllTextAsync(path, metadata.ToJsonString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), ct)
            .ConfigureAwait(false);
    }

    /// <summary>Reads a backup's sidecar; a missing or damaged one yields the empty metadata rather than
    /// failing the listing, because the folder itself is still evidence.</summary>
    private static async Task<BackupMetadata> ReadMetadataAsync(string folder, CancellationToken ct)
    {
        string path = Path.Combine(folder, MetadataFileName);
        if (!File.Exists(path)) return BackupMetadata.None;
        try
        {
            byte[] bytes = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
            using var document = JsonDocument.Parse(bytes);
            if (document.RootElement.ValueKind != JsonValueKind.Object) return BackupMetadata.None;
            string? label = null;
            string? source = null;
            DateTimeOffset? created = null;
            if (document.RootElement.TryGetProperty("label", out var labelNode)
                && labelNode.ValueKind == JsonValueKind.String)
                label = labelNode.GetString();
            if (document.RootElement.TryGetProperty("sourcePath", out var sourceNode)
                && sourceNode.ValueKind == JsonValueKind.String)
                source = sourceNode.GetString();
            if (document.RootElement.TryGetProperty("createdUtc", out var createdNode)
                && createdNode.ValueKind == JsonValueKind.String
                && DateTimeOffset.TryParse(createdNode.GetString(), CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
                created = parsed.ToUniversalTime();
            return new BackupMetadata(label, created, source);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return BackupMetadata.None;
        }
    }

    /// <summary>What a backup's sidecar recorded; every field is optional so a damaged one still yields a
    /// describable entry.</summary>
    private sealed record BackupMetadata(string? Label, DateTimeOffset? CreatedUtc, string? SourcePath)
    {
        public static BackupMetadata None { get; } = new(null, null, null);
    }

    // ---- labels and times ----

    /// <summary>The label a milestone is filed under: trimmed, shortened at a character boundary, and
    /// <c>manual</c> when the caller gave none.</summary>
    private static string NormalizeLabel(string? label)
    {
        string text = (label ?? "").Trim();
        if (text.Length > MaxLabelLength)
        {
            int length = MaxLabelLength;
            if (char.IsHighSurrogate(text[length - 1])) length--;
            text = text[..length].TrimEnd();
        }
        return text.Length == 0 ? "manual" : text;
    }

    /// <summary>The part of a label that can live in a folder name: lower-case letters and digits kept,
    /// runs of anything else collapsed to one dash, and a stable fallback for a label with none.</summary>
    private static string LabelSlug(string label)
    {
        var builder = new StringBuilder(label.Length);
        bool pendingDash = false;
        foreach (char character in label)
        {
            if (char.IsLetterOrDigit(character))
            {
                builder.Append(char.ToLowerInvariant(character));
                pendingDash = false;
            }
            else if (!pendingDash && builder.Length > 0)
            {
                builder.Append('-');
                pendingDash = true;
            }
        }
        string slug = builder.ToString().Trim('-');
        if (slug.Length > MaxFolderSlugLength)
        {
            int length = MaxFolderSlugLength;
            if (char.IsHighSurrogate(slug[length - 1])) length--;
            slug = slug[..length].TrimEnd('-');
        }
        return slug.Length == 0 ? "backup" : slug;
    }

    /// <summary>The label a folder name carries after its timestamp, for a backup without a sidecar.</summary>
    private static string LabelFromFolderName(string folder)
    {
        string name = Path.GetFileName(folder);
        int separator = name.IndexOf('_');
        if (separator < 0 || separator + 1 >= name.Length) return "manual";
        return name[(separator + 1)..];
    }

    /// <summary>The creation instant a folder name states, or the folder's last write time when the name
    /// carries no timestamp (a copy made by hand).</summary>
    private static DateTimeOffset FolderCreatedUtc(string folder)
    {
        string name = Path.GetFileName(folder);
        int separator = name.IndexOf('_');
        string stamp = separator > 0 ? name[..separator] : name;
        if (DateTimeOffset.TryParseExact(stamp, TimestampFormat, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var created))
            return created;
        return new DateTimeOffset(Directory.GetLastWriteTimeUtc(folder), TimeSpan.Zero);
    }

    // ---- paths ----

    /// <summary>An absolute folder path with its trailing separator removed, so every comparison sees one
    /// spelling.</summary>
    private static string RequireAbsoluteDirectory(string path, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("An absolute folder path is required.", parameterName);
        if (!Path.IsPathFullyQualified(path))
            throw new ArgumentException($"'{path}' must be an absolute folder path.", parameterName);
        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new ArgumentException($"'{path}' is not a usable folder path: {ex.Message}", parameterName, ex);
        }
    }

    /// <summary>An absolute folder that currently holds a valid-looking package; the package is not decoded
    /// here, so the caller's own validation reports a damaged one.</summary>
    private static string RequireProjectFolder(string path, string parameterName)
    {
        string folder = RequireAbsoluteDirectory(path, parameterName);
        if (!ProjectStore.IsProjectDirectory(folder))
            throw new ArgumentException(
                $"{folder} is not a Compositor project folder (no {ProjectStore.ManifestFileName}).", parameterName);
        return folder;
    }

    /// <summary>Whether one folder is the other or sits inside it, in either direction.</summary>
    private static bool PathsOverlap(string first, string second) =>
        string.Equals(first, second, StringComparison.OrdinalIgnoreCase)
        || IsUnder(first, second)
        || IsUnder(second, first);

    /// <summary>Whether <paramref name="candidate"/> sits inside <paramref name="parent"/>; the comparison is
    /// case-insensitive because these are Windows folder paths.</summary>
    private static bool IsUnder(string candidate, string parent)
    {
        string prefix = parent.EndsWith(Path.DirectorySeparatorChar)
            ? parent
            : parent + Path.DirectorySeparatorChar;
        return candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    // ---- cleanup ----

    /// <summary>Deletes a folder and its contents, ignoring the locked-file refusal that must not fail a
    /// backup or a restore.</summary>
    private static void TryDeleteDirectory(string path)
    {
        if (string.IsNullOrEmpty(path)) return;
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A locked folder is left for the next run; it never blocks the caller's result.
        }
    }

    /// <summary>Moves a folder back into place when a restore has to roll back.</summary>
    private static void TryMoveDirectory(string source, string destination)
    {
        try
        {
            Directory.Move(source, destination);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The previous destination stays under its marker name rather than being lost.
        }
    }
}
