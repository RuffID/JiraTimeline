namespace JiraTimeline.Application.Models;

/// <summary>Дата успешного получения из Jira относится и к пустому ответу.</summary>
public record CachedComment<T>(T Value, DateTimeOffset LoadedAt) where T : notnull;
