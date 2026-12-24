using System.Buffers.Binary;
using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// The native WAV beat detector and the beat-synced punch author: a synthetic 120 BPM click track
/// located to the frame at 30 and 60 fps, every supported PCM layout decoded through a real RIFF
/// header, adaptive-threshold and minimum-interval edges answered without a throw, and a document
/// edit whose keys, flash layer and manifest all pass the project validator before one undo
/// restores the exact starting project.
/// </summary>
public sealed class AudioBeatSyncLibraryTests
{
    private const int SampleRate = 44100;
    private const int Fps = 30;

    /// <summary>A 3 s track with a click every half second: straight 120 BPM from 0.5 s to 2.5 s.</summary>
    private static readonly (double At, double Amplitude)[] FourOnTheFloor =
    [
        (0.50, 0.80),
        (1.00, 0.80),
        (1.50, 0.80),
        (2.00, 0.80),
        (2.50, 0.80),
    ];

    [Fact]
    public void OneHundredTwentyBpmPulsesLandWithinOneFrameAtThirtyFps()
    {
        var markers = AudioBeatSyncLibrary.DetectBeatsFromPcm(PulseTrack(3.0, FourOnTheFloor), SampleRate, Fps);

        Assert.Equal(FourOnTheFloor.Length, markers.Count);
        for (int i = 0; i < markers.Count; i++)
        {
            int expected = (int)Math.Round(FourOnTheFloor[i].At * Fps);
            Assert.True(Math.Abs(markers[i].Frame - expected) <= 1,
                $"beat {i} at {FourOnTheFloor[i].At:0.###}s should be within one frame of {expected}, got {markers[i].Frame}");
            // The refined attack time still describes the same instant as the frame it belongs to.
            Assert.InRange(Math.Abs(markers[i].TimeSeconds - markers[i].Frame / (double)Fps), 0, 1.0 / Fps);
        }

        // One marker per hit, in order, with strength and accents normalized against the loudest.
        int[] frames = markers.Select(marker => marker.Frame).ToArray();
        Assert.Equal(frames.OrderBy(frame => frame).ToArray(), frames);
        Assert.Equal(frames.Length, frames.Distinct().Count());
        Assert.All(markers, marker => Assert.InRange(marker.Strength, 0.99, 1.0));
        Assert.All(markers, marker => Assert.True(marker.IsStrongBeat));
    }

    [Fact]
    public void SixtyFpsReportsTheSameHitsOnItsOwnFrameGrid()
    {
        float[] track = PulseTrack(2.0, [(0.30, 0.7), (1.10, 0.7)]);

        var at30 = AudioBeatSyncLibrary.DetectBeatsFromPcm(track, SampleRate, 30);
        var at60 = AudioBeatSyncLibrary.DetectBeatsFromPcm(track, SampleRate, 60);

        Assert.Equal(2, at30.Count);
        Assert.Equal(2, at60.Count);
        for (int i = 0; i < at30.Count; i++)
        {
            // The attack is a property of the audio, not of the requested rate.
            Assert.Equal(at30[i].TimeSeconds, at60[i].TimeSeconds, 3);
            Assert.True(Math.Abs(at30[i].Frame - at60[i].Frame / 2.0) <= 1);
        }
    }

    [Theory]
    [InlineData(16, 1)]
    [InlineData(24, 1)]
    [InlineData(32, 3)]
    [InlineData(32, 1)]
    [InlineData(8, 1)]
    public void EverySupportedWaveLayoutFindsTheSameHits(int bitsPerSample, int audioFormat)
    {
        float[] track = PulseTrack(2.0, [(0.30, 0.60), (1.10, 0.60)]);

        var markers = AudioBeatSyncLibrary.DetectBeatsFromWav(
            RiffWav(track, SampleRate, channels: 1, bitsPerSample, audioFormat), Fps);

        Assert.Equal(2, markers.Count);
        AssertWithinOneFrame(0.30, markers[0].Frame);
        AssertWithinOneFrame(1.10, markers[1].Frame);
    }

