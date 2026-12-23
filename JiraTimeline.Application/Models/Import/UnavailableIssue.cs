namespace JiraTimeline.Application.Models;

/// <summary>Сбой полной сверки. Список ID доступен только после повторного чтения карточки и всех списаний.</summary>
public sealed record UnavailableIssue(string Key, string Id, IReadOnlySet<string>? VisibleWorklogs);
