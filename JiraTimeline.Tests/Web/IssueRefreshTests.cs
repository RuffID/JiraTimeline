using System.Net;
using System.Text;
using System.Text.Json;
using JiraTimeline.Application;
using JiraTimeline.Application.Models;
using JiraTimeline.Pages;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace JiraTimeline.Tests.Web;

/// <summary>Проверяет команду карточки и изолированные запросы Jira в области задания.</summary>
public class IssueRefreshTests
{
    private const string PROFILE = """{"accountId":"owner"}""";
    private const string CARD = """
        {"id":"101","key":"P-1","fields":{"summary":"Revised","project":{"key":"P"},
         "comment":{"startAt":0,"total":0,"comments":[]},"description":"private",
         "issuetype":{"name":"Task","id":"7"},"status":{"name":"Closed","statusCategory":{"key":"done"}},
         "priority":{"name":"High"},"assignee":{"displayName":"Alex","accountId":"a"},
         "created":"2026-03-01T10:00:00Z","resolutiondate":"2026-03-05T08:00:00Z"}}
        """;
    private const string LOG = """
        {"id":"11","issueId":"101","started":"2026-03-05T07:00:00Z","timeSpentSeconds":120,
         "comment":"ignored","author":{"accountId":"b","displayName":"Ben"}}
        """;
    private const string EMPTY = """{"startAt":0,"total":0,"worklogs":[]}""";
    private static readonly DateTimeOffset Now = new(2026, 3, 5, 9, 0, 0, TimeSpan.Zero);
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    /// <summary>Обновляет приватное содержимое и все страницы списаний одной задачи.</summary>
    [Fact]
    public async Task ReplacesOneIssueWithAllWorklogs()
    {
        // Arrange
        using ImageClient transport = Transport(PROFILE, CARD,
            Page(0, LOG), Page(1, LOG.Replace("\"11\"", "\"33\"")), ImageClient.NO_CHANGES);
        await using PageServices setup = new(transport: transport);
        Report saved = Seed(setup);
        IndexModel page = setup.Page<IndexModel>();

        // Act
        JsonResult accepted = await page.OnPostRefreshIssueAsync("P-1", saved.Version, _ct);
        string json = JsonSerializer.Serialize(accepted.Value, JsonSerializerOptions.Web);

        // Assert
        Assert.Null(accepted.StatusCode);
        Assert.Contains("\"refreshingIssue\":true", json);
        Assert.DoesNotContain("Original title", json);

        // Act
        JsonResult duplicate = await page.OnPostRefreshIssueAsync("P-1", saved.Version, _ct);
        ServiceResult<SyncState> full = setup.Queue.Start(full: true);

        // Assert
        Assert.Equal(409, duplicate.StatusCode);
        Assert.Equal(ServiceError.Busy, full.Error);
        Assert.Empty(transport.Paths);

        // Act
        await RunAsync(setup);

        // Assert
        Assert.Equal(5, transport.Paths.Count);
        Assert.EndsWith("issue/101/changelog?startAt=0&maxResults=100", transport.Paths[4]);
        Assert.Equal("/rest/api/3/myself", transport.Paths[0]);
        Assert.StartsWith("/rest/api/3/issue/101?fields=summary,", transport.Paths[1]);
        Assert.Contains("comment,attachment", transport.Paths[1]);
        Assert.Equal("/rest/api/3/issue/101/worklog?startAt=0&maxResults=100", transport.Paths[2]);
        Assert.Equal("/rest/api/3/issue/101/worklog?startAt=1&maxResults=100", transport.Paths[3]);
        ImportBatch batch = Assert.IsType<ImportBatch>(setup.Reports.Batch);
        Assert.Equal(saved.Version, batch.IssueVersion);
        Assert.Equal("P-1", Assert.Single(batch.Originals!).Key);
        Assert.Null(batch.Checkpoint);
        Assert.Null(batch.Report.Projects);
        Issue issue = Assert.Single(batch.Report.Issues);
        Assert.Equal("Revised", issue.Summary);
        Assert.Equal("Closed", issue.Status);
        Assert.Equal("High", issue.Priority);
        Assert.Equal("Alex", issue.Assignee);
        Assert.Equal(["11", "33"], issue.Entries.Select(item => item.Id));
        Assert.Equal(240, issue.Entries.Sum(item => item.Seconds));
        Assert.All(issue.Entries, item => Assert.Null(item.Comment));
        Assert.Equal("private", issue.Content?.Description?.Text);
        Assert.Contains(issue.Entries, item => item.Note?.Body?.Text == "ignored");
        Assert.Equal(["a", "b"], batch.Users.Select(user => user.AccountId).Order());
        Assert.Equal(0, setup.Details.Writes);
        Assert.Null(setup.Attempt);
        Assert.Null(setup.Queue.Current().CheckedAt);
        Assert.False(setup.Queue.Current().RefreshingIssue);
    }

