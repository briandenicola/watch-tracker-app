using System.ComponentModel;
using System.Security.Claims;
using System.Threading.RateLimiting;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using WatchTracker.Api.Authentication;
using WatchTracker.Api.DTOs;
using WatchTracker.Api.Models;
using WatchTracker.Api.Services;

namespace WatchTracker.Api.Mcp;

/// <summary>
/// The caller behind an MCP request: the key's owner and its scopes. Everything a
/// tool touches is scoped to <see cref="UserId"/>; no tool takes a user id.
/// </summary>
public class McpCaller(IHttpContextAccessor accessor)
{
    private ClaimsPrincipal Principal => accessor.HttpContext?.User
        ?? throw new McpException("No authenticated caller.");

    public int UserId => int.TryParse(Principal.FindFirstValue(ClaimTypes.NameIdentifier), out var id)
        ? id
        : throw new McpException("No authenticated caller.");

    public bool HasScope(string scope) =>
        ApiKeyScopes.Has(Principal.FindFirstValue(ApiKeyScopes.ClaimType), scope);

    /// <summary>Passes when the key has any one of the scopes; the first is the one named in the refusal.</summary>
    public void RequireScope(params string[] scopes)
    {
        if (!scopes.Any(HasScope))
            throw new McpException(
                $"This API key does not have the \"{scopes[0]}\" scope. Give it that access in Settings > API Keys.");
    }
}

/// <summary>
/// Which tools need more than the read scope. A key without the scope neither
/// sees the tool in its list nor can call it (each tool checks again itself).
/// </summary>
public static class McpToolScopes
{
    /// <summary>The scopes that open add_to_wishlist: its own narrow one, or full write.</summary>
    public static readonly string[] WishlistAdd = [ApiKeyScopes.Wishlist, ApiKeyScopes.Write];

    private static readonly (string[] AnyOf, HashSet<string> Tools)[] Scoped =
    [
        ([ApiKeyScopes.Agents], ToolNames(typeof(WatchTrackerAgentTools))),
        (WishlistAdd, ToolNames(typeof(WatchTrackerWriteTools)))
    ];

    public static HashSet<string> HiddenFrom(McpCaller caller) =>
        Scoped.Where(s => !s.AnyOf.Any(caller.HasScope)).SelectMany(s => s.Tools).ToHashSet();

    private static HashSet<string> ToolNames(Type type) =>
        type.GetMethods()
            .Select(m => m.GetCustomAttributes(typeof(McpServerToolAttribute), false)
                .Cast<McpServerToolAttribute>().FirstOrDefault()?.Name)
            .OfType<string>()
            .ToHashSet();
}

/// <summary>Caps how often one user can start an agent run, since each one drives the local model.</summary>
public static class McpAgentLimiter
{
    private static readonly PartitionedRateLimiter<int> Limiter =
        PartitionedRateLimiter.Create<int, int>(userId =>
            RateLimitPartition.GetFixedWindowLimiter(userId, _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 10,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));

    public static void Acquire(int userId)
    {
        using var lease = Limiter.AttemptAcquire(userId);
        if (!lease.IsAcquired)
            throw new McpException("Too many agent requests. Wait a minute before trying again.");
    }
}

/// <summary>
/// Caps how many wish list adds one user's keys can make, so an assistant that
/// has been misled (by a listing page, say) cannot bury the wish list in junk.
/// Counted per user, not per key, and only for calls that reach the database:
/// a refused scope or a bad argument does not use up the allowance.
/// </summary>
public sealed class McpWishlistLimiter : IDisposable
{
    public const int PerMinute = 10;

    private readonly PartitionedRateLimiter<int> limiter =
        PartitionedRateLimiter.Create<int, int>(userId =>
            RateLimitPartition.GetFixedWindowLimiter(userId, _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = PerMinute,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));

