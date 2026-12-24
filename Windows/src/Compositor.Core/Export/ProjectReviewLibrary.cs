namespace Compositor.Core;

public sealed record ProjectReviewFrame(int Frame, ProjectSnapshot Snapshot);

public sealed record ProjectReviewAudio(IReadOnlyList<float> FramePeaks);

public sealed record ProjectReviewFinding(
    string Severity,
    int FrameStart,
    int FrameEnd,
    string? Layer,
    string Kind,
    string Message,
    string? SuggestedFix,
    IReadOnlyDictionary<string, double>? Metrics = null);

public sealed record ProjectReviewSpecs(
    int Width,
    int Height,
    int FramesPerSecond,
    int DurationFrames,
    bool HasTimeline,
    bool HasIndependentTextLayer,
    bool HasVideoClip,
    bool HasAudioClip,
    int TextLayerCount,
    int VideoClipCount,
    int AudioClipCount);

public sealed class ProjectReviewReport
{
    public ProjectReviewSpecs Specs { get; init; } = new(0, 0, 0, 0, false, false, false, false, 0, 0, 0);
    public List<ProjectReviewFinding> Findings { get; init; } = [];
}

/// <summary>Deterministic project checks that never mutate the document.</summary>
public static class ProjectReviewLibrary
{
    private const double BlackFrameMeanThreshold = 2.0;
    private const double LowContrastThreshold = 3.0;

    public static ProjectReviewReport Analyze(
        ProjectManifest manifest,
        IReadOnlyList<ProjectReviewFrame> frames,
        ProjectReviewAudio? audio = null)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(frames);

