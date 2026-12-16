namespace WatchTracker.Api.DTOs;

/// <summary>
/// Where a background AI generation stands. The page polls for this after
/// starting one, so a dropped connection no longer loses the result.
/// </summary>
public class AiJobStatusDto
{
    public bool Running { get; set; }

    /// <summary>Why the last run failed, written for the user. Null on success.</summary>
    public string? Error { get; set; }

    /// <summary>What the running job was asked, such as the advisor question.</summary>
    public string? Message { get; set; }

    public DateTime StartedAt { get; set; }
    public DateTime? FinishedAt { get; set; }
}
