using Compositor.Core;
using System.Diagnostics;
using System.Text.Json;

if (args.Length != 2) throw new ArgumentException("Pass the baseline commit and required ratio.");
BrushBench.Run(args[0], double.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture));
static class BrushBench
{
    internal static void Run(string baselineCommit, double maximumRatio)
    {
        var results = new List<object>();
        bool passed = true;
        foreach (double sigma in new[] { 3.0, 10, 50 })
        {
            const int side = 1024, width = 25;
            var random = new Random(7301);
            var source = new Surface(side, side, new byte[(side * 4 + 12) * side], side * 4 + 12);
            random.NextBytes(source.Pixels);
            var original = new LegacyGaussianBlurSample(source, sigma);
            var current = new GaussianBlurSample(source, sigma);
            var regions = new[] { new RectI(100, 100, width, width), new(400, 400, width, width), new(0, 0, width, width), new(side - width, side - width, width, width) };
            foreach (var region in regions)
            {
                var old = original.Render(region);
                var next = current.Render(region);
                if (!old.Pixels.AsSpan().SequenceEqual(next.Pixels)) throw new Exception("Sample bytes changed.");
            }
            // Edge windows have smaller dimensions. Restore both interior capacities before counting
            // moving-window allocations, so the first sample is not a resize after the edge check.
            original.Render(regions[0]); current.Render(regions[0]);
            var oldTimes = new double[9]; var newTimes = new double[9];
            var oldBytes = new long[9]; var newBytes = new long[9];
            for (int round = 0; round < 9; round++)
            {
                if (round % 2 == 0) { Old(round); Current(round); } else { Current(round); Old(round); }
            }
            void Old(int round)
            {
                long before = GC.GetAllocatedBytesForCurrentThread(); long started = Stopwatch.GetTimestamp();
                for (int i = 0; i < 24; i++) original.Render(regions[i % 2]);
                oldTimes[round] = Stopwatch.GetElapsedTime(started).TotalMilliseconds / 24;
                oldBytes[round] = GC.GetAllocatedBytesForCurrentThread() - before;
            }
            void Current(int round)
            {
                long before = GC.GetAllocatedBytesForCurrentThread(); long started = Stopwatch.GetTimestamp();
                for (int i = 0; i < 24; i++) current.Render(regions[i % 2]);
                newTimes[round] = Stopwatch.GetElapsedTime(started).TotalMilliseconds / 24;
                newBytes[round] = GC.GetAllocatedBytesForCurrentThread() - before;
            }
            Array.Sort(oldTimes); Array.Sort(newTimes);
            double ratio = newTimes[4] / oldTimes[4];
            bool improved = ratio < maximumRatio;
            passed &= improved;
            results.Add(new { sigma, sourceSide = side, regionSide = width, callsPerSample = 24, rounds = 9,
                oldMedianMs = oldTimes[4], newMedianMs = newTimes[4], ratio, oldMaxMs = oldTimes[^1], newMaxMs = newTimes[^1],
                oldAllocatedBytes = oldBytes, newAllocatedBytes = newBytes, byteEqual = true, retainedBytes = current.RetainedBytes,
                requiredRatio = maximumRatio, improved });
        }
        Console.WriteLine(JsonSerializer.Serialize(new { baselineCommit, runtime = Environment.Version.ToString(), verdict = passed ? "passed" : "failed", results }, new JsonSerializerOptions { WriteIndented = true }));
        Environment.ExitCode = passed ? 0 : 1;
    }
}

