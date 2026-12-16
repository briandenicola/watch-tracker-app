using WatchTracker.Api.DTOs;

namespace WatchTracker.Api.Services;

/// <summary>
/// Runs AI work (reviews, advisor and style replies, analysis, extraction,
/// recommendations, resale refreshes) outside the HTTP request that asked for it.
/// </summary>
/// <remarks>
/// A local model can take minutes, which is longer than a reverse proxy or a
/// phone will hold a connection open. When the work was bound to the request, a
/// dropped connection cancelled the model call and threw the result away. Here
/// the request only starts a job and answers 202 with its id; the job runs in its
/// own scope until it finishes, fails, or the app stops. Each change is pushed to
/// the owner through <see cref="IAiJobNotifier"/>, and the job stays readable by
/// id for a while so a page that missed the push can still collect the result.
///
/// Jobs live in memory. The app runs as a single container, and a restart kills
/// the work anyway, so there is nothing a stored job would add.
/// </remarks>
public sealed class BackgroundAiJobs(
    IServiceScopeFactory scopeFactory,
    IHostApplicationLifetime lifetime,
    IAiJobNotifier notifier,
    ILogger<BackgroundAiJobs> logger)
{
    /// <summary>How long a finished job, and its result, stays readable.</summary>
    public static readonly TimeSpan Retention = TimeSpan.FromHours(1);

    private const string UnexpectedFailure =
        "This failed unexpectedly. Check the server log for details.";

    private const string Unreachable =
        "A service this needed could not be reached. Check the Ollama URL in Admin -> Settings and try again.";

    private const string Interrupted =
        "This was interrupted because the server stopped. Try again.";

    /// <summary>The error a job stopped by its owner finishes with.</summary>
    public const string StoppedMessage = "Stopped before it finished.";

    private readonly Lock gate = new();
    private readonly Dictionary<Guid, JobState> jobs = [];
    private readonly Dictionary<(int UserId, string Scope), Guid> latestByScope = [];

    /// <param name="userId">The owner; only they can read the job or hear about it.</param>
    /// <param name="kind">What the work is, for the client and the log.</param>
    /// <param name="scope">
    /// Optional key for work that must not run twice at once, such as one reply
    /// per conversation. A start while one under the same scope runs returns that
    /// job with <c>Started</c> false and starts nothing.
    /// </param>
    /// <param name="message">What the job was asked, shown while it runs.</param>
    public (AiJobStatusDto Job, bool Started) Start<T>(
        int userId,
        string kind,
        Func<IServiceProvider, CancellationToken, Task<T>> work,
        string? scope = null,
        string? message = null) =>
        StartCore(userId, kind, scope, message, async (services, ct) => await work(services, ct));

    /// <summary>
    /// Starts work whose result is read back from the page's own state rather
    /// than from the job, so the job does not carry a copy of it.
    /// </summary>
    public (AiJobStatusDto Job, bool Started) StartDiscardingResult(
        int userId,
        string kind,
        Func<IServiceProvider, CancellationToken, Task> work,
        string? scope = null,
        string? message = null) =>
        StartCore(userId, kind, scope, message, async (services, ct) =>
        {
            await work(services, ct);
            return null;
        });

    /// <summary>The job, if it belongs to <paramref name="userId"/>.</summary>
    public AiJobStatusDto? Get(int userId, Guid id)
    {
        lock (gate)
            return jobs.TryGetValue(id, out var job) && job.UserId == userId ? job.ToDto(true) : null;
    }

    /// <summary>
    /// The latest job under <paramref name="scope"/>, without its result: for a
    /// page that reads its own state and wants to know whether work is pending.
    /// </summary>
    public AiJobStatusDto? FindByScope(int userId, string scope)
    {
        lock (gate)
        {
            return latestByScope.TryGetValue((userId, scope), out var id)
                && jobs.TryGetValue(id, out var job)
                    ? job.ToDto(false)
                    : null;
        }
    }

    /// <summary>
    /// Asks a running job of <paramref name="userId"/> to stop. AI work has no
    /// time limit, so this is how a job that is taking too long ends. Returns the
    /// job, still running until the work notices; null when there is no such job.
    /// </summary>
    public AiJobStatusDto? Stop(int userId, Guid id)
    {
        CancellationTokenSource? stop;
        AiJobStatusDto dto;
        lock (gate)
        {
            if (!jobs.TryGetValue(id, out var job) || job.UserId != userId) return null;
            stop = job.Running ? job.Stop : null;
            dto = job.ToDto(false);
        }

        try
        {
            stop?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // It finished between the check and the cancel.
        }

        return dto;
    }

    /// <summary>Completes when the job finishes; for tests.</summary>
    public Task? Completion(Guid id)
    {
        lock (gate)
            return jobs.TryGetValue(id, out var job) ? job.Completion.Task : null;
    }

    private (AiJobStatusDto Job, bool Started) StartCore(
        int userId,
        string kind,
        string? scope,
        string? message,
        Func<IServiceProvider, CancellationToken, Task<object?>> work)
    {
        JobState job;
        AiJobStatusDto started;
        lock (gate)
        {
            Prune();
            if (scope is not null
                && latestByScope.TryGetValue((userId, scope), out var existingId)
                && jobs.TryGetValue(existingId, out var existing)
                && existing.Running)
                return (existing.ToDto(false), false);

            job = new JobState
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                Kind = kind,
                Message = message,
                StartedAt = DateTime.UtcNow,
                Running = true,
                // Made here, not when the work starts, so a Stop that arrives
                // before the work is scheduled still reaches it.
                Stop = CancellationTokenSource.CreateLinkedTokenSource(lifetime.ApplicationStopping)
            };
            jobs[job.Id] = job;
            if (scope is not null) latestByScope[(userId, scope)] = job.Id;
            started = job.ToDto(false);
        }

        _ = Task.Run(() => RunAsync(job, work));
        return (started, true);
    }

    private async Task RunAsync(JobState job, Func<IServiceProvider, CancellationToken, Task<object?>> work)
    {
        await NotifyAsync(job);

        string? error = null;
        object? result = null;
        var stopping = lifetime.ApplicationStopping;
        using var stop = job.Stop!;
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            result = await work(scope.ServiceProvider, stop.Token);
        }
        catch (InvalidOperationException ex)
        {
            // The services throw this with a message written for the user, the
            // same one the endpoints used to return as a 400.
            error = ex.Message;
            logger.LogWarning("Background {Kind} job was rejected.", job.Kind);
            logger.LogDebug(ex, "Background {Kind} job {JobId} was rejected.", job.Kind, job.Id);
        }
        catch (HttpRequestException ex)
        {
            error = Unreachable;
            logger.LogWarning(ex, "Background {Kind} job could not reach a service.", job.Kind);
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            error = Interrupted;
            logger.LogWarning("Background {Kind} job was interrupted by shutdown.", job.Kind);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            error = StoppedMessage;
            logger.LogInformation("Background {Kind} job was stopped by its owner.", job.Kind);
        }
        catch (Exception ex)
        {
            error = UnexpectedFailure;
            logger.LogError(ex, "Background {Kind} job {JobId} failed.", job.Kind, job.Id);
        }

        lock (gate)
        {
            job.Running = false;
            job.Stop = null;
            job.Error = error;
            job.Result = error is null ? result : null;
            job.FinishedAt = DateTime.UtcNow;
        }

        // How long real work takes on this model, for choosing one.
        logger.LogInformation(
            "Background {Kind} job {Outcome} after {DurationSeconds:0.0} s.",
            job.Kind,
            error is null ? "finished" : "failed",
            (job.FinishedAt.Value - job.StartedAt).TotalSeconds);

        await NotifyAsync(job);
        job.Completion.TrySetResult();
    }

    private async Task NotifyAsync(JobState job)
    {
        AiJobStatusDto dto;
        lock (gate) dto = job.ToDto(true);
        try
        {
            await notifier.JobChangedAsync(job.UserId, dto);
        }
        catch (Exception ex)
        {
            // A missed push is recovered by the client reading the job by id.
            logger.LogWarning(ex, "Could not push an update for background {Kind} job.", job.Kind);
        }
    }

    private void Prune()
    {
        var cutoff = DateTime.UtcNow - Retention;
        foreach (var (id, job) in jobs.Where(j => j.Value.FinishedAt < cutoff).ToList())
        {
            jobs.Remove(id);
            foreach (var key in latestByScope.Where(s => s.Value == id).Select(s => s.Key).ToList())
                latestByScope.Remove(key);
        }
    }

    private sealed class JobState
    {
        public Guid Id { get; init; }
        public int UserId { get; init; }
        public required string Kind { get; init; }
        public string? Message { get; init; }
        public DateTime StartedAt { get; init; }
        public bool Running { get; set; }
        public string? Error { get; set; }
        public object? Result { get; set; }
        public DateTime? FinishedAt { get; set; }
        /// <summary>Cancels the work; null once it has finished.</summary>
        public CancellationTokenSource? Stop { get; set; }

        public TaskCompletionSource Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public AiJobStatusDto ToDto(bool withResult) => new()
        {
            Id = Id,
            Kind = Kind,
            Running = Running,
            Error = Error,
            Message = Running ? Message : null,
            Result = withResult ? Result : null,
            StartedAt = StartedAt,
            FinishedAt = FinishedAt
        };
    }
}
