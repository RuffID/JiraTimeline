namespace JiraTimeline.Application.Publishing;

/// <summary>Сохраняет изменения и открывает транзакцию для репозиториев текущей области.</summary>
public interface IUnitOfWorkScope
{
    /// <summary>Начинает транзакцию до первой записи сценария.</summary>
    Task<ITransaction> BeginAsync(CancellationToken ct);

    /// <summary>Открывает согласованное чтение нескольких частей одного снимка.</summary>
    Task<ITransaction> BeginSnapshotAsync(CancellationToken ct);

    /// <summary>Сохраняет одну вставку. Возвращает false только при совпадении первичного ключа.</summary>
    Task<bool> TrySaveInsertAsync(CancellationToken ct);

    /// <summary>Отправляет подготовленные изменения без фиксации открытой транзакции.</summary>
    Task SaveChangesAsync(CancellationToken ct);
}
