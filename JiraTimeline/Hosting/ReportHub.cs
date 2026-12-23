using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace JiraTimeline.Hosting;

/// <summary>Принимает только сеансы администратора. Клиентских команд нет.</summary>
[Authorize(Policy = POLICY)]
public class ReportHub : Hub
{
    public const string POLICY = "ReportUpdates";

    /// <summary>Прежняя версия учётных данных не получает новые уведомления после смены пары.</summary>
    public override Task OnConnectedAsync()
    {
        string version = Context.User!.FindFirstValue(AdminCredentials.VERSION_CLAIM)
            ?? throw new InvalidOperationException("Нет версии сеанса.");
        return Groups.AddToGroupAsync(Context.ConnectionId, version, Context.ConnectionAborted);
    }
}
