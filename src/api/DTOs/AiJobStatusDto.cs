namespace WatchTracker.Api.DTOs;

/// <summary>
/// Where a background AI job stands. Pushed to the owner over the job hub as it
/// changes, and readable at <c>GET /api/jobs/{id}</c> for a page that missed it.
/// </summary>
public class AiJobStatusDto
{
    public Guid Id { get; set; }

    /// <summary>What kind of work this is, e.g. <c>collection-review</c>.</summary>
    public required string Kind { get; set; }

    public bool Running { get; set; }

    /// <summary>Why the job failed, written for the user. Null on success.</summary>
    public string? Error { get; set; }

    /// <summary>What the running job was asked, such as the advisor question.</summary>
    public string? Message { get; set; }

    /// <summary>
    /// What the job produced, for work whose result is not stored anywhere else
    /// (an analysis, an extraction, a recommendation). Null while running, on
    /// failure, and wherever the job is read as part of a page's own state.
    /// </summary>
    public object? Result { get; set; }

    public DateTime StartedAt { get; set; }
    public DateTime? FinishedAt { get; set; }
}

public class HubTicketDto
{
    public required string Ticket { get; set; }
}
