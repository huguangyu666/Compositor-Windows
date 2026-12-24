using Compositor.Core;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// The social delivery specification library, measured in both directions it exists for: the catalog
/// of platform specs and the audit of an open project against one of them, plus the FFmpeg command the
/// preset renders.
/// <para>
/// The catalog is checked for the six mainstream platform families the library exists for, for specs
/// that are complete and internally consistent, and for a lookup that ignores case and whitespace. The audit
/// is checked from both sides: a project built to a preset's own specification must pass every preset,
/// and a project that misses the canvas, the shape, the frame rate or the ceiling must report each miss
/// as a blocking finding with a recommendation, while a missing timeline or a sub-second run stays
/// advisory. The FFmpeg builder is checked for determinism, for the exact filter that normalizes any
/// input to the delivery canvas, for the preset's own bitrate, level and keyframe interval, for the
/// hardware switch that never silently falls back, for audio muxed as the second input, and for the
/// malformed requests it has to refuse.
/// </para>
/// </summary>
public sealed class SocialMediaExportPresetLibraryTests
{
    private const string YouTube1080p60 = "youtube_1080p60";
    private const string YouTube4k60 = "youtube_4k60";
    private const string Bilibili1080p60 = "bilibili_1080p60";
    private const string DouyinTikTok = "douyin_tiktok_vertical";
    private const string Xiaohongshu = "xiaohongshu_vertical";
    private const string InstagramReels = "instagram_reels_vertical";
    private const string WeChatChannels = "wechat_channels_vertical";

    // --- the catalog ---

