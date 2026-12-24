using Xunit;

namespace Compositor.Core.Tests;

public sealed class EyeFlarePresetTests
{
    [Fact]
    public void AddsAnEditableScreenOverlayWithAWhiteCoreAndRedFalloff()
    {
        var document = EditorDocument.Create(512, 256);
        var layer = EyeFlarePreset.Add(document, "Eye Flare", new(216, 91), 256);
        var image = document.Snapshot.Images[layer.Id];
        Assert.Equal("Eye Flare", layer.Name);
        Assert.Equal(LayerBlendMode.Screen, layer.BlendMode);
        Assert.Equal(new PointD(88, 59), layer.Transform.Origin);
        Assert.Equal(new SizeD(256, 64), layer.Transform.Size);

        int center = image.Height / 2 * image.Stride + image.Width / 2 * 4;
        Assert.Equal(255, image.Pixels[center + 3]);
        Assert.True(image.Pixels[center + 1] > 235);
        int halo = center + 17 * image.Stride;
        Assert.True(image.Pixels[halo] > image.Pixels[halo + 1] + 5);
        Assert.Equal(0, image.Pixels[3]);
        for (int i = 0; i < image.Pixels.Length; i += 4)
            Assert.True(Math.Max(image.Pixels[i], Math.Max(image.Pixels[i + 1], image.Pixels[i + 2])) <= image.Pixels[i + 3]);

        Assert.True(document.Undo());
        Assert.Single(document.Snapshot.Manifest.Layers);
        Assert.True(document.Redo());
        Assert.Equal(LayerBlendMode.Screen, document.Snapshot.Manifest.Layers[^1].BlendMode);
    }
}