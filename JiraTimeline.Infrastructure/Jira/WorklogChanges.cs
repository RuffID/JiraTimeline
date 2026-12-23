using System.Globalization;
using System.Text.Json;
using HttpClientLibrary.Abstractions;
using JiraTimeline.Application;
using JiraTimeline.Application.Models;

namespace JiraTimeline.Infrastructure.Jira;

/// <summary>Читает независимые журналы Jira и запрашивает содержимое только изменённых списаний.</summary>
internal class WorklogChanges(IHttpApiClient client)
{
    private const int BATCH_SIZE = 1000;

    /// <summary>Удаление имеет приоритет при пересечении двух журналов за один интервал.</summary>
    public async Task<JiraChanges> ReadAsync(DateTimeOffset since, List<Issue> issues, CancellationToken ct)
    {
        long start = since.ToUnixTimeMilliseconds();
        HashSet<long> changed = await IdsAsync("updated", start, ct);
        HashSet<long> deleted = await IdsAsync("deleted", start, ct);
        changed.ExceptWith(deleted);
        Dictionary<string, List<TimeEntry>> logs = [];

        foreach (long[] ids in changed.Chunk(BATCH_SIZE))
        {
            Dictionary<string, long[]> request = new() { ["ids"] = ids };
            JsonElement page = await client.PostAsync<Dictionary<string, long[]>, JsonElement>(
                "worklog/list", request, "application/json", null, ct);
            HashSet<string> expected = ids.Select(id => id.ToString(CultureInfo.InvariantCulture)).ToHashSet();
            foreach (JsonElement row in page.EnumerateArray())
            {
                string? parent = row.GetProperty("issueId").GetString();
                string? id = row.GetProperty("id").GetString();
                if (string.IsNullOrWhiteSpace(parent) || string.IsNullOrWhiteSpace(id) || !expected.Remove(id))
                {
                    throw SyncFailure.Invalid("Некорректный ответ списка изменений Jira.");
                }

                if (!logs.TryGetValue(parent, out List<TimeEntry>? entries))
                {
                    entries = [];
                    logs.Add(parent, entries);
                }

                try
                {
                    entries.Add(JiraReader.ParseEntry(row, id));
                }
                catch (Exception failure) when (!ct.IsCancellationRequested)
                {
                    Issue? issue = issues.Find(item => item.JiraId == parent);
                    SyncFailure.SetIssue(failure, issue?.Key, parent);
                    throw;
                }
            }

            if (expected.Count != 0)
            {
                throw SyncFailure.Invalid("Jira вернула неполный набор изменённых списаний.");
            }
        }

        return new JiraChanges(issues, logs,
            deleted.Select(id => id.ToString(CultureInfo.InvariantCulture)).ToHashSet());
    }

    /// <summary>Продолжает чтение с until на том же сайте, не переходя по внешним URL из ответа.</summary>
    private async Task<HashSet<long>> IdsAsync(string kind, long since, CancellationToken ct)
    {
        HashSet<long> ids = [];
        while (true)
        {
            string path = FormattableString.Invariant($"worklog/{kind}?since={since}");
            JsonElement page = await client.GetAsync<JsonElement>(path, null, ct);
            foreach (JsonElement item in page.GetProperty("values").EnumerateArray())
            {
                long id = item.GetProperty("worklogId").GetInt64();
                if (id <= 0)
                {
                    throw SyncFailure.Invalid("Нет ID изменённого списания.");
                }

                ids.Add(id);
            }

            if (page.GetProperty("lastPage").GetBoolean())
            {
                return ids;
            }

            long next = page.GetProperty("until").GetInt64();
            if (next <= since)
            {
                throw SyncFailure.Invalid("Курсор изменений списаний не продвинулся.");
            }

            since = next;
        }
    }
}
