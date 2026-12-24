using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Compositor.Core;

internal static class LayerMotionSampling
{
    internal static (double X, double Y, double Rotation, double Scale) Shake(LayerShakeSettings? settings, double frame, int fps)
    {
        if (settings is not { Enabled: true }) return (0, 0, 0, 1);
        double t = Math.Floor(frame / settings.FrameStep) * settings.FrameStep / fps * settings.Frequency;
        return (CreativeEffectRenderer.Noise(t, settings.Seed) * settings.AmplitudeX,
            CreativeEffectRenderer.Noise(t + 17.3, settings.Seed ^ 0x51ed270b) * settings.AmplitudeY,
            CreativeEffectRenderer.Noise(t * .7 + 43.1, settings.Seed ^ 0x9e3779b9) * settings.Rotation,
            1 + CreativeEffectRenderer.Noise(t + 71.7, settings.Seed ^ 0xa511e9b3) * settings.Scale);
    }

    internal static Guid EchoId(Guid source, int sample)
    {
        Span<byte> input = stackalloc byte[20]; Span<byte> digest = stackalloc byte[32];
        source.TryWriteBytes(input); BinaryPrimitives.WriteInt32LittleEndian(input[16..], sample);
        SHA256.HashData(input, digest); return new(digest[..16]);
    }
}
