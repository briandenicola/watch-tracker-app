namespace WatchTracker.Api.Services;

/// <summary>
/// How long the HTTP clients that call Ollama wait for an answer.
/// </summary>
/// <remarks>
/// AI work a person starts runs as a background job (see <see cref="BackgroundAiJobs"/>)
/// and the page hears the outcome over the job hub, so nobody waits on a request
/// and a slow model costs nothing but time. Those calls have no time limit: the
/// person stops a job that is taking too long. HttpClient's default 100 seconds,
/// and the fixed 90 to 180 second limits each feature used to carry, failed a slow
/// local model on a long prompt for no benefit.
/// </remarks>
public static class OllamaTimeouts
{
    /// <summary>For calls made from a job someone can stop.</summary>
    public static readonly TimeSpan Interactive = Timeout.InfiniteTimeSpan;

    /// <summary>
    /// For the resale estimator, which the scheduled refresh also calls with
    /// nobody watching to press Stop: one call running past an hour means the
    /// model is stuck, not slow.
    /// </summary>
    public static readonly TimeSpan Unattended = TimeSpan.FromHours(1);
}
