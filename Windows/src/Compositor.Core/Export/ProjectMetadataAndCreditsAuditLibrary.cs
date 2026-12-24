using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Compositor.Core;

/// <summary>
/// What a production delivery sheet calls one layer of a project. The kinds are mutually exclusive and
/// are read off the manifest in one fixed order, because a layer carries whatever markers the Mac wrote
/// and nothing forbids two of them at once: a folder wins over everything, then an adjustment, then a
/// live web scene, then type, then a shape, and a layer with none of those is a raster picture.
/// </summary>
public enum ProjectLayerKind
{
    /// <summary>A picture layer: a still, a photo, a particle render or a decoded video frame.</summary>
    Raster,

    /// <summary>A type layer, whose words and faces this sheet counts for its font list.</summary>
    Text,

    /// <summary>A vector shape layer, passed through from the Mac untouched.</summary>
    Shape,

    /// <summary>A folder. Layers inside it draw straight onto what is below; it is not a unit.</summary>
    Group,

    /// <summary>A color or creative adjustment layer, which draws no pixels of its own.</summary>
    Adjustment,

    /// <summary>A live HTML/CSS/SVG/Canvas layer.</summary>
    WebScene,
}

/// <summary>
/// How many layers of one kind a project holds, and how many of them actually show. A layer inside a
/// hidden folder is counted visible only when the whole chain above it is visible, which is what the
/// renderer draws and therefore what a reviewer will see.
/// </summary>
public sealed record ProjectLayerKindCount
{
    /// <summary>The kind this row counts.</summary>
    public required ProjectLayerKind Kind { get; init; }

    /// <summary>Every layer of this kind in the manifest, drawn or not.</summary>
    public required int Count { get; init; }

    /// <summary>The layers of this kind that show: visible themselves, inside visible folders.</summary>
    public required int VisibleCount { get; init; }

    /// <summary>The layers of this kind that do not show.</summary>
    public int HiddenCount => Count - VisibleCount;

    /// <summary>The kind's name as a delivery sheet prints it: <c>Raster</c>, <c>Web scene</c>.</summary>
    public string KindName => ProjectMetadataAndCreditsAuditLibrary.LayerKindName(Kind);
}

/// <summary>
/// One face a project's type layers use, and how many type layers name it. Per-letter face runs count
/// too, so a title whose second word is italic is credited for both faces.
/// </summary>
public sealed record ProjectFontUsage
{
    /// <summary>The face's name exactly as the manifest spells it.</summary>
    public required string FontName { get; init; }

    /// <summary>How many type layers use it, each layer counted once however many runs name it.</summary>
    public required int LayerCount { get; init; }
}

/// <summary>The two kinds of raster a <c>.comp</c> package keeps under its images folder.</summary>
public enum ProjectAssetKind
{
    /// <summary>A layer's own pixels, four bytes per pixel when decoded.</summary>
    Image,

    /// <summary>A layer's coverage map, one byte per pixel when decoded.</summary>
    Mask,
}

/// <summary>
/// One raster the package holds, measured for a delivery ledger: what it is, whose layer names it, the
/// pixels it decodes to and a fingerprint a recipient can compare against a re-delivery.
/// <para>
/// <see cref="Sha256"/> is the digest of the decoded pixels with the dimensions folded in, not of the
/// PNG file, so the same picture re-encoded at a different compression still fingerprints the same —
/// which is the property a delivery check wants. It is uppercase hexadecimal, the same shape
/// <see cref="AssetDeduplicationAndCleanupLibrary"/> uses for its content hashes.
/// </para>
/// </summary>
public sealed record AssetManifestEntry
{
    /// <summary>The layer whose pixels or mask this is. For an unreferenced asset it is the key the
    /// asset table happens to hold it under, which no layer names.</summary>
    public required Guid OwnerLayerId { get; init; }

    /// <summary>The owning layer's name, or empty when no layer names this asset.</summary>
    public required string LayerName { get; init; }

    public required ProjectAssetKind Kind { get; init; }

    /// <summary>The file the manifest names, exactly as it spells it; empty for an unreferenced asset.</summary>
    public required string FileName { get; init; }

    public required int Width { get; init; }

    public required int Height { get; init; }

    /// <summary>Decoded bytes: four per image pixel, one per mask pixel.</summary>
    public required long ByteCount { get; init; }

    /// <summary>The SHA-256 of the dimensions and decoded pixels, as uppercase hexadecimal.</summary>
    public required string Sha256 { get; init; }

    /// <summary>True when a layer's image or mask field names this asset; false when nothing draws it.</summary>
    public required bool IsReferenced { get; init; }

    /// <summary>The first 16 hexadecimal characters of <see cref="Sha256"/>, what a sheet prints.</summary>
    public string Sha256Prefix => Sha256[..Math.Min(16, Sha256.Length)];

    /// <summary>The kind's name as a delivery sheet prints it: <c>Image</c>, <c>Mask</c>.</summary>
    public string KindName => ProjectMetadataAndCreditsAuditLibrary.AssetKindName(Kind);
}

/// <summary>
/// A raster a layer names that the package does not hold. It has no pixels to measure and no digest,
/// so it is reported beside the ledger instead of in it: this is the state that makes a save refuse,
/// and the one thing a delivery sheet must never quietly leave out.
/// </summary>
public sealed record MissingAssetEntry
{
    /// <summary>The layer that names the file.</summary>
    public required Guid LayerId { get; init; }

    public required string LayerName { get; init; }

    public required ProjectAssetKind Kind { get; init; }

    /// <summary>The file name the manifest expects under the images folder.</summary>
    public required string FileName { get; init; }

    /// <summary>The kind's name as a delivery sheet prints it: <c>Image</c>, <c>Mask</c>.</summary>
    public string KindName => ProjectMetadataAndCreditsAuditLibrary.AssetKindName(Kind);
}

/// <summary>
/// One video or audio source the manifest references, as a delivery sheet lists it. The bytes live in
/// the package's media folder beside the manifest rather than inside the snapshot, so a sheet reports
/// what the manifest knows — name, container, duration, size and how many clips use it — and whether
/// the package actually holds the file.
/// </summary>
public sealed record ProjectMediaEntry
{
    public required Guid AssetId { get; init; }

    /// <summary>The source's display name, as the media bin shows it.</summary>
    public required string Name { get; init; }

    /// <summary>The container extension, <c>.mp4</c> included.</summary>
    public required string Extension { get; init; }

    public required bool HasVideo { get; init; }

    public required bool HasAudio { get; init; }

    /// <summary>Source width in pixels; 0 for an audio-only source.</summary>
    public required int Width { get; init; }

    /// <summary>Source height in pixels; 0 for an audio-only source.</summary>
    public required int Height { get; init; }

    /// <summary>Source duration in seconds.</summary>
    public required double DurationSeconds { get; init; }

    /// <summary>How many animation clips reference this source.</summary>
    public required int ClipCount { get; init; }

    /// <summary>True when the loaded snapshot resolved the source to a file in the package.</summary>
    public required bool IsResolved { get; init; }

