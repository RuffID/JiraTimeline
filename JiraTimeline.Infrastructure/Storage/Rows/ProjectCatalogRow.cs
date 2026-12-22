namespace JiraTimeline.Infrastructure.Storage.Rows;

/// <summary>Наличие строки отличает загруженный пустой справочник от первого запуска.</summary>
public class ProjectCatalogRow
{
    public int Id { get; init; } = 1;
    public required string Site { get; init; }
    public List<ProjectRow> Projects { get; init; } = [];
}
