using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Compositor.Core;

/// <summary>
/// The two kinds of raster a document's asset table holds. The manifest pins every asset name to the
/// layer that owns it — <see cref="ProjectLayerRecord.ImageFile"/> is exactly
/// <c>&lt;layer UUID&gt;.png</c> and <see cref="ProjectLayerRecord.MaskFile"/> exactly
/// <c>&lt;layer UUID&gt;.mask.png</c>, both enforced by <see cref="ProjectValidator"/> — so the table
/// is keyed by layer, and one layer can own one asset of each kind.
/// </summary>
public enum RasterAssetKind
{
    /// <summary>A layer's own pixels, decoded into <see cref="Surface"/>.</summary>
    Image,

    /// <summary>A layer's coverage map, decoded into <see cref="MaskSurface"/>.</summary>
    Mask,
}

/// <summary>Why a group of content-identical assets can or cannot be folded into one asset.</summary>
public enum DuplicateFoldStatus
{
    /// <summary>At least one copy is a plain stacked duplicate and can be folded into the canonical asset.</summary>
    Foldable,

    /// <summary>A mask is per-layer coverage, so two identical masks still cannot become one asset.</summary>
    MaskAsset,

    /// <summary>The pixels carry transparency, so stacking a copy over another would show through itself.</summary>
    TooTransparent,

    /// <summary>The copies are placed, stacked or authored differently, so folding one would change a frame.</summary>
    NotAPlainCopy,
}

/// <summary>
/// One entry of a document's raster asset table, measured: what it holds, what it costs, and a
/// content fingerprint that finds the entries holding exactly the same pixels.
/// </summary>
public sealed record RasterAsset
{
    /// <summary>The asset table key — the layer whose pixels or mask this entry is.</summary>
    public required Guid LayerId { get; init; }

    public required RasterAssetKind Kind { get; init; }

    /// <summary>The name the manifest gives the file, or empty when no layer names this entry.</summary>
    public required string FileName { get; init; }

    public required int Width { get; init; }

    public required int Height { get; init; }

    /// <summary>Decoded bytes the asset holds: four per image pixel, one per mask pixel.</summary>
    public required long ByteCount { get; init; }

    /// <summary>
    /// The SHA-256 of the decoded pixels as uppercase hexadecimal, with the dimensions folded in, so
    /// two entries share a hash exactly when they hold the same picture at the same size.
    /// </summary>
    public required string ContentHash { get; init; }

    /// <summary>True when every image pixel is fully opaque, which is what makes a stacked copy
    /// removable without the picture showing through itself. Always false for a mask, which is
    /// coverage rather than color and has no alpha channel of its own.</summary>
    public required bool IsFullyOpaque { get; init; }

    /// <summary>True when the entry sits in the asset table but no layer references it, so nothing
    /// in the document can ever draw it.</summary>
    public required bool IsOrphaned { get; init; }
}

/// <summary>
/// A set of assets holding exactly the same pixels, with the canonical asset a cleanup would keep and
/// the copies it would fold into it.
/// </summary>
public sealed record DuplicateRasterGroup
{
    /// <summary>The asset the group keeps: the lowest of the identical layers in drawing order.</summary>
    public required RasterAsset Canonical { get; init; }

    /// <summary>Every other asset of the group, in drawing order after the canonical one.</summary>
    public required IReadOnlyList<RasterAsset> Copies { get; init; }

    /// <summary>The copies a fold may remove, in drawing order. Empty when the group cannot be folded.</summary>
    public required IReadOnlyList<Guid> FoldableLayerIds { get; init; }

    public required DuplicateFoldStatus Status { get; init; }

    /// <summary>One sentence a person or a tool can show: what can be folded, or why nothing can.</summary>
    public required string Reason { get; init; }

    public RasterAssetKind Kind => Canonical.Kind;

    /// <summary>How many assets hold these pixels, the canonical one included.</summary>
    public int AssetCount => Copies.Count + 1;

    /// <summary>Bytes the redundant copies hold, folded or not.</summary>
    public long RedundantBytes => Copies.Sum(copy => copy.ByteCount);

    /// <summary>Bytes a fold would actually reclaim.</summary>
    public long FoldableBytes => Copies.Where(copy => FoldableLayerIds.Contains(copy.LayerId))
        .Sum(copy => copy.ByteCount);

    /// <summary>True when at least one copy is a plain stacked duplicate of the canonical asset.</summary>
    public bool CanFold => FoldableLayerIds.Count > 0;
}

