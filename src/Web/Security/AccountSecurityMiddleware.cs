using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using System.Security.Claims;

namespace Web.Security;

/// <summary>
/// Rejects disabled accounts and stale role/password cookies on every authenticated request.
/// This deliberately avoids waiting for the periodic Identity cookie refresh interval.
/// </summary>
public sealed class AccountSecurityMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(
        HttpContext context,
        SignInManager<IdentityUser> signInManager,
        UserManager<IdentityUser> userManager,
        ILogger<AccountSecurityMiddleware> logger)
    {
        if (context.User.Identity?.IsAuthenticated == true)
        {
            var username = context.User.Identity?.Name ?? "unknown";
            var user = await signInManager.ValidateSecurityStampAsync(context.User);
            var isRejected = user is null || await userManager.IsLockedOutAsync(user);
            if (isRejected)
            {
                await context.SignOutAsync(IdentityConstants.ApplicationScheme);
                context.User = new ClaimsPrincipal(new ClaimsIdentity());
                logger.LogInformation("Rejected stale or disabled authentication session for {Username}.", username);
            }
        }

        await next(context);
    }
}
