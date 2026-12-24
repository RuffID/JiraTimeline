namespace JiraTimeline.Application.Models;

/// <summary>Версии доступных изображений по ключу проекта, ID типа и accountId. Пустая версия означает отсутствие файла.</summary>
public record ImageVersions(
    Dictionary<string, string?> Projects,
    Dictionary<string, string?> Types,
    Dictionary<string, string?> Avatars);
