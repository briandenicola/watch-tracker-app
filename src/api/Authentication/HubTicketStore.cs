using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace WatchTracker.Api.Authentication;

/// <summary>
/// Short-lived tickets that let a browser open the job hub.
/// </summary>
/// <remarks>
/// A browser cannot set headers on a WebSocket, so SignalR sends its token in
/// the query string, and the request log records full URLs. Sending the session
/// JWT there would write a working credential into the log. A ticket instead
/// lasts a minute and opens nothing but the hub; SignalR asks for a fresh one
/// each time it connects or reconnects.
/// </remarks>
public sealed class HubTicketStore(TimeProvider time)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(60);

    private readonly ConcurrentDictionary<string, (int UserId, DateTimeOffset Expires)> tickets =
        new(StringComparer.Ordinal);

    public string Issue(int userId)
    {
        var now = time.GetUtcNow();
        foreach (var expired in tickets.Where(t => t.Value.Expires <= now))
            tickets.TryRemove(expired.Key, out _);

        var ticket = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        tickets[ticket] = (userId, now + Lifetime);
        return ticket;
    }

    /// <summary>
    /// The user a ticket was issued to, while it is in date. A ticket is good
    /// for its whole minute, since SignalR presents it to negotiate and then
    /// again to the transport.
    /// </summary>
    public bool TryValidate(string ticket, out int userId)
    {
        userId = 0;
        if (!tickets.TryGetValue(ticket, out var entry)) return false;
        if (entry.Expires <= time.GetUtcNow())
        {
            tickets.TryRemove(ticket, out _);
            return false;
        }

        userId = entry.UserId;
        return true;
    }
}
