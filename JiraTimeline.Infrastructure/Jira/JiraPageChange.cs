using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using JiraTimeline.Application;

namespace JiraTimeline.Infrastructure.Jira;

/// <summary>Отличает сдвиг страниц от ошибок формата, доступа и целостности записей.</summary>
internal sealed record JiraPageChange(int Start, int ActualStart, int? Total, int? ActualTotal, string? IssueId)
{
    private const int RETRIES = 3;
    private static readonly object ChangeKey = new();

    /// <summary>Сверяет смещение справочника без общего числа записей.</summary>
    public static void CheckOffset(JsonElement page, int start, [ConstantExpected] string reason)
    {
        int actual = page.GetProperty("startAt").GetInt32();
        if (actual < 0)
        {
            throw SyncFailure.Invalid("Отрицательное смещение страницы Jira.");
        }

        if (actual != start)
        {
            InvalidDataException failure = SyncFailure.Invalid(reason);
            failure.Data[ChangeKey] = new JiraPageChange(start, actual, null, null, null);
            throw failure;
        }
    }

    /// <summary>Запоминает общее число записей при первом чтении и сверяет последующие ответы.</summary>
    public static int Check(JsonElement page, int start, int? total, string? issueId, [ConstantExpected] string reason)
    {
        int count = page.GetProperty("total").GetInt32();
        int actual = page.GetProperty("startAt").GetInt32();
        if (count < 0 || actual < 0)
        {
            throw SyncFailure.Invalid("Отрицательное смещение или количество записей Jira.");
        }

        if (actual != start || total.HasValue && total != count)
        {
            InvalidDataException failure = SyncFailure.Invalid(reason);
            failure.Data[ChangeKey] = new JiraPageChange(start, actual, total, count, issueId);
            throw failure;
        }

        return count;
    }

    /// <summary>Каждый повтор создаёт новую выборку без вложенной страницы из поиска.</summary>
    public static async Task<T> ReadAsync<T>(Func<bool, Task<T>> read, ILogger? logger, CancellationToken ct)
    {
        for (int attempt = 0; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                return await read(attempt == 0);
            }
            catch (InvalidDataException failure) when (failure.Data[ChangeKey] is JiraPageChange change)
            {
                ct.ThrowIfCancellationRequested();
                logger?.LogWarning(
                    "{Reason:l} Задача {Issue:l}, попытка {Attempt}. startAt ожидалось {Start}, получено {ActualStart}, total ожидалось {Total}, получено {ActualTotal}",
                    SyncFailure.Reason(failure), SyncFailure.Issue(failure, change.IssueId), attempt + 1,
                    change.Start, change.ActualStart, change.Total, change.ActualTotal);
                if (attempt == RETRIES)
                {
                    if (change.IssueId is not null)
                    {
                        SyncFailure.MarkUnstableIssue(failure);
                    }

                    throw;
                }
            }
        }
    }
}
