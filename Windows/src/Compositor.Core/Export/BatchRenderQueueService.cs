using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Compositor.Core;

/// <summary>What one queued render writes to disk.</summary>
public enum BatchRenderOutputFormat
{
    /// <summary>
    /// One PNG per timeline frame, named <c>frame_000123.png</c> after the frame it holds, written into
    /// <see cref="BatchRenderJobSpec.OutputPath"/> — which is a folder for this format, not a file.
    /// </summary>
    PngSequence = 0,

    /// <summary>
    /// One PNG contact sheet: the sampled frames laid out in a grid, written to
    /// <see cref="BatchRenderJobSpec.OutputPath"/>, which is a <c>.png</c> file for this format.
    /// </summary>
    ContactSheet = 1,

    /// <summary>
    /// One H.264 MP4. A queue can hold the job — its output path and frame range are validated like any
    /// other — but the built-in executor does not encode video; see
    /// <see cref="BatchRenderQueueService.ExecuteAllAsync"/>.
    /// </summary>
    Mp4 = 2,
}

/// <summary>Where one job stands, the five states a render queue reports.</summary>
public enum BatchRenderJobStatus
{
    /// <summary>Waiting for a run, or added after the last run finished.</summary>
    Queued = 0,

    /// <summary>The executor is working on it right now.</summary>
    Running = 1,

    /// <summary>Finished; <see cref="BatchRenderJobResult.Succeeded"/> is true and the result names what was written.</summary>
    Completed = 2,

    /// <summary>Stopped by an error, which <see cref="BatchRenderJobResult.Error"/> reports. Later jobs still run.</summary>
    Failed = 3,

    /// <summary>Stopped by the run's cancellation token, together with every job behind it.</summary>
    Canceled = 4,
}

/// <summary>
/// One render request: which project, which frames, at what size, in what format, to which path. Frames
/// are the timeline's own, zero-based and half-open — <see cref="StartFrame"/> is the first frame the job
/// renders and <see cref="EndFrame"/> is the first frame that belongs to the next job — the same
/// convention <see cref="ContactSheetExporter.ExportPngSequenceAsync"/> uses.
/// </summary>
public sealed record BatchRenderJobSpec
{
    /// <summary>
    /// Identity of the job inside a queue. It defaults to a fresh identifier, which is what a caller wants;
    /// a job re-enqueued under an identity the queue already holds is refused instead of duplicated.
    /// </summary>
    public Guid JobId { get; init; } = Guid.NewGuid();

    /// <summary>Optional display name. An empty name falls back to the output path's own leaf, then to the job id.</summary>
    public string Name { get; init; } = "";

    /// <summary>Absolute <c>.comp</c> package folder to render. The package is only read.</summary>
    public string ProjectPath { get; init; } = "";

    /// <summary>
    /// Absolute destination. A PNG sequence writes one file per frame into this folder, created when it is
    /// missing; a contact sheet and an MP4 write to this file, whose folder is created when it is missing.
    /// </summary>
    public string OutputPath { get; init; } = "";

    /// <summary>What the job writes. <see cref="BatchRenderOutputFormat.PngSequence"/> when unset.</summary>
    public BatchRenderOutputFormat Format { get; init; } = BatchRenderOutputFormat.PngSequence;

    /// <summary>First timeline frame rendered, inclusive. Zero when unset, which is the head of the timeline.</summary>
    public int StartFrame { get; init; }

    /// <summary>
    /// First timeline frame after the job, exclusive. <c>0</c> means "to the end of the timeline", so the
    /// default job renders the whole project; a negative value is refused by validation rather than guessed at.
    /// </summary>
    public int EndFrame { get; init; }

    /// <summary>
    /// Size multiplier applied to the document's own pixels, greater than 0 and at most 1: <c>1</c> renders
    /// the document's size `<c>.5</c> writes a half-size review proxy. The built-in exports scale down only;
    /// a larger multiplier is refused by validation instead of being silently ignored.
    /// </summary>
    public double ResolutionScale { get; init; } = 1;

    /// <summary>Grid a <see cref="BatchRenderOutputFormat.ContactSheet"/> job lays its frames out on; scaled with <see cref="ResolutionScale"/>.</summary>
    public ContactSheetOptions ContactSheet { get; init; } = new();

    /// <summary>
    /// The name the job is reported under: <see cref="Name"/> when the caller gave one, otherwise the output
    /// path's last segment, otherwise a short form of the job id — so every queue report names every job.
    /// </summary>
    public string DisplayName
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(Name)) return Name.Trim();
            string trimmed = (OutputPath ?? "").TrimEnd('\\', '/');
            int cut = trimmed.LastIndexOfAny(['\\', '/']);
            string leaf = cut >= 0 ? trimmed[(cut + 1)..] : trimmed;
            return leaf.Length > 0 ? leaf : "job " + JobId.ToString("N", CultureInfo.InvariantCulture)[..8];
        }
    }
}

/// <summary>
/// What one job did: the status it ended in, the path it wrote, how many frames and bytes that took, and
/// — when it did not complete — why. A completed dry run reports the work it planned with
/// <see cref="DryRun"/> set, because a dry run writes nothing.
/// </summary>
public sealed record BatchRenderJobResult
{
    /// <summary>Identity of the job this result belongs to.</summary>
    public required Guid JobId { get; init; }

    /// <summary>Display name the queue reported the job under.</summary>
    public required string Name { get; init; }

    /// <summary>How the job ended.</summary>
    public required BatchRenderJobStatus Status { get; init; }

