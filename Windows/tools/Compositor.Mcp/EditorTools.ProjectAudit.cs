using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_project_manifest_sheet</c> tool: a saved <c>.comp</c> package turned into the production
/// delivery sheet a producer hands over, in one call and without a running editor.
/// <see cref="ProjectMetadataAndCreditsAuditLibrary"/> does the measuring — canvas and timeline, every
/// layer counted by kind and by what actually shows, the faces the type uses, the raster asset ledger with
/// each asset's dimensions, decoded bytes and SHA-256, the media sources, how much of the timeline is
/// covered, and a 0–100 readiness score with the items behind it — and this tool returns both the
/// structured JSON a client can keep working with and the Markdown document a person files.
/// <para>
/// The tool reads: the manifest names the work and the package's PNGs are decoded only to fingerprint what
/// they hold, so two calls on an unchanged project return the same ledger digest. Nothing is written, and
/// no live editor is involved, which is the same local-library shape <c>EditorTools.ContactSheet.cs</c>
/// and <c>EditorTools.SnapshotDiff.cs</c> use rather than a live-editor command.
/// </para>
/// <para>
/// This file declares the <c>partial class EditorTools</c> the audit surfaces are grouped under.
/// Registering it takes the same two edits in <c>Program.cs</c> the other library tools need:
/// <code>
/// // in ToolsList:
/// foreach (var tool in EditorTools.ProjectManifestSheetTools()) ((JsonArray)result["tools"]!).Add(tool);
///
/// // in CallToolAsync, ahead of the editor_ fallback — that fallback expects a live editor pipe and
/// // would otherwise report an unknown live tool:
/// if (EditorTools.IsProjectManifestSheetTool(name)) return await EditorTools.CallProjectManifestSheetAsync(arguments);
/// </code>
/// </para>
/// </summary>
public static partial class EditorTools
{
    /// <summary>The MCP tool name a client calls.</summary>
    public const string ProjectManifestSheetToolName = "editor_project_manifest_sheet";

