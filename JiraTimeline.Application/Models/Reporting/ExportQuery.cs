namespace JiraTimeline.Application.Models;

/// <summary>Порядок отобранных ключей и контрольные итоги экрана. Подпись фильтров нужна только для печати.</summary>
public record ExportQuery(Guid Version, DateTimeOffset Start, DateTimeOffset End, bool Done,
    string TimeZone, string[] Keys, string? Author, string? Filters, int Entries, long Seconds,
    string[]? ProjectKeys = null, bool Created = false, string[]? Authors = null, bool All = false);
