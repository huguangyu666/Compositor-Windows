namespace Compositor.Core;

public sealed partial class EditorDocument
{
    /// <summary>Publish prepared layers and mesh in one Undo; existing editable layers are retained.</summary>
    public Guid ImportClothAnimation(Surface background, Surface foreground, MeshAnimationClip mesh, string name)
        => ImportMeshAnimation(background, foreground, mesh, name, "Cloth", "ClothAnimation", null);

    private Guid ImportMeshAnimation(Surface background, Surface foreground, MeshAnimationClip mesh, string name,
        string foregroundName, string operation, Guid? parent)
    {
        ArgumentNullException.ThrowIfNull(background); ArgumentNullException.ThrowIfNull(foreground); ArgumentNullException.ThrowIfNull(mesh);
        if (ActiveTextDraft is not null || !mesh.IsValid || string.IsNullOrWhiteSpace(name)
            || background.Width != Snapshot.Manifest.Width || background.Height != Snapshot.Manifest.Height
            || foreground.Width != background.Width || foreground.Height != background.Height)
            throw new ArgumentException("The prepared mesh does not match the document.");
        if (parent is { } scope && (Find(scope)?.IsGroupOrFalse != true || !CanEditLayer(scope, LayerLocks.Pixels, branch: true)))
            throw new ArgumentException("The target composition is unavailable or locked.");
        var manifest = ManifestJson.Deserialize(ManifestJson.Serialize(Snapshot.Manifest));
        var originals = new ProjectLayerRecord { Id = Guid.NewGuid(), ParentId = parent, Name = "Original artwork", IsGroup = true, IsVisible = false,
            Transform = new() { Size = new(background.Width, background.Height) } };
        foreach (var layer in manifest.Layers.Where(layer => layer.ParentId == parent)) layer.ParentId = originals.Id;
        manifest.Layers.Insert(0, originals);
        var group = new ProjectLayerRecord { Id = Guid.NewGuid(), ParentId = parent, Name = name, IsGroup = true, IsVisible = true,
            Transform = new() { Size = new(background.Width, background.Height) } };
        ProjectLayerRecord Layer(string suffix) => new() { Id = Guid.NewGuid(), ParentId = group.Id, Name = suffix, IsVisible = true,
            Transform = new() { Size = new(background.Width, background.Height) } };
        var plate = Layer("Background"); var cloth = Layer(foregroundName);
        plate.ImageFile = ProjectValidator.Uuid(plate.Id) + ".png"; cloth.ImageFile = ProjectValidator.Uuid(cloth.Id) + ".png";
        manifest.Layers.AddRange([group, plate, cloth]); manifest.ActiveLayerId = cloth.Id; manifest.Version = Math.Max(manifest.Version, mesh.Puppet is null ? 13 : 18);
        manifest.Timeline ??= new() { DurationFrames = Math.Clamp((int)Math.Round(mesh.CycleSeconds * 24), 1, ProjectTimeline.MaxFrames) };
        var parentTrack = parent is { } parentId ? manifest.Timeline.Tracks.FirstOrDefault(track => track.LayerId == parentId) : null;
        manifest.Timeline.Tracks.Add(new() { LayerId = cloth.Id, InFrame = parentTrack?.InFrame ?? 0,
            OutFrame = parentTrack?.OutFrame ?? manifest.Timeline.DurationFrames, Mesh = mesh.Clone() });
        var images = new Dictionary<Guid, Surface>(Snapshot.Images) { [plate.Id] = background, [cloth.Id] = foreground };
        ProjectValidator.Validate(manifest);
        if (images.Values.Sum(image => image.PixelCount) + Snapshot.Masks.Values.Sum(mask => mask.PixelCount) > Limits.DocumentPixelBudget
            || System.Text.Encoding.UTF8.GetByteCount(ManifestJson.Serialize(manifest)) > Limits.ManifestMaxBytes)
            throw new ProjectFormatException(ProjectErrorKind.TooLarge);
        BeginChange(operation: operation);
        Snapshot = new() { Manifest = manifest, Images = images, Masks = new Dictionary<Guid, MaskSurface>(Snapshot.Masks) };
        ActiveSelection = null; EndChange(); return cloth.Id;
    }
}