    /// <summary>One line naming the tracks the source carries: <c>video + audio</c>, <c>audio</c>.</summary>
    public string StreamSummary => HasVideo && HasAudio ? "video + audio" : HasVideo ? "video" : "audio";
}

/// <summary>How much of a delivery still needs work, on three bands a sheet can print.</summary>
public enum ProjectDeliveryReadiness
{
    /// <summary>Nothing blocks delivery.</summary>
    Ready,

    /// <summary>Deliverable, with items a producer should look at first.</summary>
    NeedsReview,

    /// <summary>Something is broken or missing; the project cannot be delivered as it stands.</summary>
    NotReady,
}

/// <summary>
/// Everything a producer needs to know about one project to hand it over, in the order a delivery
/// document presents it: the canvas and timeline, the layers and the faces they use, the raster asset
/// ledger with a digest per asset, the media sources, how much of the timeline is covered, and a
/// 0–100 readiness score with the items behind it.
/// <para>
/// The sheet is a measurement of the snapshot, not of the files on disk: every asset figure comes from
/// the decoded surfaces the snapshot holds, and every media figure comes from the manifest. That is
/// what makes two sheets of the same project identical, byte for byte, whenever the project itself did
/// not change — a property a delivery document needs, because a recipient compares those bytes.
/// </para>
/// </summary>
public sealed record ProjectProductionSheet
{
    /// <summary>The name the caller gave the project, or <c>Untitled project</c>.</summary>
    public required string ProjectName { get; init; }

    /// <summary>The document UUID a <c>.comp</c> package is identified by.</summary>
    public required Guid DocumentId { get; init; }

    /// <summary>The manifest format version the project is written at.</summary>
    public required int FormatVersion { get; init; }

    /// <summary>The working color space, as the manifest names it.</summary>
    public required string ColorSpace { get; init; }

    /// <summary>Pixels per inch, with the 72 an older project leaves out filled in.</summary>
    public required double ResolutionDpi { get; init; }

    public required int Width { get; init; }

    public required int Height { get; init; }

    /// <summary>Width times height, the pixels one frame of the canvas holds.</summary>
    public required long CanvasPixels { get; init; }

    /// <summary>The canvas shape reduced to coprime terms, <c>16:9</c>.</summary>
    public required string AspectRatio { get; init; }

    /// <summary>Megapixels of one canvas frame, at two decimals.</summary>
    public double Megapixels => Math.Round(CanvasPixels / 1_000_000d, 2);

    /// <summary>False for a still project, which has no timeline at all.</summary>
    public required bool HasTimeline { get; init; }

    /// <summary>The timeline's frame rate, or 0 when the project has no timeline.</summary>
    public required int FramesPerSecond { get; init; }

    /// <summary>The timeline's duration in frames, or 0 when the project has no timeline.</summary>
    public required int DurationFrames { get; init; }

    /// <summary>The timeline's duration in seconds, or 0 when the project has no timeline.</summary>
    public required double DurationSeconds { get; init; }

    /// <summary>Whether playback loops, which a deliverable's platform has to be told.</summary>
    public required bool Loop { get; init; }

    /// <summary>Animation tracks in the timeline.</summary>
    public required int TrackCount { get; init; }

    /// <summary>Keyframes across every property of every track.</summary>
    public required int KeyframeCount { get; init; }

    /// <summary>Every layer in the manifest, folders included.</summary>
    public required int LayerCount { get; init; }

    /// <summary>Layers that show: visible themselves, inside visible folders.</summary>
    public required int VisibleLayerCount { get; init; }

    /// <summary>Layers that do not show.</summary>
    public required int HiddenLayerCount { get; init; }

    /// <summary>One row per kind, every kind present so the table has a fixed shape, in enum order.</summary>
    public required IReadOnlyList<ProjectLayerKindCount> LayerKinds { get; init; }

    /// <summary>Distinct faces the type layers use, ordered by name. Empty when nothing is typed.</summary>
    public required IReadOnlyList<ProjectFontUsage> Fonts { get; init; }

    /// <summary>Every raster the package holds, in layer order, unreferenced ones last.</summary>
    public required IReadOnlyList<AssetManifestEntry> Assets { get; init; }

    /// <summary>Rasters a layer names that the package does not hold, in layer order.</summary>
    public required IReadOnlyList<MissingAssetEntry> MissingAssets { get; init; }

    /// <summary>Decoded bytes every <see cref="Assets"/> entry holds together.</summary>
    public required long AssetByteCount { get; init; }

    /// <summary>Images in the ledger.</summary>
    public int ImageAssetCount => Assets.Count(entry => entry.Kind == ProjectAssetKind.Image);

    /// <summary>Masks in the ledger.</summary>
    public int MaskAssetCount => Assets.Count(entry => entry.Kind == ProjectAssetKind.Mask);

    /// <summary>Rasters the package holds that no layer names.</summary>
    public int OrphanAssetCount => Assets.Count(entry => !entry.IsReferenced);

    /// <summary>Rasters a layer names that the package does not hold.</summary>
    public int MissingAssetCount => MissingAssets.Count;

    /// <summary>
    /// The SHA-256 of the ledger's own rows — kind, file, dimensions, bytes and per-asset digest — as
    /// uppercase hexadecimal. Two packages holding the same pictures at the same size share it however
    /// their PNGs were encoded, which is what makes it a delivery receipt.
    /// </summary>
    public required string AssetLedgerDigest { get; init; }

    /// <summary>Video and audio sources the manifest references, in manifest order.</summary>
    public required IReadOnlyList<ProjectMediaEntry> Media { get; init; }

    /// <summary>Media sources the package holds no file for.</summary>
    public int UnresolvedMediaCount => Media.Count(entry => !entry.IsResolved);

    /// <summary>
    /// Timeline frames at least one visible layer is present on. 0 when the project has no timeline,
    /// because a still is not a timeline that anything can leave uncovered.
    /// </summary>
    public required int CoveredFrames { get; init; }

    /// <summary>
    /// Coverage as a ratio from 0 to 1: covered frames over the timeline's duration. A still project
    /// reports 1 when something visible exists and 0 when nothing does, because a still image has no
    /// frames a viewer could find empty.
    /// </summary>
    public required double TimelineCoverage { get; init; }

    /// <summary><see cref="TimelineCoverage"/> as a whole percentage.</summary>
    public int CoveragePercent => (int)Math.Round(TimelineCoverage * 100, MidpointRounding.AwayFromZero);

    /// <summary>The timeline frames nothing visible is present on.</summary>
    public int UncoveredFrames => Math.Max(0, DurationFrames - CoveredFrames);

    /// <summary>Delivery readiness from 0 to 100; see the library's deductions.</summary>
    public required int ReadinessScore { get; init; }

    /// <summary>The band <see cref="ReadinessScore"/> falls in.</summary>
    public required ProjectDeliveryReadiness Readiness { get; init; }

    /// <summary>What holds the score back, most serious first; empty only for a perfect score.</summary>
    public required IReadOnlyList<string> Notes { get; init; }

