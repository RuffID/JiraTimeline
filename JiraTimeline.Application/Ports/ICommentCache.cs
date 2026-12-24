using JiraTimeline.Application.Models;

namespace JiraTimeline.Application;

/// <summary>Кэш открытых пользователем списаний и страниц обсуждения вне снимка отчёта.</summary>
public interface ICommentCache : ICommentReader
{
    /// <summary>Сохраняет ответ, если за время запроса никто не обновил запись. Возвращает выигравшую версию.</summary>
    Task<CachedComment<T>> SaveAsync<T>(CommentKey key, CachedComment<T> data, DateTimeOffset? previous,
        CancellationToken ct) where T : notnull;
}