    /// <summary>Format the job asked for.</summary>
    public required BatchRenderOutputFormat Format { get; init; }

    /// <summary>Absolute path of the folder or file the job wrote, or planned to write when <see cref="DryRun"/> is set; null when nothing was resolved.</summary>
    public string? OutputPath { get; init; }

    /// <summary>Frames the job rendered: one per sequence file, 1 for a contact sheet, 0 when nothing was written.</summary>
    public int Frames { get; init; }

    /// <summary>Bytes the job wrote; 0 for a dry run.</summary>
    public long FileSizeBytes { get; init; }

    /// <summary>Wall-clock time the job took. The queue fills this in when a result leaves it at zero.</summary>
    public TimeSpan Elapsed { get; init; }

    /// <summary>Whether this result describes a plan rather than a finished file. A dry run writes nothing.</summary>
    public bool DryRun { get; init; }

    /// <summary>Why the job failed or was canceled; null when it completed.</summary>
    public string? Error { get; init; }

    /// <summary>Whether the job finished its work.</summary>
    public bool Succeeded => Status == BatchRenderJobStatus.Completed;

    /// <summary>Frames rendered per second of <see cref="Elapsed"/>; 0 when no time was measured.</summary>
    public double FramesPerSecond => Elapsed.TotalSeconds <= 0 ? 0 : Frames / Elapsed.TotalSeconds;

    /// <summary>A completed result for <paramref name="spec"/>. The queue stamps the job's identity and timing over it.</summary>
    public static BatchRenderJobResult Completed(BatchRenderJobSpec spec, string? outputPath = null, int frames = 0, long fileSizeBytes = 0)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return new()
        {
            JobId = spec.JobId,
            Name = spec.DisplayName,
            Status = BatchRenderJobStatus.Completed,
            Format = spec.Format,
            OutputPath = outputPath,
            Frames = frames,
            FileSizeBytes = fileSizeBytes,
        };
    }

    /// <summary>A failed result carrying the reason, for an executor that decides the job cannot run.</summary>
    public static BatchRenderJobResult Failed(BatchRenderJobSpec spec, string error)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return new()
        {
            JobId = spec.JobId,
            Name = spec.DisplayName,
            Status = BatchRenderJobStatus.Failed,
            Format = spec.Format,
            Error = error,
        };
    }

    /// <summary>A canceled result carrying the reason the job stopped, for a run that was interrupted.</summary>
    public static BatchRenderJobResult Canceled(BatchRenderJobSpec spec, string? reason = null)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return new()
        {
            JobId = spec.JobId,
            Name = spec.DisplayName,
            Status = BatchRenderJobStatus.Canceled,
            Format = spec.Format,
            Error = reason,
        };
    }
}

/// <summary>
/// One progress report from a queue run. A report is raised when a job starts, while the built-in executor
/// writes frames, and once a job finishes, so a caller can follow both the frame inside the current job
/// (<see cref="JobFramesCompleted"/>) and the job inside the queue (<see cref="JobsCompleted"/>).
/// </summary>
public sealed record BatchRenderProgress
{
    /// <summary>Jobs of the run that have finished, whatever their outcome, when this report was raised.</summary>
    public required int JobsCompleted { get; init; }

    /// <summary>Jobs this run will process.</summary>
    public required int TotalJobs { get; init; }

    /// <summary>The job this report is about.</summary>
    public required Guid JobId { get; init; }

    /// <summary>Display name of that job.</summary>
    public required string Name { get; init; }

    /// <summary>Status the job holds now.</summary>
    public required BatchRenderJobStatus Status { get; init; }

    /// <summary>
    /// Pipeline stage: <see cref="BatchRenderQueueService.StageStarted"/>,
    /// <see cref="BatchRenderQueueService.StageRendering"/>, <see cref="BatchRenderQueueService.StageCompleted"/>,
    /// <see cref="BatchRenderQueueService.StageFailed"/> or <see cref="BatchRenderQueueService.StageCanceled"/>.
    /// </summary>
    public required string Stage { get; init; }

    /// <summary>Frames of this job finished so far. 0 when the executor cannot report frames, which a custom executor never can.</summary>
    public int JobFramesCompleted { get; init; }

    /// <summary>Frames this job will write, or the spec's frame count when the executor has not measured it yet; 0 when unknown.</summary>
    public int JobTotalFrames { get; init; }

    /// <summary>Time since the run started when this report was raised.</summary>
    public required TimeSpan Elapsed { get; init; }

    /// <summary>Completion fraction of this job from 0 to 1.</summary>
    public double JobFraction => JobTotalFrames <= 0 ? 0 : Math.Min(1, JobFramesCompleted / (double)JobTotalFrames);

    /// <summary>Completion fraction of the run from 0 to 1.</summary>
    public double QueueFraction => TotalJobs <= 0 ? 0 : Math.Min(1, JobsCompleted / (double)TotalJobs);
}

/// <summary>One job as the queue holds it: the request, where it stands, and what it produced once it ran.</summary>
public sealed record BatchRenderJob
{
    /// <summary>The request that was enqueued.</summary>
    public required BatchRenderJobSpec Spec { get; init; }

    /// <summary>Where the job stands now.</summary>
    public required BatchRenderJobStatus Status { get; init; }

    /// <summary>What the last run produced for this job; null until it has run.</summary>
    public BatchRenderJobResult? Result { get; init; }

    /// <summary>Identity of the job.</summary>
    public Guid JobId => Spec.JobId;

    /// <summary>Display name of the job.</summary>
    public string Name => Spec.DisplayName;
}

