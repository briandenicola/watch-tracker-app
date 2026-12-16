using WatchTracker.Api.Authentication;

namespace WatchTracker.Api.Tests;

public class HubTicketStoreTests
{
    [Fact]
    public void A_ticket_names_its_user_for_its_whole_minute()
    {
        var time = new ManualTime();
        var store = new HubTicketStore(time);
        var ticket = store.Issue(7);

        Assert.True(store.TryValidate(ticket, out var userId));
        Assert.Equal(7, userId);

        // SignalR presents the same ticket to negotiate and to the transport.
        time.Advance(TimeSpan.FromSeconds(59));
        Assert.True(store.TryValidate(ticket, out _));
    }

    [Fact]
    public void A_ticket_expires()
    {
        var time = new ManualTime();
        var store = new HubTicketStore(time);
        var ticket = store.Issue(7);

        time.Advance(HubTicketStore.Lifetime);

        Assert.False(store.TryValidate(ticket, out _));
    }

    [Fact]
    public void An_unknown_ticket_is_refused() =>
        Assert.False(new HubTicketStore(new ManualTime()).TryValidate("forged", out _));

    [Fact]
    public void Tickets_are_unique() =>
        Assert.NotEqual(
            new HubTicketStore(TimeProvider.System).Issue(7),
            new HubTicketStore(TimeProvider.System).Issue(7));

    private sealed class ManualTime : TimeProvider
    {
        private DateTimeOffset now = new(2026, 12, 16, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan by) => now += by;
    }
}
