using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_project_template</c> tool: start a project from one of the four standardized
/// <see cref="ProjectTemplateFactory"/> canvases — YouTube 16:9 at 60 fps, TikTok/Shorts 9:16 at
/// 60 fps, a Bilibili AMV at 1080p60, or a square 1:1 social promo at 30 fps — or lay the same
/// template over a package that already exists.
/// <para>
/// Like <c>editor_apply_style_bundle</c> and <c>editor_time_remap</c>, this one runs inside the
/// server and needs no running editor: it reads or creates the package on disk, applies the
/// template on an <see cref="EditorDocument"/>, validates the manifest with
/// <see cref="ProjectValidator.Validate"/> and saves it through <see cref="ProjectStore.SaveAsync"/>
/// with the package digest it captured before reading, so a package that another writer moved on
/// disk is refused instead of overwritten. Register it in <c>Program.cs</c> the way that file
/// registers its siblings:
/// <code>
/// // in ToolsList:
/// foreach (var tool in EditorTools.ProjectTemplateTools()) ((JsonArray)result["tools"]!).Add(tool);
/// // in CallToolAsync, before the editor_ fallback:
/// if (name == EditorTools.ProjectTemplateToolName) return await EditorTools.CallProjectTemplateAsync(arguments);
/// </code>
/// </para>
/// <para>
/// The template itself is <see cref="ProjectTemplateFactory"/>'s: <c>operation=list</c> advertises
/// the four canvases, their segments and their safe areas without touching anything on disk;
/// <c>operation=apply</c> either creates the project at an empty or absent folder or reconfigures
/// the package already there — the same layers, folders, guides and segment clips the factory builds
/// for an open document, with one factory stack per project. Nothing is uploaded and no network is
/// touched.
/// </para>
/// </summary>
public static partial class EditorTools
{
    /// <summary>The MCP tool name a client calls.</summary>
    public const string ProjectTemplateToolName = "editor_project_template";

    /// <summary>The two operations the tool advertises, in the order the schema lists them.</summary>
    private static readonly string[] ProjectTemplateOperations = ["list", "apply"];

