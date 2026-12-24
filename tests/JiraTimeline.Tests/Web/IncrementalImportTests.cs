using System.Net;
using System.Text;
using System.Text.Json;
using JiraTimeline.Application;
using JiraTimeline.Application.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace JiraTimeline.Tests.Web;

/// <summary>Проверяет обычное и принудительное обновление с настоящим клиентом и подставной Jira.</summary>
public class IncrementalImportTests
{
    private const string PROFILE = """{"accountId":"owner"}""";
    private const string PROJECTS = """{"startAt":0,"isLast":true,"total":0,"values":[]}""";
    private const string USERS = """[{"accountId":"owner","displayName":"Alex","accountType":"atlassian"}]""";
    private const string EMPTY = """{"issues":[],"isLast":true}""";
    private const string NO_LOGS = """{"values":[],"lastPage":true}""";
    private const string LOG = """
        {"id":"11","issueId":"1","started":"2026-03-05T07:00:00Z","timeSpentSeconds":120,
         "comment":"changed","author":{"accountId":"a","displayName":"Alex","accountType":"atlassian"}}
        """;
    private static readonly DateTimeOffset Now = new(2026, 3, 5, 9, 0, 0, TimeSpan.Zero);
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    /// <summary>Карточки без старых списаний, перенос, удаление и повторное открытие объединяются за один проход.</summary>
    [Fact]
    public async Task CombinesIssueAndWorklogChanges()
    {
        // Arrange
        const string page = """
            {"issues":[{"id":"1","key":"NEW-1","fields":{"summary":"New","project":{"key":"NEW"},
             "comment":{"startAt":0,"total":0,"comments":[]},
             "issuetype":{"name":"Task"},"status":{"name":"Done","statusCategory":{"key":"done"}},
             "created":"2026-03-01T10:00:00Z","resolutiondate":"2026-03-05T08:00:00Z"}},
             {"id":"2","key":"P-2","fields":{"summary":"Reopened","project":{"key":"P"},
             "comment":{"startAt":0,"total":0,"comments":[]},
             "issuetype":{"name":"Task"},"status":{"id":"8","name":"Active","statusCategory":{"key":"indeterminate"}},
             "created":"2026-03-01T10:00:00Z"}}],
             "nextPageToken":"a+b","isLast":false}
            """;
        const string updated = """{"values":[{"worklogId":11}],"lastPage":false,"until":1772701100000}""";
        const string more = """{"values":[{"worklogId":22}],"lastPage":true}""";
        Queue<string> replies = new([PROFILE, page, ImageClient.NO_CHANGES, ImageClient.NO_CHANGES,
            EMPTY, updated, more, more, "[" + LOG + "]"]);
        Task<string>? body = null;
        using ImageClient transport = Transport(replies, request =>
        {
            if (request.Method == HttpMethod.Post)
            {
                Assert.Equal("application/json", request.Content?.Headers.ContentType?.MediaType);
                body = request.Content!.ReadAsStringAsync(_ct);
            }
        });
        await using PageServices setup = new(transport: transport);
        TimeEntry original = new("11", Now, 600, "a", "Alex");
        Issue one = TaskRow("1", [original with { Id = "22" }, original with { Id = "44" }]);
        Seed(setup, [one, TaskRow("2", [original with { Id = "55" }]), TaskRow("3", [original]), TaskRow("4", [])]);
        SyncService sync = setup.Services.GetRequiredService<SyncService>();

        // Act
        await sync.RunAsync(_ct);

        // Assert
        Assert.Empty(replies);
        Assert.Equal("/rest/api/3/myself", transport.Paths[0]);
        Assert.Contains("updated >= \"-65m\"", Uri.UnescapeDataString(transport.Paths[1]));
        Assert.DoesNotContain("worklog", transport.Paths[1]);
        Assert.EndsWith("issue/1/changelog?startAt=0&maxResults=100", transport.Paths[2]);
        Assert.EndsWith("issue/2/changelog?startAt=0&maxResults=100", transport.Paths[3]);
        Assert.EndsWith("nextPageToken=a%2Bb", transport.Paths[4]);
        Assert.EndsWith("worklog/updated?since=" + Now.AddMinutes(-65).ToUnixTimeMilliseconds(), transport.Paths[5]);
        Assert.EndsWith("worklog/updated?since=1772701100000", transport.Paths[6]);
        Assert.Contains("worklog/deleted?since=", transport.Paths[7]);
        Assert.EndsWith("worklog/list", transport.Paths[8]);
        Assert.NotNull(body);
        Assert.Equal("""{"ids":[11]}""", await body);
        ImportBatch batch = Assert.IsType<ImportBatch>(setup.Reports.Batch);
        Assert.NotNull(batch.Originals);
        Assert.Equal(["P-1", "P-2", "P-3"], batch.Originals.Select(issue => issue.Key));
        Assert.Null(batch.Report.Projects);
        Assert.Equal(["NEW-1", "P-2", "P-3"], batch.Report.Issues.Select(issue => issue.Key));
        Issue reopened = batch.Report.Issues[1];
        Assert.Null(reopened.Resolved);
        Assert.Equal("8", reopened.StatusId);
        Assert.Equal("55", Assert.Single(reopened.Entries).Id);
        Assert.Empty(batch.Report.Issues[2].Entries);
        Assert.Equal(["11", "44"], batch.Report.Issues[0].Entries.Select(entry => entry.Id).Order());
        Assert.Null(batch.Report.Issues[0].Entries.Single(entry => entry.Id == "11").Comment);
        Assert.Equal("changed", batch.Report.Issues[0].Entries.Single(entry => entry.Id == "11").Note?.Body?.Text);
        Assert.Equal(0, setup.Details.Writes);
        Assert.Equal(Now, batch.Checkpoint?.Started);
        Assert.Equal(Now.AddHours(-1), batch.ExpectedStart);
    }

