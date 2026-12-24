namespace JiraTimeline.Application;

/// <summary>Проверяет привязку базы и подготавливает начальные данные сайта.</summary>
public interface ISiteRegistry
{
    /// <summary>Возвращает привязку и все адреса прежней установки.</summary>
    Task<(string? Bound, List<string> Existing)> ReadAsync(CancellationToken ct);

    /// <summary>Добавляет привязку в текущую сессию.</summary>
    void Add(string site, Guid version);

    /// <summary>Приводит сохранённые адреса к единому регистру.</summary>
    Task NormalizeAsync(string site, CancellationToken ct);

    /// <summary>Подготавливает отсутствующее расписание, сохраняя уже заданное.</summary>
    Task EnsureScheduleAsync(TimeOnly time, CancellationToken ct);
}
