using System.Diagnostics;
using Xunit;

namespace Compositor.Core.Tests;

public sealed class VideoExportServiceTests : IDisposable
{
    // Next to the test assembly: a sandboxed or read-only %TEMP% must not decide whether the
    // export pipeline can be tested, and the folder is still unique per test instance.
    private readonly string root = Path.Combine(AppContext.BaseDirectory, "video-export-tests", "中文 输出 目录", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
            string? parent = Path.GetDirectoryName(root);
            if (parent is not null && Directory.Exists(parent) && !Directory.EnumerateFileSystemEntries(parent).Any())
                Directory.Delete(parent, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static EditorDocument Scene(int durationFrames, int framesPerSecond)
    {
        var scene = EditorDocument.Create(64, 48);
        Assert.True(scene.SetAnimationSettings(durationFrames, framesPerSecond, loop: false));
        return scene;
    }

    private static string Ffmpeg() => VideoExportService.FindFfmpeg()
        ?? throw new InvalidOperationException("These tests need ffmpeg: install it on PATH or install the imageio_ffmpeg Python package.");

    private sealed class Recorder : IProgress<VideoExportProgress>
    {
        private readonly List<VideoExportProgress> reports = [];
        public IReadOnlyList<VideoExportProgress> Reports { get { lock (reports) return [.. reports]; } }
        public void Report(VideoExportProgress value) { lock (reports) reports.Add(value); }
    }

    private static async Task RunAsync(string ffmpeg, params string[] arguments)
    {
        var startInfo = new ProcessStartInfo { FileName = ffmpeg, UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (string argument in arguments) startInfo.ArgumentList.Add(argument);
        using var process = Process.Start(startInfo) ?? throw new IOException("ffmpeg could not be started.");
        string error = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, error);
    }

    /// <summary>ffmpeg describes its inputs on stderr even when it is only asked to probe.</summary>
    private static async Task<string> InspectAsync(string ffmpeg, string path)
    {
        var startInfo = new ProcessStartInfo { FileName = ffmpeg, UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (string argument in new[] { "-hide_banner", "-i", path }) startInfo.ArgumentList.Add(argument);
        using var process = Process.Start(startInfo) ?? throw new IOException("ffmpeg could not be started.");
        string description = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return description;
    }

    [Fact]
    public void OptionsAreRefusedBeforeAnyFileOrProcessIsTouched()
    {
        string output = Path.Combine(root, "options.mp4");
        VideoExportService.Validate(new VideoExportOptions { OutputPath = output });
        Assert.Throws<ArgumentNullException>(() => VideoExportService.Validate(null));
        Assert.Throws<ArgumentException>(() => VideoExportService.Validate(new() { OutputPath = "" }));
        Assert.Throws<ArgumentException>(() => VideoExportService.Validate(new() { OutputPath = "relative.mp4" }));
        Assert.Throws<ArgumentException>(() => VideoExportService.Validate(new() { OutputPath = Path.Combine(root, "options.mov") }));
        Assert.Throws<ArgumentException>(() => VideoExportService.Validate(new() { OutputPath = output, Fps = 0 }));
        Assert.Throws<ArgumentException>(() => VideoExportService.Validate(new() { OutputPath = output, Fps = 121 }));
        Assert.Throws<ArgumentException>(() => VideoExportService.Validate(new() { OutputPath = output, ShutterAngleDeg = -1 }));
        Assert.Throws<ArgumentException>(() => VideoExportService.Validate(new() { OutputPath = output, ShutterAngleDeg = 400 }));
        Assert.Throws<ArgumentException>(() => VideoExportService.Validate(new() { OutputPath = output, MotionBlurSamples = 0 }));
        Assert.Throws<ArgumentException>(() => VideoExportService.Validate(new() { OutputPath = output, Crf = 52 }));
        Assert.Throws<ArgumentException>(() => VideoExportService.Validate(new() { OutputPath = output, MaxThreads = 0 }));
        Assert.Throws<ArgumentException>(() => VideoExportService.Validate(new() { OutputPath = output, BatchSize = 0 }));
        Assert.Throws<ArgumentException>(() => VideoExportService.Validate(new() { OutputPath = output, HardwareEncoder = (VideoHardwareEncoder)99 }));
        Assert.Throws<ArgumentException>(() => VideoExportService.Validate(new() { OutputPath = output, AudioPath = Path.Combine(root, "missing.wav") }));
        VideoExportService.Validate(new() { OutputPath = output, HardwareEncoder = VideoHardwareEncoder.None });
        Assert.False(Directory.Exists(root));
    }

    [Fact]
    public void CutFramesComeFromEveryTrackBoundaryAndProtectTheShutterSpan()
    {
        var scene = Scene(120, 30);
        var background = scene.Snapshot.Manifest.Layers[0].Id;
        var overlay = scene.AddBlankLayer()!.Id;
        Assert.True(scene.SetAnimationClip(background, 10, 40));
        Assert.True(scene.SetAnimationClip(overlay, 40, 90));

        var cuts = VideoExportService.ResolveCutFrames(scene.Snapshot.Manifest.Timeline);
        Assert.Equal(new[] { 10, 40, 90 }, cuts.OrderBy(frame => frame));
        Assert.Empty(VideoExportService.ResolveCutFrames(null));

        Assert.True(VideoExportService.CrossesCut(cuts, 39.9, 140));
        Assert.True(VideoExportService.CrossesCut(cuts, 40, 4));
        Assert.False(VideoExportService.CrossesCut(cuts, 30, 140));
        Assert.False(VideoExportService.CrossesCut(cuts, 39.9, 0));
        Assert.False(VideoExportService.CrossesCut(new HashSet<int>(), 39.9, 140));
    }

    [Fact]
    public void OutputFrameCountPreservesDurationAtHigherRates()
    {
        Assert.Equal(1626, VideoExportService.CountOutputFrames(813, 30, 60));
        Assert.Equal(10, VideoExportService.CountOutputFrames(10, 60, 60));
        Assert.Equal(30, VideoExportService.CountOutputFrames(60, 60, 30));
        Assert.Throws<ArgumentOutOfRangeException>(() => VideoExportService.CountOutputFrames(0, 30, 60));
    }

    [Fact]
    public void FfmpegResolutionHonorsAnExplicitPathAndRejectsAMissingOne()
    {
        string discovered = Ffmpeg();
        Assert.True(File.Exists(discovered));
        Assert.Equal(Path.GetFullPath(discovered), VideoExportService.FindFfmpeg(discovered));

        string missing = Path.Combine(root, "not-ffmpeg.exe");
        var error = Assert.Throws<InvalidOperationException>(() => VideoExportService.FindFfmpeg(missing));
        Assert.Contains(missing, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HardwareEncoderProbeIsCachedPerExecutableAndFrameSize()
    {
        string ffmpeg = Ffmpeg();
        VideoExportService.ClearEncoderCache();
        var first = await VideoExportService.ProbeHardwareEncodersAsync(ffmpeg, 256, 144);
        var second = await VideoExportService.ProbeHardwareEncodersAsync(ffmpeg, 256, 144);

        // The second await must answer from the cache, not start probing processes again.
        Assert.Same(first, second);
        Assert.DoesNotContain("libx264", first);
        Assert.All(first, encoder => Assert.Contains(encoder, new[] { "h264_nvenc", "h264_amf", "h264_qsv" }));

        VideoExportService.ClearEncoderCache();
        Assert.NotSame(first, await VideoExportService.ProbeHardwareEncodersAsync(ffmpeg, 256, 144));
    }

    [Fact]
    public async Task EncoderChoiceFollowsTheVerifiedProbeAndFallsBackToLibx264()
    {
        string ffmpeg = Ffmpeg();
        VideoExportService.ClearEncoderCache();
        var usable = await VideoExportService.ProbeHardwareEncodersAsync(ffmpeg, 256, 144);

        Assert.Equal("libx264", await VideoExportService.SelectEncoderAsync(ffmpeg, VideoHardwareEncoder.None, 256, 144));
        Assert.Equal(usable.Contains("h264_nvenc") ? "h264_nvenc" : "libx264",
            await VideoExportService.SelectEncoderAsync(ffmpeg, VideoHardwareEncoder.Nvenc, 256, 144));
        Assert.Equal(usable.Contains("h264_amf") ? "h264_amf" : "libx264",
            await VideoExportService.SelectEncoderAsync(ffmpeg, VideoHardwareEncoder.Amf, 256, 144));
        Assert.Equal(usable.Contains("h264_qsv") ? "h264_qsv" : "libx264",
            await VideoExportService.SelectEncoderAsync(ffmpeg, VideoHardwareEncoder.Qsv, 256, 144));

        string preferred = usable.Contains("h264_nvenc") ? "h264_nvenc"
            : usable.Contains("h264_amf") ? "h264_amf"
            : usable.Contains("h264_qsv") ? "h264_qsv"
            : "libx264";
        Assert.Equal(preferred, await VideoExportService.SelectEncoderAsync(ffmpeg, VideoHardwareEncoder.Auto, 256, 144));
    }

    [Fact]
    public async Task HardwareEncoderThatFailsWhileEncodingRestartsThePassOnLibx264()
    {
        string output = Path.Combine(root, "hardware fallback.mp4");
        var recorder = new Recorder();
        // An encoder name no ffmpeg can resolve fails the first pass exactly like a driver that
        // refuses to initialize; that failure must become a libx264 movie, never an export error.
        var result = await VideoExportService.ExportCoreAsync(Scene(10, 60).Snapshot,
            new VideoExportOptions { OutputPath = output, Fps = 60, HardwareEncoder = VideoHardwareEncoder.Nvenc },
            recorder, CancellationToken.None, forcedEncoder: "h264_not_a_real_encoder");

        Assert.Equal("libx264", result.EncoderUsed);
        Assert.True(result.EffectiveFps > 0);
        Assert.Contains(recorder.Reports, report => report.Stage == VideoExportService.StageFallback);
        Assert.Equal(VideoExportService.StageCompleted, recorder.Reports[^1].Stage);
        Assert.True(File.Exists(output));
        Assert.Equal(result.FileSizeBytes, new FileInfo(output).Length);
        Assert.DoesNotContain(Directory.GetFiles(root),
            path => Path.GetFileName(path).Contains(".video.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SoftwareExportAlwaysUsesLibx264()
    {
        string output = Path.Combine(root, "software.mp4");
        var result = await VideoExportService.ExportMp4Async(Scene(10, 60).Snapshot,
            new VideoExportOptions { OutputPath = output, Fps = 60, HardwareEncoder = VideoHardwareEncoder.None });

        Assert.Equal("libx264", result.EncoderUsed);
        Assert.True(result.EffectiveFps > 0);
        Assert.True(double.IsFinite(result.EffectiveFps));
        Assert.True(File.Exists(output));
    }

    [Fact]
    public async Task AutomaticChoiceExportsWithTheEncoderTheProbeVerified()
    {
        string ffmpeg = Ffmpeg();
        var scene = EditorDocument.Create(320, 240);
        Assert.True(scene.SetAnimationSettings(10, 60, loop: false));
        string expected = await VideoExportService.SelectEncoderAsync(
            ffmpeg, VideoHardwareEncoder.Auto, scene.Snapshot.Manifest.Width, scene.Snapshot.Manifest.Height);

        string output = Path.Combine(root, "automatic.mp4");
        var result = await VideoExportService.ExportMp4Async(scene.Snapshot,
            new VideoExportOptions { OutputPath = output, Fps = 60 });

        // The probe can still be beaten by a busy GPU, so a libx264 restart is a valid outcome.
        Assert.Contains(result.EncoderUsed, new[] { expected, "libx264" });
        Assert.True(result.EffectiveFps > 0);
        Assert.Contains("Video: h264", await InspectAsync(ffmpeg, output), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ExportsTenFrameSixtyFpsMp4ThatIsNotAnEmptyFile()
    {
        var scene = Scene(10, 60);
        string output = Path.Combine(root, "nested", "ten frames 60fps.mp4");
        var recorder = new Recorder();
        // Software is pinned so the report sequence stays exactly one per batch on every machine.
        var result = await VideoExportService.ExportMp4Async(scene.Snapshot,
            new VideoExportOptions { OutputPath = output, Fps = 60, HardwareEncoder = VideoHardwareEncoder.None }, recorder);

        Assert.Equal((60, 10), (result.Fps, result.Frames));
        Assert.Equal((64, 48), (result.Width, result.Height));
        Assert.False(result.AudioMuxed);
        Assert.Equal(10 / 60.0, result.DurationSeconds, 6);
        Assert.True(result.FileSizeBytes > 0);
        Assert.Equal("libx264", result.EncoderUsed);
        Assert.True(result.EffectiveFps > 0);

        var file = new FileInfo(output);
        Assert.True(file.Exists);
        Assert.Equal(result.FileSizeBytes, file.Length);
        using var stream = File.OpenRead(output);
        var header = new byte[12];
        stream.ReadExactly(header);
        Assert.Equal("ftyp", System.Text.Encoding.ASCII.GetString(header, 4, 4));

        Assert.Equal(3, recorder.Reports.Count);
        Assert.Equal(VideoExportService.StageEncoding, recorder.Reports[0].Stage);
        Assert.Equal(VideoExportService.StageCompleted, recorder.Reports[^1].Stage);
        Assert.Equal(10, recorder.Reports[^1].FramesRendered);
        Assert.Equal(1, recorder.Reports[^1].Fraction);
    }

    [Fact]
    public async Task SoundtrackIsMuxedOverAStreamCopyAndThePartialVideoIsDeleted()
    {
        string ffmpeg = Ffmpeg();
        Directory.CreateDirectory(root);
        string audio = Path.Combine(root, "voice over.wav");
        await RunAsync(ffmpeg, "-y", "-hide_banner", "-f", "lavfi", "-i", "sine=frequency=440:duration=1", audio);

        string output = Path.Combine(root, "with audio.mp4");
        var result = await VideoExportService.ExportMp4Async(Scene(10, 60).Snapshot,
            new VideoExportOptions { OutputPath = output, Fps = 60, AudioPath = audio });

        Assert.True(result.AudioMuxed);
        Assert.True(File.Exists(output));
        string streams = await InspectAsync(ffmpeg, output);
        Assert.Contains("Video: h264", streams, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Audio: aac", streams, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Directory.GetFiles(root),
            path => Path.GetFileName(path).Contains(".video.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CancellationLeavesNoPartialFiles()
    {
        string output = Path.Combine(root, "cancelled.mp4");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => VideoExportService.ExportMp4Async(
            Scene(10, 60).Snapshot, new VideoExportOptions { OutputPath = output }, cancellationToken: cancelled.Token));
        Assert.False(File.Exists(output));
        Assert.False(Directory.Exists(root));
    }
}
