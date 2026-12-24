using System.Text.Json;
using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_social_export_preset</c> tool: the mainstream platform delivery specifications of
/// <see cref="SocialMediaExportPresetLibrary"/> behind one MCP surface, so an agent can see the specs,
/// audit a saved project against one of them and get the FFmpeg command that renders it.
/// <para>
/// <c>list</c> needs nothing: it returns every built-in preset with its canvas, aspect ratio, frame
/// rate, single-upload ceiling and recommended video and audio bitrates. <c>audit</c> reads a saved
/// <c>.comp</c> package — a folder named by <c>projectPath</c> — and compares its canvas size, aspect
/// ratio, timeline frame rate and total duration with the preset, answering <c>isCompliant</c> plus
/// every finding with its severity, the measured fact and the concrete fix; the package is only read.
/// <c>ffmpeg_args</c> returns the deterministic argument list that renders the preset from a rendered
/// image pattern or <c>pipe:0</c>, with an optional local soundtrack muxed over AAC, and never writes
/// a file itself.
/// </para>
/// <para>
/// Like <c>editor_export_edl</c> and <c>editor_chapter_markers</c> this runs inside this server and
/// never needs a running editor: it reads the package itself and starts no encoder. It is the same
/// local-library shape <c>EditorTools.SrtSubtitle.cs</c> uses, not a live-editor command.
/// </para>
/// <para>
/// This file declares the <c>partial class EditorTools</c> the export surfaces are grouped under.
/// Registering it takes the same two edits in <c>Program.cs</c> the other library tools need:
/// <code>
/// // in ToolsList:
/// foreach (var tool in EditorTools.SocialExportPresetTools()) ((JsonArray)result["tools"]!).Add(tool);
///
/// // in CallToolAsync, ahead of the editor_ fallback — that fallback expects a live editor pipe and
/// // would otherwise report an unknown live tool:
/// if (EditorTools.IsSocialExportPresetTool(name)) return await EditorTools.CallSocialExportPresetAsync(arguments);
/// </code>
/// </para>
/// </summary>
public static partial class EditorTools
{
    /// <summary>The MCP tool name a client calls.</summary>
    public const string SocialExportPresetToolName = "editor_social_export_preset";

    /// <summary>The operations this tool answers for, in the order the schema lists them.</summary>
    private static readonly string[] SocialExportPresetOperations = ["list", "audit", "ffmpeg_args"];

    /// <summary>The preset ids the schema advertises, read once from the library's own catalog.</summary>
    private static readonly string[] SocialExportPresetIds =
        [.. SocialMediaExportPresetLibrary.GetAllPresets().Select(preset => preset.Id)];

