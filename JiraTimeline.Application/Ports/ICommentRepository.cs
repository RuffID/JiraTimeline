using JiraTimeline.Application.Models;

namespace JiraTimeline.Application;

/// <summary>Подготавливает вставку или атомарно заменяет известную версию ответа.</summary>
public interface ICommentRepository : ICommentReader
{
    /// <summary>Добавляет первый ответ в текущую сессию.</summary>
    void Add<T>(CommentKey key, CachedComment<T> data) where T : notnull;

    /// <summary>Обновляет только ранее прочитанную версию и сообщает, совпала ли она.</summary>
    Task<bool> TryUpdateAsync<T>(CommentKey key, CachedComment<T> data, DateTimeOffset previous,
        CancellationToken ct) where T : notnull;
}
