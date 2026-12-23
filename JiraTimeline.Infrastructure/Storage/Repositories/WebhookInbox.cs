using EFCoreLibrary.Abstractions.Database;
using EFCoreLibrary.Abstractions.Database.Repository.Base;
using JiraTimeline.Application;
using JiraTimeline.Application.Models;
using JiraTimeline.Infrastructure.Storage.Rows;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace JiraTimeline.Infrastructure.Storage;

/// <summary>Сохраняет входящие события независимо от транзакции отчёта. Единственный worker читает без захвата.</summary>
public class WebhookInbox(
    IContextQueryRepository<WebhookRow, TimelineContext> rows,
    IContextCreateItemRepository<WebhookRow, TimelineContext> writer,
    IUnitOfWorkContext<TimelineContext> context,
    TimeProvider clock) : IWebhookInbox
{
    /// <inheritdoc />
    public async Task AcceptAsync(string delivery, string issueId, CancellationToken ct)
    {
        if (await rows.Query(asNoTracking: true).AnyAsync(row => row.Delivery == delivery, ct))
        {
            return;
        }

        writer.Create(new WebhookRow { Delivery = delivery, IssueId = issueId, Due = clock.GetUtcNow() });
        try
        {
            await context.SaveChangesAsync(ct);
        }
        catch (DbUpdateException error) when (error.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "PK_JiraWebhooks" })
        {
            // Параллельная доставка уже зафиксирована.
            error.Entries.Single().State = EntityState.Detached;
        }
    }

    /// <inheritdoc />
    public async Task<WebhookBatch?> NextAsync(CancellationToken ct)
    {
        DateTimeOffset now = clock.GetUtcNow();
        IQueryable<WebhookRow> ready = rows.Query(asNoTracking: true)
            .Where(row => row.IssueId != null && row.Due <= now);
        string? id = await ready.OrderBy(row => row.Due).Select(row => row.IssueId).FirstOrDefaultAsync(ct);
        if (id is null)
        {
            return null;
        }

        List<WebhookRow> batch = await ready.Where(row => row.IssueId == id)
            .OrderBy(row => row.Due).Take(256).ToListAsync(ct);
        return new WebhookBatch(id, batch.Select(row => row.Delivery).ToArray(), batch.Max(row => row.Attempts));
    }

    /// <inheritdoc />
    public Task CompleteAsync(WebhookBatch batch, CancellationToken ct)
    {
        return Pending(batch).ExecuteUpdateAsync(set => set.SetProperty(row => row.IssueId, (string?)null), ct);
    }

    /// <inheritdoc />
    public Task RetryAsync(WebhookBatch batch, TimeSpan delay, CancellationToken ct)
    {
        DateTimeOffset due = clock.GetUtcNow() + delay;
        return Pending(batch).ExecuteUpdateAsync(set => set.SetProperty(row => row.Due, due)
            .SetProperty(row => row.Attempts, row => row.Attempts + 1), ct);
    }

    /// <summary>Не затрагивает события, пришедшие во время сетевого чтения.</summary>
    private IQueryable<WebhookRow> Pending(WebhookBatch batch)
    {
        return rows.Query().Where(row => row.IssueId == batch.IssueId && batch.Deliveries.Contains(row.Delivery));
    }
}
