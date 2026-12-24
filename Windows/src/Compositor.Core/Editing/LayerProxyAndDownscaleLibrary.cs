namespace Compositor.Core;

/// <summary>What a proxy pass could do for one layer's raster, measured before anything is written.</summary>
public enum LayerProxyReadiness
{
    /// <summary>The requested factor really shrinks the raster, and the result stays above the pixel floor.</summary>
    Eligible,

    /// <summary>The raster's longest side is at or under the threshold the measurement was made against.</summary>
    UnderThreshold,

    /// <summary>The factor would land at or under the pixel floor, so there is nothing left to take.</summary>
    AtTheFloor,

    /// <summary>The layer holds no raster of its own: a folder, an adjustment, editable text, a shape or a web scene.</summary>
    NotRaster,
}

/// <summary>
/// One layer's raster measured against a proxy request: what it holds now, what a downscale would make of
/// it, and whether that is worth doing. Never applied — <see cref="LayerProxyAndDownscaleLibrary"/> reports
/// it, <see cref="LayerProxyAndDownscaleLibrary.GenerateProxyForLayer"/> acts on it.
/// </summary>
public sealed record LayerProxyCandidate
{
    /// <summary>The layer this measurement belongs to.</summary>
    public required Guid LayerId { get; init; }

    /// <summary>The layer's name, for a reply that reads as prose rather than as a table.</summary>
    public required string LayerName { get; init; }

    /// <summary>The stored raster's width in pixels, or 0 when the layer holds none.</summary>
    public required int SourceWidth { get; init; }

    /// <summary>The stored raster's height in pixels, or 0 when the layer holds none.</summary>
    public required int SourceHeight { get; init; }

    /// <summary>The width a proxy would have, or 0 when the layer holds no raster.</summary>
    public required int ProxyWidth { get; init; }

    /// <summary>The height a proxy would have, or 0 when the layer holds no raster.</summary>
    public required int ProxyHeight { get; init; }

    public required LayerProxyReadiness Readiness { get; init; }

    /// <summary>One sentence a person or a tool can show: what a proxy would take, or why nothing would come of it.</summary>
    public required string Reason { get; init; }

    /// <summary>True when a proxy call would change this layer.</summary>
    public bool IsEligible => Readiness == LayerProxyReadiness.Eligible;

    /// <summary>Decoded bytes the raster holds now: four per pixel, premultiplied RGBA8.</summary>
    public long SourceBytes => (long)SourceWidth * SourceHeight * LayerProxyAndDownscaleLibrary.BytesPerPixel;

    /// <summary>Decoded bytes the proxy would hold.</summary>
    public long ProxyBytes => (long)ProxyWidth * ProxyHeight * LayerProxyAndDownscaleLibrary.BytesPerPixel;

    /// <summary>Decoded bytes a proxy would reclaim; zero for a raster that would not shrink.</summary>
    public long SavedBytes => Math.Max(0, SourceBytes - ProxyBytes);

    /// <summary>The fraction of the raster's width the proxy keeps, as written rather than as asked for.</summary>
    public double RasterScaleFactor => SourceWidth < 1 ? 1 : (double)ProxyWidth / SourceWidth;
}

/// <summary>
/// What one proxy request measured across a document, without touching it: every raster layer larger than
/// the threshold, what each holds, what a downscale would leave, and how much decoded memory a pass would
/// reclaim in total.
/// </summary>
public sealed record LayerProxyAudit
{
    /// <summary>The longest side, in pixels, a raster must exceed to be measured at all.</summary>
    public required int WidthThresholdPx { get; init; }

    /// <summary>The factor every measurement was made with.</summary>
    public required double ScaleFactor { get; init; }

    /// <summary>The rasters larger than the threshold, in drawing order.</summary>
    public required IReadOnlyList<LayerProxyCandidate> Candidates { get; init; }

    /// <summary>Decoded bytes the measured rasters hold between them.</summary>
    public long SourceBytes => Candidates.Sum(candidate => candidate.SourceBytes);

    /// <summary>Decoded bytes the same rasters would hold after a proxy pass.</summary>
    public long ProxyBytes => Candidates.Sum(candidate => candidate.ProxyBytes);

    /// <summary>Decoded bytes a pass would reclaim from the rasters it is allowed to touch.</summary>
    public long PotentialSavingsBytes => Candidates.Where(candidate => candidate.IsEligible).Sum(candidate => candidate.SavedBytes);

    /// <summary>How many of the measured rasters a pass would actually shrink.</summary>
    public int EligibleCount => Candidates.Count(candidate => candidate.IsEligible);

    /// <summary>True when no raster larger than the threshold would shrink, so a pass has nothing to do.</summary>
    public bool IsClean => EligibleCount == 0;
}

/// <summary>What one <see cref="LayerProxyAndDownscaleLibrary.GenerateProxyForLayer"/> call did — or why it left the document alone.</summary>
public sealed record LayerProxyResult
{
    /// <summary>The history step name the call publishes, <see cref="LayerProxyAndDownscaleLibrary.GenerateProxyOperation"/>.</summary>
    public required string Operation { get; init; }

    /// <summary>True when the call changed the document, which is the same as it having published one Undo step.</summary>
    public required bool Applied { get; init; }

    /// <summary>The layer as it was measured, including what the proxy took.</summary>
    public required LayerProxyCandidate Layer { get; init; }

    /// <summary>The width, in document pixels, of the layer's placement — unchanged by the call.</summary>
    public required double PlacementWidth { get; init; }

    /// <summary>The height, in document pixels, of the layer's placement — unchanged by the call.</summary>
    public required double PlacementHeight { get; init; }

