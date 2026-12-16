using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using WatchTracker.Api.DTOs;

namespace WatchTracker.Api.Services;

/// <summary>
/// Pushes background AI job updates to their owner. Clients only listen:
/// every message is <c>jobUpdated</c> with an <see cref="AiJobStatusDto"/>.
/// SignalR addresses each user by their NameIdentifier claim, so a connection
/// only ever hears about its own user's jobs.
/// </summary>
[Authorize]
public sealed class AiJobsHub : Hub
{
    public const string Path = "/hubs/jobs";
    public const string JobUpdated = "jobUpdated";
}

/// <summary>Tells a job's owner that it changed.</summary>
public interface IAiJobNotifier
{
    Task JobChangedAsync(int userId, AiJobStatusDto job);
}

public sealed class SignalRAiJobNotifier(IHubContext<AiJobsHub> hub) : IAiJobNotifier
{
    public Task JobChangedAsync(int userId, AiJobStatusDto job) =>
        hub.Clients
            .User(userId.ToString(CultureInfo.InvariantCulture))
            .SendAsync(AiJobsHub.JobUpdated, job);
}
