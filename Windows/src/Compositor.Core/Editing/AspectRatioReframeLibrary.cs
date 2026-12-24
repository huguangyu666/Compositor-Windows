using System.Text;

namespace Compositor.Core;

/// <summary>
/// The reframe canvases the MCP tool advertises: one click carries an open 16:9 edit onto a
/// vertical short-video frame, a square feed post or cinema scope, without touching the artwork.
/// </summary>
public enum ReframeAspectPreset
{
    /// <summary>9:16 at 1080 x 1920 — TikTok, Douyin, Reels and Shorts.</summary>
    Vertical9x16,

    /// <summary>1:1 at 1080 x 1080 — the square feed and album cover.</summary>
    Square1x1,

    /// <summary>16:9 at 1920 x 1080 — the ordinary landscape cut, and the shape most edits open in.</summary>
    Widescreen16x9,

    /// <summary>2.39:1 at 2560 x 1080 — cinema scope, the same frame the export menu labels 2.39:1.</summary>
    Cinema239,
}

/// <summary>
/// How the artwork meets a reframed canvas. A reframe never stretches pixels: <see cref="CoverCrop"/>
/// fills the frame and crops the overflow, <see cref="FitWithBlurBackdrop"/> keeps the whole picture
/// and fills the leftover bands with a soft blurred copy of the same composite.
/// </summary>
public enum ReframeFitMode
{
    /// <summary>Scale so the frame is covered, then crop the overflow: the social default.</summary>
    CoverCrop,

    /// <summary>Scale so the whole picture stays visible, and lay a blurred backdrop under the bands.</summary>
    FitWithBlurBackdrop,
}

/// <summary>
/// One-click aspect-ratio reframe for an open document: the canvas becomes the target size and every
/// layer placement, placed mask, guide and PositionX/PositionY key is carried through one uniform
/// canvas-to-canvas transform, so a horizontal 16:9 edit lands cleanly in a vertical 9:16
/// TikTok/Douyin/Reels frame, a 1:1 square or 2.39:1 cinema scope. Nothing is resampled and no pixel
/// is rewritten — the layers keep their own artwork — which is what makes the change reversible and
/// cheap; the one exception is the optional blurred backdrop, which is generated from a small render
/// of the current composite and becomes a normal raster layer at the bottom of the stack.
/// <para>
/// The whole reframe is published as a single undo step: it runs on the same detached draft
/// <see cref="EditorDocument.PrepareAutomation"/> gives every automation edit, so a refusal leaves the
/// document byte-for-byte as it was, and the result is validated by <see cref="ProjectValidator"/>
/// before the step lands. See <see cref="ExportPresetLibrary.ReframeCopy"/> for the same canvas
/// transform applied to a saved package instead of an open document.
/// </para>
/// </summary>
public static class AspectRatioReframeLibrary
{
    /// <summary>The name the blurred backdrop layer is created with (a taken name gains a number).</summary>
    public const string BackdropLayerName = "Blur Backdrop";

    /// <summary>How dark the blurred backdrop is laid down, as a multiplier on the composite's color:
    /// a full-strength copy would compete with the fitted picture, so the bands read as a soft matte.</summary>
    private const double BackdropBrightness = .72;

    /// <summary>Long side of the small canvas the backdrop is blurred on. Blurring a low-resolution
    /// copy and scaling it up is what makes the backdrop cheap and genuinely soft: one 360-pixel blur
    /// covers the whole frame, where a 1080-pixel one would cost millions of taps per frame.</summary>
    private const int BackdropWorkLongSide = 360;

    /// <summary>Long side the composite is rendered at for the backdrop, twice the work canvas so the
    /// downscale is not aliased.</summary>
    private const int BackdropRenderLongSide = 720;

    /// <summary>Blur radius as a fraction of the work canvas' long side.</summary>
    private const double BackdropBlurFraction = .035;

    /// <summary>Blur floor, so even a thumbnail-sized target keeps a visible softness.</summary>
    private const double MinimumBackdropBlur = 2;

    /// <summary>Blur ceiling: past this a blurred backdrop is an indistinct color wash.</summary>
    private const double MaximumBackdropBlur = 24;

