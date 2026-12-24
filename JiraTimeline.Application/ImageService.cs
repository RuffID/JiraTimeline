using System.Security.Claims;
using JiraTimeline.Application.Models;

namespace JiraTimeline.Application;

/// <summary>Ограничивает доступ текущим отчётом и кэширует только небольшие иконки.</summary>
public class ImageService(
    IJiraSource jira,
    IImageSource images,
    IDetailStore store,
    IIconStore icons,
    TimeProvider clock,
    ILogger<ImageService> logger)
{
    /// <summary>Один тип может встречаться во многих строках и фильтрах.</summary>
    public async Task<JiraImage?> TypeIconAsync(ClaimsPrincipal user, string id, CancellationToken ct)
    {
        if (!Dashboard.IsAdmin(user) || string.IsNullOrEmpty(id) || !id.All(char.IsAsciiDigit))
        {
            return null;
        }

        if (!await store.HasTypeAsync(jira.Site, id, ct))
        {
            return null;
        }

        IconKey key = new(jira.Site, IconKind.IssueType, id);
        return await CacheIconAsync(key, token => images.TypeIconAsync(id, token), ct);
    }

    /// <summary>Ключ из интерфейса разрешается только через загруженный справочник проектов.</summary>
    public async Task<JiraImage?> ProjectIconAsync(ClaimsPrincipal user, string key, CancellationToken ct)
    {
        if (!Dashboard.IsAdmin(user) || string.IsNullOrWhiteSpace(key))
        {
            return null;
        }

        string? id = await store.ProjectIdAsync(jira.Site, key, ct);
        if (string.IsNullOrEmpty(id) || !id.All(char.IsAsciiDigit))
        {
            return null;
        }

        IconKey cacheKey = new(jira.Site, IconKind.Project, id);
        return await CacheIconAsync(cacheKey, token => images.ProjectIconAsync(id, token), ct);
    }

    /// <summary>Сразу возвращает сохранённую иконку. Сверка с Jira не задерживает показ.</summary>
    private async Task<JiraImage?> CacheIconAsync(
        IconKey key, Func<CancellationToken, Task<JiraImage?>> read, CancellationToken ct)
    {
        JiraImage? cached = await icons.FindAsync(key, DateTimeOffset.MinValue, ct);
        if (cached is not null)
        {
            return cached;
        }

        return await DownloadAsync(key, read, ct);
    }

    /// <summary>Сверяет ранее загруженную иконку текущего сайта по внутреннему ID.</summary>
    internal async Task RefreshAsync(IconKey key, CancellationToken ct)
    {
        if (key.Site != jira.Site || string.IsNullOrEmpty(key.Id) || !key.Id.All(char.IsAsciiDigit))
        {
            return;
        }

        if (key.Kind == IconKind.Project)
        {
            await DownloadAsync(key, token => images.ProjectIconAsync(key.Id, token), ct);
        }
        else if (key.Kind == IconKind.IssueType)
        {
            await DownloadAsync(key, token => images.TypeIconAsync(key.Id, token), ct);
        }
    }

    /// <summary>Оставляет прежнюю иконку в хранилище при сбое Jira.</summary>
    private async Task<JiraImage?> DownloadAsync(
        IconKey key, Func<CancellationToken, Task<JiraImage?>> read, CancellationToken ct)
    {
        DateTimeOffset now = clock.GetUtcNow();
        JiraImage? image = await ReadAsync(read, ct);
        if (image is not null)
        {
            await icons.SaveAsync(key, image, now, ct);
        }

        return image;
    }

    /// <summary>Браузер указывает имя, но не URL и не чужой идентификатор вложения.</summary>
    public async Task<JiraImage?> AttachmentAsync(ClaimsPrincipal user, string key, string name, CancellationToken ct)
    {
        if (!Dashboard.IsAdmin(user) || string.IsNullOrWhiteSpace(name) || !await store.HasIssueAsync(jira.Site, key, ct))
        {
            return null;
        }

        return await ReadAsync(token => images.AttachmentAsync(key, name, token), ct);
    }

    private async Task<JiraImage?> ReadAsync(Func<CancellationToken, Task<JiraImage?>> read, CancellationToken ct)
    {
        using CancellationTokenSource budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(25));
        try
        {
            return await read(budget.Token);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception failure)
        {
            logger.LogWarning("Изображение Jira недоступно. Тип ошибки {Kind}", failure.GetType().Name);
            return null;
        }
    }
}