/// <summary>
/// A project's raster asset audit: how much decoded raster it holds, which assets nothing references,
/// and which assets hold the same pixels — the measurements behind
/// <see cref="AssetDeduplicationAndCleanupLibrary.PruneOrphanAssets"/> and
/// <see cref="AssetDeduplicationAndCleanupLibrary.DeduplicateIdenticalAssets"/>.
/// </summary>
public sealed record AssetAuditReport
{
    /// <summary>The asset table entries that were measured: images and masks, referenced or not.</summary>
    public required int TotalAssetCount { get; init; }

    /// <summary>Decoded bytes the whole table holds, at four bytes an image pixel and one a mask pixel.</summary>
    public required long EstimatedMemoryBytes { get; init; }

    /// <summary>Layers that name an asset file the snapshot holds no raster for, so the package
    /// cannot be saved as it stands. Reported rather than counted.</summary>
    public required int MissingAssetCount { get; init; }

    /// <summary>The entries no layer references, in layer order, orphans without a layer last.</summary>
    public required IReadOnlyList<RasterAsset> OrphanAssets { get; init; }

    /// <summary>Content-identical groups of two or more assets, canonical asset first.</summary>
    public required IReadOnlyList<DuplicateRasterGroup> DuplicateGroups { get; init; }

    public int OrphanAssetCount => OrphanAssets.Count;

    /// <summary>Bytes the orphaned assets hold.</summary>
    public long OrphanBytes => OrphanAssets.Sum(asset => asset.ByteCount);

    /// <summary>Bytes every redundant copy holds, whether or not a fold can take it.</summary>
    public long RedundantDuplicateBytes => DuplicateGroups.Sum(group => group.RedundantBytes);

    /// <summary>Bytes a deduplication would actually reclaim.</summary>
    public long FoldableDuplicateBytes => DuplicateGroups.Sum(group => group.FoldableBytes);

    /// <summary>What the two cleanups together would reclaim: the orphan bytes plus the foldable copies.</summary>
    public long PotentialSavingsBytes => OrphanBytes + FoldableDuplicateBytes;

    /// <summary>How many assets are redundant copies of another asset.</summary>
    public int DuplicateAssetCount => DuplicateGroups.Sum(group => group.Copies.Count);

    /// <summary>How many groups a deduplication could act on.</summary>
    public int FoldableGroupCount => DuplicateGroups.Count(group => group.CanFold);

    /// <summary>True when nothing is orphaned and no two assets hold the same pixels.</summary>
    public bool IsClean => OrphanAssetCount == 0 && DuplicateGroups.Count == 0;
}

/// <summary>What one cleanup call did — or why it left the document untouched.</summary>
public sealed record AssetCleanupResult
{
    /// <summary>The history step name the call publishes, one of
    /// <see cref="AssetDeduplicationAndCleanupLibrary.PruneOrphansOperation"/> and
    /// <see cref="AssetDeduplicationAndCleanupLibrary.DeduplicateOperation"/>.</summary>
    public required string Operation { get; init; }

    /// <summary>True when the call changed the document, which is the same as it having published one Undo step.</summary>
    public required bool Applied { get; init; }

    public required int RemovedAssetCount { get; init; }

    public required int RemovedLayerCount { get; init; }

    /// <summary>Layer references repointed at the canonical asset: clipping-mask sources and the active layer.</summary>
    public required int RedirectedReferenceCount { get; init; }

    /// <summary>Bytes the document no longer holds, counted from the assets that left the table.</summary>
    public required long FreedBytes { get; init; }

    /// <summary>The layers whose assets left the document, in the order they were removed.</summary>
    public required IReadOnlyList<Guid> RemovedLayerIds { get; init; }

    /// <summary>One sentence for a person or a tool: what was reclaimed, or what stopped the call.</summary>
    public required string Note { get; init; }
}

/// <summary>
/// The engineering-asset inspection and slimming engine: measures what a project's raster asset table
/// holds, finds the entries nothing references, finds the entries that hold exactly the same pixels by
/// SHA-256, and reclaims what it can in one undoable step.
/// <para>
/// The asset table is layer-keyed and its names are pinned by the format —
/// <c>ImageFile</c> must be exactly <c>&lt;layer UUID&gt;.png</c> and <c>MaskFile</c> exactly
/// <c>&lt;layer UUID&gt;.mask.png</c> (<see cref="ProjectValidator"/>) — so two layers can never
/// legally share one asset file name. Content deduplication therefore takes the only shape the format
/// accepts: a plain stacked duplicate is folded into its canonical layer, every layer reference to the
/// duplicate is repointed at the canonical asset, and the duplicate's entry leaves the table — from
/// which the save then drops the redundant PNG. A copy that is not a plain, opaque, directly stacked
/// twin is reported and left alone, because removing it would change a frame.
/// </para>
/// <para>
/// <see cref="AuditAssets"/> reads a <see cref="ProjectSnapshot"/>, so a saved package and an unsaved
/// editor document are measured the same way. <see cref="PruneOrphanAssets"/> and
/// <see cref="DeduplicateIdenticalAssets"/> work on a live <see cref="EditorDocument"/>, because each
/// publishes exactly one history step and validates the manifest before committing, and both return
/// the document untouched when a repair would not be safe.
/// </para>
/// </summary>
public static class AssetDeduplicationAndCleanupLibrary
{
    /// <summary>Decoded bytes one image pixel costs: premultiplied RGBA8.</summary>
    public const int ImageBytesPerPixel = 4;

