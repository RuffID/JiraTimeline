using JiraTimeline.Application;

namespace JiraTimeline.Hosting;

/// <summary>Обновляет серверный кеш независимо от просмотров и открытых вкладок.</summary>
public class ImageRefreshWorker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<ImageRefreshWorker> logger)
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
                ImageCatalog catalog = scope.ServiceProvider.GetRequiredService<ImageCatalog>();
                await catalog.RefreshAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception failure)
            {
                logger.LogWarning("Image refresh failed. Error type {Kind}", failure.GetType().Name);
            }

            await Task.Delay(TimeSpan.FromMinutes(5), clock, stoppingToken);
        }
    }
}