    [Fact]
    public void StereoWavIsDownmixedIntoTheSameHits()
    {
        float[] mono = PulseTrack(2.0, [(0.30, 0.60), (1.10, 0.60)]);

        var fromMono = AudioBeatSyncLibrary.DetectBeatsFromWav(RiffWav(mono, SampleRate, 1, 16), Fps);
        var fromStereo = AudioBeatSyncLibrary.DetectBeatsFromWav(RiffWav(Interleave(mono, 2), SampleRate, 2, 16), Fps);

        Assert.Equal(fromMono.Select(marker => marker.Frame), fromStereo.Select(marker => marker.Frame));
        Assert.Equal(2, fromStereo.Count);
    }

    [Fact]
    public void AccentedHitsAreStrongWhileGhostNotesStayOrdinary()
    {
        // A loud accent on the downbeat and a quiet ghost note between them.
        float[] track = PulseTrack(2.5, [(0.50, 0.90), (1.00, 0.35), (1.50, 0.90), (2.00, 0.35)]);

        var markers = AudioBeatSyncLibrary.DetectBeatsFromPcm(track, SampleRate, Fps);

        Assert.Equal(4, markers.Count);
        Assert.True(markers[0].IsStrongBeat);
        Assert.False(markers[1].IsStrongBeat);
        Assert.True(markers[2].IsStrongBeat);
        Assert.False(markers[3].IsStrongBeat);
        Assert.True(markers[0].Strength > markers[1].Strength);
        Assert.InRange(markers[0].Strength, 0, 1.0);
        Assert.InRange(markers[1].Strength, 0.2, AudioBeatSyncLibrary.StrongBeatCutoff);
    }

    [Fact]
    public void SensitivityIsClampedAndHigherValuesNeverAddBeats()
    {
        float[] track = PulseTrack(3.0, FourOnTheFloor);

        var permissive = AudioBeatSyncLibrary.DetectBeatsFromPcm(track, SampleRate, Fps, sensitivity: 0);
        var clampedLow = AudioBeatSyncLibrary.DetectBeatsFromPcm(track, SampleRate, Fps, sensitivity: 1.0);
        var fallback = AudioBeatSyncLibrary.DetectBeatsFromPcm(track, SampleRate, Fps, sensitivity: double.NaN);
        var defaulted = AudioBeatSyncLibrary.DetectBeatsFromPcm(track, SampleRate, Fps, sensitivity: 1.35);
        var picky = AudioBeatSyncLibrary.DetectBeatsFromPcm(track, SampleRate, Fps, sensitivity: 100);
        var clampedHigh = AudioBeatSyncLibrary.DetectBeatsFromPcm(track, SampleRate, Fps, sensitivity: 8.0);

        // Below the documented minimum the value clamps to the permissive end, not to "no beats".
        Assert.Equal(clampedLow.Select(marker => marker.Frame), permissive.Select(marker => marker.Frame));
        // A non-finite sensitivity falls back to the documented default.
        Assert.Equal(defaulted.Select(marker => marker.Frame), fallback.Select(marker => marker.Frame));
        // Above the maximum it clamps to the picky end and only ever removes beats.
        Assert.Equal(clampedHigh.Select(marker => marker.Frame), picky.Select(marker => marker.Frame));
        Assert.True(picky.Count <= permissive.Count);
        Assert.True(defaulted.Count <= permissive.Count);
    }

