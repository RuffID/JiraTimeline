using EFCoreLibrary.Abstractions.Database.Repository.Base;
using JiraTimeline.Application;
using JiraTimeline.Application.Models;
using JiraTimeline.Infrastructure.Storage.Rows;
using Microsoft.EntityFrameworkCore;

namespace JiraTimeline.Infrastructure.Storage;

/// <summary>Единственная строка расписания не зависит от замены снимка Jira.</summary>
public class ScheduleStore(
    IContextQueryRepository<ScheduleRow, TimelineContext> rows,
    TimeProvider clock) : IScheduleStore
{
    /// <inheritdoc />
    public Task<DailySchedule> ReadAsync(CancellationToken ct)
    {
        return rows.Query(asNoTracking: true)
            .Select(row => new DailySchedule(row.Enabled, row.Time, row.LastRun,
                row.LastSuccess, row.EnabledAt, row.StartedAt)).SingleAsync(ct);
    }

    /// <inheritdoc />
    public async Task SaveAsync(bool enabled, TimeOnly time, CancellationToken ct)
    {
        DateTimeOffset now = clock.GetUtcNow();
        await rows.Query().ExecuteUpdateAsync(setters => setters
            .SetProperty(row => row.EnabledAt, row => row.Enabled != enabled || row.Time != time ? now : row.EnabledAt)
            .SetProperty(row => row.Enabled, enabled)
            .SetProperty(row => row.Time, time), ct);
    }

    /// <inheritdoc />
    public async Task MarkAsync(DateOnly date, CancellationToken ct)
    {
        DateTimeOffset now = clock.GetUtcNow();
        await rows.Query().ExecuteUpdateAsync(setters => setters.SetProperty(row => row.LastRun, date)
            .SetProperty(row => row.StartedAt, now), ct);
    }
}
