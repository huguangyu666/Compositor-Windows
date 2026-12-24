using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;

namespace Compositor.Core;

/// <summary>
/// H.264 encoder an export should prefer. A hardware choice is only used when the machine can
/// actually encode the canvas with it; otherwise the export runs on libx264 without asking.
/// </summary>
public enum VideoHardwareEncoder
{
    /// <summary>Try NVIDIA NVENC, then AMD AMF, then Intel Quick Sync; libx264 when none of them works.</summary>
    Auto = 0,

    /// <summary>Software libx264 only. No hardware encoder is probed or started.</summary>
    None = 1,

    /// <summary>NVIDIA NVENC (<c>h264_nvenc</c>), falling back to libx264 when it cannot encode the canvas.</summary>
    Nvenc = 2,

    /// <summary>AMD AMF (<c>h264_amf</c>), falling back to libx264 when it cannot encode the canvas.</summary>
    Amf = 3,

    /// <summary>Intel Quick Sync (<c>h264_qsv</c>), falling back to libx264 when it cannot encode the canvas.</summary>
    Qsv = 4,
}

/// <summary>
/// Options for <see cref="VideoExportService.ExportMp4Async"/>. The defaults reproduce the
/// validated 27 s reference pipeline: eight-frame parallel batches, low-memory streaming into
/// the encoder, 140-degree cut-safe shutter blur, and a lossless stream-copy audio mux.
/// </summary>
public sealed record VideoExportOptions
{
    /// <summary>Absolute destination .mp4 path. Its folder is created when it is missing.</summary>
    public string OutputPath { get; init; } = "";

    /// <summary>
    /// Output frames per second, 1 through 120. A rate above the timeline's own rate renders true
    /// sub-frame interpolation instead of duplicated frames: 60 fps from a 30 fps timeline
    /// evaluates source frames 0, .5, 1, 1.5 and so on.
    /// </summary>
    public int Fps { get; init; } = 30;

    /// <summary>
    /// Shutter angle in degrees, 0 through 360. 140 matches the reference render; 0 disables
    /// temporal motion blur and writes crisp frames only.
    /// </summary>
    public double ShutterAngleDeg { get; init; } = 140;

    /// <summary>Sub-frames averaged into one output frame, 1 through 16. Frames on a cut render crisp.</summary>
    public int MotionBlurSamples { get; init; } = 3;

    /// <summary>Optional absolute local soundtrack (WAV, MP3 or AAC) muxed under a stream-copied video.</summary>
    public string? AudioPath { get; init; }

    /// <summary>
    /// Quality level, 0 through 51. 17 is the reference quality. libx264 calls it CRF, NVENC calls
    /// it CQ, AMF calls it QP and QSV calls it global quality.
    /// </summary>
    public int Crf { get; init; } = 17;

    /// <summary>
    /// Encoder to prefer. <see cref="VideoHardwareEncoder.Auto"/> probes the machine and uses a
    /// hardware encoder only when it can encode this canvas; an explicit choice that cannot be used
    /// falls back to libx264. Either way the export finishes with a playable H.264 file.
    /// </summary>
    public VideoHardwareEncoder HardwareEncoder { get; init; } = VideoHardwareEncoder.Auto;

    /// <summary>Render parallelism, and the thread count libx264 is given, 1 through 64.</summary>
    public int MaxThreads { get; init; } = 4;

    /// <summary>Frames rendered in parallel and streamed at once, 1 through 64; 8 bounds peak memory.</summary>
    public int BatchSize { get; init; } = 8;

    /// <summary>Optional ffmpeg executable. Empty searches PATH and the common imageio_ffmpeg installs.</summary>
    public string? FfmpegPath { get; init; }

    /// <summary>Resolve video textures before evaluating transforms and shutter samples.</summary>
    public Func<ProjectSnapshot, int, CancellationToken, Task<ProjectSnapshot>>? DecodeSourcesAsync { get; init; }
}

/// <summary>One progress report from <see cref="VideoExportService.ExportMp4Async"/>.</summary>
public sealed record VideoExportProgress
{
    /// <summary>Output frames finished so far; equal to <see cref="TotalFrames"/> while muxing.</summary>
    public required int FramesRendered { get; init; }

    /// <summary>Output frames this export will write.</summary>
    public required int TotalFrames { get; init; }

    /// <summary>
    /// Pipeline stage: <see cref="VideoExportService.StageEncoding"/>, <see cref="VideoExportService.StageFallback"/>,
    /// muxing or completed.
    /// </summary>
    public required string Stage { get; init; }

    /// <summary>Time spent in the export when this report was raised.</summary>
    public required TimeSpan Elapsed { get; init; }

    /// <summary>Completion fraction from 0 to 1.</summary>
    public double Fraction => TotalFrames <= 0 ? 0 : Math.Min(1, FramesRendered / (double)TotalFrames);

