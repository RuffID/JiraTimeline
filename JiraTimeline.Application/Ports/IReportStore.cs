using JiraTimeline.Application.Models;

namespace JiraTimeline.Application;

/// <summary>Чтение опубликованного отчёта и его справочников.</summary>
public interface IReportStore : IReportLookup
{
    /// <summary>Возвращает только снимок текущего источника.</summary>
    Task<Report> LoadAsync(string site, CancellationToken ct, ReportWindow? window = null);
}
