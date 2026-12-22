namespace JiraTimeline.Application.Models;

/// <summary>Пустой WorklogId обозначает страницу обсуждения с указанным смещением и порядком.</summary>
public record CommentKey(string Site, string IssueId, string WorklogId, int Start, bool Descending);