    public void Acquire(int userId)
    {
        using var lease = limiter.AttemptAcquire(userId);
        if (!lease.IsAcquired)
            throw new McpException(
                $"Too many wish list adds. The limit is {PerMinute} a minute; wait a minute before adding more.");
    }

    public void Dispose() => limiter.Dispose();
}

/// <summary>Read-only tools over the signed-in collector's own data.</summary>
[McpServerToolType]
public class WatchTrackerReadTools(
    McpCaller caller,
    IWatchCatalogService watches,
    IWatchWearLogService wearLogs,
    ICollectionProfileService profile,
    ICollectionReviewService review,
    IStyleAgentService style)
{
    private const int MaxPageSize = 50;

    [McpServerTool(Name = "list_watches", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("List watches in the active collection (not the wish list or retired watches), with each one's purchase date and price when recorded. Optionally filter by a case-insensitive text match on brand or model.")]
    public async Task<object> ListWatches(
        [Description("Optional text to match against brand or model.")] string? query = null,
        [Description("Page size, 1-50. Default 25.")] int limit = 25,
        [Description("Number of watches to skip. Default 0.")] int offset = 0,
        CancellationToken ct = default)
    {
        var all = (await watches.GetAllAsync(caller.UserId, includeDisposed: false, ct))
            .Where(w => !w.IsWishList && w.Disposition is null);
        return Page(all, query, limit, offset);
    }

    [McpServerTool(Name = "list_wishlist", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("List wish list watches in priority order. Optionally filter by brand or model text.")]
    public async Task<object> ListWishlist(
        [Description("Optional text to match against brand or model.")] string? query = null,
        [Description("Page size, 1-50. Default 25.")] int limit = 25,
        [Description("Number of watches to skip. Default 0.")] int offset = 0,
        CancellationToken ct = default)
    {
        var all = (await watches.GetAllAsync(caller.UserId, includeDisposed: false, ct))
            .Where(w => w.IsWishList && w.Disposition is null)
            .OrderBy(w => w.WishlistPriority ?? int.MaxValue)
            .ThenBy(w => w.Id);
        return Page(all, query, limit, offset);
    }

    [McpServerTool(Name = "get_watch", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Get every recorded detail for one watch (collection or wish list) by id, including its purchase date and price. Fields with no recorded value are left out.")]
    public async Task<WatchDto> GetWatch(
        [Description("The watch id from list_watches or list_wishlist.")] int id,
        CancellationToken ct = default) =>
        await watches.GetByIdAsync(id, caller.UserId, ct)
            ?? throw new McpException("Watch not found.");

    [McpServerTool(Name = "collection_profile", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Computed collection facts: coverage, gaps, redundancy, data quality, wear and wish list overlap. These are calculated by the app, not by a model.")]
    public async Task<CollectionProfileDto> CollectionProfile(CancellationToken ct = default) =>
        await profile.GetProfileAsync(caller.UserId, ct);

    [McpServerTool(Name = "list_wear_log", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Recent wear events, newest first.")]
    public async Task<object> ListWearLog(
        [Description("How many events to return, 1-100. Default 30.")] int limit = 30,
        CancellationToken ct = default)
    {
        var take = Math.Clamp(limit, 1, 100);
        var logs = (await wearLogs.GetWearLogsAsync(caller.UserId, ct))
            .OrderByDescending(l => l.WornDate)
            .Take(take)
            .Select(l => new
            {
                l.Id,
                l.WatchId,
                l.WatchBrand,
                l.WatchModel,
                l.WornDate,
                l.StartedAt,
                l.EndedAt,
                l.DurationMinutes
            })
            .ToList();
        return new { count = logs.Count, events = logs };
    }

    [McpServerTool(Name = "get_collection_review", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("The last stored collection review (strengths, weaknesses, recommendations, candidates) and whether it is out of date. Does not run the model; use generate_collection_review for that.")]
    public async Task<CollectionReviewStateDto> GetCollectionReview(CancellationToken ct = default) =>
        await review.GetStateAsync(caller.UserId, ct);

    [McpServerTool(Name = "get_style_memory", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("The outfits the Style Agent has recommended for one watch, with any Worked/Missed feedback.")]
    public async Task<object> GetStyleMemory(
        [Description("The watch id.")] int watchId,
        CancellationToken ct = default)
    {
        var state = await style.GetStateAsync(watchId, caller.UserId, ct)
            ?? throw new McpException("Watch not found.");
        return new { watchId, recommendations = state.Memory };
    }

    private static object Page(IEnumerable<WatchDto> source, string? query, int limit, int offset)
    {
        var filtered = string.IsNullOrWhiteSpace(query)
            ? source.ToList()
            : source.Where(w =>
                    w.Brand.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || w.Model.Contains(query, StringComparison.OrdinalIgnoreCase))
                .ToList();
        var items = filtered
            .Skip(Math.Max(0, offset))
            .Take(Math.Clamp(limit, 1, MaxPageSize))
            .Select(Summarize)
            .ToList();
        return new { total = filtered.Count, offset = Math.Max(0, offset), items };
    }

    private static object Summarize(WatchDto w) => new
    {
        w.Id,
        w.Brand,
        w.Model,
        movementType = w.MovementType.ToString(),
        w.Category,
        w.CaseSizeMm,
        w.CaseMaterial,
        w.DialColor,
        w.BandType,
        w.BandColor,
        w.BezelType,
        w.WaterResistance,
        w.PurchaseDate,
        w.PurchasePrice,
        w.CurrentResaleValue,
        w.TimesWorn,
        w.LastWornDate,
        w.IsWishList,
        w.WishlistPriority,
        w.LinkUrl
    };
}

/// <summary>
/// Tools that invoke the app's AI agents. Registered for every caller but refuse
/// keys without the agents scope, and are hidden from their tool list.
/// </summary>
[McpServerToolType]
public class WatchTrackerAgentTools(
    McpCaller caller,
    ICollectionAdvisorService advisor,
    ICollectionReviewService review,
    ICollectionReviewCandidateService candidates,
    IStyleAgentService style,
    IWatchRecommendationService recommendations)
{
    [McpServerTool(Name = "ask_collection_advisor", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = true)]
    [Description("Ask the Collection Advisor agent about gaps, overlap, brands, budgets or current listings. It may search the web and marketplaces. Replies carry cited sources and listing cards. Continues the user's current advisor conversation unless newConversation is true. Can take up to 90 seconds.")]
    public async Task<object> AskCollectionAdvisor(
        [Description("The question, up to 2000 characters.")] string message,
        [Description("Start a fresh conversation first. Default false.")] bool newConversation = false,
        CancellationToken ct = default)
    {
        Guard();
        if (string.IsNullOrWhiteSpace(message) || message.Length > 2000)
            throw new McpException("message must be 1-2000 characters.");

        return await Run(async () =>
        {
            var state = newConversation
                ? await advisor.StartNewSessionAsync(caller.UserId, ct)
                : await advisor.GetCurrentStateAsync(caller.UserId, ct);
            var result = await advisor.SendMessageAsync(
                state.Session.Id, caller.UserId, new SendAdvisorMessageDto { Message = message }, ct)
                ?? throw new McpException("The advisor conversation was not found.");
            var reply = result.Session.Messages.LastOrDefault(m => m.Role == AdvisorMessageRole.Assistant)
                ?? throw new McpException("The advisor did not produce a reply.");
            return (object)new
            {
                sessionId = result.Session.Id,
                reply = reply.Content,
                reply.Citations,
                reply.RecommendationCards,
                reply.FollowUps,
                reply.ToolActivity
            };
        });
    }

    [McpServerTool(Name = "generate_collection_review", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Run the Collection Review agent over the collection and wish list. Replaces the stored review. Needs at least two watches. Can take up to two minutes.")]
    public async Task<CollectionReviewStateDto> GenerateCollectionReview(CancellationToken ct = default)
    {
        Guard();
        return await Run(() => review.GenerateAsync(caller.UserId, ct));
    }

    [McpServerTool(Name = "find_review_candidates", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = true)]
    [Description("Run the Candidate Finder: search marketplaces for real listings that fill the gaps in the stored review. Requires generate_collection_review to have run first. Replaces the stored candidates. Can take up to three minutes.")]
    public async Task<CollectionReviewCandidatesDto> FindReviewCandidates(
        [Description("Optional maximum budget.")] decimal? budget = null,
        [Description("Three-letter currency code, required with a budget (e.g. USD).")] string? currency = null,
        CancellationToken ct = default)
    {
        Guard();
        if (budget is <= 0 or > 10_000_000)
            throw new McpException("budget must be between 1 and 10,000,000.");
        if (currency is not null && currency.Length != 3)
            throw new McpException("currency must be a three-letter code.");

        return await Run(() => candidates.GenerateAsync(
            caller.UserId, new GenerateCandidatesDto { Budget = budget, Currency = currency }, ct));
    }

    [McpServerTool(Name = "ask_style_agent", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Chat with the Style Agent about an outfit for one watch. It wants the occasion and weather before it commits to advice. Outfits it recommends are remembered against the watch.")]
    public async Task<object> AskStyleAgent(
        [Description("The watch id.")] int watchId,
        [Description("What you want to say, up to 2000 characters.")] string? message = null,
        [Description("The occasion, up to 200 characters.")] string? occasion = null,
        [Description("The weather, up to 200 characters.")] string? weather = null,
        CancellationToken ct = default)
    {
        Guard();
        if (message?.Length > 2000 || occasion?.Length > 200 || weather?.Length > 200)
            throw new McpException("message is limited to 2000 characters; occasion and weather to 200.");

        return await Run(async () =>
        {
            var state = await style.SendMessageAsync(
                watchId,
                caller.UserId,
                new SendStyleMessageDto { Message = message, Occasion = occasion, Weather = weather },
                ct) ?? throw new McpException("Watch not found.");
            var reply = state.Session.Messages.LastOrDefault(m => m.Role == StyleMessageRole.Assistant);
            return (object)new
            {
                watchId,
                reply = reply?.Content,
                recommendation = reply?.Recommendation,
                state.FollowUps
            };
        });
    }

    [McpServerTool(Name = "recommend_watch_for_outfit", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Ask the Outfit Recommender to pick a primary and a backup watch from the active collection for an outfit. Needs at least two watches.")]
    public async Task<WatchRecommendationDto> RecommendWatchForOutfit(
        [Description("The occasion, up to 100 characters.")] string occasion,
        [Description("Describe the outfit, up to 1500 characters.")] string outfitDescription,
        [Description("Optional colour palette, up to 200 characters.")] string? colorPalette = null,
        [Description("Optional weather, up to 200 characters.")] string? weather = null,
        [Description("Optional preferences, up to 500 characters.")] string? preferences = null,
        CancellationToken ct = default)
    {
        Guard();
        if (string.IsNullOrWhiteSpace(occasion) || occasion.Length > 100
            || string.IsNullOrWhiteSpace(outfitDescription) || outfitDescription.Length > 1500
            || colorPalette?.Length > 200 || weather?.Length > 200 || preferences?.Length > 500)
            throw new McpException("An argument is missing or longer than its limit.");

        return await Run(() => recommendations.RecommendAsync(
            new WatchRecommendationRequestDto
            {
                Occasion = occasion,
                OutfitDescription = outfitDescription,
                ColorPalette = colorPalette,
                Weather = weather,
                Preferences = preferences
            },
            caller.UserId,
            ct));
    }

    private void Guard()
    {
        caller.RequireScope(ApiKeyScopes.Agents);
        McpAgentLimiter.Acquire(caller.UserId);
    }

    // Services report user-safe reasons as InvalidOperationException (the REST
    // controllers turn them into a 400 with the message); do the same here.
    private static async Task<T> Run<T>(Func<Task<T>> action)
    {
        try
        {
            return await action();
        }
        catch (InvalidOperationException ex)
        {
            throw new McpException(ex.Message);
        }
    }
}

/// <summary>
/// Tools that change the collector's data. Registered for every caller but refuse
/// keys without the wishlist (or write) scope, and are hidden from their tool list.
/// </summary>
[McpServerToolType]
public class WatchTrackerWriteTools(
    McpCaller caller,
    IRecommendationWishlistService wishlist,
    McpWishlistLimiter limiter)
{
    public const string DefaultNote = "Added by an assistant over MCP.";

    [McpServerTool(Name = "add_to_wishlist", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Add a watch to the wish list, at the end of the priority order. Only call this when the user has asked for this watch to be added. If the wish list already has it (same link, or same brand and model), nothing is added and the existing watch id is returned with added=false. Limited to 10 calls a minute.")]
    public async Task<object> AddToWishlist(
        [Description("The brand, up to 200 characters.")] string brand,
        [Description("The model, up to 200 characters.")] string model,
        [Description("Optional reference number / SKU, up to 100 characters.")] string? referenceNumber = null,
        [Description("Optional http(s) link to a product page or listing, up to 2000 characters.")] string? linkUrl = null,
        [Description("Optional expected price.")] decimal? price = null,
        [Description("Three-letter currency code for the price (e.g. USD).")] string? currency = null,
        [Description("Optional note recorded on the watch, up to 2000 characters. Say why the user wants it.")] string? notes = null,
        CancellationToken ct = default)
    {
        caller.RequireScope(McpToolScopes.WishlistAdd);

        brand = brand?.Trim() ?? "";
        model = model?.Trim() ?? "";
        referenceNumber = string.IsNullOrWhiteSpace(referenceNumber) ? null : referenceNumber.Trim();
        linkUrl = string.IsNullOrWhiteSpace(linkUrl) ? null : linkUrl.Trim();
        currency = string.IsNullOrWhiteSpace(currency) ? null : currency.Trim().ToUpperInvariant();
        notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();

        if (brand.Length is 0 or > 200 || model.Length is 0 or > 200)
            throw new McpException("brand and model are required, up to 200 characters each.");
        if (referenceNumber?.Length > 100)
            throw new McpException("referenceNumber is limited to 100 characters.");
        if (linkUrl is not null
            && (linkUrl.Length > 2000
                || !Uri.TryCreate(linkUrl, UriKind.Absolute, out var uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)))
            throw new McpException("linkUrl must be an http or https address, up to 2000 characters.");
        if (price is < 0 or > 10_000_000)
            throw new McpException("price must be between 0 and 10,000,000.");
        if (currency is not null && (currency.Length != 3 || !currency.All(char.IsAsciiLetter)))
            throw new McpException("currency must be a three-letter code.");
        if (notes?.Length > 2000)
            throw new McpException("notes is limited to 2000 characters.");

        limiter.Acquire(caller.UserId);

        var result = await wishlist.AddWatchAsync(
            new AdvisorRecommendationCardDto
            {
                Title = $"{brand} {model}",
                Brand = brand,
                Model = model,
                ReferenceNumber = referenceNumber,
                ItemUrl = linkUrl,
                Price = price,
                Currency = price is null ? null : currency
            },
            caller.UserId,
            notes ?? DefaultNote,
            ct);

        // The service words its refusals for recommendation cards; say it plainly here.
        var message = result.Added
            ? "Added to the wish list."
            : result.Message.Contains("another watch", StringComparison.Ordinal)
                ? result.Message
                : "This watch is already on the wish list.";
        return new { added = result.Added, watchId = result.WatchId, message };
    }
}
