using System.Text.Json;
using JiraTimeline.Application;
using JiraTimeline.Application.Models;
using JiraTimeline.Application.Publishing;
using JiraTimeline.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace JiraTimeline.IntegrationTests;

/// <summary>Проверяет приватную часть снимка через разные области публикации и чтения PostgreSQL.</summary>
[Trait("Dependency", "Docker")]
public class IssueContentTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private const string SITE = "example.atlassian.net";
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    /// <summary>Обсуждение доступно только по редакции опубликованной задачи своего сайта.</summary>
    [Fact]
    public async Task ReadsOnlyCurrentDiscussionRevision()
    {
        // Arrange
        await using TimelineDatabase db = new(fixture);
        await db.InitializeAsync(SITE);
        await PublishAsync(db, Full(db.Now));
        Report report = await db.ReadAsync<IReportStore, Report>(store => store.LoadAsync(SITE, _ct));
        Guid revision = Assert.Single(report.Issues).ContentRevision!.Value;

        // Act
        var saved = await db.ReadAsync<ICommentCache, CachedComment<IReadOnlyList<JiraDiscussionItem>>?>(
            cache => cache.SnapshotAsync(SITE, "P-1", revision, _ct));
        var worklog = await db.ReadAsync<ICommentCache, CachedComment<string>?>(
            cache => cache.PublishedWorklogAsync(SITE, "P-1", "11", revision, _ct));
        var wrong = await db.ReadAsync<ICommentCache, CachedComment<string>?>(
            cache => cache.PublishedWorklogAsync(SITE, "P-1", "12", revision, _ct));
        await PublishAsync(db, Full(db.Now.AddMinutes(1)));
        var stale = await db.ReadAsync<ICommentCache, CachedComment<IReadOnlyList<JiraDiscussionItem>>?>(
            cache => cache.SnapshotAsync(SITE, "P-1", revision, _ct));

        // Assert
        Assert.NotNull(saved);
        Assert.Equal(db.Now, saved.LoadedAt);
        Assert.Equal("c1", Assert.Single(saved.Value).Id);
        Assert.Equal("private", worklog?.Value);
        Assert.Null(wrong);
        Assert.Null(stale);
        Assert.Null(await db.ReadAsync<ICommentCache, CachedComment<string>?>(
            cache => cache.PublishedWorklogAsync(SITE, "P-1", "11", revision, _ct)));
    }

    /// <summary>Переход со схемы вебхуков сохраняет документы и требует загрузить историю старых задач.</summary>
    [Fact]
    public async Task ResetsIncrementalBoundaryWithoutLosingDescriptions()
    {
        // Arrange
        await using TimelineDatabase db = new(fixture);
        Guid revision = Guid.NewGuid();
        string content = JsonSerializer.Serialize(Assert.Single(Full(db.Now).Report.Issues).Content);
        await db.RunAsync<TimelineContext>(async context =>
        {
            await context.Database.MigrateAsync("20261223080224_QueueJiraWebhooks", _ct);
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "Imports" ("Id","Site","Updated","SyncStarted","FullStarted","DirectoryStarted")
                VALUES (1,{SITE},{db.Now},{db.Now},{db.Now},{db.Now});
                INSERT INTO "Issues" ("ImportId","Key","JiraId","Project","Summary","Type","Priority",
                    "Status","StatusId","AssigneeId","Assignee","Created","ByStatus","Content","ContentRevision")
                VALUES (1,'P-1','101','P','Test','Task','Low','Active','17','u','Alex',{db.Now},FALSE,
                    {content}::jsonb,{revision});
                """, _ct);
        });

        // Act
        await db.InitializeAsync(SITE);
        Issue saved = await ReadAsync(db);
        SyncCheckpoint? prior = await CheckpointAsync(db);
        await PublishAsync(db, Full(db.Now));
        Issue updated = await ReadAsync(db);

        // Assert
        Assert.Null(prior);
        Assert.Null(saved.History);
        Assert.Equal("private", saved.Content!.Description!.Text);
        Assert.Equal(saved.JiraId, updated.JiraId);
        Assert.Single(updated.History!.Changes);
        Assert.Equal(db.Now, (await CheckpointAsync(db))?.Started);
    }

    /// <summary>Старый снимок остаётся доступен, следующая успешная загрузка возвращает частичный режим.</summary>
    [Fact]
    public async Task UpgradesFromStatusSnapshotAndBackfillsOnFullPublication()
    {
        // Arrange
        await using TimelineDatabase db = new(fixture);
        await db.RunAsync<TimelineContext>(async context =>
        {
            await context.Database.MigrateAsync("20261223065054_TrackAllIssueStatuses", _ct);
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "Imports" ("Id", "Site", "Updated", "SyncStarted", "FullStarted", "DirectoryStarted")
                VALUES (1, {SITE}, {db.Now}, {db.Now}, {db.Now}, {db.Now});
                INSERT INTO "Issues" ("ImportId","Key","JiraId","Project","Summary","Type","Priority",
                    "Status","StatusId","AssigneeId","Assignee","Created","ByStatus")
                VALUES (1,'P-1','101','P','Test','Task','Low','Active','17','u','Alex',{db.Now},FALSE);
                """, _ct);
        });

        // Act
        await db.InitializeAsync(SITE);
        Issue legacy = await ReadAsync(db);
        SyncCheckpoint? prior = await CheckpointAsync(db);
        await PublishAsync(db, Full(db.Now));
        await db.RunAsync<TimelineContext>(context => context.Database.MigrateAsync(_ct));

        // Assert
        Assert.Null(legacy.Content);
        Assert.Null(legacy.History);
        Assert.Equal("17", legacy.StatusId);
        Assert.Null(prior);
        Assert.Equal(db.Now, (await CheckpointAsync(db))?.Started);
        Assert.Equal("private", (await ReadAsync(db)).Content?.Description?.Text);
    }

    /// <summary>Удаления и правки меняют снимок и кэш вместе, откат возвращает документы без старого кэша.</summary>
    [Fact]
    public async Task PublishesDeltaAndRestoresWithoutLeakingOrReusingCachedViews()
    {
        // Arrange
        await using TimelineDatabase db = new(fixture);
        await db.InitializeAsync(SITE);
        await PublishAsync(db, Full(db.Now));
        JiraChanges changes = new([], new Dictionary<string, List<TimeEntry>> { ["101"] = [] }, new HashSet<string>());
        Issue saved = Assert.Single(await db.ReadAsync<IReportStore, List<Issue>>(store => store.AffectedAsync(SITE, changes, _ct)));
        string address = await AddressAsync(db);
        CommentKey key = new(SITE, address, "11", 0, false);
        await db.RunAsync<ICommentCache>(cache => cache.SaveAsync(key, new CachedComment<string>("stale", db.Now), null, _ct));
        TimeEntry log = Assert.Single(saved.Entries);
        Issue edited = saved with
        {
            History = new StatusHistory(db.Now, []),
            Content = saved.Content! with { Description = null, Comments = [], Attachments = [] },
            Entries = [log with { Note = log.Note! with { Body = null } }]
        };
        DateTimeOffset next = db.Now.AddHours(1);
        ImportBatch delta = new(new Report(SITE, next, [edited], null), [],
            new SyncCheckpoint(next, db.Now, db.Now), [saved], db.Now);

        // Act
        await PublishAsync(db, delta);
        Issue latest = await ReadAsync(db);
        string current = await AddressAsync(db);
        Guid version = await db.ReadAsync<IReportStore, Guid>(store => store.VersionAsync(SITE, _ct));
        bool restored = await db.ReadAsync<IReportPublisher, bool>(publisher => publisher.RestoreAsync(SITE, version, _ct));
        Issue copy = await ReadAsync(db);
        Report report = await db.ReadAsync<IReportStore, Report>(store => store.LoadAsync(SITE, _ct));

        // Assert
        Assert.NotEqual(address, current);
        Assert.Null(latest.Content!.Description);
        Assert.Empty(latest.History!.Changes);
        Assert.Empty(latest.Content.Comments);
        Assert.Empty(latest.Content.Attachments);
        Assert.Null(Assert.Single(latest.Entries).Note!.Body);
        Assert.True(restored);
        Assert.Null(await CheckpointAsync(db));
        Assert.NotEqual(address, await AddressAsync(db));
        Assert.Null(await db.ReadAsync<ICommentCache, CachedComment<string>?>(cache => cache.FindAsync<string>(key, _ct)));
        Assert.Equal("101", copy.JiraId);
        Assert.Equal("file-1", Assert.Single(copy.Content!.Attachments).Id);
        Assert.Equal("doc", copy.Content.Description!.Source.GetProperty("type").GetString());
        JiraDiscussionItem comment = Assert.Single(copy.Content.Comments);
        Assert.Equal("c1", comment.Id);
        Assert.Equal("team", comment.Note.Visibility?.GetProperty("value").GetString());
        Assert.Equal("private", Assert.Single(copy.Entries).Note?.Body?.Text);
        Issue publicIssue = Assert.Single(report.Issues);
        StatusChange transition = Assert.Single(publicIssue.History!.Changes);
        Assert.Equal("9", transition.ChangeId);
        Assert.Equal("green", transition.From.Color);
        Assert.Equal("17", transition.To.Id);
        Assert.Equal(transition, Assert.Single(copy.History!.Changes));
        Guid revision = publicIssue.ContentRevision!.Value;
        IssueDescription? description = await db.ReadAsync<IDetailStore, IssueDescription?>(
            store => store.DescriptionAsync(SITE, "P-1", revision, _ct));
        Assert.Equal("private", description!.Body!.Text);
        Assert.Null(await db.ReadAsync<IDetailStore, IssueDescription?>(
            store => store.DescriptionAsync("other", "P-1", revision, _ct)));
        Assert.Null(await db.ReadAsync<IDetailStore, IssueDescription?>(
            store => store.DescriptionAsync(SITE, "P-1", Guid.NewGuid(), _ct)));
        Assert.Null(publicIssue.Content);
        Assert.Equal("101", publicIssue.JiraId);
        Assert.Equal("revision:" + publicIssue.ContentRevision, await AddressAsync(db));
        Assert.Null(Assert.Single(report.Issues[0].Entries).Note);
        Assert.DoesNotContain("private", JsonSerializer.Serialize(report));
    }

    /// <summary>Отказ БД после смены версии не теряет прежнее содержимое, отметку и просмотренную страницу.</summary>
    [Fact]
    public async Task RollsBackCacheAndContentOnFailedCardRefresh()
    {
        // Arrange
        await using TimelineDatabase db = new(fixture);
        await db.InitializeAsync(SITE);
        await PublishAsync(db, Full(db.Now));
        Issue saved = await ReadAsync(db);
        CommentKey key = new(SITE, await AddressAsync(db), "11", 0, false);
        CachedComment<string> viewed = new("viewed", db.Now);
        await db.RunAsync<ICommentCache>(cache => cache.SaveAsync(key, viewed, null, _ct));
        Guid version = await db.ReadAsync<IReportStore, Guid>(store => store.VersionAsync(SITE, _ct));
        Issue invalid = saved with
        {
            Content = saved.Content! with { Comments = [] },
            Entries = [saved.Entries[0] with { Seconds = 0 }]
        };
        ImportBatch batch = new(new Report(SITE, db.Now, [invalid], null), [], Originals: [saved], IssueVersion: version);

        // Act
        Exception? error = await Record.ExceptionAsync(() => PublishAsync(db, batch));

        // Assert
        Assert.IsType<DbUpdateException>(error);
        Assert.Equal(version, await db.ReadAsync<IReportStore, Guid>(store => store.VersionAsync(SITE, _ct)));
        Assert.Equal(db.Now, (await CheckpointAsync(db))?.Started);
        Assert.Single((await ReadAsync(db)).Content!.Comments);
        Assert.Equal(key.IssueId, await AddressAsync(db));
        Assert.Equal(viewed, await db.ReadAsync<ICommentCache, CachedComment<string>?>(cache => cache.FindAsync<string>(key, _ct)));
    }

    /// <summary>Готовит синтетический снимок с ограниченным сообщением и файлом.</summary>
    private static ImportBatch Full(DateTimeOffset now)
    {
        JiraBody body = new(JsonSerializer.SerializeToElement(new
        {
            type = "doc", version = 1, content = new[] { new { type = "text", text = "private" } }
        }), "private");
        JiraAuthor author = new("u", "Alex");
        JiraNote note = new(body, now, now, author, JsonSerializer.SerializeToElement(new { type = "group", value = "team" }), false);
        IssueContent content = new(body, author, now, [new JiraDiscussionItem("c1", author, note)],
            [new JiraAttachment("file-1", "private.pdf", 42, "application/pdf", now, author)]);
        TimeEntry entry = new("11", now, 60, "u", "Alex") { Note = note };
        Issue issue = new("P-1", "Test", "P", "Task", "Active", "Low", "u", "Alex",
            now, null, false, [entry], StatusId: "17")
        {
            JiraId = "101",
            Content = content,
            History = new StatusHistory(now, [new StatusChange("9", now,
                new StatusValue("15", "Done", "green"), new StatusValue("17", "Active", "blue"))])
        };
        return new ImportBatch(new Report(SITE, now, [issue], [new JiraProject("1", "P", "Project")]), [],
            new SyncCheckpoint(now, now, now));
    }

    /// <summary>Публикует в отдельной транзакции.</summary>
    private Task PublishAsync(TimelineDatabase db, ImportBatch batch)
    {
        return db.RunAsync<IReportPublisher>(publisher => publisher.PublishAsync(batch, _ct));
    }

    /// <summary>Получает задачу внутреннего слияния в новой области.</summary>
    private async Task<Issue> ReadAsync(TimelineDatabase db)
    {
        return Assert.IsType<Issue>(await db.ReadAsync<IReportStore, Issue?>(store => store.IssueAsync(SITE, "P-1", _ct)));
    }

    /// <summary>Читает адрес кэша текущей редакции.</summary>
    private async Task<string> AddressAsync(TimelineDatabase db)
    {
        return Assert.IsType<string>(await db.ReadAsync<ICommentCache, string?>(cache => cache.ResolveAsync(SITE, "P-1", "11", _ct)));
    }

    /// <summary>Проверяет границу следующего прохода.</summary>
    private Task<SyncCheckpoint?> CheckpointAsync(TimelineDatabase db)
    {
        return db.ReadAsync<IReportStore, SyncCheckpoint?>(store => store.CheckpointAsync(SITE, _ct));
    }
}
