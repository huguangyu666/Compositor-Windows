using Compositor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Compositor.App;

public sealed partial class MainWindow
{
    /// <summary>
    /// The "Audio Beat Sync (WAV)…" entry: pick a track, dial in the punch, then let
    /// <see cref="AudioBeatSyncLibrary"/> key an impact on the selected layer at every detected hit
    /// and answer with the hit count and tempo in the status bar. The whole pass is one undo step.
    /// </summary>
    private async void ApplyAudioBeatSyncWav()
    {
        StopTimelinePlayback();
        if (!CanApplyMotionEffect || document is not { } owner || SelectedLayer is not { } target) return;
        try
        {
            // A picker and a sheet both leave the window live, so every wait re-checks that this is
            // still the same window, document and layer before another step touches the document.
            bool Current() => !windowClosed && ReferenceEquals(document, owner) && SelectedLayer?.Id == target.Id;

            var picker = new Windows.Storage.Pickers.FileOpenPicker();
            picker.FileTypeFilter.Add(".wav");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            if (await picker.PickSingleFileAsync() is not { } file || !Current()) return;

            var sheet = new BeatSyncSheet(file.Name) { XamlRoot = Content.XamlRoot };
            if (await ShowProjectDialogAsync(sheet) != ContentDialogResult.Primary || !Current()) return;

            int fps = owner.Snapshot.Manifest.Timeline?.FramesPerSecond ?? (int)AudioBeatSyncLibrary.DefaultFps;
            // Read the three answers on the UI thread: a NumberBox is a XAML object, so the analysis
            // below gets plain values while it runs on the pool.
            string wavPath = file.Path;
            double sensitivity = sheet.Sensitivity, punchScale = sheet.PunchScale;
            bool flashStrongBeats = sheet.FlashStrongBeats;
            // A full track is seconds of decoding and envelope work, so the analysis stays off the UI
            // thread. The library is pure, and a missing or malformed file answers with an empty list.
            var beats = await Task.Run(() => AudioBeatSyncLibrary.DetectBeats(wavPath, fps, sensitivity,
                AudioBeatSyncLibrary.DefaultMinIntervalSeconds));
            if (!Current()) return;
            if (beats.Count == 0) { SetStatus(Loc.T("ME_BeatSyncNoBeats")); return; }

            if (!AudioBeatSyncLibrary.ApplyBeatSyncedPunches(owner, target.Id, beats, punchScale, flashStrongBeats))
            { SetStatus(Loc.T("ME_Refused")); return; }

            // The ruler already draws detected hits, so publish the same markers: the ticks and the
            // punches then share the frames the person scrubs through.
            SetTimelineBeatMarkers(beats
                .Select(beat => new AudioBeatDetector.BeatMarker(beat.Frame, beat.TimeSeconds, beat.Strength, beat.IsStrongBeat))
                .ToList());
            ShowTimeline(true); timelinePreview.IsChecked = true; SeekTimeline(timelineFrame); RefreshAll();
            SetStatus(BeatSyncTempo(beats) is { } bpm
                ? Loc.F("ME_BeatSyncApplied", beats.Count, bpm)
                : Loc.F("ME_BeatSyncAppliedNoTempo", beats.Count));
        }
        catch (Exception error)
        {
            if (!windowClosed) Report(Loc.T("ME_BeatSyncFailed"), error);
        }
    }

    /// <summary>
    /// Tempo for the status line: the median gap between consecutive hits, doubled or halved into
    /// the 60–200 BPM band an edit actually runs at. Null when a single hit landed and no interval
    /// exists to measure.
    /// </summary>
    private static double? BeatSyncTempo(IReadOnlyList<AudioBeatSyncLibrary.BeatMarker> beats)
    {
        if (beats.Count < 2) return null;
        var gaps = new List<double>(beats.Count - 1);
        for (int index = 1; index < beats.Count; index++)
        {
            double gap = beats[index].TimeSeconds - beats[index - 1].TimeSeconds;
            if (gap > .05) gaps.Add(gap);
        }
        if (gaps.Count == 0) return null;
        gaps.Sort();
        double median = gaps.Count % 2 == 1
            ? gaps[gaps.Count / 2]
            : (gaps[gaps.Count / 2 - 1] + gaps[gaps.Count / 2]) / 2;
        if (!(median > 0)) return null;
        double bpm = 60.0 / median;
        while (bpm < 60) bpm *= 2;
        while (bpm > 200) bpm /= 2;
        return bpm;
    }

    /// <summary>
    /// The three knobs the manual beat sync pass takes. It stays a plain <see cref="ContentDialog"/>:
    /// nothing previews live, so the pass either commits as one undo step or leaves the document alone.
    /// </summary>
    private sealed class BeatSyncSheet : ContentDialog
    {
        private readonly NumberBox sensitivity, punch;
        private readonly CheckBox flash;

        public BeatSyncSheet(string fileName)
        {
            Title = Loc.T("ME_BeatSyncTitle");
            PrimaryButtonText = Loc.T("ME_BeatSyncApply");
            CloseButtonText = Loc.T("T_Dlg_Cancel");
            DefaultButton = ContentDialogButton.Primary;

            sensitivity = Number("ME_BeatSyncSensitivity", "BeatSyncSensitivity", AudioBeatSyncLibrary.DefaultSensitivity,
                AudioBeatSyncLibrary.MinSensitivity, AudioBeatSyncLibrary.MaxSensitivity, .05);
            punch = Number("ME_BeatSyncPunch", "BeatSyncPunchScale", 1.08, 1.0, 2.0, .01);
            flash = new CheckBox { Content = Loc.T("ME_BeatSyncFlash"), IsChecked = true, Name = "BeatSyncFlash" };
            AutomationProperties.SetAutomationId(flash, flash.Name);

            var body = new StackPanel { Width = 440, Spacing = 10 };
            body.Children.Add(new TextBlock { Text = Loc.T("ME_BeatSyncIntro"), TextWrapping = TextWrapping.Wrap });
            body.Children.Add(new TextBlock
            {
                Text = Loc.F("ME_BeatSyncFile", fileName), FontSize = 12, Opacity = .8,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            body.Children.Add(sensitivity); body.Children.Add(punch); body.Children.Add(flash);
            body.Children.Add(new TextBlock
            {
                Text = Loc.T("ME_BeatSyncHint"), FontSize = 11, Opacity = .65, TextWrapping = TextWrapping.Wrap,
            });
            Content = body;
        }

        /// <summary>A cleared NumberBox reports NaN, so each knob falls back to the library's default.</summary>
        public double Sensitivity => double.IsFinite(sensitivity.Value) ? sensitivity.Value : AudioBeatSyncLibrary.DefaultSensitivity;

        /// <summary>Peak zoom at each hit; the library clamps anything outside 1.0–4.0 itself.</summary>
        public double PunchScale => double.IsFinite(punch.Value) ? punch.Value : 1.08;

        public bool FlashStrongBeats => flash.IsChecked == true;

        private static NumberBox Number(string key, string name, double value, double minimum, double maximum, double step)
        {
            var field = new NumberBox
            {
                Name = name, Header = Loc.T(key), Value = value, Minimum = minimum, Maximum = maximum,
                SmallChange = step, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
            };
            AutomationProperties.SetAutomationId(field, name);
            return field;
        }
    }
}
