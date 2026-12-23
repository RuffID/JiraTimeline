namespace JiraTimeline.Application.Models;

/// <summary>Состояние из журнала с доступными сведениями о категории Jira.</summary>
public record StatusValue(string? Id, string? Name, string? Color);
