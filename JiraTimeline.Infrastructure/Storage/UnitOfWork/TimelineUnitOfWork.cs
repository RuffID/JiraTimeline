using System.Data;
using EFCoreLibrary.Abstractions.Database;
using JiraTimeline.Application.Publishing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace JiraTimeline.Infrastructure.Storage.UnitOfWork;

/// <summary>Выполняет сохранение и транзакции в общей сессии EFCoreLibrary.</summary>
public class TimelineUnitOfWork(IUnitOfWorkContext<TimelineContext> context) : IUnitOfWorkScope
{
    /// <inheritdoc />
    public async Task<ITransaction> BeginAsync(CancellationToken ct)
    {
        IDbContextTransaction transaction = await context.Database.BeginTransactionAsync(ct);

        return new Transaction(transaction);
    }

    /// <inheritdoc />
    public async Task<ITransaction> BeginSnapshotAsync(CancellationToken ct)
    {
        IDbContextTransaction transaction = await context.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);

        return new Transaction(transaction);
    }

    /// <inheritdoc />
    public async Task<bool> TrySaveInsertAsync(CancellationToken ct)
    {
        try
        {
            await SaveChangesAsync(ct);

            return true;
        }
        catch (DbUpdateException error) when (IsDuplicateInsert(error))
        {
            // Повторная запись не должна остаться в сессии после проигранной гонки.
            error.Entries[0].State = EntityState.Detached;

            return false;
        }
    }

    /// <summary>Распознаёт только конфликт первичного ключа добавляемой строки.</summary>
    private static bool IsDuplicateInsert(DbUpdateException error)
    {
        if (error.InnerException is not PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } conflict
            || error.Entries is not [{ State: EntityState.Added } entry])
        {
            return false;
        }

        return conflict.ConstraintName is not null && conflict.TableName == entry.Metadata.GetTableName()
            && conflict.ConstraintName == entry.Metadata.FindPrimaryKey()?.GetName();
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
