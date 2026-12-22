namespace JiraTimeline.Application.Models;

/// <summary>Публичный прогресс импорта без параметров подключения и внутренних ошибок.</summary>
public record SyncState(bool Running, int Count, string? Error, long Revision, bool ProjectsOnly = false,
    bool Scheduled = false, int Projects = 0);
