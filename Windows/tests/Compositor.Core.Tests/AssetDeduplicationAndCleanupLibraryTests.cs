using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// The asset audit and the two slim-down cleanups: the orphan an asset table can hold without any
/// layer naming it, content-identical copies found by SHA-256, the layer references a fold has to
/// repoint, the single Undo each cleanup publishes, and the empty or unsafe documents both refuse.
/// </summary>
public sealed class AssetDeduplicationAndCleanupLibraryTests
{
    // ---- fixtures ----

    /// <summary>A document with one opaque white layer covering the canvas.</summary>
    private static EditorDocument Document(int width = 64, int height = 48) => EditorDocument.Create(width, height);

    /// <summary>An opaque surface: every pixel fully covered, which is what allows a copy to be folded.</summary>
    private static Surface Opaque(int width, int height)
    {
        var surface = new Surface(width, height);
        for (int offset = 3; offset < surface.Pixels.Length; offset += 4) surface.Pixels[offset] = byte.MaxValue;
        return surface;
    }

    /// <summary>A surface with transparency, so stacking two copies would change the frame.</summary>
    private static Surface Translucent(int width, int height) => new(width, height);

    private static ProjectLayerRecord RasterLayer(Guid id, int width, int height, string name = "Picture") => new()
    {
        Id = id,
        Name = name,
        IsVisible = true,
        Opacity = 1,
        BlendMode = LayerBlendMode.Normal,
        IsGroup = false,
        ImageFile = ProjectValidator.Uuid(id) + ".png",
        Transform = new LayerTransform { Origin = new PointD(0, 0), Size = new SizeD(width, height) },
    };

    private static ProjectSnapshot Snapshot(ProjectManifest manifest, Dictionary<Guid, Surface>? images = null,
        Dictionary<Guid, MaskSurface>? masks = null) => new()
        {
            Manifest = manifest,
            Images = images ?? new Dictionary<Guid, Surface>(),
            Masks = masks ?? new Dictionary<Guid, MaskSurface>(),
        };

    // ---- the audit ----

    [Fact]
    public void TheAuditMeasuresEveryAssetTheTableHolds()
    {
        var document = Document();
        var layerId = Assert.Single(document.Snapshot.Manifest.Layers).Id;

        var report = AssetDeduplicationAndCleanupLibrary.AuditAssets(document.Snapshot);

        Assert.Equal(1, report.TotalAssetCount);
        Assert.Equal(64L * 48 * 4, report.EstimatedMemoryBytes);
        Assert.Equal(0, report.MissingAssetCount);
        Assert.Empty(report.OrphanAssets);
        Assert.Empty(report.DuplicateGroups);
        Assert.True(report.IsClean);
        Assert.Equal(0, report.PotentialSavingsBytes);

        var asset = Assert.Single(document.Snapshot.Images);
        Assert.Equal(layerId, asset.Key);
        Assert.Equal(64, asset.Value.Width);
    }

    [Fact]
    public void AnAssetTheSnapshotHoldsNoRasterForIsReportedAsMissing()
    {
        var id = Guid.NewGuid();
        var manifest = new ProjectManifest
        {
            DocumentId = Guid.NewGuid(),
            Width = 32,
            Height = 24,
            ActiveLayerId = id,
            Layers = [RasterLayer(id, 32, 24)],
        };

        var report = AssetDeduplicationAndCleanupLibrary.AuditAssets(Snapshot(manifest));

        Assert.Equal(0, report.TotalAssetCount);
        Assert.Equal(1, report.MissingAssetCount);
        Assert.Equal(0, report.EstimatedMemoryBytes);
        Assert.True(report.IsClean);
    }

