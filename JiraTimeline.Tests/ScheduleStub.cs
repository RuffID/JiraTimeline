using JiraTimeline.Application;
using JiraTimeline.Domain;

namespace JiraTimeline.Tests;

/// <summary>Исключает обращение к расписанию при ручном импорте и восстановлении.</summary>
internal class ScheduleStub : IScheduleStore
{
    /// <inheritdoc />
    public Task<DailySchedule> ReadAsync(CancellationToken ct)
    {
        throw new InvalidOperationException("Ручная операция не читает расписание.");
    }

    /// <inheritdoc />
    public Task SaveAsync(bool enabled, TimeOnly time, CancellationToken ct)
    {
        throw new InvalidOperationException("Ручная операция не изменяет расписание.");
    }

    /// <inheritdoc />
    public Task MarkAsync(DateOnly date, CancellationToken ct)
    {
        throw new InvalidOperationException("Ручная операция не отмечает плановую попытку.");
    }
}