    /// <summary>
    /// How many document pixels one proxy pixel now covers: the placement's width divided by the proxy's.
    /// For a 50% proxy this is twice what it was, and it is exactly the scale compensation that keeps the
    /// layer's share of the canvas where it was.
    /// </summary>
    public required double CanvasScaleFactor { get; init; }

    /// <summary>Decoded bytes the call reclaimed; zero when it was refused.</summary>
    public long SavedBytes => Applied ? Layer.SavedBytes : 0;

    /// <summary>One sentence for a person or a tool: what was taken, or what stopped the call.</summary>
    public required string Note { get; init; }
}

/// <summary>What one <see cref="LayerProxyAndDownscaleLibrary.GenerateProxiesForLargeLayers"/> call did — or why it left the document alone.</summary>
public sealed record LayerProxyBatchResult
{
    /// <summary>The history step name the call publishes, <see cref="LayerProxyAndDownscaleLibrary.GenerateProxiesOperation"/>.</summary>
    public required string Operation { get; init; }

    /// <summary>True when the call changed the document, which is the same as it having published one Undo step.</summary>
    public required bool Applied { get; init; }

    /// <summary>The longest side, in pixels, a raster had to exceed to be proxied.</summary>
    public required int WidthThresholdPx { get; init; }

    /// <summary>The factor the pass was asked for.</summary>
    public required double ScaleFactor { get; init; }

    /// <summary>The layers the call actually shrank, in drawing order.</summary>
    public required IReadOnlyList<LayerProxyCandidate> Proxied { get; init; }

    /// <summary>How many layers the call shrank.</summary>
    public int LayerCount => Proxied.Count;

    /// <summary>Decoded bytes those layers held before the pass.</summary>
    public long SourceBytes => Proxied.Sum(candidate => candidate.SourceBytes);

    /// <summary>Decoded bytes those layers hold after it.</summary>
    public long ProxyBytes => Proxied.Sum(candidate => candidate.ProxyBytes);

    /// <summary>Decoded bytes the pass reclaimed.</summary>
    public long SavedBytes => Proxied.Sum(candidate => candidate.SavedBytes);

    /// <summary>One sentence for a person or a tool: what was taken, or what stopped the call.</summary>
    public required string Note { get; init; }
}

/// <summary>
/// The offline editing-proxy engine: a deterministic RGBA8 downscaler and the project pass that trades a
/// layer's raster resolution for animation and export speed without moving anything on the canvas.
/// <para>
/// Four problems decide the shape of this file. The first is that a proxy must not reframe its layer. The
/// document's <see cref="LayerTransform.Size"/> is not the raster's own size — it is the box the raster is
/// drawn into (<see cref="Resampler"/> stretches the source across it) — so halving the pixels while leaving
/// the placement exactly as it was is what keeps the layer's share of the canvas unchanged: the
/// document-pixels-per-raster-pixel ratio simply doubles, reported as
/// <see cref="LayerProxyResult.CanvasScaleFactor"/>. Scaling the placement down with the raster would shrink
/// the picture on the canvas, which is the one thing a proxy must never do.
/// </para>
/// <para>
/// The second is the asset contract. <see cref="ProjectValidator"/> pins every layer's raster to exactly
/// <c>&lt;layer UUID&gt;.png</c>, so a proxy cannot be a second file beside the original; it replaces the
/// layer's raster in place, and the next save writes the smaller PNG under the same name. Everything else
/// about the layer — id, name, placement, mask, effects, keyframes — is untouched, so no frame changes.
/// </para>
/// <para>
/// The third is the pixel math. Both samplers below are pure and deterministic: no culture, no clock, no
/// randomness, no lookup tables to warm up. They interpolate premultiplied RGBA, which is what
/// <see cref="Surface"/> stores, so a transparent edge keeps its coverage and never bleeds black into the
/// color beside it; every color channel is clamped to its alpha afterwards so the result is still a legal
/// premultiplied pixel. <see cref="DownscaleRgbaBilinear"/> samples the four taps around each destination
/// center, and <see cref="DownscaleRgbaBox"/> averages the exact source area each destination pixel covers.
/// The two agree byte-for-byte at exactly half scale — a 2:1 center-aligned bilinear tap *is* the 2×2
/// average — and diverge as the reduction grows: at 4:1 the bilinear tap reads four of sixteen source pixels
/// where the box filter reads all sixteen, which is why the proxy pass uses the box filter.
/// </para>
/// <para>
/// The fourth is history. Each call publishes exactly one <see cref="EditorDocument.AutomationEdit"/> step,
/// so one <see cref="EditorDocument.Undo"/> puts every raster the call replaced back by reference. A call
/// that would not shrink anything — a raster already at the floor, a layer locked against pixel edits, an
/// open text draft, a fork that no longer matches the document — reports
/// <see cref="LayerProxyResult.Applied"/> false and writes nothing at all, history included.
/// </para>
/// </summary>
public static class LayerProxyAndDownscaleLibrary
{
    /// <summary>Decoded bytes one pixel costs: premultiplied RGBA8, the same unit the asset audit uses.</summary>
    public const int BytesPerPixel = 4;

    /// <summary>The factor a proxy pass asks for unless a caller says otherwise: half scale.</summary>
    public const double DefaultScaleFactor = 0.5;

    /// <summary>The smallest side a proxy is allowed to reach, in pixels.</summary>
    public const int DefaultMinDimensionPx = 64;

    /// <summary>The longest side, in pixels, that makes a raster a candidate for the batch pass (HD width).</summary>
    public const int DefaultWidthThresholdPx = 1920;

    /// <summary>The history step name <see cref="GenerateProxyForLayer"/> publishes.</summary>
    public const string GenerateProxyOperation = "LayerProxyDownscale";

