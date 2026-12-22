namespace JiraTimeline.Application.Models;

/// <summary>Моменты начала успешного прохода, полной сверки и обновления справочников в UTC.</summary>
public record SyncCheckpoint(DateTimeOffset Started, DateTimeOffset Full, DateTimeOffset Directory);
