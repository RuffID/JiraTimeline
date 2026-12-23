namespace JiraTimeline.Application.Models;

/// <summary>Страница обсуждения. Следующее смещение вычисляется по фактическому числу записей.</summary>
public record CommentPage(int Start, int Total, IReadOnlyList<IssueComment> Comments)
{
    /// <summary>Только видимые ранее ID, отсутствующие во всём опубликованном обсуждении.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? RemovedIds { get; init; }
}
