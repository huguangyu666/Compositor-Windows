namespace Compositor.Core;

public sealed partial class EditorDocument
{
    public ProjectLayerRecord? InsertComposition(EditorDocument source, string name, int startFrame, int durationFrames, bool asClip = true, Guid? parentId = null)
    {
        var edit = PrepareCompositionInsert(source, name, startFrame, durationFrames, out var inserted, asClip, parentId);
        return edit?.Commit() == true ? Snapshot.Manifest.Layers.FirstOrDefault(layer => layer.Id == inserted) : null;
    }

    public AutomationEdit? PrepareCompositionInsert(EditorDocument source, string name, int startFrame, int durationFrames, out Guid? insertedLayer, bool asClip = true, Guid? parentId = null)
    {
        insertedLayer = null;
        if (ReferenceEquals(source, this) || ActiveTextDraft is not null || source.ActiveTextDraft is not null
            || string.IsNullOrWhiteSpace(name) || name.Length > 4096 || startFrame < 0 || durationFrames < 1
            || (long)startFrame + durationFrames > ProjectTimeline.MaxFrames
            || source.Snapshot.Manifest.Timeline is not null || source.Snapshot.Manifest.Media is { Count: > 0 }
            || source.Snapshot.Manifest.Layers.Count == 0 || source.Snapshot.Manifest.Layers.Any(layer => layer.WebScene is not null)) return null;
        Guid? inserted = null;
        try
        {
            var edit = PrepareAutomation(draft =>
            {
                var manifest = source.Snapshot.Manifest;
                var roots = manifest.Layers.Where(layer => layer.ParentId is null).Select(layer => layer.Id).ToArray();
                var pictured = manifest.Layers.Where(layer => !layer.IsGroupOrFalse).ToArray();
                var anchor = roots.Length == 1 || pictured.Length == 0 ? manifest.Layers.First(layer => layer.Id == roots[0]).Transform.Center
                    : new PointD((pictured.Min(layer => layer.Transform.Origin.X) + pictured.Max(layer => layer.Transform.Origin.X + layer.Transform.Size.Width)) / 2,
                        (pictured.Min(layer => layer.Transform.Origin.Y) + pictured.Max(layer => layer.Transform.Origin.Y + layer.Transform.Size.Height)) / 2);
                var center = new PointD(anchor.X + (draft.Snapshot.Manifest.Width - manifest.Width) / 2d,
                    anchor.Y + (draft.Snapshot.Manifest.Height - manifest.Height) / 2d);
                draft.Snapshot.Manifest.Version = Math.Max(draft.Snapshot.Manifest.Version, manifest.Version);
                var mapping = draft.ImportLayersFrom(source, roots, center) ?? throw new ArgumentException("The composition exceeds the layer or pixel budget.");
                var group = draft.GroupLayers(roots.Select(id => mapping[id])) ?? throw new ArgumentException("The composition cannot be grouped.");
                group.Name = draft.UniqueName(name);
                group.BlendMode = LayerBlendMode.Normal;
                if (parentId is { } parent)
                {
                    if (draft.Find(parent) is not { IsGroupOrFalse: true } || !draft.CanEditLayer(parent, LayerLocks.None)) throw new ArgumentException("Invalid composition parent.");
                    group.ParentId = parent;
                }
                int fps = draft.Snapshot.Manifest.Timeline?.FramesPerSecond ?? 24;
                int frames = Math.Max(draft.Snapshot.Manifest.Timeline?.DurationFrames ?? 0, startFrame + durationFrames);
                if (asClip)
                {
                    var timeline = draft.Snapshot.Manifest.Timeline?.Clone() ?? new ProjectTimeline { FramesPerSecond = fps };
                    timeline.DurationFrames = frames;
                    draft.Snapshot.Manifest.Timeline = timeline; draft.Snapshot.Manifest.Version = Math.Max(12, draft.Snapshot.Manifest.Version);
                    if (!draft.SetAnimationClip(group.Id, startFrame, startFrame + durationFrames)) throw new ArgumentException("Invalid composition clip range.");
                }
                inserted = group.Id;
            }, "InsertComposition");
            insertedLayer = inserted;
            return edit;
        }
        catch (ArgumentException) { return null; }
    }
}
