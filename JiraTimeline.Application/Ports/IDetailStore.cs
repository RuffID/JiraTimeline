using JiraTimeline.Application.Models;

namespace JiraTimeline.Application;

/// <summary>Дополнительные данные вне массового запроса отчёта.</summary>
public interface IDetailStore
{
    /// <summary>Проверяет принадлежность задачи текущему отчёту.</summary>
    Task<bool> HasIssueAsync(string site, string key, CancellationToken ct);

    /// <summary>Проверяет тип задачи по текущему снимку.</summary>
    Task<bool> HasTypeAsync(string site, string id, CancellationToken ct);

    /// <summary>Находит ID проекта по ключу в справочнике текущего сайта, включая проекты без задач.</summary>
    Task<string?> ProjectIdAsync(string site, string key, CancellationToken ct);

    /// <summary>Читает данные автора только для текущего сайта.</summary>
    Task<AvatarSource?> FindAsync(string site, string id, CancellationToken ct);

    /// <summary>Записывает результат только при неизменном источнике.</summary>
    Task CacheAsync(string site, string id, string url, AvatarDownload result, DateTimeOffset now, CancellationToken ct);
}
