using Microsoft.AspNetCore.Mvc;
using Web.Data;

namespace Web.Controllers;

public sealed class HomeController(DashboardRepository dashboard) : Controller
{
    public IActionResult Index() => View(dashboard.Get());

    [Microsoft.AspNetCore.Authorization.AllowAnonymous]
    public IActionResult Error()
    {
        Response.StatusCode = 500;
        return View();
    }
}
