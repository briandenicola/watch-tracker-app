using System.Text;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.Tokens;
using WatchTracker.Api.Authentication;
using WatchTracker.Api.Configuration;
using WatchTracker.Api.Data;
using WatchTracker.Api.Diagnostics;
using WatchTracker.Api.Services;
using WatchTracker.Api.Serialization;

var builder = WebApplication.CreateBuilder(args);

// Dynamic configuration source for runtime log-level changes
var dynamicConfigSource = new DynamicConfigurationSource();
((IConfigurationBuilder)builder.Configuration).Add(dynamicConfigSource);
builder.Services.AddSingleton(dynamicConfigSource.Provider);

builder.Services.AddControllers()
    .AddJsonOptions(o =>
    {
        o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
        o.JsonSerializerOptions.Converters.Add(new UtcDateTimeJsonConverter());
    });
builder.Services.AddOpenApi();
// Pushes background AI job updates. The keep-alive is short because a proxy
// that drops idle connections would otherwise end the socket between pings.
builder.Services.AddSignalR(o => o.KeepAliveInterval = TimeSpan.FromSeconds(5))
    .AddJsonProtocol(o =>
    {
        o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter());
        o.PayloadSerializerOptions.Converters.Add(new UtcDateTimeJsonConverter());
    });
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
builder.Services.AddHealthChecks()
    .AddCheck<DatabaseHealthCheck>("database", tags: ["ready"]);

builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseSqlite(builder.Configuration.GetConnectionString("DefaultConnection")
        ?? "Data Source=watchtracker.db"));

var dataProtectionKeyPath = builder.Configuration["DataProtection:KeyPath"]
    ?? Path.Combine(builder.Environment.ContentRootPath, "data", "keys");
Directory.CreateDirectory(dataProtectionKeyPath);
builder.Services.AddDataProtection()
    .PersistKeysToFileSystem(new DirectoryInfo(dataProtectionKeyPath));

// Validate JWT configuration at startup
var jwtKey = builder.Configuration["Jwt:Key"];
if (string.IsNullOrEmpty(jwtKey) || Encoding.UTF8.GetByteCount(jwtKey) < 32)
    throw new InvalidOperationException(
        "Jwt:Key must be configured and at least 32 bytes long. " +
        "Set it via appsettings.json, environment variable (Jwt__Key), or user secrets.");

builder.Services.AddAuthentication(options =>
    {
        options.DefaultScheme = "JwtOrApiKey";
        options.DefaultChallengeScheme = "JwtOrApiKey";
    })
    .AddJwtBearer(JwtBearerDefaults.AuthenticationScheme, options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = builder.Configuration["Jwt:Issuer"],
            ValidAudience = builder.Configuration["Jwt:Audience"],
            IssuerSigningKey = new SymmetricSecurityKey(
                Encoding.UTF8.GetBytes(jwtKey))
        };
    })
    .AddScheme<AuthenticationSchemeOptions, ApiKeyAuthenticationHandler>(
        ApiKeyAuthenticationHandler.SchemeName, null)
    .AddScheme<AuthenticationSchemeOptions, HubTicketAuthenticationHandler>(
        HubTicketAuthenticationHandler.SchemeName, null)
    .AddPolicyScheme("JwtOrApiKey", "JWT or API Key", options =>
    {
        options.ForwardDefaultSelector = context =>
        {
            if (context.Request.Headers.ContainsKey(ApiKeyAuthenticationHandler.HeaderName))
                return ApiKeyAuthenticationHandler.SchemeName;
            // The job hub signs in with a short-lived ticket, never the session JWT;
            // see HubTicketStore for why.
            if (context.Request.Path.StartsWithSegments(HubTicketAuthenticationHandler.HubPathPrefix))
                return HubTicketAuthenticationHandler.SchemeName;
            return JwtBearerDefaults.AuthenticationScheme;
        };
    });

builder.Services.AddAuthorization();

// Only explicitly configured proxy networks may supply client address or scheme.
builder.Services.Configure<ForwardedHeadersOptions>(options =>
    TrustedProxyNetworks.Configure(
        options,
        builder.Configuration["ForwardedHeaders:TrustedNetworks"]));

