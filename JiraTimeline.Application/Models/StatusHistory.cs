namespace JiraTimeline.Application.Models;

/// <summary>Полный журнал переходов. Пустой список означает, что Jira не вернула ни одной смены статуса.</summary>
public record StatusHistory(DateTimeOffset ObservedAt, IReadOnlyList<StatusChange> Changes);
