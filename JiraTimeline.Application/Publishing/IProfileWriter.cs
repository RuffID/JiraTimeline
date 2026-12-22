using JiraTimeline.Application.Models;

namespace JiraTimeline.Application.Publishing;

/// <summary>Подготавливает изменения пользователей без самостоятельной фиксации.</summary>
public interface IProfileWriter
{
    /// <summary>Обновляет профили полного снимка или авторов одной страницы обсуждений.</summary>
    Task StageAsync(string site, IReadOnlyCollection<JiraUser> users, bool fullImport, CancellationToken ct);
}