    /// <summary>Throughput measured against <see cref="Elapsed"/>.</summary>
    public double FramesPerSecond => Elapsed.TotalSeconds <= 0 ? 0 : FramesRendered / Elapsed.TotalSeconds;
}

/// <summary>The encoded MP4 and what it cost.</summary>
public sealed record VideoExportResult
{
    /// <summary>Absolute path of the finished MP4.</summary>
    public required string OutputPath { get; init; }

    /// <summary>Frames encoded.</summary>
    public required int Frames { get; init; }

    /// <summary>Output frame rate the frames were encoded at.</summary>
    public required int Fps { get; init; }

    /// <summary>Canvas width in pixels.</summary>
    public required int Width { get; init; }

    /// <summary>Canvas height in pixels.</summary>
    public required int Height { get; init; }

    /// <summary>Size of the finished MP4 in bytes.</summary>
    public required long FileSizeBytes { get; init; }

    /// <summary>Whether the soundtrack was muxed over a stream copy of the video.</summary>
    public required bool AudioMuxed { get; init; }

    /// <summary>Wall-clock time for render, encode and mux.</summary>
    public required TimeSpan Elapsed { get; init; }

    /// <summary>Distinct cut boundaries the export protected from motion blur.</summary>
    public required int CutFrames { get; init; }

    /// <summary>
    /// The encoder that actually wrote the video: <c>h264_nvenc</c>, <c>h264_amf</c>,
    /// <c>h264_qsv</c> or <c>libx264</c>. A hardware attempt that failed mid-encode reports
    /// <c>libx264</c> because that is what produced the file.
    /// </summary>
    public required string EncoderUsed { get; init; }

    /// <summary>
    /// Encoded frames per second inside the encoder pass, both attempts included, so a hardware
    /// run and a fallback run can be compared without the mux pass diluting the number.
    /// </summary>
    public required double EffectiveFps { get; init; }

    /// <summary>Playback length of the encoded video.</summary>
    public double DurationSeconds => Fps <= 0 ? 0 : Frames / (double)Fps;

    /// <summary>Average encoded frames per second of wall-clock time.</summary>
    public double FramesPerSecond => Elapsed.TotalSeconds <= 0 ? 0 : Frames / Elapsed.TotalSeconds;
}

/// <summary>
/// Native MP4 export for a whole timeline: batched parallel rendering straight into a streaming
/// hardware or libx264 process, cut-safe shutter-angle motion blur, optional soundtrack muxed
/// without re-encoding the video, live progress and cancellation.
/// </summary>
public static class VideoExportService
{
    /// <summary>Stage reported while frames are rendered and streamed into the encoder.</summary>
    public const string StageEncoding = "encoding";

    /// <summary>Stage reported once when a hardware encoder failed and the pass restarted on libx264.</summary>
    public const string StageFallback = "fallback";

    /// <summary>Stage reported while the soundtrack is muxed over the finished video.</summary>
    public const string StageMuxing = "muxing";

    /// <summary>Stage reported once the destination file is complete.</summary>
    public const string StageCompleted = "completed";

    private const int MaxFps = 120;
    private const int MaxMotionBlurSamples = 16;
    private const int MaxCrf = 51;
    private const int MaxThreads = 64;
    private const int MaxBatchSize = 64;
    private const int DiagnosticChars = 4000;

    private const string Libx264Encoder = "libx264";
    private const string NvencEncoder = "h264_nvenc";
    private const string AmfEncoder = "h264_amf";
    private const string QsvEncoder = "h264_qsv";
    private static readonly string[] HardwareEncoders = [NvencEncoder, AmfEncoder, QsvEncoder];
    private static readonly TimeSpan EncoderProbeTimeout = TimeSpan.FromSeconds(5);

