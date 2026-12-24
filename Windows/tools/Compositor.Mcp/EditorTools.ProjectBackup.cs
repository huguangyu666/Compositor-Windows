using System.Globalization;
using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_project_backup</c> tool: the milestone surface of
/// <see cref="ProjectBackupAndVersionLibrary"/> behind one MCP call, so an agent can snapshot a saved
/// <c>.comp</c> package before a risky edit, see what milestones exist, and roll one back — without a
/// running editor.
/// <para>
/// <c>create</c> copies the complete package (manifest, every layer PNG and mask, media and the folder's
/// other files) into a new timestamped folder under the backup root, verifies the copy loads, and trims
/// this project's older backups to the requested cap. <c>list</c> reports every milestone newest first and
/// verifies each one, so a damaged backup is visible as <c>isValid: false</c> instead of silently missing.
/// <c>restore</c> validates the chosen backup, builds the replacement in a sibling staging folder, validates
/// that too, and only then swaps it over the destination; a failure leaves the destination exactly as it
/// was. Nothing is uploaded and no editor process is involved, which is the same local-library shape
/// <c>EditorTools.ProjectTemplate.cs</c> and <c>EditorTools.SnapshotDiff.cs</c> use rather than a
/// live-editor command.
/// </para>
/// <para>
/// This file declares the <c>partial class EditorTools</c> the backup surface is grouped under.
/// Registering it takes the same two edits in <c>Program.cs</c> the other library tools need:
/// <code>
/// // in ToolsList:
/// foreach (var tool in EditorTools.ProjectBackupTools()) ((JsonArray)result["tools"]!).Add(tool);
///
/// // in CallToolAsync, ahead of the editor_ fallback — that fallback expects a live editor pipe and
/// // would otherwise report an unknown live tool:
/// if (EditorTools.IsProjectBackupTool(name)) return await EditorTools.CallProjectBackupAsync(arguments);
/// </code>
/// </para>
/// </summary>
public static partial class EditorTools
{
    /// <summary>The MCP tool name a client calls.</summary>
    public const string ProjectBackupToolName = "editor_project_backup";

    /// <summary>The operations the tool advertises, in the order the schema lists them.</summary>
    private static readonly string[] ProjectBackupOperations = ["create", "list", "restore"];