        var media = manifest.Media ?? [];
        var mediaTracks = manifest.Timeline?.Tracks.Where(track => track.Media is not null).ToList() ?? [];
        int textLayers = manifest.Layers.Count(layer => layer.Text is not null);
        int videoClips = mediaTracks.Count(track =>
            track.Media is { AudioOnly: false } clip
            && media.FirstOrDefault(asset => asset.Id == clip.AssetId)?.HasVideo == true);
        int audioClips = mediaTracks.Count(track =>
            track.Media is { } clip
            && media.FirstOrDefault(asset => asset.Id == clip.AssetId)?.HasAudio == true);
        var specs = new ProjectReviewSpecs(
            manifest.Width,
            manifest.Height,
            manifest.Timeline?.FramesPerSecond ?? 0,
            manifest.Timeline?.DurationFrames ?? 0,
            manifest.Timeline is not null,
            textLayers > 0,
            videoClips > 0,
            audioClips > 0,
            textLayers,
            videoClips,
            audioClips);
        var report = new ProjectReviewReport { Specs = specs };
        AddStructureHints(specs, report);
        AddEndBrandCheck(manifest, report);
        var renderedFrames = new List<Surface>(frames.Count);
        foreach (var sample in frames)
        {
            var rendered = new CanvasCompositor(sample.Snapshot).Render();
            renderedFrames.Add(rendered);
            double mean = MeanLuminance(rendered);
            if (mean <= BlackFrameMeanThreshold)
            {
                report.Findings.Add(new ProjectReviewFinding(
                    "warning",
                    sample.Frame,
                    sample.Frame,
                    null,
                    "black_frame",
                    $"Frame {sample.Frame} is effectively black (mean luminance {mean:0.###}).",
                    "Check the shot source, opacity, visibility, and transitions around this frame.",
                    new Dictionary<string, double> { ["meanLuminance"] = mean }));
            }
            foreach (var layer in sample.Snapshot.Manifest.Layers)
            {
                if (!layer.IsVisible || layer.Text is null) continue;
                if (!IsInsideCanvas(layer.Transform, manifest.Width, manifest.Height))
                {
                    report.Findings.Add(new ProjectReviewFinding(
                        "warning",
                        sample.Frame,
                        sample.Frame,
                        layer.Name,
                        "text_out_of_bounds",
                        $"Text layer \"{layer.Name}\" extends outside the {manifest.Width}x{manifest.Height} canvas.",
                        "Move or scale the text into the safe area.",
                        new Dictionary<string, double>
                        {
                            ["canvasWidth"] = manifest.Width,
                            ["canvasHeight"] = manifest.Height,
                        }));
                }
                if (TryMeasureTextContrast(sample.Snapshot, layer, out double contrast, out int pixelCount)
                    && contrast < LowContrastThreshold)
                {
                    report.Findings.Add(new ProjectReviewFinding(
                        "warning",
                        sample.Frame,
                        sample.Frame,
                        layer.Name,
                        "low_contrast",
                        $"Text layer \"{layer.Name}\" has low contrast against the picture below it (median {contrast:0.##}:1).",
                        "Move the text to a quieter area or add a contrast plate or outline.",
                        new Dictionary<string, double>
                        {
                            ["contrastRatio"] = contrast,
                            ["samplePixels"] = pixelCount,
                        }));
                }
            }
        }
        AddTemporalChecks(manifest, frames, renderedFrames, audio, report);
        return report;
    }

    private static void AddStructureHints(ProjectReviewSpecs specs, ProjectReviewReport report)
    {
        if (!specs.HasTimeline)
        {
            report.Findings.Add(new ProjectReviewFinding(
                "info", 0, 0, null, "structure_no_timeline",
                "The project has no timeline; frame-based review checks were skipped.",
                "Add a timeline if this project is intended for video delivery.", null));
        }
        if (!specs.HasIndependentTextLayer)
        {
            report.Findings.Add(new ProjectReviewFinding(
                "info", 0, Math.Max(0, specs.DurationFrames - 1), null, "structure_missing_text",
                "No independent editable text layer was found.",
                "Use a text layer for subtitles, titles, or end branding when editable copy is required.", null));
        }
        if (!specs.HasVideoClip)
        {
            report.Findings.Add(new ProjectReviewFinding(
                "info", 0, Math.Max(0, specs.DurationFrames - 1), null, "structure_missing_video",
                "No native video clip was found on the timeline.",
                "Import video as a media clip if this project is intended for video delivery.", null));
        }
    }

    private static void AddTemporalChecks(ProjectManifest manifest, IReadOnlyList<ProjectReviewFrame> frames,
        IReadOnlyList<Surface> rendered, ProjectReviewAudio? audio, ProjectReviewReport report)
    {
        if (frames.Count < 2) return;
        var diffs = new List<(int Frame, double Difference)>();
        for (int i = 1; i < frames.Count; i++)
        {
            double difference = FrameDifference(rendered[i - 1], rendered[i]);
            diffs.Add((frames[i].Frame, difference));
            if (difference >= 0.45)
            {
                report.Findings.Add(new ProjectReviewFinding(
                    "info",
                    frames[i].Frame,
                    frames[i].Frame,
                    null,
                    "visual_change_peak",
                    $"The picture changes sharply at frame {frames[i].Frame} ({difference:P0} mean pixel change).",
                    "Confirm that this is an intentional cut or impact rather than a flash or discontinuity.",
                    new Dictionary<string, double> { ["meanAbsoluteDifference"] = difference }));
            }
        }
        if (manifest.Timeline?.Tracks.Any(track => track.Media is { AudioOnly: false }) == true)
            AddFreezeChecks(manifest, frames, diffs, report);

        var cuts = diffs.Where(item => item.Difference >= 0.28).Select(item => item.Frame).ToList();
        AddAudioPeakChecks(audio, cuts, report);
        AddCompositionSimilarity(frames, diffs, cuts, report);
        if (cuts.Count == 0) return;
        int fps = manifest.Timeline?.FramesPerSecond ?? 24;
        int duration = manifest.Timeline?.DurationFrames ?? frames[^1].Frame + 1;
        var shotLengths = new List<int>();
        int previous = frames[0].Frame;
        foreach (int cut in cuts)
        {
            shotLengths.Add(Math.Max(1, cut - previous));
            previous = cut;
        }
        shotLengths.Add(Math.Max(1, duration - previous));
        double average = shotLengths.Average();
        double minimum = fps * 0.75;
        if (cuts.Count >= 2 && average < minimum)
        {
            report.Findings.Add(new ProjectReviewFinding(
                "warning",
                frames[0].Frame,
                duration - 1,
                null,
                "cuts_too_dense",
                $"Average shot length is {average:0.#} frames ({average / fps:0.##} s), below the {minimum:0.#}-frame review threshold.",
                "Hold shots longer or merge near-identical cuts.",
                new Dictionary<string, double>
                {
                    ["averageShotFrames"] = average,
                    ["minimumShotFrames"] = minimum,
                    ["cutCount"] = cuts.Count,
                }));
        }
        if (shotLengths.Count >= 4)
        {
            double variance = shotLengths.Sum(length => Math.Pow(length - average, 2)) / shotLengths.Count;
            double coefficient = average <= 0 ? 0 : Math.Sqrt(variance) / average;
            if (coefficient < 0.15)
            {
                report.Findings.Add(new ProjectReviewFinding(
                    "info",
                    frames[0].Frame,
                    duration - 1,
                    null,
                    "cuts_too_uniform",
                    $"Shot lengths are nearly identical (variation {coefficient:P0}).",
                    "Vary shot duration if the sequence feels mechanically paced.",
                    new Dictionary<string, double>
                    {
                        ["coefficientOfVariation"] = coefficient,
                        ["cutCount"] = cuts.Count,
                    }));
            }
        }
    }

    private static void AddCompositionSimilarity(
        IReadOnlyList<ProjectReviewFrame> frames,
        IReadOnlyList<(int Frame, double Difference)> diffs,
        IReadOnlyList<int> cuts,
        ProjectReviewReport report)
    {
        var starts = new List<int> { 0 };
        for (int i = 1; i < frames.Count; i++)
            if (cuts.Contains(frames[i].Frame)) starts.Add(i);
        starts.Add(frames.Count);
        for (int segment = 0; segment < starts.Count - 1; segment++)
        {
            int first = starts[segment];
            int end = starts[segment + 1];
            int count = end - first;
            if (count < 4) continue;
            double mean = 0;
            for (int i = first; i < end - 1; i++) mean += diffs[i].Difference;
            mean /= end - first - 1;
            if (mean >= 0.03) continue;
            report.Findings.Add(new ProjectReviewFinding(
                "info",
                frames[first].Frame,
                frames[end - 1].Frame,
                null,
                "composition_similar",
                $"Consecutive frames in this shot are visually similar (mean change {mean:P0}).",
                "Confirm that the shot has enough visual progression for its duration.",
                new Dictionary<string, double>
                {
                    ["meanAbsoluteDifference"] = mean,
                    ["compositionSimilarity"] = 1 - mean,
                    ["sampleFrames"] = count,
                }));
        }
    }

    private static void AddAudioPeakChecks(ProjectReviewAudio? audio, IReadOnlyList<int> cuts,
        ProjectReviewReport report)
    {
        if (audio?.FramePeaks is not { Count: > 0 } peaks) return;
        for (int frame = 0; frame < peaks.Count; frame++)
        {
            float peak = peaks[frame];
            if (!float.IsFinite(peak) || peak < 0.85f) continue;
            bool localMaximum = true;
            for (int nearby = Math.Max(0, frame - 2); nearby <= Math.Min(peaks.Count - 1, frame + 2); nearby++)
            {
                if (nearby == frame) continue;
                if (peaks[nearby] > peak || nearby < frame && peaks[nearby] == peak)
                {
                    localMaximum = false;
                    break;
                }
            }
            if (!localMaximum) continue;
            int distance = cuts.Count == 0 ? int.MaxValue : cuts.Min(cut => Math.Abs(cut - frame));
            bool nearCut = distance <= 2;
            report.Findings.Add(new ProjectReviewFinding(
                "info",
                frame,
                frame,
                null,
                nearCut ? "audio_peak_near_cut" : "audio_peak",
                nearCut
                    ? $"Audio peaks at frame {frame} ({peak:0.##} linear), {distance} frame(s) from a cut."
                    : $"Audio peaks at frame {frame} ({peak:0.##} linear).",
                nearCut
                    ? "Confirm that the impact is intentionally synchronized with the cut."
                    : "Check whether the peak should land on a visual cut or key moment.",
                new Dictionary<string, double>
                {
                    ["peak"] = peak,
                    ["framesFromCut"] = distance == int.MaxValue ? -1 : distance,
                }));
        }
    }

    private static void AddFreezeChecks(ProjectManifest manifest, IReadOnlyList<ProjectReviewFrame> frames,
        IReadOnlyList<(int Frame, double Difference)> diffs, ProjectReviewReport report)
    {
        int fps = manifest.Timeline?.FramesPerSecond ?? 24;
        int minimumFrames = Math.Max(2, fps * 2);
        int runStart = 0;
        for (int i = 0; i < diffs.Count; i++)
        {
            if (diffs[i].Difference <= 0.004) continue;
            AddRun(runStart, i);
            runStart = i + 1;
        }
        AddRun(runStart, diffs.Count);

        void AddRun(int firstDifference, int lastDifferenceExclusive)
        {
            if (lastDifferenceExclusive <= firstDifference) return;
            int firstFrame = frames[firstDifference].Frame;
            int lastFrame = frames[lastDifferenceExclusive].Frame;
            int heldFrames = lastFrame - firstFrame + 1;
            if (heldFrames < minimumFrames) return;
            report.Findings.Add(new ProjectReviewFinding(
                "warning",
                firstFrame,
                lastFrame,
                null,
                "abnormal_still",
                $"The picture is unchanged for {heldFrames} frames ({heldFrames / (double)fps:0.##} s).",
                "Confirm that the freeze is intentional or replace the stalled section.",
                new Dictionary<string, double>
                {
                    ["heldFrames"] = heldFrames,
                    ["minimumFrames"] = minimumFrames,
                    ["meanAbsoluteDifference"] = 0,
                }));
        }
    }

    private static double FrameDifference(Surface left, Surface right)
    {
        if (left.Width != right.Width || left.Height != right.Height) return 1;
        double total = 0;
        long samples = 0;
        for (int y = 0; y < left.Height; y++)
        {
            int leftRow = y * left.Stride;
            int rightRow = y * right.Stride;
            for (int x = 0; x < left.Width; x++)
            {
                int a = leftRow + x * 4;
                int b = rightRow + x * 4;
                total += Math.Abs(left.Pixels[a] - right.Pixels[b])
                    + Math.Abs(left.Pixels[a + 1] - right.Pixels[b + 1])
                    + Math.Abs(left.Pixels[a + 2] - right.Pixels[b + 2]);
                samples += 3;
            }
        }
        return samples == 0 ? 0 : total / (samples * 255.0);
    }

    private static void AddEndBrandCheck(ProjectManifest manifest, ProjectReviewReport report)
    {
        if (manifest.Timeline is not { DurationFrames: > 0 } timeline) return;
        int minimumFrames = Math.Max(1, (int)Math.Ceiling(timeline.FramesPerSecond * 1.0));
        var tracks = timeline.Tracks.ToDictionary(track => track.LayerId);
        foreach (var layer in manifest.Layers)
        {
            if (layer.Text is null) continue;
            tracks.TryGetValue(layer.Id, out var track);
            bool namedBrand = ContainsBrandKeyword(layer.Name) || ContainsBrandKeyword(layer.Text.Content);
            bool startsLate = track is not null && track.InFrame > 0
                && track.InFrame >= (int)Math.Floor(timeline.DurationFrames * 0.75);
            if (!namedBrand && !startsLate) continue;

            int activeStart = track?.InFrame ?? 0;
            int activeEnd = track?.OutFrame ?? timeline.DurationFrames;
            int finalWindowStart = Math.Max(activeStart, timeline.DurationFrames - minimumFrames);
            int heldAtEnd = Math.Max(0, Math.Min(activeEnd, timeline.DurationFrames) - finalWindowStart);
            if (heldAtEnd >= minimumFrames) continue;
            report.Findings.Add(new ProjectReviewFinding(
                "warning",
                finalWindowStart,
                timeline.DurationFrames - 1,
                layer.Name,
                "end_brand_short",
                activeEnd < timeline.DurationFrames
                    ? $"End branding \"{layer.Name}\" leaves before the final frame."
                    : $"End branding \"{layer.Name}\" is visible for only {heldAtEnd} of the last {minimumFrames} frames.",
                "Keep the end brand on screen through the final frame for at least one second.",
                new Dictionary<string, double>
                {
                    ["heldFrames"] = heldAtEnd,
                    ["requiredFrames"] = minimumFrames,
                    ["activeEndFrame"] = activeEnd,
                    ["durationFrames"] = timeline.DurationFrames,
                }));
        }
    }

    private static bool ContainsBrandKeyword(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        string text = value.ToLowerInvariant();
        return text.Contains("brand") || text.Contains("logo") || text.Contains("watermark")
            || text.Contains("end card") || text.Contains("endcard") || text.Contains("outro")
            || text.Contains("品牌") || text.Contains("标志") || text.Contains("片尾") || text.Contains("结尾");
    }

    private static bool TryMeasureTextContrast(ProjectSnapshot snapshot, ProjectLayerRecord textLayer,
        out double median, out int pixelCount)
    {
        median = 0;
        pixelCount = 0;
        if (!snapshot.Images.ContainsKey(textLayer.Id)) return false;

        var textOnly = RenderVariant(snapshot, layer =>
        {
            if (layer.Id == textLayer.Id) return layer.IsVisible;
            return layer.IsVisible && IsAncestor(snapshot.Manifest.Layers, textLayer, layer.Id);
        });
        var background = RenderVariant(snapshot, layer => layer.Id != textLayer.Id && layer.IsVisible);
        var ratios = new List<double>();
        for (int y = 0; y < textOnly.Height; y++)
        {
            int textRow = y * textOnly.Stride;
            int backgroundRow = y * background.Stride;
            for (int x = 0; x < textOnly.Width; x++)
            {
                int textOffset = textRow + x * 4;
                int alpha = textOnly.Pixels[textOffset + 3];
                if (alpha < 200) continue;
                int backgroundOffset = backgroundRow + x * 4;
                var foreground = Unpremultiply(textOnly, textOffset);
                var backdrop = Unpremultiply(background, backgroundOffset);
                ratios.Add(Contrast(foreground, backdrop));
            }
        }
        if (ratios.Count == 0) return false;
        ratios.Sort();
        median = ratios[ratios.Count / 2];
        pixelCount = ratios.Count;
        return true;
    }

    private static Surface RenderVariant(ProjectSnapshot snapshot, Func<ProjectLayerRecord, bool> visible)
    {
        var manifest = new ProjectManifest
        {
            Format = snapshot.Manifest.Format,
            Version = snapshot.Manifest.Version,
            ColorSpace = snapshot.Manifest.ColorSpace,
            Resolution = snapshot.Manifest.Resolution,
            DocumentId = snapshot.Manifest.DocumentId,
            Width = snapshot.Manifest.Width,
            Height = snapshot.Manifest.Height,
            ActiveLayerId = snapshot.Manifest.ActiveLayerId,
            Layers = snapshot.Manifest.Layers.Select(layer =>
            {
                var copy = layer.CopyForAnimation();
                copy.IsVisible = visible(layer);
                return copy;
            }).ToList(),
            Guides = snapshot.Manifest.Guides,
            Timeline = snapshot.Manifest.Timeline,
            Media = snapshot.Manifest.Media,
        };
        return new CanvasCompositor(new ProjectSnapshot
        {
            Manifest = manifest,
            Images = snapshot.Images,
            Masks = snapshot.Masks,
            MediaFiles = snapshot.MediaFiles,
        }).Render();
    }

    private static bool IsAncestor(IReadOnlyList<ProjectLayerRecord> layers, ProjectLayerRecord child, Guid candidate)
    {
        Guid? parent = child.ParentId;
        while (parent is { } id)
        {
            if (id == candidate) return true;
            parent = layers.FirstOrDefault(layer => layer.Id == id)?.ParentId;
        }
        return false;
    }

    private static (double Red, double Green, double Blue) Unpremultiply(Surface surface, int offset)
    {
        double alpha = surface.Pixels[offset + 3];
        if (alpha <= 0) return (0, 0, 0);
        return (
            surface.Pixels[offset] * 255.0 / alpha,
            surface.Pixels[offset + 1] * 255.0 / alpha,
            surface.Pixels[offset + 2] * 255.0 / alpha);
    }

    private static double Contrast((double Red, double Green, double Blue) left,
        (double Red, double Green, double Blue) right)
    {
        double a = RelativeLuminance(left);
        double b = RelativeLuminance(right);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    private static double RelativeLuminance((double Red, double Green, double Blue) color)
    {
        static double Linear(double channel)
        {
            double value = Math.Clamp(channel, 0, 255) / 255.0;
            return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Linear(color.Red) + 0.7152 * Linear(color.Green) + 0.0722 * Linear(color.Blue);
    }

    private static bool IsInsideCanvas(LayerTransform transform, int width, int height)
    {
        foreach (var unit in new[]
        {
            new PointD(0, 0), new PointD(1, 0), new PointD(1, 1), new PointD(0, 1),
        })
        {
            var point = transform.Point(unit);
            if (point.X < -0.5 || point.Y < -0.5 || point.X > width + 0.5 || point.Y > height + 0.5)
                return false;
        }
        return true;
    }

    private static double MeanLuminance(Surface surface)
    {
        if (surface.PixelCount == 0) return 0;
        double total = 0;
        for (int y = 0; y < surface.Height; y++)
        {
            int row = y * surface.Stride;
            for (int x = 0; x < surface.Width; x++)
            {
                int offset = row + x * 4;
                double red = surface.Pixels[offset];
                double green = surface.Pixels[offset + 1];
                double blue = surface.Pixels[offset + 2];
                total += 0.2126 * red + 0.7152 * green + 0.0722 * blue;
            }
        }
        return total / surface.PixelCount;
    }
}
