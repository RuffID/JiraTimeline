using System.Security.Claims;
using JiraTimeline.Application.Models;

namespace JiraTimeline.Application;

/// <summary>Ограничивает точечные запросы Jira задачами и списаниями текущего отчёта.</summary>
public class DiscussionService(
    IJiraSource jira,
    IDiscussionSource source,
    IDetailStore store,
    IUserStore users,
    ILogger<DiscussionService> logger)
{
    /// <summary>Запрашивает страницу только при открытии обсуждения или переключении страницы.</summary>
    public async Task<ServiceResult<CommentPage>> ListAsync(
        ClaimsPrincipal user, string key, int start, bool descending, CancellationToken ct)
    {
        if (!Dashboard.IsAdmin(user))
        {
            return ServiceResult<CommentPage>.Fail(ServiceError.Unauthorized);
        }

        if (start < 0 || !await store.HasIssueAsync(jira.Site, key, ct))
        {
            return ServiceResult<CommentPage>.Fail(ServiceError.MissingIssue);
        }

        ServiceResult<CommentPage> result = await ReadAsync(token => source.CommentsAsync(key, start, descending, token), ct);
        if (result.Data is null)
        {
            return result;
        }

        List<JiraUser> authors = result.Data.Comments
            .Where(comment => !string.IsNullOrWhiteSpace(comment.AuthorId))
            .GroupBy(comment => comment.AuthorId!)
            .Select(group => group.MaxBy(comment => comment.Created)!)
            .Select(comment => new JiraUser(comment.AuthorId!, comment.Author, comment.AvatarUrl,
                AccountType: comment.AuthorAccountType))
            .ToList();

        if (authors.Count > 0)
        {
            await users.SaveAuthorsAsync(jira.Site, authors, ct);
        }

        return result;
    }

    /// <summary>Обновляет только текст, оставляя суммы, фильтры и даты снимка неизменными.</summary>
    public async Task<ServiceResult<string>> RefreshAsync(ClaimsPrincipal user, string key, string id, CancellationToken ct)
    {
        if (!Dashboard.IsAdmin(user))
        {
            return ServiceResult<string>.Fail(ServiceError.Unauthorized);
        }
        string? previous = await store.CommentAsync(jira.Site, key, id, ct);
        if (previous is null)
        {
            return ServiceResult<string>.Fail(ServiceError.MissingEntry);
        }
        ServiceResult<string> result = await ReadAsync(token => source.WorklogAsync(key, id, token), ct);
        if (result.Data is null || result.Data == previous)
        {
            return result;
        }
        if (await store.UpdateCommentAsync(jira.Site, key, id, previous, result.Data, ct))
        {
            return result;
        }

        // Другой запрос уже изменил комментарий или заменил весь снимок.
        string? current = await store.CommentAsync(jira.Site, key, id, ct);
        if (current is null)
        {
            return ServiceResult<string>.Fail(ServiceError.MissingEntry);
        }
        return ServiceResult<string>.Success(current);
    }

    /// <summary>Ограничивает ожидание Jira и не передаёт фрагменты ответов браузеру или в журнал.</summary>
    private async Task<ServiceResult<T>> ReadAsync<T>(Func<CancellationToken, Task<T>> read, CancellationToken ct)
        where T : notnull
    {
        using CancellationTokenSource budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            return ServiceResult<T>.Success(await read(budget.Token));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception failure)
        {
            logger.LogWarning("Не удалось получить комментарии из Jira. Тип ошибки {Kind}", failure.GetType().Name);
            return ServiceResult<T>.Fail(ServiceError.DiscussionUnavailable);
        }
    }
}
