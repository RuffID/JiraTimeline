using JiraTimeline.Application;
using JiraTimeline.Application.Models;
using JiraTimeline.Application.Publishing;
using JiraTimeline.Domain;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace JiraTimeline.IntegrationTests;

/// <summary>Проверяет атомарную публикацию изменений поверх ранее загруженного отчёта.</summary>
[Trait("Dependency", "Docker")]
public class IncrementalSyncTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private const string SITE = "example.atlassian.net";
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    /// <summary>Частичная замена сохраняет остальные задачи, справочники и полноценную копию для отката.</summary>
    [Fact]
    public async Task PublishesChangesAndRestoresWholeSnapshot()
    {
        // Arrange
        await using TimelineDatabase db = new(fixture);
        ImportBatch first = await SeedAsync(db);
        Issue saved = first.Report.Issues[0];
        Issue moved = saved with { Key = "NEW-1", Summary = "Renamed", TypeId = "9" };
        Issue added = saved with { JiraId = "4", Key = "DEV-4", Entries = [], Status = "New", StatusId = "8", Resolved = null };
        SyncCheckpoint next = first.Checkpoint! with { Started = db.Now.AddHours(1) };
        Report patch = new(SITE, next.Started, [moved, added], null);
        JiraChanges changes = new([moved, first.Report.Issues[1]], new Dictionary<string, List<TimeEntry>>(),
            new HashSet<string> { "33" });

        // Act
        List<Issue> affected = await db.ReadAsync<IReportStore, List<Issue>>(
            store => store.AffectedAsync(SITE, changes, _ct));
        await db.RunAsync<IReportPublisher>(publisher => publisher.PublishAsync(
            new ImportBatch(patch, [], next, first.Report.Issues.Take(2).ToList(), db.Now), _ct));
        Report report = await db.ReadAsync<IReportStore, Report>(store => store.LoadAsync(SITE, _ct));

        // Assert
        Assert.Equal(["1", "2", "3"], affected.Select(issue => issue.JiraId).Order());
        Assert.All(affected, issue => Assert.Null(Assert.Single(issue.Entries).Comment));
        Assert.Equal(["DEV-3", "DEV-4", "NEW-1"], report.Issues.Select(issue => issue.Key));
        Assert.Null(report.Issues[1].Resolved);
        Assert.Equal("8", report.Issues[1].StatusId);
        Assert.Equal(2, report.Index?.Entries);
        Assert.Equal(first.Report.Projects, report.Projects);
        Assert.Equal(db.Now, report.PreviousUpdated);
        Assert.Equal(next, await CheckpointAsync(db));
        Assert.Null(await db.ReadAsync<ICommentCache, CachedComment<string>?>(store =>
            store.FindAsync<string>(new CommentKey(SITE, "id:3", "33", 0, false), _ct)));

        // Act
        SyncCheckpoint checkedAgain = next with { Started = next.Started.AddMinutes(15) };
        Report empty = new(SITE, checkedAgain.Started, [], null);
        await db.RunAsync<IReportPublisher>(publisher => publisher.PublishAsync(
            new ImportBatch(empty, [], checkedAgain, [], next.Started), _ct));
        Report unchanged = await db.ReadAsync<IReportStore, Report>(store => store.LoadAsync(SITE, _ct));

        // Assert
        Assert.Equal(checkedAgain, await CheckpointAsync(db));
        Assert.Equal(report.Version, unchanged.Version);
        Assert.Equal(db.Now, unchanged.PreviousUpdated);
        Assert.Equal(checkedAgain.Started, unchanged.Updated);

        // Act
        bool restored = await db.ReadAsync<IReportPublisher, bool>(
            publisher => publisher.RestoreAsync(SITE, report.Version, _ct));
        Report previous = await db.ReadAsync<IReportStore, Report>(store => store.LoadAsync(SITE, _ct));

        // Assert
        Assert.True(restored);
        Assert.Equal(["DEV-1", "DEV-2", "DEV-3"], previous.Issues.Select(issue => issue.Key));
        Assert.Equal(3, previous.Index?.Entries);
        Assert.Null(await CheckpointAsync(db));
    }

    /// <summary>Суточное обновление профилей меняет индекс, сохраняя архив при прежнем наборе проектов.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RefreshesDirectoryIndependently(bool sameProjects)
    {
        // Arrange
        await using TimelineDatabase db = new(fixture);
        ImportBatch first = await SeedAsync(db);
        Guid version = await db.ReadAsync<IReportStore, Guid>(store => store.VersionAsync(SITE, _ct));
        DateTimeOffset tomorrow = db.Now.AddDays(1);
        SyncCheckpoint next = new(tomorrow, db.Now, tomorrow);
        IReadOnlyList<JiraProject>? projects = first.Report.Projects;
        if (!sameProjects)
        {
            projects = [new JiraProject("10", "DEV", "Updated")];
        }

        Report refresh = new(SITE, tomorrow, [], projects) { ScheduledFor = new DateOnly(2026, 3, 6) };
        JiraUser person = new("u", "Alex", null, true, "atlassian");

        // Act
        await db.RunAsync<IReportPublisher>(publisher => publisher.PublishAsync(
            new ImportBatch(refresh, [person], next, [], db.Now), _ct));
        Report report = await db.ReadAsync<IReportStore, Report>(store => store.LoadAsync(SITE, _ct));

        // Assert
        Assert.NotEqual(version, report.Version);
        Assert.Equal(sameProjects, report.PreviousUpdated is null);
        Assert.Equal(3, report.Index?.Tasks);
        Assert.Equal(1, report.Index?.Users);
        Assert.Equal(projects, report.Projects);
        Assert.Equal(next, await CheckpointAsync(db));
        DailySchedule schedule = await db.ReadAsync<IScheduleStore, DailySchedule>(store => store.ReadAsync(_ct));
        Assert.Equal(refresh.ScheduledFor, schedule.LastSuccess);
    }

    /// <summary>Изменения отдельных строк не затирают параллельно обновлённый комментарий другой строки.</summary>
    [Fact]
    public async Task UpdatesOnlyChangedValuesAndMovesLogs()
    {
        // Arrange
        await using TimelineDatabase db = new(fixture);
        ImportBatch first = await SeedAsync(db);
        Issue one = first.Report.Issues[0];
        Issue two = first.Report.Issues[1];
        Issue three = first.Report.Issues[2];
        SyncCheckpoint next = first.Checkpoint! with { Started = db.Now.AddHours(1) };
        TimeEntry added = new("44", db.Now, 120, "b", "Ben", "new");
        Issue edited = one with { Summary = "Revised", Entries = [one.Entries[0] with { Seconds = 60 }, added] };
        Issue target = two with { Entries = [three.Entries[0]] };
        Report patch = new(SITE, next.Started, [edited, target, three with { Entries = [] }], null);
        CommentKey key = new(SITE, "id:1", "11", 0, false);
        CachedComment<string> viewed = new("fresh", db.Now);
        await db.RunAsync<ICommentCache>(store => store.SaveAsync(key, viewed, null, _ct));

        // Act
        await db.RunAsync<IReportPublisher>(publisher => publisher.PublishAsync(
            new ImportBatch(patch, [], next, first.Report.Issues, db.Now), _ct));
        Report report = await db.ReadAsync<IReportStore, Report>(store => store.LoadAsync(SITE, _ct));

        // Assert
        Assert.Equal("Revised", report.Issues[0].Summary);
        Assert.Equal(60, report.Issues[0].Entries.Single(entry => entry.Id == "11").Seconds);
        Assert.Equal(120, report.Issues[0].Entries.Single(entry => entry.Id == "44").Seconds);
        Assert.Equal("33", Assert.Single(report.Issues[1].Entries).Id);
        Assert.Empty(report.Issues[2].Entries);
        Assert.Equal(viewed, await db.ReadAsync<ICommentCache, CachedComment<string>?>(
            store => store.FindAsync<string>(key, _ct)));
    }

    /// <summary>Ошибка записи и запоздалый проход не меняют данные или расписание.</summary>
    [Fact]
    public async Task RejectsInvalidAndStaleChanges()
    {
        // Arrange
        await using TimelineDatabase db = new(fixture);
        ImportBatch first = await SeedAsync(db);
        Guid version = await db.ReadAsync<IReportStore, Guid>(store => store.VersionAsync(SITE, _ct));
        SyncCheckpoint next = first.Checkpoint! with { Started = db.Now.AddHours(1) };
        Issue issue = first.Report.Issues[0];
        Issue invalid = issue with { Entries = [issue.Entries[0] with { Seconds = 0 }] };
        Report patch = new(SITE, next.Started, [invalid], null) { ScheduledFor = new DateOnly(2026, 3, 5) };
        ImportBatch batch = new(patch, [], next, [issue], db.Now);

        // Act
        Exception? error = await Record.ExceptionAsync(() =>
            db.RunAsync<IReportPublisher>(publisher => publisher.PublishAsync(batch, _ct)));
        Exception? stale = await Record.ExceptionAsync(() => db.RunAsync<IReportPublisher>(publisher =>
            publisher.PublishAsync(batch with { ExpectedStart = db.Now.AddDays(-1) }, _ct)));

        // Assert
        Assert.IsType<DbUpdateException>(error);
        Assert.IsType<DbUpdateConcurrencyException>(stale);
        Assert.Equal(first.Checkpoint, await CheckpointAsync(db));
        Report report = await db.ReadAsync<IReportStore, Report>(store => store.LoadAsync(SITE, _ct));
        Assert.Equal(version, report.Version);
        Assert.Null(report.PreviousUpdated);
        Assert.Equal(3, report.Index?.Entries);
        DailySchedule schedule = await db.ReadAsync<IScheduleStore, DailySchedule>(store => store.ReadAsync(_ct));
        Assert.Null(schedule.LastSuccess);
    }

    /// <summary>Обновление карточки сохраняет точку импорта, соседние задачи и просмотренные комментарии.</summary>
    [Fact]
    public async Task PublishesOneIssueWithoutAdvancingSyncOrChangingComments()
    {
        // Arrange
        await using TimelineDatabase db = new(fixture);
        ImportBatch first = await SeedAsync(db);
        Guid version = await db.ReadAsync<IReportStore, Guid>(store => store.VersionAsync(SITE, _ct));
        Issue? selected = await db.ReadAsync<IReportStore, Issue?>(store => store.IssueAsync(SITE, "DEV-1", _ct));
        Assert.NotNull(selected);
        Assert.Null(await db.ReadAsync<IReportStore, Issue?>(store => store.IssueAsync("other", "DEV-1", _ct)));
        Assert.Equal("1", selected.JiraId);
        Assert.Null(Assert.Single(selected.Entries).Comment);
        CommentKey logKey = new(SITE, "id:1", "11", 0, false);
        CommentKey pageKey = new(SITE, "id:1", "", 0, true);
        CachedComment<string> text = new("viewed", db.Now);
        CachedComment<CommentPage> page = new(new CommentPage(0, 0, []), db.Now);
        await db.RunAsync<ICommentCache>(cache => cache.SaveAsync(logKey, text, null, _ct));
        await db.RunAsync<ICommentCache>(cache => cache.SaveAsync(pageKey, page, null, _ct));
        Issue revised = selected with
        {
            Status = "Closed", TypeId = "9",
            Entries = [selected.Entries[0] with { Seconds = 60 }, new TimeEntry("44", db.Now, 120, "b", "Ben")]
        };
        Report patch = new(SITE, db.Now.AddHours(1), [revised], null);
        ImportBatch change = new(patch, [], Originals: [selected], IssueVersion: version);

        // Act
        await db.RunAsync<IReportPublisher>(publisher => publisher.PublishAsync(change, _ct));
        Report updated = await db.ReadAsync<IReportStore, Report>(store => store.LoadAsync(SITE, _ct));

        // Assert
        Assert.NotEqual(version, updated.Version);
        Assert.Equal(db.Now, updated.Updated);
        Assert.Equal(first.Checkpoint, await CheckpointAsync(db));
        Assert.Equal("Closed", updated.Issues[0].Status);
        Assert.Equal(180, updated.Issues[0].Entries.Sum(log => log.Seconds));
        Assert.Equal(["DEV-1", "DEV-2", "DEV-3"], updated.Issues.Select(issue => issue.Key));
        Assert.All(updated.Issues.Skip(1), issue => Assert.Equal(900, Assert.Single(issue.Entries).Seconds));
        Assert.Equal(text, await db.ReadAsync<ICommentCache, CachedComment<string>?>(cache =>
            cache.FindAsync<string>(logKey, _ct)));
        Assert.Equal(db.Now, (await db.ReadAsync<ICommentCache, CachedComment<CommentPage>?>(cache =>
            cache.FindAsync<CommentPage>(pageKey, _ct)))?.LoadedAt);

        // Act
        Exception? stale = await Record.ExceptionAsync(() =>
            db.RunAsync<IReportPublisher>(publisher => publisher.PublishAsync(change, _ct)));
        ImportBatch wrongTask = change with { IssueVersion = updated.Version,
            Report = patch with { Issues = [first.Report.Issues[1]] } };
        Exception? wrong = await Record.ExceptionAsync(() =>
            db.RunAsync<IReportPublisher>(publisher => publisher.PublishAsync(wrongTask, _ct)));
        Exception? advances = await Record.ExceptionAsync(() => db.RunAsync<IReportPublisher>(publisher =>
            publisher.PublishAsync(change with { IssueVersion = updated.Version, Checkpoint = first.Checkpoint }, _ct)));

        // Assert
        Assert.IsType<DbUpdateConcurrencyException>(stale);
        Assert.IsType<InvalidOperationException>(wrong);
        Assert.IsType<InvalidOperationException>(advances);
        Assert.Equal(updated.Version, await db.ReadAsync<IReportStore, Guid>(store => store.VersionAsync(SITE, _ct)));

        // Act
        Issue active = revised with { Status = "Active", StatusId = "17", Resolved = null };
        Report reopened = new(SITE, db.Now.AddHours(2), [active], null);
        await db.RunAsync<IReportPublisher>(publisher => publisher.PublishAsync(
            new ImportBatch(reopened, [], Originals: [revised], IssueVersion: updated.Version), _ct));
        Report remaining = await db.ReadAsync<IReportStore, Report>(store => store.LoadAsync(SITE, _ct));

        // Assert
        Assert.Equal(["DEV-1", "DEV-2", "DEV-3"], remaining.Issues.Select(issue => issue.Key));
        Assert.Equal(first.Checkpoint, await CheckpointAsync(db));
        Issue? current = await db.ReadAsync<IReportStore, Issue?>(store => store.IssueAsync(SITE, "DEV-1", _ct));
        Assert.NotNull(current);
        Assert.Null(current.Resolved);
        Assert.Equal("17", current.StatusId);
        Assert.Equal(180, current.Entries.Sum(log => log.Seconds));
        Assert.Equal(text, await db.ReadAsync<ICommentCache, CachedComment<string>?>(cache =>
            cache.FindAsync<string>(logKey, _ct)));
    }

    /// <summary>Одинаковые названия не склеивают ID. Периоды создания, решения и работы независимы.</summary>
    [Fact]
    public async Task FiltersByDateWithoutDiscardingOpenIssues()
    {
        // Arrange
        await using TimelineDatabase db = new(fixture);
        ImportBatch first = await SeedAsync(db);
        Issue original = first.Report.Issues[0];
        Issue active = original with { Status = "Active", StatusId = "11", Resolved = null };
        Issue empty = active with { Key = "DEV-4", JiraId = "4", StatusId = "12", Entries = [], Created = db.Now };
        Report snapshot = first.Report with { Issues = [active, empty, first.Report.Issues[1]] };
        await db.RunAsync<IReportPublisher>(publisher => publisher.PublishAsync(first with { Report = snapshot }, _ct));
        ReportWindow window = new(db.Now, db.Now.AddDays(1), false, 0, Guid.Empty);

        // Act
        Report work = await db.ReadAsync<IReportStore, Report>(store => store.LoadAsync(SITE, _ct, window));
        Report done = await db.ReadAsync<IReportStore, Report>(store =>
            store.LoadAsync(SITE, _ct, window with { Done = true }));
        Report created = await db.ReadAsync<IReportStore, Report>(store =>
            store.LoadAsync(SITE, _ct, window with { Created = true }));

        // Assert
        Assert.Equal(["DEV-1", "DEV-2"], work.Issues.Select(issue => issue.Key));
        Assert.Null(work.Issues[0].Resolved);
        Assert.Equal("DEV-2", Assert.Single(done.Issues).Key);
        Assert.Equal("DEV-4", Assert.Single(created.Issues).Key);
        Assert.Empty(created.Issues[0].Entries);
        Assert.Equal(["11", "12"], created.Index!.Labels.Where(item => item.Status == "Active")
            .Select(item => item.StatusId).Order());
    }

    /// <summary>Создаёт полную основу с тремя независимыми задачами.</summary>
    private async Task<ImportBatch> SeedAsync(TimelineDatabase db)
    {
        await db.InitializeAsync(SITE);
        Issue[] issues = new[] { "1", "2", "3" }.Select(id =>
            new Issue("DEV-" + id, "Test", "DEV", "Task", "Done", "Low", "u", "Alex",
                db.Now.AddDays(-1), db.Now, false, [new TimeEntry(id + id, db.Now, 900, "u", "Alex", "private")],
                TypeId: "7") { JiraId = id }).ToArray();
        Report report = new(SITE, db.Now, issues, [new JiraProject("10", "DEV", "Project")]);
        ImportBatch batch = new(report, [], new SyncCheckpoint(db.Now, db.Now, db.Now));

        await db.RunAsync<IReportPublisher>(publisher => publisher.PublishAsync(batch, _ct));
        return batch;
    }

    /// <summary>Перечитывает зафиксированную точку в отдельной области.</summary>
    private Task<SyncCheckpoint?> CheckpointAsync(TimelineDatabase db)
    {
        return db.ReadAsync<IReportStore, SyncCheckpoint?>(store => store.CheckpointAsync(SITE, _ct));
    }
}
