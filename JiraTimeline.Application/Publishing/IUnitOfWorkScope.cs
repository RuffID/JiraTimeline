namespace JiraTimeline.Application.Publishing;

/// <summary>Сохраняет изменения и открывает транзакцию для репозиториев текущей области.</summary>
public interface IUnitOfWorkScope
{
    /// <summary>Начинает транзакцию до первой записи сценария.</summary>
    Task<ITransaction> BeginAsync(CancellationToken ct);

    /// <summary>Отправляет подготовленные изменения без фиксации открытой транзакции.</summary>
    Task SaveChangesAsync(CancellationToken ct);
}
