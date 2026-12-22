using JiraTimeline.Application;
using JiraTimeline.Application.Models;

namespace JiraTimeline.Tests;

/// <summary>Подставляет единый источник комментариев и кэш в памяти.</summary>
internal sealed class AvatarStoreStub(bool available) : IDetailStore, IAvatarReader
{
    private AvatarSource _entry = new("https://example.atlassian.net/avatar", null, null);
    public int Downloads { get; private set; }
    public int Lookups { get; private set; }

    /// <inheritdoc />
    public Task<string?> CommentAsync(string site, string key, string id, CancellationToken ct)
    {
        return Task.FromResult<string?>("Комментарий");
    }

    /// <inheritdoc />
    public Task<string?> ProjectIdAsync(string site, string key, CancellationToken ct)
    {
        throw new NotSupportedException();
    }

    /// <inheritdoc />
    public Task<bool> HasTypeAsync(string site, string id, CancellationToken ct)
    {
        throw new NotSupportedException();
    }

    /// <inheritdoc />
    public Task<bool> HasIssueAsync(string site, string key, CancellationToken ct)
    {
        return Task.FromResult(key == "ABC-1");
    }

    /// <inheritdoc />
    public Task<bool> UpdateCommentAsync(string site, string key, string id, string previous, string text, CancellationToken ct)
    {
        throw new NotSupportedException();
    }

    /// <inheritdoc />
    public Task<AvatarSource?> FindAsync(string site, string id, CancellationToken ct)
    {
        Lookups++;
        return Task.FromResult<AvatarSource?>(_entry);
    }

    /// <inheritdoc />
    public Task CacheAsync(string site, string id, string url, AvatarDownload result, DateTimeOffset now, CancellationToken ct)
    {
        Avatar? image = result.Image;
        if (result.Retry)
        {
            image = _entry.Image;
        }

        _entry = new AvatarSource(url, image, now, result.Retry);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<AvatarDownload> LoadAsync(string url, CancellationToken ct)
    {
        Downloads++;
        if (available)
        {
            return Task.FromResult(new AvatarDownload(new Avatar([1], "image/png"), false));
        }

        return Task.FromResult(AvatarDownload.Failed);
    }
}
