using JiraTimeline.Application.Models;
using JiraTimeline.Application.Publishing;

namespace JiraTimeline.Application;

/// <summary>При конкурирующих просмотрах возвращает ответ, который первым попал в кэш.</summary>
public class CommentCacheService(ICommentRepository store, IUnitOfWorkScope unit) : ICommentCache
{
    /// <inheritdoc />
    public Task<CachedComment<IReadOnlyList<JiraDiscussionItem>>?> SnapshotAsync(
        string site, string key, Guid revision, CancellationToken ct)
    {
        return store.SnapshotAsync(site, key, revision, ct);
    }

    /// <inheritdoc />
    public Task<CachedComment<string>?> PublishedWorklogAsync(string site, string key, string id, Guid revision, CancellationToken ct)
    {
        return store.PublishedWorklogAsync(site, key, id, revision, ct);
    }

    /// <inheritdoc />
    public Task<string?> ResolveAsync(string site, string key, string? worklogId, CancellationToken ct)
    {
        return store.ResolveAsync(site, key, worklogId, ct);
    }

    /// <inheritdoc />
    public Task<CachedComment<T>?> FindAsync<T>(CommentKey key, CancellationToken ct) where T : notnull
    {
        return store.FindAsync<T>(key, ct);
    }

    /// <inheritdoc />
    public async Task<CachedComment<T>> SaveAsync<T>(CommentKey key, CachedComment<T> data, DateTimeOffset? previous,
        CancellationToken ct) where T : notnull
    {
        bool written;
        if (previous is DateTimeOffset version)
        {
            written = await store.TryUpdateAsync(key, data, version, ct);
        }
        else
        {
            store.Add(key, data);
            written = await unit.TrySaveInsertAsync(ct);
        }

        if (written)
        {
            return data;
        }

        return await store.FindAsync<T>(key, ct) ?? throw new InvalidOperationException("Запись кэша исчезла.");
    }
}