    /// <summary>
    /// The tool's schema. It is separate from <see cref="CallProjectTemplateAsync"/> so a server that
    /// keeps its catalog in another file can list the tool without duplicating the description.
    /// </summary>
    public static IEnumerable<JsonObject> ProjectTemplateTools()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };
        var templates = new JsonArray(ProjectTemplateFactory.GetAvailableTemplates()
            .Select(spec => (JsonNode?)JsonValue.Create(spec.Id)).ToArray());

        yield return new JsonObject
        {
            ["name"] = ProjectTemplateToolName,
            ["description"] = "Create or reconfigure a .comp project from one of four standardized one-click edit "
                + "templates, without a running editor. operation=list returns the catalog — each template's canvas, "
                + "frame rate, length, timeline segments and safe-area margins — and reads nothing from disk. "
                + "operation=apply writes the template's structure: the canvas and frame rate it names, a placeholder "
                + "stack of native, still-editable layers (a full-canvas background, a centered title placeholder, a "
                + "\"Safe Area Reference\" folder holding a label that names the platform's margins), four safe-area "
                + "guides, and a \"Timeline Segments\" folder holding one named marker per segment clipped to its own "
                + "frame window, so the timeline reads as a storyboard from the first frame. The templates are "
                + "youtube-16x9-60fps (1920x1080, 60 fps, 600 frames), tiktok-9x16-60fps (1080x1920, 60 fps, 900 "
                + "frames), bilibili-amv-60fps (1920x1080, 60 fps, 1800 frames) and square-promo-30fps (1080x1080, "
                + "30 fps, 450 frames). A folder that already holds a .comp package is reconfigured in place — its "
                + "own artwork survives, and any stack a previous template application left is replaced rather than "
                + "stacked on — while an empty or absent folder gets a brand-new project. An optional title becomes "
                + "the title placeholder's words; without one the placeholder names the template. The saved manifest "
                + "is validated; a locked layer, an animation longer than the template's timeline, or a folder that is "
                + "not a project and not empty fails without writing anything. save=false is a dry run. No upload, no "
                + "network, and no editor process is required.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["operation"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray(ProjectTemplateOperations.Select(operation => (JsonNode?)JsonValue.Create(operation)).ToArray()),
                        ["default"] = "list",
                        ["description"] = "list advertises the four templates and changes nothing; apply builds one into a project on disk.",
                    },
                    ["templateId"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = templates,
                        ["description"] = "apply: which template to build. The ids are "
                            + string.Join(", ", ProjectTemplateFactory.GetAvailableTemplates().Select(spec => spec.Id))
                            + ".",
                    },
                    ["projectPath"] = Field("string",
                        "apply: absolute .comp project folder (the folder holding manifest.json). An existing package is "
                        + "reconfigured in place; an empty or absent folder becomes a new project."),
                    ["title"] = Field("string",
                        "apply: optional project title, at most " + ProjectTemplateFactory.MaxProjectTitleLength
                        + " characters, written into the title placeholder. Without one the placeholder names the template."),
                    ["save"] = new JsonObject
                    {
                        ["type"] = "boolean", ["default"] = true,
                        ["description"] = "False computes and validates the project but writes nothing, so a client can inspect the reply first.",
                    },
                },
                ["required"] = new JsonArray("operation"),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = false, ["destructiveHint"] = false, ["idempotentHint"] = false, ["openWorldHint"] = false,
            },
        };
    }

    /// <summary>
    /// Runs the tool. <c>list</c> needs no project at all; <c>apply</c> resolves the template and the
    /// destination, refuses a folder that is neither a project nor empty, then builds the template and
    /// writes the package unless <c>save</c> is false. Every refusal happens before anything is
    /// written, so a failed call leaves the folder exactly as it was.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// An argument is missing or malformed, the id names no template, or the destination folder is
    /// neither a project nor empty.
    /// </exception>
    /// <exception cref="ProjectFormatException">The package cannot be read or the built manifest is invalid.</exception>
    /// <exception cref="IOException">The package cannot be read or written.</exception>
    public static async Task<JsonObject> CallProjectTemplateAsync(JsonObject arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        string operation = (ReadProjectTemplateString(arguments, "operation") ?? "list").ToLowerInvariant();
        if (!ProjectTemplateOperations.Contains(operation))
            throw new ArgumentException($"'{operation}' is not a template operation; use list to advertise the templates "
                + "or apply to build one into a project.");
        if (operation == "list") return ProjectTemplateReply(DescribeProjectTemplateCatalog());

        var spec = ProjectTemplateFactory.RequireTemplate(ReadProjectTemplateString(arguments, "templateId"));
        string projectPath = ReadProjectTemplateString(arguments, "projectPath")
            ?? throw new ArgumentException("Pass projectPath: the absolute .comp folder to create or reconfigure.");
        if (!Path.IsPathFullyQualified(projectPath))
            throw new ArgumentException("'projectPath' must be an absolute path.");
        string? title = ReadProjectTemplateString(arguments, "title");
        bool save = ReadProjectTemplateFlag(arguments, "save", true);

        string folder = Path.GetFullPath(projectPath);
        bool existing = ProjectStore.IsProjectDirectory(folder);
        if (!existing && Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any())
            throw new ArgumentException($"{folder} is not a Compositor project folder (no manifest.json) and is not empty; "
                + "name an empty folder or an existing .comp package.");

        ProjectTemplateResult result;
        ProjectSnapshot snapshot;
        bool created = false;
        if (existing)
        {
            // Capture the package before reading it: a writer racing this call makes the save refuse
            // rather than overwrite their manifest.
            byte[] digest = ProjectStore.ComputeDigest(folder);
            var loaded = await ProjectStore.LoadAsync(folder).ConfigureAwait(false);
            var document = new EditorDocument(loaded);
            result = ProjectTemplateFactory.ApplyTemplateToDocument(document, spec.Id, title)
                ?? throw new ArgumentException($"The {spec.DisplayName} template was refused for {folder}: a layer is "
                    + "locked, or the animation already in the document does not fit the template's shorter timeline.");
            snapshot = document.Snapshot;
            ProjectValidator.Validate(snapshot.Manifest);
            if (save)
            {
                // Everything the package already held is still on disk; only the placeholder rasters are encoded.
                var unchanged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var layer in loaded.Manifest.Layers)
                {
                    if (layer.ImageFile is { } imageFile) unchanged.Add(imageFile);
                    if (layer.MaskFile is { } maskFile) unchanged.Add(maskFile);
                }
                await ProjectStore.SaveAsync(snapshot, folder, unchanged, cancellation: default, expectedDiskDigest: digest)
                    .ConfigureAwait(false);
            }
        }
        else
        {
            created = true;
            var creation = ProjectTemplateFactory.CreateDocumentFromTemplate(spec.Id, title);
            result = creation.Result;
            snapshot = creation.Document.Snapshot;
            ProjectValidator.Validate(snapshot.Manifest);
            if (save)
            {
                await ProjectStore.SaveAsync(snapshot, folder, assetsCurrentOnDisk: null, cancellation: default)
                    .ConfigureAwait(false);
            }
        }

        var timeline = snapshot.Manifest.Timeline;
        var segments = new JsonArray();
        foreach (var placement in result.Segments)
        {
            segments.Add(new JsonObject
            {
                ["name"] = placement.Name,
                ["layerId"] = ProjectValidator.Uuid(placement.LayerId),
                ["inFrame"] = placement.InFrame,
                ["outFrame"] = placement.OutFrame,
            });
        }

        var reply = new JsonObject
        {
            ["tool"] = ProjectTemplateToolName,
            ["operation"] = "apply",
            ["projectPath"] = folder,
            ["created"] = created,
            ["template"] = DescribeProjectTemplate(spec),
            ["projectTitle"] = result.ProjectTitle,
            ["canvas"] = new JsonObject
            {
                ["width"] = snapshot.Manifest.Width,
                ["height"] = snapshot.Manifest.Height,
                ["aspect"] = spec.AspectLabel,
            },
            ["timeline"] = new JsonObject
            {
                ["durationFrames"] = timeline?.DurationFrames,
                ["framesPerSecond"] = timeline?.FramesPerSecond,
                ["durationSeconds"] = timeline is null ? null : timeline.DurationFrames / (double)timeline.FramesPerSecond,
                ["trackCount"] = timeline?.Tracks.Count ?? 0,
            },
            ["placeholders"] = new JsonObject
            {
                ["backgroundLayerId"] = ProjectValidator.Uuid(result.BackgroundLayerId),
                ["titleLayerId"] = ProjectValidator.Uuid(result.TitleLayerId),
                ["safeAreaFolderId"] = ProjectValidator.Uuid(result.SafeAreaFolderId),
                ["segmentFolderId"] = ProjectValidator.Uuid(result.SegmentFolderId),
                ["guideCount"] = result.GuideCount,
                ["layerCount"] = snapshot.Manifest.Layers.Count,
                ["imageCount"] = snapshot.Images.Count,
            },
            ["segments"] = segments,
            ["saved"] = save,
            ["note"] = save
                ? created
                    ? "Created the project and saved it atomically, assets first and the manifest last. Open it in the "
                        + "editor to start editing the placeholders; the segment markers already cut the timeline."
                    : "Reconfigured the package and saved it atomically with the digest guard, so another writer's manifest "
                        + "is never overwritten. The document's own artwork survived and the previous template stack was replaced."
                : "Dry run: the project was built and the manifest validated, but nothing was written.",
        };
        return ProjectTemplateReply(reply);
    }

    /// <summary>The <c>list</c> reply: the four templates with their canvases, segments and safe areas.</summary>
    private static JsonObject DescribeProjectTemplateCatalog()
    {
        var templates = new JsonArray(ProjectTemplateFactory.GetAvailableTemplates()
            .Select(spec => (JsonNode?)DescribeProjectTemplate(spec)).ToArray());
        return new JsonObject
        {
            ["tool"] = ProjectTemplateToolName,
            ["operation"] = "list",
            ["count"] = templates.Count,
            ["templates"] = templates,
            ["note"] = "Pick an id and call operation=apply with projectPath to build it. No project is read or written by list.",
        };
    }

    /// <summary>
    /// One template as JSON: the seven metadata fields a client reads first, then the segments with
    /// the frame windows they resolve to and the safe-area margins with the guides they become.
    /// </summary>
    private static JsonObject DescribeProjectTemplate(ProjectTemplateSpec spec)
    {
        var segments = new JsonArray();
        foreach (var segment in spec.Segments)
        {
            segments.Add(new JsonObject
            {
                ["name"] = segment.Name,
                ["start"] = segment.Start,
                ["end"] = segment.End,
                ["inFrame"] = segment.InFrame(spec.DurationFrames),
                ["outFrame"] = segment.OutFrame(spec.DurationFrames),
            });
        }
        return new JsonObject
        {
            ["id"] = spec.Id,
            ["displayName"] = spec.DisplayName,
            ["width"] = spec.Width,
            ["height"] = spec.Height,
            ["framesPerSecond"] = spec.FramesPerSecond,
            ["durationFrames"] = spec.DurationFrames,
            ["durationSeconds"] = spec.DurationSeconds,
            ["aspect"] = spec.AspectLabel,
            ["description"] = spec.Description,
            ["segments"] = segments,
            ["safeArea"] = new JsonObject
            {
                ["left"] = spec.SafeArea.Left,
                ["top"] = spec.SafeArea.Top,
                ["right"] = spec.SafeArea.Right,
                ["bottom"] = spec.SafeArea.Bottom,
                ["caption"] = spec.SafeArea.Caption,
                ["guides"] = new JsonArray(
                    new JsonObject { ["axis"] = "vertical", ["position"] = Math.Round(spec.SafeArea.Left * spec.Width) },
                    new JsonObject { ["axis"] = "vertical", ["position"] = Math.Round(spec.Width - spec.SafeArea.Right * spec.Width) },
                    new JsonObject { ["axis"] = "horizontal", ["position"] = Math.Round(spec.SafeArea.Top * spec.Height) },
                    new JsonObject { ["axis"] = "horizontal", ["position"] = Math.Round(spec.Height - spec.SafeArea.Bottom * spec.Height) }),
            },
        };
    }

    /// <summary>The MCP text result every sibling library tool returns.</summary>
    private static JsonObject ProjectTemplateReply(JsonObject payload) => new()
    {
        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = payload.ToJsonString() }),
    };

    private static string? ReadProjectTemplateString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text)) return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        throw new ArgumentException($"'{name}' must be a nonempty string.");
    }

    private static bool ReadProjectTemplateFlag(JsonObject arguments, string name, bool fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out bool flag)) return flag;
        throw new ArgumentException($"'{name}' must be a boolean.");
    }
}
