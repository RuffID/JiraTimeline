using EFCoreLibrary.Abstractions.Database;
using EFCoreLibrary.Abstractions.Database.Repository.Base;
using JiraTimeline.Application;
using JiraTimeline.Application.Models;
using JiraTimeline.Infrastructure.Storage.Rows;
using Microsoft.EntityFrameworkCore;

namespace JiraTimeline.Infrastructure.Storage;

/// <summary>Единственная строка расписания не зависит от замены снимка Jira.</summary>
public class ScheduleStore(
    IContextQueryRepository<ScheduleRow, TimelineContext> rows,
    IContextCreateItemRepository<ScheduleRow, TimelineContext> writer,
    IUnitOfWorkContext<TimelineContext> unit) : IScheduleStore
{
    /// <inheritdoc />
    public async Task<DailySchedule> ReadAsync(CancellationToken ct)
    {
        DailySchedule? schedule = await rows.Query(asNoTracking: true)
            .Select(row => new DailySchedule(row.Enabled, row.Time, row.LastRun)).SingleOrDefaultAsync(ct);
        return schedule ?? new DailySchedule(false, new TimeOnly(3, 0), null);
    }

    /// <inheritdoc />
    public async Task SaveAsync(bool enabled, TimeOnly time, CancellationToken ct)
    {
        ScheduleRow? row = await rows.Query().SingleOrDefaultAsync(ct);
        if (row is null)
        {
            row = new ScheduleRow();
            writer.Create(row);
        }

        row.Enabled = enabled;
        row.Time = time;
        await unit.SaveChangesAsync(ct);
    }

    /// <inheritdoc />
    public async Task MarkAsync(DateOnly date, CancellationToken ct)
    {
        await rows.Query().ExecuteUpdateAsync(setters => setters.SetProperty(row => row.LastRun, date), ct);
    }
}
