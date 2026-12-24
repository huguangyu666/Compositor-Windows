using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_asset_cleanup</c> tool: the project's raster asset table behind one MCP surface, so an
/// agent can measure what a document actually carries before saving it — which layers hold how many
/// bytes, which assets nothing references at all, and which layers hold exactly the same pixels — and
/// then slim it in one undoable step.
/// <para>
/// <c>audit</c> measures the table and changes nothing: the asset count, the decoded bytes, every asset
/// entry no layer references, and every group of assets whose SHA-256 fingerprints match, with the bytes
/// a cleanup would reclaim. <c>prune_orphans</c> drops the entries nothing references, which is safe
/// because no frame can draw them. <c>deduplicate</c> folds content-identical plain copies into their
/// canonical layer, repointing every layer reference at the canonical asset and dropping the redundant
/// PNG from the package on the next save. Both cleanups publish exactly one Undo step and refuse —
/// leaving the document and its history untouched — when a protected layer is in the way or a fold
/// would change a frame.
/// </para>
/// <para>
/// Like <c>editor_watermark_branding</c> and <c>editor_snapshot_diff</c>, this is a local library call
/// rather than a live-editor command: the tool body is pure argument handling and dispatch over the
/// document it is handed, and the caller keeps the usual validate-then-save sequence. Registering it
/// takes two edits in <c>Program.cs</c>:
/// <code>
/// // in ToolsList:
/// foreach (var tool in EditorTools.AssetCleanupTools()) ((JsonArray)result["tools"]!).Add(tool);
///
/// // in CallToolAsync, ahead of the editor_ fallback — that fallback expects a live editor pipe and
/// // would otherwise report an unknown live tool:
/// if (EditorTools.IsAssetCleanupTool(name))
/// {
///     var document = new EditorDocument(await LoadOpenProjectAsync());
///     var answer = await EditorTools.CallAssetCleanupAsync(document, arguments);
///     ProjectValidator.Validate(document.Snapshot.Manifest);
///     if (answer["applied"]?.GetValue<bool>() == true) await SaveAsync(document.Snapshot);
///     return answer;
/// }
/// </code>
/// </para>
/// </summary>
public static partial class EditorTools
{
    /// <summary>The name this tool is advertised, dispatched and reported under.</summary>
    public const string AssetCleanupToolName = "editor_asset_cleanup";

    private const string AuditOperation = "audit";
    private const string PruneOrphansOperation = "prune_orphans";
    private const string DeduplicateOperation = "deduplicate";

    private static readonly string[] AssetCleanupOperations =
        [AuditOperation, PruneOrphansOperation, DeduplicateOperation];

