namespace Web.Models;

public sealed record DashboardDistrict(
    int Id,
    string Name,
    int AvailableCrews,
    int BusyCrews,
    int OfflineCrews,
    int CallsLast7Days);

public sealed record DashboardTrendPoint(DateOnly DateUtc, int Calls);

public sealed record DashboardForecastDistrict(
    int DistrictId,
    string Name,
    double PredictedCalls,
    double LowerBound,
    double UpperBound);

public sealed record DashboardForecast(
    long Id,
    DateTime CreatedAtUtc,
    int HorizonHours,
    string ModelName,
    double? Mae,
    int TrainingSamples,
    double TotalPredictedCalls,
    IReadOnlyList<DashboardForecastDistrict> Districts);

public sealed record OptimizationDistrictBalance(
    int DistrictId,
    string Name,
    int Before,
    int After);

public sealed record DashboardOptimization(
    long Id,
    DateTime CreatedAtUtc,
    DateTime? AppliedAtUtc,
    string Algorithm,
    double TotalRelocationMinutes,
    int AssignmentCount,
    int MoveCount,
    IReadOnlyList<OptimizationDistrictBalance> Districts);

public sealed record Dashboard(
    IReadOnlyList<DashboardDistrict> Districts,
    int TotalCrews,
    int AvailableCrews,
    int BusyCrews,
    int OfflineCrews,
    int ActiveCalls,
    int NewCalls,
    int AssignedCalls,
    int CallsLast24Hours,
    int CallsLast7Days,
    IReadOnlyList<DashboardTrendPoint> CallsTrend,
    IReadOnlyList<DispatchCall> RecentActiveCalls,
    DashboardForecast? LastForecast,
    DashboardOptimization? LastOptimization,
    DateTime UpdatedAtUtc);
