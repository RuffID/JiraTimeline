using JiraTimeline.Application.Models;
using JiraTimeline.Domain;

namespace JiraTimeline.Application;

/// <summary>Читает части снимка внутри согласованной транзакции.</summary>
public interface IReportQueries : IReportLookup
{
    /// <summary>Возвращает версию, дату копии и предупреждение без архива.</summary>
    Task<Publication> PublicationAsync(string site, CancellationToken ct);

    /// <summary>Различает отсутствующий и пустой справочники.</summary>
    Task<List<JiraProject>?> ProjectsAsync(string site, CancellationToken ct);

    /// <summary>Вычисляет варианты фильтров для снимка.</summary>
    Task<ReportIndex> IndexAsync(string site, CancellationToken ct);

    /// <summary>Выбирает страницу без приватных полей с одной дополнительной строкой для проверки продолжения.</summary>
    Task<Report?> PageAsync(string site, ReportWindow? window, CancellationToken ct);
}
