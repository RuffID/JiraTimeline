namespace JiraTimeline.Infrastructure.Jira;

/// <summary>Хранит палитру одного сайта между последовательными заданиями очереди до обновления проектов.</summary>
public class PriorityCache
{
    internal Dictionary<string, string?>? Colors { get; set; }

    /// <summary>Следующая задача с приоритетом запросит свежий справочник.</summary>
    internal void Clear()
    {
        Colors = null;
    }
}
