namespace JiraTimeline.Application.Models;

/// <summary>Поля строки поиска по задачам, списаниям или профилям.</summary>
public record CatalogItem(string Key, string Name, string? TypeId, string? Type, string? Status,
    string? StatusColor, string? AuthorId, DateTimeOffset? Started, int Seconds, bool? Active);
