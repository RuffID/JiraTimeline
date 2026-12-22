namespace JiraTimeline.Application.Models;

/// <summary>Участие в снимке и известный статус учётной записи Jira.</summary>
public record Participant(string Id, string Name, int Assigned, int Logs, bool? Active);
