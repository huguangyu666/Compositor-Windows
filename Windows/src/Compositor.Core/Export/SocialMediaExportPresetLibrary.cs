using System.Globalization;

namespace Compositor.Core;

/// <summary>
/// Which part of a project a social delivery finding is about. The areas name the measurements a
/// delivery is checked against — the canvas, its shape, its cadence and its length — plus the
/// timeline those last two come from.
/// </summary>
public enum SocialComplianceArea
{
    /// <summary>The canvas pixel size: the resolution the preset renders.</summary>
    Resolution,

    /// <summary>The canvas shape: the aspect ratio the platform shows the video in.</summary>
    AspectRatio,

    /// <summary>The timeline's frame rate, which decides whether the delivery has true motion at the preset's cadence.</summary>
    FrameRate,

    /// <summary>How long the timeline runs, measured against the platform's single-upload ceiling.</summary>
    Duration,

    /// <summary>The timeline itself: a project without one has no frame rate or length to audit.</summary>
    Timeline,
}

/// <summary>
/// How much a finding matters. <see cref="Error"/> blocks the delivery because the project cannot
/// meet the preset as it stands; <see cref="Warning"/> is advice a creator can accept and ship
/// anyway, such as a sub-second run time or a project that only holds a still.
/// </summary>
public enum SocialComplianceSeverity
{
    /// <summary>The project does not meet the preset until this is fixed.</summary>
    Error,

    /// <summary>The delivery still meets the preset, but the note is worth acting on.</summary>
    Warning,
}

/// <summary>
/// One finding from auditing a project against a social export preset: the area it belongs to, how
/// much it matters, what was measured and the concrete change that clears it.
/// <para>
/// The <see cref="Message"/> states the fact — the canvas is 1080 x 1920 while the preset delivers
/// 1920 x 1080 — and the <see cref="Recommendation"/> states the fix, so a caller can show both
/// without composing prose of its own. <see cref="IsBlocking"/> is the one predicate a report needs:
/// a warning is published, an error is not delivered until it is resolved.
/// </para>
/// </summary>
/// <param name="Area">The part of the delivery the finding is about.</param>
/// <param name="Severity">Whether the finding blocks the delivery or merely advises.</param>
/// <param name="Message">What was measured, in one sentence, in American English.</param>
/// <param name="Recommendation">The concrete change that clears the finding.</param>
public sealed record SocialComplianceIssue(
    SocialComplianceArea Area,
    SocialComplianceSeverity Severity,
    string Message,
    string Recommendation)
{
    /// <summary>Whether this finding keeps the project from meeting the preset.</summary>
    public bool IsBlocking => Severity == SocialComplianceSeverity.Error;
}

/// <summary>
/// One mainstream video platform's delivery specification: the canvas it renders, the shape it shows
/// that canvas in, the frame rate it plays at, how long a single upload may run, and the video and
/// audio bitrates its re-encoder expects to receive.
/// <para>
/// The aspect ratio is not stored, it is derived from <see cref="Width"/> and <see cref="Height"/> by
/// their greatest common divisor: 1920 x 1080 reduces to 16:9, 1080 x 1920 to 9:16, and 1080 x 1440
/// to 3:4, so the label can never drift away from the pixels the preset actually draws. The
/// <see cref="H264Level"/> is the H.264 level that carries the preset's resolution at its frame rate,
/// written the way FFmpeg states it, so a generated command declares the level a player needs rather
/// than letting the encoder guess.
/// </para>
/// </summary>
/// <param name="Id">The stable snake-case identifier the library, the app and the MCP tool look the preset up by.</param>
/// <param name="Name">The display name, which names the platform and the target frame ("YouTube 1080p60").</param>
/// <param name="Platform">The platform or platforms the specification belongs to.</param>
/// <param name="Width">Canvas width in pixels.</param>
/// <param name="Height">Canvas height in pixels.</param>
/// <param name="FramesPerSecond">The delivery frame rate.</param>
/// <param name="MaxDurationSeconds">The longest single upload the platform accepts, in seconds.</param>
/// <param name="VideoBitrateKbps">The video bitrate the platform recommends, in kilobits per second.</param>
/// <param name="AudioBitrateKbps">The audio bitrate the platform recommends, in kilobits per second.</param>
/// <param name="H264Level">The H.264 level that carries this resolution at this frame rate, such as "4.2".</param>
/// <param name="Notes">One sentence on the platform's actual rules, for a menu tooltip or a tool reply.</param>
public sealed record SocialExportPreset(
    string Id,
    string Name,
    string Platform,
    int Width,
    int Height,
    int FramesPerSecond,
    int MaxDurationSeconds,
    int VideoBitrateKbps,
    int AudioBitrateKbps,
    string H264Level,
    string Notes)
{
    /// <summary>The wider side of the aspect ratio reduced by its greatest common divisor.</summary>
    public int AspectWidth => SocialMediaExportPresetLibrary.ReduceRatio(Width, Height).Width;

    /// <summary>The taller side of the aspect ratio reduced by its greatest common divisor.</summary>
    public int AspectHeight => SocialMediaExportPresetLibrary.ReduceRatio(Width, Height).Height;

    /// <summary>The reduced shape label, such as "16:9" or "9:16".</summary>
    public string AspectRatio => $"{AspectWidth}:{AspectHeight}";

    /// <summary>The shape as one number: width divided by height, 1.777… for 16:9.</summary>
    public double AspectRatioValue => Height > 0 ? Width / (double)Height : 0;

    /// <summary>Whether the preset delivers a portrait frame, which every short-video platform does.</summary>
    public bool IsVertical => Height > Width;

    /// <summary>Pixels in one delivered frame; 1080p is 2,073,600 of them.</summary>
    public long PixelCount => (long)Width * Height;

    /// <summary>The upload ceiling in minutes, for a reply that speaks in minutes rather than seconds.</summary>
    public double MaxDurationMinutes => MaxDurationSeconds / 60d;
}