    [Fact]
    public void InvalidFrameRatesFallBackToThirtyFps()
    {
        float[] track = PulseTrack(2.0, [(0.30, 0.60), (1.10, 0.60)]);

        var defaulted = AudioBeatSyncLibrary.DetectBeatsFromPcm(track, SampleRate, 30);
        var zero = AudioBeatSyncLibrary.DetectBeatsFromPcm(track, SampleRate, 0);
        var negative = AudioBeatSyncLibrary.DetectBeatsFromPcm(track, SampleRate, -60);
        var notANumber = AudioBeatSyncLibrary.DetectBeatsFromPcm(track, SampleRate, double.NaN);

        Assert.NotEmpty(defaulted);
        Assert.Equal(defaulted.Select(marker => marker.Frame), zero.Select(marker => marker.Frame));
        Assert.Equal(defaulted.Select(marker => marker.Frame), negative.Select(marker => marker.Frame));
        Assert.Equal(defaulted.Select(marker => marker.Frame), notANumber.Select(marker => marker.Frame));
    }

    [Fact]
    public void MinimumIntervalKeepsTheStrongerOfTwoNearHits()
    {
        // Two hits 100 ms apart: inside the 250 ms default, outside a 50 ms interval.
        float[] track = PulseTrack(2.0, [(0.50, 0.35), (0.60, 0.85)]);

        var merged = AudioBeatSyncLibrary.DetectBeatsFromPcm(track, SampleRate, Fps);
        var single = Assert.Single(merged);
        Assert.Equal(18, single.Frame);
        Assert.True(single.IsStrongBeat);

        var split = AudioBeatSyncLibrary.DetectBeatsFromPcm(track, SampleRate, Fps, minIntervalSec: 0.05);
        Assert.Equal(2, split.Count);
        AssertWithinOneFrame(0.50, split[0].Frame);
        AssertWithinOneFrame(0.60, split[1].Frame);

        // Out-of-range intervals clamp instead of throwing: 0 s behaves like the shortest
        // documented interval, and a huge request behaves like the longest.
        var shortest = AudioBeatSyncLibrary.DetectBeatsFromPcm(track, SampleRate, Fps, minIntervalSec: 0);
        Assert.Equal(2, shortest.Count);
        Assert.Single(AudioBeatSyncLibrary.DetectBeatsFromPcm(track, SampleRate, Fps, minIntervalSec: 100));
        Assert.Single(AudioBeatSyncLibrary.DetectBeatsFromPcm(track, SampleRate, Fps, minIntervalSec: double.NaN));
    }

