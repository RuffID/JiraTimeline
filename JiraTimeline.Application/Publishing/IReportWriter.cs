using JiraTimeline.Application.Models;

namespace JiraTimeline.Application.Publishing;

/// <summary>Подготавливает замену данных внутри транзакции публикации.</summary>
public interface IReportWriter
{
    /// <summary>Обновляет версию, каталог и ключи иконок проектов.</summary>
    Task StageProjectsAsync(string site, IReadOnlyList<JiraProject> projects, CancellationToken ct);

    /// <summary>Архивирует предыдущую версию и применяет полную или частичную публикацию.</summary>
    Task StageReportAsync(ImportBatch batch, CancellationToken ct);

    /// <summary>Записывает успешный день и момент завершения планового импорта.</summary>
    Task MarkSuccessAsync(DateOnly day, DateTimeOffset completed, CancellationToken ct);

    /// <summary>Подготавливает восстановление только при совпадении версии и наличии копии.</summary>
    Task<bool> StageRestoreAsync(string site, Guid expected, CancellationToken ct);
}
