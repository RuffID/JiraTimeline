namespace JiraTimeline.Infrastructure.Storage.Rows;

/// <summary>Затраты одного автора, привязанные к задаче.</summary>
public class EntryRow
{
    public required string Id { get; init; }
    public required DateTimeOffset Started { get; init; }
    public required int Seconds { get; init; }
    public required string AuthorId { get; init; }
    public required string Author { get; init; }
    public string? Comment { get; init; }
}
