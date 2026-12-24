using EFCoreLibrary.Abstractions.Database.Repository.Base;
using JiraTimeline.Application;
using JiraTimeline.Application.Models;
using JiraTimeline.Infrastructure.Storage.Rows;
using Microsoft.EntityFrameworkCore;

namespace JiraTimeline.Infrastructure.Storage;

/// <summary>Проверяет владельцев изображений и хранит аватары.</summary>
public class DetailStore(
    IContextQueryRepository<ImportRow, TimelineContext> imports,
    IContextQueryRepository<ProjectCatalogRow, TimelineContext> catalogs,
    IContextGetItemByPredicateRepository<AvatarRow, TimelineContext> reader,
    IContextQueryRepository<AvatarRow, TimelineContext> avatars) : IDetailStore
{
    /// <inheritdoc />
    public async Task<IssueDescription?> DescriptionAsync(string site, string key, Guid revision, CancellationToken ct)
    {
        IssueContent? content = await imports.Query(asNoTracking: true)
            .Where(report => report.Site == site)
            .SelectMany(report => report.Issues)
            .Where(issue => issue.Key == key && issue.ContentRevision == revision)
            .Select(issue => issue.Content)
            .SingleOrDefaultAsync(ct);

        return content is null ? null : new IssueDescription(content.Description);
    }

    /// <inheritdoc />
    public Task<bool> HasIssueAsync(string site, string key, CancellationToken ct)
    {
        return imports.Query(asNoTracking: true)
            .AnyAsync(report => report.Site == site && report.Issues.Any(issue => issue.Key == key), ct);
    }

    /// <inheritdoc />
    public Task<bool> HasTypeAsync(string site, string id, CancellationToken ct)
    {
        return imports.Query(asNoTracking: true)
            .AnyAsync(report => report.Site == site && report.Issues.Any(issue => issue.TypeId == id), ct);
    }

    /// <inheritdoc />
    public Task<string?> ProjectIdAsync(string site, string key, CancellationToken ct)
    {
        return catalogs.Query(asNoTracking: true)
            .Where(catalog => catalog.Site == site)
            .SelectMany(catalog => catalog.Projects)
            .Where(project => project.Key == key)
            .Select(project => project.Id)
            .SingleOrDefaultAsync(ct);
    }

    /// <inheritdoc />
    public async Task<AvatarSource?> FindAsync(string site, string id, CancellationToken ct)
    {
        AvatarRow? row = await reader.GetItemByPredicateAsync(item => item.Site == site && item.Id == id,
            asNoTracking: true, ct: ct);
        if (string.IsNullOrWhiteSpace(row?.Url))
        {
            return null;
        }

        Avatar? avatar = null;
        if (row.Image is not null && row.MediaType is not null)
        {
            avatar = new Avatar(row.Image, row.MediaType);
        }

        return new AvatarSource(row.Url, avatar, row.Checked, row.Retry);
    }

    /// <inheritdoc />
    public async Task CacheAsync(string site, string id, string url, AvatarDownload result, DateTimeOffset now, CancellationToken ct)
    {
        IQueryable<AvatarRow> current = avatars.Query()
            .Where(row => row.Id == id && row.Site == site && row.Url == url)
            .Where(row => row.Checked == null || row.Checked < now);
        if (result.Retry)
        {
            await current.ExecuteUpdateAsync(setters => setters
                .SetProperty(row => row.Checked, now).SetProperty(row => row.Retry, true), ct);
            return;
        }

        byte[]? bytes = result.Image?.Bytes;
        string? type = result.Image?.MediaType;
        await current.ExecuteUpdateAsync(setters => setters.SetProperty(row => row.Image, bytes)
            .SetProperty(row => row.MediaType, type).SetProperty(row => row.Checked, now)
            .SetProperty(row => row.Retry, false), ct);
    }
}
