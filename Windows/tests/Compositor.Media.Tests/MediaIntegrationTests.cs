using Compositor.Core;
using Xunit;

namespace Compositor.Media.Tests;

public sealed class MediaIntegrationTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "framestage-media", "中文素材 路径", Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }

    [Fact]
    public async Task MixedExportDecodesSourceTimeBeforeApplyingAnimation()
    {
        Directory.CreateDirectory(root);
        var tools = FfmpegTools.Find();
        string source = Path.Combine(root, "motion-input.mp4");
        await tools.RunAsync(false, ["-v", "error", "-f", "lavfi", "-i", "color=c=red:s=96x64:r=24:d=1",
            "-f", "lavfi", "-i", "color=c=blue:s=96x64:r=24:d=1", "-filter_complex",
            "[0:v][1:v]concat=n=2:v=1:a=0[v]", "-map", "[v]", "-c:v", "libx264", source], default);
        var input = await FfmpegMedia.ImportAsync(tools, source, Path.Combine(root, "in"), default);
        var doc = EditorDocument.Create(96, 64);
        doc.SetAnimationSettings(48, 24, false);
        var layer = doc.ImportMedia(input.Asset, input.Path, input.Poster, 0)!;
        Assert.True(doc.SetAnimationKeys(layer.Id, 0, new Dictionary<AnimationProperty, double> { [AnimationProperty.ScaleX] = .75 }));
        using var provider = new MediaFrameProvider(tools);
        var options = new VideoExportOptions { OutputPath = Path.Combine(root, "out.mp4"),
            Fps = 24, HardwareEncoder = VideoHardwareEncoder.None, FfmpegPath = tools.Ffmpeg,
            DecodeSourcesAsync = provider.DecodeSourcesAsync, ShutterAngleDeg = 0 };
        await VideoExportService.ExportMp4Async(doc.CaptureSave().Snapshot, options);
        var output = await FfmpegMedia.ImportAsync(tools, options.OutputPath, Path.Combine(root, "out"), default);
        using var thumbs = new MediaThumbnails(tools);
        var red = await thumbs.ReadAsync(output.Asset, output.Path, 0, default);
        var blue = await thumbs.ReadAsync(output.Asset, output.Path, TimeSpan.TicksPerSecond * 3 / 2, default);
        int center = red.Width/2*4;
        Assert.True(red.Pixels[center] > 220 && blue.Pixels[center+2] > 220);
        Assert.True(Math.Abs(red.Pixels[center] - blue.Pixels[center]) +
            Math.Abs(red.Pixels[center + 1] - blue.Pixels[center + 1]) +
            Math.Abs(red.Pixels[center + 2] - blue.Pixels[center + 2]) > 30);
    }

    [Fact]
    public async Task ProbeUsesUtf8EvenWhenWindowsConsoleUsesALegacyCodePage()
    {
        Directory.CreateDirectory(root); var tools = FfmpegTools.Find(); string source = Path.Combine(root, "中文.mp4");
        await tools.RunAsync(false, ["-v", "error", "-f", "lavfi", "-i", "color=c=red:s=32x24:r=24:d=1", "-c:v", "libx264", source], CancellationToken.None);
        var previous = Console.OutputEncoding;
        try
        {
            System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
            Console.OutputEncoding = System.Text.Encoding.GetEncoding(936);
            var imported = await FfmpegMedia.ImportAsync(tools, source, Path.Combine(root, "staging"), CancellationToken.None);
            Assert.Equal(32, imported.Asset.Width);
        }
        finally { Console.OutputEncoding = previous; }
    }

    [Fact]
    public async Task WaveformPeaksRepresentSoundAndSilenceWithBoundedStorage()
    {
        Directory.CreateDirectory(root); var tools = FfmpegTools.Find(); string source = Path.Combine(root, "wave.wav");
        await tools.RunAsync(false, ["-v", "error", "-f", "lavfi", "-i", "sine=frequency=440:duration=1", "-f", "lavfi", "-i", "anullsrc=r=48000:cl=mono:d=1",
            "-filter_complex", "[0:a][1:a]concat=n=2:v=0:a=1[a]", "-map", "[a]", source], CancellationToken.None);
        float[] peaks = await AudioWaveform.ReadAsync(tools, source, TimeSpan.FromSeconds(2), 256, CancellationToken.None);
        Assert.Equal(256, peaks.Length); Assert.True(peaks.Take(100).Max() > .1f);
        Assert.True(peaks.Skip(180).Max() < .001f);
    }

    [Fact]
    public async Task TimelineThumbnailsSeekTheSourceAndStaySmall()
    {
        Directory.CreateDirectory(root); var tools = FfmpegTools.Find(); string source = Path.Combine(root, "filmstrip.mp4");
        await tools.RunAsync(false, ["-v", "error", "-f", "lavfi", "-i", "color=c=red:s=640x360:r=24:d=1", "-f", "lavfi", "-i", "color=c=blue:s=640x360:r=24:d=1",
            "-filter_complex", "[0:v][1:v]concat=n=2:v=1:a=0[v]", "-map", "[v]", "-c:v", "libx264", "-threads", "2", source], CancellationToken.None);
        var imported = await FfmpegMedia.ImportAsync(tools, source, Path.Combine(root, "staging"), CancellationToken.None);
        using var thumbnails = new MediaThumbnails(tools);
        var red = await thumbnails.ReadAsync(imported.Asset, imported.Path, 0, CancellationToken.None);
        var blue = await thumbnails.ReadAsync(imported.Asset, imported.Path, TimeSpan.TicksPerSecond * 3 / 2, CancellationToken.None);
        Assert.Equal((192, 108), (red.Width, red.Height));
        Assert.True(red.Pixels[0] > 230 && red.Pixels[2] < 10);
        Assert.True(blue.Pixels[2] > 230 && blue.Pixels[0] < 10, "A trimmed clip must show its source time, not the original poster.");
        using var canceled = new CancellationTokenSource(); canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => thumbnails.ReadAsync(imported.Asset, imported.Path, 0, canceled.Token));
    }

    [Fact]
    public async Task RealVideoDecodesSequentiallyReusesTheProcessAndSurvivesSaveReopen()
    {
        Directory.CreateDirectory(root); var tools = FfmpegTools.Find(); string source = Path.Combine(root, "two-colors.mp4");
        await tools.RunAsync(false, ["-y", "-f", "lavfi", "-i", "color=c=red:s=96x64:r=24:d=1", "-f", "lavfi", "-i", "color=c=blue:s=96x64:r=24:d=1",
            "-f", "lavfi", "-i", "sine=frequency=440:duration=2", "-filter_complex", "[0:v][1:v]concat=n=2:v=1:a=0[v]", "-map", "[v]", "-map", "2:a",
            "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", source], CancellationToken.None);
        var imported = await FfmpegMedia.ImportAsync(tools, source, Path.Combine(root, "staging"), CancellationToken.None);
        Assert.True(imported.Asset.HasAudio); Assert.Equal(96, imported.Asset.Width);
        var doc = EditorDocument.Create(96, 64); doc.SetAnimationSettings(48, 24, false);
        var clip = doc.ImportMedia(imported.Asset, imported.Path, imported.Poster, 0)!;
        var snapshot = doc.CaptureSave().Snapshot;
        using var frames = new MediaFrameProvider(tools, byteBudget: 96 * 64 * 4 * 4);
        for (int i = 0; i < 12; i++)
        {
            var frame = await frames.EvaluateAsync(snapshot, i, 1280, CancellationToken.None);
            Assert.True(frame.Images[clip.Id].Pixels[0] > 230); Assert.True(frame.Images[clip.Id].Pixels[2] < 10);
        }
        Assert.Equal(1, frames.ProcessStarts); Assert.True(frames.CachedBytes <= frames.ByteBudget);
        var blue = await frames.EvaluateAsync(snapshot, 36, 1280, CancellationToken.None);
        Assert.True(blue.Images[clip.Id].Pixels[2] > 230);
        Assert.Equal(2, frames.ProcessStarts);
        string package = Path.Combine(root, "Movie.comp"); await ProjectStore.SaveAsync(snapshot, package);
        var loaded = await ProjectStore.LoadAsync(package);
        var reopened = await frames.EvaluateAsync(loaded, 36, 1280, CancellationToken.None);
        Assert.Equal(blue.Images[clip.Id].Pixels, reopened.Images[clip.Id].Pixels);
        Assert.True(doc.SetAnimationClip(clip.Id, 0, 48));
        var right = doc.SplitMediaClip(clip.Id, 24)!;
        Assert.NotNull(doc.DetachMediaAudio(clip.Id));
        Assert.Equal(2, MediaExporter.AudioTracks(doc.Snapshot).Count());
        string output = Path.Combine(root, "edited.mp4");
        await MediaExporter.ExportAsync(tools, doc.CaptureSave().Snapshot, output, null, CancellationToken.None);
        string info = await tools.RunAsync(true, ["-v", "error", "-show_streams", "-of", "json", output], CancellationToken.None);
        Assert.Contains("\"codec_type\": \"audio\"", info);
        var exported = await FfmpegMedia.ImportAsync(tools, output, Path.Combine(root, "export-check"), CancellationToken.None);
        var check = EditorDocument.Create(96, 64); check.SetAnimationSettings(48, 24, false);
        var checkLayer = check.ImportMedia(exported.Asset, exported.Path, exported.Poster, 0)!;
        var last = await frames.EvaluateAsync(check.CaptureSave().Snapshot, 36, 1280, CancellationToken.None);
        Assert.True(last.Images[checkLayer.Id].Pixels[2] > 225);
        string pcm = Path.Combine(root, "late-audio.raw");
        await tools.RunAsync(false, ["-v", "error", "-i", output, "-ss", "1.5", "-t", "0.3", "-ar", "48000", "-ac", "1", "-f", "f32le", pcm], CancellationToken.None);
        byte[] bytes = await File.ReadAllBytesAsync(pcm); double energy = 0;
        for (int i = 0; i < bytes.Length; i += 4) { float sample = BitConverter.ToSingle(bytes, i); energy += sample * sample; }
        Assert.True(Math.Sqrt(energy / (bytes.Length / 4)) > .02, "The second split must retain audible audio from the same source; PCM bytes=" + bytes.Length);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task SharedSourcesReuseOneDecodedFrameEvenWithoutAnLruBudget(long budget)
    {
        Directory.CreateDirectory(root); var tools = FfmpegTools.Find(); string source = Path.Combine(root, "shared.mp4");
        await tools.RunAsync(false, ["-v", "error", "-f", "lavfi", "-i", "color=c=red:s=32x24:r=24:d=1",
            "-f", "lavfi", "-i", "color=c=blue:s=32x24:r=24:d=1", "-filter_complex", "[0:v][1:v]concat=n=2:v=1:a=0[v]",
            "-map", "[v]", "-c:v", "libx264", "-threads", "2", source], CancellationToken.None);
        var imported = await FfmpegMedia.ImportAsync(tools, source, Path.Combine(root, "staging"), CancellationToken.None);
        var document = EditorDocument.Create(32, 24);
        var first = document.ImportMedia(imported.Asset, imported.Path, imported.Poster, 0)!;
        var second = document.AddMediaClip(imported.Asset.Id, imported.Poster, 0)!;
        var third = document.AddMediaClip(imported.Asset.Id, imported.Poster, 0)!;
        using var frames = new MediaFrameProvider(tools, budget);
        for (int frame = 0; frame < 3; frame++)
        {
            var evaluated = await frames.EvaluateAsync(document.CaptureSave().Snapshot, frame, 32, CancellationToken.None);
            Assert.Same(evaluated.Images[first.Id], evaluated.Images[second.Id]);
            Assert.Same(evaluated.Images[first.Id], evaluated.Images[third.Id]);
            Assert.Equal(1, frames.ProcessStarts);
            Assert.True(frames.CachedBytes <= budget);
        }

        Assert.True(document.SetAnimationClip(second.Id, 24, 48));
        Assert.True(document.ShiftAnimationTrack(second.Id, -24));
        var offset = await frames.EvaluateAsync(document.CaptureSave().Snapshot, 0, 32, CancellationToken.None);
        Assert.True(offset.Images[first.Id].Pixels[0] > 230);
        Assert.True(offset.Images[second.Id].Pixels[2] > 230);
        Assert.NotSame(offset.Images[first.Id], offset.Images[second.Id]);
    }

    [Fact]
    public async Task ReviewRangeOnlyRendersRequestedFramesAndTrimsTheMixedAudio()
    {
        Directory.CreateDirectory(root);
        var tools = FfmpegTools.Find();
        string source = Path.Combine(root, "timing.wav");
        await tools.RunAsync(false, ["-v", "error", "-f", "lavfi", "-i", "anullsrc=r=48000:cl=mono:d=1",
            "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000:duration=1",
            "-filter_complex", "[0:a][1:a]concat=n=2:v=0:a=1[a]", "-map", "[a]", source], CancellationToken.None);

        var imported = await FfmpegMedia.ImportAsync(tools, source, Path.Combine(root, "staging"), CancellationToken.None);
        var doc = EditorDocument.Create(64, 48);
        Assert.True(doc.SetAnimationSettings(60, 30, false));
        Assert.NotNull(doc.ImportMedia(imported.Asset, imported.Path, imported.Poster, 0));
        var visited = new List<int>();
        string output = Path.Combine(root, "section.mp4");
        await MediaExporter.ExportAsync(tools, doc.CaptureSave().Snapshot, output, null, CancellationToken.None,
            (snapshot, frame, _) => { visited.Add(frame); return Task.FromResult(snapshot); }, inFrame: 32, outFrame: 44);
        Assert.Equal(Enumerable.Range(32, 12), visited);
        string info = await tools.RunAsync(true, ["-v", "error", "-select_streams", "v:0", "-count_frames",
            "-show_entries", "stream=nb_read_frames", "-of", "csv=p=0", output], CancellationToken.None);
        Assert.Equal("12", info.Trim());
        float[] peaks = await AudioWaveform.ReadAsync(tools, output, TimeSpan.FromSeconds(.4), 32, CancellationToken.None);
        Assert.True(peaks.Take(16).Max() > .05f, "The review clip must include the tone from the original timeline range.");
    }
}
