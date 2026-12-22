using System.Text.Json;
using HttpClientLibrary.Abstractions;
using JiraTimeline.Application;
using JiraTimeline.Application.Models;

namespace JiraTimeline.Infrastructure.Jira;

/// <summary>Получает файлы через REST v3 без перехода на внешний адрес.</summary>
public class ImageReader(IHttpApiClient api, IHttpClientFactory clients) : IImageSource
{
    private const int MAX_IMAGE = 16 * 1024 * 1024;
    private const int MAX_ICON = 256 * 1024;

    /// <inheritdoc />
    public Task<JiraImage?> TypeIconAsync(string id, CancellationToken ct)
    {
        string path = $"universal_avatar/view/type/issuetype/owner/{Uri.EscapeDataString(id)}?size=small&format=png";
        return DownloadAsync(path, MAX_ICON, ct);
    }

    /// <inheritdoc />
    public Task<JiraImage?> ProjectIconAsync(string id, CancellationToken ct)
    {
        string path = $"universal_avatar/view/type/project/owner/{Uri.EscapeDataString(id)}?size=small&format=png";
        return DownloadAsync(path, MAX_ICON, ct);
    }

    /// <inheritdoc />
    public async Task<JiraImage?> AttachmentAsync(string key, string name, CancellationToken ct)
    {
        string path = $"issue/{Uri.EscapeDataString(key)}?fields=attachment";
        JsonElement issue = await api.GetAsync<JsonElement>(path, null, ct);
        string? id = null;
        foreach (JsonElement file in issue.GetProperty("fields").GetProperty("attachment").EnumerateArray())
        {
            if (file.GetProperty("filename").GetString() != name)
            {
                continue;
            }

            // При совпадении имён нельзя определить вложение по alt из комментария.
            if (id is not null || !Raster(file.GetProperty("mimeType").GetString())
                || file.GetProperty("size").GetInt64() is <= 0 or > MAX_IMAGE)
            {
                return null;
            }

            id = file.GetProperty("id").GetString();
            if (string.IsNullOrEmpty(id) || !id.All(char.IsAsciiDigit))
            {
                return null;
            }
        }

        if (id is null)
        {
            return null;
        }

        return await DownloadAsync($"attachment/content/{id}?redirect=false", MAX_IMAGE, ct);
    }

    private static bool Raster(string? type)
    {
        return type is "image/png" or "image/jpeg" or "image/gif" or "image/webp" or "image/avif";
    }

    private async Task<JiraImage?> DownloadAsync(string path, int limit, CancellationToken ct)
    {
        using HttpClient http = clients.CreateClient("Jira");
        using HttpRequestMessage request = new(HttpMethod.Get, path);
        request.Headers.Accept.ParseAdd("image/*, application/octet-stream");
        using HttpResponseMessage response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        string? type = response.Content.Headers.ContentType?.MediaType;
        if (response.StatusCode != System.Net.HttpStatusCode.OK || type is not (null or "application/octet-stream") && !Raster(type)
            || response.Content.Headers.ContentLength > limit)
        {
            return null;
        }

        await response.Content.LoadIntoBufferAsync(limit, ct);
        byte[] bytes = await response.Content.ReadAsByteArrayAsync(ct);
        string? actual = DetectType(bytes);
        if (actual is null || Raster(type) && type != actual)
        {
            return null;
        }

        return new JiraImage(bytes, actual);
    }

    /// <summary>У бинарного ответа может быть общий тип. Разрешаем только известные растровые форматы.</summary>
    internal static string? DetectType(ReadOnlySpan<byte> bytes)
    {
        if (bytes is [137, 80, 78, 71, 13, 10, 26, 10, ..])
        {
            return "image/png";
        }

        if (bytes is [255, 216, 255, ..])
        {
            return "image/jpeg";
        }

        if (bytes.StartsWith("GIF87a"u8) || bytes.StartsWith("GIF89a"u8))
        {
            return "image/gif";
        }

        if (bytes.Length >= 12 && bytes.StartsWith("RIFF"u8) && bytes[8..].StartsWith("WEBP"u8))
        {
            return "image/webp";
        }

        if (bytes.Length >= 12 && (bytes[4..].StartsWith("ftypavif"u8) || bytes[4..].StartsWith("ftypavis"u8)))
        {
            return "image/avif";
        }

        return null;
    }
}