/// <summary>Every problem a dry run found with one job, in the order the checks ran.</summary>
public sealed record BatchRenderJobValidation
{
    /// <summary>The request that was checked.</summary>
    public required BatchRenderJobSpec Spec { get; init; }

    /// <summary>The problems found; empty when the job can run.</summary>
    public required IReadOnlyList<string> Issues { get; init; }

    /// <summary>Whether the job can run.</summary>
    public bool IsValid => Issues.Count == 0;

    /// <summary>Identity of the job.</summary>
    public Guid JobId => Spec.JobId;

    /// <summary>Display name of the job.</summary>
    public string Name => Spec.DisplayName;
}

/// <summary>The dry-run verdict for a whole queue: one entry per job, and whether every job can run.</summary>
public sealed record BatchRenderQueueValidation
{
    /// <summary>One entry per queued job, in queue order.</summary>
    public required IReadOnlyList<BatchRenderJobValidation> Jobs { get; init; }

    /// <summary>Jobs checked.</summary>
    public int TotalJobs => Jobs.Count;

    /// <summary>Jobs that would not run.</summary>
    public int InvalidJobs => Jobs.Count(job => !job.IsValid);

    /// <summary>Problems found across the queue.</summary>
    public int IssueCount => Jobs.Sum(job => job.Issues.Count);

    /// <summary>Whether every job in the queue can run; an empty queue is valid.</summary>
    public bool IsValid => InvalidJobs == 0;
}

/// <summary>What a queue run did: one result per job, in queue order, and the totals across them.</summary>
public sealed record BatchRenderQueueSummary
{
    /// <summary>One result per job the run processed, in queue order.</summary>
    public required IReadOnlyList<BatchRenderJobResult> Results { get; init; }

    /// <summary>Wall-clock time the run took, every job included.</summary>
    public required TimeSpan Elapsed { get; init; }

    /// <summary>Whether the run stopped early because its cancellation token fired.</summary>
    public bool WasCanceled { get; init; }

    /// <summary>Whether the results describe planned work rather than files on disk.</summary>
    public bool DryRun { get; init; }

    /// <summary>Jobs the run processed.</summary>
    public int TotalJobs => Results.Count;

    /// <summary>Jobs that finished their work.</summary>
    public int CompletedCount => Results.Count(result => result.Status == BatchRenderJobStatus.Completed);

    /// <summary>Jobs that stopped on an error.</summary>
    public int FailedCount => Results.Count(result => result.Status == BatchRenderJobStatus.Failed);

    /// <summary>Jobs that never ran, or stopped, because the run was canceled.</summary>
    public int CanceledCount => Results.Count(result => result.Status == BatchRenderJobStatus.Canceled);

    /// <summary>Frames rendered across the run.</summary>
    public int FramesRendered => Results.Sum(result => result.Frames);

    /// <summary>Bytes written across the run.</summary>
    public long FileSizeBytes => Results.Sum(result => result.FileSizeBytes);

    /// <summary>Whether every job of the run completed. A queue with no jobs succeeded trivially.</summary>
    public bool Succeeded => FailedCount == 0 && CanceledCount == 0;
}

/// <summary>
/// An ordered render queue over saved <c>.comp</c> packages. Jobs are enqueued as
/// <see cref="BatchRenderJobSpec"/> records, checked together by a dry run, and then rendered one at a time
/// in enqueue order; each job keeps its own status and result, so a failure is reported where it happened
/// instead of ending the queue.
/// <para>
/// The built-in executor writes PNG frame sequences and contact sheets through
/// <see cref="ContactSheetExporter"/>, so a batch needs no ffmpeg, font or network. Video is the one format
/// it does not encode: an <see cref="BatchRenderOutputFormat.Mp4"/> job fails with a message naming the
/// dedicated video tool, and a caller that really wants MP4s from a queue passes its own
/// <c>customExecutor</c> to <see cref="ExecuteAllAsync"/>. That same seam is what tests use to run a queue
/// in microseconds instead of rendering pixels.
/// </para>
/// <para>
/// The queue is safe to use from several threads: <see cref="Enqueue"/>, <see cref="Remove"/>,
/// <see cref="Clear"/> and <see cref="GetJobs"/> may be called while a run is in flight, and every read hands
/// back a snapshot rather than the live entry.
/// </para>
/// </summary>
public sealed class BatchRenderQueueService
{
    /// <summary>Progress stage reported when a job starts.</summary>
    public const string StageStarted = "started";

    /// <summary>Progress stage reported while the built-in executor writes frames.</summary>
    public const string StageRendering = "rendering";

    /// <summary>Progress stage reported when a job completes.</summary>
    public const string StageCompleted = "completed";

    /// <summary>Progress stage reported when a job fails.</summary>
    public const string StageFailed = "failed";

    /// <summary>Progress stage reported when a job is canceled, whether it had started or not.</summary>
    public const string StageCanceled = "canceled";

    /// <summary>
    /// What an MP4 job is told when it reaches the built-in executor. The message names the way out, so a
    /// caller reading a failed job learns what to use instead of only that something went wrong.
    /// </summary>
    private const string VideoExecutorNote =
        "The built-in executor writes PNG frames and contact sheets, not video. Render an MP4 with editor_export_video_hq, "
        + "or pass a customExecutor to ExecuteAllAsync that encodes it.";

    private readonly object gate = new();

    private readonly List<Entry> entries = [];

    /// <summary>Jobs in the queue, in enqueue order.</summary>
    public int Count
    {
        get
        {
            lock (gate) return entries.Count;
        }
    }