    // One probe per ffmpeg executable and frame size: starting a process is what costs, and a
    // hardware encoder that cannot encode 64x48 may still encode 1080p, so size is part of the key.
    private static readonly ConcurrentDictionary<string, Lazy<Task<IReadOnlySet<string>>>> EncoderProbes =
        new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, Lazy<Task<IReadOnlySet<string>>>> EncoderInventories =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Throws <see cref="ArgumentException"/> naming the first option that cannot be used, so a
    /// caller learns what to fix before any file or process is created.
    /// </summary>
    public static void Validate(VideoExportOptions? options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(options.OutputPath))
            throw new ArgumentException("OutputPath is required and must be an absolute .mp4 path.", nameof(options));
        if (!Path.IsPathRooted(options.OutputPath))
            throw new ArgumentException($"OutputPath '{options.OutputPath}' must be absolute.", nameof(options));
        if (!string.Equals(Path.GetExtension(options.OutputPath), ".mp4", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"OutputPath '{options.OutputPath}' must end in .mp4.", nameof(options));
        if (options.Fps is < 1 or > MaxFps)
            throw new ArgumentException($"Fps must be between 1 and {MaxFps}; {options.Fps} was requested.", nameof(options));
        if (!double.IsFinite(options.ShutterAngleDeg) || options.ShutterAngleDeg is < 0 or > 360)
            throw new ArgumentException($"ShutterAngleDeg must be between 0 and 360; {options.ShutterAngleDeg} was requested.", nameof(options));
        if (options.MotionBlurSamples is < 1 or > MaxMotionBlurSamples)
            throw new ArgumentException($"MotionBlurSamples must be between 1 and {MaxMotionBlurSamples}; {options.MotionBlurSamples} was requested.", nameof(options));
        if (options.Crf is < 0 or > MaxCrf)
            throw new ArgumentException($"Crf must be between 0 and {MaxCrf}; {options.Crf} was requested.", nameof(options));
        if (!Enum.IsDefined(options.HardwareEncoder))
            throw new ArgumentException($"HardwareEncoder must be auto, none, nvenc, amf or qsv; {(int)options.HardwareEncoder} was requested.", nameof(options));
        if (options.MaxThreads is < 1 or > MaxThreads)
            throw new ArgumentException($"MaxThreads must be between 1 and {MaxThreads}; {options.MaxThreads} was requested.", nameof(options));
        if (options.BatchSize is < 1 or > MaxBatchSize)
            throw new ArgumentException($"BatchSize must be between 1 and {MaxBatchSize}; {options.BatchSize} was requested.", nameof(options));
        if (!string.IsNullOrWhiteSpace(options.AudioPath))
        {
            if (!Path.IsPathRooted(options.AudioPath))
                throw new ArgumentException($"AudioPath '{options.AudioPath}' must be absolute.", nameof(options));
            if (!File.Exists(options.AudioPath))
                throw new ArgumentException($"AudioPath '{options.AudioPath}' does not exist.", nameof(options));
        }
    }

    /// <summary>
    /// Every layer clip boundary in the timeline. Motion blur never spans one of these frames, so
    /// a cut cannot average the outgoing shot into the incoming one.
    /// </summary>
    public static IReadOnlySet<int> ResolveCutFrames(ProjectTimeline? timeline)
    {
        var cuts = new SortedSet<int>();
        if (timeline?.Tracks is null) return cuts;
        foreach (var track in timeline.Tracks)
        {
            cuts.Add(track.InFrame);
            cuts.Add(track.OutFrame);
        }
        return cuts;
    }

    /// <summary>
    /// Whether the shutter interval around <paramref name="frame"/> contains a cut boundary.
    /// The interval is open at its start and closed at its end, matching where the discontinuity
    /// actually falls between two frames.
    /// </summary>
    public static bool CrossesCut(IReadOnlySet<int>? cutFrames, double frame, double shutterAngleDeg)
    {
        if (cutFrames is null || cutFrames.Count == 0 || !double.IsFinite(frame)) return false;
        if (!double.IsFinite(shutterAngleDeg) || shutterAngleDeg <= 0) return false;
        double half = Math.Clamp(shutterAngleDeg, 0, 360) / 720.0;
        double start = frame - half, end = frame + half;
        foreach (int cut in cutFrames)
            if (cut > start + 1e-9 && cut <= end + 1e-9) return true;
        return false;
    }

    /// <summary>Frames an export writes for a timeline: duration preserved, not "one output per source frame".</summary>
    public static int CountOutputFrames(int durationFrames, int sourceFps, int outputFps)
    {
        if (durationFrames < 1) throw new ArgumentOutOfRangeException(nameof(durationFrames));
        if (sourceFps is < 1 or > MaxFps) throw new ArgumentOutOfRangeException(nameof(sourceFps));
        if (outputFps is < 1 or > MaxFps) throw new ArgumentOutOfRangeException(nameof(outputFps));
        return Math.Max(1, (int)Math.Round(durationFrames * (double)outputFps / sourceFps, MidpointRounding.AwayFromZero));
    }

