using System.Text;
using System.Text.Json.Serialization;

namespace Compositor.Core;

/// <summary>Self-contained editable HTML, evaluated by the Windows browser renderer at an explicit frame.</summary>
public sealed record WebSceneSource
{
    public const int MaxSourceBytes = 256 * 1024;
    public const int MaxSide = 4096;
    public const long MaxPixels = 4096L * 2160;
    [JsonRequired] public string Html { get; init; } = "";
    [JsonRequired] public int Width { get; init; }
    [JsonRequired] public int Height { get; init; }
    [JsonIgnore] public bool IsValid => !string.IsNullOrWhiteSpace(Html)
        && Encoding.UTF8.GetByteCount(Html) <= MaxSourceBytes
        && Width is >= 1 and <= MaxSide && Height is >= 1 and <= MaxSide && (long)Width * Height <= MaxPixels;
}