    /// <summary>
    /// Appends <paramref name="spec"/> behind everything already queued and returns it, so a caller can
    /// report the identity the queue gave the job. A job whose paths, frame range or project cannot be used is
    /// still accepted: those are what <see cref="ValidateQueue"/> and <see cref="DryRunAsync"/> exist to
    /// report, and refusing them here would leave a caller with a failed call instead of a job's verdict.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="spec"/> is null.</exception>
    /// <exception cref="ArgumentException">The spec has no job id, or a job with that id is already queued.</exception>
    public BatchRenderJobSpec Enqueue(BatchRenderJobSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        if (spec.JobId == Guid.Empty)
            throw new ArgumentException("A job needs a non-empty JobId; leave JobId unset to have one generated for it.", nameof(spec));
        lock (gate)
        {
            if (entries.Any(entry => entry.Spec.JobId == spec.JobId))
                throw new ArgumentException($"A job with id {spec.JobId} is already in the queue; a queued job is removed with Remove before it is added again.", nameof(spec));
            entries.Add(new Entry { Spec = spec });
        }
        return spec;
    }

    /// <summary>
    /// Removes the job with <paramref name="jobId"/>. A job that is running right now is left in place —
    /// cancel the run instead, so the executor's result still lands somewhere — and the call reports false.
    /// </summary>
    /// <returns>Whether a job was removed.</returns>
    public bool Remove(Guid jobId)
    {
        lock (gate)
        {
            int index = entries.FindIndex(entry => entry.Spec.JobId == jobId);
            if (index < 0 || entries[index].Status == BatchRenderJobStatus.Running) return false;
            entries.RemoveAt(index);
            return true;
        }
    }

    /// <summary>Empties the queue, leaving a job that is running right now to finish and report.</summary>
    /// <returns>Jobs removed.</returns>
    public int Clear()
    {
        lock (gate) return entries.RemoveAll(entry => entry.Status != BatchRenderJobStatus.Running);
    }

    /// <summary>The queue as it stands, in enqueue order. The records are snapshots: changing them changes nothing.</summary>
    public IReadOnlyList<BatchRenderJob> GetJobs()
    {
        lock (gate)
        {
            var jobs = new BatchRenderJob[entries.Count];
            for (int index = 0; index < entries.Count; index++)
            {
                jobs[index] = new BatchRenderJob
                {
                    Spec = entries[index].Spec,
                    Status = entries[index].Status,
                    Result = entries[index].Result,
                };
            }
            return jobs;
        }
    }

    /// <summary>
    /// The dry run for the whole queue: every job is checked for a usable output path, a frame range that
    /// exists on its project's timeline, and a project that can be read, and each job's problems are
    /// returned with it. Nothing is rendered and nothing is written; the queue and its job states are left
    /// alone.
    /// <para>
    /// The check is about the request, not about what the built-in executor can encode: an MP4 job with a
    /// sound path and range is valid here and is refused by the run itself. <see cref="DryRunAsync"/> reports
    /// both, because it runs the plans the queue would actually execute.
    /// </para>
    /// </summary>
    public BatchRenderQueueValidation ValidateQueue()
    {
        var specs = new List<BatchRenderJobSpec>();
        lock (gate)
        {
            foreach (var entry in entries) specs.Add(entry.Spec);
        }

        // Jobs that share a project share one read: a queue of thirty cuts from one timeline reads it once.
        var probes = new Dictionary<string, Probe>(StringComparer.OrdinalIgnoreCase);
        var jobs = new List<BatchRenderJobValidation>(specs.Count);
        foreach (var spec in specs)
        {
            var issues = new List<string>();
            ValidateSpec(spec, ProbeFor(spec.ProjectPath, probes), issues);
            jobs.Add(new BatchRenderJobValidation { Spec = spec, Issues = issues });
        }
        return new BatchRenderQueueValidation { Jobs = jobs };
    }

