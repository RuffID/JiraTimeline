namespace JiraTimeline.Application.Models;

/// <summary>Смена статуса в порядке журнала Jira, в том числе при совпадении времени.</summary>
public record StatusChange(string ChangeId, DateTimeOffset At, StatusValue From, StatusValue To);
