using System.Net;
using HttpClientLibrary.Exceptions;
using JiraTimeline.Application;
using JiraTimeline.Application.Models;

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
                SyncState state = queue.Current();
                logger.LogWarning("Jira отклонила запрос. Код {Code}. Режим {Mode:l}, задача {Issue:l}, обработано задач {Count}",
                    (int)failure.StatusCode, Mode(state), SyncFailure.Issue(failure), state.Count);
                error = Describe(failure.StatusCode);
            }
            catch (Exception failure)
            {
                SyncState state = queue.Current();
                logger.LogError("Синхронизация прервана. Режим {Mode:l}, задача {Issue:l}, обработано задач {Count}. {Kind:l}: {Reason:l}",
                    Mode(state), SyncFailure.Issue(failure), state.Count, failure.GetType().Name, SyncFailure.Reason(failure));
                error = "Не удалось обновить отчёт. Проверьте подключение и журнал сервера.";
            }

            queue.Complete(error);
        }
    }

    /// <summary>Показывает фактический режим после проверки последней успешной синхронизации.</summary>
    private static string Mode(SyncState state)
    {
        return state switch
        {
            { Restoring: true } => "восстановление",
            { RefreshingIssue: true } => "обновление задачи",
            { ProjectsOnly: true } => "справочник проектов",
            { Incremental: true } => "частичный",
            { Full: true } => "полный",
            _ => "подготовка"
        };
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
