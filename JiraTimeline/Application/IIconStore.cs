using JiraTimeline.Application.Models;

namespace JiraTimeline.Application;

/// <summary>Хранит изображения проектов и типов задач между запросами и перезапусками сайта.</summary>
public interface IIconStore
{
    /// <summary>Возвращает только иконку, успешно загруженную после указанного момента.</summary>
    Task<JiraImage?> FindAsync(IconKey key, DateTimeOffset after, CancellationToken ct);

    /// <summary>Обновляет изображение, если ключ ещё существует и нет более свежей версии.</summary>
    Task SaveAsync(IconKey key, JiraImage image, DateTimeOffset loadedAt, CancellationToken ct);
}
