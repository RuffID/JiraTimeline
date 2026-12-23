using JiraTimeline.Application;
using JiraTimeline.Application.Models;
using JiraTimeline.Application.Publishing;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace JiraTimeline.IntegrationTests;

/// <summary>Проверяет очередь после смены контекста и добавление задачи в существующий снимок.</summary>
[Trait("Dependency", "Docker")]
public class WebhookTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private const string SITE = "example.atlassian.net";
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    /// <summary>Повторная доставка и подтверждение старой группы не поглощают новые события.</summary>
    [Fact]
    public async Task PersistsRetriesAndCompletesOnlySelectedDeliveries()
    {
        // Arrange
        await using TimelineDatabase db = new(fixture);
        await db.InitializeAsync(SITE);

        // Act
        await Task.WhenAll(Enumerable.Range(0, 3).Select(_ =>
            db.RunAsync<IWebhookInbox>(queue => queue.AcceptAsync("a", "101", _ct))));
        await db.RunAsync<IWebhookInbox>(queue => queue.AcceptAsync("b", "101", _ct));
        WebhookBatch first = Assert.IsType<WebhookBatch>(await NextAsync(db));
        WebhookBatch replay = Assert.IsType<WebhookBatch>(await NextAsync(db));

        // Assert
        Assert.Equal(["a", "b"], first.Deliveries.Order());
        Assert.Equal(first.Deliveries.Order(), replay.Deliveries.Order());

        // Act
        await db.RunAsync<IWebhookInbox>(queue => queue.RetryAsync(first, TimeSpan.FromSeconds(10), _ct));
        await db.RunAsync<IWebhookInbox>(queue => queue.AcceptAsync("a", "999", _ct));

        // Assert
        Assert.Null(await NextAsync(db));

        // Act
        db.Now = db.Now.AddSeconds(10);
        WebhookBatch retry = Assert.IsType<WebhookBatch>(await NextAsync(db));
        await db.RunAsync<IWebhookInbox>(queue => queue.AcceptAsync("c", "101", _ct));
        await db.RunAsync<IWebhookInbox>(queue => queue.CompleteAsync(retry, _ct));
        await db.RunAsync<IWebhookInbox>(queue => queue.AcceptAsync("b", "101", _ct));
        WebhookBatch later = Assert.IsType<WebhookBatch>(await NextAsync(db));

        // Assert
        Assert.Equal("101", retry.IssueId);
        Assert.Equal(1, retry.Attempts);
        Assert.Equal("c", Assert.Single(later.Deliveries));
        Assert.Equal(0, later.Attempts);
    }

    /// <summary>Первая задача не заменяет полную сверку. Новая задача не меняет дату последнего прохода.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AddsIssueWithoutAdvancingCheckpoint(bool imported)
    {
        // Arrange
        await using TimelineDatabase db = new(fixture);
        await db.InitializeAsync(SITE);
        Issue task = new("P-1", "New", "P", "Task", "Active", "Low", "u", "Alex",
            db.Now, null, false, []) { JiraId = "101" };
        SyncCheckpoint? prior = null;
        if (imported)
        {
            prior = new SyncCheckpoint(db.Now, db.Now, db.Now);
            Report baseline = new(SITE, db.Now, [task with { Key = "P-2", JiraId = "102" }], []);
            await db.RunAsync<IReportPublisher>(writer => writer.PublishAsync(new ImportBatch(baseline, [], prior), _ct));
        }

        Guid version = await db.ReadAsync<IReportStore, Guid>(store => store.VersionAsync(SITE, _ct));
        ImportBatch add = new(new Report(SITE, db.Now.AddMinutes(1), [task], null), [], Originals: [], IssueVersion: version);

        // Act
        await db.RunAsync<IReportPublisher>(writer => writer.PublishAsync(add, _ct));
        Exception? stale = await Record.ExceptionAsync(() =>
            db.RunAsync<IReportPublisher>(writer => writer.PublishAsync(add, _ct)));
        Report report = await db.ReadAsync<IReportStore, Report>(store => store.LoadAsync(SITE, _ct));

        // Assert
        Assert.IsType<DbUpdateConcurrencyException>(stale);
        Assert.NotEqual(version, report.Version);
        Assert.Equal(imported ? 2 : 1, report.Issues.Count);
        Assert.Contains(report.Issues, issue => issue.Key == "P-1");
        Issue? renamed = await db.ReadAsync<IReportStore, Issue?>(store => store.IssueAsync(SITE, "NEW-2", _ct, "101"));
        Assert.Equal("P-1", renamed?.Key);
        Assert.Null(await db.ReadAsync<IReportStore, Issue?>(store => store.IssueAsync(SITE, "P-1", _ct, "999")));
        Assert.Equal(prior, await db.ReadAsync<IReportStore, SyncCheckpoint?>(store => store.CheckpointAsync(SITE, _ct)));
        if (imported)
        {
            Assert.Equal(db.Now, report.Updated);
            Assert.True(await db.ReadAsync<IReportPublisher, bool>(writer => writer.RestoreAsync(SITE, report.Version, _ct)));
            Report restored = await db.ReadAsync<IReportStore, Report>(store => store.LoadAsync(SITE, _ct));
            Assert.Equal("P-2", Assert.Single(restored.Issues).Key);
        }
    }

    /// <summary>Каждое чтение выполняется в новом scope.</summary>
    private Task<WebhookBatch?> NextAsync(TimelineDatabase db)
    {
        return db.ReadAsync<IWebhookInbox, WebhookBatch?>(queue => queue.NextAsync(_ct));
    }
}