    /// <summary>The band's name as a delivery sheet prints it.</summary>
    public string ReadinessName => ProjectMetadataAndCreditsAuditLibrary.ReadinessName(Readiness);

    /// <summary>True when the manifest holds no layer at all.</summary>
    public bool IsEmpty => LayerCount == 0;

    /// <summary>True when the package holds at least one raster asset.</summary>
    public bool HasAssets => Assets.Count > 0;
}

/// <summary>
/// The production delivery sheet: one read of a <see cref="ProjectSnapshot"/> turned into the document a
/// producer hands to a client, a distributor or a finishing house — canvas and timeline, what the layers
/// are, which faces the type uses, an asset ledger with a SHA-256 per asset, the media sources, how much
/// of the timeline is covered, and whether the project is ready to go out.
/// <para>
/// <see cref="BuildProductionSheet"/> measures; <see cref="FormatProductionSheetMarkdown"/> writes the
/// same measurements as the document a person reads. Nothing here reads a file, writes a file, or holds
/// a clock: the sheet is a pure function of the snapshot, so the same project always produces the same
/// sheet and the same ledger digest, and a recipient can diff two deliveries byte for byte.
/// </para>
/// <para>
/// Readiness starts at <see cref="MaximumReadinessScore"/> and subtracts one deduction per defect:
/// <see cref="EmptyProjectDeduction"/> for a project with no layers, <see cref="NothingVisibleDeduction"/>
/// when every layer is hidden, <see cref="MissingAssetDeduction"/> per raster a layer names but the
/// package does not hold, <see cref="OrphanAssetDeduction"/> per raster nothing names,
/// <see cref="UnnamedLayerDeduction"/> per unnamed layer, <see cref="UnresolvedMediaDeduction"/> per media
/// source with no file, and up to <see cref="CoverageDeduction"/> in proportion to the timeline frames
/// nothing visible is present on. Each deduction also writes the sentence that explains it into
/// <see cref="ProjectProductionSheet.Notes"/>, so a score is never a number without a reason.
/// </para>
/// </summary>
public static class ProjectMetadataAndCreditsAuditLibrary
{
    /// <summary>The score of a project with nothing to fix.</summary>
    public const int MaximumReadinessScore = 100;

    /// <summary>What a project with no layers at all loses; nothing about it can be delivered.</summary>
    public const int EmptyProjectDeduction = 100;

    /// <summary>What a project whose every layer is hidden loses; a render would be the empty canvas.</summary>
    public const int NothingVisibleDeduction = 50;

    /// <summary>What one raster a layer names but the package lacks costs.</summary>
    public const int MissingAssetDeduction = 20;

    /// <summary>The most the missing-asset deduction can reach, so one broken folder cannot sink the score alone.</summary>
    public const int MissingAssetDeductionCap = 40;

    /// <summary>What one raster nothing names costs.</summary>
    public const int OrphanAssetDeduction = 2;

    /// <summary>The most the orphan deduction can reach.</summary>
    public const int OrphanAssetDeductionCap = 10;

    /// <summary>What one unnamed layer costs.</summary>
    public const int UnnamedLayerDeduction = 2;

    /// <summary>The most the unnamed-layer deduction can reach.</summary>
    public const int UnnamedLayerDeductionCap = 10;

    /// <summary>What one media source with no file in the package costs.</summary>
    public const int UnresolvedMediaDeduction = 15;

    /// <summary>The most the unresolved-media deduction can reach.</summary>
    public const int UnresolvedMediaDeductionCap = 30;

    /// <summary>The most uncovered timeline frames can cost.</summary>
    public const int CoverageDeduction = 20;

    /// <summary>A score at or above this is <see cref="ProjectDeliveryReadiness.Ready"/>.</summary>
    public const int ReadyScore = 90;

    /// <summary>A score at or above this, below <see cref="ReadyScore"/>, is <see cref="ProjectDeliveryReadiness.NeedsReview"/>.</summary>
    public const int NeedsReviewScore = 70;

    /// <summary>The name used when the caller does not name the project.</summary>
    public const string UntitledProjectName = "Untitled project";

    private const int ImageBytesPerPixel = 4;
    private const int MaskBytesPerPixel = 1;

    /// <summary>
    /// Measures one snapshot into a delivery sheet. The project's name is the caller's, because a
    /// <c>.comp</c> manifest does not carry one: the folder it lives in is the closest thing a package
    /// has to a title, and a caller that opened it knows that better than this library can.
    /// </summary>
    /// <param name="snapshot">The project to measure. Its raster surfaces are read, never changed.</param>
    /// <param name="projectName">What to call the project, or null for <see cref="UntitledProjectName"/>.</param>
    /// <exception cref="ArgumentException">The snapshot's manifest is missing.</exception>
    public static ProjectProductionSheet BuildProductionSheet(ProjectSnapshot snapshot, string? projectName = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var manifest = snapshot.Manifest
            ?? throw new ArgumentException("The snapshot has no manifest to measure.", nameof(snapshot));

        var layers = manifest.Layers ?? [];
        var timeline = manifest.Timeline;
        int width = Math.Max(0, manifest.Width), height = Math.Max(0, manifest.Height);
        int framesPerSecond = timeline is { FramesPerSecond: > 0 } ? timeline.FramesPerSecond : 0;
        int durationFrames = timeline is { DurationFrames: > 0 } ? timeline.DurationFrames : 0;

        var visible = EffectiveVisibility(layers);
        var layerKinds = CountLayerKinds(layers, visible);
        var fonts = CollectFonts(layers);
        var byId = new Dictionary<Guid, ProjectLayerRecord>(layers.Count);
        foreach (var layer in layers) byId.TryAdd(layer.Id, layer);

        var assets = new List<AssetManifestEntry>(layers.Count * 2);
        var missing = new List<MissingAssetEntry>();
        CollectAssets(snapshot, layers, byId, assets, missing);
        var ledgerDigest = LedgerDigest(assets);
        long assetBytes = 0;
        foreach (var asset in assets) assetBytes += asset.ByteCount;

        var media = CollectMedia(manifest.Media, timeline, snapshot.MediaFiles);
        int coveredFrames = timeline is null ? 0 : MeasureCoveredFrames(layers, visible, timeline);
        double coverage = Coverage(durationFrames, coveredFrames, timeline is not null, visible.Count > 0);

        var (score, notes) = Score(layers, visible.Count, missing, assets, media, timeline is not null, durationFrames, coveredFrames);

        return new ProjectProductionSheet
        {
            ProjectName = SheetName(projectName),
            DocumentId = manifest.DocumentId,
            FormatVersion = manifest.Version,
            ColorSpace = string.IsNullOrWhiteSpace(manifest.ColorSpace) ? "sRGB" : manifest.ColorSpace,
            ResolutionDpi = manifest.Resolution is { } resolution ? resolution : 72,
            Width = width,
            Height = height,
            CanvasPixels = (long)width * height,
            AspectRatio = AspectRatio(width, height),
            HasTimeline = timeline is not null,
            FramesPerSecond = framesPerSecond,
            DurationFrames = durationFrames,
            DurationSeconds = framesPerSecond > 0 ? durationFrames / (double)framesPerSecond : 0,
            Loop = timeline?.Loop ?? false,
            TrackCount = timeline?.Tracks?.Count ?? 0,
            KeyframeCount = KeyframeCount(timeline),
            LayerCount = layers.Count,
            VisibleLayerCount = visible.Count,
            HiddenLayerCount = layers.Count - visible.Count,
            LayerKinds = layerKinds,
            Fonts = fonts,
            Assets = assets,
            MissingAssets = missing,
            AssetByteCount = assetBytes,
            AssetLedgerDigest = ledgerDigest,
            Media = media,
            CoveredFrames = coveredFrames,
            TimelineCoverage = coverage,
            ReadinessScore = score,
            Readiness = ReadinessFor(score),
            Notes = notes,
        };
    }

