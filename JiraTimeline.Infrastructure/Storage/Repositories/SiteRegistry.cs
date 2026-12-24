using EFCoreLibrary.Abstractions.Database.Repository.Base;
using JiraTimeline.Application;
using JiraTimeline.Infrastructure.Storage.Rows;
using Microsoft.EntityFrameworkCore;

namespace JiraTimeline.Infrastructure.Storage;

/// <summary>Готовит привязку и расписание в транзакции запуска.</summary>
public class SiteRegistry(
    IContextQueryRepository<PublicationRow, TimelineContext> publications,
    IContextCreateItemRepository<PublicationRow, TimelineContext> publisher,
    IContextQueryRepository<ImportRow, TimelineContext> imports,
    IContextQueryRepository<ProjectCatalogRow, TimelineContext> catalogs,
    IContextQueryRepository<AvatarRow, TimelineContext> users,
    IContextQueryRepository<IconRow, TimelineContext> icons,
    IContextQueryRepository<ScheduleRow, TimelineContext> schedules,
    IContextCreateItemRepository<ScheduleRow, TimelineContext> scheduleWriter) : ISiteRegistry
{
    /// <inheritdoc />
    public async Task<(string? Bound, List<string> Existing)> ReadAsync(CancellationToken ct)
    {
        string? bound = await publications.Query().Select(row => row.Site).SingleOrDefaultAsync(ct);
        List<string> existing = await imports.Query().Select(row => row.Site)
            .Union(catalogs.Query().Select(row => row.Site))
            .Union(users.Query().Select(row => row.Site))
            .Union(icons.Query().Select(row => row.Site)).ToListAsync(ct);
        if (bound is not null)
        {
            existing.Add(bound);
        }

        return (bound, existing);
    }

    /// <inheritdoc />
    public void Add(string site, Guid version)
    {
        publisher.Create(new PublicationRow { Site = site, Version = version });
    }

    /// <inheritdoc />
    public async Task NormalizeAsync(string site, CancellationToken ct)
    {
        await imports.Query().ExecuteUpdateAsync(setters => setters.SetProperty(row => row.Site, site), ct);
        await catalogs.Query().ExecuteUpdateAsync(setters => setters.SetProperty(row => row.Site, site), ct);
        await users.Query().ExecuteUpdateAsync(setters => setters.SetProperty(row => row.Site, site), ct);
        await icons.Query().ExecuteUpdateAsync(setters => setters.SetProperty(row => row.Site, site), ct);
        await publications.Query().ExecuteUpdateAsync(setters => setters.SetProperty(row => row.Site, site), ct);
    }

    /// <inheritdoc />
    public async Task EnsureScheduleAsync(TimeOnly time, CancellationToken ct)
    {
        if (!await schedules.Query().AnyAsync(ct))
        {
            scheduleWriter.Create(new ScheduleRow { Time = time });
        }
    }
}