    /// <summary>Выбирает режим по возрасту полной сверки и справочников независимо от последней проверки.</summary>
    [Theory]
    [InlineData(23, false, false, false)]
    [InlineData(24, false, true, false)]
    [InlineData(167, false, true, false)]
    [InlineData(168, false, true, true)]
    [InlineData(1, true, true, true)]
    public async Task RespectsRefreshIntervals(int hours, bool force, bool catalogs, bool full)
    {
        // Arrange
        Queue<string> replies = new([PROFILE]);
        if (catalogs)
        {
            replies.Enqueue(PROJECTS);
            replies.Enqueue(USERS);
            replies.Enqueue("[]");
        }

        replies.Enqueue(EMPTY);
        if (!full)
        {
            replies.Enqueue(NO_LOGS);
            replies.Enqueue(NO_LOGS);
        }

        await using PageServices setup = new(transport: Transport(replies));
        Seed(setup, [], hours);
        setup.Queue.Start(full: force);
        SyncService sync = setup.Services.GetRequiredService<SyncService>();

        // Act
        await sync.RunAsync(_ct);

        // Assert
        Assert.Empty(replies);
        ImportBatch batch = Assert.IsType<ImportBatch>(setup.Reports.Batch);
        Assert.Equal(full, batch.Originals is null);
        Assert.Equal(full, setup.Queue.Current().Full);
        Assert.Equal(!full, setup.Queue.Current().Incremental);
        Assert.Equal(catalogs, batch.Report.Projects is not null);
        Assert.Equal(catalogs, setup.Transport.Paths.Any(path => path.Contains("users/search")));
        Assert.Equal(full, batch.Checkpoint?.Full == Now);
        Assert.Equal(catalogs, batch.Checkpoint?.Directory == Now);
        Assert.Equal(Now, setup.Queue.Current().CheckedAt);
    }

    /// <summary>Для новой открытой задачи загружается также история до контрольной даты.</summary>
    [Fact]
    public async Task FetchesAllWorklogsAndStatusHistoryForNewIssue()
    {
        // Arrange
        const string page = """
            {"issues":[{"id":"1","key":"P-1","fields":{"summary":"New","project":{"key":"P"},
             "issuetype":{"name":"Task"},"status":{"name":"Open","id":"7","statusCategory":{"key":"new"}},
             "comment":{"startAt":0,"total":0,"comments":[]},
             "attachment":[{"id":"42","filename":"x.zip","size":55,"created":"2026-03-01T10:00:00Z"}],
             "created":"2026-03-01T10:00:00Z"}}],"isLast":true}
            """;
        string entries = """{"startAt":0,"total":1,"worklogs":[""" + LOG + "]}";
        const string history = """
            {"startAt":0,"total":1,"isLast":true,"values":[
             {"id":"h","created":"2026-03-02T10:00:00+02:00","items":[
              {"fieldId":"status","from":"5","fromString":"Old","to":"7","toString":"Open"}]}]}
            """;
        const string statuses = """[{"id":"7","name":"Open","statusCategory":{"colorName":"blue-gray"}}]""";
        await using PageServices setup = new(transport: Transport(new([PROFILE, page, history, statuses, NO_LOGS, NO_LOGS, entries])));
        Seed(setup, []);

        // Act
        await setup.Services.GetRequiredService<SyncService>().RunAsync(_ct);

        // Assert
        Assert.EndsWith("issue/1/worklog?startAt=0&maxResults=100", setup.Transport.Paths.Last());
        Issue issue = Assert.Single(setup.Reports.Saved!.Issues);
        Assert.Equal("42", Assert.Single(issue.Content!.Attachments).Id);
        StatusChange change = Assert.Single(issue.History!.Changes);
        Assert.Equal(new StatusValue("5", "Old", null), change.From);
        Assert.Equal(new StatusValue("7", "Open", "blue-gray"), change.To);
        Assert.Equal(TimeSpan.Zero, change.At.Offset);
        Assert.Null(issue.Resolved);
        Assert.Equal("7", issue.StatusId);
        Assert.Equal("1", issue.JiraId);
        Assert.Equal("11", Assert.Single(issue.Entries).Id);
        Assert.Equal("atlassian", Assert.Single(setup.Reports.Users).AccountType);
    }