builder.Services.AddCors(options =>
{
    var originsValue = builder.Configuration.GetValue<string>("AllowedOrigins") ?? "http://localhost:5173";
    options.AddDefaultPolicy(policy =>
    {
        if (originsValue == "*")
        {
            policy.AllowAnyOrigin()
                .AllowAnyHeader()
                .AllowAnyMethod();
        }
        else
        {
            policy.WithOrigins(originsValue.Split(';', StringSplitOptions.RemoveEmptyEntries))
                .AllowAnyHeader()
                .AllowAnyMethod();
        }
    });
});

// Rate limiting for auth endpoints
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = (context, _) =>
    {
        var logger = context.HttpContext.RequestServices
            .GetRequiredService<ILoggerFactory>()
            .CreateLogger("RateLimiting");
        logger.LogWarning(
            "Request rejected by rate limiting for endpoint {Endpoint}.",
            context.HttpContext.GetEndpoint()?.DisplayName ?? "unknown");
        return ValueTask.CompletedTask;
    };

    options.AddPolicy("auth", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 10,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));

    // Shared links are the app's only unauthenticated surface, so the public
    // read is capped per IP — enough for a page and its refreshes, not enough
    // to walk the token space.
    options.AddPolicy("public-share", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 60,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));

    options.AddPolicy("style-agent", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 20,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));

    options.AddPolicy("resale-refresh", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 5,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));

    options.AddPolicy("price-scan", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: context.User.FindFirstValue(ClaimTypes.NameIdentifier)
                ?? context.Connection.RemoteIpAddress?.ToString()
                ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 5,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));

    options.AddPolicy("watch-recommendation", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 10,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));

    options.AddPolicy("wishlist-extraction", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: context.User.FindFirstValue(ClaimTypes.NameIdentifier)
                ?? context.Connection.RemoteIpAddress?.ToString()
                ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 10,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));

    options.AddPolicy("user-search", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: context.User.FindFirstValue(ClaimTypes.NameIdentifier)
                ?? context.Connection.RemoteIpAddress?.ToString()
                ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 30,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));

    // The most expensive call in the app: a whole-collection prompt plus a
    // model round trip, so the limit is deliberately the tightest here.
    options.AddPolicy("collection-review", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: context.User.FindFirstValue(ClaimTypes.NameIdentifier)
                ?? context.User.Identity?.Name
                ?? context.Connection.RemoteIpAddress?.ToString()
                ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 5,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));

    options.AddPolicy("collection-advisor", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: context.User.FindFirstValue(ClaimTypes.NameIdentifier)
                ?? context.User.Identity?.Name
                ?? context.Connection.RemoteIpAddress?.ToString()
                ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 20,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));

    options.AddPolicy("mcp", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: context.User.FindFirstValue(ClaimTypes.NameIdentifier)
                ?? context.Connection.RemoteIpAddress?.ToString()
                ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 60,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));
});

builder.Services.AddHttpClient();
builder.Services.AddScoped<IWatchCatalogService, WatchCatalogService>();
builder.Services.AddScoped<IWatchWearLogService, WatchWearLogService>();
builder.Services.AddScoped<IWatchDispositionService, WatchDispositionService>();
builder.Services.AddScoped<IWishlistService, WishlistService>();
builder.Services.AddScoped<IStorageSlotService, StorageSlotService>();
builder.Services.AddScoped<IResaleValueService, ResaleValueService>();
builder.Services.AddScoped<ICollectionProfileService, CollectionProfileService>();
builder.Services.AddScoped<IRecommendationWishlistService, RecommendationWishlistService>();
builder.Services.AddScoped<ICollectionAdvisorService, CollectionAdvisorService>();
// AI work outlives the request that starts it; updates go out over the job hub.
builder.Services.AddSingleton<BackgroundAiJobs>();
builder.Services.AddSingleton<IAiJobNotifier, SignalRAiJobNotifier>();
builder.Services.TryAddSingleton(TimeProvider.System);
builder.Services.AddSingleton<HubTicketStore>();
// Clients that call Ollama do not time out: the work runs as a job its owner can
// stop (see OllamaTimeouts). HttpClient's default 100 seconds used to cut a slow
// local model off long before it finished.
builder.Services.AddHttpClient<ICollectionReviewService, CollectionReviewService>()
    .ConfigureHttpClient(c => c.Timeout = OllamaTimeouts.Interactive);
