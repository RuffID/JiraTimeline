using JiraTimeline.Infrastructure.Jira;
using JiraTimeline.Infrastructure.Storage;
using Microsoft.Extensions.Options;

namespace JiraTimeline.Hosting;

/// <summary>Останавливает старт до приёма запросов при несовпадении источника.</summary>
public class SiteBindingService(IServiceScopeFactory scopes, IOptions<JiraOptions> options) : IHostedService
{
    /// <inheritdoc />
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await using AsyncServiceScope scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<SiteBinding>().InitializeAsync(options.Value.Site, cancellationToken);
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }
}
