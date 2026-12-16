using Microsoft.EntityFrameworkCore;
using WatchTracker.Api.Models;

namespace WatchTracker.Api.Services;

/// <summary>What a chat model is shown of the conversation so far.</summary>
public static class ReplyHistory
{
    /// <summary>
    /// Extra turns to read past the model's window, so that dropping failed
    /// exchanges still leaves a full window.
    /// </summary>
    public const int Slack = 10;

    /// <summary>
    /// The turns in order, without failed or unfinished replies and the
    /// questions they were for: the model should not read an error as
    /// something it said, nor answer a question twice.
    /// </summary>
    public static IEnumerable<T> Answered<T>(
        IReadOnlyList<T> turns,
        Func<T, bool> isReply,
        Func<T, ReplyStatus> status)
    {
        var kept = new List<T>(turns.Count);
        foreach (var turn in turns)
        {
            if (isReply(turn) && status(turn) != ReplyStatus.Done)
            {
                if (kept.Count > 0 && !isReply(kept[^1])) kept.RemoveAt(kept.Count - 1);
                continue;
            }

            kept.Add(turn);
        }

        return kept;
    }
}

/// <summary>What a failed reply says in the conversation.</summary>
public static class ReplyErrors
{
    public const string Stopped = "Stopped before it finished. Send the question again to retry.";
    public const string Abandoned = "This reply was never finished. Send the question again to retry.";
    public const string Restarted =
        "The server stopped while this reply was being written. Send the question again to retry.";
    public const string Unreachable =
        "Ollama could not be reached. Check the Ollama URL in Admin -> Settings and try again.";
    public const string Unexpected = "This reply failed unexpectedly. Check the server log for details.";

    /// <param name="ct">The token the work ran under: cancelled means it was stopped.</param>
    /// <param name="lifetime">Tells a server shutting down apart from a person pressing Stop.</param>
    public static string Describe(Exception ex, CancellationToken ct, IHostApplicationLifetime? lifetime) => ex switch
    {
        OperationCanceledException when lifetime?.ApplicationStopping.IsCancellationRequested == true => Restarted,
        OperationCanceledException when ct.IsCancellationRequested => Stopped,
        InvalidOperationException => ex.Message,
        HttpRequestException => Unreachable,
        _ => Unexpected
    };

    /// <summary>
    /// Marks every reply still running as interrupted. Run at startup: jobs live
    /// in memory, so a reply running when the server stopped will never finish.
    /// </summary>
    public static async Task<int> SweepInterruptedAsync(Data.AppDbContext db, CancellationToken ct = default)
    {
        var advisor = await db.AdvisorMessages
            .Where(m => m.Status == ReplyStatus.Running)
            .ExecuteUpdateAsync(set => set.SetProperty(m => m.Status, ReplyStatus.Error).SetProperty(m => m.Content, Restarted), ct);
        var style = await db.StyleMessages
            .Where(m => m.Status == ReplyStatus.Running)
            .ExecuteUpdateAsync(set => set.SetProperty(m => m.Status, ReplyStatus.Error).SetProperty(m => m.Content, Restarted), ct);
        return advisor + style;
    }
}
