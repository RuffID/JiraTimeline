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
    public string? JiraId { get; init; }

    /// <summary>До первой загрузки журнала история неизвестна.</summary>
    public StatusHistory? History { get; init; }

    /// <summary>Редакция для обновления открытого обсуждения, без передачи самого документа.</summary>
    public Guid? ContentRevision { get; init; }

    /// <summary>Заполняется только для импорта и внутреннего сравнения снимков.</summary>
    [JsonIgnore]
    public IssueContent? Content { get; init; }
}