    /// <summary>The largest placement side the format allows; a scaled layer never exceeds it.</summary>
    private const double MaximumPlacementSide = 300_000;

    private static readonly ReframeAspectPreset[] Presets = Enum.GetValues<ReframeAspectPreset>();

    /// <summary>Every preset, in the order the enum declares them.</summary>
    public static IReadOnlyList<ReframeAspectPreset> AllPresets { get; } = Array.AsReadOnly(Presets);

    /// <summary>
    /// The canvas a preset renders: the three social sizes and the cinema scope the export menu
    /// already offers, so a reframed edit and an export agree on the frame.
    /// </summary>
    public static (int Width, int Height) Dimensions(ReframeAspectPreset preset) => preset switch
    {
        ReframeAspectPreset.Vertical9x16 => (1080, 1920),
        ReframeAspectPreset.Square1x1 => (1080, 1080),
        ReframeAspectPreset.Cinema239 => (2560, 1080),
        _ => (1920, 1080),
    };

    /// <summary>The aspect ratio a preset labels itself with, as the export menu prints it.</summary>
    public static string AspectLabel(ReframeAspectPreset preset) => preset switch
    {
        ReframeAspectPreset.Vertical9x16 => "9:16",
        ReframeAspectPreset.Square1x1 => "1:1",
        ReframeAspectPreset.Cinema239 => "2.39:1",
        _ => "16:9",
    };

    /// <summary>The tool-safe name of a preset: <c>vertical9x16</c> rather than <c>Vertical9x16</c>.</summary>
    public static string Name(ReframeAspectPreset preset) => preset switch
    {
        ReframeAspectPreset.Vertical9x16 => "vertical9x16",
        ReframeAspectPreset.Square1x1 => "square1x1",
        ReframeAspectPreset.Cinema239 => "cinema239",
        _ => "widescreen16x9",
    };

    /// <summary>The tool-safe name of a fit mode: <c>coverCrop</c> or <c>fitWithBlurBackdrop</c>.</summary>
    public static string Name(ReframeFitMode mode) => mode switch
    {
        ReframeFitMode.FitWithBlurBackdrop => "fitWithBlurBackdrop",
        _ => "coverCrop",
    };

    /// <summary>
    /// Reads a preset from a tool call. The tool name, the enum member and the aspect label are all
    /// accepted, ignoring case and punctuation, so <c>9:16</c>, <c>Vertical9x16</c> and
    /// <c>vertical9x16</c> name the same frame.
    /// </summary>
    public static bool TryParsePreset(string? text, out ReframeAspectPreset preset)
    {
        preset = default;
        string wanted = Normalized(text);
        if (wanted.Length == 0) return false;
        foreach (var candidate in Presets)
        {
            if (string.Equals(Normalized(Name(candidate)), wanted, StringComparison.Ordinal)
                || string.Equals(Normalized(candidate.ToString()), wanted, StringComparison.Ordinal)
                || string.Equals(Normalized(AspectLabel(candidate)), wanted, StringComparison.Ordinal))
            {
                preset = candidate;
                return true;
            }
        }
        return false;
    }

    /// <summary>Reads a fit mode from a tool call; the enum member and the tool name both resolve.</summary>
    public static bool TryParseFitMode(string? text, out ReframeFitMode mode)
    {
        mode = default;
        string wanted = Normalized(text);
        if (wanted.Length == 0) return false;
        foreach (var candidate in Enum.GetValues<ReframeFitMode>())
        {
            if (string.Equals(Normalized(Name(candidate)), wanted, StringComparison.Ordinal)
                || string.Equals(Normalized(candidate.ToString()), wanted, StringComparison.Ordinal))
            {
                mode = candidate;
                return true;
            }
        }
        // Hand-typed synonyms: the two modes are "fill and crop" and "fit and blur".
        ReframeFitMode? synonym = wanted switch
        {
            "cover" or "crop" or "fill" or "smartcrop" => ReframeFitMode.CoverCrop,
            "fit" or "contain" or "letterbox" or "blur" or "blurbackdrop" => ReframeFitMode.FitWithBlurBackdrop,
            _ => null,
        };
        if (synonym is not { } resolved) return false;
        mode = resolved;
        return true;
    }

