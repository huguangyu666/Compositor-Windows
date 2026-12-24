using Compositor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.Globalization;

namespace Compositor.App;

/// <summary>
/// The Pro Toolkit entries: the project-health audit dialog plus the one-click effects behind the
/// transition, shake and manga-overlay libraries that shipped with it.
/// <para>
/// This is a thin App-side shell over five Core libraries. The audit only reads through
/// <see cref="ProjectHealthAdvisor.Analyze"/>, and its Auto-Fix button calls
/// <see cref="ProjectHealthAdvisor.AutoFixSafeIssues"/>, which publishes a single undo step — the
/// report is redrawn in place so the score, the memory estimate and the findings all move without
/// reopening the dialog. Every quick action commits exactly one undo step through
/// <see cref="CameraShakeLibrary"/>, <see cref="GlitchTransitionLibrary"/> or
/// <see cref="MangaOverlayLibrary"/>; a refused call lands in the status bar and leaves the
/// document untouched, which is why these handlers never half-apply a preset.
/// </para>
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>
    /// Height of the audit's finding list. A long report scrolls instead of pushing the Auto-Fix
    /// button out of the dialog.
    /// </summary>
    private const double HealthIssuesMaxHeight = 300;

    // --- Project health audit ---

    /// <summary>
    /// Opens the "Project Health Audit" dialog: the 0–100 score, the decoded memory the document
    /// holds, and the findings behind them. The Auto-Fix button lives in the dialog body rather than
    /// a primary button so repairing keeps the report on screen: the safe repair is one undoable
    /// history step, and the user can read the new score before deciding whether to keep it.
    /// </summary>
    private async void ShowProjectHealthAudit()
    {
        // One project dialog at a time: ShowAsync throws when another ContentDialog is up.
        if (projectDialogDepth > 0) return;
        if (document is not { } owner) { SetStatus(Loc.T("PT_NeedProject")); return; }
        if (ProjectEditsInFlight) return;

        var healthy = Tokens.Success;
        var fair = Tokens.WithAlpha(Tokens.Accent, 200);
        var poor = Tokens.Danger;
        var note = Tokens.TextSecondary;

        var scoreText = new TextBlock
        {
            Text = "—", FontSize = Tokens.IconHero, FontWeight = Microsoft.UI.Text.FontWeights.Bold,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        var scoreRing = new Border
        {
            Width = 68, Height = 68, CornerRadius = new CornerRadius(34),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Child = scoreText,
        };
        var gradeText = new TextBlock { FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
        var scoreLabel = new TextBlock { Text = Loc.T("PT_HealthScoreLabel"), FontSize = 12, Opacity = .7 };
        var memoryText = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap };
        var countsText = new TextBlock { FontSize = 12, Opacity = .7 };
        var issuesHeader = new TextBlock { FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
        var issuesPanel = new StackPanel { Spacing = 8 };
        var fixHint = new TextBlock { FontSize = 11, Opacity = .7, TextWrapping = TextWrapping.Wrap };
        var fixButton = new Button
        {
            Content = Loc.T("PT_HealthFix"), Padding = new Thickness(12, 6, 12, 6),
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        AutomationProperties.SetAutomationId(fixButton, "ProToolkitAutoFix");
        AutomationProperties.SetName(fixButton, Loc.T("PT_HealthFix"));

        var summary = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        summary.Children.Add(gradeText);
        summary.Children.Add(scoreLabel);
        summary.Children.Add(memoryText);
        summary.Children.Add(countsText);
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14 };
        header.Children.Add(scoreRing);
        header.Children.Add(summary);

        var body = new StackPanel { Spacing = 12, MinWidth = 400 };
        body.Children.Add(header);
        body.Children.Add(issuesHeader);
        body.Children.Add(new ScrollViewer
        {
            Content = issuesPanel, MaxHeight = HealthIssuesMaxHeight,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        });
        body.Children.Add(fixButton);
        body.Children.Add(fixHint);

        FrameworkElement IssueRow(ProjectHealthIssue issue)
        {
            var (labelKey, accent) = issue.Severity switch
            {
                ProjectHealthSeverity.Error => ("PT_HealthError", poor),
                ProjectHealthSeverity.Warning => ("PT_HealthWarning", fair),
                _ => ("PT_HealthInfo", note),
            };
            var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            line.Children.Add(new TextBlock
            {
                Text = Loc.T(labelKey), FontSize = 11,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = new SolidColorBrush(accent),
            });
            if (issue.AutoFixable)
            {
                line.Children.Add(new TextBlock { Text = Loc.T("PT_HealthAutoFixable"), FontSize = 11, Opacity = .6 });
            }
            var row = new StackPanel { Spacing = 2 };
            row.Children.Add(line);
            row.Children.Add(new TextBlock { Text = issue.Message, FontSize = 12, TextWrapping = TextWrapping.Wrap });
            return row;
        }

        // Redraws the whole report from the document as it stands now, which is what makes the
        // Auto-Fix click show its own result instead of closing on a stale score. The report is
        // handed back so the caller can name the score it just drew without auditing twice.
        ProjectHealthReport? Render()
        {
            if (!ReferenceEquals(document, owner)) return null;
            var report = ProjectHealthAdvisor.Analyze(owner.Snapshot);
            var (gradeKey, accent) = report.Grade switch
            {
                "healthy" => ("PT_HealthGradeHealthy", healthy),
                "fair" => ("PT_HealthGradeFair", fair),
                _ => ("PT_HealthGradePoor", poor),
            };
            scoreText.Text = report.Score.ToString(CultureInfo.InvariantCulture);
            scoreText.Foreground = new SolidColorBrush(accent);
            scoreRing.Background = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(40, accent.R, accent.G, accent.B));
            gradeText.Text = Loc.T(gradeKey);
            gradeText.Foreground = new SolidColorBrush(accent);
            memoryText.Text = Loc.F("PT_HealthMemory", FormatBytes(report.EstimatedMemoryBytes));
            countsText.Text = Loc.F("PT_HealthCounts", report.LayerCount, report.KeyframeCount);
            issuesHeader.Text = Loc.F("PT_HealthIssues", report.Issues.Count);
            issuesPanel.Children.Clear();
            if (report.Issues.Count == 0)
            {
                issuesPanel.Children.Add(new TextBlock
                {
                    Text = Loc.T("PT_HealthClean"), FontSize = 12, TextWrapping = TextWrapping.Wrap,
                });
            }
            foreach (var issue in report.Issues) issuesPanel.Children.Add(IssueRow(issue));
            fixButton.IsEnabled = report.AutoFixableCount > 0;
            fixHint.Text = report.AutoFixableCount > 0
                ? Loc.F("PT_HealthFixHint", report.AutoFixableCount)
                : Loc.T("PT_HealthFixNone");
            return report;
        }

        fixButton.Click += (_, _) =>
        {
            if (!ReferenceEquals(document, owner)) return;
            int repaired = ProjectHealthAdvisor.AutoFixSafeIssues(owner);
            // The repair is already a committed history step, so a full refresh is what keeps the
            // canvas, the layer panel and the timeline honest about the new document.
            if (repaired > 0) RefreshAll();
            var after = Render();
            if (after is not null)
            {
                SetStatus(repaired > 0
                    ? Loc.F("PT_HealthFixed", repaired, after.Score)
                    : Loc.T("PT_HealthNothingFixed"));
            }
        };

        Render();
        var dialog = new ContentDialog
        {
            Title = Loc.T("PT_HealthAudit"),
            Content = new ScrollViewer { MaxHeight = 520, Content = body },
            CloseButtonText = Loc.T("PT_HealthClose"),
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = Content.XamlRoot,
        };
        await ShowProjectDialogAsync(dialog);
    }

    // --- Quick actions ---

    /// <summary>
    /// Impact trauma shake on the selected layer: the hit lands on the playhead at full peak and the
    /// envelope alone drains it to exactly zero, so the shot never keeps a fraction of an offset.
    /// </summary>
    private void ApplyProImpactTraumaShake()
    {
        StopTimelinePlayback();
        if (document is not { } owner) { SetStatus(Loc.T("PT_NeedProject")); return; }
        if (ProjectEditsInFlight) return;
        if (!CanApplyMotionEffect || SelectedLayer is not { } layer) { SetStatus(Loc.T("PT_NeedLayer")); return; }
        int impact = Math.Max(0, timelineFrame);
        if (!CameraShakeLibrary.ApplyImpactTraumaShake(owner, layer.Id, impact)) { SetStatus(Loc.T("PT_Refused")); return; }
        ShowTimeline(true); timelinePreview.IsChecked = true; SeekTimeline(impact); RefreshAll();
        SetStatus(Loc.F("PT_StatusShakeApplied", impact));
    }

    /// <summary>RGB chromatic split across the cut at the playhead, with the rebound pass after it.</summary>
    private void ApplyProRgbChromaticSplit()
    {
        StopTimelinePlayback();
        if (document is not { } owner) { SetStatus(Loc.T("PT_NeedProject")); return; }
        if (ProjectEditsInFlight) return;
        int cut = Math.Max(0, timelineFrame);
        if (!GlitchTransitionLibrary.ApplyRgbChromaticSplit(owner, cut)) { SetStatus(Loc.T("PT_Refused")); return; }
        ShowTimeline(true); timelinePreview.IsChecked = true; SeekTimeline(cut); RefreshAll();
        SetStatus(Loc.F("PT_StatusRgbApplied", cut));
    }

    /// <summary>The crimson ink splatter wipe through the cut at the playhead.</summary>
    private void ApplyProInkSplatterWipe()
    {
        StopTimelinePlayback();
        if (document is not { } owner) { SetStatus(Loc.T("PT_NeedProject")); return; }
        if (ProjectEditsInFlight) return;
        int cut = Math.Max(0, timelineFrame);
        if (!GlitchTransitionLibrary.ApplyInkSplatterWipe(owner, cut)) { SetStatus(Loc.T("PT_Refused")); return; }
        ShowTimeline(true); timelinePreview.IsChecked = true; SeekTimeline(cut); RefreshAll();
        SetStatus(Loc.F("PT_StatusInkApplied", cut));
    }

    /// <summary>Radial concentration lines over the playhead's beat, as one undoable overlay layer.</summary>
    private void ApplyProRadialSpeedLines()
    {
        StopTimelinePlayback();
        if (document is not { } owner) { SetStatus(Loc.T("PT_NeedProject")); return; }
        if (ProjectEditsInFlight) return;
        var (start, end) = ProClipWindow(owner, 1.4);
        var created = MangaOverlayLibrary.ApplyRadialSpeedLines(owner, start, end);
        if (created is null) { SetStatus(Loc.T("PT_Refused")); return; }
        SelectEditorLayer(owner, created.Id);
        ShowTimeline(true); timelinePreview.IsChecked = true; SeekTimeline(start); RefreshAll();
        SetStatus(Loc.F("PT_StatusRadialApplied", start, end - 1));
    }

    /// <summary>Comic panel gutters cutting the frame into a 2x2 page over the playhead's beat.</summary>
    private void ApplyProComicPanelGrid()
    {
        StopTimelinePlayback();
        if (document is not { } owner) { SetStatus(Loc.T("PT_NeedProject")); return; }
        if (ProjectEditsInFlight) return;
        var (start, end) = ProClipWindow(owner, 1.4);
        var created = MangaOverlayLibrary.ApplyComicPanelGrid(owner, start, end);
        if (created is null) { SetStatus(Loc.T("PT_Refused")); return; }
        SelectEditorLayer(owner, created.Id);
        ShowTimeline(true); timelinePreview.IsChecked = true; SeekTimeline(start); RefreshAll();
        SetStatus(Loc.F("PT_StatusPanelApplied", start, end - 1));
    }

    // --- Helpers ---

    /// <summary>
    /// The clip a Pro Toolkit overlay occupies from the playhead: at least the two frames
    /// <see cref="MangaOverlayLibrary.MinimumClipFrames"/> requires, inside the frame budget, and
    /// never so long that a careless canvas floods the timeline.
    /// </summary>
    private (int Start, int End) ProClipWindow(EditorDocument owner, double seconds)
    {
        int fps = owner.Snapshot.Manifest.Timeline?.FramesPerSecond ?? 30;
        int span = Math.Clamp((int)Math.Round(fps * seconds), MangaOverlayLibrary.MinimumClipFrames, 600);
        int start = Math.Clamp(timelineFrame, 0, ProjectTimeline.MaxFrames - span - 1);
        return (start, start + span);
    }

    /// <summary>
    /// A byte count the audit can show at a glance, in the binary units the editor's pixel budget
    /// actually counts: no "0.0 MB" for a small project, no scientific notation for a huge one.
    /// </summary>
    private static string FormatBytes(long bytes)
    {
        double value = Math.Max(0, bytes);
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
        return $"{value.ToString(unit == 0 ? "0" : "0.#", CultureInfo.InvariantCulture)} {units[unit]}";
    }
}
