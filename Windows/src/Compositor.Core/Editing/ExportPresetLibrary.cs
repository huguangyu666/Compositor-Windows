namespace Compositor.Core;

/// <summary>
/// The built-in social and cinema export targets, plus the smart reframe that carries an open
/// project onto one of them. A reframe never stretches artwork: the canvas becomes the target
/// size and every placement is scaled by a single factor and re-centered, so a horizontal 16:9
/// edit lands cleanly in a vertical 9:16 TikTok/Douyin frame or in 2.39:1 cinema scope.
/// </summary>
public static class ExportPresetLibrary
{
    /// <summary>
    /// One export target: the canvas it renders, the frame rate it plays at, the video bitrate
    /// the encoder is asked for, and the aspect ratio the platform labels it with.
    /// </summary>
    public sealed record ExportPreset(string Id, string Name, int Width, int Height, int Fps, int VideoBitrateKbps, string AspectLabel);

    // Ordered by how often a new edit is delivered to them: the platforms first, the niche last.
    private static readonly ExportPreset[] Presets =
    [
        new("youtube_1080p60", "YouTube 1080p60", 1920, 1080, 60, 12000, "16:9"),
        new("bilibili_4k30", "Bilibili 4K30", 3840, 2160, 30, 24000, "16:9"),
        new("tiktok_vertical", "TikTok Vertical", 1080, 1920, 30, 10000, "9:16"),
        new("reels_vertical60", "Reels Vertical 60", 1080, 1920, 60, 14000, "9:16"),
        new("cinema_scope", "Cinema Scope", 2560, 1080, 24, 16000, "2.39:1"),
        new("amv_720p30", "AMV 720p30", 1280, 720, 30, 8000, "16:9"),
    ];

    /// <summary>Every built-in preset, in the order the export menu shows them.</summary>
    public static IReadOnlyList<ExportPreset> All { get; } = Array.AsReadOnly(Presets);

    /// <summary>
    /// The preset with this id, or null when there is none. The lookup ignores case and
    /// surrounding whitespace, so a stored or typed id still resolves.
    /// </summary>
    public static ExportPreset? Find(string id) => string.IsNullOrWhiteSpace(id)
        ? null
        : Presets.FirstOrDefault(preset => string.Equals(preset.Id, id.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// A copy of <paramref name="source"/> reframed onto a <paramref name="targetWidth"/> by
    /// <paramref name="targetHeight"/> canvas. The manifest is deep-cloned through
    /// <see cref="ManifestJson"/> — never mutated in place — and the layer pixels are shared by
    /// reference, so a reframed copy costs no image memory until it is edited.
    /// <para>
    /// One uniform factor does the scaling: the larger of the horizontal and vertical ratios for
    /// cover fill (the frame is filled and the overflow is cropped, the social default), the
    /// smaller for a contain fit (the whole picture stays visible inside letterboxing). Each
    /// non-group, non-adjustment layer's transform, an attached mask's placement, the guides, and
    /// the PositionX/PositionY animation keys are mapped through the same canvas-to-canvas
    /// transform, so rotation, flipping, the layer's own aspect ratio and every move on the
    /// timeline survive exactly. Groups and adjustment layers carry no artwork of their own and
    /// keep their transforms; their children are what move.
    /// </para>
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A target side is outside the supported canvas range.</exception>
    /// <exception cref="ProjectFormatException">The source, or the reframed result, is not a valid project.</exception>
    public static ProjectSnapshot ReframeCopy(ProjectSnapshot source, int targetWidth, int targetHeight, bool coverFill = true)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (targetWidth is < 1 or > Limits.MaxSide)
            throw new ArgumentOutOfRangeException(nameof(targetWidth), targetWidth, "The target width is outside the supported canvas range.");
        if (targetHeight is < 1 or > Limits.MaxSide)
            throw new ArgumentOutOfRangeException(nameof(targetHeight), targetHeight, "The target height is outside the supported canvas range.");

        // The source is a project the caller already has open. Refuse what the format refuses up
        // front, so a damaged manifest cannot be scaled into a plausible-looking snapshot.
        ProjectValidator.Validate(source.Manifest);

        int sourceWidth = source.Manifest.Width, sourceHeight = source.Manifest.Height;
        var manifest = ManifestJson.Deserialize(ManifestJson.Serialize(source.Manifest));
        if (targetWidth != sourceWidth || targetHeight != sourceHeight)
        {
            // One factor for both axes: scaling them separately is exactly the stretch that turns
            // a wide subject into a tall one. Cover takes the larger ratio (fill and crop), contain
            // the smaller (fit and letterbox).
            double horizontal = targetWidth / (double)sourceWidth;
            double vertical = targetHeight / (double)sourceHeight;
            double scale = coverFill ? Math.Max(horizontal, vertical) : Math.Min(horizontal, vertical);
            double offsetX = (targetWidth - sourceWidth * scale) / 2;
            double offsetY = (targetHeight - sourceHeight * scale) / 2;

            foreach (var layer in manifest.Layers)
            {
                if (layer.IsGroupOrFalse || layer.Adjustment is not null) continue;
                layer.Transform = Reframed(layer.Transform, scale, offsetX, offsetY);
                // A placed mask is another document-space rectangle, so the same map keeps it on
                // the artwork it belongs to — linked or not, since the canvas moved under both.
                if (layer.MaskPlacement is { } placement) layer.MaskPlacement = Reframed(placement, scale, offsetX, offsetY);
            }
            if (manifest.Guides is { } guides)
            {
                foreach (var guide in guides)
                {
                    guide.Position = guide.Position * scale + (guide.Axis == GuideAxis.Vertical ? offsetX : offsetY);
                }
            }
            if (manifest.Timeline is { } timeline)
            {
                // Position keys are absolute document centers (AnimationEvaluator.PlaceLayer), so
                // they take the very same scale-and-shift as a transform's center.
                foreach (var track in timeline.Tracks)
                {
                    track.PositionX = track.PositionX.Select(key => key with { Value = key.Value * scale + offsetX }).ToList();
                    track.PositionY = track.PositionY.Select(key => key with { Value = key.Value * scale + offsetY }).ToList();
                }
            }
            manifest.Width = targetWidth;
            manifest.Height = targetHeight;
        }

        ProjectValidator.Validate(manifest);
        return new ProjectSnapshot
        {
            Manifest = manifest,
            Images = source.Images,
            Masks = source.Masks,
            MediaFiles = source.MediaFiles,
        };
    }

    /// <summary>
    /// One placement mapped onto the reframed canvas, through the canvas transform x' = x·scale +
    /// offset. Rotation, flips and sampling are untouched. A side that would fall under the
    /// one-pixel floor the format allows is grown to it; ordinary artwork keeps its exact ratio.
    /// </summary>
    private static LayerTransform Reframed(LayerTransform transform, double scale, double offsetX, double offsetY) => new()
    {
        Origin = new PointD(transform.Origin.X * scale + offsetX, transform.Origin.Y * scale + offsetY),
        Size = new SizeD(
            Math.Clamp(transform.Size.Width * scale, 1d, 300_000d),
            Math.Clamp(transform.Size.Height * scale, 1d, 300_000d)),
        Rotation = transform.Rotation,
        FlipX = transform.FlipX,
        FlipY = transform.FlipY,
        Sampling = transform.Sampling,
    };
}