/// <summary>
/// The result of auditing one project against one preset: the canvas and timeline that were measured,
/// every finding in audit order, and the one predicate a caller needs — <see cref="IsCompliant"/>,
/// which is true exactly when no finding blocks the delivery.
/// <para>
/// The measured values are part of the report rather than looked up again by the caller, so a client
/// can show the audit without reopening the package. <see cref="FramesPerSecond"/> and
/// <see cref="DurationSeconds"/> are null when the project has no timeline, because inventing a rate
/// or a length for a still image would turn an unknown into a false measurement.
/// <see cref="Recommendations"/> is the findings' advice deduplicated in audit order, ready to print
/// as a checklist.
/// </para>
/// </summary>
/// <param name="PresetId">The preset the project was audited against.</param>
/// <param name="PresetName">The preset's display name, so a reply stands on its own.</param>
/// <param name="Width">The project canvas width that was measured.</param>
/// <param name="Height">The project canvas height that was measured.</param>
/// <param name="FramesPerSecond">The timeline rate, or null when the project has no timeline.</param>
/// <param name="DurationSeconds">The timeline length in seconds, or null when the project has no timeline.</param>
/// <param name="Issues">Every finding, in the order the audit checks were run.</param>
public sealed record SocialComplianceReport(
    string PresetId,
    string PresetName,
    int Width,
    int Height,
    int? FramesPerSecond,
    double? DurationSeconds,
    IReadOnlyList<SocialComplianceIssue> Issues)
{
    /// <summary>Whether the project meets the preset: true exactly when no finding blocks delivery.</summary>
    public bool IsCompliant => ErrorCount == 0;

    /// <summary>How many findings block the delivery.</summary>
    public int ErrorCount => Issues.Count(issue => issue.IsBlocking);

    /// <summary>How many findings are advice rather than blockers.</summary>
    public int WarningCount => Issues.Count - ErrorCount;

    /// <summary>The measured canvas shape, reduced the same way the preset's own label is.</summary>
    public string AspectRatio => SocialMediaExportPresetLibrary.AspectLabel(Width, Height);

    /// <summary>The findings' recommendations, deduplicated and kept in audit order.</summary>
    public IReadOnlyList<string> Recommendations => [.. Issues
        .Select(issue => issue.Recommendation)
        .Where(recommendation => recommendation.Length > 0)
        .Distinct(StringComparer.Ordinal)];

    /// <summary>
    /// One sentence stating whether the project can be delivered to the preset and naming the measured
    /// facts, so a log line or a tool reply explains the verdict without walking the findings.
    /// </summary>
    public string Summary
    {
        get
        {
            var facts = new List<string>(4) { $"{Width}x{Height}", AspectRatio };
            if (FramesPerSecond is int framesPerSecond) facts.Add($"{framesPerSecond} fps");
            if (DurationSeconds is double durationSeconds) facts.Add(SocialMediaExportPresetLibrary.FormatDuration(durationSeconds));
            string measured = string.Join(", ", facts);
            if (!IsCompliant)
            {
                string blockers = ErrorCount == 1 ? "1 blocking issue" : $"{ErrorCount} blocking issues";
                return $"{PresetName}: {blockers} keep the project from the preset's delivery ({measured}).";
            }
            return WarningCount == 0
                ? $"{PresetName}: the project meets the preset ({measured})."
                : $"{PresetName}: the project meets the preset ({measured}); {WarningCount} advisory note(s) remain.";
        }
    }
}