builder.Services.AddHttpClient<ICollectionReviewCandidateService, CollectionReviewCandidateService>()
    .ConfigureHttpClient(c => c.Timeout = OllamaTimeouts.Interactive);
builder.Services.AddScoped<IAdvisorToolService, AdvisorToolService>();
builder.Services.AddSingleton<IUploadStorage, UploadStorage>();
builder.Services.AddScoped<UploadLayoutMigrator>();
builder.Services.AddScoped<IWatchImageService, WatchImageService>();
builder.Services.AddScoped<IDataImportService, DataImportService>();
builder.Services.AddScoped<IExternalDataImportService, ExternalDataImportService>();
builder.Services.AddScoped<IWatchShareService, WatchShareService>();
builder.Services.AddScoped<IWishlistShareService, WishlistShareService>();
builder.Services.AddSingleton<IBackgroundRemovalService, BackgroundRemovalService>();
builder.Services.AddScoped<IAuthService, AuthService>();
builder.Services.AddScoped<IOidcService, OidcService>();
builder.Services.AddScoped<IAppSettingsService, AppSettingsService>();
builder.Services.AddScoped<IAdminService, AdminService>();
builder.Services.AddScoped<IApiKeyService, ApiKeyService>();
builder.Services.AddScoped<ILabelService, LabelService>();
builder.Services.AddScoped<ILifestoreRecordsService, LifestoreRecordsService>();
builder.Services.AddScoped<ISavedViewService, SavedViewService>();

builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<WatchTracker.Api.Mcp.McpCaller>();
builder.Services.AddSingleton<WatchTracker.Api.Mcp.McpWishlistLimiter>();
var mcpJson = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)
{
    TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver(),
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
};
mcpJson.Converters.Add(new JsonStringEnumConverter());
builder.Services.AddMcpServer()
    .WithHttpTransport(o => o.Stateless = true)
    .WithTools<WatchTracker.Api.Mcp.WatchTrackerReadTools>(mcpJson)
    .WithTools<WatchTracker.Api.Mcp.WatchTrackerAgentTools>(mcpJson)
    .WithTools<WatchTracker.Api.Mcp.WatchTrackerWriteTools>(mcpJson)
    .WithRequestFilters(f => f.AddListToolsFilter(next => async (ctx, ct) =>
    {
        var result = await next(ctx, ct);
        var caller = ctx.Services?.GetService<WatchTracker.Api.Mcp.McpCaller>();
        if (caller is not null)
        {
            var hidden = WatchTracker.Api.Mcp.McpToolScopes.HiddenFrom(caller);
            result.Tools = result.Tools.Where(t => !hidden.Contains(t.Name)).ToList();
        }
        return result;
    }));
builder.Services.AddHttpClient<IWatchAnalysisService, WatchAnalysisService>()
    .ConfigureHttpClient(c => c.Timeout = OllamaTimeouts.Interactive);
builder.Services.AddHttpClient<IWishlistExtractionService, WishlistExtractionService>()
    .ConfigureHttpClient(c => c.Timeout = OllamaTimeouts.Interactive);
// Fetches whatever page a watch links to, so the analysis can read a spec sheet
// instead of guessing. Its handler refuses to connect to anything but a public
// address — see ProductPageReader for why that lives on the handler.
builder.Services.AddHttpClient<IProductPageReader, ProductPageReader>()
    .ConfigureHttpClient(c => c.Timeout = TimeSpan.FromSeconds(10))
    .ConfigurePrimaryHttpMessageHandler(() => ProductPageReader.CreateHandler());
builder.Services.AddHttpClient("RemoteImage")
    .ConfigureHttpClient(c => c.Timeout = TimeSpan.FromSeconds(15))
    .ConfigurePrimaryHttpMessageHandler(() => ProductPageReader.CreateHandler());
builder.Services.AddHttpClient<IStyleAgentService, StyleAgentService>()
    .ConfigureHttpClient(c => c.Timeout = OllamaTimeouts.Interactive);
builder.Services.AddHttpClient<IWatchRecommendationService, WatchRecommendationService>()
    .ConfigureHttpClient(c => c.Timeout = OllamaTimeouts.Interactive);
builder.Services.AddHttpClient<IAdvisorReplyGenerator, AdvisorReplyGenerator>()
    .ConfigureHttpClient(c => c.Timeout = OllamaTimeouts.Interactive);
