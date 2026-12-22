namespace JiraTimeline.Application.Models;

/// <summary>Дата относится к задачам. Projects равен null только до первой загрузки справочника.</summary>
public record Report(string Site, DateTimeOffset? Updated, IReadOnlyList<Issue> Issues,
    IReadOnlyList<JiraProject>? Projects);
