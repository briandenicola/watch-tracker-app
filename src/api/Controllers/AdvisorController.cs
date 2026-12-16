using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using WatchTracker.Api.DTOs;
using WatchTracker.Api.Services;

namespace WatchTracker.Api.Controllers;

[ApiController]
[Route("api/advisor")]
[Authorize]
public class AdvisorController(
    ICollectionAdvisorService advisor,
    BackgroundAiJobs jobs,
    ILogger<AdvisorController> logger) : ControllerBase
{
    private int UserId => int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    [HttpGet]
    [ProducesResponseType(typeof(AdvisorChatStateDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<AdvisorChatStateDto>> GetCurrent(CancellationToken ct) =>
        Ok(WithPendingReply(await advisor.GetCurrentStateAsync(UserId, ct)));

    [HttpGet("sessions/{sessionId:int}")]
    [ProducesResponseType(typeof(AdvisorChatStateDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<AdvisorChatStateDto>> GetSession(
        int sessionId,
        CancellationToken ct)
    {
        var state = await advisor.GetStateAsync(sessionId, UserId, ct);
        return state is null ? NotFound() : Ok(WithPendingReply(state));
    }

    [HttpPost("sessions")]
    [ProducesResponseType(typeof(AdvisorChatStateDto), StatusCodes.Status201Created)]
    public async Task<ActionResult<AdvisorChatStateDto>> StartSession(CancellationToken ct)
    {
        var state = await advisor.StartNewSessionAsync(UserId, ct);
        return CreatedAtAction(nameof(GetSession), new { sessionId = state.Session.Id }, state);
    }

    /// <summary>
    /// Saves the question with a running reply and answers at once; the reply is
    /// written in the background and saved in place, done or failed. The page
    /// waits on <c>pendingReply</c> (pushed over the job hub), then reads
    /// <see cref="GetSession"/>.
    /// A reply can take longer than a proxy or a phone keeps a request open, and
    /// when it was tied to the request a dropped connection threw it away.
    /// </summary>
    [HttpPost("sessions/{sessionId:int}/messages")]
    [EnableRateLimiting("collection-advisor")]
    [ProducesResponseType(typeof(AdvisorChatStateDto), StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<AdvisorChatStateDto>> SendMessage(
        int sessionId,
        SendAdvisorMessageDto dto,
        CancellationToken ct)
    {
        var userId = UserId;
        if (jobs.FindByScope(userId, SessionScope(sessionId)) is { Running: true })
            return StillAnswering();

        AdvisorReplyStart? begun;
        try
        {
            begun = await advisor.BeginReplyAsync(sessionId, userId, dto, ct);
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
        if (begun is null) return NotFound();

        var replyId = begun.ReplyId;
        var (job, started) = jobs.StartDiscardingResult(
            userId,
            "advisor-reply",
            (services, jobCt) => services
                .GetRequiredService<ICollectionAdvisorService>()
                .CompleteReplyAsync(replyId, userId, jobCt),
            SessionScope(sessionId),
            dto.Message.Trim());
        // Only a second send racing this one gets here; the next send marks
        // the reply saved above as never finished.
        if (!started) return StillAnswering();

        begun.State.PendingReply = job;
        return Accepted(begun.State);
    }

    private ConflictObjectResult StillAnswering()
    {
        logger.LogWarning("An advisor message arrived while a reply was still being generated.");
        return Conflict(new { error = "The advisor is still answering your last message. Wait for it to finish, or stop it." });
    }

    [HttpPut("messages/{messageId:int}/feedback")]
    [ProducesResponseType(typeof(AdvisorRecommendationFeedbackDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<AdvisorRecommendationFeedbackDto>> SaveFeedback(
        int messageId,
        SaveAdvisorFeedbackDto dto,
        CancellationToken ct)
    {
        var feedback = await advisor.SaveFeedbackAsync(messageId, UserId, dto, ct);
        return feedback is null ? NotFound() : Ok(feedback);
    }

    [HttpDelete("feedback/{feedbackId:int}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> RemoveFeedback(int feedbackId, CancellationToken ct) =>
        await advisor.RemoveFeedbackAsync(feedbackId, UserId, ct) ? NoContent() : NotFound();

    [HttpPost("messages/{messageId:int}/wishlist")]
    [ProducesResponseType(typeof(AdvisorWishlistActionResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(AdvisorWishlistActionResultDto), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<AdvisorWishlistActionResultDto>> AddToWishlist(
        int messageId,
        AdvisorRecommendationActionDto dto,
        CancellationToken ct)
    {
        var result = await advisor.AddToWishlistAsync(messageId, UserId, dto, ct);
        if (result is null) return NotFound();
        return result.Added
            ? Created($"/api/watches/{result.WatchId}", result)
            : Ok(result);
    }

    private static string SessionScope(int sessionId) => $"advisor:{sessionId}";

    private AdvisorChatStateDto WithPendingReply(AdvisorChatStateDto state)
    {
        state.PendingReply = jobs.FindByScope(UserId, SessionScope(state.Session.Id));
        return state;
    }
}
