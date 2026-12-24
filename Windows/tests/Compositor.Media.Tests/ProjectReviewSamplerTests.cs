using Xunit;
using Compositor.Core;

namespace Compositor.Media.Tests;

public sealed class ProjectReviewSamplerTests
{
    [Fact]
    public void SamplingIncludesBothEndpointsAndStaysWithinTheBudget()
    {
        var frames = ProjectReviewSampler.SampleFrames(100, 12);

        Assert.Equal(12, frames.Count);
        Assert.Equal(0, frames[0]);
        Assert.Equal(99, frames[^1]);
        Assert.Equal(frames.Count, frames.Distinct().Count());
        Assert.True(frames.Zip(frames.Skip(1), (left, right) => right > left).All(value => value));
    }

    [Fact]
    public async Task SampleAsyncDecodesFramesAndAudioPeaksFromASavedTimeline()
    {
        string root = Path.Combine(Path.GetTempPath(), "compositor-review", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var tools = FfmpegTools.Find();
            string source = Path.Combine(root, "review.mp4");
            await tools.RunAsync(false, ["-y", "-v", "error",
                "-f", "lavfi", "-i", "color=c=red:s=64x48:r=24:d=1",
                "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000:duration=1",
                "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", source], CancellationToken.None);
            var imported = await FfmpegMedia.ImportAsync(tools, source, Path.Combine(root, "staging"), CancellationToken.None);
            var document = EditorDocument.Create(64, 48);
            Assert.True(document.SetAnimationSettings(24, 24, false));
            Assert.NotNull(document.ImportMedia(imported.Asset, imported.Path, imported.Poster, 0));
            var snapshot = document.CaptureSave().Snapshot;

            var sampling = await ProjectReviewSampler.SampleAsync(snapshot, tools, maxSamples: 4, maximumEdge: 64);

            Assert.Equal([0, 8, 15, 23], sampling.Frames.Select(frame => frame.Frame).ToArray());
            Assert.NotNull(sampling.Audio);
            Assert.True(sampling.Audio!.FramePeaks.Max() > 0.1f);
            Assert.Empty(sampling.Warnings);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }
}
