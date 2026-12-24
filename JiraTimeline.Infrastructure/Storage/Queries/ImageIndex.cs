using EFCoreLibrary.Abstractions.Database.Repository.Base;
using JiraTimeline.Application;
using JiraTimeline.Application.Models;
using JiraTimeline.Infrastructure.Storage.Rows;
using Microsoft.EntityFrameworkCore;

namespace JiraTimeline.Infrastructure.Storage;

/// <summary>Выбирает сохранённые версии без чтения содержимого картинок.</summary>
public class ImageIndex(
    IContextQueryRepository<IconRow, TimelineContext> icons,
    IContextQueryRepository<AvatarRow, TimelineContext> avatars,
    IContextQueryRepository<ProjectCatalogRow, TimelineContext> catalogs) : IImageIndex
{
    /// <inheritdoc />
    public async Task<ImageVersions> VersionsAsync(string site, CancellationToken ct)
    {
        IQueryable<IconRow> rows = icons.Query(asNoTracking: true).Where(row => row.Site == site);
        Dictionary<string, string?> projects = await catalogs.Query(asNoTracking: true)
            .Where(catalog => catalog.Site == site)
            .SelectMany(catalog => catalog.Projects)
            .Join(rows.Where(row => row.Kind == IconKind.Project), project => project.Id, icon => icon.Id,
                (project, icon) => new { project.Key, icon.ImageVersion })
            .ToDictionaryAsync(row => row.Key, row => row.ImageVersion, ct);
        Dictionary<string, string?> types = await rows.Where(row => row.Kind == IconKind.IssueType)
            .Select(row => new { row.Id, row.ImageVersion })
            .ToDictionaryAsync(row => row.Id, row => row.ImageVersion, ct);
        Dictionary<string, string?> people = await avatars.Query(asNoTracking: true)
            .Where(row => row.Site == site && row.Checked != null && row.Url != null)
            .Select(row => new { row.Id, row.ImageVersion })
            .ToDictionaryAsync(row => row.Id, row => row.ImageVersion, ct);

        return new ImageVersions(projects, types, people);
    }

    /// <inheritdoc />
    public async Task<ImageRefreshBatch> DueAsync(string site, DateTimeOffset iconsBefore, DateTimeOffset avatarsBefore,
        DateTimeOffset retryBefore, CancellationToken ct)
    {
        List<IconKey> keys = await icons.Query(asNoTracking: true)
            .Where(row => row.Site == site && row.LoadedAt <= iconsBefore)
            .OrderBy(row => row.LoadedAt)
            .Select(row => new IconKey(row.Site, row.Kind, row.Id)).ToListAsync(ct);
        List<string> people = await avatars.Query(asNoTracking: true)
            .Where(row => row.Site == site && row.Url != null)
            .Where(row => row.Checked <= avatarsBefore || row.Retry && row.Checked <= retryBefore)
            .OrderBy(row => row.Checked)
            .Select(row => row.Id).ToListAsync(ct);

        return new ImageRefreshBatch(keys, people);
    }
}
