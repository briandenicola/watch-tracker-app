using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WatchTracker.Api.Authentication;
using WatchTracker.Api.DTOs;
using WatchTracker.Api.Services;

namespace WatchTracker.Api.Controllers;

/// <summary>Background AI jobs: their status, and access to the hub that pushes it.</summary>
[ApiController]
[Route("api/jobs")]
[Authorize]
public class JobsController(BackgroundAiJobs jobs, HubTicketStore tickets) : ControllerBase
{
    private int UserId => int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    /// <summary>
    /// A job and, once finished, its result. Pushes arrive over the hub; this is
    /// for a page that was asleep or disconnected when the job finished.
    /// </summary>
    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(AiJobStatusDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult<AiJobStatusDto> Get(Guid id)
    {
        var job = jobs.Get(UserId, id);
        return job is null ? NotFound() : Ok(job);
    }

    /// <summary>
    /// Asks a running job to stop. AI work has no time limit, so this is how one
    /// that is taking too long ends; it finishes with an error saying it was
    /// stopped, pushed like any other finish. Stopping a finished job does nothing.
    /// </summary>
    [HttpPost("{id:guid}/stop")]
    [ProducesResponseType(typeof(AiJobStatusDto), StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult<AiJobStatusDto> Stop(Guid id)
    {
        var job = jobs.Stop(UserId, id);
        return job is null ? NotFound() : Accepted(job);
    }

    /// <summary>A one-minute ticket for opening the job hub; see <see cref="HubTicketStore"/>.</summary>
    [HttpPost("hub-ticket")]
    [ProducesResponseType(typeof(HubTicketDto), StatusCodes.Status200OK)]
    public ActionResult<HubTicketDto> IssueHubTicket() =>
        Ok(new HubTicketDto { Ticket = tickets.Issue(UserId) });
}
