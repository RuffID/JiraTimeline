using System.Security.Claims;
using JiraTimeline.Application.Models;

namespace JiraTimeline.Application;

/// <summary>Ограничивает точечные запросы Jira задачами и списаниями текущего отчёта.</summary>
public class DiscussionService(
    IJiraSource jira,
    IDiscussionSource source,
    ICommentCache cache,
    IUserStore users,
    TimeProvider clock,
    ILogger<DiscussionService> logger)
{
    /// <summary>Каждый порядок и смещение обсуждения кэшируются при первом просмотре.</summary>
    public Task<ServiceResult<CachedComment<CommentPage>>> ListAsync(
        ClaimsPrincipal user, string key, int start, bool descending, CancellationToken ct, bool refresh = false)
    {
        return LoadAsync(user, key, null, start, descending, refresh,
            token => source.CommentsAsync(key, start, descending, token), ct);
    }

    /// <summary>Пустая строка является сохранённым ответом Jira наравне с текстом.</summary>
    public Task<ServiceResult<CachedComment<string>>> WorklogAsync(
        ClaimsPrincipal user, string key, string id, bool refresh, CancellationToken ct)
    {
        id ??= "";
        return LoadAsync(user, key, id, 0, false, refresh, token => source.WorklogAsync(key, id, token), ct);
    }

    private async Task<ServiceResult<CachedComment<T>>> LoadAsync<T>(
        ClaimsPrincipal user, string key, string? id, int start, bool descending, bool refresh,
        Func<CancellationToken, Task<T>> read, CancellationToken ct) where T : notnull
    {
        if (!Dashboard.IsAdmin(user))
        {
            return ServiceResult<CachedComment<T>>.Fail(ServiceError.Unauthorized);
        }

        ServiceError missing = id is null ? ServiceError.MissingIssue : ServiceError.MissingEntry;
        if (start < 0 || string.IsNullOrWhiteSpace(key) || id is not null && string.IsNullOrWhiteSpace(id))
        {
            return ServiceResult<CachedComment<T>>.Fail(missing);
        }

        string? issue = await cache.ResolveAsync(jira.Site, key, id, ct);
        if (issue is null)
        {
            return ServiceResult<CachedComment<T>>.Fail(missing);
        }

        CommentKey address = new(jira.Site, issue, id ?? "", start, descending);
        CachedComment<T>? saved = await cache.FindAsync<T>(address, ct);
        if (saved is not null && !refresh)
        {
            return ServiceResult<CachedComment<T>>.Success(saved);
        }

        ServiceResult<T> result = await ReadAsync(read, ct);
        if (result.Data is null)
        {
            return ServiceResult<CachedComment<T>>.Fail(ServiceError.DiscussionUnavailable);
        }

        DateTimeOffset loadedAt = clock.GetUtcNow();
        if (await cache.ResolveAsync(jira.Site, key, id, ct) != issue)
        {
            return ServiceResult<CachedComment<T>>.Fail(missing);
        }

        if (result.Data is CommentPage page)
        {
            await SaveAuthorsAsync(page, ct);
        }

        CachedComment<T> current = await cache.SaveAsync(address, new CachedComment<T>(result.Data, loadedAt),
            saved?.LoadedAt, ct);
        return ServiceResult<CachedComment<T>>.Success(current);
    }

    private async Task SaveAuthorsAsync(CommentPage page, CancellationToken ct)
    {
        List<JiraUser> authors = page.Comments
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
