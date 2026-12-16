using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using WatchTracker.Api.DTOs;
using WatchTracker.Api.Models;
using WatchTracker.Api.Services;

namespace WatchTracker.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize(Roles = "Admin")]
public class AdminController(
    IAdminService adminService,
    IAppSettingsService appSettings,
    IOidcService oidcService,
    IWatchAnalysisService analysisService,
    BackgroundAiJobs jobs,
    ISearXngTestClient searXngTestClient,
    DynamicConfigurationProvider dynamicConfig,
    ILogger<AdminController> logger) : ControllerBase
{
    private int UserId => int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    [HttpGet("users")]
    [ProducesResponseType(typeof(List<UserDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<List<UserDto>>> GetUsers()
    {
        var users = await adminService.ListUsersAsync(UserId);
        return Ok(users);
    }

    [HttpDelete("users/{id}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> DeleteUser(int id)
    {
        return await adminService.DeleteUserAsync(id, UserId) switch
        {
            DeleteUserResult.Deleted => NoContent(),
            DeleteUserResult.NotFound => NotFound(),
            DeleteUserResult.CannotDeleteSelf => BadRequest(new ProblemDetails
            {
                Title = "You cannot delete your own account."
            }),
            _ => throw new InvalidOperationException("Unexpected user deletion result.")
        };
    }

    [HttpPost("users/{id}/unlock")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> UnlockUser(int id)
    {
        var result = await adminService.UnlockUserAsync(id);
        return result ? NoContent() : NotFound();
    }

    [HttpPost("users/{id}/reset-password")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ResetPassword(int id, AdminResetPasswordDto dto)
    {
        var result = await adminService.ResetPasswordAsync(id, dto.NewPassword);
        return result ? NoContent() : NotFound();
    }

    [HttpGet("settings")]
    [ProducesResponseType(typeof(Dictionary<string, string>), StatusCodes.Status200OK)]
    public async Task<ActionResult<Dictionary<string, string>>> GetSettings()
    {
        var settings = await appSettings.GetAllAsync();

        // Remove legacy settings that are no longer used
        settings.Remove("AnthropicApiKey");
        settings.Remove("AiProvider");

        return Ok(settings);
    }

    [HttpPut("settings")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> UpdateSettings(List<AppSettingDto> settings)
    {
        var duplicateKey = settings
            .GroupBy(setting => setting.Key, StringComparer.Ordinal)
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicateKey is not null)
        {
            return ValidationProblem(
                $"Setting '{duplicateKey.Key}' was provided more than once.");
        }

        var timeZoneEntry = settings.SingleOrDefault(
            s => s.Key == AppSettingsService.Keys.ApplicationTimeZone);
        if (timeZoneEntry is not null
            && !AppSettingsService.IsValidTimeZoneId(timeZoneEntry.Value))
        {
            return ValidationProblem(
                $"'{timeZoneEntry.Value}' is not a recognized IANA timezone.");
        }

        var priceScanIntervalEntry = settings.SingleOrDefault(
            s => s.Key == AppSettingsService.Keys.PriceAlertScanIntervalHours);
        if (priceScanIntervalEntry is not null
            && (!int.TryParse(priceScanIntervalEntry.Value, out var priceScanInterval)
                || priceScanInterval is < 1 or > 168))
        {
            return ValidationProblem("PriceAlertScanIntervalHours must be a whole number from 1 to 168.");
        }

        var mcpEntry = settings.SingleOrDefault(s => s.Key == AppSettingsService.Keys.McpServerEnabled);
        if (mcpEntry is not null && !bool.TryParse(mcpEntry.Value, out _))
            return ValidationProblem("McpServerEnabled must be true or false.");

        foreach (var s in settings)
        {
            await appSettings.SetAsync(s.Key, s.Value);
        }

        var logLevelEntry = settings.FirstOrDefault(s => s.Key == AppSettingsService.Keys.LogLevel);
        if (logLevelEntry is not null)
        {
            RuntimeLogLevel.Apply(dynamicConfig, logLevelEntry.Value);
            logger.LogInformation("Log level changed to {LogLevel}", logLevelEntry.Value);
        }

        return NoContent();
    }

    [HttpGet("oidc/providers")]
    [ProducesResponseType(typeof(List<OidcProviderSettingsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<List<OidcProviderSettingsDto>>> GetOidcProviders(CancellationToken ct)
    {
        return Ok(await oidcService.GetAdminProvidersAsync(ct));
    }

    [HttpPut("oidc/providers/{provider}")]
    [ProducesResponseType(typeof(OidcProviderSettingsDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<OidcProviderSettingsDto>> UpdateOidcProvider(
        OidcProvider provider,
        UpdateOidcProviderSettingsDto dto,
        CancellationToken ct)
    {
        var result = await oidcService.UpdateProviderAsync(provider, dto, ct);
        return result is null ? NotFound() : Ok(result);
    }

    [HttpPut("oidc/providers/{provider}/secret")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> SetOidcProviderSecret(
        OidcProvider provider,
        UpdateOidcProviderSecretDto dto,
        CancellationToken ct)
    {
        await oidcService.SetClientSecretAsync(provider, dto.ClientSecret, ct);
        return NoContent();
    }

    [HttpPost("oidc/providers/{provider}/test")]
    [ProducesResponseType(typeof(OidcProviderTestResultDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<OidcProviderTestResultDto>> TestOidcProvider(
        OidcProvider provider,
        CancellationToken ct)
    {
        return Ok(await oidcService.TestProviderAsync(provider, ct));
    }

    [HttpPost("ollama/models")]
    [ProducesResponseType(typeof(List<string>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<List<string>>> GetOllamaModels([FromBody] OllamaUrlDto dto, CancellationToken ct)
    {
        try
        {
            var models = await analysisService.GetOllamaModelsAsync(dto.Url, ct);
            return Ok(models);
        }
        catch (Exception ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    [HttpPost("searxng/test")]
    [ProducesResponseType(typeof(ConnectionTestResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<ConnectionTestResultDto>> TestSearXng([FromBody] SearXngUrlDto dto, CancellationToken ct)
    {
        var (success, message) = await searXngTestClient.TestConnectionAsync(dto.Url, ct);
        return Ok(new ConnectionTestResultDto { Success = success, Message = message });
    }

    /// <summary>
    /// Starts a refresh of every watch due one and answers 202 with the job; the
    /// summary arrives as its result over the job hub. Asking again while one
    /// runs returns that job.
    /// </summary>
    [HttpPost("resale-values/refresh-all")]
    [EnableRateLimiting("resale-refresh")]
    [ProducesResponseType(typeof(AiJobStatusDto), StatusCodes.Status202Accepted)]
    public ActionResult<AiJobStatusDto> RefreshAllResaleValues()
    {
        var userId = int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        var (job, _) = jobs.Start(
            userId,
            "resale-refresh-all",
            async (services, workCt) =>
            {
                var summary = await services
                    .GetRequiredService<IResaleValueRefreshService>()
                    .RefreshAllNowAsync(workCt);
                logger.LogInformation(
                    "Resale value refresh (admin-triggered) finished: {Refreshed}/{Due} refreshed, {Skipped} skipped, {Failed} failed.",
                    summary.Refreshed, summary.Due, summary.Skipped, summary.Failed);
                return summary;
            },
            "resale-all");
        return Accepted(job);
    }
}
