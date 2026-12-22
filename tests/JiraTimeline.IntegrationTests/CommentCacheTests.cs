using JiraTimeline.Application;
using JiraTimeline.Application.Models;
using JiraTimeline.Application.Publishing;
using JiraTimeline.Infrastructure.Storage;
using JiraTimeline.Infrastructure.Storage.Rows;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace JiraTimeline.IntegrationTests;

/// <summary>Проверяет изолированное хранение комментариев на временной PostgreSQL.</summary>
[Trait("Dependency", "Docker")]
public class CommentCacheTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private const string SITE = "example.atlassian.net";
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    /// <summary>Запоздалые ответы при создании и замене не затирают уже сохранённые данные.</summary>
    [Fact]
    public async Task GuardsConcurrentCommentUpdates()
    {
        // Arrange
        await using TimelineDatabase db = new(fixture);
        await db.InitializeAsync(SITE);
        TimeEntry log = new("11", db.Now.AddHours(-2), 900, "u", "Alex", "private");
        Issue issue = new("DEV-1", "Design", "DEV", "Task", "Done", "Low", "u", "Alex",
            db.Now.AddDays(-1), db.Now, false, [log]);
        Report report = new(SITE, db.Now, [issue], []);
        await db.RunAsync<IReportPublisher>(store => store.ReplaceAsync(report, [], _ct));

        // Act
        CommentKey key = new(SITE, "key:DEV-1", "11", 0, false);
        Assert.Null(await db.ReadAsync<ICommentCache, string?>(store => store.ResolveAsync("other", "DEV-1", "11", _ct)));
        Assert.Null(await db.ReadAsync<ICommentCache, string?>(store => store.ResolveAsync(SITE, "DEV-1", "22", _ct)));
        Assert.Null(await db.ReadAsync<ICommentCache, CachedComment<string>?>(store => store.FindAsync<string>(key, _ct)));
        Assert.Null(await db.ReadAsync<TimelineContext, string?>(context => context.Set<EntryRow>().Select(log => log.Comment).SingleAsync(_ct)));
        CachedComment<string> empty = new("", db.Now);
        CachedComment<string> updated = new("updated", db.Now.AddMinutes(1));
        await db.RunAsync<ICommentCache>(store => store.SaveAsync(key, empty, null, _ct));
        var collision = await db.ReadAsync<ICommentCache, CachedComment<string>>(store =>
            store.SaveAsync(key, updated, null, _ct));
        await db.RunAsync<ICommentCache>(store => store.SaveAsync(key, updated, empty.LoadedAt, _ct));
        var late = await db.ReadAsync<ICommentCache, CachedComment<string>>(store =>
            store.SaveAsync(key, empty, empty.LoadedAt, _ct));

        // Assert
        Assert.Equal(empty, collision);
        Assert.Equal(updated, late);
        Assert.Equal(updated, await db.ReadAsync<ICommentCache, CachedComment<string>?>(store =>
            store.FindAsync<string>(key, _ct)));
        Assert.Equal(report.Updated, (await db.ReadAsync<IReportStore, Report>(store => store.LoadAsync(SITE, _ct))).Updated);
    }

    /// <summary>Переход со старой схемы не выдаёт импортированный текст за просмотренный.</summary>
    [Fact]
    public async Task UpgradesWithoutSeedingCacheAndSeparatesViewedPages()
    {
        // Arrange
        await using TimelineDatabase db = new(fixture);
        await db.RunAsync<TimelineContext>(async context =>
        {
            await context.Database.MigrateAsync("20261222094457_TrackIncrementalSync", _ct);
            IssueRow issue = new()
            {
                Key = "DEV-1", JiraId = "10", Project = "DEV", Summary = "Задача", Type = "Task",
                Priority = "Low", Status = "Done", AssigneeId = "u", Assignee = "Alex",
                Created = db.Now.AddDays(-1), Resolved = db.Now, ByStatus = false,
                Entries = [new EntryRow { Id = "11", AuthorId = "u", Author = "Alex", Started = db.Now,
                    Seconds = 60, Comment = "legacy" }]
            };
            context.Add(new ImportRow { Site = SITE, Updated = db.Now, Issues = [issue] });
            await context.SaveChangesAsync(_ct);
        });

        // Act
        await db.InitializeAsync(SITE);
        Assert.Equal("legacy", await db.ReadAsync<TimelineContext, string?>(context =>
            context.Set<EntryRow>().Select(log => log.Comment).SingleAsync(_ct)));
        Assert.Equal(0, await db.ReadAsync<TimelineContext, int>(context => context.Set<CommentRow>().CountAsync(_ct)));
        string? id = await db.ReadAsync<ICommentCache, string?>(store => store.ResolveAsync(SITE, "DEV-1", null, _ct));
        Assert.NotNull(id);
        Assert.Equal("id:10", id);
        CommentKey key = new(SITE, id, "", 20, true);
        IssueComment item = new("7", "Анна", db.Now, null, "Текст", "u", "private-url", "app");
        CachedComment<CommentPage> page = new(new CommentPage(20, 21, [item]), db.Now);
        await db.RunAsync<ICommentCache>(store => store.SaveAsync(key, page, null, _ct));
        await db.RunAsync<TimelineContext>(context => context.Database.MigrateAsync(_ct));

        // Assert
        var saved = await db.ReadAsync<ICommentCache, CachedComment<CommentPage>?>(store =>
            store.FindAsync<CommentPage>(key, _ct));
        Assert.NotNull(saved);
        Assert.Equal(db.Now, saved.LoadedAt);
        Assert.Equal(item with { AvatarUrl = null, AuthorAccountType = null }, Assert.Single(saved.Value.Comments));
        foreach (CommentKey other in new[] { key with { Site = "other" }, key with { IssueId = "id:11" },
            key with { Start = 0 }, key with { Descending = false } })
        {
            Assert.Null(await db.ReadAsync<ICommentCache, CachedComment<CommentPage>?>(store =>
                store.FindAsync<CommentPage>(other, _ct)));
        }
    }
}
