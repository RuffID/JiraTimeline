using System.Net;
using System.Text;
using System.Text.Json;
using HttpClientLibrary.Abstractions;
using HttpClientLibrary.Exceptions;
using JiraTimeline.Application;
using JiraTimeline.Application.Models;
using JiraTimeline.Infrastructure.Jira;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace JiraTimeline.Tests.Web;

/// <summary>Проверяет восстановление постраничного импорта на ответах подставной Jira.</summary>
public class PaginationRecoveryTests
{
    private const string PROFILE = """{"accountId":"owner"}""";
    private const string EMPTY = """{"startAt":0,"total":0,"worklogs":[]}""";
    private const string SHIFT = """{"startAt":1,"total":3,"private":"secret"}""";
    private const string NO_LOGS = """{"values":[],"lastPage":true}""";
    private const string LOG = """
        {"id":"11","started":"2026-03-05T07:00:00Z","timeSpentSeconds":120,
         "author":{"accountId":"a","displayName":"Alex"}}
        """;
    private const string CARD = """
        {"id":"101","key":"P-1","fields":{"summary":"Original","project":{"key":"P"},
         "issuetype":{"name":"Task"},"status":{"name":"Open","statusCategory":{"key":"new"}},
         "created":"2026-03-01T10:00:00Z",
         "worklog":{"startAt":0,"total":0,"worklogs":[]},
         "comment":{"startAt":0,"total":0,"comments":[]}}}
        """;
    private static readonly string Other = CARD.Replace("101", "102").Replace("P-1", "P-2");
    private static readonly string Fresh = CARD.Replace("Original", "Fresh").Replace("P-1", "P-9");
    private static readonly string Logs = """{"startAt":0,"total":1,"worklogs":[""" + LOG + "]}";
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    /// <summary>Пока обсуждение меняется, проходит следующую страницу поиска и затем запрашивает актуальную карточку.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DefersUnstableIssueUntilSearchEnds(bool full)
    {
        // Arrange
        const string comments = """
            {"startAt":0,"total":2,"comments":[{"id":"21","created":"2026-03-01T10:00:00Z","body":"old"}]}
            """;
        const string empty = """{"startAt":0,"total":0,"comments":[]}""";
        string first = CARD.Replace(empty, comments).Replace(EMPTY, Logs);
        string current = Fresh.Replace(empty, comments.Replace("old", "new").Replace("\"total\":2", "\"total\":1"));
        Queue<string> replies = new([PROFILE]);
        if (full)
        {
            replies.Enqueue(ImageClient.NO_CHANGES);
            replies.Enqueue("""[{"accountId":"owner","displayName":"Alex"}]""");
            replies.Enqueue("[]");
        }

        replies.Enqueue($$"""{"issues":[{{first}}],"nextPageToken":"next","isLast":false}""");
        for (int i = 0; i < 4; i++)
        {
            replies.Enqueue(SHIFT);
        }

        replies.Enqueue($$"""{"issues":[{{Other}}],"isLast":true}""");
        replies.Enqueue(ImageClient.NO_CHANGES);
        replies.Enqueue(current);
        if (full)
        {
            replies.Enqueue(Logs);
        }

        replies.Enqueue(ImageClient.NO_CHANGES);
        await using PageServices setup = new(transport: Transport(replies));
        if (!full)
        {
            Seed(setup);
            replies.Enqueue(NO_LOGS);
            replies.Enqueue(NO_LOGS);
            replies.Enqueue(EMPTY);
            replies.Enqueue(Logs);
        }

        // Act
        await setup.Services.GetRequiredService<SyncService>().RunAsync(_ct);

        // Assert
        Assert.Empty(replies);
        List<string> paths = setup.Transport.Paths;
        int next = paths.FindIndex(path => path.EndsWith("nextPageToken=next", StringComparison.Ordinal));
        Assert.True(next >= 4);
        Assert.Contains("issue/101/comment?startAt=1", paths[next - 4]);
        Assert.All(paths.GetRange(next - 3, 3), path => Assert.Contains("issue/101/comment?startAt=0", path));
        Assert.Contains("issue/102/changelog", paths[next + 1]);
        Assert.Contains("issue/101?fields=", paths[next + 2]);
        ImportBatch batch = Assert.IsType<ImportBatch>(setup.Reports.Batch);
        Assert.Equal(["P-2", "P-9"], batch.Report.Issues.Select(issue => issue.Key));
        Issue restored = batch.Report.Issues.Last();
        Assert.Equal("Fresh", restored.Summary);
        Assert.Equal("new", Assert.Single(restored.Content!.Comments).Note.Body?.Text);
        Assert.Equal("11", Assert.Single(restored.Entries).Id);
        Assert.NotNull(setup.Queue.Current().CheckedAt);
    }

