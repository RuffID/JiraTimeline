using JiraTimeline.Application.Models;

namespace JiraTimeline.Application;

/// <summary>Дополняет справочник пользователей между полными синхронизациями.</summary>
public interface IUserStore
{
    /// <summary>Сохраняет авторов открытой страницы обсуждения без текста комментариев.</summary>
    Task SaveAuthorsAsync(string site, IReadOnlyCollection<JiraUser> authors, CancellationToken ct);
}
