using JiraTimeline.Application;
using JiraTimeline.Application.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using Serilog.Context;
using Serilog.Core;
using Serilog.Events;

namespace JiraTimeline.Hosting;

/// <summary>Ведёт один период недоступности для последовательных чтений очереди вебхуков.</summary>
internal class WebhookQueueLog(TimeProvider clock, ILogger<WebhookWorker> logger)
{
    private const string READ_SCOPE = "JiraWebhookQueueRead";
    private long? _failedAt;
    private long _warnedAt;

    /// <summary>При временном отказе возвращает управление обычному циклу опроса без изменения доставок.</summary>
    public async Task<WebhookBatch?> ReadAsync(IWebhookInbox inbox, CancellationToken ct)
    {
        WebhookBatch? batch;
        try
        {
            using IDisposable scope = LogContext.PushProperty(READ_SCOPE, true);

            batch = await inbox.NextAsync(ct);
        }
        catch (Exception failure) when (!ct.IsCancellationRequested && TransientFailure(failure) is { } database)
        {
            Warn(database);
            return null;
        }

        if (_failedAt is long start)
        {
            logger.LogInformation("Чтение очереди вебхуков Jira восстановлено через {Seconds} с.",
                (long)clock.GetElapsedTime(start).TotalSeconds);
            _failedAt = null;
        }

        return batch;
    }

    /// <summary>Оставляет подробную ошибку запроса при неожиданном отказе и вне опроса очереди.</summary>
    public static bool IsDuplicate(LogEvent entry)
    {
        if (entry.Level != LogEventLevel.Error || !entry.Properties.ContainsKey(READ_SCOPE))
        {
            return false;
        }

        if (!entry.Properties.TryGetValue(Constants.SourceContextPropertyName, out LogEventPropertyValue? category)
            || category is not ScalarValue { Value: string source })
        {
            return false;
        }

        if (!entry.Properties.TryGetValue("EventId", out LogEventPropertyValue? eventId)
            || eventId is not StructureValue details)
        {
            return false;
        }

        LogEventPropertyValue? id = details.Properties.FirstOrDefault(property => property.Name == "Id")?.Value;
        if (id is not ScalarValue { Value: int number })
        {
            return false;
        }

        if (entry.Exception is not null && TransientFailure(entry.Exception) is null)
        {
            return false;
        }

        // EF Core пишет SQL и ошибку открытия подключения до QueryIterationFailed, без исключения.
        if (source == DbLoggerCategory.Database.Command.Name)
        {
            return number == RelationalEventId.CommandError.Id;
        }

        if (source == DbLoggerCategory.Database.Connection.Name)
        {
            return number == RelationalEventId.ConnectionError.Id;
        }

        return source == DbLoggerCategory.Query.Name && number == CoreEventId.QueryIterationFailed.Id
            && entry.Exception is not null;
    }

    /// <summary>Находит временный отказ Npgsql в том числе внутри исключения стратегии EF Core.</summary>
    private static NpgsqlException? TransientFailure(Exception? failure)
    {
        while (failure is not null)
        {
            if (failure is NpgsqlException { IsTransient: true } database)
            {
                return database;
            }

            failure = failure.InnerException;
        }

        return null;
    }

    /// <summary>Пишет первый отказ и не чаще одного напоминания в минуту без текста провайдера.</summary>
    private void Warn(NpgsqlException failure)
    {
        long now = clock.GetTimestamp();
        if (_failedAt.HasValue && clock.GetElapsedTime(_warnedAt, now) < TimeSpan.FromMinutes(1))
        {
            return;
        }

        _failedAt ??= now;
        _warnedAt = now;
        if (failure.SqlState == PostgresErrorCodes.AdminShutdown)
        {
            logger.LogWarning("PostgreSQL закрыл соединение при чтении очереди вебхуков Jira. Код {Code}. Повтор через {Delay} с.",
                failure.SqlState, WebhookWorker.POLL_SECONDS);
            return;
        }

        logger.LogWarning("Временная ошибка PostgreSQL при чтении очереди вебхуков Jira ({Reason}). Повтор через {Delay} с.",
            failure.SqlState ?? failure.GetType().Name, WebhookWorker.POLL_SECONDS);
    }
}
