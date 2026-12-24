using System.Buffers;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Compositor.Core;

/// <summary>
/// True After Effects-style shutter-angle temporal motion blur renderer.
/// Evaluates the timeline across <paramref name="samples"/> sub-frames spanning
/// <c>[frame - shutter/2, frame + shutter/2]</c> (clamped strictly inside the host frame's cut
/// window so motion blur never bleeds across hard cuts!) and averages premultiplied RGBA8 pixels.
///
/// The average runs through one pooled sum buffer and SIMD lanes: a 5-sample 1080p frame reuses a
/// 16 MB rent instead of allocating 33 MB per call, and every byte of an RGBA group is summed and
/// divided in parallel.
/// </summary>
public static class ShutterMotionBlurRenderer
{
    /// <summary>Upper bound on sub-frame samples; more samples only add cost.</summary>
    internal const int MaxSamples = 16;

    /// <summary>The even bytes of an RGBA group (red and blue) inside one 32-bit word.</summary>
    private const uint EvenBytes = 0x00FF00FFu;

    /// <summary>
    /// How far short of a cut a clamped sample stops. <see cref="AnimationEvaluator.EvaluateAt"/>
    /// snaps a sub-frame time to its host frame with a 1e-6 bias, so a sample has to sit clearly
    /// below the cut to be assigned to the shot that is ending.
    /// </summary>
    private const double CutMargin = 1e-4;

    private static readonly Vector<uint> EvenByteLanes = new(EvenBytes);
    private static readonly Vector<uint> PairMask = new(0xFFFFu);
    private static readonly Vector<uint> ByteCeiling = new(255);

    public static Surface RenderFrame(
        ProjectSnapshot snapshot,
        int frame,
        double shutterAngleDeg = 180.0,
        int samples = 5,
        IReadOnlySet<int>? cutFrames = null)
        => RenderFrameAt(snapshot, (double)frame, shutterAngleDeg, samples, cutFrames);

    /// <summary>
    /// Renders the shutter average around a fractional frame. The shutter window never leaves the
    /// shot the frame belongs to: hard cuts are the clip in/out boundaries the timeline stores (the
    /// same set <see cref="VideoExportService.ResolveCutFrames"/> hands the exporter), a window that
    /// would straddle one is clamped to the shot, and a window that collapses onto the cut falls
    /// back to a single sample, so a blur never mixes two shots. Pass <paramref name="cutFrames"/>
    /// to supply an explicit set instead of reading it off the snapshot's tracks.
    /// </summary>
    public static Surface RenderFrameAt(
        ProjectSnapshot snapshot,
        double frame,
        double shutterAngleDeg = 180.0,
        int samples = 5,
        IReadOnlySet<int>? cutFrames = null)
    {
        int n = Math.Clamp(samples, 1, MaxSamples);
        double angle = double.IsFinite(shutterAngleDeg) ? Math.Clamp(shutterAngleDeg, 0, 360) : 180.0;
        if (n <= 1 || angle < 1.0 || snapshot.Manifest.Timeline is not { } timeline)
            return SingleFrame(snapshot, frame);

        double span = angle / 360.0;
        double half = span * 0.5;
        double maxFrame = Math.Max(0, timeline.DurationFrames - 1);
        ShotBounds(timeline, cutFrames, frame, out double shotStart, out double shotEnd);
        double windowStart = Math.Max(frame - half, shotStart);
        double windowEnd = double.IsFinite(shotEnd) ? Math.Min(frame + half, shotEnd - CutMargin) : frame + half;
        // The whole window sits on the cut: one sample cannot straddle the shot change.
        if (windowEnd - windowStart <= 1e-9) return SingleFrame(snapshot, frame);

        int width = snapshot.Manifest.Width;
        int height = snapshot.Manifest.Height;
        int byteCount = width * height * 4;
        int pairCount = byteCount / 2;
        uint[] pooled = ArrayPool<uint>.Shared.Rent(pairCount);
        byte[] output = new byte[byteCount];
        try
        {
            Span<uint> sums = pooled.AsSpan(0, pairCount);
            double previousTime = double.NaN;
            byte[]? previousSample = null;
            for (int s = 0; s < n; s++)
            {
                double time = SampleTime(windowStart, windowEnd, s, n, maxFrame);
                if (previousSample is not null && time == previousTime)
                {
                    // Samples clamped onto the same instant at a clip edge would re-render the very
                    // same frame: add the bytes already in hand instead of composing again.
                    AddSample(previousSample.AsSpan(0, byteCount), sums);
                    continue;
                }
                previousSample = new CanvasCompositor(AnimationEvaluator.EvaluateAt(snapshot, time)).Render().Pixels;
                previousTime = time;
                if (s == 0) LoadFirstSample(previousSample.AsSpan(0, byteCount), sums);
                else AddSample(previousSample.AsSpan(0, byteCount), sums);
            }
            Normalize(sums, output, n);
        }
        finally { ArrayPool<uint>.Shared.Return(pooled); }
        return new Surface(width, height, output, width * 4);
    }

