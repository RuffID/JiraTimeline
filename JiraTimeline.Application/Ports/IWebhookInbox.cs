using JiraTimeline.Application.Models;

namespace JiraTimeline.Application;

/// <summary>Постоянная очередь единственного потребителя сайта. Чтение не снимает событие с очереди.</summary>
public interface IWebhookInbox
{
    /// <summary>Фиксирует доставку до подтверждения HTTP, повтор того же ключа ничего не меняет.</summary>
    Task AcceptAsync(string delivery, string issueId, CancellationToken ct);

    /// <summary>Собирает готовые события одной задачи.</summary>
    Task<WebhookBatch?> NextAsync(CancellationToken ct);

    /// <summary>Удаляет адрес задачи после успешной обработки, сохраняя защиту от повторов.</summary>
    Task CompleteAsync(WebhookBatch batch, CancellationToken ct);

    /// <summary>Откладывает повтор без блокирования остальных задач.</summary>
    Task RetryAsync(WebhookBatch batch, TimeSpan delay, CancellationToken ct);
}
