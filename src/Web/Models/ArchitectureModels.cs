namespace Web.Models;

public sealed record ArchitectureComponentStatus(
    string State,
    string Label,
    string Detail,
    DateTime CheckedAtUtc);

public sealed record ArchitectureTraceStep(
    string Component,
    string Layer,
    string Title,
    string Subtitle,
    string Description,
    string TechnicalDetail,
    string TransferLabel);

public sealed record ArchitectureTrace(
    string Title,
    string Summary,
    IReadOnlyList<ArchitectureTraceStep> Steps);

public sealed record ArchitectureActivity(
    string Key,
    string Type,
    string Title,
    string Detail,
    DateTime OccurredAtUtc,
    string TraceKey);

public sealed record ArchitectureStatus(
    IReadOnlyDictionary<string, ArchitectureComponentStatus> Components,
    IReadOnlyList<ArchitectureActivity> Activities,
    IReadOnlyDictionary<string, ArchitectureTrace> Traces,
    DateTime CheckedAtUtc);
