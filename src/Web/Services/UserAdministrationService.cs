using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Web.Models;
using Web.Security;

namespace Web.Services;

public sealed class UserAdministrationService(
    UserManager<IdentityUser> userManager,
    AuthDbContext database,
    AuditLogService auditLog,
    ILogger<UserAdministrationService> logger)
{
    private static readonly SemaphoreSlim AdministratorMutationLock = new(1, 1);

    public async Task<UserManagementPage> GetPageAsync(
        string? currentUserId,
        CancellationToken cancellationToken = default)
    {
        var users = await userManager.Users
            .OrderBy(user => user.UserName)
            .ToListAsync(cancellationToken);

        var ids = users.Select(user => user.Id).ToArray();
        var lastLogins = await database.SecurityAuditEvents.AsNoTracking()
            .Where(item => item.EventType == AuditEventTypes.LoginSucceeded &&
                           item.ActorUserId != null && ids.Contains(item.ActorUserId))
            .GroupBy(item => item.ActorUserId!)
            .Select(group => new { UserId = group.Key, LastLogin = group.Max(item => item.OccurredAtUtc) })
            .ToDictionaryAsync(item => item.UserId, item => item.LastLogin, cancellationToken);

        var summaries = new List<ManagedUserSummary>(users.Count);
        foreach (var user in users)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var roles = await userManager.GetRolesAsync(user);
            var roleName = roles.FirstOrDefault(role => AppRoles.All.Contains(role, StringComparer.Ordinal)) ?? "";
            var lockoutEnd = await userManager.GetLockoutEndDateAsync(user);
            var isDisabled = lockoutEnd == DateTimeOffset.MaxValue;
            var isTemporarilyLocked = !isDisabled && lockoutEnd > DateTimeOffset.UtcNow;
            var status = isDisabled ? "Отключена" : isTemporarilyLocked ? "Временно заблокирована" : "Активна";
            summaries.Add(new ManagedUserSummary(
                user.Id,
                user.UserName ?? "без имени",
                roleName,
                RoleLabel(roleName),
                status,
                isDisabled,
                isTemporarilyLocked,
                user.Id == currentUserId,
                lastLogins.TryGetValue(user.Id, out var lastLogin) ? lastLogin : null));
        }

        return new UserManagementPage(summaries);
    }

    public async Task<AdminActionResult> CreateAsync(
        string username,
        string password,
        string roleName,
        HttpContext context,
        CancellationToken cancellationToken = default)
    {
        username = username.Trim();
        if (username.Length is < 3 or > 64 || password.Length is < 12 or > 256 || !IsAllowedRole(roleName))
        {
            await auditLog.RecordAsync(context, AuditEventTypes.UserCreated, false,
                targetUsername: username, details: "input_validation_failed", cancellationToken: cancellationToken);
            return new AdminActionResult(false, "Проверьте имя пользователя, пароль и выбранную роль.");
        }

        var user = new IdentityUser
        {
            UserName = username,
            LockoutEnabled = true,
            EmailConfirmed = false
        };
        var create = await userManager.CreateAsync(user, password);
        if (!create.Succeeded)
        {
            await auditLog.RecordAsync(context, AuditEventTypes.UserCreated, false,
                targetUsername: username, details: IdentityErrors(create), cancellationToken: cancellationToken);
            return new AdminActionResult(false, "Не удалось создать пользователя: " + IdentityErrors(create));
        }

        var assign = await userManager.AddToRoleAsync(user, roleName);
        if (!assign.Succeeded)
        {
            await userManager.DeleteAsync(user);
            await auditLog.RecordAsync(context, AuditEventTypes.UserCreated, false,
                targetUserId: user.Id, targetUsername: username, details: "role_assignment_failed",
                cancellationToken: cancellationToken);
            return new AdminActionResult(false, "Не удалось назначить роль. Создание пользователя отменено.");
        }

        await auditLog.RecordAsync(context, AuditEventTypes.UserCreated,
            targetUserId: user.Id, targetUsername: username, details: "role=" + roleName,
            cancellationToken: cancellationToken);
        logger.LogInformation("Administrator {Administrator} created account {Username} with role {Role}.",
            context.User.Identity?.Name, username, roleName);
        return new AdminActionResult(true, $"Пользователь {username} создан.");
    }

    public async Task<AdminActionResult> ChangeRoleAsync(
        string userId,
        string roleName,
        HttpContext context,
        CancellationToken cancellationToken = default)
    {
        if (!IsAllowedRole(roleName))
            return await RejectAsync(context, AuditEventTypes.UserRoleChanged, null, null,
                "invalid_role", "Выбрана неизвестная роль.", cancellationToken);

        var user = await userManager.FindByIdAsync(userId);
        if (user is null)
            return await RejectAsync(context, AuditEventTypes.UserRoleChanged, userId, null,
                "user_not_found", "Пользователь не найден.", cancellationToken);

        if (user.Id == userManager.GetUserId(context.User))
            return await RejectAsync(context, AuditEventTypes.UserRoleChanged, user.Id, user.UserName,
                "self_role_change_blocked", "Нельзя менять собственную роль из текущей административной сессии.", cancellationToken);

        await AdministratorMutationLock.WaitAsync(cancellationToken);
        try
        {
            var oldRoles = (await userManager.GetRolesAsync(user))
                .Where(role => AppRoles.All.Contains(role, StringComparer.Ordinal)).ToArray();
            if (oldRoles.Length == 1 && oldRoles[0] == roleName)
                return new AdminActionResult(true, "У пользователя уже назначена эта роль.");

            if (oldRoles.Contains(AppRoles.Administrator, StringComparer.Ordinal) &&
                roleName != AppRoles.Administrator &&
                (await userManager.GetUsersInRoleAsync(AppRoles.Administrator)).Count <= 1)
            {
                return await RejectAsync(context, AuditEventTypes.UserRoleChanged, user.Id, user.UserName,
                    "last_administrator_protected", "Нельзя снять роль у последнего администратора.", cancellationToken);
            }

            if (oldRoles.Length > 0)
            {
                var remove = await userManager.RemoveFromRolesAsync(user, oldRoles);
                if (!remove.Succeeded)
                    return await RejectAsync(context, AuditEventTypes.UserRoleChanged, user.Id, user.UserName,
                    "role_removal_failed", "Не удалось снять прежнюю роль: " + IdentityErrors(remove), cancellationToken);
            }

            var add = await userManager.AddToRoleAsync(user, roleName);
            if (!add.Succeeded)
            {
                if (oldRoles.Length > 0)
                    await userManager.AddToRolesAsync(user, oldRoles);
                return await RejectAsync(context, AuditEventTypes.UserRoleChanged, user.Id, user.UserName,
                    "role_assignment_failed", "Не удалось назначить новую роль. Прежняя роль восстановлена.", cancellationToken);
            }

            var stampResult = await userManager.UpdateSecurityStampAsync(user);
            if (!stampResult.Succeeded)
            {
                await userManager.RemoveFromRoleAsync(user, roleName);
                if (oldRoles.Length > 0)
                    await userManager.AddToRolesAsync(user, oldRoles);
                return await RejectAsync(context, AuditEventTypes.UserRoleChanged, user.Id, user.UserName,
                    "security_stamp_update_failed", "Не удалось обновить маркер безопасности. Прежняя роль восстановлена.", cancellationToken);
            }

            await auditLog.RecordAsync(context, AuditEventTypes.UserRoleChanged,
                targetUserId: user.Id, targetUsername: user.UserName,
                details: $"from={string.Join(",", oldRoles)};to={roleName}", cancellationToken: cancellationToken);
            logger.LogWarning("Administrator {Administrator} changed role for {Username} to {Role}.",
                context.User.Identity?.Name, user.UserName, roleName);
            return new AdminActionResult(true, $"Роль пользователя {user.UserName} изменена.");
        }
        finally
        {
            AdministratorMutationLock.Release();
        }
    }

    public async Task<AdminActionResult> SetEnabledAsync(
        string userId,
        bool enabled,
        HttpContext context,
        CancellationToken cancellationToken = default)
    {
        var user = await userManager.FindByIdAsync(userId);
        if (user is null)
            return await RejectAsync(context, enabled ? AuditEventTypes.UserEnabled : AuditEventTypes.UserDisabled,
                userId, null, "user_not_found", "Пользователь не найден.", cancellationToken);

        if (user.Id == userManager.GetUserId(context.User))
            return await RejectAsync(context, enabled ? AuditEventTypes.UserEnabled : AuditEventTypes.UserDisabled,
                user.Id, user.UserName, "self_account_change_blocked",
                "Нельзя отключить или разблокировать собственную учётную запись отсюда.", cancellationToken);

        await AdministratorMutationLock.WaitAsync(cancellationToken);
        try
        {
            var lockoutEnd = await userManager.GetLockoutEndDateAsync(user);
            var isDisabled = lockoutEnd == DateTimeOffset.MaxValue;
            if (enabled && (lockoutEnd is null || lockoutEnd <= DateTimeOffset.UtcNow))
                return new AdminActionResult(true, "Учётная запись уже активна.");
            if (!enabled && isDisabled)
                return new AdminActionResult(true, "Учётная запись уже отключена.");

            if (!enabled)
            {
                var roles = await userManager.GetRolesAsync(user);
                if (roles.Contains(AppRoles.Administrator, StringComparer.Ordinal) &&
                    (await userManager.GetUsersInRoleAsync(AppRoles.Administrator)).Count <= 1)
                {
                    return await RejectAsync(context, AuditEventTypes.UserDisabled, user.Id, user.UserName,
                        "last_administrator_protected", "Нельзя отключить последнего администратора.", cancellationToken);
                }
            }

            var lockoutResult = await userManager.SetLockoutEndDateAsync(
                user, enabled ? null : DateTimeOffset.MaxValue);
            if (!lockoutResult.Succeeded)
                return await RejectAsync(context, enabled ? AuditEventTypes.UserEnabled : AuditEventTypes.UserDisabled,
                    user.Id, user.UserName, "lockout_update_failed",
                    "Не удалось изменить состояние учётной записи.", cancellationToken);

            if (enabled)
                await userManager.ResetAccessFailedCountAsync(user);
            var stampResult = await userManager.UpdateSecurityStampAsync(user);
            if (!stampResult.Succeeded)
            {
                await userManager.SetLockoutEndDateAsync(user, lockoutEnd);
                return await RejectAsync(context, enabled ? AuditEventTypes.UserEnabled : AuditEventTypes.UserDisabled,
                    user.Id, user.UserName, "security_stamp_update_failed",
                    "Не удалось обновить маркер безопасности. Изменение состояния отменено.", cancellationToken);
            }

            await auditLog.RecordAsync(context,
                enabled ? AuditEventTypes.UserEnabled : AuditEventTypes.UserDisabled,
                targetUserId: user.Id, targetUsername: user.UserName,
                details: enabled ? "account_enabled" : "account_disabled",
                cancellationToken: cancellationToken);
            logger.LogWarning("Administrator {Administrator} {Action} account {Username}.",
                context.User.Identity?.Name, enabled ? "enabled" : "disabled", user.UserName);
            return new AdminActionResult(true,
                enabled ? $"Учётная запись {user.UserName} активирована." : $"Учётная запись {user.UserName} отключена.");
        }
        finally
        {
            AdministratorMutationLock.Release();
        }
    }

    public async Task<AdminActionResult> ResetPasswordAsync(
        string userId,
        string newPassword,
        HttpContext context,
        CancellationToken cancellationToken = default)
    {
        if (newPassword.Length is < 12 or > 256)
            return await RejectAsync(context, AuditEventTypes.UserPasswordReset, userId, null,
                "password_length_invalid", "Новый пароль должен содержать от 12 до 256 символов.", cancellationToken);

        var user = await userManager.FindByIdAsync(userId);
        if (user is null)
            return await RejectAsync(context, AuditEventTypes.UserPasswordReset, userId, null,
                "user_not_found", "Пользователь не найден.", cancellationToken);
        if (user.Id == userManager.GetUserId(context.User))
            return await RejectAsync(context, AuditEventTypes.UserPasswordReset, user.Id, user.UserName,
                "self_password_reset_blocked", "Для смены собственного пароля используйте отдельную процедуру восстановления.", cancellationToken);

        var token = await userManager.GeneratePasswordResetTokenAsync(user);
        var result = await userManager.ResetPasswordAsync(user, token, newPassword);
        if (!result.Succeeded)
        {
            await auditLog.RecordAsync(context, AuditEventTypes.UserPasswordReset, false,
                targetUserId: user.Id, targetUsername: user.UserName,
                details: IdentityErrors(result), cancellationToken: cancellationToken);
            return new AdminActionResult(false, "Не удалось изменить пароль: " + IdentityErrors(result));
        }

        // ResetPasswordAsync updates the Identity security stamp as part of the password-hash update.
        await auditLog.RecordAsync(context, AuditEventTypes.UserPasswordReset,
            targetUserId: user.Id, targetUsername: user.UserName,
            details: "password_reset_by_administrator", cancellationToken: cancellationToken);
        logger.LogWarning("Administrator {Administrator} reset password for {Username}.",
            context.User.Identity?.Name, user.UserName);
        return new AdminActionResult(true, $"Пароль пользователя {user.UserName} изменён.");
    }

    private async Task<AdminActionResult> RejectAsync(
        HttpContext context,
        string eventType,
        string? targetUserId,
        string? targetUsername,
        string reason,
        string message,
        CancellationToken cancellationToken)
    {
        await auditLog.RecordAsync(context, eventType, succeeded: false,
            targetUserId: targetUserId, targetUsername: targetUsername, details: reason,
            cancellationToken: cancellationToken);
        logger.LogWarning("Administrator {Administrator} attempted a rejected action {EventType} for {Target} ({Reason}).",
            context.User.Identity?.Name, eventType, targetUsername ?? targetUserId ?? "unknown", reason);
        return new AdminActionResult(false, message);
    }

    private static bool IsAllowedRole(string roleName) => AppRoles.All.Contains(roleName, StringComparer.Ordinal);

    private static string RoleLabel(string roleName) => roleName switch
    {
        AppRoles.Administrator => "Администратор",
        AppRoles.Dispatcher => "Диспетчер",
        AppRoles.Observer => "Наблюдатель",
        _ => "Без роли"
    };

    private static string IdentityErrors(IdentityResult result) =>
        string.Join("; ", result.Errors.Select(error => error.Description));
}
