using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// The batch render queue, measured on what it promises a batch: jobs keep their order and their own
/// status, a run reports every job and carries on past a failure, cancellation stops the queue instead of
/// throwing, the dry run finds a bad path, a bad range or an unreadable project before a single pixel is
/// rendered, and the built-in executor really writes the frames and the sheet its jobs describe. The
/// deterministic runs inject a custom executor, so ordering, failure isolation, progress and cancellation
/// are tested without rendering anything; the two rendering tests use a 64 x 36 project of a handful of
/// frames, which keeps them in the second, not the minute.
/// </summary>
public sealed class BatchRenderQueueServiceTests : IDisposable
{
    // Next to the test assembly: a sandboxed or read-only %TEMP% must not decide whether rendering can be
    // tested, and the folder is still unique per test instance.
    private readonly string root = Path.Combine(AppContext.BaseDirectory, "batch-render-queue-tests", "中文 输出 目录", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
            string? parent = Path.GetDirectoryName(root);
            if (parent is not null && Directory.Exists(parent) && !Directory.EnumerateFileSystemEntries(parent).Any())
                Directory.Delete(parent, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>
    /// A saved project with an animated timeline, which is what every job renders from: the batch queue
    /// reads packages exactly the way an export does, so a snapshot that was never written is never enough.
    /// </summary>
    private async Task<string> CreateProjectAsync(string name, int durationFrames = 4, int framesPerSecond = 24)
    {
        var scene = EditorDocument.Create(64, 36);
        Assert.True(scene.SetAnimationSettings(durationFrames, framesPerSecond, loop: false));
        string folder = Path.Combine(root, "projects", name);
        await ProjectStore.SaveAsync(scene.Snapshot, folder);
        return folder;
    }

    /// <summary>A job that names only what a custom executor needs, so ordering tests never touch the disk.</summary>
    private BatchRenderJobSpec Job(string name) => new()
    {
        Name = name,
        ProjectPath = Path.Combine(root, "projects", name),
        OutputPath = Path.Combine(root, "out", name),
    };

    private sealed class Recorder : IProgress<BatchRenderProgress>
    {
        private readonly List<BatchRenderProgress> reports = [];

        public IReadOnlyList<BatchRenderProgress> Reports
        {
            get { lock (reports) return [.. reports]; }
        }

        public void Report(BatchRenderProgress value) { lock (reports) reports.Add(value); }
    }

    [Fact]
    public void EnqueueRemoveAndClearKeepTheQueueInOrder()
    {
        var queue = new BatchRenderQueueService();
        var first = queue.Enqueue(Job("first"));
        var second = queue.Enqueue(Job("second"));
        queue.Enqueue(Job("third"));

        Assert.Equal(3, queue.Count);
        Assert.Equal(new[] { "first", "second", "third" }, queue.GetJobs().Select(job => job.Name));
        Assert.All(queue.GetJobs(), job => Assert.Equal(BatchRenderJobStatus.Queued, job.Status));
        Assert.All(queue.GetJobs(), job => Assert.Null(job.Result));
        Assert.Equal(first.JobId, queue.GetJobs()[0].JobId);

        Assert.True(queue.Remove(second.JobId));
        Assert.False(queue.Remove(second.JobId));
        Assert.Equal(new[] { "first", "third" }, queue.GetJobs().Select(job => job.Name));

        Assert.Equal(2, queue.Clear());
        Assert.Empty(queue.GetJobs());
        Assert.Equal(0, queue.Count);
        Assert.Equal(0, queue.Clear());
    }

    [Fact]
    public void EnqueueRefusesANullSpecAnEmptyIdAndADuplicateId()
    {
        var queue = new BatchRenderQueueService();
        Assert.Throws<ArgumentNullException>(() => queue.Enqueue(null!));
        Assert.Throws<ArgumentException>(() => queue.Enqueue(Job("no id") with { JobId = Guid.Empty }));

        var spec = Job("duplicate");
        queue.Enqueue(spec);
        Assert.Throws<ArgumentException>(() => queue.Enqueue(spec));
        Assert.Equal(1, queue.Count);
    }

    [Fact]
    public async Task ExecuteAllRunsJobsInQueueOrderAndReportsEveryJob()
    {
        var queue = new BatchRenderQueueService();
        queue.Enqueue(Job("first"));
        queue.Enqueue(Job("second"));
        var ran = new List<string>();
        var progress = new Recorder();

        var summary = await queue.ExecuteAllAsync((spec, _) =>
        {
            lock (ran) ran.Add(spec.DisplayName);
            return Task.FromResult(BatchRenderJobResult.Completed(spec, spec.OutputPath, 3));
        }, progress);

        Assert.Equal(new[] { "first", "second" }, ran);
        Assert.Equal(2, summary.TotalJobs);
        Assert.Equal(2, summary.CompletedCount);
        Assert.Equal(0, summary.FailedCount);
        Assert.Equal(0, summary.CanceledCount);
        Assert.Equal(6, summary.FramesRendered);
        Assert.True(summary.Succeeded);
        Assert.False(summary.WasCanceled);
        Assert.False(summary.DryRun);
        Assert.All(queue.GetJobs(), job => Assert.Equal(BatchRenderJobStatus.Completed, job.Status));
        Assert.All(queue.GetJobs(), job => Assert.NotNull(job.Result));

        var reports = progress.Reports;
        Assert.Equal(2, reports.Count(report => report.Stage == BatchRenderQueueService.StageStarted));
        Assert.Equal(2, reports.Count(report => report.Stage == BatchRenderQueueService.StageCompleted));

        // The second job's start report already counts the first job as finished, and the last report is the
        // whole queue: a client can follow both counters without being handed the run's internals.
        var secondStart = reports.Last(report => report.Stage == BatchRenderQueueService.StageStarted);
        Assert.Equal(1, secondStart.JobsCompleted);
        Assert.Equal(2, secondStart.TotalJobs);
        Assert.Equal(.5, secondStart.QueueFraction);
        Assert.Equal(1, reports[^1].QueueFraction);
        Assert.Equal(2, reports[^1].JobsCompleted);
    }

    [Fact]
    public async Task OneFailedJobDoesNotStopTheJobsBehindIt()
    {
        var queue = new BatchRenderQueueService();
        queue.Enqueue(Job("first"));
        queue.Enqueue(Job("broken"));
        queue.Enqueue(Job("last"));

        var summary = await queue.ExecuteAllAsync((spec, _) => spec.DisplayName == "broken"
            ? throw new InvalidOperationException("the project has no timeline")
            : Task.FromResult(BatchRenderJobResult.Completed(spec, spec.OutputPath, 1)));

        Assert.Equal(new[] { "first", "broken", "last" }, summary.Results.Select(result => result.Name));
        Assert.Equal(new[] { BatchRenderJobStatus.Completed, BatchRenderJobStatus.Failed, BatchRenderJobStatus.Completed },
            summary.Results.Select(result => result.Status));
        Assert.Equal(2, summary.CompletedCount);
        Assert.Equal(1, summary.FailedCount);
        Assert.Equal(0, summary.CanceledCount);
        Assert.False(summary.Succeeded);
        Assert.Equal(2, summary.FramesRendered);
        Assert.Contains("no timeline", summary.Results[1].Error!);

        Assert.Equal(BatchRenderJobStatus.Failed, queue.GetJobs()[1].Status);
        Assert.NotNull(queue.GetJobs()[1].Result);
        Assert.Equal(BatchRenderJobStatus.Completed, queue.GetJobs()[2].Status);
    }

    [Fact]
    public async Task CancellationStopsTheQueueAndMarksTheRestCanceled()
    {
        var queue = new BatchRenderQueueService();
        queue.Enqueue(Job("first"));
        queue.Enqueue(Job("second"));
        queue.Enqueue(Job("third"));
        using var cancellation = new CancellationTokenSource();
        var progress = new Recorder();

        var summary = await queue.ExecuteAllAsync((spec, token) =>
        {
            if (spec.DisplayName == "second") cancellation.Cancel();
            token.ThrowIfCancellationRequested();
            return Task.FromResult(BatchRenderJobResult.Completed(spec, spec.OutputPath, 1));
        }, progress, cancellation.Token);

        Assert.True(summary.WasCanceled);
        Assert.False(summary.Succeeded);
        Assert.Equal(new[] { BatchRenderJobStatus.Completed, BatchRenderJobStatus.Canceled, BatchRenderJobStatus.Canceled },
            summary.Results.Select(result => result.Status));
        Assert.Equal(1, summary.CompletedCount);
        Assert.Equal(2, summary.CanceledCount);
        Assert.Contains("canceled", summary.Results[1].Error!);
        Assert.Contains("canceled", summary.Results[2].Error!);
        Assert.Equal(2, progress.Reports.Count(report => report.Stage == BatchRenderQueueService.StageCanceled));
        Assert.Equal(new[] { BatchRenderJobStatus.Completed, BatchRenderJobStatus.Canceled, BatchRenderJobStatus.Canceled },
            queue.GetJobs().Select(job => job.Status));
    }

    [Fact]
    public async Task AnAlreadyCanceledTokenMarksEveryJobCanceledWithoutRunningOne()
    {
        var queue = new BatchRenderQueueService();
        queue.Enqueue(Job("first"));
        queue.Enqueue(Job("second"));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        bool ran = false;

        var summary = await queue.ExecuteAllAsync((spec, _) =>
        {
            ran = true;
            return Task.FromResult(BatchRenderJobResult.Completed(spec));
        }, cancellationToken: cancellation.Token);

        Assert.False(ran);
        Assert.True(summary.WasCanceled);
        Assert.Equal(0, summary.CompletedCount);
        Assert.Equal(2, summary.CanceledCount);
        Assert.All(queue.GetJobs(), job => Assert.Equal(BatchRenderJobStatus.Canceled, job.Status));
    }

    [Fact]
    public async Task ValidateQueueReportsOutputFrameRangeAndProjectProblemsPerJob()
    {
        string project = await CreateProjectAsync("check", durationFrames: 6);
        var queue = new BatchRenderQueueService();
        queue.Enqueue(new BatchRenderJobSpec
        {
            Name = "good", ProjectPath = project, OutputPath = Path.Combine(root, "frames"), StartFrame = 1, EndFrame = 4,
        });
        queue.Enqueue(new BatchRenderJobSpec
        {
            Name = "relative", ProjectPath = project, OutputPath = "relative-frames",
        });
        queue.Enqueue(new BatchRenderJobSpec
        {
            Name = "past end", ProjectPath = project, OutputPath = Path.Combine(root, "past-end"), StartFrame = 0, EndFrame = 99,
        });
        queue.Enqueue(new BatchRenderJobSpec
        {
            Name = "missing project", ProjectPath = Path.Combine(root, "missing"), OutputPath = Path.Combine(root, "missing-frames"),
        });
        queue.Enqueue(new BatchRenderJobSpec
        {
            Name = "bad grid", ProjectPath = project, OutputPath = Path.Combine(root, "grid.png"),
            Format = BatchRenderOutputFormat.ContactSheet, ContactSheet = new ContactSheetOptions { Columns = 99 },
        });
        queue.Enqueue(new BatchRenderJobSpec
        {
            Name = "upscaled", ProjectPath = project, OutputPath = Path.Combine(root, "upscaled"), ResolutionScale = 2,
        });

        var validation = queue.ValidateQueue();

        Assert.Equal(6, validation.TotalJobs);
        Assert.Equal(5, validation.InvalidJobs);
        Assert.False(validation.IsValid);
        Assert.Equal(5, validation.IssueCount);
        Assert.Equal(new[] { "good", "relative", "past end", "missing project", "bad grid", "upscaled" },
            validation.Jobs.Select(job => job.Name));

        Assert.True(validation.Jobs[0].IsValid);
        Assert.Empty(validation.Jobs[0].Issues);
        Assert.Single(validation.Jobs[1].Issues);
        Assert.Contains("must be an absolute path", validation.Jobs[1].Issues[0]);
        Assert.Single(validation.Jobs[2].Issues);
        Assert.Contains("cannot exceed", validation.Jobs[2].Issues[0]);
        Assert.Single(validation.Jobs[3].Issues);
        Assert.Contains("does not exist", validation.Jobs[3].Issues[0]);
        Assert.Single(validation.Jobs[4].Issues);
        Assert.Contains("contact sheet grid cannot be used", validation.Jobs[4].Issues[0]);
        Assert.Single(validation.Jobs[5].Issues);
        Assert.Contains("resolutionScale", validation.Jobs[5].Issues[0]);

        // A dry run reports; it never moves a job out of the queue or changes where it stands.
        Assert.All(queue.GetJobs(), job => Assert.Equal(BatchRenderJobStatus.Queued, job.Status));
        Assert.All(queue.GetJobs(), job => Assert.Null(job.Result));
    }

    [Fact]
    public async Task ValidateQueueResolvesZeroEndFrameAsTheWholeTimeline()
    {
        string project = await CreateProjectAsync("whole", durationFrames: 5);
        var queue = new BatchRenderQueueService();
        queue.Enqueue(new BatchRenderJobSpec { Name = "whole", ProjectPath = project, OutputPath = Path.Combine(root, "whole-frames") });

        var validation = queue.ValidateQueue();

        Assert.True(validation.IsValid);
        Assert.Empty(Assert.Single(validation.Jobs).Issues);
    }

    [Fact]
    public async Task DryRunPlansEveryJobWithoutWritingAnything()
    {
        string project = await CreateProjectAsync("dry", durationFrames: 4);
        var queue = new BatchRenderQueueService();
        string frames = Path.Combine(root, "dry-frames");
        queue.Enqueue(new BatchRenderJobSpec { Name = "dry", ProjectPath = project, OutputPath = frames, StartFrame = 0, EndFrame = 4 });

        var summary = await queue.DryRunAsync();

        Assert.True(summary.DryRun);
        Assert.True(summary.Succeeded);
        var result = Assert.Single(summary.Results);
        Assert.True(result.DryRun);
        Assert.Equal(BatchRenderJobStatus.Completed, result.Status);
        Assert.Equal(4, result.Frames);
        Assert.Equal(Path.GetFullPath(frames), result.OutputPath);
        Assert.Equal(0, result.FileSizeBytes);
        Assert.False(Directory.Exists(frames));
        Assert.Equal(BatchRenderJobStatus.Completed, queue.GetJobs()[0].Status);
        Assert.True(queue.GetJobs()[0].Result!.DryRun);
    }

    [Fact]
    public async Task DryRunRefusesAnMp4JobTheSameWayARunDoes()
    {
        var queue = new BatchRenderQueueService();
        queue.Enqueue(new BatchRenderJobSpec
        {
            Name = "video",
            ProjectPath = Path.Combine(root, "projects", "video"),
            OutputPath = Path.Combine(root, "movie.mp4"),
            Format = BatchRenderOutputFormat.Mp4,
        });

        var dryRun = Assert.Single((await queue.DryRunAsync()).Results);
        Assert.Equal(BatchRenderJobStatus.Failed, dryRun.Status);
        Assert.True(dryRun.DryRun);

        var run = Assert.Single((await queue.ExecuteAllAsync()).Results);
        Assert.Equal(BatchRenderJobStatus.Failed, run.Status);
        Assert.False(run.DryRun);
        Assert.Contains("editor_export_video_hq", run.Error!);
        Assert.Contains("editor_export_video_hq", dryRun.Error!);
        Assert.Equal(BatchRenderJobStatus.Failed, queue.GetJobs()[0].Status);
    }

    [Fact]
    public async Task ARealRunRefusesAnUnreadableProjectWithTheValidationMessage()
    {
        var queue = new BatchRenderQueueService();
        queue.Enqueue(new BatchRenderJobSpec
        {
            Name = "missing",
            ProjectPath = Path.Combine(root, "projects", "missing"),
            OutputPath = Path.Combine(root, "missing-frames"),
        });

        string problem = Assert.Single(Assert.Single(queue.ValidateQueue().Jobs).Issues);
        var result = Assert.Single((await queue.ExecuteAllAsync()).Results);

        Assert.Equal(BatchRenderJobStatus.Failed, result.Status);
        Assert.Equal(problem, result.Error);
        Assert.Contains("does not exist", result.Error!);
        Assert.False(Directory.Exists(Path.Combine(root, "missing-frames")));
    }

    [Fact]
    public async Task BuiltInExecutorWritesOnePngPerFrameInTheRequestedRange()
    {
        string project = await CreateProjectAsync("sequence", durationFrames: 4);
        var queue = new BatchRenderQueueService();
        string folder = Path.Combine(root, "sequence-frames");
        queue.Enqueue(new BatchRenderJobSpec { Name = "sequence", ProjectPath = project, OutputPath = folder, StartFrame = 1, EndFrame = 4 });
        var progress = new Recorder();

        var summary = await queue.ExecuteAllAsync(progress: progress);

        Assert.True(summary.Succeeded);
        var result = Assert.Single(summary.Results);
        Assert.Equal(BatchRenderJobStatus.Completed, result.Status);
        Assert.Equal(3, result.Frames);
        Assert.Equal(Path.GetFullPath(folder), result.OutputPath);

        var files = Directory.GetFiles(folder, "*.png").OrderBy(path => path, StringComparer.Ordinal).ToArray();
        Assert.Equal(3, files.Length);
        Assert.Equal(new[] { "frame_000001.png", "frame_000002.png", "frame_000003.png" }, files.Select(Path.GetFileName));
        Assert.Equal(files.Sum(path => new FileInfo(path).Length), result.FileSizeBytes);
        Assert.True(result.FileSizeBytes > 0);
        Assert.Contains(progress.Reports, report => report.Stage == BatchRenderQueueService.StageRendering);
        Assert.Equal(3, progress.Reports.Last(report => report.Stage == BatchRenderQueueService.StageRendering).JobTotalFrames);
    }

    [Fact]
    public async Task BuiltInExecutorWritesAContactSheetScaledToTheResolutionScale()
    {
        string project = await CreateProjectAsync("sheet", durationFrames: 4);
        var queue = new BatchRenderQueueService();
        string path = Path.Combine(root, "sheet.png");
        queue.Enqueue(new BatchRenderJobSpec
        {
            Name = "sheet",
            ProjectPath = project,
            OutputPath = path,
            Format = BatchRenderOutputFormat.ContactSheet,
            ResolutionScale = .5,
            ContactSheet = new ContactSheetOptions { Columns = 2, Rows = 1, CellWidth = 40, CellHeight = 30 },
        });

        var summary = await queue.ExecuteAllAsync();

        Assert.True(summary.Succeeded);
        var result = Assert.Single(summary.Results);
        Assert.Equal(1, result.Frames);
        Assert.True(File.Exists(path));
        Assert.Equal(new FileInfo(path).Length, result.FileSizeBytes);

        // Half scale halves the cells, so the sheet's layout survives while its pixels do not: 2 x 1 cells of
        // 40 x 30 render as 2 x 1 cells of 20 x 15.
        var image = await WicImaging.DecodeSurfaceAsync(await File.ReadAllBytesAsync(path));
        Assert.Equal(40, image.Width);
        Assert.Equal(15, image.Height);
    }
}
