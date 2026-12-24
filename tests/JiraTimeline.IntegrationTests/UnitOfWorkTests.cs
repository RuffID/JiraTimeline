using JiraTimeline.Application;
using JiraTimeline.Application.Models;
using JiraTimeline.Application.Publishing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace JiraTimeline.IntegrationTests;

/// <summary>Проверяет границы общей сессии и сохранение одиночных вставок на PostgreSQL.</summary>
[Trait("Dependency", "Docker")]
public class UnitOfWorkTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private const string SITE = "example.atlassian.net";
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    /// <summary>Два репозитория не отправляют изменения сами и участвуют в общем откате или commit.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RepositoriesShareTransaction(bool commit)
    {
        // Arrange
        await using TimelineDatabase db = new(fixture);
        await db.InitializeAsync(SITE);
        CommentKey key = new(SITE, "id:1", "11", 0, false);
        CachedComment<string> data = new("note", db.Now);

        // Act
        await db.RunAsync<IServiceProvider>(async services =>
        {
            IUnitOfWorkScope unit = services.GetRequiredService<IUnitOfWorkScope>();
            ICommentRepository comments = services.GetRequiredService<ICommentRepository>();
            IWebhookStore inbox = services.GetRequiredService<IWebhookStore>();
            await using ITransaction transaction = await unit.BeginAsync(_ct);

            comments.Add(key, data);
            inbox.Add("delivery", "101", db.Now);

            // Assert
            Assert.Null(await comments.FindAsync<string>(key, _ct));
            Assert.False(await inbox.ExistsAsync("delivery", _ct));

            // Act
            await unit.SaveChangesAsync(_ct);

            // Assert
            Assert.Equal(data, await comments.FindAsync<string>(key, _ct));
            Assert.True(await inbox.ExistsAsync("delivery", _ct));
            Assert.False(await db.ReadAsync<IWebhookStore, bool>(store => store.ExistsAsync("delivery", _ct)));

            // Act
            if (commit)
            {
                await transaction.CommitAsync(_ct);
            }
        });

        // Assert
        CachedComment<string>? saved = await db.ReadAsync<ICommentCache, CachedComment<string>?>(cache =>
            cache.FindAsync<string>(key, _ct));
        Assert.Equal(commit, await db.ReadAsync<IWebhookStore, bool>(store => store.ExistsAsync("delivery", _ct)));
        if (commit)
        {
            Assert.Equal(data, saved);
        }
        else
        {
            Assert.Null(saved);
        }
    }

    /// <summary>Проигравшая вставка не мешает новой записи в той же области.</summary>
    [Fact]
    public async Task DuplicateDoesNotPoisonNextSave()
    {
        // Arrange
        await using TimelineDatabase db = new(fixture);
        await db.InitializeAsync(SITE);
        CommentKey key = new(SITE, "id:1", "11", 0, false);
        CommentKey other = key with { WorklogId = "12" };
        CachedComment<string> first = new("first", db.Now);
        CachedComment<string> second = new("other", db.Now.AddMinutes(1));
        await db.RunAsync<ICommentCache>(cache => cache.SaveAsync(key, first, null, _ct));

        // Act
        CachedComment<string> winner = await db.ReadAsync<ICommentCache, CachedComment<string>>(async cache =>
        {
            CachedComment<string> result = await cache.SaveAsync(key, second, null, _ct);
            await cache.SaveAsync(other, second, null, _ct);

            return result;
        });

        // Assert
        Assert.Equal(first, winner);
        Assert.Equal(first, await db.ReadAsync<ICommentCache, CachedComment<string>?>(cache => cache.FindAsync<string>(key, _ct)));
        Assert.Equal(second, await db.ReadAsync<ICommentCache, CachedComment<string>?>(cache => cache.FindAsync<string>(other, _ct)));
    }

    /// <summary>Ошибка ограничения длины не считается повторной доставкой.</summary>
    [Fact]
    public async Task FailedWebhookInsertIsNotAcknowledged()
    {
        // Arrange
        await using TimelineDatabase db = new(fixture);
        await db.InitializeAsync(SITE);
        string invalid = new('1', 20);

        // Act
        Exception? error = await Record.ExceptionAsync(() =>
            db.RunAsync<IWebhookInbox>(inbox => inbox.AcceptAsync("delivery", invalid, _ct)));

        // Assert
        DbUpdateException failure = Assert.IsType<DbUpdateException>(error);
        Assert.Equal(PostgresErrorCodes.StringDataRightTruncation, Assert.IsType<PostgresException>(failure.InnerException).SqlState);
        Assert.False(await db.ReadAsync<IWebhookStore, bool>(store => store.ExistsAsync("delivery", _ct)));
    }

    /// <summary>Публикация в другой области не подменяет версию посреди чтения снимка.</summary>
    [Fact]
    public async Task SnapshotKeepsOriginalVersion()
    {
        // Arrange
        await using TimelineDatabase db = new(fixture);
        await db.InitializeAsync(SITE);
        Guid first = await db.ReadAsync<IReportStore, Guid>(store => store.VersionAsync(SITE, _ct));

        // Act
        Guid during = await db.ReadAsync<IServiceProvider, Guid>(async services =>
        {
            IUnitOfWorkScope unit = services.GetRequiredService<IUnitOfWorkScope>();
            IReportQueries queries = services.GetRequiredService<IReportQueries>();
            await using ITransaction transaction = await unit.BeginSnapshotAsync(_ct);

            Assert.Equal(first, await queries.VersionAsync(SITE, _ct));
            await db.RunAsync<IReportPublisher>(publisher => publisher.SaveProjectsAsync(SITE, [], _ct));
            Guid version = await queries.VersionAsync(SITE, _ct);
            await transaction.CommitAsync(_ct);

            return version;
        });

        // Assert
        Assert.Equal(first, during);
        Assert.NotEqual(first, await db.ReadAsync<IReportStore, Guid>(store => store.VersionAsync(SITE, _ct)));
    }
}
