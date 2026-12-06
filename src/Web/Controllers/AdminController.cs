using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Web.Data;
using Web.Security;
using Web.Services;

namespace Web.Controllers;

[Authorize(Policy = AppPolicies.AdministratorOnly)]
[Route("Admin")]
public sealed class AdminController(
    DatabaseExplorerService explorer,
    ArchitectureStatusService architectureStatus,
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