    /// <summary>
    /// The tool's schema, kept apart from <see cref="CallProjectBackupAsync"/> so a server that keeps its
    /// catalog elsewhere can list the tool without duplicating the description.
    /// </summary>
    public static IEnumerable<JsonObject> ProjectBackupTools()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };

        yield return new JsonObject
        {
            ["name"] = ProjectBackupToolName,
            ["description"] = "Save, list and restore complete milestone copies of a .comp project, with no running editor. "
                + "operation=create copies the whole package - manifest.json, every layer PNG and mask, media and the folder's other "
                + "files - into its own timestamped folder named yyyyMMdd-HHmmss-fff_label under backupRootDir, verifies the copy loads "
                + "and validates, then deletes this project's oldest backups beyond maxRetainedBackups. A package caught mid-save fails "
                + "the check, is cleaned up, and nothing is kept. operation=list returns every milestone newest first with its label, "
                + "creation time, byte count, layer count and isValid; each copy is actually loaded and validated, so a damaged one is "
                + "reported rather than hidden. operation=restore validates the chosen backup, builds the replacement in a sibling "
                + "staging folder, validates that, and only then swaps it over targetPath; the previous destination is deleted only "
                + "after the swap succeeds, so a failure leaves the destination exactly as it was. Retention counts only the backups "
                + "taken from the same project, so one root can serve several projects. The default root is "
                + "%LOCALAPPDATA%\\Compositor\\Backups and must not be the project folder or live inside it. No upload, no network, no "
                + "editor process.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["operation"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray(ProjectBackupOperations.Select(operation => (JsonNode?)JsonValue.Create(operation)).ToArray()),
                        ["description"] = "create snapshots a package, list reports the milestones, restore rolls one back.",
                    },
                    ["projectPath"] = Field("string",
                        "create: absolute .comp package folder to snapshot, the folder holding manifest.json. Save the document first; "
                            + "the milestone is the package as it is on disk."),
                    ["backupRootDir"] = Field("string",
                        "create and list: absolute folder holding the milestone copies. Defaults to "
                            + "%LOCALAPPDATA%\\Compositor\\Backups. It must not be the project folder or live inside it, and is created "
                            + "when absent; list on a folder that does not exist yet is empty. Other packages in the root are ignored."),
                    ["label"] = Field("string",
                        "create: optional name for the milestone, such as \"Before the grade\", at most "
                            + ProjectBackupAndVersionLibrary.MaxLabelLength + " characters. It is stored verbatim in the backup, and its "
                            + "letters, digits and single dashes also name the folder. Empty or omitted means manual."),
                    ["maxRetainedBackups"] = new JsonObject
                    {
                        ["type"] = "integer",
                        ["minimum"] = ProjectBackupAndVersionLibrary.MinimumRetainedBackups,
                        ["maximum"] = ProjectBackupAndVersionLibrary.MaximumRetainedBackups,
                        ["default"] = ProjectBackupAndVersionLibrary.DefaultMaxRetainedBackups,
                        ["description"] = "create: how many of this project's backups to keep in total, including the new one, 1 to "
                            + ProjectBackupAndVersionLibrary.MaximumRetainedBackups + "; defaults to "
                            + ProjectBackupAndVersionLibrary.DefaultMaxRetainedBackups + ". The oldest are deleted first, and other "
                            + "projects' backups are never touched.",
                    },
                    ["backupPath"] = Field("string",
                        "restore: absolute backup package folder, exactly as list reported backupPath. The backup is verified before "
                            + "anything at the destination is touched."),
                    ["targetPath"] = Field("string",
                        "restore: absolute .comp folder to restore into. It is created when absent or replaced when present, but only "
                            + "after the staged replacement validates. It may not be the backup folder or contain it."),
                },
                ["required"] = new JsonArray((JsonNode?)JsonValue.Create("operation")),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = false, ["destructiveHint"] = false, ["idempotentHint"] = false, ["openWorldHint"] = false,
            },
        };
    }

    /// <summary>Whether <paramref name="name"/> is the backup tool.</summary>
    public static bool IsProjectBackupTool(string name) => name == ProjectBackupToolName;

    /// <summary>
    /// Runs one <c>editor_project_backup</c> call: <c>create</c> snapshots the named package under the backup
    /// root, <c>list</c> reports and verifies the milestones there, and <c>restore</c> rolls one back over the
    /// destination. Every argument is checked before a package is copied or replaced, so a refused call
    /// leaves the disk as it was.
    /// </summary>
    /// <exception cref="ArgumentException">An argument is missing or malformed, a path is relative, the
    /// project or backup folder is not a package, or a backup and its destination overlap.</exception>
    /// <exception cref="ProjectFormatException">A package cannot be read, or a copy does not validate.</exception>
    /// <exception cref="IOException">A package cannot be copied or replaced.</exception>
    public static async Task<JsonObject> CallProjectBackupAsync(JsonObject arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        string operation = (ReadProjectBackupText(arguments, "operation")
            ?? throw new ArgumentException("Pass an operation: create, list or restore.")).ToLowerInvariant();
        if (!ProjectBackupOperations.Contains(operation, StringComparer.Ordinal))
            throw new ArgumentException($"'{operation}' is not a backup operation; use "
                + string.Join(", ", ProjectBackupOperations) + ".");

        if (operation == "create") return await CreateProjectBackupAsync(arguments).ConfigureAwait(false);
        if (operation == "list") return await ListProjectBackupsAsync(arguments).ConfigureAwait(false);
        return await RestoreProjectBackupAsync(arguments).ConfigureAwait(false);
    }

    /// <summary>The <c>create</c> operation: one milestone copy plus the retention trim.</summary>
    private static async Task<JsonObject> CreateProjectBackupAsync(JsonObject arguments)
    {
        string projectPath = ProjectBackupRequiredPath(arguments, "projectPath",
            "create: pass projectPath, the absolute .comp folder to snapshot.");
        string backupRoot = ReadProjectBackupText(arguments, "backupRootDir") ?? ProjectBackupDefaultRoot();
        string? label = ReadProjectBackupText(arguments, "label");
        int maxRetainedBackups = ReadProjectBackupInteger(arguments, "maxRetainedBackups",
            ProjectBackupAndVersionLibrary.DefaultMaxRetainedBackups);

        var entry = await ProjectBackupAndVersionLibrary
            .CreateBackupAsync(projectPath, backupRoot, label, maxRetainedBackups).ConfigureAwait(false);
        return ProjectBackupContent(new JsonObject
        {
            ["tool"] = ProjectBackupToolName,
            ["operation"] = "create",
            ["backup"] = ProjectBackupEntryJson(entry),
            ["backupRootDir"] = Path.GetFullPath(backupRoot),
            ["maxRetainedBackups"] = maxRetainedBackups,
            ["note"] = "A complete copy of the saved package, verified by loading it. Older backups of this project beyond the "
                + "cap were deleted; other projects' backups under the same root were left alone.",
        });
    }

    /// <summary>The <c>list</c> operation: every milestone, newest first, each one verified.</summary>
    private static async Task<JsonObject> ListProjectBackupsAsync(JsonObject arguments)
    {
        string backupRoot = ReadProjectBackupText(arguments, "backupRootDir") ?? ProjectBackupDefaultRoot();
        var entries = await ProjectBackupAndVersionLibrary.ListBackupsAsync(backupRoot).ConfigureAwait(false);

        var backups = new JsonArray();
        foreach (var entry in entries) backups.Add(ProjectBackupEntryJson(entry));
        return ProjectBackupContent(new JsonObject
        {
            ["tool"] = ProjectBackupToolName,
            ["operation"] = "list",
            ["backupRootDir"] = Path.GetFullPath(backupRoot),
            ["count"] = entries.Count,
            ["validCount"] = entries.Count(entry => entry.IsValid),
            ["backups"] = backups,
            ["note"] = "Newest first. Every copy was loaded and validated; isValid false means that milestone can no longer be restored "
                + "and a restore of it will be refused.",
        });
    }

    /// <summary>The <c>restore</c> operation: one verified backup swapped over its destination.</summary>
    private static async Task<JsonObject> RestoreProjectBackupAsync(JsonObject arguments)
    {
        string backupPath = ProjectBackupRequiredPath(arguments, "backupPath",
            "restore: pass backupPath, the absolute backup folder that list reported.");
        string targetPath = ProjectBackupRequiredPath(arguments, "targetPath",
            "restore: pass targetPath, the absolute .comp folder to restore into.");

        var entry = await ProjectBackupAndVersionLibrary
            .RestoreBackupAsync(backupPath, targetPath).ConfigureAwait(false);
        return ProjectBackupContent(new JsonObject
        {
            ["tool"] = ProjectBackupToolName,
            ["operation"] = "restore",
            ["targetPath"] = Path.GetFullPath(targetPath),
            ["backupPath"] = Path.GetFullPath(backupPath),
            ["restored"] = ProjectBackupEntryJson(entry),
            ["note"] = "The destination was replaced only after the staged copy validated; anything that was there before is gone. "
                + "Reload or reopen the project to see the restored state.",
        });
    }

    /// <summary>The structured half of one milestone entry.</summary>
    private static JsonObject ProjectBackupEntryJson(ProjectBackupEntry entry) => new()
    {
        ["backupPath"] = entry.BackupPath,
        ["label"] = entry.Label,
        ["createdUtc"] = entry.CreatedUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
        ["totalBytes"] = entry.TotalBytes,
        ["layerCount"] = entry.LayerCount,
        ["isValid"] = entry.IsValid,
    };

    /// <summary>A reply in the MCP content shape every tool in this server returns.</summary>
    private static JsonObject ProjectBackupContent(JsonObject reply) => new()
    {
        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = reply.ToJsonString() }),
    };

    /// <summary>The default milestone root: the app's local data folder, outside any project.</summary>
    private static string ProjectBackupDefaultRoot()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(string.IsNullOrEmpty(local) ? Path.GetTempPath() : local, "Compositor", "Backups");
    }

    /// <summary>A required absolute path, resolved so a reply never echoes a relative one.</summary>
    private static string ProjectBackupRequiredPath(JsonObject arguments, string name, string missing)
    {
        string value = ReadProjectBackupText(arguments, name) ?? throw new ArgumentException(missing);
        return Path.GetFullPath(value);
    }

    private static string? ReadProjectBackupText(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text))
            return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        throw new ArgumentException($"'{name}' must be a nonempty string.");
    }

    private static int ReadProjectBackupInteger(JsonObject arguments, string name, int fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out int number)) return number;
        throw new ArgumentException($"'{name}' must be an integer.");
    }
}
