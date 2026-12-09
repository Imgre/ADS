using System.Net.Http.Json;
using Microsoft.Data.Sqlite;
using Web.Data;
using Web.Models;

namespace Web.Services;

/// <summary>
/// Read-only status probes for the administrator architecture page.
/// The Python probe only calls the local liveness endpoint; it never exposes
/// the internal API key or sends analytical workload from the status page.
/// </summary>
public sealed class ArchitectureStatusService(
    SqliteConnectionFactory databaseFactory,
    IHttpClientFactory httpClientFactory,
    IConfiguration configuration,
    TimeProvider clock)
{
    public async Task<ArchitectureStatus> GetAsync(CancellationToken cancellationToken)
    {
        var checkedAt = clock.GetUtcNow().UtcDateTime;
        var components = new Dictionary<string, ArchitectureComponentStatus>(StringComparer.Ordinal)
        {
            ["web"] = new("online", "Доступен", "Текущий запрос обработан ASP.NET Core MVC.", checkedAt),
            ["database"] = CheckDatabase(checkedAt),
            ["analytics"] = await CheckAnalyticsAsync(checkedAt, cancellationToken)
        };

        return new ArchitectureStatus(
            components,
            GetRecentActivities(),
            ArchitectureTraceCatalog.All,
            checkedAt);
    }

    private ArchitectureComponentStatus CheckDatabase(DateTime checkedAt)
    {
        try
        {
            using var database = databaseFactory.OpenReadOnly();
            using var command = database.Command("SELECT 1");
            var result = Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
            return result == 1
                ? new("online", "Доступна", "dispatch.db отвечает на контрольный read-only запрос.", checkedAt)
                : new("warning", "Проверить", "Контрольный запрос вернул неожиданный результат.", checkedAt);
        }
        catch (Exception exception) when (exception is SqliteException or IOException or UnauthorizedAccessException)
        {
            return new("offline", "Недоступна", "Не удалось выполнить read-only проверку основной базы данных.", checkedAt);
        }
    }

    private async Task<ArchitectureComponentStatus> CheckAnalyticsAsync(
        DateTime checkedAt, CancellationToken cancellationToken)
    {
        var configuredAddress = configuration["AnalyticsApi:BaseUrl"] ?? "http://127.0.0.1:8000";
        if (!Uri.TryCreate(configuredAddress, UriKind.Absolute, out var baseAddress) ||
            baseAddress.Scheme != Uri.UriSchemeHttp || !baseAddress.IsLoopback)
        {
            return new("warning", "Не проверен", "Внутренний адрес FastAPI не настроен как loopback.", checkedAt);
        }

        try
        {
            var client = httpClientFactory.CreateClient("architecture-health");
            var healthUri = new Uri(baseAddress.ToString().TrimEnd('/') + "/health");
            using var response = await client.GetAsync(
                healthUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode)
                return new("offline", "Недоступен", "Локальная проверка FastAPI /health не пройдена.", checkedAt);

            var payload = await response.Content.ReadFromJsonAsync<Dictionary<string, string>>(cancellationToken);
            if (payload is null ||
                !payload.TryGetValue("status", out var status) || status != "ok" ||
                !payload.TryGetValue("service", out var service) || service != "ambulance-analytics")
                return new("warning", "Не подтверждён", "FastAPI ответил, но контракт проверки состояния не совпал.", checkedAt);

            return new("online", "Доступен", "FastAPI отвечает на локальный endpoint /health.", checkedAt);
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new("offline", "Недоступен", "FastAPI не ответил на локальную проверку /health.", checkedAt);
        }
        catch (Exception exception) when (exception is HttpRequestException or UriFormatException)
        {
            return new("offline", "Недоступен", "FastAPI не ответил на локальную проверку /health.", checkedAt);
        }
    }

    private IReadOnlyList<ArchitectureActivity> GetRecentActivities()
    {
        try
        {
            using var database = databaseFactory.OpenReadOnly();
            return database.Query("""
                SELECT EventKey, EventType, Title, Detail, OccurredAtUtc
                FROM (
                    SELECT 'call:' || Id AS EventKey, 'call' AS EventType,
                           'Зарегистрирован вызов' AS Title, 'Вызов #' || Id || ' · ' || CallType AS Detail, CreatedAtUtc AS OccurredAtUtc
                    FROM Calls
                    UNION ALL
                    SELECT 'assignment:' || Id, 'assignment', 'Назначена бригада',
                           'Вызов #' || CallId || ' · бригада #' || CrewId, AssignedAtUtc
                    FROM CallAssignments
                    UNION ALL
                    SELECT 'completion:' || Id, 'completion', 'Вызов завершён',
                           'Вызов #' || CallId || ' · бригада #' || CrewId, CompletedAtUtc
                    FROM CallAssignments WHERE CompletedAtUtc IS NOT NULL
                    UNION ALL
                    SELECT 'forecast:' || Id, 'forecast', 'Построен прогноз',
                           'Прогноз #' || Id || ' · ' || ModelName || ' · горизонт ' || HorizonHours || ' ч', CreatedAtUtc
                    FROM ForecastRuns
                    UNION ALL
                    SELECT 'optimization:' || Id, 'optimization', 'Рассчитан план распределения',
                           'План #' || Id || ' · ' || Algorithm, CreatedAtUtc
                    FROM OptimizationRuns
                    UNION ALL
                    SELECT 'optimization-applied:' || Id, 'optimization-applied', 'План распределения применён',
                           'План #' || Id, AppliedAtUtc
                    FROM OptimizationRuns WHERE AppliedAtUtc IS NOT NULL
                )
                WHERE OccurredAtUtc IS NOT NULL AND OccurredAtUtc <> ''
                ORDER BY OccurredAtUtc DESC
                LIMIT 12
                """, reader => new ArchitectureActivity(
                    reader.GetString(0), reader.GetString(1), reader.GetString(2),
                    reader.IsDBNull(3) ? string.Empty : reader.GetString(3),
                    Sql.ReadTime(reader.GetString(4)),
                    ArchitectureTraceCatalog.GetTraceKey(reader.GetString(1))));
        }
        catch (Exception exception) when (exception is SqliteException or IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

}