    private static Surface SingleFrame(ProjectSnapshot snapshot, double frame) =>
        new CanvasCompositor(AnimationEvaluator.EvaluateAt(snapshot, frame)).Render();

    /// <summary>The sub-frame time a shutter sample evaluates at, spread evenly across the window.</summary>
    internal static double SampleTime(double windowStart, double windowEnd, int index, int samples, double maxFrame)
    {
        double amount = samples <= 1 ? 0.5 : index / (double)(samples - 1);
        return Math.Clamp(windowStart + (windowEnd - windowStart) * amount, 0, maxFrame);
    }

    /// <summary>
    /// The shot around <paramref name="frame"/>: hard cuts are shot starts, so a shot runs from the
    /// last cut at or before the frame up to the next cut, exclusive. Without an explicit set the
    /// cuts come straight off the tracks' clip boundaries, which is what the exporter resolves, so
    /// nothing has to allocate one per frame.
    /// </summary>
    private static void ShotBounds(ProjectTimeline timeline, IReadOnlySet<int>? cuts, double frame,
        out double start, out double end)
    {
        double low = 0, high = double.PositiveInfinity;
        if (cuts is not null)
        {
            foreach (int cut in cuts)
            {
                if (cut <= frame) low = Math.Max(low, cut);
                else high = Math.Min(high, cut);
            }
        }
        else
        {
            foreach (var track in timeline.Tracks)
            {
                int inFrame = track.InFrame, outFrame = track.OutFrame;
                if (inFrame <= frame) low = Math.Max(low, inFrame); else high = Math.Min(high, inFrame);
                if (outFrame <= frame) low = Math.Max(low, outFrame); else high = Math.Min(high, outFrame);
            }
        }
        start = low;
        end = high;
    }

    // Sums pack two bytes per 32-bit lane: bits 0-15 hold the even byte of an RGBA group (red and
    // blue), bits 16-31 the odd byte (green and alpha). Sixteen samples top out at 4080 per 16-bit
    // field, so a field can never carry into its neighbor and one lane covers a whole pair.

    /// <summary>
    /// Seeds the sums from the first sample. Writing them beats clearing the rent: the whole buffer
    /// is overwritten anyway, which is one pass saved per frame.
    /// </summary>
    internal static void LoadFirstSample(ReadOnlySpan<byte> source, Span<uint> sums)
    {
        ReadOnlySpan<uint> words = MemoryMarshal.Cast<byte, uint>(source);
        int groups = words.Length, lanes = Vector<uint>.Count, index = 0;
        for (; index + lanes <= groups; index += lanes)
        {
            Vector<uint> word = new(words.Slice(index, lanes));
            (word & EvenByteLanes).CopyTo(sums.Slice(index, lanes));
            (Vector.ShiftRightLogical(word, 8) & EvenByteLanes).CopyTo(sums.Slice(groups + index, lanes));
        }
        for (; index < groups; index++)
        {
            uint word = words[index];
            sums[index] = word & EvenBytes;
            sums[groups + index] = (word >> 8) & EvenBytes;
        }
    }

