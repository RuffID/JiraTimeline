namespace JiraTimeline.Infrastructure.Storage.Rows;

/// <summary>Сериализованный текст списания или одна запрошенная страница обсуждения.</summary>
public class CommentRow
{
    public required string Site { get; init; }
    public required string IssueId { get; init; }
    public required string WorklogId { get; init; }
    public int Start { get; init; }
    public bool Descending { get; init; }
    public required string Payload { get; init; }
    public DateTimeOffset LoadedAt { get; init; }
}
