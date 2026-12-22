using EFCoreLibrary.Abstractions.Database;
using EFCoreLibrary.Abstractions.Database.Repository.Base;
using JiraTimeline.Application.Models;
using JiraTimeline.Application.Publishing;
using JiraTimeline.Infrastructure.Storage.Rows;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace JiraTimeline.Infrastructure.Storage;

/// <summary>Ставит изменения профилей в общую пакетную запись EF без загрузки байтов изображений.</summary>
public class ProfileWriter(
    IUnitOfWorkContext<TimelineContext> context,
    IContextQueryRepository<AvatarRow, TimelineContext> avatars,
    IContextCreateItemRepository<AvatarRow, TimelineContext> writer) : IProfileWriter
{
    /// <summary>Сохраняет известный статус при чтении обсуждений и сбрасывает кэш только при смене URL.</summary>
    public async Task StageAsync(string site, IReadOnlyCollection<JiraUser> users, bool fullImport, CancellationToken ct)
    {
        IQueryable<AvatarRow> rows = avatars.Query(asNoTracking: true).Where(row => row.Site == site);
        if (!fullImport)
        {
            string[] ids = users.Select(user => user.AccountId).ToArray();
            rows = rows.Where(row => ids.Contains(row.Id));
        }

        Dictionary<string, AvatarRow> existing = await rows.Select(row => new AvatarRow
        {
            Id = row.Id, Site = row.Site, DisplayName = row.DisplayName, Url = row.Url, Active = row.Active,
            AccountType = row.AccountType
        }).ToDictionaryAsync(row => row.Id, ct);
        List<AvatarRow> added = [];
        foreach (JiraUser user in users)
        {
            if (!existing.TryGetValue(user.AccountId, out AvatarRow? saved))
            {
                added.Add(new AvatarRow
                {
                    Id = user.AccountId, Site = site, DisplayName = user.DisplayName,
                    Url = user.AvatarUrl, Active = user.Active, AccountType = user.AccountType
                });
                continue;
            }

            StageExisting(context, saved, user, fullImport);
        }

        if (added.Count > 0)
        {
            writer.CreateRange(added);
        }
    }

    /// <summary>Отмечает изменённые поля, не записывая ранее не загруженные байты при прежнем адресе.</summary>
    public static void StageExisting(IUnitOfWorkContext<TimelineContext> context, AvatarRow saved, JiraUser user, bool fullImport)
    {
        string? url = user.AvatarUrl;
        if (!fullImport && string.IsNullOrWhiteSpace(url))
        {
            url = saved.Url;
        }

        bool? active = user.Active ?? saved.Active;
        string? accountType = user.AccountType ?? saved.AccountType;
        if (saved.DisplayName == user.DisplayName && saved.Url == url && saved.Active == active
            && saved.AccountType == accountType)
        {
            return;
        }

        EntityEntry<AvatarRow> entry = context.Attach(saved);
        saved.DisplayName = user.DisplayName;
        saved.Active = active;
        saved.AccountType = accountType;
        if (saved.Url != url)
        {
            saved.Url = url;
            saved.Image = null;
            saved.MediaType = null;
            saved.Checked = null;
            saved.Retry = false;
            entry.Property(row => row.Image).IsModified = true;
            entry.Property(row => row.MediaType).IsModified = true;
            entry.Property(row => row.Checked).IsModified = true;
            entry.Property(row => row.Retry).IsModified = true;
        }
    }
}
