using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using WatchTracker.Api.DTOs;
using WatchTracker.Api.Services;

namespace WatchTracker.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize]
public class RecommendationsController(
    BackgroundAiJobs jobs) : ControllerBase
{
    private int UserId => int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    /// <summary>
    /// Starts a recommendation in the background and answers 202 with the job.
    /// The recommendation arrives as the job's result, pushed over the job hub.
    /// </summary>
    [HttpPost("outfit")]
    [EnableRateLimiting("watch-recommendation")]
    [ProducesResponseType(typeof(AiJobStatusDto), StatusCodes.Status202Accepted)]
    public ActionResult<AiJobStatusDto> RecommendForOutfit(WatchRecommendationRequestDto request)
    {
        var userId = UserId;
        var (job, _) = jobs.Start(
            userId,
            "outfit-recommendation",
            (services, ct) => services
                .GetRequiredService<IWatchRecommendationService>()
                .RecommendAsync(request, userId, ct));
        return Accepted(job);
    }
}