    /// <summary>Повторные данные из перекрытия не вытесняют предыдущую версию.</summary>
    [Fact]
    public async Task IgnoresRepeatedWorklogsFromOverlap()
    {
        // Arrange
        const string updates = """{"lastPage":true,"values":[{"worklogId":11}]}""";
        await using PageServices setup = new(transport: Transport(new([PROFILE, EMPTY, updates, NO_LOGS, "[" + LOG + "]"])));
        JiraBody body = new(JsonSerializer.SerializeToElement("changed"), "changed");
        TimeEntry prior = new("11", Now.AddHours(-2), 120, "a", "Alex")
        {
            Note = new JiraNote(body, null, null, null, null, null)
        };
        Seed(setup, [TaskRow("1", [prior])]);

        // Act
        await setup.Services.GetRequiredService<SyncService>().RunAsync(_ct);

        // Assert
        Assert.Empty(setup.Reports.Batch!.Originals!);
        Assert.Empty(setup.Reports.Saved!.Issues);
    }

    /// <summary>Ошибка изменённого списания сохраняет ID задачи без раскрытия комментария.</summary>
    [Fact]
    public async Task IdentifiesInvalidWorklogInChanges()
    {
        // Arrange
        const string changed = """{"values":[{"worklogId":11}],"lastPage":true}""";
        string page = "[" + LOG.Replace("120", "0") + "]";
        await using PageServices setup = new(transport: Transport(new([PROFILE, EMPTY, changed, NO_LOGS, page])));
        Seed(setup, []);
        ImportBatch? original = setup.Reports.Batch;

        // Act
        InvalidDataException failure = await Assert.ThrowsAsync<InvalidDataException>(
            () => setup.Services.GetRequiredService<SyncService>().RunAsync(_ct));

        // Assert
        Assert.True(setup.Queue.Current().Incremental);
        Assert.Equal("ID 1", SyncFailure.Issue(failure));
        Assert.Equal("Некорректная длительность списания.", SyncFailure.Reason(failure));
        Assert.Same(original, setup.Reports.Batch);
    }

    /// <summary>Неполный ответ или зацикливание пагинации оставляют прежнюю границу синхронизации.</summary>
    [Theory]
    [InlineData("""{"values":[],"lastPage":false,"until":1}""")]
    [InlineData("""{"values":[{"worklogId":11}],"lastPage":true}""")]
    public async Task RejectsIncompleteFeed(string updates)
    {
        // Arrange
        await using PageServices setup = new(transport: Transport(new([PROFILE, EMPTY, updates, NO_LOGS, "[]"])));
        Seed(setup, []);
        ImportBatch? original = setup.Reports.Batch;

        // Act
        Exception? error = await Record.ExceptionAsync(() => setup.Services.GetRequiredService<SyncService>().RunAsync(_ct));

        // Assert
        Assert.IsType<InvalidDataException>(error);
        Assert.Same(original, setup.Reports.Batch);
        Assert.Null(setup.Queue.Current().CheckedAt);
    }

    /// <summary>Свыше тысячи ID разбиваются на порции, списания без доступной карточки не создают задачу.</summary>
    [Fact]
    public async Task SplitsBulkRequestsAtJiraLimit()
    {
        // Arrange
        int[] ids = Enumerable.Range(1, 1001).ToArray();
        string feed = JsonSerializer.Serialize(new
        {
            lastPage = true,
            values = ids.Select(id => new { worklogId = id })
        });
        string[] logs = ids.Select(id => LOG.Replace("\"id\":\"11\"", $"\"id\":\"{id}\"")).ToArray();
        Queue<string> replies = new([PROFILE, EMPTY, feed, NO_LOGS,
            "[" + string.Join(",", logs.Take(1000)) + "]", "[" + logs[^1] + "]"]);
        List<Task<string>> requests = [];
        await using PageServices setup = new(transport: Transport(replies, request =>
        {
            if (request.Content is not null)
            {
                requests.Add(request.Content.ReadAsStringAsync(_ct));
            }
        }));
        Seed(setup, []);

        // Act
        await setup.Services.GetRequiredService<SyncService>().RunAsync(_ct);
        string[] bodies = await Task.WhenAll(requests);

        // Assert
        Assert.Equal(2, bodies.Length);
        Assert.Equal(JsonSerializer.Serialize(new { ids = ids.Take(1000) }), bodies[0]);
        Assert.Equal("""{"ids":[1001]}""", bodies[1]);
        Assert.Empty(setup.Reports.Saved!.Issues);
        Assert.Empty(setup.Reports.Users);
        Assert.Empty(replies);
    }

