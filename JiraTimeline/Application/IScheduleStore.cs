using JiraTimeline.Application.Models;

namespace JiraTimeline.Application;

/// <summary>Хранение настроек и отметки ежедневного запуска отдельно от отчёта.</summary>
public interface IScheduleStore
{
    /// <summary>Возвращает выключенную настройку до первого сохранения.</summary>
    Task<DailySchedule> ReadAsync(CancellationToken ct);

    /// <summary>Изменяет время без сброса отметки уже выполненного запуска.</summary>
    Task SaveAsync(bool enabled, TimeOnly time, CancellationToken ct);

    /// <summary>Запоминает дату принятой команды расписания.</summary>
    Task MarkAsync(DateOnly date, CancellationToken ct);
}