    /// <summary>The history step name <see cref="GenerateProxiesForLargeLayers"/> publishes.</summary>
    public const string GenerateProxiesOperation = "LayerProxyDownscaleBatch";

    // ---- the two samplers ----

    /// <summary>
    /// Scales one tightly packed RGBA8 picture with the bilinear filter and returns the new buffer. Rows are
    /// <c>width * 4</c> bytes with no padding; byte 0 is red, 1 green, 2 blue and 3 alpha, top row first, in
    /// the premultiplied order <see cref="Surface"/> stores.
    /// <para>
    /// Each destination pixel takes the sample at its own center — <c>(x + 0.5) * source / target - 0.5</c>,
    /// clamped to the grid — and blends the four taps around it, so the result stays aligned with the source
    /// picture rather than shifting by half a pixel at some ratios. At the same size the sample lands exactly
    /// on a source pixel and the copy is byte-exact; at exactly half scale the four taps carry one quarter
    /// each, which is the same 2×2 average the box filter computes.
    /// </para>
    /// <para>
    /// Alpha is interpolated like any other channel, so an edge keeps a smooth coverage ramp, and the color
    /// channels are premultiplied already — interpolating them directly is the correct arithmetic and is what
    /// keeps a fade to transparency from picking up a dark fringe. Every result is rounded half away from
    /// zero and clamped to 0–255, and a color channel is held at or below its alpha so the pixel is still a
    /// legal premultiplied one.
    /// </para>
    /// </summary>
    /// <param name="srcRgba">The source pixels, at least <paramref name="srcWidth"/> × <paramref name="srcHeight"/> × 4 bytes.</param>
    /// <param name="srcWidth">Source width in pixels, from 1 to <see cref="Limits.MaxSide"/>.</param>
    /// <param name="srcHeight">Source height in pixels, from 1 to <see cref="Limits.MaxSide"/>.</param>
    /// <param name="dstWidth">Destination width in pixels, from 1 to <see cref="Limits.MaxSide"/>.</param>
    /// <param name="dstHeight">Destination height in pixels, from 1 to <see cref="Limits.MaxSide"/>.</param>
    /// <returns>A new, tightly packed buffer holding the scaled picture.</returns>
    /// <exception cref="ArgumentException"><paramref name="srcRgba"/> is shorter than the source grid needs.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A dimension is outside 1 to <see cref="Limits.MaxSide"/>, or a grid exceeds the surface pixel budget.</exception>
    public static byte[] DownscaleRgbaBilinear(ReadOnlySpan<byte> srcRgba, int srcWidth, int srcHeight, int dstWidth, int dstHeight)
    {
        RequireRaster(srcWidth, srcHeight, srcRgba, dstWidth, dstHeight);
        var destination = new byte[dstWidth * dstHeight * BytesPerPixel];

        var (leftX, rightX, weightX) = SampleAxis(srcWidth, dstWidth);
        var (leftY, rightY, weightY) = SampleAxis(srcHeight, dstHeight);

        for (int y = 0; y < dstHeight; y++)
        {
            int sourceTop = leftY[y] * srcWidth * BytesPerPixel;
            int sourceBottom = rightY[y] * srcWidth * BytesPerPixel;
            int targetRow = y * dstWidth * BytesPerPixel;
            double down = weightY[y];
            for (int x = 0; x < dstWidth; x++)
            {
                int at = targetRow + x * BytesPerPixel;
                int topLeft = sourceTop + leftX[x] * BytesPerPixel;
                int topRight = sourceTop + rightX[x] * BytesPerPixel;
                int bottomLeft = sourceBottom + leftX[x] * BytesPerPixel;
                int bottomRight = sourceBottom + rightX[x] * BytesPerPixel;
                double across = weightX[x];
                for (int channel = 0; channel < BytesPerPixel; channel++)
                {
                    double top = srcRgba[topLeft + channel] + (srcRgba[topRight + channel] - srcRgba[topLeft + channel]) * across;
                    double bottom = srcRgba[bottomLeft + channel] + (srcRgba[bottomRight + channel] - srcRgba[bottomLeft + channel]) * across;
                    destination[at + channel] = ByteOf(top + (bottom - top) * down);
                }
                HoldColorWithinAlpha(destination, at);
            }
        }
        return destination;
    }

