using WatchTracker.Api.DTOs;

namespace WatchTracker.Api.Services;

public interface IAuthService
{
    Task<AuthResponseDto?> RegisterAsync(RegisterDto dto);
    Task<AuthResponseDto?> LoginAsync(LoginDto dto);
    Task<bool> ChangePasswordAsync(int userId, ChangePasswordDto dto);
    Task<AuthResponseDto?> GetProfileAsync(int userId);
    Task SetProfileImageAsync(int userId, string fileName);
    Task<string?> DeleteProfileImageAsync(int userId);
    Task<bool> UpdateUsernameAsync(int userId, string username);
    Task<StorageSettingsDto?> UpdateStorageLocationsAsync(int userId, IEnumerable<string> storageLocations, Dictionary<string, StorageLayoutDto>? storageLayouts);
    Task<StorageSettingsDto?> RenameStorageLocationAsync(int userId, string from, string to);
    Task<AuthResponseDto?> RefreshAsync(string refreshToken);
    Task RevokeRefreshTokenAsync(string refreshToken);
    Task<AuthResponseDto?> IssueTokensForUserAsync(int userId);
}