    /// <summary>
    /// Every tool this file contributes, in the shape <c>ToolsList</c> appends. It is separate from
    /// <see cref="CallSocialExportPresetAsync"/> so a server that keeps its catalog elsewhere can list
    /// the tool without duplicating the description.
    /// </summary>
    public static IEnumerable<JsonObject> SocialExportPresetTools()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };
        yield return new JsonObject
        {
            ["name"] = SocialExportPresetToolName,
            ["description"] = "Plan and check a mainstream platform delivery in one call, with no running editor. operation=list returns "
                + "every built-in preset with its id, platform, canvas, aspect ratio, frame rate, single-upload ceiling and recommended "
                + "video and audio bitrates: youtube_1080p60, youtube_4k60, bilibili_1080p60, douyin_tiktok_vertical, "
                + "xiaohongshu_vertical, instagram_reels_vertical and wechat_channels_vertical. operation=audit reads a saved .comp "
                + "package and compares its canvas size, aspect ratio, timeline frame rate and total duration with the preset, "
                + "answering isCompliant plus every finding with a severity, the measured fact and the concrete fix; the project is only "
                + "read. operation=ffmpeg_args returns the deterministic FFmpeg argument list that renders the preset — exact canvas, "
                + "scale-and-pad normalization, frame rate, H.264 profile and level, platform bitrates, a 2-second keyframe interval, "
                + "+faststart, and an optional AAC soundtrack — from a rendered image pattern (frame%06d.png) or pipe:0. The list holds "
                + "arguments only, in execution order with the output path last, so it can be passed to ProcessStartInfo.ArgumentList "
                + "unchanged. preferHardwareEncoder=true asks for NVENC (h264_nvenc) instead of libx264, which every FFmpeg build can run; "
                + "a generated command cannot probe the machine and never silently falls back. No upload, no network, and no editor "
                + "process is required.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["operation"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray(SocialExportPresetOperations.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray()),
                        ["description"] = "list: the built-in delivery specifications. audit: check a saved package against one of them. "
                            + "ffmpeg_args: build the FFmpeg command that renders one. One operation per call.",
                    },
                    ["presetId"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray(SocialExportPresetIds.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray()),
                        ["default"] = SocialMediaExportPresetLibrary.DefaultPresetId,
                        ["description"] = "The delivery specification to audit or render; defaults to "
                            + SocialMediaExportPresetLibrary.DefaultPresetId + ". list does not need one.",
                    },
                    ["projectPath"] = Field("string",
                        "audit: absolute .comp package folder (the folder holding manifest.json). Its canvas and timeline are compared "
                        + "with the preset; the package is only read and nothing is written."),
                    ["input"] = Field("string",
                        "ffmpeg_args: the picture source FFmpeg reads — a rendered image pattern such as C:\\render\\frame%06d.png, a "
                        + "video file, or pipe:0. Passed verbatim as the first -i argument."),
                    ["audioPath"] = Field("string",
                        "ffmpeg_args: optional absolute local audio file, muxed as the only soundtrack over AAC at the preset's audio "
                        + "bitrate. Omit it for a silent MP4; a render source is a picture sequence with no sound."),
                    ["outputPath"] = Field("string",
                        "ffmpeg_args: absolute new .mp4 path. An existing file there is replaced by the command; nothing is written by "
                        + "this tool."),
                    ["preferHardwareEncoder"] = Field("boolean",
                        "ffmpeg_args: true asks for NVENC (h264_nvenc) at the same target bitrate instead of libx264; false, the "
                        + "default, generates a command every FFmpeg build can run. The machine's FFmpeg and GPU are not probed."),
                },
                ["required"] = new JsonArray("operation"),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = true, ["destructiveHint"] = false, ["idempotentHint"] = true, ["openWorldHint"] = false,
            },
        };
    }

    /// <summary>True when <paramref name="name"/> is the tool this file answers for.</summary>
    public static bool IsSocialExportPresetTool(string name) => name == SocialExportPresetToolName;

    /// <summary>
    /// Runs one social delivery operation and answers with the MCP result envelope: the preset catalog,
    /// the compliance report of a saved package, or the FFmpeg arguments that render a preset. Nothing
    /// is written, no encoder is started and no editor process is needed.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// The operation is unknown, a required argument is missing or malformed, <c>projectPath</c> is not a
    /// project folder, an output path is relative, or the preset id is not one of the built-in ids — the
    /// server reports these as <c>-32602 Invalid params</c>, which tells a client to correct the call.
    /// </exception>
    /// <exception cref="ProjectFormatException">The package cannot be read.</exception>
    public static async Task<JsonObject> CallSocialExportPresetAsync(JsonObject arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        string operation = ReadSocialExportString(arguments, "operation")
            ?? throw new ArgumentException("Pass an operation: " + string.Join(", ", SocialExportPresetOperations) + ".");
        if (!SocialExportPresetOperations.Contains(operation, StringComparer.Ordinal))
            throw new ArgumentException($"'{operation}' is not a social export operation; use "
                + string.Join(", ", SocialExportPresetOperations) + ".");

        try
        {
            return operation switch
            {
                "list" => SocialExportEnvelope(AnswerSocialPresetList()),
                "audit" => SocialExportEnvelope(await AnswerSocialPresetAuditAsync(arguments).ConfigureAwait(false)),
                _ => SocialExportEnvelope(AnswerSocialPresetFfmpegArgs(arguments)),
            };
        }
        catch (KeyNotFoundException ex)
        {
            // The library's catalog is the source of truth for which ids exist; the MCP contract says a
            // bad argument is -32602, so restate the same message as an argument error.
            throw new ArgumentException(ex.Message, ex);
        }
    }

    /// <summary>The catalog: every preset, its specification and the note explaining the platform's actual rules.</summary>
    private static JsonObject AnswerSocialPresetList()
    {
        var presets = SocialMediaExportPresetLibrary.GetAllPresets();
        return new JsonObject
        {
            ["tool"] = SocialExportPresetToolName,
            ["operation"] = "list",
            ["presetCount"] = presets.Count,
            ["presetIds"] = new JsonArray([.. presets.Select(preset => (JsonNode?)JsonValue.Create(preset.Id))]),
            ["presets"] = new JsonArray([.. presets.Select(preset => (JsonNode?)SocialPresetFacts(preset))]),
            ["note"] = "Audit a saved package against one of these with operation=audit, and render it with operation=ffmpeg_args. "
                + "Neither operation needs a running editor or writes a file.",
        };
    }

    /// <summary>
    /// Reads the named package and audits it against the named preset. The report is flattened into
    /// the reply — the measured canvas and timeline, the spec it was compared with, every finding and
    /// the deduplicated recommendations — so a client can show the verdict without another call.
    /// </summary>
    private static async Task<JsonObject> AnswerSocialPresetAuditAsync(JsonObject arguments)
    {
        string? projectPath = ReadSocialExportString(arguments, "projectPath")
            ?? throw new ArgumentException("audit needs projectPath: the absolute .comp folder whose canvas and timeline are audited.");
        if (!ProjectStore.IsProjectDirectory(projectPath))
            throw new ArgumentException($"{projectPath} is not a Compositor project folder (no manifest.json).");

        string folder = Path.GetFullPath(projectPath);
        string presetId = ReadSocialPresetId(arguments);
        var preset = SocialMediaExportPresetLibrary.GetPreset(presetId);
        var snapshot = await ProjectStore.LoadAsync(folder).ConfigureAwait(false);
        var report = SocialMediaExportPresetLibrary.AuditProjectForPreset(snapshot, preset.Id);

        return new JsonObject
        {
            ["tool"] = SocialExportPresetToolName,
            ["operation"] = "audit",
            ["projectPath"] = folder,
            ["preset"] = SocialPresetFacts(preset),
            ["project"] = new JsonObject
            {
                ["width"] = report.Width,
                ["height"] = report.Height,
                ["aspectRatio"] = report.AspectRatio,
                ["framesPerSecond"] = report.FramesPerSecond,
                ["durationSeconds"] = report.DurationSeconds is double seconds ? Math.Round(seconds, 3) : null,
            },
            ["isCompliant"] = report.IsCompliant,
            ["errorCount"] = report.ErrorCount,
            ["warningCount"] = report.WarningCount,
            ["issues"] = new JsonArray([.. report.Issues.Select(issue => (JsonNode?)new JsonObject
            {
                ["area"] = JsonNamingPolicy.CamelCase.ConvertName(issue.Area.ToString()),
                ["severity"] = issue.IsBlocking ? "error" : "warning",
                ["blocking"] = issue.IsBlocking,
                ["message"] = issue.Message,
                ["recommendation"] = issue.Recommendation,
            })]),
            ["recommendations"] = new JsonArray([.. report.Recommendations.Select(recommendation => (JsonNode?)JsonValue.Create(recommendation))]),
            ["summary"] = report.Summary,
            ["note"] = "The package was only read: no file was written and no editor is required. Fix the blocking findings, then render "
                + "with operation=ffmpeg_args.",
        };
    }

    /// <summary>
    /// Builds the FFmpeg arguments for the named preset. The paths are checked before anything is
    /// generated — the output and any soundtrack must be absolute, which is what makes the argument
    /// list directly executable — and the library owns the actual specification.
    /// </summary>
    private static JsonObject AnswerSocialPresetFfmpegArgs(JsonObject arguments)
    {
        string presetId = ReadSocialPresetId(arguments);
        string input = ReadSocialExportString(arguments, "input")
            ?? ReadSocialExportString(arguments, "inputPatternOrPipe")
            ?? throw new ArgumentException("ffmpeg_args needs input: the rendered image pattern, media path or pipe:0 FFmpeg should read.");
        string outputPath = ReadSocialExportString(arguments, "outputPath")
            ?? throw new ArgumentException("ffmpeg_args needs outputPath: the absolute new .mp4 file to write.");
        if (!Path.IsPathFullyQualified(outputPath))
            throw new ArgumentException("'outputPath' must be an absolute path.");
        string? audioPath = ReadSocialExportString(arguments, "audioPath");
        if (audioPath is not null && !Path.IsPathFullyQualified(audioPath))
            throw new ArgumentException("'audioPath' must be an absolute path when it is given.");
        bool preferHardwareEncoder = ReadSocialExportBoolean(arguments, "preferHardwareEncoder", false);

        var preset = SocialMediaExportPresetLibrary.GetPreset(presetId);
        var args = SocialMediaExportPresetLibrary.BuildFfmpegArgsForPreset(
            preset.Id, input, audioPath, outputPath, preferHardwareEncoder);
        string encoder = preferHardwareEncoder
            ? SocialMediaExportPresetLibrary.HardwareEncoderName
            : SocialMediaExportPresetLibrary.SoftwareEncoderName;

        return new JsonObject
        {
            ["tool"] = SocialExportPresetToolName,
            ["operation"] = "ffmpeg_args",
            ["presetId"] = preset.Id,
            ["preset"] = SocialPresetFacts(preset),
            ["encoder"] = encoder,
            ["preferHardwareEncoder"] = preferHardwareEncoder,
            ["audioMuxed"] = audioPath is not null,
            ["argumentCount"] = args.Count,
            ["args"] = new JsonArray([.. args.Select(argument => (JsonNode?)JsonValue.Create(argument))]),
            ["note"] = preferHardwareEncoder
                ? "Run ffmpeg with these arguments as they are. NVENC needs an FFmpeg build with h264_nvenc and a compatible NVIDIA GPU; "
                    + "this command states one encoder and does not fall back. Nothing was written by this tool."
                : "Run ffmpeg with these arguments as they are; they are already in execution order with the output path last. The "
                    + "video is scaled and padded to the preset's canvas, so the file conforms even if audit findings are still open. "
                    + "Nothing was written by this tool.",
        };
    }

    /// <summary>
    /// One preset as the reply shows it: the id a caller passes back, the human name, the platform, the
    /// full specification and the sentence explaining the platform's actual rules.
    /// </summary>
    private static JsonObject SocialPresetFacts(SocialExportPreset preset) => new()
    {
        ["id"] = preset.Id,
        ["name"] = preset.Name,
        ["platform"] = preset.Platform,
        ["width"] = preset.Width,
        ["height"] = preset.Height,
        ["aspectRatio"] = preset.AspectRatio,
        ["framesPerSecond"] = preset.FramesPerSecond,
        ["maxDurationSeconds"] = preset.MaxDurationSeconds,
        ["maxDurationMinutes"] = Math.Round(preset.MaxDurationMinutes, 2),
        ["videoBitrateKbps"] = preset.VideoBitrateKbps,
        ["audioBitrateKbps"] = preset.AudioBitrateKbps,
        ["h264Level"] = preset.H264Level,
        ["isVertical"] = preset.IsVertical,
        ["notes"] = preset.Notes,
    };

    /// <summary>
    /// The preset the call names, accepting <c>preset</c> as a synonym for <c>presetId</c> because the
    /// two words are used interchangeably in the app, and defaulting to the most common delivery.
    /// </summary>
    private static string ReadSocialPresetId(JsonObject arguments) =>
        ReadSocialExportString(arguments, "presetId")
        ?? ReadSocialExportString(arguments, "preset")
        ?? SocialMediaExportPresetLibrary.DefaultPresetId;

    /// <summary>Wraps a reply object in the MCP result envelope the server sends back.</summary>
    private static JsonObject SocialExportEnvelope(JsonObject reply) => new()
    {
        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = reply.ToJsonString() }),
    };

    private static string? ReadSocialExportString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text))
            return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        throw new ArgumentException($"'{name}' must be a nonempty string.");
    }

    private static bool ReadSocialExportBoolean(JsonObject arguments, string name, bool fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out bool flag)) return flag;
        throw new ArgumentException($"'{name}' must be a boolean.");
    }
}
