namespace Web.Models;

public sealed record ArchitectureComponentStatus(
    string State,
    string Label,
    string Detail,
    DateTime CheckedAtUtc);

public sealed record ArchitectureActivity(
    string Key,
    string Type,
    string Title,
    string Detail,
    DateTime OccurredAtUtc);

public sealed record ArchitectureStatus(
    IReadOnlyDictionary<string, ArchitectureComponentStatus> Components,
    IReadOnlyList<ArchitectureActivity> Activities,
    DateTime CheckedAtUtc);
