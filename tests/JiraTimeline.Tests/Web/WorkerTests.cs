using System.Net;
using System.Text;
using JiraTimeline.Application;
using JiraTimeline.Application.Models;
using JiraTimeline.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace JiraTimeline.Tests.Web;

/// <summary>Проверяет одиночные обработчики очереди и расписания с подставными хранилищами.</summary>
public class WorkerTests
{
    /// <summary>Ошибка второй задачи содержит режим, прогресс и причину без текста карточки и ответа Jira.</summary>
    [Theory]
    [InlineData("history", "ABC-42", "Журнал Jira изменился во время загрузки.")]
    [InlineData("worklog", "ABC-42", "Набор списаний изменился во время загрузки.")]
    [InlineData("field", "ID 102", "Нет обязательного поля Jira summary.")]
    [InlineData("key", "ID 102", "Нет обязательного поля Jira key.")]
    [InlineData("id", "ABC-42", "Нет обязательного поля Jira id.")]
    [InlineData("cursor", "—", "Нет курсора следующей страницы Jira.")]
    public async Task LogsFailedImportWithoutPublishing(string scenario, string issue, string reason)
    {
        // Arrange
        const string first = """
            {"id":"101","key":"ABC-41","fields":{"summary":"private","project":{"key":"ABC"},
             "issuetype":{"name":"Task"},"status":{"name":"Open","statusCategory":{"key":"new"}},
             "created":"2026-03-01T10:00:00Z","comment":{"startAt":0,"total":0,"comments":[]},
             "worklog":{"startAt":0,"total":0,"worklogs":[]}}}
            """;
        string second = first.Replace("101", "102").Replace("ABC-41", "ABC-42");
        if (scenario == "worklog")
        {
            second = second.Replace("\"worklog\":{\"startAt\":0", "\"worklog\":{\"startAt\":1");
        }
        else if (scenario == "field")
        {
            second = second.Replace("ABC-42", "ABC-42\\nprivate").Replace("\"summary\"", "\"hidden\"");
        }
        else if (scenario == "key")
        {
            second = second.Replace("ABC-42", "");
        }
        else if (scenario == "id")
        {
            second = second.Replace("102", "");
        }

        string page = """{"issues":[""" + first;
        if (scenario != "cursor")
        {
            page += "," + second;
        }

        bool unstable = scenario is "history" or "worklog";
        Queue<string> replies = new([
            """{"accountId":"owner"}""",
            """{"startAt":0,"isLast":true,"total":0,"values":[]}""",
            """[{"accountId":"owner","displayName":"Alex"}]""",
            "[]",
            page + (unstable ? """],"isLast":true}""" : """],"isLast":false}"""),
            ImageClient.NO_CHANGES
        ]);
        if (unstable)
        {
            const string shifted = """{"startAt":1,"total":1,"values":[],"private":"secret"}""";
            int remaining = scenario == "worklog" ? 3 : 4;
            for (int i = 0; i < remaining; i++)
            {
                replies.Enqueue(shifted);
            }

            replies.Enqueue(second);
            if (scenario == "history")
            {
                replies.Enqueue("""{"startAt":0,"total":0,"worklogs":[]}""");
            }

            for (int i = 0; i < 4; i++)
            {
                replies.Enqueue(shifted);
            }
        }

        ImageClient transport = new()
        {
            Reply = (request, _) => new HttpResponseMessage(HttpStatusCode.OK)
            {
                RequestMessage = request,
                Content = new StringContent(replies.Dequeue(), Encoding.UTF8, "application/json")
            }
        };
        await using PageServices setup = new(transport: transport);
        RecordedLogs<SyncWorker> logs = new();
        using SyncWorker worker = new(setup.Queue, setup.Services.GetRequiredService<IServiceScopeFactory>(), logs);
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        setup.Queue.Start(full: true);

        // Act
        await worker.StartAsync(timeout.Token);
        try
        {
            SyncState failed = await WaitForCompletionAsync(setup.Queue, timeout.Token);

            // Assert
            Assert.Equal(0, failed.Revision);
            Assert.Empty(replies);
            Assert.Null(setup.Reports.Batch);
            Assert.Equal("Не удалось обновить отчёт. Проверьте подключение и журнал сервера.", failed.Error);
            Assert.Equal(2, logs.Entries.Count);
            Assert.Equal((LogLevel.Error, $"Синхронизация прервана. Режим полный, задача {issue}, обработано задач 1. InvalidDataException: {reason}"),
                logs.Entries[1]);
        }
        finally
        {
            await worker.StopAsync(TestContext.Current.CancellationToken);
        }
    }

