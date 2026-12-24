using Compositor.Core;
using Windows.Media.Audio;
using Windows.Media.MediaProperties;
using Windows.Media.Render;
using Windows.Storage;

namespace Compositor.Media;

/// <summary>Native file decoders mixed by Windows' audio graph. Graph samples drive the playback clock.</summary>
public sealed class MediaAudioPlayback : IDisposable
{
    private readonly AudioGraph graph;
    private readonly List<(LayerAnimationTrack Track, AudioFileInputNode Node)> nodes = [];
    private readonly ProjectTimeline timeline;
    private readonly int startFrame;
    private bool disposed;
    private readonly object sync = new();
    private double previousTime = -1;
    public double ElapsedSeconds => graph.CompletedQuantumCount * (double)graph.SamplesPerQuantum / graph.EncodingProperties.SampleRate;

    private MediaAudioPlayback(AudioGraph graph, ProjectTimeline timeline, int startFrame)
    { this.graph = graph; this.timeline = timeline; this.startFrame = startFrame; }

    public static async Task<MediaAudioPlayback?> CreateAsync(ProjectSnapshot snapshot, int startFrame, CancellationToken cancellation)
    {
        var tracks = MediaExporter.AudioTracks(snapshot).ToArray();
        if (tracks.Length == 0) return null;
        if (tracks.Length > 64) throw new IOException("Live audio currently supports up to 64 clip nodes. Export supports the full timeline.");
        var encoding = AudioEncodingProperties.CreatePcm(48000, 2, 32); encoding.Subtype = MediaEncodingSubtypes.Float;
        var result = await AudioGraph.CreateAsync(new AudioGraphSettings(AudioRenderCategory.Media)
        { EncodingProperties = encoding, QuantumSizeSelectionMode = QuantumSizeSelectionMode.LowestLatency, MaxPlaybackSpeedFactor = Math.Max(1, tracks.Max(track => track.Media!.Speed)) });
        if (result.Status != AudioGraphCreationStatus.Success) throw new IOException("Audio output is unavailable: " + result.Status);
        var playback = new MediaAudioPlayback(result.Graph, snapshot.Manifest.Timeline!, startFrame);
        try
        {
            var output = await result.Graph.CreateDeviceOutputNodeAsync();
            if (output.Status != AudioDeviceNodeCreationStatus.Success) throw new IOException("Audio device is unavailable: " + output.Status);
            foreach (var track in tracks)
            {
                cancellation.ThrowIfCancellationRequested();
                var file = await StorageFile.GetFileFromPathAsync(snapshot.MediaFiles[track.Media!.AssetId]);
                var input = await result.Graph.CreateFileInputNodeAsync(file);
                if (input.Status != AudioFileNodeCreationStatus.Success) throw new IOException("Windows could not decode this audio stream: " + file.Name);
                var node = input.FileInputNode; node.Stop(); node.AddOutgoingConnection(output.DeviceOutputNode);
                if (track.Media.Speed != 1) node.PlaybackSpeedFactor = track.Media.Speed;
                playback.nodes.Add((track, node));
            }
            cancellation.ThrowIfCancellationRequested();
            result.Graph.QuantumStarted += playback.OnQuantumStarted;
            return playback;
        }
        catch { playback.Dispose(); throw; }
    }

    private readonly HashSet<Guid> active = [];
    private void OnQuantumStarted(AudioGraph sender, object args)
    {
        lock (sync) UpdateQuantum();
    }
    private void UpdateQuantum()
    {
        if (disposed) return;
        double time = startFrame + ElapsedSeconds * timeline.FramesPerSecond;
        if (timeline.Loop) time %= timeline.DurationFrames;
        if (time < previousTime) { foreach (var (_, node) in nodes) node.Stop(); active.Clear(); }
        previousTime = time;
        foreach (var (track, node) in nodes)
        {
            var clip = track.Media!; bool playing = time >= track.InFrame && time < track.OutFrame;
            if (playing)
            {
                if (active.Add(track.LayerId))
                { node.Seek(TimeSpan.FromTicks(clip.SourceInTicks + (long)((time - track.InFrame) * TimeSpan.TicksPerSecond / timeline.FramesPerSecond * clip.Speed))); node.Start(); }
                double gain = clip.Volume;
                if (clip.FadeInFrames > 0) gain *= Math.Clamp((time - track.InFrame) / clip.FadeInFrames, 0, 1);
                if (clip.FadeOutFrames > 0) gain *= Math.Clamp((track.OutFrame - time) / clip.FadeOutFrames, 0, 1);
                node.OutgoingGain = gain;
            }
            else if (active.Remove(track.LayerId)) node.Stop();
        }
    }
    public void Start() => graph.Start();
    public void Dispose()
    {
        lock (sync) { if (disposed) return; disposed = true; }
        graph.QuantumStarted -= OnQuantumStarted; graph.Stop(); graph.Dispose();
    }
}
