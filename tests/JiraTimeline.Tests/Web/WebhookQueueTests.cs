using JiraTimeline.Application;
using JiraTimeline.Application.Models;
using JiraTimeline.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Serilog.Extensions.Logging;
using Xunit;
using ILogger = Microsoft.Extensions.Logging.ILogger;

namespace JiraTimeline.Tests.Web;

/// <summary>Проверяет повторы чтения и диагностику очереди без подключения к PostgreSQL.</summary>
public class WebhookQueueTests
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    /// <summary>Через штатный Serilog проверяет дубли EF Core, границы области чтения и неожиданные ошибки.</summary>
    [Fact]
    public async Task FiltersOnlyQueueDiagnosticsAndKeepsUnexpectedQueryErrors()
    {
        // Arrange
        using ConfigurationManager settings = new();
        settings["Serilog:Enrich:0"] = "FromLogContext";
        Journal journal = new();
        LoggerConfiguration configuration = new();
        SiteRegistration.ConfigureLogging(configuration, settings);
        using Logger log = configuration.WriteTo.Sink(journal).CreateLogger();
        using SerilogLoggerFactory factory = new(log);
        ILogger command = factory.CreateLogger(DbLoggerCategory.Database.Command.Name);
        ILogger connection = factory.CreateLogger(DbLoggerCategory.Database.Connection.Name);
        ILogger query = factory.CreateLogger(DbLoggerCategory.Query.Name);
        Inbox inbox = new()
        {
            Failure = Shutdown(),
            OnFailure = failure =>
            {
                command.LogError(RelationalEventId.CommandError, "private SQL");
                query.LogError(CoreEventId.QueryIterationFailed, failure, "private stack {Error}", failure);
            }
        };
        await using ServiceProvider services = new ServiceCollection().AddSingleton<IWebhookInbox>(inbox).BuildServiceProvider();
        using WebhookWorker worker = new(services.GetRequiredService<IServiceScopeFactory>(), new Clock(),
            factory.CreateLogger<WebhookWorker>());

        // Act
        await worker.ProcessAsync(_ct);
        inbox.OnFailure = failure =>
        {
            connection.LogError(RelationalEventId.ConnectionError, "private connection");
            query.LogError(CoreEventId.QueryIterationFailed, failure, "private stack {Error}", failure);
        };
        inbox.Failure = new NpgsqlException("private", new IOException("private"));
        await worker.ProcessAsync(_ct);

        // Assert
        LogEvent warning = Assert.Single(journal.Events);
        Assert.Equal(LogEventLevel.Warning, warning.Level);
        Assert.Null(warning.Exception);
        Assert.Contains("57P01", warning.RenderMessage());
        Assert.DoesNotContain("private", warning.RenderMessage());
        Assert.DoesNotContain('\n', warning.RenderMessage());

        // Act
        command.LogError(RelationalEventId.CommandError, "outside");
        query.LogError(CoreEventId.QueryIterationFailed, Shutdown(), "outside");
        inbox.Failure = new PostgresException("unexpected", "ERROR", "ERROR", PostgresErrorCodes.InsufficientPrivilege);
        inbox.OnFailure = failure =>
        {
            command.LogError(RelationalEventId.CommandError, failure, "unexpected command error");
            connection.LogError(RelationalEventId.ConnectionError, failure, "unexpected connection error");
            query.LogError(CoreEventId.QueryIterationFailed, failure, "unexpected query error");
        };
        Exception? error = await Record.ExceptionAsync(() => worker.ProcessAsync(_ct));

        // Assert
        Assert.Same(inbox.Failure, error);
        Assert.Equal(6, journal.Events.Count);
        Assert.Equal("outside", journal.Events[1].RenderMessage());
        Assert.Equal("outside", journal.Events[2].RenderMessage());
        Assert.All(journal.Events.Skip(3), entry => Assert.Same(error, entry.Exception));
    }

    /// <summary>При разрыве сети без SQLSTATE сохраняет только безопасный тип ошибки.</summary>
    [Fact]
    public async Task ReportsNetworkFailureWithoutProviderMessage()
    {
        // Arrange
        Inbox inbox = new() { Failure = new NpgsqlException("private", new IOException("private")) };
        RecordedLogs<WebhookWorker> logs = new();
        await using ServiceProvider services = new ServiceCollection().AddSingleton<IWebhookInbox>(inbox).BuildServiceProvider();
        using WebhookWorker worker = new(services.GetRequiredService<IServiceScopeFactory>(), new Clock(), logs);

        // Act
        bool processed = await worker.ProcessAsync(_ct);

        // Assert
        Assert.False(processed);
        Assert.Equal((LogLevel.Warning,
            "Временная ошибка PostgreSQL при чтении очереди вебхуков Jira (NpgsqlException). Повтор через 2 с."),
            Assert.Single(logs.Entries));
    }

    /// <summary>Повторные сбои не меняют очередь, а первое успешное чтение завершает период недоступности.</summary>
    [Fact]
    public async Task ReportsOutageOncePerMinuteAndResetsAfterEmptyRead()
    {
        // Arrange
        Inbox inbox = new() { Failure = Shutdown() };
        Clock clock = new();
        RecordedLogs<WebhookWorker> logs = new();
        await using ServiceProvider services = new ServiceCollection().AddSingleton<IWebhookInbox>(inbox).BuildServiceProvider();
        using WebhookWorker worker = new(services.GetRequiredService<IServiceScopeFactory>(), clock, logs);

        // Act
        bool first = await worker.ProcessAsync(_ct);
        clock.Seconds = 59;
        bool repeated = await worker.ProcessAsync(_ct);

        // Assert
        Assert.False(first);
        Assert.False(repeated);
        const string WARNING = "PostgreSQL закрыл соединение при чтении очереди вебхуков Jira. Код 57P01. Повтор через 2 с.";
        Assert.Equal((LogLevel.Warning, WARNING), Assert.Single(logs.Entries));

        // Act
        clock.Seconds = 60;
        await worker.ProcessAsync(_ct);
        inbox.Failure = null;
        clock.Seconds = 62;
        await worker.ProcessAsync(_ct);
        await worker.ProcessAsync(_ct);
        inbox.Failure = Shutdown();
        await worker.ProcessAsync(_ct);

        // Assert
        Assert.Equal(6, inbox.Reads);
        Assert.Equal(4, logs.Entries.Count);
        Assert.Equal((LogLevel.Warning, WARNING), logs.Entries[1]);
        Assert.Equal((LogLevel.Information, "Чтение очереди вебхуков Jira восстановлено через 62 с."), logs.Entries[2]);
        Assert.Equal((LogLevel.Warning, WARNING), logs.Entries[3]);
    }

    /// <summary>Отказ в доступе и отмена не превращаются в предупреждение о временном сбое или успех.</summary>
    [Fact]
    public async Task PreservesUnexpectedFailureAndCancellation()
    {
        // Arrange
        Inbox inbox = new() { Failure = Shutdown() };
        RecordedLogs<WebhookWorker> logs = new();
        await using ServiceProvider services = new ServiceCollection().AddSingleton<IWebhookInbox>(inbox).BuildServiceProvider();
        using WebhookWorker worker = new(services.GetRequiredService<IServiceScopeFactory>(), new Clock(), logs);
        PostgresException denied = new("private", "ERROR", "ERROR", PostgresErrorCodes.InsufficientPrivilege);
        using CancellationTokenSource stop = new();
        stop.Cancel();

        // Act
        await worker.ProcessAsync(_ct);
        inbox.Failure = denied;
        Exception? error = await Record.ExceptionAsync(() => worker.ProcessAsync(_ct));
        Exception? cancellation = await Record.ExceptionAsync(() => worker.ProcessAsync(stop.Token));

        // Assert
        Assert.Same(denied, error);
        Assert.IsType<OperationCanceledException>(cancellation);
        Assert.Equal(LogLevel.Warning, Assert.Single(logs.Entries).Level);
    }

    /// <summary>Воспроизводит обёртку EF Core и ответ сервера при закрытии подключения.</summary>
    private static Exception Shutdown()
    {
        return new InvalidOperationException("private", new PostgresException("private", "FATAL", "FATAL", "57P01"));
    }

    /// <summary>Задаёт прошедшее время без реальных задержек.</summary>
    private class Clock : TimeProvider
    {
        public long Seconds { get; set; }
        public override long TimestampFrequency => 1;

        /// <inheritdoc />
        public override long GetTimestamp()
        {
            return Seconds;
        }
    }

    /// <summary>Сохраняет события после применения всех фильтров Serilog.</summary>
    private class Journal : ILogEventSink
    {
        public List<LogEvent> Events { get; } = [];

        /// <inheritdoc />
        public void Emit(LogEvent logEvent)
        {
            Events.Add(logEvent);
        }
    }

    /// <summary>Допускает только чтение пустой очереди и заданные отказы.</summary>
    private class Inbox : IWebhookInbox
    {
        public Exception? Failure { get; set; }
        public Action<Exception>? OnFailure { get; set; }
        public int Reads { get; private set; }

        /// <inheritdoc />
        public Task<WebhookBatch?> NextAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Reads++;
            if (Failure is not null)
            {
                OnFailure?.Invoke(Failure);
                throw Failure;
            }

            return Task.FromResult<WebhookBatch?>(null);
        }

        /// <inheritdoc />
        public Task AcceptAsync(string delivery, string issueId, CancellationToken ct)
        {
            throw new NotSupportedException();
        }

        /// <inheritdoc />
        public Task CompleteAsync(WebhookBatch batch, CancellationToken ct)
        {
            throw new NotSupportedException();
        }

        /// <inheritdoc />
        public Task RetryAsync(WebhookBatch batch, TimeSpan delay, CancellationToken ct)
        {
            throw new NotSupportedException();
        }
    }
}
