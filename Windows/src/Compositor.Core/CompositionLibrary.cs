using System.Text.Json;

namespace Compositor.Core;

public sealed record CompositionLibraryItem(Guid Id, string Name, string ProjectFile, int Width, int Height, int LayerCount, DateTimeOffset CreatedUtc, int SchemaVersion = 1);

/// <summary>Local reusable designs remain ordinary editable .comp packages. Metadata publishes last.</summary>
public sealed class CompositionLibrary(string root, long sourceByteBudget = 128L * 1024 * 1024)
{
    private readonly string root = Path.GetFullPath(root);
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    private sealed record CachedSource(string Stamp, ProjectSnapshot Snapshot, long Bytes, long Access);
    private readonly Dictionary<Guid, CachedSource> sources = [];
    private readonly SemaphoreSlim sourceGate = new(1, 1);
    private long cachedBytes, sourceLoads, sourceClock;
    public long CachedBytes => Interlocked.Read(ref cachedBytes);
    public long SourceLoads => Interlocked.Read(ref sourceLoads);
    public static bool Supports(ProjectSnapshot snapshot) => snapshot.Manifest.Timeline is null
        && snapshot.Manifest.Media is not { Count: > 0 } && snapshot.Manifest.Layers.Count > 0
        && snapshot.Manifest.Layers.All(layer => layer.WebScene is null);

    public string ProjectPath(CompositionLibraryItem item) => Path.Combine(ItemDirectory(item.Id), item.ProjectFile);
    public string PosterPath(CompositionLibraryItem item) => Path.Combine(ItemDirectory(item.Id), "preview.png");
    private string ItemDirectory(Guid id) => Path.Combine(root, id.ToString("N"));

