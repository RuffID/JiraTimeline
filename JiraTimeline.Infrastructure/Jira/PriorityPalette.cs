using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using HttpClientLibrary.Abstractions;
using HttpClientLibrary.Exceptions;
using JiraTimeline.Application;

namespace JiraTimeline.Infrastructure.Jira;

/// <summary>Читает палитру по требованию и переиспользует её до обновления справочников.</summary>
public class PriorityPalette(IHttpApiClient client, PriorityCache? cache = null)
{
    private Dictionary<string, string?>? _colors = cache?.Colors;

    /// <summary>Предпочитает явный цвет, затем ищет по идентификатору, независимо от локализации.</summary>
    public async Task<string?> FindAsync(JsonElement fields, CancellationToken ct)
    {
        if (!fields.TryGetProperty("priority", out JsonElement value) || value.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        string? direct = Color(value);
        if (direct is not null || !value.TryGetProperty("id", out JsonElement id) || id.ValueKind != JsonValueKind.String)
        {
            return direct;
        }

        if (_colors is null)
        {
            try
            {
                _colors = await ReadAsync(ct);
            }
            catch (HttpRequestFailedException failure) when (failure.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
            {
                // Отсутствие доступа к палитре не ограничивает доступ к задачам.
                _colors = [];
            }

            if (cache is not null)
            {
                cache.Colors = _colors;
            }
        }

        return _colors.GetValueOrDefault(id.GetString()!);
    }

    /// <summary>Движется по фактическому размеру страницы и проверяет продвижение.</summary>
    private async Task<Dictionary<string, string?>> ReadAsync(CancellationToken ct)
    {
        Dictionary<string, string?> colors = [];
        while (true)
        {
            int offset = colors.Count;
            JsonElement page = await client.GetAsync<JsonElement>($"priority/search?startAt={offset}&maxResults=100", null, ct);
            if (page.GetProperty("startAt").GetInt32() != offset)
            {
                throw SyncFailure.Invalid("Смещение страницы приоритетов Jira изменилось.");
            }

            foreach (JsonElement priority in page.GetProperty("values").EnumerateArray())
            {
                string id = priority.GetProperty("id").GetString() ?? throw SyncFailure.Invalid("Нет id приоритета.");
                colors.Add(id, Color(priority));
            }

            if (page.GetProperty("isLast").GetBoolean())
            {
                return colors;
            }
            if (offset == colors.Count)
            {
                throw SyncFailure.Invalid("Пустая промежуточная страница приоритетов Jira.");
            }
        }
    }

    /// <summary>Передаёт клиенту только полный шестизначный цвет RGB.</summary>
    private static string? Color(JsonElement priority)
    {
        if (priority.TryGetProperty("statusColor", out JsonElement field) && field.ValueKind == JsonValueKind.String
            && field.GetString() is string color && Regex.IsMatch(color, @"\A#[0-9a-fA-F]{6}\z"))
        {
            return color;
        }
        return null;
    }
}
