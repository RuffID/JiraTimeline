using System.Text.Json;
using HttpClientLibrary.Abstractions;
using JiraTimeline.Application;
using JiraTimeline.Application.Models;
using static JiraTimeline.Infrastructure.Jira.JiraReader;

namespace JiraTimeline.Infrastructure.Jira;

/// <summary>Читает все списания задачи, изолируя записи каждой попытки.</summary>
internal sealed class WorklogReader(IHttpApiClient client, ILogger? logger)
{
    /// <summary>При повторе всегда обращается к первой странице ресурса worklog.</summary>
    public Task<List<TimeEntry>> ReadAsync(string issueId, JsonElement fields, CancellationToken ct)
    {
        return JiraPageChange.ReadAsync(first => ReadPagesAsync(issueId, fields, first, ct), logger, ct);
    }

    /// <summary>Использует вложенную первую страницу и догружает только недостающие записи.</summary>
    private async Task<List<TimeEntry>> ReadPagesAsync(
        string issueId, JsonElement fields, bool useEmbedded, CancellationToken ct)
    {
        List<TimeEntry> entries = [];
        HashSet<string> seen = [];
        int? total = null;

        while (true)
        {
            JsonElement page;
            if (useEmbedded && entries.Count == 0 && fields.ValueKind == JsonValueKind.Object
                && fields.TryGetProperty("worklog", out JsonElement embedded)
                && embedded.ValueKind == JsonValueKind.Object)
            {
                page = embedded;
            }
            else
            {
                string resource = $"issue/{Uri.EscapeDataString(issueId)}/worklog?startAt={entries.Count}&maxResults=100";
                page = await client.GetAsync<JsonElement>(resource, null, ct);
            }

            int start = entries.Count;
            total = JiraPageChange.Check(page, start, total, issueId, "Набор списаний изменился во время загрузки.");

            foreach (JsonElement log in page.GetProperty("worklogs").EnumerateArray())
            {
                if (log.TryGetProperty("issueId", out JsonElement owner) && owner.GetString() != issueId)
                {
                    throw SyncFailure.Invalid("Списание принадлежит другой задаче.");
                }

                string id = Required(log, "id");
                if (!seen.Add(id))
                {
                    throw SyncFailure.Invalid("Повторное списание.");
                }

                entries.Add(ParseEntry(log, id));
            }

            if (entries.Count == total)
            {
                return entries;
            }

            if (entries.Count == start || entries.Count > total)
            {
                throw SyncFailure.Invalid("Неполная страница списаний.");
            }
        }
    }
}
