using System.Globalization;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace WatchTracker.Api.Authentication;

/// <summary>
/// Signs in a job hub connection from a <see cref="HubTicketStore"/> ticket.
/// Applies only under the hub path, so a ticket can open nothing else.
/// </summary>
public class HubTicketAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    HubTicketStore tickets)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "HubTicket";
    public const string HubPathPrefix = "/hubs";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Path.StartsWithSegments(HubPathPrefix))
            return Task.FromResult(AuthenticateResult.NoResult());

        var ticket = Request.Query["access_token"].ToString();
        if (string.IsNullOrEmpty(ticket))
        {
            var header = Request.Headers.Authorization.ToString();
            if (header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                ticket = header["Bearer ".Length..].Trim();
        }

        if (string.IsNullOrEmpty(ticket))
            return Task.FromResult(AuthenticateResult.NoResult());

        if (!tickets.TryValidate(ticket, out var userId))
            return Task.FromResult(AuthenticateResult.Fail("Invalid or expired hub ticket."));

        var identity = new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, userId.ToString(CultureInfo.InvariantCulture))],
            SchemeName);
        return Task.FromResult(AuthenticateResult.Success(
            new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
    }
}
