using EFCoreLibrary.Abstractions.Database;
using EFCoreLibrary.Abstractions.Database.Repository.Base;
using JiraTimeline.Infrastructure.Storage.Rows;
using Microsoft.EntityFrameworkCore;

namespace JiraTimeline.Infrastructure.Storage;

/// <summary>Привязывает базу до старта очереди. Непустую базу другого сайта не изменяет.</summary>
public class SiteBinding(
    IContextQueryRepository<PublicationRow, TimelineContext> publications,
    IContextCreateItemRepository<PublicationRow, TimelineContext> publisher,
    IContextQueryRepository<ImportRow, TimelineContext> imports,
    IContextQueryRepository<ProjectCatalogRow, TimelineContext> catalogs,
    IContextQueryRepository<AvatarRow, TimelineContext> users,
    IContextQueryRepository<IconRow, TimelineContext> icons,
    IContextQueryRepository<ScheduleRow, TimelineContext> schedules,
    IContextCreateItemRepository<ScheduleRow, TimelineContext> scheduleWriter,
    IUnitOfWorkContext<TimelineContext> unit)
{
    /// <summary>Сверяет также данные старых установок, ещё не имеющих отдельной привязки.</summary>
    public async Task InitializeAsync(string site, CancellationToken ct)
    {
        await using var transaction = await unit.Database.BeginTransactionAsync(ct);
        string? bound = await publications.Query().Select(row => row.Site).SingleOrDefaultAsync(ct);
        List<string> existing = await imports.Query().Select(row => row.Site)
            .Union(catalogs.Query().Select(row => row.Site))
            .Union(users.Query().Select(row => row.Site))
            .Union(icons.Query().Select(row => row.Site)).ToListAsync(ct);
        if (bound is not null)
        {
            existing.Add(bound);
        }

        EnsureSameSite(site, existing);
        if (bound is null)
        {
            publisher.Create(new PublicationRow { Site = site, Version = Guid.NewGuid() });
        }

        if (existing.Any(value => value != site))
        {
            await imports.Query().ExecuteUpdateAsync(setters => setters.SetProperty(row => row.Site, site), ct);
            await catalogs.Query().ExecuteUpdateAsync(setters => setters.SetProperty(row => row.Site, site), ct);
            await users.Query().ExecuteUpdateAsync(setters => setters.SetProperty(row => row.Site, site), ct);
            await icons.Query().ExecuteUpdateAsync(setters => setters.SetProperty(row => row.Site, site), ct);
            await publications.Query().ExecuteUpdateAsync(setters => setters.SetProperty(row => row.Site, site), ct);
        }

        if (!await schedules.Query().AnyAsync(ct))
        {
            scheduleWriter.Create(new ScheduleRow { Time = new TimeOnly(3, 0) });
        }

        await unit.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    /// <summary>Регистр имени узла не влияет на принадлежность данных.</summary>
    public static void EnsureSameSite(string site, IEnumerable<string> existing)
    {
        if (existing.Any(value => !string.Equals(site, value, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException("Смена Jira.Site для существующей базы запрещена. Верните прежний адрес или используйте другую базу.");
        }
    }
}