    /// <summary>Сдвиг списаний новой задачи при частичной синхронизации не блокирует следующую задачу.</summary>
    [Fact]
    public async Task DefersNewIssueWhenLoadingHistoricalWorklogs()
    {
        // Arrange
        string search = $$"""{"issues":[{{CARD}},{{Other}}],"isLast":true}""";
        Queue<string> replies = new([PROFILE, search, ImageClient.NO_CHANGES, ImageClient.NO_CHANGES,
            NO_LOGS, NO_LOGS, SHIFT, SHIFT, SHIFT, SHIFT, EMPTY, Fresh, Logs, ImageClient.NO_CHANGES]);
        await using PageServices setup = new(transport: Transport(replies));
        Seed(setup);

        // Act
        await setup.Services.GetRequiredService<SyncService>().RunAsync(_ct);

        // Assert
        Assert.Empty(replies);
        Assert.Contains("issue/102/worklog", setup.Transport.Paths[10]);
        Assert.Contains("issue/101?fields=", setup.Transport.Paths[11]);
        Assert.Equal(["P-2", "P-9"], setup.Reports.Saved!.Issues.Select(issue => issue.Key));
        Assert.Equal("11", Assert.Single(setup.Reports.Saved.Issues.Last().Entries).Id);
    }

    /// <summary>После сдвига списаний и журнала теряются только данные незавершённых попыток.</summary>
    [Fact]
    public async Task RestartsWorklogsAndHistoryAndLogsOnlyPageMetadata()
    {
        // Arrange
        string first = Logs.Replace("\"total\":1", "\"total\":2").Replace("120", "600");
        const string history = """{"startAt":0,"total":2,"isLast":false,"values":[{"id":"1","items":[]}]}""";
        const string last = """{"startAt":0,"total":1,"isLast":true,"values":[{"id":"1","items":[]}]}""";
        Queue<string> replies = new([PROFILE, CARD, first, SHIFT, Logs, history, SHIFT, last]);
        await using PageServices setup = new(transport: Transport(replies));
        RecordedLogs<JiraReader> logs = new();
        JiraReader source = new(setup.Services.GetRequiredService<IHttpApiClient>(),
            setup.Services.GetRequiredService<IOptions<JiraOptions>>(), logger: logs);

        // Act
        Issue issue = await source.ReadIssueAsync("P-1", "101", _ct);

        // Assert
        Assert.Empty(replies);
        Assert.Equal(120, Assert.Single(issue.Entries).Seconds);
        Assert.Equal(setup.Transport.Paths[2], setup.Transport.Paths[4]);
        Assert.Equal(setup.Transport.Paths[5], setup.Transport.Paths[7]);
        Assert.Equal(2, logs.Entries.Count);
        Assert.All(logs.Entries, entry =>
        {
            Assert.Equal(LogLevel.Warning, entry.Level);
            Assert.Contains("ID 101", entry.Text);
            Assert.Contains("startAt ожидалось 1, получено 1", entry.Text);
            Assert.Contains("total ожидалось 2, получено 3", entry.Text);
            Assert.DoesNotContain("secret", entry.Text);
        });
    }

    /// <summary>Если журнал уже отражает новый статус, повторно запрашивает также поля карточки.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RechecksStatusAgainstFreshHeader(bool matches)
    {
        // Arrange
        string original = CARD.Replace("\"name\":\"Open\"", "\"name\":\"Open\",\"id\":\"7\"");
        string current = original;
        if (matches)
        {
            current = original.Replace("\"id\":\"7\"", "\"id\":\"8\"");
        }

        const string history = """
            {"startAt":0,"total":1,"isLast":true,"values":[{"id":"h","created":"2026-03-02T00:00:00Z",
             "items":[{"fieldId":"status","to":"8","toString":"Open"}]}]}
            """;
        Queue<string> replies = new([$$"""{"issues":[{{original}}],"isLast":true}""",
            history, "[]", current, EMPTY, history]);
        await using PageServices setup = new(transport: Transport(replies));
        IJiraSource source = setup.Services.GetRequiredService<IJiraSource>();

        // Act
        List<Issue> issues = [];
        Exception? error = await Record.ExceptionAsync(async () =>
        {
            await foreach (Issue issue in source.ReadAsync(_ct))
            {
                issues.Add(issue);
            }
        });

        // Assert
        Assert.Empty(replies);
        Assert.Contains("issue/101?fields=", setup.Transport.Paths[3]);
        if (matches)
        {
            Assert.Null(error);
            Assert.Equal("8", Assert.Single(issues).StatusId);
        }
        else
        {
            Assert.IsType<InvalidDataException>(error);
            Assert.Empty(issues);
        }
    }