/// <summary>
/// The delivery specifications of the mainstream video platforms, and the two directions a delivery
/// needs: an audit of an open project against a preset, and the deterministic FFmpeg command that
/// renders the preset.
/// <para>
/// The presets are the platform specifications a creator actually delivers to: YouTube 1080p60 and
/// 4K60, Bilibili's 1080p60 high-bitrate tier, the 9:16 short-video frames of Douyin/TikTok,
/// Xiaohongshu and Instagram Reels, and WeChat Channels. Each one states the canvas, the shape, the
/// frame rate, the single-upload ceiling and the video and audio bitrates its re-encoder expects, so
/// one record answers both "what do I render?" and "will this project pass?".
/// </para>
/// <para>
/// <see cref="AuditProjectForPreset"/> is read-only and never throws for a damaged project: it reads
/// the manifest's canvas and timeline, compares them with the preset, and reports every mismatch as a
/// <see cref="SocialComplianceIssue"/> with the measured fact and the concrete fix. A finding is an
/// <see cref="SocialComplianceSeverity.Error"/> when the delivery cannot meet the preset as it stands —
/// a wrong shape, a different canvas, another frame rate, a run past the platform ceiling — and a
/// <see cref="SocialComplianceSeverity.Warning"/> when the delivery still meets it but the project is
/// worth adjusting, such as a sub-second run time or a project that holds no timeline at all. The
/// comparison of shapes is exact integer cross-multiplication, not a floating-point tolerance, so
/// 1920 x 1080 matches 16:9 exactly and 1920 x 1090 does not; the comparison of canvases is exact
/// pixel equality, because the preset names the delivery size.
/// </para>
/// <para>
/// <see cref="BuildFfmpegArgsForPreset"/> returns the arguments only — no executable name, no shell
/// quoting — in a fixed order, with every number formatted with the invariant culture, so two calls
/// with the same request produce byte-identical lists. The video filter always normalizes the input
/// to the preset's canvas: it scales the picture down until it fits, pads the remainder with black and
/// sets the sample aspect ratio to 1, so a command still delivers exactly the advertised frame even if
/// the audit was ignored. Padding was chosen over cropping because a generated command must never
/// silently cut somebody's picture; reframing is the audit's job to recommend, not the encoder's job
/// to decide. Audio is optional: without an audio path the command writes no audio track at all,
/// because the intended input is a rendered image sequence; with one it maps that file as the only
/// audio stream and ends with the shorter of picture and sound. The software encoder is libx264 at the
/// preset's bitrate; <c>preferHardwareEncoder</c> switches to NVENC with equivalent options, and says
/// so honestly — a generated command cannot probe the machine, so it never pretends to fall back.
/// </para>
/// </summary>
public static class SocialMediaExportPresetLibrary
{
    /// <summary>The preset a caller gets when it does not name one: the most common delivery there is.</summary>
    public const string DefaultPresetId = "youtube_1080p60";

    /// <summary>
    /// The shortest timeline the audit treats as a real delivery, in seconds. A sub-second upload is
    /// technically valid and usually a mistake, so it is a warning rather than a blocker.
    /// </summary>
    public const double MinimumAuditedDurationSeconds = 1;

    /// <summary>The software encoder a generated command uses unless hardware encoding is preferred.</summary>
    public const string SoftwareEncoderName = "libx264";

    /// <summary>The hardware encoder a generated command uses when hardware encoding is preferred.</summary>
    public const string HardwareEncoderName = "h264_nvenc";

    /// <summary>The container a generated command writes; <c>-movflags +faststart</c> only means something there.</summary>
    public const string OutputExtension = ".mp4";

