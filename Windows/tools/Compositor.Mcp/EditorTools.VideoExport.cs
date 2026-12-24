using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// Whole-timeline video export. Unlike the live editor tools this one needs no running editor:
/// it reads a saved .comp through ProjectStore and streams the rendered timeline straight into
/// ffmpeg, so an agent can deliver a finished MP4 with one call.
/// </summary>
public static partial class Program
{
    private const string VideoExportToolName = "editor_export_video_hq";

    private static IEnumerable<JsonObject> VideoExportTools()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };
        yield return new JsonObject
        {
            ["name"] = VideoExportToolName,
            ["description"] = "Export a saved .comp timeline to a new H.264/AAC MP4 in one call: frames are rendered in parallel batches "
                + "and streamed into ffmpeg, so memory stays bounded for long timelines. Encoding prefers a hardware encoder (NVIDIA "
                + "NVENC, AMD AMF, Intel Quick Sync) when the machine can actually encode this canvas and falls back to libx264 "
                + "without failing; the reply names the encoder that really ran. 60 fps renders true sub-frame interpolation from the "
                + "timeline's own rate instead of duplicated frames. After Effects shutter-angle motion blur (140 degrees by default) "
                + "protects every layer clip boundary, so a cut never averages the outgoing shot into the incoming one. An optional "
                + "local WAV/MP3/AAC soundtrack is muxed over a stream copy, never re-encoded video. Reads the project, writes only "
                + "outputPath; replaces an existing file there. Long render: expect seconds per minute of finished video.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["projectPath"] = Field("string", "Absolute .comp package folder. Defaults to the project opened with open_project; the package is only read."),
                    ["outputPath"] = Field("string", "Absolute new .mp4 path. Its folder is created; an existing file at that path is replaced."),
                    ["fps"] = new JsonObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 120, ["default"] = 30,
                        ["description"] = "Output frame rate. 30 is the reference; 60 evaluates half-frames (true native 60 fps) instead of repeating them." },
                    ["shutterAngleDeg"] = new JsonObject { ["type"] = "number", ["minimum"] = 0, ["maximum"] = 360, ["default"] = 140,
                        ["description"] = "After Effects shutter angle for temporal motion blur; 0 writes crisp frames only." },
                    ["motionBlurSamples"] = new JsonObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 16, ["default"] = 3,
                        ["description"] = "Sub-frames averaged per output frame. Frames whose shutter interval crosses a cut render crisp." },
                    ["audioPath"] = Field("string", "Optional absolute local WAV, MP3 or AAC soundtrack, muxed over a stream copy of the video."),
                    ["crf"] = new JsonObject { ["type"] = "integer", ["minimum"] = 0, ["maximum"] = 51, ["default"] = 17,
                        ["description"] = "Quality level; lower is larger and cleaner. libx264 calls it CRF, NVENC CQ, AMF QP, QSV global quality." },
                    ["hardwareEncoder"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("auto", "none", "nvenc", "amf", "qsv"),
                        ["default"] = "auto",
                        ["description"] = "auto probes NVENC, AMF and QSV and uses the first one that can encode this canvas; none forces libx264; "
                            + "nvenc, amf or qsv request that encoder and silently fall back to libx264 when it cannot run." },
                    ["maxThreads"] = new JsonObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 64, ["default"] = 4,
                        ["description"] = "Render parallelism, and the thread count libx264 is given." },
                    ["batchSize"] = new JsonObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 64, ["default"] = 8,
                        ["description"] = "Frames rendered at once and streamed together; bounds peak memory." },
                    ["ffmpegPath"] = Field("string", "Optional ffmpeg executable. Defaults to PATH, then the common imageio_ffmpeg installs."),
                },
                ["required"] = new JsonArray("outputPath"),
                ["additionalProperties"] = false,
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = false, ["destructiveHint"] = false, ["idempotentHint"] = false, ["openWorldHint"] = false,
            },
        };
    }

    private static async Task<JsonObject> CallVideoExportAsync(JsonObject arguments)
    {
        string? requestedProject = ReadVideoExportString(arguments, "projectPath") ?? projectPath;
        if (string.IsNullOrWhiteSpace(requestedProject))
            return TextResult("Pass projectPath, or call open_project first, so there is a .comp package to render.", true);
        string folder = Path.GetFullPath(requestedProject);
        if (!ProjectStore.IsProjectDirectory(folder))
            return TextResult($"'{folder}' is not a .comp package: manifest.json is missing. Call open_project with the project folder.", true);

        var options = new VideoExportOptions
        {
            OutputPath = ReadVideoExportString(arguments, "outputPath") ?? "",
            Fps = ReadVideoExportInt(arguments, "fps", 30),
            ShutterAngleDeg = ReadVideoExportDouble(arguments, "shutterAngleDeg", 140),
            MotionBlurSamples = ReadVideoExportInt(arguments, "motionBlurSamples", 3),
            AudioPath = ReadVideoExportString(arguments, "audioPath"),
            Crf = ReadVideoExportInt(arguments, "crf", 17),
            HardwareEncoder = ReadVideoExportHardwareEncoder(arguments, "hardwareEncoder", VideoHardwareEncoder.Auto),
            MaxThreads = ReadVideoExportInt(arguments, "maxThreads", 4),
            BatchSize = ReadVideoExportInt(arguments, "batchSize", 8),
            FfmpegPath = ReadVideoExportString(arguments, "ffmpegPath"),
        };
        VideoExportService.Validate(options); // refuses a bad request before the package is read

        var snapshot = await ProjectStore.LoadAsync(folder);
        using var decoder = CreateSceneDecoder(snapshot, options.FfmpegPath);
        if (decoder is not null) options = options with { DecodeSourcesAsync = decoder.DecodeSourcesAsync };
        var result = await VideoExportService.ExportMp4Async(snapshot, options, new Progress<VideoExportProgress>(report =>
        {
            if (report.Stage != VideoExportService.StageEncoding || report.FramesRendered % 25 == 0 || report.FramesRendered == report.TotalFrames)
                Console.Error.WriteLine($"video export {report.Stage}: {report.FramesRendered}/{report.TotalFrames} frames "
                    + $"({report.Fraction:P0}, {report.FramesPerSecond:F1} fps)");
        }));
        return TextResult(new JsonObject
        {
            ["outputPath"] = result.OutputPath,
            ["projectPath"] = folder,
            ["frames"] = result.Frames,
            ["fps"] = result.Fps,
            ["width"] = result.Width,
            ["height"] = result.Height,
            ["durationSeconds"] = Math.Round(result.DurationSeconds, 4),
            ["elapsedSeconds"] = Math.Round(result.Elapsed.TotalSeconds, 3),
            ["fileSizeBytes"] = result.FileSizeBytes,
            ["fileSizeMegabytes"] = Math.Round(result.FileSizeBytes / 1048576.0, 2),
            ["audioMuxed"] = result.AudioMuxed,
            ["cutFrames"] = result.CutFrames,
            ["encoderUsed"] = result.EncoderUsed,
            ["effectiveFps"] = Math.Round(result.EffectiveFps, 2),
            ["shutterAngleDeg"] = options.ShutterAngleDeg,
            ["motionBlurSamples"] = options.MotionBlurSamples,
        }.ToJsonString());
    }

    private static string? ReadVideoExportString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text)) return text;
        throw new ArgumentException($"'{name}' must be a string.");
    }

    private static int ReadVideoExportInt(JsonObject arguments, string name, int fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value)
        {
            if (value.TryGetValue(out int integer)) return integer;
            // Clients sometimes serialize a whole number as 60.0; accept it when it is integral.
            if (value.TryGetValue(out double number) && Math.Abs(number - Math.Round(number)) < 1e-9) return (int)Math.Round(number);
        }
        throw new ArgumentException($"'{name}' must be an integer.");
    }

    private static double ReadVideoExportDouble(JsonObject arguments, string name, double fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out double number)) return number;
        throw new ArgumentException($"'{name}' must be a number.");
    }

    /// <summary>
    /// The hardware encoder request as its lowercase word; an empty value is the automatic default,
    /// so a client can send the form's untouched string without failing the export.
    /// </summary>
    private static VideoHardwareEncoder ReadVideoExportHardwareEncoder(JsonObject arguments, string name, VideoHardwareEncoder fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is not JsonValue value || !value.TryGetValue(out string? text))
            throw new ArgumentException($"'{name}' must be a string.");
        return text.Trim().ToLowerInvariant() switch
        {
            "" or "auto" => VideoHardwareEncoder.Auto,
            "none" => VideoHardwareEncoder.None,
            "nvenc" => VideoHardwareEncoder.Nvenc,
            "amf" => VideoHardwareEncoder.Amf,
            "qsv" => VideoHardwareEncoder.Qsv,
            _ => throw new ArgumentException($"'{name}' must be one of auto, none, nvenc, amf or qsv; '{text}' was requested."),
        };
    }
}
