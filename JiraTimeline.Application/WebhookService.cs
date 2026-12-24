using JiraTimeline.Application.Models;
using JiraTimeline.Application.Publishing;

namespace JiraTimeline.Application;

/// <summary>Подтверждает доставку после записи и назначает время следующей попытки.</summary>
public class WebhookService(IWebhookStore store, IUnitOfWorkScope unit, TimeProvider clock) : IWebhookInbox
{
    private const int BATCH_SIZE = 256;

    /// <inheritdoc />
    public async Task AcceptAsync(string delivery, string issueId, CancellationToken ct)
    {
        if (await store.ExistsAsync(delivery, ct))
        {
            return;
        }

        store.Add(delivery, issueId, clock.GetUtcNow());

        bool inserted = await unit.TrySaveInsertAsync(ct);
        if (!inserted && !await store.ExistsAsync(delivery, ct))
        {
            throw new InvalidOperationException("Не удалось подтвердить запись доставки.");
        }
    }

    /// <inheritdoc />
    public Task<WebhookBatch?> NextAsync(CancellationToken ct)
    {
        return store.NextAsync(clock.GetUtcNow(), BATCH_SIZE, ct);
    }

    /// <inheritdoc />
    public Task CompleteAsync(WebhookBatch batch, CancellationToken ct)
    {
        return store.CompleteAsync(batch, ct);
    }

    /// <inheritdoc />
    public Task RetryAsync(WebhookBatch batch, TimeSpan delay, CancellationToken ct)
    {
        return store.RetryAsync(batch, clock.GetUtcNow() + delay, ct);
    }
}
