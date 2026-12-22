using JiraTimeline.Application;
using JiraTimeline.Application.Models;

namespace JiraTimeline.Tests;

/// <summary>Хранит авторов и аватары между запросами, имитирует изменение текста списания.</summary>
internal sealed class DiscussionStoreStub : IDetailStore, IUserStore
{
    private readonly Dictionary<(string Site, string Id), AvatarSource> _avatars = [];
    public IReadOnlyCollection<JiraUser> Authors { get; private set; } = [];
    public string Text { get; private set; } = "Старый";
    public bool Concurrent { get; init; }
    public bool Removed { get; set; }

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
    public Task<string?> CommentAsync(string site, string key, string id, CancellationToken ct)
    {
        if (id == "1" && !Removed)
        {
            return Task.FromResult<string?>(Text);
        }

        return Task.FromResult<string?>(null);
    }

    /// <inheritdoc />
    public Task<bool> UpdateCommentAsync(string site, string key, string id, string previous, string text, CancellationToken ct)
    {
        if (Concurrent)
        {
            Text = "Из импорта";
        }

        if (Removed || Text != previous)
        {
            return Task.FromResult(false);
        }

        Text = text;
        return Task.FromResult(true);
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
