using System.Net.Http.Json;
using System.Text.Json;
using Web.Models;

namespace Web.Services;

public sealed class AnalyticsApiException(string message, Exception? inner = null) : Exception(message, inner);

public sealed class AnalyticsApiClient(HttpClient client)
{
    public async Task<bool> GetHealthAsync(CancellationToken cancellationToken)
    {
        using var response = await SendAsync(() => client.GetAsync("health", cancellationToken), cancellationToken);
        return response.IsSuccessStatusCode;
    }

    public async Task<ForecastResponse> CreateForecastAsync(ForecastRequest request, CancellationToken cancellationToken)
    {
        var result = await PostAsync<ForecastResponse>("forecast", request, cancellationToken);
        var expected = request.Districts.SelectMany(district => Enumerable.Range(0, request.HorizonHours)
            .Select(hour => (district.DistrictId, request.StartAtUtc.AddHours(hour)))).ToHashSet();
        if (result.HorizonHours != request.HorizonHours || string.IsNullOrWhiteSpace(result.ModelName) ||
            result.Items is null || result.Items.Count != expected.Count ||
            !expected.SetEquals(result.Items.Select(point => (point.DistrictId, point.ForecastAtUtc))))
            throw new AnalyticsApiException("Сервис вернул неполный или некорректный прогноз.");
        return result;
    }

    public async Task<NycForecastResponse> GetNycForecastAsync(CancellationToken cancellationToken)
    {
        using var response = await SendAsync(() => client.GetAsync("forecast/nyc", cancellationToken), cancellationToken);
        return await ReadResponseAsync<NycForecastResponse>(response, cancellationToken);
    }

    public async Task<OptimizeResponse> OptimizeAsync(OptimizeRequest request, CancellationToken cancellationToken)
    {
        var result = await PostAsync<OptimizeResponse>("optimize", request, cancellationToken);
        var crews = request.Crews.Select(crew => crew.CrewId).ToHashSet();
        var districts = request.Districts.Select(district => district.DistrictId).ToHashSet();
        if (string.IsNullOrWhiteSpace(result.Algorithm) || result.Assignments is null ||
            result.Assignments.Count != crews.Count ||
            !crews.SetEquals(result.Assignments.Select(assignment => assignment.CrewId)) ||
            result.Assignments.Any(assignment => !districts.Contains(assignment.TargetDistrictId)))
            throw new AnalyticsApiException("Сервис вернул неполный или некорректный план.");
        return result;
    }

    private async Task<T> PostAsync<T>(string endpoint, object request, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(() => client.PostAsJsonAsync(endpoint, request, cancellationToken), cancellationToken);
        return await ReadResponseAsync<T>(response, cancellationToken);
    }

    private static async Task<T> ReadResponseAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (!response.IsSuccessStatusCode)
        {
            string? detail = null;
            try
            {
                detail = (await response.Content.ReadFromJsonAsync<ApiError>(cancellationToken))?.Detail;
            }
            catch (JsonException)
            {
                // A proxy or an overridden service URL can return a non-JSON error.
            }
            throw new AnalyticsApiException($"Ошибка аналитического сервиса ({(int)response.StatusCode}). {detail}".TrimEnd());
        }

        try
        {
            return await response.Content.ReadFromJsonAsync<T>(cancellationToken)
                ?? throw new AnalyticsApiException("Аналитический сервис вернул пустой ответ.");
        }
        catch (JsonException exception)
        {
            throw new AnalyticsApiException("Не удалось прочитать ответ аналитического сервиса.", exception);
        }
    }

    private static async Task<HttpResponseMessage> SendAsync(Func<Task<HttpResponseMessage>> send,
        CancellationToken cancellationToken)
    {
        try
        {
            return await send();
        }
        catch (HttpRequestException exception)
        {
            throw new AnalyticsApiException("Аналитический сервис недоступен. Проверьте запуск Python API.", exception);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new AnalyticsApiException("Аналитический сервис не ответил вовремя. Повторите расчёт.", exception);
        }
    }

    private sealed record ApiError(string Detail);
}
