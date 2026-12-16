using WatchTracker.Api.DTOs;

namespace WatchTracker.Api.Services;

public interface ICollectionAdvisorService
{
    Task<AdvisorChatStateDto> GetCurrentStateAsync(int userId, CancellationToken ct = default);
    Task<AdvisorChatStateDto?> GetStateAsync(int sessionId, int userId, CancellationToken ct = default);
    Task<AdvisorChatStateDto> StartNewSessionAsync(int userId, CancellationToken ct = default);
    /// <summary>Asks and answers in one go; for callers that wait, such as MCP.</summary>
    Task<AdvisorChatStateDto?> SendMessageAsync(
        int sessionId,
        int userId,
        SendAdvisorMessageDto dto,
        CancellationToken ct = default);

    /// <summary>
    /// Saves the question and a running reply, and returns at once. Null when
    /// the session is not the user's. The caller makes sure no reply is being
    /// written for the session; one still marked running is marked failed.
    /// </summary>
    Task<AdvisorReplyStart?> BeginReplyAsync(
        int sessionId,
        int userId,
        SendAdvisorMessageDto dto,
        CancellationToken ct = default);

    /// <summary>
    /// Writes the reply <see cref="BeginReplyAsync"/> started. On failure the
    /// reply is saved as an error saying why, and the exception is rethrown.
    /// </summary>
    Task CompleteReplyAsync(int replyId, int userId, CancellationToken ct = default);
    Task<AdvisorRecommendationFeedbackDto?> SaveFeedbackAsync(
        int messageId,
        int userId,
        SaveAdvisorFeedbackDto dto,
        CancellationToken ct = default);
    Task<bool> RemoveFeedbackAsync(
        int feedbackId,
        int userId,
        CancellationToken ct = default);
    Task<AdvisorWishlistActionResultDto?> AddToWishlistAsync(
        int messageId,
        int userId,
        AdvisorRecommendationActionDto dto,
        CancellationToken ct = default);
}

/// <summary>The reply that was started, and the conversation showing it running.</summary>
public record AdvisorReplyStart(int ReplyId, AdvisorChatStateDto State);
