namespace JiraTimeline.Application.Models;

/// <summary>Страница обсуждения. Следующее смещение вычисляется по фактическому числу записей.</summary>
public record CommentPage(int Start, int Total, IReadOnlyList<IssueComment> Comments);
