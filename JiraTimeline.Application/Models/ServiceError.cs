namespace JiraTimeline.Application.Models;

/// <summary>Ожидаемые отказы единственного экрана.</summary>
public enum ServiceError
{
    Unauthorized,
    Busy,
    StaleReport,
    InvalidRange,
    InvalidExport,
    ExportFailed,
    InvalidSchedule,
    MissingEntry,
    MissingIssue,
    DiscussionUnavailable
}
