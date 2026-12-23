using System.Text.Json.Serialization;
using JiraTimeline.Application.Models;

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
    public StatusHistory? History { get; init; }
    public required string Priority { get; init; }
    public string? PriorityColor { get; init; }
    public required string AssigneeId { get; init; }
    public required string Assignee { get; init; }
    public required DateTimeOffset Created { get; init; }
    public required DateTimeOffset? Resolved { get; init; }
    public required bool ByStatus { get; init; }
    public IssueContent? Content { get; init; }
    // Восстановление получает новый ключ кэша, даже если версия содержимого уже встречалась.
    [JsonIgnore]
    public Guid? ContentRevision { get; set; }
    public List<EntryRow> Entries { get; init; } = [];
}