    /// <summary>Отмена чтения изменений сохраняет исходную точку и не запускает публикацию.</summary>
    [Fact]
    public async Task CancellationPreservesCheckpoint()
    {
        // Arrange
        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(_ct);
        await using PageServices setup = new(transport: Transport(new([PROFILE, EMPTY, NO_LOGS]), request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/updated", StringComparison.Ordinal))
            {
                stop.Cancel();
            }
        }));
        Seed(setup, []);
        ImportBatch? original = setup.Reports.Batch;

        // Act
        Exception? error = await Record.ExceptionAsync(() =>
            setup.Services.GetRequiredService<SyncService>().RunAsync(stop.Token));

        // Assert
        Assert.IsAssignableFrom<OperationCanceledException>(error);
        Assert.Same(original, setup.Reports.Batch);
        Assert.Null(setup.Queue.Current().CheckedAt);
    }

    /// <summary>Палитра используется между заданиями одного сайта до следующей загрузки справочников.</summary>
    [Fact]
    public async Task CachesColorsUntilDirectoryRefresh()
    {
        // Arrange
        const string page = """
            {"issues":[{"id":"1","key":"P-1","fields":{"summary":"New","project":{"key":"P"},
             "issuetype":{"name":"Task"},"priority":{"id":"3","name":"High"},
             "comment":{"startAt":0,"total":0,"comments":[]},
             "status":{"name":"Done","statusCategory":{"key":"done"}},
             "created":"2026-03-01T10:00:00Z","resolutiondate":"2026-03-05T08:00:00Z"}}],"isLast":true}
            """;
        const string colors = """{"startAt":0,"isLast":true,"values":[{"id":"3","statusColor":"#abcdef"}]}""";
        Queue<string> replies = new([PROFILE, page, colors, ImageClient.NO_CHANGES, NO_LOGS, NO_LOGS,
            PROFILE, page, ImageClient.NO_CHANGES, NO_LOGS, NO_LOGS,
            PROFILE, PROJECTS, page, colors, ImageClient.NO_CHANGES, NO_LOGS, NO_LOGS]);
        await using PageServices setup = new(transport: Transport(replies));
        setup.Clock.Now = Now;
        using IServiceScope second = setup.Services.CreateScope();
        IJiraSource source = setup.Services.GetRequiredService<IJiraSource>();
        IJiraSource another = second.ServiceProvider.GetRequiredService<IJiraSource>();

        // Act
        JiraChanges first = await source.ChangesAsync(Now.AddHours(-1), _ct);
        JiraChanges cached = await another.ChangesAsync(Now.AddHours(-1), _ct);
        await another.ReadProjectsAsync(_ct);
        JiraChanges refreshed = await another.ChangesAsync(Now.AddHours(-1), _ct);

        // Assert
        Assert.Equal("#abcdef", Assert.Single(first.Issues).PriorityColor);
        Assert.Equal("#abcdef", Assert.Single(cached.Issues).PriorityColor);
        Assert.Equal("#abcdef", Assert.Single(refreshed.Issues).PriorityColor);
        Assert.Empty(replies);
        Assert.Equal(2, setup.Transport.Paths.Count(path => path.Contains("priority/search")));
    }

    /// <summary>Создаёт строку старого отчёта с постоянным ID.</summary>
    private static Issue TaskRow(string id, TimeEntry[] entries)
    {
        return new Issue("P-" + id, "Original", "P", "Task", "Done", "Low", "", "Nobody",
            Now.AddDays(-1), Now, false, entries) { JiraId = id };
    }

    /// <summary>Устанавливает предыдущий успешный проход за час до текущего.</summary>
    private static void Seed(PageServices setup, Issue[] issues, int hours = 2)
    {
        setup.Clock.Now = Now;
        Report saved = new("https://example.atlassian.net", Now.AddHours(-1), issues, []);
        setup.Reports.Saved = saved;
        setup.Reports.Batch = new ImportBatch(saved, [],
            new SyncCheckpoint(Now.AddHours(-1), Now.AddHours(-hours), Now.AddHours(-hours)));
    }

    /// <summary>Отвечает строго по порядку, без соединения с Jira.</summary>
    private static ImageClient Transport(Queue<string> replies, Action<HttpRequestMessage>? inspect = null)
    {
        return new ImageClient
        {
            Reply = (request, _) =>
            {
                inspect?.Invoke(request);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = request,
                    Content = new StringContent(replies.Dequeue(), Encoding.UTF8, "application/json")
                };
            }
        };
    }
}
