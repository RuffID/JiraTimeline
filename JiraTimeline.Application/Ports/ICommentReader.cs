using JiraTimeline.Application.Models;

namespace JiraTimeline.Application;

/// <summary>Читает опубликованные комментарии и ранее загруженные ответы Jira.</summary>
public interface ICommentReader
{
    /// <summary>Читает все доступные комментарии только запрошенной редакции опубликованной задачи.</summary>
    Task<CachedComment<IReadOnlyList<JiraDiscussionItem>>?> SnapshotAsync(
        string site, string key, Guid revision, CancellationToken ct);

    /// <summary>Читает заметку одного списания из указанной редакции задачи.</summary>
    Task<CachedComment<string>?> PublishedWorklogAsync(string site, string key, string id, Guid revision, CancellationToken ct);

    /// <summary>Проверяет задачу и при необходимости списание в текущем отчёте сайта.</summary>
    Task<string?> ResolveAsync(string site, string key, string? worklogId, CancellationToken ct);

    /// <summary>Возвращает null, только если комментарий или страница ещё не загружались.</summary>
    Task<CachedComment<T>?> FindAsync<T>(CommentKey key, CancellationToken ct) where T : notnull;
}