    /// <summary>Every tool this file contributes, in the shape <c>ToolsList</c> appends.</summary>
    public static IEnumerable<JsonObject> AssetCleanupTools()
    {
        yield return new JsonObject
        {
            ["name"] = AssetCleanupToolName,
            ["description"] = "Inspect and slim a .comp project's raster asset table in one call. "
                + "audit measures the decoded assets — total count, estimated memory in bytes (four per image pixel, "
                + "one per mask pixel), the entries no layer references, and every group of assets whose SHA-256 pixel "
                + "fingerprints are identical — and reports what a cleanup would reclaim, changing nothing. "
                + "prune_orphans removes the asset entries no layer references as one Undo: a stale image whose layer "
                + "no longer names it, or a mask whose layer lost its mask reference. No frame changes, because nothing "
                + "the document draws can use them. "
                + "deduplicate folds content-identical plain copies into their canonical layer as one Undo: the copy's "
                + "redundant asset leaves the table, its layer and track leave the manifest, and every layer reference to "
                + "it — a clipping-mask source or the active layer — is repointed at the canonical asset, which holds the "
                + "same pixels by construction. The next save then writes no PNG for the removed copy and drops the "
                + "redundant file from the package. "
                + "A copy is only folded when it is fully opaque, at full opacity with the Normal blend mode, placed "
                + "exactly like the canonical layer, stacked directly on it with the same parent and the same clipping "
                + "source, carries no mask, text, shape, web scene or effects, is no other layer's pin or morph target, "
                + "and has no keys, clip window or media of its own. Everything else is reported with the reason it stays, "
                + "because removing it would change a frame. Each cleanup publishes exactly one Undo step, and both "
                + "refuse — leaving the document and its history untouched — for an open text draft, a protected layer, or "
                + "a manifest that would not survive validation. Audit again after a cleanup; this tool never saves the "
                + "project itself.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["operation"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray(AssetCleanupOperations.Select(operation => (JsonNode?)JsonValue.Create(operation)).ToArray()),
                        ["description"] = "audit measures the asset table and changes nothing. prune_orphans removes the "
                            + "entries no layer references. deduplicate folds content-identical plain copies into their "
                            + "canonical layer.",
                    },
                },
                ["required"] = new JsonArray((JsonNode?)JsonValue.Create("operation")),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = false, ["destructiveHint"] = true, ["idempotentHint"] = false, ["openWorldHint"] = false,
            },
        };
    }

    /// <summary>True when <paramref name="name"/> is the tool this file answers for.</summary>
    public static bool IsAssetCleanupTool(string name) => name == AssetCleanupToolName;

    /// <summary>
    /// Runs one cleanup call against <paramref name="document"/> and answers with the MCP result envelope.
    /// It edits the in-memory document only: the caller validates the manifest and saves the snapshot when
    /// the reply says the call applied, which is what keeps this file free of file-system state. Throws
    /// <see cref="ArgumentException"/> — which the server reports as <c>-32602 Invalid params</c> — for a
    /// missing or unknown operation, so a client learns what to fix.
    /// </summary>
    public static Task<JsonObject> CallAssetCleanupAsync(EditorDocument document, JsonObject arguments) =>
        Task.FromResult(AssetCleanupContent(ApplyAssetCleanup(document, arguments).ToJsonString()));

    /// <summary>
    /// The tool body: validates the arguments, dispatches to
    /// <see cref="AssetDeduplicationAndCleanupLibrary"/> and describes what was measured or reclaimed.
    /// </summary>
    /// <exception cref="ArgumentException">The operation is missing or unknown.</exception>
    public static JsonObject ApplyAssetCleanup(EditorDocument document, JsonObject arguments)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(arguments);

        string operation = ReadAssetCleanupString(arguments, "operation")
            ?? throw new ArgumentException("Pass an operation: " + string.Join(", ", AssetCleanupOperations) + ".");
        if (!AssetCleanupOperations.Contains(operation, StringComparer.Ordinal))
            throw new ArgumentException($"'{operation}' is not an asset cleanup operation; use "
                + string.Join(", ", AssetCleanupOperations) + ".");

        return operation switch
        {
            AuditOperation => AssetCleanupAuditReply(AssetDeduplicationAndCleanupLibrary.AuditAssets(document.Snapshot)),
            PruneOrphansOperation => AssetCleanupCleanupReply(PruneOrphansOperation,
                AssetDeduplicationAndCleanupLibrary.PruneOrphanAssets(document), document),
            _ => AssetCleanupCleanupReply(DeduplicateOperation,
                AssetDeduplicationAndCleanupLibrary.DeduplicateIdenticalAssets(document), document),
        };
    }

    /// <summary>The <c>audit</c> reply: the measurements, the orphans, the duplicate groups, and a summary.</summary>
    private static JsonObject AssetCleanupAuditReply(AssetAuditReport report)
    {
        var reply = AssetCleanupMeasurementJson(report);
        reply["tool"] = AssetCleanupToolName;
        reply["operation"] = AuditOperation;
        reply["summary"] = AssetCleanupAuditSummary(report);
        reply["note"] = "Read only: no layer, asset or history step was touched, and nothing was saved.";
        return reply;
    }

    /// <summary>
    /// A cleanup reply: what the call did (or why it did nothing), followed by a fresh audit of the
    /// document it acted on.
    /// </summary>
    private static JsonObject AssetCleanupCleanupReply(string operation, AssetCleanupResult result, EditorDocument document)
    {
        var after = AssetDeduplicationAndCleanupLibrary.AuditAssets(document.Snapshot);
        return new JsonObject
        {
            ["tool"] = AssetCleanupToolName,
            ["operation"] = operation,
            ["applied"] = result.Applied,
            ["removedAssetCount"] = result.RemovedAssetCount,
            ["removedLayerCount"] = result.RemovedLayerCount,
            ["redirectedReferenceCount"] = result.RedirectedReferenceCount,
            ["freedBytes"] = result.FreedBytes,
            ["removedLayerIds"] = new JsonArray(result.RemovedLayerIds
                .Select(id => (JsonNode?)JsonValue.Create(ProjectValidator.Uuid(id))).ToArray()),
            ["note"] = result.Note,
            ["summary"] = result.Applied
                ? $"{operation} reclaimed {result.FreedBytes} byte(s) in one Undo step; {after.TotalAssetCount} asset(s) "
                    + $"holding {after.EstimatedMemoryBytes} byte(s) remain."
                : $"{operation} left the document untouched: {result.Note}",
            ["after"] = AssetCleanupMeasurementJson(after),
        };
    }

    /// <summary>The measurements both reply shapes carry.</summary>
    private static JsonObject AssetCleanupMeasurementJson(AssetAuditReport report) => new()
    {
        ["assetCount"] = report.TotalAssetCount,
        ["estimatedMemoryBytes"] = report.EstimatedMemoryBytes,
        ["missingAssetCount"] = report.MissingAssetCount,
        ["orphanAssetCount"] = report.OrphanAssetCount,
        ["orphanBytes"] = report.OrphanBytes,
        ["duplicateGroupCount"] = report.DuplicateGroups.Count,
        ["duplicateAssetCount"] = report.DuplicateAssetCount,
        ["foldableGroupCount"] = report.FoldableGroupCount,
        ["redundantDuplicateBytes"] = report.RedundantDuplicateBytes,
        ["foldableDuplicateBytes"] = report.FoldableDuplicateBytes,
        ["potentialSavingsBytes"] = report.PotentialSavingsBytes,
        ["clean"] = report.IsClean,
        ["orphans"] = new JsonArray(report.OrphanAssets.Select(AssetCleanupAssetJson).ToArray<JsonNode?>()),
        ["duplicateGroups"] = new JsonArray(report.DuplicateGroups.Select(AssetCleanupGroupJson).ToArray<JsonNode?>()),
    };

    private static JsonObject AssetCleanupAssetJson(RasterAsset asset) => new()
    {
        ["layerId"] = ProjectValidator.Uuid(asset.LayerId),
        ["kind"] = AssetCleanupKindText(asset.Kind),
        ["fileName"] = asset.FileName,
        ["width"] = asset.Width,
        ["height"] = asset.Height,
        ["bytes"] = asset.ByteCount,
        ["contentHash"] = asset.ContentHash,
        ["opaque"] = asset.IsFullyOpaque,
    };

    private static JsonObject AssetCleanupGroupJson(DuplicateRasterGroup group) => new()
    {
        ["kind"] = AssetCleanupKindText(group.Kind),
        ["contentHash"] = group.Canonical.ContentHash,
        ["canonicalLayerId"] = ProjectValidator.Uuid(group.Canonical.LayerId),
        ["canonicalFileName"] = group.Canonical.FileName,
        ["assetCount"] = group.AssetCount,
        ["canFold"] = group.CanFold,
        ["status"] = AssetCleanupStatusText(group.Status),
        ["reason"] = group.Reason,
        ["redundantBytes"] = group.RedundantBytes,
        ["foldableBytes"] = group.FoldableBytes,
        ["foldableLayerIds"] = new JsonArray(group.FoldableLayerIds
            .Select(id => (JsonNode?)JsonValue.Create(ProjectValidator.Uuid(id))).ToArray()),
        ["copies"] = new JsonArray(group.Copies.Select(AssetCleanupAssetJson).ToArray<JsonNode?>()),
    };

    /// <summary>The one-paragraph reading of an audit, for a client that shows prose rather than JSON.</summary>
    private static string AssetCleanupAuditSummary(AssetAuditReport report)
    {
        string head = $"{report.TotalAssetCount} raster asset(s) hold {report.EstimatedMemoryBytes} byte(s) decoded.";
        if (report.MissingAssetCount > 0)
            head += $" {report.MissingAssetCount} layer(s) name an asset the snapshot holds no pixels for.";
        if (report.IsClean) return head + " Nothing is orphaned and no two assets hold the same pixels.";
        string tail = "";
        if (report.OrphanAssetCount > 0)
            tail += $" {report.OrphanAssetCount} asset(s) nothing references hold {report.OrphanBytes} byte(s) and can be "
                + "pruned safely.";
        if (report.DuplicateGroups.Count > 0)
        {
            tail += $" {report.DuplicateGroups.Count} group(s) of content-identical assets hold "
                + $"{report.RedundantDuplicateBytes} duplicate byte(s)";
            tail += report.FoldableGroupCount > 0
                ? $", and folding the plain copies would reclaim {report.FoldableDuplicateBytes} byte(s)."
                : ", but none of the copies is a plain opaque stacked duplicate, so none can be folded.";
        }
        return head + tail + $" A cleanup could reclaim {report.PotentialSavingsBytes} byte(s) in total.";
    }

    private static string AssetCleanupKindText(RasterAssetKind kind) => kind == RasterAssetKind.Mask ? "mask" : "image";

    private static string AssetCleanupStatusText(DuplicateFoldStatus status) => status switch
    {
        DuplicateFoldStatus.Foldable => "foldable",
        DuplicateFoldStatus.MaskAsset => "mask",
        DuplicateFoldStatus.TooTransparent => "too-transparent",
        _ => "not-a-plain-copy",
    };

    /// <summary>A reply in the MCP content shape every tool in this server returns.</summary>
    private static JsonObject AssetCleanupContent(string text) => new()
    {
        ["content"] = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = text } },
    };

    private static string? ReadAssetCleanupString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text))
            return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        throw new ArgumentException($"'{name}' must be a nonempty string.");
    }
}