    [Fact]
    public void DetectBeatsReadsAFileAndAMissingPathIsAnEmptyAnswer()
    {
        // The test binary's own folder is always writable, unlike a machine temp folder that a
        // sandboxed test host may be denied.
        string directory = Path.Combine(AppContext.BaseDirectory, "beat-sync-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string path = Path.Combine(directory, "bgm.wav");
            File.WriteAllBytes(path, RiffWav(PulseTrack(2.0, [(0.30, 0.60), (1.10, 0.60)]), SampleRate, 1, 16));

            var markers = AudioBeatSyncLibrary.DetectBeats(path, Fps);
            Assert.Equal(2, markers.Count);
            AssertWithinOneFrame(0.30, markers[0].Frame);

            // A path that is not there is an ordinary empty answer for a background scan.
            Assert.Empty(AudioBeatSyncLibrary.DetectBeats(Path.Combine(directory, "missing.wav"), Fps));
            Assert.Empty(AudioBeatSyncLibrary.DetectBeats("", Fps));
            Assert.Empty(AudioBeatSyncLibrary.DetectBeats(directory, Fps));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void SilentAndSteadyTracksHaveNoBeats()
    {
        Assert.Empty(AudioBeatSyncLibrary.DetectBeatsFromPcm(new float[SampleRate * 2], SampleRate, Fps));

        // A constant level is loud but has no onset energy: the novelty curve reads zero.
        var steady = Enumerable.Repeat(0.35f, SampleRate * 2).ToArray();
        Assert.Empty(AudioBeatSyncLibrary.DetectBeatsFromPcm(steady, SampleRate, Fps));
    }

    [Fact]
    public void UndersizedOrUnsupportedAudioIsRejected()
    {
        Assert.Empty(AudioBeatSyncLibrary.DetectBeatsFromPcm([], SampleRate, Fps));
        Assert.Empty(AudioBeatSyncLibrary.DetectBeatsFromPcm(new float[32], SampleRate, Fps));
        Assert.Empty(AudioBeatSyncLibrary.DetectBeatsFromPcm(Enumerable.Repeat(0.5f, 4096).ToArray(), sampleRate: 1000));
        Assert.Empty(AudioBeatSyncLibrary.DetectBeatsFromWav(ReadOnlySpan<byte>.Empty, Fps));
        Assert.Empty(AudioBeatSyncLibrary.DetectBeatsFromWav(new byte[43], Fps));
    }

    [Fact]
    public void MalformedWavBytesAreRejected()
    {
        byte[] notAudio = System.Text.Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("NOT A WAV FILE ", 8)));
        Assert.Empty(AudioBeatSyncLibrary.DetectBeatsFromWav(notAudio, Fps));

        byte[] valid = RiffWav(PulseTrack(1.0, [(0.20, 0.60)]), SampleRate, 1, 16);

        // A data chunk header that promises more than the file carries.
        Assert.Empty(AudioBeatSyncLibrary.DetectBeatsFromWav(valid[..^512], Fps));

        // A negative chunk size.
        byte[] negative = (byte[])valid.Clone();
        BinaryPrimitives.WriteInt32LittleEndian(negative.AsSpan(DataChunkOffset(negative) + 4, 4), -1);
        Assert.Empty(AudioBeatSyncLibrary.DetectBeatsFromWav(negative, Fps));

        // An empty data chunk.
        Assert.Empty(AudioBeatSyncLibrary.DetectBeatsFromWav(RiffWav([], SampleRate, 1, 16), Fps));

        // A 12-bit sample width the reader does not support.
        byte[] narrow = (byte[])valid.Clone();
        BinaryPrimitives.WriteUInt16LittleEndian(narrow.AsSpan(34, 2), 12);
        Assert.Empty(AudioBeatSyncLibrary.DetectBeatsFromWav(narrow, Fps));
    }

    [Fact]
    public void RepeatedAnalysisIsIdentical()
    {
        float[] track = PulseTrack(3.0, FourOnTheFloor);

        var first = AudioBeatSyncLibrary.DetectBeatsFromPcm(track, SampleRate, Fps);
        var second = AudioBeatSyncLibrary.DetectBeatsFromPcm(track, SampleRate, Fps);

        Assert.Equal(first.Select(marker => marker.Frame), second.Select(marker => marker.Frame));
        Assert.Equal(first.Select(marker => marker.TimeSeconds), second.Select(marker => marker.TimeSeconds));
        Assert.Equal(first.Select(marker => marker.IsStrongBeat), second.Select(marker => marker.IsStrongBeat));
    }

