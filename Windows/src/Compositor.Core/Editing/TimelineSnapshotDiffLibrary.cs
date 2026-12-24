using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Compositor.Core;

/// <summary>Which side of a snapshot comparison a layer appeared on.</summary>
public enum LayerDiffKind
{
    /// <summary>The layer exists only in the newer snapshot.</summary>
    Added,

    /// <summary>The layer exists only in the older snapshot.</summary>
    Removed,

    /// <summary>The layer exists on both sides but at least one field or key differs.</summary>
    Modified,
}

/// <summary>
/// One field that differs between two snapshots. <see cref="Before"/> and <see cref="After"/> are
/// already rendered as invariant text — a number, a flag, a name, a UUID or a compact JSON fragment —
/// so a report can be printed without knowing which model type the field came from.
/// </summary>
public sealed record SnapshotFieldChange(string Field, string Before, string After);

/// <summary>One layer's part of a <see cref="ProjectSnapshotDiffReport"/>.</summary>
public sealed record LayerDiffEntry
{
    /// <summary>The layer's UUID, stable across both snapshots.</summary>
    public required Guid LayerId { get; init; }

    public required LayerDiffKind Kind { get; init; }

    /// <summary>The layer's name in the snapshot that holds it: the newer one for added and modified
    /// layers, the older one for a removed layer.</summary>
    public required string Name { get; init; }

    /// <summary>Every field that differs, in a stable order. Empty for an added or removed layer,
    /// which is reported as one whole-layer change.</summary>
    public required IReadOnlyList<SnapshotFieldChange> Changes { get; init; }

    /// <summary>Keyframes added, removed or edited on this layer. For an added layer it is the number
    /// of keys it brings, for a removed layer the number it took away.</summary>
    public int KeyframeChanges { get; init; }

    /// <summary>Effect kinds added, removed or edited on this layer, counted per kind (so a stroke
    /// whose size and color both moved is one effect change, and its fields appear in
    /// <see cref="Changes"/> individually).</summary>
    public int EffectChanges { get; init; }

    /// <summary>How many fields differ. An added or removed layer carries none and is counted by the
    /// report's <see cref="ProjectSnapshotDiffReport.TotalChanges"/> as a single change.</summary>
    public int ChangeCount => Changes.Count;
}

/// <summary>
/// The structured difference between two <see cref="ProjectSnapshot"/>s: canvas and timeline settings,
/// every layer added, removed or modified, the exact fields that moved on a modified layer, and how
/// many keyframes and effects were touched.
/// <para>
/// The comparison is structural, not pixel-wise: two snapshots compare equal when their manifests
/// match, even if one of them re-encoded the same raster. <see cref="ProjectSnapshot.Images"/> and
/// <see cref="ProjectSnapshot.Masks"/> are therefore never read, which is what lets a caller diff a
/// saved package against a baseline that was captured without decoding it.
/// </para>
/// </summary>
public sealed record ProjectSnapshotDiffReport
{
    public required int WidthBefore { get; init; }
    public required int WidthAfter { get; init; }
    public required int HeightBefore { get; init; }
    public required int HeightAfter { get; init; }

    /// <summary>The frame rate on each side, or 0 when that snapshot has no timeline at all.</summary>
    public required int FramesPerSecondBefore { get; init; }
    public required int FramesPerSecondAfter { get; init; }

    /// <summary>The duration in frames on each side, or 0 when that snapshot has no timeline.</summary>
    public required int DurationFramesBefore { get; init; }
    public required int DurationFramesAfter { get; init; }

    public required int LayerCountBefore { get; init; }
    public required int LayerCountAfter { get; init; }

    /// <summary>Document-wide fields that differ: canvas size, color space, resolution, document and
    /// active layer ids, guides, media assets and the timeline's settings.</summary>
    public required IReadOnlyList<SnapshotFieldChange> DocumentChanges { get; init; }

    public required IReadOnlyList<LayerDiffEntry> AddedLayers { get; init; }

    public required IReadOnlyList<LayerDiffEntry> RemovedLayers { get; init; }

    public required IReadOnlyList<LayerDiffEntry> ModifiedLayers { get; init; }

    /// <summary>Whether the canvas width or height moved.</summary>
    public bool CanvasChanged => WidthBefore != WidthAfter || HeightBefore != HeightAfter;

    /// <summary>Whether the project frame rate moved (a timeline appearing or vanishing counts).</summary>
    public bool FrameRateChanged => FramesPerSecondBefore != FramesPerSecondAfter;

    /// <summary>Whether the timeline's length in frames moved.</summary>
    public bool DurationChanged => DurationFramesBefore != DurationFramesAfter;

    /// <summary>Whether anything at all differs between the two snapshots.</summary>
    public bool HasChanges => TotalChanges > 0;

