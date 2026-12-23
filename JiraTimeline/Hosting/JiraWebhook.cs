using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using JiraTimeline.Application;
using Microsoft.AspNetCore.Mvc;

namespace JiraTimeline.Hosting;

/// <summary>Проверяет подпись Jira Cloud и ставит в очередь постоянный ID задачи.</summary>
public class JiraWebhook(string? secret)
{
    private const int MAX_BYTES = 4 * 1024 * 1024;
    private readonly byte[]? _key = string.IsNullOrWhiteSpace(secret) ? null : Encoding.UTF8.GetBytes(secret);

    /// <summary>Отдельный лимит назначается только обработчику подписанных событий.</summary>
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/api/webhooks/jira", HandleAsync)
            .WithMetadata(new RequestSizeLimitAttribute(MAX_BYTES), typeof(JiraWebhook))
            .AllowAnonymous();
    }

    /// <summary>Возвращает успех только после сохранения или подтверждения повтора.</summary>
    private static Task<IResult> HandleAsync(HttpRequest request, JiraWebhook handler, IWebhookInbox inbox,
        ILogger<JiraWebhook> logger, CancellationToken ct)
    {
        return handler.ReceiveAsync(request, inbox, logger, ct);
    }

    /// <summary>Не доверяет адресу сайта, данным пользователей и текстам из административного события.</summary>
    public async Task<IResult> ReceiveAsync(HttpRequest request, IWebhookInbox inbox, ILogger<JiraWebhook> logger,
        CancellationToken ct)
    {
        if (_key is null)
        {
            return Results.NotFound();
        }

        string header = request.Headers["X-Hub-Signature"].ToString();
        byte[] signature = new byte[32];
        if (header.Length != 71 || !header.StartsWith("sha256=", StringComparison.Ordinal)
            || Convert.FromHexString(header.AsSpan(7), signature, out _, out _) != System.Buffers.OperationStatus.Done)
        {
            return Results.Unauthorized();
        }

        string delivery = request.Headers["X-Atlassian-Webhook-Identifier"].ToString();
        if (string.IsNullOrWhiteSpace(delivery) || delivery.Length > 512 || delivery.Contains(','))
        {
            return Results.BadRequest();
        }

        if (request.ContentLength > MAX_BYTES)
        {
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }

        using MemoryStream body = new();
        byte[] buffer = new byte[16384];
        int count;
        while ((count = await request.Body.ReadAsync(buffer, ct)) > 0)
        {
            if (body.Length + count > MAX_BYTES)
            {
                return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            }

            body.Write(buffer, 0, count);
        }

        ReadOnlyMemory<byte> bytes = body.GetBuffer().AsMemory(0, (int)body.Length);
        if (!CryptographicOperations.FixedTimeEquals(signature, HMACSHA256.HashData(_key, bytes.Span)))
        {
            return Results.Unauthorized();
        }

        (string Name, string IssueId, string? IssueKey)? received;
        try
        {
            using JsonDocument document = JsonDocument.Parse(bytes);

            received = ReadEvent(document.RootElement);
        }
        catch (JsonException)
        {
            return Results.BadRequest();
        }

        if (received is not { } jiraEvent)
        {
            return Results.BadRequest();
        }

        try
        {
            string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(delivery)));
            await inbox.AcceptAsync(key, jiraEvent.IssueId, ct);
        }
        catch (Exception failure) when (!ct.IsCancellationRequested)
        {
            logger.LogError("Не удалось сохранить событие Jira. Тип ошибки {Kind}", failure.GetType().Name);
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }

        if (jiraEvent.IssueKey is string issueKey)
        {
            logger.LogInformation("Получен вебхук Jira: {WebhookEvent:l}, задача {IssueKey:l}", jiraEvent.Name, issueKey);
        }
        else
        {
            logger.LogInformation("Получен вебхук Jira: {WebhookEvent:l}, ID задачи {IssueId:l}", jiraEvent.Name, jiraEvent.IssueId);
        }

        return Results.NoContent();
    }

    /// <summary>В событии списания Jira передаёт ссылку на задачу в worklog.issueId.</summary>
    private static (string Name, string IssueId, string? IssueKey)? ReadEvent(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("webhookEvent", out JsonElement name)
            || name.ValueKind != JsonValueKind.String || name.GetString() is not string eventName)
        {
            return null;
        }

        JsonElement id;
        switch (eventName)
        {
            case "jira:issue_created" or "jira:issue_updated" or "comment_created" or "comment_updated" or "comment_deleted":
                if (!root.TryGetProperty("issue", out JsonElement issue) || issue.ValueKind != JsonValueKind.Object
                    || !issue.TryGetProperty("id", out id))
                {
                    return null;
                }

                break;
            case "worklog_created" or "worklog_updated" or "worklog_deleted":
                if (!root.TryGetProperty("worklog", out JsonElement worklog) || worklog.ValueKind != JsonValueKind.Object
                    || !worklog.TryGetProperty("issueId", out id))
                {
                    return null;
                }

                break;
            default:
                return null;
        }

        if (id.ValueKind is not (JsonValueKind.String or JsonValueKind.Number)
            || !long.TryParse(id.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out long value) || value <= 0)
        {
            return null;
        }

        string issueId = value.ToString(CultureInfo.InvariantCulture);
        return (eventName, issueId, ReadIssueKey(root, issueId));
    }

    /// <summary>В журнал допускается только ключ той же задачи в формате Jira.</summary>
    private static string? ReadIssueKey(JsonElement root, string issueId)
    {
        if (!root.TryGetProperty("issue", out JsonElement issue) || issue.ValueKind != JsonValueKind.Object
            || !issue.TryGetProperty("id", out JsonElement id) || id.ToString() != issueId)
        {
            return null;
        }

        if (issue.TryGetProperty("key", out JsonElement key) && key.ValueKind == JsonValueKind.String
            && key.GetString() is { Length: <= 64 } code && Regex.IsMatch(code, @"\A[A-Z][A-Z0-9_]*-[1-9][0-9]*\z"))
        {
            return code;
        }

        return null;
    }
}
