using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace Compositor.Core;

/// <summary>Inert source and immutable, premultiplied frames. No interpreter in the editor.</summary>
public sealed class PythonLayer
{
    private const int MaxSource = 256 * 1024;
    internal const long MaxBytes = 256L * 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly Surface[] frames;
    public string Source { get; }
    public int Fps { get; }
    public int Count => frames.Length;
    public Surface Poster => frames[0];
    internal long Bytes => Poster.Pixels.LongLength * Count;
    internal Surface Sample(double localFrame, int fps) =>
        frames[Math.Clamp((int)Math.Floor(localFrame * Fps / fps), 0, Count - 1)];

    private PythonLayer(string source, int fps, Surface[] frames)
    {
        if (string.IsNullOrWhiteSpace(source)) throw new InvalidDataException("Empty Python source.");
        Source = source;
        Fps = fps;
        this.frames = frames;
        Poster.Python = this;
    }

    private static long Validate(int width, int height, int count, int fps, long budget)
    {
        if (width is < 1 or > 4096 || height is < 1 or > 4096 || count is < 1 or > 600 ||
            fps is < 1 or > 120 || 4L * width * height * count > Math.Min(budget, MaxBytes))
            throw new InvalidDataException("Invalid Python layer dimensions, timing or frame budget.");
        return 4L * width * height * count;
    }

    public static PythonLayer ReadBundle(string directory, CancellationToken cancellation = default)
    {
        if (!Path.IsPathFullyQualified(directory) || File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("Choose an absolute, regular bundle directory.");
        FileStream Open(string name, int limit)
        {
            var file = new FileInfo(Path.Combine(directory, name));
            if (!file.Exists || file.Attributes.HasFlag(FileAttributes.ReparsePoint) || file.Length > limit)
                throw new InvalidDataException($"Missing or invalid {name}.");
            return file.OpenRead();
        }
        using var metadata = Open("layer.json", 4096);
        using var json = JsonDocument.Parse(metadata);
        int Field(string key) => json.RootElement.GetProperty(key).GetInt32();
        if (Field("version") != 1) throw new InvalidDataException("Unknown Python bundle version.");
        int w = Field("width"), h = Field("height"), n = Field("frames"), fps = Field("fps");
        Validate(w, h, n, fps, MaxBytes);
        using var input = Open("source.py", MaxSource);
        var source = new byte[input.Length];
        input.ReadExactly(source);
        string code = Utf8.GetString(source).TrimStart('\uFEFF');
        var frames = new Surface[n];
        for (int i = 0; i < n; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            var pixels = (frames[i] = new Surface(w, h)).Pixels;
            using var frame = Open($"{i:D6}.rgba", pixels.Length);
            if (frame.Length != pixels.Length) throw new InvalidDataException($"Truncated frame {i}.");
            frame.ReadExactly(pixels);
            for (int j = 0; j < pixels.Length; j += 4)
                for (int k = j; k < j + 3; k++) pixels[k] = (byte)((pixels[k] * pixels[j + 3] + 127) / 255);
        }
        return new(code, fps, frames);
    }

    // A private, unsafe-to-copy PNG ancillary chunk travels atomically with its poster.
    // Ordinary PNG readers display frame zero. Only project saves call this encoder.
    internal byte[] Embed(byte[] png, CancellationToken cancellation)
    {
        using var output = new MemoryStream();
        int start = png.Length - 12;
        output.Write(png.AsSpan(0, start));
        output.Write(new byte[4]);
        output.Write("vpYL"u8);
        using (var writer = new BinaryWriter(output, Utf8, leaveOpen: true))
        {
            writer.Write(1);
            writer.Write(Count);
            writer.Write(Fps);
            byte[] source = Utf8.GetBytes(Source);
            writer.Write(source.Length);
            writer.Write(source);
        }
        using (var zip = new ZLibStream(output, CompressionLevel.Fastest, leaveOpen: true))
            foreach (var frame in frames.Skip(1))
            {
                cancellation.ThrowIfCancellationRequested();
                zip.Write(frame.Pixels);
            }
        int size = checked((int)output.Length - start - 8);
        var chunk = output.GetBuffer().AsSpan(start, size + 8);
        BinaryPrimitives.WriteInt32BigEndian(chunk, size);
        uint crc = GrayPng.Crc32(chunk[4..]);
        Span<byte> checksum = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(checksum, crc);
        output.Write(checksum);
        output.Write(png.AsSpan(start));
        return output.ToArray();
    }

    internal static long Restore(byte[] png, Surface poster, long budget, CancellationToken cancellation)
    {
        for (int p = 8; p <= png.Length - 12;)
        {
            int size = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(p));
            if (size < 0 || size > png.Length - p - 12) break;
            if (!png.AsSpan(p + 4, 4).SequenceEqual("vpYL"u8)) { p += size + 12; continue; }
            if (size < 16 || GrayPng.Crc32(png.AsSpan(p + 4, size + 4)) !=
                BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(p + 8 + size))) throw new InvalidDataException();
            using var data = new MemoryStream(png, p + 8, size, writable: false);
            using var reader = new BinaryReader(data, Utf8);
            if (reader.ReadInt32() != 1) throw new InvalidDataException("Unknown Python cache version.");
            int n = reader.ReadInt32(), fps = reader.ReadInt32(), length = reader.ReadInt32();
            long bytes = Validate(poster.Width, poster.Height, n, fps, budget);
            if (length is < 1 or > MaxSource || length > size - 16) throw new InvalidDataException();
            string source = Utf8.GetString(reader.ReadBytes(length));
            var frames = new Surface[n];
            frames[0] = poster;
            using var zip = new ZLibStream(data, CompressionMode.Decompress);
            for (int i = 1; i < n; i++)
            {
                cancellation.ThrowIfCancellationRequested();
                frames[i] = new Surface(poster.Width, poster.Height);
                zip.ReadExactly(frames[i].Pixels);
            }
            if (zip.ReadByte() != -1) throw new InvalidDataException();
            _ = new PythonLayer(source, fps, frames);
            return bytes;
        }
        return 0;
    }
}
