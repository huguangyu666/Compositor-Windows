using System.Text.Json.Nodes;
using Xunit;

namespace Compositor.Core.Tests;

public sealed class ProjectVersionLibraryTests
{
    [Fact]
    public async Task CreateVersionCopiesThePackageAndWritesReviewPreviewAndMetadata()
    {
        string root = Path.Combine(Path.GetTempPath(), "compositor-version-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string project = Path.Combine(root, "Film.comp");
            await ProjectStore.SaveAsync(Snapshot(), project);
            string preview = Path.Combine(root, "preview.mp4");
            await File.WriteAllBytesAsync(preview, [1, 2, 3, 4]);
            var metadata = new JsonObject
            {
                ["modelName"] = "deepseek-v4.1-flash",
                ["selectionReason"] = "first candidate",
            };

            var first = await ProjectVersionLibrary.CreateVersionAsync(
                project, metadata, "{\"findings\":[]}", preview);
            var second = await ProjectVersionLibrary.CreateVersionAsync(
                project, new JsonObject(), "{\"findings\":[]}", preview);

            Assert.Equal("0001", first.VersionId);
            Assert.Equal("0002", second.VersionId);
            Assert.True(File.Exists(Path.Combine(first.VersionPath, "manifest.json")));
            Assert.True(File.Exists(Path.Combine(first.VersionPath, "review.json")));
            Assert.True(File.Exists(Path.Combine(first.VersionPath, "preview.mp4")));
            Assert.True(File.Exists(Path.Combine(first.VersionPath, "version.json")));
            var loaded = await ProjectStore.LoadAsync(first.VersionPath);
            Assert.Equal(2, loaded.Manifest.Width);
            Assert.Equal("first candidate", first.Metadata["selectionReason"]!.GetValue<string>());
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task RestoreVersionReplacesTheProjectWithTheSameSemanticManifest()
    {
        string root = Path.Combine(Path.GetTempPath(), "compositor-version-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string project = Path.Combine(root, "Film.comp");
            await ProjectStore.SaveAsync(Snapshot(), project);
            string preview = Path.Combine(root, "preview.mp4");
            await File.WriteAllBytesAsync(preview, [1, 2, 3, 4]);
            var version = await ProjectVersionLibrary.CreateVersionAsync(
                project, new JsonObject(), "{\"findings\":[]}", preview);
            var changed = await ProjectStore.LoadAsync(project);
            changed.Manifest.Layers[0].Name = "Changed";
            await ProjectStore.SaveAsync(changed, project);

            await ProjectVersionLibrary.RestoreVersionAsync(version.VersionPath, project);

            var restored = await ProjectStore.LoadAsync(project);
            var original = await ProjectStore.LoadAsync(version.VersionPath);
            Assert.Equal(ManifestJson.Serialize(original.Manifest), ManifestJson.Serialize(restored.Manifest));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task CompareVersionsReportsStructuralChangesBetweenCandidates()
    {
        string root = Path.Combine(Path.GetTempPath(), "compositor-version-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string project = Path.Combine(root, "Film.comp");
            await ProjectStore.SaveAsync(Snapshot(), project);
            string preview = Path.Combine(root, "preview.mp4");
            await File.WriteAllBytesAsync(preview, [1, 2, 3, 4]);
            var first = await ProjectVersionLibrary.CreateVersionAsync(project, new JsonObject(), "{}", preview);
            var changed = await ProjectStore.LoadAsync(project);
            changed.Manifest.Layers[0].Name = "Renamed";
            await ProjectStore.SaveAsync(changed, project);
            var second = await ProjectVersionLibrary.CreateVersionAsync(project, new JsonObject(), "{}", preview);

            var diff = await ProjectVersionLibrary.CompareVersionsAsync(first.VersionPath, second.VersionPath);

            Assert.True(diff.HasChanges);
            Assert.Contains(diff.ModifiedLayers, layer => layer.Name == "Renamed"
                && layer.Changes.Any(change => change.Field == "name"));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    private static ProjectSnapshot Snapshot()
    {
        var id = Guid.Parse("11111111-1111-4111-8111-111111111111");
        var surface = new Surface(2, 2);
        for (int i = 0; i < surface.Pixels.Length; i += 4)
        {
            surface.Pixels[i] = 255;
            surface.Pixels[i + 3] = 255;
        }
        return new ProjectSnapshot
        {
            Manifest = new ProjectManifest
            {
                DocumentId = Guid.NewGuid(),
                Width = 2,
                Height = 2,
                ActiveLayerId = id,
                Layers =
                [
                    new ProjectLayerRecord
                    {
                        Id = id,
                        Name = "Layer",
                        IsVisible = true,
                        ImageFile = ProjectValidator.Uuid(id) + ".png",
                        Transform = new LayerTransform { Origin = new PointD(0, 0), Size = new SizeD(2, 2) },
                    },
                ],
            },
            Images = new Dictionary<Guid, Surface> { [id] = surface },
            Masks = new Dictionary<Guid, MaskSurface>(),
        };
    }
}
