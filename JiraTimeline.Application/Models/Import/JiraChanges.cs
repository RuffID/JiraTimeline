namespace JiraTimeline.Application.Models;

/// <summary>Изменённые карточки и независимые изменения списаний по постоянным ID Jira.</summary>
public record JiraChanges(
    IReadOnlyList<Issue> Issues,
    IReadOnlyDictionary<string, List<TimeEntry>> Worklogs,
    IReadOnlySet<string> Deleted);
