using JiraTimeline.Application.Publishing;

namespace JiraTimeline.Application;

/// <summary>Привязывает базу до старта очереди. Непустую базу другого сайта не изменяет.</summary>
public class SiteBinding(ISiteRegistry registry, IUnitOfWorkScope unit)
{
    /// <summary>Сверяет данные старых установок и фиксирует привязку вместе с расписанием.</summary>
    public async Task InitializeAsync(string site, CancellationToken ct)
    {
        await using ITransaction transaction = await unit.BeginAsync(ct);

        (string? bound, List<string> existing) = await registry.ReadAsync(ct);
        EnsureSameSite(site, existing);
        if (bound is null)
        {
            registry.Add(site, Guid.NewGuid());
        }

        if (existing.Any(value => value != site))
        {
            await registry.NormalizeAsync(site, ct);
        }

        await registry.EnsureScheduleAsync(new TimeOnly(3, 0), ct);
        await unit.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    /// <summary>Регистр имени узла не влияет на принадлежность данных.</summary>
    public static void EnsureSameSite(string site, IEnumerable<string> existing)
    {
        if (existing.Any(value => !string.Equals(site, value, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException("Смена Jira.Site для существующей базы запрещена. Верните прежний адрес или используйте другую базу.");
        }
    }
}