    [Fact]
    public void ApplyWritesEaseOutPunchKeysAndOneUndoRestoresTheProject()
    {
        var scene = BeatScene(out var layerId);
        string before = ManifestJson.Serialize(scene.Snapshot.Manifest);
        Guid history = scene.CurrentHistoryId;
        var beats = new[]
        {
            new AudioBeatSyncLibrary.BeatMarker(30, 1.0, 1.0, true),
            new AudioBeatSyncLibrary.BeatMarker(45, 1.5, 0.45, false),
        };

        Assert.True(AudioBeatSyncLibrary.ApplyBeatSyncedPunches(scene, layerId, beats, punchScale: 1.1));

        var track = scene.Snapshot.Manifest.Timeline!.Tracks.Single(candidate => candidate.LayerId == layerId);
        // A resting key holds 1.0 until the hit, the hit frame holds the full punch, and the cubic
        // settle reaches exactly 1.0 again by frame 34.
        Assert.Equal(1.0, AnimationEvaluator.Sample(track.ScaleX, 29, 1), 9);
        Assert.Equal(1.1, AnimationEvaluator.Sample(track.ScaleX, 30, 1), 9);
        Assert.Equal(1.1, AnimationEvaluator.Sample(track.ScaleY, 30, 1), 9);
        Assert.Equal(1.0, AnimationEvaluator.Sample(track.ScaleX, 34, 1), 9);
        Assert.Equal(1.0, AnimationEvaluator.Sample(track.ScaleX, 35, 1), 9);
        Assert.Equal(1.0, AnimationEvaluator.Sample(track.ScaleX, 44, 1), 9);
        Assert.Equal(track.ScaleX.Select(key => key.Frame), track.ScaleX.Select(key => key.Frame).OrderBy(frame => frame));
        Assert.All(track.ScaleX, key => Assert.Equal("linear", key.Interpolation));

        // The second, ordinary beat snaps in the same way.
        Assert.Equal(1.1, AnimationEvaluator.Sample(track.ScaleX, 45, 1), 9);
        Assert.Equal(12, track.ScaleX.Count);

        // Only the accented beat receives a flash: two visible frames and a zero on the third.
        var flash = scene.Snapshot.Manifest.Layers.Single(layer => layer.Name == "BeatSyncRedFlash");
        Assert.Equal(0, flash.Opacity);
        Assert.Equal(96, flash.Transform.Size.Width);
        Assert.Equal(64, flash.Transform.Size.Height);
        var flashTrack = scene.Snapshot.Manifest.Timeline.Tracks.Single(candidate => candidate.LayerId == flash.Id);
        Assert.Equal(0, AnimationEvaluator.Sample(flashTrack.Opacity, 29, 0), 9);
        Assert.Equal(AudioBeatSyncLibrary.FlashPeakOpacity, AnimationEvaluator.Sample(flashTrack.Opacity, 30, 0), 9);
        Assert.Equal(AudioBeatSyncLibrary.FlashPeakOpacity * 0.5, AnimationEvaluator.Sample(flashTrack.Opacity, 31, 0), 9);
        Assert.Equal(0, AnimationEvaluator.Sample(flashTrack.Opacity, 32, 0), 9);
        Assert.Equal(0, AnimationEvaluator.Sample(flashTrack.Opacity, 33, 0), 9);

        ProjectValidator.Validate(scene.Snapshot.Manifest);
        Assert.Equal(layerId, scene.Snapshot.Manifest.ActiveLayerId!.Value);

        // The whole beat sync is one history step.
        Assert.NotEqual(history, scene.CurrentHistoryId);
        Assert.True(scene.Undo());
        Assert.Equal(history, scene.CurrentHistoryId);
        Assert.Equal(before, ManifestJson.Serialize(scene.Snapshot.Manifest));
    }

    [Fact]
    public void ApplyCanSkipTheFlashLayer()
    {
        var scene = BeatScene(out var layerId);
        int layers = scene.Snapshot.Manifest.Layers.Count;

        Assert.True(AudioBeatSyncLibrary.ApplyBeatSyncedPunches(scene, layerId, StrongBeat(30), addFlashOnStrongBeats: false));

        Assert.Equal(layers, scene.Snapshot.Manifest.Layers.Count);
        Assert.Single(scene.Snapshot.Manifest.Timeline!.Tracks);
        Assert.Equal(6, scene.Snapshot.Manifest.Timeline.Tracks[0].ScaleX.Count);
    }

    [Fact]
    public void ApplyReportsTheWritesItMade()
    {
        var scene = BeatScene(out var layerId);
        var beats = new[]
        {
            new AudioBeatSyncLibrary.BeatMarker(30, 1.0, 1.0, true),
            new AudioBeatSyncLibrary.BeatMarker(45, 1.5, 0.45, false),
        };

        var result = AudioBeatSyncLibrary.ApplyBeatSyncedPunchesDetailed(scene, layerId, beats);

        Assert.NotNull(result);
        Assert.Equal(2, result.BeatCount);
        Assert.Equal(1, result.StrongBeatCount);
        // Six frames (rest, hit, four settling) on two properties per beat, then the dark hold and
        // three flash keys for the accent.
        Assert.Equal(24 + 4, result.KeyframeCount);
        Assert.NotNull(result.FlashLayerId);
    }

