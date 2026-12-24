using System.Text.Json;
using System.Text.Json.Nodes;
using Compositor.Core;
using Compositor.Media;

namespace Compositor.Mcp;

/// <summary>Deterministic, read-only review of a saved .comp package.</summary>
public static partial class EditorTools
{
    public const string ReviewToolName = "editor_review";
    private static readonly JsonSerializerOptions ReviewJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public static IEnumerable<JsonObject> ReviewTools()
    {
        yield return new JsonObject
        {
            ["name"] = ReviewToolName,
            ["description"] = "Run a deterministic, read-only review of a saved .comp project without a running editor. "
                + "Checks canvas and timeline specs, sampled black frames, abnormal stills, sharp visual change peaks, dense or uniform cuts, "
                + "text outside the canvas, low text contrast, short end branding, audio peaks near cuts, and editable text/video structure. "
                + "Returns structured findings with frame ranges, layer names, messages and suggested fixes. No visual model, no upload and no writes.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["projectPath"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["description"] = "Absolute path to the saved .comp package folder containing manifest.json.",
                    },
                    ["maxSamples"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 1024, ["default"] = 96,
                        ["description"] = "Maximum number of evenly spaced timeline frames to inspect. All frames are used when the timeline is shorter.",
                    },
                    ["maximumEdge"] = new JsonObject
                    {
                        ["type"] = "integer", ["minimum"] = 16, ["maximum"] = 4096, ["default"] = 720,
                        ["description"] = "Longest edge used when decoding sampled video frames.",
                    },
                },
                ["required"] = new JsonArray("projectPath"),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = true, ["destructiveHint"] = false, ["idempotentHint"] = true, ["openWorldHint"] = false,
            },
        };
    }

    public static bool IsReviewTool(string name) => string.Equals(name, ReviewToolName, StringComparison.Ordinal);

    public static async Task<JsonObject> CallReviewAsync(JsonObject arguments)
    {
        string projectPath = ReadReviewText(arguments, "projectPath")
            ?? throw new ArgumentException("Pass projectPath: the absolute saved .comp folder to review.");
        if (!Path.IsPathFullyQualified(projectPath))
            throw new ArgumentException("projectPath must be an absolute path.");
        projectPath = Path.GetFullPath(projectPath);
        if (!ProjectStore.IsProjectDirectory(projectPath))
            throw new ArgumentException($"No Compositor project exists at {projectPath}.");
        int maxSamples = ReadReviewInteger(arguments, "maxSamples", 96);
        int maximumEdge = ReadReviewInteger(arguments, "maximumEdge", 720);
        if (maxSamples is < 1 or > 1024) throw new ArgumentException("maxSamples must be 1 to 1024.");
        if (maximumEdge is < 16 or > 4096) throw new ArgumentException("maximumEdge must be 16 to 4096.");

        var snapshot = await ProjectStore.LoadAsync(projectPath);
        FfmpegTools tools;
        try
        {
            tools = FfmpegTools.Find();
        }
        catch (FileNotFoundException) when (snapshot.Manifest.Media is not { Count: > 0 })
        {
            tools = new FfmpegTools("", "");
        }

        var sampling = await ProjectReviewSampler.SampleAsync(
            snapshot, tools, maxSamples, maximumEdge, CancellationToken.None);
        var report = ProjectReviewLibrary.Analyze(snapshot.Manifest, sampling.Frames, sampling.Audio);
        var findings = report.Findings
            .Select(finding => JsonSerializer.SerializeToNode(finding, ReviewJsonOptions)!)
            .ToList();
        foreach (string warning in sampling.Warnings)
        {
            bool audio = warning.StartsWith("audio:", StringComparison.OrdinalIgnoreCase);
            int frame = 0;
            if (!audio && warning.StartsWith("frame ", StringComparison.OrdinalIgnoreCase))
            {
                int separator = warning.IndexOf(':');
                if (separator > 6) int.TryParse(warning.AsSpan(6, separator - 6), out frame);
            }
            findings.Add(new JsonObject
            {
                ["severity"] = "error",
                ["frameStart"] = frame,
                ["frameEnd"] = frame,
                ["layer"] = null,
                ["kind"] = audio ? "audio_decode_error" : "frame_decode_error",
                ["message"] = warning,
                ["suggestedFix"] = audio
                    ? "Check the embedded audio stream and its local FFmpeg decoder."
                    : "Check the clip source, codec, and embedded media file at this frame.",
            });
        }

        int errors = findings.Count(item => item!["severity"]!.GetValue<string>() == "error");
        int warnings = findings.Count(item => item!["severity"]!.GetValue<string>() == "warning");
        int infos = findings.Count(item => item!["severity"]!.GetValue<string>() == "info");
        var payload = new JsonObject
        {
            ["tool"] = ReviewToolName,
            ["schemaVersion"] = 1,
            ["projectPath"] = projectPath,
            ["readOnly"] = true,
            ["specs"] = JsonSerializer.SerializeToNode(report.Specs, ReviewJsonOptions),
            ["mediaSpecs"] = new JsonArray((snapshot.Manifest.Media ?? []).Select(asset => (JsonNode?)new JsonObject
            {
                ["id"] = asset.Id.ToString(),
                ["name"] = asset.Name,
                ["extension"] = asset.Extension,
                ["hasVideo"] = asset.HasVideo,
                ["hasAudio"] = asset.HasAudio,
                ["width"] = asset.Width,
                ["height"] = asset.Height,
                ["frameRate"] = asset.FrameRateDenominator == 0 ? 0 : asset.FrameRateNumerator / (double)asset.FrameRateDenominator,
                ["durationTicks"] = asset.DurationTicks,
                ["durationSeconds"] = asset.DurationTicks / (double)TimeSpan.TicksPerSecond,
            }).ToArray()),
            ["sampling"] = new JsonObject
            {
                ["maxSamples"] = maxSamples,
                ["maximumEdge"] = maximumEdge,
                ["sampledFrames"] = sampling.Frames.Count,
                ["frameNumbers"] = new JsonArray(sampling.Frames.Select(frame => (JsonNode?)JsonValue.Create(frame.Frame)).ToArray()),
            },
            ["summary"] = new JsonObject
            {
                ["findingCount"] = findings.Count,
                ["errorCount"] = errors,
                ["warningCount"] = warnings,
                ["infoCount"] = infos,
                ["passed"] = errors == 0 && warnings == 0,
            },
            ["findings"] = new JsonArray(findings.ToArray()),
        };
        var result = new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = payload.ToJsonString() }),
            ["structuredContent"] = payload.DeepClone(),
        };
        return result;
    }

    private static string? ReadReviewText(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text))
            return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        throw new ArgumentException($"'{name}' must be a nonempty string.");
    }

    private static int ReadReviewInteger(JsonObject arguments, string name, int fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out int number)) return number;
        throw new ArgumentException($"'{name}' must be an integer.");
    }
}
