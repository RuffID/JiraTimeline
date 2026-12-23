using JiraTimeline.Application;
using JiraTimeline.Application.Models;
using JiraTimeline.Application.Publishing;
using Xunit;

namespace JiraTimeline.IntegrationTests;

/// <summary>Проверяет предупреждение и границу полного импорта в новой области после фиксации.</summary>
[Trait("Dependency", "Docker")]
public class ImportWarningTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private const string SITE = "example.atlassian.net";
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    /// <summary>Одиночное обновление сохраняет предупреждение до следующей полной сверки.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PersistsIncompleteImportAcrossWebhookUntilSuccessfulFullSync(bool restore)
    {
        // Arrange
        await using TimelineDatabase db = new(fixture);
        await db.InitializeAsync(SITE);
        Issue one = new("P-1", "First", "P", "Task", "Active", "Low", "u", "Alex",
            db.Now, null, false, []) { JiraId = "101" };
        Issue two = one with { Key = "P-2", JiraId = "102" };
        Report complete = new(SITE, db.Now, [one, two], []);
        SyncCheckpoint start = new(db.Now, db.Now, db.Now);
        await db.RunAsync<IReportPublisher>(writer => writer.PublishAsync(new ImportBatch(complete, [], start), _ct));
        Report partial = new(SITE, db.Now.AddMinutes(1), [one], []) { Warning = "Не удалось обновить 1 задачу." };

        // Act
        await db.RunAsync<IReportPublisher>(writer => writer.PublishAsync(new ImportBatch(partial, []), _ct));
        Report saved = await db.ReadAsync<IReportStore, Report>(store => store.LoadAsync(SITE, _ct));

        // Assert
        Assert.Equal("P-1", Assert.Single(saved.Issues).Key);
        Assert.Contains(partial.Warning, saved.Warning);
        Assert.Contains("30%", saved.Warning);
        Assert.Null(await db.ReadAsync<IReportStore, SyncCheckpoint?>(store => store.CheckpointAsync(SITE, _ct)));

        // Act
        Report update = new(SITE, db.Now.AddMinutes(2), [two with { Summary = "Webhook" }], null);
        ImportBatch webhook = new(update, [], Originals: [], IssueVersion: saved.Version);
        await db.RunAsync<IReportPublisher>(writer => writer.PublishAsync(webhook, _ct));
        Report changed = await db.ReadAsync<IReportStore, Report>(store => store.LoadAsync(SITE, _ct));

        // Assert
        Assert.Equal(2, changed.Issues.Count);
        Assert.Contains(partial.Warning, changed.Warning);
        Assert.Equal(complete.Updated, changed.PreviousUpdated);
        Assert.Null(await db.ReadAsync<IReportStore, SyncCheckpoint?>(store => store.CheckpointAsync(SITE, _ct)));

        if (restore)
        {
            // Act
            bool restored = await db.ReadAsync<IReportPublisher, bool>(writer => writer.RestoreAsync(SITE, changed.Version, _ct));
            Report recovered = await db.ReadAsync<IReportStore, Report>(store => store.LoadAsync(SITE, _ct));

            // Assert
            Assert.True(restored);
            Assert.Equal(complete.Updated, recovered.Updated);
            Assert.Equal(2, recovered.Issues.Count);
            Assert.All(recovered.Issues, issue => Assert.Equal("First", issue.Summary));
            Assert.Null(recovered.Warning);
            return;
        }

        // Act
        DateTimeOffset finish = db.Now.AddMinutes(3);
        SyncCheckpoint next = new(finish, finish, finish);
        ImportBatch fresh = new(complete with { Updated = finish }, [], next);
        await db.RunAsync<IReportPublisher>(writer => writer.PublishAsync(fresh, _ct));
        Report final = await db.ReadAsync<IReportStore, Report>(store => store.LoadAsync(SITE, _ct));

        // Assert
        Assert.Null(final.Warning);
        Assert.Equal(next, await db.ReadAsync<IReportStore, SyncCheckpoint?>(store => store.CheckpointAsync(SITE, _ct)));
    }
}