    [Fact]
    public void AnEntryNoLayerReferencesIsAnOrphanAndIsPrunedInOneUndo()
    {
        var id = Guid.NewGuid();
        var stale = Guid.NewGuid();
        var manifest = new ProjectManifest
        {
            DocumentId = Guid.NewGuid(),
            Width = 32,
            Height = 24,
            ActiveLayerId = id,
            Layers = [RasterLayer(id, 32, 24)],
        };
        var document = new EditorDocument(Snapshot(manifest, new Dictionary<Guid, Surface>
        {
            [id] = Opaque(32, 24),
            [stale] = new Surface(8, 8),
        }));

        var report = AssetDeduplicationAndCleanupLibrary.AuditAssets(document.Snapshot);
        Assert.Equal(2, report.TotalAssetCount);
        Assert.Equal(1, report.OrphanAssetCount);
        Assert.Equal(8L * 8 * 4, report.OrphanBytes);
        Assert.Equal(8L * 8 * 4, report.PotentialSavingsBytes);
        var orphan = Assert.Single(report.OrphanAssets);
        Assert.Equal(stale, orphan.LayerId);
        Assert.Equal(RasterAssetKind.Image, orphan.Kind);
        Assert.Equal("", orphan.FileName);
        Assert.True(orphan.IsOrphaned);
        Assert.Empty(report.DuplicateGroups);
        Assert.False(report.IsClean);

        var result = AssetDeduplicationAndCleanupLibrary.PruneOrphanAssets(document);

        Assert.True(result.Applied);
        Assert.Equal(1, result.RemovedAssetCount);
        Assert.Equal(0, result.RemovedLayerCount);
        Assert.Equal(8L * 8 * 4, result.FreedBytes);
        Assert.Equal(stale, Assert.Single(result.RemovedLayerIds));
        Assert.False(document.Snapshot.Images.ContainsKey(stale));
        Assert.True(document.Snapshot.Images.ContainsKey(id));
        ProjectValidator.Validate(document.Snapshot.Manifest);
        Assert.True(AssetDeduplicationAndCleanupLibrary.AuditAssets(document.Snapshot).IsClean);

        Assert.True(document.Undo());
        Assert.True(document.Snapshot.Images.ContainsKey(stale));
        Assert.Equal(2, document.Snapshot.Images.Count);
    }

    [Fact]
    public void AMaskWhoseLayerLostItsMaskReferenceIsPrunedToo()
    {
        var document = Document(32, 24);
        var id = Assert.Single(document.Snapshot.Manifest.Layers).Id;
        var snapshot = new ProjectSnapshot
        {
            Manifest = document.Snapshot.Manifest,
            Images = new Dictionary<Guid, Surface>(document.Snapshot.Images),
            Masks = new Dictionary<Guid, MaskSurface> { [id] = MaskSurface.Solid(true) },
        };
        var orphaned = new EditorDocument(snapshot);

        var report = AssetDeduplicationAndCleanupLibrary.AuditAssets(orphaned.Snapshot);
        Assert.Equal(2, report.TotalAssetCount);
        var orphan = Assert.Single(report.OrphanAssets);
        Assert.Equal(RasterAssetKind.Mask, orphan.Kind);
        Assert.Equal(1L, orphan.ByteCount);

        var result = AssetDeduplicationAndCleanupLibrary.PruneOrphanAssets(orphaned);

        Assert.True(result.Applied);
        Assert.Equal(1, result.RemovedAssetCount);
        Assert.Empty(orphaned.Snapshot.Masks);
        Assert.Single(orphaned.Snapshot.Images);
        ProjectValidator.Validate(orphaned.Snapshot.Manifest);
    }

    // ---- duplicate detection and folding ----

    [Fact]
    public void ACopiedLayerIsOneDuplicateGroupWithTheOriginalAsCanonical()
    {
        var document = Document();
        var canonical = Assert.Single(document.Snapshot.Manifest.Layers).Id;
        var copy = Assert.Single(document.DuplicateLayers([canonical]));

        var report = AssetDeduplicationAndCleanupLibrary.AuditAssets(document.Snapshot);

        var group = Assert.Single(report.DuplicateGroups);
        Assert.Equal(RasterAssetKind.Image, group.Kind);
        Assert.Equal(canonical, group.Canonical.LayerId);
        Assert.Equal(copy.Id, Assert.Single(group.Copies).LayerId);
        Assert.Equal(2, group.AssetCount);
        Assert.Equal(DuplicateFoldStatus.Foldable, group.Status);
        Assert.True(group.CanFold);
        Assert.Equal(64L * 48 * 4, group.RedundantBytes);
        Assert.Equal(64L * 48 * 4, group.FoldableBytes);
        Assert.Equal(1, report.DuplicateAssetCount);
        Assert.Equal(1, report.FoldableGroupCount);
        Assert.Equal(64L * 48 * 4, report.PotentialSavingsBytes);
        Assert.Equal(2, report.TotalAssetCount);
        Assert.Equal(2 * 64L * 48 * 4, report.EstimatedMemoryBytes);
    }