    public async Task<CompositionLibraryItem> PublishAsync(ProjectSnapshot snapshot, Surface poster, string name, CancellationToken cancellation = default)
    {
        if (!Supports(snapshot)) throw new ArgumentException("Only static native layered compositions are supported.");
        if (string.IsNullOrWhiteSpace(name) || name.Length > 4096 || poster.Width > 512 || poster.Height > 512)
            throw new ArgumentException("Invalid composition name or preview size.");
        snapshot = IndependentSnapshot(snapshot);
        string file = "Design-" + string.Concat(name.Take(70).Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch)).TrimEnd(' ', '.') + ".comp";
        var item = new CompositionLibraryItem(Guid.NewGuid(), name, file, snapshot.Manifest.Width, snapshot.Manifest.Height, snapshot.Manifest.Layers.Count, DateTimeOffset.UtcNow);
        string directory = ItemDirectory(item.Id); Directory.CreateDirectory(directory);
        await ProjectStore.SaveAsync(snapshot, ProjectPath(item), cancellation: cancellation);
        await File.WriteAllBytesAsync(PosterPath(item), await WicImaging.EncodePngAsync(poster, cancellation), cancellation);
        string pending = Path.Combine(directory, "asset.pending");
        await File.WriteAllTextAsync(pending, JsonSerializer.Serialize(item, Options), cancellation);
        cancellation.ThrowIfCancellationRequested(); File.Move(pending, Path.Combine(directory, "asset.json"));
        return item;
    }

    private static ProjectSnapshot IndependentSnapshot(ProjectSnapshot source)
    {
        var manifest = ManifestJson.Deserialize(ManifestJson.Serialize(source.Manifest)); manifest.DocumentId = Guid.NewGuid();
        var ids = manifest.Layers.ToDictionary(layer => layer.Id, _ => Guid.NewGuid());
        var images = new Dictionary<Guid, Surface>(); var masks = new Dictionary<Guid, MaskSurface>();
        foreach (var layer in manifest.Layers)
        {
            Guid old = layer.Id; layer.Id = ids[old];
            if (layer.ParentId is { } parent) layer.ParentId = ids[parent];
            if (layer.MaskSourceId is { } maskSource) layer.MaskSourceId = ids.TryGetValue(maskSource, out var mapped) ? mapped
                : throw new ArgumentException("Publish the clipping base together with the design.");
            if (layer.ImageFile is not null) { layer.ImageFile = ProjectValidator.Uuid(layer.Id) + ".png"; images[layer.Id] = source.Images[old]; }
            if (layer.MaskFile is not null) { layer.MaskFile = ProjectValidator.Uuid(layer.Id) + ".mask.png"; masks[layer.Id] = source.Masks[old]; }
        }
        manifest.ActiveLayerId = source.Manifest.ActiveLayerId is { } active ? ids.GetValueOrDefault(active) : null;
        if (manifest.Guides is { } guides) foreach (var guide in guides) guide.Id = Guid.NewGuid();
        return new() { Manifest = manifest, Images = images, Masks = masks };
    }

    public async Task<IReadOnlyList<CompositionLibraryItem>> ListAsync(CancellationToken cancellation = default)
    {
        if (!Directory.Exists(root)) return [];
        var items = new List<CompositionLibraryItem>();
        foreach (string directory in Directory.EnumerateDirectories(root).Take(1024))
        {
            cancellation.ThrowIfCancellationRequested();
            if (!Guid.TryParseExact(Path.GetFileName(directory), "N", out var id)) continue;
            string metadata = Path.Combine(directory, "asset.json");
            try
            {
                if (!File.Exists(metadata) || new FileInfo(metadata).Length > 32_768) continue;
                var item = JsonSerializer.Deserialize<CompositionLibraryItem>(await File.ReadAllTextAsync(metadata, cancellation), Options);
                if (item is null || item.SchemaVersion != 1 || item.Id != id || string.IsNullOrWhiteSpace(item.Name) || item.Name.Length > 4096
                    || string.IsNullOrWhiteSpace(item.ProjectFile) || Path.GetFileName(item.ProjectFile) != item.ProjectFile
                    || !item.ProjectFile.EndsWith(".comp", StringComparison.OrdinalIgnoreCase) || item.Width < 1 || item.Height < 1
                    || item.Width > Limits.MaxSide || item.Height > Limits.MaxSide || item.LayerCount < 1 || item.LayerCount > Limits.MaxLayers
                    || !ProjectStore.IsProjectDirectory(ProjectPath(item))) continue;
                items.Add(item);
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        }
        return items.OrderByDescending(item => item.CreatedUtc).ToArray();
    }

    public async Task<ProjectSnapshot> LoadAsync(CompositionLibraryItem item, CancellationToken cancellation = default)
    {
        if (string.IsNullOrWhiteSpace(item.ProjectFile) || Path.GetFileName(item.ProjectFile) != item.ProjectFile
            || !item.ProjectFile.EndsWith(".comp", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Invalid library project path.");
        await sourceGate.WaitAsync(cancellation);
        try
        {
            string path = ProjectPath(item), stamp = SourceStamp(path);
            if (sources.TryGetValue(item.Id, out var cached) && cached.Stamp == stamp)
            { sources[item.Id] = cached with { Access = ++sourceClock }; return Copy(cached.Snapshot); }
            if (sources.Remove(item.Id, out var expired)) cachedBytes -= expired.Bytes;
            var snapshot = await ProjectStore.LoadAsync(path, cancellation); sourceLoads++;
            if (stamp != SourceStamp(path)) throw new IOException("The library source changed while loading; retry after its save finishes.");
            long bytes = snapshot.Images.Values.Sum(image => (long)image.PixelCount * 4) + snapshot.Masks.Values.Sum(mask => (long)mask.PixelCount);
            if (bytes <= Math.Max(0, sourceByteBudget))
            {
                while (sources.Count > 0 && (cachedBytes + bytes > sourceByteBudget || sources.Count >= 32))
                { var oldest = sources.MinBy(pair => pair.Value.Access); sources.Remove(oldest.Key); cachedBytes -= oldest.Value.Bytes; }
                sources[item.Id] = new(stamp, snapshot, bytes, ++sourceClock); cachedBytes += bytes;
            }
            return Copy(snapshot);
        }
        finally { sourceGate.Release(); }

        static ProjectSnapshot Copy(ProjectSnapshot snapshot) => new()
        {
            Manifest = ManifestJson.Deserialize(ManifestJson.Serialize(snapshot.Manifest)),
            Images = new Dictionary<Guid, Surface>(snapshot.Images), Masks = new Dictionary<Guid, MaskSurface>(snapshot.Masks),
            MediaFiles = new Dictionary<Guid, string>(snapshot.MediaFiles),
        };
    }

    private static string SourceStamp(string path)
    {
        var files = Directory.EnumerateFiles(Path.Combine(path, ProjectStore.ImagesFolderName)).Append(Path.Combine(path, ProjectStore.ManifestFileName))
            .Order(StringComparer.Ordinal).Select(file => new FileInfo(file));
        return string.Join('|', files.Select(file => $"{file.Name}:{file.Length}:{file.LastWriteTimeUtc.Ticks}"));
    }

    public async Task<CompositionLibraryItem> RefreshPreviewAsync(CompositionLibraryItem item, ProjectSnapshot snapshot, Surface poster, CancellationToken cancellation = default)
    {
        if (!Supports(snapshot) || poster.Width > 512 || poster.Height > 512) throw new ArgumentException("Invalid composition preview.");
        item = item with { Width = snapshot.Manifest.Width, Height = snapshot.Manifest.Height, LayerCount = snapshot.Manifest.Layers.Count };
        string temporary = Path.Combine(ItemDirectory(item.Id), Guid.NewGuid().ToString("N") + ".pending");
        await File.WriteAllBytesAsync(temporary, await WicImaging.EncodePngAsync(poster, cancellation), cancellation);
        File.Move(temporary, PosterPath(item), true);
        temporary = Path.Combine(ItemDirectory(item.Id), Guid.NewGuid().ToString("N") + ".pending");
        await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(item, Options), cancellation);
        File.Move(temporary, Path.Combine(ItemDirectory(item.Id), "asset.json"), true); return item;
    }
}
