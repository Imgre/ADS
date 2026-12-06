using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Web.Models;

namespace Web.Controllers;

public sealed class AccountController(
    SignInManager<IdentityUser> signInManager,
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
            logger.LogInformation("User {Username} signed in from {RemoteAddress}.",
                page.Input.Username, HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown");
            return RedirectToLocal(page.ReturnUrl);
        }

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
        await signInManager.SignOutAsync();
        logger.LogInformation("User {Username} signed out.", username);
        return RedirectToAction(nameof(Login));
    }

    [AllowAnonymous]
    [HttpGet]
    public IActionResult AccessDenied() => View();

    private IActionResult RedirectToLocal(string? returnUrl)
    {
        if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl))
            return LocalRedirect(returnUrl);

        return RedirectToAction("Index", "Home");
    }
}
