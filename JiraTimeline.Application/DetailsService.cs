using System.Security.Claims;
using JiraTimeline.Application.Models;

namespace JiraTimeline.Application;

/// <summary>Проверяет доступ к детальным данным и ограничивает повторные обращения за изображениями.</summary>
public class DetailsService(
    IJiraSource source, IDetailStore store, IAvatarReader reader, TimeProvider clock)
{
    /// <summary>Выдаёт администратору описание открытой редакции без обращения к Jira.</summary>
    public async Task<ServiceResult<IssueDescription>> DescriptionAsync(ClaimsPrincipal user, string key,
        Guid revision, CancellationToken ct)
    {
        if (!Dashboard.IsAdmin(user))
        {
            return ServiceResult<IssueDescription>.Fail(ServiceError.Unauthorized);
        }

        if (string.IsNullOrWhiteSpace(key) || revision == Guid.Empty)
        {
            return ServiceResult<IssueDescription>.Fail(ServiceError.MissingIssue);
        }

        IssueDescription? description = await store.DescriptionAsync(source.Site, key, revision, ct);
        if (description is null)
        {
            return ServiceResult<IssueDescription>.Fail(ServiceError.StaleReport);
        }

        return ServiceResult<IssueDescription>.Success(description);
    }

    /// <summary>Внешний адрес получен при импорте или чтении открытого обсуждения.</summary>
    public async Task<Avatar?> AvatarAsync(ClaimsPrincipal user, string id, CancellationToken ct)
    {
        if (!Dashboard.IsAdmin(user))
        {
            return null;
        }

        return await ReadAvatarAsync(id, false, ct);
    }

    /// <summary>Проверяет срок ещё раз, поскольку адрес или изображение могли измениться в очереди.</summary>
    internal async Task<Avatar?> ReadAvatarAsync(string id, bool refresh, CancellationToken ct)
    {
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

        if (entry.Checked > cutoff || (!refresh && entry.Image is not null))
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
