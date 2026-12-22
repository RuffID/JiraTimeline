using EFCoreLibrary.Maintenance.Options;

namespace JiraTimeline.Infrastructure.Storage.Startup;

/// <summary>Определяет версию сервера и проверяет утилиту до любых изменений базы.</summary>
public interface IPostgresTools
{
    /// <summary>Подбирает проверенный комплект для резервирования.</summary>
    Task<DumpOptions> DetectAsync(string directory, CancellationToken ct);
}
