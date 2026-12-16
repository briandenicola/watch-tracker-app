using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using WatchTracker.Api.DTOs;
using WatchTracker.Api.Services;

namespace WatchTracker.Api.Controllers;

/// <summary>The style agent chat for a single watch.</summary>
[ApiController]
[Route("api/watches/{watchId:int}/style")]
[Authorize]
public class StyleController(
    IStyleAgentService styleAgent,
    BackgroundAiJobs jobs,
    ILogger<StyleController> logger) : ControllerBase
{
    private int UserId => int.Parse(
        User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    [HttpGet]
    [ProducesResponseType(typeof(StyleChatStateDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<StyleChatStateDto>> GetState(int watchId, CancellationToken ct)
    {
        var state = await styleAgent.GetStateAsync(watchId, UserId, ct);
        return state is null ? NotFound() : Ok(WithPendingReply(watchId, state));
    }

    /// <summary>
    /// Saves the turn with a running reply and answers at once; the reply is
    /// written in the background and saved in place, done or failed. The page
    /// waits on <c>pendingReply</c> (pushed over the job hub) and then reads
    /// <see cref="GetState"/>, so a reply slower than the proxy's timeout is no
    /// longer lost.
    /// </summary>
    [HttpPost("messages")]
    [EnableRateLimiting("style-agent")]
    [ProducesResponseType(typeof(StyleChatStateDto), StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<StyleChatStateDto>> SendMessage(
        int watchId, SendStyleMessageDto dto, CancellationToken ct)
    {
        var userId = UserId;
        if (jobs.FindByScope(userId, Scope(watchId)) is { Running: true })
            return StillAnswering();

        StyleReplyStart? begun;
        try
        {
            begun = await styleAgent.BeginReplyAsync(watchId, userId, dto, ct);
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
        if (begun is null) return NotFound();

        var replyId = begun.ReplyId;
        var (job, started) = jobs.StartDiscardingResult(
            userId,
            "style-reply",
            (services, jobCt) => services
                .GetRequiredService<IStyleAgentService>()
                .CompleteReplyAsync(replyId, userId, jobCt),
            Scope(watchId),
            string.IsNullOrWhiteSpace(dto.Message) ? null : dto.Message.Trim());
        // Only a second send racing this one gets here; the next send marks
        // the reply saved above as never finished.
        if (!started) return StillAnswering();

        begun.State.PendingReply = job;
        return Accepted(begun.State);
    }

    private ConflictObjectResult StillAnswering()
    {
        logger.LogWarning("A style agent message arrived while a reply was still being generated.");
        return Conflict(new { error = "The style agent is still answering. Wait for it to finish, or stop it." });
    }

    [HttpPost("sessions")]
    [ProducesResponseType(typeof(StyleChatStateDto), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<StyleChatStateDto>> StartNewSession(int watchId, CancellationToken ct)
    {
        var state = await styleAgent.StartNewSessionAsync(watchId, UserId, ct);
        return state is null
            ? NotFound()
            : CreatedAtAction(nameof(GetState), new { watchId }, state);
    }

    [HttpPost("recommendations/{recommendationId:int}/feedback")]
    [ProducesResponseType(typeof(StyleRecommendationDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<StyleRecommendationDto>> RecordFeedback(
        int watchId, int recommendationId, StyleFeedbackDto dto, CancellationToken ct)
    {
        var recommendation = await styleAgent.RecordFeedbackAsync(watchId, recommendationId, UserId, dto, ct);
        return recommendation is null ? NotFound() : Ok(recommendation);
    }

    [HttpDelete("recommendations/{recommendationId:int}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ForgetRecommendation(int watchId, int recommendationId, CancellationToken ct)
    {
        var forgotten = await styleAgent.ForgetRecommendationAsync(watchId, recommendationId, UserId, ct);
        return forgotten ? NoContent() : NotFound();
    }

    private static string Scope(int watchId) => $"style:{watchId}";

    private StyleChatStateDto WithPendingReply(int watchId, StyleChatStateDto state)
    {
        state.PendingReply = jobs.FindByScope(UserId, Scope(watchId));
        return state;
    }
}
