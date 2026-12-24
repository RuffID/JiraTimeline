using JiraTimeline.Application.Models;

namespace JiraTimeline.Application;

/// <summary>Хранит ключи принятых доставок и состояние их обработки.</summary>
public interface IWebhookStore
{
    /// <summary>Проверяет доставку, включая уже обработанные события.</summary>
    Task<bool> ExistsAsync(string delivery, CancellationToken ct);

    /// <summary>Добавляет событие в текущую сессию.</summary>
    void Add(string delivery, string issueId, DateTimeOffset due);

    /// <summary>Выбирает готовые события одной задачи на указанный момент.</summary>
    Task<WebhookBatch?> NextAsync(DateTimeOffset now, int limit, CancellationToken ct);

    /// <summary>Отмечает обработанные события, сохраняя ключи доставок.</summary>
    Task CompleteAsync(WebhookBatch batch, CancellationToken ct);

    /// <summary>Переносит необработанные события на заданное время.</summary>
    Task RetryAsync(WebhookBatch batch, DateTimeOffset due, CancellationToken ct);
}
