namespace WatchTracker.Api.Models;

/// <summary>
/// Where an assistant turn stands. The turn is saved as <see cref="Running"/>
/// when the question is sent and finished in place, so the conversation itself
/// says what happened to a reply: a page that was closed, a stopped reply or a
/// server restart all show in the transcript rather than as a lost job.
/// </summary>
public enum ReplyStatus
{
    /// <summary>A finished reply; also every turn saved before replies had a status.</summary>
    Done = 0,
    Running = 1,
    /// <summary>The reply failed or was stopped; the content says why.</summary>
    Error = 2
}
