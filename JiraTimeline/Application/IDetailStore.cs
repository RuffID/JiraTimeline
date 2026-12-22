using JiraTimeline.Application.Models;

namespace JiraTimeline.Application;

/// <summary>Дополнительные данные вне массового запроса отчёта.</summary>
public interface IDetailStore
{
    /// <summary>Возвращает null при отсутствии записи, пустую строку для списания без текста.</summary>
    Task<string?> CommentAsync(string site, string key, string id, CancellationToken ct);

    /// <summary>Проверяет принадлежность задачи текущему отчёту.</summary>
    Task<bool> HasIssueAsync(string site, string key, CancellationToken ct);

    /// <summary>Изменяет текст, если у списания осталось прочитанное перед запросом значение.</summary>
    Task<bool> UpdateCommentAsync(string site, string key, string id, string previous, string text, CancellationToken ct);

    /// <summary>Читает данные автора только для текущего сайта.</summary>
    Task<AvatarSource?> FindAsync(string site, string id, CancellationToken ct);

    /// <summary>Записывает результат только при неизменном источнике.</summary>
    Task CacheAsync(string site, string id, string url, Avatar? image, DateTimeOffset now, CancellationToken ct);
}
