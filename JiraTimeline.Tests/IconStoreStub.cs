using JiraTimeline.Application;
using JiraTimeline.Application.Models;

namespace JiraTimeline.Tests;

/// <summary>Сохраняет иконки между экземплярами сервиса и задаёт время запросов.</summary>
internal sealed class IconStoreStub : TimeProvider, IIconStore
{
    private readonly Dictionary<IconKey, (JiraImage Image, DateTimeOffset LoadedAt)> _icons = [];
    public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;
    public int Count => _icons.Count;

    /// <inheritdoc />
    public override DateTimeOffset GetUtcNow()
    {
        return Now;
    }

    /// <inheritdoc />
    public Task<JiraImage?> FindAsync(IconKey key, DateTimeOffset after, CancellationToken ct)
    {
        if (_icons.TryGetValue(key, out var item) && item.LoadedAt > after)
        {
            return Task.FromResult<JiraImage?>(item.Image);
        }

        return Task.FromResult<JiraImage?>(null);
    }

    /// <inheritdoc />
    public Task SaveAsync(IconKey key, JiraImage image, DateTimeOffset loadedAt, CancellationToken ct)
    {
        _icons[key] = (image, loadedAt);
        return Task.CompletedTask;
    }
}
