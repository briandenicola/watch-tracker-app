using System.Text.Json;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using WatchTracker.Api.DTOs;
using WatchTracker.Api.Models;
using WatchTracker.Api.Services;

namespace WatchTracker.Api.Tests;

public class AuthServiceTests
{
    [Fact]
    public async Task Refresh_rotates_token_and_preserves_access_token_claims()
    {
        await using var database = await TestDatabase.CreateAsync();
        var user = TestDatabase.User("collector");
        user.Role = UserRole.Admin;
        database.Context.Users.Add(user);
        await database.Context.SaveChangesAsync();
        var service = CreateService(database);

        var issued = await service.IssueTokensForUserAsync(user.Id);
        var initialRefreshToken = issued!.RefreshToken!;
        var refreshed = await service.RefreshAsync(initialRefreshToken);

        Assert.NotNull(refreshed);
        Assert.NotEqual(initialRefreshToken, refreshed.RefreshToken);
        Assert.Null(await service.RefreshAsync(initialRefreshToken));

        var stored = await database.Context.RefreshTokens.OrderBy(t => t.Id).ToListAsync();
        Assert.Equal(2, stored.Count);
        Assert.NotNull(stored.Single(t => t.RevokedAt is not null).RevokedAt);
        Assert.Single(stored, token => token.IsActive);

        var claims = new JwtSecurityTokenHandler().ReadJwtToken(refreshed.Token).Claims;
        Assert.Equal(user.Id.ToString(), claims.Single(c => c.Type == ClaimTypes.NameIdentifier).Value);
        Assert.Equal(user.Username, claims.Single(c => c.Type == ClaimTypes.Name).Value);
        Assert.Equal(user.Email, claims.Single(c => c.Type == ClaimTypes.Email).Value);
        Assert.Equal(UserRole.Admin.ToString(), claims.Single(c => c.Type == ClaimTypes.Role).Value);
    }

    [Fact]
    public async Task Rename_storage_location_moves_watches_slots_and_layout()
    {
        await using var database = await TestDatabase.CreateAsync();
        var owner = TestDatabase.User("owner");
        owner.StorageLocationsJson = JsonSerializer.Serialize(new[] { "Box", "Safe" });
        owner.StorageLayoutsJson = JsonSerializer.Serialize(
            new Dictionary<string, StorageLayoutDto> { ["Box"] = new() { Rows = 2, Columns = 3 } });
        var other = TestDatabase.User("other");
        database.Context.Users.AddRange(owner, other);
        await database.Context.SaveChangesAsync();

        var inBox = new Watch { UserId = owner.Id, Brand = "A", Model = "One", StorageLocation = "Box", StorageSlot = 4 };
        var inSafe = new Watch { UserId = owner.Id, Brand = "B", Model = "Two", StorageLocation = "Safe" };
        var othersBox = new Watch { UserId = other.Id, Brand = "C", Model = "Three", StorageLocation = "Box" };
        database.Context.Watches.AddRange(inBox, inSafe, othersBox);
        await database.Context.SaveChangesAsync();

        var result = await CreateService(database).RenameStorageLocationAsync(owner.Id, "Box", " Travel Roll ");

        Assert.NotNull(result);
        Assert.Equal(["Travel Roll", "Safe"], result.StorageLocations);
        Assert.Equal(2, result.StorageLayouts["Travel Roll"].Rows);
        Assert.False(result.StorageLayouts.ContainsKey("Box"));
        Assert.Equal("Travel Roll", inBox.StorageLocation);
        Assert.Equal(4, inBox.StorageSlot);
        Assert.Equal("Safe", inSafe.StorageLocation);
        Assert.Equal("Box", othersBox.StorageLocation);

        var profile = await CreateService(database).GetProfileAsync(owner.Id);
        Assert.Equal(["Travel Roll", "Safe"], profile!.StorageLocations);
        Assert.True(profile.StorageLayouts.ContainsKey("Travel Roll"));
    }

    [Fact]
    public async Task Rename_storage_location_allows_case_change_but_rejects_duplicates_and_unknown()
    {
        await using var database = await TestDatabase.CreateAsync();
        var owner = TestDatabase.User("owner");
        owner.StorageLocationsJson = JsonSerializer.Serialize(new[] { "box", "Safe" });
        database.Context.Users.Add(owner);
        await database.Context.SaveChangesAsync();
        var service = CreateService(database);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RenameStorageLocationAsync(owner.Id, "box", "safe"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RenameStorageLocationAsync(owner.Id, "Drawer", "Shelf"));

        var result = await service.RenameStorageLocationAsync(owner.Id, "box", "Box");
        Assert.Equal(["Box", "Safe"], result!.StorageLocations);
    }

    private static AuthService CreateService(TestDatabase database)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:Key"] = "a-very-long-test-key-that-is-at-least-thirty-two-characters",
            ["Jwt:Issuer"] = "watch-tracker-tests",
            ["Jwt:Audience"] = "watch-tracker-tests"
        }).Build();
        return new AuthService(database.Context, configuration, new AppSettingsService(database.Context));
    }
}
