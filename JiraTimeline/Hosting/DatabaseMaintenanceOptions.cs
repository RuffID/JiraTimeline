namespace JiraTimeline.Hosting;

/// <summary>Параметры резервирования на машине, где работает JiraTimeline.</summary>
public class DatabaseMaintenanceOptions
{
    public string BackupDirectory { get; set; } = "";

    /// <summary>Разрешает локальный путь относительно корня приложения.</summary>
    public string ResolveDirectory(string contentRoot)
    {
        if (string.IsNullOrWhiteSpace(BackupDirectory))
        {
            throw new InvalidOperationException("Заполните DatabaseMaintenance.BackupDirectory.");
        }

        string directory = Path.GetFullPath(BackupDirectory, contentRoot);
        string webRoot = Path.Combine(contentRoot, "wwwroot");
        string relative = Path.GetRelativePath(webRoot, directory);
        if (!Path.IsPathFullyQualified(relative) && relative != ".."
            && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Нельзя хранить резервные копии внутри wwwroot.");
        }

        return directory;
    }
}