    /// <summary>Decoded bytes one mask pixel costs: 8-bit coverage.</summary>
    public const int MaskBytesPerPixel = 1;

    /// <summary>The history step name <see cref="PruneOrphanAssets"/> publishes.</summary>
    public const string PruneOrphansOperation = "AssetPruneOrphans";

    /// <summary>The history step name <see cref="DeduplicateIdenticalAssets"/> publishes.</summary>
    public const string DeduplicateOperation = "AssetDeduplicate";

    /// <summary>
    /// Measures a project's raster asset table. Never throws for a merely broken document: a missing
    /// raster or an entry nothing references is reported, not raised.
    /// </summary>
    public static AssetAuditReport AuditAssets(ProjectSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return BuildReport(Scan(snapshot));
    }

    /// <summary>
    /// Removes every asset table entry that no layer references — a stale image left behind by a layer
    /// that no longer names it, or a mask whose layer lost its mask reference — as one undoable step.
    /// The manifest is unchanged, so no frame changes. Returns
    /// <see cref="AssetCleanupResult.Applied"/> false and leaves the document exactly as it was,
    /// history included, when there is nothing to prune or the document is protected.
    /// </summary>
    public static AssetCleanupResult PruneOrphanAssets(EditorDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.ActiveTextDraft is not null) return Refused(PruneOrphansOperation, DraftMessage);
        var orphans = AuditAssets(document.Snapshot).OrphanAssets;
        if (orphans.Count == 0)
            return Refused(PruneOrphansOperation, "Every asset in the table is referenced by a layer, so there is nothing to prune.");

