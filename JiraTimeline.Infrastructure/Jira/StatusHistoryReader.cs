using System.Text.Json;
using HttpClientLibrary.Abstractions;
using JiraTimeline.Application;
using JiraTimeline.Application.Models;
using static JiraTimeline.Infrastructure.Jira.JiraReader;

namespace JiraTimeline.Infrastructure.Jira;

/// <summary>Читает все страницы журнала, сохраняя только переходы и один справочник на проход.</summary>
internal sealed class StatusHistoryReader(IHttpApiClient client, IssueRequests requests, TimeProvider clock, ILogger? logger)
{
    private Dictionary<string, StatusValue>? _statuses;

    /// <summary>Сверяет смещения, полноту и порядок, не переходя по адресам из ответа Jira.</summary>
    public Task<StatusHistory> ReadAsync(string id, Issue issue, CancellationToken ct)
    {
        return JiraPageChange.ReadAsync(_ => ReadPagesAsync(id, issue, ct), logger, ct);
    }

    /// <summary>На каждой попытке собирает журнал от первой записи до текущего статуса.</summary>
    private async Task<StatusHistory> ReadPagesAsync(string id, Issue issue, CancellationToken ct)
    {
        string path = $"issue/{Uri.EscapeDataString(id)}/changelog";
        HashSet<string> seen = [];
        List<StatusChange> changes = [];
        int? total = null;
        while (true)
        {
            int start = seen.Count;
            JsonElement page = await requests.GetAsync($"{path}?startAt={start}&maxResults=100", id, "changelog", ct);
            total = JiraPageChange.Check(page, start, total, id, "Журнал Jira изменился во время загрузки.");

            foreach (JsonElement entry in page.GetProperty("values").EnumerateArray())
            {
                string changeId = Required(entry, "id");
                if (!seen.Add(changeId))
                {
                    throw SyncFailure.Invalid("Повтор записи журнала Jira.");
                }

                await ReadChangesAsync(entry, changeId, issue, changes, ct);
            }

            bool last = page.GetProperty("isLast").GetBoolean();
            if (last && seen.Count == total)
            {
                break;
            }

            if (last || seen.Count == start || seen.Count >= total)
            {
                throw SyncFailure.Invalid("Неполный журнал Jira.");
            }
        }

        if (changes.Count > 0 && changes[^1].To.Id is string latest
            && issue.StatusId is not null && latest != issue.StatusId)
        {
            // Повтор одного журнала не обновит уже прочитанный статус карточки.
            InvalidDataException failure = SyncFailure.Invalid("Текущий статус не совпадает с журналом Jira.");
            SyncFailure.MarkUnstableIssue(failure);
            throw failure;
        }

        return new StatusHistory(clock.GetUtcNow(), changes);
    }

    /// <summary>Порядок элементов Jira сохраняет последовательность переходов с одинаковой датой.</summary>
    private async Task ReadChangesAsync(JsonElement entry, string changeId, Issue issue,
        List<StatusChange> changes, CancellationToken ct)
    {
        foreach (JsonElement item in entry.GetProperty("items").EnumerateArray())
        {
            string? field = Optional(item, "fieldId") ?? Optional(item, "field");
            if (!string.Equals(field, "status", StringComparison.OrdinalIgnoreCase)
                || Optional(item, "fieldtype") is not (null or "jira"))
            {
                continue;
            }

            string timestamp = Required(entry, "created");
            bool compactOffset = timestamp.Length >= 5 && timestamp[^5] is '+' or '-';
            bool colonOffset = timestamp.Length >= 6 && timestamp[^6] is '+' or '-' && timestamp[^3] == ':';
            bool hasZone = timestamp.EndsWith('Z') || compactOffset || colonOffset;
            if (!timestamp.Contains('T') || !hasZone)
            {
                throw SyncFailure.Invalid("Нет времени или часового пояса перехода Jira.");
            }

            DateTimeOffset at = ParseDate(timestamp);
            if (at < issue.Created || changes.Count > 0 && at < changes[^1].At)
            {
                throw SyncFailure.Invalid("Неверная дата перехода Jira.");
            }

            StatusValue from = await ResolveAsync(item, "from", issue, ct);
            StatusValue to = await ResolveAsync(item, "to", issue, ct);
            changes.Add(new StatusChange(changeId, at, from, to));
        }
    }

    /// <summary>По ID находит цвет категории. Для удалённого статуса оставляет исходную подпись без цвета.</summary>
    private async Task<StatusValue> ResolveAsync(JsonElement item, string side, Issue issue, CancellationToken ct)
    {
        string? id = Optional(item, side);
        string? name = Optional(item, side + "String");
        if (string.IsNullOrWhiteSpace(id))
        {
            return new StatusValue(null, name, null);
        }

        if (id == issue.StatusId && issue.StatusColor is not null)
        {
            return new StatusValue(id, issue.Status, issue.StatusColor);
        }

        if (_statuses is null)
        {
            JsonElement rows = await client.GetAsync<JsonElement>("status", null, ct);
            _statuses = rows.EnumerateArray().ToDictionary(row => Required(row, "id"),
                row => new StatusValue(Required(row, "id"), Required(row, "name"),
                    Optional(row.GetProperty("statusCategory"), "colorName")));
        }

        return _statuses.GetValueOrDefault(id) ?? new StatusValue(id, name, null);
    }
}
