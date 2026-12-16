namespace WatchTracker.Api.Services;

/// <summary>
/// An optional cap on how long one AI job may run, set by an admin as
/// <c>AiTimeLimitMinutes</c>. Zero, the default, means no cap.
/// </summary>
/// <remarks>
/// AI work runs as a background job (see <see cref="BackgroundAiJobs"/>) and the
/// page hears the outcome over the job hub, so nobody waits on a request and a
/// slow model costs nothing but time. Each feature used to carry its own fixed
/// limit (90 to 180 seconds), and HttpClient its default 100, which failed a
/// slow local model on a long prompt for no benefit. They are gone.
///
/// What is left guards against a hung model rather than a slow one: a job with
/// no end holds its slot (one reply per conversation, one review per user)
/// until the server restarts. <see cref="Backstop"/> ends any single model call
/// that runs over an hour, and an admin who wants a tighter bound can set one.
/// </remarks>
public static class AiTimeLimit
{
    public const int DefaultMinutes = 0;
    public const int MaxMinutes = 60;

    /// <summary>
    /// The timeout on the HTTP clients that call Ollama: one call running past
    /// an hour means the model is stuck, not slow. It sits above the largest
    /// allowed limit so a configured limit is always what stops a job first,
    /// and it also bounds calls made outside a job, such as the scheduled
    /// resale refresh.
    /// </summary>
    public static readonly TimeSpan Backstop = TimeSpan.FromMinutes(MaxMinutes + 1);

    /// <summary>The configured limit, or null for none.</summary>
    public static async Task<TimeSpan?> ReadAsync(IAppSettingsService? settings)
    {
        var minutes = settings is null
            ? DefaultMinutes
            : await settings.GetIntAsync(AppSettingsService.Keys.AiTimeLimitMinutes, DefaultMinutes);
        return minutes <= 0 ? null : TimeSpan.FromMinutes(Math.Min(minutes, MaxMinutes));
    }
}
