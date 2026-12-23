using System.Text.Json;
using HttpClientLibrary.Abstractions;
using JiraTimeline.Application;
using JiraTimeline.Application.Models;
using static JiraTimeline.Infrastructure.Jira.JiraReader;

namespace JiraTimeline.Infrastructure.Jira;

/// <summary>Сохраняет общие справочники и идентификаторы только полностью прочитанных задач одного прохода.</summary>
internal sealed class JiraIssueBatch(IHttpApiClient client, PriorityCache? cache, TimeProvider clock, ILogger? logger,
    IssueRequests requests)
{
    private readonly PriorityPalette _palette = new(client, cache, logger);
    private readonly WorklogReader _worklogs = new(requests, logger);
    private readonly IssueContentReader _content = new(requests, logger);
    private readonly StatusHistoryReader _history = new(client, requests, clock, logger);
    private readonly HashSet<string> _entries = [];
    private readonly HashSet<string> _comments = [];
    private readonly HashSet<string> _attachments = [];
    private readonly HashSet<string> _keys = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Собирает карточку без изменений общего состояния до завершения последней страницы.</summary>
    public async Task<Issue> ReadAsync(JsonElement row, bool full, CancellationToken ct, bool fromSearch = true)
    {
        string key = Required(row, "key");
        string id = Required(row, "id");
        List<TimeEntry>? confirmed = null;
        try
        {
            JsonElement fields = row.GetProperty("fields");
            List<TimeEntry> logs = [];
            if (full && fromSearch)
            {
                logs = await _worklogs.ReadAsync(id, fields, ct);
            }

            string? color = await _palette.FindAsync(fields, ct);
            if (full && !fromSearch)
            {
                logs = await _worklogs.ReadAsync(id, default, ct);
                confirmed = logs;
            }

            Issue issue = ParseIssue(key, fields, logs, color);
            IssueContent content = await _content.ReadAsync(id, fields, ct);
            StatusHistory history = await _history.ReadAsync(id, issue, ct);
            if (!_keys.Add(key))
            {
                throw SyncFailure.Invalid("Повтор задачи в выдаче Jira.");
            }

            if (logs.Any(entry => !_entries.Add(entry.Id)))
            {
                throw SyncFailure.Invalid("Повторное списание.");
            }

            if (content.Comments.Any(item => !_comments.Add(item.Id))
                || content.Attachments.Any(file => !_attachments.Add(file.Id)))
            {
                throw SyncFailure.Invalid("Повтор записи Jira или неверная привязка к задаче.");
            }

            requests.ResetFailures();
            return issue with { JiraId = id, Content = content, History = history };
        }
        catch (Exception failure) when (!ct.IsCancellationRequested)
        {
            SyncFailure.SetIssue(failure, key, id);
            if (confirmed is not null)
            {
                IssueRequests.ConfirmWorklogs(failure, key, id, confirmed);
            }

            throw;
        }
    }

    /// <summary>Использует те же правила отказов для повторной проверки доступности самой карточки.</summary>
    public Task<JsonElement> CardAsync(string target, string fields, CancellationToken ct)
    {
        return requests.GetAsync($"issue/{Uri.EscapeDataString(target)}?fields={fields}", target, "issue", ct);
    }
}