    /// <summary>
    /// Every individual change: each differing document field, each added or removed layer as one
    /// change, and each differing field on a modified layer (keyframes and effect kinds included).
    /// </summary>
    public int TotalChanges => DocumentChanges.Count + AddedLayers.Count + RemovedLayers.Count
        + ModifiedLayers.Sum(layer => layer.ChangeCount);

    /// <summary>Keyframes added, removed or edited anywhere in the document.</summary>
    public int KeyframeChanges => AddedLayers.Sum(layer => layer.KeyframeChanges)
        + RemovedLayers.Sum(layer => layer.KeyframeChanges)
        + ModifiedLayers.Sum(layer => layer.KeyframeChanges);

    /// <summary>Effect kinds added, removed or edited anywhere in the document.</summary>
    public int EffectChanges => AddedLayers.Sum(layer => layer.EffectChanges)
        + RemovedLayers.Sum(layer => layer.EffectChanges)
        + ModifiedLayers.Sum(layer => layer.EffectChanges);
}

/// <summary>
/// A precise structural diff between two project snapshots, the report it produces, and a comparison
/// against a live document's newest undo baseline.
/// <para>
/// <see cref="CompareSnapshots"/> keys layers by UUID, so a layer that was renamed is still the same
/// layer and a layer that was reordered is not a change. Canvas size, resolution, color space, the
/// timeline's rate, duration, loop flag and track count, and each layer's name, visibility, opacity,
/// blend mode, parent, grouping, image and mask asset names, mask settings, transform, clip window,
/// adjustment, text, shape, web scene, motion effects, pin rig, keyframes and effect kinds are all
/// compared field by field. Complex values are compared through their own manifest JSON, recursively,
/// so a report names the property that moved (<c>adjustment.brightness</c>, <c>text.fontSize</c>,
/// <c>effects.stroke</c>) instead of handing back two opaque blobs.
/// </para>
/// <para>
/// <see cref="FormatSummaryMarkdown"/> renders any report as a compact Markdown document — a summary
/// line, a table of document-level changes and a section per added, removed and modified layer — and
/// <see cref="FormatSummaryText"/> renders the same content as plain text.
/// </para>
/// <para>
/// <see cref="CompareWithUndoBaseline"/> compares a live document's current snapshot with the state
/// the next Undo would restore. A document with no undo history yields a zero-change report rather
/// than an exception, so a tool can call it unconditionally after any operation.
/// </para>
/// </summary>
public static class TimelineSnapshotDiffLibrary
{
    /// <summary>The animated properties in the order a report lists them.</summary>
    private static readonly AnimationProperty[] AnimationProperties = Enum.GetValues<AnimationProperty>();

    /// <summary>The effect kinds as the manifest's untyped <c>Effects</c> JSON spells them.</summary>
    private static readonly (string JsonName, string Field)[] EffectKinds =
    [
        ("stroke", "effects.stroke"), ("shadow", "effects.shadow"), ("colorOverlay", "effects.colorOverlay"),
        ("innerShadow", "effects.innerShadow"), ("outerGlow", "effects.outerGlow"), ("innerGlow", "effects.innerGlow"),
    ];

    /// <summary>How long a value may be before a Markdown table or list truncates it. The full value is
    /// always kept in the report itself, so a machine reader never sees the shortened form.</summary>
    private const int MarkdownValueLimit = 160;

    /// <summary>
    /// Compares two snapshots and returns every difference. Nothing is thrown for snapshots that hold
    /// the same state: the report simply has <see cref="ProjectSnapshotDiffReport.HasChanges"/> false.
    /// </summary>
    public static ProjectSnapshotDiffReport CompareSnapshots(ProjectSnapshot before, ProjectSnapshot after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);

        var beforeManifest = before.Manifest;
        var afterManifest = after.Manifest;
        var documentChanges = new List<SnapshotFieldChange>();

        AddChange(documentChanges, "canvas.width", Number(beforeManifest.Width), Number(afterManifest.Width));
        AddChange(documentChanges, "canvas.height", Number(beforeManifest.Height), Number(afterManifest.Height));
        AddChange(documentChanges, "canvas.colorSpace", Text(beforeManifest.ColorSpace), Text(afterManifest.ColorSpace));
        AddChange(documentChanges, "canvas.resolution", Number(beforeManifest.Resolution), Number(afterManifest.Resolution));
        AddChange(documentChanges, "canvas.guides", Number(beforeManifest.Guides?.Count), Number(afterManifest.Guides?.Count));
        AddChange(documentChanges, "document.id", Key(beforeManifest.DocumentId), Key(afterManifest.DocumentId));
        AddChange(documentChanges, "document.activeLayerId", Key(beforeManifest.ActiveLayerId), Key(afterManifest.ActiveLayerId));
        AddChange(documentChanges, "media.assets", Number(beforeManifest.Media?.Count), Number(afterManifest.Media?.Count));

