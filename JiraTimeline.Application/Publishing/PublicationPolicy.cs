using JiraTimeline.Application.Models;
using JiraTimeline.Domain;

namespace JiraTimeline.Application.Publishing;

/// <summary>Проверяет состав импорта и определяет судьбу предупреждения и предыдущего снимка.</summary>
public static class PublicationPolicy
{
    /// <summary>Отклоняет неполные команды до открытия транзакции.</summary>
    public static void Validate(ImportBatch batch)
    {
        Report report = batch.Report;
        if (report.Updated is null)
        {
            throw new InvalidOperationException("Отсутствует дата импорта.");
        }

        if (batch.IssueVersion is not null)
        {
            ValidateIssue(batch);
        }
        else if (batch.Originals is null)
        {
            ArgumentNullException.ThrowIfNull(report.Projects);
        }
        else if (batch.Checkpoint is null || batch.ExpectedStart is null)
        {
            throw new InvalidOperationException("Для частичной загрузки требуется исходная точка синхронизации.");
        }

        if (report.Issues.Any(issue => issue.Content is not null && string.IsNullOrWhiteSpace(issue.JiraId)))
        {
            throw new InvalidDataException("Для содержимого требуется постоянный ID задачи.");
        }
    }

    /// <summary>Запрещает менять другую задачу или продвигать общий импорт при одиночном обновлении.</summary>
    private static void ValidateIssue(ImportBatch batch)
    {
        Report report = batch.Report;
        bool changesImport = report.Projects is not null || report.ScheduledFor is not null
            || batch.Checkpoint is not null || batch.ExpectedStart is not null;
        bool insert = batch.Originals is [] && report.Issues is [Issue added] && !string.IsNullOrWhiteSpace(added.JiraId);
        bool edit = batch.Originals is [_] && report.Issues.Count <= 1;
        if (changesImport || batch.IssueVersion == Guid.Empty || (!insert && !edit))
        {
            throw new InvalidOperationException("Недопустимый состав обновления одной задачи.");
        }

        if (batch.Originals is [Issue original] && report.Issues is [Issue updated])
        {
            bool different = original.JiraId != updated.JiraId;
            if (original.JiraId is null)
            {
                different = original.Key != updated.Key;
            }

            if (different)
            {
                throw new InvalidOperationException("Обновление относится к другой задаче.");
            }
        }
    }

    /// <summary>До полной сверки одиночная задача сохраняет предупреждение и доступную копию.</summary>
    public static PublicationChange Plan(ImportBatch batch, PublicationState state)
    {
        bool initialIssue = batch.IssueVersion is not null && state.Updated is null && batch.Originals is [];
        bool replaceAll = batch.Originals is null || initialIssue;
        bool keepWarning = batch.IssueVersion is not null && state.SyncStarted is null && state.Warning is not null;
        bool preserveBackup = keepWarning && state.HasBackup && state.Updated is not null;
        string? warning = batch.Report.Warning;
        if (keepWarning)
        {
            warning = state.Warning;
        }
        else if (state.Updated is not null)
        {
            int tasks = batch.Report.Issues.Count;
            int logs = batch.Report.Issues.Sum(issue => issue.Entries.Count);
            if (batch.Originals is not null)
            {
                tasks += state.Tasks - batch.Originals.Count;
                logs += state.Logs - batch.Originals.Sum(issue => issue.Entries.Count);
            }

            string? decrease = Publication.Compare(state.Tasks, state.Logs, tasks, logs);
            if (decrease is not null)
            {
                warning = string.Join(" ", warning, decrease).TrimStart();
            }
        }

        return new PublicationChange(batch.IssueVersion ?? state.Version, state.Updated, warning, preserveBackup, replaceAll);
    }
}
