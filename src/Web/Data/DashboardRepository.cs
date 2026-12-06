using Microsoft.Data.Sqlite;
using Web.Models;

namespace Web.Data;

/// <summary>
/// Read-only, single-snapshot queries used by the operational dashboard.
/// Keeping dashboard aggregation here avoids putting SQL or business rules in Razor views.
/// </summary>
public sealed class DashboardRepository(SqliteConnectionFactory factory, TimeProvider clock)
{
    public Dashboard Get()
    {
        using var db = factory.OpenReadOnly();
        using var transaction = db.BeginTransaction(deferred: true);

        var now = clock.GetUtcNow().UtcDateTime;
        var todayStart = DateTime.SpecifyKind(now.Date, DateTimeKind.Utc);
        var weekStart = todayStart.AddDays(-6);
        var tomorrowStart = todayStart.AddDays(1);
        var last24Hours = now.AddHours(-24);

        var districts = db.Query("""
            SELECT d.Id, d.Name,
                SUM(CASE WHEN crew.Status = 'Available' THEN 1 ELSE 0 END),
                SUM(CASE WHEN crew.Status = 'Busy' THEN 1 ELSE 0 END),
                SUM(CASE WHEN crew.Status = 'Offline' THEN 1 ELSE 0 END),
                (SELECT COUNT(*) FROM Calls call
                 WHERE call.DistrictId = d.Id
                   AND call.CreatedAtUtc >= $weekStart AND call.CreatedAtUtc < $tomorrowStart)
            FROM Districts d
            LEFT JOIN AmbulanceCrews crew ON crew.CurrentDistrictId = d.Id
            GROUP BY d.Id, d.Name
            ORDER BY d.Id
            """, reader => new DashboardDistrict(
                reader.GetInt32(0), reader.GetString(1), reader.GetInt32(2), reader.GetInt32(3),
                reader.GetInt32(4), reader.GetInt32(5)), transaction,
            ("$weekStart", Sql.Timestamp(weekStart)), ("$tomorrowStart", Sql.Timestamp(tomorrowStart)));

        var callCounts = db.Query("""
            SELECT
                SUM(CASE WHEN Status <> 'Completed' THEN 1 ELSE 0 END),
                SUM(CASE WHEN Status = 'New' THEN 1 ELSE 0 END),
                SUM(CASE WHEN Status = 'Assigned' THEN 1 ELSE 0 END),
                SUM(CASE WHEN CreatedAtUtc >= $last24Hours AND CreatedAtUtc < $now THEN 1 ELSE 0 END),
                SUM(CASE WHEN CreatedAtUtc >= $weekStart AND CreatedAtUtc < $tomorrowStart THEN 1 ELSE 0 END)
            FROM Calls
            """, reader => new
            {
                Active = reader.IsDBNull(0) ? 0 : reader.GetInt32(0),
                New = reader.IsDBNull(1) ? 0 : reader.GetInt32(1),
                Assigned = reader.IsDBNull(2) ? 0 : reader.GetInt32(2),
                Last24Hours = reader.IsDBNull(3) ? 0 : reader.GetInt32(3),
                Last7Days = reader.IsDBNull(4) ? 0 : reader.GetInt32(4)
            }, transaction, ("$last24Hours", Sql.Timestamp(last24Hours)), ("$now", Sql.Timestamp(now)),
            ("$weekStart", Sql.Timestamp(weekStart)), ("$tomorrowStart", Sql.Timestamp(tomorrowStart))).Single();

        var rawTrend = db.Query("""
            SELECT date(CreatedAtUtc), COUNT(*)
            FROM Calls
            WHERE CreatedAtUtc >= $weekStart AND CreatedAtUtc < $tomorrowStart
            GROUP BY date(CreatedAtUtc)
            ORDER BY date(CreatedAtUtc)
            """, reader => (Date: DateOnly.Parse(reader.GetString(0)), Calls: reader.GetInt32(1)),
            transaction, ("$weekStart", Sql.Timestamp(weekStart)), ("$tomorrowStart", Sql.Timestamp(tomorrowStart)))
            .ToDictionary(item => item.Date, item => item.Calls);

        var trend = Enumerable.Range(0, 7)
            .Select(offset => DateOnly.FromDateTime(weekStart.AddDays(offset)))
            .Select(date => new DashboardTrendPoint(date, rawTrend.GetValueOrDefault(date)))
            .ToArray();

        var recentCalls = db.Query("""
            SELECT call.Id, call.CallType, call.Priority, district.Name, call.CreatedAtUtc, call.Status, crew.Code
            FROM Calls call
            JOIN Districts district ON district.Id = call.DistrictId
            LEFT JOIN AmbulanceCrews crew ON crew.Id = call.AssignedCrewId
            WHERE call.Status <> 'Completed'
            ORDER BY call.Priority DESC, call.CreatedAtUtc DESC, call.Id DESC
            LIMIT 8
            """, reader => new DispatchCall(
                reader.GetInt64(0), reader.GetString(1), reader.GetInt32(2), reader.GetString(3),
                Sql.ReadTime(reader.GetString(4)), reader.GetString(5),
                reader.IsDBNull(6) ? null : reader.GetString(6)), transaction);

        var latestForecast = ReadLatestForecast(db, transaction);
        var latestOptimization = ReadLatestOptimization(db, transaction, districts);
        transaction.Commit();

        return new Dashboard(
            districts,
            districts.Sum(district => district.AvailableCrews + district.BusyCrews + district.OfflineCrews),
            districts.Sum(district => district.AvailableCrews),
            districts.Sum(district => district.BusyCrews),
            districts.Sum(district => district.OfflineCrews),
            callCounts.Active,
            callCounts.New,
            callCounts.Assigned,
            callCounts.Last24Hours,
            callCounts.Last7Days,
            trend,
            recentCalls,
            latestForecast,
            latestOptimization,
            now);
    }

