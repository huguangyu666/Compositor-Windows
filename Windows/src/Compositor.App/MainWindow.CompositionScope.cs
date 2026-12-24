using Compositor.Core;

namespace Compositor.App;

public sealed partial class MainWindow
{
    private ProjectSnapshot? compositionScopeSource, compositionScopeView;
    private Guid? compositionScopeGroup;
    private long compositionScopeFrame;
    private ProjectManifest? timelineRowsManifest;
    private List<ProjectLayerRecord> timelineRows = [];
    private int timelineRowsRevision;
    private Guid? SourceEditingGroup => sourceEditingReturn is { } source && document?.Snapshot.Manifest.Layers
        .FirstOrDefault(layer => layer.Id == source.Layer)?.IsGroupOrFalse == true ? source.Layer : null;

    private ProjectSnapshot SourceEditingSnapshot(ProjectSnapshot source)
    {
        if (SourceEditingGroup is not { } group) return source;
        if (!ReferenceEquals(compositionScopeSource, source) || compositionScopeGroup != group || compositionScopeFrame != frameRevision)
        {
            compositionScopeSource = source; compositionScopeGroup = group; compositionScopeFrame = frameRevision;
            compositionScopeView = CompositionPreview.Scope(source, group);
        }
        return compositionScopeView!;
    }

    private List<ProjectLayerRecord> TimelineRows
    {
        get
        {
            if (document is not { } owner) return [];
            var manifest = owner.Snapshot.Manifest;
            if (!editingWorkspace) return manifest.Layers;
            if (!ReferenceEquals(timelineRowsManifest, manifest) || timelineRowsRevision != compositionContentRevision)
            {
                timelineRowsManifest = manifest; timelineRowsRevision = compositionContentRevision;
                var byId = manifest.Layers.ToDictionary(layer => layer.Id);
                var clips = new HashSet<Guid>();
                foreach (var track in manifest.Timeline?.Tracks ?? [])
                {
                    if (!byId.TryGetValue(track.LayerId, out var root)) continue;
                    for (int depth = 0; depth < 64 && root.ParentId is { } parent && byId.TryGetValue(parent, out var ancestor); depth++) root = ancestor;
                    if (root.Id == track.LayerId || root.IsVisible != false) clips.Add(root.Id);
                }
                timelineRows = manifest.Layers.Where(layer => layer.ParentId is null && clips.Contains(layer.Id)).ToList();
            }
            return timelineRows;
        }
    }

    private Guid? TimelineClipRoot(Guid? id)
    {
        if (!editingWorkspace || id is null || document is null) return id;
        var layers = document.Snapshot.Manifest.Layers;
        for (int depth = 0; depth < 64; depth++)
        {
            if (layers.FirstOrDefault(layer => layer.Id == id)?.ParentId is not { } parent) break;
            id = parent;
        }
        return id;
    }
}
