namespace Compositor.Core;

public sealed partial class EditorDocument
{
    public bool SetPuppetPinAnimation(Guid layerId, MeshAnimationClip mesh) =>
        mesh.PinAnimation is not null && SetRasterMesh(layerId, mesh, "PuppetPins");

    public bool SetClothMesh(Guid layerId, MeshAnimationClip mesh) =>
        mesh.PinAnimation is null && mesh.Puppet is null &&
        Snapshot.Manifest.Timeline?.Tracks.Any(t => t.LayerId == layerId &&
            (t.Mesh?.Puppet is not null || t.Mesh?.PinAnimation is not null)) != true &&
        SetRasterMesh(layerId, mesh, "ClothAnimation");

    private bool SetRasterMesh(Guid layerId, MeshAnimationClip mesh, string operation)
    {
        var layer = Find(layerId);
        if (ActiveTextDraft is not null || layer is null || layer.Text is not null || layer.Shape is not null || layer.WebScene is not null
            || !CanEditPixels(layerId) || !mesh.IsValid
            || !Snapshot.Images.TryGetValue(layerId, out var image) || image.Width != mesh.Width || image.Height != mesh.Height
            || Snapshot.Manifest.Timeline?.Tracks.Any(track => track.LayerId == layerId && track.Media is not null) == true) return false;
        var manifest = ManifestJson.Deserialize(ManifestJson.Serialize(Snapshot.Manifest));
        manifest.Timeline ??= new() { DurationFrames = mesh.PinAnimation?.DurationFrames ?? (int)Math.Ceiling(mesh.CycleSeconds * 24), FramesPerSecond = mesh.PinAnimation?.FramesPerSecond ?? 24 };
        var track = manifest.Timeline.Tracks.FirstOrDefault(track => track.LayerId == layerId);
        if (track is null)
        {
            int end = Math.Max(1, (int)Math.Ceiling(mesh.CycleSeconds * manifest.Timeline.FramesPerSecond));
            manifest.Timeline.DurationFrames = Math.Max(manifest.Timeline.DurationFrames, end);
            manifest.Timeline.Tracks.Add(track = new() { LayerId = layerId, InFrame = 0, OutFrame = end });
        }
        track.Mesh = mesh.Clone(); manifest.Version = Math.Max(manifest.Version, mesh.PinAnimation is null ? 13 : mesh.PinAnimation.BoneChains.Count > 0 ? 20 : 19);
        manifest.Timeline.PrunePinAttachments(manifest.Layers);
        ProjectValidator.Validate(manifest);
        int proposedBytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(manifest, ManifestJson.CompactOptions).Length;
        if (proposedBytes > Limits.ManifestMaxBytes)
        {
            int currentBytes = MementoOf(Snapshot).Length;
            int meshBytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(mesh, ManifestJson.CompactOptions).Length;
            long availableBytes = Math.Max(0, Limits.ManifestMaxBytes - currentBytes);
            throw new ProjectFormatException(ProjectErrorKind.TooLarge,
                $"The project manifest would use {proposedBytes} bytes of the {Limits.ManifestMaxBytes}-byte limit. " +
                $"There are {availableBytes} bytes available, and the edit changes the manifest by {proposedBytes - currentBytes} bytes. " +
                $"The mesh uses {meshBytes} bytes. Try binding a coarser mesh or freeing project space.");
        }
        BeginChange(operation: operation);
        Snapshot = new() { Manifest = manifest, Images = Snapshot.Images, Masks = Snapshot.Masks, MediaFiles = Snapshot.MediaFiles };
        EndChange(); return true;
    }
}
