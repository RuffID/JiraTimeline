using JiraTimeline.Application.Publishing;
using Microsoft.AspNetCore.SignalR;

namespace JiraTimeline.Hosting;

/// <summary>В группу текущих сеансов уходит единственный GUID, без сведений о задачах или инициаторе.</summary>
public class ReportNotifier(IHubContext<ReportHub> hub, AdminCredentials credentials) : IReportNotifier
{
    /// <inheritdoc />
    public Task PublishedAsync(Guid version, CancellationToken ct)
    {
        return hub.Clients.Group(credentials.Value.Version).SendAsync("ReportPublished", version, ct);
    }
}