        var beforeTimeline = beforeManifest.Timeline;
        var afterTimeline = afterManifest.Timeline;
        AddChange(documentChanges, "timeline", beforeTimeline is null ? "none" : "present",
            afterTimeline is null ? "none" : "present");
        if (beforeTimeline is not null && afterTimeline is not null)
        {
            AddChange(documentChanges, "timeline.framesPerSecond", Number(beforeTimeline.FramesPerSecond),
                Number(afterTimeline.FramesPerSecond));
            AddChange(documentChanges, "timeline.durationFrames", Number(beforeTimeline.DurationFrames),
                Number(afterTimeline.DurationFrames));
            AddChange(documentChanges, "timeline.loop", Flag(beforeTimeline.Loop), Flag(afterTimeline.Loop));
            AddChange(documentChanges, "timeline.tracks", Number(beforeTimeline.Tracks.Count),
                Number(afterTimeline.Tracks.Count));
        }

        var beforeLayers = LayersById(beforeManifest);
        var afterLayers = LayersById(afterManifest);
        var beforeTracks = TracksById(beforeManifest);
        var afterTracks = TracksById(afterManifest);

        // The newer manifest's order is the order a reader expects: the stack as it is now.
        var added = new List<LayerDiffEntry>();
        var modified = new List<LayerDiffEntry>();
        foreach (var layer in afterManifest.Layers)
        {
            if (!beforeLayers.TryGetValue(layer.Id, out var previous))
            {
                afterTracks.TryGetValue(layer.Id, out var track);
                added.Add(WholeLayerEntry(layer, track, LayerDiffKind.Added));
                continue;
            }
            beforeTracks.TryGetValue(layer.Id, out var beforeTrack);
            afterTracks.TryGetValue(layer.Id, out var afterTrack);
            var entry = CompareLayer(previous, layer, beforeTrack, afterTrack);
            if (entry.ChangeCount > 0) modified.Add(entry);
        }

        var removed = new List<LayerDiffEntry>();
        foreach (var layer in beforeManifest.Layers)
        {
            if (afterLayers.ContainsKey(layer.Id)) continue;
            beforeTracks.TryGetValue(layer.Id, out var track);
            removed.Add(WholeLayerEntry(layer, track, LayerDiffKind.Removed));
        }

