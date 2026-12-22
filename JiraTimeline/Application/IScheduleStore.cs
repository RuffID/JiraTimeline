using JiraTimeline.Application.Models;

namespace JiraTimeline.Application;

/// <summary>Хранение настроек и отметки ежедневного запуска отдельно от отчёта.</summary>
public interface IScheduleStore
{
    /// <summary>Читает единственную настройку, созданную при подготовке сайта.</summary>
    Task<DailySchedule> ReadAsync(CancellationToken ct);

    /// <summary>Изменяет время без сброса отметки уже выполненного запуска.</summary>
    Task SaveAsync(bool enabled, TimeOnly time, CancellationToken ct);

    /// <summary>Отмечает старт попытки до первого обращения к Jira.</summary>
    Task MarkAsync(DateOnly date, CancellationToken ct);
}
