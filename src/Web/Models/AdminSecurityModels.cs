using System.ComponentModel.DataAnnotations;

namespace Web.Models;

public sealed record ManagedUserSummary(
    string Id,
    string Username,
    string RoleName,
    string RoleLabel,
    string StatusLabel,
    bool IsDisabled,
    bool IsTemporarilyLocked,
    bool IsCurrentUser,
    DateTime? LastLoginUtc);

public sealed record UserManagementPage(IReadOnlyList<ManagedUserSummary> Users);

public sealed class CreateManagedUserInput
{
    [Required(ErrorMessage = "Укажите имя пользователя.")]
    [StringLength(64, MinimumLength = 3, ErrorMessage = "Имя пользователя должно содержать от 3 до 64 символов.")]
    public string Username { get; set; } = "";

    [Required(ErrorMessage = "Укажите начальный пароль.")]
    [DataType(DataType.Password)]
    [StringLength(256, MinimumLength = 12, ErrorMessage = "Пароль должен содержать не менее 12 символов.")]
    public string Password { get; set; } = "";

    [Required]
    [StringLength(32)]
    public string RoleName { get; set; } = "Dispatcher";
}

public sealed class SecurityAuditPage
{
    public IReadOnlyList<SecurityAuditEntry> Events { get; init; } = [];
    public int Page { get; init; }
    public int PageSize { get; init; }
    public int TotalCount { get; init; }
    public int TotalPages { get; init; }
    public string? EventType { get; init; }
    public string? Search { get; init; }
}

public sealed record SecurityAuditEntry(
    long Id,
    DateTime OccurredAtUtc,
    string ActorUsername,
    string EventType,
    string EventLabel,
    bool Succeeded,
    string? TargetUsername,
    string? Details,
    string? RemoteAddress,
    string? UserAgent);

public sealed record AdminActionResult(bool Succeeded, string Message);
