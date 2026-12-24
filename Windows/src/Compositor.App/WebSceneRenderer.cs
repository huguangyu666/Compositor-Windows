using Compositor.Core;
using Microsoft.UI.Dispatching;
using Microsoft.Web.WebView2.Core;
using System.Runtime.InteropServices;
using System.Text.Json;
using Windows.Storage.Streams;

namespace Compositor.App;

internal sealed class WebSceneRenderException(Exception inner) : Exception("Web scene: " + inner.Message, inner);

/// <summary>
/// WebView2 owns browser rendering; this adapter supplies an explicit frame and captures transparent pixels.
/// API reference: https://learn.microsoft.com/microsoft-edge/webview2/reference/winrt/
/// Controllers stay on their creating UI thread; immutable frames have a byte-bounded LRU.
/// </summary>
internal sealed class WebSceneRenderer(DispatcherQueue dispatcher) : IDisposable
{
    // The WinRT projection owns the event subscriptions; retain it through loading and caching.
    private sealed record Page(CoreWebView2Controller Controller, CoreWebView2 Web, nint Window);
    private readonly record struct FrameKey(WebSceneSource Source, int Frame, int Fps, int InFrame, int PreviewEdge);
    private readonly SemaphoreSlim gate = new(1);
    private readonly Dictionary<WebSceneSource, Page> pages = [];
    private readonly Dictionary<FrameKey, (Surface Pixels, LinkedListNode<FrameKey> Node)> frames = [];
    private readonly LinkedList<FrameKey> recent = [];
    private readonly CancellationTokenSource lifetime = new();
    private CoreWebView2Environment? environment;
    private bool disposed;
    public long ByteBudget { get; } = 256L << 20;
    public long CachedBytes { get; private set; }
    public int PagesCreated { get; private set; }
#if DEBUG
    public int DirectPreviewCaptures { get; private set; }
#endif

