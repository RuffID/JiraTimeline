namespace JiraTimeline.Application.Publishing;

/// <summary>Завершает операцию откатом при освобождении без явной фиксации.</summary>
public interface ITransaction : IAsyncDisposable
{
    /// <summary>Фиксирует все записи текущего сценария.</summary>
    Task CommitAsync(CancellationToken ct);
}
