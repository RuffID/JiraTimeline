using System.Security.Claims;
using JiraTimeline.Application.Models;

namespace JiraTimeline.Application;

/// <summary>Проверяет доступ к детальным данным и ограничивает повторные обращения за изображениями.</summary>
public class DetailsService(IJiraSource source, IDetailStore store, IAvatarReader reader, TimeProvider clock)
{
    /// <summary>Извлекает текст только по ключу задачи и ID списания из текущего снимка.</summary>
    public async Task<ServiceResult<string>> CommentAsync(ClaimsPrincipal user, string key, string id, CancellationToken ct)
    {
        if (!Dashboard.IsAdmin(user))
        {
            return ServiceResult<string>.Fail(ServiceError.Unauthorized);
        }

        string? value = await store.CommentAsync(source.Site, key, id, ct);
        if (value is null)
        {
            return ServiceResult<string>.Fail(ServiceError.MissingEntry);
        }

        return ServiceResult<string>.Success(value);
    }

    /// <summary>Браузер передаёт только ID. Внешний адрес уже получен при импорте с сайта Jira.</summary>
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
        if (entry.Checked > now.AddDays(-1))
        {
            return entry.Image;
        }

        using CancellationTokenSource budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(8));

        Avatar? avatar;
        try
        {
            avatar = await reader.LoadAsync(entry.Url, budget.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            avatar = null;
        }

        await store.CacheAsync(source.Site, id, entry.Url, avatar, now, ct);
        return avatar;
    }
}
