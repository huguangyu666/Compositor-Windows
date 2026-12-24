using System.Buffers;
using System.Diagnostics;
using Xunit;
using Xunit.Abstractions;

namespace Compositor.Core.Tests;

/// <summary>
/// Timing here measures the box, so the file runs on its own: a spill from another collection turns
/// a throughput guardrail into a scheduler test.
/// </summary>
[CollectionDefinition("Shutter motion blur performance", DisableParallelization = true)]
public sealed class ShutterMotionBlurPerformanceCollection { }

/// <summary>
/// Covers the shutter-angle motion blur renderer: a single sample must be the plain composite, a
/// fractional frame must interpolate between keys, the averaged bytes must match a straightforward
/// scalar reference, and a shutter window must never reach across a hard cut. The last test reports
/// the pooled SIMD average against the scalar one it replaced.
/// </summary>
[Collection("Shutter motion blur performance")]
public sealed class ShutterMotionBlurTests(ITestOutputHelper output)
{
    private static Surface Solid(int width, int height, byte red, byte green, byte blue)
    {
        var surface = new Surface(width, height);
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int index = y * surface.Stride + x * 4;
                surface.Pixels[index] = red; surface.Pixels[index + 1] = green;
                surface.Pixels[index + 2] = blue; surface.Pixels[index + 3] = 255;
            }
        return surface;
    }

    /// <summary>A textured, fully opaque layer so every resampled sub-frame differs from its neighbor.</summary>
    private static Surface Texture(int width, int height)
    {
        var surface = new Surface(width, height);
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int index = y * surface.Stride + x * 4;
                surface.Pixels[index] = (byte)(x * 255 / Math.Max(1, width - 1));
                surface.Pixels[index + 1] = (byte)(y * 255 / Math.Max(1, height - 1));
                surface.Pixels[index + 2] = (byte)((x + y) % 97);
                surface.Pixels[index + 3] = 255;
            }
        return surface;
    }

    /// <summary>One animated, textured layer: motion blur has something to average.</summary>
    private static EditorDocument MovingScene(int width, int height)
    {
        var doc = EditorDocument.Create(width, height);
        doc.DeleteLayer(doc.Snapshot.Manifest.Layers[0].Id);
        var source = doc.ImportImage(Texture(width, height), "Source");
        Assert.True(doc.SetAnimationSettings(72, 30, false));
        Assert.True(doc.SetAnimationKeys(source.Id, 0, new Dictionary<AnimationProperty, double>
            { [AnimationProperty.PositionX] = width * .35, [AnimationProperty.Rotation] = -6 }));
        Assert.True(doc.SetAnimationKeys(source.Id, 60, new Dictionary<AnimationProperty, double>
            { [AnimationProperty.PositionX] = width * .65, [AnimationProperty.Rotation] = 14 }, "smooth"));
        return doc;
    }

    /// <summary>A small square that travels on a linear key pair, easy to locate by its centroid.</summary>
    private static EditorDocument MovingSquare(int width, int height)
    {
        var doc = EditorDocument.Create(width, height);
        doc.DeleteLayer(doc.Snapshot.Manifest.Layers[0].Id);
        var square = doc.ImportImage(Solid(16, 16, 255, 255, 255), "Square");
        Assert.True(doc.SetAnimationSettings(36, 30, false));
        Assert.True(doc.SetAnimationKeys(square.Id, 0, new Dictionary<AnimationProperty, double> { [AnimationProperty.PositionX] = 40 }));
        Assert.True(doc.SetAnimationKeys(square.Id, 20, new Dictionary<AnimationProperty, double> { [AnimationProperty.PositionX] = 160 }));
        return doc;
    }

    /// <summary>Two shots butted together at frame 10: red before the cut, blue after it.</summary>
    private static EditorDocument TwoShotScene()
    {
        var doc = EditorDocument.Create(64, 48);
        var first = doc.Snapshot.Manifest.Layers[0].Id;
        doc.FillPixels(first, 255, 0, 0);
        Assert.True(doc.SetAnimationSettings(24, 24, false));
        var second = doc.ImportImage(Solid(64, 48, 0, 0, 255), "Shot B");
        Assert.Equal(24, doc.Snapshot.Manifest.Timeline!.DurationFrames);
        Assert.True(doc.SetAnimationClip(first, 0, 10));
        Assert.True(doc.SetAnimationClip(second.Id, 10, 24));
        return doc;
    }

    /// <summary>Alpha-weighted horizontal centroid of a rendered frame, in pixels.</summary>
    private static double CentroidX(Surface frame)
    {
        double weighted = 0, total = 0;
        for (int y = 0; y < frame.Height; y++)
            for (int x = 0; x < frame.Width; x++)
            {
                int alpha = frame.Pixels[y * frame.Stride + x * 4 + 3];
                if (alpha == 0) continue;
                weighted += (x + .5) * alpha; total += alpha;
            }
        Assert.True(total > 0, "The frame is empty; nothing to measure.");
        return weighted / total;
    }

    private static Surface Composite(ProjectSnapshot snapshot, double frame) =>
        new CanvasCompositor(AnimationEvaluator.EvaluateAt(snapshot, frame)).Render();

    /// <summary>
    /// The scalar average the renderer replaced: one full-frame byte sum per sample, then an
    /// integer divide with round-half-up. Kept deliberately naive so it can disagree with the
    /// optimized path.
    /// </summary>
    private static byte[] ScalarAverage(ProjectSnapshot snapshot, double frame, double shutterAngle, int samples)
    {
        int width = snapshot.Manifest.Width, height = snapshot.Manifest.Height, byteCount = width * height * 4;
        double span = shutterAngle / 360.0, half = span * 0.5;
        double maxFrame = Math.Max(0, snapshot.Manifest.Timeline!.DurationFrames - 1);
        var sums = new int[byteCount];
        for (int s = 0; s < samples; s++)
        {
            double fraction = samples <= 1 ? .5 : s / (double)(samples - 1);
            double time = Math.Clamp(frame - half + fraction * span, 0, maxFrame);
            var rendered = Composite(snapshot, time).Pixels;
            for (int i = 0; i < byteCount; i++) sums[i] += rendered[i];
        }
        var average = new byte[byteCount];
        for (int i = 0; i < byteCount; i++) average[i] = (byte)Math.Min(255, (sums[i] + samples / 2) / samples);
        return average;
    }

    [Fact]
    public void OneSampleIsExactlyThePlainComposite()
    {
        var snapshot = MovingScene(160, 96).Snapshot;
        foreach (var (frame, angle) in new[] { (12.0, 180.0), (12.5, 180.0), (12.5, 0.0), (7.25, .5) })
        {
            var expected = Composite(snapshot, frame);
            var blurred = ShutterMotionBlurRenderer.RenderFrameAt(snapshot, frame, angle, 1);
            Assert.Equal(expected.Width, blurred.Width);
            Assert.Equal(expected.Height, blurred.Height);
            Assert.Equal(expected.Pixels, blurred.Pixels);
        }
        // The integer overload must stay a plain forward to the fractional one.
        Assert.Equal(ShutterMotionBlurRenderer.RenderFrameAt(snapshot, 12.0, 180, 5).Pixels,
            ShutterMotionBlurRenderer.RenderFrame(snapshot, 12, 180, 5).Pixels);
        Assert.Equal(Composite(snapshot, 12).Pixels, ShutterMotionBlurRenderer.RenderFrame(snapshot, 12, 180, 1).Pixels);
    }

    [Fact]
    public void FractionalFrameInterpolatesBetweenKeyframes()
    {
        var snapshot = MovingSquare(200, 120).Snapshot;
        double before = CentroidX(Composite(snapshot, 5));
        double after = CentroidX(Composite(snapshot, 6));
        double middle = CentroidX(Composite(snapshot, 5.5));
        // Linear keys: 40 px at frame 0 to 160 px at frame 20 is 6 px per frame.
        Assert.InRange(before, 69, 71);
        Assert.InRange(after, 75, 77);
        Assert.True(middle > before && middle < after, $"Frame 5.5 sits at {middle:F2}, outside ({before:F2}, {after:F2}).");
        Assert.InRange(middle, (before + after) / 2 - 1, (before + after) / 2 + 1);
        // The same interpolation has to survive the RenderFrameAt entry point.
        Assert.InRange(CentroidX(ShutterMotionBlurRenderer.RenderFrameAt(snapshot, 5.5, 180, 1)), 72, 74);
    }

    [Fact]
    public void ShutterAverageMatchesTheScalarReferenceWithinOneByte()
    {
        var snapshot = MovingScene(160, 96).Snapshot;
        // An explicit empty set means "no cuts", so the comparison covers the plain window only.
        var noCuts = new HashSet<int>();
        foreach (var (frame, angle, samples) in new[]
                 { (12.3, 180.0, 5), (4.5, 270.0, 3), (20.1, 90.0, 2), (33.0, 360.0, 8), (0.4, 180.0, 5) })
        {
            var blurred = ShutterMotionBlurRenderer.RenderFrameAt(snapshot, frame, angle, samples, noCuts);
            var reference = ScalarAverage(snapshot, frame, angle, samples);
            for (int i = 0; i < reference.Length; i++)
                Assert.True(Math.Abs(reference[i] - blurred.Pixels[i]) <= 1,
                    $"Frame {frame} at {angle}° with {samples} samples: byte {i} is {blurred.Pixels[i]}, the scalar average is {reference[i]}.");
        }
    }

    [Fact]
    public void CutProtectionKeepsEverySampleInsideItsShot()
    {
        var snapshot = TwoShotScene().Snapshot;
        var unprotected = ShutterMotionBlurRenderer.RenderFrameAt(snapshot, 9.9, 180, 5, new HashSet<int>());
        var derived = ShutterMotionBlurRenderer.RenderFrameAt(snapshot, 9.9, 180, 5);
        var explicitCuts = ShutterMotionBlurRenderer.RenderFrameAt(snapshot, 9.9, 180, 5, new HashSet<int> { 10 });
        Assert.True(HasBlue(unprotected), "Without cut protection the window must reach the next shot, or the test proves nothing.");
        Assert.False(HasBlue(derived), "The automatically derived cut set must not blend the next shot in.");
        Assert.False(HasBlue(explicitCuts), "An explicit cut set must not blend the next shot in.");
        // Clamped inside a static shot every sample is the same frame, so the result is exact.
        Assert.Equal(Composite(snapshot, 9.9).Pixels, derived.Pixels);
        Assert.Equal(Composite(snapshot, 9.9).Pixels, explicitCuts.Pixels);
        // A cut in the middle of the window collapses the trailing half onto the cut frame itself.
        var onTheCut = ShutterMotionBlurRenderer.RenderFrameAt(snapshot, 10.05, 360, 5);
        Assert.False(HasRed(onTheCut), "The first frame of the new shot must not pick up the previous shot.");
        Assert.Equal(unprotected.Pixels.Length, derived.Pixels.Length);

        static bool HasBlue(Surface surface) => Any(surface, (red, blue) => blue > 0);
        static bool HasRed(Surface surface) => Any(surface, (red, blue) => red > 0);
        static bool Any(Surface surface, Func<int, int, bool> predicate)
        {
            for (int index = 0; index < surface.Pixels.Length; index += 4)
                if (predicate(surface.Pixels[index], surface.Pixels[index + 2])) return true;
            return false;
        }
    }

    [Fact]
    public void PooledSumsRoundExactlyForEverySampleCount()
    {
        // A length with a partial vector: the scalar tail has to pack and unpack like the body.
        int byteCount = 4096 + 4 * 37;
        var random = new Random(19);
        var frames = new byte[16][];
        for (int index = 0; index < frames.Length; index++) { frames[index] = new byte[byteCount]; random.NextBytes(frames[index]); }
        uint[] pooled = ArrayPool<uint>.Shared.Rent(byteCount / 2);
        try
        {
            var sums = pooled.AsSpan(0, byteCount / 2);
            var output = new byte[byteCount];
            for (int samples = 1; samples <= 16; samples++)
            {
                ShutterMotionBlurRenderer.LoadFirstSample(frames[0], sums);
                var reference = new int[byteCount];
                for (int i = 0; i < byteCount; i++) reference[i] = frames[0][i];
                for (int s = 1; s < samples; s++)
                {
                    ShutterMotionBlurRenderer.AddSample(frames[s], sums);
                    for (int i = 0; i < byteCount; i++) reference[i] += frames[s][i];
                }
                ShutterMotionBlurRenderer.Normalize(sums, output, samples);
                for (int i = 0; i < byteCount; i++)
                    Assert.Equal((byte)Math.Min(255, (reference[i] + samples / 2) / samples), output[i]);
            }
        }
        finally { ArrayPool<uint>.Shared.Return(pooled); }
    }

    [Fact]
    public void RenderingTheSameFrameTwiceReusesThePoolWithoutStaleBytes()
    {
        var snapshot = MovingScene(96, 64).Snapshot;
        var first = ShutterMotionBlurRenderer.RenderFrameAt(snapshot, 12.4, 180, 5);
        // A different frame forces the pool to hand back the same dirty rent on the next call.
        _ = ShutterMotionBlurRenderer.RenderFrameAt(snapshot, 40.7, 270, 4);
        var again = ShutterMotionBlurRenderer.RenderFrameAt(snapshot, 12.4, 180, 5);
        Assert.Equal(first.Pixels, again.Pixels);
    }

    [Fact]
    public void SimdAverageBeatsTheScalarReference()
    {
        int width = 1280, height = 720, byteCount = width * height * 4, samples = 5;
        var random = new Random(7);
        var frames = new byte[samples][];
        for (int index = 0; index < samples; index++) { frames[index] = new byte[byteCount]; random.NextBytes(frames[index]); }
        var average = new byte[byteCount];

        double Scalar()
        {
            var watch = Stopwatch.StartNew();
            uint[] sums = new uint[byteCount];
            for (int s = 0; s < samples; s++)
            {
                var source = frames[s];
                for (int i = 0; i < byteCount; i++) sums[i] += source[i];
            }
            uint round = (uint)(samples / 2), divisor = (uint)samples;
            for (int i = 0; i < byteCount; i++) average[i] = (byte)Math.Min(255u, (sums[i] + round) / divisor);
            watch.Stop();
            return watch.Elapsed.TotalMilliseconds;
        }

        void PooledInto()
        {
            uint[] sums = ArrayPool<uint>.Shared.Rent(byteCount / 2);
            try
            {
                var span = sums.AsSpan(0, byteCount / 2);
                ShutterMotionBlurRenderer.LoadFirstSample(frames[0], span);
                for (int s = 1; s < samples; s++) ShutterMotionBlurRenderer.AddSample(frames[s], span);
                ShutterMotionBlurRenderer.Normalize(span, average, samples);
            }
            finally { ArrayPool<uint>.Shared.Return(sums); }
        }

        double Pooled()
        {
            var watch = Stopwatch.StartNew();
            PooledInto();
            watch.Stop();
            return watch.Elapsed.TotalMilliseconds;
        }

        // Warm both paths, then take medians: one GC in a sample must not decide the result.
        for (int i = 0; i < 2; i++) { Scalar(); Pooled(); }
        var scalarTimings = new double[7];
        var pooledTimings = new double[7];
        for (int i = 0; i < scalarTimings.Length; i++) { scalarTimings[i] = Scalar(); pooledTimings[i] = Pooled(); }
        Array.Sort(scalarTimings);
        Array.Sort(pooledTimings);
        double scalarMedian = scalarTimings[scalarTimings.Length / 2];
        double pooledMedian = pooledTimings[pooledTimings.Length / 2];

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 3; i++) PooledInto();
        long allocated = (GC.GetAllocatedBytesForCurrentThread() - before) / 3;
        output.WriteLine($"5-sample 1280x720 average: scalar {scalarMedian:F2} ms (allocates {byteCount * 4L:N0} B/frame), " +
            $"pooled SIMD {pooledMedian:F2} ms ({allocated} B/frame) -> {scalarMedian / pooledMedian:F2}x");

        var doc = MovingScene(320, 180);
        var snapshot = doc.Snapshot;
        _ = ShutterMotionBlurRenderer.RenderFrameAt(snapshot, 12.4, 180, 5);
        var frameTimings = new double[5];
        for (int i = 0; i < frameTimings.Length; i++)
        {
            var watch = Stopwatch.StartNew();
            _ = ShutterMotionBlurRenderer.RenderFrameAt(snapshot, 12.4 + i * .1, 180, 5);
            watch.Stop(); frameTimings[i] = watch.Elapsed.TotalMilliseconds;
        }
        Array.Sort(frameTimings);
        output.WriteLine($"320x180 motion-blurred frame (5 composites): {frameTimings[frameTimings.Length / 2]:F2} ms median");

        Assert.True(pooledMedian < scalarMedian,
            $"The pooled SIMD average took {pooledMedian:F2} ms against {scalarMedian:F2} ms scalar.");
        // The scalar path allocates a fresh uint per byte every frame; the pooled one only ever pays
        // for pool bookkeeping, so even a trimmed bucket stays far below one accumulation buffer.
        Assert.True(allocated < byteCount / 2,
            $"The pooled average allocated {allocated} bytes per frame; only the buffer rent may allocate.");
    }
}
