using EFCoreLibrary.Abstractions.Database;
using EFCoreLibrary.Abstractions.Database.Repository.Base;
using JiraTimeline.Application.Models;
using JiraTimeline.Infrastructure.Storage.Rows;
using Microsoft.EntityFrameworkCore;

namespace JiraTimeline.Infrastructure.Storage;

/// <summary>Применяет различия внутри задачи без повторной записи неизменённых списаний.</summary>
public class IssueDeltaWriter(
    IUnitOfWorkContext<TimelineContext> context,
    IContextQueryRepository<ImportRow, TimelineContext> imports,
    IContextCreateItemRepository<IssueRow, TimelineContext> writer)
{
    /// <summary>Освобождает старые ключи до вставки перенесённых задач и списаний в общей транзакции.</summary>
    public async Task StageAsync(string site, IReadOnlyList<Issue> originals,
        IReadOnlyList<IssueRow> incoming, CancellationToken ct)
    {
        Dictionary<string, IssueRow> added = incoming.ToDictionary(row => row.Key);
        List<string> removed = [];
        List<string> removedLogs = [];
        foreach (Issue original in originals)
        {
            if (!added.TryGetValue(original.Key, out IssueRow? next) || next.JiraId != original.JiraId)
            {
                removed.Add(original.Key);
                continue;
            }

            added.Remove(original.Key);
            StageExisting(ReportWriter.ToRow(original), next, removedLogs);
        }

        IQueryable<IssueRow> issues = imports.Query().Where(row => row.Site == site).SelectMany(row => row.Issues);
        if (removed.Count > 0)
        {
            int count = await issues.Where(row => removed.Contains(row.Key)).ExecuteDeleteAsync(ct);
            if (count != removed.Count)
            {
                throw new DbUpdateConcurrencyException("Состав изменённых задач устарел.");
            }
        }

        if (removedLogs.Count > 0)
        {
            int count = await issues.SelectMany(issue => issue.Entries)
                .Where(row => removedLogs.Contains(row.Id)).ExecuteDeleteAsync(ct);
            if (count != removedLogs.Count)
            {
                throw new DbUpdateConcurrencyException("Состав изменённых списаний устарел.");
            }
        }

        if (added.Count > 0)
        {
            writer.CreateRange(added.Values.ToList());
        }
    }

    /// <summary>Сравнивает поля с исходными значениями, чтобы не затирать параллельные обновления текста.</summary>
    private void StageExisting(IssueRow saved, IssueRow next, List<string> removed)
    {
        Dictionary<string, EntryRow> pending = next.Entries.ToDictionary(row => row.Id);
        removed.AddRange(saved.Entries.Where(row => !pending.ContainsKey(row.Id)).Select(row => row.Id));
        saved.Entries.RemoveAll(row => !pending.ContainsKey(row.Id));
        context.Attach(saved).CurrentValues.SetValues(next);
        foreach (EntryRow log in saved.Entries)
        {
            context.Attach(log).CurrentValues.SetValues(pending[log.Id]);
            pending.Remove(log.Id);
        }

        saved.Entries.AddRange(pending.Values);
    }
}