    [Fact]
    public void LibraryOffersAtLeastSixDistinctMainstreamPresets()
    {
        var presets = SocialMediaExportPresetLibrary.GetAllPresets();

        Assert.True(presets.Count >= 6, $"Expected at least six presets, found {presets.Count}.");
        Assert.Equal(presets.Count, presets.Select(preset => preset.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        foreach (var preset in presets)
        {
            Assert.False(string.IsNullOrWhiteSpace(preset.Id));
            Assert.False(string.IsNullOrWhiteSpace(preset.Name));
            Assert.False(string.IsNullOrWhiteSpace(preset.Platform));
            Assert.False(string.IsNullOrWhiteSpace(preset.Notes));
            Assert.InRange(preset.Width, 1, Compositor.Core.Limits.MaxSide);
            Assert.InRange(preset.Height, 1, Compositor.Core.Limits.MaxSide);
            Assert.InRange(preset.FramesPerSecond, 1, 120);
            Assert.True(preset.MaxDurationSeconds > 0, $"{preset.Id} needs an upload ceiling.");
            Assert.True(preset.VideoBitrateKbps > 0, $"{preset.Id} needs a video bitrate.");
            Assert.True(preset.AudioBitrateKbps > 0, $"{preset.Id} needs an audio bitrate.");
            Assert.Matches(@"^\d+\.\d$", preset.H264Level);

            // The aspect label is derived from the pixels, so it can never drift from the canvas.
            Assert.Equal(0, preset.Width * preset.AspectHeight - preset.Height * preset.AspectWidth);
            Assert.True(preset.PixelCount > 0);
        }
    }

    [Fact]
    public void LibraryCoversTheSixNamedPlatformDeliveries()
    {
        Assert.NotNull(SocialMediaExportPresetLibrary.TryGetPreset(YouTube1080p60));
        Assert.NotNull(SocialMediaExportPresetLibrary.TryGetPreset(YouTube4k60));
        Assert.NotNull(SocialMediaExportPresetLibrary.TryGetPreset(Bilibili1080p60));
        Assert.NotNull(SocialMediaExportPresetLibrary.TryGetPreset(DouyinTikTok));
        Assert.NotNull(SocialMediaExportPresetLibrary.TryGetPreset(Xiaohongshu));
        Assert.NotNull(SocialMediaExportPresetLibrary.TryGetPreset(InstagramReels));
        Assert.NotNull(SocialMediaExportPresetLibrary.TryGetPreset(WeChatChannels));

        var youtube1080 = SocialMediaExportPresetLibrary.GetPreset(YouTube1080p60);
        Assert.Equal(1920, youtube1080.Width);
        Assert.Equal(1080, youtube1080.Height);
        Assert.Equal("16:9", youtube1080.AspectRatio);
        Assert.Equal(60, youtube1080.FramesPerSecond);
        Assert.Equal(12_000, youtube1080.VideoBitrateKbps);
        Assert.Equal(2_073_600, youtube1080.PixelCount);
        Assert.Equal(720, youtube1080.MaxDurationMinutes);
        Assert.False(youtube1080.IsVertical);

        var youtube4k = SocialMediaExportPresetLibrary.GetPreset(YouTube4k60);
        Assert.Equal(3840, youtube4k.Width);
        Assert.Equal(2160, youtube4k.Height);
        Assert.Equal(60, youtube4k.FramesPerSecond);
        Assert.True(youtube4k.VideoBitrateKbps >= 40_000, "4K60 needs a 4K-grade upload bitrate.");
        Assert.Equal("5.2", youtube4k.H264Level);

        var bilibili = SocialMediaExportPresetLibrary.GetPreset(Bilibili1080p60);
        Assert.Equal(1920, bilibili.Width);
        Assert.Equal(1080, bilibili.Height);
        Assert.Equal(60, bilibili.FramesPerSecond);
        Assert.True(bilibili.VideoBitrateKbps >= 10_000, "The high-bitrate Bilibili tier needs a high bitrate.");

        foreach (string id in new[] { DouyinTikTok, Xiaohongshu, InstagramReels, WeChatChannels })
        {
            var vertical = SocialMediaExportPresetLibrary.GetPreset(id);
            Assert.Equal(1080, vertical.Width);
            Assert.Equal(1920, vertical.Height);
            Assert.Equal("9:16", vertical.AspectRatio);
            Assert.Equal(30, vertical.FramesPerSecond);
            Assert.True(vertical.IsVertical);
        }
    }

    [Fact]
    public void PresetLookupIgnoresCaseAndSurroundingWhitespace()
    {
        var padded = SocialMediaExportPresetLibrary.TryGetPreset("  YOUTUBE_1080P60 ");
        Assert.NotNull(padded);
        Assert.Equal(YouTube1080p60, padded.Id);

        Assert.Equal(YouTube4k60, SocialMediaExportPresetLibrary.GetPreset("Youtube_4K60").Id);
        Assert.Equal(Xiaohongshu, SocialMediaExportPresetLibrary.GetPreset(" Xiaohongshu_Vertical\t").Id);

        Assert.Null(SocialMediaExportPresetLibrary.TryGetPreset("no_such_preset"));
        Assert.Null(SocialMediaExportPresetLibrary.TryGetPreset(""));
        Assert.Null(SocialMediaExportPresetLibrary.TryGetPreset("   "));
        Assert.Null(SocialMediaExportPresetLibrary.TryGetPreset(null));
    }

    [Fact]
    public void UnknownPresetIsRefusedByEveryEntryPoint()
    {
        var missing = Assert.Throws<KeyNotFoundException>(() => SocialMediaExportPresetLibrary.GetPreset("no_such_preset"));
        Assert.Contains(YouTube1080p60, missing.Message);
        Assert.Contains(InstagramReels, missing.Message);

        Assert.Throws<KeyNotFoundException>(() =>
            SocialMediaExportPresetLibrary.AuditProjectForPreset(Project(1920, 1080, 60, 60), "no_such_preset"));
        Assert.Throws<KeyNotFoundException>(() =>
            SocialMediaExportPresetLibrary.BuildFfmpegArgsForPreset("no_such_preset", "pipe:0", null, @"C:\out\video.mp4"));
        Assert.Throws<ArgumentException>(() => SocialMediaExportPresetLibrary.GetPreset("   "));
        Assert.Throws<ArgumentNullException>(() =>
            SocialMediaExportPresetLibrary.AuditProjectForPreset(null!, YouTube1080p60));
    }

    // --- audit: compliant projects ---

    [Fact]
    public void EveryPresetAcceptsAProjectBuiltToItsOwnSpecification()
    {
        foreach (var preset in SocialMediaExportPresetLibrary.GetAllPresets())
        {
            // Thirty seconds is inside every preset's ceiling and the canvas, shape and rate are its own.
            var report = SocialMediaExportPresetLibrary.AuditProjectForPreset(
                Project(preset.Width, preset.Height, preset.FramesPerSecond, 30), preset.Id);

            Assert.True(report.IsCompliant, $"{preset.Id} rejected its own specification: {report.Summary}");
            Assert.Equal(0, report.ErrorCount);
            Assert.Equal(0, report.WarningCount);
            Assert.Empty(report.Issues);
            Assert.Equal(preset.Width, report.Width);
            Assert.Equal(preset.Height, report.Height);
            Assert.Equal(preset.AspectRatio, report.AspectRatio);
            Assert.Equal(preset.FramesPerSecond, report.FramesPerSecond ?? 0);
            Assert.Equal(30d, report.DurationSeconds ?? double.NaN);
            Assert.Contains("meets the preset", report.Summary);
        }
    }

    [Fact]
    public void ExactlyAtTheUploadCeilingStillComplies()
    {
        var preset = SocialMediaExportPresetLibrary.GetPreset(DouyinTikTok);
        int frames = preset.MaxDurationSeconds * preset.FramesPerSecond;

        var report = SocialMediaExportPresetLibrary.AuditProjectForPreset(
            ProjectWithFrames(preset.Width, preset.Height, preset.FramesPerSecond, frames), preset.Id);

        Assert.True(report.IsCompliant);
        Assert.Equal((double)preset.MaxDurationSeconds, report.DurationSeconds ?? double.NaN);
        Assert.Empty(report.Issues);
    }

    // --- audit: blocking findings ---

    [Fact]
    public void WidescreenProjectFailsEveryRequirementOfAVerticalPreset()
    {
        var preset = SocialMediaExportPresetLibrary.GetPreset(DouyinTikTok);

        // A 16:9 edit at 24 fps running fifteen minutes, against a 9:16 delivery capped at ten.
        var report = SocialMediaExportPresetLibrary.AuditProjectForPreset(Project(1920, 1080, 24, 900), preset.Id);

        Assert.False(report.IsCompliant);
        Assert.Equal(4, report.ErrorCount);
        Assert.Equal(0, report.WarningCount);
        Assert.Equal("16:9", report.AspectRatio);
        Assert.Equal(900d, report.DurationSeconds ?? double.NaN);
        Assert.Contains(report.Issues, issue => issue.Area == SocialComplianceArea.AspectRatio && issue.IsBlocking);
        Assert.Contains(report.Issues, issue => issue.Area == SocialComplianceArea.Resolution && issue.IsBlocking);
        Assert.Contains(report.Issues, issue => issue.Area == SocialComplianceArea.FrameRate && issue.IsBlocking);
        Assert.Contains(report.Issues, issue => issue.Area == SocialComplianceArea.Duration && issue.IsBlocking);

        // Every finding explains the fix, and the report collects them without duplicates.
        Assert.All(report.Issues, issue => Assert.False(string.IsNullOrWhiteSpace(issue.Recommendation)));
        Assert.Equal(4, report.Recommendations.Count);
        Assert.Contains(report.Recommendations, recommendation => recommendation.Contains("1080x1920", StringComparison.Ordinal));
        Assert.Contains(report.Recommendations, recommendation => recommendation.Contains("9:16", StringComparison.Ordinal));
        Assert.Contains(report.Recommendations, recommendation => recommendation.Contains("30 fps", StringComparison.Ordinal));
        Assert.Contains(report.Recommendations, recommendation => recommendation.Contains("10:00", StringComparison.Ordinal));
        Assert.Contains("4 blocking issues", report.Summary);
    }

    [Fact]
    public void WrongFrameRateAloneBlocksAnOtherwiseMatchingDelivery()
    {
        var report = SocialMediaExportPresetLibrary.AuditProjectForPreset(Project(1920, 1080, 30, 60), YouTube1080p60);

        Assert.False(report.IsCompliant);
        var issue = Assert.Single(report.Issues);
        Assert.Equal(SocialComplianceArea.FrameRate, issue.Area);
        Assert.True(issue.IsBlocking);
        Assert.Contains("30 fps", issue.Message);
        Assert.Contains("60 fps", issue.Message);
        Assert.Contains("repeats frames", issue.Message);
        Assert.Contains("60 fps", issue.Recommendation);
        Assert.Equal(60d, report.DurationSeconds ?? double.NaN);
    }

    [Fact]
    public void CanvasBelowTheDeliverySizeFailsOnlyTheResolutionCheck()
    {
        var report = SocialMediaExportPresetLibrary.AuditProjectForPreset(Project(1280, 720, 60, 60), YouTube1080p60);

        Assert.False(report.IsCompliant);
        var issue = Assert.Single(report.Issues);
        Assert.Equal(SocialComplianceArea.Resolution, issue.Area);
        Assert.True(issue.IsBlocking);
        Assert.Contains("1280x720", issue.Message);
        Assert.Contains("1920x1080", issue.Message);
        Assert.Contains("smaller", issue.Message);
        Assert.Contains("1920x1080", issue.Recommendation);

        // The shape is still correct, so the aspect-ratio check has nothing to say.
        Assert.DoesNotContain(report.Issues, finding => finding.Area == SocialComplianceArea.AspectRatio);
        Assert.Equal("16:9", report.AspectRatio);
    }

    [Fact]
    public void CanvasAboveTheDeliverySizeIsBlockingToo()
    {
        var report = SocialMediaExportPresetLibrary.AuditProjectForPreset(Project(3840, 2160, 60, 60), YouTube1080p60);

        Assert.False(report.IsCompliant);
        var issue = Assert.Single(report.Issues);
        Assert.Equal(SocialComplianceArea.Resolution, issue.Area);
        Assert.Contains("larger", issue.Message);
        Assert.Contains("downscaled", issue.Recommendation);
    }

    [Fact]
    public void FourByThreeCanvasFailsShapeAndSizeAsTwoSeparateFixes()
    {
        var report = SocialMediaExportPresetLibrary.AuditProjectForPreset(Project(1440, 1080, 60, 60), YouTube1080p60);

        Assert.False(report.IsCompliant);
        Assert.Equal(2, report.ErrorCount);
        Assert.Equal("4:3", report.AspectRatio);
        Assert.Contains(report.Issues, issue => issue.Area == SocialComplianceArea.AspectRatio);
        Assert.Contains(report.Issues, issue => issue.Area == SocialComplianceArea.Resolution);
    }

    [Fact]
    public void RunningPastTheUploadCeilingBlocksShortVideoDelivery()
    {
        var preset = SocialMediaExportPresetLibrary.GetPreset(InstagramReels);
        int frames = 181 * preset.FramesPerSecond;

        var report = SocialMediaExportPresetLibrary.AuditProjectForPreset(
            ProjectWithFrames(preset.Width, preset.Height, preset.FramesPerSecond, frames), preset.Id);

        Assert.False(report.IsCompliant);
        var issue = Assert.Single(report.Issues);
        Assert.Equal(SocialComplianceArea.Duration, issue.Area);
        Assert.True(issue.IsBlocking);
        Assert.Contains("3:01", issue.Message);
        Assert.Contains("3:00", issue.Message);
        Assert.Contains("3:00", issue.Recommendation);
    }

    [Fact]
    public void AnEmptyTimelineIsBlocking()
    {
        var report = SocialMediaExportPresetLibrary.AuditProjectForPreset(ProjectWithFrames(1920, 1080, 60, 0), YouTube1080p60);

        Assert.False(report.IsCompliant);
        var issue = Assert.Single(report.Issues);
        Assert.Equal(SocialComplianceArea.Duration, issue.Area);
        Assert.True(issue.IsBlocking);
        Assert.Contains("no frames", issue.Message);
        Assert.Equal(0d, report.DurationSeconds ?? double.NaN);
    }

    // --- audit: advisory findings ---

    [Fact]
    public void MissingTimelineIsAdvisoryAndLeavesTheUnknownsUnknown()
    {
        var report = SocialMediaExportPresetLibrary.AuditProjectForPreset(Still(1920, 1080), YouTube1080p60);

        Assert.True(report.IsCompliant);
        Assert.Equal(0, report.ErrorCount);
        var issue = Assert.Single(report.Issues);
        Assert.Equal(SocialComplianceArea.Timeline, issue.Area);
        Assert.False(issue.IsBlocking);
        Assert.Contains("no timeline", issue.Message);
        Assert.Null(report.FramesPerSecond);
        Assert.Null(report.DurationSeconds);
        Assert.Contains("advisory", report.Summary);
    }

    [Fact]
    public void AMissingTimelineDoesNotHideABadCanvas()
    {
        var report = SocialMediaExportPresetLibrary.AuditProjectForPreset(Still(1080, 1920), YouTube1080p60);

        Assert.False(report.IsCompliant);
        Assert.Contains(report.Issues, issue => issue.Area == SocialComplianceArea.AspectRatio && issue.IsBlocking);
        Assert.Contains(report.Issues, issue => issue.Area == SocialComplianceArea.Resolution && issue.IsBlocking);
        Assert.Contains(report.Issues, issue => issue.Area == SocialComplianceArea.Timeline && !issue.IsBlocking);
        Assert.Null(report.FramesPerSecond);
    }

    [Fact]
    public void SubSecondTimelineIsAdvisoryNotBlocking()
    {
        // Half a second at sixty: inside the preset's rate and canvas, below the one-second floor.
        var report = SocialMediaExportPresetLibrary.AuditProjectForPreset(ProjectWithFrames(1920, 1080, 60, 30), YouTube1080p60);

        Assert.True(report.IsCompliant);
        var issue = Assert.Single(report.Issues);
        Assert.Equal(SocialComplianceArea.Duration, issue.Area);
        Assert.False(issue.IsBlocking);
        Assert.Contains("0.5 s", issue.Message);
        Assert.Equal(0.5, report.DurationSeconds ?? double.NaN);
    }

    [Fact]
    public void ANonPositiveTimelineRateIsReportedWithoutInventingADuration()
    {
        var snapshot = Snapshot(1920, 1080, new ProjectTimeline { FramesPerSecond = 0, DurationFrames = 120 });

        var report = SocialMediaExportPresetLibrary.AuditProjectForPreset(snapshot, YouTube1080p60);

        Assert.False(report.IsCompliant);
        var issue = Assert.Single(report.Issues);
        Assert.Equal(SocialComplianceArea.FrameRate, issue.Area);
        Assert.True(issue.IsBlocking);
        Assert.Null(report.FramesPerSecond);
        Assert.Null(report.DurationSeconds);
    }

    // --- the FFmpeg builder ---

    [Fact]
    public void FfmpegArgumentsRenderThePresetDeterministically()
    {
        const string input = @"C:\render\frame%06d.png";
        const string output = @"C:\render\youtube_1080p60.mp4";

        var first = SocialMediaExportPresetLibrary.BuildFfmpegArgsForPreset(YouTube1080p60, input, null, output);
        var second = SocialMediaExportPresetLibrary.BuildFfmpegArgsForPreset(YouTube1080p60, input, null, output);

        // Same request, byte-identical list: the generator owns the order and the formatting.
        Assert.Equal<string>(first, second);
        Assert.Equal<string>(["-hide_banner", "-y", "-nostdin", "-i"], first.Take(4));

        var list = first.ToList();
        Assert.Equal(input, list[list.IndexOf("-i") + 1]);
        Assert.Equal("-map", list[list.IndexOf("0:v:0") - 1]);
        Assert.Equal(
            "scale=1920:1080:force_original_aspect_ratio=decrease,"
            + "pad=1920:1080:(ow-iw)/2:(oh-ih)/2:color=black,"
            + "setsar=1,fps=60",
            list[list.IndexOf("-vf") + 1]);
        Assert.Equal("-c:v", list[list.IndexOf("libx264") - 1]);
        Assert.Equal("-b:v", list[list.IndexOf("12000k") - 1]);
        Assert.Equal("18000k", list[list.IndexOf("-maxrate") + 1]);
        Assert.Equal("24000k", list[list.IndexOf("-bufsize") + 1]);
        Assert.Equal("120", list[list.IndexOf("-g") + 1]);
        Assert.Equal("high", list[list.IndexOf("-profile:v") + 1]);
        Assert.Equal("4.2", list[list.IndexOf("-level") + 1]);
        Assert.Equal("yuv420p", list[list.IndexOf("-pix_fmt") + 1]);
        Assert.Equal("+faststart", list[list.IndexOf("-movflags") + 1]);
        Assert.Contains("-an", list);
        Assert.Equal(output, list[^1]);
    }

    [Fact]
    public void HardwarePreferenceAsksForNvencAndNeverPretendsToFallBack()
    {
        var args = SocialMediaExportPresetLibrary.BuildFfmpegArgsForPreset(
            YouTube4k60, "pipe:0", null, @"C:\render\4k60.mp4", preferHardwareEncoder: true);
        var list = args.ToList();

        Assert.Equal("h264_nvenc", list[list.IndexOf("-c:v") + 1]);
        Assert.DoesNotContain("libx264", list);
        Assert.Equal("p6", list[list.IndexOf("-preset") + 1]);
        Assert.Equal("vbr", list[list.IndexOf("-rc") + 1]);
        Assert.Equal("45000k", list[list.IndexOf("-b:v") + 1]);
        Assert.Equal("67500k", list[list.IndexOf("-maxrate") + 1]);
        Assert.Equal("90000k", list[list.IndexOf("-bufsize") + 1]);
        Assert.Equal("120", list[list.IndexOf("-g") + 1]);
        Assert.Equal("5.2", list[list.IndexOf("-level") + 1]);
        Assert.Equal(@"C:\render\4k60.mp4", list[^1]);
    }

    [Fact]
    public void AudioIsMuxedAsTheSecondInputAndTheOnlySoundtrack()
    {
        const string audio = @"C:\music\score.wav";
        const string output = @"C:\render\reel.mp4";

        var args = SocialMediaExportPresetLibrary.BuildFfmpegArgsForPreset(InstagramReels, "pipe:0", audio, output);
        var list = args.ToList();

        Assert.Equal(2, list.Count(argument => argument == "-i"));
        Assert.Equal("pipe:0", list[list.IndexOf("-i") + 1]);
        Assert.Equal(audio, list[list.LastIndexOf("-i") + 1]);
        Assert.Equal("-map", list[list.IndexOf("1:a:0") - 1]);
        Assert.Equal("aac", list[list.IndexOf("-c:a") + 1]);
        Assert.Equal("192k", list[list.IndexOf("-b:a") + 1]);
        Assert.Equal("48000", list[list.IndexOf("-ar") + 1]);
        Assert.Equal("2", list[list.IndexOf("-ac") + 1]);
        Assert.DoesNotContain("-an", list);
        Assert.True(list.IndexOf("-shortest") < list.IndexOf(output));
        Assert.Equal(output, list[^1]);
    }

    [Fact]
    public void ABlankAudioPathStillWritesASilentFile()
    {
        var args = SocialMediaExportPresetLibrary.BuildFfmpegArgsForPreset(
            InstagramReels, "pipe:0", "   ", @"C:\render\reel.mp4");

        Assert.Single(args, argument => argument == "-i");
        Assert.Contains("-an", args);
        Assert.DoesNotContain("-c:a", args);
    }

    [Fact]
    public void EachPresetNormalizesToItsOwnVerticalFrameAndBitrate()
    {
        var args = SocialMediaExportPresetLibrary.BuildFfmpegArgsForPreset(
            InstagramReels, @"C:\render\frame%04d.png", null, @"C:\render\reel.mp4");
        var list = args.ToList();

        string filter = list[list.IndexOf("-vf") + 1];
        Assert.StartsWith("scale=1080:1920:", filter);
        Assert.Contains("pad=1080:1920:", filter);
        Assert.EndsWith("setsar=1,fps=30", filter);
        Assert.Equal("8000k", list[list.IndexOf("-b:v") + 1]);
        Assert.Equal("4.1", list[list.IndexOf("-level") + 1]);
        Assert.Equal("60", list[list.IndexOf("-g") + 1]);
    }

    [Fact]
    public void BuildRefusesMissingInputsAndAForeignContainer()
    {
        Assert.Throws<ArgumentException>(() =>
            SocialMediaExportPresetLibrary.BuildFfmpegArgsForPreset(YouTube1080p60, null!, null, @"C:\out\video.mp4"));
        Assert.Throws<ArgumentException>(() =>
            SocialMediaExportPresetLibrary.BuildFfmpegArgsForPreset(YouTube1080p60, "  ", null, @"C:\out\video.mp4"));
        Assert.Throws<ArgumentException>(() =>
            SocialMediaExportPresetLibrary.BuildFfmpegArgsForPreset(YouTube1080p60, "pipe:0", null, null!));
        Assert.Throws<ArgumentException>(() =>
            SocialMediaExportPresetLibrary.BuildFfmpegArgsForPreset(YouTube1080p60, "pipe:0", null, @"C:\out\video.mkv"));
    }

    // --- helpers ---

    /// <summary>A project with the canvas, rate and whole-second length a test asks for, and no layers.</summary>
    private static ProjectSnapshot Project(int width, int height, int framesPerSecond, double seconds) =>
        Snapshot(width, height, new ProjectTimeline
        {
            FramesPerSecond = framesPerSecond,
            DurationFrames = (int)Math.Round(seconds * framesPerSecond),
            Loop = false,
        });

    /// <summary>A project whose timeline is an exact frame count, for lengths that are not whole seconds.</summary>
    private static ProjectSnapshot ProjectWithFrames(int width, int height, int framesPerSecond, int durationFrames) =>
        Snapshot(width, height, new ProjectTimeline
        {
            FramesPerSecond = framesPerSecond,
            DurationFrames = durationFrames,
            Loop = false,
        });

    /// <summary>A project with no timeline at all: a canvas that has never been made into a video.</summary>
    private static ProjectSnapshot Still(int width, int height) => Snapshot(width, height, null);

    private static ProjectSnapshot Snapshot(int width, int height, ProjectTimeline? timeline) => new()
    {
        Manifest = new ProjectManifest
        {
            DocumentId = Guid.NewGuid(),
            Width = width,
            Height = height,
            Layers = [],
            Timeline = timeline,
        },
        Images = new Dictionary<Guid, Surface>(),
        Masks = new Dictionary<Guid, MaskSurface>(),
    };
}
