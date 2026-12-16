using Microsoft.Extensions.Hosting;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using WatchTracker.Api.DTOs;
using WatchTracker.Api.Models;
using WatchTracker.Api.Services;

namespace WatchTracker.Api.Tests;

public class CollectionAdvisorServiceTests
{
    [Fact]
    public async Task A_failed_reply_is_saved_as_an_error_after_its_question()
    {
        await using var database = await TestDatabase.CreateAsync();
        var user = await AddOwnerAsync(database);
        var generator = new StubReplyGenerator { Failure = new InvalidOperationException("model failed") };
        var service = CreateService(database, generator);
        var session = await service.StartNewSessionAsync(user.Id);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.SendMessageAsync(
                session.Session.Id,
                user.Id,
                new SendAdvisorMessageDto { Message = "Help me" }));

        var state = await service.GetStateAsync(session.Session.Id, user.Id);
        Assert.Collection(
            state!.Session.Messages,
            question => Assert.Equal("Help me", question.Content),
            reply =>
            {
                Assert.Equal(ReplyStatus.Error, reply.Status);
                Assert.Equal("model failed", reply.Content);
            });
    }

    [Fact]
    public async Task Begin_shows_the_reply_running_until_it_is_completed()
    {
        await using var database = await TestDatabase.CreateAsync();
        var user = await AddOwnerAsync(database);
        var service = CreateService(database, new StubReplyGenerator());
        var session = await service.StartNewSessionAsync(user.Id);

        var begun = await service.BeginReplyAsync(
            session.Session.Id, user.Id, new SendAdvisorMessageDto { Message = "Help me" });

        Assert.Equal(ReplyStatus.Running, begun!.State.Session.Messages[^1].Status);
        await service.CompleteReplyAsync(begun.ReplyId, user.Id);
        var state = await service.GetStateAsync(session.Session.Id, user.Id);
        Assert.Equal(ReplyStatus.Done, state!.Session.Messages[^1].Status);
        Assert.Equal("Answer", state.Session.Messages[^1].Content);
    }

    [Fact]
    public async Task A_stopped_reply_says_it_was_stopped()
    {
        await using var database = await TestDatabase.CreateAsync();
        var user = await AddOwnerAsync(database);
        var generator = new StubReplyGenerator { WaitForCancel = true };
        var service = CreateService(database, generator);
        var session = await service.StartNewSessionAsync(user.Id);
        var begun = await service.BeginReplyAsync(
            session.Session.Id, user.Id, new SendAdvisorMessageDto { Message = "Help me" });
        using var stop = new CancellationTokenSource();

        var completing = service.CompleteReplyAsync(begun!.ReplyId, user.Id, stop.Token);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => completing);

        var reply = await database.Context.AdvisorMessages.AsNoTracking().SingleAsync(m => m.Id == begun.ReplyId);
        Assert.Equal(ReplyStatus.Error, reply.Status);
        Assert.Equal(ReplyErrors.Stopped, reply.Content);
    }

    [Fact]
    public async Task A_reply_stopped_before_it_starts_is_still_saved_as_stopped()
    {
        await using var database = await TestDatabase.CreateAsync();
        var user = await AddOwnerAsync(database);
        var service = CreateService(database, new StubReplyGenerator());
        var session = await service.StartNewSessionAsync(user.Id);
        var begun = await service.BeginReplyAsync(
            session.Session.Id, user.Id, new SendAdvisorMessageDto { Message = "Help me" });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.CompleteReplyAsync(begun!.ReplyId, user.Id, new CancellationToken(true)));

        var reply = await database.Context.AdvisorMessages.AsNoTracking().SingleAsync(m => m.Id == begun!.ReplyId);
        Assert.Equal(ReplyStatus.Error, reply.Status);
        Assert.Equal(ReplyErrors.Stopped, reply.Content);
    }

    [Fact]
    public async Task A_reply_cut_off_by_shutdown_says_the_server_stopped_not_that_it_was_stopped()
    {
        await using var database = await TestDatabase.CreateAsync();
        var user = await AddOwnerAsync(database);
        using var shutdown = new CancellationTokenSource();
        var service = CreateService(
            database, new StubReplyGenerator { WaitForCancel = true }, new StoppingLifetime(shutdown.Token));
        var session = await service.StartNewSessionAsync(user.Id);
        var begun = await service.BeginReplyAsync(
            session.Session.Id, user.Id, new SendAdvisorMessageDto { Message = "Help me" });

        var completing = service.CompleteReplyAsync(begun!.ReplyId, user.Id, shutdown.Token);
        shutdown.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => completing);

        var reply = await database.Context.AdvisorMessages.AsNoTracking().SingleAsync(m => m.Id == begun.ReplyId);
        Assert.Equal(ReplyErrors.Restarted, reply.Content);
    }

    [Fact]
    public async Task The_model_is_not_shown_failed_exchanges_or_the_question_twice()
    {
        await using var database = await TestDatabase.CreateAsync();
        var user = await AddOwnerAsync(database);
        var generator = new StubReplyGenerator();
        var service = CreateService(database, generator);
        var sessionId = (await service.StartNewSessionAsync(user.Id)).Session.Id;
        await service.SendMessageAsync(sessionId, user.Id, new SendAdvisorMessageDto { Message = "first" });
        generator.Failure = new InvalidOperationException("model failed");
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.SendMessageAsync(sessionId, user.Id, new SendAdvisorMessageDto { Message = "lost" }));
        generator.Failure = null;

        await service.SendMessageAsync(sessionId, user.Id, new SendAdvisorMessageDto { Message = "third" });

        Assert.Equal("third", generator.LastMessage);
        Assert.Equal(["first", "Answer"], generator.LastHistory!.Select(m => m.Content));
    }

    [Fact]
    public async Task A_restart_marks_running_replies_as_interrupted()
    {
        await using var database = await TestDatabase.CreateAsync();
        var user = await AddOwnerAsync(database);
        var service = CreateService(database, new StubReplyGenerator());
        var session = await service.StartNewSessionAsync(user.Id);
        var begun = await service.BeginReplyAsync(
            session.Session.Id, user.Id, new SendAdvisorMessageDto { Message = "Help me" });

        Assert.Equal(1, await ReplyErrors.SweepInterruptedAsync(database.Context));

        var reply = await database.Context.AdvisorMessages.AsNoTracking().SingleAsync(m => m.Id == begun!.ReplyId);
        Assert.Equal(ReplyStatus.Error, reply.Status);
        Assert.Equal(ReplyErrors.Restarted, reply.Content);
    }

    [Fact]
    public async Task A_new_question_closes_a_reply_nobody_is_writing()
    {
        await using var database = await TestDatabase.CreateAsync();
        var user = await AddOwnerAsync(database);
        var service = CreateService(database, new StubReplyGenerator());
        var sessionId = (await service.StartNewSessionAsync(user.Id)).Session.Id;
        var orphan = await service.BeginReplyAsync(sessionId, user.Id, new SendAdvisorMessageDto { Message = "a" });

        await service.SendMessageAsync(sessionId, user.Id, new SendAdvisorMessageDto { Message = "b" });

        var reply = await database.Context.AdvisorMessages.AsNoTracking().SingleAsync(m => m.Id == orphan!.ReplyId);
        Assert.Equal(ReplyStatus.Error, reply.Status);
        Assert.Equal(ReplyErrors.Abandoned, reply.Content);
    }

    [Fact]
    public async Task Successful_reply_persists_both_turns_and_structured_payload()
    {
        await using var database = await TestDatabase.CreateAsync();
        var user = TestDatabase.User("owner");
        database.Context.Users.Add(user);
        await database.Context.SaveChangesAsync();
        var generator = new StubReplyGenerator
        {
            Reply = new AdvisorGeneratedReply(
                "Answer",
                [
                    new AdvisorCitationDto
                    {
                        Title = "Source",
                        Url = "https://example.test",
                        Provider = "Test",
                        ObservedAt = DateTime.UtcNow
                    }
                ],
                [],
                ["What is your budget?"],
                [])
        };
        var service = CreateService(database, generator);
        var session = await service.StartNewSessionAsync(user.Id);

        var state = await service.SendMessageAsync(
            session.Session.Id,
            user.Id,
            new SendAdvisorMessageDto { Message = "Help me" });

        Assert.NotNull(state);
        Assert.Equal(2, state.Session.Messages.Count);
        Assert.Single(state.Session.Messages[1].Citations);
        Assert.Equal("What is your budget?", Assert.Single(state.Session.Messages[1].FollowUps));
    }

    [Fact]
    public async Task Session_access_is_scoped_to_its_owner()
    {
        await using var database = await TestDatabase.CreateAsync();
        var owner = TestDatabase.User("owner");
        var other = TestDatabase.User("other");
        database.Context.Users.AddRange(owner, other);
        await database.Context.SaveChangesAsync();
        var service = CreateService(database, new StubReplyGenerator());
        var session = await service.StartNewSessionAsync(owner.Id);

        var state = await service.GetStateAsync(session.Session.Id, other.Id);

        Assert.Null(state);
    }

    [Fact]
    public async Task Feedback_is_upserted_for_owned_persisted_recommendation()
    {
        await using var database = await TestDatabase.CreateAsync();
        var owner = TestDatabase.User("owner");
        var other = TestDatabase.User("other");
        database.Context.Users.AddRange(owner, other);
        await database.Context.SaveChangesAsync();
        var service = CreateService(database, new StubReplyGenerator());
        var message = await AddRecommendationAsync(database, service, owner.Id);
        var request = new SaveAdvisorFeedbackDto
        {
            Provider = "eBay",
            ProviderItemId = "item-1",
            Kind = AdvisorFeedbackKind.Helpful,
            Notes = "Good fit"
        };

        var denied = await service.SaveFeedbackAsync(message.Id, other.Id, request);
        var created = await service.SaveFeedbackAsync(message.Id, owner.Id, request);
        request.Kind = AdvisorFeedbackKind.NotInterested;
        var updated = await service.SaveFeedbackAsync(message.Id, owner.Id, request);
        var state = await service.GetStateAsync(message.SessionId, owner.Id);
        var deniedRemoval = await service.RemoveFeedbackAsync(created!.Id, other.Id);

        Assert.Null(denied);
        Assert.Equal(created.Id, updated!.Id);
        Assert.Equal(AdvisorFeedbackKind.NotInterested, updated.Kind);
        Assert.Single(await database.Context.AdvisorRecommendationFeedback.ToListAsync());
        Assert.False(deniedRemoval);
        Assert.Equal(
            AdvisorFeedbackKind.NotInterested,
            state!.Session.Messages.Single().RecommendationCards.Single().Feedback!.Kind);
        Assert.True(await service.RemoveFeedbackAsync(created.Id, owner.Id));
        Assert.Empty(await database.Context.AdvisorRecommendationFeedback.ToListAsync());
    }

    [Fact]
    public async Task Wishlist_action_uses_persisted_card_and_reports_duplicate()
    {
        await using var database = await TestDatabase.CreateAsync();
        var owner = TestDatabase.User("owner");
        var other = TestDatabase.User("other");
        database.Context.Users.AddRange(owner, other);
        await database.Context.SaveChangesAsync();
        var service = CreateService(database, new StubReplyGenerator());
        var message = await AddRecommendationAsync(database, service, owner.Id);
        var request = new AdvisorRecommendationActionDto
        {
            Provider = "eBay",
            ProviderItemId = "item-1"
        };

        var denied = await service.AddToWishlistAsync(message.Id, other.Id, request);
        var created = await service.AddToWishlistAsync(message.Id, owner.Id, request);
        var duplicate = await service.AddToWishlistAsync(message.Id, owner.Id, request);
        var watch = Assert.Single(await database.Context.Watches.ToListAsync());

        Assert.Null(denied);
        Assert.True(created!.Added);
        Assert.False(duplicate!.Added);
        Assert.Equal(created.WatchId, duplicate.WatchId);
        Assert.Equal("Hamilton", watch.Brand);
        Assert.Equal("Khaki Field", watch.Model);
        Assert.Equal(MovementType.Unknown, watch.MovementType);
        Assert.Equal("item-1", watch.MarketplaceItemId);
        Assert.Equal(995m, watch.PurchasePrice);
        Assert.Equal("USD", watch.MarketplaceCurrency);
        Assert.NotNull(watch.MarketplaceObservedAt);
    }

    [Fact]
    public async Task Wishlist_duplicate_is_caught_by_marketplace_provider_and_item()
    {
        await using var database = await TestDatabase.CreateAsync();
        var owner = await AddOwnerAsync(database);
        var service = CreateService(database, new StubReplyGenerator());
        var message = await AddRecommendationAsync(database, service, owner.Id);
        // Same listing, but nothing else about it matches: a different URL, and a
        // brand and model that would not collide on their own.
        await AddWishlistWatchAsync(database, owner.Id, w =>
        {
            w.Brand = "Tissot";
            w.Model = "PRX";
            w.LinkUrl = "https://example.test/somewhere-else";
            w.MarketplaceProvider = "ebay";
            w.MarketplaceItemId = "ITEM-1";
        });

        var result = await service.AddToWishlistAsync(message.Id, owner.Id, Request());

        Assert.False(result!.Added);
        Assert.Equal("This recommendation is already on your wishlist.", result.Message);
        Assert.Single(await database.Context.Watches.ToListAsync());
    }

    [Fact]
    public async Task Wishlist_duplicate_is_caught_by_normalized_url()
    {
        await using var database = await TestDatabase.CreateAsync();
        var owner = await AddOwnerAsync(database);
        var service = CreateService(database, new StubReplyGenerator());
        var message = await AddRecommendationAsync(database, service, owner.Id);
        // Only the URL matches, and only once the trailing slash is ignored.
        await AddWishlistWatchAsync(database, owner.Id, w =>
        {
            w.Brand = "Tissot";
            w.Model = "PRX";
            w.LinkUrl = "https://example.test/item-1/";
        });

        var result = await service.AddToWishlistAsync(message.Id, owner.Id, Request());

        Assert.False(result!.Added);
        Assert.Single(await database.Context.Watches.ToListAsync());
    }

    [Fact]
    public async Task Wishlist_duplicate_is_caught_by_brand_model_and_reference()
    {
        await using var database = await TestDatabase.CreateAsync();
        var owner = await AddOwnerAsync(database);
        var service = CreateService(database, new StubReplyGenerator());
        var message = await AddRecommendationAsync(database, service, owner.Id);
        // Neither the listing nor the URL matches; the same watch was recorded by
        // hand, spelled differently.
        await AddWishlistWatchAsync(database, owner.Id, w =>
        {
            w.Brand = "hamilton";
            w.Model = "khaki-field";
            w.Sku = "h70455533";
            w.LinkUrl = "https://example.test/somewhere-else";
        });

        var result = await service.AddToWishlistAsync(message.Id, owner.Id, Request());

        Assert.False(result!.Added);
        Assert.Single(await database.Context.Watches.ToListAsync());
    }

    [Fact]
    public async Task Wishlist_watch_that_differs_on_all_three_paths_is_added()
    {
        await using var database = await TestDatabase.CreateAsync();
        var owner = await AddOwnerAsync(database);
        var service = CreateService(database, new StubReplyGenerator());
        var message = await AddRecommendationAsync(database, service, owner.Id);
        await AddWishlistWatchAsync(database, owner.Id, w =>
        {
            w.Brand = "Tissot";
            w.Model = "PRX";
            w.LinkUrl = "https://example.test/somewhere-else";
            w.WishlistPriority = 4;
        });

        var result = await service.AddToWishlistAsync(message.Id, owner.Id, Request());

        Assert.True(result!.Added);
        Assert.Equal("Added to your wishlist.", result.Message);
        var added = await database.Context.Watches.SingleAsync(w => w.Id == result.WatchId);
        // Priority continues after the highest one already on the list.
        Assert.Equal(5, added.WishlistPriority);
        Assert.Equal("H70455533", added.Sku);
        Assert.Equal("https://example.test/item-1", added.LinkUrl);
        Assert.Equal("Added from a Collection Advisor recommendation.", added.Notes);
    }

    [Fact]
    public async Task Wishlist_duplicate_detection_ignores_another_users_watch()
    {
        await using var database = await TestDatabase.CreateAsync();
        var owner = await AddOwnerAsync(database);
        var stranger = TestDatabase.User("stranger");
        database.Context.Users.Add(stranger);
        await database.Context.SaveChangesAsync();
        var service = CreateService(database, new StubReplyGenerator());
        var message = await AddRecommendationAsync(database, service, owner.Id);
        await AddWishlistWatchAsync(database, stranger.Id, w =>
        {
            w.MarketplaceProvider = "eBay";
            w.MarketplaceItemId = "item-1";
            w.LinkUrl = "https://example.test/item-1";
        });

        var result = await service.AddToWishlistAsync(message.Id, owner.Id, Request());

        Assert.True(result!.Added);
    }

    private static AdvisorRecommendationActionDto Request() => new()
    {
        Provider = "eBay",
        ProviderItemId = "item-1"
    };

    private static async Task<User> AddOwnerAsync(TestDatabase database)
    {
        var owner = TestDatabase.User("owner");
        database.Context.Users.Add(owner);
        await database.Context.SaveChangesAsync();
        return owner;
    }

    private static async Task<Watch> AddWishlistWatchAsync(
        TestDatabase database,
        int userId,
        Action<Watch> customize)
    {
        var watch = new Watch
        {
            UserId = userId,
            Brand = "Placeholder",
            Model = "Placeholder",
            MovementType = MovementType.Unknown,
            IsWishList = true
        };
        customize(watch);
        database.Context.Watches.Add(watch);
        await database.Context.SaveChangesAsync();
        return watch;
    }

    private static async Task<AdvisorMessage> AddRecommendationAsync(
        TestDatabase database,
        CollectionAdvisorService service,
        int userId)
    {
        var state = await service.StartNewSessionAsync(userId);
        var card = new AdvisorRecommendationCardDto
        {
            Provider = "eBay",
            ProviderItemId = "item-1",
            Title = "Hamilton Khaki Field",
            Brand = "Hamilton",
            Model = "Khaki Field",
            ReferenceNumber = "H70455533",
            ItemUrl = "https://example.test/item-1",
            Price = 995m,
            Currency = "USD",
            ObservedAt = DateTime.UtcNow
        };
        var message = new AdvisorMessage
        {
            SessionId = state.Session.Id,
            Role = AdvisorMessageRole.Assistant,
            Content = "Recommendation",
            RecommendationCardsJson = JsonSerializer.Serialize(
                new[] { card },
                new JsonSerializerOptions(JsonSerializerDefaults.Web))
        };
        database.Context.AdvisorMessages.Add(message);
        await database.Context.SaveChangesAsync();
        return message;
    }

    private static CollectionAdvisorService CreateService(
        TestDatabase database,
        IAdvisorReplyGenerator generator,
        IHostApplicationLifetime? lifetime = null) =>
        new(
            database.Context,
            new CollectionProfileService(database.Context),
            generator,
            new RecommendationWishlistService(database.Context),
            lifetime);

    private sealed class StoppingLifetime(CancellationToken stopping) : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => CancellationToken.None;
        public CancellationToken ApplicationStopping => stopping;
        public CancellationToken ApplicationStopped => CancellationToken.None;
        public void StopApplication() { }
    }

    private sealed class StubReplyGenerator : IAdvisorReplyGenerator
    {
        public Exception? Failure { get; set; }
        public bool WaitForCancel { get; init; }
        public string? LastMessage { get; private set; }
        public IReadOnlyList<AdvisorMessage>? LastHistory { get; private set; }
        public AdvisorGeneratedReply Reply { get; set; } =
            new("Answer", [], [], [], []);

        public Task<bool> IsConfiguredAsync() => Task.FromResult(true);

        public Task<AdvisorGeneratedReply> GenerateAsync(
            int userId,
            CollectionProfileDto profile,
            IReadOnlyList<AdvisorMessage> history,
            string userMessage,
            CancellationToken ct = default)
        {
            LastMessage = userMessage;
            LastHistory = history;
            if (Failure is not null) return Task.FromException<AdvisorGeneratedReply>(Failure);
            if (WaitForCancel)
                return Task.Delay(Timeout.Infinite, ct).ContinueWith(_ => Reply, ct);
            return Task.FromResult(Reply);
        }
    }
}
