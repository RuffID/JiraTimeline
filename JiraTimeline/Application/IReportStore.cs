using JiraTimeline.Application.Models;

namespace JiraTimeline.Application;

/// <summary>Чтение и атомарная публикация одного отчёта.</summary>
public interface IReportStore
{
    /// <summary>Возвращает только снимок текущего источника.</summary>
    Task<Report> LoadAsync(string site, CancellationToken ct, ReportWindow? window = null);

    /// <summary>Читает страницу выбранного справочника без ограничения периода.</summary>
    Task<CatalogPage> CatalogAsync(string site, string kind, string search, int offset, CancellationToken ct);

    /// <summary>Заполняет справочник при первом входе, сохраняя прежний отчёт.</summary>
    Task SaveProjectsAsync(string site, IReadOnlyList<JiraProject> projects, CancellationToken ct);

    /// <summary>Публикует проекты, пользователей и полный снимок одной транзакцией.</summary>
    Task ReplaceAsync(Report report, IReadOnlyCollection<JiraUser> users, CancellationToken ct);

    /// <summary>Читает только версию опубликованных данных.</summary>
    Task<Guid> VersionAsync(string site, CancellationToken ct);

    /// <summary>Меняет местами текущий и предыдущий отчёты при совпадении ожидаемой версии.</summary>
    Task<bool> RestoreAsync(string site, Guid expected, CancellationToken ct);
}