    [Fact]
    public void IdenticalCopiesAreFoldedIntoOneAssetInOneUndo()
    {
        var document = Document();
        var canonical = Assert.Single(document.Snapshot.Manifest.Layers).Id;
        var copy = Assert.Single(document.DuplicateLayers([canonical]));
        Assert.Equal(copy.Id, document.Snapshot.Manifest.ActiveLayerId);

        var result = AssetDeduplicationAndCleanupLibrary.DeduplicateIdenticalAssets(document);

        Assert.True(result.Applied);
        Assert.Equal(1, result.RemovedLayerCount);
        Assert.Equal(1, result.RemovedAssetCount);
        Assert.Equal(64L * 48 * 4, result.FreedBytes);
        Assert.Equal(copy.Id, Assert.Single(result.RemovedLayerIds));
        Assert.Contains("one Undo step", result.Note);
        var survivor = Assert.Single(document.Snapshot.Manifest.Layers);
        Assert.Equal(canonical, survivor.Id);
        Assert.Single(document.Snapshot.Images);
        Assert.Equal(canonical, document.Snapshot.Manifest.ActiveLayerId);
        ProjectValidator.Validate(document.Snapshot.Manifest);
        Assert.True(AssetDeduplicationAndCleanupLibrary.AuditAssets(document.Snapshot).IsClean);

        // A second pass has nothing left to fold and publishes no history step.
        Guid history = document.CurrentHistoryId;
        Assert.False(AssetDeduplicationAndCleanupLibrary.DeduplicateIdenticalAssets(document).Applied);
        Assert.Equal(history, document.CurrentHistoryId);

        Assert.True(document.Undo());
        Assert.Equal(2, document.Snapshot.Manifest.Layers.Count);
        Assert.Equal(2, document.Snapshot.Images.Count);
        Assert.Equal(copy.Id, document.Snapshot.Manifest.ActiveLayerId);
    }

    [Fact]
    public void EveryCopyOfAThreeDeepStackIsFolded()
    {
        var document = Document();
        var canonical = Assert.Single(document.Snapshot.Manifest.Layers).Id;
        var first = Assert.Single(document.DuplicateLayers([canonical]));
        var second = Assert.Single(document.DuplicateLayers([canonical]));

        var report = AssetDeduplicationAndCleanupLibrary.AuditAssets(document.Snapshot);
        var group = Assert.Single(report.DuplicateGroups);
        Assert.Equal(3, group.AssetCount);
        Assert.Equal(2, group.FoldableLayerIds.Count);
        Assert.Contains(first.Id, group.FoldableLayerIds);
        Assert.Contains(second.Id, group.FoldableLayerIds);

        var result = AssetDeduplicationAndCleanupLibrary.DeduplicateIdenticalAssets(document);

        Assert.True(result.Applied);
        Assert.Equal(2, result.RemovedLayerCount);
        Assert.Equal(canonical, Assert.Single(document.Snapshot.Manifest.Layers).Id);
        ProjectValidator.Validate(document.Snapshot.Manifest);
        Assert.True(document.Undo());
        Assert.Equal(3, document.Snapshot.Manifest.Layers.Count);
    }

    [Fact]
    public void AFoldedCopyRepointsTheClippingMaskThatReadIt()
    {
        var document = Document();
        var canonical = Assert.Single(document.Snapshot.Manifest.Layers).Id;
        var copy = Assert.Single(document.DuplicateLayers([canonical]));
        var clipped = Assert.IsType<ProjectLayerRecord>(document.AddBlankLayer());
        clipped.MaskSourceId = copy.Id;

        var result = AssetDeduplicationAndCleanupLibrary.DeduplicateIdenticalAssets(document);

        Assert.True(result.Applied);
        Assert.Equal(1, result.RemovedLayerCount);
        Assert.Equal(1, result.RedirectedReferenceCount);
        Assert.DoesNotContain(document.Snapshot.Manifest.Layers, layer => layer.Id == copy.Id);
        var survivor = document.Snapshot.Manifest.Layers.Single(layer => layer.Id == clipped.Id);
        Assert.Equal(canonical, survivor.MaskSourceId);
        ProjectValidator.Validate(document.Snapshot.Manifest);

        Assert.True(document.Undo());
        Assert.Equal(copy.Id, document.Snapshot.Manifest.Layers.Single(layer => layer.Id == clipped.Id).MaskSourceId);
        Assert.Equal(3, document.Snapshot.Manifest.Layers.Count);
    }