    /// <summary>Проверяет доступ и совпадение версии до сетевого запроса.</summary>
    [Fact]
    public async Task RejectsMissingUnauthorizedAndStaleRequests()
    {
        // Arrange
        await using PageServices setup = new();
        Report saved = Seed(setup);
        IndexModel page = setup.Page<IndexModel>();
        IndexModel guest = setup.Page<IndexModel>(null);

        // Act
        JsonResult denied = await guest.OnPostRefreshIssueAsync("P-1", saved.Version, _ct);
        JsonResult empty = await page.OnPostRefreshIssueAsync("", saved.Version, _ct);
        JsonResult missing = await page.OnPostRefreshIssueAsync("P-9", saved.Version, _ct);
        JsonResult stale = await page.OnPostRefreshIssueAsync("P-1", Guid.NewGuid(), _ct);

        // Assert
        Assert.Equal(401, denied.StatusCode);
        Assert.Equal(404, empty.StatusCode);
        Assert.Equal(404, missing.StatusCode);
        Assert.Equal(409, stale.StatusCode);
        Assert.False(setup.Queue.Current().Running);

        // Act
        await page.OnPostRefreshIssueAsync("P-1", saved.Version, _ct);
        setup.Reports.Saved = saved with { Version = Guid.NewGuid() };
        Exception? error = await Record.ExceptionAsync(() => RunAsync(setup));

        // Assert
        Assert.IsType<InvalidOperationException>(error);
        Assert.Empty(setup.Transport.Paths);
        Assert.Null(setup.Reports.Batch);
    }

    /// <summary>Повторное открытие сохраняет задачу и обновляет её списания.</summary>
    [Fact]
    public async Task KeepsReopenedIssueAndItsWorklogs()
    {
        // Arrange
        string card = CARD.Replace("\"done\"", "\"indeterminate\"").Replace("Closed", "Active");
        string logs = """{"startAt":0,"total":1,"worklogs":[""" + LOG + "]}";
        using ImageClient transport = Transport(PROFILE, card, logs, ImageClient.NO_CHANGES);
        await using PageServices setup = new(transport: transport);
        Report saved = Seed(setup);
        await setup.Page<IndexModel>().OnPostRefreshIssueAsync("P-1", saved.Version, _ct);

        // Act
        await RunAsync(setup);

        // Assert
        Assert.Equal(4, transport.Paths.Count);
        ImportBatch batch = Assert.IsType<ImportBatch>(setup.Reports.Batch);
        Issue issue = Assert.Single(batch.Report.Issues);
        Assert.Equal("Active", issue.Status);
        Assert.Null(issue.Resolved);
        Assert.False(issue.ByStatus);
        Assert.Equal("11", Assert.Single(issue.Entries).Id);
        Assert.Equal("P-1", Assert.Single(batch.Originals!).Key);
        Assert.Equal(saved.Version, batch.IssueVersion);
    }

