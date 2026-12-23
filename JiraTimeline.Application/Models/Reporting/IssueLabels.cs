namespace JiraTimeline.Application.Models;

/// <summary>Комбинация значений справочников без сведений об отдельных задачах.</summary>
public record IssueLabels(string Type, string? TypeId, string Priority, string? PriorityColor,
    string Status, string? StatusColor, string? StatusId = null);
