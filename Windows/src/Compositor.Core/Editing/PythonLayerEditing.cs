namespace Compositor.Core;

public sealed partial class EditorDocument
{
    public PythonLayer? PythonFor(Guid id) => Snapshot.Images.GetValueOrDefault(id)?.Python;

    public ProjectLayerRecord? PutPythonLayer(PythonLayer source, Guid? target, string name, int start)
    {
        var manifest = Snapshot.Manifest;
        if (ActiveTextDraft is not null || Snapshot.Images.Where(p => p.Key != target)
            .Sum(p => p.Value.Python?.Bytes ?? 0) + source.Bytes > PythonLayer.MaxBytes) return null;
        ProjectLayerRecord layer;
        if (target is { } id)
        {
            if (Find(id) is not { } existing || PythonFor(id) is not { } previous ||
                !CanEditLayer(id, LayerLocks.Pixels | LayerLocks.Transparency) ||
                previous.Poster.Width != source.Poster.Width || previous.Poster.Height != source.Poster.Height ||
                previous.Count != source.Count || previous.Fps != source.Fps) return null;
            BeginChange(operation: nameof(PutPythonLayer));
            layer = existing;
        }
        else
        {
            var timeline = manifest.Timeline ?? new ProjectTimeline { FramesPerSecond = source.Fps, DurationFrames = 1 };
            int count = (source.Count * timeline.FramesPerSecond + source.Fps - 1) / source.Fps;
            if (LayerCount >= Limits.MaxLayers || string.IsNullOrWhiteSpace(name) ||
                start < 0 || start > ProjectTimeline.MaxFrames - count) return null;
            var key = Guid.NewGuid();
            layer = new() { Id = key, Name = UniqueName(name), IsVisible = true,
                ImageFile = ProjectValidator.Uuid(key) + ".png",
                Transform = new() { Origin = new(0, 0), Size = new(source.Poster.Width, source.Poster.Height) } };
            BeginChange(operation: nameof(PutPythonLayer));
            manifest.Layers.Add(layer);
            manifest.Version = Math.Max(12, manifest.Version);
            timeline.DurationFrames = Math.Max(timeline.DurationFrames, start + count);
            timeline.Tracks.Add(new() { LayerId = key, InFrame = start, OutFrame = start + count });
            manifest.Timeline = timeline;
        }
        manifest.ActiveLayerId = layer.Id;
        Snapshot = new() { Manifest = manifest, Masks = Snapshot.Masks, MediaFiles = Snapshot.MediaFiles,
            Images = new Dictionary<Guid, Surface>(Snapshot.Images) { [layer.Id] = source.Poster } };
        EndChange();
        return layer;
    }
}