    /// <summary>
    /// The tool's schema, kept apart from <see cref="CallProjectManifestSheetAsync"/> so a server that
    /// keeps its catalog elsewhere can list the tool without duplicating the description.
    /// </summary>
    public static IEnumerable<JsonObject> ProjectManifestSheetTools()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };

        yield return new JsonObject
        {
            ["name"] = ProjectManifestSheetToolName,
            ["description"] = "Measure a saved .comp project into its production delivery sheet in one call, with no running editor: "
                + "canvas size and aspect ratio, frame rate, duration in frames and seconds, loop flag, track and keyframe counts; every "
                + "layer counted by kind (raster, text, shape, group, adjustment, web scene) with the visible and hidden totals a folded "
                + "layer hierarchy really shows; the distinct typefaces the type layers use, including per-letter face runs; the raster "
                + "asset ledger with each asset's owner, dimensions, decoded bytes and SHA-256 of its decoded pixels plus a SHA-256 of the "
                + "ledger itself, which is the same for two deliveries of the same pictures however their PNGs were encoded; rasters a "
                + "layer names but the package does not hold, and rasters the package holds but no layer uses; the video and audio sources "
                + "with their duration, size, clip count and whether the package holds the file; the fraction of the timeline at least one "
                + "visible layer is present on; and a 0-100 delivery readiness score with one plain sentence per deduction. The reply is the "
                + "structured sheet, and with includeMarkdown (the default) the same content as the Markdown document a producer files. "
                + "Read-only: the package is scanned, never written, and media files beside the manifest are listed rather than hashed.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["projectPath"] = Field("string",
                        "Absolute .comp package folder — the folder holding manifest.json. The package is only read."),
                    ["projectName"] = Field("string",
                        "What to call the project on the sheet, at most 200 characters on one line. Defaults to the package folder's name; "
                            + "a .comp manifest carries no title of its own."),
                    ["includeMarkdown"] = Field("boolean",
                        "Return the sheet as Markdown under markdown as well, for a delivery document a person reads. Defaults to true; "
                            + "the structured fields are the same either way."),
                },
                ["required"] = new JsonArray((JsonNode?)JsonValue.Create("projectPath")),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = true, ["destructiveHint"] = false, ["idempotentHint"] = true, ["openWorldHint"] = false,
            },
        };
    }

    /// <summary>Whether <paramref name="name"/> is the delivery sheet tool.</summary>
    public static bool IsProjectManifestSheetTool(string name) => name == ProjectManifestSheetToolName;

    /// <summary>
    /// Builds one project's delivery sheet: reads the package, measures it through
    /// <see cref="ProjectMetadataAndCreditsAuditLibrary"/> and returns the structured sheet with the
    /// Markdown document under <c>markdown</c> when the caller asked for it. Every argument is checked
    /// before the package is opened, so a refused call reads nothing.
    /// </summary>
    /// <exception cref="ArgumentException">An argument is missing or malformed, or the folder is not a project.</exception>
    /// <exception cref="ProjectFormatException">The package cannot be read or does not validate.</exception>
    public static async Task<JsonObject> CallProjectManifestSheetAsync(JsonObject arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        string path = ReadProjectSheetText(arguments, "projectPath")
            ?? throw new ArgumentException("Pass projectPath: the absolute .comp folder to measure.");
        string folder = Path.GetFullPath(path);
        if (!ProjectStore.IsProjectDirectory(folder))
            throw new ArgumentException($"{folder} is not a Compositor project folder (no manifest.json).");
        bool includeMarkdown = ReadProjectSheetFlag(arguments, "includeMarkdown", true);
        string projectName = ReadProjectSheetText(arguments, "projectName") ?? Path.GetFileName(folder);

        var snapshot = await ProjectStore.LoadAsync(folder).ConfigureAwait(false);
        var sheet = ProjectMetadataAndCreditsAuditLibrary.BuildProductionSheet(snapshot, projectName);

        var reply = new JsonObject
        {
            ["tool"] = ProjectManifestSheetToolName,
            ["projectPath"] = folder,
            ["projectName"] = sheet.ProjectName,
            ["documentId"] = ProjectValidator.Uuid(sheet.DocumentId),
            ["formatVersion"] = sheet.FormatVersion,
            ["canvas"] = new JsonObject
            {
                ["width"] = sheet.Width,
                ["height"] = sheet.Height,
                ["pixels"] = sheet.CanvasPixels,
                ["megapixels"] = sheet.Megapixels,
                ["aspectRatio"] = sheet.AspectRatio,
                ["colorSpace"] = sheet.ColorSpace,
                ["resolutionDpi"] = sheet.ResolutionDpi,
            },
            ["timeline"] = new JsonObject
            {
                ["present"] = sheet.HasTimeline,
                ["framesPerSecond"] = sheet.FramesPerSecond,
                ["durationFrames"] = sheet.DurationFrames,
                ["durationSeconds"] = sheet.DurationSeconds,
                ["loop"] = sheet.Loop,
                ["trackCount"] = sheet.TrackCount,
                ["keyframeCount"] = sheet.KeyframeCount,
            },
            ["layers"] = new JsonObject
            {
                ["total"] = sheet.LayerCount,
                ["visible"] = sheet.VisibleLayerCount,
                ["hidden"] = sheet.HiddenLayerCount,
                ["byKind"] = ProjectSheetKindsJson(sheet),
            },
            ["fonts"] = ProjectSheetFontsJson(sheet),
            ["assets"] = ProjectSheetAssetsJson(sheet),
            ["media"] = ProjectSheetMediaJson(sheet),
            ["coverage"] = new JsonObject
            {
                ["hasTimeline"] = sheet.HasTimeline,
                ["coveredFrames"] = sheet.CoveredFrames,
                ["durationFrames"] = sheet.DurationFrames,
                ["uncoveredFrames"] = sheet.UncoveredFrames,
                ["ratio"] = sheet.TimelineCoverage,
                ["percent"] = sheet.CoveragePercent,
            },
            ["readiness"] = new JsonObject
            {
                ["score"] = sheet.ReadinessScore,
                ["maximum"] = ProjectMetadataAndCreditsAuditLibrary.MaximumReadinessScore,
                ["level"] = ProjectSheetReadinessKey(sheet.Readiness),
                ["label"] = sheet.ReadinessName,
                ["description"] = ProjectMetadataAndCreditsAuditLibrary.ReadinessDescription(sheet.Readiness),
                ["notes"] = new JsonArray(sheet.Notes.Select(note => (JsonNode?)JsonValue.Create(note)).ToArray()),
            },
            ["note"] = "Measured from the saved package: layer PNGs were decoded to fingerprint their pixels and masks, nothing was "
                + "written, and no running editor is involved. Media sources are listed from the manifest and are not hashed. Two calls "
                + "on an unchanged project return the same ledger digest.",
        };
        if (includeMarkdown)
        {
            reply["markdown"] = ProjectMetadataAndCreditsAuditLibrary.FormatProductionSheetMarkdown(sheet);
            reply["markdownFormat"] = "markdown";
        }
        return ProjectSheetContent(reply);
    }

    // ---- sheet shaping ----

    private static JsonArray ProjectSheetKindsJson(ProjectProductionSheet sheet)
    {
        var rows = new JsonArray();
        foreach (var row in sheet.LayerKinds)
        {
            rows.Add(new JsonObject
            {
                ["kind"] = ProjectSheetLayerKindKey(row.Kind),
                ["label"] = row.KindName,
                ["count"] = row.Count,
                ["visible"] = row.VisibleCount,
                ["hidden"] = row.HiddenCount,
            });
        }
        return rows;
    }

    private static JsonArray ProjectSheetFontsJson(ProjectProductionSheet sheet)
    {
        var fonts = new JsonArray();
        foreach (var font in sheet.Fonts)
            fonts.Add(new JsonObject { ["name"] = font.FontName, ["layerCount"] = font.LayerCount });
        return fonts;
    }

    private static JsonObject ProjectSheetAssetsJson(ProjectProductionSheet sheet)
    {
        var entries = new JsonArray();
        foreach (var asset in sheet.Assets)
        {
            entries.Add(new JsonObject
            {
                ["layerId"] = ProjectValidator.Uuid(asset.OwnerLayerId),
                ["layerName"] = asset.LayerName,
                ["kind"] = ProjectSheetAssetKindKey(asset.Kind),
                ["kindLabel"] = asset.KindName,
                ["fileName"] = asset.FileName,
                ["width"] = asset.Width,
                ["height"] = asset.Height,
                ["byteCount"] = asset.ByteCount,
                ["sha256"] = asset.Sha256,
                ["sha256Prefix"] = asset.Sha256Prefix,
                ["referenced"] = asset.IsReferenced,
            });
        }

        var missing = new JsonArray();
        foreach (var entry in sheet.MissingAssets)
        {
            missing.Add(new JsonObject
            {
                ["layerId"] = ProjectValidator.Uuid(entry.LayerId),
                ["layerName"] = entry.LayerName,
                ["kind"] = ProjectSheetAssetKindKey(entry.Kind),
                ["kindLabel"] = entry.KindName,
                ["fileName"] = entry.FileName,
            });
        }

        return new JsonObject
        {
            ["total"] = sheet.Assets.Count,
            ["imageCount"] = sheet.ImageAssetCount,
            ["maskCount"] = sheet.MaskAssetCount,
            ["byteCount"] = sheet.AssetByteCount,
            ["orphanCount"] = sheet.OrphanAssetCount,
            ["missingCount"] = sheet.MissingAssetCount,
            ["ledgerSha256"] = sheet.AssetLedgerDigest,
            ["entries"] = entries,
            ["missing"] = missing,
        };
    }

    private static JsonObject ProjectSheetMediaJson(ProjectProductionSheet sheet)
    {
        var sources = new JsonArray();
        foreach (var media in sheet.Media)
        {
            sources.Add(new JsonObject
            {
                ["assetId"] = ProjectValidator.Uuid(media.AssetId),
                ["name"] = media.Name,
                ["extension"] = media.Extension,
                ["fileName"] = media.Name + media.Extension,
                ["streams"] = media.StreamSummary,
                ["hasVideo"] = media.HasVideo,
                ["hasAudio"] = media.HasAudio,
                ["width"] = media.Width,
                ["height"] = media.Height,
                ["durationSeconds"] = media.DurationSeconds,
                ["clipCount"] = media.ClipCount,
                ["resolved"] = media.IsResolved,
            });
        }
        return new JsonObject
        {
            ["count"] = sheet.Media.Count,
            ["unresolvedCount"] = sheet.UnresolvedMediaCount,
            ["sources"] = sources,
        };
    }

    private static string ProjectSheetLayerKindKey(ProjectLayerKind kind) => kind switch
    {
        ProjectLayerKind.Raster => "raster",
        ProjectLayerKind.Text => "text",
        ProjectLayerKind.Shape => "shape",
        ProjectLayerKind.Group => "group",
        ProjectLayerKind.Adjustment => "adjustment",
        ProjectLayerKind.WebScene => "webScene",
        _ => "layer",
    };

    private static string ProjectSheetAssetKindKey(ProjectAssetKind kind) => kind switch
    {
        ProjectAssetKind.Image => "image",
        ProjectAssetKind.Mask => "mask",
        _ => "asset",
    };

    private static string ProjectSheetReadinessKey(ProjectDeliveryReadiness readiness) => readiness switch
    {
        ProjectDeliveryReadiness.Ready => "ready",
        ProjectDeliveryReadiness.NeedsReview => "needsReview",
        _ => "notReady",
    };

    /// <summary>A reply in the MCP content shape every tool in this server returns.</summary>
    private static JsonObject ProjectSheetContent(JsonObject reply) => new()
    {
        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = reply.ToJsonString() }),
    };

    // ---- reading ----

    private static string? ReadProjectSheetText(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text))
            return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        throw new ArgumentException($"'{name}' must be a nonempty string.");
    }

    private static bool ReadProjectSheetFlag(JsonObject arguments, string name, bool fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out bool flag)) return flag;
        throw new ArgumentException($"'{name}' must be a boolean.");
    }
}
