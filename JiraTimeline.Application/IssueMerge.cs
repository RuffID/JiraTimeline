using System.Text.Json;
using JiraTimeline.Application.Models;

namespace JiraTimeline.Application;

/// <summary>Сводит карточки и независимые изменения списаний, включая переносы между задачами.</summary>
internal static class IssueMerge
{
    /// <summary>Возвращает только фактические изменения. Новая задача получает всю историю.</summary>
    public static async Task<(List<Issue> Issues, List<Issue> Originals)> ApplyAsync(JiraChanges changes,
        List<Issue> existing, IJiraSource source, CancellationToken ct)
    {
        Dictionary<string, Issue> pending = changes.Issues.ToDictionary(issue => issue.JiraId!);
        HashSet<string> changedIds = changes.Worklogs.Values.SelectMany(items => items)
            .Select(log => log.Id).ToHashSet();
        changedIds.UnionWith(changes.Deleted);
        List<Issue> result = [];
        List<Issue> originals = [];
        foreach (Issue saved in existing)
        {
            string id = saved.JiraId ?? throw SyncFailure.Invalid("Нет постоянного ID задачи.", saved.Key);
            pending.Remove(id, out Issue? header);
            List<TimeEntry> logs = saved.Entries.Where(entry => !changedIds.Contains(entry.Id)).ToList();
            if (changes.Worklogs.TryGetValue(id, out List<TimeEntry>? updated))
            {
                logs.AddRange(updated);
            }

            Issue merged = (header ?? saved) with { Entries = logs };
            if (!SameContent(saved, merged))
            {
                originals.Add(saved);
                result.Add(merged);
            }
        }

        List<Issue> deferred = [];
        foreach (Issue issue in pending.Values)
        {
            try
            {
                List<TimeEntry> logs = await source.EntriesAsync(issue.JiraId!, ct);
                result.Add(issue with { Entries = logs });
            }
            catch (InvalidDataException failure) when (SyncFailure.CanDefer(failure))
            {
                ct.ThrowIfCancellationRequested();
                deferred.Add(issue);
            }
            catch (Exception failure) when (!ct.IsCancellationRequested)
            {
                SyncFailure.SetIssue(failure, issue.Key, issue.JiraId);
                throw;
            }
        }

        foreach (Issue issue in deferred)
        {
            ct.ThrowIfCancellationRequested();
            result.Add(await source.ReadIssueAsync(issue.Key, issue.JiraId, ct));
        }

        return (result, originals);
    }

    /// <summary>Не создаёт повторную публикацию из-за перекрытия интервалов и служебных полей профиля.</summary>
    internal static bool SameContent(Issue saved, Issue merged)
    {
        Issue comparable = merged with
        {
            Entries = saved.Entries,
            Content = saved.Content,
            History = saved.History,
            AssigneeAvatarUrl = null,
            AssigneeAccountType = null
        };
        if (saved != comparable || saved.Entries.Count != merged.Entries.Count
            || !SameHistory(saved.History, merged.History)
            || !SameDocument(saved.Content, merged.Content))
        {
            return false;
        }

        Dictionary<string, TimeEntry> original = saved.Entries.ToDictionary(entry => entry.Id);
        return merged.Entries.All(entry => original.TryGetValue(entry.Id, out TimeEntry? prior)
            && prior.Started == entry.Started && prior.Seconds == entry.Seconds
            && prior.AuthorId == entry.AuthorId && prior.Author == entry.Author
            && SameDocument(prior.Note, entry.Note));
    }

    /// <summary>Новое время чтения того же журнала само по себе не меняет версию отчёта.</summary>
    private static bool SameHistory(StatusHistory? left, StatusHistory? right)
    {
        return ReferenceEquals(left, right) || left is not null && right is not null
            && left.Changes.SequenceEqual(right.Changes);
    }

    /// <summary>Сравнивает вложенные документы по значениям, независимо от порядка ключей после jsonb.</summary>
    private static bool SameDocument<T>(T? left, T? right) where T : class
    {
        return ReferenceEquals(left, right) || JsonElement.DeepEquals(
            JsonSerializer.SerializeToElement(left), JsonSerializer.SerializeToElement(right));
    }
}