    /// <summary>
    /// What one reframe did, in the units a client can report to a person: the frame it came from and
    /// landed on, the single scale and centering offset every placement was carried by, how much of the
    /// project moved, and the backdrop it generated when asked to.
    /// </summary>
    /// <param name="SourceWidth">Canvas width before the reframe.</param>
    /// <param name="SourceHeight">Canvas height before the reframe.</param>
    /// <param name="TargetWidth">Canvas width after the reframe.</param>
    /// <param name="TargetHeight">Canvas height after the reframe.</param>
    /// <param name="Mode">The fit mode the reframe ran with.</param>
    /// <param name="Scale">The uniform factor every placement was scaled by. Cover takes the larger of
    /// the two canvas ratios (fill and crop), fit the smaller (keep the whole picture).</param>
    /// <param name="OffsetX">The horizontal centering offset, in target pixels. Negative when the
    /// scaled picture is wider than the frame and the sides are cropped.</param>
    /// <param name="OffsetY">The vertical centering offset, in target pixels.</param>
    /// <param name="LayersReframed">Layers whose transform was mapped.</param>
    /// <param name="MaskPlacementsReframed">Placed masks mapped along with their layers.</param>
    /// <param name="GuidesReframed">Canvas guides mapped.</param>
    /// <param name="KeyframesReframed">PositionX/PositionY keys mapped.</param>
    /// <param name="BackdropLayerId">The generated blurred backdrop layer, or null when the mode or the
    /// aspect did not need one.</param>
    /// <param name="Changed">Whether the document actually changed. False when the project already had
    /// the target canvas, in which case no undo step was published.</param>
    public sealed record ReframeResult(
        int SourceWidth,
        int SourceHeight,
        int TargetWidth,
        int TargetHeight,
        ReframeFitMode Mode,
        double Scale,
        double OffsetX,
        double OffsetY,
        int LayersReframed,
        int MaskPlacementsReframed,
        int GuidesReframed,
        int KeyframesReframed,
        Guid? BackdropLayerId,
        bool Changed);

