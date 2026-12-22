using JiraTimeline.Application.Models;

namespace JiraTimeline.Application;

/// <summary>Чтение и атомарная публикация одного отчёта.</summary>
public interface IReportStore
{
    /// <summary>Возвращает только снимок текущего источника.</summary>
    Task<Report> LoadAsync(string site, CancellationToken ct);

    /// <summary>Заполняет справочник при первом входе, сохраняя прежний отчёт.</summary>
    Task SaveProjectsAsync(string site, IReadOnlyList<JiraProject> projects, CancellationToken ct);

    /// <summary>Публикует проекты, пользователей и полный снимок одной транзакцией.</summary>
    Task ReplaceAsync(Report report, IReadOnlyCollection<JiraUser> users, CancellationToken ct);
}
