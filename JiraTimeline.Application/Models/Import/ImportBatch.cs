namespace JiraTimeline.Application.Models;

/// <summary>Для частичной записи Originals содержит исходные версии затронутых задач, для полной — null.</summary>
public record ImportBatch(Report Report, IReadOnlyCollection<JiraUser> Users, SyncCheckpoint? Checkpoint = null,
    IReadOnlyList<Issue>? Originals = null, DateTimeOffset? ExpectedStart = null, Guid? IssueVersion = null);
