using System.Security.Cryptography;
using JiraTimeline.Application;
using JiraTimeline.Application.Models;
using JiraTimeline.Application.Publishing;
using JiraTimeline.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace JiraTimeline.IntegrationTests;

/// <summary>Проверяет версии существующих и изменившихся файлов на PostgreSQL.</summary>
[Trait("Dependency", "Docker")]
public class ImageVersionTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private const string SITE = "example.atlassian.net";
    private const string URL = "https://example.invalid/avatar";
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    /// <summary>На предыдущей схеме ещё нет вычисляемых колонок, данные готовим до обновления.</summary>
    [Fact]
    public async Task UpgradeVersionsExistingBytesAndTracksOnlyChanges()
    {
        // Arrange
        await using TimelineDatabase db = new(fixture);
        byte[] bytes = [1, 2, 3];
        string hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        await db.RunAsync<TimelineContext>(async context =>
        {
            await context.Database.MigrateAsync("20261223084534_StoreStatusHistory", _ct);
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "AuthorAvatars" ("Id", "Site", "Url", "Image", "MediaType", "Checked", "Retry")
                VALUES ('u', {SITE}, {URL}, {bytes}, 'image/png', {db.Now}, false)
                """, _ct);
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "JiraIcons" ("Site", "Kind", "Id", "Image", "MediaType", "LoadedAt")
                VALUES ({SITE}, 'IssueType', '7', {bytes}, 'image/png', {db.Now})
                """, _ct);
        });

        // Act
        await db.InitializeAsync(SITE);
        await db.RunAsync<TimelineContext>(context => context.Database.MigrateAsync(_ct));
        ImageVersions initial = await ReadAsync(db);
        AvatarSource? saved = await db.ReadAsync<IDetailStore, AvatarSource?>(store => store.FindAsync(SITE, "u", _ct));

        // Assert
        Assert.Equal(hash, initial.Types["7"]);
        Assert.Equal(hash, initial.Avatars["u"]);
        Assert.Equal(bytes, saved?.Image?.Bytes);

        // Act
        IconKey key = new(SITE, IconKind.IssueType, "7");
        await db.RunAsync<IIconStore>(store => store.SaveAsync(key, new JiraImage(bytes, "image/png"), db.Now.AddMinutes(1), _ct));
        await db.RunAsync<IDetailStore>(store => store.CacheAsync(SITE, "u", URL, AvatarDownload.Failed, db.Now.AddMinutes(1), _ct));
        ImageVersions unchanged = await ReadAsync(db);

        // Assert
        Assert.Equal(hash, unchanged.Types["7"]);
        Assert.Equal(hash, unchanged.Avatars["u"]);

        // Act
        await db.RunAsync<IIconStore>(store => store.SaveAsync(key, new JiraImage([4], "image/png"), db.Now.AddMinutes(2), _ct));
        await db.RunAsync<IDetailStore>(store => store.CacheAsync(SITE, "u", URL, AvatarDownload.Missing, db.Now.AddMinutes(2), _ct));
        ImageVersions changed = await ReadAsync(db);

        // Assert
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(new byte[] { 4 })), changed.Types["7"]);
        Assert.Null(changed.Avatars["u"]);
    }

    /// <summary>Фоновая выборка пропускает неоткрытые файлы, учитывает границу повтора и сайт.</summary>
    [Fact]
    public async Task SelectsOnlyExpiredCachedImages()
    {
        // Arrange
        await using TimelineDatabase db = new(fixture);
        await db.InitializeAsync(SITE);
        await db.RunAsync<IReportPublisher>(store => store.SaveProjectsAsync(SITE,
            [new JiraProject("7", "DEV", "Project"), new JiraProject("8", "NEW", "Other")], _ct));
        IconKey project = new(SITE, IconKind.Project, "7");
        await db.RunAsync<IIconStore>(store => store.SaveAsync(project, new JiraImage([1], "image/png"), db.Now, _ct));
        await db.RunAsync<IUserStore>(store => store.SaveAuthorsAsync(SITE,
            [new JiraUser("u", "Alex", URL), new JiraUser("other", "Other", URL)], _ct));
        await db.RunAsync<IDetailStore>(store => store.CacheAsync(SITE, "u", URL, AvatarDownload.Failed, db.Now, _ct));

        // Act
        ImageVersions current = await ReadAsync(db);
        ImageVersions foreign = await db.ReadAsync<IImageIndex, ImageVersions>(index => index.VersionsAsync("other", _ct));
        ImageRefreshBatch early = await db.ReadAsync<IImageIndex, ImageRefreshBatch>(index =>
            index.DueAsync(SITE, db.Now.AddSeconds(-1), db.Now.AddDays(-1), db.Now.AddSeconds(-1), _ct));
        ImageRefreshBatch due = await db.ReadAsync<IImageIndex, ImageRefreshBatch>(index =>
            index.DueAsync(SITE, db.Now, db.Now.AddDays(-1), db.Now, _ct));

        // Assert
        Assert.NotNull(current.Projects["DEV"]);
        Assert.Null(current.Projects["NEW"]);
        Assert.Empty(foreign.Projects);
        Assert.Empty(foreign.Avatars);
        Assert.Empty(early.Icons);
        Assert.Empty(early.Avatars);
        Assert.Equal(project, Assert.Single(due.Icons));
        Assert.Equal("u", Assert.Single(due.Avatars));
    }

    /// <summary>Читает индекс через новую область DI.</summary>
    private Task<ImageVersions> ReadAsync(TimelineDatabase db)
    {
        return db.ReadAsync<IImageIndex, ImageVersions>(index => index.VersionsAsync(SITE, _ct));
    }
}
