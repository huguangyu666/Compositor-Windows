namespace Compositor.Core;

public sealed partial class EditorDocument
{
    public Guid ImportPuppetAnimation(Surface background, Surface foreground, MeshAnimationClip mesh, string name, Guid? parent = null)
    {
        if (mesh.Puppet is null) throw new ArgumentException("A puppet needs editable source landmarks.");
        return ImportMeshAnimation(background, foreground, mesh, name, "Puppet", "PuppetAnimation", parent);
    }

    public bool UpdatePuppetAnimation(Guid layerId, MeshAnimationClip mesh)
    {
        if (ActiveTextDraft is not null || mesh.Puppet is null || !mesh.IsValid || !CanEditPixels(layerId)
            || !Snapshot.Images.TryGetValue(layerId, out var image) || image.Width != mesh.Width || image.Height != mesh.Height
            || Snapshot.Manifest.Timeline?.Tracks.FirstOrDefault(track => track.LayerId == layerId)?.Mesh?.Puppet is null) return false;
        var manifest = ManifestJson.Deserialize(ManifestJson.Serialize(Snapshot.Manifest));
        manifest.Timeline!.Tracks.First(track => track.LayerId == layerId).Mesh = mesh.Clone();
        manifest.Version = Math.Max(18, manifest.Version); ProjectValidator.Validate(manifest);
        if (System.Text.Encoding.UTF8.GetByteCount(ManifestJson.Serialize(manifest)) > Limits.ManifestMaxBytes)
            throw new ProjectFormatException(ProjectErrorKind.TooLarge);
        BeginChange(operation: "PuppetEdit");
        Snapshot = new() { Manifest = manifest, Images = Snapshot.Images, Masks = Snapshot.Masks };
        EndChange(); return true;
    }
}