    /// <summary>Проверяет уникальность записей между разными задачами после переноса проверок на конец чтения.</summary>
    [Theory]
    [InlineData("worklog")]
    [InlineData("comment")]
    [InlineData("attachment")]
    public async Task RejectsSharedIdsAcrossIssues(string resource)
    {
        // Arrange
        string first = resource switch
        {
            "worklog" => CARD.Replace(EMPTY, Logs),
            "comment" => CARD.Replace("\"total\":0,\"comments\":[]",
                """ "total":1,"comments":[{"id":"21","created":"2026-03-01T10:00:00Z"}]"""),
            "attachment" => CARD.Replace("\"fields\":{",
                """ "fields":{"attachment":[{"id":"31","filename":"x","size":1,"created":"2026-03-01T10:00:00Z"}],"""),
            _ => throw new ArgumentOutOfRangeException(nameof(resource))
        };
        string second = first.Replace("101", "102").Replace("P-1", "P-2");
        Queue<string> replies = new([$$"""{"issues":[{{first}},{{second}}],"isLast":true}""",
            ImageClient.NO_CHANGES, ImageClient.NO_CHANGES]);
        await using PageServices setup = new(transport: Transport(replies));
        IJiraSource source = setup.Services.GetRequiredService<IJiraSource>();

        // Act
        Exception? error = await Record.ExceptionAsync(() => source.ReadAsync(_ct).ToListAsync(_ct).AsTask());

        // Assert
        Assert.Empty(replies);
        Assert.Equal("P-2", SyncFailure.Issue(Assert.IsType<InvalidDataException>(error)));
        Assert.Equal(3, setup.Transport.Paths.Count);
    }

    /// <summary>При сдвиге справочников отбрасывает прежние страницы и начинает с нулевого смещения.</summary>
    [Fact]
    public async Task RestartsCatalogsIndependently()
    {
        // Arrange
        const string projects = """{"startAt":0,"total":2,"isLast":false,"values":[{"id":"1","key":"P","name":"Old"}]}""";
        const string priorities = """{"startAt":0,"isLast":false,"values":[{"id":"7","statusColor":"#abcdef"}]}""";
        Queue<string> replies = new([PROFILE, projects, SHIFT, projects.Replace("Old", "New")
            .Replace("false", "true").Replace("\"total\":2", "\"total\":1"), priorities,
            """{"startAt":0}""", priorities.Replace("false", "true").Replace("#abcdef", "#123456")]);
        await using PageServices setup = new(transport: Transport(replies));
        IJiraSource source = setup.Services.GetRequiredService<IJiraSource>();
        PriorityPalette palette = new(setup.Services.GetRequiredService<IHttpApiClient>());
        JsonElement fields = JsonSerializer.SerializeToElement(new { priority = new { id = "7" } });

        // Act
        IReadOnlyList<JiraProject> directory = await source.ReadProjectsAsync(_ct);
        string? color = await palette.FindAsync(fields, _ct);

        // Assert
        Assert.Empty(replies);
        Assert.Equal("New", Assert.Single(directory).Name);
        Assert.Equal("#123456", color);
        Assert.Equal(setup.Transport.Paths[1], setup.Transport.Paths[3]);
        Assert.Equal(setup.Transport.Paths[4], setup.Transport.Paths[6]);
    }

    /// <summary>Отмена или отказ Jira во время повтора немедленно завершают чтение.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StopsOnCancellationOrHttpFailure(bool cancel)
    {
        // Arrange
        using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(_ct);
        int requests = 0;
        ImageClient transport = new()
        {
            Reply = (request, token) =>
            {
                if (++requests == 1)
                {
                    return Json(request, SHIFT);
                }

                if (cancel)
                {
                    cancellation.Cancel();
                    token.ThrowIfCancellationRequested();
                }

                return new HttpResponseMessage(HttpStatusCode.Forbidden) { RequestMessage = request };
            }
        };
        await using PageServices setup = new(transport: transport);
        IJiraSource source = setup.Services.GetRequiredService<IJiraSource>();

        // Act
        Exception? error = await Record.ExceptionAsync(() => source.EntriesAsync("101", cancellation.Token));

        // Assert
        if (cancel)
        {
            Assert.IsAssignableFrom<OperationCanceledException>(error);
        }
        else
        {
            Assert.Equal(HttpStatusCode.Forbidden, Assert.IsType<HttpRequestFailedException>(error).StatusCode);
        }

        Assert.Equal(2, requests);
        Assert.Null(setup.Reports.Batch);
    }

    /// <summary>Задаёт успешную точку частичного импорта без известных задач.</summary>
    private static void Seed(PageServices setup)
    {
        DateTimeOffset previous = setup.Clock.GetUtcNow().AddHours(-1);
        Report saved = new("https://example.atlassian.net", previous, [], []);
        setup.Reports.Saved = saved;
        setup.Reports.Batch = new ImportBatch(saved, [], new SyncCheckpoint(previous, previous, previous));
    }

    /// <summary>Возвращает только ожидаемые ответы в заданном порядке.</summary>
    private static ImageClient Transport(Queue<string> replies)
    {
        return new ImageClient { Reply = (request, _) => Json(request, replies.Dequeue()) };
    }

    /// <summary>Создаёт ответ без сетевого подключения.</summary>
    private static HttpResponseMessage Json(HttpRequestMessage request, string body)
    {
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            RequestMessage = request,
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
    }
}
