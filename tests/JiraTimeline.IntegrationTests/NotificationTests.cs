using JiraTimeline.Application;
using JiraTimeline.Application.Models;
using JiraTimeline.Application.Publishing;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace JiraTimeline.IntegrationTests;

/// <summary>Сверяет уведомление с данными, доступными другому соединению в момент отправки.</summary>
[Trait("Dependency", "Docker")]
public class NotificationTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private const string SITE = "example.atlassian.net";
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    /// <summary>Проверяет commit, откат, пустой проход и отказ транспорта после фиксации.</summary>
    [Fact]
    public async Task NotifiesOnlyCommittedVersions()
    {
        // Arrange
        Listener notifications = new();
        await using TimelineDatabase db = new(fixture, notifications);
        await db.InitializeAsync(SITE);
        notifications.Read = () => db.ReadAsync<IReportStore, Guid>(store => store.VersionAsync(SITE, _ct));
        Issue issue = new("P-1", "New", "P", "Task", "Active", "Low", "u", "Alex",
            db.Now, null, false, []) { JiraId = "101" };
        SyncCheckpoint first = new(db.Now, db.Now, db.Now);
        ImportBatch full = new(new Report(SITE, db.Now, [issue], []), [new JiraUser("u", "Alex", null)], first);

        // Act
        await db.RunAsync<IReportPublisher>(writer => writer.SaveProjectsAsync(SITE, [], _ct));
        await db.RunAsync<IReportPublisher>(writer => writer.PublishAsync(full, _ct));
        Guid version = await notifications.Read();
        ImportBatch empty = new(new Report(SITE, db.Now.AddHours(1), [], null), [],
            first with { Started = db.Now.AddHours(1) }, [], first.Started);
        await db.RunAsync<IReportPublisher>(writer => writer.PublishAsync(empty, _ct));
        Issue invalid = issue with { Entries = [new TimeEntry("1", db.Now, 0, "u", "Alex")] };
        ImportBatch failed = new(new Report(SITE, db.Now, [invalid], null), [], Originals: [issue], IssueVersion: version);
        Exception? error = await Record.ExceptionAsync(() =>
            db.RunAsync<IReportPublisher>(writer => writer.PublishAsync(failed, _ct)));

        // Assert
        Assert.IsType<DbUpdateException>(error);
        Assert.Equal(2, notifications.Sent.Count);
        Assert.Equal(version, notifications.Sent.Last().Sent);
        Assert.Equal(version, await notifications.Read());

        // Act
        notifications.Fail = true;
        ImportBatch edit = failed with { Report = failed.Report with { Issues = [issue with { Summary = "Revised" }] } };
        await db.RunAsync<IReportPublisher>(writer => writer.PublishAsync(edit, _ct));
        Guid revised = await notifications.Read();
        bool stale = await db.ReadAsync<IReportPublisher, bool>(writer => writer.RestoreAsync(SITE, version, _ct));
        bool restored = await db.ReadAsync<IReportPublisher, bool>(writer => writer.RestoreAsync(SITE, revised, _ct));

        // Assert
        Assert.NotEqual(version, revised);
        Assert.False(stale);
        Assert.True(restored);
        Assert.Equal(4, notifications.Sent.Count);
        Assert.Equal(4, notifications.Sent.Select(pair => pair.Sent).Distinct().Count());
        Assert.All(notifications.Sent, pair => Assert.Equal(pair.Stored, pair.Sent));
    }

    private class Listener : IReportNotifier
    {
        public Func<Task<Guid>> Read { get; set; } = null!;
        public bool Fail { get; set; }
        public List<(Guid Stored, Guid Sent)> Sent { get; } = [];

        /// <inheritdoc />
        public async Task PublishedAsync(Guid version, CancellationToken ct)
        {
            Sent.Add((await Read(), version));
            if (Fail)
            {
                throw new IOException();
            }
        }
    }
}