    /// <summary>Reframes an open document onto a named preset.</summary>
    /// <param name="doc">Document to reframe; the whole change is one undo step.</param>
    /// <param name="preset">The target frame: vertical, square, landscape or cinema scope.</param>
    /// <param name="mode">How the artwork meets the new frame; see <see cref="ReframeFitMode"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="preset"/> or <paramref name="mode"/> is undefined.</exception>
    public static ReframeResult Reframe(EditorDocument doc, ReframeAspectPreset preset, ReframeFitMode mode = ReframeFitMode.CoverCrop)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (!Enum.IsDefined(preset))
            throw new ArgumentOutOfRangeException(nameof(preset), preset, "Choose an advertised reframe preset.");
        var (width, height) = Dimensions(preset);
        return Reframe(doc, width, height, mode);
    }

    /// <summary>
    /// Reframes an open document onto an arbitrary width by height canvas. The canvas becomes the
    /// target size; every layer's transform, every placed mask, the guides and the PositionX/PositionY
    /// animation keys are carried through x' = x * scale + offset, so rotation, flips, sampling and the
    /// relative layout of the picture survive exactly. Groups and adjustment layers are mapped too:
    /// their own transforms are part of the document's geometry even though they draw no artwork.
    /// In <see cref="ReframeFitMode.FitWithBlurBackdrop"/> a soft, dimmed copy of the current composite,
    /// scaled to cover the frame, is added as the bottom layer.
    /// </summary>
    /// <param name="doc">Document to reframe; the whole change is one undo step.</param>
    /// <param name="targetWidth">New canvas width, 1 through <see cref="Limits.MaxSide"/>.</param>
    /// <param name="targetHeight">New canvas height, 1 through <see cref="Limits.MaxSide"/>.</param>
    /// <param name="mode">How the artwork meets the new frame; see <see cref="ReframeFitMode"/>.</param>
    /// <returns>What the reframe did, including the backdrop layer when one was generated.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A target side is outside the supported canvas
    /// range, the two sides together exceed the single-surface pixel budget, or the mode is undefined.</exception>
    /// <exception cref="InvalidOperationException">The document refuses the edit: a text draft is open, a
    /// layer is position-locked, the generated backdrop would exceed the document budget or the layer
    /// ceiling, or a mapped placement would leave the format's coordinate range. Nothing was changed.</exception>
    /// <exception cref="ProjectFormatException">The reframed manifest failed validation. Nothing was changed.</exception>
    public static ReframeResult Reframe(EditorDocument doc, int targetWidth, int targetHeight, ReframeFitMode mode = ReframeFitMode.CoverCrop)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (targetWidth is < 1 or > Limits.MaxSide)
            throw new ArgumentOutOfRangeException(nameof(targetWidth), targetWidth, "The target width is outside the supported canvas range.");
        if (targetHeight is < 1 or > Limits.MaxSide)
            throw new ArgumentOutOfRangeException(nameof(targetHeight), targetHeight, "The target height is outside the supported canvas range.");
        if ((long)targetWidth * targetHeight > Limits.MaxSurfacePixels)
            throw new ArgumentOutOfRangeException(nameof(targetWidth), targetWidth, "The target canvas exceeds the single-surface pixel budget.");
        if (!Enum.IsDefined(mode))
            throw new ArgumentOutOfRangeException(nameof(mode), mode, "Choose an advertised reframe fit mode.");

        var manifest = doc.Snapshot.Manifest;
        int sourceWidth = manifest.Width, sourceHeight = manifest.Height;

        // The two ratios are never mixed: one factor for both axes is what keeps a wide subject from
        // being squashed into a tall frame. Cover takes the larger ratio (fill and crop), fit the
        // smaller (keep the whole picture inside the frame).
        double horizontal = targetWidth / (double)sourceWidth;
        double vertical = targetHeight / (double)sourceHeight;
        double scale = mode == ReframeFitMode.CoverCrop ? Math.Max(horizontal, vertical) : Math.Min(horizontal, vertical);
        double offsetX = (targetWidth - sourceWidth * scale) / 2;
        double offsetY = (targetHeight - sourceHeight * scale) / 2;

        // A fit that leaves no band is the same picture it started as: a 9:16 project reframed to 9:16
        // needs no backdrop, and asking for one would only put a blurred copy behind its own artwork.
        bool needsBackdrop = mode == ReframeFitMode.FitWithBlurBackdrop
            && (targetWidth - sourceWidth * scale > .5 || targetHeight - sourceHeight * scale > .5);
        RefuseLockedOrBusy(doc, needsBackdrop ? (targetWidth, targetHeight) : null);

        // The backdrop is rendered from the composite as it stands now, before a single placement moves;
        // generating it inside the draft would see the reframed layers and blur the wrong picture.
        var backdrop = needsBackdrop ? BackdropSurface(doc.Snapshot, targetWidth, targetHeight) : null;

        int layers = 0, masks = 0, guides = 0, keys = 0;
        Guid? backdropId = null;
        bool ok = true;
        var edit = doc.PrepareAutomation(draft =>
        {
            var draftManifest = draft.Snapshot.Manifest;
            foreach (var layer in draftManifest.Layers)
            {
                var mapped = Mapped(layer.Transform, scale, offsetX, offsetY);
                if (!mapped.IsValid)
                    throw new InvalidOperationException($"\"{layer.Name}\" would land outside the format's coordinate range and the reframe was refused.");
                if (layer.MaskPlacement is { } placement)
                {
                    var mappedPlacement = Mapped(placement, scale, offsetX, offsetY);
                    if (!mappedPlacement.IsValid)
                        throw new InvalidOperationException($"The placed mask of \"{layer.Name}\" would land outside the format's coordinate range and the reframe was refused.");
                    layer.MaskPlacement = mappedPlacement;
                    masks++;
                }
                layer.Transform = mapped;
                layers++;
            }
            if (draftManifest.Guides is { } draftGuides)
            {
                foreach (var guide in draftGuides)
                {
                    guide.Position = guide.Position * scale + (guide.Axis == GuideAxis.Vertical ? offsetX : offsetY);
                    guides++;
                }
            }
            // Position keys are absolute layer centers (AnimationEvaluator.PlaceLayer), so they take the
            // very same scale-and-shift a transform's center does; frames and every other property stay.
            if (draftManifest.Timeline is { } timeline)
            {
                foreach (var track in timeline.Tracks)
                {
                    keys += track.PositionX.Count + track.PositionY.Count;
                    track.PositionX = track.PositionX.Select(key => key with { Value = key.Value * scale + offsetX }).ToList();
                    track.PositionY = track.PositionY.Select(key => key with { Value = key.Value * scale + offsetY }).ToList();
                }
            }
            draftManifest.Width = targetWidth;
            draftManifest.Height = targetHeight;

            if (backdrop is not null)
            {
                var active = draftManifest.ActiveLayerId;
                draftManifest.ActiveLayerId = null;
                var layer = draft.ImportImage(backdrop, BackdropLayerName);
                layer.Transform = new LayerTransform { Origin = PointD.Zero, Size = new SizeD(targetWidth, targetHeight) };
                // The manifest array runs bottom to top, so the backdrop joins the very bottom row:
                // it must sit behind every piece of the artwork it is there to support.
                ok &= draft.PlaceLayer(layer.Id, null, null, true);
                draftManifest.ActiveLayerId = active;
                backdropId = ok ? layer.Id : null;
            }
        }, "AspectRatioReframe");

        bool changed = edit.HasChanges;
        if (ok && edit.Commit())
        {
            return new ReframeResult(sourceWidth, sourceHeight, targetWidth, targetHeight, mode, scale, offsetX, offsetY,
                layers, masks, guides, keys, backdropId, changed);
        }
        throw new InvalidOperationException("The reframe could not be committed: the document changed while it was being prepared.");
    }

    /// <summary>
    /// Refuses what the draft would throw on anyway, with a message a client can show: an open text
    /// draft has no history step to land under, a position-locked layer must not move, and a generated
    /// backdrop is another surface at the bottom of the stack.
    /// </summary>
    private static void RefuseLockedOrBusy(EditorDocument doc, (int Width, int Height)? backdropSize)
    {
        if (doc.ActiveTextDraft is not null)
            throw new InvalidOperationException("Finish the text draft before reframing; an open draft has no history step to land under.");
        if (doc.LayerLockSettings.Count != 0
            && doc.Snapshot.Manifest.Layers.Any(layer => (doc.GetLayerLocks(layer.Id) & (LayerLocks.Position | LayerLocks.All)) != 0))
            throw new InvalidOperationException("A layer is position-locked and the reframe was refused. Unlock it first.");
        if (backdropSize is not { } size) return;
        var manifest = doc.Snapshot.Manifest;
        if (manifest.Layers.Count >= Limits.MaxLayers)
            throw new InvalidOperationException("The document is at its layer ceiling, so the blurred backdrop cannot be added.");
        long used = doc.Snapshot.Images.Values.Sum(surface => surface.PixelCount)
            + doc.Snapshot.Masks.Values.Sum(mask => (long)mask.Width * mask.Height);
        if (used + (long)size.Width * size.Height > Limits.DocumentPixelBudget)
            throw new InvalidOperationException("The blurred backdrop would exceed the document pixel budget and the reframe was refused.");
    }

    /// <summary>
    /// One placement mapped onto the reframed canvas, through the canvas transform x' = x * scale +
    /// offset. Rotation, flips and sampling are untouched, and a side that would fall under the
    /// one-pixel floor the format allows is grown to it.
    /// </summary>
    private static LayerTransform Mapped(LayerTransform transform, double scale, double offsetX, double offsetY) => new()
    {
        Origin = new PointD(transform.Origin.X * scale + offsetX, transform.Origin.Y * scale + offsetY),
        Size = new SizeD(
            Math.Clamp(transform.Size.Width * scale, 1, MaximumPlacementSide),
            Math.Clamp(transform.Size.Height * scale, 1, MaximumPlacementSide)),
        Rotation = transform.Rotation,
        FlipX = transform.FlipX,
        FlipY = transform.FlipY,
        Sampling = transform.Sampling,
    };

    /// <summary>
    /// The blurred backdrop: the document's own composite, rendered small, scaled to cover a canvas of
    /// the target aspect, blurred, scaled up to the target size and dimmed. Working at
    /// <see cref="BackdropWorkLongSide"/> keeps the blur cheap and makes it soft enough to read as a
    /// bokeh plate rather than a smeared copy of the film.
    /// </summary>
    private static Surface BackdropSurface(ProjectSnapshot snapshot, int targetWidth, int targetHeight)
    {
        int sourceWidth = snapshot.Manifest.Width, sourceHeight = snapshot.Manifest.Height;
        // Render at a reduced scale directly: a 4K project should not composite at 4K just to blur a
        // 360-pixel plate, and the compositor's scale is exact enough that no visible detail is lost.
        double renderScale = Math.Min(1, BackdropRenderLongSide / (double)Math.Max(sourceWidth, sourceHeight));
        var rendered = new CanvasCompositor(snapshot, renderScale, cacheLayers: false).Render();

        double step = BackdropWorkLongSide / (double)Math.Max(targetWidth, targetHeight);
        int workWidth = Math.Max(1, (int)Math.Round(targetWidth * step, MidpointRounding.AwayFromZero));
        int workHeight = Math.Max(1, (int)Math.Round(targetHeight * step, MidpointRounding.AwayFromZero));
        var work = new Surface(workWidth, workHeight);

        // Cover fill, in work-canvas pixels: the same geometry CoverCrop would use, so the blurred bands
        // continue the picture that is visible beside them.
        double cover = Math.Max(targetWidth / (double)sourceWidth, targetHeight / (double)sourceHeight);
        double drawWidth = sourceWidth * cover * step, drawHeight = sourceHeight * cover * step;
        var placed = new LayerTransform
        {
            Origin = new PointD((workWidth - drawWidth) / 2, (workHeight - drawHeight) / 2),
            Size = new SizeD(Math.Max(1, drawWidth), Math.Max(1, drawHeight)),
            Sampling = LayerSampling.HighQuality,
        };
        Resampler.Draw(rendered, placed, work, 0, 0, workWidth, workHeight, LayerSampling.HighQuality);

        double radius = Math.Clamp(Math.Max(workWidth, workHeight) * BackdropBlurFraction, MinimumBackdropBlur, MaximumBackdropBlur);
        AdjustmentEngine.ApplyGaussianBlur(radius, work, 0, 0, workWidth, workHeight);

        var backdrop = new Surface(targetWidth, targetHeight);
        Resampler.Draw(work, new LayerTransform
        {
            Origin = PointD.Zero,
            Size = new SizeD(targetWidth, targetHeight),
            Sampling = LayerSampling.Smooth,
        }, backdrop, 0, 0, targetWidth, targetHeight, LayerSampling.Smooth);

        // The plate is a matte, not a picture: it is laid down opaque and dimmed, so transparency in the
        // source cannot leave holes in the bands and the fitted artwork stays the brightest thing. The
        // blur mixed premultiplied bytes, so each pixel is un-premultiplied before it is dimmed; opaque
        // artwork is unchanged by that and a soft-edged subject keeps its own color instead of darkening.
        for (int index = 0; index < backdrop.Pixels.Length; index += 4)
        {
            double alpha = backdrop.Pixels[index + 3] / 255.0;
            double weight = alpha <= 0 ? 0 : BackdropBrightness / alpha;
            backdrop.Pixels[index] = Dimmed(backdrop.Pixels[index] * weight);
            backdrop.Pixels[index + 1] = Dimmed(backdrop.Pixels[index + 1] * weight);
            backdrop.Pixels[index + 2] = Dimmed(backdrop.Pixels[index + 2] * weight);
            backdrop.Pixels[index + 3] = 255;
        }
        return backdrop;
    }

    /// <summary>One dimmed channel, rounded the way the rest of the compositor rounds and clamped to a byte.</summary>
    private static byte Dimmed(double value) =>
        (byte)Math.Clamp(Math.Round(value, MidpointRounding.AwayFromZero), 0, 255);

    /// <summary>Case and punctuation folded away, so <c>9:16</c> and <c>Vertical9x16</c> compare
    /// through two spellings of the same frame.</summary>
    private static string Normalized(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var builder = new StringBuilder(text.Length);
        foreach (char character in text)
        {
            if (!char.IsLetterOrDigit(character)) continue;
            builder.Append(char.ToLowerInvariant(character));
        }
        return builder.ToString();
    }
}