    /// <summary>Вебхук перечитывает перемещённую задачу по ID, включая правки и удаления приватных данных.</summary>
    [Fact]
    public async Task ReconcilesWebhookAgainstLatestIssueAndReplaysWithoutPublication()
    {
        // Arrange
        string moved = CARD.Replace("P-1", "P-9");
        string comment = """{"id":"5","created":"2026-03-05T07:00:00Z","body":"edited"}""";
        string discussion = moved.Replace("\"total\":0,\"comments\":[]", "\"total\":1,\"comments\":[" + comment + "]");
        string logs = """{"startAt":0,"total":1,"worklogs":[""" + LOG + "]}";
        using ImageClient transport = Transport(PROFILE, discussion, logs, ImageClient.NO_CHANGES,
            moved, EMPTY, ImageClient.NO_CHANGES, moved, EMPTY, ImageClient.NO_CHANGES);
        await using PageServices setup = new(transport: transport);
        Report saved = Seed(setup);
        SyncService sync = setup.Services.GetRequiredService<SyncService>();

        // Act
        Assert.True(await sync.TryWebhookAsync("101", _ct));
        ImportBatch first = Assert.IsType<ImportBatch>(setup.Reports.Batch);
        Issue current = Assert.Single(first.Report.Issues);

        // Assert
        Assert.Equal("P-1", Assert.Single(first.Originals!).Key);
        Assert.Equal("P-9", current.Key);
        Assert.Equal("edited", Assert.Single(current.Content!.Comments).Note.Body?.Text);
        Assert.Equal("ignored", Assert.Single(current.Entries).Note?.Body?.Text);
        Assert.Equal(saved.Version, first.IssueVersion);

        // Act
        Assert.True(await sync.TryWebhookAsync("101", _ct));
        ImportBatch removed = Assert.IsType<ImportBatch>(setup.Reports.Batch);
        Issue latest = Assert.Single(removed.Report.Issues);
        Assert.True(await sync.TryWebhookAsync("101", _ct));

        // Assert
        Assert.Empty(latest.Entries);
        Assert.Empty(latest.Content!.Comments);
        Assert.Same(removed, setup.Reports.Batch);
        Assert.Null(removed.Checkpoint);
        Assert.Null(setup.Attempt);
    }

    /// <summary>Команда, принятая во время вебхука, проверяет версию уже после публикации.</summary>
    [Fact]
    public async Task SerializesRestoreQueuedDuringWebhookRead()
    {
        // Arrange
        Queue<string> replies = new([PROFILE, CARD, EMPTY, ImageClient.NO_CHANGES]);
        Task? restore = null;
        Action? start = null;
        using ImageClient transport = new()
        {
            Reply = (request, _) =>
            {
                if (replies.Count == 2)
                {
                    start!();
                }

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = request,
                    Content = new StringContent(replies.Dequeue(), Encoding.UTF8, "application/json")
                };
            }
        };
        await using PageServices setup = new(transport: transport);
        Report saved = Seed(setup);
        start = () =>
        {
            setup.Queue.Start(restoreVersion: saved.Version);
            restore = RunAsync(setup);
        };

        // Act
        bool processed = await setup.Services.GetRequiredService<SyncService>().TryWebhookAsync("101", _ct);
        Exception? error = await Record.ExceptionAsync(() => restore!);

