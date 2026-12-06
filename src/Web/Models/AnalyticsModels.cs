namespace Web.Models;

public record HistoricalHour(int DistrictId, DateTime HourUtc, int CallsCount);
public record ForecastDistrict(int DistrictId, string Name);
public record ForecastRequest(int HorizonHours, DateTime StartAtUtc, IReadOnlyList<ForecastDistrict> Districts,
    IReadOnlyList<HistoricalHour> History);
public record ForecastPoint(int DistrictId, DateTime ForecastAtUtc, double PredictedCalls, double LowerBound, double UpperBound);
public record ForecastResponse(string ModelName, double? Mae, int TrainingSamples, int HorizonHours, IReadOnlyList<ForecastPoint> Items);
public record NycForecastResponse(string ModelName, double Mae, int TrainingSamples, int HorizonHours,
    IReadOnlyList<ForecastPoint> Items, IReadOnlyList<ForecastDistrict> Districts,
    DateOnly TrainingStart, DateOnly TrainingEndExclusive, string TimeZone);
public record CrewPosition(int CrewId, int CurrentDistrictId);
public record DistrictDemand(int DistrictId, double ForecastCalls);
public record TravelTime(int FromDistrictId, int ToDistrictId, double Minutes);
public record OptimizeRequest(IReadOnlyList<CrewPosition> Crews, IReadOnlyList<DistrictDemand> Districts,
    IReadOnlyList<TravelTime> TravelTimes);
public record CrewRecommendation(int CrewId, int TargetDistrictId, double EstimatedTravelMinutes);
public record DistrictCoverage(int DistrictId, double ForecastCalls, int CrewsAssigned);
public record OptimizeResponse(string Algorithm, double TotalRelocationMinutes, IReadOnlyList<CrewRecommendation> Assignments,
    IReadOnlyList<DistrictCoverage> DistrictCoverage);

public record ForecastRun(long Id, DateTime CreatedAtUtc, int HorizonHours, string ModelName, double? Mae, int TrainingSamples);
public record OptimizationRun(long Id, long ForecastRunId, DateTime CreatedAtUtc, string Algorithm,
    double TotalRelocationMinutes, DateTime? AppliedAtUtc);
public record PlanLine(int CrewId, string CrewCode, int OriginDistrictId, int TargetDistrictId, double EstimatedTravelMinutes);
public record ForecastPage(IReadOnlyList<ForecastRun> Runs, ForecastRun? Selected, IReadOnlyList<ForecastPoint> Points,
    IReadOnlyList<District> Districts);
public record OptimizationPage(IReadOnlyList<ForecastRun> Forecasts, IReadOnlyList<OptimizationRun> Runs,
    OptimizationRun? Selected, IReadOnlyList<PlanLine> Lines, IReadOnlyList<District> Districts, long? RequestedForecastId);
