namespace JiraTimeline.Application.Models;

/// <summary>Задаёт ожидаемую версию, замену архива и способ применения задач.</summary>
public record PublicationChange(Guid Expected, DateTimeOffset? PreviousUpdated, string? Warning,
    bool PreserveBackup, bool ReplaceAll);
