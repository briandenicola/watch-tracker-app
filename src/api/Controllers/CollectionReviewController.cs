using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using WatchTracker.Api.DTOs;
using WatchTracker.Api.Services;

namespace WatchTracker.Api.Controllers;

[ApiController]
[Route("api/collection/review")]
[Authorize]
public class CollectionReviewController(
    ICollectionReviewService review,
    ICollectionReviewCandidateService candidates,
    BackgroundAiJobs jobs) : ControllerBase
{
    private int UserId => int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    /// <summary>
    /// Whether a review can be generated, the stored one when there is one, and
    /// where any background generation stands. A user who has never run one
    /// still needs the configured flag, so this answers with state rather than
    /// nothing.
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(CollectionReviewStateDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<CollectionReviewStateDto>> GetLatest(CancellationToken ct) =>
        Ok(await StateAsync(ct));

    /// <summary>
    /// Starts a review in the background and answers at once. A local model can
    /// take minutes, longer than a proxy or a phone keeps a request open, so the
    /// page polls <see cref="GetLatest"/> for the result instead of waiting here.
    /// Asking again while one is running joins it rather than starting another.
    /// </summary>
    [HttpPost]
    [EnableRateLimiting("collection-review")]
    [ProducesResponseType(typeof(CollectionReviewStateDto), StatusCodes.Status202Accepted)]
    public async Task<ActionResult<CollectionReviewStateDto>> Generate(CancellationToken ct)
    {
        var userId = UserId;
        jobs.TryStart(
            BackgroundAiJobs.ReviewKey(userId),
            "collection review",
            (services, jobCt) => services
                .GetRequiredService<ICollectionReviewService>()
                .GenerateAsync(userId, jobCt));
        return Accepted(await StateAsync(ct));
    }

    /// <summary>
    /// Starts a search for buyable watches filling the gaps the stored review
    /// identified. Runs in the background for the same reason as the review.
    /// </summary>
    [HttpPost("candidates")]
    [EnableRateLimiting("collection-review")]
    [ProducesResponseType(typeof(CollectionReviewStateDto), StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<CollectionReviewStateDto>> GenerateCandidates(
        GenerateCandidatesDto dto,
        CancellationToken ct)
    {
        // Checked here because it is cheap and the user should hear it at once,
        // not one poll later.
        if (dto.Budget is not null && string.IsNullOrWhiteSpace(dto.Currency))
            return BadRequest(new { error = "A budget needs a currency to go with it." });

        var userId = UserId;
        jobs.TryStart(
            BackgroundAiJobs.CandidatesKey(userId),
            "candidate search",
            (services, jobCt) => services
                .GetRequiredService<ICollectionReviewCandidateService>()
                .GenerateAsync(userId, dto, jobCt));
        return Accepted(await StateAsync(ct));
    }

    private async Task<CollectionReviewStateDto> StateAsync(CancellationToken ct)
    {
        var state = await review.GetStateAsync(UserId, ct);
        state.ReviewJob = jobs.Get(BackgroundAiJobs.ReviewKey(UserId));
        state.CandidatesJob = jobs.Get(BackgroundAiJobs.CandidatesKey(UserId));
        return state;
    }

    [HttpPost("candidates/wishlist")]
    [ProducesResponseType(typeof(AdvisorWishlistActionResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(AdvisorWishlistActionResultDto), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<AdvisorWishlistActionResultDto>> AddCandidateToWishlist(
        CandidateWishlistActionDto dto,
        CancellationToken ct)
    {
        var result = await candidates.AddToWishlistAsync(UserId, dto, ct);
        if (result is null) return NotFound();
        return result.Added
            ? Created($"/api/watches/{result.WatchId}", result)
            : Ok(result);
    }
}
