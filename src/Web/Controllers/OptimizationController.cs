using Microsoft.AspNetCore.Mvc;
using Web.Data;
using Web.Models;
using Web.Services;

namespace Web.Controllers;

public sealed class OptimizationController(AnalyticsRepository repository, DispatchRepository dispatch, AnalyticsApiClient api) : Controller
{
    public IActionResult Index(long? id, long? forecastId)
    {
        var plans = repository.Plans();
        var selected = id is null ? plans.FirstOrDefault() : plans.FirstOrDefault(plan => plan.Id == id);
        if (id is not null && selected is null)
            return NotFound();
        return View(new OptimizationPage(repository.Forecasts(), plans, selected,
            selected is null ? [] : repository.Lines(selected.Id), dispatch.Districts(), forecastId));
    }

    [Microsoft.AspNetCore.Authorization.Authorize(Policy = Web.Security.AppPolicies.CanDispatch)]
    [HttpPost]
    public async Task<IActionResult> Calculate(long forecastId, CancellationToken cancellationToken)
    {
        var request = repository.PrepareOptimization(forecastId);
        if (request is null)
        {
            TempData["Error"] = "Выберите сохранённый прогноз.";
            return RedirectToAction(nameof(Index));
        }

        try
        {
            var response = await api.OptimizeAsync(request, cancellationToken);
            var id = repository.SaveOptimization(forecastId, request, response);
            return RedirectToAction(nameof(Index), new { id, forecastId });
        }
        catch (AnalyticsApiException exception)
        {
            TempData["Error"] = exception.Message;
            return RedirectToAction(nameof(Index), new { forecastId });
        }
    }

    [Microsoft.AspNetCore.Authorization.Authorize(Policy = Web.Security.AppPolicies.CanDispatch)]
    [HttpPost]
    public IActionResult Apply(long id)
    {
        var error = repository.Apply(id);
        if (error is null)
            TempData["Notice"] = "План применён.";
        else
            TempData["Error"] = error;
        return RedirectToAction(nameof(Index), new { id });
    }
}
