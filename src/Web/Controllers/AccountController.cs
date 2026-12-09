using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Web.Models;
using Web.Security;
using Web.Services;

namespace Web.Controllers;

public sealed class AccountController(
    SignInManager<IdentityUser> signInManager,
    UserManager<IdentityUser> userManager,
    AuditLogService auditLog,
    ILogger<AccountController> logger) : Controller
{
    [AllowAnonymous]
    [HttpGet]
    public IActionResult Login(string? returnUrl = null)
    {
        if (User.Identity?.IsAuthenticated == true)
            return RedirectToLocal(returnUrl);

        return View(new LoginPage { Input = new LoginInput(), ReturnUrl = returnUrl });
    }

    [AllowAnonymous]
    [HttpPost]
    [EnableRateLimiting("login")]
    public async Task<IActionResult> Login(LoginPage page, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!ModelState.IsValid)
            return View(page);

        var result = await signInManager.PasswordSignInAsync(
            page.Input.Username,
            page.Input.Password,
            page.Input.RememberMe,
            lockoutOnFailure: true);

        if (result.Succeeded)
        {
            var signedInUser = await userManager.FindByNameAsync(page.Input.Username);
            await auditLog.RecordAsync(HttpContext, AuditEventTypes.LoginSucceeded,
                actorUserId: signedInUser?.Id, actorUsername: signedInUser?.UserName,
                cancellationToken: cancellationToken);
            logger.LogInformation("User {Username} signed in from {RemoteAddress}.",
                page.Input.Username, HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown");
            return RedirectToLocal(page.ReturnUrl);
        }

        await auditLog.RecordAsync(HttpContext, AuditEventTypes.LoginFailed, succeeded: false,
            targetUsername: page.Input.Username,
            details: result.IsLockedOut ? "account_locked" : "invalid_credentials",
            cancellationToken: cancellationToken);
        if (result.IsLockedOut)
        {
            logger.LogWarning("Sign-in locked out for user {Username} from {RemoteAddress}.",
                page.Input.Username, HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown");
        }
        else
        {
            logger.LogWarning("Failed sign-in for user {Username} from {RemoteAddress}.",
                page.Input.Username, HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown");
        }

        ModelState.AddModelError(string.Empty,
            "Не удалось выполнить вход. Проверьте учётные данные или повторите попытку позже.");
        return View(page);
    }

    [HttpPost]
    [Authorize]
    public async Task<IActionResult> Logout()
    {
        var username = User.Identity?.Name ?? "unknown";
        await auditLog.RecordAsync(HttpContext, AuditEventTypes.Logout,
            actorUserId: User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value,
            actorUsername: username);
        await signInManager.SignOutAsync();
        logger.LogInformation("User {Username} signed out.", username);
        return RedirectToAction(nameof(Login));
    }

    [HttpGet]
    public async Task<IActionResult> AccessDenied(CancellationToken cancellationToken)
    {
        await auditLog.RecordAsync(HttpContext, AuditEventTypes.AccessDenied, succeeded: false,
            details: "forbidden_route", cancellationToken: cancellationToken);
        return View();
    }

    private IActionResult RedirectToLocal(string? returnUrl)
    {
        if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl))
            return LocalRedirect(returnUrl);

        return RedirectToAction("Index", "Home");
    }
}
