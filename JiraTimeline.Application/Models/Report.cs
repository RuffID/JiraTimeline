namespace JiraTimeline.Application.Models;

/// <summary>Дата относится к задачам. Projects равен null только до первой загрузки справочника.</summary>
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
