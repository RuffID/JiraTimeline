namespace JiraTimeline.Application.Models;

/// <summary>Проект Jira с постоянным идентификатором, текущим ключом и отображаемым названием.</summary>
public record JiraProject(string Id, string Key, string Name);