    /// <summary>
    /// Renders every job in the queue, one at a time and in enqueue order, starting from the first job even
    /// when an earlier run already completed some of them, so a run always reports the whole queue.
    /// <para>
    /// A job that fails is recorded as failed and the queue carries on with the next one: one bad render
    /// never costs the rest of a batch. The cancellation token is the exception — it stops the queue, marks
    /// the job that was running and every job behind it <see cref="BatchRenderJobStatus.Canceled"/>, and
    /// returns the summary of what happened rather than throwing. Cancellation is a queue outcome the queue
    /// itself records, so the caller can still read which jobs landed on disk; a caller that wants an
    /// exception throws its own when <see cref="BatchRenderQueueSummary.WasCanceled"/> comes back true.
    /// </para>
    /// </summary>
    /// <param name="customExecutor">
    /// Replaces the built-in executor for every job. It is handed the job's spec and the run's cancellation
    /// token and returns that job's result; an exception it throws becomes a failed job, and a canceled
    /// exception cancels the queue. Tests use this to run a queue deterministically in microseconds, and an
    /// application uses it to render a format the built-in executor does not, such as MP4.
    /// </param>
    /// <param name="progress">Optional reports when a job starts, while the built-in executor writes frames, and when a job finishes.</param>
    /// <param name="cancellationToken">Stops the run; jobs already rendered stay on disk.</param>
    public async Task<BatchRenderQueueSummary> ExecuteAllAsync(
        Func<BatchRenderJobSpec, CancellationToken, Task<BatchRenderJobResult>>? customExecutor = null,
        IProgress<BatchRenderProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        await RunAsync(customExecutor, progress, cancellationToken, dryRun: false).ConfigureAwait(false);

    /// <summary>
    /// Runs the queue through the dry-run executor: every job is planned like a real run — its project read,
    /// its frame range resolved, its output path and grid checked — and reported as completed with
    /// <see cref="BatchRenderJobResult.DryRun"/> set, or as failed with the reason. No frame is rendered, no
    /// file is created, and the run costs a manifest read per project instead of a render per frame.
    /// </summary>
    /// <param name="progress">Optional reports, raised exactly as a real run raises them.</param>
    /// <param name="cancellationToken">Stops the dry run.</param>
    public async Task<BatchRenderQueueSummary> DryRunAsync(
        IProgress<BatchRenderProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        await RunAsync(DryRunExecutor, progress, cancellationToken, dryRun: true).ConfigureAwait(false);

    /// <summary>One job of the queue: the request, where it stands, and what it produced.</summary>
    private sealed class Entry
    {
        public required BatchRenderJobSpec Spec { get; init; }

        public BatchRenderJobStatus Status { get; set; }

        public BatchRenderJobResult? Result { get; set; }
    }

    /// <summary>A project as validation sees it: its manifest when it can be read, otherwise why it cannot.</summary>
    private sealed record Probe(ProjectManifest? Manifest, string? Problem)
    {
        public static Probe Ok(ProjectManifest manifest) => new(manifest, null);

        public static Probe Unreadable(string problem) => new(null, problem);
    }

    /// <summary>Forwards the built-in exporter's per-frame reports into the queue's progress.</summary>
    private sealed class FrameProgress : IProgress<ContactSheetProgress>
    {
        private readonly Action<int, int> report;

        public FrameProgress(Action<int, int> report) => this.report = report;

        public void Report(ContactSheetProgress value) => report(value.FramesCompleted, value.TotalFrames);
    }

    private async Task<BatchRenderQueueSummary> RunAsync(
        Func<BatchRenderJobSpec, CancellationToken, Task<BatchRenderJobResult>>? customExecutor,
        IProgress<BatchRenderProgress>? progress,
        CancellationToken cancellationToken,
        bool dryRun)
    {
        var jobs = GetJobs();
        var results = new List<BatchRenderJobResult>(jobs.Count);
        var runWatch = Stopwatch.StartNew();
        int finished = 0;
        bool canceled = false;
        foreach (var job in jobs)
        {
            var spec = job.Spec;
            if (canceled || cancellationToken.IsCancellationRequested)
            {
                canceled = true;
                var skipped = BatchRenderJobResult.Canceled(spec, "The queue was canceled before this job started.");
                Record(spec.JobId, BatchRenderJobStatus.Canceled, skipped);
                results.Add(skipped);
                progress?.Report(Report(spec, BatchRenderJobStatus.Canceled, StageCanceled, 0, 0, runWatch.Elapsed, finished, jobs.Count));
                continue;
            }

            Record(spec.JobId, BatchRenderJobStatus.Running, null);
            progress?.Report(Report(spec, BatchRenderJobStatus.Running, StageStarted, 0, PlannedFrames(spec), runWatch.Elapsed, finished, jobs.Count));

            var jobWatch = Stopwatch.StartNew();
            BatchRenderJobResult result;
            try
            {
                var planned = customExecutor is null
                    ? await ExecuteBuiltInAsync(spec, (frames, total) =>
                        progress?.Report(Report(spec, BatchRenderJobStatus.Running, StageRendering, frames, total, runWatch.Elapsed, finished, jobs.Count)),
                        cancellationToken).ConfigureAwait(false)
                    : await customExecutor(spec, cancellationToken).ConfigureAwait(false);
                result = Normalize(planned, spec, jobWatch.Elapsed);
            }
            catch (OperationCanceledException)
            {
                canceled = true;
                result = BatchRenderJobResult.Canceled(spec,
                    cancellationToken.IsCancellationRequested ? "The queue was canceled while this job ran." : "The job canceled itself.");
            }
            catch (Exception ex)
            {
                result = BatchRenderJobResult.Failed(spec, ex.Message) with { Elapsed = jobWatch.Elapsed };
            }

            finished++;
            Record(spec.JobId, result.Status, result);
            results.Add(result);
            if (result.Status == BatchRenderJobStatus.Canceled) canceled = true;
            progress?.Report(Report(spec, result.Status, StageOf(result.Status), result.Frames, result.Frames, runWatch.Elapsed, finished, jobs.Count));
        }
        runWatch.Stop();
        return new BatchRenderQueueSummary { Results = results, Elapsed = runWatch.Elapsed, WasCanceled = canceled, DryRun = dryRun };
    }

    /// <summary>
    /// The job's own frame count before anything is rendered: known when the spec names an end frame, and 0
    /// for "to the end of the timeline", which only the project's timeline can resolve.
    /// </summary>
    private static int PlannedFrames(BatchRenderJobSpec spec) =>
        spec.EndFrame > spec.StartFrame ? spec.EndFrame - spec.StartFrame : 0;

    private static string StageOf(BatchRenderJobStatus status) => status switch
    {
        BatchRenderJobStatus.Completed => StageCompleted,
        BatchRenderJobStatus.Failed => StageFailed,
        BatchRenderJobStatus.Canceled => StageCanceled,
        _ => StageStarted,
    };

    private static BatchRenderProgress Report(
        BatchRenderJobSpec spec, BatchRenderJobStatus status, string stage, int jobFramesCompleted, int jobTotalFrames,
        TimeSpan elapsed, int jobsCompleted, int totalJobs) => new()
        {
            JobsCompleted = jobsCompleted,
            TotalJobs = totalJobs,
            JobId = spec.JobId,
            Name = spec.DisplayName,
            Status = status,
            Stage = stage,
            JobFramesCompleted = jobFramesCompleted,
            JobTotalFrames = jobTotalFrames,
            Elapsed = elapsed,
        };

    /// <summary>
    /// Stamps the queue's own identity and timing over an executor's result, so a hand-written executor that
    /// fills in only what it knows still reports a coherent job. A result that is not completed, failed or
    /// canceled is a failed job: the queue has no way to keep waiting for a job that already returned.
    /// </summary>
    private static BatchRenderJobResult Normalize(BatchRenderJobResult planned, BatchRenderJobSpec spec, TimeSpan elapsed)
    {
        if (planned is null) throw new InvalidOperationException("The executor returned no result for this job.");
        bool finished = planned.Status is BatchRenderJobStatus.Completed or BatchRenderJobStatus.Failed or BatchRenderJobStatus.Canceled;
        return planned with
        {
            JobId = spec.JobId,
            Name = spec.DisplayName,
            Format = spec.Format,
            Status = finished ? planned.Status : BatchRenderJobStatus.Failed,
            Error = finished ? planned.Error : "The executor returned a job that is neither completed nor failed.",
            Elapsed = planned.Elapsed > TimeSpan.Zero ? planned.Elapsed : elapsed,
        };
    }

    private void Record(Guid jobId, BatchRenderJobStatus status, BatchRenderJobResult? result)
    {
        lock (gate)
        {
            int index = entries.FindIndex(entry => entry.Spec.JobId == jobId);
            // A job removed while it ran has nothing left to report to; its result is still in the summary.
            if (index < 0) return;
            entries[index].Status = status;
            entries[index].Result = result;
        }
    }

    /// <summary>
    /// The built-in executor: a PNG frame sequence or a contact sheet, rendered from the saved package by
    /// <see cref="ContactSheetExporter"/>. Everything it refuses — a project without a timeline, a range past
    /// the end of it, an MP4 request — is reported by making the job fail with a message a caller can act on.
    /// </summary>
    private static async Task<BatchRenderJobResult> ExecuteBuiltInAsync(
        BatchRenderJobSpec spec, Action<int, int> onFrames, CancellationToken cancellationToken)
    {
        if (!Enum.IsDefined(spec.Format))
            throw new ArgumentException($"Format '{(int)spec.Format}' is not a PNG sequence, a contact sheet or an MP4.", nameof(spec));
        if (spec.Format == BatchRenderOutputFormat.Mp4) throw new NotSupportedException(VideoExecutorNote);

        // The same read the dry run makes, so a run refuses an unreadable project with the sentence validation
        // already reported instead of the loader's generic "not a valid project".
        if (ReadProbe(spec.ProjectPath).Problem is { } problem) throw new InvalidOperationException(problem);
        string folder = AbsoluteFolder(spec.ProjectPath, nameof(BatchRenderJobSpec.ProjectPath));
        var snapshot = await ProjectStore.LoadAsync(folder, cancellationToken).ConfigureAwait(false);
        var timeline = snapshot.Manifest.Timeline
            ?? throw new InvalidOperationException("This project has no timeline, so there are no frames to render. "
                + "Set an animation duration and frame rate in the editor, then save the project.");
        int startFrame = spec.StartFrame;
        int endFrame = spec.EndFrame == 0 ? timeline.DurationFrames : spec.EndFrame;
        var stopwatch = Stopwatch.StartNew();
        switch (spec.Format)
        {
            case BatchRenderOutputFormat.PngSequence:
            {
                int maxSide = SequenceMaxSide(spec, snapshot.Manifest.Width, snapshot.Manifest.Height);
                var paths = await ContactSheetExporter.ExportPngSequenceAsync(snapshot, spec.OutputPath, startFrame, endFrame,
                    maxSide, new FrameProgress(onFrames), cancellationToken).ConfigureAwait(false);
                long bytes = paths.Sum(path => new FileInfo(path).Length);
                return BatchRenderJobResult.Completed(spec, AbsolutePath(spec.OutputPath), paths.Count, bytes)
                    with { Elapsed = stopwatch.Elapsed };
            }
            case BatchRenderOutputFormat.ContactSheet:
            {
                string written = await ContactSheetExporter.ExportContactSheetPngAsync(snapshot, spec.OutputPath, SheetOf(spec), cancellationToken)
                    .ConfigureAwait(false);
                onFrames(1, 1);
                return BatchRenderJobResult.Completed(spec, written, 1, new FileInfo(written).Length)
                    with { Elapsed = stopwatch.Elapsed };
            }
            default:
                // An MP4 job was refused at the top of this method and an undefined format before it, so nothing
                // can reach this line; it is here so the switch cannot fall through without a result.
                throw new NotSupportedException(VideoExecutorNote);
        }
    }

    /// <summary>
    /// The dry-run executor: resolves what the built-in executor would do for one job — the frames it would
    /// render, the path it would write — without rendering or creating anything. A job the real executor
    /// would refuse is refused here with the same message, so a dry run is a preview of the queue, not of an
    /// ideal one.
    /// </summary>
    private static Task<BatchRenderJobResult> DryRunExecutor(BatchRenderJobSpec spec, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var issues = new List<string>();
        if (spec.Format == BatchRenderOutputFormat.Mp4) issues.Add(VideoExecutorNote);
        var probe = ReadProbe(spec.ProjectPath);
        ValidateSpec(spec, probe, issues);
        if (issues.Count > 0)
        {
            return Task.FromResult(BatchRenderJobResult.Failed(spec, string.Join(" ", issues)) with { DryRun = true });
        }

        var manifest = probe.Manifest!;
        var timeline = manifest.Timeline!;
        int endFrame = spec.EndFrame == 0 ? timeline.DurationFrames : spec.EndFrame;
        int frames = spec.Format == BatchRenderOutputFormat.ContactSheet ? 1 : endFrame - spec.StartFrame;
        return Task.FromResult(
            BatchRenderJobResult.Completed(spec, AbsolutePath(spec.OutputPath), frames) with { DryRun = true });
    }

    /// <summary>One project read for validation, cached across the jobs that share it.</summary>
    private static Probe ProbeFor(string projectPath, Dictionary<string, Probe> cache)
    {
        string key = projectPath?.Trim() ?? "";
        if (cache.TryGetValue(key, out var cached)) return cached;
        var probe = ReadProbe(key);
        cache[key] = probe;
        return probe;
    }

    /// <summary>
    /// Reads just the manifest a job's project needs — not its images — and validates it the way loading
    /// does, so a dry run costs megabytes instead of the gigabyte a full decode of a large project costs.
    /// </summary>
    private static Probe ReadProbe(string projectPath)
    {
        if (string.IsNullOrWhiteSpace(projectPath))
            return Probe.Unreadable("ProjectPath is required: the absolute .comp folder to render.");
        if (!Path.IsPathRooted(projectPath))
            return Probe.Unreadable($"ProjectPath '{projectPath}' must be an absolute .comp folder path.");
        string folder;
        try
        {
            folder = Path.GetFullPath(projectPath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return Probe.Unreadable($"ProjectPath '{projectPath}' is not a usable path: {ex.Message}");
        }
        if (!Directory.Exists(folder)) return Probe.Unreadable($"The project folder '{folder}' does not exist.");
        if (!ProjectStore.IsProjectDirectory(folder))
            return Probe.Unreadable($"'{folder}' is not a .comp package: manifest.json is missing.");
        try
        {
            string manifestPath = Path.Combine(folder, ProjectStore.ManifestFileName);
            var info = new FileInfo(manifestPath);
            if (!info.Exists || info.Attributes.HasFlag(FileAttributes.Directory) || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                return Probe.Unreadable($"The project at '{folder}' has no readable manifest.json.");
            if (info.Length > Limits.ManifestMaxBytes)
                return Probe.Unreadable($"The project at '{folder}' exceeds the supported manifest size limit.");
            var manifest = ManifestJson.Deserialize(Encoding.UTF8.GetString(File.ReadAllBytes(manifestPath)));
            ProjectValidator.Validate(manifest);
            return Probe.Ok(manifest);
        }
        catch (ProjectFormatException ex)
        {
            return Probe.Unreadable($"The project at '{folder}' cannot be read: {ex.Message}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Probe.Unreadable($"The project at '{folder}' cannot be read: {ex.Message}");
        }
    }

    /// <summary>
    /// Everything a dry run checks about one job: the format, the output path, the resolution scale, the
    /// project behind the range, the range itself, and the grid or proxy size the job will render at.
    /// </summary>
    private static void ValidateSpec(BatchRenderJobSpec spec, Probe probe, List<string> issues)
    {
        if (!Enum.IsDefined(spec.Format))
            issues.Add($"Format '{(int)spec.Format}' is not a PNG sequence, a contact sheet or an MP4.");
        bool scaleUsable = double.IsFinite(spec.ResolutionScale) && spec.ResolutionScale > 0 && spec.ResolutionScale <= 1;
        if (!scaleUsable)
        {
            issues.Add(string.Create(CultureInfo.InvariantCulture,
                $"resolutionScale must be greater than 0 and at most 1; {spec.ResolutionScale} was requested."));
        }
        ValidateOutputPath(spec, issues);

        if (probe.Problem is { } problem)
        {
            issues.Add(problem);
            return;
        }

        var manifest = probe.Manifest!;
        var timeline = manifest.Timeline;
        if (timeline is null)
        {
            issues.Add("The project has no timeline, so there are no frames to render.");
            return;
        }
        if (timeline.DurationFrames < 1 || timeline.FramesPerSecond < 1)
        {
            issues.Add($"The timeline is {timeline.DurationFrames} frames at {timeline.FramesPerSecond} fps; "
                + "a render needs at least one frame at one frame per second.");
            return;
        }

        ValidateFrameRange(spec, timeline.DurationFrames, issues);
        if (!scaleUsable) return;

        switch (spec.Format)
        {
            case BatchRenderOutputFormat.PngSequence:
            {
                int maxSide = SequenceMaxSide(spec, manifest.Width, manifest.Height);
                if (maxSide is > 0 and < ContactSheetExporter.MinCellSide)
                {
                    issues.Add(string.Create(CultureInfo.InvariantCulture,
                        $"A {manifest.Width} × {manifest.Height} frame scaled by {spec.ResolutionScale} has a {maxSide}-pixel long edge, "
                        + $"below the {ContactSheetExporter.MinCellSide}-pixel minimum; raise resolutionScale."));
                }
                break;
            }
            case BatchRenderOutputFormat.ContactSheet:
            {
                try
                {
                    ContactSheetExporter.Validate(SheetOf(spec));
                }
                catch (ArgumentException ex)
                {
                    issues.Add("The contact sheet grid cannot be used: " + CleanArgumentMessage(ex));
                }
                break;
            }
        }
    }

    /// <summary>The destination itself: absolute, the right shape for the format, and not the wrong kind of entry on disk.</summary>
    private static void ValidateOutputPath(BatchRenderJobSpec spec, List<string> issues)
    {
        string path = spec.OutputPath;
        if (string.IsNullOrWhiteSpace(path))
        {
            issues.Add(spec.Format == BatchRenderOutputFormat.PngSequence
                ? "OutputPath is required: name the folder the PNG sequence is written into."
                : "OutputPath is required: name the file the job is written to.");
            return;
        }
        if (!Path.IsPathRooted(path))
        {
            issues.Add($"OutputPath '{path}' must be an absolute path.");
            return;
        }
        string full;
        try
        {
            full = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            issues.Add($"OutputPath '{path}' is not a usable path: {ex.Message}");
            return;
        }

        if (spec.Format == BatchRenderOutputFormat.PngSequence)
        {
            if (File.Exists(full)) issues.Add($"OutputPath '{full}' is a file; a PNG sequence writes one file per frame into a folder.");
            return;
        }
        if (Directory.Exists(full))
        {
            issues.Add($"OutputPath '{full}' is a folder; {Describe(spec.Format)} is written to a file.");
            return;
        }
        string expected = spec.Format switch
        {
            BatchRenderOutputFormat.ContactSheet => ".png",
            BatchRenderOutputFormat.Mp4 => ".mp4",
            _ => "",
        };
        if (expected.Length > 0 && !string.Equals(Path.GetExtension(full), expected, StringComparison.OrdinalIgnoreCase))
            issues.Add($"OutputPath '{full}' must end in {expected}; a {Describe(spec.Format)} job writes that file.");
    }

    /// <summary>
    /// The frame range as the timeline can satisfy it. <c>EndFrame</c> of 0 means "to the end of the
    /// timeline", the one value that is resolved from the project rather than read literally.
    /// </summary>
    private static void ValidateFrameRange(BatchRenderJobSpec spec, int durationFrames, List<string> issues)
    {
        int start = spec.StartFrame;
        int end = spec.EndFrame == 0 ? durationFrames : spec.EndFrame;
        if (start < 0)
            issues.Add($"startFrame must be zero or later; {start} was requested.");
        else if (start >= durationFrames)
            issues.Add($"startFrame {start} is past the end of the {durationFrames}-frame timeline.");

        if (spec.EndFrame < 0)
            issues.Add($"endFrame must be zero for the whole timeline or later than startFrame; {spec.EndFrame} was requested.");
        else if (end > durationFrames)
            issues.Add($"The timeline is {durationFrames} frames long, so endFrame cannot exceed it; {end} was requested.");
        else if (end <= start)
            issues.Add($"endFrame is exclusive and must be after startFrame ({start}); {end} was requested.");
    }

    /// <summary>
    /// The long edge a sequence frame is fitted to: 0 (the document's own size) at a full-scale job, otherwise
    /// the document's long edge multiplied by the job's scale and never below one pixel, so a frame that
    /// rounds away is reported by validation rather than written as a zero-sized image.
    /// </summary>
    private static int SequenceMaxSide(BatchRenderJobSpec spec, int width, int height) =>
        spec.ResolutionScale >= 1
            ? 0
            : Math.Max(1, (int)Math.Round(Math.Max(width, height) * spec.ResolutionScale, MidpointRounding.AwayFromZero));

    /// <summary>One job's own word for its format, for a message a person reads.</summary>
    private static string Describe(BatchRenderOutputFormat format) => format switch
    {
        BatchRenderOutputFormat.PngSequence => "a PNG sequence",
        BatchRenderOutputFormat.ContactSheet => "a contact sheet",
        BatchRenderOutputFormat.Mp4 => "an MP4",
        _ => "a render",
    };

    /// <summary>
    /// The grid a contact sheet job renders on, scaled to the job's resolution: the sheet's cells shrink with
    /// it, so the picture the job writes is the same layout at a smaller size rather than a crop.
    /// </summary>
    private static ContactSheetOptions SheetOf(BatchRenderJobSpec spec)
    {
        var options = spec.ContactSheet ?? new ContactSheetOptions();
        if (spec.ResolutionScale >= 1) return options;
        return options with
        {
            CellWidth = Scaled(options.CellWidth, spec.ResolutionScale),
            CellHeight = Scaled(options.CellHeight, spec.ResolutionScale),
        };

        static int Scaled(int side, double scale) => Math.Max(1, (int)Math.Round(side * scale, MidpointRounding.AwayFromZero));
    }

    /// <summary>
    /// An <see cref="ArgumentException"/>'s message without the framework's trailing "(Parameter 'x')",
    /// which names a parameter of a call the reader never made and, on a localized runtime, is not even in
    /// the same language as the sentence it follows.
    /// </summary>
    private static string CleanArgumentMessage(ArgumentException exception)
    {
        string message = exception.Message;
        int cut = message.LastIndexOf(" (Parameter", StringComparison.OrdinalIgnoreCase);
        return cut > 0 ? message[..cut] : message;
    }

    /// <summary>An absolute folder, refused rather than resolved against the server's working directory.</summary>
    private static string AbsoluteFolder(string path, string parameter)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("A job needs a ProjectPath: the absolute .comp folder to render.", parameter);
        if (!Path.IsPathRooted(path))
            throw new ArgumentException($"'{path}' must be an absolute folder path.", parameter);
        return Path.GetFullPath(path);
    }

    /// <summary>The job's destination as an absolute path, or the raw text when it cannot be resolved — a report may name what a caller typed.</summary>
    private static string AbsolutePath(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path;
        }
    }
}
