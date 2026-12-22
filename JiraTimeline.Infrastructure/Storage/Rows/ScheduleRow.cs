namespace JiraTimeline.Infrastructure.Storage.Rows;

/// <summary>Ежедневное расписание единственного экземпляра сайта в локальном времени узла.</summary>
public class ScheduleRow
{
    public int Id { get; init; } = 1;
    public bool Enabled { get; set; }
    public TimeOnly Time { get; set; }
    public DateOnly? LastRun { get; set; }
    public DateOnly? LastSuccess { get; set; }
    public DateTimeOffset? EnabledAt { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
}
