namespace JiraTimeline.Application.Publishing;

/// <summary>Передаёт только версию уже зафиксированного отчёта.</summary>
public interface IReportNotifier
{
    /// <summary>Уведомляет подписчиков без содержимого снимка.</summary>
    Task PublishedAsync(Guid version, CancellationToken ct);
}