    /// <summary>Adds one rendered sample into the packed sums, a whole vector of RGBA groups at a time.</summary>
    internal static void AddSample(ReadOnlySpan<byte> source, Span<uint> sums)
    {
        ReadOnlySpan<uint> words = MemoryMarshal.Cast<byte, uint>(source);
        int groups = words.Length, lanes = Vector<uint>.Count, index = 0;
        for (; index + lanes <= groups; index += lanes)
        {
            Vector<uint> word = new(words.Slice(index, lanes));
            Vector<uint> odd = Vector.ShiftRightLogical(word, 8) & EvenByteLanes;
            (new Vector<uint>(sums.Slice(index, lanes)) + (word & EvenByteLanes)).CopyTo(sums.Slice(index, lanes));
            (new Vector<uint>(sums.Slice(groups + index, lanes)) + odd).CopyTo(sums.Slice(groups + index, lanes));
        }
        for (; index < groups; index++)
        {
            uint word = words[index];
            sums[index] += word & EvenBytes;
            sums[groups + index] += (word >> 8) & EvenBytes;
        }
    }

    /// <summary>
    /// Rounds the packed byte sums by the sample count and writes RGBA8. Dividing by a constant is a
    /// multiply-shift with a 16-bit reciprocal: <c>ceil(65536 / n)</c> is exact for every sum of at
    /// most sixteen bytes (its remainder can never reach the next whole unit) and keeps each 32-bit
    /// product in range.
    /// </summary>
    internal static void Normalize(ReadOnlySpan<uint> sums, Span<byte> destination, int samples)
    {
        int n = Math.Clamp(samples, 1, MaxSamples);
        Span<uint> words = MemoryMarshal.Cast<byte, uint>(destination);
        int groups = words.Length, lanes = Vector<uint>.Count, index = 0;
        // The rounding term has to land in both 16-bit fields, so it is duplicated into a lane.
        uint round = (uint)(n / 2) * 0x00010001u, reciprocal = (65536u + (uint)n - 1) / (uint)n;
        var roundLanes = new Vector<uint>(round);
        var reciprocalLanes = new Vector<uint>(reciprocal);
        for (; index + lanes <= groups; index += lanes)
        {
            Vector<uint> even = new Vector<uint>(sums.Slice(index, lanes)) + roundLanes;
            Vector<uint> odd = new Vector<uint>(sums.Slice(groups + index, lanes)) + roundLanes;
            (Scale(even & PairMask, reciprocalLanes)
                | Vector.ShiftLeft(Scale(odd & PairMask, reciprocalLanes), 8)
                | Vector.ShiftLeft(Scale(Vector.ShiftRightLogical(even, 16), reciprocalLanes), 16)
                | Vector.ShiftLeft(Scale(Vector.ShiftRightLogical(odd, 16), reciprocalLanes), 24))
                .CopyTo(words.Slice(index, lanes));
        }
        for (; index < groups; index++)
        {
            uint even = sums[index] + round, odd = sums[groups + index] + round;
            words[index] = Scale(even & 0xFFFFu, reciprocal)
                | (Scale(odd & 0xFFFFu, reciprocal) << 8)
                | (Scale(even >> 16, reciprocal) << 16)
                | (Scale(odd >> 16, reciprocal) << 24);
        }
    }

    private static Vector<uint> Scale(Vector<uint> sum, Vector<uint> multiplier) =>
        Vector.Min(Vector.ShiftRightLogical(Vector.Multiply(sum, multiplier), 16), ByteCeiling);

    private static uint Scale(uint sum, uint multiplier) => Math.Min(255u, (sum * multiplier) >> 16);
}
