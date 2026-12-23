using JiraTimeline.Application.Models;

namespace JiraTimeline.Application;

/// <summary>Чтение опубликованного отчёта и его справочников.</summary>
public interface IReportStore
{
    /// <summary>Возвращает точку синхронизации, если сохранена полная основа для частичного обновления.</summary>
    Task<SyncCheckpoint?> CheckpointAsync(string site, CancellationToken ct);

    /// <summary>Читает затронутые задачи со списаниями для внутреннего слияния.</summary>
    Task<List<Issue>> AffectedAsync(string site, JiraChanges changes, CancellationToken ct);

    /// <summary>При известном ID ищет по нему, по ключу сопоставляет только старые строки без ID.</summary>
    Task<Issue?> IssueAsync(string site, string key, CancellationToken ct, string? jiraId = null);

    /// <summary>Возвращает только снимок текущего источника.</summary>
    Task<Report> LoadAsync(string site, CancellationToken ct, ReportWindow? window = null);

    /// <summary>Читает страницу выбранного справочника без ограничения периода.</summary>
    Task<CatalogPage> CatalogAsync(string site, string kind, string search, int offset, CancellationToken ct);

    /// <summary>Читает только версию опубликованных данных.</summary>
    Task<Guid> VersionAsync(string site, CancellationToken ct);
}
