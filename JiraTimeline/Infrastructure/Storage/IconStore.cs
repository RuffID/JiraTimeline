using EFCoreLibrary.Abstractions.Database.Repository.Base;
using JiraTimeline.Application;
using JiraTimeline.Application.Models;
using JiraTimeline.Infrastructure.Storage.Rows;
using Microsoft.EntityFrameworkCore;

namespace JiraTimeline.Infrastructure.Storage;

/// <summary>Читает и обновляет отдельные иконки без загрузки снимка отчёта.</summary>
public class IconStore(IContextQueryRepository<IconRow, TimelineContext> icons) : IIconStore
{
    /// <inheritdoc />
    public Task<JiraImage?> FindAsync(IconKey key, DateTimeOffset after, CancellationToken ct)
    {
        return ByKey(key)
            .Where(row => row.LoadedAt > after && row.Image != null && row.MediaType != null)
            .Select(row => new JiraImage(row.Image!, row.MediaType!))
            .SingleOrDefaultAsync(ct);
    }

    /// <inheritdoc />
    public async Task SaveAsync(IconKey key, JiraImage image, DateTimeOffset loadedAt, CancellationToken ct)
    {
        await ByKey(key)
            .Where(row => row.LoadedAt == null || row.LoadedAt < loadedAt)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(row => row.Image, image.Bytes)
                .SetProperty(row => row.MediaType, image.MediaType)
                .SetProperty(row => row.LoadedAt, loadedAt), ct);
    }

    /// <summary>Сопоставляет сайт, вид и ID владельца изображения.</summary>
    private IQueryable<IconRow> ByKey(IconKey key)
    {
        return icons.Query().Where(row => row.Site == key.Site && row.Kind == key.Kind && row.Id == key.Id);
    }
}