        return new ProjectSnapshotDiffReport
        {
            WidthBefore = beforeManifest.Width,
            WidthAfter = afterManifest.Width,
            HeightBefore = beforeManifest.Height,
            HeightAfter = afterManifest.Height,
            FramesPerSecondBefore = beforeTimeline?.FramesPerSecond ?? 0,
            FramesPerSecondAfter = afterTimeline?.FramesPerSecond ?? 0,
            DurationFramesBefore = beforeTimeline?.DurationFrames ?? 0,
            DurationFramesAfter = afterTimeline?.DurationFrames ?? 0,
            LayerCountBefore = beforeManifest.Layers.Count,
            LayerCountAfter = afterManifest.Layers.Count,
            DocumentChanges = documentChanges,
            AddedLayers = added,
            RemovedLayers = removed,
            ModifiedLayers = modified,
        };
    }

    /// <summary>
    /// Compares a live document's current state with the state its newest undo step would restore —
    /// what the document looked like immediately before the last change. A document that has no undo
    /// history (a freshly opened project, or one whose history was trimmed away) returns a report with
    /// no changes instead of throwing, so a caller can diff after every operation without a guard.
    /// </summary>
    public static ProjectSnapshotDiffReport CompareWithUndoBaseline(EditorDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return document.UndoBaselineSnapshot is { } before
            ? CompareSnapshots(before, document.Snapshot)
            : UnchangedReport(document.Snapshot.Manifest);
    }

    /// <summary>
    /// Wraps a manifest in a snapshot that carries no decoded pixels. Since the comparison only reads
    /// the manifest, this is what a caller uses to diff a baseline that was stored as JSON, without
    /// paying to decode a package twice.
    /// </summary>
    public static ProjectSnapshot StructureOnlySnapshot(ProjectManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        return new ProjectSnapshot
        {
            Manifest = manifest,
            Images = new Dictionary<Guid, Surface>(),
            Masks = new Dictionary<Guid, MaskSurface>(),
        };
    }

    /// <summary>
    /// Renders a report as a compact Markdown document: a bullet summary, a table of document-level
    /// changes, then one section per added, removed and modified layer. With no changes the document
    /// is a heading and one sentence saying the two snapshots agree.
    /// </summary>
    public static string FormatSummaryMarkdown(ProjectSnapshotDiffReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        var text = new StringBuilder();
        text.AppendLine("# Snapshot diff");
        text.AppendLine();
        if (!report.HasChanges)
        {
            text.AppendLine(UnchangedSentence(report));
            return text.ToString();
        }

        text.AppendLine($"- **Changes:** {Number(report.TotalChanges)}");
        text.AppendLine($"- **Layers:** {Number(report.LayerCountBefore)} → {Number(report.LayerCountAfter)}"
            + $" ({Number(report.AddedLayers.Count)} added, {Number(report.RemovedLayers.Count)} removed,"
            + $" {Number(report.ModifiedLayers.Count)} modified)");
        text.AppendLine($"- **Canvas:** {CanvasSummary(report)}");
        text.AppendLine($"- **Timeline:** {TimelineSummary(report)}");
        if (report.KeyframeChanges > 0) text.AppendLine($"- **Keyframes:** {Number(report.KeyframeChanges)} changed");
        if (report.EffectChanges > 0) text.AppendLine($"- **Effects:** {Number(report.EffectChanges)} changed");

        if (report.DocumentChanges.Count > 0)
        {
            text.AppendLine();
            text.AppendLine("## Document");
            text.AppendLine();
            AppendTable(text, report.DocumentChanges);
        }

        AppendLayerSection(text, "Added layers", report.AddedLayers, withTable: false);
        AppendLayerSection(text, "Removed layers", report.RemovedLayers, withTable: false);
        AppendLayerSection(text, "Modified layers", report.ModifiedLayers, withTable: true);
        return text.ToString();
    }

    /// <summary>
    /// Renders the same report as plain text, for a terminal or a tool reply that is not Markdown.
    /// </summary>
    public static string FormatSummaryText(ProjectSnapshotDiffReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        var text = new StringBuilder();
        if (!report.HasChanges)
        {
            text.AppendLine("Snapshot diff: no changes.");
            text.AppendLine(UnchangedSentence(report));
            return text.ToString();
        }

        text.AppendLine($"Snapshot diff: {Count(report.TotalChanges, "change")}.");
        text.AppendLine($"  Layers: {Number(report.LayerCountBefore)} -> {Number(report.LayerCountAfter)}"
            + $" ({Number(report.AddedLayers.Count)} added, {Number(report.RemovedLayers.Count)} removed,"
            + $" {Number(report.ModifiedLayers.Count)} modified)");
        text.AppendLine($"  Canvas: {CanvasSummary(report, "->")}");
        text.AppendLine($"  Timeline: {TimelineSummary(report, "->")}");
        if (report.KeyframeChanges > 0) text.AppendLine($"  Keyframes: {Number(report.KeyframeChanges)} changed");
        if (report.EffectChanges > 0) text.AppendLine($"  Effects: {Number(report.EffectChanges)} changed");

        if (report.DocumentChanges.Count > 0)
        {
            text.AppendLine();
            text.AppendLine("Document:");
            foreach (var change in report.DocumentChanges)
                text.AppendLine($"  {change.Field}: {Shorten(change.Before)} -> {Shorten(change.After)}");
        }

        AppendTextSection(text, "Added layers", report.AddedLayers);
        AppendTextSection(text, "Removed layers", report.RemovedLayers);
        AppendTextSection(text, "Modified layers", report.ModifiedLayers);
        return text.ToString();
    }

    // ---- report sections ----

    private static void AppendLayerSection(StringBuilder text, string title, IReadOnlyList<LayerDiffEntry> layers,
        bool withTable)
    {
        if (layers.Count == 0) return;
        text.AppendLine();
        text.AppendLine($"## {title} ({Number(layers.Count)})");
        text.AppendLine();
        foreach (var layer in layers)
        {
            if (!withTable)
            {
                text.AppendLine($"- {LayerLine(layer)}{Detail(layer)}");
                continue;
            }
            text.AppendLine($"### {LayerName(layer)}{Detail(layer)}");
            text.AppendLine();
            AppendTable(text, layer.Changes);
            text.AppendLine();
        }
    }

    private static void AppendTextSection(StringBuilder text, string title, IReadOnlyList<LayerDiffEntry> layers)
    {
        if (layers.Count == 0) return;
        text.AppendLine();
        text.AppendLine($"{title} ({Number(layers.Count)}):");
        foreach (var layer in layers)
        {
            // Plain text, so no Markdown emphasis and no escaping: the row reads as the name and id.
            text.AppendLine($"  {layer.Name} ({layer.LayerId:D}){Detail(layer)}");
            foreach (var change in layer.Changes)
                text.AppendLine($"    {change.Field}: {Shorten(change.Before)} -> {Shorten(change.After)}");
        }
    }

    private static void AppendTable(StringBuilder text, IReadOnlyList<SnapshotFieldChange> changes)
    {
        text.AppendLine("| Field | Before | After |");
        text.AppendLine("| --- | --- | --- |");
        foreach (var change in changes)
            text.AppendLine($"| `{Cell(change.Field)}` | {Cell(change.Before)} | {Cell(change.After)} |");
    }

    private static string LayerLine(LayerDiffEntry layer) => $"**{Cell(layer.Name)}** (`{layer.LayerId:D}`)";

    private static string LayerName(LayerDiffEntry layer) => $"{Cell(layer.Name)} (`{layer.LayerId:D}`)";

    /// <summary>The keyframe and effect counts behind a layer row, or nothing when it has neither.</summary>
    private static string Detail(LayerDiffEntry layer)
    {
        var parts = new List<string>(2);
        if (layer.KeyframeChanges > 0) parts.Add(Count(layer.KeyframeChanges, "keyframe"));
        if (layer.EffectChanges > 0) parts.Add(Count(layer.EffectChanges, "effect"));
        return parts.Count == 0 ? "" : " — " + string.Join(", ", parts);
    }

    private static string Count(int count, string noun) =>
        count == 1 ? $"1 {noun}" : $"{Number(count)} {noun}s";

    private static string CanvasSummary(ProjectSnapshotDiffReport report) => CanvasSummary(report, "→");

    private static string CanvasSummary(ProjectSnapshotDiffReport report, string arrow) =>
        report.CanvasChanged
            ? $"{Number(report.WidthBefore)} × {Number(report.HeightBefore)} {arrow} {Number(report.WidthAfter)}"
                + $" × {Number(report.HeightAfter)}"
            : $"{Number(report.WidthBefore)} × {Number(report.HeightBefore)} (unchanged)";

    private static string TimelineSummary(ProjectSnapshotDiffReport report) => TimelineSummary(report, "→");

    private static string TimelineSummary(ProjectSnapshotDiffReport report, string arrow)
    {
        string Side(int framesPerSecond, int durationFrames) => framesPerSecond > 0
            ? $"{Number(framesPerSecond)} fps, {Number(durationFrames)} frames"
            : "none";
        return report.FrameRateChanged || report.DurationChanged
            ? $"{Side(report.FramesPerSecondBefore, report.DurationFramesBefore)} {arrow}"
                + $" {Side(report.FramesPerSecondAfter, report.DurationFramesAfter)}"
            : $"{Side(report.FramesPerSecondBefore, report.DurationFramesBefore)} (unchanged)";
    }

    private static string UnchangedSentence(ProjectSnapshotDiffReport report)
    {
        string timeline = report.FramesPerSecondBefore > 0
            ? $"{Number(report.FramesPerSecondBefore)} fps / {Number(report.DurationFramesBefore)}-frame timeline"
            : "no timeline";
        return $"No changes: both snapshots hold the same {Number(report.LayerCountBefore)} layers,"
            + $" the same {Number(report.WidthBefore)} × {Number(report.HeightBefore)} canvas, and the same {timeline}.";
    }

    // ---- layer comparison ----

    private static LayerDiffEntry CompareLayer(ProjectLayerRecord before, ProjectLayerRecord after,
        LayerAnimationTrack? beforeTrack, LayerAnimationTrack? afterTrack)
    {
        var builder = new LayerDiffBuilder();

        builder.Add("name", Text(before.Name), Text(after.Name));
        builder.Add("isVisible", Flag(before.IsVisible), Flag(after.IsVisible));
        builder.Add("opacity", Number(before.OpacityOrOne), Number(after.OpacityOrOne));
        builder.Add("blendMode", BlendMode(before), BlendMode(after));
        builder.Add("parentId", Key(before.ParentId), Key(after.ParentId));
        builder.Add("isGroup", Flag(before.IsGroupOrFalse), Flag(after.IsGroupOrFalse));
        builder.Add("image", Text(before.ImageFile), Text(after.ImageFile));
        builder.Add("mask", Text(before.MaskFile), Text(after.MaskFile));
        // A null MaskEnabled is a linked, enabled mask; false is the only off state.
        builder.Add("maskEnabled", Flag(before.MaskEnabled != false), Flag(after.MaskEnabled != false));
        builder.Add("maskSourceId", Key(before.MaskSourceId), Key(after.MaskSourceId));

        CompareTransform(builder, "transform", before.Transform, after.Transform);
        CompareTransform(builder, "maskPlacement", before.MaskPlacement, after.MaskPlacement);

        // The clip window is the layer's time range: absent means the layer shows on every frame.
        builder.Add("clip.inFrame", Number(beforeTrack?.InFrame), Number(afterTrack?.InFrame));
        builder.Add("clip.outFrame", Number(beforeTrack?.OutFrame), Number(afterTrack?.OutFrame));
        builder.Add("clip.contentOffsetFrames", Number(beforeTrack?.ContentOffsetFrames),
            Number(afterTrack?.ContentOffsetFrames));

        CompareJsonField(builder, "shape", before.Shape, after.Shape);
        CompareModeled(builder, "adjustment", before.Adjustment, after.Adjustment);
        CompareModeled(builder, "text", before.Text, after.Text);
        // A web scene carries its whole HTML document; only its presence is reported, not the source.
        ComparePresence(builder, "webScene", before.WebScene is not null, after.WebScene is not null);
        CompareModeled(builder, "clip.media", beforeTrack?.Media, afterTrack?.Media);
        CompareModeled(builder, "clip.motionEffects", beforeTrack?.MotionEffects, afterTrack?.MotionEffects);
        // Mesh clips and puppet rigs carry thousands of machine-authored vertices; their presence is
        // the structural fact, and a caller that needs the vertices compares the packages themselves.
        ComparePresence(builder, "clip.mesh", beforeTrack?.Mesh is not null, afterTrack?.Mesh is not null);
        ComparePresence(builder, "clip.pinAttachment", beforeTrack?.PinAttachment is not null,
            afterTrack?.PinAttachment is not null);

        CompareEffects(builder, before.Effects, after.Effects);
        CompareKeyframes(builder, beforeTrack, afterTrack);

        return new LayerDiffEntry
        {
            LayerId = after.Id,
            Kind = LayerDiffKind.Modified,
            Name = after.Name,
            Changes = builder.Changes,
            KeyframeChanges = builder.KeyframeChanges,
            EffectChanges = builder.EffectChanges,
        };
    }

    private static LayerDiffEntry WholeLayerEntry(ProjectLayerRecord layer, LayerAnimationTrack? track,
        LayerDiffKind kind) => new()
    {
        LayerId = layer.Id,
        Kind = kind,
        Name = layer.Name,
        Changes = [],
        KeyframeChanges = KeyframeCount(track),
        EffectChanges = EffectCount(layer.Effects),
    };

    private static void CompareTransform(LayerDiffBuilder builder, string prefix, LayerTransform? before,
        LayerTransform? after)
    {
        if (before is null && after is null) return;
        if (before is null)
        {
            builder.Add(prefix, "absent", "present");
            return;
        }
        if (after is null)
        {
            builder.Add(prefix, "present", "absent");
            return;
        }
        builder.Add(prefix + ".originX", Number(before.Origin.X), Number(after.Origin.X));
        builder.Add(prefix + ".originY", Number(before.Origin.Y), Number(after.Origin.Y));
        builder.Add(prefix + ".width", Number(before.Size.Width), Number(after.Size.Width));
        builder.Add(prefix + ".height", Number(before.Size.Height), Number(after.Size.Height));
        builder.Add(prefix + ".rotation", Number(before.Rotation), Number(after.Rotation));
        builder.Add(prefix + ".flipX", Flag(before.FlipX), Flag(after.FlipX));
        builder.Add(prefix + ".flipY", Flag(before.FlipY), Flag(after.FlipY));
        builder.Add(prefix + ".sampling", before.Sampling.ToString(), after.Sampling.ToString());
    }

    /// <summary>
    /// Compares two modeled records through their manifest JSON, property by property, so the report
    /// names the property that moved instead of the two records. Arrays and non-object values are
    /// compared as a whole.
    /// </summary>
    private static void CompareModeled<T>(LayerDiffBuilder builder, string prefix, T? before, T? after)
        where T : class
    {
        if (before is null && after is null) return;
        if (before is null)
        {
            builder.Add(prefix, "absent", "present");
            return;
        }
        if (after is null)
        {
            builder.Add(prefix, "present", "absent");
            return;
        }
        CompareJson(builder, prefix, JsonSerializer.SerializeToElement(before, ManifestJson.CompactOptions),
            JsonSerializer.SerializeToElement(after, ManifestJson.CompactOptions));
    }

    /// <summary>Compares a field the manifest already holds as JSON (a shape, an effect set).</summary>
    private static void CompareJsonField(LayerDiffBuilder builder, string prefix, JsonElement? before,
        JsonElement? after)
    {
        if (before is null && after is null) return;
        if (before is null)
        {
            builder.Add(prefix, "absent", "present");
            return;
        }
        if (after is null)
        {
            builder.Add(prefix, "present", "absent");
            return;
        }
        CompareJson(builder, prefix, before.Value, after.Value);
    }

    private static void CompareJson(LayerDiffBuilder builder, string prefix, JsonElement before, JsonElement after)
    {
        if (JsonElement.DeepEquals(before, after)) return;
        if (before.ValueKind != JsonValueKind.Object || after.ValueKind != JsonValueKind.Object)
        {
            builder.Add(prefix, Describe(before), Describe(after));
            return;
        }

        var names = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var property in before.EnumerateObject()) names.Add(property.Name);
        foreach (var property in after.EnumerateObject()) names.Add(property.Name);
        foreach (var name in names)
        {
            bool hasBefore = before.TryGetProperty(name, out var beforeValue);
            bool hasAfter = after.TryGetProperty(name, out var afterValue);
            if (hasBefore && hasAfter && JsonElement.DeepEquals(beforeValue, afterValue)) continue;
            if (hasBefore && hasAfter
                && beforeValue.ValueKind == JsonValueKind.Object && afterValue.ValueKind == JsonValueKind.Object)
            {
                CompareJson(builder, prefix + "." + name, beforeValue, afterValue);
                continue;
            }
            builder.Add(prefix + "." + name,
                hasBefore ? Describe(beforeValue) : "absent",
                hasAfter ? Describe(afterValue) : "absent");
        }
    }

    private static void ComparePresence(LayerDiffBuilder builder, string field, bool beforePresent,
        bool afterPresent)
    {
        if (beforePresent == afterPresent) return;
        builder.Add(field, beforePresent ? "present" : "absent", afterPresent ? "present" : "absent");
    }

    private static void CompareEffects(LayerDiffBuilder builder, JsonElement? beforeEffects,
        JsonElement? afterEffects)
    {
        foreach (var (jsonName, field) in EffectKinds)
        {
            bool hasBefore = TryEffect(beforeEffects, jsonName, out var beforeValue);
            bool hasAfter = TryEffect(afterEffects, jsonName, out var afterValue);
            if (!hasBefore && !hasAfter) continue;
            if (hasBefore && hasAfter && JsonElement.DeepEquals(beforeValue, afterValue)) continue;
            builder.Effect(field,
                hasBefore ? Describe(beforeValue) : "absent",
                hasAfter ? Describe(afterValue) : "absent");
        }
    }

    private static void CompareKeyframes(LayerDiffBuilder builder, LayerAnimationTrack? beforeTrack,
        LayerAnimationTrack? afterTrack)
    {
        foreach (var property in AnimationProperties)
        {
            List<AnimationKeyframe> beforeKeys = beforeTrack is null ? new List<AnimationKeyframe>() : beforeTrack.Keys(property);
            List<AnimationKeyframe> afterKeys = afterTrack is null ? new List<AnimationKeyframe>() : afterTrack.Keys(property);
            if (beforeKeys.Count == 0 && afterKeys.Count == 0) continue;

            var beforeByFrame = new Dictionary<int, AnimationKeyframe>();
            foreach (var key in beforeKeys) beforeByFrame[key.Frame] = key;
            var afterByFrame = new Dictionary<int, AnimationKeyframe>();
            foreach (var key in afterKeys) afterByFrame[key.Frame] = key;

            var frames = new SortedSet<int>(beforeByFrame.Keys);
            foreach (var frame in afterByFrame.Keys) frames.Add(frame);
            string field = "keyframes." + PropertyName(property) + "@";
            foreach (var frame in frames)
            {
                AnimationKeyframe? beforeKey = beforeByFrame.TryGetValue(frame, out var foundBefore) ? foundBefore : null;
                AnimationKeyframe? afterKey = afterByFrame.TryGetValue(frame, out var foundAfter) ? foundAfter : null;
                if (beforeKey is not null && afterKey is not null
                    && beforeKey.Value == afterKey.Value && beforeKey.Interpolation == afterKey.Interpolation) continue;
                builder.Keyframe(field + Number(frame),
                    beforeKey is null ? "absent" : KeyText(beforeKey),
                    afterKey is null ? "absent" : KeyText(afterKey));
            }
        }
    }

    private static int KeyframeCount(LayerAnimationTrack? track)
    {
        if (track is null) return 0;
        int total = 0;
        foreach (var property in AnimationProperties) total += track.Keys(property).Count;
        return total;
    }

    private static int EffectCount(JsonElement? effects)
    {
        int total = 0;
        foreach (var (jsonName, _) in EffectKinds)
            if (TryEffect(effects, jsonName, out _)) total++;
        return total;
    }

    private static bool TryEffect(JsonElement? effects, string name, out JsonElement value)
    {
        value = default;
        if (effects is not { } element || element.ValueKind != JsonValueKind.Object) return false;
        return element.TryGetProperty(name, out value) && value.ValueKind == JsonValueKind.Object;
    }

    // ---- text helpers ----

    /// <summary>A report with no differences, used when a document has no undo baseline to compare to.</summary>
    private static ProjectSnapshotDiffReport UnchangedReport(ProjectManifest manifest)
    {
        var timeline = manifest.Timeline;
        return new ProjectSnapshotDiffReport
        {
            WidthBefore = manifest.Width,
            WidthAfter = manifest.Width,
            HeightBefore = manifest.Height,
            HeightAfter = manifest.Height,
            FramesPerSecondBefore = timeline?.FramesPerSecond ?? 0,
            FramesPerSecondAfter = timeline?.FramesPerSecond ?? 0,
            DurationFramesBefore = timeline?.DurationFrames ?? 0,
            DurationFramesAfter = timeline?.DurationFrames ?? 0,
            LayerCountBefore = manifest.Layers.Count,
            LayerCountAfter = manifest.Layers.Count,
            DocumentChanges = [],
            AddedLayers = [],
            RemovedLayers = [],
            ModifiedLayers = [],
        };
    }

    private static Dictionary<Guid, ProjectLayerRecord> LayersById(ProjectManifest manifest)
    {
        var byId = new Dictionary<Guid, ProjectLayerRecord>(manifest.Layers.Count);
        foreach (var layer in manifest.Layers) byId[layer.Id] = layer;
        return byId;
    }

    private static Dictionary<Guid, LayerAnimationTrack> TracksById(ProjectManifest manifest)
    {
        var byId = new Dictionary<Guid, LayerAnimationTrack>();
        if (manifest.Timeline is not { } timeline) return byId;
        foreach (var track in timeline.Tracks) byId[track.LayerId] = track;
        return byId;
    }

    private static void AddChange(List<SnapshotFieldChange> changes, string field, string before, string after)
    {
        if (string.Equals(before, after, StringComparison.Ordinal)) return;
        changes.Add(new SnapshotFieldChange(field, before, after));
    }

    private static string BlendMode(ProjectLayerRecord layer) =>
        (layer.BlendMode ?? LayerBlendMode.Normal).ToString();

    private static string PropertyName(AnimationProperty property) => property switch
    {
        AnimationProperty.PositionX => "positionX",
        AnimationProperty.PositionY => "positionY",
        AnimationProperty.ScaleX => "scaleX",
        AnimationProperty.ScaleY => "scaleY",
        AnimationProperty.Rotation => "rotation",
        AnimationProperty.RotateX => "rotateX",
        AnimationProperty.RotateY => "rotateY",
        AnimationProperty.Perspective => "perspective",
        AnimationProperty.Opacity => "opacity",
        AnimationProperty.EffectAmount => "effectAmount",
        _ => property.ToString(),
    };

    /// <summary>A keyframe as a report shows it: the value, then its interpolation.</summary>
    private static string KeyText(AnimationKeyframe key) => $"{Number(key.Value)} ({key.Interpolation})";

    /// <summary>A scalar JSON value as it reads in a report; objects and arrays keep their compact JSON.</summary>
    private static string Describe(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString() ?? "none",
        JsonValueKind.Number or JsonValueKind.Object or JsonValueKind.Array => value.GetRawText(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => "none",
    };

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Number(int? value) => value is { } number ? Number(number) : "none";

    private static string Number(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    private static string Number(double? value) => value is { } number ? Number(number) : "none";

    private static string Text(string? value) => string.IsNullOrWhiteSpace(value) ? "none" : value;

    private static string Flag(bool value) => value ? "true" : "false";

    private static string Key(Guid value) => value.ToString("D");

    private static string Key(Guid? value) => value is { } id ? Key(id) : "none";

    /// <summary>A Markdown table cell: pipes and newlines cannot break the row, and a long JSON value
    /// is shortened for reading (the report keeps the full value).</summary>
    private static string Cell(string value) => Shorten(value.Replace("|", "\\|", StringComparison.Ordinal)
        .ReplaceLineEndings(" "));

    private static string Shorten(string value) => value.Length <= MarkdownValueLimit
        ? value
        : value[..(MarkdownValueLimit - 1)] + "…";

    /// <summary>Collects a modified layer's field changes while keeping the keyframe and effect counts
    /// that the report totals.</summary>
    private sealed class LayerDiffBuilder
    {
        private readonly List<SnapshotFieldChange> changes = new();

        public IReadOnlyList<SnapshotFieldChange> Changes => changes;

        public int KeyframeChanges { get; private set; }

        public int EffectChanges { get; private set; }

        public void Add(string field, string before, string after)
        {
            if (string.Equals(before, after, StringComparison.Ordinal)) return;
            changes.Add(new SnapshotFieldChange(field, before, after));
        }

        public void Keyframe(string field, string before, string after)
        {
            if (string.Equals(before, after, StringComparison.Ordinal)) return;
            changes.Add(new SnapshotFieldChange(field, before, after));
            KeyframeChanges++;
        }

        public void Effect(string field, string before, string after)
        {
            if (string.Equals(before, after, StringComparison.Ordinal)) return;
            changes.Add(new SnapshotFieldChange(field, before, after));
            EffectChanges++;
        }
    }
}

/// <summary>
/// The diff engine reads the state the newest Undo would restore. That memento is private to the
/// document's history stacks, so this partial declaration — the file the diff library lives in, not
/// the document's own files — exposes it to the library as an internal snapshot. Nothing about the
/// public document surface, the history stacks or the save path changes.
/// </summary>
public sealed partial class EditorDocument
{
    /// <summary>The snapshot the newest <see cref="Undo"/> would restore, or null when the document has
    /// no history to undo.</summary>
    internal ProjectSnapshot? UndoBaselineSnapshot => undo.Count == 0 ? null : new ProjectSnapshot
    {
        Manifest = ManifestJson.Deserialize(System.Text.Encoding.UTF8.GetString(undo.Peek().Manifest)),
        Images = undo.Peek().Images,
        Masks = undo.Peek().Masks,
    };
}
