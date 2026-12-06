using Microsoft.Data.Sqlite;
using Web.Models;

namespace Web.Data;

public sealed class AnalyticsRepository(SqliteConnectionFactory factory, TimeProvider clock)
{
    public ForecastRequest PrepareForecast()
    {
        using var db = factory.Open();
        var end = Sql.Hour(clock.GetUtcNow().UtcDateTime);
        var start = end.AddDays(-45);
        var districts = db.Query("SELECT Id, Name FROM Districts ORDER BY Id",
            r => new ForecastDistrict(r.GetInt32(0), r.GetString(1)));
        var counts = db.Query("""
            SELECT DistrictId, substr(CreatedAtUtc, 1, 13) || ':00:00Z', COUNT(*)
            FROM Calls WHERE CreatedAtUtc >= $start AND CreatedAtUtc < $end
            GROUP BY DistrictId, substr(CreatedAtUtc, 1, 13)
            """, r => new HistoricalHour(r.GetInt32(0), Sql.ReadTime(r.GetString(1)), r.GetInt32(2)),
            null, ("$start", Sql.Timestamp(start)), ("$end", Sql.Timestamp(end)))
            .ToDictionary(row => (row.DistrictId, row.HourUtc), row => row.CallsCount);

        var history = new List<HistoricalHour>(districts.Count * 45 * 24);
        foreach (var district in districts)
        {
            for (var hour = start; hour < end; hour = hour.AddHours(1))
                history.Add(new(district.DistrictId, hour, counts.GetValueOrDefault((district.DistrictId, hour))));
        }
        return new ForecastRequest(12, end, districts, history);
    }

    public long SaveForecast(ForecastResponse response)
    {
        using var db = factory.Open();
        using var tx = db.BeginTransaction();
        var id = db.Insert("""
            INSERT INTO ForecastRuns (CreatedAtUtc, HorizonHours, ModelName, Mae, TrainingSamples)
            VALUES ($time, $horizon, $model, $mae, $samples)
            """, tx, ("$time", Now()), ("$horizon", response.HorizonHours), ("$model", response.ModelName),
            ("$mae", response.Mae), ("$samples", response.TrainingSamples));
        foreach (var point in response.Items)
        {
            db.Execute("""
                INSERT INTO ForecastDetails (ForecastRunId, DistrictId, ForecastAtUtc, PredictedCalls, LowerBound, UpperBound)
                VALUES ($run, $district, $time, $predicted, $lower, $upper)
                """, tx, ("$run", id), ("$district", point.DistrictId), ("$time", Sql.Timestamp(point.ForecastAtUtc)),
                ("$predicted", point.PredictedCalls), ("$lower", point.LowerBound), ("$upper", point.UpperBound));
        }
        tx.Commit();
        return id;
    }

    public OptimizeRequest? PrepareOptimization(long forecastId)
    {
        using var db = factory.Open();
        using var tx = db.BeginTransaction(deferred: true);
        var demand = db.Query("""
            SELECT DistrictId, SUM(PredictedCalls) FROM ForecastDetails
            WHERE ForecastRunId = $id GROUP BY DistrictId ORDER BY DistrictId
            """, r => new DistrictDemand(r.GetInt32(0), r.GetDouble(1)), tx, ("$id", forecastId));
        if (demand.Count == 0)
            return null;

        var crews = AvailableCrews(db, tx);
        var travel = db.Query("SELECT FromDistrictId, ToDistrictId, Minutes FROM DistrictTravelTimes",
            r => new TravelTime(r.GetInt32(0), r.GetInt32(1), r.GetDouble(2)), tx);
        tx.Commit();
        return new OptimizeRequest(crews, demand, travel);
    }

    public long SaveOptimization(long forecastId, OptimizeRequest request, OptimizeResponse response)
    {
        using var db = factory.Open();
        using var tx = db.BeginTransaction();
        var id = db.Insert("""
            INSERT INTO OptimizationRuns (ForecastRunId, CreatedAtUtc, Algorithm, TotalRelocationMinutes)
            VALUES ($forecast, $time, $algorithm, $minutes)
            """, tx, ("$forecast", forecastId), ("$time", Now()), ("$algorithm", response.Algorithm),
            ("$minutes", response.TotalRelocationMinutes));
        var origins = request.Crews.ToDictionary(crew => crew.CrewId, crew => crew.CurrentDistrictId);
        foreach (var assignment in response.Assignments)
        {
            db.Execute("""
                INSERT INTO OptimizationResults
                    (OptimizationRunId, CrewId, OriginDistrictId, TargetDistrictId, EstimatedTravelMinutes)
                VALUES ($run, $crew, $origin, $target, $minutes)
                """, tx, ("$run", id), ("$crew", assignment.CrewId), ("$origin", origins[assignment.CrewId]),
                ("$target", assignment.TargetDistrictId), ("$minutes", assignment.EstimatedTravelMinutes));
        }
        tx.Commit();
        return id;
    }

