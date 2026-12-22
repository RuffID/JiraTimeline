namespace JiraTimeline.Infrastructure.Storage.Rows;

/// <summary>Единственный опубликованный снимок. Постоянный ключ исключает два активных набора.</summary>
public class ImportRow
{
    public int Id { get; init; } = 1;
    public required string Site { get; init; }
    public required DateTimeOffset Updated { get; init; }
    public List<IssueRow> Issues { get; init; } = [];
}
