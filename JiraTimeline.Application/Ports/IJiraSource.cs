using JiraTimeline.Application.Models;

namespace JiraTimeline.Application;

/// <summary>Справочники Jira и поток задач с полностью загруженными списаниями.</summary>
public interface IJiraSource
{
    string Site { get; }

    /// <summary>Проверяет авторизацию и собирает все страницы справочника проектов.</summary>
    Task<IReadOnlyList<JiraProject>> ReadProjectsAsync(CancellationToken ct);

    /// <summary>Загружает пользователей сайта независимо от их участия в отчёте.</summary>
    Task<IReadOnlyList<JiraUser>> ReadUsersAsync(CancellationToken ct);

    /// <summary>При полной сверке передаёт вызывающему коду отдельные отказы после повторного чтения.</summary>
    IAsyncEnumerable<Issue> ReadAsync(CancellationToken ct, ICollection<UnavailableIssue>? unavailable = null);

    /// <summary>Читает текущую карточку и все её списания независимо от статуса.</summary>
    Task<Issue> ReadIssueAsync(string key, string? jiraId, CancellationToken ct);

    /// <summary>Проверяет доступ и получает изменения задач и списаний с перекрытием предыдущего прохода.</summary>
    Task<JiraChanges> ChangesAsync(DateTimeOffset since, CancellationToken ct);

    /// <summary>Читает всю историю списаний задачи, впервые попавшей в отчёт.</summary>
    Task<List<TimeEntry>> EntriesAsync(string issueId, CancellationToken ct);
}
