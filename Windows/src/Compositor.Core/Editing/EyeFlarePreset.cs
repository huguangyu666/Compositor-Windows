namespace Compositor.Core;

/// <summary>A transparent flare texture placed as an ordinary editable Screen layer.</summary>
public static class EyeFlarePreset
{
    private const int Width = 512;
    private const int Height = 128;

    public static ProjectLayerRecord Add(EditorDocument document, string name, PointD center, double width,
        (int Start, int End)? clip = null) =>
        Add(document, name, center, width, clip, 1.0, .06, .13, 0, .70);

    public static ProjectLayerRecord Add(EditorDocument document, string name, PointD center, double width,
        (int Start, int End)? clip, double red, double green, double blue, double angleDeg = 0, double rayStrength = .70)
    {
        double height = Math.Max(1, width / 4);
        var placement = new LayerTransform
        {
            Origin = new(center.X - width / 2, center.Y - height / 2),
            Size = new(width, height),
            Rotation = angleDeg,
        };
        Guid id = Guid.Empty;
        var edit = document.PrepareAutomation(draft =>
        {
            using (var import = draft.BeginFileImport())
                id = import.AddImage(Draw(red, green, blue, rayStrength), name, placement).Id;
            if (!draft.SetBlendMode(id, LayerBlendMode.Screen))
                throw new InvalidOperationException("Could not set the flare blend mode.");
            if (clip is { } range && !draft.SetAnimationClip(id, range.Start, range.End))
                throw new ArgumentException("Invalid flare clip range.", nameof(clip));
        }, nameof(EyeFlarePreset));
        if (!edit.Commit()) throw new InvalidOperationException("The flare target changed.");
        return document.Snapshot.Manifest.Layers.Single(layer => layer.Id == id);
    }

    private static Surface Draw(double tintR, double tintG, double tintB, double rayStrength)
    {
        var image = new Surface(Width, Height);
        for (int y = 0; y < Height; y++)
        {
            for (int x = 0; x < Width; x++)
            {
                double u = x + .5 - Width / 2d, v = y + .5 - Height / 2d;
                double core = Falloff(u, v, 26, 10, .65);
                double halo = .64 * Falloff(u, v, 78, 56, .05);
                double ray = rayStrength * Falloff(u, v, 246, 3.5, 0);
                double alpha = 1 - (1 - core) * (1 - halo) * (1 - ray);
                double warm = alpha - core;
                int p = y * image.Stride + x * 4;
                image.Pixels[p] = ToByte(core * .98 + warm * Math.Clamp(tintR, 0, 1));
                image.Pixels[p + 1] = ToByte(core * .98 + warm * Math.Clamp(tintG, 0, 1));
                image.Pixels[p + 2] = ToByte(core + warm * Math.Clamp(tintB, 0, 1));
                image.Pixels[p + 3] = ToByte(alpha);
            }
        }
        return image;
    }

    private static double Falloff(double x, double y, double rx, double ry, double plateau)
    {
        double radius = Math.Sqrt(x * x / (rx * rx) + y * y / (ry * ry));
        double t = Math.Clamp((radius - plateau) / (1 - plateau), 0, 1);
        return 1 - t * t * (3 - 2 * t);
    }

    private static byte ToByte(double channel) => (byte)Math.Round(channel * 255);
}