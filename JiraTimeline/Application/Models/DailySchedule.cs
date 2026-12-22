namespace JiraTimeline.Application.Models;

/// <summary>Пуск разрешён только в назначенную минуту, один раз в локальную дату сервера.</summary>
public record DailySchedule(bool Enabled, TimeOnly Time, DateOnly? LastRun)
{
    /// <summary>Пропущенные минуты не отрабатываются задним числом.</summary>
    public bool IsDue(DateTimeOffset now)
    {
        return Enabled && now.Hour == Time.Hour && now.Minute == Time.Minute
            && LastRun != DateOnly.FromDateTime(now.DateTime);
    }
}
