using JiraTimeline.Application.Models;

namespace JiraTimeline.Application;

/// <summary>Читает данные Jira только по запросу открытой карточки.</summary>
public interface IDiscussionSource
{
    /// <summary>Возвращает актуальный текст одного списания.</summary>
    Task<string> WorklogAsync(string key, string id, CancellationToken ct);

    /// <summary>Читает одну страницу обсуждения задачи, начиная с указанной позиции.</summary>
    Task<CommentPage> CommentsAsync(string key, int start, bool descending, CancellationToken ct);
}
