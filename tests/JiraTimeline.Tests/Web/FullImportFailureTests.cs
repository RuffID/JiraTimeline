using System.Net;
using System.Text;
using System.Text.Json;
using HttpClientLibrary.Abstractions;
using HttpClientLibrary.Exceptions;
using JiraTimeline.Application;
using JiraTimeline.Application.Models;
using JiraTimeline.Infrastructure.Jira;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace JiraTimeline.Tests.Web;

/// <summary>Проверяет изоляцию отказов отдельных ресурсов Jira при полной сверке.</summary>
public class FullImportFailureTests
{
    private const string SITE = "https://example.atlassian.net";
    private const string CARD = """
        {"id":"101","key":"PAYD-24","fields":{"summary":"Original","project":{"key":"PAYD"},
         "issuetype":{"name":"Task"},"status":{"name":"Open","statusCategory":{"key":"new"}},
         "created":"2026-03-01T10:00:00Z","comment":{"startAt":0,"total":0,"comments":[]},
         "worklog":{"startAt":0,"total":0,"worklogs":[]}}}
        """;
    private const string EMPTY = """{"startAt":0,"total":0,"worklogs":[]}""";
    private const string LOGS = """
        {"startAt":0,"total":1,"worklogs":[{"id":"11","started":"2026-03-05T07:00:00Z",
         "timeSpentSeconds":600,"author":{"accountId":"a","displayName":"Alex"}}]}
        """;
    private static readonly string Other = CARD.Replace("101", "102").Replace("PAYD-24", "PAYD-25");
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    /// <summary>Недоступная по ID задача не прерывает поиск и не возвращается из прежнего снимка.</summary>
    [Fact]
    public async Task PublishesOtherIssuesWhenOneDisappears()
    {
        // Arrange
        Queue<object> replies = Start(CARD, Other);
        replies.Enqueue(HttpStatusCode.NotFound);
        replies.Enqueue(ImageClient.NO_CHANGES);
        replies.Enqueue(HttpStatusCode.NotFound);
        await using PageServices setup = new(transport: Transport(replies));
        setup.Reports.Saved = new Report(SITE, DateTimeOffset.UnixEpoch, [Previous()], []);

        // Act
        await setup.Services.GetRequiredService<SyncService>().RunAsync(_ct);

        // Assert
        Assert.Empty(replies);
        Assert.Contains("issue/102/changelog", setup.Transport.Paths[6]);
        Assert.Contains("issue/101?fields=", setup.Transport.Paths[7]);
        ImportBatch batch = Assert.IsType<ImportBatch>(setup.Reports.Batch);
        Assert.Equal("PAYD-25", Assert.Single(batch.Report.Issues).Key);
        Assert.Contains("Загружено задач 1", batch.Report.Warning);
        Assert.Contains("не удалось обновить 1", batch.Report.Warning);
        Assert.Null(batch.Checkpoint);
        Assert.NotNull(setup.Queue.Current().CheckedAt);
    }

