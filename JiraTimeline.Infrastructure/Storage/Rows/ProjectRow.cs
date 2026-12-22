namespace JiraTimeline.Infrastructure.Storage.Rows;

/// <summary>Проект справочника может не иметь ни одной задачи в отчёте.</summary>
public class ProjectRow
{
    public required string Id { get; init; }
    public required string Key { get; init; }
    public required string Name { get; init; }
}
