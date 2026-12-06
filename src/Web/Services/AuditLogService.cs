using Microsoft.EntityFrameworkCore;
using Web.Models;
using Web.Security;

namespace Web.Services;

public sealed class AuditLogService(
    AuthDbContext database,
    TimeProvider timeProvider,
    ILogger<AuditLogService> logger)
{
    private const int PageSize = 30;

    public async Task RecordAsync(
        HttpContext context,
        string eventType,
        bool succeeded = true,
        string? targetUserId = null,
        string? targetUsername = null,
        string? details = null,
        string? actorUserId = null,
        string? actorUsername = null,
        CancellationToken cancellationToken = default)
    {
        var userAgent = context.Request.Headers["User-Agent"].ToString();
        var entry = new SecurityAuditEvent
        {
            OccurredAtUtc = timeProvider.GetUtcNow().UtcDateTime,
            ActorUserId = Clip(actorUserId ?? context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value, 64),
            ActorUsername = Clip(actorUsername ?? context.User.Identity?.Name ?? "anonymous", 64) ?? "anonymous",
            EventType = Clip(eventType, 64) ?? "unknown",
            Succeeded = succeeded,
            TargetUserId = Clip(targetUserId, 64),
            TargetUsername = Clip(targetUsername, 64),
            Details = Clip(details, 500),
            RemoteAddress = Clip(context.Connection.RemoteIpAddress?.ToString(), 64),
            UserAgent = Clip(userAgent, 256)
        };

        try
        {
            database.SecurityAuditEvents.Add(entry);
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Authentication and administration must remain available if audit storage is temporarily unavailable.
            // The failure is still visible in the server log; no credentials or tokens are written here.
            database.Entry(entry).State = EntityState.Detached;
            logger.LogError(exception, "Unable to persist security audit event {EventType}.", eventType);
        }
    }

    public async Task<SecurityAuditPage> GetPageAsync(
        string? eventType,
        string? search,
        int page,
        CancellationToken cancellationToken = default)
    {
        page = Math.Max(1, page);
        eventType = Clip(eventType?.Trim(), 64);
        search = Clip(search?.Trim(), 80);

        IQueryable<SecurityAuditEvent> query = database.SecurityAuditEvents.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(eventType))
            query = query.Where(item => item.EventType == eventType);

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search;
            query = query.Where(item =>
                item.ActorUsername.Contains(term) ||
                item.EventType.Contains(term) ||
                (item.TargetUsername != null && item.TargetUsername.Contains(term)) ||
                (item.Details != null && item.Details.Contains(term)) ||
                (item.RemoteAddress != null && item.RemoteAddress.Contains(term)));
        }

        var total = await query.CountAsync(cancellationToken);
        var totalPages = Math.Max(1, (int)Math.Ceiling(total / (double)PageSize));
        page = Math.Min(page, totalPages);
        var events = await query
            .OrderByDescending(item => item.OccurredAtUtc)
            .ThenByDescending(item => item.Id)
            .Skip((page - 1) * PageSize)
            .Take(PageSize)
            .Select(item => new
            {
                item.Id,
                item.OccurredAtUtc,
                item.ActorUsername,
                item.EventType,
                item.Succeeded,
                item.TargetUsername,
                item.Details,
                item.RemoteAddress,
                item.UserAgent
            })
            .ToListAsync(cancellationToken);

        return new SecurityAuditPage
        {
            Events = events.Select(item => new SecurityAuditEntry(
                item.Id,
                item.OccurredAtUtc,
                item.ActorUsername,
                item.EventType,
                GetEventLabel(item.EventType),
                item.Succeeded,
                item.TargetUsername,
                item.Details,
                item.RemoteAddress,
                item.UserAgent)).ToArray(),
            Page = page,
            PageSize = PageSize,
            TotalCount = total,
            TotalPages = totalPages,
            EventType = eventType,
            Search = search
        };
    }

    public static IReadOnlyDictionary<string, string> EventLabels { get; } =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [AuditEventTypes.LoginSucceeded] = "Успешный вход",
            [AuditEventTypes.LoginFailed] = "Неудачная попытка входа",
            [AuditEventTypes.Logout] = "Выход из системы",
            [AuditEventTypes.AccessDenied] = "Отказ в доступе",
            [AuditEventTypes.UserCreated] = "Создание пользователя",
            [AuditEventTypes.UserRoleChanged] = "Изменение роли",
            [AuditEventTypes.UserDisabled] = "Отключение пользователя",
            [AuditEventTypes.UserEnabled] = "Включение пользователя",
            [AuditEventTypes.UserPasswordReset] = "Сброс пароля"
        };

    private static string GetEventLabel(string eventType) =>
        EventLabels.TryGetValue(eventType, out var label) ? label : eventType;

    private static string? Clip(string? value, int maximumLength) =>
        string.IsNullOrEmpty(value) ? value : value[..Math.Min(value.Length, maximumLength)];
}
