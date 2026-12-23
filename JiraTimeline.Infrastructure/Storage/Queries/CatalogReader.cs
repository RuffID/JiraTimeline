using EFCoreLibrary.Abstractions.Database.Repository.Base;
using JiraTimeline.Application.Models;
using JiraTimeline.Infrastructure.Storage.Rows;
using Microsoft.EntityFrameworkCore;

namespace JiraTimeline.Infrastructure.Storage;

/// <summary>Вычисляет варианты фильтров на сервере и выдаёт большие списки по запросу.</summary>
public class CatalogReader(
    IContextQueryRepository<ImportRow, TimelineContext> imports,
    IContextQueryRepository<AvatarRow, TimelineContext> profiles)
{
    private const int PAGE_SIZE = 60;

    /// <summary>Сводит участие каждого человека по всему снимку без выгрузки каждой записи.</summary>
    public async Task<ReportIndex> IndexAsync(string site, CancellationToken ct)
    {
        IQueryable<IssueRow> tasks = Tasks(site);
        IQueryable<AvatarRow> users = profiles.Query(asNoTracking: true).Where(row => row.Site == site);
        var assigned = await tasks.GroupBy(task => task.AssigneeId)
            .Select(group => new { Id = group.Key, Name = group.Max(task => task.Assignee), Count = group.Count() })
            .ToListAsync(ct);
        var authors = await tasks.SelectMany(task => task.Entries).GroupBy(entry => entry.AuthorId)
            .Select(group => new { Id = group.Key, Name = group.Max(entry => entry.Author), Count = group.Count() })
            .ToListAsync(ct);
        Dictionary<string, Participant> people = [];
        foreach (var item in assigned.Where(item => item.Id.Length > 0))
        {
            people.Add(item.Id, new Participant(item.Id, item.Name!, item.Count, 0, null));
        }

        foreach (var item in authors)
        {
            int count = people.GetValueOrDefault(item.Id)?.Assigned ?? 0;
            people[item.Id] = new Participant(item.Id, item.Name!, count, item.Count, null);
        }

        string[] ids = people.Keys.ToArray();
        var participants = await users.Where(row => ids.Contains(row.Id))
            .Select(row => new { row.Id, row.Active, HasAvatar = !string.IsNullOrWhiteSpace(row.Url) })
            .ToListAsync(ct);
        foreach (var item in participants)
        {
            people[item.Id] = people[item.Id] with { Active = item.Active, HasAvatar = item.HasAvatar };
        }

        List<IssueLabels> labels = await tasks.Select(task => new IssueLabels(task.Type, task.TypeId,
            task.Priority, task.PriorityColor, task.Status, task.StatusColor, task.StatusId)).Distinct().ToListAsync(ct);
        return new ReportIndex(assigned.Sum(item => item.Count), authors.Sum(item => item.Count),
            await People(site).CountAsync(ct), assigned.Any(item => item.Id == ""), people.Values.ToList(), labels);
    }

    /// <summary>Сортирует и ограничивает строки до проекции в контракт ответа.</summary>
    public async Task<CatalogPage> PageAsync(string site, string kind, string search, int offset, CancellationToken ct)
    {
        string query = search.ToLowerInvariant();
        IQueryable<IssueRow> tasks = Tasks(site);
        if (kind == "user")
        {
            IQueryable<AvatarRow> users = People(site);
            if (query.Length > 0)
            {
                users = users.Where(row => (row.DisplayName ?? row.Id).ToLower().Contains(query));
            }

            return new CatalogPage(await users.CountAsync(ct), await users.OrderBy(row => row.DisplayName)
                .ThenBy(row => row.Id).Skip(offset).Take(PAGE_SIZE)
                .Select(row => new CatalogItem(row.Id, row.DisplayName ?? row.Id, null, null, null, null,
                    null, null, 0, row.Active)).ToListAsync(ct));
        }

        if (kind == "log")
        {
            var logs = tasks.SelectMany(task => task.Entries, (task, entry) => new { task.Key, Entry = entry });
            if (query.Length > 0)
            {
                logs = logs.Where(row => row.Key.ToLower().Contains(query) || row.Entry.Author.ToLower().Contains(query));
            }

            return new CatalogPage(await logs.CountAsync(ct), await logs.OrderByDescending(row => row.Entry.Started)
                .ThenBy(row => row.Entry.Id).Skip(offset).Take(PAGE_SIZE)
                .Select(row => new CatalogItem(row.Key, row.Entry.Author, null, null, null, null,
                    row.Entry.AuthorId, row.Entry.Started, row.Entry.Seconds, null)).ToListAsync(ct));
        }

        if (query.Length > 0)
        {
            tasks = tasks.Where(row => row.Key.ToLower().Contains(query) || row.Summary.ToLower().Contains(query));
        }

        return new CatalogPage(await tasks.CountAsync(ct), await tasks.OrderBy(row => row.Key).Skip(offset)
            .Take(PAGE_SIZE).Select(row => new CatalogItem(row.Key, row.Summary, row.TypeId, row.Type,
                row.Status, row.StatusColor, null, null, 0, null)).ToListAsync(ct));
    }

    /// <summary>В справочнике показываем только личные аккаунты Jira и клиентов Service Management.</summary>
    private IQueryable<AvatarRow> People(string site)
    {
        return profiles.Query(asNoTracking: true).Where(row => row.Site == site)
            .Where(row => row.AccountType == "atlassian" || row.AccountType == "customer");
    }

    /// <summary>Ограничивает все выборки привязанным сайтом.</summary>
    private IQueryable<IssueRow> Tasks(string site)
    {
        return imports.Query(asNoTracking: true).Where(row => row.Site == site).SelectMany(row => row.Issues);
    }
}