    // Ordered by how often a delivery is made to them: the two YouTube tiers first, then Bilibili,
    // then the vertical short-video platforms in the order creators usually publish to them.
    private static readonly SocialExportPreset[] Presets =
    [
        new(
            Id: "youtube_1080p60",
            Name: "YouTube 1080p60",
            Platform: "YouTube",
            Width: 1920,
            Height: 1080,
            FramesPerSecond: 60,
            MaxDurationSeconds: 43_200,
            VideoBitrateKbps: 12_000,
            AudioBitrateKbps: 384,
            H264Level: "4.2",
            Notes: "SDR 16:9 upload at 60 fps; 12 Mbps is YouTube's own 1080p60 SDR recommendation and survives the platform's re-encode."),
        new(
            Id: "youtube_4k60",
            Name: "YouTube 4K60",
            Platform: "YouTube",
            Width: 3840,
            Height: 2160,
            FramesPerSecond: 60,
            MaxDurationSeconds: 43_200,
            VideoBitrateKbps: 45_000,
            AudioBitrateKbps: 384,
            H264Level: "5.2",
            Notes: "SDR 2160p60; 45 Mbps stays inside YouTube's recommended 4K60 upload range and keeps grain and detail intact."),
        new(
            Id: "bilibili_1080p60",
            Name: "Bilibili 1080p60 High Bitrate",
            Platform: "Bilibili",
            Width: 1920,
            Height: 1080,
            FramesPerSecond: 60,
            MaxDurationSeconds: 14_400,
            VideoBitrateKbps: 12_000,
            AudioBitrateKbps: 320,
            H264Level: "4.2",
            Notes: "Bilibili's 1080p60 high-bitrate web tier; 12 Mbps keeps fast motion clean and stays under the platform's 4-hour upload ceiling."),
        new(
            Id: "douyin_tiktok_vertical",
            Name: "Douyin / TikTok 9:16",
            Platform: "Douyin, TikTok",
            Width: 1080,
            Height: 1920,
            FramesPerSecond: 30,
            MaxDurationSeconds: 600,
            VideoBitrateKbps: 6_000,
            AudioBitrateKbps: 192,
            H264Level: "4.1",
            Notes: "Vertical 9:16 short video at 6 Mbps; TikTok caps a single post at 10 minutes, so the shared ceiling is 10 minutes."),
        new(
            Id: "xiaohongshu_vertical",
            Name: "Xiaohongshu 9:16",
            Platform: "Xiaohongshu",
            Width: 1080,
            Height: 1920,
            FramesPerSecond: 30,
            MaxDurationSeconds: 300,
            VideoBitrateKbps: 6_000,
            AudioBitrateKbps: 192,
            H264Level: "4.1",
            Notes: "Vertical 9:16 note video; 5 minutes is the common post ceiling and 6 Mbps keeps small on-screen text legible after re-encoding."),
        new(
            Id: "instagram_reels_vertical",
            Name: "Instagram Reels 9:16",
            Platform: "Instagram",
            Width: 1080,
            Height: 1920,
            FramesPerSecond: 30,
            MaxDurationSeconds: 180,
            VideoBitrateKbps: 8_000,
            AudioBitrateKbps: 192,
            H264Level: "4.1",
            Notes: "Vertical 9:16 Reel; 3 minutes is the current upload ceiling and 8 Mbps preserves detail through Instagram's aggressive re-encode."),
        new(
            Id: "wechat_channels_vertical",
            Name: "WeChat Channels 9:16",
            Platform: "WeChat Channels",
            Width: 1080,
            Height: 1920,
            FramesPerSecond: 30,
            MaxDurationSeconds: 1_800,
            VideoBitrateKbps: 6_000,
            AudioBitrateKbps: 192,
            H264Level: "4.1",
            Notes: "Vertical 9:16 Channels video; 30 minutes is the upload ceiling and 6 Mbps matches the platform's recommended bitrate."),
    ];

    private static readonly IReadOnlyList<SocialExportPreset> PresetList = Array.AsReadOnly(Presets);

    /// <summary>
    /// Every built-in preset, in the order a delivery menu shows them. The list is read-only and the
    /// presets are immutable records, so a caller can hold it without risking the library's own state.
    /// </summary>
    public static IReadOnlyList<SocialExportPreset> GetAllPresets() => PresetList;

