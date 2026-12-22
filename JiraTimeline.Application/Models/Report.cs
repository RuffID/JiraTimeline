namespace JiraTimeline.Application.Models;

/// <summary>В ответе Projects равен null до загрузки справочника или при повторном чтении версии.
/// При частичной записи null сохраняет текущий каталог проектов.</summary>
public record Report(string Site, DateTimeOffset? Updated, IReadOnlyList<Issue> Issues,
    IReadOnlyList<JiraProject>? Projects)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public DateOnly? ScheduledFor { get; init; }
    public Guid Version { get; init; }
    public ReportIndex? Index { get; init; }
    public bool More { get; init; }
    public DateTimeOffset? PreviousUpdated { get; init; }
    public string? Warning { get; init; }
}
