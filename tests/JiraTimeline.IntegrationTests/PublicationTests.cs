using JiraTimeline.Application;
using JiraTimeline.Application.Models;
using JiraTimeline.Application.Publishing;
using JiraTimeline.Domain;
using JiraTimeline.Infrastructure.Storage;
using JiraTimeline.Infrastructure.Storage.Rows;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

namespace JiraTimeline.IntegrationTests;

/// <summary>Проверяет целостность опубликованного отчёта после независимых транзакций.</summary>
[Trait("Dependency", "Docker")]
public class PublicationTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private const string SITE = "example.atlassian.net";
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    /// <summary>Проверяет создание привязки поверх предыдущей схемы с существующим отчётом.</summary>
    [Fact]
    public async Task UpgradeRetainsImportAndRejectsDifferentSite()
    {
        // Arrange
        await using TimelineDatabase db = new(fixture);

        await db.RunAsync<TimelineContext>(async context =>
        {
            await context.Database.MigrateAsync("20261222050206_StoreJiraUsers", _ct);
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "Imports" ("Id", "Site", "Updated") VALUES (1, {SITE.ToUpperInvariant()}, {db.Now})
                """, _ct);
        });

        // Act
        await db.InitializeAsync(SITE);
        Guid first = await db.ReadAsync<IReportStore, Guid>(store => store.VersionAsync(SITE, _ct));
        await db.RunAsync<SiteBinding>(binding => binding.InitializeAsync(SITE, _ct));
        Exception? error = await Record.ExceptionAsync(() =>
            db.RunAsync<SiteBinding>(binding => binding.InitializeAsync("other.atlassian.net", _ct)));

        // Assert
        Assert.IsType<InvalidOperationException>(error);
        Report report = await db.ReadAsync<IReportStore, Report>(store => store.LoadAsync(SITE, _ct));
        Assert.Equal(db.Now, report.Updated);
        Assert.Null(await db.ReadAsync<IReportStore, SyncCheckpoint?>(store => store.CheckpointAsync(SITE, _ct)));
        Assert.NotEqual(Guid.Empty, first);
        Assert.Equal(first, report.Version);
        Assert.Equal(new DailySchedule(false, new TimeOnly(3, 0), null),
            await db.ReadAsync<IScheduleStore, DailySchedule>(store => store.ReadAsync(_ct)));
    }

    /// <summary>Восстановление требует актуальной версии и возвращает в том числе приватный текст.</summary>
    [Fact]
    public async Task RestoreRequiresCurrentVersionAndPreservesDetails()
    {
        // Arrange
        await using TimelineDatabase db = new(fixture);
        Report original = Snapshot(db.Now);

        await db.InitializeAsync(SITE);
        await db.RunAsync<IReportPublisher>(store => store.ReplaceAsync(original, [], _ct));
        Guid first = await db.ReadAsync<IReportStore, Guid>(store => store.VersionAsync(SITE, _ct));

        // Act
        Report empty = new(SITE, db.Now.AddDays(1), [], []);
        await db.RunAsync<IReportPublisher>(store => store.ReplaceAsync(empty, [], _ct));
        bool stale = await db.ReadAsync<IReportPublisher, bool>(store => store.RestoreAsync(SITE, first, _ct));

        // Assert
        Assert.False(stale);
        Report current = await db.ReadAsync<IReportStore, Report>(store => store.LoadAsync(SITE, _ct));
        Assert.Empty(current.Issues);
        Assert.Equal(original.Updated, current.PreviousUpdated);
        Assert.Contains("30%", current.Warning);
        Assert.NotEqual(first, current.Version);

        // Act
        bool restored = await db.ReadAsync<IReportPublisher, bool>(store => store.RestoreAsync(SITE, current.Version, _ct));

        // Assert
        Assert.True(restored);
        Report result = await db.ReadAsync<IReportStore, Report>(store => store.LoadAsync(SITE, _ct));
        Assert.NotEqual(current.Version, result.Version);
        Assert.Equal(original.Updated, result.Updated);
        Assert.Equal(empty.Updated, result.PreviousUpdated);
        Assert.Null(result.Warning);
        Assert.Equal(original.Projects, result.Projects);
        TimeEntry log = Assert.Single(Assert.Single(result.Issues).Entries);
        Assert.Null(log.Comment);
        Assert.Equal("private", await db.ReadAsync<IDetailStore, string?>(store =>
            store.CommentAsync(SITE, "DEV-1", "11", _ct)));
    }

    /// <summary>Ошибка ограничения PostgreSQL откатывает замену данных, версии и отметки расписания.</summary>
    [Fact]
    public async Task FailedPublicationRollsBackAllChanges()
    {
        // Arrange
        await using TimelineDatabase db = new(fixture);
        Report report = Snapshot(db.Now);

        await db.InitializeAsync(SITE);
        await db.RunAsync<IReportPublisher>(store => store.ReplaceAsync(report, [], _ct));
        Guid version = await db.ReadAsync<IReportStore, Guid>(store => store.VersionAsync(SITE, _ct));
        Issue issue = report.Issues[0];
        Report invalid = report with
        {
            Updated = db.Now.AddDays(1),
            Projects = [],
            ScheduledFor = new DateOnly(2026, 3, 6),
            Issues = [issue with { Entries = [issue.Entries[0] with { Seconds = 0 }] }]
        };

        // Act
        Exception? failure = await Record.ExceptionAsync(() =>
            db.RunAsync<IReportPublisher>(store => store.ReplaceAsync(invalid, [], _ct)));

        // Assert
        DbUpdateException error = Assert.IsType<DbUpdateException>(failure);
        Assert.Equal("PositiveSeconds", Assert.IsType<PostgresException>(error.InnerException).ConstraintName);
        Report saved = await db.ReadAsync<IReportStore, Report>(store => store.LoadAsync(SITE, _ct));
        Assert.Equal(version, saved.Version);
        Assert.Null(saved.PreviousUpdated);
        Assert.Equal(report.Projects, saved.Projects);
        Assert.Equal(900, Assert.Single(Assert.Single(saved.Issues).Entries).Seconds);
        DailySchedule schedule = await db.ReadAsync<IScheduleStore, DailySchedule>(store => store.ReadAsync(_ct));
        Assert.Null(schedule.LastSuccess);
    }

    /// <summary>Конфликт профилей после первого сохранения откатывает и снимок, и успех задания.</summary>
    [Fact]
    public async Task ProfileFailureRollsBackStagedReport()
    {
        // Arrange
        await using TimelineDatabase db = new(fixture);
        await db.InitializeAsync(SITE);
        Guid version = await db.ReadAsync<IReportStore, Guid>(store => store.VersionAsync(SITE, _ct));
        Report report = Snapshot(db.Now) with { ScheduledFor = new DateOnly(2026, 3, 5) };
        JiraUser duplicate = new("duplicate", "Alex", null);

        // Act
        Exception? error = await Record.ExceptionAsync(() => db.RunAsync<IReportPublisher>(publisher =>
            publisher.ReplaceAsync(report, [duplicate, duplicate], _ct)));

        // Assert
        Assert.IsType<InvalidOperationException>(error);
        Report saved = await db.ReadAsync<IReportStore, Report>(store => store.LoadAsync(SITE, _ct));
        Assert.Equal(version, saved.Version);
        Assert.Null(saved.Updated);
        Assert.Null(saved.Projects);
        Assert.Empty(saved.Issues);
        DailySchedule schedule = await db.ReadAsync<IScheduleStore, DailySchedule>(store => store.ReadAsync(_ct));
        Assert.Null(schedule.LastSuccess);
        CatalogPage users = await db.ReadAsync<IReportStore, CatalogPage>(
            store => store.CatalogAsync(SITE, "user", "", 0, _ct));
        Assert.Empty(users.Items);
    }

    /// <summary>Повторное сохранение времени не сбрасывает активацию, публикация фиксирует успех задания.</summary>
    [Fact]
    public async Task RecordsScheduleAttemptAndSuccessfulPublication()
    {
        // Arrange
        await using TimelineDatabase db = new(fixture);
        TimeOnly time = new(9, 15);
        DateOnly day = new(2026, 3, 5);
        DateTimeOffset enabled = db.Now;

        await db.InitializeAsync(SITE);
        await db.RunAsync<IScheduleStore>(store => store.SaveAsync(true, time, _ct));

        // Act
        db.Now = db.Now.AddMinutes(15);
        await db.RunAsync<IScheduleStore>(store => store.SaveAsync(true, time, _ct));
        await db.RunAsync<IScheduleStore>(store => store.MarkAsync(day, _ct));
        Report report = Snapshot(db.Now) with { ScheduledFor = day };
        await db.RunAsync<IReportPublisher>(store => store.ReplaceAsync(report, [], _ct));

        // Assert
        DailySchedule schedule = await db.ReadAsync<IScheduleStore, DailySchedule>(store => store.ReadAsync(_ct));
        Assert.Equal(new DailySchedule(true, time, day, day, enabled, db.Now), schedule);
    }

    /// <summary>Проверяет границы периода, разбиение на страницы и независимый от периода индекс.</summary>
    [Fact]
    public async Task PagesReportsWithoutRepeatingIndexOrLeakingPrivateFields()
    {
        // Arrange
        await using TimelineDatabase db = new(fixture);
        Report report = Snapshot(db.Now);
        Issue template = report.Issues[0];
        Issue[] issues = Enumerable.Range(1, 501).Select(i => template with
        {
            Key = $"DEV-{i:D3}",
            Entries = [template.Entries[0] with { Id = i.ToString() }]
        }).ToArray();
        ReportWindow window = new(db.Now, db.Now.AddDays(1), true, 0, Guid.Empty);

        await db.InitializeAsync(SITE);
        await db.RunAsync<IReportPublisher>(store => store.ReplaceAsync(report with { Issues = issues },
            [new JiraUser("u", "Alex", null, false)], _ct));

        // Act
        Report first = await db.ReadAsync<IReportStore, Report>(store => store.LoadAsync(SITE, _ct, window));
        ReportWindow next = window with { Offset = 500, Version = first.Version };
        Report last = await db.ReadAsync<IReportStore, Report>(store => store.LoadAsync(SITE, _ct, next));
        ReportWindow logs = window with { Done = false };
        Report outside = await db.ReadAsync<IReportStore, Report>(store => store.LoadAsync(SITE, _ct, logs));

        // Assert
        Assert.True(first.More);
        Assert.Equal(500, first.Issues.Count);
        Assert.Equal("DEV-500", first.Issues[^1].Key);
        Assert.Equal("DEV-501", Assert.Single(last.Issues).Key);
        Assert.False(last.More);
        Assert.Null(last.Index);
        Assert.Null(last.Projects);
        Assert.Empty(outside.Issues);
        Assert.NotNull(outside.Index);
        Assert.Equal(501, outside.Index.Tasks);
        Assert.Equal(501, outside.Index.Entries);
        Assert.Equal(new Participant("u", "Alex", 501, 501, false), Assert.Single(outside.Index.Participants));
        Assert.Single(outside.Index.Labels);
        Assert.All(first.Issues, issue => Assert.Null(Assert.Single(issue.Entries).Comment));
    }

    /// <summary>Старый профиль сохраняется при миграции и попадает в справочник после уточнения типа.</summary>
    [Fact]
    public async Task CatalogRequiresKnownPersonalAccount()
    {
        // Arrange
        await using TimelineDatabase db = new(fixture);
        ReportWindow window = new(db.Now, db.Now.AddDays(1), true, 0, Guid.Empty);
        JiraUser unknown = new("u", "Alex", null, true);

        await db.RunAsync<TimelineContext>(async context =>
        {
            await context.Database.MigrateAsync("20261222062012_TrackReportPublication", _ct);
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "AuthorAvatars" ("Id", "Site", "DisplayName", "Active", "Retry")
                VALUES ('u', {SITE}, 'Alex', TRUE, FALSE)
                """, _ct);
        });

        // Act
        await db.InitializeAsync(SITE);
        AvatarRow original = await db.ReadAsync<TimelineContext, AvatarRow>(context =>
            context.Set<AvatarRow>().SingleAsync(_ct));

        // Assert
        Assert.Equal("u", original.Id);
        Assert.Equal("Alex", original.DisplayName);
        Assert.True(original.Active);
        Assert.Null(original.AccountType);

        // Act
        await db.RunAsync<IReportPublisher>(store => store.ReplaceAsync(Snapshot(db.Now), [unknown], _ct));
        CatalogPage page = await db.ReadAsync<IReportStore, CatalogPage>(
            store => store.CatalogAsync(SITE, "user", "", 0, _ct));
        Report report = await db.ReadAsync<IReportStore, Report>(store => store.LoadAsync(SITE, _ct, window));

        // Assert
        Assert.Empty(page.Items);
        Assert.Equal(0, page.Count);
        Assert.NotNull(report.Index);
        Assert.Equal(0, report.Index.Users);
        Assert.Equal(new Participant("u", "Alex", 1, 1, true), Assert.Single(report.Index.Participants));

        // Act
        await db.RunAsync<IReportPublisher>(store => store.ReplaceAsync(Snapshot(db.Now),
            [unknown with { AccountType = "atlassian" }], _ct));
        await db.RunAsync<IUserStore>(store => store.SaveAuthorsAsync(SITE, [unknown], _ct));
        CatalogPage updated = await db.ReadAsync<IReportStore, CatalogPage>(
            store => store.CatalogAsync(SITE, "user", "", 0, _ct));

        // Assert
        Assert.Equal("u", Assert.Single(updated.Items).Key);

        // Act
        await db.RunAsync<IUserStore>(store => store.SaveAuthorsAsync(SITE,
            [unknown with { AccountType = "app" }], _ct));
        CatalogPage apps = await db.ReadAsync<IReportStore, CatalogPage>(
            store => store.CatalogAsync(SITE, "user", "Alex", 0, _ct));

        // Assert
        Assert.Empty(apps.Items);
        Assert.Equal(0, apps.Count);
    }

    /// <summary>Справочники фильтруют задачи, списания и пользователей, сохраняя общее число совпадений.</summary>
    [Fact]
    public async Task SearchesCatalogAndGuardsCommentUpdates()
    {
        // Arrange
        await using TimelineDatabase db = new(fixture);
        Report report = Snapshot(db.Now);
        JiraUser[] users =
        [
            new("u", "Alex", null, false, "atlassian"),
            new("bot", "Alex A", null, true, "app"),
            new("b", "Alex B", null, true, "customer"),
            new("service", "Alex C", null, true, "service_account")
        ];

        await db.InitializeAsync(SITE);
        await db.RunAsync<IReportPublisher>(store => store.ReplaceAsync(report, users, _ct));

        // Act
        CatalogPage people = await db.ReadAsync<IReportStore, CatalogPage>(
            store => store.CatalogAsync(SITE, "user", "ALEX", 1, _ct));
        Report dashboard = await db.ReadAsync<IReportStore, Report>(store => store.LoadAsync(SITE, _ct,
            new ReportWindow(db.Now, db.Now.AddDays(1), true, 0, Guid.Empty)));
        CatalogPage tasks = await db.ReadAsync<IReportStore, CatalogPage>(
            store => store.CatalogAsync(SITE, "issue", "SIGN", 0, _ct));
        CatalogPage logs = await db.ReadAsync<IReportStore, CatalogPage>(
            store => store.CatalogAsync(SITE, "log", "ale", 0, _ct));

        // Assert
        Assert.Equal(2, people.Count);
        Assert.Equal(2, dashboard.Index?.Users);
        Assert.Equal("b", Assert.Single(people.Items).Key);
        Assert.Equal("Design", Assert.Single(tasks.Items).Name);
        Assert.Equal(900, Assert.Single(logs.Items).Seconds);
        Assert.True(await db.ReadAsync<IDetailStore, bool>(store => store.HasIssueAsync(SITE, "DEV-1", _ct)));
        Assert.True(await db.ReadAsync<IDetailStore, bool>(store => store.HasTypeAsync(SITE, "7", _ct)));
        Assert.Equal("7", await db.ReadAsync<IDetailStore, string?>(store => store.ProjectIdAsync(SITE, "DEV", _ct)));

        // Act
        bool foreign = await db.ReadAsync<IDetailStore, bool>(store =>
            store.UpdateCommentAsync("other", "DEV-1", "11", "private", "foreign", _ct));
        bool changed = await db.ReadAsync<IDetailStore, bool>(store =>
            store.UpdateCommentAsync(SITE, "DEV-1", "11", "private", "updated", _ct));
        bool stale = await db.ReadAsync<IDetailStore, bool>(store =>
            store.UpdateCommentAsync(SITE, "DEV-1", "11", "private", "late", _ct));

        // Assert
        Assert.False(foreign);
        Assert.True(changed);
        Assert.False(stale);
        Assert.Equal("updated", await db.ReadAsync<IDetailStore, string?>(store =>
            store.CommentAsync(SITE, "DEV-1", "11", _ct)));
        Assert.Equal(report.Updated, (await db.ReadAsync<IReportStore, Report>(store => store.LoadAsync(SITE, _ct))).Updated);
    }

    /// <summary>Одинаковые ID не смешивают картинки, удаление проекта не очищает значок типа.</summary>
    [Fact]
    public async Task CatalogReplacementEvictsOnlyRemovedProjectIcons()
    {
        // Arrange
        await using TimelineDatabase db = new(fixture);
        IconKey project = new(SITE, IconKind.Project, "7");
        IconKey type = new(SITE, IconKind.IssueType, "7");
        DateTimeOffset before = db.Now.AddMinutes(-1);
        JiraImage image = new([1, 2], "image/png");

        await db.InitializeAsync(SITE);
        await db.RunAsync<IReportPublisher>(store => store.ReplaceAsync(Snapshot(db.Now), [], _ct));
        await db.RunAsync<IIconStore>(store => store.SaveAsync(project, image, db.Now, _ct));
        await db.RunAsync<IIconStore>(store => store.SaveAsync(type, image, db.Now, _ct));

        // Act
        await db.RunAsync<IIconStore>(store => store.SaveAsync(type, new JiraImage([3], "image/png"), before, _ct));
        JiraImage? saved = await db.ReadAsync<IIconStore, JiraImage?>(store => store.FindAsync(project, before, _ct));
        await db.RunAsync<IReportPublisher>(store => store.SaveProjectsAsync(SITE, [], _ct));

        // Assert
        Assert.NotNull(saved);
        Assert.Null(await db.ReadAsync<IIconStore, JiraImage?>(store => store.FindAsync(project, before, _ct)));
        Assert.Null(await db.ReadAsync<IIconStore, JiraImage?>(store => store.FindAsync(type, db.Now, _ct)));
        JiraImage? retained = await db.ReadAsync<IIconStore, JiraImage?>(store => store.FindAsync(type, before, _ct));
        Assert.NotNull(retained);
        Assert.Equal(image.Bytes, retained.Bytes);
    }

    /// <summary>При сбое загрузки сохраняется прежняя картинка, при смене URL запоздавший ответ игнорируется.</summary>
    [Fact]
    public async Task PreservesAvatarAcrossRetriesAndRejectsLateDownload()
    {
        // Arrange
        await using TimelineDatabase db = new(fixture);
        const string URL = "https://example.invalid/first";
        JiraUser user = new("u", "Alex", URL, true);
        AvatarDownload download = new(new Avatar([1], "image/png"), false);

        await db.InitializeAsync(SITE);
        await db.RunAsync<IUserStore>(store => store.SaveAuthorsAsync(SITE, [user], _ct));
        await db.RunAsync<IDetailStore>(store => store.CacheAsync(SITE, "u", URL, download, db.Now, _ct));

        // Act
        await db.RunAsync<IUserStore>(store =>
            store.SaveAuthorsAsync(SITE, [new JiraUser("u", "New", null)], _ct));
        await db.RunAsync<IDetailStore>(store =>
            store.CacheAsync(SITE, "u", URL, AvatarDownload.Failed, db.Now.AddDays(1), _ct));

        // Assert
        AvatarSource? retry = await db.ReadAsync<IDetailStore, AvatarSource?>(store => store.FindAsync(SITE, "u", _ct));
        Assert.NotNull(retry);
        Assert.True(retry.Retry);
        Assert.NotNull(retry.Image);
        Assert.Equal(new byte[] { 1 }, retry.Image.Bytes);

        // Act
        JiraUser changed = user with { AvatarUrl = "https://example.invalid/next" };
        await db.RunAsync<IReportPublisher>(store => store.ReplaceAsync(Snapshot(db.Now), [changed], _ct));
        await db.RunAsync<IDetailStore>(store => store.CacheAsync(SITE, "u", URL, download, db.Now.AddDays(2), _ct));

        // Assert
        AvatarSource? current = await db.ReadAsync<IDetailStore, AvatarSource?>(store => store.FindAsync(SITE, "u", _ct));
        Assert.Equal(new AvatarSource("https://example.invalid/next", null, null), current);
        Assert.Null(await db.ReadAsync<IDetailStore, AvatarSource?>(store => store.FindAsync("other", "u", _ct)));
    }

    /// <summary>Формирует завершённую задачу с приватным комментарием.</summary>
    private static Report Snapshot(DateTimeOffset now)
    {
        TimeEntry log = new("11", now.AddHours(-2), 900, "u", "Alex", "private");
        Issue issue = new("DEV-1", "Design", "DEV", "Task", "Done", "Low", "u", "Alex",
            now.AddDays(-1), now, false, [log], TypeId: "7");

        return new Report(SITE, now, [issue], [new JiraProject("7", "DEV", "Project")]);
    }
}
