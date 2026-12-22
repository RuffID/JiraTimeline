namespace JiraTimeline.Application.Models;

/// <summary>Последняя попытка и успешно опубликованный день по серверному расписанию.</summary>
public record DailySchedule(bool Enabled, TimeOnly Time, DateOnly? LastRun,
    DateOnly? LastSuccess = null, DateTimeOffset? EnabledAt = null, DateTimeOffset? StartedAt = null)
{
    /// <summary>Возвращает только последнее пропущенное задание с учётом времени включения и следующего запуска.</summary>
    public DateOnly? Due(DateTimeOffset now, TimeZoneInfo zone)
    {
        if (!Enabled)
        {
            return null;
        }

        DateTime local = TimeZoneInfo.ConvertTime(now, zone).DateTime;
        DateTime target = local.Date.Add(Time.ToTimeSpan());
        if (target > local)
        {
            target = target.AddDays(-1);
        }

        DateOnly day = DateOnly.FromDateTime(target);
        if (LastSuccess >= day || target.AddDays(1) - local <= TimeSpan.FromHours(3))
        {
            return null;
        }

        if (EnabledAt is { } activated && TimeZoneInfo.ConvertTime(activated, zone).DateTime >= target.AddMinutes(1))
        {
            return null;
        }

        if (LastRun == day && StartedAt > now.AddMinutes(-15))
        {
            return null;
        }

        return day;
    }
}
