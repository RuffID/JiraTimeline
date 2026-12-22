using EFCoreLibrary.Abstractions.Database;
using JiraTimeline.Application.Publishing;
using Microsoft.EntityFrameworkCore.Storage;

namespace JiraTimeline.Infrastructure.Storage.UnitOfWork;

/// <summary>Связывает сценарий публикации с текущим контекстом EFCoreLibrary.</summary>
public class TimelineUnitOfWork(IUnitOfWorkContext<TimelineContext> context) : IUnitOfWorkScope
{
    /// <inheritdoc />
    public async Task<ITransaction> BeginAsync(CancellationToken ct)
    {
        IDbContextTransaction transaction = await context.Database.BeginTransactionAsync(ct);

        return new Transaction(transaction);
    }

    /// <inheritdoc />
    public async Task SaveChangesAsync(CancellationToken ct)
    {
        await context.SaveChangesAsync(ct);
    }

    /// <summary>Делегирует фиксацию и откат провайдеру БД.</summary>
    private class Transaction(IDbContextTransaction transaction) : ITransaction
    {
        /// <inheritdoc />
        public Task CommitAsync(CancellationToken ct)
        {
            return transaction.CommitAsync(ct);
        }

        /// <inheritdoc />
        public ValueTask DisposeAsync()
        {
            return transaction.DisposeAsync();
        }
    }
}
