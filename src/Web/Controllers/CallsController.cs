using Microsoft.AspNetCore.Mvc;
using Web.Data;
using Web.Models;

namespace Web.Controllers;

public sealed class CallsController(DispatchRepository dispatch) : Controller
{
    public IActionResult Index(string? status, int page = 1) => View(BuildPage(status, new(), page));

    [Microsoft.AspNetCore.Authorization.Authorize(Policy = Web.Security.AppPolicies.CanDispatch)]
    [HttpPost]
    public IActionResult Create([Bind(Prefix = "Input")] NewCall input)
    {
        if (ModelState.IsValid)
        {
            if (dispatch.Create(input))
            {
                TempData["Notice"] = "Вызов зарегистрирован.";
                return RedirectToAction(nameof(Index), new { status = "New" });
            }
            ModelState.AddModelError("Input.DistrictId", "Выберите район из списка.");
        }
        return View(nameof(Index), BuildPage(null, input, 1));
    }

    [Microsoft.AspNetCore.Authorization.Authorize(Policy = Web.Security.AppPolicies.CanDispatch)]
    [HttpPost]
    public IActionResult Assign(long id, int crewId)
    {
        if (dispatch.Assign(id, crewId))
            TempData["Notice"] = "Бригада назначена.";
        else
            TempData["Error"] = "Назначение невозможно. Вызов должен быть новым, а бригада — свободной.";
        return RedirectToAction(nameof(Index));
    }

    [Microsoft.AspNetCore.Authorization.Authorize(Policy = Web.Security.AppPolicies.CanDispatch)]
    [HttpPost]
    public IActionResult Complete(long id)
    {
        if (dispatch.Complete(id))
            TempData["Notice"] = "Вызов завершён, бригада освобождена.";
        else
            TempData["Error"] = "Завершить можно только вызов с активным назначением.";
        return RedirectToAction(nameof(Index));
    }

    private CallsPage BuildPage(string? status, NewCall input, int page)
    {
        const int pageSize = 30;
        status = status is "New" or "Assigned" or "Completed" or "All" ? status : null;
        page = Math.Clamp(page, 1, int.MaxValue / pageSize);
        var calls = dispatch.Calls(status == "All" ? null : status, status is null, pageSize + 1, (page - 1) * pageSize);
        return new(calls.Take(pageSize).ToArray(), dispatch.Districts(),
            dispatch.Crews().Where(crew => crew.Status == "Available").ToArray(), status, input, page, calls.Count > pageSize);
    }
}
