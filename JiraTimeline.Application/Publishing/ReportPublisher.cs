using JiraTimeline.Application.Models;

namespace JiraTimeline.Application.Publishing;

/// <summary>Согласует публикацию снимка с расписанием и параллельной записью авторов обсуждений.</summary>
public class ReportPublisher(
    IReportWriter reports,
    IProfileWriter profiles,
    IUnitOfWorkScope unit,
    TimeProvider clock,
    ILogger<ReportPublisher> logger,
    IReportNotifier? notifier = null) : IReportPublisher, IUserStore
{
    // Импорт и обсуждения могут одновременно встретить новый accountId в разных областях DI.
    private static readonly SemaphoreSlim UserWrites = new(1, 1);

    /// <inheritdoc />
    public async Task SaveProjectsAsync(string site, IReadOnlyList<JiraProject> projects, CancellationToken ct)
    {
        await using ITransaction transaction = await unit.BeginAsync(ct);
        Guid version = await reports.StageProjectsAsync(site, projects, ct);

        await unit.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await NotifyAsync(version);
    }

    /// <inheritdoc />
    public async Task<bool> RestoreAsync(string site, Guid expected, CancellationToken ct)
    {
        await using ITransaction transaction = await unit.BeginAsync(ct);
        Guid? version = await reports.StageRestoreAsync(site, expected, ct);
        if (version is null)
        {
            return false;
        }

        await unit.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await NotifyAsync(version);

        return true;
    }

    /// <inheritdoc />
    public async Task PublishAsync(ImportBatch batch, CancellationToken ct)
    {
        PublicationPolicy.Validate(batch);
        Report report = batch.Report;

        await using ITransaction transaction = await unit.BeginAsync(ct);

        Guid? version = await StageAsync(batch, ct);
        if (report.ScheduledFor is DateOnly day)
        {
            await reports.MarkSuccessAsync(day, clock.GetUtcNow(), ct);
        }

        // Отправляем большой граф до входа в критическую секцию, сохраняя возможность отката.
        await unit.SaveChangesAsync(ct);
        if (batch.Users.Count == 0)
        {
            await transaction.CommitAsync(ct);
        }
        else
        {
            await CommitProfilesAsync(transaction, report.Site, batch.Users, report.Projects is not null, ct);
        }

        await NotifyAsync(version);
    }

    /// <summary>Пустая сверка продвигает время, обновление справочника также меняет версию индекса.</summary>
    private async Task<Guid?> StageAsync(ImportBatch batch, CancellationToken ct)
    {
        Report report = batch.Report;
        if (batch.Originals is [] && report.Issues.Count == 0)
        {
            if (report.Projects is null)
            {
                await reports.AdvanceAsync(batch, null, ct);

                return null;
            }

            List<JiraProject> saved = await reports.ProjectsAsync(report.Site, ct);
            if (saved.ToHashSet().SetEquals(report.Projects))
            {
                Guid version = Guid.NewGuid();
                await reports.AdvanceAsync(batch, version, ct);

                return version;
            }
        }

        PublicationState state = await reports.StateAsync(report.Site, ct);
        PublicationChange change = PublicationPolicy.Plan(batch, state);

        return await reports.StageReportAsync(batch, change, ct);
    }

    /// <summary>Сбой доставки после commit не превращает публикацию в ошибку импорта.</summary>
    private async Task NotifyAsync(Guid? version)
    {
        if (version is null || notifier is null)
        {
            return;
        }

        try
        {
            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(3), clock);
            await notifier.PublishedAsync(version.Value, timeout.Token);
        }
        catch (Exception failure)
        {
            logger.LogWarning("Оповещение об опубликованной версии не доставлено. Тип ошибки {Kind}", failure.GetType().Name);
        }
    }

    /// <inheritdoc />
    public async Task SaveAuthorsAsync(string site, IReadOnlyCollection<JiraUser> authors, CancellationToken ct)
    {
        await using ITransaction transaction = await unit.BeginAsync(ct);
        await CommitProfilesAsync(transaction, site, authors, false, ct);
    }

    /// <summary>Не допускает чтения устаревших профилей другой записью до фиксации транзакции.</summary>
    private async Task CommitProfilesAsync(ITransaction transaction, string site,
        IReadOnlyCollection<JiraUser> users, bool fullImport, CancellationToken ct)
    {
        await UserWrites.WaitAsync(ct);
        try
        {
            await StageProfilesAsync(site, users, fullImport, ct);
            await unit.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        finally
        {
            UserWrites.Release();
        }
    }

    /// <summary>Совмещает данные импорта или обсуждения с известными профилями под блокировкой записи.</summary>
    private async Task StageProfilesAsync(string site, IReadOnlyCollection<JiraUser> users, bool fullImport,
        CancellationToken ct)
    {
        string[]? ids = null;
        if (!fullImport)
        {
            ids = users.Select(user => user.AccountId).ToArray();
        }

        Dictionary<string, StoredProfile> existing = await profiles.ReadAsync(site, ids, ct);
        List<JiraUser> added = [];
        foreach (JiraUser user in users)
        {
            if (existing.TryGetValue(user.AccountId, out StoredProfile? saved))
            {
                profiles.Update(site, saved, saved.Merge(user, fullImport));
            }
            else
            {
                added.Add(user);
            }
        }

        if (added.Count > 0)
        {
            profiles.Add(site, added);
        }
    }
}
