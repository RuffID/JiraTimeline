using JiraTimeline.Application.Models;

namespace JiraTimeline.Application.Publishing;

/// <summary>Подготавливает замену данных внутри транзакции публикации.</summary>
public interface IReportWriter
{
    /// <summary>Обновляет версию, каталог и ключи иконок проектов.</summary>
    Task<Guid> StageProjectsAsync(string site, IReadOnlyList<JiraProject> projects, CancellationToken ct);

    /// <summary>Архивирует предыдущую версию и применяет полную или частичную публикацию.</summary>
    Task<Guid?> StageReportAsync(ImportBatch batch, CancellationToken ct);

    /// <summary>Записывает успешный день и момент завершения планового импорта.</summary>
    Task MarkSuccessAsync(DateOnly day, DateTimeOffset completed, CancellationToken ct);

    /// <summary>Подготавливает восстановление только при совпадении версии и наличии копии.</summary>
    Task<Guid?> StageRestoreAsync(string site, Guid expected, CancellationToken ct);
}
