namespace JiraTimeline.Application.Models;

/// <summary>Публичный прогресс импорта без параметров подключения и внутренних ошибок.</summary>
public record SyncState(bool Running, int Count, string? Error, long Revision, bool ProjectsOnly = false,
    bool Scheduled = false, int Projects = 0)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public DateOnly? ScheduledFor { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public Guid? RestoreVersion { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public IssueRefresh? IssueRefresh { get; init; }
    public bool RefreshingIssue => IssueRefresh is not null;
    public bool Full { get; init; }
    public bool Incremental { get; init; }
    public DateTimeOffset? CheckedAt { get; init; }
    public Guid Version { get; init; }
    public bool Restoring => RestoreVersion.HasValue;
}