    /// <summary>
    /// Scales one tightly packed RGBA8 picture with the box filter and returns the new buffer: every
    /// destination pixel is the exact area average of the source rectangle it covers, with fractional
    /// overlaps counted by their share.
    /// <para>
    /// This is the filter a proxy should use. A 4K plate reduced to 25% covers a 4 × 4 source square per
    /// destination pixel, and averaging all sixteen of those pixels is what stops a one-pixel pattern from
    /// turning into a moiré: a black-and-white checkerboard comes back as flat mid gray instead of as a
    /// one-pixel pattern that survives the reduction. The overlaps are integers in units of
    /// <c>1 / destination size</c>, so the channel sums are exact and the single division that turns them into
    /// a level is the only rounding step — a boundary that falls halfway across a pixel rounds half away from
    /// zero rather than drifting down with the interval arithmetic.
    /// </para>
    /// <para>
    /// The grid is premultiplied, so the coverage ramp of a transparent edge is averaged in the same pass as
    /// its color and no fringe appears; a color channel is held at or below its alpha afterwards. An
    /// enlargement has less than one source pixel per destination pixel, so this filter stops averaging and
    /// behaves like a nearest-neighbor sampler there — use <see cref="DownscaleRgbaBilinear"/> to enlarge.
    /// </para>
    /// </summary>
    /// <param name="srcRgba">The source pixels, at least <paramref name="srcWidth"/> × <paramref name="srcHeight"/> × 4 bytes.</param>
    /// <param name="srcWidth">Source width in pixels, from 1 to <see cref="Limits.MaxSide"/>.</param>
    /// <param name="srcHeight">Source height in pixels, from 1 to <see cref="Limits.MaxSide"/>.</param>
    /// <param name="dstWidth">Destination width in pixels, from 1 to <see cref="Limits.MaxSide"/>.</param>
    /// <param name="dstHeight">Destination height in pixels, from 1 to <see cref="Limits.MaxSide"/>.</param>
    /// <returns>A new, tightly packed buffer holding the scaled picture.</returns>
    /// <exception cref="ArgumentException"><paramref name="srcRgba"/> is shorter than the source grid needs.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A dimension is outside 1 to <see cref="Limits.MaxSide"/>, or a grid exceeds the surface pixel budget.</exception>
    public static byte[] DownscaleRgbaBox(ReadOnlySpan<byte> srcRgba, int srcWidth, int srcHeight, int dstWidth, int dstHeight)
    {
        RequireRaster(srcWidth, srcHeight, srcRgba, dstWidth, dstHeight);
        var destination = new byte[dstWidth * dstHeight * BytesPerPixel];
        var columns = AreaTaps(srcWidth, dstWidth);
        var rows = AreaTaps(srcHeight, dstHeight);
        // Every destination pixel covers exactly srcWidth × srcHeight overlap units, so the three sums below
        // are exact integers and the one division at the end is the only place rounding can happen.
        double area = (double)srcWidth * srcHeight;

        for (int y = 0; y < dstHeight; y++)
        {
            int rowStart = rows.Offsets[y];
            int rowEnd = rows.Offsets[y + 1];
            int targetRow = y * dstWidth * BytesPerPixel;
            for (int x = 0; x < dstWidth; x++)
            {
                int columnStart = columns.Offsets[x];
                int columnEnd = columns.Offsets[x + 1];
                long red = 0, green = 0, blue = 0, alpha = 0;
                for (int row = rowStart; row < rowEnd; row++)
                {
                    int sourceRow = rows.Indices[row] * srcWidth * BytesPerPixel;
                    long rowOverlap = rows.Overlaps[row];
                    for (int column = columnStart; column < columnEnd; column++)
                    {
                        int at = sourceRow + columns.Indices[column] * BytesPerPixel;
                        long weight = rowOverlap * columns.Overlaps[column];
                        red += srcRgba[at] * weight;
                        green += srcRgba[at + 1] * weight;
                        blue += srcRgba[at + 2] * weight;
                        alpha += srcRgba[at + 3] * weight;
                    }
                }
                int target = targetRow + x * BytesPerPixel;
                destination[target] = ByteOf(red / area);
                destination[target + 1] = ByteOf(green / area);
                destination[target + 2] = ByteOf(blue / area);
                destination[target + 3] = ByteOf(alpha / area);
                HoldColorWithinAlpha(destination, target);
            }
        }
        return destination;
    }

    // ---- measuring without writing ----

    /// <summary>
    /// Measures every raster layer whose longest side exceeds <paramref name="widthThresholdPx"/>: what it
    /// holds, what <paramref name="scaleFactor"/> would leave, and how much decoded memory a pass would
    /// reclaim. Reads a <see cref="ProjectSnapshot"/>, so a saved package and an unsaved document are
    /// measured the same way, and writes nothing. Layers the format gives no raster of their own — folders,
    /// adjustments, editable text, shapes, web scenes — are measured as
    /// <see cref="LayerProxyReadiness.NotRaster"/> and are never eligible.
    /// </summary>
    /// <param name="snapshot">The project to measure.</param>
    /// <param name="widthThresholdPx">The longest side, in pixels, a raster must exceed to be measured.</param>
    /// <param name="scaleFactor">The factor to measure with, from 0 to 1, exclusive.</param>
    /// <exception cref="ArgumentNullException"><paramref name="snapshot"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The threshold is outside 1 to <see cref="Limits.MaxSide"/>, or the factor is outside 0–1 or not finite.</exception>
    public static LayerProxyAudit AuditLayers(ProjectSnapshot snapshot, int widthThresholdPx = DefaultWidthThresholdPx,
        double scaleFactor = DefaultScaleFactor)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        RequireThreshold(widthThresholdPx);
        RequireScaleFactor(scaleFactor);

