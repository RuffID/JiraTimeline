using System.Security.Claims;
using JiraTimeline.Application.Models;

namespace JiraTimeline.Application;

/// <summary>Единая проверка доступа к данным и операциям администратора.</summary>
public class Dashboard(IReportStore store, IJiraSource source, SyncQueue queue)
{
    /// <summary>Возвращает снимок сразу и запускает загрузку справочника только при промахе кэша.</summary>
    public async Task<ServiceResult<Report>> ReadAsync(ClaimsPrincipal user, CancellationToken ct)
    {
        if (!IsAdmin(user))
        {
            return ServiceResult<Report>.Fail(ServiceError.Unauthorized);
        }

        Report report = await store.LoadAsync(source.Site, ct);
        if (report.Projects is null)
        {
            // Если импорт уже запущен, он сам опубликует справочник. Вторую загрузку не ставим.
            queue.Start(projectsOnly: true);
        }

        return ServiceResult<Report>.Success(report);
    }

    /// <summary>Запускает загрузку независимо от времени жизни вкладки.</summary>
    public ServiceResult<SyncState> Start(ClaimsPrincipal user)
    {
        if (!IsAdmin(user))
        {
            return ServiceResult<SyncState>.Fail(ServiceError.Unauthorized);
        }

        return queue.Start();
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
}