    [Fact]
    public void ApplyExtendsTheTimelineToCoverTheLastBeat()
    {
        var scene = EditorDocument.Create(64, 48);
        Assert.True(scene.SetAnimationSettings(40, 30, true));
        var layerId = scene.Snapshot.Manifest.Layers[0].Id;

        Assert.True(AudioBeatSyncLibrary.ApplyBeatSyncedPunches(scene, layerId,
            [new AudioBeatSyncLibrary.BeatMarker(70, 70 / 30.0, 1.0, true)]));

        var timeline = scene.Snapshot.Manifest.Timeline!;
        Assert.True(timeline.DurationFrames >= 70 + AudioBeatSyncLibrary.DefaultPunchDecayFrames + 1);
        Assert.Equal(30, timeline.FramesPerSecond);
        var track = timeline.Tracks.Single(candidate => candidate.LayerId == layerId);
        Assert.Equal(1.08, AnimationEvaluator.Sample(track.ScaleX, 70, 1), 9);
        ProjectValidator.Validate(scene.Snapshot.Manifest);
    }

    [Fact]
    public void BeatsOutsideTheLayerClipAreSkipped()
    {
        var scene = EditorDocument.Create(64, 48);
        Assert.True(scene.SetAnimationSettings(240, 30, true));
        var layerId = scene.Snapshot.Manifest.Layers[0].Id;
        Assert.True(scene.SetAnimationClip(layerId, 30, 100));

        var result = AudioBeatSyncLibrary.ApplyBeatSyncedPunchesDetailed(scene, layerId,
        [
            new AudioBeatSyncLibrary.BeatMarker(10, 10 / 30.0, 1.0, true),
            new AudioBeatSyncLibrary.BeatMarker(60, 2.0, 1.0, true),
            new AudioBeatSyncLibrary.BeatMarker(150, 5.0, 1.0, true),
        ]);

        Assert.NotNull(result);
        Assert.Equal(1, result.BeatCount);
        var track = scene.Snapshot.Manifest.Timeline!.Tracks.Single(candidate => candidate.LayerId == layerId);
        Assert.Equal(30, track.InFrame);
        Assert.Equal(100, track.OutFrame);
        Assert.Equal(1.08, AnimationEvaluator.Sample(track.ScaleX, 60, 1), 9);
        Assert.Equal(1.0, AnimationEvaluator.Sample(track.ScaleX, 10, 1), 9);
        Assert.Equal(1.0, AnimationEvaluator.Sample(track.ScaleX, 150, 1), 9);
        // No key leaks outside the clip, not even the resting baseline of the accepted beat.
        Assert.DoesNotContain(track.ScaleX, key => key.Frame < track.InFrame || key.Frame >= track.OutFrame);
    }

    [Fact]
    public void ApplyRefusesGroupsLockedLayersAndEmptyBeatLists()
    {
        var scene = BeatScene(out var layerId);
        string before = ManifestJson.Serialize(scene.Snapshot.Manifest);

        Assert.False(AudioBeatSyncLibrary.ApplyBeatSyncedPunches(scene, layerId, []));
        Assert.Null(AudioBeatSyncLibrary.ApplyBeatSyncedPunchesDetailed(scene, layerId, []));
        Assert.Throws<ArgumentNullException>(() => AudioBeatSyncLibrary.ApplyBeatSyncedPunches(null!, layerId, StrongBeat(30)));
        Assert.False(AudioBeatSyncLibrary.ApplyBeatSyncedPunches(scene, Guid.NewGuid(), StrongBeat(30)));

        Assert.True(scene.SetLayerLocks(layerId, LayerLocks.Position));
        Assert.False(AudioBeatSyncLibrary.ApplyBeatSyncedPunches(scene, layerId, StrongBeat(30)));
        scene.SetLayerLocks(layerId, LayerLocks.None);

        var group = EditorDocument.Create(64, 48);
        var groupLayer = group.Snapshot.Manifest.Layers[0];
        groupLayer.IsGroup = true;
        groupLayer.ImageFile = null;
        Assert.False(AudioBeatSyncLibrary.ApplyBeatSyncedPunches(group, groupLayer.Id, StrongBeat(30)));

        // Nothing above changed the original project or consumed an undo step.
        Assert.Equal(before, ManifestJson.Serialize(scene.Snapshot.Manifest));
        Assert.Single(scene.Snapshot.Manifest.Layers);
    }