builder.Services.AddHttpClient("WatchPatrol")
    .ConfigureHttpClient(c => c.Timeout = TimeSpan.FromSeconds(20))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddScoped<IWatchPatrolConnectionService, WatchPatrolConnectionService>();
builder.Services.AddScoped<IWatchPatrolMcpClient, WatchPatrolMcpClient>();
builder.Services.AddScoped<WatchPatrolAdvisorTools>();
builder.Services.AddHttpClient<IWebSearchClient, BraveSearchClient>()
    .ConfigureHttpClient(c => c.Timeout = TimeSpan.FromSeconds(20));
builder.Services.AddHttpClient<IWebSearchClient, SearXngSearchClient>()
    .ConfigureHttpClient(c => c.Timeout = TimeSpan.FromSeconds(20));
builder.Services.AddHttpClient<ISearXngTestClient, SearXngSearchClient>()
    .ConfigureHttpClient(c => c.Timeout = TimeSpan.FromSeconds(20));
builder.Services.AddHttpClient<IResaleValueEstimator, WebSearchOllamaResaleValueEstimator>()
    .ConfigureHttpClient(c => c.Timeout = OllamaTimeouts.Unattended);
builder.Services.AddHttpClient("EbayToken")
    .ConfigureHttpClient(c => c.Timeout = TimeSpan.FromSeconds(20));
builder.Services.AddSingleton<IEbayTokenProvider, EbayTokenProvider>();
builder.Services.AddHttpClient<IEbayBrowseClient, EbayBrowseClient>()
    .ConfigureHttpClient(c => c.Timeout = TimeSpan.FromSeconds(20));
builder.Services.AddScoped<IMarketplaceSearchClient>(
    services => services.GetRequiredService<IEbayBrowseClient>());
builder.Services.AddScoped<IMarketplaceSearchClient, CatalogMarketplaceSearchClient>();
builder.Services.AddScoped<IResaleValueEstimator, EbayResaleValueEstimator>();
builder.Services.AddScoped<IResaleValueRefreshService, ResaleValueRefreshService>();
builder.Services.AddHostedService<ResaleValueRefreshBackgroundService>();
builder.Services.AddSingleton<ISiteCatalog, SiteCatalog>();
builder.Services.AddScoped<PriceAlertService>();
builder.Services.AddScoped<IPriceAlertService>(services =>
    services.GetRequiredService<PriceAlertService>());
builder.Services.AddScoped<IPriceAlertEvaluator>(services =>
    services.GetRequiredService<PriceAlertService>());
builder.Services.AddScoped<IWishlistPriceScanner, WishlistPriceScanner>();
builder.Services.AddHostedService<PriceScanBackgroundService>();
builder.Services.AddSingleton<IBackgroundTaskQueue, BackgroundTaskQueue>();
builder.Services.AddHostedService<QueuedHostedService>();

var app = builder.Build();

// Must be first middleware for correct scheme/host resolution behind proxies
app.UseForwardedHeaders();
app.UseExceptionHandler();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseCors();
app.UseAuthentication();
app.UseMiddleware<ApiKeyReadOnlyMiddleware>();
app.UseRateLimiter();

// Uploads live in per-user subdirectories under this root; the file provider
// serves them at /uploads/{userId}/{fileName}.
var uploadsDir = app.Services.GetRequiredService<IUploadStorage>().RootPath;
Directory.CreateDirectory(uploadsDir);
app.UseStaticFiles(new StaticFileOptions
{
    FileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(uploadsDir),
    RequestPath = "/uploads"
});

// Serve the React SPA from wwwroot
app.UseDefaultFiles();
app.UseStaticFiles();

app.UseAuthorization();

