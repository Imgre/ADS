namespace Web.Security;

public sealed class SecurityAuditEvent
{
    public long Id { get; set; }
    public DateTime OccurredAtUtc { get; set; }
    public string? ActorUserId { get; set; }
    public string ActorUsername { get; set; } = "anonymous";
    public string EventType { get; set; } = "";
    public bool Succeeded { get; set; }
    public string? TargetUserId { get; set; }
    public string? TargetUsername { get; set; }
    public string? Details { get; set; }
    public string? RemoteAddress { get; set; }
    public string? UserAgent { get; set; }
}

public static class AuditEventTypes
{
    public const string LoginSucceeded = "auth.login.success";
    public const string LoginFailed = "auth.login.failure";
    public const string Logout = "auth.logout";
    public const string AccessDenied = "auth.access_denied";
    public const string UserCreated = "admin.user.created";
    public const string UserRoleChanged = "admin.user.role_changed";
    public const string UserDisabled = "admin.user.disabled";
    public const string UserEnabled = "admin.user.enabled";
    public const string UserPasswordReset = "admin.user.password_reset";
}