    [Fact]
    public void ATranslucentCopyIsReportedButNeverFolded()
    {
        var document = Document();
        var canonical = Assert.Single(document.Snapshot.Manifest.Layers).Id;
        Assert.True(document.ReplaceLayerImage(canonical, Translucent(64, 48), null));
        var copy = Assert.Single(document.DuplicateLayers([canonical]));

        var report = AssetDeduplicationAndCleanupLibrary.AuditAssets(document.Snapshot);

        var group = Assert.Single(report.DuplicateGroups);
        Assert.Equal(DuplicateFoldStatus.TooTransparent, group.Status);
        Assert.False(group.CanFold);
        Assert.Empty(group.FoldableLayerIds);
        Assert.Equal(64L * 48 * 4, group.RedundantBytes);
        Assert.Equal(0, group.FoldableBytes);
        Assert.Equal(0, report.PotentialSavingsBytes);
        Assert.Equal(1, report.DuplicateAssetCount);
        Assert.Contains("transparency", group.Reason);

        Guid history = document.CurrentHistoryId;
        var result = AssetDeduplicationAndCleanupLibrary.DeduplicateIdenticalAssets(document);

        Assert.False(result.Applied);
        Assert.Equal(history, document.CurrentHistoryId);
        Assert.Equal(2, document.Snapshot.Manifest.Layers.Count);
        Assert.Contains(document.Snapshot.Manifest.Layers, layer => layer.Id == copy.Id);
    }

    [Fact]
    public void ACopyPlacedElsewhereIsReportedButNeverFolded()
    {
        var document = Document();
        var canonical = Assert.Single(document.Snapshot.Manifest.Layers).Id;
        var copy = Assert.Single(document.DuplicateLayers([canonical]));
        copy.Transform = new LayerTransform { Origin = new PointD(12, 8), Size = copy.Transform.Size };

        var report = AssetDeduplicationAndCleanupLibrary.AuditAssets(document.Snapshot);

        var group = Assert.Single(report.DuplicateGroups);
        Assert.Equal(DuplicateFoldStatus.NotAPlainCopy, group.Status);
        Assert.False(group.CanFold);
        Assert.Contains("placed differently", group.Reason);

        Guid history = document.CurrentHistoryId;
        Assert.False(AssetDeduplicationAndCleanupLibrary.DeduplicateIdenticalAssets(document).Applied);
        Assert.Equal(history, document.CurrentHistoryId);
        Assert.Equal(2, document.Snapshot.Manifest.Layers.Count);
    }

    [Fact]
    public void IdenticalMasksAreGroupedButNeverFolded()
    {
        var document = Document();
        var canonical = Assert.Single(document.Snapshot.Manifest.Layers).Id;
        var copy = Assert.Single(document.DuplicateLayers([canonical]));
        Assert.True(document.ReplaceLayerMask(canonical, MaskSurface.Solid(true), null));
        Assert.True(document.ReplaceLayerMask(copy.Id, MaskSurface.Solid(true), null));

        var report = AssetDeduplicationAndCleanupLibrary.AuditAssets(document.Snapshot);

        var masks = Assert.Single(report.DuplicateGroups, group => group.Kind == RasterAssetKind.Mask);
        Assert.Equal(2, masks.AssetCount);
        Assert.Equal(DuplicateFoldStatus.MaskAsset, masks.Status);
        Assert.False(masks.CanFold);
        Assert.Empty(masks.FoldableLayerIds);
        Assert.Contains("coverage", masks.Reason);
        Assert.Equal(2, report.DuplicateAssetCount);
        Assert.Equal(4, report.TotalAssetCount);
        Assert.Equal(2 * 64L * 48 * 4 + 2, report.EstimatedMemoryBytes);

        Assert.False(AssetDeduplicationAndCleanupLibrary.DeduplicateIdenticalAssets(document).Applied);
        Assert.Equal(2, document.Snapshot.Masks.Count);
    }

