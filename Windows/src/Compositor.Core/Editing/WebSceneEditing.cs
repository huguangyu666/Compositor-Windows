namespace Compositor.Core;

public sealed partial class EditorDocument
{
    public ProjectLayerRecord? AddWebScene(WebSceneSource source, Surface poster, string name)
    {
        if (!ValidWebPoster(source, poster) || string.IsNullOrWhiteSpace(name) || LayerCount >= Limits.MaxLayers) return null;
        BeginChange(operation: nameof(AddWebScene));
        var manifest = Snapshot.Manifest; var id = Guid.NewGuid();
        var layer = new ProjectLayerRecord { Id = id, Name = UniqueName(name), IsVisible = true, WebScene = source,
            ImageFile = ProjectValidator.Uuid(id) + ".png", Transform = new() { Origin = new(0, 0), Size = new(source.Width, source.Height) } };
        int insertion = manifest.ActiveLayerId is { } active ? manifest.Layers.FindIndex(l => l.Id == active) + 1 : manifest.Layers.Count;
        manifest.Layers.Insert(Math.Min(insertion, manifest.Layers.Count), layer); manifest.ActiveLayerId = id;
        manifest.Version = Math.Max(16, manifest.Version);
        Snapshot = new() { Manifest = manifest, Images = new Dictionary<Guid, Surface>(Snapshot.Images) { [id] = poster }, Masks = Snapshot.Masks };
        EndChange(); return layer;
    }

    public bool UpdateWebScene(Guid id, WebSceneSource source, Surface poster)
    {
        if (Find(id) is not { WebScene: not null } layer || !ValidWebPoster(source, poster)
            || !CanEditLayer(id, LayerLocks.Pixels | LayerLocks.Transparency)) return false;
        if (layer.WebScene == source && ReferenceEquals(Snapshot.Images.GetValueOrDefault(id), poster)) return false;
        BeginChange(operation: nameof(UpdateWebScene)); layer.WebScene = source;
        Snapshot = new() { Manifest = Snapshot.Manifest, Images = new Dictionary<Guid, Surface>(Snapshot.Images) { [id] = poster }, Masks = Snapshot.Masks };
        EndChange(); return true;
    }

    public bool RasterizeWebScene(Guid id, Surface? rendered = null)
    {
        if (Find(id) is not { WebScene: { } source } layer || !CanEditLayer(id, LayerLocks.Pixels | LayerLocks.Transparency)
            || rendered is not null && !ValidWebPoster(source, rendered)) return false;
        BeginChange(operation: nameof(RasterizeWebScene)); layer.WebScene = null;
        if (rendered is not null) Snapshot = new() { Manifest = Snapshot.Manifest,
            Images = new Dictionary<Guid, Surface>(Snapshot.Images) { [id] = rendered }, Masks = Snapshot.Masks };
        EndChange(); return true;
    }

    private static bool ValidWebPoster(WebSceneSource source, Surface poster) => source.IsValid && poster.Width == source.Width && poster.Height == source.Height;
}
