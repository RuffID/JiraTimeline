using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using JiraTimeline.Application.Models;

namespace JiraTimeline.Application;

/// <summary>Разделяет локальные копии и сверяет с Jira только ранее запрошенные картинки.</summary>
public class ImageCatalog(IJiraSource jira, IImageIndex index, ImageService images, DetailsService details, TimeProvider clock)
{
    /// <summary>Выдаёт непрозрачный ключ кеша только администратору текущего сайта.</summary>
    public string? Scope(ClaimsPrincipal user, string? credentialsVersion)
    {
        if (!Dashboard.IsAdmin(user))
        {
            return null;
        }

        string identity = $"{jira.Site}\n{user.FindFirst(ClaimTypes.NameIdentifier)?.Value}\n{credentialsVersion}";

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
    }

    /// <summary>Сверяет версии без обращения к Jira и без публикации справочника пользователей.</summary>
    public async Task<ServiceResult<ImageVersions>> VersionsAsync(ClaimsPrincipal user, CancellationToken ct)
    {
        if (!Dashboard.IsAdmin(user))
        {
            return ServiceResult<ImageVersions>.Fail(ServiceError.Unauthorized);
        }

        ImageVersions versions = await index.VersionsAsync(jira.Site, ct);

        return ServiceResult<ImageVersions>.Success(versions);
    }

    /// <summary>Последовательно проверяет просроченные записи вне запросов страницы.</summary>
    public async Task RefreshAsync(CancellationToken ct)
    {
        DateTimeOffset now = clock.GetUtcNow();
        ImageRefreshBatch due = await index.DueAsync(jira.Site, now.AddMinutes(-15), now.AddDays(-1), now.AddMinutes(-10), ct);
        foreach (IconKey key in due.Icons)
        {
            ct.ThrowIfCancellationRequested();
            await images.RefreshAsync(key, ct);
        }

        foreach (string id in due.Avatars)
        {
            ct.ThrowIfCancellationRequested();
            await details.ReadAvatarAsync(id, true, ct);
        }
    }
}