    /// <summary>
    /// Resolves the ffmpeg executable, preferring an explicit path, then PATH, then the usual
    /// per-user <c>imageio_ffmpeg</c> installs (the environment the reference render used).
    /// Returns null when nothing is found; an explicit path that does not exist is an error.
    /// </summary>
    public static string? FindFfmpeg(string? explicitPath = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            string candidate = Path.GetFullPath(explicitPath.Trim());
            if (File.Exists(candidate)) return candidate;
            throw new InvalidOperationException($"ffmpeg was not found at '{explicitPath}'. Point FfmpegPath at an existing executable, "
                + "or leave it empty to search PATH and the imageio_ffmpeg installs.");
        }
        foreach (string candidate in FfmpegCandidates())
            if (File.Exists(candidate)) return Path.GetFullPath(candidate);
        return null;
    }

    /// <summary>
    /// Hardware encoders this ffmpeg can really use for a canvas of <paramref name="width"/> by
    /// <paramref name="height"/>: the <c>-encoders</c> inventory is narrowed by a one-frame null
    /// encode per candidate, which is the only answer that accounts for missing drivers, a GPU
    /// that cannot encode this frame size, and a build without the encoder compiled in. Answers are
    /// cached per executable and frame size, so an export probes at most once per size. The
    /// returned set is cached; treat it as immutable.
    /// </summary>
    public static Task<IReadOnlySet<string>> ProbeHardwareEncodersAsync(string ffmpeg, int width, int height)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ffmpeg);
        if (width < 2) throw new ArgumentOutOfRangeException(nameof(width));
        if (height < 2) throw new ArgumentOutOfRangeException(nameof(height));
        string key = ProbeKey(ffmpeg, width, height);
        var probe = EncoderProbes.GetOrAdd(key, _ => new Lazy<Task<IReadOnlySet<string>>>(
            () => ProbeHardwareEncodersCoreAsync(ffmpeg, PaddedSize(width), PaddedSize(height)),
            LazyThreadSafetyMode.ExecutionAndPublication));
        return probe.Value;
    }

    /// <summary>
    /// Forgets every cached hardware probe, so the next export re-tests the machine: a driver, a
    /// GPU or the ffmpeg build can change between exports.
    /// </summary>
    public static void ClearEncoderCache()
    {
        EncoderProbes.Clear();
        EncoderInventories.Clear();
    }

    /// <summary>
    /// The encoder an export should attempt for a canvas of <paramref name="width"/> by
    /// <paramref name="height"/>: <c>libx264</c> for <see cref="VideoHardwareEncoder.None"/>, the
    /// first hardware encoder the probe verifies for that frame size for
    /// <see cref="VideoHardwareEncoder.Auto"/>, and the requested encoder when it works there.
    /// Anything unproven resolves to <c>libx264</c>, never to a failing hardware encoder.
    /// </summary>
    public static async Task<string> SelectEncoderAsync(string ffmpeg, VideoHardwareEncoder requested, int width, int height)
    {
        if (!Enum.IsDefined(requested))
            throw new ArgumentOutOfRangeException(nameof(requested), requested, "Unknown hardware encoder request.");
        if (requested == VideoHardwareEncoder.None) return Libx264Encoder;
        var usable = await ProbeHardwareEncodersAsync(ffmpeg, width, height).ConfigureAwait(false);
        if (requested == VideoHardwareEncoder.Auto)
        {
            foreach (string candidate in HardwareEncoders)
                if (usable.Contains(candidate)) return candidate;
            return Libx264Encoder;
        }
        string name = EncoderName(requested);
        return usable.Contains(name) ? name : Libx264Encoder;
    }

    private static string EncoderName(VideoHardwareEncoder encoder) => encoder switch
    {
        VideoHardwareEncoder.Nvenc => NvencEncoder,
        VideoHardwareEncoder.Amf => AmfEncoder,
        VideoHardwareEncoder.Qsv => QsvEncoder,
        _ => Libx264Encoder,
    };

    /// <summary>Even frame size the encoder receives: odd canvases are padded, never resampled.</summary>
    private static int PaddedSize(int value) => value + (value % 2);

    private static string ProbeKey(string ffmpeg, int width, int height) =>
        ffmpeg + "|" + PaddedSize(width).ToString(CultureInfo.InvariantCulture) + "x"
        + PaddedSize(height).ToString(CultureInfo.InvariantCulture);

    private static async Task<IReadOnlySet<string>> ProbeHardwareEncodersCoreAsync(string ffmpeg, int width, int height)
    {
        var usable = new HashSet<string>(StringComparer.Ordinal);
        IReadOnlySet<string> inventory;
        try
        {
            inventory = await ListedEncodersAsync(ffmpeg).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsProbeFailure(ex))
        {
            return usable; // no inventory means no hardware encoder can be proven to work
        }
        foreach (string encoder in HardwareEncoders)
        {
            if (!inventory.Contains(encoder)) continue;
            try
            {
                if (await EncodesOneFrameAsync(ffmpeg, encoder, width, height).ConfigureAwait(false)) usable.Add(encoder);
            }
            catch (Exception ex) when (IsProbeFailure(ex))
            {
                // Probing is best-effort: a process that cannot be started is an unusable encoder.
            }
        }
        return usable;
    }

    /// <summary>Encoder names ffmpeg reports, cached per executable because the build cannot change at runtime.</summary>
    private static Task<IReadOnlySet<string>> ListedEncodersAsync(string ffmpeg)
    {
        var inventory = EncoderInventories.GetOrAdd(ffmpeg, executable => new Lazy<Task<IReadOnlySet<string>>>(
            () => ReadEncoderInventoryAsync(executable), LazyThreadSafetyMode.ExecutionAndPublication));
        return inventory.Value;
    }

    private static async Task<IReadOnlySet<string>> ReadEncoderInventoryAsync(string ffmpeg)
    {
        using var process = StartProcess(ffmpeg, ["-hide_banner", "-nostdin", "-encoders"], redirectInput: false, redirectOutput: true);
        Task<string> listing = process.StandardOutput.ReadToEndAsync();
        Task<string> diagnostics = process.StandardError.ReadToEndAsync();
        try
        {
            await process.WaitForExitAsync().ConfigureAwait(false);
        }
        catch
        {
            TryKill(process);
            await DrainAsync(diagnostics).ConfigureAwait(false);
            throw;
        }
        string inventory = await listing.ConfigureAwait(false);
        await DrainAsync(diagnostics).ConfigureAwait(false);
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"ffmpeg -encoders failed with exit code {process.ExitCode}.");
        return ParseEncoders(inventory);
    }

    /// <summary>
    /// Encoder names from <c>ffmpeg -encoders</c>: six capability characters, a space, then the
    /// name. The first character is the media type (V, A or S); the remaining flags describe
    /// threading and experimental support and are not part of the name.
    /// </summary>
    private static IReadOnlySet<string> ParseEncoders(string inventory)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (string line in inventory.Split('\n'))
        {
            string[] parts = line.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2 || parts[0].Length != 6) continue;
            if (parts[0][0] is not ('V' or 'A' or 'S')) continue;
            string name = parts[1];
            if (name.Length > 1 && name.All(character => char.IsLetterOrDigit(character) || character is '_' or '-'))
                names.Add(name);
        }
        return names;
    }

    /// <summary>
    /// A one-frame null encode at the export's frame size with the same encoder options the export
    /// passes: the encoder initializes, accepts the options and accepts the frame size. Cheaper than
    /// discovering the same failure after rendering a batch of real frames.
    /// </summary>
    private static async Task<bool> EncodesOneFrameAsync(string ffmpeg, string encoder, int width, int height)
    {
        var arguments = new List<string>
        {
            "-hide_banner", "-loglevel", "error", "-nostdin",
            "-f", "lavfi", "-i",
            "color=c=black:s=" + width.ToString(CultureInfo.InvariantCulture) + "x" + height.ToString(CultureInfo.InvariantCulture) + ":r=1",
            "-frames:v", "1",
        };
        arguments.AddRange(EncoderArguments(encoder, 17, 4));
        arguments.AddRange(["-f", "null", "-"]);
        using var process = StartProcess(ffmpeg, arguments, redirectInput: false, redirectOutput: true);
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        Task<string> diagnostics = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(EncoderProbeTimeout);
        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            await DrainAsync(output).ConfigureAwait(false);
            await DrainAsync(diagnostics).ConfigureAwait(false);
            return false;
        }
        await DrainAsync(output).ConfigureAwait(false);
        await DrainAsync(diagnostics).ConfigureAwait(false);
        return process.ExitCode == 0;
    }

    private static bool IsProbeFailure(Exception ex) =>
        ex is InvalidOperationException or IOException or Win32Exception or UnauthorizedAccessException or NotSupportedException;

    /// <summary>
    /// Renders the timeline and writes <paramref name="options"/>'s MP4. Frames are rendered in
    /// parallel batches and streamed into ffmpeg, so peak memory stays near one batch; frames whose
    /// shutter interval crosses a cut render with a single crisp sample. A hardware encoder is used
    /// only when the machine can encode this canvas with it, and a hardware failure mid-encode
    /// restarts the pass on libx264: the result names the encoder that really wrote the file.
    /// </summary>
    /// <exception cref="InvalidOperationException">ffmpeg failed; the message carries its stderr tail.</exception>
    /// <exception cref="OperationCanceledException">The caller cancelled; no partial files are left behind.</exception>
    public static Task<VideoExportResult> ExportMp4Async(
        ProjectSnapshot snapshot,
        VideoExportOptions options,
        IProgress<VideoExportProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        ExportCoreAsync(snapshot, options, progress, cancellationToken, forcedEncoder: null);

    /// <summary>
    /// The export itself. <paramref name="forcedEncoder"/> is a test seam for the automatic
    /// libx264 restart: an encoder name that cannot run proves the fallback path end to end without
    /// depending on the machine's GPU.
    /// </summary>
    internal static async Task<VideoExportResult> ExportCoreAsync(
        ProjectSnapshot snapshot,
        VideoExportOptions options,
        IProgress<VideoExportProgress>? progress,
        CancellationToken cancellationToken,
        string? forcedEncoder)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        Validate(options);
        cancellationToken.ThrowIfCancellationRequested();

        if (snapshot.Manifest.Timeline is not { } timeline)
            throw new InvalidOperationException("This project has no timeline. Set animation duration and frame rate before exporting video.");
        int width = snapshot.Manifest.Width, height = snapshot.Manifest.Height;
        if (width < 2 || height < 2)
            throw new InvalidOperationException($"The canvas is {width}x{height}; a video needs at least 2 pixels per side.");

        int totalFrames = CountOutputFrames(timeline.DurationFrames, timeline.FramesPerSecond, options.Fps);
        string ffmpeg = FindFfmpeg(options.FfmpegPath)
            ?? throw new InvalidOperationException("ffmpeg was not found. Put it on PATH, pass FfmpegPath, or install the imageio_ffmpeg Python package.");
        cancellationToken.ThrowIfCancellationRequested();
        string encoderUsed = forcedEncoder
            ?? await SelectEncoderAsync(ffmpeg, options.HardwareEncoder, width, height).ConfigureAwait(false);
        var cutFrames = ResolveCutFrames(timeline);
        string outputPath = Path.GetFullPath(options.OutputPath);
        string folder = Path.GetDirectoryName(outputPath)
            ?? throw new ArgumentException($"OutputPath '{options.OutputPath}' has no folder.", nameof(options));
        Directory.CreateDirectory(folder);
        string? audioPath = string.IsNullOrWhiteSpace(options.AudioPath) ? null : Path.GetFullPath(options.AudioPath);
        // The video pass writes a sibling partial file only when a mux pass follows, so the
        // destination is swapped in once and never left half-written.
        string? partialVideo = audioPath is null ? null
            : Path.Combine(folder, $".{Path.GetFileNameWithoutExtension(outputPath)}.video.{Guid.NewGuid():N}.mp4");
        string videoPath = partialVideo ?? outputPath;
        var stopwatch = Stopwatch.StartNew();
        var encodeStopwatch = Stopwatch.StartNew();
        try
        {
            try
            {
                await EncodeFramesAsync(snapshot, options, ffmpeg, videoPath, width, height, totalFrames,
                    timeline.FramesPerSecond, cutFrames, progress, stopwatch, encoderUsed, cancellationToken).ConfigureAwait(false);
            }
            catch (InvalidOperationException) when (!string.Equals(encoderUsed, Libx264Encoder, StringComparison.Ordinal))
            {
                // A hardware encoder can pass the probe and still fail on real frames: the canvas may
                // be smaller than the encoder allows, the GPU may reset, or another process may hold
                // the session. Restart the pass on libx264 so the caller gets a finished movie
                // instead of an error; encoding progress restarts with the pass.
                encoderUsed = Libx264Encoder;
                TryDelete(videoPath);
                progress?.Report(new VideoExportProgress
                {
                    FramesRendered = 0, TotalFrames = totalFrames, Stage = StageFallback, Elapsed = stopwatch.Elapsed,
                });
                await EncodeFramesAsync(snapshot, options, ffmpeg, videoPath, width, height, totalFrames,
                    timeline.FramesPerSecond, cutFrames, progress, stopwatch, encoderUsed, cancellationToken).ConfigureAwait(false);
            }
            encodeStopwatch.Stop();
            if (partialVideo is not null && audioPath is not null)
            {
                progress?.Report(new VideoExportProgress
                {
                    FramesRendered = totalFrames, TotalFrames = totalFrames, Stage = StageMuxing, Elapsed = stopwatch.Elapsed,
                });
                await MuxAudioAsync(ffmpeg, partialVideo, audioPath, outputPath, cancellationToken).ConfigureAwait(false);
            }
        }
        catch
        {
            TryDelete(partialVideo);
            TryDelete(outputPath); // a failed export never leaves a truncated MP4 behind
            throw;
        }
        finally
        {
            TryDelete(partialVideo);
        }

        var file = new FileInfo(outputPath);
        if (!file.Exists) throw new InvalidOperationException($"ffmpeg finished but did not write '{outputPath}'.");
        if (file.Length <= 0) throw new InvalidOperationException($"ffmpeg finished but '{outputPath}' is empty.");

        stopwatch.Stop();
        var result = new VideoExportResult
        {
            OutputPath = outputPath, Frames = totalFrames, Fps = options.Fps, Width = width, Height = height,
            FileSizeBytes = file.Length, AudioMuxed = audioPath is not null, Elapsed = stopwatch.Elapsed,
            CutFrames = cutFrames.Count, EncoderUsed = encoderUsed,
            EffectiveFps = encodeStopwatch.Elapsed.TotalSeconds <= 0 ? 0 : totalFrames / encodeStopwatch.Elapsed.TotalSeconds,
        };
        progress?.Report(new VideoExportProgress
        {
            FramesRendered = totalFrames, TotalFrames = totalFrames, Stage = StageCompleted, Elapsed = stopwatch.Elapsed,
        });
        return result;
    }

    private static async Task EncodeFramesAsync(
        ProjectSnapshot snapshot,
        VideoExportOptions options,
        string ffmpeg,
        string videoPath,
        int width,
        int height,
        int totalFrames,
        int sourceFps,
        IReadOnlySet<int> cutFrames,
        IProgress<VideoExportProgress>? progress,
        Stopwatch stopwatch,
        string encoder,
        CancellationToken cancellationToken)
    {
        using var process = StartProcess(ffmpeg, EncodeArguments(width, height, options, videoPath,
            audioFollows: !string.IsNullOrWhiteSpace(options.AudioPath), encoder: encoder), redirectInput: true);
        var standardError = process.StandardError.ReadToEndAsync();
        try
        {
            using (var input = process.StandardInput.BaseStream)
            {
                var batch = Array.Empty<byte[]>();
                int batchSize = options.DecodeSourcesAsync is null ? options.BatchSize : 1;
                for (int start = 0; start < totalFrames; start += batchSize)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int count = Math.Min(batchSize, totalFrames - start);
                    var current = snapshot;
                    if (options.DecodeSourcesAsync is { } decode)
                    {
                        int host = Math.Min(snapshot.Manifest.Timeline!.DurationFrames-1, (int)((long)start*sourceFps/options.Fps));
                        current = await decode(snapshot, host, cancellationToken);
                    }
                    if (batch.Length < count) batch = new byte[count][];
                    Parallel.For(0, count,
                        new ParallelOptions { MaxDegreeOfParallelism = options.MaxThreads, CancellationToken = cancellationToken },
                        index =>
                        {
                            double sourceFrame = (start + index) * (double)sourceFps / options.Fps;
                            batch[index] = RenderFrame(current, sourceFrame, options, cutFrames);
                        });
                    for (int index = 0; index < count; index++)
                        await input.WriteAsync(batch[index], cancellationToken);
                    progress?.Report(new VideoExportProgress
                    {
                        FramesRendered = Math.Min(totalFrames, start + count), TotalFrames = totalFrames,
                        Stage = StageEncoding, Elapsed = stopwatch.Elapsed,
                    });
                    // Frames are the largest live allocations here; drop the batch so one export
                    // does not carry a multi-gigabyte heap for a long timeline.
                    Array.Clear(batch);
                    if ((start / options.BatchSize) % 8 == 7) GC.Collect(2, GCCollectionMode.Optimized, false);
                }
                await input.FlushAsync(cancellationToken);
            }
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            TryKill(process);
            throw new InvalidOperationException($"ffmpeg video encoding failed: {Diagnostic(await DrainAsync(standardError))}", ex);
        }
        catch
        {
            TryKill(process);
            await DrainAsync(standardError);
            throw new OperationCanceledException(cancellationToken);
        }

        string stderr = await standardError;
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"ffmpeg video encoding failed with exit code {process.ExitCode}: {Diagnostic(stderr)}");
    }

    private static async Task MuxAudioAsync(string ffmpeg, string videoPath, string audioPath, string outputPath, CancellationToken cancellationToken)
    {
        using var process = StartProcess(ffmpeg,
        [
            "-y", "-hide_banner", "-nostdin",
            "-i", videoPath,
            "-i", audioPath,
            "-map", "0:v:0", "-map", "1:a:0",
            "-c:v", "copy", "-c:a", "aac", "-b:a", "192k",
            "-movflags", "+faststart",
            outputPath,
        ], redirectInput: false);
        var standardError = process.StandardError.ReadToEndAsync();
        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            await DrainAsync(standardError);
            throw;
        }
        string stderr = await standardError;
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"ffmpeg audio mux failed with exit code {process.ExitCode}: {Diagnostic(stderr)}");
    }

    /// <summary>Raw RGBA bytes for one output frame, with alpha resolved against black.</summary>
    private static byte[] RenderFrame(ProjectSnapshot snapshot, double sourceFrame, VideoExportOptions options, IReadOnlySet<int> cutFrames)
    {
        bool blur = options.ShutterAngleDeg >= 1 && options.MotionBlurSamples > 1
            && !CrossesCut(cutFrames, sourceFrame, options.ShutterAngleDeg);
        var surface = blur
            ? ShutterMotionBlurRenderer.RenderFrameAt(snapshot, sourceFrame, options.ShutterAngleDeg, options.MotionBlurSamples)
            : new CanvasCompositor(AnimationEvaluator.EvaluateAt(snapshot, sourceFrame)).Render();
        if (surface.Stride == surface.Width * 4) return surface.Pixels;
        var packed = new byte[surface.Width * 4 * surface.Height];
        for (int row = 0; row < surface.Height; row++)
            Buffer.BlockCopy(surface.Pixels, row * surface.Stride, packed, row * surface.Width * 4, surface.Width * 4);
        return packed;
    }

    private static IEnumerable<string> EncodeArguments(int width, int height, VideoExportOptions options, string videoPath,
        bool audioFollows, string encoder)
    {
        yield return "-y";
        yield return "-hide_banner";
        yield return "-nostdin";
        yield return "-f";
        yield return "rawvideo";
        yield return "-pix_fmt";
        yield return "rgba";
        yield return "-s";
        yield return $"{width}x{height}";
        yield return "-r";
        yield return options.Fps.ToString(CultureInfo.InvariantCulture);
        yield return "-i";
        yield return "pipe:0";
        yield return "-an";
        if (width % 2 != 0 || height % 2 != 0)
        {
            // 4:2:0 output needs even sides; pad odd canvases without resampling.
            yield return "-vf";
            yield return "pad=ceil(iw/2)*2:ceil(ih/2)*2";
        }
        foreach (string argument in EncoderArguments(encoder, options.Crf, options.MaxThreads)) yield return argument;
        yield return "-pix_fmt";
        yield return "yuv420p";
        if (!audioFollows)
        {
            yield return "-movflags";
            yield return "+faststart";
        }
        yield return videoPath;
    }

    /// <summary>
    /// Encoder-specific quality and threading options. libx264 keeps the validated reference
    /// settings; each hardware encoder gets the equivalent constant-quality mode its API exposes.
    /// </summary>
    private static IEnumerable<string> EncoderArguments(string encoder, int crf, int threads)
    {
        yield return "-c:v";
        yield return encoder;
        string quality = crf.ToString(CultureInfo.InvariantCulture);
        switch (encoder)
        {
            case Libx264Encoder:
                yield return "-preset";
                yield return "fast";
                yield return "-crf";
                yield return quality;
                yield return "-threads";
                yield return threads.ToString(CultureInfo.InvariantCulture);
                yield return "-x264-params";
                yield return "rc-lookahead=10";
                break;
            case NvencEncoder:
                yield return "-preset";
                yield return "p5";
                yield return "-rc";
                yield return "vbr";
                yield return "-cq";
                yield return quality;
                yield return "-b:v";
                yield return "0";
                break;
            case AmfEncoder:
                yield return "-quality";
                yield return "balanced";
                yield return "-rc";
                yield return "cqp";
                yield return "-qp_i";
                yield return quality;
                yield return "-qp_p";
                yield return quality;
                break;
            case QsvEncoder:
                yield return "-preset";
                yield return "fast";
                yield return "-global_quality";
                yield return quality;
                break;
        }
    }

    private static Process StartProcess(string ffmpeg, IEnumerable<string> arguments, bool redirectInput, bool redirectOutput = false)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = ffmpeg,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = redirectInput,
            RedirectStandardOutput = redirectOutput,
            RedirectStandardError = true,
        };
        foreach (string argument in arguments) startInfo.ArgumentList.Add(argument);
        try
        {
            return Process.Start(startInfo) ?? throw new InvalidOperationException($"ffmpeg could not be started from '{ffmpeg}'.");
        }
        catch (Win32Exception ex)
        {
            throw new InvalidOperationException($"ffmpeg could not be started from '{ffmpeg}': {ex.Message}", ex);
        }
    }

    private static IEnumerable<string> FfmpegCandidates()
    {
        string executable = OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";
        foreach (string entry in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string candidate;
            try { candidate = Path.Combine(entry.Trim().Trim('"'), executable); }
            catch (ArgumentException) { continue; }
            yield return candidate;
        }
        foreach (string binary in ImageioFfmpegBinaries()) yield return binary;
    }

    /// <summary>
    /// Per-user Python installs that carry <c>imageio_ffmpeg</c>: the package ships a static
    /// ffmpeg build in <c>imageio_ffmpeg/binaries</c>, which is how the reference render found one
    /// on a machine with no ffmpeg on PATH.
    /// </summary>
    private static IEnumerable<string> ImageioFfmpegBinaries()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        foreach (string root in new[] { Path.Combine(local, "Programs", "Python"), Path.Combine(roaming, "Python") })
        {
            foreach (string install in Directories(root, "Python3*"))
            {
                foreach (string binary in Binaries(Path.Combine(install, "Lib", "site-packages"))) yield return binary;
                foreach (string binary in Binaries(Path.Combine(install, "site-packages"))) yield return binary;
            }
        }
    }

    private static string[] Directories(string path, string pattern)
    {
        if (!Directory.Exists(path)) return [];
        try { return Directory.GetDirectories(path, pattern); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    private static string[] Binaries(string sitePackages)
    {
        string directory = Path.Combine(sitePackages, "imageio_ffmpeg", "binaries");
        if (!Directory.Exists(directory)) return [];
        try
        {
            var binaries = Directory.GetFiles(directory, OperatingSystem.IsWindows() ? "ffmpeg*.exe" : "ffmpeg*");
            Array.Sort(binaries, StringComparer.OrdinalIgnoreCase);
            Array.Reverse(binaries); // newest packaged build first
            return binaries;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>Last few thousand characters of ffmpeg output; the useful part is at the end.</summary>
    private static string Diagnostic(string stderr)
    {
        string text = stderr.Trim();
        if (text.Length == 0) return "ffmpeg wrote no diagnostics.";
        return text.Length <= DiagnosticChars ? text : "…" + text[^DiagnosticChars..];
    }

    private static async Task<string> DrainAsync(Task<string> read)
    {
        try { return await read; }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { return ""; }
    }

    private static void TryKill(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or Win32Exception) { }
    }

    private static void TryDelete(string? path)
    {
        if (string.IsNullOrEmpty(path)) return;
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