// MCP is for API keys only (never browser JWTs), off until an admin enables it.
app.Use(async (context, next) =>
{
    if (!context.Request.Path.StartsWithSegments("/api/mcp"))
    {
        await next();
        return;
    }

    var principal = context.User;
    if (principal.Identity?.IsAuthenticated != true)
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return;
    }

    if (!ApiKeyScopes.Has(principal.FindFirstValue(ApiKeyScopes.ClaimType), ApiKeyScopes.Read))
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return;
    }

    var settings = context.RequestServices.GetRequiredService<IAppSettingsService>();
    if (!string.Equals(await settings.GetAsync("McpServerEnabled"), "true", StringComparison.OrdinalIgnoreCase))
    {
        context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        await context.Response.WriteAsJsonAsync(new { error = "The MCP server is disabled. An admin can enable it in Admin > Settings." });
        return;
    }

    if (context.Request.ContentLength > 128 * 1024)
    {
        context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
        return;
    }

    var limiterFeature = context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>();
    if (limiterFeature is { IsReadOnly: false })
        limiterFeature.MaxRequestBodySize = 128 * 1024;

    await next();
});

app.MapControllers();
app.MapHub<AiJobsHub>(AiJobsHub.Path);
app.MapMcp("/api/mcp").RequireAuthorization().RequireRateLimiting("mcp");
app.MapHealthChecks("/health/live", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions
{
    Predicate = _ => false
}).AllowAnonymous();
app.MapHealthChecks("/health/ready", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions
{
    Predicate = check => check.Tags.Contains("ready")
}).AllowAnonymous();

// A share link answers with JSON when asked, so the same URL works for a person
// and for a script: /s/<token>?format=json. Anything else falls through to the
// SPA, which renders the page.
app.MapGet("/s/{token}", async (
        string token,
        [FromQuery] string? format,
        IWatchShareService shares,
        IWebHostEnvironment environment,
        CancellationToken ct) =>
    {
        if (!string.Equals(format, "json", StringComparison.OrdinalIgnoreCase))
        {
            var webRoot = environment.WebRootPath;
            if (string.IsNullOrEmpty(webRoot)) return Results.NotFound();

            var indexPath = Path.Combine(webRoot, "index.html");
            return File.Exists(indexPath)
                ? Results.File(indexPath, "text/html")
                : Results.NotFound();
        }

        var watch = await shares.ViewAsync(token, ct);
        return watch is null
            ? Results.NotFound(new { error = "This share link is not available." })
            : Results.Ok(watch);
    })
    .RequireRateLimiting("public-share")
    .AllowAnonymous();

// The wish list link answers with JSON on the same terms as a watch link.
app.MapGet("/w/{token}", async (
        string token,
        [FromQuery] string? format,
        IWishlistShareService shares,
        IWebHostEnvironment environment,
        CancellationToken ct) =>
    {
        if (!string.Equals(format, "json", StringComparison.OrdinalIgnoreCase))
        {
            var webRoot = environment.WebRootPath;
            if (string.IsNullOrEmpty(webRoot)) return Results.NotFound();

            var indexPath = Path.Combine(webRoot, "index.html");
            return File.Exists(indexPath)
                ? Results.File(indexPath, "text/html")
                : Results.NotFound();
        }

        var wishlist = await shares.ViewAsync(token, ct);
        return wishlist is null
            ? Results.NotFound(new { error = "This share link is not available." })
            : Results.Ok(wishlist);
    })
    .RequireRateLimiting("public-share")
    .AllowAnonymous();

// SPA fallback — serve index.html for client-side routes
app.MapFallbackToFile("index.html");

// Apply pending migrations on startup
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    await db.Database.MigrateAsync();

    // Replies are written by in-memory jobs, so one saved as running when the
    // server stopped will never finish; say so in the conversation.
    var interrupted = await ReplyErrors.SweepInterruptedAsync(db);
    if (interrupted > 0)
        app.Logger.LogWarning("Marked {Count} unfinished chat replies as interrupted by the restart.", interrupted);

    // Relocate uploads written before images were stored per user
    await scope.ServiceProvider.GetRequiredService<UploadLayoutMigrator>().MigrateAsync();

    // Seed the runtime log level. The dynamic provider outranks every other
    // configuration source, so seeding it from the settings default made LOG_LEVEL
    // in the environment a no-op: only a level an admin actually saved should win.
    var storedLogLevel = (await db.AppSettings.FindAsync(AppSettingsService.Keys.LogLevel))?.Value;
    var configuredLogLevel = app.Configuration[RuntimeLogLevel.DefaultKey];
    var dynConfig = scope.ServiceProvider.GetRequiredService<DynamicConfigurationProvider>();
    RuntimeLogLevel.Apply(dynConfig, storedLogLevel ?? configuredLogLevel);
}

app.Run();
