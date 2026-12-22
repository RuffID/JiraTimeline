namespace JiraTimeline.Application.Models;

/// <summary>Задача выбранной версии отчёта. Очередь не хранит зависимости HTTP-запроса.</summary>
public record IssueRefresh(Issue Original, Guid Version);
