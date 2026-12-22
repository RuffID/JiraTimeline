using System.Net;
using HttpClientLibrary.Exceptions;
using JiraTimeline.Application;

namespace JiraTimeline.Hosting;

/// <summary>Обрабатывает команды по одной. Ошибка импорта не останавливает сайт.</summary>
public class SyncWorker(SyncQueue queue, IServiceScopeFactory scopes, ILogger<SyncWorker> logger)
    : BackgroundService
{
    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            bool projectsOnly = await queue.WaitAsync(stoppingToken);
            string? error = null;

            try
            {
                await using AsyncServiceScope scope = scopes.CreateAsyncScope();

                if (queue.Current().ScheduledFor is DateOnly day)
                {
                    IScheduleStore schedule = scope.ServiceProvider.GetRequiredService<IScheduleStore>();
                    await schedule.MarkAsync(day, stoppingToken);
                }

                SyncService service = scope.ServiceProvider.GetRequiredService<SyncService>();
                logger.LogInformation("Запущена загрузка Jira. Только справочник {ProjectsOnly}", projectsOnly);
                await service.RunAsync(stoppingToken, projectsOnly);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (HttpRequestFailedException failure)
            {
                logger.LogWarning("Jira отклонила запрос. Код {Code}", (int)failure.StatusCode);
                error = Describe(failure.StatusCode);
            }
            catch (Exception failure)
            {
                logger.LogError("Синхронизация прервана. Тип ошибки {Kind}", failure.GetType().Name);
                error = "Не удалось обновить отчёт. Проверьте подключение и журнал сервера.";
            }

            queue.Complete(error);
        }
    }

    /// <summary>Не передаёт фрагменты ответа Jira в интерфейс.</summary>
    public static string Describe(HttpStatusCode code)
    {
        return code switch
        {
            HttpStatusCode.Unauthorized => "Jira отклонила авторизацию. Проверьте почту и токен. Сохранённые данные не изменены.",
            HttpStatusCode.Forbidden => "Недостаточно прав Jira. Проверьте доступ к проектам, задачам, списаниям и Browse users and groups. Сохранённые данные не изменены.",
            HttpStatusCode.TooManyRequests => "Достигнут лимит запросов Jira. Повторите позже.",
            HttpStatusCode.BadRequest => "Jira отклонила запрос данных. Проверьте журнал сервера.",
            _ => $"Jira вернула HTTP {(int)code}. Отчёт не изменён."
        };
    }
}
