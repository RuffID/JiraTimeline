namespace JiraTimeline.Application.Models;

/// <summary>Метаданные вложения без бинарных данных и временных адресов скачивания.</summary>
public record JiraAttachment(string Id, string Filename, long Size, string? MimeType,
    DateTimeOffset Created, JiraAuthor? Author);
