using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using JiraTimeline.Application;
using Microsoft.AspNetCore.Mvc;

namespace JiraTimeline.Hosting;

/// <summary>Проверяет исходные байты Jira Cloud до разбора. Из тела нужен только постоянный ID задачи.</summary>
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

        string? id;
        try
        {
            using JsonDocument document = JsonDocument.Parse(bytes);
            id = IssueId(document.RootElement);
        }
        catch (JsonException)
        {
            return Results.BadRequest();
        }

        if (id is null)
        {
            return Results.BadRequest();
        }

        try
        {
            string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(delivery)));
            await inbox.AcceptAsync(key, id, ct);
            return Results.NoContent();
        }
        catch (Exception failure) when (!ct.IsCancellationRequested)
        {
            logger.LogError("Не удалось сохранить событие Jira. Тип ошибки {Kind}", failure.GetType().Name);
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
    }

    /// <summary>В событии списания Jira передаёт ссылку на задачу в worklog.issueId.</summary>
    private static string? IssueId(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("webhookEvent", out JsonElement name)
            || name.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        bool? worklog = name.GetString() switch
        {
            "jira:issue_created" or "jira:issue_updated" or "comment_created" or "comment_updated" or "comment_deleted" => false,
            "worklog_created" or "worklog_updated" or "worklog_deleted" => true,
            _ => null
        };
        if (worklog is null || !root.TryGetProperty(worklog.Value ? "worklog" : "issue", out JsonElement item)
            || item.ValueKind != JsonValueKind.Object || !item.TryGetProperty(worklog.Value ? "issueId" : "id", out JsonElement id)
            || id.ValueKind is not (JsonValueKind.String or JsonValueKind.Number)
            || !long.TryParse(id.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out long value) || value <= 0)
        {
            return null;
        }

        return value.ToString(CultureInfo.InvariantCulture);
    }
}