    public async Task<Surface> RenderAsync(WebSceneSource source, int frame, int fps, int inFrame, CancellationToken cancellation, int previewEdge = 0)
    {
        if (!source.IsValid || frame < 0 || fps is < 1 or > 120) throw new ArgumentException("Invalid web scene or frame.");
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, lifetime.Token);
        await gate.WaitAsync(linked.Token);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            var key = new FrameKey(source, frame, fps, inFrame, previewEdge);
            if (frames.TryGetValue(key, out var cached)) { recent.Remove(cached.Node); recent.AddLast(cached.Node); return cached.Pixels; }
            var pixels = await OnUiAsync(() => CaptureAsync(source, frame, fps, inFrame, previewEdge, linked.Token));
            linked.Token.ThrowIfCancellationRequested();
            while ((CachedBytes + pixels.Pixels.LongLength > ByteBudget || frames.Count >= 240) && recent.First is { } oldest)
            { CachedBytes -= frames[oldest.Value].Pixels.Pixels.LongLength; frames.Remove(oldest.Value); recent.RemoveFirst(); }
            if (pixels.Pixels.LongLength <= ByteBudget)
            { frames[key] = (pixels, recent.AddLast(key)); CachedBytes += pixels.Pixels.LongLength; }
            return pixels;
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not ObjectDisposedException and not WebSceneRenderException)
        { throw new WebSceneRenderException(ex); }
        finally { gate.Release(); }
    }

    public void ClearFrames() { frames.Clear(); recent.Clear(); CachedBytes = 0; }

    private Task<T> OnUiAsync<T>(Func<Task<T>> action)
    {
        if (dispatcher.HasThreadAccess) return action();
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!dispatcher.TryEnqueue(async () => { try { completion.TrySetResult(await action()); } catch (Exception ex) { completion.TrySetException(ex); } }))
            completion.TrySetException(new ObjectDisposedException(nameof(WebSceneRenderer)));
        return completion.Task;
    }

    // Canvas-only previews can transfer their pixels without waiting for a browser paint or PNG encode.
    // Other DOM layouts retain the regular compositor screenshot path.
    private const string TryCanvasPreview = """
        try {
            const canvas = document.querySelector('canvas');
            const root = document.documentElement, body = document.body;
            if (canvas?.parentElement === body
                && !Array.from(body.children).some(e => e !== canvas && !['SCRIPT','STYLE','LINK','TEMPLATE'].includes(e.tagName))
                && !Array.from(body.childNodes).some(n => n.nodeType === 3 && n.textContent.trim())) {
                const plain = e => {
                    const s = getComputedStyle(e);
                    return s.visibility === 'visible' && s.opacity === '1' && s.filter === 'none'
                        && s.mixBlendMode === 'normal' && s.transform === 'none' && s.clipPath === 'none'
                        && s.scale === 'none' && s.rotate === 'none' && s.translate === 'none' && s.perspective === 'none'
                        && s.backdropFilter === 'none' && s.contentVisibility === 'visible'
                        && s.maskImage === 'none' && s.backgroundImage === 'none' && s.boxShadow === 'none'
                        && s.borderRadius === '0px' && s.outlineStyle === 'none'
                        && !['::before','::after'].some(p => !['none','normal'].includes(getComputedStyle(e,p).content));
                };
                const rect = canvas.getBoundingClientRect();
                const style = getComputedStyle(canvas), transparent = 'rgba(0, 0, 0, 0)';
                const backgrounds = [getComputedStyle(root).backgroundColor,getComputedStyle(body).backgroundColor];
                const fillsBounds = style.objectFit === 'fill'
                    || (['contain','cover'].includes(style.objectFit)
                        && canvas.width > 0 && canvas.height > 0
                        && canvas.width * input.height === canvas.height * input.width);
                if ([root,body,canvas].every(plain) && [style.padding,style.borderWidth].every(v => v === '0px')
                    && fillsBounds && style.backgroundColor === transparent
                    && rect.x === 0 && rect.y === 0 && rect.width === input.width && rect.height === input.height
                    && (backgrounds[1] === transparent || body.getBoundingClientRect().height === input.height)) {
                    const proxy = window.__compositorPreviewCanvas ??= document.createElement('canvas');
                    if (proxy.width !== PREVIEW_WIDTH) proxy.width=PREVIEW_WIDTH;
                    if (proxy.height !== PREVIEW_HEIGHT) proxy.height=PREVIEW_HEIGHT;
                    const ctx=proxy.getContext('2d',{willReadFrequently:true});
                    ctx.clearRect(0,0,proxy.width,proxy.height);
                    for (const color of backgrounds) {
                        if (color === transparent) continue;
                        ctx.fillStyle=color; ctx.fillRect(0,0,proxy.width,proxy.height);
                    }
                    ctx.drawImage(canvas,0,0,proxy.width,proxy.height);
                    const rgba=ctx.getImageData(0,0,proxy.width,proxy.height).data;
                    let opaque=true;
                    for (let i=3;i<rgba.length && opaque;i+=4) opaque=rgba[i]===255;
                    if (opaque) return proxy.toDataURL('image/jpeg',.86);
                    const bytes=new Uint8Array(rgba.buffer);
                    if (typeof bytes.toBase64==='function') return bytes.toBase64();
                }
            }
        } catch { /* Screenshots also support arbitrary DOM and browser runtimes. */ }
        """;

    private async Task<Surface> CaptureAsync(WebSceneSource source, int frame, int fps, int inFrame, int previewEdge, CancellationToken cancellation)
    {
        Page? page = null;
        try
        {
            if (!pages.TryGetValue(source, out page))
            {
                if (pages.Count >= 6) { var oldest = pages.First(); Close(oldest.Value); pages.Remove(oldest.Key); }
                page = await CreatePageAsync(source, cancellation); pages.Add(source, page); PagesCreated++;
            }
            var context = JsonSerializer.Serialize(new { frame, time = frame / (double)fps, fps, width = source.Width, height = source.Height,
                localFrame = frame - inFrame, localTime = (frame - inFrame) / (double)fps });
            double scale = previewEdge > 0 ? Math.Min(1, (double)previewEdge / Math.Max(source.Width, source.Height)) : 1;
            int previewWidth = Math.Max(1, (int)Math.Round(source.Width * scale));
            int previewHeight = Math.Max(1, (int)Math.Round(source.Height * scale));
            string beforeCapture = previewEdge == 0 ? "await new Promise(r=>requestAnimationFrame(r));"
                : TryCanvasPreview.Replace("PREVIEW_WIDTH", previewWidth.ToString(System.Globalization.CultureInfo.InvariantCulture))
                    .Replace("PREVIEW_HEIGHT", previewHeight.ToString(System.Globalization.CultureInfo.InvariantCulture));
            string script = """
                (async()=>{
                    if(window.__sceneError) throw Error(window.__sceneError);
                    await document.fonts.ready;
                    const input=Object.freeze(CONTEXT);
                    if(typeof window.renderFrame==='function') await window.renderFrame(input);
                    for(const a of document.getAnimations()){a.pause();a.currentTime=input.localTime*1000;}
                    BEFORE_CAPTURE
                    return true;
                })()
                """.Replace("CONTEXT", context).Replace("BEFORE_CAPTURE", beforeCapture);
            string result = await page.Web.CallDevToolsProtocolMethodAsync("Runtime.evaluate",
                JsonSerializer.Serialize(new { expression = script, awaitPromise = true, returnByValue = true })).AsTask().WaitAsync(TimeSpan.FromSeconds(10), cancellation);
            // Parse and premultiply on the worker, especially when transferring a full preview.
            var direct = previewEdge == 0 ? await ReadCanvasPreviewAsync(result, previewWidth, previewHeight, cancellation)
                : await Task.Run(() => ReadCanvasPreviewAsync(result, previewWidth, previewHeight, cancellation), cancellation);
            if (direct is not null)
            {
#if DEBUG
                DirectPreviewCaptures++;
#endif
                return direct;
            }
            if (previewEdge > 0)
            {
                // Downsample the screenshot, not the page: layout and script coordinates stay intrinsic.
                string parameters = JsonSerializer.Serialize(new { format = "png", fromSurface = true, optimizeForSpeed = true,
                    clip = new { x = 0, y = 0, width = source.Width, height = source.Height, scale } });
                try
                {
                    string capture = await page.Web.CallDevToolsProtocolMethodAsync("Page.captureScreenshot", parameters)
                        .AsTask().WaitAsync(TimeSpan.FromSeconds(10), cancellation);
                    return await Task.Run(async () =>
                    {
                        using var json = JsonDocument.Parse(capture);
                        return await WicImaging.DecodeSurfaceAsync(json.RootElement.GetProperty("data").GetBytesFromBase64(), cancellation);
                    }, cancellation);
                }
                catch (COMException) { /* Older browser runtimes can use the native capture below. */ }
            }
            using var stream = new InMemoryRandomAccessStream();
            await page.Web.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, stream).AsTask().WaitAsync(TimeSpan.FromSeconds(10), cancellation);
            stream.Seek(0);
            return await Task.Run(() => WicImaging.DecodeSurfaceAsync(stream, cancellation), cancellation);
        }
        catch
        {
            if (page is not null) { pages.Remove(source); Close(page); }
            throw;
        }
    }

    private static async Task<Surface?> ReadCanvasPreviewAsync(string json, int width, int height, CancellationToken cancellation)
    {
        using var response = JsonDocument.Parse(json);
        var root = response.RootElement;
        if (root.TryGetProperty("exceptionDetails", out var error)) throw new InvalidOperationException("Web scene script failed: " + error);
        if (!root.GetProperty("result").TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.String) return null;
        int size = checked(width * height * 4);
        string payload = value.GetString()!;
        const string jpeg = "data:image/jpeg;base64,";
        if (payload.StartsWith(jpeg, StringComparison.Ordinal) && payload.Length <= jpeg.Length + ((size + 2) / 3) * 4)
        {
            try
            {
                var bytes = Convert.FromBase64String(payload[jpeg.Length..]);
                var decoded = await WicImaging.DecodeSurfaceAsync(bytes, Math.Max(width, height), (long)width * height, cancellation);
                return decoded.Width == width && decoded.Height == height ? decoded : null;
            }
            catch (Exception ex) when (ex is FormatException or ArgumentOutOfRangeException or COMException)
            { return null; }
        }
        if (payload.Length != ((size + 2) / 3) * 4) return null;
        var pixels = new byte[size];
        if (!Convert.TryFromBase64String(payload, pixels, out int written) || written != size) return null;
        for (int i = 0; i < size; i += 4)
        {
            int alpha = pixels[i + 3];
            if (alpha == 255) continue;
            pixels[i] = (byte)((pixels[i] * alpha + 127) / 255);
            pixels[i + 1] = (byte)((pixels[i + 1] * alpha + 127) / 255);
            pixels[i + 2] = (byte)((pixels[i + 2] * alpha + 127) / 255);
        }
        return new Surface(width, height, pixels, width * 4);
    }

    private async Task<Page> CreatePageAsync(WebSceneSource source, CancellationToken cancellation)
    {
        environment ??= await CoreWebView2Environment.CreateWithOptionsAsync(null,
            Path.Combine(Path.GetTempPath(), "Compositor-WebScenes", Environment.ProcessId.ToString()), new CoreWebView2EnvironmentOptions());
        nint hwnd = CreateWindowEx(0x08000080, "STATIC", "Compositor web scene", 0x90000000,
            -32000, -32000, source.Width, source.Height, 0, 0, 0, 0);
        if (hwnd == 0) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        CoreWebView2Controller? controller = null;
        try
        {
            controller = await environment.CreateCoreWebView2ControllerAsync(CoreWebView2ControllerWindowReference.CreateFromWindowHandle((ulong)hwnd));
            controller.ShouldDetectMonitorScaleChanges = false; controller.RasterizationScale = 1;
            controller.Bounds = new Windows.Foundation.Rect(0, 0, source.Width, source.Height);
            controller.DefaultBackgroundColor = Windows.UI.Color.FromArgb(0, 0, 0, 0); controller.IsVisible = true;
            var web = controller.CoreWebView2; var settings = web.Settings;
            settings.AreDevToolsEnabled = false; settings.AreDefaultContextMenusEnabled = false;
            settings.AreHostObjectsAllowed = false; settings.IsWebMessageEnabled = false;
            settings.IsPasswordAutosaveEnabled = false; settings.IsGeneralAutofillEnabled = false;
            settings.AreBrowserAcceleratorKeysEnabled = false; settings.IsStatusBarEnabled = false;
            web.IsMuted = true;
            web.NewWindowRequested += (_, e) => e.Handled = true;
            web.DownloadStarting += (_, e) => e.Cancel = true;
            web.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
            bool firstNavigation = true;
            web.NavigationStarting += (_, e) => { e.Cancel = !firstNavigation || !e.Uri.StartsWith("data:text/html", StringComparison.Ordinal); firstNavigation = false; };
            web.FrameNavigationStarting += (_, e) => e.Cancel = true;
            web.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            web.WebResourceRequested += (_, e) =>
            {
                if (e.Request.Uri != "about:blank" && !e.Request.Uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && !e.Request.Uri.StartsWith("blob:", StringComparison.OrdinalIgnoreCase))
                    e.Response = environment.CreateWebResourceResponse(null, 403, "Blocked", "");
            };
            var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            web.NavigationCompleted += (_, e) => { if (e.IsSuccess) loaded.TrySetResult(); else loaded.TrySetException(new InvalidOperationException("Web scene failed to load: " + e.WebErrorStatus)); };
            web.NavigateToString("""
                <!doctype html><meta charset="utf-8">
                <meta http-equiv="Content-Security-Policy" content="default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; img-src data: blob:; font-src data:; connect-src 'none'; frame-src 'none'; worker-src 'none'; base-uri 'none'; form-action 'none'">
                <style>html,body{margin:0;width:100%;height:100%;overflow:hidden;background:transparent}</style>
                <script>addEventListener('error',e=>window.__sceneError=e.message);addEventListener('unhandledrejection',e=>window.__sceneError=String(e.reason));</script>
                """ + source.Html);
            await loaded.Task.WaitAsync(TimeSpan.FromSeconds(15), cancellation);
            return new(controller, web, hwnd);
        }
        catch { controller?.Close(); DestroyWindow(hwnd); throw; }
    }

    private static void Close(Page page) { page.Controller.Close(); DestroyWindow(page.Window); }
    public void Dispose()
    {
        if (disposed) return; disposed = true; lifetime.Cancel();
        // Closing on the owner queue also interrupts a hung scene without blocking window shutdown.
        void Cleanup() { foreach (var page in pages.Values) Close(page); pages.Clear(); ClearFrames(); }
        if (dispatcher.HasThreadAccess) Cleanup(); else dispatcher.TryEnqueue(Cleanup);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowEx(uint exStyle, string className, string title, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint window);
}
