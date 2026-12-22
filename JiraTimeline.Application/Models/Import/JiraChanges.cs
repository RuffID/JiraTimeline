namespace JiraTimeline.Application.Models;

/// <summary>Изменённые карточки и независимые изменения списаний по постоянным ID Jira.</summary>
public record JiraChanges(
    IReadOnlyList<Issue> Completed,
    IReadOnlySet<string> Reopened,
    IReadOnlyDictionary<string, List<TimeEntry>> Worklogs,
    IReadOnlySet<string> Deleted);
