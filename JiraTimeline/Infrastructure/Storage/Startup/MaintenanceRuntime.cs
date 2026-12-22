using EFCoreLibrary.Maintenance.Options;

namespace JiraTimeline.Infrastructure.Storage.Startup;

/// <summary>Хранит проверенные настройки только в области подготовки схемы.</summary>
public class MaintenanceRuntime(string directory, IPostgresTools tools)
{
    private DumpOptions? _options;

    public DumpOptions Options => _options ?? throw new InvalidOperationException("Сначала проверьте PostgreSQL и pg_dump.");

    /// <summary>Разрешает создание провайдера после проверки совместимости.</summary>
    public async Task PrepareAsync(CancellationToken ct)
    {
        DumpOptions detected = await tools.DetectAsync(directory, ct);
        Directory.CreateDirectory(directory);
        _options = detected;
    }
}
