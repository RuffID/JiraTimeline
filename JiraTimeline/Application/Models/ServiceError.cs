namespace JiraTimeline.Application.Models;

/// <summary>Ожидаемые отказы единственного экрана.</summary>
public enum ServiceError
{
    Unauthorized,
    Busy,
    InvalidSchedule,
    MissingEntry,
    MissingIssue,
    DiscussionUnavailable
}
