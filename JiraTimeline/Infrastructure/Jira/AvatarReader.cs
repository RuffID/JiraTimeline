using JiraTimeline.Application;
using JiraTimeline.Application.Models;
using Microsoft.Extensions.Options;

namespace JiraTimeline.Infrastructure.Jira;

/// <summary>Загружает аватары отдельным клиентом без cookies и авторизации Jira.</summary>
public class AvatarReader(HttpClient http, IOptions<JiraOptions> options, ILogger<AvatarReader> logger) : IAvatarReader
{
    private const int LIMIT = 256 * 1024;

    /// <inheritdoc />
    public async Task<Avatar?> LoadAsync(string url, CancellationToken ct)
    {
        Uri site = new(options.Value.Site);
        if (!Uri.TryCreate(site, url, out Uri? address))
        {
            return null;
        }

        try
        {
            for (int hop = 0; hop < 3 && Allowed(address, site); hop++)
            {
                using HttpResponseMessage response = await http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, ct);

                if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is Uri target)
                {
                    address = new Uri(address, target);
                    continue;
                }

                string? type = response.Content.Headers.ContentType?.MediaType;
                if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > LIMIT
                    || type is not ("image/png" or "image/jpeg" or "image/webp" or "image/gif"))
                {
                    return null;
                }

                await response.Content.LoadIntoBufferAsync(LIMIT, ct);
                byte[] bytes = await response.Content.ReadAsByteArrayAsync(ct);
                if (bytes.Length == 0)
                {
                    return null;
                }

                return new Avatar(bytes, type);
            }
        }
        catch (Exception failure) when (failure is HttpRequestException or IOException
            || failure is OperationCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogWarning("Аватар недоступен. Причина {Kind}", failure.GetType().Name);
        }

        return null;
    }

    /// <summary>Сверяет адрес Jira или CDN аватаров при каждом перенаправлении.</summary>
    public static bool Allowed(Uri uri, Uri site)
    {
        if (uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.UserInfo.Length != 0)
        {
            return false;
        }

        string host = uri.IdnHost;
        return host == site.IdnHost
            || host.StartsWith("avatar-management--avatars.", StringComparison.Ordinal)
                && host.EndsWith(".prod.public.atl-paas.net", StringComparison.Ordinal);
    }
}