    [Fact]
    public void ACopyWithAnotherLayerBetweenThemIsReportedButNeverFolded()
    {
        var document = Document();
        var canonical = Assert.Single(document.Snapshot.Manifest.Layers).Id;
        var copy = Assert.Single(document.DuplicateLayers([canonical]));
        Assert.True(document.SetActiveLayer(canonical));
        var between = Assert.IsType<ProjectLayerRecord>(document.AddBlankLayer());

        var report = AssetDeduplicationAndCleanupLibrary.AuditAssets(document.Snapshot);

        var group = Assert.Single(report.DuplicateGroups);
        Assert.Equal(2, group.AssetCount);
        Assert.False(group.CanFold);
        Assert.Contains(between.Id, document.Snapshot.Manifest.Layers.Select(layer => layer.Id));
        Assert.Contains("not stacked directly on the canonical layer", group.Reason);

        Guid history = document.CurrentHistoryId;
        Assert.False(AssetDeduplicationAndCleanupLibrary.DeduplicateIdenticalAssets(document).Applied);
        Assert.Equal(history, document.CurrentHistoryId);
        Assert.Contains(document.Snapshot.Manifest.Layers, layer => layer.Id == copy.Id);
    }

    [Fact]
    public void AProtectedCopyIsLeftAloneInsteadOfBeingFolded()
    {
        var document = Document();
        var canonical = Assert.Single(document.Snapshot.Manifest.Layers).Id;
        var copy = Assert.Single(document.DuplicateLayers([canonical]));
        Assert.True(document.SetLayerLocks(copy.Id, LayerLocks.All));

        Assert.True(AssetDeduplicationAndCleanupLibrary.AuditAssets(document.Snapshot).DuplicateGroups[0].CanFold);
        Guid history = document.CurrentHistoryId;
        var result = AssetDeduplicationAndCleanupLibrary.DeduplicateIdenticalAssets(document);

        Assert.False(result.Applied);
        Assert.Contains("protected layer", result.Note);
        Assert.Equal(history, document.CurrentHistoryId);
        Assert.Equal(2, document.Snapshot.Manifest.Layers.Count);
        Assert.Equal(2, document.Snapshot.Images.Count);
    }

    [Fact]
    public void AFoldLeavesTheRenderedFrameByteIdentical()
    {
        var document = Document(48, 32);
        var canonical = Assert.Single(document.Snapshot.Manifest.Layers).Id;
        var picture = new Surface(48, 32);
        for (int y = 0; y < 32; y++)
        {
            for (int x = 0; x < 48; x++)
            {
                int at = y * picture.Stride + x * 4;
                picture.Pixels[at] = (byte)(x * 5);
                picture.Pixels[at + 1] = (byte)(y * 7);
                picture.Pixels[at + 2] = (byte)(x + y);
                picture.Pixels[at + 3] = byte.MaxValue;
            }
        }
        Assert.True(document.ReplaceLayerImage(canonical, picture, null));
        Assert.Single(document.DuplicateLayers([canonical]));
        var before = CompositionPreview.Render(document.Snapshot);

        var result = AssetDeduplicationAndCleanupLibrary.DeduplicateIdenticalAssets(document);

        Assert.True(result.Applied);
        var after = CompositionPreview.Render(document.Snapshot);
        Assert.Equal(before.Width, after.Width);
        Assert.Equal(before.Height, after.Height);
        Assert.Equal(before.Pixels, after.Pixels);
    }

    // ---- refusals ----

