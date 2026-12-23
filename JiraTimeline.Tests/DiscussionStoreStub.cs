using JiraTimeline.Application;
using JiraTimeline.Application.Models;

namespace JiraTimeline.Tests;

/// <summary>Хранит просмотренные комментарии, авторов и аватары между запросами.</summary>
internal sealed class DiscussionStoreStub : IDetailStore, IUserStore, ICommentCache
{
    private readonly Dictionary<(string Site, string Id), AvatarSource> _avatars = [];
    public IReadOnlyCollection<JiraUser> Authors { get; private set; } = [];
    private readonly Dictionary<CommentKey, object> _comments = [];
    public CachedComment<string>? Worklog { get; set; }
    public int Writes { get; private set; }
    public bool Concurrent { get; init; }
    public bool Removed { get; set; }
    public Guid Revision { get; } = Guid.NewGuid();
    public IssueDescription? Description { get; set; }
    public int DescriptionReads { get; private set; }
    public CachedComment<IReadOnlyList<JiraDiscussionItem>>? Snapshot { get; set; }

    /// <inheritdoc />
    public Task<CachedComment<string>?> PublishedWorklogAsync(
        string site, string key, string id, Guid revision, CancellationToken ct)
    {
        bool matches = site == "https://example.atlassian.net" && key == "ABC-1" && revision == Revision && id == "1";
        return Task.FromResult(matches ? Worklog : null);
    }

    /// <inheritdoc />
    public Task<CachedComment<IReadOnlyList<JiraDiscussionItem>>?> SnapshotAsync(
        string site, string key, Guid revision, CancellationToken ct)
    {
        bool matches = site == "https://example.atlassian.net" && key == "ABC-1" && revision == Revision;
        return Task.FromResult(matches ? Snapshot : null);
    }

    /// <inheritdoc />
    public Task<IssueDescription?> DescriptionAsync(string site, string key, Guid revision, CancellationToken ct)
    {
        DescriptionReads++;
        bool matches = site == "https://example.atlassian.net" && key == "ABC-1" && revision == Revision;
        return Task.FromResult(matches ? Description : null);
    }

    /// <inheritdoc />
    public Task<string?> ProjectIdAsync(string site, string key, CancellationToken ct)
    {
        if (site == "https://example.atlassian.net" && key == "EMPTY")
        {
            return Task.FromResult<string?>("10001");
        }

        return Task.FromResult<string?>(null);
    }

    /// <inheritdoc />
    public Task<bool> HasTypeAsync(string site, string id, CancellationToken ct)
    {
        return Task.FromResult(id == "10001");
    }

    /// <inheritdoc />
    public Task<bool> HasIssueAsync(string site, string key, CancellationToken ct)
    {
        return Task.FromResult(key == "ABC-1");
    }

    /// <inheritdoc />
    public Task<string?> ResolveAsync(string site, string key, string? worklogId, CancellationToken ct)
    {
        bool valid = key == "ABC-1" && !Removed && (worklogId is null or "1");
        return Task.FromResult(valid ? "id:101" : null);
    }

    /// <inheritdoc />
    public Task<CachedComment<T>?> FindAsync<T>(CommentKey key, CancellationToken ct) where T : notnull
    {
        object? value = key.WorklogId.Length > 0 ? Worklog : _comments.GetValueOrDefault(key);
        return Task.FromResult((CachedComment<T>?)value);
    }

    /// <inheritdoc />
    public Task<CachedComment<T>> SaveAsync<T>(CommentKey key, CachedComment<T> data, DateTimeOffset? previous,
        CancellationToken ct) where T : notnull
    {
        Writes++;
        if (key.WorklogId.Length == 0)
        {
            _comments[key] = data;
            return Task.FromResult(data);
        }

        Worklog = Concurrent ? new CachedComment<string>("Другой запрос", data.LoadedAt) : (CachedComment<string>)(object)data;
        return Task.FromResult((CachedComment<T>)(object)Worklog);
    }

    /// <inheritdoc />
    public Task SaveAuthorsAsync(string site, IReadOnlyCollection<JiraUser> authors, CancellationToken ct)
    {
        Authors = authors;
        foreach (JiraUser user in authors)
        {
            if (user.AvatarUrl is not null)
            {
                _avatars[(site, user.AccountId)] = new AvatarSource(user.AvatarUrl, null, null);
            }
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<AvatarSource?> FindAsync(string site, string id, CancellationToken ct)
    {
        return Task.FromResult(_avatars.GetValueOrDefault((site, id)));
    }

    /// <inheritdoc />
    public Task CacheAsync(string site, string id, string url, AvatarDownload result, DateTimeOffset now, CancellationToken ct)
    {
        _avatars[(site, id)] = new AvatarSource(url, result.Image, now, result.Retry);
        return Task.CompletedTask;
    }
}
