using JiraTimeline.Application;
using JiraTimeline.Application.Models;

namespace JiraTimeline.Tests;

/// <summary>Задаёт метаданные кеша без доступа к PostgreSQL.</summary>
internal class ImageIndexStub : IImageIndex
{
    public ImageVersions Versions { get; } = new([], [], []);
    public ImageRefreshBatch Due { get; } = new([], []);
    public DateTimeOffset IconsBefore { get; private set; }
    public int Reads { get; private set; }

    /// <inheritdoc />
    public Task<ImageVersions> VersionsAsync(string site, CancellationToken ct)
    {
        Reads++;

        return Task.FromResult(Versions);
    }

    /// <inheritdoc />
    public Task<ImageRefreshBatch> DueAsync(string site, DateTimeOffset iconsBefore, DateTimeOffset avatarsBefore,
        DateTimeOffset retryBefore, CancellationToken ct)
    {
        IconsBefore = iconsBefore;

        return Task.FromResult(Due);
    }
}
