using Microsoft.AspNetCore.Mvc;
using Web.Data;
using Web.Models;

namespace Web.Controllers;

public sealed class HomeController(DispatchRepository dispatch, AnalyticsRepository analytics) : Controller
{
    public IActionResult Index() => View(new Dashboard(dispatch.Districts(), dispatch.Crews(), dispatch.Calls(null, true),
        analytics.Forecasts().FirstOrDefault()?.CreatedAtUtc, analytics.Plans().FirstOrDefault()?.CreatedAtUtc));

    [Microsoft.AspNetCore.Authorization.AllowAnonymous]
    public IActionResult Error()
    {
        Response.StatusCode = 500;
        return View();
    }
}
