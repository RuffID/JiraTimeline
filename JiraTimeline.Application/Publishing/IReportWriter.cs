using JiraTimeline.Application.Models;

namespace JiraTimeline.Application.Publishing;

/// <summary>Подготавливает замену данных внутри транзакции публикации.</summary>
public interface IReportWriter
{
    /// <summary>Обновляет версию, каталог и ключи иконок проектов.</summary>
    Task<Guid> StageProjectsAsync(string site, IReadOnlyList<JiraProject> projects, CancellationToken ct);

    /// <summary>Читает версию и размеры снимка до замены.</summary>
    Task<PublicationState> StateAsync(string site, CancellationToken ct);

    /// <summary>Читает проекты для сравнения и резервной копии.</summary>
    Task<List<JiraProject>> ProjectsAsync(string site, CancellationToken ct);

    /// <summary>Продвигает контрольную точку без вытеснения предыдущего отчёта.</summary>
    Task AdvanceAsync(ImportBatch batch, Guid? version, CancellationToken ct);

    /// <summary>Применяет подготовленную замену отчёта или его части.</summary>
    Task<Guid> StageReportAsync(ImportBatch batch, PublicationChange change, CancellationToken ct);

    /// <summary>Записывает успешный день и момент завершения планового импорта.</summary>
    Task MarkSuccessAsync(DateOnly day, DateTimeOffset completed, CancellationToken ct);

    /// <summary>Подготавливает восстановление только при совпадении версии и наличии копии.</summary>
    Task<Guid?> StageRestoreAsync(string site, Guid expected, CancellationToken ct);
}
