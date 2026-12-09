using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Web.Data;
using Web.Models;
using Web.Security;
using Web.Services;

namespace Web.Controllers;

[Authorize(Policy = AppPolicies.AdministratorOnly)]
[Route("Admin")]
public sealed class AdminController(
    DatabaseExplorerService explorer,
    ArchitectureStatusService architectureStatus,
    UserAdministrationService userAdministration,
    AuditLogService auditLog,
    ILogger<AdminController> logger) : Controller
{
    [HttpGet("")]
    public IActionResult Index()
    {
        logger.LogInformation("Administrator {Username} opened the admin overview.", User.Identity?.Name);
        return View(explorer.GetOverview());
    }

    [HttpGet("Architecture")]
    public IActionResult Architecture()
    {
        logger.LogInformation("Administrator {Username} opened the architecture view.", User.Identity?.Name);
        return View();
    }

    [HttpGet("Architecture/Status")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> ArchitectureStatus(CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        return Json(await architectureStatus.GetAsync(cancellationToken));
    }

    [HttpGet("Database")]
    public IActionResult Database()
    {
        logger.LogInformation("Administrator {Username} opened Database Explorer.", User.Identity?.Name);
        return View(explorer.GetExplorerPage());
    }

    [HttpGet("Database/{table}/Record")]
    public IActionResult Record(string table)
    {
        try
        {
            var keyValues = Request.Query
                .Where(pair => pair.Key.StartsWith("pk_", StringComparison.Ordinal))
                .ToDictionary(pair => pair.Key[3..], pair => (string?)pair.Value.ToString(),
                    StringComparer.OrdinalIgnoreCase);
            var record = explorer.GetRecord(table, keyValues);
            if (record is null)
                return NotFound();

            logger.LogInformation("Administrator {Username} inspected a record in table {Table}.",
                User.Identity?.Name, table);
            return View(record);
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
    }


    [HttpGet("Users")]
    public async Task<IActionResult> Users(CancellationToken cancellationToken)
    {
        var userId = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        return View(await userAdministration.GetPageAsync(userId, cancellationToken));
    }

    [HttpPost("Users/Create")]
    public async Task<IActionResult> CreateUser(
        CreateManagedUserInput input,
        CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
        {
            TempData["Error"] = "Проверьте имя пользователя и требования к начальному паролю.";
            return RedirectToAction(nameof(Users));
        }

        var result = await userAdministration.CreateAsync(
            input.Username, input.Password, input.RoleName, HttpContext, cancellationToken);
        SetActionFeedback(result);
        return RedirectToAction(nameof(Users));
    }

    [HttpPost("Users/{id}/Role")]
    public async Task<IActionResult> ChangeUserRole(string id, string roleName, CancellationToken cancellationToken)
    {
        var result = await userAdministration.ChangeRoleAsync(id, roleName, HttpContext, cancellationToken);
        SetActionFeedback(result);
        return RedirectToAction(nameof(Users));
    }

    [HttpPost("Users/{id}/Disable")]
    public async Task<IActionResult> DisableUser(string id, CancellationToken cancellationToken)
    {
        var result = await userAdministration.SetEnabledAsync(id, false, HttpContext, cancellationToken);
        SetActionFeedback(result);
        return RedirectToAction(nameof(Users));
    }

    [HttpPost("Users/{id}/Enable")]
    public async Task<IActionResult> EnableUser(string id, CancellationToken cancellationToken)
    {
        var result = await userAdministration.SetEnabledAsync(id, true, HttpContext, cancellationToken);
        SetActionFeedback(result);
        return RedirectToAction(nameof(Users));
    }

    [HttpPost("Users/{id}/ResetPassword")]
    public async Task<IActionResult> ResetUserPassword(
        string id,
        string newPassword,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(newPassword) || newPassword.Length is < 12 or > 256)
        {
            TempData["Error"] = "Новый пароль должен содержать от 12 до 256 символов.";
            return RedirectToAction(nameof(Users));
        }

        var result = await userAdministration.ResetPasswordAsync(id, newPassword, HttpContext, cancellationToken);
        SetActionFeedback(result);
        return RedirectToAction(nameof(Users));
    }

    [HttpGet("Audit")]
    public async Task<IActionResult> Audit(
        string? eventType,
        string? search,
        int page = 1,
        CancellationToken cancellationToken = default)
    {
        var result = await auditLog.GetPageAsync(eventType, search, page, cancellationToken);
        return View(result);
    }

    private void SetActionFeedback(AdminActionResult result)
    {
        TempData[result.Succeeded ? "Notice" : "Error"] = result.Message;
    }

    [HttpGet("Database/{table}")]
    public IActionResult Table(
        string table,
        int page = 1,
        string? query = null,
        string? sort = null,
        bool descending = false)
    {
        try
        {
            logger.LogInformation("Administrator {Username} inspected database table {Table}.",
                User.Identity?.Name, table);
            return View(explorer.GetTablePage(table, page, query, sort, descending));
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
    }
}
