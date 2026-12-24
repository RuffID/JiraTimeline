using EFCoreLibrary.Abstractions.Database.Repository.Base;
using JiraTimeline.Application;
using JiraTimeline.Application.Models;
using JiraTimeline.Infrastructure.Storage.Rows;
using Microsoft.EntityFrameworkCore;

namespace JiraTimeline.Infrastructure.Storage;

/// <summary>Хранит события и выдаёт готовые доставки единственному обработчику.</summary>
public class WebhookInbox(
    IContextQueryRepository<WebhookRow, TimelineContext> rows,
    IContextCreateItemRepository<WebhookRow, TimelineContext> writer) : IWebhookStore
{
    /// <inheritdoc />
    public Task<bool> ExistsAsync(string delivery, CancellationToken ct)
    {
        return rows.Query(asNoTracking: true).AnyAsync(row => row.Delivery == delivery, ct);
    }

    /// <inheritdoc />
    public void Add(string delivery, string issueId, DateTimeOffset due)
    {
        writer.Create(new WebhookRow { Delivery = delivery, IssueId = issueId, Due = due });
    }

    /// <inheritdoc />
    public async Task<WebhookBatch?> NextAsync(DateTimeOffset now, int limit, CancellationToken ct)
    {
        IQueryable<WebhookRow> ready = rows.Query(asNoTracking: true)
            .Where(row => row.IssueId != null && row.Due <= now);
        string? id = await ready.OrderBy(row => row.Due).ThenBy(row => row.Delivery)
            .Select(row => row.IssueId).FirstOrDefaultAsync(ct);
        if (id is null)
        {
            return null;
        }

        var batch = await ready.Where(row => row.IssueId == id)
            .OrderBy(row => row.Due).ThenBy(row => row.Delivery).Take(limit)
            .Select(row => new { row.Delivery, row.Attempts }).ToListAsync(ct);
        if (batch.Count == 0)
        {
            return null;
        }

        return new WebhookBatch(id, batch.Select(row => row.Delivery).ToArray(), batch.Max(row => row.Attempts));
    }

    /// <inheritdoc />
    public Task CompleteAsync(WebhookBatch batch, CancellationToken ct)
    {
        return Pending(batch).ExecuteUpdateAsync(set => set.SetProperty(row => row.IssueId, (string?)null), ct);
    }

    /// <inheritdoc />
    public Task RetryAsync(WebhookBatch batch, DateTimeOffset due, CancellationToken ct)
    {
        return Pending(batch).ExecuteUpdateAsync(set => set.SetProperty(row => row.Due, due)
            .SetProperty(row => row.Attempts, row => row.Attempts + 1), ct);
    }

    /// <summary>Не затрагивает события, пришедшие во время сетевого чтения.</summary>
    private IQueryable<WebhookRow> Pending(WebhookBatch batch)
    {
        return rows.Query().Where(row => row.IssueId == batch.IssueId && batch.Deliveries.Contains(row.Delivery));
    }
}
