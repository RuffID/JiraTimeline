using JiraTimeline.Application.Models;

namespace JiraTimeline.Application;

/// <summary>Читает только метаданные локального кеша изображений.</summary>
public interface IImageIndex
{
    /// <summary>Возвращает версии без файлов и внешних адресов.</summary>
    Task<ImageVersions> VersionsAsync(string site, CancellationToken ct);

    /// <summary>Выбирает ключи для фоновой проверки по срокам обычной и повторной загрузки.</summary>
    Task<ImageRefreshBatch> DueAsync(string site, DateTimeOffset iconsBefore, DateTimeOffset avatarsBefore,
        DateTimeOffset retryBefore, CancellationToken ct);
}
