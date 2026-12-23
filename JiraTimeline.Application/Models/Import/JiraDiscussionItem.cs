namespace JiraTimeline.Application.Models;

/// <summary>Последняя доступная версия сообщения обсуждения по постоянному ID комментария.</summary>
public record JiraDiscussionItem(string Id, JiraAuthor? Author, JiraNote Note);
