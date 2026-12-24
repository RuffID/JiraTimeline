namespace JiraTimeline.Application.Models;

/// <summary>Состояние до публикации без графа задач и содержимого резервной копии.</summary>
public record PublicationState(Guid Version, string? Warning, bool HasBackup, DateTimeOffset? Updated,
    DateTimeOffset? SyncStarted, int Tasks, int Logs);