    [Fact]
    public void RealBenchmarkBgmIsDetectedWhenPresent()
    {
        if (FindBenchmarkWav() is not { } path) return;

        var markers = AudioBeatSyncLibrary.DetectBeats(path, Fps);

        Assert.NotEmpty(markers);
        Assert.True(markers.Count > 8, $"a real BGM should expose more than 8 beats, got {markers.Count}");
        int[] frames = markers.Select(marker => marker.Frame).ToArray();
        Assert.Equal(frames.OrderBy(frame => frame).ToArray(), frames);
        Assert.Equal(frames.Length, frames.Distinct().Count());
        Assert.All(markers, marker => Assert.InRange(marker.Strength, 0, 1));
        Assert.All(markers, marker => Assert.True(marker.TimeSeconds > 0));
    }

    // ---- document fixtures ----

    private static EditorDocument BeatScene(out Guid layerId)
    {
        var scene = EditorDocument.Create(96, 64);
        Assert.True(scene.SetAnimationSettings(240, 30, true));
        layerId = scene.Snapshot.Manifest.Layers[0].Id;
        return scene;
    }

    private static AudioBeatSyncLibrary.BeatMarker[] StrongBeat(int frame) =>
        [new AudioBeatSyncLibrary.BeatMarker(frame, frame / 30.0, 1.0, true)];