        var candidates = new List<LayerProxyCandidate>();
        foreach (var layer in snapshot.Manifest.Layers)
        {
            if (!snapshot.Images.TryGetValue(layer.Id, out var image)) continue;
            if (Math.Max(image.Width, image.Height) <= widthThresholdPx) continue;
            candidates.Add(Measure(layer, image, scaleFactor, DefaultMinDimensionPx, widthThresholdPx));
        }
        return new LayerProxyAudit
        {
            WidthThresholdPx = widthThresholdPx,
            ScaleFactor = scaleFactor,
            Candidates = candidates,
        };
    }

    // ---- the passes ----

    /// <summary>
    /// Replaces one layer's raster with a downscaled proxy as one undoable step, and leaves the layer's
    /// placement exactly as it was so the layer covers the same canvas box.
    /// <para>
    /// The proxy's size is <paramref name="scaleFactor"/> of the raster rounded half away from zero on each
    /// axis, raised to <paramref name="minDimensionPx"/> when the factor would go below it, and never larger
    /// than the raster itself. When that lands on the raster's own size — a picture already inside the floor —
    /// there is nothing to take and the call is refused. Everything the format pins to the layer stays pinned:
    /// the id, the name, the asset name, the mask, the effects and every keyframe; only the pixel asset's
    /// resolution changes, so the next save writes the smaller PNG under the same name.
    /// </para>
    /// <para>
    /// A folder, an adjustment, editable text, a shape, a web scene, a layer with no stored raster, a layer
    /// locked against pixel or transparency edits, a document in the middle of a text draft, and a document
    /// that moved while the step was being prepared are all refused with
    /// <see cref="LayerProxyResult.Applied"/> false and nothing written — no pixels, no history step.
    /// </para>
    /// </summary>
    /// <param name="doc">The document to edit.</param>
    /// <param name="layerId">The raster layer to proxy.</param>
    /// <param name="scaleFactor">The width and height fraction to keep, from 0 to 1, exclusive.</param>
    /// <param name="minDimensionPx">The smallest side a proxy may reach, in pixels.</param>
    /// <returns>What was taken, or why nothing was.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The factor is outside 0–1 or not finite, or the floor is outside 1 to <see cref="Limits.MaxSide"/>.</exception>
    public static LayerProxyResult GenerateProxyForLayer(EditorDocument doc, Guid layerId,
        double scaleFactor = DefaultScaleFactor, int minDimensionPx = DefaultMinDimensionPx)
    {
        ArgumentNullException.ThrowIfNull(doc);
        RequireScaleFactor(scaleFactor);
        RequireMinDimension(minDimensionPx);
        if (doc.ActiveTextDraft is not null)
            return Refused(Unknown(layerId, "The document is between history steps while a text draft is open."), 0, 0, DraftMessage);

        var layer = doc.Snapshot.Manifest.Layers.FirstOrDefault(candidate => candidate.Id == layerId);
        if (layer is null)
        {
            return Refused(Unknown(layerId, $"No layer in the document has the id {ProjectValidator.Uuid(layerId)}."),
                0, 0, $"No layer in the document has the id {ProjectValidator.Uuid(layerId)}, so there was nothing to proxy.");
        }

        var image = doc.Snapshot.Images.GetValueOrDefault(layerId);
        var measured = Measure(layer, image, scaleFactor, minDimensionPx, widthThresholdPx: null);
        double placementWidth = layer.Transform.Size.Width, placementHeight = layer.Transform.Size.Height;
        if (!measured.IsEligible) return Refused(measured, placementWidth, placementHeight, measured.Reason);
        if (!doc.CanEditLayer(layerId, LayerLocks.Pixels | LayerLocks.Transparency))
        {
            return Refused(measured, placementWidth, placementHeight,
                "The layer is locked against pixel or transparency edits, so its proxy was not taken; unlock it first.");
        }

        var proxy = ProxyRaster(image!, measured.ProxyWidth, measured.ProxyHeight);
        bool written = false;
        EditorDocument.AutomationEdit edit;
        try
        {
            edit = doc.PrepareAutomation(draft => written = draft.ReplaceLayerImage(layerId, proxy), GenerateProxyOperation);
            if (!written || !edit.Commit()) return Refused(measured, placementWidth, placementHeight, StaleMessage);
        }
        catch (ProjectFormatException)
        {
            return Refused(measured, placementWidth, placementHeight, UnchangedMessage);
        }
        catch (ArgumentException)
        {
            return Refused(measured, placementWidth, placementHeight, UnchangedMessage);
        }
        catch (InvalidOperationException)
        {
            return Refused(measured, placementWidth, placementHeight, UnchangedMessage);
        }

        var placed = doc.Snapshot.Manifest.Layers.FirstOrDefault(candidate => candidate.Id == layerId) ?? layer;
        double canvasScale = measured.ProxyWidth > 0 ? placed.Transform.Size.Width / measured.ProxyWidth : 0;
        return new LayerProxyResult
        {
            Operation = GenerateProxyOperation,
            Applied = true,
            Layer = measured,
            PlacementWidth = placed.Transform.Size.Width,
            PlacementHeight = placed.Transform.Size.Height,
            CanvasScaleFactor = canvasScale,
            Note = $"Cut {measured.LayerName}'s raster from {measured.SourceWidth} × {measured.SourceHeight} to "
                + $"{measured.ProxyWidth} × {measured.ProxyHeight} and reclaimed {measured.SavedBytes} byte(s) of decoded "
                + "pixels as one Undo step. The placement is untouched, so the layer still covers the same canvas box and "
                + "the next save writes the smaller PNG under the same asset name.",
        };
    }

    /// <summary>
    /// Proxies every raster layer whose longest side exceeds <paramref name="widthThresholdPx"/>, in one
    /// undoable step for the whole pass. The long side is what is measured, so a portrait 4K plate is caught
    /// as well as a landscape one, and the pixel floor keeps a picture that is already small from losing detail.
    /// <para>
    /// Layers the format gives no raster of their own are skipped, and so is any layer locked against pixel or
    /// transparency edits — a lock is a document decision the pass must respect rather than work around. All
    /// replacements land in one <see cref="EditorDocument.AutomationEdit"/>, so one
    /// <see cref="EditorDocument.Undo"/> puts every previous raster back. When no layer qualifies the call
    /// reports <see cref="LayerProxyBatchResult.Applied"/> false, saves nothing and publishes no history step.
    /// </para>
    /// </summary>
    /// <param name="doc">The document to edit.</param>
    /// <param name="widthThresholdPx">The longest side, in pixels, a raster must exceed to be proxied.</param>
    /// <param name="scaleFactor">The width and height fraction to keep, from 0 to 1, exclusive.</param>
    /// <returns>Which layers were shrunk and how many bytes that reclaimed, or why nothing was.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The threshold is outside 1 to <see cref="Limits.MaxSide"/>, or the factor is outside 0–1 or not finite.</exception>
    public static LayerProxyBatchResult GenerateProxiesForLargeLayers(EditorDocument doc,
        int widthThresholdPx = DefaultWidthThresholdPx, double scaleFactor = DefaultScaleFactor)
    {
        ArgumentNullException.ThrowIfNull(doc);
        RequireThreshold(widthThresholdPx);
        RequireScaleFactor(scaleFactor);
        if (doc.ActiveTextDraft is not null) return NoBatch(widthThresholdPx, scaleFactor, DraftMessage);

        var audit = AuditLayers(doc.Snapshot, widthThresholdPx, scaleFactor);
        if (audit.Candidates.Count == 0)
        {
            return NoBatch(widthThresholdPx, scaleFactor,
                $"No raster layer in the document has a side longer than {widthThresholdPx} pixel(s), so nothing was proxied.");
        }

        var planned = new List<PlannedProxy>();
        int locked = 0;
        foreach (var candidate in audit.Candidates)
        {
            if (!candidate.IsEligible) continue;
            if (!doc.CanEditLayer(candidate.LayerId, LayerLocks.Pixels | LayerLocks.Transparency))
            {
                locked++;
                continue;
            }
            if (doc.Snapshot.Images.GetValueOrDefault(candidate.LayerId) is not { } image) continue;
            planned.Add(new PlannedProxy(candidate, ProxyRaster(image, candidate.ProxyWidth, candidate.ProxyHeight)));
        }
        if (planned.Count == 0)
        {
            string why = locked > 0
                ? $"{locked} raster layer(s) above {widthThresholdPx} pixel(s) are locked against pixel or transparency edits, "
                    + "so none of them was proxied; unlock them first."
                : $"Every raster layer above {widthThresholdPx} pixel(s) is already inside the {DefaultMinDimensionPx}-pixel "
                    + "floor, so there was nothing to take.";
            return NoBatch(widthThresholdPx, scaleFactor, why);
        }

        var proxied = new List<LayerProxyCandidate>(planned.Count);
        EditorDocument.AutomationEdit edit;
        try
        {
            edit = doc.PrepareAutomation(draft =>
            {
                foreach (var plan in planned)
                {
                    if (draft.ReplaceLayerImage(plan.Candidate.LayerId, plan.Proxy)) proxied.Add(plan.Candidate);
                }
            }, GenerateProxiesOperation);
            if (proxied.Count == 0 || !edit.Commit()) return NoBatch(widthThresholdPx, scaleFactor, StaleMessage);
        }
        catch (ProjectFormatException)
        {
            return NoBatch(widthThresholdPx, scaleFactor, UnchangedMessage);
        }
        catch (ArgumentException)
        {
            return NoBatch(widthThresholdPx, scaleFactor, UnchangedMessage);
        }
        catch (InvalidOperationException)
        {
            return NoBatch(widthThresholdPx, scaleFactor, UnchangedMessage);
        }

        long source = proxied.Sum(candidate => candidate.SourceBytes);
        long saved = proxied.Sum(candidate => candidate.SavedBytes);
        return new LayerProxyBatchResult
        {
            Operation = GenerateProxiesOperation,
            Applied = true,
            WidthThresholdPx = widthThresholdPx,
            ScaleFactor = scaleFactor,
            Proxied = proxied,
            Note = $"Proxied {proxied.Count} layer(s) above {widthThresholdPx} pixel(s), cutting {source} byte(s) of decoded "
                + $"raster to {source - saved} and reclaiming {saved} byte(s) as one Undo step."
                + (locked > 0 ? $" {locked} locked layer(s) were left alone." : ""),
        };
    }

    // ---- measuring one layer ----

    /// <summary>One planned replacement: the measurement a reply reports and the pixels to write.</summary>
    private sealed record PlannedProxy(LayerProxyCandidate Candidate, Surface Proxy);

    /// <summary>
    /// Measures one layer against a request. Pure: it reads the record and the raster and decides, which is
    /// what lets the audit and the two passes share one rule for what "eligible" means.
    /// </summary>
    private static LayerProxyCandidate Measure(ProjectLayerRecord layer, Surface? image, double scaleFactor,
        int minDimensionPx, int? widthThresholdPx)
    {
        if (NoRasterReason(layer) is { } blocker) return Unmeasured(layer, blocker);
        if (image is null)
            return Unmeasured(layer, "The document holds no decoded raster for the layer's asset, so there is nothing to proxy.");

        var (proxyWidth, proxyHeight) = ProxySize(image.Width, image.Height, scaleFactor, minDimensionPx);
        LayerProxyReadiness readiness;
        string reason;
        if (widthThresholdPx is { } threshold && Math.Max(image.Width, image.Height) <= threshold)
        {
            readiness = LayerProxyReadiness.UnderThreshold;
            reason = $"The raster's longest side is {Math.Max(image.Width, image.Height)} pixel(s), at or under the "
                + $"{threshold}-pixel threshold, so a pass would leave it alone.";
        }
        else if (proxyWidth >= image.Width && proxyHeight >= image.Height)
        {
            readiness = LayerProxyReadiness.AtTheFloor;
            reason = $"At {scaleFactor * 100:0}% the raster would come to {proxyWidth} × {proxyHeight}, at or under the "
                + $"{minDimensionPx}-pixel floor, so there is nothing to take.";
        }
        else
        {
            readiness = LayerProxyReadiness.Eligible;
            reason = $"A proxy would cut the raster from {image.Width} × {image.Height} to {proxyWidth} × {proxyHeight} "
                + $"and reclaim {((long)image.Width * image.Height - (long)proxyWidth * proxyHeight) * BytesPerPixel} byte(s).";
        }
        return new LayerProxyCandidate
        {
            LayerId = layer.Id,
            LayerName = layer.Name,
            SourceWidth = image.Width,
            SourceHeight = image.Height,
            ProxyWidth = proxyWidth,
            ProxyHeight = proxyHeight,
            Readiness = readiness,
            Reason = reason,
        };
    }

    /// <summary>Why a layer record holds no raster of its own, or null when it holds one.</summary>
    private static string? NoRasterReason(ProjectLayerRecord layer)
    {
        if (layer.IsGroupOrFalse) return "A folder holds no raster of its own, so it has no proxy to take.";
        if (layer.Adjustment is not null) return "An adjustment layer renders from the layers under it and holds no raster of its own.";
        if (layer.Text is not null) return "An editable text layer rasterizes as it draws, so it has no stored raster to proxy.";
        if (layer.Shape is not null) return "A shape layer rasterizes as it draws, so it has no stored raster to proxy.";
        if (layer.WebScene is not null) return "A web scene renders from its own source, so it has no stored raster to proxy.";
        if (layer.ImageFile is null) return "The layer names no raster asset, so there is nothing to proxy.";
        return null;
    }

    private static LayerProxyCandidate Unmeasured(ProjectLayerRecord layer, string reason) => new()
    {
        LayerId = layer.Id,
        LayerName = layer.Name,
        SourceWidth = 0,
        SourceHeight = 0,
        ProxyWidth = 0,
        ProxyHeight = 0,
        Readiness = LayerProxyReadiness.NotRaster,
        Reason = reason,
    };

    /// <summary>A measurement for an id no layer answered to, so a refusal still reports something usable.</summary>
    private static LayerProxyCandidate Unknown(Guid layerId, string reason) => new()
    {
        LayerId = layerId,
        LayerName = "",
        SourceWidth = 0,
        SourceHeight = 0,
        ProxyWidth = 0,
        ProxyHeight = 0,
        Readiness = LayerProxyReadiness.NotRaster,
        Reason = reason,
    };

    /// <summary>
    /// The proxy size a factor gives one raster: the factor rounded half away from zero, raised to the floor,
    /// and never larger than the raster itself. The floor therefore never enlarges tiny pictures — a 50 × 40
    /// raster stays 50 × 40 — which is what keeps a document full of small layers from churning history.
    /// </summary>
    private static (int Width, int Height) ProxySize(int width, int height, double scaleFactor, int minDimensionPx) =>
        (ProxyDimension(width, scaleFactor, minDimensionPx), ProxyDimension(height, scaleFactor, minDimensionPx));

    private static int ProxyDimension(int source, double scaleFactor, int minDimensionPx)
    {
        int scaled = (int)Math.Round(source * scaleFactor, MidpointRounding.AwayFromZero);
        return Math.Min(source, Math.Max(scaled, minDimensionPx));
    }

    // ---- writing pixels ----

    /// <summary>
    /// The proxy raster for one stored surface: the surface's own strides packed away, the box filter run
    /// over the pixels, and the result handed back as a new owned <see cref="Surface"/>.
    /// </summary>
    private static Surface ProxyRaster(Surface source, int width, int height)
    {
        var packed = Packed(source);
        var pixels = DownscaleRgbaBox(packed.Pixels, packed.Width, packed.Height, width, height);
        return new Surface(width, height, pixels, width * BytesPerPixel);
    }

    /// <summary>
    /// The same grid with rows packed to <c>width * 4</c> bytes. Every surface the port decodes or generates is
    /// already packed, so this hands the original object back; a padded grid is copied once rather than
    /// resampled row by row.
    /// </summary>
    private static Surface Packed(Surface surface)
    {
        if (surface.Stride == surface.Width * BytesPerPixel) return surface;
        var packed = new Surface(surface.Width, surface.Height);
        for (int y = 0; y < surface.Height; y++)
        {
            surface.Pixels.AsSpan(y * surface.Stride, surface.Width * BytesPerPixel)
                .CopyTo(packed.Pixels.AsSpan(y * packed.Stride));
        }
        return packed;
    }

    // ---- pixel arithmetic ----

    /// <summary>The two taps one axis of the bilinear sample reads, and how much of the far tap it takes.</summary>
    private static (int[] Left, int[] Right, double[] Weight) SampleAxis(int sourceSize, int targetSize)
    {
        var left = new int[targetSize];
        var right = new int[targetSize];
        var weight = new double[targetSize];
        double step = (double)sourceSize / targetSize;
        for (int target = 0; target < targetSize; target++)
        {
            double sample = Math.Clamp((target + 0.5) * step - 0.5, 0, sourceSize - 1);
            int near = (int)sample;
            if (near >= sourceSize - 1)
            {
                left[target] = sourceSize - 1;
                right[target] = sourceSize - 1;
            }
            else
            {
                left[target] = near;
                right[target] = near + 1;
                weight[target] = sample - near;
            }
        }
        return (left, right, weight);
    }

    /// <summary>How one axis of the box filter maps a target pixel onto the source columns it covers.</summary>
    private readonly record struct AxisTaps(int[] Offsets, int[] Indices, int[] Overlaps);

    /// <summary>
    /// The source columns one axis reduces onto, in a compressed-row layout: <paramref name="Offsets"/> gives
    /// each target pixel its slice of the index and overlap arrays.
    /// <para>
    /// Both axes are measured in units of <c>1 / targetSize</c>, so a target pixel's interval is
    /// <c>[target * sourceSize, (target + 1) * sourceSize)</c> and a source column spans
    /// <c>[source * targetSize, (source + 1) * targetSize)</c> — all integers, and every overlap with them is an
    /// exact integer too. That is what keeps a fractional reduction honest: four columns onto three give the
    /// middle pixel two halves of two source columns, and the average comes out exactly 127.5 rather than one
    /// floating-point step below it.
    /// </para>
    /// </summary>
    private static AxisTaps AreaTaps(int sourceSize, int targetSize)
    {
        int perTarget = (int)Math.Ceiling((double)sourceSize / targetSize) + 2;
        var offsets = new int[targetSize + 1];
        var indices = new int[targetSize * perTarget];
        var overlaps = new int[targetSize * perTarget];
        int cursor = 0;
        for (int target = 0; target < targetSize; target++)
        {
            offsets[target] = cursor;
            int start = target * sourceSize;
            int end = start + sourceSize;
            int first = start / targetSize;
            int last = (end - 1) / targetSize;
            for (int source = first; source <= last; source++)
            {
                int overlap = Math.Min(end, (source + 1) * targetSize) - Math.Max(start, source * targetSize);
                if (overlap <= 0) continue;
                indices[cursor] = source;
                overlaps[cursor] = overlap;
                cursor++;
            }
        }
        offsets[targetSize] = cursor;
        return new AxisTaps(offsets, indices, overlaps);
    }

    /// <summary>One 0–255 value rounded half away from zero and clamped, the way the rest of the port rounds a byte.</summary>
    private static byte ByteOf(double value) => (byte)Math.Clamp((int)(value + 0.5), 0, 255);

    /// <summary>
    /// Holds a premultiplied pixel legal: a color channel may never be brighter than the alpha it carries,
    /// and rounding a resampled edge can push one a single level past it.
    /// </summary>
    private static void HoldColorWithinAlpha(byte[] pixels, int at)
    {
        byte alpha = pixels[at + 3];
        for (int channel = 0; channel < 3; channel++)
        {
            if (pixels[at + channel] > alpha) pixels[at + channel] = alpha;
        }
    }

    // ---- argument rules and replies ----

    private const string DraftMessage = "Finish the open text draft first: the document is between history steps.";

    private const string UnchangedMessage =
        "The proxy pass was refused and the document is unchanged: a protected layer is in the way, or the manifest "
        + "would not survive validation.";

    private const string StaleMessage =
        "The document changed while the proxy was being prepared, so nothing was applied. Run the pass again.";

    /// <summary>Checks one RGBA8 grid pair before a sampler touches a byte, so a bad call throws instead of writing.</summary>
    private static void RequireRaster(int srcWidth, int srcHeight, ReadOnlySpan<byte> srcRgba, int dstWidth, int dstHeight)
    {
        if (srcWidth is < 1 or > Limits.MaxSide)
            throw new ArgumentOutOfRangeException(nameof(srcWidth), $"The source width must be from 1 to {Limits.MaxSide} pixels.");
        if (srcHeight is < 1 or > Limits.MaxSide)
            throw new ArgumentOutOfRangeException(nameof(srcHeight), $"The source height must be from 1 to {Limits.MaxSide} pixels.");
        if (dstWidth is < 1 or > Limits.MaxSide)
            throw new ArgumentOutOfRangeException(nameof(dstWidth), $"The destination width must be from 1 to {Limits.MaxSide} pixels.");
        if (dstHeight is < 1 or > Limits.MaxSide)
            throw new ArgumentOutOfRangeException(nameof(dstHeight), $"The destination height must be from 1 to {Limits.MaxSide} pixels.");
        if ((long)srcWidth * srcHeight > Limits.MaxSurfacePixels)
            throw new ArgumentOutOfRangeException(nameof(srcWidth), "The source exceeds the surface pixel budget.");
        if ((long)dstWidth * dstHeight > Limits.MaxSurfacePixels)
            throw new ArgumentOutOfRangeException(nameof(dstWidth), "The destination exceeds the surface pixel budget.");
        long needed = (long)srcWidth * srcHeight * BytesPerPixel;
        if (srcRgba.Length < needed)
            throw new ArgumentException($"The source buffer holds {srcRgba.Length} byte(s), but a {srcWidth} × {srcHeight} RGBA8 raster needs {needed}.", nameof(srcRgba));
    }

    private static void RequireScaleFactor(double scaleFactor)
    {
        if (!double.IsFinite(scaleFactor) || scaleFactor is <= 0 or >= 1)
            throw new ArgumentOutOfRangeException(nameof(scaleFactor), "The scale factor must be greater than 0 and less than 1.");
    }

    private static void RequireMinDimension(int minDimensionPx)
    {
        if (minDimensionPx is < 1 or > Limits.MaxSide)
            throw new ArgumentOutOfRangeException(nameof(minDimensionPx), $"The pixel floor must be from 1 to {Limits.MaxSide} pixels.");
    }

    private static void RequireThreshold(int widthThresholdPx)
    {
        if (widthThresholdPx is < 1 or > Limits.MaxSide)
            throw new ArgumentOutOfRangeException(nameof(widthThresholdPx), $"The threshold must be from 1 to {Limits.MaxSide} pixels.");
    }

    private static LayerProxyResult Refused(LayerProxyCandidate layer, double placementWidth, double placementHeight, string note) => new()
    {
        Operation = GenerateProxyOperation,
        Applied = false,
        Layer = layer,
        PlacementWidth = placementWidth,
        PlacementHeight = placementHeight,
        CanvasScaleFactor = 0,
        Note = note,
    };

    private static LayerProxyBatchResult NoBatch(int widthThresholdPx, double scaleFactor, string note) => new()
    {
        Operation = GenerateProxiesOperation,
        Applied = false,
        WidthThresholdPx = widthThresholdPx,
        ScaleFactor = scaleFactor,
        Proxied = [],
        Note = note,
    };
}
