using Microsoft.AspNetCore.Mvc;
using Web.Data;
using Web.Models;
using Web.Services;

namespace Web.Controllers;

public sealed class ForecastController(AnalyticsRepository repository, DispatchRepository dispatch, AnalyticsApiClient api) : Controller
{
    public IActionResult Index(long? id)
    {
        var runs = repository.Forecasts();
        var selected = id is null ? runs.FirstOrDefault() : runs.FirstOrDefault(run => run.Id == id);
        if (id is not null && selected is null)
            return NotFound();
        return View(new ForecastPage(runs, selected, selected is null ? [] : repository.Points(selected.Id), dispatch.Districts()));
    }

    [HttpGet]
    public async Task<IActionResult> Nyc(CancellationToken cancellationToken)
    {
        try
        {
            return View(await api.GetNycForecastAsync(cancellationToken));
        }
        catch (AnalyticsApiException exception)
        {
            TempData["Error"] = exception.Message;
            return View();
        }
    }

    [Microsoft.AspNetCore.Authorization.Authorize(Policy = Web.Security.AppPolicies.CanDispatch)]
    [HttpPost]
    public async Task<IActionResult> Calculate(CancellationToken cancellationToken)
    {
        try
        {
            var response = await api.CreateForecastAsync(repository.PrepareForecast(), cancellationToken);
            var id = repository.SaveForecast(response);
            return RedirectToAction(nameof(Index), new { id });
        }
        catch (AnalyticsApiException exception)
        {
            TempData["Error"] = exception.Message;
            return RedirectToAction(nameof(Index));
        }
    }
}
