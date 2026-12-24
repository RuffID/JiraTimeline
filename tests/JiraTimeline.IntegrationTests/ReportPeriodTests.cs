using JiraTimeline.Application;
using JiraTimeline.Application.Models;
using JiraTimeline.Application.Publishing;
using Xunit;

namespace JiraTimeline.IntegrationTests;

/// <summary>Проверяет отбор задач по датам на PostgreSQL до разбиения отчёта на страницы.</summary>
[Trait("Dependency", "Docker")]
public class ReportPeriodTests(PostgresFixture fixture)
    : IClassFixture<PostgresFixture>
{
    /// <summary>Создание, решение и списания дают одну строку даже при совпадении всех условий.</summary>
    [Fact]
    public async Task IncludesEachIssueWithAnyEventInWindowOnce()
    {
        // Arrange
        const string site = "example.atlassian.net";
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using TimelineDatabase db = new(fixture);

        DateTimeOffset start = db.Now.AddDays(-1);
        DateTimeOffset end = db.Now;
        TimeEntry log = new("1", start, 60, "u", "Alex");
        Issue open = new("DEV-1", "Design", "DEV", "Task", "Open", "Low", "u", "Alex", start, null, false, []);
        Issue older = open with { Created = start.AddDays(-1) };
        Issue[] issues =
        [
            open,
            older with { Key = "DEV-2", Resolved = start, Status = "Done" },
            older with { Key = "DEV-3", Entries = [log] },
            open with { Key = "DEV-4", Resolved = end.AddSeconds(-1), Status = "Done",
                Entries = [log with { Id = "2" }, log with { Id = "3", Started = start.AddHours(1) }] },
            older with { Key = "DEV-5", Resolved = end, Status = "Done",
                Entries = [log with { Id = "4", Started = end }, log with { Id = "5", Started = start.AddSeconds(-1) }] },
            open with { Key = "DEV-6", Created = end }
        ];
        Report report = new(site, end, issues, [new JiraProject("7", "DEV", "Project")]);
        ReportWindow window = new(start, end, false, 0, Guid.Empty, All: true);

        await db.InitializeAsync(site);
        await db.RunAsync<IReportPublisher>(store => store.ReplaceAsync(report, [], ct));

        // Act
        Report result = await db.ReadAsync<IReportStore, Report>(store => store.LoadAsync(site, ct, window));

        // Assert
        Assert.Equal(["DEV-1", "DEV-2", "DEV-3", "DEV-4"], result.Issues.Select(issue => issue.Key));
        Assert.Equal([0, 0, 1, 2], result.Issues.Select(issue => issue.Entries.Count));
        Assert.False(result.More);
    }
}