    [Fact]
    public void AnEmptyDocumentAuditsAsCleanAndRefusesBothCleanups()
    {
        var manifest = new ProjectManifest
        {
            DocumentId = Guid.NewGuid(),
            Width = 16,
            Height = 16,
            Layers = [],
        };
        var snapshot = Snapshot(manifest);

        var report = AssetDeduplicationAndCleanupLibrary.AuditAssets(snapshot);

        Assert.Equal(0, report.TotalAssetCount);
        Assert.Equal(0, report.EstimatedMemoryBytes);
        Assert.Equal(0, report.MissingAssetCount);
        Assert.Empty(report.OrphanAssets);
        Assert.Empty(report.DuplicateGroups);
        Assert.True(report.IsClean);
        Assert.Equal(0, report.PotentialSavingsBytes);

        var document = new EditorDocument(snapshot);
        Assert.False(AssetDeduplicationAndCleanupLibrary.PruneOrphanAssets(document).Applied);
        Assert.False(AssetDeduplicationAndCleanupLibrary.DeduplicateIdenticalAssets(document).Applied);
        Assert.Equal(0, document.LayerCount);
        Assert.False(document.CanUndo);
        ProjectValidator.Validate(document.Snapshot.Manifest);
    }

    [Fact]
    public void ACleanDocumentPublishesNoHistoryStep()
    {
        var document = Document(32, 24);
        Guid history = document.CurrentHistoryId;

        var prune = AssetDeduplicationAndCleanupLibrary.PruneOrphanAssets(document);
        var deduplicate = AssetDeduplicationAndCleanupLibrary.DeduplicateIdenticalAssets(document);

        Assert.False(prune.Applied);
        Assert.False(deduplicate.Applied);
        Assert.Contains("nothing to prune", prune.Note);
        Assert.Contains("hold the same pixels", deduplicate.Note);
        Assert.Equal(history, document.CurrentHistoryId);
        Assert.False(document.CanUndo);
    }

    [Fact]
    public void TheAuditRefusesANullSnapshot()
    {
        Assert.Throws<ArgumentNullException>(() => AssetDeduplicationAndCleanupLibrary.AuditAssets(null!));
        Assert.Throws<ArgumentNullException>(() => AssetDeduplicationAndCleanupLibrary.PruneOrphanAssets(null!));
        Assert.Throws<ArgumentNullException>(() => AssetDeduplicationAndCleanupLibrary.DeduplicateIdenticalAssets(null!));
    }

    // ---- through a saved package ----

    [Fact]
    public async Task TheFoldedPackageSavesWithoutTheRedundantPng()
    {
        var scene = Document(32, 24);
        var canonical = Assert.Single(scene.Snapshot.Manifest.Layers).Id;
        var copy = Assert.Single(scene.DuplicateLayers([canonical]));
        string root = ScratchRoot();
        try
        {
            string package = Path.Combine(root, "Slim.comp");
            string images = Path.Combine(package, ProjectStore.ImagesFolderName);
            string redundant = Path.Combine(images, ProjectValidator.Uuid(copy.Id) + ".png");
            await ProjectStore.SaveAsync(scene.CaptureSave().Snapshot, package);
            Assert.True(File.Exists(redundant));

            // The tool's own flow: load the package, audit it, slim a detached document, save.
            var loaded = await ProjectStore.LoadAsync(package);
            var before = AssetDeduplicationAndCleanupLibrary.AuditAssets(loaded);
            var group = Assert.Single(before.DuplicateGroups);
            Assert.True(group.CanFold);
            Assert.Equal(32L * 24 * 4, before.PotentialSavingsBytes);

            var document = new EditorDocument(loaded);
            var result = AssetDeduplicationAndCleanupLibrary.DeduplicateIdenticalAssets(document);
            Assert.True(result.Applied);
            ProjectValidator.Validate(document.Snapshot.Manifest);
            await ProjectStore.SaveAsync(document.CaptureSave().Snapshot, package);

            var reopened = await ProjectStore.LoadAsync(package);
            Assert.Equal(canonical, Assert.Single(reopened.Manifest.Layers).Id);
            Assert.Single(reopened.Images);
            Assert.False(File.Exists(redundant));
            Assert.True(AssetDeduplicationAndCleanupLibrary.AuditAssets(reopened).IsClean);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    /// <summary>A scratch folder this process may write: the test output folder, or the temp folder
    /// when the host is sandboxed away from it.</summary>
    private static string ScratchRoot()
    {
        string root = Path.Combine(AppContext.BaseDirectory, "asset-cleanup-scratch", Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(root);
            return root;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Path.Combine(Path.GetTempPath(), "compositor-assets-" + Guid.NewGuid().ToString("N"));
        }
    }
}