    /// <summary>Walks up from the test binaries to the repository's benchmark audio, if it exists.</summary>
    private static string? FindBenchmarkWav()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        for (int depth = 0; directory is not null && depth < 12; depth++, directory = directory.Parent)
        {
            string candidate = Path.Combine(directory.FullName, "artifacts", "bench_v6_decon", "bgm.wav");
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    // ---- synthetic audio ----

    /// <summary>
    /// A click track: short decaying 180 Hz bursts at the requested times, so every hit is a sharp
    /// positive energy step and the space between hits stays silent.
    /// </summary>
    private static float[] PulseTrack(double seconds, params (double At, double Amplitude)[] hits)
    {
        var track = new float[(int)Math.Round(seconds * SampleRate)];
        int burst = (int)(0.06 * SampleRate);
        foreach (var (at, amplitude) in hits)
        {
            int start = (int)(at * SampleRate);
            for (int i = 0; i < burst && start + i < track.Length; i++)
            {
                double time = i / (double)SampleRate;
                double envelope = Math.Exp(-time / 0.02);
                track[start + i] += (float)(amplitude * envelope * Math.Sin(2 * Math.PI * 180 * time));
            }
        }
        return track;
    }

    private static float[] Interleave(ReadOnlySpan<float> mono, int channels)
    {
        var interleaved = new float[mono.Length * channels];
        for (int i = 0; i < mono.Length; i++)
        {
            for (int channel = 0; channel < channels; channel++) interleaved[i * channels + channel] = mono[i];
        }
        return interleaved;
    }

    private static void AssertWithinOneFrame(double seconds, int frame, int fps = Fps)
    {
        int expected = (int)Math.Round(seconds * fps);
        Assert.True(Math.Abs(frame - expected) <= 1,
            $"expected the hit at {seconds:0.###}s within one frame of {expected} at {fps} fps, got {frame}");
    }

    // ---- RIFF writer ----

    /// <summary>A canonical little-endian RIFF/WAVE file with the PCM or IEEE-float tag.</summary>
    private static byte[] RiffWav(ReadOnlySpan<float> samples, int sampleRate, int channels, int bitsPerSample,
        int audioFormat = 1)
    {
        byte[] data = EncodePcm(samples, bitsPerSample, audioFormat);
        var wav = new byte[44 + data.Length];
        var span = wav.AsSpan();

        WriteAscii(wav, 0, "RIFF");
        BinaryPrimitives.WriteInt32LittleEndian(span[4..], wav.Length - 8);
        WriteAscii(wav, 8, "WAVE");
        WriteAscii(wav, 12, "fmt ");
        BinaryPrimitives.WriteInt32LittleEndian(span[16..], 16);
        int blockAlign = channels * (bitsPerSample / 8);
        BinaryPrimitives.WriteInt16LittleEndian(span[20..], (short)audioFormat);
        BinaryPrimitives.WriteInt16LittleEndian(span[22..], (short)channels);
        BinaryPrimitives.WriteInt32LittleEndian(span[24..], sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(span[28..], sampleRate * blockAlign);
        BinaryPrimitives.WriteInt16LittleEndian(span[32..], (short)blockAlign);
        BinaryPrimitives.WriteInt16LittleEndian(span[34..], (short)bitsPerSample);
        WriteAscii(wav, 36, "data");
        BinaryPrimitives.WriteInt32LittleEndian(span[40..], data.Length);
        data.CopyTo(span[44..]);
        return wav;
    }

    private static byte[] EncodePcm(ReadOnlySpan<float> samples, int bitsPerSample, int audioFormat)
    {
        int bytesPerSample = bitsPerSample / 8;
        var payload = new byte[samples.Length * bytesPerSample];
        for (int i = 0; i < samples.Length; i++)
        {
            int offset = i * bytesPerSample;
            float value = samples[i];
            if (audioFormat == 3 && bitsPerSample == 32)
            {
                BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(offset, 4), BitConverter.SingleToInt32Bits(value));
            }
            else if (bitsPerSample == 16)
            {
                BinaryPrimitives.WriteInt16LittleEndian(payload.AsSpan(offset, 2),
                    (short)Math.Clamp((int)Math.Round(value * 32767), short.MinValue, short.MaxValue));
            }
            else if (bitsPerSample == 24)
            {
                int sample = Math.Clamp((int)Math.Round(value * 8388607), -8388608, 8388607);
                payload[offset] = (byte)sample;
                payload[offset + 1] = (byte)(sample >> 8);
                payload[offset + 2] = (byte)(sample >> 16);
            }
            else if (bitsPerSample == 32)
            {
                BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(offset, 4),
                    (int)Math.Clamp((long)Math.Round(value * 2147483647.0), int.MinValue, int.MaxValue));
            }
            else if (bitsPerSample == 8)
            {
                // 8-bit WAV is unsigned, centered on 128.
                payload[offset] = (byte)Math.Clamp((int)Math.Round(value * 127) + 128, 0, 255);
            }
            else
            {
                throw new ArgumentOutOfRangeException(nameof(bitsPerSample), bitsPerSample,
                    "The fixture writer supports 8, 16, 24 and 32-bit samples.");
            }
        }
        return payload;
    }

    private static int DataChunkOffset(byte[] wav)
    {
        int position = 12;
        while (position + 8 <= wav.Length)
        {
            if (wav[position] == (byte)'d' && wav[position + 1] == (byte)'a' && wav[position + 2] == (byte)'t' && wav[position + 3] == (byte)'a')
                return position;
            int size = BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(position + 4, 4));
            if (size < 0) break;
            position += 8 + size + (size & 1);
        }
        throw new InvalidOperationException("The fixture has no data chunk.");
    }

    private static void WriteAscii(byte[] target, int offset, string text)
    {
        for (int i = 0; i < text.Length; i++) target[offset + i] = (byte)text[i];
    }
}