    /// <summary>Отказ вложенного ресурса не даёт права вернуть недоступные списания и старые приватные поля.</summary>
    [Theory]
    [InlineData("visible", true)]
    [InlineData("hidden", false)]
    [InlineData("renamed", false)]
    [InlineData("movedLog", false)]
    [InlineData("unknown", false)]
    [InlineData("worklog404", false)]
    public async Task RetainsOnlyVerifiedPreviousHours(string scenario, bool retain)
    {
        // Arrange
        string other = Other;
        if (scenario == "movedLog")
        {
            other = Other.Replace(EMPTY, LOGS);
        }

        Queue<object> replies = Start(CARD, other);
        replies.Enqueue(HttpStatusCode.NotFound);
        replies.Enqueue(ImageClient.NO_CHANGES);
        replies.Enqueue(scenario == "renamed" ? CARD.Replace("PAYD-24", "PAYD-27") : CARD);
        if (scenario != "worklog404")
        {
            replies.Enqueue(scenario == "hidden" ? EMPTY : LOGS);
        }

        replies.Enqueue(HttpStatusCode.NotFound);
        await using PageServices setup = new(transport: Transport(replies));
        JiraBody body = new(JsonSerializer.SerializeToElement("private"), "private");
        TimeEntry prior = new("11", DateTimeOffset.UnixEpoch, 300, "a", "Alex", "private")
        {
            Note = new JiraNote(body, null, null, null, null, null)
        };
        Issue saved = Previous() with
        {
            Entries = [prior], Content = new IssueContent(body, null, null, [], []), ContentRevision = Guid.NewGuid()
        };
        if (scenario != "unknown")
        {
            setup.Reports.Saved = new Report(SITE, DateTimeOffset.UnixEpoch, [saved], []);
        }

        // Act
        await setup.Services.GetRequiredService<SyncService>().RunAsync(_ct);

        // Assert
        Assert.Empty(replies);
        ImportBatch batch = Assert.IsType<ImportBatch>(setup.Reports.Batch);
        Assert.Null(batch.Checkpoint);
        Assert.Contains("не удалось обновить 1", batch.Report.Warning);
        Assert.Equal("PAYD-25", batch.Report.Issues.First().Key);
        if (retain)
        {
            Assert.Equal(2, batch.Report.Issues.Count);
            Issue retained = batch.Report.Issues.Last();
            Assert.Equal("Saved", retained.Summary);
            Assert.Null(retained.Content);
            Assert.Null(retained.ContentRevision);
            TimeEntry log = Assert.Single(retained.Entries);
            Assert.Equal(300, log.Seconds);
            Assert.Null(log.Comment);
            Assert.Null(log.Note);
            Assert.Contains("Для 1 сохранены прежние трудозатраты", batch.Report.Warning);
        }
        else
        {
            Assert.Single(batch.Report.Issues);
            Assert.Contains("В отчёт не вошло задач 1", batch.Report.Warning);
        }
    }

    /// <summary>Сетевые сбои и временные ответы сервера допускают повтор текущей страницы.</summary>
    [Theory]
    [InlineData("timeout")]
    [InlineData("network")]
    [InlineData("gateway")]
    public async Task RetriesOnlyFailedRequest(string kind)
    {
        // Arrange
        Queue<object> replies = Start(CARD);
        replies.Enqueue(kind switch
        {
            "timeout" => new TaskCanceledException("timeout"),
            "network" => new HttpRequestException("offline"),
            _ => HttpStatusCode.BadGateway
        });
        replies.Enqueue(ImageClient.NO_CHANGES);
        await using PageServices setup = new(transport: Transport(replies));

        // Act
        await setup.Services.GetRequiredService<SyncService>().RunAsync(_ct);

        // Assert
        Assert.Empty(replies);
        Assert.Equal(setup.Transport.Paths[5], setup.Transport.Paths[6]);
        ImportBatch batch = Assert.IsType<ImportBatch>(setup.Reports.Batch);
        Assert.NotNull(batch.Checkpoint);
        Assert.Null(batch.Report.Warning);
        Assert.Single(batch.Report.Issues);
    }

    /// <summary>Сбой комментариев откладывает задачу, повторное чтение с нуля не создаёт лишнего предупреждения.</summary>
    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task RecoversDeferredCommentAndLogsResource(HttpStatusCode status)
    {
        // Arrange
        string tail = CARD.Replace("\"startAt\":0,\"total\":0,\"comments\"", "\"startAt\":15,\"total\":35,\"comments\"");
        Queue<object> replies = Start(tail, Other);
        replies.Enqueue(status);
        if (status == HttpStatusCode.ServiceUnavailable)
        {
            replies.Enqueue(status);
        }

        replies.Enqueue(ImageClient.NO_CHANGES);
        replies.Enqueue(CARD);
        replies.Enqueue(EMPTY);
        replies.Enqueue(ImageClient.NO_CHANGES);
        await using PageServices setup = new(transport: Transport(replies));
        RecordedLogs<JiraReader> logger = new();
        JiraReader source = new(setup.Services.GetRequiredService<IHttpApiClient>(),
            setup.Services.GetRequiredService<IOptions<JiraOptions>>(), logger: logger);
        List<UnavailableIssue> unavailable = [];
        await source.ReadProjectsAsync(_ct);
        await source.ReadUsersAsync(_ct);

        // Act
        List<Issue> tasks = await source.ReadAsync(_ct, unavailable).ToListAsync(_ct);

        // Assert
        Assert.Empty(replies);
        Assert.Empty(unavailable);
        Assert.Equal(["PAYD-25", "PAYD-24"], tasks.Select(task => task.Key));
        Assert.Contains("issue/101/comment?startAt=0", setup.Transport.Paths[5]);
        Assert.Contains(logger.Entries, line => line.Text.Contains("PAYD-24") && line.Text.Contains("comment"));
        Assert.DoesNotContain(logger.Entries, line => line.Text.Contains("secret") || line.Text.Contains("Обсуждение изменилось"));
    }

