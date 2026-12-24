using System.Net;
using System.Security.Claims;
using EFCoreLibrary.Extensions;
using Microsoft.Extensions.DependencyInjection;
using HttpClientLibrary.Clients;
using HttpClientLibrary.Exceptions;
using JiraTimeline.Hosting;
using JiraTimeline.Infrastructure.Jira;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using JiraTimeline.Application;
using JiraTimeline.Application.Models;
using JiraTimeline.Domain;
using JiraTimeline.Infrastructure.Storage;
using JiraTimeline.Infrastructure.Storage.Rows;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace JiraTimeline.Tests;

/// <summary>Проверяет восстановление, пороги и выборку без соединения с PostgreSQL.</summary>
public class PublicationTests
{
    /// <summary>При смене адреса достаточно одной строки прежнего источника для отказа.</summary>
    [Fact]
    public void RejectsMixedSites()
    {
        // Arrange
        const string SITE = "https://team.atlassian.net";

        // Act
        SiteBinding.EnsureSameSite(SITE, []);
        SiteBinding.EnsureSameSite(SITE, [SITE.ToUpperInvariant()]);
        Exception? error = Record.Exception(() => SiteBinding.EnsureSameSite(SITE, [SITE, "https://other.atlassian.net"]));

        // Assert
        Assert.IsType<InvalidOperationException>(error);
    }

    /// <summary>Проверяет точную границу, полное исчезновение и первое заполнение.</summary>
    [Theory]
    [InlineData(0, 0, 0, 0, false)]
    [InlineData(100, 100, 71, 71, false)]
    [InlineData(100, 100, 70, 100, true)]
    [InlineData(1, 10, 1, 7, true)]
    [InlineData(1, 1, 0, 0, true)]
    public void DetectsDrop(int tasks, int logs, int nextTasks, int nextLogs, bool expected)
    {
        // Arrange
        // Act
        string? text = Publication.Compare(tasks, logs, nextTasks, nextLogs);

        // Assert
        Assert.Equal(expected, text is not null);
    }

    /// <summary>Копия не переносит старые тексты из снимка в новый отчёт.</summary>
    [Fact]
    public async Task ExcludesLegacyCommentsFromArchive()
    {
        // Arrange
        EntryRow entry = new()
        {
            Id = "1", AuthorId = "a", Author = "Автор", Comment = "Текст", Seconds = 4,
            Started = DateTimeOffset.UnixEpoch
        };
        IssueRow task = new()
        {
            Key = "P-1", Summary = "Задача", Project = "P", Type = "Тип", Status = "Готово",
            Created = DateTimeOffset.UnixEpoch, Resolved = DateTimeOffset.UnixEpoch.AddDays(1), ByStatus = true,
            Priority = "Средний", Assignee = "", AssigneeId = "", Entries = [entry]
        };
        ImportRow snapshot = new() { Site = "site", Updated = DateTimeOffset.UnixEpoch, Issues = [task] };
        ReportArchive archive = new(snapshot, [new JiraProject("10", "P", "Проект")]);

        // Act
        using TimelineContext context = new TimelineContextFactory().CreateDbContext([]);
        string query = ReportWriter.ArchiveIssues(context.Set<ImportRow>().AsNoTracking()
            .Where(item => item.Site == snapshot.Site)).ToQueryString();
        byte[] bytes = await ReportArchive.PackAsync(snapshot.Site, snapshot.Updated,
            snapshot.Issues.ToAsyncEnumerable(), archive.Projects, TestContext.Current.CancellationToken);
        ReportArchive loaded = ReportArchive.Unpack(bytes, snapshot.Site);

        // Assert
        Assert.DoesNotContain("ViewedComments", query);
        Assert.DoesNotContain("AuthorAvatars", query);
        Assert.Null(Assert.Single(Assert.Single(loaded.Snapshot.Issues).Entries).Comment);
        Assert.Equal(archive.Projects, loaded.Projects);
        Assert.Throws<InvalidOperationException>(() => ReportArchive.Unpack(bytes, "another"));
    }