    private static DashboardForecast? ReadLatestForecast(SqliteConnection db, SqliteTransaction transaction)
    {
        var runs = db.Query("""
            SELECT Id, CreatedAtUtc, HorizonHours, ModelName, Mae, TrainingSamples
            FROM ForecastRuns ORDER BY Id DESC LIMIT 1
            """, reader => new
        {
            Id = reader.GetInt64(0),
            CreatedAtUtc = Sql.ReadTime(reader.GetString(1)),
            HorizonHours = reader.GetInt32(2),
            ModelName = reader.GetString(3),
            Mae = reader.IsDBNull(4) ? (double?)null : reader.GetDouble(4),
            TrainingSamples = reader.GetInt32(5)
        }, transaction);

        if (runs.Count == 0)
            return null;

        var run = runs[0];
        var districtTotals = db.Query("""
            SELECT district.Id, district.Name,
                SUM(detail.PredictedCalls), SUM(detail.LowerBound), SUM(detail.UpperBound)
            FROM ForecastDetails detail
            JOIN Districts district ON district.Id = detail.DistrictId
            WHERE detail.ForecastRunId = $runId
            GROUP BY district.Id, district.Name
            ORDER BY district.Id
            """, reader => new DashboardForecastDistrict(
                reader.GetInt32(0), reader.GetString(1), reader.GetDouble(2), reader.GetDouble(3), reader.GetDouble(4)),
            transaction, ("$runId", run.Id));

        return new DashboardForecast(run.Id, run.CreatedAtUtc, run.HorizonHours, run.ModelName,
            run.Mae, run.TrainingSamples, districtTotals.Sum(item => item.PredictedCalls), districtTotals);
    }

    private static DashboardOptimization? ReadLatestOptimization(
        SqliteConnection db,
        SqliteTransaction transaction,
        IReadOnlyList<DashboardDistrict> districts)
    {
        var runs = db.Query("""
            SELECT Id, CreatedAtUtc, AppliedAtUtc, Algorithm, TotalRelocationMinutes
            FROM OptimizationRuns ORDER BY Id DESC LIMIT 1
            """, reader => new
        {
            Id = reader.GetInt64(0),
            CreatedAtUtc = Sql.ReadTime(reader.GetString(1)),
            AppliedAtUtc = reader.IsDBNull(2) ? (DateTime?)null : Sql.ReadTime(reader.GetString(2)),
            Algorithm = reader.GetString(3),
            TotalRelocationMinutes = reader.GetDouble(4)
        }, transaction);

        if (runs.Count == 0)
            return null;

        var run = runs[0];
        var assignments = db.Query("""
            SELECT OriginDistrictId, TargetDistrictId
            FROM OptimizationResults
            WHERE OptimizationRunId = $runId
            """, reader => (Origin: reader.GetInt32(0), Target: reader.GetInt32(1)),
            transaction, ("$runId", run.Id));

        var balances = districts.Select(district => new OptimizationDistrictBalance(
            district.Id,
            district.Name,
            assignments.Count(item => item.Origin == district.Id),
            assignments.Count(item => item.Target == district.Id))).ToArray();

        return new DashboardOptimization(
            run.Id,
            run.CreatedAtUtc,
            run.AppliedAtUtc,
            run.Algorithm,
            run.TotalRelocationMinutes,
            assignments.Count,
            assignments.Count(item => item.Origin != item.Target),
            balances);
    }
}
