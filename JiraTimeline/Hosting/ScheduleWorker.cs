using JiraTimeline.Application;

namespace JiraTimeline.Hosting;

/// <summary>Проверяет только текущую минуту. Часы берутся с узла, вкладка браузера не нужна.</summary>
public class ScheduleWorker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<ScheduleWorker> logger)
    : BackgroundService
{
    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using AsyncServiceScope scope = scopes.CreateAsyncScope();

                ScheduleService schedule = scope.ServiceProvider.GetRequiredService<ScheduleService>();
                await schedule.TickAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception failure)
            {
                logger.LogError("Не удалось проверить расписание Jira. Тип ошибки {Kind}", failure.GetType().Name);
            }

            DateTimeOffset now = clock.GetLocalNow();
            TimeSpan delay = TimeSpan.FromMinutes(1) - TimeSpan.FromSeconds(now.Second);
            await Task.Delay(delay, clock, stoppingToken);
        }
    }
}