    /// <summary>
    /// The preset with this id, or null when there is none. The comparison ignores case and
    /// surrounding whitespace, so an id that was typed, stored or serialized still resolves.
    /// </summary>
    /// <param name="id">The preset id, such as <c>youtube_1080p60</c>.</param>
    public static SocialExportPreset? TryGetPreset(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        string wanted = id.Trim();
        return Presets.FirstOrDefault(preset => string.Equals(preset.Id, wanted, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The preset with this id, for a caller that cannot continue without one. The lookup ignores case
    /// and surrounding whitespace, the same way <see cref="TryGetPreset"/> does.
    /// </summary>
    /// <param name="presetId">The preset id, such as <c>bilibili_1080p60</c>.</param>
    /// <exception cref="ArgumentException"><paramref name="presetId"/> is null, empty or whitespace.</exception>
    /// <exception cref="KeyNotFoundException">No preset has that id.</exception>
    public static SocialExportPreset GetPreset(string presetId)
    {
        if (string.IsNullOrWhiteSpace(presetId))
            throw new ArgumentException("Pass a preset id, such as " + DefaultPresetId + ".", nameof(presetId));
        return TryGetPreset(presetId) ?? throw new KeyNotFoundException(
            $"'{presetId}' is not a social export preset. Known ids: {string.Join(", ", Presets.Select(preset => preset.Id))}.");
    }

    /// <summary>
    /// Audits an open project against one preset: the canvas size, the canvas shape, the timeline
    /// frame rate and the timeline length are each compared with the specification, and every mismatch
    /// becomes a finding with the measured fact and the fix. The project is only read; nothing is
    /// written and no encoder is started.
    /// </summary>
    /// <param name="snapshot">The project to audit; only its manifest is consulted.</param>
    /// <param name="presetId">The preset to audit against, such as <c>youtube_1080p60</c>.</param>
    /// <returns>
    /// The measured canvas and timeline, every finding in audit order and <see cref="SocialComplianceReport.IsCompliant"/>,
    /// which is true exactly when no finding blocks the delivery.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="snapshot"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="presetId"/> is null, empty or whitespace.</exception>
    /// <exception cref="KeyNotFoundException">No preset has that id.</exception>
    public static SocialComplianceReport AuditProjectForPreset(ProjectSnapshot snapshot, string presetId)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var preset = GetPreset(presetId);
        var manifest = snapshot.Manifest;
        var issues = new List<SocialComplianceIssue>(4);

        AuditCanvas(manifest.Width, manifest.Height, preset, issues);

        int? framesPerSecond = null;
        double? durationSeconds = null;
        switch (manifest.Timeline)
        {
            case null:
                issues.Add(new SocialComplianceIssue(
                    SocialComplianceArea.Timeline,
                    SocialComplianceSeverity.Warning,
                    "The project has no timeline, so its frame rate and duration cannot be audited against the preset.",
                    "Add a timeline with at least one frame before delivering video; a still image never exercises the preset's frame rate or ceiling."));
                break;

            case { FramesPerSecond: <= 0 } timeline:
                issues.Add(new SocialComplianceIssue(
                    SocialComplianceArea.FrameRate,
                    SocialComplianceSeverity.Error,
                    $"The timeline states {timeline.FramesPerSecond} fps, which is not a frame rate anything can render.",
                    $"Set the timeline rate to {preset.FramesPerSecond} fps and re-time the keys, which is also the preset's own cadence."));
                break;

            case { } timeline:
                framesPerSecond = timeline.FramesPerSecond;
                AuditTimeline(timeline, preset, issues);
                durationSeconds = timeline.DurationFrames > 0
                    ? timeline.DurationFrames / (double)timeline.FramesPerSecond
                    : 0;
                break;
        }

        return new SocialComplianceReport(
            preset.Id,
            preset.Name,
            manifest.Width,
            manifest.Height,
            framesPerSecond,
            durationSeconds,
            issues);
    }

    /// <summary>
    /// The deterministic FFmpeg argument list that renders a saved project's timeline (or any other
    /// picture source) to the preset: exactly the preset's canvas, shape, frame rate, codec settings,
    /// bitrates and container flags.
    /// <para>
    /// The list contains arguments only, in a fixed order and formatted with the invariant culture, so
    /// it can be passed to <c>ProcessStartInfo.ArgumentList</c> or joined for a shell as it is. The
    /// executable is not included and nothing is quoted: an image pattern such as
    /// <c>C:\render\frame%06d.png</c> and the <c>pipe:0</c> pipe are both accepted verbatim. Passing
    /// the result twice for the same request produces the same list.
    /// </para>
    /// </summary>
    /// <param name="presetId">The preset to render, such as <c>instagram_reels_vertical</c>.</param>
    /// <param name="inputPatternOrPipe">The input image pattern, media path or pipe FFmpeg should read; passed verbatim.</param>
    /// <param name="audioPath">An optional local audio file to mux as the only soundtrack; null or blank writes no audio at all.</param>
    /// <param name="outputPath">The <c>.mp4</c> file to write; an existing file there is replaced.</param>
    /// <param name="preferHardwareEncoder">
    /// True asks for NVENC (<c>h264_nvenc</c>) with options equivalent to the software encoder's; false
    /// uses libx264, which every FFmpeg build can run. A generated command states one encoder and never
    /// silently falls back, because it cannot probe the machine that will run it.
    /// </param>
    /// <returns>The arguments, in execution order, with the output path last.</returns>
    /// <exception cref="ArgumentException">
    /// <paramref name="presetId"/> is blank, the input or output is blank, or the output does not end in
    /// <see cref="OutputExtension"/>.
    /// </exception>
    /// <exception cref="KeyNotFoundException">No preset has that id.</exception>
    public static IReadOnlyList<string> BuildFfmpegArgsForPreset(
        string presetId,
        string inputPatternOrPipe,
        string? audioPath,
        string outputPath,
        bool preferHardwareEncoder = false)
    {
        var preset = GetPreset(presetId);
        if (string.IsNullOrWhiteSpace(inputPatternOrPipe))
            throw new ArgumentException("Pass the input image pattern, media path or pipe FFmpeg should read.", nameof(inputPatternOrPipe));
        if (string.IsNullOrWhiteSpace(outputPath))
            throw new ArgumentException($"Pass the output {OutputExtension} path.", nameof(outputPath));
        if (!outputPath.EndsWith(OutputExtension, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"The output must be an {OutputExtension} file; '{outputPath}' was given.", nameof(outputPath));
        string? audio = string.IsNullOrWhiteSpace(audioPath) ? null : audioPath;

        var arguments = new List<string>(48)
        {
            "-hide_banner",
            "-y",
            "-nostdin",
            "-i",
            inputPatternOrPipe,
        };
        if (audio is not null)
        {
            arguments.Add("-i");
            arguments.Add(audio);
        }
        arguments.Add("-map");
        arguments.Add("0:v:0");
        if (audio is not null)
        {
            arguments.Add("-map");
            arguments.Add("1:a:0");
        }
        arguments.Add("-vf");
        arguments.Add(VideoFilter(preset));
        AddEncoderArguments(arguments, preset, preferHardwareEncoder);
        arguments.Add("-profile:v");
        arguments.Add("high");
        arguments.Add("-level");
        arguments.Add(preset.H264Level);
        arguments.Add("-pix_fmt");
        arguments.Add("yuv420p");
        if (audio is not null)
        {
            arguments.Add("-c:a");
            arguments.Add("aac");
            arguments.Add("-b:a");
            arguments.Add(preset.AudioBitrateKbps.ToString(CultureInfo.InvariantCulture) + "k");
            arguments.Add("-ar");
            arguments.Add("48000");
            arguments.Add("-ac");
            arguments.Add("2");
        }
        else
        {
            arguments.Add("-an");
        }
        arguments.Add("-movflags");
        arguments.Add("+faststart");
        if (audio is not null) arguments.Add("-shortest");
        arguments.Add(outputPath);
        return arguments;
    }

    /// <summary>
    /// Compares the canvas with the preset: the shape by exact integer cross-multiplication and the
    /// size by exact pixel equality. Both are reported when both are wrong, because the shape fix
    /// (reframe) and the size fix (canvas) are different edits.
    /// </summary>
    private static void AuditCanvas(int width, int height, SocialExportPreset preset, List<SocialComplianceIssue> issues)
    {
        if (width <= 0 || height <= 0)
        {
            issues.Add(new SocialComplianceIssue(
                SocialComplianceArea.Resolution,
                SocialComplianceSeverity.Error,
                $"The canvas is {width}x{height}; a project needs at least one pixel on each side.",
                $"Set the canvas to {preset.Width}x{preset.Height} ({preset.AspectRatio}) and rebuild the layout."));
            return;
        }

        // Cross-multiplication keeps the comparison exact: 1920x1080 is 16:9, and 1920x1090 is not.
        if (width * preset.AspectHeight != height * preset.AspectWidth)
        {
            issues.Add(new SocialComplianceIssue(
                SocialComplianceArea.AspectRatio,
                SocialComplianceSeverity.Error,
                $"The canvas is {AspectLabel(width, height)} ({width}x{height}); {preset.Name} delivers {preset.AspectRatio} ({preset.Width}x{preset.Height}).",
                $"Change the canvas to {preset.Width}x{preset.Height} and reframe the layers onto it; a {AspectLabel(width, height)} edit cannot fill a {preset.AspectRatio} frame without cropping or letterboxing every shot."));
        }

        if (width == preset.Width && height == preset.Height) return;

        // A vertical project checked against a widescreen preset is wider in one axis and taller in the
        // other, so it is neither simply "larger" nor "smaller": it does not match at all, and the fix
        // is the delivery canvas, not a one-sided note about pixel count.
        bool exceeds = width > preset.Width || height > preset.Height;
        bool staysBelow = width < preset.Width || height < preset.Height;
        string relation = exceeds && staysBelow ? "does not match" : exceeds ? "larger than" : "smaller than";
        string message = relation == "does not match"
            ? $"The canvas is {width}x{height}, while {preset.Name} delivers a {preset.Width}x{preset.Height} frame."
            : $"The canvas is {width}x{height}, {relation} the {preset.Width}x{preset.Height} frame {preset.Name} delivers.";
        issues.Add(new SocialComplianceIssue(
            SocialComplianceArea.Resolution,
            SocialComplianceSeverity.Error,
            message,
            relation == "smaller than"
                ? $"Move the project to a {preset.Width}x{preset.Height} canvas before rendering: a smaller canvas is upscaled by the platform and reads soft, especially on text."
                : relation == "larger than"
                    ? $"Render the delivery at {preset.Width}x{preset.Height}: a larger upload is downscaled by the platform anyway, and the extra pixels only slow the upload and add a second compression."
                    : $"Render the delivery at {preset.Width}x{preset.Height} from a canvas of that size: any other size is rescaled by the platform, and every rescale costs detail."));
    }

    /// <summary>
    /// Compares the timeline's frame rate and length with the preset. The rate is compared for
    /// equality because the preset names its cadence; the length is compared against the platform's
    /// single-upload ceiling, with a sub-second run time called out as advice rather than a blocker.
    /// </summary>
    private static void AuditTimeline(ProjectTimeline timeline, SocialExportPreset preset, List<SocialComplianceIssue> issues)
    {
        if (timeline.FramesPerSecond != preset.FramesPerSecond)
        {
            string consequence = timeline.FramesPerSecond < preset.FramesPerSecond
                ? $"exporting at {preset.FramesPerSecond} fps repeats frames instead of creating true {preset.FramesPerSecond} fps motion"
                : $"exporting at {preset.FramesPerSecond} fps drops frames";
            issues.Add(new SocialComplianceIssue(
                SocialComplianceArea.FrameRate,
                SocialComplianceSeverity.Error,
                $"The timeline plays at {timeline.FramesPerSecond} fps; {preset.Name} is a {preset.FramesPerSecond} fps delivery, and {consequence}.",
                $"Set the timeline rate to {preset.FramesPerSecond} fps and re-time the keys, or deliver this edit to a preset that runs at {timeline.FramesPerSecond} fps."));
        }

        if (timeline.DurationFrames <= 0)
        {
            issues.Add(new SocialComplianceIssue(
                SocialComplianceArea.Duration,
                SocialComplianceSeverity.Error,
                "The timeline holds no frames, so there is nothing to deliver.",
                "Set a duration of at least one frame, then render; the preset's ceiling and rate apply to a timeline that exists."));
            return;
        }

        double seconds = timeline.DurationFrames / (double)timeline.FramesPerSecond;
        if (seconds > preset.MaxDurationSeconds)
        {
            issues.Add(new SocialComplianceIssue(
                SocialComplianceArea.Duration,
                SocialComplianceSeverity.Error,
                $"{FormatDuration(seconds)} runs past {preset.Name}'s {FormatDuration(preset.MaxDurationSeconds)} single-upload ceiling.",
                $"Trim or split the timeline to {FormatDuration(preset.MaxDurationSeconds)} or less; the platform refuses a single upload past that length."));
        }
        else if (seconds < MinimumAuditedDurationSeconds)
        {
            issues.Add(new SocialComplianceIssue(
                SocialComplianceArea.Duration,
                SocialComplianceSeverity.Warning,
                $"The timeline lasts {FormatDuration(seconds)}, shorter than the {MinimumAuditedDurationSeconds}-second floor most feeds will show.",
                $"Let the edit run at least {MinimumAuditedDurationSeconds} second before delivering it; a sub-second upload is usually treated as a mistake."));
        }
    }

    /// <summary>
    /// The video filter that makes any input conform to the preset: shrink until it fits, pad the
    /// remainder with black, square the sample aspect ratio and normalize the frame rate. Padding,
    /// never cropping, so a generated command cannot silently cut the picture.
    /// </summary>
    private static string VideoFilter(SocialExportPreset preset) => string.Create(
        CultureInfo.InvariantCulture,
        $"scale={preset.Width}:{preset.Height}:force_original_aspect_ratio=decrease,"
        + $"pad={preset.Width}:{preset.Height}:(ow-iw)/2:(oh-ih)/2:color=black,"
        + $"setsar=1,fps={preset.FramesPerSecond}");

    /// <summary>
    /// Encoder, rate control, keyframe interval and quality settings for one preset. libx264 gets the
    /// reference bitrate-targeted settings every FFmpeg build runs; NVENC gets the same target bitrate
    /// and 2-second keyframe interval through its own rate-control options.
    /// </summary>
    private static void AddEncoderArguments(List<string> arguments, SocialExportPreset preset, bool preferHardwareEncoder)
    {
        string bitrate = preset.VideoBitrateKbps.ToString(CultureInfo.InvariantCulture) + "k";
        // 1.5x the delivery bitrate for short peaks and 2x for the buffer keeps the average at the
        // platform's recommendation while a cut or a flash does not turn into a filed complaint.
        string maxrate = (preset.VideoBitrateKbps * 3 / 2).ToString(CultureInfo.InvariantCulture) + "k";
        string bufsize = (preset.VideoBitrateKbps * 2).ToString(CultureInfo.InvariantCulture) + "k";
        string gop = (preset.FramesPerSecond * 2).ToString(CultureInfo.InvariantCulture);

        arguments.Add("-c:v");
        arguments.Add(preferHardwareEncoder ? HardwareEncoderName : SoftwareEncoderName);
        arguments.Add("-preset");
        arguments.Add(preferHardwareEncoder ? "p6" : "slow");
        if (preferHardwareEncoder)
        {
            arguments.Add("-rc");
            arguments.Add("vbr");
        }
        arguments.Add("-b:v");
        arguments.Add(bitrate);
        arguments.Add("-maxrate");
        arguments.Add(maxrate);
        arguments.Add("-bufsize");
        arguments.Add(bufsize);
        arguments.Add("-g");
        arguments.Add(gop);
    }

    /// <summary>
    /// The canvas shape reduced by its greatest common divisor, the same reduction the presets use, or
    /// "no canvas" for a size that is not a picture at all.
    /// </summary>
    internal static string AspectLabel(int width, int height)
    {
        var (reducedWidth, reducedHeight) = ReduceRatio(width, height);
        return reducedWidth == 0 ? "no canvas" : $"{reducedWidth}:{reducedHeight}";
    }

    /// <summary>The shape as two reduced positive integers, or (0, 0) when the size is not a picture.</summary>
    internal static (int Width, int Height) ReduceRatio(int width, int height)
    {
        if (width <= 0 || height <= 0) return (0, 0);
        int divisor = GreatestCommonDivisor(width, height);
        return (width / divisor, height / divisor);
    }

    /// <summary>Euclid's algorithm, with the zero case answered as one so a reduction never divides by zero.</summary>
    internal static int GreatestCommonDivisor(int first, int second)
    {
        first = Math.Abs(first);
        second = Math.Abs(second);
        while (second != 0)
        {
            (first, second) = (second, first % second);
        }
        return first == 0 ? 1 : first;
    }

    /// <summary>
    /// A length in seconds written the way a person reads it: "42.5 s" under a minute, "3:05" under an
    /// hour and "1:23:45" beyond it, always with the invariant culture so a reply is identical on every
    /// machine.
    /// </summary>
    internal static string FormatDuration(double seconds)
    {
        if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds <= 0) return "0 s";
        if (seconds >= 3600)
            return TimeSpan.FromSeconds(seconds).ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture);
        if (seconds >= 60)
            return TimeSpan.FromSeconds(seconds).ToString(@"m\:ss", CultureInfo.InvariantCulture);
        return seconds.ToString("0.##", CultureInfo.InvariantCulture) + " s";
    }
}
