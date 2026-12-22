using System.Globalization;
using System.Security.Claims;
using JiraTimeline.Application.Models;
using JiraTimeline.Domain;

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
    public async Task<ServiceResult<ScheduleSettings>> SaveAsync(ClaimsPrincipal user, bool? enabled, string? time, CancellationToken ct)
    {
        if (!Dashboard.IsAdmin(user))
        {
            return ServiceResult<ScheduleSettings>.Fail(ServiceError.Unauthorized);
        }

        if (enabled is null || !TimeOnly.TryParseExact(time, FORMAT, CultureInfo.InvariantCulture, DateTimeStyles.None, out TimeOnly value))
        {
            return ServiceResult<ScheduleSettings>.Fail(ServiceError.InvalidSchedule);
        }

        await store.SaveAsync(enabled.Value, value, ct);
        logger.LogInformation("Администратор изменил расписание Jira. Включено {Enabled}, время {Time}", enabled, time);
        return Describe(enabled.Value, value);
    }

    /// <summary>Догоняет пропущенный запуск, если до следующего больше трёх часов.</summary>
    public async Task TickAsync(CancellationToken ct)
    {
        DailySchedule schedule = await store.ReadAsync(ct);
        DateOnly? target = schedule.Due(clock.GetUtcNow(), clock.LocalTimeZone);
        if (target is null)
        {
            return;
        }

        ServiceResult<SyncState> started = queue.Start(scheduledFor: target);
        if (started.Error is not null)
        {
            logger.LogDebug("На время расписания уже идёт загрузка Jira");
        }
    }

    /// <summary>Формат настроек не зависит от локали ОС.</summary>
    private ServiceResult<ScheduleSettings> Describe(bool enabled, TimeOnly time)
    {
        ScheduleSettings data = new(enabled, time.ToString(FORMAT, CultureInfo.InvariantCulture),
            clock.LocalTimeZone.Id, clock.GetLocalNow().ToString("HH:mm zzz", CultureInfo.InvariantCulture));
        return ServiceResult<ScheduleSettings>.Success(data);
    }
}
