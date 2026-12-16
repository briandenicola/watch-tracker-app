using WatchTracker.Api.DTOs;

namespace WatchTracker.Api.Services;

/// <summary>
/// Runs AI generation (collection review, candidate search, advisor replies)
/// outside the HTTP request that asked for it.
/// </summary>
/// <remarks>
/// A local model can take minutes, which is longer than a reverse proxy or a
/// phone will hold a connection open. When the generation was bound to the
/// request, a dropped connection cancelled the model call and threw the work
/// away. Here the request only starts the job; the job runs in its own scope
/// until it finishes, fails, or the app stops, and the result lands in the
/// database where the next GET finds it. The page learns the outcome by polling.
///
/// Status lives in memory. The app runs as a single container, and a restart
/// would kill the job anyway, so there is nothing a stored status would add.
/// </remarks>
public sealed class BackgroundAiJobs(
    IServiceScopeFactory scopeFactory,
    IHostApplicationLifetime lifetime,
    ILogger<BackgroundAiJobs> logger)
{
    private const string UnexpectedFailure =
        "Generation failed unexpectedly. Check the server log for details.";

    private const string Interrupted =
        "Generation was interrupted because the server stopped. Try again.";

    private readonly Lock gate = new();
    private readonly Dictionary<string, JobState> jobs = new(StringComparer.Ordinal);

    public static string ReviewKey(int userId) => $"review:{userId}";
    public static string CandidatesKey(int userId) => $"candidates:{userId}";
    public static string AdvisorKey(int userId, int sessionId) => $"advisor:{userId}:{sessionId}";

    /// <summary>
    /// Starts <paramref name="work"/> unless a job under the same key is still
    /// running. Returns false, and starts nothing, in that case.
    /// </summary>
    /// <param name="message">Optional text the job is about, such as the
    /// advisor question, so a page that reloads mid-job can still show it.</param>
    public bool TryStart(
        string key,
        string description,
        Func<IServiceProvider, CancellationToken, Task> work,
        string? message = null)
    {
        JobState job;
        lock (gate)
        {
            if (jobs.TryGetValue(key, out var existing) && existing.Running)
                return false;

            job = new JobState { Running = true, StartedAt = DateTime.UtcNow, Message = message };
            jobs[key] = job;
        }

        _ = Task.Run(() => RunAsync(key, description, job, work));
        return true;
    }

    public AiJobStatusDto? Get(string key)
    {
        lock (gate)
        {
            if (!jobs.TryGetValue(key, out var job)) return null;
            return new AiJobStatusDto
            {
                Running = job.Running,
                Error = job.Error,
                Message = job.Running ? job.Message : null,
                StartedAt = job.StartedAt,
                FinishedAt = job.FinishedAt
            };
        }
    }

    /// <summary>Completes when the job under <paramref name="key"/> finishes; for tests.</summary>
    public Task? Completion(string key)
    {
        lock (gate)
            return jobs.TryGetValue(key, out var job) ? job.Completion.Task : null;
    }

    private async Task RunAsync(
        string key,
        string description,
        JobState job,
        Func<IServiceProvider, CancellationToken, Task> work)
    {
        string? error = null;
        var stopping = lifetime.ApplicationStopping;
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            await work(scope.ServiceProvider, stopping);
        }
        catch (InvalidOperationException ex)
        {
            // The services throw this with a message written for the user, the
            // same one the endpoints used to return as a 400.
            error = ex.Message;
            logger.LogWarning("Background {Description} was rejected.", description);
            logger.LogDebug(ex, "Background {Description} ({Key}) was rejected.", description, key);
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            error = Interrupted;
            logger.LogWarning("Background {Description} was interrupted by shutdown.", description);
        }
        catch (Exception ex)
        {
            error = UnexpectedFailure;
            logger.LogError(ex, "Background {Description} ({Key}) failed.", description, key);
        }
        finally
        {
            lock (gate)
            {
                job.Running = false;
                job.Error = error;
                job.FinishedAt = DateTime.UtcNow;
            }
            job.Completion.TrySetResult();
        }
    }

    private sealed class JobState
    {
        public bool Running { get; set; }
        public string? Error { get; set; }
        public string? Message { get; init; }
        public DateTime StartedAt { get; init; }
        public DateTime? FinishedAt { get; set; }
        public TaskCompletionSource Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
