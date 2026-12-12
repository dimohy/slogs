using System.Text.Json.Serialization;

namespace Slogs.Data;

public sealed class AuthUser
{
    public const string AdminUserName = "admin";
    public const string AdminAuthorityUserName = "dimohy";
    public const string DefaultBio = "slogs에서 새 지식 로그를 준비 중인 슬로거입니다.";

    public string UserName { get; set; } = string.Empty;

    public string DisplayName { get; set; } = string.Empty;

    public string Email { get; set; } = string.Empty;

    [JsonIgnore]
    public string Password { get; set; } = string.Empty;

    public string ProfileImageUrl { get; set; } = string.Empty;

    public string Bio { get; set; } = string.Empty;
    public string? TranslatedBio { get; set; }

    public DateTime RegisteredAt { get; set; } = DateTime.UtcNow;

    public bool IsAdminMode { get; set; }

    public string AdminModeSourceUserName { get; set; } = string.Empty;

    // The personal account can start the switch, but only the switched admin identity can manage Slogs.
    public bool IsAdmin =>
        IsAdminMode
        && UserName.Equals(AdminUserName, StringComparison.OrdinalIgnoreCase)
        && AdminModeSourceUserName.Equals(AdminAuthorityUserName, StringComparison.OrdinalIgnoreCase);

    public bool CanSwitchToAdminMode =>
        !IsAdminMode
        && UserName.Equals(AdminAuthorityUserName, StringComparison.OrdinalIgnoreCase);

    public bool CanExitAdminMode => IsAdmin;

    public IReadOnlyList<string> Badges =>
        UserName.Equals(AdminUserName, StringComparison.OrdinalIgnoreCase)
            ? ["관리자", "시그니처 슬로거"]
            : UserName.Equals(AdminAuthorityUserName, StringComparison.OrdinalIgnoreCase) ? ["시그니처 슬로거"] : [];
}