    /// <summary>Проверяет перевод ограничений периода и страниц непосредственно провайдером PostgreSQL.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void ProjectsPeriodBeforeReading(bool done, bool all)
    {
        // Arrange
        using TimelineContext context = new TimelineContextFactory().CreateDbContext([]);
        DateTimeOffset start = DateTimeOffset.UnixEpoch;
        ReportWindow window = new(start, start.AddDays(1), done, 500, Guid.NewGuid(), All: all);

        // Act
        string sql = context.Set<ImportRow>().AsNoTracking().Select(ReportStore.Summary(window)).ToQueryString();

        // Assert
        Assert.Contains("LIMIT", sql);
        Assert.Contains("OFFSET", sql);
        Assert.Contains(">=", sql);
        Assert.Contains("<", sql);
        Assert.DoesNotContain("Comment", sql);
        Assert.Contains("\"ContentRevision\"", sql);
        Assert.DoesNotContain("\"Content\"", sql);
        Assert.DoesNotContain("Note", sql);
        Assert.DoesNotContain("Previous", sql);
        Assert.Equal(!done, sql.Contains("EXISTS", StringComparison.Ordinal));
        if (all)
        {
            Assert.Contains("\"Created\" >=", sql);
            Assert.Contains("\"Resolved\" >=", sql);
        }
    }

    /// <summary>Проверяет набор полей одной пакетной записи без открытия соединения.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StagesOnlyRequiredProfileChanges(bool replaced)
    {
        // Arrange
        ServiceCollection services = new();
        services.AddScoped(_ => new TimelineContextFactory().CreateDbContext([]));
        services.AddEfCoreContext<TimelineContext, TimelineContext>();
        services.AddEfCoreBaseRepositories<TimelineContext>();
        services.AddScoped<ProfileWriter>();
        using ServiceProvider provider = services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
        using IServiceScope scope = provider.CreateScope();
        TimelineContext context = scope.ServiceProvider.GetRequiredService<TimelineContext>();
        ProfileWriter writer = scope.ServiceProvider.GetRequiredService<ProfileWriter>();

        StoredProfile saved = new("a", "Old", "/old", false, "customer");
        string? url = null;
        if (replaced)
        {
            url = "/new";
        }

        // Act
        writer.Update("site", saved, saved.Merge(new JiraUser("a", "New", url), false));

        // Assert
        var entry = Assert.Single(context.ChangeTracker.Entries<AvatarRow>());
        AvatarRow row = entry.Entity;
        Assert.Equal("customer", row.AccountType);
        Assert.True(entry.Property(item => item.DisplayName).IsModified);
        Assert.False(row.Active);
        Assert.Equal(replaced, entry.Property(item => item.Url).IsModified);
        Assert.Equal(replaced, entry.Property(item => item.Image).IsModified);
        Assert.Equal(replaced, entry.Property(item => item.Checked).IsModified);
        Assert.Equal(replaced, entry.Property(item => item.Retry).IsModified);
        Assert.Equal(replaced, entry.Property(item => item.MediaType).IsModified);
    }

