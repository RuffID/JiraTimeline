using System.Security.Claims;
using JiraTimeline.Application.Models;

namespace JiraTimeline.Application;

/// <summary>Единая проверка доступа к данным и операциям администратора.</summary>
public class Dashboard(IReportStore store, IJiraSource source, SyncQueue queue)
{
    /// <summary>Возвращает снимок сразу и запускает загрузку справочника только при промахе кэша.</summary>
    public async Task<ServiceResult<Report>> ReadAsync(ClaimsPrincipal user, CancellationToken ct, ReportWindow? window = null)
    {
        if (!IsAdmin(user))
        {
            return ServiceResult<Report>.Fail(ServiceError.Unauthorized);
        }

        if (window is not null && (window.Offset < 0 || window.Start >= window.End || window.Done && window.Created))
        {
            return ServiceResult<Report>.Fail(ServiceError.InvalidRange);
        }

        Report report = await store.LoadAsync(source.Site, ct, window);
        if (window is { Offset: > 0 } && report.Version != window.Version)
        {
            return ServiceResult<Report>.Fail(ServiceError.StaleReport);
        }

        if (report.Projects is null && (window is null || window.Offset == 0))
        {
            // Если импорт уже запущен, он сам опубликует справочник. Вторую загрузку не ставим.
            queue.Start(projectsOnly: true);
        }

        return ServiceResult<Report>.Success(report);
    }

    /// <summary>Разрешает администратору запрос страницы полного справочника.</summary>
    public async Task<ServiceResult<CatalogPage>> CatalogAsync(ClaimsPrincipal user, string kind, string? search,
        int offset, Guid version, CancellationToken ct)
    {
        if (!IsAdmin(user))
        {
            return ServiceResult<CatalogPage>.Fail(ServiceError.Unauthorized);
        }

        if (offset < 0 || kind is not ("user" or "log" or "issue"))
        {
            return ServiceResult<CatalogPage>.Fail(ServiceError.InvalidRange);
        }

        CatalogPage page = await store.CatalogAsync(source.Site, kind, search?.Trim() ?? "", offset, ct);
        if (await store.VersionAsync(source.Site, ct) != version)
        {
            return ServiceResult<CatalogPage>.Fail(ServiceError.StaleReport);
        }

        return ServiceResult<CatalogPage>.Success(page);
    }

    /// <summary>Запускает загрузку независимо от времени жизни вкладки.</summary>
    public ServiceResult<SyncState> Start(ClaimsPrincipal user, bool full = false)
    {
        if (!IsAdmin(user))
        {
            return ServiceResult<SyncState>.Fail(ServiceError.Unauthorized);
        }

        return queue.Start(full: full);
    }

    /// <summary>Принимает только задачу из отчёта, который открыт у администратора.</summary>
    public async Task<ServiceResult<SyncState>> RefreshIssueAsync(ClaimsPrincipal user, string key, Guid version,
        CancellationToken ct)
    {
        if (!IsAdmin(user))
        {
            return ServiceResult<SyncState>.Fail(ServiceError.Unauthorized);
        }

        if (string.IsNullOrWhiteSpace(key))
        {
            return ServiceResult<SyncState>.Fail(ServiceError.MissingIssue);
        }

        Issue? issue = await store.IssueAsync(source.Site, key, ct);
        if (version == Guid.Empty || version != await store.VersionAsync(source.Site, ct))
        {
            return ServiceResult<SyncState>.Fail(ServiceError.StaleReport);
        }

        if (issue is null)
        {
            return ServiceResult<SyncState>.Fail(ServiceError.MissingIssue);
        }

        return queue.Start(issueRefresh: new IssueRefresh(issue, version));
    }

    /// <summary>Читает счётчик без повторной передачи задач.</summary>
    public ServiceResult<SyncState> Status(ClaimsPrincipal user)
    {
        if (!IsAdmin(user))
        {
            return ServiceResult<SyncState>.Fail(ServiceError.Unauthorized);
        }

        return ServiceResult<SyncState>.Success(queue.Current());
    }

    /// <summary>Доверяет только установленной сервером личности Bootstrap.</summary>
    public static bool IsAdmin(ClaimsPrincipal user)
    {
        return user.Identity?.IsAuthenticated == true && user.HasClaim(ClaimTypes.NameIdentifier, "bootstrap");
    }

    /// <summary>Разделяет версию зафиксированных данных и состояние последнего задания.</summary>
    public async Task<ServiceResult<SyncState>> StatusAsync(ClaimsPrincipal user, CancellationToken ct)
    {
        ServiceResult<SyncState> state = Status(user);
        if (state.Data is null)
        {
            return state;
        }

        Guid version = await store.VersionAsync(source.Site, ct);
        return ServiceResult<SyncState>.Success(state.Data with { Version = version });
    }

    /// <summary>Проверяет администратора и подтверждённую в браузере версию.</summary>
    public async Task<ServiceResult<SyncState>> RestoreAsync(ClaimsPrincipal user, Guid version, CancellationToken ct)
    {
        if (!IsAdmin(user))
        {
            return ServiceResult<SyncState>.Fail(ServiceError.Unauthorized);
        }

        if (version == Guid.Empty || version != await store.VersionAsync(source.Site, ct))
        {
            return ServiceResult<SyncState>.Fail(ServiceError.StaleReport);
        }

        return queue.Start(restoreVersion: version);
    }
}