        var application = new PruneApplication();
        EditorDocument.AutomationEdit edit;
        try
        {
            edit = document.PrepareAutomation(draft => PruneOrphans(draft, orphans, application), PruneOrphansOperation);
        }
        catch (ProjectFormatException)
        {
            return Refused(PruneOrphansOperation, UnchangedMessage);
        }
        catch (ArgumentException)
        {
            return Refused(PruneOrphansOperation, UnchangedMessage);
        }
        catch (InvalidOperationException)
        {
            return Refused(PruneOrphansOperation, UnchangedMessage);
        }
        if (!edit.HasChanges || application.RemovedAssetCount == 0)
            return Refused(PruneOrphansOperation, "The asset table already matched the layers, so nothing was removed.");
        try
        {
            if (!edit.Commit()) return Refused(PruneOrphansOperation, StaleMessage);
        }
        catch (ProjectFormatException)
        {
            return Refused(PruneOrphansOperation, UnchangedMessage);
        }
        catch (ArgumentException)
        {
            return Refused(PruneOrphansOperation, UnchangedMessage);
        }
        return new AssetCleanupResult
        {
            Operation = PruneOrphansOperation,
            Applied = true,
            RemovedAssetCount = application.RemovedAssetCount,
            RemovedLayerCount = 0,
            RedirectedReferenceCount = 0,
            FreedBytes = application.FreedBytes,
            RemovedLayerIds = application.RemovedLayerIds,
            Note = $"Removed {application.RemovedAssetCount} orphaned asset(s) holding {application.FreedBytes} byte(s) "
                + "as one Undo step; the saved package drops their PNGs on the next save.",
        };
    }

    /// <summary>
    /// Folds content-identical plain copies into their canonical layer as one undoable step: each
    /// duplicate's redundant asset leaves the table, its layer is removed, and every layer reference to
    /// it — a clipping-mask source or the active layer — is repointed at the canonical asset, whose
    /// pixels are identical by construction. A copy that is translucent, placed elsewhere, blended,
    /// masked, or that carries its own animation or is another layer's pin or morph target is reported
    /// by <see cref="AuditAssets"/> and left in place. Returns
    /// <see cref="AssetCleanupResult.Applied"/> false and leaves the document exactly as it was,
    /// history included, when there is nothing safe to fold or the document is protected.
    /// </summary>
    public static AssetCleanupResult DeduplicateIdenticalAssets(EditorDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.ActiveTextDraft is not null) return Refused(DeduplicateOperation, DraftMessage);
        var report = AuditAssets(document.Snapshot);
        var canonicalOf = new Dictionary<Guid, Guid>();
        foreach (var group in report.DuplicateGroups)
        {
            foreach (var layerId in group.FoldableLayerIds) canonicalOf.TryAdd(layerId, group.Canonical.LayerId);
        }
        if (canonicalOf.Count == 0)
        {
            return Refused(DeduplicateOperation, report.DuplicateGroups.Count == 0
                ? "No two assets in the table hold the same pixels, so there is nothing to deduplicate."
                : "Content-identical assets were found, but none is a plain stacked opaque copy that can be "
                    + "folded without changing a frame.");
        }

        var application = new FoldApplication();
        EditorDocument.AutomationEdit edit;
        try
        {
            edit = document.PrepareAutomation(draft => FoldIdenticalAssets(draft, canonicalOf, application), DeduplicateOperation);
        }
        catch (ProjectFormatException)
        {
            return Refused(DeduplicateOperation, UnchangedMessage);
        }
        catch (ArgumentException)
        {
            return Refused(DeduplicateOperation, UnchangedMessage);
        }
        catch (InvalidOperationException)
        {
            return Refused(DeduplicateOperation, UnchangedMessage);
        }
        if (!edit.HasChanges || application.RemovedLayerCount == 0)
            return Refused(DeduplicateOperation, "The document already matched the audit, so nothing was folded.");
        try
        {
            if (!edit.Commit()) return Refused(DeduplicateOperation, StaleMessage);
        }
        catch (ProjectFormatException)
        {
            return Refused(DeduplicateOperation, UnchangedMessage);
        }
        catch (ArgumentException)
        {
            return Refused(DeduplicateOperation, UnchangedMessage);
        }
        return new AssetCleanupResult
        {
            Operation = DeduplicateOperation,
            Applied = true,
            RemovedAssetCount = application.RemovedAssetCount,
            RemovedLayerCount = application.RemovedLayerCount,
            RedirectedReferenceCount = application.RedirectedReferenceCount,
            FreedBytes = application.FreedBytes,
            RemovedLayerIds = application.RemovedLayerIds,
            Note = $"Folded {application.RemovedLayerCount} duplicate layer asset(s) into their canonical asset, "
                + $"republished {application.RedirectedReferenceCount} layer reference(s) and reclaimed "
                + $"{application.FreedBytes} byte(s) as one Undo step; the saved package drops the redundant PNGs "
                + "on the next save.",
        };
    }

    // ---- measuring ----

    /// <summary>One measured asset table plus the lookups the fold safety rules need.</summary>
    private sealed class AssetScan
    {
        public required ProjectManifest Manifest { get; init; }

        /// <summary>The measured entries: referenced assets in layer order, then the orphans.</summary>
        public required IReadOnlyList<RasterAsset> Assets { get; init; }

        /// <summary>Layer lookup that tolerates a corrupt manifest with repeated ids instead of throwing.</summary>
        public required IReadOnlyDictionary<Guid, ProjectLayerRecord> Layers { get; init; }

        /// <summary>Where a layer sits in the bottom-to-top drawing order; only drawn layers are here.</summary>
        public required IReadOnlyDictionary<Guid, int> DrawIndex { get; init; }

        /// <summary>Where a layer sits in the manifest's own layer list, drawn or not.</summary>
        public required IReadOnlyDictionary<Guid, int> ManifestIndex { get; init; }

        /// <summary>Layers that name an asset file the snapshot holds no raster for.</summary>
        public required int MissingAssetCount { get; init; }
    }

    /// <summary>Reads every asset the document holds, fingerprints it, and notes what nothing references.</summary>
    private static AssetScan Scan(ProjectSnapshot snapshot)
    {
        var manifest = snapshot.Manifest;
        var layers = manifest.Layers;
        var byId = new Dictionary<Guid, ProjectLayerRecord>(layers.Count);
        var manifestIndex = new Dictionary<Guid, int>(layers.Count);
        for (int index = 0; index < layers.Count; index++)
        {
            byId.TryAdd(layers[index].Id, layers[index]);
            manifestIndex.TryAdd(layers[index].Id, index);
        }
        var drawn = DrawOrder.Resolve(layers).Drawn;
        var drawIndex = new Dictionary<Guid, int>(drawn.Count);
        for (int index = 0; index < drawn.Count; index++) drawIndex.TryAdd(drawn[index], index);

        var assets = new List<RasterAsset>(layers.Count * 2);
        var referencedImages = new HashSet<Guid>();
        var referencedMasks = new HashSet<Guid>();
        int missing = 0;
        foreach (var layer in layers)
        {
            if (layer.ImageFile is { } imageFile)
            {
                referencedImages.Add(layer.Id);
                if (snapshot.Images.TryGetValue(layer.Id, out var image))
                    assets.Add(Measure(layer.Id, RasterAssetKind.Image, imageFile, image));
                else missing++;
            }
            if (layer.MaskFile is { } maskFile)
            {
                referencedMasks.Add(layer.Id);
                if (snapshot.Masks.TryGetValue(layer.Id, out var mask))
                    assets.Add(Measure(layer.Id, RasterAssetKind.Mask, maskFile, mask));
                else missing++;
            }
        }

        // An entry nothing names can never be drawn or saved: an image whose layer lost its ImageFile,
        // a mask whose layer lost its MaskFile, or a leftover of a layer that is no longer in the list.
        foreach (var pair in snapshot.Images.Where(pair => !referencedImages.Contains(pair.Key))
                     .OrderBy(pair => pair.Key))
        {
            assets.Add(Measure(pair.Key, RasterAssetKind.Image, "", pair.Value));
        }
        foreach (var pair in snapshot.Masks.Where(pair => !referencedMasks.Contains(pair.Key))
                     .OrderBy(pair => pair.Key))
        {
            assets.Add(Measure(pair.Key, RasterAssetKind.Mask, "", pair.Value));
        }

        return new AssetScan
        {
            Manifest = manifest,
            Assets = assets,
            Layers = byId,
            DrawIndex = drawIndex,
            ManifestIndex = manifestIndex,
            MissingAssetCount = missing,
        };
    }

    private static RasterAsset Measure(Guid layerId, RasterAssetKind kind, string fileName, Surface image) => new()
    {
        LayerId = layerId,
        Kind = kind,
        FileName = fileName,
        Width = image.Width,
        Height = image.Height,
        ByteCount = image.PixelCount * ImageBytesPerPixel,
        ContentHash = HashPixels(image, out bool opaque),
        IsFullyOpaque = opaque,
        IsOrphaned = fileName.Length == 0,
    };

    private static RasterAsset Measure(Guid layerId, RasterAssetKind kind, string fileName, MaskSurface mask) => new()
    {
        LayerId = layerId,
        Kind = kind,
        FileName = fileName,
        Width = mask.Width,
        Height = mask.Height,
        ByteCount = mask.PixelCount * MaskBytesPerPixel,
        ContentHash = HashPixels(mask),
        IsFullyOpaque = false,
        IsOrphaned = fileName.Length == 0,
    };

    /// <summary>
    /// The SHA-256 of an image's visible bytes, dimensions first. Only the pixels inside the width are
    /// hashed, so two surfaces of the same picture hash the same however their rows are padded. The
    /// same pass reports whether every pixel is fully opaque.
    /// </summary>
    private static string HashPixels(Surface image, out bool fullyOpaque)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> size = stackalloc byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(size, image.Width);
        BinaryPrimitives.WriteInt32LittleEndian(size[4..], image.Height);
        hash.AppendData(size);
        bool opaque = true;
        for (int y = 0; y < image.Height; y++)
        {
            int row = y * image.Stride;
            hash.AppendData(image.Pixels, row, image.Width * ImageBytesPerPixel);
            if (!opaque) continue;
            for (int x = 0; x < image.Width; x++)
            {
                if (image.Pixels[row + x * ImageBytesPerPixel + 3] == byte.MaxValue) continue;
                opaque = false;
                break;
            }
        }
        fullyOpaque = opaque;
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    /// <summary>The SHA-256 of a mask's coverage bytes, dimensions first, so identical coverage groups.</summary>
    private static string HashPixels(MaskSurface mask)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> size = stackalloc byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(size, mask.Width);
        BinaryPrimitives.WriteInt32LittleEndian(size[4..], mask.Height);
        hash.AppendData(size);
        hash.AppendData(mask.Pixels, 0, mask.Width * mask.Height);
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static AssetAuditReport BuildReport(AssetScan scan)
    {
        long memory = 0;
        foreach (var asset in scan.Assets) memory += asset.ByteCount;

        var orphans = scan.Assets
            .Where(asset => asset.IsOrphaned)
            .OrderBy(asset => scan.ManifestIndex.TryGetValue(asset.LayerId, out var index) ? index : int.MaxValue)
            .ThenBy(asset => asset.LayerId)
            .ToList();

        var groups = new List<DuplicateRasterGroup>();
        foreach (var sameContent in scan.Assets
                     .Where(asset => !asset.IsOrphaned)
                     .GroupBy(asset => (asset.Kind, asset.ContentHash))
                     .Where(group => group.Count() > 1)
                     .OrderBy(group => group.Key.Kind)
                     .ThenBy(group => group.Key.ContentHash, StringComparer.Ordinal))
        {
            var ordered = sameContent
                .OrderBy(asset => DrawingPosition(scan, asset.LayerId))
                .ThenBy(asset => asset.LayerId)
                .ToList();
            groups.Add(BuildGroup(scan, ordered));
        }
        groups.Sort((left, right) =>
        {
            int byPosition = DrawingPosition(scan, left.Canonical.LayerId)
                .CompareTo(DrawingPosition(scan, right.Canonical.LayerId));
            return byPosition != 0 ? byPosition : string.CompareOrdinal(left.Canonical.ContentHash, right.Canonical.ContentHash);
        });

        return new AssetAuditReport
        {
            TotalAssetCount = scan.Assets.Count,
            EstimatedMemoryBytes = memory,
            MissingAssetCount = scan.MissingAssetCount,
            OrphanAssets = orphans,
            DuplicateGroups = groups,
        };
    }

    /// <summary>Where a layer draws, bottom first; a layer that draws nothing sorts last.</summary>
    private static int DrawingPosition(AssetScan scan, Guid layerId) =>
        scan.DrawIndex.TryGetValue(layerId, out int index) ? index : int.MaxValue;

    // ---- deciding what may be folded ----

    /// <summary>
    /// Works out what a group of content-identical assets means: whether the copies are plain stacked
    /// duplicates that can be folded into the canonical asset without changing a single frame.
    /// </summary>
    private static DuplicateRasterGroup BuildGroup(AssetScan scan, IReadOnlyList<RasterAsset> ordered)
    {
        var canonical = ordered[0];
        var copies = ordered.Skip(1).ToList();
        if (canonical.Kind == RasterAssetKind.Mask)
        {
            return new DuplicateRasterGroup
            {
                Canonical = canonical,
                Copies = copies,
                FoldableLayerIds = [],
                Status = DuplicateFoldStatus.MaskAsset,
                Reason = "A mask is one layer's coverage, so identical masks still cannot become one asset; "
                    + "the copies stay.",
            };
        }
        if (!canonical.IsFullyOpaque)
        {
            return new DuplicateRasterGroup
            {
                Canonical = canonical,
                Copies = copies,
                FoldableLayerIds = [],
                Status = DuplicateFoldStatus.TooTransparent,
                Reason = "The pixels carry transparency, so a second copy stacked on the first would show through "
                    + "itself; the copies stay.",
            };
        }

        var foldable = new List<Guid>();
        string? blocker = null;
        var canonicalLayer = LayerOf(scan, canonical.LayerId);
        if (canonicalLayer is null) blocker = "the canonical asset's layer is no longer in the document";
        else blocker = FoldBlockerOf(scan, canonicalLayer);

        if (blocker is null && canonicalLayer is not null)
        {
            int previous = scan.DrawIndex[canonical.LayerId];
            foreach (var copy in copies)
            {
                var copyLayer = LayerOf(scan, copy.LayerId);
                string? copyBlocker = copyLayer is null
                    ? "the copy's layer is no longer in the document"
                    : CopyBlockerOf(scan, canonicalLayer, copyLayer, previous);
                if (copyBlocker is not null)
                {
                    // Anything above a copy that stays could show through a removed one, so the run ends here.
                    blocker = copyBlocker;
                    break;
                }
                foldable.Add(copy.LayerId);
                previous = scan.DrawIndex[copy.LayerId];
            }
        }

        string reason;
        if (foldable.Count == copies.Count)
        {
            reason = copies.Count == 1
                ? "The copy is a plain opaque duplicate stacked on the canonical asset, so it can be folded into it."
                : $"All {copies.Count} copies are plain opaque duplicates stacked on the canonical asset, so they can "
                    + "be folded into it.";
        }
        else if (foldable.Count > 0)
        {
            reason = $"{foldable.Count} of {copies.Count} copies can be folded into the canonical asset; the rest stay "
                + $"because {blocker}.";
        }
        else
        {
            reason = $"Nothing can be folded: {blocker ?? "no copy is a plain stacked duplicate"}.";
        }
        return new DuplicateRasterGroup
        {
            Canonical = canonical,
            Copies = copies,
            FoldableLayerIds = foldable,
            Status = foldable.Count > 0 ? DuplicateFoldStatus.Foldable : DuplicateFoldStatus.NotAPlainCopy,
            Reason = reason,
        };
    }

    /// <summary>Why a layer cannot be the canonical asset of a fold, or null when it can.</summary>
    private static string? FoldBlockerOf(AssetScan scan, ProjectLayerRecord layer)
    {
        if (layer.IsGroupOrFalse) return "a folder holds no pixels";
        if (layer.ImageFile is null) return "the layer holds no pixels";
        if (layer.Adjustment is not null) return "the layer is an adjustment";
        if (layer.Text is not null) return "the layer is editable text";
        if (layer.Shape is not null) return "the layer is a shape";
        if (layer.WebScene is not null) return "the layer is a web scene";
        if (layer.Effects is not null) return "the layer carries stroke or glow effects";
        if (layer.MaskFile is not null) return "the layer carries a mask";
        if (!scan.DrawIndex.ContainsKey(layer.Id)) return "the layer draws nothing (hidden, or inside a hidden folder)";
        if (layer.OpacityOrOne != 1) return "the layer is not at full opacity";
        if ((layer.BlendMode ?? LayerBlendMode.Normal) != LayerBlendMode.Normal) return "the layer does not blend Normally";
        if (HoldsAuthoredAnimation(scan.Manifest.Timeline, layer.Id))
            return "the layer carries its own animation, clip or media";
        return null;
    }

    /// <summary>
    /// Why a copy cannot be folded into the canonical layer, or null when it can: it has to be the very
    /// next thing drawn above the canonical one, placed the same way, and otherwise indistinguishable.
    /// </summary>
    private static string? CopyBlockerOf(AssetScan scan, ProjectLayerRecord canonical, ProjectLayerRecord copy, int previousDrawIndex)
    {
        if (FoldBlockerOf(scan, copy) is { } layerBlocker) return layerBlocker;
        if (IsStructuralTarget(scan.Manifest.Timeline, copy.Id))
            return "another layer's animation uses it as a pin or morph target";
        if (!scan.DrawIndex.TryGetValue(copy.Id, out int index) || index != previousDrawIndex + 1)
            return "it is not stacked directly on the canonical layer";
        if (copy.ParentId != canonical.ParentId) return "it sits in a different folder";
        if (copy.MaskSourceId != canonical.MaskSourceId) return "it clips to a different layer";
        if (!copy.Transform.Equals(canonical.Transform)) return "it is placed differently";
        return null;
    }

    private static ProjectLayerRecord? LayerOf(AssetScan scan, Guid layerId) =>
        scan.Layers.TryGetValue(layerId, out var layer) ? layer : null;

    /// <summary>A track that carries a key, clip window, mesh, media, motion effect or pin — authored
    /// work a fold must never throw away.</summary>
    private static bool HoldsAuthoredAnimation(ProjectTimeline? timeline, Guid layerId)
    {
        if (timeline is null) return false;
        foreach (var track in timeline.Tracks)
        {
            if (track.LayerId != layerId) continue;
            if (track.Mesh is not null || track.Media is not null || track.MotionEffects is not null
                || track.PinAttachment is not null || track.Constraint is not null || track.ContentOffsetFrames is not null) return true;
            foreach (var property in Enum.GetValues<AnimationProperty>())
                if (track.Keys(property).Count > 0) return true;
            if (track.InFrame > 0 || track.OutFrame < timeline.DurationFrames) return true;
        }
        return false;
    }

    /// <summary>Whether another layer's track aims a pin attachment or a shadow morph at this layer.</summary>
    private static bool IsStructuralTarget(ProjectTimeline? timeline, Guid layerId)
    {
        if (timeline is null) return false;
        foreach (var track in timeline.Tracks)
        {
            if (track.PinAttachment?.TargetLayerId == layerId || track.Constraint?.TargetLayerId == layerId) return true;
            if (track.MotionEffects?.Morph?.TargetLayerId == layerId) return true;
        }
        return false;
    }

    // ---- applying a cleanup to a detached draft ----

    /// <summary>What one pruning pass removed from a draft.</summary>
    private sealed class PruneApplication
    {
        public int RemovedAssetCount;
        public long FreedBytes;
        public List<Guid> RemovedLayerIds { get; } = [];
    }

    /// <summary>What one folding pass removed from a draft.</summary>
    private sealed class FoldApplication
    {
        public int RemovedLayerCount;
        public int RemovedAssetCount;
        public int RedirectedReferenceCount;
        public long FreedBytes;
        public List<Guid> RemovedLayerIds { get; } = [];
    }

    /// <summary>
    /// A document's image table, which an automation draft always holds as a mutable dictionary: the
    /// draft is built with a copy of the owner's tables, so editing it in place cannot reach the owner.
    /// </summary>
    private static Dictionary<Guid, Surface> EditableImages(EditorDocument draft) =>
        draft.Snapshot.Images as Dictionary<Guid, Surface>
        ?? throw new InvalidOperationException("The document's asset table cannot be edited in place.");

    private static Dictionary<Guid, MaskSurface> EditableMasks(EditorDocument draft) =>
        draft.Snapshot.Masks as Dictionary<Guid, MaskSurface>
        ?? throw new InvalidOperationException("The document's asset table cannot be edited in place.");

    /// <summary>Drops the orphaned entries the audit found. The manifest is untouched, so nothing visible changes.</summary>
    private static void PruneOrphans(EditorDocument draft, IReadOnlyList<RasterAsset> orphans, PruneApplication application)
    {
        var images = EditableImages(draft);
        var masks = EditableMasks(draft);
        foreach (var orphan in orphans)
        {
            if (orphan.Kind == RasterAssetKind.Image)
            {
                if (!images.Remove(orphan.LayerId, out var image)) continue;
                application.RemovedAssetCount++;
                application.RemovedLayerIds.Add(orphan.LayerId);
                application.FreedBytes += image.PixelCount * ImageBytesPerPixel;
            }
            else
            {
                if (!masks.Remove(orphan.LayerId, out var mask)) continue;
                application.RemovedAssetCount++;
                application.RemovedLayerIds.Add(orphan.LayerId);
                application.FreedBytes += mask.PixelCount * MaskBytesPerPixel;
            }
        }
    }

    /// <summary>
    /// Folds the planned copies into their canonical layers: their assets leave the table, their layers
    /// and tracks leave the manifest, and every reference to them is repointed at the canonical asset.
    /// </summary>
    private static void FoldIdenticalAssets(EditorDocument draft, IReadOnlyDictionary<Guid, Guid> canonicalOf,
        FoldApplication application)
    {
        var manifest = draft.Snapshot.Manifest;
        var images = EditableImages(draft);
        foreach (var pair in canonicalOf.OrderBy(pair => pair.Key))
        {
            if (!images.Remove(pair.Key, out var image)) continue;
            application.RemovedAssetCount++;
            application.FreedBytes += image.PixelCount * ImageBytesPerPixel;
        }
        foreach (var pair in canonicalOf.OrderBy(pair => pair.Key)) application.RemovedLayerIds.Add(pair.Key);

        application.RemovedLayerCount = manifest.Layers.RemoveAll(layer => canonicalOf.ContainsKey(layer.Id));
        if (application.RemovedLayerCount == 0) return;

        // A layer clipped to a removed duplicate now clips to the canonical asset holding the same
        // pixels, and an active layer that vanished activates the canonical one instead.
        foreach (var layer in manifest.Layers)
        {
            if (layer.MaskSourceId is not { } source || !canonicalOf.TryGetValue(source, out var canonical)) continue;
            layer.MaskSourceId = canonical;
            application.RedirectedReferenceCount++;
        }
        if (manifest.ActiveLayerId is { } active && canonicalOf.TryGetValue(active, out var replacement))
        {
            manifest.ActiveLayerId = replacement;
            application.RedirectedReferenceCount++;
        }

        if (manifest.Timeline is { } timeline)
        {
            timeline.Tracks.RemoveAll(track => canonicalOf.ContainsKey(track.LayerId));
            // A pin or morph link that pointed into a removed layer cannot stay valid; the fold rules
            // refuse any copy another track aims at, so this clears nothing that was in use.
            timeline.PrunePinAttachments(manifest.Layers);
        }
    }

    // ---- replies ----

    private const string DraftMessage = "Finish the open text draft first: the document is between history steps.";

    private const string UnchangedMessage =
        "The cleanup was refused and the document is unchanged: a protected layer is in the way, or the manifest "
        + "would not survive validation.";

    private const string StaleMessage =
        "The document changed while the cleanup was being prepared, so nothing was applied. Run the audit again.";

    private static AssetCleanupResult Refused(string operation, string note) => new()
    {
        Operation = operation,
        Applied = false,
        RemovedAssetCount = 0,
        RemovedLayerCount = 0,
        RedirectedReferenceCount = 0,
        FreedBytes = 0,
        RemovedLayerIds = [],
        Note = note,
    };
}
