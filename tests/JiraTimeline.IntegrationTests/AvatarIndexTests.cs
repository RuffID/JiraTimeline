using System.Text.Json;
using JiraTimeline.Application;
using JiraTimeline.Application.Models;
using JiraTimeline.Application.Publishing;
using Xunit;

namespace JiraTimeline.IntegrationTests;

/// <summary>Проверяет признаки аватаров участников при чтении фильтров из изолированной БД.</summary>
[Trait("Dependency", "Docker")]
public class AvatarIndexTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    /// <summary>Наличие адреса проверяется до загрузки изображения, сам адрес остаётся в БД.</summary>
    [Fact]
    public async Task ExposesOnlyAvatarAvailabilityForBothRoles()
    {
        // Arrange
        const string SITE = "example.atlassian.net";
        const string URL = "https://example.invalid/private-avatar";
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using TimelineDatabase db = new(fixture);
        TimeEntry log = new("1", db.Now, 60, "u", "Alex");
        Issue issue = new("DEV-1", "Task", "DEV", "Task", "Done", "Low", "u", "Alex",
            db.Now.AddDays(-1), db.Now, false, [log, log with { Id = "2", AuthorId = "v", Author = "Sam" }]);
        Report snapshot = new(SITE, db.Now, [issue], []);
        ReportWindow window = new(db.Now, db.Now.AddDays(1), true, 0, Guid.Empty);
        await db.InitializeAsync(SITE);
        await db.RunAsync<IReportPublisher>(store => store.ReplaceAsync(snapshot,
            [new JiraUser("u", "Alex", URL), new JiraUser("v", "Sam", null)], ct));

        // Act
        Report report = await db.ReadAsync<IReportStore, Report>(store => store.LoadAsync(SITE, ct, window));

        // Assert
        Assert.NotNull(report.Index);
        Participant person = Assert.Single(report.Index.Participants, item => item.Id == "u");
        Assert.True(person.HasAvatar);
        Assert.Equal(1, person.Assigned);
        Assert.Equal(1, person.Logs);
        Assert.False(Assert.Single(report.Index.Participants, item => item.Id == "v").HasAvatar);
        string json = JsonSerializer.Serialize(report.Index, JsonSerializerOptions.Web);
        Assert.Contains("\"hasAvatar\":true", json);
        Assert.Contains("\"hasAvatar\":false", json);
        Assert.DoesNotContain(URL, json);
    }
}
