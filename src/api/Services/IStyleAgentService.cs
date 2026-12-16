using WatchTracker.Api.DTOs;

namespace WatchTracker.Api.Services;

public interface IStyleAgentService
{
    /// <summary>The current conversation and remembered recommendations for a watch.</summary>
    Task<StyleChatStateDto?> GetStateAsync(int watchId, int userId, CancellationToken ct = default);

    /// <summary>Sends a turn to the agent and returns the updated conversation; for callers that wait, such as MCP.</summary>
    Task<StyleChatStateDto?> SendMessageAsync(int watchId, int userId, SendStyleMessageDto dto, CancellationToken ct = default);

    /// <summary>
    /// Saves the turn and a running reply, and returns at once. Null when the
    /// watch is not the user's. The caller makes sure no reply is being written
    /// for the watch; one still marked running is marked failed.
    /// </summary>
    Task<StyleReplyStart?> BeginReplyAsync(int watchId, int userId, SendStyleMessageDto dto, CancellationToken ct = default);

    /// <summary>
    /// Writes the reply <see cref="BeginReplyAsync"/> started. On failure the reply
    /// is saved as an error saying why, and the exception is rethrown.
    /// </summary>
    Task CompleteReplyAsync(int replyId, int userId, CancellationToken ct = default);

    /// <summary>Starts a fresh conversation. Remembered recommendations are kept.</summary>
    Task<StyleChatStateDto?> StartNewSessionAsync(int watchId, int userId, CancellationToken ct = default);

    /// <summary>Records whether a remembered recommendation worked out.</summary>
    Task<StyleRecommendationDto?> RecordFeedbackAsync(
        int watchId, int recommendationId, int userId, StyleFeedbackDto dto, CancellationToken ct = default);

    /// <summary>Drops a recommendation from the agent's memory.</summary>
    Task<bool> ForgetRecommendationAsync(int watchId, int recommendationId, int userId, CancellationToken ct = default);
}

/// <summary>The reply that was started, and the conversation showing it running.</summary>
public record StyleReplyStart(int ReplyId, StyleChatStateDto State);
