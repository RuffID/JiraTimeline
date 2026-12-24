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
    /// <inheritdoc />
    public Task<Dictionary<string, StoredProfile>> ReadAsync(string site, string[]? ids, CancellationToken ct)
    {
        IQueryable<AvatarRow> rows = avatars.Query(asNoTracking: true).Where(row => row.Site == site);
        if (ids is not null)
        {
            rows = rows.Where(row => ids.Contains(row.Id));
        }

        return rows.Select(row => new StoredProfile(row.Id, row.DisplayName, row.Url, row.Active, row.AccountType))
            .ToDictionaryAsync(profile => profile.AccountId, ct);
    }

    /// <inheritdoc />
    public void Add(string site, IReadOnlyList<JiraUser> users)
    {
        writer.CreateRange(users.Select(user => new AvatarRow
        {
            Id = user.AccountId, Site = site, DisplayName = user.DisplayName,
            Url = user.AvatarUrl, Active = user.Active, AccountType = user.AccountType
        }).ToList());
    }

    /// <inheritdoc />
    public void Update(string site, StoredProfile original, JiraUser user)
    {
        if (original.DisplayName == user.DisplayName && original.AvatarUrl == user.AvatarUrl
            && original.Active == user.Active && original.AccountType == user.AccountType)
        {
            return;
        }

        AvatarRow saved = new()
        {
            Id = original.AccountId, Site = site, DisplayName = original.DisplayName,
            Url = original.AvatarUrl, Active = original.Active, AccountType = original.AccountType
        };
        EntityEntry<AvatarRow> entry = context.Attach(saved);
        saved.DisplayName = user.DisplayName;
        saved.Active = user.Active;
        saved.AccountType = user.AccountType;
        if (saved.Url != user.AvatarUrl)
        {
            saved.Url = user.AvatarUrl;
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
