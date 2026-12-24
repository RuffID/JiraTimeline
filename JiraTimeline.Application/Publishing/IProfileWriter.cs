using JiraTimeline.Application.Models;

namespace JiraTimeline.Application.Publishing;

/// <summary>Подготавливает изменения пользователей без самостоятельной фиксации.</summary>
public interface IProfileWriter
{
    /// <summary>Читает данные для сравнения. Отсутствие фильтра означает полный справочник.</summary>
    Task<Dictionary<string, StoredProfile>> ReadAsync(string site, string[]? ids, CancellationToken ct);

    /// <summary>Подготавливает вставку новых пользователей.</summary>
    void Add(string site, IReadOnlyList<JiraUser> users);

    /// <summary>Отмечает изменённые поля и сбрасывает кэш только при смене адреса.</summary>
    void Update(string site, StoredProfile saved, JiraUser user);
}
