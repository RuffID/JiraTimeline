using System.Net;
using System.Text.Json;
using HttpClientLibrary.Abstractions;
using HttpClientLibrary.Exceptions;
using JiraTimeline.Application;
using JiraTimeline.Application.Models;

namespace JiraTimeline.Infrastructure.Jira;

/// <summary>Ограничивает повторы запросами одной задачи. Поиск и общие справочники сюда не попадают.</summary>
internal sealed class IssueRequests(IHttpApiClient client, ILogger? logger = null,
    ICollection<UnavailableIssue>? unavailable = null)
{
    private static readonly object Resource = new();
    private static readonly object VisibleLogs = new();
    private const int OUTAGE_LIMIT = 3;
    private int _consecutiveFailures;

    /// <summary>При временном отказе повторяет только текущий GET. Утрату доступа проверяет позже по ID.</summary>
    public async Task<JsonElement> GetAsync(string path, string id, string operation, CancellationToken ct)
    {
        for (int attempt = 1; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                return await client.GetAsync<JsonElement>(path, null, ct);
            }
            catch (Exception failure) when (unavailable is not null && !ct.IsCancellationRequested
                && failure is HttpRequestFailedException or HttpRequestException or HttpIOException
                    or TimeoutException or OperationCanceledException)
            {
                HttpStatusCode? code = Status(failure);
                bool temporary = IsTemporary(failure, code);
                bool retry = temporary && attempt == 1;
                logger?.LogWarning(
                    "Запрос Jira. Задача {Issue:l}, ресурс {Operation:l}, попытка {Attempt}, HTTP {Code}, тип {Kind:l}, повтор {Retry}",
                    SyncFailure.Issue(failure, id), operation, attempt, (int?)code, failure.GetType().Name, retry);
                if (retry)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(500), ct);
                    continue;
                }

                if (temporary || code == HttpStatusCode.NotFound)
                {
                    failure.Data[Resource] = operation;
                }

                throw;
            }
        }
    }

    /// <summary>Учитывает уже полученный HTTP-статус даже при таймауте чтения тела ответа.</summary>
    private static HttpStatusCode? Status(Exception failure)
    {
        return failure switch
        {
            HttpRequestFailedException request => request.StatusCode,
            HttpResponseCanceledException canceled => canceled.StatusCode,
            HttpRequestException transport => transport.StatusCode,
            _ => null
        };
    }

    /// <summary>Отделяет сетевые ошибки и таймаут клиента от отмены задания и отказов в доступе.</summary>
    private static bool IsTemporary(Exception failure, HttpStatusCode? code)
    {
        if (code.HasValue)
        {
            return code == HttpStatusCode.RequestTimeout || (int)code is >= 500 and < 600;
        }

        return failure is HttpRequestException or HttpIOException or TimeoutException or OperationCanceledException;
    }

    /// <summary>Запоминает подтверждённую видимость списаний только для повторно запрошенной по ID задачи.</summary>
    public static void ConfirmWorklogs(Exception failure, string key, string id, List<TimeEntry> logs)
    {
        if (failure.Data[Resource] is string)
        {
            failure.Data[VisibleLogs] = new UnavailableIssue(key, id, logs.Select(entry => entry.Id).ToHashSet());
        }
    }

    /// <summary>Разрешает обработку только помеченных отказов отдельной задачи.</summary>
    public static bool IsLocal(Exception failure)
    {
        return failure.Data[Resource] is string;
    }

    /// <summary>Не заполняет очередь отложенных задач при продолжительной недоступности Jira.</summary>
    public void Failed(Exception failure, string key, string id, bool final)
    {
        if (Status(failure) == HttpStatusCode.NotFound)
        {
            _consecutiveFailures = 0;
        }
        else if (++_consecutiveFailures >= OUTAGE_LIMIT)
        {
            throw SyncFailure.Invalid("Jira недоступна при загрузке нескольких задач подряд.", key);
        }

        if (final)
        {
            UnavailableIssue missing = new(key, id, null);
            if (failure.Data[VisibleLogs] is UnavailableIssue confirmed && confirmed.Key == key && confirmed.Id == id)
            {
                missing = confirmed;
            }

            unavailable!.Add(missing);
        }

        logger?.LogWarning("Задача {Issue:l}, ресурс {Operation:l}. {Action:l}",
            SyncFailure.Issue(failure, id), failure.Data[Resource],
            final ? "Не удалось обновить при повторной загрузке." : "Отложена до конца поиска Jira.");
    }

    /// <summary>Начинает новый отсчёт после успешного чтения или перед проверкой отложенных задач.</summary>
    public void ResetFailures()
    {
        _consecutiveFailures = 0;
    }
}