    /// <summary>
    /// Renders a sheet as the Markdown document a producer files with a delivery: a heading and the
    /// document identity, then the canvas and timeline, the layer table, the fonts, the asset ledger
    /// with its digest, the media sources, the timeline coverage, and the readiness score with every
    /// item behind it. A still project and a project with no fonts or no assets each say so in a
    /// sentence rather than leaving an empty section behind.
    /// </summary>
    /// <param name="sheet">The sheet to render.</param>
    /// <exception cref="ArgumentNullException">The sheet is null.</exception>
    public static string FormatProductionSheetMarkdown(ProjectProductionSheet sheet)
    {
        ArgumentNullException.ThrowIfNull(sheet);

        var text = new StringBuilder(4096);
        text.Append("# Production delivery sheet — ").AppendLine(Cell(sheet.ProjectName));
        text.AppendLine();
        text.Append("**Document** `").Append(ProjectValidator.Uuid(sheet.DocumentId))
            .Append("` · **Format** v").Append(Number(sheet.FormatVersion))
            .Append(" · **Color space** ").Append(Cell(sheet.ColorSpace))
            .Append(" · **Resolution** ").Append(Decimal(sheet.ResolutionDpi)).AppendLine(" DPI");

        AppendCanvasSection(text, sheet);
        AppendLayerSection(text, sheet);
        AppendFontSection(text, sheet);
        AppendAssetSection(text, sheet);
        AppendMediaSection(text, sheet);
        AppendCoverageSection(text, sheet);
        AppendReadinessSection(text, sheet);

        text.AppendLine();
        text.AppendLine("---");
        text.AppendLine();
        text.AppendLine("_Decoded bytes count four bytes per image pixel and one per mask pixel. A SHA-256 digest covers");
        text.AppendLine("an asset's dimensions and decoded pixels with the kind folded in, so it identifies the picture a");
        text.AppendLine("renderer draws rather than a particular PNG encoding, and the ledger digest covers the ledger's");
        text.AppendLine("own rows. Media sources are listed by name, duration and size and are not hashed._");
        return text.ToString();
    }

    /// <summary>
    /// Classifies one layer into the kind a sheet counts it as. The order is the one the enum documents:
    /// folder, adjustment, web scene, type, shape, and raster for everything else.
    /// </summary>
    public static ProjectLayerKind ClassifyLayer(ProjectLayerRecord layer)
    {
        ArgumentNullException.ThrowIfNull(layer);
        if (layer.IsGroupOrFalse) return ProjectLayerKind.Group;
        if (layer.Adjustment is not null) return ProjectLayerKind.Adjustment;
        if (layer.WebScene is not null) return ProjectLayerKind.WebScene;
        if (layer.Text is not null) return ProjectLayerKind.Text;
        if (layer.Shape is not null) return ProjectLayerKind.Shape;
        return ProjectLayerKind.Raster;
    }

    /// <summary>The name a delivery sheet prints for a layer kind.</summary>
    public static string LayerKindName(ProjectLayerKind kind) => kind switch
    {
        ProjectLayerKind.Raster => "Raster",
        ProjectLayerKind.Text => "Text",
        ProjectLayerKind.Shape => "Shape",
        ProjectLayerKind.Group => "Group",
        ProjectLayerKind.Adjustment => "Adjustment",
        ProjectLayerKind.WebScene => "Web scene",
        _ => "Layer",
    };

    /// <summary>The name a delivery sheet prints for an asset kind.</summary>
    public static string AssetKindName(ProjectAssetKind kind) => kind switch
    {
        ProjectAssetKind.Image => "Image",
        ProjectAssetKind.Mask => "Mask",
        _ => "Asset",
    };

    /// <summary>The name a delivery sheet prints for a readiness band.</summary>
    public static string ReadinessName(ProjectDeliveryReadiness readiness) => readiness switch
    {
        ProjectDeliveryReadiness.Ready => "Ready",
        ProjectDeliveryReadiness.NeedsReview => "Needs review",
        _ => "Not ready",
    };

    /// <summary>The sentence a sheet prints under the score: what the band means for handing the project over.</summary>
    public static string ReadinessDescription(ProjectDeliveryReadiness readiness) => readiness switch
    {
        ProjectDeliveryReadiness.Ready => "ready to deliver",
        ProjectDeliveryReadiness.NeedsReview => "deliverable after a review",
        _ => "not deliverable as it stands",
    };

    /// <summary>The band a 0–100 score falls in.</summary>
    public static ProjectDeliveryReadiness ReadinessFor(int score) => score >= ReadyScore
        ? ProjectDeliveryReadiness.Ready
        : score >= NeedsReviewScore ? ProjectDeliveryReadiness.NeedsReview : ProjectDeliveryReadiness.NotReady;

    // ---- measurement ----

    /// <summary>
    /// Every layer that shows. A layer shows when it and every folder above it are visible; a parent
    /// chain that leads nowhere is treated as a root, and the walk is capped at the same 64 levels the
    /// renderer's hierarchy walk uses, so a malformed manifest cannot spin here.
    /// </summary>
    private static HashSet<Guid> EffectiveVisibility(IReadOnlyList<ProjectLayerRecord> layers)
    {
        var byId = new Dictionary<Guid, ProjectLayerRecord>(layers.Count);
        foreach (var layer in layers) byId.TryAdd(layer.Id, layer);
        var visible = new HashSet<Guid>();
        foreach (var layer in layers)
        {
            if (!layer.IsVisible) continue;
            bool shows = true;
            Guid? current = layer.ParentId;
            for (int depth = 0; current is { } parentId && depth < 64; depth++)
            {
                if (!byId.TryGetValue(parentId, out var parent)) break;
                if (!parent.IsVisible) { shows = false; break; }
                current = parent.ParentId;
            }
            if (shows) visible.Add(layer.Id);
        }
        return visible;
    }

