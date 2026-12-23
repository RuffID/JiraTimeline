using System.Text.Json.Serialization;

namespace JiraTimeline.Application.Models;

/// <summary>Задача со всеми списаниями. Дата решения есть только в категории «Готово».</summary>
public record Issue(
    string Key, string Summary, string Project, string Type, string Status, string Priority,
    string AssigneeId, string Assignee, DateTimeOffset Created, DateTimeOffset? Resolved,
    bool ByStatus, IReadOnlyList<TimeEntry> Entries, string? StatusColor = null, string? PriorityColor = null,
    string? TypeId = null, [property: JsonIgnore] string? AssigneeAvatarUrl = null,
    [property: JsonIgnore] string? AssigneeAccountType = null, string? StatusId = null)
{
    /// <summary>Постоянный ID Jira сохраняется при смене ключа или проекта.</summary>
    [JsonIgnore]
    public string? JiraId { get; init; }
}
