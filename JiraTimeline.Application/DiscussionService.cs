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
    /// <summary>При смене редакции сверяет прежние строки со всем обсуждением, возвращает только открытую страницу.</summary>
    public async Task<ServiceResult<CachedComment<CommentPage>>> PublishedAsync(ClaimsPrincipal user, string key,
        Guid revision, int start, bool descending, string? visible, CancellationToken ct)
    {
        if (!Dashboard.IsAdmin(user))
        {
            return ServiceResult<CachedComment<CommentPage>>.Fail(ServiceError.Unauthorized);
        }

        const int PAGE_SIZE = 20;
        string[] ids = visible?.Split(',', StringSplitOptions.RemoveEmptyEntries) ?? [];
        if (string.IsNullOrWhiteSpace(key) || start < 0 || ids.Length > PAGE_SIZE || revision == Guid.Empty)
        {
            return ServiceResult<CachedComment<CommentPage>>.Fail(ServiceError.MissingIssue);
        }

        var saved = await cache.SnapshotAsync(jira.Site, key, revision, ct);
        if (saved is null)
        {
            return ServiceResult<CachedComment<CommentPage>>.Fail(ServiceError.StaleReport);
        }

        IReadOnlyList<JiraDiscussionItem> comments = saved.Value;
        HashSet<string> missing = new(ids, StringComparer.Ordinal);
        foreach (JiraDiscussionItem item in comments)
        {
            missing.Remove(item.Id);
        }

        // Снимок упорядочен по дате создания и ID. Последняя страница может исчезнуть после удаления.
        int offset = start;
        if (offset >= comments.Count)
        {
            offset = Math.Max(0, (comments.Count - 1) / PAGE_SIZE * PAGE_SIZE);
        }

        List<IssueComment> rows = [];
        for (int position = offset; position < comments.Count && rows.Count < PAGE_SIZE; position++)
        {
            int index = position;
            if (descending)
            {
                index = comments.Count - position - 1;
            }

            JiraDiscussionItem item = comments[index];
            DateTimeOffset created = item.Note.Created ?? throw new InvalidDataException("Нет даты комментария.");
            rows.Add(new IssueComment(item.Id, item.Author?.DisplayName ?? "Неизвестный автор", created,
                item.Note.Updated, item.Note.Body?.Text ?? "", item.Author?.AccountId, null));
        }

        CommentPage page = new(offset, comments.Count, rows) { RemovedIds = missing.ToArray() };
        return ServiceResult<CachedComment<CommentPage>>.Success(new CachedComment<CommentPage>(page, saved.LoadedAt));
    }

    /// <summary>При смене редакции показывает уже полученный текст открытого списания.</summary>
    public async Task<ServiceResult<CachedComment<string>>> PublishedWorklogAsync(
        ClaimsPrincipal user, string key, string id, Guid revision, CancellationToken ct)
    {
        if (!Dashboard.IsAdmin(user))
        {
            return ServiceResult<CachedComment<string>>.Fail(ServiceError.Unauthorized);
        }

        if (revision == Guid.Empty || string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(id))
        {
            return ServiceResult<CachedComment<string>>.Fail(ServiceError.MissingEntry);
        }

        CachedComment<string>? saved = await cache.PublishedWorklogAsync(jira.Site, key, id, revision, ct);
        if (saved is null)
        {
            return ServiceResult<CachedComment<string>>.Fail(ServiceError.StaleReport);
        }

        return ServiceResult<CachedComment<string>>.Success(saved);
    }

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
