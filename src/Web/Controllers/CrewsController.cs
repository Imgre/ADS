using Microsoft.AspNetCore.Mvc;
using Web.Data;
using Web.Models;

namespace Web.Controllers;

public sealed class CrewsController(DispatchRepository dispatch) : Controller
{
    public IActionResult Index() => View(new CrewsPage(dispatch.Crews(), dispatch.Districts()));

    [Microsoft.AspNetCore.Authorization.Authorize(Policy = Web.Security.AppPolicies.CanDispatch)]
    [HttpPost]
    public IActionResult Create(string? code, int district, string status)
    {
        var trimmed = code?.Trim();
        if (trimmed is { Length: > 0 and <= 24 } && status is ("Available" or "Offline") &&
            dispatch.CreateCrew(trimmed, district, status))
            TempData["Notice"] = "Бригада добавлена.";
        else
            TempData["Error"] = "Укажите уникальный код бригады до 24 символов, район и статус.";
        return RedirectToAction(nameof(Index));
    }

    [Microsoft.AspNetCore.Authorization.Authorize(Policy = Web.Security.AppPolicies.CanDispatch)]
    [HttpPost]
    public IActionResult Edit(int id, int district, string status)
    {
        if (status is ("Available" or "Offline") && dispatch.EditCrew(id, district, status))
            TempData["Notice"] = "Бригада обновлена.";
        else
            TempData["Error"] = "Не удалось изменить бригаду. Проверьте её статус и выбранный район.";
        return RedirectToAction(nameof(Index));
    }
}