        // Assert
        Assert.True(processed);
        Assert.IsType<InvalidOperationException>(error);
        Assert.False(setup.Reports.Restored);
        Assert.Equal("Revised", Assert.Single(setup.Reports.Saved!.Issues).Summary);
    }

    /// <summary>Уже актуальная задача не вытесняет предыдущую резервную копию.</summary>
    [Fact]
    public async Task UnchangedIssueDoesNotPublish()
    {
        // Arrange
        using ImageClient transport = Transport(PROFILE, CARD, EMPTY, ImageClient.NO_CHANGES, PROFILE, CARD, EMPTY, ImageClient.NO_CHANGES);
        await using PageServices setup = new(transport: transport);
        Report saved = Seed(setup);
        IndexModel page = setup.Page<IndexModel>();
        await page.OnPostRefreshIssueAsync("P-1", saved.Version, _ct);
        await RunAsync(setup);
        ImportBatch first = Assert.IsType<ImportBatch>(setup.Reports.Batch);
        setup.Reports.Saved = first.Report with { Version = Guid.NewGuid() };

        // Act
        await page.OnPostRefreshIssueAsync("P-1", setup.Reports.Saved.Version, _ct);
        await RunAsync(setup);

        // Assert
        Assert.Equal(8, transport.Paths.Count);
        Assert.Same(first, setup.Reports.Batch);
    }

    /// <summary>Несовпадение ID и неполные данные не изменяют ни одну задачу.</summary>
    [Theory]
    [InlineData("identity")]
    [InlineData("owner")]
    [InlineData("category")]
    [InlineData("truncated")]
    public async Task RejectsInvalidResponse(string scenario)
    {
        // Arrange
        string issue = scenario switch
        {
            "identity" => CARD.Replace("101", "102"),
            "category" => CARD.Replace("\"done\"", "\"unexpected\""),
            _ => CARD
        };
        string log = LOG;
        if (scenario == "owner")
        {
            log = LOG.Replace("101", "102");
        }

        using ImageClient transport = Transport(PROFILE, issue, Page(0, log), """{"startAt":1,"total":2,"worklogs":[]}""");
        await using PageServices setup = new(transport: transport);
        Report saved = Seed(setup);
        await setup.Page<IndexModel>().OnPostRefreshIssueAsync("P-1", saved.Version, _ct);

        // Act
        Exception? error = await Record.ExceptionAsync(() => RunAsync(setup));

        // Assert
        Assert.IsType<InvalidDataException>(error);
        Assert.Same(saved, setup.Reports.Saved);
        Assert.Null(setup.Reports.Batch);
        Assert.Equal(0, setup.Details.Writes);
    }

    /// <summary>Обрабатывает ровно одно принятое задание в отдельной области зависимостей.</summary>
    private async Task RunAsync(PageServices setup)
    {
        Assert.True(setup.Queue.Current().Running);
        Assert.False(await setup.Queue.WaitAsync(_ct));
        await using AsyncServiceScope scope = setup.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<SyncService>().RunAsync(_ct);
        setup.Queue.Complete(null);
    }

    /// <summary>Создаёт снимок со старыми списаниями и второй задачей того же проекта.</summary>
    private static Report Seed(PageServices setup)
    {
        setup.Clock.Now = Now;
        TimeEntry log = new("11", Now, 600, "a", "Alex");
        Issue issue = new("P-1", "Original title", "P", "Task", "Done", "Low", "a", "Alex",
            Now.AddDays(-1), Now, false, [log, log with { Id = "22" }]) { JiraId = "101" };
        Report saved = new("https://example.atlassian.net", Now.AddHours(-1),
            [issue, issue with { Key = "P-2", JiraId = "102", Entries = [] }], []) { Version = Guid.NewGuid() };
        setup.Reports.Saved = saved;
        return saved;
    }

    /// <summary>Имитирует ограничение ответа Jira одной записью на страницу.</summary>
    private static string Page(int start, string log)
    {
        return $$"""{"startAt":{{start}},"total":2,"worklogs":[{{log}}]}""";
    }

    /// <summary>Журнал сам меняет версию при повторном входе в статус, повторная доставка идемпотентна.</summary>
    [Fact]
    public async Task PublishesHistoryOnlyChangeOnce()
    {
        // Arrange
        string card = CARD.Replace("\"status\":{", "\"status\":{\"id\":\"2\",");
        const string first = """
            {"startAt":0,"total":3,"isLast":false,"values":[
             {"id":"a","items":[{"fieldId":"customfield_2","field":"Status","toString":"secret"}]},
             {"id":"b","created":"2026-03-02T13:00:00.000+0300","items":[
               {"fieldId":"status","from":"2","to":"1","toString":"Was active"}]}]}
            """;
        const string last = """
            {"startAt":2,"total":3,"isLast":true,"values":[
             {"id":"c","created":"2026-03-05T08:00:00Z","items":[
               {"field":"status","from":"1","to":"2","toString":"Closed"}]}]}
            """;
        const string statuses = """
            [{"id":"1","name":"Same","statusCategory":{"colorName":"blue"}},
             {"id":"2","name":"Same","statusCategory":{"colorName":"green"}}]
            """;
        using ImageClient transport = Transport(PROFILE, card, EMPTY, ImageClient.NO_CHANGES,
            card, EMPTY, first, statuses, last, card, EMPTY, first, statuses, last);
        await using PageServices setup = new(transport: transport);
        Seed(setup);
        SyncService sync = setup.Services.GetRequiredService<SyncService>();
        await sync.TryWebhookAsync("101", _ct);
        ImportBatch original = Assert.IsType<ImportBatch>(setup.Reports.Batch);

        // Act
        await sync.TryWebhookAsync("101", _ct);
        ImportBatch next = Assert.IsType<ImportBatch>(setup.Reports.Batch);
        setup.Clock.Now = setup.Clock.Now.AddMinutes(2);
        await sync.TryWebhookAsync("101", _ct);

        // Assert
        Assert.NotSame(original, next);
        Assert.Same(next, setup.Reports.Batch);
        StatusHistory history = Assert.Single(next.Report.Issues).History!;
        Assert.Equal(["b", "c"], history.Changes.Select(item => item.ChangeId));
        Assert.Equal(new DateTimeOffset(2026, 3, 2, 10, 0, 0, TimeSpan.Zero), history.Changes[0].At);
        Assert.Equal(new StatusValue("1", "Same", "blue"), history.Changes[0].To);
        Assert.Equal(new StatusValue("2", "Same", "green"), history.Changes[1].To);
        Assert.DoesNotContain("secret", JsonSerializer.Serialize(history));
        Assert.Equal(2, transport.Paths.Count(path => path == "/rest/api/3/status"));
        Assert.Equal(2, transport.Paths.Count(path => path.EndsWith("/101/changelog?startAt=2&maxResults=100", StringComparison.Ordinal)));
    }

    /// <summary>Не заменяет опубликованные данные при нарушении контракта журнала.</summary>
    [Theory]
    [InlineData("""{"startAt":0,"total":1,"isLast":true,"values":[]}""")]
    [InlineData("""{"startAt":0,"total":1,"isLast":false,"values":[]}""")]
    [InlineData("""{"startAt":0,"total":2,"isLast":true,"values":[{"id":"a","items":[]},{"id":"a","items":[]}]}""")]
    [InlineData("""{"startAt":1,"total":1,"isLast":true,"values":[]}""", 7)]
    [InlineData("""{"startAt":0,"total":1,"isLast":true,"values":[{"id":"a","created":"2026-03-02T00:00:00","items":[{"field":"status"}]}]}""")]
    [InlineData("""{"startAt":0,"total":1,"isLast":true,"values":[{"id":"a","created":"2020-01-01T00:00:00Z","items":[{"field":"status"}]}]}""")]
    public async Task RejectsIncompleteChangelog(string page, int requests = 4)
    {
        // Arrange
        using ImageClient transport = Transport(PROFILE, CARD, EMPTY, page, page, page, page);
        await using PageServices setup = new(transport: transport);
        Report saved = Seed(setup);
        SyncService sync = setup.Services.GetRequiredService<SyncService>();

        // Act
        Exception? error = await Record.ExceptionAsync(() => sync.TryWebhookAsync("101", _ct));

        // Assert
        Assert.IsType<InvalidDataException>(error);
        Assert.Equal(requests, transport.Paths.Count);
        Assert.Same(saved, setup.Reports.Saved);
        Assert.Null(setup.Reports.Batch);
    }

    /// <summary>Возвращает только подготовленные ответы без сети.</summary>
    private static ImageClient Transport(params string[] replies)
    {
        Queue<string> queue = new(replies);
        return new ImageClient
        {
            Reply = (request, _) => new HttpResponseMessage(HttpStatusCode.OK)
            {
                RequestMessage = request,
                Content = new StringContent(queue.Dequeue(), Encoding.UTF8, "application/json")
            }
        };
    }
}
