using System.Security.Claims;
using JiraTimeline.Application.Models;

namespace JiraTimeline.Application;

/// <summary>Проверяет доступ к детальным данным и ограничивает повторные обращения за изображениями.</summary>
public class DetailsService(
    IJiraSource source, IDetailStore store, IAvatarReader reader, TimeProvider clock)
{
    /// <summary>Внешний адрес получен при импорте или чтении открытого обсуждения.</summary>
    public async Task<Avatar?> AvatarAsync(ClaimsPrincipal user, string id, CancellationToken ct)
    {
        if (!Dashboard.IsAdmin(user))
        {
            return null;
        }

        AvatarSource? entry = await store.FindAsync(source.Site, id, ct);
        if (entry is null)
        {
            return null;
        }

        DateTimeOffset now = clock.GetUtcNow();
        DateTimeOffset cutoff = now.AddDays(-1);
        if (entry.Retry)
        {
            cutoff = now.AddMinutes(-10);
        }

        if (entry.Checked > cutoff)
        {
            return entry.Image;
        }

        using CancellationTokenSource budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(8));

        AvatarDownload result;
        try
        {
            result = await reader.LoadAsync(entry.Url, budget.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            result = AvatarDownload.Failed;
        }

        await store.CacheAsync(source.Site, id, entry.Url, result, now, ct);
        if (result.Retry)
        {
            return entry.Image;
        }

        return result.Image;
    }
}