    /// <summary>One row per kind in enum order, counted by layer own kind and by effective visibility.</summary>
    private static ProjectLayerKindCount[] CountLayerKinds(IReadOnlyList<ProjectLayerRecord> layers, HashSet<Guid> visible)
    {
        var kinds = Enum.GetValues<ProjectLayerKind>();
        var rows = new ProjectLayerKindCount[kinds.Length];
        for (int index = 0; index < kinds.Length; index++)
        {
            var kind = kinds[index];
            int count = 0, shown = 0;
            foreach (var layer in layers)
            {
                if (ClassifyLayer(layer) != kind) continue;
                count++;
                if (visible.Contains(layer.Id)) shown++;
            }
            rows[index] = new ProjectLayerKindCount { Kind = kind, Count = count, VisibleCount = shown };
        }
        return rows;
    }

    /// <summary>
    /// Every face the type layers use, from the layer's own face and from each per-letter face run. A
    /// layer is counted once per face however many runs name it, and an empty face name — which only a
    /// hand-written manifest produces — is skipped rather than listed as a blank row.
    /// </summary>
    private static ProjectFontUsage[] CollectFonts(IReadOnlyList<ProjectLayerRecord> layers)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var layer in layers)
        {
            if (layer.Text is not { } text) continue;
            var faces = new HashSet<string>(StringComparer.Ordinal);
            if (!string.IsNullOrWhiteSpace(text.FontName)) faces.Add(text.FontName.Trim());
            if (text.FontRuns is { } runs)
            {
                foreach (var run in runs)
                    if (!string.IsNullOrWhiteSpace(run.FontName)) faces.Add(run.FontName.Trim());
            }
            foreach (var face in faces) counts[face] = counts.GetValueOrDefault(face) + 1;
        }
        return counts
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => new ProjectFontUsage { FontName = pair.Key, LayerCount = pair.Value })
            .ToArray();
    }

    /// <summary>
    /// Fills the asset ledger and the missing list from the snapshot's two raster tables. Referenced
    /// rasters come first in layer order, image before mask, then the rasters nothing references in
    /// layer-id order. A layer that names a file the snapshot holds no surface for is reported as
    /// missing instead of silently dropped.
    /// </summary>
    private static void CollectAssets(ProjectSnapshot snapshot, IReadOnlyList<ProjectLayerRecord> layers,
        Dictionary<Guid, ProjectLayerRecord> byId, List<AssetManifestEntry> assets, List<MissingAssetEntry> missing)
    {
        var referencedImages = new HashSet<Guid>();
        var referencedMasks = new HashSet<Guid>();
        foreach (var layer in layers)
        {
            if (layer.ImageFile is { } imageFile)
            {
                referencedImages.Add(layer.Id);
                if (snapshot.Images is { } images && images.TryGetValue(layer.Id, out var image))
                    assets.Add(Measure(layer, ProjectAssetKind.Image, imageFile, image, referenced: true));
                else
                    missing.Add(new MissingAssetEntry
                    {
                        LayerId = layer.Id, LayerName = layer.Name, Kind = ProjectAssetKind.Image, FileName = imageFile,
                    });
            }
            if (layer.MaskFile is { } maskFile)
            {
                referencedMasks.Add(layer.Id);
                if (snapshot.Masks is { } masks && masks.TryGetValue(layer.Id, out var mask))
                    assets.Add(Measure(layer, ProjectAssetKind.Mask, maskFile, mask, referenced: true));
                else
                    missing.Add(new MissingAssetEntry
                    {
                        LayerId = layer.Id, LayerName = layer.Name, Kind = ProjectAssetKind.Mask, FileName = maskFile,
                    });
            }
        }

        foreach (var pair in OrderedOrphans(snapshot.Images, referencedImages))
            assets.Add(Measure(LayerName(byId, pair.Key), pair.Key, ProjectAssetKind.Image, "", pair.Value));
        foreach (var pair in OrderedOrphans(snapshot.Masks, referencedMasks))
            assets.Add(Measure(LayerName(byId, pair.Key), pair.Key, ProjectAssetKind.Mask, "", pair.Value));
    }

    /// <summary>The surfaces nothing references, in layer-id order so two sheets agree on the tail of the ledger.</summary>
    private static IEnumerable<KeyValuePair<Guid, T>> OrderedOrphans<T>(IReadOnlyDictionary<Guid, T>? table, HashSet<Guid> referenced)
    {
        if (table is null) return [];
        return table.Where(pair => !referenced.Contains(pair.Key)).OrderBy(pair => pair.Key);
    }

    private static string LayerName(Dictionary<Guid, ProjectLayerRecord> byId, Guid id) =>
        byId.TryGetValue(id, out var layer) ? layer.Name : "";

    private static AssetManifestEntry Measure(ProjectLayerRecord layer, ProjectAssetKind kind, string fileName,
        Surface image, bool referenced) => new()
        {
            OwnerLayerId = layer.Id,
            LayerName = layer.Name,
            Kind = kind,
            FileName = fileName,
            Width = image.Width,
            Height = image.Height,
            ByteCount = image.PixelCount * ImageBytesPerPixel,
            Sha256 = HashPixels(image),
            IsReferenced = referenced,
        };

    private static AssetManifestEntry Measure(ProjectLayerRecord layer, ProjectAssetKind kind, string fileName,
        MaskSurface mask, bool referenced) => new()
        {
            OwnerLayerId = layer.Id,
            LayerName = layer.Name,
            Kind = kind,
            FileName = fileName,
            Width = mask.Width,
            Height = mask.Height,
            ByteCount = mask.PixelCount * MaskBytesPerPixel,
            Sha256 = HashPixels(mask),
            IsReferenced = referenced,
        };

    private static AssetManifestEntry Measure(string layerName, Guid ownerId, ProjectAssetKind kind, string fileName,
        Surface image) => new()
        {
            OwnerLayerId = ownerId,
            LayerName = layerName,
            Kind = kind,
            FileName = fileName,
            Width = image.Width,
            Height = image.Height,
            ByteCount = image.PixelCount * ImageBytesPerPixel,
            Sha256 = HashPixels(image),
            IsReferenced = false,
        };

    private static AssetManifestEntry Measure(string layerName, Guid ownerId, ProjectAssetKind kind, string fileName,
        MaskSurface mask) => new()
        {
            OwnerLayerId = ownerId,
            LayerName = layerName,
            Kind = kind,
            FileName = fileName,
            Width = mask.Width,
            Height = mask.Height,
            ByteCount = mask.PixelCount * MaskBytesPerPixel,
            Sha256 = HashPixels(mask),
            IsReferenced = false,
        };

    /// <summary>
    /// The SHA-256 of an image's visible bytes, the kind and dimensions first. Only the pixels inside the
    /// width are hashed, so two surfaces of the same picture fingerprint the same however their rows are
    /// padded for alignment.
    /// </summary>
    private static string HashPixels(Surface image)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> header = stackalloc byte[9];
        header[0] = (byte)'I';
        BinaryPrimitives.WriteInt32LittleEndian(header[1..], image.Width);
        BinaryPrimitives.WriteInt32LittleEndian(header[5..], image.Height);
        hash.AppendData(header);
        for (int y = 0; y < image.Height; y++)
            hash.AppendData(image.Pixels, y * image.Stride, image.Width * ImageBytesPerPixel);
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    /// <summary>The SHA-256 of a mask's coverage bytes, the kind and dimensions first, so coverage groups.</summary>
    private static string HashPixels(MaskSurface mask)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> header = stackalloc byte[9];
        header[0] = (byte)'M';
        BinaryPrimitives.WriteInt32LittleEndian(header[1..], mask.Width);
        BinaryPrimitives.WriteInt32LittleEndian(header[5..], mask.Height);
        hash.AppendData(header);
        hash.AppendData(mask.Pixels, 0, mask.Width * mask.Height);
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    /// <summary>
    /// The digest of the ledger's rows: one canonical line per asset holding the kind, the file name, the
    /// dimensions, the decoded bytes and the asset's own digest. Two ledgers that differ in any of those,
    /// in any entry, or in entry order, get different bytes.
    /// </summary>
    private static string LedgerDigest(IReadOnlyList<AssetManifestEntry> assets)
    {
        var rows = new StringBuilder(assets.Count * 96);
        foreach (var asset in assets)
        {
            rows.Append((int)asset.Kind).Append('|')
                .Append(asset.FileName).Append('|')
                .Append(asset.Width.ToString(CultureInfo.InvariantCulture)).Append('|')
                .Append(asset.Height.ToString(CultureInfo.InvariantCulture)).Append('|')
                .Append(asset.ByteCount.ToString(CultureInfo.InvariantCulture)).Append('|')
                .Append(asset.Sha256).Append('\n');
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rows.ToString())));
    }

    /// <summary>
    /// The media sources the manifest references, in manifest order, each with the number of clips that
    /// play it and whether the loaded package resolved it to a file.
    /// </summary>
    private static ProjectMediaEntry[] CollectMedia(List<ProjectMediaAsset>? media, ProjectTimeline? timeline,
        IReadOnlyDictionary<Guid, string>? resolvedFiles)
    {
        if (media is not { Count: > 0 }) return [];
        var clips = new Dictionary<Guid, int>();
        if (timeline?.Tracks is { } tracks)
        {
            foreach (var track in tracks)
            {
                if (track.Media is not { } clip) continue;
                clips[clip.AssetId] = clips.GetValueOrDefault(clip.AssetId) + 1;
            }
        }

        var entries = new ProjectMediaEntry[media.Count];
        for (int index = 0; index < media.Count; index++)
        {
            var asset = media[index];
            entries[index] = new ProjectMediaEntry
            {
                AssetId = asset.Id,
                Name = asset.Name,
                Extension = asset.Extension,
                HasVideo = asset.HasVideo,
                HasAudio = asset.HasAudio,
                Width = asset.HasVideo ? asset.Width : 0,
                Height = asset.HasVideo ? asset.Height : 0,
                DurationSeconds = asset.DurationTicks / (double)TimeSpan.TicksPerSecond,
                ClipCount = clips.GetValueOrDefault(asset.Id),
                IsResolved = asset.Id != Guid.Empty && resolvedFiles is not null && resolvedFiles.ContainsKey(asset.Id),
            };
        }
        return entries;
    }

    /// <summary>
    /// Counts the frames at least one visible layer is present on, as the union of each layer's window:
    /// a layer with a track is present on its half-open clip, and a layer without one is present for the
    /// whole timeline. Folders are left out because they draw nothing; adjustments are not, because they
    /// do change the frame.
    /// </summary>
    private static int MeasureCoveredFrames(IReadOnlyList<ProjectLayerRecord> layers, HashSet<Guid> visible,
        ProjectTimeline timeline)
    {
        int duration = timeline.DurationFrames;
        if (duration <= 0) return 0;
        var tracks = new Dictionary<Guid, LayerAnimationTrack>();
        if (timeline.Tracks is { } declared)
        {
            foreach (var track in declared) tracks.TryAdd(track.LayerId, track);
        }

        var spans = new List<(int Start, int End)>(layers.Count);
        foreach (var layer in layers)
        {
            if (layer.IsGroupOrFalse || !visible.Contains(layer.Id)) continue;
            int start = 0, end = duration;
            if (tracks.TryGetValue(layer.Id, out var track))
            {
                start = Math.Max(0, track.InFrame);
                end = Math.Min(duration, track.OutFrame);
            }
            if (end > start) spans.Add((start, end));
        }

        spans.Sort((left, right) => left.Start != right.Start
            ? left.Start.CompareTo(right.Start)
            : left.End.CompareTo(right.End));
        int covered = 0, cursor = 0;
        foreach (var span in spans)
        {
            int start = Math.Max(span.Start, cursor);
            if (span.End <= start) continue;
            covered += span.End - start;
            cursor = span.End;
        }
        return Math.Min(covered, duration);
    }

    /// <summary>
    /// Coverage as a ratio. A timeline reports covered frames over its duration; a still project, which
    /// has no frames to leave empty, reports full coverage when something visible exists and none when
    /// nothing does.
    /// </summary>
    private static double Coverage(int durationFrames, int coveredFrames, bool hasTimeline, bool hasVisibleLayer)
    {
        if (!hasTimeline) return hasVisibleLayer ? 1 : 0;
        if (durationFrames <= 0) return hasVisibleLayer ? 1 : 0;
        return Math.Clamp(coveredFrames / (double)durationFrames, 0, 1);
    }

    /// <summary>Keyframes across every property list of every track.</summary>
    private static int KeyframeCount(ProjectTimeline? timeline)
    {
        if (timeline?.Tracks is not { } tracks) return 0;
        int count = 0;
        foreach (var track in tracks)
        {
            foreach (var property in Enum.GetValues<AnimationProperty>()) count += track.Keys(property).Count;
        }
        return count;
    }

    // ---- readiness ----

    /// <summary>
    /// The score and the sentences behind it. The order of the sentences is the order of the deductions,
    /// most serious first, so the top of the list is the item to fix first.
    /// </summary>
    private static (int Score, IReadOnlyList<string> Notes) Score(IReadOnlyList<ProjectLayerRecord> layers,
        int visibleLayerCount, IReadOnlyList<MissingAssetEntry> missing, IReadOnlyList<AssetManifestEntry> assets,
        IReadOnlyList<ProjectMediaEntry> media, bool hasTimeline, int durationFrames, int coveredFrames)
    {
        var notes = new List<string>();
        int deductions = 0;

        if (layers.Count == 0)
        {
            deductions += EmptyProjectDeduction;
            notes.Add("The project has no layers, so a delivery would contain nothing.");
        }
        else
        {
            if (visibleLayerCount == 0)
            {
                deductions += NothingVisibleDeduction;
                notes.Add("Every layer is hidden, so a delivery would render the empty canvas.");
            }

            if (missing.Count > 0)
            {
                deductions += Math.Min(missing.Count * MissingAssetDeduction, MissingAssetDeductionCap);
                notes.Add($"{Plural(missing.Count, "raster asset")} named by the manifest "
                    + (missing.Count == 1 ? "is" : "are") + " absent from the package.");
            }

            int orphans = assets.Count(asset => !asset.IsReferenced);
            if (orphans > 0)
            {
                deductions += Math.Min(orphans * OrphanAssetDeduction, OrphanAssetDeductionCap);
                notes.Add($"{Plural(orphans, "raster asset")} held by the package "
                    + (orphans == 1 ? "is" : "are") + " referenced by no layer.");
            }

            int unnamed = layers.Count(layer => string.IsNullOrWhiteSpace(layer.Name));
            if (unnamed > 0)
            {
                deductions += Math.Min(unnamed * UnnamedLayerDeduction, UnnamedLayerDeductionCap);
                notes.Add($"{Plural(unnamed, "layer")} of {Number(layers.Count)} "
                    + (unnamed == 1 ? "has" : "have") + " no name.");
            }

            int unresolved = media.Count(entry => !entry.IsResolved);
            if (unresolved > 0)
            {
                deductions += Math.Min(unresolved * UnresolvedMediaDeduction, UnresolvedMediaDeductionCap);
                notes.Add($"{Plural(unresolved, "media source")} "
                    + (unresolved == 1 ? "has" : "have") + " no file beside the manifest.");
            }

            if (hasTimeline && durationFrames > 0 && coveredFrames < durationFrames)
            {
                int uncovered = durationFrames - coveredFrames;
                int penalty = (int)Math.Round(uncovered / (double)durationFrames * CoverageDeduction, MidpointRounding.AwayFromZero);
                deductions += Math.Clamp(penalty, 1, CoverageDeduction);
                notes.Add($"The timeline is covered for {(int)Math.Round(coveredFrames * 100d / durationFrames)}% of its "
                    + $"{Number(durationFrames)} frames; {Number(uncovered)} frames show nothing.");
            }
        }

        int score = Math.Clamp(MaximumReadinessScore - deductions, 0, MaximumReadinessScore);
        if (score == MaximumReadinessScore && notes.Count == 0)
            notes.Add("No delivery blockers: the asset ledger is complete, every layer is named, and the timeline is fully covered.");
        return (score, notes);
    }

    // ---- markdown ----

    private static void AppendCanvasSection(StringBuilder text, ProjectProductionSheet sheet)
    {
        text.AppendLine();
        text.AppendLine("## Canvas and timeline");
        text.AppendLine();
        text.AppendLine("| Property | Value |");
        text.AppendLine("| --- | --- |");
        text.Append("| Canvas | ").Append(Number(sheet.Width)).Append(" × ").Append(Number(sheet.Height))
            .Append(" px (").Append(Decimal(sheet.Megapixels, 2)).AppendLine(" MP) |");
        text.Append("| Aspect ratio | ").Append(Cell(sheet.AspectRatio)).AppendLine(" |");
        text.Append("| Color space | ").Append(Cell(sheet.ColorSpace)).Append(" at ")
            .Append(Decimal(sheet.ResolutionDpi)).AppendLine(" DPI |");
        if (sheet.HasTimeline)
        {
            text.Append("| Frame rate | ").Append(Number(sheet.FramesPerSecond)).AppendLine(" fps |");
            text.Append("| Duration | ").Append(Number(sheet.DurationFrames)).Append(" frames (")
                .Append(Decimal(sheet.DurationSeconds, 3)).AppendLine(" s) |");
            text.Append("| Playback | ").Append(sheet.Loop ? "loops" : "holds the last frame").AppendLine(" |");
            text.Append("| Animation | ").Append(Number(sheet.TrackCount)).Append(" tracks, ")
                .Append(Number(sheet.KeyframeCount)).AppendLine(" keyframes |");
        }
        else
        {
            text.AppendLine("| Timeline | None; the project is a single still frame |");
        }
    }

    private static void AppendLayerSection(StringBuilder text, ProjectProductionSheet sheet)
    {
        text.AppendLine();
        text.AppendLine("## Layers");
        text.AppendLine();
        text.Append("- ").Append(Number(sheet.LayerCount)).Append(" layers: ")
            .Append(Number(sheet.VisibleLayerCount)).Append(" visible, ")
            .Append(Number(sheet.HiddenLayerCount)).AppendLine(" hidden");
        text.AppendLine();
        text.AppendLine("| Kind | Layers | Visible | Hidden |");
        text.AppendLine("| --- | ---: | ---: | ---: |");
        foreach (var row in sheet.LayerKinds)
        {
            text.Append("| ").Append(Cell(row.KindName)).Append(" | ").Append(Number(row.Count)).Append(" | ")
                .Append(Number(row.VisibleCount)).Append(" | ").Append(Number(row.HiddenCount)).AppendLine(" |");
        }
        text.Append("| **Total** | **").Append(Number(sheet.LayerCount)).Append("** | **")
            .Append(Number(sheet.VisibleLayerCount)).Append("** | **").Append(Number(sheet.HiddenLayerCount))
            .AppendLine("** |");
    }

    private static void AppendFontSection(StringBuilder text, ProjectProductionSheet sheet)
    {
        text.AppendLine();
        text.AppendLine("## Fonts");
        text.AppendLine();
        if (sheet.Fonts.Count == 0)
        {
            text.AppendLine("_No type layers, so the project uses no fonts._");
            return;
        }
        text.AppendLine("| Font | Layers |");
        text.AppendLine("| --- | ---: |");
        foreach (var font in sheet.Fonts)
        {
            text.Append("| ").Append(Cell(font.FontName)).Append(" | ").Append(Number(font.LayerCount))
                .AppendLine(" |");
        }
    }

    private static void AppendAssetSection(StringBuilder text, ProjectProductionSheet sheet)
    {
        text.AppendLine();
        text.AppendLine("## Assets");
        text.AppendLine();
        if (!sheet.HasAssets && sheet.MissingAssetCount == 0)
        {
            text.AppendLine("_The package holds no raster assets._");
            return;
        }

        text.Append("- ").Append(Number(sheet.Assets.Count)).Append(" assets (")
            .Append(Plural(sheet.ImageAssetCount, "image")).Append(", ")
            .Append(Plural(sheet.MaskAssetCount, "mask")).Append("), ")
            .Append(Number(sheet.AssetByteCount)).Append(" bytes decoded (")
            .Append(Size(sheet.AssetByteCount)).AppendLine(")");
        text.Append("- ").Append(Number(sheet.OrphanAssetCount)).Append(" unreferenced, ")
            .Append(Number(sheet.MissingAssetCount)).AppendLine(" missing");
        if (sheet.HasAssets)
            text.Append("- Ledger SHA-256 `").Append(sheet.AssetLedgerDigest).AppendLine("`");

        if (sheet.HasAssets)
        {
            text.AppendLine();
            text.AppendLine("| # | Kind | Layer | File | Dimensions | Bytes | SHA-256 |");
            text.AppendLine("| ---: | --- | --- | --- | --- | ---: | --- |");
            for (int index = 0; index < sheet.Assets.Count; index++)
            {
                var asset = sheet.Assets[index];
                text.Append("| ").Append(Number(index + 1)).Append(" | ").Append(Cell(asset.KindName)).Append(" | ")
                    .Append(Cell(asset.LayerName.Length == 0 ? "(no layer)" : asset.LayerName)).Append(" | ")
                    .Append(Cell(asset.FileName.Length == 0 ? "(unreferenced)" : asset.FileName)).Append(" | ")
                    .Append(Number(asset.Width)).Append(" × ").Append(Number(asset.Height)).Append(" | ")
                    .Append(Number(asset.ByteCount)).Append(" | `").Append(asset.Sha256Prefix).AppendLine("` |");
            }
        }

        if (sheet.MissingAssetCount > 0)
        {
            text.AppendLine();
            text.AppendLine("### Missing assets");
            text.AppendLine();
            text.AppendLine("| Kind | Layer | File |");
            text.AppendLine("| --- | --- | --- |");
            foreach (var entry in sheet.MissingAssets)
            {
                text.Append("| ").Append(Cell(entry.KindName)).Append(" | ").Append(Cell(entry.LayerName))
                    .Append(" | ").Append(Cell(entry.FileName)).AppendLine(" |");
            }
        }
    }

    private static void AppendMediaSection(StringBuilder text, ProjectProductionSheet sheet)
    {
        if (sheet.Media.Count == 0) return;
        text.AppendLine();
        text.AppendLine("## Media sources");
        text.AppendLine();
        text.Append("- ").Append(Plural(sheet.Media.Count, "source")).Append(", ")
            .Append(Number(sheet.UnresolvedMediaCount))
            .AppendLine(" without a file in the package; media is stored beside the manifest and is not hashed");
        text.AppendLine();
        text.AppendLine("| Source | Streams | Duration | Size | Clips | State |");
        text.AppendLine("| --- | --- | ---: | --- | ---: | --- |");
        foreach (var entry in sheet.Media)
        {
            text.Append("| ").Append(Cell(entry.Name + entry.Extension)).Append(" | ").Append(Cell(entry.StreamSummary))
                .Append(" | ").Append(Decimal(entry.DurationSeconds, 3)).Append(" s | ")
                .Append(entry.HasVideo ? Number(entry.Width) + " × " + Number(entry.Height) : "—").Append(" | ")
                .Append(Number(entry.ClipCount)).Append(" | ")
                .Append(entry.IsResolved ? "resolved" : "missing file").AppendLine(" |");
        }
    }

    private static void AppendCoverageSection(StringBuilder text, ProjectProductionSheet sheet)
    {
        text.AppendLine();
        text.AppendLine("## Timeline coverage");
        text.AppendLine();
        if (!sheet.HasTimeline)
        {
            text.AppendLine("- No timeline: the document is a single still image, so it has no uncovered frames.");
            return;
        }
        text.Append("- ").Append(Number(sheet.CoveredFrames)).Append(" of ")
            .Append(Number(sheet.DurationFrames)).Append(" frames covered (")
            .Append(Number(sheet.CoveragePercent)).AppendLine("%)");
        text.Append("- ").Append(Number(sheet.UncoveredFrames)).AppendLine(" frames show nothing");
    }

    private static void AppendReadinessSection(StringBuilder text, ProjectProductionSheet sheet)
    {
        text.AppendLine();
        text.AppendLine("## Delivery readiness");
        text.AppendLine();
        text.Append("**Readiness: ").Append(Number(sheet.ReadinessScore)).Append(" / ")
            .Append(Number(MaximumReadinessScore)).Append(" — ").Append(Cell(sheet.ReadinessName))
            .AppendLine("**");
        text.AppendLine();
        text.Append("The project is ").Append(ReadinessDescription(sheet.Readiness)).AppendLine(".");
        if (sheet.Notes.Count == 0) return;
        text.AppendLine();
        foreach (var note in sheet.Notes) text.Append("- ").AppendLine(note);
    }

    // ---- text ----

    /// <summary>
    /// The project's name as a one-line heading: the first line of what the caller passed, trimmed, and
    /// shortened rather than allowed to run across the page. A nameless project is named for the sheet.
    /// </summary>
    private static string SheetName(string? projectName)
    {
        if (string.IsNullOrWhiteSpace(projectName)) return UntitledProjectName;
        var name = projectName.Trim();
        int lineBreak = name.IndexOfAny(['\r', '\n']);
        if (lineBreak >= 0) name = name[..lineBreak].Trim();
        if (name.Length == 0) return UntitledProjectName;
        return name.Length <= 200 ? name : name[..200].TrimEnd() + "…";
    }

    /// <summary>The canvas shape reduced to coprime terms, or an em dash when a dimension is unusable.</summary>
    private static string AspectRatio(int width, int height)
    {
        if (width <= 0 || height <= 0) return "—";
        int divisor = GreatestCommonDivisor(width, height);
        return (width / divisor).ToString(CultureInfo.InvariantCulture) + ":"
            + (height / divisor).ToString(CultureInfo.InvariantCulture);
    }

    private static int GreatestCommonDivisor(int left, int right)
    {
        while (right != 0) (left, right) = (right, left % right);
        return left == 0 ? 1 : Math.Abs(left);
    }

    /// <summary>A count with an invariant thousands separator, so two machines print the same digits.</summary>
    private static string Number(long value) => value.ToString("N0", CultureInfo.InvariantCulture);

    private static string Number(int value) => Number((long)value);

    /// <summary>
    /// A decimal with the given places, or the shortest exact form when the value has none to show — a
    /// 300 DPI project prints <c>300</c>, not <c>300.00</c>.
    /// </summary>
    private static string Decimal(double value, int places = 2)
    {
        if (!double.IsFinite(value)) return "—";
        return value == Math.Floor(value) && places <= 2
            ? value.ToString("0", CultureInfo.InvariantCulture)
            : value.ToString("0." + new string('#', places), CultureInfo.InvariantCulture);
    }

    /// <summary>A byte count in the unit that reads best, binary units with one decimal.</summary>
    private static string Size(long bytes)
    {
        if (bytes < 1024) return bytes.ToString(CultureInfo.InvariantCulture) + " B";
        string[] units = ["KB", "MB", "GB", "TB"];
        double value = bytes;
        int unit = -1;
        do { value /= 1024; unit++; } while (value >= 1024 && unit < units.Length - 1);
        return value.ToString("0.#", CultureInfo.InvariantCulture) + " " + units[unit];
    }

    /// <summary>
    /// Text made safe for a Markdown table cell: a pipe would split the row and a line break would end it,
    /// so both are folded into plain text.
    /// </summary>
    private static string Cell(string value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        var cell = new StringBuilder(value.Length);
        bool spaced = false;
        foreach (char character in value)
        {
            if (character is '\r' or '\n' or '\t') { if (!spaced) cell.Append(' '); spaced = true; continue; }
            spaced = false;
            if (character == '|') cell.Append('\\');
            cell.Append(character);
        }
        return cell.ToString().Trim();
    }

    /// <summary>One item or a counted plural, so a note reads as a sentence rather than as a template.</summary>
    private static string Plural(int count, string singular, string? plural = null) =>
        Number(count) + " " + (count == 1 ? singular : plural ?? singular + "s");
}
