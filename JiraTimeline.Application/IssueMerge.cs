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
            string id = saved.JiraId ?? throw new InvalidDataException("Нет постоянного ID задачи.");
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

        foreach (Issue issue in pending.Values)
        {
            List<TimeEntry> logs = await source.EntriesAsync(issue.JiraId!, ct);
            result.Add(issue with { Entries = logs });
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
            AssigneeAvatarUrl = null,
            AssigneeAccountType = null
        };
        if (saved != comparable || saved.Entries.Count != merged.Entries.Count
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

    /// <summary>Сравнивает вложенные документы по значениям, независимо от порядка ключей после jsonb.</summary>
    private static bool SameDocument<T>(T? left, T? right) where T : class
    {
        return ReferenceEquals(left, right) || JsonElement.DeepEquals(
            JsonSerializer.SerializeToElement(left), JsonSerializer.SerializeToElement(right));
    }
}
