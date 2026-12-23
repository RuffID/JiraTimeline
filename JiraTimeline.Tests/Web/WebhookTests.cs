using System.Net;
using System.Security.Cryptography;
using System.Text;
using JiraTimeline.Application;
using JiraTimeline.Application.Models;
using JiraTimeline.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace JiraTimeline.Tests.Web;

/// <summary>Проверяет исходные байты, отказы и обработку очереди через изолированный транспорт.</summary>
public class WebhookTests
{
    private const string SECRET = "synthetic-secret";
    private const string BODY = """{"webhookEvent":"jira:issue_updated","issue":{"id":"101","summary":"скрыто"}}""";
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly RecordedLogs<JiraWebhook> _events = new();

    /// <summary>Подпись проверяется по секрету из секции Jira независимо от токена REST.</summary>
    [Fact]
    public async Task UsesWebhookSecretFromJiraOptions()
    {
        // Arrange
        await using PageServices setup = new();
        JiraWebhook handler = setup.Services.GetRequiredService<JiraWebhook>();
        Inbox inbox = new();
        HttpRequest request = new DefaultHttpContext().Request;
        request.Headers["X-Hub-Signature"] = Sign(BODY);
        request.Headers["X-Atlassian-Webhook-Identifier"] = "configured";
        request.Body = new MemoryStream(Encoding.UTF8.GetBytes(BODY));

        // Act
        IResult result = await handler.ReceiveAsync(request, inbox, NullLogger<JiraWebhook>.Instance, _ct);

        // Assert
        Assert.Equal(204, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        Assert.Equal("101", inbox.Pending?.IssueId);
    }

    /// <summary>Все восемь событий попадают в журнал без содержимого задачи и заголовков доставки.</summary>
    [Theory]
    [InlineData("jira:issue_created")]
    [InlineData("jira:issue_updated")]
    [InlineData("comment_created")]
    [InlineData("comment_updated")]
    [InlineData("comment_deleted")]
    [InlineData("worklog_created")]
    [InlineData("worklog_updated")]
    [InlineData("worklog_deleted")]
    public async Task AcceptsSignedBytes(string name)
    {
        // Arrange
        Inbox inbox = new();
        string body = BODY.Replace("jira:issue_updated", name);
        string expected = $"Получен вебхук Jira: {name}, задача ABC-123";
        if (name.StartsWith("worklog_", StringComparison.Ordinal))
        {
            body = body.Replace("\"issue\":{\"id\":\"101\"", "\"worklog\":{\"id\":44,\"issueId\":101");
            expected = $"Получен вебхук Jira: {name}, ID задачи 101";
        }
        else
        {
            body = body.Replace("\"summary\"", "\"key\":\"ABC-123\",\"summary\"");
        }

        // Act
        int? status = await ReceiveAsync(inbox, body, Sign(body));

        // Assert
        Assert.Equal(204, status);
        Assert.Equal("101", inbox.Pending?.IssueId);
        Assert.Equal(64, Assert.Single(inbox.Pending!.Deliveries).Length);
        Assert.Equal((LogLevel.Information, expected), Assert.Single(_events.Entries));
    }

    /// <summary>При отсутствии корректного ключа в журнал попадает только числовой ID задачи.</summary>
    [Theory]
    [InlineData("{}")]
    [InlineData("""{"id":"101","key":"ABC-123\nскрыто"}""")]
    [InlineData("""{"id":"999","key":"OTHER-1"}""")]
    [InlineData("""{"id":"101","key":"ABC-123"}""", "задача ABC-123")]
    public async Task LogsWorklogWithMatchingIssueOnly(string issue, string label = "ID задачи 101")
    {
        // Arrange
        Inbox inbox = new();
        string body = $$$"""{"webhookEvent":"worklog_created","issue":{{{issue}}},"worklog":{"issueId":101}}""";

        // Act
        int? status = await ReceiveAsync(inbox, body, Sign(body));

        // Assert
        Assert.Equal(204, status);
        Assert.Equal("101", inbox.Pending?.IssueId);
        Assert.Equal((LogLevel.Information, $"Получен вебхук Jira: worklog_created, {label}"), Assert.Single(_events.Entries));
    }

    /// <summary>Неподписанные, подменённые и посторонние события не дают задания на чтение.</summary>
    [Fact]
    public async Task RejectsInvalidDeliveryBeforeWriting()
    {
        // Arrange
        Inbox inbox = new();
        string signature = Sign(BODY);

        // Act / Assert
        Assert.Equal(404, await ReceiveAsync(inbox, BODY, signature, secret: ""));
        Assert.Equal(401, await ReceiveAsync(inbox, BODY, ""));
        Assert.Equal(401, await ReceiveAsync(inbox, BODY, signature.Replace("sha256", "sha512")));
        Assert.Equal(401, await ReceiveAsync(inbox, BODY + " ", signature));
        Assert.Equal(401, await ReceiveAsync(inbox, BODY, signature, secret: "other"));
        // Контрольный пример Atlassian проходит проверку байтов и отклоняется как не-JSON.
        Assert.Equal(400, await ReceiveAsync(inbox, "Hello World!",
            "sha256=a4771c39fbe90f317c7824e83ddef3caae9cb3d976c214ace1f2937e133263c9",
            secret: "It's a Secret to Everybody"));
        Assert.Equal(413, await ReceiveAsync(inbox, new string('x', 4 * 1024 * 1024 + 1), signature));
        Assert.Equal(400, await ReceiveAsync(inbox, BODY, signature, delivery: ""));
        foreach (string bad in new[] { "{", "[]", BODY.Replace("updated", "deleted"), BODY.Replace("101", "../1") })
        {
            Assert.Equal(400, await ReceiveAsync(inbox, bad, Sign(bad)));
        }

        Assert.Null(inbox.Pending);
        Assert.Empty(_events.Entries);
        inbox.Fail = true;
        Assert.Equal(503, await ReceiveAsync(inbox, BODY, signature));
        Assert.Null(inbox.Pending);
        Assert.Equal((LogLevel.Error, "Не удалось сохранить событие Jira. Тип ошибки IOException"), Assert.Single(_events.Entries));
    }

    /// <summary>Ошибка данных после чтения ключа указывает задачу и причину повтора без приватных полей.</summary>
    [Fact]
    public async Task LogsIssueKeyAndReasonBeforeRetry()
    {
        // Arrange
        Inbox inbox = new();
        await inbox.AcceptAsync("delivery", "101", _ct);
        Queue<string> replies = new([
            """{"accountId":"owner"}""",
            """{"id":"101","key":"ABC-42","fields":{"summary":"secret"}}""",
            """{"startAt":0,"total":1,"worklogs":[]}"""
        ]);
        ImageClient transport = new()
        {
            Reply = (request, _) => new HttpResponseMessage(HttpStatusCode.OK)
            {
                RequestMessage = request,
                Content = new StringContent(replies.Dequeue(), Encoding.UTF8, "application/json")
            }
        };
        await using PageServices setup = new(transport: transport, inbox: inbox);
        RecordedLogs<WebhookWorker> logs = new();
        using WebhookWorker worker = new(setup.Services.GetRequiredService<IServiceScopeFactory>(), setup.Clock, logs);

        // Act
        bool processed = await worker.ProcessAsync(_ct);

        // Assert
        Assert.True(processed);
        Assert.NotNull(inbox.Pending);
        Assert.Null(setup.Reports.Batch);
        Assert.Equal((LogLevel.Warning,
            "Повтор вебхука Jira через 10 с. Задача ABC-42. InvalidDataException: Неполная страница списаний."),
            Assert.Single(logs.Entries));
    }

    /// <summary>Занятость и отказ Jira сохраняют доставку. Повтор добавляет задачу только из ответа Jira.</summary>
    [Fact]
    public async Task WaitsForSyncAndRetriesFailedRead()
    {
        // Arrange
        Inbox inbox = new();
        await inbox.AcceptAsync("delivery", "101", _ct);
        Queue<string> replies = new([
            """{"accountId":"owner"}""",
            """{"accountId":"owner"}""",
            """
            {"id":"101","key":"P-2","fields":{"summary":"Allowed","project":{"key":"P"},
            "comment":{"startAt":0,"total":0,"comments":[]},"description":null,
            "issuetype":{"name":"Task","id":"7"},"status":{"name":"Active","statusCategory":{"key":"new"}},
            "priority":{"name":"High"},"assignee":null,"created":"2026-03-01T10:00:00Z","resolutiondate":null}}
            """,
            """{"startAt":0,"total":0,"worklogs":[]}""",
            ImageClient.NO_CHANGES
        ]);
        int call = 0;
        using ImageClient transport = new()
        {
            Reply = (request, _) => new HttpResponseMessage(++call == 2 ? HttpStatusCode.Forbidden : HttpStatusCode.OK)
            {
                RequestMessage = request,
                Content = new StringContent(call == 2 ? "{}" : replies.Dequeue(), Encoding.UTF8, "application/json")
            }
        };
        await using PageServices setup = new(transport: transport, inbox: inbox);
        setup.Reports.Saved = new Report("https://example.atlassian.net", null, [], []) { Version = Guid.NewGuid() };
        RecordedLogs<WebhookWorker> logs = new();
        using WebhookWorker worker = new(setup.Services.GetRequiredService<IServiceScopeFactory>(), setup.Clock, logs);
        setup.Queue.Start(full: true);

        // Act / Assert
        Assert.False(await worker.ProcessAsync(_ct));
        Assert.Empty(transport.Paths);
        await setup.Queue.WaitAsync(_ct);
        setup.Queue.Complete(null);
        Assert.True(await worker.ProcessAsync(_ct));
        Assert.Null(setup.Reports.Batch);
        Assert.NotNull(inbox.Pending);
        Assert.Equal(TimeSpan.FromSeconds(10), inbox.Delay);
        Assert.Equal((LogLevel.Warning,
            "Повтор вебхука Jira через 10 с. Задача ID 101. HttpRequestFailedException: Jira вернула HTTP 403."),
            Assert.Single(logs.Entries));
        Assert.True(await worker.ProcessAsync(_ct));
        Assert.Null(inbox.Pending);
        ImportBatch batch = Assert.IsType<ImportBatch>(setup.Reports.Batch);
        Assert.Empty(batch.Originals!);
        Assert.Null(batch.Checkpoint);
        Assert.Equal("Allowed", Assert.Single(batch.Report.Issues).Summary);
        Assert.Empty(Assert.Single(batch.Report.Issues).History!.Changes);
        Assert.Equal(2, transport.Paths.Count(path => path.StartsWith("/rest/api/3/issue/101?", StringComparison.Ordinal)));
    }

    private static string Sign(string body)
    {
        return "sha256=" + Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(SECRET), Encoding.UTF8.GetBytes(body)));
    }

    /// <summary>Передаёт запрос обработчику и собирает сообщения журнала текущего теста.</summary>
    private async Task<int?> ReceiveAsync(Inbox inbox, string body, string signature, string delivery = "sample", string secret = SECRET)
    {
        HttpRequest request = new DefaultHttpContext().Request;
        request.Headers["X-Hub-Signature"] = signature;
        request.Headers["X-Atlassian-Webhook-Identifier"] = delivery;
        request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));
        IResult result = await new JiraWebhook(secret).ReceiveAsync(request, inbox, _events, _ct);
        return Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode;
    }

    private class Inbox : IWebhookInbox
    {
        public WebhookBatch? Pending { get; private set; }
        public bool Fail { get; set; }
        public TimeSpan Delay { get; private set; }

        public Task AcceptAsync(string delivery, string issueId, CancellationToken ct)
        {
            if (Fail)
            {
                throw new IOException();
            }

            Pending = new WebhookBatch(issueId, [delivery], 0);
            return Task.CompletedTask;
        }

        public Task<WebhookBatch?> NextAsync(CancellationToken ct)
        {
            return Task.FromResult(Pending);
        }

        public Task CompleteAsync(WebhookBatch batch, CancellationToken ct)
        {
            Pending = null;
            return Task.CompletedTask;
        }

        public Task RetryAsync(WebhookBatch batch, TimeSpan delay, CancellationToken ct)
        {
            Delay = delay;
            return Task.CompletedTask;
        }
    }
}
