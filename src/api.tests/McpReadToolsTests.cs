using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using WatchTracker.Api.Authentication;
using WatchTracker.Api.Mcp;
using WatchTracker.Api.Models;
using WatchTracker.Api.Services;

namespace WatchTracker.Api.Tests;

public class McpReadToolsTests
{
    [Fact]
    public async Task List_watches_and_get_watch_carry_the_purchase_date()
    {
        await using var db = await TestDatabase.CreateAsync();
        var user = new User { Username = "brian", Email = "brian@example.com", PasswordHash = "x" };
        db.Context.Users.Add(user);
        await db.Context.SaveChangesAsync();
        var bought = new DateTime(2021, 6, 14, 0, 0, 0, DateTimeKind.Utc);
        var watch = new Watch
        {
            UserId = user.Id, Brand = "Omega", Model = "Speedmaster",
            MovementType = MovementType.Manual, PurchaseDate = bought, PurchasePrice = 6300m
        };
        db.Context.Watches.Add(watch);
        await db.Context.SaveChangesAsync();
        var tools = Tools(db, user);

        var listed = JsonSerializer.SerializeToElement(await tools.ListWatches())
            .GetProperty("items")[0];
        var detail = await tools.GetWatch(watch.Id);

        Assert.Equal(bought, listed.GetProperty("PurchaseDate").GetDateTime().ToUniversalTime());
        Assert.Equal(bought, detail.PurchaseDate!.Value.ToUniversalTime());
    }

    private static WatchTrackerReadTools Tools(TestDatabase db, User user)
    {
        var context = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [
                    new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
                    new Claim(ApiKeyScopes.ClaimType, "read")
                ],
                "test"))
        };
        return new WatchTrackerReadTools(
            new McpCaller(new HttpContextAccessor { HttpContext = context }),
            new WatchCatalogService(db.Context, null!, NullLogger<WatchCatalogService>.Instance),
            null!, null!, null!, null!);
    }
}
