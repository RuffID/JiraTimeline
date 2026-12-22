using JiraTimeline.Application.Models;

namespace JiraTimeline.Application.Publishing;

/// <summary>Атомарно публикует результат задания очереди.</summary>
public interface IReportPublisher
{
    /// <summary>Заполняет справочник при первом входе, сохраняя прежний отчёт.</summary>
    Task SaveProjectsAsync(string site, IReadOnlyList<JiraProject> projects, CancellationToken ct);

    /// <summary>Публикует проекты, пользователей и полный снимок одной транзакцией.</summary>
    Task ReplaceAsync(Report report, IReadOnlyCollection<JiraUser> users, CancellationToken ct)
    {
        return PublishAsync(new ImportBatch(report, users), ct);
    }

    /// <summary>Публикует полный или частичный импорт вместе с точкой следующего чтения.</summary>
    Task PublishAsync(ImportBatch batch, CancellationToken ct);

    /// <summary>Меняет местами текущий и предыдущий отчёты при совпадении ожидаемой версии.</summary>
    Task<bool> RestoreAsync(string site, Guid expected, CancellationToken ct);
}
