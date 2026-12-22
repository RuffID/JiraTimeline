using JiraTimeline.Application.Models;

namespace JiraTimeline.Application;

/// <summary>Клиент публичных изображений без доступа к токену Jira.</summary>
public interface IAvatarReader
{
    /// <summary>Возвращает только поддерживаемые растровые изображения ограниченного размера.</summary>
    Task<AvatarDownload> LoadAsync(string url, CancellationToken ct);
}
