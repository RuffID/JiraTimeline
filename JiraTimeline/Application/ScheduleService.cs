using System.Globalization;
using System.Security.Claims;
using JiraTimeline.Application.Models;

namespace JiraTimeline.Application;

/// <summary>Настройка расписания администратором и запуск по локальному времени сервера.</summary>
public class ScheduleService(IScheduleStore store, SyncQueue queue, TimeProvider clock, ILogger<ScheduleService> logger)
{
    private const string FORMAT = "HH:mm";

    /// <summary>Отдаёт вместе с настройкой показание часов узла.</summary>
    public async Task<ServiceResult<ScheduleSettings>> ReadAsync(ClaimsPrincipal user, CancellationToken ct)
    {
        if (!Dashboard.IsAdmin(user))
        {
            return ServiceResult<ScheduleSettings>.Fail(ServiceError.Unauthorized);
        }

        DailySchedule schedule = await store.ReadAsync(ct);
        return Describe(schedule.Enabled, schedule.Time);
    }

    /// <summary>Принимает только локальное время с точностью до минуты.</summary>
    public async Task<ServiceResult<ScheduleSettings>> SaveAsync(ClaimsPrincipal user, bool enabled, string? time, CancellationToken ct)
    {
        if (!Dashboard.IsAdmin(user))
        {
            return ServiceResult<ScheduleSettings>.Fail(ServiceError.Unauthorized);
        }

        if (!TimeOnly.TryParseExact(time, FORMAT, CultureInfo.InvariantCulture, DateTimeStyles.None, out TimeOnly value))
        {
            return ServiceResult<ScheduleSettings>.Fail(ServiceError.InvalidSchedule);
        }

        await store.SaveAsync(enabled, value, ct);
        logger.LogInformation("Администратор изменил расписание Jira. Включено {Enabled}, время {Time}", enabled, time);
        return Describe(enabled, value);
    }

    /// <summary>Ручной импорт и таймер используют одну очередь. После пропущенной минуты запусков нет.</summary>
    public async Task TickAsync(CancellationToken ct)
    {
        DailySchedule schedule = await store.ReadAsync(ct);
        DateTimeOffset now = clock.GetLocalNow();
        if (!schedule.IsDue(now))
        {
            return;
        }

        ServiceResult<SyncState> started = queue.Start(scheduled: true);
        if (started.Error is not null)
        {
            logger.LogInformation("На время расписания уже идёт загрузка Jira");
            return;
        }

        await store.MarkAsync(DateOnly.FromDateTime(now.DateTime), ct);
    }

    /// <summary>Формат настроек не зависит от локали ОС.</summary>
    private ServiceResult<ScheduleSettings> Describe(bool enabled, TimeOnly time)
    {
        ScheduleSettings data = new(enabled, time.ToString(FORMAT, CultureInfo.InvariantCulture),
            clock.LocalTimeZone.Id, clock.GetLocalNow().ToString("HH:mm zzz", CultureInfo.InvariantCulture));
        return ServiceResult<ScheduleSettings>.Success(data);
    }
}
