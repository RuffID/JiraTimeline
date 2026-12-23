namespace JiraTimeline.Infrastructure.Storage.Rows;

/// <summary>Поля Jira на момент успешного импорта.</summary>
public class IssueRow
{
    public required string Key { get; init; }
    public string? JiraId { get; init; }
    public int ImportId { get; init; } = 1;
    public required string Summary { get; init; }
    public required string Project { get; init; }
    public required string Type { get; init; }
    public string? TypeId { get; init; }
    public required string Status { get; init; }
    public string? StatusId { get; init; }
    public string? StatusColor { get; init; }
    public required string Priority { get; init; }
    public string? PriorityColor { get; init; }
    public required string AssigneeId { get; init; }
    public required string Assignee { get; init; }
    public required DateTimeOffset Created { get; init; }
    public required DateTimeOffset? Resolved { get; init; }
    public required bool ByStatus { get; init; }
    public List<EntryRow> Entries { get; init; } = [];
}