    public string? Apply(long id)
    {
        using var db = factory.Open();
        using var tx = db.BeginTransaction();
        var runs = db.Query("SELECT AppliedAtUtc FROM OptimizationRuns WHERE Id = $id",
            r => r.IsDBNull(0) ? null : r.GetString(0), tx, ("$id", id));
        if (runs.Count == 0)
            return "План не найден.";
        if (runs[0] is not null)
            return "Этот план уже применён.";

        var lines = ReadLines(db, id, tx);
        var originalPositions = lines.Select(line => new CrewPosition(line.CrewId, line.OriginDistrictId));
        if (!AvailableCrews(db, tx).SequenceEqual(originalPositions))
            return "Состав или районы свободных бригад изменились. Рассчитайте план заново.";

        foreach (var line in lines)
        {
            db.Execute("UPDATE AmbulanceCrews SET CurrentDistrictId = $target WHERE Id = $crew",
                tx, ("$target", line.TargetDistrictId), ("$crew", line.CrewId));
        }
        db.Execute("UPDATE OptimizationRuns SET AppliedAtUtc = $time WHERE Id = $id",
            tx, ("$time", Now()), ("$id", id));
        tx.Commit();
        return null;
    }

    public IReadOnlyList<ForecastRun> Forecasts()
    {
        using var db = factory.Open();
        return db.Query("""
            SELECT Id, CreatedAtUtc, HorizonHours, ModelName, Mae, TrainingSamples FROM ForecastRuns ORDER BY Id DESC
            """, r => new ForecastRun(r.GetInt64(0), Sql.ReadTime(r.GetString(1)), r.GetInt32(2), r.GetString(3),
            r.IsDBNull(4) ? null : r.GetDouble(4), r.GetInt32(5)));
    }

    public IReadOnlyList<ForecastPoint> Points(long id)
    {
        using var db = factory.Open();
        return db.Query("""
            SELECT DistrictId, ForecastAtUtc, PredictedCalls, LowerBound, UpperBound FROM ForecastDetails
            WHERE ForecastRunId = $id ORDER BY ForecastAtUtc, DistrictId
            """, r => new ForecastPoint(r.GetInt32(0), Sql.ReadTime(r.GetString(1)), r.GetDouble(2), r.GetDouble(3), r.GetDouble(4)),
            null, ("$id", id));
    }

    public IReadOnlyList<OptimizationRun> Plans()
    {
        using var db = factory.Open();
        return db.Query("""
            SELECT Id, ForecastRunId, CreatedAtUtc, Algorithm, TotalRelocationMinutes, AppliedAtUtc
            FROM OptimizationRuns ORDER BY Id DESC
            """, r => new OptimizationRun(r.GetInt64(0), r.GetInt64(1), Sql.ReadTime(r.GetString(2)),
            r.GetString(3), r.GetDouble(4), r.IsDBNull(5) ? null : Sql.ReadTime(r.GetString(5))));
    }

    public IReadOnlyList<PlanLine> Lines(long id)
    {
        using var db = factory.Open();
        return ReadLines(db, id);
    }

    private static List<PlanLine> ReadLines(SqliteConnection db, long id, SqliteTransaction? tx = null) =>
        db.Query("""
            SELECT result.CrewId, crew.Code, result.OriginDistrictId, result.TargetDistrictId, result.EstimatedTravelMinutes
            FROM OptimizationResults result JOIN AmbulanceCrews crew ON crew.Id = result.CrewId
            WHERE result.OptimizationRunId = $id ORDER BY result.CrewId
            """, r => new PlanLine(r.GetInt32(0), r.GetString(1), r.GetInt32(2), r.GetInt32(3), r.GetDouble(4)),
            tx, ("$id", id));

    private static List<CrewPosition> AvailableCrews(SqliteConnection db, SqliteTransaction tx) =>
        db.Query("SELECT Id, CurrentDistrictId FROM AmbulanceCrews WHERE Status = 'Available' ORDER BY Id",
            r => new CrewPosition(r.GetInt32(0), r.GetInt32(1)), tx);

    private string Now() => Sql.Timestamp(clock.GetUtcNow().UtcDateTime);
}
