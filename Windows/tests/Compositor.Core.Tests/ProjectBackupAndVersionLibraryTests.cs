using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// Milestones of a <c>.comp</c> package: a complete copy under a timestamped name, a cap that trims the
/// oldest copies of the same project without touching another project's, a listing that orders newest first
/// and reports a damaged copy as invalid, a restore that round-trips the package and leaves no working files
/// behind, and the refusals that keep a bad backup or a nested destination from destroying work.
/// </summary>
public sealed class ProjectBackupAndVersionLibraryTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "compositor-backup-tests",
        Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(root, recursive: true); }
        catch (DirectoryNotFoundException) { }
    }

    private string BackupRoot => Path.Combine(root, "backups");

    // ---- fixtures ----

    /// <summary>A one-layer manifest that validates: an 8x8 image layer pinned to the canvas corner.</summary>
    private static ProjectManifest SingleLayerManifest(Guid layerId, string layerName, int width = 8, int height = 8) => new()
    {
        DocumentId = Guid.NewGuid(),
        Width = width,
        Height = height,
        ActiveLayerId = layerId,
        Layers =
        [
            new ProjectLayerRecord
            {
                Id = layerId,
                Name = layerName,
                IsVisible = true,
                ImageFile = ProjectValidator.Uuid(layerId) + ".png",
                Transform = new LayerTransform { Origin = new PointD(0, 0), Size = new SizeD(width, height) },
            },
        ],
    };

    private static Surface SolidSurface(int width, int height, byte red, byte green, byte blue)
    {
        var surface = new Surface(width, height);
        for (int row = 0; row < height; row++)
        {
            for (int column = 0; column < width; column++)
            {
                int index = row * surface.Stride + column * 4;
                surface.Pixels[index] = red;
                surface.Pixels[index + 1] = green;
                surface.Pixels[index + 2] = blue;
                surface.Pixels[index + 3] = 255;
            }
        }
        return surface;
    }

    /// <summary>Writes a real package through <see cref="ProjectStore.SaveAsync"/>, so a backup copies PNGs
    /// the same way the app leaves them on disk.</summary>
    private async Task<string> WriteProjectAsync(string folderName, string layerName, byte tone)
    {
        string path = Path.Combine(root, folderName);
        var id = Guid.NewGuid();
        await ProjectStore.SaveAsync(new ProjectSnapshot
        {
            Manifest = SingleLayerManifest(id, layerName),
            Images = new Dictionary<Guid, Surface> { [id] = SolidSurface(8, 8, tone, 0, 0) },
            Masks = new Dictionary<Guid, MaskSurface>(),
        }, path);
        return path;
    }

    /// <summary>Edits the saved project in place, standing in for the change a milestone has to survive.</summary>
    private static async Task RenameLayerAsync(string projectPath, string layerName)
    {
        var snapshot = await ProjectStore.LoadAsync(projectPath);
        snapshot.Manifest.Layers[0].Name = layerName;
        await ProjectStore.SaveAsync(snapshot, projectPath);
    }

    // ---- creating ----

    [Fact]
    public async Task CreateBackupCopiesTheWholePackageAndDescribesIt()
    {
        string project = await WriteProjectAsync("film.comp", "Backdrop", 0x10);
        DateTimeOffset before = DateTimeOffset.UtcNow.AddSeconds(-1);

        var entry = await ProjectBackupAndVersionLibrary.CreateBackupAsync(project, BackupRoot, "First cut");

        Assert.True(entry.IsValid);
        Assert.Equal("First cut", entry.Label);
        Assert.Equal(1, entry.LayerCount);
        long diskBytes = Directory.EnumerateFiles(entry.BackupPath, "*", SearchOption.AllDirectories)
            .Sum(path => new FileInfo(path).Length);
        Assert.Equal(diskBytes, entry.TotalBytes);
        Assert.True(entry.TotalBytes > 0);
        Assert.InRange(entry.CreatedUtc, before, DateTimeOffset.UtcNow.AddSeconds(2));
        Assert.True(Directory.Exists(entry.BackupPath));
        Assert.NotEqual(Path.GetFullPath(project), Path.GetFullPath(entry.BackupPath));
        Assert.StartsWith(Path.GetFullPath(BackupRoot) + Path.DirectorySeparatorChar, entry.BackupPath,
            StringComparison.OrdinalIgnoreCase);
        Assert.Contains("first-cut", Path.GetFileName(entry.BackupPath));
        Assert.True(File.Exists(Path.Combine(entry.BackupPath, ProjectStore.ManifestFileName)));
        Assert.NotEmpty(Directory.EnumerateFiles(
            Path.Combine(entry.BackupPath, ProjectStore.ImagesFolderName), "*.png"));
        Assert.True(File.Exists(Path.Combine(entry.BackupPath, ProjectBackupAndVersionLibrary.MetadataFileName)));

        var copy = await ProjectStore.LoadAsync(entry.BackupPath);
        Assert.Equal("Backdrop", copy.Manifest.Layers[0].Name);
        Assert.Equal(8, copy.Images[copy.Manifest.Layers[0].Id].Width);

        // The label is optional: without one the milestone is filed as manual.
        var unlabeled = await ProjectBackupAndVersionLibrary.CreateBackupAsync(project, BackupRoot);
        Assert.Equal("manual", unlabeled.Label);
        Assert.Contains("manual", Path.GetFileName(unlabeled.BackupPath));

        // A label keeps its exact text while the folder name reduces it to path-safe characters.
        var punctuated = await ProjectBackupAndVersionLibrary.CreateBackupAsync(project, BackupRoot, "v1.2 / final?");
        Assert.Equal("v1.2 / final?", punctuated.Label);
        Assert.Contains("v1-2-final", Path.GetFileName(punctuated.BackupPath));
    }

    [Fact]
    public async Task RetentionKeepsTheNewestBackupsAndDeletesTheOldest()
    {
        string project = await WriteProjectAsync("film.comp", "Backdrop", 0x20);
        var created = new List<ProjectBackupEntry>();
        for (int index = 0; index < 4; index++)
        {
            if (index > 0) await Task.Delay(10);
            created.Add(await ProjectBackupAndVersionLibrary.CreateBackupAsync(
                project, BackupRoot, $"Pass {index}", maxRetainedBackups: 2));
        }

        var listed = await ProjectBackupAndVersionLibrary.ListBackupsAsync(BackupRoot);

        Assert.Equal(2, listed.Count);
        Assert.Contains(created[2].BackupPath, listed.Select(entry => entry.BackupPath));
        Assert.Contains(created[3].BackupPath, listed.Select(entry => entry.BackupPath));
        Assert.False(Directory.Exists(created[0].BackupPath));
        Assert.False(Directory.Exists(created[1].BackupPath));
    }

    [Fact]
    public async Task RetentionLeavesAnotherProjectsBackupsAlone()
    {
        string firstProject = await WriteProjectAsync("first.comp", "First", 0x30);
        string secondProject = await WriteProjectAsync("second.comp", "Second", 0x31);
        var other = await ProjectBackupAndVersionLibrary.CreateBackupAsync(secondProject, BackupRoot, "Other project");

        for (int index = 0; index < 3; index++)
        {
            if (index > 0) await Task.Delay(10);
            await ProjectBackupAndVersionLibrary.CreateBackupAsync(
                firstProject, BackupRoot, $"First {index}", maxRetainedBackups: 1);
        }

        Assert.True(Directory.Exists(other.BackupPath));
        var listed = await ProjectBackupAndVersionLibrary.ListBackupsAsync(BackupRoot);
        Assert.Equal(2, listed.Count);
        Assert.Contains(other.BackupPath, listed.Select(entry => entry.BackupPath));
    }

    [Fact]
    public async Task ABackupRootMayBeAParentFolderWithoutListingOrdinaryProjects()
    {
        string project = await WriteProjectAsync("film.comp", "Backdrop", 0x35);
        string neighbour = await WriteProjectAsync("neighbour.comp", "Other", 0x36);

        var entry = await ProjectBackupAndVersionLibrary.CreateBackupAsync(project, root, "Sibling folder");
        var listed = await ProjectBackupAndVersionLibrary.ListBackupsAsync(root);

        Assert.Contains(entry.BackupPath, listed.Select(item => item.BackupPath));
        Assert.DoesNotContain(listed, item =>
            string.Equals(item.BackupPath, Path.GetFullPath(neighbour), StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(listed, item =>
            string.Equals(item.BackupPath, Path.GetFullPath(project), StringComparison.OrdinalIgnoreCase));
    }

    // ---- listing ----

    [Fact]
    public async Task ListVerifiesEachBackupOrdersNewestFirstAndSkipsNonPackages()
    {
        string project = await WriteProjectAsync("film.comp", "Backdrop", 0x40);
        var first = await ProjectBackupAndVersionLibrary.CreateBackupAsync(project, BackupRoot, "First");
        await Task.Delay(10);
        var second = await ProjectBackupAndVersionLibrary.CreateBackupAsync(project, BackupRoot, "Second");

        // A folder that is not a package is not a backup, and neither is an empty root.
        Directory.CreateDirectory(Path.Combine(BackupRoot, "notes"));
        Assert.Empty(await ProjectBackupAndVersionLibrary.ListBackupsAsync(Path.Combine(root, "absent")));

        // A package whose artwork is gone still lists, but as invalid and with no layer count.
        string broken = Path.Combine(BackupRoot, "20200101-000000-000_broken");
        Directory.CreateDirectory(Path.Combine(broken, ProjectStore.ImagesFolderName));
        var brokenManifest = SingleLayerManifest(Guid.NewGuid(), "Missing art");
        await File.WriteAllTextAsync(Path.Combine(broken, ProjectStore.ManifestFileName),
            ManifestJson.Serialize(brokenManifest));

        var entries = await ProjectBackupAndVersionLibrary.ListBackupsAsync(BackupRoot);

        Assert.Equal(3, entries.Count);
        Assert.DoesNotContain(entries, entry => Path.GetFileName(entry.BackupPath) == "notes");
        Assert.Equal(second.BackupPath, entries[0].BackupPath);
        Assert.Equal(first.BackupPath, entries[1].BackupPath);
        Assert.True(entries[0].IsValid);
        Assert.Equal(1, entries[0].LayerCount);
        var brokenEntry = entries.Single(entry => Path.GetFileName(entry.BackupPath) == "20200101-000000-000_broken");
        Assert.False(brokenEntry.IsValid);
        Assert.Equal(0, brokenEntry.LayerCount);
        Assert.Equal("broken", brokenEntry.Label);
        Assert.False(await ProjectBackupAndVersionLibrary.VerifyBackupAsync(broken));
        Assert.True(await ProjectBackupAndVersionLibrary.VerifyBackupAsync(second.BackupPath));
    }

    // ---- restoring ----

    [Fact]
    public async Task RestoreBringsBackTheMilestoneAndLeavesNoWorkingFiles()
    {
        string project = await WriteProjectAsync("film.comp", "Before", 0x50);
        var backup = await ProjectBackupAndVersionLibrary.CreateBackupAsync(project, BackupRoot, "Before the grade");
        await RenameLayerAsync(project, "After");

        var restored = await ProjectBackupAndVersionLibrary.RestoreBackupAsync(backup.BackupPath, project);

        Assert.True(restored.IsValid);
        Assert.Equal(Path.GetFullPath(project), Path.GetFullPath(restored.BackupPath));
        Assert.Equal("Before the grade", restored.Label);
        Assert.Equal(backup.CreatedUtc, restored.CreatedUtc);
        var reloaded = await ProjectStore.LoadAsync(project);
        Assert.Equal("Before", reloaded.Manifest.Layers[0].Name);
        Assert.False(File.Exists(Path.Combine(project, ProjectBackupAndVersionLibrary.MetadataFileName)));

        string parent = Path.GetDirectoryName(Path.GetFullPath(project))!;
        Assert.DoesNotContain(Directory.EnumerateFileSystemEntries(parent), path =>
        {
            string name = Path.GetFileName(path);
            return name.Contains(".restoring-", StringComparison.Ordinal)
                || name.Contains(".replaced-", StringComparison.Ordinal);
        });

        // A restore also creates a destination that does not exist yet, and the backup itself survives it.
        string fresh = Path.Combine(root, "restored.comp");
        var created = await ProjectBackupAndVersionLibrary.RestoreBackupAsync(backup.BackupPath, fresh);
        Assert.Equal(Path.GetFullPath(fresh), Path.GetFullPath(created.BackupPath));
        Assert.True(ProjectStore.IsProjectDirectory(fresh));
        Assert.True(ProjectStore.IsProjectDirectory(backup.BackupPath));
    }

    [Fact]
    public async Task RestoreRefusesAnInvalidBackupAndLeavesTheTargetUntouched()
    {
        string project = await WriteProjectAsync("film.comp", "Before", 0x60);
        var backup = await ProjectBackupAndVersionLibrary.CreateBackupAsync(project, BackupRoot, "Milestone");
        await RenameLayerAsync(project, "After");
        Directory.Delete(Path.Combine(backup.BackupPath, ProjectStore.ImagesFolderName), recursive: true);

        await Assert.ThrowsAsync<ProjectFormatException>(() =>
            ProjectBackupAndVersionLibrary.RestoreBackupAsync(backup.BackupPath, project));

        var reloaded = await ProjectStore.LoadAsync(project);
        Assert.Equal("After", reloaded.Manifest.Layers[0].Name);
    }

    [Fact]
    public async Task RestoreRefusesDestinationsThatOverlapTheBackup()
    {
        string project = await WriteProjectAsync("film.comp", "Backdrop", 0x70);
        var backup = await ProjectBackupAndVersionLibrary.CreateBackupAsync(project, BackupRoot, "Milestone");

        await Assert.ThrowsAsync<ArgumentException>(() =>
            ProjectBackupAndVersionLibrary.RestoreBackupAsync(backup.BackupPath,
                Path.Combine(backup.BackupPath, "nested.comp")));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            ProjectBackupAndVersionLibrary.RestoreBackupAsync(backup.BackupPath, BackupRoot));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            ProjectBackupAndVersionLibrary.RestoreBackupAsync(backup.BackupPath, backup.BackupPath));

        Assert.True(ProjectStore.IsProjectDirectory(backup.BackupPath));
    }

    [Fact]
    public async Task RestoreRefusesAFolderThatIsNeitherAProjectNorEmpty()
    {
        string project = await WriteProjectAsync("film.comp", "Backdrop", 0x71);
        var backup = await ProjectBackupAndVersionLibrary.CreateBackupAsync(project, BackupRoot, "Milestone");
        string occupied = Path.Combine(root, "occupied");
        Directory.CreateDirectory(occupied);
        await File.WriteAllTextAsync(Path.Combine(occupied, "notes.txt"), "keep me");

        await Assert.ThrowsAsync<ArgumentException>(() =>
            ProjectBackupAndVersionLibrary.RestoreBackupAsync(backup.BackupPath, occupied));

        Assert.Equal("keep me", await File.ReadAllTextAsync(Path.Combine(occupied, "notes.txt")));
    }

    // ---- refusals ----

    [Fact]
    public async Task CreateRefusesBadFoldersBadRootsAndBadRetention()
    {
        string project = await WriteProjectAsync("film.comp", "Backdrop", 0x80);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            ProjectBackupAndVersionLibrary.CreateBackupAsync(Path.Combine(root, "missing.comp"), BackupRoot));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            ProjectBackupAndVersionLibrary.CreateBackupAsync("relative.comp", BackupRoot));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            ProjectBackupAndVersionLibrary.CreateBackupAsync(project, "relative-backups"));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            ProjectBackupAndVersionLibrary.CreateBackupAsync(project, Path.Combine(project, "backups")));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            ProjectBackupAndVersionLibrary.CreateBackupAsync(project, BackupRoot, maxRetainedBackups: 0));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            ProjectBackupAndVersionLibrary.CreateBackupAsync(project, BackupRoot,
                maxRetainedBackups: ProjectBackupAndVersionLibrary.MaximumRetainedBackups + 1));

        Assert.Empty(await ProjectBackupAndVersionLibrary.ListBackupsAsync(BackupRoot));
    }
}