    /// <summary>Текст чужого исключения и непроверенные идентификаторы не становятся диагностикой импорта.</summary>
    [Fact]
    public void HidesExternalErrorDetails()
    {
        // Arrange
        InvalidDataException failure = new("private response");
        failure.Data["Reason"] = "private data";

        // Act
        SyncFailure.SetIssue(failure, "ABC-1\nprivate", "invalid");

        // Assert
        Assert.Equal("Некорректные данные.", SyncFailure.Reason(failure));
        Assert.Equal("—", SyncFailure.Issue(failure));
    }

    /// <summary>Отказ Jira завершает попытку без публикации и не мешает восстановлению из локальной копии.</summary>
    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "Недостаточно прав")]
    [InlineData(HttpStatusCode.Unauthorized, "авторизацию")]
    [InlineData(HttpStatusCode.TooManyRequests, "лимит")]
    [InlineData(HttpStatusCode.BadRequest, "запрос данных")]
    [InlineData(HttpStatusCode.BadGateway, "502")]
    [InlineData(HttpStatusCode.OK, "Не удалось обновить")]
    public async Task FailedAttemptReleasesQueueForRestore(HttpStatusCode status, string message)
    {
        // Arrange
        await using PageServices setup = new(transport: new ImageClient { Status = status });
        Guid version = Guid.NewGuid();
        DateOnly day = new(2026, 5, 1);
        Report original = new("https://example.atlassian.net", null, [], []) { Version = version };
        setup.Reports.Saved = original;
        SyncQueue queue = setup.Queue;
        IServiceScopeFactory scopes = setup.Services.GetRequiredService<IServiceScopeFactory>();
        using SyncWorker worker = new(queue, scopes, NullLogger<SyncWorker>.Instance);
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        queue.Start(scheduledFor: day);

        // Act
        await worker.StartAsync(timeout.Token);

        try
        {
            SyncState failed = await WaitForCompletionAsync(queue, timeout.Token);

            // Assert
            Assert.Contains(message, failed.Error);
            Assert.Equal(0, failed.Revision);
            Assert.Equal(day, setup.Attempt);
            Assert.Same(original, setup.Reports.Saved);
            Assert.Equal("/rest/api/3/myself", Assert.Single(setup.Transport.Paths));

            // Act
            queue.Start(restoreVersion: version);
            SyncState restored = await WaitForCompletionAsync(queue, timeout.Token);

            // Assert
            Assert.Null(restored.Error);
            Assert.Equal(1, restored.Revision);
            Assert.True(setup.Reports.Restored);
            Assert.Single(setup.Transport.Paths);
        }
        finally
        {
            await worker.StopAsync(TestContext.Current.CancellationToken);
        }
    }

    /// <summary>Проверяет версию повторно при выполнении команды, даже если страница её уже проверила.</summary>
    [Fact]
    public async Task RestoreFailsIfPublicationChangedInQueue()
    {
        // Arrange
        await using PageServices setup = new();
        Guid previous = Guid.NewGuid();
        Report current = new("https://example.atlassian.net", null, [], []) { Version = Guid.NewGuid() };
        setup.Queue.Start(restoreVersion: previous);
        setup.Reports.Saved = current;
        SyncService sync = setup.Services.GetRequiredService<SyncService>();

        // Act
        Exception? error = await Record.ExceptionAsync(() => sync.RunAsync(TestContext.Current.CancellationToken));

        // Assert
        Assert.IsType<InvalidOperationException>(error);
        Assert.Same(current, setup.Reports.Saved);
        Assert.False(setup.Reports.Restored);
        Assert.Empty(setup.Transport.Paths);
    }

    /// <summary>Плановая загрузка передаёт день задания хранилищу только после завершения чтения Jira.</summary>
    [Fact]
    public async Task ScheduledImportPublishesDayAndUsersTogether()
    {
        // Arrange
        Queue<string> replies = new([
            """{"accountId":"u"}""",
            """{"startAt":0,"isLast":true,"total":0,"values":[]}""",
            """[{"accountId":"u","displayName":"Alex"}]""",
            "[]",
            """{"issues":[],"isLast":true}"""
        ]);
        ImageClient transport = new()
        {
            Reply = (request, _) => new HttpResponseMessage(HttpStatusCode.OK)
            {
                RequestMessage = request,
                Content = new StringContent(replies.Dequeue(), Encoding.UTF8, "application/json")
            }
        };
        await using PageServices setup = new(transport: transport);
        DateOnly day = new(2026, 5, 1);
        setup.Queue.Start(scheduledFor: day);
        SyncService sync = setup.Services.GetRequiredService<SyncService>();

        // Act
        await sync.RunAsync(TestContext.Current.CancellationToken);

        // Assert
        Assert.Empty(replies);
        Assert.Equal(day, setup.Attempt);
        Assert.Equal(day, setup.Reports.Saved?.ScheduledFor);
        Assert.Equal("u", Assert.Single(setup.Reports.Users).AccountId);
        Assert.Empty(Assert.IsType<Report>(setup.Reports.Saved).Issues);
    }

    /// <summary>Проверяет постановку задания до начала ожидания следующей минуты.</summary>
    [Fact]
    public async Task ScheduleQueuesDueDayAndWaitsForMinuteBoundary()
    {
        // Arrange
        await using PageServices setup = new();
        CancellationToken ct = TestContext.Current.CancellationToken;
        Clock clock = new();
        ServiceCollection services = new();
        services.AddLogging();
        services.AddSingleton<IScheduleStore>(setup);
        services.AddSingleton(setup.Queue);
        services.AddSingleton<TimeProvider>(clock);
        services.AddScoped<ScheduleService>();
        await using ServiceProvider provider = services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
        using ScheduleWorker worker = new(provider.GetRequiredService<IServiceScopeFactory>(),
            clock, NullLogger<ScheduleWorker>.Instance);

        await setup.SaveAsync(true, new TimeOnly(12, 0), ct);

        // Act
        await worker.StartAsync(ct);

        try
        {
            TimeSpan delay = await clock.Delay.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);

            // Assert
            Assert.Equal(TimeSpan.FromSeconds(43), delay);
            Assert.True(setup.Queue.Current().Running);
            Assert.Equal(new DateOnly(2026, 5, 1), setup.Queue.Current().ScheduledFor);
            Assert.Null(setup.Attempt);
        }
        finally
        {
            await worker.StopAsync(ct);
        }
    }

    /// <summary>Дожидается результата с ограничением времени, заданным вызывающим тестом.</summary>
    private static async Task<SyncState> WaitForCompletionAsync(SyncQueue queue, CancellationToken ct)
    {
        while (queue.Current().Running)
        {
            await Task.Delay(10, ct);
        }

        return queue.Current();
    }

    /// <summary>Фиксирует серверное время и регистрирует запрошенную задержку без тиков таймера.</summary>
    private class Clock : TimeProvider
    {
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
        public TaskCompletionSource<TimeSpan> Delay { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <inheritdoc />
        public override DateTimeOffset GetUtcNow()
        {
            return new DateTimeOffset(2026, 5, 1, 12, 0, 17, TimeSpan.Zero);
        }

        /// <inheritdoc />
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Delay.SetResult(dueTime);

            return base.CreateTimer(callback, state, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
    }
}
