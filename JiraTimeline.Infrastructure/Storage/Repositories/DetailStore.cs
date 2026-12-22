using EFCoreLibrary.Abstractions.Database.Repository.Base;
using JiraTimeline.Application;
using JiraTimeline.Application.Models;
using JiraTimeline.Infrastructure.Storage.Rows;
using Microsoft.EntityFrameworkCore;

namespace JiraTimeline.Infrastructure.Storage;

/// <summary>Читает один комментарий или один аватар по требованию.</summary>
public class DetailStore(
    IContextQueryRepository<ImportRow, TimelineContext> imports,
    IContextQueryRepository<ProjectCatalogRow, TimelineContext> catalogs,
    IContextQueryRepository<EntryRow, TimelineContext> entries,
    IContextQueryRepository<AvatarRow, TimelineContext> avatars) : IDetailStore
{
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
    public async Task<bool> UpdateCommentAsync(string site, string key, string id, string previous, string text, CancellationToken ct)
    {
        IQueryable<ImportRow> reports = imports.Query(asNoTracking: true);
        int changed = await entries.Query()
            .Where(entry => entry.Id == id && EF.Property<string>(entry, "IssueKey") == key
                && (entry.Comment ?? "") == previous && reports.Any(report => report.Site == site))
            .ExecuteUpdateAsync(setters => setters.SetProperty(entry => entry.Comment, text), ct);
        return changed == 1;
    }

    /// <inheritdoc />
    public async Task<string?> CommentAsync(string site, string key, string id, CancellationToken ct)
    {
        return await imports.Query(asNoTracking: true)
            .Where(report => report.Site == site)
            .SelectMany(report => report.Issues).Where(issue => issue.Key == key)
            .SelectMany(issue => issue.Entries).Where(entry => entry.Id == id)
            .Select(entry => entry.Comment ?? "").SingleOrDefaultAsync(ct);
    }

    /// <inheritdoc />
    public async Task<AvatarSource?> FindAsync(string site, string id, CancellationToken ct)
    {
        AvatarRow? row = await avatars.Query(asNoTracking: true)
            .SingleOrDefaultAsync(item => item.Site == site && item.Id == id, ct);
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
