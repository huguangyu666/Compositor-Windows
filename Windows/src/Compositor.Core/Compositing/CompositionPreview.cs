namespace Compositor.Core;

/// <summary>Small previews retain native layer sampling; no document-sized intermediate is rendered.</summary>
public static class CompositionPreview
{
    public static ProjectSnapshot Scope(ProjectSnapshot source, Guid group)
    {
        var included = new HashSet<Guid> { group };
        for (int i = 0; i < 64; i++)
        {
            int count = included.Count;
            foreach (var layer in source.Manifest.Layers) if (layer.ParentId is { } parent && included.Contains(parent)) included.Add(layer.Id);
            if (included.Count == count) break;
        }
        var original = source.Manifest;
        var manifest = new ProjectManifest { Format = original.Format, Version = original.Version, ColorSpace = original.ColorSpace,
            DocumentId = original.DocumentId, Width = original.Width, Height = original.Height, Resolution = original.Resolution,
            ActiveLayerId = included.Contains(original.ActiveLayerId ?? Guid.Empty) ? original.ActiveLayerId : group,
            Guides = original.Guides, Layers = original.Layers.Where(layer => included.Contains(layer.Id)).ToList() };
        manifest = ManifestJson.Deserialize(ManifestJson.Serialize(manifest));
        foreach (var layer in manifest.Layers) if (layer.Id == group) layer.ParentId = null;
        return new() { Manifest = manifest, Images = source.Images, Masks = source.Masks, MediaFiles = source.MediaFiles };
    }

    public static Surface Render(ProjectSnapshot source, int maximumSide = 256, Guid? groupId = null)
    {
        if (maximumSide is < 1 or > 512) throw new ArgumentOutOfRangeException(nameof(maximumSide));
        var manifest = ManifestJson.Deserialize(ManifestJson.Serialize(source.Manifest));
        if (groupId is { } group)
        {
            var included = new HashSet<Guid> { group };
            for (int i = 0; i < 64; i++)
            {
                int count = included.Count;
                foreach (var layer in manifest.Layers) if (layer.ParentId is { } parent && included.Contains(parent)) included.Add(layer.Id);
                if (included.Count == count) break;
            }
            manifest.Layers.RemoveAll(layer => !included.Contains(layer.Id));
            foreach (var layer in manifest.Layers) if (layer.Id == group) layer.ParentId = null;
        }
        double scale = maximumSide / (double)Math.Max(manifest.Width, manifest.Height);
        manifest.Width = Math.Max(1, (int)Math.Round(manifest.Width * scale)); manifest.Height = Math.Max(1, (int)Math.Round(manifest.Height * scale));
        manifest.Timeline = null;
        foreach (var layer in manifest.Layers)
        {
            Scale(layer.Transform);
            if (layer.MaskPlacement is { } mask) Scale(mask);
        }
        return new CanvasCompositor(new() { Manifest = manifest, Images = source.Images, Masks = source.Masks }).Render();

        void Scale(LayerTransform value)
        {
            value.Origin = new(value.Origin.X * scale, value.Origin.Y * scale);
            value.Size = new(Math.Max(1, value.Size.Width * scale), Math.Max(1, value.Size.Height * scale));
        }
    }
}
