using System.ComponentModel.DataAnnotations;

namespace Web.Models;

public record District(int Id, string Name);
public record Crew(int Id, string Code, string Status, int DistrictId, string District);
public record DispatchCall(long Id, string Type, int Priority, string District, DateTime CreatedAtUtc, string Status, string? Crew);
public record CallsPage(IReadOnlyList<DispatchCall> Calls, IReadOnlyList<District> Districts,
    IReadOnlyList<Crew> AvailableCrews, string? Status, NewCall Input, int Page, bool HasNextPage);
public record Dashboard(IReadOnlyList<District> Districts, IReadOnlyList<Crew> Crews,
    IReadOnlyList<DispatchCall> ActiveCalls, DateTime? LastForecast, DateTime? LastOptimization);
public record CrewsPage(IReadOnlyList<Crew> Crews, IReadOnlyList<District> Districts);

public sealed class NewCall
{
    [Required(ErrorMessage = "Укажите тип вызова."), StringLength(80, ErrorMessage = "Тип вызова должен содержать не более 80 символов.")]
    public string Type { get; set; } = "";

    [Range(1, 3, ErrorMessage = "Выберите приоритет от 1 до 3.")]
    public int Priority { get; set; } = 2;

    [Range(1, int.MaxValue, ErrorMessage = "Выберите район.")]
    public int DistrictId { get; set; }
}

public static class StatusText
{
    public static string Label(string status) => status switch
    {
        "New" => "Новый", "Assigned" => "Назначен", "Completed" => "Завершён",
        "Available" => "Свободна", "Busy" => "Занята", "Offline" => "Недоступна",
        _ => status
    };
}
