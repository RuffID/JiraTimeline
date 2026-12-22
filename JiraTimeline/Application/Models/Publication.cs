namespace JiraTimeline.Application.Models;

/// <summary>Версия снимка без содержимого резервной копии.</summary>
public record Publication(Guid Version, DateTimeOffset? PreviousUpdated, string? Warning)
{
    /// <summary>Предупреждает о снижении не менее чем на 30 процентов по любому показателю.</summary>
    public static string? Compare(int tasks, int logs, int nextTasks, int nextLogs)
    {
        bool fewerTasks = tasks > 0 && nextTasks * 10L <= tasks * 7L;
        bool fewerLogs = logs > 0 && nextLogs * 10L <= logs * 7L;
        if (!fewerTasks && !fewerLogs)
        {
            return null;
        }

        return $"Объём данных уменьшился на 30% или больше. Задач {tasks} → {nextTasks}, списаний {logs} → {nextLogs}. " +
            "Проверьте права Jira. Предыдущий отчёт можно вернуть в настройках до следующего обновления.";
    }
}
