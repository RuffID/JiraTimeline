using HttpClientLibrary.Exceptions;
using JiraTimeline.Application;
using JiraTimeline.Application.Models;

namespace JiraTimeline.Hosting;

/// <summary>Один потребитель на сайт. После остановки неподтверждённая задача будет прочитана заново.</summary>
public class WebhookWorker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<WebhookWorker> logger)
    : BackgroundService
{
    internal const int POLL_SECONDS = 2;
    private readonly WebhookQueueLog _queueLog = new(clock, logger);

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (await ProcessAsync(stoppingToken))
                {
                    continue;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception failure)
            {
                logger.LogError("Очередь вебхуков Jira недоступна. Тип ошибки {Kind}", failure.GetType().Name);
            }

            await Task.Delay(TimeSpan.FromSeconds(POLL_SECONDS), clock, stoppingToken);
        }
    }

    /// <summary>Отмечает доставку только после успешной публикации или проверки неизменившейся задачи.</summary>
    public async Task<bool> ProcessAsync(CancellationToken ct)
    {
        await using AsyncServiceScope scope = scopes.CreateAsyncScope();
        IWebhookInbox inbox = scope.ServiceProvider.GetRequiredService<IWebhookInbox>();

        WebhookBatch? batch = await _queueLog.ReadAsync(inbox, ct);
        if (batch is null)
        {
            return false;
        }

        try
        {
            // Контекст публикации после ошибки не используется для отметки повтора.
            await using AsyncServiceScope job = scopes.CreateAsyncScope();
            SyncService sync = job.ServiceProvider.GetRequiredService<SyncService>();
            if (!await sync.TryWebhookAsync(batch.IssueId, ct))
            {
                return false;
            }
        }
        catch (Exception failure) when (!ct.IsCancellationRequested)
        {
            TimeSpan delay = TimeSpan.FromSeconds(Math.Min(3600, 10 << Math.Min(batch.Attempts, 9)));
            await inbox.RetryAsync(batch, delay, ct);
            string reason = SyncFailure.Reason(failure);
            if (failure is HttpRequestFailedException request)
            {
                reason = $"Jira вернула HTTP {(int)request.StatusCode}.";
            }

            logger.LogWarning("Повтор вебхука Jira через {Delay} с. Задача {Issue:l}. {Kind:l}: {Reason:l}",
                delay.TotalSeconds, SyncFailure.Issue(failure, batch.IssueId), failure.GetType().Name, reason);
            return true;
        }

        await inbox.CompleteAsync(batch, ct);
        logger.LogInformation("Обработано событий Jira {Count}", batch.Deliveries.Length);
        return true;
    }
}
