using System.Text.Json.Serialization;

namespace JiraTimeline.Application.Models;

/// <summary>Решённая задача и все доступные списания, включая списания вне дат её жизни.</summary>
public record Issue(
    string Key, string Summary, string Project, string Type, string Status, string Priority,
    string AssigneeId, string Assignee, DateTimeOffset Created, DateTimeOffset Resolved,
    bool ByStatus, IReadOnlyList<TimeEntry> Entries, string? StatusColor = null, string? PriorityColor = null,
    string? TypeId = null, [property: JsonIgnore] string? AssigneeAvatarUrl = null,
    [property: JsonIgnore] string? AssigneeAccountType = null)
{
    /// <summary>Постоянный ID Jira сохраняется при смене ключа или проекта.</summary>
    [JsonIgnore]
    public string? JiraId { get; init; }
}