    /// <summary>Ошибки прав, ограничения запросов и сбой самого поиска остаются фатальными.</summary>
    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, false)]
    [InlineData(HttpStatusCode.Forbidden, false)]
    [InlineData(HttpStatusCode.TooManyRequests, false)]
    [InlineData(HttpStatusCode.NotFound, true)]
    public async Task GlobalFailureDoesNotReplaceReport(HttpStatusCode status, bool search)
    {
        // Arrange
        Queue<object> replies = Start(Other, CARD);
        if (search)
        {
            replies = new Queue<object>(replies.Take(4));
        }
        else
        {
            replies.Enqueue(ImageClient.NO_CHANGES);
        }

        replies.Enqueue(status);
        await using PageServices setup = new(transport: Transport(replies));
        Report saved = new(SITE, DateTimeOffset.UnixEpoch, [Previous()], []);
        setup.Reports.Saved = saved;

        // Act
        Exception? error = await Record.ExceptionAsync(() => setup.Services.GetRequiredService<SyncService>().RunAsync(_ct));

        // Assert
        Assert.Equal(status, Assert.IsType<HttpRequestFailedException>(error).StatusCode);
        Assert.Empty(replies);
        Assert.Same(saved, setup.Reports.Saved);
        Assert.Null(setup.Reports.Batch);
    }

    /// <summary>Серия отказов сервера и отсутствие хотя бы одной прочитанной задачи не вытесняют старый отчёт.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RejectsOutageOrEntirelyUnavailableResult(bool outage)
    {
        // Arrange
        Queue<object> replies = Start(CARD);
        if (outage)
        {
            string third = CARD.Replace("101", "103").Replace("PAYD-24", "PAYD-26");
            string fourth = CARD.Replace("101", "104").Replace("PAYD-24", "PAYD-27");
            replies = Start(CARD, Other, third, fourth);
            replies.Enqueue(ImageClient.NO_CHANGES);
            for (int i = 0; i < 6; i++)
            {
                replies.Enqueue(HttpStatusCode.ServiceUnavailable);
            }
        }
        else
        {
            replies.Enqueue(HttpStatusCode.NotFound);
            replies.Enqueue(HttpStatusCode.NotFound);
        }

        await using PageServices setup = new(transport: Transport(replies));
        Report saved = new(SITE, DateTimeOffset.UnixEpoch, [Previous()], []);
        setup.Reports.Saved = saved;

        // Act
        Exception? error = await Record.ExceptionAsync(() => setup.Services.GetRequiredService<SyncService>().RunAsync(_ct));

        // Assert
        Assert.IsType<InvalidDataException>(error);
        Assert.Empty(replies);
        Assert.Same(saved, setup.Reports.Saved);
        Assert.Null(setup.Reports.Batch);
        Assert.Null(setup.Queue.Current().CheckedAt);
    }

    /// <summary>Следующее обычное обновление снова запрашивает все задачи и устраняет пропуск.</summary>
    [Fact]
    public async Task RechecksAllIssuesAfterPartialPublication()
    {
        // Arrange
        Queue<object> replies = Start(CARD, Other);
        replies.Enqueue(HttpStatusCode.NotFound);
        replies.Enqueue(ImageClient.NO_CHANGES);
        replies.Enqueue(HttpStatusCode.NotFound);
        await using PageServices setup = new(transport: Transport(replies));
        SyncService sync = setup.Services.GetRequiredService<SyncService>();
        await sync.RunAsync(_ct);
        Assert.NotNull(setup.Reports.Saved!.Warning);
        foreach (object response in Start(CARD, Other))
        {
            replies.Enqueue(response);
        }

        replies.Enqueue(ImageClient.NO_CHANGES);
        replies.Enqueue(ImageClient.NO_CHANGES);

        // Act
        await sync.RunAsync(_ct);

        // Assert
        Assert.Empty(replies);
        Assert.True(setup.Queue.Current().Full);
        Assert.Equal(2, setup.Reports.Saved.Issues.Count);
        Assert.Null(setup.Reports.Saved.Warning);
        Assert.NotNull(setup.Reports.Batch!.Checkpoint);
    }

    /// <summary>Отмена вызывающего кода после чтения первой задачи не публикует частичный результат.</summary>
    [Fact]
    public async Task CancellationDoesNotTriggerRecovery()
    {
        // Arrange
        using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(_ct);
        Queue<object> replies = Start(Other, CARD);
        replies.Enqueue(ImageClient.NO_CHANGES);
        replies.Enqueue(cancellation);
        await using PageServices setup = new(transport: Transport(replies));

        // Act
        Exception? error = await Record.ExceptionAsync(() =>
            setup.Services.GetRequiredService<SyncService>().RunAsync(cancellation.Token));

        // Assert
        Assert.IsAssignableFrom<OperationCanceledException>(error);
        Assert.Equal(7, setup.Transport.Paths.Count);
        Assert.Null(setup.Reports.Batch);
        Assert.Null(setup.Queue.Current().CheckedAt);
    }

    /// <summary>Повреждённую вложенную страницу нельзя принять за хвост обсуждения.</summary>
    [Fact]
    public async Task RejectsNegativeEmbeddedOffset()
    {
        // Arrange
        Queue<object> replies = Start(CARD.Replace("\"startAt\":0,\"total\":0,\"comments\"", "\"startAt\":-1,\"total\":0,\"comments\""));
        await using PageServices setup = new(transport: Transport(replies));

        // Act
        Exception? error = await Record.ExceptionAsync(() => setup.Services.GetRequiredService<SyncService>().RunAsync(_ct));

        // Assert
        Assert.IsType<InvalidDataException>(error);
        Assert.Equal(5, setup.Transport.Paths.Count);
        Assert.Null(setup.Reports.Batch);
    }

    /// <summary>Возвращает предыдущее представление задачи с постоянным ID.</summary>
    private static Issue Previous()
    {
        return new Issue("PAYD-24", "Saved", "PAYD", "Task", "Open", "", "", "",
            DateTimeOffset.UnixEpoch, null, false, []) { JiraId = "101" };
    }

    /// <summary>Задаёт авторизацию, справочники и одну страницу поиска.</summary>
    private static Queue<object> Start(params string[] cards)
    {
        return new Queue<object>([
            """{"accountId":"owner"}""", ImageClient.NO_CHANGES,
            """[{"accountId":"owner","displayName":"Alex"}]""", "[]",
            $$"""{"issues":[{{string.Join(",", cards)}}],"isLast":true}"""
        ]);
    }

    /// <summary>Ограничивает запросы заданной последовательностью ответов и отказов.</summary>
    private static ImageClient Transport(Queue<object> replies)
    {
        return new ImageClient
        {
            Reply = (request, token) =>
            {
                object reply = replies.Dequeue();
                if (reply is CancellationTokenSource cancellation)
                {
                    cancellation.Cancel();
                    token.ThrowIfCancellationRequested();
                }

                if (reply is Exception failure)
                {
                    throw failure;
                }

                HttpStatusCode status = HttpStatusCode.OK;
                if (reply is HttpStatusCode code)
                {
                    status = code;
                }

                return new HttpResponseMessage(status)
                {
                    RequestMessage = request,
                    Content = new StringContent(reply as string ?? "{\"private\":\"secret\"}", Encoding.UTF8, "application/json")
                };
            }
        };
    }
}