    /// <summary>Реальная цепочка клиента прерывает импорт на отказе без дополнительного запроса прав.</summary>
    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.Unauthorized)]
    public async Task DeniedImportPreservesReport(HttpStatusCode status)
    {
        // Arrange
        ImageClient transport = new() { Status = status, Bytes = "{}"u8.ToArray() };
        using HttpClient http = transport.CreateClient("Jira");
        JiraOptions options = new() { Site = "https://example.atlassian.net" };
        JiraReader source = new(new HttpApiClient(http, NullLogger<HttpApiClient>.Instance), Options.Create(options));
        Report previous = new(options.Site, DateTimeOffset.UnixEpoch, [], []);
        ReportStoreStub store = new() { Saved = previous };
        SyncService sync = new(source, store, store, new ScheduleStub(), new SyncQueue(), TimeProvider.System, NullLogger<SyncService>.Instance);

        // Act
        Exception? error = await Record.ExceptionAsync(() => sync.RunAsync(TestContext.Current.CancellationToken));

        // Assert
        HttpRequestFailedException failure = Assert.IsType<HttpRequestFailedException>(error);
        Assert.Equal(status, failure.StatusCode);
        Assert.Contains("не изменены", SyncWorker.Describe(failure.StatusCode));
        Assert.Same(previous, store.Saved);
        Assert.EndsWith("/myself", Assert.Single(transport.Paths));
    }

    /// <summary>Защищает восстановление от гостя и устаревшей версии и не обращается в Jira.</summary>
    [Fact]
    public async Task RestoresOnlyConfirmedVersion()
    {
        // Arrange
        ImageClient transport = new();
        using HttpClient http = transport.CreateClient("Jira");
        JiraOptions options = new() { Site = "https://example.atlassian.net" };
        JiraReader source = new(new HttpApiClient(http, NullLogger<HttpApiClient>.Instance), Options.Create(options));
        Guid version = Guid.NewGuid();
        ReportStoreStub store = new() { Saved = new Report(options.Site, DateTimeOffset.UnixEpoch, [], []) { Version = version } };
        SyncQueue queue = new();
        Dashboard dashboard = new(store, source, queue);
        ClaimsPrincipal admin = new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "bootstrap")], "cookie"));
        CancellationToken ct = TestContext.Current.CancellationToken;

        // Act
        var denied = await dashboard.RestoreAsync(new ClaimsPrincipal(), version, ct);
        var stale = await dashboard.RestoreAsync(admin, Guid.NewGuid(), ct);
        var accepted = await dashboard.RestoreAsync(admin, version, ct);
        var busy = dashboard.Start(admin);

        // Assert
        Assert.Equal(ServiceError.Unauthorized, denied.Error);
        Assert.Equal(ServiceError.StaleReport, stale.Error);
        Assert.Equal(version, accepted.Data?.RestoreVersion);
        Assert.True(accepted.Data?.Restoring);
        Assert.Equal(ServiceError.Busy, busy.Error);

        // Act
        SyncService sync = new(source, store, store, new ScheduleStub(), queue, TimeProvider.System, NullLogger<SyncService>.Instance);
        await sync.RunAsync(ct, await queue.WaitAsync(ct));
        queue.Complete(null);
        queue.Start();
        await queue.WaitAsync(ct);
        queue.Complete(SyncWorker.Describe(HttpStatusCode.Forbidden));
        var state = await dashboard.StatusAsync(admin, ct);

        // Assert
        Assert.True(store.Restored);
        Assert.Empty(transport.Paths);
        Assert.Equal(version, state.Data?.Version);
        Assert.Contains("Недостаточно прав", state.Data!.Error);
        Assert.Contains("не изменены", state.Data.Error);
    }

    /// <summary>Проверяет пропуск, пограничные три часа, повтор и успешную фиксацию.</summary>
    [Fact]
    public void CatchesUpOnlyAfterMissedSchedule()
    {
        // Arrange
        DateTimeOffset now = new(2026, 12, 22, 4, 0, 0, TimeSpan.Zero);
        DateOnly today = new(2026, 12, 22);
        DailySchedule schedule = new(true, new TimeOnly(3, 0), today);
        DailySchedule failed = schedule with { StartedAt = now.AddMinutes(-14) };
        DailySchedule success = schedule with { LastSuccess = today };

        // Act
        DateOnly? missed = schedule.Due(now, TimeZoneInfo.Utc);
        DateOnly? soon = schedule.Due(now.AddHours(20), TimeZoneInfo.Utc);

        // Assert
        Assert.Equal(today, missed);
        Assert.Null(soon);
        Assert.Equal(today, schedule.Due(now.AddHours(20).AddMinutes(-1), TimeZoneInfo.Utc));
        Assert.Null(success.Due(now, TimeZoneInfo.Utc));
        Assert.Null(failed.Due(now, TimeZoneInfo.Utc));
        Assert.Equal(today, failed.Due(now.AddMinutes(1), TimeZoneInfo.Utc));
        Assert.Null((schedule with { EnabledAt = now }).Due(now, TimeZoneInfo.Utc));
        Assert.Null((schedule with { Enabled = false }).Due(now, TimeZoneInfo.Utc));
    }
}
