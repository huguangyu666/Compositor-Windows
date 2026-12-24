// SVG parsing/drawing uses Microsoft's Win2D (MIT), already included by the editor.
// https://github.com/microsoft/Win2D — Direct2D SVG viewport and alpha are retained here.
using Compositor.Core;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Svg;
using System.Runtime.InteropServices;
using System.Text;

namespace Compositor.App;

internal static class SvgRasterizer
{
    // Direct2D ignores patterns. WebView rasterizes a validated SVG as a local data image.
    public static async Task<(Surface Image, LayerTransform Placement)> RenderPatternAsync(
        WebSceneRenderer renderer, string xml, int width, int height, LayerTransform placement,
        bool trim, CancellationToken cancellation)
    {
        string encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(xml));
        var source = new WebSceneSource
        {
            Width = width, Height = height,
            Html = $$"""
                <img id="art" src="data:image/svg+xml;base64,{{encoded}}" style="display:block;width:100%;height:100%">
                <script>window.renderFrame = () => document.getElementById('art').decode();</script>
                """,
        };
        if (!source.IsValid)
            throw new ArgumentException("SVG patterns require at most 4096 pixels per side and 8,847,360 output pixels. Simplify the SVG if its encoded source is too large.");
        Surface image;
        try { image = await renderer.RenderAsync(source, 0, 30, 0, cancellation); }
        catch (WebSceneRenderException ex)
        {
            throw new ArgumentException("SVG pattern rendering failed in the local WebView2 renderer.", ex);
        }
        return await Task.Run(() => FinalizeImport(image, placement, trim, cancellation), cancellation);
    }

    public static (Surface Image, LayerTransform Placement) Render(string xml, int width, int height,
        LayerTransform placement, bool trim, CancellationToken cancellation, bool forceSoftware = false)
    {
        try
        {
            try { return Draw(CanvasDevice.GetSharedDevice(forceSoftware)); }
            catch (COMException) when (!forceSoftware && !cancellation.IsCancellationRequested)
            { return Draw(CanvasDevice.GetSharedDevice(true)); }
        }
        catch (COMException ex) { throw new ArgumentException("SVG could not be rendered. Check path syntax or reduce the output dimensions.", ex); }

        (Surface, LayerTransform) Draw(CanvasDevice device)
        {
            cancellation.ThrowIfCancellationRequested();
            using var svg = CanvasSvgDocument.LoadFromXml(device, xml);
            using var target = new CanvasRenderTarget(device, width, height, 96);
            using (var drawing = target.CreateDrawingSession())
            {
                drawing.Clear(Microsoft.UI.Colors.Transparent);
                drawing.DrawSvg(svg, new Windows.Foundation.Size(width, height));
            }
            var pixels = target.GetPixelBytes();
            for (int y = 0; y < height; y++)
            {
                cancellation.ThrowIfCancellationRequested();
                for (int p = y * width * 4; p < (y + 1) * width * 4; p += 4)
                    (pixels[p], pixels[p + 2]) = (pixels[p + 2], pixels[p]);
            }
            return FinalizeImport(new Surface(width, height, pixels, width * 4), placement, trim, cancellation);
        }
    }

    private static (Surface, LayerTransform) FinalizeImport(Surface image, LayerTransform placement,
        bool trim, CancellationToken cancellation)
    {
        bool visible = false;
        for (int y = 0; y < image.Height && !visible; y++)
        {
            cancellation.ThrowIfCancellationRequested();
            for (int x = 0; x < image.Width; x++)
            {
                if (image.Pixels[y * image.Stride + x * 4 + 3] == 0) continue;
                visible = true;
                break;
            }
        }
        if (!visible) throw new ArgumentException("SVG produced no visible pixels. Check its viewBox, fill, opacity and placement inside the viewport.");
        var result = trim ? GrownLayerGrid.Trim(image, placement) : (image, placement);
        cancellation.ThrowIfCancellationRequested();
        return result;
    }
}
