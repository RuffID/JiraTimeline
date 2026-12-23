using JiraTimeline.Application.Models;

namespace JiraTimeline.Application;

/// <summary>Допускает одну активную загрузку для единственного экземпляра сайта.</summary>
public class SyncQueue
{
    private readonly Lock _gate = new();
    private readonly SemaphoreSlim _signal = new(0, 1);
    private readonly SemaphoreSlim _publication = new(1, 1);
    private SyncState _state = new(false, 0, null, 0);

    /// <summary>Ручная или плановая команда может ждать текущий вебхук. Вебхук уступает уже принятой команде.</summary>
    internal async Task<bool> ExecuteAsync(Func<Task> run, bool webhook, CancellationToken ct)
    {
        if (webhook && Current().Running)
        {
            return false;
        }

        if (!await _publication.WaitAsync(webhook ? 0 : Timeout.Infinite, ct))
        {
            return false;
        }

        try
        {
            await run();
            return true;
        }
        finally
        {
            _publication.Release();
        }
    }

    /// <summary>Принимает запрос только после завершения предыдущей загрузки.</summary>
    public ServiceResult<SyncState> Start(bool projectsOnly = false, DateOnly? scheduledFor = null,
        Guid? restoreVersion = null, bool full = false, IssueRefresh? issueRefresh = null)
    {
        lock (_gate)
        {
            if (_state.Running)
            {
                return ServiceResult<SyncState>.Fail(ServiceError.Busy);
            }

            _state = new SyncState(true, 0, null, _state.Revision, projectsOnly, scheduledFor.HasValue)
            {
                ScheduledFor = scheduledFor,
                RestoreVersion = restoreVersion,
                IssueRefresh = issueRefresh,
                Full = full
            };
            _signal.Release();
            return ServiceResult<SyncState>.Success(_state);
        }
    }

    /// <summary>Ожидает команду, не удерживая зависимости запроса.</summary>
    public async Task<bool> WaitAsync(CancellationToken ct)
    {
        await _signal.WaitAsync(ct);
        return Current().ProjectsOnly;
    }

    /// <summary>Возвращает неизменяемый снимок прогресса.</summary>
    public SyncState Current()
    {
        lock (_gate)
        {
            return _state;
        }
    }

    /// <summary>Отмечает режим задания после проверки даты полной сверки.</summary>
    public void SetMode(bool full)
    {
        lock (_gate)
        {
            _state = _state with { Full = full, Incremental = !full };
        }
    }

    /// <summary>Показывает переход от загрузки проектов к загрузке задач.</summary>
    public void ProjectsLoaded(int projects)
    {
        lock (_gate)
        {
            _state = _state with { Projects = projects };
        }
    }

    /// <summary>Учитывает только задачи с полностью прочитанными списаниями.</summary>
    public void Progress(int count)
    {
        lock (_gate)
        {
            _state = _state with { Count = count };
        }
    }

    /// <summary>Сообщает о завершённой проверке, даже когда данные отчёта не изменились.</summary>
    public void Published(DateTimeOffset? checkedAt)
    {
        lock (_gate)
        {
            _state = _state with { CheckedAt = checkedAt };
        }
    }

    /// <summary>Версия меняется только после фиксации транзакции.</summary>
    public void Complete(string? error)
    {
        lock (_gate)
        {
            long revision = _state.Revision;
            if (error is null)
            {
                revision++;
            }

            _state = _state with { Running = false, Error = error, Revision = revision, IssueRefresh = null };
        }
    }
}
