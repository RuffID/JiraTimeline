namespace JiraTimeline.Application.Models;

/// <summary>Время и часовой пояс относятся к серверу.</summary>
public record ScheduleSettings(bool Enabled, string Time, string Zone, string ServerTime);
