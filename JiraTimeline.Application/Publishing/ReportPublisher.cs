using JiraTimeline.Application.Models;

namespace JiraTimeline.Application.Publishing;

/// <summary>Согласует публикацию снимка с расписанием и параллельной записью авторов обсуждений.</summary>
public class ReportPublisher(
    IReportWriter reports,
    IProfileWriter profiles,
    IUnitOfWorkScope unit,
    TimeProvider clock) : IReportPublisher, IUserStore
{
    // Импорт и обсуждения могут одновременно встретить новый accountId в разных областях DI.
    private static readonly SemaphoreSlim UserWrites = new(1, 1);

    /// <inheritdoc />
    public async Task SaveProjectsAsync(string site, IReadOnlyList<JiraProject> projects, CancellationToken ct)
    {
        await using ITransaction transaction = await unit.BeginAsync(ct);
        await reports.StageProjectsAsync(site, projects, ct);

        await unit.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    /// <inheritdoc />
    public async Task<bool> RestoreAsync(string site, Guid expected, CancellationToken ct)
    {
        await using ITransaction transaction = await unit.BeginAsync(ct);
        if (!await reports.StageRestoreAsync(site, expected, ct))
        {
            return false;
        }

        await unit.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        return true;
    }

    /// <inheritdoc />
    public async Task PublishAsync(ImportBatch batch, CancellationToken ct)
    {
        Report report = batch.Report;
        await using ITransaction transaction = await unit.BeginAsync(ct);
        await reports.StageReportAsync(batch, ct);
        if (report.ScheduledFor is DateOnly day)
        {
            await reports.MarkSuccessAsync(day, clock.GetUtcNow(), ct);
        }

        // Отправляем большой граф до входа в критическую секцию, сохраняя возможность отката.
        await unit.SaveChangesAsync(ct);
        if (batch.Users.Count == 0)
        {
            await transaction.CommitAsync(ct);
            return;
        }

        await CommitProfilesAsync(transaction, report.Site, batch.Users, report.Projects is not null, ct);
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
            await profiles.StageAsync(site, users, fullImport, ct);
            await unit.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        finally
        {
            UserWrites.Release();
        }
    }
}
