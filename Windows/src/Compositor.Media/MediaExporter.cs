using Compositor.Core;
using System.Globalization;

namespace Compositor.Media;

public static class MediaExporter
{
    public static IEnumerable<LayerAnimationTrack> AudioTracks(ProjectSnapshot snapshot)
    {
        var byId = snapshot.Manifest.Layers.ToDictionary(layer => layer.Id);
        foreach (var track in snapshot.Manifest.Timeline?.Tracks ?? [])
        {
            if (track.Media is not { Muted: false, Volume: > 0 } clip || snapshot.Manifest.Media?.FirstOrDefault(asset => asset.Id == clip.AssetId)?.HasAudio != true) continue;
            Guid? id = track.LayerId; bool visible = true;
            while (id is { } current && byId.TryGetValue(current, out var layer)) { visible &= layer.IsVisible; id = layer.ParentId; }
            if (visible) yield return track;
        }
    }

    public static async Task ExportAsync(FfmpegTools tools, ProjectSnapshot snapshot, string output, IProgress<int>? progress, CancellationToken cancellation,
        Func<ProjectSnapshot, int, CancellationToken, Task<ProjectSnapshot>>? evaluateDynamicLayers = null, int inFrame = 0, int? outFrame = null)
    {
        var timeline = snapshot.Manifest.Timeline ?? throw new ArgumentException("Create a timeline first.");
        int end = outFrame ?? timeline.DurationFrames;
        if (inFrame < 0 || end > timeline.DurationFrames || inFrame >= end)
            throw new ArgumentOutOfRangeException(nameof(inFrame), "Choose a nonempty frame range inside the timeline.");
        bool partial = inFrame != 0 || end != timeline.DurationFrames;
        int length = end - inFrame;
        output = Path.GetFullPath(output); Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        string temporary = Path.Combine(Path.GetDirectoryName(output)!, $".{Path.GetFileNameWithoutExtension(output)}.{Guid.NewGuid():N}.mp4");
        var args = new List<string> { "-hide_banner", "-loglevel", "error", "-threads", "2", "-f", "rawvideo", "-pixel_format", "rgba",
            "-video_size", $"{snapshot.Manifest.Width}x{snapshot.Manifest.Height}", "-framerate", timeline.FramesPerSecond.ToString(CultureInfo.InvariantCulture), "-i", "pipe:0" };
        var audio = AudioTracks(snapshot).Where(track => track.OutFrame > inFrame && track.InFrame < end).ToArray(); var filters = new List<string>();
        for (int i = 0; i < audio.Length; i++)
        {
            var track = audio[i]; var clip = track.Media!;
            args.AddRange(["-i", snapshot.MediaFiles[clip.AssetId]]);
            var tempo = new List<string>(); double rate = clip.Speed;
            while (rate > 2) { tempo.Add("atempo=2"); rate /= 2; }
            while (rate < .5) { tempo.Add("atempo=0.5"); rate *= 2; }
            tempo.Add("atempo=" + rate.ToString("R", CultureInfo.InvariantCulture));
            string chain = $"[{i + 1}:a:0]atrim=start={FfmpegTools.Seconds(clip.SourceInTicks)}:end={FfmpegTools.Seconds(clip.SourceTicksAt(track, track.OutFrame, timeline.FramesPerSecond))},asetpts=PTS-STARTPTS,"
                + string.Join(',', tempo) + ",aresample=48000,volume=" + clip.Volume.ToString("R", CultureInfo.InvariantCulture);
            string Seconds(int frames) => (frames / (decimal)timeline.FramesPerSecond).ToString("0.0000000", CultureInfo.InvariantCulture);
            if (clip.FadeInFrames > 0) chain += $",afade=t=in:st=0:d={Seconds(clip.FadeInFrames)}";
            if (clip.FadeOutFrames > 0) chain += $",afade=t=out:st={Seconds(track.OutFrame - track.InFrame - clip.FadeOutFrames)}:d={Seconds(clip.FadeOutFrames)}";
            long delay = (long)track.InFrame * 48000 / timeline.FramesPerSecond;
            filters.Add(chain + $",adelay={delay}S:all=1[a{i}]");
        }
        if (audio.Length > 0)
        {
            // Mixed clips may begin with delay on the first input. Derive output PTS from
            // emitted samples, independent of input ordering and encoder timestamp sentinels.
            string trim = partial
                ? $",atrim=start_sample={(long)inFrame * 48000 / timeline.FramesPerSecond}:end_sample={(long)end * 48000 / timeline.FramesPerSecond}"
                : "";
            filters.Add(string.Concat(Enumerable.Range(0, audio.Length).Select(i => $"[a{i}]"))
                + $"amix=inputs={audio.Length}:normalize=0:dropout_transition=0{trim},asetpts=N/SR/TB[a]");
            args.AddRange(["-filter_complex", string.Join(';', filters), "-map", "0:v:0", "-map", "[a]", "-c:a", "aac", "-b:a", "192k", "-ar", "48000", "-ac", "2"]);
        }
        else args.AddRange(["-map", "0:v:0", "-an"]);
        args.AddRange(["-vf", "pad=ceil(iw/2)*2:ceil(ih/2)*2", "-c:v", "libx264", "-preset", "veryfast", "-crf", "18", "-threads", "2", "-pix_fmt", "yuv420p",
            "-t", (length / (decimal)timeline.FramesPerSecond).ToString("0.0000000", CultureInfo.InvariantCulture), "-movflags", "+faststart", "-y", temporary]);
        using var process = tools.Start(false, args, input: true);
        using var stop = cancellation.Register(() => FfmpegTools.Kill(process));
        var error = FfmpegTools.ReadBoundedAsync(process.StandardError, 65_536);
        var stdout = FfmpegTools.ReadBoundedAsync(process.StandardOutput, 4096);
        try
        {
            using var frames = new MediaFrameProvider(tools, byteBudget: 0); var compositor = new CanvasCompositor(snapshot);
            for (int frame = inFrame; frame < end; frame++)
            {
                cancellation.ThrowIfCancellationRequested();
                var evaluated = await frames.EvaluateAsync(snapshot, frame, Math.Max(snapshot.Manifest.Width, snapshot.Manifest.Height), cancellation);
                if (evaluateDynamicLayers is not null) evaluated = await evaluateDynamicLayers(evaluated, frame, cancellation);
                else if (snapshot.Manifest.Layers.Any(layer => layer.WebScene is not null)) throw new NotSupportedException("Web scene export requires the browser renderer.");
                compositor.SetSnapshot(evaluated);
                var pixels = compositor.Render();
                await process.StandardInput.BaseStream.WriteAsync(pixels.Pixels, cancellation);
                int completed = frame - inFrame + 1;
                if (completed == 1 || (completed - 1) % 6 == 0 || completed == length) progress?.Report(completed);
            }
            process.StandardInput.Close(); await process.WaitForExitAsync(cancellation); await stdout;
            if (process.ExitCode != 0) throw new IOException("Video export failed: " + await error);
            cancellation.ThrowIfCancellationRequested(); File.Move(temporary, output, overwrite: true);
        }
        catch
        {
            FfmpegTools.Kill(process); await process.WaitForExitAsync(CancellationToken.None);
            if (File.Exists(temporary)) File.Delete(temporary); throw;
        }
    }
}
